using SRTimestampLib;
using SRTimestampLib.Models;

namespace SynthRiderzManager;

internal static class ReportCommand
{
    internal static async Task<int> RunAsync(string[] args)
    {
        if (args.Length == 0 || args.Any(IsHelpOption))
        {
            PrintHelp();
            return 0;
        }

        string rawKey = args.Length >= 2 && !args[0].Contains(':')
            ? $"{args[0]}:{args[1]}"
            : args[0];
        if (!DownloadPolicy.TryParseContentKey(rawKey, out ContentType type, out int id))
        {
            Console.Error.WriteLine("Report needs a content key such as map:342.");
            return 2;
        }

        var logger = new SRLogHandler
        {
            Verbose = false
        };
        var database = new LocalDatabase(logger);
        await database.LoadExisting();

        string contentKey = DownloadPolicy.FormatContentKey(type, id);
        Console.WriteLine(contentKey);
        WriteLocalFiles(database, type, id);

        List<VoteIdentity> identities = database.GetVoteIdentitiesCopy(contentKey);
        List<VoteHistoryBucket> history = database.GetVoteHistoryCopy(contentKey);
        if (identities.Count == 0)
        {
            Console.WriteLine("  no cached vote history");
            return 0;
        }

        VoteIdentity current = identities.FirstOrDefault(entry => entry.IsCurrent) ??
            identities[0];
        Console.WriteLine($"  site version: {current.SiteVersion}");
        if (!string.IsNullOrWhiteSpace(current.SiteHash))
        {
            Console.WriteLine($"  site hash:    {current.SiteHash}");
        }

        VoteHistoryBucket? latest = history.LastOrDefault(entry =>
            entry.VoteIdentityId == current.VoteIdentityId);
        if (latest != null)
        {
            Console.WriteLine(
                $"  votes: {latest.UpvoteCount} up / {latest.DownvoteCount} down " +
                $"(diff {latest.VoteDiff}, downloads {latest.DownloadCount})");
        }
        if (history.Count > 0)
        {
            Console.WriteLine(
                $"  history: {history[0].BucketStartUtc:yyyy-MM-dd} through " +
                $"{history[^1].BucketStartUtc:yyyy-MM-dd}");
            Console.WriteLine("  buckets:");
            foreach (VoteHistoryBucket bucket in history)
            {
                string rating = bucket.Rating.HasValue
                    ? $" rating {bucket.Rating.Value:0.##}"
                    : "";
                Console.WriteLine(
                    $"    {bucket.BucketStartUtc:yyyy-MM-dd}  " +
                    $"up {bucket.UpvoteCount}  down {bucket.DownvoteCount}  " +
                    $"diff {bucket.VoteDiff}  downloads {bucket.DownloadCount}{rating}");
            }
        }
        return 0;
    }

    private static void WriteLocalFiles(
        LocalDatabase database,
        ContentType type,
        int id)
    {
        if (type != ContentType.Map)
        {
            return;
        }

        List<MapZMetadata> maps = database.GetLocalMapsByIdCopy(id);
        Console.WriteLine("  local files:");
        if (maps.Count == 0)
        {
            Console.WriteLine("    none");
            return;
        }

        for (int index = 0; index < maps.Count; index++)
        {
            string status = File.Exists(maps[index].FilePath) ? "installed" : "missing";
            string primary = index == 0 ? "primary" : "       ";
            Console.WriteLine($"    {status,-9} {primary}  {maps[index].FilePath}");
        }
    }

    private static bool IsHelpOption(string arg) =>
        arg.Equals("--help", StringComparison.OrdinalIgnoreCase) ||
        arg.Equals("-h", StringComparison.OrdinalIgnoreCase) ||
        arg.Equals("/?", StringComparison.OrdinalIgnoreCase);

    private static void PrintHelp()
    {
        Console.WriteLine("Usage: srm report <content-key>");
        Console.WriteLine("       srm report <type> <id>");
        Console.WriteLine();
        Console.WriteLine("Shows cached site versions, vote history buckets, and local map files.");
        Console.WriteLine("Examples:");
        Console.WriteLine("  srm report map:342");
        Console.WriteLine("  srm report stage 17");
        Console.WriteLine();
        Console.WriteLine("Vote history is recorded when content metadata is fetched. Map files are");
        Console.WriteLine("read from the local database for the selected content directory.");
    }
}
