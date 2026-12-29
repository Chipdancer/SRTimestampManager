using System.IO;
using System.Threading.Tasks;
using SynthRiderzManager.Content;
using SynthRiderzManager.Core;
using SynthRiderzManager.Core.Models;

namespace SynthRiderzManager.Timestamps
{
#if !UNITY_2021_3_OR_NEWER // Ignore in Unity
    public class TimestampFixerCommand
    {
        static async Task<int> Main(string[] args) => await RunAsync(args);

        public static async Task<int> RunAsync(string[] args)
        {
            if (!SynthPasswordOptions.TryExtract(args, out string[] commandArgs, out string? passwordError))
            {
                ConsoleOutput.WriteErrorLine(passwordError);
                return 2;
            }
            args = commandArgs;

            if (args.Any(IsHelpOption))
            {
                PrintHelp();
                return 0;
            }

            bool fixSongNames = false;
            bool archiveDrafts = false;
            bool purge = false;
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
                else if (arg.Equals("--purge", StringComparison.OrdinalIgnoreCase))
                {
                    purge = true;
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
                return 2;
            }
            args = positional.ToArray();

            var logger = new ConsoleLogHandler
            {
                Verbose = verbose,
            };
            using var installLock = InstallLock.AcquireOrNull(logger);
            if (installLock == null)
            {
                return 1;
            }

            // If we have an override for the synth directory, use that
            if (args.Length > 0)
            {
                var synthDir = ContentRootResolver.Normalize(args[0]);
                logger.InfoLog($"Content Root: '{synthDir}'");
                if (!Directory.Exists(synthDir))
                {
                    logger.ErrorLog($"Override synth dir '{synthDir}' doesn't exist!");
                    return 2;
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
                var downloadManager = new SynthriderzDownloadManager(logger, customFileManager)
                {
                    Purge = purge,
                };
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

            List<ContentFileRecord> contentFiles = customFileManager.db.GetAllContentFilesCopy()
                .Where(file => ContentTypeCatalog.UsesSynthDbTimestamps(file.ContentType))
                .ToList();
            if (contentFiles.Count > 0)
            {
                SynthDbUpdateResult contentResult =
                    customFileManager.UpdateSynthDbContentTimestamps(
                        contentFiles,
                        cancellation.Token);
                logger.DebugLog(
                    contentResult.Success
                        ? "Content timestamp update complete."
                        : "Content timestamp update deferred.");
            }

            var pendingSynthDbUpdates = customFileManager.GetPendingSynthDbUpdates();
            if (pendingSynthDbUpdates.Count > 0)
            {
                logger.DebugLog(
                    $"Applying {Pluralize.Count(pendingSynthDbUpdates.Count, "pending SynthDB update")}...");
                await customFileManager.ApplyPendingSynthDbUpdates(
                    customFileManager.GetCachedApiMapMetadataFromCache(),
                    cancellation.Token);
            }

            await customFileManager.db.Save(reportProgress: false);

            if (fixSongNames)
            {
                logger.DebugLog("Updating SynthDB song names...");
                await customFileManager.FixSynthDBSongNames(
                    customFileManager.GetCachedApiMapMetadataFromCache(),
                    cancellation.Token);
                logger.DebugLog("SynthDB song-name update complete.");
            }

            return 0;
        }

        private static bool IsHelpOption(string arg) =>
            arg.Equals("--help", StringComparison.OrdinalIgnoreCase) ||
            arg.Equals("-h", StringComparison.OrdinalIgnoreCase);

        private static void PrintHelp()
        {
            ConsoleOutput.WriteHelpTitle("srm fix - apply resolved timestamps to local custom songs.");
            Console.WriteLine();
            ConsoleOutput.WriteHelpSection("Usage");
            ConsoleOutput.WriteHelpLine("  srm fix [directory] [options]");
            ConsoleOutput.WriteHelpLine("  srm fix --help | -h");
            Console.WriteLine();
            ConsoleOutput.WriteHelpLine("If no directory is provided, the default Synth Riders custom content directory is used.");
            ConsoleOutput.WriteHelpLine("The tool updates .synth file timestamps and the Synth Riders database.");
            Console.WriteLine();
            ConsoleOutput.WriteHelpSection("Options");
            ConsoleOutput.WriteHelpLine("  --fix-song-names");
            ConsoleOutput.WriteHelpLine("      Repair SynthDB song names from API cache data (or encrypted beatmap");
            ConsoleOutput.WriteHelpLine("      metadata when a password is supplied); report tracks not validated by the API.");
            ConsoleOutput.WriteHelpLine("  --archive-drafts");
            ConsoleOutput.WriteHelpLine("      Move older drafts with a newer published version to OLD_DRAFTS.");
            ConsoleOutput.WriteHelpLine("  --purge");
            ConsoleOutput.WriteHelpLine("      Allow removal of byte-identical duplicate map copies. Without this");
            ConsoleOutput.WriteHelpLine("      flag, duplicates are kept and a notice is logged.");
            ConsoleOutput.WriteHelpLine("  --verbose");
            ConsoleOutput.WriteHelpLine("      Show detailed processing logs.");
            ConsoleOutput.WriteHelpLine("  --synth-password <value> | --synth-password-file <path>");
            ConsoleOutput.WriteHelpLine("      Read encrypted .synth metadata with a runtime-only password. Use one option.");
        }
    }
#endif
}
