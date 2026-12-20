// Avoid annoying warnings in Unity
#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MonoTorrent;
using MonoTorrent.Client;
using SRCustomLib.Models;
using SRTimestampLib;
using SRTimestampLib.Models;

namespace SRCustomLib
{
    /// <summary>
    /// Provides map information and download via magnet torrent link
    /// </summary>
    public class CustomMapRepoTorrent
    {
        // Useful for testing, to not need to resolve the magnet file every time.
        private readonly bool CacheTorrentFile = true;

        /// <summary>
        /// This is used if we don't have a cached file and can't get an online one for some reason.
        /// It should be updated each release, but it'll be out of date quickly, so the main source of truth is the online magnet file.
        /// </summary>
        private string FallbackMagnetLinkHardCoded =
            "magnet:?xt=urn:btih:c2c904b7be20bb9bdcb4d2bf3b0e8dcbfba3e428&dn=CustomSongs&tr=udp%3a%2f%2ftracker.opentrackr.org%3a1337%2fannounce&tr=udp%3a%2f%2fopen.tracker.cl%3a1337%2fannounce&tr=udp%3a%2f%2ftracker.torrent.eu.org%3a451%2fannounce&tr=udp%3a%2f%2fopen.stealth.si%3a80%2fannounce&tr=udp%3a%2f%2fexplodie.org%3a6969%2fannounce&tr=udp%3a%2f%2fexodus.desync.com%3a6969%2fannounce&tr=udp%3a%2f%2ftracker.tiny-vps.com%3a6969%2fannounce&tr=udp%3a%2f%2fopen.free-tracker.ga%3a6969%2fannounce&tr=http%3a%2f%2ft.jaekr.sh%3a6969%2fannounce&tr=http%3a%2f%2fshubt.net%3a2710%2fannounce&tr=http%3a%2f%2fshare.hkg-fansub.info%3a80%2fannounce.php&tr=http%3a%2f%2fservandroidkino.ru%3a80%2fannounce&tr=http%3a%2f%2fretracker.spark-rostov.ru%3a80%2fannounce&tr=http%3a%2f%2fhome.yxgz.club%3a6969%2fannounce&tr=http%3a%2f%2ffinbytes.org%3a80%2fannounce.php&tr=http%3a%2f%2f0123456789nonexistent.com%3a80%2fannounce&tr=udp%3a%2f%2fwepzone.net%3a6969%2fannounce&tr=udp%3a%2f%2fttk2.nbaonlineservice.com%3a6969%2fannounce&tr=udp%3a%2f%2ftracker2.dler.org%3a80%2fannounce&tr=udp%3a%2f%2ftracker.tryhackx.org%3a6969%2fannounce";

        private CancellationTokenSource _cts;
        private readonly ISRLogHandler _logger;
        private MagnetLink? _magnetLink;
        private readonly MagnetLinkRepo _magnetLinkRepo;
        private readonly MapMetadataRepo _mapMetadataRepo;
        private Torrent? _songTorrent;

        /// <summary>
        /// FileName from torrent -> the file information
        /// </summary>
        // private Dictionary<string, MapMetadata> _mapsByFileName = new();

        private ClientEngine _clientEngine;
        private TorrentManager? _songTorrentManager;
        private CustomFileManager _customFileManager;

        public bool IsInitialized { get; private set; }

        public CustomMapRepoTorrent(ISRLogHandler logger, CustomFileManager? customFileManager = null)
        {
            _logger = logger;
            _cts = new CancellationTokenSource();

            _magnetLinkRepo = new MagnetLinkRepo(_logger);
            _mapMetadataRepo = new MapMetadataRepo(_logger);

            var engineSettings = new EngineSettingsBuilder()
            {
                CacheDirectory = FileUtils.TorrentCacheDirectory
            }.ToSettings();
            _clientEngine = new ClientEngine(engineSettings);

            _customFileManager = customFileManager ?? new CustomFileManager(_logger);
        }

        ~CustomMapRepoTorrent()
        {
            _cts?.Cancel();
        }

