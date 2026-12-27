using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using SynthRiderzManager.Content;
using SynthRiderzManager.Core;
using SynthRiderzManager.Core.Models;
using Xunit;

namespace SynthRiderzManager.Tests
{
    [Collection("FileUtils")]
    [Trait("Category", "Network")]
    public sealed class CdnRepositoryInstallerTests : IDisposable
    {
        private readonly string _directory;
        private readonly string _synthRoot;
        private readonly string _customSongs;
        private readonly TestLogger _logger = new();

        public CdnRepositoryInstallerTests()
        {
            _directory = Path.Combine(
                Path.GetTempPath(),
                "srtimestamp-cdn-repo-" + Guid.NewGuid().ToString("N"));
            _synthRoot = Path.Combine(_directory, "SynthRidersUC");
            _customSongs = Path.Combine(_synthRoot, "CustomSongs");
            Directory.CreateDirectory(_customSongs);
            Directory.CreateDirectory(Path.Combine(_directory, "persistent"));
            FileUtils.OverrideSynthCustomContentDir = _synthRoot;
            FileUtils.OverridePersistentFolder = Path.Combine(_directory, "persistent");
        }

        public void Dispose()
        {
            FileUtils.OverrideSynthCustomContentDir = "";
            FileUtils.OverridePersistentFolder = "";
            try
            {
                Directory.Delete(_directory, recursive: true);
            }
            catch (IOException)
            {
            }
        }


        [Fact]
        public async Task InstallAsync_ClearsAStaleRemovalTombstone()
        {
            string key = "beatmaps/42/42-v2-song.synth";
            byte[] payload = CreateArchive(42, "hash-42-v2");
            var seed = new LocalDatabase(_logger);
            seed.MarkContentRemoved(
                ContentType.Map,
                42,
                new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc));
            Assert.True(await seed.Save());
            MapItem map = CreateMap(42, key, published: true, isDraft: false);
            using var server = new TestHttpServer();
            server.Enqueue(200, ListingXml((key, payload)));
            server.Enqueue(200, payload);

            CdnRepositoryResult result = await InstallAsync(
                server,
                new Dictionary<int, CdnContentStatus>
                {
                    [42] = new CdnContentStatus(42, CdnPublication.Published, map),
                });

            Assert.True(result.Success, string.Join(" | ", _logger.ErrorMessages));
            var loaded = new LocalDatabase(_logger);
            Assert.True(await loaded.LoadExisting());
            Assert.False(loaded.IsContentRemoved(ContentType.Map, 42));
        }


        [Fact]
        public async Task InstallAsync_DefaultSkipsDraftsUnpublishedAndOlderVersions()
        {
            string publishedV1 = "beatmaps/42/42-v1-song.synth";
            string publishedV2 = "beatmaps/42/42-v2-song.synth";
            string draftV2 = "beatmaps/77/DRAFT-77-v2-song.synth";
            string unpublishedV2 = "beatmaps/88/88-v2-song.synth";
            byte[] publishedV1Payload = CreateArchive(42, "hash-42-v1");
            byte[] publishedV2Payload = CreateArchive(42, "hash-42-v2");
            byte[] draftPayload = CreateArchive(77, "hash-77-v2");
            byte[] unpublishedPayload = CreateArchive(88, "hash-88-v2");
            using var server = new TestHttpServer();
            server.Enqueue(200, ListingXml(
                (publishedV1, publishedV1Payload),
                (publishedV2, publishedV2Payload),
                (draftV2, draftPayload),
                (unpublishedV2, unpublishedPayload)));
            server.Enqueue(200, publishedV2Payload);

            CdnRepositoryResult result = await InstallAsync(
                server,
                new Dictionary<int, CdnContentStatus>
                {
                    [42] = new CdnContentStatus(
                        42,
                        CdnPublication.Published,
                        CreateMap(42, publishedV2, published: true, isDraft: false)),
                    [77] = new CdnContentStatus(
                        77,
                        CdnPublication.Draft,
                        CreateMap(77, draftV2, published: true, isDraft: true)),
                    [88] = new CdnContentStatus(
                        88,
                        CdnPublication.Unpublished,
                        CreateMap(88, unpublishedV2, published: false, isDraft: false)),
                });

            Assert.True(result.Success, string.Join(" | ", _logger.ErrorMessages));
            Assert.Equal(1, result.FilesFound);
            Assert.Equal(1, result.FilesMissing);
            Assert.Equal(1, result.MapsPublished);
            Assert.Equal(1, result.MapsDraft);
            Assert.Equal(1, result.MapsUnpublished);
            Assert.Equal(2, server.RequestCount);
            Assert.True(File.Exists(Path.Combine(_customSongs, Path.GetFileName(publishedV2))));
            Assert.False(File.Exists(Path.Combine(_customSongs, Path.GetFileName(publishedV1))));
            Assert.False(File.Exists(Path.Combine(_customSongs, Path.GetFileName(draftV2))));
            Assert.False(File.Exists(Path.Combine(_customSongs, Path.GetFileName(unpublishedV2))));
        }

        [Fact]
        public async Task InstallAsync_PublishedMapRoutesCurrentAndOldVersions()
        {
            string v1Key = "beatmaps/42/42-v1-song.synth";
            string v2Key = "beatmaps/42/42-v2-song.synth";
            byte[] v1 = CreateArchive(42, "hash-42-v1", uploadedAt: "2023-01-01T00:00:00Z");
            byte[] v2 = CreateArchive(42, "hash-42-v2", uploadedAt: "2023-01-01T00:00:00Z");
            MapItem map = CreateMap(42, v2Key, published: true, isDraft: false);
            map.published_at = "2024-06-01T12:00:00Z";
            using var server = new TestHttpServer();
            server.Enqueue(200, ListingXml((v2Key, v2), (v1Key, v1)));
            server.Enqueue(200, v2);
            server.Enqueue(200, v1);

            CdnRepositoryResult result = await InstallAsync(
                server,
                new Dictionary<int, CdnContentStatus>
                {
                    [42] = new CdnContentStatus(42, CdnPublication.Published, map),
                },
                latestVersionOnly: false);

            Assert.True(result.Success, string.Join(" | ", _logger.ErrorMessages));
            Assert.True(File.Exists(Path.Combine(_customSongs, Path.GetFileName(v2Key))));
            Assert.True(File.Exists(Path.Combine(
                _customSongs,
                ArchiveFolders.OldVersions,
                Path.GetFileName(v1Key))));
            Assert.False(File.Exists(Path.Combine(_customSongs, Path.GetFileName(v1Key))));
            Assert.Equal(
                new DateTime(2024, 6, 1, 12, 0, 0, DateTimeKind.Utc),
                File.GetLastWriteTimeUtc(Path.Combine(_customSongs, Path.GetFileName(v2Key))));
            Assert.Equal(
                new DateTime(2024, 7, 19, 14, 18, 8, DateTimeKind.Utc),
                File.GetLastWriteTimeUtc(Path.Combine(
                    _customSongs,
                    ArchiveFolders.OldVersions,
                    Path.GetFileName(v1Key))));
        }

