using SRCustomLib;
using SRTimestampLib;
using SRTimestampLib.Models;

namespace SynthRiderzManager;

internal static class ReportCommand
{
    internal static Task<int> RunAsync(string[] args) => RunAsync(args, mapperSource: null);

    internal static async Task<int> RunAsync(string[] args, ContentApiSource? mapperSource)
    {
        if (args.Length == 0)
        {
            PrintHelp();
            return 0;
        }

        if (args[0].Equals("mapper", StringComparison.OrdinalIgnoreCase))
        {
            return await RunMapperReportAsync(args.Skip(1).ToArray(), mapperSource);
        }

        if (args[0].Equals("summary", StringComparison.OrdinalIgnoreCase) ||
            args[0].Equals("availability", StringComparison.OrdinalIgnoreCase))
        {
            return await RunSummaryReportAsync(args.Skip(1).ToArray());
        }

        if (args.Any(IsHelpOption))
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
        ContentTombstone? tombstone = database.GetContentTombstone(type, id);
        if (tombstone != null)
        {
            Console.WriteLine(
                $"  removed:     {tombstone.RemovedAtUtc:yyyy-MM-dd HH:mm:ss} UTC " +
                $"({(tombstone.DoNotCheck ? "do not check" : "recheck allowed")})");
        }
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

    private static async Task<int> RunSummaryReportAsync(string[] args)
    {
        if (args.Any(IsHelpOption))
        {
            PrintSummaryHelp();
            return 0;
        }

        bool refresh = false;
        string? synthDir = null;
        foreach (string arg in args)
        {
            if (arg.Equals("--force", StringComparison.OrdinalIgnoreCase) ||
                arg.Equals("--refresh", StringComparison.OrdinalIgnoreCase))
            {
                refresh = true;
                continue;
            }
            if (arg.StartsWith("-", StringComparison.Ordinal) || synthDir != null)
            {
                Console.Error.WriteLine("Invalid arguments.");
                PrintSummaryHelp();
                return 2;
            }
            synthDir = arg;
        }

        if (synthDir != null)
        {
            if (!Directory.Exists(synthDir))
            {
                Console.Error.WriteLine($"Directory '{synthDir}' doesn't exist.");
                return 2;
            }
            FileUtils.OverrideSynthCustomContentDir = Path.GetFullPath(synthDir);
        }

        var logger = new SRLogHandler
        {
            Verbose = false
        };
        var database = new LocalDatabase(logger);
        await database.LoadExisting();

        if (refresh)
        {
            var customFileManager = new CustomFileManager(logger);
            var downloadManager = new DownloadManagerZ(logger, customFileManager);
            int[] mapIds = MapAvailabilityReport.GetCurrentMapIds(FileUtils.CustomSongsPath)
                .Concat(database.GetLocalMapsCopy()
                    .Where(map => map.id > 0)
                    .Select(map => map.id))
                .Concat(customFileManager.GetDraftTrackMapIds())
                .Distinct()
                .ToArray();
            Dictionary<int, bool?> availability =
                await downloadManager.GetMapAvailability(mapIds);
            bool changed = false;
            foreach (var entry in availability)
            {
                if (entry.Value == null)
                {
                    continue;
                }

                changed |= database.SetApiMapAvailability(entry.Key, entry.Value.Value);
                if (!entry.Value.Value)
                {
                    changed |= database.MarkContentRemoved(
                        ContentType.Map,
                        entry.Key,
                        DateTime.UtcNow);
                    foreach (var localMap in database.GetLocalMapsByIdCopy(entry.Key))
                    {
                        changed |= database.SetApiMapStatus(
                            localMap.FilePath,
                            published: false,
                            beatSaberConvert: false,
                            automapper: false);
                    }
                }
            }
            if (changed && !await database.Save())
            {
                Console.Error.WriteLine("Failed to save refreshed availability cache.");
                return 1;
            }
            Console.WriteLine($"Checked SynthRiderz availability for {mapIds.Length} map ID(s).");
            Console.WriteLine();
        }

        MapAvailabilityReport report;
        try
        {
            report = MapAvailabilityReport.Scan(FileUtils.CustomSongsPath, database);
        }
        catch (DirectoryNotFoundException)
        {
            Console.Error.WriteLine(
                $"Custom songs directory not found: {FileUtils.CustomSongsPath}");
            return 1;
        }

        Console.WriteLine($"Scanned {report.ScannedFiles} current beatmap(s).");
        Console.WriteLine();
        Console.WriteLine(
            $"Beatmaps no longer available on the site: {report.Removed.Count}");
        WriteAvailabilityEntries(report.Removed, includeId: true);
        Console.WriteLine();
        Console.WriteLine($"Unpublished beatmaps: {report.Unpublished.Count}");
        WriteAvailabilityEntries(report.Unpublished, includeId: true);
        Console.WriteLine();
        Console.WriteLine(
            $"Unconfirmed previously published beatmaps: {report.Unconfirmed.Count}");
        WriteAvailabilityEntries(report.Unconfirmed, includeId: true);
        Console.WriteLine();
        Console.WriteLine(
            $"Availability not checked: {report.Unknown.Count}");
        WriteAvailabilityEntries(report.Unknown, includeId: true);
        Console.WriteLine();
        Console.WriteLine(
            $"Unpublished draft beatmaps: {report.UnpublishedDrafts.Count}");
        WriteAvailabilityEntries(report.UnpublishedDrafts, includeId: true);
        Console.WriteLine();
        Console.WriteLine(
            $"Draft beatmaps with a published version (archive): {report.DraftsWithPublishedVersion.Count}");
        WriteAvailabilityEntries(report.DraftsWithPublishedVersion, includeId: true);
        Console.WriteLine();
        Console.WriteLine($"Private drafts (no Z properties): {report.PrivateDrafts.Count}");
        WriteAvailabilityEntries(report.PrivateDrafts, includeId: false);
        Console.WriteLine();
        Console.WriteLine(
            $"Beatmaps never available on the site (not Z): {report.NeverOnSite.Count}");
        WriteAvailabilityEntries(report.NeverOnSite, includeId: false);
        return 0;
    }

    private static void WriteAvailabilityEntries(
        List<MapAvailabilityEntry> entries,
        bool includeId)
    {
        if (entries.Count == 0)
        {
            Console.WriteLine("  none");
            return;
        }

        foreach (MapAvailabilityEntry entry in entries)
        {
            string prefix = includeId
                ? $"ID {entry.SiteId?.ToString() ?? "?"}: "
                : "";
            Console.WriteLine($"  {prefix}{entry.FilePath}");
        }
    }

    private static async Task<int> RunMapperReportAsync(
        string[] args,
        ContentApiSource? mapperSource)
    {
        if (args.Any(IsHelpOption))
        {
            PrintMapperHelp();
            return 0;
        }

        var logger = new SRLogHandler
        {
            Verbose = false
        };
        var database = new LocalDatabase(logger);
        await database.LoadExisting();

        bool refresh = args.Any(arg =>
            arg.Equals("--refresh", StringComparison.OrdinalIgnoreCase));
        string? selector = args.FirstOrDefault(arg =>
            !arg.StartsWith("-", StringComparison.Ordinal));
        if (refresh)
        {
            int refreshed = await MapperCacheSync.RefreshAsync(
                logger,
                database,
                mapperSource);
            if (refreshed < 0)
            {
                Console.Error.WriteLine("Failed to refresh the mapper cache.");
                return 1;
            }
            Console.WriteLine($"Refreshed {refreshed} mapper record(s).");
            if (selector == null)
            {
                return 0;
            }
        }

        if (selector == null)
        {
            List<MapperSnapshot> snapshots = database.GetMapperSnapshotsCopy();
            if (snapshots.Count == 0)
            {
                Console.WriteLine("No cached mapper history.");
                return 0;
            }
            Console.WriteLine("Cached mappers");
            foreach (MapperSnapshot snapshot in snapshots)
            {
                string flags = snapshot.IsCurated ? "star" : "";
                if (snapshot.IsHot)
                {
                    flags = flags.Length == 0 ? "hot" : flags + ", hot";
                }
                Console.WriteLine(
                    $"  {snapshot.Username ?? "unknown"} (user {snapshot.UserId})  " +
                    $"beatmaps {snapshot.BeatmapCount}  rating " +
                    $"{(snapshot.Rating.HasValue ? snapshot.Rating.Value.ToString("0.##") : "?")}  " +
                    $"flags {(flags.Length == 0 ? "none" : flags)}");
            }
            return 0;
        }

        MapperSnapshot? current = int.TryParse(selector, out int userId)
            ? database.GetMapperSnapshotByUserId(userId)
            : database.GetMapperSnapshotByUsername(selector);
        if (current == null)
        {
            Console.WriteLine($"No cached mapper history for {selector}.");
            return 0;
        }

        Console.WriteLine($"{current.Username ?? "unknown"} (user {current.UserId})");
        Console.WriteLine($"  mapper id:  {current.MapperId}");
        Console.WriteLine($"  beatmaps:   {current.BeatmapCount}");
        Console.WriteLine($"  rating:     {(current.Rating.HasValue ? current.Rating.Value.ToString("0.##") : "?")}");
        Console.WriteLine($"  score:      {current.Score ?? "?"}");
        Console.WriteLine($"  votes:      {current.UpvoteCount} up / {current.DownvoteCount} down (diff {current.VoteDiff})");
        Console.WriteLine($"  downloads:  {current.DownloadCount}");
        Console.WriteLine($"  star:       {(current.IsCurated ? "yes" : "no")}");
        Console.WriteLine($"  hot:        {(current.IsHot ? "yes" : "no")}");
        List<MapperSnapshot> history = database.GetMapperHistoryCopy(current.UserId);
        if (history.Count > 0)
        {
            Console.WriteLine(
                $"  history:    {history[0].BucketStartUtc:yyyy-MM-dd} through " +
                $"{history[^1].BucketStartUtc:yyyy-MM-dd}");
            Console.WriteLine("  buckets:");
            foreach (MapperSnapshot bucket in history)
            {
                Console.WriteLine(
                    $"    {bucket.BucketStartUtc:yyyy-MM-dd}  beatmaps {bucket.BeatmapCount}  " +
                    $"rating {(bucket.Rating.HasValue ? bucket.Rating.Value.ToString("0.##") : "?")}  " +
                    $"star {(bucket.IsCurated ? "yes" : "no")}  hot {(bucket.IsHot ? "yes" : "no")}");
            }
        }
        return 0;
    }

    private static void WriteLocalFiles(
        LocalDatabase database,
        ContentType type,
        int id)
    {
        if (type == ContentType.Map)
        {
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
            return;
        }

        List<ContentFileRecord> files = database.GetContentFilesCopy(type, id);
        Console.WriteLine("  local files:");
        if (files.Count == 0)
        {
            Console.WriteLine("    none");
            return;
        }

        foreach (ContentFileRecord file in files)
        {
            string status = File.Exists(file.FilePath) ? file.Status : "missing";
            string primary = file.IsPrimary ? "primary" : "       ";
            Console.WriteLine($"    {status,-9} {primary}  {file.FilePath}");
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
        Console.WriteLine();
        Console.WriteLine("Vote history is recorded when content metadata is fetched. Map files are");
        Console.WriteLine("read from the local database for the selected content directory.");
        Console.WriteLine();
        Console.WriteLine("Examples:");
        Console.WriteLine("  srm report map:342");
        Console.WriteLine("  srm report stage:17");
        Console.WriteLine("  srm report summary");
        Console.WriteLine("  srm report mapper --refresh");
        Console.WriteLine();
        Console.WriteLine("Summary reports:");
        Console.WriteLine("  srm report summary [--force] [directory]");
        Console.WriteLine("  srm report availability [--force] [directory]");
        Console.WriteLine();
        Console.WriteLine("Mapper reports:");
        Console.WriteLine("  srm report mapper [--refresh]");
        Console.WriteLine("  srm report mapper <username|user-id>");
    }

    private static void PrintSummaryHelp()
    {
        Console.WriteLine("Usage: srm report summary [--force] [SynthRidersUC-directory]");
        Console.WriteLine("       srm report availability [--force] [SynthRidersUC-directory]");
        Console.WriteLine();
        Console.WriteLine("Scans the current CustomSongs folder and reports separately:");
        Console.WriteLine("  - maps no longer available on the site");
        Console.WriteLine("  - unpublished beatmaps");
        Console.WriteLine("  - unconfirmed previously published beatmaps");
        Console.WriteLine("  - maps whose availability has not been checked");
        Console.WriteLine("  - unpublished draft beatmaps");
        Console.WriteLine("  - drafts with a published version (archive)");
        Console.WriteLine("  - private drafts with no Z properties");
        Console.WriteLine("  - maps that were never available on the site");
        Console.WriteLine();
        Console.WriteLine("Without --force, uses cached availability and removed tombstones and does not");
        Console.WriteLine("make network requests. --force rechecks every current map ID and updates the cache.");
        Console.WriteLine("The database is read from the selected content directory.");
    }

    private static void PrintMapperHelp()
    {
        Console.WriteLine("Usage: srm report mapper [--refresh]");
        Console.WriteLine("       srm report mapper <username|user-id>");
        Console.WriteLine();
        Console.WriteLine("--refresh fetches /api/beatmappers and updates the shared mapper cache.");
        Console.WriteLine("Without a selector, lists the current cached mapper snapshot for each user.");
    }
}
