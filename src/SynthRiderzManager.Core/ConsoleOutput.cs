using System.Text.RegularExpressions;

namespace SynthRiderzManager.Core
{
#if !UNITY_2021_3_OR_NEWER // Ignore in Unity
    public static class ConsoleOutput
    {
        private static readonly object OutputLock = new();
        private static readonly Regex HelpTokenRegex =
            new(@"--[A-Za-z0-9-]+|-h|<[^>]+>|\[(?:directory|options)\]", RegexOptions.Compiled);

        // One palette for every console surface. Headings use the title, accent, section,
        // and subsection colors; status and syntax colors are deliberately separate.
        public const ConsoleColor TitleColor = ConsoleColor.White;
        public const ConsoleColor AccentTitleColor = ConsoleColor.Yellow;
        public const ConsoleColor SectionColor = ConsoleColor.Cyan;
        public const ConsoleColor HeadingColor = InfoColor;
        public const ConsoleColor SubsectionColor = ConsoleColor.Magenta;
        public const ConsoleColor BodyColor = ConsoleColor.Gray;
        public const ConsoleColor InfoColor = ConsoleColor.Blue;
        public const ConsoleColor SuccessColor = ConsoleColor.Green;
        public const ConsoleColor WarningColor = ConsoleColor.Yellow;
        public const ConsoleColor WarningAlternateColor = ConsoleColor.DarkYellow;
        public const ConsoleColor ErrorColor = ConsoleColor.Red;
        public const ConsoleColor ErrorAlternateColor = ConsoleColor.DarkRed;
        public const ConsoleColor HelpOptionColor = ConsoleColor.DarkGreen;
        public const ConsoleColor HelpPlaceholderColor = ConsoleColor.DarkCyan;
        public const ConsoleColor ProgressColor = ConsoleColor.White;
        public const ConsoleColor ProgressDetailColor = ConsoleColor.Gray;

        public static void WriteTitle(string message, ConsoleColor color = TitleColor) =>
            WriteLine(message, color);

        public static void WriteSection(string message) =>
            WriteLine(message, SectionColor);

        public static void WriteSubsection(string message) =>
            WriteLine(message, SubsectionColor);

        public static void WriteInfo(string message) =>
            WriteLine(message, InfoColor);

        public static void WriteSuccess(string message) =>
            WriteLine(message, SuccessColor);

        public static void WriteWarning(string message)
        {
            string text = EnsurePrefix("[WARN] ", message);
            lock (OutputLock)
            {
                WriteLine(text, WarningColors.Next(WarningColor));
            }
        }

        public static void WriteBody(string message) =>
            WriteLine(message, BodyColor);

        public static void WriteKeyValue(
            string label,
            string value,
            ConsoleColor labelColor = InfoColor,
            ConsoleColor valueColor = BodyColor)
        {
            Write(label, labelColor);
            WriteLine(value, valueColor);
        }

        public static void WriteHelpTitle(string message) =>
            WriteTitle(message);

        public static void WriteHelpSection(string message) =>
            WriteSection(message);

        public static void WriteHelpSubsection(string message) =>
            WriteSubsection(message);

        public static void WriteHelpLine(string text, ConsoleColor defaultColor = BodyColor)
        {
            int start = 0;
            foreach (Match match in HelpTokenRegex.Matches(text))
            {
                Write(text.Substring(start, match.Index - start), defaultColor);
                Write(
                    match.Value,
                    match.Value.StartsWith("<", StringComparison.Ordinal) ||
                    match.Value.StartsWith("[", StringComparison.Ordinal)
                        ? HelpPlaceholderColor
                        : HelpOptionColor);
                start = match.Index + match.Length;
            }
            WriteLine(text.Substring(start), defaultColor);
        }

