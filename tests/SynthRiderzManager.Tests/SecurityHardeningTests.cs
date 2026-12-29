using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Threading;
using System.Threading.Tasks;
using SynthRiderzManager.Content;
using SynthRiderzManager.Core;
using Xunit;

namespace SynthRiderzManager.Tests
{
    [Collection("FileUtils")]
    public sealed class SecurityHardeningTests : IDisposable
    {
        private readonly string _directory;
        private readonly TestLogger _logger = new();

        public SecurityHardeningTests()
        {
            _directory = Path.Combine(Path.GetTempPath(), "srtimestamp-security-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_directory);
        }

        public void Dispose()
        {
            try
            {
                Directory.Delete(_directory, recursive: true);
            }
            catch (IOException)
            {
            }
        }

        [Theory]
        [InlineData("song.synth", "song.synth")]
        [InlineData("../../song.synth", "song.synth")]
        [InlineData("song.ogg", "7.synth")]
        [InlineData("", "7.synth")]
        [InlineData(null, "7.synth")]
        public void GetSafeDownloadFileName_StripsDirectoriesAndRejectsUnexpectedExtensions(
            string? fileName,
            string expected)
        {
            Assert.Equal(expected, SynthriderzDownloadManager.GetSafeDownloadFileName(fileName, 7));
        }

        [Fact]
        public void IsPathInside_RejectsTraversalAndRootedPaths()
        {
            string root = Path.Combine(Path.GetTempPath(), "srtimestamp-root");
            Assert.True(SynthriderzDownloadManager.IsPathInside(root, Path.Combine(root, "song.synth")));
            Assert.False(SynthriderzDownloadManager.IsPathInside(root, Path.Combine(root, "..", "song.synth")));
            Assert.False(SynthriderzDownloadManager.IsPathInside(root, Path.Combine(Path.GetPathRoot(root)!, "song.synth")));
        }

        [Fact]
        public void IsPathInside_RejectsSymlinkEscape()
        {
            string root = Path.Combine(_directory, "root");
            string outside = Path.Combine(_directory, "outside");
            Directory.CreateDirectory(root);
            Directory.CreateDirectory(outside);
            File.WriteAllText(Path.Combine(outside, "secret.synth"), "secret");

            string link = Path.Combine(root, "link");
            try
            {
                Directory.CreateSymbolicLink(link, outside);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is PlatformNotSupportedException)
            {
                return;
            }

            Assert.False(FileUtils.IsPathInside(root, Path.Combine(link, "secret.synth")));
            Assert.False(SynthriderzDownloadManager.IsPathInside(root, link));
            Assert.True(FileUtils.IsPathInside(root, Path.Combine(root, "song.synth")));
        }

        [Fact]
        public void TempDirectoryScope_RemovesItsDirectoryOnDispose()
        {
            string path;
            using (var scope = new TempDirectoryScope("srtimestamp-test", _logger))
            {
                path = scope.Path;
                Assert.Equal(
                    FileUtils.GetTempFolder(),
                    Path.GetDirectoryName(path));
                Assert.True(Directory.Exists(path));
                File.WriteAllText(Path.Combine(path, "work.tmp"), "temporary");
            }

            Assert.False(Directory.Exists(path));
        }

        [Fact]
        public void TempDirectoryScope_AnnouncesOnlyWhenAsked()
        {
            using var scope = new TempDirectoryScope("srtimestamp-test", _logger);

            Assert.DoesNotContain(
                _logger.DebugMessages,
                message => message.Contains("Temporary download directory"));

            scope.Announce();

            Assert.Contains(
                _logger.DebugMessages,
                message => message.Contains("Temporary download directory:"));
        }

        [Fact]
        public void SynthRidersProcessGuard_DetectsRunningGame()
        {
            if (OperatingSystem.IsWindows())
            {
                return;
            }

            ProcessStartInfo startInfo;
            if (OperatingSystem.IsLinux())
            {
                string python = File.Exists("/usr/bin/python3") ? "/usr/bin/python3" : "/usr/bin/python";
                if (!File.Exists(python))
                {
                    return;
                }

                startInfo = new ProcessStartInfo
                {
                    FileName = python,
                    UseShellExecute = false,
                };
                startInfo.ArgumentList.Add("-c");
                startInfo.ArgumentList.Add(
                    "import ctypes, time; " +
                    "ctypes.CDLL(None).prctl(15, ctypes.c_char_p(b'SynthRiders'), 0, 0, 0); " +
                    "time.sleep(30)");
            }
            else
            {
                if (!File.Exists("/bin/sleep"))
                {
                    return;
                }

                string fakeGame = Path.Combine(_directory, "SynthRiders");
                File.Copy("/bin/sleep", fakeGame);
                startInfo = new ProcessStartInfo
                {
                    FileName = fakeGame,
                    Arguments = "30",
                    UseShellExecute = false,
                };
            }

            using var process = Process.Start(startInfo);
            Assert.NotNull(process);
            try
            {
                SynthRidersProcessGuard.CheckResult result = SynthRidersProcessGuard.CheckResult.Unknown;
                for (int attempt = 0; attempt < 50 && result != SynthRidersProcessGuard.CheckResult.Running; attempt++)
                {
                    Thread.Sleep(50);
                    result = SynthRidersProcessGuard.Check(out _);
                }

                Assert.Equal(SynthRidersProcessGuard.CheckResult.Running, result);
                Assert.False(SynthRidersProcessGuard.EnsureNotRunning(_logger, "test the guard"));
                Assert.Contains(_logger.ErrorMessages, message => message.Contains("Refusing to test the guard"));
            }
            finally
            {
                if (!process!.HasExited)
                {
                    process.Kill();
                    process.WaitForExit();
                }

                // Other tests refuse to write while a SynthRiders process is visible, so wait
                // for the kernel to drop this fake process before the next test starts.
                for (int attempt = 0; attempt < 50; attempt++)
                {
                    if (SynthRidersProcessGuard.Check(out _) != SynthRidersProcessGuard.CheckResult.Running)
                    {
                        break;
                    }

                    Thread.Sleep(20);
                }
            }
        }

        [Fact]
        public async Task ParseLocalMap_QuarantinesCorruptArchive()
        {
            string path = Path.Combine(_directory, "corrupt.synth");
            await File.WriteAllBytesAsync(path, new byte[] { 1, 2, 3, 4 });

            var result = await CustomFileManager.ParseLocalMap(path, _logger);

            Assert.Null(result);
            Assert.False(File.Exists(path));
            Assert.True(File.Exists(Path.Combine(_directory, "CORRUPT", "corrupt.synth")));
            Assert.Contains(_logger.ErrorMessages, message =>
                message.Contains("Quarantined", StringComparison.OrdinalIgnoreCase));
        }

        [Fact]
        public async Task ParseLocalMap_ReadOnlyParseDoesNotRewriteArchive()
        {
            string path = Path.Combine(_directory, "unchanged.synth");
            using (var archive = ZipFile.Open(path, ZipArchiveMode.Create))
            {
                var entry = archive.CreateEntry("synthriderz.meta.json");
                using var writer = new StreamWriter(entry.Open());
                await writer.WriteAsync("{\"id\":42,\"hash\":\"hash-42\"}");
            }

            byte[] before = await File.ReadAllBytesAsync(path);
            var result = await CustomFileManager.ParseLocalMap(path, _logger);
            byte[] after = await File.ReadAllBytesAsync(path);

            Assert.NotNull(result);
            Assert.Equal(42, result!.id);
            Assert.Equal(before, after);
        }

        [Fact]
        public async Task ParseLocalMap_RejectsOversizedMetadataEntry()
        {
            string path = Path.Combine(_directory, "oversized.synth");
            using (var archive = ZipFile.Open(path, ZipArchiveMode.Create))
            {
                var entry = archive.CreateEntry("synthriderz.meta.json");
                using var stream = entry.Open();
                stream.Write(new byte[(1024 * 1024) + 1]);
            }

            var result = await CustomFileManager.ParseLocalMap(path, _logger);

            Assert.Null(result);
            Assert.Contains(_logger.ErrorMessages, message =>
                message.Contains("oversized", StringComparison.OrdinalIgnoreCase));
        }
    }
}
