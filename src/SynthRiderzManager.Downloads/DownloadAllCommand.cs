using SynthRiderzManager.Content;
using SynthRiderzManager.Core;
using SynthRiderzManager.Core.Models;

#if !UNITY_2021_3_OR_NEWER // Ignore in Unity
namespace SynthRiderzManager.Downloads;

/// <summary>
/// Downloads all custom songs for SR
/// </summary>
public class DownloadAllCommand
{
    static async Task<int> Main(string[] args) => await RunAsync(args);

    public static async Task<int> RunAsync(string[] args)
    {
        if (!SynthPasswordOptions.TryExtract(args, out string[] commandArgs, out string? passwordError))
        {
            WriteError(passwordError!);
            return 2;
        }
        args = commandArgs;

        if (args.Any(IsHelpOption))
        {
            PrintHelp();
            return 0;
        }

        CancellationContext.SetOperation("beatmap download");
        bool scanAll = false;
        bool includeDrafts = false;
        bool includeUnpublished = false;
        bool allVersions = false;
        bool archiveDuplicateDrafts = true;
        bool duplicateDraftsSpecified = false;
        bool retryMissing = false;
        bool recheckRemoved = false;
        bool reconcile = false;
        bool reconcileRefresh = false;
        bool moveOldVersions = false;
        bool? skipBeatSaberConvert = null;
        bool? skipAutomapper = null;
        bool idsSpecified = false;
        bool scanAllSpecified = false;
        bool allSpecified = false;
        bool dryRun = false;
        bool purge = false;
        bool refreshTimestamps = false;
        bool useSynplicity = false;
        bool useTorrent = false;
        bool verbose = ConsoleLogHandler.VerboseMode;
        PublishedMapPeriod since = PublishedMapPeriod.Incremental;
        bool sinceSpecified = false;
        int startId = 1;
        int? endId = null;
        string? synthDir = null;
        var policyOptions = new DownloadPolicyOptions();
        var errors = new CliArgumentErrors();

        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            if (arg.Equals("--scan-all", StringComparison.OrdinalIgnoreCase))
            {
                scanAll = true;
                scanAllSpecified = true;
            }
            else if (arg.Equals("--all", StringComparison.OrdinalIgnoreCase))
            {
                scanAll = true;
                includeUnpublished = true;
                allSpecified = true;
            }
            else if (arg.Equals("--ids", StringComparison.OrdinalIgnoreCase))
            {
                if (idsSpecified)
                {
                    errors.Repeated("--ids");
                }
                if (i + 1 >= args.Length)
                {
                    errors.MissingValue("--ids", "<start>[-<end>]");
                    continue;
                }
                string value = args[++i];
                if (!IdRange.TryParse(value, out startId, out endId))
                {
                    errors.InvalidValue(value, "--ids", "<start>[-<end>]");
                    continue;
                }
                idsSpecified = true;
                scanAll = true;
            }
            else if (arg.Equals("--include-drafts", StringComparison.OrdinalIgnoreCase))
            {
                includeDrafts = true;
            }
            else if (arg.Equals("--include-unpublished", StringComparison.OrdinalIgnoreCase))
            {
                includeUnpublished = true;
            }
            else if (arg.Equals("--all-versions", StringComparison.OrdinalIgnoreCase))
            {
                allVersions = true;
            }
            else if (arg.Equals("--duplicate-drafts", StringComparison.OrdinalIgnoreCase))
            {
                if (duplicateDraftsSpecified)
                {
                    errors.Repeated("--duplicate-drafts");
                }
                if (i + 1 >= args.Length)
                {
                    errors.MissingValue("--duplicate-drafts", "archive or delete");
                    continue;
                }
                string value = args[++i];
                if (value.Equals("archive", StringComparison.OrdinalIgnoreCase))
                {
                    archiveDuplicateDrafts = true;
                }
                else if (value.Equals("delete", StringComparison.OrdinalIgnoreCase))
                {
                    archiveDuplicateDrafts = false;
                }
                else
                {
                    errors.InvalidValue(value, "--duplicate-drafts", "archive or delete");
                    continue;
                }
                duplicateDraftsSpecified = true;
            }
            else if (arg.Equals("--retry-missing", StringComparison.OrdinalIgnoreCase))
            {
                retryMissing = true;
            }
            else if (arg.Equals("--recheck-removed", StringComparison.OrdinalIgnoreCase))
            {
                recheckRemoved = true;
            }
            else if (arg.Equals("--reconcile", StringComparison.OrdinalIgnoreCase))
            {
                reconcile = true;
            }
            else if (arg.Equals("--move-old-versions", StringComparison.OrdinalIgnoreCase))
            {
                moveOldVersions = true;
            }
            else if (arg.Equals("--refresh", StringComparison.OrdinalIgnoreCase))
            {
                reconcileRefresh = true;
            }
            else if (arg.Equals("--skip-converts", StringComparison.OrdinalIgnoreCase))
            {
                skipBeatSaberConvert = true;
            }
            else if (arg.Equals("--include-converts", StringComparison.OrdinalIgnoreCase))
            {
                skipBeatSaberConvert = false;
            }
            else if (arg.Equals("--skip-automapper", StringComparison.OrdinalIgnoreCase))
            {
                skipAutomapper = true;
            }
            else if (arg.Equals("--include-automapper", StringComparison.OrdinalIgnoreCase))
            {
                skipAutomapper = false;
            }
            else if (arg.Equals("--dry-run", StringComparison.OrdinalIgnoreCase))
            {
                dryRun = true;
            }
            else if (arg.Equals("--purge", StringComparison.OrdinalIgnoreCase))
            {
                purge = true;
            }
            else if (arg.Equals("--refresh-timestamps", StringComparison.OrdinalIgnoreCase))
            {
                refreshTimestamps = true;
            }
            else if (arg.Equals("--synplicity", StringComparison.OrdinalIgnoreCase))
            {
                useSynplicity = true;
            }
            else if (arg.Equals("--torrent", StringComparison.OrdinalIgnoreCase))
            {
                useTorrent = true;
            }
            else if (arg.Equals("--verbose", StringComparison.OrdinalIgnoreCase))
            {
                verbose = true;
            }
            else if (DownloadPolicyArguments.TryConsume(args, ref i, policyOptions, out string? policyError))
            {
                if (policyError != null)
                {
                    errors.Add(policyError);
                }
            }
            else if (arg.Equals("--since", StringComparison.OrdinalIgnoreCase))
            {
                if (sinceSpecified)
                {
                    errors.Repeated("--since");
                }
                if (i + 1 >= args.Length)
                {
                    errors.MissingValue("--since", "week, month, 3months, year, or all");
                    continue;
                }
                string value = args[++i];
                if (!TryParseSince(value, out since))
                {
                    errors.InvalidValue(value, "--since", "week, month, 3months, year, or all");
                    continue;
                }
                sinceSpecified = true;
            }
            else if (arg.StartsWith("-", StringComparison.Ordinal))
            {
                errors.UnknownOption(arg);
            }
            else if (synthDir != null)
            {
                errors.Unexpected(arg);
            }
            else
            {
                synthDir = arg;
            }
        }

