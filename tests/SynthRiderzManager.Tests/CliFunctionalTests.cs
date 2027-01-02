using System;
using System.IO;
using System.IO.Compression;
using System.Threading.Tasks;
using SQLite;
using SynthRiderzManager.Cli;
using SynthRiderzManager.Content;
using SynthRiderzManager.Core;
using SynthRiderzManager.Core.Models;
using SynthRiderzManager.Downloads;
using SynthRiderzManager.Timestamps;
using Xunit;
using SharpZip = ICSharpCode.SharpZipLib.Zip;

namespace SynthRiderzManager.Tests
{
    [Collection("FileUtils")]
    [Trait("Category", "Functional")]
    public sealed class CliFunctionalTests : IDisposable
    {
        private readonly string _directory;
        private readonly string _contentRoot;
        private readonly string _persistentRoot;
        private readonly string _logRoot;
        private readonly string _originalContentDirectory = FileUtils.OverrideSynthCustomContentDir;
        private readonly string _originalPersistentDirectory = FileUtils.OverridePersistentFolder;
        private readonly string _originalLogDirectory = FileUtils.OverrideLogFolder;
        private readonly string _originalWorkingDirectory = Directory.GetCurrentDirectory();

        public CliFunctionalTests()
        {
            _directory = Path.Combine(Path.GetTempPath(), "srtimestamp-cli-" + Guid.NewGuid().ToString("N"));
            _contentRoot = Path.Combine(_directory, "SynthRidersUC");
            _persistentRoot = Path.Combine(_directory, "persistent");
            _logRoot = Path.Combine(_directory, "logs");
            Directory.CreateDirectory(Path.Combine(_contentRoot, "CustomSongs"));
            Directory.CreateDirectory(_persistentRoot);
            Directory.CreateDirectory(_logRoot);
            FileUtils.OverrideSynthCustomContentDir = _contentRoot;
            FileUtils.OverridePersistentFolder = _persistentRoot;
            FileUtils.OverrideLogFolder = _logRoot;
        }

        public void Dispose()
        {
            Directory.SetCurrentDirectory(_originalWorkingDirectory);
            FileLogWriter.Stop();
            FileUtils.OverrideSynthCustomContentDir = _originalContentDirectory;
            FileUtils.OverridePersistentFolder = _originalPersistentDirectory;
            FileUtils.OverrideLogFolder = _originalLogDirectory;
            try
            {
                Directory.Delete(_directory, recursive: true);
            }
            catch (IOException)
            {
            }
        }

        [Fact]
        public async Task Srm_HelpVersionAndUnknownCommandAreHandled()
        {
            using var capture = new ConsoleCapture();

            Assert.Equal(0, await Program.RunAsync(new[] { "--help" }));
            Assert.Contains("Usage", capture.Out);
            Assert.Contains("report summary", capture.Out);
            Assert.Contains("policy block", capture.Out);
            Assert.Contains("--skip-converts", capture.Out);
            Assert.Contains("--include-converts", capture.Out);
            Assert.Contains("Examples", capture.Out);
            Assert.Contains("Exit codes", capture.Out);

            capture.Clear();
            Assert.Equal(0, await Program.RunAsync(new[] { "help", "download" }));
            Assert.Contains("srm download", capture.Out);
            Assert.Contains("Map selection", capture.Out);
            Assert.Contains("--include-drafts", capture.Out);
            Assert.Contains("--include-unpublished", capture.Out);
            Assert.Contains("--all-versions", capture.Out);
            Assert.Contains("--include-converts", capture.Out);
            Assert.Contains("--include-automapper", capture.Out);

            capture.Clear();
            Assert.Equal(0, await Program.RunAsync(new[] { "help", "report", "summary" }));
            Assert.Contains("srm report summary", capture.Out);

            capture.Clear();
            Assert.Equal(0, await Program.RunAsync(new[] { "help", "policy" }));
            Assert.Contains("srm policy set", capture.Out);
            Assert.Contains("--skip-converts", capture.Out);
            Assert.Contains("--include-converts", capture.Out);
            Assert.Contains("Displayed settings", capture.Out);

            capture.Clear();
            Assert.Equal(2, await Program.RunAsync(new[] { "help", "not-a-command" }));
            Assert.Contains("Unknown command", capture.Error);

            capture.Clear();
            Assert.Equal(0, await Program.RunAsync(new[] { "--version" }));
            Assert.Contains("SynthRiderzManager", capture.Out);

            capture.Clear();
            Assert.Equal(2, await Program.RunAsync(new[] { "not-a-command" }));
            Assert.Contains("[ERROR] Unknown command", capture.Error);
        }



        [Fact]
        public async Task Srm_PrintsTheVersionBannerFirstAndAcceptsDebug()
        {
            using var capture = new ConsoleCapture();

            Assert.Equal(0, await Program.RunAsync(new[] { "--debug", "--help" }));

            string firstLine = capture.Out
                .Split(new[] { "\r\n", "\n" }, StringSplitOptions.None)[0];
            Assert.Matches(@"^SynthRiderzManager \d+\.\d+\.\d+$", firstLine);
            Assert.Contains("--debug", capture.Out);
            Assert.False(ConsoleLogHandler.DebugMode);

            string logPath = Assert.Single(Directory.GetFiles(_logRoot, "srm-*.log"));
            Assert.Contains("SynthRiderzManager", File.ReadAllText(logPath));
        }

        [Fact]
        public async Task Srm_AcceptsADirectoryBeforeTheCommand()
        {
            using var capture = new ConsoleCapture();

            Assert.Equal(0, await Program.RunAsync(new[] { _contentRoot, "download", "--help" }));
            Assert.Contains("Map selection", capture.Out);
            Assert.Contains("Scan summary", capture.Out);
            Assert.Contains("cached", capture.Out);

            capture.Clear();
            Assert.Equal(0, await Program.RunAsync(new[] { _contentRoot, "cdn", "install", "--help" }));
            Assert.Contains("srm cdn", capture.Out);
        }

        [Fact]
        public async Task Srm_ContentRecheckAcceptsADirectoryBeforeTheContentKey()
        {
            var database = new LocalDatabase(new TestLogger());
            database.MarkContentRemoved(
                ContentType.Stage,
                6,
                new DateTime(2026, 12, 17, 3, 0, 0, DateTimeKind.Utc));
            Assert.True(await database.Save());

            using var capture = new ConsoleCapture();
            Assert.Equal(0, await Program.RunAsync(new[]
            {
                "content", "recheck", _contentRoot, "stage:6",
            }));

            Assert.Contains("Cleared removed tombstone for Stage:6", capture.Out);
        }

        [Fact]
        public async Task Srm_CdnHelpAndArgumentValidationAreHandled()
        {
            using var capture = new ConsoleCapture();

            Assert.Equal(0, await Program.RunAsync(new[] { "cdn", "--help" }));
            Assert.Contains("srm cdn", capture.Out);
            Assert.Contains("cdn install", capture.Out);
            Assert.Contains("cdn mirror", capture.Out);
            Assert.Contains("--all", capture.Out);
            Assert.Contains("--all-versions", capture.Out);
            Assert.Contains("--include-drafts", capture.Out);
            Assert.Contains("--include-unpublished", capture.Out);
            Assert.Contains("--type <maps|stages|avatars|playlists|all>", capture.Out);
            Assert.Contains("<prefix>/<id>/<filename>", capture.Out);

            capture.Clear();
            Assert.Equal(0, await Program.RunAsync(new[] { "cdn" }));
            Assert.Contains("srm cdn", capture.Out);

            capture.Clear();
            Assert.Equal(2, await Program.RunAsync(new[] { "cdn", "mirror" }));
            Assert.Contains("Invalid arguments", capture.Error);

            capture.Clear();
            Assert.Equal(2, await Program.RunAsync(new[]
            {
                "cdn", "mirror", _directory, "--ids", "3-2",
            }));
            Assert.Contains("Invalid arguments", capture.Error);

            capture.Clear();
            Assert.Equal(2, await Program.RunAsync(new[]
            {
                "cdn", "mirror", _directory, "--type", "unknown",
            }));
            Assert.Contains("Invalid arguments", capture.Error);

            capture.Clear();
            Assert.Equal(2, await Program.RunAsync(new[]
            {
                "cdn", "install", Path.Combine(_directory, "missing"),
            }));
            Assert.Contains("Invalid arguments", capture.Error);
        }

        [Fact]
        public async Task Srm_CdnInstallDryRunListsPlannedFiles()
        {
            string mirror = Path.Combine(_directory, "dry-run-mirror");
            string source = Path.Combine(
                mirror,
                "models",
                "stages",
                "456",
                "456-stage.stage");
            Directory.CreateDirectory(Path.GetDirectoryName(source)!);
            File.WriteAllText(source, "stage");

            using var capture = new ConsoleCapture();
            Assert.Equal(0, await Program.RunAsync(new[]
            {
                "cdn", "install", _contentRoot,
                "--source", mirror,
                "--type", "stages",
                "--dry-run",
            }));

            Assert.Contains("Planned stage changes", capture.Out);
            Assert.Contains("download | 456-stage.stage", capture.Out);
            Assert.False(File.Exists(Path.Combine(
                _contentRoot,
                "CustomStages",
                "456-stage.stage")));
        }

        [Fact]
        public async Task Srm_CdnBackfillCopiesLibraryAssets()
        {
            Directory.CreateDirectory(Path.Combine(_contentRoot, "CustomStages"));
            File.WriteAllText(
                Path.Combine(_contentRoot, "CustomStages", "456-stage.stage"),
                "stage");
            string mirror = Path.Combine(_directory, "mirror");

            using var capture = new ConsoleCapture();
            Assert.Equal(0, await Program.RunAsync(new[]
            {
                "cdn", "backfill", _contentRoot, mirror, "--type", "stages",
            }));

            Assert.Contains("Backfill complete", capture.Out);
            Assert.True(File.Exists(Path.Combine(
                mirror,
                "models",
                "stages",
                "456",
                "456-stage.stage")));

            capture.Clear();
            Assert.Equal(0, await Program.RunAsync(new[] { "cdn", "backfill", "--help" }));
            Assert.Contains("srm cdn backfill", capture.Out);

            capture.Clear();
            Assert.Equal(2, await Program.RunAsync(new[] { "cdn", "backfill" }));
            Assert.Contains("srm cdn backfill", capture.Out);

            capture.Clear();
            Assert.Equal(2, await Program.RunAsync(new[]
            {
                "cdn", "backfill", _contentRoot,
            }));
            Assert.Contains("Invalid arguments", capture.Error);
        }

