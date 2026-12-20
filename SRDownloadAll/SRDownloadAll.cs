using System.Text.RegularExpressions;
using SRCustomLib;
using SRTimestampLib;
using SRTimestampLib.Models;

#if !UNITY_2021_3_OR_NEWER // Ignore in Unity
namespace SRDownloadAll;

/// <summary>
/// Downloads all custom songs for SR
/// </summary>
public class SRDownloadAll
{
    private static readonly Regex HelpTokenRegex =
        new(@"--[A-Za-z0-9-]+|-h|/\?|<[^>]+>|\[(?:SynthRidersUC-directory|options)\]", RegexOptions.Compiled);

    static async Task Main(string[] args) => await RunAsync(args);

    public static async Task RunAsync(string[] args)
    {
        if (!SynthPasswordOptions.TryExtract(args, out string[] commandArgs, out string? passwordError))
        {
            WriteError(passwordError!);
            return;
        }
        args = commandArgs;

        if (args.Any(IsHelpOption))
        {
            PrintHelp();
            return;
        }

        bool downloadAllBeatmaps = false;
        bool ignoreDrafts = false;
        bool includeDrafts = false;
        bool includeUnpublished = false;
        bool allVersions = false;
        bool archiveDuplicateDrafts = true;
        bool archiveOptionSpecified = false;
        bool forceProbe = false;
        bool recheckRemoved = false;
        bool forceSummaryRefresh = false;
        bool skipBeatSaberConvert = false;
        bool skipAutomapper = false;
        bool hasStartId = false;
        bool hasEndId = false;
        bool summary = false;
        bool dryRun = false;
        bool updateExistingTimestamps = false;
        bool verbose = false;
        string? publishedMapPeriod = null;
        int startId = 1;
        int endId = 0;
        string? synthDir = null;
        bool invalidArguments = false;
        var policyOptions = new DownloadPolicyOptions();

        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            if (arg.Equals("--all-beatmaps", StringComparison.OrdinalIgnoreCase))
            {
                downloadAllBeatmaps = true;
            }
            else if (arg.Equals("--ignore-drafts", StringComparison.OrdinalIgnoreCase))
            {
                ignoreDrafts = true;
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
            else if (arg.Equals("--archive-duplicate-drafts", StringComparison.OrdinalIgnoreCase))
            {
                archiveDuplicateDrafts = true;
                archiveOptionSpecified = true;
            }
            else if (arg.Equals("--delete-duplicate-drafts", StringComparison.OrdinalIgnoreCase))
            {
                archiveDuplicateDrafts = false;
                archiveOptionSpecified = true;
            }
            else if (arg.Equals("--force-probe", StringComparison.OrdinalIgnoreCase))
            {
                forceProbe = true;
            }
            else if (arg.Equals("--recheck-removed", StringComparison.OrdinalIgnoreCase))
            {
                recheckRemoved = true;
            }
            else if (arg.Equals("--force", StringComparison.OrdinalIgnoreCase))
            {
                forceSummaryRefresh = true;
            }
            else if (arg.Equals("--skip-converts", StringComparison.OrdinalIgnoreCase))
            {
                skipBeatSaberConvert = true;
            }
            else if (arg.Equals("--skip-automapper", StringComparison.OrdinalIgnoreCase))
            {
                skipAutomapper = true;
            }
            else if (arg.Equals("--summary", StringComparison.OrdinalIgnoreCase))
            {
                summary = true;
            }
            else if (arg.Equals("--dry-run", StringComparison.OrdinalIgnoreCase))
            {
                dryRun = true;
            }
            else if (arg.Equals("--update-existing-timestamps", StringComparison.OrdinalIgnoreCase))
            {
                updateExistingTimestamps = true;
            }
            else if (arg.Equals("--verbose", StringComparison.OrdinalIgnoreCase))
            {
                verbose = true;
            }
            else if (DownloadPolicyArguments.TryConsume(args, ref i, policyOptions, out string? policyError))
            {
                if (policyError != null)
                {
                    WriteError(policyError);
                    invalidArguments = true;
                    break;
                }
            }
            else if (IsPublishedMapPeriodOption(arg))
            {
                if (publishedMapPeriod != null)
                {
                    invalidArguments = true;
                    break;
                }
                publishedMapPeriod = arg.ToLowerInvariant();
            }
            else if (arg.Equals("--start-id", StringComparison.OrdinalIgnoreCase))
            {
                if (hasStartId || i + 1 >= args.Length || !int.TryParse(args[++i], out startId) || startId < 1)
                {
                    invalidArguments = true;
                    break;
                }
                hasStartId = true;
            }
            else if (arg.Equals("--end-id", StringComparison.OrdinalIgnoreCase))
            {
                if (hasEndId || i + 1 >= args.Length || !int.TryParse(args[++i], out endId) || endId < 1)
                {
                    invalidArguments = true;
                    break;
                }
                hasEndId = true;
            }
            else if (arg.StartsWith("-", StringComparison.Ordinal) || synthDir != null)
            {
                invalidArguments = true;
                break;
            }
            else
            {
                synthDir = arg;
            }
        }

        if (invalidArguments ||
            ((hasStartId || hasEndId || ignoreDrafts || includeDrafts || includeUnpublished ||
              allVersions || archiveOptionSpecified || forceProbe || recheckRemoved) &&
             !downloadAllBeatmaps) ||
            (includeDrafts && ignoreDrafts) ||
            (hasStartId && hasEndId && endId < startId) ||
            (forceSummaryRefresh && !summary) ||
            (publishedMapPeriod != null && downloadAllBeatmaps) ||
            !DownloadPolicyArguments.IsValid(policyOptions) ||
            (summary && policyOptions.HasOverrides) ||
            (summary && (downloadAllBeatmaps || ignoreDrafts || includeDrafts || includeUnpublished ||
                         allVersions || archiveOptionSpecified || forceProbe || skipBeatSaberConvert ||
                         skipAutomapper || hasStartId || hasEndId || recheckRemoved ||
                         publishedMapPeriod != null || updateExistingTimestamps)) ||
            (args.Contains("--archive-duplicate-drafts", StringComparer.OrdinalIgnoreCase) &&
             args.Contains("--delete-duplicate-drafts", StringComparer.OrdinalIgnoreCase)))
        {
            WriteError("Invalid arguments.");
            PrintHelp();
            return;
        }

        var runStartTime = DateTime.UtcNow;

        // If we have an override for the synth directory, use that
        if (synthDir != null)
        {
            if (!summary)
            {
                Debug.Log($"Override synth dir is '{synthDir}'");
            }
            if (!Directory.Exists(synthDir))
            {
                Debug.LogError($"Override synth dir '{synthDir}' doesn't exist!");
                return;
            }

            FileUtils.OverrideSynthCustomContentDir = ContentRootResolver.Resolve(synthDir);
        }

        var logger = new SRLogHandler();
        logger.Verbose = verbose;
        using var installLock = InstallLock.AcquireOrNull(logger);
        if (installLock == null)
        {
            return;
        }

        if (dryRun && !summary)
        {
            WriteWarning("Dry run: checking APIs without downloading files or changing local data.");
        }
        var customFileManager = new CustomFileManager(logger);
        customFileManager.SkipBeatSaberConvert = skipBeatSaberConvert;
        customFileManager.SkipAutomapper = skipAutomapper;
        customFileManager.DryRun = dryRun;
        DownloadPolicyStore policyStore = await DownloadPolicyStore.LoadAsync(logger);
        customFileManager.DownloadPolicy = new DownloadPolicy(policyStore.Settings);
        customFileManager.DownloadPolicyOptions = policyOptions;
        customFileManager.BypassDownloadPolicy = downloadAllBeatmaps;
        using var cancellation = ConsoleCancellationScope.Create();
        var cancellationToken = cancellation.Token;

        if (summary)
        {
            await customFileManager.db.LoadExisting(logMessages: verbose);
            var unpublishedMaps = ArchiveSummary.GetUnpublishedMaps(FileUtils.CustomSongsPath);
            var missingApiMapIds = new HashSet<int>();
            if (forceSummaryRefresh)
            {
                var summaryZRepo = new DownloadManagerZ(logger, customFileManager);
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
                missingApiMapIds = await summaryZRepo.GetConfirmedMissingMapIds(mapIds, cancellationToken);
                WriteInfo(
                    $"Checked SynthRiderz availability for {mapIds.Length} map ID(s); " +
                    $"{missingApiMapIds.Count} confirmed missing.");
                WriteSuccess("Done checking SynthRiderz availability.");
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
                logger,
                logger);
            return;
        }

        var mapRepo = new MapRepo(logger, useZ: true, useSyn: true, useTorrent: true, customFileManager);

        if (dryRun)
        {
            if (!verbose)
            {
                WriteInfo("Loading local beatmap database...");
            }
            await customFileManager.db.LoadExisting();
        }
        else
        {
            if (!verbose && Console.IsOutputRedirected)
            {
                WriteInfo("Scanning installed beatmaps...");
            }
            // Init knowledge of local map files
            await mapRepo.Initialize(cancellationToken);
        }

        var zRepo = new DownloadManagerZ(logger, customFileManager);
        DownloadResult result;
        int? cdnEndId = null;

        if (downloadAllBeatmaps)
        {
            if (!verbose)
            {
                WriteInfo("Checking the latest published beatmap ID...");
            }
            var latestPublishedBeatmapId = await zRepo.GetLatestPublishedBeatmapId(cancellationToken);
            if (latestPublishedBeatmapId.HasValue)
            {
                int? requestedEndId = hasEndId ? endId : null;
                int lastCandidateId = DownloadRange.GetScanEndId(
                    startId,
                    requestedEndId,
                    latestPublishedBeatmapId.Value);
                if (startId > lastCandidateId)
                {
                    logger.ErrorLog($"Start ID {startId} is beyond the scan end ID {lastCandidateId}");
                    result = DownloadResult.failure;
                }
                else
                {
                    if (!verbose)
                    {
                        WriteInfo($"Checking beatmap IDs {startId}-{lastCandidateId}...");
                    }
                    else
                    {
                        logger.DebugLog($"Probing beatmap download IDs {startId}-{lastCandidateId}");
                    }
                    cdnEndId = lastCandidateId;
                    result = await zRepo.DownloadBeatmapsByIdWalk(
                        startId,
                        lastCandidateId,
                        latestPublishedBeatmapId.Value,
                        cancellationToken,
                        ignoreDrafts,
                        forceProbe,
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
            DateTime cutoffTimeUtc = publishedMapPeriod switch
            {
                "--last-week" => DateTime.UtcNow.AddDays(-7),
                "--last-month" => DateTime.UtcNow.AddMonths(-1),
                "--last-3months" => DateTime.UtcNow.AddMonths(-3),
                "--last-year" => DateTime.UtcNow.AddYears(-1),
                "--all-time" => DateTime.UnixEpoch,
                _ => GetIncrementalCutoff(customFileManager.db.GetLastDownloadedTime())
            };
            if (!verbose)
            {
                WriteInfo($"Checking for published beatmaps since {cutoffTimeUtc.ToLocalTime():yyyy-MM-dd HH:mm:ss zzz}...");
            }
            else
            {
                logger.DebugLog($"Downloading published beatmaps since {cutoffTimeUtc:O} through the listing APIs");
            }
            result = await mapRepo.TryDownloadWithFallbacks(cutoffTimeUtc, null, cancellationToken);
        }

        List<MapZMetadata>? unpublishedMapsForMarkers = null;
        var confirmedMissingApiMapIds = new HashSet<int>();
        if (downloadAllBeatmaps && !dryRun)
        {
            unpublishedMapsForMarkers = ArchiveSummary.GetUnpublishedMaps(FileUtils.CustomSongsPath);
            var mapIdsToCheck = customFileManager.GetDraftTrackMapIds()
                .Concat(unpublishedMapsForMarkers.Select(map => map.id))
                .Where(id => id > 0);
            int[] mapIds = mapIdsToCheck.Distinct().ToArray();
            confirmedMissingApiMapIds =
                await zRepo.GetConfirmedMissingMapIds(mapIds, cancellationToken);
            WriteInfo(
                $"Checked SynthRiderz availability for {mapIds.Length} map ID(s); " +
                $"{confirmedMissingApiMapIds.Count} confirmed missing.");
            WriteSuccess("Done checking SynthRiderz availability.");
        }

        // The published-at listing contains newly published status changes; avoid re-fetching every cached unpublished ID.
        var apiMaps = customFileManager.GetCachedApiMapMetadata();
        if (!verbose && apiMaps.Count > 0)
        {
            WriteInfo($"Processing metadata for {apiMaps.Count} beatmap(s)...");
        }
        await zRepo.ResolveDuplicateHashConflicts(cancellationToken);
        await zRepo.ArchiveSupersededInstalledVersions(apiMaps);
        await zRepo.SyncUnpublishedCopies(apiMaps);
        await zRepo.SyncPrivateCopies(apiMaps);
        if (downloadAllBeatmaps)
        {
            var draftDuplicates = zRepo.FindDownloadedDraftsWithPublishedMatches(apiMaps);
            foreach (var duplicate in draftDuplicates)
            {
                logger.DebugLog(
                    $"Downloaded draft ID {duplicate.Draft.id} '{duplicate.Draft.title}' by {duplicate.Draft.mapper} " +
                    $"also matches published ID {duplicate.Published.id} '{duplicate.Published.title}'.");
            }
            logger.DebugLog($"Found {draftDuplicates.Count} downloaded draft beatmap(s) matching a published ID by title, artist, and mapper");
            await zRepo.RemoveDownloadedDraftDuplicates(draftDuplicates, archiveDuplicateDrafts);
        }
        if (apiMaps.Count > 0)
        {
            zRepo.RemoveIdenticalArchivedVersions();
        }

        string[] newlyAddedMapPaths = customFileManager.GetNewlyAddedMapPaths();
        if (!verbose && updateExistingTimestamps)
        {
            WriteInfo("Checking timestamps for installed beatmaps...");
        }
        else if (!verbose && newlyAddedMapPaths.Length > 0)
        {
            WriteInfo($"Updating timestamps for {newlyAddedMapPaths.Length} new beatmap(s)...");
        }
        await customFileManager.UpdateSynthDBTimestamps(
            apiMaps,
            scanUnindexed: true,
            filePathsToUpdate: updateExistingTimestamps ? null : newlyAddedMapPaths,
            cancellationToken: cancellationToken);
        await customFileManager.UpdateSynthDBMapSongNames(
            apiMaps,
            updateAllMaps: downloadAllBeatmaps,
            unpublishedMaps: unpublishedMapsForMarkers,
            confirmedMissingApiMapIds: confirmedMissingApiMapIds,
            cancellationToken: cancellationToken);

        if (allVersions && cdnEndId.HasValue && result.Success)
        {
            if (!dryRun)
            {
                await customFileManager.db.Save(true);
            }
            var installer = new CdnRepositoryInstaller(
                new CdnCatalog(),
                new CdnMapStatusProvider(zRepo),
                customFileManager,
                logger);
            CdnRepositoryResult cdnResult = await installer.InstallAsync(
                new CdnRepositoryOptions(
                    FileUtils.CustomSongsPath,
                    DryRun: dryRun,
                    LatestVersionOnly: false,
                    IncludeDrafts: includeDrafts,
                    IncludeUnpublished: includeUnpublished,
                    StartId: hasStartId ? startId : null,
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
                ? $"CDN versions: {cdnResult.FilesMissing:N0} file(s) would be downloaded " +
                  $"({CdnBulkDownloader.FormatBytes(cdnResult.BytesPlanned)}); no files written."
                : $"CDN versions: {cdnResult.Downloaded:N0} downloaded, " +
                  $"{cdnResult.FilesReused:N0} reused, {cdnResult.FilesMoved:N0} moved, " +
                  $"{cdnResult.FilesCopied:N0} copied.";
            if (verbose)
            {
                logger.DebugLog(cdnMessage);
            }
            else
            {
                WriteInfo(cdnMessage);
            }
        }

        if (verbose && !dryRun)
        {
            string failedSummary = result.NewMapsFailed > 0
                ? $"; {result.NewMapsFailed} failed"
                : "";
            logger.DebugLog(
                $"Downloaded {result.NewMapsDownloaded} of {result.NewMapsFound} new maps{failedSummary}");
        }

        if (result.Success && !dryRun && result.NewMapsFailed == 0)
        {
            customFileManager.db.SetLastDownloadedTime(runStartTime);
            await customFileManager.db.Save();
        }

        if (result.Success && dryRun)
        {
            string message = $"Dry run complete: {result.NewMapsFound} map(s) would be downloaded.";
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
                    $"Run did not complete successfully: {result.NewMapsDownloaded} new map(s) downloaded, " +
                    $"{result.NewMapsFailed} failed. Review the errors above.");
            }
            else if (!dryRun && result.NewMapsFound == 0)
            {
                WriteSuccess("Update complete: no new maps found.");
            }
            else if (!dryRun)
            {
                WriteSuccess($"Update complete: {result.NewMapsDownloaded} new map(s) downloaded.");
                if (result.NewMapsDownloaded > 0)
                {
                    WriteInfo("Downloads complete.");
                    WriteInfo("Return to Synth Riders and refresh custom content.");
                }
            }
        }
    }

    private static bool IsHelpOption(string arg) =>
        arg.Equals("--help", StringComparison.OrdinalIgnoreCase) ||
        arg.Equals("-h", StringComparison.OrdinalIgnoreCase) ||
        arg.Equals("/?", StringComparison.OrdinalIgnoreCase);

    private static bool IsPublishedMapPeriodOption(string arg) =>
        arg.Equals("--last-week", StringComparison.OrdinalIgnoreCase) ||
        arg.Equals("--last-month", StringComparison.OrdinalIgnoreCase) ||
        arg.Equals("--last-3months", StringComparison.OrdinalIgnoreCase) ||
        arg.Equals("--last-year", StringComparison.OrdinalIgnoreCase) ||
        arg.Equals("--all-time", StringComparison.OrdinalIgnoreCase);

    private static DateTime GetIncrementalCutoff(DateTime lastDownloadedTimeUtc) =>
        lastDownloadedTimeUtc > DateTime.UnixEpoch
            ? lastDownloadedTimeUtc.AddSeconds(-1)
            : DateTime.UnixEpoch;

    private static void PrintHelp()
    {
        ConsoleOutput.WriteLine("srm download - download available custom content.", ConsoleColor.Cyan);
        Console.WriteLine();
        ConsoleOutput.WriteLine("Usage", ConsoleColor.Yellow);
        WriteHelpLine("  srm download [SynthRidersUC-directory] [options]");
        WriteHelpLine("  SRDownloadAll [SynthRidersUC-directory] [options]   # legacy alias");
        WriteHelpLine("  srm download --help | -h | /?");
        Console.WriteLine();

        WriteHelpLine("[SynthRidersUC-directory]");
        WriteHelpLine("  Default locations used if it is not provided:");
        WriteHelpLine(@"    Windows  C:\Program Files (x86)\Steam\steamapps\common\SynthRiders\SynthRidersUC");
        WriteHelpLine("    Mac      ~/Library/Application Support/Steam/steamapps/common/SynthRiders/SynthRidersUC");
        WriteHelpLine("    Linux    ~/.steam/steam/steamapps/common/SynthRiders/SynthRidersUC");
        Console.WriteLine();

        ConsoleOutput.WriteLine("Download selection", ConsoleColor.Cyan);
        WriteHelpLine("--last-week | --last-month | --last-3months | --last-year | --all-time");
        WriteHelpLine("  Download published maps from a time period (choose one). Default: since the last successful run.");
        WriteHelpLine("--all-beatmaps [--start-id <id>] [--end-id <id>] [--include-drafts] [--include-unpublished] [--all-versions] [--force-probe] [--recheck-removed]");
        WriteHelpLine("  Probe beatmap IDs from <start> (default 1) through <end>, or 100 past the latest published ID.");
        WriteHelpLine("  Default: published, non-draft maps only, current version.");
        WriteHelpLine("  --include-drafts includes DRAFT- and is_draft maps.");
        WriteHelpLine("  --include-unpublished includes visible unpublished maps.");
        WriteHelpLine("  --all-versions also installs older CDN versions for the scanned IDs.");
        WriteHelpLine("  --force-probe retries cached missing IDs; --ignore-drafts is the legacy default.");
        WriteHelpLine("  --recheck-removed checks IDs that were previously confirmed removed.");
        WriteHelpLine("--skip-converts, --skip-automapper");
        WriteHelpLine("  Exclude Beat Saber converts or Automapper maps.");
        Console.WriteLine();

        ConsoleOutput.WriteLine("Policy", ConsoleColor.Cyan);
        WriteHelpLine("--allow-uploader <id> [--types <list>]");
        WriteHelpLine("  Allow one blocked uploader for this run, optionally for selected content types.");
        WriteHelpLine("--allow-content <map|stage|avatar|playlist>:<id>");
        WriteHelpLine("  Allow one blocked content item for this run.");
        WriteHelpLine("--override-policy --reason \"text\"");
        WriteHelpLine("  Bypass policy for this run and record why.");
        WriteHelpLine("--all-beatmaps bypasses policy but reports items that would have failed.");
        WriteHelpLine("Manage persistent blocks and thresholds with 'srm policy'.");
        Console.WriteLine();

        ConsoleOutput.WriteLine("Content downloads", ConsoleColor.Cyan);
        WriteHelpLine("--type <stage|avatar|playlist> [--all] [--dry-run] [--verbose]");
        WriteHelpLine("  Download stages, avatars, or playlists from their bare-array API collections.");
        WriteHelpLine("  --all (or --all-stages, --all-avatars, --all-playlists) includes unpublished items.");
        WriteHelpLine("  Content goes to CustomStages, CustomAvatars (or legacy Avatars), and CustomPlaylists.");
        Console.WriteLine();

        ConsoleOutput.WriteLine("Other options", ConsoleColor.Cyan);
        WriteHelpLine("--summary [--force] [--dry-run]");
        WriteHelpLine("  Reconcile archives and show the installed-map inventory; unpublished status uses the local cache.");
        WriteHelpLine("  --force rechecks cached unpublished, DRAFT, and UNPUBLISHED-folder IDs against SynthRiderz.com.");
        WriteHelpLine("  --dry-run previews changes.");
        WriteHelpLine("--dry-run");
        WriteHelpLine("  Preview API results without changing files, SynthDB, or caches.");
        WriteHelpLine("--update-existing-timestamps");
        WriteHelpLine("  Check timestamps for all installed maps (normally only new maps are checked).");
        WriteHelpLine("--synth-password <value> | --synth-password-file <path>");
        WriteHelpLine("  Read encrypted .synth metadata with a runtime-only password. Use one option.");
        WriteHelpLine("--archive-duplicate-drafts | --delete-duplicate-drafts");
        WriteHelpLine("  For --all-beatmaps, archive duplicate drafts by default or delete them.");
        WriteHelpLine("--verbose");
        WriteHelpLine("  Show detailed processing and request logs.");
    }

    private static void WriteHelpLine(string text, ConsoleColor defaultColor = ConsoleColor.Gray)
    {
        int start = 0;
        foreach (Match match in HelpTokenRegex.Matches(text))
        {
            ConsoleOutput.Write(text.Substring(start, match.Index - start), defaultColor);
            ConsoleOutput.Write(match.Value, match.Value.StartsWith("<", StringComparison.Ordinal) ||
                match.Value.StartsWith("[", StringComparison.Ordinal)
                ? ConsoleColor.Yellow
                : ConsoleColor.Cyan);
            start = match.Index + match.Length;
        }

        ConsoleOutput.WriteLine(text.Substring(start), defaultColor);
    }

    private static void WriteInfo(string message) =>
        ConsoleOutput.WriteLine(message, ConsoleColor.Cyan);

    private static void WriteSuccess(string message) =>
        ConsoleOutput.WriteLine(message, ConsoleColor.Green);

    private static void WriteWarning(string message) =>
        ConsoleOutput.WriteLine(message, ConsoleColor.Yellow);

    private static void WriteError(string message) =>
        ConsoleOutput.WriteLine(message, ConsoleColor.Red, isError: true);
}
#endif