        public static ConsoleColor GetLogColor(string? message)
        {
            string text = (message ?? string.Empty).TrimStart();
            if (text.StartsWith("[summary] ", StringComparison.OrdinalIgnoreCase))
            {
                text = text.Substring("[summary] ".Length);
            }

            if (text.StartsWith("[DEBUG] ", StringComparison.OrdinalIgnoreCase))
            {
                return ConsoleColor.Gray;
            }

            if (text.StartsWith("[INFO] ", StringComparison.OrdinalIgnoreCase))
            {
                return BodyColor;
            }

            if (text.StartsWith("[WARN] ", StringComparison.OrdinalIgnoreCase))
            {
                return WarningColor;
            }

            if (text.StartsWith("[ERROR] ", StringComparison.OrdinalIgnoreCase))
            {
                return ErrorColor;
            }

            if (text.StartsWith("ERROR", StringComparison.OrdinalIgnoreCase) ||
                text.StartsWith("Failed", StringComparison.OrdinalIgnoreCase) ||
                text.StartsWith("Invalid", StringComparison.OrdinalIgnoreCase) ||
                text.StartsWith("Recheck of", StringComparison.OrdinalIgnoreCase) ||
                text.StartsWith("Could not", StringComparison.OrdinalIgnoreCase))
            {
                return ErrorColor;
            }

            if (text.StartsWith("Would ", StringComparison.OrdinalIgnoreCase) ||
                text.StartsWith("Dry run", StringComparison.OrdinalIgnoreCase) ||
                text.StartsWith("Warning", StringComparison.OrdinalIgnoreCase) ||
                text.StartsWith("No ", StringComparison.OrdinalIgnoreCase) ||
                text.StartsWith("Keeping ", StringComparison.OrdinalIgnoreCase) ||
                text.StartsWith("Skipping ", StringComparison.OrdinalIgnoreCase) ||
                text.StartsWith("Skipped:", StringComparison.OrdinalIgnoreCase) ||
                text.StartsWith("Refusing ", StringComparison.OrdinalIgnoreCase) ||
                text.StartsWith("Local library database not found", StringComparison.OrdinalIgnoreCase) ||
                text.StartsWith("Beatmaps republished", StringComparison.OrdinalIgnoreCase) ||
                text.StartsWith("Beatmaps no longer available", StringComparison.OrdinalIgnoreCase) ||
                text.StartsWith("Unpublished beatmaps", StringComparison.OrdinalIgnoreCase) ||
                text.StartsWith("Removed draft beatmaps", StringComparison.OrdinalIgnoreCase) ||
                text.StartsWith("Unconfirmed previously", StringComparison.OrdinalIgnoreCase) ||
                text.StartsWith("Availability not checked", StringComparison.OrdinalIgnoreCase) ||
                text.StartsWith("Unpublished draft beatmaps", StringComparison.OrdinalIgnoreCase) ||
                text.StartsWith("Draft beatmaps with", StringComparison.OrdinalIgnoreCase) ||
                text.StartsWith("Private drafts", StringComparison.OrdinalIgnoreCase) ||
                text.StartsWith("Beatmaps never available", StringComparison.OrdinalIgnoreCase) ||
                text.StartsWith("Duplicate map hash", StringComparison.OrdinalIgnoreCase) ||
                text.StartsWith("Map with hash already exists", StringComparison.OrdinalIgnoreCase))
            {
                return WarningColor;
            }

            if (text.StartsWith("Done", StringComparison.OrdinalIgnoreCase) ||
                text.StartsWith("Finished", StringComparison.OrdinalIgnoreCase) ||
                text.StartsWith("Downloaded", StringComparison.OrdinalIgnoreCase) ||
                text.StartsWith("Downloads complete", StringComparison.OrdinalIgnoreCase) ||
                text.StartsWith("Moved", StringComparison.OrdinalIgnoreCase) ||
                text.StartsWith("Removed", StringComparison.OrdinalIgnoreCase) ||
                text.StartsWith("Read", StringComparison.OrdinalIgnoreCase) ||
                text.StartsWith("Scanned", StringComparison.OrdinalIgnoreCase) ||
                text.StartsWith("Installed beatmap scan complete", StringComparison.OrdinalIgnoreCase) ||
                text.StartsWith("Checked SynthRiderz", StringComparison.OrdinalIgnoreCase) ||
                text.StartsWith("Refreshed ", StringComparison.OrdinalIgnoreCase) ||
                text.StartsWith("Cleared removed tombstone", StringComparison.OrdinalIgnoreCase) ||
                text.StartsWith("Rechecked map", StringComparison.OrdinalIgnoreCase) ||
                text.StartsWith("Saved ", StringComparison.OrdinalIgnoreCase) ||
                text.StartsWith("Archived ", StringComparison.OrdinalIgnoreCase) ||
                text.StartsWith("Policy thresholds updated", StringComparison.OrdinalIgnoreCase) ||
                text.StartsWith("SynthDB ", StringComparison.OrdinalIgnoreCase) ||
                text.StartsWith("Summary complete", StringComparison.OrdinalIgnoreCase) ||
                text.StartsWith("Update complete", StringComparison.OrdinalIgnoreCase) ||
                text.StartsWith("DB loaded", StringComparison.OrdinalIgnoreCase) ||
                text.EndsWith("Done", StringComparison.OrdinalIgnoreCase) ||
                text.EndsWith("Done.", StringComparison.OrdinalIgnoreCase) ||
                text.EndsWith("Done waiting.", StringComparison.OrdinalIgnoreCase) ||
                text.EndsWith("done processing files.", StringComparison.OrdinalIgnoreCase))
            {
                return SuccessColor;
            }

            if (text.StartsWith("Loading", StringComparison.OrdinalIgnoreCase) ||
                text.StartsWith("Loaded ", StringComparison.OrdinalIgnoreCase) ||
                text.StartsWith("Scanning", StringComparison.OrdinalIgnoreCase) ||
                text.StartsWith("Checking", StringComparison.OrdinalIgnoreCase) ||
                text.StartsWith("Processing", StringComparison.OrdinalIgnoreCase) ||
                text.StartsWith("Updating", StringComparison.OrdinalIgnoreCase) ||
                text.StartsWith("Downloading", StringComparison.OrdinalIgnoreCase) ||
                text.StartsWith("Attempting", StringComparison.OrdinalIgnoreCase) ||
                text.StartsWith("Getting", StringComparison.OrdinalIgnoreCase) ||
                text.StartsWith("Requesting", StringComparison.OrdinalIgnoreCase) ||
                text.StartsWith("Saving", StringComparison.OrdinalIgnoreCase) ||
                text.StartsWith("Trying", StringComparison.OrdinalIgnoreCase) ||
                text.StartsWith("Found", StringComparison.OrdinalIgnoreCase) ||
                text.StartsWith("Comparing", StringComparison.OrdinalIgnoreCase) ||
                text.StartsWith("Enumerating", StringComparison.OrdinalIgnoreCase) ||
                text.StartsWith("Rebuilding", StringComparison.OrdinalIgnoreCase) ||
                text.StartsWith("Preparing", StringComparison.OrdinalIgnoreCase) ||
                text.StartsWith("Metadata scan", StringComparison.OrdinalIgnoreCase) ||
                text.StartsWith("Content root", StringComparison.OrdinalIgnoreCase) ||
                text.StartsWith("Temporary download directory", StringComparison.OrdinalIgnoreCase) ||
                text.StartsWith("Return to", StringComparison.OrdinalIgnoreCase) ||
                text.StartsWith("The next download", StringComparison.OrdinalIgnoreCase) ||
                text.StartsWith("Policy file", StringComparison.OrdinalIgnoreCase) ||
                text.StartsWith("local files:", StringComparison.OrdinalIgnoreCase) ||
                text.StartsWith("Archive comparison scan", StringComparison.OrdinalIgnoreCase))
            {
                return InfoColor;
            }

            return BodyColor;
        }

