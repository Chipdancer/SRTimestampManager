using System;
using System.IO;
using SynthRiderzManager.Core;
using Xunit;

namespace SynthRiderzManager.Tests
{
    public sealed class InstallLockTests : IDisposable
    {
        private readonly string _directory;
        private readonly TestLogger _logger = new();

        public InstallLockTests()
        {
            _directory = Path.Combine(Path.GetTempPath(), "srtimestamp-lock-" + Guid.NewGuid().ToString("N"));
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

        private string LockPath => Path.Combine(_directory, "nested", "manager.lock");

        [Fact]
        public void AcquireOrNull_CreatesLockFileAndMetadata()
        {
            using var installLock = InstallLock.AcquireOrNull(_logger, LockPath);

            Assert.NotNull(installLock);
            Assert.True(File.Exists(LockPath));
            Assert.Contains("\"Pid\"", File.ReadAllText(installLock!.InfoPath));
        }

        [Fact]
        public void AcquireOrNull_ReturnsNullWhileAnotherHolderExists()
        {
            using var first = InstallLock.AcquireOrNull(_logger, LockPath);
            Assert.NotNull(first);

            var second = InstallLock.AcquireOrNull(_logger, LockPath);

            Assert.Null(second);
            Assert.Contains(_logger.ErrorMessages, message => message.Contains("already running"));
        }

        [Fact]
        public void Dispose_ReleasesLockButLeavesMetadataFile()
        {
            var first = InstallLock.AcquireOrNull(_logger, LockPath);
            Assert.NotNull(first);
            first.Dispose();

            using var second = InstallLock.AcquireOrNull(_logger, LockPath);
            Assert.NotNull(second);
            Assert.True(File.Exists(LockPath));
        }

        [Fact]
        public void AcquireOrNull_OverwritesStaleMetadata()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(LockPath)!);
            File.WriteAllText(LockPath + ".info", "{ \"Pid\": 999999, \"ProcessName\": \"stale\" }");

            using var installLock = InstallLock.AcquireOrNull(_logger, LockPath);

            Assert.NotNull(installLock);
            string metadata = File.ReadAllText(installLock!.InfoPath);
            Assert.DoesNotContain("stale", metadata);
            Assert.Contains("\"Pid\"", metadata);
        }
    }
}
