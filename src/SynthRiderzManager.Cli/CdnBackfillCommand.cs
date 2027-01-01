using SynthRiderzManager.Content;
using SynthRiderzManager.Core;
using SynthRiderzManager.Core.Models;

namespace SynthRiderzManager.Cli;

internal sealed record CdnBackfillSectionDisplay(
    string Title,
    string SourceRoot,
    string DestinationRoot,
    IReadOnlyList<string> Rows);

internal static class CdnBackfillCommand
{
    internal static async Task<int> RunAsync(string[] args)
    {
        if (args.Length == 0)
        {
            PrintHelp();
            return 2;
        }

        if (args.Any(IsHelpOption))
        {
            PrintHelp();
            return 0;
        }

        var errors = new CliArgumentErrors();
        if (!CdnBackfillCommandOptions.TryParse(args, errors, out CdnBackfillCommandOptions? options))
        {
            ConsoleOutput.WriteErrorLine("Invalid arguments.");
            errors.WriteToStderr();
            PrintHelp();
            return 2;
        }

        string? libraryArgument = options!.LibraryDirectory;
        if (string.IsNullOrWhiteSpace(libraryArgument))
        {
            libraryArgument = Path.GetDirectoryName(FileUtils.CustomSongsPath);
        }
        if (string.IsNullOrWhiteSpace(libraryArgument))
        {
            ConsoleOutput.WriteErrorLine(
                "No library directory detected; pass [directory] or set SYNTHRIDERS_UC.");
            return 2;
        }

        string library;
        try
        {
            library = Path.GetFullPath(ContentRootResolver.Normalize(libraryArgument));
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            ConsoleOutput.WriteErrorLine($"Invalid library path: {e.Message}");
            return 2;
        }

        if (!Directory.Exists(library))
        {
            ConsoleOutput.WriteErrorLine($"Library directory does not exist: {library}");
            return 2;
        }

        string mirrorArgument = options.MirrorDirectory ?? options.SourceDirectory!;
        string mirror;
        try
        {
            mirror = Path.GetFullPath(ContentRootResolver.Normalize(mirrorArgument));
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            ConsoleOutput.WriteErrorLine($"Invalid mirror path: {e.Message}");
            return 2;
        }

        if (File.Exists(mirror))
        {
            ConsoleOutput.WriteErrorLine($"Mirror path is a file: {mirror}");
            return 2;
        }

        string contentTypes = options.ContentTypes.Count > 0
            ? string.Join(", ", options.ContentTypes.Select(DescribeContentType))
            : DescribeContentType(options.ContentType ?? ContentType.Map);
        CancellationContext.SetOperation($"CDN backfill ({contentTypes})");
        var logger = new ConsoleLogHandler { Verbose = options.Verbose };
        using var cancellation = ConsoleCancellationScope.Create();
        var backfiller = new CdnMirrorBackfiller(logger);
        try
        {
            CdnBackfillResult result = await backfiller.BackfillAsync(
                new CdnBackfillOptions(
                    library,
                    mirror,
                    options.ContentType,
                    options.DryRun,
                    options.Overwrite,
                    options.ContentTypes),
                cancellation.Token);
            return PrintResult(result, library, mirror, options.DryRun, logger);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            ConsoleOutput.WriteErrorLine($"CDN backfill failed: {e.Message}");
            return 1;
        }
    }

    private static int PrintResult(
        CdnBackfillResult result,
        string library,
        string mirror,
        bool dryRun,
        ILogHandler logger)
    {
        if (dryRun)
        {
            ConsoleOutput.WriteInfo(
                $"Dry run: {Pluralize.Count(result.Missing.Count, "asset")} missing from {mirror} " +
                $"({CdnBulkDownloader.FormatBytes(result.BytesCopied)}); no files written.");
        }
        else
        {
            ConsoleOutput.WriteInfo(
                $"Backfill complete: {Pluralize.Count(result.Copied, "asset")} copied, " +
                $"{NumberFormatter.FormatCount(result.AlreadyPresent)} already present, " +
                $"{NumberFormatter.FormatCount(result.Skipped.Count)} skipped, " +
                $"{NumberFormatter.FormatCount(result.Failed)} failed " +
                $"({CdnBulkDownloader.FormatBytes(result.BytesCopied)}).");
        }

        foreach (CdnBackfillSectionDisplay section in BuildSections(result, library, mirror))
        {
            PrintSection(section, logger);
        }

        CdnBackfillSectionDisplay? skippedSection = BuildSkippedSection(result, library);
        if (skippedSection != null)
        {
            PrintSection(skippedSection, logger);
        }

        return result.Success ? 0 : 1;
    }

    private static void PrintSection(CdnBackfillSectionDisplay section, ILogHandler logger)
    {
        ConsoleOutput.WriteSection(section.Title);
        ConsoleOutput.WriteKeyValue("  Source: ", section.SourceRoot);
        if (!string.IsNullOrWhiteSpace(section.DestinationRoot))
        {
            ConsoleOutput.WriteKeyValue("  Destination: ", section.DestinationRoot);
        }

        var rows = new ProgressReporter(logger);
        foreach (string row in section.Rows)
        {
            rows.Event($"  {row}", ConsoleOutput.BodyColor);
        }
    }

    internal static CdnBackfillSectionDisplay? BuildSkippedSection(
        CdnBackfillResult result,
        string library)
    {
        if (result.Skipped.Count == 0)
        {
            return null;
        }

        var rows = new List<string>();
        foreach (CdnBackfillSkip skip in result.Skipped
                     .OrderBy(skip => skip.SourcePath, StringComparer.OrdinalIgnoreCase))
        {
            rows.Add(
                $"{PathDisplay.Relative(skip.SourcePath, library)} ({skip.Reason})");
        }

        return new CdnBackfillSectionDisplay(
            "Skipped assets",
            library,
            string.Empty,
            rows);
    }