        [Fact]
        public async Task InstallAsync_PublishedMapRoutesOldDraftToOldDrafts()
        {
            string draftKey = "beatmaps/42/DRAFT-42-v1-song.synth";
            string publishedKey = "beatmaps/42/42-v2-song.synth";
            byte[] draft = CreateArchive(42, "hash-42-v1");
            byte[] published = CreateArchive(42, "hash-42-v2");
            MapItem map = CreateMap(42, publishedKey, published: true, isDraft: false);
            using var server = new TestHttpServer();
            server.Enqueue(200, ListingXml((publishedKey, published), (draftKey, draft)));
            server.Enqueue(200, draft);
            server.Enqueue(200, published);

            CdnRepositoryResult result = await InstallAsync(
                server,
                new Dictionary<int, CdnContentStatus>
                {
                    [42] = new CdnContentStatus(42, CdnPublication.Published, map),
                },
                latestVersionOnly: false);

            Assert.True(result.Success, string.Join(" | ", _logger.ErrorMessages));
            Assert.True(File.Exists(Path.Combine(
                _customSongs,
                ArchiveFolders.OldDrafts,
                Path.GetFileName(draftKey))));
            Assert.False(File.Exists(Path.Combine(
                _customSongs,
                ArchiveFolders.OldVersions,
                Path.GetFileName(draftKey))));
        }

        [Fact]
        public async Task InstallAsync_PublishedMapKeepsNewerDraftInOldDrafts()
        {
            string publishedKey = "beatmaps/9675/9675-Jinlinji-ZaxasawaQa.synth";
            string draftKey = "beatmaps/9675/DRAFT-9675-v1-Jinlinji-ZaxasawaQa.synth";
            byte[] published = CreateArchive(9675, "hash-9675-v5");
            byte[] draft = CreateArchive(9675, "hash-9675-v1");
            string publishedPath = Path.Combine(_customSongs, Path.GetFileName(publishedKey));
            string draftPath = Path.Combine(
                _customSongs,
                ArchiveFolders.OldDrafts,
                Path.GetFileName(draftKey));
            Directory.CreateDirectory(Path.GetDirectoryName(draftPath)!);
            await File.WriteAllBytesAsync(publishedPath, published);
            await File.WriteAllBytesAsync(draftPath, draft);
            MapItem map = CreateMap(9675, publishedKey, published: true, isDraft: false);
            using var server = new TestHttpServer();
            server.Enqueue(200, ListingXmlWithTimes(
                (publishedKey, published, "2024-01-01T00:00:00Z"),
                (draftKey, draft, "2026-01-01T00:00:00Z")));

            CdnRepositoryResult result = await InstallAsync(
                server,
                new Dictionary<int, CdnContentStatus>
                {
                    [9675] = new CdnContentStatus(9675, CdnPublication.Published, map),
                });

            Assert.True(result.Success, string.Join(" | ", _logger.ErrorMessages));
            Assert.Equal(1, result.FilesFound);
            Assert.True(File.Exists(draftPath));
            Assert.False(File.Exists(Path.Combine(_customSongs, Path.GetFileName(draftKey))));
            Assert.DoesNotContain(
                result.Changes!,
                change => change.Action == "move" &&
                    string.Equals(
                        Path.GetFileName(change.Path),
                        Path.GetFileName(draftKey),
                        StringComparison.OrdinalIgnoreCase));
        }

        [Fact]
        public async Task InstallAsync_DraftRoutesCurrentToCustomSongsAndOldToOldDrafts()
        {
            string v1Key = "beatmaps/77/DRAFT-77-v1-song.synth";
            string v2Key = "beatmaps/77/DRAFT-77-v2-song.synth";
            byte[] v1 = CreateArchive(77, "hash-77-v1", uploadedAt: "2023-01-01T00:00:00Z");
            byte[] v2 = CreateArchive(77, "hash-77-v2", uploadedAt: "2023-02-01T00:00:00Z");
            MapItem map = CreateMap(77, v2Key, published: true, isDraft: true);
            using var server = new TestHttpServer();
            server.Enqueue(200, ListingXml((v2Key, v2), (v1Key, v1)));
            server.Enqueue(200, v2);
            server.Enqueue(200, v1);

            CdnRepositoryResult result = await InstallAsync(
                server,
                new Dictionary<int, CdnContentStatus>
                {
                    [77] = new CdnContentStatus(77, CdnPublication.Draft, map),
                },
                latestVersionOnly: false,
                includeDrafts: true);

            Assert.True(result.Success, string.Join(" | ", _logger.ErrorMessages));
            Assert.True(File.Exists(Path.Combine(_customSongs, Path.GetFileName(v2Key))));
            Assert.True(File.Exists(Path.Combine(
                _customSongs,
                ArchiveFolders.OldDrafts,
                Path.GetFileName(v1Key))));
            Assert.False(Directory.Exists(Path.Combine(_customSongs, ArchiveFolders.OldVersions)));
        }

        [Fact]
        public async Task InstallAsync_UnpublishedMapKeepsAnUnpublishedCopy()
        {
            string v1Key = "beatmaps/88/88-v1-song.synth";
            string v2Key = "beatmaps/88/88-v2-song.synth";
            byte[] v1 = CreateArchive(88, "hash-88-v1");
            byte[] v2 = CreateArchive(88, "hash-88-v2");
            MapItem map = CreateMap(88, v2Key, published: false, isDraft: false);
            using var server = new TestHttpServer();
            server.Enqueue(200, ListingXml((v2Key, v2), (v1Key, v1)));
            server.Enqueue(200, v2);
            server.Enqueue(200, v1);

            CdnRepositoryResult result = await InstallAsync(
                server,
                new Dictionary<int, CdnContentStatus>
                {
                    [88] = new CdnContentStatus(88, CdnPublication.Unpublished, map),
                },
                latestVersionOnly: false,
                includeUnpublished: true);

            Assert.True(result.Success, string.Join(" | ", _logger.ErrorMessages));
            Assert.True(File.Exists(Path.Combine(_customSongs, Path.GetFileName(v2Key))));
            Assert.True(File.Exists(Path.Combine(
                _customSongs,
                ArchiveFolders.OldVersions,
                Path.GetFileName(v1Key))));
            Assert.True(File.Exists(Path.Combine(
                _customSongs,
                ArchiveFolders.Unpublished,
                Path.GetFileName(v2Key))));
            Assert.Equal(1, result.FilesCopied);
        }

