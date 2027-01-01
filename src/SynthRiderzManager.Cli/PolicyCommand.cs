using System.Globalization;
using System.IO;
using Newtonsoft.Json.Linq;
using SynthRiderzManager.Core;
using SynthRiderzManager.Core.Models;

namespace SynthRiderzManager.Cli;

internal static class PolicyCommand
{
    internal static async Task<int> RunAsync(string[] args)
    {
        if (args.Length == 0 || args.Any(IsHelpOption))
        {
            PrintHelp();
            return 0;
        }

        bool dryRun = args.Any(IsDryRunOption);
        if (dryRun)
        {
            args = args.Where(arg => !IsDryRunOption(arg)).ToArray();
        }

        string? libraryDirectory = null;
        if (args.Length > 0 &&
            !args[^1].StartsWith("-", StringComparison.Ordinal) &&
            ContentRootResolver.LooksLikeDirectory(args[^1]))
        {
            libraryDirectory = args[^1];
            args = args[..^1];
        }

        string? libraryPath = null;
        if (libraryDirectory != null)
        {
            string normalized = ContentRootResolver.Normalize(libraryDirectory);
            if (!Directory.Exists(normalized))
            {
                ConsoleOutput.WriteErrorLine($"Directory '{normalized}' doesn't exist.");
                return 2;
            }
            string contentRoot = ContentRootResolver.Resolve(normalized);
            libraryPath = DownloadPolicyStore.GetLibraryPath(contentRoot);
        }

        var logger = new ConsoleLogHandler
        {
            Verbose = false
        };
        DownloadPolicyStore store = await DownloadPolicyStore.LoadAsync(
            logger,
            includeLibrary: libraryPath != null,
            libraryPath: libraryPath);
        string subcommand = args[0].ToLowerInvariant();
        return subcommand switch
        {
            "show" => Show(store, args.Skip(1).ToArray()),
            "block" => await ChangeBlockAsync(args, store, block: true, dryRun),
            "unblock" => await ChangeBlockAsync(args, store, block: false, dryRun),
            "set" => await SetThresholdsAsync(args, store, dryRun),
            _ => Invalid($"Unknown policy command: {args[0]}"),
        };
    }

    private static int Show(DownloadPolicyStore store, string[] args)
    {
        var errors = new CliArgumentErrors();
        foreach (string arg in args)
        {
            if (arg.StartsWith("-", StringComparison.Ordinal))
            {
                errors.UnknownOption(arg);
            }
            else
            {
                errors.Unexpected(arg);
            }
        }
        if (errors.HasErrors)
        {
            return Invalid("Invalid arguments.", errors);
        }

        ConsoleOutput.WriteInfo($"Policy file: {store.Path}");
        if (store.LibraryPath != null)
        {
            string state = store.HasLibraryPolicy ? "active" : "not created";
            ConsoleOutput.WriteInfo($"Library policy: {store.LibraryPath} ({state})");
        }
        Console.WriteLine();

        if (store.LibraryPath == null)
        {
            WritePolicy(store.Settings);
            return 0;
        }

        ConsoleOutput.WriteSection("Effective policy");
        WritePolicy(store.Settings);
        Console.WriteLine();
        ConsoleOutput.WriteSection("Global policy");
        WritePolicy(store.GlobalSettings);
        Console.WriteLine();
        WriteLibraryOverrides(store.LibraryOverrides);
        return 0;
    }

    private static void WritePolicy(DownloadPolicySettings settings)
    {
        ConsoleOutput.WriteSubsection("Thresholds");
        WriteThreshold("minimum upvotes", settings.MinimumUpvoteCount);
        WriteThreshold("minimum vote difference", settings.MinimumVoteDiff);
        WriteThreshold("minimum downloads", settings.MinimumDownloadCount);
        WriteThreshold("minimum rating (0-1)", settings.MinimumRating);
        WriteThreshold("maximum downvote ratio (%)", settings.MaximumDownvoteRatioPercent);
        ConsoleOutput.WriteLogLine($"  require star mapper: {(settings.RequireStarMapper ? "yes" : "no")}");
        ConsoleOutput.WriteLogLine($"  require hot mapper:  {(settings.RequireHotMapper ? "yes" : "no")}");
        Console.WriteLine();
        ConsoleOutput.WriteSubsection("Map filters");
        ConsoleOutput.WriteLogLine($"  skip converts by default:   {(settings.SkipConvertsByDefault ? "yes" : "no")}");
        ConsoleOutput.WriteLogLine($"  skip automapper by default: {(settings.SkipAutomapperByDefault ? "yes" : "no")}");
        Console.WriteLine();
        ConsoleOutput.WriteSubsection("Stage downloads");
        ConsoleOutput.WriteLogLine($"  stage platforms: {StagePlatformSelections.Format(settings.StagePlatforms)}");
        ConsoleOutput.WriteLogLine($"  stage templates: {StageTemplateSelections.Format(settings.StageTemplates)}");
        Console.WriteLine();
        ConsoleOutput.WriteSubsection("Blocked uploaders");
        WriteBlockedUploaders(settings.BlockedUploaders);
        Console.WriteLine();
        ConsoleOutput.WriteSubsection("Blocked content");
        WriteBlockedContent(settings.BlockedContent);
    }

