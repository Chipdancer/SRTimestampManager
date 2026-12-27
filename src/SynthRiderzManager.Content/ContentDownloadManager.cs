using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SynthRiderzManager.Core;
using SynthRiderzManager.Core.Models;

// Avoid annoying warnings in Unity
#nullable enable

namespace SynthRiderzManager.Content
{
    public readonly record struct ContentDownloadResult(
        bool Success,
        int Found,
        int Downloaded,
        int Failed,
        int Skipped,
        int Planned,
        int PolicySkipped,
        int Refreshed = 0,
        int Reused = 0,
        int LegacySkipped = 0,
        int PlatformSkipped = 0);

    /// <summary>
    /// Downloads stages, avatars, and playlists from their bare-array API collections.
    /// Maps stay on the map download path because they use a paged envelope and policy.
    /// </summary>
    public sealed class ContentDownloadManager
    {
        private static readonly char[] InvalidFileNameChars = "<>:\"/\\|?*".ToCharArray();

        private readonly ContentApiSource _contentApiSource;
        private readonly ILogHandler _logger;
        private readonly DownloadPolicy? _downloadPolicy;
        private readonly DownloadPolicyOptions _policyOptions;
        private readonly LocalDatabase? _database;
        private readonly CustomFileManager? _customFileManager;

        public ContentDownloadManager(
            ILogHandler logger,
            ContentApiSource? contentApiSource = null,
            DownloadPolicy? downloadPolicy = null,
            DownloadPolicyOptions? policyOptions = null,
            LocalDatabase? database = null,
            CustomFileManager? customFileManager = null)
        {
            _logger = logger;
            _contentApiSource = contentApiSource ?? new ContentApiSource();
            _downloadPolicy = downloadPolicy;
            _policyOptions = policyOptions ?? new DownloadPolicyOptions();
            _database = database;
            _customFileManager = customFileManager;
        }