        [Fact]
        public async Task InstallAsync_IndexesTwoIdsThatShareAHash()
        {
            string firstKey = "beatmaps/100/100-song.synth";
            string secondKey = "beatmaps/101/101-song.synth";
            byte[] first = CreateArchive(100, "shared-hash");
            byte[] second = CreateArchive(101, "shared-hash");
            using var server = new TestHttpServer();
            server.Enqueue(200, ListingXml((firstKey, first), (secondKey, second)));
            server.Enqueue(200, first);
            server.Enqueue(200, second);

            MapItem firstMap = CreateMap(100, firstKey, published: true, isDraft: false);
            firstMap.hash = "shared-hash";
            MapItem secondMap = CreateMap(101, secondKey, published: true, isDraft: false);
            secondMap.hash = "shared-hash";
            CdnRepositoryResult result = await InstallAsync(
                server,
                new Dictionary<int, CdnContentStatus>
                {
                    [100] = new CdnContentStatus(100, CdnPublication.Published, firstMap),
                    [101] = new CdnContentStatus(101, CdnPublication.Published, secondMap),
                });

            Assert.True(result.Success, string.Join(" | ", _logger.ErrorMessages));
            Assert.True(result.Downloaded == 2, result.ToString());
            var loaded = new LocalDatabase(_logger);
            Assert.True(await loaded.LoadExisting());
            Assert.Equal(2, loaded.GetFromHashAll("shared-hash").Count);
            ContentMetadataSnapshot? cdnMetadata = loaded.GetContentMetadata(
                DownloadPolicy.FormatContentKey(ContentType.Map, 100));
            Assert.NotNull(cdnMetadata);
            Assert.Equal(
                new DateTime(2024, 7, 19, 14, 18, 8, DateTimeKind.Utc),
                cdnMetadata.CdnLastModifiedUtc);
            Assert.NotNull(loaded.GetFromPath(Path.Combine(_customSongs, Path.GetFileName(firstKey))));
            Assert.NotNull(loaded.GetFromPath(Path.Combine(_customSongs, Path.GetFileName(secondKey))));
            Assert.DoesNotContain(
                _logger.ErrorMessages,
                message => message.Contains("Failed to register"));
        }

        [Fact]
        public async Task InstallAsync_RemovedMapCopiesActiveFileToRemoved()
        {
            string key = "beatmaps/99/99-v2-song.synth";
            byte[] payload = CreateArchive(99, "hash-99-v2");
            string activePath = Path.Combine(_customSongs, Path.GetFileName(key));
            File.WriteAllBytes(activePath, payload);
            using var server = new TestHttpServer();
            server.Enqueue(200, ListingXml((key, payload)));

            CdnRepositoryResult result = await InstallAsync(
                server,
                new Dictionary<int, CdnContentStatus>
                {
                    [99] = new CdnContentStatus(99, CdnPublication.Removed, null),
                });

            Assert.True(result.Success, string.Join(" | ", _logger.ErrorMessages));
            Assert.Equal(0, result.Downloaded);
            Assert.Equal(1, result.FilesCopied);
            Assert.True(File.Exists(activePath));
            Assert.True(File.Exists(Path.Combine(
                _customSongs,
                ArchiveFolders.Removed,
                Path.GetFileName(key))));
        }

        [Fact]
        public async Task InstallAsync_OldVersionsUseCdnLastModified()
        {
            string v1Key = "beatmaps/42/42-v1-song.synth";
            string v2Key = "beatmaps/42/42-v2-song.synth";
            byte[] v1 = CreateArchive(42, "hash-42-v1", uploadedAt: "2023-01-01T00:00:00Z");
            byte[] v2 = CreateArchive(42, "hash-42-v2", uploadedAt: "2023-01-01T00:00:00Z");
            MapItem map = CreateMap(42, v2Key, published: true, isDraft: false);
            map.published_at = "2024-06-01T12:00:00Z";
            using var server = new TestHttpServer();
            server.Enqueue(200, ListingXmlWithTimes(
                (v2Key, v2, "2023-05-01T00:00:00Z"),
                (v1Key, v1, "2022-04-01T00:00:00Z")));
            server.Enqueue(200, v2);
            server.Enqueue(200, v1);

            CdnRepositoryResult result = await InstallAsync(
                server,
                new Dictionary<int, CdnContentStatus>
                {
                    [42] = new CdnContentStatus(42, CdnPublication.Published, map),
                },
                latestVersionOnly: false);

            Assert.True(result.Success, string.Join(" | ", _logger.ErrorMessages));
            Assert.Equal(
                new DateTime(2024, 6, 1, 12, 0, 0, DateTimeKind.Utc),
                File.GetLastWriteTimeUtc(Path.Combine(_customSongs, Path.GetFileName(v2Key))));
            Assert.Equal(
                new DateTime(2022, 4, 1, 0, 0, 0, DateTimeKind.Utc),
                File.GetLastWriteTimeUtc(Path.Combine(
                    _customSongs,
                    ArchiveFolders.OldVersions,
                    Path.GetFileName(v1Key))));
        }

