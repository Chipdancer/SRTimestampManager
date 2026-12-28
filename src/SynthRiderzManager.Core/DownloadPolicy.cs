using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Converters;
using SynthRiderzManager.Core.Models;

// Avoid annoying warnings in Unity
#nullable enable

namespace SynthRiderzManager.Core
{
    public static class PolicyReasonCodes
    {
        public const string UploaderBlocked = "uploader_blocked";
        public const string ContentBlocked = "content_blocked";
        public const string DownvoteRatio = "downvote_ratio";
        public const string MinimumUpvotes = "minimum_upvotes";
        public const string MinimumVoteDiff = "minimum_vote_diff";
        public const string MinimumDownloadCount = "minimum_download_count";
        public const string MinimumRating = "minimum_rating";
        public const string MapperUnknown = "mapper_unknown";
        public const string MapperNotStarred = "mapper_not_starred";
        public const string MapperNotHot = "mapper_not_hot";
    }

    public sealed record PolicyReason(string Code, string Message);

    public readonly record struct PolicyDecision(
        bool Allowed,
        bool Bypassed,
        bool Overridden,
        IReadOnlyList<PolicyReason> Reasons);

    public sealed class UploaderBlockEntry
    {
        public int UserId { get; set; }
        public string? Username { get; set; }

        [JsonProperty(ItemConverterType = typeof(StringEnumConverter))]
        public List<ContentType> ContentTypes { get; set; } = new();

        public string? Reason { get; set; }
    }

    public sealed class ContentBlockEntry
    {
        [JsonConverter(typeof(StringEnumConverter))]
        public ContentType ContentType { get; set; }

        public int ContentId { get; set; }
        public string? Reason { get; set; }
    }

    public sealed class DownloadPolicySettings
    {
        public int SchemaVersion { get; set; }
        public int? MinimumUpvoteCount { get; set; }
        public int? MinimumVoteDiff { get; set; }
        public int? MinimumDownloadCount { get; set; }
        public double? MinimumRating { get; set; }
        public double? MaximumDownvoteRatioPercent { get; set; }
        public bool RequireStarMapper { get; set; }
        public bool RequireHotMapper { get; set; }
        public bool SkipConvertsByDefault { get; set; }
        public bool SkipAutomapperByDefault { get; set; }

        [JsonConverter(typeof(StringEnumConverter))]
        public StagePlatformSelection? StagePlatforms { get; set; }

        [JsonConverter(typeof(StringEnumConverter))]
        public StageTemplateSelection? StageTemplates { get; set; }

        public List<UploaderBlockEntry> BlockedUploaders { get; set; } = new();
        public List<ContentBlockEntry> BlockedContent { get; set; } = new();

        public bool ResolveSkipConverts(bool? runOverride) =>
            runOverride ?? SkipConvertsByDefault;

        public bool ResolveSkipAutomapper(bool? runOverride) =>
            runOverride ?? SkipAutomapperByDefault;

        public void Normalize()
        {
            BlockedUploaders ??= new List<UploaderBlockEntry>();
            BlockedContent ??= new List<ContentBlockEntry>();
            if (MinimumUpvoteCount < 0)
            {
                MinimumUpvoteCount = null;
            }
            if (MinimumVoteDiff is < 0)
            {
                MinimumVoteDiff = null;
            }
            if (MinimumDownloadCount < 0)
            {
                MinimumDownloadCount = null;
            }
            if (MinimumRating is < 0)
            {
                MinimumRating = null;
            }
            if (MaximumDownvoteRatioPercent is < 0)
            {
                MaximumDownvoteRatioPercent = null;
            }
            else if (MaximumDownvoteRatioPercent > 100)
            {
                MaximumDownvoteRatioPercent = 100;
            }

            BlockedUploaders = BlockedUploaders
                .Where(entry => entry.UserId > 0 || !string.IsNullOrWhiteSpace(entry.Username))
                .Select(entry =>
                {
                    entry.ContentTypes = (entry.ContentTypes ?? new List<ContentType>())
                        .Distinct()
                        .ToList();
                    return entry;
                })
                .ToList();
            BlockedContent = BlockedContent
                .Where(entry => entry.ContentId > 0)
                .GroupBy(entry => (entry.ContentType, entry.ContentId))
                .Select(group => group.First())
                .ToList();
        }

        public bool IsUploaderBlocked(int userId, ContentType type) =>
            userId > 0 && BlockedUploaders.Any(entry =>
                entry.UserId == userId && AppliesTo(entry, type));

        public bool IsUploaderBlocked(string? username, ContentType type) =>
            !string.IsNullOrWhiteSpace(username) && BlockedUploaders.Any(entry =>
                !string.IsNullOrWhiteSpace(entry.Username) &&
                string.Equals(entry.Username, username, StringComparison.OrdinalIgnoreCase) &&
                AppliesTo(entry, type));

