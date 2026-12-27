using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using SynthRiderzManager.Core;
using SynthRiderzManager.Core.Models;

namespace SynthRiderzManager.Downloads;

internal static class ArchiveSummary
{
    private const string MetadataFileName = "synthriderz.meta.json";
    private const long MaxMetadataEntryBytes = 1 * 1024 * 1024;

    public static List<MapMetadata> GetUnpublishedMaps(string customSongsDirectory) =>
        ReadBackupMaps(customSongsDirectory, ArchiveFolders.Unpublished);

    public static List<MapMetadata> GetBackupMaps(string customSongsDirectory) =>
        ReadBackupMaps(customSongsDirectory, ArchiveFolders.Unpublished, ArchiveFolders.Private);

    private static List<MapMetadata> ReadBackupMaps(
        string customSongsDirectory,
        params string[] folders)
    {
        var maps = new List<MapMetadata>();
        foreach (string folder in folders)
        {
            string directory = Path.Combine(customSongsDirectory, folder);
            if (!Directory.Exists(directory))
            {
                continue;
            }

            try
            {
                foreach (string filePath in Directory.GetFiles(directory, "*.synth"))
                {
                    TryReadMetadata(filePath, out int? metadataId, out string? hash);
                    int? id = metadataId ?? GetIdFromFileName(filePath);
                    maps.Add(new MapMetadata(id ?? -1, hash ?? "", filePath));
                }
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                ConsoleOutput.WriteErrorLine($"Failed to read backup map IDs from {folder}: {e.Message}");
            }
        }

        return maps;
    }

    private sealed class ArchiveFile
    {
        public int Id { get; init; }
        public string Hash { get; init; } = "";
        public string Path { get; init; } = "";
        public string Folder { get; init; } = "";
        public string VersionKey { get; init; } = "";
        public bool IsCurrent { get; init; }
        public bool HasZMetadata { get; init; }
        public bool HasApiStatus { get; init; }
        public bool Published { get; init; }
        public bool WasEverPublished { get; init; }
        public bool BeatSaberConvert { get; init; }
        public bool Automapper { get; init; }
        public bool IsDraft { get; init; }
        public int VersionNumber { get; init; }
        public long LastWriteUtcTicks { get; init; }
    }

    private sealed class VersionGroup
    {
        public List<ArchiveFile> Files { get; init; } = new();
        public int LocationPriority { get; init; }
        public int VersionNumber { get; init; }
        public long LastWriteUtcTicks { get; init; }
    }

