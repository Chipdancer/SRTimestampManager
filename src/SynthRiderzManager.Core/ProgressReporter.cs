using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;

namespace SynthRiderzManager.Core
{
    /// <summary>
    /// The single application-level progress model. A reporter owns one live progress
    /// block and exposes the same operations for operations, loops, and finalization:
    /// status, detail, permanent events, phases, summaries, and completion.
    /// </summary>
    public sealed class ProgressReporter : IDisposable
    {
        private readonly ILogHandler _logger;
        private readonly INestedProgressLogHandler? _nested;
        private IProgressLogHandler? _progress;
        private IProgressSegmentLogHandler? _segments;
        private readonly IInfoRowLogHandler? _infoRows;
        private readonly bool _appendOnly;
        private readonly IRowLogHandler? _rows;
        private readonly RowColorAlternator _rowColors = new();
        private readonly RowColorAlternator _verboseRowColors = new();
        private readonly bool _live;
        private readonly bool _infoWhenNotLive;
        // Keeps each start and completion as a permanent verbose row instead of
        // replacing a live phase row.
        private readonly bool _verboseRows;
        private bool _blockStarted;
        private readonly Stopwatch _timer = Stopwatch.StartNew();
        private string? _title;
        private string? _phase;
        private string? _lastStatus;
        private string? _lastDetail;
        private bool _completed;
        private bool _hasDetail;

        public ProgressReporter(
            ILogHandler logger,
            bool liveProgress = true,
            bool infoWhenNotLive = false,
            bool verboseRows = false)
        {
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
            _progress = logger as IProgressLogHandler;
            _nested = logger as INestedProgressLogHandler;
            _appendOnly = _progress is IAppendOnlyProgressLogHandler
            {
                AppendsProgressLines: true,
            };
            _segments = logger as IProgressSegmentLogHandler;
            _infoRows = logger as IInfoRowLogHandler;
            _rows = logger as IRowLogHandler;
            _live = liveProgress && _progress != null;
            _infoWhenNotLive = infoWhenNotLive;
            _verboseRows = verboseRows;
        }

        public bool IsLive => _live;

        public ILogHandler Logger => _logger;

        public TimeSpan Elapsed => _timer.Elapsed;

        public void Start(string title)
        {
            CancellationContext.SetPhase(title);
            _title = title;
            _lastStatus = null;
            _lastDetail = null;
            _timer.Restart();
            if (_verboseRows)
            {
                _logger.DebugLog(
                    title.EndsWith("...", StringComparison.Ordinal) ? title : $"{title}...");
                return;
            }

            if (_live)
            {
                EnsureBlock();
                _hasDetail = true;
                _progress!.ProgressLog($"{title}...", 0);
                _progress.ProgressLog("", 1);
            }
        }

        public void Status(string message)
        {
            CancellationContext.SetStatus(message);
            if (_live)
            {
                if (_appendOnly && string.Equals(_lastStatus, message, StringComparison.Ordinal))
                {
                    return;
                }

                _lastStatus = message;
                EnsureBlock();
                _progress!.ProgressLog(message, 0);
            }
            else if (_infoWhenNotLive)
            {
                WriteInfo(message);
            }
            else
            {
                _logger.DebugLog(message);
            }
        }

        public void Detail(string message)
        {
            CancellationContext.SetDetail(message);
            if (_live)
            {
                if (_appendOnly && string.Equals(_lastDetail, message, StringComparison.Ordinal))
                {
                    _hasDetail = true;
                    return;
                }

                _lastDetail = message;
                EnsureBlock();
                _hasDetail = true;
                _progress!.ProgressLog(message, 1);
            }
            else if (!_infoWhenNotLive)
            {
                _logger.DebugLog(message);
            }
        }

        public void Info(string message)
        {
            if (_logger is IInfoLogHandler info)
            {
                info.InfoLog(message);
            }
            else
            {
                _logger.DebugLog(message);
            }
        }

        public void Warning(string message)
        {
            string text = message.StartsWith("[WARN] ", StringComparison.OrdinalIgnoreCase)
                ? message
                : $"[WARN] {message}";
            if (_live || _infoRows != null)
            {
                Event(text, ConsoleOutput.WarningColor);
            }
            else if (_logger is IWarningLogHandler warnings)
            {
                warnings.WarningLog(text);
            }
            else
            {
                _logger.DebugLog(text);
            }
        }

        public void Error(string message)
        {
            string text = message.StartsWith("[ERROR] ", StringComparison.OrdinalIgnoreCase)
                ? message
                : $"[ERROR] {message}";
            if (_live)
            {
                Event(text, ConsoleOutput.ErrorColor);
            }
            else
            {
                _logger.ErrorLog(text);
            }
        }

