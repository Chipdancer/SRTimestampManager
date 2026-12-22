using SynthRiderzManager.Core;
using SynthRiderzManager.Core.Models;
using Xunit;

namespace SynthRiderzManager.Tests
{
    public sealed class SongMarkerTests
    {
        [Fact]
        public void Format_UsesCompactNoParenthesesStatusVersionAndFlags()
        {
            Assert.Equal(
                " Z-6463",
                new SongMarker(SongMarkerStatus.Published, 6463, null, false, false).Format());
            Assert.Equal(
                " Z-6463v2-ABS",
                new SongMarker(SongMarkerStatus.Published, 6463, 2, true, true).Format());
            Assert.Equal(
                " U-6463",
                new SongMarker(SongMarkerStatus.Unpublished, 6463, null, false, false).Format());
            Assert.Equal(
                " U-6463v2",
                new SongMarker(SongMarkerStatus.Unpublished, 6463, 2, false, false).Format());
            Assert.Equal(
                " U-6463v2-ABS",
                new SongMarker(SongMarkerStatus.Unpublished, 6463, 2, true, true).Format());
            Assert.Equal(
                " R-6463v1-A",
                new SongMarker(SongMarkerStatus.Removed, 6463, 1, true, false).Format());
            Assert.Equal(
                " R-6463v1-BS",
                new SongMarker(SongMarkerStatus.Removed, 6463, 1, false, true).Format());
            Assert.Equal(
                " Dr6463v15",
                new SongMarker(SongMarkerStatus.Draft, 6463, 15, false, false).Format());
            Assert.Equal(
                " DRAFT",
                new SongMarker(SongMarkerStatus.Draft, 0, null, false, false).Format());
            Assert.Equal(
                " !Z!",
                new SongMarker(SongMarkerStatus.NotOnSite, 0, null, false, false).Format());
        }

        [Fact]
        public void AppendToTitle_KeepsTheMarkerAndLimitsTheTotalLength()
        {
            string published = new SongMarker(
                SongMarkerStatus.Published,
                12308,
                null,
                false,
                false).Format();
            Assert.Equal(
                "This Is A Ver Z-12308",
                SongMarker.AppendToTitle("This Is A Very Long Song Title", published));

            string draft = new SongMarker(
                SongMarkerStatus.Draft,
                0,
                null,
                false,
                false).Format();
            Assert.Equal(
                "A Very Long Dra DRAFT",
                SongMarker.AppendToTitle("A Very Long Draft Song", draft));

            Assert.Equal(
                "Song Z-42",
                SongMarker.AppendToTitle("Song", " Z-42"));
        }

        [Fact]
        public void Format_OmitsMarkersWithoutAUsableId()
        {
            Assert.Equal(
                "",
                new SongMarker(SongMarkerStatus.Unpublished, 0, null, false, false).Format());
            Assert.Equal(
                "",
                new SongMarker(SongMarkerStatus.Removed, 0, null, false, false).Format());
        }

        [Theory]
        [InlineData("Z-6463", SongMarkerStatus.Published, 6463, null, false, false)]
        [InlineData("Z-6463v2-ABS", SongMarkerStatus.Published, 6463, 2, true, true)]
        [InlineData("6463", SongMarkerStatus.Published, 6463, null, false, false)]
        [InlineData("6463v2-ABS", SongMarkerStatus.Published, 6463, 2, true, true)]
        [InlineData("U-6463", SongMarkerStatus.Unpublished, 6463, null, false, false)]
        [InlineData("U-6463v2-ABS", SongMarkerStatus.Unpublished, 6463, 2, true, true)]
        [InlineData("R-6463v1-A", SongMarkerStatus.Removed, 6463, 1, true, false)]
        [InlineData("Dr6463v15", SongMarkerStatus.Draft, 6463, 15, false, false)]
        [InlineData("DRAFT", SongMarkerStatus.Draft, 0, null, false, false)]
        [InlineData("!Z!", SongMarkerStatus.NotOnSite, 0, null, false, false)]
        public void TryParse_ReadsCurrentMarkers(
            string text,
            SongMarkerStatus status,
            int mapId,
            int? version,
            bool automapper,
            bool beatSaberConvert)
        {
            Assert.True(SongMarker.TryParse(text, out SongMarker? marker));
            Assert.NotNull(marker);
            Assert.Equal(status, marker!.Status);
            Assert.Equal(mapId, marker.MapId);
            Assert.Equal(version, marker.Version);
            Assert.Equal(automapper, marker.Automapper);
            Assert.Equal(beatSaberConvert, marker.BeatSaberConvert);
        }