    private static void WriteLibraryOverrides(JObject overrides)
    {
        ConsoleOutput.WriteSection("Library overrides");
        List<JProperty> properties = overrides.Properties()
            .Where(property => !string.Equals(
                property.Name,
                nameof(DownloadPolicySettings.SchemaVersion),
                StringComparison.Ordinal))
            .ToList();
        if (properties.Count == 0)
        {
            ConsoleOutput.WriteLogLine("  none");
            return;
        }

        foreach (JProperty property in properties)
        {
            switch (property.Name)
            {
                case nameof(DownloadPolicySettings.MinimumUpvoteCount):
                    WriteThreshold("minimum upvotes", property.Value.ToObject<int?>());
                    break;
                case nameof(DownloadPolicySettings.MinimumVoteDiff):
                    WriteThreshold("minimum vote difference", property.Value.ToObject<int?>());
                    break;
                case nameof(DownloadPolicySettings.MinimumDownloadCount):
                    WriteThreshold("minimum downloads", property.Value.ToObject<int?>());
                    break;
                case nameof(DownloadPolicySettings.MinimumRating):
                    WriteThreshold("minimum rating (0-1)", property.Value.ToObject<double?>());
                    break;
                case nameof(DownloadPolicySettings.MaximumDownvoteRatioPercent):
                    WriteThreshold(
                        "maximum downvote ratio (%)",
                        property.Value.ToObject<double?>());
                    break;
                case nameof(DownloadPolicySettings.RequireStarMapper):
                    WriteBool("require star mapper", property.Value.ToObject<bool?>());
                    break;
                case nameof(DownloadPolicySettings.RequireHotMapper):
                    WriteBool("require hot mapper", property.Value.ToObject<bool?>());
                    break;
                case nameof(DownloadPolicySettings.SkipConvertsByDefault):
                    WriteBool("skip converts by default", property.Value.ToObject<bool?>());
                    break;
                case nameof(DownloadPolicySettings.SkipAutomapperByDefault):
                    WriteBool("skip automapper by default", property.Value.ToObject<bool?>());
                    break;
                case nameof(DownloadPolicySettings.StagePlatforms):
                    ConsoleOutput.WriteLogLine(
                        $"  stage platforms: {StagePlatformSelections.Format(property.Value.ToObject<StagePlatformSelection?>())}");
                    break;
                case nameof(DownloadPolicySettings.StageTemplates):
                    ConsoleOutput.WriteLogLine(
                        $"  stage templates: {StageTemplateSelections.Format(property.Value.ToObject<StageTemplateSelection?>())}");
                    break;
                case nameof(DownloadPolicySettings.BlockedUploaders):
                    ConsoleOutput.WriteLogLine("  blocked uploaders (replaces global list)");
                    WriteBlockedUploaders(
                        property.Value.ToObject<List<UploaderBlockEntry>>() ?? new List<UploaderBlockEntry>());
                    break;
                case nameof(DownloadPolicySettings.BlockedContent):
                    ConsoleOutput.WriteLogLine("  blocked content (replaces global list)");
                    WriteBlockedContent(
                        property.Value.ToObject<List<ContentBlockEntry>>() ?? new List<ContentBlockEntry>());
                    break;
            }
        }
    }

    private static void WriteBlockedUploaders(IReadOnlyList<UploaderBlockEntry> entries)
    {
        if (entries.Count == 0)
        {
            ConsoleOutput.WriteLogLine("  none");
            return;
        }

        foreach (UploaderBlockEntry entry in entries)
        {
            string identity = entry.UserId > 0 ? $"user {entry.UserId}" : "unknown user";
            if (!string.IsNullOrWhiteSpace(entry.Username))
            {
                identity += $" ({entry.Username})";
            }
            string types = entry.ContentTypes.Count == 0
                ? "all"
                : string.Join(", ", entry.ContentTypes.Select(type => type.ToString().ToLowerInvariant()));
            string reason = string.IsNullOrWhiteSpace(entry.Reason) ? "" : $"; reason: {entry.Reason}";
            ConsoleOutput.WriteLogLine($"  {identity}; types: {types}{reason}");
        }
    }

