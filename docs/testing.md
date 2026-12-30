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

### SynthRiderzManager.Core

| Area | Unit | Functional | Network | Integration | Evidence / remaining gap |
| --- | --- | --- | --- | --- | --- |
| `ConsoleOutput`, `Debug` | ✅ | ➖ | ➖ | ➖ | `ConsoleOutputTests`; log severity colors, colored key/value output, and `RowColorAlternator` base/dark alternation, color-change reset, explicit reset, and no-dark-shade fallback. `DownloadManagerMaintenanceTests` verifies archive cleanup rows alternate through `IRowLogHandler`. `LocalDatabaseTests` verifies save progress reports completion and elapsed time. |
| `NumberFormatter`, `Pluralize` | ✅ | ✅ | ➖ | ➖ | `NumberFormatterTests`, CLI tests; locale grouping, two-decimal scores, invariant API parsing |
| `ConsoleLogHandler` | ✅ | ✅ | ➖ | ➖ | `LoggingUnitTests`; progress-line wrapping, padding, colors, redirected output |
| `ConsoleCancellationScope` | ✅ | ➖ | ➖ | ✅ | `LoggingUnitTests`; first cancel is cooperative, second is ignored |
| `FileUtils` paths, copying, quarantine, timestamps | ✅ | ✅ | ➖ | ✅ | `FileUtilsTests`, `FileUtilsEdgeTests`, `SecurityHardeningTests`; includes SHA-256 and one-pass SHA-256/MD5 output and missing-file handling |
| `ContentTypeCatalog`, `ContentFileExtensions` | ✅ | ✅ | ➖ | ➖ | `ContentTypeCatalogTests`; one complete descriptor per type, API/CDN alignment, route capabilities, SynthDB table names, classic avatar fallback, and every primary/alternate folder |
| `JsonStateFile`, `SqliteStateFile` | ✅ | ✅ | ➖ | ✅ | `CoverageGapTests`; atomic replace, SQLite JSON-state round trip and backup recovery, restore opt-out, invalid parent |
| `SqliteDatabaseStore` | ✅ | ➖ | ➖ | ✅ | `SqliteSchemaTests`, `ReleaseEngineeringTests`, `LocalDatabaseTests`, `ContentOverrideTests`, `TimestampResolverTests`; normalized tables, schema v9, cached content-file MD5 and modification time, timestamp provenance JSON, content metadata snapshots, resolved timestamps, metadata overrides, map version history, backup restore |
| `ApiCache` | ✅ | ➖ | ➖ | ✅ | `LocalDatabaseTests`, `SqliteSchemaTests`, `ReleaseEngineeringTests`, `VoteHistoryTests`, `MapperHistoryTests`, `ContentOverrideTests`, `TimestampResolverTests`; shared cache, single load on startup, content metadata snapshots including CDN listing metadata, resolved timestamps, title, artist, mapper, stage name, and stage author overrides, vote and mapper identities and daily buckets, schema migration, corrupt-primary recovery |
| `LocalDatabase` | ✅ | ✅ | ➖ | ✅ | `LocalDatabaseTests`, `LocalDatabaseEdgeTests`, `SqliteSchemaTests`, `ReleaseEngineeringTests`, `VoteHistoryTests`, `MapperHistoryTests`, `StateSchemaTests`; normalized library tables, indexes, archive cache, schema migration, concurrency, immutable map-type flags, vote and mapper history persistence, content-file records, SHA-256/MD5 hash index and lookup, path moves with preserved identity, MD5 cache invalidation by length and modification time, same-ID duplicate-hash replacement across archive folders, multiple IDs sharing one hash, duplicate version-key dedupe, timestamps, map versions, tombstones, shared/per-installation root selection |
| `InstallLock` | ✅ | ✅ | ➖ | ✅ | `InstallLockTests`; lock holder, second process, stale metadata recovery |
| `TempDirectoryScope` | ✅ | ➖ | ➖ | ✅ | `SecurityHardeningTests`; cleanup on dispose |
| `SynthRidersProcessGuard` | ✅ | ✅ | ➖ | ✅ | `SecurityHardeningTests`; process-name detection and write refusal |
| `CustomFileManager` discovery and filters | ✅ | ✅ | ➖ | ➖ | `FileManagerUnitTests`, `CustomFileManagerPolicyTests`; map/stage/playlist discovery, hash-first map filtering so a renamed map is not re-downloaded, missing-file detection, skip rules, policy skips including cached star/hot mapper rules, brute-force reporting, metadata cache |
| `DownloadPolicy` and `DownloadPolicyStore` | ✅ | ✅ | ➖ | ➖ | `DownloadPolicyTests`, `DownloadPolicyStoreTests`; type-scoped uploader blocks, content blocks, thresholds, star/hot mapper rules, persistent convert/Automapper skip defaults, per-run include overrides, and library overrides layered over global policy, overrides, reasons, schema migration, round trip and corrupt-file fallback |
| `CustomFileManager` timestamps | ✅ | ✅ | ➖ | ✅ | `CustomFileManagerTimestampTests`, `ReleaseEngineeringTests`; metadata-gated archive fallback, nested-subdirectory scanning, cached API timestamps, CDN/archive comparison, stale API state cleared for archived/draft files, provenance, fallback progress counts, unsupported-root SynthDB-only behavior |
| `SynthArchiveReader`, `TimestampSelector` | ✅ | ➖ | ➖ | ✅ | `ReleaseEngineeringTests`; metadata validation, mismatch rejection, unvalidated metadata recorded and selected as a lower-priority source without API `uploaded_at`, metadata-gated other-file fallback, API-first precedence, `track.data.json` old-version selection, CDN fallback, and archive fallback |
| `TimestampResolver` | ✅ | ➖ | ➖ | ✅ | `TimestampResolverTests`; first accepted value is persisted and reused, state provenance is restored, and separate versions of one map keep separate timestamps |
| `MapVersionHelper` | ✅ | ➖ | ➖ | ➖ | `ReleaseEngineeringTests`; unversioned files are version 1, `vN` parsing, versioned filename construction |
| `ContentRootProbe`, `StateSchema` | ✅ | ➖ | ➖ | ✅ | `ContentRootProbeTests`, `StateSchemaTests`; timestamp/rename probes, cleanup, persisted root state, invalidation and re-probe, schema migration |
| `ContentRootResolver` | ✅ | ✅ | ➖ | ➖ | `CliArgumentTests`, `ContentRootResolverTests`; modern parent, `SynthRidersUC`, classic root, `CustomSongs`, game-root rebasing, and trailing-quote normalization and detection |
| `MapperCacheSync` | ✅ | ✅ | ✅ | ✅ | `MapperHistoryTests`; paged `/api/beatmappers` reads, short pages followed by total/page count, failure handling, daily history, shared-cache persistence |
| `CustomFileManager` SynthDB and markers | ✅ | ✅ | ➖ | ✅ | `CustomFileManagerMarkerTests`, `SongMarkerTests`; published ` Z-` markers, ` U-`/` R-`/` Dr`/` DRAFT`/` !Z!` formatting, 21-character title truncation, version and `-A`/`-BS`/`-ABS` flags, current marker replacement when a map changes status and idempotency, stale-row deletion, marker-based type recovery, confirmed type flags survive sparse API responses, API title precedence over corrupt archive titles, encrypted-metadata repair, unvalidated-track reporting, stage `StagesCache.date_created` writes, dry run, missing SynthDB, DRAFT IDs |
| `CustomFileManager` SynthDB metadata review | ✅ | ✅ | ➖ | ✅ | `SynthDbMetadataReviewTests`, `CliFunctionalTests`; map `song_name`/`author`/`beatmapper` and stage norm/spin name and author differences, marker stripping, spin-stage preference, per-file override persistence, `srm override --detect --yes` |
| Models | ✅ | ➖ | ➖ | ➖ | `MapItemTests`, `CoverageGapTests` |

