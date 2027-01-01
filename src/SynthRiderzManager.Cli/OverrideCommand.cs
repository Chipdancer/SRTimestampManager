using System.IO;
using SynthRiderzManager.Core;
using SynthRiderzManager.Core.Models;

namespace SynthRiderzManager.Cli;

internal static class OverrideCommand
{
    internal static async Task<int> RunAsync(string[] args)
    {
        if (args.Length == 0 || args.Any(IsHelpOption))
        {
            PrintHelp();
            return args.Length == 0 ? 2 : 0;
        }

        string? contentKey = null;
        string? title = null;
        string? artist = null;
        string? mapper = null;
        string? name = null;
        string? author = null;
        string? detectDirectory = null;
        bool clear = false;
        bool dryRun = false;
        bool detect = args.Any(arg => arg.Equals("--detect", StringComparison.OrdinalIgnoreCase));
        bool acceptAll = false;
        var errors = new CliArgumentErrors();
        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            switch (arg)
            {
                case "--title":
                case "--artist":
                case "--mapper":
                case "--name":
                case "--author":
                    if (i + 1 >= args.Length || args[i + 1].StartsWith("-", StringComparison.Ordinal))
                    {
                        errors.MissingValue(arg, "a text value");
                        continue;
                    }
                    string value = args[++i];
                    switch (arg)
                    {
                        case "--title":
                            title = value;
                            break;
                        case "--artist":
                            artist = value;
                            break;
                        case "--mapper":
                            mapper = value;
                            break;
                        case "--name":
                            name = value;
                            break;
                        case "--author":
                            author = value;
                            break;
                    }
                    break;
                case "--clear":
                    clear = true;
                    break;
                case "--detect":
                    break;
                case "--dry-run":
                    dryRun = true;
                    break;
                case "--yes":
                    acceptAll = true;
                    break;
                default:
                    if (arg.StartsWith("-", StringComparison.Ordinal))
                    {
                        errors.UnknownOption(arg);
                        break;
                    }
                    if (detect)
                    {
                        if (detectDirectory != null)
                        {
                            errors.Unexpected(arg);
                            break;
                        }
                        detectDirectory = arg;
                    }
                    else if (contentKey != null)
                    {
                        errors.Unexpected(arg);
                    }
                    else
                    {
                        contentKey = arg;
                    }
                    break;
            }
        }

        if (detect)
        {
            if (contentKey != null)
            {
                errors.Incompatible("--detect", "content key");
            }
            if (title != null)
            {
                errors.Incompatible("--detect", "--title");
            }
            if (artist != null)
            {
                errors.Incompatible("--detect", "--artist");
            }
            if (mapper != null)
            {
                errors.Incompatible("--detect", "--mapper");
            }
            if (name != null)
            {
                errors.Incompatible("--detect", "--name");
            }
            if (author != null)
            {
                errors.Incompatible("--detect", "--author");
            }
            if (clear)
            {
                errors.Incompatible("--detect", "--clear");
            }
        }
        else if (acceptAll)
        {
            errors.Requires("--yes", "--detect");
        }

        ContentType type = default;
        int id = 0;
        if (!detect)
        {
            if (contentKey == null)
            {
                errors.MissingRequiredArgument("<type>:<id>");
            }
            else if (!DownloadPolicy.TryParseContentKey(contentKey, out type, out id))
            {
                errors.InvalidValue(contentKey, "content key", "<type>:<id>");
            }
            if (!clear &&
                string.IsNullOrWhiteSpace(title) &&
                string.IsNullOrWhiteSpace(artist) &&
                string.IsNullOrWhiteSpace(mapper) &&
                string.IsNullOrWhiteSpace(name) &&
                string.IsNullOrWhiteSpace(author))
            {
                errors.MissingRequired("--title/--artist/--mapper/--name/--author or --clear");
            }
        }

        if (errors.HasErrors)
        {
            ConsoleOutput.WriteErrorLine("Invalid arguments.");
            errors.WriteToStderr();
            PrintHelp();
            return 2;
        }

        if (detect)
        {
            return await RunDetectAsync(detectDirectory, acceptAll, dryRun);
        }