        private void RefreshCts(TimeSpan? timeout = null)
        {
            _cts.Cancel();

            if (timeout.HasValue)
            {
                _cts = new CancellationTokenSource(timeout.Value);
            }
            else
            {
                _cts = new CancellationTokenSource();
            }
        }

        /// <summary>
        /// Do any necessary setup/initialization (i.e. updating metadata for all songs before doing further queries).
        /// This is expected to be called before any other query method.
        /// </summary>
        /// <returns></returns>
        public async Task Initialize()
        {
            if (IsInitialized)
                return;

            await _mapMetadataRepo.Initialize();

            // Get updated link
            _magnetLink = await _magnetLinkRepo.TryGetMagnetLinkAsync() ?? MagnetLink.Parse(FallbackMagnetLinkHardCoded);

            var localTimestampMappings = await _customFileManager.GetLocalTimestampMappings();
            await RefreshMapMetadata(localTimestampMappings);

            IsInitialized = true;
        }

        internal static string GetFinalMapPath(string relativeFilePath)
        {
            string fileName = Path.GetFileName(relativeFilePath.Replace('\\', '/'));
            return Path.GetFullPath(Path.Combine(FileUtils.CustomSongsPath, fileName));
        }

        /// <summary>
        /// Prepares the torrent manager for file downloads by excluding any unintended downloads from the manager.
        /// This indirectly updates file metadata where it is missing
        /// </summary>
        /// <param name="torrentManager"></param>
        /// <param name="includedDifficulties"></param>
        /// <param name="startTimestampSec"></param>
        /// <returns></returns>
        private async Task<List<ITorrentManagerFile>> FilterMapsForDownload(TorrentManager torrentManager, HashSet<string>? includedDifficulties = null, long startTimestampSec = 0, CancellationToken cancellationToken = default)
        {
            var toDownload = new List<ITorrentManagerFile>();
            var alreadyDownloaded = 0;
            int totalFiles = torrentManager.Files.Count;
            int processedFiles = 0;
            var progressLogger = _logger as ISRProgressLogHandler;
            void ReportMetadataProgress()
            {
                string progress = $"Checking torrent map metadata: {processedFiles}/{totalFiles} {Pluralize.Word(totalFiles, "file")}";
                string selected = $"Selected {Pluralize.Count(toDownload.Count, "map")} for download";
                if (progressLogger != null)
                {
                    progressLogger.ProgressLog(progress, 0);
                    progressLogger.ProgressLog(selected, 1);
                }
                else
                {
                    _logger.DebugLog($"{progress}; {selected}");
                }
            }

            ReportMetadataProgress();
            try
            {
                foreach (var file in torrentManager.Files)
                {
                    try
                    {
                        var fileName = Path.GetFileName(file.Path);
                        var mapMetadata = await _mapMetadataRepo.GetMetadataWithFallbacks(fileName, TimeSpan.FromSeconds(10), cancellationToken);
                        if (mapMetadata == null)
                        {
                            _logger.ErrorLog($"No metadata found for file {fileName}; skipping");
                            continue;
                        }

                        if (_customFileManager.ShouldSkipMap(mapMetadata.BeatSaberConvert, mapMetadata.Automapper))
                        {
                            _logger.DebugLog($"Skipping {fileName} due to map-type filters");
                            continue;
                        }

                        if (!string.IsNullOrEmpty(mapMetadata.DownloadedPath) &&
                            File.Exists(mapMetadata.DownloadedPath))
                        {
                            if (string.IsNullOrWhiteSpace(mapMetadata.Hash) ||
                                string.Equals(
                                    await FileUtils.ComputeSha256HexAsync(
                                        mapMetadata.DownloadedPath,
                                        cancellationToken),
                                    mapMetadata.Hash,
                                    StringComparison.OrdinalIgnoreCase))
                            {
                                alreadyDownloaded++;
                                continue;
                            }
                            _logger.DebugLog(
                                $"Local copy of {fileName} does not match the cached hash; downloading again.");
                        }

                        // Check time. If there's no time, then assume it's newer than the site or cached list, so should be downloaded
                        if (mapMetadata.PublishedAtTimestampSec > 0 && mapMetadata.PublishedAtTimestampSec < startTimestampSec)
                        {
                            continue;
                        }

                        if (includedDifficulties != null)
                        {
                            if (mapMetadata.SupportedDifficulties == null)
                            {
                                _logger.DebugLog("No difficulties available in metadata; skipping song");
                                continue;
                            }

                            var diffIsIncluded = false;
                            foreach (var diff in mapMetadata.SupportedDifficulties)
                            {
                                if (includedDifficulties.Contains(diff))
                                {
                                    diffIsIncluded = true;
                                    break;
                                }
                            }

                            if (!diffIsIncluded)
                            {
                                _logger.DebugLog("Ignoring song; matching difficulty not found");
                                continue;
                            }
                        }

                        _logger.DebugLog($"Marking {fileName} for download");
                        await torrentManager.SetFilePriorityAsync(file, Priority.Normal);
                        toDownload.Add(file);
                    }
                    finally
                    {
                        processedFiles++;
                        if (processedFiles % 25 == 0 || processedFiles == totalFiles)
                        {
                            ReportMetadataProgress();
                        }
                    }
                }

                _logger.DebugLog($"Already downloaded {alreadyDownloaded} maps; skipping those");

                await _mapMetadataRepo.PersistCache();
                ReportMetadataProgress();
                if (progressLogger != null)
                {
                    progressLogger.ProgressLog("Torrent metadata checks complete", 0);
                }

                return toDownload;
            }
            finally
            {
                progressLogger?.CompleteProgressLog();
            }
        }

