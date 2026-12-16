namespace SRTimestampLib
{
#if !UNITY_2021_3_OR_NEWER // Ignore in Unity
    public static class ConsoleOutput
    {
        private static readonly object OutputLock = new();

        public static ConsoleColor GetLogColor(string? message)
        {
            string text = (message ?? string.Empty).TrimStart();
            if (text.StartsWith("[summary] ", StringComparison.OrdinalIgnoreCase))
            {
                text = text.Substring("[summary] ".Length);
            }

            if (text.StartsWith("ERROR", StringComparison.OrdinalIgnoreCase) ||
                text.StartsWith("Failed", StringComparison.OrdinalIgnoreCase) ||
                text.StartsWith("Invalid", StringComparison.OrdinalIgnoreCase))
            {
                return ConsoleColor.Red;
            }

            if (text.StartsWith("Would ", StringComparison.OrdinalIgnoreCase) ||
                text.StartsWith("Dry run", StringComparison.OrdinalIgnoreCase) ||
                text.StartsWith("Warning", StringComparison.OrdinalIgnoreCase) ||
                text.StartsWith("Duplicate map hash", StringComparison.OrdinalIgnoreCase) ||
                text.StartsWith("Map with hash already exists", StringComparison.OrdinalIgnoreCase))
            {
                return ConsoleColor.Yellow;
            }

            if (text.StartsWith("Done", StringComparison.OrdinalIgnoreCase) ||
                text.StartsWith("Finished", StringComparison.OrdinalIgnoreCase) ||
                text.StartsWith("Downloaded", StringComparison.OrdinalIgnoreCase) ||
                text.StartsWith("Moved", StringComparison.OrdinalIgnoreCase) ||
                text.StartsWith("Removed", StringComparison.OrdinalIgnoreCase) ||
                text.StartsWith("Read", StringComparison.OrdinalIgnoreCase) ||
                text.StartsWith("Scanned", StringComparison.OrdinalIgnoreCase) ||
                text.StartsWith("Summary complete", StringComparison.OrdinalIgnoreCase) ||
                text.StartsWith("Update complete", StringComparison.OrdinalIgnoreCase) ||
                text.StartsWith("DB loaded", StringComparison.OrdinalIgnoreCase) ||
                text.EndsWith("Done", StringComparison.OrdinalIgnoreCase) ||
                text.EndsWith("Done.", StringComparison.OrdinalIgnoreCase) ||
                text.EndsWith("Done waiting.", StringComparison.OrdinalIgnoreCase) ||
                text.EndsWith("done processing files.", StringComparison.OrdinalIgnoreCase))
            {
                return ConsoleColor.Green;
            }

            if (text.StartsWith("Loading", StringComparison.OrdinalIgnoreCase) ||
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
                text.StartsWith("Archive comparison scan", StringComparison.OrdinalIgnoreCase))
            {
                return ConsoleColor.Cyan;
            }

            return ConsoleColor.Gray;
        }

        public static void WriteLogLine(string message) =>
            WriteLine(message, GetLogColor(message));

        public static void Write(string message, ConsoleColor color, bool isError = false)
        {
            lock (OutputLock)
            {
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
    }

    /// <summary>
    /// Allows for easier mapping between Unity code and this utility
    /// </summary>
    public class Debug
    {
        public static void Log(string message) => ConsoleOutput.WriteLogLine(message);
        public static void LogError(string message) => ConsoleOutput.WriteLine(message, ConsoleColor.Red, isError: true);
    }
#endif
}
