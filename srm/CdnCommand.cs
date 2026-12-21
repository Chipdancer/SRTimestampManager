using SRCustomLib;
using SRTimestampLib;
using SRTimestampLib.Models;

namespace SynthRiderzManager;

internal static class CdnCommand
{
    internal static async Task<int> RunAsync(string[] args)
    {
        if (args.Length == 0 || args.Any(IsHelpOption))
        {
            PrintHelp();
            return 0;
        }

        string mode = args[0].ToLowerInvariant();
        if (mode != "install" && mode != "mirror")
        {
            return InvalidArguments();
        }

        bool install = mode == "install";
        ContentType contentType = ContentType.Map;
        string? directory = null;
        bool dryRun = false;
        bool overwrite = false;
        bool allVersions = false;
        bool includeDrafts = false;
        bool includeUnpublished = false;
        bool verifyEtag = false;
        bool verbose = false;
        int? startId = null;
        int? endId = null;
        int maxConcurrentDownloads = 4;
        int timeoutSeconds = 120;
        for (int i = 1; i < args.Length; i++)
        {
            string arg = args[i];
            if (arg.Equals("--type", StringComparison.OrdinalIgnoreCase))
            {
                if (i + 1 >= args.Length ||
                    !TryParseContentType(args[++i], out contentType))
                {
                    return InvalidArguments();
                }
            }
            else if (arg.StartsWith("--type=", StringComparison.OrdinalIgnoreCase))
            {
                if (!TryParseContentType(arg["--type=".Length..], out contentType))
                {
                    return InvalidArguments();
                }
            }
            else if (arg.Equals("--all-versions", StringComparison.OrdinalIgnoreCase))
            {
                allVersions = true;
            }
            else if (arg.Equals("--include-drafts", StringComparison.OrdinalIgnoreCase))
            {
                includeDrafts = true;
            }
            else if (arg.Equals("--include-unpublished", StringComparison.OrdinalIgnoreCase))
            {
                includeUnpublished = true;
            }
            else if (arg.Equals("--ids", StringComparison.OrdinalIgnoreCase))
            {
                if (startId.HasValue || i + 1 >= args.Length ||
                    !IdRange.TryParse(args[++i], out int start, out int? end))
                {
                    return InvalidArguments();
                }
                startId = start;
                endId = end;
            }
            else if (arg.Equals("--dry-run", StringComparison.OrdinalIgnoreCase))
            {
                dryRun = true;
            }
            else if (arg.Equals("--overwrite", StringComparison.OrdinalIgnoreCase))
            {
                overwrite = true;
            }
            else if (arg.Equals("--verify-etag", StringComparison.OrdinalIgnoreCase))
            {
                verifyEtag = true;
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
            else if (arg.StartsWith("-", StringComparison.Ordinal) || directory != null)
            {
                return InvalidArguments();
            }
            else
            {
                directory = arg;
            }
        }

        if (install)
        {
            if (directory != null && !Directory.Exists(directory))
            {
                return InvalidArguments();
            }

            if (contentType == ContentType.Map)
            {
                return await RunInstallAsync(
                    directory,
                    dryRun,
                    overwrite,
                    !allVersions,
                    includeDrafts,
                    includeUnpublished,
                    verifyEtag,
                    verbose,
                    startId,
                    endId,
                    maxConcurrentDownloads,
                    timeoutSeconds);
            }

            if (contentType == ContentType.Stage)
            {
                return await RunStageInstallAsync(
                    directory,
                    dryRun,
                    overwrite,
                    !allVersions,
                    includeDrafts,
                    includeUnpublished,
                    verifyEtag,
                    verbose,
                    startId,
                    endId,
                    maxConcurrentDownloads,
                    timeoutSeconds);
            }

            return await RunApiContentInstallAsync(
                contentType,
                directory,
                dryRun,
                includeDrafts,
                includeUnpublished,
                verbose,
                startId,
                endId,
                timeoutSeconds);
        }

        if (string.IsNullOrWhiteSpace(directory))
        {
            return InvalidArguments();
        }

        string fullOutput;
        try
        {
            fullOutput = Path.GetFullPath(directory);
        }
        catch (Exception e)
        {
            ConsoleOutput.WriteErrorLine($"Invalid output path: {e.Message}");
            return 2;
        }

        if (File.Exists(fullOutput))
        {
            ConsoleOutput.WriteErrorLine($"Output path is a file: {fullOutput}");
            return 2;
        }

        var logger = new SRLogHandler { Verbose = verbose };
        using var cancellation = ConsoleCancellationScope.Create();
        CdnDownloadResult result;
        if (contentType is ContentType.Avatar or ContentType.Playlist)
        {
            var archiver = new ApiContentArchiver(new ContentApiSource(), logger);
            try
            {
                ConsoleOutput.WriteLine(
                    $"Listing {contentType.ToString().ToLowerInvariant()} content from the Synthriderz API...",
                    ConsoleColor.Cyan);
                result = await archiver.ArchiveAsync(
                    contentType,
                    new CdnDownloadOptions(
                        fullOutput,
                        DryRun: dryRun,
                        Overwrite: overwrite,
                        LatestVersionOnly: true,
                        IncludeDrafts: includeDrafts,
                        IncludeUnpublished: includeUnpublished,
                        StartId: startId,
                        EndId: endId,
                        MaxConcurrentDownloads: maxConcurrentDownloads,
                        TimeoutSeconds: timeoutSeconds,
                        VerifyEtag: false,
                        ContentType: contentType),
                    cancellation.Token);
            }
            catch (OperationCanceledException)
            {
                ConsoleOutput.WriteErrorLine("CDN mirror cancelled.");
                return 1;
            }
            catch (Exception e)
            {
                ConsoleOutput.WriteErrorLine($"CDN mirror failed: {e.Message}");
                return 1;
            }

            return PrintMirrorResult(contentType, dryRun, result);
        }

        var files = new CustomFileManager(logger) { DryRun = dryRun };
        var downloadManager = new DownloadManagerZ(logger, files);
        var catalog = new CdnCatalog();
        var downloader = new CdnBulkDownloader(
            catalog,
            logger,
            new CdnStatusProvider(downloadManager, logger: logger));
        try
        {
            ConsoleOutput.WriteLine(
                $"Listing CDN {contentType.ToString().ToLowerInvariant()} inventory...",
                ConsoleColor.Cyan);
            result = await downloader.DownloadAsync(
                new CdnDownloadOptions(
                    fullOutput,
                    DryRun: dryRun,
                    Overwrite: overwrite,
                    LatestVersionOnly: !allVersions,
                    IncludeDrafts: includeDrafts,
                    IncludeUnpublished: includeUnpublished,
                    StartId: startId,
                    EndId: endId,
                    MaxConcurrentDownloads: maxConcurrentDownloads,
                    TimeoutSeconds: timeoutSeconds,
                    VerifyEtag: verifyEtag,
                    ContentType: contentType),
                cancellation.Token);
            return PrintMirrorResult(contentType, dryRun, result);
        }
        catch (OperationCanceledException)
        {
            ConsoleOutput.WriteErrorLine("CDN mirror cancelled.");
            return 1;
        }
        catch (Exception e)
        {
            ConsoleOutput.WriteErrorLine($"CDN mirror failed: {e.Message}");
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
            ConsoleOutput.WriteErrorLine($"CustomSongs path is a file: {customSongsRoot}");
            return 2;
        }

        var logger = new SRLogHandler { Verbose = verbose };
        using var cancellation = ConsoleCancellationScope.Create();
        var files = new CustomFileManager(logger) { DryRun = dryRun };
        var downloadManager = new DownloadManagerZ(logger, files);
        var statusProvider = new CdnStatusProvider(downloadManager);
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
                    $"Dry run: {Pluralize.Count(result.ItemsFound, "map")} ({status}), " +
                    $"{Pluralize.Count(result.FilesFound, "file")}, {result.FilesMissing:N0} missing " +
                    $"({CdnBulkDownloader.FormatBytes(result.BytesPlanned)}); no files written.",
                    ConsoleColor.Yellow);
                if (result.FilesIgnored > 0)
                {
                    ConsoleOutput.WriteLogLine(
                        $"Ignored {Pluralize.Count(result.FilesIgnored, "existing file")} whose size or ETag " +
                        "does not match the CDN.");
                }

                if (verbose)
                {
                    if (result.RemovedMapIds is { Count: > 0 })
                    {
                        ConsoleOutput.WriteLogLine(
                            $"Confirmed missing map IDs ({result.RemovedMapIds.Count:N0}): " +
                            string.Join(", ", result.RemovedMapIds));
                    }

                    if (result.MissingFiles is { Count: > 0 })
                    {
                        ConsoleOutput.WriteLogLine($"Missing files ({result.MissingFiles.Count:N0}):");
                        foreach (string file in result.MissingFiles)
                        {
                            ConsoleOutput.WriteLogLine($"  {file}");
                        }
                    }
                }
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
                ConsoleOutput.WriteErrorLine(
                    $"CDN install incomplete: {result.Downloaded:N0} downloaded, " +
                    $"{result.FilesReused:N0} reused, {result.FilesMoved:N0} moved, " +
                    $"{result.FilesCopied:N0} copied, {result.Failed:N0} failed, " +
                    $"{Pluralize.Count(result.MapsUnknown, "unresolved map")}. Review the errors above.");
            }

