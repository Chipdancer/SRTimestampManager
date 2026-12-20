using System.Reflection;
using SRTimestampLib;

namespace SynthRiderzManager;

internal static class Program
{
    private const string ProductName = "SynthRiderzManager";

    private static async Task<int> Main(string[] args) => await RunAsync(args);

    internal static async Task<int> RunAsync(string[] args)
    {
        args = ApplyLeadingLibraryRoot(args);
        if (args.Length == 0)
        {
            PrintHelp();
            return 0;
        }

        if (args[0].Equals("help", StringComparison.OrdinalIgnoreCase))
        {
            return await RunHelpAsync(args.Skip(1).ToArray());
        }

        if (IsHelp(args[0]))
        {
            PrintHelp();
            return 0;
        }

        if (IsVersion(args[0]))
        {
            Console.WriteLine($"{ProductName} {GetVersion()}");
            return 0;
        }

        args = NormalizeArguments(args);

        if (!IsCommand(args[0]) && args.Any(IsHelp))
        {
            PrintHelp();
            return 0;
        }

        if (!IsCommand(args[0]) && args.Any(IsVersion))
        {
            Console.WriteLine($"{ProductName} {GetVersion()}");
            return 0;
        }

        string command = args[0].ToLowerInvariant();
        string[] commandArgs = args.Skip(1).ToArray();
        switch (command)
        {
            case "download":
            case "download-all":
                if (ContentCommand.IsContentRequest(commandArgs))
                {
                    return await ContentCommand.RunAsync(commandArgs);
                }
                await SRDownloadAll.SRDownloadAll.RunAsync(commandArgs);
                return 0;
            case "fix":
            case "timestamps":
                await SRTimestampFixer.SRTimestampFixer.RunAsync(commandArgs);
                return 0;
            case "gen":
            case "generate":
                await SRTimestampFileGenerator.SRTimestampFileGenerator.RunAsync(commandArgs);
                return 0;
            case "fake-times":
            case "fake":
                await SRTimestampFixerFakeTimes.SRTimestampFixerFakeTimes.RunAsync(commandArgs);
                return 0;
            case "policy":
                return await PolicyCommand.RunAsync(commandArgs);
            case "content":
                return await ContentCommand.RunAsync(commandArgs);
            case "cdn":
            case "cdn-download":
            case "download-cdn":
                return await CdnCommand.RunAsync(commandArgs);
            case "report":
                return await ReportCommand.RunAsync(commandArgs);
            default:
                Console.Error.WriteLine($"Unknown command: {args[0]}");
                if (Directory.Exists(args[0]))
                {
                    Console.Error.WriteLine(
                        $"If '{args[0]}' is the content directory, put a command first: " +
                        $"srm download \"{args[0]}\" ...");
                }
                Console.Error.WriteLine("Run 'srm --help' for the command list.");
                return 2;
        }
    }

    /// <summary>
    /// Treats a leading directory as the local library root. The directory may be a
    /// SynthRidersUC folder, a parent containing one, or CustomSongs itself.
    /// </summary>
    internal static string[] ApplyLeadingLibraryRoot(string[] args)
    {
        if (args.Length == 0 ||
            args[0].StartsWith("-", StringComparison.Ordinal) ||
            IsCommand(args[0]) ||
            !Directory.Exists(args[0]))
        {
            return args;
        }

        FileUtils.OverrideSynthCustomContentDir = ContentRootResolver.Resolve(args[0]);
        return args.Skip(1).ToArray();
    }

    /// <summary>
    /// Accepts the legacy argument order, where the content directory comes before the
    /// command, as well as the documented "srm <command> [directory]" order.
    /// </summary>
    internal static string[] NormalizeArguments(string[] args)
    {
        if (args.Length >= 2 &&
            !args[0].StartsWith("-", StringComparison.Ordinal) &&
            !IsCommand(args[0]) &&
            IsCommand(args[1]))
        {
            return new[] { args[1], args[0] }
                .Concat(args.Skip(2))
                .ToArray();
        }

        return args;
    }

    private static bool IsCommand(string arg) =>
        arg.Equals("download", StringComparison.OrdinalIgnoreCase) ||
        arg.Equals("download-all", StringComparison.OrdinalIgnoreCase) ||
        arg.Equals("fix", StringComparison.OrdinalIgnoreCase) ||
        arg.Equals("timestamps", StringComparison.OrdinalIgnoreCase) ||
        arg.Equals("gen", StringComparison.OrdinalIgnoreCase) ||
        arg.Equals("generate", StringComparison.OrdinalIgnoreCase) ||
        arg.Equals("fake-times", StringComparison.OrdinalIgnoreCase) ||
        arg.Equals("fake", StringComparison.OrdinalIgnoreCase) ||
        arg.Equals("policy", StringComparison.OrdinalIgnoreCase) ||
        arg.Equals("content", StringComparison.OrdinalIgnoreCase) ||
        arg.Equals("cdn", StringComparison.OrdinalIgnoreCase) ||
        arg.Equals("cdn-download", StringComparison.OrdinalIgnoreCase) ||
        arg.Equals("download-cdn", StringComparison.OrdinalIgnoreCase) ||
        arg.Equals("report", StringComparison.OrdinalIgnoreCase);

    private static async Task<int> RunHelpAsync(string[] args)
    {
        if (args.Length == 0 || args.Any(IsHelp))
        {
            PrintHelp();
            return 0;
        }

        if (!IsCommand(args[0]))
        {
            Console.Error.WriteLine($"Unknown command: {args[0]}");
            Console.Error.WriteLine("Run 'srm --help' for the command list.");
            return 2;
        }

        return await RunAsync(args.Append("--help").ToArray());
    }

