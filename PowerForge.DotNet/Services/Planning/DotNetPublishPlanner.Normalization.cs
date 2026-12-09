using System.Text.RegularExpressions;

namespace PowerForge;

internal static partial class DotNetPublishPlanner
{
    private static string[] NormalizeStrings(IEnumerable<string>? values)
    {
        return (values ?? Array.Empty<string>())
            .Where(v => !string.IsNullOrWhiteSpace(v))
            .Select(v => v.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static string[] NormalizeUriStrings(IEnumerable<string>? values)
    {
        return (values ?? Array.Empty<string>())
            .Where(v => !string.IsNullOrWhiteSpace(v))
            .Select(v => v.Trim())
            .Distinct(StringComparer.Ordinal)
            .ToArray();
    }

    private static string[] NormalizeArguments(IEnumerable<string>? values)
    {
        return (values ?? Array.Empty<string>())
            .Select(v => v ?? string.Empty)
            .ToArray();
    }

    private static DotNetPublishStyle[] NormalizeStyles(IEnumerable<DotNetPublishStyle>? values)
    {
        return (values ?? Array.Empty<DotNetPublishStyle>())
            .Distinct()
            .ToArray();
    }

    private static DotNetPublishCommandHook[] NormalizeCommandHooks(IEnumerable<DotNetPublishCommandHook>? hooks)
    {
        var result = new List<DotNetPublishCommandHook>();
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var hook in hooks ?? Array.Empty<DotNetPublishCommandHook>())
        {
            if (hook is null) continue;
            var id = (hook.Id ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(id))
                throw new ArgumentException("Hooks[].Id is required.");
            if (!ids.Add(id))
                throw new ArgumentException($"Duplicate hook ID detected: {id}");
            if (string.IsNullOrWhiteSpace(hook.Command))
                throw new ArgumentException($"Hooks['{id}'].Command is required.");

            result.Add(new DotNetPublishCommandHook
            {
                Id = id,
                Phase = hook.Phase,
                Command = hook.Command.Trim(),
                Arguments = NormalizeArguments(hook.Arguments),
                WorkingDirectory = string.IsNullOrWhiteSpace(hook.WorkingDirectory) ? null : hook.WorkingDirectory!.Trim(),
                Environment = CloneDictionary(hook.Environment),
                GeneratedOutputs = NormalizeStrings(hook.GeneratedOutputs),
                TimeoutSeconds = hook.TimeoutSeconds <= 0
                    ? DefaultCommandHookTimeoutSeconds
                    : Math.Max(1, hook.TimeoutSeconds),
                Required = hook.Required,
                Targets = NormalizeStrings(hook.Targets),
                Runtimes = NormalizeStrings(hook.Runtimes),
                Frameworks = NormalizeStrings(hook.Frameworks),
                Styles = NormalizeStyles(hook.Styles)
            });
        }

        return result.ToArray();
    }

    private static void AddCommandHookSteps(
        List<DotNetPublishStep> steps,
        IReadOnlyList<DotNetPublishCommandHook> hooks,
        DotNetPublishCommandHookPhase phase,
        string configuration,
        string? targetName,
        string? framework,
        string? runtime,
        DotNetPublishStyle? style,
        string? bundleId)
    {
        foreach (var hook in hooks.Where(hook => hook.Phase == phase))
        {
            if (!CommandHookMatches(hook, targetName, framework, runtime, style))
                continue;

            var suffixParts = new[] { targetName, framework, runtime, style?.ToString(), bundleId }
                .Where(part => !string.IsNullOrWhiteSpace(part))
                .Select(part => part!.Trim())
                .ToArray();
            var suffix = suffixParts.Length == 0 ? string.Empty : ":" + string.Join(":", suffixParts);

            steps.Add(new DotNetPublishStep
            {
                Key = $"hook:{phase}:{hook.Id}{suffix}",
                Kind = DotNetPublishStepKind.CommandHook,
                Title = $"Hook {phase}: {hook.Id}",
                HookId = hook.Id,
                HookPhase = phase,
                HookCommand = hook.Command,
                HookArguments = hook.Arguments,
                HookWorkingDirectory = hook.WorkingDirectory,
                HookEnvironment = hook.Environment ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase),
                HookGeneratedOutputs = hook.GeneratedOutputs,
                HookTimeoutSeconds = hook.TimeoutSeconds,
                HookRequired = hook.Required,
                TargetName = targetName,
                Framework = framework,
                Runtime = runtime,
                Style = style,
                BundleId = bundleId
            });
        }
    }

    private static bool CommandHookMatches(
        DotNetPublishCommandHook hook,
        string? targetName,
        string? framework,
        string? runtime,
        DotNetPublishStyle? style)
    {
        if (hook.Targets.Length > 0)
        {
            if (string.IsNullOrWhiteSpace(targetName) || !hook.Targets.Any(pattern => WildcardMatch(targetName!, pattern)))
                return false;
        }

        if (hook.Frameworks.Length > 0)
        {
            if (string.IsNullOrWhiteSpace(framework) || !hook.Frameworks.Any(pattern => WildcardMatch(framework!, pattern)))
                return false;
        }

        if (hook.Runtimes.Length > 0)
        {
            if (string.IsNullOrWhiteSpace(runtime) || !hook.Runtimes.Any(pattern => WildcardMatch(runtime!, pattern)))
                return false;
        }

        if (hook.Styles.Length > 0)
        {
            if (!style.HasValue || !hook.Styles.Contains(style.Value))
                return false;
        }

        return true;
    }

