using System;
using System.IO;
using System.Threading.Tasks;
using Newtonsoft.Json;
using SynthRiderzManager.Core;
using SynthRiderzManager.Core.Models;
using Xunit;

namespace SynthRiderzManager.Tests
{
    public sealed class StateSchemaTests : IDisposable
    {
        private readonly string _directory;
        private readonly TestLogger _logger = new();

        public StateSchemaTests()
        {
            _directory = Path.Combine(
                Path.GetTempPath(),
                "srtimestamp-schema-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_directory);
        }

        public void Dispose()
        {
            try
            {
                Directory.Delete(_directory, recursive: true);
            }
            catch (IOException)
            {
            }
        }

        [Fact]
        public void Migrate_StampsOldVersionsAndKeepsFutureVersions()
        {
            Assert.Equal(StateSchema.CurrentVersion, StateSchema.Migrate(0));
            Assert.Equal(StateSchema.CurrentVersion, StateSchema.Migrate(1));
            Assert.Equal(StateSchema.CurrentVersion + 1, StateSchema.Migrate(StateSchema.CurrentVersion + 1));
        }

        [Fact]
        public async Task LocalDatabase_LoadMigratesAMissingSchemaVersion()
        {
            string databasePath = Path.Combine(_directory, "library.sqlite");
            var database = new LocalDatabase(_logger, databasePath);
            database.TryAddMap(
                new MapMetadata(42, "hash-42", Path.Combine(_directory, "song.synth")),
                _logger);
            Assert.True(await database.Save(force: true));

            string json = await File.ReadAllTextAsync(databasePath);
            json = json.Replace(
                $"\"SchemaVersion\": {StateSchema.CurrentVersion},",
                "",
                StringComparison.Ordinal);
            await File.WriteAllTextAsync(databasePath, json);

            var loaded = new LocalDatabase(_logger, databasePath);
            Assert.True(await loaded.LoadExisting());
            Assert.Equal(StateSchema.CurrentVersion, loaded.SchemaVersion);
            Assert.Equal(StateSchema.CurrentVersion, loaded.ApiCacheSchemaVersion);
        }

        [Fact]
        public async Task PolicyStore_LoadMigratesAMissingSchemaVersion()
        {
            string policyPath = Path.Combine(_directory, "policy.json");
            await File.WriteAllTextAsync(policyPath, "{\"MinimumUpvoteCount\":5}");

            DownloadPolicyStore store = await DownloadPolicyStore.LoadAsync(_logger, policyPath);

            Assert.Equal(StateSchema.CurrentVersion, store.Settings.SchemaVersion);
            Assert.Equal(5, store.Settings.MinimumUpvoteCount);
            string json = await File.ReadAllTextAsync(policyPath);
            Assert.Contains(
                $"\"SchemaVersion\": {StateSchema.CurrentVersion}",
                json,
                StringComparison.Ordinal);
        }
    }
}
