# Testing strategy and coverage map

This page records how each part of SynthRiderzManager is tested, where the tests live, and
which paths still need a different kind of test. It is the checklist for adding a feature:
a new code path is not complete until its row in this map has the applicable test types.

## Test layers

| Layer | What it proves | How it runs |
| --- | --- | --- |
| Unit | Pure logic, parsing, validation, formatting, and state transitions | `dotnet test` (default) |
| Functional | A complete CLI or repository workflow using real temporary files and real objects | `dotnet test --filter "Category=Functional"` |
| Mocked network | Every HTTP request, retry, response shape, and failure path | `dotnet test --filter "Category=Network"` |
| Integration | Process locks, crash recovery, SynthDB writes, concurrent access, and file-system safety | `dotnet test` with real temporary databases and processes |
| Packaging | Release archives, checksums, executable bits, notes, and packaged CLI behavior | `scripts/verify_release.py` and the package CI job |

Rules:

- Every change that adds or modifies behavior must add or update tests in the same change.
  A production edit without test coverage is incomplete.
- Unit tests use real objects and temporary files. Do not mock application code.
- HTTP code is exercised through `TestHttpServer`, not through a mocked `HttpClient`.
- Functional tests call the same entry points users call.
- Integration tests use real SQLite files, real locks, and real child processes where the
  behavior depends on the operating system.
- Packaging tests build the actual release archives and inspect their contents.
- No live Synthriderz or torrent traffic is required in CI.

## Source coverage map

Legend: ✅ covered, ➖ not applicable, ⚠️ partial or manual gate.

### SRTimestampLib

| Area | Unit | Functional | Network | Integration | Evidence / remaining gap |
| --- | --- | --- | --- | --- | --- |
| `ConsoleOutput`, `Debug` | ✅ | ➖ | ➖ | ➖ | `ConsoleOutputTests` |
| `SRLogHandler` | ✅ | ✅ | ➖ | ➖ | `LoggingUnitTests`; progress-line wrapping, padding, colors, redirected output |
| `ConsoleCancellationScope` | ✅ | ➖ | ➖ | ✅ | `LoggingUnitTests`; first cancel is cooperative, second is ignored |
| `FileUtils` paths, copying, quarantine, timestamps | ✅ | ✅ | ➖ | ✅ | `FileUtilsTests`, `FileUtilsEdgeTests`, `SecurityHardeningTests` |
| `JsonStateFile` | ✅ | ✅ | ➖ | ✅ | `CoverageGapTests`; atomic replace, backup recovery, restore opt-out, invalid parent |
| `ApiCache` | ✅ | ➖ | ➖ | ✅ | `LocalDatabaseTests`, `VoteHistoryTests`; shared cache, single load on startup, vote identities and daily buckets, corrupt-primary recovery |
| `LocalDatabase` | ✅ | ✅ | ➖ | ✅ | `LocalDatabaseTests`, `LocalDatabaseEdgeTests`, `VoteHistoryTests`; indexes, archive cache, migration, concurrency, immutable map-type flags, vote history persistence |
| `InstallLock` | ✅ | ✅ | ➖ | ✅ | `InstallLockTests`; lock holder, second process, stale metadata recovery |
| `TempDirectoryScope` | ✅ | ➖ | ➖ | ✅ | `SecurityHardeningTests`; cleanup on dispose |
| `SynthRidersProcessGuard` | ✅ | ✅ | ➖ | ✅ | `SecurityHardeningTests`; process-name detection and write refusal |
| `CustomFileManager` discovery and filters | ✅ | ✅ | ➖ | ➖ | `FileManagerUnitTests`, `CustomFileManagerPolicyTests`; map/stage/playlist discovery, skip rules, policy skips and brute-force reporting, metadata cache |
| `DownloadPolicy` and `DownloadPolicyStore` | ✅ | ✅ | ➖ | ➖ | `DownloadPolicyTests`, `DownloadPolicyStoreTests`; type-scoped uploader blocks, content blocks, thresholds, overrides, reasons, round trip and corrupt-file fallback |
| `CustomFileManager` timestamps and mappings | ✅ | ✅ | ➖ | ✅ | `CustomFileManagerTimestampTests`, `LocalMapTimestampMappingsTests`; compact mapping, hash fallback, archive fallback |
| `CustomFileManager` SynthDB and markers | ✅ | ✅ | ➖ | ✅ | `CustomFileManagerMarkerTests`; automapper/unpublished markers, confirmed type flags survive sparse API responses, dry run, missing SynthDB, DRAFT IDs |
| Models | ✅ | ➖ | ➖ | ➖ | `MapItemTests`, `LocalMapTimestampMappingsTests`, `CoverageGapTests` |

