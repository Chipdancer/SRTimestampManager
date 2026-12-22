using System;
using System.IO;
using System.Threading.Tasks;
using SRTimestampLib;
using SRTimestampLib.Models;
using Xunit;

namespace SRTimestampLib.Tests
{
    public sealed class DownloadPolicyStoreTests : IDisposable
    {
        private readonly string _directory;
        private readonly string _path;
        private readonly TestLogger _logger = new();

        public DownloadPolicyStoreTests()
        {
            _directory = Path.Combine(Path.GetTempPath(), "srtimestamp-policy-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_directory);
            _path = Path.Combine(_directory, "policy.json");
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
        public async Task PolicyRoundTripsAndPreservesContentTypeScopes()
        {
            DownloadPolicyStore store = await DownloadPolicyStore.LoadAsync(_logger, _path);
            Assert.True(store.BlockUploader(
                7,
                "uploader",
                new[] { ContentType.Map, ContentType.Stage },
                "bad actor"));
            Assert.True(store.BlockContent(ContentType.Map, 342, "broken"));
            store.Settings.MinimumUpvoteCount = 5;
            store.Settings.SkipConvertsByDefault = true;
            store.Settings.SkipAutomapperByDefault = true;
            Assert.True(await store.SaveAsync());

            DownloadPolicyStore loaded = await DownloadPolicyStore.LoadAsync(_logger, _path);

            Assert.True(loaded.Settings.IsUploaderBlocked(7, ContentType.Map));
            Assert.True(loaded.Settings.IsUploaderBlocked(7, ContentType.Stage));
            Assert.False(loaded.Settings.IsUploaderBlocked(7, ContentType.Avatar));
            Assert.True(loaded.Settings.IsContentBlocked(ContentType.Map, 342));
            Assert.Equal(5, loaded.Settings.MinimumUpvoteCount);
            Assert.True(loaded.Settings.SkipConvertsByDefault);
            Assert.True(loaded.Settings.SkipAutomapperByDefault);
        }

        [Fact]
        public async Task BlockingAllThenUnblockingOneTypeLeavesTheOthers()
        {
            DownloadPolicyStore store = await DownloadPolicyStore.LoadAsync(_logger, _path);
            Assert.True(store.BlockUploader(7, null, null, null));

            Assert.True(store.UnblockUploader(7, null, new[] { ContentType.Stage }));

            Assert.True(store.Settings.IsUploaderBlocked(7, ContentType.Map));
            Assert.False(store.Settings.IsUploaderBlocked(7, ContentType.Stage));
            Assert.True(store.Settings.IsUploaderBlocked(7, ContentType.Avatar));
        }

        [Fact]
        public async Task BlockingSpecificTypesThenAllExpandsTheScope()
        {
            DownloadPolicyStore store = await DownloadPolicyStore.LoadAsync(_logger, _path);
            Assert.True(store.BlockUploader(7, null, new[] { ContentType.Map }, null));

            Assert.True(store.BlockUploader(7, null, null, null));

            Assert.True(store.Settings.IsUploaderBlocked(7, ContentType.Playlist));
            Assert.Empty(store.Settings.BlockedUploaders[0].ContentTypes);
        }

        [Fact]
        public async Task ContentBlocksCanBeRemoved()
        {
            DownloadPolicyStore store = await DownloadPolicyStore.LoadAsync(_logger, _path);
            Assert.True(store.BlockContent(ContentType.Stage, 12, null));

            Assert.True(store.UnblockContent(ContentType.Stage, 12));
            Assert.False(store.Settings.IsContentBlocked(ContentType.Stage, 12));
        }

        [Fact]
        public async Task InvalidJsonFallsBackToTheDefaultPolicy()
        {
            await File.WriteAllTextAsync(_path, "{not-json");

            DownloadPolicyStore store = await DownloadPolicyStore.LoadAsync(_logger, _path);

            Assert.Empty(store.Settings.BlockedUploaders);
            Assert.Empty(store.Settings.BlockedContent);
        }
    }
}
