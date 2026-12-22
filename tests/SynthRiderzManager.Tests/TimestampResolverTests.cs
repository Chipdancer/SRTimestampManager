using System;
using System.IO;
using System.Threading.Tasks;
using SynthRiderzManager.Core;
using SynthRiderzManager.Core.Models;
using Xunit;

namespace SynthRiderzManager.Tests
{
    [Collection("FileUtils")]
    public sealed class TimestampResolverTests : IDisposable
    {
        private readonly string _directory;
        private readonly string _originalContentDirectory = FileUtils.OverrideSynthCustomContentDir;
        private readonly string _originalPersistentDirectory = FileUtils.OverridePersistentFolder;
        private readonly TestLogger _logger = new();

        public TimestampResolverTests()
        {
            _directory = Path.Combine(
                Path.GetTempPath(),
                "srtimestamp-resolver-" + Guid.NewGuid().ToString("N"));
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
        public async Task ResolvePinsTheFirstTimestampAcrossReloads()
        {
            var first = new DateTime(2024, 6, 1, 12, 0, 0, DateTimeKind.Utc);
            var second = new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            var database = new LocalDatabase(_logger);
            var state = new TimestampState { SitePublishedAtUtc = first };

            DateTime? resolved = TimestampResolver.Resolve(
                database,
                ContentType.Map,
                42,
                "hash-42",
                "42-song.synth",
                state);

            Assert.Equal(first, resolved);
            Assert.Equal(first, state.DesiredTimestampUtc);
            Assert.Equal(TimestampSources.SitePublishedAt, state.DesiredTimestampSource);
            Assert.True(await database.Save());

            var loaded = new LocalDatabase(_logger);
            Assert.True(await loaded.LoadExisting());
            var laterState = new TimestampState
            {
                SitePublishedAtUtc = second,
                CdnLastModifiedUtc = second,
            };

            DateTime? resolvedAgain = TimestampResolver.Resolve(
                loaded,
                ContentType.Map,
                42,
                "hash-42",
                "42-song.synth",
                laterState);

            Assert.Equal(first, resolvedAgain);
            Assert.Equal(first, laterState.DesiredTimestampUtc);
            Assert.Equal(TimestampSources.SitePublishedAt, laterState.DesiredTimestampSource);
        }

        [Fact]
        public void DifferentVersionsOfTheSameMapGetSeparateTimestamps()
        {
            var database = new LocalDatabase(_logger);
            var first = new TimestampState
            {
                CdnLastModifiedUtc = new DateTime(2022, 4, 1, 0, 0, 0, DateTimeKind.Utc),
            };
            var second = new TimestampState
            {
                SitePublishedAtUtc = new DateTime(2024, 6, 1, 12, 0, 0, DateTimeKind.Utc),
            };

            DateTime? firstResolved = TimestampResolver.Resolve(
                database,
                ContentType.Map,
                42,
                "hash-42",
                "42-v1-song.synth",
                first,
                preferCdnLastModified: true);
            DateTime? secondResolved = TimestampResolver.Resolve(
                database,
                ContentType.Map,
                42,
                "hash-42",
                "42-v2-song.synth",
                second);

            Assert.Equal(new DateTime(2022, 4, 1, 0, 0, 0, DateTimeKind.Utc), firstResolved);
            Assert.Equal(new DateTime(2024, 6, 1, 12, 0, 0, DateTimeKind.Utc), secondResolved);
        }
    }
}
