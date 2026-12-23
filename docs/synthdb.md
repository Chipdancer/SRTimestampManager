# SynthDB inventory

`SynthDB` is a SQLite database at `<ContentRoot>/SynthDB`. The committed test fixture is a
redacted copy of the schema in `tests/SynthRiderzManager.Tests/Fixtures/synthdb/SynthDB`.

## Tables

### `TracksCache`

```sql
CREATE TABLE TracksCache (
  id INTEGER PRIMARY KEY AUTOINCREMENT,
  file_name TEXT,
  song_name TEXT,
  author TEXT,
  beatmapper TEXT,
  bpm NUMERIC,
  image_file TEXT,
  leaderboard_hash TEXT,
  notes_count TEXT,
  duration NUMERIC,
  date_created INTEGER
);
```

`date_created` is Unix seconds. It is the current game ordering value. SRM writes it from
the selected timestamp when a matching row exists. Rows are matched by
`leaderboard_hash` first and `file_name` second.

### `StagesCache`

```sql
CREATE TABLE StagesCache (
  id INTEGER PRIMARY KEY AUTOINCREMENT,
  file_name TEXT,
  isNormStage BOOL,
  normStageName TEXT,
  normStageAuthor TEXT,
  normStageIconPath TEXT,
  isSpinStage BOOL,
  spinStageName TEXT,
  spinStageAuthor TEXT,
  spinStageIconPath TEXT,
  isExperience BOOL,
  expTag TEXT,
  expName TEXT,
  expAuthor TEXT,
  expDescription TEXT,
  expBannerIconPath TEXT,
  date_created INTEGER,
  templateversion TEXT
);
```

`date_created` is Unix seconds. There is no avatar or playlist table in the supplied
database, so SRM must not invent rows for those types.

## Observed profile

- `TracksCache`: 5,877 rows; no null `date_created`.
- `StagesCache`: 70 rows; all sampled `date_created` values are Unix seconds.
- `TracksCache` contains duplicate `leaderboard_hash` values and archive-path rows; the
  fixture includes a duplicate hash and an `OLD_VERSIONS/` row for regression tests.
- `song_name` uses ` Z-<id>` for published Z maps, ` U-<id>`, ` R-<id>`, ` Dr<id>`, or
  ` !Z!` otherwise, with optional `vN` and `-A`/`-BS`/`-ABS` flags. See `docs/design.md`
  for the full marker rules.

## Writable fields

Approved for this change:

- `TracksCache.date_created`
- `TracksCache.song_name`
- `StagesCache.date_created`

No other timestamp column is written without explicit approval.

`srm override --detect` reads `TracksCache.song_name`, `author`, and `beatmapper` and
`StagesCache.normStageName`, `normStageAuthor`, `spinStageName`, and `spinStageAuthor`.
It never writes those columns; accepted differences become local API-cache overrides.

`StagesCache` writes match `file_name` against the stage file's path relative to the
content root (for example `CustomStages/Test.stage`) or its basename. A missing table or
row leaves the content-file timestamp tracked locally and does not create a row. Writes
run in a transaction, create `SynthDB.srm.bak` first, and are refused while SynthRiders is
running. `--refresh-timestamps` refreshes installed content files before writing
the stage rows.
