using System;
using System.Collections.Generic;
using System.IO;
using SynthRiderzManager.Core;
using SynthRiderzManager.Core.Models;
using Xunit;

namespace SynthRiderzManager.Tests
{
    [Collection("FileUtils")]
    public sealed class CustomFileManagerPolicyTests : IDisposable
    {
        private readonly string _directory;
        private readonly string _contentRoot;
        private readonly string _persistentRoot;
        private readonly string _originalContentDirectory = FileUtils.OverrideSynthCustomContentDir;
        private readonly string _originalPersistentDirectory = FileUtils.OverridePersistentFolder;
        private readonly TestLogger _logger = new();

        public CustomFileManagerPolicyTests()
        {
            _directory = Path.Combine(Path.GetTempPath(), "srtimestamp-manager-policy-" + Guid.NewGuid().ToString("N"));
            _contentRoot = Path.Combine(_directory, "SynthRidersUC");
            _persistentRoot = Path.Combine(_directory, "persistent");
            Directory.CreateDirectory(Path.Combine(_contentRoot, "CustomSongs"));
            Directory.CreateDirectory(_persistentRoot);
            FileUtils.OverrideSynthCustomContentDir = _contentRoot;
            FileUtils.OverridePersistentFolder = _persistentRoot;
        }

        public void Dispose()
        {
            FileUtils.OverrideSynthCustomContentDir = _originalContentDirectory;
            FileUtils.OverridePersistentFolder = _originalPersistentDirectory;
            try
            {
                Directory.Delete(_directory, recursive: true);
            }
            catch (IOException)
            {
            }
        }

        [Fact]
        public void FilterOutExistingMapsSkipsBlockedUploaders()
        {
            var settings = new DownloadPolicySettings();
            settings.BlockedUploaders.Add(new UploaderBlockEntry { UserId = 7 });
            var manager = new CustomFileManager(_logger)
            {
                DownloadPolicy = new DownloadPolicy(settings),
            };

            List<MapItem> result = manager.FilterOutExistingMaps(new List<MapItem> { CreateMap() });

            Assert.Empty(result);
            Assert.Contains(_logger.WarningMessages, message => message.Contains("Skipped by policy"));
        }

        [Fact]
        public void BruteForceAllowsBlockedUploadersAndReportsTheReason()
        {
            var settings = new DownloadPolicySettings();
            settings.BlockedUploaders.Add(new UploaderBlockEntry { UserId = 7 });
            var manager = new CustomFileManager(_logger)
            {
                DownloadPolicy = new DownloadPolicy(settings),
                BypassDownloadPolicy = true,
            };

            List<MapItem> result = manager.FilterOutExistingMaps(new List<MapItem> { CreateMap() });

            Assert.Single(result);
            Assert.Contains(_logger.WarningMessages, message => message.Contains("Would have failed policy"));
        }

        [Fact]
        public void StarMapperRequirementUsesTheCachedMapperSnapshot()
        {
            var settings = new DownloadPolicySettings { RequireStarMapper = true };
            var manager = new CustomFileManager(_logger)
            {
                DownloadPolicy = new DownloadPolicy(settings),
            };
            manager.db.RecordMapperObservation(
                new MapperItem
                {
                    id = 3,
                    is_curated = false,
                    user = new User { id = 7, username = "uploader" },
                },
                DateTime.UtcNow);

            Assert.Empty(manager.FilterOutExistingMaps(new List<MapItem> { CreateMap() }));
            Assert.Contains(
                _logger.WarningMessages,
                message => message.Contains("not a star mapper"));

            manager.db.RecordMapperObservation(
                new MapperItem
                {
                    id = 3,
                    is_curated = true,
                    user = new User { id = 7, username = "uploader" },
                },
                DateTime.UtcNow);

            Assert.Single(manager.FilterOutExistingMaps(new List<MapItem> { CreateMap() }));
        }

        [Fact]
        public void AllowUploaderOverridePermitsTheMap()
        {
            var settings = new DownloadPolicySettings();
            settings.BlockedUploaders.Add(new UploaderBlockEntry { UserId = 7 });
            var options = new DownloadPolicyOptions();
            options.AllowedUploaderIds.Add(7);
            var manager = new CustomFileManager(_logger)
            {
                DownloadPolicy = new DownloadPolicy(settings),
                DownloadPolicyOptions = options,
            };

            List<MapItem> result = manager.FilterOutExistingMaps(new List<MapItem> { CreateMap() });

            Assert.Single(result);
        }

        private static MapItem CreateMap() =>
            new()
            {
                id = 1,
                hash = "hash",
                filename = "1.synth",
                user = new User { id = 7, username = "uploader" },
            };
    }
}
