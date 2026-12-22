using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Converters;
using Newtonsoft.Json.Linq;
using SRTimestampLib.Models;

// Avoid annoying warnings in Unity
#nullable enable

namespace SRTimestampLib
{
    /// <summary>
    /// Persists the local download policy. The global file is shared by every Synth Riders
    /// installation; an optional library file overrides only the properties it contains.
    /// Both use the same atomic replace and backup behavior as local state.
    /// </summary>
    public sealed class DownloadPolicyStore
    {
        private static readonly ContentType[] AllContentTypes =
        {
            ContentType.Map,
            ContentType.Stage,
            ContentType.Avatar,
            ContentType.Playlist,
        };

        private readonly ISRLogHandler _logger;
        private JObject _globalPolicy = new();

        private DownloadPolicyStore(ISRLogHandler logger, string path, string? libraryPath)
        {
            _logger = logger;
            Path = path;
            LibraryPath = libraryPath;
        }

        public string Path { get; }
        public string? LibraryPath { get; }
        public bool HasLibraryPolicy { get; private set; }
        public DownloadPolicySettings Settings { get; private set; } = new();
        public DownloadPolicySettings GlobalSettings { get; private set; } = new();
        public JObject LibraryOverrides { get; private set; } = new();

        public static string GetDefaultPath() =>
            System.IO.Path.Combine(FileUtils.GetPersistentFolder(), "SRQD_policy.json");

        public static string? GetLibraryPath() =>
            FileUtils.GetLocalManagerFolderOrNull() is { } folder
                ? System.IO.Path.Combine(folder, "SRQD_policy.json")
                : null;

        public static string GetLibraryPath(string contentRoot) =>
            System.IO.Path.Combine(
                FileUtils.GetLocalManagerFolder(contentRoot),
                "SRQD_policy.json");

        public static async Task<DownloadPolicyStore> LoadAsync(
            ISRLogHandler logger,
            string? path = null,
            bool includeLibrary = false,
            string? libraryPath = null)
        {
            string globalPath = string.IsNullOrWhiteSpace(path)
                ? GetDefaultPath()
                : System.IO.Path.GetFullPath(path);
            string? resolvedLibraryPath = null;
            if (!string.IsNullOrWhiteSpace(libraryPath))
            {
                resolvedLibraryPath = System.IO.Path.GetFullPath(libraryPath);
            }
            else if (includeLibrary)
            {
                resolvedLibraryPath = GetLibraryPath();
            }
            if (string.Equals(resolvedLibraryPath, globalPath, StringComparison.OrdinalIgnoreCase))
            {
                resolvedLibraryPath = null;
            }

            var store = new DownloadPolicyStore(logger, globalPath, resolvedLibraryPath);
            JObject? globalJson = await JsonStateFile.ReadWithBackupAsync<JObject>(
                store.Path,
                logger,
                restorePrimary: true);
            DownloadPolicySettings settings =
                globalJson?.ToObject<DownloadPolicySettings>() ?? new DownloadPolicySettings();
            settings.Normalize();
            int storedVersion = settings.SchemaVersion;
            settings.SchemaVersion = StateSchema.Migrate(storedVersion);
            store.Settings = settings;
            store.GlobalSettings = settings;
            store._globalPolicy = JObject.FromObject(settings);
            if (StateSchema.NeedsMigration(storedVersion))
            {
                await store.SaveGlobalAsync();
            }

            if (store.LibraryPath != null && File.Exists(store.LibraryPath))
            {
                JObject? libraryJson = await JsonStateFile.ReadWithBackupAsync<JObject>(
                    store.LibraryPath,
                    logger,
                    restorePrimary: true);
                if (libraryJson != null)
                {
                    store.HasLibraryPolicy = true;
                    store.LibraryOverrides = (JObject)libraryJson.DeepClone();
                    JObject merged = (JObject)store._globalPolicy.DeepClone();
                    foreach (JProperty property in libraryJson.Properties())
                    {
                        merged[property.Name] = property.Value.DeepClone();
                    }
                    DownloadPolicySettings effective =
                        merged.ToObject<DownloadPolicySettings>() ?? new DownloadPolicySettings();
                    effective.Normalize();
                    effective.SchemaVersion = StateSchema.Migrate(effective.SchemaVersion);
                    store.Settings = effective;
                }
            }
            return store;
        }

        public async Task<bool> SaveAsync()
        {
            Settings.SchemaVersion = StateSchema.Migrate(Settings.SchemaVersion);
            Settings.Normalize();
            if (LibraryPath == null)
            {
                return await SaveGlobalAsync();
            }

            JObject effective = JObject.FromObject(Settings);
            var delta = new JObject();
            foreach (JProperty property in effective.Properties())
            {
                if (!JToken.DeepEquals(property.Value, _globalPolicy[property.Name]))
                {
                    delta[property.Name] = property.Value.DeepClone();
                }
            }
            bool saved = await JsonStateFile.WriteJsonAsync(
                delta.ToString(Formatting.Indented),
                LibraryPath,
                _logger);
            if (saved)
            {
                HasLibraryPolicy = true;
                LibraryOverrides = (JObject)delta.DeepClone();
            }
            return saved;
        }

