# SynthRiderzManager

Standalone utilities for downloading Synth Riders custom beatmaps and repairing song timestamps. Every run starts with `SynthRiderzManager <version>`. The command-line tools show concise, color-coded status output; progress rows are append-only, `--verbose` adds detailed processing rows, and `--debug` streams every progress update as a new line. Normal lines stay unprefixed in every mode; warnings always carry `[WARN]`, and errors always carry `[ERROR]` on the error stream; `--verbose` adds detailed rows tagged `[INFO]`, and `--debug` includes those rows and appends every progress update as a new line. Help is available with `--help`, `-h`, or `srm help [command]`.

## Repository layout

The solution is `SynthRiderzManager.sln`. Product code lives under `src/`, with one project
per responsibility:

| Project | Purpose | Executable |
| --- | --- | --- |
| `SynthRiderzManager.Cli` | Primary command-line interface | `srm` |
| `SynthRiderzManager.Core` | Filesystem, state, logging, timestamps, SynthDB | library |
| `SynthRiderzManager.Content` | Synthriderz API, CDN, downloads, metadata | library |
| `SynthRiderzManager.Downloads` | Standalone map/content download entry point | `srm-download` |
| `SynthRiderzManager.Timestamps` | Standalone timestamp repair entry point | `srm-fix` |

Tests live in `tests/SynthRiderzManager.Tests`. The supported entry point is `srm`:

```text
srm download [directory] [options]     # download beatmaps, stages, avatars, or playlists
srm content [directory] --type ...     # download several content types (alias for download --type)
srm cdn install [directory] [--source <mirror>] [options]
                                       # install missing CDN versions into a live library
srm cdn mirror <directory> [options]   # mirror the CDN archive tree
srm cdn backfill [library] [--source <mirror>] [options]
                                       # add library assets missing from a mirror
srm content recheck <type>:<id>        # clear a removed tombstone and check one item again
srm fix [directory] [--type <types>] [--fix-song-names] [--archive-drafts] [--verbose] # apply resolved timestamps
srm policy [command]                   # inspect or edit download policy
srm report <type>:<id>                 # show cached history and local files
srm report mapper [selector] [--refresh] [directory]  # show cached mapper history
srm report summary [directory]         # list removed, republished, and never-on-site maps
srm override <type>:<id> [options]     # replace cached API metadata
srm override --detect [directory]      # review SynthDB metadata edits against the API cache
srm help [command]                     # show general or command-specific help
srm --version
```

## Synth Riders custom content directory

Commands that accept `[directory]` use the platform default when it is omitted. The
directory may appear before the command, after it, or anywhere among its options:

```text
srm "C:\...\SynthRidersUC" download --since week
srm download "C:\...\SynthRidersUC" --since week
srm download --since week "C:\...\SynthRidersUC"
```

The CLI accepts a `SynthRidersUC` folder, a parent that contains one, or a `CustomSongs`
folder, and resolves the modern or classic layout automatically.

| Platform | Default locations, checked in order |
| --- | --- |
| Windows | `C:\Program Files (x86)\Steam\steamapps\common\SynthRiders\SynthRidersUC`, then `C:\Program Files\Steam\steamapps\common\SynthRiders\SynthRidersUC` |
| macOS | `~/Library/Application Support/Steam/steamapps/common/SynthRiders/SynthRidersUC` |
| Linux | `~/.steam/steam`, `~/.steam/root`, `~/.local/share/Steam`, the Steam Flatpak data directory, then the Steam Snap data directory, each under `steamapps/common/SynthRiders/SynthRidersUC` |

Set `SYNTHRIDERS_UC` to override the default for every tool, or pass a different directory
as the optional positional argument when Synth Riders is installed elsewhere.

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
SynthDB updates run in a transaction and also keep a backup.

Each run writes a timestamped log to the platform local application-data folder:
`%LOCALAPPDATA%\SynthRiderzManager\Logs\` on Windows, `~/.local/share/SynthRiderzManager/Logs/`
on Linux, and the platform equivalent on macOS. Log files are named
`srm-YYYY-MM-DD_HHmmss.log`. Retention keeps at most the newest 10 logs and removes logs
older than 30 days, so the smaller of those two limits wins.

## Command-line diagnostics

Invalid options print the usual `Invalid arguments.` line, one indented line per problem,
and then the command help. Each problem names the flag and the expected value, for example:

```text
Invalid arguments.
  Options '--all' and '--since' cannot be used together; choose a time window or an ID scan.
  Option '--type' requires a value; expected beatmap, stage, avatar, or playlist.
  Unknown option '--bogus'.
