# SynthRiderzManager design decisions

Status: living decision record. This document records decisions we have agreed on so
later work can refer to one place instead of re-litigating them.

When a decision changes, update its entry and say what it supersedes. Do not silently
change behavior that contradicts this document. Version bumps, tags, and releases remain
separate decisions; see `docs/release.md`. The test layers and the source coverage map
live in `docs/testing.md`.

## Decision index

| ID | Decision | Status |
| --- | --- | --- |
| D01 | Product is SynthRiderzManager; primary executable is `srm` | Fixed |
| D02 | No command aliases or one-to-one flag aliases; composite selection shorthands are explicit | Fixed |
| D03 | One shared core with thin platform adapters | Fixed |
| D04 | Releases are self-contained for five runtime identifiers | Fixed |
| D05 | Version lives only in `Directory.Build.props` | Fixed |
| D06 | Content items and local files have separate identities | Fixed |
| D07 | Vote identity is one site version of one content item | Fixed |
| D08 | Vote history is local, public, and bucketed | Fixed |
| D09 | A vote identity can own many local file hashes | Fixed |
| D10 | Mapper cache uses bucketed history | Fixed |
| D11 | Uploader block list is local and content-type scoped | Fixed |
| D12 | Download policy decisions report explicit reasons | Fixed |
| D13 | Brute-force modes bypass policy but not safety checks | Fixed |
| D14 | “Removed” means the whole item is gone, not one version | Fixed |
| D15 | Partial downloads are never registered as variants | Fixed |
| D16 | Draft is a collapsed status, never “published draft” | Fixed |
| D17 | Quest distribution is a sideloaded APK | Fixed |
| D18 | Quest content model is modern only | Fixed |
| D19 | Quest uses direct shared storage with user consent | Fixed |
| D20 | Quest GUI is a 2D panel plus foreground service | Fixed |
| D21 | The service owns the queue; the panel is a view | Fixed |
| D22 | Quest live mode never writes SynthDB | Fixed |
| D23 | Deferred SynthDB changes are queued and reconciled | Fixed |
| D24 | Quest notifications are native and opt-in where appropriate | Fixed |
| D25 | Auto-launch is off by default and includes auto-download | Fixed |
| D26 | Unknown game-running state means no auto-launch | Fixed |
| D27 | Steam Frame uses the Android APK where supported | Fixed |
| D28 | GameInstallRoot, ContentRoot, and ManagerRoot are separate | Fixed |
| D29 | ContentRoot directly contains the content directories | Fixed |
| D30 | Modern and classic layouts have distinct avatar directories | Fixed |
| D31 | Shared state lives in `%APPDATA%/SynthRiderzManager/`; per-installation state lives in `<ContentRoot>/SynthRiderzManager/` | Fixed |
| D32 | Manager databases use `.sqlite`, not `.sqldb` | Fixed |
| D33 | Timestamp capability belongs to the storage root | Fixed |
| D34 | Per-file timestamp state records desired and applied values | Fixed |
| D35 | Normal downloads do not bulk-rewrite timestamps | Fixed |
| D36 | The game requires an in-game content refresh for new files | Fixed |
| D37 | Desktop remains single-writer and crash-safe | Fixed |
| D38 | API cache and installed-map state are separate on desktop | Fixed |
| D39 | Content API shapes are per type, not assumed uniform | Fixed |
| D40 | Map downloads use Z, with Synplicity and torrent as opt-in fallbacks | Fixed |
| D41 | Duplicate-hash handling is conservative | Fixed |
| D42 | Network access uses shared retries, timeouts, and caps | Fixed |
| D43 | Downloads are path-contained, streamed, and cleaned up | Fixed |
| D44 | Tests use real objects; HTTP is exercised through a local server | Fixed |
| D45 | Network paths are covered by mock tests in CI and CodeQL | Fixed |
| D46 | Coverage is measured and gated | Fixed |
| D47 | One packaging implementation owns release artifacts | Fixed |
| D48 | CI builds packages; only tags publish releases | Fixed |
| D49 | Release assets are verified before upload | Fixed |
| D50 | Formatting, analyzers, and warnings-as-errors are mandatory | Fixed |
| D51 | Security scanning and dependency review are part of CI | Fixed |
| D52 | GUI framework is Avalonia-first with a fallback plan | Proposed |
| D53 | GUI/Quest/Desktop application builds are deferred | Deferred |
| D54 | Every code path has documented test layers | Fixed |
| D55 | Stage, avatar, and playlist downloads share the download verb | Fixed |
| D56 | Timestamp capability is re-probed after a failed write | Fixed |
| D57 | Empty filters and short API pages do not truncate work | Fixed |
| D58 | Unity HTTP paths mirror desktop behavior | Fixed |
| D59 | Persistent state falls back to a writable directory | Fixed |
| D60 | Report republished, removed, unpublished, unconfirmed, archive-candidate, on-site, private-draft, and never-on-site maps separately | Fixed |
| D61 | Manager databases use normalized tables linked by content keys and indexed site IDs | Fixed |
| D62 | Timestamp provenance is recorded and reported per file | Fixed |
| D63 | Stage timestamps are written to `StagesCache` when the table exists | Fixed |
| D64 | CDN archives use the bucket listing for maps and stages, and the API for avatars and playlists | Fixed |
| D65 | CDN install routes maps into archive folders and non-map content into its live folders | Fixed |
| D66 | API cache records CDN listing timestamps and old versions use track data before CDN and archive metadata | Fixed |
| D67 | Newer drafts stay active with the latest published version, and old versions move only on an explicit flag or a newer download | Fixed |
| D68 | Old-version timestamps prefer the newest `track.data.json` entry, and only an exact API filename match may use the current API timestamp | Fixed |
| D69 | SynthDB metadata edits can be reviewed and promoted to local API-cache overrides per file | Fixed |
| D70 | CLI argument errors name the offending flags, expected values, and conflict reasons | Fixed |
| D71 | Console colors are semantic, and bulk row lists alternate base and dark shades | Fixed |
| D72 | Non-map content identity is hash-first, so renames keep their record and avoid duplicate downloads | Fixed |
| D73 | A local library can backfill missing archive files into an existing CDN mirror | Fixed |
| D74 | A local CDN mirror can install content without the network | Fixed |
| D75 | Stage installs follow the target layout and never mix legacy and current variants | Fixed |
| D76 | Downloaded content gets a stable Z-style filename, with first-download provenance in the API cache | Fixed |
| D77 | Content downloads prefer cached API metadata and call the API only for missing IDs or files | Fixed |
| D78 | Cancellation is cooperative and exits without an unhandled exception | Fixed |
| D79 | Reconciliation adopts a known hash or cached stage identity, and verbose stage warnings name the stage identity | Fixed |
| D80 | Stage downloads select current or legacy PC/Quest files from API metadata and reuse existing platform files | Fixed |
| D81 | Stage reconciliation recognizes embedded IDs without API metadata and removes only byte-identical same-platform duplicates | Fixed |
| D82 | Downloaded stage files use the title, optional release version, creator, site ID, and template label | Fixed |
| D83 | Stage platform and template defaults come from the content root, policy, then explicit flags; `--all` selects every variant unless overridden | Fixed |
| D84 | Database cleanup reports each removed entry, the total removed, and elapsed time | Fixed |
| D85 | One content-type descriptor owns API, CDN, library, naming, and SynthDB capabilities; pending SynthDB writes are content-type aware | Fixed |

## Implementation status

This is the implementation view of the decisions above. `Fixed` in the decision index
means the decision is agreed; it does not mean the code is complete. Status values:

- **Implemented** — code, tests, and documentation are present for the desktop product.
- **Partial** — the desktop path exists, but a designed sub-behavior or platform adapter
  is missing.
- **Outstanding** — designed but not implemented.
- **Deferred** — intentionally postponed with the GUI/Quest work.
- **Proposed** — a direction is chosen but implementation has not started.

