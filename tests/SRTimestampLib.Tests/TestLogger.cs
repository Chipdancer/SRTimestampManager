using System.Collections.Generic;

namespace SRTimestampLib.Tests
{
    /// <summary>
    /// Collects what the code under test logs, so a test can assert on the error path.
    /// </summary>
    internal sealed class TestLogger : ISRLogHandler
    {
        public List<string> DebugMessages { get; } = new();
        public List<string> ErrorMessages { get; } = new();

        public void DebugLog(string message) => DebugMessages.Add(message);

        public void ErrorLog(string message) => ErrorMessages.Add(message);
    }
}