        if (sinceSpecified && (scanAllSpecified || allSpecified || idsSpecified))
        {
            string scanFlag = allSpecified ? "--all" : idsSpecified ? "--ids" : "--scan-all";
            errors.Incompatible(scanFlag, "--since", "choose a time window or an ID scan");
        }

        if (!scanAll)
        {
            if (includeDrafts)
            {
                errors.Requires("--include-drafts", "--scan-all or --all");
            }
            if (includeUnpublished)
            {
                errors.Requires("--include-unpublished", "--scan-all or --all");
            }
            if (allVersions)
            {
                errors.Requires("--all-versions", "--scan-all or --all");
            }
            if (duplicateDraftsSpecified)
            {
                errors.Requires("--duplicate-drafts", "--scan-all or --all");
            }
            if (retryMissing)
            {
                errors.Requires("--retry-missing", "--scan-all or --all");
            }
            if (recheckRemoved)
            {
                errors.Requires("--recheck-removed", "--scan-all or --all");
            }
        }

        if (reconcileRefresh && !reconcile)
        {
            errors.Requires("--refresh", "--reconcile");
        }
        if (reconcile && moveOldVersions)
        {
            errors.Incompatible("--reconcile", "--move-old-versions");
        }
        if (reconcile && policyOptions.HasOverrides)
        {
            errors.Incompatible("--reconcile", "--override-policy");
        }
        if (reconcile)
        {
            if (scanAll)
            {
                errors.Incompatible("--reconcile", allSpecified ? "--all" : "--scan-all");
            }
            if (sinceSpecified)
            {
                errors.Incompatible("--reconcile", "--since");
            }
            if (includeDrafts)
            {
                errors.Incompatible("--reconcile", "--include-drafts");
            }
            if (includeUnpublished && !allSpecified)
            {
                errors.Incompatible("--reconcile", "--include-unpublished");
            }
            if (allVersions)
            {
                errors.Incompatible("--reconcile", "--all-versions");
            }
            if (duplicateDraftsSpecified)
            {
                errors.Incompatible("--reconcile", "--duplicate-drafts");
            }
            if (retryMissing)
            {
                errors.Incompatible("--reconcile", "--retry-missing");
            }
            if (recheckRemoved)
            {
                errors.Incompatible("--reconcile", "--recheck-removed");
            }
            if (skipBeatSaberConvert.HasValue)
            {
                errors.Incompatible("--reconcile", "--skip-converts/--include-converts");
            }
            if (skipAutomapper.HasValue)
            {
                errors.Incompatible("--reconcile", "--skip-automapper/--include-automapper");
            }
            if (refreshTimestamps)
            {
                errors.Incompatible("--reconcile", "--refresh-timestamps");
            }
            if (useSynplicity)
            {
                errors.Incompatible("--reconcile", "--synplicity");
            }
            if (useTorrent)
            {
                errors.Incompatible("--reconcile", "--torrent");
            }
        }