| Decision | Capability | Status | Evidence / remaining work |
| --- | --- | --- | --- |
| D01 | Product name and `srm` CLI | Implemented | `src/SynthRiderzManager.Cli/Program.cs`, `CliFunctionalTests` |
| D02 | No command or one-to-one flag aliases; composite shorthands are explicit | Implemented | `srm` help, `Program.NormalizeArguments`, `CdnCommandOptions`, and `CliFunctionalTests`; `srm cdn --all` is a documented three-flag shorthand, not a one-to-one alias; standalone executables remain separate builds |
| D03 | One shared core | Implemented desktop; Quest adapter deferred | `SynthRiderzManager.Core`, `SynthRiderzManager.Content`, `SynthRiderzManager.Cli`; Quest adapter not started |
| D04 | Five self-contained archives | Implemented | `scripts/Publish-Release.ps1`, package CI |
| D05 | Version only in `Directory.Build.props` | Implemented | Build and release scripts read it |
| D06 | Separate content and file identities | Implemented | `MapMetadata` for maps; `ContentFileRecord` for stages, avatars, and playlists |
| D07 | Vote identity is site version of content | Implemented | `ApiCache.RecordVoteObservation`, `VoteHistoryTests` |
| D08 | Local bucketed vote history | Implemented | `VoteHistoryBucket`, `srm report` |
| D09 | One vote identity with many local hashes | Implemented | `ContentFileRecord.VoteIdentityId` and `FileRole`; local map rows keyed by site ID and hash |
| D10 | Mapper cache and history | Implemented | `MapperCacheSync`, `srm report mapper`, `MapperHistoryTests` |
| D11 | Type-scoped uploader block list | Implemented | `DownloadPolicyStore`, `srm policy` |
| D12 | Explicit policy reasons | Implemented | `PolicyReasonCodes`, policy tests |
| D13 | Brute-force bypasses policy, not safety | Implemented | `--all` and override paths keep path/stream checks |
| D14 | Removed-item tombstones and recheck | Implemented | `ContentTombstone`, `LocalDatabase.MarkContentRemoved`, `srm content recheck`, `--recheck-removed` |
| D15 | Partial downloads are never registered | Implemented | Partial temp files and install tests |
| D16 | Draft is a collapsed status | Implemented | `ContentStatus`, `ContentItem.is_draft`, `MapMetadata.IsDraft`; filename inference remains a fallback |
| D17 | Quest sideloaded APK | Deferred | Quest work is deferred by D53 |
| D18 | Quest modern-only content model | Deferred | Quest work is deferred by D53 |
| D19 | Quest direct shared storage with consent | Deferred | Quest work is deferred by D53 |
| D20 | Quest 2D panel and foreground service | Deferred | Quest work is deferred by D53 |
| D21 | Quest service owns the queue | Deferred | Quest work is deferred by D53 |
| D22 | Quest live mode never writes SynthDB | Deferred | Quest work is deferred by D53 |
| D23 | Deferred SynthDB queue and reconciliation | Implemented desktop; Quest deferred | `PendingSynthDbUpdate`, `ApplyPendingSynthDbUpdates`, `library.sqlite` schema v9; Quest work is deferred by D53 |
| D24 | Quest native notifications | Deferred | Quest work is deferred by D53 |
| D25 | Quest auto-launch and auto-download | Deferred | Quest work is deferred by D53 |
| D26 | Unknown game state means no auto-launch | Deferred | Quest work is deferred by D53 |
| D27 | Steam Frame uses the Android APK | Deferred | Validation is part of the Quest work |
| D28 | Separate GameInstallRoot, ContentRoot, ManagerRoot | Implemented desktop; Quest adapter deferred | `ContentRootProbe`, `FileUtils`; Quest resolver not started |
| D29 | ContentRoot directly contains content directories | Implemented desktop | `FileUtils` modern/classic layout selection; `ContentRootResolver` rebases game roots onto `SynthRidersUC` |
| D30 | Distinct modern and classic avatar directories | Implemented | `FileUtils.CustomAvatarsPath` |
| D31 | Split shared and per-installation manager roots | Implemented desktop; Quest adapter deferred | `FileUtils.GetPersistentFolder` is `%APPDATA%/SynthRiderzManager`; `GetLocalManagerFolder` is `<ContentRoot>/SynthRiderzManager` |
| D32 | Manager databases use `.sqlite` with normalized tables | Implemented desktop; Quest adapter deferred | `library.sqlite` and `api-cache.sqlite` use typed tables, keys, and indexes; old JSON state rows migrate on load |
| D33 | Timestamp capability belongs to the root | Implemented | `ContentRootProbe`, `ContentRootState`, D56 |
| D34 | Per-file timestamp state | Implemented | `TimestampState`, timestamp tests |
| D35 | Normal downloads do not bulk-rewrite timestamps | Implemented | `srm-download` updates only newly added files unless `--refresh-timestamps` |
| D36 | In-game content refresh is required | Implemented | Downloads print the required completion notice; the in-game refresh remains a documented manual player action |
| D37 | Single writer and crash safety | Implemented | `InstallLock`, atomic JSON writes, SQLite transactions, SynthDB guard |
| D38 | Desktop API cache and library DB are separate | Implemented | `ApiCache`, per-library `LocalDatabase` |
| D39 | Content API shapes are per type | Implemented | `ContentApiSource`, paged and bare-array tests |
| D40 | Map fallback Z with opt-in Synplicity and torrent | Implemented | `MapRepo`, `--synplicity`, `--torrent`, fallback tests, D57 |
| D41 | Conservative duplicate-hash handling | Implemented | `ResolveDuplicateHashConflicts` tests |
| D42 | Shared retries, timeouts, and caps | Implemented | `HttpUtils`, retry and size-cap tests, D58 |
| D43 | Path-contained, streamed, cleaned-up downloads | Implemented | `HttpUtils`, `FileUtils`, security tests |
| D44 | Real objects and local HTTP server | Implemented | Test harness and test-layer rules |
| D45 | Network mock coverage in CI and CodeQL | Implemented | `.github/workflows/ci.yml`, `codeql.yml` |
| D46 | Measured and gated coverage | Implemented | `scripts/coverage_summary.py`, CI coverage job |
| D47 | One packaging implementation | Implemented | `scripts/Publish-Release.ps1` |
| D48 | CI builds packages; tags publish | Implemented | `ci.yml`, `release.yml` |
| D49 | Verified release assets | Implemented | `scripts/verify_release.py` |
| D50 | Formatting, analyzers, warnings-as-errors | Implemented | `dotnet format`, analyzer build, pre-commit hook |
| D51 | Security scanning and dependency review | Implemented | CodeQL, NuGet audit, dependency review |
| D52 | Avalonia-first GUI | Proposed | No GUI project yet |
| D53 | GUI/Quest/Desktop application builds deferred | Deferred | Work stops before the GUI and Quest applications |
| D54 | Documented test layers for every path | Implemented | `docs/testing.md` |
| D55 | Stage, avatar, and playlist downloads | Implemented | Downloads, vote identities, and local `ContentFileRecord` entries are written together |
| D56 | Re-probe timestamp capability after failure | Implemented | `LocalDatabase.InvalidateContentRootState`, probe tests |
| D57 | Empty filters and short pages do not truncate work | Implemented | `MapRepo.NormalizeDifficulties`, mapper paging tests |
| D58 | Unity HTTP paths mirror desktop | Implemented by inspection | Removed a duplicate `UnityWebRequest.Get`; Unity code is not compiled in desktop CI |
| D59 | Writable persistent-state fallback | Implemented | `FileUtils.GetPersistentFolder` falls back to the temp directory |
| D60 | Availability report with draft subcategories | Implemented | `MapAvailabilityReport`, `srm report summary`, `CliFunctionalTests`; removed drafts are separate from removed and unpublished maps |
| D61 | Relational manager data model | Implemented | `SqliteDatabaseStore`, `SqliteSchemaTests`; normalized tables, keys, indexes, and old JSON-state migration |
| D62 | Timestamp provenance, metadata snapshots, and version history | Implemented | `TimestampState`, `ContentMetadataSnapshot`, `map_versions`, `srm report`; API cache records CDN metadata |
| D63 | Stage timestamps write `StagesCache` | Implemented | `CustomFileManager.UpdateSynthDbContentTimestamps`, `ContentDownloadManager` refresh path, stage SynthDB tests |
| D64 | CDN archive mirror and content coverage | Implemented | `CdnCatalog`, `CdnBulkDownloader`, `ApiContentArchiver`, `CdnStatusProvider`, `srm cdn`, `CdnArchiveTests` |
| D65 | CDN live-library install | Implemented | `CdnRepositoryInstaller`, `CdnContentInstaller`, `ContentDownloadManager`, `srm cdn install`, installer tests |
| D66 | CDN metadata in the API cache and track-data-first old-version timestamps | Implemented | `ApiCache.RecordCdnMetadata`, `TimestampSelector`, `CdnRepositoryInstaller`, `ReleaseEngineeringTests` |
| D67 | Draft retention and explicit old-version moves | Implemented | `ArchiveSummary`, `SynthriderzDownloadManager`, `CdnRepositoryInstaller`, `srm download --move-old-versions`, `ReleaseEngineeringTests`, `DownloadManagerMaintenanceTests`, `CdnRepositoryInstallerTests` |
| D68 | Track-data timestamp preference and API-current filename matching | Implemented | `SynthArchiveReader`, `TimestampSelector`, `CdnRepositoryInstaller`, `ReleaseEngineeringTests`, `CdnRepositoryInstallerTests` |
| D69 | SynthDB metadata review and per-file overrides | Implemented | `CustomFileManager.FindSynthDbMetadataChanges`, `srm override --detect`, `SynthDbMetadataReviewTests`, `CliFunctionalTests` |
| D70 | Named CLI argument diagnostics | Implemented | `CliArgumentErrors`, `CdnCommandOptions`, `CliArgumentTests`, `CliFunctionalTests`; named unknown, missing-value, invalid-value, repeated, unexpected, and incompatible flags accumulate in one run |
| D71 | Semantic console palette and alternating row shades | Implemented | `ConsoleOutput`, `RowColorAlternator`, `ConsoleOutputTests`; bulk rows alternate base/dark shades without changing text or redirected output |
| D72 | Hash-first content identity and rename preservation | Implemented | `LocalDatabase` hash index, `ContentFileReconciler`, `ContentDownloadManager`, `CdnContentInstaller`, `CustomFileManager.FilterOutExistingMaps`, `ContentFileReconcilerTests`, `ContentDownloadManagerTests`, `CdnContentInstallerTests`, `FileManagerUnitTests`; renames keep records and filenames, unknown files stay unmanaged, duplicates are reported, and a renamed map is not downloaded again |
| D73 | Library-to-mirror backfill | Implemented | `CdnMirrorBackfiller`, `srm cdn backfill`, `CdnMirrorBackfillTests`; local-only copy of missing assets into bucket paths |
| D74 | Local-mirror install | Implemented | `CdnCatalog.ForLocalMirror`, `LocalCdnStatusProvider`, `srm cdn install --source`, `CdnLocalMirrorTests`; installs maps, stages, avatars, and playlists without the CDN or API |
| D75 | Stage installs follow the target layout | Implemented | `CdnContentInstaller`, `StageVariantPolicy`, `CdnContentInstallerTests` |
| D76 | Stable Z-style filenames and first-download provenance | Implemented | `ContentFileNameBuilder`, `CdnContentInstaller`, `ContentDownloadManager`, filename tests |
| D77 | Cached API metadata and API only for missing IDs or files | Implemented | `ContentDownloadManager`, `ContentMetadataSnapshot`, content download tests |
| D78 | Cooperative cancellation without an unhandled exception | Implemented | `ConsoleCancellationScope`, `CliFunctionalTests`, cancellation tests |
| D79 | Hash- or stage-identity reconciliation | Implemented | `ContentFileReconciler`, `ContentFileReconcilerTests` |
| D80 | Current and legacy stage file selection | Implemented | `ContentDownloadManager`, `CdnContentInstaller`, stage selection tests |
| D81 | Stage reconciliation and duplicate cleanup | Implemented | `ContentFileReconciler`, `CdnContentInstallerTests` |
| D82 | Stage title, release version, creator, site ID, and template label | Implemented | `ContentFileNameBuilder`, `ContentFileNameBuilderTests` |
| D83 | Stage platform and template defaults | Implemented | `StageLibraryProfile`, `StagePlatformSelection`, `StageTemplateSelection`, `ContentCommand` |
| D84 | Database cleanup reporting | Implemented | `ProgressReporter`, database cleanup tests |
| D85 | One content-type descriptor and content-type-aware deferred writes | Implemented | `ContentTypeCatalog`, `ContentTypeDescriptor`, `ContentTypeCatalogTests`, `CustomFileManagerMarkerTests`, `SqliteSchemaTests`; one profile owns API, CDN, folder, filename, capability, and SynthDB facts; pending stage timestamps replay through `ApplyPendingSynthDbUpdates` |
| D86 | One application-level progress model | Implemented | `ProgressReporter`, `ProgressLogTests`, `LoggingUnitTests`, download tests; status, detail, permanent events, phases, summaries, completion, and close share one live/redirected contract. All CLI, content, download, database, archive, and retry clients use it; no direct progress or row-rendering APIs remain. |
| D87 | Version banner and append-only debug output | Implemented | `Program`, `ConsoleLogHandler`, `ProgressLogTests`, `CliFunctionalTests`; every invocation prints `SynthRiderzManager <version>` first, and `--debug` enables verbose logs while appending progress updates instead of rewriting rows. |
| D88 | Timestamped rolling file logs | Implemented | `FileLogWriter`, `FileUtils.GetLogFolder`, `PathDisplay`, `FileLogWriterTests`; one `srm-YYYY-MM-DD_HHmmss.log` per run under local application data, retaining at most the newest 10 logs and removing logs older than 30 days. |
| D89 | Level tags identify non-default rows and severity | Implemented | `ConsoleLogHandler`, `ProgressLogTests`; baseline output stays unprefixed, `--verbose` adds `[INFO]` rows, `--debug` appends progress rows without changing their level labels, warnings carry `[WARN]`, and errors carry `[ERROR]` on the error stream. Warning rows alternate yellow/dark yellow; error rows alternate red/dark red. |
| D90 | Verbose progress parity | Implemented | `ConsoleLogHandler`, `DownloadAllCommand`, `TimestampFixerCommand`, `CustomFileManager`, `ProgressLogTests`; `--verbose` labels verbose-only progress and diagnostics while leaving baseline rows plain, and unchanged timestamp status rows are suppressed. |
| D91 | Debug includes verbose rows | Implemented | `ConsoleLogHandler`, `ProgressLogTests`; `--debug` keeps verbose `[INFO]` rows and appends progress updates as `[INFO]` rows; routine progress detail is not treated as debug output, and empty progress slots are not prefixed. |
| D92 | Finalization reports completed phases | Implemented | `ProgressReporter`, `DownloadAllCommand`, `ProgressLogTests`; timestamp, SynthDB insert, pending-update, and save work each own a verbose progress block that logs its start and completion with elapsed time, and post-download cleanup reports stage status in every mode. |
| D93 | Retry attempts use a request progress block | Implemented | `HttpUtils`, `HttpUtilsTests`; the first transient failure opens a request progress block, each retry is a detail/status row, and success or exhausted failure closes the block with elapsed time and the attempt count. |
| D94 | Content downloads use the beatmap progress model | Implemented | `ContentDownloadManager`, `ProgressReporter`, `ContentDownloadManagerTests`, `ProgressLogTests`; stage, avatar, and playlist downloads share the same live status, permanent per-item rows, and warning-safe block rendering as beatmaps. `srm fix --type` limits timestamp repair and pending SynthDB updates to the selected content types. |

## 1. Product and CLI

### D01 — Product name and primary executable

The product is **SynthRiderzManager**. The primary executable is **`srm`** with:

```text
srm download [directory] [options]
srm content [directory] --type <types> [options]
srm cdn install [directory] --source <mirror> [options]
srm cdn mirror <directory> [options]
srm cdn backfill [library] --source <mirror> [options]
srm content recheck <type>:<id> [directory]
srm fix [directory] [--type <types>]
srm policy [command]
srm report <type>:<id>
srm report mapper [username|user-id] [--refresh] [directory]
srm report summary [directory]
srm override <type>:<id> [options]
srm override --detect [directory] [--yes]
srm --version
srm --help
```

### D02 — No command or one-to-one flag aliases

The CLI has one name for each command and option. There are no old command aliases,
no one-to-one flag aliases, and no `/?` help alias. A documented composite shorthand that
selects several independent flags at once is not an alias: `srm cdn --all` means
`--all-versions --include-drafts --include-unpublished`, and `srm download --all` keeps its
separate scan meaning. The optional `[directory]` may appear before the command or anywhere
among its options; `Program.NormalizeArguments` moves a leading directory after the command.
Standalone executables remain separate builds, but `srm` is the supported interface.

### D03 — One shared core

The intended layering is:

- `SynthRiderzManager.Core`: filesystem helpers, local state, logging, locking, timestamps, and
  SynthDB access.
- `SynthRiderzManager.Content`: Synthriderz API and CDN listing access, download managers, metadata,
  magnet links, torrents, and map repositories.
- `src/SynthRiderzManager.Cli` and the standalone command executables: entry-point adapters.
- `tests/SynthRiderzManager.Tests`: the shared test project.

Platform-specific code belongs behind interfaces. Avoid duplicating product logic in a
GUI, Quest, or desktop shell.

### D04 — Distribution

Desktop releases are self-contained, single-file builds for:

```text
win-x64
linux-x64
linux-arm64
osx-x64
osx-arm64
```

Quest is distributed separately as a sideloaded APK.

### D05 — Version ownership

`<Version>` in `Directory.Build.props` is the only version source. Do not bump it, create
a tag, or publish a release unless the task explicitly asks for a release. The release
script refuses a version that does not match the build property.

## 2. Content and file identity

### D06 — One content item, many files

A content item and a local file are different things.