        [Fact]
        public async Task Srm_DownloadRejectsScanOnlyFlagsWithoutScanAll()
        {
            using var capture = new ConsoleCapture();

            Assert.Equal(2, await Program.RunAsync(new[] { "download", "--all-versions" }));
            Assert.Contains("Invalid arguments", capture.Error);

            capture.Clear();
            Assert.Equal(2, await Program.RunAsync(new[] { "download", "--include-drafts" }));
            Assert.Contains("Invalid arguments", capture.Error);

            capture.Clear();
            Assert.Equal(2, await Program.RunAsync(new[]
            {
                "download", "--scan-all", "--since", "week",
            }));
            Assert.Contains("Invalid arguments", capture.Error);

            capture.Clear();
            Assert.Equal(2, await Program.RunAsync(new[]
            {
                "download", "--scan-all", "--duplicate-drafts", "keep",
            }));
            Assert.Contains("Invalid arguments", capture.Error);
        }

        [Fact]
        public async Task Srm_InvalidArgumentsNameEveryOffendingFlag()
        {
            using var capture = new ConsoleCapture();

            Assert.Equal(2, await Program.RunAsync(new[] { "download", "--all", "--since", "week" }));
            Assert.Contains("Invalid arguments.", capture.Error);
            Assert.Contains("'--all'", capture.Error);
            Assert.Contains("'--since'", capture.Error);
            Assert.Contains("cannot be used together", capture.Error);

            capture.Clear();
            Assert.Equal(2, await Program.RunAsync(new[] { "download", "--override-policy" }));
            Assert.Contains("'--override-policy'", capture.Error);
            Assert.Contains("'--reason'", capture.Error);

            capture.Clear();
            Assert.Equal(2, await Program.RunAsync(new[]
            {
                "download", "--scan-all", "first", "second", "--bogus",
            }));
            Assert.Contains("'--bogus'", capture.Error);
            Assert.Contains("'second'", capture.Error);

            capture.Clear();
            Assert.Equal(2, await Program.RunAsync(new[]
            {
                "cdn", "mirror", _directory, "--type",
            }));
            Assert.Contains("'--type'", capture.Error);
            Assert.Contains("requires a value", capture.Error);

            capture.Clear();
            Assert.Equal(2, await Program.RunAsync(new[] { "policy", "show", "--bogus" }));
            Assert.Contains("'--bogus'", capture.Error);

            capture.Clear();
            Assert.Equal(2, await Program.RunAsync(new[] { "report", "map:342", "--bogus" }));
            Assert.Contains("'--bogus'", capture.Error);
        }

        [Fact]
        public async Task Srm_DownloadTypeBeatmapKeepsScanFlagsForTheBeatmapParser()
        {
            using var capture = new ConsoleCapture();

            Assert.Equal(2, await Program.RunAsync(new[]
            {
                "download", "--type", "beatmap", "--all", "--refresh-timestamps", "--since", "week",
            }));

            Assert.Contains("'--all'", capture.Error);
            Assert.Contains("'--since'", capture.Error);
            Assert.DoesNotContain("Unknown option '--type'", capture.Error);
        }

        [Fact]
        public void CancelledOperationNamesTheActiveCommand()
        {
            Assert.Equal(
                "beatmap download",
                Program.DescribeCancelledOperation("download", new[] { "--type", "beatmaps" }));
            Assert.Equal(
                "content download",
                Program.DescribeCancelledOperation("download", new[] { "--type", "avatars" }));
            Assert.Equal(
                "timestamp fix",
                Program.DescribeCancelledOperation("fix", Array.Empty<string>()));
            Assert.Equal(
                "CDN operation",
                Program.DescribeCancelledOperation("cdn", Array.Empty<string>()));
        }

        [Fact]
        public async Task Srm_GlobalVerboseAndDebugAreAcceptedByEveryCommand()
        {
            using var capture = new ConsoleCapture();

            Assert.Equal(0, await Program.RunAsync(new[] { _contentRoot, "policy", "show", "--verbose" }));
            Assert.DoesNotContain("Unknown option", capture.Error);

            capture.Clear();
            Assert.Equal(0, await Program.RunAsync(new[] { _contentRoot, "policy", "show", "--debug" }));
            Assert.DoesNotContain("Unknown option", capture.Error);

            capture.Clear();
            Assert.Equal(0, await Program.RunAsync(new[] { "override", "--help", "--verbose" }));
            Assert.Contains("--debug", capture.Out);

            capture.Clear();
            Assert.Equal(0, await Program.RunAsync(new[] { "cdn", "--help", "--debug" }));
            Assert.Contains("--verbose", capture.Out);
            Assert.Contains("--debug", capture.Out);
        }

        [Fact]
        public void CancellationNoticeIncludesPhaseStatusAndCurrentItem()
        {
            using var capture = new ConsoleCapture();
            CancellationContext.Reset();
            try
            {
                CancellationContext.SetOperation("CDN mirror (maps)");
                CancellationContext.SetPhase("Downloading CDN archives...");
                CancellationContext.SetStatus("Downloading CDN archives: 2/5 files");
                CancellationContext.SetDetail("3 downloaded | 1 skipped");
                CancellationContext.SetItem("maps/42/song.synth (song.synth)");

                Program.WriteCancellationNotice("CDN operation");

                Assert.Contains("Cancelled CDN mirror (maps).", capture.Out);
                Assert.Contains("Phase: Downloading CDN archives...", capture.Out);
                Assert.Contains("Status: Downloading CDN archives: 2/5 files", capture.Out);
                Assert.Contains("Detail: 3 downloaded | 1 skipped", capture.Out);
                Assert.Contains("Current item: maps/42/song.synth (song.synth)", capture.Out);
            }
            finally
            {
                CancellationContext.Reset();
            }
        }

        [Fact]
        public async Task Srm_GlobalDebugSurvivesQuotedPathRepair()
        {
            using var capture = new ConsoleCapture();
            const string merged =
                @"C:\Program Files (x86)\Steam\steamapps\common\SynthRidersShared\Z Mirror\""  --type bogus --all --debug";

            int exitCode = await Program.RunAsync(new[] { "cdn", "mirror", merged });

            Assert.Equal(2, exitCode);
            Assert.Contains("--type", capture.Error);
            Assert.DoesNotContain("Unknown option '--debug'", capture.Error);
        }

        [Fact]
        public async Task Srm_DownloadValidatesSinceAndIdRanges()
        {
            using var capture = new ConsoleCapture();

            Assert.Equal(2, await Program.RunAsync(new[] { "download", "--since", "nope" }));
            Assert.Contains("Invalid arguments", capture.Error);

            capture.Clear();
            Assert.Equal(2, await Program.RunAsync(new[] { "download", "--ids", "10-5" }));
            Assert.Contains("Invalid arguments", capture.Error);

            capture.Clear();
            Assert.Equal(2, await Program.RunAsync(new[] { "download", "--ids", "0" }));
            Assert.Contains("Invalid arguments", capture.Error);

            capture.Clear();
            Assert.Equal(0, await Program.RunAsync(new[]
            {
                "download", "--scan-all", "--duplicate-drafts", "archive", "--help",
            }));
            Assert.Contains("--duplicate-drafts", capture.Out);
        }

        [Fact]
        public async Task Srm_ContentRecheckClearsARemovedTombstone()
        {
            var database = new LocalDatabase(new TestLogger());
            database.MarkContentRemoved(
                ContentType.Stage,
                5,
                new DateTime(2026, 12, 17, 3, 0, 0, DateTimeKind.Utc));
            Assert.True(await database.Save());

            using var capture = new ConsoleCapture();
            Assert.Equal(0, await Program.RunAsync(new[]
            {
                "content", "recheck", "stage:5",
            }));

            Assert.Contains("Cleared removed tombstone for Stage:5", capture.Out);
            var loaded = new LocalDatabase(new TestLogger());
            Assert.True(await loaded.LoadExisting());
            Assert.False(loaded.IsContentRemoved(ContentType.Stage, 5));
        }

        [Fact]
        public async Task Srm_ReportShowsRemovedTombstonesAndNonMapLocalFiles()
        {
            string stagePath = Path.Combine(FileUtils.CustomStagesPath, "stage-five.stage");
            Directory.CreateDirectory(FileUtils.CustomStagesPath);
            await File.WriteAllTextAsync(stagePath, "stage payload");
            var database = new LocalDatabase(new TestLogger());
            database.RecordContentFile(new ContentFileRecord
            {
                ContentKey = DownloadPolicy.FormatContentKey(ContentType.Stage, 5),
                ContentType = ContentType.Stage,
                ContentId = 5,
                FilePath = stagePath,
                Sha256 = "abc",
                Length = 13,
                Status = "installed",
                IsPrimary = true,
                FirstSeenAtUtc = DateTime.UtcNow,
                LastSeenAtUtc = DateTime.UtcNow,
            });
            database.MarkContentRemoved(
                ContentType.Stage,
                5,
                new DateTime(2026, 12, 17, 3, 0, 0, DateTimeKind.Utc));
            Assert.True(await database.Save());

            using var capture = new ConsoleCapture();
            Assert.Equal(0, await Program.RunAsync(new[] { "report", "stage:5" }));

            Assert.Contains("removed:", capture.Out);
            Assert.Contains("local files:", capture.Out);
            Assert.Contains("stage-five.stage", capture.Out);
            Assert.Contains("primary", capture.Out);
        }

        [Fact]
        public async Task Srm_ReportRejectsMissingSynthPasswordValue()
        {
            using var capture = new ConsoleCapture();
            Assert.Equal(2, await Program.RunAsync(new[] { "report", "--synth-password" }));
            Assert.Contains("Missing value for --synth-password", capture.Error);
        }

        [Fact]
        public async Task Srm_ReportShowsArchiveEncryptionAndPasswordState()
        {
            SynthPasswordStore.Reset();
            string mapPath = Path.Combine(_contentRoot, "CustomSongs", "4242-encrypted.synth");
            using (var file = File.Create(mapPath))
            using (var zip = new SharpZip.ZipOutputStream(file))
            {
                zip.Password = "fixture-password";
                WriteZipEntry(
                    zip,
                    "synthriderz.meta.json",
                    "{\"id\":4242,\"hash\":\"hash-4242\"}");
                WriteZipEntry(zip, "track.data.json", "{}");
            }
            var database = new LocalDatabase(new TestLogger());
            database.TryAddMap(new MapMetadata(4242, "hash-4242", mapPath), new TestLogger());
            Assert.True(await database.Save());

            try
            {
                using var capture = new ConsoleCapture();
                Assert.Equal(0, await Program.RunAsync(new[] { "report", "map:4242" }));
                Assert.Contains("archive enc:  entries=", capture.Out);
                Assert.Contains("methods=unknown password=False", capture.Out);

                capture.Clear();
                Assert.Equal(0, await Program.RunAsync(new[]
                {
                    "report", "map:4242", "--synth-password", "fixture-password",
                }));
                Assert.Contains("methods=ZipCrypto password=True", capture.Out);
            }
            finally
            {
                SynthPasswordStore.Reset();
            }
        }