    private static Dictionary<string, string> BuildProjectCatalog(IEnumerable<DotNetPublishProject>? projects, string projectRoot)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in projects ?? Array.Empty<DotNetPublishProject>())
        {
            if (p is null) continue;
            if (string.IsNullOrWhiteSpace(p.Id)) continue;
            if (string.IsNullOrWhiteSpace(p.Path))
                throw new ArgumentException($"Project catalog entry '{p.Id}' is missing Path.");

            var id = p.Id.Trim();
            var path = DotNetPublishPaths.ResolvePath(projectRoot, p.Path);
            if (map.ContainsKey(id))
                throw new ArgumentException($"Duplicate project ID in Projects catalog: {id}");

            map[id] = path;
        }

        return map;
    }

    private static string ResolveTargetProjectPath(string projectRoot, DotNetPublishTarget target, IReadOnlyDictionary<string, string> catalog)
    {
        var hasProjectPath = !string.IsNullOrWhiteSpace(target.ProjectPath);
        var hasProjectId = !string.IsNullOrWhiteSpace(target.ProjectId);

        if (!hasProjectPath && !hasProjectId)
            throw new ArgumentException($"Target '{target.Name}' requires ProjectPath or ProjectId.");

        if (hasProjectPath)
            return DotNetPublishPaths.ResolvePath(projectRoot, target.ProjectPath);

        var id = target.ProjectId!.Trim();
        if (!catalog.TryGetValue(id, out var path) || string.IsNullOrWhiteSpace(path))
            throw new ArgumentException($"Target '{target.Name}' references unknown ProjectId '{id}'.");
        return path;
    }

    private static DotNetPublishSignOptions? ResolvePlanSigningOptions(
        string projectRoot,
        IReadOnlyDictionary<string, DotNetPublishSignOptions>? signingProfiles,
        string? signProfile,
        DotNetPublishSignOptions? inline,
        DotNetPublishSignPatch? overrides,
        string context)
    {
        var sign = DotNetPublishSigningProfileResolver.ResolveConfiguredSignOptions(
            signingProfiles,
            signProfile,
            inline,
            overrides,
            context);
        if (sign is not null
            && !Enum.IsDefined(typeof(DotNetPublishSigningProvider), sign.Provider))
        {
            throw new ArgumentException(
                $"Signing provider value '{(int)sign.Provider}' is not supported for {context}.",
                nameof(inline));
        }

        if (sign?.Provider == DotNetPublishSigningProvider.AzureArtifactSigning
            && sign.AzureArtifactSigning is not null
            && !string.IsNullOrWhiteSpace(sign.AzureArtifactSigning.DlibPath))
        {
            string dlibPath = sign.AzureArtifactSigning.DlibPath!.Trim().Trim('"');
            bool hasDirectory = !string.IsNullOrEmpty(Path.GetDirectoryName(dlibPath))
                                || dlibPath.IndexOf(Path.DirectorySeparatorChar) >= 0
                                || dlibPath.IndexOf(Path.AltDirectorySeparatorChar) >= 0;
            sign.AzureArtifactSigning.DlibPath = !Path.IsPathRooted(dlibPath) && hasDirectory
                ? DotNetPublishPaths.ResolvePath(projectRoot, dlibPath)
                : dlibPath;
        }

        if (sign is { Enabled: true, Provider: DotNetPublishSigningProvider.AzureArtifactSigning })
            DotNetPublishSigner.ValidateAzureArtifactSigningOptions(sign);

        return sign;
    }

    private static bool TryParseUtcDate(string value, out DateTime date)
    {
        var formats = new[] { "yyyy-MM-dd", "yyyyMMdd" };
        return DateTime.TryParseExact(
            value.Trim(),
            formats,
            System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.AssumeUniversal | System.Globalization.DateTimeStyles.AdjustToUniversal,
            out date);
    }

    internal static bool WildcardMatch(string value, string pattern)
    {
        var pat = "^" + Regex.Escape(pattern)
            .Replace(@"\*", ".*")
            .Replace(@"\?", ".") + "$";
        return Regex.IsMatch(value ?? string.Empty, pat, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }

    internal static string SanitizeWixIdentifier(string? value, string fallback)
    {
        var candidate = string.IsNullOrWhiteSpace(value) ? fallback : value!.Trim();
        if (string.IsNullOrWhiteSpace(candidate)) candidate = fallback;
        candidate = Regex.Replace(candidate, @"[^A-Za-z0-9_]", "_");
        if (string.IsNullOrWhiteSpace(candidate)) candidate = fallback;
        if (char.IsDigit(candidate[0])) candidate = "_" + candidate;
        return candidate;
    }
}
