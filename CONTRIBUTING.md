# Contributing

Thanks for helping. This page covers setup, the checks a change has to pass, and how a
release is made.

## Set up

Needs the .NET 10 SDK and Git. PowerShell 7 (`pwsh`) is needed only for the release script;
Windows PowerShell 5.1 works for `scripts/Install-GitHooks.ps1`.

```powershell
dotnet restore SynthRiderzManager.sln
pwsh ./scripts/Install-GitHooks.ps1
```

The hook installer points `core.hooksPath` at `.githooks`, so `pre-commit` checks the
solution before each commit. Git does not share hooks through a clone, so run the
installer once per working copy. Without PowerShell:

```sh
git config core.hooksPath .githooks
```

## The checks

Three things run the same checks, so a problem is reported by whichever runs first: the
pre-commit hook, the commands below, and CI.

```powershell
dotnet format SynthRiderzManager.sln --verify-no-changes   # formatting, style, analyzers
dotnet format analyzers SynthRiderzManager.sln --verify-no-changes
dotnet build SynthRiderzManager.sln -c Release -warnaserror
dotnet test SynthRiderzManager.sln -c Release
pwsh ./scripts/Publish-Release.ps1 -BuildOnly               # all five release archives
```

`-BuildOnly` writes the archives, `SHA256SUMS.txt`, and `release-notes.md` to
`dist/release/` and touches neither Git nor GitHub. Run it when packaging, the release
script, or a project file changes.

### Formatting and analyzers

`.editorconfig` is the lint baseline. It sets the whitespace rules `dotnet format`
enforces and the analyzer severities the build reports. A deliberate suppression has a
comment next to it; add one when you suppress a rule rather than working around it.

`dotnet format SynthRiderzManager.sln` applies the fixes it can. Do not hand-align code
the formatter will change back.

### Dependency and platform checks

Restore runs NuGet audit for direct and transitive packages. A known vulnerable package
fails the build as `NU1901` through `NU1904`. Pull requests also run GitHub dependency
review and fail on high-severity additions. CI runs the same test suite on Windows, macOS,
and Linux; a path or process check that only works on one platform is a bug.

### Tests

`tests/SynthRiderzManager.Tests` uses xUnit and covers timestamp parsing, console output
coloring, file helpers, the offline timestamp mappings, and the local database. Tests use
real files in a temporary directory and real objects; there are no mocks. Every change
that adds or modifies behavior must add or update tests in the same change. Add a test for
a bug fix, add functional and mocked-network tests when the changed path needs them, and
keep the suite green.

## Code style

Beyond what the linter enforces:

- **Names are spelled out.** `index`, `value`, `path`, `message`, `previous`, `current`,
  not `idx`, `val`, `p`, `msg`, `prev`, `cur`. The JSON models keep the API's snake_case
  property names because they are the wire format.
- **Comments explain why.** A comment earns its line by recording a decision, an
  invariant, a workaround, or a trade-off, not by restating the code.
- **Docstrings say what a method promises** and what it returns on failure.
- **Support Windows, macOS, and Linux.** Code that names a path, a program, or a library
  has to answer for all three; the published archives cover all five runtime identifiers.

## Releases

The version lives in one place: `<Version>` in `Directory.Build.props`. Do not raise it
unless you are making a release. See [docs/design.md](docs/design.md) for the agreed architecture and product decisions,
[docs/testing.md](docs/testing.md) for the test layers and coverage map, and
[docs/release.md](docs/release.md) for the archive names, the tag-driven workflow, and the
local release command.

## Commit messages

Prose that says why the change is needed. A subject line under about 70 characters, then
the reasoning in the body when it is not obvious.
