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
    /// Creates an independent progress block so nested reporters can render below
    /// their parent instead of sharing one set of rows.
    /// </summary>
    public interface INestedProgressLogHandler
    {
        public IProgressLogHandler BeginProgressBlock();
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
        IAppendOnlyProgressLogHandler, INestedProgressLogHandler
    {
        private static readonly object ConsoleLock = new();

#if !UNITY_2021_3_OR_NEWER
        private readonly IConsoleProgressTarget _console;
        private readonly bool _cursorRendering;

        public ConsoleLogHandler() : this(new SystemConsoleProgressTarget())
        {
        }

        internal ConsoleLogHandler(IConsoleProgressTarget console)
            : this(console, console is not SystemConsoleProgressTarget)
        {
        }

        internal ConsoleLogHandler(IConsoleProgressTarget console, bool cursorRendering)
        {
            _console = console;
            // Cursor tracking is not reliable through every host (PowerShell pipelines,
            // PTYs, and some Windows terminals), so real consoles use append-only rows.
            _cursorRendering = cursorRendering;
        }
#endif

        private static readonly AsyncLocal<bool> DebugModeState = new();
        private static readonly AsyncLocal<bool> VerboseModeState = new();

        // Debug runs append every progress update as a new line so redirected console
        // captures and terminal scrollback keep the complete sequence.
        public static bool DebugMode
        {
            get => DebugModeState.Value;
            set => DebugModeState.Value = value;
        }

        // Program applies --verbose globally so every command's logger sees it, even
        // when the command's own option parser does not know the flag.
        public static bool VerboseMode
        {
            get => VerboseModeState.Value;
            set => VerboseModeState.Value = value;
        }

        public bool AppendsProgressLines => DebugMode;

        private bool _verbose;
        public bool Verbose
        {
            get => DebugMode || VerboseMode || _verbose;
            set => _verbose = value;
        }

        public void DebugLog(string message)
        {
            if (!Verbose || string.IsNullOrEmpty(message))
            {
                return;
            }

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
                if (_progressBlocks.Count > 0)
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
            string text = message;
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
                if (_progressBlocks.Count > 0)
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
            !Verbose ||
            message.StartsWith("[WARN] ", StringComparison.OrdinalIgnoreCase) ||
            message.StartsWith("[ERROR] ", StringComparison.OrdinalIgnoreCase) ||
            message.StartsWith("[INFO] ", StringComparison.OrdinalIgnoreCase) ||
            message.StartsWith("[DEBUG] ", StringComparison.OrdinalIgnoreCase)
                ? message
                : $"[{level}] {message}";

        private string FormatProgressLevel(string message, int line)
        {
            if (!Verbose || string.IsNullOrEmpty(message))
            {
                return message ?? string.Empty;
            }

            if (message.StartsWith("[WARN] ", StringComparison.OrdinalIgnoreCase) ||
                message.StartsWith("[ERROR] ", StringComparison.OrdinalIgnoreCase) ||
                message.StartsWith("[INFO] ", StringComparison.OrdinalIgnoreCase) ||
                message.StartsWith("[DEBUG] ", StringComparison.OrdinalIgnoreCase))
            {
                return message;
            }

            return $"[INFO] {message}";
        }

        public void InfoRowLog(
            string message,
            RowColorAlternator alternator,
            ConsoleColor baseColor = ConsoleOutput.BodyColor)
        {
            string text = message;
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
                if (_progressBlocks.Count > 0)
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
                if (_progressBlocks.Count > 0)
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
            string text = message.StartsWith("[ERROR] ", StringComparison.OrdinalIgnoreCase)
                ? message
                : $"[ERROR] {message}";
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
                if (_progressBlocks.Count > 0)
                {
                    RecordProgressLog(
                        text,
                        _errorRowColors.Next(ConsoleOutput.ErrorColor),
                        clearStatus: true);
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
            string warningMessage = message.StartsWith("[WARN] ", StringComparison.OrdinalIgnoreCase)
                ? message
                : $"[WARN] {message}";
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
                if (_progressBlocks.Count > 0)
                {
                    RecordProgressLog(
                        warningMessage,
                        _warningRowColors.Next(ConsoleOutput.WarningColor),
                        clearStatus: true);
                }
                else
                {
                    ConsoleOutput.WriteWarning(warningMessage);
                }
            }
#endif
        }

#if !UNITY_2021_3_OR_NEWER
        private readonly RowColorAlternator _appendOnlyColors = new();
        private readonly RowColorAlternator _infoRowColors = new();
        private readonly RowColorAlternator _warningRowColors = new();
        private readonly RowColorAlternator _errorRowColors = new();

        private void WriteDebugLog(string message, ConsoleColor color)
        {
            FileLogWriter.WriteLine(message);
            using (FileLogWriter.Suppress())
            {
                WriteAppendOnly(message, color);
            }
        }

        private void WriteAppendOnly(string message, ConsoleColor color)
        {
            IReadOnlyList<ProgressSegment> segments = ConsoleOutput.GetLogLineSegments(message);
            if (segments.Count == 1)
            {
                WriteAppendOnlyRaw(message, _appendOnlyColors.Next(color));
                return;
            }

            WriteAppendOnly(segments);
        }

        private void WriteAppendOnlyRaw(string message, ConsoleColor color)
        {
            lock (ConsoleLock)
            {
                _console.Write(message, color);
                _console.WriteLine();
            }
        }

        private void WriteAppendOnlyLine(string message, ConsoleColor color)
        {
            IReadOnlyList<ProgressSegment> segments = ConsoleOutput.GetLogLineSegments(message);
            if (segments.Count == 1)
            {
                _console.Write(message, color);
                _console.WriteLine();
                return;
            }

            foreach (ProgressSegment segment in segments)
            {
                _console.Write(segment.Text, segment.Color);
            }
            _console.WriteLine();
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

#if !UNITY_2021_3_OR_NEWER
        private sealed class ProgressBlock
        {
            public readonly List<string> Lines = new();
            public readonly List<IReadOnlyList<ProgressSegment>?> SegmentLines = new();
            public readonly List<PendingRow> PendingRows = new();

            public readonly record struct PendingRow(string Text, ConsoleColor Color);

            public int Height
            {
                get
                {
                    for (int i = Lines.Count - 1; i >= 0; i--)
                    {
                        if (!string.IsNullOrEmpty(Lines[i]) || SegmentLines[i] != null)
                        {
                            return i + 1;
                        }
                    }

                    return 1;
                }
            }

            public void SetLine(
                int line,
                string? text,
                IReadOnlyList<ProgressSegment>? segments)
            {
                while (Lines.Count <= line)
                {
                    Lines.Add(string.Empty);
                    SegmentLines.Add(null);
                }

                Lines[line] = text ?? string.Empty;
                SegmentLines[line] = segments;
            }
        }

        private sealed class ProgressScope : IProgressLogHandler, IProgressSegmentLogHandler
        {
            private readonly ConsoleLogHandler _owner;
            private readonly ProgressBlock _block;
            private bool _completed;

            public ProgressScope(ConsoleLogHandler owner, ProgressBlock block)
            {
                _owner = owner;
                _block = block;
            }

            public void ProgressLog(string message, int line) =>
                _owner.ProgressLog(_block, message, line);

            public void RecordProgressLog(string message) =>
                _owner.RecordProgressLog(message);

            public void CompleteProgressLog()
            {
                if (_completed)
                {
                    return;
                }

                _completed = true;
                _owner.CompleteProgressBlock(_block);
            }

            public void ProgressLog(IReadOnlyList<ProgressSegment> segments, int line) =>
                _owner.ProgressLog(_block, segments, line);
        }

        private readonly List<ProgressBlock> _progressBlocks = new();
        private int _progressStartRow = -1;
        private int _progressHeight;
#endif

        public IProgressLogHandler BeginProgressBlock()
        {
#if UNITY_2021_3_OR_NEWER
            return this;
#else
            var block = new ProgressBlock();
            lock (ConsoleLock)
            {
                _progressBlocks.Add(block);
            }

            return new ProgressScope(this, block);
#endif
        }

        public void ProgressLog(string message, int line)
        {
#if UNITY_2021_3_OR_NEWER
            Debug.Log(message);
#else
            string text = line == 1 ? FormatProgressLevel(message, line) : message;
            if (DebugMode)
            {
                if (!string.IsNullOrEmpty(message))
                {
                    WriteDebugLog(text, GetProgressLineColor(text, line));
                }
                return;
            }

            if (line < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(line));
            }

            lock (ConsoleLock)
            {
                ProgressBlock block = EnsureImplicitBlock();
                block.SetLine(line, text, null);
                if (CanRenderProgress)
                {
                    RenderProgressRegion();
                }
            }
#endif
        }

#if !UNITY_2021_3_OR_NEWER
        private void ProgressLog(ProgressBlock block, string message, int line)
        {
            string text = line == 1 ? FormatProgressLevel(message, line) : message;
            if (DebugMode)
            {
                if (!string.IsNullOrEmpty(message))
                {
                    WriteDebugLog(text, GetProgressLineColor(text, line));
                }
                return;
            }

            if (line < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(line));
            }

            lock (ConsoleLock)
            {
                block.SetLine(line, text, null);
                if (CanRenderProgress)
                {
                    RenderProgressRegion();
                }
            }
        }
#endif

        public void ProgressLog(IReadOnlyList<ProgressSegment> segments, int line)
        {
#if UNITY_2021_3_OR_NEWER
            Debug.Log(string.Concat(segments.Select(segment => segment.Text)));
#else
            string plain = string.Concat(segments.Select(segment => segment.Text));
            if (DebugMode)
            {
                if (!string.IsNullOrEmpty(plain))
                {
                    FileLogWriter.WriteLine(plain);
                    using (FileLogWriter.Suppress())
                    {
                        WriteAppendOnly(segments);
                    }
                }
                return;
            }

            if (line < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(line));
            }

            lock (ConsoleLock)
            {
                ProgressBlock block = EnsureImplicitBlock();
                block.SetLine(line, plain, segments);
                if (CanRenderProgress)
                {
                    RenderProgressRegion();
                }
            }
#endif
        }

#if !UNITY_2021_3_OR_NEWER
        private void ProgressLog(
            ProgressBlock block,
            IReadOnlyList<ProgressSegment> segments,
            int line)
        {
            string plain = string.Concat(segments.Select(segment => segment.Text));
            if (DebugMode)
            {
                if (!string.IsNullOrEmpty(plain))
                {
                    FileLogWriter.WriteLine(plain);
                    using (FileLogWriter.Suppress())
                    {
                        WriteAppendOnly(segments);
                    }
                }
                return;
            }

            if (line < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(line));
            }

            lock (ConsoleLock)
            {
                block.SetLine(line, plain, segments);
                if (CanRenderProgress)
                {
                    RenderProgressRegion();
                }
            }
        }
