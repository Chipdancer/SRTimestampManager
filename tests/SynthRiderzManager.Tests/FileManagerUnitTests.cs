using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using SynthRiderzManager.Core;
using SynthRiderzManager.Core.Models;
using Xunit;

namespace SynthRiderzManager.Tests
{
    [Collection("FileUtils")]
    public sealed class FileManagerUnitTests : IDisposable
    {
        private readonly string _directory;
        private readonly string _contentRoot;
        private readonly string _originalContentDirectory = FileUtils.OverrideSynthCustomContentDir;
        private readonly TestLogger _logger = new();

        public FileManagerUnitTests()
        {
            _directory = Path.Combine(Path.GetTempPath(), "srtimestamp-files-" + Guid.NewGuid().ToString("N"));
            _contentRoot = Path.Combine(_directory, "SynthRidersUC");
            Directory.CreateDirectory(Path.Combine(_contentRoot, "CustomSongs"));
            FileUtils.OverrideSynthCustomContentDir = _contentRoot;
        }

        private static void CreateMap(string path, int id, string hash)
        {
            using var archive = System.IO.Compression.ZipFile.Open(
                path,
                System.IO.Compression.ZipArchiveMode.Create);
            var metadata = archive.CreateEntry("synthriderz.meta.json");
            using var writer = new StreamWriter(metadata.Open());
            writer.Write($"{{\"id\":{id},\"hash\":\"{hash}\"}}");
        }

        public void Dispose()
        {
            FileUtils.OverrideSynthCustomContentDir = _originalContentDirectory;
            try
            {
                Directory.Delete(_directory, recursive: true);
            }
            catch (IOException)
            {
            }
        }

        [Fact]
        public void GetSynthriderzMapFiles_ReturnsOnlySynthFiles()
        {
            string songs = Path.Combine(_contentRoot, "CustomSongs");
            File.WriteAllText(Path.Combine(songs, "one.synth"), "one");
            File.WriteAllText(Path.Combine(songs, "two.synth"), "two");
            File.WriteAllText(Path.Combine(songs, "ignore.txt"), "ignore");
            var manager = new CustomFileManager(_logger) { _logVerbose = true };

            string[] files = manager.GetSynthriderzMapFiles(songs);

            Assert.Equal(2, files.Length);
            Assert.All(files, file => Assert.EndsWith(".synth", file));
            Assert.Contains(_logger.DebugMessages, message => message.Contains("Getting map files"));
        }

        [Fact]
        public async Task RefreshLocalDatabase_CountsSharedHashVersionsAsExisting()
        {
            string songs = Path.Combine(_contentRoot, "CustomSongs");
            CreateMap(Path.Combine(songs, "42-v1.synth"), 42, "shared-hash");
            CreateMap(Path.Combine(songs, "42-v2.synth"), 42, "shared-hash");
            var manager = new CustomFileManager(_logger);

            await manager.RefreshLocalDatabase();
            await manager.RefreshLocalDatabase();

            string summary = Assert.Single(
                _logger.DebugMessages,
                message => message.Contains("Installed beatmap scan complete") &&
                           message.Contains("1 indexed, 0 added"));
            Assert.Contains("1 indexed", summary);
            Assert.Contains("0 added", summary);
            Assert.Contains("1 shared-hash", summary);
        }

        [Fact]
        public async Task RefreshLocalDatabase_FormatsScanCounts()
        {
            string songs = Path.Combine(_contentRoot, "CustomSongs");
            for (int i = 0; i < 1001; i++)
            {
                File.WriteAllText(Path.Combine(songs, $"invalid-{i}.synth"), "not a map");
            }
            var manager = new CustomFileManager(_logger);

            await manager.RefreshLocalDatabase();

            string expected = $"{NumberFormatter.FormatCount(1001)}/{NumberFormatter.FormatCount(1001)}";
            string summary = Assert.Single(
                _logger.DebugMessages,
                message => message.Contains("Installed beatmap scan complete"));
            Assert.Contains(expected, summary);
        }