        public async Task<ContentDownloadResult> DownloadAsync(
            ContentType type,
            bool includeUnpublished,
            bool dryRun,
            CancellationToken cancellationToken,
            int timeoutSec = 60,
            bool bypassPolicy = false,
            bool recheckRemoved = false,
            bool updateExistingTimestamps = false,
            int? startId = null,
            int? endId = null,
            StagePlatformSelection stagePlatforms = StagePlatformSelection.Pc,
            StagePlatformSelection legacyStagePlatforms = StagePlatformSelection.None,
            StageTemplateSelection? stageTemplates = null)
        {
            if (type == ContentType.Map)
            {
                throw new ArgumentException("Maps use the map download path", nameof(type));
            }

            List<ContentItem>? items = type switch
            {
                ContentType.Stage => (await _contentApiSource.GetItemsAsync<StageItem>(
                    type,
                    _logger,
                    cancellationToken,
                    timeoutSec))?.Cast<ContentItem>().ToList(),
                ContentType.Avatar => (await _contentApiSource.GetItemsAsync<AvatarItem>(
                    type,
                    _logger,
                    cancellationToken,
                    timeoutSec))?.Cast<ContentItem>().ToList(),
                ContentType.Playlist => (await _contentApiSource.GetItemsAsync<PlaylistItem>(
                    type,
                    _logger,
                    cancellationToken,
                    timeoutSec))?.Cast<ContentItem>().ToList(),
                _ => null,
            };
            if (items == null)
            {
                return new ContentDownloadResult(false, 0, 0, 1, 0, 0, 0);
            }

            items = items
                .Where(item => !startId.HasValue || item.id >= startId.Value)
                .Where(item => !endId.HasValue || item.id <= endId.Value)
                .ToList();

            if (recheckRemoved)
            {
                _database?.ClearContentTombstones(type);
            }

            DateTime fetchedAtUtc = DateTime.UtcNow;
            foreach (ContentItem item in items.Where(item => item.id > 0))
            {
                _database?.RecordContentMetadata(
                    ContentMetadataSnapshot.FromContentItem(item, type, fetchedAtUtc));
            }

            var eligible = items
                .Where(item => item.id > 0 && (includeUnpublished || item.Status == ContentStatus.Published))
                .ToList();
            int skipped = items.Count(item =>
                item.id > 0 && !includeUnpublished && item.Status != ContentStatus.Published);
            string targetDirectory = GetTargetDirectory(type);
            if (!dryRun)
            {
                Directory.CreateDirectory(targetDirectory);
                if (_database != null)
                {
                    ContentFileReconcileResult reconciliation =
                        await ContentFileReconciler.ReconcileAsync(
                            _database,
                            type,
                            targetDirectory,
                            _logger,
                            cancellationToken);
                    if (reconciliation.Renamed > 0 ||
                        reconciliation.Unmanaged > 0 ||
                        reconciliation.Duplicates > 0 ||
                        reconciliation.Removed > 0)
                    {
                        _logger.DebugLog(
                            $"Content reconciliation: {reconciliation.Renamed} renamed, " +
                            $"{reconciliation.Unmanaged} unmanaged, " +
                            $"{reconciliation.Duplicates} duplicate, " +
                            $"{reconciliation.Removed} removed.");
                    }
                }
            }

            int downloaded = 0;
            int failed = 0;
            int planned = 0;
            int policySkipped = 0;
            int reused = 0;
            int legacySkipped = 0;
            int platformSkipped = 0;
            int refreshed = 0;
            var contentRecords = new List<ContentFileRecord>();
            var progressLogger = _logger as IProgressLogHandler;
            int processed = 0;
            string typeLabel = type.ToString().ToLowerInvariant();
            if (progressLogger != null)
            {
                progressLogger.ProgressLog($"Processing {typeLabel} content...", 0);
                progressLogger.ProgressLog(
                    $"0/{NumberFormatter.FormatCount(eligible.Count)} {typeLabel} items",
                    1);
            }
            try
            {
                foreach (ContentItem item in eligible)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    processed++;
                    if (progressLogger != null)
                    {
                        progressLogger.ProgressLog(
                            $"Processing {typeLabel} {item.id}...",
                            0);
                        progressLogger.ProgressLog(
                            $"{NumberFormatter.FormatCount(processed)}/" +
                            $"{NumberFormatter.FormatCount(eligible.Count)}: " +
                            $"{typeLabel} {item.id}",
                            1);
                    }
                    _database?.RecordVoteObservation(item, type, DateTime.UtcNow);
                    if (_downloadPolicy != null)
                    {
                        PolicyDecision decision = _downloadPolicy.Evaluate(item, type, _policyOptions);
                        if (bypassPolicy)
                        {
                            if (decision.Reasons.Count > 0)
                            {
                                DownloadPolicy.LogReasons(
                                    _logger,
                                    type,
                                    item.id,
                                    decision.Reasons,
                                    "Would have failed policy");
                            }
                        }
                        else if (decision.Bypassed)
                        {
                            if (decision.Reasons.Count > 0)
                            {
                                DownloadPolicy.LogReasons(
                                    _logger,
                                    type,
                                    item.id,
                                    decision.Reasons,
                                    "Policy overridden");
                            }
                        }
                        else if (!decision.Allowed)
                        {
                            DownloadPolicy.LogReasons(
                                _logger,
                                type,
                                item.id,
                                decision.Reasons,
                                "Skipped by policy");
                            policySkipped++;
                            continue;
                        }
                    }

                    List<ContentDownloadTarget> targets = BuildDownloadTargets(
                        type,
                        item,
                        targetDirectory,
                        stagePlatforms,
                        legacyStagePlatforms,
                        stageTemplates);
                    if (targets.Count == 0)
                    {
                        if (item is StageItem { legacy: true })
                        {
                            legacySkipped++;
                        }
                        else
                        {
                            platformSkipped++;
                        }
                        continue;
                    }

                    foreach (ContentDownloadTarget target in targets)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        InstalledContentResolution installed = ResolveInstalledContent(
                            type,
                            item,
                            targetDirectory,
                            target.StagePlatform,
                            target.FileSize);
                        if (installed.ReusePath != null)
                        {
                            if (!dryRun)
                            {
                                refreshed += RefreshInstalledTimestamps(
                                    type,
                                    item,
                                    contentRecords);
                            }
                            reused++;
                            continue;
                        }

                        if (dryRun)
                        {
                            string plannedName = GetCanonicalFileName(
                                    type,
                                    target.Item,
                                    target.SourceFileName) ??
                                target.SourceFileName ??
                                "server filename";
                            _logger.DebugLog(
                                $"Dry run: would download {DescribeTarget(target)} " +
                                $"as {plannedName}.");
                            planned++;
                            continue;
                        }

                        TargetDownloadOutcome outcome = await DownloadTargetAsync(
                            type,
                            target,
                            targetDirectory,
                            timeoutSec,
                            installed,
                            contentRecords,
                            cancellationToken);
                        switch (outcome)
                        {
                            case TargetDownloadOutcome.Downloaded:
                                downloaded++;
                                break;
                            case TargetDownloadOutcome.LegacySkipped:
                                legacySkipped++;
                                break;
                            default:
                                failed++;
                                break;
                        }
                    }
                }
            }
            finally
            {
                progressLogger?.CompleteProgressLog();
            }