#endif

        public void RecordProgressLog(string message)
        {
#if UNITY_2021_3_OR_NEWER
            Debug.Log(message);
#else
            string text = message;
            if (DebugMode)
            {
                WriteDebugLog(text, ConsoleOutput.GetLogColor(text));
                return;
            }

            lock (ConsoleLock)
            {
                if (_console.IsOutputRedirected || _progressBlocks.Count == 0)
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
        private void RecordProgressLog(string message, ConsoleColor color, bool clearStatus = false)
        {
            FileLogWriter.WriteLine(message);
            using (FileLogWriter.Suppress())
            {
                if (!_cursorRendering &&
                    !_console.IsOutputRedirected &&
                    _progressBlocks.Count > 0)
                {
                    _progressBlocks[^1].PendingRows.Add(
                        new ProgressBlock.PendingRow(message, color));
                    return;
                }

                int lineWidth = GetProgressLineWidth();
                if (_progressStartRow < 0 || _progressBlocks.Count == 0)
                {
                    foreach (string line in WrapProgressMessage(message, lineWidth))
                    {
                        _console.Write(line, color);
                        _console.WriteLine();
                    }
                    return;
                }

                if (clearStatus)
                {
                    // Drop the live status instead of flushing it above a warning or
                    // error. The next ProgressLog redraws the status below the event;
                    // this avoids duplicate status rows and stale blank rows when the
                    // warning wraps across several console lines.
                    ClearProgressRows(
                        _progressStartRow,
                        _progressStartRow + _progressHeight,
                        lineWidth);
                    SetCursorPositionSafe(_progressStartRow);
                    _progressStartRow = -1;
                    _progressHeight = 0;
                    foreach (string line in WrapProgressMessage(message, lineWidth))
                    {
                        _console.Write(line, color);
                        _console.WriteLine();
                    }
                    return;
                }

                int start = _progressStartRow;
                int oldHeight = _progressHeight;
                SetCursorPositionSafe(start);
                int flushed = 0;
                foreach (string line in WrapProgressMessage(message, lineWidth))
                {
                    _console.Write(PadProgressLine(line, lineWidth), color);
                    _console.WriteLine();
                    flushed++;
                }

                _progressStartRow = start + flushed;
                RenderProgressRegion(start, oldHeight);
            }
        }
#endif

        public void CompleteProgressLog()
        {
#if !UNITY_2021_3_OR_NEWER
            lock (ConsoleLock)
            {
                if (_progressBlocks.Count > 0)
                {
                    CompleteProgressBlock(_progressBlocks[^1]);
                }
            }
#endif
        }

#if !UNITY_2021_3_OR_NEWER
        private void CompleteProgressBlock(ProgressBlock block)
        {
            lock (ConsoleLock)
                using (FileLogWriter.Suppress())
                {
                    int index = _progressBlocks.IndexOf(block);
                    if (index < 0)
                    {
                        return;
                    }

                    if (DebugMode)
                    {
                        _progressBlocks.RemoveAt(index);
                        if (_progressBlocks.Count == 0)
                        {
                            _progressStartRow = -1;
                            _progressHeight = 0;
                        }
                        return;
                    }

                    if (_console.IsOutputRedirected)
                    {
                        foreach (string line in block.Lines)
                        {
                            if (!string.IsNullOrEmpty(line))
                            {
                                _console.WriteLine(line);
                            }
                        }

                        _progressBlocks.RemoveAt(index);
                        return;
                    }

                    if (!_cursorRendering)
                    {
                        for (int i = 0; i < block.Lines.Count; i++)
                        {
                            string line = block.Lines[i];
                            if (string.IsNullOrEmpty(line) && block.SegmentLines[i] == null)
                            {
                                continue;
                            }

                            if (block.SegmentLines[i] is { } segments)
                            {
                                WriteAppendOnly(segments);
                                continue;
                            }

                            WriteAppendOnlyLine(line, GetProgressLineColor(line, i));
                        }

                        foreach (ProgressBlock.PendingRow row in block.PendingRows)
                        {
                            WriteAppendOnly(row.Text, row.Color);
                        }

                        _progressBlocks.RemoveAt(index);
                        return;
                    }

                    if (_progressStartRow < 0)
                    {
                        _progressBlocks.RemoveAt(index);
                        return;
                    }

                    int start = _progressStartRow;
                    int oldHeight = _progressHeight;
                    int lineWidth = GetProgressLineWidth();
                    int flushed = 0;
                    SetCursorPositionSafe(start);
                    for (int i = 0; i < block.Lines.Count; i++)
                    {
                        if (string.IsNullOrEmpty(block.Lines[i]) && block.SegmentLines[i] == null)
                        {
                            continue;
                        }

                        WriteProgressLine(block, i, lineWidth);
                        _console.WriteLine();
                        flushed++;
                    }

                    _progressBlocks.RemoveAt(index);
                    if (_progressBlocks.Count == 0)
                    {
                        ClearProgressRows(start + flushed, start + oldHeight, lineWidth);
                        _progressStartRow = -1;
                        _progressHeight = 0;
                        SetCursorPositionSafe(start + flushed);
                        return;
                    }

                    _progressStartRow = start + flushed;
                    RenderProgressRegion(start, oldHeight);
                }
        }

        private ProgressBlock EnsureImplicitBlock()
        {
            if (_progressBlocks.Count == 0)
            {
                _progressBlocks.Add(new ProgressBlock());
            }

            return _progressBlocks[^1];
        }

        private void RenderProgressRegion() =>
            RenderProgressRegion(_progressStartRow, _progressHeight);

        private void RenderProgressRegion(int oldStart, int oldHeight)
        {
            if (!CanRenderProgress)
            {
                return;
            }

            if (_progressBlocks.Count == 0)
            {
                if (oldStart >= 0)
                {
                    ClearProgressRows(
                        oldStart,
                        oldStart + oldHeight,
                        GetProgressLineWidth());
                }

                _progressStartRow = -1;
                _progressHeight = 0;
                return;
            }

            int totalHeight = GetProgressHeight();
            if (_progressStartRow < 0)
            {
                for (int i = 0; i < totalHeight; i++)
                {
                    _console.WriteLine();
                }

                _progressStartRow = Math.Max(0, _console.CursorTop - totalHeight);
                oldStart = _progressStartRow;
                oldHeight = 0;
            }

            int lineWidth = GetProgressLineWidth();
            int oldBottom = oldStart + oldHeight;
            int newBottom = _progressStartRow + totalHeight;
            if (newBottom > oldBottom)
            {
                SetCursorPositionSafe(oldBottom);
                for (int extendRow = oldBottom; extendRow < newBottom; extendRow++)
                {
                    _console.WriteLine();
                }
            }

            int row = _progressStartRow;
            foreach (ProgressBlock block in _progressBlocks)
            {
                int height = block.Height;
                for (int i = 0; i < height; i++)
                {
                    SetCursorPositionSafe(row + i);
                    WriteProgressLine(block, i, lineWidth);
                }
                row += height;
            }

            if (oldBottom > newBottom)
            {
                ClearProgressRows(newBottom, oldBottom, lineWidth);
            }

            _progressHeight = totalHeight;
            SetCursorPositionSafe(newBottom);
        }

        private void ClearProgressRows(int firstRow, int lastRowExclusive, int lineWidth)
        {
            if (lastRowExclusive <= firstRow)
            {
                return;
            }

            string blank = new(' ', lineWidth);
            for (int row = firstRow; row < lastRowExclusive; row++)
            {
                SetCursorPositionSafe(row);
                _console.Write(blank, ConsoleOutput.ProgressDetailColor);
            }
        }

        private void WriteProgressLine(ProgressBlock block, int line, int lineWidth)
        {
            string text = block.Lines[line] ?? string.Empty;
            if (block.SegmentLines[line] is { } segments)
            {
                int remaining = lineWidth;
                foreach (ProgressSegment segment in segments)
                {
                    if (remaining <= 0)
                    {
                        break;
                    }

                    string part = TakeStart(segment.Text, remaining);
                    _console.Write(part, segment.Color);
                    remaining -= GetDisplayWidth(part);
                }
                if (remaining > 0)
                {
                    _console.Write(new string(' ', remaining), ConsoleOutput.ProgressDetailColor);
                }
                return;
            }

            string displayMessage = FitProgressLine(text, lineWidth);
            ConsoleColor color = line == 0 && string.IsNullOrEmpty(text)
                ? ConsoleOutput.ProgressColor
                : GetProgressLineColor(text, line);
            _console.Write(PadProgressLine(displayMessage, lineWidth), color);
        }

        private int GetProgressHeight()
        {
            int height = 0;
            foreach (ProgressBlock block in _progressBlocks)
            {
                height += block.Height;
            }

            return height;
        }
#endif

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
            string text = message.TrimStart();
            if (text.StartsWith("[WARN] ", StringComparison.OrdinalIgnoreCase))
            {
                return ConsoleOutput.WarningColor;
            }

            if (text.StartsWith("[ERROR] ", StringComparison.OrdinalIgnoreCase))
            {
                return ConsoleOutput.ErrorColor;
            }

            if (line == 0)
            {
                return ConsoleOutput.ProgressColor;
            }

            return text.StartsWith("Pub:", StringComparison.OrdinalIgnoreCase) ||
                text.StartsWith("Removed:", StringComparison.OrdinalIgnoreCase)
                ? ConsoleOutput.InfoColor
                : ConsoleOutput.ProgressDetailColor;
        }

#if !UNITY_2021_3_OR_NEWER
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


        private bool CanRenderProgress => _cursorRendering && !_console.IsOutputRedirected;

        private int GetProgressLineWidth() => Math.Max(1, _console.WindowWidth - 2);
#endif
    }
}
