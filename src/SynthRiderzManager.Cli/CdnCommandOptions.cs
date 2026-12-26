using SynthRiderzManager.Content;
using SynthRiderzManager.Core;
using SynthRiderzManager.Core.Models;

namespace SynthRiderzManager.Cli;

internal sealed class CdnCommandOptions
{
    public bool Install { get; private set; }

    public ContentType ContentType { get; private set; } = ContentType.Map;

    public List<ContentType> ContentTypes { get; } = new();

    public bool AllTypes { get; private set; }

    public string? Directory { get; private set; }

    public string? SourceDirectory { get; private set; }

    public bool DryRun { get; private set; }

    public bool Overwrite { get; private set; }

    public bool AllVersions { get; private set; }

    public bool IncludeDrafts { get; private set; }

    public bool IncludeUnpublished { get; private set; }

    public bool VerifyEtag { get; private set; }

    public bool Raw { get; private set; }

    public bool Verbose { get; private set; }

    public int? StartId { get; private set; }

    public int? EndId { get; private set; }

    public int MaxConcurrentDownloads { get; private set; } = 4;

    public int TimeoutSeconds { get; private set; } = 120;

    internal static readonly ContentType[] AllContentTypes =
    {
        ContentType.Map,
        ContentType.Stage,
        ContentType.Avatar,
        ContentType.Playlist,
    };

    internal static bool TryParse(
        string[] args,
        CliArgumentErrors errors,
        out CdnCommandOptions? options)
    {
        options = null;
        if (args.Length == 0)
        {
            errors.MissingRequired("install|mirror");
            return false;
        }

        string mode = args[0].ToLowerInvariant();
        if (mode != "install" && mode != "mirror")
        {
            errors.InvalidValue(args[0], "mode", "install or mirror");
            return false;
        }

        var parsed = new CdnCommandOptions
        {
            Install = mode == "install",
        };
        bool idsSpecified = false;
        bool maxConcurrentSpecified = false;
        bool timeoutSpecified = false;

        for (int i = 1; i < args.Length; i++)
        {
            string rawArg = args[i];
            string arg = NormalizeOption(rawArg);
            if (arg.Equals("--type", StringComparison.OrdinalIgnoreCase))
            {
                if (i + 1 >= args.Length)
                {
                    errors.MissingValue("--type", "maps, stages, avatars, playlists, or all");
                    continue;
                }
                string value = args[++i];
                if (!parsed.ApplyContentTypes(value))
                {
                    errors.InvalidValue(value, "--type", "maps, stages, avatars, playlists, or all");
                }
            }
            else if (arg.StartsWith("--type=", StringComparison.OrdinalIgnoreCase))
            {
                string value = arg["--type=".Length..];
                if (!parsed.ApplyContentTypes(value))
                {
                    errors.InvalidValue(value, "--type", "maps, stages, avatars, playlists, or all");
                }
            }
            else if (arg.Equals("--all", StringComparison.OrdinalIgnoreCase))
            {
                parsed.AllVersions = true;
                parsed.IncludeDrafts = true;
                parsed.IncludeUnpublished = true;
            }
            else if (arg.Equals("--all-versions", StringComparison.OrdinalIgnoreCase))
            {
                parsed.AllVersions = true;
            }
            else if (arg.Equals("--include-drafts", StringComparison.OrdinalIgnoreCase))
            {
                parsed.IncludeDrafts = true;
            }
            else if (arg.Equals("--include-unpublished", StringComparison.OrdinalIgnoreCase))
            {
                parsed.IncludeUnpublished = true;
            }
            else if (arg.Equals("--ids", StringComparison.OrdinalIgnoreCase))
            {
                if (idsSpecified)
                {
                    errors.Repeated("--ids");
                }
                if (i + 1 >= args.Length)
                {
                    errors.MissingValue("--ids", "<start>[-<end>]");
                    continue;
                }
                string value = args[++i];
                if (!IdRange.TryParse(value, out int start, out int? end))
                {
                    errors.InvalidValue(value, "--ids", "<start>[-<end>]");
                    continue;
                }
                parsed.StartId = start;
                parsed.EndId = end;
                idsSpecified = true;
            }
            else if (arg.Equals("--source", StringComparison.OrdinalIgnoreCase))
            {
                if (parsed.SourceDirectory != null)
                {
                    errors.Repeated("--source");
                }
                if (i + 1 >= args.Length)
                {
                    errors.MissingValue("--source", "<mirror-directory>");
                    continue;
                }
                parsed.SourceDirectory = NormalizeOption(args[++i]);
            }
            else if (arg.StartsWith("--source=", StringComparison.OrdinalIgnoreCase))
            {
                if (parsed.SourceDirectory != null)
                {
                    errors.Repeated("--source");
                }
                parsed.SourceDirectory = NormalizeOption(arg["--source=".Length..]);
            }
            else if (arg.Equals("--dry-run", StringComparison.OrdinalIgnoreCase))
            {
                parsed.DryRun = true;
            }
            else if (arg.Equals("--overwrite", StringComparison.OrdinalIgnoreCase))
            {
                parsed.Overwrite = true;
            }
            else if (arg.Equals("--verify-etag", StringComparison.OrdinalIgnoreCase))
            {
                parsed.VerifyEtag = true;
            }
            else if (arg.Equals("--raw", StringComparison.OrdinalIgnoreCase))
            {
                parsed.Raw = true;
            }
            else if (arg.Equals("--max-concurrent", StringComparison.OrdinalIgnoreCase))
            {
                if (maxConcurrentSpecified)
                {
                    errors.Repeated("--max-concurrent");
                }
                if (i + 1 >= args.Length)
                {
                    errors.MissingValue("--max-concurrent", "an integer from 1 to 16");
                    continue;
                }
                string value = args[++i];
                if (!TryParsePositiveInt(value, out int concurrency) || concurrency > 16)
                {
                    errors.InvalidValue(value, "--max-concurrent", "an integer from 1 to 16");
                    continue;
                }
                parsed.MaxConcurrentDownloads = concurrency;
                maxConcurrentSpecified = true;
            }
            else if (arg.Equals("--timeout", StringComparison.OrdinalIgnoreCase))
            {
                if (timeoutSpecified)
                {
                    errors.Repeated("--timeout");
                }
                if (i + 1 >= args.Length)
                {
                    errors.MissingValue("--timeout", "an integer from 10 to 3600");
                    continue;
                }
                string value = args[++i];
                if (!TryParsePositiveInt(value, out int timeout) || timeout < 10 || timeout > 3600)
                {
                    errors.InvalidValue(value, "--timeout", "an integer from 10 to 3600");
                    continue;
                }
                parsed.TimeoutSeconds = timeout;
                timeoutSpecified = true;
            }
            else if (arg.Equals("--verbose", StringComparison.OrdinalIgnoreCase))
            {
                parsed.Verbose = true;
            }
            else if (arg.StartsWith("-", StringComparison.Ordinal))
            {
                errors.UnknownOption(rawArg);
            }
            else if (parsed.Directory == null)
            {
                parsed.Directory = arg;
            }
            else
            {
                errors.Unexpected(arg);
            }
        }

        if (!parsed.Install && string.IsNullOrWhiteSpace(parsed.Directory))
        {
            errors.MissingRequiredArgument("<directory>");
        }

        if (parsed.Raw && parsed.Install)
        {
            errors.Add("--raw is only valid with mirror.");
        }

        if (parsed.SourceDirectory != null && !parsed.Install)
        {
            errors.Add("--source is only valid with install.");
        }

        if (parsed.SourceDirectory != null && string.IsNullOrWhiteSpace(parsed.SourceDirectory))
        {
            errors.InvalidValue(parsed.SourceDirectory, "--source", "<mirror-directory>");
        }

        if (errors.HasErrors)
        {
            return false;
        }

        options = parsed;
        return true;
    }

