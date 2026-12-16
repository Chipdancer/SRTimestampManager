using System;
using System.IO;
using System.IO.Compression;
using System.Threading.Tasks;
using SRCustomLib;
using SRTimestampLib;
using Xunit;

namespace SRTimestampLib.Tests
{
    public sealed class SecurityHardeningTests : IDisposable
    {
        private readonly string _directory;
        private readonly TestLogger _logger = new();

        public SecurityHardeningTests()
        {
            _directory = Path.Combine(Path.GetTempPath(), "srtimestamp-security-" + Guid.NewGuid().ToString("N"));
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

        [Theory]
        [InlineData("song.synth", "song.synth")]
        [InlineData("../../song.synth", "song.synth")]
        [InlineData("song.ogg", "7.synth")]
        [InlineData("", "7.synth")]
        [InlineData(null, "7.synth")]
        public void GetSafeDownloadFileName_StripsDirectoriesAndRejectsUnexpectedExtensions(
            string? fileName,
            string expected)
        {
            Assert.Equal(expected, DownloadManagerZ.GetSafeDownloadFileName(fileName, 7));
        }

        [Fact]
        public void IsPathInside_RejectsTraversalAndRootedPaths()
        {
            string root = Path.Combine(Path.GetTempPath(), "srtimestamp-root");
            Assert.True(DownloadManagerZ.IsPathInside(root, Path.Combine(root, "song.synth")));
            Assert.False(DownloadManagerZ.IsPathInside(root, Path.Combine(root, "..", "song.synth")));
            Assert.False(DownloadManagerZ.IsPathInside(root, Path.Combine(Path.GetPathRoot(root)!, "song.synth")));
        }

        [Fact]
        public async Task ParseLocalMap_QuarantinesCorruptArchive()
        {
            string path = Path.Combine(_directory, "corrupt.synth");
            await File.WriteAllBytesAsync(path, new byte[] { 1, 2, 3, 4 });

            var result = await CustomFileManager.ParseLocalMap(path, _logger);

            Assert.Null(result);
            Assert.False(File.Exists(path));
            Assert.True(File.Exists(Path.Combine(_directory, "CORRUPT", "corrupt.synth")));
            Assert.Contains(_logger.ErrorMessages, message =>
                message.Contains("Quarantined", StringComparison.OrdinalIgnoreCase));
        }

        [Fact]
        public async Task ParseLocalMap_ReadOnlyParseDoesNotRewriteArchive()
        {
            string path = Path.Combine(_directory, "unchanged.synth");
            using (var archive = ZipFile.Open(path, ZipArchiveMode.Create))
            {
                var entry = archive.CreateEntry("synthriderz.meta.json");
                using var writer = new StreamWriter(entry.Open());
                await writer.WriteAsync("{\"id\":42,\"hash\":\"hash-42\"}");
            }

            byte[] before = await File.ReadAllBytesAsync(path);
            var result = await CustomFileManager.ParseLocalMap(path, _logger);
            byte[] after = await File.ReadAllBytesAsync(path);

            Assert.NotNull(result);
            Assert.Equal(42, result!.id);
            Assert.Equal(before, after);
        }

        [Fact]
        public async Task ParseLocalMap_RejectsOversizedMetadataEntry()
        {
            string path = Path.Combine(_directory, "oversized.synth");
            using (var archive = ZipFile.Open(path, ZipArchiveMode.Create))
            {
                var entry = archive.CreateEntry("synthriderz.meta.json");
                using var stream = entry.Open();
                stream.Write(new byte[(1024 * 1024) + 1]);
            }

            var result = await CustomFileManager.ParseLocalMap(path, _logger);

            Assert.Null(result);
            Assert.Contains(_logger.ErrorMessages, message =>
                message.Contains("oversized", StringComparison.OrdinalIgnoreCase));
        }
    }
}