```text
content_key = site + content_type + site_id
content_key -> many content_files
```

Each local file has its own identity and metadata:

```text
content_files
  file_id
  content_key
  file_sha256
  file_length
  platform
  mode
  type
  stage_file_id
  relative_path
  status
  is_primary
  first_seen_at_utc
  last_seen_at_utc
```

Consequences:

- A stage may have PC and Android files plus normal, spin, and experience variants.
- A map may have a canonical installed copy plus archived, modified, or duplicate copies.
- A playlist or avatar may have duplicate local copies.
- A partially downloaded stage may have only some variants.
- A site version may exist locally under more than one path.

Do not force one hash per content item, and do not make `file_sha256` part of the vote
identity.

### D07 — Vote identity

A vote identity represents one site version of one content item.

```text
content_vote_identity
  vote_identity_id       PRIMARY KEY
  content_key            -- site + content_type + site_id
  site_hash              -- map hash where available
  site_version
  site_updated_at_utc
  first_seen_at_utc
  last_seen_at_utc
  is_current
  file_set_hash          -- optional derived convenience value
```

Rules:

- Maps include `site_hash`.
- Stages, avatars, and playlists use `site_version` and `site_updated_at_utc` when no
  site hash exists.
- A site update creates a new `vote_identity_id` for the new site hash/version.
- A vote identity may have zero, one, or many local files.
- A missing local file does not remove the identity or its history.

### D08 — Vote cache and history

The vote cache is a **local cache of publicly visible vote information**. It keeps
bucketed history, not only the latest value.

```text
content_vote_history
  content_key
  vote_identity_id
  bucket_start_utc
  upvote_count
  downvote_count
  vote_diff
  score
  rating
  download_count
  previous_checked_at_utc
  observed_at_utc
  last_observed_at_utc
  PRIMARY KEY (content_key, vote_identity_id, bucket_start_utc)
```

Votes belong to the site content version, not to a particular local file. History remains
attached to `content_key` for long-term trends and to `vote_identity_id` for exact-version
analysis.

Implemented in the shared API cache as daily UTC buckets. `srm report <content-key>` shows
the current version, its buckets, and, for maps, the local files attached to the content
ID. Map metadata is recorded when the API metadata cache is populated; stage, avatar, and
playlist metadata is recorded during content downloads.

### D09 — Files attached to a vote identity

```text
content_vote_identity_files
  vote_identity_id
  local_file_id
  file_role              -- map | stage_pc_normal | stage_quest_normal | avatar | playlist
  stage_id
  stage_file_id
  platform
  mode
  type
  relative_path
  file_sha256
  file_length
  local_status           -- installed | modified | missing | duplicate | archived
  is_primary
  first_seen_at_utc
  last_seen_at_utc
  PRIMARY KEY (vote_identity_id, local_file_id)
```

Indexes: `vote_identity_id`, `file_sha256`, `content_key`.

Rules:

- Multiple hashes can represent platform/mode variants of one stage.
- Multiple hashes can represent duplicate or modified copies of one map.
- A modified file gets `local_status = modified`; keep the last known downloaded hash.
- A renamed file keeps its hash and updates `relative_path`.
- Votes are counted once for the content item, not once per file.
- Corrupt or partial files are never valid installed variants.

Optional derived value:

```text
file_set_hash = SHA-256(
  ordered list of:
    file_role
    stage_file_id
    platform
    mode
    type
    file_sha256
)
```

This is a comparison convenience, not the primary identity.

### D10 — Mapper cache

Mapper data uses `/api/beatmappers` (paged envelope) and keeps bucketed history using the
same local-cache approach as votes. The user id is the Synthriderz account and the mapper
id is the beatmapper profile id; both are stored because the policy block list targets the
account. Reports show current values, links to the account and mapper profiles, average
downloads per beatmap, the site hotness score with the star/hot flags to two decimal
places, and trend buckets. An empty cache or an uncached selector refreshes automatically.
A cache older than seven days prints a recommendation to run `--refresh`.

### D11 — Uploader block list

The uploader block list is local and scoped by content type. A block entry identifies a
site user and the content types it applies to, so blocking a mapper does not silently
block stages or avatars by the same user unless requested.

### Reporting

Reports show the content identity, site version, attached local files, current votes, and
history range. Example:

```text
map 342
  site version: 328
  site hash:    fa767f...
  local files:
    A  installed  primary  CustomSongs/342-....synth
    B  modified            CustomSongs/342-....synth
    A  duplicate           OLD_VERSIONS/342-....synth
  votes: 40 up / 10 down
  history: 2026-12-01 through 2026-12-14
```

Vote history stays stable while any number of local hashes are attached to the same vote
identity.

### D16 — Statuses and drafts

```text
is_draft == true -> status = draft
```

Statuses:

- `published`: `published == true`, draft false.
- `unpublished`: `published == false`, draft false.
- `draft`: `is_draft == true`.
- `removed`: the entire item was confirmed removed.
- `unknown`: status unavailable.

A draft is never treated as published. Do not create a separate “published draft” state.
`ContentItem.Status` collapses the flags, and content downloads skip drafts unless
unpublished items are explicitly included. Filename inference remains a fallback for old
metadata that has no `is_draft` field.

### D14 — Removed items

“Removed” means the entire object was deleted from Synthriderz, not merely that one version
changed. On confirmed removal:

```text
status = removed
do_not_check = true
removed_at_utc = ...
```

Never check it again automatically. Require an explicit override:

```text
srm content recheck map:342
srm download --recheck-removed ...
```

Do not tombstone a version update as removed. Tombstones are written only after a
confirmed missing response for an item that was installed or previously confirmed
available. `srm content recheck` clears a tombstone and probes the item again;
`--recheck-removed` does the same for a download run.

### D15 — Partial downloads

Partial files are not variants.

- Download to a per-run temp file or `.partial` path.
- Never register a partial file in the library.
- Never count it as an installed variant.
- Clean stale partials on startup.
- If a partial is found in a content directory, mark it corrupted and redownload.
- Only move a fully validated file into place.

## 3. Download policy

### D12 — Policy reasons

Normal downloads apply configured policy, including:

- uploader block list;
- content block list;
- downvote ratio;
- star/hot mapper rules;
- vote, rating, and download thresholds.

Every skip or rejection reports an explicit reason. The exact thresholds are configuration,
not hardcoded product constants.

Implemented: uploader blocks (scoped by content type), content blocks, downvote ratio,
minimum upvotes, minimum vote difference, minimum downloads, minimum rating, and
star/hot mapper rules. The settings and blocks live in
`<persistent>/policy.json` and are managed with `srm policy`. Star/hot rules use
the cached `/api/beatmappers` flags; a missing mapper entry reports `mapper_unknown`
instead of silently allowing or rejecting the map.

`SkipConvertsByDefault` and `SkipAutomapperByDefault` make those map filters persistent.
The per-run `--skip-converts` and `--skip-automapper` flags still force a skip, while
`--include-converts` and `--include-automapper` force inclusion and override the saved
default for one run. `srm policy show` is the complete view of persistent policy settings.

Policy is layered. The global file lives in the shared manager root. A library file lives
in `<ContentRoot>/SynthRiderzManager/policy.json`. The effective settings start from
global, then every property present in the library file replaces the global value. The
library file stores only differences, so later global changes still apply to unset values.
List properties such as blocked uploaders and blocked content replace the global list when
the library file contains them. Downloads and content downloads load the effective policy
for their selected content root. Policy commands without a directory use global scope;
passing a SynthRidersUC path selects the library scope. In library scope,
`srm policy show` prints the effective policy, the global policy, and the library
overrides separately.

### D13 — Brute force and overrides

Brute-force modes exist for every content type:

```text
--scan-all
--ids <start>[-<end>]
--all
```

`--scan-all` and `--ids` scan map IDs. `--all` scans all map IDs with unpublished maps
included, and is also the brute-force mode for non-map content. `--include-drafts` and
`--include-unpublished` widen a map scan. Brute force bypasses download policy but still
enforces integrity and safety:

- valid archive/file;
- path containment;
- supported platform;
- no corrupt or partial files.

While bypassing policy, report what would have failed:

```text
Would have failed policy: map 342: downvote ratio 22% (11/50)
Would have failed policy: map 999: uploader blocked (user 4958)
Would have failed policy: map 123: below minimum rating
```

This is implemented for `--scan-all` and for the map and content `--all` modes. Normal
map and content downloads apply the same evaluator and skip with `Skipped by policy: ...`
reasons.

Explicit overrides for normal downloads:

```text
srm download --allow-content map:342
srm download --allow-uploader 4958 --types maps
srm download --override-policy --reason "..."
```

Overrides are recorded with the decision so a later report can explain why content was
allowed. `srm policy show` reports the configured blocks and thresholds; `srm report`
shows cached vote history, and `srm report mapper` shows cached mapper history,
star/hot flags, and the distinction between the site user id and mapper id.

## 4. Paths and storage

### D28 — Separate roots

`GameInstallRoot`, `ContentRoot`, and `ManagerRoot` are separate concepts.

```text
GameInstallRoot      -- optional; game installation/package location
ContentRoot          -- the folder that directly contains content directories
SharedManagerRoot    -- %APPDATA%/SynthRiderzManager
InstallManagerRoot   -- <ContentRoot>/SynthRiderzManager
Layout               -- modern | classic
```

Do not derive `ContentRoot` from `GameInstallRoot`, and do not derive `GameInstallRoot`
from `ContentRoot`. Even when they happen to be the same directory, keep them separate.

`GameInstallRoot` is used for game version detection, launch, and process checks. It is
never used to construct content paths.

- Quest: resolve `GameInstallRoot` through Android PackageManager for
  `com.kluge.SynthRiders`.
- Desktop: resolve it through the Steam library or a configured executable path.

### D29 — ContentRoot and layout

`ContentRoot` is the folder that directly contains `CustomSongs`, `CustomStages`,
`CustomPlaylists`, and the avatar directory. `ContentRootResolver` accepts a content root,
a `CustomSongs` folder, or a game root. When the first probes fail and a `SynthRidersUC`
child exists, it rebases onto that child even if `CustomSongs` has not been created yet.
It also trims a stray trailing quote left by Windows shell quoting.

Quest:

```text
ContentRoot:
  /sdcard/SynthRidersUC or the resolved external-storage equivalent

Content:
  <ContentRoot>/CustomSongs
  <ContentRoot>/CustomStages
  <ContentRoot>/CustomPlaylists
  <ContentRoot>/CustomAvatars
  <ContentRoot>/SynthDB
```

Quest is always modern and must not attempt classic detection.

Desktop modern:

```text
ContentRoot:
  Discovered SynthRidersUC data directory

Content:
  <ContentRoot>/CustomSongs
  <ContentRoot>/CustomStages
  <ContentRoot>/CustomPlaylists
  <ContentRoot>/CustomAvatars
  <ContentRoot>/SynthDB
```

Desktop classic:

```text
ContentRoot:
  Classic SynthRiders content root

Content:
  <ContentRoot>/CustomSongs
  <ContentRoot>/CustomStages
  <ContentRoot>/CustomPlaylists
  <ContentRoot>/Avatars
  <ContentRoot>/SynthDB
```

`ContentRoot` resolution order:

1. Explicit `--content-root`.
2. Saved configuration.
3. Quest: `/sdcard/SynthRidersUC` or the resolved external-storage equivalent.
4. Desktop modern: known SynthRidersUC locations.
5. Desktop classic: known game install/content locations.
6. Current working directory only if it contains valid content directories.
7. User prompt if unresolved.

Validate a candidate by checking for `CustomSongs/`, `CustomStages/`,
`CustomPlaylists/`, and `CustomAvatars/` or `Avatars/`.

Layout detection:

- A path that is a `SynthRidersUC` folder containing `CustomSongs` is a modern
  `ContentRoot`.
- A parent path containing `SynthRidersUC/CustomSongs` resolves to that `SynthRidersUC`
  folder as `ContentRoot`.
- A path containing `CustomSongs` directly, with classic `Avatars`, is a classic
  `ContentRoot`.
- Quest always uses modern.

### D30 — Avatar directories

- Modern avatars: `<ContentRoot>/CustomAvatars`.
- Classic avatars: `<ContentRoot>/Avatars`.
- Do not use `SynthRidersUC/Avatars`.
- Do not use `SynthRidersUC/CustomAvatars` in classic mode.

### D31 — Shared and per-installation manager roots

Manager state is split by ownership:

```text
SharedManagerRoot: %APPDATA%/SynthRiderzManager/          (Windows)
                   ~/.config/SynthRiderzManager/          (Linux)
                   ~/Library/Application Support/SynthRiderzManager/  (macOS)
  api-cache.sqlite
  policy.json             global policy
  magnet_songs.txt
  metadata caches
  install lock
  backups/
  logs/

InstallManagerRoot: <ContentRoot>/SynthRiderzManager/
  library.sqlite
  policy.json             library policy overrides
  pending-synthdb.sqlite
  pending/
  backups/
  logs/
  migration data
```

