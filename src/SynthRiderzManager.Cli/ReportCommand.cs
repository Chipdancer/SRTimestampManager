using SynthRiderzManager.Content;
using SynthRiderzManager.Core;
using SynthRiderzManager.Core.Models;

namespace SynthRiderzManager.Cli;

internal static class ReportCommand
{
    internal static Task<int> RunAsync(string[] args) => RunAsync(args, mapperSource: null);

    internal static async Task<int> RunAsync(string[] args, ContentApiSource? mapperSource)
    {
        if (!SynthPasswordOptions.TryExtract(args, out string[] commandArgs, out string? passwordError))
        {
            ConsoleOutput.WriteErrorLine(passwordError);
            return 2;
        }
        args = commandArgs;

        bool dryRun = args.Any(IsDryRunOption);
        if (dryRun)
        {
            args = args.Where(arg => !IsDryRunOption(arg)).ToArray();
        }

        if (args.Length == 0)
        {
            PrintHelp();
            return 0;
        }

        if (args[0].Equals("mapper", StringComparison.OrdinalIgnoreCase))
        {
            return await RunMapperReportAsync(args.Skip(1).ToArray(), mapperSource, dryRun);
        }

        if (args[0].Equals("summary", StringComparison.OrdinalIgnoreCase))
        {
            return await RunSummaryReportAsync(args.Skip(1).ToArray(), dryRun);
        }

        if (args.Any(IsHelpOption))
        {
            PrintHelp();
            return 0;
        }

        string? contentKeyArg = null;
        string? synthDir = null;
        var parseErrors = new CliArgumentErrors();
        foreach (string arg in args)
        {
            if (arg.StartsWith("-", StringComparison.Ordinal))
            {
                parseErrors.UnknownOption(arg);
            }
            else if (DownloadPolicy.TryParseContentKey(arg, out _, out _))
            {
                if (contentKeyArg == null)
                {
                    contentKeyArg = arg;
                }
                else
                {
                    parseErrors.Unexpected(arg);
                }
            }
            else if (ContentRootResolver.LooksLikeDirectory(arg))
            {
                if (synthDir == null)
                {
                    synthDir = arg;
                }
                else
                {
                    parseErrors.Unexpected(arg);
                }
            }
            else if (contentKeyArg == null)
            {
                contentKeyArg = arg;
            }
            else
            {
                parseErrors.Unexpected(arg);
            }
        }

        if (contentKeyArg == null)
        {
            parseErrors.MissingRequiredArgument("<type>:<id>");
        }
        if (parseErrors.HasErrors)
        {
            ConsoleOutput.WriteErrorLine("Invalid arguments.");
            parseErrors.WriteToStderr();
            PrintHelp();
            return 2;
        }

        if (!DownloadPolicy.TryParseContentKey(contentKeyArg!, out ContentType type, out int id))
        {
            ConsoleOutput.WriteErrorLine(
                $"Invalid value '{contentKeyArg}' for content key; expected <type>:<id>.");
            return 2;
        }

        if (synthDir != null)
        {
            string resolvedSynthDir = ContentRootResolver.Resolve(synthDir);
            if (!Directory.Exists(resolvedSynthDir))
            {
                ConsoleOutput.WriteErrorLine($"Directory '{synthDir}' doesn't exist.");
                return 2;
            }
            FileUtils.OverrideSynthCustomContentDir = resolvedSynthDir;
        }

        var logger = new ConsoleLogHandler
        {
            Verbose = false
        };
        var database = new LocalDatabase(logger);
        await database.LoadExisting();

        string contentKey = DownloadPolicy.FormatContentKey(type, id);
        ConsoleOutput.WriteLogLine(DownloadPolicy.FormatContentKeyForDisplay(type, id));
        ContentTombstone? tombstone = database.GetContentTombstone(type, id);
        if (tombstone != null)
        {
            ConsoleOutput.WriteLogLine(
                $"  removed:     {tombstone.RemovedAtUtc:yyyy-MM-dd HH:mm:ss} UTC " +
                $"({(tombstone.DoNotCheck ? "do not check" : "recheck allowed")})");
        }
        WriteLocalFiles(database, type, id);
        WriteTimestampStates(database, type, id);

        List<VoteIdentity> identities = database.GetVoteIdentitiesCopy(contentKey);
        List<VoteHistoryBucket> history = database.GetVoteHistoryCopy(contentKey);
        if (identities.Count == 0)
        {
            ConsoleOutput.WriteLogLine("  no cached vote history");
            return 0;
        }

        VoteIdentity current = identities.FirstOrDefault(entry => entry.IsCurrent) ??
            identities[0];
        ConsoleOutput.WriteLogLine($"  site version: {current.SiteVersion}");
        if (!string.IsNullOrWhiteSpace(current.SiteHash))
        {
            ConsoleOutput.WriteLogLine($"  site hash:    {current.SiteHash}");
        }

        VoteHistoryBucket? latest = history.LastOrDefault(entry =>
            entry.VoteIdentityId == current.VoteIdentityId);
        if (latest != null)
        {
            ConsoleOutput.WriteLogLine(
                $"  votes: {latest.UpvoteCount} up / {latest.DownvoteCount} down " +
                $"(diff {latest.VoteDiff}, downloads {latest.DownloadCount})");
        }
        if (history.Count > 0)
        {
            ConsoleOutput.WriteLogLine(
                $"  history: {history[0].BucketStartUtc:yyyy-MM-dd} through " +
                $"{history[^1].BucketStartUtc:yyyy-MM-dd}");
            ConsoleOutput.WriteLogLine("  buckets:");
            foreach (VoteHistoryBucket bucket in history)
            {
                string rating = bucket.Rating.HasValue
                    ? $" rating {bucket.Rating.Value:0.##}"
                    : "";
                ConsoleOutput.WriteLogLine(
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
            foreach (MapMetadata map in database.GetLocalMapsByIdCopy(id))
            {
                ConsoleOutput.WriteLogLine($"  file:         {Path.GetFileName(map.FilePath)}");
                ConsoleOutput.WriteLogLine(
                    $"  file version: v{MapVersionHelper.GetVersionNumber(map.FilePath)}");
                ArchiveDestination destination = GetArchiveDestination(map);
                ConsoleOutput.WriteLogLine(
                    $"  archive:      folder={MapVersionHelper.GetArchiveFolder(map.FilePath)} " +
                    $"destination={destination.Folder} moveOnly={destination.MoveOnly}");
                WriteTimestampState(map.Timestamp);
                WriteArchiveEncryption(map.FilePath);
                WriteSongMarker(database, map.FilePath);
            }
            WriteMapVersionHistory(database, id);
            return;
        }

        foreach (ContentFileRecord file in database.GetContentFilesCopy(type, id))
        {
            ConsoleOutput.WriteLogLine($"  file:         {Path.GetFileName(file.FilePath)}");
            WriteTimestampState(file.Timestamp);
        }
    }

    private static ArchiveDestination GetArchiveDestination(MapMetadata map)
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

    private static void WriteSongMarker(LocalDatabase database, string filePath)
    {
        List<string> markers = database.GetSongMarkersForFileName(Path.GetFileName(filePath));
        if (markers.Count == 0)
        {
            return;
        }

        ConsoleOutput.WriteLogLine($"  marker:       {string.Join(" ", markers)}");
        ConsoleOutput.WriteLogLine(
            "  marker key:   Z=published U=unpublished R=removed D=draft " +
            "A=automapper BS=Beat Saber Convert");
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
            ConsoleOutput.WriteLogLine(
                $"  archive enc:  entries={encrypted.Count} methods={methods} " +
                $"password={archive.PasswordSupplied}");
        }
        catch (Exception e) when (e is IOException || e is InvalidDataException)
        {
            ConsoleOutput.WriteLogLine($"  archive enc:  unreadable ({e.GetType().Name})");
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

        ConsoleOutput.WriteLogLine("  version history:");
        foreach (MapVersionRecord version in versions)
        {
            ConsoleOutput.WriteLogLine(
                $"    {Path.GetFileName(version.FileName)}  {version.FolderState} " +
                $"active={version.IsActive} v{version.VersionNumber} " +
                $"first={version.FirstSeenAtUtc:yyyy-MM-dd} last={version.LastSeenAtUtc:yyyy-MM-dd}");
            foreach (MapVersionEvent entry in database.GetMapVersionHistory(version.VersionId)
                         .OrderBy(entry => entry.ChangedAtUtc))
            {
                ConsoleOutput.WriteLogLine(
                    $"      {entry.ChangedAtUtc:yyyy-MM-dd HH:mm} {entry.FromState} -> {entry.ToState}" +
                    (string.IsNullOrWhiteSpace(entry.Reason) ? "" : $" ({entry.Reason})"));
            }
        }
    }

    private static void WriteTimestampState(TimestampState? timestamp)
    {
        if (timestamp == null)
        {
            ConsoleOutput.WriteLogLine("  timestamp:    none recorded");
            return;
        }

        string desired = timestamp.DesiredTimestampUtc.HasValue
            ? $"{timestamp.DesiredTimestampUtc.Value:yyyy-MM-dd HH:mm:ss} UTC"
            : "unknown";
        ConsoleOutput.WriteLogLine($"  timestamp:    {desired} ({timestamp.DesiredTimestampSource})");
        ConsoleOutput.WriteLogLine(
            $"  site times:   published={FormatTimestamp(timestamp.SitePublishedAtUtc)} " +
            $"updated={FormatTimestamp(timestamp.SiteUpdatedAtUtc)} " +
            $"created={FormatTimestamp(timestamp.SiteCreatedAtUtc)} " +
            $"uploaded={FormatTimestamp(timestamp.SiteUploadedAtUtc)}");
        ConsoleOutput.WriteLogLine(
            $"  publication:  unknown={timestamp.PublicationStatusUnknown}");
        ConsoleOutput.WriteLogLine(
            $"  cdn:          last-modified={FormatTimestamp(timestamp.CdnLastModifiedUtc)}");
        ConsoleOutput.WriteLogLine(
            $"  archive:      present={timestamp.ArchiveMetadataPresent} " +
            $"encrypted={timestamp.ArchiveMetadataEncrypted} " +
            $"metadata={FormatTimestamp(timestamp.ArchiveMetadataTimestampUtc)} " +
            $"source={timestamp.ArchiveMetadataSource ?? "-"} " +
            $"api-match={FormatMatch(timestamp.ArchiveMetadataMatchesApiUploadedAt)} " +
            $"delta={FormatDelta(timestamp.ArchiveMetadataDeltaSeconds)} " +
            $"field={timestamp.ArchiveMetadataField ?? "-"}");
        ConsoleOutput.WriteLogLine(
            $"  fallback:     {FormatTimestamp(timestamp.ArchiveFallbackTimestampUtc)} " +
            $"source={timestamp.ArchiveFallbackSource ?? "-"} " +
            $"entry={timestamp.ArchiveFallbackEntry ?? "-"}");
        ConsoleOutput.WriteLogLine(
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

    private static async Task<int> RunSummaryReportAsync(string[] args, bool dryRun)
    {
        if (args.Any(IsHelpOption))
        {
            PrintSummaryHelp();
            return 0;
        }

        bool refresh = false;
        bool verbose = ConsoleLogHandler.VerboseMode;
        bool onlySpecified = false;
        string? synthDir = null;
        var selectedTypes = new HashSet<ContentType>(Enum.GetValues<ContentType>());
        var errors = new CliArgumentErrors();
        var selectedCategories = new HashSet<AvailabilityCategory>(
            Enum.GetValues<AvailabilityCategory>());
        for (int index = 0; index < args.Length; index++)
        {
            string arg = args[index];
            if (arg.Equals("--refresh", StringComparison.OrdinalIgnoreCase))
            {
                refresh = true;
                continue;
            }
            if (arg.Equals("--verbose", StringComparison.OrdinalIgnoreCase))
            {
                verbose = true;
                continue;
            }
            if (arg.Equals("--type", StringComparison.OrdinalIgnoreCase) ||
                arg.StartsWith("--type=", StringComparison.OrdinalIgnoreCase))
            {
                string? typeValue = arg.StartsWith("--type=", StringComparison.OrdinalIgnoreCase)
                    ? arg["--type=".Length..]
                    : index + 1 < args.Length ? args[++index] : null;
                if (typeValue == null)
                {
                    errors.MissingValue("--type", "beatmap, stage, avatar, playlist, or all");
                }
                else if (!TryParseContentTypes(typeValue, out HashSet<ContentType> types))
                {
                    errors.InvalidValue(typeValue, "--type", "beatmap, stage, avatar, playlist, or all");
                }
                else
                {
                    selectedTypes = types;
                }
                continue;
            }
            if (TryReadCategoryOption(arg, args, ref index, "--only", out string? onlyValue) ||
                TryReadCategoryOption(arg, args, ref index, "--exclude", out onlyValue))
            {
                bool isOnly = arg.StartsWith("--only", StringComparison.OrdinalIgnoreCase);
                if (onlyValue == null)
                {
                    errors.MissingValue(arg, "a comma-separated category list");
                    continue;
                }
                if (!TryParseCategories(onlyValue, out HashSet<AvailabilityCategory> categories))
                {
                    errors.InvalidValue(onlyValue, arg, "a comma-separated category list");
                    continue;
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
            if (arg.StartsWith("-", StringComparison.Ordinal))
            {
                errors.UnknownOption(arg);
            }
            else if (synthDir != null)
            {
                errors.Unexpected(arg);
            }
            else
            {
                synthDir = arg;
            }
        }

        if (errors.HasErrors)
        {
            ConsoleOutput.WriteErrorLine("Invalid arguments.");
            errors.WriteToStderr();
            PrintSummaryHelp();
            return 2;
        }

        if (synthDir != null)
        {
            string resolvedSynthDir = ContentRootResolver.Resolve(synthDir);
            if (!Directory.Exists(resolvedSynthDir))
            {
                ConsoleOutput.WriteErrorLine($"Directory '{synthDir}' doesn't exist.");
                return 2;
            }
            FileUtils.OverrideSynthCustomContentDir = resolvedSynthDir;
        }

        var logger = new ConsoleLogHandler
        {
            Verbose = verbose
        };
        var database = new LocalDatabase(logger);
        await database.LoadExisting();

        bool includeMapSummary = selectedTypes.Contains(ContentType.Map);
        using ProgressReporter? mapProgress = includeMapSummary
            ? new ProgressReporter(
                logger,
                liveProgress: !Console.IsOutputRedirected,
                infoWhenNotLive: true)
            : null;
        if (mapProgress != null)
        {
            string mapProgressTitle = "Scanning installed beatmaps...";
            mapProgress.Start(mapProgressTitle);
            if (!mapProgress.IsLive)
            {
                mapProgress.Info(mapProgressTitle);
            }
        }

        if (refresh && selectedTypes.Contains(ContentType.Map))
        {
            var customFileManager = new CustomFileManager(logger);
            var downloadManager = new SynthriderzDownloadManager(logger, customFileManager);
            int[] mapIds = MapAvailabilityReport.GetCurrentMapIds(
                    FileUtils.CustomSongsPath,
                    mapProgress)
                .Concat(database.GetLocalMapsCopy()
                    .Where(map => map.id > 0)
                    .Select(map => map.id))
                .Concat(customFileManager.GetDraftTrackMapIds())
                .Distinct()
                .ToArray();
            int? latestPublishedId =
                await downloadManager.GetLatestPublishedBeatmapId();
            Dictionary<int, bool?> availability =
                await downloadManager.GetMapAvailability(mapIds, default, latestPublishedId);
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
            if (changed && !dryRun && !await database.Save())
            {
                ConsoleOutput.WriteErrorLine("Failed to save refreshed availability cache.");
                return 1;
            }
            ConsoleOutput.WriteLogLine($"Checked SynthRiderz availability for {Pluralize.Count(mapIds.Length, "map ID", "map IDs")}.");
            if (dryRun)
            {
                ConsoleOutput.WriteLogLine(
                    "Dry run: refreshed availability was not written to the cache.");
            }
            Console.WriteLine();
        }

        if (selectedTypes.Contains(ContentType.Map))
        {
            MapAvailabilityReport report;
            try
            {
                report = MapAvailabilityReport.Scan(
                    FileUtils.CustomSongsPath,
                    database,
                    mapProgress);
            }
            catch (DirectoryNotFoundException)
            {
                ConsoleOutput.WriteErrorLine(
                    $"Custom songs directory not found: {FileUtils.CustomSongsPath}");
                return 1;
            }

            mapProgress?.Complete(
                $"Scanned {Pluralize.Count(report.ScannedFiles, "current beatmap")}.");
            Console.WriteLine();
            if (selectedCategories.Count == 0)
            {
                ConsoleOutput.WriteLogLine("No availability categories selected.");
                return 0;
            }

            ConsoleOutput.WriteLogLine($"Content Root: {FileUtils.SynthCustomContentDir}");
            string songsFolder = Path.TrimEndingDirectorySeparator(FileUtils.CustomSongsPath);
            string songsFolderLabel = Path.GetFileName(songsFolder) + Path.DirectorySeparatorChar;
            Console.WriteLine();
            foreach (AvailabilityCategoryDefinition definition in AvailabilityCategories)
            {
                if (!selectedCategories.Contains(definition.Category))
                {
                    continue;
                }

                List<MapAvailabilityEntry> entries = definition.Select(report)
                    .OrderBy(entry => entry.SiteId.HasValue ? 0 : 1)
                    .ThenBy(entry => entry.SiteId ?? int.MaxValue)
                    .ThenBy(entry => entry.FileName, StringComparer.OrdinalIgnoreCase)
                    .ToList();
                ConsoleOutput.WriteLogLine($"{definition.Heading}: {NumberFormatter.FormatCount(entries.Count)} ({songsFolderLabel})");
                WriteAvailabilityEntries(entries, songsFolder);
                Console.WriteLine();
            }
        }

        foreach (ContentType type in selectedTypes.Where(type => type != ContentType.Map))
        {
            WriteContentTypeSummary(type, database);
        }
        return 0;
    }

    private static bool TryParseContentTypes(string value, out HashSet<ContentType> types)
    {
        types = new HashSet<ContentType>();
        foreach (string token in value.Split(
            new[] { ',', ';' },
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (token.Equals("all", StringComparison.OrdinalIgnoreCase))
            {
                types.UnionWith(Enum.GetValues<ContentType>());
                continue;
            }
            if (!DownloadPolicy.TryParseContentType(token, out ContentType type))
            {
                return false;
            }
            types.Add(type);
        }
        return types.Count > 0;
    }

    private static void WriteContentTypeSummary(ContentType type, LocalDatabase database)
    {
        string folder = FileUtils.GetContentDirectory(type);
        List<ContentFileRecord> files = database.GetAllContentFilesCopy()
            .Where(file => file.ContentType == type)
            .OrderBy(file => file.ContentId)
            .ThenBy(file => file.FilePath, StringComparer.OrdinalIgnoreCase)
            .ToList();
        Dictionary<int, ContentMetadataSnapshot> metadata = database.GetContentMetadataCopy()
            .Where(snapshot => snapshot.ContentType == type)
            .GroupBy(snapshot => snapshot.SiteId)
            .ToDictionary(group => group.Key, group => group.First());

        int published = 0;
        int unpublished = 0;
        int drafts = 0;
        int removed = 0;
        int unknown = 0;
        var itemIds = new HashSet<int>();
        foreach (ContentFileRecord file in files)
        {
            if (!itemIds.Add(file.ContentId))
            {
                continue;
            }
            if (database.IsContentRemoved(type, file.ContentId))
            {
                removed++;
            }
            else if (!metadata.TryGetValue(file.ContentId, out ContentMetadataSnapshot? snapshot))
            {
                unknown++;
            }
            else if (snapshot.IsDraft)
            {
                drafts++;
            }
            else if (snapshot.Published)
            {
                published++;
            }
            else
            {
                unpublished++;
            }
        }

        string typeName = DownloadPolicy.FormatContentTypeName(type);
        string folderLabel = Path.GetFileName(Path.TrimEndingDirectorySeparator(folder)) +
            Path.DirectorySeparatorChar;
        ConsoleOutput.WriteLogLine(
            $"{char.ToUpperInvariant(typeName[0])}{typeName[1..]}: " +
            $"{Pluralize.Count(itemIds.Count, "item")}, {Pluralize.Count(files.Count, "file")} ({folderLabel})");
        ConsoleOutput.WriteLogLine(
            $"  published: {published} | unpublished: {unpublished} | drafts: {drafts} | " +
            $"removed: {removed} | unknown: {unknown}");
        var rows = CreateRowProgress();
        foreach (ContentFileRecord file in files)
        {
            string state = database.IsContentRemoved(type, file.ContentId)
                ? "removed"
                : metadata.TryGetValue(file.ContentId, out ContentMetadataSnapshot? snapshot)
                    ? snapshot.IsDraft ? "draft" : snapshot.Published ? "published" : "unpublished"
                    : "unknown";
            rows.Event(
                $"  {DownloadPolicy.FormatContentKeyForDisplay(type, file.ContentId)} " +
                $"{state,-11} {Path.GetFileName(file.FilePath)}",
                ConsoleOutput.BodyColor);
        }
        Console.WriteLine();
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
            AvailabilityCategory.Republished,
            "republished",
            Array.Empty<string>(),
            "Beatmaps republished under a new ID",
            report => report.Republished),
        new(
            AvailabilityCategory.Removed,
            "removed",
            new[] { "missing", "gone" },
            "Beatmaps no longer available on the site",
            report => report.Removed),
        new(
            AvailabilityCategory.Unpublished,
            "unpublished",
            Array.Empty<string>(),
            "Unpublished beatmaps",
            report => report.Unpublished),
        new(
            AvailabilityCategory.RemovedDrafts,
            "removed-drafts",
            Array.Empty<string>(),
            "Removed draft beatmaps",
            report => report.RemovedDrafts),
        new(
            AvailabilityCategory.Unconfirmed,
            "unconfirmed",
            Array.Empty<string>(),
            "Unconfirmed previously published beatmaps",
            report => report.Unconfirmed),
        new(
            AvailabilityCategory.Unchecked,
            "unchecked",
            new[] { "unknown", "not-checked" },
            "Availability not checked",
            report => report.Unknown),
        new(
            AvailabilityCategory.UnpublishedDrafts,
            "unpublished-drafts",
            new[] { "drafts" },
            "Unpublished draft beatmaps",
            report => report.UnpublishedDrafts),
        new(
            AvailabilityCategory.DraftsWithPublishedVersion,
            "drafts-with-published",
            new[] { "archive" },
            "Draft beatmaps with a published version (archive)",
            report => report.DraftsWithPublishedVersion),
        new(
            AvailabilityCategory.PrivateDrafts,
            "private-drafts",
            new[] { "private" },
            "Private drafts (no Z properties)",
            report => report.PrivateDrafts),
        new(
            AvailabilityCategory.NeverOnSite,
            "never-on-site",
            new[] { "not-z" },
            "Beatmaps never available on the site (not Z)",
            report => report.NeverOnSite),
    };

    private enum AvailabilityCategory
    {
        Republished,
        Removed,
        RemovedDrafts,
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
        Func<MapAvailabilityReport, List<MapAvailabilityEntry>> Select)
    {
        public string[] Names { get; } = new[] { Key }.Concat(Aliases).ToArray();
    }

    private static void WriteAvailabilityEntries(
        List<MapAvailabilityEntry> entries,
        string songsFolder)
    {
        if (entries.Count == 0)
        {
            ConsoleOutput.WriteLogLine("  none");
            return;
        }

        var rows = CreateRowProgress();
        foreach (MapAvailabilityEntry entry in entries)
        {
            string prefix = entry.SiteId.HasValue &&
                !FileNameContainsId(entry.FileName, entry.SiteId.Value)
                    ? $"ID {entry.SiteId.Value}: "
                    : "";
            string replacement = entry.ReplacementSiteId.HasValue
                ? $" -> ID {entry.ReplacementSiteId.Value}" +
                  (string.IsNullOrWhiteSpace(entry.ReplacementFileName)
                      ? ""
                      : $" ({entry.ReplacementFileName})")
                : "";
            rows.Event(
                $"  {prefix}{FormatSummaryPath(entry.FilePath, songsFolder)}{replacement}",
                ConsoleOutput.BodyColor);
        }
    }

    private static string FormatSummaryPath(string filePath, string songsFolder)
    {
        string relative = Path.GetRelativePath(
            songsFolder,
            Path.GetFullPath(filePath));
        return relative.StartsWith("..", StringComparison.Ordinal)
            ? PathDisplay.Relative(filePath)
            : relative;
    }

    private static bool FileNameContainsId(string fileName, int id)
    {
        string idText = id.ToString();
        return fileName.StartsWith($"{idText}-", StringComparison.OrdinalIgnoreCase) ||
            fileName.StartsWith($"DRAFT-{idText}-", StringComparison.OrdinalIgnoreCase);
    }

    private const int MapperCacheStaleDays = 7;
    private const string MapperFieldIndent = "    ";
    private const int MapperFieldLabelWidth = 14;

    private static async Task<int> RunMapperReportAsync(
        string[] args,
        ContentApiSource? mapperSource,
        bool dryRun)
    {
        if (args.Any(IsHelpOption))
        {
            PrintMapperHelp();
            return 0;
        }

        var logger = new ConsoleLogHandler
        {
            Verbose = false
        };
        var database = new LocalDatabase(logger);
        await database.LoadApiCacheExisting(logMessages: false);

        bool refresh = false;
        string? selector = null;
        string? synthDir = null;
        var errors = new CliArgumentErrors();
        for (int index = 0; index < args.Length; index++)
        {
            string arg = args[index];
            if (arg.Equals("--refresh", StringComparison.OrdinalIgnoreCase))
            {
                refresh = true;
            }
            else if (ContentRootResolver.LooksLikeDirectory(arg))
            {
                if (synthDir != null)
                {
                    errors.Unexpected(arg);
                    continue;
                }
                synthDir = arg;
            }
            else if (arg.StartsWith("-", StringComparison.Ordinal))
            {
                errors.UnknownOption(arg);
            }
            else if (selector != null)
            {
                errors.Unexpected(arg);
            }
            else
            {
                selector = arg;
            }
        }

        if (errors.HasErrors)
        {
            ConsoleOutput.WriteErrorLine("Invalid arguments.");
            errors.WriteToStderr();
            PrintMapperHelp();
            return 2;
        }

        if (synthDir != null)
        {
            string resolvedSynthDir;
            try
            {
                resolvedSynthDir = ContentRootResolver.Resolve(synthDir);
            }
            catch (Exception error) when (
                error is ArgumentException ||
                error is NotSupportedException ||
                error is PathTooLongException)
            {
                ConsoleOutput.WriteErrorLine($"Invalid directory '{synthDir}'.");
                return 2;
            }

            if (!Directory.Exists(resolvedSynthDir))
            {
                ConsoleOutput.WriteErrorLine($"Directory '{synthDir}' doesn't exist.");
                return 2;
            }
            FileUtils.OverrideSynthCustomContentDir = resolvedSynthDir;
        }

        List<MapperSnapshot> snapshots = database.GetMapperSnapshotsCopy();
        if (dryRun)
        {
            ConsoleOutput.WriteLogLine(
                "Dry run: report output only; caches will not be written.");
        }
        if (!refresh)
        {
            WarnIfMapperCacheIsStale(snapshots);
        }

        if (refresh)
        {
            int refreshed = await RefreshMapperCacheAsync(logger, database, mapperSource, dryRun);
            if (refreshed < 0)
            {
                ConsoleOutput.WriteErrorLine("Failed to refresh the mapper cache.");
                return 1;
            }
            ConsoleOutput.WriteLogLine($"Refreshed {Pluralize.Count(refreshed, "mapper record")}.");
            if (selector == null)
            {
                return 0;
            }
            snapshots = database.GetMapperSnapshotsCopy();
        }

        if (selector == null)
        {
            if (snapshots.Count == 0 && !refresh)
            {
                ConsoleOutput.WriteInfo(
                    "No cached mapper history; refreshing the mapper cache...");
                int refreshed = await RefreshMapperCacheAsync(logger, database, mapperSource, dryRun);
                if (refreshed < 0)
                {
                    ConsoleOutput.WriteErrorLine("Failed to refresh the mapper cache.");
                    return 1;
                }
                ConsoleOutput.WriteLogLine($"Refreshed {Pluralize.Count(refreshed, "mapper record")}.");
                snapshots = database.GetMapperSnapshotsCopy();
            }

            if (snapshots.Count == 0)
            {
                ConsoleOutput.WriteLogLine(
                    "No cached mapper history. Run 'srm report mapper --refresh' to fetch it.");
                return 0;
            }
            WriteCachedMappers(snapshots);
            return 0;
        }

        MapperSnapshot? current = FindMapper(database, selector);
        if (current == null && !refresh)
        {
            ConsoleOutput.WriteInfo(
                $"Mapper '{selector}' is not cached; refreshing the mapper cache...");
            int refreshed = await RefreshMapperCacheAsync(logger, database, mapperSource, dryRun);
            if (refreshed < 0)
            {
                ConsoleOutput.WriteErrorLine("Failed to refresh the mapper cache.");
                return 1;
            }
            ConsoleOutput.WriteLogLine($"Refreshed {Pluralize.Count(refreshed, "mapper record")}.");
            current = FindMapper(database, selector);
        }

        if (current == null)
        {
            ConsoleOutput.WriteWarning($"No mapper found for {selector}.");
            return 0;
        }

        WriteMapperProfile(database, current);
        return 0;
    }

    private static Task<int> RefreshMapperCacheAsync(
        ILogHandler logger,
        LocalDatabase database,
        ContentApiSource? mapperSource,
        bool dryRun) =>
        MapperCacheSync.RefreshAsync(
            logger,
            database,
            mapperSource,
            saveLocalDatabase: false,
            save: !dryRun);

    private static MapperSnapshot? FindMapper(LocalDatabase database, string selector) =>
        int.TryParse(selector, out int userId)
            ? database.GetMapperSnapshotByUserId(userId)
            : database.GetMapperSnapshotByUsername(selector);

    private static void WarnIfMapperCacheIsStale(IReadOnlyList<MapperSnapshot> snapshots)
    {
        DateTime? newest = snapshots
            .Select(snapshot => snapshot.LastObservedAtUtc == default
                ? snapshot.BucketStartUtc
                : snapshot.LastObservedAtUtc)
            .Where(observed => observed != default)
            .DefaultIfEmpty()
            .Max();
        if (newest == null || newest.Value == default)
        {
            return;
        }

        TimeSpan age = DateTime.UtcNow - newest.Value;
        if (age <= TimeSpan.FromDays(MapperCacheStaleDays))
        {
            return;
        }

        int days = Math.Max(1, (int)Math.Floor(age.TotalDays));
        ConsoleOutput.WriteWarning(
            $"Mapper cache is {NumberFormatter.FormatCount(days)} days old. " +
            "Run 'srm report mapper --refresh' to update it.");
    }

    private static void WriteCachedMappers(IReadOnlyList<MapperSnapshot> snapshots)
    {
        ConsoleOutput.WriteSubsection("Cached Mappers");
        foreach (MapperSnapshot snapshot in snapshots)
        {
            string flags = snapshot.IsCurated ? "Star" : "";
            if (snapshot.IsHot)
            {
                flags = flags.Length == 0 ? "Hot" : flags + ", Hot";
            }
            ConsoleOutput.WriteKeyValue(
                $"  {snapshot.Username ?? "unknown"} " +
                $"(User ID: {snapshot.UserId}, Mapper ID: {snapshot.MapperId})  ",
                $"Beatmaps {NumberFormatter.FormatCount(snapshot.BeatmapCount)}  " +
                $"Rating {NumberFormatter.FormatDecimal(snapshot.Rating)}  " +
                $"Flags {(flags.Length == 0 ? "None" : flags)}",
                valueColor: snapshot.IsCurated || snapshot.IsHot
                    ? ConsoleOutput.SuccessColor
                    : ConsoleOutput.BodyColor);
        }
    }

    private static void WriteMapperProfile(LocalDatabase database, MapperSnapshot current)
    {
        ConsoleOutput.WriteTitle(
            $"{current.Username ?? "unknown"} " +
            $"(User ID: {current.UserId}, Mapper ID: {current.MapperId})",
            ConsoleOutput.AccentTitleColor);

        ConsoleOutput.WriteSubsection("  Account");
        WriteMapperField("User", MapperAccountUrl(current));
        WriteMapperField("Mapper", MapperProfileUrl(current));

        ConsoleOutput.WriteSubsection("  Activity");
        WriteMapperField(
            "Star/Hot",
            $"{(current.IsCurated ? "Yes" : "No")} / {(current.IsHot ? "Yes" : "No")} " +
            $"(Score {NumberFormatter.FormatScore(current.Score)})",
            current.IsCurated || current.IsHot
                ? ConsoleOutput.SuccessColor
                : ConsoleOutput.BodyColor);
        WriteMapperField("Beatmaps", NumberFormatter.FormatCount(current.BeatmapCount));
        WriteMapperField(
            "Rating/Votes",
            $"{NumberFormatter.FormatDecimal(current.Rating)} / " +
            $"{NumberFormatter.FormatCount(current.UpvoteCount)} up / " +
            $"{NumberFormatter.FormatCount(current.DownvoteCount)} down " +
            $"(diff {NumberFormatter.FormatCount(current.VoteDiff)})");
        string averageDownloads = current.BeatmapCount > 0
            ? NumberFormatter.FormatCount(current.DownloadCount / current.BeatmapCount)
            : "n/a";
        WriteMapperField(
            "Downloads",
            $"{NumberFormatter.FormatCount(current.DownloadCount)} " +
            $"(avg {averageDownloads} per beatmap)");

        List<MapperSnapshot> history = database.GetMapperHistoryCopy(current.UserId);
        if (history.Count > 0)
        {
            ConsoleOutput.WriteSubsection(
                $"  History ({history[0].BucketStartUtc:yyyy-MM-dd} through " +
                $"{history[^1].BucketStartUtc:yyyy-MM-dd})");
            foreach (MapperSnapshot bucket in history)
            {
                ConsoleOutput.WriteLogLine(
                    $"    {bucket.BucketStartUtc:yyyy-MM-dd}  " +
                    $"Beatmaps {NumberFormatter.FormatCount(bucket.BeatmapCount)}  " +
                    $"Rating {NumberFormatter.FormatDecimal(bucket.Rating)}  " +
                    $"Star {(bucket.IsCurated ? "Yes" : "No")}  " +
                    $"Hot {(bucket.IsHot ? "Yes" : "No")}");
            }
        }
    }

    private static void WriteMapperField(
        string label,
        string value,
        ConsoleColor valueColor = ConsoleOutput.BodyColor)
    {
        string labelText = $"{label}:";
        ConsoleOutput.WriteKeyValue(
            $"{MapperFieldIndent}{labelText,-MapperFieldLabelWidth}",
            value,
            valueColor: valueColor);
    }

    // Synthriderz profile routes are username-based; the mapper view is the beatmaps tab.
    private static string MapperAccountUrl(MapperSnapshot snapshot) =>
        string.IsNullOrWhiteSpace(snapshot.Username)
            ? $"{ContentApiSource.DefaultBaseUrl}/api/user/{snapshot.UserId}"
            : $"{ContentApiSource.DefaultBaseUrl}/profile/" +
                Uri.EscapeDataString(snapshot.Username);

    private static string MapperProfileUrl(MapperSnapshot snapshot) =>
        string.IsNullOrWhiteSpace(snapshot.Username)
            ? $"{ContentApiSource.DefaultBaseUrl}/api/beatmappers/{snapshot.MapperId}"
            : $"{MapperAccountUrl(snapshot)}/beatmaps";

    private static void WriteLocalMapRow(
        string filePath,
        string status,
        bool sharedHash,
        ProgressReporter rows)
    {
        string role = sharedHash ? "shared-hash" : "primary";
        rows.Event(
            $"    {status,-9} {role,-11}  {PathDisplay.Relative(filePath)}",
            ConsoleOutput.BodyColor);
    }

    private static IEnumerable<MapMetadata> FindSharedHashFiles(
        int id,
        IReadOnlyCollection<MapMetadata> maps,
        HashSet<string> knownPaths)
    {
        string root = FileUtils.CustomSongsPath;
        if (!Directory.Exists(root))
        {
            yield break;
        }

        var hashes = maps
            .Select(map => map.hash)
            .Where(hash => !string.IsNullOrWhiteSpace(hash))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (hashes.Count == 0)
        {
            yield break;
        }

        foreach (string filePath in Directory.EnumerateFiles(root, "*.synth", SearchOption.AllDirectories))
        {
            string fullPath = Path.GetFullPath(filePath);
            if (knownPaths.Contains(fullPath))
            {
                continue;
            }

            SynthriderzMetadata? metadata;
            try
            {
                metadata = SynthArchiveReader.Read(fullPath).SynthriderzMetadata;
            }
            catch (Exception)
            {
                continue;
            }
            if (metadata != null &&
                !string.IsNullOrWhiteSpace(metadata.Hash) &&
                hashes.Contains(metadata.Hash))
            {
                yield return new MapMetadata(
                    metadata.Id,
                    metadata.Hash ?? string.Empty,
                    fullPath);
            }
        }
    }

    private static void WriteLocalFiles(
        LocalDatabase database,
        ContentType type,
        int id)
    {
        if (type == ContentType.Map)
        {
            List<MapMetadata> maps = database.GetLocalMapsByIdCopy(id);
            ConsoleOutput.WriteLogLine($"  content root: {FileUtils.SynthCustomContentDir}");
            ConsoleOutput.WriteLogLine("  local files:");
            if (maps.Count == 0)
            {
                ConsoleOutput.WriteLogLine("    none");
                return;
            }

            var rows = CreateRowProgress();
            var primaryHashes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var knownPaths = new HashSet<string>(
                maps.Select(map => Path.GetFullPath(map.FilePath)),
                StringComparer.OrdinalIgnoreCase);
            for (int index = 0; index < maps.Count; index++)
            {
                string hash = maps[index].hash ?? string.Empty;
                bool sharedHash = index > 0 && primaryHashes.Contains(hash);
                primaryHashes.Add(hash);
                WriteLocalMapRow(
                    maps[index].FilePath,
                    File.Exists(maps[index].FilePath) ? "installed" : "missing",
                    sharedHash,
                    rows);
            }

            foreach (MapMetadata sharedMap in FindSharedHashFiles(id, maps, knownPaths))
            {
                WriteLocalMapRow(sharedMap.FilePath, "installed", sharedHash: true, rows);
            }
            return;
        }

        List<ContentFileRecord> files = database.GetContentFilesCopy(type, id);
        ConsoleOutput.WriteLogLine($"  content root: {FileUtils.SynthCustomContentDir}");
        ConsoleOutput.WriteLogLine("  local files:");
        if (files.Count == 0)
        {
            ConsoleOutput.WriteLogLine("    none");
            return;
        }

        var contentRows = CreateRowProgress();
        foreach (ContentFileRecord file in files)
        {
            string status = File.Exists(file.FilePath) ? file.Status : "missing";
            string primary = file.IsPrimary ? "primary" : "       ";
            contentRows.Event(
                $"    {status,-9} {primary}  {PathDisplay.Relative(file.FilePath)}",
                ConsoleOutput.BodyColor);
        }
    }

    private static ProgressReporter CreateRowProgress() =>
        new(new ConsoleLogHandler());

    private static bool IsHelpOption(string arg) =>
        arg.Equals("--help", StringComparison.OrdinalIgnoreCase) ||
        arg.Equals("-h", StringComparison.OrdinalIgnoreCase);

    private static bool IsDryRunOption(string arg) =>
        arg.Equals("--dry-run", StringComparison.OrdinalIgnoreCase);

    private static void PrintHelp()
    {
        ConsoleOutput.WriteHelpTitle(
            "srm report - inspect cached site history and local content.");
        Console.WriteLine();
        ConsoleOutput.WriteHelpSection("Usage");
        ConsoleOutput.WriteHelpLine("  srm report <type>:<id> [directory] [--synth-password <value>|--synth-password-file <path>] [--dry-run]");
        ConsoleOutput.WriteHelpLine("  srm report --help | -h");
        Console.WriteLine();
        ConsoleOutput.WriteHelpLine("Shows cached site versions, vote history buckets, local files, timestamp provenance,");
        ConsoleOutput.WriteHelpLine("and retained map-version history. --dry-run keeps --refresh from writing the cache.");
        Console.WriteLine();
        ConsoleOutput.WriteHelpLine("Encrypted .synth metadata is read only when a runtime password is supplied:");
        ConsoleOutput.WriteHelpLine("  --synth-password <value> | --synth-password-file <path>");
        Console.WriteLine();
        ConsoleOutput.WriteHelpSection("Subcommands");
        ConsoleOutput.WriteHelpLine("  srm report <type>:<id>");
        ConsoleOutput.WriteHelpLine("  srm report mapper [username|user-id] [--refresh] [--dry-run]");
        ConsoleOutput.WriteHelpLine("  srm report summary [--type <types>] [--refresh] [--verbose] [--only <categories>] [--exclude <categories>] [--dry-run] [directory]");
        Console.WriteLine();
        ConsoleOutput.WriteHelpSection("Availability categories for `srm report summary --only/--exclude`:");
        WriteAvailabilityCategoryHelp();
        Console.WriteLine();
        ConsoleOutput.WriteHelpSection("Common options");
        ConsoleOutput.WriteHelpLine("  --verbose    Show detailed processing and request logs.");
        ConsoleOutput.WriteHelpLine("  --debug      Enable verbose logs and append every progress line.");
        Console.WriteLine();
        ConsoleOutput.WriteHelpSection("Examples");
        ConsoleOutput.WriteHelpLine("  srm report beatmap:342");
        ConsoleOutput.WriteHelpLine("  srm report stage:17");
        ConsoleOutput.WriteHelpLine("  srm report mapper --refresh");
        ConsoleOutput.WriteHelpLine("  srm report summary --only removed,unpublished");
        ConsoleOutput.WriteHelpLine("  srm report summary --only removed-drafts,republished");
    }

    private static void WriteAvailabilityCategoryHelp()
    {
        int width = AvailabilityCategories.Max(definition => definition.Key.Length);
        foreach (AvailabilityCategoryDefinition definition in AvailabilityCategories)
        {
            string aliases = definition.Aliases.Length > 0
                ? $" (aliases: {string.Join(", ", definition.Aliases)})"
                : "";
            ConsoleOutput.WriteLogLine(
                $"  {definition.Key.PadRight(width)}  {definition.Heading}{aliases}");
        }
        ConsoleOutput.WriteLogLine($"  {"all".PadRight(width)}  Every category");
        ConsoleOutput.WriteLogLine("Comma-separated names; --only and --exclude may be repeated.");
    }

    private static void PrintSummaryHelp()
    {
        ConsoleOutput.WriteHelpSection("Usage");
        ConsoleOutput.WriteHelpLine(
            "  srm report summary [--type <types>] [--refresh] [--verbose] [--only <categories>] [--exclude <categories>] [directory]");
        Console.WriteLine();
        ConsoleOutput.WriteHelpLine(
            "Scans installed content for the selected types. Beatmaps report availability categories;");
        ConsoleOutput.WriteHelpLine(
            "stages, avatars, and playlists report published, draft, removed, and unknown counts.");
        ConsoleOutput.WriteHelpLine(
            "--type accepts beatmap, stage, avatar, playlist, or all (comma-separated; default all).");
        Console.WriteLine();
        ConsoleOutput.WriteHelpSection("Availability categories for --only/--exclude:");
        WriteAvailabilityCategoryHelp();
        Console.WriteLine();
        ConsoleOutput.WriteHelpLine("--only selects categories; --exclude suppresses them. Both accept comma-separated");
        ConsoleOutput.WriteHelpLine("names and may be repeated. 'all' selects every category.");
        Console.WriteLine();
        ConsoleOutput.WriteHelpLine("Without --refresh, uses cached availability and removed tombstones and makes no");
        ConsoleOutput.WriteHelpLine("network requests. --refresh rechecks every current map ID and updates the cache.");
        ConsoleOutput.WriteHelpLine("--dry-run performs the refresh checks without saving the updated availability cache.");
    }

    private static void PrintMapperHelp()
    {
        ConsoleOutput.WriteHelpSection("Usage");
        ConsoleOutput.WriteHelpLine("  srm report mapper [username|user-id] [--refresh] [directory]");
        ConsoleOutput.WriteHelpLine("  srm report mapper [--refresh] [directory]");
        Console.WriteLine();
        ConsoleOutput.WriteHelpLine("--refresh fetches /api/beatmappers and updates the shared mapper cache.");
        ConsoleOutput.WriteHelpLine("--dry-run prints the report without writing caches.");
        ConsoleOutput.WriteHelpLine("Without a selector, lists the current cached mapper snapshot for each user.");
        ConsoleOutput.WriteHelpLine("An empty cache or an uncached selector refreshes automatically. A cache older than 7 days");
        ConsoleOutput.WriteHelpLine("prints a warning with the --refresh command.");
        Console.WriteLine();
        ConsoleOutput.WriteHelpLine("A selector is a Synthriderz username or numeric User ID. The User ID is the");
        ConsoleOutput.WriteHelpLine("site account; the Mapper ID is the beatmapper profile id. The report links to");
        ConsoleOutput.WriteHelpLine("both profiles and shows average downloads per beatmap. The site score is shown");
        ConsoleOutput.WriteHelpLine("to two decimal places. Counts use the current locale.");
        ConsoleOutput.WriteHelpLine("The optional directory is accepted for command consistency; mapper history");
        ConsoleOutput.WriteHelpLine("lives in the shared api-cache.sqlite file.");
    }
}
