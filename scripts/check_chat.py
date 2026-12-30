"""Exercise chat translation offline in a checkout. No credentials or active client required."""

import argparse
import os
from pathlib import Path
import subprocess
import sys

ROOT = Path(__file__).resolve().parents[1]
SUITES = ("ApiOnlyTests", "GuardTests", "TacticalChatTests", "IntentTests", "LexiconTests")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--game", type=Path, help="Rebuild the full glossary using this local game directory")
    args = parser.parse_args()
    env = os.environ.copy()

    def run(*command):
        subprocess.run(command, cwd=ROOT, env=env, check=True)

    run(sys.executable, "tests/chat-terms.test.py")
    if args.game:
        env["DEADLOCK_TRANSLATE_GAME"] = str(args.game.resolve())
        run(sys.executable, "scripts/build_terms.py")
        run(sys.executable, "scripts/build_hero_labels.py")
        run(sys.executable, "scripts/build_chat_terms.py")
        run(sys.executable, "scripts/verify_lexicon_consistency.py",
            "--chat", "artifacts/chat/MessageTerms.tsv")
    else:
        run(sys.executable, "scripts/build_chat_terms.py", "--community-only")
        if (ROOT / "artifacts/chat/MessageTerms.tsv").exists():
            print("The bridge will use the existing full glossary. Use --game to refresh it.", flush=True)
    for suite in SUITES:
        run("dotnet", "run", "--project", "tests/" + suite, "-c", "Release")
    for script in ("guarded-enter", "chat-evidence"):
        run("node", "tests/" + script + ".test.cjs")


if __name__ == "__main__":
    main()
