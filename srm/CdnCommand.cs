using SRCustomLib;
using SRTimestampLib;

namespace SynthRiderzManager;

internal static class CdnCommand
{
    internal static async Task<int> RunAsync(string[] args)
    {
        if (args.Any(IsHelpOption))
        {
            PrintHelp();
            return 0;
        }

        string? outputDirectory = null;
        string? libraryDirectory = null;
        bool install = false;
        bool dryRun = false;
        bool overwrite = false;
        bool latestVersionOnly = true;
        bool versionSelectionSpecified = false;
        bool allVersions = false;
        bool includeDrafts = false;
        bool includeUnpublished = false;
        bool verifyEtag = false;
        bool verbose = false;
        int? startId = null;
        int? endId = null;
        int maxConcurrentDownloads = 4;
        int timeoutSeconds = 120;
        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            if (arg.Equals("--install", StringComparison.OrdinalIgnoreCase) ||
                arg.Equals("--repository", StringComparison.OrdinalIgnoreCase))
            {
                install = true;
            }
            else if (arg.Equals("--library", StringComparison.OrdinalIgnoreCase))
            {
                if (libraryDirectory != null || i + 1 >= args.Length)
                {
                    return InvalidArguments();
                }
                libraryDirectory = args[++i];
            }
            else if (arg.Equals("--output", StringComparison.OrdinalIgnoreCase))
            {
                if (outputDirectory != null || i + 1 >= args.Length)
                {
                    return InvalidArguments();
                }
                outputDirectory = args[++i];
            }
            else if (arg.StartsWith("--output=", StringComparison.OrdinalIgnoreCase))
            {
                if (outputDirectory != null)
                {
                    return InvalidArguments();
                }
                outputDirectory = arg["--output=".Length..];
            }
            else if (arg.Equals("--dry-run", StringComparison.OrdinalIgnoreCase))
            {
                dryRun = true;
            }
            else if (arg.Equals("--overwrite", StringComparison.OrdinalIgnoreCase))
            {
                overwrite = true;
            }
            else if (arg.Equals("--latest-only", StringComparison.OrdinalIgnoreCase))
            {
                if (versionSelectionSpecified && allVersions)
                {
                    return InvalidArguments();
                }
                versionSelectionSpecified = true;
                allVersions = false;
                latestVersionOnly = true;
            }
            else if (arg.Equals("--all-versions", StringComparison.OrdinalIgnoreCase))
            {
                if (versionSelectionSpecified && !allVersions)
                {
                    return InvalidArguments();
                }
                versionSelectionSpecified = true;
                allVersions = true;
                latestVersionOnly = false;
            }
            else if (arg.Equals("--include-drafts", StringComparison.OrdinalIgnoreCase))
            {
                includeDrafts = true;
            }
            else if (arg.Equals("--include-unpublished", StringComparison.OrdinalIgnoreCase))
            {
                includeUnpublished = true;
            }
            else if (arg.Equals("--verify-etag", StringComparison.OrdinalIgnoreCase))
            {
                verifyEtag = true;
            }
            else if (arg.Equals("--start-id", StringComparison.OrdinalIgnoreCase))
            {
                if (startId.HasValue || i + 1 >= args.Length ||
                    !TryParsePositiveInt(args[++i], out int value))
                {
                    return InvalidArguments();
                }
                startId = value;
            }
            else if (arg.Equals("--end-id", StringComparison.OrdinalIgnoreCase))
            {
                if (endId.HasValue || i + 1 >= args.Length ||
                    !TryParsePositiveInt(args[++i], out int value))
                {
                    return InvalidArguments();
                }
                endId = value;
            }
            else if (arg.Equals("--max-concurrent", StringComparison.OrdinalIgnoreCase))
            {
                if (i + 1 >= args.Length ||
                    !TryParsePositiveInt(args[++i], out int value) ||
                    value > 16)
                {
                    return InvalidArguments();
                }
                maxConcurrentDownloads = value;
            }
            else if (arg.Equals("--timeout", StringComparison.OrdinalIgnoreCase))
            {
                if (i + 1 >= args.Length ||
                    !TryParsePositiveInt(args[++i], out int value) ||
                    value < 10 || value > 3600)
                {
                    return InvalidArguments();
                }
                timeoutSeconds = value;
            }
            else if (arg.Equals("--verbose", StringComparison.OrdinalIgnoreCase))
            {
                verbose = true;
            }
            else if (arg.StartsWith("-", StringComparison.Ordinal) || outputDirectory != null)
            {
                return InvalidArguments();
            }
            else
            {
                outputDirectory = arg;
            }
        }

