using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Threading;
using System.Threading.Tasks;
using SynthRiderzManager.Content;
using SynthRiderzManager.Core;
using SynthRiderzManager.Core.Models;
using Xunit;

namespace SynthRiderzManager.Tests
{
    [Collection("FileUtils")]
    public sealed class CdnLocalMirrorTests : IDisposable
    {
        private readonly string _root;
        private readonly string _mirror;
        private readonly string _synthRoot;
        private readonly TestLogger _logger = new();

        public CdnLocalMirrorTests()
        {
            _root = Path.Combine(
                Path.GetTempPath(),
                "srtimestamp-local-mirror-" + Guid.NewGuid().ToString("N"));
            _mirror = Path.Combine(_root, "mirror");
            _synthRoot = Path.Combine(_root, "SynthRidersUC");
            Directory.CreateDirectory(Path.Combine(_synthRoot, "CustomSongs"));
            Directory.CreateDirectory(Path.Combine(_synthRoot, "CustomStages"));
            Directory.CreateDirectory(Path.Combine(_root, "persistent"));
            FileUtils.OverrideSynthCustomContentDir = _synthRoot;
            FileUtils.OverridePersistentFolder = Path.Combine(_root, "persistent");
        }

        public void Dispose()
        {
            FileUtils.OverrideSynthCustomContentDir = "";
            FileUtils.OverridePersistentFolder = "";
            try
            {
                Directory.Delete(_root, recursive: true);
            }
            catch (IOException)
            {
            }
        }

        [Fact]
        public async Task Catalog_ListsLocalMirrorFilesAndResolvesTheirPaths()
        {
            string mapPath = Write(
                Path.Combine(_mirror, "beatmaps", "42", "42-song.synth"),
                "map");
            string stagePath = Write(
                Path.Combine(
                    _mirror,
                    "models",
                    "stages",
                    "174",
                    "174-Rainbow-Road-PC-v1.stage"),
                "stage");
            Write(Path.Combine(_mirror, "beatmaps", "not-an-id", "skip.synth"), "skip");
            Write(Path.Combine(_mirror, "beatmaps", "42", "skip.txt"), "skip");

            var catalog = CdnCatalog.ForLocalMirror(_mirror);
            var progressLogger = new ProgressTestLogger();

            System.Collections.Generic.IReadOnlyList<CdnContentFile> maps =
                await catalog.ListContentFilesAsync(
                    ContentType.Map,
                    progressLogger,
                    CancellationToken.None);
            Assert.Contains(
                progressLogger.ProgressMessages,
                message => message.Contains("Scanning local mirror beatmaps", StringComparison.Ordinal));
            CdnContentFile map = Assert.Single(maps);
            Assert.Equal(42, map.ContentId);
            Assert.Equal("beatmaps/42/42-song.synth", map.Key);
            Assert.Equal("42-song.synth", map.FileName);
            Assert.Equal(new FileInfo(mapPath).Length, map.Size);
            Assert.Null(map.ETag);
            Assert.True(catalog.TryGetLocalPath(map.Key, out string localMapPath));
            Assert.Equal(mapPath, localMapPath);
            Assert.False(catalog.TryGetLocalPath("../outside.synth", out _));

            CdnContentFile stage = Assert.Single(await catalog.ListContentFilesAsync(
                ContentType.Stage,
                _logger,
                CancellationToken.None));
            Assert.Equal(174, stage.ContentId);
            Assert.Equal(stagePath, new FileInfo(stagePath).FullName);
            Assert.Equal("174-Rainbow-Road-PC-v1.stage", stage.FileName);
        }

        [Fact]
        public async Task ContentInstaller_InstallsStageFromLocalMirror()
        {
            const string contents = "local stage";
            Write(
                Path.Combine(
                    _mirror,
                    "models",
                    "stages",
                    "174",
                    "174-Rainbow-Road-PC-v1.stage"),
                contents);
            string target = Path.Combine(_synthRoot, "CustomStages");

            var installer = new CdnContentInstaller(
                CdnCatalog.ForLocalMirror(_mirror),
                new LocalCdnStatusProvider(),
                new CustomFileManager(_logger),
                _logger);

            CdnContentInstallResult result = await installer.InstallAsync(
                new CdnContentInstallOptions(
                    ContentType.Stage,
                    target,
                    MaxConcurrentDownloads: 1),
                CancellationToken.None);

            Assert.True(result.Success, string.Join(" | ", _logger.ErrorMessages));
            Assert.Equal(1, result.Downloaded);
            Assert.Equal(
                contents,
                await File.ReadAllTextAsync(
                    Path.Combine(target, "174-Rainbow-Road-PC-v1.stage")));
        }

