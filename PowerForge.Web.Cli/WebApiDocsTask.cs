using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using PowerForge;
using PowerForge.Web;
using static PowerForge.Web.Cli.WebPipelineStepArgs;

namespace PowerForge.Web.Cli;

internal static partial class WebApiDocsTask
{
    internal static void ExecuteApiDocs(
        JsonElement step,
        string label,
        string baseDir,
        bool fast,
        string effectiveMode,
        WebConsoleLogger? logger,
        WebPipelineStepResult stepResult)
    {
        var batchInputs = GetArrayOfObjects(step, "inputs") ?? GetArrayOfObjects(step, "entries");
        if (batchInputs is { Length: > 0 })
        {
            ExecuteApiDocsBatch(step, batchInputs, label, baseDir, fast, effectiveMode, logger, stepResult);
            return;
        }

        string? injectedCriticalCssHtml = null;
        PrismSpec? prismSpec = null;
        string? assetPolicyMode = null;

        var typeText = GetString(step, "type");
        var xml = ResolvePath(baseDir, GetString(step, "xml"));
        var xmls = (GetArrayOfStrings(step, "xmls") ?? GetArrayOfStrings(step, "xmlPaths") ?? Array.Empty<string>())
            .Select(path => ResolvePath(baseDir, path))
            .Where(static path => !string.IsNullOrWhiteSpace(path))
            .Cast<string>()
            .ToArray();
        var help = ResolvePath(baseDir, GetString(step, "help") ?? GetString(step, "helpPath") ?? GetString(step, "help-path"));
        var outPath = ResolvePath(baseDir, GetString(step, "out") ?? GetString(step, "output"));
        var assembly = ResolvePath(baseDir, GetString(step, "assembly"));
        var assemblies = (GetArrayOfStrings(step, "assemblies") ?? GetArrayOfStrings(step, "assemblyPaths") ?? Array.Empty<string>())
            .Select(path => ResolvePath(baseDir, path))
            .Where(static path => !string.IsNullOrWhiteSpace(path))
            .Cast<string>()
            .ToArray();
        var title = GetString(step, "title");
        var baseUrl = GetString(step, "baseUrl") ?? GetString(step, "base-url") ?? "/api";
        var languageCode = GetString(step, "language") ?? GetString(step, "languageCode") ?? GetString(step, "language-code");
        var format = GetString(step, "format");
        var css = GetString(step, "css") ?? GetString(step, "cssHref") ?? GetString(step, "css-href");
        var criticalCssPath = ResolvePath(baseDir, GetString(step, "criticalCssPath") ?? GetString(step, "critical-css-path") ?? GetString(step, "criticalCss") ?? GetString(step, "critical-css"));
        var injectCriticalCss = GetBool(step, "injectCriticalCss") ?? GetBool(step, "inject-critical-css") ?? false;
        var head = ResolvePath(baseDir, GetString(step, "headHtml") ?? GetString(step, "head-html"));
        var header = ResolvePath(baseDir, GetString(step, "headerHtml") ?? GetString(step, "header-html"));
        var footer = ResolvePath(baseDir, GetString(step, "footerHtml") ?? GetString(step, "footer-html"));
        var template = GetString(step, "template");
        var templateRoot = ResolvePath(baseDir, GetString(step, "templateRoot") ?? GetString(step, "template-root"));
        var indexTemplate = ResolvePath(baseDir, GetString(step, "templateIndex") ?? GetString(step, "template-index"));
        var typeTemplate = ResolvePath(baseDir, GetString(step, "templateType") ?? GetString(step, "template-type"));
        var docsIndexTemplate = ResolvePath(baseDir, GetString(step, "templateDocsIndex") ?? GetString(step, "template-docs-index"));
        var docsTypeTemplate = ResolvePath(baseDir, GetString(step, "templateDocsType") ?? GetString(step, "template-docs-type"));
        var docsScript = ResolvePath(baseDir, GetString(step, "docsScript") ?? GetString(step, "docs-script"));
        var searchScript = ResolvePath(baseDir, GetString(step, "searchScript") ?? GetString(step, "search-script"));
        var docsHome = GetString(step, "docsHome") ?? GetString(step, "docsHomeUrl") ??
                       GetString(step, "docs-home") ?? GetString(step, "docs-home-url");
        var suiteTitle = GetApiSuiteString(step, "suiteTitle", "suite-title");
        var suiteCurrentId = GetApiSuiteString(step, "suiteCurrentId", "suite-current-id");
        var suiteHomeUrl = GetApiSuiteString(step, "suiteHomeUrl", "suite-home-url");
        var suiteHomeLabel = GetApiSuiteString(step, "suiteHomeLabel", "suite-home-label");
        var suiteSearchUrl = GetApiSuiteString(step, "suiteSearchUrl", "suite-search-url");
        var suiteXrefMapUrl = GetApiSuiteString(step, "suiteXrefMapUrl", "suite-xref-map-url");
        var suiteCoverageUrl = GetApiSuiteString(step, "suiteCoverageUrl", "suite-coverage-url");
        var suiteRelatedContentUrl = GetApiSuiteString(step, "suiteRelatedContentUrl", "suite-related-content-url");
        var suiteNarrativeUrl = GetApiSuiteString(step, "suiteNarrativeUrl", "suite-narrative-url");
        var suiteEntries = GetApiSuiteEntries(step);
        var sidebar = GetString(step, "sidebar") ?? GetString(step, "sidebarPosition") ?? GetString(step, "sidebar-position");
        var bodyClass = GetString(step, "bodyClass") ?? GetString(step, "body-class");
        var legacyAliasMode = GetString(step, "legacyAliasMode") ?? GetString(step, "legacy-alias-mode") ??
                              GetString(step, "legacyFlatAliasMode") ?? GetString(step, "legacy-flat-alias-mode");
        var displayNameMode = GetString(step, "displayNameMode") ?? GetString(step, "display-name-mode");
        var sourceRoot = ResolvePath(baseDir, GetString(step, "sourceRoot") ?? GetString(step, "source-root"));
        var sourcePathPrefix = GetString(step, "sourcePathPrefix") ?? GetString(step, "source-path-prefix");
        var sourceUrl = GetString(step, "sourceUrl") ?? GetString(step, "source-url") ??
                        GetString(step, "sourcePattern") ?? GetString(step, "source-pattern");
        var coverageReportPath = ResolvePath(baseDir, GetString(step, "coverageReport") ?? GetString(step, "coverage-report") ?? GetString(step, "coverageReportPath") ?? GetString(step, "coverage-report-path"));
        var generateCoverageReport = GetBool(step, "generateCoverageReport") ?? GetBool(step, "generate-coverage-report") ?? true;
        var xrefMapPath = ResolvePath(baseDir, GetString(step, "xrefMap") ?? GetString(step, "xref-map") ?? GetString(step, "xrefMapPath") ?? GetString(step, "xref-map-path"));
        var generateXrefMap = GetBool(step, "generateXrefMap") ?? GetBool(step, "generate-xref-map") ?? true;
        var generateMemberXrefs = GetBool(step, "generateMemberXrefs") ?? GetBool(step, "generate-member-xrefs") ?? true;
        var memberXrefKindsText = GetString(step, "memberXrefKinds") ?? GetString(step, "member-xref-kinds");
        var memberXrefKindsArray = GetArrayOfStrings(step, "memberXrefKinds") ?? GetArrayOfStrings(step, "member-xref-kinds");
        var memberXrefMaxPerType = GetInt(step, "memberXrefMaxPerType") ?? GetInt(step, "member-xref-max-per-type") ?? 0;
        var powerShellExamplesPath = ResolvePath(baseDir, GetString(step, "psExamplesPath") ?? GetString(step, "ps-examples-path") ?? GetString(step, "powerShellExamplesPath") ?? GetString(step, "powershell-examples-path"));
        var relatedContentManifest = GetString(step, "relatedContentManifest") ?? GetString(step, "related-content-manifest") ??
                                     GetString(step, "exampleManifest") ?? GetString(step, "example-manifest");
        var relatedContentManifestArray = GetArrayOfStrings(step, "relatedContentManifests") ?? GetArrayOfStrings(step, "related-content-manifests") ??
                                          GetArrayOfStrings(step, "exampleManifests") ?? GetArrayOfStrings(step, "example-manifests");
        var generatePowerShellFallbackExamples = GetBool(step, "generatePowerShellFallbackExamples") ?? GetBool(step, "generate-powershell-fallback-examples") ?? true;
        var powerShellFallbackExampleLimit = GetInt(step, "powerShellFallbackExampleLimit") ?? GetInt(step, "powershell-fallback-example-limit") ?? 2;
        var validatePowerShellExamples = GetBool(step, "validatePowerShellExamples") ?? GetBool(step, "validate-powershell-examples") ?? false;
        var powerShellExampleValidationReportPath = ResolvePath(baseDir, GetString(step, "powerShellExampleValidationReport") ?? GetString(step, "powershell-example-validation-report") ?? GetString(step, "powerShellExampleValidationReportPath") ?? GetString(step, "powershell-example-validation-report-path"));
        var powerShellExampleValidationTimeoutSeconds = GetInt(step, "powerShellExampleValidationTimeoutSeconds") ?? GetInt(step, "powershell-example-validation-timeout-seconds") ?? 60;
        var failOnPowerShellExampleValidation = GetBool(step, "failOnPowerShellExampleValidation") ?? GetBool(step, "fail-on-powershell-example-validation") ?? false;
        var executePowerShellExamples = GetBool(step, "executePowerShellExamples") ?? GetBool(step, "execute-powershell-examples") ?? false;
        var powerShellExampleExecutionTimeoutSeconds = GetInt(step, "powerShellExampleExecutionTimeoutSeconds") ?? GetInt(step, "powershell-example-execution-timeout-seconds") ?? 60;
        var failOnPowerShellExampleExecution = GetBool(step, "failOnPowerShellExampleExecution") ?? GetBool(step, "fail-on-powershell-example-execution") ?? false;
        if (failOnPowerShellExampleValidation)
            validatePowerShellExamples = true;
        if (executePowerShellExamples || failOnPowerShellExampleExecution)
            executePowerShellExamples = true;
        if (executePowerShellExamples)
            validatePowerShellExamples = true;
        var generateGitFreshness = GetBool(step, "generateGitFreshness") ?? GetBool(step, "generate-git-freshness") ?? false;
        var gitFreshnessNewDays = GetInt(step, "gitFreshnessNewDays") ?? GetInt(step, "git-freshness-new-days") ?? 14;
        var gitFreshnessUpdatedDays = GetInt(step, "gitFreshnessUpdatedDays") ?? GetInt(step, "git-freshness-updated-days") ?? 90;
        var sourceUrlMappings = GetApiDocsSourceUrlMappings(
            step,
            "sourceUrlMappings",
            "source-url-mappings",
            "sourceMappings",
            "source-mappings");
        var powerShellManifestPath = ResolvePath(baseDir, GetString(step, "psManifestPath") ?? GetString(step, "ps-manifest-path") ?? GetString(step, "powerShellManifestPath") ?? GetString(step, "powershell-manifest-path"));
        var powerShellCommandMetadataPath = ResolvePath(baseDir, GetString(step, "psCommandMetadataPath") ?? GetString(step, "ps-command-metadata-path") ?? GetString(step, "powerShellCommandMetadataPath") ?? GetString(step, "powershell-command-metadata-path"));
        var includeUndocumented = GetBool(step, "includeUndocumented") ?? GetBool(step, "include-undocumented") ?? true;
        var nav = ResolvePath(baseDir, GetString(step, "nav") ?? GetString(step, "navJson") ?? GetString(step, "nav-json"));
        var navContextPath = GetString(step, "navContextPath") ?? GetString(step, "nav-context-path") ??
                             GetString(step, "navContextRoute") ?? GetString(step, "nav-context-route");
        var navContextCollection = GetString(step, "navContextCollection") ?? GetString(step, "nav-context-collection");
        var navContextLayout = GetString(step, "navContextLayout") ?? GetString(step, "nav-context-layout");
        var navContextProject = GetString(step, "navContextProject") ?? GetString(step, "nav-context-project");
        var navSurfaceName = GetString(step, "navSurface") ?? GetString(step, "nav-surface") ??
                             GetString(step, "navSurfaceName") ?? GetString(step, "nav-surface-name");
        var includeNamespaces = GetString(step, "includeNamespace") ?? GetString(step, "include-namespace");
        var excludeNamespaces = GetString(step, "excludeNamespace") ?? GetString(step, "exclude-namespace");
        var includeTypes = GetString(step, "includeType") ?? GetString(step, "include-type");
        var excludeTypes = GetString(step, "excludeType") ?? GetString(step, "exclude-type");
        var quickStartTypes = GetString(step, "quickStartTypes") ?? GetString(step, "quickstartTypes") ??
                              GetString(step, "quick-start-types") ?? GetString(step, "quickstart-types");
        var siteName = GetString(step, "siteName") ?? GetString(step, "site-name");
        var socialImage = GetString(step, "socialImage") ?? GetString(step, "social-image");
        var socialImageWidth = GetInt(step, "socialImageWidth") ?? GetInt(step, "social-image-width");
        var socialImageHeight = GetInt(step, "socialImageHeight") ?? GetInt(step, "social-image-height");
        var socialTwitterCard = GetString(step, "socialTwitterCard") ?? GetString(step, "social-twitter-card");
        var socialTwitterSite = GetString(step, "socialTwitterSite") ?? GetString(step, "social-twitter-site");
        var socialTwitterCreator = GetString(step, "socialTwitterCreator") ?? GetString(step, "social-twitter-creator");
        var socialAutoGenerate = GetBool(step, "socialAutoGenerate") ?? GetBool(step, "social-auto-generate");
        var socialCardPath = GetString(step, "socialCardPath") ?? GetString(step, "social-card-path");
        var socialCardWidth = GetInt(step, "socialCardWidth") ?? GetInt(step, "social-card-width");
        var socialCardHeight = GetInt(step, "socialCardHeight") ?? GetInt(step, "social-card-height");
        var siteBaseUrl = GetString(step, "siteBaseUrl") ?? GetString(step, "site-base-url");
        var brandUrl = GetString(step, "brandUrl") ?? GetString(step, "brand-url");
        var brandIcon = GetString(step, "brandIcon") ?? GetString(step, "brand-icon");
        var suppressWarnings = GetArrayOfStrings(step, "suppressWarnings");
        var isDev = string.Equals(effectiveMode, "dev", StringComparison.OrdinalIgnoreCase) || fast;
        var ciStrictDefaults = WebPipelineRunner.UseCiStrictDefaults(effectiveMode, fast);
        var failOnWarnings = GetBool(step, "failOnWarnings") ?? ciStrictDefaults;
        var warningPreviewCount = GetInt(step, "warningPreviewCount") ?? GetInt(step, "warning-preview") ?? (isDev ? 2 : 5);
        var coveragePreviewCount = GetInt(step, "coveragePreviewCount") ?? GetInt(step, "coverage-preview") ?? (isDev ? 2 : 5);
        var coverageThresholds = GetApiDocsCoverageThresholds(step);
        var failOnCoverage = GetBool(step, "failOnCoverage") ?? GetBool(step, "fail-on-coverage") ?? (coverageThresholds.Count > 0);

        var apiType = ApiDocsType.CSharp;
        if (!string.IsNullOrWhiteSpace(typeText) &&
            Enum.TryParse<ApiDocsType>(typeText, true, out var parsedType))
            apiType = parsedType;

        if (string.IsNullOrWhiteSpace(outPath))
            throw new InvalidOperationException("apidocs requires out.");
        if (apiType == ApiDocsType.CSharp && string.IsNullOrWhiteSpace(xml) && xmls.Length == 0)
            throw new InvalidOperationException("apidocs requires xml or xmls for CSharp.");
        if (apiType == ApiDocsType.PowerShell && string.IsNullOrWhiteSpace(help))
            throw new InvalidOperationException("apidocs requires help for PowerShell.");

        string? configPath = null;
        try
        {
            try
            {
                legacyAliasMode = WebCliHelpers.NormalizeApiDocsLegacyAliasMode(legacyAliasMode);
            }
            catch (ArgumentException ex)
            {
                throw new InvalidOperationException($"{label}: {ex.Message}", ex);
            }

            var preflightWarnings = ValidateApiDocsPreflight(
                apiType,
                sourceRoot,
                sourceUrl,
                sourceUrlMappings,
                nav,
                navSurfaceName,
                navContextPath,
                powerShellExamplesPath,
                ResolveRelatedContentManifestPaths(baseDir, relatedContentManifest, relatedContentManifestArray));
            var filteredPreflightWarnings = suppressWarnings is { Length: > 0 }
                ? WebVerifyPolicy.FilterWarnings(preflightWarnings, suppressWarnings)
                : preflightWarnings;
            if (filteredPreflightWarnings.Length > 0)
            {
                logger?.Warn($"{label}: apidocs preflight warnings: {filteredPreflightWarnings.Length}");

                var previewLimit = Math.Clamp(warningPreviewCount, 0, 20);
                if (previewLimit > 0)
                {
                    foreach (var warning in filteredPreflightWarnings.Where(static w => !string.IsNullOrWhiteSpace(w)).Take(previewLimit))
                    {
                        logger?.Warn($"{label}: {warning}");
                    }

                    var remaining = filteredPreflightWarnings.Length - previewLimit;
                    if (remaining > 0)
                        logger?.Warn($"{label}: (+{remaining} more warnings)");
                }

                if (failOnWarnings)
                {
                    var headline = filteredPreflightWarnings.FirstOrDefault(static w => !string.IsNullOrWhiteSpace(w))
                                   ?? "API docs preflight warnings encountered.";
                    throw new InvalidOperationException(headline);
                }
            }

            // Best-practice default: when pipeline runs at a website repo root, assume ./site.json
            // unless the step overrides it explicitly. This prevents "API reference has no navigation"
            // and theme drift when agents forget to wire config/nav.
            configPath = ResolvePath(baseDir, GetString(step, "config"));
            if (string.IsNullOrWhiteSpace(configPath))
            {
                var defaultSiteConfig = Path.Combine(baseDir, "site.json");
                if (File.Exists(defaultSiteConfig))
                    configPath = defaultSiteConfig;
            }

            // If the user configured header/footer paths but they don't exist, treat them as unset so
            // we can fall back to theme fragments (or embedded fragments) deterministically.
            if (!string.IsNullOrWhiteSpace(head) && !File.Exists(Path.GetFullPath(head)))
            {
                logger?.Warn($"{label}: apidocs headHtml not found: {head}");
                head = null;
            }
            if (!string.IsNullOrWhiteSpace(header) && !File.Exists(Path.GetFullPath(header)))
            {
                logger?.Warn($"{label}: apidocs headerHtml not found: {header}");
                header = null;
            }
            if (!string.IsNullOrWhiteSpace(footer) && !File.Exists(Path.GetFullPath(footer)))
            {
                logger?.Warn($"{label}: apidocs footerHtml not found: {footer}");
                footer = null;
            }

            if (!string.IsNullOrWhiteSpace(configPath))
            {
                if (string.IsNullOrWhiteSpace(nav))
                {
                    // Prefer site-nav.json when the repo provides it (static/data). This supports navigation profiles
                    // and avoids "API reference has no navigation" drift across sites.
                    try
                    {
                        var (spec, specPath) = WebSiteSpecLoader.LoadWithPath(configPath, WebCliJson.Options);
                        var plan = WebSitePlanner.Plan(spec, specPath, WebCliJson.Options);
                        var dataRoot = string.IsNullOrWhiteSpace(spec.DataRoot) ? "data" : spec.DataRoot;
                        var relativeRoot = Path.IsPathRooted(dataRoot) ? "data" : dataRoot.TrimStart('/', '\\');
                        var staticNavPath = Path.Combine(plan.RootPath, "static", relativeRoot, "site-nav.json");
                        nav = File.Exists(staticNavPath) ? staticNavPath : configPath;
                    }
                    catch
                    {
                        nav = configPath;
                    }
                }

                WebPipelineRunner.TryResolveApiFragmentsFromTheme(configPath, ref head, ref header, ref footer);

                if (injectCriticalCss)
                {
                    try
                    {
                        var (spec, specPath) = WebSiteSpecLoader.LoadWithPath(configPath, WebCliJson.Options);
                        var plan = WebSitePlanner.Plan(spec, specPath, WebCliJson.Options);
                        injectedCriticalCssHtml = RenderCriticalCssHtml(spec.AssetRegistry, plan.RootPath);
                        if (!string.IsNullOrWhiteSpace(injectedCriticalCssHtml))
                            criticalCssPath = null; // avoid accidental double-injection if both are set
                    }
                    catch
                    {
                        // Best-effort: critical CSS injection is optional.
                    }
                }

                try
                {
                    var (spec, _) = WebSiteSpecLoader.LoadWithPath(configPath, WebCliJson.Options);
                    prismSpec = spec.Prism;
                    assetPolicyMode = spec.AssetPolicy?.Mode;
                    siteName ??= spec.Social?.SiteName ?? spec.Name;
                    socialImage ??= spec.Social?.Image;
                    socialImageWidth ??= spec.Social?.ImageWidth;
                    socialImageHeight ??= spec.Social?.ImageHeight;
                    socialTwitterCard ??= spec.Social?.TwitterCard;
                    socialTwitterSite ??= spec.Social?.TwitterSite;
                    socialTwitterCreator ??= spec.Social?.TwitterCreator;
                    socialAutoGenerate ??= spec.Social?.AutoGenerateCards;
                    var generatedCardsPath = spec.Social?.GeneratedCardsPath;
                    socialCardPath ??= string.IsNullOrWhiteSpace(generatedCardsPath)
                        ? null
                        : generatedCardsPath.TrimEnd('/') + "/api";
                    socialCardWidth ??= spec.Social?.GeneratedCardWidth;
                    socialCardHeight ??= spec.Social?.GeneratedCardHeight;
                    siteBaseUrl ??= spec.BaseUrl;
                }
                catch
                {
                    // Best-effort: API docs can still fall back to default Prism CDN settings.
                }
            }

            var options = new WebApiDocsOptions
            {
                PackageId = GetString(step, "packageId"),
                Type = apiType,
                XmlPath = xml ?? string.Empty,
                XmlPaths = xmls,
                HelpPath = help,
                PowerShellModuleManifestPath = powerShellManifestPath,
                PowerShellCommandMetadataPath = powerShellCommandMetadataPath,
                AssemblyPath = assembly,
                AssemblyPaths = assemblies,
                OutputPath = outPath,
                Title = string.IsNullOrWhiteSpace(title) ? "API Reference" : title,
                IndexLead = GetString(step, "indexLead") ?? GetString(step, "index-lead"),
                IndexDescription = GetString(step, "indexDescription") ?? GetString(step, "index-description"),
                SectionLabel = GetString(step, "sectionLabel") ?? GetString(step, "section-label"),
                PowerShellModuleName = GetString(step, "moduleName") ?? GetString(step, "module-name"),
                BaseUrl = baseUrl,
                SiteBaseUrl = siteBaseUrl,
                LanguageCode = languageCode,
                Format = format,
                CssHref = css,
                CriticalCssHtml = injectedCriticalCssHtml,
                CriticalCssPath = criticalCssPath,
                HeadHtmlPath = head,
                HeaderHtmlPath = header,
                FooterHtmlPath = footer,
                Template = template,
                TemplateRootPath = templateRoot,
                IndexTemplatePath = indexTemplate,
                TypeTemplatePath = typeTemplate,
                DocsIndexTemplatePath = docsIndexTemplate,
                DocsTypeTemplatePath = docsTypeTemplate,
                DocsScriptPath = docsScript,
                SearchScriptPath = searchScript,
                DocsHomeUrl = docsHome,
                ApiSuiteTitle = suiteTitle,
                ApiSuiteCurrentId = suiteCurrentId,
                ApiSuiteHomeUrl = suiteHomeUrl,
                ApiSuiteHomeLabel = suiteHomeLabel,
                ApiSuiteSearchUrl = suiteSearchUrl,
                ApiSuiteXrefMapUrl = suiteXrefMapUrl,
                ApiSuiteCoverageUrl = suiteCoverageUrl,
                ApiSuiteRelatedContentUrl = suiteRelatedContentUrl,
                ApiSuiteNarrativeUrl = suiteNarrativeUrl,
                SidebarPosition = sidebar,
                BodyClass = bodyClass,
                LegacyAliasMode = legacyAliasMode,
                InjectPrismAssets = GetBool(step, "injectPrism") ?? GetBool(step, "inject-prism") ?? true,
                Prism = prismSpec,
                AssetPolicyMode = assetPolicyMode,
                DisplayNameMode = displayNameMode,
                SourceRootPath = sourceRoot,
                SourcePathPrefix = sourcePathPrefix,
                SourceUrlPattern = sourceUrl,
                GenerateCoverageReport = generateCoverageReport,
                CoverageReportPath = coverageReportPath,
                SourceMemberCoverageScope = GetString(step, "sourceMemberCoverageScope") ?? GetString(step, "source-member-coverage-scope") ?? "all",
                GenerateXrefMap = generateXrefMap,
                GenerateMemberXrefs = generateMemberXrefs,
                MemberXrefMaxPerType = memberXrefMaxPerType <= 0 ? 0 : memberXrefMaxPerType,
                XrefMapPath = xrefMapPath,
                GeneratePowerShellFallbackExamples = generatePowerShellFallbackExamples,
                ShowExampleOrigins = GetBool(step, "showExampleOrigins") ?? GetBool(step, "show-example-origins") ?? false,
                PowerShellExamplesPath = powerShellExamplesPath,
                PowerShellFallbackExampleLimitPerCommand = powerShellFallbackExampleLimit > 0 ? powerShellFallbackExampleLimit : 2,
                GenerateGitFreshness = generateGitFreshness,
                GitFreshnessNewDays = gitFreshnessNewDays,
                GitFreshnessUpdatedDays = gitFreshnessUpdatedDays,
                IncludeUndocumentedTypes = includeUndocumented,
                NavJsonPath = nav,
                SiteConfigPath = configPath,
                // Default to root context for profile selection to avoid accidental "API header has different nav"
                // when sites define /api profiles that override menus. Sites that want /api-specific menus can set navContextPath explicitly.
                NavContextPath = navContextPath,
                NavContextCollection = navContextCollection,
                NavContextLayout = navContextLayout,
                NavContextProject = navContextProject,
                NavSurfaceName = navSurfaceName,
                SiteName = siteName,
                SocialImage = socialImage,
                SocialImageWidth = socialImageWidth,
                SocialImageHeight = socialImageHeight,
                SocialTwitterCard = socialTwitterCard,
                SocialTwitterSite = socialTwitterSite,
                SocialTwitterCreator = socialTwitterCreator,
                AutoGenerateSocialCards = socialAutoGenerate ?? false,
                SocialCardPath = socialCardPath,
                SocialCardWidth = socialCardWidth ?? 1200,
                SocialCardHeight = socialCardHeight ?? 630,
                SocialCardTheme = GetString(step, "socialCardTheme"),
                SocialCardTitle = GetString(step, "socialCardTitle"),
                SocialCardsRequired = GetBool(step, "socialCardsRequired") ?? false,
                BrandUrl = brandUrl,
                BrandIcon = brandIcon
            };
        if (suiteEntries.Length > 0)
            options.ApiSuiteEntries.AddRange(suiteEntries);
        foreach (var relatedContentManifestPath in ResolveRelatedContentManifestPaths(baseDir, relatedContentManifest, relatedContentManifestArray))
            options.RelatedContentManifestPaths.Add(relatedContentManifestPath);
        if (TryGetObject(step, "templateTokens", out var templateTokens) ||
            TryGetObject(step, "template-tokens", out templateTokens))
        {
            foreach (var property in templateTokens.EnumerateObject())
            {
                var value = property.Value.ValueKind switch
                {
                    JsonValueKind.Null => null,
                    JsonValueKind.String => property.Value.GetString(),
                    JsonValueKind.True => "true",
                    JsonValueKind.False => "false",
                    _ => property.Value.ToString()
                };

                if (string.IsNullOrWhiteSpace(property.Name))
                    continue;

                options.TemplateTokens[property.Name] = value;
            }
        }
        if (sourceUrlMappings.Length > 0)
            options.SourceUrlMappings.AddRange(sourceUrlMappings);

        var includeList = CliPatternHelper.SplitPatterns(includeNamespaces);
        var excludeList = CliPatternHelper.SplitPatterns(excludeNamespaces);
        var includeTypeList = CliPatternHelper.SplitPatterns(includeTypes);
        var excludeTypeList = CliPatternHelper.SplitPatterns(excludeTypes);
        if (includeList.Length > 0)
            options.IncludeNamespacePrefixes.AddRange(includeList);
        if (excludeList.Length > 0)
            options.ExcludeNamespacePrefixes.AddRange(excludeList);
        if (includeTypeList.Length > 0)
            options.IncludeTypeNames.AddRange(includeTypeList);
        if (excludeTypeList.Length > 0)
            options.ExcludeTypeNames.AddRange(excludeTypeList);
        var quickStartTypeList = CliPatternHelper.SplitPatterns(quickStartTypes);
        if (quickStartTypeList.Length > 0)
            options.QuickStartTypeNames.AddRange(quickStartTypeList);
        var memberXrefKindList = new List<string>();
        if (!string.IsNullOrWhiteSpace(memberXrefKindsText))
            memberXrefKindList.AddRange(CliPatternHelper.SplitPatterns(memberXrefKindsText));
        if (memberXrefKindsArray is { Length: > 0 })
        {
            foreach (var entry in memberXrefKindsArray)
            {
                if (string.IsNullOrWhiteSpace(entry))
                    continue;
                memberXrefKindList.AddRange(CliPatternHelper.SplitPatterns(entry));
            }
        }
        if (memberXrefKindList.Count > 0)
            options.MemberXrefKinds.AddRange(memberXrefKindList);

        WebApiDocsPowerShellExampleValidationResult? powerShellExampleValidation = null;
        string? powerShellExampleValidationPath = null;
        if (apiType == ApiDocsType.PowerShell && validatePowerShellExamples)
        {
            powerShellExampleValidation = WebApiDocsGenerator.ValidatePowerShellExamples(new WebApiDocsPowerShellExampleValidationOptions
            {
                HelpPath = help ?? string.Empty,
                PowerShellModuleManifestPath = powerShellManifestPath,
                PowerShellExamplesPath = powerShellExamplesPath,
                TimeoutSeconds = powerShellExampleValidationTimeoutSeconds,
                ExecuteMatchedExamples = executePowerShellExamples,
                ExecutionTimeoutSeconds = powerShellExampleExecutionTimeoutSeconds
            });
            powerShellExampleValidationPath = WebApiDocsGenerator.WritePowerShellExampleValidationReport(
                outPath!,
                powerShellExampleValidationReportPath,
                powerShellExampleValidation,
                new WebApiDocsPowerShellExampleValidationOptions
                {
                    HelpPath = help ?? string.Empty,
                    PowerShellModuleManifestPath = powerShellManifestPath,
                    PowerShellExamplesPath = powerShellExamplesPath,
                    TimeoutSeconds = powerShellExampleValidationTimeoutSeconds,
                    PreferPwsh = true,
                    ExecuteMatchedExamples = executePowerShellExamples,
                    ExecutionTimeoutSeconds = powerShellExampleExecutionTimeoutSeconds
                });
            options.PowerShellExampleValidationResult = powerShellExampleValidation;
        }

        var res = WebApiDocsGenerator.Generate(options);
        if (!string.IsNullOrWhiteSpace(powerShellExampleValidationPath))
            res.PowerShellExampleValidationPath = powerShellExampleValidationPath;

        if (apiType == ApiDocsType.PowerShell && validatePowerShellExamples && powerShellExampleValidation is not null)
        {
            if (failOnPowerShellExampleValidation &&
                (!powerShellExampleValidation.ValidationSucceeded || powerShellExampleValidation.InvalidSyntaxFileCount > 0))
            {
                var reason = !powerShellExampleValidation.ValidationSucceeded
                    ? "PowerShell example validation did not complete successfully."
                    : $"PowerShell example validation found {powerShellExampleValidation.InvalidSyntaxFileCount} invalid script(s).";
                throw new InvalidOperationException($"{reason} Report: {powerShellExampleValidationPath}");
            }
            if (failOnPowerShellExampleExecution &&
                (!powerShellExampleValidation.ExecutionCompleted || powerShellExampleValidation.FailedExecutionFileCount > 0))
            {
                var reason = !powerShellExampleValidation.ExecutionCompleted
                    ? "PowerShell example execution did not complete successfully."
                    : $"PowerShell example execution failed for {powerShellExampleValidation.FailedExecutionFileCount} script(s).";
                throw new InvalidOperationException($"{reason} Report: {powerShellExampleValidationPath}");
            }
        }
        var note = res.UsedReflectionFallback ? " (reflection)" : string.Empty;
        var filteredWarnings = suppressWarnings is { Length: > 0 }
            ? WebVerifyPolicy.FilterWarnings(
                res.Warnings
                    .Concat(powerShellExampleValidation?.Warnings ?? Array.Empty<string>())
                    .ToArray(),
                suppressWarnings)
            : res.Warnings
                .Concat(powerShellExampleValidation?.Warnings ?? Array.Empty<string>())
                .ToArray();

        if (filteredWarnings.Length > 0)
        {
            var firstWarning = filteredWarnings[0];
            if (!string.IsNullOrWhiteSpace(firstWarning))
            {
                var trimmed = firstWarning.Length > 120
                    ? $"{firstWarning.Substring(0, 117)}..."
                    : firstWarning;
                note += $" (warn: {trimmed})";
            }
            else
            {
                note += $" ({filteredWarnings.Length} warnings)";
            }

            logger?.Warn($"{label}: apidocs warnings: {filteredWarnings.Length}");

            var previewLimit = Math.Clamp(warningPreviewCount, 0, 20);
            if (previewLimit > 0)
            {
                foreach (var warning in filteredWarnings.Where(static w => !string.IsNullOrWhiteSpace(w)).Take(previewLimit))
                {
                    logger?.Warn($"{label}: {warning}");
                }

                var remaining = filteredWarnings.Length - previewLimit;
                if (remaining > 0)
                    logger?.Warn($"{label}: (+{remaining} more warnings)");
            }

            if (failOnWarnings)
            {
                var headline = filteredWarnings.FirstOrDefault(static w => !string.IsNullOrWhiteSpace(w)) ?? "API docs warnings encountered.";
                throw new InvalidOperationException(headline);
            }
        }

        if (coverageThresholds.Count > 0)
        {
            var coverageFailures = EvaluateApiDocsCoverageThresholds(res.CoveragePath, coverageThresholds, out var coverageHeadline);
            if (coverageFailures.Count > 0)
            {
                note += $" (coverage: {coverageFailures.Count} issue(s))";
                logger?.Warn($"{label}: apidocs coverage threshold failures: {coverageFailures.Count}");

                var previewLimit = Math.Clamp(coveragePreviewCount, 0, 20);
                if (previewLimit > 0)
                {
                    foreach (var failure in coverageFailures.Take(previewLimit))
                        logger?.Warn($"{label}: {failure}");

                    var remaining = coverageFailures.Count - previewLimit;
                    if (remaining > 0)
                        logger?.Warn($"{label}: (+{remaining} more coverage issues)");
                }

                if (failOnCoverage)
                    throw new InvalidOperationException(coverageHeadline ?? "API docs coverage thresholds failed.");
            }
        }

        stepResult.Success = true;
        if (!string.IsNullOrWhiteSpace(powerShellExampleValidationPath))
            note += $" (ps-example-validation: {Path.GetFileName(powerShellExampleValidationPath)})";
        if (!string.IsNullOrWhiteSpace(res.PowerShellExampleMediaManifestPath))
            note += $" (ps-example-media: {Path.GetFileName(res.PowerShellExampleMediaManifestPath)})";
        stepResult.Message = $"API docs {res.TypeCount} types{note}";
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException(
                WebPipelineRunner.BuildApiDocsFailureMessage(label, apiType, xml, help, assembly, outPath, configPath, nav, sourceRoot, ex),
                ex);
        }
    }