        [Fact]
        public async Task Srm_ReportShowsArchiveDestinationAndVersionHistory()
        {
            string mapPath = CreateSynthMap("42-song.synth", 42, "hash-42");
            DateTime seen = new DateTime(2026, 12, 14, 1, 0, 0, DateTimeKind.Utc);
            DateTime desired = new DateTime(2023, 7, 6, 15, 20, 40, DateTimeKind.Utc);
            var database = new LocalDatabase(new TestLogger());
            database.TryAddMap(new MapMetadata(42, "hash-42", mapPath)
            {
                PublicationStatusUnknown = true,
                Timestamp = new TimestampState
                {
                    DesiredTimestampUtc = desired,
                    DesiredTimestampSource = TimestampSources.SynthriderzMetaUploadedAt,
                    SiteUploadedAtUtc = desired,
                    ArchiveMetadataPresent = true,
                    ArchiveMetadataTimestampUtc = desired,
                    ArchiveMetadataSource = TimestampSources.SynthriderzMetaUploadedAt,
                    ArchiveMetadataMatchesApiUploadedAt = true,
                    ArchiveMetadataDeltaSeconds = 0,
                    ArchiveFallbackTimestampUtc = desired.AddDays(-1),
                    ArchiveFallbackSource = TimestampSources.ArchiveFallbackLatest,
                    ArchiveFallbackEntry = "beatmap.meta.bin",
                    FilesystemTimestampUtc = desired,
                    SynthDbTimestampUtc = desired,
                    SynthDbTable = "TracksCache",
                    SynthDbColumn = "date_created",
                    SynthDbKey = "hash-42",
                    PublicationStatusUnknown = true,
                    State = TimestampStates.Applied,
                },
            }, new TestLogger());
            database.RecordMapVersion(new MapVersionRecord
            {
                VersionId = "map:42:hash-42:v1",
                ContentKey = "map:42",
                SiteId = 42,
                Hash = "hash-42",
                VersionNumber = 1,
                FilePath = mapPath,
                FileName = "42-song.synth",
                FolderState = ArchiveFolders.Active,
                IsActive = true,
                FirstSeenAtUtc = seen,
                LastSeenAtUtc = seen,
                StateChangedAtUtc = seen,
            }, "test");
            Assert.True(await database.Save());

            using var capture = new ConsoleCapture();
            Assert.Equal(0, await Program.RunAsync(new[] { "report", "map:42" }));

            Assert.Contains("archive:      folder=active destination=active moveOnly=False", capture.Out);
            Assert.Contains("publication:  unknown=True", capture.Out);
            Assert.Contains(
                "archive:      present=True encrypted=False metadata=2023-07-06 15:20:40 " +
                "source=synthriderz_meta_uploaded_at api-match=True delta=0s",
                capture.Out);
            Assert.Contains(
                "fallback:     2023-07-05 15:20:40 source=archive_fallback_latest " +
                "entry=beatmap.meta.bin",
                capture.Out);
            Assert.Contains(
                "filesystem:   2023-07-06 15:20:40 synthdb=2023-07-06 15:20:40 " +
                "table=TracksCache column=date_created key=hash-42 state=applied",
                capture.Out);
            Assert.Contains("version history:", capture.Out);
            Assert.Contains("42-song.synth  active active=True v1", capture.Out);
        }

        [Fact]
        public async Task Srm_ContentRecheckRejectsMissingContentId()
        {
            using var capture = new ConsoleCapture();
            Assert.Equal(2, await Program.RunAsync(new[]
            {
                "content", "recheck", "stage",
            }));
            Assert.Contains("srm content recheck", capture.Out);

            capture.Clear();
            Assert.Equal(0, await Program.RunAsync(new[] { "content", "recheck", "--help" }));
            Assert.Contains("srm content recheck", capture.Out);
        }

        [Theory]
        [InlineData("beatmap", 1)]
        [InlineData("maps", 1)]
        [InlineData("beatmap,stage,avatar,playlist", 4)]
        [InlineData("maps;stages;avatars;playlists", 4)]
        [InlineData("map,map,stage", 2)]
        public void ContentCommand_ParsesMultipleContentTypes(string value, int expectedCount)
        {
            var types = new List<SynthRiderzManager.Core.Models.ContentType>();
            Assert.True(ContentCommand.TryParseContentTypes(value, types));
            Assert.Equal(expectedCount, types.Count);
        }

        [Fact]
        public void ContentCommand_RejectsUnknownContentTypes()
        {
            Assert.False(ContentCommand.TryParseContentTypes(
                "stage,bogus",
                new List<SynthRiderzManager.Core.Models.ContentType>()));
        }

        [Fact]
        public async Task Srm_ContentDownloadHelpAndInvalidArgumentsReturnWithoutNetwork()
        {
            using var capture = new ConsoleCapture();

            Assert.Equal(0, await Program.RunAsync(new[] { "download", "--type", "stage", "--help" }));
            Assert.Contains("srm download", capture.Out);
            Assert.Contains("--refresh-timestamps", capture.Out);
            Assert.Contains("--stage-platform", capture.Out);
            Assert.Contains("--stage-template", capture.Out);
            Assert.Contains("--legacy-stages", capture.Out);
            Assert.Contains("beatmap", capture.Out);
            Assert.Contains("comma-separated", capture.Out);

            capture.Clear();
            Assert.Equal(
                0,
                await Program.RunAsync(new[] { "download", "--type", "stage,avatar", "--help" }));
            Assert.Contains("beatmap", capture.Out);

            capture.Clear();
            Assert.Equal(2, await Program.RunAsync(new[] { "download", "--type" }));
            Assert.Contains("Invalid arguments.", capture.Error);

            capture.Clear();
            Assert.Equal(2, await Program.RunAsync(new[] { "download", "--type", "unknown" }));
            Assert.Contains("Invalid arguments.", capture.Error);

            capture.Clear();
            Assert.Equal(
                2,
                await Program.RunAsync(new[] { "download", "--type", "stage,unknown" }));
            Assert.Contains("Invalid arguments.", capture.Error);

            capture.Clear();
            Assert.Equal(2, await Program.RunAsync(new[] { "download", "--type", "stage", "--unknown" }));
            Assert.Contains("Invalid arguments.", capture.Error);

            capture.Clear();
            Assert.Equal(2, await Program.RunAsync(
                new[] { "download", "--type", "stage", "--stage-platform", "bogus" }));
            Assert.Contains("'--stage-platform'", capture.Error);

            capture.Clear();
            Assert.Equal(2, await Program.RunAsync(
                new[] { "download", "--type", "stage", "--stage-template", "bogus" }));
            Assert.Contains("'--stage-template'", capture.Error);

            capture.Clear();
            Assert.Equal(2, await Program.RunAsync(
                new[] { "download", "--type", "stage", "--legacy-stages", "bogus" }));
            Assert.Contains("'--legacy-stages'", capture.Error);

            capture.Clear();
            Assert.Equal(2, await Program.RunAsync(
                new[] { "download", "--type", "stage", Path.Combine(_directory, "missing") }));
            Assert.Contains("doesn't exist", capture.Error);

            capture.Clear();
            Assert.Equal(2, await Program.RunAsync(new[]
            {
                "download", "--include-converts", "--include-automapper",
                Path.Combine(_directory, "missing"),
            }));
            Assert.DoesNotContain("Invalid arguments.", capture.Error);
            Assert.Contains("doesn't exist", capture.Error);

            capture.Clear();
            Assert.Equal(0, await Program.RunAsync(new[] { _contentRoot, "download", "--type", "stage", "--help" }));
            Assert.Contains("srm download", capture.Out);
        }


        [Fact]
        public async Task Srm_PolicyCommandsManageTheLocalFileWithoutNetwork()
        {
            using var capture = new ConsoleCapture();

            Assert.Equal(0, await Program.RunAsync(new[] { "policy", "show" }));
            Assert.Contains("Policy file", capture.Out);
            Assert.Contains("Map filters", capture.Out);
            Assert.Contains("skip converts by default", capture.Out);
            Assert.Contains("skip automapper by default", capture.Out);

            capture.Clear();
            Assert.Equal(0, await Program.RunAsync(new[]
            {
                "policy", "block", "uploader", "7",
                "--types", "maps,stages",
                "--reason", "test block",
            }));
            Assert.Contains("Blocked uploader 7", capture.Out);

            capture.Clear();
            Assert.Equal(0, await Program.RunAsync(new[] { "policy", "show" }));
            Assert.Contains("user 7", capture.Out);
            Assert.Contains("types: map, stage", capture.Out);

            capture.Clear();
            Assert.Equal(0, await Program.RunAsync(new[]
            {
                "policy", "block", "content", "map:342", "--reason", "broken",
            }));
            Assert.Contains("Blocked beatmap:342", capture.Out);

            capture.Clear();
            Assert.Equal(0, await Program.RunAsync(new[] { "policy", "unblock", "uploader", "7" }));
            Assert.Contains("Unblocked uploader 7", capture.Out);

            capture.Clear();
            Assert.Equal(0, await Program.RunAsync(new[] { "policy", "unblock", "content", "map:342" }));
            Assert.Contains("Unblocked beatmap:342", capture.Out);
        }

        [Fact]
        public async Task Srm_PolicyDryRunReportsWithoutWriting()
        {
            using var capture = new ConsoleCapture();

            Assert.Equal(0, await Program.RunAsync(new[]
            {
                "policy", "set", "--min-upvotes", "12", "--dry-run",
            }));
            Assert.Contains("Dry run: policy thresholds would be updated.", capture.Out);

            capture.Clear();
            Assert.Equal(0, await Program.RunAsync(new[]
            {
                "policy", "block", "uploader", "7", "--dry-run",
            }));
            Assert.Contains("Dry run: would block uploader 7.", capture.Out);

            capture.Clear();
            Assert.Equal(0, await Program.RunAsync(new[] { "policy", "show" }));
            Assert.Contains("minimum upvotes: disabled", capture.Out);
            Assert.DoesNotContain("user 7", capture.Out);
        }