        var logger = new ConsoleLogHandler();
        var database = new LocalDatabase(logger);
        await database.LoadExisting();

        if (clear)
        {
            bool exists = database.GetContentOverride(type, id) != null;
            if (dryRun)
            {
                ConsoleOutput.WriteLogLine(exists
                    ? $"Dry run: would clear override for " +
                      $"{DownloadPolicy.FormatContentKeyForDisplay(type, id)}."
                    : $"No override exists for " +
                      $"{DownloadPolicy.FormatContentKeyForDisplay(type, id)}.");
                return 0;
            }

            bool removed = database.ClearContentOverride(type, id);
            if (removed)
            {
                await database.Save();
            }
            ConsoleOutput.WriteLogLine(removed
                ? $"Cleared override for {DownloadPolicy.FormatContentKeyForDisplay(type, id)}."
                : $"No override exists for {DownloadPolicy.FormatContentKeyForDisplay(type, id)}.");
            return 0;
        }

        if (dryRun)
        {
            ConsoleOutput.WriteLogLine(
                $"Dry run: would save override for " +
                $"{DownloadPolicy.FormatContentKeyForDisplay(type, id)}" +
                (title == null ? "" : $" title '{title.Trim()}'") +
                (artist == null ? "" : $" artist '{artist.Trim()}'") +
                (mapper == null ? "" : $" mapper '{mapper.Trim()}'") +
                (name == null ? "" : $" name '{name.Trim()}'") +
                (author == null ? "" : $" author '{author.Trim()}'") +
                ".");
            return 0;
        }

