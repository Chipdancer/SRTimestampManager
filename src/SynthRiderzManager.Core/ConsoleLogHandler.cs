using System.Globalization;
using System.Text;
using System.Threading;

namespace SynthRiderzManager.Core
{
    /// <summary>
    /// Abstracts logging. Matches with SRQuestDownloader
    /// </summary>
    public interface ILogHandler
    {
        public void DebugLog(string message);
        public void ErrorLog(string message);
    }

    public interface IWarningLogHandler
    {
        public void WarningLog(string message);
    }

    /// <summary>
    /// Writes messages that should remain visible when verbose output is disabled.
    /// </summary>
    public interface IInfoLogHandler
    {
        public void InfoLog(string message);
    }

    /// <summary>
    /// Writes non-verbose rows that alternate between the normal and dark shades.
    /// </summary>
    public interface IInfoRowLogHandler
    {
        public void InfoRowLog(
            string message,
            RowColorAlternator alternator,
            ConsoleColor baseColor = ConsoleOutput.BodyColor);
    }

    public interface IProgressLogHandler
    {
        public void ProgressLog(string message, int line);
        public void RecordProgressLog(string message);
        public void CompleteProgressLog();
    }

    /// <summary>
    /// Reports whether progress is written as append-only rows. In that mode the
    /// phase row is already permanent, so a later phase change must not record it again.
    /// </summary>
    public interface IAppendOnlyProgressLogHandler
    {
        public bool AppendsProgressLines { get; }
    }

    /// <summary>
    /// A progress row split into labelled and plain runs so headers can be coloured
    /// without colouring their values.
    /// </summary>
    public readonly record struct ProgressSegment(string Text, ConsoleColor Color);

    public interface IProgressSegmentLogHandler
    {
        public void ProgressLog(IReadOnlyList<ProgressSegment> segments, int line);
    }

    /// <summary>
    /// Writes one-line-per-item rows with alternating console shades. Implemented by the
    /// console logger so rows keep their alternation even while a progress block is active.
    /// </summary>
    public interface IRowLogHandler
    {
        public void RowLog(
            string message,
            RowColorAlternator alternator,
            ConsoleColor baseColor = ConsoleOutput.BodyColor);
    }

#if !UNITY_2021_3_OR_NEWER
    internal interface IConsoleProgressTarget
    {
        bool IsOutputRedirected { get; }
        int WindowWidth { get; }
        int BufferHeight { get; }
        int CursorTop { get; }
        void WriteLine();
        void WriteLine(string message);
        void SetCursorPosition(int left, int top);
        void Write(string message, ConsoleColor color);
    }

    internal sealed class SystemConsoleProgressTarget : IConsoleProgressTarget
    {
        public bool IsOutputRedirected => Console.IsOutputRedirected;
        public int WindowWidth => Console.WindowWidth;
        public int BufferHeight => Console.BufferHeight;
        public int CursorTop => Console.CursorTop;
        public void WriteLine() => Console.WriteLine();
        public void WriteLine(string message) => Console.WriteLine(message);
        public void SetCursorPosition(int left, int top) => Console.SetCursorPosition(left, top);
        public void Write(string message, ConsoleColor color) => ConsoleOutput.Write(message, color);
    }
#endif

