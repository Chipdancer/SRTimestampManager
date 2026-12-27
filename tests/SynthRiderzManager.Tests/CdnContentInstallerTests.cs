using System;
using System.Collections.Generic;
using System.IO;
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
    public sealed class CdnContentInstallerTests : IDisposable
    {
        private readonly string _directory;
        private readonly string _synthRoot;
        private readonly string _customStages;
        private readonly TestLogger _logger = new();

        public CdnContentInstallerTests()
        {
            _directory = Path.Combine(
                Path.GetTempPath(),
                "srtimestamp-cdn-content-" + Guid.NewGuid().ToString("N"));
            _synthRoot = Path.Combine(_directory, "SynthRidersUC");
            _customStages = Path.Combine(_synthRoot, "CustomStages");
            Directory.CreateDirectory(_customStages);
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
        public async Task InstallAsync_WritesStageVariantsAndRecordsThem()
        {
            const string pc = "pc stage";
            const string quest = "quest stage";
            string pcKey = "models/stages/174/174-Rainbow-Road-PC-v1.stage";
            string questKey = "models/stages/174/174-Rainbow-Road-Quest-v1.stagedroid";
            using var server = new TestHttpServer();
            server.Enqueue(200, ListingXml(
                (pcKey, Encoding.UTF8.GetByteCount(pc)),
                (questKey, Encoding.UTF8.GetByteCount(quest))));
            server.Enqueue(200, pc);
            server.Enqueue(200, quest);

            var files = new CustomFileManager(_logger);
            var installer = new CdnContentInstaller(
                new CdnCatalog(server.BaseUrl),
                new FakeStatusProvider(new Dictionary<int, CdnContentStatus>
                {
                    [174] = new CdnContentStatus(174, CdnPublication.Published, new StageItem
                    {
                        id = 174,
                        name = "Rainbow Road",
                        published = true,
                        published_at = "2023-11-03T01:11:46.666Z",
                    }),
                }),
                files,
                _logger);

            CdnContentInstallResult result = await installer.InstallAsync(
                new CdnContentInstallOptions(
                    ContentType.Stage,
                    _customStages,
                    MaxConcurrentDownloads: 1));

            Assert.True(result.Success, string.Join(" | ", _logger.ErrorMessages));
            Assert.Equal(2, result.Downloaded);
            Assert.Equal(pc, await File.ReadAllTextAsync(
                Path.Combine(_customStages, "Rainbow Road (#174) (Remastered v2).stage")));
            Assert.Equal(quest, await File.ReadAllTextAsync(
                Path.Combine(_customStages, "Rainbow Road (#174) (Remastered v2).stagedroid")));
            var records = files.db.GetContentFilesCopy(ContentType.Stage, 174);
            Assert.Equal(2, records.Count);
            Assert.All(records, record =>
            {
                Assert.Equal("installed", record.Status);
                Assert.Equal(32, record.Md5.Length);
                Assert.True(record.LastWriteTimeUtcTicks > 0);
                Assert.Equal(record.Md5, files.db.GetCachedContentFileMd5(record.FilePath));
            });
        }

        [Fact]
        public async Task InstallAsync_ReusesRenamedStageVariant()
        {
            const string pc = "pc stage";
            const string quest = "quest stage";
            string pcKey = "models/stages/174/174-Rainbow-Road-PC-v1.stage";
            string questKey = "models/stages/174/174-Rainbow-Road-Quest-v1.stagedroid";
            string renamedPc = Path.Combine(_customStages, "my-pc-stage.stage");
            await File.WriteAllTextAsync(renamedPc, pc);
            (string? sha256, string? md5) =
                await FileUtils.ComputeFileHashesAsync(renamedPc);
            var info = new FileInfo(renamedPc);
            var files = new CustomFileManager(_logger);
            var statusItem = new StageItem
            {
                id = 174,
                name = "Rainbow Road",
                published = true,
                version = 1,
                hash = "stage-hash",
                updated_at = "2024-01-01T00:00:00Z",
            };
            files.db.RecordContentFile(new ContentFileRecord
            {
                ContentKey = DownloadPolicy.FormatContentKey(ContentType.Stage, 174),
                VoteIdentityId = VoteIdentityKey.Create(
                    DownloadPolicy.FormatContentKey(ContentType.Stage, 174),
                    statusItem.version,
                    statusItem.hash,
                    statusItem.updated_at),
                FileRole = "stage",
                ContentType = ContentType.Stage,
                ContentId = 174,
                FilePath = renamedPc,
                Sha256 = sha256 ?? "",
                Md5 = md5 ?? "",
                Length = info.Length,
                LastWriteTimeUtcTicks = info.LastWriteTimeUtc.Ticks,
                Status = "installed",
                IsPrimary = true,
                FirstSeenAtUtc = DateTime.UtcNow,
                LastSeenAtUtc = DateTime.UtcNow,
            });

            using var server = new TestHttpServer();
            server.Enqueue(200, ListingXml(
                (pcKey, Encoding.UTF8.GetByteCount(pc)),
                (questKey, Encoding.UTF8.GetByteCount(quest))));
            server.Enqueue(200, quest);
            var installer = new CdnContentInstaller(
                new CdnCatalog(server.BaseUrl),
                new FakeStatusProvider(new Dictionary<int, CdnContentStatus>
                {
                    [174] = new CdnContentStatus(174, CdnPublication.Published, statusItem),
                }),
                files,
                _logger);

            CdnContentInstallResult result = await installer.InstallAsync(
                new CdnContentInstallOptions(
                    ContentType.Stage,
                    _customStages,
                    MaxConcurrentDownloads: 1));

            Assert.True(result.Success, string.Join(" | ", _logger.ErrorMessages));
            Assert.Equal(1, result.Downloaded);
            Assert.Equal(1, result.Skipped);
            Assert.Equal(pc, await File.ReadAllTextAsync(renamedPc));
            Assert.False(File.Exists(Path.Combine(
                _customStages,
                "Rainbow Road (#174) (Remastered v2).stage")));
            Assert.Equal(quest, await File.ReadAllTextAsync(
                Path.Combine(_customStages, "Rainbow Road (#174) (Remastered v2).stagedroid")));
            ContentFileRecord pcRecord = Assert.Single(
                files.db.GetContentFilesCopy(ContentType.Stage, 174),
                record => record.FilePath == renamedPc);
            Assert.Equal(sha256, pcRecord.Sha256);
        }

        [Fact]
        public async Task InstallAsync_DryRunKeepsDifferentStageIdsWithTheSameSourceFilename()
        {
            const string stage = "same stage";
            string firstKey = "models/stages/174/Same-v1.stage";
            string secondKey = "models/stages/175/Same-v1.stage";
            using var server = new TestHttpServer();
            server.Enqueue(200, ListingXml(
                (firstKey, Encoding.UTF8.GetByteCount(stage)),
                (secondKey, Encoding.UTF8.GetByteCount(stage))));
            var statuses = new Dictionary<int, CdnContentStatus>
            {
                [174] = new CdnContentStatus(174, CdnPublication.Published, new StageItem
                {
                    id = 174,
                    name = "First",
                    published = true,
                }),
                [175] = new CdnContentStatus(175, CdnPublication.Published, new StageItem
                {
                    id = 175,
                    name = "Second",
                    published = true,
                }),
            };
            var installer = new CdnContentInstaller(
                new CdnCatalog(server.BaseUrl),
                new FakeStatusProvider(statuses),
                new CustomFileManager(_logger),
                _logger);

            CdnContentInstallResult result = await installer.InstallAsync(
                new CdnContentInstallOptions(
                    ContentType.Stage,
                    _customStages,
                    DryRun: true,
                    MaxConcurrentDownloads: 1));

            Assert.Equal(2, result.FilesSelected);
            Assert.Collection(
                result.Changes!,
                change =>
                {
                    Assert.Equal("download", change.Action);
                    Assert.Equal("First (#174) (Remastered v2).stage", Path.GetFileName(change.Path));
                },
                change =>
                {
                    Assert.Equal("download", change.Action);
                    Assert.Equal("Second (#175) (Remastered v2).stage", Path.GetFileName(change.Path));
                });
        }

        [Fact]
        public async Task InstallAsync_SkipsLegacyStageVariantsOnModernRoot()
        {
            const string stage = "stage payload";
            string pcNormal = "models/stages/174/174-Rainbow-Road-PC-v1.stage";
            string pcSpin = "models/stages/174/174-Rainbow-Road-PC-v1.spinstage";
            string questLegacy = "models/stages/174/174-Rainbow-Road-Quest-v1.stagequest";
            string questLegacySpin = "models/stages/174/174-Rainbow-Road-Quest-v1.spinstagequest";
            string questCurrent = "models/stages/174/174-Rainbow-Road-Quest-v2.stagedroid";
            using var server = new TestHttpServer();
            server.Enqueue(200, ListingXml(
                (pcNormal, Encoding.UTF8.GetByteCount(stage)),
                (pcSpin, Encoding.UTF8.GetByteCount(stage)),
                (questLegacy, Encoding.UTF8.GetByteCount(stage)),
                (questLegacySpin, Encoding.UTF8.GetByteCount(stage)),
                (questCurrent, Encoding.UTF8.GetByteCount(stage))));
            var installer = new CdnContentInstaller(
                new CdnCatalog(server.BaseUrl),
                new FakeStatusProvider(new Dictionary<int, CdnContentStatus>
                {
                    [174] = new CdnContentStatus(174, CdnPublication.Published, new StageItem
                    {
                        id = 174,
                        name = "Rainbow Road",
                        published = true,
                    }),
                }),
                new CustomFileManager(_logger),
                _logger);

            CdnContentInstallResult result = await installer.InstallAsync(
                new CdnContentInstallOptions(
                    ContentType.Stage,
                    _customStages,
                    DryRun: true,
                    LatestVersionOnly: false,
                    MaxConcurrentDownloads: 1));

            Assert.Equal(1, result.FilesSelected);
            Assert.Equal(4, result.StageLayoutSkipped);
            CdnInstallPlanItem change = Assert.Single(result.Changes!);
            Assert.Equal(
                "Rainbow Road (#174) (Remastered v2).stagedroid",
                Path.GetFileName(change.Path));
            Assert.Contains(
                _logger.WarningMessages,
                message => message.Contains("does not match the target layout", StringComparison.Ordinal));
        }

        private static string ListingXml(params (string Key, long Size)[] files)
        {
            var builder = new StringBuilder();
            builder.Append("<?xml version=\"1.0\" encoding=\"UTF-8\"?>");
            builder.Append("<ListBucketResult xmlns=\"http://s3.amazonaws.com/doc/2006-03-01/\">");
            builder.Append("<IsTruncated>false</IsTruncated>");
            foreach ((string key, long size) in files)
            {
                builder.Append("<Contents><Key>");
                builder.Append(System.Security.SecurityElement.Escape(key));
                builder.Append("</Key><LastModified>2024-07-19T14:18:08.000Z</LastModified><Size>");
                builder.Append(size);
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