        [Fact]
        public async Task RefreshLocalDatabase_ReportsOneScanSummary()
        {
            string songs = Path.Combine(_contentRoot, "CustomSongs");
            File.WriteAllText(Path.Combine(songs, "one.synth"), "not a map");
            var manager = new CustomFileManager(_logger);

            await manager.RefreshLocalDatabase();

            Assert.Single(
                _logger.DebugMessages,
                message => message.Contains("Installed beatmap scan complete"));
            Assert.DoesNotContain(
                _logger.DebugMessages,
                message => message.StartsWith("Scanned ", StringComparison.Ordinal));
        }

        [Fact]
        public void GetSynthriderzStageFiles_ReturnsEverySupportedStageExtension()
        {
            string stages = Path.Combine(_contentRoot, "CustomStages");
            Directory.CreateDirectory(stages);
            File.WriteAllText(Path.Combine(stages, "pc.stagequest"), "pc");
            File.WriteAllText(Path.Combine(stages, "spin.spinstagequest"), "spin");
            File.WriteAllText(Path.Combine(stages, "quest.stagedroid"), "quest");
            File.WriteAllText(Path.Combine(stages, "ignore.txt"), "ignore");
            var manager = new CustomFileManager(_logger) { _logVerbose = true };

            string[] files = manager.GetSynthriderzStageFiles(stages);

            Assert.Equal(3, files.Length);
            Assert.Contains(files, file => file.EndsWith(".stagequest"));
            Assert.Contains(files, file => file.EndsWith(".spinstagequest"));
            Assert.Contains(files, file => file.EndsWith(".stagedroid"));
        }

        [Fact]
        public void GetSynthriderzPlaylistFiles_ReturnsOnlyPlaylists()
        {
            string playlists = Path.Combine(_contentRoot, "CustomPlaylists");
            Directory.CreateDirectory(playlists);
            File.WriteAllText(Path.Combine(playlists, "one.playlist"), "one");
            File.WriteAllText(Path.Combine(playlists, "ignore.txt"), "ignore");
            var manager = new CustomFileManager(_logger) { _logVerbose = true };

            string[] files = manager.GetSynthriderzPlaylistFiles(playlists);

            Assert.Single(files);
            Assert.EndsWith(".playlist", files[0]);
        }

        [Fact]
        public void Discovery_ReturnsEmptyForMissingDirectories()
        {
            var manager = new CustomFileManager(_logger);

            Assert.Empty(manager.GetSynthriderzMapFiles(Path.Combine(_directory, "missing")));
            Assert.Empty(manager.GetSynthriderzStageFiles(Path.Combine(_directory, "missing")));
            Assert.Empty(manager.GetSynthriderzPlaylistFiles(Path.Combine(_directory, "missing")));
        }

        [Fact]
        public void GetCustomMapPaths_UsesTheConfiguredContentRoot()
        {
            File.WriteAllText(Path.Combine(FileUtils.CustomSongsPath, "map.synth"), "map");
            var manager = new CustomFileManager(_logger);

            Assert.Single(manager.GetCustomMapPaths());
        }

        [Fact]
        public void ShouldSkipMap_CombinesTheConfiguredFilters()
        {
            var manager = new CustomFileManager(_logger);

            Assert.False(manager.ShouldSkipMap(beatSaberConvert: false, automapper: false));
            Assert.False(manager.ShouldSkipMap(beatSaberConvert: true, automapper: true));

            manager.SkipBeatSaberConvert = true;
            Assert.True(manager.ShouldSkipMap(beatSaberConvert: true, automapper: false));
            Assert.False(manager.ShouldSkipMap(beatSaberConvert: false, automapper: true));

            manager.SkipAutomapper = true;
            Assert.True(manager.ShouldSkipMap(beatSaberConvert: false, automapper: true));
            Assert.True(manager.ShouldSkipMap(new MapItem { beat_saber_convert = false, automapper = true }));
        }