        [Fact]
        public async Task InstallAsync_FallbackCurrentDraftDoesNotUseApiTimestamp()
        {
            string v1Key = "beatmaps/42/DRAFT-42-v1-song.synth";
            string v2Key = "beatmaps/42/DRAFT-42-v2-song.synth";
            byte[] v1 = CreateArchive(
                42,
                "hash-42-v1",
                trackDataModified: "2022-01-01T00:00:00Z");
            byte[] v2 = CreateArchive(
                42,
                "hash-42-v2",
                trackDataModified: "2022-02-01T00:00:00Z");
            MapItem map = CreateMap(42, "beatmaps/42/DRAFT-42-v3-song.synth", published: true, isDraft: false);
            map.published_at = "2024-06-01T12:00:00Z";
            using var server = new TestHttpServer();
            server.Enqueue(200, ListingXmlWithTimes(
                (v2Key, v2, "2024-07-01T00:00:00Z"),
                (v1Key, v1, "2024-06-30T00:00:00Z")));
            server.Enqueue(200, v1);
            server.Enqueue(200, v2);

            CdnRepositoryResult result = await InstallAsync(
                server,
                new Dictionary<int, CdnContentStatus>
                {
                    [42] = new CdnContentStatus(42, CdnPublication.Published, map),
                },
                latestVersionOnly: false);

            Assert.True(result.Success, string.Join(" | ", _logger.ErrorMessages));
            string v1Path = Path.Combine(
                _customSongs,
                ArchiveFolders.OldDrafts,
                Path.GetFileName(v1Key));
            string v2Path = Path.Combine(
                _customSongs,
                ArchiveFolders.OldDrafts,
                Path.GetFileName(v2Key));
            Assert.True(File.Exists(v1Path), string.Join(" | ", _logger.ErrorMessages));
            Assert.True(File.Exists(v2Path), string.Join(" | ", _logger.ErrorMessages));
            Assert.Equal(
                new DateTime(2022, 2, 1, 0, 0, 0, DateTimeKind.Utc),
                File.GetLastWriteTimeUtc(v2Path));
            Assert.Equal(
                new DateTime(2022, 1, 1, 0, 0, 0, DateTimeKind.Utc),
                File.GetLastWriteTimeUtc(v1Path));
        }

        [Fact]
        public async Task InstallAsync_OldVersionsUseNewestTrackDataTimestamp()
        {
            string v1Key = "beatmaps/42/42-v1-song.synth";
            string v2Key = "beatmaps/42/42-v2-song.synth";
            byte[] v1 = CreateArchive(
                42,
                "hash-42-v1",
                trackDataModified: "2022-03-01T00:00:00Z");
            byte[] v2 = CreateArchive(
                42,
                "hash-42-v2",
                trackDataModified: "2024-05-01T00:00:00Z");
            MapItem map = CreateMap(42, v2Key, published: true, isDraft: false);
            map.published_at = "2024-06-01T12:00:00Z";
            using var server = new TestHttpServer();
            server.Enqueue(200, ListingXmlWithTimes(
                (v2Key, v2, "2024-07-01T00:00:00Z"),
                (v1Key, v1, "2024-07-02T00:00:00Z")));
            server.Enqueue(200, v1);
            server.Enqueue(200, v2);

            CdnRepositoryResult result = await InstallAsync(
                server,
                new Dictionary<int, CdnContentStatus>
                {
                    [42] = new CdnContentStatus(42, CdnPublication.Published, map),
                },
                latestVersionOnly: false);

            Assert.True(result.Success, string.Join(" | ", _logger.ErrorMessages));
            Assert.Equal(
                new DateTime(2024, 6, 1, 12, 0, 0, DateTimeKind.Utc),
                File.GetLastWriteTimeUtc(Path.Combine(_customSongs, Path.GetFileName(v2Key))));
            Assert.Equal(
                new DateTime(2022, 3, 1, 0, 0, 0, DateTimeKind.Utc),
                File.GetLastWriteTimeUtc(Path.Combine(
                    _customSongs,
                    ArchiveFolders.OldVersions,
                    Path.GetFileName(v1Key))));
        }

