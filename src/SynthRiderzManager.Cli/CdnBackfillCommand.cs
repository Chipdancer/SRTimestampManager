using SynthRiderzManager.Content;
using SynthRiderzManager.Core;

namespace SynthRiderzManager.Cli;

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

        string library;
        try
        {
            library = Path.GetFullPath(ContentRootResolver.Normalize(options!.LibraryDirectory!));
        }
        catch (Exception e)
        {
            ConsoleOutput.WriteErrorLine($"Invalid library path: {e.Message}");
            return 2;
        }

        if (!Directory.Exists(library))
        {
            ConsoleOutput.WriteErrorLine($"Library directory does not exist: {library}");
            return 2;
        }

        string mirror;
        try
        {
            mirror = Path.GetFullPath(ContentRootResolver.Normalize(options.MirrorDirectory!));
        }
        catch (Exception e)
        {
            ConsoleOutput.WriteErrorLine($"Invalid mirror path: {e.Message}");
            return 2;
        }

        if (File.Exists(mirror))
        {
            ConsoleOutput.WriteErrorLine($"Mirror path is a file: {mirror}");
            return 2;
        }

        var logger = new ConsoleLogHandler { Verbose = options.Verbose };
        using var cancellation = ConsoleCancellationScope.Create();
        var backfiller = new CdnMirrorBackfiller(logger);
        try
        {
            ConsoleOutput.WriteInfo($"Scanning library {library}...");
            CdnBackfillResult result = await backfiller.BackfillAsync(
                new CdnBackfillOptions(
                    library,
                    mirror,
                    options.ContentType,
                    options.DryRun,
                    options.Overwrite),
                cancellation.Token);
            return PrintResult(result, library, mirror, options.DryRun, options.Verbose);
        }
        catch (OperationCanceledException)
        {
            ConsoleOutput.WriteErrorLine("CDN backfill cancelled.");
            return 1;
        }
        catch (Exception e)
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
        bool verbose)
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

        if (verbose)
        {
            foreach (CdnBackfillItem item in result.Missing)
            {
                ConsoleOutput.WriteBody(
                    $"  {item.ContentType.ToString().ToLowerInvariant()} {item.ContentId}: " +
                    $"{PathDisplay.Relative(item.SourcePath, library)} -> " +
                    $"{PathDisplay.Relative(item.TargetPath, mirror)}");
            }
        }

        return result.Success ? 0 : 1;
    }

    private static bool IsHelpOption(string arg) =>
        arg.Equals("--help", StringComparison.OrdinalIgnoreCase) ||
        arg.Equals("-h", StringComparison.OrdinalIgnoreCase);

    private static void PrintHelp()
    {
        ConsoleOutput.WriteHelpTitle(
            "srm cdn backfill - copy library assets missing from a CDN mirror.");
        Console.WriteLine();
        ConsoleOutput.WriteHelpSection("Usage");
        ConsoleOutput.WriteHelpLine("  srm cdn backfill <library> <mirror> [--type <type|all>] [options]");
        ConsoleOutput.WriteHelpLine("  srm cdn backfill --help | -h");
        Console.WriteLine();
        ConsoleOutput.WriteHelpSection("Arguments");
        ConsoleOutput.WriteHelpLine("  <library>   SynthRidersUC root, its parent, or CustomSongs.");
        ConsoleOutput.WriteHelpLine("  <mirror>    Destination root used by srm cdn mirror.");
        Console.WriteLine();
        ConsoleOutput.WriteHelpSection("Selection");
        ConsoleOutput.WriteHelpLine("  --type maps|stages|avatars|playlists|all   Default: all.");
        Console.WriteLine();
        ConsoleOutput.WriteHelpSection("Options");
        ConsoleOutput.WriteHelpLine("  --dry-run    Report missing assets without writing files.");
        ConsoleOutput.WriteHelpLine("  --overwrite  Replace a mirror file when the target already exists.");
        ConsoleOutput.WriteHelpLine("  --verbose    List every asset copied or planned.");
        Console.WriteLine();
        ConsoleOutput.WriteHelpSection("Examples");
        ConsoleOutput.WriteHelpLine("  srm cdn backfill \"C:\\...\\SynthRidersUC\" D:\\SynthRiderzCDN --dry-run");
        ConsoleOutput.WriteHelpLine("  srm cdn backfill \"C:\\...\\SynthRidersUC\" D:\\SynthRiderzCDN --type maps");
        ConsoleOutput.WriteHelpLine("  srm cdn backfill \"C:\\...\\SynthRidersUC\" D:\\SynthRiderzCDN --type stages");
    }
}
