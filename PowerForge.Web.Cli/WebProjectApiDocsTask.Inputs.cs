using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using PowerForge.Web;
using static PowerForge.Web.Cli.WebPipelineStepArgs;

namespace PowerForge.Web.Cli;

internal static partial class WebProjectApiDocsTask
{
    private static HashSet<string> ParseProjectApiTokenSet(string? value)
    {
        var items = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(value))
            return items;

        foreach (var token in value.Split(new[] { ',', ';', '|' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var normalized = WebProjectCatalogTask.NormalizeSlug(token);
            if (!string.IsNullOrWhiteSpace(normalized))
                items.Add(normalized);
        }

        return items;
    }

    private static string NormalizeProjectApiMode(string? value)
    {
        var normalized = value?.Trim().ToLowerInvariant();
        return normalized is "dotnet" or "csharp" ? "dotnet" : "powershell";
    }

    private static IReadOnlyList<string> ResolveProjectApiPlaceholderMarkers(JsonElement step)
    {
        var values = GetArrayOfStrings(step, "placeholderMarkers") ??
                     GetArrayOfStrings(step, "placeholder-markers");
        if (values is { Length: > 0 })
        {
            return values
                .Where(static value => !string.IsNullOrWhiteSpace(value))
                .Select(static value => value.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }

        return DefaultProjectApiPlaceholderMarkers;
    }

    private static List<ProjectApiInputCandidate> DiscoverProjectApiInputs(
        string slug,
        string sourcesRoot,
        string apiRoot,
        IReadOnlyList<string> sourceApiCandidates,
        IReadOnlyList<string> placeholderMarkers)
    {
        var discovered = new List<ProjectApiInputCandidate>();
        foreach (var root in EnumerateProjectApiRoots(slug, sourcesRoot, apiRoot, sourceApiCandidates))
        {
            if (TryBuildPowerShellProjectApiInput(root, placeholderMarkers, out var powerShellCandidate))
                discovered.Add(powerShellCandidate!);
            if (TryBuildDotNetProjectApiInput(root, placeholderMarkers, out var dotNetCandidate))
                discovered.Add(dotNetCandidate!);
        }

        return discovered
            .GroupBy(candidate => candidate.Type, StringComparer.OrdinalIgnoreCase)
            .Select(static group => group.First())
            .ToList();
    }

    private static IEnumerable<string> EnumerateProjectApiRoots(
        string slug,
        string sourcesRoot,
        string apiRoot,
        IReadOnlyList<string> sourceApiCandidates)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (!string.IsNullOrWhiteSpace(apiRoot))
        {
            var directRoot = Path.Combine(apiRoot, slug);
            var full = Path.GetFullPath(directRoot);
            if (seen.Add(full) && Directory.Exists(full))
                yield return full;
        }

        if (!string.IsNullOrWhiteSpace(sourcesRoot) && Directory.Exists(sourcesRoot))
        {
            var resolved = WebProjectDocsSyncTask.ResolveExistingProjectSourcePath(sourcesRoot, slug, sourceApiCandidates);
            if (!string.IsNullOrWhiteSpace(resolved))
            {
                var full = Path.GetFullPath(resolved);
                if (seen.Add(full) && Directory.Exists(full))
                    yield return full;
            }
        }
    }

    private static string BuildExpectedProjectApiSourcePath(
        string slug,
        string sourcesRoot,
        string apiRoot,
        IReadOnlyList<string> sourceApiCandidates)
    {
        if (!string.IsNullOrWhiteSpace(apiRoot))
            return Path.GetFullPath(Path.Combine(apiRoot, slug));
        return WebProjectDocsSyncTask.ResolveExistingProjectSourcePath(sourcesRoot, slug, sourceApiCandidates);
    }

    private static bool TryBuildPowerShellProjectApiInput(
        string root,
        IReadOnlyList<string> placeholderMarkers,
        out ProjectApiInputCandidate? candidate)
    {
        candidate = null;
        var powerShellRoot = ResolveExistingSubdirectory(root, "powershell", "PowerShell");
        if (string.IsNullOrWhiteSpace(powerShellRoot))
            powerShellRoot = root;

        var helpFile = Directory.Exists(powerShellRoot)
            ? Directory.GetFiles(powerShellRoot, "*-help.xml", SearchOption.AllDirectories)
                .OrderBy(static path => path, StringComparer.OrdinalIgnoreCase)
                .FirstOrDefault()
            : null;
        helpFile ??= Directory.Exists(powerShellRoot)
            ? Directory.GetFiles(powerShellRoot, "*help.xml", SearchOption.AllDirectories)
                .OrderBy(static path => path, StringComparer.OrdinalIgnoreCase)
                .FirstOrDefault()
            : null;
        if (string.IsNullOrWhiteSpace(helpFile))
            return false;

        var examplesPath = ResolveExistingSubdirectory(powerShellRoot, "examples", "Examples", "content/examples");
        var manifestPath = Directory.Exists(powerShellRoot)
            ? Directory.GetFiles(powerShellRoot, "*.psd1", SearchOption.AllDirectories)
                .OrderBy(static path => path, StringComparer.OrdinalIgnoreCase)
                .FirstOrDefault()
            : null;
        var commandMetadataPath = Directory.Exists(powerShellRoot)
            ? Directory.GetFiles(powerShellRoot, "command-metadata.json", SearchOption.AllDirectories)
                .OrderBy(static path => path, StringComparer.OrdinalIgnoreCase)
                .FirstOrDefault()
            : null;
        var hasPlaceholder = TryDetectPlaceholderContent(helpFile, placeholderMarkers, out var placeholderPath);
        if (!hasPlaceholder && !string.IsNullOrWhiteSpace(examplesPath))
            hasPlaceholder = TryDetectPlaceholderContent(examplesPath, placeholderMarkers, out placeholderPath);

        candidate = new ProjectApiInputCandidate
        {
            Type = "PowerShell",
            RootPath = powerShellRoot,
            HelpPath = Path.GetFullPath(helpFile),
            PowerShellManifestPath = string.IsNullOrWhiteSpace(manifestPath) ? null : Path.GetFullPath(manifestPath),
            PowerShellCommandMetadataPath = string.IsNullOrWhiteSpace(commandMetadataPath) ? null : Path.GetFullPath(commandMetadataPath),
            PowerShellExamplesPath = string.IsNullOrWhiteSpace(examplesPath) ? null : Path.GetFullPath(examplesPath),
            HasPlaceholderContent = hasPlaceholder,
            PlaceholderPath = placeholderPath
        };
        return true;
    }

    private static string? ResolveExistingSubdirectory(string root, params string[] candidates)
    {
        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
            return null;

        foreach (var candidate in candidates)
        {
            var full = Path.Combine(root, candidate.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar));
            if (Directory.Exists(full))
                return Path.GetFullPath(full);
        }

        return null;
    }

