#!/usr/bin/env python3
"""Summarize a Cobertura report and enforce the coverage floor."""

from __future__ import annotations

import argparse
import sys
import xml.etree.ElementTree as ET
from pathlib import Path


def percent(covered: int, valid: int) -> float:
    return (covered / valid * 100.0) if valid else 100.0


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("report", type=Path, help="Cobertura XML report")
    parser.add_argument("--min-line", type=float, default=0.0)
    parser.add_argument("--min-branch", type=float, default=0.0)
    args = parser.parse_args()

    root = ET.parse(args.report).getroot()
    line_rate = float(root.attrib.get("line-rate", 0.0)) * 100.0
    branch_rate = float(root.attrib.get("branch-rate", 0.0)) * 100.0
    lines_covered = int(root.attrib.get("lines-covered", 0))
    lines_valid = int(root.attrib.get("lines-valid", 0))
    branches_covered = int(root.attrib.get("branches-covered", 0))
    branches_valid = int(root.attrib.get("branches-valid", 0))

    print(f"Overall: {line_rate:.1f}% lines ({lines_covered}/{lines_valid}), "
          f"{branch_rate:.1f}% branches ({branches_covered}/{branches_valid})")
    for package in root.findall(".//package"):
        name = package.attrib.get("name", "?")
        pkg_line = float(package.attrib.get("line-rate", 0.0)) * 100.0
        pkg_branch = float(package.attrib.get("branch-rate", 0.0)) * 100.0
        print(f"  {name}: {pkg_line:.1f}% lines, {pkg_branch:.1f}% branches")

    failures = []
    if line_rate < args.min_line:
        failures.append(f"line coverage {line_rate:.1f}% is below {args.min_line:.1f}%")
    if branch_rate < args.min_branch:
        failures.append(f"branch coverage {branch_rate:.1f}% is below {args.min_branch:.1f}%")
    if failures:
        for failure in failures:
            print(f"coverage: {failure}", file=sys.stderr)
        return 1
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
