using System.Text.RegularExpressions;

namespace PowerForge;

/// <summary>
/// Resolves and validates the WinGet manifest inputs and outputs of a unified release.
/// </summary>
internal static partial class PowerForgeWingetReleaseOutputs
{
    internal static string ResolveWingetPackageVersion(
        PowerForgeReleaseWingetPackage package,
        IReadOnlyList<WingetManifestInstallerEntry> installerEntries)
    {
        var installerVersions = installerEntries
            .Select(entry => entry.Asset.Version?.Trim())
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        if (installerVersions.Length > 1)
            throw new InvalidOperationException($"Winget package '{package.PackageIdentifier}' resolved installers with different versions ({string.Join(", ", installerVersions)}).");

        var packageVersion = package.PackageVersion?.Trim() ?? installerVersions.FirstOrDefault();
        if (string.IsNullOrWhiteSpace(packageVersion))
            throw new InvalidOperationException($"Winget package '{package.PackageIdentifier}' is missing PackageVersion and no installer asset version was available.");
        if (installerVersions.Length > 0 && !string.Equals(packageVersion, installerVersions[0], StringComparison.Ordinal))
            throw new InvalidOperationException($"Winget package '{package.PackageIdentifier}' version '{packageVersion}' does not match installer asset version '{installerVersions[0]}'.");

        return packageVersion!;
    }

