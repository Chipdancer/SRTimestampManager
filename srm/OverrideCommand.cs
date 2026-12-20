using SRTimestampLib;
using SRTimestampLib.Models;

namespace SynthRiderzManager;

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
        string? mapper = null;
        bool clear = false;
        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            switch (arg)
            {
                case "--title":
                case "--mapper":
                    if (i + 1 >= args.Length || args[i + 1].StartsWith("-", StringComparison.Ordinal))
                    {
                        Console.Error.WriteLine($"{arg} needs a value.");
                        return 2;
                    }
                    if (arg == "--title")
                    {
                        title = args[++i];
                    }
                    else
                    {
                        mapper = args[++i];
                    }
                    break;
                case "--clear":
                    clear = true;
                    break;
                default:
                    if (arg.StartsWith("-", StringComparison.Ordinal) || contentKey != null)
                    {
                        Console.Error.WriteLine($"Unexpected argument: {arg}");
                        return 2;
                    }
                    contentKey = arg;
                    break;
            }
        }

        if (contentKey == null ||
            !DownloadPolicy.TryParseContentKey(contentKey, out ContentType type, out int id))
        {
            Console.Error.WriteLine("Override needs a content key such as map:11556.");
            return 2;
        }

        if (!clear && string.IsNullOrWhiteSpace(title) && string.IsNullOrWhiteSpace(mapper))
        {
            Console.Error.WriteLine("Provide --title, --mapper, or --clear.");
            return 2;
        }

        var logger = new SRLogHandler();
        var database = new LocalDatabase(logger);
        await database.LoadExisting();

        if (clear)
        {
            bool removed = database.ClearContentOverride(type, id);
            if (removed)
            {
                await database.Save();
            }
            Console.WriteLine(removed
                ? $"Cleared override for {DownloadPolicy.FormatContentKey(type, id)}."
                : $"No override exists for {DownloadPolicy.FormatContentKey(type, id)}.");
            return 0;
        }

        database.SetContentOverride(new ContentOverride
        {
            ContentType = type,
            SiteId = id,
            Title = string.IsNullOrWhiteSpace(title) ? null : title.Trim(),
            Mapper = string.IsNullOrWhiteSpace(mapper) ? null : mapper.Trim(),
        });
        await database.Save();
        Console.WriteLine(
            $"Saved override for {DownloadPolicy.FormatContentKey(type, id)}" +
            (title == null ? "" : $" title '{title.Trim()}'") +
            (mapper == null ? "" : $" mapper '{mapper.Trim()}'") +
            ".");
        return 0;
    }

    private static bool IsHelpOption(string arg) =>
        arg.Equals("--help", StringComparison.OrdinalIgnoreCase) ||
        arg.Equals("-h", StringComparison.OrdinalIgnoreCase);

    private static void PrintHelp()
    {
        Console.WriteLine("srm override - replace API title or mapper text for one content item.");
        Console.WriteLine();
        Console.WriteLine("Usage: srm override <type>:<id> [--title <text>] [--mapper <text>]");
        Console.WriteLine("       srm override <type>:<id> --clear");
        Console.WriteLine("       srm override --help | -h");
        Console.WriteLine();
        Console.WriteLine("The override is stored in the API cache and used everywhere the cached");
        Console.WriteLine("API metadata is read. Clear it to return to the original API values.");
    }
}
