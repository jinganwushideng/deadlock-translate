"""Validate generated glossary artifacts against their authored sources.

This is a release-build check. It deliberately does not run from the bridge at
runtime, so a missing local game resource cannot change an installed client's
translation behavior.
"""

import argparse
import hashlib
import json
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
BRIDGE = ROOT / "src" / "Bridge"


def digest(path: Path) -> str:
    return hashlib.sha256(path.read_bytes()).hexdigest()


def load_json(path: Path):
    return json.loads(path.read_text(encoding="utf-8-sig"))


def fail(message: str):
    raise ValueError(message)


def require_file(path: Path):
    if not path.is_file():
        fail(f"missing generated lexicon file: {path}")


def validate_terms(path: Path):
    require_file(path)
    rows = load_json(path)
    if not isinstance(rows, list) or not rows:
        fail("terms.json is empty or invalid")
    sources = set()
    by_english = {}
    for index, row in enumerate(rows, 1):
        if not isinstance(row, dict):
            fail(f"terms.json row {index} is not an object")
        source = row.get("source")
        target = row.get("target")
        english = row.get("english", "")
        if not isinstance(source, str) or not source.strip():
            fail(f"terms.json row {index} has an invalid source")
        if not isinstance(target, str) or not target.strip():
            fail(f"terms.json row {index} has an invalid target")
        if not isinstance(english, str) or row.get("kind") not in ("name", "phrase"):
            fail(f"terms.json row {index} has invalid kind or English name")
        key = source.casefold()
        if key in sources:
            fail(f"terms.json has duplicate source: {source}")
        sources.add(key)
        if row["kind"] == "name" and english:
            by_english.setdefault(english.casefold(), []).append(row)

    provenance = ROOT / "artifacts" / "term-sources.json"
    require_file(provenance)
    records = load_json(provenance)
    extension = str((ROOT / "scripts" / "term_extensions.py").relative_to(ROOT)).replace("\\", "/")
    matching = [x for x in records if x.get("file", "").replace("\\", "/").endswith(extension)]
    if len(matching) != 1 or matching[0].get("sha256") != digest(ROOT / "scripts" / "term_extensions.py"):
        fail("terms.json provenance does not match scripts/term_extensions.py")

    return rows, sources, by_english


def aliases_for_current_game(rows, sources):
    sys.path.insert(0, str(ROOT / "scripts"))
    from term_extensions import ALIASES

    by_english = {}
    for row in rows:
        if row.get("kind") == "name" and row.get("english"):
            by_english.setdefault(row["english"].casefold(), []).append(row)

    expected = []
    conflicts = []
    skipped = []
    for english, aliases in ALIASES.items():
        if english.casefold() not in by_english:
            skipped.append(english)
            continue
        for alias in aliases:
            key = alias.casefold()
            matches = [row for row in rows if row.get("source", "").casefold() == key]
            if len(matches) == 1 and matches[0].get("english", "").casefold() != english.casefold():
                conflicts.append({"alias": alias, "requested": english, "existing": matches[0].get("english", "")})
                continue
            if len(matches) != 1:
                fail(f"alias not present in generated terms.json: {alias} -> {english}")
            if key not in sources:
                fail(f"generated source index lost alias: {alias}")
            expected.append((english, alias))
    return expected, skipped, conflicts


