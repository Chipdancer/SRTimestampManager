# Synthriderz API field inventory

Captured on 2026-12-19 from `https://synthriderz.com`. Fixtures are redacted and live in
`tests/SynthRiderzManager.Tests/Fixtures/synthriderz-api/`.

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

Live stage payloads add `latest_files` and `quest_filename_original`.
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

## CDN object listing

The CDN is a separate S3-compatible bucket. Its listable top-level prefixes are:

```text
beatmaps/
models/stages/
events/
```

There are no `models/avatars/` or `playlists/` objects. Avatars and playlists are served
by the API download routes instead. Stage downloads redirect to
`r2.synthriderz.com/stages/<uuid>.stage`, but older stage copies remain in the CDN bucket
under `models/stages/{id}/{filename}`.

The bucket listing uses the standard `ListBucketResult` shape with `Contents/Key`,
`LastModified`, `ETag`, and `Size`. Keys use:

```text
beatmaps/{map-id}/{filename}
models/stages/{stage-id}/{filename}
```

Stage extensions observed in the bucket are `.stage`, `.stagequest`, `.spinstage`, and
`.spinstagequest`. The listing includes every stored version, so it is not limited to the
current API record. Treat the listing as an external contract: it may be disabled or
change without notice.

The listing is read by `srm cdn mirror --type maps|stages` and by
`srm cdn install --type maps|stages`:

```text
GET https://cdn.synthriderz.com/synthriderz/?list-type=2&prefix=beatmaps/&max-keys=1000
GET https://cdn.synthriderz.com/synthriderz/?list-type=2&prefix=models/stages/&max-keys=1000
```

Both modes join the listing with the matching API item endpoint:

```text
GET https://synthriderz.com/api/beatmaps/{id}
GET https://synthriderz.com/api/models/stages/{id}
```

- `200` with `is_draft: true` -> draft item, even when `published` is also true.
- `200` with `published: true` -> published item.
- `200` with `published: false` -> unpublished item.
- `404` or `410` -> removed item.
- A transport error leaves the item unresolved, so the run does not move its files.

The API `filename` identifies the current CDN version for maps. Every other CDN object for
the same map ID is treated as an older version. Stage selection keeps every platform
variant of the highest version.

Avatars and playlists use their bare-array collections and item download routes:

```text
GET https://synthriderz.com/api/models/avatars
GET https://synthriderz.com/api/playlists
GET https://synthriderz.com/api/models/avatars/{id}/download
GET https://synthriderz.com/api/playlists/{id}/download
```

These downloads are streamed by the API; they are not listable CDN objects. `srm cdn
mirror --type avatars|playlists` builds the same archive layout from the API, and `srm cdn
install --type avatars|playlists` delegates to the normal content download path.
