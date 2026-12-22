using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace SynthRiderzManager.Core.Models
{
    public enum SongMarkerStatus
    {
        Published,
        Unpublished,
        Removed,
        Draft,
        NotOnSite,
    }

    /// <summary>
    /// The compact marker appended to SynthDB song names. The game only shows 21 characters
    /// in its scrolling list, so the marker is a short status token plus ID, an optional
    /// version, and optional Automapper / Beat Saber Convert flags. Published Z maps use a
    /// <c>Z-</c> prefix; unidentified drafts use a bare <c>DRAFT</c> suffix.
    /// </summary>
    public sealed record SongMarker(
        SongMarkerStatus Status,
        int MapId,
        int? Version,
        bool Automapper,
        bool BeatSaberConvert)
    {
        private static readonly Regex NewIdRegex = new(
            @"^(?<status>Z-|U-|R-|Dr)(?<id>\d+)(?:v(?<version>\d+))?(?<flags>-ABS|-A|-BS)?$",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly Regex DraftOnlyRegex = new(
            @"^DRAFT$",
            RegexOptions.Compiled);

        private static readonly Regex PublishedIdRegex = new(
            @"^(?<id>\d+)(?:v(?<version>\d+))?(?<flags>-ABS|-A|-BS)?$",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly Regex NotOnSiteRegex = new(
            @"^!Z!$",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly Regex CompactRegex = new(
            @"^\((?<status>[ZURD])(?<id>\d+)(?:v(?<version>\d+))?(?<a>A)?(?: BS)?\)$",
            RegexOptions.Compiled);

        private static readonly Regex NumericRegex = new(
            @"^\((?<id>\d+)\)$",
            RegexOptions.Compiled);

        private static readonly Regex VersionedNumericRegex = new(
            @"^\((?<id>\d+) VERSION (?<version>\d+)(?<flags>[^()]*)\)$",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly Regex StatusPrefixRegex = new(
            @"^\((?<status>REMOVED DRAFT|UNPUBLISHED DRAFT|REMOVED|UNPUBLISHED|DRAFT)\s+" +
            @"(?<id>\d+)(?:\s+v(?<version>\d+))?(?<flags>[^()]*)\)$",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        internal static readonly Regex MarkerRegex = new(
            @"\((?:[^()]*\b(?:DRAFT|REMOVED|UNPUBLISHED|AUTOMAPPER|BEAT SABER CONVERT|VERSION)\b[^()]*" +
            @"|[ZURD][1-9]\d*(?:v\d+)?(?:A)?(?: BS)?|[1-9]\d*)\)" +
            @"|(?<!\S)(?:Z-|U-|R-)[1-9]\d*(?:v\d+)?(?:-ABS|-A|-BS)?(?!\S)" +
            @"|(?<!\S)Dr[1-9]\d*(?:v\d+)?(?:-ABS|-A|-BS)?(?!\S)" +
            @"|(?<!\S)!Z!(?!\S)" +
            @"|(?-i:(?<!\S)DRAFT$)",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        public const int MaxSongNameLength = 21;

        public static string AppendToTitle(string title, string marker)
        {
            if (string.IsNullOrEmpty(marker))
            {
                return title;
            }

            int available = Math.Max(0, MaxSongNameLength - marker.Length);
            string trimmedTitle = title.Length > available
                ? title[..available].TrimEnd()
                : title;
            string result = trimmedTitle + marker;
            return result.Length > MaxSongNameLength
                ? result[..MaxSongNameLength]
                : result;
        }

        public string Format()
        {
            if (Status == SongMarkerStatus.NotOnSite)
            {
                return " !Z!";
            }
            if (Status == SongMarkerStatus.Draft && MapId <= 0)
            {
                return " DRAFT";
            }
            if (MapId <= 0)
            {
                return "";
            }

            string token = Status switch
            {
                SongMarkerStatus.Published => $"Z-{MapId}",
                SongMarkerStatus.Unpublished => $"U-{MapId}",
                SongMarkerStatus.Removed => $"R-{MapId}",
                SongMarkerStatus.Draft => $"Dr{MapId}",
                _ => throw new ArgumentOutOfRangeException(nameof(Status)),
            };
            string version = Version is > 0 ? $"v{Version.Value}" : "";
            string flags = (Automapper, BeatSaberConvert) switch
            {
                (true, true) => "-ABS",
                (true, false) => "-A",
                (false, true) => "-BS",
                _ => "",
            };
            return $" {token}{version}{flags}";
        }

        public static bool TryParse(string? value, out SongMarker? marker)
        {
            marker = null;
            if (string.IsNullOrWhiteSpace(value))
            {
                return false;
            }

            string text = value.Trim();
            if (NotOnSiteRegex.IsMatch(text))
            {
                marker = new SongMarker(SongMarkerStatus.NotOnSite, 0, null, false, false);
                return true;
            }

            if (DraftOnlyRegex.IsMatch(text))
            {
                marker = new SongMarker(SongMarkerStatus.Draft, 0, null, false, false);
                return true;
            }

            Match newId = NewIdRegex.Match(text);
            if (newId.Success)
            {
                marker = CreateNew(
                    newId.Groups["status"].Value,
                    newId.Groups["id"].Value,
                    newId.Groups["version"].Value,
                    newId.Groups["flags"].Value);
                return marker != null;
            }

            Match published = PublishedIdRegex.Match(text);
            if (published.Success)
            {
                marker = CreateNew(
                    "Z",
                    published.Groups["id"].Value,
                    published.Groups["version"].Value,
                    published.Groups["flags"].Value);
                return marker != null;
            }

            Match compact = CompactRegex.Match(text);
            if (compact.Success)
            {
                marker = Create(
                    compact.Groups["status"].Value,
                    compact.Groups["id"].Value,
                    compact.Groups["version"].Value,
                    compact.Groups["a"].Success,
                    text.Contains(" BS)", StringComparison.Ordinal));
                return marker != null;
            }

            Match numeric = NumericRegex.Match(text);
            if (numeric.Success)
            {
                marker = Create("Z", numeric.Groups["id"].Value, "", false, false);
                return marker != null;
            }

            Match versioned = VersionedNumericRegex.Match(text);
            if (versioned.Success)
            {
                string flags = versioned.Groups["flags"].Value;
                marker = Create(
                    "Z",
                    versioned.Groups["id"].Value,
                    versioned.Groups["version"].Value,
                    flags.Contains("AUTOMAPPER", StringComparison.OrdinalIgnoreCase),
                    flags.Contains("BEAT SABER CONVERT", StringComparison.OrdinalIgnoreCase));
                return marker != null;
            }

            Match statusPrefixed = StatusPrefixRegex.Match(text);
            if (statusPrefixed.Success)
            {
                string status = statusPrefixed.Groups["status"].Value.ToUpperInvariant() switch
                {
                    "DRAFT" => "D",
                    "REMOVED DRAFT" => "D",
                    "UNPUBLISHED DRAFT" => "D",
                    "REMOVED" => "R",
                    "UNPUBLISHED" => "U",
                    _ => "Z",
                };
                string flags = statusPrefixed.Groups["flags"].Value;
                marker = Create(
                    status,
                    statusPrefixed.Groups["id"].Value,
                    statusPrefixed.Groups["version"].Value,
                    flags.Contains("AUTOMAPPER", StringComparison.OrdinalIgnoreCase),
                    flags.Contains("BEAT SABER CONVERT", StringComparison.OrdinalIgnoreCase));
                return marker != null;
            }

            return false;
        }

        public static bool ContainsAutomapper(string? songName) =>
            Matches(songName).Any(match =>
                match.Contains("AUTOMAPPER", StringComparison.OrdinalIgnoreCase) ||
                (TryParse(match, out SongMarker? marker) && marker!.Automapper));

        public static bool ContainsBeatSaberConvert(string? songName) =>
            Matches(songName).Any(match =>
                match.Contains("BEAT SABER CONVERT", StringComparison.OrdinalIgnoreCase) ||
                (TryParse(match, out SongMarker? marker) && marker!.BeatSaberConvert));

        public static List<string> GetMarkers(string? songName) =>
            Matches(songName)
                .Where(match => TryParse(match, out _))
                .Select(match => Regex.Replace(match.Trim(), @"\s+", " "))
                .ToList();

        public static string Strip(string? songName, int fallbackMapId = 0)
        {
            if (string.IsNullOrWhiteSpace(songName))
            {
                return "";
            }

            string stripped = MarkerRegex.Replace(songName, " ");
            if (fallbackMapId > 0)
            {
                stripped = Regex.Replace(
                    stripped,
                    $@"(?<!\S){fallbackMapId}(?:v\d+)?(?:-ABS|-A|-BS)?\s*$",
                    " ",
                    RegexOptions.IgnoreCase);
            }
            return Regex.Replace(stripped, @"\s+", " ").Trim();
        }

        private static IEnumerable<string> Matches(string? songName) =>
            MarkerRegex.Matches(songName ?? "")
                .Cast<Match>()
                .Select(match => match.Value);

        private static SongMarker? CreateNew(
            string status,
            string id,
            string version,
            string flags)
        {
            if (!int.TryParse(id, out int mapId) || mapId <= 0)
            {
                return null;
            }

            int? parsedVersion = int.TryParse(version, out int value) && value > 0
                ? value
                : null;
            SongMarkerStatus parsedStatus = status.ToUpperInvariant() switch
            {
                "Z-" => SongMarkerStatus.Published,
                "U-" => SongMarkerStatus.Unpublished,
                "R-" => SongMarkerStatus.Removed,
                "DR" => SongMarkerStatus.Draft,
                _ => SongMarkerStatus.Published,
            };
            string normalizedFlags = flags.ToUpperInvariant();
            bool automapper = normalizedFlags.Contains('A');
            bool beatSaberConvert = normalizedFlags.Contains("BS", StringComparison.Ordinal);
            return new SongMarker(
                parsedStatus,
                mapId,
                parsedVersion,
                automapper,
                beatSaberConvert);
        }

        private static SongMarker? Create(
            string status,
            string id,
            string version,
            bool automapper,
            bool beatSaberConvert)
        {
            if (!int.TryParse(id, out int mapId) || mapId <= 0)
            {
                return null;
            }

            int? parsedVersion = int.TryParse(version, out int value) && value > 0
                ? value
                : null;
            SongMarkerStatus parsedStatus = status.ToUpperInvariant() switch
            {
                "U" => SongMarkerStatus.Unpublished,
                "R" => SongMarkerStatus.Removed,
                "D" => SongMarkerStatus.Draft,
                _ => SongMarkerStatus.Published,
            };
            return new SongMarker(parsedStatus, mapId, parsedVersion, automapper, beatSaberConvert);
        }
    }
}