    private static void WriteBlockedContent(IReadOnlyList<ContentBlockEntry> entries)
    {
        if (entries.Count == 0)
        {
            ConsoleOutput.WriteLogLine("  none");
            return;
        }

        foreach (ContentBlockEntry entry in entries)
        {
            string reason = string.IsNullOrWhiteSpace(entry.Reason) ? "" : $"; reason: {entry.Reason}";
            ConsoleOutput.WriteLogLine(
                $"  {DownloadPolicy.FormatContentKeyForDisplay(entry.ContentType, entry.ContentId)}{reason}");
        }
    }

    private static void WriteBool(string label, bool? value) =>
        ConsoleOutput.WriteLogLine($"  {label}: {(value.HasValue ? (value.Value ? "yes" : "no") : "not set")}");

    private static async Task<int> ChangeBlockAsync(
        string[] args,
        DownloadPolicyStore store,
        bool block,
        bool dryRun)
    {
        if (args.Length < 3)
        {
            return Invalid($"Usage: srm policy {(block ? "block" : "unblock")} <uploader|content> <id> [options]");
        }

        string kind = args[1].ToLowerInvariant();
        string? username = null;
        string? reason = null;
        List<ContentType>? types = null;
        bool hasTypes = false;
        var errors = new CliArgumentErrors();
        for (int i = 3; i < args.Length; i++)
        {
            string arg = args[i];
            if (kind == "uploader" &&
                arg.Equals("--username", StringComparison.OrdinalIgnoreCase) &&
                block)
            {
                if (i + 1 >= args.Length)
                {
                    errors.MissingValue("--username", "a Synthriderz username");
                    continue;
                }
                username = args[++i];
            }
            else if (block &&
                     arg.Equals("--reason", StringComparison.OrdinalIgnoreCase))
            {
                if (i + 1 >= args.Length || string.IsNullOrWhiteSpace(args[i + 1]))
                {
                    errors.MissingValue("--reason", "a non-empty explanation");
                    continue;
                }
                reason = args[++i];
            }
            else if (kind == "uploader" &&
                     (arg.Equals("--types", StringComparison.OrdinalIgnoreCase) ||
                      arg.Equals("--type", StringComparison.OrdinalIgnoreCase)))
            {
                if (i + 1 >= args.Length)
                {
                    errors.MissingValue("--types", "map, stage, avatar, playlist, or all");
                    continue;
                }
                string value = args[++i];
                if (!TryParseTypes(value, out types))
                {
                    errors.InvalidValue(value, "--types", "map, stage, avatar, playlist, or all");
                    continue;
                }
                hasTypes = true;
            }
            else
            {
                errors.UnknownOption(arg);
            }
        }

        if (errors.HasErrors)
        {
            return Invalid("Invalid arguments.", errors);
        }

        bool changed;
        if (kind == "uploader")
        {
            if (!int.TryParse(args[2], out int userId) || userId <= 0)
            {
                return Invalid("Uploader block needs a positive site user ID.");
            }
            changed = block
                ? store.BlockUploader(userId, username, hasTypes ? types : null, reason)
                : store.UnblockUploader(userId, username, hasTypes ? types : null);
            if (changed && !dryRun && !await SaveAsync(store))
            {
                return 1;
            }
            ConsoleOutput.WriteLogLine(changed
                ? dryRun
                    ? $"Dry run: would {(block ? "block" : "unblock")} uploader {userId}."
                    : $"{(block ? "Blocked" : "Unblocked")} uploader {userId}."
                : "No policy change.");
            return 0;
        }

        if (kind == "content")
        {
            if (!DownloadPolicy.TryParseContentKey(args[2], out ContentType type, out int id))
            {
                return Invalid("Content block needs <beatmap|stage|avatar|playlist>:<id>.");
            }
            changed = block
                ? store.BlockContent(type, id, reason)
                : store.UnblockContent(type, id);
            if (changed && !dryRun && !await SaveAsync(store))
            {
                return 1;
            }
            ConsoleOutput.WriteLogLine(changed
                ? dryRun
                    ? $"Dry run: would {(block ? "block" : "unblock")} " +
                      $"{DownloadPolicy.FormatContentKeyForDisplay(type, id)}."
                    : $"{(block ? "Blocked" : "Unblocked")} " +
                      $"{DownloadPolicy.FormatContentKeyForDisplay(type, id)}."
                : "No policy change.");
            return 0;
        }

        return Invalid($"Unknown block kind: {kind}");
    }

