# SRTimestampManager
Quick standalone utilities for applying timestamp fixes to custom songs, as well as generating the file to apply the fixes locally w/o the Z site.

All command-line tools print their usage with `--help`, `-h`, or `/?`.

## SRTimestampFixer
Run this utility to apply timestamp fixes to all song files found in the Synth Riders custom songs directory.

Usage: `SRTimestampFixer [SynthRidersUC-directory]`

You may optionally pass the path to your SynthRidersUC folder, if it is in a custom location. It applies the saved mappings and updates the Synth Riders database. If omitted, the platform's default directory is used:

`.\SRTimestampFixer.exe 'E:\SteamLibrary\steamapps\common\SynthRiders\SynthRidersUC'`

Default SynthRidersUC directories:

- Windows: `C:\Program Files (x86)\Steam\steamapps\common\SynthRiders\SynthRidersUC`
- macOS: `~/Library/Application Support/Steam/steamapps/common/SynthRiders/SynthRidersUC`
- Linux: `~/.steam/steam/steamapps/common/SynthRiders/SynthRidersUC`

## SRTimestampFileGen

Usage: `SRTimestampFileGen`

Generates `sr_timestamp_mapping.json` from locally installed custom songs, writing the file to the current working directory. It uses the default Synth Riders custom content directory.

## SRTimestampFixerFakeTimes

Usage: `SRTimestampFixerFakeTimes [SynthRidersUC-directory]`

Legacy workaround that sets ordered timestamps based on beatmap IDs and updates the Synth Riders database. It skips songs whose filename starts with `DRAFT`. An optional custom content directory may be provided.

## SRDownloadAll

Usage: `SRDownloadAll [SynthRidersUC-directory] [--summary] [--dry-run] [--verbose] [--update-existing-timestamps] [--all-beatmaps]`

Downloads available custom beatmaps to the Synth Riders custom songs directory. The optional directory may appear before or after `--all-beatmaps`; if omitted, the default Synth Riders custom content directory is used.

Normal runs show concise phase updates and a completion summary. Add `--verbose` to include detailed database, request, and processing logs.

By default, it downloads published beatmaps through the listing APIs and fallbacks since the last successful download time (the first run has no saved checkpoint and starts at the Unix epoch). `--last-week`, `--last-month`, `--last-3months`, `--last-year`, and `--all-time` override that cutoff; use only one, and do not combine them with `--all-beatmaps`. `--summary` reconciles duplicate current versions into `OLD_VERSIONS`, removes byte-identical archived copies, lists versions across `CustomSongs`, `OLD_DRAFTS`, `OLD_VERSIONS`, and `UNPUBLISHED`, then reports mutually exclusive current-map counts. Add `--dry-run` to preview cleanup without changing files or the local database. `--all-beatmaps` instead probes each download URI from ID 1 (or `--start-id <id>`) through 1,000 past the latest published ID. Missing IDs are cached locally to avoid probing them on later runs; `--force-probe` clears that cache and probes the range again. `--ignore-drafts` skips site filenames beginning with `DRAFT-`. The global `--skip-converts` and `--skip-automapper` flags exclude those map types in both published-list and ID-walk modes. Its live status counts published, unpublished, draft, already installed, filtered, missing, unclassified, and failed beatmaps. Locally installed IDs are skipped unless an installed map has a newer API version; missing IDs are treated as gaps. Direct URI probing can find unpublished drafts if their download endpoint is available. SynthDB timestamps are updated only for newly added maps by default; `--update-existing-timestamps` checks all installed maps and updates only timestamps that differ. Timestamp values use the API's published, updated, created, or uploaded time when available; otherwise they use the newest valid non-metadata entry timestamp in the `.synth` archive, cached by file size and modification time. SynthDB song names are marked with `(DRAFT)`, `(UNPUBLISHED)`, `(BEAT SABER CONVERT)`, and `(AUTOMAPPER)` as applicable. Successfully downloaded filenames are printed above the live progress status.

In `--summary`, the highest filename version in `CustomSongs` is marked `Current`; file modification time breaks ties. If there is no active copy, an `UNPUBLISHED` copy is marked current. `--dry-run` applies to both summary and download modes: it still queries APIs and scans files but does not download, move, delete, or update SynthDB or caches.

Downloaded drafts that match a published beatmap by normalized title, artist, and mapper are reported and moved to `CustomSongs\OLD_DRAFTS` by default; `--archive-duplicate-drafts` explicitly selects that behavior, while `--delete-duplicate-drafts` opts into deleting them after notice. Superseded maps are archived by default: old drafts go to `OLD_DRAFTS` unless a higher numbered version supersedes them, in which case they go to `OLD_VERSIONS`; other old map versions go to `OLD_VERSIONS`. Unpublished maps are additionally copied to `CustomSongs\UNPUBLISHED`; the copy is refreshed when superseded, and removed when that map is published. Byte-identical files in `OLD_DRAFTS` or `OLD_VERSIONS` are deleted when a same-named copy is active in `CustomSongs`.

The persistent missing-ID cache stores only IDs at or below the latest published ID; entries above that bound are ignored and pruned on the next ID walk.

Examples:

`.\SRDownloadAll.exe 'E:\SteamLibrary\steamapps\common\SynthRiders\SynthRidersUC'`

`.\SRDownloadAll.exe --all-beatmaps 'E:\SteamLibrary\steamapps\common\SynthRiders\SynthRidersUC'`
