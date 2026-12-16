using System.Reflection;

namespace SynthRiderzManager;

internal static class Program
{
    private const string ProductName = "SynthRiderzManager";

    private static async Task<int> Main(string[] args)
    {
        if (args.Length == 0 || IsHelp(args[0]))
        {
            PrintHelp();
            return 0;
        }

        if (args[0].Equals("--version", StringComparison.OrdinalIgnoreCase) ||
            args[0].Equals("-V", StringComparison.OrdinalIgnoreCase) ||
            args[0].Equals("version", StringComparison.OrdinalIgnoreCase))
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
            default:
                Console.Error.WriteLine($"Unknown command: {args[0]}");
                Console.Error.WriteLine("Run 'srm --help' for the command list.");
                return 2;
        }
    }

    private static bool IsHelp(string arg) =>
        arg.Equals("--help", StringComparison.OrdinalIgnoreCase) ||
        arg.Equals("-h", StringComparison.OrdinalIgnoreCase) ||
        arg.Equals("/?", StringComparison.OrdinalIgnoreCase) ||
        arg.Equals("help", StringComparison.OrdinalIgnoreCase);

    private static string GetVersion()
    {
        Version? version = Assembly.GetExecutingAssembly().GetName().Version;
        return version == null ? "unknown" : version.ToString(3);
    }

    private static void PrintHelp()
    {
        Console.WriteLine($"{ProductName} - manage Synth Riders custom beatmaps and timestamps.");
        Console.WriteLine();
        Console.WriteLine("Usage: srm <command> [options]");
        Console.WriteLine("       srm --help | -h | /?");
        Console.WriteLine("       srm --version");
        Console.WriteLine();
        Console.WriteLine("Commands");
        Console.WriteLine("  download [options]   Download and reconcile custom beatmaps (legacy: SRDownloadAll).");
        Console.WriteLine("  fix [directory]      Apply saved timestamp corrections (legacy: SRTimestampFixer).");
        Console.WriteLine("  gen                  Generate sr_timestamp_mapping.json (legacy: SRTimestampFileGen).");
        Console.WriteLine("  fake-times [dir]     Assign ordered timestamps from beatmap IDs (legacy: SRTimestampFixerFakeTimes).");
        Console.WriteLine();
        Console.WriteLine("Run 'srm <command> --help' for command-specific options.");
        Console.WriteLine("The legacy executables remain available with their original names and arguments.");
    }
}
