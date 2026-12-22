using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Newtonsoft.Json;
using SynthRiderzManager.Content;
using SynthRiderzManager.Core;
using SynthRiderzManager.Core.Models;
using SynthRiderzManager.Downloads;
using Xunit;

namespace SynthRiderzManager.Tests
{
    [Collection("FileUtils")]
    public sealed class CoverageGapTests : IDisposable
    {
        private readonly string _directory;
        private readonly TestLogger _logger = new();

        public CoverageGapTests()
        {
            _directory = Path.Combine(Path.GetTempPath(), "srtimestamp-coverage-" + Guid.NewGuid().ToString("N"));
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
        public void CombineResults_UsesTheLargestFoundCountAndAddsDownloads()
        {
            var combined = MapRepo.CombineResults(
                new DownloadResult(false, 2, 1, 1),
                new DownloadResult(true, 3, 2, 1));

            Assert.True(combined.Success);
            Assert.Equal(3, combined.NewMapsFound);
            Assert.Equal(3, combined.NewMapsDownloaded);
            Assert.Equal(0, combined.NewMapsFailed);
        }

        [Fact]
        public void CombineResults_KeepsAPrimaryFailureWhenTheFallbackIsEmpty()
        {
            var combined = MapRepo.CombineResults(
                new DownloadResult(false, 1, 0, 1),
                new DownloadResult(true, 0));

            Assert.False(combined.Success);
            Assert.Equal(1, combined.NewMapsFound);
            Assert.Equal(1, combined.NewMapsFailed);
        }

        [Fact]
        public void CombineResults_AcceptsAnEmptySuccessfulFallback()
        {
            var combined = MapRepo.CombineResults(
                new DownloadResult(false, 0),
                new DownloadResult(true, 0));

            Assert.True(combined.Success);
            Assert.Equal(0, combined.NewMapsFound);
        }

        [Fact]
        public void GetUnpublishedMaps_ReadsMetadataAndFallsBackToTheFileName()
        {
            string unpublished = Path.Combine(_directory, "UNPUBLISHED");
            Directory.CreateDirectory(unpublished);
            CreatePayload(Path.Combine(unpublished, "42-meta.synth"), "{\"id\":42,\"hash\":\"hash-42\"}");
            CreatePayload(Path.Combine(unpublished, "77-name.synth"), "{}");

            var maps = ArchiveSummary.GetUnpublishedMaps(_directory);

            Assert.Equal(new[] { 42, 77 }, maps.Select(map => map.id).OrderBy(id => id));
            Assert.Contains(maps, map => map.id == 42 && map.hash == "hash-42");
        }

        [Fact]
        public void GetUnpublishedMaps_ReturnsEmptyWhenTheFolderIsMissing()
        {
            Assert.Empty(ArchiveSummary.GetUnpublishedMaps(_directory));
        }

        [Fact]
        public async Task JsonStateFile_RoundTripsAndReadsTheBackup()
        {
            string path = Path.Combine(_directory, "state.json");
            Assert.True(await JsonStateFile.WriteJsonAsync(
                JsonConvert.SerializeObject(new TestState { Value = "first" }),
                path,
                _logger));
            Assert.True(await JsonStateFile.WriteJsonAsync(
                JsonConvert.SerializeObject(new TestState { Value = "second" }),
                path,
                _logger));

            TestState? current = await JsonStateFile.ReadAsync<TestState>(path, _logger);
            Assert.Equal("second", current!.Value);

            await File.WriteAllTextAsync(path, "{not json");
            TestState? recovered = await JsonStateFile.ReadWithBackupAsync<TestState>(
                path,
                _logger,
                restorePrimary: true);

            Assert.Equal("first", recovered!.Value);
            TestState? restored = await JsonStateFile.ReadAsync<TestState>(path, _logger);
            Assert.Equal("first", restored!.Value);
        }


        [Fact]
        public async Task JsonStateFile_ReadWithBackupReturnsNullWhenNoBackupExists()
        {
            string path = Path.Combine(_directory, "missing-state.json");

            TestState? recovered = await JsonStateFile.ReadWithBackupAsync<TestState>(
                path,
                _logger,
                restorePrimary: true);

            Assert.Null(recovered);
            Assert.False(File.Exists(path));
        }

        [Fact]
        public async Task JsonStateFile_ReadWithBackupDoesNotRestoreWhenDisabled()
        {
            string path = Path.Combine(_directory, "state-no-restore.json");
            Assert.True(await JsonStateFile.WriteJsonAsync(
                JsonConvert.SerializeObject(new TestState { Value = "first" }),
                path,
                _logger));
            Assert.True(await JsonStateFile.WriteJsonAsync(
                JsonConvert.SerializeObject(new TestState { Value = "second" }),
                path,
                _logger));
            await File.WriteAllTextAsync(path, "{not json");

            TestState? recovered = await JsonStateFile.ReadWithBackupAsync<TestState>(
                path,
                _logger,
                restorePrimary: false);

            Assert.Equal("first", recovered!.Value);
            Assert.Equal("{not json", await File.ReadAllTextAsync(path));
        }

        [Fact]
        public async Task JsonStateFile_ReadWithBackupReturnsNullWhenBothCopiesAreInvalid()
        {
            string path = Path.Combine(_directory, "state-both-invalid.json");
            Assert.True(await JsonStateFile.WriteJsonAsync("{}", path, _logger));
            await File.WriteAllTextAsync(path, "{not json");
            await File.WriteAllTextAsync(path + ".bak", "{also not json");

            TestState? recovered = await JsonStateFile.ReadWithBackupAsync<TestState>(
                path,
                _logger,
                restorePrimary: true);

            Assert.Null(recovered);
        }


        [Fact]
        public async Task SqliteStateFile_RoundTripsAndRecoversFromTheBackup()
        {
            string path = Path.Combine(_directory, "state.sqlite");
            Assert.True(await JsonStateFile.WriteJsonAsync(
                "{\"Value\":\"first\"}",
                path,
                _logger));
            TestState? first = await JsonStateFile.ReadAsync<TestState>(path, _logger);
            Assert.Equal("first", first?.Value);

            Assert.True(await JsonStateFile.WriteJsonAsync(
                "{\"Value\":\"second\"}",
                path,
                _logger));
            Assert.True(File.Exists(path + ".bak"));
            await File.WriteAllTextAsync(path, "not a sqlite database");

            TestState? recovered = await JsonStateFile.ReadWithBackupAsync<TestState>(
                path,
                _logger,
                restorePrimary: true);
            Assert.Equal("second", recovered?.Value);
            Assert.True(File.Exists(path));
            Assert.NotEmpty(_logger.ErrorMessages);
        }

        [Fact]
        public async Task JsonStateFile_ReturnsFalseWhenTheParentIsAFile()
        {
            string parent = Path.Combine(_directory, "not-a-directory");
            await File.WriteAllTextAsync(parent, "file");
            string path = Path.Combine(parent, "state.json");

            Assert.False(await JsonStateFile.WriteJsonAsync("{}", path, _logger));
            Assert.NotEmpty(_logger.ErrorMessages);
        }

        private static void CreatePayload(string path, string metadata)
        {
            using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
            var entry = archive.CreateEntry("synthriderz.meta.json");
            using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
            writer.Write(metadata);
        }

        private sealed class TestState
        {
            public string? Value { get; set; }
        }
    }
}