        [Fact]
        public async Task Srm_PolicyCanBeScopedToALibrary()
        {
            using var capture = new ConsoleCapture();

            Assert.Equal(0, await Program.RunAsync(new[]
            {
                "policy", "set", "--skip-converts", "true", "--min-upvotes", "10",
            }));
            Assert.Contains("Policy thresholds updated.", capture.Out);

            capture.Clear();
            Assert.Equal(0, await Program.RunAsync(new[]
            {
                _contentRoot, "policy", "set",
                "--skip-converts", "false",
                "--min-upvotes", "none",
                "--require-star-mapper", "true",
            }));
            Assert.Contains("Policy thresholds updated.", capture.Out);
            Assert.True(File.Exists(Path.Combine(
                _contentRoot,
                "SynthRiderzManager",
                "policy.json")));

            capture.Clear();
            Assert.Equal(0, await Program.RunAsync(new[]
            {
                _contentRoot, "policy", "block", "content", "map:42",
                "--reason", "library block",
            }));
            Assert.Contains("Blocked beatmap:42.", capture.Out);

            capture.Clear();
            Assert.Equal(0, await Program.RunAsync(new[] { _contentRoot, "policy", "show" }));
            Assert.Contains("Library policy", capture.Out);
            Assert.Contains("Effective policy", capture.Out);
            Assert.Contains("Global policy", capture.Out);
            Assert.Contains("Library overrides", capture.Out);
            Assert.Contains("skip converts by default:   yes", capture.Out);
            Assert.Contains("skip converts by default:   no", capture.Out);
            Assert.Contains("minimum upvotes: 10", capture.Out);
            Assert.Contains("minimum upvotes: disabled", capture.Out);
            Assert.Contains("require star mapper: yes", capture.Out);
            Assert.Contains("blocked content (replaces global list)", capture.Out);
            Assert.Contains("map:42; reason: library block", capture.Out);

            capture.Clear();
            Assert.Equal(0, await Program.RunAsync(new[] { "policy", "show" }));
            Assert.Contains("skip converts by default:   yes", capture.Out);
            Assert.Contains("minimum upvotes: 10", capture.Out);
            Assert.DoesNotContain("Library policy", capture.Out);
            Assert.DoesNotContain("map:42", capture.Out);
        }

        [Fact]
        public async Task Srm_PolicySetUpdatesThresholdsAndMapperRequirements()
        {
            using var capture = new ConsoleCapture();

            Assert.Equal(0, await Program.RunAsync(new[]
            {
                "policy", "set",
                "--min-upvotes", "10",
                "--min-vote-diff", "5",
                "--min-downloads", "100",
                "--min-rating", "0.5",
                "--max-downvote-ratio", "25",
                "--require-star-mapper", "true",
                "--require-hot-mapper", "true",
                "--skip-converts", "true",
                "--skip-automapper", "true",
            }));
            Assert.Contains("Policy thresholds updated.", capture.Out);

            capture.Clear();
            Assert.Equal(0, await Program.RunAsync(new[] { "policy", "show" }));
            Assert.Contains("minimum upvotes: 10", capture.Out);
            Assert.Contains("minimum vote difference: 5", capture.Out);
            Assert.Contains("minimum downloads: 100", capture.Out);
            Assert.Contains("minimum rating (0-1): 0.5", capture.Out);
            Assert.Contains("maximum downvote ratio (%): 25", capture.Out);
            Assert.Contains("require star mapper: yes", capture.Out);
            Assert.Contains("require hot mapper:  yes", capture.Out);
            Assert.Contains("skip converts by default:   yes", capture.Out);
            Assert.Contains("skip automapper by default: yes", capture.Out);

            capture.Clear();
            Assert.Equal(0, await Program.RunAsync(new[]
            {
                "policy", "set",
                "--min-upvotes", "none",
                "--require-star-mapper", "false",
                "--require-hot-mapper", "false",
                "--skip-converts", "false",
                "--skip-automapper", "false",
            }));
            Assert.Contains("Policy thresholds updated.", capture.Out);

            capture.Clear();
            Assert.Equal(0, await Program.RunAsync(new[] { "policy", "show" }));
            Assert.Contains("minimum upvotes: disabled", capture.Out);
            Assert.Contains("require star mapper: no", capture.Out);
            Assert.Contains("require hot mapper:  no", capture.Out);
            Assert.Contains("skip converts by default:   no", capture.Out);
            Assert.Contains("skip automapper by default: no", capture.Out);

            capture.Clear();
            Assert.Equal(0, await Program.RunAsync(new[] { "policy", "set", "--min-upvotes", "none" }));
            Assert.Contains("No policy change.", capture.Out);

            capture.Clear();
            Assert.Equal(2, await Program.RunAsync(new[] { "policy", "set", "--min-rating", "nope" }));
            Assert.Contains("non-negative number", capture.Error);

            capture.Clear();
            Assert.Equal(2, await Program.RunAsync(new[] { "policy", "set", "--max-downvote-ratio", "101" }));
            Assert.Contains("percentage from 0 to 100", capture.Error);

            capture.Clear();
            Assert.Equal(2, await Program.RunAsync(new[] { "policy", "set", "--unknown" }));
            Assert.Contains("Invalid policy option", capture.Error);

            capture.Clear();
            Assert.Equal(2, await Program.RunAsync(new[]
            {
                "policy", "block", "uploader", "7", "--types", "maps,bogus",
            }));
            Assert.Contains("'--types'", capture.Error);
            Assert.Contains("'maps,bogus'", capture.Error);
        }

        [Fact]
        public async Task Srm_MapperReportListsSelectorsAndRefreshesFromTheApi()
        {
            var database = new LocalDatabase(new TestLogger());
            database.RecordMapperObservation(
                new MapperItem
                {
                    id = 9,
                    beatmap_count = 33,
                    upvote_count = 969,
                    downvote_count = 82,
                    vote_diff = 887,
                    download_count = 754756,
                    rating = "0.96",
                    score = "612.9",
                    is_curated = true,
                    is_hot = false,
                    user = new User { id = 21, username = "KuritsaDBS" },
                },
                new DateTime(2026, 12, 17, 12, 0, 0, DateTimeKind.Utc));
            Assert.True(await database.Save(force: true));
            using var capture = new ConsoleCapture();

            Assert.Equal(0, await Program.RunAsync(new[] { "report", "mapper" }));
            Assert.Contains("Cached Mappers", capture.Out);
            Assert.Contains("KuritsaDBS (User ID: 21, Mapper ID: 9)", capture.Out);
            Assert.Contains("Flags Star", capture.Out);

            capture.Clear();
            Assert.Equal(0, await Program.RunAsync(new[] { "report", "mapper", "KuritsaDBS" }));
            Assert.Contains(
                "KuritsaDBS (User ID: 21, Mapper ID: 9)",
                capture.Out);
            Assert.Contains(
                "    User:         https://synthriderz.com/profile/KuritsaDBS",
                capture.Out);
            Assert.Contains(
                "    Mapper:       https://synthriderz.com/profile/KuritsaDBS/beatmaps",
                capture.Out);
            Assert.Contains(
                $"    Star/Hot:     Yes / No " +
                $"(Score {NumberFormatter.FormatScore("612.9")})",
                capture.Out);
            Assert.True(
                capture.Out.IndexOf("    Star/Hot:", StringComparison.Ordinal) <
                capture.Out.IndexOf("    Beatmaps:", StringComparison.Ordinal));
            Assert.Contains(
                "  History (2026-12-17 through 2026-12-17)",
                capture.Out);
            Assert.Contains(
                "    2026-12-17  Beatmaps 33  Rating 0.96  Star Yes  Hot No",
                capture.Out);

            capture.Clear();
            Assert.Equal(0, await Program.RunAsync(new[] { "report", "mapper", "21" }));
            Assert.Contains("KuritsaDBS (User ID: 21, Mapper ID: 9)", capture.Out);

            using var server = new TestHttpServer();
            server.Enqueue(200, """
                {"count":1,"total":1,"page":1,"pagecount":1,"data":[
                  {"id":11,"beatmap_count":11,"is_hot":true,"user":{"id":62,"username":"fractal"}}
                ]}
                """);
            capture.Clear();
            Assert.Equal(0, await ReportCommand.RunAsync(
                new[] { "mapper", "nobody" },
                new ContentApiSource(server.BaseUrl)));
            Assert.Contains("Mapper 'nobody' is not cached; refreshing", capture.Out);
            Assert.Contains("No mapper found for nobody.", capture.Out);
            Assert.Contains(server.RequestUrls, url =>
                url.Contains("/api/beatmappers?limit=100&page=1", StringComparison.Ordinal));

            server.Enqueue(200, """
                {"count":1,"total":1,"page":1,"pagecount":1,"data":[
                  {"id":11,"beatmap_count":11,"is_hot":true,"user":{"id":62,"username":"fractal"}}
                ]}
                """);
            capture.Clear();
            Assert.Equal(0, await ReportCommand.RunAsync(
                new[] { "mapper", "--refresh" },
                new ContentApiSource(server.BaseUrl)));
            Assert.Contains("Refreshed 1 mapper record.", capture.Out);

            capture.Clear();
            Assert.Equal(0, await Program.RunAsync(new[] { "report", "mapper", "fractal" }));
            Assert.Contains("    Star/Hot:     No / Yes", capture.Out);
        }

        [Fact]
        public async Task Srm_MapperReportAutoRefreshDoesNotRequireALocalLibrary()
        {
            using var server = new TestHttpServer();
            server.Enqueue(200, """
                {"count":1,"total":1,"page":1,"pagecount":1,"data":[
                  {"id":11,"beatmap_count":11,"download_count":1253443,"upvote_count":2215,
                   "downvote_count":58,"vote_diff":2157,"rating":"0.98","score":"615.1355741",
                   "is_hot":true,"user":{"id":62,"username":"fractal"}}
                ]}
                """);
            using var capture = new ConsoleCapture();

            Assert.Equal(0, await ReportCommand.RunAsync(
                new[] { "mapper", "fractal", _contentRoot + "\"" },
                new ContentApiSource(server.BaseUrl)));

            Assert.DoesNotContain("Failed to load local database", capture.Out);
            Assert.Contains("fractal (User ID: 62, Mapper ID: 11)", capture.Out);
            Assert.Contains(
                "    User:         https://synthriderz.com/profile/fractal",
                capture.Out);
            Assert.Contains(
                "    Mapper:       https://synthriderz.com/profile/fractal/beatmaps",
                capture.Out);
            Assert.Contains(
                $"    Downloads:    {NumberFormatter.FormatCount(1253443)} " +
                $"(avg {NumberFormatter.FormatCount(113949)} per beatmap)",
                capture.Out);
            Assert.Contains(
                $"    Rating/Votes: {NumberFormatter.FormatDecimal(0.98)} / " +
                $"{NumberFormatter.FormatCount(2215)} up / " +
                $"{NumberFormatter.FormatCount(58)} down " +
                $"(diff {NumberFormatter.FormatCount(2157)})",
                capture.Out);
            Assert.Contains(
                $"    Star/Hot:     No / Yes " +
                $"(Score {NumberFormatter.FormatScore("615.1355741")})",
                capture.Out);
        }