        public bool IsContentBlocked(ContentType type, int id) =>
            id > 0 && BlockedContent.Any(entry =>
                entry.ContentType == type && entry.ContentId == id);

        private static bool AppliesTo(UploaderBlockEntry entry, ContentType type) =>
            entry.ContentTypes == null ||
            entry.ContentTypes.Count == 0 ||
            entry.ContentTypes.Contains(type);
    }

    public sealed class DownloadPolicyOptions
    {
        public bool BypassPolicy { get; set; }
        public string? OverrideReason { get; set; }
        public HashSet<int> AllowedUploaderIds { get; } = new();
        public Dictionary<int, HashSet<ContentType>> AllowedUploaderTypes { get; } = new();
        public HashSet<string> AllowedContentKeys { get; } = new(StringComparer.OrdinalIgnoreCase);

        public bool HasOverrides =>
            BypassPolicy ||
            AllowedUploaderIds.Count > 0 ||
            AllowedUploaderTypes.Count > 0 ||
            AllowedContentKeys.Count > 0;

        public DownloadPolicyOptions WithoutBypass()
        {
            var copy = new DownloadPolicyOptions
            {
                OverrideReason = OverrideReason
            };
            copy.AllowedUploaderIds.UnionWith(AllowedUploaderIds);
            foreach (var pair in AllowedUploaderTypes)
            {
                copy.AllowedUploaderTypes[pair.Key] = new HashSet<ContentType>(pair.Value);
            }
            copy.AllowedContentKeys.UnionWith(AllowedContentKeys);
            return copy;
        }
    }

    public sealed class DownloadPolicy
    {
        private readonly DownloadPolicySettings _settings;

        public DownloadPolicy(DownloadPolicySettings? settings = null)
        {
            _settings = settings ?? new DownloadPolicySettings();
            _settings.Normalize();
        }

        public DownloadPolicySettings Settings => _settings;

