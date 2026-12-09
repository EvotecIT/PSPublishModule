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
    private static List<WebPipelineRunner.ApiDocsCoverageThreshold> GetProjectApiSuiteCoverageThresholds(JsonElement step)
    {
        if (WebPipelineRunner.TryGetObject(step, "suiteCoverage", out var suiteCoverage) ||
            WebPipelineRunner.TryGetObject(step, "suite-coverage", out suiteCoverage))
        {
            return WebPipelineRunner.GetApiDocsCoverageThresholds(suiteCoverage);
        }

        return new List<WebPipelineRunner.ApiDocsCoverageThreshold>();
    }

    private static ProjectApiSuiteNarrativeThresholds GetProjectApiSuiteNarrativeThresholds(JsonElement step)
    {
        if (WebPipelineRunner.TryGetObject(step, "suiteNarrative", out var suiteNarrative) ||
            WebPipelineRunner.TryGetObject(step, "suite-narrative", out suiteNarrative))
        {
            return new ProjectApiSuiteNarrativeThresholds
            {
                MinSectionCount = GetInt(suiteNarrative, "minSectionCount") ?? GetInt(suiteNarrative, "min-section-count"),
                MinItemCount = GetInt(suiteNarrative, "minItemCount") ?? GetInt(suiteNarrative, "min-item-count"),
                RequireSummary = GetBool(suiteNarrative, "requireSummary") ?? GetBool(suiteNarrative, "require-summary") ?? false,
                MinSuiteEntryCoveragePercent = GetDouble(suiteNarrative, "minSuiteEntryCoveragePercent") ?? GetDouble(suiteNarrative, "min-suite-entry-coverage-percent"),
                MaxUncoveredSuiteEntryCount = GetInt(suiteNarrative, "maxUncoveredSuiteEntryCount") ?? GetInt(suiteNarrative, "max-uncovered-suite-entry-count")
            };
        }

        return new ProjectApiSuiteNarrativeThresholds();
    }

    private static List<string> EvaluateProjectApiSuiteStarterRecommendations(
        IReadOnlyList<ProjectApiDocsPreparedInput> preparedInputs,
        IReadOnlyList<string> suiteNarrativeManifestPaths,
        string? catalogPath,
        string baseDir,
        int suiteProjectCount)
    {
        var recommendations = new List<string>();

        if (HasProjectApiSuiteStarterArtifacts(catalogPath, baseDir))
        {
            if (preparedInputs.Count == 0)
            {
                recommendations.Add("[PFWEB.APIDOCS.SUITE] Multi-project API suite starter is still using an empty catalog or no resolved project APIs; copy the starter template entries into catalog.json and replace the sample placeholders before relying on project-apidocs.");
            }

            var sampleSlugCount = preparedInputs.Count(static prepared =>
                string.Equals(prepared.Slug, "sample-project", StringComparison.OrdinalIgnoreCase));
            if (sampleSlugCount > 0)
            {
                recommendations.Add($"[PFWEB.APIDOCS.SUITE] Multi-project API suite still includes starter slug 'sample-project' ({sampleSlugCount} project(s)); replace scaffold sample entries with real project slugs before publishing the suite.");
            }

            var sampleManifestCount = preparedInputs.Count(static prepared =>
                prepared.RelatedContentManifestPaths.Any(static path =>
                    path.Contains("sample-project-api-guides.json", StringComparison.OrdinalIgnoreCase)));
            if (sampleManifestCount > 0)
            {
                recommendations.Add($"[PFWEB.APIDOCS.SUITE] Multi-project API suite still references starter manifest 'sample-project-api-guides.json' for {sampleManifestCount} project(s); duplicate the template manifest per real project before treating related-content coverage as meaningful.");
            }
        }

        if (suiteProjectCount <= 1)
            return recommendations;

        var narrativeConfigured = suiteNarrativeManifestPaths is { Count: > 0 };
        if (!narrativeConfigured)
        {
            recommendations.Add("[PFWEB.APIDOCS.SUITE] Multi-project API suite is missing suiteNarrativeManifest(s); add a suite narrative so the portal can render a Start Here path.");
        }

        var quickStartProjectCount = preparedInputs.Count(static prepared => prepared.HasQuickStartTypes);
        if (quickStartProjectCount == 0)
        {
            recommendations.Add("[PFWEB.APIDOCS.SUITE] Multi-project API suite has no project-level quickStartTypes; add apiDocs.quickStartTypes in the catalog so entry-point APIs can be tracked and gated.");
        }
        else if (quickStartProjectCount < suiteProjectCount)
        {
            recommendations.Add($"[PFWEB.APIDOCS.SUITE] Only {quickStartProjectCount}/{suiteProjectCount} suite projects declare apiDocs.quickStartTypes; expand quick-start coverage so the portal reflects each project's main entry points.");
        }

        var relatedContentProjectCount = preparedInputs.Count(static prepared => prepared.RelatedContentManifestPaths is { Count: > 0 });
        if (relatedContentProjectCount == 0)
        {
            recommendations.Add("[PFWEB.APIDOCS.SUITE] Multi-project API suite has no project-level relatedContentManifest(s); add curated guides/samples so suite discovery links reference authored docs, not only raw API pages.");
        }
        else if (relatedContentProjectCount < suiteProjectCount)
        {
            recommendations.Add($"[PFWEB.APIDOCS.SUITE] Only {relatedContentProjectCount}/{suiteProjectCount} suite projects declare apiDocs.relatedContentManifest(s); add curated guides for the remaining projects to balance suite discovery.");
        }

        return recommendations;
    }

    private static bool HasProjectApiSuiteStarterArtifacts(string? catalogPath, string baseDir)
    {
        var root = baseDir;
        var catalogDirectory = !string.IsNullOrWhiteSpace(catalogPath)
            ? Path.GetDirectoryName(catalogPath)
            : null;
        if (!string.IsNullOrWhiteSpace(catalogDirectory))
            root = Path.GetDirectoryName(catalogDirectory) is { Length: > 0 } dataDir && dataDir.EndsWith("data", StringComparison.OrdinalIgnoreCase)
                ? Path.GetDirectoryName(dataDir) ?? baseDir
                : baseDir;

        var starterCatalogTemplatePath = !string.IsNullOrWhiteSpace(catalogDirectory)
            ? Path.Combine(catalogDirectory, "catalog.project-template.json")
            : Path.Combine(baseDir, "data", "projects", "catalog.project-template.json");
        var starterRelatedContentPath = !string.IsNullOrWhiteSpace(catalogDirectory)
            ? Path.Combine(catalogDirectory, "sample-project-api-guides.json")
            : Path.Combine(baseDir, "data", "projects", "sample-project-api-guides.json");
        var starterGuidePath = Path.Combine(root, "content", "docs", "projects", "api-guide-template.md");

        return File.Exists(starterCatalogTemplatePath) ||
               File.Exists(starterRelatedContentPath) ||
               File.Exists(starterGuidePath);
    }

    private static List<string> EvaluateProjectApiSuiteNarrativeThresholds(
        string? narrativePath,
        ProjectApiSuiteNarrativeThresholds thresholds,
        out string? headline)
    {
        headline = null;
        var failures = new List<string>();
        if (thresholds is null || !thresholds.HasRequirements)
            return failures;

        if (string.IsNullOrWhiteSpace(narrativePath) || !File.Exists(narrativePath))
        {
            var message = "Suite narrative artifact not found; cannot evaluate suite narrative thresholds. Configure suiteNarrativeManifest(s) or emit api-suite-narrative.json.";
            failures.Add(message);
            headline = message;
            return failures;
        }

        using var document = JsonDocument.Parse(File.ReadAllText(narrativePath));
        var root = document.RootElement;

        if (thresholds.MinSectionCount.HasValue &&
            (!WebPipelineRunner.TryGetJsonDoubleByPath(root, "sectionCount", out var sectionCount) || sectionCount + 0.0001 < thresholds.MinSectionCount.Value))
        {
            failures.Add($"Suite narrative section count: {(WebPipelineRunner.TryGetJsonDoubleByPath(root, "sectionCount", out sectionCount) ? $"{sectionCount:0.##}" : "missing")} is below required {thresholds.MinSectionCount.Value:0.##}.");
        }

        if (thresholds.MinItemCount.HasValue &&
            (!WebPipelineRunner.TryGetJsonDoubleByPath(root, "itemCount", out var itemCount) || itemCount + 0.0001 < thresholds.MinItemCount.Value))
        {
            failures.Add($"Suite narrative item count: {(WebPipelineRunner.TryGetJsonDoubleByPath(root, "itemCount", out itemCount) ? $"{itemCount:0.##}" : "missing")} is below required {thresholds.MinItemCount.Value:0.##}.");
        }

        if (thresholds.RequireSummary &&
            (!TryGetJsonBoolByPath(root, "content.summaryPresent", out var summaryPresent) || !summaryPresent))
        {
            failures.Add("Suite narrative summary is required but missing.");
        }

        if (thresholds.MinSuiteEntryCoveragePercent.HasValue)
        {
            if (!WebPipelineRunner.TryGetJsonDoubleByPath(root, "coverage.suiteEntries.percent", out var coveragePercent))
            {
                failures.Add("Suite narrative entry coverage percent is missing from the suite narrative artifact.");
            }
            else if (coveragePercent + 0.0001 < thresholds.MinSuiteEntryCoveragePercent.Value)
            {
                failures.Add($"Suite narrative entry coverage: {WebPipelineRunner.FormatCoverageValue(coveragePercent, asPercent: true)} is below required {WebPipelineRunner.FormatCoverageValue(thresholds.MinSuiteEntryCoveragePercent.Value, asPercent: true)}.");
            }
        }

        if (thresholds.MaxUncoveredSuiteEntryCount.HasValue)
        {
            if (!WebPipelineRunner.TryGetJsonDoubleByPath(root, "coverage.suiteEntries.uncoveredCount", out var uncoveredCount))
            {
                failures.Add("Suite narrative uncovered suite entry count is missing from the suite narrative artifact.");
            }
            else if (uncoveredCount - thresholds.MaxUncoveredSuiteEntryCount.Value > 0.0001)
            {
                failures.Add($"Suite narrative uncovered suite entries: {uncoveredCount:0.##} exceeds allowed {thresholds.MaxUncoveredSuiteEntryCount.Value:0.##}.");
            }
        }

        headline = failures.FirstOrDefault();
        return failures;
    }

    private static void ApplyProjectApiSuite(
        JsonObject node,
        string apiOutputPath,
        string? suiteTitle,
        string? suiteHomeUrl,
        string? suiteHomeLabel,
        string? suiteSearchPath,
        string? suiteXrefMapPath,
        string? suiteCoveragePath,
        string? suiteRelatedContentPath,
        string? suiteNarrativePath,
        IReadOnlyList<WebApiDocsSuiteEntry> suiteEntries,
        string currentId)
    {
        if (node is null || suiteEntries is null || suiteEntries.Count <= 1)
            return;

        node["suiteTitle"] = suiteTitle;
        if (!string.IsNullOrWhiteSpace(suiteHomeUrl))
            node["suiteHomeUrl"] = suiteHomeUrl;
        if (!string.IsNullOrWhiteSpace(suiteHomeLabel))
            node["suiteHomeLabel"] = suiteHomeLabel;
        node["suiteCurrentId"] = currentId;
        var suiteSearchUrl = BuildRelativeApiArtifactUrl(apiOutputPath, suiteSearchPath);
        if (!string.IsNullOrWhiteSpace(suiteSearchUrl))
            node["suiteSearchUrl"] = suiteSearchUrl;
        var suiteXrefUrl = BuildRelativeApiArtifactUrl(apiOutputPath, suiteXrefMapPath);
        if (!string.IsNullOrWhiteSpace(suiteXrefUrl))
            node["suiteXrefMapUrl"] = suiteXrefUrl;
        var suiteCoverageUrl = BuildRelativeApiArtifactUrl(apiOutputPath, suiteCoveragePath);
        if (!string.IsNullOrWhiteSpace(suiteCoverageUrl))
            node["suiteCoverageUrl"] = suiteCoverageUrl;
        var suiteRelatedContentUrl = BuildRelativeApiArtifactUrl(apiOutputPath, suiteRelatedContentPath);
        if (!string.IsNullOrWhiteSpace(suiteRelatedContentUrl))
            node["suiteRelatedContentUrl"] = suiteRelatedContentUrl;
        var suiteNarrativeUrl = BuildRelativeApiArtifactUrl(apiOutputPath, suiteNarrativePath);
        if (!string.IsNullOrWhiteSpace(suiteNarrativeUrl))
            node["suiteNarrativeUrl"] = suiteNarrativeUrl;
        node["suiteEntries"] = WebPipelineRunner.BuildApiSuiteEntriesNode(suiteEntries);
    }

    private static void WriteProjectApiSuiteManifest(
        string suiteManifestPath,
        string? suiteTitle,
        string? suiteHomeUrl,
        string? suiteHomeLabel,
        IReadOnlyList<WebApiDocsSuiteEntry> suiteEntries,
        ProjectApiSuiteArtifacts? artifacts,
        string? landingPath,
        string? landingUrl)
    {
        if (string.IsNullOrWhiteSpace(suiteManifestPath) || suiteEntries is null || suiteEntries.Count <= 1)
            return;

        var directory = Path.GetDirectoryName(suiteManifestPath);
        if (!string.IsNullOrWhiteSpace(directory))
            Directory.CreateDirectory(directory);

        var manifest = new JsonObject
        {
            ["title"] = suiteTitle,
            ["homeUrl"] = suiteHomeUrl,
            ["homeLabel"] = suiteHomeLabel,
            ["landingPath"] = landingPath,
            ["landingUrl"] = landingUrl,
            ["entries"] = WebPipelineRunner.BuildApiSuiteEntriesNode(suiteEntries)
        };
        if (artifacts is not null)
        {
            manifest["artifacts"] = new JsonObject
            {
                ["searchPath"] = artifacts.SearchPath,
                ["xrefMapPath"] = artifacts.XrefMapPath,
                ["coveragePath"] = artifacts.CoveragePath,
                ["relatedContentPath"] = artifacts.RelatedContentPath,
                ["narrativePath"] = artifacts.NarrativePath
            };
        }
        File.WriteAllText(
            suiteManifestPath,
            JsonSerializer.Serialize(
                manifest,
                PowerForgeJson.Report));
    }

    private static WebApiDocsSuitePortalResult? WriteProjectApiSuitePortal(
        JsonElement step,
        string baseDir,
        string? suiteTitle,
        string? suiteHomeUrl,
        string? suiteHomeLabel,
        string suiteLandingUrl,
        string suiteLandingOutputPath,
        IReadOnlyList<WebApiDocsSuiteEntry> suiteEntries,
        string? cssHref,
        string? siteConfigPath,
        string? siteBaseUrl,
        string? suiteSearchPath,
        string? suiteXrefMapPath,
        string? suiteCoveragePath,
        string? suiteRelatedContentPath,
        string? suiteNarrativePath,
        WebConsoleLogger? logger)
    {
        if (suiteEntries is null || suiteEntries.Count <= 1 || string.IsNullOrWhiteSpace(suiteLandingUrl) || string.IsNullOrWhiteSpace(suiteLandingOutputPath))
            return null;

        var landingRoot = Path.GetFullPath(suiteLandingOutputPath);
        var suiteSearchUrl = BuildRelativeApiArtifactUrl(landingRoot, suiteSearchPath);
        var suiteXrefUrl = BuildRelativeApiArtifactUrl(landingRoot, suiteXrefMapPath);
        var suiteCoverageUrl = BuildRelativeApiArtifactUrl(landingRoot, suiteCoveragePath);
        var suiteRelatedContentUrl = BuildRelativeApiArtifactUrl(landingRoot, suiteRelatedContentPath);
        var suiteNarrativeUrl = BuildRelativeApiArtifactUrl(landingRoot, suiteNarrativePath);

        try
        {
            var headHtmlPath = ResolvePath(baseDir, GetString(step, "headHtml") ?? GetString(step, "head-html"));
            var headerHtmlPath = ResolvePath(baseDir, GetString(step, "headerHtml") ?? GetString(step, "header-html"));
            var footerHtmlPath = ResolvePath(baseDir, GetString(step, "footerHtml") ?? GetString(step, "footer-html"));
            if (!string.IsNullOrWhiteSpace(siteConfigPath))
                WebPipelineRunner.TryResolveApiSuiteFragmentsFromTheme(siteConfigPath, ref headHtmlPath, ref headerHtmlPath, ref footerHtmlPath);

            var options = new WebApiDocsOptions
            {
                OutputPath = landingRoot,
                Title = string.IsNullOrWhiteSpace(suiteTitle) ? "Project APIs" : suiteTitle,
                BaseUrl = suiteLandingUrl,
                CssHref = cssHref,
                CriticalCssPath = ResolvePath(baseDir, GetString(step, "criticalCssPath") ?? GetString(step, "critical-css-path") ?? GetString(step, "criticalCss") ?? GetString(step, "critical-css")),
                HeadHtmlPath = headHtmlPath,
                HeaderHtmlPath = headerHtmlPath,
                FooterHtmlPath = footerHtmlPath,
                TemplateRootPath = ResolvePath(baseDir, GetString(step, "templateRoot") ?? GetString(step, "template-root")),
                DocsScriptPath = ResolvePath(baseDir, GetString(step, "docsScript") ?? GetString(step, "docs-script")),
                NavJsonPath = siteConfigPath,
                SiteConfigPath = siteConfigPath,
                SiteBaseUrl = siteBaseUrl,
                NavContextPath = GetString(step, "navContextPath") ?? GetString(step, "nav-context-path") ?? "/",
                NavContextCollection = GetString(step, "navContextCollection") ?? GetString(step, "nav-context-collection"),
                NavContextLayout = GetString(step, "navContextLayout") ?? GetString(step, "nav-context-layout"),
                NavContextProject = null,
                NavSurfaceName = ResolveProjectApiNavSurfaceName(
                    GetString(step, "language") ?? GetString(step, "lang") ?? GetString(step, "languageCode") ?? GetString(step, "language-code"),
                    GetString(step, "navSurface") ?? GetString(step, "nav-surface") ?? GetString(step, "navSurfaceName") ?? GetString(step, "nav-surface-name")),
                SiteName = GetString(step, "siteName") ?? GetString(step, "site-name"),
                BodyClass = GetString(step, "bodyClass") ?? GetString(step, "body-class"),
                ApiSuiteTitle = suiteTitle,
                ApiSuiteHomeUrl = suiteHomeUrl,
                ApiSuiteHomeLabel = suiteHomeLabel,
                ApiSuiteSearchUrl = suiteSearchUrl,
                ApiSuiteXrefMapUrl = suiteXrefUrl,
                ApiSuiteCoverageUrl = suiteCoverageUrl,
                ApiSuiteRelatedContentUrl = suiteRelatedContentUrl,
                ApiSuiteNarrativeUrl = suiteNarrativeUrl
            };
            options.ApiSuiteEntries.AddRange(suiteEntries);

            var result = WebApiDocsGenerator.GenerateSuitePortal(options);
            foreach (var warning in result.Warnings)
                logger?.Warn($"project-apidocs: {warning}");
            return result;
        }
        catch (Exception ex)
        {
            logger?.Warn($"project-apidocs: suite landing generation failed ({ex.GetType().Name}: {ex.Message})");
            return null;
        }
    }

    private static ProjectApiSuiteArtifacts? WriteProjectApiSuiteArtifacts(
        IReadOnlyList<ProjectApiDocsPreparedInput> preparedInputs,
        string? suiteTitle,
        string? suiteHomeUrl,
        string? suiteHomeLabel,
        IReadOnlyList<WebApiDocsSuiteEntry> suiteEntries,
        IReadOnlyList<string> suiteNarrativeManifestPaths,
        string suiteManifestPath,
        string? suiteSearchPath,
        string? suiteXrefMapPath,
        string? suiteCoveragePath,
        string? suiteRelatedContentPath,
        string? suiteNarrativePath,
        WebConsoleLogger? logger)
    {
        if (preparedInputs is null || preparedInputs.Count == 0 || suiteEntries is null || suiteEntries.Count <= 1)
            return null;

        var artifacts = new ProjectApiSuiteArtifacts();

        if (!string.IsNullOrWhiteSpace(suiteSearchPath))
        {
            artifacts.SearchOutputPath = WriteProjectApiSuiteSearch(preparedInputs, suiteTitle, suiteHomeUrl, suiteHomeLabel, suiteEntries, suiteSearchPath, logger);
            artifacts.SearchPath = artifacts.SearchOutputPath;
        }

        if (!string.IsNullOrWhiteSpace(suiteXrefMapPath))
        {
            artifacts.XrefMapOutputPath = WriteProjectApiSuiteXref(preparedInputs, suiteXrefMapPath, logger);
            artifacts.XrefMapPath = artifacts.XrefMapOutputPath;
        }

        if (!string.IsNullOrWhiteSpace(suiteCoveragePath))
        {
            artifacts.CoverageOutputPath = WriteProjectApiSuiteCoverage(preparedInputs, suiteTitle, suiteHomeUrl, suiteHomeLabel, suiteEntries, suiteCoveragePath, logger);
            artifacts.CoveragePath = artifacts.CoverageOutputPath;
        }

        if (!string.IsNullOrWhiteSpace(suiteRelatedContentPath))
        {
            artifacts.RelatedContentOutputPath = WriteProjectApiSuiteRelatedContent(preparedInputs, suiteTitle, suiteHomeUrl, suiteHomeLabel, suiteEntries, suiteRelatedContentPath, logger);
            artifacts.RelatedContentPath = artifacts.RelatedContentOutputPath;
        }

        if (!string.IsNullOrWhiteSpace(suiteNarrativePath))
        {
            artifacts.NarrativeOutputPath = WriteProjectApiSuiteNarrative(suiteNarrativeManifestPaths, suiteTitle, suiteHomeUrl, suiteHomeLabel, suiteEntries, suiteNarrativePath, logger);
            artifacts.NarrativePath = artifacts.NarrativeOutputPath;
        }

        artifacts.SearchPath = BuildSuiteArtifactRelativePath(suiteManifestPath, artifacts.SearchPath);
        artifacts.XrefMapPath = BuildSuiteArtifactRelativePath(suiteManifestPath, artifacts.XrefMapPath);
        artifacts.CoveragePath = BuildSuiteArtifactRelativePath(suiteManifestPath, artifacts.CoveragePath);
        artifacts.RelatedContentPath = BuildSuiteArtifactRelativePath(suiteManifestPath, artifacts.RelatedContentPath);
        artifacts.NarrativePath = BuildSuiteArtifactRelativePath(suiteManifestPath, artifacts.NarrativePath);

        if (string.IsNullOrWhiteSpace(artifacts.SearchPath) &&
            string.IsNullOrWhiteSpace(artifacts.XrefMapPath) &&
            string.IsNullOrWhiteSpace(artifacts.CoveragePath) &&
            string.IsNullOrWhiteSpace(artifacts.RelatedContentPath) &&
            string.IsNullOrWhiteSpace(artifacts.NarrativePath))
        {
            return null;
        }

        return artifacts;
    }
}
