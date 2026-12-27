using SynthRiderzManager.Content;
using SynthRiderzManager.Core;
using SynthRiderzManager.Core.Models;

namespace SynthRiderzManager.Cli;

internal static class CdnCommand
{
    internal static async Task<int> RunAsync(string[] args)
    {
        args = RepairWindowsQuotedArguments(args);
        if (args.Length > 0 &&
            args[0].Equals("backfill", StringComparison.OrdinalIgnoreCase))
        {
            return await CdnBackfillCommand.RunAsync(args[1..]);
        }

        if (args.Length == 0 || args.Any(IsHelpOption))
        {
            PrintHelp();
            return 0;
        }

        var argumentErrors = new CliArgumentErrors();
        if (!CdnCommandOptions.TryParse(args, argumentErrors, out CdnCommandOptions? options))
        {
            return InvalidArguments(argumentErrors);
        }

        if (options!.Install && options.Directory != null && !Directory.Exists(options.Directory))
        {
            argumentErrors.Add($"Install directory does not exist: '{options.Directory}'.");
            return InvalidArguments(argumentErrors);
        }

        string? sourceDirectory = null;
        if (!string.IsNullOrWhiteSpace(options.SourceDirectory))
        {
            try
            {
                sourceDirectory = Path.GetFullPath(options.SourceDirectory);
            }
            catch (Exception e)
            {
                argumentErrors.Add($"Invalid source directory: {e.Message}");
                return InvalidArguments(argumentErrors);
            }

            if (!Directory.Exists(sourceDirectory))
            {
                argumentErrors.Add($"Source mirror directory does not exist: '{sourceDirectory}'.");
                return InvalidArguments(argumentErrors);
            }
        }

        IReadOnlyList<ContentType> contentTypes = options.AllTypes
            ? CdnCommandOptions.AllContentTypes
            : options.ContentTypes.Count > 0
                ? options.ContentTypes
                : new[] { options.ContentType };
        int exitCode = 0;
        foreach (ContentType contentType in contentTypes)
        {
            exitCode = Math.Max(exitCode, await RunForTypeAsync(options, contentType, sourceDirectory));
        }

        return exitCode;
    }

    private static async Task<int> RunForTypeAsync(
        CdnCommandOptions options,
        ContentType contentType,
        string? sourceDirectory)
    {
        bool install = options.Install;
        string? directory = options.Directory;
        bool dryRun = options.DryRun;
        bool overwrite = options.Overwrite;
        bool allVersions = options.AllVersions;
        bool includeDrafts = options.IncludeDrafts;
        bool includeUnpublished = options.IncludeUnpublished;
        bool verifyEtag = options.VerifyEtag;
        bool raw = options.Raw;
        bool verbose = options.Verbose;
        int? startId = options.StartId;
        int? endId = options.EndId;
        int maxConcurrentDownloads = options.MaxConcurrentDownloads;
        int timeoutSeconds = options.TimeoutSeconds;

        if (install)
        {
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
                    timeoutSeconds,
                    sourceDirectory);
            }

