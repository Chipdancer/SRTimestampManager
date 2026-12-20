using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using SRTimestampLib;
using SRTimestampLib.Models;

namespace SRCustomLib
{
    /// <summary>
    /// Retrieve SynthRiders maps from various sources
    /// </summary>
    public class MapRepo
    {
        private readonly ISRLogHandler _logger;
        private readonly CustomFileManager _customFileManager;
        private readonly DownloadManagerZ _repoZ;
        private readonly DownloadManagerSyn _repoSyn;
        private readonly CustomMapRepoTorrent? _repoTorrent;

        private bool _useZ;
        private bool _useSyn;
        private bool _useTorrent;

        public MapRepo(
            ISRLogHandler logger,
            bool useZ = true,
            bool useSyn = false,
            bool useTorrent = false,
            CustomFileManager? customFileManager = null,
            ContentApiSource? zApiSource = null,
            ContentApiSource? synApiSource = null)
        {
            _logger = logger;

            _customFileManager = customFileManager ?? new CustomFileManager(logger);

            _useZ = useZ;
            _useSyn = useSyn;
            _useTorrent = useTorrent;

            _repoZ = new DownloadManagerZ(logger, _customFileManager, zApiSource);
            _repoSyn = new DownloadManagerSyn(
                logger,
                _customFileManager,
                synApiSource?.GetCollectionUrl(ContentType.Map),
                synApiSource);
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
        public async Task<DownloadResult> TryDownloadWithFallbacks(DateTime cutoffTimeUtc, List<string>? difficultySelections, CancellationToken cancellationToken)
        {
            if (_customFileManager.DryRun)
            {
                if (!_useZ)
                {
                    return DownloadResult.failure;
                }

                _logger.DebugLog("Dry run: querying Synthriderz listings without downloading maps or using fallbacks");
                return await _repoZ.DownloadSongsSinceTime(cutoffTimeUtc, difficultySelections, cancellationToken);
            }

            var result = DownloadResult.failure;

            // First, try Z download
            if (_useZ)
            {
                _logger.DebugLog("Attempting to download from Z...");
                result = await _repoZ.DownloadSongsSinceTime(cutoffTimeUtc, difficultySelections, cancellationToken);
            }

            if ((!result.Success || result.NewMapsFailed > 0) && _useSyn)
            {
                // Fallback on synplicity
                _logger.DebugLog("Attempting to download from Synplicity...");
                result = CombineResults(
                    result,
                    await _repoSyn.DownloadSongsSinceTime(
                        cutoffTimeUtc,
                        difficultySelections,
                        cancellationToken));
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
