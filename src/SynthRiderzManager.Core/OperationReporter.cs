using System;
using System.Diagnostics;

namespace SynthRiderzManager.Core
{
    /// <summary>
    /// Reports a timed operation with optional live progress. Normal detail rows alternate
    /// colors, while the start and completion lines use the console's information color.
    /// </summary>
    public sealed class OperationReporter : IDisposable
    {
        private readonly ILogHandler _logger;
        private readonly IProgressLogHandler? _progress;
        private readonly RowColorAlternator _rows = new();
        private readonly Stopwatch _timer = Stopwatch.StartNew();
        private readonly string _title;
        private readonly bool _liveProgress;
        private bool _progressStarted;
        private bool _completed;

        public OperationReporter(ILogHandler logger, string title, bool liveProgress = true)
        {
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
            _title = title;
            _progress = logger as IProgressLogHandler;
            _liveProgress = liveProgress && _progress != null && !Console.IsOutputRedirected;
        }

        public TimeSpan Elapsed => _timer.Elapsed;

        public void Detail(string message, bool verboseOnly = false)
        {
            if (verboseOnly)
            {
                _logger.DebugLog(message);
                return;
            }

            StartProgress();
            if (_logger is IInfoRowLogHandler rowLogger)
            {
                rowLogger.InfoRowLog(message, _rows, ConsoleOutput.GetLogColor(message));
            }
            else
            {
                WriteInfo(message);
            }
        }

        public void Progress(string message, int line = 1)
        {
            if (_liveProgress)
            {
                StartProgress();
                _progress!.ProgressLog(message, line);
            }
            else if (line == 0)
            {
                WriteInfo(message);
            }
        }

        public void Complete(string? message = null, bool includeElapsed = true)
        {
            if (_completed)
            {
                return;
            }

            _completed = true;
            _timer.Stop();
            string summary = message ?? $"{_title} done";
            string elapsed = NumberFormatter.FormatDuration(_timer.Elapsed);
            string final = includeElapsed ? $"{summary} ({elapsed}s)" : summary;
            if (_progress != null && (_progressStarted || Console.IsOutputRedirected))
            {
                _progress.ProgressLog(final, 0);
                _progress.ProgressLog("", 1);
                _progress.CompleteProgressLog();
            }
            else
            {
                WriteInfo(final);
            }
        }

        public void SuppressCompletion()
        {
            _completed = true;
        }

        public void Dispose()
        {
            Complete();
        }

        private void StartProgress()
        {
            if (!_liveProgress || _progressStarted)
            {
                return;
            }

            _progressStarted = true;
            _progress!.ProgressLog($"{_title}...", 0);
            _progress.ProgressLog("", 1);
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