        if (policyOptions.BypassPolicy && string.IsNullOrWhiteSpace(policyOptions.OverrideReason))
        {
            errors.Requires("--override-policy", "--reason");
        }

        if (errors.HasErrors)
        {
            WriteError("Invalid arguments.");
            errors.WriteToStderr();
            PrintHelp();
            return 2;
        }

        var runStartTime = DateTime.UtcNow;
        var logger = new ConsoleLogHandler();
        logger.Verbose = verbose;

        // If we have an override for the synth directory, use that
        if (synthDir != null)
        {
            if (!reconcile)
            {
                logger.InfoLog($"Content Root: '{synthDir}'");
            }
            synthDir = ContentRootResolver.Normalize(synthDir);
            if (!Directory.Exists(synthDir))
            {
                logger.ErrorLog($"Override synth dir '{synthDir}' doesn't exist!");
                return 2;
            }

            FileUtils.OverrideSynthCustomContentDir = ContentRootResolver.Resolve(synthDir);
        }
        var progress = new ProgressReporter(
            logger,
            liveProgress: true,
            infoWhenNotLive: true);
        using var installLock = InstallLock.AcquireOrNull(logger);
        if (installLock == null)
        {
            return 1;
        }

        if (dryRun && !reconcile)
        {
            WriteWarning("Dry run: checking APIs without downloading files or changing local data.");
        }
        var customFileManager = new CustomFileManager(logger);
        DownloadPolicyStore policyStore = await DownloadPolicyStore.LoadAsync(
            logger,
            includeLibrary: true);
        customFileManager.SkipBeatSaberConvert =
            policyStore.Settings.ResolveSkipConverts(skipBeatSaberConvert);
        customFileManager.SkipAutomapper =
            policyStore.Settings.ResolveSkipAutomapper(skipAutomapper);
        if (!skipBeatSaberConvert.HasValue && policyStore.Settings.SkipConvertsByDefault)
        {
            logger.DebugLog("Skipping Beat Saber converts by policy default.");
        }
        if (!skipAutomapper.HasValue && policyStore.Settings.SkipAutomapperByDefault)
        {
            logger.DebugLog("Skipping Automapper maps by policy default.");
        }
        customFileManager.DryRun = dryRun;
        customFileManager.DownloadPolicy = new DownloadPolicy(policyStore.Settings);
        customFileManager.DownloadPolicyOptions = policyOptions;
        customFileManager.BypassDownloadPolicy = scanAll;
        using var cancellation = ConsoleCancellationScope.Create();
        var cancellationToken = cancellation.Token;

        if (reconcile)
        {
            await customFileManager.db.LoadExisting(logMessages: verbose);
            var unpublishedMaps = ArchiveSummary.GetUnpublishedMaps(FileUtils.CustomSongsPath);
            var missingApiMapIds = new HashSet<int>();
            if (reconcileRefresh)
            {
                var summarySynthriderzRepo = new SynthriderzDownloadManager(logger, customFileManager);
                var mapIdsToCheck = MapAvailabilityReport.GetCurrentMapIds(FileUtils.CustomSongsPath)
                    .Concat(ArchiveSummary.GetActiveMapIds(
                        customFileManager.db,
                        unpublishedMaps))
                    .Concat(customFileManager.db.GetLocalMapsCopy()
                        .Where(map => map.id > 0 && map.HasApiStatus && !map.Published)
                        .Select(map => map.id))
                    .Concat(customFileManager.db.GetConfirmedMissingApiMapIdsCopy())
                    .Concat(customFileManager.GetDraftTrackMapIds())
                    .Where(id => id > 0);
                int[] mapIds = mapIdsToCheck.Distinct().ToArray();
                int? latestPublishedId =
                    await summarySynthriderzRepo.GetLatestPublishedBeatmapId(cancellationToken);
                missingApiMapIds = await summarySynthriderzRepo.GetConfirmedMissingMapIds(
                    mapIds,
                    cancellationToken,
                    latestPublishedId);
            }
            await customFileManager.UpdateSynthDBMapSongNames(
                customFileManager.GetCachedApiMapMetadata(),
                updateAllMaps: true,
                unpublishedMaps: unpublishedMaps,
                confirmedMissingApiMapIds: missingApiMapIds,
                cancellationToken: cancellationToken);
            await ArchiveSummary.Print(
                FileUtils.CustomSongsPath,
                customFileManager.db,
                dryRun,
                verbose,
                new ProgressReporter(logger, liveProgress: !Console.IsOutputRedirected),
                logger,
                purge);
            return 0;
        }

        var mapRepo = new MapRepo(
            logger,
            useSynthriderz: true,
            useSynplicity: useSynplicity,
            useTorrent: useTorrent,
            customFileManager);