    private static bool TryDetectPlaceholderContent(
        string path,
        IReadOnlyList<string> placeholderMarkers,
        out string placeholderPath)
    {
        placeholderPath = string.Empty;
        if (string.IsNullOrWhiteSpace(path))
            return false;

        if (File.Exists(path))
        {
            if (ContainsPlaceholderMarker(File.ReadAllText(path), placeholderMarkers))
            {
                placeholderPath = Path.GetFullPath(path);
                return true;
            }

            return false;
        }

        if (!Directory.Exists(path))
            return false;

        foreach (var filePath in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories)
                     .Where(static file => HasPlaceholderScanExtension(file))
                     .OrderBy(static file => file, StringComparer.OrdinalIgnoreCase))
        {
            var content = File.ReadAllText(filePath);
            if (!ContainsPlaceholderMarker(content, placeholderMarkers))
                continue;

            placeholderPath = Path.GetFullPath(filePath);
            return true;
        }

        return false;
    }

    private static bool HasPlaceholderScanExtension(string filePath)
    {
        var extension = Path.GetExtension(filePath);
        return extension.Equals(".md", StringComparison.OrdinalIgnoreCase) ||
               extension.Equals(".xml", StringComparison.OrdinalIgnoreCase) ||
               extension.Equals(".txt", StringComparison.OrdinalIgnoreCase) ||
               extension.Equals(".ps1", StringComparison.OrdinalIgnoreCase) ||
               extension.Equals(".psm1", StringComparison.OrdinalIgnoreCase);
    }

    private static bool ContainsPlaceholderMarker(string content, IReadOnlyList<string> placeholderMarkers)
    {
        if (string.IsNullOrWhiteSpace(content) || placeholderMarkers is null || placeholderMarkers.Count == 0)
            return false;

        foreach (var marker in placeholderMarkers)
        {
            if (string.IsNullOrWhiteSpace(marker))
                continue;
            if (content.IndexOf(marker, StringComparison.OrdinalIgnoreCase) >= 0)
                return true;
        }

        return false;
    }

    private static ProjectApiInputCandidate? SelectProjectApiInput(
        IReadOnlyList<ProjectApiInputCandidate> discoveredInputs,
        string preferredApiMode,
        bool hasPowerShell,
        bool hasDotNet)
    {
        if (discoveredInputs is null || discoveredInputs.Count == 0)
            return null;

        if (hasPowerShell && hasDotNet)
        {
            var preferredType = preferredApiMode.Equals("dotnet", StringComparison.OrdinalIgnoreCase) ? "CSharp" : "PowerShell";
            var preferred = discoveredInputs.FirstOrDefault(candidate => candidate.Type.Equals(preferredType, StringComparison.OrdinalIgnoreCase));
            if (preferred is not null)
                return preferred;
        }

        if (hasPowerShell)
        {
            var powerShell = discoveredInputs.FirstOrDefault(candidate => candidate.Type.Equals("PowerShell", StringComparison.OrdinalIgnoreCase));
            if (powerShell is not null)
                return powerShell;
        }

        if (hasDotNet)
        {
            var dotNet = discoveredInputs.FirstOrDefault(candidate => candidate.Type.Equals("CSharp", StringComparison.OrdinalIgnoreCase));
            if (dotNet is not null)
                return dotNet;
        }

        return discoveredInputs[0];
    }

    private static ProjectApiDocsPreparedInput BuildProjectApiDocsPreparedInput(
        WebProjectCatalogTask.ProjectCatalogEntry project,
        string slug,
        ProjectApiInputCandidate selected,
        string outRoot,
        bool cleanOutput,
        string? cssHref,
        SiteSpec? siteSpec,
        string language,
        string navSurfaceName,
        string? siteBaseUrl,
        ProjectApiDocsCatalogOverrides? apiDocsOverrides)
    {
        var name = WebProjectCatalogTask.NormalizeOptionalString(project.Name) ?? slug;
        var hubPath = WebProjectCatalogTask.NormalizeOptionalString(project.HubPath)?.Replace('\\', '/') ?? $"/projects/{slug}/";
        var overviewRoute = EnsureProjectRouteTrailingSlash(hubPath);
        var apiRoute = overviewRoute + "api/";
        var docsRoute = overviewRoute + "docs/";
        var examplesRoute = overviewRoute + "examples/";
        var overviewUrl = ResolveProjectApiCollectionUrl(siteSpec, "projects", overviewRoute, language);
        var docsHomeUrl = ResolveProjectApiCollectionRelativeUrl(siteSpec, "projects", overviewRoute, language);
        var docsUrl = ResolveProjectApiCollectionUrl(siteSpec, "docs", docsRoute, language);
        var apiUrl = ResolveProjectApiCollectionRelativeUrl(siteSpec, "projects", apiRoute, language);
        var apiBaseUrl = apiUrl.TrimEnd('/');
        var examplesUrl = ResolveProjectApiCollectionUrl(siteSpec, "examples", examplesRoute, language);
        var outputPath = Path.Combine(outRoot, slug, "api");
        var templateTokens = BuildProjectApiTemplateTokens(project, slug, name, overviewUrl, docsUrl, apiUrl, examplesUrl);
        var node = new JsonObject
        {
            ["id"] = slug,
            ["title"] = $"{name} API Reference",
            ["out"] = outputPath,
            ["baseUrl"] = apiBaseUrl,
            ["siteBaseUrl"] = siteBaseUrl,
            ["language"] = string.IsNullOrWhiteSpace(language) ? "en" : language,
            ["docsHome"] = docsHomeUrl,
            ["navContextPath"] = "/",
            ["navContextProject"] = slug,
            ["navSurface"] = string.IsNullOrWhiteSpace(navSurfaceName) ? "main" : navSurfaceName,
            ["type"] = selected.Type,
            ["templateTokens"] = templateTokens
        };

        if (!string.IsNullOrWhiteSpace(cssHref))
            node["css"] = cssHref;
        if (!string.IsNullOrWhiteSpace(apiDocsOverrides?.RelatedContentManifest))
            node["relatedContentManifest"] = apiDocsOverrides.RelatedContentManifest;
        if (apiDocsOverrides?.RelatedContentManifests is { Length: > 0 })
            node["relatedContentManifests"] = new JsonArray(apiDocsOverrides.RelatedContentManifests.Select(static path => (JsonNode?)path).ToArray());
        if (!string.IsNullOrWhiteSpace(apiDocsOverrides?.QuickStartTypes))
            node["quickStartTypes"] = apiDocsOverrides.QuickStartTypes;
        if (!string.IsNullOrWhiteSpace(selected.HelpPath))
            node["helpPath"] = selected.HelpPath;
        if (!string.IsNullOrWhiteSpace(selected.PowerShellManifestPath))
            node["psManifestPath"] = selected.PowerShellManifestPath;
        if (!string.IsNullOrWhiteSpace(selected.PowerShellCommandMetadataPath))
            node["psCommandMetadataPath"] = selected.PowerShellCommandMetadataPath;
        if (!string.IsNullOrWhiteSpace(selected.PowerShellExamplesPath))
            node["psExamplesPath"] = selected.PowerShellExamplesPath;
        if (!string.IsNullOrWhiteSpace(selected.XmlPath))
            node["xml"] = selected.XmlPath;
        if (selected.XmlPaths is { Length: > 1 })
            node["xmls"] = new JsonArray(selected.XmlPaths.Select(static path => (JsonNode?)path).ToArray());
        if (!string.IsNullOrWhiteSpace(selected.AssemblyPath))
            node["assembly"] = selected.AssemblyPath;
        if (selected.AssemblyPaths is { Length: > 1 })
            node["assemblies"] = new JsonArray(selected.AssemblyPaths.Select(static path => (JsonNode?)path).ToArray());

        return new ProjectApiDocsPreparedInput
        {
            Slug = slug,
            OutputPath = outputPath,
            InputNode = node,
            SuiteEntry = new WebApiDocsSuiteEntry
            {
                Id = slug,
                Label = name,
                Href = apiUrl,
                Summary = ResolveProjectApiSummary(project, name)
            },
            CleanOutput = cleanOutput,
            HasQuickStartTypes = !string.IsNullOrWhiteSpace(apiDocsOverrides?.QuickStartTypes),
            RelatedContentManifestPaths = apiDocsOverrides?.RelatedContentManifestPaths ?? Array.Empty<string>()
        };
    }

    private static string ResolveProjectApiNavSurfaceName(string? language, string? configuredNavSurface)
    {
        var configured = WebProjectCatalogTask.NormalizeOptionalString(configuredNavSurface);
        if (!string.IsNullOrWhiteSpace(configured))
            return configured;

        var normalizedLanguage = WebProjectCatalogTask.NormalizeOptionalString(language) ?? "en";
        return normalizedLanguage.Equals("en", StringComparison.OrdinalIgnoreCase)
            ? "main"
            : $"main-{normalizedLanguage}";
    }

    private static SiteSpec? TryLoadProjectApiSiteSpec(string? siteConfigPath, WebConsoleLogger? logger)
    {
        if (string.IsNullOrWhiteSpace(siteConfigPath) || !File.Exists(siteConfigPath))
            return null;

        try
        {
            var (spec, _) = WebSiteSpecLoader.LoadWithPath(siteConfigPath, WebCliJson.Options);
            return spec;
        }
        catch (Exception ex)
        {
            logger?.Warn($"project-apidocs: unable to load site config for localized project routes ({ex.GetType().Name}: {ex.Message})");
            return null;
        }
    }

    private static ProjectApiDocsCatalogOverrides? GetProjectApiDocsOverrides(WebProjectCatalogTask.ProjectCatalogEntry project, string baseDir)
    {
        if (project?.ExtensionData is null || project.ExtensionData.Count == 0)
            return null;

        foreach (var pair in project.ExtensionData)
        {
            if (!pair.Key.Equals("apiDocs", StringComparison.OrdinalIgnoreCase) &&
                !pair.Key.Equals("api-docs", StringComparison.OrdinalIgnoreCase))
                continue;

            if (pair.Value.ValueKind != JsonValueKind.Object)
                return null;

            var relatedContentManifest = GetString(pair.Value, "relatedContentManifest") ??
                                         GetString(pair.Value, "related-content-manifest");
            var relatedContentManifests = GetArrayOfStrings(pair.Value, "relatedContentManifests") ??
                                          GetArrayOfStrings(pair.Value, "related-content-manifests");
            var quickStartTypes = GetString(pair.Value, "quickStartTypes") ??
                                  GetString(pair.Value, "quickstartTypes") ??
                                  GetString(pair.Value, "quick-start-types");
            if (string.IsNullOrWhiteSpace(relatedContentManifest) &&
                (relatedContentManifests is null || relatedContentManifests.Length == 0) &&
                string.IsNullOrWhiteSpace(quickStartTypes))
            {
                return null;
            }

            return new ProjectApiDocsCatalogOverrides
            {
                RelatedContentManifest = string.IsNullOrWhiteSpace(relatedContentManifest) ? null : ResolvePath(baseDir, relatedContentManifest),
                RelatedContentManifests = relatedContentManifests?
                    .Where(static path => !string.IsNullOrWhiteSpace(path))
                    .Select(path => ResolvePath(baseDir, path) ?? path)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray(),
                QuickStartTypes = WebProjectCatalogTask.NormalizeOptionalString(quickStartTypes)
            };
        }

        return null;
    }
}
