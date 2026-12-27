using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using SQLite;
using SynthRiderzManager.Core;
using SynthRiderzManager.Core.Models;
using Xunit;
using SharpZip = ICSharpCode.SharpZipLib.Zip;

namespace SynthRiderzManager.Tests
{
    [Collection("FileUtils")]
    public sealed class ReleaseEngineeringTests : IDisposable
    {
        private readonly string _directory = Path.Combine(
            Path.GetTempPath(),
            "srtimestamp-release-" + Guid.NewGuid().ToString("N"));

        public ReleaseEngineeringTests()
        {
            Directory.CreateDirectory(_directory);
        }

        public void Dispose()
        {
            try
            {
                Directory.Delete(_directory, recursive: true);
            }
            catch (IOException)
            {
            }
        }

        [Fact]
        public void TimestampSelector_RecordsArchiveDiagnosticsWhenASiteTimestampWins()
        {
            var state = new TimestampState
            {
                SitePublishedAtUtc = new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            };
            var archive = new ArchiveTimestampInfo
            {
                TimestampUtc = new DateTime(2025, 3, 1, 0, 0, 0, DateTimeKind.Utc),
                MetadataTimestampUtc = new DateTime(2025, 3, 1, 0, 0, 0, DateTimeKind.Utc),
                Source = TimestampSources.SynthriderzMetaUploadedAt,
                Field = "uploaded_at",
                MetadataPresent = true,
                MatchesApiUploadedAt = false,
                DeltaSeconds = -120,
            };

            DateTime? selected = TimestampSelector.Select(state, archive: archive, contentId: 10);

            Assert.Equal(state.SitePublishedAtUtc, selected);
            Assert.Equal(TimestampSources.SitePublishedAt, state.DesiredTimestampSource);
            Assert.True(state.ArchiveMetadataPresent);
            Assert.Equal(TimestampSources.SynthriderzMetaUploadedAt, state.ArchiveMetadataSource);
            Assert.Equal("uploaded_at", state.ArchiveMetadataField);
            Assert.Equal(archive.MetadataTimestampUtc, state.ArchiveMetadataTimestampUtc);
            Assert.False(state.ArchiveMetadataMatchesApiUploadedAt);
            Assert.Equal(-120, state.ArchiveMetadataDeltaSeconds);
        }

        [Fact]
        public void SynthArchiveReader_SelectsTheMostRecentEntryDateOnlyWithoutMetadata()
        {
            string withoutMetadata = Path.Combine(_directory, "entry-dates.synth");
            using (var archive = ZipFile.Open(withoutMetadata, ZipArchiveMode.Create))
            {
                AddDatedEntry(archive, "old.json", new DateTimeOffset(2023, 1, 2, 3, 4, 6, TimeSpan.Zero));
                AddDatedEntry(archive, "new.json", new DateTimeOffset(2024, 5, 6, 7, 8, 10, TimeSpan.Zero));
            }

            SynthArchiveInfo info = SynthArchiveReader.Read(withoutMetadata);
            ArchiveTimestampInfo selected = SynthArchiveReader.SelectTimestamp(info, null);

            Assert.False(info.MetadataPresent);
            Assert.Equal(
                new DateTime(2024, 5, 6, 7, 8, 10, DateTimeKind.Utc),
                selected.TimestampUtc);
            Assert.Equal(TimestampSources.ArchiveFallbackLatest, selected.Source);
            Assert.Equal("new.json", selected.Entry);
        }

        [Fact]
        public void SynthArchiveReader_IgnoresEntryDatesWhenMetadataIsPresent()
        {
            string path = Path.Combine(_directory, "entry-dates-metadata.synth");
            using (var archive = ZipFile.Open(path, ZipArchiveMode.Create))
            {
                ZipArchiveEntry metadata = archive.CreateEntry("synthriderz.meta.json");
                using (var writer = new StreamWriter(metadata.Open()))
                {
                    writer.Write("{\"id\":42,\"hash\":\"hash-42\"}");
                }
                AddDatedEntry(archive, "new.json", new DateTimeOffset(2024, 5, 6, 7, 8, 9, TimeSpan.Zero));
            }

            SynthArchiveInfo info = SynthArchiveReader.Read(path);

            Assert.True(info.MetadataPresent);
            Assert.Null(info.FallbackTimestampUtc);
            Assert.Null(SynthArchiveReader.SelectTimestamp(info, null).TimestampUtc);
        }

        [Fact]
        public static void ContentMetadataSnapshot_SerializesTheFullSitePayload()
        {
            var playlist = new PlaylistItem
            {
                id = 479,
                name = "Playlist",
                auto_playlist_id = "favorites",
                num_maps = 12,
                gradientTop = "#112233",
                published = true,
            };

            ContentMetadataSnapshot snapshot = ContentMetadataSnapshot.FromContentItem(
                playlist,
                ContentType.Playlist,
                DateTime.UtcNow);

            Assert.Contains("\"auto_playlist_id\":\"favorites\"", snapshot.MetadataJson);
            Assert.Contains("\"num_maps\":12", snapshot.MetadataJson);
            Assert.Contains("\"gradientTop\":\"#112233\"", snapshot.MetadataJson);
        }

        [Fact]
        public void TimestampSelector_UsesDocumentedPrecedence()
        {
            var state = new TimestampState
            {
                SitePublishedAtUtc = new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc),
                SiteUpdatedAtUtc = new DateTime(2025, 2, 1, 0, 0, 0, DateTimeKind.Utc),
            };
            var archive = new ArchiveTimestampInfo
            {
                TimestampUtc = new DateTime(2025, 3, 1, 0, 0, 0, DateTimeKind.Utc),
                Source = TimestampSources.ArchiveFallbackLatest,
            };

            DateTime? selected = TimestampSelector.Select(
                state,
                synthDbTimestampUtc: new DateTime(2025, 5, 1, 0, 0, 0, DateTimeKind.Utc),
                archive: archive,
                contentId: 10);

            Assert.Equal(state.SitePublishedAtUtc, selected);
            Assert.Equal(TimestampSources.SitePublishedAt, state.DesiredTimestampSource);
        }

