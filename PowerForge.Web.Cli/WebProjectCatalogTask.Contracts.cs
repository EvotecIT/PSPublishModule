using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using NuGet.Versioning;
using PowerForge.Web;
using static PowerForge.Web.Cli.WebPipelineStepArgs;

namespace PowerForge.Web.Cli;

internal static partial class WebProjectCatalogTask
{
    private static int BootstrapProjectsFromStats(
        IList<ProjectCatalogEntry> projects,
        IDictionary<string, ProjectCatalogEntry> projectBySlug,
        string statsPath,
        JsonSerializerOptions serializerOptions,
        bool allowCreateProjects,
        int top,
        int minimumStars,
        bool includeArchived,
        IReadOnlySet<string> excludeRepos)
    {
        if (!allowCreateProjects || string.IsNullOrWhiteSpace(statsPath) || !File.Exists(statsPath))
            return 0;

        WebEcosystemStatsDocument? stats;
        try
        {
            stats = JsonSerializer.Deserialize<WebEcosystemStatsDocument>(File.ReadAllText(statsPath), serializerOptions);
        }
        catch
        {
            return 0;
        }

        if (stats?.GitHub?.Repositories is not { Count: > 0 })
            return 0;

        var existingRepos = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var project in projects)
        {
            if (!string.IsNullOrWhiteSpace(project.GitHubRepo))
                existingRepos.Add(project.GitHubRepo.Trim());
        }

        IEnumerable<WebEcosystemGitHubRepository> candidates = stats.GitHub.Repositories
            .Where(static repository => !string.IsNullOrWhiteSpace(repository.FullName))
            .Where(repository => includeArchived || !repository.Archived)
            .Where(repository => repository.Stars >= Math.Max(0, minimumStars))
            .OrderByDescending(static repository => repository.Stars)
            .ThenBy(static repository => repository.Name ?? string.Empty, StringComparer.OrdinalIgnoreCase);

        if (top > 0)
            candidates = candidates.Take(top);

        var created = 0;
        foreach (var repository in candidates)
        {
            var fullName = repository.FullName.Trim();
            var repoName = string.IsNullOrWhiteSpace(repository.Name)
                ? ExtractRepositoryName(fullName)
                : repository.Name!.Trim();
            var shortName = ExtractRepositoryName(fullName);

            if (!string.IsNullOrWhiteSpace(repoName) && excludeRepos.Contains(repoName))
                continue;
            if (!string.IsNullOrWhiteSpace(shortName) && excludeRepos.Contains(shortName))
                continue;
            if (excludeRepos.Contains(fullName))
                continue;

            if (existingRepos.Contains(fullName))
                continue;

            var slug = NormalizeSlug(repoName);
            if (string.IsNullOrWhiteSpace(slug))
                continue;
            if (projectBySlug.ContainsKey(slug))
                continue;

            var status = repository.Archived ? "archived" : "active";
            var sourceUrl = string.IsNullOrWhiteSpace(repository.Url)
                ? $"https://github.com/{fullName}"
                : repository.Url.Trim();

            var project = new ProjectCatalogEntry
            {
                Slug = slug,
                Name = string.IsNullOrWhiteSpace(repoName) ? slug : repoName,
                Mode = "hub-full",
                ContentMode = "hybrid",
                Status = status,
                Listed = !repository.Archived,
                HubPath = $"/projects/{slug}/",
                GitHubRepo = fullName,
                Description = string.IsNullOrWhiteSpace(repoName) ? $"{slug} project page." : $"{repoName} project page.",
                Links = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
                {
                    ["source"] = sourceUrl
                },
                Surfaces = BuildDefaultProjectSurfaces(repoName, repository.Language)
            };

            projects.Add(project);
            projectBySlug[slug] = project;
            existingRepos.Add(fullName);
            created++;
        }

