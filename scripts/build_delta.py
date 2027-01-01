"""Build a deterministic, non-executable delta between two verified Windows installers."""
import argparse
import hashlib
import json
import mmap
from pathlib import Path
import re
import shutil
import struct
import tempfile

HEADER = struct.Struct("<8sIIII32s32s")
RECORD = struct.Struct("<ii")
MAGIC = b"DLTDEL01"
MAX_EXE = 512 * 1024 * 1024
MAX_RECORDS = 131072
VERSION = r"(?:0|[1-9][0-9]*)(?:\.(?:0|[1-9][0-9]*)){2,3}"
NAME = re.compile(rf"(DeadlockTranslate(?:-Lite)?-Setup)-({VERSION})\.exe")
# A content-defined boundary re-synchronizes after insertions in the embedded ZIP.
ANCHOR = re.compile(rb"\x97[\x00-\x1f]")


def require(condition, message):
    if not condition:
        raise ValueError(message)


def sha(path):
    with path.open("rb") as f:
        return hashlib.file_digest(f, "sha256").hexdigest()


def identify(path):
    match = NAME.fullmatch(path.name)
    require(match and path.is_file() and not path.is_symlink() and 2 <= path.stat().st_size <= MAX_EXE,
            "Expected a versioned Full or Lite installer")
    stem, version = match.groups()
    numbers = tuple(map(int, version.split(".")))
    require(max(numbers) <= 2147483647, "Invalid version component")
    sidecar = Path(str(path) + ".sha256")
    require(not sidecar.is_symlink() and sidecar.stat().st_size <= 4096, "Invalid installer checksum file")
    parts = sidecar.read_text("utf-8-sig").strip().split()
    require(len(parts) == 2 and parts[1] == path.name and re.fullmatch("[0-9a-fA-F]{64}", parts[0]),
            "A release checksum with the exact installer name is required")
    return stem, version, numbers + (0,) * (4 - len(numbers)), bytes.fromhex(parts[0])


def blocks(data):
    start = 0
    for match in ANCHOR.finditer(data):
        end = match.end()
        if end - start < 512:
            continue
        yield start, end, hashlib.sha256(memoryview(data)[start:end]).digest()
        start = end
    if start < len(data):
        yield start, len(data), hashlib.sha256(memoryview(data)[start:]).digest()


def instructions(old, new):
    index = {digest: start for start, _, digest in blocks(old)}
    # Coalesce adjacent copies, and greedily extend each match into its unmatched neighbours.
    cursor = 0
    for start, end, digest in blocks(new):
        if start < cursor:
            continue
        pos = index.get(digest)
        if pos is None:
            continue
        while start > cursor and pos > 0 and old[pos - 1] == new[start - 1]:
            start -= 1
            pos -= 1
        if start > cursor:
            yield -1, cursor, start - cursor
        bound = min(len(new), start + len(old) - pos)
        length = end - start
        while end + 65536 <= bound and old[pos+length:pos+length+65536] == new[end:end+65536]:
            length += 65536
            end += 65536
        while end < bound and old[pos + length] == new[end]:
            length += 1
            end += 1
        yield pos, start, length
        cursor = end
    if cursor < len(new):
        yield -1, cursor, len(new) - cursor


def verify(patch, old, new, lite, old_hash, new_hash):
    """Replay the wire format and compare every output byte to the frozen target."""
    require(HEADER.unpack_from(patch) == (MAGIC, int(lite), len(old), len(new), len(patch), old_hash, new_hash),
            "Delta header mismatch")
    pos, written, records = HEADER.size, 0, 0
    while pos < len(patch):
        offset, length = RECORD.unpack_from(patch, pos)
        pos += RECORD.size
        records += 1
        require(0 < length <= len(new) - written and offset >= -1 and records <= MAX_RECORDS,
                "Invalid delta record")
        source, start = (patch, pos) if offset == -1 else (old, offset)
        require(start + length <= len(source), "Delta record exceeds source")
        for i in range(0, length, 1024 * 1024):
            j = min(length, i + 1024 * 1024)
            require(source[start+i:start+j] == new[written+i:written+j], "Delta reconstruction mismatch")
        if offset == -1:
            pos += length
        written += length
    require(written == len(new) and pos == len(patch), "Incomplete delta")


def build(base, target, out):
    stem, previous, previous_number, base_hash = identify(base)
    product, version, current_number, target_hash = identify(target)
    require(stem == product and previous_number < current_number, "Use an older installer of the same edition")
    lite = "-Lite-" in stem
    name = f"{stem}-{previous}-to-{version}.dltpatch"
    out.mkdir(parents=True, exist_ok=True)
    destination = out / name
    sidecar = out / (name + ".sha256")
    require(not destination.exists() and not sidecar.exists(), "Refusing to replace a staged delta")
    with base.open("rb") as a, target.open("rb") as b, \
            mmap.mmap(a.fileno(), 0, access=mmap.ACCESS_READ) as old, \
            mmap.mmap(b.fileno(), 0, access=mmap.ACCESS_READ) as new, \
            tempfile.TemporaryDirectory(dir=out) as tmp:
        require(old[:2] == new[:2] == b"MZ" and hashlib.sha256(old).digest() == base_hash and
                hashlib.sha256(new).digest() == target_hash, "Installer checksum or format mismatch")
        work = Path(tmp) / name
        with work.open("xb") as f:
            f.write(bytes(HEADER.size))
            for n, (offset, start, length) in enumerate(instructions(old, new), 1):
                if n > MAX_RECORDS or f.tell() + RECORD.size + (length if offset == -1 else 0) > len(new) * 4 // 5:
                    return {"asset": None, "reason": "insufficient-savings-or-too-many-records"}
                f.write(RECORD.pack(offset, length))
                if offset == -1:
                    f.write(memoryview(new)[start:start+length])
            size = f.tell()
            f.seek(0)
            f.write(HEADER.pack(MAGIC, int(lite), len(old), len(new), size, base_hash, target_hash))
        with work.open("rb") as f, mmap.mmap(f.fileno(), 0, access=mmap.ACCESS_READ) as patch:
            verify(patch, old, new, lite, base_hash, target_hash)
        digest = sha(work)
        with work.open("rb") as src, destination.open("xb") as dst:
            shutil.copyfileobj(src, dst, 1024 * 1024)
        require(sha(destination) == digest, "Staged delta changed")
        with sidecar.open("x", encoding="ascii", newline="\n") as f:
            f.write(f"{digest}  {name}\n")
        return {"asset": name, "bytes": size, "sha256": digest, "baseVersion": previous,
                "baseSha256": base_hash.hex(), "targetSha256": target_hash.hex(), "targetBytes": len(new)}


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    for option in ("base", "target", "out"):
        parser.add_argument("--" + option, type=Path, required=True)
    args = parser.parse_args()
    print(json.dumps(build(args.base, args.target, args.out), indent=2))
