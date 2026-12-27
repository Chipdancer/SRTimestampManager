using System;
using System.IO;
using System.Threading.Tasks;
using SynthRiderzManager.Core;
using SynthRiderzManager.Core.Models;
using Xunit;

namespace SynthRiderzManager.Tests
{
    public sealed class ContentFileNameBuilderTests
    {
        [Fact]
        public void Build_AvatarUsesIdNameAndAuthorInThatOrder()
        {
            string fileName = ContentFileNameBuilder.Build(
                ContentType.Avatar,
                88,
                "Minecraft Enderman Girl :) ",
                "BeeWitcht",
                version: 3,
                sourceFileName: "bee minecraft.vrm");

            Assert.Equal("88-Minecraft-Enderman-Girl-BeeWitcht.vrm", fileName);
        }

        [Fact]
        public void Build_PlaylistUsesIdNameAndOwnerInThatOrder()
        {
            string fileName = ContentFileNameBuilder.Build(
                ContentType.Playlist,
                3209,
                "Video Game & 8 Bit",
                "Dalpek",
                version: 4,
                sourceFileName: "playlist.playlist");

            Assert.Equal("3209-Video-Game-and-8-Bit-Dalpek.playlist", fileName);
        }

        [Fact]
        public void Build_StageKeepsPlatformVersionAndVariant()
        {
            string fileName = ContentFileNameBuilder.Build(
                ContentType.Stage,
                119,
                "Void",
                "Jaysterr",
                version: 1,
                sourceFileName: "119-void-PC-v1-Alternate.stage");

            Assert.Equal("119-Void-PC-v1-Alternate.stage", fileName);
        }

        [Fact]
        public void Build_StageKeepsLegacyExtensionAndSpinMode()
        {
            string fileName = ContentFileNameBuilder.Build(
                ContentType.Stage,
                107,
                "Outer Space",
                "Jaysterr",
                version: 1,
                sourceFileName: "107-Outer-Space-PC-v1-Spin-Mode.spinstage");

            Assert.Equal("107-Outer-Space-PC-v1-Spin-Mode.spinstage", fileName);
        }

        [Fact]
        public void Build_PlaylistUsesTheApiNameEvenWhenTheResponseNameHasInvalidCharacters()
        {
            string fileName = ContentFileNameBuilder.Build(
                ContentType.Playlist,
                3134,
                "HOLY S***!",
                null,
                version: 0,
                sourceFileName: "HOLY%20S***!.playlist");

            Assert.Equal("3134-HOLY-S.playlist", fileName);
        }

        [Fact]
        public void Build_UnescapesUrlEncodedResponseNames()
        {
            string fileName = ContentFileNameBuilder.Build(
                ContentType.Stage,
                8,
                null,
                null,
                version: 0,
                sourceFileName: "epic%20twilight.stage");

            Assert.Equal("8-epic-twilight-PC.stage", fileName);
        }

        [Fact]
        public void ResolveTemplate_UsesTheApiFlagForTheCurrentStage()
        {
            StageTemplateVersion template = StageFileIdentity.ResolveTemplate(
                apiLegacy: false,
                fileName: "249-Fantasy-Fire-Base-PC.stage",
                uploadedAtUtc: new DateTime(2022, 1, 1, 0, 0, 0, DateTimeKind.Utc),
                isCurrentApiFile: true,
                out string source);

            Assert.Equal(StageTemplateVersion.V2, template);
            Assert.Equal("api", source);
        }

        [Fact]
        public void ResolveTemplate_UsesLegacyExtensionsForFilesNoLongerOnZ()
        {
            Assert.Equal(
                StageTemplateVersion.V1,
                StageFileIdentity.ResolveTemplate(
                    apiLegacy: null,
                    fileName: "legacy.stagequest",
                    uploadedAtUtc: null,
                    isCurrentApiFile: false,
                    out string source));
            Assert.Equal("extension", source);
            Assert.Equal(
                StageTemplateVersion.V1,
                StageFileIdentity.ResolveTemplate(
                    apiLegacy: null,
                    fileName: "legacy.spinstage",
                    uploadedAtUtc: null,
                    isCurrentApiFile: false,
                    out _));
            Assert.Equal(
                StageTemplateVersion.V2,
                StageFileIdentity.ResolveTemplate(
                    apiLegacy: null,
                    fileName: "current.stagedroid",
                    uploadedAtUtc: null,
                    isCurrentApiFile: false,
                    out _));
        }

