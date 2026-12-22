using SynthRiderzManager.Content;
using SynthRiderzManager.Core;
using Xunit;

namespace SynthRiderzManager.Tests
{
    public sealed class MapRepoResultTests
    {
        [Fact]
        public void CombineResults_EmptySuccessfulFallbackReturnsSuccess()
        {
            var primary = new DownloadResult(false, 0);
            var fallback = new DownloadResult(true, 0);

            var result = MapRepo.CombineResults(primary, fallback);

            Assert.True(result.Success);
            Assert.Equal(0, result.NewMapsFound);
        }

        [Fact]
        public void CombineResults_EmptyFallbackDoesNotMaskPrimaryFailures()
        {
            var primary = new DownloadResult(false, 2, 0, 2);
            var fallback = new DownloadResult(true, 0);

            var result = MapRepo.CombineResults(primary, fallback);

            Assert.False(result.Success);
            Assert.Equal(2, result.NewMapsFailed);
        }

        [Fact]
        public void CombineResults_MergesPartialDownloads()
        {
            var primary = new DownloadResult(false, 2, 1, 1);
            var fallback = new DownloadResult(true, 1, 1);

            var result = MapRepo.CombineResults(primary, fallback);

            Assert.True(result.Success);
            Assert.Equal(2, result.NewMapsFound);
            Assert.Equal(2, result.NewMapsDownloaded);
            Assert.Equal(0, result.NewMapsFailed);
        }
    }
}