`SharedManagerRoot` contains data that is valid across installations and systems: API
availability, markers, vote and mapper history, tombstones, site metadata, policy, and
shared caches. `InstallManagerRoot` contains files tied to one Synth Riders content root:
the local map and content-file database, deferred SynthDB work, and local backups.

Use directories, not a single prefixed file such as
`SynthRidersUC/SynthRiderzManager-library.sqldb`. Multiple databases, sidecars, backups,
pending changes, task state, logs, and migration data need a home.

Desktop state now follows this split. On first run, `LocalDatabase` and `ApiCache` migrate
the previous global, per-library, and content-root state files without discarding existing
maps, markers, vote history, or tombstones. When the content root does not exist yet,
`InstallManagerRoot` falls back to `SharedManagerRoot`.

### D59 — Writable persistent-state fallback

When the OS reports no local application-data folder, persistent state must not fall back
to a relative path in the current working directory. Use a writable temporary directory
instead. This keeps state out of the repository and avoids scattering files when the CLI
runs from a service or a test harness.

### D32 — Database names and storage model

Use `.sqlite`, not `.sqldb`.

`library.sqlite` also holds `synthdb_pending_updates`: SynthDB writes that were deferred
while Synth Riders was open. A later download or fix retries them, updating rows the game
may have scanned instead of blindly inserting duplicates.

`library.sqlite` and `api-cache.sqlite` are real SQLite databases with typed tables,
primary keys, indexes, and a backup. They do not store a JSON state document. Quest should use
`journal_mode=DELETE` or `TRUNCATE` initially on shared storage; test WAL separately before
enabling it.

### D61 — Relational data model

The database files are normalized around stable content keys. `content_key` values use
`<type>:<site-id>`, for example `map:342`, `stage:5`, `avatar:9`, or `playlist:12`.
SQLite foreign keys cannot span database files, so cross-file links use `content_key` and
`site_id` with indexes. Links inside one file use primary keys.

`library.sqlite` — one file per installation:

```text
schema_info
  id = 1, version

content_roots
  root_id = 1 (PK)
  root_path, layout, volume_id, filesystem_type
  timestamp_capability, timestamp_probe_at_utc, timestamp_probe_result
  sqlite_journal_mode, atomic_rename_supported, atomic_rename_probe_at_utc

maps
  file_path (PK, NOCASE)
  content_key (indexed; map:<site_id>)
  site_id (indexed), hash (indexed)
  has_api_status, published, was_ever_published, is_draft
  beat_saber_convert, automapper
  archive_timestamp_file_length, archive_timestamp_last_write_utc_ticks
  archive_timestamp_utc_ticks, has_cached_archive_timestamp
  version_number, archive_folder, is_archived
  is_z_distributed, publication_status_unknown
  timestamp_state, desired_timestamp_utc, filesystem_timestamp_utc
  filesystem_timestamp_set_at_utc, synthdb_timestamp_utc
  synthdb_timestamp_applied_at_utc, last_timestamp_check_utc
  timestamp_json  -- full provenance record

map_versions
  version_id (PK), content_key (indexed), site_id (indexed)
  hash, version_number, file_path (NOCASE), file_name
  folder_state, is_active
  first_seen_at_utc, last_seen_at_utc, state_changed_at_utc
  replaced_by_path

map_version_events
  version_id (indexed), from_state, to_state
  changed_at_utc, reason

content_files
  content_key (indexed), file_path (NOCASE)
  PRIMARY KEY(content_key, file_path)
  vote_identity_id (indexed), file_role
  content_type, content_id (composite index)
  sha256, md5, length, last_write_time_utc_ticks
  status, is_primary
  first_seen_at_utc, last_seen_at_utc
  timestamp_json  -- full provenance record
```

`api-cache.sqlite` — one shared file:

```text
schema_info
  id = 1, version

api_map_availability
  site_id (PK)
  availability  -- available | missing
  updated_at_utc

song_markers
  file_name, marker, position
  PRIMARY KEY(file_name, marker)

vote_identities
  vote_identity_id (PK)
  content_key (indexed), content_type, site_id
  site_version, site_hash, site_updated_at_utc
  first_seen_at_utc, last_seen_at_utc, is_current

vote_history
  content_key (indexed), vote_identity_id, bucket_start_utc
  PRIMARY KEY(content_key, vote_identity_id, bucket_start_utc)
  upvote_count, downvote_count, vote_diff, download_count
  rating, score, previous_checked_at_utc, observed_at_utc, last_observed_at_utc

mapper_snapshots
  user_id, bucket_start_utc
  PRIMARY KEY(user_id, bucket_start_utc)
  username (indexed), mapper_id
  beatmap_count, play_count, play_count_daily
  download_count, upvote_count, downvote_count, vote_diff
  rating, score, is_curated, is_hot
  last_beatmap_at_utc, curated_qualified_at_utc
  observed_at_utc, last_observed_at_utc (indexed)

content_tombstones
  content_type, content_id
  PRIMARY KEY(content_type, content_id)
  content_key (indexed)
  removed_at_utc, do_not_check

content_metadata
  content_key (PK), content_type, site_id, site_version
  site_hash, published, is_draft
  beat_saber_convert, automapper
  title, name, artist, mapper, duration, difficulties
  filename, filename_original, description
  youtube_url, cover_url, cover_version
  download_count, upvote_count, downvote_count, vote_diff
  score, rating, user_id, username
  published_at_utc, updated_at_utc, created_at_utc
  uploaded_at_utc, fetched_at_utc

settings
  key (PK), value
```

Runtime code keeps the working set in memory for the CLI's batch passes, but all persisted
values map to columns and all lookup paths have a primary key or index. A save replaces the
rows in one transaction and refreshes the `.bak` copy. A load reads the normalized tables.

### D62 — Timestamp provenance and archive metadata

`TimestampState` records where a timestamp came from, not only its value. `TimestampResolver`
reuses a pinned resolved timestamp first. Otherwise the selection order is: API
`published_at`, `updated_at`, `created_at`, `uploaded_at`; the newest `track.data.json`
entry timestamp; CDN `Last-Modified` when preferred; a rejected archive fallback; the older
of the `synthriderz.meta.json` upload timestamp and the CDN value; the older of the archive
fallback and the CDN value; CDN alone; SynthDB `date_created`; then the ID fallback. A
`synthriderz.meta.json` timestamp is validated when API `uploaded_at` is within 60 seconds.
Without API `uploaded_at`, the metadata value and field are recorded as unvalidated and used
as a lower-priority source. A mismatch against API `uploaded_at` is rejected. For a removed
item, a difference greater than one day from the newest other archive entry rejects the
metadata value in favor of that entry. The `.synth` file mtime is never a source.

`ContentMetadataSnapshot` also records CDN listing metadata: the oldest and newest
`Last-Modified` values, ETag, size, and filename. `ApiCache.RecordCdnMetadata` updates this
snapshot during a CDN listing, so `srm fix` can compare known CDN and archive timestamps
without another API request. A Synthriderz API timestamp always wins; CDN and archive values only
break ties when the API has no timestamp.

`ContentMetadataSnapshot` stores the latest site metadata for every content type so a
missing API response does not erase what was last observed. `map_versions` and
`map_version_events` are append-only history. `srm report <content-key>` prints the
provenance, site timestamps, archive validation, filesystem and SynthDB values, archive
destination, and map version history.

Archive destinations are exclusive. `OLD_DRAFTS` and `OLD_VERSIONS` are move-only;
`REMOVED`, `UNPUBLISHED`, and `PRIVATE` are copy-only backups that leave the active
`CustomSongs` file and SynthDB row in place. `MapArchiveClassifier` maps one active file to
one destination, and `ArchiveCopyManager` keeps at most one unpublished or private backup
per map, removing the stale copy when the classification changes. Move-only moves delete the
`TracksCache` row and keep version history; copy-only backups never index the backup path as
an active map. Removing or reclassifying a copy-only backup marks its version record
`deleted` and appends an event. A republished map removes its `UNPUBLISHED` backup but keeps
the active file.

Encrypted archive entries are read only with a runtime password supplied by
`--synth-password` or `--synth-password-file`. `SynthArchiveDecryptor` supports standard
ZipCrypto/AES entries and returns decrypted JSON/BIN streams plus the detected method. The
password lives in `SynthPasswordStore` for the command only, is never logged or persisted,
and a missing or wrong password leaves encrypted metadata unavailable. `srm report` prints
the encrypted entry count and detected method, never the password.

Archive JSON detection accepts `.json` and `.bin`; `beatmap.meta.bin` is UTF-8 JSON and
`track.data.json` is UTF-16LE JSON with a BOM. Numeric Unix `ModifiedTime` in
`beatmap.meta.bin` is used as the archive fallback when `synthriderz.meta.json` is absent.
When the metadata file exists but has no timestamp, other-file dates are not used.

### D63 — Stage SynthDB timestamps

`StagesCache.date_created` is the only approved SynthDB timestamp column for non-map
content. A stage `ContentFileRecord` writes it by matching `StagesCache.file_name` against
the full relative path or basename. The write is skipped when the table or row is absent,
when `DryRun` is set, or while SynthRiders is running. A successful write records
`SynthDbTable`, `SynthDbColumn`, and `SynthDbKey` on the content file's `TimestampState`.

Avatars and playlists have no approved SynthDB table. Their timestamps stay in the local
content-file record and are reported without a SynthDB target. `--refresh-timestamps`
refreshes installed content files and then writes the stage rows.

### D64 — CDN archive sources and mirror

`srm cdn` is a backup path, separate from the normal install path. `--type` selects
`maps`, `stages`, `avatars`, `playlists`, or `all`; maps are the default, and `all` runs
each type in that order. `mirror` also accepts `--raw`, which bypasses API classification
for maps and stages. Single-dash aliases such as `-type` and `-ids` are accepted. The public CDN is an
S3-compatible bucket at `https://cdn.synthriderz.com/synthriderz/`. Its listable top-level
prefixes are `beatmaps/`, `models/stages/`, and `events/`. There are no
`models/avatars/` or `playlists/` objects, so avatars and playlists come from the
Synthriderz API instead.

| Type | Source | Bucket prefix or API |
| --- | --- | --- |
| Map | CDN | `beatmaps/` |
| Stage | CDN | `models/stages/` |
| Avatar | API | `/api/models/avatars` |
| Playlist | API | `/api/playlists` |

The stage download endpoint redirects to `r2.synthriderz.com/stages/<uuid>.stage`, but the
older CDN stage objects remain listable. Stage CDN filenames use `.stage`, `.stagequest`,
`.spinstage`, and `.spinstagequest`.

`CdnCatalog` reads the bucket with `list-type=2`, the type prefix, and continuation tokens.
It accepts only `<prefix>/<id>/<filename>` keys with a positive ID, an allowed extension,
and a safe filename. `CdnContentFile` carries the content type, ID, key, size, ETag, and
modification time. `ApiContentArchiver` builds the equivalent archive tree for avatars and
playlists from the API collection and each item's `download_url`.

For maps, the default selection keeps the highest `MapVersionHelper.GetVersionNumber` per
map ID, with `LastModified` and filename as tie-breakers. For stages, it keeps every
platform variant whose filename has the highest version. `--all-versions` keeps every
listed CDN version for maps and stages. `--all` is the shorthand for
`--all-versions --include-drafts --include-unpublished`; it applies to `install` and
`mirror` for every type, is idempotent, and leaves `--type` and `--ids` unchanged. The API
types expose only the current item. `--type all` mirrors or installs maps, stages, avatars,
and playlists in sequence and returns the highest exit code.

Files preserve the source layout:

```text
<output>/beatmaps/<map-id>/<filename>
<output>/models/stages/<stage-id>/<filename>
<output>/models/avatars/<avatar-id>/<filename>
<output>/playlists/<playlist-id>/<filename>
```

`--ids <start>[-<end>]` restricts the range. `--dry-run` reports item, file, and byte totals
without writing. `--include-drafts` and `--include-unpublished` widen the API selection in
both modes. Published and removed items are included by default. `CdnStatusProvider`
checks each distinct ID in batches of 10. Maps use the map availability cache; other types
use their item endpoints. A transport error is `Unknown`, so that item is skipped and the
run reports failure. The mirror never deletes files that disappear from the source or
prunes older versions.

`--raw` is mirror-only. It removes the `CdnStatusProvider` from the CDN downloader, so
every parsed map or stage file is eligible regardless of publication state or API errors.
With `--raw --all`, that is every stored version of every listed map and stage. Avatars and
playlists still use the API because the bucket has no objects for them. The `events/`
prefix is outside the supported content types and is not mirrored.

