#!/usr/bin/env python3
"""Fail when hand-written coverage (Helpers/*.cs, generated *.g.cs excluded) is under a threshold.

Usage: python3 scripts/coverage_gate.py LINE_MIN [--branch BRANCH_MIN] TestResults/*/coverage.cobertura.xml
"""
import sys
import xml.etree.ElementTree as ET


def main() -> int:
    args = sys.argv[1:]
    minimum = float(args.pop(0))
    branch_minimum = None
    if args and args[0] == "--branch":
        args.pop(0)
        branch_minimum = float(args.pop(0))
    lines: dict[tuple[str, str], int] = {}
    # (file, line) -> (covered, total) branch conditions, best across reports.
    branches: dict[tuple[str, str], tuple[int, int]] = {}
    for report in args:
        for cls in ET.parse(report).getroot().iter("class"):
            name = cls.get("filename", "").replace("\\", "/")
            if "Helpers/" not in name or name.endswith(".g.cs"):
                continue
            for line in cls.iter("line"):
                key = (name, line.get("number", ""))
                lines[key] = max(lines.get(key, 0), int(line.get("hits", "0")))
                if line.get("branch") == "True":
                    covered, total = (
                        line.get("condition-coverage", "0% (0/0)")
                        .split("(")[1]
                        .rstrip(")")
                        .split("/")
                    )
                    best = branches.get(key, (0, int(total)))
                    branches[key] = max(best, (int(covered), int(total)))
    if not lines:
        print("no hand-written lines in the coverage report", file=sys.stderr)
        return 1
    pct = 100 * sum(1 for hits in lines.values() if hits > 0) / len(lines)
    print(f"hand-written line coverage {pct:.1f}% (minimum {minimum:.0f}%)")
    failed = pct < minimum
    if branch_minimum is not None:
        total = sum(t for _, t in branches.values())
        if not total:
            print("no hand-written branches in the coverage report", file=sys.stderr)
            return 1
        bpct = 100 * sum(c for c, _ in branches.values()) / total
        print(f"hand-written branch coverage {bpct:.1f}% (minimum {branch_minimum:.0f}%)")
        failed = failed or bpct < branch_minimum
    return 1 if failed else 0


if __name__ == "__main__":
    sys.exit(main())
