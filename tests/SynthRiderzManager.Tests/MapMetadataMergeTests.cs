using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using SynthRiderzManager.Content;
using SynthRiderzManager.Content.Models;
using SynthRiderzManager.Core;
using Xunit;

namespace SynthRiderzManager.Tests
{
    [Collection("FileUtils")]
    public sealed class MapSearchMetadataMergeTests : IDisposable
    {
        private readonly string _directory;
        private readonly string _originalPersistentDirectory = FileUtils.OverridePersistentFolder;
        private readonly TestLogger _logger = new();

        public MapSearchMetadataMergeTests()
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
            var repo = new MapSearchMetadataRepo(_logger, useSynthriderz: false, useSynplicity: false);
            await repo.Initialize();
            repo.AddToCache(new MapSearchMetadata
            {
                FileName = "Song.synth",
                DownloadedPath = "/maps/song.synth",
                Hash = "hash-1",
                MapName = "First",
                Mapper = "Mapper",
                PublishedAtTimestampSec = 10,
            });

            repo.AddToCache(new MapSearchMetadata
            {
                FileName = "song.synth",
                MapName = "Second",
            }, overwriteExisting: true);

            MapSearchMetadata? merged = await repo.GetMetadataWithFallbacks(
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
            var existing = new MapSearchMetadata
            {
                FileName = "song.synth",
                MapName = "Existing",
                BeatSaberConvert = true,
                SupportedDifficulties = new() { "Hard" },
            };
            var incoming = new MapSearchMetadata
            {
                FileName = "song.synth",
                Automapper = true,
                PublishedAtTimestampSec = 5,
            };

            MapSearchMetadata merged = MapSearchMetadata.Merge(existing, incoming);

            Assert.Equal("Existing", merged.MapName);
            Assert.True(merged.BeatSaberConvert);
            Assert.True(merged.Automapper);
            Assert.Equal(5, merged.PublishedAtTimestampSec);
            Assert.Single(merged.SupportedDifficulties!);
        }
    }
}