    internal static bool IsSafeWingetManifestPathSegment(string? value)
    {
        string segment = value ?? string.Empty;
        if (string.IsNullOrWhiteSpace(segment) || segment != segment.Trim() ||
            segment.EndsWith(".", StringComparison.Ordinal) ||
            segment.IndexOfAny(new[] { '<', '>', ':', '"', '/', '\\', '|', '?', '*' }) >= 0 ||
            segment.Any(char.IsControl) || segment.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            return false;

        string deviceName = segment.Split('.')[0];
        return !IsWindowsReservedDeviceName(deviceName);
    }

    private static bool IsWindowsReservedDeviceName(string deviceName)
    {
        if (deviceName.Equals("CON", StringComparison.OrdinalIgnoreCase) ||
            deviceName.Equals("PRN", StringComparison.OrdinalIgnoreCase) ||
            deviceName.Equals("AUX", StringComparison.OrdinalIgnoreCase) ||
            deviceName.Equals("NUL", StringComparison.OrdinalIgnoreCase) ||
            (deviceName.Length == 4 &&
             (deviceName.StartsWith("COM", StringComparison.OrdinalIgnoreCase) ||
              deviceName.StartsWith("LPT", StringComparison.OrdinalIgnoreCase)) &&
             (deviceName[3] is >= '1' and <= '9' or '¹' or '²' or '³')))
            return true;

        return false;
    }

    internal static bool IsValidWingetPackageIdentifier(string? value)
    {
        // Match WinGet's dot-separated identifier grammar without excluding valid characters such as '+'.
        return value is { Length: <= 128 } &&
               Regex.IsMatch(value, @"^[^.\s\\/:*?""<>|\x01-\x1f]{1,32}(\.[^.\s\\/:*?""<>|\x01-\x1f]{1,32}){1,7}$", RegexOptions.CultureInvariant) &&
               value.Split('.').All(IsSafeWingetManifestPathSegment);
    }

    internal static void ValidateDraftWingetSubmission(PowerForgeReleaseSpec spec, PowerForgeReleaseRequest request)
    {
        var winget = spec.Winget;
        if (spec.GitHub?.IsDraft != true)
            return;
        var submissionEnabled = request.SubmitWinget ??
            (winget?.Submit == true || winget?.Submission?.Enabled == true);
        if (submissionEnabled)
            throw new InvalidOperationException(
                "WinGet submission requires a published GitHub release; draft assets are unavailable to public installer validation.");
    }

    internal static string ResolveWingetOutputPath(
        PowerForgeReleaseWingetOptions winget,
        string configDirectory,
        string? stageRoot)
    {
        if (string.IsNullOrWhiteSpace(winget.OutputPath))
        {
            return !string.IsNullOrWhiteSpace(stageRoot)
                ? Path.Combine(stageRoot!, "Winget")
                : PowerForgeReleaseService.ResolveOutputPath(configDirectory, Path.Combine("Artifacts", "Winget"));
        }

        if (!Path.IsPathRooted(winget.OutputPath) && !string.IsNullOrWhiteSpace(stageRoot))
            return Path.GetFullPath(Path.Combine(stageRoot!, winget.OutputPath!));

        return PowerForgeReleaseService.ResolveOutputPath(configDirectory, winget.OutputPath!);
    }

    internal static void IncludeWingetOutputsInReleaseAssets(PowerForgeReleaseResult result)
    {
        if (result.WingetManifestPaths.Length == 0)
            return;

        var entries = result.ReleaseAssetEntries.ToList();
        foreach (var path in result.WingetManifestPaths
                     .Where(path => !string.IsNullOrWhiteSpace(path) && File.Exists(path))
                     .Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (entries.Any(entry => string.Equals(entry.Path, path, StringComparison.OrdinalIgnoreCase)
                                     || string.Equals(entry.StagedPath, path, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            entries.Add(new PowerForgeReleaseAssetEntry
            {
                Path = path,
                Category = PowerForgeReleaseAssetCategory.Other,
                Source = "Winget"
            });
        }

        result.ReleaseAssetEntries = entries.ToArray();
        result.ReleaseAssets = result.ReleaseAssetEntries
            .Select(entry => entry.StagedPath ?? entry.Path)
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray()!;
    }

    internal static WingetManifestInstallerEntry ResolveWingetInstallerEntry(
        PowerForgeReleaseWingetInstaller installer,
        PowerForgeReleaseWingetOptions winget,
        PowerForgeReleaseWingetPackage package,
        IReadOnlyList<PowerForgeReleaseAssetEntry> assets,
        IReadOnlyList<PowerForgeToolGitHubReleaseResult> toolGitHubReleases)
    {
        var asset = ResolveWingetInstallerAsset(installer, package, assets);

        var installerPath = asset.StagedPath ?? asset.Path;
        if (string.IsNullOrWhiteSpace(installerPath) || !File.Exists(installerPath))
            throw new FileNotFoundException($"Winget asset does not exist on disk: {installerPath}");

        var fileName = Path.GetFileName(installerPath);
        var version = package.PackageVersion?.Trim() ?? asset.Version?.Trim() ?? string.Empty;
        var architecture = string.IsNullOrWhiteSpace(installer.Architecture)
            ? InferWingetArchitecture(asset.Runtime)
            : installer.Architecture!.Trim();
        var urlTemplate = string.IsNullOrWhiteSpace(installer.UrlTemplate)
            ? winget.InstallerUrlTemplate
            : installer.UrlTemplate;
        var url = !string.IsNullOrWhiteSpace(urlTemplate)
            ? ApplyWingetUrlTemplate(
                urlTemplate!,
                package.PackageIdentifier,
                version,
                fileName,
                asset.Target,
                asset.Runtime,
                asset.Framework)
            : ResolveGitHubReleaseDownloadUrl(asset, toolGitHubReleases);
        if (string.IsNullOrWhiteSpace(url))
            throw new InvalidOperationException($"Winget package '{package.PackageIdentifier}' requires InstallerUrlTemplate, installer UrlTemplate, or matching PublishToolGitHub release output.");
        var resolvedUrl = url!;

        return new WingetManifestInstallerEntry
        {
            Asset = asset,
            Architecture = architecture,
            InstallerType = string.IsNullOrWhiteSpace(installer.InstallerType) ? "zip" : installer.InstallerType,
            NestedInstallerType = installer.NestedInstallerType,
            RelativeFilePath = installer.RelativeFilePath,
            PortableCommandAlias = installer.PortableCommandAlias,
            InstallerUrl = resolvedUrl,
            InstallerSha256 = PowerForgeReleaseService.ComputeSha256(installerPath)
        };
    }

    internal static PowerForgeReleaseAssetEntry ResolveWingetInstallerAsset(
        PowerForgeReleaseWingetInstaller installer,
        PowerForgeReleaseWingetPackage package,
        IReadOnlyList<PowerForgeReleaseAssetEntry> assets)
    {
        var matches = assets.Where(candidate =>
            candidate.Category == installer.Category &&
            (string.IsNullOrWhiteSpace(installer.Target) || string.Equals(candidate.Target, installer.Target, StringComparison.OrdinalIgnoreCase)) &&
            (string.IsNullOrWhiteSpace(installer.Runtime) || string.Equals(candidate.Runtime, installer.Runtime, StringComparison.OrdinalIgnoreCase)) &&
            (string.IsNullOrWhiteSpace(installer.Framework) || string.Equals(candidate.Framework, installer.Framework, StringComparison.OrdinalIgnoreCase)) &&
            (installer.Style is not { } style || string.Equals(candidate.Style, style.ToString(), StringComparison.OrdinalIgnoreCase)))
            .ToArray();

        if (matches.Length == 0)
        {
            throw new InvalidOperationException(
                $"Winget package '{package.PackageIdentifier}' could not match an asset for Category={installer.Category}, Target={installer.Target ?? "*"}, Runtime={installer.Runtime ?? "*"}, Framework={installer.Framework ?? "*"}, Style={installer.Style?.ToString() ?? "*"}.");
        }

        if (matches.Length > 1)
        {
            throw new InvalidOperationException(
                $"Winget package '{package.PackageIdentifier}' matched multiple assets for Category={installer.Category}, Target={installer.Target ?? "*"}, Runtime={installer.Runtime ?? "*"}, Framework={installer.Framework ?? "*"}, Style={installer.Style?.ToString() ?? "*"}. Specify a unique installer asset selector.");
        }

        return matches[0];
    }

    private static string? ResolveGitHubReleaseDownloadUrl(
        PowerForgeReleaseAssetEntry asset,
        IReadOnlyList<PowerForgeToolGitHubReleaseResult> toolGitHubReleases)
    {
        var release = toolGitHubReleases.FirstOrDefault(candidate =>
            !string.IsNullOrWhiteSpace(candidate.TagName) &&
            !string.IsNullOrWhiteSpace(candidate.Owner) &&
            !string.IsNullOrWhiteSpace(candidate.Repository) &&
            string.Equals(candidate.Target, asset.Target, StringComparison.OrdinalIgnoreCase) &&
            (string.IsNullOrWhiteSpace(asset.Version) || string.Equals(candidate.Version, asset.Version, StringComparison.OrdinalIgnoreCase)));
        if (release is null)
            return null;

        var fileName = Path.GetFileName(asset.StagedPath ?? asset.Path);
        return $"https://github.com/{release.Owner}/{release.Repository}/releases/download/{Uri.EscapeDataString(release.TagName)}/{Uri.EscapeDataString(fileName)}";
    }

    private static string ApplyWingetUrlTemplate(
        string template,
        string packageIdentifier,
        string packageVersion,
        string fileName,
        string? target,
        string? runtime,
        string? framework)
    {
        return template
            .Replace("{PackageIdentifier}", Uri.EscapeDataString(packageIdentifier))
            .Replace("{PackageVersion}", Uri.EscapeDataString(packageVersion))
            .Replace("{FileName}", Uri.EscapeDataString(fileName))
            .Replace("{Target}", Uri.EscapeDataString(target ?? string.Empty))
            .Replace("{Runtime}", Uri.EscapeDataString(runtime ?? string.Empty))
            .Replace("{Framework}", Uri.EscapeDataString(framework ?? string.Empty));
    }

    private static string InferWingetArchitecture(string? runtime)
    {
        var normalized = (runtime ?? string.Empty).Trim();
        if (normalized.EndsWith("arm64", StringComparison.OrdinalIgnoreCase))
            return "arm64";
        if (normalized.EndsWith("x64", StringComparison.OrdinalIgnoreCase))
            return "x64";
        if (normalized.EndsWith("x86", StringComparison.OrdinalIgnoreCase))
            return "x86";

        throw new InvalidOperationException($"Could not infer Winget architecture from runtime '{runtime ?? "<null>"}'. Set the installer Architecture explicitly.");
    }
}
