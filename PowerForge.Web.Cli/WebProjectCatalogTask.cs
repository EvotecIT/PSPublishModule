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
    private static readonly string[] GeneratedProjectMarkers =
    {
        "meta.generated_by: powerforge.project-catalog",
        "meta.generated_by: update-project-pages",
        "meta.generated_by: generate-project-section-pages"
    };

    private static readonly string[] AllowedProjectModes = { "hub-full", "dedicated-external" };
    private static readonly string[] AllowedProjectContentModes = { "hybrid", "external" };
    private static readonly string[] AllowedProjectStatuses = { "active", "archived", "deprecated", "experimental" };
    private static readonly string[] AllowedProjectSurfaceKeys = { "docs", "apiDotNet", "apiPowerShell", "examples", "changelog", "releases", "downloads" };
    private static readonly string[] AllowedProjectLinkKeys = { "docs", "apiDotNet", "apiPowerShell", "examples", "changelog", "releases", "downloads", "source", "website", "nuget", "powerShellGallery", "privateGallery", "privateFeed", "blog", "appStore", "support", "privacy" };
    private static readonly JsonSerializerOptions ProjectSitemapFingerprintJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    internal static void Execute(JsonElement step, string baseDir, WebPipelineStepResult stepResult)
    {
        var catalogPath = ResolvePath(baseDir, GetString(step, "catalog") ?? GetString(step, "catalogPath") ?? GetString(step, "catalog-path") ?? "./data/projects/catalog.json");
        if (string.IsNullOrWhiteSpace(catalogPath))
            throw new InvalidOperationException("project-catalog requires catalog path.");
        if (!File.Exists(catalogPath))
            throw new InvalidOperationException($"project-catalog catalog file not found: {catalogPath}");

        var sourcesRoot = ResolvePath(baseDir, GetString(step, "sourcesRoot") ?? GetString(step, "sources-root") ?? "./projects-sources");
        var contentRoot = ResolvePath(baseDir, GetString(step, "contentRoot") ?? GetString(step, "content-root") ?? "./content/projects");
        // Optional: generate separate product pages (e.g. /products/<slug>/) next to project pages.
        var productContentRoot = ResolvePath(baseDir, GetString(step, "productContentRoot") ?? GetString(step, "product-content-root"));
        // productRoute alone keeps product paths in the catalog without writing pages (for example in a validation-only step).
        var productRoute = NormalizeProductRoute(
            GetString(step, "productRoute") ??
            GetString(step, "product-route") ??
            (string.IsNullOrWhiteSpace(productContentRoot) ? null : "/products/"));
        var publishPath = ResolvePath(baseDir, GetString(step, "publishPath") ?? GetString(step, "publish-path") ?? "./static/data/projects/catalog.json");
        var redirectCsvPath = ResolvePath(baseDir, GetString(step, "redirectCsvPath") ?? GetString(step, "redirect-csv-path"));
        var summaryPath = ResolvePath(baseDir, GetString(step, "summaryPath") ?? GetString(step, "summary-path") ?? "./Build/project-catalog-last-run.json");
        var curationCsvPath = ResolvePath(baseDir, GetString(step, "curationCsv") ?? GetString(step, "curation-csv") ?? "./data/projects/curation.csv");
        var statsPath = ResolvePath(baseDir, GetString(step, "statsPath") ?? GetString(step, "stats-path") ?? "./data/ecosystem/stats.json");

        var importManifests = GetBool(step, "importManifests") ?? GetBool(step, "import-manifests") ?? true;
        var applyCuration = GetBool(step, "applyCuration") ?? GetBool(step, "apply-curation") ?? true;
        var validate = GetBool(step, "validate") ?? true;
        var failOnWarnings = GetBool(step, "failOnWarnings") ?? GetBool(step, "fail-on-warnings") ?? false;
        var allowCreateProjects = GetBool(step, "allowCreateProjects") ?? GetBool(step, "allow-create-projects") ?? false;
        var generatePages = GetBool(step, "generatePages") ?? GetBool(step, "generate-pages") ?? true;
        // Project pages hand their product presentation to the product page, so only do that when product pages are generated too.
        if (generatePages && string.IsNullOrWhiteSpace(productContentRoot))
            productRoute = null;
        var generateSections = GetBool(step, "generateSections") ?? GetBool(step, "generate-sections") ?? true;
        var forceOverwriteExisting = GetBool(step, "forceOverwriteExisting") ?? GetBool(step, "force-overwrite-existing") ?? false;
        var includeUnlistedInIndex = GetBool(step, "includeUnlistedInIndex") ?? GetBool(step, "include-unlisted-in-index") ?? false;
        var mergeTelemetry = GetBool(step, "mergeTelemetry") ?? GetBool(step, "merge-telemetry") ?? true;
        var mergeReleaseTelemetry = GetBool(step, "mergeReleaseTelemetry") ?? GetBool(step, "merge-release-telemetry") ?? false;
        var hubSectionLinkTarget = NormalizeHubSectionLinkTarget(
            GetString(step, "hubSectionLinkTarget") ??
            GetString(step, "hub-section-link-target") ??
            GetString(step, "sectionLinkTarget") ??
            GetString(step, "section-link-target"));
        var bootstrapFromStats = GetBool(step, "bootstrapFromStats") ?? GetBool(step, "bootstrap-from-stats") ?? false;
        var bootstrapTop = GetInt(step, "bootstrapTop") ?? GetInt(step, "bootstrap-top") ?? 0;
        var bootstrapMinimumStars = GetInt(step, "bootstrapMinimumStars") ?? GetInt(step, "bootstrap-minimum-stars") ?? 0;
        var bootstrapIncludeArchived = GetBool(step, "bootstrapIncludeArchived") ?? GetBool(step, "bootstrap-include-archived") ?? false;
        var bootstrapExcludeRepos = ParseTokenSet(
            GetString(step, "bootstrapExcludeRepos") ??
            GetString(step, "bootstrap-exclude-repos") ??
            GetString(step, "excludeRepos") ??
            GetString(step, "exclude-repos"));
        var githubToken = GetString(step, "githubToken") ?? GetString(step, "github-token") ?? GetString(step, "token");
        var githubTokenEnv = GetString(step, "githubTokenEnv") ?? GetString(step, "github-token-env") ?? GetString(step, "tokenEnv") ?? GetString(step, "token-env");
        if (string.IsNullOrWhiteSpace(githubToken) && !string.IsNullOrWhiteSpace(githubTokenEnv))
            githubToken = Environment.GetEnvironmentVariable(githubTokenEnv);
        var githubApiBaseUrl = GetString(step, "githubApiBaseUrl") ?? GetString(step, "github-api-base-url") ?? "https://api.github.com";
        var releaseTimeoutSeconds = GetInt(step, "releaseTimeoutSeconds") ?? GetInt(step, "release-timeout-seconds") ?? 20;

        var serializerOptions = new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            WriteIndented = true
        };

        var catalog = JsonSerializer.Deserialize<ProjectCatalogDocument>(File.ReadAllText(catalogPath), serializerOptions)
                      ?? new ProjectCatalogDocument();
        catalog.Projects ??= new List<ProjectCatalogEntry>();

        var projectBySlug = new Dictionary<string, ProjectCatalogEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var project in catalog.Projects)
        {
            var slug = NormalizeSlug(project.Slug);
            if (string.IsNullOrWhiteSpace(slug))
                continue;
            if (!projectBySlug.ContainsKey(slug))
                projectBySlug[slug] = project;
        }

        var discoveredManifests = 0;
        var importedManifests = 0;
        var createdProjects = 0;
        var skippedManifests = 0;

        if (importManifests && !string.IsNullOrWhiteSpace(sourcesRoot) && Directory.Exists(sourcesRoot))
        {
            foreach (var projectDir in Directory.GetDirectories(sourcesRoot))
            {
                var manifestPath = FindProjectManifestPath(projectDir);
                if (string.IsNullOrWhiteSpace(manifestPath) || !File.Exists(manifestPath))
                    continue;

                discoveredManifests++;
                ProjectManifestData? manifest;
                try
                {
                    manifest = JsonSerializer.Deserialize<ProjectManifestData>(File.ReadAllText(manifestPath), serializerOptions);
                }
                catch
                {
                    skippedManifests++;
                    continue;
                }

                if (manifest is null)
                {
                    skippedManifests++;
                    continue;
                }

                var slug = NormalizeSlug(manifest.Slug);
                if (string.IsNullOrWhiteSpace(slug))
                    slug = NormalizeSlug(Path.GetFileName(projectDir));
                if (string.IsNullOrWhiteSpace(slug))
                {
                    skippedManifests++;
                    continue;
                }

                if (!projectBySlug.TryGetValue(slug, out var project))
                {
                    if (!allowCreateProjects)
                    {
                        skippedManifests++;
                        continue;
                    }

                    project = new ProjectCatalogEntry
                    {
                        Slug = slug,
                        Name = string.IsNullOrWhiteSpace(manifest.Name) ? slug : manifest.Name!.Trim(),
                        Mode = NormalizeProjectMode(manifest.Mode, fallback: "hub-full"),
                        ContentMode = NormalizeProjectContentMode(manifest.ContentMode, manifest.Mode ?? "hub-full"),
                        HubPath = $"/projects/{slug}/",
                        Description = string.IsNullOrWhiteSpace(manifest.Description) ? $"{slug} project page." : manifest.Description!.Trim(),
                        Links = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase),
                        Surfaces = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase),
                        Artifacts = new ProjectCatalogArtifacts()
                    };
                    catalog.Projects.Add(project);
                    projectBySlug[slug] = project;
                    createdProjects++;
                }

                MergeManifestIntoProject(project, manifest, manifestPath, baseDir);
                importedManifests++;
            }
        }

        var bootstrapCreatedProjects = 0;
        if (bootstrapFromStats && !string.IsNullOrWhiteSpace(statsPath) && File.Exists(statsPath))
        {
            bootstrapCreatedProjects = BootstrapProjectsFromStats(
                catalog.Projects,
                projectBySlug,
                statsPath,
                serializerOptions,
                allowCreateProjects,
                bootstrapTop,
                bootstrapMinimumStars,
                bootstrapIncludeArchived,
                bootstrapExcludeRepos);
        }

        var curationUpdates = 0;
        if (applyCuration && !string.IsNullOrWhiteSpace(curationCsvPath) && File.Exists(curationCsvPath))
            curationUpdates = ApplyProjectCuration(projectBySlug, curationCsvPath);

        var telemetryMerged = 0;
        if (mergeTelemetry && !string.IsNullOrWhiteSpace(statsPath) && File.Exists(statsPath))
            telemetryMerged = MergeProjectTelemetry(catalog.Projects, statsPath, serializerOptions);

        var releaseTelemetryMerged = 0;
        if (mergeReleaseTelemetry)
            releaseTelemetryMerged = MergeProjectReleaseTelemetry(catalog.Projects, githubToken, githubApiBaseUrl, releaseTimeoutSeconds);

        NormalizeProjectCatalogContracts(catalog.Projects, hubSectionLinkTarget, productRoute);

        catalog.GeneratedOn = DateTimeOffset.UtcNow.ToString("O");
        catalog.Projects = catalog.Projects
            .OrderBy(static value => value.Name ?? value.Slug ?? string.Empty, StringComparer.OrdinalIgnoreCase)
            .ToList();

        List<ProjectCatalogFinding>? findings = null;
        if (validate)
        {
            findings = ValidateProjectCatalog(catalog.Projects);
            var errors = findings.Count(f => f.Level.Equals("error", StringComparison.OrdinalIgnoreCase));
            var warnings = findings.Count(f => f.Level.Equals("warning", StringComparison.OrdinalIgnoreCase));
            if (errors > 0)
                throw new InvalidOperationException($"project-catalog validation failed: {errors} error(s), {warnings} warning(s).");
            if (failOnWarnings && warnings > 0)
                throw new InvalidOperationException($"project-catalog validation failed: warnings detected ({warnings}) and failOnWarnings is enabled.");
        }

        var writeCatalogDirectory = Path.GetDirectoryName(catalogPath);
        if (!string.IsNullOrWhiteSpace(writeCatalogDirectory))
            Directory.CreateDirectory(writeCatalogDirectory);
        File.WriteAllText(catalogPath, JsonSerializer.Serialize(catalog, serializerOptions));

        var pagesWritten = 0;
        var pagesSkipped = 0;
        if (generatePages)
            GenerateProjectPages(catalog.Projects, contentRoot ?? string.Empty, forceOverwriteExisting, includeUnlistedInIndex, out pagesWritten, out pagesSkipped);

        var productPagesWritten = 0;
        var productPagesSkipped = 0;
        var productPagesDeleted = 0;
        if (generatePages && !string.IsNullOrWhiteSpace(productContentRoot))
            GenerateProductPages(catalog.Projects, productContentRoot, forceOverwriteExisting, out productPagesWritten, out productPagesSkipped, out productPagesDeleted);

        var sectionsWritten = 0;
        var sectionsSkipped = 0;
        var sectionsDeleted = 0;
        if (generateSections)
            GenerateProjectSectionPages(catalog.Projects, contentRoot ?? string.Empty, forceOverwriteExisting, out sectionsWritten, out sectionsSkipped, out sectionsDeleted);

        if (!string.IsNullOrWhiteSpace(publishPath))
        {
            var publishDirectory = Path.GetDirectoryName(publishPath);
            if (!string.IsNullOrWhiteSpace(publishDirectory))
                Directory.CreateDirectory(publishDirectory);
            File.Copy(catalogPath, publishPath, overwrite: true);
        }

        var redirectRowsWritten = 0;
        if (!string.IsNullOrWhiteSpace(redirectCsvPath))
            redirectRowsWritten = WriteProjectExternalRedirectCsv(catalog.Projects, redirectCsvPath);

        if (!string.IsNullOrWhiteSpace(summaryPath))
        {
            var summaryDirectory = Path.GetDirectoryName(summaryPath);
            if (!string.IsNullOrWhiteSpace(summaryDirectory))
                Directory.CreateDirectory(summaryDirectory);
            var summary = new
            {
                generatedOn = DateTimeOffset.UtcNow.ToString("O"),
                catalogPath = Path.GetFullPath(catalogPath),
                publishPath = string.IsNullOrWhiteSpace(publishPath) ? null : Path.GetFullPath(publishPath),
                redirectCsvPath = string.IsNullOrWhiteSpace(redirectCsvPath) ? null : Path.GetFullPath(redirectCsvPath),
                redirectRowsWritten,
                projectCount = catalog.Projects.Count,
                discoveredManifests,
                importedManifests,
                createdProjects,
                skippedManifests,
                bootstrapFromStats,
                bootstrapTop,
                bootstrapMinimumStars,
                bootstrapIncludeArchived,
                bootstrapCreatedProjects,
                curationUpdates,
                mergeTelemetry,
                statsPath = string.IsNullOrWhiteSpace(statsPath) ? null : Path.GetFullPath(statsPath),
                telemetryMerged,
                mergeReleaseTelemetry,
                releaseTelemetryMerged,
                hubSectionLinkTarget,
                pagesWritten,
                pagesSkipped,
                productContentRoot = string.IsNullOrWhiteSpace(productContentRoot) ? null : Path.GetFullPath(productContentRoot),
                productPagesWritten,
                productPagesSkipped,
                productPagesDeleted,
                sectionsWritten,
                sectionsSkipped,
                sectionsDeleted,
                errors = findings?.Count(f => f.Level.Equals("error", StringComparison.OrdinalIgnoreCase)) ?? 0,
                warnings = findings?.Count(f => f.Level.Equals("warning", StringComparison.OrdinalIgnoreCase)) ?? 0,
                findings
            };
            File.WriteAllText(summaryPath, JsonSerializer.Serialize(summary, PowerForgeJson.Report));
        }

        stepResult.Success = true;
        stepResult.Message = $"project-catalog ok: projects={catalog.Projects.Count}; manifests={importedManifests}/{discoveredManifests}; bootstrap={bootstrapCreatedProjects}; telemetry={telemetryMerged}; releases={releaseTelemetryMerged}; pages={pagesWritten}; sections={sectionsWritten}; redirects={redirectRowsWritten}; staleSectionsDeleted={sectionsDeleted}";
    }
}
