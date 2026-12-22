using System;
using System.Diagnostics;
using System.IO;

// Avoid annoying warnings in Unity
#nullable enable

namespace SynthRiderzManager.Core
{
    /// <summary>
    /// Prevents writing the game database while SynthRiders may have it open.
    /// </summary>
    public static class SynthRidersProcessGuard
    {
        public enum CheckResult
        {
            NotRunning,
            Running,
            Unknown,
        }

        public static CheckResult Check(out string? processName)
        {
            processName = null;
            Process[] processes;
            try
            {
                processes = Process.GetProcesses();
            }
            catch
            {
                return CheckResult.Unknown;
            }

            try
            {
                foreach (Process process in processes)
                {
                    try
                    {
                        if (IsUnusableProcess(process))
                        {
                            continue;
                        }

                        string name = process.ProcessName;
                        if (IsSynthRidersProcess(name))
                        {
                            processName = name;
                            return CheckResult.Running;
                        }
                    }
                    catch
                    {
                        // A process can exit while it is being inspected.
                    }
                }
            }
            finally
            {
                foreach (Process process in processes)
                {
                    process.Dispose();
                }
            }

            return CheckResult.NotRunning;
        }

        public static bool EnsureNotRunning(ILogHandler logger, string operation)
        {
            CheckResult result = Check(out string? processName);
            if (result == CheckResult.NotRunning)
            {
                return true;
            }

            if (result == CheckResult.Running)
            {
                logger.ErrorLog(
                    $"Refusing to {operation} while SynthRiders is running ({processName}). " +
                    "Close the game and try again.");
            }
            else
            {
                logger.ErrorLog(
                    $"Refusing to {operation} because the SynthRiders process state could not be determined. " +
                    "Close the game and try again.");
            }

            return false;
        }

        private static bool IsUnusableProcess(Process process)
        {
            try
            {
                if (process.HasExited)
                {
                    return true;
                }

                if (!OperatingSystem.IsLinux())
                {
                    return false;
                }

                string statPath = $"/proc/{process.Id}/stat";
                if (!File.Exists(statPath))
                {
                    return true;
                }

                string stat = File.ReadAllText(statPath);
                int commandEnd = stat.LastIndexOf(')');
                if (commandEnd < 0 || commandEnd + 2 >= stat.Length)
                {
                    return false;
                }

                char state = stat[commandEnd + 2];
                return state == 'Z' || state == 'X';
            }
            catch
            {
                return true;
            }
        }

        private static bool IsSynthRidersProcess(string processName) =>
            processName.IndexOf("SynthRiders", StringComparison.OrdinalIgnoreCase) >= 0;
    }
}
