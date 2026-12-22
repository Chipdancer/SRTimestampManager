using System;
using System.IO;
using System.Threading.Tasks;
using SynthRiderzManager.Core;
using SynthRiderzManager.Core.Models;
using Xunit;

namespace SynthRiderzManager.Tests
{
    public sealed class VoteHistoryTests : IDisposable
    {
        private readonly string _directory;
        private readonly string _databasePath;
        private readonly TestLogger _logger = new();

        public VoteHistoryTests()
        {
            _directory = Path.Combine(
                Path.GetTempPath(),
                "srtimestamp-votes-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_directory);
            _databasePath = Path.Combine(_directory, "library.sqlite");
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
        public void RecordVoteObservation_CreatesIdentityAndDailyBucket()
        {
            var database = new LocalDatabase(_logger, _databasePath);
            var observedAt = new DateTime(2026, 12, 14, 12, 30, 0, DateTimeKind.Utc);

            Assert.True(database.RecordVoteObservation(
                CreateMap(upvotes: 40, downvotes: 10, downloads: 500, rating: "0.8"),
                ContentType.Map,
                observedAt));

            VoteIdentity identity = Assert.Single(database.GetVoteIdentitiesCopy("map:342"));
            Assert.Equal("map:342", identity.ContentKey);
            Assert.Equal(342, identity.SiteId);
            Assert.Equal(328, identity.SiteVersion);
            Assert.Equal("hash-342", identity.SiteHash);
            Assert.True(identity.IsCurrent);

            VoteHistoryBucket bucket = Assert.Single(database.GetVoteHistoryCopy("map:342"));
            Assert.Equal(new DateTime(2026, 12, 14, 0, 0, 0, DateTimeKind.Utc), bucket.BucketStartUtc);
            Assert.Equal(40, bucket.UpvoteCount);
            Assert.Equal(10, bucket.DownvoteCount);
            Assert.Equal(30, bucket.VoteDiff);
            Assert.Equal(500, bucket.DownloadCount);
            Assert.Equal(0.8, bucket.Rating);
        }

        [Fact]
        public void RecordVoteObservation_UpdatesTheSameDayAndSplitsANewVersion()
        {
            var database = new LocalDatabase(_logger, _databasePath);
            DateTime firstObserved = new(2026, 12, 14, 12, 0, 0, DateTimeKind.Utc);
            database.RecordVoteObservation(
                CreateMap(upvotes: 40, downvotes: 10, downloads: 500, rating: "0.8"),
                ContentType.Map,
                firstObserved);
            database.RecordVoteObservation(
                CreateMap(upvotes: 45, downvotes: 10, downloads: 520, rating: "0.82"),
                ContentType.Map,
                firstObserved.AddHours(2));

            VoteHistoryBucket bucket = Assert.Single(database.GetVoteHistoryCopy("map:342"));
            Assert.Equal(45, bucket.UpvoteCount);
            Assert.Equal(520, bucket.DownloadCount);

            MapItem updated = CreateMap(
                upvotes: 50,
                downvotes: 10,
                downloads: 600,
                rating: "0.85");
            updated.version = 329;
            updated.hash = "hash-329";
            updated.updated_at = "2026-12-15T08:00:00Z";
            database.RecordVoteObservation(
                updated,
                ContentType.Map,
                firstObserved.AddDays(1));

            Assert.Equal(2, database.GetVoteIdentitiesCopy("map:342").Count);
            Assert.Equal(2, database.GetVoteHistoryCopy("map:342").Count);
            VoteIdentity current = database.GetVoteIdentitiesCopy("map:342")[0];
            Assert.True(current.IsCurrent);
            Assert.Equal(329, current.SiteVersion);
        }

        [Fact]
        public async Task VoteHistory_PersistsWithTheSharedApiCache()
        {
            var database = new LocalDatabase(_logger, _databasePath);
            database.RecordVoteObservation(
                CreateMap(upvotes: 40, downvotes: 10, downloads: 500, rating: "0.8"),
                ContentType.Map,
                new DateTime(2026, 12, 14, 12, 0, 0, DateTimeKind.Utc));
            Assert.True(await database.Save(force: true));

            var loaded = new LocalDatabase(_logger, _databasePath);
            Assert.True(await loaded.LoadExisting());

            VoteHistoryBucket bucket = Assert.Single(loaded.GetVoteHistoryCopy("map:342"));
            Assert.Equal(40, bucket.UpvoteCount);
            Assert.Single(loaded.GetVoteIdentitiesCopy("map:342"));
        }

        [Fact]
        public void VoteIdentityKey_ChangesWithTheSiteVersion()
        {
            string first = VoteIdentityKey.Create("map:342", 328, "hash-1", null);
            string same = VoteIdentityKey.Create("map:342", 328, "hash-1", null);
            string updated = VoteIdentityKey.Create("map:342", 329, "hash-2", null);

            Assert.Equal(first, same);
            Assert.NotEqual(first, updated);
        }

        private static MapItem CreateMap(
            int upvotes,
            int downvotes,
            int downloads,
            string rating) =>
            new()
            {
                id = 342,
                version = 328,
                hash = "hash-342",
                updated_at = "2026-12-14T10:00:00Z",
                upvote_count = upvotes,
                downvote_count = downvotes,
                vote_diff = upvotes - downvotes,
                download_count = downloads,
                rating = rating,
            };
    }
}
