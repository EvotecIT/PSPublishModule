using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using static PowerForge.Web.Cli.WebPipelineStepArgs;
using static PowerForge.Web.Cli.WebProjectSourcePaths;

namespace PowerForge.Web.Cli;

internal static partial class WebProjectDocsSyncTask
{
    internal static void Execute(JsonElement step, string baseDir, WebPipelineStepResult stepResult)
    {
        var strict = GetBool(step, "strict") ?? true;
        var generateToc = GetBool(step, "generateToc") ?? GetBool(step, "generate-toc") ?? true;
        var failOnMissingSource = GetBool(step, "failOnMissingSource") ?? GetBool(step, "fail-on-missing-source") ?? false;
        var cleanTarget = GetBool(step, "cleanTarget") ?? GetBool(step, "clean-target") ?? false;
        var onlyLocalLinks = GetBool(step, "onlyLocalLinks") ?? GetBool(step, "only-local-links") ?? false;
        var syncDocs = GetBool(step, "syncDocs") ?? GetBool(step, "sync-docs") ?? true;
        var syncApi = GetBool(step, "syncApi") ?? GetBool(step, "sync-api") ?? false;
        var failOnMissingApiSource = GetBool(step, "failOnMissingApiSource") ?? GetBool(step, "fail-on-missing-api-source") ?? false;
        var cleanApiTarget = GetBool(step, "cleanApiTarget") ?? GetBool(step, "clean-api-target") ?? cleanTarget;
        var syncExamples = GetBool(step, "syncExamples") ?? GetBool(step, "sync-examples") ?? true;
        var failOnMissingExamplesSource = GetBool(step, "failOnMissingExamplesSource") ?? GetBool(step, "fail-on-missing-examples-source") ?? false;
        var cleanExamplesTarget = GetBool(step, "cleanExamplesTarget") ?? GetBool(step, "clean-examples-target") ?? cleanTarget;
        var includeDedicatedExternal = GetBool(step, "includeDedicatedExternal") ?? GetBool(step, "include-dedicated-external") ?? false;
        var hydrateFromArtifacts = GetBool(step, "hydrateFromArtifacts") ?? GetBool(step, "hydrate-from-artifacts") ?? true;
        var artifactTimeoutSeconds = GetInt(step, "artifactTimeoutSeconds") ?? GetInt(step, "artifact-timeout-seconds") ?? 60;
        if (artifactTimeoutSeconds < 5)
            artifactTimeoutSeconds = 5;
        var docsSectionFolder = NormalizeRelativePathSegment(GetString(step, "docsSectionFolder") ?? GetString(step, "docs-section-folder"));
        var apiSectionFolder = NormalizeRelativePathSegment(GetString(step, "apiSectionFolder") ?? GetString(step, "api-section-folder"));
        var examplesSectionFolder = NormalizeRelativePathSegment(GetString(step, "examplesSectionFolder") ?? GetString(step, "examples-section-folder"));

        var catalogPath = ResolvePath(baseDir,
            GetString(step, "catalog") ??
            GetString(step, "catalogPath") ??
            GetString(step, "catalog-path") ??
            "./data/projects/catalog.json");
        if (string.IsNullOrWhiteSpace(catalogPath))
            throw new InvalidOperationException("project-docs-sync requires catalog path.");
        catalogPath = Path.GetFullPath(catalogPath);

        var sourcesRoot = ResolvePath(baseDir,
            GetString(step, "sourcesRoot") ??
            GetString(step, "sources-root") ??
            "./projects-sources");
        if (string.IsNullOrWhiteSpace(sourcesRoot))
            throw new InvalidOperationException("project-docs-sync requires sourcesRoot.");
        sourcesRoot = Path.GetFullPath(sourcesRoot);

        var contentRoot = ResolvePath(baseDir,
            GetString(step, "contentRoot") ??
            GetString(step, "content-root") ??
            "./content/docs");
        if (string.IsNullOrWhiteSpace(contentRoot))
            throw new InvalidOperationException("project-docs-sync requires contentRoot.");
        contentRoot = Path.GetFullPath(contentRoot);

        var docsSourceCandidates = ResolvePathCandidates(
            step,
            arrayKeys: new[] { "sourceDocsPaths", "source-docs-paths" },
            scalarKeys: new[] { "sourceDocsPath", "source-docs-path", "sourceDocsFolder", "source-docs-folder" },
            defaults: new[] { "Docs" });

        var apiSourceCandidates = ResolvePathCandidates(
            step,
            arrayKeys: new[] { "sourceApiPaths", "source-api-paths" },
            scalarKeys: new[] { "sourceApiPath", "source-api-path", "sourceApiFolder", "source-api-folder" },
            defaults: new[] { "Website/data/apidocs", "data/apidocs" });

        var examplesSourceCandidates = ResolvePathCandidates(
            step,
            arrayKeys: new[] { "sourceExamplesPaths", "source-examples-paths" },
            scalarKeys: new[] { "sourceExamplesPath", "source-examples-path", "sourceExamplesFolder", "source-examples-folder" },
            defaults: new[] { "Website/content/examples", "content/examples" });
        var selectedProjectSlugs = ResolveProjectDocsProjectFilter(step);
        var linkMappings = ReadProjectDocsLinkMappings(step);

        var apiRoot = ResolvePath(baseDir,
            GetString(step, "apiRoot") ??
            GetString(step, "api-root") ??
            "./data/apidocs");
        if (syncApi && string.IsNullOrWhiteSpace(apiRoot))
            throw new InvalidOperationException("project-docs-sync requires apiRoot when syncApi is enabled.");
        apiRoot = string.IsNullOrWhiteSpace(apiRoot) ? string.Empty : Path.GetFullPath(apiRoot);

        var examplesRoot = ResolvePath(baseDir,
            GetString(step, "examplesRoot") ??
            GetString(step, "examples-root") ??
            "./content/examples");
        if (syncExamples && string.IsNullOrWhiteSpace(examplesRoot))
            throw new InvalidOperationException("project-docs-sync requires examplesRoot when syncExamples is enabled.");
        examplesRoot = string.IsNullOrWhiteSpace(examplesRoot) ? string.Empty : Path.GetFullPath(examplesRoot);

        var artifactWorkRoot = ResolvePath(baseDir,
            GetString(step, "artifactWorkRoot") ??
            GetString(step, "artifact-work-root") ??
            "./_temp/project-artifacts");
        artifactWorkRoot = string.IsNullOrWhiteSpace(artifactWorkRoot)
            ? Path.Combine(Path.GetTempPath(), "powerforge-web-artifacts")
            : Path.GetFullPath(artifactWorkRoot);

        var artifactToken = GetString(step, "artifactToken") ?? GetString(step, "artifact-token") ?? GetString(step, "token");
        var artifactTokenEnv = GetString(step, "artifactTokenEnv") ?? GetString(step, "artifact-token-env") ?? "GITHUB_TOKEN";
        if (string.IsNullOrWhiteSpace(artifactToken) && !string.IsNullOrWhiteSpace(artifactTokenEnv))
            artifactToken = Environment.GetEnvironmentVariable(artifactTokenEnv);
        var powerShellGalleryPackageBaseUrl = ResolvePowerShellGalleryPackageBaseUrl(step);
        var projectsContentRoot = ResolvePath(baseDir,
            GetString(step, "projectsContentRoot") ??
            GetString(step, "projects-content-root"));
        if (string.IsNullOrWhiteSpace(projectsContentRoot))
        {
            var contentParent = Directory.GetParent(contentRoot)?.FullName;
            projectsContentRoot = string.IsNullOrWhiteSpace(contentParent)
                ? string.Empty
                : Path.Combine(contentParent, "projects");
        }
        projectsContentRoot = string.IsNullOrWhiteSpace(projectsContentRoot) ? string.Empty : Path.GetFullPath(projectsContentRoot);

        var summaryPath = ResolvePath(baseDir,
            GetString(step, "summaryPath") ??
            GetString(step, "summary-path") ??
            "./Build/sync-project-docs-last-run.json");

        if (!File.Exists(catalogPath))
        {
            if (strict)
                throw new InvalidOperationException($"project-docs-sync catalog file not found: {catalogPath}");

            if (!string.IsNullOrWhiteSpace(summaryPath))
            {
                WriteProjectDocsSummary(
                    summaryPath,
                    catalogPath,
                    sourcesRoot,
                    contentRoot,
                    apiRoot,
                    examplesRoot,
                    docsSourceCandidates,
                    apiSourceCandidates,
                    examplesSourceCandidates,
                    0,
                    0,
                    0,
                    0,
                    0,
                    0,
                    Array.Empty<string>(),
                    0,
                    0,
                    0,
                    0,
                    Array.Empty<string>(),
                    0,
                    0,
                    0,
                    0,
                    Array.Empty<string>(),
                    0,
                    0,
                    0,
                    0,
                    0,
                    0,
                    artifactWorkRoot,
                    status: "skipped");
            }

            stepResult.Success = true;
            stepResult.Message = $"project-docs-sync skipped: catalog not found '{catalogPath}'.";
            return;
        }

        var projects = ReadProjectDocsCatalog(catalogPath, onlyLocalLinks);
        if (selectedProjectSlugs.Count > 0)
        {
            projects = projects
                .Where(project => selectedProjectSlugs.Contains(WebProjectCatalogTask.NormalizeSlug(project.Slug)))
                .ToList();
        }
        var docsProjects = syncDocs
            ? projects.Where(p => p.HasDocsSurface && (includeDedicatedExternal || !p.ContentMode.Equals("external", StringComparison.OrdinalIgnoreCase))).ToList()
            : new List<ProjectDocsCatalogItem>();
        var apiProjects = syncApi
            ? projects.Where(p => p.HasApiSurface && (includeDedicatedExternal || !p.ContentMode.Equals("external", StringComparison.OrdinalIgnoreCase))).ToList()
            : new List<ProjectDocsCatalogItem>();
        var examplesProjects = syncExamples
            ? projects.Where(p => p.HasExamplesSurface && (includeDedicatedExternal || !p.ContentMode.Equals("external", StringComparison.OrdinalIgnoreCase))).ToList()
            : new List<ProjectDocsCatalogItem>();
        var artifactStats = new ProjectArtifactHydrationStats();
        var artifactCache = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var sourcesRootExists = Directory.Exists(sourcesRoot);

        if (!sourcesRootExists && !hydrateFromArtifacts)
        {
            if (strict)
                throw new InvalidOperationException($"project-docs-sync sources root not found: {sourcesRoot}");

            if (!string.IsNullOrWhiteSpace(summaryPath))
            {
                WriteProjectDocsSummary(
                    summaryPath,
                    catalogPath,
                    sourcesRoot,
                    contentRoot,
                    apiRoot,
                    examplesRoot,
                    docsSourceCandidates,
                    apiSourceCandidates,
                    examplesSourceCandidates,
                    projects.Count,
                    docsProjects.Count,
                    0,
                    docsProjects.Count,
                    0,
                    0,
                    Array.Empty<string>(),
                    apiProjects.Count,
                    0,
                    apiProjects.Count,
                    0,
                    Array.Empty<string>(),
                    examplesProjects.Count,
                    0,
                    examplesProjects.Count,
                    0,
                    Array.Empty<string>(),
                    0,
                    0,
                    0,
                    0,
                    0,
                    0,
                    artifactWorkRoot,
                    status: "skipped");
            }

            stepResult.Success = true;
            stepResult.Message = $"project-docs-sync skipped: sources root not found '{sourcesRoot}'.";
            return;
        }

        if (!sourcesRootExists)
            Directory.CreateDirectory(sourcesRoot);

        if (hydrateFromArtifacts)
        {
            HydrateProjectArtifactSources(
                projects,
                sourcesRoot,
                docsSourceCandidates,
                apiSourceCandidates,
                examplesSourceCandidates,
                syncApi,
                failOnMissingApiSource,
                syncExamples,
                artifactWorkRoot,
                artifactTimeoutSeconds,
                artifactToken,
                powerShellGalleryPackageBaseUrl,
                artifactCache,
                artifactStats);
        }
        var synced = 0;
        var skipped = 0;
        var copiedFiles = 0;
        var tocFiles = 0;
        var missingSources = new List<string>();
        var syncedApi = 0;
        var skippedApi = 0;
        var copiedApiFiles = 0;
        var missingApiSources = new List<string>();
        var syncedExamples = 0;
        var skippedExamples = 0;
        var copiedExampleFiles = 0;
        var missingExampleSources = new List<string>();
        var examplesArtifactSources = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        Directory.CreateDirectory(contentRoot);
        if (syncApi)
            Directory.CreateDirectory(apiRoot);
        if (syncExamples)
            Directory.CreateDirectory(examplesRoot);

        foreach (var project in docsProjects)
        {
            if (string.IsNullOrWhiteSpace(project.Slug))
                continue;

            var slug = project.Slug.Trim().ToLowerInvariant();
            var projectDocsSourceCandidates = GetProjectSourceCandidates(project.ArtifactDocs, docsSourceCandidates);
            var sourceDocsRoot = ResolveExistingProjectSourcePath(sourcesRoot, slug, projectDocsSourceCandidates);
            if (!Directory.Exists(sourceDocsRoot))
            {
                skipped++;
                missingSources.Add(GetExpectedProjectSourcePath(sourcesRoot, slug, projectDocsSourceCandidates));
                if (failOnMissingSource)
                    throw new InvalidOperationException($"project-docs-sync source docs path not found for '{slug}': {GetExpectedProjectSourcePath(sourcesRoot, slug, projectDocsSourceCandidates)}");
                continue;
            }

            var targetDocsProjectRoot = Path.Combine(contentRoot, slug);
            var targetDocsRoot = string.IsNullOrWhiteSpace(docsSectionFolder)
                ? targetDocsProjectRoot
                : Path.Combine(targetDocsProjectRoot, docsSectionFolder);
            if (cleanTarget && Directory.Exists(targetDocsProjectRoot))
                Directory.Delete(targetDocsProjectRoot, recursive: true);
            Directory.CreateDirectory(targetDocsRoot);

            var markdownFiles = Directory
                .EnumerateFiles(sourceDocsRoot, "*.md", SearchOption.AllDirectories)
                .OrderBy(static path => path, StringComparer.OrdinalIgnoreCase)
                .ToList();

            foreach (var sourceFile in markdownFiles)
            {
                var relativePath = Path.GetRelativePath(sourceDocsRoot, sourceFile);
                var targetFile = Path.Combine(targetDocsRoot, relativePath);
                var targetDirectory = Path.GetDirectoryName(targetFile);
                if (!string.IsNullOrWhiteSpace(targetDirectory))
                    Directory.CreateDirectory(targetDirectory);

                CopyProjectDocumentationFile(sourceFile, targetFile, slug, linkMappings);
                copiedFiles++;
            }

            StampProjectDocsMetadata(targetDocsRoot, slug, GetProjectDisplayName(project.GitHubRepoUrl, slug), project.HubPath);

            if (generateToc)
            {
                var tocPath = Path.Combine(targetDocsRoot, "toc.yml");
                var rootDocs = Directory
                    .EnumerateFiles(targetDocsRoot, "*.md", SearchOption.TopDirectoryOnly)
                    .OrderBy(static path => Path.GetFileName(path), StringComparer.OrdinalIgnoreCase)
                    .ToList();

                var lines = new List<string>
                {
                    $"# Auto-generated table of contents for {slug}"
                };
                foreach (var docFile in rootDocs)
                {
                    var fileName = Path.GetFileName(docFile);
                    var baseName = Path.GetFileNameWithoutExtension(fileName).Replace('-', ' ');
                    var title = CultureInfo.CurrentCulture.TextInfo.ToTitleCase(baseName);
                    lines.Add($"- title: \"{EscapeYamlString(title)}\"");
                    lines.Add($"  href: {fileName}");
                }

                File.WriteAllText(tocPath, string.Join(Environment.NewLine, lines), Encoding.UTF8);
                tocFiles++;
            }

            synced++;
        }

        if (syncApi)
        {
            foreach (var project in apiProjects)
            {
                if (string.IsNullOrWhiteSpace(project.Slug))
                    continue;

                var slug = project.Slug.Trim().ToLowerInvariant();
                var projectApiSourceCandidates = GetProjectSourceCandidates(project.ArtifactApi, apiSourceCandidates);
                var sourceApiRoot = ResolveExistingProjectSourcePath(sourcesRoot, slug, projectApiSourceCandidates);
                if (!Directory.Exists(sourceApiRoot))
                {
                    skippedApi++;
                    missingApiSources.Add(GetExpectedProjectSourcePath(sourcesRoot, slug, projectApiSourceCandidates));
                    if (failOnMissingApiSource)
                        throw new InvalidOperationException($"project-docs-sync source api path not found for '{slug}': {GetExpectedProjectSourcePath(sourcesRoot, slug, projectApiSourceCandidates)}");
                    continue;
                }

                var targetApiProjectRoot = Path.Combine(apiRoot, slug);
                var targetApiRoot = string.IsNullOrWhiteSpace(apiSectionFolder)
                    ? targetApiProjectRoot
                    : Path.Combine(targetApiProjectRoot, apiSectionFolder);
                if (cleanApiTarget && Directory.Exists(targetApiProjectRoot))
                    Directory.Delete(targetApiProjectRoot, recursive: true);
                Directory.CreateDirectory(targetApiRoot);

                var apiFiles = Directory
                    .EnumerateFiles(sourceApiRoot, "*", SearchOption.AllDirectories)
                    .OrderBy(static path => path, StringComparer.OrdinalIgnoreCase)
                    .ToList();

                foreach (var sourceFile in apiFiles)
                {
                    var relativePath = Path.GetRelativePath(sourceApiRoot, sourceFile);
                    var targetFile = Path.Combine(targetApiRoot, relativePath);
                    var targetDirectory = Path.GetDirectoryName(targetFile);
                    if (!string.IsNullOrWhiteSpace(targetDirectory))
                        Directory.CreateDirectory(targetDirectory);

                    File.Copy(sourceFile, targetFile, overwrite: true);
                    copiedApiFiles++;
                }

                syncedApi++;
            }
        }

        if (syncExamples)
        {
            foreach (var project in examplesProjects)
            {
                if (string.IsNullOrWhiteSpace(project.Slug))
                    continue;

                var slug = project.Slug.Trim().ToLowerInvariant();
                var projectExamplesSourceCandidates = GetProjectSourceCandidates(project.ArtifactExamples, examplesSourceCandidates);
                var sourceExamplesRoot = ResolveExistingProjectSourcePath(sourcesRoot, slug, projectExamplesSourceCandidates);
                if (!Directory.Exists(sourceExamplesRoot))
                {
                    skippedExamples++;
                    missingExampleSources.Add(GetExpectedProjectSourcePath(sourcesRoot, slug, projectExamplesSourceCandidates));
                    if (failOnMissingExamplesSource)
                        throw new InvalidOperationException($"project-docs-sync source examples path not found for '{slug}': {GetExpectedProjectSourcePath(sourcesRoot, slug, projectExamplesSourceCandidates)}");
                    continue;
                }

                var targetExamplesProjectRoot = Path.Combine(examplesRoot, slug);
                var targetExamplesRoot = string.IsNullOrWhiteSpace(examplesSectionFolder)
                    ? targetExamplesProjectRoot
                    : Path.Combine(targetExamplesProjectRoot, examplesSectionFolder);
                if (cleanExamplesTarget && Directory.Exists(targetExamplesProjectRoot))
                    Directory.Delete(targetExamplesProjectRoot, recursive: true);
                Directory.CreateDirectory(targetExamplesRoot);

                var exampleFiles = Directory
                    .EnumerateFiles(sourceExamplesRoot, "*", SearchOption.AllDirectories)
                    .OrderBy(static path => path, StringComparer.OrdinalIgnoreCase)
                    .ToList();

                foreach (var sourceFile in exampleFiles)
                {
                    var relativePath = Path.GetRelativePath(sourceExamplesRoot, sourceFile);
                    var targetFile = Path.Combine(targetExamplesRoot, relativePath);
                    var targetDirectory = Path.GetDirectoryName(targetFile);
                    if (!string.IsNullOrWhiteSpace(targetDirectory))
                        Directory.CreateDirectory(targetDirectory);

                    CopyProjectDocumentationFile(sourceFile, targetFile, slug, linkMappings);
                    copiedExampleFiles++;
                }

                var matchedExamplesCandidate = TryGetMatchedSourceCandidate(sourcesRoot, slug, sourceExamplesRoot, projectExamplesSourceCandidates);
                if (!string.IsNullOrWhiteSpace(matchedExamplesCandidate))
                    examplesArtifactSources[slug] = matchedExamplesCandidate;

                MaterializeProjectExampleDocs(targetExamplesRoot, project);
                syncedExamples++;
            }
        }

        UpdateProjectSurfaceAvailabilityMetadata(
            projects,
            projectsContentRoot,
            contentRoot,
            apiRoot,
            examplesRoot,
            examplesArtifactSources);

        if (!string.IsNullOrWhiteSpace(summaryPath))
        {
            WriteProjectDocsSummary(
                summaryPath,
                catalogPath,
                sourcesRoot,
                contentRoot,
                apiRoot,
                examplesRoot,
                docsSourceCandidates,
                apiSourceCandidates,
                examplesSourceCandidates,
                projects.Count,
                docsProjects.Count,
                synced,
                skipped,
                copiedFiles,
                tocFiles,
                missingSources,
                apiProjects.Count,
                syncedApi,
                skippedApi,
                copiedApiFiles,
                missingApiSources,
                examplesProjects.Count,
                syncedExamples,
                skippedExamples,
                copiedExampleFiles,
                missingExampleSources,
                artifactStats.DocsHydrated,
                artifactStats.ApiHydrated,
                artifactStats.ExamplesHydrated,
                artifactStats.Downloads,
                artifactStats.CacheHits,
                artifactStats.Failures,
                artifactWorkRoot,
                status: "updated");
        }

        stepResult.Success = true;
        stepResult.Message = $"project-docs-sync ok: docs={synced}/{docsProjects.Count}; docsSkipped={skipped}; docsFiles={copiedFiles}; toc={tocFiles}; api={syncedApi}/{apiProjects.Count}; apiSkipped={skippedApi}; apiFiles={copiedApiFiles}; examples={syncedExamples}/{examplesProjects.Count}; examplesSkipped={skippedExamples}; examplesFiles={copiedExampleFiles}; artifacts(hydrated/downloads/hits/failures)={(artifactStats.DocsHydrated + artifactStats.ApiHydrated + artifactStats.ExamplesHydrated)}/{artifactStats.Downloads}/{artifactStats.CacheHits}/{artifactStats.Failures}";
    }

