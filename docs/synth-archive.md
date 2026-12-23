# `.synth` archive metadata

## Entry inventory

The sample `6899-DoorBell-Ding-Dong-Grifftech.synth` is a ZIP archive with five entries:

| Entry | Size | Compressed | ZIP date | Encrypted |
| --- | ---: | ---: | --- | --- |
| `DingDong.ogg` | 42,209 | 39,552 | 2023-07-06 15:20:40 | yes |
| `beatmap.meta.bin` | 24,613 | 17,912 | 2023-07-06 15:55:48 | yes |
| `smallbell.jpg` | 4,040 | 4,036 | 2023-07-06 15:20:40 | yes |
| `synthriderz.meta.json` | 85 | 72 | 2023-07-06 15:55:48 | no |
| `track.data.json` | 618 | 248 | 2023-07-06 15:20:40 | yes |

`synthriderz.meta.json` contains only:

```json
{"id":6899,"hash":"763f00b665d432474889eca82de56ef2ef613e81b44e67bf4f818e7d0c3264f0"}
```

It has no timestamp field in this sample. The other entries are encrypted and cannot be
read without a runtime password. Therefore this sample does not validate an archive
metadata timestamp against API `uploaded_at`; the API values remain the only trusted
timestamps for map 6899.

## Rules

- The `.synth` file's own mtime is never a timestamp source. SRM writes that value.
- `synthriderz.meta.json` is the primary archive metadata source when it contains a
  validated timestamp.
- A metadata timestamp is validated when API `uploaded_at` confirms it within 60 seconds.
  Without API `uploaded_at`, record the metadata value and field as unvalidated and use it
  as a lower-priority source. A mismatch against API `uploaded_at` is rejected. For a removed
  item, a difference greater than one day from the newest other archive entry rejects the
  metadata value in favor of that entry.
- If `synthriderz.meta.json` exists but contains no timestamp, do not use the other-file fallback.
- If `synthriderz.meta.json` is absent, use the most recent date from the readable JSON
  entries. If none has a date, use `beatmap.meta.bin` `ModifiedTime`. If that is absent,
  use the newest ZIP entry timestamp as the final fallback.
- The newest `track.data.json` entry timestamp is a separate source
  (`archive_track_data_mtime`). It is used before CDN `Last-Modified` and archive metadata
  for older versions and drafts.
- The `.synth` file mtime is written by SRM and is never read back as provenance.
- Encrypted entries are unavailable unless a runtime password is supplied. Never store or
  log the password.

## Runtime password

`srm download`, `srm content`, `srm report`, and `srm fix` accept one of:

```text
--synth-password <value>
--synth-password-file <path>
```

The two options are mutually exclusive. A password file is read once and only trailing
line endings are removed. `SynthArchiveDecryptor` opens standard ZipCrypto/AES entries with
`SharpZipLib`; decrypted JSON is parsed as archive metadata. A missing or wrong password
leaves the entry unreadable and fails closed. The
password is held in memory for the command only and is never written to logs, state, the
database, or report output.

The automated decryptor test uses a SharpZipLib-created ZipCrypto fixture. The real 6899
sample uses AES entries and was also read through the standard SharpZipLib path with a
runtime password. A non-standard game container or key derivation would fail closed, so new
game samples remain a manual verification gate.

## API comparison

Map 6899 API values:

| Field | Value |
| --- | --- |
| `published_at` | `2023-07-06T15:55:47.770Z` |
| `created_at` | `2023-07-06T15:55:47.899Z` |
| `updated_at` | `2023-07-06T15:56:46.480Z` |
| `uploaded_at` | absent |

The ZIP entry timestamp for `synthriderz.meta.json` is `2023-07-06 15:55:48`, close to
the API values, but it is not a field inside the metadata and is not used when metadata
is present.

## Entry formats

- `beatmap.meta.bin` is UTF-8 JSON despite the extension and can carry a numeric
  `ModifiedTime` Unix timestamp.
- `track.data.json` is UTF-16LE JSON with a BOM.
- The reader detects UTF-8, UTF-16LE, and UTF-16BE BOMs before parsing JSON.
- When `synthriderz.meta.json` is absent, the newest JSON date wins; `beatmap.meta.bin`
  `ModifiedTime` is the next candidate; ZIP entry timestamps are the final fallback. The
  selected value uses source `archive_fallback_latest`. When the metadata file is present
  but has no timestamp, other-file dates are not used.