        [Fact]
        public void CacheApiMapMetadata_IgnoresInvalidIdsSortsAndReplaces()
        {
            var manager = new CustomFileManager(_logger);

            manager.CacheApiMapMetadata(new[]
            {
                new MapItem { id = 3, title = "three" },
                new MapItem { id = 0, title = "zero" },
                new MapItem { id = 1, title = "one" },
                new MapItem { id = 3, title = "three updated" },
            });

            List<MapItem> cached = manager.GetCachedApiMapMetadata();
            Assert.Equal(new[] { 1, 3 }, cached.Select(map => map.id));
            Assert.Equal("three updated", cached[1].title);
        }

        [Fact]
        public void GetDraftTrackMapIds_ReturnsEmptyWhenSynthDbIsMissing()
        {
            var manager = new CustomFileManager(_logger);

            Assert.Empty(manager.GetDraftTrackMapIds());
        }

        [Fact]
        public async Task AddLocalMap_RejectsAnInvalidArchive()
        {
            string path = Path.Combine(FileUtils.CustomSongsPath, "broken.synth");
            await File.WriteAllTextAsync(path, "not an archive");
            var manager = new CustomFileManager(_logger);

            Assert.False(await manager.AddLocalMap(path, null));
            Assert.Contains(_logger.ErrorMessages, message => message.Contains("Failed to parse map"));
            Assert.Empty(manager.GetNewlyAddedMapPaths());
        }

        [Fact]
        public void FilterOutExistingMaps_SkipsRenamedAndNewHashes()
        {
            string installedPath = Path.Combine(FileUtils.CustomSongsPath, "installed.synth");
            Directory.CreateDirectory(Path.GetDirectoryName(installedPath)!);
            File.WriteAllText(installedPath, "map");
            var database = new LocalDatabase(_logger);
            database.TryAddMap(new MapMetadata(1, "hash-1", installedPath), _logger);
            var manager = new CustomFileManager(_logger) { db = database };

            List<MapItem> candidates = new()
            {
                new MapItem { id = 1, hash = "hash-1", filename = "installed.synth" },
                new MapItem { id = 1, hash = "hash-1", filename = "renamed.synth" },
                new MapItem { id = 2, hash = "hash-2", filename = "new.synth" },
                new MapItem { id = 3, hash = string.Empty, filename = "no-hash.synth" },
            };

            List<MapItem> filtered = manager.FilterOutExistingMaps(candidates);

            Assert.Equal(new[] { 2 }, filtered.Select(map => map.id));
        }

        [Fact]
        public void FilterOutExistingMaps_DownloadsWhenTheMatchingFileIsMissing()
        {
            string installedPath = Path.Combine(FileUtils.CustomSongsPath, "missing.synth");
            var database = new LocalDatabase(_logger);
            database.TryAddMap(new MapMetadata(1, "hash-1", installedPath), _logger);
            var manager = new CustomFileManager(_logger) { db = database };

            List<MapItem> filtered = manager.FilterOutExistingMaps(new List<MapItem>
            {
                new MapItem { id = 1, hash = "hash-1", filename = "renamed.synth" },
            });

            Assert.Single(filtered);
            Assert.Equal(1, filtered[0].id);
        }

        [Fact]
        public void CacheApiMapMetadata_PreservesConfirmedTypeFlags()
        {
            var manager = new CustomFileManager(_logger);
            manager.CacheApiMapMetadata(new[]
            {
                new MapItem { id = 7, hash = "hash", beat_saber_convert = true, automapper = true },
            });

            manager.CacheApiMapMetadata(new[]
            {
                new MapItem { id = 7, hash = "hash", beat_saber_convert = false, automapper = false },
            });

            MapItem cached = Assert.Single(manager.GetCachedApiMapMetadata());
            Assert.True(cached.beat_saber_convert);
            Assert.True(cached.automapper);
        }
    }
}
