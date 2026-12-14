## What changed

<!-- One or two sentences. Say why, not just what. -->

## Checks

- [ ] `dotnet format SRTimestampManager.sln --verify-no-changes` passes
- [ ] `dotnet build SRTimestampManager.sln -c Release -warnaserror` passes
- [ ] `dotnet test SRTimestampManager.sln -c Release` passes
- [ ] `pwsh ./scripts/Publish-Release.ps1 -BuildOnly` passes when packaging changed
- [ ] The README and `docs/release.md` are updated when behavior or the release process changed