        if (startId.HasValue && endId.HasValue && endId.Value < startId.Value)
        {
            return InvalidArguments();
        }

        if (install)
        {
            if (outputDirectory != null ||
                (libraryDirectory != null && !Directory.Exists(libraryDirectory)))
            {
                return InvalidArguments();
            }

            return await RunInstallAsync(
                libraryDirectory,
                dryRun,
                overwrite,
                latestVersionOnly,
                includeDrafts,
                includeUnpublished,
                verifyEtag,
                verbose,
                startId,
                endId,
                maxConcurrentDownloads,
                timeoutSeconds);
        }

        if (string.IsNullOrWhiteSpace(outputDirectory) || libraryDirectory != null)
        {
            return InvalidArguments();
        }

        string fullOutput;
        try
        {
            fullOutput = Path.GetFullPath(outputDirectory);
        }
        catch (Exception e)
        {
            Console.Error.WriteLine($"Invalid output path: {e.Message}");
            return 2;
        }

        if (File.Exists(fullOutput))
        {
            Console.Error.WriteLine($"Output path is a file: {fullOutput}");
            return 2;
        }

        var logger = new SRLogHandler { Verbose = verbose };
        using var cancellation = ConsoleCancellationScope.Create();
        var files = new CustomFileManager(logger) { DryRun = dryRun };
        var downloadManager = new DownloadManagerZ(logger, files);
        var catalog = new CdnCatalog();
        var downloader = new CdnBulkDownloader(
            catalog,
            logger,
            new CdnMapStatusProvider(downloadManager));
        try
        {
            ConsoleOutput.WriteLine("Listing CDN beatmap inventory...", ConsoleColor.Cyan);
            CdnDownloadResult result = await downloader.DownloadAsync(
                new CdnDownloadOptions(
                    fullOutput,
                    DryRun: dryRun,
                    Overwrite: overwrite,
                    LatestVersionOnly: latestVersionOnly,
                    IncludeDrafts: includeDrafts,
                    IncludeUnpublished: includeUnpublished,
                    StartId: startId,
                    EndId: endId,
                    MaxConcurrentDownloads: maxConcurrentDownloads,
                    TimeoutSeconds: timeoutSeconds,
                    VerifyEtag: verifyEtag),
                cancellation.Token);
            if (dryRun)
            {
                ConsoleOutput.WriteLine(
                    $"Dry run: {result.MapsSelected:N0} map(s), {result.FilesSelected:N0} file(s), " +
                    $"{CdnBulkDownloader.FormatBytes(result.BytesPlanned)}; no files written.",
                    ConsoleColor.Yellow);
            }
            else if (result.Success)
            {
                ConsoleOutput.WriteLine(
                    $"CDN download complete: {result.Downloaded:N0} file(s) downloaded, " +
                    $"{result.Skipped:N0} skipped, {CdnBulkDownloader.FormatBytes(result.BytesDownloaded)}.",
                    ConsoleColor.Green);
            }
            else
            {
                Console.Error.WriteLine(
                    $"CDN download incomplete: {result.Downloaded:N0} downloaded, " +
                    $"{result.Skipped:N0} skipped, {result.Failed:N0} failed. Review the errors above.");
            }

            return result.Success ? 0 : 1;
        }
        catch (OperationCanceledException)
        {
            Console.Error.WriteLine("CDN download cancelled.");
            return 1;
        }
        catch (Exception e)
        {
            Console.Error.WriteLine($"CDN download failed: {e.Message}");
            return 1;
        }
    }

    private static async Task<int> RunInstallAsync(
        string? libraryDirectory,
        bool dryRun,
        bool overwrite,
        bool latestVersionOnly,
        bool includeDrafts,
        bool includeUnpublished,
        bool verifyEtag,
        bool verbose,
        int? startId,
        int? endId,
        int maxConcurrentDownloads,
        int timeoutSeconds)
    {
        if (libraryDirectory != null)
        {
            FileUtils.OverrideSynthCustomContentDir =
                ContentRootResolver.Resolve(libraryDirectory);
        }

        string customSongsRoot = FileUtils.CustomSongsPath;
        if (File.Exists(customSongsRoot))
        {
            Console.Error.WriteLine($"CustomSongs path is a file: {customSongsRoot}");
            return 2;
        }

        var logger = new SRLogHandler { Verbose = verbose };
        using var cancellation = ConsoleCancellationScope.Create();
        var files = new CustomFileManager(logger) { DryRun = dryRun };
        var downloadManager = new DownloadManagerZ(logger, files);
        var statusProvider = new CdnMapStatusProvider(downloadManager);
        var installer = new CdnRepositoryInstaller(
            new CdnCatalog(),
            statusProvider,
            files,
            logger);
        try
        {
            ConsoleOutput.WriteLine(
                $"Installing CDN archives into {customSongsRoot}...",
                ConsoleColor.Cyan);
            CdnRepositoryResult result = await installer.InstallAsync(
                new CdnRepositoryOptions(
                    customSongsRoot,
                    DryRun: dryRun,
                    Overwrite: overwrite,
                    LatestVersionOnly: latestVersionOnly,
                    IncludeDrafts: includeDrafts,
                    IncludeUnpublished: includeUnpublished,
                    StartId: startId,
                    EndId: endId,
                    MaxConcurrentDownloads: maxConcurrentDownloads,
                    TimeoutSeconds: timeoutSeconds,
                    VerifyEtag: verifyEtag),
                cancellation.Token);
            string status =
                $"{result.MapsPublished:N0} published, {result.MapsDraft:N0} draft, " +
                $"{result.MapsUnpublished:N0} unpublished, {result.MapsRemoved:N0} removed";
            if (result.MapsUnknown > 0)
            {
                status += $", {result.MapsUnknown:N0} unknown";
            }

            if (dryRun)
            {
                ConsoleOutput.WriteLine(
                    $"Dry run: {result.MapsFound:N0} map(s) ({status}), " +
                    $"{result.FilesFound:N0} file(s), {result.FilesMissing:N0} missing " +
                    $"({CdnBulkDownloader.FormatBytes(result.BytesPlanned)}); no files written.",
                    ConsoleColor.Yellow);
            }
            else if (result.Success)
            {
                ConsoleOutput.WriteLine(
                    $"CDN install complete: {result.Downloaded:N0} downloaded, " +
                    $"{result.FilesReused:N0} reused, {result.FilesMoved:N0} moved, " +
                    $"{result.FilesCopied:N0} copied, " +
                    $"{CdnBulkDownloader.FormatBytes(result.BytesDownloaded)}.",
                    ConsoleColor.Green);
            }
            else
            {
                Console.Error.WriteLine(
                    $"CDN install incomplete: {result.Downloaded:N0} downloaded, " +
                    $"{result.FilesReused:N0} reused, {result.FilesMoved:N0} moved, " +
                    $"{result.FilesCopied:N0} copied, {result.Failed:N0} failed, " +
                    $"{result.MapsUnknown:N0} unresolved map(s). Review the errors above.");
            }

            return result.Success ? 0 : 1;
        }
        catch (OperationCanceledException)
        {
            Console.Error.WriteLine("CDN install cancelled.");
            return 1;
        }
        catch (Exception e)
        {
            Console.Error.WriteLine($"CDN install failed: {e.Message}");
            return 1;
        }
    }

    private static bool TryParsePositiveInt(string text, out int value) =>
        int.TryParse(text, out value) && value > 0;

    private static bool IsHelpOption(string arg) =>
        arg.Equals("--help", StringComparison.OrdinalIgnoreCase) ||
        arg.Equals("-h", StringComparison.OrdinalIgnoreCase) ||
        arg.Equals("/?", StringComparison.OrdinalIgnoreCase);

    private static int InvalidArguments()
    {
        Console.Error.WriteLine("Invalid arguments.");
        PrintHelp();
        return 2;
    }

    private static void PrintHelp()
    {
        ConsoleOutput.WriteLine(
            "srm cdn - mirror the Synthriderz CDN or install missing archives into a library.",
            ConsoleColor.Cyan);
        Console.WriteLine();
        ConsoleOutput.WriteLine("Usage", ConsoleColor.Yellow);
        Console.WriteLine("  srm cdn --install [options]");
        Console.WriteLine("  srm cdn --output <directory> [options]");
        Console.WriteLine("  srm cdn <directory> [options]");
        Console.WriteLine("  srm cdn --help | -h | /?");
        Console.WriteLine();
        Console.WriteLine("--install uses the live Synthriderz API to place files:");
        Console.WriteLine("  default:                  published maps, highest version only");
        Console.WriteLine("  --include-drafts:         drafts in CustomSongs, older drafts in OLD_DRAFTS");
        Console.WriteLine("  --include-unpublished:    unpublished in CustomSongs plus UNPUBLISHED copy");
        Console.WriteLine("  --all-versions:           older published versions in OLD_VERSIONS");
        Console.WriteLine("  removed maps:             REMOVED (or OLD_DRAFTS for known drafts)");
        Console.WriteLine("Existing files in any library folder are moved or copied, not downloaded.");
        Console.WriteLine();
        Console.WriteLine("--output mirrors the bucket layout instead: <directory>/beatmaps/<id>/<filename>.");
        Console.WriteLine("Both modes use the API to select published maps by default.");
        Console.WriteLine();
        ConsoleOutput.WriteLine("Options", ConsoleColor.Yellow);
        Console.WriteLine("  --install                  Install into the local CustomSongs library.");
        Console.WriteLine("  --library <directory>      Local SynthRidersUC root for --install.");
        Console.WriteLine("  --output <directory>       Mirror root. Required unless --install.");
        Console.WriteLine("  --dry-run                  Report the plan without writing files.");
        Console.WriteLine("  --all-versions             Keep every stored version for each map ID.");
        Console.WriteLine("  --latest-only              Keep only the highest version (default; compatibility alias).");
        Console.WriteLine("  --include-drafts           Include draft maps.");
        Console.WriteLine("  --include-unpublished      Include unpublished maps.");
        Console.WriteLine("  --start-id <id>            Include map IDs at or above this value.");
        Console.WriteLine("  --end-id <id>              Include map IDs at or below this value.");
        Console.WriteLine("  --overwrite                Download files even when a matching file exists.");
        Console.WriteLine("  --verify-etag              Verify single-part ETags (MD5) after download.");
        Console.WriteLine("  --max-concurrent <1-16>    Parallel downloads. Default: 4.");
        Console.WriteLine("  --timeout <seconds>        Per-request timeout. Default: 120.");
        Console.WriteLine("  --verbose                  Show listing pages and skipped files.");
        Console.WriteLine();
        Console.WriteLine("A leading directory also sets the local library root:");
        Console.WriteLine("  srm \"C:\\...\\SynthRidersUC\" cdn --install");
    }
}
