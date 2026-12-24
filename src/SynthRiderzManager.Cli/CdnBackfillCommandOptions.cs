using SynthRiderzManager.Core;
using SynthRiderzManager.Core.Models;

namespace SynthRiderzManager.Cli;

internal sealed class CdnBackfillCommandOptions
{
    public string? LibraryDirectory { get; private set; }

    public string? MirrorDirectory { get; private set; }

    public ContentType? ContentType { get; private set; }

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
        bool typeSpecified = false;
        for (int i = 0; i < args.Length; i++)
        {
            string rawArg = args[i];
            string arg = NormalizeOption(rawArg);
            if (arg.Equals("--type", StringComparison.OrdinalIgnoreCase))
            {
                if (typeSpecified)
                {
                    errors.Repeated("--type");
                }
                if (i + 1 >= args.Length)
                {
                    errors.MissingValue("--type", "maps, stages, avatars, playlists, or all");
                    continue;
                }
                string value = args[++i];
                if (value.Equals("all", StringComparison.OrdinalIgnoreCase))
                {
                    parsed.ContentType = null;
                    typeSpecified = true;
                    continue;
                }
                if (!CdnCommandOptions.TryParseContentType(value, out ContentType contentType))
                {
                    errors.InvalidValue(value, "--type", "maps, stages, avatars, playlists, or all");
                    continue;
                }
                parsed.ContentType = contentType;
                typeSpecified = true;
            }
            else if (arg.StartsWith("--type=", StringComparison.OrdinalIgnoreCase))
            {
                if (typeSpecified)
                {
                    errors.Repeated("--type");
                }
                string value = arg["--type=".Length..];
                if (value.Equals("all", StringComparison.OrdinalIgnoreCase))
                {
                    parsed.ContentType = null;
                    typeSpecified = true;
                    continue;
                }
                if (!CdnCommandOptions.TryParseContentType(value, out ContentType contentType))
                {
                    errors.InvalidValue(value, "--type", "maps, stages, avatars, playlists, or all");
                    continue;
                }
                parsed.ContentType = contentType;
                typeSpecified = true;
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
                parsed.MirrorDirectory = arg;
            }
            else
            {
                errors.Unexpected(arg);
            }
        }

        if (parsed.LibraryDirectory == null)
        {
            errors.MissingRequiredArgument("<library>");
        }
        if (parsed.MirrorDirectory == null)
        {
            errors.MissingRequiredArgument("<mirror>");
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
}