        [Fact]
        public async Task ContentInstaller_DryRunReportsOnlyFilesThatWouldChange()
        {
            const string contents = "local stage";
            Write(
                Path.Combine(
                    _mirror,
                    "models",
                    "stages",
                    "174",
                    "174-Rainbow-Road-PC-v1.stage"),
                contents);
            string target = Path.Combine(_synthRoot, "CustomStages");
            var installer = new CdnContentInstaller(
                CdnCatalog.ForLocalMirror(_mirror),
                new LocalCdnStatusProvider(),
                new CustomFileManager(_logger),
                _logger);

            CdnContentInstallResult dryRun = await installer.InstallAsync(
                new CdnContentInstallOptions(
                    ContentType.Stage,
                    target,
                    DryRun: true,
                    MaxConcurrentDownloads: 1),
                CancellationToken.None);

            CdnInstallPlanItem change = Assert.Single(dryRun.Changes!);
            Assert.Equal("download", change.Action);
            Assert.Equal(Path.Combine(target, "174-Rainbow-Road-PC-v1.stage"), change.Path);
            Assert.Equal(contents.Length, dryRun.BytesPlanned);
            Assert.False(File.Exists(LibraryDatabasePath()));

            CdnContentInstallResult install = await installer.InstallAsync(
                new CdnContentInstallOptions(
                    ContentType.Stage,
                    target,
                    MaxConcurrentDownloads: 1),
                CancellationToken.None);
            Assert.True(install.Success);
            Assert.Equal(1, install.Downloaded);

            CdnContentInstallResult secondDryRun = await installer.InstallAsync(
                new CdnContentInstallOptions(
                    ContentType.Stage,
                    target,
                    DryRun: true,
                    MaxConcurrentDownloads: 1),
                CancellationToken.None);
            Assert.Empty(secondDryRun.Changes!);
            Assert.Equal(0, secondDryRun.BytesPlanned);
        }

        [Fact]
        public async Task ContentInstaller_RecognizesRenamedFileByHash()
        {
            Write(
                Path.Combine(
                    _mirror,
                    "models",
                    "stages",
                    "174",
                    "174-Rainbow-Road-PC-v1.stage"),
                "local stage");
            string target = Path.Combine(_synthRoot, "CustomStages");
            var progressLogger = new ProgressTestLogger();
            var installer = new CdnContentInstaller(
                CdnCatalog.ForLocalMirror(_mirror),
                new LocalCdnStatusProvider(),
                new CustomFileManager(_logger),
                progressLogger);
            CdnContentInstallResult install = await installer.InstallAsync(
                new CdnContentInstallOptions(
                    ContentType.Stage,
                    target,
                    MaxConcurrentDownloads: 1),
                CancellationToken.None);
            Assert.Equal(1, install.Downloaded);

            string renamed = Path.Combine(target, "renamed.stage");
            File.Move(Path.Combine(target, "174-Rainbow-Road-PC-v1.stage"), renamed);
            DateTime stamp = new(2020, 1, 2, 3, 4, 5, DateTimeKind.Utc);
            File.SetLastWriteTimeUtc(renamed, stamp);

            CdnContentInstallResult dryRun = await installer.InstallAsync(
                new CdnContentInstallOptions(
                    ContentType.Stage,
                    target,
                    DryRun: true,
                    MaxConcurrentDownloads: 1),
                CancellationToken.None);
            Assert.Empty(dryRun.Changes!);
            Assert.Equal(0, dryRun.BytesPlanned);
            Assert.Contains(
                progressLogger.ProgressMessages,
                message => message.Contains("Planning stage install", StringComparison.Ordinal));

            CdnContentInstallResult secondInstall = await installer.InstallAsync(
                new CdnContentInstallOptions(
                    ContentType.Stage,
                    target,
                    Overwrite: true,
                    MaxConcurrentDownloads: 1),
                CancellationToken.None);
            Assert.Equal(0, secondInstall.Downloaded);
            Assert.False(File.Exists(Path.Combine(
                target,
                "174-Rainbow-Road-PC-v1.stage")));
            Assert.Equal(stamp, File.GetLastWriteTimeUtc(renamed));
        }