    public static async Task Print(
        string customSongsDirectory,
        LocalDatabase localDb,
        bool dryRun,
        bool verbose,
        IProgressLogHandler? progressLogger = null,
        ILogHandler? logHandler = null,
        bool purge = false)
    {
        var totalTimer = Stopwatch.StartNew();
        if (!Directory.Exists(customSongsDirectory))
        {
            ConsoleOutput.WriteErrorLine($"Custom songs directory not found: {customSongsDirectory}");
            return;
        }

        if (dryRun)
        {
            ConsoleOutput.WriteWarning("Dry run: previewing archive cleanup without changing files or database/cache.");
        }

        CustomFileManager? synthDbManager = null;
        if (!dryRun && File.Exists(FileUtils.SynthDBPath))
        {
            synthDbManager = new CustomFileManager(
                logHandler ?? progressLogger as ILogHandler ?? new ConsoleLogHandler { Verbose = false });
        }

        List<(string Path, string Folder, bool IsCurrent)> files;
        try
        {
            LogStep(progressLogger, verbose, "Enumerating CustomSongs and archive folders...");
            files = EnumerateFiles(customSongsDirectory);
        }
        catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
        {
            ConsoleOutput.WriteErrorLine($"Failed to enumerate archive summary files: {e.Message}");
            return;
        }

        LogStep(progressLogger, verbose, $"Found {NumberFormatter.FormatCount(files.Count)} map files. Reading metadata...");
        var maps = BuildArchiveFiles(files, localDb, verbose, progressLogger);
        LogStep(progressLogger, verbose, $"Read {NumberFormatter.FormatCount(maps.Count)} identifiable map records.");
        var plannedMoves = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var plannedDeletes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        LogStep(progressLogger, verbose, "Checking for duplicate current versions...");
        bool databaseChanged = ReconcileCurrentVersions(
            customSongsDirectory,
            maps,
            localDb,
            dryRun,
            purge,
            plannedMoves,
            plannedDeletes,
            verbose,
            progressLogger,
            synthDbManager);

        LogStep(progressLogger, verbose, "Checking archived versions against current files...");
        plannedDeletes.UnionWith(
            RemoveIdenticalArchivedCopies(
                customSongsDirectory,
                dryRun,
                purge,
                verbose,
                progressLogger,
                synthDbManager));
        if (databaseChanged && !dryRun)
        {
            LogStep(progressLogger, verbose, "Saving local database changes...");
            if (!await localDb.Save())
            {
                ConsoleOutput.WriteErrorLine("Failed to save local database after archive summary reconciliation.");
            }
        }

        if (!dryRun)
        {
            LogStep(progressLogger, verbose, "Rebuilding inventory after archive reconciliation...");
            files = EnumerateFiles(customSongsDirectory);
            LogStep(progressLogger, verbose, $"Found {NumberFormatter.FormatCount(files.Count)} map files. Reading metadata...");
            maps = BuildArchiveFiles(files, localDb, verbose, progressLogger);
        }
        else if (plannedDeletes.Count > 0)
        {
            files = files.Where(file => !plannedDeletes.Contains(Path.GetFullPath(file.Path))).ToList();
            maps = BuildArchiveFiles(files, localDb, verbose, progressLogger);
        }

        LogStep(progressLogger, verbose, "Preparing summary report...");
        PrintVersionSummary(customSongsDirectory, maps, plannedMoves, dryRun);

        var identifiedPaths = maps.Select(map => Path.GetFullPath(map.Path))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        int unidentifiedFileCount = files.Count(file => !identifiedPaths.Contains(Path.GetFullPath(file.Path)));
        if (unidentifiedFileCount > 0)
        {
            int currentUnidentified = files.Count(file =>
                file.IsCurrent && !identifiedPaths.Contains(Path.GetFullPath(file.Path)));
            int unpublishedUnidentified = files.Count(file =>
                string.Equals(file.Folder, "UNPUBLISHED", StringComparison.OrdinalIgnoreCase) &&
                !identifiedPaths.Contains(Path.GetFullPath(file.Path)));
            ConsoleOutput.WriteWarning($"Files without readable beatmap IDs: {NumberFormatter.FormatCount(unidentifiedFileCount)} " +
                $"(CustomSongs: {currentUnidentified} counted as Not on Z, " +
                $"UNPUBLISHED: {unpublishedUnidentified} counted as UNPUBLISHED, archives omitted from version groups).");
        }

        LogStep(progressLogger, verbose, $"Summary complete in {totalTimer.Elapsed.TotalSeconds:F1}s.");
        PrintCurrentCounts(localDb, maps, files);
    }

    public static HashSet<int> GetActiveMapIds(
        LocalDatabase localDb,
        IEnumerable<MapMetadata> unpublishedMaps)
    {
        IEnumerable<int> localIds = localDb.GetLocalMapsCopy()
            .Where(map =>
                map.id > 0 &&
                File.Exists(map.FilePath) &&
                !IsArchivePath(map.FilePath))
            .Select(map => map.id);
        return localIds
            .Concat(unpublishedMaps.Where(map => map.id > 0).Select(map => map.id))
            .ToHashSet();
    }

    private static bool IsArchivePath(string filePath)
    {
        string folder = Path.GetFileName(Path.GetDirectoryName(filePath) ?? "");
        return ArchiveFolders.All.Any(candidate =>
            string.Equals(folder, candidate, StringComparison.OrdinalIgnoreCase));
    }

    private static List<(string Path, string Folder, bool IsCurrent)> EnumerateFiles(string customSongsDirectory)
    {
        var files = new List<(string Path, string Folder, bool IsCurrent)>();
        files.AddRange(Directory.GetFiles(customSongsDirectory, "*.synth")
            .Select(path => (path, "CustomSongs", true)));
        foreach (string subdirectory in ArchiveFolders.All)
        {
            string directoryPath = Path.Combine(customSongsDirectory, subdirectory);
            if (Directory.Exists(directoryPath))
            {
                files.AddRange(Directory.GetFiles(directoryPath, "*.synth")
                    .Select(path => (path, subdirectory, false)));
            }
        }

        return files;
    }

