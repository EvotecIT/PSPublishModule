using System.Text.Json;

namespace PowerForge;

internal static partial class AppleReleaseSpecInputs
{
    internal static (AppStoreConnectVersionMetadataSpec Spec, string ConfigPath)[] LoadAppleMetadataSpecs(PowerForgeAppleReleasePlan plan)
    {
        var paths = new List<string>();
        if (!string.IsNullOrWhiteSpace(plan.MetadataConfigPath))
            paths.Add(plan.MetadataConfigPath!);
        paths.AddRange(plan.MetadataConfigPaths.Where(static path => !string.IsNullOrWhiteSpace(path)));

        return paths
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(path =>
            {
                var json = PowerForgeReleaseService.ReadApprovedMutationInputText(plan, path);
                var spec = JsonSerializer.Deserialize<AppStoreConnectVersionMetadataSpec>(json, PowerForgeJson.ConfigRead)
                    ?? throw new InvalidOperationException($"Unable to deserialize App Store version metadata config: {path}");
                return (spec, path);
            })
            .ToArray();
    }

    internal static void ValidateAppleMetadataPreflight(
        (AppStoreConnectVersionMetadataSpec Spec, string ConfigPath) configured)
    {
        var localized = configured.Spec.Metadata is not null &&
            AppStoreConnectClient.GetSuppliedLocalizationFields(configured.Spec.Metadata).Length > 0;
        if (localized && string.IsNullOrWhiteSpace(configured.Spec.Locale))
        {
            throw new InvalidOperationException(
                $"App Store version metadata config must declare Locale: {configured.ConfigPath}");
        }
        if (!localized && configured.Spec.Copyright is null)
        {
            throw new InvalidOperationException(
                $"App Store version metadata config must declare copyright or localized metadata: {configured.ConfigPath}");
        }
        if (configured.Spec.Copyright is not null && string.IsNullOrWhiteSpace(configured.Spec.Copyright))
            throw new InvalidOperationException($"App Store version metadata copyright cannot be empty: {configured.ConfigPath}");
    }

    internal static (AppStoreConnectVersionMetadataSpec Spec, string ConfigPath)[] ResolveMatchingMetadataSpecs(
        (AppStoreConnectVersionMetadataSpec Spec, string ConfigPath)[] specs,
        PowerForgeAppleAppReleaseTargetPlan app,
        string marketingVersion,
        bool required = false)
    {
        var matches = specs
            .Where(candidate => MetadataSpecMatches(candidate.Spec, app, marketingVersion))
            .ToArray();
        var duplicateLocale = matches.Where(candidate => candidate.Spec.Metadata is not null &&
                AppStoreConnectClient.GetSuppliedLocalizationFields(candidate.Spec.Metadata).Length > 0)
            .GroupBy(candidate => candidate.Spec.Locale?.Trim() ?? string.Empty, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault(group => group.Count() > 1);
        if (duplicateLocale is not null)
            throw new InvalidOperationException($"Multiple App Store metadata configs match Apple app '{app.Name}' version '{marketingVersion}' platform '{app.Platform}' locale '{duplicateLocale.Key}'.");
        if (matches.Length == 0 && required)
        {
            throw new InvalidOperationException(
                $"No App Store metadata config matches Apple app '{app.Name}' " +
                $"(AppStoreConnectAppId '{app.AppStoreConnectAppId}', platform '{app.Platform}', version '{marketingVersion}').");
        }

        return matches;
    }

    private static bool MetadataSpecMatches(
        AppStoreConnectVersionMetadataSpec spec,
        PowerForgeAppleAppReleaseTargetPlan app,
        string marketingVersion)
    {
        var appIdMatches = string.IsNullOrWhiteSpace(spec.AppId) ||
                           string.Equals(spec.AppId.Trim(), app.AppStoreConnectAppId, StringComparison.OrdinalIgnoreCase);
        var specVersionString = string.IsNullOrWhiteSpace(spec.VersionString) ? null : spec.VersionString!.Trim();
        var versionMatches = (spec.UseReleaseVersion && specVersionString is null) ||
                             string.Equals(specVersionString, marketingVersion, StringComparison.OrdinalIgnoreCase);
        return appIdMatches && versionMatches && spec.Platform == app.Platform;
    }
}