        public void Phase(string message)
        {
            CancellationContext.SetPhase(message);
            if (!_live)
            {
                if (_infoWhenNotLive)
                {
                    WriteInfo(message);
                }
                else
                {
                    _logger.DebugLog(message);
                }

                return;
            }

            EnsureBlock();
            if (string.Equals(_phase, message, StringComparison.Ordinal))
            {
                return;
            }

            if (_phase != null && !_appendOnly)
            {
                _progress!.RecordProgressLog(_phase);
            }

            _phase = message;
            _hasDetail = true;
            _progress!.ProgressLog(message, 0);
            _progress.ProgressLog("", 1);
        }

        public void Event(string message, bool verboseOnly = false)
        {
            Event(message, ConsoleOutput.GetLogColor(message), verboseOnly);
        }

        public void Event(
            string message,
            ConsoleColor color,
            bool verboseOnly = false,
            bool consoleWhenNotLive = false)
        {
            if (_live)
            {
                if (verboseOnly)
                {
                    if (_rows != null)
                    {
                        _rows.RowLog(message, _verboseRowColors, color);
                    }
                    else
                    {
                        _logger.DebugLog(message);
                    }

                    return;
                }

                if (_infoRows != null)
                {
                    _infoRows.InfoRowLog(message, _rowColors, color);
                }
                else
                {
                    _progress!.RecordProgressLog(message);
                }

                return;
            }

            if (verboseOnly)
            {
                if (_rows != null)
                {
                    _rows.RowLog(message, _verboseRowColors, color);
                }
                else
                {
                    _logger.DebugLog(message);
                }
            }
            else if (_infoRows != null)
            {
                _infoRows.InfoRowLog(message, _rowColors, color);
            }
            else if (consoleWhenNotLive)
            {
                ConsoleOutput.WriteLine(message, color);
            }
            else
            {
                WriteInfo(message);
            }
        }

        public void Summary(IReadOnlyList<ProgressSegment> segments, int line = 0)
        {
            string plain = string.Concat(segments.Select(segment => segment.Text));
            if (_live)
            {
                EnsureBlock();
                if (_segments != null)
                {
                    _segments.ProgressLog(segments, line);
                }
                else
                {
                    _progress!.ProgressLog(plain, line);
                }

                return;
            }

            if (_infoRows != null)
            {
                _infoRows.InfoRowLog(plain, _rowColors, ConsoleOutput.GetLogColor(plain));
            }
            else
            {
                WriteInfo(plain);
            }
        }

        public void Complete(string? message = null, bool includeElapsed = false)
        {
            if (_completed)
            {
                return;
            }

            _completed = true;
            _timer.Stop();
            string summary = message ?? _title ?? "Done";
            if (includeElapsed)
            {
                summary += $" ({NumberFormatter.FormatDuration(_timer.Elapsed)}s)";
            }

            if (_verboseRows)
            {
                if (_live && _blockStarted)
                {
                    _progress!.CompleteProgressLog();
                }
                _logger.DebugLog(summary);
                return;
            }

            if (_live)
            {
                EnsureBlock();
                if (_phase != null)
                {
                    if (!_appendOnly)
                    {
                        _progress!.RecordProgressLog(_phase);
                    }
                    _phase = null;
                }

                _progress!.ProgressLog(summary, 0);
                if (_hasDetail)
                {
                    _progress.ProgressLog("", 1);
                }

                _progress.CompleteProgressLog();
            }
            else if (_infoWhenNotLive)
            {
                WriteInfo(summary);
            }
            else
            {
                _logger.DebugLog(summary);
            }
        }

        public void Close()
        {
            if (_completed)
            {
                return;
            }

            _completed = true;
            _timer.Stop();
            if (_live)
            {
                if (_blockStarted)
                {
                    _progress!.CompleteProgressLog();
                }
                _blockStarted = false;
            }
        }

        public void Reset()
        {
            if (_live && _blockStarted)
            {
                _progress!.CompleteProgressLog();
            }
            _completed = false;
            _blockStarted = false;
            _phase = null;
            _title = null;
            _lastStatus = null;
            _lastDetail = null;
            _hasDetail = false;
            _timer.Restart();
        }

        public void SuppressCompletion()
        {
            if (_live && _blockStarted)
            {
                _progress!.CompleteProgressLog();
            }
            _blockStarted = false;
            _completed = true;
        }

        public void Dispose()
        {
            Complete();
        }

        private void EnsureBlock()
        {
            if (!_live || _blockStarted)
            {
                return;
            }

            _blockStarted = true;
            if (_nested != null)
            {
                _progress = _nested.BeginProgressBlock();
                _segments = _progress as IProgressSegmentLogHandler;
            }
        }

        private void WriteInfo(string message)
        {
            if (_logger is IInfoLogHandler info)
            {
                info.InfoLog(message);
            }
            else
            {
                _logger.DebugLog(message);
            }
        }
    }
}