    private static List<ArchiveFile> BuildArchiveFiles(
        List<(string Path, string Folder, bool IsCurrent)> files,
        LocalDatabase localDb,
        bool verbose,
        IProgressLogHandler? progressLogger)
    {
        var cachedMapsById = localDb.GetLocalMapsCopy()
            .Where(map => map.HasApiStatus)
            .GroupBy(map => map.id)
            .ToDictionary(group => group.Key, group => group.ToList());
        var maps = new List<ArchiveFile>();
        var totalTimer = Stopwatch.StartNew();
        var progressTimer = Stopwatch.StartNew();
        int processed = 0;
        void ReportProgress()
        {
            if (progressTimer.Elapsed >= TimeSpan.FromSeconds(1) || processed == files.Count)
            {
                string timing = processed == files.Count
                    ? $"{totalTimer.Elapsed.TotalSeconds:F1}s total"
                    : $"{progressTimer.Elapsed.TotalSeconds:F1}s since last update";
                LogProgress(
                    progressLogger,
                    true,
                    $"Metadata scan: {NumberFormatter.FormatCount(processed)}/{NumberFormatter.FormatCount(files.Count)} files; {NumberFormatter.FormatCount(maps.Count)} identifiable ({timing}).");
                progressTimer.Restart();
            }
        }
        if (files.Count > 0)
        {
            ReportProgress();
        }

        foreach (var file in files)
        {
            bool hasZMetadata = TryReadMetadata(file.Path, out int? metadataId, out string? hash);
            int? id = metadataId ?? GetIdFromFileName(file.Path);
            if (!id.HasValue)
            {
                processed++;
                ReportProgress();
                continue;
            }

            var cachedMap = localDb.GetFromPath(file.Path);
            if (cachedMap == null && cachedMapsById.TryGetValue(id.Value, out var cachedVersions))
            {
                cachedMap = cachedVersions.FirstOrDefault(candidate =>
                    (!string.IsNullOrEmpty(hash) &&
                     string.Equals(candidate.hash, hash, StringComparison.OrdinalIgnoreCase)) ||
                    string.Equals(
                        Path.GetFileName(candidate.FilePath),
                        Path.GetFileName(file.Path),
                        StringComparison.OrdinalIgnoreCase));
            }

            var cachedMarkers = localDb.GetSongMarkersForFileName(Path.GetFileName(file.Path));
            bool markerAutomapper = cachedMarkers.Any(marker =>
                marker.Contains("AUTOMAPPER", StringComparison.OrdinalIgnoreCase));
            bool markerBeatSaberConvert = cachedMarkers.Any(marker =>
                marker.Contains("BEAT SABER CONVERT", StringComparison.OrdinalIgnoreCase));
            string versionTag = GetVersionTag(file.Path);
            string versionKey = string.IsNullOrWhiteSpace(hash)
                ? $"file:{Path.GetFileName(file.Path)}"
                : $"hash:{hash.Trim().ToUpperInvariant()}:{versionTag}";
            maps.Add(new ArchiveFile
            {
                Id = id.Value,
                Hash = hash ?? cachedMap?.hash ?? "",
                Path = file.Path,
                Folder = file.Folder,
                VersionKey = versionKey,
                IsCurrent = file.IsCurrent,
                HasZMetadata = hasZMetadata,
                HasApiStatus = cachedMap?.HasApiStatus == true,
                Published = cachedMap?.Published == true,
                WasEverPublished = cachedMap?.WasEverPublished == true,
                BeatSaberConvert = cachedMap?.BeatSaberConvert == true || markerBeatSaberConvert,
                Automapper = cachedMap?.Automapper == true || markerAutomapper,
                IsDraft = Path.GetFileName(file.Path).StartsWith("DRAFT-", StringComparison.OrdinalIgnoreCase),
                VersionNumber = GetVersionNumber(versionTag),
                LastWriteUtcTicks = new FileInfo(file.Path).LastWriteTimeUtc.Ticks
            });

            processed++;
            ReportProgress();
        }

        CompleteProgress(progressLogger);
        return maps;
    }

