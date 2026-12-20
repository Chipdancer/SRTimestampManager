using SRCustomLib;
using SRTimestampLib;
using SRTimestampLib.Models;

namespace SynthRiderzManager;

internal static class ReportCommand
{
    internal static Task<int> RunAsync(string[] args) => RunAsync(args, mapperSource: null);

    internal static async Task<int> RunAsync(string[] args, ContentApiSource? mapperSource)
    {
        if (!SynthPasswordOptions.TryExtract(args, out string[] commandArgs, out string? passwordError))
        {
            Console.Error.WriteLine(passwordError);
            return 2;
        }
        args = commandArgs;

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
        WriteTimestampStates(database, type, id);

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

    private static void WriteTimestampStates(LocalDatabase database, ContentType type, int id)
    {
        if (type == ContentType.Map)
        {
            foreach (MapZMetadata map in database.GetLocalMapsByIdCopy(id))
            {
                Console.WriteLine($"  file:         {Path.GetFileName(map.FilePath)}");
                ArchiveDestination destination = GetArchiveDestination(map);
                Console.WriteLine(
                    $"  archive:      folder={MapVersionHelper.GetArchiveFolder(map.FilePath)} " +
                    $"destination={destination.Folder} moveOnly={destination.MoveOnly}");
                WriteTimestampState(map.Timestamp);
                WriteArchiveEncryption(map.FilePath);
            }
            WriteMapVersionHistory(database, id);
            return;
        }

        foreach (ContentFileRecord file in database.GetContentFilesCopy(type, id))
        {
            Console.WriteLine($"  file:         {Path.GetFileName(file.FilePath)}");
            WriteTimestampState(file.Timestamp);
        }
    }

    private static ArchiveDestination GetArchiveDestination(MapZMetadata map)
    {
        string folder = MapVersionHelper.GetArchiveFolder(map.FilePath);
        if (string.Equals(folder, ArchiveFolders.OldDrafts, StringComparison.OrdinalIgnoreCase) || map.IsDraft)
        {
            return MapArchiveClassifier.Classify(true, MapArchiveState.Draft);
        }
        if (string.Equals(folder, ArchiveFolders.Removed, StringComparison.OrdinalIgnoreCase))
        {
            return MapArchiveClassifier.Classify(false, MapArchiveState.Removed);
        }
        if (string.Equals(folder, ArchiveFolders.Unpublished, StringComparison.OrdinalIgnoreCase))
        {
            return MapArchiveClassifier.Classify(false, MapArchiveState.Unpublished);
        }
        if (string.Equals(folder, ArchiveFolders.Private, StringComparison.OrdinalIgnoreCase))
        {
            return MapArchiveClassifier.Classify(false, MapArchiveState.NeverOnSite);
        }
        if (string.Equals(folder, ArchiveFolders.OldVersions, StringComparison.OrdinalIgnoreCase))
        {
            return MapArchiveClassifier.Classify(false, MapArchiveState.Superseded);
        }
        if (map.HasApiStatus && !map.Published)
        {
            return MapArchiveClassifier.Classify(false, MapArchiveState.Unpublished);
        }
        return MapArchiveClassifier.Classify(false, MapArchiveState.Active);
    }

    private static void WriteArchiveEncryption(string filePath)
    {
        if (!File.Exists(filePath))
        {
            return;
        }

        try
        {
            SynthArchiveInfo archive = SynthArchiveReader.Read(filePath);
            List<SynthArchiveEntryInfo> encrypted = archive.Entries
                .Where(entry => entry.Encrypted)
                .ToList();
            if (encrypted.Count == 0)
            {
                return;
            }

            string methods = string.Join(
                ", ",
                encrypted
                    .Select(entry => entry.EncryptionMethod ?? "unknown")
                    .Distinct(StringComparer.OrdinalIgnoreCase));
            Console.WriteLine(
                $"  archive enc:  entries={encrypted.Count} methods={methods} " +
                $"password={archive.PasswordSupplied}");
        }
        catch (Exception e) when (e is IOException || e is InvalidDataException)
        {
            Console.WriteLine($"  archive enc:  unreadable ({e.GetType().Name})");
        }
    }

    private static void WriteMapVersionHistory(LocalDatabase database, int mapId)
    {
        string contentKey = DownloadPolicy.FormatContentKey(ContentType.Map, mapId);
        List<MapVersionRecord> versions = database.GetMapVersions(contentKey)
            .OrderBy(version => version.FirstSeenAtUtc)
            .ToList();
        if (versions.Count == 0)
        {
            return;
        }

        Console.WriteLine("  version history:");
        foreach (MapVersionRecord version in versions)
        {
            Console.WriteLine(
                $"    {Path.GetFileName(version.FileName)}  {version.FolderState} " +
                $"active={version.IsActive} v{version.VersionNumber} " +
                $"first={version.FirstSeenAtUtc:yyyy-MM-dd} last={version.LastSeenAtUtc:yyyy-MM-dd}");
            foreach (MapVersionEvent entry in database.GetMapVersionHistory(version.VersionId)
                         .OrderBy(entry => entry.ChangedAtUtc))
            {
                Console.WriteLine(
                    $"      {entry.ChangedAtUtc:yyyy-MM-dd HH:mm} {entry.FromState} -> {entry.ToState}" +
                    (string.IsNullOrWhiteSpace(entry.Reason) ? "" : $" ({entry.Reason})"));
            }
        }
    }

    private static void WriteTimestampState(TimestampState? timestamp)
    {
        if (timestamp == null)
        {
            Console.WriteLine("  timestamp:    none recorded");
            return;
        }

        string desired = timestamp.DesiredTimestampUtc.HasValue
            ? $"{timestamp.DesiredTimestampUtc.Value:yyyy-MM-dd HH:mm:ss} UTC"
            : "unknown";
        Console.WriteLine($"  timestamp:    {desired} ({timestamp.DesiredTimestampSource})");
        Console.WriteLine(
            $"  site times:   published={FormatTimestamp(timestamp.SitePublishedAtUtc)} " +
            $"updated={FormatTimestamp(timestamp.SiteUpdatedAtUtc)} " +
            $"created={FormatTimestamp(timestamp.SiteCreatedAtUtc)} " +
            $"uploaded={FormatTimestamp(timestamp.SiteUploadedAtUtc)}");
        Console.WriteLine(
            $"  publication:  unknown={timestamp.PublicationStatusUnknown}");
        Console.WriteLine(
            $"  archive:      present={timestamp.ArchiveMetadataPresent} " +
            $"encrypted={timestamp.ArchiveMetadataEncrypted} " +
            $"metadata={FormatTimestamp(timestamp.ArchiveMetadataTimestampUtc)} " +
            $"source={timestamp.ArchiveMetadataSource ?? "-"} " +
            $"api-match={FormatMatch(timestamp.ArchiveMetadataMatchesApiUploadedAt)} " +
            $"delta={FormatDelta(timestamp.ArchiveMetadataDeltaSeconds)} " +
            $"field={timestamp.ArchiveMetadataField ?? "-"}");
        Console.WriteLine(
            $"  fallback:     {FormatTimestamp(timestamp.ArchiveFallbackTimestampUtc)} " +
            $"source={timestamp.ArchiveFallbackSource ?? "-"} " +
            $"entry={timestamp.ArchiveFallbackEntry ?? "-"}");
        Console.WriteLine(
            $"  filesystem:   {FormatTimestamp(timestamp.FilesystemTimestampUtc)} " +
            $"synthdb={FormatTimestamp(timestamp.SynthDbTimestampUtc)} " +
            $"table={timestamp.SynthDbTable ?? "-"} " +
            $"column={timestamp.SynthDbColumn ?? "-"} " +
            $"key={timestamp.SynthDbKey ?? "-"} " +
            $"state={timestamp.State}");
    }

    private static string FormatTimestamp(DateTime? value) =>
        value.HasValue ? $"{value.Value:yyyy-MM-dd HH:mm:ss}" : "-";

    private static string FormatMatch(bool? value) =>
        value.HasValue ? value.Value.ToString() : "unknown";

    private static string FormatDelta(double? value) =>
        value.HasValue ? $"{value.Value:0.###}s" : "-";

    private static async Task<int> RunSummaryReportAsync(string[] args)
    {
        if (args.Any(IsHelpOption))
        {
            PrintSummaryHelp();
            return 0;
        }

        bool refresh = false;
        bool onlySpecified = false;
        string? synthDir = null;
        var selectedCategories = new HashSet<AvailabilityCategory>(
            Enum.GetValues<AvailabilityCategory>());
        for (int index = 0; index < args.Length; index++)
        {
            string arg = args[index];
            if (arg.Equals("--force", StringComparison.OrdinalIgnoreCase) ||
                arg.Equals("--refresh", StringComparison.OrdinalIgnoreCase))
            {
                refresh = true;
                continue;
            }
            if (TryReadCategoryOption(arg, args, ref index, "--only", out string? onlyValue) ||
                TryReadCategoryOption(arg, args, ref index, "--hide", out onlyValue) ||
                TryReadCategoryOption(arg, args, ref index, "--exclude", out onlyValue))
            {
                bool isOnly = arg.StartsWith("--only", StringComparison.OrdinalIgnoreCase);
                if (onlyValue == null ||
                    !TryParseCategories(onlyValue, out HashSet<AvailabilityCategory> categories))
                {
                    Console.Error.WriteLine(
                        onlyValue == null
                            ? $"Missing value for {arg}."
                            : $"Unknown availability category in '{onlyValue}'.");
                    PrintSummaryHelp();
                    return 2;
                }
                if (isOnly)
                {
                    if (!onlySpecified)
                    {
                        selectedCategories.Clear();
                        onlySpecified = true;
                    }
                    selectedCategories.UnionWith(categories);
                }
                else
                {
                    selectedCategories.ExceptWith(categories);
                }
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
            FileUtils.OverrideSynthCustomContentDir = ContentRootResolver.Resolve(synthDir);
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
        if (selectedCategories.Count == 0)
        {
            Console.WriteLine("No availability categories selected.");
            return 0;
        }

        foreach (AvailabilityCategoryDefinition definition in AvailabilityCategories)
        {
            if (!selectedCategories.Contains(definition.Category))
            {
                continue;
            }

            List<MapAvailabilityEntry> entries = definition.Select(report);
            Console.WriteLine($"{definition.Heading}: {entries.Count}");
            WriteAvailabilityEntries(entries, definition.IncludeId);
            Console.WriteLine();
        }
        return 0;
    }

    private static bool TryReadCategoryOption(
        string arg,
        string[] args,
        ref int index,
        string option,
        out string? value)
    {
        value = null;
        if (arg.Equals(option, StringComparison.OrdinalIgnoreCase))
        {
            if (index + 1 >= args.Length)
            {
                return true;
            }
            value = args[++index];
            return true;
        }

        string prefix = option + "=";
        if (arg.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            value = arg[prefix.Length..];
            return true;
        }
        return false;
    }

    private static bool TryParseCategories(
        string value,
        out HashSet<AvailabilityCategory> categories)
    {
        categories = new HashSet<AvailabilityCategory>();
        foreach (string token in value.Split(
            new[] { ',', ';' },
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (token.Equals("all", StringComparison.OrdinalIgnoreCase))
            {
                categories.UnionWith(Enum.GetValues<AvailabilityCategory>());
                continue;
            }

            AvailabilityCategoryDefinition? definition = AvailabilityCategories.FirstOrDefault(
                entry => entry.Names.Contains(token, StringComparer.OrdinalIgnoreCase));
            if (definition == null)
            {
                return false;
            }
            categories.Add(definition.Category);
        }
        return categories.Count > 0;
    }

    private static readonly AvailabilityCategoryDefinition[] AvailabilityCategories =
    {
        new(
            AvailabilityCategory.Removed,
            "removed",
            new[] { "missing", "gone" },
            "Beatmaps no longer available on the site",
            report => report.Removed,
            IncludeId: true),
        new(
            AvailabilityCategory.Unpublished,
            "unpublished",
            Array.Empty<string>(),
            "Unpublished beatmaps",
            report => report.Unpublished,
            IncludeId: true),
        new(
            AvailabilityCategory.Unconfirmed,
            "unconfirmed",
            Array.Empty<string>(),
            "Unconfirmed previously published beatmaps",
            report => report.Unconfirmed,
            IncludeId: true),
        new(
            AvailabilityCategory.Unchecked,
            "unchecked",
            new[] { "unknown", "not-checked" },
            "Availability not checked",
            report => report.Unknown,
            IncludeId: true),
        new(
            AvailabilityCategory.UnpublishedDrafts,
            "unpublished-drafts",
            new[] { "drafts" },
            "Unpublished draft beatmaps",
            report => report.UnpublishedDrafts,
            IncludeId: true),
        new(
            AvailabilityCategory.DraftsWithPublishedVersion,
            "drafts-with-published",
            new[] { "archive" },
            "Draft beatmaps with a published version (archive)",
            report => report.DraftsWithPublishedVersion,
            IncludeId: true),
        new(
            AvailabilityCategory.PrivateDrafts,
            "private-drafts",
            new[] { "private" },
            "Private drafts (no Z properties)",
            report => report.PrivateDrafts,
            IncludeId: false),
        new(
            AvailabilityCategory.NeverOnSite,
            "never-on-site",
            new[] { "not-z" },
            "Beatmaps never available on the site (not Z)",
            report => report.NeverOnSite,
            IncludeId: false),
    };

    private enum AvailabilityCategory
    {
        Removed,
        Unpublished,
        Unconfirmed,
        Unchecked,
        UnpublishedDrafts,
        DraftsWithPublishedVersion,
        PrivateDrafts,
        NeverOnSite,
    }

    private sealed record AvailabilityCategoryDefinition(
        AvailabilityCategory Category,
        string Key,
        string[] Aliases,
        string Heading,
        Func<MapAvailabilityReport, List<MapAvailabilityEntry>> Select,
        bool IncludeId)
    {
        public string[] Names { get; } = new[] { Key }.Concat(Aliases).ToArray();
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
        Console.WriteLine("Shows cached site versions, vote history buckets, local files, timestamp provenance,");
        Console.WriteLine("and retained map-version history.");
        Console.WriteLine();
        Console.WriteLine("Encrypted .synth metadata is read only when a runtime password is supplied:");
        Console.WriteLine("  --synth-password <value> | --synth-password-file <path>");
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
        Console.WriteLine("  srm report summary [--force] [--only|--hide categories] [directory]");
        Console.WriteLine("  srm report availability [--force] [--only|--hide categories] [directory]");
        Console.WriteLine();
        Console.WriteLine("Mapper reports:");
        Console.WriteLine("  srm report mapper [--refresh]");
        Console.WriteLine("  srm report mapper <username|user-id>");
    }

    private static void PrintSummaryHelp()
    {
        Console.WriteLine(
            "Usage: srm report summary [--force] [--only|--hide categories] [SynthRidersUC-directory]");
        Console.WriteLine(
            "       srm report availability [--force] [--only|--hide categories] [SynthRidersUC-directory]");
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
        Console.WriteLine("Categories: removed, unpublished, unconfirmed, unchecked,");
        Console.WriteLine("  unpublished-drafts, drafts-with-published, private-drafts, never-on-site.");
        Console.WriteLine("--only selects categories; --hide (or --exclude) suppresses them. Both");
        Console.WriteLine("accept comma-separated names and may be repeated. 'all' selects every category.");
        Console.WriteLine("Filters affect the report only; --force still rechecks every current map ID.");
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
