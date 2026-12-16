using SynthRiderzManager;
using Xunit;

namespace SRTimestampLib.Tests
{
    public sealed class CliArgumentTests
    {
        [Fact]
        public void NormalizeArguments_MovesLeadingDirectoryAfterCommand()
        {
            string[] result = Program.NormalizeArguments(
                new[] { @"C:\SynthRidersUC", "download", "--last-month" });

            Assert.Equal(
                new[] { "download", @"C:\SynthRidersUC", "--last-month" },
                result);
        }

        [Fact]
        public void NormalizeArguments_LeavesDocumentedOrderUnchanged()
        {
            string[] arguments = { "download", @"C:\SynthRidersUC", "--last-month" };

            Assert.Same(arguments, Program.NormalizeArguments(arguments));
        }

        [Fact]
        public void NormalizeArguments_LeavesUnknownSingleArgumentUnchanged()
        {
            string[] arguments = { "not-a-command" };

            Assert.Same(arguments, Program.NormalizeArguments(arguments));
        }
    }
}