    private static bool ReconcileCurrentVersions(
        string customSongsDirectory,
        List<ArchiveFile> maps,
        LocalDatabase localDb,
        bool dryRun,
        bool purge,
        HashSet<string> plannedMoves,
        HashSet<string> plannedDeletes,
        bool verbose,
        IProgressLogHandler? progressLogger,
        CustomFileManager? synthDbManager)
    {
        bool databaseChanged = false;
        int totalComparisons = maps
            .GroupBy(map => map.Id)
            .Sum(group => Math.Max(0, group.Count(map => map.IsCurrent) - 1));
        int completedComparisons = 0;
        var totalTimer = Stopwatch.StartNew();
        var progressTimer = Stopwatch.StartNew();
        var rowColors = new RowColorAlternator();
        foreach (var idGroup in maps.GroupBy(map => map.Id))
        {
            var currentFiles = idGroup.Where(map => map.IsCurrent).ToList();
            if (currentFiles.Count < 2)
            {
                continue;
            }

            var published = currentFiles
                .Where(map => !map.IsDraft)
                .OrderByDescending(map => map.VersionNumber)
                .ThenByDescending(map => map.LastWriteUtcTicks)
                .ThenBy(map => map.Path, StringComparer.OrdinalIgnoreCase)
                .ToList();
            var drafts = currentFiles
                .Where(map => map.IsDraft)
                .OrderByDescending(map => map.VersionNumber)
                .ThenByDescending(map => map.LastWriteUtcTicks)
                .ThenBy(map => map.Path, StringComparer.OrdinalIgnoreCase)
                .ToList();
            var keep = new List<ArchiveFile>();
            if (published.Count > 0)
            {
                ArchiveFile latestPublished = published[0];
                keep.Add(latestPublished);
                foreach (var duplicateCandidate in published.Skip(1))
                {
                    if (!FilesAreIdentical(latestPublished.Path, duplicateCandidate.Path))
                    {
                        continue;
                    }

                    string fullPath = Path.GetFullPath(duplicateCandidate.Path);
                    if (dryRun)
                    {
                        plannedDeletes.Add(fullPath);
                        WriteSummaryLine(
                            progressLogger,
                            $"Would remove byte-identical current version " +
                            $"{Path.GetRelativePath(customSongsDirectory, duplicateCandidate.Path)}",
                            ConsoleOutput.WarningColor,
                            alternator: rowColors);
                    }
                    else if (!purge)
                    {
                        WriteSummaryLine(
                            progressLogger,
                            $"Keeping byte-identical current version " +
                            $"{Path.GetRelativePath(customSongsDirectory, duplicateCandidate.Path)}; " +
                            "pass --purge to remove it.",
                            ConsoleOutput.WarningColor,
                            alternator: rowColors);
                    }
                    else
                    {
                        File.Delete(duplicateCandidate.Path);
                        WriteSummaryLine(
                            progressLogger,
                            $"Removed byte-identical current version " +
                            $"{Path.GetRelativePath(customSongsDirectory, duplicateCandidate.Path)}",
                            ConsoleOutput.SuccessColor,
                            alternator: rowColors);
                        databaseChanged |= localDb.RemoveMapByPath(duplicateCandidate.Path);
                        synthDbManager?.DeleteSynthDbRowsForFileName(
                            Path.GetFileName(duplicateCandidate.Path),
                            duplicateCandidate.Hash);
                    }
                }
            }

            long latestPublishedWrite = published.Count > 0
                ? published.Max(map => map.LastWriteUtcTicks)
                : 0;
            if (drafts.Count > 0 &&
                (published.Count == 0 || drafts[0].LastWriteUtcTicks > latestPublishedWrite))
            {
                keep.Add(drafts[0]);
            }

            foreach (var oldFile in currentFiles.Where(map =>
                         !keep.Contains(map) &&
                         !plannedDeletes.Contains(Path.GetFullPath(map.Path))))
            {
                string fullPath = Path.GetFullPath(oldFile.Path);
                if (!File.Exists(oldFile.Path))
                {
                    WriteSummaryLine(
                        progressLogger,
                        $"Version disappeared before it could be archived: {oldFile.Path}",
                        ConsoleOutput.ErrorColor,
                        isError: true);
                    continue;
                }

                completedComparisons++;
                string destinationFolder = oldFile.IsDraft
                    ? ArchiveFolders.OldDrafts
                    : ArchiveFolders.OldVersions;
                LogProgress(
                    progressLogger,
                    true,
                    $"Checking current versions: {NumberFormatter.FormatCount(completedComparisons)}/{NumberFormatter.FormatCount(totalComparisons)} comparisons; " +
                    $"archiving {Path.GetFileName(oldFile.Path)} to {destinationFolder}.");
                if (progressTimer.Elapsed >= TimeSpan.FromSeconds(1) ||
                    completedComparisons == totalComparisons)
                {
                    string timing = completedComparisons == totalComparisons
                        ? $"{totalTimer.Elapsed.TotalSeconds:F1}s total"
                        : $"{progressTimer.Elapsed.TotalSeconds:F1}s since last update";
                    LogProgress(
                        progressLogger,
                        true,
                        $"Checked {NumberFormatter.FormatCount(completedComparisons)}/{NumberFormatter.FormatCount(totalComparisons)} current-version comparisons ({timing}).");
                    progressTimer.Restart();
                }

                if (dryRun)
                {
                    plannedMoves.Add(fullPath);
                    WriteSummaryLine(
                        progressLogger,
                        $"Would move superseded version {Path.GetRelativePath(customSongsDirectory, oldFile.Path)} " +
                        $"to {destinationFolder}",
                        ConsoleOutput.WarningColor,
                        alternator: rowColors);
                    continue;
                }

                string archiveDirectory = Path.Combine(customSongsDirectory, destinationFolder);
                Directory.CreateDirectory(archiveDirectory);
                string destinationPath = GetUniqueArchivePath(archiveDirectory, oldFile.Path);
                File.Move(oldFile.Path, destinationPath);
                WriteSummaryLine(
                    progressLogger,
                    $"Moved superseded version {Path.GetRelativePath(customSongsDirectory, oldFile.Path)} " +
                    $"to {Path.GetRelativePath(customSongsDirectory, destinationPath)}",
                    ConsoleOutput.SuccessColor,
                    alternator: rowColors);
                databaseChanged |= localDb.RemoveMapByPath(oldFile.Path);
                synthDbManager?.DeleteSynthDbRowsForFileName(
                    Path.GetFileName(oldFile.Path),
                    oldFile.Hash);
            }
        }

        CompleteProgress(progressLogger);
        return databaseChanged;
    }

