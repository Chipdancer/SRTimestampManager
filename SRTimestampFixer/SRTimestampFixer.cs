using System.IO;
using System.Threading.Tasks;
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
                Console.Error.WriteLine(passwordError);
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
            args = args
                .Where(arg => !arg.Equals("--fix-song-names", StringComparison.OrdinalIgnoreCase))
                .ToArray();

            if (args.Length > 1 || args.Any(arg => arg.StartsWith("-", StringComparison.Ordinal)))
            {
                Console.Error.WriteLine("Invalid arguments.");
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

            logger.DebugLog($"{localMappings.MapTimestamps.Count} mappings found");

            // Apply saved timestamp values to all local files
            await customFileManager.ApplyLocalMappings(localMappings, cancellation.Token);

            // Update the actual SR database as well, for faster game import (and ensured accuracy)
            await customFileManager.UpdateSynthDBTimestamps(cancellationToken: cancellation.Token);

            if (fixSongNames)
            {
                await customFileManager.FixSynthDBSongNames(
                    customFileManager.GetCachedApiMapMetadataFromCache(),
                    cancellation.Token);
            }
        }

        private static bool IsHelpOption(string arg) =>
            arg.Equals("--help", StringComparison.OrdinalIgnoreCase) ||
            arg.Equals("-h", StringComparison.OrdinalIgnoreCase);

        private static void PrintHelp()
        {
            Console.WriteLine("srm fix - apply saved timestamp corrections to local custom songs.");
            Console.WriteLine();
            Console.WriteLine("Usage: srm fix [SynthRidersUC-directory] [--fix-song-names] [--synth-password <value>|--synth-password-file <path>]");
            Console.WriteLine("       srm fix --help | -h");
            Console.WriteLine();
            Console.WriteLine("If no directory is provided, the default Synth Riders custom content directory is used.");
            Console.WriteLine("The tool updates .synth file timestamps and the Synth Riders database.");
            Console.WriteLine("--fix-song-names repairs SynthDB song names from API cache data (or from");
            Console.WriteLine("encrypted beatmap metadata when a password is supplied) and reports tracks");
            Console.WriteLine("that could not be validated against the API.");
        }
    }
#endif
}
