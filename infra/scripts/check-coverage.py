#!/usr/bin/env python3
"""Merge Cobertura XML reports (excluding EF Migrations) and enforce a minimum line-rate gate."""

import argparse
import glob
import os
import sys
import xml.etree.ElementTree as ET


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("results_dir", help="Directory containing coverage.cobertura.xml files")
    parser.add_argument("--min-line-rate", type=float, default=55.0, help="Minimum line coverage percent")
    args = parser.parse_args()

    pattern = os.path.join(args.results_dir, "**", "coverage.cobertura.xml")
    files = sorted(glob.glob(pattern, recursive=True))
    if not files:
        print(f"ERROR: No coverage.cobertura.xml files found under {args.results_dir}", file=sys.stderr)
        return 1

    merged_lines: dict[tuple[str, int], int] = {}

    for path in files:
        tree = ET.parse(path)
        root = tree.getroot()
        for cls in root.findall(".//class"):
            filename = cls.attrib.get("filename", "")
            normalized = filename.replace("\\", "/")
            if "/Migrations/" in normalized or normalized.endswith("ModelSnapshot.cs"):
                continue
            for line in cls.findall(".//line"):
                num = int(line.attrib["number"])
                hits = int(line.attrib.get("hits", "0"))
                key = (normalized, num)
                merged_lines[key] = max(merged_lines.get(key, 0), hits)

    total = len(merged_lines)
    covered = sum(1 for hits in merged_lines.values() if hits > 0)
    pct = (covered / total * 100.0) if total else 0.0

    print(f"Merged line coverage (excluding Migrations): {covered}/{total} ({pct:.2f}%) | Gate: {args.min_line_rate:.2f}%")
    if pct < args.min_line_rate:
        print(f"FAIL: Coverage {pct:.2f}% is below threshold {args.min_line_rate:.2f}%", file=sys.stderr)
        return 1
    return 0


if __name__ == "__main__":
    sys.exit(main())