### SRCustomLib

| Area | Unit | Functional | Network | Integration | Evidence / remaining gap |
| --- | --- | --- | --- | --- | --- |
| `HttpUtils` | ✅ | ✅ | ✅ | ➖ | `HttpUtilsTests`; retries, exhaustion, cancellation, permanent failures, streaming, size cap, truncated body |
| `ContentApiSource` | ✅ | ✅ | ✅ | ➖ | `ContentApiSourceTests`, `ContentApiErrorTests`; every endpoint, paged/bare-array rules, malformed/empty responses, query construction |
| `ContentDownloadManager` | ✅ | ✅ | ✅ | ✅ | `ContentDownloadManagerTests`; stage/avatar/playlist targets, published filtering, policy skips and brute-force reporting, vote history recording, dry run, response filenames, safe extensions, partial-file cleanup |
| `DownloadManagerZ` | ✅ | ✅ | ✅ | ➖ | `NetworkMockTests`, `DownloadManagerZTests`, `DownloadManagerMaintenanceTests`, `MapRepoFunctionalTests`, `CustomFileManagerPolicyTests`; pages, lookups, ID walks, downloads, duplicate conflicts, unpublished sync, draft cleanup, prefetch progress, source flag merge, policy skips and brute-force reporting |
| `DownloadManagerSyn` | ✅ | ✅ | ✅ | ➖ | `NetworkMockTests`, `MapRepoFunctionalTests`; injected page and download endpoints |
| `MapMetadataRepo` | ✅ | ✅ | ✅ | ➖ | `NetworkMockTests`; cache hit and Z-to-Syn fallback |
| `MagnetLinkRepo` | ✅ | ✅ | ✅ | ➖ | `NetworkMockTests`; remote cache, local fallback, magnet-change invalidation |
| `MapRepo` fallback selection | ✅ | ✅ | ✅ | ➖ | `MapRepoResultTests`, `MapRepoFunctionalTests`; merge rules and Z-to-Syn fallback |
| `MapRepo` torrent fallback | ⚠️ | ⚠️ | ➖ | ➖ | Path sanitization is unit-tested. Live tracker/torrent transfer remains a manual network gate. |
| `CustomMapRepoTorrent` | ⚠️ | ⚠️ | ➖ | ➖ | `TorrentPathTests` covers destination sanitization. The MonoTorrent engine and tracker paths need a live/manual test. |
| `DownloadResult`, `DownloadRange` | ✅ | ➖ | ➖ | ➖ | `DownloadRangeTests`, `MapRepoResultTests` |
| Content models | ✅ | ➖ | ➖ | ➖ | `ContentApiSourceTests`, `CoverageGapTests` |

### Applications