    private static void ExecuteApiDocsBatch(
        JsonElement parentStep,
        JsonElement[] inputs,
        string label,
        string baseDir,
        bool fast,
        string effectiveMode,
        WebConsoleLogger? logger,
        WebPipelineStepResult stepResult)
    {
        if (inputs.Length == 0)
            throw new InvalidOperationException("apidocs batch requires at least one input object.");

        var suite = BuildApiSuiteSpec(parentStep, inputs);
        var inputLabels = new string[inputs.Length];
        var nestedMessages = new string?[inputs.Length];
        for (var index = 0; index < inputs.Length; index++)
        {
            inputLabels[index] = GetString(inputs[index], "id") ??
                                 GetString(inputs[index], "name") ??
                                 GetString(inputs[index], "title") ??
                                 $"input-{index + 1}";
        }

        void RunInput(JsonElement input, int index)
        {
            var inputLabel = inputLabels[index];
            using var merged = CreateMergedApiDocsStepDocument(
                parentStep,
                input,
                mergedNode => ApplyApiSuiteToStepNode(mergedNode, suite, GetApiSuiteInputId(input, index)));
            var nestedResult = new WebPipelineStepResult { Task = "apidocs" };
            try
            {
                ExecuteApiDocs(
                    merged.RootElement,
                    $"{label}/{inputLabel}",
                    baseDir,
                    fast,
                    effectiveMode,
                    logger,
                    nestedResult);
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException($"apidocs batch input '{inputLabel}' failed: {ex.Message}", ex);
            }

            nestedMessages[index] = nestedResult.Message;
        }

        // A split pipeline shard runs only its inputs; suite navigation above still lists every input.
        var selectedIndexes = WebPipelineRunner.CurrentApiDocsInputSelection.Value ?? Enumerable.Range(0, inputs.Length).ToArray();

        // Inputs that neither share outputs nor read each other's are independent; parallel runs replay their logs in input order.
        var ranInParallel = WebPipelineRunner.AreIndependentApiDocsInputs(baseDir, parentStep) &&
                            WebPipelineRunner.TryRunInParallelWithOrderedOutput(selectedIndexes, (index, _) => RunInput(inputs[index], index));
        if (!ranInParallel)
        {
            foreach (var index in selectedIndexes)
                RunInput(inputs[index], index);
        }

        var completed = selectedIndexes.Length;
        var notes = new List<string>();
        foreach (var index in selectedIndexes)
        {
            if (!string.IsNullOrWhiteSpace(nestedMessages[index]))
            {
                var note = nestedMessages[index]!;
                if (note.Length > 100)
                    note = $"{note.Substring(0, 97)}...";
                notes.Add($"{inputLabels[index]}: {note}");
            }
        }

        var summary = string.Join("; ", notes.Take(2));
        var suffix = notes.Count > 2 ? $" (+{notes.Count - 2} more)" : string.Empty;
        stepResult.Success = true;
        var count = completed == inputs.Length ? $"{completed}" : $"{completed} of {inputs.Length}";
        stepResult.Message = string.IsNullOrWhiteSpace(summary)
            ? $"API docs batch {count} input(s)"
            : $"API docs batch {count} input(s): {summary}{suffix}";
    }

    private static string RenderCriticalCssHtml(AssetRegistrySpec? assets, string rootPath)
    {
        if (assets?.CriticalCss is null || assets.CriticalCss.Length == 0)
            return string.Empty;
        if (string.IsNullOrWhiteSpace(rootPath))
            return string.Empty;

        var sb = new System.Text.StringBuilder();
        foreach (var css in assets.CriticalCss)
        {
            if (css is null || string.IsNullOrWhiteSpace(css.Path))
                continue;

            var fullPath = Path.IsPathRooted(css.Path)
                ? css.Path
                : Path.Combine(rootPath, css.Path);
            if (!File.Exists(fullPath))
                continue;

            sb.Append("<style>");
            sb.Append(File.ReadAllText(fullPath));
            sb.AppendLine("</style>");
        }
        return sb.ToString();
    }
}