        if (dryRun)
        {
            if (!verbose)
            {
                progress.Status("Loading local beatmap database...");
            }
            await customFileManager.db.LoadExisting();
        }
        else
        {
            if (!verbose && Console.IsOutputRedirected)
            {
                progress.Status("Scanning installed beatmaps...");
            }
            // Init knowledge of local map files
            await mapRepo.Initialize(cancellationToken);
        }

        var synthriderzRepo = new SynthriderzDownloadManager(logger, customFileManager)
        {
            Purge = purge,
        };
        DownloadResult result;
        int? cdnEndId = null;
        int? latestPublishedBeatmapId = null;

        if (scanAll)
        {
            progress.Status("Checking the latest published beatmap ID...");
            latestPublishedBeatmapId = await synthriderzRepo.GetLatestPublishedBeatmapId(cancellationToken);
            if (latestPublishedBeatmapId.HasValue)
            {
                int lastCandidateId = DownloadRange.GetScanEndId(
                    startId,
                    endId,
                    latestPublishedBeatmapId.Value);
                if (startId > lastCandidateId)
                {
                    logger.ErrorLog($"Start ID {startId} is beyond the scan end ID {lastCandidateId}");
                    result = DownloadResult.failure;
                }
                else
                {
                    cdnEndId = lastCandidateId;
                    result = await synthriderzRepo.DownloadBeatmapsByIdWalk(
                        startId,
                        lastCandidateId,
                        latestPublishedBeatmapId.Value,
                        cancellationToken,
                        false,
                        retryMissing,
                        recheckRemoved,
                        includeDrafts,
                        includeUnpublished);
                }
            }
            else
            {
                result = DownloadResult.failure;
            }
        }
        else
        {
            DateTime cutoffTimeUtc = since switch
            {
                PublishedMapPeriod.Week => DateTime.UtcNow.AddDays(-7),
                PublishedMapPeriod.Month => DateTime.UtcNow.AddMonths(-1),
                PublishedMapPeriod.ThreeMonths => DateTime.UtcNow.AddMonths(-3),
                PublishedMapPeriod.Year => DateTime.UtcNow.AddYears(-1),
                PublishedMapPeriod.AllTime => DateTime.UnixEpoch,
                _ => GetIncrementalCutoff(customFileManager.db.GetLastDownloadedTime())
            };
            progress.Status($"Checking for published beatmaps since {cutoffTimeUtc.ToLocalTime():yyyy-MM-dd HH:mm:ss zzz}...");
            result = await mapRepo.TryDownloadWithFallbacks(
                cutoffTimeUtc,
                null,
                cancellationToken,
                suppressDatabaseSave: !dryRun,
                finalizeProgress: dryRun);
        }

        int reclassifiedRepublished = synthriderzRepo.ReclassifyRepublishedRemovedMaps();
        if (reclassifiedRepublished > 0 && !dryRun)
        {
            WriteInfo(
                $"Moved {Pluralize.Count(reclassifiedRepublished, "republished map")} " +
                "to the archive.");
        }

        // The published-at listing contains newly published status changes; avoid re-fetching every cached unpublished ID.
        var apiMaps = customFileManager.GetCachedApiMapMetadata();
        if (apiMaps.Count > 0)
        {
            progress.Status($"Processing metadata for {Pluralize.Count(apiMaps.Count, "beatmap")}...");
        }
        progress.Status("Resolving duplicate hash conflicts...");
        await synthriderzRepo.ResolveDuplicateHashConflicts(cancellationToken);
        if (moveOldVersions)
        {
            progress.Status("Archiving superseded installed versions...");
            await synthriderzRepo.ArchiveSupersededInstalledVersions(apiMaps);
        }
        progress.Status("Synchronizing unpublished copies...");
        await synthriderzRepo.SyncUnpublishedCopies(apiMaps);
        progress.Status("Synchronizing private copies...");
        await synthriderzRepo.SyncPrivateCopies(apiMaps);
        if (scanAll)
        {
            var draftDuplicates = synthriderzRepo.FindDownloadedDraftsWithPublishedMatches(apiMaps);
            foreach (var duplicate in draftDuplicates)
            {
                logger.DebugLog(
                    $"Downloaded draft ID {duplicate.Draft.id} '{duplicate.Draft.title}' by {duplicate.Draft.mapper} " +
                    $"also matches published ID {duplicate.Published.id} '{duplicate.Published.title}'.");
            }
            if (draftDuplicates.Count > 0)
            {
                logger.DebugLog(
                    $"Found {Pluralize.Count(draftDuplicates.Count, "downloaded draft beatmap")} " +
                    "matching a published ID by title, artist, and mapper");
                await synthriderzRepo.RemoveDownloadedDraftDuplicates(draftDuplicates, archiveDuplicateDrafts);
            }
        }
        if (apiMaps.Count > 0)
        {
            synthriderzRepo.RemoveIdenticalArchivedVersions();
        }

