using SynthRiderzManager.Core;
using Xunit;

namespace SynthRiderzManager.Tests
{
    public sealed class ProgressLogTests
    {
        [Fact]
        public void PadProgressLine_NullMessagePadsToWidth()
        {
            Assert.Equal("     ", ConsoleLogHandler.PadProgressLine(null, 5));
        }

        [Fact]
        public void FitProgressLine_NullMessageReturnsEmpty()
        {
            Assert.Equal(string.Empty, ConsoleLogHandler.FitProgressLine(null, 10));
        }

        [Fact]
        public void WrapProgressMessage_NullMessageYieldsEmptyLine()
        {
            Assert.Equal(new[] { string.Empty }, ConsoleLogHandler.WrapProgressMessage(null, 10));
        }

        [Fact]
        public void GetDisplayWidth_NullMessageReturnsZero()
        {
            Assert.Equal(0, ConsoleLogHandler.GetDisplayWidth(null));
        }
    }
}
