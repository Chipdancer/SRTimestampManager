#!/usr/bin/env python3
"""Tests for the release artifact verifier."""

from __future__ import annotations

import hashlib
import sys
import tempfile
import unittest
import zipfile
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
import verify_release


class VerifyReleaseTests(unittest.TestCase):
    version = "9.8.7"

    def setUp(self) -> None:
        self.temporary = tempfile.TemporaryDirectory()
        self.directory = Path(self.temporary.name)
        self.assets: list[Path] = []
        for runtime in verify_release.RUNTIME_IDENTIFIERS:
            asset = self.directory / verify_release.expected_asset(self.version, runtime)
            self._write_archive(asset, runtime)
            self.assets.append(asset)
        self._write_checksums()
        self._write_notes()

    def tearDown(self) -> None:
        self.temporary.cleanup()

    def _write_archive(self, path: Path, runtime: str) -> None:
        extension = ".exe" if runtime == "win-x64" else ""
        with zipfile.ZipFile(path, "w") as archive:
            archive.writestr("sr_timestamp_mapping.json", "{}")
            for project in verify_release.PROJECTS:
                info = zipfile.ZipInfo(f"{project}-{runtime}{extension}")
                info.external_attr = 0o100755 << 16
                archive.writestr(info, "binary")

    def _write_checksums(self) -> None:
        lines = []
        for asset in self.assets:
            digest = hashlib.sha256(asset.read_bytes()).hexdigest()
            lines.append(f"{digest}  {asset.name}")
        (self.directory / "SHA256SUMS.txt").write_text(
            "\n".join(lines) + "\n", encoding="utf-8"
        )

    def _write_notes(self) -> None:
        lines = ["## Highlights", "", "- Test release.", "", "## Assets", ""]
        lines.extend(f"- `{asset.name}`" for asset in self.assets)
        (self.directory / "release-notes.md").write_text(
            "\n".join(lines) + "\n", encoding="utf-8"
        )

    def _failures(self) -> list[str]:
        failures: list[str] = []
        for runtime, asset in zip(verify_release.RUNTIME_IDENTIFIERS, self.assets):
            verify_release.verify_archive(asset, runtime, failures)
        verify_release.verify_checksums(self.directory, self.assets, failures)
        verify_release.verify_notes(self.directory, self.assets, failures)
        return failures

    def test_complete_artifact_set_passes(self) -> None:
        self.assertEqual([], self._failures())

    def test_missing_executable_fails(self) -> None:
        asset = self.assets[0]
        with zipfile.ZipFile(asset, "w") as archive:
            archive.writestr("sr_timestamp_mapping.json", "{}")

        failures = self._failures()

        self.assertTrue(any("missing SRDownloadAll" in failure for failure in failures))

    def test_checksum_mismatch_fails(self) -> None:
        (self.directory / "SHA256SUMS.txt").write_text(
            f"{'0' * 64}  {self.assets[0].name}\n", encoding="utf-8"
        )

        failures = self._failures()

        self.assertTrue(any("checksum mismatch" in failure for failure in failures))

    def test_missing_release_note_asset_fails(self) -> None:
        (self.directory / "release-notes.md").write_text(
            "## Highlights\n\n- Test.\n\n## Assets\n", encoding="utf-8"
        )

        failures = self._failures()

        self.assertTrue(any("release-notes.md: missing" in failure for failure in failures))

    def test_missing_archive_is_reported(self) -> None:
        self.assets[0].unlink()

        failures = self._failures()

        self.assertTrue(any("missing or empty" in failure for failure in failures))


if __name__ == "__main__":
    unittest.main()