| Area | Unit | Functional | Network | Integration | Evidence / remaining gap |
| --- | --- | --- | --- | --- | --- |
| `srm` argument normalization and dispatch | ✅ | ✅ | ➖ | ➖ | `CliArgumentTests`, `CliFunctionalTests`; help, version, unknown command, directory-first order |
| `srm download --type` content mode | ✅ | ✅ | ✅ | ✅ | `CliFunctionalTests`, `ContentDownloadManagerTests`; help and invalid arguments, stage/avatar/playlist downloads, dry run, policy skips |
| `srm policy` | ✅ | ✅ | ➖ | ➖ | `CliFunctionalTests`, `DownloadPolicyStoreTests`; show, block/unblock uploader and content, threshold validation, persisted JSON |
| `srm report` | ✅ | ✅ | ➖ | ➖ | `CliFunctionalTests`, `VoteHistoryTests`; help, content-key parsing, empty cache, identity and bucket output |
| `SRDownloadAll` argument parsing and help | ✅ | ✅ | ➖ | ➖ | `CliFunctionalTests`; help, invalid combinations, missing directory |
| `SRDownloadAll` summary flow | ⚠️ | ✅ | ➖ | ➖ | `CliFunctionalTests`; empty-library summary. A full summary with real maps is still a gap. |
| `SRDownloadAll` download flow | ✅ | ✅ | ✅ | ➖ | `NetworkMockTests`, `MapRepoFunctionalTests` |
| `SRTimestampFixer` | ✅ | ✅ | ➖ | ✅ | `CliFunctionalTests`, `CustomFileManagerTimestampTests` |
| `SRTimestampFileGenerator` | ✅ | ✅ | ➖ | ➖ | `CliFunctionalTests`; help and argument rejection. Generating a mapping from a real map is still a gap. |
| `SRTimestampFixerFakeTimes` | ✅ | ✅ | ➖ | ✅ | `CliFunctionalTests`; help, invalid arguments, empty library |

### Scripts and release tooling

| Area | Unit | Functional | Network | Integration | Packaging | Evidence / gap |
| --- | --- | --- | --- | --- | --- | --- |
| `scripts/verify_release.py` | ✅ | ✅ | ➖ | ➖ | ✅ | `scripts/test_verify_release.py`, package CI |
| `scripts/Publish-Release.ps1` | ➖ | ✅ | ➖ | ➖ | ✅ | Package CI and release workflow |
| `scripts/coverage_summary.py` | ✅ | ✅ | ➖ | ➖ | ➖ | Coverage job; parse and threshold behavior |
| `scripts/Test-BuildChanges.ps1` | ➖ | ✅ | ➖ | ➖ | ✅ | Local build gate; calls the same checks as CI |
| `scripts/Install-GitHooks.ps1` | ➖ | ⚠️ | ➖ | ➖ | ➖ | Hook installation is a developer setup step; manual verification |

## CI wiring

`ci.yml` runs these layers separately:

- **Lint**: formatting, analyzers, warnings-as-errors.
- **Test matrix**: Ubuntu, Windows, and macOS; runs the full suite.
- **Network mocks**: `Category=Network`; no live site.
- **Functional**: `Category=Functional`; real CLI and repository flows.
- **Coverage**: collects Cobertura and enforces the floor.
- **Package**: builds all five archives and runs the release verifier.
- **Security**: NuGet audit, vulnerable/deprecated package listing, and dependency review.

`codeql.yml` builds the solution and runs the network mock suite before analysis.

## Current coverage

Latest local run:

```text
Overall: 62.9% lines (3851/6120), 54.2% branches (1960/3616)
```

The CI floor is **60% lines / 51% branches** (latest local run: 238 tests). Raise the floor when coverage rises; do not
lower it without a documented reason.

## Known gaps and manual gates

These are not deterministic CI tests:

- Live MonoTorrent tracker discovery and transfer.
- Real Synthriderz API availability and rate limits.
- OS-specific game-running detection beyond the current process-name test.
- SynthDB behavior while the real game is running.
- GUI and Quest application paths; those applications are deferred.
- Unity-conditional code; it is not compiled by the desktop solution.

When one of these becomes a shipped path, add a deterministic harness or a documented
manual gate before calling it complete.