        [Fact]
        public async Task Srm_ReportLabelsSharedHashFiles()
        {
            string primary = CreateSynthMap("342-v1.synth", 342, "hash-shared");
            CreateSynthMap("342-v2.synth", 342, "hash-shared");
            var database = new LocalDatabase(new TestLogger());
            database.TryAddMap(new MapMetadata(342, "hash-shared", primary), new TestLogger());
            Assert.True(await database.Save(force: true));
            using var capture = new ConsoleCapture();

            Assert.Equal(0, await Program.RunAsync(new[] { "report", "map:342" }));

            Assert.Contains("shared-hash", capture.Out);
            Assert.Contains("342-v2.synth", capture.Out);
        }

        [Fact]
        public async Task Srm_MapperReportWarnsWhenTheCacheIsOlderThanAWeek()
        {
            var database = new LocalDatabase(new TestLogger());
            database.RecordMapperObservation(
                new MapperItem
                {
                    id = 9,
                    beatmap_count = 33,
                    user = new User { id = 21, username = "KuritsaDBS" },
                },
                DateTime.UtcNow.AddDays(-8));
            Assert.True(await database.Save(force: true));

            using var server = new TestHttpServer();
            server.Enqueue(200, """
                {"count":1,"total":1,"page":1,"pagecount":1,"data":[
                  {"id":11,"beatmap_count":11,"is_hot":true,"user":{"id":62,"username":"fractal"}}
                ]}
                """);
            using var capture = new ConsoleCapture();

            Assert.Equal(0, await ReportCommand.RunAsync(
                new[] { "mapper", "fractal" },
                new ContentApiSource(server.BaseUrl)));

            Assert.Contains(
                $"Mapper cache is {NumberFormatter.FormatCount(8)} days old. " +
                "Run 'srm report mapper --refresh' to update it.",
                capture.Out);
            Assert.Contains("fractal (User ID: 62, Mapper ID: 11)", capture.Out);
        }

        [Fact]
        public async Task Srm_MapperReportDryRunDoesNotSaveTheRefreshedCache()
        {
            using var server = new TestHttpServer();
            server.Enqueue(200, """
                {"count":1,"total":1,"page":1,"pagecount":1,"data":[
                  {"id":11,"beatmap_count":11,"is_hot":true,"user":{"id":62,"username":"fractal"}}
                ]}
                """);
            using var capture = new ConsoleCapture();

            Assert.Equal(0, await ReportCommand.RunAsync(
                new[] { "mapper", "--refresh", "--dry-run" },
                new ContentApiSource(server.BaseUrl)));
            Assert.Contains("Dry run: report output only", capture.Out);
            Assert.Contains("Refreshed 1 mapper record.", capture.Out);

            var database = new LocalDatabase(new TestLogger());
            await database.LoadExisting();
            Assert.Empty(database.GetMapperSnapshotsCopy());
        }

        [Fact]
        public async Task Srm_MapperReportRefreshFailureReturnsAnError()
        {
            using var server = new TestHttpServer();
            server.Enqueue(500, "unavailable");
            using var capture = new ConsoleCapture();

            Assert.Equal(1, await ReportCommand.RunAsync(
                new[] { "mapper", "--refresh" },
                new ContentApiSource(server.BaseUrl)));
            Assert.Contains("Failed to refresh the mapper cache.", capture.Error);
        }

        [Fact]
        public async Task Srm_ReportShowsCachedContentAndRejectsBadKeys()
        {
            using var capture = new ConsoleCapture();

            Assert.Equal(0, await Program.RunAsync(new[] { "report", "--help" }));
            Assert.Contains("srm report", capture.Out);
            foreach (string category in new[]
                     {
                         "republished",
                         "removed",
                         "unpublished",
                         "removed-drafts",
                         "unconfirmed",
                         "unchecked",
                         "unpublished-drafts",
                         "drafts-with-published",
                         "private-drafts",
                         "never-on-site",
                         "all",
                     })
            {
                Assert.Contains(category, capture.Out);
            }

            capture.Clear();
            Assert.Equal(2, await Program.RunAsync(new[] { "report", "bad" }));
            Assert.Contains("Invalid value 'bad'", capture.Error);
            Assert.Contains("content key", capture.Error);

            capture.Clear();
            Assert.Equal(0, await Program.RunAsync(new[] { "report", "map:342" }));
            Assert.Contains("beatmap:342", capture.Out);
            Assert.Contains("no cached vote history", capture.Out);

            capture.Clear();
            Assert.Equal(0, await Program.RunAsync(new[] { "report", "beatmap:342" }));
            Assert.Contains("beatmap:342", capture.Out);

            capture.Clear();
            Assert.Equal(0, await Program.RunAsync(new[] { "report", _contentRoot, "map:342" }));
            Assert.Contains("beatmap:342", capture.Out);

            capture.Clear();
            Assert.Equal(0, await Program.RunAsync(new[] { "report", "map:342", _contentRoot }));
            Assert.Contains("beatmap:342", capture.Out);

            capture.Clear();
            Assert.Equal(0, await Program.RunAsync(new[] { "report", "stage:17" }));
            Assert.Contains("stage:17", capture.Out);

            capture.Clear();
            Assert.Equal(0, await Program.RunAsync(new[] { "report", "mapper", "--help" }));
            Assert.Contains("srm report mapper", capture.Out);

            capture.Clear();
            using var emptyMapperServer = new TestHttpServer();
            emptyMapperServer.Enqueue(200, """{"count":0,"total":0,"page":1,"pagecount":0,"data":[]}""");
            Assert.Equal(0, await ReportCommand.RunAsync(
                new[] { "mapper" },
                new ContentApiSource(emptyMapperServer.BaseUrl)));
            Assert.Contains("No cached mapper history; refreshing", capture.Out);
            Assert.Contains("Run 'srm report mapper --refresh' to fetch it.", capture.Out);

            var database = new LocalDatabase(new TestLogger());
            database.RecordVoteObservation(
                new SynthRiderzManager.Core.Models.MapItem
                {
                    id = 342,
                    version = 328,
                    hash = "hash-342",
                    upvote_count = 40,
                    downvote_count = 10,
                    vote_diff = 30,
                    download_count = 500,
                    rating = "0.8",
                },
                SynthRiderzManager.Core.Models.ContentType.Map,
                new DateTime(2026, 12, 14, 12, 0, 0, DateTimeKind.Utc));
            Assert.True(await database.Save(force: true));

            capture.Clear();
            Assert.Equal(0, await Program.RunAsync(new[] { "report", "map:342" }));
            Assert.Contains("site version: 328", capture.Out);
            Assert.Contains("votes: 40 up / 10 down", capture.Out);
            Assert.Contains("buckets:", capture.Out);
        }

        [Fact]
        public async Task Srm_PolicyAndDownloadOverridesRejectBadArgumentsWithoutNetwork()
        {
            using var capture = new ConsoleCapture();

            Assert.Equal(0, await Program.RunAsync(new[] { "policy", "--help" }));
            Assert.Contains("srm policy show", capture.Out);

            capture.Clear();
            Assert.Equal(2, await Program.RunAsync(new[] { "policy", "block", "uploader", "nope" }));
            Assert.Contains("positive site user ID", capture.Error);

            capture.Clear();
            Assert.Equal(2, await Program.RunAsync(new[] { "policy", "block", "content", "bad" }));
            Assert.Contains("map|stage|avatar|playlist", capture.Error);

            capture.Clear();
            Assert.Equal(2, await Program.RunAsync(new[] { "policy", "set", "--min-upvotes", "-1" }));
            Assert.Contains("non-negative", capture.Error);

            capture.Clear();
            Assert.Equal(2, await Program.RunAsync(new[] { "download", "--override-policy" }));
            Assert.Contains("Invalid arguments.", capture.Error);

            capture.Clear();
            Assert.Equal(2, await Program.RunAsync(new[] { "download", "--allow-uploader", "0" }));
            Assert.Contains("Invalid arguments.", capture.Error);

            capture.Clear();
            Assert.Equal(2, await Program.RunAsync(new[] { "download", "--allow-content", "bad" }));
            Assert.Contains("Invalid arguments.", capture.Error);

            capture.Clear();
            Assert.Equal(2, await Program.RunAsync(new[]
            {
                "download", "--type", "stage", "--override-policy",
            }));
            Assert.Contains("Invalid arguments.", capture.Error);
        }

        [Fact]
        public static async Task DownloadAllCommand_HelpAndInvalidArgumentsReturnWithoutNetwork()
        {
            using var capture = new ConsoleCapture();

            await SynthRiderzManager.Downloads.DownloadAllCommand.RunAsync(new[] { "--help" });
            Assert.Contains("Map selection", capture.Out);
            Assert.Contains("--all", capture.Out);
            Assert.Contains("--synplicity", capture.Out);
            Assert.Contains("--torrent", capture.Out);
            Assert.Contains("--move-old-versions", capture.Out);
            Assert.Contains("beatmap|stage|avatar|playlist", capture.Out);

            capture.Clear();
            await SynthRiderzManager.Downloads.DownloadAllCommand.RunAsync(new[] { "--reconcile", "--scan-all" });
            Assert.Contains("Invalid arguments.", capture.Error);

            capture.Clear();
            await SynthRiderzManager.Downloads.DownloadAllCommand.RunAsync(new[] { "--refresh" });
            Assert.Contains("Invalid arguments.", capture.Error);

            capture.Clear();
            await SynthRiderzManager.Downloads.DownloadAllCommand.RunAsync(new[] { "--ids", "5-4" });
            Assert.Contains("Invalid arguments.", capture.Error);

            capture.Clear();
            await SynthRiderzManager.Downloads.DownloadAllCommand.RunAsync(new[] { "--reconcile", "--torrent" });
            Assert.Contains("Invalid arguments.", capture.Error);

            capture.Clear();
            await SynthRiderzManager.Downloads.DownloadAllCommand.RunAsync(new[] { "--reconcile", "--synplicity" });
            Assert.Contains("Invalid arguments.", capture.Error);

            capture.Clear();
            await SynthRiderzManager.Downloads.DownloadAllCommand.RunAsync(
                new[] { "--reconcile", "--move-old-versions" });
            Assert.Contains("Invalid arguments.", capture.Error);
        }

