using System.Text.Json;

namespace PowerForge;

/// <summary>
/// Loads, matches and validates the Apple release spec inputs (screenshots, version metadata, App Information,
/// readiness locales, product topology) and hashes the approved Apple plan.
/// </summary>
internal static partial class AppleReleaseSpecInputs
{
    internal static (AppStoreConnectScreenshotSyncSpec Spec, string ConfigPath)[] LoadAppleScreenshotSpecs(PowerForgeAppleReleasePlan plan)
    {
        var paths = new List<string>();
        if (!string.IsNullOrWhiteSpace(plan.ScreenshotConfigPath))
            paths.Add(plan.ScreenshotConfigPath!);
        paths.AddRange(plan.ScreenshotConfigPaths.Where(static path => !string.IsNullOrWhiteSpace(path)));

        return paths
            .Distinct(PathComparison.ForPath(plan.ProjectRoot) == StringComparison.OrdinalIgnoreCase
                ? StringComparer.OrdinalIgnoreCase
                : StringComparer.Ordinal)
            .Select(path =>
            {
                var json = PowerForgeReleaseService.ReadApprovedMutationInputText(plan, path);
                var spec = JsonSerializer.Deserialize<AppStoreConnectScreenshotSyncSpec>(json, PowerForgeJson.ConfigRead)
                    ?? throw new InvalidOperationException($"Unable to deserialize screenshot sync config: {path}");
                return (spec, path);
            })
            .ToArray();
    }

    internal static void ValidateAppleScreenshotPreflight(
        (AppStoreConnectScreenshotSyncSpec Spec, string ConfigPath) configured,
        string? expectedSourceCommit)
    {
        var baseDirectory = Path.GetDirectoryName(configured.ConfigPath) ?? Directory.GetCurrentDirectory();
        var validation = new AppStoreConnectScreenshotSyncConfigValidator()
            .Validate(configured.Spec, baseDirectory, expectedSourceCommit: expectedSourceCommit);
        if (validation.IsValid)
            return;

        var messages = validation.Messages
            .Concat(validation.ScreenshotSets.SelectMany(static set => set.Messages))
            .Distinct(StringComparer.OrdinalIgnoreCase);
        throw new InvalidOperationException(
            $"Screenshot preflight failed for '{configured.ConfigPath}': {string.Join(" ", messages)}");
    }

    internal static (AppStoreConnectScreenshotSyncSpec Spec, string ConfigPath)[] ResolveMatchingScreenshotSpecs(
        (AppStoreConnectScreenshotSyncSpec Spec, string ConfigPath)[] specs,
        PowerForgeAppleAppReleaseTargetPlan app,
        string marketingVersion,
        bool required = false)
    {
        var matches = specs
            .Where(candidate =>
                ScreenshotSpecMatches(candidate.Spec, app, marketingVersion))
            .ToArray();
        AppStoreConnectReleasePreparationService.ValidateScreenshotLocales(matches.Select(static match => match.Spec));
        if (matches.Length == 0 && required)
        {
            throw new InvalidOperationException(
                $"No screenshot sync config matches Apple app '{app.Name}' " +
                $"(AppStoreConnectAppId '{app.AppStoreConnectAppId}', platform '{app.Platform}', version '{marketingVersion}').");
        }

        return matches;
    }

    private static bool ScreenshotSpecMatches(
        AppStoreConnectScreenshotSyncSpec spec,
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

    internal static AppStoreConnectScreenshotSyncSpec BindScreenshotSpec(
        AppStoreConnectScreenshotSyncSpec source,
        PowerForgeAppleAppReleaseTargetPlan app,
        string marketingVersion)
        => new()
        {
            AppId = app.AppStoreConnectAppId!,
            VersionString = marketingVersion,
            VersionId = null,
            UseReleaseVersion = false,
            Platform = app.Platform,
            Locale = source.Locale.Trim(),
            ScreenshotSets = source.ScreenshotSets,
            Quality = source.Quality
        };

}