        database.SetContentOverride(new ContentOverride
        {
            ContentType = type,
            SiteId = id,
            Title = string.IsNullOrWhiteSpace(title) ? null : title.Trim(),
            Artist = string.IsNullOrWhiteSpace(artist) ? null : artist.Trim(),
            Mapper = string.IsNullOrWhiteSpace(mapper) ? null : mapper.Trim(),
            Name = string.IsNullOrWhiteSpace(name) ? null : name.Trim(),
            Author = string.IsNullOrWhiteSpace(author) ? null : author.Trim(),
        });
        await database.Save();
        ConsoleOutput.WriteLogLine(
            $"Saved override for {DownloadPolicy.FormatContentKeyForDisplay(type, id)}" +
            (title == null ? "" : $" title '{title.Trim()}'") +
            (artist == null ? "" : $" artist '{artist.Trim()}'") +
            (mapper == null ? "" : $" mapper '{mapper.Trim()}'") +
            (name == null ? "" : $" name '{name.Trim()}'") +
            (author == null ? "" : $" author '{author.Trim()}'") +
            ".");
        return 0;
    }

    private static async Task<int> RunDetectAsync(
        string? directory,
        bool acceptAll,
        bool dryRun)
    {
        if (!string.IsNullOrWhiteSpace(directory))
        {
            string synthDir = ContentRootResolver.Normalize(directory);
            if (!Directory.Exists(synthDir))
            {
                ConsoleOutput.WriteErrorLine($"Content directory '{synthDir}' doesn't exist.");
                return 2;
            }
            FileUtils.OverrideSynthCustomContentDir = ContentRootResolver.Resolve(synthDir);
        }

        var logger = new ConsoleLogHandler();
        var manager = new CustomFileManager(logger);
        await manager.db.LoadExisting();

        List<MapItem> apiMaps = manager.GetCachedApiMapMetadataFromCache();
        bool hasStageCache = manager.db.GetContentMetadataCopy()
            .Any(snapshot => snapshot.ContentType == ContentType.Stage);
        if (apiMaps.Count == 0 && !hasStageCache)
        {
            ConsoleOutput.WriteLogLine(
                "No cached API metadata to compare against. Run a download or report refresh first.");
            return 0;
        }

        List<SynthDbMetadataReview> reviews = manager.FindSynthDbMetadataChanges(apiMaps);
        if (reviews.Count == 0)
        {
            ConsoleOutput.WriteLogLine("SynthDB metadata matches the cached API metadata.");
            return 0;
        }

        if (dryRun)
        {
            ConsoleOutput.WriteLogLine(
                $"Dry run: {reviews.Count} metadata override(s) would be saved.");
            return 0;
        }

        int accepted = 0;
        foreach (SynthDbMetadataReview review in reviews)
        {
            ConsoleOutput.WriteLogLine(
                $"{DownloadPolicy.FormatContentKeyForDisplay(review.ContentType, review.ContentId)} " +
                $"{review.FileName}");
            var changeRows = new ProgressReporter(logger);
            foreach (SynthDbMetadataChange change in review.Changes)
            {
                string marker = change.Preferred ? "*" : " ";
                string apiValue = string.IsNullOrWhiteSpace(change.ApiValue)
                    ? "<empty>"
                    : $"'{change.ApiValue}'";
                changeRows.Event(
                    $"  {marker} {change.SynthDbColumn}: SynthDB '{change.SynthDbValue}' " +
                    $"vs API {apiValue} ({change.ApiField})",
                    ConsoleOutput.BodyColor);
            }
            ConsoleOutput.WriteLogLine("  * = value used when this file is accepted.");

            bool accept;
            if (acceptAll)
            {
                accept = true;
            }
            else if (Console.IsInputRedirected)
            {
                ConsoleOutput.WriteLogLine("  Skipped: stdin is not interactive. Re-run with --yes to accept all.");
                continue;
            }
            else
            {
                Console.Write("  Override the API cache with these SynthDB values? [y/N] ");
                accept = IsYes(Console.ReadLine());
            }

            if (accept && manager.ApplySynthDbMetadataReview(review))
            {
                accepted++;
            }
        }

        if (accepted > 0)
        {
            await manager.db.Save();
            ConsoleOutput.WriteLogLine($"Saved {NumberFormatter.FormatCount(accepted)} metadata override(s).");
        }
        else
        {
            ConsoleOutput.WriteLogLine("No metadata overrides were saved.");
        }
        return 0;
    }

    private static bool IsYes(string? value) =>
        value != null &&
        (value.Equals("y", StringComparison.OrdinalIgnoreCase) ||
         value.Equals("yes", StringComparison.OrdinalIgnoreCase));

    private static bool IsHelpOption(string arg) =>
        arg.Equals("--help", StringComparison.OrdinalIgnoreCase) ||
        arg.Equals("-h", StringComparison.OrdinalIgnoreCase);

    private static void PrintHelp()
    {
        ConsoleOutput.WriteHelpTitle("srm override - replace API metadata for one content item or detect SynthDB edits.");
        Console.WriteLine();
        ConsoleOutput.WriteHelpSection("Usage");
        ConsoleOutput.WriteHelpLine("  srm override <type>:<id> [--title <text>] [--artist <text>]");
        ConsoleOutput.WriteHelpLine("                              [--mapper <text>] [--name <text>] [--author <text>]");
        ConsoleOutput.WriteHelpLine("  srm override <type>:<id> --clear");
        ConsoleOutput.WriteHelpLine("  srm override --detect [content-directory] [--yes]");
        ConsoleOutput.WriteHelpLine("  srm override <type>:<id> [options] --dry-run");
        ConsoleOutput.WriteHelpLine("  srm override --help | -h");
        Console.WriteLine();
        ConsoleOutput.WriteHelpLine("--dry-run reports the override that would be saved or cleared without writing.");
        ConsoleOutput.WriteHelpLine("--detect compares SynthDB TracksCache and StagesCache metadata with the API");
        ConsoleOutput.WriteHelpLine("cache and asks, per file, whether to keep the SynthDB values as overrides.");
        ConsoleOutput.WriteHelpLine("--yes accepts every detected file without prompting.");
        Console.WriteLine();
        ConsoleOutput.WriteHelpLine("The override is stored in the API cache and used everywhere the cached");
        ConsoleOutput.WriteHelpLine("API metadata is read. Clear it to return to the original API values.");
        Console.WriteLine();
        ConsoleOutput.WriteHelpSection("Common options");
        ConsoleOutput.WriteHelpLine("  --verbose    Show detailed processing and request logs.");
        ConsoleOutput.WriteHelpLine("  --debug      Enable verbose logs and append every progress line.");
    }
}