        public PolicyDecision Evaluate(
            ContentItem item,
            ContentType type,
            DownloadPolicyOptions? options = null,
            MapperSnapshot? mapper = null)
        {
            options ??= new DownloadPolicyOptions();
            var reasons = new List<PolicyReason>();

            int? uploaderId = item.user?.id > 0 ? item.user.id : null;
            string? username = item.user?.username;
            if (string.IsNullOrWhiteSpace(username) && item is MapItem mapItem)
            {
                username = mapItem.mapper;
            }
            if ((uploaderId.HasValue && _settings.IsUploaderBlocked(uploaderId.Value, type)) ||
                _settings.IsUploaderBlocked(username, type))
            {
                string identity = uploaderId.HasValue ? $"user {uploaderId.Value}" : username ?? "unknown";
                reasons.Add(new PolicyReason(
                    PolicyReasonCodes.UploaderBlocked,
                    $"uploader blocked ({identity})"));
            }

            if (_settings.IsContentBlocked(type, item.id))
            {
                reasons.Add(new PolicyReason(
                    PolicyReasonCodes.ContentBlocked,
                    $"content blocked ({FormatContentKey(type, item.id)})"));
            }

            if (_settings.MaximumDownvoteRatioPercent is double maxRatio)
            {
                int totalVotes = item.upvote_count + item.downvote_count;
                if (totalVotes > 0)
                {
                    double ratio = item.downvote_count * 100.0 / totalVotes;
                    if (ratio > maxRatio)
                    {
                        reasons.Add(new PolicyReason(
                            PolicyReasonCodes.DownvoteRatio,
                            $"downvote ratio {ratio.ToString("0.#", CultureInfo.InvariantCulture)}% " +
                            $"({item.downvote_count}/{totalVotes})"));
                    }
                }
            }

            if (_settings.MinimumUpvoteCount is int minimumUpvotes &&
                item.upvote_count < minimumUpvotes)
            {
                reasons.Add(new PolicyReason(
                    PolicyReasonCodes.MinimumUpvotes,
                    $"below minimum upvotes ({item.upvote_count} < {minimumUpvotes})"));
            }

            if (_settings.MinimumVoteDiff is int minimumVoteDiff &&
                item.vote_diff < minimumVoteDiff)
            {
                reasons.Add(new PolicyReason(
                    PolicyReasonCodes.MinimumVoteDiff,
                    $"below minimum vote difference ({item.vote_diff} < {minimumVoteDiff})"));
            }

            if (_settings.MinimumDownloadCount is int minimumDownloads &&
                item.download_count < minimumDownloads)
            {
                reasons.Add(new PolicyReason(
                    PolicyReasonCodes.MinimumDownloadCount,
                    $"below minimum downloads ({item.download_count} < {minimumDownloads})"));
            }

            if (_settings.MinimumRating is double minimumRating)
            {
                if (!TryParseRating(item.rating, out double rating))
                {
                    reasons.Add(new PolicyReason(
                        PolicyReasonCodes.MinimumRating,
                        "rating unavailable"));
                }
                else if (rating < minimumRating)
                {
                    reasons.Add(new PolicyReason(
                        PolicyReasonCodes.MinimumRating,
                        $"below minimum rating ({rating.ToString("0.##", CultureInfo.InvariantCulture)} < " +
                        $"{minimumRating.ToString("0.##", CultureInfo.InvariantCulture)})"));
                }
            }

            if (type == ContentType.Map &&
                (_settings.RequireStarMapper || _settings.RequireHotMapper))
            {
                if (mapper == null)
                {
                    reasons.Add(new PolicyReason(
                        PolicyReasonCodes.MapperUnknown,
                        "mapper cache has no entry for this map"));
                }
                else
                {
                    string mapperName = mapper.Username ?? $"user {mapper.UserId}";
                    if (_settings.RequireStarMapper && !mapper.IsCurated)
                    {
                        reasons.Add(new PolicyReason(
                            PolicyReasonCodes.MapperNotStarred,
                            $"mapper {mapperName} is not a star mapper"));
                    }
                    if (_settings.RequireHotMapper && !mapper.IsHot)
                    {
                        reasons.Add(new PolicyReason(
                            PolicyReasonCodes.MapperNotHot,
                            $"mapper {mapperName} is not a hot mapper"));
                    }
                }
            }

            if (options.BypassPolicy)
            {
                return new PolicyDecision(true, true, false, reasons);
            }

            bool overridden = false;
            if (options.AllowedContentKeys.Contains(FormatContentKey(type, item.id)))
            {
                int removed = reasons.RemoveAll(reason =>
                    reason.Code == PolicyReasonCodes.ContentBlocked);
                overridden |= removed > 0;
            }
            bool uploaderAllowed = uploaderId.HasValue &&
                (options.AllowedUploaderIds.Contains(uploaderId.Value) ||
                 (options.AllowedUploaderTypes.TryGetValue(uploaderId.Value, out var allowedTypes) &&
                  allowedTypes.Contains(type)));
            if (uploaderAllowed)
            {
                int removed = reasons.RemoveAll(reason =>
                    reason.Code == PolicyReasonCodes.UploaderBlocked);
                overridden |= removed > 0;
            }

            return new PolicyDecision(reasons.Count == 0, false, overridden, reasons);
        }

        /// <summary>Stable key used for persistence and lookups.</summary>
        public static string FormatContentKey(ContentType type, int id) =>
            $"{type.ToString().ToLowerInvariant()}:{id}";

        public static string FormatContentTypeName(ContentType type) =>
            type == ContentType.Map ? "beatmap" : type.ToString().ToLowerInvariant();

        /// <summary>User-facing key; beatmaps use the same term as the API and help.</summary>
        public static string FormatContentKeyForDisplay(ContentType type, int id) =>
            $"{FormatContentTypeName(type)}:{id}";

        public static bool TryParseContentKey(
            string? value,
            out ContentType type,
            out int id)
        {
            type = default;
            id = 0;
            if (string.IsNullOrWhiteSpace(value))
            {
                return false;
            }

            int separator = value.LastIndexOf(':');
            if (separator <= 0 || separator == value.Length - 1)
            {
                return false;
            }

            return TryParseContentType(value[..separator], out type) &&
                   int.TryParse(value[(separator + 1)..], out id) &&
                   id > 0;
        }

        public static bool TryParseContentType(string? value, out ContentType type)
        {
            type = default;
            if (string.IsNullOrWhiteSpace(value))
            {
                return false;
            }

            string normalized = value.Trim().TrimEnd('s').ToLowerInvariant();
            if (normalized is "map" or "beatmap")
            {
                type = ContentType.Map;
                return true;
            }
            if (normalized == "stage")
            {
                type = ContentType.Stage;
                return true;
            }
            if (normalized == "avatar")
            {
                type = ContentType.Avatar;
                return true;
            }
            if (normalized == "playlist")
            {
                type = ContentType.Playlist;
                return true;
            }
            return false;
        }

        public static void LogReasons(
            ILogHandler logger,
            ContentType type,
            int id,
            IEnumerable<PolicyReason> reasons,
            string prefix)
        {
            foreach (PolicyReason reason in reasons)
            {
                string message = $"{prefix}: {type.ToString().ToLowerInvariant()} {id}: {reason.Message}";
                if (logger is IWarningLogHandler warningLogger)
                {
                    warningLogger.WarningLog(message);
                }
                else
                {
                    logger.DebugLog(message);
                }
            }
        }

        private static bool TryParseRating(string? rating, out double value) =>
            double.TryParse(
                rating,
                NumberStyles.Float,
                CultureInfo.InvariantCulture,
                out value);
    }

    public static class DownloadPolicyArguments
    {
        public static bool TryConsume(
            string[] args,
            ref int index,
            DownloadPolicyOptions options,
            out string? error)
        {
            error = null;
            string arg = args[index];
            if (arg.Equals("--allow-uploader", StringComparison.OrdinalIgnoreCase))
            {
                if (index + 1 >= args.Length ||
                    !int.TryParse(args[index + 1], out int uploaderId) ||
                    uploaderId <= 0)
                {
                    error = "--allow-uploader needs a positive site user ID.";
                    return true;
                }
                options.AllowedUploaderIds.Add(uploaderId);
                index++;
                if (index + 1 < args.Length &&
                    args[index + 1].Equals("--types", StringComparison.OrdinalIgnoreCase))
                {
                    if (index + 2 >= args.Length ||
                        !TryApplyUploaderTypes(args[index + 2], uploaderId, options))
                    {
                        error = "--types needs map, stage, avatar, playlist, or all.";
                        return true;
                    }
                    index += 2;
                }
                return true;
            }
            if (arg.StartsWith("--allow-uploader=", StringComparison.OrdinalIgnoreCase))
            {
                if (!int.TryParse(arg["--allow-uploader=".Length..], out int uploaderId) ||
                    uploaderId <= 0)
                {
                    error = "--allow-uploader needs a positive site user ID.";
                    return true;
                }
                options.AllowedUploaderIds.Add(uploaderId);
                if (index + 1 < args.Length &&
                    args[index + 1].Equals("--types", StringComparison.OrdinalIgnoreCase))
                {
                    if (index + 2 >= args.Length ||
                        !TryApplyUploaderTypes(args[index + 2], uploaderId, options))
                    {
                        error = "--types needs map, stage, avatar, playlist, or all.";
                        return true;
                    }
                    index += 2;
                }
                return true;
            }
            if (arg.Equals("--allow-content", StringComparison.OrdinalIgnoreCase))
            {
                if (index + 1 >= args.Length ||
                    !DownloadPolicy.TryParseContentKey(
                        args[index + 1],
                        out ContentType type,
                        out int id))
                {
                    error = "--allow-content needs <beatmap|stage|avatar|playlist>:<id>.";
                    return true;
                }
                options.AllowedContentKeys.Add(DownloadPolicy.FormatContentKey(type, id));
                index++;
                return true;
            }
            if (arg.StartsWith("--allow-content=", StringComparison.OrdinalIgnoreCase))
            {
                if (!DownloadPolicy.TryParseContentKey(
                        arg["--allow-content=".Length..],
                        out ContentType type,
                        out int id))
                {
                    error = "--allow-content needs <beatmap|stage|avatar|playlist>:<id>.";
                    return true;
                }
                options.AllowedContentKeys.Add(DownloadPolicy.FormatContentKey(type, id));
                return true;
            }
            if (arg.Equals("--override-policy", StringComparison.OrdinalIgnoreCase))
            {
                options.BypassPolicy = true;
                return true;
            }
            if (arg.Equals("--reason", StringComparison.OrdinalIgnoreCase))
            {
                if (index + 1 >= args.Length || string.IsNullOrWhiteSpace(args[index + 1]))
                {
                    error = "--reason needs a non-empty explanation.";
                    return true;
                }
                options.OverrideReason = args[++index];
                return true;
            }
            return false;
        }

        public static bool IsValid(DownloadPolicyOptions options) =>
            !options.BypassPolicy || !string.IsNullOrWhiteSpace(options.OverrideReason);

        private static bool TryApplyUploaderTypes(
            string value,
            int uploaderId,
            DownloadPolicyOptions options)
        {
            var types = new HashSet<ContentType>();
            foreach (string part in value.Split(
                         ',',
                         StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (part.Equals("all", StringComparison.OrdinalIgnoreCase))
                {
                    types.Clear();
                    options.AllowedUploaderTypes.Remove(uploaderId);
                    options.AllowedUploaderIds.Add(uploaderId);
                    return true;
                }
                if (!DownloadPolicy.TryParseContentType(part, out ContentType type))
                {
                    return false;
                }
                types.Add(type);
            }
            if (types.Count == 0)
            {
                return false;
            }
            options.AllowedUploaderIds.Remove(uploaderId);
            options.AllowedUploaderTypes[uploaderId] = types;
            return true;
        }
    }
}