### SynthRiderzManager.Content

| Area | Unit | Functional | Network | Integration | Evidence / remaining gap |
| --- | --- | --- | --- | --- | --- |
| `HttpUtils` | ✅ | ✅ | ✅ | ➖ | `HttpUtilsTests`; retries, exhaustion, cancellation, permanent failures, streaming, size cap, truncated body |
| `ContentApiSource` | ✅ | ✅ | ✅ | ➖ | `ContentApiSourceTests`, `ContentApiErrorTests`, `SynthriderzApiFixtureTests`; every endpoint, paged/bare-array rules, individual item routes, captured fixture parsing with no unmapped top-level fields, mapper paging validation, malformed/empty responses, query construction |
| `ContentFileNameBuilder`, `StageFileIdentity`, `StageLibraryProfile`, `StageTemplateSelection` | ✅ | ➖ | ➖ | ➖ | `ContentFileNameBuilderTests`, `StageSelectionTests`; stage title/version/creator/template names, compact version suffixes, platform and template inference from PC, Android, mounted, modern, and classic roots, policy round trips, and first-download cache provenance. |
| `ContentFileReconciler` | ✅ | ➖ | ➖ | ✅ | `ContentFileReconcilerTests`; descriptor-driven stage layout, rename matches by SHA-256, record identity and timestamp preservation, duplicate-hash registration under the existing content ID, API-cache first-download hash recovery, cached and embedded stage ID/name/creator/variant-hash matching, unmanaged files, exact duplicate-stage removal, distinct-version retention, and no rename behavior |
| `ContentDownloadManager` | ✅ | ✅ | ✅ | ✅ | `ContentDownloadManagerTests`; catalog-driven targets and filenames, stage/avatar/playlist targets, current and legacy PC/Quest stage selection, size-based platform reuse, normalized avatar and playlist names, legacy-stage skips, live progress, published/draft filtering, policy skips and brute-force reporting, vote history and content-file recording with SHA-256/MD5/length/modification time, current-identity reuse, older-version replacement at a renamed path, installed-content and reused-file timestamp refresh, tombstone recheck, dry run, response filenames, safe extensions, partial-file cleanup |
| `CdnCatalog` | ✅ | ➖ | ✅ | ➖ | `CdnArchiveTests`; paginated S3 listing, continuation tokens, per-type prefixes and extensions, safe key validation, non-map rejection |
| `CdnBulkDownloader` | ✅ | ✅ | ✅ | ✅ | `CdnArchiveTests`; latest-version default, stage platform variants, publication filtering, raw mode without a status provider, `--all-versions`, `--ids`, ID ranges, size/ETag verification, partial cleanup, resume-by-size, live `srm cdn mirror --dry-run` for map 6463 and stage 174 |
| `CdnStatusProvider` | ✅ | ➖ | ✅ | ➖ | `CdnRepositoryInstallerTests`; live API publication classification and 404 removal for maps and non-map item endpoints |
| `CdnRepositoryInstaller` | ✅ | ✅ | ✅ | ✅ | `CdnRepositoryInstallerTests`; published/draft/unpublished/removed routing, old-version and `OLD_DRAFTS` routing, newer-draft retention beside the published version, `track.data.json` timestamps for old versions, CDN `LastModified` fallback, highest-version fallback without the API timestamp, unknown-filename rename, missing-metadata creation, missing-only reuse, metadata-repaired map reuse despite size changes, same-hash version ordering, multi-ID shared-hash indexing, moves, `UNPUBLISHED` and `REMOVED` copies, removed-map timestamp repair, unknown-status skip, dry-run missing-file and removed-ID reporting, ignored-candidate counts |
| `CdnContentInstaller` | ✅ | ✅ | ✅ | ✅ | `CdnContentInstallerTests`; stage platform variants, live-folder writes, renamed-variant reuse without re-downloading, forced replacement targets, content-file records with cached MD5, timestamp application after the local save |
| `CdnMirrorBackfiller` | ✅ | ✅ | ✅ | ✅ | `CdnMirrorBackfillTests`; maps from active and archive folders, stages, avatars, playlists, metadata-ID lookup for renamed maps, existing-target skip, `--overwrite`, `--type`, dry-run without mirror creation, ID-less skip |
| `ApiContentArchiver` | ✅ | ✅ | ✅ | ➖ | `CdnArchiveTests`; avatar and playlist API collection reads, download routing, archive layout, response-name fallback |
| `SynthriderzDownloadManager` | ✅ | ✅ | ✅ | ➖ | `NetworkMockTests`, `SynthriderzDownloadManagerTests`, `DownloadManagerMaintenanceTests`, `MapRepoFunctionalTests`, `CustomFileManagerPolicyTests`; pages, lookups, ID walks with SQLite confirmed-missing cache reuse, removed-item tombstones, downloads, explicit superseded-version archiving, old-draft routing, newer-draft retention, manual old-version preservation, identical-archive cleanup, duplicate conflicts, removed-copy preservation, active-copy cleanup for republished IDs, including when no `REMOVED` copy remains, unpublished sync, draft cleanup, prefetch progress, source flag merge, policy skips and brute-force reporting |
| `SynplicityDownloadManager` | ✅ | ✅ | ✅ | ➖ | `NetworkMockTests`, `MapRepoFunctionalTests`; injected page and download endpoints |
| `MapSearchMetadataRepo` | ✅ | ✅ | ✅ | ➖ | `NetworkMockTests`, `MapMetadataMergeTests`; cache hit, Synthriderz-to-Synplicity fallback, partial metadata merge, case-insensitive filenames |
| `MagnetLinkRepo` | ✅ | ✅ | ✅ | ➖ | `NetworkMockTests`; remote cache, local fallback, magnet-change invalidation |
| `MapRepo` fallback selection | ✅ | ✅ | ✅ | ➖ | `MapRepoResultTests`, `MapRepoFunctionalTests`, `CliFunctionalTests`; merge rules, empty-difficulty normalization, Synthriderz-only default, and opt-in `--synplicity`/`--torrent` |
| `MapRepo` torrent fallback | ⚠️ | ⚠️ | ➖ | ➖ | Opt-in via `--torrent`; path sanitization is unit-tested. Live tracker/torrent transfer remains a manual network gate. |
| `CustomMapRepoTorrent` | ✅ | ⚠️ | ➖ | ➖ | `TorrentPathTests`, `TorrentCleanupTests`; destination sanitization, SHA-256 verification helper, empty-file cleanup. Live tracker/torrent transfer remains a manual network gate. |
| `DownloadResult`, `DownloadRange` | ✅ | ➖ | ➖ | ➖ | `DownloadRangeTests`, `MapRepoResultTests` |
| Content models | ✅ | ➖ | ➖ | ➖ | `ContentApiSourceTests`, `CoverageGapTests` |