    private static HashSet<string> RemoveIdenticalArchivedCopies(
        string customSongsDirectory,
        bool dryRun,
        bool purge,
        bool verbose,
        IProgressLogHandler? progressLogger,
        CustomFileManager? synthDbManager)
    {
        var plannedDeletes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var activeFilesByName = Directory.GetFiles(customSongsDirectory, "*.synth")
            .GroupBy(path => Path.GetFileName(path) ?? string.Empty, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.ToList(), StringComparer.OrdinalIgnoreCase);
        var archivedFilesByFolder = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);

        foreach (string archiveName in new[] { "OLD_DRAFTS", "OLD_VERSIONS" })
        {
            string archiveDirectory = Path.Combine(customSongsDirectory, archiveName);
            if (!Directory.Exists(archiveDirectory))
            {
                continue;
            }

            archivedFilesByFolder.Add(archiveName, Directory.GetFiles(archiveDirectory, "*.synth"));
        }

        int archivedFileCount = archivedFilesByFolder.Values.Sum(paths => paths.Length);
        var totalTimer = Stopwatch.StartNew();
        var progressTimer = Stopwatch.StartNew();
        var rowColors = new RowColorAlternator();
        int processed = 0;
        foreach (string archiveName in new[] { "OLD_DRAFTS", "OLD_VERSIONS" })
        {
            if (!archivedFilesByFolder.TryGetValue(archiveName, out var archivedPaths))
            {
                continue;
            }

            foreach (string archivedPath in archivedPaths)
            {
                processed++;
                if (progressTimer.Elapsed >= TimeSpan.FromSeconds(1) || processed == archivedFileCount)
                {
                    string timing = processed == archivedFileCount
                        ? $"{totalTimer.Elapsed.TotalSeconds:F1}s total"
                        : $"{progressTimer.Elapsed.TotalSeconds:F1}s since last update";
                    LogProgress(
                        progressLogger,
                        true,
                        $"Archive comparison scan: {NumberFormatter.FormatCount(processed)}/{NumberFormatter.FormatCount(archivedFileCount)} files ({timing}).");
                    progressTimer.Restart();
                }

                if (!activeFilesByName.TryGetValue(Path.GetFileName(archivedPath), out var activePaths))
                {
                    continue;
                }

                if (verbose)
                {
                    LogProgress(
                        progressLogger,
                        true,
                        $"Comparing archived copy {Path.GetFileName(archivedPath)} with {Pluralize.Count(activePaths.Count, "active file")}.");
                }
                else
                {
                    ConsoleOutput.WriteLogLine(
                        $"Checking archived copy {NumberFormatter.FormatCount(processed)}/{NumberFormatter.FormatCount(archivedFileCount)}: " +
                        $"{Path.GetFileName(archivedPath)} against {Pluralize.Count(activePaths.Count, "current file")}.");
                }

                bool identical = false;
                try
                {
                    identical = activePaths.Any(activePath => FilesAreIdentical(archivedPath, activePath));
                }
                catch (Exception e)
                {
                    ConsoleOutput.WriteErrorLine($"Failed to compare archived copy {archivedPath}: {e.Message}");
                    continue;
                }

                if (!identical)
                {
                    continue;
                }

                if (dryRun)
                {
                    plannedDeletes.Add(Path.GetFullPath(archivedPath));
                    WriteSummaryLine(
                        progressLogger,
                        $"Would remove byte-identical archived copy {Path.GetRelativePath(customSongsDirectory, archivedPath)}",
                        ConsoleOutput.WarningColor,
                        alternator: rowColors);
                }
                else if (!purge)
                {
                    WriteSummaryLine(
                        progressLogger,
                        $"Keeping byte-identical archived copy {Path.GetRelativePath(customSongsDirectory, archivedPath)}; " +
                        "pass --purge to remove it.",
                        ConsoleOutput.WarningColor,
                        alternator: rowColors);
                }
                else
                {
                    File.Delete(archivedPath);
                    WriteSummaryLine(
                        progressLogger,
                        $"Removed byte-identical archived copy {Path.GetRelativePath(customSongsDirectory, archivedPath)}",
                        ConsoleOutput.SuccessColor,
                        alternator: rowColors);
                    synthDbManager?.DeleteSynthDbRowsForFileName(
                        Path.GetFileName(archivedPath),
                        null);
                }
                break;
            }
        }