        [Fact]
        public void TimestampSelector_DoesNotUseArchiveFallbackWhenMetadataExists()
        {
            var state = new TimestampState();
            var archive = new ArchiveTimestampInfo
            {
                TimestampUtc = new DateTime(2025, 3, 1, 0, 0, 0, DateTimeKind.Utc),
                Source = TimestampSources.ArchiveFallbackLatest,
                MetadataPresent = true,
            };

            DateTime? selected = TimestampSelector.Select(state, archive: archive, contentId: 10);

            Assert.Null(selected);
            Assert.Equal(TimestampSources.IdFallback, state.DesiredTimestampSource);
        }

        [Fact]
        public void SynthArchiveReader_ValidatesMetadataTimestamp()
        {
            string path = CreateArchive(
                "{\"id\":42,\"hash\":\"hash-42\",\"uploaded_at\":\"2024-05-06T07:08:08Z\"}");
            SynthArchiveInfo info = SynthArchiveReader.Read(path);
            ArchiveTimestampInfo selected = SynthArchiveReader.SelectTimestamp(
                info,
                new DateTime(2024, 5, 6, 7, 8, 8, DateTimeKind.Utc));

            Assert.True(info.MetadataPresent);
            Assert.Equal(new DateTime(2024, 5, 6, 7, 8, 8, DateTimeKind.Utc), selected.TimestampUtc);
            Assert.True(selected.MatchesApiUploadedAt);
            Assert.Equal(TimestampSources.SynthriderzMetaUploadedAt, selected.Source);
        }

        [Fact]
        public void SynthArchiveReader_SelectsUnvalidatedMetadataWithoutApiUploadedAt()
        {
            string path = CreateArchive(
                "{\"id\":42,\"hash\":\"hash-42\",\"uploaded_at\":\"2024-05-06T07:08:08Z\"}");
            SynthArchiveInfo info = SynthArchiveReader.Read(path);
            ArchiveTimestampInfo selected = SynthArchiveReader.SelectTimestamp(info, null);

            Assert.Equal(new DateTime(2024, 5, 6, 7, 8, 8, DateTimeKind.Utc), selected.TimestampUtc);
            Assert.Equal(TimestampSources.SynthriderzMetaUploadedAt, selected.Source);
            Assert.Null(selected.MatchesApiUploadedAt);

            var state = new TimestampState();
            Assert.Equal(selected.TimestampUtc, TimestampSelector.Select(state, archive: selected));
            Assert.Equal(selected.TimestampUtc, state.ArchiveMetadataTimestampUtc);
            Assert.Null(state.ArchiveMetadataMatchesApiUploadedAt);
            Assert.Equal("uploaded_at", state.ArchiveMetadataField);
        }

        [Fact]
        public void SynthArchiveReader_RejectsMismatchedMetadataTimestamp()
        {
            string path = CreateArchive(
                "{\"id\":42,\"hash\":\"hash-42\",\"uploaded_at\":\"2024-05-06T07:08:08Z\"}");
            SynthArchiveInfo info = SynthArchiveReader.Read(path);
            ArchiveTimestampInfo selected = SynthArchiveReader.SelectTimestamp(
                info,
                new DateTime(2024, 5, 7, 7, 8, 8, DateTimeKind.Utc));

            Assert.False(selected.MatchesApiUploadedAt);
            Assert.Null(selected.TimestampUtc);
        }

        [Fact]
        public void SynthArchiveReader_UsesOtherFileDatesOnlyWhenMetadataIsAbsent()
        {
            string withMetadata = CreateArchive("{\"id\":42,\"hash\":\"hash-42\"}", withBeatmapDate: true);
            SynthArchiveInfo metadataInfo = SynthArchiveReader.Read(withMetadata);
            Assert.True(metadataInfo.MetadataPresent);
            Assert.Null(metadataInfo.FallbackTimestampUtc);

            string withoutMetadata = CreateArchive(null, withBeatmapDate: true);
            SynthArchiveInfo fallbackInfo = SynthArchiveReader.Read(withoutMetadata);
            Assert.False(fallbackInfo.MetadataPresent);
            Assert.NotNull(fallbackInfo.FallbackTimestampUtc);
        }

        [Fact]
        public void MapVersionHelper_ParsesAndBuildsVersionSuffixes()
        {
            Assert.Equal(3, MapVersionHelper.GetVersionNumber("42-v3-song.synth"));
            Assert.Equal(1, MapVersionHelper.GetVersionNumber("42-song.synth"));
            Assert.Equal("V3", MapVersionHelper.GetVersionTag("42-v3-song.synth"));
            Assert.Equal(
                "42-v4-song.synth",
                Path.GetFileName(MapVersionHelper.CreateVersionedFileName("42-v3-song.synth", 4)));
        }

        [Fact]
        public async Task SchemaV5_PersistsMetadataAndTimestampProvenance()
        {
            var logger = new TestLogger();
            string libraryPath = Path.Combine(_directory, "library.sqlite");
            string cachePath = Path.Combine(_directory, "api-cache.sqlite");
            var database = new LocalDatabase(logger, libraryPath, cachePath);
            DateTime uploaded = new(2024, 5, 6, 7, 8, 8, DateTimeKind.Utc);
            string mapPath = Path.Combine(_directory, "42-song.synth");
            var map = new MapMetadata(42, "hash-42", mapPath)
            {
                Timestamp = new TimestampState
                {
                    DesiredTimestampUtc = uploaded,
                    DesiredTimestampSource = TimestampSources.SynthriderzMetaUploadedAt,
                    SiteUploadedAtUtc = uploaded,
                    ArchiveMetadataPresent = true,
                    ArchiveMetadataTimestampUtc = uploaded,
                    ArchiveMetadataSource = TimestampSources.SynthriderzMetaUploadedAt,
                    ArchiveMetadataField = "uploaded_at",
                    State = TimestampStates.Applied,
                },
            };
            database.TryAddMap(map, logger);
            database.RecordContentMetadata(new ContentMetadataSnapshot
            {
                ContentKey = "map:42",
                ContentType = ContentType.Map,
                SiteId = 42,
                SiteVersion = 7,
                SiteHash = "hash-42",
                Published = true,
                Name = "Song",
                UploadedAtUtc = uploaded,
                FetchedAtUtc = uploaded,
                MetadataJson = "{\"id\":42,\"title\":\"Song\"}",
            });
            database.RecordMapVersion(new MapVersionRecord
            {
                VersionId = "map:42:hash-42:v3",
                ContentKey = "map:42",
                SiteId = 42,
                Hash = "hash-42",
                VersionNumber = 3,
                FilePath = mapPath,
                FileName = "42-song.synth",
                FolderState = ArchiveFolders.Active,
                IsActive = true,
                FirstSeenAtUtc = uploaded,
                LastSeenAtUtc = uploaded,
                StateChangedAtUtc = uploaded,
            }, "test");

            Assert.True(await database.Save(force: true), string.Join("; ", logger.ErrorMessages));

            var loaded = new LocalDatabase(logger, libraryPath, cachePath);
            Assert.True(await loaded.LoadExisting());
            Assert.Equal(StateSchema.CurrentVersion, loaded.SchemaVersion);
            MapMetadata loadedMap = Assert.Single(loaded.GetLocalMapsByIdCopy(42));
            Assert.Equal(TimestampSources.SynthriderzMetaUploadedAt, loadedMap.Timestamp!.DesiredTimestampSource);
            Assert.Equal(uploaded, loadedMap.Timestamp.ArchiveMetadataTimestampUtc);
            Assert.Equal("uploaded_at", loadedMap.Timestamp.ArchiveMetadataField);
            ContentMetadataSnapshot metadata = Assert.Single(loaded.GetContentMetadataCopy());
            Assert.Equal(7, metadata.SiteVersion);
            Assert.Equal(uploaded, metadata.UploadedAtUtc);
            Assert.Equal("{\"id\":42,\"title\":\"Song\"}", metadata.MetadataJson);
            MapVersionRecord version = Assert.Single(loaded.GetMapVersions("map:42"));
            Assert.Equal(3, version.VersionNumber);
            Assert.Single(loaded.GetMapVersionHistory(version.VersionId));
        }

