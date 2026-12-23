using System;
using System.Collections.Generic;

namespace SynthRiderzManager.Core
{
    /// <summary>
    /// Collects command-line argument problems so callers can report every offending flag in
    /// one pass instead of only printing a generic invalid-arguments message.
    /// </summary>
    public sealed class CliArgumentErrors
    {
        private readonly List<string> _messages = new();

        public int Count => _messages.Count;

        public bool HasErrors => _messages.Count > 0;

        public IReadOnlyList<string> Messages => _messages;

        public void UnknownOption(string option) =>
            Add($"Unknown option '{option}'.");

        public void MissingValue(string option, string expected) =>
            Add($"Option '{option}' requires a value; expected {expected}.");

        public void InvalidValue(string value, string option, string expected) =>
            Add($"Invalid value '{value}' for '{option}'; expected {expected}.");

        public void Repeated(string option) =>
            Add($"Option '{option}' was specified more than once.");

        public void Unexpected(string value) =>
            Add($"Unexpected argument '{value}'.");

        public void Requires(string option, string other) =>
            Add($"Option '{option}' requires '{other}'.");

        public void Incompatible(string left, string right, string? reason = null) =>
            Add(
                $"Options '{left}' and '{right}' cannot be used together" +
                (string.IsNullOrWhiteSpace(reason) ? "." : $"; {reason}."));

        public void MissingRequired(string option) =>
            Add($"Missing required option '{option}'.");

        public void MissingRequiredArgument(string argument) =>
            Add($"Missing required argument {argument}.");

        public void Add(string message)
        {
            if (!string.IsNullOrWhiteSpace(message))
            {
                _messages.Add(message.Trim());
            }
        }

        public void WriteToStderr()
        {
            foreach (string message in _messages)
            {
                ConsoleOutput.WriteErrorLine($"  {message}");
            }
        }

        public void Clear() => _messages.Clear();
    }
}
