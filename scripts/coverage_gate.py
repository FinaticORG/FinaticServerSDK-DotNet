#!/usr/bin/env python3
"""Fail when hand-written line coverage (Helpers/*.cs, generated *.g.cs excluded) is under the threshold.

Usage: python3 scripts/coverage_gate.py 70 TestResults/*/coverage.cobertura.xml
"""
import sys
import xml.etree.ElementTree as ET


def main() -> int:
    minimum = float(sys.argv[1])
    lines: dict[tuple[str, str], int] = {}
    for report in sys.argv[2:]:
        for cls in ET.parse(report).getroot().iter("class"):
            name = cls.get("filename", "").replace("\\", "/")
            if "Helpers/" not in name or name.endswith(".g.cs"):
                continue
            for line in cls.iter("line"):
                key = (name, line.get("number", ""))
                lines[key] = max(lines.get(key, 0), int(line.get("hits", "0")))
    if not lines:
        print("no hand-written lines in the coverage report", file=sys.stderr)
        return 1
    pct = 100 * sum(1 for hits in lines.values() if hits > 0) / len(lines)
    print(f"hand-written line coverage {pct:.1f}% (minimum {minimum:.0f}%)")
    return 1 if pct < minimum else 0


if __name__ == "__main__":
    sys.exit(main())