### Applications

| Area | Unit | Functional | Network | Integration | Evidence / remaining gap |
| --- | --- | --- | --- | --- | --- |
| `srm` argument parsing and dispatch | ✅ | ✅ | ➖ | ➖ | `CliArgumentTests`, `CliFunctionalTests`; help, version, unknown command, leading-directory normalization, `--ids` range parsing, `ContentRootResolver` modern/classic detection, and `CliArgumentErrors` unknown/missing/invalid/repeated/unexpected/incompatible diagnostics with multiple errors per run |
| `srm download --type` content mode | ✅ | ✅ | ✅ | ✅ | `CliFunctionalTests`, `ContentDownloadManagerTests`; help and invalid arguments, comma-separated and repeated types, beatmap default, stage/avatar/playlist downloads, stage platform and legacy-stage options, dry run, policy skips |
| `srm cdn` | ✅ | ✅ | ✅ | ✅ | `CdnArchiveTests`, `CdnRepositoryInstallerTests`, `CdnContentInstallerTests`, `CdnMirrorBackfillTests`, `CdnLocalMirrorTests`, `CliFunctionalTests`; help, named invalid arguments, paginated listing, `install`, `mirror`, and `backfill` subcommands, `--type` for maps/stages/avatars/playlists, API fallback for avatars/playlists, `--all`, `--include-drafts`, `--include-unpublished`, `--all-versions`, `--raw`, `--ids`, `--source` across maps/stages/avatars/playlists, resume, size/ETag checks, partial cleanup, local library-to-mirror copy, local-mirror install without the CDN or API |
| `srm policy` | ✅ | ✅ | ➖ | ➖ | `CliFunctionalTests`, `DownloadPolicyStoreTests`; show, block/unblock uploader and content, threshold and mapper-rule validation, persisted JSON |
| `srm report` | ✅ | ✅ | ✅ | ➖ | `CliFunctionalTests`, `VoteHistoryTests`, `MapperHistoryTests`; help, content-key parsing, empty cache, vote identity/bucket output, timestamp provenance and publication uncertainty, tombstone and non-map local-file output, mapper list/username/id selectors, automatic refresh for an uncached selector, stale-cache warning, locale-aware counts, injected mapper refresh, and refresh failure |
| `srm override` | ✅ | ✅ | ➖ | ✅ | `ContentOverrideTests`, `CliFunctionalTests`; help, title/mapper replacement, partial updates, persistence across reload, clear-to-restore, and cached map reads |
| `srm content recheck` | ✅ | ✅ | ➖ | ✅ | `CliFunctionalTests`, `ContentDownloadManagerTests`; positional `<type>:<id>`, directory before or after the key, tombstone clearing, invalid arguments, map probe path, `--recheck-removed` |
| `srm report summary` | ✅ | ✅ | ➖ | ➖ | `CliFunctionalTests`, `MapAvailabilityReport`; republished maps, removed Synthriderz maps, separate removed drafts, unconfirmed previously published maps, not-checked maps, never-on-site maps, available-map exclusion, category selection/suppression, content-root-once and relative-path output, numeric ID sorting, `--verbose`, directory before the command, help |
| `srm download` argument parsing and help | ✅ | ✅ | ➖ | ➖ | `CliFunctionalTests`; `--since`, `--scan-all`, `--ids`, `--reconcile`, `--move-old-versions`, scan-only flag validation, missing directory, named `--all`/`--since` conflict, `--override-policy` without `--reason`, and unknown/unexpected flag reporting |
| `srm download --reconcile` flow | ✅ | ✅ | ➖ | ➖ | `CliFunctionalTests`, `ReleaseEngineeringTests`; empty-library reconcile, removed and unconfirmed categories, cached type-marker fallback, newer-draft retention, published-newer draft archiving, and a real local map through `ArchiveSummary.Print` |
| `srm download` map flow | ✅ | ✅ | ✅ | ➖ | `NetworkMockTests`, `MapRepoFunctionalTests`; published-only default, `--include-drafts`, `--include-unpublished`, and `--all-versions` CDN reuse |
| `srm-fix` (`SynthRiderzManager.Timestamps`) | ✅ | ✅ | ➖ | ✅ | `CliFunctionalTests`, `CustomFileManagerTimestampTests`, `CustomFileManagerMarkerTests`; resolved timestamps, `--fix-song-names` SynthDB repair, `--type` filtering, stage timestamp retries, and content-type-aware pending replay |