        [Fact]
        public async Task InstallAsync_LocalMirrorUsesCachedPublishedFilenameForCurrent()
        {
            string mirrorRoot = Path.Combine(_directory, "mirror");
            string mirrorMapDirectory = Path.Combine(mirrorRoot, "beatmaps", "9675");
            Directory.CreateDirectory(mirrorMapDirectory);
            string publishedKey = "9675-Jinlinji-ZaxasawaQa.synth";
            string strayKey = "9675-v2-The-Baseballs-Umbrella-Single-Edit-Picoiva.synth";
            string publishedPath = Path.Combine(mirrorMapDirectory, publishedKey);
            string strayPath = Path.Combine(mirrorMapDirectory, strayKey);
            await File.WriteAllBytesAsync(
                publishedPath,
                CreateArchive(9675, "hash-9675-v5"));
            await File.WriteAllBytesAsync(
                strayPath,
                CreateArchive(9675, "hash-9675-stray"));
            File.SetLastWriteTimeUtc(publishedPath, new DateTime(2025, 3, 19, 22, 34, 33, DateTimeKind.Utc));
            File.SetLastWriteTimeUtc(strayPath, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
            var seed = new LocalDatabase(_logger);
            seed.RecordContentMetadata(new ContentMetadataSnapshot
            {
                ContentKey = "map:9675",
                ContentType = ContentType.Map,
                SiteId = 9675,
                SiteVersion = 5,
                SiteHash = "hash-9675-v5",
                Published = true,
                IsDraft = false,
                Title = "Jīnlínjiǎ(金鳞甲)",
                Artist = "洛天依",
                Mapper = "ZaxasawaQa",
                Filename = publishedKey,
                FetchedAtUtc = DateTime.UtcNow,
            });
            Assert.True(await seed.Save(force: true), string.Join(" | ", _logger.ErrorMessages));
            var installer = new CdnRepositoryInstaller(
                CdnCatalog.ForLocalMirror(mirrorRoot),
                new LocalCdnStatusProvider(),
                new CustomFileManager(_logger),
                _logger);

            CdnRepositoryResult result = await installer.InstallAsync(
                new CdnRepositoryOptions(
                    _customSongs,
                    DryRun: true,
                    MaxConcurrentDownloads: 1));

            Assert.True(result.Success, string.Join(" | ", _logger.ErrorMessages));
            Assert.Equal(1, result.FilesFound);
            CdnInstallPlanItem change = Assert.Single(result.Changes!);
            Assert.Equal(Path.Combine(_customSongs, publishedKey), change.Path);
        }

        [Fact]
        public async Task InstallAsync_LocalMirrorIgnoresAStrayFileFromAnotherMap()
        {
            string mirrorRoot = Path.Combine(_directory, "mirror");
            string mirrorMapDirectory = Path.Combine(mirrorRoot, "beatmaps", "9675");
            Directory.CreateDirectory(mirrorMapDirectory);
            string publishedKey = "9675-Jinlinji-ZaxasawaQa.synth";
            string strayKey = "9675-v2-The-Baseballs-Umbrella-Single-Edit-Picoiva.synth";
            string draftKey = "DRAFT-9675-v1-Jinlinji-ZaxasawaQa.synth";
            await File.WriteAllBytesAsync(
                Path.Combine(mirrorMapDirectory, publishedKey),
                CreateArchive(9675, "hash-9675-v5"));
            await File.WriteAllBytesAsync(
                Path.Combine(mirrorMapDirectory, strayKey),
                CreateArchive(9675, "hash-9675-stray"));
            await File.WriteAllBytesAsync(
                Path.Combine(mirrorMapDirectory, draftKey),
                CreateArchive(9675, "hash-9675-v1"));
            var installer = new CdnRepositoryInstaller(
                CdnCatalog.ForLocalMirror(mirrorRoot),
                new LocalCdnStatusProvider(),
                new CustomFileManager(_logger),
                _logger);

            CdnRepositoryResult result = await installer.InstallAsync(
                new CdnRepositoryOptions(
                    _customSongs,
                    DryRun: true,
                    LatestVersionOnly: false,
                    MaxConcurrentDownloads: 1));

            Assert.True(result.Success, string.Join(" | ", _logger.ErrorMessages));
            Assert.Equal(2, result.FilesFound);
            Assert.DoesNotContain(
                result.Changes!,
                change => change.Path.Contains("The-Baseballs", StringComparison.OrdinalIgnoreCase));
            Assert.Contains(
                _logger.DebugMessages,
                message => message.Contains("different map", StringComparison.Ordinal));
        }

        [Fact]
        public async Task InstallAsync_KeepsNewerDraftArchivedForPublishedMap()
        {
            string draftKey = "beatmaps/42/DRAFT-42-v11-song.synth";
            string publishedKey = "beatmaps/42/42-v2-song.synth";
            byte[] payload = CreateArchive(42, "hash-42");
            MapItem map = CreateMap(42, publishedKey, published: true, isDraft: false);
            using var server = new TestHttpServer();
            server.Enqueue(200, ListingXmlWithTimes(
                (publishedKey, payload, "2023-01-01T00:00:00Z"),
                (draftKey, payload, "2024-01-01T00:00:00Z")));
            server.Enqueue(200, payload);

            CdnRepositoryResult result = await InstallAsync(
                server,
                new Dictionary<int, CdnContentStatus>
                {
                    [42] = new CdnContentStatus(42, CdnPublication.Published, map),
                });

            Assert.True(result.Success, string.Join(" | ", _logger.ErrorMessages));
            Assert.True(File.Exists(Path.Combine(_customSongs, Path.GetFileName(publishedKey))));
            Assert.False(File.Exists(Path.Combine(_customSongs, Path.GetFileName(draftKey))));
        }

        [Fact]
        public async Task InstallAsync_RemovedMapRoutesFilesToRemovedAndFixesTimestamp()
        {
            string v1Key = "beatmaps/99/99-v1-song.synth";
            string v2Key = "beatmaps/99/99-v2-song.synth";
            byte[] v1 = CreateArchive(
                99,
                "hash-99-v1",
                uploadedAt: "2023-01-01T00:00:00Z",
                beatmapModified: "2024-05-06T07:08:08Z");
            byte[] v2 = CreateArchive(
                99,
                "hash-99-v2",
                uploadedAt: "2023-01-01T00:00:00Z",
                beatmapModified: "2024-05-06T07:08:08Z");
            using var server = new TestHttpServer();
            server.Enqueue(200, ListingXml((v2Key, v2), (v1Key, v1)));
            server.Enqueue(200, v2);
            server.Enqueue(200, v1);

            CdnRepositoryResult result = await InstallAsync(
                server,
                new Dictionary<int, CdnContentStatus>
                {
                    [99] = new CdnContentStatus(99, CdnPublication.Removed, null),
                },
                latestVersionOnly: false);

            Assert.True(result.Success, string.Join(" | ", _logger.ErrorMessages));
            string removedV1 = Path.Combine(
                _customSongs,
                ArchiveFolders.Removed,
                Path.GetFileName(v1Key));
            string removedV2 = Path.Combine(
                _customSongs,
                ArchiveFolders.Removed,
                Path.GetFileName(v2Key));
            Assert.True(File.Exists(removedV1));
            Assert.True(File.Exists(removedV2));
            Assert.Equal(
                new DateTime(2024, 7, 19, 14, 18, 8, DateTimeKind.Utc),
                File.GetLastWriteTimeUtc(removedV2));
        }

        [Fact]
        public async Task InstallAsync_ReusesMetadataRepairedFileWithDifferentSize()
        {
            string key = "beatmaps/42/42-song.synth";
            byte[] cdnPayload = CreateArchive(42, "hash-42");
            byte[] repairedLocal = CreateArchive(
                42,
                "hash-42",
                beatmapModified: "2024-01-01T00:00:00Z");
            File.WriteAllBytes(Path.Combine(_customSongs, Path.GetFileName(key)), repairedLocal);
            MapItem map = CreateMap(42, key, published: true, isDraft: false);
            map.hash = "hash-42";
            using var server = new TestHttpServer();
            server.Enqueue(200, ListingXml((key, cdnPayload)));

            CdnRepositoryResult result = await InstallAsync(
                server,
                new Dictionary<int, CdnContentStatus>
                {
                    [42] = new CdnContentStatus(42, CdnPublication.Published, map),
                });

            Assert.True(result.Success, string.Join(" | ", _logger.ErrorMessages));
            Assert.Equal(1, server.RequestCount);
            Assert.Equal(0, result.Downloaded);
            Assert.Equal(1, result.FilesReused);
        }

        [Fact]
        public async Task InstallAsync_CreatesMissingMetadataForArchivedFile()
        {
            string v1Key = "beatmaps/42/42-v1-song.synth";
            string v2Key = "beatmaps/42/42-v2-song.synth";
            byte[] v1 = CreateArchiveWithoutMetadata();
            byte[] v2 = CreateArchive(42, "hash-42-v2");
            Directory.CreateDirectory(Path.Combine(_customSongs, ArchiveFolders.OldVersions));
            string oldPath = Path.Combine(
                _customSongs,
                ArchiveFolders.OldVersions,
                Path.GetFileName(v1Key));
            File.WriteAllBytes(oldPath, v1);
            File.WriteAllBytes(Path.Combine(_customSongs, Path.GetFileName(v2Key)), v2);
            MapItem map = CreateMap(42, v2Key, published: true, isDraft: false);
            map.hash = "hash-42-v2";
            using var server = new TestHttpServer();
            server.Enqueue(200, ListingXml((v2Key, v2), (v1Key, v1)));

            CdnRepositoryResult result = await InstallAsync(
                server,
                new Dictionary<int, CdnContentStatus>
                {
                    [42] = new CdnContentStatus(42, CdnPublication.Published, map),
                },
                latestVersionOnly: false);

            Assert.True(result.Success, string.Join(" | ", _logger.ErrorMessages));
            Assert.Empty(_logger.ErrorMessages);
            Assert.Equal(0, result.Downloaded);
            using (var archive = ZipFile.OpenRead(oldPath))
            {
                ZipArchiveEntry? metadata = archive.Entries.FirstOrDefault(entry =>
                    string.Equals(
                        entry.FullName,
                        "synthriderz.meta.json",
                        StringComparison.OrdinalIgnoreCase));
                Assert.NotNull(metadata);
                using var reader = new StreamReader(metadata!.Open());
                string json = reader.ReadToEnd();
                Assert.Contains("\"id\":42", json);
                Assert.Matches("\"hash\":\"[0-9a-f]{64}\"", json);
            }

            var database = new LocalDatabase(_logger);
            Assert.True(await database.LoadExisting());
            Assert.Equal(2, database.GetLocalMapsByIdCopy(42).Count);
        }

        [Fact]
        public async Task InstallAsync_RenamesUnknownLocalMapToCdnFileName()
        {
            string key = "beatmaps/846/846-Baby-Shark.synth";
            byte[] payload = CreateArchive(846, "hash-846");
            string unknownPath = Path.Combine(
                _customSongs,
                "Unknown-Removed-Baby-Shark.synth");
            File.WriteAllBytes(unknownPath, payload);
            MapItem map = CreateMap(846, key, published: true, isDraft: false);
            map.hash = "hash-846";
            using var server = new TestHttpServer();
            server.Enqueue(200, ListingXml((key, payload)));

            CdnRepositoryResult result = await InstallAsync(
                server,
                new Dictionary<int, CdnContentStatus>
                {
                    [846] = new CdnContentStatus(846, CdnPublication.Published, map),
                });

            Assert.True(result.Success, string.Join(" | ", _logger.ErrorMessages));
            Assert.Equal(1, server.RequestCount);
            Assert.Equal(0, result.Downloaded);
            Assert.Equal(1, result.FilesMoved);
            Assert.False(File.Exists(unknownPath));
            Assert.True(File.Exists(Path.Combine(_customSongs, Path.GetFileName(key))));
        }

        [Fact]
        public async Task InstallAsync_SameHashVersionsKeepCurrentIndexed()
        {
            string v1Key = "beatmaps/42/42-v1-song.synth";
            string v2Key = "beatmaps/42/42-v2-song.synth";
            byte[] payload = CreateArchive(42, "hash-42");
            File.WriteAllBytes(Path.Combine(_customSongs, Path.GetFileName(v1Key)), payload);
            File.WriteAllBytes(Path.Combine(_customSongs, Path.GetFileName(v2Key)), payload);
            MapItem map = CreateMap(42, v2Key, published: true, isDraft: false);
            map.hash = "hash-42";
            using var server = new TestHttpServer();
            server.Enqueue(200, ListingXml((v2Key, payload), (v1Key, payload)));

            CdnRepositoryResult result = await InstallAsync(
                server,
                new Dictionary<int, CdnContentStatus>
                {
                    [42] = new CdnContentStatus(42, CdnPublication.Published, map),
                },
                latestVersionOnly: false);

            Assert.True(result.Success, string.Join(" | ", _logger.ErrorMessages));
            Assert.Empty(_logger.ErrorMessages);
            Assert.DoesNotContain(_logger.DebugMessages, message =>
                message.Contains("Duplicate map hash", StringComparison.Ordinal));
            Assert.True(File.Exists(Path.Combine(_customSongs, Path.GetFileName(v2Key))));
            Assert.True(File.Exists(Path.Combine(
                _customSongs,
                ArchiveFolders.OldVersions,
                Path.GetFileName(v1Key))));
            var database = new LocalDatabase(_logger);
            Assert.True(await database.LoadExisting());
            Assert.NotNull(database.GetFromPath(Path.Combine(_customSongs, Path.GetFileName(v2Key))));
            Assert.Null(database.GetFromPath(Path.Combine(
                _customSongs,
                ArchiveFolders.OldVersions,
                Path.GetFileName(v1Key))));
        }

        [Fact]
        public async Task InstallAsync_SameHashDraftVersionsKeepCurrentIndexed()
        {
            string v1Key = "beatmaps/77/DRAFT-77-v1-song.synth";
            string v2Key = "beatmaps/77/DRAFT-77-v2-song.synth";
            byte[] payload = CreateArchive(77, "hash-77");
            File.WriteAllBytes(Path.Combine(_customSongs, Path.GetFileName(v1Key)), payload);
            File.WriteAllBytes(Path.Combine(_customSongs, Path.GetFileName(v2Key)), payload);
            MapItem map = CreateMap(77, v2Key, published: true, isDraft: true);
            map.hash = "hash-77";
            using var server = new TestHttpServer();
            server.Enqueue(200, ListingXml((v2Key, payload), (v1Key, payload)));

            CdnRepositoryResult result = await InstallAsync(
                server,
                new Dictionary<int, CdnContentStatus>
                {
                    [77] = new CdnContentStatus(77, CdnPublication.Draft, map),
                },
                latestVersionOnly: false,
                includeDrafts: true);

            Assert.True(result.Success, string.Join(" | ", _logger.ErrorMessages));
            Assert.Empty(_logger.ErrorMessages);
            Assert.DoesNotContain(_logger.DebugMessages, message =>
                message.Contains("Duplicate map hash", StringComparison.Ordinal));
            Assert.True(File.Exists(Path.Combine(_customSongs, Path.GetFileName(v2Key))));
            Assert.True(File.Exists(Path.Combine(
                _customSongs,
                ArchiveFolders.OldDrafts,
                Path.GetFileName(v1Key))));
        }

        [Fact]
        public async Task InstallAsync_SameHashRemovedVersionsDoNotFailRegistration()
        {
            string v1Key = "beatmaps/99/99-v1-song.synth";
            string v2Key = "beatmaps/99/99-v2-song.synth";
            byte[] payload = CreateArchive(99, "hash-99");
            using var server = new TestHttpServer();
            server.Enqueue(200, ListingXml((v2Key, payload), (v1Key, payload)));
            server.Enqueue(200, payload);
            server.Enqueue(200, payload);

            CdnRepositoryResult result = await InstallAsync(
                server,
                new Dictionary<int, CdnContentStatus>
                {
                    [99] = new CdnContentStatus(99, CdnPublication.Removed, null),
                },
                latestVersionOnly: false);

            Assert.True(result.Success, string.Join(" | ", _logger.ErrorMessages));
            Assert.Empty(_logger.ErrorMessages);
            Assert.True(File.Exists(Path.Combine(
                _customSongs,
                ArchiveFolders.Removed,
                Path.GetFileName(v1Key))));
            Assert.True(File.Exists(Path.Combine(
                _customSongs,
                ArchiveFolders.Removed,
                Path.GetFileName(v2Key))));
        }

        [Fact]
        public async Task InstallAsync_OnlyDownloadsMissingFiles()
        {
            string v1Key = "beatmaps/42/42-v1-song.synth";
            string v2Key = "beatmaps/42/42-v2-song.synth";
            byte[] v1 = CreateArchive(42, "hash-42-v1");
            byte[] v2 = CreateArchive(42, "hash-42-v2");
            Directory.CreateDirectory(Path.Combine(_customSongs, ArchiveFolders.OldVersions));
            File.WriteAllBytes(Path.Combine(_customSongs, Path.GetFileName(v2Key)), v2);
            File.WriteAllBytes(
                Path.Combine(_customSongs, ArchiveFolders.OldVersions, Path.GetFileName(v1Key)),
                v1);
            MapItem map = CreateMap(42, v2Key, published: true, isDraft: false);
            using var server = new TestHttpServer();
            server.Enqueue(200, ListingXml((v2Key, v2), (v1Key, v1)));

            CdnRepositoryResult result = await InstallAsync(
                server,
                new Dictionary<int, CdnContentStatus>
                {
                    [42] = new CdnContentStatus(42, CdnPublication.Published, map),
                },
                latestVersionOnly: false);

            Assert.True(result.Success, string.Join(" | ", _logger.ErrorMessages));
            Assert.Equal(1, server.RequestCount);
            Assert.Equal(0, result.Downloaded);
            Assert.Equal(2, result.FilesReused);
            Assert.Equal(v2, await File.ReadAllBytesAsync(
                Path.Combine(_customSongs, Path.GetFileName(v2Key))));
            Assert.Equal(v1, await File.ReadAllBytesAsync(Path.Combine(
                _customSongs,
                ArchiveFolders.OldVersions,
                Path.GetFileName(v1Key))));
        }

        [Fact]
        public async Task InstallAsync_MovesExistingFilesToTheirCorrectFolders()
        {
            string v1Key = "beatmaps/42/42-v1-song.synth";
            string v2Key = "beatmaps/42/42-v2-song.synth";
            byte[] v1 = CreateArchive(42, "hash-42-v1");
            byte[] v2 = CreateArchive(42, "hash-42-v2");
            Directory.CreateDirectory(Path.Combine(_customSongs, ArchiveFolders.OldVersions));
            File.WriteAllBytes(Path.Combine(_customSongs, Path.GetFileName(v1Key)), v1);
            File.WriteAllBytes(
                Path.Combine(_customSongs, ArchiveFolders.OldVersions, Path.GetFileName(v2Key)),
                v2);
            MapItem map = CreateMap(42, v2Key, published: true, isDraft: false);
            using var server = new TestHttpServer();
            server.Enqueue(200, ListingXml((v2Key, v2), (v1Key, v1)));

            CdnRepositoryResult result = await InstallAsync(
                server,
                new Dictionary<int, CdnContentStatus>
                {
                    [42] = new CdnContentStatus(42, CdnPublication.Published, map),
                },
                latestVersionOnly: false);

            Assert.True(result.Success, string.Join(" | ", _logger.ErrorMessages));
            Assert.Equal(1, server.RequestCount);
            Assert.Equal(0, result.Downloaded);
            Assert.Equal(2, result.FilesMoved);
            Assert.True(File.Exists(Path.Combine(_customSongs, Path.GetFileName(v2Key))));
            Assert.True(File.Exists(Path.Combine(
                _customSongs,
                ArchiveFolders.OldVersions,
                Path.GetFileName(v1Key))));
        }


        [Fact]
        public async Task InstallAsync_DryRunReportsMissingFilesAndRemovedIds()
        {
            string key = "beatmaps/42/42-song.synth";
            string removedKey = "beatmaps/43/43-song.synth";
            byte[] payload = CreateArchive(42, "hash-42");
            byte[] removedPayload = CreateArchive(43, "hash-43");
            using var server = new TestHttpServer();
            server.Enqueue(200, ListingXml((key, payload), (removedKey, removedPayload)));

            CdnRepositoryResult result = await InstallAsync(
                server,
                new Dictionary<int, CdnContentStatus>
                {
                    [42] = new CdnContentStatus(
                        42,
                        CdnPublication.Published,
                        CreateMap(42, key, published: true, isDraft: false)),
                    [43] = new CdnContentStatus(43, CdnPublication.Removed, null),
                },
                dryRun: true);

            Assert.True(result.Success, string.Join(" | ", _logger.ErrorMessages));
            Assert.Equal(2, result.FilesMissing);
            Assert.Equal(0, result.FilesIgnored);
            Assert.Contains(Path.GetFileName(key), result.MissingFiles!);
            Assert.Contains(Path.GetFileName(removedKey), result.MissingFiles!);
            Assert.Contains(43, result.RemovedMapIds!);
        }

        [Fact]
        public async Task InstallAsync_SkipsMapsWithUnknownApiStatus()
        {
            string key = "beatmaps/42/42-song.synth";
            byte[] payload = CreateArchive(42, "hash-42");
            using var server = new TestHttpServer();
            server.Enqueue(200, ListingXml((key, payload)));

            CdnRepositoryResult result = await InstallAsync(
                server,
                new Dictionary<int, CdnContentStatus>
                {
                    [42] = new CdnContentStatus(42, CdnPublication.Unknown, null),
                });

            Assert.False(result.Success);
            Assert.Equal(1, result.MapsUnknown);
            Assert.Equal(1, server.RequestCount);
            Assert.Empty(Directory.GetFiles(_customSongs, "*.synth", SearchOption.AllDirectories));
        }

        [Fact]
        public async Task StatusProvider_UsesTheLiveApiToClassifyMaps()
        {
            using var server = new TestHttpServer();
            server.Enqueue(200, """
                {"data":[{"id":42,"published":true,"is_draft":false,"filename":"42-v2-song.synth","hash":"hash-42"}]}
                """);
            server.Enqueue(200, """
                {"id":42,"published":true,"is_draft":false,"filename":"42-v2-song.synth","hash":"hash-42"}
                """);
            var files = new CustomFileManager(_logger);
            var downloadManager = new SynthriderzDownloadManager(
                _logger,
                files,
                new ContentApiSource(server.BaseUrl));
            var provider = new CdnStatusProvider(downloadManager);

            IReadOnlyDictionary<int, CdnContentStatus> statuses =
                await provider.GetStatusesAsync(ContentType.Map, new[] { 42 });

            Assert.Equal(CdnPublication.Published, statuses[42].Publication);
            Assert.Equal("42-v2-song.synth", statuses[42].Map!.filename);
        }

        [Fact]
        public async Task StatusProvider_ClassifiesA404AsRemoved()
        {
            using var server = new TestHttpServer();
            server.Enqueue(200, """
                {"data":[{"id":44,"published":true,"is_draft":false,"filename":"44-v1-song.synth","hash":"hash-44"}]}
                """);
            server.Enqueue(404, "missing");
            var files = new CustomFileManager(_logger);
            var downloadManager = new SynthriderzDownloadManager(
                _logger,
                files,
                new ContentApiSource(server.BaseUrl));
            var provider = new CdnStatusProvider(downloadManager);

            IReadOnlyDictionary<int, CdnContentStatus> statuses =
                await provider.GetStatusesAsync(ContentType.Map, new[] { 43 });

            Assert.Equal(CdnPublication.Removed, statuses[43].Publication);
        }

        private async Task<CdnRepositoryResult> InstallAsync(
            TestHttpServer server,
            IReadOnlyDictionary<int, CdnContentStatus> statuses,
            bool latestVersionOnly = true,
            bool includeDrafts = false,
            bool includeUnpublished = false,
            bool dryRun = false)
        {
            var files = new CustomFileManager(_logger);
            var installer = new CdnRepositoryInstaller(
                new CdnCatalog(server.BaseUrl),
                new FakeStatusProvider(statuses),
                files,
                _logger);
            return await installer.InstallAsync(new CdnRepositoryOptions(
                _customSongs,
                DryRun: dryRun,
                LatestVersionOnly: latestVersionOnly,
                IncludeDrafts: includeDrafts,
                IncludeUnpublished: includeUnpublished,
                MaxConcurrentDownloads: 1));
        }

        private static MapItem CreateMap(
            int id,
            string fileName,
            bool published,
            bool isDraft) => new()
            {
                id = id,
                published = published,
                is_draft = isDraft,
                filename = Path.GetFileName(fileName),
                hash = $"hash-{id}-v2",
                published_at = "2024-01-01T00:00:00Z",
            };

        private static byte[] CreateArchive(
            int id,
            string hash,
            string? uploadedAt = null,
            string? beatmapModified = null,
            string? trackDataModified = null)
        {
            using var stream = new MemoryStream();
            using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
            {
                ZipArchiveEntry metadata = archive.CreateEntry("synthriderz.meta.json");
                using (var writer = new StreamWriter(metadata.Open()))
                {
                    string timestamp = uploadedAt == null
                        ? ""
                        : $",\"uploaded_at\":\"{uploadedAt}\"";
                    writer.Write($"{{\"id\":{id},\"hash\":\"{hash}\"{timestamp}}}");
                }

                if (beatmapModified != null)
                {
                    ZipArchiveEntry beatmap = archive.CreateEntry("beatmap.meta.json");
                    using var writer = new StreamWriter(beatmap.Open());
                    writer.Write($"{{\"ModifiedTime\":\"{beatmapModified}\"}}");
                }

                if (trackDataModified != null)
                {
                    ZipArchiveEntry track = archive.CreateEntry("track.data.json");
                    track.LastWriteTime = DateTimeOffset.Parse(
                        trackDataModified,
                        CultureInfo.InvariantCulture,
                        DateTimeStyles.AssumeUniversal);
                    using var writer = new StreamWriter(track.Open());
                    writer.Write("{}");
                }
            }

            return stream.ToArray();
        }

        private static byte[] CreateArchiveWithoutMetadata()
        {
            using var stream = new MemoryStream();
            using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
            {
                ZipArchiveEntry entry = archive.CreateEntry("song.txt");
                using var writer = new StreamWriter(entry.Open());
                writer.Write("song");
            }

            return stream.ToArray();
        }

        private static string ListingXmlWithTimes(
            params (string Key, byte[] Payload, string LastModified)[] files)
        {
            var builder = new StringBuilder();
            builder.Append("<?xml version=\"1.0\" encoding=\"UTF-8\"?>");
            builder.Append("<ListBucketResult xmlns=\"http://s3.amazonaws.com/doc/2006-03-01/\">");
            builder.Append("<IsTruncated>false</IsTruncated>");
            foreach ((string key, byte[] payload, string lastModified) in files)
            {
                builder.Append("<Contents><Key>");
                builder.Append(System.Security.SecurityElement.Escape(key));
                builder.Append("</Key><LastModified>");
                builder.Append(lastModified);
                builder.Append("</LastModified><Size>");
                builder.Append(payload.Length);
                builder.Append("</Size></Contents>");
            }
            builder.Append("</ListBucketResult>");
            return builder.ToString();
        }

        private static string ListingXml(params (string Key, byte[] Payload)[] files)
        {
            var builder = new StringBuilder();
            builder.Append("<?xml version=\"1.0\" encoding=\"UTF-8\"?>");
            builder.Append("<ListBucketResult xmlns=\"http://s3.amazonaws.com/doc/2006-03-01/\">");
            builder.Append("<IsTruncated>false</IsTruncated>");
            foreach ((string key, byte[] payload) in files)
            {
                builder.Append("<Contents><Key>");
                builder.Append(System.Security.SecurityElement.Escape(key));
                builder.Append("</Key><LastModified>2024-07-19T14:18:08.000Z</LastModified><Size>");
                builder.Append(payload.Length);
                builder.Append("</Size></Contents>");
            }
            builder.Append("</ListBucketResult>");
            return builder.ToString();
        }

        private sealed class FakeStatusProvider : ICdnStatusProvider
        {
            private readonly IReadOnlyDictionary<int, CdnContentStatus> _statuses;

            public FakeStatusProvider(IReadOnlyDictionary<int, CdnContentStatus> statuses)
            {
                _statuses = statuses;
            }

            public Task<IReadOnlyDictionary<int, CdnContentStatus>> GetStatusesAsync(
                ContentType contentType,
                IReadOnlyCollection<int> contentIds,
                CancellationToken cancellationToken = default) =>
                Task.FromResult(_statuses);
        }
    }
}