        progress.Status("Removing identical duplicate map copies...");
        int removedIdenticalCopies = await synthriderzRepo.RemoveIdenticalMapCopies();
        if (removedIdenticalCopies > 0)
        {
            WriteInfo(
                $"Removed {Pluralize.Count(removedIdenticalCopies, "identical duplicate map copy", "identical duplicate map copies")}.");
        }

        string[] newlyAddedMapPaths = customFileManager.GetNewlyAddedMapPaths();
        if (!verbose && refreshTimestamps)
        {
            progress.Status("Checking timestamps for installed beatmaps...");
        }
        else if (!verbose && newlyAddedMapPaths.Length > 0)
        {
            progress.Status($"Updating timestamps for {Pluralize.Count(newlyAddedMapPaths.Length, "new beatmap")}...");
        }
        ProgressReporter CreateFinalizationProgress() =>
            new(
                logger,
                liveProgress: verbose && !Console.IsOutputRedirected,
                verboseRows: true);

        bool canWriteSynthDb = dryRun || SynthRidersProcessGuard.EnsureNotRunning(
            logger,
            "update SynthDB timestamps or song markers");
        bool deferSynthDbTimestampWrites = !scanAll && !refreshTimestamps;
        int queuedSynthDbUpdates = 0;
        var pendingSynthDbUpdates = customFileManager.GetPendingSynthDbUpdates();
        List<PendingSynthDbUpdate> pendingMapUpdates = pendingSynthDbUpdates
            .Where(update => update.ContentType == ContentType.Map)
            .ToList();
        string[] pendingInsertMapPaths = pendingMapUpdates
            .Where(update => update.NeedsInsert || update.NeedsMarker)
            .Select(update => update.FilePath)
            .ToArray();
        string[] pendingTimestampMapPaths = pendingMapUpdates
            .Where(update => update.NeedsTimestamp)
            .Select(update => update.FilePath)
            .ToArray();
        // Incremental downloads flush only writes that were explicitly deferred earlier.
        // Full outstanding timestamp reconciliation belongs to `srm fix` or
        // --refresh-timestamps.
        string[] outstandingMapPaths = deferSynthDbTimestampWrites
            ? pendingTimestampMapPaths
                .Where(path => !newlyAddedMapPaths.Contains(path, StringComparer.OrdinalIgnoreCase))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray()
            : Array.Empty<string>();
        string[] timestampMapPaths = refreshTimestamps
            ? Array.Empty<string>()
            : newlyAddedMapPaths
                .Concat(pendingInsertMapPaths)
                .Concat(outstandingMapPaths)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
        if (!dryRun && (refreshTimestamps || timestampMapPaths.Length > 0))
        {
            using var timestampProgress = CreateFinalizationProgress();
            timestampProgress.Start(refreshTimestamps
                ? "Updating timestamps for installed beatmaps..."
                : $"Updating timestamps for {Pluralize.Count(timestampMapPaths.Length, "beatmap")}...");
            string? timestampSummary = null;
            await customFileManager.UpdateSynthDBTimestamps(
                apiMaps,
                scanUnindexed: true,
                filePathsToUpdate: refreshTimestamps ? null : timestampMapPaths,
                cancellationToken: cancellationToken,
                skipInitialProcessGuard: true,
                suppressDatabaseSave: true,
                reportProgress: false,
                status: timestampProgress.Status,
                suppressSynthDbWrites: deferSynthDbTimestampWrites || !canWriteSynthDb,
                progressStatus: message => timestampProgress.Detail(message),
                progressSummary: message => timestampSummary = message);
            timestampProgress.Complete(
                timestampSummary ?? "Timestamp update complete",
                includeElapsed: timestampSummary == null);
        }
        if (!dryRun && canWriteSynthDb)
        {
            bool hasSynthDbInsertWork = newlyAddedMapPaths.Length > 0 ||
                pendingInsertMapPaths.Length > 0 ||
                outstandingMapPaths.Length > 0;
            using var insertProgress = CreateFinalizationProgress();
            if (hasSynthDbInsertWork)
            {
                insertProgress.Start("Adding new SynthDB tracks...");
            }
            else
            {
                insertProgress.SuppressCompletion();
            }
            string? insertSummary = null;
            SynthDbUpdateResult synthDbResult =
                await customFileManager.InsertSynthDbTracksForDownloadedMaps(
                    apiMaps,
                    newlyAddedMapPaths.Concat(pendingInsertMapPaths).ToArray(),
                    outstandingMapPaths,
                    cancellationToken: cancellationToken,
                    skipInitialProcessGuard: true,
                    suppressDatabaseSave: true,
                    reportProgress: false,
                    status: hasSynthDbInsertWork ? insertProgress.Status : null,
                    progressStatus: message => insertProgress.Detail(message),
                    progressSummary: message => insertSummary = message);
            if (hasSynthDbInsertWork)
            {
                insertProgress.Complete(
                    insertSummary ?? (synthDbResult.Success
                        ? "SynthDB tracks current"
                        : "[WARN] SynthDB track update failed"),
                    includeElapsed: true);
            }
            if (synthDbResult.Success)
            {
                customFileManager.RemovePendingSynthDbUpdates(
                    pendingMapUpdates.Select(update => update.FilePath));
            }
            else
            {
                queuedSynthDbUpdates += customFileManager.QueuePendingSynthDbUpdates(
                    newlyAddedMapPaths,
                    needsInsert: true,
                    needsMarker: true,
                    needsTimestamp: true);
            }
        }
        else if (!dryRun)
        {
            queuedSynthDbUpdates += customFileManager.QueuePendingSynthDbUpdates(
                newlyAddedMapPaths,
                needsInsert: true,
                needsMarker: true,
                needsTimestamp: true);
            queuedSynthDbUpdates += customFileManager.QueuePendingSynthDbUpdates(
                outstandingMapPaths,
                needsInsert: false,
                needsMarker: false,
                needsTimestamp: true);
            if (queuedSynthDbUpdates > 0)
            {
                logger.WarningLog("Queued SynthDB updates until Synth Riders closes.");
            }
        }