        [Fact]
        public async Task DownloadAllCommand_RejectsAMissingDirectoryBeforeNetwork()
        {
            using var capture = new ConsoleCapture();

            await SynthRiderzManager.Downloads.DownloadAllCommand.RunAsync(
                new[] { Path.Combine(_directory, "missing"), "--since", "month" });

            Assert.Contains("doesn't exist", capture.Error);
        }

        [Fact]
        public async Task DownloadAllCommand_AllScansMapsAndIncludesUnpublished()
        {
            using var capture = new ConsoleCapture();
            string missing = Path.Combine(_directory, "missing");

            await SynthRiderzManager.Downloads.DownloadAllCommand.RunAsync(
                new[] { missing, "--all" });

            Assert.DoesNotContain("Invalid arguments.", capture.Error);
            Assert.Contains("doesn't exist", capture.Error);

            capture.Clear();
            Assert.Equal(2, await Program.RunAsync(
                new[] { "download", "--type", "beatmap", "--all", missing }));
            Assert.DoesNotContain("Invalid arguments.", capture.Error);
            Assert.Contains("doesn't exist", capture.Error);
        }

        [Fact]
        public async Task DownloadAllCommand_SummaryRunsAgainstAnEmptyLocalLibrary()
        {
            using var capture = new ConsoleCapture();

            await SynthRiderzManager.Downloads.DownloadAllCommand.RunAsync(new[] { "--reconcile", "--dry-run" });

            Assert.Contains("Dry run", capture.Out);
            Assert.DoesNotContain("Unhandled exception", capture.Error);
        }

        [Fact]
        public async Task Srm_OverrideStoresAndClearsMetadata()
        {
            using var capture = new ConsoleCapture();

            Assert.Equal(0, await Program.RunAsync(new[]
            {
                "override", "map:42", "--title", "Correct Title", "--artist", "Correct Artist",
                "--mapper", "Correct Mapper",
            }));
            Assert.Contains("Saved override", capture.Out);

            var database = new LocalDatabase(new TestLogger());
            await database.LoadExisting();
            ContentOverride? contentOverride = database.GetContentOverride(ContentType.Map, 42);
            Assert.NotNull(contentOverride);
            Assert.Equal("Correct Title", contentOverride!.Title);
            Assert.Equal("Correct Artist", contentOverride.Artist);
            Assert.Equal("Correct Mapper", contentOverride.Mapper);

            capture.Clear();
            Assert.Equal(0, await Program.RunAsync(new[] { "override", "map:42", "--clear" }));
            Assert.Contains("Cleared override", capture.Out);
            var reloaded = new LocalDatabase(new TestLogger());
            await reloaded.LoadExisting();
            Assert.Null(reloaded.GetContentOverride(ContentType.Map, 42));

            capture.Clear();
            Assert.Equal(2, await Program.RunAsync(new[] { "override", "not-a-key" }));
            Assert.Contains("content key", capture.Error);

            capture.Clear();
            Assert.Equal(2, await Program.RunAsync(new[] { "override", "map:42", "--title" }));
            Assert.Contains("'--title'", capture.Error);
            Assert.Contains("requires a value", capture.Error);

            capture.Clear();
            Assert.Equal(0, await Program.RunAsync(new[] { "override", "--help" }));
            Assert.Contains("srm override", capture.Out);
        }

        [Fact]
        public async Task Srm_OverrideDryRunReportsWithoutWriting()
        {
            using var capture = new ConsoleCapture();

            Assert.Equal(0, await Program.RunAsync(new[]
            {
                "override", "map:42", "--title", "Dry Run Title", "--dry-run",
            }));
            Assert.Contains("Dry run: would save override for beatmap:42", capture.Out);
            Assert.Contains("title 'Dry Run Title'", capture.Out);

            capture.Clear();
            Assert.Equal(0, await Program.RunAsync(new[] { "override", "map:42", "--clear", "--dry-run" }));
            Assert.Contains("No override exists for beatmap:42.", capture.Out);

            var database = new LocalDatabase(new TestLogger());
            await database.LoadExisting();
            Assert.Null(database.GetContentOverride(ContentType.Map, 42));
        }

        [Fact]
        public async Task Srm_OverrideDetectPromotesSynthDbMetadata()
        {
            using (var connection = new SQLiteConnection(FileUtils.SynthDBPath))
            {
                connection.Execute(
                    "CREATE TABLE TracksCache (" +
                    "id INTEGER PRIMARY KEY, file_name TEXT, leaderboard_hash TEXT, song_name TEXT, " +
                    "author TEXT, beatmapper TEXT)");
                connection.Execute(
                    "INSERT INTO TracksCache (id, file_name, leaderboard_hash, song_name, author, beatmapper) " +
                    "VALUES (42, '42-song.synth', 'hash-42', 'Manual Song', 'Manual Artist', 'Manual Mapper')");
            }

            string mapPath = Path.Combine(_contentRoot, "CustomSongs", "42-song.synth");
            File.WriteAllText(mapPath, "map");
            var manager = new CustomFileManager(new TestLogger());
            manager.db.TryAddMap(new MapMetadata(42, "hash-42", mapPath), new TestLogger());
            var apiMap = new MapItem
            {
                id = 42,
                hash = "hash-42",
                filename = "42-song.synth",
                title = "API Song",
                artist = "API Artist",
                mapper = "API Mapper",
            };
            manager.db.RecordContentMetadata(
                ContentMetadataSnapshot.FromContentItem(apiMap, ContentType.Map, DateTime.UtcNow));
            Assert.True(await manager.db.Save());

            using var capture = new ConsoleCapture();
            Assert.Equal(0, await Program.RunAsync(new[]
            {
                "override", "--detect", _contentRoot, "--yes",
            }));
            Assert.Contains("Saved 1 metadata override", capture.Out);

            var reloaded = new LocalDatabase(new TestLogger());
            await reloaded.LoadExisting();
            ContentOverride saved = Assert.IsType<ContentOverride>(
                reloaded.GetContentOverride(ContentType.Map, 42));
            Assert.Equal("Manual Song", saved.Title);
            Assert.Equal("Manual Artist", saved.Artist);
            Assert.Equal("Manual Mapper", saved.Mapper);
        }

        [Fact]
        public async Task TimestampFixerCommand_HelpInvalidArgumentsAndEmptyLibrary()
        {
            using var capture = new ConsoleCapture();

            Assert.Equal(0, await SynthRiderzManager.Timestamps.TimestampFixerCommand.RunAsync(
                new[] { "--help" }));
            Assert.Contains("srm fix", capture.Out);
            Assert.Contains("--fix-song-names", capture.Out);
            Assert.Contains("--archive-drafts", capture.Out);
            Assert.Contains("--type <types>", capture.Out);
            Assert.Contains("--dry-run", capture.Out);
            Assert.Contains("--verbose", capture.Out);

            capture.Clear();
            Assert.Equal(2, await SynthRiderzManager.Timestamps.TimestampFixerCommand.RunAsync(
                new[] { "--unknown" }));
            Assert.Contains("Invalid arguments.", capture.Error);

            capture.Clear();
            Assert.Equal(2, await SynthRiderzManager.Timestamps.TimestampFixerCommand.RunAsync(
                new[] { "--type", "unknown" }));
            Assert.Contains("Invalid value 'unknown'", capture.Error);

            capture.Clear();
            Assert.Equal(2, await SynthRiderzManager.Timestamps.TimestampFixerCommand.RunAsync(
                new[] { _contentRoot, "--type", "stage", "--archive-drafts" }));
            Assert.Contains("cannot be used together", capture.Error);

            capture.Clear();
            await SynthRiderzManager.Timestamps.TimestampFixerCommand.RunAsync(new[] { _contentRoot, "--verbose" });
            Assert.DoesNotContain("Invalid arguments.", capture.Error);
            Assert.DoesNotContain("Unhandled exception", capture.Error);

            capture.Clear();
            await SynthRiderzManager.Timestamps.TimestampFixerCommand.RunAsync(
                new[] { _contentRoot, "--type", "stage" });
            Assert.DoesNotContain("Invalid arguments.", capture.Error);
            Assert.DoesNotContain("Unhandled exception", capture.Error);
        }

        [Fact]
        public async Task TimestampFixerCommand_DryRunDoesNotWriteFilesOrDatabase()
        {
            string mapPath = CreateSynthMap(
                "dry-run-song.synth",
                99,
                "hash-99",
                withMetadata: false);
            DateTime originalTimestamp =
                new(2020, 1, 2, 3, 4, 5, DateTimeKind.Utc);
            File.SetLastWriteTimeUtc(mapPath, originalTimestamp);
            using var capture = new ConsoleCapture();

            Assert.Equal(0, await SynthRiderzManager.Timestamps.TimestampFixerCommand.RunAsync(
                new[] { _contentRoot, "--dry-run" }));

            Assert.Equal(originalTimestamp, File.GetLastWriteTimeUtc(mapPath));
            Assert.Contains("Dry run: no files or databases will be written.", capture.Out);
            Assert.Contains("would be updated", capture.Out);
            Assert.False(File.Exists(Path.Combine(
                _contentRoot,
                "SynthRiderzManager",
                "library.sqlite")));
        }

        [Fact]
        public async Task TimestampFixerCommand_ArchiveDraftsRemovesIdenticalDuplicates()
        {
            string source = CreateSynthMap("DRAFT-5-v1-song.synth", 5, "hash-5");
            string archiveDirectory = Path.Combine(_contentRoot, "CustomSongs", "OLD_DRAFTS");
            Directory.CreateDirectory(archiveDirectory);
            string canonical = Path.Combine(archiveDirectory, "DRAFT-5-v1-song.synth");
            File.Move(source, canonical);
            string hashSuffixed = Path.Combine(
                archiveDirectory,
                "DRAFT-5-v1-song-d6ab61adce784399a285bc3b52b24730.synth");
            File.Copy(canonical, hashSuffixed);
            using var capture = new ConsoleCapture();

            await SynthRiderzManager.Timestamps.TimestampFixerCommand.RunAsync(
                new[] { _contentRoot, "--archive-drafts", "--purge" });

            Assert.True(File.Exists(canonical));
            Assert.False(File.Exists(hashSuffixed));
        }

