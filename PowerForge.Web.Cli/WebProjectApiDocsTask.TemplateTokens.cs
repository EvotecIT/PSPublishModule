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
    private static JsonObject BuildProjectApiTemplateTokens(
        WebProjectCatalogTask.ProjectCatalogEntry project,
        string slug,
        string name,
        string overviewUrl,
        string docsUrl,
        string apiUrl,
        string examplesUrl)
    {
        var sourceUrl = WebProjectCatalogTask.NormalizeOptionalString(GetProjectLink(project, "source"));
        if (string.IsNullOrWhiteSpace(sourceUrl) && !string.IsNullOrWhiteSpace(project.GitHubRepo))
            sourceUrl = $"https://github.com/{project.GitHubRepo.Trim()}";

        var websiteUrl = WebProjectCatalogTask.NormalizeOptionalString(project.ExternalUrl) ??
                         WebProjectCatalogTask.NormalizeOptionalString(GetProjectLink(project, "website"));
        var releasesUrl = WebProjectCatalogTask.NormalizeOptionalString(GetProjectLink(project, "releases")) ??
                          WebProjectCatalogTask.NormalizeOptionalString(project.Metrics?.Release?.LatestUrl);
        var changelogUrl = WebProjectCatalogTask.NormalizeOptionalString(GetProjectLink(project, "changelog"));
        if (WebProjectCatalogTask.IsDefaultGitHubChangelogLink(changelogUrl, project.GitHubRepo))
            changelogUrl = null;
        var downloadsSurfaceVisible = WebProjectCatalogTask.TryGetProjectSurfaceValue(project.Surfaces, "downloads") ?? true;
        var downloadsUrl = WebProjectCatalogTask.NormalizeOptionalString(GetProjectLink(project, "downloads")) ??
                           WebProjectCatalogTask.NormalizeOptionalString(GetProjectLink(project, "powerShellGallery")) ??
                           WebProjectCatalogTask.NormalizeOptionalString(project.Metrics?.PowerShellGallery?.GalleryUrl) ??
                           WebProjectCatalogTask.NormalizeOptionalString(project.Metrics?.NuGet?.PackageUrl);
        if (!downloadsSurfaceVisible)
            downloadsUrl = null;

        var docsVisible = (WebProjectCatalogTask.TryGetProjectSurfaceValue(project.Surfaces, "docs") ?? false);
        var examplesVisible = (WebProjectCatalogTask.TryGetProjectSurfaceValue(project.Surfaces, "examples") ?? false);
        var safeDocsUrl = docsVisible ? docsUrl : overviewUrl;
        var safeExamplesUrl = examplesVisible ? examplesUrl : overviewUrl;
        var description = ResolveProjectApiSummary(project, name);
        var stars = FormatProjectMetric(project.Metrics?.GitHub?.Stars);
        var forks = FormatProjectMetric(project.Metrics?.GitHub?.Forks);
        var openIssues = FormatProjectMetric(project.Metrics?.GitHub?.OpenIssues);
        var (downloadsLabel, downloadsValue) = ResolveProjectDownloadsPresentation(project);
        var downloads = downloadsSurfaceVisible ? FormatProjectMetric(downloadsValue) : null;
        var release = WebProjectCatalogTask.NormalizeOptionalString(project.Metrics?.Release?.LatestTag) ?? WebProjectCatalogTask.NormalizeOptionalString(project.Version);
        var language = WebProjectCatalogTask.NormalizeOptionalString(project.Metrics?.GitHub?.Language);
        var lastPush = FormatProjectApiDate(project.Metrics?.GitHub?.LastPushedAt);
        var metadataRefresh = FormatProjectApiDate(project.ManifestGeneratedAt);
        var manifestCommit = ShortenProjectCommit(project.ManifestCommit);

        return new JsonObject
        {
            ["PROJECT_SLUG"] = EncodeToken(slug),
            ["PROJECT_KIND_LABEL"] = ResolveProjectKindLabel(project),
            ["PROJECT_NAME"] = EncodeToken(name),
            ["PROJECT_DESCRIPTION"] = EncodeToken(description),
            ["PROJECT_DESCRIPTION_HIDDEN"] = BuildHiddenAttribute(description),
            ["PROJECT_SOURCE_URL"] = EncodeHrefToken(sourceUrl),
            ["PROJECT_SOURCE_HIDDEN"] = BuildHiddenAttribute(sourceUrl),
            ["PROJECT_WEBSITE_URL"] = EncodeHrefToken(websiteUrl),
            ["PROJECT_WEBSITE_HIDDEN"] = BuildHiddenAttribute(websiteUrl),
            ["PROJECT_RELEASES_URL"] = EncodeHrefToken(releasesUrl),
            ["PROJECT_RELEASES_HIDDEN"] = BuildHiddenAttribute(releasesUrl),
            ["PROJECT_CHANGELOG_URL"] = EncodeHrefToken(changelogUrl),
            ["PROJECT_CHANGELOG_HIDDEN"] = BuildHiddenAttribute(changelogUrl),
            ["PROJECT_DOWNLOADS_URL"] = EncodeHrefToken(downloadsUrl),
            ["PROJECT_DOWNLOADS_ACTION_HIDDEN"] = BuildHiddenAttribute(downloadsUrl),
            ["PROJECT_DOWNLOADS_TAB_HIDDEN"] = BuildHiddenAttribute(downloadsUrl),
            ["PROJECT_STARS"] = EncodeToken(stars),
            ["PROJECT_STARS_HIDDEN"] = BuildHiddenAttribute(stars),
            ["PROJECT_FORKS"] = EncodeToken(forks),
            ["PROJECT_FORKS_HIDDEN"] = BuildHiddenAttribute(forks),
            ["PROJECT_OPEN_ISSUES"] = EncodeToken(openIssues),
            ["PROJECT_OPEN_ISSUES_HIDDEN"] = BuildHiddenAttribute(openIssues),
            ["PROJECT_DOWNLOADS_LABEL"] = EncodeToken(downloadsLabel ?? "Downloads"),
            ["PROJECT_DOWNLOADS"] = EncodeToken(downloads),
            ["PROJECT_DOWNLOADS_METRIC_HIDDEN"] = BuildHiddenAttribute(downloads),
            ["PROJECT_DOWNLOADS_HIDDEN"] = BuildHiddenAttribute(downloadsUrl),
            ["PROJECT_RELEASE"] = EncodeToken(release),
            ["PROJECT_RELEASE_HIDDEN"] = BuildHiddenAttribute(release),
            ["PROJECT_LANGUAGE"] = EncodeToken(language),
            ["PROJECT_LANGUAGE_HIDDEN"] = BuildHiddenAttribute(language),
            ["PROJECT_LAST_PUSH"] = EncodeToken(lastPush),
            ["PROJECT_LAST_PUSH_HIDDEN"] = BuildHiddenAttribute(lastPush),
            ["PROJECT_METADATA_REFRESH"] = EncodeToken(metadataRefresh),
            ["PROJECT_METADATA_REFRESH_HIDDEN"] = BuildHiddenAttribute(metadataRefresh),
            ["PROJECT_MANIFEST_COMMIT"] = EncodeToken(manifestCommit),
            ["PROJECT_MANIFEST_COMMIT_HIDDEN"] = BuildHiddenAttribute(manifestCommit),
            ["PROJECT_OVERVIEW_URL"] = EncodeHrefToken(overviewUrl),
            ["PROJECT_DOCS_URL"] = EncodeHrefToken(safeDocsUrl),
            ["PROJECT_DOCS_HIDDEN"] = docsVisible ? string.Empty : " hidden",
            ["PROJECT_API_URL"] = EncodeHrefToken(apiUrl),
            ["PROJECT_EXAMPLES_URL"] = EncodeHrefToken(safeExamplesUrl),
            ["PROJECT_EXAMPLES_HIDDEN"] = examplesVisible ? string.Empty : " hidden"
        };
    }

    private static string ResolveProjectKindLabel(WebProjectCatalogTask.ProjectCatalogEntry project)
    {
        var status = WebProjectCatalogTask.NormalizeOptionalString(project.Status)?.ToLowerInvariant();
        if (string.Equals(status, "deprecated", StringComparison.OrdinalIgnoreCase))
            return "Deprecated";
        if (string.Equals(status, "archived", StringComparison.OrdinalIgnoreCase))
            return "Archived";
        return "Project";
    }

    private static string? ResolveProjectApiSummary(WebProjectCatalogTask.ProjectCatalogEntry project, string name)
    {
        var description = WebProjectCatalogTask.NormalizeOptionalString(project.Description);
        if (!IsGenericProjectArtifactDescription(description))
            return description;

        var routeName = string.IsNullOrWhiteSpace(name) ? "This project" : name.Trim();
        var language = WebProjectCatalogTask.NormalizeOptionalString(project.Metrics?.GitHub?.Language);
        var hasPowerShell = !string.IsNullOrWhiteSpace(GetProjectLink(project, "powerShellGallery")) ||
                            !string.IsNullOrWhiteSpace(project.Metrics?.PowerShellGallery?.GalleryUrl) ||
                            (WebProjectCatalogTask.TryGetProjectSurfaceValue(project.Surfaces, "apiPowerShell") ?? false) ||
                            string.Equals(language, "PowerShell", StringComparison.OrdinalIgnoreCase);
        var hasDotNet = !string.IsNullOrWhiteSpace(project.Metrics?.NuGet?.PackageUrl) ||
                        (WebProjectCatalogTask.TryGetProjectSurfaceValue(project.Surfaces, "apiDotNet") ?? false) ||
                        string.Equals(language, "C#", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(language, "F#", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(language, "VB", StringComparison.OrdinalIgnoreCase);

        if (hasPowerShell && hasDotNet)
            return $"{routeName} is an open-source PowerShell and .NET project with packages, release history, and technical documentation.";
        if (hasPowerShell)
            return $"{routeName} is an open-source PowerShell project with packages, release history, and working documentation.";
        if (hasDotNet)
            return $"{routeName} is an open-source .NET project with packages, release history, and project documentation.";

        return $"{routeName} is an open-source project with releases, documentation, and implementation-ready resources.";
    }

    private static bool IsGenericProjectArtifactDescription(string? description)
    {
        return string.IsNullOrWhiteSpace(description) ||
               // Older generated manifests used this placeholder; treat it as "missing"
               // so public pages get a useful project-specific summary.
               description.Contains("website artifacts for the Evotec multi-project hub", StringComparison.OrdinalIgnoreCase);
    }

    private static string? GetProjectLink(WebProjectCatalogTask.ProjectCatalogEntry project, string key)
    {
        if (project.Links is null || string.IsNullOrWhiteSpace(key))
            return null;

        foreach (var pair in project.Links)
        {
            if (pair.Key.Equals(key, StringComparison.OrdinalIgnoreCase))
                return WebProjectCatalogTask.NormalizeOptionalString(pair.Value);
        }

        return null;
    }

    private static (string Label, long? Value) ResolveProjectDownloadsPresentation(WebProjectCatalogTask.ProjectCatalogEntry project)
    {
        var total = project.Metrics?.Downloads?.Total > 0 ? project.Metrics.Downloads.Total : 0;
        var powerShellGallery = project.Metrics?.PowerShellGallery?.TotalDownloads > 0 ? project.Metrics.PowerShellGallery.TotalDownloads : 0;
        var nuGet = project.Metrics?.NuGet?.TotalDownloads > 0 ? project.Metrics.NuGet.TotalDownloads : 0;

        if (total > 0 && powerShellGallery > 0 && nuGet == 0 && total == powerShellGallery)
            return ("PowerShell Gallery downloads", powerShellGallery);
        if (total > 0 && nuGet > 0 && powerShellGallery == 0 && total == nuGet)
            return ("NuGet downloads", nuGet);
        if (powerShellGallery > 0 && nuGet == 0)
            return ("PowerShell Gallery downloads", powerShellGallery);
        if (nuGet > 0 && powerShellGallery == 0)
            return ("NuGet downloads", nuGet);
        if (total > 0)
            return ("Total downloads", total);

        return ("Downloads", null);
    }

    private static string? FormatProjectMetric(long? value)
    {
        if (!value.HasValue || value.Value <= 0)
            return null;

        return value.Value.ToString("N0", CultureInfo.InvariantCulture);
    }

    private static string? FormatProjectMetric(int? value)
    {
        return !value.HasValue ? null : FormatProjectMetric((long)value.Value);
    }

    private static string? FormatProjectApiDate(string? value)
    {
        value = WebProjectCatalogTask.NormalizeOptionalString(value);
        if (string.IsNullOrWhiteSpace(value))
            return null;

        if (DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsed))
            return parsed.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        return value;
    }

    private static string? ShortenProjectCommit(string? value)
    {
        value = WebProjectCatalogTask.NormalizeOptionalString(value);
        if (string.IsNullOrWhiteSpace(value))
            return null;

        return value.Length <= 8 ? value : value[..8];
    }

    private static string EnsureProjectRouteTrailingSlash(string path)
    {
        var normalized = WebProjectCatalogTask.NormalizeOptionalString(path) ?? "/";
        if (!normalized.StartsWith("/", StringComparison.Ordinal))
            normalized = "/" + normalized;
        return normalized.EndsWith("/", StringComparison.Ordinal) ? normalized : normalized + "/";
    }

    private static string ResolveProjectApiCollectionUrl(
        SiteSpec? siteSpec,
        string? collectionName,
        string route,
        string? currentLanguage)
    {
        var localizedRoute = ResolveProjectApiCollectionRelativeUrl(siteSpec, collectionName, route, currentLanguage);
        if (siteSpec is null || ProjectApiCollectionSupportsLanguage(siteSpec, collectionName, currentLanguage))
            return localizedRoute;

        var fallbackLanguage = ResolveProjectApiLanguageCode(siteSpec, siteSpec.Localization?.DefaultLanguage);
        var fallbackRoute = ResolveProjectApiCollectionRelativeUrl(siteSpec, collectionName, route, fallbackLanguage);
        return ResolveProjectApiAbsoluteUrl(siteSpec, fallbackLanguage, fallbackRoute);
    }

    private static string ResolveProjectApiCollectionRelativeUrl(
        SiteSpec? siteSpec,
        string? collectionName,
        string route,
        string? targetLanguage)
    {
        var normalizedRoute = EnsureProjectRouteTrailingSlash(route);
        if (siteSpec is null || IsAbsoluteHttpUrl(normalizedRoute))
            return normalizedRoute;

        var localization = siteSpec.Localization;
        if (localization?.Enabled != true || localization.Languages is not { Length: > 0 })
            return normalizedRoute;

        var language = ResolveProjectApiLanguageSpec(siteSpec, targetLanguage);
        if (language is null)
            return normalizedRoute;

        var isDefaultLanguage = language.Default ||
                                string.Equals(language.Code, localization.DefaultLanguage, StringComparison.OrdinalIgnoreCase);
        if (language.RenderAtRoot || (isDefaultLanguage && !localization.PrefixDefaultLanguage))
            return normalizedRoute;

        var prefix = WebProjectCatalogTask.NormalizeOptionalString(language.Prefix) ?? language.Code;
        if (string.IsNullOrWhiteSpace(prefix))
            return normalizedRoute;

        var combined = "/" + prefix.Trim('/') + "/" + normalizedRoute.TrimStart('/');
        return EnsureProjectRouteTrailingSlash(combined);
    }

    private static string ResolveProjectApiAbsoluteUrl(SiteSpec siteSpec, string? targetLanguage, string route)
    {
        if (IsAbsoluteHttpUrl(route))
            return route;

        var baseUrl = WebProjectCatalogTask.NormalizeOptionalString(ResolveProjectApiLanguageSpec(siteSpec, targetLanguage)?.BaseUrl) ??
                      WebProjectCatalogTask.NormalizeOptionalString(siteSpec.BaseUrl);
        if (string.IsNullOrWhiteSpace(baseUrl))
            return route;

        var normalizedBaseUrl = baseUrl.TrimEnd('/') + "/";
        var normalizedRoute = EnsureProjectRouteTrailingSlash(route).TrimStart('/');
        return new Uri(new Uri(normalizedBaseUrl, UriKind.Absolute), normalizedRoute).ToString();
    }

    private static string? ResolveProjectApiSiteBaseUrl(SiteSpec? siteSpec, string? targetLanguage)
    {
        if (siteSpec is null)
            return null;

        return WebProjectCatalogTask.NormalizeOptionalString(ResolveProjectApiLanguageSpec(siteSpec, targetLanguage)?.BaseUrl) ??
               WebProjectCatalogTask.NormalizeOptionalString(siteSpec.BaseUrl);
    }

    private static bool ProjectApiCollectionSupportsLanguage(SiteSpec siteSpec, string? collectionName, string? languageCode)
    {
        var collection = ResolveProjectApiCollectionSpec(siteSpec, collectionName);
        if (collection is null)
            return true;

        var localization = siteSpec.Localization;
        if (localization?.Enabled != true || localization.Languages is not { Length: > 0 })
            return true;

        var configuredLanguages = collection.LocalizedLanguages is { Length: > 0 }
            ? collection.LocalizedLanguages
            : collection.ExpectedTranslationLanguages;
        if (configuredLanguages is not { Length: > 0 })
            return true;

        var normalizedLanguage = ResolveProjectApiLanguageCode(siteSpec, languageCode);
        return configuredLanguages
            .Select(static value => WebProjectCatalogTask.NormalizeOptionalString(value))
            .Where(static value => !string.IsNullOrWhiteSpace(value))
            .Contains(normalizedLanguage, StringComparer.OrdinalIgnoreCase);
    }

    private static CollectionSpec? ResolveProjectApiCollectionSpec(SiteSpec siteSpec, string? collectionName)
    {
        if (siteSpec.Collections is not { Length: > 0 } || string.IsNullOrWhiteSpace(collectionName))
            return null;

        return siteSpec.Collections.FirstOrDefault(collection =>
            string.Equals(collection.Name, collectionName, StringComparison.OrdinalIgnoreCase));
    }

    private static LanguageSpec? ResolveProjectApiLanguageSpec(SiteSpec siteSpec, string? languageCode)
    {
        var localization = siteSpec.Localization;
        if (localization?.Languages is not { Length: > 0 })
            return null;

        var normalizedCode = ResolveProjectApiLanguageCode(siteSpec, languageCode);
        return localization.Languages.FirstOrDefault(language =>
                   string.Equals(language.Code, normalizedCode, StringComparison.OrdinalIgnoreCase))
               ?? localization.Languages.FirstOrDefault(language => language.Default)
               ?? localization.Languages.FirstOrDefault();
    }

    private static string ResolveProjectApiLanguageCode(SiteSpec siteSpec, string? languageCode)
    {
        return WebProjectCatalogTask.NormalizeOptionalString(languageCode) ??
               WebProjectCatalogTask.NormalizeOptionalString(siteSpec.Localization?.DefaultLanguage) ??
               "en";
    }

    private static bool IsAbsoluteHttpUrl(string value)
    {
        return value.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
               value.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
    }

    private static string EncodeToken(string? value)
    {
        return string.IsNullOrWhiteSpace(value) ? string.Empty : WebUtility.HtmlEncode(value.Trim());
    }

    private static string EncodeHrefToken(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return "#";

        return WebUtility.HtmlEncode(value.Trim());
    }

    private static string BuildHiddenAttribute(string? value)
    {
        return string.IsNullOrWhiteSpace(value) ? " hidden" : string.Empty;
    }

    private static string? ResolveProjectApiCssHref(JsonElement step, string baseDir, WebConsoleLogger? logger)
    {
        var explicitCss = GetString(step, "css") ?? GetString(step, "cssHref") ?? GetString(step, "css-href");
        if (!string.IsNullOrWhiteSpace(explicitCss))
            return explicitCss.Trim();

        var configPath = ResolvePath(baseDir, GetString(step, "config"));
        if (string.IsNullOrWhiteSpace(configPath))
        {
            var defaultSiteConfig = Path.Combine(baseDir, "site.json");
            if (File.Exists(defaultSiteConfig))
                configPath = defaultSiteConfig;
        }

        if (string.IsNullOrWhiteSpace(configPath) || !File.Exists(configPath))
            return null;

        try
        {
            var (spec, specPath) = WebSiteSpecLoader.LoadWithPath(configPath, WebCliJson.Options);
            var siteRoot = Path.GetDirectoryName(specPath) ?? baseDir;
            var themeRoot = ResolveProjectApiThemeRoot(spec, siteRoot);
            if (string.IsNullOrWhiteSpace(themeRoot) || !Directory.Exists(themeRoot))
                return null;

            var loader = new ThemeLoader();
            var manifest = loader.Load(themeRoot, ResolveProjectApiThemesRoot(spec, siteRoot));
            if (manifest?.FeatureContracts is null)
                return null;

            foreach (var pair in manifest.FeatureContracts)
            {
                if (!pair.Key.Equals("apiDocs", StringComparison.OrdinalIgnoreCase) &&
                    !pair.Key.Equals("apidocs", StringComparison.OrdinalIgnoreCase))
                    continue;

                var hrefs = (pair.Value?.CssHrefs ?? Array.Empty<string>())
                    .Where(static value => !string.IsNullOrWhiteSpace(value))
                    .Select(static value => value.Trim())
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray();
                if (hrefs.Length > 0)
                    return string.Join(",", hrefs);
            }
        }
        catch (Exception ex)
        {
            logger?.Warn($"project-apidocs: unable to infer api CSS from site config ({ex.GetType().Name}: {ex.Message})");
        }

        return null;
    }

    private static string? ResolveProjectApiSiteConfigPath(JsonElement step, string baseDir)
    {
        var configPath = ResolvePath(baseDir, GetString(step, "config"));
        if (!string.IsNullOrWhiteSpace(configPath) && File.Exists(configPath))
            return configPath;

        var defaultSiteConfig = Path.Combine(baseDir, "site.json");
        return File.Exists(defaultSiteConfig) ? defaultSiteConfig : null;
    }

    private static string ResolveProjectApiArtifactRoot(JsonElement step, string baseDir, WebConsoleLogger? logger)
    {
        var explicitApiRoot = ResolvePath(baseDir,
            GetString(step, "apiRoot") ??
            GetString(step, "api-root"));
        if (!string.IsNullOrWhiteSpace(explicitApiRoot))
            return Path.GetFullPath(explicitApiRoot);

        var defaultRoot = Path.GetFullPath(Path.Combine(baseDir, "data", "project-api"));
        if (Directory.Exists(defaultRoot))
            return defaultRoot;

        var artifactRoot = Path.GetFullPath(Path.Combine(baseDir, "data", "project-api-artifacts"));
        if (Directory.Exists(artifactRoot))
        {
            logger?.Warn($"project-apidocs: apiRoot not configured; using detected artifact root '{artifactRoot}' instead of missing default '{defaultRoot}'.");
            return artifactRoot;
        }

        return defaultRoot;
    }

    private static string ResolveProjectApiSuiteLandingUrl(
        string? explicitLandingUrl,
        string? suiteHomeUrl,
        string siteRoot,
        string outRoot,
        IReadOnlyList<WebApiDocsSuiteEntry> suiteEntries)
    {
        if (!string.IsNullOrWhiteSpace(explicitLandingUrl))
        {
            if (explicitLandingUrl.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("suiteLandingUrl must be a web URL or a site-relative route, not a file URI.");

            if (Uri.TryCreate(explicitLandingUrl, UriKind.Absolute, out var absoluteLandingUrl) && !absoluteLandingUrl.IsFile)
            {
                var builder = new UriBuilder(absoluteLandingUrl)
                {
                    Path = EnsureProjectSuiteLandingRoute(absoluteLandingUrl.AbsolutePath)
                };
                return builder.Uri.ToString();
            }

            return EnsureProjectSuiteLandingRoute(explicitLandingUrl);
        }

        if (!string.IsNullOrWhiteSpace(suiteHomeUrl))
        {
            if (Uri.TryCreate(suiteHomeUrl, UriKind.Absolute, out var absolute) && !absolute.IsFile)
            {
                var builder = new UriBuilder(absolute);
                builder.Path = EnsureProjectSuiteLandingRoute(builder.Path);
                return builder.Uri.ToString();
            }

            if (suiteHomeUrl.StartsWith("/", StringComparison.Ordinal))
                return EnsureProjectSuiteLandingRoute(suiteHomeUrl);
        }

        if (!string.IsNullOrWhiteSpace(siteRoot) && !string.IsNullOrWhiteSpace(outRoot))
        {
            var relative = Path.GetRelativePath(siteRoot, outRoot)
                .Replace('\\', '/')
                .Trim('/');
            if (string.IsNullOrWhiteSpace(relative))
                return "/api-suite/";
            return "/" + relative + "/api-suite/";
        }

        var suiteBaseUrl = BuildProjectApiSuiteBaseUrlFromEntries(suiteEntries);
        if (!string.IsNullOrWhiteSpace(suiteBaseUrl))
            return EnsureProjectSuiteLandingRoute(suiteBaseUrl);

        return "/api-suite/";
    }

    private static string EnsureProjectSuiteLandingRoute(string path)
    {
        var normalized = EnsureProjectRouteTrailingSlash(path);
        return normalized.EndsWith("/api-suite/", StringComparison.OrdinalIgnoreCase)
            ? normalized
            : normalized + "api-suite/";
    }

    private static string? BuildProjectApiSuiteBaseUrlFromEntries(IReadOnlyList<WebApiDocsSuiteEntry> suiteEntries)
    {
        if (suiteEntries is null || suiteEntries.Count == 0)
            return null;

        var rootRelativeHrefs = suiteEntries
            .Select(static entry => entry?.Href?.Trim())
            .Where(static href => !string.IsNullOrWhiteSpace(href) && href.StartsWith("/", StringComparison.Ordinal))
            .Select(static href => EnsureProjectRouteTrailingSlash(href!))
            .ToArray();
        if (rootRelativeHrefs.Length == 0)
            return null;

        var segments = rootRelativeHrefs
            .Select(static href => href.Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            .ToArray();
        var segmentCount = segments.Min(static parts => parts.Length);
        var common = new List<string>();
        for (var index = 0; index < segmentCount; index++)
        {
            var candidate = segments[0][index];
            if (segments.All(parts => string.Equals(parts[index], candidate, StringComparison.OrdinalIgnoreCase)))
            {
                common.Add(candidate);
                continue;
            }

            break;
        }

        if (common.Count == 0)
            return null;

        return "/" + string.Join('/', common) + "/";
    }

    private static string? ResolveProjectApiThemeRoot(SiteSpec spec, string rootPath)
    {
        if (string.IsNullOrWhiteSpace(spec.DefaultTheme))
            return null;

        var themesRoot = ResolveProjectApiThemesRoot(spec, rootPath);
        return string.IsNullOrWhiteSpace(themesRoot) ? null : Path.Combine(themesRoot, spec.DefaultTheme);
    }

    private static string ResolveProjectApiThemesRoot(SiteSpec spec, string rootPath)
    {
        var themesRoot = string.IsNullOrWhiteSpace(spec.ThemesRoot) ? "themes" : spec.ThemesRoot;
        return Path.IsPathRooted(themesRoot) ? themesRoot : Path.Combine(rootPath, themesRoot);
    }

    private static void DeleteProjectApiOutputIfRequested(string outRoot, string slug, bool cleanOutput)
    {
        if (!cleanOutput || string.IsNullOrWhiteSpace(outRoot) || string.IsNullOrWhiteSpace(slug))
            return;

        var outputPath = Path.Combine(outRoot, slug.Trim(), "api");
        if (Directory.Exists(outputPath))
            Directory.Delete(outputPath, recursive: true);
    }
}