def validate_heroes(rows, catalog, localized):
    """The localized name set is larger than the spell-correction roster."""
    from term_extensions import ALIASES, STANDALONE_HERO_ALIASES

    active = {hero["english"]: hero["chinese"] for hero in catalog["heroes"]}
    extra = catalog.get("localizedOnly", {})
    if len(active) != len(catalog["heroes"]) or active.keys() & extra.keys():
        fail("duplicate hero in correction and exact-match catalogs")
    names = active | extra
    if not localized or len(localized) != len(set(localized)):
        fail("invalid list of localized heroes")
    by_source = {row["source"].casefold(): row for row in rows}
    for en in localized:
        canonical = by_source.get(en.casefold())
        if (en not in names or not canonical or canonical["kind"] != "name" or
                canonical["english"] != en or canonical["target"] != names[en]):
            fail(f"localized hero is missing or mismatched: {en}")
        direct = by_source.get(names[en].casefold())
        if direct and (direct["kind"] != "name" or direct["english"] != en):
            fail(f"Chinese hero name is shadowed: {names[en]} -> {en}")
        for spelling in ALIASES.get(en, []):
            entry = by_source.get(spelling.casefold())
            if entry and (entry["kind"] != "name" or entry["english"] != en or entry["target"] != names[en]):
                fail(f"hero alias points to another name: {spelling} -> {en}")
    for source in STANDALONE_HERO_ALIASES:
        entry = by_source.get(source.casefold())
        if entry and (entry["english"] not in names or not entry.get("outgoingStandalone")):
            fail(f"missing standalone hero callout rule: {source}")
    return [(en, names[en]) for en in localized]


def parse_chat(path: Path):
    require_file(path)
    rows = []
    for line_number, line in enumerate(path.read_text(encoding="utf-8").splitlines(), 1):
        fields = line.split("\t")
        if len(fields) < 10:
            fail(f"chat lexicon row {line_number} has fewer than 10 columns")
        rows.append(fields)
    return rows


def validate_chat(path: Path, expected):
    rows = parse_chat(path)
    provenance = path.with_name(path.stem + ".provenance.json")
    require_file(provenance)
    metadata = load_json(provenance)
    if metadata.get("outputSha256") != digest(path):
        fail(f"chat lexicon provenance hash mismatch: {path.name}")
    sources = metadata.get("sources", {})
    extension = str((ROOT / "scripts" / "term_extensions.py").relative_to(ROOT)).replace("\\", "/")
    if sources.get(extension) != digest(ROOT / "scripts" / "term_extensions.py"):
        fail(f"chat lexicon provenance does not match {extension}")
    if sources.get("src/Bridge/data/terms.json") != digest(BRIDGE / "data" / "terms.json"):
        fail("chat lexicon provenance does not match src/Bridge/data/terms.json")

    for english, alias in expected:
        key = alias.casefold()
        found = False
        for fields in rows:
            identity = {fields[4].casefold(), fields[6].casefold(), fields[7].casefold()}
            forms = {value.casefold() for value in fields[9:]}
            if english.casefold() in identity and key in forms:
                found = True
                break
        if not found:
            fail(f"chat lexicon lost alias: {alias} -> {english}")
    return len(rows)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--terms", type=Path, default=BRIDGE / "data" / "terms.json")
    parser.add_argument("--chat", type=Path, help="full generated MessageTerms.tsv to validate")
    args = parser.parse_args()

    rows, sources, by_english = validate_terms(args.terms)
    expected, skipped, conflicts = aliases_for_current_game(rows, sources)
    catalog = load_json(BRIDGE / "data" / "hero-correction.json")
    expansion = load_json(ROOT / "artifacts" / "term-expansion.json")
    heroes = validate_heroes(rows, catalog, expansion.get("localizedHeroes", []))
    result = {
        "terms": len(rows),
        "aliases": len(expected),
        "localizedHeroes": len(heroes),
        "correctionHeroes": len(catalog["heroes"]),
        "skippedUnavailableHeroes": skipped,
        "conflictingAliases": conflicts,
    }
    if args.chat:
        result["chatRows"] = validate_chat(args.chat, expected + heroes)
    print(json.dumps(result, ensure_ascii=False, separators=(",", ":")))


if __name__ == "__main__":
    try:
        main()
    except (OSError, ValueError, json.JSONDecodeError) as exc:
        print(f"LEXICON CONSISTENCY FAILED: {exc}", file=sys.stderr)
        raise SystemExit(1)