CDN downloads use `HttpUtils` retries and a per-object partial file. The listing `Size` must
match the downloaded length before the file moves into place. `--verify-etag` also checks
a single-part MD5 ETag. For installed stages, avatars, and playlists, the MD5 is cached in
`content_files.md5` and reused only while the stored `length` and
`last_write_time_utc_ticks` still match the file. An existing final file with the same size
is skipped, so an interrupted run resumes without a separate database. Map files are
different: `srm` repairs stale `synthriderz.meta.json` in place, which changes the zip size.
The map installer therefore also reuses a current file when its embedded metadata ID and
hash already match the API, even if its size differs from the CDN listing. If a local map
has the right Z ID and size but an unknown filename, install renames it to the CDN filename
instead of downloading a duplicate. Draft files with a published, unpublished, or removed
version are archived under `OLD_DRAFTS`; non-draft superseded versions use `OLD_VERSIONS`.
A draft is never promoted over a published, unpublished, or removed map, even when the
draft has a newer `LastModified` value.
If a CDN archive has no `synthriderz.meta.json`, install creates one before registration.
The current version uses the API hash; an archived version uses the file SHA-256 because its
site hash is not available. `--overwrite` forces a new copy. API
downloads use the same partial-file move but have no listing size or ETag, so an existing
file is skipped by name.

Mirror writes only the archive tree. It does not add files to the live folders, change
SynthDB, or update `library.sqlite`.

### D65 — CDN install into the live library

`srm cdn install --type maps` connects the CDN listing to the live library. By default it
selects published maps only and keeps the highest version per map. `--include-drafts` and
`--include-unpublished` widen the API selection; `--all-versions` keeps every stored
version. `--all` expands to all three flags for both install and mirror. Removed maps
remain eligible so stale library entries can be cleaned up.
`CdnStatusProvider` resolves every CDN map ID against the API:

- HTTP 200 with `is_draft: true` is **Draft**, even when `published` is also true.
- HTTP 200 with `published: true` and `is_draft: false` is **Published**.
- HTTP 200 with `published: false` and `is_draft: false` is **Unpublished**.
- HTTP 404/410 is **Removed**.
- A transport error is **Unknown**; that map is skipped and the run reports failure.

`CdnRepositoryInstaller` chooses one folder per CDN file:

| API state | Current version | Older versions with `--all-versions` |
| --- | --- | --- |
| Published | `CustomSongs` | `OLD_VERSIONS`, or `OLD_DRAFTS` for drafts |
| Draft | `CustomSongs` | `OLD_DRAFTS` |
| Unpublished | `CustomSongs` plus `UNPUBLISHED` copy | `OLD_VERSIONS` |
| Removed | `REMOVED` copy; the active file stays in `CustomSongs` | `REMOVED` copies or `OLD_DRAFTS` for a known draft |

The current version is the API `filename` when it matches a CDN object. A local mirror
install uses the cached API snapshot for that ID, including its mapper, title, artist, and
filename, when the status provider has no API item. Without a matching filename,
srm groups the CDN files by map filename (stripping `DRAFT-`, the Z ID, `vN`, and any
SHA-256 suffix), chooses the largest group, prefers a non-draft file, then uses the highest
`vN` version with `LastModified` and filename as tie-breakers. Files whose filename belongs
to a different map are ignored even when they are stored under the same Z ID. With the default
latest-version selection, only that current file is considered for each included map.

`download --scan-all` uses the same publication defaults. `--include-drafts` and
`--include-unpublished` widen the ID walk, and `--all-versions` reuses this installer for
the scanned ID range to add older CDN versions.

Before downloading, the installer checks the same filename in `CustomSongs`, `OLD_DRAFTS`,
`OLD_VERSIONS`, `UNPUBLISHED`, `REMOVED`, and `PRIVATE`. A matching file is moved to a
move-only destination or copied to a copy-only destination. Only a file missing from every
folder is downloaded. `--overwrite` opts out of reuse. Downloads use the same partial-file,
size, and optional ETag checks as the mirror.

The installer updates `library.sqlite`: it records API availability, clears stale removal
tombstones for available maps, marks removed maps, adds or moves the map record, and records
the version in its folder. Copy-only `UNPUBLISHED` and `REMOVED` files get a version record
but are not added as a second local map.

Timestamps follow `TimestampSelector` precedence. The current version uses the API timestamp
first. Older versions and drafts have no separate current API record, so they use the CDN
listing `LastModified` value. If the CDN has no usable timestamp, the archive timestamp is
the fallback. For a removed map, `SynthArchiveReader` compares the
`synthriderz.meta.json` timestamp with the newest date in the other JSON/BIN entries. A
difference greater than one day rejects the metadata timestamp and uses the newest other
entry. The fallback is recorded on `TimestampState.ArchiveMetadataRejected`.

### D66 — CDN metadata and timestamp comparison

Every CDN listing writes its `LastModified`, ETag, size, and filename into the matching
`ContentMetadataSnapshot`. The ETag, size, and filename come from the newest listed file;
older files do not overwrite them. `CdnRepositoryInstaller` records every listed file before
filtering, so a later `srm fix` can correct a known beatmap without another API request.
`CdnLastModifiedUtc` is the oldest `LastModified` seen for the content key and
`CdnNewestLastModifiedUtc` is the newest.

Timestamp selection puts the Synthriderz API first, but only for the file whose name exactly
matches the current API filename. Old versions and drafts use the newest `track.data.json`
entry inside their own archive before the CDN `LastModified` value and archive metadata. The
CDN value correlates with the publication upload, so it is mainly useful for the current
version. Archive metadata is the final fallback when neither the API, the track data, nor the
CDN provides a usable value. A rejected archive fallback follows the same order.

`ApplyResolvedTimestamps` scans every `.synth` file under `CustomSongs`, including nested
archive folders. When the local metadata has no site ID, the archive metadata ID or the
leading filename ID is used to look up cached API metadata. This keeps nested and renamed
files on the same timestamp path as top-level files. Progress output reports `Checked` as
files processed, while `Updated` counts only files whose modification time changed.

`CdnContentInstaller` handles stage installs from the CDN listing. It writes selected
platform variants directly to `CustomStages`, reuses existing files by size and optional
ETag, records `ContentFileRecord` rows in `library.sqlite`, applies `TimestampSelector`
timestamps, and writes `StagesCache.date_created` when SynthDB is available. Avatars and
playlists have no CDN listing, so their install path delegates to `ContentDownloadManager`
and writes to `CustomAvatars` and `CustomPlaylists`.

### D67 — Draft retention and explicit old-version moves

For one map ID, `CustomSongs` may contain both the latest published version and the latest
draft. The draft stays active only when its timestamp is newer than the latest published
version. Otherwise every draft is an archive candidate.

```text
latest published version  -> CustomSongs
latest draft, newer       -> CustomSongs
latest draft, older       -> OLD_DRAFTS
older drafts              -> OLD_DRAFTS
older published versions  -> OLD_VERSIONS
```

`--reconcile` and `--move-old-versions` apply the move. A normal scan does not move an old
active version, so a user can copy an older version back into `CustomSongs` without the next
scan removing it. Downloading a newer version archives the file it replaces. Draft files
always use `OLD_DRAFTS`; they never move to `OLD_VERSIONS`.

### D68 — Track-data timestamps and API-current filename matching

A CDN object's `LastModified` value is effectively the publication upload time. For a
multi-version map, every old version can share almost the same `LastModified`, so it does not
distinguish when each version's content was made.

For old versions and drafts, the best per-version timestamp is the ZIP entry time of the
newest `track.data.json` in that archive. `SynthArchiveReader` records this as
`TrackDataTimestampUtc`, and `TimestampSelector` prefers it after any API timestamp and before
the CDN `LastModified` value.

The API record describes only the current version. `CdnRepositoryInstaller` therefore keeps
two flags:

```text
IsCurrent     -- selected as the current CDN file, possibly by highest-version fallback
IsApiCurrent  -- filename exactly matches the API filename
```

`IsCurrent` controls routing. `IsApiCurrent` controls whether the API map record may supply
the timestamp, metadata hash, and API status fields. A highest-version fallback is still
placed as the active file, but it uses its own archive timestamp and computes its own hash.

`UpdateSynthDBTimestamps` applies the same rule to stored state. When an archived version or
draft has no matching API record, it clears any stored site timestamp fields before selection,
so `srm fix` uses that file's `track.data.json` time instead of a stale current-version time.

### D69 — SynthDB metadata review and per-file overrides

SynthDB can contain manual metadata edits made outside the manager. `srm override --detect`
reads these columns:

```text
TracksCache.song_name, author, beatmapper
StagesCache.normStageName, normStageAuthor, spinStageName, spinStageAuthor
```

It matches maps by leaderboard hash, filename, or map ID and stages by content-file ID or
filename. Map titles are marker-stripped before comparison. Stage files use the normal fields
for `.stage` files and the spin fields for `.spinstage` files; the other pair is shown but not
preferred.

A difference is presented one file at a time. Accepting it stores the SynthDB values in
`content_overrides` in the API cache. SynthDB is only read, never written by this review.
`--yes` accepts every detected file for non-interactive use.

### D70 — Named CLI diagnostics

Commands collect argument problems in `CliArgumentErrors` instead of returning on the first
bad flag. The collector names unknown, missing-value, invalid-value, repeated, unexpected,
and incompatible options, names both flags and the reason for a conflict, and preserves the
`Invalid arguments.` prefix plus the help-after-error behavior. `CdnCommandOptions` is the
shared parser for `srm cdn`. Exit codes do not change.

The collector is shared by `download`, `cdn`, `content`, `fix`, `report`, `policy`, and
`override`. Parsing continues after a recoverable problem so one run reports every
offending flag. Selection shorthands are defined in D64; `srm download --all` keeps its
separate scan meaning.

### D71 — Console palette and alternating row shades

Every console color is defined by `ConsoleOutput`. Callers use semantic helpers instead of
raw `ConsoleColor` values:

- Titles: white (`WriteTitle`, `WriteHelpTitle`).
- Sections: cyan (`WriteSection`, `WriteHelpSection`).
- Subsections: magenta (`WriteSubsection`, `WriteHelpSubsection`).
- Body text: gray.
- Status: info blue, success green, warning yellow, error red.
- Verbose `[INFO]` rows: body gray, alternating with dark gray.
- Key/value headings: info-blue key, body-gray value.
- Help syntax: dark green options, dark cyan placeholders.
- Progress: white primary line, gray detail line.

`WriteLogLine` maps status prefixes to the same palette. Help output uses one title level,
one section level, and body text; commands do not assign heading colors directly.

`RowColorAlternator` returns the base color for the first row and its dark counterpart for
the next row with the same base color. A color change or `Reset()` starts a new block.
Colors without a dark counterpart keep the base color. `ProgressReporter.Event` applies
the alternator, and redirected output is unaffected because color is not written. Bulk
one-line lists such as archive cleanup, availability reports, local-file reports, CDN
missing-file lists, and metadata reviews use `Event`; headings, summaries, errors, progress
lines, and help text do not. `IRowLogHandler` applies the alternator through the console
logger, including while a progress block is active, so archive cleanup and republished-map
rows keep their alternation. All clients render rows through `ProgressReporter`; the old
`ConsoleOutput.WriteRowLine` and `WriteProgress` bypasses are removed.

### D72 — Hash-first non-map content identity

`ContentFileRecord` keeps `ContentKey` as the site identity and `FilePath` as the current
local location. `LocalDatabase` indexes records by SHA-256 and by MD5 plus length, scoped to
`ContentType`; SHA-256 wins, and MD5 plus length is the fallback for older records. The index
is rebuilt when the library loads and maintained by `RecordContentFile`,
`UpdateContentFileFingerprint`, and `MoveContentFilePath`.

`ContentFileReconciler` scans `CustomStages`, `CustomAvatars`, and `CustomPlaylists` for the
managed extensions. A file with no record is hashed only when no record exists at that path
or the recorded length and modification time no longer match. A hash match moves the
existing record to the new path while preserving `ContentKey`, `ContentId`, `FirstSeenAtUtc`,
`IsPrimary`, and `Timestamp`. If the hash matches a record whose path still exists, the new
file is a duplicate record. Files with no hash match stay unmanaged, except that a stage
file with an embedded `(#id)` or canonical `<id>-` name can be recorded from that identity
alone when the API cache has no row. After the scan, stage files with the same ID and
platform are compared byte for byte; exact duplicates are deleted and their records removed.
Different contents, versions, platforms, and unmanaged files are never deleted. The
reconciler does not rename files or rewrite `StagesCache.file_name`.

Before a download, `ContentDownloadManager` checks the current `VoteIdentityId` first and
reuses a matching existing file. If only an older primary record exists for the content key,
that record's path is the replacement target, so a content update keeps the user's filename.
`CdnContentInstaller` uses the same rule for non-map CDN files, adding ETag/MD5 plus length
matching for stage platform variants. A replacement forces the CDN downloader to overwrite
the targeted path instead of skipping a same-size file.

Maps are already hash-first. `FilterOutExistingMaps` downloads a candidate only when no
active local map with the API hash has an existing file. A different filename is no longer a
download trigger, so a renamed map is not downloaded again. `TryAddMap` still replaces the old
path when the hash and ID match, and `TracksCache` continues to match `leaderboard_hash`
first.

