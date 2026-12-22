using System.IO;
using System.Threading.Tasks;
using SRCustomLib;
using SRTimestampLib;

namespace SRTimestampFixer
{
#if !UNITY_2021_3_OR_NEWER // Ignore in Unity
    public class SRTimestampFixer
    {
        static async Task Main(string[] args) => await RunAsync(args);

        public static async Task RunAsync(string[] args)
        {
            if (!SynthPasswordOptions.TryExtract(args, out string[] commandArgs, out string? passwordError))
            {
                ConsoleOutput.WriteErrorLine(passwordError);
                return;
            }
            args = commandArgs;

            if (args.Any(IsHelpOption))
            {
                PrintHelp();
                return;
            }

            bool fixSongNames = args.Any(arg =>
                arg.Equals("--fix-song-names", StringComparison.OrdinalIgnoreCase));
            bool archiveDrafts = args.Any(arg =>
                arg.Equals("--archive-drafts", StringComparison.OrdinalIgnoreCase));
            bool verbose = args.Any(arg =>
                arg.Equals("--verbose", StringComparison.OrdinalIgnoreCase));
            args = args
                .Where(arg =>
                    !arg.Equals("--fix-song-names", StringComparison.OrdinalIgnoreCase) &&
                    !arg.Equals("--archive-drafts", StringComparison.OrdinalIgnoreCase) &&
                    !arg.Equals("--verbose", StringComparison.OrdinalIgnoreCase))
                .ToArray();

            if (args.Length > 1 || args.Any(arg => arg.StartsWith("-", StringComparison.Ordinal)))
            {
                ConsoleOutput.WriteErrorLine("Invalid arguments.");
                PrintHelp();
                return;
            }

            var logger = new SRLogHandler
            {
                Verbose = verbose,
            };
            using var installLock = InstallLock.AcquireOrNull(logger);
            if (installLock == null)
            {
                return;
            }

            // If we have an override for the synth directory, use that
            if (args.Length > 0)
            {
                var synthDir = ContentRootResolver.Normalize(args[0]);
                Debug.Log($"Content root: '{synthDir}'");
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
            var localMappings = await customFileManager.GetLocalTimestampMappings();

            logger.DebugLog($"Loaded {localMappings.MapTimestamps.Count} saved timestamp mappings.");

            // Apply saved timestamp values to all local files
            await customFileManager.ApplyLocalMappings(localMappings, cancellation.Token);

            if (archiveDrafts)
            {
                logger.DebugLog("Archiving draft maps that have a published version...");
                var downloadManager = new DownloadManagerZ(logger, customFileManager);
                await downloadManager.ArchiveDraftsWithPublishedVersions(cancellation.Token);
                logger.DebugLog("Draft archive pass complete.");
            }

            // Update the actual SR database as well, for faster game import (and ensured accuracy)
            logger.DebugLog("Updating SynthDB timestamps...");
            await customFileManager.UpdateSynthDBTimestamps(cancellationToken: cancellation.Token);
            logger.DebugLog("SynthDB timestamp update complete.");

            if (fixSongNames)
            {
                logger.DebugLog("Updating SynthDB song names...");
                await customFileManager.FixSynthDBSongNames(
                    customFileManager.GetCachedApiMapMetadataFromCache(),
                    cancellation.Token);
                logger.DebugLog("SynthDB song-name update complete.");
            }
        }

        private static bool IsHelpOption(string arg) =>
            arg.Equals("--help", StringComparison.OrdinalIgnoreCase) ||
            arg.Equals("-h", StringComparison.OrdinalIgnoreCase);

        private static void PrintHelp()
        {
            ConsoleOutput.WriteHelpTitle("srm fix - apply saved timestamp corrections to local custom songs.");
            Console.WriteLine();
            ConsoleOutput.WriteHelpSection("Usage");
            ConsoleOutput.WriteHelpLine("  srm fix [SynthRidersUC-directory] [--fix-song-names] [--archive-drafts] [--verbose] [--synth-password <value>|--synth-password-file <path>]");
            ConsoleOutput.WriteHelpLine("  srm fix --help | -h");
            Console.WriteLine();
            ConsoleOutput.WriteHelpLine("If no directory is provided, the default Synth Riders custom content directory is used.");
            ConsoleOutput.WriteHelpLine("The tool updates .synth file timestamps and the Synth Riders database.");
            ConsoleOutput.WriteHelpLine("--fix-song-names repairs SynthDB song names from API cache data (or from");
            ConsoleOutput.WriteHelpLine("encrypted beatmap metadata when a password is supplied) and reports tracks");
            ConsoleOutput.WriteHelpLine("that could not be validated against the API.");
            ConsoleOutput.WriteHelpLine("--archive-drafts moves older draft maps that have a newer published version");
            ConsoleOutput.WriteHelpLine("to OLD_DRAFTS. A newer draft stays active with its published version.");
            ConsoleOutput.WriteHelpLine("--verbose shows detailed processing logs.");
        }
    }
#endif
}
