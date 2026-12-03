# SRTimestampManager

Standalone utilities for downloading Synth Riders custom beatmaps, repairing song timestamps, and generating local timestamp mappings. The command-line tools show concise, color-coded status output; use `--verbose` for detailed processing and progress information. Help is available with `--help`, `-h`, or `/?`.

## Synth Riders custom content directory

Tools that accept `[SynthRidersUC-directory]` use the platform default when the argument is omitted:

| Platform | Default location |
| --- | --- |
| Windows | `C:\Program Files (x86)\Steam\steamapps\common\SynthRiders\SynthRidersUC` |
| macOS | `~/Library/Application Support/Steam/steamapps/common/SynthRiders/SynthRidersUC` |
| Linux | `~/.steam/steam/steamapps/common/SynthRiders/SynthRidersUC` |

Pass a different directory as the optional positional argument when Synth Riders is installed elsewhere.

## SRDownloadAll

Downloads beatmaps from SynthRiderz and fallback sources, reconciles installed versions, and updates the Synth Riders database.

```text
SRDownloadAll [SynthRidersUC-directory] [options]
```

By default, SRDownloadAll downloads published maps since the last successful run. On the first run, it starts at the Unix epoch. Normal output reports progress for installed beatmap and SynthDB marker scans, timestamp updates, archive reconciliation, API pagination, downloads, and torrent imports. Each successful new beatmap is listed with its ID, title, artist, mapper, and full filename, and the final completion count reflects successful downloads. Page progress is consolidated to avoid duplicate request/result lines for a single-page response, and empty download runs omit download progress. `--verbose` adds detailed database, request, and summary-scan diagnostics.

### Download selection

| Option | Behavior |
| --- | --- |
| `--last-week`, `--last-month`, `--last-3months`, `--last-year`, `--all-time` | Download published maps within the selected period. Choose one; these cannot be combined with `--all-beatmaps`. |
| `--all-beatmaps` | Probe beatmap IDs from `1` (or `--start-id`) through 1,000 past the latest published ID. |
| `--start-id <id>` | Set the first ID for `--all-beatmaps`; the default is `1`. |
| `--force-probe` | Retry IDs previously cached as missing during an all-beatmaps scan. |
| `--ignore-drafts` | Skip downloaded filenames beginning with `DRAFT-` during an all-beatmaps scan. |
| `--skip-converts` | Exclude Beat Saber conversions. |
| `--skip-automapper` | Exclude Automapper maps. |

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
| `--force` | With `--summary`, recheck cached unavailable, unpublished, DRAFT, and `UNPUBLISHED`-folder IDs against SynthRiderz.com. |
| `--dry-run` | Preview API results and file cleanup without downloading, moving, deleting, or updating local database/cache data. Can be used with `--summary`. |
| `--update-existing-timestamps` | Check all installed maps; otherwise, only new maps are checked. |
| `--archive-duplicate-drafts` | For `--all-beatmaps`, explicitly archive drafts that match a published map. This is the default behavior. |
| `--delete-duplicate-drafts` | For `--all-beatmaps`, delete matching drafts after reporting them. |
| `--verbose` | Show detailed processing, request, database, and summary diagnostics. |
| `--help`, `-h`, `/?` | Show command usage and options. |

In `--summary`, the highest filename version in `CustomSongs` is marked `Current`; file modification time breaks ties. If there is no active copy, an `UNPUBLISHED` copy is marked current. Summary output includes installed versions and mutually exclusive current-map counts.

SynthDB timestamps use the API's published, updated, created, or uploaded time when available. Otherwise, SRDownloadAll uses the newest valid non-metadata entry timestamp from the `.synth` archive, cached by file size and modification time. Existing timestamps are changed only when their value differs.

