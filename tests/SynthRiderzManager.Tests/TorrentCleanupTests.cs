using System;
using System.IO;
using System.Threading.Tasks;
using SynthRiderzManager.Content;
using SynthRiderzManager.Core;
using SynthRiderzManager.Core.Models;
using Xunit;

namespace SynthRiderzManager.Tests
{
    public sealed class TorrentCleanupTests : IDisposable
    {
        private readonly string _directory;
        private readonly TestLogger _logger = new();

        public TorrentCleanupTests()
        {
            _directory = Path.Combine(
                Path.GetTempPath(),
                "srtimestamp-torrent-" + Guid.NewGuid().ToString("N"));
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
        public async Task ComputeSha256HexAsync_ReturnsLowercaseDigest()
        {
            string path = Path.Combine(_directory, "hash.txt");
            await File.WriteAllTextAsync(path, "abc");

            string? hash = await FileUtils.ComputeSha256HexAsync(path);

            Assert.Equal(
                "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad",
                hash);
        }

        [Fact]
        public void RemoveEmptyDownloadedFiles_DeletesEmptyFilesAndKeepsContent()
        {
            string emptyPath = Path.Combine(_directory, "empty.synth");
            string contentPath = Path.Combine(_directory, "content.synth");
            File.WriteAllText(emptyPath, "");
            File.WriteAllText(contentPath, "content");
            var maps = new System.Collections.Generic.List<MapMetadata>
            {
                new(1, "hash-1", emptyPath),
                new(2, "hash-2", contentPath),
            };

            int deleted = CustomMapRepoTorrent.RemoveEmptyDownloadedFiles(maps, _logger);

            Assert.Equal(1, deleted);
            Assert.False(File.Exists(emptyPath));
            Assert.True(File.Exists(contentPath));
            MapMetadata remaining = Assert.Single(maps);
            Assert.Equal(2, remaining.id);
        }
    }
}
