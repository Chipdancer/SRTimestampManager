using System.Collections.Generic;
using SynthRiderzManager.Core;
using SynthRiderzManager.Core.Models;
using Xunit;

namespace SynthRiderzManager.Tests
{
    public sealed class DownloadPolicyTests
    {
        [Fact]
        public void DefaultSkipFiltersCanBeOverriddenPerRun()
        {
            var settings = new DownloadPolicySettings
            {
                SkipConvertsByDefault = true,
                SkipAutomapperByDefault = true,
            };

            Assert.True(settings.ResolveSkipConverts(null));
            Assert.True(settings.ResolveSkipAutomapper(null));
            Assert.False(settings.ResolveSkipConverts(false));
            Assert.False(settings.ResolveSkipAutomapper(false));
            Assert.True(settings.ResolveSkipConverts(true));
            Assert.True(settings.ResolveSkipAutomapper(true));
        }

        [Fact]
        public void UploaderBlockIsScopedByContentType()
        {
            var settings = new DownloadPolicySettings();
            settings.BlockedUploaders.Add(new UploaderBlockEntry
            {
                UserId = 7,
                ContentTypes = new List<ContentType> { ContentType.Map },
            });
            var policy = new DownloadPolicy(settings);

            Assert.False(policy.Evaluate(CreateMap(), ContentType.Map).Allowed);
            Assert.True(policy.Evaluate(CreateMap(), ContentType.Stage).Allowed);
        }

        [Fact]
        public void UsernameBlockAppliesWhenTheSiteUserIsMissing()
        {
            var settings = new DownloadPolicySettings();
            settings.BlockedUploaders.Add(new UploaderBlockEntry
            {
                Username = "Fractal",
            });
            var policy = new DownloadPolicy(settings);
            MapItem map = CreateMap();
            map.user = null;
            map.mapper = "Fractal";

            PolicyDecision decision = policy.Evaluate(map, ContentType.Map);

            Assert.False(decision.Allowed);
            Assert.Contains(decision.Reasons, reason => reason.Code == PolicyReasonCodes.UploaderBlocked);
        }

        [Fact]
        public void StarMapperRequirementReportsTheMapperState()
        {
            var settings = new DownloadPolicySettings { RequireStarMapper = true };
            var policy = new DownloadPolicy(settings);
            MapItem map = CreateMap();
            map.mapper = "KuritsaDBS";

            PolicyDecision missing = policy.Evaluate(map, ContentType.Map);
            Assert.False(missing.Allowed);
            Assert.Contains(missing.Reasons, reason => reason.Code == PolicyReasonCodes.MapperUnknown);

            PolicyDecision notStarred = policy.Evaluate(
                map,
                ContentType.Map,
                mapper: new MapperSnapshot
                {
                    UserId = 21,
                    Username = "KuritsaDBS",
                    IsCurated = false,
                });
            Assert.False(notStarred.Allowed);
            Assert.Contains(
                notStarred.Reasons,
                reason => reason.Code == PolicyReasonCodes.MapperNotStarred);

            PolicyDecision starred = policy.Evaluate(
                map,
                ContentType.Map,
                mapper: new MapperSnapshot
                {
                    UserId = 21,
                    Username = "KuritsaDBS",
                    IsCurated = true,
                });
            Assert.True(starred.Allowed);
        }

        [Fact]
        public void HotMapperRequirementReportsTheMapperState()
        {
            var settings = new DownloadPolicySettings { RequireHotMapper = true };
            var policy = new DownloadPolicy(settings);
            MapItem map = CreateMap();

            PolicyDecision decision = policy.Evaluate(
                map,
                ContentType.Map,
                mapper: new MapperSnapshot
                {
                    UserId = 62,
                    Username = "fractal",
                    IsHot = false,
                });

            Assert.False(decision.Allowed);
            Assert.Contains(
                decision.Reasons,
                reason => reason.Code == PolicyReasonCodes.MapperNotHot);
        }

        [Fact]
        public void ContentBlockReportsTheContentKey()
        {
            var settings = new DownloadPolicySettings();
            settings.BlockedContent.Add(new ContentBlockEntry
            {
                ContentType = ContentType.Map,
                ContentId = 342,
            });
            var policy = new DownloadPolicy(settings);

            PolicyDecision decision = policy.Evaluate(CreateMap(342), ContentType.Map);

            Assert.False(decision.Allowed);
            Assert.Contains(decision.Reasons, reason => reason.Message.Contains("map:342"));
        }

        [Fact]
        public void ThresholdsReportEveryFailure()
        {
            var settings = new DownloadPolicySettings
            {
                MinimumUpvoteCount = 10,
                MinimumVoteDiff = 5,
                MinimumDownloadCount = 1000,
                MinimumRating = 0.8,
                MaximumDownvoteRatioPercent = 20,
            };
            var policy = new DownloadPolicy(settings);
            MapItem map = CreateMap(upvotes: 4, downvotes: 6, downloads: 20, rating: "0.2");

            PolicyDecision decision = policy.Evaluate(map, ContentType.Map);

            Assert.False(decision.Allowed);
            Assert.Contains(decision.Reasons, reason => reason.Code == PolicyReasonCodes.DownvoteRatio);
            Assert.Contains(decision.Reasons, reason => reason.Code == PolicyReasonCodes.MinimumUpvotes);
            Assert.Contains(decision.Reasons, reason => reason.Code == PolicyReasonCodes.MinimumVoteDiff);
            Assert.Contains(decision.Reasons, reason => reason.Code == PolicyReasonCodes.MinimumDownloadCount);
            Assert.Contains(decision.Reasons, reason => reason.Code == PolicyReasonCodes.MinimumRating);
        }

