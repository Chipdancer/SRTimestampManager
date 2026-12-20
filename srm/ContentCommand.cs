using SRCustomLib;
using SRTimestampLib;
using SRTimestampLib.Models;

namespace SynthRiderzManager;

internal static class ContentCommand
{
    internal static async Task<int> RunAsync(string[] args)
    {
        if (!SynthPasswordOptions.TryExtract(args, out string[] commandArgs, out string? passwordError))
        {
            Console.Error.WriteLine(passwordError);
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

        string? typeText = null;
        string? synthDir = null;
        bool includeUnpublished = false;
        bool bypassPolicy = false;
        bool dryRun = false;
        bool verbose = false;
        bool recheckRemoved = false;
        bool updateExistingTimestamps = false;
        bool invalidArguments = false;
        var policyOptions = new DownloadPolicyOptions();
        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            if (arg.Equals("--type", StringComparison.OrdinalIgnoreCase))
            {
                if (typeText != null || i + 1 >= args.Length)
                {
                    invalidArguments = true;
                    break;
                }
                typeText = args[++i];
            }
            else if (arg.StartsWith("--type=", StringComparison.OrdinalIgnoreCase))
            {
                if (typeText != null)
                {
                    invalidArguments = true;
                    break;
                }
                typeText = arg["--type=".Length..];
            }
            else if (arg.Equals("--all", StringComparison.OrdinalIgnoreCase) ||
                     arg.Equals("--all-content", StringComparison.OrdinalIgnoreCase) ||
                     arg.Equals("--all-stages", StringComparison.OrdinalIgnoreCase) ||
                     arg.Equals("--all-avatars", StringComparison.OrdinalIgnoreCase) ||
                     arg.Equals("--all-playlists", StringComparison.OrdinalIgnoreCase))
            {
                includeUnpublished = true;
                bypassPolicy = true;
            }
            else if (DownloadPolicyArguments.TryConsume(args, ref i, policyOptions, out string? policyError))
            {
                if (policyError != null)
                {
                    Console.Error.WriteLine(policyError);
                    invalidArguments = true;
                    break;
                }
            }
            else if (arg.Equals("--dry-run", StringComparison.OrdinalIgnoreCase))
            {
                dryRun = true;
            }
            else if (arg.Equals("--recheck-removed", StringComparison.OrdinalIgnoreCase))
            {
                recheckRemoved = true;
            }
            else if (arg.Equals("--update-existing-timestamps", StringComparison.OrdinalIgnoreCase))
            {
                updateExistingTimestamps = true;
            }
            else if (arg.Equals("--verbose", StringComparison.OrdinalIgnoreCase))
            {
                verbose = true;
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
            typeText == null ||
            !TryParseContentType(typeText, out ContentType contentType) ||
            !DownloadPolicyArguments.IsValid(policyOptions))
        {
            Console.Error.WriteLine("Invalid arguments.");
            PrintHelp();
            return 2;
        }

        if (synthDir != null)
        {
            if (!Directory.Exists(synthDir))
            {
                Console.Error.WriteLine($"Directory '{synthDir}' doesn't exist.");
                return 2;
            }
            FileUtils.OverrideSynthCustomContentDir = ContentRootResolver.Resolve(synthDir);
        }

        var logger = new SRLogHandler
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
            Console.WriteLine($"Dry run: checking {contentType} downloads without writing files.");
        }

        using var cancellation = ConsoleCancellationScope.Create();
        DownloadPolicyStore policyStore = await DownloadPolicyStore.LoadAsync(logger);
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
        ContentDownloadResult result = await manager.DownloadAsync(
            contentType,
            includeUnpublished,
            dryRun,
            cancellation.Token,
            bypassPolicy: bypassPolicy,
            recheckRemoved: recheckRemoved,
            updateExistingTimestamps: updateExistingTimestamps);
        if (!dryRun)
        {
            await database.Save();
        }

        if (dryRun)
        {
            Console.WriteLine(
                $"Dry run: {result.Found} {contentType} item(s); " +
                $"{result.Planned} would be downloaded; {result.Skipped} unpublished skipped; " +
                $"{result.PolicySkipped} policy skipped.");
        }
        else
        {
            Console.WriteLine(
                $"Downloaded {result.Downloaded} of {result.Found} {contentType} item(s); " +
                $"{result.Failed} failed; {result.Skipped} unpublished skipped; " +
                $"{result.PolicySkipped} policy skipped; {result.Refreshed} timestamp(s) refreshed.");
            if (result.Downloaded > 0)
            {
                Console.WriteLine("Downloads complete.");
                Console.WriteLine("Return to Synth Riders and refresh custom content.");
            }
        }
        return result.Success ? 0 : 1;
    }

    private static async Task<int> RunRecheckAsync(string[] args)
    {
        if (args.Length == 0 || args.Any(IsHelpOption))
        {
            PrintRecheckHelp();
            return 0;
        }

        string? typeText = null;
        int contentId = 0;
        string? synthDir = null;
        bool verbose = false;
        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            if (arg.Equals("--type", StringComparison.OrdinalIgnoreCase))
            {
                if (typeText != null || i + 1 >= args.Length)
                {
                    return InvalidRecheckArguments();
                }
                typeText = args[++i];
            }
            else if (arg.Equals("--content-id", StringComparison.OrdinalIgnoreCase) ||
                     arg.Equals("--id", StringComparison.OrdinalIgnoreCase))
            {
                if (contentId != 0 || i + 1 >= args.Length ||
                    !int.TryParse(args[++i], out contentId) || contentId <= 0)
                {
                    return InvalidRecheckArguments();
                }
            }
            else if (arg.Equals("--verbose", StringComparison.OrdinalIgnoreCase))
            {
                verbose = true;
            }
            else if (arg.StartsWith("-", StringComparison.Ordinal) || synthDir != null)
            {
                return InvalidRecheckArguments();
            }
            else
            {
                synthDir = arg;
            }
        }