        /// <summary>
        /// Downloads the map with the given filename if it is present in the torrent
        /// </summary>
        /// <param name="fileName">The name of the resulting file, including extension (.synth)</param>
        /// <returns>Path to the downloaded file, or null if failed</returns>
        public async Task<string?> DownloadMapFromFilename(string fileName)
        {
            // Prep for download
            var manager = await GetManagerAllDoNotDownload();
            if (manager == null)
                return null;

            // Select the file for download
            List<ITorrentManagerFile> toDownload = new();
            foreach (var file in manager.Files)
            {
                if (Path.GetFileName(file.Path) == fileName)
                {
                    await manager.SetFilePriorityAsync(file, Priority.Normal);
                    toDownload.Add(file);
                    break;
                }
            }

            // Download
            var downloaded = await DownloadInternal(manager, toDownload);
            if (downloaded == null || downloaded.Count != 1)
            {
                _logger.ErrorLog("Download failed");
                return null;
            }

            return downloaded[0].FilePath;
        }

        /// <summary>
        /// Does the actual downloading of the given files, and updates any necessary internal state with their contents
        /// </summary>
        /// <param name="manager"></param>
        /// <param name="toDownload"></param>
        /// <returns></returns>
        private async Task<List<MapZMetadata>?> DownloadInternal(TorrentManager manager, List<ITorrentManagerFile> toDownload)
        {
            List<MapZMetadata> downloadedMaps = new List<MapZMetadata>();

            _logger.DebugLog($"Starting {Pluralize.Count(toDownload.Count, "download")}...");
            RefreshCts(TimeSpan.FromHours(1));
            var success = await DownloadAllSync(manager, _cts.Token);
            if (!success && !_cts.IsCancellationRequested)
            {
                _logger.DebugLog("Torrent download failed; stopping and retrying once...");
                try
                {
                    await manager.StopAsync();
                }
                catch (Exception e)
                {
                    _logger.DebugLog($"Stop before retry failed: {e.Message}");
                }
                success = await DownloadAllSync(manager, _cts.Token);
            }
            if (!success)
            {
                _logger.ErrorLog("Download failed!");
                return null;
            }

            _logger.DebugLog("Done downloading. Moving files...");
            var filesMoved = 0;
            var filesSkipped = 0;
            var filesDeleted = 0;
            int processedFiles = 0;
            var progressLogger = _logger as ISRProgressLogHandler;
            bool useLiveProgress = progressLogger != null;
            void ReportMoveProgress(bool force = false)
            {
                if (!force && processedFiles % 10 != 0)
                {
                    return;
                }

                string status =
                    $"Processed {processedFiles}/{toDownload.Count} | Downloaded {filesMoved} | Skipped {filesSkipped} | Deleted {filesDeleted}";
                if (useLiveProgress && progressLogger != null)
                {
                    progressLogger.ProgressLog("Processing downloaded torrent maps...", 0);
                    progressLogger.ProgressLog(status, 1);
                }
                else
                {
                    _logger.DebugLog(status);
                }
            }

            ReportMoveProgress(force: true);
            try
            {
                foreach (var file in toDownload)
                {
                    try
                    {
                        if (File.Exists(file.DownloadCompleteFullPath))
                        {
                            var parsed = await CustomFileManager.ParseLocalMap(file.DownloadCompleteFullPath, _logger);
                            if (parsed == null)
                            {
                                _logger.ErrorLog($"Failed to parse at {file.DownloadCompleteFullPath}; deleting and skipping");
                                FileUtils.DeleteFile(file.DownloadCompleteFullPath, _logger);
                                filesDeleted++;
                                continue;
                            }

                            var targetPath = GetFinalMapPath(file.Path);
                            if (!FileUtils.MoveFileOverwrite(file.DownloadCompleteFullPath, targetPath, _logger))
                            {
                                _logger.ErrorLog(
                                    $"Failed to move file {file.DownloadCompleteFullPath} to custom songs dir! Skipping");
                                filesSkipped++;
                                continue;
                            }

                            parsed.FilePath = targetPath;
                            downloadedMaps.Add(parsed);

                            filesMoved++;
                            string message = $"Downloaded new beatmap: {Path.GetFileName(targetPath)}";
                            if (progressLogger != null)
                            {
                                progressLogger.RecordProgressLog(message);
                            }
                            else
                            {
                                _logger.DebugLog(message);
                            }
                        }
                        else if (File.Exists(file.DownloadIncompleteFullPath))
                        {
                            _logger.ErrorLog($"Incomplete download at {file.DownloadIncompleteFullPath}; deleting");
                            filesDeleted++;
                            FileUtils.DeleteFile(file.DownloadIncompleteFullPath, _logger);
                        }
                        else
                        {
                            _logger.ErrorLog($"File {file.Path} download failed (not found); skipping");
                            filesSkipped++;
                        }
                    }
                    finally
                    {
                        processedFiles++;
                        ReportMoveProgress();
                    }
                }
            }
            finally
            {
                if (useLiveProgress && progressLogger != null)
                {
                    progressLogger.CompleteProgressLog();
                }
            }
            ReportMoveProgress(force: true);
            if (useLiveProgress && progressLogger != null)
            {
                progressLogger.ProgressLog($"Finished processing downloaded files: {filesMoved} downloaded", 0);
                progressLogger.CompleteProgressLog();
            }

            filesDeleted += RemoveEmptyDownloadedFiles(downloadedMaps, _logger);

            _logger.DebugLog($"{filesMoved} files moved, {filesDeleted} deleted, {filesSkipped} skipped");

            // Only bother with imports and db updates if there were actually any new songs updated
            if (downloadedMaps.Count > 0)
            {
                // await _customFileManager.AddLocalMaps(downloadedMaps.Select(mapMetadata => mapMetadata.FilePath).ToList());
                var numProcessed = 0;
                var numIndexed = 0;
                if (useLiveProgress && progressLogger != null)
                {
                    progressLogger.ProgressLog("Importing downloaded beatmaps...", 0);
                    progressLogger.ProgressLog($"Processed 0/{downloadedMaps.Count} | Indexed 0", 1);
                }
                try
                {
                    foreach (var map in downloadedMaps)
                    {
                        if (await _customFileManager.AddLocalMap(map.FilePath, null))
                        {
                            numIndexed++;
                        }

                        numProcessed++;
                        if (useLiveProgress && progressLogger != null &&
                            (numProcessed % 10 == 0 || numProcessed == downloadedMaps.Count))
                        {
                            progressLogger.ProgressLog(
                                $"Processed {numProcessed}/{downloadedMaps.Count} | Indexed {numIndexed}",
                                1);
                        }
                        if (numProcessed % 10 == 0)
                        {
                            await Task.Yield();
                        }
                    }
                }
                finally
                {
                    if (useLiveProgress && progressLogger != null)
                    {
                        progressLogger.ProgressLog(
                            $"Beatmap import complete: {numProcessed} processed | {numIndexed} indexed",
                            0);
                        progressLogger.CompleteProgressLog();
                    }
                }
                await _customFileManager.db.Save();

                // Might as well fix the timestamps while we're here :)
                await _customFileManager.ApplyLocalMappings(await _customFileManager.GetLocalTimestampMappings());

                // Update the actual SR database as well, for faster game import (and ensured accuracy)
                await _customFileManager.UpdateSynthDBTimestamps(
                    filePathsToUpdate: _customFileManager.GetNewlyAddedMapPaths());
            }

            return downloadedMaps;
        }