        [Fact]
        public void TimestampSelector_PrefersOlderCdnTimestampOverArchive()
        {
            var state = new TimestampState
            {
                CdnLastModifiedUtc = new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            };
            var archive = new ArchiveTimestampInfo
            {
                TimestampUtc = new DateTime(2024, 2, 1, 0, 0, 0, DateTimeKind.Utc),
                Source = TimestampSources.SynthriderzMetaUploadedAt,
            };

            DateTime? selected = TimestampSelector.Select(state, archive: archive, contentId: 42);

            Assert.Equal(state.CdnLastModifiedUtc, selected);
            Assert.Equal(TimestampSources.CdnLastModified, state.DesiredTimestampSource);
        }

        [Fact]
        public void TimestampSelector_PrefersOlderArchiveTimestampOverCdn()
        {
            var state = new TimestampState
            {
                CdnLastModifiedUtc = new DateTime(2024, 2, 1, 0, 0, 0, DateTimeKind.Utc),
            };
            var archive = new ArchiveTimestampInfo
            {
                TimestampUtc = new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc),
                Source = TimestampSources.SynthriderzMetaUploadedAt,
            };

            DateTime? selected = TimestampSelector.Select(state, archive: archive, contentId: 42);

            Assert.Equal(archive.TimestampUtc, selected);
            Assert.Equal(TimestampSources.SynthriderzMetaUploadedAt, state.DesiredTimestampSource);
        }

        [Fact]
        public void TimestampSelector_PrefersTrackDataMtimeOverCdn()
        {
            var state = new TimestampState
            {
                CdnLastModifiedUtc = new DateTime(2024, 2, 1, 0, 0, 0, DateTimeKind.Utc),
            };
            var archive = new ArchiveTimestampInfo
            {
                TimestampUtc = new DateTime(2024, 2, 1, 0, 0, 0, DateTimeKind.Utc),
                Source = TimestampSources.CdnLastModified,
                TrackDataTimestampUtc = new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc),
                TrackDataEntry = "track.data.json",
            };

            DateTime? selected = TimestampSelector.Select(
                state,
                archive: archive,
                contentId: 42,
                preferCdnLastModified: true);

            Assert.Equal(archive.TrackDataTimestampUtc, selected);
            Assert.Equal(TimestampSources.ArchiveTrackDataMtime, state.DesiredTimestampSource);
            Assert.Equal(archive.TrackDataTimestampUtc, state.ArchiveTrackDataTimestampUtc);
        }

        [Fact]
        public void TimestampSelector_PrefersTrackDataMtimeOverArchiveMetadata()
        {
            var state = new TimestampState();
            var archive = new ArchiveTimestampInfo
            {
                TimestampUtc = new DateTime(2024, 2, 1, 0, 0, 0, DateTimeKind.Utc),
                MetadataTimestampUtc = new DateTime(2024, 2, 1, 0, 0, 0, DateTimeKind.Utc),
                Source = TimestampSources.SynthriderzMetaUploadedAt,
                MetadataPresent = true,
                TrackDataTimestampUtc = new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc),
                TrackDataEntry = "track.data.json",
            };

            DateTime? selected = TimestampSelector.Select(state, archive: archive, contentId: 42);

            Assert.Equal(archive.TrackDataTimestampUtc, selected);
            Assert.Equal(TimestampSources.ArchiveTrackDataMtime, state.DesiredTimestampSource);
        }

        [Fact]
        public void SynthArchiveReader_UsesNewestTrackDataEntryTimestamp()
        {
            string path = Path.Combine(_directory, "newest-track-data.synth");
            using (var archive = ZipFile.Open(path, ZipArchiveMode.Create))
            {
                AddDatedEntry(
                    archive,
                    "old/track.data.json",
                    new DateTimeOffset(2023, 1, 1, 0, 0, 0, TimeSpan.Zero));
                AddDatedEntry(
                    archive,
                    "new/track.data.json",
                    new DateTimeOffset(2024, 2, 3, 4, 5, 6, TimeSpan.Zero));
            }

            SynthArchiveInfo info = SynthArchiveReader.Read(path);

            Assert.Equal(
                new DateTime(2024, 2, 3, 4, 5, 6, DateTimeKind.Utc),
                info.TrackDataTimestampUtc);
            Assert.Equal("new/track.data.json", info.TrackDataEntry);
        }

        [Fact]
        public async Task CdnMetadata_IsPersistedInTheApiCache()
        {
            var logger = new TestLogger();
            string libraryPath = Path.Combine(_directory, "library.sqlite");
            string cachePath = Path.Combine(_directory, "api-cache.sqlite");
            var database = new LocalDatabase(logger, libraryPath, cachePath);
            var lastModified = new DateTimeOffset(2024, 7, 19, 14, 18, 8, TimeSpan.Zero);

            Assert.True(database.RecordCdnMetadata(
                ContentType.Map,
                42,
                lastModified,
                "etag-42",
                12345,
                "42-song.synth"));
            Assert.True(await database.Save(force: true), string.Join("; ", logger.ErrorMessages));

            var loaded = new LocalDatabase(logger, libraryPath, cachePath);
            Assert.True(await loaded.LoadExisting());
            ContentMetadataSnapshot metadata = Assert.Single(loaded.GetContentMetadataCopy());
            Assert.Equal(lastModified.UtcDateTime, metadata.CdnLastModifiedUtc);
            Assert.Equal(lastModified.UtcDateTime, metadata.CdnNewestLastModifiedUtc);
            Assert.Equal("etag-42", metadata.CdnETag);
            Assert.Equal(12345, metadata.CdnSize);
            Assert.Equal("42-song.synth", metadata.CdnFileName);
        }

        [Fact]
        public async Task CdnMetadata_KeepsTheNewestFileDetailsWhenListedOutOfOrder()
        {
            var logger = new TestLogger();
            string libraryPath = Path.Combine(_directory, "library.sqlite");
            string cachePath = Path.Combine(_directory, "api-cache.sqlite");
            var database = new LocalDatabase(logger, libraryPath, cachePath);
            DateTimeOffset newest = new(2025, 3, 19, 22, 34, 33, TimeSpan.Zero);
            DateTimeOffset oldest = new(2025, 3, 18, 18, 42, 26, TimeSpan.Zero);
            DateTimeOffset draft = new(2025, 3, 19, 22, 32, 59, TimeSpan.Zero);

            database.RecordCdnMetadata(
                ContentType.Map, 9675, newest, "etag-published", 8033889,
                "9675-Jinlinji-ZaxasawaQa.synth");
            database.RecordCdnMetadata(
                ContentType.Map, 9675, oldest, "etag-stray", 6134427,
                "9675-v2-The-Baseballs-Umbrella-Single-Edit-Picoiva.synth");
            database.RecordCdnMetadata(
                ContentType.Map, 9675, draft, "etag-draft", 8034207,
                "DRAFT-9675-v1-Jinlinji-ZaxasawaQa.synth");

            ContentMetadataSnapshot metadata = Assert.Single(database.GetContentMetadataCopy());
            Assert.Equal(oldest.UtcDateTime, metadata.CdnLastModifiedUtc);
            Assert.Equal(newest.UtcDateTime, metadata.CdnNewestLastModifiedUtc);
            Assert.Equal("etag-published", metadata.CdnETag);
            Assert.Equal(8033889, metadata.CdnSize);
            Assert.Equal("9675-Jinlinji-ZaxasawaQa.synth", metadata.CdnFileName);
        }

        [Fact]
        public void SynthArchiveReader_ParsesBeatmapBinAndUtf16Json()
        {
            string path = Path.Combine(_directory, "beatmap-bin.synth");
            CreateBeatmapBinArchive(path, includeSynthriderzMetadata: false);

            SynthArchiveInfo info = SynthArchiveReader.Read(path);
            DateTime expected = new(2023, 7, 6, 15, 20, 40, DateTimeKind.Utc);
            Assert.NotNull(info.BeatmapMetadata);
            Assert.Equal("Ding Dong", info.BeatmapMetadata.Name);
            Assert.Equal(expected, info.BeatmapMetadata.ModifiedTimeUtc);
            Assert.Equal(expected, info.BeatmapMetadata.DateUtc);
            Assert.Equal("ModifiedTime", info.BeatmapMetadata.DateField);
            SynthArchiveEntryInfo trackEntry = Assert.Single(
                info.Entries,
                entry => entry.Name == "track.data.json");
            Assert.True(trackEntry.Readable);
            Assert.True(trackEntry.JsonDateUtc == null);
            DateTime trackDataTimestamp = new(2023, 7, 7, 0, 0, 0, DateTimeKind.Utc);
            Assert.Equal(trackDataTimestamp, info.TrackDataTimestampUtc);
            Assert.Equal("track.data.json", info.TrackDataEntry);

            Assert.False(info.MetadataPresent);
            ArchiveTimestampInfo selected = SynthArchiveReader.SelectTimestamp(info, null);
            Assert.Equal(expected, selected.TimestampUtc);
            Assert.Equal(TimestampSources.ArchiveFallbackLatest, selected.Source);
            Assert.Equal("ModifiedTime", selected.Field);
            Assert.Equal("beatmap.meta.bin", selected.Entry);

            var state = new TimestampState();
            Assert.Equal(trackDataTimestamp, TimestampSelector.Select(state, archive: selected));
            Assert.Equal(TimestampSources.ArchiveTrackDataMtime, state.DesiredTimestampSource);

            string withMetadataPath = Path.Combine(_directory, "beatmap-bin-metadata.synth");
            CreateBeatmapBinArchive(withMetadataPath, includeSynthriderzMetadata: true);
            SynthArchiveInfo withMetadata = SynthArchiveReader.Read(withMetadataPath);
            Assert.True(withMetadata.MetadataPresent);
            Assert.Null(withMetadata.MetadataTimestampUtc);
            Assert.Null(withMetadata.FallbackTimestampUtc);
            Assert.Null(SynthArchiveReader.SelectTimestamp(withMetadata, null).TimestampUtc);
        }

        private static void CreateBeatmapBinArchive(string path, bool includeSynthriderzMetadata)
        {
            using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
            ZipArchiveEntry beatmap = archive.CreateEntry("beatmap.meta.bin");
            using (var writer = new StreamWriter(beatmap.Open(), new UTF8Encoding(false)))
            {
                writer.Write("{\"Name\":\"Ding Dong\",\"ModifiedTime\":1688656840}");
            }

            if (includeSynthriderzMetadata)
            {
                ZipArchiveEntry metadata = archive.CreateEntry("synthriderz.meta.json");
                using var writer = new StreamWriter(metadata.Open(), new UTF8Encoding(false));
                writer.Write("{\"id\":42,\"hash\":\"hash-42\"}");
            }

            ZipArchiveEntry track = archive.CreateEntry("track.data.json");
            track.LastWriteTime = new DateTimeOffset(2023, 7, 7, 0, 0, 0, TimeSpan.Zero);
            using var stream = track.Open();
            byte[] preamble = Encoding.Unicode.GetPreamble();
            byte[] payload = Encoding.Unicode.GetBytes("{\"name\":\"Ding Dong\"}");
            stream.Write(preamble);
            stream.Write(payload);
        }

        [Fact]
        public void SynthArchiveReader_DecryptsMetadataWithRuntimePassword()
        {
            string path = Path.Combine(_directory, "encrypted.synth");
            using (var file = File.Create(path))
            using (var zip = new SharpZip.ZipOutputStream(file))
            {
                zip.Password = "fixture-password";
                var entry = new SharpZip.ZipEntry("synthriderz.meta.json");
                zip.PutNextEntry(entry);
                byte[] payload = System.Text.Encoding.UTF8.GetBytes(
                    "{\"id\":42,\"hash\":\"hash-42\",\"uploaded_at\":\"2026-12-14T01:00:00Z\"}");
                zip.Write(payload, 0, payload.Length);
                zip.CloseEntry();
            }

            SynthArchiveInfo locked = SynthArchiveReader.Read(path);
            Assert.True(locked.MetadataPresent);
            Assert.True(locked.MetadataEncrypted);
            Assert.Null(locked.MetadataTimestampUtc);

            SynthArchiveInfo opened = SynthArchiveReader.Read(path, "fixture-password");
            Assert.True(opened.PasswordSupplied);
            Assert.False(opened.MetadataEncrypted);
            Assert.NotNull(opened.MetadataTimestampUtc);
            Assert.Contains(opened.Entries, entry => entry.EncryptionMethod == "ZipCrypto");
        }

        [Fact]
        public void SynthPasswordOptions_TrimsFileAndRejectsTwoSources()
        {
            string path = Path.Combine(_directory, "password.txt");
            File.WriteAllText(path, "fixture-password\r\n");
            try
            {
                Assert.True(SynthPasswordOptions.TryExtract(
                    new[] { "--synth-password-file", path, "map:42" },
                    out string[] remaining,
                    out string? error));
                Assert.Null(error);
                Assert.Equal(new[] { "map:42" }, remaining);
                Assert.Equal("fixture-password", SynthPasswordStore.Current);

                Assert.False(SynthPasswordOptions.TryExtract(
                    new[] { "--synth-password", "one", "--synth-password-file", path },
                    out _,
                    out string? bothError));
                Assert.NotNull(bothError);
            }
            finally
            {
                SynthPasswordStore.Reset();
            }
        }

        [Theory]
        [InlineData(true, MapArchiveState.Active, ArchiveFolders.OldDrafts, true)]
        [InlineData(false, MapArchiveState.Removed, ArchiveFolders.Removed, false)]
        [InlineData(false, MapArchiveState.Unpublished, ArchiveFolders.Unpublished, false)]
        [InlineData(false, MapArchiveState.NeverOnSite, ArchiveFolders.Private, false)]
        [InlineData(false, MapArchiveState.Superseded, ArchiveFolders.OldVersions, true)]
        [InlineData(false, MapArchiveState.Unconfirmed, ArchiveFolders.Active, false)]
        public void MapArchiveClassifier_ReturnsOneDestination(
            bool isDraft,
            MapArchiveState state,
            string expectedFolder,
            bool expectedMoveOnly)
        {
            ArchiveDestination destination = MapArchiveClassifier.Classify(isDraft, state);

            Assert.Equal(expectedFolder, destination.Folder);
            Assert.Equal(expectedMoveOnly, destination.MoveOnly);
        }

        [Fact]
        public async Task ArchiveSummary_DeletesSynthDbRowsForSupersededVersions()
        {
            string synthRoot = Path.Combine(_directory, "SynthRidersUC");
            string customSongs = Path.Combine(synthRoot, "CustomSongs");
            Directory.CreateDirectory(customSongs);
            string first = CreateArchive("{\"id\":42,\"hash\":\"hash-42\"}");
            using (var archive = ZipFile.Open(first, ZipArchiveMode.Update))
            {
                ZipArchiveEntry entry = archive.CreateEntry("version.txt");
                using var writer = new StreamWriter(entry.Open());
                writer.Write("v1");
            }
            string second = CreateArchive("{\"id\":42,\"hash\":\"hash-42\"}");
            using (var archive = ZipFile.Open(second, ZipArchiveMode.Update))
            {
                ZipArchiveEntry entry = archive.CreateEntry("version.txt");
                using var writer = new StreamWriter(entry.Open());
                writer.Write("v2");
            }
            File.Move(first, Path.Combine(customSongs, "42-v1-song.synth"));
            File.Move(second, Path.Combine(customSongs, "42-v2-song.synth"));

            string originalOverride = FileUtils.OverrideSynthCustomContentDir;
            try
            {
                FileUtils.OverrideSynthCustomContentDir = synthRoot;
                using (var connection = new SQLiteConnection(FileUtils.SynthDBPath))
                {
                    connection.Execute(
                        "CREATE TABLE TracksCache (" +
                        "id INTEGER PRIMARY KEY, file_name TEXT, leaderboard_hash TEXT, song_name TEXT)");
                    connection.Execute(
                        "INSERT INTO TracksCache (id, file_name, leaderboard_hash, song_name) VALUES (1, ?, ?, 'Song')",
                        "42-v1-song.synth",
                        "hash-42");
                }

                await SynthRiderzManager.Downloads.ArchiveSummary.Print(
                    customSongs,
                    new LocalDatabase(new TestLogger()),
                    dryRun: false,
                    verbose: false,
                    logHandler: new TestLogger());

                using var verification = new SQLiteConnection(FileUtils.SynthDBPath, SQLiteOpenFlags.ReadOnly);
                Assert.Equal(
                    0,
                    verification.ExecuteScalar<int>(
                        "SELECT COUNT(*) FROM TracksCache WHERE file_name = '42-v1-song.synth'"));
                Assert.True(File.Exists(Path.Combine(customSongs, "OLD_VERSIONS", "42-v1-song.synth")));
            }
            finally
            {
                FileUtils.OverrideSynthCustomContentDir = originalOverride;
            }
        }

        [Fact]
        public async Task ArchiveSummary_KeepsLatestPublishedAndNewerDraftInCustomSongs()
        {
            string synthRoot = Path.Combine(_directory, "SynthRidersUC");
            string customSongs = Path.Combine(synthRoot, "CustomSongs");
            Directory.CreateDirectory(customSongs);
            string publishedV1 = Path.Combine(customSongs, "42-v1-song.synth");
            string publishedV2 = Path.Combine(customSongs, "42-v2-song.synth");
            string draftV10 = Path.Combine(customSongs, "DRAFT-42-v10-song.synth");
            string draftV11 = Path.Combine(customSongs, "DRAFT-42-v11-song.synth");
            File.Move(CreateArchive("{\"id\":42,\"hash\":\"hash-42-v1\"}"), publishedV1);
            File.Move(CreateArchive("{\"id\":42,\"hash\":\"hash-42-v2\"}"), publishedV2);
            File.Move(CreateArchive("{\"id\":42,\"hash\":\"hash-42-d10\"}"), draftV10);
            File.Move(CreateArchive("{\"id\":42,\"hash\":\"hash-42-d11\"}"), draftV11);
            File.SetLastWriteTimeUtc(publishedV1, new DateTime(2023, 1, 1, 0, 0, 0, DateTimeKind.Utc));
            File.SetLastWriteTimeUtc(publishedV2, new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc));
            File.SetLastWriteTimeUtc(draftV10, new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc));
            File.SetLastWriteTimeUtc(draftV11, new DateTime(2024, 6, 1, 0, 0, 0, DateTimeKind.Utc));

            string originalOverride = FileUtils.OverrideSynthCustomContentDir;
            try
            {
                FileUtils.OverrideSynthCustomContentDir = synthRoot;
                await SynthRiderzManager.Downloads.ArchiveSummary.Print(
                    customSongs,
                    new LocalDatabase(new TestLogger()),
                    dryRun: false,
                    verbose: false,
                    logHandler: new TestLogger());

                Assert.True(File.Exists(publishedV2));
                Assert.True(File.Exists(draftV11));
                Assert.True(File.Exists(Path.Combine(
                    customSongs, ArchiveFolders.OldVersions, "42-v1-song.synth")));
                Assert.True(File.Exists(Path.Combine(
                    customSongs, ArchiveFolders.OldDrafts, "DRAFT-42-v10-song.synth")));
            }
            finally
            {
                FileUtils.OverrideSynthCustomContentDir = originalOverride;
            }
        }

        [Fact]
        public async Task ArchiveSummary_ArchivesAllDraftsWhenPublishedVersionIsNewer()
        {
            string synthRoot = Path.Combine(_directory, "SynthRidersUC");
            string customSongs = Path.Combine(synthRoot, "CustomSongs");
            Directory.CreateDirectory(customSongs);
            string published = Path.Combine(customSongs, "42-v3-song.synth");
            string draft = Path.Combine(customSongs, "DRAFT-42-v11-song.synth");
            File.Move(CreateArchive("{\"id\":42,\"hash\":\"hash-42-v3\"}"), published);
            File.Move(CreateArchive("{\"id\":42,\"hash\":\"hash-42-d11\"}"), draft);
            File.SetLastWriteTimeUtc(published, new DateTime(2024, 6, 1, 0, 0, 0, DateTimeKind.Utc));
            File.SetLastWriteTimeUtc(draft, new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc));

            string originalOverride = FileUtils.OverrideSynthCustomContentDir;
            try
            {
                FileUtils.OverrideSynthCustomContentDir = synthRoot;
                await SynthRiderzManager.Downloads.ArchiveSummary.Print(
                    customSongs,
                    new LocalDatabase(new TestLogger()),
                    dryRun: false,
                    verbose: false,
                    logHandler: new TestLogger());

                Assert.True(File.Exists(published));
                Assert.False(File.Exists(draft));
                Assert.True(File.Exists(Path.Combine(
                    customSongs, ArchiveFolders.OldDrafts, "DRAFT-42-v11-song.synth")));
            }
            finally
            {
                FileUtils.OverrideSynthCustomContentDir = originalOverride;
            }
        }

        [Fact]
        public void ArchiveSummary_ScansBothCopyOnlyBackupFolders()
        {
            string customSongs = Path.Combine(_directory, "CustomSongs");
            string unpublished = Path.Combine(customSongs, ArchiveFolders.Unpublished);
            string privateFolder = Path.Combine(customSongs, ArchiveFolders.Private);
            Directory.CreateDirectory(unpublished);
            Directory.CreateDirectory(privateFolder);
            File.Move(
                CreateArchive("{\"id\":1,\"hash\":\"hash-1\"}"),
                Path.Combine(unpublished, "1-song.synth"));
            File.Move(
                CreateArchive("{\"id\":2,\"hash\":\"hash-2\"}"),
                Path.Combine(privateFolder, "2-song.synth"));

            var backups = SynthRiderzManager.Downloads.ArchiveSummary.GetBackupMaps(customSongs);

            Assert.Equal(new[] { 1, 2 }, backups.Select(map => map.id).OrderBy(id => id));
        }

        [Fact]
        public void ArchiveCopyManager_CopiesAndReclassifiesOneBackup()
        {
            string customSongs = Path.Combine(_directory, "CustomSongs");
            Directory.CreateDirectory(customSongs);
            string active = Path.Combine(customSongs, "42-song.synth");
            File.WriteAllText(active, "active");
            var logger = new TestLogger();
            var manager = new ArchiveCopyManager(customSongs, logger);

            manager.Reconcile(new[]
            {
                new ArchiveCopyRequest(
                    42,
                    active,
                    MapArchiveClassifier.Classify(false, MapArchiveState.Unpublished)),
            });
            Assert.True(File.Exists(Path.Combine(customSongs, ArchiveFolders.Unpublished, "42-song.synth")));

            manager.Purge = true;

            manager.Reconcile(new[]
            {
                new ArchiveCopyRequest(
                    42,
                    active,
                    MapArchiveClassifier.Classify(false, MapArchiveState.NeverOnSite)),
            });
            Assert.False(File.Exists(Path.Combine(customSongs, ArchiveFolders.Unpublished, "42-song.synth")));
            Assert.True(File.Exists(Path.Combine(customSongs, ArchiveFolders.Private, "42-song.synth")));

            manager.Reconcile(new[]
            {
                new ArchiveCopyRequest(42, active, ArchiveDestination.None),
            });
            Assert.False(File.Exists(Path.Combine(customSongs, ArchiveFolders.Private, "42-song.synth")));
        }

        [Fact]
        public void ArchiveCopyManager_KeepsBackupsUnlessPurgeIsRequested()
        {
            string customSongs = Path.Combine(_directory, "CustomSongs");
            Directory.CreateDirectory(customSongs);
            string active = Path.Combine(customSongs, "42-song.synth");
            File.WriteAllText(active, "active");
            var logger = new TestLogger();
            var manager = new ArchiveCopyManager(customSongs, logger);

            manager.Reconcile(new[]
            {
                new ArchiveCopyRequest(
                    42,
                    active,
                    MapArchiveClassifier.Classify(false, MapArchiveState.Unpublished)),
            });
            string copy = Path.Combine(customSongs, ArchiveFolders.Unpublished, "42-song.synth");
            Assert.True(File.Exists(copy));

            manager.Reconcile(new[]
            {
                new ArchiveCopyRequest(42, active, ArchiveDestination.None),
            });

            Assert.True(File.Exists(copy));
            string relativeCopy = Path.Combine("CustomSongs", ArchiveFolders.Unpublished, "42-song.synth");
            Assert.Contains(
                logger.DebugMessages,
                message => message.Contains("Keeping backup copy for beatmap 42 at") &&
                    message.Contains(relativeCopy) &&
                    message.Contains("No archive destination"));
        }

        [Fact]
        public void ArchiveCopyManager_ReportsWhyAnUnpublishedDuplicateIsKept()
        {
            string customSongs = Path.Combine(_directory, "CustomSongs");
            string copy = Path.Combine(customSongs, ArchiveFolders.Unpublished, "10114-song.synth");
            Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
            File.WriteAllText(copy, "backup");
            var logger = new TestLogger();
            var manager = new ArchiveCopyManager(customSongs, logger);

            manager.Reconcile(new[]
            {
                new ArchiveCopyRequest(10114, "", ArchiveDestination.DuplicateOfPublished),
            });

            Assert.True(File.Exists(copy));
            Assert.Contains(
                logger.DebugMessages,
                message => message.Contains("Keeping backup copy for beatmap 10114 at") &&
                    message.Contains(Path.Combine("CustomSongs", ArchiveFolders.Unpublished, "10114-song.synth")) &&
                    message.Contains("matches a published beatmap"));
        }

        [Fact]
        public void ArchiveCopyManager_RecordsCopyVersionWithoutActiveFlag()
        {
            string customSongs = Path.Combine(_directory, "CustomSongs");
            Directory.CreateDirectory(customSongs);
            string active = Path.Combine(customSongs, "42-song.synth");
            File.WriteAllText(active, "active");
            var database = new LocalDatabase(new TestLogger());
            var manager = new ArchiveCopyManager(customSongs, new TestLogger(), database);

            manager.Reconcile(new[]
            {
                new ArchiveCopyRequest(
                    42,
                    active,
                    MapArchiveClassifier.Classify(false, MapArchiveState.Unpublished),
                    "hash-42"),
            });

            MapVersionRecord version = Assert.Single(database.GetMapVersions("map:42"));
            Assert.Equal(ArchiveFolders.Unpublished, version.FolderState);
            Assert.False(version.IsActive);
            Assert.Equal("42-song.synth", version.FileName);
        }

        [Fact]
        public void ArchiveCopyManager_MarksReclassifiedCopyDeleted()
        {
            string customSongs = Path.Combine(_directory, "CustomSongs");
            Directory.CreateDirectory(customSongs);
            string active = Path.Combine(customSongs, "42-song.synth");
            File.WriteAllText(active, "active");
            var database = new LocalDatabase(new TestLogger());
            var manager = new ArchiveCopyManager(customSongs, new TestLogger(), database)
            {
                Purge = true,
            };

            manager.Reconcile(new[]
            {
                new ArchiveCopyRequest(
                    42,
                    active,
                    MapArchiveClassifier.Classify(false, MapArchiveState.Unpublished),
                    "hash-42"),
            });
            manager.Reconcile(new[]
            {
                new ArchiveCopyRequest(
                    42,
                    active,
                    MapArchiveClassifier.Classify(false, MapArchiveState.NeverOnSite),
                    "hash-42"),
            });

            List<MapVersionRecord> versions = database.GetMapVersions("map:42");
            Assert.Contains(versions, version =>
                version.FolderState == ArchiveFolders.Deleted &&
                version.FileName == "42-song.synth");
            Assert.Contains(versions, version =>
                version.FolderState == ArchiveFolders.Private &&
                version.FileName == "42-song.synth");
            Assert.DoesNotContain(versions, version =>
                version.FolderState == ArchiveFolders.Unpublished);
        }

        [Fact]
        public void ArchiveCopyManager_DryRunDoesNotTouchFiles()
        {
            string customSongs = Path.Combine(_directory, "CustomSongs");
            Directory.CreateDirectory(customSongs);
            string active = Path.Combine(customSongs, "42-song.synth");
            File.WriteAllText(active, "active");
            var manager = new ArchiveCopyManager(customSongs, new TestLogger()) { DryRun = true };

            manager.Reconcile(new[]
            {
                new ArchiveCopyRequest(
                    42,
                    active,
                    MapArchiveClassifier.Classify(false, MapArchiveState.Unpublished)),
            });

            Assert.False(Directory.Exists(Path.Combine(customSongs, ArchiveFolders.Unpublished)));
        }

        [Fact]
        public void ArchiveCopyManager_CopiesRemovedAndSkipsMoveOnlyDestinations()
        {
            string customSongs = Path.Combine(_directory, "CustomSongs");
            Directory.CreateDirectory(customSongs);
            string active = Path.Combine(customSongs, "DRAFT-42-v1-song.synth");
            File.WriteAllText(active, "active");
            var manager = new ArchiveCopyManager(customSongs, new TestLogger());

            manager.Reconcile(new[]
            {
                new ArchiveCopyRequest(
                    42,
                    active,
                    MapArchiveClassifier.Classify(true, MapArchiveState.Active)),
                new ArchiveCopyRequest(
                    42,
                    active,
                    MapArchiveClassifier.Classify(false, MapArchiveState.Removed)),
            });

            Assert.False(Directory.Exists(Path.Combine(customSongs, ArchiveFolders.OldDrafts)));
            Assert.True(Directory.Exists(Path.Combine(customSongs, ArchiveFolders.Removed)));
        }



        [Fact]
        public void SynthArchiveReader_PicksTheNewestOtherDateAcrossJsonAndBin()
        {
            string path = Path.Combine(_directory, "removed-newest-other.synth");
            using (var archive = ZipFile.Open(path, ZipArchiveMode.Create))
            {
                ZipArchiveEntry metadata = archive.CreateEntry("synthriderz.meta.json");
                using (var writer = new StreamWriter(metadata.Open()))
                {
                    writer.Write(
                        "{\"id\":42,\"hash\":\"hash-42\",\"uploaded_at\":\"2020-01-01T00:00:00Z\"}");
                }
                ZipArchiveEntry beatmap = archive.CreateEntry("beatmap.meta.json");
                using (var writer = new StreamWriter(beatmap.Open()))
                {
                    writer.Write("{\"ModifiedTime\":\"2023-01-01T00:00:00Z\"}");
                }
                ZipArchiveEntry extra = archive.CreateEntry("extra.bin");
                using (var writer = new StreamWriter(extra.Open()))
                {
                    writer.Write("{\"date\":\"2024-02-03T04:05:06Z\"}");
                }
            }

            SynthArchiveInfo info = SynthArchiveReader.Read(path);
            ArchiveTimestampInfo selected = SynthArchiveReader.SelectTimestamp(
                info,
                null,
                removedFromSite: true);

            Assert.True(selected.MetadataRejected);
            Assert.Equal(new DateTime(2024, 2, 3, 4, 5, 6, DateTimeKind.Utc), selected.TimestampUtc);
            Assert.Equal("extra.bin", selected.Entry);
            Assert.Equal(TimestampSources.ArchiveFallbackLatest, selected.Source);
        }

        [Fact]
        public void SynthArchiveReader_RejectsWildlyWrongMetadataForRemovedMaps()
        {
            string path = Path.Combine(_directory, "removed-mismatch.synth");
            using (var archive = ZipFile.Open(path, ZipArchiveMode.Create))
            {
                ZipArchiveEntry metadata = archive.CreateEntry("synthriderz.meta.json");
                using (var writer = new StreamWriter(metadata.Open()))
                {
                    writer.Write(
                        "{\"id\":42,\"hash\":\"hash-42\",\"uploaded_at\":\"2023-01-01T00:00:00Z\"}");
                }
                ZipArchiveEntry beatmap = archive.CreateEntry("beatmap.meta.json");
                using (var writer = new StreamWriter(beatmap.Open()))
                {
                    writer.Write("{\"ModifiedTime\":\"2024-05-06T07:08:08Z\"}");
                }
            }

            SynthArchiveInfo info = SynthArchiveReader.Read(path);
            ArchiveTimestampInfo selected = SynthArchiveReader.SelectTimestamp(
                info,
                null,
                removedFromSite: true);

            Assert.True(selected.MetadataRejected);
            Assert.Equal(new DateTime(2024, 5, 6, 7, 8, 8, DateTimeKind.Utc), selected.TimestampUtc);
            Assert.Equal(TimestampSources.ArchiveFallbackLatest, selected.Source);
            Assert.Equal("beatmap.meta.json", selected.Entry);
        }

        [Fact]
        public void SynthArchiveReader_KeepsCloseMetadataForRemovedMaps()
        {
            string path = Path.Combine(_directory, "removed-close.synth");
            using (var archive = ZipFile.Open(path, ZipArchiveMode.Create))
            {
                ZipArchiveEntry metadata = archive.CreateEntry("synthriderz.meta.json");
                using (var writer = new StreamWriter(metadata.Open()))
                {
                    writer.Write(
                        "{\"id\":42,\"hash\":\"hash-42\",\"uploaded_at\":\"2024-05-06T07:08:08Z\"}");
                }
                ZipArchiveEntry beatmap = archive.CreateEntry("beatmap.meta.json");
                using (var writer = new StreamWriter(beatmap.Open()))
                {
                    writer.Write("{\"ModifiedTime\":\"2024-05-06T08:08:08Z\"}");
                }
            }

            SynthArchiveInfo info = SynthArchiveReader.Read(path);
            ArchiveTimestampInfo selected = SynthArchiveReader.SelectTimestamp(
                info,
                null,
                removedFromSite: true);

            Assert.False(selected.MetadataRejected);
            Assert.Equal(new DateTime(2024, 5, 6, 7, 8, 8, DateTimeKind.Utc), selected.TimestampUtc);
            Assert.Equal(TimestampSources.SynthriderzMetaUploadedAt, selected.Source);
        }

        [Fact]
        public void TimestampSelector_UsesRejectedArchiveTimestamp()
        {
            var state = new TimestampState();
            var archive = new ArchiveTimestampInfo
            {
                TimestampUtc = new DateTime(2024, 5, 6, 7, 8, 8, DateTimeKind.Utc),
                Source = TimestampSources.ArchiveFallbackLatest,
                MetadataPresent = true,
                MetadataRejected = true,
                Entry = "beatmap.meta.json",
            };

            DateTime? selected = TimestampSelector.Select(
                state,
                archive: archive,
                contentId: 42);

            Assert.Equal(archive.TimestampUtc, selected);
            Assert.Equal(TimestampSources.ArchiveFallbackLatest, state.DesiredTimestampSource);
            Assert.True(state.ArchiveMetadataRejected);
        }

        private static void AddDatedEntry(ZipArchive archive, string name, DateTimeOffset date)
        {
            ZipArchiveEntry entry = archive.CreateEntry(name);
            entry.LastWriteTime = date;
            using var writer = new StreamWriter(entry.Open());
            writer.Write("{}");
        }

        private string CreateArchive(string? metadataJson, bool withBeatmapDate = false)
        {
            string path = Path.Combine(_directory, Guid.NewGuid().ToString("N") + ".synth");
            using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
            if (metadataJson != null)
            {
                ZipArchiveEntry metadata = archive.CreateEntry("synthriderz.meta.json");
                using var writer = new StreamWriter(metadata.Open());
                writer.Write(metadataJson);
            }
            if (withBeatmapDate)
            {
                ZipArchiveEntry beatmap = archive.CreateEntry("beatmap.meta.json");
                beatmap.LastWriteTime = new DateTimeOffset(2024, 5, 6, 7, 8, 8, TimeSpan.Zero);
                using var writer = new StreamWriter(beatmap.Open());
                writer.Write("{}");
            }
            return path;
        }
    }
}
