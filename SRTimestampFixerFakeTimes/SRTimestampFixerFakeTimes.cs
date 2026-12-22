using System.IO;
using System.Threading.Tasks;
using SRTimestampLib;

namespace SRTimestampFixerFakeTimes
{
#if !UNITY_2021_3_OR_NEWER // Ignore in Unity
    public class SRTimestampFixerFakeTimes
    {
        static async Task Main(string[] args) => await RunAsync(args);

        public static async Task RunAsync(string[] args)
        {
            if (args.Any(IsHelpOption))
            {
                PrintHelp();
                return;
            }

            if (args.Length > 1 || args.Any(arg => arg.StartsWith("-", StringComparison.Ordinal)))
            {
                ConsoleOutput.WriteErrorLine("Invalid arguments.");
                PrintHelp();
                return;
            }

            var logger = new SRLogHandler();
            using var installLock = InstallLock.AcquireOrNull(logger);
            if (installLock == null)
            {
                return;
            }

            // If we have an override for the synth directory, use that
            if (args.Length > 0)
            {
                var synthDir = args[0];
                Debug.Log($"Content root: '{synthDir}'");
                synthDir = ContentRootResolver.Normalize(synthDir);
                if (!Directory.Exists(synthDir))
                {
                    Debug.LogError($"Override synth dir '{synthDir}' doesn't exist!");
                    return;
                }

                FileUtils.OverrideSynthCustomContentDir = ContentRootResolver.Resolve(synthDir);
            }

            var customFileManager = new CustomFileManager(logger);
            using var cancellation = ConsoleCancellationScope.Create();

            // Initialize
            await customFileManager.Initialize(cancellation.Token);

            // Alternative, apply timestamps based on ids
            logger.DebugLog("Using map IDs as fake timestamps for ordering");
            customFileManager.ApplyTimestampsFromIds(cancellation.Token);

            await customFileManager.UpdateSynthDBTimestamps(cancellationToken: cancellation.Token);
        }

        private static bool IsHelpOption(string arg) =>
            arg.Equals("--help", StringComparison.OrdinalIgnoreCase) ||
            arg.Equals("-h", StringComparison.OrdinalIgnoreCase);

        private static void PrintHelp()
        {
            ConsoleOutput.WriteHelpTitle("srm fake-times (legacy) - set ordered fake timestamps from beatmap IDs.");
            Console.WriteLine();
            ConsoleOutput.WriteHelpSection("Usage");
            ConsoleOutput.WriteHelpLine("  srm fake-times [SynthRidersUC-directory]");
            ConsoleOutput.WriteHelpLine("  srm fake-times --help | -h");
            Console.WriteLine();
            ConsoleOutput.WriteHelpLine("If no directory is provided, the default Synth Riders custom content directory is used.");
            ConsoleOutput.WriteHelpLine("This legacy workaround skips songs whose filename starts with DRAFT.");
        }
    }
#endif
}
