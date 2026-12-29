using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using SynthRiderzManager.Core.Models;

namespace SynthRiderzManager.Core
{
    /// <summary>
    /// Per-type facts that every content pipeline needs. Commands should resolve these
    /// through <see cref="ContentTypeCatalog"/> instead of branching on <see cref="ContentType"/>.
    /// </summary>
    public sealed record ContentTypeDescriptor(
        ContentType Type,
        string ApiSegment,
        string CdnPrefix,
        string DisplayName,
        string LibraryDirectory,
        string LibraryTitle,
        string DefaultExtension,
        IReadOnlyList<string> FileExtensions,
        bool ApiUsesPagedEnvelope = false,
        bool ApiUsesJoinFiles = false,
        bool UsesCdnListing = false,
        bool UsesArchiveLayout = false,
        bool UsesStageLayout = false,
        string? SynthDbTimestampTable = null,
        string? AlternateLibraryDirectory = null)
    {
        public string DisplayNameLower => DisplayName.ToLowerInvariant();
    }

    public static class ContentTypeCatalog
    {
        private static readonly IReadOnlyList<ContentTypeDescriptor> Descriptors = new[]
        {
            new ContentTypeDescriptor(
                ContentType.Map,
                ApiSegment: "beatmaps",
                CdnPrefix: "beatmaps",
                DisplayName: "Beatmap",
                LibraryDirectory: "CustomSongs",
                LibraryTitle: "Custom songs",
                DefaultExtension: ".synth",
                FileExtensions: new[] { ".synth" },
                ApiUsesPagedEnvelope: true,
                UsesCdnListing: true,
                UsesArchiveLayout: true,
                SynthDbTimestampTable: "TracksCache"),
            new ContentTypeDescriptor(
                ContentType.Stage,
                ApiSegment: "models/stages",
                CdnPrefix: "models/stages",
                DisplayName: "Stage",
                LibraryDirectory: "CustomStages",
                LibraryTitle: "Custom stages",
                DefaultExtension: ".stage",
                FileExtensions: new[]
                {
                    ".stage", ".stagequest", ".spinstage", ".spinstagequest", ".stagedroid",
                },
                ApiUsesJoinFiles: true,
                UsesCdnListing: true,
                UsesStageLayout: true,
                SynthDbTimestampTable: "StagesCache"),
            new ContentTypeDescriptor(
                ContentType.Avatar,
                ApiSegment: "models/avatars",
                CdnPrefix: "models/avatars",
                DisplayName: "Avatar",
                LibraryDirectory: "CustomAvatars",
                LibraryTitle: "Custom avatars",
                AlternateLibraryDirectory: "Avatars",
                DefaultExtension: ".vrm",
                FileExtensions: new[] { ".vrm", ".avatar", ".avtr" }),
            new ContentTypeDescriptor(
                ContentType.Playlist,
                ApiSegment: "playlists",
                CdnPrefix: "playlists",
                DisplayName: "Playlist",
                LibraryDirectory: "CustomPlaylists",
                LibraryTitle: "Custom playlists",
                DefaultExtension: ".playlist",
                FileExtensions: new[] { ".playlist" }),
        };

        private static readonly IReadOnlyDictionary<ContentType, ContentTypeDescriptor> ByType =
            Descriptors.ToDictionary(descriptor => descriptor.Type);

        public static IReadOnlyList<ContentTypeDescriptor> All => Descriptors;

        public static ContentTypeDescriptor Get(ContentType type) =>
            ByType.TryGetValue(type, out ContentTypeDescriptor? descriptor)
                ? descriptor
                : throw new ArgumentOutOfRangeException(nameof(type), type, "Unknown content type");

        public static string GetLibraryDirectory(ContentType type, string contentRoot)
        {
            ContentTypeDescriptor descriptor = Get(type);
            string primary = Path.Join(contentRoot, descriptor.LibraryDirectory);
            if (!string.IsNullOrWhiteSpace(descriptor.AlternateLibraryDirectory) &&
                !Directory.Exists(primary))
            {
                string alternate = Path.Join(contentRoot, descriptor.AlternateLibraryDirectory);
                if (Directory.Exists(alternate))
                {
                    return alternate;
                }
            }
            return primary;
        }

        public static IEnumerable<string> GetLibraryDirectoryCandidates(string contentRoot)
        {
            foreach (ContentTypeDescriptor descriptor in Descriptors)
            {
                yield return Path.Join(contentRoot, descriptor.LibraryDirectory);
                if (!string.IsNullOrWhiteSpace(descriptor.AlternateLibraryDirectory))
                {
                    yield return Path.Join(contentRoot, descriptor.AlternateLibraryDirectory);
                }
            }
        }

        public static bool UsesSynthDbTimestamps(ContentType type) =>
            !string.IsNullOrWhiteSpace(Get(type).SynthDbTimestampTable);
    }
}