        [Fact]
        public async Task DownloadAllCommand_SummaryHandlesARealLocalMap()
        {
            string mapPath = CreateSynthMap("song.synth", 342, "hash-342");
            var database = new LocalDatabase(new TestLogger());
            database.TryAddMap(new MapMetadata(342, "hash-342", mapPath), new TestLogger());
            using var capture = new ConsoleCapture();

            await SynthRiderzManager.Downloads.ArchiveSummary.Print(
                Path.GetDirectoryName(mapPath)!,
                database,
                dryRun: true,
                verbose: false);

            Assert.Contains("Current beatmaps: 1", capture.Out);
            Assert.Contains("UNCHECKED: 1", capture.Out);
            Assert.Contains("PUBLISHED: 0", capture.Out);
        }

        [Fact]
        public async Task DownloadAllCommand_SummaryCountsRemovedMapsSeparately()
        {
            string mapPath = CreateSynthMap("removed.synth", 343, "hash-343");
            var database = new LocalDatabase(new TestLogger());
            database.TryAddMap(new MapMetadata(343, "hash-343", mapPath), new TestLogger());
            database.SetApiMapStatus(
                mapPath,
                published: true,
                beatSaberConvert: false,
                automapper: false);
            database.SetApiMapAvailability(343, isAvailable: false);
            using var capture = new ConsoleCapture();

            await SynthRiderzManager.Downloads.ArchiveSummary.Print(
                Path.GetDirectoryName(mapPath)!,
                database,
                dryRun: true,
                verbose: false);

            Assert.Contains("REMOVED: 1", capture.Out);
            Assert.Contains("UNPUBLISHED: 0", capture.Out);
        }

        [Fact]
        public async Task Srm_ReportSummarySeparatesRepublishedMapFromRemoved()
        {
            string oldPath = CreateSynthMap("10-old-id.synth", 10, "shared-hash");
            var logger = new TestLogger();
            var database = new LocalDatabase(logger);
            database.TryAddMap(new MapMetadata(10, "shared-hash", oldPath), logger);
            database.SetApiMapStatus(
                oldPath,
                published: true,
                beatSaberConvert: false,
                automapper: false);
            database.SetApiMapAvailability(10, false);
            database.RecordContentMetadata(new ContentMetadataSnapshot
            {
                ContentKey = DownloadPolicy.FormatContentKey(ContentType.Map, 11),
                ContentType = ContentType.Map,
                SiteId = 11,
                SiteHash = "shared-hash",
                Published = true,
                Filename = "11-new-id.synth",
                PublishedAtUtc = new DateTime(2025, 3, 29, 18, 30, 9, DateTimeKind.Utc),
                FetchedAtUtc = DateTime.UtcNow,
            });
            Assert.True(await database.Save());

            using var capture = new ConsoleCapture();
            Assert.Equal(
                0,
                await Program.RunAsync(
                    new[] { "report", "summary", "--only", "republished,removed" }));

            Assert.Contains("Beatmaps republished under a new ID: 1", capture.Out);
            Assert.Contains("Beatmaps no longer available on the site: 0", capture.Out);
            Assert.Contains("10-old-id.synth -> ID 11 (11-new-id.synth)", capture.Out);
        }

        [Fact]
        public void MapAvailabilityReport_ScanReportsProgress()
        {
            string mapPath = CreateSynthMap("4999-song.synth", 4999, "hash-4999");
            var logger = new TestLogger();
            var database = new LocalDatabase(logger);
            using var progress = new ProgressReporter(
                logger,
                liveProgress: false,
                infoWhenNotLive: true);

            MapAvailabilityReport report = MapAvailabilityReport.Scan(
                Path.GetDirectoryName(mapPath)!,
                database,
                progress);

            Assert.Equal(1, report.ScannedFiles);
            Assert.Contains(
                logger.DebugMessages,
                message => message == "Scanning installed beatmaps...");
        }

        [Fact]
        public void MapAvailabilityReport_GetCurrentMapIds_ReadsMetadataAndFileNames()
        {
            string withMetadata = CreateSynthMap("4998-song.synth", 4998, "hash-4998");
            string withoutMetadata = CreateSynthMap(
                "5156-song.synth",
                0,
                "",
                withMetadata: false);

            List<int> ids = MapAvailabilityReport.GetCurrentMapIds(
                Path.GetDirectoryName(withMetadata)!);

            Assert.Contains(4998, ids);
            Assert.Contains(5156, ids);
        }

        [Fact]
        public void ArchiveSummary_GetActiveMapIds_ExcludesArchivedCopies()
        {
            string activePath = CreateSynthMap("active.synth", 346, "hash-346");
            string archivedSource = CreateSynthMap("archived.synth", 347, "hash-347");
            string archivedDirectory = Path.Combine(
                _contentRoot,
                "CustomSongs",
                "OLD_VERSIONS");
            Directory.CreateDirectory(archivedDirectory);
            string archivedPath = Path.Combine(archivedDirectory, "archived.synth");
            File.Move(archivedSource, archivedPath);
            var database = new LocalDatabase(new TestLogger());
            database.TryAddMap(new MapMetadata(346, "hash-346", activePath), new TestLogger());
            database.TryAddMap(new MapMetadata(347, "hash-347", archivedPath), new TestLogger());

            HashSet<int> activeIds = SynthRiderzManager.Downloads.ArchiveSummary.GetActiveMapIds(
                database,
                Array.Empty<MapMetadata>());

            Assert.Contains(346, activeIds);
            Assert.DoesNotContain(347, activeIds);
        }

        [Fact]
        public async Task DownloadAllCommand_SummaryReportsMissingMapsWithoutAnActiveCopy()
        {
            string sourcePath = CreateSynthMap("archived-missing.synth", 347, "hash-347");
            string archivedDirectory = Path.Combine(
                _contentRoot,
                "CustomSongs",
                "OLD_VERSIONS");
            Directory.CreateDirectory(archivedDirectory);
            string archivedPath = Path.Combine(archivedDirectory, "archived-missing.synth");
            File.Move(sourcePath, archivedPath);
            var database = new LocalDatabase(new TestLogger());
            database.TryAddMap(new MapMetadata(347, "hash-347", archivedPath), new TestLogger());
            database.SetApiMapAvailability(347, isAvailable: false);
            using var capture = new ConsoleCapture();

            await SynthRiderzManager.Downloads.ArchiveSummary.Print(
                Path.Combine(_contentRoot, "CustomSongs"),
                database,
                dryRun: true,
                verbose: false);

            Assert.Contains("REMOVED: 0", capture.Out);
            Assert.Contains(
                "Confirmed missing with no active copy: 1 (IDs 347)",
                capture.Out);
        }

        [Fact]
        public async Task DownloadAllCommand_SummaryMarksPreviouslyPublishedMapsAsUnconfirmed()
        {
            string mapPath = CreateSynthMap("unconfirmed.synth", 344, "hash-344");
            var database = new LocalDatabase(new TestLogger());
            database.TryAddMap(new MapMetadata(344, "hash-344", mapPath), new TestLogger());
            database.SetApiMapStatus(
                mapPath,
                published: true,
                beatSaberConvert: false,
                automapper: false);
            database.SetApiMapStatus(
                mapPath,
                published: false,
                beatSaberConvert: false,
                automapper: false);
            using var capture = new ConsoleCapture();

            await SynthRiderzManager.Downloads.ArchiveSummary.Print(
                Path.GetDirectoryName(mapPath)!,
                database,
                dryRun: true,
                verbose: false);

            Assert.Contains("UNCONFIRMED: 1", capture.Out);
            Assert.Contains("UNPUBLISHED: 0", capture.Out);

            capture.Clear();
            database.SetApiMapAvailability(344, isAvailable: true);
            await SynthRiderzManager.Downloads.ArchiveSummary.Print(
                Path.GetDirectoryName(mapPath)!,
                database,
                dryRun: true,
                verbose: false);

            Assert.Contains("UNPUBLISHED: 1", capture.Out);
            Assert.Contains("UNCONFIRMED: 0", capture.Out);
        }

        [Fact]
        public async Task DownloadAllCommand_SummaryUsesCachedTypeMarkers()
        {
            string mapPath = CreateSynthMap("typed.synth", 345, "hash-345");
            var database = new LocalDatabase(new TestLogger());
            database.TryAddMap(new MapMetadata(345, "hash-345", mapPath), new TestLogger());
            database.SetSongMarkersForFileName(
                "typed.synth",
                new[] { "(AUTOMAPPER BEAT SABER CONVERT)" });
            using var capture = new ConsoleCapture();

            await SynthRiderzManager.Downloads.ArchiveSummary.Print(
                Path.GetDirectoryName(mapPath)!,
                database,
                dryRun: true,
                verbose: false);

            Assert.Contains(
                "Beat Saber converts 1 | Automapper 1",
                capture.Out);
        }