        if (!dryRun && canWriteSynthDb)
        {
            if (customFileManager.GetPendingSynthDbUpdates().Count > 0)
            {
                using var applyProgress = CreateFinalizationProgress();
                applyProgress.Start("Applying pending SynthDB updates...");
                int applied = await customFileManager.ApplyPendingSynthDbUpdates(
                    apiMaps,
                    cancellationToken: cancellationToken,
                    suppressDatabaseSave: true,
                    reportProgress: false,
                    status: applyProgress.Status,
                    progressStatus: applyProgress.Detail);
                applyProgress.Complete(
                    $"Applied {Pluralize.Count(applied, "pending SynthDB update")}",
                    includeElapsed: true);
            }
            else
            {
                await customFileManager.ApplyPendingSynthDbUpdates(
                    apiMaps,
                    cancellationToken: cancellationToken,
                    suppressDatabaseSave: true,
                    reportProgress: false);
            }
        }

        if (allVersions && cdnEndId.HasValue && result.Success)
        {
            var installer = new CdnRepositoryInstaller(
                new CdnCatalog(),
                new CdnStatusProvider(synthriderzRepo),
                customFileManager,
                logger);
            CdnRepositoryResult cdnResult = await installer.InstallAsync(
                new CdnRepositoryOptions(
                    FileUtils.CustomSongsPath,
                    DryRun: dryRun,
                    LatestVersionOnly: false,
                    IncludeDrafts: includeDrafts,
                    IncludeUnpublished: includeUnpublished,
                    StartId: startId,
                    EndId: cdnEndId,
                    MaxConcurrentDownloads: 4,
                    TimeoutSeconds: 120),
                cancellationToken);
            if (!cdnResult.Success)
            {
                result = new DownloadResult(
                    false,
                    result.NewMapsFound,
                    result.NewMapsDownloaded,
                    result.NewMapsFailed + cdnResult.Failed);
            }
            string cdnMessage = dryRun
                ? $"CDN versions: {Pluralize.Count(cdnResult.FilesMissing, "file")} would be downloaded " +
                  $"({CdnBulkDownloader.FormatBytes(cdnResult.BytesPlanned)}); no files written."
                : $"CDN versions: {NumberFormatter.FormatCount(cdnResult.Downloaded)} downloaded, " +
                  $"{NumberFormatter.FormatCount(cdnResult.FilesReused)} reused, {NumberFormatter.FormatCount(cdnResult.FilesMoved)} moved, " +
                  $"{NumberFormatter.FormatCount(cdnResult.FilesCopied)} copied.";
            if (verbose)
            {
                logger.DebugLog(cdnMessage);
            }
            else
            {
                WriteInfo(cdnMessage);
            }
        }

        if (!dryRun)
        {
            if (result.Success && result.NewMapsFailed == 0)
            {
                customFileManager.db.SetLastDownloadedTime(runStartTime);
            }

            using (var saveProgress = CreateFinalizationProgress())
            {
                saveProgress.Start("Saving local database...");
                bool saved = await customFileManager.db.Save(reportProgress: false);
                saveProgress.Complete(
                    saved ? "Saved local database" : "[WARN] Failed to save local database",
                    includeElapsed: true);
                if (!saved)
                {
                    logger.ErrorLog("Failed to save local database after downloads.");
                }
            }

            string failedSummary = result.NewMapsFailed > 0
                ? $"; {NumberFormatter.FormatCount(result.NewMapsFailed)} failed"
                : "";
            string queuedSummary = queuedSynthDbUpdates > 0
                ? $"; {Pluralize.Count(queuedSynthDbUpdates, "SynthDB update")} queued"
                : "";
            progress.Complete((result.NewMapsFound == 0
                    ? "No new beatmaps found; nothing downloaded."
                    : $"Downloaded {NumberFormatter.FormatCount(result.NewMapsDownloaded)} of " +
                      $"{NumberFormatter.FormatCount(result.NewMapsFound)} new beatmaps{failedSummary}") +
                queuedSummary);
        }

