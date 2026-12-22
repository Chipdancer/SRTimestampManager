using System.IO;
using SynthRiderzManager.Core;
using Xunit;

namespace SynthRiderzManager.Tests
{
    public sealed class ContentRootResolverTests
    {
        [Fact]
        public void Resolve_RebasesAGameRootOntoItsSynthRidersUCChild()
        {
            string root = Path.Combine(Path.GetTempPath(), "srm-root-" + System.Guid.NewGuid().ToString("N"));
            string content = Path.Combine(root, "SynthRidersUC");
            Directory.CreateDirectory(Path.Combine(content, "CustomSongs"));
            try
            {
                Assert.Equal(content, ContentRootResolver.Resolve(root));
            }
            finally
            {
                Directory.Delete(root, recursive: true);
            }
        }

        [Fact]
        public void Resolve_RebasesWhenOnlyTheSynthRidersUCChildExists()
        {
            string root = Path.Combine(Path.GetTempPath(), "srm-root-" + System.Guid.NewGuid().ToString("N"));
            string content = Path.Combine(root, "SynthRidersUC");
            Directory.CreateDirectory(content);
            try
            {
                Assert.Equal(content, ContentRootResolver.Resolve(root));
            }
            finally
            {
                Directory.Delete(root, recursive: true);
            }
        }

        [Fact]
        public void Normalize_TrimsAStrayTrailingQuote()
        {
            Assert.Equal(
                @"C:\Games\SynthRiders\",
                ContentRootResolver.Normalize(@"C:\Games\SynthRiders\"""));
        }

        [Fact]
        public void LooksLikeDirectory_IgnoresAStrayTrailingQuote()
        {
            Assert.True(ContentRootResolver.LooksLikeDirectory(@"C:\Games\SynthRiders\"""));
        }
    }
}
