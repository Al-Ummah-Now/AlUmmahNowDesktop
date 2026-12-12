"""Check that every scene listed on stdin produced exactly one passing result."""

import argparse
from collections import Counter
from pathlib import Path
import sys


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("results", type=Path)
    parser.add_argument("extension", choices=(".log", ".txt"))
    args = parser.parse_args()
    scenes = Counter(line.strip() for line in sys.stdin if line.strip())
    if not scenes:
        sys.exit("No Studio scenes were listed.")
    duplicates = [name for name, count in scenes.items() if count > 1]
    if duplicates:
        sys.exit(f"Duplicate Studio scene names: {', '.join(duplicates)}")

    expected = {args.results / (name + args.extension) for name in scenes}
    # Windows also writes UI Automation dumps and crash, hang and export diagnostics as .txt.
    results = set(args.results.glob("*.log")) | expected if args.extension == ".log" else expected
    pass_count = 0
    errors = []
    for path in sorted(results):
        if not path.is_file():
            errors.append(f"{path.name}: missing result")
            continue
        lines = path.read_text(encoding="utf-8-sig", errors="replace").splitlines()
        passes = sum("RESULT PASS" in line for line in lines)
        pass_count += passes
        if path not in expected:
            errors.append(f"{path.name}: unexpected result")
        if passes != 1 or any("RESULT FAIL" in line for line in lines):
            errors.append(f"{path.name}: expected one passing result, got {passes}")
        if path.with_name(path.name + ".hang.txt").is_file():
            errors.append(f"{path.name}: Studio did not exit")

    print(f"RESULT PASS count: {pass_count} (expected {len(scenes)})")
    for error in errors:
        print(error, file=sys.stderr)
    return 1 if errors or pass_count != len(scenes) else 0


if __name__ == "__main__":
    sys.exit(main())