        return created;
    }

    private static Dictionary<string, bool> BuildDefaultProjectSurfaces(string? repoName, string? language)
    {
        var isPowerShell = !string.IsNullOrWhiteSpace(language) &&
                           language.Equals("PowerShell", StringComparison.OrdinalIgnoreCase);
        if (!isPowerShell && !string.IsNullOrWhiteSpace(repoName))
            isPowerShell = repoName.StartsWith("PS", StringComparison.OrdinalIgnoreCase);

        var isDotNet = !string.IsNullOrWhiteSpace(language) &&
                       (language.Equals("C#", StringComparison.OrdinalIgnoreCase) ||
                        language.Equals("F#", StringComparison.OrdinalIgnoreCase) ||
                        language.Equals("VB.NET", StringComparison.OrdinalIgnoreCase));

        return new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase)
        {
            ["docs"] = true,
            ["apiDotNet"] = isDotNet,
            ["apiPowerShell"] = isPowerShell,
            ["examples"] = false,
            ["changelog"] = false,
            ["releases"] = true,
            ["downloads"] = true
        };
    }

    private static string NormalizeHubSectionLinkTarget(string? value)
    {
        var normalized = value?.Trim().ToLowerInvariant();
        return normalized is "collection" ? "collection" : "project";
    }

    private static string GetHubSectionRoute(string slug, string section, string hubSectionLinkTarget, string? hubPath = null)
    {
        var normalizedSection = section?.Trim().ToLowerInvariant() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(slug) || string.IsNullOrWhiteSpace(normalizedSection))
            return "/";

        return hubSectionLinkTarget.Equals("collection", StringComparison.OrdinalIgnoreCase)
            ? $"/{normalizedSection}/{slug}/"
            : $"{(string.IsNullOrWhiteSpace(hubPath) ? $"/projects/{slug}/" : hubPath.TrimEnd('/') + "/")}{normalizedSection}/";
    }

    private static bool IsKnownHubSectionRoute(string? route, string projectRoute, string collectionRoute)
    {
        if (string.IsNullOrWhiteSpace(route))
            return false;

        return string.Equals(route, projectRoute, StringComparison.OrdinalIgnoreCase) ||
               string.Equals(route, collectionRoute, StringComparison.OrdinalIgnoreCase);
    }

    internal static bool IsDefaultGitHubChangelogLink(string? link, string? githubRepo)
    {
        if (string.IsNullOrWhiteSpace(link))
            return false;

        var normalized = link.Trim().TrimEnd('/').ToLowerInvariant();
        if (!normalized.Contains("/blob/main/changelog.md", StringComparison.Ordinal) &&
            !normalized.Contains("/blob/master/changelog.md", StringComparison.Ordinal))
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(githubRepo))
            return normalized.StartsWith("https://github.com/", StringComparison.Ordinal);

        var repoRoot = $"https://github.com/{githubRepo.Trim().TrimEnd('/')}".ToLowerInvariant();
        return normalized.StartsWith(repoRoot, StringComparison.Ordinal);
    }

    private static void NormalizeProjectCatalogContracts(IList<ProjectCatalogEntry> projects, string hubSectionLinkTarget, string? productRoute = null)
    {
        if (projects is null || projects.Count == 0)
            return;

        foreach (var project in projects)
        {
            if (project is null)
                continue;

            var slug = NormalizeSlug(project.Slug);
            if (string.IsNullOrWhiteSpace(slug))
                continue;

            project.Name = NormalizeOptionalString(project.Name);
            project.Description = NormalizeOptionalString(project.Description);
            project.ExternalUrl = NormalizeOptionalString(project.ExternalUrl);
            project.GitHubRepo = NormalizeOptionalString(project.GitHubRepo);
            project.ManifestGeneratedAt = NormalizeOptionalString(project.ManifestGeneratedAt);
            project.ManifestCommit = NormalizeOptionalString(project.ManifestCommit);
            project.ManifestPath = NormalizeOptionalString(project.ManifestPath);
            project.Version = ResolveCurrentProjectVersion(project);
            if (project.Product is not null)
            {
                project.Kind = NormalizeProjectKind(project.Kind, "product");
            }
            else if (NormalizeProjectKind(project.Kind, "project").Equals("project", StringComparison.OrdinalIgnoreCase))
            {
                project.Kind = null;
            }
            else
            {
                project.Kind = NormalizeProjectKind(project.Kind, "project");
            }

            var mode = NormalizeProjectMode(project.Mode, "hub-full");
            project.Mode = mode;
            var contentMode = NormalizeProjectContentMode(project.ContentMode, mode);
            if (mode.Equals("dedicated-external", StringComparison.OrdinalIgnoreCase))
                contentMode = "external";
            project.ContentMode = contentMode;
            project.HubPath = ResolveProjectHubPath(project, slug);

            var links = EnsureProjectLinks(project);
            var surfaces = EnsureProjectSurfaces(project);
            var artifacts = EnsureProjectArtifacts(project);
            var githubRepo = string.IsNullOrWhiteSpace(project.GitHubRepo)
                ? project.Metrics?.GitHub?.Repository?.Trim()
                : project.GitHubRepo.Trim();
            if (!string.IsNullOrWhiteSpace(githubRepo))
                project.GitHubRepo = githubRepo;

            if (!surfaces.ContainsKey("docs") && contentMode.Equals("hybrid", StringComparison.OrdinalIgnoreCase))
                surfaces["docs"] = true;
            if (!surfaces.ContainsKey("examples") &&
                (!string.IsNullOrWhiteSpace(TryGetDictionaryValue(links, "examples")) ||
                 !string.IsNullOrWhiteSpace(artifacts.Examples)))
            {
                surfaces["examples"] = true;
            }

            if (!surfaces.ContainsKey("apiPowerShell") && project.Metrics?.PowerShellGallery is not null)
                surfaces["apiPowerShell"] = true;
            if (!surfaces.ContainsKey("apiDotNet") && project.Metrics?.NuGet is not null)
                surfaces["apiDotNet"] = true;
            if (!surfaces.ContainsKey("releases") && (!string.IsNullOrWhiteSpace(githubRepo) || project.Metrics?.Release is not null))
                surfaces["releases"] = true;
            if (surfaces.TryGetValue("releases", out var releasesEnabled) && !releasesEnabled)
            {
                links.Remove("releases");
                if (project.Metrics is not null)
                    project.Metrics.Release = null;
            }

            var changelogLink = TryGetDictionaryValue(links, "changelog");
            if (IsDefaultGitHubChangelogLink(changelogLink, githubRepo))
            {
                links.Remove("changelog");
                if (surfaces.TryGetValue("changelog", out var changelogSurface) && changelogSurface)
                    surfaces["changelog"] = false;
            }
            else if (!string.IsNullOrWhiteSpace(changelogLink))
            {
                surfaces["changelog"] = true;
            }
            if (string.IsNullOrWhiteSpace(TryGetDictionaryValue(links, "changelog")) &&
                surfaces.ContainsKey("changelog"))
            {
                surfaces["changelog"] = false;
            }

            if (!string.IsNullOrWhiteSpace(project.ExternalUrl) && string.IsNullOrWhiteSpace(TryGetDictionaryValue(links, "website")))
                links["website"] = project.ExternalUrl.Trim();

            if (string.IsNullOrWhiteSpace(TryGetDictionaryValue(links, "source")))
            {
                var sourceUrl = project.Metrics?.GitHub?.Url;
                if (string.IsNullOrWhiteSpace(sourceUrl) && !string.IsNullOrWhiteSpace(githubRepo))
                    sourceUrl = $"https://github.com/{githubRepo}";
                if (!string.IsNullOrWhiteSpace(sourceUrl))
                    links["source"] = sourceUrl.Trim();
            }

            if (surfaces.TryGetValue("releases", out releasesEnabled) && releasesEnabled &&
                string.IsNullOrWhiteSpace(TryGetDictionaryValue(links, "releases")))
            {
                var releasesUrl = project.Metrics?.Release?.LatestUrl;
                if (string.IsNullOrWhiteSpace(releasesUrl) && !string.IsNullOrWhiteSpace(githubRepo))
                    releasesUrl = $"https://github.com/{githubRepo}/releases";
                if (!string.IsNullOrWhiteSpace(releasesUrl))
                    links["releases"] = releasesUrl.Trim();
            }

            if (string.IsNullOrWhiteSpace(TryGetDictionaryValue(links, "nuget")) &&
                !string.IsNullOrWhiteSpace(project.Metrics?.NuGet?.PackageUrl))
            {
                links["nuget"] = project.Metrics!.NuGet!.PackageUrl!.Trim();
            }

            if (string.IsNullOrWhiteSpace(TryGetDictionaryValue(links, "powerShellGallery")) &&
                !string.IsNullOrWhiteSpace(project.Metrics?.PowerShellGallery?.GalleryUrl))
            {
                links["powerShellGallery"] = project.Metrics!.PowerShellGallery!.GalleryUrl!.Trim();
            }

            var docsEnabled = surfaces.TryGetValue("docs", out var docsSurface) && docsSurface;
            var docsProjectRoute = $"{project.HubPath.TrimEnd('/')}/docs/";
            var docsCollectionRoute = $"/docs/{slug}/";
            var docsHubRoute = GetHubSectionRoute(slug, "docs", hubSectionLinkTarget, project.HubPath);
            if (mode.Equals("hub-full", StringComparison.OrdinalIgnoreCase) &&
                IsKnownHubSectionRoute(TryGetDictionaryValue(links, "docs"), docsProjectRoute, docsCollectionRoute))
            {
                links["docs"] = docsHubRoute;
            }
            if (docsEnabled && string.IsNullOrWhiteSpace(TryGetDictionaryValue(links, "docs")))
            {
                if (mode.Equals("hub-full", StringComparison.OrdinalIgnoreCase))
                    links["docs"] = docsHubRoute;
                else if (!string.IsNullOrWhiteSpace(project.ExternalUrl))
                    links["docs"] = project.ExternalUrl.Trim();
            }

            var apiPowerShellEnabled = surfaces.TryGetValue("apiPowerShell", out var apiPowerShellSurface) && apiPowerShellSurface;
            var apiProjectRoute = $"{project.HubPath.TrimEnd('/')}/api/";
            var apiCollectionRoute = $"/api/{slug}/";
            var apiHubRoute = GetHubSectionRoute(slug, "api", hubSectionLinkTarget, project.HubPath);
            if (mode.Equals("hub-full", StringComparison.OrdinalIgnoreCase) &&
                IsKnownHubSectionRoute(TryGetDictionaryValue(links, "apiPowerShell"), apiProjectRoute, apiCollectionRoute))
            {
                links["apiPowerShell"] = apiHubRoute;
            }
            if (apiPowerShellEnabled && string.IsNullOrWhiteSpace(TryGetDictionaryValue(links, "apiPowerShell")))
            {
                if (mode.Equals("hub-full", StringComparison.OrdinalIgnoreCase))
                    links["apiPowerShell"] = apiHubRoute;
                else if (!string.IsNullOrWhiteSpace(project.ExternalUrl))
                    links["apiPowerShell"] = project.ExternalUrl.Trim();
            }

            var apiDotNetEnabled = surfaces.TryGetValue("apiDotNet", out var apiDotNetSurface) && apiDotNetSurface;
            if (mode.Equals("hub-full", StringComparison.OrdinalIgnoreCase) &&
                IsKnownHubSectionRoute(TryGetDictionaryValue(links, "apiDotNet"), apiProjectRoute, apiCollectionRoute))
            {
                links["apiDotNet"] = apiHubRoute;
            }
            if (apiDotNetEnabled && string.IsNullOrWhiteSpace(TryGetDictionaryValue(links, "apiDotNet")))
            {
                if (mode.Equals("hub-full", StringComparison.OrdinalIgnoreCase))
                    links["apiDotNet"] = apiHubRoute;
                else if (!string.IsNullOrWhiteSpace(project.ExternalUrl))
                    links["apiDotNet"] = project.ExternalUrl.Trim();
            }

            var examplesEnabled = surfaces.TryGetValue("examples", out var examplesSurface) && examplesSurface;
            var examplesProjectRoute = $"{project.HubPath.TrimEnd('/')}/examples/";
            var examplesCollectionRoute = $"/examples/{slug}/";
            var examplesHubRoute = GetHubSectionRoute(slug, "examples", hubSectionLinkTarget, project.HubPath);
            if (mode.Equals("hub-full", StringComparison.OrdinalIgnoreCase) &&
                IsKnownHubSectionRoute(TryGetDictionaryValue(links, "examples"), examplesProjectRoute, examplesCollectionRoute))
            {
                links["examples"] = examplesHubRoute;
            }
            if (examplesEnabled && string.IsNullOrWhiteSpace(TryGetDictionaryValue(links, "examples")))
            {
                if (mode.Equals("hub-full", StringComparison.OrdinalIgnoreCase))
                    links["examples"] = examplesHubRoute;
                else if (!string.IsNullOrWhiteSpace(project.ExternalUrl))
                    links["examples"] = project.ExternalUrl.Trim();
            }

            artifacts.Docs = NormalizeOptionalString(artifacts.Docs);
            artifacts.Api = NormalizeOptionalString(artifacts.Api);
            artifacts.Examples = NormalizeOptionalString(artifacts.Examples);
            NormalizeProductCatalogContract(project, links, slug, productRoute);
        }
    }

    private static Dictionary<string, string?> EnsureProjectLinks(ProjectCatalogEntry project)
    {
        var normalized = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        if (project.Links is { Count: > 0 })
        {
            foreach (var pair in project.Links)
            {
                if (string.IsNullOrWhiteSpace(pair.Key))
                    continue;
                normalized[pair.Key.Trim()] = NormalizeOptionalString(pair.Value);
            }
        }

        project.Links = normalized;
        return normalized;
    }

    private static Dictionary<string, bool> EnsureProjectSurfaces(ProjectCatalogEntry project)
    {
        var normalized = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        if (project.Surfaces is { Count: > 0 })
        {
            foreach (var pair in project.Surfaces)
            {
                if (string.IsNullOrWhiteSpace(pair.Key))
                    continue;
                normalized[pair.Key.Trim()] = pair.Value;
            }
        }

        normalized.TryAdd("downloads", true);
        project.Surfaces = normalized;
        return normalized;
    }

    private static ProjectCatalogArtifacts EnsureProjectArtifacts(ProjectCatalogEntry project)
    {
        project.Artifacts ??= new ProjectCatalogArtifacts();
        project.Artifacts.Docs = NormalizeOptionalString(project.Artifacts.Docs);
        project.Artifacts.Api = NormalizeOptionalString(project.Artifacts.Api);
        project.Artifacts.Examples = NormalizeOptionalString(project.Artifacts.Examples);
        return project.Artifacts;
    }

    private static List<ProjectCatalogFinding> ValidateProjectCatalog(IReadOnlyList<ProjectCatalogEntry> projects)
    {
        var findings = new List<ProjectCatalogFinding>();
        var slugs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var hubPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var project in projects)
        {
            var slug = NormalizeSlug(project.Slug);
            if (string.IsNullOrWhiteSpace(slug))
            {
                findings.Add(ProjectCatalogFinding.Error("missing-slug", null, "Project is missing required field: slug."));
                continue;
            }

            if (!System.Text.RegularExpressions.Regex.IsMatch(slug, "^[a-z0-9][a-z0-9-]*$"))
                findings.Add(ProjectCatalogFinding.Error("invalid-slug", slug, $"Slug '{slug}' must match ^[a-z0-9][a-z0-9-]*$."));
            if (!slugs.Add(slug))
                findings.Add(ProjectCatalogFinding.Error("duplicate-slug", slug, $"Duplicate slug '{slug}' detected."));
            if (string.IsNullOrWhiteSpace(project.Name))
                findings.Add(ProjectCatalogFinding.Warning("missing-name", slug, "Project should define a display name."));

            var kind = NormalizeProjectKind(project.Kind, project.Product is null ? "project" : "product");
            if (!AllowedProjectKinds.Contains(kind, StringComparer.OrdinalIgnoreCase))
                findings.Add(ProjectCatalogFinding.Error("invalid-kind", slug, $"Kind '{kind}' is not supported. Allowed: {string.Join(", ", AllowedProjectKinds)}."));

            var mode = NormalizeProjectMode(project.Mode, fallback: "hub-full");
            if (!AllowedProjectModes.Contains(mode, StringComparer.OrdinalIgnoreCase))
                findings.Add(ProjectCatalogFinding.Error("invalid-mode", slug, $"Mode '{mode}' is not supported. Allowed: {string.Join(", ", AllowedProjectModes)}."));
            var contentMode = NormalizeProjectContentMode(project.ContentMode, mode);
            if (!AllowedProjectContentModes.Contains(contentMode, StringComparer.OrdinalIgnoreCase))
            {
                findings.Add(ProjectCatalogFinding.Error(
                    "invalid-content-mode",
                    slug,
                    $"contentMode '{contentMode}' is not supported. Allowed: {string.Join(", ", AllowedProjectContentModes)}."));
            }

            var status = NormalizeProjectStatus(project.Status, fallback: "active");
            if (!AllowedProjectStatuses.Contains(status, StringComparer.OrdinalIgnoreCase))
                findings.Add(ProjectCatalogFinding.Error("invalid-status", slug, $"Status '{status}' is not supported. Allowed: {string.Join(", ", AllowedProjectStatuses)}."));

            var hubPath = string.IsNullOrWhiteSpace(project.HubPath) ? $"/projects/{slug}/" : project.HubPath!.Trim();
            if (!hubPath.StartsWith("/", StringComparison.Ordinal) || !hubPath.EndsWith("/", StringComparison.Ordinal))
                findings.Add(ProjectCatalogFinding.Error("invalid-hub-path", slug, $"hubPath '{hubPath}' must start and end with '/'."));
            if (!hubPaths.Add(hubPath))
                findings.Add(ProjectCatalogFinding.Error("duplicate-hub-path", slug, $"Duplicate hubPath '{hubPath}' detected."));

            if (string.IsNullOrWhiteSpace(project.GitHubRepo))
            {
                if (!kind.Equals("product", StringComparison.OrdinalIgnoreCase))
                    findings.Add(ProjectCatalogFinding.Warning("missing-github-repo", slug, "Project should define githubRepo."));
            }
            else if (!System.Text.RegularExpressions.Regex.IsMatch(project.GitHubRepo!, "^[^/\\s]+/[^/\\s]+$"))
                findings.Add(ProjectCatalogFinding.Error("invalid-github-repo", slug, $"githubRepo '{project.GitHubRepo}' must match owner/repo."));

            if (contentMode.Equals("external", StringComparison.OrdinalIgnoreCase))
            {
                if (string.IsNullOrWhiteSpace(project.ExternalUrl))
                {
                    findings.Add(ProjectCatalogFinding.Error("missing-external-url", slug, "external contentMode requires externalUrl."));
                }
                else if (!project.ExternalUrl!.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                {
                    findings.Add(ProjectCatalogFinding.Warning("external-url-not-https", slug, $"externalUrl '{project.ExternalUrl}' should use https://."));
                }
            }

            ValidateProjectLinkAndSurfaceContracts(findings, project, slug, mode, contentMode);
            ValidateProductCatalogContract(findings, project, slug, mode, contentMode);
        }

        return findings;
    }

    private static void ValidateProjectLinkAndSurfaceContracts(
        List<ProjectCatalogFinding> findings,
        ProjectCatalogEntry project,
        string slug,
        string mode,
        string contentMode)
    {
        foreach (var unknownSurface in EnumerateUnknownDictionaryKeys(project.Surfaces, AllowedProjectSurfaceKeys))
        {
            findings.Add(ProjectCatalogFinding.Warning(
                "unknown-surface-key",
                slug,
                $"Unknown surface key '{unknownSurface}'. Allowed keys: {string.Join(", ", AllowedProjectSurfaceKeys)}."));
        }

        foreach (var unknownLink in EnumerateUnknownDictionaryKeys(project.Links, AllowedProjectLinkKeys))
        {
            findings.Add(ProjectCatalogFinding.Warning(
                "unknown-link-key",
                slug,
                $"Unknown link key '{unknownLink}'. Allowed keys: {string.Join(", ", AllowedProjectLinkKeys)}."));
        }

        foreach (var key in AllowedProjectLinkKeys)
        {
            var value = TryGetProjectDictionaryValue(project.Links, key);
            if (string.IsNullOrWhiteSpace(value))
                continue;

            if (!IsValidProjectLinkTarget(value))
            {
                findings.Add(ProjectCatalogFinding.Warning(
                    "invalid-link-target",
                    slug,
                    $"Link '{key}' has unsupported target '{value}'. Use an absolute URL or a root-relative route."));
            }
            else if (value.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
            {
                findings.Add(ProjectCatalogFinding.Warning(
                    "link-not-https",
                    slug,
                    $"Link '{key}' uses http://. Prefer https:// when possible."));
            }
        }

        var docsSurface = TryGetProjectSurfaceValue(project.Surfaces, "docs") ?? false;
        var apiDotNetSurface = TryGetProjectSurfaceValue(project.Surfaces, "apiDotNet") ?? false;
        var apiPowerShellSurface = TryGetProjectSurfaceValue(project.Surfaces, "apiPowerShell") ?? false;
        var examplesSurface = TryGetProjectSurfaceValue(project.Surfaces, "examples") ?? false;
        var releasesSurface = TryGetProjectSurfaceValue(project.Surfaces, "releases") ?? false;
        var changelogSurface = TryGetProjectSurfaceValue(project.Surfaces, "changelog") ?? false;

        var docsLink = TryGetProjectDictionaryValue(project.Links, "docs");
        var apiDotNetLink = TryGetProjectDictionaryValue(project.Links, "apiDotNet");
        var apiPowerShellLink = TryGetProjectDictionaryValue(project.Links, "apiPowerShell");
        var examplesLink = TryGetProjectDictionaryValue(project.Links, "examples");
        var changelogLink = TryGetProjectDictionaryValue(project.Links, "changelog");
        var releasesLink = TryGetProjectDictionaryValue(project.Links, "releases");
        var sourceLink = TryGetProjectDictionaryValue(project.Links, "source");
        var websiteLink = TryGetProjectDictionaryValue(project.Links, "website");

        var isDedicatedExternal = contentMode.Equals("external", StringComparison.OrdinalIgnoreCase) ||
                                  mode.Equals("dedicated-external", StringComparison.OrdinalIgnoreCase);
        var hasAnySurface = docsSurface || apiDotNetSurface || apiPowerShellSurface || examplesSurface || releasesSurface || changelogSurface;

        if (isDedicatedExternal && docsSurface &&
            string.IsNullOrWhiteSpace(docsLink) &&
            string.IsNullOrWhiteSpace(project.ExternalUrl) &&
            string.IsNullOrWhiteSpace(websiteLink))
        {
            findings.Add(ProjectCatalogFinding.Warning(
                "docs-surface-missing-link",
                slug,
                "docs surface is enabled for dedicated-external mode but neither links.docs nor externalUrl/links.website is set."));
        }

        if (isDedicatedExternal && apiDotNetSurface && string.IsNullOrWhiteSpace(apiDotNetLink))
        {
            findings.Add(ProjectCatalogFinding.Warning(
                "api-dotnet-surface-missing-link",
                slug,
                "apiDotNet surface is enabled for dedicated-external mode but links.apiDotNet is not set."));
        }

        if (isDedicatedExternal && apiPowerShellSurface && string.IsNullOrWhiteSpace(apiPowerShellLink))
        {
            findings.Add(ProjectCatalogFinding.Warning(
                "api-powershell-surface-missing-link",
                slug,
                "apiPowerShell surface is enabled for dedicated-external mode but links.apiPowerShell is not set."));
        }

        if (isDedicatedExternal &&
            examplesSurface &&
            string.IsNullOrWhiteSpace(examplesLink) &&
            string.IsNullOrWhiteSpace(project.ExternalUrl) &&
            string.IsNullOrWhiteSpace(websiteLink))
        {
            findings.Add(ProjectCatalogFinding.Warning(
                "examples-surface-missing-link",
                slug,
                "examples surface is enabled for dedicated-external mode but neither links.examples nor externalUrl/links.website is set."));
        }

        if (releasesSurface &&
            string.IsNullOrWhiteSpace(releasesLink) &&
            string.IsNullOrWhiteSpace(project.GitHubRepo))
        {
            findings.Add(ProjectCatalogFinding.Warning(
                "releases-surface-missing-link",
                slug,
                "releases surface is enabled but neither links.releases nor githubRepo is available."));
        }

        if (changelogSurface &&
            string.IsNullOrWhiteSpace(changelogLink))
        {
            findings.Add(ProjectCatalogFinding.Warning(
                "changelog-surface-missing-link",
                slug,
                "changelog surface is enabled but links.changelog is missing. Use release telemetry for generated release notes instead of relying on repository CHANGELOG.md fallback."));
        }

        if (hasAnySurface &&
            string.IsNullOrWhiteSpace(sourceLink) &&
            string.IsNullOrWhiteSpace(project.GitHubRepo) &&
            !IsProductProject(project))
        {
            findings.Add(ProjectCatalogFinding.Warning(
                "surface-missing-source",
                slug,
                "At least one surface is enabled, but neither links.source nor githubRepo is set."));
        }
    }

    private static IEnumerable<string> EnumerateUnknownDictionaryKeys<TValue>(
        Dictionary<string, TValue>? dictionary,
        IReadOnlyCollection<string> allowedKeys)
    {
        if (dictionary is null || dictionary.Count == 0)
            yield break;

        foreach (var key in dictionary.Keys)
        {
            if (allowedKeys.Contains(key, StringComparer.OrdinalIgnoreCase))
                continue;
            yield return key;
        }
    }

    private static string? TryGetProjectDictionaryValue(Dictionary<string, string?>? dictionary, string key)
    {
        if (dictionary is null || dictionary.Count == 0 || string.IsNullOrWhiteSpace(key))
            return null;

        foreach (var pair in dictionary)
        {
            if (!pair.Key.Equals(key, StringComparison.OrdinalIgnoreCase))
                continue;
            return NormalizeOptionalString(pair.Value);
        }

        return null;
    }

    internal static bool? TryGetProjectSurfaceValue(Dictionary<string, bool>? dictionary, string key)
    {
        if (dictionary is null || dictionary.Count == 0 || string.IsNullOrWhiteSpace(key))
            return null;

        foreach (var pair in dictionary)
        {
            if (pair.Key.Equals(key, StringComparison.OrdinalIgnoreCase))
                return pair.Value;
        }

        return null;
    }

    private static bool HasProjectDocsSection(ProjectCatalogEntry project)
    {
        return TryGetProjectSurfaceValue(project.Surfaces, "docs") ?? false;
    }

    private static string ResolveProjectHubPath(ProjectCatalogEntry project, string slug)
    {
        var hubPath = NormalizeOptionalString(project.HubPath);
        if (string.IsNullOrWhiteSpace(hubPath))
            hubPath = $"/projects/{slug}/";
        hubPath = hubPath.Replace('\\', '/');
        if (!hubPath.StartsWith("/", StringComparison.Ordinal))
            hubPath = "/" + hubPath;
        if (!hubPath.EndsWith("/", StringComparison.Ordinal))
            hubPath += "/";
        return hubPath;
    }

    private static bool HasProjectApiSection(ProjectCatalogEntry project)
    {
        return (TryGetProjectSurfaceValue(project.Surfaces, "apiPowerShell") ?? false) ||
               (TryGetProjectSurfaceValue(project.Surfaces, "apiDotNet") ?? false);
    }

    private static bool HasProjectExamplesSection(ProjectCatalogEntry project)
    {
        return TryGetProjectSurfaceValue(project.Surfaces, "examples") ?? false;
    }

    private static string? GetProjectDocsLink(ProjectCatalogEntry project)
    {
        if (!HasProjectDocsSection(project))
            return null;

        return TryGetProjectDictionaryValue(project.Links, "docs");
    }

    private static string? GetProjectApiLink(ProjectCatalogEntry project)
    {
        if (!HasProjectApiSection(project))
            return null;

        var apiLink = TryGetProjectDictionaryValue(project.Links, "apiPowerShell");
        if (!string.IsNullOrWhiteSpace(apiLink))
            return apiLink;

        return TryGetProjectDictionaryValue(project.Links, "apiDotNet");
    }

    private static string? GetProjectExamplesLink(ProjectCatalogEntry project)
    {
        if (!HasProjectExamplesSection(project))
            return null;

        return TryGetProjectDictionaryValue(project.Links, "examples");
    }

    private static bool IsValidProjectLinkTarget(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return false;

        var trimmed = value.Trim();
        if (trimmed.StartsWith("/", StringComparison.Ordinal))
        {
            return !trimmed.StartsWith("//", StringComparison.Ordinal) &&
                   !trimmed.Contains('\\') &&
                   !trimmed.Any(char.IsControl);
        }

        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri))
            return false;

        return uri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase) ||
               uri.Scheme.Equals("http", StringComparison.OrdinalIgnoreCase);
    }
}
