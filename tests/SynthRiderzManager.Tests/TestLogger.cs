using System.Collections.Generic;
using SynthRiderzManager.Core;

namespace SynthRiderzManager.Tests
{
    /// <summary>
    /// Collects what the code under test logs, so a test can assert on the error path.
    /// </summary>
    internal sealed class TestLogger : ILogHandler, IWarningLogHandler
    {
        public List<string> DebugMessages { get; } = new();
        public List<string> ErrorMessages { get; } = new();
        public List<string> WarningMessages { get; } = new();

        public void DebugLog(string message) => DebugMessages.Add(message);

        public void ErrorLog(string message) => ErrorMessages.Add(message);

        public void WarningLog(string message) => WarningMessages.Add(message);

    }
}
