using System;
using System.IO;
using System.Threading.Tasks;
using SynthRiderzManager.Core;
using SynthRiderzManager.Core.Models;
using Xunit;

namespace SynthRiderzManager.Tests
{
    [Collection("FileUtils")]
    public sealed class ContentRootProbeTests : IDisposable
    {
        private readonly string _directory;
        private readonly TestLogger _logger = new();
        private readonly string _originalContentDirectory = FileUtils.OverrideSynthCustomContentDir;

        public ContentRootProbeTests()
        {
            _directory = Path.Combine(
                Path.GetTempPath(),
                "srtimestamp-root-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_directory);
        }

        public void Dispose()
        {
            FileUtils.OverrideSynthCustomContentDir = _originalContentDirectory;
            try
            {
                Directory.Delete(_directory, recursive: true);
            }
            catch (IOException)
            {
            }
        }

        [Fact]
        public void Probe_DetectsTimestampAndRenameSupportAndCleansUp()
        {
            Directory.CreateDirectory(Path.Combine(_directory, "Avatars"));

            ContentRootState state = ContentRootProbe.Probe(_directory, _logger);

            Assert.Equal(Path.GetFullPath(_directory), state.RootPath);
            Assert.Equal("classic", state.Layout);
            Assert.Equal(TimestampCapabilities.Supported, state.TimestampCapability);
            Assert.True(state.AtomicRenameSupported);
            Assert.NotNull(state.TimestampProbeAtUtc);
            Assert.Empty(Directory.GetFiles(_directory, ".srm-*-probe-*"));
        }

        [Fact]
        public async Task LocalDatabase_InvalidateContentRootStateForcesANewProbe()
        {
            string databasePath = Path.Combine(_directory, "library.sqlite");
            string contentRoot = Path.Combine(_directory, "SynthRidersUC");
            Directory.CreateDirectory(Path.Combine(contentRoot, "CustomAvatars"));
            var database = new LocalDatabase(_logger, databasePath);

            ContentRootState first = database.EnsureContentRootState(contentRoot);
            database.InvalidateContentRootState();
            Assert.Null(database.ContentRoot);

            ContentRootState second = database.EnsureContentRootState(contentRoot);

            Assert.NotSame(first, second);
            Assert.Equal(first.RootPath, second.RootPath);
            Assert.Equal(first.TimestampCapability, second.TimestampCapability);
        }

        [Fact]
        public async Task LocalDatabase_EnsureContentRootStatePersistsTheProbe()
        {
            string databasePath = Path.Combine(_directory, "library.sqlite");
            string contentRoot = Path.Combine(_directory, "SynthRidersUC");
            Directory.CreateDirectory(Path.Combine(contentRoot, "CustomAvatars"));
            var database = new LocalDatabase(_logger, databasePath);
            FileUtils.OverrideSynthCustomContentDir = contentRoot;

            ContentRootState state = database.EnsureContentRootState(contentRoot);
            Assert.True(await database.Save(force: true));

            var loaded = new LocalDatabase(_logger, databasePath);
            Assert.True(await loaded.LoadExisting());
            Assert.NotNull(loaded.ContentRoot);
            Assert.Equal(state.RootPath, loaded.ContentRoot!.RootPath);
            Assert.Equal("modern", loaded.ContentRoot.Layout);
        }
    }
}
