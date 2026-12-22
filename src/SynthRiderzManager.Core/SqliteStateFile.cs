using System;
using System.IO;
using Newtonsoft.Json;
using SQLite;

#nullable enable

namespace SynthRiderzManager.Core
{
    /// <summary>
    /// Stores a JSON state document in a real SQLite database. The manager owns several
    /// small state documents; one row keeps the migration from the earlier JSON files
    /// straightforward while giving each document a single transactional file.
    /// </summary>
    internal static class SqliteStateFile
    {
        [Table("state")]
        public sealed class StateRow
        {
            [PrimaryKey]
            public int Id { get; set; }

            public string Json { get; set; } = "";
        }

        public static T? Read<T>(string path, ILogHandler logger)
            where T : class
        {
            if (!File.Exists(path))
            {
                return null;
            }

            try
            {
                using var connection = new SQLiteConnection(path);
                StateRow? row = connection.Table<StateRow>().FirstOrDefault();
                if (row == null || string.IsNullOrWhiteSpace(row.Json))
                {
                    return null;
                }
                return JsonConvert.DeserializeObject<T>(row.Json);
            }
            catch (Exception e)
            {
                logger.ErrorLog($"Failed to read SQLite state file '{path}': {e.Message}");
                return null;
            }
        }

        public static bool Write(string json, string path, ILogHandler logger)
        {
            try
            {
                string? directory = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(directory))
                {
                    Directory.CreateDirectory(directory);
                }

                using var connection = new SQLiteConnection(path);
                connection.ExecuteScalar<string>("PRAGMA journal_mode=DELETE;");
                connection.CreateTable<StateRow>();
                connection.InsertOrReplace(new StateRow { Id = 1, Json = json });
                return true;
            }
            catch (Exception e)
            {
                logger.ErrorLog($"Failed to write SQLite state file '{path}': {e.Message}");
                return false;
            }
        }
    }
}