    private static async Task<int> SetThresholdsAsync(
        string[] args,
        DownloadPolicyStore store,
        bool dryRun)
    {
        bool changed = false;
        for (int i = 1; i < args.Length; i++)
        {
            string arg = args[i];
            if (arg.Equals("--min-upvotes", StringComparison.OrdinalIgnoreCase))
            {
                if (!TryReadNullableInt(args, ref i, out int? value))
                {
                    return Invalid("--min-upvotes needs a non-negative integer or 'none'.");
                }
                changed |= store.Settings.MinimumUpvoteCount != value;
                store.Settings.MinimumUpvoteCount = value;
            }
            else if (arg.Equals("--min-vote-diff", StringComparison.OrdinalIgnoreCase))
            {
                if (!TryReadNullableInt(args, ref i, out int? value))
                {
                    return Invalid("--min-vote-diff needs a non-negative integer or 'none'.");
                }
                changed |= store.Settings.MinimumVoteDiff != value;
                store.Settings.MinimumVoteDiff = value;
            }
            else if (arg.Equals("--min-downloads", StringComparison.OrdinalIgnoreCase))
            {
                if (!TryReadNullableInt(args, ref i, out int? value))
                {
                    return Invalid("--min-downloads needs a non-negative integer or 'none'.");
                }
                changed |= store.Settings.MinimumDownloadCount != value;
                store.Settings.MinimumDownloadCount = value;
            }
            else if (arg.Equals("--min-rating", StringComparison.OrdinalIgnoreCase))
            {
                if (!TryReadNullableDouble(args, ref i, out double? value))
                {
                    return Invalid("--min-rating needs a non-negative number or 'none'.");
                }
                changed |= store.Settings.MinimumRating != value;
                store.Settings.MinimumRating = value;
            }
            else if (arg.Equals("--require-star-mapper", StringComparison.OrdinalIgnoreCase))
            {
                if (!TryReadBool(args, ref i, out bool value))
                {
                    return Invalid("--require-star-mapper needs true or false.");
                }
                changed |= store.Settings.RequireStarMapper != value;
                store.Settings.RequireStarMapper = value;
            }
            else if (arg.Equals("--require-hot-mapper", StringComparison.OrdinalIgnoreCase))
            {
                if (!TryReadBool(args, ref i, out bool value))
                {
                    return Invalid("--require-hot-mapper needs true or false.");
                }
                changed |= store.Settings.RequireHotMapper != value;
                store.Settings.RequireHotMapper = value;
            }
            else if (arg.Equals("--skip-converts", StringComparison.OrdinalIgnoreCase))
            {
                if (!TryReadBool(args, ref i, out bool value))
                {
                    return Invalid("--skip-converts needs true or false.");
                }
                changed |= store.Settings.SkipConvertsByDefault != value;
                store.Settings.SkipConvertsByDefault = value;
            }
            else if (arg.Equals("--skip-automapper", StringComparison.OrdinalIgnoreCase))
            {
                if (!TryReadBool(args, ref i, out bool value))
                {
                    return Invalid("--skip-automapper needs true or false.");
                }
                changed |= store.Settings.SkipAutomapperByDefault != value;
                store.Settings.SkipAutomapperByDefault = value;
            }
            else if (arg.Equals("--stage-platform", StringComparison.OrdinalIgnoreCase))
            {
                if (i + 1 >= args.Length ||
                    !StagePlatformSelections.TryParse(args[i + 1], out StagePlatformSelection value))
                {
                    return Invalid("--stage-platform needs pc, quest, all, or none.");
                }
                i++;
                changed |= store.Settings.StagePlatforms != value;
                store.Settings.StagePlatforms = value;
            }
            else if (arg.Equals("--stage-template", StringComparison.OrdinalIgnoreCase))
            {
                if (i + 1 >= args.Length ||
                    !StageTemplateSelections.TryParse(args[i + 1], out StageTemplateSelection value))
                {
                    return Invalid("--stage-template needs current, legacy, all, or none.");
                }
                i++;
                changed |= store.Settings.StageTemplates != value;
                store.Settings.StageTemplates = value;
            }
            else if (arg.Equals("--max-downvote-ratio", StringComparison.OrdinalIgnoreCase))
            {
                if (!TryReadNullableDouble(args, ref i, out double? value) ||
                    value is < 0 or > 100)
                {
                    return Invalid("--max-downvote-ratio needs a percentage from 0 to 100 or 'none'.");
                }
                changed |= store.Settings.MaximumDownvoteRatioPercent != value;
                store.Settings.MaximumDownvoteRatioPercent = value;
            }
            else
            {
                return Invalid($"Invalid policy option: {arg}");
            }
        }

        if (changed && !dryRun && !await SaveAsync(store))
        {
            return 1;
        }
        ConsoleOutput.WriteLogLine(changed
            ? dryRun
                ? "Dry run: policy thresholds would be updated."
                : "Policy thresholds updated."
            : "No policy change.");
        return 0;
    }

