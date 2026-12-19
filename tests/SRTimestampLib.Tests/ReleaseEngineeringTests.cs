using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using SRTimestampLib.Models;
using Xunit;
using SharpZip = ICSharpCode.SharpZipLib.Zip;

namespace SRTimestampLib.Tests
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
                localMappingUtc: new DateTime(2025, 4, 1, 0, 0, 0, DateTimeKind.Utc),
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
        public async Task SchemaV4_PersistsMetadataAndTimestampProvenance()
        {
            var logger = new TestLogger();
            string libraryPath = Path.Combine(_directory, "library.sqlite");
            string cachePath = Path.Combine(_directory, "api-cache.sqlite");
            var database = new LocalDatabase(logger, libraryPath, cachePath);
            DateTime uploaded = new(2024, 5, 6, 7, 8, 8, DateTimeKind.Utc);
            string mapPath = Path.Combine(_directory, "42-song.synth");
            var map = new MapZMetadata(42, "hash-42", mapPath)
            {
                Timestamp = new TimestampState
                {
                    DesiredTimestampUtc = uploaded,
                    DesiredTimestampSource = TimestampSources.SynthriderzMetaUploadedAt,
                    SiteUploadedAtUtc = uploaded,
                    ArchiveMetadataPresent = true,
                    ArchiveMetadataTimestampUtc = uploaded,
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
            MapZMetadata loadedMap = Assert.Single(loaded.GetLocalMapsByIdCopy(42));
            Assert.Equal(TimestampSources.SynthriderzMetaUploadedAt, loadedMap.Timestamp!.DesiredTimestampSource);
            Assert.Equal(uploaded, loadedMap.Timestamp.ArchiveMetadataTimestampUtc);
            ContentMetadataSnapshot metadata = Assert.Single(loaded.GetContentMetadataCopy());
            Assert.Equal(7, metadata.SiteVersion);
            Assert.Equal(uploaded, metadata.UploadedAtUtc);
            MapVersionRecord version = Assert.Single(loaded.GetMapVersions("map:42"));
            Assert.Equal(3, version.VersionNumber);
            Assert.Single(loaded.GetMapVersionHistory(version.VersionId));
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

            Assert.False(info.MetadataPresent);
            ArchiveTimestampInfo selected = SynthArchiveReader.SelectTimestamp(info, null);
            Assert.Equal(expected, selected.TimestampUtc);
            Assert.Equal(TimestampSources.ArchiveFallbackLatest, selected.Source);
            Assert.Equal("ModifiedTime", selected.Field);
            Assert.Equal("beatmap.meta.bin", selected.Entry);

            var state = new TimestampState();
            Assert.Equal(expected, TimestampSelector.Select(state, archive: selected));
            Assert.Equal(TimestampSources.ArchiveFallbackLatest, state.DesiredTimestampSource);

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
        [InlineData(false, MapArchiveState.Removed, ArchiveFolders.Removed, true)]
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

            var backups = SRDownloadAll.ArchiveSummary.GetBackupMaps(customSongs);

            Assert.Equal(new[] { 1, 2 }, backups.Select(map => map.id).OrderBy(id => id));
        }

        [Fact]
        public void ArchiveCopyManager_CopiesAndReclassifiesOneBackup()
        {
            string customSongs = Path.Combine(_directory, "CustomSongs");
            Directory.CreateDirectory(customSongs);
            string active = Path.Combine(customSongs, "42-song.synth");
            File.WriteAllText(active, "active");
            var manager = new ArchiveCopyManager(customSongs, new TestLogger());

            manager.Reconcile(new[]
            {
                new ArchiveCopyRequest(
                    42,
                    active,
                    MapArchiveClassifier.Classify(false, MapArchiveState.Unpublished)),
            });
            Assert.True(File.Exists(Path.Combine(customSongs, ArchiveFolders.Unpublished, "42-song.synth")));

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
            var manager = new ArchiveCopyManager(customSongs, new TestLogger(), database);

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
        public void ArchiveCopyManager_DoesNotCopyDraftsOrMoveOnlyDestinations()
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
            Assert.False(Directory.Exists(Path.Combine(customSongs, ArchiveFolders.Removed)));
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