        [Theory]
        [InlineData("2023-04-01T23:59:59Z", StageTemplateVersion.V1, "upload-date")]
        [InlineData("2023-04-02T00:00:00Z", StageTemplateVersion.Unknown, "unknown")]
        [InlineData("2023-10-30T23:59:59Z", StageTemplateVersion.Unknown, "unknown")]
        [InlineData("2023-10-31T00:00:00Z", StageTemplateVersion.V2, "upload-date")]
        public void ResolveTemplate_UsesTheDocumentedUploadDateBoundary(
            string timestamp,
            StageTemplateVersion expected,
            string expectedSource)
        {
            StageTemplateVersion template = StageFileIdentity.ResolveTemplate(
                apiLegacy: null,
                fileName: "unknown-stage-PC-v1.stage",
                uploadedAtUtc: DateTime.Parse(
                    timestamp,
                    System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.AdjustToUniversal),
                isCurrentApiFile: false,
                out string source);

            Assert.Equal(expected, template);
            Assert.Equal(expectedSource, source);
        }

        [Fact]
        public void ResolveTemplate_CanIdentifyBothTemplatesForTheSameStageId()
        {
            StageTemplateVersion legacyFile = StageFileIdentity.ResolveTemplate(
                apiLegacy: null,
                fileName: "125-Hex-Tunnel-Quest-v1.stagequest",
                uploadedAtUtc: new DateTime(2022, 6, 22, 0, 0, 0, DateTimeKind.Utc),
                isCurrentApiFile: false,
                out _);
            StageTemplateVersion currentFile = StageFileIdentity.ResolveTemplate(
                apiLegacy: false,
                fileName: "bf8bb346-279f-4f63-884f-7a9df20befcb.stage",
                uploadedAtUtc: new DateTime(2023, 11, 3, 0, 0, 0, DateTimeKind.Utc),
                isCurrentApiFile: true,
                out _);

            Assert.Equal(StageTemplateVersion.V1, legacyFile);
            Assert.Equal(StageTemplateVersion.V2, currentFile);
        }

        [Fact]
        public async Task ApiCache_PreservesFirstDownloadHashAndTimestamp()
        {
            string directory = Path.Combine(
                Path.GetTempPath(),
                "srtimestamp-first-download-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            try
            {
                string databasePath = Path.Combine(directory, "library.sqlite");
                var logger = new TestLogger();
                var database = new LocalDatabase(logger, databasePath);
                await database.Load();

                string contentKey = DownloadPolicy.FormatContentKey(ContentType.Avatar, 88);
                DateTime first = new(2024, 1, 2, 3, 4, 5, DateTimeKind.Utc);
                database.RecordContentMetadata(new ContentMetadataSnapshot
                {
                    ContentKey = contentKey,
                    ContentType = ContentType.Avatar,
                    SiteId = 88,
                    NormalizedFilename = "88-Minecraft-Enderman-Girl-BeeWitcht.vrm",
                    FirstDownloadSha256 = "first-hash",
                    FirstDownloadedAtUtc = first,
                    FetchedAtUtc = first,
                });
                database.RecordContentMetadata(new ContentMetadataSnapshot
                {
                    ContentKey = contentKey,
                    ContentType = ContentType.Avatar,
                    SiteId = 88,
                    NormalizedFilename = "88-renamed.vrm",
                    FirstDownloadSha256 = "second-hash",
                    FirstDownloadedAtUtc = first.AddDays(1),
                    FetchedAtUtc = first.AddDays(1),
                });
                Assert.True(await database.Save(force: true));

                var reloaded = new LocalDatabase(logger, databasePath);
                await reloaded.LoadExisting();
                ContentMetadataSnapshot? metadata = reloaded.GetContentMetadata(contentKey);

                Assert.NotNull(metadata);
                Assert.Equal("88-renamed.vrm", metadata!.NormalizedFilename);
                Assert.Equal("first-hash", metadata.FirstDownloadSha256);
                Assert.Equal(first, metadata.FirstDownloadedAtUtc);
            }
            finally
            {
                try
                {
                    Directory.Delete(directory, recursive: true);
                }
                catch (IOException)
                {
                }
            }
        }
    }
}
