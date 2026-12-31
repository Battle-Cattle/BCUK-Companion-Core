#!/usr/bin/env python3
"""Fails when any source file has less than 80% line coverage.

Reads every lcov report (coverage.info) under the given folder and merges them first, so a line
counts as covered when any test run reached it: Linux and Windows each run tests the other skips.
"""

import collections
import pathlib
import sys

MINIMUM_PERCENT = 80


def source_path(path):
    """Returns the path from the repository's src/ folder, the same for a Windows and a Linux report."""
    normalised = path.replace("\\", "/")
    _, found, rest = normalised.partition("/src/")
    return "src/" + rest if found else normalised


def merged_lines(folder):
    """Returns {source path: {line number: most hits in any report}} for the reports under folder."""
    files = collections.defaultdict(dict)
    for report in pathlib.Path(folder).rglob("coverage.info"):
        current = None
        for record in report.read_text(encoding="utf-8-sig").splitlines():
            if record.startswith("SF:"):
                current = files[source_path(record[3:])]
            elif record.startswith("DA:"):
                line, hits = record[3:].split(",")[:2]
                current[int(line)] = max(current.get(int(line), 0), int(hits))
    return files


def main(folder):
    """Prints each file under the minimum and returns the process's exit code."""
    files = merged_lines(folder)
    if not files:
        print(f"::error::No coverage found under {folder}.")
        return 1
    failed = 0
    for path, lines in sorted(files.items()):
        covered = sum(1 for hits in lines.values() if hits)
        if covered * 100 < len(lines) * MINIMUM_PERCENT:
            failed += 1
            print(f"::error file={path}::{path}: {covered}/{len(lines)} lines covered, below {MINIMUM_PERCENT}%.")
    print(f"Checked {len(files)} files: {failed} below {MINIMUM_PERCENT}% line coverage.")
    return 1 if failed else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1]))