    private static string NormalizeOption(string arg) =>
        arg.Length > 1 && arg[0] == '-' && arg[1] != '-' ? "-" + arg : arg;

    private bool ApplyContentTypes(string value)
    {
        var types = new List<ContentType>();
        bool all = false;
        foreach (string token in value.Split(
                     new[] { ',', ';' },
                     StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (token.Equals("all", StringComparison.OrdinalIgnoreCase))
            {
                all = true;
                types.Clear();
                continue;
            }
            if (!TryParseContentType(token, out ContentType contentType))
            {
                return false;
            }
            if (!types.Contains(contentType))
            {
                types.Add(contentType);
            }
        }
        if (!all && types.Count == 0)
        {
            return false;
        }
        if (all)
        {
            AllTypes = true;
            ContentTypes.Clear();
            return true;
        }
        AllTypes = false;
        foreach (ContentType contentType in types)
        {
            if (!ContentTypes.Contains(contentType))
            {
                ContentTypes.Add(contentType);
            }
        }
        ContentType = ContentTypes[0];
        return true;
    }

    internal static bool TryParseContentType(string value, out ContentType contentType)
    {
        switch (value.ToLowerInvariant())
        {
            case "map":
            case "maps":
            case "beatmap":
            case "beatmaps":
                contentType = ContentType.Map;
                return true;
            case "stage":
            case "stages":
                contentType = ContentType.Stage;
                return true;
            case "avatar":
            case "avatars":
                contentType = ContentType.Avatar;
                return true;
            case "playlist":
            case "playlists":
                contentType = ContentType.Playlist;
                return true;
            default:
                contentType = default;
                return false;
        }
    }

    private static bool TryParsePositiveInt(string text, out int value) =>
        int.TryParse(text, out value) && value > 0;
}