        [Fact]
        public async Task ContentInstaller_RecognizesUnmanagedFileByHash()
        {
            Write(
                Path.Combine(
                    _mirror,
                    "models",
                    "stages",
                    "174",
                    "174-Rainbow-Road-PC-v1.stage"),
                "local stage");
            string target = Path.Combine(_synthRoot, "CustomStages");
            Directory.CreateDirectory(target);
            string unmanaged = Path.Combine(target, "unmanaged.stage");
            File.WriteAllText(unmanaged, "local stage");
            var installer = new CdnContentInstaller(
                CdnCatalog.ForLocalMirror(_mirror),
                new LocalCdnStatusProvider(),
                new CustomFileManager(_logger),
                _logger);

            CdnContentInstallResult dryRun = await installer.InstallAsync(
                new CdnContentInstallOptions(
                    ContentType.Stage,
                    target,
                    DryRun: true,
                    MaxConcurrentDownloads: 1),
                CancellationToken.None);
            Assert.Empty(dryRun.Changes!);

            CdnContentInstallResult install = await installer.InstallAsync(
                new CdnContentInstallOptions(
                    ContentType.Stage,
                    target,
                    Overwrite: true,
                    MaxConcurrentDownloads: 1),
                CancellationToken.None);
            Assert.Equal(0, install.Downloaded);
            Assert.False(File.Exists(Path.Combine(
                target,
                "174-Rainbow-Road-PC-v1.stage")));
            Assert.Equal("local stage", await File.ReadAllTextAsync(unmanaged));
        }

        [Fact]
        public async Task ContentInstaller_DryRunReportsReplacementForMismatchedFile()
        {
            Write(
                Path.Combine(
                    _mirror,
                    "models",
                    "stages",
                    "174",
                    "174-Rainbow-Road-PC-v1.stage"),
                "local stage");
            string target = Path.Combine(_synthRoot, "CustomStages");
            Directory.CreateDirectory(target);
            string targetFile = Path.Combine(target, "174-Rainbow-Road-PC-v1.stage");
            File.WriteAllText(targetFile, "wrong");
            var installer = new CdnContentInstaller(
                CdnCatalog.ForLocalMirror(_mirror),
                new LocalCdnStatusProvider(),
                new CustomFileManager(_logger),
                _logger);

            CdnContentInstallResult dryRun = await installer.InstallAsync(
                new CdnContentInstallOptions(
                    ContentType.Stage,
                    target,
                    DryRun: true,
                    MaxConcurrentDownloads: 1),
                CancellationToken.None);

            CdnInstallPlanItem change = Assert.Single(dryRun.Changes!);
            Assert.Equal("replace", change.Action);
            Assert.Equal(targetFile, change.Path);
            Assert.Equal("wrong", await File.ReadAllTextAsync(targetFile));
        }

        [Fact]
        public async Task RepositoryInstaller_DryRunReportsOnlyFilesThatWouldChange()
        {
            string sourcePath = Path.Combine(_mirror, "beatmaps", "42", "42-song.synth");
            WriteMapArchive(sourcePath, 42, "local-hash");
            string customSongs = Path.Combine(_synthRoot, "CustomSongs");
            var progressLogger = new ProgressTestLogger();
            var installer = new CdnRepositoryInstaller(
                CdnCatalog.ForLocalMirror(_mirror),
                new LocalCdnStatusProvider(),
                new CustomFileManager(_logger),
                progressLogger);

            CdnRepositoryResult dryRun = await installer.InstallAsync(
                new CdnRepositoryOptions(
                    customSongs,
                    DryRun: true,
                    MaxConcurrentDownloads: 1),
                CancellationToken.None);

            CdnInstallPlanItem change = Assert.Single(dryRun.Changes!);
            Assert.Equal("download", change.Action);
            Assert.Equal(Path.Combine(customSongs, "42-song.synth"), change.Path);
            Assert.False(File.Exists(LibraryDatabasePath()));
            Assert.Contains(
                progressLogger.ProgressMessages,
                message => message.Contains("Planning map install", StringComparison.Ordinal));

            CdnRepositoryResult install = await installer.InstallAsync(
                new CdnRepositoryOptions(
                    customSongs,
                    MaxConcurrentDownloads: 1),
                CancellationToken.None);
            Assert.True(install.Success);
            Assert.Equal(1, install.Downloaded);

            CdnRepositoryResult secondDryRun = await installer.InstallAsync(
                new CdnRepositoryOptions(
                    customSongs,
                    DryRun: true,
                    MaxConcurrentDownloads: 1),
                CancellationToken.None);
            Assert.Empty(secondDryRun.Changes!);
            Assert.Equal(0, secondDryRun.FilesMissing);
            Assert.Equal(1, secondDryRun.FilesReused);
        }

