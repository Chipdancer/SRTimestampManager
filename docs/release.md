# Build and release

The pipeline has one implementation, `scripts/Publish-Release.ps1`, and two ways to start
it: by hand and from `.github/workflows/release.yml`. Both produce the same archives, named
the same way, from the version in `Directory.Build.props`.

## The version

`<Version>` in `Directory.Build.props` is the one place the version is written. Raise it
(semantic versioning) for a release, and commit it on `main`.

```powershell
pwsh ./scripts/Publish-Release.ps1 -BuildOnly    # packages the current version
```

An explicit `-Version` must match `Directory.Build.props`; the script refuses a mismatch.
The tag is `v<version>`.

## The archives

One archive per runtime identifier, each containing the primary `srm` CLI and the standalone timestamp tools, so five archives:

```text
SynthRiderzManager-<rid>_v<version>.zip
```

`<rid>` is one of `win-x64`, `linux-x64`, `linux-arm64`, `osx-x64`, `osx-arm64`.
`<version>` replaces its dots with underscores, for example `_v1_6_1`.

Each archive holds self-contained single-file builds of `srm` and all four standalone timestamp tools
plus `sr_timestamp_mapping.json`, with `.pdb` files removed. The executables keep their
runtime identifier, for example `srm-linux-x64`, `SRDownloadAll-linux-x64`,
`SRTimestampFixer-linux-x64`, `SRTimestampFileGen-linux-x64`, and
`SRTimestampFixerFakeTimes-linux-x64`, or the `.exe` equivalents on Windows, so an
unpacked archive is self-describing.

`SHA256SUMS.txt` and `release-notes.md` are written next to the archives. Checksums use
the `sha256sum` format:

```sh
cd dist/release
sha256sum -c SHA256SUMS.txt
```

Linux and macOS archives store `0755` on every executable. `Compress-Archive` alone writes
`0644` and leaves the app unrunnable until `chmod +x`; the script corrects the mode after
packaging, and CI verifies it.

## Building by hand

```powershell
pwsh ./scripts/Publish-Release.ps1 -BuildOnly
```

This builds the solution, publishes all five archives, writes the checksums and notes to
`dist/release/`, and stops. It needs the .NET SDK only. `dist/` is ignored by Git.

## Publishing

Publishing means: create the tag, build, create or update the GitHub release, upload every
archive and `SHA256SUMS.txt`, and replace the notes.

### From GitHub

```sh
git tag v1.13.0
git push origin v1.13.0
```

`.github/workflows/release.yml` then verifies formatting and tests, builds the archives,
and publishes. A manual dispatch with the tag name republishes an existing tag, for example
after a failed upload; it never moves the tag.

Release notes come from the `## Version <version>` bullets in the README. When that
section has no bullets, the commit subjects since the previous tag are used.

### From a local machine

```powershell
pwsh ./scripts/Publish-Release.ps1 -Version 1.13.0
```

The script requires a clean worktree that includes `origin/main`, the .NET SDK, and an
authenticated GitHub CLI (`gh auth status`). It pushes `HEAD:main`, moves `v<version>` to
that commit, and creates or updates the release. It only pushes fast-forward updates to
`main`; retagging an existing version is intentional, so a release can be republished over
the same version.

### From CI without pushing

```powershell
pwsh ./scripts/Publish-Release.ps1 -Version 1.13.0 -NoPush -OutputDirectory dist/release
```

`-NoPush` requires the tag to exist and uses `GH_TOKEN` (or an authenticated `gh`) to
publish the release. This is the mode the workflow runs.

## Checking a release

- Every archive is attached, plus `SHA256SUMS.txt`.
- `sha256sum -c SHA256SUMS.txt` passes.
- The notes name the version and list the archives.
- On Linux or macOS, unzip an archive and run the executable without `chmod`.
- CI unpacks the Linux x64 archive and runs `srm-linux-x64 --version` as a packaging smoke test.