`StagesCache.file_name` is not rewritten on a rename without explicit approval. The
reconciler reports the likely stale row and leaves it unchanged.

### D73 — Library-to-mirror backfill

`srm cdn mirror` builds a mirror from the remote CDN listing. It cannot recover an object
that is no longer listed, even when the live library still has the file. `srm cdn backfill`
covers that gap without changing mirror or install semantics:

```text
library scan -> resolve Z ID -> choose mirror filename -> skip existing target -> copy
```

The scan is local-only. Maps come from `CustomSongs` and every nested archive folder;
stages, avatars, and playlists come from their live content folders. Map IDs are resolved
from `synthriderz.meta.json`, then the loaded `library.sqlite`, then a leading `<id>-`
filename. Non-map IDs use `library.sqlite` first and the same filename fallback. A file with
no positive ID is skipped and reported, never guessed.

The mirror target is always the bucket layout from D64. The filename prefers the recorded
CDN name for maps and stages, and the API filename for avatars and playlists, so a renamed
local file still lands under its canonical name. If no recorded name exists, the local name
is kept after the same safety checks as the downloader. Targets outside the mirror root,
invalid filenames, and duplicate targets are rejected or skipped.

Existing targets are left untouched by default. `--overwrite` replaces them. A copy uses a
temporary `.srm-backfill-<guid>.partial` file and preserves the source modification time, so
an interrupted run leaves no partial final file. The result lists copied or planned assets
grouped by content type, with each source and destination root printed once, and lists
explicitly skipped assets separately with their reason. Targets whose content matches,
including identical content under another name, are counted as present without being
copied; a target with different content is skipped unless `--overwrite` is set.
`--dry-run` performs the full scan and reports missing assets without creating the mirror or
writing files. `--type` defaults to `all`; `install` and `mirror` keep their `maps` default.
`--source` names the mirror for both `install` and `backfill`. Backfill never deletes mirror
files, writes `library.sqlite`, changes live folders, or calls the Synthriderz API.

### D74 — Local-mirror install

`srm cdn mirror` and `srm cdn backfill` produce the bucket layout under their target root.
A user can install that layout without network access by passing `--source <mirror>` to
`srm cdn install`:

```text
local beatmaps/<id>/<file>   -> CustomSongs
local models/stages/<id>/<file>  -> CustomStages
local models/avatars/<id>/<file> -> CustomAvatars
local playlists/<id>/<file>      -> CustomPlaylists
```

`CdnCatalog.ForLocalMirror` lists the same content types from the local root and
`CdnBulkDownloader` copies the selected file through the same temporary-file and size checks
used for HTTP downloads. `LocalCdnStatusProvider` treats every listed item as published, so
the local path never calls the Synthriderz API. Filename and version selection, map target
folders, timestamp application, reconciliation, and `library.sqlite` updates stay in the
existing installers. Content files are matched by SHA-256, so a renamed stage, avatar, or
playlist is not downloaded again; `--dry-run` lists concrete changes without writing files
or `library.sqlite`, and `--overwrite` never rewrites a byte-identical target. `--source`
is accepted by `install` and `backfill`; `--all-versions`, `--ids`, `--dry-run`, and
`--overwrite` keep their network-install meanings.

### D33 — Storage capability belongs to the root

Timestamp capability, atomic-rename support, and SQLite journal behavior are properties of
the storage target, not of each file.

```text
content_roots
  root_id
  root_path
  layout                 -- modern | classic
  volume_id
  filesystem_type
  timestamp_capability   -- supported | unsupported | unknown
  timestamp_probe_at_utc
  timestamp_probe_result
  sqlite_journal_mode
  atomic_rename_supported
  atomic_rename_probe_at_utc
```

Probe once per root:

1. Create a temporary file in the root.
2. Set a known modified time.
3. Read it back.
4. Compare within filesystem precision.
5. Delete the probe file.
6. Record the result on `content_roots`.

Re-probe when the root path changes, the volume changes, the OS or device updates, the
user requests a capability check, or a timestamp write unexpectedly fails.

Implemented as `ContentRootState` on the local database. `ContentRootProbe` performs the
timestamp and atomic-rename probes once per root and stores the result; timestamp writes
are skipped when the root reports `unsupported`.

### D56 — Re-probe after an unexpected timestamp failure

A cached capability is not permanent. If a timestamp write fails while the root was
reported as supported, invalidate the stored `ContentRootState`. The next timestamp pass
probes the root again instead of retrying a stale capability forever. This covers a root
that becomes read-only, is remounted, or moves to different storage.


### D34 — Per-file timestamp state

Files record only their own timestamp values and state:

```text
desired_timestamp_utc, desired_timestamp_source
site_uploaded_at_utc, site_published_at_utc
archive_metadata_present, archive_metadata_encrypted
archive_metadata_timestamp_utc, archive_metadata_source
archive_metadata_matches_api_uploaded_at, archive_metadata_delta_seconds
archive_fallback_timestamp_utc, archive_fallback_source, archive_fallback_entry
archive_fallback_computed_at_utc
filesystem_timestamp_utc, filesystem_timestamp_set_at_utc
synthdb_timestamp_utc, synthdb_timestamp_applied_at_utc
synthdb_table, synthdb_column, synthdb_key
timestamp_state        -- pending | applied | failed | stale | synthdb_only | unknown
publication_status_unknown
last_timestamp_check_utc
```

Do not store `timestamp_capability` on each file.

Behavior:

- `supported`: apply the filesystem timestamp, verify it, update SynthDB only if needed.
- `unsupported`: do not attempt filesystem writes; rely on SynthDB; mark files
  `synthdb_only`.
- `unknown`: probe before deciding; do not assume unsupported.

Implemented as `TimestampState` on each `MapMetadata` and `ContentFileRecord`. The
SynthDB update path records desired, filesystem, and SynthDB values and marks unsupported
roots `synthdb_only`. `srm report <content-key>` prints the provenance fields, including
archive metadata, archive fallback, publication uncertainty, and the SynthDB table,
column, and key used for the write.

### D35 — Timestamp write policy

Normal downloads must not bulk-rewrite all timestamps. Update SynthDB only when:

- the desired timestamp differs from the last SynthDB timestamp;
- the file hash changed;
- the file is newly installed.

Do not decide correctness from filenames. Use content identity, file identity, hashes, and
recorded timestamps.

`--refresh-timestamps` is the explicit bulk operation for checking and correcting
existing files. For stages, avatars, and playlists it refreshes installed
`ContentFileRecord` timestamps and rewrites `StagesCache.date_created` when the row exists.

### D36 — In-game refresh

SynthRiders does not detect newly downloaded files while it is running. The user performs
the supported in-game content refresh.

Completion notifications must say:

```text
Downloads complete.
Return to Synth Riders and refresh custom content.
```

Do not claim the content is already available in-game. The map and content download
commands print this notice after a run that downloaded at least one file.

## 5. Live mode and SynthDB

### D22 — Live mode

In live mode the game owns SynthDB.

Do:

- download missing content;
- validate and hash files;
- atomically install files;
- apply filesystem timestamps where supported;
- update the library DB;
- update the history DB;
- queue every deferred SynthDB change;
- show progress and completion notifications.

Do not:

- write SynthDB;
- claim the game sees new content immediately.

### D23 — Deferred SynthDB queue

```text
pending_synthdb_changes
  id
  content_key
  file_id
  change_type          -- timestamp | song_name | marker | other
  desired_value
  file_sha256
  created_at_utc
  attempts
  last_error
  applied_at_utc
```

On the next Full-mode run:

1. Reconcile the queue against current files and hashes.
2. Drop or regenerate obsolete entries.
3. Back up SynthDB.
4. Apply changes transactionally.
5. Skip entries whose desired value is already correct.
6. Mark entries applied only after commit.
7. If the game already wrote the correct value, do not rewrite it.

## 6. Quest platform

### D17–D20 — Distribution, content model, storage, and GUI

| Decision | Value |
| --- | --- |
| Distribution | Sideloaded APK |
| Content model | Modern only |
| Content root | `<ContentRoot>`, normally `/sdcard/SynthRidersUC` |
| Storage access | Direct shared storage with user-granted all-files access |
| GUI | Windowed 2D panel plus persistent background service |
| Background work | Continues while the game runs |
| SynthDB policy | Never write while the game runs; queue pending changes |
| Notifications | Native Android notifications, opt-in where appropriate |
| Auto-launch | Disabled by default; auto-download before launch when enabled |
| Game-running detection | Usage Access preferred; manual live-mode fallback |
| Steam Frame | Android APK where supported; separate Linux build only if needed |

Quest 2, Quest 3/3S, Quest Pro, latest Quest OS versions, Pico where supported, and Steam
Frame are in scope for validation.

Recommended Android permissions:

```text
MANAGE_EXTERNAL_STORAGE
POST_NOTIFICATIONS
FOREGROUND_SERVICE
FOREGROUND_SERVICE_DATA_SYNC
```

`MANAGE_EXTERNAL_STORAGE` still requires the user to grant “All files access.” Do not
request broad storage access until the user selects the content root. Keep a clear
permission/setup screen. SAF is not required for the primary Quest path, but keep a storage
abstraction for a future store build.

### D20 — Foreground service and panel

Declare:

```xml
android:foregroundServiceType="dataSync"
```

Rules:

- Start the service only while the app is in the foreground.
- Keep the mandatory service notification visible.
- Continue downloads when the panel is unfocused or the game is in the foreground.
- Stop the service when complete or cancelled.
- Never start the service from the background.

The 2D panel may remain active while SynthRiders runs. It must support:

- closing the panel without stopping downloads;
- reopening and seeing all active, completed, and failed tasks;
- showing status from the previous execution;
- cancelling from the panel or notification;
- recovering incomplete tasks after app restart.

### D21 — Service owns the queue

The panel is a view over persisted service state. The service owns the download queue.

```text
download_tasks
  task_id
  content_key
  file_id
  status               -- queued | downloading | verifying | installing | completed | failed | cancelled | deferred
  progress_bytes
  total_bytes
  last_error
  created_at_utc
  updated_at_utc
```

### D24 — Notifications

- Native Android notifications.
- `POST_NOTIFICATIONS`.
- Foreground-service notification is mandatory while downloads run.
- Completion notification is optional and user-controlled.
- Completion message includes counts and the in-game refresh reminder.
- Actions: open manager, cancel active download, view results.
- Respect Do Not Disturb and notification-channel settings.
- If notifications are disabled, show completion state when the panel reopens.

### D25–D26 — Auto-launch and game detection

Preferred detection order:

1. `UsageStatsManager` with explicit Usage Access.
2. User-selected “SynthRiders is running” live mode.

`ActivityManager.getRunningAppProcesses()` is usually limited to the app’s own processes.
`QUERY_ALL_PACKAGES` grants package visibility, not running-state visibility. SynthDB
file-handle checks are indirect and not authoritative. Launch-intent probes are not a
reliable running-state check.

Package query:

```xml
<queries>
  <package android:name="com.kluge.SynthRiders" />
</queries>
```

Launch only through the official launch intent.

Auto-launch flow:

```text
if auto_launch_enabled
   and game is not already running
   and no launch is already in progress
then:
    run auto-download using current download rules
    if successful:
        launch SynthRiders
    else:
        do not launch; report the failure
```

If the game is already running:

- do not launch;
- enter live mode;
- download without SynthDB writes;
- notify the user to refresh content in-game.

If game-running state is unknown: do not auto-launch.

### Quest sideload updates

- Stable signing key.
- Monotonically increasing `versionCode`.
- Versioned APK releases.
- Checksum for each APK.
- In-app update check.
- User-confirmed install.
- `REQUEST_INSTALL_PACKAGES` only if in-app installation is supported.
- Never silently install updates.
- Preserve app data across updates by keeping the same signing key.
- HTTPS-only update checks and no embedded secrets.

Security implications of sideloading: signed APK releases, checksum verification, path
traversal protection, archive/download validation, explicit consent for broad storage, and
clear disclosure of what the app can access. Never silently modify unrelated files under
`/sdcard`.

## 7. Content API

### D39 — Per-type response shapes

Validated endpoints:

| Content | Endpoint | Shape |
| --- | --- | --- |
| Map | `/api/beatmaps` | Paged envelope |
| Stage | `/api/models/stages` | Bare array |
| Avatar | `/api/models/avatars` | Bare array |
| Playlist | `/api/playlists` | Bare array |
| Mapper | `/api/beatmappers` | Paged envelope |

`ContentApiSource` owns endpoint mapping. `GetPageAsync<T>` is for paged content;
`GetItemsAsync<T>` is for bare arrays. Do not assume every content type shares a paged
envelope.

### D40 — Map fallback chain

`MapRepo` uses Synthriderz first. Synplicity is a fallback only when
`srm download --synplicity` is passed. Torrent is a further fallback only when
`srm download --torrent` is passed. A fallback is used when the primary fails or reports
failed downloads. Synplicity and torrent discovery can take time, so neither is part of the
default download path.

