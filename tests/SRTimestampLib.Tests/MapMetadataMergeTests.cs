using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using SRCustomLib;
using SRCustomLib.Models;
using Xunit;

namespace SRTimestampLib.Tests
{
    [Collection("FileUtils")]
    public sealed class MapMetadataMergeTests : IDisposable
    {
        private readonly string _directory;
        private readonly string _originalPersistentDirectory = FileUtils.OverridePersistentFolder;
        private readonly TestLogger _logger = new();

        public MapMetadataMergeTests()
        {
            _directory = Path.Combine(
                Path.GetTempPath(),
                "srtimestamp-metadata-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_directory);
            FileUtils.OverridePersistentFolder = _directory;
        }

        public void Dispose()
        {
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
        public async Task AddToCache_MergesPartialMetadataAndMatchesNamesCaseInsensitively()
        {
            var repo = new MapMetadataRepo(_logger, useZ: false, useSyn: false);
            await repo.Initialize();
            repo.AddToCache(new MapMetadata
            {
                FileName = "Song.synth",
                DownloadedPath = "/maps/song.synth",
                Hash = "hash-1",
                MapName = "First",
                Mapper = "Mapper",
                PublishedAtTimestampSec = 10,
            });

            repo.AddToCache(new MapMetadata
            {
                FileName = "song.synth",
                MapName = "Second",
            }, overwriteExisting: true);

            MapMetadata? merged = await repo.GetMetadataWithFallbacks(
                "SONG.SYNTH",
                TimeSpan.FromSeconds(1),
                CancellationToken.None);

            Assert.NotNull(merged);
            Assert.Equal("Second", merged!.MapName);
            Assert.Equal("Mapper", merged.Mapper);
            Assert.Equal("hash-1", merged.Hash);
            Assert.Equal("/maps/song.synth", merged.DownloadedPath);
            Assert.Equal(10, merged.PublishedAtTimestampSec);
        }

        [Fact]
        public void Merge_PreservesTypeFlagsAndNonEmptyValues()
        {
            var existing = new MapMetadata
            {
                FileName = "song.synth",
                MapName = "Existing",
                BeatSaberConvert = true,
                SupportedDifficulties = new() { "Hard" },
            };
            var incoming = new MapMetadata
            {
                FileName = "song.synth",
                Automapper = true,
                PublishedAtTimestampSec = 5,
            };

            MapMetadata merged = MapMetadata.Merge(existing, incoming);

            Assert.Equal("Existing", merged.MapName);
            Assert.True(merged.BeatSaberConvert);
            Assert.True(merged.Automapper);
            Assert.Equal(5, merged.PublishedAtTimestampSec);
            Assert.Single(merged.SupportedDifficulties!);
        }
    }
}
