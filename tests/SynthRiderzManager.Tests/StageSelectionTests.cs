using System;
using System.IO;
using Newtonsoft.Json;
using SynthRiderzManager.Core;
using Xunit;

namespace SynthRiderzManager.Tests
{
    public sealed class StageSelectionTests
    {
        [Theory]
        [InlineData("legacy", StageTemplateSelection.Legacy)]
        [InlineData("v1", StageTemplateSelection.Legacy)]
        [InlineData("current", StageTemplateSelection.Current)]
        [InlineData("v2", StageTemplateSelection.Current)]
        [InlineData("all", StageTemplateSelection.All)]
        [InlineData("none", StageTemplateSelection.None)]
        public void TemplateSelectionParsesAliases(string value, StageTemplateSelection expected)
        {
            Assert.True(StageTemplateSelections.TryParse(value, out StageTemplateSelection actual));
            Assert.Equal(expected, actual);
        }

        [Fact]
        public void PlatformSelectionAllSelectsBoth()
        {
            Assert.True(StagePlatformSelections.TryParse("all", out StagePlatformSelection selection));
            Assert.Equal(StagePlatformSelection.Both, selection);
        }

        [Fact]
        public void PcSteamPathInfersPcAndCurrentTemplate()
        {
            string root = Path.Combine(
                Path.GetTempPath(),
                "SteamLibrary",
                "steamapps",
                "common",
                "SynthRiders",
                "SynthRidersUC");
            StageLibraryProfile profile = StageLibraryProfile.Infer(root);

            Assert.Equal(StagePlatformSelection.Pc, profile.Platforms);
            Assert.Equal(StageTemplateSelection.Current, profile.Templates);
            Assert.Equal(StageContentLayout.Modern, profile.Layout);
        }

        [Fact]
        public void AndroidStoragePathInfersQuest()
        {
            StageLibraryProfile profile = StageLibraryProfile.Infer(
                "/storage/emulated/0/Android/data/com.kluge.SynthRiders/files/SynthRidersUC");

            Assert.Equal(StagePlatformSelection.Quest, profile.Platforms);
            Assert.Equal(StageTemplateSelection.Current, profile.Templates);
            Assert.Equal(StageContentLayout.Modern, profile.Layout);
        }

        [Fact]
        public void MountedAndroidPathInfersQuest()
        {
            StageLibraryProfile profile = StageLibraryProfile.Infer(
                "/media/user/Phone/Internal storage/SynthRidersUC");

            Assert.Equal(StagePlatformSelection.Quest, profile.Platforms);
            Assert.Equal(StageContentLayout.Modern, profile.Layout);
        }

        [Fact]
        public void ClassicRootInfersLegacyTemplate()
        {
            string root = Path.Combine(
                Path.GetTempPath(),
                "srtimestamp-classic-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path.Combine(root, "Avatars"));
            try
            {
                StageLibraryProfile profile = StageLibraryProfile.Infer(root);

                Assert.Equal(StagePlatformSelection.Pc, profile.Platforms);
                Assert.Equal(StageTemplateSelection.Legacy, profile.Templates);
                Assert.Equal(StageContentLayout.Classic, profile.Layout);
            }
            finally
            {
                Directory.Delete(root, recursive: true);
            }
        }

        [Fact]
        public void ExistingQuestFilesInfersQuestWhenLayoutIsUnknown()
        {
            string root = Path.Combine(
                Path.GetTempPath(),
                "srtimestamp-quest-files-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path.Combine(root, "CustomStages"));
            File.WriteAllText(Path.Combine(root, "CustomStages", "9-stage.stagedroid"), "");
            try
            {
                Assert.Equal(
                    StagePlatformSelection.Quest,
                    StageLibraryProfile.InferPlatform(root));
            }
            finally
            {
                Directory.Delete(root, recursive: true);
            }
        }

        [Fact]
        public void ManagedStageNameExposesVersionAndTemplate()
        {
            const string fileName =
                "Above Sunset Base (v2) by 0mni_dreamer (#240) (Remastered v2).stage";
            StageFileParts parts = StageFileIdentity.Parse(fileName, 0);

            Assert.Equal(2, parts.Version);
            Assert.Equal(StageTemplateVersion.V2, StageFileIdentity.InferFromFile(
                fileName,
                uploadedAtUtc: null,
                out _));
        }

        [Fact]
        public void StageSelectionPolicyRoundTrips()
        {
            var settings = new DownloadPolicySettings
            {
                StagePlatforms = StagePlatformSelection.Both,
                StageTemplates = StageTemplateSelection.All,
            };

            string json = JsonConvert.SerializeObject(settings);
            DownloadPolicySettings loaded =
                JsonConvert.DeserializeObject<DownloadPolicySettings>(json)!;

            Assert.Equal(StagePlatformSelection.Both, loaded.StagePlatforms);
            Assert.Equal(StageTemplateSelection.All, loaded.StageTemplates);
        }
    }
}