        internal static int RemoveEmptyDownloadedFiles(
            List<MapZMetadata> downloadedMaps,
            ISRLogHandler logger)
        {
            int deleted = 0;
            for (int i = downloadedMaps.Count - 1; i >= 0; i--)
            {
                MapZMetadata map = downloadedMaps[i];
                if (File.Exists(map.FilePath) && new FileInfo(map.FilePath).Length == 0)
                {
                    logger.ErrorLog($"Downloaded map is empty; deleting {map.FilePath}");
                    if (FileUtils.DeleteFile(map.FilePath, logger))
                    {
                        deleted++;
                    }
                    downloadedMaps.RemoveAt(i);
                }
            }
            return deleted;
        }

        /// <summary>
        /// Downloads all songs, with the given filters.
        /// </summary>
        /// <param name="includedDifficulties">If set, only download songs that have one of the included difficulties. If null, download all difficulties.</param>
        /// <param name="startTime">Only maps published after this time will be included. Default is 0, so all maps.</param>
        /// <returns>Downloaded map data, or empty list if none found. Returns null on error.</returns>
        public async Task<List<MapZMetadata>?> DownloadMaps(HashSet<string>? includedDifficulties = null, DateTimeOffset startTime = default, CancellationToken cancellationToken = default)
        {
            // Prep for download
            var manager = await GetManagerAllDoNotDownload();
            if (manager == null)
                return null;

            _logger.DebugLog("Filtering maps...");

            // Filter. All start as DoNotDownload, so just enable valid maps
            var startTimestampSec = startTime.ToUnixTimeSeconds();
            var toDownload = await FilterMapsForDownload(manager, includedDifficulties, startTimestampSec, cancellationToken);

            // Do the actual downloading
            if (toDownload.Count == 0)
            {
                _logger.DebugLog("No maps marked for download; up-to-date");
                return new List<MapZMetadata>();
            }

            return await DownloadInternal(manager, toDownload);
        }

