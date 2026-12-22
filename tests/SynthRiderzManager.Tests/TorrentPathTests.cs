using System;
using System.IO;
using SynthRiderzManager.Content;
using SynthRiderzManager.Core;
using Xunit;

namespace SynthRiderzManager.Tests
{
    [Collection("FileUtils")]
    public sealed class TorrentPathTests : IDisposable
    {
        private readonly string _directory;
        private readonly string _contentRoot;
        private readonly string _originalContentDirectory = FileUtils.OverrideSynthCustomContentDir;

        public TorrentPathTests()
        {
            _directory = Path.Combine(Path.GetTempPath(), "srtimestamp-torrent-" + Guid.NewGuid().ToString("N"));
            _contentRoot = Path.Combine(_directory, "SynthRidersUC");
            Directory.CreateDirectory(Path.Combine(_contentRoot, "CustomSongs"));
            FileUtils.OverrideSynthCustomContentDir = _contentRoot;
        }

        public void Dispose()
        {
            FileUtils.OverrideSynthCustomContentDir = _originalContentDirectory;
            try
            {
                Directory.Delete(_directory, recursive: true);
            }
            catch (IOException)
            {
            }
        }

        [Theory]
        [InlineData("map.synth", "map.synth")]
        [InlineData("folder/map.synth", "map.synth")]
        [InlineData("../map.synth", "map.synth")]
        [InlineData("folder\\map.synth", "map.synth")]
        public void GetFinalMapPath_KeepsOnlyTheSafeBasename(string relativePath, string expectedName)
        {
            string path = CustomMapRepoTorrent.GetFinalMapPath(relativePath);

            Assert.Equal(Path.Combine(FileUtils.CustomSongsPath, expectedName), path);
            Assert.True(FileUtils.IsPathInside(FileUtils.CustomSongsPath, path));
        }
    }
}