        [Fact]
        public void AllowUploaderAndContentOverrideOnlyTheirOwnBlocks()
        {
            var settings = new DownloadPolicySettings
            {
                MinimumUpvoteCount = 10,
            };
            settings.BlockedUploaders.Add(new UploaderBlockEntry { UserId = 7 });
            settings.BlockedContent.Add(new ContentBlockEntry
            {
                ContentType = ContentType.Map,
                ContentId = 1,
            });
            var policy = new DownloadPolicy(settings);
            var options = new DownloadPolicyOptions();
            options.AllowedUploaderIds.Add(7);
            options.AllowedContentKeys.Add("map:1");

            PolicyDecision decision = policy.Evaluate(CreateMap(upvotes: 1), ContentType.Map, options);

            Assert.False(decision.Allowed);
            Assert.True(decision.Overridden);
            Assert.DoesNotContain(decision.Reasons, reason => reason.Code == PolicyReasonCodes.UploaderBlocked);
            Assert.DoesNotContain(decision.Reasons, reason => reason.Code == PolicyReasonCodes.ContentBlocked);
            Assert.Contains(decision.Reasons, reason => reason.Code == PolicyReasonCodes.MinimumUpvotes);
        }

        [Fact]
        public void BypassAllowsButKeepsTheWouldFailReasons()
        {
            var settings = new DownloadPolicySettings();
            settings.BlockedUploaders.Add(new UploaderBlockEntry { UserId = 7 });
            var policy = new DownloadPolicy(settings);
            var options = new DownloadPolicyOptions { BypassPolicy = true };

            PolicyDecision decision = policy.Evaluate(CreateMap(), ContentType.Map, options);

            Assert.True(decision.Allowed);
            Assert.True(decision.Bypassed);
            Assert.Contains(decision.Reasons, reason => reason.Code == PolicyReasonCodes.UploaderBlocked);
        }

        [Fact]
        public void DefaultPolicyAllowsContent()
        {
            var policy = new DownloadPolicy();

            Assert.True(policy.Evaluate(CreateMap(), ContentType.Map).Allowed);
        }

        [Theory]
        [InlineData("map:342", ContentType.Map, 342)]
        [InlineData("stages:7", ContentType.Stage, 7)]
        [InlineData("avatar:12", ContentType.Avatar, 12)]
        [InlineData("playlists:9", ContentType.Playlist, 9)]
        public void ContentKeysParse(string value, ContentType type, int id)
        {
            Assert.True(DownloadPolicy.TryParseContentKey(value, out ContentType parsedType, out int parsedId));
            Assert.Equal(type, parsedType);
            Assert.Equal(id, parsedId);
        }

        [Theory]
        [InlineData("")]
        [InlineData("map")]
        [InlineData("unknown:1")]
        [InlineData("map:0")]
        [InlineData("map:not-an-id")]
        public void InvalidContentKeysAreRejected(string value)
        {
            Assert.False(DownloadPolicy.TryParseContentKey(value, out _, out _));
        }

        [Fact]
        public void PolicyArgumentsParseOverrides()
        {
            var options = new DownloadPolicyOptions();
            string[] args =
            {
                "--allow-uploader", "7",
                "--allow-content=map:342",
                "--override-policy",
                "--reason", "manual review",
            };

            for (int i = 0; i < args.Length; i++)
            {
                Assert.True(DownloadPolicyArguments.TryConsume(args, ref i, options, out string? error));
                Assert.Null(error);
            }

            Assert.Contains(7, options.AllowedUploaderIds);
            Assert.Contains("map:342", options.AllowedContentKeys);
            Assert.True(options.BypassPolicy);
            Assert.Equal("manual review", options.OverrideReason);
            Assert.True(DownloadPolicyArguments.IsValid(options));
        }

        [Fact]
        public void UploaderAllowCanBeScopedByContentType()
        {
            var settings = new DownloadPolicySettings();
            settings.BlockedUploaders.Add(new UploaderBlockEntry { UserId = 7 });
            var options = new DownloadPolicyOptions();
            string[] args = { "--allow-uploader", "7", "--types", "stages" };
            for (int i = 0; i < args.Length; i++)
            {
                Assert.True(DownloadPolicyArguments.TryConsume(args, ref i, options, out string? error));
                Assert.Null(error);
            }
            var policy = new DownloadPolicy(settings);

            Assert.False(policy.Evaluate(CreateMap(), ContentType.Map, options).Allowed);
            Assert.True(policy.Evaluate(CreateMap(), ContentType.Stage, options).Allowed);
        }

        [Fact]
        public void OverrideRequiresAReason()
        {
            var options = new DownloadPolicyOptions { BypassPolicy = true };

            Assert.False(DownloadPolicyArguments.IsValid(options));
        }

        private static MapItem CreateMap(
            int id = 1,
            int upvotes = 10,
            int downvotes = 0,
            int downloads = 100,
            string rating = "0.8") =>
            new()
            {
                id = id,
                user = new User { id = 7, username = "uploader" },
                mapper = "uploader",
                upvote_count = upvotes,
                downvote_count = downvotes,
                vote_diff = upvotes - downvotes,
                download_count = downloads,
                rating = rating,
                hash = "hash",
                filename = $"{id}.synth",
            };
    }
}