        [Theory]
        [InlineData("0")]
        [InlineData("Z-0")]
        [InlineData("U-0")]
        [InlineData("R-0")]
        [InlineData("Dr0")]
        [InlineData("(Z0)")]
        [InlineData("(0)")]
        public void TryParse_RejectsInvalidMapIdsWithoutThrowing(string text)
        {
            Assert.False(SongMarker.TryParse(text, out SongMarker? marker));
            Assert.Null(marker);
            Assert.False(SongMarker.ContainsAutomapper(text));
            Assert.False(SongMarker.ContainsBeatSaberConvert(text));
            Assert.Empty(SongMarker.GetMarkers(text));
        }

        [Fact]
        public void Flags_IgnoreNumberZeroThatIsNotAMarker()
        {
            Assert.False(SongMarker.ContainsAutomapper("Song 0"));
            Assert.False(SongMarker.ContainsBeatSaberConvert("Song 0"));
            Assert.Empty(SongMarker.GetMarkers("Song 0"));
        }

        [Fact]
        public void Flags_AreRecoveredFromCurrentMarkers()
        {
            Assert.True(SongMarker.ContainsAutomapper("Song Z-42-A"));
            Assert.True(SongMarker.ContainsBeatSaberConvert("Song Z-42-ABS"));
            Assert.True(SongMarker.ContainsAutomapper("Song U-42-ABS"));
            Assert.True(SongMarker.ContainsBeatSaberConvert("Song U-42-ABS"));
            Assert.True(SongMarker.ContainsAutomapper("Song R-42-A"));
            Assert.True(SongMarker.ContainsBeatSaberConvert("Song Dr42v1-BS"));
            Assert.False(SongMarker.ContainsAutomapper("Song U-42"));
            Assert.False(SongMarker.ContainsBeatSaberConvert("Song (500 Miles)"));
        }

        [Fact]
        public void Strip_RemovesCurrentMarkersAndKeepsTitleParentheses()
        {
            Assert.Equal("Song (500 Miles)", SongMarker.Strip("Song (500 Miles) U-6463v2-ABS"));
            Assert.Equal("Song", SongMarker.Strip("Song Z-42"));
            Assert.Equal("Song", SongMarker.Strip("Song Z-42v2-ABS"));
            Assert.Equal("Song 42", SongMarker.Strip("Song 42"));
            Assert.Equal("Song", SongMarker.Strip("Song 42", fallbackMapId: 42));
            Assert.Equal("Song", SongMarker.Strip("Song 42v2-ABS", fallbackMapId: 42));
            Assert.Equal("Song", SongMarker.Strip("Song U-42"));
            Assert.Equal("Song", SongMarker.Strip("Song R-42"));
            Assert.Equal("Song", SongMarker.Strip("Song Dr42v1"));
            Assert.Equal("Song", SongMarker.Strip("Song !Z!"));
            Assert.Equal("Song", SongMarker.Strip("Song DRAFT"));
            Assert.Equal("Song 0", SongMarker.Strip("Song 0"));
        }

        [Fact]
        public void Resolve_PrefersApiForCurrentFileAndFilenameForOldFiles()
        {
            MapVersionResolution current = MapVersionResolver.Resolve(
                328,
                "42-song.synth",
                isCurrentApiFile: true);
            Assert.Equal(328, current.EffectiveVersion);
            Assert.Equal(MapVersionSource.SiteApi, current.Source);
            Assert.Null(current.FileVersion);

            MapVersionResolution old = MapVersionResolver.Resolve(
                328,
                "42-v2-song.synth",
                isCurrentApiFile: false);
            Assert.Equal(2, old.EffectiveVersion);
            Assert.Equal(MapVersionSource.FileName, old.Source);
            Assert.Equal(328, old.SiteVersion);
        }

        [Fact]
        public void Resolve_UsesCdnVersionWhenTheLocalFilenameHasNoVersion()
        {
            MapVersionResolution resolution = MapVersionResolver.Resolve(
                null,
                "42-song.synth",
                cdnVersion: 7);
            Assert.Equal(7, resolution.EffectiveVersion);
            Assert.Equal(MapVersionSource.Cdn, resolution.Source);
        }

        [Fact]
        public void FileVersion_IsNullWhenTheFilenameHasNoSuffix()
        {
            Assert.Null(MapVersionHelper.GetFileVersion("42-song.synth"));
            Assert.Equal(3, MapVersionHelper.GetFileVersion("42-v3-song.synth"));
            Assert.Equal(1, MapVersionHelper.GetVersionNumber("42-song.synth"));
        }
    }
}
