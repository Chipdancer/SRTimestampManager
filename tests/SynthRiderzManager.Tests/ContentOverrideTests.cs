using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using SynthRiderzManager.Core;
using SynthRiderzManager.Core.Models;
using Xunit;

namespace SynthRiderzManager.Tests
{
    [Collection("FileUtils")]
    public sealed class ContentOverrideTests : IDisposable
    {
        private readonly string _directory;
        private readonly string _originalContentDirectory = FileUtils.OverrideSynthCustomContentDir;
        private readonly string _originalPersistentDirectory = FileUtils.OverridePersistentFolder;
        private readonly TestLogger _logger = new();

        public ContentOverrideTests()
        {
            _directory = Path.Combine(
                Path.GetTempPath(),
                "srtimestamp-overrides-" + Guid.NewGuid().ToString("N"));
            string synthRoot = Path.Combine(_directory, "SynthRidersUC");
            Directory.CreateDirectory(Path.Combine(synthRoot, "CustomSongs"));
            Directory.CreateDirectory(Path.Combine(_directory, "persistent"));
            FileUtils.OverrideSynthCustomContentDir = synthRoot;
            FileUtils.OverridePersistentFolder = Path.Combine(_directory, "persistent");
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
        public async Task OverrideReplacesTitleAndMapperAndSurvivesReload()
        {
            var database = new LocalDatabase(_logger);
            database.RecordContentMetadata(new ContentMetadataSnapshot
            {
                ContentKey = "map:42",
                ContentType = ContentType.Map,
                SiteId = 42,
                Title = "Original Title",
                Mapper = "Original Mapper",
            });
            Assert.True(database.SetContentOverride(new ContentOverride
            {
                ContentType = ContentType.Map,
                SiteId = 42,
                Title = "Corrected Title",
                Mapper = "Corrected Mapper",
            }));
            Assert.True(await database.Save());

            var loaded = new LocalDatabase(_logger);
            Assert.True(await loaded.LoadExisting());
            ContentMetadataSnapshot? metadata = loaded.GetContentMetadata("map:42");
            Assert.NotNull(metadata);
            Assert.Equal("Corrected Title", metadata!.Title);
            Assert.Equal("Corrected Mapper", metadata.Mapper);

            Assert.True(loaded.ClearContentOverride(ContentType.Map, 42));
            metadata = loaded.GetContentMetadata("map:42");
            Assert.Equal("Original Title", metadata!.Title);
            Assert.Equal("Original Mapper", metadata.Mapper);
        }

        [Fact]
        public void OverrideOnlyChangesTheFieldsItSupplies()
        {
            var database = new LocalDatabase(_logger);
            database.RecordContentMetadata(new ContentMetadataSnapshot
            {
                ContentKey = "map:42",
                ContentType = ContentType.Map,
                SiteId = 42,
                Title = "Original Title",
                Mapper = "Original Mapper",
            });

            database.SetContentOverride(new ContentOverride
            {
                ContentType = ContentType.Map,
                SiteId = 42,
                Title = "Corrected Title",
            });

            ContentMetadataSnapshot? metadata = database.GetContentMetadata("map:42");
            Assert.Equal("Corrected Title", metadata!.Title);
            Assert.Equal("Original Mapper", metadata.Mapper);
        }

        [Fact]
        public void CachedApiMapsUseTheOverride()
        {
            var manager = new CustomFileManager(_logger);
            manager.db.SetContentOverride(new ContentOverride
            {
                ContentType = ContentType.Map,
                SiteId = 42,
                Title = "Corrected Title",
                Mapper = "Corrected Mapper",
            });

            manager.CacheApiMapMetadata(new[]
            {
                new MapItem
                {
                    id = 42,
                    title = "Original Title",
                    mapper = "Original Mapper",
                    published = true,
                    filename = "42-song.synth",
                },
            });

            MapItem inMemory = manager.GetCachedApiMapMetadata().Single();
            Assert.Equal("Corrected Title", inMemory.title);
            Assert.Equal("Corrected Mapper", inMemory.mapper);

            MapItem fromCache = manager.GetCachedApiMapMetadataFromCache().Single();
            Assert.Equal("Corrected Title", fromCache.title);
            Assert.Equal("Corrected Mapper", fromCache.mapper);

            manager.db.ClearContentOverride(ContentType.Map, 42);
            Assert.Equal("Original Title", manager.GetCachedApiMapMetadata().Single().title);
            Assert.Equal("Original Title", manager.GetCachedApiMapMetadataFromCache().Single().title);
        }
    }
}
