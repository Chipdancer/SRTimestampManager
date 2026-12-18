using System.Threading.Tasks;
using SRTimestampLib;

namespace SRTimestampFileGenerator
{
#if !UNITY_2021_3_OR_NEWER // Ignore in Unity
    /// <summary>
    /// Main entry point
    /// </summary>
    public class SRTimestampFileGenerator
    {
        static async Task Main(string[] args) => await RunAsync(args);

        public static async Task RunAsync(string[] args)
        {
            if (args.Any(arg =>
                arg.Equals("--help", StringComparison.OrdinalIgnoreCase) ||
                arg.Equals("-h", StringComparison.OrdinalIgnoreCase) ||
                arg.Equals("/?", StringComparison.OrdinalIgnoreCase)))
            {
                PrintHelp();
                return;
            }

            if (args.Length > 0)
            {
                Console.Error.WriteLine("This tool does not accept arguments.");
                PrintHelp();
                return;
            }

            var logger = new SRLogHandler();
            using var installLock = InstallLock.AcquireOrNull(logger);
            if (installLock == null)
            {
                return;
            }

            var customFileManager = new CustomFileManager(logger);
            using var cancellation = ConsoleCancellationScope.Create();

            await customFileManager.Initialize(cancellation.Token);
            customFileManager.RefreshLocalMapTimestampMapping();
        }

        private static void PrintHelp()
        {
            Console.WriteLine("srm gen - generate sr_timestamp_mapping.json from local custom songs.");
            Console.WriteLine();
            Console.WriteLine("Usage: srm gen");
            Console.WriteLine("       SRTimestampFileGen   # legacy alias");
            Console.WriteLine("       srm gen --help | -h | /?");
            Console.WriteLine();
            Console.WriteLine("Reads timestamps from the default Synth Riders custom content directory.");
            Console.WriteLine("Writes sr_timestamp_mapping.json to the current working directory.");
        }
    }
#endif
}