    public class ConsoleLogHandler : ILogHandler, IWarningLogHandler, IInfoLogHandler,
        IInfoRowLogHandler, IProgressLogHandler, IProgressSegmentLogHandler, IRowLogHandler,
        IAppendOnlyProgressLogHandler
    {
        private static readonly object ConsoleLock = new();

#if !UNITY_2021_3_OR_NEWER
        private readonly IConsoleProgressTarget _console;

        public ConsoleLogHandler() : this(new SystemConsoleProgressTarget())
        {
        }

        internal ConsoleLogHandler(IConsoleProgressTarget console)
        {
            _console = console;
        }
#endif

        private static readonly AsyncLocal<bool> DebugModeState = new();

        // Debug runs append every progress update as a new line so redirected console
        // captures and terminal scrollback keep the complete sequence.
        public static bool DebugMode
        {
            get => DebugModeState.Value;
            set => DebugModeState.Value = value;
        }

        public bool AppendsProgressLines => DebugMode;

        private bool _verbose;
        public bool Verbose
        {
            get => DebugMode || _verbose;
            set => _verbose = value;
        }

        public void DebugLog(string message)
        {
            if (!Verbose || string.IsNullOrEmpty(message))
            {
                return;
            }

            string text = FormatLevel(DebugMode ? "DEBUG" : "INFO", message);
#if UNITY_2021_3_OR_NEWER
            Debug.Log(text);
#else
            if (DebugMode)
            {
                WriteDebugLog(text, ConsoleOutput.GetLogColor(text));
                return;
            }

            lock (ConsoleLock)
            {
                if (_progressStartRow >= 0)
                {
                    RecordProgressLog(text, ConsoleOutput.GetLogColor(text));
                }
                else
                {
                    ConsoleOutput.WriteLogLine(text);
                }
            }
#endif
        }

        public void InfoLog(string message)
        {
            string text = FormatLevel("INFO", message);
#if UNITY_2021_3_OR_NEWER
            Debug.Log(text);
#else
            if (DebugMode)
            {
                WriteDebugLog(text, ConsoleOutput.GetLogColor(text));
                return;
            }

            lock (ConsoleLock)
            {
                if (_progressStartRow >= 0)
                {
                    RecordProgressLog(text, ConsoleOutput.GetLogColor(text));
                }
                else
                {
                    ConsoleOutput.WriteLogLine(text);
                }
            }
#endif
        }

        private string FormatLevel(string level, string message) =>
            Verbose ? $"[{level}] {message}" : message;

        private string FormatProgressLevel(string message, int line)
        {
            if (!Verbose || string.IsNullOrEmpty(message))
            {
                return message ?? string.Empty;
            }

            string level = DebugMode && line == 1 ? "DEBUG" : "INFO";
            return $"[{level}] {message}";
        }

        public void InfoRowLog(
            string message,
            RowColorAlternator alternator,
            ConsoleColor baseColor = ConsoleOutput.BodyColor)
        {
            string text = FormatLevel("INFO", message);
#if UNITY_2021_3_OR_NEWER
            Debug.Log(text);
#else
            if (DebugMode)
            {
                WriteAppendOnlyRaw(text, alternator.Next(baseColor));
                return;
            }

            lock (ConsoleLock)
            {
                ConsoleColor color = alternator.Next(baseColor);
                if (_progressStartRow >= 0)
                {
                    RecordProgressLog(text, color);
                }
                else
                {
                    ConsoleOutput.WriteLine(text, color);
                }
            }
#endif
        }

        public void RowLog(
            string message,
            RowColorAlternator alternator,
            ConsoleColor baseColor = ConsoleOutput.BodyColor)
        {
            if (!Verbose)
            {
                return;
            }

            string text = FormatLevel("INFO", message);
#if UNITY_2021_3_OR_NEWER
            Debug.Log(text);
#else
            if (DebugMode)
            {
                WriteAppendOnlyRaw(text, alternator.Next(baseColor));
                return;
            }

            lock (ConsoleLock)
            {
                ConsoleColor color = alternator.Next(baseColor);
                if (_progressStartRow >= 0)
                {
                    RecordProgressLog(text, color);
                }
                else
                {
                    ConsoleOutput.WriteLine(text, color);
                }
            }
#endif
        }

        public void ErrorLog(string message)
        {
            string text = FormatLevel("ERROR", message);
#if UNITY_2021_3_OR_NEWER
            Debug.LogError(text);
#else
            if (DebugMode)
            {
                WriteDebugLog(text, ConsoleOutput.ErrorColor);
                return;
            }

            lock (ConsoleLock)
            {
                if (_progressStartRow >= 0)
                {
                    RecordProgressLog(Verbose ? text : $"ERROR: {message}", ConsoleOutput.ErrorColor);
                }
                else
                {
                    ConsoleOutput.WriteErrorLine(text);
                }
            }
#endif
        }

        public void WarningLog(string message)
        {
            string warningMessage = Verbose
                ? FormatLevel("WARN", message)
                : $"WARNING: {message}";
#if UNITY_2021_3_OR_NEWER
            Debug.LogWarning(warningMessage);
#else
            if (DebugMode)
            {
                WriteDebugLog(warningMessage, ConsoleOutput.WarningColor);
                return;
            }

            lock (ConsoleLock)
            {
                if (_progressStartRow >= 0)
                {
                    RecordProgressLog(warningMessage, ConsoleOutput.WarningColor);
                }
                else
                {
                    ConsoleOutput.WriteWarning(warningMessage);
                }
            }
#endif
        }

        private readonly string[] _progressLines = new string[3];
        private int _progressStartRow = -1;

#if !UNITY_2021_3_OR_NEWER
        private readonly RowColorAlternator _appendOnlyColors = new();

        private void WriteDebugLog(string message, ConsoleColor color)
        {
            FileLogWriter.WriteLine(message);
            using (FileLogWriter.Suppress())
            {
                WriteAppendOnly(message, color);
            }
        }

        private void WriteAppendOnly(string message, ConsoleColor color) =>
            WriteAppendOnlyRaw(message, _appendOnlyColors.Next(color));

        private void WriteAppendOnlyRaw(string message, ConsoleColor color)
        {
            lock (ConsoleLock)
            {
                _console.Write(message, color);
                _console.WriteLine();
            }
        }

        private void WriteAppendOnly(IReadOnlyList<ProgressSegment> segments)
        {
            lock (ConsoleLock)
            {
                foreach (ProgressSegment segment in segments)
                {
                    _console.Write(segment.Text, segment.Color);
                }
                _console.WriteLine();
            }
        }
#endif

        public void ProgressLog(string message, int line)
        {
#if UNITY_2021_3_OR_NEWER
            Debug.Log(message);
#else
            string text = FormatProgressLevel(message, line);
            if (DebugMode)
            {
                if (!string.IsNullOrEmpty(message))
                {
                    WriteDebugLog(text, ConsoleOutput.GetLogColor(text));
                }
                return;
            }

            if (line < 0 || line >= _progressLines.Length)
            {
                throw new ArgumentOutOfRangeException(nameof(line));
            }

            if (!string.IsNullOrEmpty(message))
            {
                FileLogWriter.WriteLine(text);
            }

            using (FileLogWriter.Suppress())
            {
                lock (ConsoleLock)
                {
                    if (_console.IsOutputRedirected)
                    {
                        _progressLines[line] = text;
                        return;
                    }

                    EnsureProgressBlockStarted();

                    int lineWidth = GetProgressLineWidth();
                    string displayMessage = FitProgressLine(text, lineWidth);
                    ConsoleColor color = GetProgressLineColor(text, line);
                    SetCursorPositionSafe(_progressStartRow + line);
                    _console.Write(PadProgressLine(displayMessage, lineWidth), color);
                    _progressLines[line] = displayMessage;
                    SetCursorPositionSafe(_progressStartRow + GetProgressHeight());
                }
            }
#endif
        }

        public void ProgressLog(IReadOnlyList<ProgressSegment> segments, int line)
        {
#if UNITY_2021_3_OR_NEWER
            Debug.Log(string.Concat(segments.Select(segment => segment.Text)));
#else
            string plain = string.Concat(segments.Select(segment => segment.Text));
            IReadOnlyList<ProgressSegment> outputSegments = segments;
            if (Verbose && !string.IsNullOrEmpty(plain))
            {
                var prefixed = new List<ProgressSegment>
                {
                    new("[INFO] ", ConsoleOutput.InfoColor),
                };
                prefixed.AddRange(segments);
                outputSegments = prefixed;
                plain = $"[INFO] {plain}";
            }

            if (DebugMode)
            {
                if (!string.IsNullOrEmpty(plain))
                {
                    FileLogWriter.WriteLine(plain);
                    using (FileLogWriter.Suppress())
                    {
                        WriteAppendOnly(outputSegments);
                    }
                }
                return;
            }

            if (line < 0 || line >= _progressLines.Length)
            {
                throw new ArgumentOutOfRangeException(nameof(line));
            }

            if (!string.IsNullOrEmpty(plain))
            {
                FileLogWriter.WriteLine(plain);
            }

            using (FileLogWriter.Suppress())
            {
                lock (ConsoleLock)
                {
                    if (_console.IsOutputRedirected)
                    {
                        _progressLines[line] = plain;
                        return;
                    }

                    EnsureProgressBlockStarted();
                    int lineWidth = GetProgressLineWidth();
                    SetCursorPositionSafe(_progressStartRow + line);
                    int remaining = lineWidth;
                    foreach (ProgressSegment segment in outputSegments)
                    {
                        if (remaining <= 0)
                        {
                            break;
                        }

                        string text = TakeStart(segment.Text, remaining);
                        _console.Write(text, segment.Color);
                        remaining -= GetDisplayWidth(text);
                    }
                    if (remaining > 0)
                    {
                        _console.Write(new string(' ', remaining), ConsoleOutput.ProgressDetailColor);
                    }

                    _progressLines[line] = FitProgressLine(plain, lineWidth);
                    SetCursorPositionSafe(_progressStartRow + GetProgressHeight());
                }
            }
#endif
        }

        public void RecordProgressLog(string message)
        {
#if UNITY_2021_3_OR_NEWER
            Debug.Log(message);
#else
            string text = Verbose ? $"[INFO] {message}" : message;
            if (DebugMode)
            {
                WriteDebugLog(text, ConsoleOutput.GetLogColor(text));
                return;
            }

            lock (ConsoleLock)
            {
                if (_console.IsOutputRedirected || _progressStartRow < 0)
                {
                    FileLogWriter.WriteLine(text);
                    using (FileLogWriter.Suppress())
                    {
                        ConsoleOutput.WriteLogLine(text);
                    }
                    return;
                }

                RecordProgressLog(text, ConsoleOutput.GetLogColor(text));
            }
#endif
        }

#if !UNITY_2021_3_OR_NEWER
        // Caller holds ConsoleLock so the rows and the cursor move as one operation.
        private void RecordProgressLog(string message, ConsoleColor color)
        {
            FileLogWriter.WriteLine(message);
            using (FileLogWriter.Suppress())
            {
                SetCursorPositionSafe(_progressStartRow);
                int lineWidth = GetProgressLineWidth();
                foreach (string line in WrapProgressMessage(message, lineWidth))
                {
                    _console.Write(PadProgressLine(line, lineWidth), color);
                    _console.WriteLine();
                }
                int progressHeight = GetProgressHeight();
                for (int i = 0; i < progressHeight; i++)
                {
                    ConsoleColor progressColor = i == 0 && string.IsNullOrEmpty(_progressLines[0])
                        ? ConsoleOutput.ProgressColor
                        : GetProgressLineColor(_progressLines[i] ?? string.Empty, i);
                    _console.Write(PadProgressLine(_progressLines[i] ?? string.Empty, lineWidth), progressColor);
                    _console.WriteLine();
                }
                _progressStartRow = Math.Max(0, _console.CursorTop - progressHeight);
                SetCursorPositionSafe(_progressStartRow + progressHeight);
            }
        }
#endif

        public void CompleteProgressLog()
        {
#if !UNITY_2021_3_OR_NEWER
            using (FileLogWriter.Suppress())
            {
                lock (ConsoleLock)
                {
                    if (DebugMode)
                    {
                        _progressStartRow = -1;
                        Array.Clear(_progressLines, 0, _progressLines.Length);
                        return;
                    }

                    if (_console.IsOutputRedirected)
                    {
                        foreach (string message in _progressLines)
                        {
                            if (!string.IsNullOrEmpty(message))
                            {
                                _console.WriteLine(message);
                            }
                        }
                        Array.Clear(_progressLines, 0, _progressLines.Length);
                        return;
                    }

                    if (_progressStartRow >= 0)
                    {
                        SetCursorPositionSafe(_progressStartRow + GetProgressHeight());
                        _progressStartRow = -1;
                        Array.Clear(_progressLines, 0, _progressLines.Length);
                    }
                }
            }
#endif
        }

#if !UNITY_2021_3_OR_NEWER
        internal static IEnumerable<string> WrapProgressMessage(string? message, int maxWidth)
        {
            message = (message ?? string.Empty).Replace("\r\n", "\n").Replace('\r', '\n');
            var line = new StringBuilder();
            int lineWidth = 0;
            var elements = StringInfo.GetTextElementEnumerator(message);
            while (elements.MoveNext())
            {
                string element = elements.GetTextElement();
                if (element is "\r" or "\n")
                {
                    yield return line.ToString();
                    line.Clear();
                    lineWidth = 0;
                    continue;
                }

                int elementWidth = GetTextElementWidth(element);
                if (lineWidth + elementWidth > maxWidth && line.Length > 0)
                {
                    yield return line.ToString();
                    line.Clear();
                    lineWidth = 0;
                }

                line.Append(element);
                lineWidth += elementWidth;
            }

            if (line.Length > 0 || message.Length == 0 || message.EndsWith('\n') || message.EndsWith('\r'))
            {
                yield return line.ToString();
            }
        }

        internal static string FitProgressLine(string? message, int maxWidth)
        {
            message ??= string.Empty;
            var line = new StringBuilder();
            var elements = StringInfo.GetTextElementEnumerator(message);
            while (elements.MoveNext())
            {
                string element = elements.GetTextElement();
                if (element is "\r" or "\n")
                {
                    break;
                }

                line.Append(element);
            }

            string firstLine = line.ToString();
            if (GetDisplayWidth(firstLine) <= maxWidth)
            {
                return firstLine;
            }

            // Keep the end of the line: completion times, quoted paths, and counters
            // are more useful than the beginning of a long path.
            const string ellipsis = "...";
            if (maxWidth <= ellipsis.Length + 3)
            {
                return TakeStart(firstLine, maxWidth);
            }

            int available = maxWidth - ellipsis.Length;
            int suffixWidth = Math.Max(1, available * 3 / 5);
            int prefixWidth = available - suffixWidth;
            return TakeStart(firstLine, prefixWidth) + ellipsis + TakeEnd(firstLine, suffixWidth);
        }

        private static string TakeStart(string text, int maxWidth)
        {
            var line = new StringBuilder();
            int width = 0;
            var elements = StringInfo.GetTextElementEnumerator(text);
            while (elements.MoveNext())
            {
                string element = elements.GetTextElement();
                int elementWidth = GetTextElementWidth(element);
                if (width + elementWidth > maxWidth)
                {
                    break;
                }

                line.Append(element);
                width += elementWidth;
            }

            return line.ToString();
        }

        private static string TakeEnd(string text, int maxWidth)
        {
            var elements = new List<string>();
            var enumerator = StringInfo.GetTextElementEnumerator(text);
            while (enumerator.MoveNext())
            {
                elements.Add(enumerator.GetTextElement());
            }

            int width = 0;
            int start = elements.Count;
            for (int i = elements.Count - 1; i >= 0; i--)
            {
                int elementWidth = GetTextElementWidth(elements[i]);
                if (width + elementWidth > maxWidth)
                {
                    break;
                }

                width += elementWidth;
                start = i;
            }

            var line = new StringBuilder();
            for (int i = start; i < elements.Count; i++)
            {
                line.Append(elements[i]);
            }

            return line.ToString();
        }

        internal static string PadProgressLine(string? message, int width)
        {
            message ??= string.Empty;
            return message + new string(' ', Math.Max(0, width - GetDisplayWidth(message)));
        }

        internal static int GetDisplayWidth(string? message)
        {
            int width = 0;
            var elements = StringInfo.GetTextElementEnumerator(message ?? string.Empty);
            while (elements.MoveNext())
            {
                width += GetTextElementWidth(elements.GetTextElement());
            }

            return width;
        }

        private static int GetTextElementWidth(string textElement)
        {
            int width = 0;
            foreach (var rune in textElement.EnumerateRunes())
            {
                int value = rune.Value;
                if (value is >= 0x1100 and <= 0x115F or
                    >= 0x2329 and <= 0x232A or
                    >= 0x2E80 and <= 0xA4CF or
                    >= 0xAC00 and <= 0xD7A3 or
                    >= 0xF900 and <= 0xFAFF or
                    >= 0xFE10 and <= 0xFE19 or
                    >= 0xFE30 and <= 0xFE6F or
                    >= 0xFF00 and <= 0xFF60 or
                    >= 0xFFE0 and <= 0xFFE6 or
                    >= 0x1F300 and <= 0x1FAFF or
                    >= 0x20000 and <= 0x3FFFD)
                {
                    width += 2;
                }
                else if (Rune.GetUnicodeCategory(rune) is not
                    (UnicodeCategory.NonSpacingMark or
                    UnicodeCategory.EnclosingMark or
                    UnicodeCategory.Format))
                {
                    width++;
                }
            }

            return width;
        }

        private static ConsoleColor GetProgressLineColor(string message, int line)
        {
            if (line == 0)
            {
                return ConsoleOutput.GetLogColor(message);
            }

            string text = message.TrimStart();
            return text.StartsWith("Pub:", StringComparison.OrdinalIgnoreCase) ||
                text.StartsWith("Removed:", StringComparison.OrdinalIgnoreCase)
                ? ConsoleOutput.InfoColor
                : ConsoleOutput.ProgressDetailColor;
        }

        // Windows can scroll or resize the console between progress writes, leaving the
        // cached row beyond the buffer. Never let a cursor move crash the command.
        private void SetCursorPositionSafe(int top)
        {
            try
            {
                top = Math.Clamp(top, 0, Math.Max(0, _console.BufferHeight - 1));
                _console.SetCursorPosition(0, top);
            }
            catch (ArgumentOutOfRangeException)
            {
            }
            catch (System.IO.IOException)
            {
            }
        }

        private void EnsureProgressBlockStarted()
        {
            if (_progressStartRow >= 0)
            {
                return;
            }

            for (int i = 0; i < _progressLines.Length; i++)
            {
                _console.WriteLine();
            }
            _progressStartRow = Math.Max(0, _console.CursorTop - _progressLines.Length);
        }

        private int GetProgressHeight()
        {
            for (int i = _progressLines.Length - 1; i >= 0; i--)
            {
                if (!string.IsNullOrEmpty(_progressLines[i]))
                {
                    return i + 1;
                }
            }

            return 1;
        }

        private int GetProgressLineWidth() => Math.Max(1, _console.WindowWidth - 2);
#endif
    }
}
