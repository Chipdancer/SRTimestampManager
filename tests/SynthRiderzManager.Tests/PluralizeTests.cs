using SynthRiderzManager.Core;
using Xunit;

namespace SynthRiderzManager.Tests
{
    public sealed class PluralizeTests
    {
        [Theory]
        [InlineData(0, "file", "files")]
        [InlineData(1, "file", "file")]
        [InlineData(2, "file", "files")]
        [InlineData(5816, "file", "files")]
        public void Count_UsesTheSingularOnlyForOne(long count, string singular, string expected)
        {
            Assert.Equal($"{count:N0} {expected}", Pluralize.Count(count, singular));
        }

        [Theory]
        [InlineData(1, "map ID", "map IDs", "map ID")]
        [InlineData(4571, "map ID", "map IDs", "map IDs")]
        public void Word_SupportsAnExplicitPlural(
            long count,
            string singular,
            string plural,
            string expected)
        {
            Assert.Equal(expected, Pluralize.Word(count, singular, plural));
        }
    }
}
