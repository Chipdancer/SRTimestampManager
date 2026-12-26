using System;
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

            System.Collections.Generic.IReadOnlyList<CdnContentFile> maps =
                await catalog.ListContentFilesAsync(
                    ContentType.Map,
                    _logger,
                    CancellationToken.None);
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
        public async Task RepositoryInstaller_InstallsMapFromLocalMirror()
        {
            string sourcePath = Path.Combine(_mirror, "beatmaps", "42", "42-song.synth");
            WriteMapArchive(sourcePath, 42, "local-hash");
            string customSongs = Path.Combine(_synthRoot, "CustomSongs");

            var installer = new CdnRepositoryInstaller(
                CdnCatalog.ForLocalMirror(_mirror),
                new LocalCdnStatusProvider(),
                new CustomFileManager(_logger),
                _logger);

            CdnRepositoryResult result = await installer.InstallAsync(
                new CdnRepositoryOptions(
                    customSongs,
                    MaxConcurrentDownloads: 1),
                CancellationToken.None);

            Assert.True(result.Success, string.Join(" | ", _logger.ErrorMessages));
            Assert.Equal(1, result.Downloaded);
            string installed = Path.Combine(customSongs, "42-song.synth");
            Assert.True(File.Exists(installed));
            Assert.Equal(
                new FileInfo(sourcePath).Length,
                new FileInfo(installed).Length);
        }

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
}
