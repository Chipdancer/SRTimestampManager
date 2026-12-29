using System;
using System.IO;
using System.Linq;
using SynthRiderzManager.Content;
using SynthRiderzManager.Core;
using SynthRiderzManager.Core.Models;
using Xunit;

namespace SynthRiderzManager.Tests
{
    [Trait("Category", "Unit")]
    public sealed class ContentTypeCatalogTests
    {
        [Fact]
        public void Descriptors_DefineOneCompleteProfilePerContentType()
        {
            ContentType[] types =
            {
                ContentType.Map, ContentType.Stage, ContentType.Avatar, ContentType.Playlist,
            };

            Assert.Equal(types, ContentTypeCatalog.All.Select(descriptor => descriptor.Type));
            Assert.Equal(types.Length, ContentTypeCatalog.All
                .Select(descriptor => descriptor.ApiSegment)
                .Distinct(StringComparer.Ordinal)
                .Count());
            Assert.Equal(types.Length, ContentTypeCatalog.All
                .Select(descriptor => descriptor.CdnPrefix)
                .Distinct(StringComparer.Ordinal)
                .Count());
            Assert.Equal(types.Length, ContentTypeCatalog.All
                .Select(descriptor => descriptor.LibraryDirectory)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Count());

            foreach (ContentType type in types)
            {
                ContentTypeDescriptor descriptor = ContentTypeCatalog.Get(type);
                Assert.False(string.IsNullOrWhiteSpace(descriptor.ApiSegment));
                Assert.False(string.IsNullOrWhiteSpace(descriptor.CdnPrefix));
                Assert.False(string.IsNullOrWhiteSpace(descriptor.DisplayName));
                Assert.False(string.IsNullOrWhiteSpace(descriptor.LibraryTitle));
                Assert.Contains(descriptor.DefaultExtension, descriptor.FileExtensions);
                Assert.Equal(descriptor.ApiSegment, ContentApiSource.GetEndpointSegment(type));
                Assert.Equal(descriptor.CdnPrefix, CdnContentPaths.GetBucketPrefix(type));
            }

            Assert.True(ContentTypeCatalog.Get(ContentType.Map).ApiUsesPagedEnvelope);
            Assert.False(ContentTypeCatalog.Get(ContentType.Stage).ApiUsesPagedEnvelope);
            Assert.True(ContentTypeCatalog.Get(ContentType.Stage).ApiUsesJoinFiles);
            Assert.True(ContentTypeCatalog.Get(ContentType.Map).UsesArchiveLayout);
            Assert.True(ContentTypeCatalog.Get(ContentType.Stage).UsesStageLayout);
            Assert.True(ContentTypeCatalog.Get(ContentType.Map).UsesCdnListing);
            Assert.True(ContentTypeCatalog.Get(ContentType.Stage).UsesCdnListing);
            Assert.False(ContentTypeCatalog.Get(ContentType.Avatar).UsesCdnListing);
            Assert.False(ContentTypeCatalog.Get(ContentType.Playlist).UsesCdnListing);
            Assert.Equal("TracksCache", ContentTypeCatalog.Get(ContentType.Map).SynthDbTimestampTable);
            Assert.Equal("StagesCache", ContentTypeCatalog.Get(ContentType.Stage).SynthDbTimestampTable);
            Assert.Null(ContentTypeCatalog.Get(ContentType.Avatar).SynthDbTimestampTable);
            Assert.Null(ContentTypeCatalog.Get(ContentType.Playlist).SynthDbTimestampTable);
        }

        [Fact]
        public void GetLibraryDirectory_UsesClassicAvatarFallback()
        {
            string root = Path.Combine(Path.GetTempPath(), "srm-content-types-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path.Combine(root, "Avatars"));
            try
            {
                string avatars = ContentTypeCatalog.GetLibraryDirectory(ContentType.Avatar, root);
                Assert.Equal(Path.Combine(root, "Avatars"), avatars);

                Directory.CreateDirectory(Path.Combine(root, "CustomAvatars"));
                Assert.Equal(
                    Path.Combine(root, "CustomAvatars"),
                    ContentTypeCatalog.GetLibraryDirectory(ContentType.Avatar, root));
            }
            finally
            {
                Directory.Delete(root, recursive: true);
            }
        }

        [Fact]
        public void GetLibraryDirectoryCandidates_IncludesEveryPrimaryAndAlternateFolder()
        {
            string root = Path.Combine(Path.GetTempPath(), "srm-content-types-" + Guid.NewGuid().ToString("N"));
            string[] candidates = ContentTypeCatalog.GetLibraryDirectoryCandidates(root).ToArray();

            Assert.Contains(Path.Combine(root, "CustomSongs"), candidates);
            Assert.Contains(Path.Combine(root, "CustomStages"), candidates);
            Assert.Contains(Path.Combine(root, "CustomAvatars"), candidates);
            Assert.Contains(Path.Combine(root, "Avatars"), candidates);
            Assert.Contains(Path.Combine(root, "CustomPlaylists"), candidates);
        }
    }
}
