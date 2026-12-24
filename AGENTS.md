# Working on SynthRiderzManager

Read `CONTRIBUTING.md` first: setup, the checks, and the style rules. `docs/design.md`
records the agreed architecture and product decisions. `docs/testing.md` maps each code
path to its test layers. `docs/release.md` covers the archives and the release pipeline.
This file records what a fresh session gets wrong.

## The version is not yours to raise

`<Version>` in `Directory.Build.props` is the one place the version is written. Do not
change it, and do not create tags or releases, unless you have been asked for a release.
The release script refuses a `-Version` that does not match it.

## Content directory

`FileUtils.SynthCustomContentDir` checks `OverrideSynthCustomContentDir`, then the
`SYNTHRIDERS_UC` environment variable, then the platform candidates in
`GetDefaultSynthCustomContentDirCandidates`. Add a new install location there rather than
hardcoding another path.

## The checks

```powershell
dotnet format SynthRiderzManager.sln --verify-no-changes
dotnet format analyzers SynthRiderzManager.sln --verify-no-changes
dotnet build SynthRiderzManager.sln -c Release -warnaserror
dotnet test SynthRiderzManager.sln -c Release
dotnet test SynthRiderzManager.sln -c Release --coverage --coverage-output coverage.cobertura.xml --coverage-output-format cobertura --results-directory coverage
python3 scripts/coverage_summary.py coverage/coverage.cobertura.xml --min-line 68 --min-branch 60
pwsh ./scripts/Publish-Release.ps1 -BuildOnly
```

`dotnet format` is the source of truth for whitespace and style. Run it rather than
editing alignment by hand. Analyzer suppressions live in `.editorconfig`, each with a
reason.

## Shared state

`InstallLock.AcquireOrNull` guards every entry point that writes shared data. `srm` reaches
it through the command entry points. `LocalDatabase` serializes access and saves through
a temporary file plus backup; do not bypass either layer when adding a command.

Per-installation state lives under `<ContentRoot>/SynthRiderzManager/`; `library.sqlite`
holds the installed map and content-file records for that content root. Shared state lives
in `%APPDATA%\SynthRiderzManager\` on Windows (`~/.config/SynthRiderzManager/` on Linux and
`~/Library/Application Support/SynthRiderzManager/` on macOS); `api-cache.sqlite` holds API
availability, markers, vote history, mapper history, removed-item tombstones, and other
cross-installation caches. Both databases use normalized tables, primary keys, indexes, and
backups, not a single JSON row. The local library is `library.sqlite`, the shared API cache
is `api-cache.sqlite`, and the library policy is `policy.json`.

`ContentType` plus `ContentPage<T>` describe the shared Synthriderz content envelope, and
`ContentApiSource` maps a type to `/api/<segment>` and reads a page. Add new content
downloads through that source instead of hardcoding another endpoint.

## Persisted state names

State files use the current product name: `policy.json`, `library.sqlite`,
`api-cache.sqlite`, and `SynthRiderzManager.lock`. Rename source projects, namespaces, and
classes freely; keep these persisted names stable unless the change includes a state
migration.

## The pipeline

`.github/workflows/ci.yml` runs on every push to `main` and every pull request: lint,
test, and a full five-archive package build. It publishes nothing.

`.github/workflows/release.yml` runs on a `v*` tag or a manual dispatch naming an existing
tag. It re-runs the checks, builds the archives, writes `SHA256SUMS.txt` and
`release-notes.md`, and creates or updates the GitHub release. The tag is made by hand:
`git tag v1.20.0 && git push origin v1.20.0`.

`scripts/Publish-Release.ps1` is the only packaging implementation. `-BuildOnly` stops
after the archives; `-NoPush` publishes an existing tag without pushing Git (what CI
uses); with neither, it pushes `main`, moves the tag, and publishes from the local machine.

## Packaging details that bite

- `Compress-Archive` writes every zip entry as `0644`. The script restores `0755` on
  each platform-named executable in Linux and macOS archives; without it the app cannot run
  after unzipping. CI checks the mode.
- Archives are named `SynthRiderzManager-<rid>_v<version with underscores>.zip` and hold
  `srm`, `srm-download`, and `srm-fix`. Each keeps its runtime identifier, for example
  `srm-download-linux-x64`.
- `-BuildOnly` writes to `dist/release/`, which is ignored by Git. A release run uses a
  temporary directory for its intermediates.

## Tests

`tests/SynthRiderzManager.Tests` is part of the solution. Every code change that adds or
changes behavior must add or update tests in the same change; a production edit without
test coverage is incomplete. Tests use real files in temporary directories and real
objects, not mocks. `FileUtils.OverrideSynthCustomContentDir` is
static, so test classes run one at a time
(`[assembly: Parallelization(Mode = ParallelMode.None)]`).

## Ask first

Bumping the version, deleting or rewriting a release or a tag, changing a workflow's
triggers or permissions, and adding a package dependency.