```

The parser reports every problem it can continue past in one run. Unknown, missing-value,
invalid-value, repeated, unexpected, and incompatible flags all use this format. Exit codes
are unchanged: `0` success, `1` runtime failure, and `2` invalid arguments.

## Console output

Bulk one-line-per-item lists alternate between the base color and its dark shade, so long
reports, CDN missing-file lists, metadata reviews, and archive cleanup rows are easier to
scan. Progress is append-only: status and detail rows appear when a phase finishes, and
permanent events are written immediately. This avoids cursor overwrites in PowerShell,
PTYs, and terminals that do not report cursor position reliably. `--debug` streams every
progress update instead.

## Download (`srm download`)

Downloads beatmaps from SynthRiderz and fallback sources, reconciles installed versions,
and updates the Synth Riders database.

```text
srm download [directory] [options]
```

By default, `srm download` downloads published maps since the last successful run. On the
first run, it starts at the Unix epoch. Use `--since` to choose a fixed time window.

### Map selection

| Option | Behavior |
| --- | --- |
| `--since <week\|month\|3months\|year\|all>` | Download published maps from a fixed window. The default is the incremental window since the last successful run. |
| `--scan-all` | Probe map IDs instead of using the published-at listing. Scans `1` through 100 past the latest published ID. |
| `--all` | Scan all map IDs, include unpublished maps, and bypass policy. Equivalent to `--scan-all --include-unpublished`. |
| `--ids <start>[-<end>]` | Probe an explicit ID range. Implies `--scan-all`. Omit the end to scan 100 past the latest ID. A single ID scans only that ID. |
| `--include-drafts` | Include `DRAFT-` and `is_draft` maps in a scan. |
| `--include-unpublished` | Include visible unpublished maps in a scan. |
| `--all-versions` | Also install older CDN versions for the scanned IDs. |
| `--retry-missing` | Retry IDs previously cached as missing. |
| `--recheck-removed` | Check IDs that were previously confirmed removed. |
| `--duplicate-drafts <archive\|delete>` | With a scan, archive duplicate drafts that match a published map (default) or delete them. |
| `--skip-converts` | Exclude Beat Saber conversions for this run. |
| `--skip-automapper` | Exclude Automapper maps for this run. |
| `--include-converts` | Include Beat Saber conversions even when skipping is the policy default. |
| `--include-automapper` | Include Automapper maps even when skipping is the policy default. |

`--since` and scan modes (`--scan-all`, `--all`, `--ids`) are mutually exclusive. The
scan-only options require a scan mode. To make skipping permanent, run
`srm policy set --skip-converts true --skip-automapper true`. Use
`--include-converts` or `--include-automapper` for a single run that overrides those
defaults. `srm policy show` lists every persistent policy setting, including the map
filter defaults.

### Content downloads

```text
srm download --type <beatmap|stage|avatar|playlist>[,...] [directory] [options]
```

Content downloads use the bare-array Synthriderz collections (`/api/models/stages`,
`/api/models/avatars`, and `/api/playlists`). Only published items are downloaded unless
`--all` is given. Files go to `CustomStages`, `CustomAvatars` (or the classic `Avatars`
folder), and `CustomPlaylists`. Those folders, endpoints, extensions, and route
capabilities come from `ContentTypeCatalog`, the single profile for every content type.
Each file is written to a partial temporary name and moved
into place only after the download completes. A response filename is reduced to a safe
basename, and unsupported extensions are rejected. New avatar and playlist downloads use
Z-style names such as `<id>-<Name>-<Owner>.vrm` and `<id>-<Name>-<Owner>.playlist`; the
original filename and first-download SHA-256 are recorded in the API cache. Stage
downloads use `Title (vN) by Creator (#ID) (Legacy v1|Remastered v2).extension`; the
version appears only when the stage has a release above v1. Stage timestamps are written
to `StagesCache.date_created` when the row exists; avatars and playlists stay tracked in
the local content-file record. Use `--refresh-timestamps` to refresh installed content
without downloading it again.

Modern PC installs with a `SynthRidersUC` root accept `.stage` and `.stagedroid` stage
files. Legacy installs accept `.spinstage`, `.stagequest`, and `.spinstagequest`; the
installer skips API stages marked legacy, or whose filename is a legacy variant, when the
target root uses the modern layout and reports the skipped count. `--stage-platform` and
`--stage-template` override the inferred platform and template; `--all` selects every
platform and template unless one of those flags is present.

### Download policy

```text
srm policy show [directory]
srm policy block uploader <id> [--username <name>] [--types maps,stages,avatars,playlists] [--reason <text>] [directory]
srm policy unblock uploader <id> [--types <list>] [directory]
srm policy block content <map|stage|avatar|playlist>:<id> [--reason <text>] [directory]
srm policy unblock content <map|stage|avatar|playlist>:<id> [directory]
srm policy set [--min-upvotes <n>] [--min-vote-diff <n>] [--min-downloads <n>]
                [--min-rating <0-1>] [--max-downvote-ratio <percent>]
                [--require-star-mapper <true|false>] [--require-hot-mapper <true|false>]
                [--skip-converts <true|false>] [--skip-automapper <true|false>]
                [--stage-platform <pc|quest|all|none>]
                [--stage-template <current|legacy|all|none>]
                [directory]
```

Global policy is stored in `<persistent>/policy.json`. A library can have its own
policy in `<SynthRidersUC>/SynthRiderzManager/policy.json`. Pass the SynthRidersUC
path to a policy command to read or write that library's policy:

```text
srm "C:\Program Files (x86)\Steam\steamapps\common\SynthRiders\SynthRidersUC" policy set --skip-converts false
srm "C:\Program Files (x86)\Steam\steamapps\common\SynthRiders\SynthRidersUC" policy show
```

Library values override global values. The library file stores only the settings that
differ, so unset values continue to come from global policy. `--stage-platform` and
`--stage-template` set stage download defaults for the library; a command flag overrides
them, and `--all` overrides them unless the command passes a stage flag. Downloads and content
downloads use the effective policy for the selected library.

Uploader blocks are scoped by content type, so blocking a mapper for maps does not block
their stages or avatars. Content blocks identify one item by type and site ID. Thresholds
are optional; `none` disables one. Rating uses the site's `0` to `1` value. The mapper
requirement flags take an explicit `true` or `false`. `--skip-converts` and
`--skip-automapper` set the default map filters for later downloads; the download flags
`--include-converts` and `--include-automapper` override those defaults for one run.
`srm policy show` prints the effective settings. With a library path, it prints the
effective policy, the global policy, and the library overrides separately.

Normal downloads skip blocked content and report every reason:

```text
Skipped by policy: map 342: downvote ratio 22% (11/50)
Skipped by policy: map 999: uploader blocked (user 4958)
```

`--scan-all`, `--ids`, and content `--all` are brute-force modes. They download blocked
content but report what would have failed. For one normal run, `--allow-uploader <id>` or
`--allow-content <type>:<id>` overrides a specific block, while
`--override-policy --reason "text"` bypasses policy. Overrides do not disable integrity,
path, platform, or partial-file safety checks.

### Reports

```text
srm report <type>:<id>
srm report mapper [username|user-id] [--refresh] [directory]
srm report summary [--refresh] [--verbose] [--only <categories>] [--exclude <categories>] [directory]
```

Vote history is a local cache of publicly visible vote values. Each time map or content
metadata is fetched, the current values are recorded in `api-cache.sqlite`, bucketed by UTC
day and kept separate per site version. Reports list the local files attached to the
content ID, including stage, avatar, and playlist records, and show a confirmed-removal
tombstone when one exists.

`srm report summary` scans the current `CustomSongs` folder and prints separate lists for
maps republished under a new ID, maps no longer available on the site, unpublished
beatmaps, unconfirmed previously published beatmaps, maps whose availability has not been
checked, removed draft beatmaps, unpublished draft beatmaps, drafts with a published
version (archive candidates), private drafts with no Synthriderz properties, and local maps that
were never available on the site. Without `--refresh`, the report uses cached availability
and tombstones and makes no network requests. With `--refresh`, it rechecks every current
map ID, including files that are not in the local database, and updates the cache before
reporting. `--verbose` enables detailed request and scan logs. The report prints the
scanned directory once, then each category heading includes the `CustomSongs` folder once
and lists paths relative to it. Entries are sorted numerically by Z ID.

Use `--only` to select categories and `--exclude` to suppress them. Both accept
comma-separated names and may be repeated. Category names are `republished`, `removed`,
`unpublished`, `removed-drafts`, `unconfirmed`, `unchecked`, `unpublished-drafts`,
`drafts-with-published`, `private-drafts`, and `never-on-site`; `all` selects every
category. `srm report summary --help` lists every category, its aliases, and its meaning.

```text
srm report summary --only removed,unchecked
srm report summary --exclude private-drafts,never-on-site
```

Mapper history is fetched from the paged `/api/beatmappers` endpoint. `--refresh` updates
the shared cache; without a selector the command lists cached mappers and their star/hot
flags. `srm report mapper <selector>` prints the current snapshot and its daily buckets.
If the cache is empty or the selector is not cached, the command refreshes automatically
and retries. If the
cache is more than seven days old, it prints a warning recommending `--refresh`.

The selector is either a Synthriderz username or numeric User ID. The User ID is the site
account; the Mapper ID is the separate beatmapper profile id. The report links to both
profiles and includes average downloads per beatmap. The site's hotness score is shown
with `Star/Hot` to two decimal places. Counts use the current locale, so an en-US console
shows `1,253,443` downloads.

```text
ExtremeCalibre (User ID: 4958, Mapper ID: 225)
  Account
    User:         https://synthriderz.com/profile/ExtremeCalibre
    Mapper:       https://synthriderz.com/profile/ExtremeCalibre/beatmaps
  Activity
    Star/Hot:       Yes / Yes (Score 615.15)
    Beatmaps:       119
    Rating/Votes:   0.98 / 2,215 up / 58 down (diff 2,157)
    Downloads:      1,253,447 (avg 10,533 per beatmap)
  History (2026-12-22 through 2026-12-22)
    2026-12-22  Beatmaps 119  Rating 0.98  Star Yes  Hot Yes
```

### Metadata overrides

Use `srm override` when the site metadata is wrong for one item. The original API value
stays in the cache, so `--clear` restores it. Overrides are applied wherever cached API
metadata is read, including downloads, reports, and song-name repair. Map overrides cover
`--title`, `--artist`, and `--mapper`; stage overrides cover `--name` and `--author`.

```text
srm override <type>:<id> --title "Correct Title"
srm override <type>:<id> --artist "Correct Artist" --mapper "Correct Mapper"
srm override stage:<id> --name "Correct Stage" --author "Correct Author"
srm override <type>:<id> --clear
```

SynthDB can also contain manual edits made in another tool. `srm override --detect`
compares `TracksCache.song_name`, `author`, and `beatmapper`, plus
`StagesCache.normStageName`, `normStageAuthor`, `spinStageName`, and `spinStageAuthor`,
with the cached API metadata. It asks per file whether to keep the SynthDB values as
overrides. `--yes` accepts every detected file without prompting.

```text
srm override --detect
srm override --detect "C:\...\SynthRidersUC" --yes
```

### Maintenance

| Option | Behavior |
| --- | --- |
| `--reconcile` | Reconcile current versions, remove byte-identical duplicate map files from `CustomSongs`, `OLD_DRAFTS`, and `OLD_VERSIONS`, list versions in `CustomSongs`, `OLD_DRAFTS`, `OLD_VERSIONS`, and `UNPUBLISHED`, then report mutually exclusive current-map counts. Uses cached API availability. |
| `--move-old-versions` | Move superseded installed versions to `OLD_VERSIONS`, or to `OLD_DRAFTS` for draft files. Without this flag, only downloading a newer version archives the file it replaces. |
| `--refresh` | With `--reconcile`, recheck cached unavailable, unpublished/UNCONFIRMED, DRAFT, and `UNPUBLISHED`-folder IDs against SynthRiderz.com. |
| `--dry-run` | Preview API results and file cleanup without downloading, moving, deleting, or updating local database/cache data. Can be used with `--reconcile`. |
| `--refresh-timestamps` | Check all installed maps, or installed content with `--type`, instead of only new files. |
| `--verbose` | Show detailed processing, request, database, and summary diagnostics. |
| `--synth-password <value>`, `--synth-password-file <path>` | Read encrypted `.synth` metadata with a runtime-only password. Use one option. |

In `--reconcile`, the latest published version stays in `CustomSongs`. The latest draft
also stays there when it is newer than the latest published version. Older drafts move to
`OLD_DRAFTS`; older published versions move to `OLD_VERSIONS`. When the published version
is newer than every draft, all drafts move to `OLD_DRAFTS`. File modification time breaks
ties. If there is no active copy, an `UNPUBLISHED` copy is marked current. Summary output
includes installed versions and mutually exclusive current-map counts: `Not on Z`,
`DRAFT`, `UNPUBLISHED`, `UNCONFIRMED`, `REMOVED`, and `PUBLISHED`. `UNCONFIRMED` means a
previously published map is cached as unpublished but has no confirmed-available entry; run
`--reconcile --refresh` to resolve it.

A normal download run leaves old active versions in place so an older version can be copied
back manually. `--move-old-versions` archives them explicitly. Downloading a newer version
always archives the version it replaces.

Timestamps use the Synthriderz API first, but only when the installed filename exactly matches the
current API filename. The current version uses the API's published, updated, created, or
uploaded time. Older versions and drafts have no separate current API record, so they use
the newest `track.data.json` entry timestamp inside their own `.synth` archive. If that is
absent, srm falls back to the CDN listing's `LastModified` time, then to the newest valid
non-metadata archive entry. For a map removed from the site, a `synthriderz.meta.json`
timestamp more than one day away from the newest other JSON/BIN timestamp is rejected in
favor of the newer archive timestamp. Existing timestamps are changed only when their value
differs.

`srm fix` resolves each local map timestamp from cached site metadata and the newest
timestamp inside its own `.synth` archive. The scan includes nested archive folders such as
`OLD_DRAFTS`, `OLD_VERSIONS`, `UNPUBLISHED`, and `REMOVED`. Progress reports `Checked` as
files processed, not files changed. `Updated` counts only files whose modification time
actually changed, so `Updated 0` means every checked timestamp already matched.

On non-dry-run `--scan-all`/`--ids` and `--reconcile` runs, song-name markers are checked
for every installed map tracked by SynthDB. Regular incremental downloads check only maps
present in that run's API results. Published Z maps get a ` Z-<id>` suffix. Unpublished,
removed, or identified draft maps get one compact suffix after the title: ` U-<id>` for
unpublished, ` R-<id>` for removed, ` Dr<id>` for drafts, and ` !Z!` for private or unknown
non-Z maps. A draft marker wins over removed or unpublished status. Z-distributed maps
whose status is unknown also get ` Z-<id>`. Unidentified drafts get ` DRAFT` instead of an
ID. Add `vN` when the filename has a version suffix, when a draft filename carries a
version, or when more than one active version exists for the map ID. Add `-A`, `-BS`, or
`-ABS` after the version for Automapper and Beat Saber Convert. Examples: ` Z-12308`,
` Z-12308v2-ABS`, ` U-12308`, ` U-12308v2-ABS`, ` R-12308v1-A`, ` Dr12308v3`, ` DRAFT`,
and ` !Z!`. Private maps never include an ID, version, or flags. A `U-`, `R-`, or `Dr`
marker is omitted when the map has no usable ID; an unidentified draft gets ` DRAFT`.
The complete song name is limited to 21 characters. When the title plus marker is longer,
the end of the title is truncated so the marker is preserved.
`--reconcile` uses cached data without requests by default, while
`--reconcile --refresh` rechecks every active map ID, cached missing ID, and DRAFT ID. A
confirmed missing ID that has no active file is reported separately as `Confirmed missing
with no active copy`. Confirmed API availability and absence are cached in `api-cache.sqlite`.
Existing old parenthesized markers, bare numeric markers that match the file's map ID,
and current compact markers are removed before exactly one new suffix is added, so migration
and repeated runs are idempotent. The base title comes from
API metadata (including an `srm override`), then `Name` in the local `beatmap.meta.json`, then
the existing SynthDB title. API metadata is checked first because a rescan can leave a
placeholder or `.ogg`-derived title in SynthDB. Beat Saber Convert and Automapper markers use
current, cached API, or existing marker state; once a source confirms either flag, a sparse
fallback response cannot clear it. The marker cache is replaced to reflect the current marker
set. Maps without a `TracksCache` row are not inserted. In full-scan modes, `TracksCache`
rows whose `file_name` no longer exists under `CustomSongs`, `OLD_DRAFTS`, `OLD_VERSIONS`, or
`UNPUBLISHED` are deleted. `--reconcile --dry-run` skips all SynthDB updates.

Examples:

```powershell
srm download 'E:\SteamLibrary\steamapps\common\SynthRiders\SynthRidersUC'
srm download --since 3months
srm download --ids 5000-6000
srm download --ids 5000-6000 --include-drafts --include-unpublished --all-versions
srm download --reconcile --dry-run --verbose
srm download --type stage --dry-run
srm download --type stage,avatar --all
srm download --type beatmap,playlist
srm policy block uploader 4958 --types maps --reason "broken maps"
srm download --allow-uploader 4958
srm download --override-policy --reason "manual review"
```

## CDN archive (`srm cdn`)

The CDN command has three subcommands and supports four content types.

```text
srm cdn install [directory] [--type <types>] [--source <mirror>] [options]
srm cdn mirror <directory> [--type <types>] [--raw] [options]
srm cdn backfill [library] [--source <mirror>] [--type <types>] [options]
srm cdn backfill <library> <mirror> [--type <types>] [options]   # compatibility form
```

`--type` accepts `maps`, `stages`, `avatars`, `playlists`, or `all`. Values may be
comma-separated or repeated, and singular names (`map`, `stage`, `avatar`, `playlist`) are
accepted. It defaults to `maps`, or `all` for `backfill`. Maps and stages are read from the
public CDN object listing.
Avatars and playlists are not stored in that bucket; the Synthriderz API supplies their
item list and download routes. The command still uses the same selection, resume, and
timestamp rules for them.

| Type | Source | Mirror layout | Install destination |
| --- | --- | --- | --- |
| `maps` | CDN `beatmaps/` | `<dir>/beatmaps/<id>/<filename>` | `CustomSongs` and archive folders |
| `stages` | CDN `models/stages/` | `<dir>/models/stages/<id>/<filename>` | `CustomStages` |
| `avatars` | Synthriderz API | `<dir>/models/avatars/<id>/<filename>` | `CustomAvatars` |
| `playlists` | Synthriderz API | `<dir>/playlists/<id>/<filename>` | `CustomPlaylists` |

The CDN bucket currently exposes `beatmaps/`, `models/stages/`, and `events/`. It has no
`models/avatars/` or `playlists/` objects. Stage objects use `.stage`, `.stagequest`,
`.spinstage`, and `.spinstagequest`. The live stage download route redirects to
`r2.synthriderz.com`, but the older CDN copies remain listable and mirrorable.

`srm cdn install` places content in the live library and updates `library.sqlite` and
timestamps. A local map with the right Z ID and size but an unknown filename is renamed to
the CDN filename instead of being downloaded as a duplicate. If a CDN archive is missing
`synthriderz.meta.json`, install creates it: the API hash is used for the current version,
and the file SHA-256 is used as a local identity for archived versions. `srm cdn mirror`
builds an archive tree and never writes to `CustomSongs`, `CustomStages`, `CustomAvatars`,
`CustomPlaylists`, SynthDB, or `library.sqlite`. After a map mirror run, byte-identical
duplicate `.synth` files in the same `<id>` directory are removed; the name without a
32-hex content-hash suffix is kept.

### How mirror works

1. **List the source.** For maps and stages, the command reads the S3-compatible listing at
   `https://cdn.synthriderz.com/synthriderz/` with `list-type=2`, the type prefix, and
   `max-keys=1000`. It follows `NextContinuationToken` until the listing is complete. For
   avatars and playlists, it reads the bare-array API collection instead.
2. **Parse only safe objects.** A CDN key must be exactly
   `<prefix>/<content-id>/<filename>`, the ID must be a positive integer, and the filename
   must use an allowed extension. Path separators, control characters, invalid filename
   characters, and names ending in a space or dot are skipped.
3. **Apply the ID range.** `--ids` filters on the numeric content ID before classification:
   `--ids 6463` is one ID, `--ids 5000-6000` is inclusive, `--ids 5000-` runs to the highest
   listed ID, and `--ids -500` starts at 1.
4. **Classify each item.** By default, CDN items are checked against the Synthriderz API in
   batches of 10. An item is `Published`, `Removed` (HTTP 404/410), `Draft`
   (`is_draft: true`), `Unpublished` (`published: false`), or `Unknown` (transport error).
   Published and removed items are included by default. Drafts need `--include-drafts`;
   unpublished items need `--include-unpublished`. Unknown items are skipped and make the
   run incomplete. `--raw` on `mirror` skips this classification and includes every parsed
   map or stage file from the CDN listing.
5. **Select versions.** For maps, one file is kept per map ID: the highest version parsed
   from the filename by `MapVersionHelper.GetVersionNumber`, with the listing's
   `LastModified` time and then the filename as tie-breakers. For stages, every platform
   variant of the highest version is kept. For avatars and playlists, the API exposes only
   the current item. `--all-versions` keeps every listed CDN version for maps and stages;
   the API types have no version history to add.
6. **Download.** Files go to the layout in the table above. CDN downloads run in parallel,
   up to `--max-concurrent`, with a per-request timeout. API downloads run sequentially.
7. **Verify and report.** A CDN download must match the listing `Size`. With
   `--verify-etag`, a single-part MD5 ETag is also checked. API downloads have no listing
   size or ETag, so they are not size-verified.

### Selection rules

| API state | Included by default | Required flag |
| --- | --- | --- |
| Published | Yes | — |
| Removed | Yes | — |
| Draft | No | `--include-drafts` |
| Unpublished | No | `--include-unpublished` |
| Unknown | No | — (reported as a failure) |

Removed items stay eligible because the CDN can retain archives after the site listing is
gone. An item whose status cannot be read is not guessed: it is skipped, an error is
logged, and the command exits with status 1 even if every other file downloaded
successfully.

`--raw` is mirror-only. It bypasses the API table above for maps and stages, so drafts,
unpublished maps, removed maps, and items the API cannot classify are all mirrored when
they appear in the CDN listing. Use `--raw --all` to keep every stored version. Avatars and
playlists still use the API because they are not in the CDN bucket. `--raw` does not cover
the bucket's `events/` prefix; use an S3 client for a complete bucket copy.

### Backfill a mirror from a library

`srm cdn backfill` is the reverse of `srm cdn install` for archive files. It scans a live
SynthRidersUC library, finds assets that are absent from an existing `srm cdn mirror`
folder, and copies them into the mirror's bucket layout. It never deletes a mirror file. An
existing file whose content matches is counted as present and left untouched, even with
`--overwrite`. A target with different content is skipped unless `--overwrite` is set, and
the skip reason is printed. Identical content under a different filename is recognized by
SHA-256 and reported, so it is not copied again.

```powershell
srm cdn backfill "C:\...\SynthRidersUC" --source D:\SynthRiderzCDN --dry-run
srm cdn backfill "C:\...\SynthRidersUC" --source D:\SynthRiderzCDN
srm cdn backfill "C:\...\SynthRidersUC" --source D:\SynthRiderzCDN --type maps
srm cdn backfill "C:\...\SynthRidersUC" D:\SynthRiderzCDN --type maps  # compatibility
```

`[library]` defaults to the detected SynthRidersUC root. `--source` names the mirror for
`backfill` as it does for `install`; the second positional form is kept for compatibility.

The command reads maps from `CustomSongs` and its archive folders (`OLD_DRAFTS`,
`OLD_VERSIONS`, `UNPUBLISHED`, `REMOVED`, and `PRIVATE`), stages from `CustomStages`,
avatars from `CustomAvatars`, and playlists from `CustomPlaylists`. A map's Z ID comes from
`synthriderz.meta.json`, then from `library.sqlite`, then from a leading `<id>-` filename.
Stages, avatars, and playlists use `library.sqlite` first and the leading `<id>-` filename
second. Files without a Z ID are skipped and reported.

The target name is the mirror name, not necessarily the local name. For maps and stages,
the command uses `library.sqlite` CDN metadata when the local file is renamed; for avatars
and playlists it uses the API filename stored in `library.sqlite`. Without that metadata it
keeps the local filename. The target paths are:

```text
<mirror>/beatmaps/<id>/<filename>
<mirror>/models/stages/<id>/<filename>
<mirror>/models/avatars/<id>/<filename>
<mirror>/playlists/<id>/<filename>
```

`--dry-run` reports the missing assets without creating the mirror. `--overwrite`
replaces a target only when its content differs. Every run lists the copied or planned
assets, grouped by content type; each section prints the source and destination roots once,
then only the relative file rows. Explicitly skipped assets are listed in a separate
section with their reason, including a target that differs without `--overwrite` and a file
whose content already exists under another name. Assets already present under the expected
name are counted but not listed. `--verbose` adds scan details. The command is local-only;
it does not query the Synthriderz API.

To install from that mirror without contacting the network, pass its root to
`srm cdn install --source`:

```powershell
srm cdn install "C:\...\SynthRidersUC" --type all --source D:\SynthRiderzCDN --dry-run
srm cdn install "C:\...\SynthRidersUC" --type all --source D:\SynthRiderzCDN
```

The local source must use the same `<root>/<prefix>/<id>/<filename>` layout produced by
`srm cdn mirror` and `srm cdn backfill`. Install reads maps from `beatmaps`, stages from
`models/stages`, avatars from `models/avatars`, and playlists from `playlists`. It treats
the local files as published content and selects the highest version per ID, with stages
keeping every platform variant. `--all-versions`, `--ids`, `--dry-run`, and `--overwrite`
work the same way as a network install. `--source` is valid with `install` and `backfill`.

### Downloads, resume, and integrity

The command does not need a filename in advance. It discovers files from the listing or the
API and creates the destination directories as needed.

- If the final file already exists and `--overwrite` is not set, it is skipped when its size
  matches the CDN listing. With `--verify-etag`, the existing file's MD5 must also match.
  Installed stages, avatars, and playlists cache that MD5 in `content_files`; the cache is
  reused only while the file length and modification time still match.
  This is the resume path for an interrupted CDN run.
- API mirror mode skips an existing file by name; it cannot compare sizes without another
  request.
- If an existing CDN file has the wrong size or ETag, it is replaced.
- `--overwrite` downloads the file again even when the existing size matches.
- A download goes to a temporary `.srm-cdn-<guid>.partial` file. The final file is replaced
  only after the download succeeds and, for CDN files, the size and optional ETag checks
  pass. A failed or cancelled download deletes its partial file and leaves the previous
  final file untouched.
- The destination path must stay inside the target directory; unsafe paths are rejected.
- The mirror does not delete files that are no longer in the source, does not prune old
  versions, and does not compare archive contents beyond size and the optional ETag.

### Options

| Option | Behavior |
| --- | --- |
| `--type <types>` | Select `maps`, `stages`, `avatars`, `playlists`, or `all`. Accepts comma-separated or repeated values. Default: `maps`, or `all` for `backfill`. |
| `--all` | Shorthand for `--all-versions --include-drafts --include-unpublished`. Applies to `install` and `mirror` for every type and does not change `--type` or `--ids`. |
| `--all-versions` | Keep every stored CDN version for each ID. Maps and stages only. |
| `--include-drafts` | Include draft items. |
| `--include-unpublished` | Include unpublished items. |
| `--ids <start>[-<end>]` | Restrict the content ID range. |
| `--raw` | Mirror every listed map or stage file without SynthRiderz API classification. Mirror only. Use with `--all` for every stored version. |
| `--source <mirror>` | Read from a local `srm cdn mirror` directory for `install`, or write to it for `backfill`, instead of using the network. |
| `--dry-run` | List items, files, routing, concrete download/replace/move/copy rows, and total size without writing files or the database. With `--verbose`, also list removed IDs and missing files. |
| `--overwrite` | Replace a target whose content differs. A byte-identical target is still left untouched. |
| `--verify-etag` | Verify single-part MD5 ETags after download. CDN types only. |
| `--max-concurrent <1-16>` | Parallel CDN downloads. Default: `4`. |
| `--timeout <10-3600>` | Per-request timeout in seconds. Default: `120`. |
| `--verbose` | Show listing progress, ignored-file counts, removed IDs, missing files, and skipped files. |

`backfill` uses only `--type`, `--source`, `--dry-run`, `--overwrite`, and `--verbose`;
`--all`, `--all-versions`, `--include-drafts`, `--include-unpublished`, `--ids`, `--raw`,
`--verify-etag`, `--max-concurrent`, and `--timeout` belong to `install` and `mirror`.
`--raw` is not valid with `install`.

Single-dash aliases such as `-type` and `-ids` are accepted. On Windows, avoid ending a
quoted path with a backslash: PowerShell treats `\"` as an escaped quote, so
`"D:\Mirror\"` becomes one argument with the following options. `srm` repairs that merged
argument, but writing `"D:\Mirror"` or doubling the final backslash is clearer.

### Install destinations

For maps, the install destination depends on the API state:

| API state | Current version | Older versions with `--all-versions` |
| --- | --- | --- |
| Published | `CustomSongs` | `OLD_VERSIONS` |
| Draft | `CustomSongs` | `OLD_DRAFTS` |
| Unpublished | `CustomSongs` plus an `UNPUBLISHED` copy | `OLD_VERSIONS` |
| Removed | `REMOVED` copy; the active file stays in `CustomSongs` | `REMOVED` copies (or `OLD_DRAFTS` for a known draft) |

Existing map files are found in `CustomSongs`, `OLD_DRAFTS`, `OLD_VERSIONS`, `UNPUBLISHED`,
`REMOVED`, and `PRIVATE`. A file in the wrong folder is moved or copied instead of
downloaded. Only a file missing from every folder is fetched from the CDN. The install
updates `library.sqlite` and applies timestamps.

Stages install into `CustomStages`, avatars into `CustomAvatars`, and playlists into
`CustomPlaylists`. Stage installs keep every platform variant of the selected version.
The content install records files in `library.sqlite` and applies API timestamps; stage
timestamps also target `StagesCache.date_created` when SynthDB is present. Renamed stage,
avatar, and playlist files are matched by hash, so the install keeps the user's filename
instead of writing a duplicate. Unknown files stay untouched.

### Mirror versus install

| Behavior | `srm cdn mirror` | `srm cdn install` |
| --- | --- | --- |
| Destination | Bucket-shaped archive tree | Live content folders |
| Writes `library.sqlite` | No | Yes |
| Writes SynthDB timestamps | No | Yes |
| Moves or reuses library files | No | Maps only |
| Applies download policy blocks | No | No |
| Includes removed items | Yes | Yes |
| Default version selection | Highest version per ID; stage variants kept | Highest version per ID; stage variants kept |
| Best use | Backup, offline archive, CDN replica | Populate or repair a live library |

Install always performs API classification. Mirror does too unless `--raw` is set, so both
modes normally need network access even with `--dry-run`. `--dry-run` still lists the
source and checks status, but it writes no files and downloads no archives. On a large
bucket, the API classification and listing are usually the slow parts; `--ids` limits both,
and `--raw` removes the classification pass.

Install mode always uses the API timestamp first. If a map has been removed from the site,
the timestamp inside `synthriderz.meta.json` is compared with the newest date in the other
JSON and BIN entries. When the metadata timestamp is off by more than one day, the newer
archive timestamp wins.

`--all` is idempotent: repeating it or combining it with any of the three flags it expands
to leaves the same selection. `srm download --all` is different; it means
`--scan-all --include-unpublished`.

The bucket can contain tens of thousands of large archives. Use `--dry-run` first and check
free space.

```powershell
srm cdn install --dry-run
srm cdn install "C:\...\SynthRidersUC"
srm cdn install --type stages --dry-run
srm cdn install --type avatars --ids 113
srm cdn install --type playlists --ids 3209
srm cdn mirror D:\SynthRiderzCDN --dry-run
srm cdn mirror D:\SynthRiderzCDN --all
srm cdn mirror D:\SynthRiderzCDN --all-versions
srm cdn mirror D:\SynthRiderzCDN --type maps --raw --all
srm cdn mirror D:\SynthRiderzCDN --type stages --raw --all
srm cdn mirror D:\SynthRiderzCDN --ids 6463
srm cdn mirror D:\SynthRiderzCDN --type stages --ids 174
srm cdn mirror D:\SynthRiderzContent --type avatars --ids 113
srm cdn mirror D:\SynthRiderzContent --type playlists --ids 3209
srm cdn backfill "C:\...\SynthRidersUC" D:\SynthRiderzCDN --dry-run
srm cdn backfill "C:\...\SynthRidersUC" D:\SynthRiderzCDN --type maps
srm cdn backfill "C:\...\SynthRidersUC" D:\SynthRiderzCDN --type stages
```

## Fix (`srm fix`)

Applies resolved timestamps to `.synth` files in the Synth Riders content directory and
updates the Synth Riders database. Filesystem timestamps and cached SynthDB timestamp rows
are updated for beatmaps and for the selected content types.

```text
srm fix [directory] [--type <types>] [--fix-song-names] [--archive-drafts] [--synth-password <value>|--synth-password-file <path>]
```

`--type` limits the fix to one or more content types: `beatmap`, `stage`, `avatar`, or
`playlist`. Comma-separated values are accepted, and the option can be repeated. With no
`--type`, every supported type is processed. Map-only options such as
`--fix-song-names` and `--archive-drafts` require `beatmap` to be included.

`--fix-song-names` repairs SynthDB `song_name` values after a full rescan in Synth
Riders resets them to `.synth` filenames. It updates the existing rows instead of
rebuilding the table. Known API titles (including a local `srm override`) win; when the
API cache has no entry, an encrypted `beatmap.meta.json` title is used if a password is
supplied. Tracks that still cannot be validated are listed in verbose output. Missing
files are not deleted by this mode.

`--archive-drafts` moves draft maps to `OLD_DRAFTS` when the same map ID has a published
version whose timestamp is newer than the draft. A newer draft stays in `CustomSongs`
beside its published version. It also removes byte-identical duplicate map copies in
`CustomSongs`, `OLD_DRAFTS`, and `OLD_VERSIONS`. Run it after timestamp repair so the
comparison uses the corrected times.

Example:

```powershell
srm fix 'E:\SteamLibrary\steamapps\common\SynthRiders\SynthRidersUC'
srm fix --type stage
srm fix --fix-song-names --synth-password-file .\synth-password.txt
srm fix --archive-drafts
```

## Version 1.23.0

- Stage install and API downloads now follow the target library's layout. Modern
  `SynthRidersUC` roots keep `.stage` and `.stagedroid`; legacy roots keep
  `.spinstage`, `.stagequest`, and `.spinstagequest`. Legacy-only API stages are skipped
  on modern roots and counted in the run summary.
- Avatar and playlist downloads use Z-style filenames built from the site ID, display
  name, and owner while keeping the original field order and file type. The rename is
  recorded in `library.sqlite`, and the API cache keeps the original filename, the
  SHA-256 at first download, and the download origin.
- Stage records now keep the stage template version used for legacy v1 and current v2
  files. The API flag wins for the current file; files no longer on Z fall back to their
  extension, then to the documented 2023-04-02 and 2023-10-31 upload-date boundaries.
- Content downloads report live progress after reconciliation, including the current item
  and the completed item count, instead of appearing stalled.
- Ctrl+C now ends the current command with a `Cancelled.` message and exit code 130
  instead of printing an unhandled `OperationCanceledException` stack trace.
- `srm download` and `srm cdn install` prefer the API cache and call the API directly
  only when an ID is absent from it. API downloads cover files missing from the local
  store and the CDN.
- Content reconciliation registers a file whose SHA-256 already belongs to a library
  record, and recovers a file from the API cache's first-download hash, so a repeated run
  no longer reports those files as unmanaged.
- Verbose stage timestamp warnings name the stage ID, creator, and v1/v2 template. The
  final refresh reminder appears only when Synth Riders is running.

## Version 1.26.12

- Stage, avatar, and playlist downloads report each downloaded item on its own permanent
  row. The live status uses one line with the item position, and dry-run plans remain
  available in verbose output.
- Warnings and permanent events inserted into a live progress block clear the rows they
  replace, so consecutive reconciliation warnings no longer leave blank gaps or duplicate
  `Scanned 0 files` rows.
- Download progress closes its block when the download phase ends, including when the
  caller defers finalization. The final summary stays above the parent status instead of
  remaining as a live row after the command completes.
- `--debug` appends progress updates with `[INFO]` labels. Routine progress detail is no
  longer mislabelled as `[DEBUG]`.
- `srm fix` accepts `--type` to limit timestamp repair to `beatmap`, `stage`, `avatar`,
  or `playlist` content. Selected content file timestamps and pending SynthDB updates are
  filtered to those types, and map-only options require `beatmap`.

## Version 1.26.21

- Download source announcements now appear only when that source has maps to download,
  after the listing is filtered. This removes the misleading
  `Attempting to download from Z...` line when nothing was waiting to download, and
  applies the same rule to Z, Synplicity, and torrent.

## Version 1.26.20

- Long-running maintenance paths now use the shared progress reporter. CDN avatar and
  playlist status checks, `srm report summary` beatmap scans, draft archiving, and
  duplicate map cleanup show a status line and processed counts instead of going silent
  until the final summary.
- `srm cdn mirror` keeps a permanent row for every downloaded, replaced, renamed, or
  already-current file, including when output is redirected, so stage updates remain
  visible in normal, verbose, and debug modes.
- CDN mirror progress distinguishes the stage ID count from the file count, for example
  `Downloading CDN stages: 12/130 stage IDs | 24/275 files`, and progress rows use paths
  relative to the mirror root.

## Version 1.26.19

- Avatar and playlist downloads now show the item name and creator while fetching, for
  example `Downloading avatar 88: Minecraft Enderman Girl | by BeeWitcht...`.
- CDN mirror progress names the content type, such as `Downloading CDN stages: 275/275
  files`, instead of the generic `Downloading CDN archives` line. Cancellation notices use
  the same content type and item description.
- CDN filenames that start with the upstream `undefined-` placeholder use the ID from
  their mirror directory, so `models/stages/120/undefined-Epic-Twilight-PC-v1.stage`
  becomes `models/stages/120/120-Epic-Twilight-PC-v1.stage`. Existing mirror files are
  renamed in place before the skip check.
- `Already downloaded` and `Replacing incomplete CDN file` messages show the destination
  path instead of the raw CDN key.
- Managed filenames treat an API value of `undefined` as a missing name and fall back to
  the source filename.

## Version 1.26.18

- PowerShell paths that end with a backslash before the closing quote no longer hide
  global flags. Commands such as
  `srm cdn mirror "C:\...\Z Mirror\" --type all --all --debug` now accept `--debug`
  instead of reporting it as an unknown option.
- The cancellation notice now names the interrupted operation and shows its phase,
  status, detail, and current item. A cancelled CDN mirror reports the CDN mode and
  content type, the listing or download phase, and the file being fetched.

## Version 1.26.17

- `--verbose` and `--debug` are accepted by every command, including `cdn mirror`,
  `policy`, and `override`. `--verbose` enables the detailed processing rows for the whole
  run, and `--debug` implies verbose while appending every progress update instead of
  overwriting it.
- Normal downloads print each completed beatmap row, so the maps that were downloaded are
  visible without `--verbose`.
- Cancelling with Ctrl+C prints one info-blue notice that names the active operation, such
  as `Cancelled beatmap download.` or `Cancelled CDN operation.`, and exits with code 130.
  CDN commands no longer turn cancellation into an error line.

## Version 1.26.16

- `Content Reconciliation: ...` now prints at normal verbosity without an `[INFO]` prefix.
  The heading key keeps the blue highlight while the counts stay body text, in normal,
  verbose, and debug output, for both downloads and CDN installs.
- Debug progress rows use the progress palette instead of info blue: white status rows and
  gray detail rows. `Processed N/M <type> items.` uses the same white status color in every
  mode.
- Incremental downloads reconcile timestamps only for new maps and writes that were
  explicitly deferred earlier. A full-library outstanding timestamp pass now belongs to
  `srm fix` or `download --refresh-timestamps`, so a normal download no longer scans every
  installed beatmap.

## Version 1.26.15

- Verbose `[INFO]` rows use body gray with alternating light and dark shades instead of
  blue. `Loaded API cache` and `Loaded local library database` keep their blue key labels
  while the path and value stay body gray in normal, verbose, and debug output.
- Verbose rows raised during content reconciliation are buffered behind the
  `Reconciling ...` and `Scanned ...` status rows, so unmanaged-file lines no longer appear
  before the phase heading.
- Content downloads finish with `Processed N/M <type> items.` instead of leaving the last
  `Processing ...` item as the final progress row.

## Version 1.26.14

- Console progress is append-only on real terminals. Status and detail rows are written
  when a phase completes, and permanent rows are written immediately, so PowerShell and
  other hosts no longer duplicate status lines or leave blank rows behind.
- Content reconciliation and download errors abbreviate paths to `<Content Root>` for
  avatars, stages, playlists, CDN files, archives, and maps.

## Version 1.26.13

- `srm fix`, `srm policy`, `srm override`, and `srm report` accept `--dry-run` and report
  what would change without writing files, databases, or caches. Mapper refresh, policy
  edits, metadata overrides, timestamp repair, and availability refreshes all honour it.
- `srm fix --dry-run` loads the existing library without initializing a new one and counts
  map and content files that would receive a new timestamp, including SynthDB rows.
- `srm override --detect --dry-run` reports the detected metadata overrides before any
  review prompts or saves.
- Warnings and errors written during a live progress block clear the status rows first, so
  wrapped messages no longer leave duplicate status lines or blank rows.
- Timestamp and SynthDB finalization summaries are emitted once, even when the caller
  supplies its own progress block.
- The coverage summary now derives its rates from covered and valid counts, so an empty
  report is treated as complete instead of failing the floor. Its parsing and floor
  behaviour are covered by `scripts/test_coverage_summary.py`, and the release workflows
  run all release-tooling tests.

## Version 1.26.11

- Nested progress blocks are supported. A completed inner block is written above its
  parent, and blocks can have any depth or number of detail lines. HTTP retries and
  download finalization use their own progress blocks.
- Warnings always carry `[WARN]`, including warnings written inside a progress block and
  retry notices. Errors always carry `[ERROR]` and use the error stream. Prefixes are not
  doubled when a caller already supplied them.
- Warning rows alternate yellow and dark yellow; error rows alternate red and dark red.
- Path display uses `%APPDATA%` and `%LOCALAPPDATA%` on Windows and follows remapped
  locations instead of assuming the home-directory layout. Other platforms use
  home-relative paths, or the resolved path when it is outside the home directory.

## Version 1.26.10

- Normal output stays unprefixed in every mode. `--verbose` adds only detailed
  rows tagged `[INFO]`; `--debug` includes those rows and tags appended progress
  updates `[DEBUG]`.
- Warnings and errors no longer receive `[WARN]` or `[ERROR]` tags because they
  appear without verbose or debug.

## Version 1.26.9

- `--verbose` no longer emits `[DEBUG]` rows. Verbose diagnostics and progress detail
  rows use `[INFO]`; `--debug` keeps the `[DEBUG]` label for those rows.
- Empty progress detail slots no longer produce a bare `[DEBUG]` or `[INFO]` line.

## Version 1.26.8

- `--verbose` now uses the same `[INFO]`, `[DEBUG]`, `[WARN]`, and `[ERROR]` labels as
  `--debug` for live progress, completion, and permanent rows.
- Verbose rows alternate the base and dark shade for their level, and startup context
  such as `Content Root:` goes through the logger instead of bypassing it.
- Unchanged timestamp status rows are not repeated when verbose output is redirected.

## Version 1.26.7

- `--verbose` and `--debug` now label each log line with `[INFO]`, `[DEBUG]`,
  `[WARN]`, or `[ERROR]`, so status, diagnostics, warnings, and errors are distinct.
- `--debug` progress rows use `[INFO]` for status and `[DEBUG]` for detail, and
  alternate the base and dark shade for their level instead of repeating one color.

## Version 1.26.6

- Scan, probe, and walk-summary counts now use the current locale consistently, so
  `5559` is shown as `5,559` in an en-US locale.
- Download finalization no longer reports `Updating timestamps for 0 beatmaps...` when
  there is no timestamp work to do.
- `--debug` no longer repeats a completed phase row, and the first probed beatmap ID is
  reported once instead of twice.

## Version 1.26.5

- Added one timestamped log per run under the platform local application-data folder:
  `%LOCALAPPDATA%\SynthRiderzManager\Logs\` on Windows,
  `~/.local/share/SynthRiderzManager/Logs/` on Linux, and the platform equivalent on
  macOS. Logs are named `srm-YYYY-MM-DD_HHmmss.log`; retention keeps at most the newest
  10 logs and removes logs older than 30 days.
- Every `srm` run now starts with `SynthRiderzManager <version>`, and `--debug` enables
  verbose logs while appending every progress update instead of overwriting the live row.
- Centralized platform-aware application-data path resolution and path labels, including
  help output for shared state and log locations.

## Version 1.26.4

- Zero-download runs keep the summary row
  `N local beatmaps | 0 new beatmaps to download since <cutoff>` visible. Timestamp
  finalization now starts a new progress block instead of overwriting it.
- Removed the duplicate `Downloading published beatmaps since ...` line; the cutoff is
  included in the local-beatmap summary.

## Version 1.26.3

- Routed all progress and permanent row output through `ProgressReporter`. Removed the
  remaining `ConsoleOutput.WriteProgress`, `WriteProgressDetail`, and `WriteRowLine`
  bypasses, and moved CLI result lists, archive summaries, CDN backfill, API archiving,
  mapper refresh, and download milestones onto the shared reporter.
- Added `ProgressReporter.Error` for permanent error rows, made `ArchiveSummary` always
  create a reporter, and added regression coverage for reporter errors and fallback output.
- Database cleanup now completes with `No database entries removed from the local library
  (0.0s)` or `Removed N database entries from the local library (0.0s)` instead of
  appending `None removed` to the scan title.
- Temporary download directories are announced only when download work is found, using
  `Temporary download directory: <path>` with the label highlighted.
- Walk summaries now overwrite the final `Probing beatmap ID ...` row instead of leaving
  it above the completed summary.

## Version 1.26.2

- Fixed content-root path abbreviation taking precedence over `%LOCALAPPDATA%`, so
  Windows paths under the configured content root display as `<Content Root>` again.
- Restores the Windows path-display contract and the Windows test run.

## Version 1.26.1

- Progress reporting now uses one `ProgressReporter` model across downloads, CDN
  installs, torrents, database maintenance, reconciliation, and finalization.
- Removed `OperationReporter` and `PhaseProgressLog`; live status, detail rows,
  permanent events, phases, summaries, completion, and close now share one contract.
- Redirected output and retry notices keep their existing row colors and do not print
  extra progress blocks; reusing a reporter after completion starts a fresh block.
- Added progress reporter reset/reuse coverage and updated logging, archive summary, and
  download progress tests.

## Version 1.26.0

- Added `ContentTypeCatalog` and `ContentTypeDescriptor`, one profile per content type for
  the API endpoint, CDN prefix, live-library folder and classic alias, display and section
  names, default and accepted extensions, route capabilities, and SynthDB timestamp table.
- Content downloads, CDN mirroring and installation, backfill, filename building,
  reconciliation, and CLI path checks now resolve those facts through the catalog instead
  of keeping parallel type switches.
- Deferred SynthDB writes now record the content type. `library.sqlite` schema version 9
  migrates in place and keeps the existing map path while allowing stage timestamp
  updates to be queued.
- Stage timestamps that cannot be written while Synth Riders is open now wait in
  `synthdb_pending_updates`. The next download or `srm fix` applies them, and pending rows
  are cleared only after a successful write.
- Content downloads and CDN installs save the local database after timestamp work, so
  pending stage updates and timestamp provenance survive the run.
- Added catalog consistency, content-type pending-state, schema migration, and stage
  pending-replay tests.

## Version 1.25.15

- Temporary download directories now live under
  `%LOCALAPPDATA%\SynthRiderzManager\Temp` on Windows instead of the system temp
  folder. The roaming `%APPDATA%` folder still holds the API cache.
- On Linux and macOS, scratch downloads use the platform's local application-data
  directory (`~/.local/share/SynthRiderzManager/Temp` on Linux).
- Download progress is one live line from the published-page count through the final
  downloaded/total status. Database saves, SynthDB backups, timestamp fixes, and
  song-marker updates update that same line instead of leaving separate completion rows.
- Timestamp repairs now reach the filesystem before SynthDB is backed up or changed. The
  incremental download pipeline saves the local database once, after timestamps and
  markers, instead of saving before each SynthDB pass.
- Downloaded maps are inserted into SynthDB once with their final timestamp and song
  marker. If the game scanned the files first, the same deferred write updates those rows
  instead of inserting duplicates.
- SynthDB writes deferred while Synth Riders is open are recorded in `library.sqlite`.
  Filesystem timestamps still apply immediately; the next download or `srm fix` retries
  the queued SynthDB writes.
- `library.sqlite` saves keep timestamped copies in `SynthRiderzManager/Backups`. At
  least ten runs and seven days of backups are retained, whichever is longer.

## Version 1.25.14

- Fixed a Windows console crash when the progress block finished near the bottom of the
  console buffer. Cursor moves are now clamped to the current buffer and cannot throw.
- Removed the duplicate verbose download-start line, leaving one local-time message.
- The download progress block no longer crashes before its final line when the console
  scrolls during a small download.

## Version 1.25.13

- Download progress now finishes as one progress block: published page count, local and
  new beatmap counts, then a live downloaded/total tracker with elapsed time. The final
  line reports downloaded, failed, and total elapsed time without repeating completion
  messages or printing a waiting line.
- Candidate analysis and queueing are one alternating `Queued beatmap` row per beatmap.
  Temporary download directories are logged once by the shared scope for every download
  mode.
- SynthDB timestamp and song-marker updates finish through the progress handler with a
  single summary line. Database saving is included in the timestamp update timing.
- `srm report summary` covers every content type and accepts
  `--type beatmap|stage|avatar|playlist|all`. `beatmap` is accepted in content keys and
  used consistently in user-facing output and help.
- Installed scans and download flows save the library only when something changed.

## Version 1.25.12

- Cached missing beatmap details are no longer printed on every run. The scan still
  reports the cached count, but only newly confirmed missing beatmaps show their full
  API and local metadata.

## Version 1.25.11

- `Loaded ...` messages consistently use `from`; only the `Loaded API cache` or
  `Loaded local library database` heading is coloured, not the path.
- `srm report` accepts the content root anywhere, including before or after the
  content key, and prints a `beatmap:<id>` heading. Local shared-hash files are
  listed with the same `shared-hash` term used by the installed scan summary.
- Ctrl+C no longer prints download error lines for requests cancelled in flight.
- The walk summary is written after the progress block closes, so `Installed:` and
  `Removed:` are both retained instead of one overwriting the other.
- Plain `download` output uses beatmap terminology consistently:
  `0 published beatmaps found since the given time.`,
  `5,511 local beatmaps found`, and `Saved local database (5,511 beatmaps)`.
- The installed scan and report wording uses `beatmap`/`beatmaps` instead of
  `map`/`maps` where it describes content rather than a content key.

## Version 1.25.10

- Shortened the installed beatmap scan summary so it fits a normal console width instead
  of being middle-truncated as `fil...d`:
  `Installed beatmap scan complete: 5551/5551 files | 5,510 indexed, 0 added, 18 shared-hash, 23 skipped (0.1s)`.
- Startup output uses `Content Root:`, abbreviates the cache path as `%APPDATA%\SynthRiderzManager`,
  and abbreviates the library path as `<Content Root>\SynthRiderzManager` after the root is shown.
- IDs above the latest published beatmap ID are ignored: they are not probed, counted as
  missing, or stored in the API cache. Cached speculative missing IDs above that bound are pruned.

## Version 1.25.9

- Missing beatmap diagnostics now include all known API and local metadata:
  `Confirmed missing beatmap ID 12345 | title='...' | artist='...' | mapper='...' | API status=... | API filename='...' | API hash='...' | local path='...' hash='...' version=2 state=...`.
- Installed-map scans now distinguish shared-hash version files from newly added maps.
  They are reported as `N shared-hash version(s)`, listed by filename in verbose output,
  and are no longer counted as `added` on every scan.
- Cleanup completion includes its elapsed time again, and download paths no longer add a
  redundant `Trying to save database... Done.` line after the normal save message.

## Version 1.25.8

- Walk-summary headers are coloured while their values stay in the normal body colour,
  and every label has a space after the colon:
  `Installed: 2252 Filtered: 137 Published: 0 Unpublished: 0 new / 709 existing Draft: 0 Other: 0`
  and `Removed: 0 new / 96 existing Missing: 2856 total (0 new / 2856 cached) Errors: 0`.
- `Installed` is shown first, followed by `Filtered`.
- Database cleanup reports its outcome in the operation line:
  `Removing database entries that aren't on the local file system... None removed (0.0s)`
  or `... 3 removed (0.0s)`. A suppressed post-walk cleanup no longer emits
  `... done (0.0s)`.
- The beatmap walk reports its counters once at completion. Verbose output names each
  newly confirmed missing beatmap ID, and availability checks skip IDs already cached
  as confirmed missing. Cached and newly checked IDs are counted separately, and
  verbose output lists the confirmed-missing IDs.

## Version 1.25.7

- The installed beatmap scan now reports one summary line:
  `Installed beatmap scan complete: 5,551/5,551 files | 5,510 already indexed, 18 added, 23 skipped | Indexed 5,528 (0.1s)`.
  The separate `Scanned ... local files` line is gone.

## Version 1.25.6

- Database cleanup now reports once. The scanner no longer prints a separate
  `Removing database entries...` debug line, and the post-walk cleanup suppresses an
  empty `Removed 0 database entries` line. `srm download` no longer shows the same
  cleanup summary twice.

## Version 1.25.5

- Metadata prefetch now reuses cached API map metadata. A later run preloads known
  installed maps and fetches only IDs missing from the cache. Confirmed-missing IDs are
  persisted and skipped on later runs. Verbose output lists preloaded cache IDs and
  splits no-metadata results into confirmed missing and lookup errors.
- `srm download --help` explains the `Cached map metadata` row and why confirmed-missing
  IDs are not fetched again.

## Version 1.25.4

- Stage filenames now put the release version in parentheses:
  `Title (vN) by Creator (#ID) (Legacy v1|Remastered v2).extension`. The version is
  included only when the stage has a release above v1. Legacy `Title vN by ...` names
  are still parsed when existing files are reconciled.
- Quick operations such as an empty database cleanup print only their completion line.
  `OperationReporter` defers the start row until the operation reports progress or a
  detail row, so `Removing database entries...` is not left above
  `Removed 0 database entries in 0.0s.`

## Version 1.25.3

- Redirected output no longer replays every progress update. `ProgressLog` buffers
  the final row values and `CompleteProgressLog` writes that block once, so captured
  logs do not repeat `Probing`, prefetch, availability, or summary lines.
- `OperationReporter` no longer prints a separate start line when live progress is
  unavailable. The completion line is the single report; database cleanup therefore
  shows `Removed N database entries in X.Xs.` once.
- Walk summaries use consistent full labels (`Published`, `Unpublished`, `Removed`,
  `Missing`) and are emitted once at completion. The redundant probe banner is gone.
- Availability checks end with one summary line. The separate `Confirmed missing`,
  `Checked ...`, and `Done ...` lines are no longer printed.
- Zero-result draft-duplicate and new-map searches no longer print misleading lines.
  A no-op download now says `No new beatmaps found; nothing downloaded.`
- Expected `CustomSongs/UNPUBLISHED` backup copies no longer produce
  `Keeping backup copy...` notices. That notice is reserved for copies that would be
  removed or changed, and for `--purge` runs.

## Version 1.25.2

- Database cleanup now uses the progress reporter. `Removing database entries that
  aren't on the local file system...` is replaced in place by
  `Removed N database entries in X.Xs.` instead of printing both as permanent lines.
  Each removed entry remains a detail row.
- The metadata cache row now shows its composition:
  `Cached map metadata: 4021 total (1 preloaded, 4020 new)`. This explains why the
  total can be one or more higher than the prefetch count. `--verbose` also reports
  preloaded, newly cached, attempted, and no-metadata counts.
- `srm download` checks for a running game once before writing SynthDB timestamps and
  song markers. It now prints one refusal for both operations instead of two.

## Version 1.25.1

- Long progress lines keep their ending instead of being cut off. A long database
  path now shows an ellipsis in the middle and still includes the closing quote and
  elapsed time, for example `...\SynthRiderzManager\library.sqlite" (0.3s)`.
- Beatmap scan progress uses a third row so the summary is not squeezed into one
  line. The summary separates new and existing counts for unpublished, removed, and
  missing maps. `srm download --help` documents every counter.
- Removed the duplicate `Prefetching metadata for ...` line. The live prefetch row
  already reports the same work, and the cache row now labels its count as a total.
- Retry notices now use warning colour and alternate shades. A retry that succeeds
  reports success on the same logical line instead of leaving only the timeout
  warning.
- Backup retention notices now name the content-root-relative file, including
  `CustomSongs\UNPUBLISHED\...`, and explain when an unpublished map matches a
  published beatmap by title, artist, and mapper. `--purge` is still required to
  remove any retained library file.

## Version 1.25.0

- Stage downloads now use human-readable names:
  `Title (vN) by Creator (#ID) (Legacy v1|Remastered v2).extension`. The version is
  included only when the stage has a release above v1. The same names apply to
  `srm cdn install`, and target-name deduplication uses the generated name.
- Stage platform and template defaults are inferred from the content root. Android or
  mounted-device paths select Quest; local Steam and other local paths select PC.
  `SynthRidersUC` roots select the current template, while classic roots select legacy.
- `--stage-template current|legacy|all` replaces the separate legacy selection flags.
  `--stage-platform all` selects both platforms. `--all` now includes every platform and
  template unless an explicit stage flag overrides it; explicit flags are overrides, not
  additions. `--legacy-stages` and `--stagequest` remain aliases.
- `srm policy set --stage-platform <pc|quest|all|none>` and
  `--stage-template <current|legacy|all|none>` set per-library stage defaults. Command
  flags override them.
- Database cleanup now reports each removed missing-file entry, the total removed, and
  the elapsed time.
- Loading and scan operations now report the exact database path, what the operation is
  doing, and how long it took. API cache loads name the shared cache, local database
  loads name the per-installation library database, and installed-map scans report
  indexed, added, and skipped file counts.
- Stage metadata is recovered from managed filenames such as
  `Title (v2) by Creator (#ID) (Remastered v2).stage`. The parenthesized ID is treated as
  authoritative, and the inferred name, creator, version, platform, and template are
  written to the API cache when the stage is no longer available from Z.
- SynthDB song names fall back to a normalized filename when the API title contains only
  placeholders such as `...`. Technical prefixes (`DRAFT-`, ID, version) are removed so
  tracks such as `DRAFT-10702-v1-deepblu038.synth` no longer produce "Could not
  determine a song name" errors.
- Library files are never deleted unless `--purge` is passed. Stale archive copies,
  duplicate maps, and byte-identical archived versions are kept with a notice by
  default; `srm download` and `srm fix` accept `--purge` to allow removal.

## Version 1.24.1

- Fixed `--legacy-stages` for current stage records. A current stage can contain both
  current and legacy files; `--legacy-stages pc|quest|both` now adds the legacy files
  instead of applying only to API items marked `legacy`.
- Stage downloads now separate current and legacy files inside one stage record by version
  and extension. This lets one run download PC and Quest, current and legacy variants
  without one variant replacing another.
- Dry-run and verbose output name the stage ID, name, creator, platform, template, file
  version, and source filename. The target directory is no longer repeated on every line.
- Reconciliation recognizes a stage from an embedded `(#id)` or a canonical `<id>-` name
  even when the stage is removed or unpublished and has no API cache entry.
- After reconciliation, exact byte-identical stage copies with the same stage ID and
  platform are removed. Files with the same ID but different contents, versions, or
  platforms are kept.

## Version 1.24.0

- Removed the `Launch Synth Riders` completion line. The refresh reminder now appears only
  when Synth Riders is already running.
- Content reconciliation recognizes stage files from cached API metadata by a `(#id)` in
  the filename, by API name and creator, or by a cached variant hash. Known stage files
  are recorded instead of reported as unmanaged.
- Stage downloads now choose the latest API file for the requested platform. Use
  `--stage-platform quest` (or `--stagedroid`) for Android/Quest/Pico/Steam Frame
  `.stagedroid` files, `--stage-platform both` for PC and Quest, or keep the default PC
  `.stage` download.
- Added `--legacy-stages pc|quest|both` to download legacy stage templates. PC legacy
  files use `.stage` or `.spinstage`; Quest legacy files use `.stagequest` or
  `.spinstagequest`. `--stagequest` selects the Quest legacy set.
- Stage downloads reuse an existing file for the same platform when its recorded length
  matches the selected API file, even when its filename came from an earlier download.
  Reused files have their filesystem and SynthDB timestamps refreshed.
- Removed the per-item `Reusing existing` verbose line; the run summary still reports the
  reused count.

## Version 1.22.2

- `srm cdn install` keeps an existing map when `--overwrite` is not set, even if its
  size differs from the CDN copy. Timestamp repair changes `.synth` archives, so size
  alone does not mean the local map is wrong.
- Dry runs report kept files as one summary line. Use `--verbose` to list every kept path.
- Removed duplicate map actions and duplicate rows for the same source and target.
- Content installs keep only one file per target filename, so ID collisions no longer
  suggest the same destination twice.

## Version 1.22.1

- `srm cdn install` now reports progress while scanning a local mirror, reconciling
  existing files, building the install plan, and downloading or processing content.
- Normal local-map reuse no longer re-hashes identical source and target files; content
  hashing is limited to `--overwrite` and `--verify-etag`, so dry-runs finish sooner.

## Version 1.22.0

- Aligned `srm cdn install` and `srm cdn backfill`: both accept `--source <mirror>`,
  `--type` with comma-separated or repeated values, the same plural/singular names, and
  the same help sections. `backfill` also accepts the legacy `<library> <mirror>` form and
  defaults `[library]` to the detected SynthRidersUC root.
- `srm cdn install --dry-run` now lists each concrete file it would download, replace,
  move, or copy. It no longer creates `library.sqlite` or any other file.
- Existing files whose content matches are never rewritten, including with `--overwrite`.
  A mismatched target is reported and skipped unless `--overwrite` is set.
- Content install and backfill now validate content by SHA-256, so identical files under
  different names are recognized instead of copied or downloaded again.
- `srm download`, `srm fix`, and `srm content` now return the same exit codes as the other
  commands: 2 for invalid arguments or a missing library, 1 for a failed run, 0 otherwise.
- `srm content` has its own help title, documents the `srm download --type` alias, and
  appears in the top-level command list. `srm policy block|unblock uploader` accepts
  `--type` as an alias for `--types`.

## Version 1.21.0

- Added `srm cdn install --source <mirror>` to install maps, stages, avatars, and playlists
  from a local `srm cdn mirror` directory without contacting the Synthriderz CDN or API.
- Local installs use the same selection, target, overwrite, timestamp, and database rules
  as network installs, including highest-version selection and every stage platform variant.

## Version 1.20.4

- CDN backfill always lists every copied or planned asset, grouped by content type. Each
  section prints its source and destination roots once, then only relative file rows.
- Explicitly skipped assets are listed separately with their reason. Files already present
  in the mirror are counted but not listed as skipped.
- Removed the redundant `Would copy` dry-run rows.

## Version 1.20.3

- Removed blank lines left by single-line progress blocks, including local database saves.
- Queued and downloaded beatmap rows now share the same pipe-delimited format and alternate
  console shades instead of printing as plain, uncolored lines.
- Final beatmap download progress now reaches the actual total instead of stopping one short.

## Version 1.20.2

- Cleaned up duplicate-removal output: each cleanup section names the mirror or library
  directory once, then lists only the file paths relative to that root.

## Version 1.20.1

- Fixed parallel CDN download progress output so the two live progress lines stay below
  each completed item instead of overwriting or interleaving with it.
- Sanitized unsafe playlist filenames in `srm cdn mirror`, replacing characters that are
  invalid on Windows and falling back to `playlist-<id>.playlist` when a name is empty.
- Removed byte-identical duplicate map files with the same Z ID from `CustomSongs`,
  `OLD_DRAFTS`, and `OLD_VERSIONS`. The copy without a 32-hex content-hash suffix is kept,
  and its `library.sqlite` entry moves to the kept file. Map mirror runs also remove
  byte-identical duplicates inside each `beatmaps/<id>/` directory. `srm download` and
  `srm fix --archive-drafts` run the cleanup.

## Version 1.20.0

- Added `srm cdn backfill <library> <mirror>` to copy local library assets that are
  missing from a CDN mirror into the mirror's bucket layout. It resolves Z IDs from
  `synthriderz.meta.json`, `library.sqlite`, or a leading `<id>-` filename; skips existing
  targets unless `--overwrite` is set; supports `--dry-run`, `--type`, and `--verbose`;
  and never deletes mirror files.
- Stage handling now recognizes `.spinstage` files.

## Version 1.19.3

- Added `--raw` to `srm cdn mirror` for maps and stages. It bypasses the SynthRiderz
  availability pass and mirrors every listed file, including drafts, unpublished items,
  removed items, and items the API cannot classify. Use `--raw --all` for every stored
  version.
- Fixed Windows PowerShell paths that end with a backslash before the closing quote when
  PowerShell consumes the backslash. Both the merged argument and the path with the
  trailing backslash are now repaired.

## Version 1.19.2

- `srm cdn mirror` and `srm cdn install` now accept `--type all`, which runs maps,
  stages, avatars, and playlists in sequence.
- Single-dash aliases such as `-type` and `-ids` are accepted.
- Fixed Windows PowerShell paths that end with a backslash before the closing quote,
  which previously merged the following options into the path argument.

## Version 1.19.1

- Archive cleanup and republished-map rows now alternate between the base color and its
  dark shade, so long cleanup lists are easier to scan.
- Local database saves now finish with a `Saved local database (N maps) in Xs.` line
  instead of leaving the progress line on `...`.

## Version 1.19.0

- Stage, avatar, and playlist installs now identify content by hash. A renamed local file
  keeps its existing record and filename, an unchanged version is reused without a
  download, and an updated version replaces the renamed file in place.
- Map downloads now trust the API hash over the filename, so a renamed map is not downloaded
  again.

## Version 1.18.0

- Added `srm cdn --all` as a shorthand for `--all-versions --include-drafts
  --include-unpublished` in `install` and `mirror` for every content type.
- Invalid CLI arguments now name the offending flags, expected values, and conflict reasons,
  and report multiple problems in one run.
- Bulk row lists alternate between the base color and its dark shade for easier scanning.
- Fixed `srm download --type beatmap --all` so map-only downloads forward `--scan-all` and
  `--refresh-timestamps` instead of rejecting `--all`.

## Version 1.17.0

- Removed the legacy `FileGen` and `FakeTimes` projects and the `srm gen` and
  `srm fake-times` commands.
- Removed the timestamp-mapping pipeline, `sr_timestamp_mapping.json`, and the old
  `SRQD_*` state migration paths.
- Renamed the remaining product identifiers to SynthRiderzManager.
- `srm report mapper` now auto-refreshes an empty cache or an uncached selector, works
  without a local library database, and recommends `--refresh` when the cache is older
  than seven days.
- `srm report mapper` accepts a content directory, distinguishes the Synthriderz user id
  from the beatmapper profile id, and shows the site score to two decimal places.
- Added locale-aware number formatting across CLI and download output, plus colored
  key/value mapper report lines.

## Version 1.16.4

- Centralized the console palette in `ConsoleOutput` and moved help, status, progress, and
  policy output onto semantic color helpers.
- Titles, section headings, and subsection headings now use separate colors, and headings
  no longer reuse status colors.
- Normalized `Usage` and section headings across every command help page.

## Version 1.16.3

- Changed the `Global policy` heading color so it no longer matches the policy
  sub-headings.

## Version 1.16.2

- Colored the `Effective policy`, `Global policy`, and `Library overrides` headings in
  library policy output so the sections are easier to scan.

## Version 1.16.1

- `srm policy show <library>` now prints the effective policy, the global policy, and the
  library overrides separately, so it is clear where each value comes from.

## Version 1.16.0

- Policy can now be stored per library in
  `<SynthRidersUC>/SynthRiderzManager/policy.json`.
- Library policy values override global policy values while unset values continue to come
  from the global policy.
- `srm <SynthRidersUC> policy ...` and `srm policy ... <SynthRidersUC>` read and write the
  library policy; downloads use the effective policy for the selected library.

## Version 1.15.9

- `srm --help` and `srm help policy` now list the persistent convert/Automapper skip
  defaults and the per-run include overrides.
- `srm policy show` is documented as the single place to list all policy settings.

## Version 1.15.8

- Added persistent defaults for skipping Beat Saber conversions and Automapper maps:
  `srm policy set --skip-converts true --skip-automapper true`.
- Added `--include-converts` and `--include-automapper` to override those defaults for one
  download run.

## Version 1.15.7

- Timestamp progress reports processed files separately from files whose modification time
  actually changed.

## Version 1.15.6

- SynthDB song names are now limited to 21 characters. When the title plus marker is
  longer, the end of the title is truncated so the full marker is preserved.

## Version 1.15.5

- Published Z maps now use a `Z-<id>` marker instead of a bare numeric suffix, so a song
  title that ends in a number is no longer mistaken for a marker.
- Unidentified draft maps now get a `DRAFT` suffix. Draft maps with a usable ID keep
  `Dr<id>`.
- Bare numeric markers are migrated to `Z-<id>` when the trailing number matches the
  file's map ID.

## Version 1.15.4

- `srm fix` now accepts `--verbose`, which the shared help already advertised. The flag
  enables detailed processing logs; `fix` continues to work without it.

## Version 1.15.3

- Added progress reporting for the archive fallback pass in `srm fix`, including a
  `Checked n/N fallback maps` counter, so a long scan no longer looks stalled.
- Fixed `srm fix --fix-song-names` aborting when a SynthDB song name ended in `0`; a
  zero value is no longer parsed as a song marker, and invalid marker IDs are ignored.
- `srm report summary` now lists every category, including `removed-drafts`, and its help
  shows aliases and descriptions. Category headings include `CustomSongs` once and list
  paths relative to it.
- Added `srm fix --archive-drafts`, which moves older drafts to `OLD_DRAFTS` when the same
  map ID has a newer published version.
- `srm download --type` now accepts multiple comma-separated or repeated types, including
  `beatmap`. Beatmaps remain the default when `--type` is omitted.
- Help and runtime output now use the shared `ConsoleOutput` color rules consistently.

## Version 1.15.2

- Completed republished-map cleanup when the old ID no longer has a `REMOVED` copy.
  Active files whose ID is confirmed removed, or absent from cached API metadata, are
  archived when a published map with the same hash exists under another ID.
- Fixed the follow-up case where active 9676 and replacement 9674 both remained in
  `CustomSongs` after the first cleanup pass.

## Version 1.15.1

- Fixed republished maps leaving the old ID in `CustomSongs` when an active duplicate
  existed alongside the `REMOVED` copy. The old ID is now archived with the republished
  map, and an identical archive destination is reused instead of creating another copy.
- Added a regression test for a republished map whose old and replacement IDs are both
  present in `CustomSongs`.

## Version 1.15.0

- Replaced SynthDB song-name markers with compact no-parentheses suffixes: ` <id>` for
  published Z maps, ` U-<id>` unpublished, ` R-<id>` removed, ` Dr<id>` draft, and ` !Z!`
  private or unknown non-Z, with optional `vN` and `-A`/`-BS`/`-ABS` flags.
- `srm fix --fix-song-names` now replaces current-format markers when a map changes status,
  preserves confirmed type flags, updates the marker cache, and stays idempotent across
  repeated runs.
- Added SynthDB metadata review and per-file overrides for map title, artist, and mapper and
  for stage names and authors, including `srm override --detect` and `--yes`.
- Retained published versions when a newer published download arrives, installing the new
  file under the next free version and removing only byte-identical current-version
  duplicates.
- Added pinned timestamp resolution and `track.data.json`-first timestamp selection for
  archived versions and drafts; current API timestamps apply only to exact current
  filenames.
- Added map version helpers that distinguish an absent file version from version 1 and use
  the next free version when retaining files.

## Version 1.14.10

- Old versions and drafts now take their timestamp from the newest
  `track.data.json` entry inside their own `.synth` archive. The CDN listing
  `LastModified` value is the next fallback, then archive metadata.
- The Synthriderz API timestamp is used only when the installed filename exactly matches the
  current API filename. A highest-version fallback is still routed as the current
  file, but it no longer receives the current API timestamp, hash, or metadata.
- `srm fix` clears stale stored API timestamps for archived versions and drafts before
  reselecting, so those files use their own `track.data.json` time.
- Added tests for `track.data.json` selection, fallback-current drafts, and stale API
  state on archived drafts.

## Version 1.14.9

- Draft versions now follow the same version-selection rule as published maps. If the
  latest draft is newer than the latest published version, both stay in `CustomSongs`.
  Older drafts move to `OLD_DRAFTS`, and older published versions move to `OLD_VERSIONS`.
  If the published version is newer, every draft moves to `OLD_DRAFTS`.
- Added `srm download --move-old-versions`. Without this flag, a normal scan leaves old
  active versions in place for manual copying. Downloading a newer version still archives
  the version it replaces.
- Old versions and drafts now take their timestamp from the CDN listing's `LastModified`
  value. The Synthriderz API remains the first choice for the current version; the embedded
  `synthriderz.meta.json` timestamp is used only when neither the API nor the CDN provides
  a usable value.
- Added tests for draft retention, explicit old-version moves, CDN timestamp selection,
  and manual old-version preservation.

## Version 1.14.8

- Fixed the nullable map-ID warning that failed the Linux and Windows build legs in
  CI for 1.14.7. No behavior changed.

## Version 1.14.7

- Removed duplicate-hash beatmaps are now archived to `OLD_VERSIONS`, not `REMOVED`,
  when the same content is still published under another ID.
- When duplicate-hash IDs are both available, `srm download` keeps the most recently
  published ID in `CustomSongs` and moves the older copy to `OLD_VERSIONS`. If publication
  dates are missing or equal, both copies are kept.
- `srm download` reclassifies a republished map that was already moved to `REMOVED` into
  `OLD_VERSIONS` once a published same-hash ID is known.
- `srm report summary` adds a `republished` category and shows the replacement ID and
  filename for each match.

## Version 1.14.6

- Synplicity and torrent are opt-in fallbacks. `srm download` uses Z only unless
  `--synplicity` is passed; `--torrent` adds the torrent source after the enabled listing
  sources fail. A Z failure no longer starts a long Synplicity or torrent pass by default.
- Superseded map archiving accepts files already inside a `CustomSongs` archive folder and
  skips a file already in its destination folder. This fixes the
  `Refusing to archive file outside CustomSongs` error for an old `OLD_VERSIONS` copy.
- `srm fix` resolves timestamp mappings by hash first, then by filename across nested
  `CustomSongs` folders. When a local map has no metadata ID, it uses the archive metadata
  ID or the leading filename ID to find cached API metadata.
- `srm fix` prints its final timestamp summary once instead of twice.

## Version 1.14.5

- `srm fix` now scans every subdirectory under `CustomSongs`, not only the top level.
  Timestamp selection prefers the cached Synthriderz API timestamp, then the older of the CDN
  `Last-Modified` value and the timestamp inside the `.synth` archive.
- The API cache records CDN listing metadata (`Last-Modified`, ETag, size, and filename)
  so known beatmaps can be corrected without another API request. CDN and archive values
  are compared and the older one wins when the Synthriderz API has no timestamp.
- `srm report summary` treats removed drafts as their own category. Drafts are never
  listed as removed or unpublished, and removed maps stay out of the unpublished list.
- Content-root resolution now rebases a passed game root onto its `SynthRidersUC` child,
  even when `CustomSongs` has not been created yet, and tolerates a stray trailing quote
  from Windows shell quoting.
- Report output prints the content root once and uses relative paths for files and
  versions.

## Version 1.14.4

- CDN listing progress now ends with a timed summary such as
  `CDN beatmaps listing complete: 5,816 files across 6 pages in 4.2s` instead of leaving
  the last page line on screen.
- Progress and report output use qualified plurals: `1 file`, `5,816 files`,
  `1 map ID`, and `4,571 map IDs`.
- CDN install verbose output is summarized: metadata-repaired reuse and shared-hash
  entries produce one summary line instead of one line per file or per version.
- Multiple beatmap IDs may share a hash. Both IDs are now indexed in `library.sqlite`,
  their availability is cached separately, and duplicate-hash resolution keeps both when
  both are available. Only a confirmed-unavailable copy is archived.
- Fixed a `map_versions` unique-constraint failure when the same content, hash, version,
  and file path were recorded with different version IDs.

## Version 1.14.3

- A renamed map now replaces its old database entry when the old path no longer exists,
  instead of reporting a duplicate hash against the missing filename.
- The confirmed-missing beatmap ID cache lives in `api-cache.sqlite`.
- `REMOVED` is now a copy-only backup. Removing or superseding a map copies it to `REMOVED`
  while the active file and its SynthDB row stay in `CustomSongs`. `UNPUBLISHED` remains
  copy-only; when the map is published again, only the backup copy is removed.

## Version 1.14.2

- Fixed CDN archives that are missing `synthriderz.meta.json`. Install now creates the
  metadata before registration: current versions use the API hash, and archived versions
  use the file SHA-256 as a local identity. This handles the confirmed `3738-v2` CDN edge
  case instead of failing registration on every run.
- Added a regression test that installs an archived CDN file with no metadata and verifies
  the created `id`/`hash` and both map versions in `library.sqlite`.

## Version 1.14.1

- Fixed repeated CDN downloads for maps whose `synthriderz.meta.json` was repaired by
  `srm`. A current map whose embedded metadata already matches the API is now reused even
  when its zip size differs from the CDN listing.
- Fixed `--all-versions` duplicate-hash registration for versions of the same map.
  Archived versions are moved and registered before the active version, and same-ID hash
  duplicates no longer prevent the active file from being indexed across published, draft,
  unpublished, and removed maps.
- Draft files that have a published, unpublished, or removed version now go to
  `OLD_DRAFTS` instead of `OLD_VERSIONS` or the active folder.
- `srm cdn install` now renames a local map to the CDN filename when the Z ID and size
  match but the local filename is unknown, avoiding a duplicate download.
- `srm report summary` prints the scanned directory once, lists filenames under each
  category, sorts entries numerically by Z ID, and accepts `--verbose` with the optional
  directory before the command.
- Updated the CDN and testing documentation for the new reuse, rename, archive, and report
  output rules.

## Version 1.14.0

- Added `--type maps|stages|avatars|playlists` to `srm cdn install` and `srm cdn mirror`.
  Maps and stages come from the public CDN listing; avatars and playlists come from the
  Synthriderz API and use the same archive and install rules.
- Added stage, avatar, and playlist install support, including registration in
  `library.sqlite` and timestamp application for `CustomStages`, `CustomAvatars`, and
  `CustomPlaylists`.
- Improved `srm cdn` progress and dry-run output: CDN listing progress is a single updating
  line, ignored existing files are summarized instead of logged one by one, and
  `--dry-run --verbose` lists removed map IDs and missing files.
- Cached content-file MD5 hashes with file length and modification time so `--verify-etag`
  can reuse unchanged stage, avatar, and playlist hashes.
- Updated CDN documentation and tests for the new content types, dry-run reporting, and
  MD5 cache.

## Version 1.13.1

- The optional `[directory]` may now appear anywhere on the command line, including before
  the command or between options. `Program.NormalizeArguments` moves a leading directory
  after the command, and `srm content recheck` accepts the directory before or after the
  content key.

## Version 1.13.0

This release intentionally breaks the old CLI surface. There are no command aliases and no
flag aliases.

- Removed `download-all`, `timestamps`, `generate`, `fake`, `cdn-download`, and
  `download-cdn`. Use `download`, `fix`, and `cdn`.
- Removed the directory-before-command order. The directory always follows the command.
- Removed `/?`, the `version` command, and the old help aliases. Use `--help`, `-h`,
  `--version`, and `-V`.
- Replaced `--last-week`, `--last-month`, `--last-3months`, `--last-year`, and `--all-time`
  with `--since <week|month|3months|year|all>`.
- Replaced `--all-beatmaps`, `--start-id`, and `--end-id` with `--scan-all` and
  `--ids <start>[-<end>]`.
- Replaced `--force-probe` with `--retry-missing`.
- Replaced `--archive-duplicate-drafts` and `--delete-duplicate-drafts` with
  `--duplicate-drafts <archive|delete>`.
- Replaced `--summary` and `--force` with `--reconcile` and `--refresh`.
- Replaced `--update-existing-timestamps` with `--refresh-timestamps`.
- Removed `--ignore-drafts`; draft exclusion is the default.
- Replaced `srm cdn --install` and `srm cdn --output` with `srm cdn install` and
  `srm cdn mirror`. Removed `--repository`, `--library`, `--latest-only`, and positional
  mode guessing.
- Replaced `--start-id` and `--end-id` in CDN mode with `--ids`.
- Replaced `srm content recheck --type <type> --content-id <id>` with
  `srm content recheck <type>:<id>`.
- Removed the `report availability` alias, `--force`, `--hide`, and the
  `report <type> <id>` alternate syntax.
- Replaced `--require-star-mapper` and `--require-hot-mapper` booleans with explicit
  `<true|false>` values. Removed `--clear-mapper-requirements`.
- Removed `--all-content`, `--all-stages`, `--all-avatars`, and `--all-playlists`.
  Content downloads use `--all`.
- Added `--include-drafts`, `--include-unpublished`, and `--all-versions` to CDN mirror
  mode. CDN selection now defaults to the highest published version per map.



- `srm cdn` now keeps only the highest published version per map by default in both mirror and install modes. `--all-versions` restores every stored version, and `--latest-only` remains a compatibility alias in this release.
- Added `--include-drafts` and `--include-unpublished` to `srm cdn` and `srm download --all-beatmaps`. Drafts and unpublished maps are excluded by default.
- Added `--all-versions` to `srm download --all-beatmaps`, which reuses the CDN installer to add older versions for the scanned map IDs.
- `srm cdn --output` now classifies maps through the Synthriderz API for publication filters while still writing only the archive tree.

## Version 1.12.2

- Added `srm cdn --install`, which joins the public CDN listing with the live Synthriderz API and places missing archives in `CustomSongs`, `OLD_VERSIONS`, `OLD_DRAFTS`, `REMOVED`, and `UNPUBLISHED`. `srm cdn --output` remains the bucket mirror.
- CDN install reuses or moves existing files, downloads only missing archives, updates `library.sqlite`, clears stale removal tombstones, and applies API-first timestamps. Older versions use their archive timestamp.
- Added `ContentRootResolver` so commands accept a parent folder, a `SynthRidersUC` root, or a `CustomSongs` folder and detect modern or classic layout automatically.
- Removed maps now use the newest other JSON/BIN archive timestamp when `synthriderz.meta.json` is more than one day away from it.
- Release verification now checks the packaged help for `cdn`, `policy`, `content`, and `report`.
- Added `srm override --detect` to compare SynthDB track and stage metadata with the API cache and optionally save per-file overrides.
- Added timestamp provenance: every map and content file records the site timestamps, archive metadata and fallback, filesystem value, SynthDB value, source, and state.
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
- Added release-engineering tests for schema v4, archive metadata, timestamp precedence, version parsing, archive copy/move behavior, SynthDB row deletion, encrypted archive metadata, and captured Synthriderz API fixtures.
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
- `srm` now accepts a directory before the command, for example `srm "<SynthRidersUC>" download --last-month`.

## Version 1.6.0

- Fixed `srm-fix` leaving DRAFT and other maps without a site timestamp; those files now fall back to the newest timestamp inside the `.synth` archive.
- Avoided rewriting `.synth` timestamps that already match the desired value; file and database timestamps are now updated only when they actually differ.
- Fixed `srm-download` fresh downloads so the `.synth` filesystem timestamp uses the API timestamp when available, otherwise the newest timestamp inside the archive. Timestamp repair now writes the resolved time to both the file and SynthDB.
- Streamed `.synth` downloads to disk, gave parallel downloads unique temporary paths, prefetched installed-map metadata in parallel, and cleaned up temporary files and directories.
- Renamed packaged executables to `<tool>-<rid>` (for example `srm-download-linux-x64`) so names align with .NET runtime identifiers and archive names.
- Updated SQLite native binaries through `sqlite-net-pcl` 1.11.285, resolving the High-severity `SQLitePCLRaw.lib.e_sqlite3` advisory, and updated MemoryPack, Newtonsoft.Json, the test SDK, and xUnit v3.
- Moved the applications and tests to .NET 10, with the libraries targeting .NET 8 and .NET 10 and the test project using the .NET 10 Microsoft.Testing.Platform runner.
- Hardened downloads: remote filenames are reduced to a safe `.synth` basename, destinations outside `CustomSongs` are rejected, and oversized map metadata entries are skipped.
- Added CodeQL scanning, pinned GitHub Actions by commit, cached NuGet packages, and removed shell interpolation of workflow inputs.
- Replaced the per-project release archives with one `SynthRiderzManager-<rid>_v<version>.zip` per platform, containing `srm` and the command tools.
- Release archives include `srm-download`, `srm-fix`, and `srm`.
- Added `--end-id` to bound `--all-beatmaps` scans; `--start-id` and `--end-id` define an inclusive range.
- Changed the default `--all-beatmaps` scan end to 100 past the latest published ID (was 1,000), so a full scan does less speculative probing; when `--start-id` is at or beyond the latest published ID, the default end is 100 past the start.
- Added automatic retries for network requests: three attempts with increasing delays for timeouts, rate limits, and server errors, and one retry for torrent downloads.
- Added .NET build, lint, test, and release tooling (central version/package files, analyzers, xUnit tests, CI, and a tag-driven release workflow).
- Renamed the product to SynthRiderzManager and added the `srm` command with `download`, `fix`, `--help`, and `--version`.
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
- Preserved platform-specific executable names (for example, `srm-download_linux-x64` and `srm-download_win-x64.exe`) inside release archives.
- Included the release version in each ZIP filename, for example `srm-fix-osx-x64_v1_5_0.zip`.

## Development

The solution builds with the .NET 10 SDK. Formatting, analyzers, and tests run the same way locally and in CI:

```powershell
dotnet format SynthRiderzManager.sln --verify-no-changes
dotnet build SynthRiderzManager.sln -c Release -warnaserror
dotnet test SynthRiderzManager.sln -c Release
```

Docs-only changes (Markdown, `docs/`, and `LICENSE`) skip CI. Add `[skip ci]` to a commit message to skip it for other changes.

See [CONTRIBUTING.md](CONTRIBUTING.md) for setup and style, [docs/design.md](docs/design.md) for the agreed architecture and product decisions, [docs/testing.md](docs/testing.md) for the test layers and coverage map, and [docs/release.md](docs/release.md) for the release pipeline.

## Publishing a release

The version lives in `Directory.Build.props`; raise it, commit on `main`, and tag:

```sh
git tag v1.22.2
git push origin v1.22.2
```

The tag runs `.github/workflows/release.yml`, which verifies formatting and tests, packages all five archives, and creates or updates the GitHub release with `SHA256SUMS.txt` and release notes. A manual run of the workflow with an existing tag republishes that release without moving the tag.

To build and inspect the archives locally without publishing:

```powershell
pwsh ./scripts/Publish-Release.ps1 -BuildOnly
```

To publish from a local machine instead (clean worktree, `gh` authenticated):

```powershell
pwsh ./scripts/Publish-Release.ps1 -Version 1.22.2
```

Releases are built for Windows x64, Linux x64/arm64, and macOS x64/arm64. Each archive is named `SynthRiderzManager-<rid>_v<version with underscores>.zip`, for example `SynthRiderzManager-osx-x64_v1_22_2.zip`, and contains the primary `srm` executable plus standalone platform-named builds of the download and timestamp tools: `srm-download-linux-x64` and `srm-fix-linux-x64` (`.exe` on Windows). Linux and macOS archives preserve the executable bit, and every release carries `SHA256SUMS.txt` for verification.