        if (result.Success && dryRun)
        {
            string message = $"Dry run complete: {Pluralize.Count(result.NewMapsFound, "beatmap")} would be downloaded.";
            if (verbose)
            {
                logger.DebugLog(message);
            }
            else
            {
                WriteSuccess(message);
            }
        }

        if (!verbose)
        {
            if (!result.Success)
            {
                WriteError(
                    $"Run did not complete successfully: {Pluralize.Count(result.NewMapsDownloaded, "new beatmap")} downloaded, " +
                    $"{result.NewMapsFailed} failed. Review the errors above.");
            }
            else if (!dryRun && result.NewMapsFound == 0)
            {
                WriteSuccess("Update complete: no new beatmaps found.");
            }
            else if (!dryRun)
            {
                WriteSuccess($"Update complete: {Pluralize.Count(result.NewMapsDownloaded, "new beatmap")} downloaded.");
                if (result.NewMapsDownloaded > 0)
                {
                    WriteInfo("Downloads complete.");
                    if (SynthRidersProcessGuard.Check(out _) ==
                        SynthRidersProcessGuard.CheckResult.Running)
                    {
                        WriteInfo("Return to Synth Riders and refresh custom content.");
                    }
                }
            }
        }

        return result.Success ? 0 : 1;
    }

    private static bool IsHelpOption(string arg) =>
        arg.Equals("--help", StringComparison.OrdinalIgnoreCase) ||
        arg.Equals("-h", StringComparison.OrdinalIgnoreCase);

    private enum PublishedMapPeriod
    {
        Incremental,
        Week,
        Month,
        ThreeMonths,
        Year,
        AllTime,
    }

    private static bool TryParseSince(string value, out PublishedMapPeriod period)
    {
        switch (value.ToLowerInvariant())
        {
            case "week":
                period = PublishedMapPeriod.Week;
                return true;
            case "month":
                period = PublishedMapPeriod.Month;
                return true;
            case "3months":
                period = PublishedMapPeriod.ThreeMonths;
                return true;
            case "year":
                period = PublishedMapPeriod.Year;
                return true;
            case "all":
                period = PublishedMapPeriod.AllTime;
                return true;
            default:
                period = PublishedMapPeriod.Incremental;
                return false;
        }
    }

    private static DateTime GetIncrementalCutoff(DateTime lastDownloadedTimeUtc) =>
        lastDownloadedTimeUtc > DateTime.UnixEpoch
            ? lastDownloadedTimeUtc.AddSeconds(-1)
            : DateTime.UnixEpoch;

    private static void PrintHelp()
    {
        ConsoleOutput.WriteHelpTitle("srm download - download available custom content.");
        Console.WriteLine();
        ConsoleOutput.WriteHelpSection("Usage");
        WriteHelpLine("  srm download [directory] [options]");
        WriteHelpLine("  srm download --type <beatmap|stage|avatar|playlist>[,...] [options] [directory]");
        WriteHelpLine("  srm download --help | -h");
        Console.WriteLine();

        ConsoleOutput.WriteHelpSection("[directory]");
        WriteHelpLine("  SynthRidersUC root, a parent containing one, or CustomSongs. Default locations:");
        WriteHelpLine(@"    Windows  C:\Program Files (x86)\Steam\steamapps\common\SynthRiders\SynthRidersUC");
        WriteHelpLine("    Mac      ~/Library/Application Support/Steam/steamapps/common/SynthRiders/SynthRidersUC");
        WriteHelpLine("    Linux    ~/.steam/steam/steamapps/common/SynthRiders/SynthRidersUC");
        Console.WriteLine();

        ConsoleOutput.WriteHelpSection("Map selection");
        WriteHelpLine("--since <week|month|3months|year|all>");
        WriteHelpLine("  Download published maps from a time window. Default: since the last successful run.");
        WriteHelpLine("--scan-all");
        WriteHelpLine("  Probe map IDs instead of using the published-at listing. Scans 1 through 100 past the latest ID.");
        WriteHelpLine("--all");
        WriteHelpLine("  Scan all map IDs, include unpublished maps, and bypass policy.");
        WriteHelpLine("--ids <start>[-<end>]");
        WriteHelpLine("  Probe an explicit ID range. Implies --scan-all. Omit the end to scan 100 past the latest ID.");
        WriteHelpLine("--include-drafts, --include-unpublished, --all-versions");
        WriteHelpLine("  With --scan-all, --all, or --ids, include drafts, unpublished maps, or older CDN versions.");
        WriteHelpLine("--retry-missing, --recheck-removed");
        WriteHelpLine("  With --scan-all, --all, or --ids, retry cached missing IDs or previously removed IDs.");
        WriteHelpLine("--duplicate-drafts <archive|delete>");
        WriteHelpLine("  With --scan-all, --all, or --ids, archive duplicate drafts (default) or delete them.");
        WriteHelpLine("--skip-converts, --skip-automapper");
        WriteHelpLine("  Exclude Beat Saber converts or Automapper maps for this run.");
        WriteHelpLine("--include-converts, --include-automapper");
        WriteHelpLine("  Include them even when 'srm policy set' makes skipping the default.");
        WriteHelpLine("  Defaults are listed by 'srm policy show'.");
        WriteHelpLine("--synplicity");
        WriteHelpLine("  Allow the Synplicity fallback when the Z download fails.");
        WriteHelpLine("--torrent");
        WriteHelpLine("  Allow the torrent fallback when the enabled listing sources fail.");
        Console.WriteLine();

        ConsoleOutput.WriteHelpSection("Scan summary");
        WriteHelpLine("  Pub / Unpub / Draft / Other: maps downloaded this run, split by API publication state.");
        WriteHelpLine("  Installed: installed maps already current; skipped without downloading.");
        WriteHelpLine("  Filtered: IDs skipped by policy, such as blocked uploaders or map filters.");
        WriteHelpLine("  Removed: new tombstones and previously removed IDs skipped by this scan.");
        WriteHelpLine("  Missing: IDs the API no longer serves. The total includes new and cached IDs.");
        WriteHelpLine("           'new' were first seen this run; 'cached' came from the missing-ID cache.");
        WriteHelpLine("  Errors: failed requests or downloads.");
        WriteHelpLine("  Cached map metadata: entries available after prefetch. 'preloaded' came from");
        WriteHelpLine("           the API cache; 'new' were fetched this run. Confirmed-missing IDs");
        WriteHelpLine("           are cached and skipped on later runs.");
        Console.WriteLine();

        ConsoleOutput.WriteHelpSection("Policy");
        WriteHelpLine("--allow-uploader <id> [--types <list>]");
        WriteHelpLine("  Allow one blocked uploader for this run, optionally for selected content types.");
        WriteHelpLine("--allow-content <beatmap|stage|avatar|playlist>:<id>");
        WriteHelpLine("  Allow one blocked content item for this run.");
        WriteHelpLine("--override-policy --reason \"text\"");
        WriteHelpLine("  Bypass policy for this run and record why.");
        WriteHelpLine("--scan-all bypasses policy but reports items that would have failed.");
        WriteHelpLine("Manage persistent blocks and thresholds with 'srm policy'.");
        Console.WriteLine();

        ConsoleOutput.WriteHelpSection("Content downloads");
        WriteHelpLine("--type <beatmap|stage|avatar|playlist>[,...] [--all] [--recheck-removed] [--refresh-timestamps]");
        WriteHelpLine("  Download one or more content types. Default: beatmap when --type is omitted.");
        WriteHelpLine("  Values may be comma-separated or repeated. Plural names are accepted.");
        WriteHelpLine("  --all includes unpublished items and bypasses policy.");
        WriteHelpLine("  Content goes to CustomSongs, CustomStages, CustomAvatars (or classic Avatars), and CustomPlaylists.");
        Console.WriteLine();

        ConsoleOutput.WriteHelpSection("Maintenance");
        WriteHelpLine("--reconcile [--refresh] [--dry-run]");
        WriteHelpLine("  Reconcile archives and print the installed-map inventory.");
        WriteHelpLine("  --refresh rechecks cached unpublished, DRAFT, and UNPUBLISHED-folder IDs.");
        WriteHelpLine("--move-old-versions");
        WriteHelpLine("  Move superseded installed versions to OLD_VERSIONS or OLD_DRAFTS.");
        WriteHelpLine("  Without this flag, only a downloaded newer version archives the version it replaces.");
        WriteHelpLine("--refresh-timestamps");
        WriteHelpLine("  Check timestamps for all installed maps (normally only new maps are checked).");
        WriteHelpLine("--dry-run");
        WriteHelpLine("  Preview API results without changing files, SynthDB, or caches.");
        WriteHelpLine("--purge");
        WriteHelpLine("  Allow deletion of duplicate or stale library files. Without this flag,");
        WriteHelpLine("  those files are kept and a notice is logged.");
        WriteHelpLine("--verbose");
        WriteHelpLine("  Show detailed processing and request logs.");
        WriteHelpLine("--debug");
        WriteHelpLine("  Enable verbose logs and append every progress line instead of overwriting it.");
        WriteHelpLine("--synth-password <value> | --synth-password-file <path>");
        WriteHelpLine("  Read encrypted .synth metadata with a runtime-only password. Use one option.");
    }

    private static void WriteHelpLine(string text, ConsoleColor defaultColor = ConsoleOutput.BodyColor) =>
        ConsoleOutput.WriteHelpLine(text, defaultColor);

    private static void WriteInfo(string message) =>
        ConsoleOutput.WriteInfo(message);

    private static void WriteSuccess(string message) =>
        ConsoleOutput.WriteSuccess(message);

    private static void WriteWarning(string message) =>
        ConsoleOutput.WriteWarning(message);

    private static void WriteError(string message) =>
        ConsoleOutput.WriteErrorLine(message);
}
#endif
