using System.IO;
using System.Threading.Tasks;
using SynthRiderzManager.Content;
using SynthRiderzManager.Core;

namespace SynthRiderzManager.Timestamps
{
#if !UNITY_2021_3_OR_NEWER // Ignore in Unity
    public class TimestampFixerCommand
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

            bool fixSongNames = false;
            bool archiveDrafts = false;
            bool verbose = false;
            var positional = new List<string>();
            var errors = new CliArgumentErrors();
            foreach (string arg in args)
            {
                if (arg.Equals("--fix-song-names", StringComparison.OrdinalIgnoreCase))
                {
                    fixSongNames = true;
                }
                else if (arg.Equals("--archive-drafts", StringComparison.OrdinalIgnoreCase))
                {
                    archiveDrafts = true;
                }
                else if (arg.Equals("--verbose", StringComparison.OrdinalIgnoreCase))
                {
                    verbose = true;
                }
                else if (arg.StartsWith("-", StringComparison.Ordinal))
                {
                    errors.UnknownOption(arg);
                }
                else
                {
                    positional.Add(arg);
                }
            }

            if (positional.Count > 1)
            {
                foreach (string extra in positional.Skip(1))
                {
                    errors.Unexpected(extra);
                }
            }

            if (errors.HasErrors)
            {
                ConsoleOutput.WriteErrorLine("Invalid arguments.");
                errors.WriteToStderr();
                PrintHelp();
                return;
            }
            args = positional.ToArray();

            var logger = new ConsoleLogHandler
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
            await customFileManager.ApplyResolvedTimestamps(cancellation.Token);

            if (archiveDrafts)
            {
                logger.DebugLog("Archiving draft maps that have a published version...");
                var downloadManager = new SynthriderzDownloadManager(logger, customFileManager);
                await downloadManager.ArchiveDraftsWithPublishedVersions(cancellation.Token);
                int removedIdenticalCopies = await downloadManager.RemoveIdenticalMapCopies();
                if (removedIdenticalCopies > 0)
                {
                    logger.DebugLog(
                        $"Removed {Pluralize.Count(removedIdenticalCopies, "identical duplicate map copy", "identical duplicate map copies")}.");
                }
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
            ConsoleOutput.WriteHelpTitle("srm fix - apply resolved timestamps to local custom songs.");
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
            ConsoleOutput.WriteHelpLine("to OLD_DRAFTS and removes byte-identical duplicate map copies. A newer draft");
            ConsoleOutput.WriteHelpLine("stays active with its published version.");
            ConsoleOutput.WriteHelpLine("--verbose shows detailed processing logs.");
        }
    }
#endif
}
