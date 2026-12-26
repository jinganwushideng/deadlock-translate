"""Test the source-only glossary without credentials, a running bridge or game files."""

import sys
from pathlib import Path
from tempfile import TemporaryDirectory
import unittest
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "scripts"))
import build_chat_terms as compiler


def entry(term, *aliases):
    return dict(
        id="first",
        section="chat",
        category="term",
        flag="",
        term=term,
        zh="示例",
        english="",
        aliases=list(aliases),
    )


class ChatTermsTests(unittest.TestCase):
    def test_distinct_meanings_keep_shared_keys(self):
        item = entry("MB", "ＭＢ", "ｍｂ", "mb", "300 MB")
        apology = dict(entry("mb"), id="other", zh="我的错")
        table, count = compiler.encode([item, apology])
        forms = [line.split("\t")[9:] for line in table.decode().splitlines()]
        self.assertEqual([row.count("mb") for row in forms], [1, 1])
        self.assertEqual(count, len(set(forms[0] + forms[1])))
        self.assertIn("300 mb", forms[0])

    def test_filter_non_lookup_text(self):
        item = entry("go", "it’s", "it's", "DLTERM34X", "https://example.invalid", "x" * 128)
        table, _ = compiler.encode([item])
        self.assertEqual(set(table.decode().strip().split("\t")[9:]), {"go", "示例", "it's"})

    def test_invalid_rows_fail_the_build(self):
        for bad_rows in ([], [entry("ok"), entry("ok")], [entry("a\nb")], [entry("https://invalid")]):
            with self.subTest(bad_rows=bad_rows), self.assertRaises(ValueError):
                compiler.encode(bad_rows)

    def test_bad_source_has_line_number(self):
        with TemporaryDirectory() as root, patch.object(compiler, "BRIDGE", Path(root)):
            for name, loader in (
                ("Tactics.tsv", compiler.add_tactics),
                ("CommunityTerms.tsv", compiler.add_community),
            ):
                (Path(root) / name).write_text("# header\nincomplete\n", encoding="utf-8")
                with self.subTest(name=name), self.assertRaisesRegex(ValueError, "line 2"):
                    loader(lambda *args, **kwargs: self.fail("Bad row accepted"))

    def test_offline_output_is_stable_and_preserves_game_build(self):
        with TemporaryDirectory() as root, patch.object(compiler, "OUTPUT", Path(root)):
            full = Path(root) / "MessageTerms.tsv"
            offline = Path(root) / "MessageTerms.community.tsv"
            full.write_bytes(b"existing game build")
            compiler.emit(None)
            before = offline.read_bytes()
            self.assertGreater(len(before.splitlines()), 2800)
            compiler.emit(None)
            self.assertEqual(offline.read_bytes(), before)
            self.assertEqual(full.read_bytes(), b"existing game build")
            with patch.object(compiler, "build_rows", return_value=[]), self.assertRaises(ValueError):
                compiler.emit(None)
            self.assertEqual(offline.read_bytes(), before)


if __name__ == "__main__":
    unittest.main()