    private static void WriteProjectDocsSummary(
        string summaryPath,
        string catalogPath,
        string sourcesRoot,
        string contentRoot,
        string apiRoot,
        string examplesRoot,
        IReadOnlyList<string> docsSourceCandidates,
        IReadOnlyList<string> apiSourceCandidates,
        IReadOnlyList<string> examplesSourceCandidates,
        int totalProjects,
        int docsProjects,
        int synced,
        int skipped,
        int copiedFiles,
        int tocFiles,
        IReadOnlyList<string> missingSources,
        int apiProjects,
        int syncedApi,
        int skippedApi,
        int copiedApiFiles,
        IReadOnlyList<string> missingApiSources,
        int examplesProjects,
        int syncedExamples,
        int skippedExamples,
        int copiedExampleFiles,
        IReadOnlyList<string> missingExampleSources,
        int docsHydrated,
        int apiHydrated,
        int examplesHydrated,
        int artifactDownloads,
        int artifactCacheHits,
        int artifactFailures,
        string artifactWorkRoot,
        string status)
    {
        var summaryDirectory = Path.GetDirectoryName(summaryPath);
        if (!string.IsNullOrWhiteSpace(summaryDirectory))
            Directory.CreateDirectory(summaryDirectory);

        var summary = new
        {
            generatedOn = DateTimeOffset.UtcNow.ToString("O"),
            status,
            catalogPath = Path.GetFullPath(catalogPath),
            sourcesRoot = Path.GetFullPath(sourcesRoot),
            contentRoot = Path.GetFullPath(contentRoot),
            apiRoot = string.IsNullOrWhiteSpace(apiRoot) ? null : Path.GetFullPath(apiRoot),
            examplesRoot = string.IsNullOrWhiteSpace(examplesRoot) ? null : Path.GetFullPath(examplesRoot),
            artifactWorkRoot = string.IsNullOrWhiteSpace(artifactWorkRoot) ? null : Path.GetFullPath(artifactWorkRoot),
            sourceDocsPaths = docsSourceCandidates.ToArray(),
            sourceApiPaths = apiSourceCandidates.ToArray(),
            sourceExamplesPaths = examplesSourceCandidates.ToArray(),
            totalProjects,
            docsProjects,
            synced,
            skipped,
            copiedFiles,
            tocFiles,
            missingSources = missingSources.ToArray(),
            apiProjects,
            syncedApi,
            skippedApi,
            copiedApiFiles,
            missingApiSources = missingApiSources.ToArray(),
            examplesProjects,
            syncedExamples,
            skippedExamples,
            copiedExampleFiles,
            missingExampleSources = missingExampleSources.ToArray(),
            docsHydrated,
            apiHydrated,
            examplesHydrated,
            artifactDownloads,
            artifactCacheHits,
            artifactFailures
        };
        File.WriteAllText(summaryPath, JsonSerializer.Serialize(summary, PowerForgeJson.Report));
    }
}
