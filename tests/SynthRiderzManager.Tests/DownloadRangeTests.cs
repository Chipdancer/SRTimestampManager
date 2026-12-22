using SynthRiderzManager.Content;
using SynthRiderzManager.Core;
using Xunit;

namespace SynthRiderzManager.Tests
{
    public class DownloadRangeTests
    {
        [Fact]
        public void GetScanEndId_DefaultsTo100PastTheLatestPublishedId()
        {
            Assert.Equal(100, DownloadRange.DefaultAllBeatmapsSearchLimit);
            Assert.Equal(1100, DownloadRange.GetScanEndId(1, null, 1000));
        }

        [Fact]
        public void GetScanEndId_DefaultsTo100PastTheStartWhenTheStartReachesTheLatestPublishedId()
        {
            Assert.Equal(1100, DownloadRange.GetScanEndId(1000, null, 1000));
            Assert.Equal(1150, DownloadRange.GetScanEndId(1050, null, 1000));
            Assert.Equal(5100, DownloadRange.GetScanEndId(5000, null, 1000));
            Assert.Equal(1100, DownloadRange.GetScanEndId(999, null, 1000));
        }

        [Fact]
        public void GetScanEndId_UsesAnExplicitEndId()
        {
            Assert.Equal(5000, DownloadRange.GetScanEndId(5000, 5000, 1000));
            Assert.Equal(3000, DownloadRange.GetScanEndId(1000, 3000, 1000));
        }
    }
}