        [Fact]
        public async Task RepositoryInstaller_InstallsMapFromLocalMirror()
        {
            string sourcePath = Path.Combine(_mirror, "beatmaps", "42", "42-song.synth");
            WriteMapArchive(sourcePath, 42, "local-hash");
            string customSongs = Path.Combine(_synthRoot, "CustomSongs");

            var progressLogger = new ProgressTestLogger();
            var installer = new CdnRepositoryInstaller(
                CdnCatalog.ForLocalMirror(_mirror),
                new LocalCdnStatusProvider(),
                new CustomFileManager(progressLogger),
                progressLogger);

            CdnRepositoryResult result = await installer.InstallAsync(
                new CdnRepositoryOptions(
                    customSongs,
                    MaxConcurrentDownloads: 1),
                CancellationToken.None);

            Assert.True(result.Success, string.Join(" | ", progressLogger.ErrorMessages));
            Assert.Equal(1, result.Downloaded);
            Assert.Contains(
                progressLogger.ProgressMessages,
                message => message.Contains("Installing map files", StringComparison.Ordinal));
            string installed = Path.Combine(customSongs, "42-song.synth");
            Assert.True(File.Exists(installed));
            Assert.Equal(
                new FileInfo(sourcePath).Length,
                new FileInfo(installed).Length);
        }

        [Fact]
        public async Task RepositoryInstaller_KeepsMismatchedExistingMapWithoutOverwrite()
        {
            string sourcePath = Path.Combine(_mirror, "beatmaps", "42", "42-song.synth");
            WriteMapArchive(sourcePath, 42, "local-hash");
            string customSongs = Path.Combine(_synthRoot, "CustomSongs");
            string installed = Path.Combine(customSongs, "42-song.synth");
            Write(installed, "timestamp-repaired cache");

            var installer = new CdnRepositoryInstaller(
                CdnCatalog.ForLocalMirror(_mirror),
                new LocalCdnStatusProvider(),
                new CustomFileManager(_logger),
                _logger);

            CdnRepositoryResult dryRun = await installer.InstallAsync(
                new CdnRepositoryOptions(
                    customSongs,
                    DryRun: true,
                    MaxConcurrentDownloads: 1),
                CancellationToken.None);

            Assert.Empty(dryRun.Changes!);
            Assert.Equal(0, dryRun.FilesMissing);
            Assert.Equal(1, dryRun.FilesReused);
            Assert.Equal(1, dryRun.FilesIgnored);

            CdnRepositoryResult overwriteDryRun = await installer.InstallAsync(
                new CdnRepositoryOptions(
                    customSongs,
                    DryRun: true,
                    Overwrite: true,
                    MaxConcurrentDownloads: 1),
                CancellationToken.None);

            CdnInstallPlanItem change = Assert.Single(overwriteDryRun.Changes!);
            Assert.Equal("replace", change.Action);
            Assert.Equal(installed, change.Path);
        }

        private string LibraryDatabasePath() => Path.Combine(
            _synthRoot,
            "SynthRiderzManager",
            "library.sqlite");

        private static string Write(string path, string contents)
        {
            string? directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            File.WriteAllText(path, contents);
            return path;
        }

        private static void WriteMapArchive(string path, int id, string hash)
        {
            string? directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
            ZipArchiveEntry metadata = archive.CreateEntry("synthriderz.meta.json");
            using var writer = new StreamWriter(metadata.Open());
            writer.Write($"{{\"id\":{id},\"hash\":\"{hash}\"}}");
        }
    }

    internal sealed class ProgressTestLogger : ILogHandler, IProgressLogHandler
    {
        public List<string> ProgressMessages { get; } = new();
        public List<string> ErrorMessages { get; } = new();

        public void DebugLog(string message)
        {
        }

        public void ErrorLog(string message) => ErrorMessages.Add(message);

        public void ProgressLog(string message, int line) => ProgressMessages.Add(message);

        public void RecordProgressLog(string message) => ProgressMessages.Add(message);

        public void CompleteProgressLog()
        {
        }
    }
}