        /// <summary>
        /// Downloads all songs that are marked for download, and waits for all downloads to finish
        /// </summary>
        /// <param name="manager"></param>
        /// <param name="token"></param>
        private async Task<bool> DownloadAllSync(TorrentManager manager, CancellationToken token)
        {
            var downloadCompleted = new TaskCompletionSource<bool>();
            // Canceled token cancels the download
            await using var registration = token.Register(() =>
            {
                _logger.DebugLog("Cancelled, setting false");
                downloadCompleted.SetResult(false);
            });

            _logger.DebugLog("Starting download...");
            await manager.StartAsync();

            _logger.DebugLog("Waiting for download...");
            var lastProgress = -1.0;
            var progressLogger = _logger as ISRProgressLogHandler;
            bool useLiveProgress = progressLogger != null && !Console.IsOutputRedirected;
            if (useLiveProgress && progressLogger != null)
            {
                progressLogger.ProgressLog("Downloading selected torrent maps...", 0);
                progressLogger.ProgressLog("Download progress: 0%", 1);
            }
            try
            {
                while (!downloadCompleted.Task.IsCompleted)
                {
                    if (manager.State == TorrentState.Downloading && Math.Abs(manager.PartialProgress - lastProgress) >= 1f)
                    {
                        if (useLiveProgress && progressLogger != null)
                        {
                            progressLogger.ProgressLog(
                                $"Download progress: {(int)manager.PartialProgress}%",
                                1);
                        }
                        else
                        {
                            _logger.DebugLog($"  Progress: {(int)manager.PartialProgress}%");
                        }
                        lastProgress = manager.PartialProgress;
                    }

                    if (manager.State == TorrentState.Error)
                    {
                        _logger.ErrorLog($"Error while downloading! {manager.Error}");
                        downloadCompleted.SetResult(false);
                    }

                    if (manager.State == TorrentState.Stopped)
                    {
                        _logger.DebugLog($"Stopped. Partial progress is {manager.PartialProgress}");
                        if (manager.PartialProgress >= 100)
                        {
                            downloadCompleted.SetResult(true);
                        }
                        else
                        {
                            downloadCompleted.SetResult(false);
                        }
                    }

                    if (manager.State == TorrentState.Seeding)
                    {
                        // Must be done if we're here
                        _logger.DebugLog("Seeding! Marking as done to stop");
                        downloadCompleted.SetResult(true);
                    }

                    await Task.Delay(1000, token);
                }
            }
            finally
            {
                if (useLiveProgress && progressLogger != null)
                {
                    progressLogger.CompleteProgressLog();
                }
            }

            var isSuccess = downloadCompleted.Task.IsCompletedSuccessfully && downloadCompleted.Task.Result;

            if (!isSuccess)
            {
                _logger.ErrorLog("Failed download!");
                return false;
            }

            // Stop once we finish, to avoid seeding
            _logger.DebugLog("Stopping download...");
            await manager.StopAsync();
            _logger.DebugLog("Stopped");
            await _clientEngine.RemoveAsync(manager, RemoveMode.KeepAllData);

            return true;
        }