### Scripts and release tooling

| Area | Unit | Functional | Network | Integration | Packaging | Evidence / gap |
| --- | --- | --- | --- | --- | --- | --- |
| `scripts/verify_release.py` | ✅ | ✅ | ➖ | ➖ | ✅ | `scripts/test_verify_release.py`, package CI |
| `scripts/Publish-Release.ps1` | ➖ | ✅ | ➖ | ➖ | ✅ | Package CI and release workflow |
| `scripts/coverage_summary.py` | ✅ | ✅ | ➖ | ➖ | ➖ | `scripts/test_coverage_summary.py`; report parsing, line and branch floors, and the no-valid-lines case |
| `scripts/Test-BuildChanges.ps1` | ➖ | ✅ | ➖ | ➖ | ✅ | Local build gate; calls the same checks as CI |
| `scripts/Install-GitHooks.ps1` | ➖ | ⚠️ | ➖ | ➖ | ➖ | Hook installation is a developer setup step; verified manually on 2026-12-17 (`core.hooksPath=.githooks`, executable hook) |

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
Overall: 79.1% lines (16129/20378), 69.9% branches (8079/11557)
```

The CI floor is **68% lines / 60% branches** (latest local run: 746 tests, 79.1% lines / 69.9% branches). Raise the floor when coverage rises; do not
lower it without a documented reason.

## Known gaps and manual gates

These are not deterministic CI tests:

- Live MonoTorrent tracker discovery and transfer.
- OS-specific game-running detection beyond the current process-name test.
- SynthDB behavior while the real game is running.
- Game-specific encrypted `.synth` samples; standard ZipCrypto/AES entries are covered by a
  SharpZipLib fixture, but a non-standard game container or key derivation is unverified.
- GUI and Quest application paths; those applications are deferred.
- Unity-conditional code; it is not compiled by the desktop solution. The 1.9.0 review
  fixed a duplicate request construction there, but a Unity build is still required to
  compile it.

Manual gates performed locally:

- `srm report mapper --refresh` against the live Synthriderz API: 622 mapper records
  fetched across the paged endpoint and written to the shared cache.
- Full `srm download --reconcile --dry-run` against a real `.synth` file: identified the
  map and reported `Current beatmaps: 1`.
- `srm cdn mirror ... --all-versions` against the live CDN for map 6463: listed two
  stored versions and downloaded both, then skipped both on a second run by size. The live
  listing is an external service, so the automated tests use `TestHttpServer`.
- `srm cdn mirror --type stages --ids 174` against the live CDN: listed both the PC
  `.stage` and Quest `.stagequest` variants, downloaded both, then skipped both on a
  second run by size.
- `srm cdn mirror --type avatars --ids 113` and `--type playlists --ids 3209`: built
  `models/avatars/113/MichuPup.vrm` and `playlists/3209/Video Game & 8 Bit.playlist`
  through the API download routes.
- `srm cdn install --dry-run` against a live library: classified CDN IDs through the API
  and reported routing without writing files. The API and listing are external services, so
  automated tests use `TestHttpServer` plus a deterministic status provider.
- `srm cdn install --type stages --ids 174`, `--type avatars --ids 113`, and
  `--type playlists --ids 3209` against a temporary library: wrote both stage variants to
  `CustomStages`, the avatar to `CustomAvatars`, and the playlist to `CustomPlaylists`,
  then skipped the stage files on a second run.
- `scripts/Install-GitHooks.ps1`: set `core.hooksPath=.githooks` and made the hook
  executable.

Manual gates to run for 1.22.2:

- Run `srm cdn mirror` into a temporary directory, then run
  `srm cdn install <library> --type all --source <mirror>` with networking unavailable:
  verify maps, stages, avatars, and playlists install from the local layout.
- Run `srm cdn install <library> --source <mirror> --dry-run`: verify each file that would
  be downloaded or replaced is listed, no database or content file is created, and a file
  whose bytes already match is not listed.
- Rename an installed stage, avatar, or playlist without changing its bytes, then rerun
  `srm cdn install --source`: verify the renamed file is recognized by SHA-256, not listed
  as a change, and not downloaded again.
- Run `srm cdn backfill <library> --source <mirror> --dry-run`: verify every planned asset
  is listed, each content section prints its source and destination roots once, rows use
  relative paths, targets with different content appear in the skipped section with
  reasons, byte-identical targets under any name are counted as present, and no `Would
  copy` rows appear.
- Run a beatmap download with `--verbose`: verify queued and downloaded rows alternate
  shades, the final progress line shows the full count, and no blank lines surround the
  `Saved local database` row.
- Run a duplicate cleanup with `--verbose`: verify each section names the mirror or library
  directory once and every removed or kept row shows only the path relative to it.
- Run a parallel CDN download with `--verbose`: verify both live progress lines stay below
  each completed item and never overwrite it.
- Run a local-mirror install with `--dry-run`: verify scanning, planning, and reconciliation
  rows appear before the final plan, and no progress block is left behind.
- Run a local-mirror install with `--dry-run` against a timestamp-repaired library:
  verify existing maps are kept without `--overwrite`, kept paths are summarized unless
  `--verbose` is set, and no source/target pair appears twice.
- Mirror a playlist whose name contains Windows-invalid characters: verify the file uses a
  safe name and falls back to `playlist-<id>.playlist` when the name is empty.
- Put a map and a byte-identical 32-hex-hash-suffixed copy in `OLD_DRAFTS`, then run
  `srm fix --archive-drafts`: verify the hash copy is removed, the plain name remains, and
  `library.sqlite` points at the kept file.
- On Windows PowerShell, run `srm cdn mirror "D:\Mirror\" -type all --all --dry-run` and
  `srm cdn mirror "D:\Mirror" -type all --all --dry-run`: verify neither form swallows the
  options and all four content types are listed.