        private static readonly string[] HeadingPrefixes =
        {
            "Loaded API cache",
            "Loaded local library database",
            "Content Reconciliation:",
            "Content Root:",
            "Temporary download directory:",
        };

        public static void WriteLogLine(string message)
        {
            if (message.StartsWith("[ERROR] ", StringComparison.OrdinalIgnoreCase))
            {
                WriteErrorLine(message);
                return;
            }

            if (message.StartsWith("[WARN] ", StringComparison.OrdinalIgnoreCase))
            {
                WriteWarning(message);
                return;
            }

            foreach (ProgressSegment segment in GetLogLineSegments(message))
            {
                Write(segment.Text, segment.Color);
            }
            WriteLine(string.Empty, BodyColor);
        }

        /// <summary>
        /// Splits a log line into the segments the palette assigns to it. Headings keep a
        /// distinct colour for their label while the value stays body text; every other
        /// line uses one severity colour. The console logger uses the same segments so
        /// append-only output keeps the normal palette.
        /// </summary>
        public static IReadOnlyList<ProgressSegment> GetLogLineSegments(string? message)
        {
            string text = message ?? string.Empty;
            foreach (string prefix in HeadingPrefixes)
            {
                if (text.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                {
                    return new[]
                    {
                        new ProgressSegment(prefix, HeadingColor),
                        new ProgressSegment(text.Substring(prefix.Length), BodyColor),
                    };
                }
            }

            return new[] { new ProgressSegment(text, GetLogColor(text)) };
        }

        private static readonly RowColorAlternator WarningColors = new();
        private static readonly RowColorAlternator ErrorColors = new();

        public static void Write(string message, ConsoleColor color, bool isError = false)
        {
            lock (OutputLock)
            {
                FileLogWriter.Write(message);
                TextWriter writer = isError ? Console.Error : Console.Out;
                bool isRedirected = isError ? Console.IsErrorRedirected : Console.IsOutputRedirected;
                if (isRedirected)
                {
                    writer.Write(message);
                    return;
                }

                ConsoleColor originalColor = Console.ForegroundColor;
                try
                {
                    Console.ForegroundColor = color;
                    writer.Write(message);
                }
                finally
                {
                    Console.ForegroundColor = originalColor;
                }
            }
        }

        public static void WriteLine(string message, ConsoleColor color, bool isError = false)
        {
            Write(message + Environment.NewLine, color, isError);
        }

        public static void WriteErrorLine(string? message)
        {
            string text = EnsurePrefix("[ERROR] ", message ?? "");
            lock (OutputLock)
            {
                WriteLine(text, ErrorColors.Next(ErrorColor), isError: true);
            }
        }

        private static string EnsurePrefix(string prefix, string message) =>
            message.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                ? message
                : prefix + message;
    }

    /// <summary>
    /// Allows for easier mapping between Unity code and this utility
    /// </summary>
    public class Debug
    {
        public static void Log(string message) => ConsoleOutput.WriteLogLine(message);
        public static void LogError(string message) => ConsoleOutput.WriteErrorLine(message);
    }
#endif
}
