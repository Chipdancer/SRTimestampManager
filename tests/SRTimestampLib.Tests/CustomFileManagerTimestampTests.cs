using System;
using System.IO;
using System.IO.Compression;
using System.Threading.Tasks;
using SRTimestampLib;
using SRTimestampLib.Models;
using Xunit;

namespace SRTimestampLib.Tests
{
    public sealed class CustomFileManagerTimestampTests : IDisposable
    {
        private readonly string _directory;
        private readonly TestLogger _logger = new();

        public CustomFileManagerTimestampTests()
        {
            _directory = Path.Combine(Path.GetTempPath(), "srtimestamp-fixer-" + Guid.NewGuid().ToString("N"));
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
        public async Task ApplyLocalMappings_UpdatesSynthFileTimestampFromCompactMapping()
        {
            var (synthRoot, mapPath) = CreateSynthMap();
            await ApplyMappingAsync(
                synthRoot,
                mapPath,
                "[{\"hash\":\"hash-42\",\"modified_time\":1714979289}]");

            AssertTimestamp(mapPath);
        }

        [Fact]
        public async Task ApplyLocalMappings_FallsBackToFilenameWhenTheHashChanged()
        {
            var (synthRoot, mapPath) = CreateSynthMap();
            await ApplyMappingAsync(
                synthRoot,
                mapPath,
                "[{\"hash\":\"old-hash\",\"filename\":\"song.synth\",\"modified_time\":1714979289}]");

            AssertTimestamp(mapPath);
        }

        private (string SynthRoot, string MapPath) CreateSynthMap()
        {
            string synthRoot = Path.Combine(_directory, "SynthRidersUC");
            string songsDirectory = Path.Combine(synthRoot, "CustomSongs");
            Directory.CreateDirectory(songsDirectory);

            string mapPath = Path.Combine(songsDirectory, "song.synth");
            using (var archive = ZipFile.Open(mapPath, ZipArchiveMode.Create))
            {
                var entry = archive.CreateEntry("synthriderz.meta.json");
                using var writer = new StreamWriter(entry.Open());
                writer.Write("{\"id\":42,\"hash\":\"hash-42\"}");
            }

            File.SetLastWriteTimeUtc(mapPath, new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc));
            return (synthRoot, mapPath);
        }

        private async Task ApplyMappingAsync(string synthRoot, string mapPath, string mappingJson)
        {
            File.WriteAllText(Path.Combine(_directory, "sr_timestamp_mapping.json"), mappingJson);

            string originalDirectory = Directory.GetCurrentDirectory();
            string originalOverride = FileUtils.OverrideSynthCustomContentDir;
            try
            {
                Directory.SetCurrentDirectory(_directory);
                FileUtils.OverrideSynthCustomContentDir = synthRoot;

                var manager = new CustomFileManager(_logger);
                manager.db.TryAddMap(new MapZMetadata(42, "hash-42", mapPath), _logger);
                var mappings = await manager.GetLocalTimestampMappings();
                await manager.ApplyLocalMappings(mappings);
            }
            finally
            {
                Directory.SetCurrentDirectory(originalDirectory);
                FileUtils.OverrideSynthCustomContentDir = originalOverride;
            }
        }

        private static void AssertTimestamp(string mapPath)
        {
            Assert.Equal(
                DateTime.UnixEpoch.AddSeconds(1714979289),
                File.GetLastWriteTimeUtc(mapPath),
                TimeSpan.FromSeconds(1));
        }
    }
}
