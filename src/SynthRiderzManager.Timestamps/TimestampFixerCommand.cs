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
            bool verbose = ConsoleLogHandler.VerboseMode;
            bool dryRun = false;
            var types = new List<ContentType>();
            var positional = new List<string>();
            var errors = new CliArgumentErrors();
            for (int i = 0; i < args.Length; i++)
            {
                string arg = args[i];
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
                else if (arg.Equals("--dry-run", StringComparison.OrdinalIgnoreCase))
                {
                    dryRun = true;
                }
                else if (arg.Equals("--type", StringComparison.OrdinalIgnoreCase))
                {
                    if (i + 1 >= args.Length)
                    {
                        errors.MissingValue("--type", "<types>");
                        continue;
                    }
                    string value = args[++i];
                    if (!TryParseContentTypes(value, types))
                    {
                        errors.InvalidValue(value, "--type", "<types>");
                    }
                }
                else if (arg.StartsWith("--type=", StringComparison.OrdinalIgnoreCase))
                {
                    string value = arg["--type=".Length..];
                    if (!TryParseContentTypes(value, types))
                    {
                        errors.InvalidValue(value, "--type", "<types>");
                    }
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

            bool typesSpecified = types.Count > 0;
            bool includeMaps = !typesSpecified || types.Contains(ContentType.Map);
            if (typesSpecified && !includeMaps)
            {
                if (fixSongNames)
                {
                    errors.Incompatible(
                        "--fix-song-names",
                        "--type",
                        "beatmap must be selected");
                }
                if (archiveDrafts)
                {
                    errors.Incompatible(
                        "--archive-drafts",
                        "--type",
                        "beatmap must be selected");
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

            var customFileManager = new CustomFileManager(logger)
            {
                DryRun = dryRun,
            };
            using var cancellation = ConsoleCancellationScope.Create();
            if (dryRun)
            {
                ConsoleOutput.WriteLogLine(
                    "Dry run: no files or databases will be written.");
            }

            var contentTypes = types
                .Where(type => type != ContentType.Map)
                .ToHashSet();

            // Initialize
            if (includeMaps)
            {
                if (dryRun)
                {
                    await customFileManager.db.LoadExisting();
                }
                else
                {
                    await customFileManager.Initialize(cancellation.Token);
                }
                await customFileManager.ApplyResolvedTimestamps(cancellation.Token);
            }
            else
            {
                await customFileManager.db.LoadExisting();
            }

            if (archiveDrafts && includeMaps)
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
            if (includeMaps)
            {
                if (dryRun)
                {
                    int plannedMapRows = customFileManager.db.GetLocalMapsCopy()
                        .Count(map => map.Timestamp?.DesiredTimestampUtc != null);
                    ConsoleOutput.WriteLogLine(
                        $"Dry run: SynthDB timestamp rows for {plannedMapRows} local beatmaps would be updated.");
                }
                else
                {
                    logger.DebugLog("Updating SynthDB timestamps...");
                    await customFileManager.UpdateSynthDBTimestamps(cancellationToken: cancellation.Token);
                    logger.DebugLog("SynthDB timestamp update complete.");
                }
            }

            List<ContentFileRecord> contentFiles = customFileManager.db.GetAllContentFilesCopy()
                .Where(file => !typesSpecified || contentTypes.Contains(file.ContentType))
                .ToList();
            if (contentFiles.Count > 0)
            {
                int contentFilesUpdated =
                    customFileManager.ApplyResolvedContentTimestamps(
                        contentFiles,
                        cancellation.Token);
                if (dryRun)
                {
                    ConsoleOutput.WriteLogLine(
                        $"Dry run: {contentFilesUpdated} of {contentFiles.Count} " +
                        $"content files would be updated.");
                }
                else if (contentFilesUpdated > 0)
                {
                    logger.DebugLog(
                        $"Content timestamp update complete: " +
                        $"{Pluralize.Count(contentFilesUpdated, "file")} updated.");
                }

                if (dryRun)
                {
                    int plannedContentRows = contentFiles.Count(file =>
                        ContentTypeCatalog.UsesSynthDbTimestamps(file.ContentType) &&
                        file.Timestamp?.DesiredTimestampUtc.HasValue == true &&
                        File.Exists(file.FilePath));
                    ConsoleOutput.WriteLogLine(
                        $"Dry run: SynthDB timestamp rows for {plannedContentRows} " +
                        $"content files would be updated.");
                }
                else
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
            }

            var pendingSynthDbUpdates = customFileManager.GetPendingSynthDbUpdates()
                .Where(update => !typesSpecified || types.Contains(update.ContentType))
                .ToList();
            if (pendingSynthDbUpdates.Count > 0)
            {
                if (dryRun)
                {
                    ConsoleOutput.WriteLogLine(
                        $"Dry run: {pendingSynthDbUpdates.Count} pending SynthDB updates " +
                        $"would be applied.");
                }
                else
                {
                    logger.DebugLog(
                        $"Applying {Pluralize.Count(pendingSynthDbUpdates.Count, "pending SynthDB update")}...");
                    await customFileManager.ApplyPendingSynthDbUpdates(
                        customFileManager.GetCachedApiMapMetadataFromCache(),
                        cancellation.Token,
                        contentTypes: typesSpecified ? types : null);
                }
            }

            if (!dryRun)
            {
                await customFileManager.db.Save(reportProgress: false);
            }

            if (fixSongNames && includeMaps)
            {
                if (dryRun)
                {
                    ConsoleOutput.WriteLogLine(
                        "Dry run: SynthDB song names would be repaired.");
                }
                else
                {
                    logger.DebugLog("Updating SynthDB song names...");
                    await customFileManager.FixSynthDBSongNames(
                        customFileManager.GetCachedApiMapMetadataFromCache(),
                        cancellation.Token);
                    logger.DebugLog("SynthDB song-name update complete.");
                }
            }

            if (dryRun)
            {
                ConsoleOutput.WriteLogLine("Dry run complete: no changes were written.");
            }

            return 0;
        }

        private static bool IsHelpOption(string arg) =>
            arg.Equals("--help", StringComparison.OrdinalIgnoreCase) ||
            arg.Equals("-h", StringComparison.OrdinalIgnoreCase);

        private static bool TryParseContentTypes(string value, List<ContentType> types)
        {
            string[] tokens = value.Split(
                new[] { ',', ';' },
                StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (tokens.Length == 0)
            {
                return false;
            }

            foreach (string token in tokens)
            {
                if (!DownloadPolicy.TryParseContentType(token, out ContentType contentType))
                {
                    return false;
                }
                if (!types.Contains(contentType))
                {
                    types.Add(contentType);
                }
            }
            return true;
        }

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
            ConsoleOutput.WriteHelpLine("  --type <types>");
            ConsoleOutput.WriteHelpLine("      Limit the fix to one or more content types: beatmap, stage, avatar,");
            ConsoleOutput.WriteHelpLine("      or playlist. Comma-separated values are accepted. Defaults to all.");
            ConsoleOutput.WriteHelpLine("  --fix-song-names");
            ConsoleOutput.WriteHelpLine("      Repair SynthDB song names from API cache data (or encrypted beatmap");
            ConsoleOutput.WriteHelpLine("      metadata when a password is supplied); report tracks not validated by the API.");
            ConsoleOutput.WriteHelpLine("  --archive-drafts");
            ConsoleOutput.WriteHelpLine("      Move older drafts with a newer published version to OLD_DRAFTS.");
            ConsoleOutput.WriteHelpLine("  --purge");
            ConsoleOutput.WriteHelpLine("      Allow removal of byte-identical duplicate map copies. Without this");
            ConsoleOutput.WriteHelpLine("      flag, duplicates are kept and a notice is logged.");
            ConsoleOutput.WriteHelpLine("  --dry-run");
            ConsoleOutput.WriteHelpLine("      Show what would change without writing files or databases.");
            ConsoleOutput.WriteHelpLine("  --verbose");
            ConsoleOutput.WriteHelpLine("      Show detailed processing logs.");
            ConsoleOutput.WriteHelpLine("  --debug");
            ConsoleOutput.WriteHelpLine("      Enable verbose logs and append every progress line instead of overwriting it.");
            ConsoleOutput.WriteHelpLine("  --synth-password <value> | --synth-password-file <path>");
            ConsoleOutput.WriteHelpLine("      Read encrypted .synth metadata with a runtime-only password. Use one option.");
        }
    }
#endif
}