            if (contentType == ContentType.Stage || sourceDirectory != null)
            {
                return await RunCdnContentInstallAsync(
                    contentType,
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
                    timeoutSeconds,
                    sourceDirectory);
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
            ConsoleOutput.WriteErrorLine("Missing required argument: <directory>.");
            return 2;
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

        var logger = new ConsoleLogHandler { Verbose = verbose };
        using var cancellation = ConsoleCancellationScope.Create();
        CdnDownloadResult result;
        if (contentType is ContentType.Avatar or ContentType.Playlist)
        {
            var apiCache = new LocalDatabase(logger);
            await apiCache.LoadApiCacheExisting(logMessages: false);
            var archiver = new ApiContentArchiver(
                new ContentApiSource(),
                logger,
                apiCache);
            try
            {
                ConsoleOutput.WriteInfo($"Listing {contentType.ToString().ToLowerInvariant()} content from the Synthriderz API...");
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
                await apiCache.SaveApiCache();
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
        var downloadManager = new SynthriderzDownloadManager(logger, files);
        var catalog = new CdnCatalog();
        ICdnStatusProvider? statusProvider = raw
            ? null
            : new CdnStatusProvider(downloadManager, logger: logger);
        var downloader = new CdnBulkDownloader(catalog, logger, statusProvider);
        try
        {
            ConsoleOutput.WriteInfo($"Listing CDN {contentType.ToString().ToLowerInvariant()} inventory...");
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

    internal static string[] RepairWindowsQuotedArguments(string[] args)
    {
        if (!OperatingSystem.IsWindows())
        {
            return args;
        }

        var repaired = new List<string>(args.Length);
        bool changed = false;
        foreach (string arg in args)
        {
            if (TryRepairWindowsQuotedArgument(arg, out string[] parts))
            {
                repaired.AddRange(parts);
                changed = true;
            }
            else
            {
                repaired.Add(arg);
            }
        }

        return changed ? repaired.ToArray() : args;
    }

    internal static bool TryRepairWindowsQuotedArgument(string arg, out string[] parts)
    {
        parts = Array.Empty<string>();
        if (string.IsNullOrEmpty(arg))
        {
            return false;
        }

        int quote = arg.IndexOf('"');
        if (quote < 0)
        {
            return false;
        }

        string path;
        string tail;
        if (quote == 0)
        {
            int closing = arg.IndexOf('"', 1);
            if (closing <= 1)
            {
                return false;
            }

            path = arg[1..closing];
            tail = arg[(closing + 1)..].Trim();
        }
        else
        {
            path = arg[..quote];
            tail = arg[(quote + 1)..].Trim();
        }

        if (path.Length == 0 || (tail.Length > 0 && !tail.StartsWith('-')))
        {
            return false;
        }

        if (tail.Length == 0)
        {
            parts = new[] { path };
            return true;
        }

        var tailParts = new List<string>();
        var current = new System.Text.StringBuilder();
        bool quoted = false;
        foreach (char c in tail)
        {
            if (c == '"')
            {
                quoted = !quoted;
            }
            else if (char.IsWhiteSpace(c) && !quoted)
            {
                if (current.Length > 0)
                {
                    tailParts.Add(current.ToString());
                    current.Clear();
                }
            }
            else
            {
                current.Append(c);
            }
        }

        if (current.Length > 0)
        {
            tailParts.Add(current.ToString());
        }

        if (tailParts.Count == 0)
        {
            return false;
        }

        parts = new[] { path }.Concat(tailParts).ToArray();
        return true;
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
        int timeoutSeconds,
        string? sourceDirectory)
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

        var logger = new ConsoleLogHandler { Verbose = verbose };
        using var cancellation = ConsoleCancellationScope.Create();
        var files = new CustomFileManager(logger) { DryRun = dryRun };
        var downloadManager = new SynthriderzDownloadManager(logger, files);
        CdnCatalog catalog = sourceDirectory == null
            ? new CdnCatalog()
            : CdnCatalog.ForLocalMirror(sourceDirectory);
        ICdnStatusProvider statusProvider = sourceDirectory == null
            ? new CdnStatusProvider(downloadManager)
            : new LocalCdnStatusProvider();
        var installer = new CdnRepositoryInstaller(
            catalog,
            statusProvider,
            files,
            logger);
        try
        {
            ConsoleOutput.WriteInfo(sourceDirectory == null
                ? $"Installing CDN archives into {customSongsRoot}..."
                : $"Installing CDN archives from {sourceDirectory} into {customSongsRoot}...");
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
                $"{NumberFormatter.FormatCount(result.MapsPublished)} published, {NumberFormatter.FormatCount(result.MapsDraft)} draft, " +
                $"{NumberFormatter.FormatCount(result.MapsUnpublished)} unpublished, {NumberFormatter.FormatCount(result.MapsRemoved)} removed";
            if (result.MapsUnknown > 0)
            {
                status += $", {NumberFormatter.FormatCount(result.MapsUnknown)} unknown";
            }

            if (dryRun)
            {
                ConsoleOutput.WriteWarning($"Dry run: {Pluralize.Count(result.ItemsFound, "map")} ({status}), " +
                    $"{Pluralize.Count(result.FilesFound, "file")}, {NumberFormatter.FormatCount(result.FilesMissing)} missing " +
                    $"({CdnBulkDownloader.FormatBytes(result.BytesPlanned)}); no files written.");
                if (result.FilesIgnored > 0)
                {
                    ConsoleOutput.WriteLogLine(
                        $"Kept {Pluralize.Count(result.FilesIgnored, "existing file")} whose " +
                        "content differs from the CDN; use --overwrite to replace them.");
                }

                PrintInstallPlan(
                    "Planned map changes",
                    result.Changes,
                    result.Ignored,
                    customSongsRoot,
                    verbose);

                if (verbose && result.RemovedMapIds is { Count: > 0 })
                {
                    ConsoleOutput.WriteLogLine(
                        $"Confirmed missing map IDs ({NumberFormatter.FormatCount(result.RemovedMapIds.Count)}): " +
                        string.Join(", ", result.RemovedMapIds));
                }
            }
            else if (result.Success)
            {
                ConsoleOutput.WriteSuccess($"CDN install complete: {NumberFormatter.FormatCount(result.Downloaded)} downloaded, " +
                    $"{NumberFormatter.FormatCount(result.FilesReused)} reused, {NumberFormatter.FormatCount(result.FilesMoved)} moved, " +
                    $"{NumberFormatter.FormatCount(result.FilesCopied)} copied, " +
                    $"{CdnBulkDownloader.FormatBytes(result.BytesDownloaded)}.");
            }
            else
            {
                ConsoleOutput.WriteErrorLine(
                    $"CDN install incomplete: {NumberFormatter.FormatCount(result.Downloaded)} downloaded, " +
                    $"{NumberFormatter.FormatCount(result.FilesReused)} reused, {NumberFormatter.FormatCount(result.FilesMoved)} moved, " +
                    $"{NumberFormatter.FormatCount(result.FilesCopied)} copied, {NumberFormatter.FormatCount(result.Failed)} failed, " +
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


    private static async Task<int> RunCdnContentInstallAsync(
        ContentType contentType,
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
        int timeoutSeconds,
        string? sourceDirectory)
    {
        if (libraryDirectory != null)
        {
            FileUtils.OverrideSynthCustomContentDir =
                ContentRootResolver.Resolve(libraryDirectory);
        }

        string targetDirectory = contentType switch
        {
            ContentType.Stage => FileUtils.CustomStagesPath,
            ContentType.Avatar => FileUtils.CustomAvatarsPath,
            ContentType.Playlist => FileUtils.CustomPlaylistsPath,
            _ => throw new ArgumentOutOfRangeException(nameof(contentType)),
        };
        if (File.Exists(targetDirectory))
        {
            ConsoleOutput.WriteErrorLine($"Content path is a file: {targetDirectory}");
            return 2;
        }

        var logger = new ConsoleLogHandler { Verbose = verbose };
        using var cancellation = ConsoleCancellationScope.Create();
        var files = new CustomFileManager(logger) { DryRun = dryRun };
        var downloadManager = new SynthriderzDownloadManager(logger, files);
        CdnCatalog catalog = sourceDirectory == null
            ? new CdnCatalog()
            : CdnCatalog.ForLocalMirror(sourceDirectory);
        ICdnStatusProvider statusProvider = sourceDirectory == null
            ? new CdnStatusProvider(downloadManager, logger: logger)
            : new LocalCdnStatusProvider();
        var installer = new CdnContentInstaller(
            catalog,
            statusProvider,
            files,
            logger);
        try
        {
            ConsoleOutput.WriteInfo(sourceDirectory == null
                ? $"Installing CDN {contentType.ToString().ToLowerInvariant()} into {targetDirectory}..."
                : $"Installing CDN {contentType.ToString().ToLowerInvariant()} from {sourceDirectory} into {targetDirectory}...");
            CdnContentInstallResult result = await installer.InstallAsync(
                new CdnContentInstallOptions(
                    contentType,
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
            string typeLabel = contentType.ToString().ToLowerInvariant();
            if (dryRun)
            {
                ConsoleOutput.WriteWarning(
                    $"Dry run: {Pluralize.Count(result.ItemsSelected, typeLabel)}, " +
                    $"{Pluralize.Count(result.FilesSelected, "file")}, " +
                    $"{CdnBulkDownloader.FormatBytes(result.BytesPlanned)}; no files written." +
                    (result.StageLayoutSkipped > 0
                        ? $" {NumberFormatter.FormatCount(result.StageLayoutSkipped)} legacy stage skipped."
                        : ""));
                PrintInstallPlan(
                    $"Planned {typeLabel} changes",
                    result.Changes,
                    result.Ignored,
                    targetDirectory,
                    verbose);
            }
            else if (result.Success)
            {
                ConsoleOutput.WriteSuccess($"CDN {typeLabel} install complete: {NumberFormatter.FormatCount(result.Downloaded)} downloaded, " +
                    $"{NumberFormatter.FormatCount(result.Skipped)} skipped, {CdnBulkDownloader.FormatBytes(result.BytesDownloaded)}.");
            }
            else
            {
                ConsoleOutput.WriteErrorLine(
                    $"CDN {typeLabel} install incomplete: {NumberFormatter.FormatCount(result.Downloaded)} downloaded, " +
                    $"{NumberFormatter.FormatCount(result.Skipped)} skipped, {NumberFormatter.FormatCount(result.Failed)} failed, " +
                    $"{Pluralize.Count(result.Unknown, $"unresolved {typeLabel}")}. Review the errors above.");
            }

            return result.Success ? 0 : 1;
        }
        catch (OperationCanceledException)
        {
            ConsoleOutput.WriteErrorLine(
                $"CDN {contentType.ToString().ToLowerInvariant()} install cancelled.");
            return 1;
        }
        catch (Exception e)
        {
            ConsoleOutput.WriteErrorLine(
                $"CDN {contentType.ToString().ToLowerInvariant()} install failed: {e.Message}");
            return 1;
        }
    }

    private static void PrintInstallPlan(
        string title,
        IReadOnlyList<CdnInstallPlanItem>? changes,
        IReadOnlyList<CdnInstallSkip>? ignored,
        string root,
        bool verbose)
    {
        if (changes is { Count: > 0 })
        {
            ConsoleOutput.WriteSection(title);
            var rowColors = new RowColorAlternator();
            foreach (CdnInstallPlanItem change in changes
                         .GroupBy(change => (change.Action, change.Path, change.SourcePath))
                         .Select(group => group.First())
                         .OrderBy(change => change.Path, StringComparer.OrdinalIgnoreCase))
            {
                string row = change.Action switch
                {
                    "move" or "copy" when change.SourcePath != null =>
                        $"{change.Action} | {PathDisplay.Relative(change.SourcePath, root)} -> " +
                        PathDisplay.Relative(change.Path, root),
                    _ => $"{change.Action} | {PathDisplay.Relative(change.Path, root)}" +
                        (string.IsNullOrWhiteSpace(change.Detail) ? "" : $" ({change.Detail})"),
                };
                ConsoleOutput.WriteRowLine($"  {row}", rowColors);
            }
        }
        else
        {
            ConsoleOutput.WriteLogLine("No file changes planned.");
        }

        if (verbose && ignored is { Count: > 0 })
        {
            ConsoleOutput.WriteSection("Kept existing files");
            var rowColors = new RowColorAlternator();
            foreach (CdnInstallSkip skip in ignored
                         .GroupBy(skip => skip.Path, StringComparer.OrdinalIgnoreCase)
                         .Select(group => group.First())
                         .OrderBy(skip => skip.Path, StringComparer.OrdinalIgnoreCase))
            {
                ConsoleOutput.WriteRowLine(
                    $"  {PathDisplay.Relative(skip.Path, root)} ({skip.Reason})",
                    rowColors);
            }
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

        var logger = new ConsoleLogHandler { Verbose = verbose };
        using var cancellation = ConsoleCancellationScope.Create();
        var files = new CustomFileManager(logger) { DryRun = dryRun };
        var manager = new ContentDownloadManager(
            logger,
            database: files.db,
            customFileManager: files);
        try
        {
            ConsoleOutput.WriteInfo($"Installing {contentType.ToString().ToLowerInvariant()} content into {targetDirectory}...");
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
                ConsoleOutput.WriteWarning($"Dry run: {Pluralize.Count(result.Found, "item")}, {NumberFormatter.FormatCount(result.Planned)} would be downloaded; " +
                    "no files written." +
                    (result.LegacySkipped > 0
                        ? $" {NumberFormatter.FormatCount(result.LegacySkipped)} legacy stage skipped."
                        : ""));
            }
            else if (result.Success)
            {
                ConsoleOutput.WriteSuccess($"CDN {contentType.ToString().ToLowerInvariant()} install complete: " +
                    $"{NumberFormatter.FormatCount(result.Downloaded)} downloaded, " +
                    $"{NumberFormatter.FormatCount(result.Reused)} reused, " +
                    $"{NumberFormatter.FormatCount(result.Skipped)} skipped" +
                    (result.LegacySkipped > 0
                        ? $", {NumberFormatter.FormatCount(result.LegacySkipped)} legacy stage skipped"
                        : "") + ".");
            }
            else
            {
                ConsoleOutput.WriteErrorLine(
                    $"CDN {contentType.ToString().ToLowerInvariant()} install incomplete: " +
                    $"{NumberFormatter.FormatCount(result.Downloaded)} downloaded, " +
                    $"{NumberFormatter.FormatCount(result.Reused)} reused, " +
                    $"{NumberFormatter.FormatCount(result.Skipped)} skipped, " +
                    $"{NumberFormatter.FormatCount(result.Failed)} failed" +
                    (result.LegacySkipped > 0
                        ? $", {NumberFormatter.FormatCount(result.LegacySkipped)} legacy stage skipped"
                        : "") + ". Review the errors above.");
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
            ConsoleOutput.WriteWarning($"Dry run: {Pluralize.Count(result.ItemsSelected, $"{label} item")}, " +
                $"{Pluralize.Count(result.FilesSelected, "file")}, {size}; no files written.");
        }
        else if (result.Success)
        {
            ConsoleOutput.WriteSuccess($"CDN {label} mirror complete: {Pluralize.Count(result.Downloaded, "file")} downloaded, " +
                $"{NumberFormatter.FormatCount(result.Skipped)} skipped, " +
                $"{CdnBulkDownloader.FormatBytes(result.BytesDownloaded)}.");
        }
        else
        {
            ConsoleOutput.WriteErrorLine(
                $"CDN {label} mirror incomplete: {NumberFormatter.FormatCount(result.Downloaded)} downloaded, " +
                $"{NumberFormatter.FormatCount(result.Skipped)} skipped, {NumberFormatter.FormatCount(result.Failed)} failed. Review the errors above.");
        }

        return result.Success ? 0 : 1;
    }

    private static bool IsHelpOption(string arg) =>
        arg.Equals("--help", StringComparison.OrdinalIgnoreCase) ||
        arg.Equals("-h", StringComparison.OrdinalIgnoreCase);

    private static int InvalidArguments(CliArgumentErrors? errors = null)
    {
        ConsoleOutput.WriteErrorLine("Invalid arguments.");
        errors?.WriteToStderr();
        PrintHelp();
        return 2;
    }

    private static void PrintHelp()
    {
        ConsoleOutput.WriteHelpTitle(
            "srm cdn - mirror the Synthriderz CDN or install archives into a library.");
        Console.WriteLine();
        ConsoleOutput.WriteHelpSection("Usage");
        ConsoleOutput.WriteHelpLine("  srm cdn install [directory] [--type <types>] [--source <mirror>] [options]");
        ConsoleOutput.WriteHelpLine("  srm cdn mirror <directory> [--type <types>] [--raw] [options]");
        ConsoleOutput.WriteHelpLine("  srm cdn backfill [library] --source <mirror> [--type <types>] [options]");
        ConsoleOutput.WriteHelpLine("  srm cdn --help | -h");
        Console.WriteLine();
        ConsoleOutput.WriteHelpSection("Modes");
        ConsoleOutput.WriteHelpLine("  install   Place content in the live library and apply timestamps.");
        ConsoleOutput.WriteHelpLine("            [directory] is an optional SynthRidersUC root.");
        ConsoleOutput.WriteHelpLine("  mirror    Copy the bucket layout to <directory>/<prefix>/<id>/<filename>.");
        ConsoleOutput.WriteHelpLine("            The target directory is required.");
        ConsoleOutput.WriteHelpLine("  backfill  Copy library assets missing from <mirror> into the bucket layout.");
        ConsoleOutput.WriteHelpLine("            [library] defaults to the detected SynthRidersUC root.");
        Console.WriteLine();
        ConsoleOutput.WriteHelpSection("Content types");
        ConsoleOutput.WriteHelpLine("  --type <maps|stages|avatars|playlists|all>   Default: maps; all for backfill.");
        ConsoleOutput.WriteHelpLine("  Values may be comma-separated or repeated; singular names are accepted.");
        ConsoleOutput.WriteHelpLine("  Maps and stages are read from the CDN object listing.");
        ConsoleOutput.WriteHelpLine("  Avatars and playlists are not in the CDN; the API supplies their downloads.");
        ConsoleOutput.WriteHelpLine("  --source names a local srm cdn mirror; install reads from it and backfill writes to it.");
        Console.WriteLine();
        ConsoleOutput.WriteHelpSection("Selection");
        ConsoleOutput.WriteHelpLine("  --all                      Shorthand for --all-versions --include-drafts --include-unpublished.");
        ConsoleOutput.WriteHelpLine("  --all-versions             Keep every stored version for each ID.");
        ConsoleOutput.WriteHelpLine("  --include-drafts           Include draft items.");
        ConsoleOutput.WriteHelpLine("  --include-unpublished      Include unpublished items.");
        ConsoleOutput.WriteHelpLine("  --ids <start>[-<end>]      Include content IDs in an explicit range.");
        ConsoleOutput.WriteHelpLine("  Default: highest version per ID; stages keep every platform variant.");
        Console.WriteLine();
        ConsoleOutput.WriteHelpSection("Options");
        ConsoleOutput.WriteHelpLine("  --raw                      Mirror every listed map or stage file without the SynthRiderz API.");
        ConsoleOutput.WriteHelpLine("                             Use with --all for every stored version. API types still use the API.");
        ConsoleOutput.WriteHelpLine("  --source <mirror>          Local srm cdn mirror. Install reads from it; backfill writes to it.");
        ConsoleOutput.WriteHelpLine("  --dry-run                  Report the plan without writing files or the database.");
        ConsoleOutput.WriteHelpLine("  --overwrite                Replace a target only when its content differs.");
        ConsoleOutput.WriteHelpLine("  --verify-etag              Verify single-part ETags (MD5) after download.");
        ConsoleOutput.WriteHelpLine("  --max-concurrent <1-16>    Parallel downloads. Default: 4.");
        ConsoleOutput.WriteHelpLine("  --timeout <10-3600>        Per-request timeout in seconds. Default: 120.");
        ConsoleOutput.WriteHelpLine("  --verbose                  Show listing pages and skipped files.");
        Console.WriteLine();
        ConsoleOutput.WriteHelpSection("Examples");
        ConsoleOutput.WriteHelpLine("  srm cdn install --dry-run");
        ConsoleOutput.WriteHelpLine("  srm cdn install --type stages --dry-run");
        ConsoleOutput.WriteHelpLine("  srm cdn install --type avatars");
        ConsoleOutput.WriteHelpLine("  srm cdn install --type all --source D:\\SynthRiderzCDN --dry-run");
        ConsoleOutput.WriteHelpLine("  srm cdn mirror D:\\SynthRiderzCDN --ids 6000-6500 --dry-run");
        ConsoleOutput.WriteHelpLine("  srm cdn mirror D:\\SynthRiderzCDN --all --dry-run");
        ConsoleOutput.WriteHelpLine("  srm cdn mirror D:\\SynthRiderzCDN --type all --all --dry-run");
        ConsoleOutput.WriteHelpLine("  srm cdn mirror D:\\SynthRiderzCDN --type maps --raw --all");
        ConsoleOutput.WriteHelpLine("  srm cdn mirror D:\\SynthRiderzCDN --type stages --all-versions");
        ConsoleOutput.WriteHelpLine("  srm cdn mirror D:\\SynthRiderzContent --type playlists");
        ConsoleOutput.WriteHelpLine("  srm cdn backfill \"C:\\...\\SynthRidersUC\" --source D:\\SynthRiderzCDN --dry-run");
    }
}
