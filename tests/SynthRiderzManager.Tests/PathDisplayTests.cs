using System.IO;
using SynthRiderzManager.Core;
using Xunit;

namespace SynthRiderzManager.Tests
{
    public sealed class PathDisplayTests
    {
        [Fact]
        public void Relative_ReturnsAPathUnderTheRoot()
        {
            string root = Path.Combine(Path.GetTempPath(), "synth-root");
            string path = Path.Combine(root, "CustomSongs", "REMOVED", "42-song.synth");

            Assert.Equal(
                Path.Combine("CustomSongs", "REMOVED", "42-song.synth"),
                PathDisplay.Relative(path, root));
        }

        [Fact]
        public void Abbreviate_ReplacesTheContentRoot()
        {
            string root = Path.Combine(Path.GetTempPath(), "synth-root");
            string path = Path.Combine(root, "SynthRiderzManager", "library.sqlite");

            Assert.Equal(
                Path.Combine("<Content Root>", "SynthRiderzManager", "library.sqlite"),
                PathDisplay.Abbreviate(path, root));
        }

        [Fact]
        public void Abbreviate_ReplacesApplicationData()
        {
            string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            if (string.IsNullOrWhiteSpace(appData))
            {
                return;
            }

            string path = Path.Combine(
                appData,
                "SynthRiderzManager",
                "api-cache.sqlite");

            Assert.Equal(
                Path.Combine(
                    PathDisplay.AppDataLabel,
                    "SynthRiderzManager",
                    "api-cache.sqlite"),
                PathDisplay.Abbreviate(path));
        }

        [Fact]
        public void Abbreviate_ReplacesLocalApplicationData()
        {
            string localAppData = Environment.GetFolderPath(
                Environment.SpecialFolder.LocalApplicationData);
            if (string.IsNullOrWhiteSpace(localAppData))
            {
                return;
            }

            string path = Path.Combine(
                localAppData,
                "SynthRiderzManager",
                "Temp",
                "Download-1234");

            Assert.Equal(
                Path.Combine(
                    PathDisplay.LocalAppDataLabel,
                    "SynthRiderzManager",
                    "Temp",
                    "Download-1234"),
                PathDisplay.Abbreviate(path));
        }

        [Fact]
        public void Relative_KeepsAPathOutsideTheRootAbsolute()
        {
            string root = Path.Combine(Path.GetTempPath(), "synth-root");
            string path = Path.Combine(Path.GetTempPath(), "elsewhere", "42-song.synth");

            Assert.Equal(path, PathDisplay.Relative(path, root));
        }
    }
}
