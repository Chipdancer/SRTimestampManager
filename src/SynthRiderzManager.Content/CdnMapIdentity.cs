using System;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using SynthRiderzManager.Core.Models;

namespace SynthRiderzManager.Content
{
    /// <summary>
    /// Parses a CDN map filename into the Z ID, version, and the mapper and song
    /// portions used to reject a file stored under the wrong map ID.
    /// </summary>
    public readonly record struct CdnMapIdentity(
        int MapId,
        int Version,
        bool IsDraft,
        string SongKey,
        string MapperKey)
    {
        private static readonly Regex VersionPrefixRegex = new(
            @"^v(?<version>\d+)-",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex ContentHashSuffixRegex = new(
            @"-[0-9a-f]{32}$",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        public static CdnMapIdentity Parse(string fileName, string? knownMapper = null)
        {
            string name = Path.GetFileNameWithoutExtension(fileName);
            bool isDraft = name.StartsWith("DRAFT-", StringComparison.OrdinalIgnoreCase);
            if (isDraft)
            {
                name = name["DRAFT-".Length..];
            }

            int mapId = 0;
            int version = 1;
            int separator = name.IndexOf('-');
            if (separator > 0 && int.TryParse(name[..separator], out int parsedId))
            {
                mapId = parsedId;
                name = name[(separator + 1)..];
            }

            Match versionMatch = VersionPrefixRegex.Match(name);
            if (versionMatch.Success &&
                int.TryParse(
                    versionMatch.Groups["version"].Value,
                    NumberStyles.None,
                    CultureInfo.InvariantCulture,
                    out int parsedVersion))
            {
                version = parsedVersion;
                name = name[versionMatch.Length..];
            }

            name = ContentHashSuffixRegex.Replace(name, "");
            string bodyKey = NormalizeKey(name);
            string mapperKey = NormalizeKey(knownMapper);
            if (mapperKey.Length > 0 &&
                bodyKey.EndsWith(mapperKey, StringComparison.Ordinal))
            {
                return new CdnMapIdentity(
                    mapId,
                    version,
                    isDraft,
                    bodyKey[..^mapperKey.Length],
                    mapperKey);
            }

            return new CdnMapIdentity(mapId, version, isDraft, bodyKey, "");
        }

        public static bool IsSameMap(MapItem map, string fileName)
        {
            if (!string.IsNullOrWhiteSpace(map.filename))
            {
                CdnMapIdentity expected = Parse(map.filename, map.mapper);
                CdnMapIdentity actual = Parse(fileName, map.mapper);
                return string.Equals(actual.SongKey, expected.SongKey, StringComparison.Ordinal) &&
                    (expected.MapperKey.Length == 0 ||
                     string.Equals(actual.MapperKey, expected.MapperKey, StringComparison.Ordinal));
            }

            string mapperKey = NormalizeKey(map.mapper);
            return mapperKey.Length == 0 ||
                string.Equals(
                    Parse(fileName, map.mapper).MapperKey,
                    mapperKey,
                    StringComparison.Ordinal);
        }

        public static string NormalizeKey(string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return "";
            }

            string decomposed = value.Normalize(NormalizationForm.FormD);
            var builder = new StringBuilder(decomposed.Length);
            foreach (char character in decomposed)
            {
                UnicodeCategory category = CharUnicodeInfo.GetUnicodeCategory(character);
                if (category is UnicodeCategory.NonSpacingMark or
                    UnicodeCategory.SpacingCombiningMark or
                    UnicodeCategory.EnclosingMark)
                {
                    continue;
                }

                if (char.IsLetterOrDigit(character))
                {
                    builder.Append(char.ToLowerInvariant(character));
                }
            }

            return builder.ToString();
        }
    }
}
