using System;
using System.Linq;
using System.Text.Json;
using PowerForge;
using PowerForge.Web;
using static PowerForge.Web.Cli.WebPipelineStepArgs;

namespace PowerForge.Web.Cli;

internal static partial class WebLlmsTask
{
    internal static void ExecuteLlms(JsonElement step, string baseDir, WebPipelineStepResult stepResult)
    {
        var siteRoot = ResolvePath(baseDir, GetString(step, "siteRoot") ?? GetString(step, "site-root"));
        if (string.IsNullOrWhiteSpace(siteRoot))
            throw new InvalidOperationException("llms requires siteRoot.");

        var apiLevelText = GetString(step, "apiLevel") ?? GetString(step, "api-level");
        var contentKindText = GetString(step, "contentKind") ?? GetString(step, "content-kind");
        var installPolicyText = GetString(step, "installPolicy") ?? GetString(step, "install-policy");
        var apiIndexPaths = (GetArrayOfStrings(step, "apiIndexes") ??
                             GetArrayOfStrings(step, "api-indexes") ??
                             Array.Empty<string>())
            .Select(path => ResolvePath(baseDir, path))
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .Select(path => path!)
            .ToArray();
        var packageFiles = (GetArrayOfStrings(step, "packageFiles") ??
                            GetArrayOfStrings(step, "package-files") ??
                            Array.Empty<string>())
            .Select(path => ResolvePath(baseDir, path))
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .Select(path => path!)
            .ToArray();
        var res = WebLlmsGenerator.Generate(new WebLlmsOptions
        {
            SiteRoot = siteRoot,
            ContentKind = ParseLlmsContentKind(contentKindText),
            InstallCommandPolicy = ParseLlmsInstallCommandPolicy(installPolicyText),
            PublicationCatalogPath = ResolvePath(baseDir, GetString(step, "publicationCatalog") ?? GetString(step, "publication-catalog")),
            NuGetOwner = GetString(step, "nugetOwner") ?? GetString(step, "nuget-owner"),
            PowerShellGalleryOwner = GetString(step, "powerShellGalleryOwner") ?? GetString(step, "powershell-gallery-owner"),
            PublicationCatalogMaxAgeHours = GetInt(step, "publicationCatalogMaxAgeHours") ??
                                            GetInt(step, "publication-catalog-max-age-hours") ?? 0,
            ProjectFile = ResolvePath(baseDir, GetString(step, "project")),
            PackageFiles = packageFiles,
            ApiIndexPath = ResolvePath(baseDir, GetString(step, "apiIndex") ?? GetString(step, "api-index")),
            ApiIndexPaths = apiIndexPaths,
            ApiBase = GetString(step, "apiBase") ?? GetString(step, "api-base") ?? "/api",
            Name = GetString(step, "name"),
            PackageId = GetString(step, "package") ?? GetString(step, "packageId"),
            Version = GetString(step, "version"),
            QuickstartPath = ResolvePath(baseDir, GetString(step, "quickstart")),
            Overview = GetString(step, "overview"),
            License = GetString(step, "license"),
            Targets = GetString(step, "targets"),
            ExtraContentPath = ResolvePath(baseDir, GetString(step, "extra")),
            DiscoveryContentPath = ResolvePath(baseDir, GetString(step, "discovery")),
            ApiDetailLevel = ParseApiDetailLevel(apiLevelText),
            ApiMaxTypes = GetInt(step, "apiMaxTypes") ?? 200,
            ApiMaxMembers = GetInt(step, "apiMaxMembers") ?? 2000
        });
        stepResult.Success = true;
        stepResult.Message = res.PackageCount == 0
            ? "LLMS generated (site)"
            : $"LLMS generated ({res.Version}; {res.InstallCommandCount}/{res.PackageCount} installation commands)";
        if (res.Warnings.Length > 0)
            stepResult.Message += $"; {res.Warnings.Length} warnings: {string.Join(" | ", res.Warnings)}";
    }
}
