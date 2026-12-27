using SynthRiderzManager.Content;
using SynthRiderzManager.Core.Models;
using Xunit;

namespace SynthRiderzManager.Tests
{
    public sealed class CdnMapIdentityTests
    {
        [Theory]
        [InlineData(
            "9675-Jinlinji-ZaxasawaQa.synth",
            "ZaxasawaQa",
            "jinlinji",
            "zaxasawaqa")]
        [InlineData(
            "DRAFT-9675-v1-Jinlinji-ZaxasawaQa.synth",
            "ZaxasawaQa",
            "jinlinji",
            "zaxasawaqa")]
        [InlineData(
            "9675-v2-Jinlinji-ZaxasawaQa.synth",
            "ZaxasawaQa",
            "jinlinji",
            "zaxasawaqa")]
        [InlineData(
            "349-Jaroslav-Beck-Beat-Saber-Beat-Games-FNdolphin.synth",
            "Beat Games + FNdolphin",
            "jaroslavbeckbeatsaber",
            "beatgamesfndolphin")]
        [InlineData(
            "9675-v2-The-Baseballs-Umbrella-Single-Edit-Picoiva.synth",
            "ZaxasawaQa",
            "thebaseballsumbrellasingleeditpicoiva",
            "")]
        public void ParseSeparatesTheMapperFromTheSong(
            string fileName,
            string mapper,
            string expectedSong,
            string expectedMapper)
        {
            CdnMapIdentity identity = CdnMapIdentity.Parse(fileName, mapper);

            Assert.Equal(expectedSong, identity.SongKey);
            Assert.Equal(expectedMapper, identity.MapperKey);
        }

        [Fact]
        public void NormalizeKeyTreatsSpacesAndHyphensAsTheSameSeparator()
        {
            Assert.Equal(
                CdnMapIdentity.NormalizeKey("The Baseballs - Umbrella Single Edit"),
                CdnMapIdentity.NormalizeKey("The-Baseballs-Umbrella-Single-Edit"));
        }

        [Fact]
        public void IsSameMapRejectsAFileFromAnotherMapper()
        {
            MapItem map = CreateMap();

            Assert.False(CdnMapIdentity.IsSameMap(
                map,
                "9675-v2-The-Baseballs-Umbrella-Single-Edit-Picoiva.synth"));
            Assert.False(CdnMapIdentity.IsSameMap(
                map,
                "9675-Jinlinji-AnotherMapper.synth"));
        }

        [Fact]
        public void IsSameMapAcceptsVersionsAndDraftsOfTheSameMap()
        {
            MapItem map = CreateMap();

            Assert.True(CdnMapIdentity.IsSameMap(map, "9675-Jinlinji-ZaxasawaQa.synth"));
            Assert.True(CdnMapIdentity.IsSameMap(map, "9675-v2-Jinlinji-ZaxasawaQa.synth"));
            Assert.True(CdnMapIdentity.IsSameMap(
                map,
                "DRAFT-9675-v1-Jinlinji-ZaxasawaQa.synth"));
        }

        [Fact]
        public void IsSameMapFallsBackToTheMapperWhenTheApiFilenameIsUnknown()
        {
            MapItem map = CreateMap();
            map.filename = null;

            Assert.True(CdnMapIdentity.IsSameMap(map, "9675-Jinlinji-ZaxasawaQa.synth"));
            Assert.False(CdnMapIdentity.IsSameMap(
                map,
                "9675-v2-The-Baseballs-Umbrella-Single-Edit-Picoiva.synth"));
        }

        private static MapItem CreateMap() => new()
        {
            id = 9675,
            hash = "1a9ab01324aa6fb1f72225fb491589d0e73c2a1d65e1d10957eec11db37d1630",
            title = "Jīnlínjiǎ(金鳞甲)",
            artist = "洛天依",
            mapper = "ZaxasawaQa",
            filename = "9675-Jinlinji-ZaxasawaQa.synth",
            published = true,
            is_draft = false,
        };
    }
}