        [Fact]
        public async Task Srm_ReportSummarySeparatesDraftsRemovedUnpublishedAndNeverOnSite()
        {
            string removedZ = CreateSynthMap("10-removed.synth", 10, "hash-10");
            string availableZ = CreateSynthMap("11-available.synth", 11, "hash-11");
            string unknownZ = CreateSynthMap("13-unknown.synth", 13, "hash-13");
            string nonZ = CreateSynthMap("local-map.synth", 0, "", withMetadata: false);
            string nonZWasOnSite = CreateSynthMap(
                "12-was-on-site.synth",
                12,
                "hash-12",
                withMetadata: false);
            string draft = CreateSynthMap("DRAFT-14-v1-draft.synth", 14, "hash-14");
            string draftWithoutId = CreateSynthMap(
                "DRAFT-XXXX-v1-local.synth",
                0,
                "",
                withMetadata: false);
            string draftWithPublishedVersion = CreateSynthMap(
                "DRAFT-17-v1-draft.synth",
                17,
                "hash-17");
            string publishedVersion = CreateSynthMap(
                "17-published.synth",
                17,
                "hash-17-published");
            string draftOnSite = CreateSynthMap("DRAFT-18-v1-draft.synth", 18, "hash-18");
            string unpublished = CreateSynthMap("15-unpublished.synth", 15, "hash-15");
            string unpublishedWithoutAvailability = CreateSynthMap(
                "19-unpublished-no-availability.synth",
                19,
                "hash-19");
            string unconfirmed = CreateSynthMap(
                "20-unconfirmed.synth",
                20,
                "hash-20");
            string removedWithoutMetadata = CreateSynthMap(
                "16-removed.synth",
                16,
                "hash-16",
                withMetadata: false);

            var logger = new TestLogger();
            var database = new LocalDatabase(logger);
            database.TryAddMap(new MapMetadata(10, "hash-10", removedZ), logger);
            database.SetApiMapStatus(removedZ, published: true, beatSaberConvert: false, automapper: false);
            database.SetApiMapAvailability(10, false);
            database.TryAddMap(new MapMetadata(11, "hash-11", availableZ), logger);
            database.SetApiMapStatus(availableZ, published: true, beatSaberConvert: false, automapper: false);
            database.SetApiMapAvailability(11, true);
            database.TryAddMap(new MapMetadata(13, "hash-13", unknownZ), logger);
            database.TryAddMap(new MapMetadata(12, "hash-12", nonZWasOnSite), logger);
            database.SetApiMapAvailability(12, true);
            database.TryAddMap(new MapMetadata(14, "hash-14", draft), logger);
            database.SetApiMapStatus(
                draft,
                published: false,
                beatSaberConvert: false,
                automapper: false,
                isDraft: true);
            database.SetApiMapAvailability(14, false);
            database.TryAddMap(new MapMetadata(17, "hash-17", draftWithPublishedVersion), logger);
            database.TryAddMap(new MapMetadata(17, "hash-17-published", publishedVersion), logger);
            database.SetApiMapStatus(
                publishedVersion,
                published: true,
                beatSaberConvert: false,
                automapper: false);
            database.TryAddMap(new MapMetadata(18, "hash-18", draftOnSite), logger);
            database.SetApiMapStatus(
                draftOnSite,
                published: false,
                beatSaberConvert: false,
                automapper: false,
                isDraft: true);
            database.SetApiMapAvailability(18, true);
            database.TryAddMap(new MapMetadata(15, "hash-15", unpublished), logger);
            database.SetApiMapStatus(
                unpublished,
                published: false,
                beatSaberConvert: false,
                automapper: false);
            database.SetApiMapAvailability(15, true);
            database.TryAddMap(
                new MapMetadata(19, "hash-19", unpublishedWithoutAvailability),
                logger);
            database.SetApiMapStatus(
                unpublishedWithoutAvailability,
                published: false,
                beatSaberConvert: false,
                automapper: false);
            database.TryAddMap(new MapMetadata(20, "hash-20", unconfirmed), logger);
            database.SetApiMapStatus(
                unconfirmed,
                published: true,
                beatSaberConvert: false,
                automapper: false);
            database.SetApiMapStatus(
                unconfirmed,
                published: false,
                beatSaberConvert: false,
                automapper: false);
            database.TryAddMap(new MapMetadata(16, "hash-16", removedWithoutMetadata), logger);
            database.SetApiMapStatus(
                removedWithoutMetadata,
                published: true,
                beatSaberConvert: false,
                automapper: false);
            database.SetApiMapAvailability(16, false);
            Assert.True(await database.Save());

            using var capture = new ConsoleCapture();
            Assert.Equal(0, await Program.RunAsync(new[] { "report", "summary" }));

            Assert.Contains(
                $"Content Root: {_contentRoot}",
                capture.Out);
            Assert.Contains("Beatmaps no longer available on the site: 2", capture.Out);
            Assert.Contains($"(CustomSongs{Path.DirectorySeparatorChar})", capture.Out);
            Assert.Contains($"  {Path.GetFileName(removedZ)}", capture.Out);
            Assert.Contains($"  {Path.GetFileName(removedWithoutMetadata)}", capture.Out);
            Assert.Contains("Removed draft beatmaps: 1", capture.Out);
            Assert.Contains($"  {Path.GetFileName(draft)}", capture.Out);
            Assert.True(
                capture.Out.IndexOf($"  {Path.GetFileName(removedZ)}", StringComparison.Ordinal) <
                capture.Out.IndexOf(
                    $"  {Path.GetFileName(removedWithoutMetadata)}",
                    StringComparison.Ordinal));
            Assert.True(
                capture.Out.IndexOf("Removed draft beatmaps:", StringComparison.Ordinal) <
                capture.Out.IndexOf($"  {Path.GetFileName(draft)}", StringComparison.Ordinal));
            Assert.Contains("Unpublished beatmaps: 2", capture.Out);
            Assert.Contains($"  {Path.GetFileName(unpublished)}", capture.Out);
            Assert.Contains(
                $"  {Path.GetFileName(unpublishedWithoutAvailability)}",
                capture.Out);
            Assert.Contains(
                "Unconfirmed previously published beatmaps: 1",
                capture.Out);
            Assert.Contains($"  {Path.GetFileName(unconfirmed)}", capture.Out);
            Assert.Contains("Availability not checked: 1", capture.Out);
            Assert.Contains($"  {Path.GetFileName(unknownZ)}", capture.Out);
            Assert.Contains(
                "Draft beatmaps with a published version (archive): 1",
                capture.Out);
            Assert.Contains($"  {Path.GetFileName(draftWithPublishedVersion)}", capture.Out);
            Assert.Contains("Unpublished draft beatmaps: 1", capture.Out);
            Assert.Contains($"  {Path.GetFileName(draftOnSite)}", capture.Out);
            Assert.Contains("Private drafts (no Z properties): 1", capture.Out);
            Assert.Contains($"  {Path.GetFileName(draftWithoutId)}", capture.Out);
            Assert.Contains("Beatmaps never available on the site (not Z): 1", capture.Out);
            Assert.Contains($"  {Path.GetFileName(nonZ)}", capture.Out);
            Assert.DoesNotContain("ID 10:", capture.Out);
            Assert.DoesNotContain("ID 15:", capture.Out);
            Assert.DoesNotContain(removedZ, capture.Out);
            Assert.DoesNotContain("11-available", capture.Out);
            Assert.DoesNotContain("12-was-on-site", capture.Out);

            capture.Clear();
            Assert.Equal(
                0,
                await Program.RunAsync(
                    new[] { "report", "summary", "--only", "removed,unchecked" }));
            Assert.Contains("Beatmaps no longer available on the site: 2", capture.Out);
            Assert.Contains("Availability not checked: 1", capture.Out);
            Assert.DoesNotContain("Removed draft beatmaps:", capture.Out);
            Assert.DoesNotContain("Unpublished beatmaps:", capture.Out);
            Assert.DoesNotContain("Private drafts", capture.Out);

            capture.Clear();
            Assert.Equal(
                0,
                await Program.RunAsync(
                    new[] { "report", "summary", "--exclude", "removed,unchecked" }));
            Assert.DoesNotContain("Beatmaps no longer available on the site", capture.Out);
            Assert.DoesNotContain("Availability not checked", capture.Out);
            Assert.Contains("Unpublished beatmaps: 2", capture.Out);
            Assert.Contains("Private drafts (no Z properties): 1", capture.Out);

            capture.Clear();
            Assert.Equal(
                0,
                await Program.RunAsync(
                    new[] { "report", "summary", "--only=removed", "--exclude=removed" }));
            Assert.Contains("Scanned 14 current beatmaps.", capture.Out);
            Assert.Contains("No availability categories selected.", capture.Out);

            capture.Clear();
            Assert.Equal(
                2,
                await Program.RunAsync(
                    new[] { "report", "summary", "--only", "not-a-category" }));
            Assert.Contains("'--only'", capture.Error);
            Assert.Contains("'not-a-category'", capture.Error);

            capture.Clear();
            Assert.Equal(
                0,
                await Program.RunAsync(
                    new[] { _contentRoot, "report", "summary", "--verbose" }));
            Assert.Contains("Scanned 14 current beatmaps.", capture.Out);

            capture.Clear();
            Assert.Equal(
                0,
                await Program.RunAsync(
                    new[] { "report", "summary", "--type", "stage" }));
            Assert.Contains("Stage: 0 items", capture.Out);
            Assert.DoesNotContain("Scanned 14 current beatmaps.", capture.Out);

            capture.Clear();
            Assert.Equal(
                0,
                await Program.RunAsync(
                    new[] { "report", "summary", "--type", "beatmap" }));
            Assert.Contains("Scanned 14 current beatmaps.", capture.Out);
            Assert.DoesNotContain("Stage: 0 items", capture.Out);

            capture.Clear();
            Assert.Equal(0, await Program.RunAsync(new[] { "report", "summary", "--help" }));
            Assert.Contains("srm report summary", capture.Out);
            Assert.Contains("--verbose", capture.Out);
            Assert.Contains("--only", capture.Out);
            Assert.Contains("--exclude", capture.Out);
            Assert.Contains("--type", capture.Out);
            Assert.Contains("removed-drafts", capture.Out);
            Assert.Contains("never-on-site", capture.Out);
        }

        private static void WriteZipEntry(
            SharpZip.ZipOutputStream zip,
            string name,
            string content)
        {
            var entry = new SharpZip.ZipEntry(name);
            zip.PutNextEntry(entry);
            byte[] bytes = System.Text.Encoding.UTF8.GetBytes(content);
            zip.Write(bytes, 0, bytes.Length);
            zip.CloseEntry();
        }

        private string CreateSynthMap(
            string fileName,
            int id,
            string hash,
            bool withMetadata = true)
        {
            string path = Path.Combine(_contentRoot, "CustomSongs", fileName);
            using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
            if (withMetadata)
            {
                ZipArchiveEntry metadata = archive.CreateEntry("synthriderz.meta.json");
                using var writer = new StreamWriter(metadata.Open());
                writer.Write($"{{\"id\":{id},\"hash\":\"{hash}\"}}");
            }
            ZipArchiveEntry beatmap = archive.CreateEntry("beatmap.meta.json");
            using (var writer = new StreamWriter(beatmap.Open()))
            {
                writer.Write("{}");
            }
            return path;
        }

        private sealed class ConsoleCapture : IDisposable
        {
            private readonly TextWriter _originalOut = Console.Out;
            private readonly TextWriter _originalError = Console.Error;
            private readonly StringWriter _out = new();
            private readonly StringWriter _error = new();

            public ConsoleCapture()
            {
                Console.SetOut(_out);
                Console.SetError(_error);
            }

            public string Out => _out.ToString();

            public string Error => _error.ToString();

            public void Clear()
            {
                _out.GetStringBuilder().Clear();
                _error.GetStringBuilder().Clear();
            }

            public void Dispose()
            {
                Console.SetOut(_originalOut);
                Console.SetError(_originalError);
            }
        }
    }
}
