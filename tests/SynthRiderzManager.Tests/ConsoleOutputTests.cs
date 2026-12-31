using System;
using System.Collections.Generic;
using SynthRiderzManager.Core;
using Xunit;

namespace SynthRiderzManager.Tests
{
    public class ConsoleOutputTests
    {
        [Theory]
        [InlineData("ERROR: could not write file", ConsoleOutput.ErrorColor)]
        [InlineData("Failed to move file", ConsoleOutput.ErrorColor)]
        [InlineData("Invalid timestamp", ConsoleOutput.ErrorColor)]
        [InlineData("Warning: duplicate map", ConsoleOutput.WarningColor)]
        [InlineData("Would move 3 files", ConsoleOutput.WarningColor)]
        [InlineData("Dry run: no changes", ConsoleOutput.WarningColor)]
        [InlineData("Downloaded 12 maps", ConsoleOutput.SuccessColor)]
        [InlineData("Downloads complete.", ConsoleOutput.SuccessColor)]
        [InlineData("Scanned 5,521 current beatmaps.", ConsoleOutput.SuccessColor)]
        [InlineData("Summary complete", ConsoleOutput.SuccessColor)]
        [InlineData("Loading database", ConsoleOutput.InfoColor)]
        [InlineData("Scanning installed maps", ConsoleOutput.InfoColor)]
        [InlineData("Content Root: C:\\SynthRidersUC", ConsoleOutput.InfoColor)]
        [InlineData("Beatmaps no longer available on the site: 484 (CustomSongs\\)", ConsoleOutput.WarningColor)]
        [InlineData("No cached mapper history.", ConsoleOutput.WarningColor)]
        [InlineData("Recheck of map 5 failed", ConsoleOutput.ErrorColor)]
        [InlineData("Everything is fine", ConsoleOutput.BodyColor)]
        public void GetLogColor_MapsMessagesToSeverityColors(string message, ConsoleColor expected)
        {
            Assert.Equal(expected, ConsoleOutput.GetLogColor(message));
        }

        [Fact]
        public void GetLogColor_InfoRowsUseBodyColor()
        {
            Assert.Equal(
                ConsoleOutput.BodyColor,
                ConsoleOutput.GetLogColor("[INFO] Unmanaged avatar file"));
            Assert.Equal(
                ConsoleOutput.BodyColor,
                ConsoleOutput.GetLogColor("[INFO] Scanned 133 files"));
        }

        [Fact]
        public void GetLogLineSegments_KeepsTheHeadingKeyColoredAndTheValueBodyColored()
        {
            IReadOnlyList<ProgressSegment> segments =
                ConsoleOutput.GetLogLineSegments("Loaded API cache from \"%APPDATA%\" (0.4s)");

            Assert.Equal(2, segments.Count);
            Assert.Equal("Loaded API cache", segments[0].Text);
            Assert.Equal(ConsoleOutput.HeadingColor, segments[0].Color);
            Assert.StartsWith(" from ", segments[1].Text, StringComparison.Ordinal);
            Assert.Equal(ConsoleOutput.BodyColor, segments[1].Color);
        }

        [Fact]
        public void GetLogLineSegments_RecognizesTheContentReconciliationHeading()
        {
            IReadOnlyList<ProgressSegment> segments =
                ConsoleOutput.GetLogLineSegments(
                    "Content Reconciliation: 0 renamed, 10 unmanaged, 0 duplicate, 0 removed.");

            Assert.Equal(2, segments.Count);
            Assert.Equal("Content Reconciliation:", segments[0].Text);
            Assert.Equal(ConsoleOutput.HeadingColor, segments[0].Color);
            Assert.StartsWith(" 0 renamed", segments[1].Text, StringComparison.Ordinal);
            Assert.Equal(ConsoleOutput.BodyColor, segments[1].Color);
        }

        [Fact]
        public void Palette_HeadingStatusAndSyntaxColorsAreDistinct()
        {
            ConsoleColor[] colors =
            {
                ConsoleOutput.TitleColor,
                ConsoleOutput.SectionColor,
                ConsoleOutput.SubsectionColor,
                ConsoleOutput.BodyColor,
                ConsoleOutput.InfoColor,
                ConsoleOutput.SuccessColor,
                ConsoleOutput.WarningColor,
                ConsoleOutput.ErrorColor,
                ConsoleOutput.HelpOptionColor,
                ConsoleOutput.HelpPlaceholderColor,
            };

            Assert.Equal(colors.Length, colors.Distinct().Count());
        }

        [Fact]
        public void GetLogColor_IgnoresTheSummaryPrefixAndCase()
        {
            Assert.Equal(ConsoleOutput.SuccessColor, ConsoleOutput.GetLogColor("[summary] downloaded 2 maps"));
            Assert.Equal(ConsoleOutput.ErrorColor, ConsoleOutput.GetLogColor("  error: missing file"));
        }

        [Fact]
        public void RowColorAlternator_AlternatesTheDarkShadeAndResetsOnColorChange()
        {
            var alternator = new RowColorAlternator();

            Assert.Equal(ConsoleOutput.SuccessColor, alternator.Next(ConsoleOutput.SuccessColor));
            Assert.Equal(ConsoleColor.DarkGreen, alternator.Next(ConsoleOutput.SuccessColor));
            Assert.Equal(ConsoleOutput.SuccessColor, alternator.Next(ConsoleOutput.SuccessColor));

            Assert.Equal(ConsoleOutput.WarningColor, alternator.Next(ConsoleOutput.WarningColor));
            Assert.Equal(ConsoleOutput.WarningAlternateColor, alternator.Next(ConsoleOutput.WarningColor));

            Assert.Equal(ConsoleOutput.ErrorColor, alternator.Next(ConsoleOutput.ErrorColor));
            Assert.Equal(ConsoleOutput.ErrorAlternateColor, alternator.Next(ConsoleOutput.ErrorColor));
        }

        [Fact]
        public void RowColorAlternator_ResetStartsTheNextBlockOnTheBaseColor()
        {
            var alternator = new RowColorAlternator();

            Assert.Equal(ConsoleOutput.BodyColor, alternator.Next(ConsoleOutput.BodyColor));
            Assert.Equal(ConsoleColor.DarkGray, alternator.Next(ConsoleOutput.BodyColor));
            alternator.Reset();
            Assert.Equal(ConsoleOutput.BodyColor, alternator.Next(ConsoleOutput.BodyColor));
        }

        [Theory]
        [InlineData(ConsoleColor.DarkGreen)]
        [InlineData(ConsoleColor.DarkCyan)]
        [InlineData(ConsoleColor.DarkGray)]
        [InlineData(ConsoleColor.Black)]
        public void RowColorAlternator_FallsBackWhenNoDarkShadeExists(ConsoleColor color)
        {
            var alternator = new RowColorAlternator();

            Assert.False(RowColorAlternator.TryGetDarkShade(color, out _));
            Assert.Equal(color, alternator.Next(color));
            Assert.Equal(color, alternator.Next(color));
        }
    }
}
