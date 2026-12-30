#!/usr/bin/env python3
"""Tests for the Cobertura coverage summary and floor check."""

from __future__ import annotations

import contextlib
import io
import sys
import tempfile
import unittest
from pathlib import Path
from unittest import mock

sys.path.insert(0, str(Path(__file__).resolve().parent))
import coverage_summary


class CoverageSummaryTests(unittest.TestCase):
    def setUp(self) -> None:
        self.temporary = tempfile.TemporaryDirectory()
        self.report = Path(self.temporary.name) / "coverage.cobertura.xml"

    def tearDown(self) -> None:
        self.temporary.cleanup()

    def write_report(
        self,
        line_rate: float = 0.80,
        branch_rate: float = 0.70,
        lines_covered: int | None = None,
        lines_valid: int = 100,
        branches_covered: int | None = None,
        branches_valid: int = 100,
    ) -> None:
        if lines_covered is None:
            lines_covered = round(line_rate * lines_valid)
        if branches_covered is None:
            branches_covered = round(branch_rate * branches_valid)
        self.report.write_text(
            f"""<?xml version="1.0" encoding="utf-8"?>
<coverage line-rate="{line_rate}" branch-rate="{branch_rate}"
          lines-covered="{lines_covered}" lines-valid="{lines_valid}"
          branches-covered="{branches_covered}" branches-valid="{branches_valid}">
  <packages>
    <package name="SynthRiderzManager.Core" line-rate="{line_rate}" branch-rate="{branch_rate}" />
  </packages>
</coverage>
""",
            encoding="utf-8",
        )

    def run_summary(self, *extra: str) -> tuple[int, str, str]:
        stdout = io.StringIO()
        stderr = io.StringIO()
        argv = ["coverage_summary.py", str(self.report), *extra]
        with mock.patch.object(sys, "argv", argv):
            with contextlib.redirect_stdout(stdout), contextlib.redirect_stderr(stderr):
                code = coverage_summary.main()
        return code, stdout.getvalue(), stderr.getvalue()

    def test_report_above_the_floor_passes(self) -> None:
        self.write_report()

        code, output, error = self.run_summary("--min-line", "68", "--min-branch", "60")

        self.assertEqual(0, code)
        self.assertIn("Overall: 80.0% lines (80/100), 70.0% branches (70/100)", output)
        self.assertIn("SynthRiderzManager.Core: 80.0% lines, 70.0% branches", output)
        self.assertEqual("", error)

    def test_line_coverage_below_the_floor_fails(self) -> None:
        self.write_report(line_rate=0.50)

        code, _, error = self.run_summary("--min-line", "68")

        self.assertEqual(1, code)
        self.assertIn("line coverage 50.0% is below 68.0%", error)

    def test_branch_coverage_below_the_floor_fails(self) -> None:
        self.write_report(branch_rate=0.40)

        code, _, error = self.run_summary("--min-branch", "60")

        self.assertEqual(1, code)
        self.assertIn("branch coverage 40.0% is below 60.0%", error)

    def test_both_floor_failures_are_reported(self) -> None:
        self.write_report(line_rate=0.10, branch_rate=0.10)

        code, _, error = self.run_summary("--min-line", "68", "--min-branch", "60")

        self.assertEqual(1, code)
        self.assertIn("line coverage 10.0% is below 68.0%", error)
        self.assertIn("branch coverage 10.0% is below 60.0%", error)

    def test_no_valid_lines_reports_complete_coverage(self) -> None:
        self.write_report(
            line_rate=0.0,
            branch_rate=0.0,
            lines_covered=0,
            lines_valid=0,
            branches_covered=0,
            branches_valid=0,
        )

        code, output, _ = self.run_summary("--min-line", "68", "--min-branch", "60")

        self.assertEqual(0, code)
        self.assertIn("Overall: 100.0% lines (0/0), 100.0% branches (0/0)", output)


if __name__ == "__main__":
    unittest.main()