    private static bool IsHelp(string arg) =>
        arg.Equals("--help", StringComparison.OrdinalIgnoreCase) ||
        arg.Equals("-h", StringComparison.OrdinalIgnoreCase) ||
        arg.Equals("/?", StringComparison.OrdinalIgnoreCase) ||
        arg.Equals("help", StringComparison.OrdinalIgnoreCase);

    private static bool IsVersion(string arg) =>
        arg.Equals("--version", StringComparison.OrdinalIgnoreCase) ||
        arg.Equals("-V", StringComparison.OrdinalIgnoreCase) ||
        arg.Equals("version", StringComparison.OrdinalIgnoreCase);

    private static string GetVersion()
    {
        Version? version = Assembly.GetExecutingAssembly().GetName().Version;
        return version == null ? "unknown" : version.ToString(3);
    }

    private static void PrintHelp()
    {
        Console.WriteLine($"{ProductName} - manage Synth Riders custom beatmaps, content, and timestamps.");
        Console.WriteLine();
        Console.WriteLine("Usage");
        Console.WriteLine("  srm <command> [options]");
        Console.WriteLine("  srm <SynthRidersUC-directory> <command> [options]");
        Console.WriteLine("  srm <SynthRidersUC-directory>          Use the directory as the local library root.");
        Console.WriteLine("  srm help [command [subcommand]]");
        Console.WriteLine("  srm --help | -h | /?");
        Console.WriteLine("  srm --version");
        Console.WriteLine();
        Console.WriteLine("Commands");
        Console.WriteLine("  Download");
        Console.WriteLine("    download [options] [directory]     Download maps, or stages/avatars/playlists with --type.");
        Console.WriteLine("    cdn --install                      Install published CDN archives into CustomSongs and archives.");
        Console.WriteLine("    cdn --output <directory>           Mirror CDN archives (latest version by default).");
        Console.WriteLine("    content recheck --type <type> --content-id <id>");
        Console.WriteLine("                                       Clear a removed tombstone and check one item again.");
        Console.WriteLine();
        Console.WriteLine("  Timestamps");
        Console.WriteLine("    fix [directory]                    Apply saved timestamp corrections.");
        Console.WriteLine("    gen                                Generate sr_timestamp_mapping.json.");
        Console.WriteLine("    fake-times [directory]             Assign ordered fake timestamps from map IDs.");
        Console.WriteLine();
        Console.WriteLine("  Policy");
        Console.WriteLine("    policy show                        Show thresholds and blocked uploaders/content.");
        Console.WriteLine("    policy block uploader <id>         Block an uploader.");
        Console.WriteLine("    policy block content <type>:<id>   Block one content item.");
        Console.WriteLine("    policy unblock <uploader|content> <id>");
        Console.WriteLine("                                       Remove a block.");
        Console.WriteLine("    policy set [options]               Change download thresholds.");
        Console.WriteLine();
        Console.WriteLine("  Reports");
        Console.WriteLine("    report <type>:<id>                 Show site version, votes, and local files.");
        Console.WriteLine("    report mapper [selector]           Show cached mapper history or refresh it.");
        Console.WriteLine("    report summary [directory]         List removed Z maps and maps never on the site.");
        Console.WriteLine();
        Console.WriteLine("Common options");
        Console.WriteLine("  --help, -h, /?    Show help. Use after a command for command-specific options.");
        Console.WriteLine("  --verbose         Show detailed processing and request logs where supported.");
        Console.WriteLine("  --dry-run         Preview changes where supported.");
        Console.WriteLine("  --version, -V     Show the program version.");
        Console.WriteLine();
        Console.WriteLine("Examples");
        Console.WriteLine("  srm download");
        Console.WriteLine("  srm download --last-week --skip-converts");
        Console.WriteLine("  srm download --type avatar --all");
        Console.WriteLine("  srm download --all-beatmaps --recheck-removed");
        Console.WriteLine("  srm cdn --install --dry-run");
        Console.WriteLine("  srm cdn --install --include-drafts --include-unpublished --all-versions");
        Console.WriteLine("  srm cdn --output D:\\SynthRiderzCDN --dry-run");
        Console.WriteLine("  srm fix \"C:\\Program Files (x86)\\Steam\\steamapps\\common\\SynthRiders\\SynthRidersUC\"");
        Console.WriteLine("  srm policy block uploader 123 --types maps --reason \"broken\"");
        Console.WriteLine("  srm report map:342");
        Console.WriteLine("  srm report summary");
        Console.WriteLine("  srm help download");
        Console.WriteLine("  srm help report summary");
        Console.WriteLine();
        Console.WriteLine("Content directory");
        Console.WriteLine("  Order: directory argument, SYNTHRIDERS_UC, then platform Steam locations.");
        Console.WriteLine("  Installation state: <SynthRidersUC>/SynthRiderzManager/");
        Console.WriteLine("    library.sqlite    installed maps and content files");
        Console.WriteLine("  Shared state: %APPDATA%\\SynthRiderzManager\\ (or ~/.config on Linux)");
        Console.WriteLine("    api-cache.sqlite  API availability, markers, votes, and tombstones");
        Console.WriteLine();
        Console.WriteLine("Exit codes");
        Console.WriteLine("  0 success, 1 runtime/download failure, 2 invalid arguments.");
        Console.WriteLine();
        Console.WriteLine("Run 'srm <command> --help' for command-specific options.");
        Console.WriteLine("The legacy executables remain available with their original names and arguments.");
    }
}