`CombineResults` takes the largest found count, adds successful downloads, and derives
failures from the difference. An empty successful fallback may clear a listing failure but
must not hide primary download failures.

### D57 — Empty filters and short API pages

An empty difficulty selection means "no difficulty filter", not "match nothing". When the
opt-in Synplicity or torrent fallback is used, it normalizes null and empty selections
before filtering.

Paged API reads must not stop only because a page is shorter than the requested page size.
Use the server's total or page count when it is present, and stop only on an empty page or
the final reported page.

### D41 — Duplicate hashes

- Different beatmap IDs may legitimately share a hash. Index every ID and path in
  `library.sqlite`, keep a primary hash lookup for older callers, and expose all hash
  matches for duplicate-aware callers. API availability is cached per ID.
- Same ID with multiple versions: keep one active index entry and record the other paths
  in version history.
- One ID confirmed unavailable: archive that file to `OLD_VERSIONS` as an old version and
  keep the surviving ID indexed. The content is still available under the other ID, so it
  is not a removed map.
- Both IDs available: keep the most recently published ID in `CustomSongs` and archive the
  older copy to `OLD_VERSIONS`. If publication dates are missing or equal, keep both and
  log the shared hash at debug level.
- A removed copy that was archived before its replacement ID was known is moved from
  `REMOVED` to `OLD_VERSIONS` once a published same-hash ID appears. Any active copy of
  that original ID is archived too, so the replacement ID is the only active file.
- Both unavailable: warn and change neither files nor database.
- Transient API failures are unknown, never proof of unavailability.
- After duplicate-hash resolution, `srm download` removes byte-identical duplicate
  map files with the same Z ID from `CustomSongs`, `OLD_DRAFTS`, and `OLD_VERSIONS`.
  When the names differ, the copy without a 32-hex content-hash suffix is kept. If the
  removed copy was the indexed one, the database entry moves to the kept file.

## 8. Desktop state and safety

### D37 — Single writer and crash safety

- `InstallLock.AcquireOrNull` guards every entry point that writes shared data.
- A second process stops with the holder’s PID and start time.
- The OS releases the lock after a crash.
- Databases use serialized access, SQLite transactions, and a `.bak` copy; JSON state
  uses a temporary file, atomic replace, and a backup.
- Corrupt state can recover from the backup.
- SynthDB updates are transactional and keep a backup.
- SynthDB writes are blocked while Synth Riders is running; the guard is rechecked inside
  the transaction.

### D38 — Desktop API cache and library DB

Current desktop behavior:

- API availability, cached markers, the last download cutoff, vote and mapper history,
  tombstones, and other cross-installation caches live in
  `%APPDATA%/SynthRiderzManager/api-cache.sqlite`.
- Installed maps and content files live per installation in
  `<ContentRoot>/SynthRiderzManager/library.sqlite`.
- Resolved timestamps are stored once per content key, hash, and filename. The first
  accepted value is reused on later runs, so a later API or CDN change cannot move an
  installed file's timestamp.
- Local metadata overrides replace a cached API title or mapper name for one content item.
  The original API value stays in the cache; `srm override --clear` restores it. Overrides
  are applied whenever cached API metadata is read, so downloads, reports, and song-name
  repair see the same text.
The `SharedManagerRoot` and `InstallManagerRoot` layouts above are the target for the
shared-storage and GUI work. Do not change desktop storage paths without a migration that
preserves existing data.

### Installed versions and markers

- Superseded versions are archived, not overwritten.
- Drafts go to `OLD_DRAFTS`; other old versions go to `OLD_VERSIONS`.
- Unpublished copies go to `UNPUBLISHED`.
- Byte-identical archived copies are removed only when a same-named copy exists in
  `CustomSongs`.
- Song markers use one compact suffix with a leading space and no parentheses: ` Z-<id>`
  published, ` U-<id>` unpublished, ` R-<id>` removed, ` Dr<id>` identified draft, ` DRAFT`
  unidentified draft, and ` !Z!` private or unknown non-Z. Z-distributed maps whose status
  is unknown also use ` Z-<id>`. Draft wins over removed and unpublished. Private markers
  never include an ID, version, or flags. A `U-`, `R-`, or `Dr` marker is omitted when no
  usable ID exists; an unidentified draft gets ` DRAFT`. The complete song name is limited
  to 21 characters; the end of the title is truncated when needed so the marker is preserved.
- Add `vN` when the filename has a version suffix, when a draft filename carries a version,
  or when more than one active version exists for the map ID. Add `-A`, `-BS`, or `-ABS`
  after the version for Automapper and Beat Saber Convert. Examples: ` Z-12308`,
  ` Z-12308v2-ABS`, ` U-12308`, ` U-12308v2-ABS`, ` R-12308v1-A`, ` Dr12308v3`, ` DRAFT`,
  and ` !Z!`.
- Song markers use current or cached API state, including confirmed Automapper and Beat
  Saber Convert markers recovered from an existing SynthDB song name.
- Song names prefer API metadata, including a local override, then the archive's
  `beatmap.meta.json` name, then the existing SynthDB title. This prevents a rescan or an
  archive whose audio file is named `.ogg` from replacing a good title with a placeholder.
- `srm fix --fix-song-names` updates existing `TracksCache.song_name` rows after an
  in-game full rescan. It never inserts or deletes rows, and it reports tracks that could
  not be validated against the API cache.
- Beat Saber Convert and Automapper are immutable. A confirmed true value is preserved
  when a fallback API omits or reports a sparse false value, so markers do not disappear.
- Existing old parenthesized markers, bare numeric markers that match the file's map
  ID, and current compact markers are stripped before one new suffix is added. The marker
  cache is replaced, so migration and repeated runs are idempotent.
- Maps without a `TracksCache` row are not inserted into SynthDB.
- Full scans delete `TracksCache` rows whose `file_name` no longer exists in the local
  content tree unless the caller disables deletion for a song-name repair run.

## 9. Network and file safety

### D42 — Shared HTTP behavior

All HTTP goes through `HttpUtils`:

- three attempts with increasing delay for timeouts, 429, and 5xx;
- one retry for torrent downloads after stopping the manager;
- per-request cancellation tokens govern timeouts;
- no unbounded wait.

### D58 — Unity HTTP parity

The Unity conditional HTTP implementation must mirror the desktop retry, timeout, and
streaming behavior. It is not compiled by the desktop solution, so changes to shared HTTP
code are reviewed against both branches. A duplicate request construction in the Unity
branch was removed during the 1.9.0 review.

### D43 — Download safety

- Stream downloads to disk.
- Use unique temporary paths.
- Delete partial files after failure, timeout, or cancellation.
- Refuse a `Content-Length` over 2 GiB before streaming.
- Check streamed bytes as well.
- Accept only a safe `.synth` basename from remote filenames.
- Reject destinations outside the content directory.
- Resolve symlinks before path-containment checks.
- Skip archive metadata entries over 1 MiB.
- Fail closed on corrupt archives.

## 10. Testing and quality

### D44 — Real objects, local HTTP server

- xUnit v3 on Microsoft.Testing.Platform.
- Tests use real files in temporary directories and real application objects.
- HTTP is exercised through a local test server, not by mocking application code.
- Tests run serially because `FileUtils.OverrideSynthCustomContentDir` is static.
- Bug fixes get regression tests.
- New capabilities extend the test harness before release.

### D45 — Network coverage

- Every network operation has a mock test.
- Network tests are tagged `Category=Network`.
- CI has a dedicated network-mock job.
- CodeQL runs the same network mock suite.
- No live Synthriderz API is required in CI.

### D46 — Coverage gate

- Coverage is collected with the Microsoft.Testing.Platform coverage extension.
- A Cobertura report is uploaded by CI.
- The coverage floor is enforced by `scripts/coverage_summary.py`; the current floor is
  68% lines and 60% branches.
- Raising coverage is part of adding new capabilities; do not lower the floor without a
  documented reason.

### D50 — Build and style

- `dotnet format` is the source of truth for formatting.
- Analyzer checks and `-warnaserror` must pass.
- Central package versions live in `Directory.Packages.props`.
- Build metadata lives in `Directory.Build.props`.
- Builds are deterministic; nullable and implicit usings are enabled.
- Names are spelled out.
- Comments explain why, not what.
- Docstrings state what a method promises and what it returns on failure.
- Windows, macOS, and Linux must all be supported.

## 11. Release engineering

### D47 — One packaging implementation

`scripts/Publish-Release.ps1` is the only packager.

- `-BuildOnly`: build and verify into `dist/release/`; no Git or GitHub.
- `-NoPush`: publish an existing tag without pushing Git; CI uses this.
- With neither: push `main`, move the tag, and publish the release.

### D48 — CI and release separation

- `ci.yml` runs lint, tests, coverage, network mocks, security audit, dependency review,
  and a full five-archive package build on every push/PR. It publishes nothing.
- `release.yml` runs on a `v*` tag or a manual dispatch for an existing tag and creates or
  updates the GitHub release.
- The tag is `v<version>`.

### D49 — Archives, checksums, and verification

- One archive per runtime identifier:
  `SynthRiderzManager-<rid>_v<version with underscores>.zip`.
- Each archive contains `srm`, `srm-download`, and `srm-fix`.
- Executables are platform-named, for example `srm-linux-x64`.
- `.pdb` files are excluded.
- Linux/macOS executable bits are restored to `0755`.
- `SHA256SUMS.txt` uses `sha256sum` format.
- Release notes come from the README version section, then commit subjects.
- Artifacts are verified before upload.
- The packaged Linux CLI is smoke-tested.
- Stale ZIP/SHA assets not in the current set are removed.
- `scripts/Test-BuildChanges.ps1` is the local build-change gate.

## 12. Security

### D51 — Security baseline

- CodeQL for C# with a manual build.
- NuGet audit at low severity; NU1901–NU1904 are build errors.
- Dependency review blocks high-severity additions on pull requests.
- GitHub Actions are pinned by commit SHA.
- `persist-credentials: false` and least-privilege permissions.
- Workflow inputs are not interpolated into shell commands.
- gitleaks has been run against the working tree and shallow history.
- Package additions, workflow trigger/permission changes, and release/tag rewrites require
  explicit approval.

## 13. GUI

### D52 — Avalonia-first

Avalonia is the leading candidate because it supports Windows, macOS, Linux, and Android
while sharing C#/.NET code.

Quest-specific validation is still required for:

- 2D panel multitasking;
- background service;
- native notifications;
- shared-storage SQLite;
- atomic rename;
- timestamp setting;
- game-running detection;
- frame-time impact.

If Avalonia Android cannot support these reliably, fall back to Uno Platform or a native
Android shell with the shared core. Minimize platform-specific code behind interfaces.

## 14. Deferred and open items

### D53 — Deferred application work

GUI and Quest/Desktop application builds are deferred. Work stops before building the GUI
Quest and Desktop applications.

Remaining P1 product work:

- None. Removed-item tombstones and recheck (D14), explicit draft/status fields (D16),
  and local records for downloaded stage, avatar, and playlist files (D55) are implemented.

Remaining P2 work:

- GUI and Quest storage adapters.
- Quest live mode, deferred SynthDB queue, notifications, and auto-launch (D22-D26).

### D54 — Test layers and the coverage map

- Every change that adds or modifies behavior updates or adds tests in the same change.
- Every code path gets the applicable test layers: unit, functional, mocked network,
  integration, and packaging.
- `docs/testing.md` is the canonical source-by-source coverage map. Update it when a code
  path or its tests change.
- Network code gets a local-server test. CLI code gets a functional test through the real
  entry point. Process, lock, database, and file-safety code gets an integration test.
  Packaging changes get a release-verifier test and a package build.
- A path with no deterministic test is listed as a manual gate. It is not called complete
  until it has a harness or an explicit manual gate.


### D85 — One content-type profile and content-type-aware deferred writes

Every content type has one `ContentTypeDescriptor` in `ContentTypeCatalog`. It is the
single place that records the API segment, CDN bucket prefix, live-library folder and
classic alias, display and section names, default extension, accepted extensions, and the
capabilities the pipeline uses to choose a route. A type that keeps one file per version
uses the archive layout; stages use the stage layout; types that are listed directly in
the CDN bucket set the CDN-listing capability; the descriptor also names the SynthDB
timestamp table when one exists.

Callers resolve these values through the catalog. `FileUtils.GetContentDirectory`,
`ContentFileExtensions`, `ContentFileNamesBuilder`, `ContentApiSource`,
`CdnContentPaths`, `CdnCatalog`, the content download and install managers, and the CLI
path and capability checks no longer keep parallel type switches for the same facts.
Type-specific behavior that is not a shared fact stays explicit: map Z naming, stage
platform variants and template labels, paged map responses, and the API model type for
each bare-array collection.

