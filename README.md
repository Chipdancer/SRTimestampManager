# SynthRiderzManager

Standalone utilities for downloading Synth Riders custom beatmaps, repairing song timestamps, and generating local timestamp mappings. The command-line tools show concise, color-coded status output; use `--verbose` for detailed processing and progress information. Help is available with `--help`, `-h`, `/?`, or `srm help [command]`.

The primary entry point is `srm`:

```text
srm download [options]     # download beatmaps, stages, avatars, or playlists
srm cdn --install          # install missing CDN versions into the live library
srm cdn --output <dir>     # mirror CDN archives (latest version by default)
srm fix [directory]        # apply saved timestamp corrections
srm gen                    # generate sr_timestamp_mapping.json
srm fake-times [directory] # assign ordered timestamps from beatmap IDs
srm policy [command]       # inspect or edit download policy
srm report <content|mapper|summary> # show cached history or library availability
srm content recheck       # clear a removed tombstone and check an item again
srm help [command]        # show general or command-specific help
srm --version
```

The original executables (`SRDownloadAll`, `SRTimestampFixer`, `SRTimestampFileGen`, and `SRTimestampFixerFakeTimes`) remain available as legacy aliases with their original arguments.

## Synth Riders custom content directory

Tools that accept `[SynthRidersUC-directory]` use the platform default when the argument is omitted. A directory may also be the first argument: `srm <directory> <command>`. The CLI accepts a `SynthRidersUC` folder, a parent that contains one, or a `CustomSongs` folder, and resolves the modern or legacy layout automatically.

| Platform | Default locations, checked in order |
| --- | --- |
| Windows | `C:\Program Files (x86)\Steam\steamapps\common\SynthRiders\SynthRidersUC`, then `C:\Program Files\Steam\steamapps\common\SynthRiders\SynthRidersUC` |
| macOS | `~/Library/Application Support/Steam/steamapps/common/SynthRiders/SynthRidersUC` |
| Linux | `~/.steam/steam`, `~/.steam/root`, `~/.local/share/Steam`, the Steam Flatpak data directory, then the Steam Snap data directory, each under `steamapps/common/SynthRiders/SynthRidersUC` |

Set `SYNTHRIDERS_UC` to override the default for every tool, or pass a different directory as the optional positional argument when Synth Riders is installed elsewhere.

## Concurrency and recovery

Only one SynthRiderzManager process may touch the shared data at a time. A lock file in
the shared manager state directory makes a second run stop with the holder's PID and start
time; the operating system releases the lock if a process crashes. Shared state lives in
`%APPDATA%\SynthRiderzManager\` on Windows (`~/.config/SynthRiderzManager/` on Linux and
`~/Library/Application Support/SynthRiderzManager/` on macOS). `api-cache.sqlite` holds
API availability, markers, vote and mapper history, removed-item tombstones, policy, and
other data that is valid across installations. Per-installation state lives under
`<SynthRidersUC-directory>/SynthRiderzManager/`; `library.sqlite` holds the installed map
and content-file records for that content root. Both databases use normalized tables with
indexed keys and a backup, so an interrupted save leaves the previous database usable.
State from the older per-user folder and `libraries/<content-dir-hash>/SRQD_local.db` is
migrated automatically. SynthDB updates run in a transaction and also keep a backup.

## Download (`srm download` / `SRDownloadAll`)

Downloads beatmaps from SynthRiderz and fallback sources, reconciles installed versions, and updates the Synth Riders database.

```text
srm download [SynthRidersUC-directory] [options]
SRDownloadAll [SynthRidersUC-directory] [options]   # legacy alias
```

By default, SRDownloadAll downloads published maps since the last successful run. On the first run, it starts at the Unix epoch. Use `--type stage`, `--type avatar`, or `--type playlist` to download other Synthriderz content.

### Content downloads

```text
srm download --type <stage|avatar|playlist> [SynthRidersUC-directory] [options]
```

Content downloads use the bare-array Synthriderz collections (`/api/models/stages`, `/api/models/avatars`, and `/api/playlists`). Only published items are downloaded unless `--all` (or the matching `--all-stages`, `--all-avatars`, or `--all-playlists`) is given. Files go to `CustomStages`, `CustomAvatars` (or the legacy `Avatars` folder), and `CustomPlaylists`. Each file is written to a partial temporary name and moved into place only after the download completes. A response filename is reduced to a safe basename, and unsupported extensions are rejected. Stage timestamps are written to `StagesCache.date_created` when the row exists; avatars and playlists stay tracked in the local content-file record. Use `--update-existing-timestamps` to refresh installed content without downloading it again.

### Download policy

```text
srm policy show
srm policy block uploader <id> [--username <name>] [--types maps,stages,avatars,playlists] [--reason <text>]
srm policy unblock uploader <id> [--types <list>]
srm policy block content <map|stage|avatar|playlist>:<id> [--reason <text>]
srm policy unblock content <map|stage|avatar|playlist>:<id>
srm policy set [--min-upvotes <n>] [--min-vote-diff <n>] [--min-downloads <n>]
                [--min-rating <0-1>] [--max-downvote-ratio <percent>]
                [--require-star-mapper] [--require-hot-mapper]
                [--clear-mapper-requirements]
