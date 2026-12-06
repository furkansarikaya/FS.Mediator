#!/usr/bin/env python3
"""Summarise a Cobertura report for FS.Mediator and optionally enforce minimum coverage.

Usage: coverage_report.py <coverage.cobertura.xml> [--min-line 90] [--min-branch 90] [--files]
"""
import argparse
import sys
import xml.etree.ElementTree as ET
from collections import defaultdict


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("report")
    parser.add_argument("--min-line", type=float, default=0)
    parser.add_argument("--min-branch", type=float, default=0)
    parser.add_argument("--files", action="store_true", help="print per-file coverage, worst first")
    args = parser.parse_args()

    root = ET.parse(args.report).getroot()
    # file -> line number -> (hits, covered branches, total branches); a line may appear in several classes
    files: dict[str, dict[int, list[int]]] = defaultdict(dict)
    for cls in root.iter("class"):
        name = cls.get("filename", "")
        if "FS.Mediator.Tests" in name or "/obj/" in name:
            continue
        for line in cls.iter("line"):
            number = int(line.get("number"))
            hits = int(line.get("hits"))
            covered = total = 0
            if line.get("branch") == "True":
                cond = line.get("condition-coverage", "")  # e.g. "50% (1/2)"
                if "(" in cond:
                    covered, total = map(int, cond.split("(")[1].rstrip(")").split("/"))
            entry = files[name].setdefault(number, [0, 0, 0])
            entry[0] = max(entry[0], hits)
            entry[1] = max(entry[1], covered)
            entry[2] = max(entry[2], total)

    rows = []
    for name, lines in files.items():
        lt = len(lines)
        lc = sum(1 for e in lines.values() if e[0] > 0)
        bt = sum(e[2] for e in lines.values())
        bc = sum(e[1] for e in lines.values())
        rows.append((name, lc, lt, bc, bt))

    lc = sum(r[1] for r in rows); lt = sum(r[2] for r in rows)
    bc = sum(r[3] for r in rows); bt = sum(r[4] for r in rows)
    line_pct = 100 * lc / lt if lt else 100
    branch_pct = 100 * bc / bt if bt else 100

    if args.files:
        marker = "/src/FS.Mediator/"
        for name, flc, flt, fbc, fbt in sorted(rows, key=lambda r: (r[1] / r[2] if r[2] else 1)):
            short = name.split(marker, 1)[-1]
            lp = 100 * flc / flt if flt else 100
            bp = 100 * fbc / fbt if fbt else 100
            print(f"{lp:6.1f}% line ({flc}/{flt})  {bp:6.1f}% branch ({fbc}/{fbt})  {short}")

    print(f"TOTAL line {line_pct:.2f}% ({lc}/{lt})  branch {branch_pct:.2f}% ({bc}/{bt})")
    failed = line_pct < args.min_line or branch_pct < args.min_branch
    if failed:
        print(f"Coverage below threshold (line >= {args.min_line}%, branch >= {args.min_branch}%)", file=sys.stderr)
    return 1 if failed else 0


if __name__ == "__main__":
    sys.exit(main())
