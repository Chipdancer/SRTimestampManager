using System;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using SynthRiderzManager.Core;
using SynthRiderzManager.Core.Models;
using Xunit;

namespace SynthRiderzManager.Tests
{
    [Collection("FileUtils")]
    public sealed class FileUtilsTests : IDisposable
    {
        private readonly string _directory;
        private readonly TestLogger _logger = new();

        public FileUtilsTests()
        {
            _directory = Path.Combine(Path.GetTempPath(), "srtimestamp-tests-" + Guid.NewGuid().ToString("N"));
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

        private string PathFor(string name) => Path.Combine(_directory, name);

        [Fact]
        public async Task WriteToFile_WritesUtf8Text()
        {
            var path = PathFor("note.txt");

            Assert.True(await FileUtils.WriteToFile("héllo", path, _logger));

            Assert.Equal("héllo", await File.ReadAllTextAsync(path));
            Assert.Empty(_logger.ErrorMessages);
        }

        [Fact]
        public async Task AppendToFile_KeepsExistingContents()
        {
            var path = PathFor("append.txt");
            await FileUtils.WriteToFile("first\n", path, _logger);

            Assert.True(await FileUtils.AppendToFile("second\n", path, _logger));

            Assert.Equal("first\nsecond\n", await File.ReadAllTextAsync(path));
        }

        [Fact]
        public async Task WriteToFileJson_RoundTripsTheValue()
        {
            var path = PathFor("map.json");
            var item = new MapItem { id = 42, title = "Song", hash = "abc", published_at = "2024-01-01T00:00:00Z" };

            Assert.True(await FileUtils.WriteToFileJson(item, path, _logger));
            var read = await FileUtils.ReadFileJson<MapItem>(path, _logger);

            Assert.NotNull(read);
            Assert.Equal(42, read!.id);
            Assert.Equal("Song", read.title);
            Assert.Equal("abc", read.hash);
            Assert.Equal("2024-01-01T00:00:00Z", read.published_at);
        }

        [Fact]
        public async Task ReadFileJson_ReturnsNullWhenTheFileIsMissing()
        {
            Assert.Null(await FileUtils.ReadFileJson<MapItem>(PathFor("missing.json"), _logger));
            Assert.Empty(_logger.ErrorMessages);
        }

        [Fact]
        public async Task ReadFileJson_LogsAndReturnsNullForMalformedJson()
        {
            var path = PathFor("broken.json");
            await File.WriteAllTextAsync(path, "{");

            Assert.Null(await FileUtils.ReadFileJson<MapItem>(path, _logger));
            Assert.Single(_logger.ErrorMessages);
        }

        [Fact]
        public async Task WriteToFile_ReportsAnErrorInsteadOfThrowing()
        {
            var path = Path.Combine(_directory, "missing-directory", "file.txt");

            Assert.False(await FileUtils.WriteToFile("text", path, _logger));
            Assert.Single(_logger.ErrorMessages);
        }

        [Fact]
        public async Task MoveFileOverwrite_ReplacesTheDestination()
        {
            var source = PathFor("source.txt");
            var destination = PathFor("destination.txt");
            await File.WriteAllTextAsync(source, "new");
            await File.WriteAllTextAsync(destination, "old");

            Assert.True(FileUtils.MoveFileOverwrite(source, destination, _logger));

            Assert.False(File.Exists(source));
            Assert.Equal("new", await File.ReadAllTextAsync(destination));
        }

        [Fact]
        public void MoveFileOverwrite_ReportsMissingSource()
        {
            var source = PathFor("missing.txt");
            var destination = PathFor("destination.txt");

            Assert.False(FileUtils.MoveFileOverwrite(source, destination, _logger));
            Assert.Contains(_logger.ErrorMessages, message => message.Contains("missing file"));
        }

        [Fact]
        public void QuarantineFile_MovesFileIntoCorruptSubdirectory()
        {
            var source = PathFor("broken.synth");
            File.WriteAllText(source, "not a zip");

            string? quarantined = FileUtils.QuarantineFile(source, "test", _logger);

            Assert.NotNull(quarantined);
            Assert.False(File.Exists(source));
            Assert.True(File.Exists(quarantined));
            Assert.Equal(Path.Combine(_directory, "CORRUPT", "broken.synth"), quarantined);
        }

        [Fact]
        public async Task TrySetDateModifiedUtc_SetsEveryTimestamp()
        {
            var path = PathFor("dated.txt");
            await File.WriteAllTextAsync(path, "content");
            var timestamp = new DateTime(2020, 5, 4, 3, 2, 1, DateTimeKind.Utc);

            Assert.True(FileUtils.TrySetDateModifiedUtc(path, timestamp, _logger));
            Assert.True(FileUtils.TryGetDateModifiedUtc(path, _logger, out var readBack));

            Assert.Equal(timestamp, readBack, TimeSpan.FromSeconds(1));
            Assert.Equal(timestamp, File.GetLastAccessTimeUtc(path), TimeSpan.FromSeconds(1));
            Assert.Equal(timestamp, File.GetCreationTimeUtc(path), TimeSpan.FromSeconds(1));
        }

        [Fact]
        public async Task TrySetDateModifiedUtcIfDifferent_OnlyWritesWhenChanged()
        {
            var path = PathFor("dated-if-different.txt");
            await File.WriteAllTextAsync(path, "content");
            var timestamp = new DateTime(2021, 6, 7, 8, 9, 10, DateTimeKind.Utc);
            var untouchedAccessTime = new DateTime(2019, 1, 2, 3, 4, 5, DateTimeKind.Utc);

            Assert.True(FileUtils.TrySetDateModifiedUtcIfDifferent(path, timestamp, _logger));
            Assert.Equal(timestamp, File.GetLastWriteTimeUtc(path), TimeSpan.FromSeconds(1));

            File.SetLastAccessTimeUtc(path, untouchedAccessTime);

            Assert.True(FileUtils.TrySetDateModifiedUtcIfDifferent(path, timestamp, _logger, out bool changed));
            Assert.False(changed);
            Assert.Equal(untouchedAccessTime, File.GetLastAccessTimeUtc(path), TimeSpan.FromSeconds(1));
        }

        [Fact]
        public void TryGetDateModifiedUtc_ReportsMissingFiles()
        {
            Assert.False(FileUtils.TryGetDateModifiedUtc(PathFor("absent.txt"), _logger, out var timestamp));
            Assert.Equal(DateTime.UnixEpoch, timestamp);
            Assert.Single(_logger.ErrorMessages);
        }

        [Fact]
        public async Task ComputeSha256HexAsync_ReturnsLowercaseHexAndHandlesMissingFiles()
        {
            var path = PathFor("hash-me.txt");
            await File.WriteAllTextAsync(path, "abc");

            Assert.Equal(
                "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad",
                await FileUtils.ComputeSha256HexAsync(path));
            Assert.Null(await FileUtils.ComputeSha256HexAsync(PathFor("missing.txt")));
        }

        [Fact]
        public async Task ComputeFileHashesAsync_ReturnsSha256AndMd5InOnePass()
        {
            var path = PathFor("hash-both.txt");
            await File.WriteAllTextAsync(path, "abc");

            (string? sha256, string? md5) = await FileUtils.ComputeFileHashesAsync(path);

            Assert.Equal(
                "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad",
                sha256);
            Assert.Equal("900150983cd24fb0d6963f7d28e17f72", md5);
            Assert.Equal((null, null), await FileUtils.ComputeFileHashesAsync(PathFor("missing.txt")));
        }

        [Fact]
        public async Task DeleteFile_RemovesTheFile()
        {
            var path = PathFor("delete-me.txt");
            await File.WriteAllTextAsync(path, "content");

            Assert.True(FileUtils.DeleteFile(path, _logger));
            Assert.False(File.Exists(path));
        }

        [Fact]
        public void DefaultContentDirCandidates_AreAbsoluteAndDoNotContainTildes()
        {
            var candidates = FileUtils.GetDefaultSynthCustomContentDirCandidates();

            Assert.NotEmpty(candidates);
            Assert.All(candidates, candidate => Assert.True(Path.IsPathRooted(candidate)));
            Assert.All(candidates, candidate => Assert.DoesNotContain("~", candidate));
        }

        [Fact]
        public void SynthCustomContentDir_UsesTheExplicitOverride()
        {
            string original = FileUtils.OverrideSynthCustomContentDir;
            try
            {
                FileUtils.OverrideSynthCustomContentDir = _directory;
                Assert.Equal(_directory, FileUtils.SynthCustomContentDir);
            }
            finally
            {
                FileUtils.OverrideSynthCustomContentDir = original;
            }
        }

        [Fact]
        public void SynthCustomContentDir_UsesTheEnvironmentOverride()
        {
            string originalOverride = FileUtils.OverrideSynthCustomContentDir;
            string? originalEnvironment = Environment.GetEnvironmentVariable("SYNTHRIDERS_UC");
            try
            {
                FileUtils.OverrideSynthCustomContentDir = "";
                Environment.SetEnvironmentVariable("SYNTHRIDERS_UC", _directory);
                Assert.Equal(_directory, FileUtils.SynthCustomContentDir);
            }
            finally
            {
                Environment.SetEnvironmentVariable("SYNTHRIDERS_UC", originalEnvironment);
                FileUtils.OverrideSynthCustomContentDir = originalOverride;
            }
        }

        [Fact]
        public void EmptyDirectory_RemovesFilesAndSubdirectoriesButKeepsTheRoot()
        {
            File.WriteAllText(PathFor("file.txt"), "content");
            var subdirectory = Path.Combine(_directory, "nested");
            Directory.CreateDirectory(subdirectory);
            File.WriteAllText(Path.Combine(subdirectory, "nested.txt"), "content");

            FileUtils.EmptyDirectory(_directory);

            Assert.True(Directory.Exists(_directory));
            Assert.Empty(Directory.EnumerateFileSystemEntries(_directory));
        }
    }
}