- Run `srm cdn mirror D:\Mirror --type maps --raw --ids 6463 --dry-run`: verify there is no
  `Checking SynthRiderz availability` line and the CDN file is selected.
- Remove one known map, stage, avatar, and playlist from a mirror, then run
  `srm cdn backfill <library> --source <mirror> --dry-run` and without `--dry-run`:
  verify the missing assets are reported and copied into `beatmaps/`, `models/stages/`,
  `models/avatars/`, and `playlists/`, while byte-identical mirror files stay unchanged,
  including with `--overwrite`.
- `srm cdn install --type maps --all-versions` for a map with several drafts and published
  versions: verify each `OLD_DRAFTS`/`OLD_VERSIONS` file gets its own `track.data.json`
  timestamp, and that the CDN `LastModified` time is used only when track data is absent.
- Rename an installed stage, avatar, and playlist, then run the matching content install:
  verify the record follows the new path, the user filename stays unchanged, and no duplicate
  remote-named file appears. Rename a map, then run a map download: verify the API hash
  prevents a re-download.
- For a map whose API filename is missing from the CDN listing, verify the highest-version
  fallback uses its own archive timestamp, not the current API `published_at` value.
- `srm download --reconcile` with a newer draft and a published version in `CustomSongs`:
  verify both stay active, older drafts move to `OLD_DRAFTS`, and older published versions
  move to `OLD_VERSIONS`.
- `srm download --scan-all` without `--move-old-versions`: verify an old version copied
  manually into `CustomSongs` stays there. Repeat with `--move-old-versions` and verify it
  moves.

When one of the remaining manual gates becomes a shipped path, add a deterministic
harness or a documented manual gate before calling it complete.