            return result.Success ? 0 : 1;
        }
        catch (OperationCanceledException)
        {
            ConsoleOutput.WriteErrorLine("CDN install cancelled.");
            return 1;
        }
        catch (Exception e)
        {
            ConsoleOutput.WriteErrorLine($"CDN install failed: {e.Message}");
            return 1;
        }
    }


    private static async Task<int> RunStageInstallAsync(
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

        string targetDirectory = FileUtils.CustomStagesPath;
        if (File.Exists(targetDirectory))
        {
            ConsoleOutput.WriteErrorLine($"CustomStages path is a file: {targetDirectory}");
            return 2;
        }

        var logger = new SRLogHandler { Verbose = verbose };
        using var cancellation = ConsoleCancellationScope.Create();
        var files = new CustomFileManager(logger) { DryRun = dryRun };
        var downloadManager = new DownloadManagerZ(logger, files);
        var installer = new CdnContentInstaller(
            new CdnCatalog(),
            new CdnStatusProvider(downloadManager, logger: logger),
            files,
            logger);
        try
        {
            ConsoleOutput.WriteLine(
                $"Installing CDN stages into {targetDirectory}...",
                ConsoleColor.Cyan);
            CdnContentInstallResult result = await installer.InstallAsync(
                new CdnContentInstallOptions(
                    ContentType.Stage,
                    targetDirectory,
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
                    $"Dry run: {Pluralize.Count(result.ItemsSelected, "stage")}, {Pluralize.Count(result.FilesSelected, "file")}, " +
                    $"{CdnBulkDownloader.FormatBytes(result.BytesPlanned)}; no files written.",
                    ConsoleColor.Yellow);
            }
            else if (result.Success)
            {
                ConsoleOutput.WriteLine(
                    $"CDN stage install complete: {result.Downloaded:N0} downloaded, " +
                    $"{result.Skipped:N0} skipped, {CdnBulkDownloader.FormatBytes(result.BytesDownloaded)}.",
                    ConsoleColor.Green);
            }
            else
            {
                ConsoleOutput.WriteErrorLine(
                    $"CDN stage install incomplete: {result.Downloaded:N0} downloaded, " +
                    $"{result.Skipped:N0} skipped, {result.Failed:N0} failed, " +
                    $"{Pluralize.Count(result.Unknown, "unresolved stage")}. Review the errors above.");
            }

            return result.Success ? 0 : 1;
        }
        catch (OperationCanceledException)
        {
            ConsoleOutput.WriteErrorLine("CDN stage install cancelled.");
            return 1;
        }
        catch (Exception e)
        {
            ConsoleOutput.WriteErrorLine($"CDN stage install failed: {e.Message}");
            return 1;
        }
    }

    private static async Task<int> RunApiContentInstallAsync(
        ContentType contentType,
        string? libraryDirectory,
        bool dryRun,
        bool includeDrafts,
        bool includeUnpublished,
        bool verbose,
        int? startId,
        int? endId,
        int timeoutSeconds)
    {
        if (libraryDirectory != null)
        {
            FileUtils.OverrideSynthCustomContentDir =
                ContentRootResolver.Resolve(libraryDirectory);
        }

        string targetDirectory = contentType switch
        {
            ContentType.Avatar => FileUtils.CustomAvatarsPath,
            ContentType.Playlist => FileUtils.CustomPlaylistsPath,
            _ => throw new ArgumentOutOfRangeException(nameof(contentType)),
        };
        if (File.Exists(targetDirectory))
        {
            ConsoleOutput.WriteErrorLine($"Content path is a file: {targetDirectory}");
            return 2;
        }

        var logger = new SRLogHandler { Verbose = verbose };
        using var cancellation = ConsoleCancellationScope.Create();
        var files = new CustomFileManager(logger) { DryRun = dryRun };
        var manager = new ContentDownloadManager(
            logger,
            database: files.db,
            customFileManager: files);
        try
        {
            ConsoleOutput.WriteLine(
                $"Installing {contentType.ToString().ToLowerInvariant()} content into {targetDirectory}...",
                ConsoleColor.Cyan);
            ContentDownloadResult result = await manager.DownloadAsync(
                contentType,
                includeUnpublished: includeDrafts || includeUnpublished,
                dryRun: dryRun,
                cancellationToken: cancellation.Token,
                timeoutSec: timeoutSeconds,
                bypassPolicy: true,
                startId: startId,
                endId: endId);
            if (dryRun)
            {
                ConsoleOutput.WriteLine(
                    $"Dry run: {Pluralize.Count(result.Found, "item")}, {result.Planned:N0} would be downloaded; " +
                    "no files written.",
                    ConsoleColor.Yellow);
            }
            else if (result.Success)
            {
                ConsoleOutput.WriteLine(
                    $"CDN {contentType.ToString().ToLowerInvariant()} install complete: " +
                    $"{result.Downloaded:N0} downloaded, {result.Skipped:N0} skipped.",
                    ConsoleColor.Green);
            }
            else
            {
                ConsoleOutput.WriteErrorLine(
                    $"CDN {contentType.ToString().ToLowerInvariant()} install incomplete: " +
                    $"{result.Downloaded:N0} downloaded, {result.Skipped:N0} skipped, " +
                    $"{result.Failed:N0} failed. Review the errors above.");
            }

            return result.Success ? 0 : 1;
        }
        catch (OperationCanceledException)
        {
            ConsoleOutput.WriteErrorLine("CDN content install cancelled.");
            return 1;
        }
        catch (Exception e)
        {
            ConsoleOutput.WriteErrorLine($"CDN content install failed: {e.Message}");
            return 1;
        }
    }

    private static int PrintMirrorResult(
        ContentType contentType,
        bool dryRun,
        CdnDownloadResult result)
    {
        string label = contentType.ToString().ToLowerInvariant();
        if (dryRun)
        {
            string size = result.BytesPlanned > 0
                ? CdnBulkDownloader.FormatBytes(result.BytesPlanned)
                : "size not reported by the API";
            ConsoleOutput.WriteLine(
                $"Dry run: {Pluralize.Count(result.ItemsSelected, $"{label} item")}, " +
                $"{Pluralize.Count(result.FilesSelected, "file")}, {size}; no files written.",
                ConsoleColor.Yellow);
        }
        else if (result.Success)
        {
            ConsoleOutput.WriteLine(
                $"CDN {label} mirror complete: {Pluralize.Count(result.Downloaded, "file")} downloaded, " +
                $"{result.Skipped:N0} skipped, " +
                $"{CdnBulkDownloader.FormatBytes(result.BytesDownloaded)}.",
                ConsoleColor.Green);
        }
        else
        {
            ConsoleOutput.WriteErrorLine(
                $"CDN {label} mirror incomplete: {result.Downloaded:N0} downloaded, " +
                $"{result.Skipped:N0} skipped, {result.Failed:N0} failed. Review the errors above.");
        }

        return result.Success ? 0 : 1;
    }

    private static bool TryParseContentType(string value, out ContentType contentType)
    {
        switch (value.Trim().TrimEnd('s').ToLowerInvariant())
        {
            case "map":
            case "beatmap":
                contentType = ContentType.Map;
                return true;
            case "stage":
                contentType = ContentType.Stage;
                return true;
            case "avatar":
                contentType = ContentType.Avatar;
                return true;
            case "playlist":
                contentType = ContentType.Playlist;
                return true;
            default:
                contentType = default;
                return false;
        }
    }

    private static bool TryParsePositiveInt(string text, out int value) =>
        int.TryParse(text, out value) && value > 0;

    private static bool IsHelpOption(string arg) =>
        arg.Equals("--help", StringComparison.OrdinalIgnoreCase) ||
        arg.Equals("-h", StringComparison.OrdinalIgnoreCase);

    private static int InvalidArguments()
    {
        ConsoleOutput.WriteErrorLine("Invalid arguments.");
        PrintHelp();
        return 2;
    }

    private static void PrintHelp()
    {
        ConsoleOutput.WriteLine(
            "srm cdn - mirror the Synthriderz CDN or install archives into a library.",
            ConsoleColor.Cyan);
        Console.WriteLine();
        ConsoleOutput.WriteLine("Usage", ConsoleColor.Yellow);
        ConsoleOutput.WriteHelpLine("  srm cdn install [directory] [--type <type>] [options]");
        ConsoleOutput.WriteHelpLine("  srm cdn mirror <directory> [--type <type>] [options]");
        ConsoleOutput.WriteHelpLine("  srm cdn --help | -h");
        Console.WriteLine();
        ConsoleOutput.WriteHelpLine("Modes");
        ConsoleOutput.WriteHelpLine("  install   Place content in the live library and apply timestamps.");
        ConsoleOutput.WriteHelpLine("            [directory] is an optional SynthRidersUC root.");
        ConsoleOutput.WriteHelpLine("  mirror    Copy the bucket layout to <directory>/<prefix>/<id>/<filename>.");
        ConsoleOutput.WriteHelpLine("            The target directory is required.");
        Console.WriteLine();
        ConsoleOutput.WriteLine("Content types", ConsoleColor.Yellow);
        ConsoleOutput.WriteHelpLine("  --type maps|stages|avatars|playlists   Default: maps.");
        ConsoleOutput.WriteHelpLine("  Maps and stages are read from the CDN object listing.");
        ConsoleOutput.WriteHelpLine("  Avatars and playlists are not in the CDN; the API supplies their downloads.");
        Console.WriteLine();
        ConsoleOutput.WriteLine("Selection", ConsoleColor.Yellow);
        ConsoleOutput.WriteHelpLine("  --all-versions             Keep every stored version for each ID.");
        ConsoleOutput.WriteHelpLine("  --include-drafts           Include draft items.");
        ConsoleOutput.WriteHelpLine("  --include-unpublished      Include unpublished items.");
        ConsoleOutput.WriteHelpLine("  --ids <start>[-<end>]      Include content IDs in an explicit range.");
        ConsoleOutput.WriteHelpLine("  Default: highest version per ID; stages keep every platform variant.");
        Console.WriteLine();
        ConsoleOutput.WriteLine("Options", ConsoleColor.Yellow);
        ConsoleOutput.WriteHelpLine("  --dry-run                  Report the plan without writing files.");
        ConsoleOutput.WriteHelpLine("  --overwrite                Download files even when a matching file exists.");
        ConsoleOutput.WriteHelpLine("  --verify-etag              Verify single-part ETags (MD5) after download.");
        ConsoleOutput.WriteHelpLine("  --max-concurrent <1-16>    Parallel downloads. Default: 4.");
        ConsoleOutput.WriteHelpLine("  --timeout <10-3600>        Per-request timeout in seconds. Default: 120.");
        ConsoleOutput.WriteHelpLine("  --verbose                  Show listing pages and skipped files.");
        Console.WriteLine();
        ConsoleOutput.WriteHelpSection("Examples");
        ConsoleOutput.WriteHelpLine("  srm cdn install --dry-run");
        ConsoleOutput.WriteHelpLine("  srm cdn install --type stages --dry-run");
        ConsoleOutput.WriteHelpLine("  srm cdn install --type avatars");
        ConsoleOutput.WriteHelpLine("  srm cdn mirror D:\\SynthRiderzCDN --ids 6000-6500 --dry-run");
        ConsoleOutput.WriteHelpLine("  srm cdn mirror D:\\SynthRiderzCDN --type stages --all-versions");
        ConsoleOutput.WriteHelpLine("  srm cdn mirror D:\\SynthRiderzContent --type playlists");
    }
}
