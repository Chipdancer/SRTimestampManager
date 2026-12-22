using System.Globalization;
using SynthRiderzManager.Core;
using Xunit;

namespace SynthRiderzManager.Tests
{
    public sealed class NumberFormatterTests
    {
        [Fact]
        public void FormatCount_UsesTheRequestedLocale()
        {
            Assert.Equal("1,253,443", NumberFormatter.FormatCount(1253443, CultureInfo.GetCultureInfo("en-US")));
            Assert.Equal("1.253.443", NumberFormatter.FormatCount(1253443, CultureInfo.GetCultureInfo("de-DE")));
        }

        [Fact]
        public void FormatDecimal_KeepsAtMostTwoDecimalPlaces()
        {
            Assert.Equal("0.98", NumberFormatter.FormatDecimal(0.98, provider: CultureInfo.InvariantCulture));
            Assert.Equal("615.14", NumberFormatter.FormatDecimal(615.1355741, provider: CultureInfo.InvariantCulture));
            Assert.Equal("615", NumberFormatter.FormatDecimal(615, provider: CultureInfo.InvariantCulture));
        }

        [Fact]
        public void FormatScore_ParsesSiteValuesInvariantlyAndFormatsLocally()
        {
            Assert.Equal("615.14", NumberFormatter.FormatScore("615.1355741", provider: CultureInfo.InvariantCulture));
            Assert.Equal("615,14", NumberFormatter.FormatScore("615.1355741", provider: CultureInfo.GetCultureInfo("de-DE")));
            Assert.Equal("unknown", NumberFormatter.FormatScore("unknown"));
            Assert.Equal("?", NumberFormatter.FormatScore(null));
        }
    }
}
