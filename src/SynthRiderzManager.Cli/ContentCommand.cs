using SynthRiderzManager.Content;
using SynthRiderzManager.Core;
using SynthRiderzManager.Core.Models;

namespace SynthRiderzManager.Cli;

internal static class ContentCommand
{
    internal static async Task<int> RunAsync(string[] args)
    {
        if (!SynthPasswordOptions.TryExtract(args, out string[] commandArgs, out string? passwordError))
        {
            ConsoleOutput.WriteErrorLine(passwordError);
            return 2;
        }
        args = commandArgs;

        if (args.Length > 0 && args[0].Equals("recheck", StringComparison.OrdinalIgnoreCase))
        {
            if (args.Any(IsHelpOption))
            {
                PrintRecheckHelp();
                return 0;
            }
            return await RunRecheckAsync(args.Skip(1).ToArray());
        }

        if (args.Length == 0 || args.Any(IsHelpOption))
        {
            PrintHelp();
            return 0;
        }

        List<ContentType>? requestedTypes = TryGetRequestedTypes(args);
        if (requestedTypes is { Count: 1 } && requestedTypes[0] == ContentType.Map)
        {
            return await SynthRiderzManager.Downloads.DownloadAllCommand.RunAsync(
                RemoveTypeOptions(args));
        }

        bool typeSpecified = false;
        var contentTypes = new List<ContentType>();
        string? synthDir = null;
        bool includeUnpublished = false;
        bool bypassPolicy = false;
        bool dryRun = false;
        bool verbose = false;
        bool recheckRemoved = false;
        bool updateExistingTimestamps = false;
        StagePlatformSelection stagePlatforms = StagePlatformSelection.Pc;
        StagePlatformSelection legacyStagePlatforms = StagePlatformSelection.None;
        var policyOptions = new DownloadPolicyOptions();
        var errors = new CliArgumentErrors();
        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            if (arg.Equals("--type", StringComparison.OrdinalIgnoreCase))
            {
                if (i + 1 >= args.Length)
                {
                    errors.MissingValue("--type", "beatmap, stage, avatar, or playlist");
                    continue;
                }
                string value = args[++i];
                if (!TryParseContentTypes(value, contentTypes))
                {
                    errors.InvalidValue(value, "--type", "beatmap, stage, avatar, or playlist");
                    continue;
                }
                typeSpecified = true;
            }
            else if (arg.StartsWith("--type=", StringComparison.OrdinalIgnoreCase))
            {
                string value = arg["--type=".Length..];
                if (!TryParseContentTypes(value, contentTypes))
                {
                    errors.InvalidValue(value, "--type", "beatmap, stage, avatar, or playlist");
                    continue;
                }
                typeSpecified = true;
            }
            else if (arg.Equals("--all", StringComparison.OrdinalIgnoreCase))
            {
                includeUnpublished = true;
                bypassPolicy = true;
            }
            else if (DownloadPolicyArguments.TryConsume(args, ref i, policyOptions, out string? policyError))
            {
                if (policyError != null)
                {
                    errors.Add(policyError);
                }
            }
            else if (arg.Equals("--stage-platform", StringComparison.OrdinalIgnoreCase) ||
                     arg.Equals("--legacy-stages", StringComparison.OrdinalIgnoreCase) ||
                     arg.Equals("--legacy-stage-platform", StringComparison.OrdinalIgnoreCase))
            {
                bool legacy = !arg.Equals("--stage-platform", StringComparison.OrdinalIgnoreCase);
                string option = legacy ? "--legacy-stages" : "--stage-platform";
                if (i + 1 >= args.Length)
                {
                    errors.MissingValue(option, "pc, quest, or both");
                    continue;
                }
                string value = args[++i];
                if (!StagePlatformSelections.TryParse(value, out StagePlatformSelection selection))
                {
                    errors.InvalidValue(value, option, "pc, quest, or both");
                    continue;
                }
                if (legacy)
                {
                    legacyStagePlatforms = selection;
                }
                else
                {
                    stagePlatforms = selection;
                }
            }
            else if (arg.StartsWith("--stage-platform=", StringComparison.OrdinalIgnoreCase) ||
                     arg.StartsWith("--legacy-stages=", StringComparison.OrdinalIgnoreCase) ||
                     arg.StartsWith("--legacy-stage-platform=", StringComparison.OrdinalIgnoreCase))
            {
                bool legacy = !arg.StartsWith("--stage-platform=", StringComparison.OrdinalIgnoreCase);
                string value = arg[(legacy
                    ? arg.StartsWith("--legacy-stages=", StringComparison.OrdinalIgnoreCase)
                        ? "--legacy-stages=".Length
                        : "--legacy-stage-platform=".Length
                    : "--stage-platform=".Length)..];
                if (!StagePlatformSelections.TryParse(value, out StagePlatformSelection selection))
                {
                    errors.InvalidValue(
                        value,
                        legacy ? "--legacy-stages" : "--stage-platform",
                        "pc, quest, or both");
                    continue;
                }
                if (legacy)
                {
                    legacyStagePlatforms = selection;
                }
                else
                {
                    stagePlatforms = selection;
                }
            }
            else if (arg.Equals("--stagedroid", StringComparison.OrdinalIgnoreCase))
            {
                stagePlatforms = StagePlatformSelection.Quest;
            }
            else if (arg.Equals("--stagequest", StringComparison.OrdinalIgnoreCase))
            {
                legacyStagePlatforms = StagePlatformSelection.Quest;
            }
            else if (arg.Equals("--dry-run", StringComparison.OrdinalIgnoreCase))
            {
                dryRun = true;
            }
            else if (arg.Equals("--recheck-removed", StringComparison.OrdinalIgnoreCase))
            {
                recheckRemoved = true;
            }
            else if (arg.Equals("--refresh-timestamps", StringComparison.OrdinalIgnoreCase))
            {
                updateExistingTimestamps = true;
            }
            else if (arg.Equals("--verbose", StringComparison.OrdinalIgnoreCase))
            {
                verbose = true;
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

        if (!typeSpecified || contentTypes.Count == 0)
        {
            errors.MissingRequired("--type");
        }
        if (policyOptions.BypassPolicy && string.IsNullOrWhiteSpace(policyOptions.OverrideReason))
        {
            errors.Requires("--override-policy", "--reason");
        }

        if (errors.HasErrors)
        {
            ConsoleOutput.WriteErrorLine("Invalid arguments.");
            errors.WriteToStderr();
            PrintHelp();
            return 2;
        }
        contentTypes = contentTypes.Distinct().ToList();

        if (synthDir != null)
        {
            synthDir = ContentRootResolver.Normalize(synthDir);
            if (!Directory.Exists(synthDir))
            {
                ConsoleOutput.WriteErrorLine($"Directory '{synthDir}' doesn't exist.");
                return 2;
            }
            FileUtils.OverrideSynthCustomContentDir = ContentRootResolver.Resolve(synthDir);
        }

        int exitCode = 0;
        if (contentTypes.Contains(ContentType.Map))
        {
            exitCode = await SynthRiderzManager.Downloads.DownloadAllCommand.RunAsync(
                RemoveTypeOptions(args));
        }
        List<ContentType> nonMapTypes = contentTypes
            .Where(type => type != ContentType.Map)
            .ToList();
        if (nonMapTypes.Count == 0)
        {
            return exitCode;
        }

        var logger = new ConsoleLogHandler
        {
            Verbose = verbose
        };
        using var installLock = InstallLock.AcquireOrNull(logger);
        if (installLock == null)
        {
            return 1;
        }

        if (dryRun)
        {
            ConsoleOutput.WriteLogLine(
                $"Dry run: checking {string.Join(", ", nonMapTypes.Select(ContentTypeName))} downloads without writing files.");
        }

        using var cancellation = ConsoleCancellationScope.Create();
        DownloadPolicyStore policyStore = await DownloadPolicyStore.LoadAsync(
            logger,
            includeLibrary: true);
        var database = new LocalDatabase(logger);
        await database.LoadExisting();
        var customFileManager = new CustomFileManager(logger)
        {
            DryRun = dryRun,
        };
        var manager = new ContentDownloadManager(
            logger,
            downloadPolicy: new DownloadPolicy(policyStore.Settings),
            policyOptions: policyOptions,
            database: database,
            customFileManager: customFileManager);
        foreach (ContentType contentType in nonMapTypes)
        {
            ContentDownloadResult result = await manager.DownloadAsync(
                contentType,
                includeUnpublished,
                dryRun,
                cancellation.Token,
                bypassPolicy: bypassPolicy,
                recheckRemoved: recheckRemoved,
                updateExistingTimestamps: updateExistingTimestamps,
                stagePlatforms: stagePlatforms,
                legacyStagePlatforms: legacyStagePlatforms);
            if (dryRun)
            {
                ConsoleOutput.WriteLogLine(
                    $"Dry run: {Pluralize.Count(result.Found, $"{ContentTypeName(contentType)} item")}; " +
                    $"{result.Planned} would be downloaded; {result.Reused} reused; " +
                    $"{result.Skipped} unpublished skipped; {result.PolicySkipped} policy skipped" +
                    PlatformSuffix(result) + LegacySuffix(result) + ".");
            }
            else
            {
                ConsoleOutput.WriteLogLine(
                    $"Downloaded {result.Downloaded} of {result.Found} " +
                    $"{Pluralize.Word(result.Found, $"{ContentTypeName(contentType)} item")}; " +
                    $"{result.Reused} reused; {result.Failed} failed; " +
                    $"{result.Skipped} unpublished skipped; {result.PolicySkipped} policy skipped" +
                    PlatformSuffix(result) + LegacySuffix(result) + "; " +
                    $"{Pluralize.Count(result.Refreshed, "timestamp")} refreshed.");
            }
            if (!result.Success)
            {
                exitCode = 1;
            }
        }
        if (!dryRun)
        {
            await database.Save();
        }
        if (exitCode == 0 && !dryRun && nonMapTypes.Count > 0)
        {
            ConsoleOutput.WriteLogLine("Downloads complete.");
            if (SynthRidersProcessGuard.Check(out _) ==
                SynthRidersProcessGuard.CheckResult.Running)
            {
                ConsoleOutput.WriteLogLine(
                    "Return to Synth Riders and refresh custom content.");
            }
        }
        return exitCode;
    }

    private static async Task<int> RunRecheckAsync(string[] args)
    {
        if (args.Length == 0 || args.Any(IsHelpOption))
        {
            PrintRecheckHelp();
            return 0;
        }

        string? contentKey = null;
        string? synthDir = null;
        bool verbose = false;
        var errors = new CliArgumentErrors();
        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            if (arg.Equals("--verbose", StringComparison.OrdinalIgnoreCase))
            {
                verbose = true;
            }
            else if (arg.StartsWith("-", StringComparison.Ordinal))
            {
                errors.UnknownOption(arg);
            }
            else if (contentKey == null &&
                     DownloadPolicy.TryParseContentKey(arg, out _, out _))
            {
                contentKey = arg;
            }
            else if (synthDir == null)
            {
                synthDir = arg;
            }
            else
            {
                errors.Unexpected(arg);
            }
        }

        ContentType contentType = default;
        int contentId = 0;
        if (contentKey == null)
        {
            errors.MissingRequiredArgument("<map|stage|avatar|playlist>:<id>");
        }
        else if (!DownloadPolicy.TryParseContentKey(contentKey, out contentType, out contentId))
        {
            errors.InvalidValue(contentKey, "content key", "<map|stage|avatar|playlist>:<id>");
        }

        if (errors.HasErrors)
        {
            return InvalidRecheckArguments(errors);
        }

        if (synthDir != null)
        {
            synthDir = ContentRootResolver.Normalize(synthDir);
            if (!Directory.Exists(synthDir))
            {
                ConsoleOutput.WriteErrorLine($"Directory '{synthDir}' doesn't exist.");
                return 2;
            }
            FileUtils.OverrideSynthCustomContentDir = ContentRootResolver.Resolve(synthDir);
        }

        var logger = new ConsoleLogHandler
        {
            Verbose = verbose
        };
        using var installLock = InstallLock.AcquireOrNull(logger);
        if (installLock == null)
        {
            return 1;
        }

        var database = new LocalDatabase(logger);
        await database.LoadExisting();
        bool cleared = database.ClearContentTombstone(contentType, contentId);
        ConsoleOutput.WriteLogLine(
            cleared
                ? $"Cleared removed tombstone for {contentType}:{contentId}."
                : $"No removed tombstone for {contentType}:{contentId}.");

        if (contentType != ContentType.Map)
        {
            ConsoleOutput.WriteLogLine("The next download for this content type will check the item again.");
            await database.Save();
            return 0;
        }

        var customFileManager = new CustomFileManager(logger);
        customFileManager.db = database;
        var manager = new SynthriderzDownloadManager(logger, customFileManager);
        using var cancellation = ConsoleCancellationScope.Create();
        DownloadResult result = await manager.DownloadBeatmapsByIdWalk(
            contentId,
            contentId,
            contentId,
            cancellation.Token,
            recheckRemoved: true);
        await database.Save();
        ConsoleOutput.WriteLogLine(
            result.Success
                ? $"Rechecked map {contentId}: {result.NewMapsDownloaded} downloaded."
                : $"Recheck of map {contentId} failed; review the errors above.");
        return result.Success ? 0 : 1;
    }

