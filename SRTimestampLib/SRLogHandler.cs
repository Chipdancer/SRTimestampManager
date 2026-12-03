namespace SRTimestampLib
{
    /// <summary>
    /// Abstracts logging. Matches with SRQuestDownloader
    /// </summary>
    public interface ISRLogHandler
    {
        public void DebugLog(string message);
        public void ErrorLog(string message);
    }

    public interface ISRWarningLogHandler
    {
        public void WarningLog(string message);
    }

    public interface ISRProgressLogHandler
    {
        public void ProgressLog(string message, int line);
        public void RecordProgressLog(string message);
        public void CompleteProgressLog();
    }
    
    public class SRLogHandler : ISRLogHandler, ISRWarningLogHandler, ISRProgressLogHandler
    {
        public bool Verbose { get; set; } = true;

        public void DebugLog(string message)
        {
            if (!Verbose)
            {
                return;
            }

#if UNITY_2021_3_OR_NEWER
            Debug.Log(message);
#else
            if (_progressStartRow >= 0)
            {
                RecordProgressLog(message, ConsoleOutput.GetLogColor(message));
            }
            else
            {
                ConsoleOutput.WriteLogLine(message);
            }
#endif
        }

        public void ErrorLog(string message)
        {
#if UNITY_2021_3_OR_NEWER
            Debug.LogError(message);
#else
            if (_progressStartRow >= 0)
            {
                RecordProgressLog($"ERROR: {message}", ConsoleColor.Red);
            }
            else
            {
                ConsoleOutput.WriteLine(message, ConsoleColor.Red, isError: true);
            }
#endif
        }

        public void WarningLog(string message)
        {
#if UNITY_2021_3_OR_NEWER
            Debug.LogWarning(message);
#else
            string warningMessage = $"WARNING: {message}";
            if (_progressStartRow >= 0)
            {
                RecordProgressLog(warningMessage, ConsoleColor.Yellow);
            }
            else
            {
                ConsoleOutput.WriteLine(warningMessage, ConsoleColor.Yellow);
            }
#endif
        }

        private readonly string[] _progressLines = new string[2];
        private int _progressStartRow = -1;

        public void ProgressLog(string message, int line)
        {
#if UNITY_2021_3_OR_NEWER
            Debug.Log(message);
#else
            if (Console.IsOutputRedirected)
            {
                Console.WriteLine(message);
                return;
            }

            if (line < 0 || line >= _progressLines.Length)
            {
                throw new ArgumentOutOfRangeException(nameof(line));
            }

            if (_progressStartRow < 0)
            {
                Console.WriteLine();
                Console.WriteLine();
                _progressStartRow = Console.CursorTop - 2;
            }

            string displayMessage = FitProgressLine(message);
            int lineWidth = GetProgressLineWidth();
            Console.SetCursorPosition(0, _progressStartRow + line);
            ConsoleOutput.Write(displayMessage.PadRight(lineWidth), line == 0 ? ConsoleColor.Cyan : ConsoleColor.Gray);
            _progressLines[line] = displayMessage;
            Console.SetCursorPosition(0, _progressStartRow + 2);
#endif
        }

        public void RecordProgressLog(string message)
        {
#if UNITY_2021_3_OR_NEWER
            Debug.Log(message);
#else
            if (Console.IsOutputRedirected || _progressStartRow < 0)
            {
                ConsoleOutput.WriteLogLine(message);
                return;
            }

            RecordProgressLog(message, ConsoleOutput.GetLogColor(message));
#endif
        }

#if !UNITY_2021_3_OR_NEWER
        private void RecordProgressLog(string message, ConsoleColor color)
        {
            Console.SetCursorPosition(0, _progressStartRow);
            int lineWidth = GetProgressLineWidth();
            for (int offset = 0; offset < message.Length || offset == 0; offset += lineWidth)
            {
                int length = Math.Min(lineWidth, message.Length - offset);
                string chunk = length > 0 ? message.Substring(offset, length) : "";
                ConsoleOutput.WriteLine(chunk.PadRight(lineWidth), color);
            }
            ConsoleOutput.WriteLine(_progressLines[0].PadRight(lineWidth), ConsoleColor.Cyan);
            ConsoleOutput.WriteLine(_progressLines[1].PadRight(lineWidth), ConsoleColor.Gray);
            _progressStartRow = Console.CursorTop - 2;
            Console.SetCursorPosition(0, _progressStartRow + 2);
        }
#endif

        public void CompleteProgressLog()
        {
#if !UNITY_2021_3_OR_NEWER
            if (_progressStartRow >= 0)
            {
                int nextRow = string.IsNullOrEmpty(_progressLines[1]) ? 1 : 2;
                Console.SetCursorPosition(0, _progressStartRow + nextRow);
                _progressStartRow = -1;
                Array.Clear(_progressLines, 0, _progressLines.Length);
            }
#endif
        }

#if !UNITY_2021_3_OR_NEWER
        private static string FitProgressLine(string message)
        {
            int maxLength = GetProgressLineWidth();
            return message.Length <= maxLength ? message : message.Substring(0, maxLength);
        }

        private static int GetProgressLineWidth() => Math.Max(1, Console.WindowWidth - 1);
#endif
    }
}
