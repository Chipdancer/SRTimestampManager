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
        bool detect = args.Any(arg => arg.Equals("--detect", StringComparison.OrdinalIgnoreCase));
        bool acceptAll = false;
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
                        ConsoleOutput.WriteErrorLine($"{arg} needs a value.");
                        return 2;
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
                case "--yes":
                    acceptAll = true;
                    break;
                default:
                    if (arg.StartsWith("-", StringComparison.Ordinal))
                    {
                        ConsoleOutput.WriteErrorLine($"Unexpected argument: {arg}");
                        return 2;
                    }
                    if (detect)
                    {
                        if (detectDirectory != null)
                        {
                            ConsoleOutput.WriteErrorLine("Detect accepts at most one content directory.");
                            return 2;
                        }
                        detectDirectory = arg;
                    }
                    else if (contentKey != null)
                    {
                        ConsoleOutput.WriteErrorLine($"Unexpected argument: {arg}");
                        return 2;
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
            if (contentKey != null ||
                title != null ||
                artist != null ||
                mapper != null ||
                name != null ||
                author != null ||
                clear)
            {
                ConsoleOutput.WriteErrorLine("--detect cannot be combined with a content key or metadata values.");
                return 2;
            }
            return await RunDetectAsync(detectDirectory, acceptAll);
        }

        if (acceptAll)
        {
            ConsoleOutput.WriteErrorLine("--yes is only valid with --detect.");
            return 2;
        }

        if (contentKey == null ||
            !DownloadPolicy.TryParseContentKey(contentKey, out ContentType type, out int id))
        {
            ConsoleOutput.WriteErrorLine("Override needs a content key such as map:11556.");
            return 2;
        }

        if (!clear &&
            string.IsNullOrWhiteSpace(title) &&
            string.IsNullOrWhiteSpace(artist) &&
            string.IsNullOrWhiteSpace(mapper) &&
            string.IsNullOrWhiteSpace(name) &&
            string.IsNullOrWhiteSpace(author))
        {
            ConsoleOutput.WriteErrorLine("Provide --title, --artist, --mapper, --name, --author, or --clear.");
            return 2;
        }

        var logger = new ConsoleLogHandler();
        var database = new LocalDatabase(logger);
        await database.LoadExisting();

        if (clear)
        {
            bool removed = database.ClearContentOverride(type, id);
            if (removed)
            {
                await database.Save();
            }
            ConsoleOutput.WriteLogLine(removed
                ? $"Cleared override for {DownloadPolicy.FormatContentKey(type, id)}."
                : $"No override exists for {DownloadPolicy.FormatContentKey(type, id)}.");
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
            $"Saved override for {DownloadPolicy.FormatContentKey(type, id)}" +
            (title == null ? "" : $" title '{title.Trim()}'") +
            (artist == null ? "" : $" artist '{artist.Trim()}'") +
            (mapper == null ? "" : $" mapper '{mapper.Trim()}'") +
            (name == null ? "" : $" name '{name.Trim()}'") +
            (author == null ? "" : $" author '{author.Trim()}'") +
            ".");
        return 0;
    }

    private static async Task<int> RunDetectAsync(string? directory, bool acceptAll)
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

        int accepted = 0;
        foreach (SynthDbMetadataReview review in reviews)
        {
            ConsoleOutput.WriteLogLine(
                $"{DownloadPolicy.FormatContentKey(review.ContentType, review.ContentId)} " +
                $"{review.FileName}");
            foreach (SynthDbMetadataChange change in review.Changes)
            {
                string marker = change.Preferred ? "*" : " ";
                string apiValue = string.IsNullOrWhiteSpace(change.ApiValue)
                    ? "<empty>"
                    : $"'{change.ApiValue}'";
                ConsoleOutput.WriteLogLine(
                    $"  {marker} {change.SynthDbColumn}: SynthDB '{change.SynthDbValue}' " +
                    $"vs API {apiValue} ({change.ApiField})");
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
        ConsoleOutput.WriteHelpLine("  srm override --help | -h");
        Console.WriteLine();
        ConsoleOutput.WriteHelpLine("--detect compares SynthDB TracksCache and StagesCache metadata with the API");
        ConsoleOutput.WriteHelpLine("cache and asks, per file, whether to keep the SynthDB values as overrides.");
        ConsoleOutput.WriteHelpLine("--yes accepts every detected file without prompting.");
        Console.WriteLine();
        ConsoleOutput.WriteHelpLine("The override is stored in the API cache and used everywhere the cached");
        ConsoleOutput.WriteHelpLine("API metadata is read. Clear it to return to the original API values.");
    }
}
