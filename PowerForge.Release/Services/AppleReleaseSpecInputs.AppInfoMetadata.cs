using System.Text.Json;

namespace PowerForge;

internal static partial class AppleReleaseSpecInputs
{
    internal static void ValidateAppleAppInfoMutationResults(
        IReadOnlyCollection<AppStoreConnectAppInfoMetadataSpec> requested,
        IReadOnlyCollection<AppStoreConnectAppInfoMetadataSyncResult> observed)
    {
        if (observed.Count != requested.Count)
        {
            throw new InvalidOperationException(
                $"App Store Connect returned {observed.Count} App Information mutation result(s) for {requested.Count} requested localization(s).");
        }

        foreach (var spec in requested)
        {
            var result = observed.SingleOrDefault(value =>
                string.Equals(value.After.Locale, spec.Locale.Trim(), StringComparison.OrdinalIgnoreCase));
            if (result is null ||
                string.IsNullOrWhiteSpace(result.AppInfo.Id) ||
                string.IsNullOrWhiteSpace(result.After.Id))
            {
                throw new InvalidOperationException(
                    $"App Store Connect did not return authoritative App Information state for locale '{spec.Locale}'.");
            }

            ValidateAppleAppInfoField(spec.Locale, "name", spec.Metadata.Name, result.After.Name);
            ValidateAppleAppInfoField(spec.Locale, "subtitle", spec.Metadata.Subtitle, result.After.Subtitle);
            ValidateAppleAppInfoField(spec.Locale, "privacyPolicyUrl", spec.Metadata.PrivacyPolicyUrl, result.After.PrivacyPolicyUrl);
            ValidateAppleAppInfoField(spec.Locale, "privacyChoicesUrl", spec.Metadata.PrivacyChoicesUrl, result.After.PrivacyChoicesUrl);
            ValidateAppleAppInfoField(spec.Locale, "privacyPolicyText", spec.Metadata.PrivacyPolicyText, result.After.PrivacyPolicyText);
        }
    }

    private static void ValidateAppleAppInfoField(
        string locale,
        string field,
        string? expected,
        string? observed)
    {
        if (expected is null || string.Equals(expected, observed, StringComparison.Ordinal))
            return;

        throw new InvalidOperationException(
            $"App Store Connect did not confirm App Information field '{field}' for locale '{locale}'.");
    }

    internal static (AppStoreConnectAppInfoMetadataSpec Spec, string ConfigPath)[] LoadAppleAppInfoSpecs(
        PowerForgeAppleReleasePlan plan)
    {
        var paths = new List<string>();
        if (!string.IsNullOrWhiteSpace(plan.AppInfoConfigPath))
            paths.Add(plan.AppInfoConfigPath!);
        paths.AddRange(plan.AppInfoConfigPaths.Where(static path => !string.IsNullOrWhiteSpace(path)));

        return paths
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(path =>
            {
                var json = PowerForgeReleaseService.ReadApprovedMutationInputText(plan, path);
                var spec = JsonSerializer.Deserialize<AppStoreConnectAppInfoMetadataSpec>(json, PowerForgeJson.ConfigRead)
                    ?? throw new InvalidOperationException($"Unable to deserialize App Information metadata config: {path}");
                if (string.IsNullOrWhiteSpace(spec.AppId))
                    throw new InvalidOperationException($"App Information metadata config must declare AppId: {path}");
                return (spec, path);
            })
            .ToArray();
    }

    private static AppStoreConnectAppInfoMetadataSpec[] ResolveMatchingAppInfoSpecs(
        (AppStoreConnectAppInfoMetadataSpec Spec, string ConfigPath)[] specs,
        PowerForgeAppleAppReleaseTargetPlan app)
    {
        var matches = specs
            .Where(candidate =>
                string.Equals(candidate.Spec.AppId.Trim(), app.AppStoreConnectAppId, StringComparison.OrdinalIgnoreCase))
            .ToArray();
        if (matches.Length == 0)
            throw new InvalidOperationException($"No App Information metadata config matches Apple app '{app.Name}' ({app.AppStoreConnectAppId}).");

        var duplicateLocale = matches
            .GroupBy(candidate => candidate.Spec.Locale?.Trim() ?? string.Empty, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault(group => group.Count() > 1);
        if (duplicateLocale is not null)
            throw new InvalidOperationException($"Multiple App Information metadata configs match Apple app '{app.Name}' and locale '{duplicateLocale.Key}'.");
        foreach (var candidate in matches)
            ValidateAppleAppInfoMetadataPreflight(candidate);

        return matches.Select(static candidate => candidate.Spec).ToArray();
    }

    private static void ValidateAppleAppInfoMetadataPreflight(
        (AppStoreConnectAppInfoMetadataSpec Spec, string ConfigPath) configured)
    {
        if (string.IsNullOrWhiteSpace(configured.Spec.Locale))
        {
            throw new InvalidOperationException(
                $"App Information metadata config must declare Locale: {configured.ConfigPath}");
        }
        if (configured.Spec.Metadata is null)
        {
            throw new InvalidOperationException(
                $"App Information metadata config must declare a Metadata object: {configured.ConfigPath}");
        }
    }

    internal static Dictionary<string, AppStoreConnectAppInfoMetadataSpec[]> IndexAppInfoSpecsByAppId(
        (AppStoreConnectAppInfoMetadataSpec Spec, string ConfigPath)[] specs,
        PowerForgeAppleAppReleaseTargetPlan[] apps)
    {
        var indexed = new Dictionary<string, AppStoreConnectAppInfoMetadataSpec[]>(StringComparer.OrdinalIgnoreCase);
        foreach (var app in apps)
        {
            var appId = app.AppStoreConnectAppId!;
            if (!indexed.ContainsKey(appId))
                indexed.Add(appId, ResolveMatchingAppInfoSpecs(specs, app));
        }

        return indexed;
    }
}