        private async Task<Torrent?> GetTorrent()
        {
            if (_songTorrent == null)
            {
                // Try from cache first
                if (CacheTorrentFile)
                {
                    _songTorrent = GetTorrentFromCache();
                }

                // Get from mag link if not found
                if (_magnetLink != null)
                {
                    _songTorrent ??= await GetTorrentFromMagLink(_magnetLink);
                }
            }

            return _songTorrent;
        }

        /// <summary>
        /// Gets the latest map list from the magnet link
        /// </summary>
        /// <returns></returns>
        private async Task RefreshMapMetadata(LocalMapTimestampMappings localTimestampMappings)
        {
            _logger.DebugLog("Refreshing map metadata...");
            var torrent = await GetTorrent();
            if (torrent == null)
                return;

            // Get all files found within the latest torrent
            // _mapsByFileName.Clear();
            var files = torrent.Files;

            var numFiles = files.Count;
            _logger.DebugLog($"Found {numFiles} files in torrent");
            int processedFiles = 0;
            var progressLogger = _logger as ISRProgressLogHandler;
            void ReportMetadataProgress(bool force = false)
            {
                if (!force && processedFiles % 500 != 0)
                {
                    return;
                }

                string status = $"Cached {processedFiles}/{numFiles} torrent files";
                if (progressLogger != null)
                {
                    progressLogger.ProgressLog("Refreshing torrent map metadata...", 0);
                    progressLogger.ProgressLog(status, 1);
                }
                else
                {
                    _logger.DebugLog(status);
                }
            }

            ReportMetadataProgress(force: true);
            try
            {
                for (var i = 0; i < numFiles; i++)
                {
                    var file = files[i];
                    try
                    {
                        var trimmedName = file.Path.Trim();
                        if (!trimmedName.EndsWith(".synth"))
                        {
                            _logger.DebugLog($"Skipping non-map file {file.Path}");
                            continue;
                        }

                        var metadata = new MapMetadata
                        {
                            FileName = trimmedName,
                            DownloadedPath = GetFinalMapPath(trimmedName),
                            PublishedAtTimestampSec = 0
                        };

                        if (localTimestampMappings.TryGetPublishedAtForFilename(trimmedName, out var publishedAt))
                        {
                            metadata.PublishedAtTimestampSec = (int)(publishedAt - DateTime.UnixEpoch).TotalSeconds;
                        }

                        _mapMetadataRepo.AddToCache(metadata);
                    }
                    finally
                    {
                        processedFiles++;
                        ReportMetadataProgress();
                    }
                }

                await _mapMetadataRepo.PersistCache();
                ReportMetadataProgress(force: true);
                if (progressLogger != null)
                {
                    progressLogger.ProgressLog($"Cached metadata for {numFiles} torrent files", 0);
                }
            }
            finally
            {
                progressLogger?.CompleteProgressLog();
            }
        }

