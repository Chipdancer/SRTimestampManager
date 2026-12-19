# Z API field inventory

Captured on 2026-12-19 from `https://synthriderz.com`. Fixtures are redacted and live in
`tests/SRTimestampLib.Tests/Fixtures/z-api/`.

## Envelopes

| Endpoint | Shape |
| --- | --- |
| `GET /api/beatmaps?limit=&page=&sort=&s=` | Paged `{ data, count, total, page, pageCount }` |
| `GET /api/beatmaps/{id}` | Bare map object |
| `GET /api/models/stages` | Bare array |
| `GET /api/models/stages/{id}` | Bare stage object |
| `GET /api/models/avatars` | Bare array |
| `GET /api/models/avatars/{id}` | Bare avatar object |
| `GET /api/playlists` | Bare array |
| `GET /api/playlists/{id}` | Bare playlist object |
| `GET /api/beatmappers?limit=&page=` | Paged `{ data, count, total, page, pageCount }` |
| `GET /api/beatmaps/torrent` | `{ magnet_uri, updated_at }` |

The individual routes returned HTTP 200 for the sampled IDs. Collection and individual
payloads had the same fields for the sampled items.

## Common content fields

`ContentItem` covers `id`, `published`, `is_draft`, `hash`, `download_url`, `published_at`,
`created_at`, `updated_at`, `uploaded_at`, `filename`, `filename_original`, `name`,
`description`, `youtube_url`, `download_count`, `upvote_count`, `downvote_count`,
`vote_diff`, `score`, `rating`, `version`, `cover_version`, `cover_url`, and `user`.

Live map payloads additionally expose `title`, `artist`, `mapper`, `duration`, `bpm`,
`difficulties`, `beat_saber_convert`, `automapper`, `explicit`, `ost`, `production_mode`,
`play_count`, `play_count_daily`, `collaborators`, `preview_url`, `video_url`, and
`download_url`. Map payloads did not include `uploaded_at` in the sampled collection or
the individual payload for map 6899.

Live stage payloads add `latest_files`, `legacy`, and `quest_filename_original`.
`latest_files` is a child-reference list and is not expanded into child content models.
Avatar payloads add only the common fields and `filename_original`. Playlist payloads add
`auto_playlist_id`, `ranked`, `is_favorites`, `sort_key`, `sort_desc`, `num_maps`,
`duration`, `num_easy`, `num_normal`, `num_hard`, `num_expert`, `num_master`, `num_custom`,
`gradientTop`, `gradientDown`, `colorTitle`, `colorTexture`, `texture`, and `icon`.

Mapper payloads expose `beatmap_count`, `play_count`, `play_count_daily`,
`download_count`, `upvote_count`, `downvote_count`, `vote_diff`, `vote_avg`, `upvote_avg`,
`downvote_avg`, `download_avg`, `score`, `rating`, `is_curated`, `is_hot`,
`last_beatmap_at`, `curated_qualified_at`, and `user`.

## Timestamp fields

All sampled content timestamps are ISO 8601 UTC strings. The sampled maps, stages,
avatars, and playlists expose `published_at`, `created_at`, and `updated_at`.
`uploaded_at` remains optional and was absent from the samples. Mapper timestamps are
`last_beatmap_at` and `curated_qualified_at`. The torrent endpoint uses a non-ISO
`updated_at` string in the sample (`2026-12-13 12:24:22`); treat it as diagnostic.

## Child references

- Stage `latest_files` is a list of child references. It is recorded as a reference only.
- Playlist entries are not returned as nested objects in the sampled payload. Playlist
  beatmap hashes remain a deferred availability extension.
- Avatar model files are not expanded into child content models.

## Fixtures

- `maps/collection.json`, `maps/item.json`
- `stages/collection.json`, `stages/item.json`
- `avatars/collection.json`, `avatars/item.json`
- `playlists/collection.json`, `playlists/item.json`
- `mappers/collection.json`
- `torrent/collection.json`
