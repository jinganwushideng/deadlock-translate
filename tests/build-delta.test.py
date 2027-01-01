"""Offline coverage for the release-side delta builder and optional .NET consumer."""
import hashlib
from contextlib import contextmanager
from pathlib import Path
import random
import shutil
import subprocess
import sys
import tempfile
import time
import zipfile

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "scripts"))
import build_delta as delta
from package_share import write_payload


def installer(folder, name, data):
    path = folder / name
    path.write_bytes(data)
    Path(str(path) + ".sha256").write_text(hashlib.sha256(data).hexdigest() + "  " + path.name + "\n", "ascii")
    return path


def refuse(base, target, destination):
    try:
        delta.build(base, target, destination)
    except ValueError:
        return
    raise AssertionError("Invalid delta input accepted")


@contextmanager
def fixture_directory():
    root = Path(tempfile.mkdtemp(prefix="dlt-delta-"))
    try:
        yield root
    finally:
        # Retry only cleanup of this test's own files. Windows may still have
        # an EXE open after the independent .NET replay has already exited.
        for attempt in range(30):
            try:
                shutil.rmtree(root)
                break
            except OSError as exc:
                if getattr(exc, "winerror", None) not in (32, 33) or attempt == 29:
                    raise
                time.sleep(min(attempt + 1, 5))


with fixture_directory() as root:
    # A small edit inside a large single-file runtime should not force a whole new stream.
    data = b"MZ" + random.Random(341).randbytes(5 * 1024 * 1024)
    archives = []
    for index, content in enumerate((data, data[:123456] + b"changed" + data[123459:])):
        raw = root / f"input-{index}" / "DeadlockTranslate.exe"
        raw.parent.mkdir()
        raw.write_bytes(content)
        archive = root / f"payload-{index}.zip"
        with zipfile.ZipFile(archive, "w", zipfile.ZIP_DEFLATED) as output:
            write_payload(output, raw, Path("runtime") / raw.name)
        with zipfile.ZipFile(archive) as package:
            assert package.testzip() is None and package.read("runtime/"+raw.name) == content
            assert package.getinfo("runtime/"+raw.name).compress_type == zipfile.ZIP_DEFLATED
        archives.append(archive.read_bytes())
    assert sum(length for offset, _, length in delta.instructions(*archives) if offset == -1) < len(data) // 4
    print("PASS stable DEFLATE blocks and standard ZIP extraction")
    for edition in ("", "-Lite"):
        prefix = f"DeadlockTranslate{edition}-Setup-"
        old = b"MZ" + random.Random(972).randbytes(240000)
        new = old[:867] + b"updated" + old[868:60000] + old[100000:] + old[62000:82000] + b"end"
        before = installer(root, prefix+"0.1.9.1.exe", old)
        after = installer(root, prefix+"0.1.10.exe", new)
        out = root / "one"
        first = delta.build(before, after, out)
        second = delta.build(before, after, root / "two")
        assert first == second and first["bytes"] < len(new) // 5
        asset = out / first["asset"]
        assert asset.read_bytes() == (root / "two" / asset.name).read_bytes()
        assert Path(str(asset)+".sha256").read_text("ascii").split() == [delta.sha(asset), asset.name]
        refuse(before, after, out)
        refuse(after, before, root / "wrong-direction")
        refuse(after, after, root / "duplicate")
        other = installer(root, ("DeadlockTranslate" if edition else "DeadlockTranslate-Lite")+"-Setup-2.0.0.exe", new)
        refuse(before, other, root / "wrong-edition")
        unrelated = installer(root, prefix+"1.1.1.exe", b"MZ"+random.Random(328).randbytes(100000))
        assert not delta.build(before, unrelated, root/"expensive")["asset"]
        assert not list((root/"expensive").iterdir())
        if len(sys.argv) > 1:
            subprocess.run(["dotnet", sys.argv[1], "--replay-delta", before, after, asset], check=True)
        # A corrupt copy with the original sidecar exercises the same failure
        # without rewriting the file just used as the replay baseline.
        altered = root / "altered" / before.name
        altered.parent.mkdir(exist_ok=True)
        altered.write_bytes(old + b"unexpected")
        shutil.copyfile(str(before) + ".sha256", str(altered) + ".sha256")
        refuse(altered, after, root / "changed")
        assert not (root / "changed" / asset.name).exists()
        print("PASS", prefix, "determinism, exact replay, numeric versions, edition, savings and integrity")