            if (updateExistingTimestamps && !dryRun)
            {
                if (progressLogger != null)
                {
                    progressLogger.ProgressLog("Refreshing installed content timestamps...", 0);
                    progressLogger.ProgressLog("", 1);
                }
                refreshed = RefreshInstalledContentTimestamps(
                    items,
                    type,
                    contentRecords,
                    cancellationToken);
                progressLogger?.CompleteProgressLog();
            }

            if (!dryRun && _customFileManager != null && contentRecords.Count > 0)
            {
                _customFileManager.UpdateSynthDbContentTimestamps(
                    contentRecords,
                    cancellationToken);
            }

            return new ContentDownloadResult(
                failed == 0,
                eligible.Count,
                downloaded,
                failed,
                skipped,
                planned,
                policySkipped,
                refreshed,
                reused,
                legacySkipped,
                platformSkipped);
        }

        private List<ContentDownloadTarget> BuildDownloadTargets(
            ContentType type,
            ContentItem item,
            string targetDirectory,
            StagePlatformSelection stagePlatforms,
            StagePlatformSelection legacyStagePlatforms,
            StageTemplateSelection? stageTemplates)
        {
            if (type != ContentType.Stage || item is not StageItem stage)
            {
                Uri? itemUri = GetDownloadUri(type, item);
                return itemUri == null
                    ? new List<ContentDownloadTarget>()
                    : new List<ContentDownloadTarget>
                    {
                        new(item, itemUri, null, null, false, 0, 0, null),
                    };
            }

            var targets = new List<ContentDownloadTarget>();
            StageTemplateSelection templates = stageTemplates ??
                (legacyStagePlatforms != StagePlatformSelection.None
                    ? StageTemplateSelection.All
                    : StageTemplateSelection.Current);
            StagePlatformSelection legacyPlatforms =
                legacyStagePlatforms != StagePlatformSelection.None
                    ? legacyStagePlatforms
                    : stagePlatforms;
            if (stage.legacy)
            {
                if (templates.IncludesLegacy())
                {
                    AddStageTargets(targets, stage, legacyPlatforms, legacy: true);
                }
            }
            else
            {
                if (templates.IncludesCurrent())
                {
                    AddStageTargets(targets, stage, stagePlatforms, legacy: false);
                }
                if (templates.IncludesLegacy())
                {
                    AddStageTargets(targets, stage, legacyPlatforms, legacy: true);
                }
            }

            return targets
                .GroupBy(
                    target => target.DownloadUri?.AbsoluteUri ??
                        $"{target.StagePlatform}|{target.SourceFileName}",
                    StringComparer.OrdinalIgnoreCase)
                .Select(group => group.First())
                .ToList();
        }

        private void AddStageTargets(
            List<ContentDownloadTarget> targets,
            StageItem stage,
            StagePlatformSelection selection,
            bool legacy)
        {
            if (selection.IncludesPc())
            {
                AddStageTarget(targets, stage, "PC", legacy);
            }
            if (selection.IncludesQuest())
            {
                AddStageTarget(targets, stage, "Quest", legacy);
            }
        }

        private void AddStageTarget(
            List<ContentDownloadTarget> targets,
            StageItem stage,
            string platform,
            bool legacy)
        {
            StageFileReference? selected = SelectStageFile(stage, platform, legacy);
            if (selected != null)
            {
                Uri? fileUri = GetStageFileUri(stage, selected);
                if (fileUri != null)
                {
                    targets.Add(new ContentDownloadTarget(
                        stage,
                        fileUri,
                        BuildTargetSourceName(selected),
                        platform,
                        legacy,
                        selected.file?.filesize ?? 0,
                        selected.version,
                        selected.mode));
                    return;
                }
                _logger.ErrorLog(
                    $"No download URL for {DescribeStage(stage)} {platform} file.");
                return;
            }

            if (!legacy && platform == "PC")
            {
                Uri? itemUri = GetDownloadUri(ContentType.Stage, stage);
                if (itemUri != null)
                {
                    targets.Add(new ContentDownloadTarget(
                        stage, itemUri, null, platform, false, 0, 0, null));
                    return;
                }
            }

            _logger.DebugLog(
                $"No {platform} {(legacy ? "legacy" : "current")} stage file for " +
                $"{DescribeStage(stage)}.");
        }

        private static StageFileReference? SelectStageFile(
            StageItem stage,
            string platform,
            bool legacy)
        {
            List<StageFileReference> all = (stage.files ?? new List<StageFileReference>())
                .Where(file => file.file != null)
                .Where(file => string.Equals(file.platform, platform, StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (all.Count == 0)
            {
                return null;
            }

            List<StageFileReference> candidates = all
                .Where(file => IsLegacyStageFile(stage, file) == legacy)
                .ToList();
            if (candidates.Count == 0 && !legacy)
            {
                candidates = all;
            }
            if (candidates.Count == 0)
            {
                return null;
            }

            string[] preferredExtensions = (platform, legacy) switch
            {
                ("PC", false) => new[] { ".stage" },
                ("PC", true) => new[] { ".stage", ".spinstage" },
                ("Quest", false) => new[] { ".stagedroid" },
                ("Quest", true) => new[] { ".stagequest", ".spinstagequest" },
                _ => Array.Empty<string>(),
            };
            List<StageFileReference> preferred = candidates
                .Where(file => preferredExtensions.Contains(
                    GetStageFileExtension(file),
                    StringComparer.OrdinalIgnoreCase))
                .ToList();
            return (preferred.Count > 0 ? preferred : candidates)
                .OrderByDescending(file => file.version)
                .ThenByDescending(file => ParseTimestamp(file.created_at))
                .First();
        }

        private static bool IsLegacyStageFile(StageItem stage, StageFileReference file)
        {
            if (stage.legacy)
            {
                return true;
            }

            string extension = GetStageFileExtension(file);
            if (extension is ".stagequest" or ".spinstage" or ".spinstagequest")
            {
                return true;
            }
            if (extension == ".stagedroid")
            {
                return false;
            }

            return file.version <= 1;
        }

        private static string? BuildTargetSourceName(StageFileReference file)
        {
            string? source = file.file?.filename_original ?? file.file?.filename ?? file.filename;
            if (string.IsNullOrWhiteSpace(source))
            {
                return source;
            }

            string extension = Path.GetExtension(source);
            string stem = Path.GetFileNameWithoutExtension(source);
            if (file.version > 0 && !HasVersionSuffix(stem, file.version))
            {
                stem += $"-v{file.version}";
            }
            if (string.Equals(file.mode, "spin", StringComparison.OrdinalIgnoreCase) &&
                extension is not (".spinstage" or ".spinstagequest"))
            {
                stem += "-Spin-Mode";
            }

            return stem + extension;
        }

        private static string GetStageFileExtension(StageFileReference file)
        {
            string name = file.file?.filename ?? file.file?.filename_original ?? "";
            string extension = Path.GetExtension(name);
            return string.IsNullOrEmpty(extension)
                ? file.file?.extension ?? ""
                : extension;
        }

        private static DateTime ParseTimestamp(string? value) =>
            DateTimeOffset.TryParse(value, out DateTimeOffset parsed)
                ? parsed.UtcDateTime
                : DateTime.MinValue;

        private static bool HasVersionSuffix(string stem, int version) =>
            MapVersionHelper.GetFileVersion(stem) == version ||
            stem.EndsWith($"v{version}", StringComparison.OrdinalIgnoreCase);

        private static string DescribeStage(StageItem stage) =>
            $"stage {stage.id} \"{stage.name ?? "?"}\" by " +
            $"{stage.user?.username ?? "unknown creator"}";

        private static string DescribeTarget(ContentDownloadTarget target)
        {
            if (target.Item is StageItem stage && target.StagePlatform != null)
            {
                string extension = Path.GetExtension(target.SourceFileName ?? "");
                return $"{DescribeStage(stage)} " +
                    $"[{target.StagePlatform} " +
                    $"{(target.IsLegacyStage ? "legacy" : "current")} " +
                    $"v{target.FileVersion}{extension}]";
            }

            return $"{target.Item.GetType().Name} {target.Item.id} " +
                $"\"{target.Item.name ?? "?"}\" by " +
                $"{target.Item.user?.username ?? "unknown creator"}";
        }

        private Uri? GetStageFileUri(StageItem stage, StageFileReference file)
        {
            string? url = file.file?.cdn_url;
            if (string.IsNullOrWhiteSpace(url))
            {
                url = file.download_url;
            }
            if (string.IsNullOrWhiteSpace(url) && !string.IsNullOrWhiteSpace(stage.download_url))
            {
                int fileId = file.file?.id ?? file.id;
                url = stage.download_url +
                    (stage.download_url.Contains('?') ? "&" : "?") +
                    $"file_id={fileId}";
            }

            return ToDownloadUri(url);
        }

        private async Task<TargetDownloadOutcome> DownloadTargetAsync(
            ContentType type,
            ContentDownloadTarget target,
            string targetDirectory,
            int timeoutSec,
            InstalledContentResolution installed,
            List<ContentFileRecord> contentRecords,
            CancellationToken cancellationToken)
        {
            ContentItem item = target.Item;
            Uri? downloadUri = target.DownloadUri;
            if (downloadUri == null)
            {
                _logger.ErrorLog($"No download URL for {type} {item.id}");
                return TargetDownloadOutcome.Failed;
            }

            string tempPath = Path.Combine(
                targetDirectory,
                $".{type.ToString().ToLowerInvariant()}-{item.id}-{Guid.NewGuid():N}.partial");
            try
            {
                var result = await HttpUtils.Instance.DownloadToFileAsync(
                    downloadUri,
                    tempPath,
                    timeoutSec,
                    _logger,
                    cancellationToken);
                if (!result.Success || !File.Exists(tempPath))
                {
                    _logger.ErrorLog($"Failed to download {type} {item.id} from {downloadUri}");
                    return TargetDownloadOutcome.Failed;
                }

                string? fileName = GetCanonicalFileName(
                    type,
                    item,
                    result.FileName ?? target.SourceFileName ??
                        item.filename_original ?? item.filename);
                if (fileName == null)
                {
                    _logger.ErrorLog($"Refusing unsafe or unsupported {type} filename for {item.id}");
                    return TargetDownloadOutcome.Failed;
                }

                bool apiLegacy = target.Item is StageItem stageItem && stageItem.legacy;
                if (type == ContentType.Stage &&
                    !StageVariantPolicy.IsAllowed(
                        targetDirectory,
                        fileName,
                        apiLegacy,
                        allowLegacy: target.IsLegacyStage || apiLegacy))
                {
                    _logger.DebugLog(
                        $"Skipping legacy stage {item.id} ({fileName}) for the target layout.");
                    return TargetDownloadOutcome.LegacySkipped;
                }

                string finalPath = installed.ReplacementPath ??
                    Path.GetFullPath(Path.Combine(targetDirectory, fileName));
                if (!FileUtils.IsPathInside(targetDirectory, finalPath))
                {
                    _logger.ErrorLog($"Refusing {type} download outside {targetDirectory}: {fileName}");
                    return TargetDownloadOutcome.Failed;
                }

                if (!FileUtils.MoveFileOverwrite(tempPath, finalPath, _logger))
                {
                    _logger.ErrorLog($"Failed to move {type} {item.id} into {finalPath}");
                    return TargetDownloadOutcome.Failed;
                }

                _logger.DebugLog(
                    $"Downloaded {DescribeTarget(target)} to {Path.GetFileName(finalPath)}.");
                TimestampState timestampState = TimestampSelector.FromContentItem(item, DateTime.UtcNow);
                DateTime? selectedTimestamp = TimestampResolver.Resolve(
                    _database,
                    type,
                    item.id,
                    item.hash,
                    finalPath,
                    timestampState);
                if (selectedTimestamp.HasValue &&
                    FileUtils.TrySetDateModifiedUtcIfDifferent(
                        finalPath,
                        selectedTimestamp.Value,
                        _logger,
                        out _))
                {
                    timestampState.FilesystemTimestampUtc = selectedTimestamp;
                    timestampState.FilesystemTimestampSetAtUtc = DateTime.UtcNow;
                    timestampState.State = TimestampStates.Applied;
                }
                else
                {
                    timestampState.State = selectedTimestamp.HasValue
                        ? TimestampStates.Failed
                        : TimestampStates.Tracked;
                }

                (string? sha256, string? md5) =
                    await FileUtils.ComputeFileHashesAsync(finalPath, cancellationToken);
                long length = File.Exists(finalPath) ? new FileInfo(finalPath).Length : 0;
                long lastWriteTimeUtcTicks = File.Exists(finalPath)
                    ? File.GetLastWriteTimeUtc(finalPath).Ticks
                    : 0;
                var existingFiles = _database?.GetContentFilesCopy(type, item.id)
                    ?? new List<ContentFileRecord>();
                bool isPrimary = !existingFiles.Any(file =>
                    file.IsPrimary &&
                    !string.Equals(file.FilePath, finalPath, StringComparison.OrdinalIgnoreCase));
                var contentRecord = new ContentFileRecord
                {
                    ContentKey = DownloadPolicy.FormatContentKey(type, item.id),
                    VoteIdentityId = VoteIdentityKey.Create(
                        DownloadPolicy.FormatContentKey(type, item.id),
                        item.version,
                        item.hash,
                        item.updated_at),
                    FileRole = type.ToString().ToLowerInvariant(),
                    ContentType = type,
                    ContentId = item.id,
                    FilePath = finalPath,
                    Sha256 = sha256 ?? "",
                    Md5 = md5 ?? "",
                    Length = length,
                    LastWriteTimeUtcTicks = lastWriteTimeUtcTicks,
                    Status = "installed",
                    IsPrimary = isPrimary,
                    FirstSeenAtUtc = DateTime.UtcNow,
                    LastSeenAtUtc = DateTime.UtcNow,
                    NormalizedFilename = fileName,
                    FirstSha256 = sha256,
                    FirstDownloadedAtUtc = DateTime.UtcNow,
                    Timestamp = timestampState,
                };
                ApplyStageIdentity(contentRecord, type, item, fileName);
                _database?.RecordContentFile(contentRecord);
                RecordFirstDownload(type, item, fileName, sha256);
                contentRecords.Add(contentRecord);
                _database?.ClearContentTombstone(type, item.id);
                return TargetDownloadOutcome.Downloaded;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception e)
            {
                _logger.ErrorLog($"Failed to save {type} {item.id}: {e.Message}");
                return TargetDownloadOutcome.Failed;
            }
            finally
            {
                if (File.Exists(tempPath))
                {
                    FileUtils.DeleteFile(tempPath, _logger);
                }
            }
        }

        private int RefreshInstalledTimestamps(
            ContentType type,
            ContentItem item,
            List<ContentFileRecord> contentRecords)
        {
            if (_database == null)
            {
                return 0;
            }

            int refreshed = 0;
            DateTime now = DateTime.UtcNow;
            foreach (ContentFileRecord file in _database
                .GetContentFilesCopy(type, item.id)
                .Where(file => File.Exists(file.FilePath)))
            {
                TimestampState timestampState =
                    TimestampSelector.FromContentItem(item, now);
                DateTime? selectedTimestamp = TimestampResolver.Resolve(
                    _database,
                    type,
                    item.id,
                    item.hash,
                    file.FilePath,
                    timestampState);
                if (selectedTimestamp.HasValue &&
                    FileUtils.TrySetDateModifiedUtcIfDifferent(
                        file.FilePath,
                        selectedTimestamp.Value,
                        _logger,
                        out bool changed))
                {
                    timestampState.FilesystemTimestampUtc = selectedTimestamp;
                    timestampState.FilesystemTimestampSetAtUtc = now;
                    timestampState.State = TimestampStates.Applied;
                    if (changed)
                    {
                        refreshed++;
                    }
                }
                else
                {
                    timestampState.State = selectedTimestamp.HasValue
                        ? TimestampStates.Failed
                        : TimestampStates.Tracked;
                }

                file.Timestamp = timestampState;
                file.LastSeenAtUtc = now;
                _database.RecordContentFile(file);
                if (!contentRecords.Any(record => string.Equals(
                        record.FilePath,
                        file.FilePath,
                        StringComparison.OrdinalIgnoreCase)))
                {
                    contentRecords.Add(file);
                }
            }

            return refreshed;
        }

        private static string? GetCanonicalFileName(
            ContentType type,
            ContentItem item,
            string? sourceFileName)
        {
            string normalizedSource = ContentFileNameBuilder.NormalizeSourceFileName(sourceFileName);
            string extension = Path.GetExtension(normalizedSource);
            if (extension.Length > 0 &&
                !ContentFileExtensions.IsAllowed(type, "file" + extension))
            {
                if (type == ContentType.Stage)
                {
                    return null;
                }
                normalizedSource = "";
            }

            string built;
            try
            {
                built = ContentFileNameBuilder.Build(type, item, normalizedSource);
            }
            catch (ArgumentException)
            {
                return null;
            }

            return GetSafeContentFileName(type, built, item.id);
        }

        private static void ApplyStageIdentity(
            ContentFileRecord record,
            ContentType type,
            ContentItem item,
            string fileName)
        {
            if (type != ContentType.Stage)
            {
                return;
            }

            StageFileParts parts = StageFileIdentity.Parse(fileName, item.version);
            record.StageVersion = parts.Version;
            record.StagePlatform = parts.Platform;
            record.StageVariant = parts.Variant;
            bool? legacy = item is StageItem stage ? stage.legacy : null;
            record.StageTemplateVersion = StageFileIdentity.ResolveTemplate(
                legacy,
                fileName,
                item.GetBestAvailableTimestampUtc(),
                isCurrentApiFile: true,
                out string source);
            record.StageTemplateSource = source;
        }

        private void RecordFirstDownload(
            ContentType type,
            ContentItem item,
            string fileName,
            string? sha256)
        {
            if (_database == null)
            {
                return;
            }

            ContentMetadataSnapshot? metadata = _database.GetContentMetadata(
                DownloadPolicy.FormatContentKey(type, item.id));
            if (metadata == null)
            {
                return;
            }

            ContentMetadataSnapshot update = metadata.Clone();
            update.NormalizedFilename = fileName;
            update.DownloadOrigin ??= "api";
            update.FirstDownloadSha256 ??= sha256;
            update.FirstDownloadedAtUtc ??= DateTime.UtcNow;
            if (type == ContentType.Stage)
            {
                StageFileParts parts = StageFileIdentity.Parse(fileName, item.version);
                update.StageVersion = parts.Version;
                update.StagePlatform = parts.Platform;
                update.StageVariant = parts.Variant;
                bool? legacy = item is StageItem stage ? stage.legacy : null;
                update.StageTemplateVersion = StageFileIdentity.ResolveTemplate(
                    legacy,
                    fileName,
                    item.GetBestAvailableTimestampUtc(),
                    isCurrentApiFile: true,
                    out string source);
                update.StageTemplateSource = source;
            }
            _database.RecordContentMetadata(update);
        }

        private int RefreshInstalledContentTimestamps(
            IEnumerable<ContentItem> items,
            ContentType type,
            List<ContentFileRecord> contentRecords,
            CancellationToken cancellationToken)
        {
            int refreshed = 0;
            foreach (ContentItem item in items.Where(item => item.id > 0))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var installedFiles = _database?.GetContentFilesCopy(type, item.id)
                    ?? new List<ContentFileRecord>();
                foreach (ContentFileRecord file in installedFiles)
                {
                    if (!File.Exists(file.FilePath))
                    {
                        continue;
                    }

                    TimestampState timestampState =
                        TimestampSelector.FromContentItem(item, DateTime.UtcNow);
                    DateTime? selectedTimestamp = TimestampResolver.Resolve(
                        _database,
                        type,
                        item.id,
                        item.hash,
                        file.FilePath,
                        timestampState);
                    if (selectedTimestamp.HasValue &&
                        FileUtils.TrySetDateModifiedUtcIfDifferent(
                            file.FilePath,
                            selectedTimestamp.Value,
                            _logger,
                            out _))
                    {
                        timestampState.FilesystemTimestampUtc = selectedTimestamp;
                        timestampState.FilesystemTimestampSetAtUtc = DateTime.UtcNow;
                        timestampState.State = TimestampStates.Applied;
                        refreshed++;
                    }
                    else
                    {
                        timestampState.State = selectedTimestamp.HasValue
                            ? TimestampStates.Failed
                            : TimestampStates.Tracked;
                    }

                    file.Timestamp = timestampState;
                    file.LastSeenAtUtc = DateTime.UtcNow;
                    _database?.RecordContentFile(file);
                    contentRecords.Add(file);
                }
            }

            return refreshed;
        }

        private InstalledContentResolution ResolveInstalledContent(
            ContentType type,
            ContentItem item,
            string targetDirectory,
            string? stagePlatform = null,
            long targetLength = 0)
        {
            if (_database == null)
            {
                return default;
            }

            string contentKey = DownloadPolicy.FormatContentKey(type, item.id);
            string identity = VoteIdentityKey.Create(
                contentKey,
                item.version,
                item.hash,
                item.updated_at);
            bool apiLegacy = item is StageItem { legacy: true };
            List<ContentFileRecord> identityFiles = _database
                .GetContentFilesForVoteIdentity(identity)
                .Where(file => file.ContentType == type && file.ContentId == item.id)
                .Where(file => File.Exists(file.FilePath) &&
                    FileUtils.IsPathInside(targetDirectory, file.FilePath))
                .Where(file => StagePlatformMatches(file.FilePath, item, stagePlatform))
                .Where(file => type != ContentType.Stage ||
                    StageVariantPolicy.IsAllowed(targetDirectory, file.FilePath, apiLegacy))
                .OrderByDescending(file => file.IsPrimary)
                .ThenBy(file => file.FirstSeenAtUtc)
                .ToList();
            if (identityFiles.Count > 0)
            {
                return new InstalledContentResolution(identityFiles[0].FilePath, null);
            }

            ContentFileRecord? primary = _database.GetPrimaryContentFile(type, item.id);
            if (primary != null &&
                File.Exists(primary.FilePath) &&
                FileUtils.IsPathInside(targetDirectory, primary.FilePath) &&
                StagePlatformMatches(primary.FilePath, item, stagePlatform) &&
                (type != ContentType.Stage ||
                    StageVariantPolicy.IsAllowed(targetDirectory, primary.FilePath, apiLegacy)))
            {
                bool sameLength = type == ContentType.Stage &&
                    targetLength > 0 &&
                    primary.Length == targetLength;
                return sameLength
                    ? new InstalledContentResolution(primary.FilePath, null)
                    : new InstalledContentResolution(null, primary.FilePath);
            }

            ContentFileRecord? existing = _database.GetContentFilesCopy(type, item.id)
                .Where(file => File.Exists(file.FilePath) &&
                    FileUtils.IsPathInside(targetDirectory, file.FilePath))
                .Where(file => StagePlatformMatches(file.FilePath, item, stagePlatform))
                .Where(file => type != ContentType.Stage ||
                    StageVariantPolicy.IsAllowed(targetDirectory, file.FilePath, apiLegacy))
                .OrderByDescending(file => file.IsPrimary)
                .ThenBy(file => file.FirstSeenAtUtc)
                .FirstOrDefault();
            return existing != null
                ? new InstalledContentResolution(null, existing.FilePath)
                : default;
        }

        private static bool StagePlatformMatches(
            string filePath,
            ContentItem item,
            string? stagePlatform) =>
            string.IsNullOrWhiteSpace(stagePlatform) ||
            string.Equals(
                StageFileIdentity.Parse(filePath, item.version).Platform,
                stagePlatform,
                StringComparison.OrdinalIgnoreCase);

        private readonly record struct InstalledContentResolution(
            string? ReusePath,
            string? ReplacementPath);

        private enum TargetDownloadOutcome
        {
            Downloaded,
            Reused,
            Failed,
            LegacySkipped,
        }

        private readonly record struct ContentDownloadTarget(
            ContentItem Item,
            Uri? DownloadUri,
            string? SourceFileName,
            string? StagePlatform,
            bool IsLegacyStage,
            long FileSize,
            int FileVersion,
            string? Mode);

        public static string GetTargetDirectory(ContentType type) => type switch
        {
            ContentType.Stage => FileUtils.CustomStagesPath,
            ContentType.Avatar => FileUtils.CustomAvatarsPath,
            ContentType.Playlist => FileUtils.CustomPlaylistsPath,
            _ => throw new ArgumentOutOfRangeException(nameof(type), type, "Unknown content type"),
        };

        public static string? GetSafeContentFileName(ContentType type, string? fileName, int id)
        {
            if (string.IsNullOrWhiteSpace(fileName))
            {
                return $"{type.ToString().ToLowerInvariant()}-{id}{DefaultExtension(type)}";
            }

            string? safeName = CleanFileName(fileName);
            return safeName != null && ContentFileExtensions.IsAllowed(type, safeName) ? safeName : null;
        }

        internal static string? GetSafePlaylistFileName(string? displayName, int id)
        {
            if (string.IsNullOrWhiteSpace(displayName))
            {
                return GetSafeContentFileName(ContentType.Playlist, null, id);
            }

            string sanitized = new(displayName.Trim()
                .Select(character =>
                    InvalidFileNameChars.Contains(character) || char.IsControl(character)
                        ? '_'
                        : character)
                .ToArray());
            sanitized = sanitized.TrimEnd(' ', '.');
            return sanitized.Length == 0
                ? GetSafeContentFileName(ContentType.Playlist, null, id)
                : GetSafeContentFileName(ContentType.Playlist, sanitized + ".playlist", id)
                    ?? GetSafeContentFileName(ContentType.Playlist, null, id);
        }

        private static string DefaultExtension(ContentType type) => type switch
        {
            ContentType.Stage => ".stage",
            ContentType.Avatar => ".vrm",
            ContentType.Playlist => ".playlist",
            _ => throw new ArgumentOutOfRangeException(nameof(type), type, "Unknown content type"),
        };

        private static string? CleanFileName(string fileName)
        {
            try
            {
                string raw = fileName.Trim();
                if (Uri.TryCreate(raw, UriKind.Absolute, out Uri? uri))
                {
                    raw = uri.AbsolutePath;
                }

                raw = Uri.UnescapeDataString(raw).Replace('\\', '/');
                string name = Path.GetFileName(raw);
                if (string.IsNullOrWhiteSpace(name) ||
                    string.Equals(name, ".", StringComparison.Ordinal) ||
                    string.Equals(name, "..", StringComparison.Ordinal) ||
                    name.IndexOfAny(InvalidFileNameChars) >= 0 ||
                    name.Any(char.IsControl))
                {
                    return null;
                }
                return name;
            }
            catch (UriFormatException)
            {
                return null;
            }
        }

        private Uri? GetDownloadUri(ContentType type, ContentItem item)
        {
            string? downloadUrl = item.download_url;
            if (string.IsNullOrWhiteSpace(downloadUrl) && item.id > 0)
            {
                downloadUrl = $"{_contentApiSource.GetCollectionUrl(type)}/{item.id}/download";
            }

            return ToDownloadUri(downloadUrl);
        }

        private Uri? ToDownloadUri(string? downloadUrl)
        {
            if (string.IsNullOrWhiteSpace(downloadUrl))
            {
                return null;
            }

            if (Uri.TryCreate(downloadUrl, UriKind.Absolute, out Uri? absolute) &&
                (absolute.Scheme == Uri.UriSchemeHttp || absolute.Scheme == Uri.UriSchemeHttps))
            {
                return absolute;
            }

            return new Uri(_contentApiSource.BaseUrl + "/" + downloadUrl.TrimStart('/'));
        }
    }
}
