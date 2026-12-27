using System;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using SynthRiderzManager.Core.Models;

namespace SynthRiderzManager.Core
{
    /// <summary>
    /// Builds the managed-library filename from site metadata. Non-map files use the
    /// same ID-first ordering as Z map files, with spaces and punctuation reduced to
    /// hyphens.
    /// </summary>
    public static class ContentFileNameBuilder
    {
        private static readonly Regex AmpersandRegex = new(@"\s*&\s*", RegexOptions.Compiled);
        private static readonly Regex SeparatorRegex = new(@"-+", RegexOptions.Compiled);

        public static string Build(
            ContentType type,
            int id,
            string? name,
            string? author,
            int version,
            string? sourceFileName)
        {
            if (type == ContentType.Map)
            {
                throw new ArgumentException("Map filenames come from the Z API.", nameof(type));
            }

            string normalizedSource = NormalizeSourceFileName(sourceFileName);
            string extension = ChooseExtension(type, normalizedSource);
            string nameKey = Slug(name);
            if (nameKey.Length == 0)
            {
                nameKey = Slug(Path.GetFileNameWithoutExtension(normalizedSource));
            }
            if (nameKey.Length == 0)
            {
                nameKey = DefaultName(type);
            }

            string authorKey = Slug(author);
            return type switch
            {
                ContentType.Stage => BuildStage(
                    id,
                    nameKey,
                    version,
                    normalizedSource,
                    extension),
                ContentType.Avatar => Join(id, nameKey, authorKey) + extension,
                ContentType.Playlist => Join(id, nameKey, authorKey) + extension,
                _ => throw new ArgumentOutOfRangeException(nameof(type), type, "Unknown content type"),
            };
        }

        public static string Build(
            ContentType type,
            ContentItem item,
            string? sourceFileName = null)
        {
            ArgumentNullException.ThrowIfNull(item);
            return Build(
                type,
                item.id,
                item.name,
                item.user?.username,
                item.version,
                sourceFileName ?? item.filename_original ?? item.filename);
        }

        public static string Build(
            ContentType type,
            ContentMetadataSnapshot metadata,
            string? sourceFileName = null)
        {
            ArgumentNullException.ThrowIfNull(metadata);
            return Build(
                type,
                metadata.SiteId,
                metadata.Name,
                metadata.Username,
                metadata.SiteVersion,
                sourceFileName ?? metadata.FilenameOriginal ?? metadata.Filename);
        }

        public static string Slug(string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return "";
            }

            string text = AmpersandRegex.Replace(value.Trim(), " and ");
            string decomposed = text.Normalize(NormalizationForm.FormD);
            var builder = new StringBuilder(decomposed.Length);
            bool previousWasSeparator = false;
            foreach (char character in decomposed)
            {
                System.Globalization.UnicodeCategory category =
                    System.Globalization.CharUnicodeInfo.GetUnicodeCategory(character);
                if (category is System.Globalization.UnicodeCategory.NonSpacingMark or
                    System.Globalization.UnicodeCategory.SpacingCombiningMark or
                    System.Globalization.UnicodeCategory.EnclosingMark)
                {
                    continue;
                }

                if (char.IsLetterOrDigit(character))
                {
                    builder.Append(character);
                    previousWasSeparator = false;
                }
                else if (!previousWasSeparator && builder.Length > 0)
                {
                    builder.Append('-');
                    previousWasSeparator = true;
                }
            }

            string slug = SeparatorRegex.Replace(builder.ToString(), "-").Trim('-');
            return slug.Length <= 96 ? slug : slug[..96].Trim('-');
        }

        private static string BuildStage(
            int id,
            string nameKey,
            int version,
            string? sourceFileName,
            string extension)
        {
            StageFileParts parts = StageFileIdentity.Parse(sourceFileName, version);
            var suffix = new StringBuilder();
            if (!string.IsNullOrWhiteSpace(parts.Variant))
            {
                suffix.Append('-').Append(Slug(parts.Variant));
            }
            if (parts.IsSpinMode)
            {
                suffix.Append("-Spin-Mode");
            }

            string versionPart = parts.Version > 0 ? $"-v{parts.Version}" : "";
            return $"{id}-{nameKey}-{parts.Platform}{versionPart}{suffix}{extension}";
        }

        private static string Join(int id, params string[] parts)
        {
            var values = new System.Collections.Generic.List<string> { id.ToString() };
            foreach (string part in parts)
            {
                if (!string.IsNullOrWhiteSpace(part))
                {
                    values.Add(part);
                }
            }
            return string.Join('-', values);
        }

        public static string NormalizeSourceFileName(string? sourceFileName)
        {
            if (string.IsNullOrWhiteSpace(sourceFileName))
            {
                return "";
            }

            string value = sourceFileName.Replace('\\', '/');
            try
            {
                value = Uri.UnescapeDataString(value);
            }
            catch (UriFormatException)
            {
            }
            return Path.GetFileName(value);
        }

        private static string ChooseExtension(ContentType type, string? sourceFileName)
        {
            string extension = Path.GetExtension(sourceFileName ?? "").ToLowerInvariant();
            if (extension.Length > 0 &&
                ContentFileExtensions.IsAllowed(type, "file" + extension))
            {
                return extension;
            }

            return type switch
            {
                ContentType.Stage => ".stage",
                ContentType.Avatar => ".vrm",
                ContentType.Playlist => ".playlist",
                _ => throw new ArgumentOutOfRangeException(nameof(type), type, "Unknown content type"),
            };
        }

        private static string DefaultName(ContentType type) => type switch
        {
            ContentType.Stage => "stage",
            ContentType.Avatar => "avatar",
            ContentType.Playlist => "playlist",
            _ => "content",
        };
    }
}
