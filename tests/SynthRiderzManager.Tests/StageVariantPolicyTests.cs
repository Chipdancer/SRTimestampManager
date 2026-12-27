using System.IO;
using SynthRiderzManager.Core;
using Xunit;

namespace SynthRiderzManager.Tests
{
    public sealed class StageVariantPolicyTests
    {
        [Fact]
        public void ModernRootUsesStageForPcAndStagedroidForQuest()
        {
            string root = Path.Combine(
                Path.GetTempPath(),
                "SynthRidersUC-" + System.Guid.NewGuid().ToString("N"),
                "SynthRidersUC");
            string stages = Path.Combine(root, "CustomStages");

            Assert.True(StageVariantPolicy.IsAllowed(stages, "stage.stage"));
            Assert.True(StageVariantPolicy.IsAllowed(stages, "stage.stagedroid"));
            Assert.False(StageVariantPolicy.IsAllowed(stages, "stage.spinstage"));
            Assert.False(StageVariantPolicy.IsAllowed(stages, "stage.stagequest"));
            Assert.False(StageVariantPolicy.IsAllowed(stages, "stage.spinstagequest"));
        }

        [Fact]
        public void PcStageAndSpinStageAtTheSameVersionAreLegacy()
        {
            string stages = Path.Combine(
                Path.GetTempPath(),
                "SynthRidersUC-" + System.Guid.NewGuid().ToString("N"),
                "SynthRidersUC",
                "CustomStages");
            string[] siblings = { "174-Rainbow-Road-PC-v1.stage", "174-Rainbow-Road-PC-v1.spinstage" };

            Assert.False(StageVariantPolicy.IsAllowed(
                stages,
                "174-Rainbow-Road-PC-v1.stage",
                siblings));
            Assert.True(StageVariantPolicy.IsAllowed(
                stages,
                "174-Rainbow-Road-PC-v2.stage",
                siblings));
        }

        [Fact]
        public void ClassicRootUsesLegacyQuestVariants()
        {
            string root = Path.Combine(
                Path.GetTempPath(),
                "SynthRidersClassic-" + System.Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path.Combine(root, "Avatars"));
            string stages = Path.Combine(root, "CustomStages");

            Assert.True(StageVariantPolicy.IsAllowed(stages, "stage.stage"));
            Assert.True(StageVariantPolicy.IsAllowed(stages, "stage.spinstage"));
            Assert.True(StageVariantPolicy.IsAllowed(stages, "stage.stagequest"));
            Assert.True(StageVariantPolicy.IsAllowed(stages, "stage.spinstagequest"));
            Assert.False(StageVariantPolicy.IsAllowed(stages, "stage.stagedroid"));
        }
    }
}
