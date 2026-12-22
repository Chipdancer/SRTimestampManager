using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using SQLite;
using SynthRiderzManager.Core;
using SynthRiderzManager.Core.Models;
using Xunit;

namespace SynthRiderzManager.Tests
{
    [Collection("FileUtils")]
    public sealed class SynthDbMetadataReviewTests : IDisposable
    {
        private readonly string _directory;
        private readonly string _persistentDirectory;
        private readonly string _synthRoot;
        private readonly string _songsDirectory;
        private readonly string _stagesDirectory;
        private readonly string _originalContentDirectory = FileUtils.OverrideSynthCustomContentDir;
        private readonly string _originalPersistentDirectory = FileUtils.OverridePersistentFolder;
        private readonly TestLogger _logger = new();

        public SynthDbMetadataReviewTests()
        {
            _directory = Path.Combine(Path.GetTempPath(), "srtimestamp-metadata-" + Guid.NewGuid().ToString("N"));
            _persistentDirectory = Path.Combine(_directory, "persistent");
            _synthRoot = Path.Combine(_directory, "SynthRidersUC");
            _songsDirectory = Path.Combine(_synthRoot, "CustomSongs");
            _stagesDirectory = Path.Combine(_synthRoot, "CustomStages");
            Directory.CreateDirectory(_songsDirectory);
            Directory.CreateDirectory(_stagesDirectory);
            Directory.CreateDirectory(_persistentDirectory);
            FileUtils.OverrideSynthCustomContentDir = _synthRoot;
            FileUtils.OverridePersistentFolder = _persistentDirectory;
        }

        public void Dispose()
        {
            FileUtils.OverrideSynthCustomContentDir = _originalContentDirectory;
            FileUtils.OverridePersistentFolder = _originalPersistentDirectory;
            try
            {
                Directory.Delete(_directory, recursive: true);
            }
            catch (IOException)
            {
            }
        }

        [Fact]
        public void FindSynthDbMetadataChanges_DetectsAndAppliesMapValues()
        {
            CreateSynthDb(
                "CREATE TABLE TracksCache (" +
                "id INTEGER PRIMARY KEY, file_name TEXT, leaderboard_hash TEXT, song_name TEXT, " +
                "author TEXT, beatmapper TEXT)");
            InsertTrack(42, "42-song.synth", "hash-42", "Manual Song U-42", "Manual Artist", "Manual Mapper");

            var manager = new CustomFileManager(_logger);
            string mapPath = Path.Combine(_songsDirectory, "42-song.synth");
            manager.db.TryAddMap(new MapMetadata(42, "hash-42", mapPath), _logger);
            var apiMap = new MapItem
            {
                id = 42,
                hash = "hash-42",
                filename = "42-song.synth",
                title = "API Song",
                artist = "API Artist",
                mapper = "API Mapper",
            };
            manager.db.RecordContentMetadata(
                ContentMetadataSnapshot.FromContentItem(apiMap, ContentType.Map, DateTime.UtcNow));

            SynthDbMetadataReview review = Assert.Single(manager.FindSynthDbMetadataChanges(new[] { apiMap }));
            Assert.Equal(ContentType.Map, review.ContentType);
            Assert.Equal(42, review.ContentId);
            Assert.Equal(3, review.Changes.Count);
            Assert.Contains(review.Changes, change =>
                change.SynthDbColumn == "song_name" &&
                change.SynthDbValue == "Manual Song" &&
                change.ApiValue == "API Song");

            Assert.True(manager.ApplySynthDbMetadataReview(review));
            ContentOverride saved = Assert.IsType<ContentOverride>(
                manager.db.GetContentOverride(ContentType.Map, 42));
            Assert.Equal("Manual Song", saved.Title);
            Assert.Equal("Manual Artist", saved.Artist);
            Assert.Equal("Manual Mapper", saved.Mapper);

            ContentMetadataSnapshot effective = Assert.IsType<ContentMetadataSnapshot>(
                manager.db.GetContentMetadata("map:42"));
            Assert.Equal("Manual Song", effective.Title);
            Assert.Equal("Manual Artist", effective.Artist);
            Assert.Equal("Manual Mapper", effective.Mapper);
        }

        [Fact]
        public void FindSynthDbMetadataChanges_IgnoresMarkerOnlySongNameChanges()
        {
            CreateSynthDb(
                "CREATE TABLE TracksCache (" +
                "id INTEGER PRIMARY KEY, file_name TEXT, leaderboard_hash TEXT, song_name TEXT, " +
                "author TEXT, beatmapper TEXT)");
            InsertTrack(42, "42-song.synth", "hash-42", "Song U-42", "Artist", "Mapper");

            var manager = new CustomFileManager(_logger);
            var apiMap = new MapItem
            {
                id = 42,
                hash = "hash-42",
                filename = "42-song.synth",
                title = "Song",
                artist = "Artist",
                mapper = "Mapper",
            };

            Assert.Empty(manager.FindSynthDbMetadataChanges(new[] { apiMap }));
        }