        if (archivedFileCount > 0)
        {
            LogProgress(
                progressLogger,
                true,
                $"Archive comparison scan: {NumberFormatter.FormatCount(archivedFileCount)}/{NumberFormatter.FormatCount(archivedFileCount)} files ({totalTimer.Elapsed.TotalSeconds:F1}s total).");
        }
        CompleteProgress(progressLogger);
        return plannedDeletes;
    }

    private static void LogStep(IProgressLogHandler? progressLogger, bool verbose, string message)
    {
        if (!verbose)
        {
            return;
        }

        string text = $"[summary] {message}";
        if (progressLogger != null)
        {
            progressLogger.RecordProgressLog(text);
        }
        else
        {
            ConsoleOutput.WriteLogLine(text);
        }
    }

    private static void LogProgress(IProgressLogHandler? progressLogger, bool verbose, string message)
    {
        if (!verbose)
        {
            return;
        }

        string text = $"[summary] {message}";
        if (progressLogger != null)
        {
            progressLogger.ProgressLog(text, 0);
        }
        else
        {
            ConsoleOutput.WriteLogLine(text);
        }
    }

    private static void CompleteProgress(IProgressLogHandler? progressLogger)
    {
        progressLogger?.CompleteProgressLog();
    }

    private static void WriteSummaryLine(
        IProgressLogHandler? progressLogger,
        string message,
        ConsoleColor color,
        bool isError = false,
        RowColorAlternator? alternator = null)
    {
        if (isError)
        {
            alternator?.Reset();
        }
        else
        {
            color = alternator?.Next(color) ?? color;
        }

        if (progressLogger != null && !Console.IsOutputRedirected)
        {
            progressLogger.RecordProgressLog(message);
        }
        else
        {
            ConsoleOutput.WriteLine(message, color, isError);
        }
    }

    private static string GetUniqueArchivePath(string archiveDirectory, string filePath)
    {
        string destinationPath = Path.Combine(archiveDirectory, Path.GetFileName(filePath));
        if (!File.Exists(destinationPath))
        {
            return destinationPath;
        }

        string name = Path.GetFileNameWithoutExtension(destinationPath);
        string extension = Path.GetExtension(destinationPath);
        return Path.Combine(archiveDirectory, $"{name}-{Guid.NewGuid():N}{extension}");
    }

    private static void PrintCurrentCounts(
        LocalDatabase localDb,
        List<ArchiveFile> maps,
        List<(string Path, string Folder, bool IsCurrent)> files)
    {
        var activeMapsById = maps
            .Where(map => map.IsCurrent)
            .GroupBy(map => map.Id)
            .ToDictionary(group => group.Key, group => group.ToList());
        foreach (var backup in maps
                     .Where(map => !map.IsCurrent && ArchiveFolders.IsCopyOnly(map.Folder))
                     .GroupBy(map => map.Id))
        {
            if (!activeMapsById.ContainsKey(backup.Key))
            {
                activeMapsById[backup.Key] = backup.ToList();
            }
        }
        var knownPaths = maps.Select(map => Path.GetFullPath(map.Path))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        int unidentifiedCurrentCount = files.Count(file =>
            file.IsCurrent && !knownPaths.Contains(Path.GetFullPath(file.Path)));
        int unidentifiedUnpublishedCount = files.Count(file =>
            ArchiveFolders.IsCopyOnly(file.Folder) &&
            !knownPaths.Contains(Path.GetFullPath(file.Path)));
        int draftCount = 0;
        int unpublishedCount = unidentifiedUnpublishedCount;
        int unconfirmedCount = 0;
        int unknownCount = 0;
        int removedCount = 0;
        int publishedCount = 0;
        int notOnZCount = unidentifiedCurrentCount;
        int convertCount = 0;
        int automapperCount = 0;

        foreach (var entry in activeMapsById)
        {
            int mapId = entry.Key;
            var group = entry.Value;
            if (group.Any(map => map.IsDraft))
            {
                draftCount++;
            }

            bool isRemoved = localDb.IsApiMapConfirmedMissing(mapId) ||
                localDb.IsContentRemoved(ContentType.Map, mapId);
            var cachedStatus = group
                .Where(map => map.HasApiStatus)
                .OrderByDescending(GetLocationPriority)
                .ThenByDescending(map => map.VersionNumber)
                .FirstOrDefault();
            bool isUnpublished = cachedStatus != null
                ? !cachedStatus.Published
                : group.Any(map => ArchiveFolders.IsCopyOnly(map.Folder));
            bool wasPublished = cachedStatus?.Published == true ||
                group.Any(map => map.WasEverPublished);
            bool isConfirmedAvailable = localDb.IsApiMapConfirmedAvailable(mapId);

            if (group.Any(map => map.BeatSaberConvert))
            {
                convertCount++;
            }
            if (group.Any(map => map.Automapper))
            {
                automapperCount++;
            }

            if (group.Any(map => map.IsDraft))
            {
                continue;
            }
            if (isRemoved)
            {
                removedCount++;
            }
            else if (isUnpublished && wasPublished && !isConfirmedAvailable)
            {
                unconfirmedCount++;
            }
            else if (isUnpublished)
            {
                unpublishedCount++;
            }
            else if (cachedStatus?.Published == true)
            {
                publishedCount++;
            }
            else if (group.Any(map => map.HasZMetadata))
            {
                unknownCount++;
            }
            else
            {
                notOnZCount++;
            }
        }

        int totalCurrentCount = draftCount + unpublishedCount + unconfirmedCount +
            unknownCount + removedCount + publishedCount + notOnZCount;
        ConsoleOutput.WriteInfo(
            $"Current beatmaps: {totalCurrentCount} | Not on Z: {notOnZCount} | DRAFT: {draftCount} | " +
            $"UNPUBLISHED: {unpublishedCount} | UNCONFIRMED: {unconfirmedCount} | " +
            $"UNCHECKED: {unknownCount} | REMOVED: {removedCount} | PUBLISHED: {publishedCount}");
        ConsoleOutput.WriteInfo(
            $"Current map types: Beat Saber converts {convertCount} | Automapper {automapperCount}");

        int[] missingWithoutActiveCopy = localDb.GetConfirmedMissingApiMapIdsCopy()
            .Where(id => !activeMapsById.ContainsKey(id))
            .OrderBy(id => id)
            .ToArray();
        if (missingWithoutActiveCopy.Length > 0)
        {
            string idList = string.Join(", ", missingWithoutActiveCopy.Take(20));
            string suffix = missingWithoutActiveCopy.Length > 20 ? ", ..." : "";
            ConsoleOutput.WriteWarning($"Confirmed missing with no active copy: {NumberFormatter.FormatCount(missingWithoutActiveCopy.Length)} " +
                $"(IDs {idList}{suffix})");
        }
    }

    private static void PrintVersionSummary(
        string customSongsDirectory,
        List<ArchiveFile> maps,
        HashSet<string> plannedMoves,
        bool dryRun)
    {
        var groups = maps
            .GroupBy(map => map.Id)
            .Select(group => new
            {
                Id = group.Key,
                Versions = group
                    .GroupBy(map => map.VersionKey)
                    .Select(version => new VersionGroup
                    {
                        Files = version.ToList(),
                        LocationPriority = version.Max(GetLocationPriority),
                        VersionNumber = version.Max(map => map.VersionNumber),
                        LastWriteUtcTicks = version.Max(map => map.LastWriteUtcTicks)
                    })
                    .OrderByDescending(version => version.LocationPriority)
                    .ThenByDescending(version => version.VersionNumber)
                    .ThenByDescending(version => version.LastWriteUtcTicks)
                    .ThenBy(version => version.Files.Min(map => map.Path), StringComparer.OrdinalIgnoreCase)
                    .ToList()
            })
            .Where(group => group.Versions.Count > 1)
            .OrderBy(group => group.Id)
            .ToList();

        if (groups.Count == 0)
        {
            ConsoleOutput.WriteBody("No beatmap IDs with multiple versions found.");
            return;
        }

        ConsoleOutput.WriteInfo($"Found {Pluralize.Count(groups.Count, "beatmap ID", "beatmap IDs")} with multiple versions:");
        foreach (var group in groups)
        {
            bool hasCurrent = group.Versions.Any(version => version.Files.Any(map => map.IsCurrent));
            string continuationIndent = new string(' ', $"ID {group.Id}: ".Length);
            for (int versionIndex = 0; versionIndex < group.Versions.Count; versionIndex++)
            {
                var version = group.Versions[versionIndex];
                var versionFiles = version.Files
                    .OrderByDescending(GetLocationPriority)
                    .ThenBy(map => map.Path, StringComparer.OrdinalIgnoreCase)
                    .Select(map =>
                    {
                        string relativePath = Path.GetRelativePath(customSongsDirectory, map.Path);
                        return dryRun && plannedMoves.Contains(Path.GetFullPath(map.Path))
                            ? $"{relativePath} (would move to OLD_VERSIONS)"
                            : relativePath;
                    });
                bool isCurrent = version.Files.Any(map => map.IsCurrent);
                string prefix = versionIndex == 0
                    ? $"ID {group.Id}: {(isCurrent ? "(Current) " : hasCurrent ? "" : "(No current copy) ")}"
                    : continuationIndent;
                ConsoleOutput.WriteLine(
                    $"{prefix}{string.Join(" | ", versionFiles)}",
                    isCurrent ? ConsoleOutput.SuccessColor : versionIndex == 0 && !hasCurrent ? ConsoleOutput.WarningColor : ConsoleOutput.BodyColor);
            }
        }
    }

    private static int GetLocationPriority(ArchiveFile map) =>
        map.IsCurrent ? 3 :
        ArchiveFolders.IsCopyOnly(map.Folder) ? 2 :
        ArchiveFolders.IsMoveOnly(map.Folder) ? 1 : 0;

    private static bool TryReadMetadata(string filePath, out int? id, out string? hash)
    {
        id = null;
        hash = null;
        try
        {
            using var archive = ZipFile.OpenRead(filePath);
            var metadataEntry = archive.Entries.FirstOrDefault(entry =>
                string.Equals(Path.GetFileName(entry.FullName), MetadataFileName, StringComparison.OrdinalIgnoreCase));
            if (metadataEntry == null)
            {
                return false;
            }

            if (metadataEntry.Length > MaxMetadataEntryBytes)
            {
                return false;
            }

            using var reader = new StreamReader(metadataEntry.Open());
            var metadata = JObject.Parse(reader.ReadToEnd());
            if (!int.TryParse(metadata["id"]?.ToString(), out int parsedId) || parsedId < 1)
            {
                return false;
            }

            id = parsedId;
            hash = metadata["hash"]?.ToString()?.Trim();
            return true;
        }
        catch (Exception e) when (
            e is IOException ||
            e is InvalidDataException ||
            e is UnauthorizedAccessException ||
            e is Newtonsoft.Json.JsonException)
        {
            return false;
        }
    }

    private static int? GetIdFromFileName(string filePath)
    {
        string name = Path.GetFileNameWithoutExtension(filePath);
        if (name.StartsWith("DRAFT-", StringComparison.OrdinalIgnoreCase))
        {
            name = name.Substring("DRAFT-".Length);
        }

        int separator = name.IndexOf('-');
        string idText = separator >= 0 ? name.Substring(0, separator) : name;
        return int.TryParse(idText, out int id) && id > 0 ? id : null;
    }

    private static string GetVersionTag(string filePath)
    {
        string name = Path.GetFileNameWithoutExtension(filePath);
        if (name.StartsWith("DRAFT-", StringComparison.OrdinalIgnoreCase))
        {
            name = name.Substring("DRAFT-".Length);
        }

        int idSeparator = name.IndexOf('-');
        if (idSeparator < 0 || idSeparator + 1 >= name.Length)
        {
            return "";
        }

        string nextPart = name.Substring(idSeparator + 1);
        int versionSeparator = nextPart.IndexOf('-');
        string versionCandidate = versionSeparator >= 0
            ? nextPart.Substring(0, versionSeparator)
            : nextPart;
        return versionCandidate.Length > 1 &&
               (versionCandidate[0] == 'v' || versionCandidate[0] == 'V') &&
               int.TryParse(versionCandidate.Substring(1), out _)
            ? versionCandidate.ToUpperInvariant()
            : "";
    }

    private static int GetVersionNumber(string versionTag) =>
        versionTag.Length > 1 && int.TryParse(versionTag.Substring(1), out int versionNumber)
            ? versionNumber
            : 0;

    private static bool FilesAreIdentical(string firstPath, string secondPath)
    {
        var firstInfo = new FileInfo(firstPath);
        var secondInfo = new FileInfo(secondPath);
        if (firstInfo.Length != secondInfo.Length)
        {
            return false;
        }

        using var sha256 = SHA256.Create();
        using var firstStream = File.OpenRead(firstPath);
        byte[] firstHash = sha256.ComputeHash(firstStream);
        using var secondStream = File.OpenRead(secondPath);
        byte[] secondHash = sha256.ComputeHash(secondStream);
        return firstHash.SequenceEqual(secondHash);
    }
}