    private static int InvalidRecheckArguments(CliArgumentErrors? errors = null)
    {
        ConsoleOutput.WriteErrorLine("Invalid arguments.");
        errors?.WriteToStderr();
        PrintRecheckHelp();
        return 2;
    }

    private static void PrintRecheckHelp()
    {
        ConsoleOutput.WriteHelpSection("Usage");
        ConsoleOutput.WriteHelpLine("  srm content recheck <map|stage|avatar|playlist>:<id> [directory] [--verbose]");
        Console.WriteLine();
        ConsoleOutput.WriteHelpLine("Clears a confirmed-removed tombstone and checks the item again.");
        ConsoleOutput.WriteHelpLine("Maps are probed immediately; other content types are checked by the next download.");
    }

    internal static bool IsContentRequest(string[] args) =>
        args.Any(arg =>
            arg.Equals("--type", StringComparison.OrdinalIgnoreCase) ||
            arg.StartsWith("--type=", StringComparison.OrdinalIgnoreCase));

    private static List<ContentType>? TryGetRequestedTypes(string[] args)
    {
        var types = new List<ContentType>();
        bool found = false;
        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            if (arg.Equals("--type", StringComparison.OrdinalIgnoreCase))
            {
                if (i + 1 >= args.Length || !TryParseContentTypes(args[++i], types))
                {
                    return null;
                }
                found = true;
            }
            else if (arg.StartsWith("--type=", StringComparison.OrdinalIgnoreCase))
            {
                if (!TryParseContentTypes(arg["--type=".Length..], types))
                {
                    return null;
                }
                found = true;
            }
        }
        return found ? types.Distinct().ToList() : null;
    }

    internal static bool TryParseContentTypes(string value, List<ContentType> types)
    {
        string[] tokens = value.Split(
            new[] { ',', ';' },
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (tokens.Length == 0)
        {
            return false;
        }

        foreach (string token in tokens)
        {
            if (!TryParseContentType(token, out ContentType contentType))
            {
                return false;
            }
            if (!types.Contains(contentType))
            {
                types.Add(contentType);
            }
        }
        return true;
    }

    private static bool TryParseContentType(string value, out ContentType contentType)
    {
        string normalized = value.Trim().TrimEnd('s').ToLowerInvariant();
        if (normalized is "beatmap" or "map")
        {
            contentType = ContentType.Map;
            return true;
        }
        if (normalized == "stage")
        {
            contentType = ContentType.Stage;
            return true;
        }
        if (normalized == "avatar")
        {
            contentType = ContentType.Avatar;
            return true;
        }
        if (normalized == "playlist")
        {
            contentType = ContentType.Playlist;
            return true;
        }
        contentType = default;
        return false;
    }

    private static string PlatformSuffix(ContentDownloadResult result) =>
        result.PlatformSkipped > 0
            ? $"; {result.PlatformSkipped} stage not published for the selected platform"
            : "";

    private static string LegacySuffix(ContentDownloadResult result) =>
        result.LegacySkipped > 0
            ? $"; {result.LegacySkipped} legacy stage skipped"
            : "";

    private static string ContentTypeName(ContentType contentType) =>
        contentType.ToString().ToLowerInvariant();

    private static string[] RemoveTypeOptions(string[] args)
    {
        var result = new List<string>();
        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            if (arg.Equals("--type", StringComparison.OrdinalIgnoreCase))
            {
                i++;
                continue;
            }
            if (arg.StartsWith("--type=", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            if (arg.Equals("--stage-platform", StringComparison.OrdinalIgnoreCase) ||
                arg.Equals("--legacy-stages", StringComparison.OrdinalIgnoreCase) ||
                arg.Equals("--legacy-stage-platform", StringComparison.OrdinalIgnoreCase))
            {
                i++;
                continue;
            }
            if (arg.StartsWith("--stage-platform=", StringComparison.OrdinalIgnoreCase) ||
                arg.StartsWith("--legacy-stages=", StringComparison.OrdinalIgnoreCase) ||
                arg.StartsWith("--legacy-stage-platform=", StringComparison.OrdinalIgnoreCase) ||
                arg.Equals("--stagedroid", StringComparison.OrdinalIgnoreCase) ||
                arg.Equals("--stagequest", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            result.Add(arg);
        }
        return result.ToArray();
    }

    private static bool IsHelpOption(string arg) =>
        arg.Equals("--help", StringComparison.OrdinalIgnoreCase) ||
        arg.Equals("-h", StringComparison.OrdinalIgnoreCase);

    private static void PrintHelp()
    {
        ConsoleOutput.WriteHelpTitle(
            "srm content - download multiple content types (alias: srm download --type).");
        Console.WriteLine();
        ConsoleOutput.WriteHelpSection("Usage");
        ConsoleOutput.WriteHelpLine("  srm content [directory] --type <beatmap|stage|avatar|playlist>[,...] [options]");
        ConsoleOutput.WriteHelpLine("  srm download --type <beatmap|stage|avatar|playlist>[,...] [options] [directory]");
        ConsoleOutput.WriteHelpLine("  srm content --help | -h");
        Console.WriteLine();
        ConsoleOutput.WriteHelpLine("  --type accepts comma-separated or repeated values; singular and plural");
        ConsoleOutput.WriteHelpLine("  names are accepted. Without --type, srm download handles beatmaps.");
        Console.WriteLine();
        ConsoleOutput.WriteHelpSection("Options");
        ConsoleOutput.WriteHelpLine("  --all");
        ConsoleOutput.WriteHelpLine("      Include unpublished items and bypass policy. With beatmaps, also scan all map IDs.");
        ConsoleOutput.WriteHelpLine("  --dry-run");
        ConsoleOutput.WriteHelpLine("      List what would be downloaded without writing files.");
        ConsoleOutput.WriteHelpLine("  --allow-uploader <id> [--types <list>], --allow-content <type>:<id>");
        ConsoleOutput.WriteHelpLine("      Allow one blocked uploader or content item for this run.");
        ConsoleOutput.WriteHelpLine("  --override-policy --reason \"text\"");
        ConsoleOutput.WriteHelpLine("      Bypass policy for this run and record why.");
        ConsoleOutput.WriteHelpLine("  --recheck-removed");
        ConsoleOutput.WriteHelpLine("      Check items that were previously confirmed removed.");
        ConsoleOutput.WriteHelpLine("  --refresh-timestamps");
        ConsoleOutput.WriteHelpLine("      Refresh filesystem and SynthDB timestamps for installed content.");
        ConsoleOutput.WriteHelpLine("  --stage-platform <pc|quest|both>");
        ConsoleOutput.WriteHelpLine("      Current stage files: pc (.stage), quest (.stagedroid), or both. Default pc.");
        ConsoleOutput.WriteHelpLine("      --stagedroid is an alias for --stage-platform quest.");
        ConsoleOutput.WriteHelpLine("  --legacy-stages <pc|quest|both>");
        ConsoleOutput.WriteHelpLine("      Also download legacy stage templates: pc (.stage/.spinstage)");
        ConsoleOutput.WriteHelpLine("      or quest (.stagequest/.spinstagequest). Default none when the");
        ConsoleOutput.WriteHelpLine("      target uses the modern SynthRidersUC layout. --stagequest selects quest.");
        ConsoleOutput.WriteHelpLine("  --verbose");
        ConsoleOutput.WriteHelpLine("      Show request and file details.");
        ConsoleOutput.WriteHelpLine("  --synth-password <value> | --synth-password-file <path>");
        ConsoleOutput.WriteHelpLine("      Read encrypted .synth metadata with a runtime-only password. Use one option.");
        ConsoleOutput.WriteHelpLine("  [directory]");
        ConsoleOutput.WriteHelpLine("      SynthRidersUC content root. Defaults to the detected installation.");
        Console.WriteLine();
        ConsoleOutput.WriteHelpLine("Content goes to CustomSongs, CustomStages, CustomAvatars (or classic Avatars), and CustomPlaylists.");
        ConsoleOutput.WriteHelpLine("Downloads are staged in a partial file and moved into place only after they complete.");
        ConsoleOutput.WriteHelpLine("Use 'srm content recheck <type>:<id>' to clear a tombstone without downloading.");
    }
}
