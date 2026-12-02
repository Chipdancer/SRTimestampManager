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

By default, SRDownloadAll downloads published maps since the last successful run. On the first run, it starts at the Unix epoch. Normal output reports processing phases and totals; `--verbose` adds detailed database, request, and summary-scan progress.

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

Downloaded files are reconciled against installed content to avoid repeatedly downloading a map when its local identity differs from API metadata but the file bytes match.

### Other options

| Option | Behavior |
| --- | --- |
| `--summary` | Reconcile duplicate current versions into `OLD_VERSIONS`, remove byte-identical archived copies, list versions in `CustomSongs`, `OLD_DRAFTS`, `OLD_VERSIONS`, and `UNPUBLISHED`, then report mutually exclusive current-map counts. |
| `--dry-run` | Preview API results and file cleanup without downloading, moving, deleting, or updating local database/cache data. Can be used with `--summary`. |
| `--update-existing-timestamps` | Check all installed maps; otherwise, only new maps are checked. |
| `--archive-duplicate-drafts` | For `--all-beatmaps`, explicitly archive drafts that match a published map. This is the default behavior. |
| `--delete-duplicate-drafts` | For `--all-beatmaps`, delete matching drafts after reporting them. |
| `--verbose` | Show detailed processing, request, database, and summary progress logs. |
| `--help`, `-h`, `/?` | Show command usage and options. |

In `--summary`, the highest filename version in `CustomSongs` is marked `Current`; file modification time breaks ties. If there is no active copy, an `UNPUBLISHED` copy is marked current. Summary output includes installed versions and mutually exclusive current-map counts.

SynthDB timestamps use the API's published, updated, created, or uploaded time when available. Otherwise, SRDownloadAll uses the newest valid non-metadata entry timestamp from the `.synth` archive, cached by file size and modification time. Existing timestamps are changed only when their value differs. Song names in SynthDB are marked with `(DRAFT)`, `(UNPUBLISHED)`, `(BEAT SABER CONVERT)`, and `(AUTOMAPPER)` as applicable.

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

- Added clearer, color-coded help and runtime output, with verbose progress for long summary scans.
- Added API-aware duplicate-hash handling, including safe archival, database replacement with the surviving file's metadata, and warnings when no automatic action is safe.
- Improved installed-map identity reconciliation to prevent repeat downloads of already-present beatmaps.
- Documented the platform-specific default directories and current command options.