    internal static IReadOnlyList<CdnBackfillSectionDisplay> BuildSections(
        CdnBackfillResult result,
        string library,
        string mirror)
    {
        var sections = new List<CdnBackfillSectionDisplay>();
        foreach (var group in result.Missing
                     .GroupBy(item => (
                         item.ContentType,
                         SourceRoot: GetSourceRoot(library, item.SourcePath)))
                     .OrderBy(group => group.Key.ContentType)
                     .ThenBy(group => group.Key.SourceRoot, StringComparer.OrdinalIgnoreCase))
        {
            string destinationRoot = Path.Combine(
                mirror,
                CdnContentPaths.GetBucketPrefix(group.Key.ContentType)
                    .Replace('/', Path.DirectorySeparatorChar));
            var rows = new List<string>();
            foreach (CdnBackfillItem item in group
                         .OrderBy(item => item.SourcePath, StringComparer.OrdinalIgnoreCase))
            {
                string sourceName = Path.GetRelativePath(group.Key.SourceRoot, item.SourcePath);
                bool renamed = !string.Equals(
                    Path.GetFileName(item.SourcePath),
                    Path.GetFileName(item.TargetPath),
                    StringComparison.OrdinalIgnoreCase);
                if (renamed)
                {
                    string targetName = Path.GetRelativePath(destinationRoot, item.TargetPath);
                    rows.Add($"{sourceName} -> {targetName}");
                }
                else
                {
                    rows.Add(sourceName);
                }
            }

            sections.Add(new CdnBackfillSectionDisplay(
                GetSectionTitle(group.Key.ContentType),
                group.Key.SourceRoot,
                destinationRoot,
                rows));
        }

        return sections;
    }

    private static string GetSourceRoot(string library, string sourcePath)
    {
        string relative = PathDisplay.Relative(sourcePath, library);
        int separator = relative.IndexOfAny(new[]
        {
            Path.DirectorySeparatorChar,
            Path.AltDirectorySeparatorChar,
        });
        return separator <= 0
            ? Path.GetDirectoryName(sourcePath) ?? library
            : Path.Combine(library, relative[..separator]);
    }

    private static string GetSectionTitle(ContentType contentType) =>
        ContentTypeCatalog.Get(contentType).LibraryTitle;

    private static string DescribeContentType(ContentType contentType) =>
        contentType switch
        {
            ContentType.Map => "maps",
            ContentType.Stage => "stages",
            ContentType.Avatar => "avatars",
            ContentType.Playlist => "playlists",
            _ => contentType.ToString().ToLowerInvariant(),
        };

    private static bool IsHelpOption(string arg) =>
        arg.Equals("--help", StringComparison.OrdinalIgnoreCase) ||
        arg.Equals("-h", StringComparison.OrdinalIgnoreCase);

    private static void PrintHelp()
    {
        ConsoleOutput.WriteHelpTitle(
            "srm cdn backfill - copy library assets missing from a CDN mirror.");
        Console.WriteLine();
        ConsoleOutput.WriteHelpSection("Usage");
        ConsoleOutput.WriteHelpLine("  srm cdn backfill [library] --source <mirror> [--type <types>] [options]");
        ConsoleOutput.WriteHelpLine("  srm cdn backfill <library> <mirror> [--type <types>] [options]");
        ConsoleOutput.WriteHelpLine("  srm cdn backfill --help | -h");
        Console.WriteLine();
        ConsoleOutput.WriteHelpSection("Arguments");
        ConsoleOutput.WriteHelpLine("  [library]   SynthRidersUC root, its parent, or CustomSongs. Defaults to the detected root.");
        ConsoleOutput.WriteHelpLine("  --source <mirror>  Destination root used by srm cdn mirror.");
        ConsoleOutput.WriteHelpLine("  [mirror]    Accepted as the second positional argument for compatibility.");
        Console.WriteLine();
        ConsoleOutput.WriteHelpSection("Selection");
        ConsoleOutput.WriteHelpLine("  --type <maps|stages|avatars|playlists|all>   Default: all.");
        ConsoleOutput.WriteHelpLine("  Values may be comma-separated or repeated; singular names are accepted.");
        Console.WriteLine();
        ConsoleOutput.WriteHelpSection("Options");
        ConsoleOutput.WriteHelpLine("  --dry-run    Report missing assets without writing files.");
        ConsoleOutput.WriteHelpLine("  --overwrite  Replace a mirror file when the target already exists.");
        ConsoleOutput.WriteHelpLine("  --verbose    Show scan details and skipped files.");
        ConsoleOutput.WriteHelpLine("  --debug      Enable verbose logs and append every progress line.");
        Console.WriteLine();
        ConsoleOutput.WriteHelpSection("Examples");
        ConsoleOutput.WriteHelpLine("  srm cdn backfill \"C:\\...\\SynthRidersUC\" --source D:\\SynthRiderzCDN --dry-run");
        ConsoleOutput.WriteHelpLine("  srm cdn backfill \"C:\\...\\SynthRidersUC\" D:\\SynthRiderzCDN --dry-run");
        ConsoleOutput.WriteHelpLine("  srm cdn backfill \"C:\\...\\SynthRidersUC\" D:\\SynthRiderzCDN --type maps");
        ConsoleOutput.WriteHelpLine("  srm cdn backfill \"C:\\...\\SynthRidersUC\" D:\\SynthRiderzCDN --type stages");
    }
}
