using System.Reflection;
using SynthRiderzManager.Core;

namespace SynthRiderzManager.Cli;

internal static class Program
{
    private const string ProductName = "SynthRiderzManager";

    private static async Task<int> Main(string[] args) => await RunAsync(args);

    internal static async Task<int> RunAsync(string[] args) =>
        await RunAsync(args, printBanner: true, configureDebug: true);

    private static async Task<int> RunAsync(
        string[] args,
        bool printBanner,
        bool configureDebug)
    {
        args = CdnCommand.RepairWindowsQuotedArguments(args);
        bool debug = args.Any(IsDebug);
        bool verbose = args.Any(IsVerbose);
        if (debug || verbose)
        {
            args = args.Where(arg => !IsDebug(arg) && !IsVerbose(arg)).ToArray();
        }

        if (configureDebug)
        {
            ConsoleLogHandler.DebugMode = debug;
            ConsoleLogHandler.VerboseMode = verbose;
            CancellationContext.Reset();
            FileLogWriter.Start();
        }

        if (printBanner)
        {
            ConsoleOutput.WriteTitle($"{ProductName} {GetVersion()}");
        }

        try
        {
            return await RunCoreAsync(args);
        }
        finally
        {
            if (configureDebug)
            {
                ConsoleLogHandler.DebugMode = false;
                ConsoleLogHandler.VerboseMode = false;
                CancellationContext.Reset();
                FileLogWriter.Stop();
            }
        }
    }

    private static async Task<int> RunCoreAsync(string[] args)
    {
        if (args.Length == 0)
        {
            PrintHelp();
            return 0;
        }

        args = NormalizeArguments(args);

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
            return 0;
        }

        if (!IsCommand(args[0]) && args.Any(IsHelp))
        {
            PrintHelp();
            return 0;
        }

        if (!IsCommand(args[0]) && args.Any(IsVersion))
        {
            return 0;
        }

