using Xunit;

namespace SRTimestampLib.Tests
{
    public sealed class ProgressLogTests
    {
        [Fact]
        public void PadProgressLine_NullMessagePadsToWidth()
        {
            Assert.Equal("     ", SRLogHandler.PadProgressLine(null, 5));
        }

        [Fact]
        public void FitProgressLine_NullMessageReturnsEmpty()
        {
            Assert.Equal(string.Empty, SRLogHandler.FitProgressLine(null, 10));
        }

        [Fact]
        public void WrapProgressMessage_NullMessageYieldsEmptyLine()
        {
            Assert.Equal(new[] { string.Empty }, SRLogHandler.WrapProgressMessage(null, 10));
        }

        [Fact]
        public void GetDisplayWidth_NullMessageReturnsZero()
        {
            Assert.Equal(0, SRLogHandler.GetDisplayWidth(null));
        }
    }
}