On non-dry-run `--all-beatmaps` and `--summary` runs, song-name markers are checked for every installed map tracked by SynthDB. Regular incremental downloads check only maps present in that run's API results. In the full-scan modes, filenames beginning with `DRAFT-` receive a DRAFT marker, including when that map exists on SynthRiderz; a filename like `DRAFT-12308-v3-...` gets `(DRAFT 12308 v3)`, while placeholder IDs such as `XXXX` are omitted. A DRAFT filename that exists on the API gets only its DRAFT marker, even if the API reports `published: false`; it also gets UNPUBLISHED only when the API confirms the ID is missing. For non-DRAFT filenames, unpublished markers use cached API publication status, confirmed-missing API results, local unpublished status, or `UNPUBLISHED` folder placement when no API result is known. A known `published: true` result suppresses the marker; `published: false` or confirmed 404/Gone qualifies. `--summary` uses cached data without requests by default, while `--summary --force` rechecks cached unpublished, DRAFT, and `UNPUBLISHED`-folder IDs. Confirmed API availability and absence are cached in `SRQD_local.db`. `--all-beatmaps` continues to check missing IDs against the API. Applicable markers are combined into one suffix, e.g. `(UNPUBLISHED DRAFT 12308 v3 Automapper Beat Saber Convert)`. When the marker set changes, existing known markers are removed before the combined marker is added; unchanged markers leave the song name untouched. The base title comes from `Name` in the local `beatmap.meta.json`, then API metadata, then the existing SynthDB title. Beat Saber Convert and Automapper markers use current or cached API status. The marker cache in `SRQD_local.db` is replaced to reflect the current marker set. Maps without a `TracksCache` row are not inserted. `--summary --dry-run` skips all SynthDB updates.

Examples:

```powershell
.\SRDownloadAll.exe 'E:\SteamLibrary\steamapps\common\SynthRiders\SynthRidersUC'
.\SRDownloadAll.exe --last-3months
.\SRDownloadAll.exe --all-beatmaps --start-id 5000 --ignore-drafts
.\SRDownloadAll.exe --summary --dry-run --verbose
```

## SRTimestampFixer

Applies the saved `sr_timestamp_mapping.json` timestamp corrections to custom songs in the Synth Riders content directory and updates the Synth Riders database.

```text
SRTimestampFixer [SynthRidersUC-directory]
```

Example:

```powershell
.\SRTimestampFixer.exe 'E:\SteamLibrary\steamapps\common\SynthRiders\SynthRidersUC'
```

## SRTimestampFileGen

Generates `sr_timestamp_mapping.json` from locally installed custom songs and writes it to the current working directory. It uses the platform's default Synth Riders custom content directory.

```text
SRTimestampFileGen
```

## SRTimestampFixerFakeTimes

Legacy workaround that assigns ordered timestamps based on beatmap IDs and updates the Synth Riders database. It skips songs whose filename starts with `DRAFT`.

```text
SRTimestampFixerFakeTimes [SynthRidersUC-directory]
```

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

## Publishing a release

Releases are built for `SRDownloadAll` and `SRTimestampFixer` on Windows x64, Linux x64/arm64, and macOS x64/arm64. The PowerShell release script builds and packages all ten self-contained platform builds with versioned archive names such as `SRTimestampFixer-osx-x64_v1_5_0.zip`. Executable names inside each archive retain the runtime identifier (for example, `SRDownloadAll_linux-x64` or `SRDownloadAll_win-x64.exe`). The script pushes the current commit to `main`, moves the matching `v<version>` tag to that commit, and creates or updates the GitHub release. Existing assets for these tools that do not match the current versioned filenames are removed after the replacements upload successfully. Release notes are taken from the matching `## Version <version>` highlights in this README; if that section has no bullets, commit subjects since the previous tag are used.

Commit all intended changes and ensure the worktree is clean and includes the latest `origin/main`, then run from the repository:

```powershell
.\scripts\Publish-Release.ps1 -Version 1.5.0
```

Use the desired numeric `major.minor.patch` version. The script requires the .NET SDK, Git, and an authenticated GitHub CLI (`gh`). It only pushes fast-forward updates to `main`; retagging an existing version is intentional so a release can be republished over the same version.
