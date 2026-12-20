#!/usr/bin/env python3
"""Verify the archives produced by Publish-Release.ps1.

The same checks run in CI, the release workflow, and Test-BuildChanges.ps1 so a
packaging change cannot pass one path and fail another.
"""

from __future__ import annotations

import argparse
import hashlib
import os
import subprocess
import sys
import tempfile
import xml.etree.ElementTree as ET
import zipfile
from pathlib import Path

RUNTIME_IDENTIFIERS = ("linux-arm64", "linux-x64", "osx-arm64", "osx-x64", "win-x64")
PROJECTS = (
    "SRDownloadAll",
    "SRTimestampFixer",
    "SRTimestampFileGen",
    "SRTimestampFixerFakeTimes",
    "srm",
)


def repository_root() -> Path:
    return Path(__file__).resolve().parent.parent


def read_version() -> str:
    props = repository_root() / "Directory.Build.props"
    root = ET.parse(props).getroot()
    for element in root.iter("Version"):
        if element.text:
            return element.text.strip()
    raise SystemExit(f"{props} does not set a Version.")


def sha256(path: Path) -> str:
    digest = hashlib.sha256()
    with path.open("rb") as stream:
        for block in iter(lambda: stream.read(1024 * 1024), b""):
            digest.update(block)
    return digest.hexdigest()


def expected_asset(version: str, runtime: str) -> str:
    return f"SynthRiderzManager-{runtime}_v{version.replace('.', '_')}.zip"


def verify_archive(path: Path, runtime: str, failures: list[str]) -> None:
    if not path.is_file() or path.stat().st_size == 0:
        failures.append(f"{path.name}: missing or empty")
        return

    extension = ".exe" if runtime == "win-x64" else ""
    executables = [f"{project}-{runtime}{extension}" for project in PROJECTS]
    with zipfile.ZipFile(path) as archive:
        entries = {info.filename: info for info in archive.infolist()}
        if "sr_timestamp_mapping.json" not in entries:
            failures.append(f"{path.name}: missing sr_timestamp_mapping.json")
        for executable in executables:
            if executable not in entries:
                failures.append(f"{path.name}: missing {executable}")
                continue
            if runtime == "win-x64":
                continue
            mode = entries[executable].external_attr >> 16
            if mode & 0o777 != 0o755:
                failures.append(
                    f"{path.name}: {executable} mode is {oct(mode & 0o777)}, want 0o755"
                )


def verify_checksums(directory: Path, assets: list[Path], failures: list[str]) -> None:
    checksums_path = directory / "SHA256SUMS.txt"
    if not checksums_path.is_file():
        failures.append("SHA256SUMS.txt: missing")
        return

    expected = {path.name: sha256(path) for path in assets if path.is_file()}
    actual: dict[str, str] = {}
    for line_number, line in enumerate(
        checksums_path.read_text(encoding="utf-8").splitlines(), start=1
    ):
        if not line.strip():
            continue
        parts = line.split("  ", 1)
        if len(parts) != 2:
            failures.append(f"SHA256SUMS.txt:{line_number}: expected '<hash>  <file>'")
            continue
        digest, name = parts
        if name in actual:
            failures.append(f"SHA256SUMS.txt: duplicate entry for {name}")
        actual[name] = digest.lower()

    for name, digest in expected.items():
        if name not in actual:
            failures.append(f"SHA256SUMS.txt: missing {name}")
        elif actual[name] != digest:
            failures.append(f"SHA256SUMS.txt: checksum mismatch for {name}")
    for name in actual:
        if name not in expected:
            failures.append(f"SHA256SUMS.txt: unexpected entry {name}")


def verify_notes(directory: Path, assets: list[Path], failures: list[str]) -> None:
    notes_path = directory / "release-notes.md"
    if not notes_path.is_file():
        failures.append("release-notes.md: missing")
        return
    notes = notes_path.read_text(encoding="utf-8")
    if "## Highlights" not in notes or "## Assets" not in notes:
        failures.append("release-notes.md: missing Highlights or Assets section")
    for asset in assets:
        if asset.name not in notes:
            failures.append(f"release-notes.md: missing {asset.name}")


def smoke_test_linux(directory: Path, version: str, failures: list[str]) -> None:
    archive_path = directory / expected_asset(version, "linux-x64")
    if not archive_path.is_file():
        return
    with tempfile.TemporaryDirectory() as temporary:
        root = Path(temporary)
        with zipfile.ZipFile(archive_path) as archive:
            archive.extractall(root)
            for info in archive.infolist():
                mode = info.external_attr >> 16
                if mode:
                    (root / info.filename).chmod(mode)
        executable = root / "srm-linux-x64"
        if not executable.is_file():
            failures.append("linux-x64: srm-linux-x64 is missing after extraction")
            return
        try:
            actual = subprocess.check_output(
                [str(executable), "--version"], text=True, timeout=30
            ).strip()
        except (OSError, subprocess.SubprocessError) as error:
            failures.append(f"linux-x64: srm --version failed: {error}")
            return
        expected = f"SynthRiderzManager {version}"
        if actual != expected:
            failures.append(f"linux-x64: srm --version printed {actual!r}, want {expected!r}")
        try:
            help_text = subprocess.check_output(
                [str(executable), "--help"], text=True, timeout=30
            )
        except (OSError, subprocess.SubprocessError) as error:
            failures.append(f"linux-x64: srm --help failed: {error}")
            return
        for command in ("download", "cdn", "fix", "gen", "fake-times", "policy", "content", "report"):
            if command not in help_text:
                failures.append(f"linux-x64: help is missing {command}")
        for alias in PROJECTS[:-1]:
            alias_path = root / f"{alias}-linux-x64"
            if not alias_path.is_file():
                failures.append(f"linux-x64: missing {alias_path.name}")
                continue
            try:
                subprocess.check_output(
                    [str(alias_path), "--help"], text=True, timeout=30
                )
            except (OSError, subprocess.SubprocessError) as error:
                failures.append(f"linux-x64: {alias_path.name} --help failed: {error}")


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument(
        "--directory",
        default=str(repository_root() / "dist" / "release"),
        help="directory containing the release archives",
    )
    parser.add_argument(
        "--version",
        default=None,
        help="expected version; defaults to Directory.Build.props",
    )
    parser.add_argument(
        "--skip-smoke-test",
        action="store_true",
        help="skip running the packaged Linux CLI",
    )
    args = parser.parse_args()

    directory = Path(args.directory).resolve()
    version = args.version or read_version()
    failures: list[str] = []

    assets = [directory / expected_asset(version, runtime) for runtime in RUNTIME_IDENTIFIERS]
    if len(list(directory.glob("*.zip"))) != len(assets):
        failures.append(
            f"{directory}: expected {len(assets)} archives, found {len(list(directory.glob('*.zip')))}"
        )
    for runtime, asset in zip(RUNTIME_IDENTIFIERS, assets):
        verify_archive(asset, runtime, failures)
    verify_checksums(directory, assets, failures)
    verify_notes(directory, assets, failures)
    if not args.skip_smoke_test:
        smoke_test_linux(directory, version, failures)

    if failures:
        print("Release verification failed:", file=sys.stderr)
        for failure in failures:
            print(f"- {failure}", file=sys.stderr)
        return 1
    print(f"Verified {len(assets)} release archives for version {version}.")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