Deferred SynthDB writes are content-type aware. `synthdb_pending_updates` records the
content type beside the path, content key, site ID, hash, and the insert, marker, and
timestamp flags. `CustomFileManager.ApplyPendingSynthDbUpdates` replays map rows through
the map upsert path and replays other types through the timestamp table named by their
descriptor. A stage timestamp that cannot be written while Synth Riders is open is queued
by `UpdateSynthDbContentTimestamps`; the next download or `srm fix` applies it. Pending
rows are cleared only after a successful write. `library.sqlite` schema version 9 adds the
content-type column and migrates in place.

Adding a content type now means adding one descriptor, one API model and collection
mapping when the response shape differs, and tests for its paths and SynthDB behavior. It
does not mean adding another folder, prefix, extension, or timestamp-table switch.

### D55 — Stage, avatar, and playlist downloads

Content downloads use the same `download` verb as beatmaps:

```text
srm download --type <beatmap|stage|avatar|playlist>[,...] [SynthRidersUC-directory] [options]
```

The type list accepts comma-separated or repeated values, including `beatmap`. When
`--type` is omitted, beatmaps are downloaded. The type comes from `ContentApiSource`, so
stages, avatars, and playlists use their bare-array endpoints. Maps stay on the paged map
path and keep their policy rules.

- Published items are downloaded by default. `--all` includes unpublished items.
- Files go to `CustomSongs`, `CustomStages`, `CustomAvatars` (or classic `Avatars`), and
  `CustomPlaylists`.
- A response filename or item filename is reduced to a safe basename. Only known
  extensions are accepted: `.stage`, `.stagequest`, `.spinstagequest`, `.stagedroid` for
  stages; `.vrm`, `.avatar`, `.avtr` for avatars; `.playlist` for playlists.
- Downloads use a partial temporary name. A file moves into place only after the
  transfer completes.
- Each successful download writes a `ContentFileRecord` with its content key, vote
  identity, role, SHA-256, length, primary flag, and timestamps. `srm report` shows those
  records, including missing local files.
- Stage timestamps are written to `StagesCache.date_created` by matching
  `file_name`. Avatars and playlists have no approved SynthDB table, so their timestamps
  remain in the local content-file record and report as tracked-only.
- `--refresh-timestamps` refreshes installed content files without downloading
  them again.
- `download` is the single download verb. The `content` namespace is used for
  `srm content recheck`, not for downloads.

### D60 — Library availability summary

`srm report summary [directory]` scans the current `CustomSongs` folder and reports these
categories separately:

- Maps no longer available: cached site state or a removed tombstone confirms the ID is
  missing, and the map has site history (Z metadata, cached API status, confirmed
  availability, or a tombstone). Drafts never belong here; removed drafts have their own
  category.
- Unpublished beatmaps: cached publication status says the map is not published, the
  map is not known missing, and either it has no publication history or the API confirmed
  it is still available. A confirmed-available cache entry is not required for a map that
  was never published.
- Unconfirmed beatmaps: a previously published map is cached as unpublished, but there is
  no confirmed-available or confirmed-missing entry. Rechecking availability, such as with
  `download --reconcile --refresh` or `report summary --refresh`, resolves these to
  unpublished or removed.
- Availability not checked: a map has Z metadata or a site identifier but no cached
  publication status and no confirmed availability or removal. These maps are listed
  explicitly instead of being omitted.
- Removed draft beatmaps: drafts that have a site identifier, no published version, and no
  confirmed site availability. Drafts never appear in the removed or unpublished lists.
- Unpublished draft beatmaps: drafts that have Z properties and cached site availability
  but no published version.
- Drafts with a published version: a draft that has a published local version, or whose
  cached status says it was published. These are archive candidates.
- Private drafts: draft filenames with no Z metadata, site identifier, or cached status.
- Maps never available on the site: no Z metadata, cached site status, confirmed
  availability, or tombstone.

Without `--refresh`, the report uses cached availability and tombstones and does not make
network requests. `--refresh` rechecks every current map ID, including files that are not in
the local database, and updates the availability cache before reporting. `--only` selects
categories and ``--exclude` suppresses them; both accept comma-separated names and
may be repeated. The category keys are `republished`, `removed`, `removed-drafts`,
`unpublished`, `unconfirmed`, `unchecked`, `unpublished-drafts`, `drafts-with-published`,
`private-drafts`, and `never-on-site`; `all` selects every category. Output prints the content root once and
lists relative paths. Archived folders are not scanned. A file
that cannot be read as a beatmap archive is skipped rather than guessed. SynthDB song names
use ` R-12308` for maps that were once published and are now confirmed missing. Removed
drafts keep ` Dr12308v3` because draft wins. Published Z maps use ` 12308`, private maps
use ` !Z!`, and full scans delete `TracksCache` rows whose files are no longer present.

### Open test gates

Quest/Android:

- Does shared-storage SQLite work reliably with `DELETE` journaling on each device?
- Does atomic rename work reliably on each device?
- Can file timestamps be set and verified on each device?
- Does `UsageStatsManager` reliably detect SynthRiders running?
- Are Android notifications visible/useful while in VR?
- What is the measured frame-time impact during background downloads?
- What sideload update UX and signing/checksum process will be used?
- Does Steam Frame use the same Android APK or a separate Linux build?

Product behavior:

- Does the game support an in-game refresh that picks up new files?
- Confirm the modern/classic layout for each supported Synth Riders version.
- Validate policy thresholds against real site data before enforcing them.

Archives:

- Verify a real game-encrypted `.synth` sample. Standard ZipCrypto/AES entries are covered
  by tests, but a non-standard container or key derivation would currently fail closed.

## 15. Current release state

Version 1.26.13 is the current release. Warnings always carry `[WARN]` and errors always
carry `[ERROR]` on the error stream, including inside progress blocks; warning rows alternate
yellow/dark yellow and error rows alternate red/dark red. Nested progress blocks flush
completed inner work above the parent and support arbitrary depth and detail-line counts.
Windows path labels use `%APPDATA%` and `%LOCALAPPDATA%` so remapped locations are
respected. It keeps the 1.26.10 baseline
unprefixed output, the 1.26.9 no-empty-prefix fix, the 1.26.8 verbose parity and
duplicate-status suppression, the 1.26.6 locale-aware counts, zero-work timestamp
suppression, and single-reporting phase behavior; the 1.26.5
`SynthRiderzManager <version>` startup banner, `--debug` append-only progress output, and
timestamped rolling logs under the platform local application-data folder. The 1.26.1
progress model remains: one
`ProgressReporter` handles operations, loops, and finalization, and routes every remaining
progress and permanent row client through it. Zero-download runs keep their local-beatmap
summary visible with the cutoff included, while timestamp finalization uses a new progress
block. The direct `ConsoleOutput` progress and row helpers remain removed, database cleanup
uses its final library wording, temporary download directories are announced only when
work is found, and walk summaries overwrite the last probe row. The content-root precedence
fix from 1.26.2 and the shared content-type catalog and content-type-aware deferred SynthDB
writes introduced in 1.26.0 remain.
Version 1.25.15 added incremental finalization, deferred map writes in `library.sqlite`,
and timestamped database backups. Version 1.25.11 added startup load messages using `from`, report
accepts a content root anywhere, shared-hash local files are labelled in reports,
cancelled downloads do not emit errors, and plain download output uses beatmap
terminology. Startup paths use `Content Root:`, `%APPDATA%`,
and `<Content Root>`, and IDs above the latest published beatmap ID are ignored rather
than counted or cached as missing. The installed beatmap scan summary is compact enough
to avoid mid-word truncation, and missing beatmap diagnostics include the known API and
local metadata. Version 1.25.9 separated shared-hash version files from newly
added maps. Version 1.25.8 introduced coloured walk-summary labels, emitted the
summary once at completion, reported cleanup as `None removed` or `N removed`, named
newly confirmed missing beatmap IDs, and reused confirmed-missing cache entries. Version 1.25.7 reports the installed
beatmap scan in one summary line with indexed, added, and skipped counts. Version 1.25.6 reports database cleanup
once per run; the scan debug line is gone, and empty post-walk cleanup is silent. Version
1.25.5 reuses cached
API map metadata in prefetch and persists confirmed-missing IDs. Version 1.25.4 puts stage release versions in
parentheses after the title and reports only the completion line for quick operations.
Version 1.25.3 buffers redirected progress output and writes it once at completion, uses
consistent walk summary labels, ends availability and prefetch with one status line, and
keeps expected backup copies quiet. Version 1.25.2 uses the progress reporter for database
cleanup so the start line is replaced by the completion line; reports the metadata cache
composition (preloaded plus newly cached) and explains the prefetch difference in verbose
output; and checks for a running game once before both SynthDB writes so the refusal is one
message. It
also keeps the end of long progress lines, including quoted paths and completion times;
reports beatmap scan totals in two summary rows with separate new and existing counts;
colours retry notices and reports a successful retry; shows content-root-relative paths in
backup retention notices; and documents every scan counter in `srm download --help`. Version 1.25.0 names downloaded stage files with the
stage title, optional release version, creator, site ID, and template label; infers stage
platform and template defaults from the content root; adds policy defaults and explicit
`--stage-platform`/`--stage-template` overrides; makes `--all` select every stage variant
unless a flag overrides it; and reports database cleanup counts, entries, and elapsed time.
Version 1.24.1 fixed legacy variants inside current stage records, named the stage and file
variant in dry-run and verbose output, recognized removed stages from embedded IDs, and
removed exact same-platform duplicate stage files. Version 1.24.0 removed the
`Launch Synth Riders` completion line, recognized stage files from cached API metadata,
selected current or legacy PC/Quest stage files, reused existing platform files with
matching API sizes, refreshed timestamps on reuse, and dropped the per-item
`Reusing existing` verbose line. Version 1.23.0
follows the modern or legacy stage layout, normalizes avatar and playlist filenames with
first-download provenance, records the stage template version for v1 and v2 files, reports
progress during content downloads, handles Ctrl+C with exit code 130, and prefers cached
API metadata. Version 1.22.2 kept existing
maps without `--overwrite` even when timestamp repair changed their archive size,
summarized kept paths unless `--verbose` was used, removed duplicate map actions, and kept
one content file per target filename. Version 1.22.1 added progress rows for local mirror
scans, install planning, content reconciliation, and map or content processing, and
limited ordinary local-map reuse hashing to `--overwrite` and `--verify-etag`. Version
1.22.0 aligned
`srm cdn install` and `srm cdn backfill` around
`--source <mirror>`, comma-separated or repeated `--type` values, and matching help
sections. `install --dry-run` lists concrete file changes and writes no database or files.
Matching content is never overwritten, and SHA-256 matching recognizes identical content
under a different filename. `download`, `fix`, and `content` now return the shared exit
codes. Version 1.21.0 added `srm cdn install --source`, which installs maps, stages,
avatars, and playlists from a local CDN mirror without contacting the Synthriderz CDN or
API. Version 1.20.4 always listed CDN backfill assets grouped by content type, printed each
source and destination root once, used relative file rows, listed explicitly skipped assets
with reasons, and removed the redundant dry-run copy rows.
Version 1.20.3 removed blank
lines from single-line progress blocks, kept database saves on one progress row, formatted
queued and downloaded beatmap rows consistently with alternating shades, and reported the
final download count. Version 1.20.2 named each duplicate-cleanup root once and printed only
the paths relative to it. Version 1.20.1 fixed parallel CDN progress rendering,
sanitized unsafe playlist filenames in `srm cdn mirror`, and removed byte-identical
duplicate map files from active and move-only archive folders and from map mirrors.
Version 1.20.0 added `srm cdn backfill`, which copies local library assets missing from a
CDN mirror into the mirror's bucket layout, and recognizes `.spinstage` files as managed
stage content. Version 1.19.3 added `--raw` CDN mirror mode
and repaired Windows PowerShell paths that end with a backslash before the closing quote.
Version 1.19.2 added `--type all` and single-dash aliases to `srm cdn`, and repaired the
same Windows quoting case. Version 1.19.1 fixed archive cleanup rows so they alternate
colors and closed local database saves with a completion line that includes the elapsed
time.

Version 1.19.0 made stage, avatar, playlist, and map downloads hash-first, so renamed
files keep their records and filenames instead of being downloaded again. It also carries
the Phase 0 evidence review and the 1.18.0 `srm cdn --all`, named CLI diagnostics,
alternating row shades, and map-only `srm download --type beatmap --all` fixes.

Version 1.17.0 removed the legacy `FileGen`/`FakeTimes` projects, the timestamp-mapping
pipeline, and the old `SRQD_*` state paths; added mapper auto-refresh, locale-aware number
formatting, colored mapper output, and the centralized console palette.

The 1.12–1.16 lines added timestamp provenance, compact SynthDB markers, CDN mirror and
install, archive lifecycle and draft retention, metadata review and per-file overrides, the
availability summary, stage/avatar/playlist downloads, and the local download policy. The
implementation status table above is the source of truth for what remains. The P1
content-identity, status, tombstone, and ManagerRoot work is implemented. Quest, live mode,
and the GUI remain deferred. The only open verification gate is a real game-encrypted
`.synth` sample.
