using SynthRiderzManager.Core;
using SynthRiderzManager.Core.Models;

namespace SynthRiderzManager.Cli;

internal sealed class CdnBackfillCommandOptions
{
    public string? LibraryDirectory { get; private set; }

    public string? MirrorDirectory { get; private set; }

    public string? SourceDirectory { get; private set; }

    public ContentType? ContentType { get; private set; }

    public List<ContentType> ContentTypes { get; } = new();

    public bool DryRun { get; private set; }

    public bool Overwrite { get; private set; }

    public bool Verbose { get; private set; }

    internal static bool TryParse(
        string[] args,
        CliArgumentErrors errors,
        out CdnBackfillCommandOptions? options)
    {
        options = null;
        var parsed = new CdnBackfillCommandOptions();
        for (int i = 0; i < args.Length; i++)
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
                    continue;
                }
            }
            else if (arg.StartsWith("--type=", StringComparison.OrdinalIgnoreCase))
            {
                string value = arg["--type=".Length..];
                if (!parsed.ApplyContentTypes(value))
                {
                    errors.InvalidValue(value, "--type", "maps, stages, avatars, playlists, or all");
                    continue;
                }
            }
            else if (arg.Equals("--source", StringComparison.OrdinalIgnoreCase))
            {
                if (i + 1 >= args.Length)
                {
                    errors.MissingValue("--source", "a mirror directory");
                    continue;
                }
                parsed.SetSource(args[++i], errors);
            }
            else if (arg.StartsWith("--source=", StringComparison.OrdinalIgnoreCase))
            {
                parsed.SetSource(arg["--source=".Length..], errors);
            }
            else if (arg.Equals("--dry-run", StringComparison.OrdinalIgnoreCase))
            {
                parsed.DryRun = true;
            }
            else if (arg.Equals("--overwrite", StringComparison.OrdinalIgnoreCase))
            {
                parsed.Overwrite = true;
            }
            else if (arg.Equals("--verbose", StringComparison.OrdinalIgnoreCase))
            {
                parsed.Verbose = true;
            }
            else if (arg.StartsWith("-", StringComparison.Ordinal))
            {
                errors.UnknownOption(rawArg);
            }
            else if (parsed.LibraryDirectory == null)
            {
                parsed.LibraryDirectory = arg;
            }
            else if (parsed.MirrorDirectory == null)
            {
                if (parsed.SourceDirectory != null)
                {
                    errors.Incompatible("--source", "<mirror>");
                    continue;
                }
                parsed.MirrorDirectory = arg;
            }
            else
            {
                errors.Unexpected(arg);
            }
        }

        if (parsed.MirrorDirectory == null && parsed.SourceDirectory == null)
        {
            errors.MissingRequiredArgument("--source <mirror>");
        }

        if (errors.HasErrors)
        {
            return false;
        }

        options = parsed;
        return true;
    }

    private void SetSource(string value, CliArgumentErrors errors)
    {
        if (MirrorDirectory != null)
        {
            errors.Incompatible("--source", "<mirror>");
            return;
        }
        if (SourceDirectory != null)
        {
            errors.Repeated("--source");
            return;
        }
        SourceDirectory = value;
    }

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
            if (!CdnCommandOptions.TryParseContentType(token, out ContentType contentType))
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
            ContentType = null;
            ContentTypes.Clear();
            return true;
        }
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

    private static string NormalizeOption(string arg) =>
        arg.Length > 1 && arg[0] == '-' && arg[1] != '-' ? "-" + arg : arg;
}