        [Fact]
        public void FindSynthDbMetadataChanges_DetectsAndAppliesStageValues()
        {
            CreateSynthDb(
                "CREATE TABLE StagesCache (" +
                "id INTEGER PRIMARY KEY, file_name TEXT, normStageName TEXT, normStageAuthor TEXT, " +
                "spinStageName TEXT, spinStageAuthor TEXT)");
            InsertStage(262, "CustomStages/Test.stage", "Manual Stage", "Manual Author", null, null);

            var manager = new CustomFileManager(_logger);
            string stagePath = Path.Combine(_stagesDirectory, "Test.stage");
            File.WriteAllText(stagePath, "stage");
            manager.db.RecordContentFile(new ContentFileRecord
            {
                ContentKey = "stage:262",
                ContentType = ContentType.Stage,
                ContentId = 262,
                FilePath = stagePath,
                Status = "installed",
                IsPrimary = true,
                FirstSeenAtUtc = DateTime.UtcNow,
                LastSeenAtUtc = DateTime.UtcNow,
            });
            manager.db.RecordContentMetadata(new ContentMetadataSnapshot
            {
                ContentKey = "stage:262",
                ContentType = ContentType.Stage,
                SiteId = 262,
                Name = "API Stage",
                Username = "API Author",
                Filename = "Test.stage",
                FetchedAtUtc = DateTime.UtcNow,
            });

            SynthDbMetadataReview review = Assert.Single(manager.FindSynthDbMetadataChanges());
            Assert.Equal(ContentType.Stage, review.ContentType);
            Assert.Equal(262, review.ContentId);
            Assert.Contains(review.Changes, change =>
                change.SynthDbColumn == "normStageName" &&
                change.SynthDbValue == "Manual Stage" &&
                change.Preferred);

            Assert.True(manager.ApplySynthDbMetadataReview(review));
            ContentMetadataSnapshot effective = Assert.IsType<ContentMetadataSnapshot>(
                manager.db.GetContentMetadata("stage:262"));
            Assert.Equal("Manual Stage", effective.Name);
            Assert.Equal("Manual Author", effective.Username);
        }

        [Fact]
        public void FindSynthDbMetadataChanges_PrefersSpinFieldsForSpinStageFiles()
        {
            CreateSynthDb(
                "CREATE TABLE StagesCache (" +
                "id INTEGER PRIMARY KEY, file_name TEXT, normStageName TEXT, normStageAuthor TEXT, " +
                "spinStageName TEXT, spinStageAuthor TEXT)");
            InsertStage(
                262,
                "CustomStages/Spin.spinstage",
                "Norm Stage",
                "Norm Author",
                "Spin Stage",
                "Spin Author");

            var manager = new CustomFileManager(_logger);
            string stagePath = Path.Combine(_stagesDirectory, "Spin.spinstage");
            File.WriteAllText(stagePath, "stage");
            manager.db.RecordContentFile(new ContentFileRecord
            {
                ContentKey = "stage:262",
                ContentType = ContentType.Stage,
                ContentId = 262,
                FilePath = stagePath,
                Status = "installed",
                IsPrimary = true,
                FirstSeenAtUtc = DateTime.UtcNow,
                LastSeenAtUtc = DateTime.UtcNow,
            });
            manager.db.RecordContentMetadata(new ContentMetadataSnapshot
            {
                ContentKey = "stage:262",
                ContentType = ContentType.Stage,
                SiteId = 262,
                Name = "API Stage",
                Username = "API Author",
                Filename = "Spin.spinstage",
                FetchedAtUtc = DateTime.UtcNow,
            });

            SynthDbMetadataReview review = Assert.Single(manager.FindSynthDbMetadataChanges());
            Assert.Contains(review.Changes, change =>
                change.SynthDbColumn == "spinStageName" && change.Preferred);
            Assert.Contains(review.Changes, change =>
                change.SynthDbColumn == "normStageName" && !change.Preferred);

            Assert.True(manager.ApplySynthDbMetadataReview(review));
            ContentMetadataSnapshot effective = Assert.IsType<ContentMetadataSnapshot>(
                manager.db.GetContentMetadata("stage:262"));
            Assert.Equal("Spin Stage", effective.Name);
            Assert.Equal("Spin Author", effective.Username);
        }

        [Fact]
        public async Task ContentOverride_WithNewFieldsRoundTripsThroughTheApiCache()
        {
            var manager = new CustomFileManager(_logger);
            manager.db.SetContentOverride(new ContentOverride
            {
                ContentType = ContentType.Map,
                SiteId = 42,
                Artist = "Manual Artist",
            });
            Assert.True(await manager.db.Save());

            var reloaded = new LocalDatabase(_logger);
            await reloaded.LoadExisting();
            ContentOverride saved = Assert.IsType<ContentOverride>(
                reloaded.GetContentOverride(ContentType.Map, 42));
            Assert.Equal("Manual Artist", saved.Artist);
        }

        private static void CreateSynthDb(string schema)
        {
            using var connection = new SQLiteConnection(FileUtils.SynthDBPath);
            connection.Execute(schema);
        }

        private static void InsertTrack(
            int id,
            string fileName,
            string hash,
            string songName,
            string author,
            string beatmapper)
        {
            using var connection = new SQLiteConnection(FileUtils.SynthDBPath);
            connection.Execute(
                "INSERT INTO TracksCache (id, file_name, leaderboard_hash, song_name, author, beatmapper) " +
                "VALUES (?, ?, ?, ?, ?, ?)",
                id,
                fileName,
                hash,
                songName,
                author,
                beatmapper);
        }

        private static void InsertStage(
            int id,
            string fileName,
            string? normName,
            string? normAuthor,
            string? spinName,
            string? spinAuthor)
        {
            using var connection = new SQLiteConnection(FileUtils.SynthDBPath);
            connection.Execute(
                "INSERT INTO StagesCache " +
                "(id, file_name, normStageName, normStageAuthor, spinStageName, spinStageAuthor) " +
                "VALUES (?, ?, ?, ?, ?, ?)",
                id,
                fileName,
                normName,
                normAuthor,
                spinName,
                spinAuthor);
        }
    }
}