        /// <summary>
        /// Creates a fresh TorrentManager from the torrent, initialized with no files set to download.
        /// </summary>
        /// <returns></returns>
        private async Task<TorrentManager?> GetManagerAllDoNotDownload()
        {
            if (_songTorrentManager != null)
            {
                await _clientEngine.RemoveAsync(_songTorrentManager);
            }

            var torrent = GetTorrentFromCache() ?? await GetTorrentFromMagLink(_magnetLink!);
            if (torrent == null)
                return null;

            _songTorrentManager = await _clientEngine.AddAsync(torrent, FileUtils.TorrentDownloadDirectory);

            _logger.DebugLog($"Torrent has {_songTorrentManager.Files.Count} files");

            // Start with no files downloaded
            _logger.DebugLog("Unselecting all files to start...");
            var numProcessed = 0;
            var numFiles = _songTorrentManager.Files.Count;
            var progressLogger = _logger as ISRProgressLogHandler;
            void ReportPriorityProgress(bool force = false)
            {
                if (!force && numProcessed % 100 != 0)
                {
                    return;
                }

                string status = $"Prepared {numProcessed}/{numFiles} torrent files";
                if (progressLogger != null)
                {
                    progressLogger.ProgressLog("Preparing torrent map list...", 0);
                    progressLogger.ProgressLog(status, 1);
                }
                else
                {
                    _logger.DebugLog(status);
                }
            }

            ReportPriorityProgress(force: true);
            try
            {
                foreach (var file in _songTorrentManager.Files)
                {
                    await _songTorrentManager.SetFilePriorityAsync(file, Priority.DoNotDownload);
                    numProcessed++;
                    ReportPriorityProgress();
                }

                ReportPriorityProgress(force: true);
            }
            finally
            {
                progressLogger?.CompleteProgressLog();
            }
            _logger.DebugLog("TorrentManager created with all maps set to DoNotDownload");
            return _songTorrentManager;
        }

        private async Task CacheTorrentAsync(byte[] torrentBytes)
        {
            var torrentCacheLocation = FileUtils.CachedTorrentFile;
            await FileUtils.WriteToFile(torrentBytes, torrentCacheLocation, _logger);
        }

        private static Torrent? GetTorrentFromCache()
        {
            var torrentCacheLocation = FileUtils.CachedTorrentFile;
            if (Torrent.TryLoad(torrentCacheLocation, out Torrent? torrent))
                return torrent;

            return null;
        }

        /// <summary>
        /// Gets the Torrent from the mag link, doing necessary parsing
        /// </summary>
        /// <param name="magLink"></param>
        /// <returns></returns>
        private async Task<Torrent?> GetTorrentFromMagLink(MagnetLink magLink)
        {
            RefreshCts(TimeSpan.FromSeconds(300));

            try
            {
                _logger.DebugLog("Getting torrent from magnet link (this can take a few minutes)...");
                var torrentFileBytes = await _clientEngine.DownloadMetadataAsync(magLink, _cts.Token);
                _logger.DebugLog("Parsing torrent...");
                var writeableTorrentBytes = torrentFileBytes.ToArray();
                var torrent = await Torrent.LoadAsync(writeableTorrentBytes);

                if (CacheTorrentFile)
                {
                    await CacheTorrentAsync(writeableTorrentBytes);
                }

                return torrent;
            }
            catch (OperationCanceledException ex)
            {
                _logger.ErrorLog($"Failed to get torrent from magnet link (timed out): {ex.Message}");
                return null;
            }
        }
    }
}
