using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using SynthRiderzManager.Core;
using SynthRiderzManager.Core.Models;

namespace SynthRiderzManager.Content
{
    /// <summary>
    /// Retrieve SynthRiders maps from various sources
    /// </summary>
    public class MapRepo
    {
        private readonly ILogHandler _logger;
        private readonly CustomFileManager _customFileManager;
        private readonly SynthriderzDownloadManager _synthriderzRepo;
        private readonly SynplicityDownloadManager _synplicityRepo;
        private readonly CustomMapRepoTorrent? _repoTorrent;

        private bool _useSynthriderz;
        private bool _useSynplicity;
        private bool _useTorrent;

        public MapRepo(
            ILogHandler logger,
            bool useSynthriderz = true,
            bool useSynplicity = false,
            bool useTorrent = false,
            CustomFileManager? customFileManager = null,
            ContentApiSource? synthriderzApiSource = null,
            ContentApiSource? synplicityApiSource = null)
        {
            _logger = logger;

            _customFileManager = customFileManager ?? new CustomFileManager(logger);

            _useSynthriderz = useSynthriderz;
            _useSynplicity = useSynplicity;
            _useTorrent = useTorrent;

            _synthriderzRepo = new SynthriderzDownloadManager(logger, _customFileManager, synthriderzApiSource);
            _synplicityRepo = new SynplicityDownloadManager(
                logger,
                _customFileManager,
                synplicityApiSource?.GetCollectionUrl(ContentType.Map),
                synplicityApiSource);
            _repoTorrent = useTorrent ? new CustomMapRepoTorrent(logger, _customFileManager) : null;
        }

        public async Task Initialize(CancellationToken cancellationToken = default)
        {
            await _customFileManager.Initialize(cancellationToken);

            // Start with a clean download dir, so everything can be moved over via the torrent itself
            FileUtils.EmptyDirectory(FileUtils.TorrentDownloadDirectory);
        }

        /// <summary>
        /// Tries to download songs since the given cutoffTime, with any of the given difficulties, from various sources (fallbacks as necessary)
        /// </summary>
        /// <param name="cutoffTimeUtc"></param>
        /// <param name="difficultySelections"></param>
        /// <returns></returns>
        public async Task<DownloadResult> TryDownloadWithFallbacks(
            DateTime cutoffTimeUtc,
            List<string>? difficultySelections,
            CancellationToken cancellationToken,
            bool suppressDatabaseSave = false,
            bool finalizeProgress = true)
        {
            if (_customFileManager.DryRun)
            {
                if (!_useSynthriderz)
                {
                    return DownloadResult.failure;
                }

                _logger.DebugLog("Dry run: querying Synthriderz listings without downloading maps or using fallbacks");
                return await _synthriderzRepo.DownloadSongsSinceTime(
                    cutoffTimeUtc,
                    difficultySelections,
                    cancellationToken,
                    suppressDatabaseSave,
                    finalizeProgress);
            }

            var result = DownloadResult.failure;

            // First, try Z download
            if (_useSynthriderz)
            {
                _logger.DebugLog("Attempting to download from Z...");
                result = await _synthriderzRepo.DownloadSongsSinceTime(
                    cutoffTimeUtc,
                    difficultySelections,
                    cancellationToken,
                    suppressDatabaseSave,
                    finalizeProgress);
            }

            if ((!result.Success || result.NewMapsFailed > 0) && _useSynplicity)
            {
                // Fallback on synplicity
                _logger.DebugLog("Attempting to download from Synplicity...");
                result = CombineResults(
                    result,
                    await _synplicityRepo.DownloadSongsSinceTime(
                        cutoffTimeUtc,
                        difficultySelections,
                        cancellationToken,
                        suppressDatabaseSave,
                        finalizeProgress));
            }

            if ((!result.Success || result.NewMapsFailed > 0) && _useTorrent)
            {
                // Fallback on torrent

                // Ensure the torrent repo is initialized. Done here so it doesn't have to happen if we have a working site
                if (!_repoTorrent!.IsInitialized)
                {
                    _logger.DebugLog("Setting up torrent map source...");
                    await _repoTorrent.Initialize();
                }

                _logger.DebugLog("Attempting to download from torrent...");
                HashSet<string>? diffSet = NormalizeDifficulties(difficultySelections);
                var downloadedMaps = await _repoTorrent!.DownloadMaps(
                    diffSet,
                    cutoffTimeUtc,
                    cancellationToken);

                int downloadedCount = downloadedMaps?.Count ?? 0;
                result = CombineResults(
                    result,
                    new DownloadResult(downloadedMaps != null, downloadedCount, downloadedCount));
            }

            return result;
        }

        internal static HashSet<string>? NormalizeDifficulties(List<string>? difficultySelections) =>
            difficultySelections == null || difficultySelections.Count == 0
                ? null
                : new HashSet<string>(difficultySelections);

        /// <summary>
        /// Merges a fallback source's result into the result so far. Sources list
        /// overlapping maps, so the larger found count wins and successful downloads add up.
        /// </summary>
        internal static DownloadResult CombineResults(DownloadResult first, DownloadResult second)
        {
            if (second.NewMapsFound == 0 && second.NewMapsDownloaded == 0 && second.NewMapsFailed == 0)
            {
                return second.Success && first.NewMapsFound == 0 && first.NewMapsFailed == 0
                    ? second
                    : first;
            }

            int found = Math.Max(first.NewMapsFound, second.NewMapsFound);
            int downloaded = Math.Min(found, first.NewMapsDownloaded + second.NewMapsDownloaded);
            int failed = Math.Max(0, found - downloaded);
            return new DownloadResult(
                failed == 0 && (first.Success || second.Success),
                found,
                downloaded,
                failed);
        }
    }
}