        string command = args[0].ToLowerInvariant();
        string[] commandArgs = args.Skip(1).ToArray();
        CancellationContext.SetOperation(DescribeCancelledOperation(command, commandArgs));
        try
        {
            switch (command)
            {
                case "download":
                    if (ContentCommand.IsContentRequest(commandArgs))
                    {
                        return await ContentCommand.RunAsync(commandArgs);
                    }
                    return await SynthRiderzManager.Downloads.DownloadAllCommand.RunAsync(commandArgs);
                case "fix":
                    return await SynthRiderzManager.Timestamps.TimestampFixerCommand.RunAsync(commandArgs);
                case "policy":
                    return await PolicyCommand.RunAsync(commandArgs);
                case "content":
                    return await ContentCommand.RunAsync(commandArgs);
                case "cdn":
                    return await CdnCommand.RunAsync(commandArgs);
                case "report":
                    return await ReportCommand.RunAsync(commandArgs);
                case "override":
                    return await OverrideCommand.RunAsync(commandArgs);
                default:
                    ConsoleOutput.WriteErrorLine($"Unknown command: {args[0]}");
                    ConsoleOutput.WriteErrorLine("Run 'srm --help' for the command list.");
                    return 2;
            }
        }
        catch (OperationCanceledException)
        {
            WriteCancellationNotice(DescribeCancelledOperation(command, commandArgs));
            return 130;
        }
    }

    internal static void WriteCancellationNotice(string fallbackOperation)
    {
        CancellationDetails details = CancellationContext.GetDetails();
        string operation = details.Operation ?? fallbackOperation;
        ConsoleOutput.WriteInfo($"Cancelled {operation}.");

        if (!string.IsNullOrWhiteSpace(details.Phase) &&
            !string.Equals(details.Phase, operation, StringComparison.OrdinalIgnoreCase))
        {
            ConsoleOutput.WriteInfo($"  Phase: {details.Phase}");
        }

        if (!string.IsNullOrWhiteSpace(details.Status) &&
            !string.Equals(details.Status, details.Phase, StringComparison.OrdinalIgnoreCase))
        {
            ConsoleOutput.WriteInfo($"  Status: {details.Status}");
        }

        if (!string.IsNullOrWhiteSpace(details.Detail) &&
            !string.Equals(details.Detail, details.Status, StringComparison.OrdinalIgnoreCase))
        {
            ConsoleOutput.WriteInfo($"  Detail: {details.Detail}");
        }

        if (!string.IsNullOrWhiteSpace(details.Item) &&
            !string.Equals(details.Item, details.Detail, StringComparison.OrdinalIgnoreCase))
        {
            ConsoleOutput.WriteInfo($"  Current item: {details.Item}");
        }
    }

    internal static string DescribeCancelledOperation(string command, string[] commandArgs)
    {
        if (command.Equals("download", StringComparison.OrdinalIgnoreCase) &&
            ContentCommand.IsContentRequest(commandArgs))
        {
            return ContentCommand.IsBeatmapOnlyRequest(commandArgs)
                ? "beatmap download"
                : "content download";
        }

        return command.ToLowerInvariant() switch
        {
            "download" => "beatmap download",
            "fix" => "timestamp fix",
            "content" => "content operation",
            "cdn" => "CDN operation",
            "policy" => "policy update",
            "report" => "report",
            "override" => "override",
            _ => command,
        };
    }

    internal static string[] NormalizeArguments(string[] args)
    {
        if (args.Length < 2 || IsCommand(args[0]) || !LooksLikeDirectory(args[0]))
        {
            return args;
        }

        if (!IsCommand(args[1]) && !args[1].Equals("help", StringComparison.OrdinalIgnoreCase))
        {
            return args;
        }

        return args.Skip(1).Append(ContentRootResolver.Normalize(args[0])).ToArray();
    }

    private static bool LooksLikeDirectory(string arg) =>
        ContentRootResolver.LooksLikeDirectory(arg);

    private static bool IsCommand(string arg) =>
        arg.Equals("download", StringComparison.OrdinalIgnoreCase) ||
        arg.Equals("fix", StringComparison.OrdinalIgnoreCase) ||
        arg.Equals("policy", StringComparison.OrdinalIgnoreCase) ||
        arg.Equals("content", StringComparison.OrdinalIgnoreCase) ||
        arg.Equals("cdn", StringComparison.OrdinalIgnoreCase) ||
        arg.Equals("report", StringComparison.OrdinalIgnoreCase) ||
        arg.Equals("override", StringComparison.OrdinalIgnoreCase);

    private static async Task<int> RunHelpAsync(string[] args)
    {
        if (args.Length == 0 || args.Any(IsHelp))
        {
            PrintHelp();
            return 0;
        }

        if (!IsCommand(args[0]))
        {
            ConsoleOutput.WriteErrorLine($"Unknown command: {args[0]}");
            ConsoleOutput.WriteErrorLine("Run 'srm --help' for the command list.");
            return 2;
        }

        return await RunAsync(
            args.Append("--help").ToArray(),
            printBanner: false,
            configureDebug: false);
    }

    private static bool IsHelp(string arg) =>
        arg.Equals("--help", StringComparison.OrdinalIgnoreCase) ||
        arg.Equals("-h", StringComparison.OrdinalIgnoreCase);

    private static bool IsVersion(string arg) =>
        arg.Equals("--version", StringComparison.OrdinalIgnoreCase) ||
        arg.Equals("-V", StringComparison.OrdinalIgnoreCase);

    private static bool IsDebug(string arg) =>
        arg.Equals("--debug", StringComparison.OrdinalIgnoreCase);

    private static bool IsVerbose(string arg) =>
        arg.Equals("--verbose", StringComparison.OrdinalIgnoreCase);

    private static string GetVersion()
    {
        Version? version = Assembly.GetExecutingAssembly().GetName().Version;
        return version == null ? "unknown" : version.ToString(3);
    }

    private static void PrintHelp()
    {
        ConsoleOutput.WriteHelpTitle($"{ProductName} - manage Synth Riders custom beatmaps, content, and timestamps.");
        Console.WriteLine();
        ConsoleOutput.WriteHelpSection("Usage");
        ConsoleOutput.WriteHelpLine("  srm <command> [options]");
        ConsoleOutput.WriteHelpLine("  srm help [command]");
        ConsoleOutput.WriteHelpLine("  srm --help | -h");
        ConsoleOutput.WriteHelpLine("  srm --version | -V");
        Console.WriteLine();
        ConsoleOutput.WriteHelpSection("Commands");
        ConsoleOutput.WriteHelpSection("  Download");
        ConsoleOutput.WriteHelpLine("    download [directory] [options]     Download maps (default), or multiple content types with --type.");
        ConsoleOutput.WriteHelpLine("                                       --type <beatmap|stage|avatar|playlist>[,...]");
        ConsoleOutput.WriteHelpLine("    content [directory] --type ...     Download several content types (alias for download --type).");
        ConsoleOutput.WriteHelpLine("    cdn install [directory] [--source <mirror>] [options]");
        ConsoleOutput.WriteHelpLine("                                       Install published CDN archives into a library.");
        ConsoleOutput.WriteHelpLine("    cdn mirror <directory> [options]   Mirror the CDN archive tree.");
        ConsoleOutput.WriteHelpLine("    cdn backfill [library] [--source <mirror>] [options]");
        ConsoleOutput.WriteHelpLine("                                       Add library assets missing from a mirror.");
        ConsoleOutput.WriteHelpLine("    content recheck <type>:<id>        Clear a removed tombstone and check one item again.");
        Console.WriteLine();
        ConsoleOutput.WriteHelpSection("  Timestamps");
        ConsoleOutput.WriteHelpLine("    fix [directory] [options]          Apply saved timestamp corrections.");
        ConsoleOutput.WriteHelpLine("                                       --type limits work to beatmap, stage, avatar, or playlist.");
        ConsoleOutput.WriteHelpLine("                                       --fix-song-names repairs SynthDB song names.");
        ConsoleOutput.WriteHelpLine("                                       --archive-drafts archives older drafts with a published version.");
        Console.WriteLine();
        ConsoleOutput.WriteHelpSection("  Policy");
        ConsoleOutput.WriteHelpLine("    policy show [directory]            Show all thresholds, map filters, and blocks.");
        ConsoleOutput.WriteHelpLine("    policy block uploader <id>         Block an uploader.");
        ConsoleOutput.WriteHelpLine("    policy block content <type>:<id>   Block one content item.");
        ConsoleOutput.WriteHelpLine("    policy unblock <uploader|content> <id>");
        ConsoleOutput.WriteHelpLine("                                       Remove a block.");
        ConsoleOutput.WriteHelpLine("    policy set [options]               Change thresholds and default map filters.");
        ConsoleOutput.WriteHelpLine("      --skip-converts <true|false>     Skip Beat Saber conversions by default.");
        ConsoleOutput.WriteHelpLine("      --skip-automapper <true|false>   Skip Automapper maps by default.");
        ConsoleOutput.WriteHelpLine("  Per-run overrides: --include-converts, --include-automapper");
        ConsoleOutput.WriteHelpLine("  Add a SynthRidersUC path to scope policy commands to that library.");
        Console.WriteLine();
        ConsoleOutput.WriteHelpSection("  Reports");
        ConsoleOutput.WriteHelpLine("    report <type>:<id>                 Show site version, votes, and local files.");
        ConsoleOutput.WriteHelpLine("    report mapper [selector] [--refresh] [directory]");
        ConsoleOutput.WriteHelpLine("                                       Show cached mapper history; refresh missing data and warn when stale.");
        ConsoleOutput.WriteHelpLine("    report summary [directory]         List removed maps and maps never on the site.");
        Console.WriteLine();
        ConsoleOutput.WriteHelpSection("  Metadata");
        ConsoleOutput.WriteHelpLine("    override <type>:<id> [options]     Replace API metadata locally.");
        ConsoleOutput.WriteHelpLine("    override --detect [directory]      Review SynthDB edits against the API cache.");
        Console.WriteLine();
        ConsoleOutput.WriteHelpSection("Common options");
        ConsoleOutput.WriteHelpLine("  --help, -h    Show help. Use after a command for command-specific options.");
        ConsoleOutput.WriteHelpLine("  --verbose     Show detailed processing and request logs.");
        ConsoleOutput.WriteHelpLine("  --debug       Enable verbose logs and append every progress line instead of overwriting it.");
        ConsoleOutput.WriteHelpLine("  --dry-run     Preview changes where supported.");
        ConsoleOutput.WriteHelpLine("  --version, -V Show the program version.");
        Console.WriteLine();
        ConsoleOutput.WriteHelpSection("Examples");
        ConsoleOutput.WriteHelpLine("  srm download");
        ConsoleOutput.WriteHelpLine("  srm download --since week --skip-converts");
        ConsoleOutput.WriteHelpLine("  srm download --type avatar --all");
        ConsoleOutput.WriteHelpLine("  srm download --type beatmap,stage,avatar,playlist");
        ConsoleOutput.WriteHelpLine("  srm download --scan-all --recheck-removed");
        ConsoleOutput.WriteHelpLine("  srm download --ids 5000-6000 --all-versions");
        ConsoleOutput.WriteHelpLine("  srm cdn install --dry-run");
        ConsoleOutput.WriteHelpLine("  srm cdn install --include-drafts --include-unpublished --all-versions");
        ConsoleOutput.WriteHelpLine("  srm cdn mirror D:\\SynthRiderzCDN --dry-run");
        ConsoleOutput.WriteHelpLine("  srm cdn backfill \"C:\\...\\SynthRidersUC\" --source D:\\SynthRiderzCDN --dry-run");
        ConsoleOutput.WriteHelpLine("  srm fix \"C:\\Program Files (x86)\\Steam\\steamapps\\common\\SynthRiders\\SynthRidersUC\"");
        ConsoleOutput.WriteHelpLine("  srm policy block uploader 123 --types maps --reason \"broken\"");
        ConsoleOutput.WriteHelpLine("  srm policy set --skip-converts true --skip-automapper true");
        ConsoleOutput.WriteHelpLine("  srm report beatmap:342");
        ConsoleOutput.WriteHelpLine("  srm report summary");
        ConsoleOutput.WriteHelpLine("  srm help download");
        ConsoleOutput.WriteHelpLine("  srm help report");
        Console.WriteLine();
        ConsoleOutput.WriteHelpSection("Content directory");
        ConsoleOutput.WriteHelpLine("  Order: directory argument, SYNTHRIDERS_UC, then platform Steam locations.");
        ConsoleOutput.WriteHelpLine("  Installation state: <SynthRidersUC>/SynthRiderzManager/");
        ConsoleOutput.WriteHelpLine("    library.sqlite    installed maps and content files");
        ConsoleOutput.WriteHelpLine("    policy.json  library policy; overrides the global policy");
        string separator = Path.DirectorySeparatorChar.ToString();
        ConsoleOutput.WriteHelpLine(
            $"  Shared state: {PathDisplay.AppDataLabel}{separator}SynthRiderzManager{separator}");
        ConsoleOutput.WriteHelpLine("    api-cache.sqlite  API availability, markers, votes, and tombstones");
        ConsoleOutput.WriteHelpLine("    policy.json  global policy used by every library");
        ConsoleOutput.WriteHelpLine(
            $"  Logs:         {PathDisplay.LocalAppDataLabel}{separator}SynthRiderzManager{separator}Logs{separator}");
        ConsoleOutput.WriteHelpLine(
            $"                At most the newest {FileLogWriter.MaxLogFiles} logs; older than {FileLogWriter.MaxLogAge.TotalDays:0} days is removed.");
        Console.WriteLine();
        ConsoleOutput.WriteHelpSection("Exit codes");
        ConsoleOutput.WriteHelpLine("  0 success, 1 runtime/download failure, 2 invalid arguments.");
        Console.WriteLine();
        ConsoleOutput.WriteHelpLine("Run 'srm <command> --help' for command-specific options.");
    }
}