        private async Task<bool> SaveGlobalAsync()
        {
            Settings.SchemaVersion = StateSchema.Migrate(Settings.SchemaVersion);
            Settings.Normalize();
            string json = JsonConvert.SerializeObject(
                Settings,
                Formatting.Indented,
                new StringEnumConverter());
            bool saved = await JsonStateFile.WriteJsonAsync(json, Path, _logger);
            if (saved)
            {
                _globalPolicy = JObject.FromObject(Settings);
                GlobalSettings = Settings;
            }
            return saved;
        }

        public bool BlockUploader(
            int userId,
            string? username,
            IEnumerable<ContentType>? contentTypes,
            string? reason)
        {
            if (userId <= 0 && string.IsNullOrWhiteSpace(username))
            {
                return false;
            }

            var types = NormalizeTypes(contentTypes);
            UploaderBlockEntry? entry = Settings.BlockedUploaders.FirstOrDefault(candidate =>
                (userId > 0 && candidate.UserId == userId) ||
                (!string.IsNullOrWhiteSpace(username) &&
                 string.Equals(candidate.Username, username, StringComparison.OrdinalIgnoreCase)));
            if (entry == null)
            {
                entry = new UploaderBlockEntry
                {
                    UserId = userId,
                    Username = username,
                    ContentTypes = types,
                    Reason = reason,
                };
                Settings.BlockedUploaders.Add(entry);
                return true;
            }

            bool changed = false;
            if (userId > 0 && entry.UserId != userId)
            {
                entry.UserId = userId;
                changed = true;
            }
            if (!string.IsNullOrWhiteSpace(username) &&
                !string.Equals(entry.Username, username, StringComparison.OrdinalIgnoreCase))
            {
                entry.Username = username;
                changed = true;
            }
            if (!string.IsNullOrWhiteSpace(reason) &&
                !string.Equals(entry.Reason, reason, StringComparison.Ordinal))
            {
                entry.Reason = reason;
                changed = true;
            }

            if (types.Count == 0)
            {
                if (entry.ContentTypes.Count != 0)
                {
                    entry.ContentTypes.Clear();
                    changed = true;
                }
            }
            else if (entry.ContentTypes.Count > 0)
            {
                foreach (ContentType type in types)
                {
                    if (!entry.ContentTypes.Contains(type))
                    {
                        entry.ContentTypes.Add(type);
                        changed = true;
                    }
                }
            }
            return changed;
        }

        public bool UnblockUploader(
            int userId,
            string? username,
            IEnumerable<ContentType>? contentTypes)
        {
            var matches = Settings.BlockedUploaders
                .Where(entry =>
                    (userId > 0 && entry.UserId == userId) ||
                    (!string.IsNullOrWhiteSpace(username) &&
                     string.Equals(entry.Username, username, StringComparison.OrdinalIgnoreCase)))
                .ToList();
            if (matches.Count == 0)
            {
                return false;
            }

            var types = contentTypes?.ToHashSet();
            if (types == null || types.Count == 0)
            {
                Settings.BlockedUploaders.RemoveAll(entry => matches.Contains(entry));
                return true;
            }

            bool changed = false;
            foreach (UploaderBlockEntry entry in matches)
            {
                if (entry.ContentTypes.Count == 0)
                {
                    entry.ContentTypes = AllContentTypes
                        .Where(type => !types.Contains(type))
                        .ToList();
                    changed = true;
                }
                else
                {
                    int removed = entry.ContentTypes.RemoveAll(types.Contains);
                    changed |= removed > 0;
                }

                if (entry.ContentTypes.Count == 0)
                {
                    Settings.BlockedUploaders.Remove(entry);
                    changed = true;
                }
            }
            return changed;
        }

        public bool BlockContent(ContentType type, int id, string? reason)
        {
            if (id <= 0)
            {
                return false;
            }

            ContentBlockEntry? entry = Settings.BlockedContent.FirstOrDefault(candidate =>
                candidate.ContentType == type && candidate.ContentId == id);
            if (entry == null)
            {
                Settings.BlockedContent.Add(new ContentBlockEntry
                {
                    ContentType = type,
                    ContentId = id,
                    Reason = reason,
                });
                return true;
            }

            if (string.Equals(entry.Reason, reason, StringComparison.Ordinal))
            {
                return false;
            }
            entry.Reason = reason;
            return true;
        }

        public bool UnblockContent(ContentType type, int id)
        {
            int removed = Settings.BlockedContent.RemoveAll(entry =>
                entry.ContentType == type && entry.ContentId == id);
            return removed > 0;
        }

        private static List<ContentType> NormalizeTypes(IEnumerable<ContentType>? contentTypes) =>
            contentTypes?
                .Where(type => AllContentTypes.Contains(type))
                .Distinct()
                .ToList() ?? new List<ContentType>();
    }
}