    private static bool TryParseTypes(string value, out List<ContentType> types)
    {
        types = new List<ContentType>();
        foreach (string part in value.Split(
                     ',',
                     StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (part.Equals("all", StringComparison.OrdinalIgnoreCase))
            {
                types.Clear();
                return true;
            }
            if (!DownloadPolicy.TryParseContentType(part, out ContentType type))
            {
                return false;
            }
            if (!types.Contains(type))
            {
                types.Add(type);
            }
        }
        return types.Count > 0;
    }

    private static bool TryReadBool(string[] args, ref int index, out bool value)
    {
        value = false;
        if (index + 1 >= args.Length)
        {
            return false;
        }
        string text = args[++index];
        if (bool.TryParse(text, out value))
        {
            return true;
        }
        if (text.Equals("yes", StringComparison.OrdinalIgnoreCase) ||
            text.Equals("on", StringComparison.OrdinalIgnoreCase))
        {
            value = true;
            return true;
        }
        if (text.Equals("no", StringComparison.OrdinalIgnoreCase) ||
            text.Equals("off", StringComparison.OrdinalIgnoreCase))
        {
            value = false;
            return true;
        }
        return false;
    }

    private static bool TryReadNullableInt(string[] args, ref int index, out int? value)
    {
        value = null;
        if (index + 1 >= args.Length)
        {
            return false;
        }
        string text = args[++index];
        if (text.Equals("none", StringComparison.OrdinalIgnoreCase) ||
            text.Equals("off", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }
        if (!int.TryParse(text, out int parsed) || parsed < 0)
        {
            return false;
        }
        value = parsed;
        return true;
    }

    private static bool TryReadNullableDouble(string[] args, ref int index, out double? value)
    {
        value = null;
        if (index + 1 >= args.Length)
        {
            return false;
        }
        string text = args[++index];
        if (text.Equals("none", StringComparison.OrdinalIgnoreCase) ||
            text.Equals("off", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }
        if (!double.TryParse(
                text,
                NumberStyles.Float,
                CultureInfo.InvariantCulture,
                out double parsed) ||
            parsed < 0)
        {
            return false;
        }
        value = parsed;
        return true;
    }

    private static async Task<bool> SaveAsync(DownloadPolicyStore store)
    {
        if (await store.SaveAsync())
        {
            return true;
        }
        ConsoleOutput.WriteErrorLine("Failed to save the policy file.");
        return false;
    }

    private static void WriteThreshold(string label, int? value) =>
        ConsoleOutput.WriteLogLine($"  {label}: {(value.HasValue ? value.Value.ToString(CultureInfo.InvariantCulture) : "disabled")}");

    private static void WriteThreshold(string label, double? value) =>
        ConsoleOutput.WriteLogLine(
            $"  {label}: {(value.HasValue ? value.Value.ToString("0.##", CultureInfo.InvariantCulture) : "disabled")}");

    private static int Invalid(string message, CliArgumentErrors? errors = null)
    {
        ConsoleOutput.WriteErrorLine(message);
        errors?.WriteToStderr();
        PrintHelp();
        return 2;
    }

    private static bool IsHelpOption(string arg) =>
        arg.Equals("--help", StringComparison.OrdinalIgnoreCase) ||
        arg.Equals("-h", StringComparison.OrdinalIgnoreCase);

    private static bool IsDryRunOption(string arg) =>
        arg.Equals("--dry-run", StringComparison.OrdinalIgnoreCase);

    private static void PrintHelp()
    {
        ConsoleOutput.WriteHelpTitle("srm policy - inspect and edit the local download policy.");
        Console.WriteLine();
        ConsoleOutput.WriteHelpSection("Usage");
        ConsoleOutput.WriteHelpLine("  srm policy show [directory]");
        ConsoleOutput.WriteHelpLine("  srm policy block uploader <id> [--username <name>] [--type <list>] [--reason <text>] [directory]");
        ConsoleOutput.WriteHelpLine("  srm policy unblock uploader <id> [--type <list>] [directory]");
        ConsoleOutput.WriteHelpLine("  srm policy block content <type>:<id> [--reason <text>] [directory]");
        ConsoleOutput.WriteHelpLine("  srm policy unblock content <type>:<id> [directory]");
        ConsoleOutput.WriteHelpLine("  srm policy set [options] [directory]");
        ConsoleOutput.WriteHelpLine("    [--min-upvotes <n>] [--min-vote-diff <n>] [--min-downloads <n>]");
        ConsoleOutput.WriteHelpLine("                [--min-rating <0-1>] [--max-downvote-ratio <percent>]");
        ConsoleOutput.WriteHelpLine("                [--require-star-mapper <true|false>] [--require-hot-mapper <true|false>]");
        ConsoleOutput.WriteHelpLine("                [--skip-converts <true|false>] [--skip-automapper <true|false>]");
        ConsoleOutput.WriteHelpLine("                [--stage-platform <pc|quest|all|none>]");
        ConsoleOutput.WriteHelpLine("                [--stage-template <current|legacy|all|none>]");
        ConsoleOutput.WriteHelpLine("    [--dry-run]");
        Console.WriteLine();
        ConsoleOutput.WriteHelpLine("--dry-run reports the policy change without saving the policy file.");
        ConsoleOutput.WriteHelpLine("Pass a SynthRidersUC path to read or write that library's policy. The library");
        ConsoleOutput.WriteHelpLine("file overrides only the settings it contains; everything else comes from global.");
        ConsoleOutput.WriteHelpLine("Without a directory, policy commands read and write the global policy.");
        ConsoleOutput.WriteHelpLine("Use --type (or --types) with comma-separated maps, stages, avatars, playlists, or all.");
        ConsoleOutput.WriteHelpLine("Use 'none' to disable a threshold. Blocked uploaders are scoped by content type.");
        ConsoleOutput.WriteHelpLine("--stage-platform and --stage-template set stage download defaults. A command flag");
        ConsoleOutput.WriteHelpLine("overrides them; --all overrides them unless the command passes a flag.");
        ConsoleOutput.WriteHelpLine("--skip-converts and --skip-automapper make those filters the download default;");
        ConsoleOutput.WriteHelpLine("use --include-converts or --include-automapper to override them for one run.");
        ConsoleOutput.WriteHelpLine("Policy decisions report explicit reasons; --allow-uploader and --allow-content override");
        ConsoleOutput.WriteHelpLine("one block, and --override-policy --reason bypasses policy for a single download run.");
        Console.WriteLine();
        ConsoleOutput.WriteHelpSection("Common options");
        ConsoleOutput.WriteHelpLine("  --verbose    Show detailed processing and request logs.");
        ConsoleOutput.WriteHelpLine("  --debug      Enable verbose logs and append every progress line.");
        Console.WriteLine();
        ConsoleOutput.WriteHelpSection("Displayed settings");
        ConsoleOutput.WriteHelpLine("  srm policy show lists thresholds, map filter defaults, blocked uploaders, and");
        ConsoleOutput.WriteHelpLine("  blocked content.");
        Console.WriteLine();
        ConsoleOutput.WriteHelpSection("Per-run map filter overrides");
        ConsoleOutput.WriteHelpLine("  srm download --include-converts");
        ConsoleOutput.WriteHelpLine("  srm download --include-automapper");
        Console.WriteLine();
        ConsoleOutput.WriteHelpSection("Examples");
        ConsoleOutput.WriteHelpLine("  srm policy show [directory]");
        ConsoleOutput.WriteHelpLine("  srm policy block uploader 123 --types maps --reason \"broken\"");
        ConsoleOutput.WriteHelpLine("  srm policy block content beatmap:342 --reason \"removed\"");
        ConsoleOutput.WriteHelpLine("  srm policy set --min-upvotes 10 --require-star-mapper true");
        ConsoleOutput.WriteHelpLine("  srm policy set --skip-converts true --skip-automapper true");
        ConsoleOutput.WriteHelpLine("  srm policy set --stage-platform quest --stage-template current");
        ConsoleOutput.WriteHelpLine("  srm \"C:\\...\\SynthRidersUC\" policy set --skip-converts false");
    }
}
