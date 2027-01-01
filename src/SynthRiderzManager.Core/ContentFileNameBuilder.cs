using System;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using SynthRiderzManager.Core.Models;

namespace SynthRiderzManager.Core
{
    /// <summary>
    /// Builds the managed-library filename from site metadata. Stage names keep the
    /// title, creator, stage ID, and template version in a human-readable form; avatars
    /// and playlists keep the ID-first Z ordering with punctuation reduced to hyphens.
    /// </summary>
    public static class ContentFileNameBuilder
    {
        private static readonly Regex AmpersandRegex = new(@"\s*&\s*", RegexOptions.Compiled);
        private static readonly Regex SeparatorRegex = new(@"-+", RegexOptions.Compiled);
        private static readonly Regex WhitespaceRegex = new(@"\s+", RegexOptions.Compiled);

        public static string Build(
            ContentType type,
            int id,
            string? name,
            string? author,
            int version,
            string? sourceFileName,
            bool? includeStageVersion = null,
            StageTemplateVersion stageTemplate = StageTemplateVersion.Unknown)
        {
            if (ContentTypeCatalog.Get(type).UsesArchiveLayout)
            {
                throw new ArgumentException("Map filenames come from the Z API.", nameof(type));
            }

            string normalizedSource = NormalizeSourceFileName(sourceFileName);
            string extension = ChooseExtension(type, normalizedSource);
            if (ContentTypeCatalog.Get(type).UsesStageLayout)
            {
                return BuildStage(
                    id,
                    name,
                    author,
                    version,
                    normalizedSource,
                    extension,
                    includeStageVersion,
                    stageTemplate);
            }

            string nameKey = Slug(CleanPlaceholder(name));
            if (nameKey.Length == 0)
            {
                nameKey = Slug(StripPlaceholderPrefix(
                    Path.GetFileNameWithoutExtension(normalizedSource)));
            }
            if (nameKey.Length == 0)
            {
                nameKey = DefaultName(type);
            }

            string authorKey = Slug(CleanPlaceholder(author));
            return Join(id, nameKey, authorKey) + extension;
        }

        public static string Build(
            ContentType type,
            ContentItem item,
            string? sourceFileName = null)
        {
            ArgumentNullException.ThrowIfNull(item);
            string source = sourceFileName ?? item.filename_original ?? item.filename ?? "";
            bool? includeStageVersion = null;
            StageTemplateVersion stageTemplate = StageTemplateVersion.Unknown;
            if (item is StageItem stage)
            {
                int maxVersion = (stage.files ?? new System.Collections.Generic.List<StageFileReference>())
                    .Concat(stage.latest_files ?? new System.Collections.Generic.List<StageFileReference>())
                    .Select(file => file.version)
                    .DefaultIfEmpty(0)
                    .Max();
                includeStageVersion = maxVersion > 1;
                stageTemplate = StageFileIdentity.ResolveTemplate(
                    stage.legacy,
                    source,
                    item.GetBestAvailableTimestampUtc(),
                    isCurrentApiFile: true,
                    out _);
            }

            return Build(
                type,
                item.id,
                item.name,
                item.user?.username,
                item.version,
                source,
                includeStageVersion,
                stageTemplate);
        }

        public static string Build(
            ContentType type,
            ContentMetadataSnapshot metadata,
            string? sourceFileName = null)
        {
            ArgumentNullException.ThrowIfNull(metadata);
            string source = sourceFileName ?? metadata.FilenameOriginal ?? metadata.Filename ?? "";
            StageFileParts parts = StageFileIdentity.Parse(source, metadata.SiteVersion);
            return Build(
                type,
                metadata.SiteId,
                metadata.Name,
                metadata.Username,
                metadata.SiteVersion,
                source,
                includeStageVersion: parts.Version > 1,
                metadata.StageTemplateVersion);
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
            string? name,
            string? author,
            int version,
            string? sourceFileName,
            string extension,
            bool? includeStageVersion,
            StageTemplateVersion stageTemplate)
        {
            StageFileParts parts = StageFileIdentity.Parse(sourceFileName, version);
            int releaseVersion = parts.Version > 0 ? parts.Version : version;
            bool showVersion = includeStageVersion ?? releaseVersion > 1;

            string title = SanitizeFileNamePart(CleanPlaceholder(name));
            if (title.Length == 0)
            {
                title = SanitizeFileNamePart(StripPlaceholderPrefix(
                    Path.GetFileNameWithoutExtension(sourceFileName)));
            }
            if (title.Length == 0)
            {
                title = DefaultName(ContentType.Stage);
            }

            string creator = SanitizeFileNamePart(CleanPlaceholder(author));
            string versionPart = showVersion && releaseVersion > 0
                ? $" (v{releaseVersion})"
                : "";
            string creatorPart = creator.Length > 0 ? $" by {creator}" : "";
            string template = StageTemplateLabel(parts, stageTemplate);
            return $"{title}{versionPart}{creatorPart} (#{id}) ({template}){extension}";
        }

        private static string StageTemplateLabel(
            StageFileParts parts,
            StageTemplateVersion stageTemplate)
        {
            if (parts.Extension is ".spinstage" or ".stagequest" or ".spinstagequest")
            {
                return "Legacy v1";
            }
            if (parts.Extension == ".stagedroid")
            {
                return "Remastered v2";
            }
            if (stageTemplate == StageTemplateVersion.V1)
            {
                return "Legacy v1";
            }
            if (stageTemplate == StageTemplateVersion.V2)
            {
                return "Remastered v2";
            }

            return parts.Version > 1 ? "Remastered v2" : "Legacy v1";
        }

        private static string? CleanPlaceholder(string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return null;
            }

            string trimmed = value.Trim();
            return trimmed.Equals("undefined", StringComparison.OrdinalIgnoreCase) ||
                trimmed.Equals("null", StringComparison.OrdinalIgnoreCase)
                ? null
                : trimmed;
        }

        private static string StripPlaceholderPrefix(string? fileName)
        {
            const string placeholder = "undefined-";
            string value = fileName ?? "";
            while (value.StartsWith(placeholder, StringComparison.OrdinalIgnoreCase) &&
                value.Length > placeholder.Length)
            {
                value = value[placeholder.Length..];
            }
            return value;
        }

        private static string SanitizeFileNamePart(string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return "";
            }

            var builder = new StringBuilder(value.Length);
            foreach (char character in value.Trim())
            {
                bool invalid = char.IsControl(character) ||
                    character is '<' or '>' or ':' or '"' or '/' or '\\' or '|' or '?' or '*';
                builder.Append(invalid ? '-' : character);
            }

            string cleaned = WhitespaceRegex.Replace(builder.ToString(), " ").Trim(' ', '.');
            return cleaned.Length <= 120 ? cleaned : cleaned[..120].TrimEnd(' ', '.');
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

            return ContentTypeCatalog.Get(type).DefaultExtension;
        }

        private static string DefaultName(ContentType type) =>
            ContentTypeCatalog.Get(type).DisplayNameLower;
    }
}
