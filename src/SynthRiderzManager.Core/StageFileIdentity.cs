using System;
using System.IO;
using System.Text.RegularExpressions;

namespace SynthRiderzManager.Core
{
    /// <summary>
    /// The Synth Riders stage template used to build a file. This is separate from the
    /// stage's own version number.
    /// </summary>
    public enum StageTemplateVersion
    {
        Unknown = 0,
        V1 = 1,
        V2 = 2,
    }

    public readonly record struct StageFileParts(
        int Version,
        string Platform,
        string? Variant,
        string Extension,
        bool IsSpinMode);

    public static class StageFileIdentity
    {
        public static readonly DateTime LegacyV1NewestUploadUtc =
            new(2023, 4, 1, 23, 59, 59, DateTimeKind.Utc);
        public static readonly DateTime V2OldestUploadUtc =
            new(2023, 10, 31, 0, 0, 0, DateTimeKind.Utc);

        private static readonly Regex VersionTailRegex = new(
            @"(?:^|[-_])v(?<version>\d+)(?<tail>.*)$",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        public static StageFileParts Parse(string? fileName, int fallbackVersion)
        {
            string extension = Path.GetExtension(fileName ?? "").ToLowerInvariant();
            bool isSpinMode = extension is ".spinstage" or ".spinstagequest";
            string platform = extension switch
            {
                ".stagequest" or ".spinstagequest" or ".stagedroid" => "Quest",
                _ => "PC",
            };
            if (extension is not (".stage" or ".stagequest" or ".spinstage" or
                ".spinstagequest" or ".stagedroid"))
            {
                extension = ".stage";
            }

            int version = MapVersionHelper.GetFileVersion(fileName ?? "") ?? fallbackVersion;
            string? variant = null;
            string stem = Path.GetFileNameWithoutExtension(fileName ?? "");
            Match embeddedVersion = Regex.Match(
                stem,
                @"\s+\(v(?<version>\d+)\)\s+by\s+",
                RegexOptions.IgnoreCase);
            if (!embeddedVersion.Success)
            {
                embeddedVersion = Regex.Match(
                    stem,
                    @"\s+v(?<version>\d+)\s+by\s+",
                    RegexOptions.IgnoreCase);
            }
            if (embeddedVersion.Success &&
                int.TryParse(embeddedVersion.Groups["version"].Value, out int embedded))
            {
                version = embedded;
            }
            else
            {
                Match match = VersionTailRegex.Match(stem);
                if (!match.Success)
                {
                    match = Regex.Match(
                        stem,
                        @"v(?<version>\d+)$",
                        RegexOptions.IgnoreCase);
                }
                if (match.Success && int.TryParse(match.Groups["version"].Value, out int parsedVersion))
                {
                    version = parsedVersion;
                    string tail = match.Groups["tail"].Success
                        ? match.Groups["tail"].Value.Trim('-', '_', '.')
                        : "";
                    foreach (string token in new[] { "Spin-Mode", "Spin Mode", "spin" })
                    {
                        tail = Regex.Replace(
                            tail,
                            $@"(?:^|[-_]){Regex.Escape(token)}(?:$|[-_])",
                            "-",
                            RegexOptions.IgnoreCase);
                    }
                    variant = ContentFileNameBuilder.Slug(tail);
                    if (variant.Length == 0)
                    {
                        variant = null;
                    }
                }
            }

            return new StageFileParts(version, platform, variant, extension, isSpinMode);
        }

        public static StageTemplateVersion ResolveTemplate(
            bool? apiLegacy,
            string? fileName,
            DateTime? uploadedAtUtc,
            bool isCurrentApiFile,
            out string source)
        {
            if (isCurrentApiFile && apiLegacy.HasValue)
            {
                source = "api";
                return apiLegacy.Value ? StageTemplateVersion.V1 : StageTemplateVersion.V2;
            }

            StageTemplateVersion inferred = InferFromFile(fileName, uploadedAtUtc, out source);
            if (inferred != StageTemplateVersion.Unknown)
            {
                return inferred;
            }

            if (apiLegacy.HasValue)
            {
                source = "api";
                return apiLegacy.Value ? StageTemplateVersion.V1 : StageTemplateVersion.V2;
            }

            return StageTemplateVersion.Unknown;
        }

        public static StageTemplateVersion InferFromFile(
            string? fileName,
            DateTime? uploadedAtUtc,
            out string source)
        {
            string extension = Path.GetExtension(fileName ?? "").ToLowerInvariant();
            if (Regex.IsMatch(fileName ?? "", @"\(Remastered\s+v2\)", RegexOptions.IgnoreCase))
            {
                source = "filename";
                return StageTemplateVersion.V2;
            }
            if (Regex.IsMatch(fileName ?? "", @"\(Legacy\s+v1\)", RegexOptions.IgnoreCase))
            {
                source = "filename";
                return StageTemplateVersion.V1;
            }
            if (extension is ".spinstage" or ".stagequest" or ".spinstagequest")
            {
                source = "extension";
                return StageTemplateVersion.V1;
            }
            if (extension == ".stagedroid")
            {
                source = "extension";
                return StageTemplateVersion.V2;
            }

            if (uploadedAtUtc.HasValue)
            {
                DateTime uploadDate = uploadedAtUtc.Value.ToUniversalTime().Date;
                if (uploadDate <= LegacyV1NewestUploadUtc.Date)
                {
                    source = "upload-date";
                    return StageTemplateVersion.V1;
                }
                if (uploadDate >= V2OldestUploadUtc.Date)
                {
                    source = "upload-date";
                    return StageTemplateVersion.V2;
                }
            }

            source = "unknown";
            return StageTemplateVersion.Unknown;
        }

        public static string Label(StageTemplateVersion version) => version switch
        {
            StageTemplateVersion.V1 => "v1",
            StageTemplateVersion.V2 => "v2",
            _ => "unknown",
        };
    }
}