        if (typeText == null || contentId <= 0 ||
            !TryParseContentType(typeText, out ContentType contentType))
        {
            return InvalidRecheckArguments();
        }

        if (synthDir != null)
        {
            if (!Directory.Exists(synthDir))
            {
                Console.Error.WriteLine($"Directory '{synthDir}' doesn't exist.");
                return 2;
            }
            FileUtils.OverrideSynthCustomContentDir = ContentRootResolver.Resolve(synthDir);
        }

        var logger = new SRLogHandler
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
        Console.WriteLine(
            cleared
                ? $"Cleared removed tombstone for {contentType}:{contentId}."
                : $"No removed tombstone for {contentType}:{contentId}.");

        if (contentType != ContentType.Map)
        {
            Console.WriteLine("The next download for this content type will check the item again.");
            await database.Save();
            return 0;
        }

        var customFileManager = new CustomFileManager(logger);
        customFileManager.db = database;
        var manager = new DownloadManagerZ(logger, customFileManager);
        using var cancellation = ConsoleCancellationScope.Create();
        DownloadResult result = await manager.DownloadBeatmapsByIdWalk(
            contentId,
            contentId,
            contentId,
            cancellation.Token,
            recheckRemoved: true);
        await database.Save();
        Console.WriteLine(
            result.Success
                ? $"Rechecked map {contentId}: {result.NewMapsDownloaded} downloaded."
                : $"Recheck of map {contentId} failed; review the errors above.");
        return result.Success ? 0 : 1;
    }

    private static int InvalidRecheckArguments()
    {
        Console.Error.WriteLine("Invalid arguments.");
        PrintRecheckHelp();
        return 2;
    }

    private static void PrintRecheckHelp()
    {
        Console.WriteLine("Usage: srm content recheck --type <map|stage|avatar|playlist> --content-id <id> [directory]");
        Console.WriteLine();
        Console.WriteLine("Clears a confirmed-removed tombstone and checks the item again.");
        Console.WriteLine("Maps are probed immediately; other content types are checked by the next download.");
    }

    internal static bool IsContentRequest(string[] args) =>
        args.Any(arg =>
            arg.Equals("--type", StringComparison.OrdinalIgnoreCase) ||
            arg.StartsWith("--type=", StringComparison.OrdinalIgnoreCase) ||
            arg.Equals("--all-stages", StringComparison.OrdinalIgnoreCase) ||
            arg.Equals("--all-avatars", StringComparison.OrdinalIgnoreCase) ||
            arg.Equals("--all-playlists", StringComparison.OrdinalIgnoreCase));

    private static bool TryParseContentType(string value, out ContentType contentType)
    {
        string normalized = value.Trim().TrimEnd('s').ToLowerInvariant();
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

    private static bool IsHelpOption(string arg) =>
        arg.Equals("--help", StringComparison.OrdinalIgnoreCase) ||
        arg.Equals("-h", StringComparison.OrdinalIgnoreCase) ||
        arg.Equals("/?", StringComparison.OrdinalIgnoreCase) ||
        arg.Equals("help", StringComparison.OrdinalIgnoreCase);

    private static void PrintHelp()
    {
        Console.WriteLine("srm download - download Synth Riders stages, avatars, and playlists.");
        Console.WriteLine();
        Console.WriteLine("Usage");
        Console.WriteLine("  srm download --type <stage|avatar|playlist> [options] [directory]");
        Console.WriteLine("  srm download --type <stage|avatar|playlist> --help");
        Console.WriteLine();
        Console.WriteLine("Options");
        Console.WriteLine("  --all, --all-stages, --all-avatars, --all-playlists");
        Console.WriteLine("      Include unpublished items and bypass policy. The default downloads published items only.");
        Console.WriteLine("  --dry-run");
        Console.WriteLine("      List what would be downloaded without writing files.");
        Console.WriteLine("  --allow-uploader <id> [--types <list>], --allow-content <type>:<id>");
        Console.WriteLine("      Allow one blocked uploader or content item for this run.");
        Console.WriteLine("  --override-policy --reason \"text\"");
        Console.WriteLine("      Bypass policy for this run and record why.");
        Console.WriteLine("  --recheck-removed");
        Console.WriteLine("      Check items that were previously confirmed removed.");
        Console.WriteLine("  --update-existing-timestamps");
        Console.WriteLine("      Refresh filesystem and SynthDB timestamps for installed content.");
        Console.WriteLine("  --verbose");
        Console.WriteLine("      Show request and file details.");
        Console.WriteLine("  --synth-password <value> | --synth-password-file <path>");
        Console.WriteLine("      Read encrypted .synth metadata with a runtime-only password. Use one option.");
        Console.WriteLine("  [directory]");
        Console.WriteLine("      SynthRidersUC content root. Defaults to the detected installation.");
        Console.WriteLine();
        Console.WriteLine("Content goes to CustomStages, CustomAvatars (or legacy Avatars), and CustomPlaylists.");
        Console.WriteLine("Downloads are staged in a partial file and moved into place only after they complete.");
        Console.WriteLine("Use 'srm content recheck' to clear a tombstone without downloading.");
    }
}