```

Policy is stored locally in `<persistent>/SRQD_policy.json`. Uploader blocks are scoped by content type, so blocking a mapper for maps does not block their stages or avatars. Content blocks identify one item by type and site ID. Thresholds are optional; `none` disables one. Rating uses the site's `0` to `1` value. `--require-star-mapper` and `--require-hot-mapper` apply to maps and use the cached `/api/beatmappers` flags.

Normal downloads skip blocked content and report every reason:

```text
Skipped by policy: map 342: downvote ratio 22% (11/50)
Skipped by policy: map 999: uploader blocked (user 4958)
```

`--all-beatmaps`, `--all`, `--all-stages`, `--all-avatars`, and `--all-playlists` are brute-force modes. They download blocked content but report what would have failed. For one normal run, `--allow-uploader <id>` or `--allow-content <type>:<id>` overrides a specific block, while `--override-policy --reason "text"` bypasses policy. Overrides do not disable integrity, path, platform, or partial-file safety checks.

### Vote and mapper reports

```text
srm report map:342
srm report stage 17
srm report mapper --refresh
srm report mapper <username|user-id>
```

Vote history is a local cache of publicly visible vote values. Each time map or content metadata is fetched, the current values are recorded in `api-cache.sqlite`, bucketed by UTC day and kept separate per site version. Reports list the local files attached to the content ID, including stage, avatar, and playlist records, and show a confirmed-removal tombstone when one exists.

`srm report summary [SynthRidersUC-directory]` (alias `srm report availability`) scans the
current `CustomSongs` folder and prints separate lists for maps no longer available on the
site, unpublished beatmaps, unconfirmed previously published beatmaps, maps whose
availability has not been checked, unpublished draft beatmaps, drafts with a published
version (archive candidates), private drafts with no Z properties, and local maps that
were never available on the site. A draft with a site identifier, no published version,
and no site availability is reported as removed. Unpublished beatmaps are identified from
cached publication status, even when the availability cache has no confirmed-available
entry. A previously published map with no confirmed-available or confirmed-missing entry
is listed as unconfirmed. Maps with Z metadata but no cached site status are listed as
not checked instead of being silently omitted. Without `--force`, the report uses cached
availability and tombstones and does not make network requests. With `--force`, it
rechecks every current map ID, including files that are not in the local database, and
updates the cache before reporting.

Use `--only` to select categories and `--hide` (or `--exclude`) to suppress them. Both
accept comma-separated names and may be repeated. Category names are `removed`,
`unpublished`, `unconfirmed`, `unchecked`, `unpublished-drafts`,
`drafts-with-published`, `private-drafts`, and `never-on-site`; `all` selects every
category. For example:

```text
srm report availability --only removed,unchecked
srm report availability --hide private-drafts --hide never-on-site
```

The filters affect output only; `--force` still rechecks every current map ID.

Mapper history is fetched from the paged `/api/beatmappers` endpoint. `--refresh` updates the shared cache; without a selector the command lists cached mappers and their star/hot flags. `srm report mapper <selector>` prints the current snapshot and its daily buckets.

Normal output reports progress for installed beatmap and SynthDB marker scans, timestamp updates, archive reconciliation, API pagination, downloads, and torrent imports. Each successful new beatmap is listed with its ID, title, artist, mapper, and full filename, and the final completion count reflects successful downloads. Page progress is consolidated to avoid duplicate request/result lines for a single-page response, and empty download runs omit download progress. `--verbose` adds detailed database, request, and summary-scan diagnostics.

### Download selection

| Option | Behavior |
| --- | --- |
| `--last-week`, `--last-month`, `--last-3months`, `--last-year`, `--all-time` | Download published maps within the selected period. Choose one; these cannot be combined with `--all-beatmaps`. |
| `--all-beatmaps` | Probe beatmap IDs from `1` (or `--start-id`) through `--end-id`, or 100 past the latest published ID when no end is given. By default only published, non-draft maps and the current version are selected. When the start ID is at or beyond the latest published ID, the default end is 100 past the start. |
| `--start-id <id>` | Set the first ID for `--all-beatmaps`; the default is `1`. |
| `--end-id <id>` | Set the last ID for `--all-beatmaps`; the default is 100 past the latest published ID, or 100 past the start ID when the start is at or beyond the latest. |
| `--include-drafts` | Include `DRAFT-` and `is_draft` maps in an all-beatmaps scan. |
| `--include-unpublished` | Include visible unpublished maps in an all-beatmaps scan. |
| `--all-versions` | Also install older CDN versions for the scanned map IDs. Requires `--all-beatmaps`. |
| `--force-probe` | Retry IDs previously cached as missing during an all-beatmaps scan. |
| `--ignore-drafts` | Legacy alias for the default draft exclusion. It cannot be combined with `--include-drafts`. |
| `--skip-converts` | Exclude Beat Saber conversions. |
| `--skip-automapper` | Exclude Automapper maps. |
| `--allow-uploader <id>` | Allow one blocked uploader for this run. |
| `--allow-content <type>:<id>` | Allow one blocked content item for this run. |
| `--override-policy --reason "text"` | Bypass policy for this run and record why. |

Missing IDs are cached locally to avoid probing the same gaps on later runs. The cache is bounded by the latest published ID. ID probing can find unpublished drafts when their download endpoint is available. The live scan status reports published, unpublished, draft, installed, filtered, missing, unclassified, and failed maps.

### Installed versions and duplicate hashes

Superseded maps are archived instead of overwritten. Older drafts normally go to `OLD_DRAFTS`; other superseded versions go to `OLD_VERSIONS`. Unpublished maps are copied to `UNPUBLISHED` and that copy is removed when the map is published. Byte-identical archived copies are removed when a same-named copy exists in `CustomSongs`.

When two installed files have the same content hash, SRDownloadAll checks both beatmap IDs against the API:

- If one is confirmed unavailable, that file is moved to `OLD_VERSIONS`. If it was the database entry, the entry is replaced with the surviving file's metadata and path.
- If both are still available, no automatic move is made; a warning recommends manually choosing which copy to keep.
- If both are unavailable, a warning is shown and neither the files nor database are changed.
- Transient API failures are treated as unknown, not as proof that a map is unavailable.

When scanning a different Synth Riders installation, an identical ID/hash already indexed from another installation is replaced with the selected installation's path instead of being reported as a duplicate.

Downloaded files are reconciled against installed content to avoid repeatedly downloading a map when its local identity differs from API metadata but the file bytes match.

### Other options

| Option | Behavior |
| --- | --- |
| `--summary` | Reconcile duplicate current versions into `OLD_VERSIONS`, remove byte-identical archived copies, list versions in `CustomSongs`, `OLD_DRAFTS`, `OLD_VERSIONS`, and `UNPUBLISHED`, then report mutually exclusive current-map counts. Uses cached API availability; add `--force` to refresh it. |
| `--force` | With `--summary`, recheck cached unavailable, unpublished/UNCONFIRMED, DRAFT, and `UNPUBLISHED`-folder IDs against SynthRiderz.com. |
| `--dry-run` | Preview API results and file cleanup without downloading, moving, deleting, or updating local database/cache data. Can be used with `--summary`. |
| `--update-existing-timestamps` | Check all installed maps, or installed content with `--type`, instead of only new files. |
| `--archive-duplicate-drafts` | For `--all-beatmaps`, explicitly archive drafts that match a published map. This is the default behavior. |
| `--delete-duplicate-drafts` | For `--all-beatmaps`, delete matching drafts after reporting them. |
| `--type <stage\|avatar\|playlist>` | Download a non-map content type instead of beatmaps. |
| `--all`, `--all-stages`, `--all-avatars`, `--all-playlists` | With `--type`, include unpublished items and bypass policy. |
| `--verbose` | Show detailed processing, request, database, and summary diagnostics. |
| `--help`, `-h`, `/?` | Show command usage and options. |

In `--summary`, the highest filename version in `CustomSongs` is marked `Current`; file modification time breaks ties. If there is no active copy, an `UNPUBLISHED` copy is marked current. Summary output includes installed versions and mutually exclusive current-map counts: `Not on Z`, `DRAFT`, `UNPUBLISHED`, `UNCONFIRMED`, `REMOVED`, and `PUBLISHED`. `UNCONFIRMED` means a previously published map is cached as unpublished but has no confirmed-available entry; run `--summary --force` to resolve it to `UNPUBLISHED` or `REMOVED`.

SynthDB timestamps use the API's published, updated, created, or uploaded time when available. Otherwise, SRDownloadAll uses the newest valid non-metadata entry timestamp from the `.synth` archive, cached by file size and modification time. For a map that has been removed from the site, a `synthriderz.meta.json` timestamp more than one day away from the newest other JSON/BIN timestamp is rejected in favor of the newer archive timestamp. Existing timestamps are changed only when their value differs.

On non-dry-run `--all-beatmaps` and `--summary` runs, song-name markers are checked for every installed map tracked by SynthDB. Regular incremental downloads check only maps present in that run's API results. In the full-scan modes, filenames beginning with `DRAFT-` receive a DRAFT marker, including when that map exists on SynthRiderz; a filename like `DRAFT-12308-v3-...` gets `(DRAFT 12308 v3)`, while placeholder IDs such as `XXXX` are omitted. A DRAFT filename that exists on the API gets only its DRAFT marker, even if the API reports `published: false`. A draft with a site ID, no published version, and no cached site availability gets `(REMOVED DRAFT 12308 v3)` instead. A draft with a published version remains a DRAFT marker because it is an archive candidate. For non-DRAFT filenames, a map that was published and is now confirmed missing gets a `REMOVED` marker, e.g. `(REMOVED 12308)`. Unpublished markers use cached API publication status, local unpublished status, or `UNPUBLISHED` folder placement when no API result is known. A known `published: true` result suppresses the marker; `published: false` qualifies. Once a map is confirmed published, that history survives a later removal so the REMOVED marker can be applied. `--summary` uses cached data without requests by default, while `--summary --force` rechecks every active map ID, cached missing IDs, and DRAFT IDs. A confirmed missing ID that has no active file is reported separately as `Confirmed missing with no active copy`. Confirmed API availability and absence are cached in `api-cache.sqlite`. `--all-beatmaps` continues to check missing IDs against the API. Applicable markers are combined into one suffix, e.g. `(REMOVED 12308 AUTOMAPPER)`, `(REMOVED DRAFT 12308 v3)`, or `(UNPUBLISHED DRAFT 12308 v3 AUTOMAPPER BEAT SABER CONVERT)`. Marker keywords are uppercase. Existing known markers are removed before the combined marker is added, so duplicate or mixed-case markers are collapsed to one canonical suffix. The base title comes from `Name` in the local `beatmap.meta.json`, then API metadata, then the existing SynthDB title. Beat Saber Convert and Automapper markers use current, cached API, or existing marker state; once a source confirms either flag, a sparse fallback response cannot clear it. The marker cache is replaced to reflect the current marker set. Maps without a `TracksCache` row are not inserted. In full-scan modes, `TracksCache` rows whose `file_name` no longer exists under `CustomSongs`, `OLD_DRAFTS`, `OLD_VERSIONS`, or `UNPUBLISHED` are deleted. `--summary --dry-run` skips all SynthDB updates.

Examples:

```powershell
srm download 'E:\SteamLibrary\steamapps\common\SynthRiders\SynthRidersUC'
srm download --last-3months
srm download --all-beatmaps --start-id 5000 --end-id 6000
srm download --all-beatmaps --start-id 5000 --end-id 6000 --include-drafts --include-unpublished --all-versions
srm download --summary --dry-run --verbose
srm download --type stage --dry-run
srm download --type playlist --all
srm policy block uploader 4958 --types maps --reason "broken maps"
srm download --allow-uploader 4958
srm download --override-policy --reason "manual review"
```

## CDN archive (`srm cdn`)

The CDN command has two modes.

`srm cdn --install` integrates the public Synthriderz CDN with the live library. It uses the
Synthriderz API to classify each map. By default it selects published maps only and keeps
only the highest version per map. Add `--include-drafts`, `--include-unpublished`, and
`--all-versions` to widen the selection. The destination table is:

| API state | Current version | Older versions with `--all-versions` |
| --- | --- | --- |
| Published | `CustomSongs` | `OLD_VERSIONS` |
| Draft | `CustomSongs` | `OLD_DRAFTS` |
| Unpublished | `CustomSongs` plus an `UNPUBLISHED` copy | `OLD_VERSIONS` |
| Removed | `REMOVED` | `REMOVED` (or `OLD_DRAFTS` for a known draft) |

Existing files are found in `CustomSongs`, `OLD_DRAFTS`, `OLD_VERSIONS`, `UNPUBLISHED`,
`REMOVED`, and `PRIVATE`. A file in the wrong folder is moved or copied instead of downloaded.
Only a file missing from every folder is fetched from the CDN. The install updates
`library.sqlite` and applies timestamps.

`srm cdn --output <directory>` is the mirror mode. It reads the S3-compatible bucket
listing, keeps the highest published version per map by default, and writes only the
archive tree. It does not write to `CustomSongs`, SynthDB, or `library.sqlite`. Use
`--all-versions` to keep every stored version. Both modes use the Synthriderz API for
publication filters; mirror mode still never installs files into the live library.

```text
srm cdn --install [options]
srm cdn --output <directory> [options]
srm cdn <directory> [options]
srm cdn-download --install [options]               # alias
srm download-cdn --install [options]               # alias
```

The mirror keeps the bucket layout:

```text
<directory>/beatmaps/<map-id>/<filename>
```

| Option | Behavior |
| --- | --- |
| `--install` | Install into the live library instead of mirroring the bucket. |
| `--library <directory>` | Local SynthRidersUC root for `--install`. A leading directory also works. |
| `--output <directory>` | Mirror destination root. Required unless `--install`. |
| `--dry-run` | List maps, files, routing, and total size without writing. |
| `--all-versions` | Keep every stored version for each map ID. |
| `--latest-only` | Keep only the highest `vN` version. This is the default; the flag is a compatibility alias. |
| `--include-drafts` | Include draft maps. |
| `--include-unpublished` | Include unpublished maps. |
| `--start-id <id>`, `--end-id <id>` | Restrict the map ID range. |
| `--overwrite` | Download even when a file with the same size already exists. |
| `--verify-etag` | Verify single-part MD5 ETags after download. |
| `--max-concurrent <1-16>` | Parallel downloads. Default: `4`. |
| `--timeout <seconds>` | Per-request timeout. Default: `120`. |
| `--verbose` | Show listing pages and skipped files. |

The listing is paginated with continuation tokens. An interrupted run resumes by skipping
existing files whose size matches the listing. A download is written to a partial file and
moved into place only after its size matches; `--verify-etag` adds an integrity check. The
command does not need a filename in advance.

Install mode always uses the API timestamp first. If a map has been removed from the site,
the timestamp inside `synthriderz.meta.json` is compared with the newest date in the other
JSON and BIN entries. When the metadata timestamp is off by more than one day, the newer
archive timestamp wins.

The bucket can contain tens of thousands of large archives. Use `--dry-run` first and check
free space.

```powershell
srm cdn --install --dry-run
srm "C:\...\SynthRidersUC" cdn --install
srm cdn --output D:\SynthRiderzCDN --dry-run
srm cdn --output D:\SynthRiderzCDN --all-versions
srm cdn --output D:\SynthRiderzCDN --start-id 6463 --end-id 6463
```

## Fix (`srm fix` / `SRTimestampFixer`)

Applies the saved `sr_timestamp_mapping.json` timestamp corrections to `.synth` files in the Synth Riders content directory and updates the Synth Riders database. Both the filesystem timestamps and the database entries are updated.

```text
srm fix [SynthRidersUC-directory]
SRTimestampFixer [SynthRidersUC-directory]   # legacy alias
```

Example:

```powershell
srm fix 'E:\SteamLibrary\steamapps\common\SynthRiders\SynthRidersUC'
```

## Generate mapping (`srm gen` / `SRTimestampFileGen`)

Generates `sr_timestamp_mapping.json` from locally installed custom songs and writes it to the current working directory. It uses the platform's default Synth Riders custom content directory.

```text
srm gen
SRTimestampFileGen   # legacy alias
```

## Fake times (`srm fake-times` / `SRTimestampFixerFakeTimes`)

Legacy workaround that assigns ordered timestamps based on beatmap IDs and updates the Synth Riders database. It skips songs whose filename starts with `DRAFT`.

```text
srm fake-times [SynthRidersUC-directory]
SRTimestampFixerFakeTimes [SynthRidersUC-directory]   # legacy alias
```

## Unreleased

- `srm cdn` now keeps only the highest published version per map by default in both mirror and install modes. `--all-versions` restores every stored version, and `--latest-only` remains a compatibility alias.
- Added `--include-drafts` and `--include-unpublished` to `srm cdn` and `srm download --all-beatmaps`. Drafts and unpublished maps are excluded by default.
- Added `--all-versions` to `srm download --all-beatmaps`, which reuses the CDN installer to add older versions for the scanned map IDs.
- `srm cdn --output` now classifies maps through the Synthriderz API for publication filters while still writing only the archive tree.

## Version 1.12.2

- Added `srm cdn --install`, which joins the public CDN listing with the live Synthriderz API and places missing archives in `CustomSongs`, `OLD_VERSIONS`, `OLD_DRAFTS`, `REMOVED`, and `UNPUBLISHED`. `srm cdn --output` remains the bucket mirror.
- CDN install reuses or moves existing files, downloads only missing archives, updates `library.sqlite`, clears stale removal tombstones, and applies API-first timestamps. Older versions use their archive timestamp.
- Added `ContentRootResolver` so commands accept a parent folder, a `SynthRidersUC` root, or a `CustomSongs` folder and detect modern or classic layout automatically.
- Removed maps now use the newest other JSON/BIN archive timestamp when `synthriderz.meta.json` is more than one day away from it.
- Release verification now checks the packaged help for `cdn`, `policy`, `content`, and `report`.
- Added timestamp provenance: every map and content file records the site timestamps, local mapping, archive metadata and fallback, filesystem value, SynthDB value, source, and state.
- `srm report <content-key>` prints the timestamp provenance, publication uncertainty, archive metadata source and API match, archive fallback entry, and the SynthDB table, column, and key used for a write.
- Stage downloads and `--update-existing-timestamps` write `StagesCache.date_created` by `file_name` when the table and row exist. Avatars and playlists have no approved SynthDB table and stay tracked locally.
- `srm download --type <stage|avatar|playlist> --update-existing-timestamps` refreshes installed content timestamps without downloading the files again.
- Added `ContentMetadataSnapshot` persistence for maps, stages, avatars, and playlists, and schema v4 tables for content metadata and map version history.
- Added `.synth` archive metadata reading with `synthriderz.meta.json` validation against API `uploaded_at`; other-file archive dates are only a fallback when that metadata is absent. The `.synth` file mtime is never a timestamp source.
- Added `srm report <content-key>` timestamp and map-version details.
- Added map version helpers and SynthDB markers: a single unversioned published map uses `({id})`; multiple or versioned published maps use `({id} VERSION {x})`.
- Added archive destination classification and copy-only backups: `UNPUBLISHED` and `PRIVATE` keep one backup per map, reclassification removes stale copies, move-only archives delete their SynthDB rows, and `srm report` shows the destination and version history.
- Added runtime-only encrypted `.synth` metadata reading through `--synth-password` or `--synth-password-file` for `download`, `content`, `report`, and `fix`; missing or wrong passwords fail closed.
- Copy-only backup reclassification and deletion now record a `deleted` version state with history.
- `srm report` shows encrypted archive entry counts and the detected encryption method without printing the password.
- Archive parsing handles `beatmap.meta.bin` JSON, UTF-16 `track.data.json`, and numeric `ModifiedTime` fallback timestamps.
- SynthDB song-name updates reuse the archive reader, so encrypted maps and `.bin` metadata are read without loading audio entries.
- Added release-engineering tests for schema v4, archive metadata, timestamp precedence, version parsing, archive copy/move behavior, SynthDB row deletion, encrypted archive metadata, and captured Z API fixtures.
- `srm report summary` and `srm report availability` accept repeatable `--only` and `--hide`/`--exclude` category filters.

## Version 1.12.1

- Fixed removed-map detection for installed beatmaps that return `404` from the site. They are now recorded as removed tombstones and reported under `REMOVED`.
- `download --summary --force` now checks every current map file, including beatmaps that are not in the local database.
- `report availability --force` rechecks current map IDs and records confirmed missing maps as removed.
- Maps with Z metadata but no cached site status are reported under a new `Availability not checked` category instead of being omitted.

## Version 1.12.0

- `srm download --summary --force` now rechecks every active map, so previously published maps that were removed are reported as `REMOVED` instead of remaining `PUBLISHED`.
- Confirmed missing IDs that only have archived copies are reported separately, with their IDs.
- Shared API state moved to `%APPDATA%\SynthRiderzManager\`; per-installation `library.sqlite` stays under `<SynthRidersUC>/SynthRiderzManager/`.
- Replaced the single JSON state rows in `library.sqlite` and `api-cache.sqlite` with normalized tables, keys, and indexes. Existing JSON state is migrated on load.

## Version 1.11.3

- Separated removed maps from unpublished maps in `srm report summary`; previously published maps with no confirmed availability are reported as `UNCONFIRMED`.
- Normalized SynthDB markers to uppercase keywords, collapsed duplicate markers, and reused confirmed Automapper and Beat Saber Convert markers when the local status cache is sparse.
- Deleted SynthDB `TracksCache` rows whose map files are no longer present during full-scan marker updates.

## Version 1.11.2

- Fixed `srm <SynthRidersUC-directory> --help` and `--version` to show global help or version instead of an unknown-command error.

## Version 1.11.1

- Fixed `srm report summary` to list unpublished beatmaps separately from unpublished draft beatmaps, including maps whose availability cache has no confirmed-available entry.

## Version 1.11.0

- Expanded `srm` help with grouped commands, examples, `srm help <command>`, state-file locations, and exit codes.
- Split `srm report summary` into removed, unpublished, archive-candidate drafts, on-site drafts, private drafts, and never-on-site maps.
- Added `(Removed)` and `(Removed Draft #### v#)` SynthDB song-name markers for maps that are no longer available from SynthRiderz.

## Version 1.10.0

- Moved manager state under `<ContentRoot>/SynthRiderzManager/` and switched the default state files to `library.sqlite` and `api-cache.sqlite`; older state is migrated once.
- Added explicit published, unpublished, draft, and removed status handling, including `is_draft` metadata and draft-aware content downloads.
- Added removed-item tombstones, `srm content recheck`, and `--recheck-removed`.
- Registered downloaded stages, avatars, and playlists as local content files with vote identities, SHA-256 hashes, lengths, roles, and primary flags.
- Added the required “Downloads complete. Return to Synth Riders and refresh custom content.” notice after successful downloads.
- Added `srm report summary` (alias `srm report availability`) for library availability reporting.

## Version 1.9.0

- Added mapper history from `/api/beatmappers`, `srm report mapper`, and star/hot mapper policy rules.
- Added schema versions and in-place migrations for the local database, API cache, policy file, and map metadata cache.
- Recorded per-file timestamp state and probed each content root for timestamp and atomic-rename support.
- Merged partial map metadata instead of replacing cached entries, filtered torrent downloads by difficulty, verified local torrent copies by SHA-256, and deleted empty downloaded maps.
- Re-probed a content root after an unexpected timestamp-write failure instead of trusting a stale capability forever.
- Treated an empty difficulty selection as no filter, followed API totals for short mapper pages, and removed a duplicate Unity HTTP request construction.
- Kept persistent state out of the working directory when the OS reports no local application-data folder.

## Version 1.8.0

- Added a local download policy with type-scoped uploader blocks, content blocks, configurable vote/rating/download thresholds, `srm policy` management, per-run overrides, and brute-force would-fail reporting.
- Preserved confirmed Beat Saber Convert and Automapper flags across sparse fallback API responses so SynthDB markers and summary counts stay correct.
- Replaced repeated database-save lines with progress status, reported metadata prefetch progress, and removed the duplicate API cache load at startup.

## Version 1.7.0

- Added functional tests for every CLI entry point and the repository fallback flow, using real temporary libraries and a local HTTP server.
- Added dedicated CI functional and network-mock jobs, and raised the coverage floor to 52% lines and 43% branches.
- Added `docs/testing.md`, a source-by-source map of unit, functional, mocked-network, integration, and packaging coverage, including the remaining manual gates.
- Made CLI entry points and content API endpoints injectable so tests exercise the real production paths instead of mocks.
- Normalized torrent destination paths on every platform so backslash-separated names cannot escape `CustomSongs`.

## Version 1.6.3

- Added mock HTTP tests for every network path: API pages, map lookup, ID ranges, downloads, metadata fallback, magnet links, and HTTP retries.
- Added a dedicated CI network-mock job and run the same mock suite inside CodeQL.
- Added `scripts/Test-BuildChanges.ps1`, a shared release verifier, and tests for the verifier so source checks, archive contents, checksums, notes, and packaged CLI behavior use one path.
- Added CI coverage collection with a coverage floor and an uploaded Cobertura report.

## Version 1.6.2

- Fixed fallback download accounting: a fallback source that succeeds with no new maps now clears a primary listing failure, while primary download failures are still reported and retried.
- Pinned the macOS test job to macOS 15 so CI no longer waits on the new `macos-latest` image until the runner queue cancels it.

## Version 1.6.1

- Fixed the interactive progress renderer crashing with `Value cannot be null. (Parameter 'str')` when a log line arrived before both progress lines were set, which aborted Z and Synplicity listing.
- Fixed failed downloads being reported as downloaded and advancing the last-download cutoff, which made later runs skip them. Failed downloads now trigger fallback sources and stay eligible for retry.
- `srm` now accepts the legacy directory-before-command order, for example `srm "<SynthRidersUC>" download --last-month`.

## Version 1.6.0

- Fixed `SRTimestampFixer` ignoring the compact `sr_timestamp_mapping.json` format written by `SRTimestampFileGen`, so the filesystem timestamps of `.synth` files are now updated along with the Synth Riders database. Filename matching is used when the stored hash no longer matches.
- Fixed `SRTimestampFixer` leaving DRAFT and other maps without a mapping entry at their download time; those files now fall back to the newest timestamp inside the `.synth` archive.
- Avoided rewriting `.synth` timestamps that already match the desired value; file and database timestamps are now updated only when they actually differ.
- Fixed `SRDownloadAll` fresh downloads so the `.synth` filesystem timestamp uses the API timestamp when available, otherwise the newest timestamp inside the archive. Timestamp repair now writes the resolved time to both the file and SynthDB.
- Streamed `.synth` downloads to disk, gave parallel downloads unique temporary paths, prefetched installed-map metadata in parallel, and cleaned up temporary files and directories.
- Renamed packaged executables to `<tool>-<rid>` (for example `SRDownloadAll-linux-x64`) so names align with .NET runtime identifiers and archive names.
- Updated SQLite native binaries through `sqlite-net-pcl` 1.11.285, resolving the High-severity `SQLitePCLRaw.lib.e_sqlite3` advisory, and updated MemoryPack, Newtonsoft.Json, the test SDK, and xUnit v3.
- Moved the applications and tests to .NET 10, with the libraries targeting .NET 8 and .NET 10 and the test project using the .NET 10 Microsoft.Testing.Platform runner.
- Hardened downloads: remote filenames are reduced to a safe `.synth` basename, destinations outside `CustomSongs` are rejected, and oversized map metadata entries are skipped.
- Added CodeQL scanning, pinned GitHub Actions by commit, cached NuGet packages, and removed shell interpolation of workflow inputs.
- Replaced the per-project release archives with one `SynthRiderzManager-<rid>_v<version>.zip` per platform, containing `srm` plus the legacy tools.
- Release archives include all four legacy tools: `SRDownloadAll`, `SRTimestampFixer`, `SRTimestampFileGen`, and `SRTimestampFixerFakeTimes`.
- Added `--end-id` to bound `--all-beatmaps` scans; `--start-id` and `--end-id` define an inclusive range.
- Changed the default `--all-beatmaps` scan end to 100 past the latest published ID (was 1,000), so a full scan does less speculative probing; when `--start-id` is at or beyond the latest published ID, the default end is 100 past the start.
- Added automatic retries for network requests: three attempts with increasing delays for timeouts, rate limits, and server errors, and one retry for torrent downloads.
- Added .NET build, lint, test, and release tooling (central version/package files, analyzers, xUnit tests, CI, and a tag-driven release workflow).
- Renamed the product to SynthRiderzManager and added the `srm` command with `download`, `fix`, `gen`, `fake-times`, `--help`, and `--version`. The legacy executables remain available as aliases.
- Resolved the Synth Riders content directory on Windows, macOS, Linux native, Flatpak, and Snap installs, and added the `SYNTHRIDERS_UC` environment override.
- Made shared state crash-safe: serialized local database access with atomic replace and backup recovery, a per-user install lock, transactional SynthDB writes, and a guard that refuses SynthDB writes while Synth Riders is running.
- Added cancellation support and deterministic temporary-directory cleanup across scans, downloads, and SynthDB updates.
- Kept verbose summary-scan progress on one updating console line and added total elapsed time to the final progress line.
- Added dependency review, NuGet audit, CodeQL, and tests for path escapes, corrupt archives, oversized metadata, download limits, partial cleanup, and concurrent database access.

## Version 1.5.0

- Expanded progress reporting across installed-file scans, SynthDB markers and timestamps, archive reconciliation, bulk API operations, and torrent processing. Successful new downloads are listed in normal output with their ID, title, artist, mapper, and full filename; the final count reflects completed downloads. Duplicate completion lines are suppressed. Summary inventory counts are printed at the end.
- Updated full-scan song markers for DRAFT, UNPUBLISHED, Automapper, and Beat Saber Convert maps using matched local files and cached API flags.
- Added API-aware duplicate-hash handling, including safe archival, database replacement with the surviving file's metadata, and warnings when no automatic action is safe.
- Reconciled identical ID/hash entries across Synth Riders installations to the selected installation's file path.
- Improved installed-map identity reconciliation to prevent repeat downloads of already-present beatmaps.
- Documented the platform-specific default directories and current command options.
- Added a reusable versioned release script to build, package, push, and republish all supported release assets.
- Preserved platform-specific executable names (for example, `SRDownloadAll_linux-x64` and `SRDownloadAll_win-x64.exe`) inside release archives.
- Included the release version in each ZIP filename, for example `SRTimestampFixer-osx-x64_v1_5_0.zip`.

## Development

The solution builds with the .NET 10 SDK. Formatting, analyzers, and tests run the same way locally and in CI:

```powershell
dotnet format SRTimestampManager.sln --verify-no-changes
dotnet build SRTimestampManager.sln -c Release -warnaserror
dotnet test SRTimestampManager.sln -c Release
```

Docs-only changes (Markdown, `docs/`, and `LICENSE`) skip CI. Add `[skip ci]` to a commit message to skip it for other changes.

See [CONTRIBUTING.md](CONTRIBUTING.md) for setup and style, [docs/design.md](docs/design.md) for the agreed architecture and product decisions, [docs/testing.md](docs/testing.md) for the test layers and coverage map, and [docs/release.md](docs/release.md) for the release pipeline.

## Publishing a release

The version lives in `Directory.Build.props`; raise it, commit on `main`, and tag:

```sh
git tag v1.9.0
git push origin v1.9.0
```

The tag runs `.github/workflows/release.yml`, which verifies formatting and tests, packages all five archives, and creates or updates the GitHub release with `SHA256SUMS.txt` and release notes. A manual run of the workflow with an existing tag republishes that release without moving the tag.

To build and inspect the archives locally without publishing:

```powershell
pwsh ./scripts/Publish-Release.ps1 -BuildOnly
```

To publish from a local machine instead (clean worktree, `gh` authenticated):

```powershell
pwsh ./scripts/Publish-Release.ps1 -Version 1.9.0
```

Releases are built for Windows x64, Linux x64/arm64, and macOS x64/arm64. Each archive is named `SynthRiderzManager-<rid>_v<version with underscores>.zip`, for example `SynthRiderzManager-osx-x64_v1_6_2.zip`, and contains the primary `srm` executable plus all four legacy platform-named executables: `SRDownloadAll-linux-x64`, `SRTimestampFixer-linux-x64`, `SRTimestampFileGen-linux-x64`, and `SRTimestampFixerFakeTimes-linux-x64` (`.exe` on Windows). Linux and macOS archives preserve the executable bit, and every release carries `SHA256SUMS.txt` for verification.
