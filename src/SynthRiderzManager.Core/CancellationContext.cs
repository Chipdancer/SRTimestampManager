namespace SynthRiderzManager.Core
{
    /// <summary>
    /// Records the active operation, phase, and item so the CLI can describe a cancellation
    /// after the exception has unwound the command's progress reporters.
    /// </summary>
    public static class CancellationContext
    {
        private static readonly object Sync = new();
        private static string? _operation;
        private static string? _phase;
        private static string? _status;
        private static string? _detail;
        private static string? _item;

        public static void Reset()
        {
            lock (Sync)
            {
                _operation = null;
                _phase = null;
                _status = null;
                _detail = null;
                _item = null;
            }
        }

        public static void SetOperation(string? operation)
        {
            lock (Sync)
            {
                _operation = Clean(operation);
            }
        }

        public static void SetPhase(string? phase)
        {
            lock (Sync)
            {
                _phase = Clean(phase);
                _status = null;
                _detail = null;
                _item = null;
            }
        }

        public static void SetStatus(string? status)
        {
            lock (Sync)
            {
                _status = Clean(status);
            }
        }

        public static void SetDetail(string? detail)
        {
            lock (Sync)
            {
                _detail = Clean(detail);
            }
        }

        public static void SetItem(string? item)
        {
            lock (Sync)
            {
                _item = Clean(item);
            }
        }

        public static CancellationDetails GetDetails()
        {
            lock (Sync)
            {
                return new CancellationDetails(_operation, _phase, _status, _detail, _item);
            }
        }

        private static string? Clean(string? value) =>
            string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }

    public sealed record CancellationDetails(
        string? Operation,
        string? Phase,
        string? Status,
        string? Detail,
        string? Item);
}
