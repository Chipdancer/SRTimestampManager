using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;

namespace SynthRiderzManager.Core
{
    /// <summary>
    /// Holds the runtime-only archive password. It is never written to state, logs, or output.
    /// </summary>
    public static class SynthPasswordStore
    {
        private static readonly AsyncLocal<string?> CurrentValue = new();

        public static string? Current => CurrentValue.Value;

        public static void Set(string? password) => CurrentValue.Value = password;

        public static void Reset() => CurrentValue.Value = null;
    }

    public static class SynthPasswordOptions
    {
        public static bool TryExtract(
            string[] args,
            out string[] remainingArgs,
            out string? error)
        {
            var remaining = new List<string>();
            string? password = null;
            bool supplied = false;
            error = null;
            for (int i = 0; i < args.Length; i++)
            {
                string arg = args[i];
                if (arg.Equals("--synth-password", StringComparison.OrdinalIgnoreCase) ||
                    arg.StartsWith("--synth-password=", StringComparison.OrdinalIgnoreCase))
                {
                    if (supplied)
                    {
                        error = "Options '--synth-password' and '--synth-password-file' are mutually exclusive; use one.";
                        break;
                    }
                    if (arg.Contains('='))
                    {
                        password = arg[(arg.IndexOf('=') + 1)..];
                    }
                    else if (i + 1 < args.Length)
                    {
                        password = args[++i];
                    }
                    else
                    {
                        error = "Missing value for --synth-password.";
                        break;
                    }
                    supplied = true;
                }
                else if (arg.Equals("--synth-password-file", StringComparison.OrdinalIgnoreCase) ||
                         arg.StartsWith("--synth-password-file=", StringComparison.OrdinalIgnoreCase))
                {
                    if (supplied)
                    {
                        error = "Options '--synth-password' and '--synth-password-file' are mutually exclusive; use one.";
                        break;
                    }
                    string? path = arg.Contains('=')
                        ? arg[(arg.IndexOf('=') + 1)..]
                        : i + 1 < args.Length ? args[++i] : null;
                    if (string.IsNullOrWhiteSpace(path))
                    {
                        error = "Missing value for --synth-password-file.";
                        break;
                    }
                    try
                    {
                        password = File.ReadAllText(path).TrimEnd('\r', '\n');
                    }
                    catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                    {
                        error = $"Could not read --synth-password-file: {e.Message}";
                        break;
                    }
                    supplied = true;
                }
                else
                {
                    remaining.Add(arg);
                }
            }

            if (error != null)
            {
                remainingArgs = args;
                return false;
            }

            SynthPasswordStore.Set(password);
            remainingArgs = remaining.ToArray();
            return true;
        }
    }
}
