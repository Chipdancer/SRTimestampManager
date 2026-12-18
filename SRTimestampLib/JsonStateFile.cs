using System;
using System.IO;
using System.Text;
using System.Threading.Tasks;

#nullable enable

namespace SRTimestampLib
{
    /// <summary>
    /// Reads and writes small JSON state files with the same atomic-replace and backup
    /// behavior used by the local database.
    /// </summary>
    internal static class JsonStateFile
    {
        public static async Task<T?> ReadAsync<T>(string path, ISRLogHandler logger)
            where T : class
        {
            if (IsSqlitePath(path))
            {
                return SqliteStateFile.Read<T>(path, logger);
            }
            return await FileUtils.ReadFileJson<T>(path, logger);
        }

        public static async Task<T?> ReadWithBackupAsync<T>(
            string path,
            ISRLogHandler logger,
            bool restorePrimary)
            where T : class
        {
            T? value = await ReadAsync<T>(path, logger);
            if (value != null)
            {
                return value;
            }

            string backupPath = GetBackupPath(path);
            if (!File.Exists(backupPath))
            {
                return null;
            }

            value = await ReadAsync<T>(backupPath, logger);
            if (value != null && restorePrimary)
            {
                TryCopy(backupPath, path, logger);
            }
            return value;
        }

        public static async Task<bool> WriteJsonAsync(string json, string path, ISRLogHandler logger)
        {
            if (IsSqlitePath(path))
            {
                if (!SqliteStateFile.Write(json, path, logger))
                {
                    return false;
                }
                TryCopy(path, GetBackupPath(path), logger);
                return true;
            }

            string? tempFile = null;
            try
            {
                string? directory = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(directory))
                {
                    Directory.CreateDirectory(directory);
                }

                tempFile = GetTempFilePath(path);
                if (!await WriteDurable(json, tempFile))
                {
                    logger.ErrorLog($"Failed to write state file to temp file: {path}");
                    return false;
                }

                if (!Replace(tempFile, path, logger))
                {
                    return false;
                }

                tempFile = null;
                return true;
            }
            catch (Exception e)
            {
                logger.ErrorLog($"Failed to save state file '{path}': {e.Message}");
                return false;
            }
            finally
            {
                if (tempFile != null)
                {
                    TryDelete(tempFile);
                }
            }
        }

        private static async Task<bool> WriteDurable(string contents, string filePath)
        {
            try
            {
                byte[] bytes = Encoding.UTF8.GetBytes(contents);
                using var stream = new FileStream(
                    filePath,
                    FileMode.CreateNew,
                    FileAccess.Write,
                    FileShare.None);
                await stream.WriteAsync(bytes);
                await stream.FlushAsync();
                stream.Flush(flushToDisk: true);
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static bool Replace(string tempFile, string path, ISRLogHandler logger)
        {
            string backupPath = GetBackupPath(path);
            try
            {
                if (File.Exists(path))
                {
                    File.Replace(tempFile, path, backupPath, ignoreMetadataErrors: true);
                }
                else
                {
                    File.Move(tempFile, path);
                    TryCopy(path, backupPath, logger);
                }
                return true;
            }
            catch (Exception e)
            {
                logger.ErrorLog($"Atomic state file replace failed; falling back: {e.Message}");
            }

            try
            {
                if (File.Exists(path))
                {
                    File.Copy(path, backupPath, overwrite: true);
                    File.Delete(path);
                }
                File.Move(tempFile, path);
                return true;
            }
            catch (Exception e)
            {
                logger.ErrorLog($"Failed to replace state file '{path}': {e.Message}");
                return false;
            }
        }

        private static void TryCopy(string source, string destination, ISRLogHandler logger)
        {
            try
            {
                File.Copy(source, destination, overwrite: true);
            }
            catch (Exception e)
            {
                logger.ErrorLog($"Failed to create state file backup '{destination}': {e.Message}");
            }
        }

        private static void TryDelete(string path)
        {
            try
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
            catch (IOException)
            {
            }
        }

        private static string GetTempFilePath(string path)
        {
            string directory = Path.GetDirectoryName(path) ?? ".";
            return Path.Combine(
                directory,
                $".{Path.GetFileName(path)}.tmp-{Guid.NewGuid():N}");
        }

        private static bool IsSqlitePath(string path) =>
            path.EndsWith(".sqlite", StringComparison.OrdinalIgnoreCase) ||
            path.EndsWith(".sqlite.bak", StringComparison.OrdinalIgnoreCase);

        private static string GetBackupPath(string path) => path + ".bak";
    }
}
