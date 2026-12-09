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
    private static readonly string[] DefaultProjectApiPlaceholderMarkers =
    {
        "{{ Fill in the Synopsis }}",
        "{{ Fill in the Description }}",
        "{{ Add example code here }}",
        "{{ Add example description here }}",
        "{{ Fill HTML Description }}"
    };

    internal static void Execute(
        JsonElement step,
        string label,
        string baseDir,
        bool fast,
        string effectiveMode,
        WebConsoleLogger? logger,
        string lastBuildOutPath,
        WebPipelineStepResult stepResult)
    {
        var catalogPath = ResolvePath(baseDir,
            GetString(step, "catalog") ??
            GetString(step, "catalogPath") ??
            GetString(step, "catalog-path") ??
            "./data/projects/catalog.json");
        if (string.IsNullOrWhiteSpace(catalogPath))
            throw new InvalidOperationException("project-apidocs requires catalog path.");
        catalogPath = Path.GetFullPath(catalogPath);
        if (!File.Exists(catalogPath))
            throw new InvalidOperationException($"project-apidocs catalog file not found: {catalogPath}");

        var sourcesRoot = ResolvePath(baseDir,
            GetString(step, "sourcesRoot") ??
            GetString(step, "sources-root") ??
            "./projects-sources");
        sourcesRoot = string.IsNullOrWhiteSpace(sourcesRoot) ? string.Empty : Path.GetFullPath(sourcesRoot);

        var apiRoot = ResolveProjectApiArtifactRoot(step, baseDir, logger);

        var siteRoot = ResolvePath(baseDir,
            GetString(step, "siteRoot") ??
            GetString(step, "site-root") ??
            GetString(step, "siteOut") ??
            GetString(step, "site-out"));
        if (string.IsNullOrWhiteSpace(siteRoot))
            siteRoot = string.IsNullOrWhiteSpace(lastBuildOutPath) ? null : lastBuildOutPath;
        siteRoot = string.IsNullOrWhiteSpace(siteRoot) ? string.Empty : Path.GetFullPath(siteRoot);

        var outRoot = ResolvePath(baseDir,
            GetString(step, "outRoot") ??
            GetString(step, "out-root") ??
            GetString(step, "projectsOut") ??
            GetString(step, "projects-out"));
        if (string.IsNullOrWhiteSpace(outRoot))
        {
            if (string.IsNullOrWhiteSpace(siteRoot))
                throw new InvalidOperationException("project-apidocs requires siteRoot/outRoot or a prior build step.");
            outRoot = Path.Combine(siteRoot, "projects");
        }
        outRoot = Path.GetFullPath(outRoot);

        var summaryPath = ResolvePath(baseDir,
            GetString(step, "summaryPath") ??
            GetString(step, "summary-path") ??
            "./Build/project-apidocs-last-run.json");
        var suiteTitle = GetString(step, "suiteTitle") ??
                         GetString(step, "suite-title") ??
                         GetString(step, "title") ??
                         "Project APIs";
        var suiteHomeUrl = GetString(step, "suiteHomeUrl") ?? GetString(step, "suite-home-url");
        var suiteHomeLabel = GetString(step, "suiteHomeLabel") ?? GetString(step, "suite-home-label");
        var suiteNarrativeManifestPaths = WebProjectDocsSyncTask.ResolvePathCandidates(
            step,
            arrayKeys: new[] { "suiteNarrativeManifests", "suite-narrative-manifests" },
            scalarKeys: new[] { "suiteNarrativeManifest", "suite-narrative-manifest" },
            defaults: Array.Empty<string>())
            .Select(path => ResolvePath(baseDir, path) ?? path)
            .Where(static path => !string.IsNullOrWhiteSpace(path))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var suiteManifestPath = ResolvePath(baseDir,
            GetString(step, "suiteManifestPath") ??
            GetString(step, "suite-manifest-path"));
        if (string.IsNullOrWhiteSpace(suiteManifestPath))
            suiteManifestPath = Path.Combine(outRoot, "api-suite.json");
        var generateSuiteSearch = GetBool(step, "generateSuiteSearch") ?? GetBool(step, "generate-suite-search") ?? true;
        var generateSuiteXrefMap = GetBool(step, "generateSuiteXrefMap") ?? GetBool(step, "generate-suite-xref-map") ?? true;
        var generateSuiteCoverageReport = GetBool(step, "generateSuiteCoverageReport") ?? GetBool(step, "generate-suite-coverage-report") ?? true;
        var generateSuiteRelatedContent = GetBool(step, "generateSuiteRelatedContent") ?? GetBool(step, "generate-suite-related-content") ?? true;
        var suiteSearchPath = ResolvePath(baseDir,
            GetString(step, "suiteSearchPath") ??
            GetString(step, "suite-search-path"));
        if (string.IsNullOrWhiteSpace(suiteSearchPath))
            suiteSearchPath = Path.Combine(outRoot, "api-suite-search.json");
        var suiteXrefMapPath = ResolvePath(baseDir,
            GetString(step, "suiteXrefMapPath") ??
            GetString(step, "suite-xref-map-path"));
        if (string.IsNullOrWhiteSpace(suiteXrefMapPath))
            suiteXrefMapPath = Path.Combine(outRoot, "api-suite-xrefmap.json");
        var suiteCoveragePath = ResolvePath(baseDir,
            GetString(step, "suiteCoveragePath") ??
            GetString(step, "suite-coverage-path"));
        if (string.IsNullOrWhiteSpace(suiteCoveragePath))
            suiteCoveragePath = Path.Combine(outRoot, "api-suite-coverage.json");
        var suiteRelatedContentPath = ResolvePath(baseDir,
            GetString(step, "suiteRelatedContentPath") ??
            GetString(step, "suite-related-content-path"));
        if (string.IsNullOrWhiteSpace(suiteRelatedContentPath))
            suiteRelatedContentPath = Path.Combine(outRoot, "api-suite-related-content.json");
        var suiteNarrativePath = ResolvePath(baseDir,
            GetString(step, "suiteNarrativePath") ??
            GetString(step, "suite-narrative-path"));
        if (string.IsNullOrWhiteSpace(suiteNarrativePath))
            suiteNarrativePath = Path.Combine(outRoot, "api-suite-narrative.json");
        var generateSuiteLandingPage = GetBool(step, "generateSuiteLandingPage") ?? GetBool(step, "generate-suite-landing-page") ?? true;
        var suiteLandingUrl = GetString(step, "suiteLandingUrl") ?? GetString(step, "suite-landing-url");
        var suiteLandingOutputPath = Path.Combine(outRoot, "api-suite");
        var suiteCoverageThresholds = GetProjectApiSuiteCoverageThresholds(step);
        var suiteFailOnCoverage = GetBool(step, "suiteFailOnCoverage") ??
                                  GetBool(step, "suite-fail-on-coverage") ??
                                  (suiteCoverageThresholds.Count > 0);
        var suiteCoveragePreviewCount = GetInt(step, "suiteCoveragePreviewCount") ??
                                        GetInt(step, "suite-coverage-preview-count") ??
                                        5;
        var suiteNarrativeThresholds = GetProjectApiSuiteNarrativeThresholds(step);
        var suiteFailOnNarrative = GetBool(step, "suiteFailOnNarrative") ??
                                   GetBool(step, "suite-fail-on-narrative") ??
                                   suiteNarrativeThresholds.HasRequirements;
        var suiteNarrativePreviewCount = GetInt(step, "suiteNarrativePreviewCount") ??
                                         GetInt(step, "suite-narrative-preview-count") ??
                                         5;
        var failOnMissingSource = GetBool(step, "failOnMissingSource") ?? GetBool(step, "fail-on-missing-source") ?? false;
        var failOnPlaceholderContent = GetBool(step, "failOnPlaceholderContent") ?? GetBool(step, "fail-on-placeholder-content") ?? false;
        var cleanOutput = GetBool(step, "clean") ?? false;
        var preferredApiMode = NormalizeProjectApiMode(
            GetString(step, "preferredMode") ??
            GetString(step, "preferred-mode") ??
            GetString(step, "modePreference") ??
            GetString(step, "mode-preference"));
        var onlyProjects = ParseProjectApiTokenSet(
            GetString(step, "projects") ??
            GetString(step, "project") ??
            GetString(step, "slugs") ??
            GetString(step, "slug"));
        var sourceApiCandidates = WebProjectDocsSyncTask.ResolvePathCandidates(
            step,
            arrayKeys: new[] { "sourceApiPaths", "source-api-paths" },
            scalarKeys: new[] { "sourceApiPath", "source-api-path", "sourceApiFolder", "source-api-folder" },
            defaults: new[] { "WebsiteArtifacts/apidocs", "data/apidocs" });
        var placeholderMarkers = ResolveProjectApiPlaceholderMarkers(step);
        var defaultCssHref = ResolveProjectApiCssHref(step, baseDir, logger);
        var siteConfigPath = ResolveProjectApiSiteConfigPath(step, baseDir);
        var apiLanguage = WebProjectCatalogTask.NormalizeOptionalString(
            GetString(step, "language") ??
            GetString(step, "lang") ??
            GetString(step, "languageCode") ??
            GetString(step, "language-code")) ?? "en";
        var navSurfaceName = ResolveProjectApiNavSurfaceName(
            apiLanguage,
            GetString(step, "navSurface") ??
            GetString(step, "nav-surface") ??
            GetString(step, "navSurfaceName") ??
            GetString(step, "nav-surface-name"));

        var serializerOptions = new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            WriteIndented = true
        };
        var siteSpec = TryLoadProjectApiSiteSpec(siteConfigPath, logger);
        var apiSiteBaseUrl = ResolveProjectApiSiteBaseUrl(siteSpec, apiLanguage);

        var catalog = JsonSerializer.Deserialize<WebProjectCatalogTask.ProjectCatalogDocument>(File.ReadAllText(catalogPath), serializerOptions)
                      ?? new WebProjectCatalogTask.ProjectCatalogDocument();
        var preparedInputs = new List<ProjectApiDocsPreparedInput>();
        var skippedMissing = new List<string>();
        var skippedPlaceholder = new List<string>();

        foreach (var project in catalog.Projects ?? Enumerable.Empty<WebProjectCatalogTask.ProjectCatalogEntry>())
        {
            if (project is null)
                continue;

            var slug = WebProjectCatalogTask.NormalizeSlug(project.Slug);
            if (string.IsNullOrWhiteSpace(slug))
                continue;
            if (onlyProjects.Count > 0 && !onlyProjects.Contains(slug))
                continue;

            var mode = WebProjectCatalogTask.NormalizeProjectMode(project.Mode, "hub-full");
            var contentMode = WebProjectCatalogTask.NormalizeProjectContentMode(project.ContentMode, mode);
            if (contentMode.Equals("external", StringComparison.OrdinalIgnoreCase))
                continue;

            var hasPowerShell = WebProjectCatalogTask.TryGetProjectSurfaceValue(project.Surfaces, "apiPowerShell") ?? false;
            var hasDotNet = WebProjectCatalogTask.TryGetProjectSurfaceValue(project.Surfaces, "apiDotNet") ?? false;
            if (!hasPowerShell && !hasDotNet)
                continue;

            var discoveredInputs = DiscoverProjectApiInputs(
                slug,
                sourcesRoot,
                apiRoot,
                sourceApiCandidates,
                placeholderMarkers);

            var selected = SelectProjectApiInput(discoveredInputs, preferredApiMode, hasPowerShell, hasDotNet);
            if (selected is null)
            {
                var expected = BuildExpectedProjectApiSourcePath(slug, sourcesRoot, apiRoot, sourceApiCandidates);
                skippedMissing.Add(expected);
                DeleteProjectApiOutputIfRequested(outRoot, slug, cleanOutput);
                if (failOnMissingSource)
                    throw new InvalidOperationException($"project-apidocs source api path not found for '{slug}': {expected}");
                continue;
            }

            if (selected.HasPlaceholderContent)
            {
                var placeholderMessage = $"{slug} ({selected.Type}) -> {selected.PlaceholderPath}";
                skippedPlaceholder.Add(placeholderMessage);
                DeleteProjectApiOutputIfRequested(outRoot, slug, cleanOutput);
                if (failOnPlaceholderContent)
                    throw new InvalidOperationException($"project-apidocs placeholder content detected for '{slug}': {selected.PlaceholderPath}");
                continue;
            }

            preparedInputs.Add(BuildProjectApiDocsPreparedInput(
                project,
                slug,
                selected,
                outRoot,
                cleanOutput,
                defaultCssHref,
                siteSpec,
                apiLanguage,
                navSurfaceName,
                apiSiteBaseUrl,
                GetProjectApiDocsOverrides(project, baseDir)));
        }

        var suiteEntries = preparedInputs
            .Select(static prepared => prepared.SuiteEntry)
            .Where(static entry => entry is not null && !string.IsNullOrWhiteSpace(entry.Href))
            .ToArray();
        var effectiveSuiteLandingUrl = suiteEntries.Length > 1 && generateSuiteLandingPage
            ? ResolveProjectApiSuiteLandingUrl(suiteLandingUrl, suiteHomeUrl, siteRoot, outRoot, suiteEntries)
            : null;
        var effectiveSuiteHomeUrl = string.IsNullOrWhiteSpace(suiteHomeUrl)
            ? effectiveSuiteLandingUrl
            : suiteHomeUrl;
        foreach (var prepared in preparedInputs)
        {
            ApplyProjectApiSuite(
                prepared.InputNode,
                prepared.OutputPath,
                suiteTitle,
                effectiveSuiteHomeUrl,
                suiteHomeLabel,
                generateSuiteSearch ? suiteSearchPath : null,
                generateSuiteXrefMap ? suiteXrefMapPath : null,
                generateSuiteCoverageReport ? suiteCoveragePath : null,
                generateSuiteRelatedContent ? suiteRelatedContentPath : null,
                suiteNarrativeManifestPaths.Length > 0 ? suiteNarrativePath : null,
                suiteEntries,
                prepared.SuiteEntry.Id);
        }

        var completed = 0;
        var notes = new List<string>();
        foreach (var prepared in preparedInputs)
        {
            if (prepared.CleanOutput && Directory.Exists(prepared.OutputPath))
                Directory.Delete(prepared.OutputPath, recursive: true);

            using var inputDocument = JsonDocument.Parse(prepared.InputNode.ToJsonString());
            using var merged = WebPipelineRunner.CreateMergedApiDocsStepDocument(step, inputDocument.RootElement);
            var nestedResult = new WebPipelineStepResult { Task = "apidocs" };
            WebPipelineRunner.ExecuteApiDocs(
                merged.RootElement,
                $"{label}/{prepared.Slug}",
                baseDir,
                fast,
                effectiveMode,
                logger,
                nestedResult);

            completed++;
            if (!string.IsNullOrWhiteSpace(nestedResult.Message))
                notes.Add($"{prepared.Slug}: {nestedResult.Message}");
        }

        ProjectApiSuiteArtifacts? suiteArtifacts = null;
        WebApiDocsSuitePortalResult? suitePortal = null;
        var suiteStarterRecommendations = EvaluateProjectApiSuiteStarterRecommendations(
            preparedInputs,
            suiteNarrativeManifestPaths,
            catalogPath,
            baseDir,
            suiteEntries.Length);
        if (suiteStarterRecommendations.Count > 0)
        {
            foreach (var recommendation in suiteStarterRecommendations)
                logger?.Warn($"{label}: {recommendation}");
        }
        if (suiteEntries.Length > 1 && !string.IsNullOrWhiteSpace(suiteManifestPath))
        {
            suiteArtifacts = WriteProjectApiSuiteArtifacts(
                preparedInputs,
                suiteTitle,
                effectiveSuiteHomeUrl,
                suiteHomeLabel,
                suiteEntries,
                suiteNarrativeManifestPaths,
                suiteManifestPath,
                generateSuiteSearch ? suiteSearchPath : null,
                generateSuiteXrefMap ? suiteXrefMapPath : null,
                generateSuiteCoverageReport ? suiteCoveragePath : null,
                generateSuiteRelatedContent ? suiteRelatedContentPath : null,
                suiteNarrativeManifestPaths.Length > 0 ? suiteNarrativePath : null,
                logger);
            if (generateSuiteLandingPage && !string.IsNullOrWhiteSpace(effectiveSuiteLandingUrl))
            {
                suitePortal = WriteProjectApiSuitePortal(
                    step,
                    baseDir,
                    suiteTitle,
                    suiteHomeUrl,
                    suiteHomeLabel,
                    effectiveSuiteLandingUrl,
                    suiteLandingOutputPath,
                    suiteEntries,
                    defaultCssHref,
                    siteConfigPath,
                    apiSiteBaseUrl,
                    suiteArtifacts?.SearchOutputPath,
                    suiteArtifacts?.XrefMapOutputPath,
                    suiteArtifacts?.CoverageOutputPath,
                    suiteArtifacts?.RelatedContentOutputPath,
                    suiteArtifacts?.NarrativeOutputPath,
                    logger);
            }
            WriteProjectApiSuiteManifest(
                suiteManifestPath,
                suiteTitle,
                effectiveSuiteHomeUrl,
                suiteHomeLabel,
                suiteEntries,
                suiteArtifacts,
                BuildSuiteArtifactRelativePath(suiteManifestPath, suitePortal?.IndexPath),
                effectiveSuiteLandingUrl);
        }

        var suiteCoverageIssues = 0;
        if (suiteCoverageThresholds.Count > 0)
        {
            var suiteCoverageFailures = WebPipelineRunner.EvaluateApiDocsCoverageThresholds(
                suiteEntries.Length > 1 && generateSuiteCoverageReport ? suiteCoveragePath : null,
                suiteCoverageThresholds,
                out var suiteCoverageHeadline);
            suiteCoverageIssues = suiteCoverageFailures.Count;
            if (suiteCoverageIssues > 0)
            {
                logger?.Warn($"{label}: project-apidocs suite coverage threshold failures: {suiteCoverageIssues}");

                var previewLimit = Math.Clamp(suiteCoveragePreviewCount, 0, 20);
                if (previewLimit > 0)
                {
                    foreach (var failure in suiteCoverageFailures.Take(previewLimit))
                        logger?.Warn($"{label}: {failure}");

                    var remaining = suiteCoverageFailures.Count - previewLimit;
                    if (remaining > 0)
                        logger?.Warn($"{label}: (+{remaining} more suite coverage issues)");
                }

                if (suiteFailOnCoverage)
                    throw new InvalidOperationException(suiteCoverageHeadline ?? "project-apidocs suite coverage thresholds failed.");
            }
        }

        var suiteNarrativeIssues = 0;
        if (suiteNarrativeThresholds.HasRequirements)
        {
            var suiteNarrativeFailures = EvaluateProjectApiSuiteNarrativeThresholds(
                suiteEntries.Length > 1 ? (suiteNarrativeManifestPaths.Length > 0 ? suiteNarrativePath : null) : null,
                suiteNarrativeThresholds,
                out var suiteNarrativeHeadline);
            suiteNarrativeIssues = suiteNarrativeFailures.Count;
            if (suiteNarrativeIssues > 0)
            {
                logger?.Warn($"{label}: project-apidocs suite narrative threshold failures: {suiteNarrativeIssues}");

                var previewLimit = Math.Clamp(suiteNarrativePreviewCount, 0, 20);
                if (previewLimit > 0)
                {
                    foreach (var failure in suiteNarrativeFailures.Take(previewLimit))
                        logger?.Warn($"{label}: {failure}");

                    var remaining = suiteNarrativeFailures.Count - previewLimit;
                    if (remaining > 0)
                        logger?.Warn($"{label}: (+{remaining} more suite narrative issues)");
                }

                if (suiteFailOnNarrative)
                    throw new InvalidOperationException(suiteNarrativeHeadline ?? "project-apidocs suite narrative thresholds failed.");
            }
        }

        if (!string.IsNullOrWhiteSpace(summaryPath))
        {
            var summaryDirectory = Path.GetDirectoryName(summaryPath);
            if (!string.IsNullOrWhiteSpace(summaryDirectory))
                Directory.CreateDirectory(summaryDirectory);

            var summary = new
            {
                generatedOn = DateTimeOffset.UtcNow.ToString("O"),
                catalogPath,
                sourcesRoot = string.IsNullOrWhiteSpace(sourcesRoot) ? null : sourcesRoot,
                apiRoot = string.IsNullOrWhiteSpace(apiRoot) ? null : apiRoot,
                outRoot,
                preferredApiMode,
                totalProjects = catalog.Projects?.Count ?? 0,
                selectedProjects = preparedInputs.Select(static input => input.Slug).ToArray(),
                generated = completed,
                skippedMissing,
                skippedPlaceholder,
                failOnMissingSource,
                failOnPlaceholderContent,
                suiteManifestPath = suiteEntries.Length > 1 ? suiteManifestPath : null,
                suiteLandingPath = suitePortal?.IndexPath,
                suiteLandingUrl = effectiveSuiteLandingUrl,
                suiteSearchPath = suiteArtifacts?.SearchPath,
                suiteXrefMapPath = suiteArtifacts?.XrefMapPath,
                suiteCoveragePath = suiteArtifacts?.CoveragePath,
                suiteRelatedContentPath = suiteArtifacts?.RelatedContentPath,
                suiteNarrativePath = suiteArtifacts?.NarrativePath,
                suiteCoverageIssueCount = suiteCoverageIssues,
                suiteNarrativeIssueCount = suiteNarrativeIssues,
                suiteStarterRecommendationCount = suiteStarterRecommendations.Count
            };
            File.WriteAllText(summaryPath, JsonSerializer.Serialize(summary, serializerOptions));
        }

        var summaryMessage = notes.Count > 0
            ? string.Join("; ", notes.Take(2))
            : string.Empty;
        var suffix = notes.Count > 2 ? $" (+{notes.Count - 2} more)" : string.Empty;
        var missingNote = skippedMissing.Count > 0 ? $"; missing={skippedMissing.Count}" : string.Empty;
        var placeholderNote = skippedPlaceholder.Count > 0 ? $"; placeholder={skippedPlaceholder.Count}" : string.Empty;
        var suiteNote = suiteEntries.Length > 1 && !string.IsNullOrWhiteSpace(suiteManifestPath)
            ? $"; suite={Path.GetFileName(suiteManifestPath)}"
            : string.Empty;
        var suiteArtifactsNote = BuildSuiteArtifactsSummary(suiteArtifacts);
        var suiteLandingNote = suitePortal is not null ? "; suite-landing=api-suite/" : string.Empty;
        var suiteCoverageNote = suiteCoverageIssues > 0 ? $"; suite-coverage-issues={suiteCoverageIssues}" : string.Empty;
        var suiteNarrativeNote = suiteNarrativeIssues > 0 ? $"; suite-narrative-issues={suiteNarrativeIssues}" : string.Empty;
        var suiteStarterNote = suiteStarterRecommendations.Count > 0 ? $"; suite-guidance-recommendations={suiteStarterRecommendations.Count}" : string.Empty;
        stepResult.Success = true;
        stepResult.Message = string.IsNullOrWhiteSpace(summaryMessage)
            ? $"project-apidocs ok: generated={completed}{missingNote}{placeholderNote}{suiteNote}{suiteArtifactsNote}{suiteLandingNote}{suiteCoverageNote}{suiteNarrativeNote}{suiteStarterNote}"
            : $"project-apidocs ok: generated={completed}{missingNote}{placeholderNote}{suiteNote}{suiteArtifactsNote}{suiteLandingNote}{suiteCoverageNote}{suiteNarrativeNote}{suiteStarterNote}; {summaryMessage}{suffix}";
    }
}
