using System;
using System.IO;
using System.Threading.Tasks;
using SynthRiderzManager.Core;
using Xunit;

namespace SynthRiderzManager.Tests
{
    [Collection("FileUtils")]
    public sealed class FileUtilsEdgeTests : IDisposable
    {
        private readonly string _directory;
        private readonly TestLogger _logger = new();

        public FileUtilsEdgeTests()
        {
            _directory = Path.Combine(Path.GetTempPath(), "srtimestamp-file-edge-" + Guid.NewGuid().ToString("N"));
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
        public async Task TryCopyFileDurable_CopiesNewAndExistingDestinations()
        {
            string source = Path.Combine(_directory, "source.txt");
            string destination = Path.Combine(_directory, "nested", "destination.txt");
            await File.WriteAllTextAsync(source, "first");

            Assert.True(FileUtils.TryCopyFileDurable(source, destination, _logger));
            Assert.Equal("first", await File.ReadAllTextAsync(destination));

            await File.WriteAllTextAsync(source, "second");
            Assert.True(FileUtils.TryCopyFileDurable(source, destination, _logger));
            Assert.Equal("second", await File.ReadAllTextAsync(destination));
        }

        [Fact]
        public void TryCopyFileDurable_RejectsMissingAndEmptyPaths()
        {
            Assert.False(FileUtils.TryCopyFileDurable("", Path.Combine(_directory, "x"), _logger));
            Assert.False(FileUtils.TryCopyFileDurable(
                Path.Combine(_directory, "missing"),
                Path.Combine(_directory, "x"),
                _logger));
            Assert.NotEmpty(_logger.ErrorMessages);
        }

        [Fact]
        public async Task AppendToFileBytes_AppendsWithoutTruncating()
        {
            string path = Path.Combine(_directory, "append.txt");
            await File.WriteAllTextAsync(path, "one");

            Assert.True(await FileUtils.AppendToFile(
                System.Text.Encoding.UTF8.GetBytes("two"),
                path,
                _logger));
            Assert.Equal("onetwo", await File.ReadAllTextAsync(path));
        }

        [Fact]
        public async Task WriteToFileJson_HandlesNullAndInvalidDestinations()
        {
            string path = Path.Combine(_directory, "null.json");
            Assert.True(await FileUtils.WriteToFileJson<object?>(null, path, _logger));
            Assert.Equal("null", (await File.ReadAllTextAsync(path)).Trim());

            string directoryPath = Path.Combine(_directory, "not-a-file");
            Directory.CreateDirectory(directoryPath);
            Assert.False(await FileUtils.WriteToFileJson(new { Value = 1 }, directoryPath, _logger));
            Assert.NotEmpty(_logger.ErrorMessages);
        }

        [Fact]
        public async Task ReadFileJson_HandlesEmptyAndMissingPaths()
        {
            Assert.Null(await FileUtils.ReadFileJson<object>("", _logger));
            Assert.Null(await FileUtils.ReadFileJson<object>(
                Path.Combine(_directory, "missing.json"),
                _logger));
        }

        [Fact]
        public void QuarantineFile_ReturnsNullForMissingFiles()
        {
            Assert.Null(FileUtils.QuarantineFile("", "missing", _logger));
            Assert.Null(FileUtils.QuarantineFile(
                Path.Combine(_directory, "missing.synth"),
                "missing",
                _logger));
        }

        [Fact]
        public void TrySetDateModifiedUtcIfDifferent_ReportsWhetherItWrote()
        {
            string path = Path.Combine(_directory, "timestamp.txt");
            File.WriteAllText(path, "content");
            var timestamp = new DateTime(2024, 2, 3, 4, 5, 6, DateTimeKind.Utc);

            Assert.True(FileUtils.TrySetDateModifiedUtcIfDifferent(path, timestamp, _logger, out bool changed));
            Assert.True(changed);
            Assert.True(FileUtils.TrySetDateModifiedUtcIfDifferent(path, timestamp, _logger, out changed));
            Assert.False(changed);
            Assert.False(FileUtils.TrySetDateModifiedUtcIfDifferent(
                Path.Combine(_directory, "missing.txt"),
                timestamp,
                _logger,
                out changed));
            Assert.False(changed);
        }

        [Fact]
        public void DeleteFile_MissingFileDoesNotThrow()
        {
            Assert.True(FileUtils.DeleteFile(Path.Combine(_directory, "missing.txt"), _logger));
        }
    }
}
