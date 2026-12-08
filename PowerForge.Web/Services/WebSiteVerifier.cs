using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace PowerForge.Web;

/// <summary>Verifies site content and routing integrity.</summary>
public static partial class WebSiteVerifier
{
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromSeconds(1);
    private static readonly Regex MarkdownFenceRegex = new("```[\\s\\S]*?```", RegexOptions.Compiled | RegexOptions.CultureInvariant, RegexTimeout);
    private static readonly Regex MarkdownFenceLineRegex = new(
        "^\\s*```[^\\r\\n]*\\s*$",
        RegexOptions.Multiline | RegexOptions.Compiled | RegexOptions.CultureInvariant,
        RegexTimeout);
    private static readonly Regex MarkdownRawHtmlRegex = new("<\\s*(b|i|strong|em|u|h[1-6]|p|ul|ol|li|br)\\b", RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant, RegexTimeout);
    private static readonly Regex MarkdownBlockSyntaxRegex = new(
        "^\\s*(#{1,6}\\s+|[-*+]\\s+|\\d+\\.\\s+)",
        RegexOptions.Multiline | RegexOptions.Compiled | RegexOptions.CultureInvariant,
        RegexTimeout);
    private static readonly Regex FrontMatterBodyLineRegex = new(
        "^\\s*(?:---\\s*$|(?:title|description|slug|language|layout|translation_key|meta\\.[A-Za-z0-9_.-]+)\\s*:)",
        RegexOptions.Multiline | RegexOptions.Compiled | RegexOptions.CultureInvariant,
        RegexTimeout);
    private static readonly Regex CollapsedFrontMatterKeyRegex = new(
        "^---\\s+[A-Za-z0-9_.-]+\\s*:\\s+",
        RegexOptions.Compiled | RegexOptions.CultureInvariant,
        RegexTimeout);
    private static readonly Regex MarkdownMultilineMediaHtmlRegex = new(
        "<\\s*(img|iframe|video|source|picture)\\b(?=[^>]*\\r?\\n)[\\s\\S]*?>",
        RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant,
        RegexTimeout);
    private static readonly Regex MarkdownLinkOrImageRegex = new(
        "(?:^|[\\s(])!?\\[[^\\]\\r\\n]+\\]\\([^)\\r\\n]+\\)",
        RegexOptions.Multiline | RegexOptions.Compiled | RegexOptions.CultureInvariant,
        RegexTimeout);

    /// <summary>Validates the site spec against discovered content.</summary>
    /// <param name="spec">Site configuration.</param>
    /// <param name="plan">Resolved site plan.</param>
    /// <returns>Verification result.</returns>
    public static WebVerifyResult Verify(SiteSpec spec, WebSitePlan plan) =>
        Verify(spec, plan, WebJson.Options);

    /// <summary>Validates the site spec against discovered content using the build's serializer contract.</summary>
    /// <param name="spec">Site configuration.</param>
    /// <param name="plan">Resolved site plan.</param>
    /// <param name="options">Optional JSON serializer options shared with the corresponding site build.</param>
    /// <returns>Verification result.</returns>
    public static WebVerifyResult Verify(SiteSpec spec, WebSitePlan plan, JsonSerializerOptions? options) =>
        Verify(spec, plan, options, generatedSiteRoot: null);

    /// <summary>Validates the site spec against discovered content and files emitted into the generated site root.</summary>
    /// <param name="spec">Site configuration.</param>
    /// <param name="plan">Resolved site plan.</param>
    /// <param name="options">Optional JSON serializer options shared with the corresponding site build.</param>
    /// <param name="generatedSiteRoot">Optional generated site root whose current files contribute authoritative navigation routes.</param>
    /// <returns>Verification result.</returns>
    public static WebVerifyResult Verify(
        SiteSpec spec,
        WebSitePlan plan,
        JsonSerializerOptions? options,
        string? generatedSiteRoot)
    {
        if (spec is null) throw new ArgumentNullException(nameof(spec));
        if (plan is null) throw new ArgumentNullException(nameof(plan));

        var errors = new List<string>();
        var warnings = new List<string>();
        var localization = ResolveLocalizationConfig(spec, warnings);
        var builderState = WebSiteBuilder.BuildVerificationState(spec, plan, options ?? WebJson.Options);
        var useObservedArtifactRoutes = HasGeneratedArtifactRoot(generatedSiteRoot);
        var builderProjectContentSources = builderState.Items
            .Where(static item =>
                item is not null &&
                item.Collection.Equals("projects", StringComparison.OrdinalIgnoreCase) &&
                !string.IsNullOrWhiteSpace(item.SourcePath) &&
                !item.SourcePath.StartsWith("[", StringComparison.Ordinal))
            .Select(static item => Path.GetFullPath(item.SourcePath))
            .ToHashSet(
                FileSystemPathComparison == StringComparison.OrdinalIgnoreCase
                    ? StringComparer.OrdinalIgnoreCase
                    : StringComparer.Ordinal);

        if (spec.Collections is null || spec.Collections.Length == 0)
        {
            warnings.Add("No collections defined.");
            ValidateNavigationDefaults(spec, warnings);
            var staticOnlyRoutes = (useObservedArtifactRoutes
                    ? DiscoverGeneratedArtifactRoutes(generatedSiteRoot)
                    : DiscoverStaticAssetRoutes(spec, plan.RootPath))
                .Distinct(StringComparer.Ordinal)
                .ToArray();
            var staticOnlyRedirects = DiscoverGeneratedNavigationRedirects(builderState.Redirects).ToArray();
            var staticOnlyFileRoutes = staticOnlyRoutes
                .Concat(useObservedArtifactRoutes
                    ? Array.Empty<string>()
                    : DiscoverGeneratedThemeAssetRoutes(spec, plan.RootPath))
                .Concat(useObservedArtifactRoutes
                    ? Array.Empty<string>()
                    : DiscoverGeneratedSiteDataRoutes(spec))
                .Distinct(StringComparer.Ordinal)
                .ToArray();
            ValidateNavigationLint(
                spec,
                localization,
                plan,
                Array.Empty<string>(),
                warnings,
                HasStaticAssetInputs(spec, plan.RootPath) || staticOnlyFileRoutes.Length > 0 || staticOnlyRedirects.Length > 0,
                staticOnlyFileRoutes,
                staticOnlyRedirects);
            return new WebVerifyResult
            {
                Success = true,
                Warnings = warnings
                    .Where(static warning => !string.IsNullOrWhiteSpace(warning))
                    .Select(NormalizeWarningCode)
                    .ToArray(),
                Errors = Array.Empty<string>()
            };
        }

        var routes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var collectionRoutes = new Dictionary<string, List<CollectionRoute>>(StringComparer.OrdinalIgnoreCase);
        var taxonomyTermsByLanguage = new Dictionary<string, Dictionary<string, HashSet<string>>>(StringComparer.OrdinalIgnoreCase);
        var taxonomyTermCountsByLanguage = new Dictionary<string, Dictionary<string, Dictionary<string, int>>>(StringComparer.OrdinalIgnoreCase);
        var usedTaxonomyNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var releaseProductReferences = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var releasePlacementReferences = new List<ReleasePlacementReference>();
        var xrefLookup = BuildExternalXrefLookup(spec, plan.RootPath, warnings);
        var xrefReferences = new List<XrefReference>();
        foreach (var collection in spec.Collections)
        {
            if (collection is null) continue;
            var effectiveCollection = CollectionPresetDefaults.Apply(collection);
            var isEditorialCollection = CollectionPresetDefaults.IsEditorialCollection(effectiveCollection, collection.Name);
            var files = WebSiteBuilder.EnumerateCollectionFilesForDiscovery(plan, collection);
            if (files.Length == 0)
            {
                warnings.Add($"Collection '{collection.Name}' has no files.");
                continue;
            }

            var leafBundleRoots = BuildLeafBundleRoots(files);
            foreach (var file in files)
            {
                if (PathContainment.IsWithinAny(leafBundleRoots, file, comparison: FileSystemPathComparison) && !IsLeafBundleIndex(file))
                    continue;

                var projectSlug = ResolveProjectSlug(plan, file);
                if (effectiveCollection.Name.Equals("projects", StringComparison.OrdinalIgnoreCase) &&
                    !string.IsNullOrWhiteSpace(projectSlug) &&
                    !builderProjectContentSources.Contains(Path.GetFullPath(file)))
                {
                    continue;
                }

                var markdown = File.ReadAllText(file);
                var relativeFile = Path.GetRelativePath(plan.RootPath, file).Replace('\\', '/');
                if (TryGetCollapsedFrontMatterPreview(markdown, out var collapsedFrontMatterPreview))
                {
                    errors.Add(
                        $"Collapsed front matter detected in '{relativeFile}'. Front matter must open with a line containing only '---' " +
                        $"and close on its own line before the body. Sample: {collapsedFrontMatterPreview}");
                    continue;
                }

                var (matter, body) = FrontMatterParser.Parse(markdown);
                CollectReleaseProductReferencesFromMarkdown(body, releaseProductReferences);
                CollectReleasePlacementReferencesFromMarkdown(body, releasePlacementReferences);
                var title = matter?.Title ?? FrontMatterParser.ExtractTitleFromMarkdown(body) ?? string.Empty;
                if (string.IsNullOrWhiteSpace(title))
                {
                    errors.Add($"Missing title in: {file}");
                }
                ValidateMarkdownHygiene(plan.RootPath, file, collection.Name, matter?.Meta, body, errors, warnings);
                ValidateReferencedMetaFiles(plan.RootPath, file, matter?.Meta, errors);

                var collectionRoot = WebSiteBuilder.ResolveCollectionRootForDiscovery(plan, collection, file);
                var relativePath = ResolveRelativePath(collectionRoot, file);
                var resolvedLanguage = ResolveItemLanguage(spec, localization, relativePath, matter, out var localizedRelativePath, out var localizedRelativeDir);
                var translationKey = ResolveTranslationKey(matter, collection.Name, localizedRelativePath);
                var relativeDir = localizedRelativeDir;
                var isSectionIndex = IsSectionIndex(file);
                var isBundleIndex = IsLeafBundleIndex(file);
                if (isEditorialCollection &&
                    !(matter?.Draft ?? false) &&
                    !isSectionIndex &&
                    !isBundleIndex &&
                    !(matter?.Date.HasValue ?? false))
                {
                    warnings.Add($"Editorial content '{relativeFile}' is missing front matter 'date'. Add a publish date for stable SEO/social metadata and chronological ordering.");
                }
                var slugPath = ResolveSlugPath(localizedRelativePath, relativeDir, matter?.Slug);
                if (isSectionIndex || isBundleIndex)
                    slugPath = ApplySlugOverride(relativeDir, matter?.Slug);
                if (string.IsNullOrWhiteSpace(slugPath) && !isSectionIndex && !isBundleIndex)
                {
                    errors.Add($"Missing slug in: {file}");
                    continue;
                }

                var baseOutput = ReplaceProjectPlaceholder(collection.Output, projectSlug);
                var route = WebSiteBuilder.ResolveContentRoute(baseOutput, slugPath, spec.TrailingSlash, matter);
                route = ApplyLanguagePrefixToRoute(spec, localization, route, resolvedLanguage);
                if (routes.TryGetValue(route, out var existing))
                {
                    errors.Add($"Duplicate route '{route}' from '{file}' and '{existing}'.");
                }
                else
                {
                    routes[route] = file;
                }
                RegisterContentXrefs(
                    xrefLookup,
                    plan.RootPath,
                    file,
                    collection.Name,
                    slugPath,
                    route,
                    translationKey,
                    matter?.Meta);
                CollectXrefReferences(plan.RootPath, file, body, xrefReferences);

                if (!collectionRoutes.TryGetValue(collection.Name, out var list))
                {
                    list = new List<CollectionRoute>();
                    collectionRoutes[collection.Name] = list;
                }
                var kind = isSectionIndex
                    ? PageKind.Section
                    : string.Equals(route, "/", StringComparison.OrdinalIgnoreCase) &&
                      string.Equals(collection.Output, "/", StringComparison.OrdinalIgnoreCase)
                        ? PageKind.Home
                        : PageKind.Page;
                if (!(matter?.Draft ?? false) && kind is PageKind.Page or PageKind.Home)
                {
                    CollectTaxonomyTerms(
                        spec.Taxonomies,
                        matter,
                        resolvedLanguage,
                        taxonomyTermsByLanguage,
                        taxonomyTermCountsByLanguage,
                        usedTaxonomyNames);
                }
                var taxonomyValues = !(matter?.Draft ?? false) && kind is PageKind.Page or PageKind.Home
                    ? ResolveTaxonomyValues(spec.Taxonomies, matter)
                    : new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
                var resources = isSectionIndex || isBundleIndex
                    ? WebSiteBuilder.BuildBundleResources(Path.GetDirectoryName(file) ?? string.Empty)
                    : Array.Empty<PageResource>();
                var outputs = WebSiteBuilder.ResolveOutputs(matter?.Meta, effectiveCollection);
                var socialCardItem = new ContentItem
                {
                    SourcePath = file,
                    Collection = collection.Name,
                    OutputPath = route,
                    Language = resolvedLanguage,
                    TranslationKey = translationKey,
                    Title = title,
                    Description = matter?.Description ?? string.Empty,
                    Slug = slugPath,
                    Draft = matter?.Draft ?? false,
                    Canonical = matter?.Canonical,
                    Layout = matter?.Layout,
                    Kind = kind,
                    HtmlContent = body,
                    Resources = resources,
                    ProjectSlug = projectSlug,
                    Meta = matter?.Meta ?? new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase),
                    Outputs = outputs
                };
                list.Add(new CollectionRoute(
                    collection.Name,
                    route,
                    file,
                    matter?.Draft ?? false,
                    resolvedLanguage,
                    translationKey,
                    kind,
                    outputs,
                    Resources: resources,
                    TaxonomyValues: taxonomyValues,
                    ProjectSlug: projectSlug,
                    SocialCardItem: socialCardItem));
            }
        }

        var generatedSectionRoutes = DiscoverAutoGeneratedSectionRoutes(
                spec,
                localization,
                collectionRoutes.Values.SelectMany(static values => values))
            .ToArray();
        foreach (var section in generatedSectionRoutes)
        {
            if (!collectionRoutes.TryGetValue(section.Collection, out var sectionCollectionRoutes))
            {
                sectionCollectionRoutes = new List<CollectionRoute>();
                collectionRoutes[section.Collection] = sectionCollectionRoutes;
            }
            sectionCollectionRoutes.Add(section);
            routes[section.Route] = section.File;
        }

        var materializedFallbackRoutes = DiscoverGeneratedLocalizedFallbackRoutes(
                spec,
                localization,
                collectionRoutes.Values.SelectMany(static values => values))
            .ToArray();
        foreach (var fallback in materializedFallbackRoutes)
        {
            if (!collectionRoutes.TryGetValue(fallback.Collection, out var fallbackCollectionRoutes))
            {
                fallbackCollectionRoutes = new List<CollectionRoute>();
                collectionRoutes[fallback.Collection] = fallbackCollectionRoutes;
            }
            fallbackCollectionRoutes.Add(fallback);
            routes[fallback.Route] = fallback.File;
            RecordTaxonomyValues(
                fallback.TaxonomyValues ?? new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase),
                fallback.Language,
                taxonomyTermsByLanguage,
                taxonomyTermCountsByLanguage,
                usedTaxonomyNames);
        }

        AddSyntheticTaxonomyRoutes(spec, localization, routes, collectionRoutes, taxonomyTermsByLanguage, warnings);
        ValidateXrefs(spec, xrefLookup, xrefReferences, warnings);

        CollectReleaseProductReferencesFromThemeTemplates(spec, plan, releaseProductReferences);
        ValidateDataFiles(spec, plan, warnings, releaseProductReferences, releasePlacementReferences);
        ValidateThemeAssets(spec, plan, warnings);
        ValidateThemeContract(spec, plan, warnings);
        ValidateThemeFeatureContract(spec, plan, warnings);
        ValidateLayoutHooks(spec, plan, warnings);
        ValidateThemeTokens(spec, plan, warnings);
        ValidatePrismAssets(spec, plan, warnings);
        ValidateTocCoverage(spec, plan, localization, collectionRoutes, warnings);
        ValidateNavigationDefaults(spec, warnings);
        ValidateBlogAndTaxonomySupport(spec, localization, collectionRoutes, usedTaxonomyNames, warnings);
        ValidateLocalizationTranslationMappings(spec, localization, collectionRoutes, warnings);
        ValidateVersioning(spec, warnings);
        var staticRoutes = (useObservedArtifactRoutes
                ? DiscoverGeneratedArtifactRoutes(generatedSiteRoot)
                : DiscoverStaticAssetRoutes(spec, plan.RootPath))
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        var builderRoutes = builderState.Items
            .Where(static item => item is not null)
            .Select(ProjectBuilderContentRoute)
            .ToArray();
        var generatedFeatureRoutes = useObservedArtifactRoutes
            ? Array.Empty<string>()
            : DiscoverGeneratedFeatureRoutes(spec, builderRoutes).ToArray();
        var publishableRoutes = builderRoutes
            .Where(static route => !route.Draft)
            .ToArray();
        var generatedOutputRoutes = useObservedArtifactRoutes
            ? Array.Empty<string>()
            : DiscoverGeneratedOutputRoutes(spec, publishableRoutes).ToArray();
        var generatedResourceRoutes = useObservedArtifactRoutes
            ? Array.Empty<string>()
            : DiscoverGeneratedResourceRoutes(publishableRoutes).ToArray();
        var generatedSearchDataRoutes = useObservedArtifactRoutes
            ? Array.Empty<string>()
            : DiscoverGeneratedSearchDataRoutes(publishableRoutes).ToArray();
        var generatedThemeAssetRoutes = useObservedArtifactRoutes
            ? Array.Empty<string>()
            : DiscoverGeneratedThemeAssetRoutes(spec, plan.RootPath).ToArray();
        var generatedSiteDataRoutes = useObservedArtifactRoutes
            ? Array.Empty<string>()
            : DiscoverGeneratedSiteDataRoutes(spec).ToArray();
        var generatedRedirects = DiscoverGeneratedNavigationRedirects(builderState.Redirects).ToArray();
        var generatedSocialCardRoutes = useObservedArtifactRoutes
            ? Array.Empty<string>()
            : DiscoverGeneratedSocialCardRoutes(spec, plan, builderState.Items).ToArray();
        var fileRoutes = staticRoutes
            .Concat(generatedFeatureRoutes.Where(static route => !route.EndsWith("/", StringComparison.Ordinal)))
            .Concat(generatedOutputRoutes)
            .Concat(generatedResourceRoutes)
            .Concat(generatedSearchDataRoutes)
            .Concat(generatedThemeAssetRoutes)
            .Concat(generatedSiteDataRoutes)
            .Concat(generatedSocialCardRoutes)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        var navigationRoutes = useObservedArtifactRoutes
            ? Array.Empty<string>()
            : publishableRoutes
                .Where(route => EmitsIndexHtml(spec, route))
                .Where(static route => !IsBuiltNotFoundRoute(route.Route))
                .Select(static route => route.Route)
                .Concat(generatedFeatureRoutes.Where(static route => route.EndsWith("/", StringComparison.Ordinal)))
                .ToArray();
        ValidateNavigationLint(
            spec,
            localization,
            plan,
            navigationRoutes,
            warnings,
            HasStaticAssetInputs(spec, plan.RootPath) ||
            navigationRoutes.Length > 0 ||
            fileRoutes.Length > 0 ||
            generatedRedirects.Length > 0,
            fileRoutes,
            generatedRedirects);
        ValidateSiteNavExport(spec, plan, warnings);
        ValidateNotFoundAssetBundles(spec, routes.Keys, warnings);

        var normalizedWarnings = warnings
            .Where(static w => !string.IsNullOrWhiteSpace(w))
            .Select(NormalizeWarningCode)
            .ToArray();

        return new WebVerifyResult
        {
            Success = errors.Count == 0,
            Errors = errors.ToArray(),
            Warnings = normalizedWarnings
        };
    }

    private static string NormalizeWarningCode(string warning)
    {
        if (string.IsNullOrWhiteSpace(warning))
            return string.Empty;

        var trimmed = warning.TrimStart();
        if (trimmed.StartsWith("[", StringComparison.Ordinal))
            return warning;

        if (trimmed.StartsWith("Navigation lint:", StringComparison.OrdinalIgnoreCase))
            return "[PFWEB.NAV.LINT] " + warning;

        if (trimmed.StartsWith("Markdown hygiene:", StringComparison.OrdinalIgnoreCase))
            return "[PFWEB.MD.HYGIENE] " + warning;

        if (trimmed.StartsWith("Xref:", StringComparison.OrdinalIgnoreCase))
            return "[PFWEB.XREF] " + warning;

        if (trimmed.StartsWith("Data file '", StringComparison.OrdinalIgnoreCase))
            return "[PFWEB.DATA.VALIDATION] " + warning;

        if (trimmed.StartsWith("Collection '", StringComparison.OrdinalIgnoreCase))
            return "[PFWEB.COLLECTION] " + warning;

        if (trimmed.StartsWith("Theme CSS contract:", StringComparison.OrdinalIgnoreCase))
            return "[PFWEB.THEME.CSS.CONTRACT] " + warning;

        if (trimmed.StartsWith("Best practice:", StringComparison.OrdinalIgnoreCase))
            return "[PFWEB.BESTPRACTICE] " + warning;

        if (trimmed.StartsWith("Theme contract:", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("Theme '", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Contains("theme manifest", StringComparison.OrdinalIgnoreCase))
            return "[PFWEB.THEME.CONTRACT] " + warning;

        if (trimmed.StartsWith("Localization:", StringComparison.OrdinalIgnoreCase))
            return "[PFWEB.LOCALIZATION] " + warning;

        if (trimmed.StartsWith("Editorial content '", StringComparison.OrdinalIgnoreCase))
            return "[PFWEB.SEO.DATE] " + warning;

        return warning;
    }

    private static bool TryGetCollapsedFrontMatterPreview(string markdown, out string preview)
    {
        preview = string.Empty;
        if (string.IsNullOrWhiteSpace(markdown))
            return false;

        using var reader = new StringReader(markdown);
        var firstLine = reader.ReadLine();
        if (string.IsNullOrWhiteSpace(firstLine))
            return false;

        var trimmed = firstLine.TrimStart('\uFEFF', ' ', '\t');
        if (string.Equals(trimmed, "---", StringComparison.Ordinal) ||
            !trimmed.StartsWith("---", StringComparison.Ordinal) ||
            !CollapsedFrontMatterKeyRegex.IsMatch(trimmed) ||
            !trimmed.Contains(" ---", StringComparison.Ordinal))
        {
            return false;
        }

        preview = trimmed.Length <= 180
            ? trimmed
            : trimmed[..180] + "...";
        return true;
    }

    private static string BuildRoute(string baseOutput, string slug, TrailingSlashMode slashMode)
    {
        var basePath = NormalizePath(baseOutput);
        var slugPath = NormalizePath(slug);
        string combined;

        if (string.IsNullOrWhiteSpace(slugPath) || slugPath == "index")
        {
            combined = basePath;
        }
        else if (string.IsNullOrWhiteSpace(basePath) || basePath == "/")
        {
            combined = slugPath;
        }
        else
        {
            combined = $"{basePath}/{slugPath}";
        }

        combined = "/" + combined.Trim('/');
        return EnsureTrailingSlash(combined, slashMode);
    }

    private static string EnsureTrailingSlash(string path, TrailingSlashMode mode)
    {
        if (string.IsNullOrWhiteSpace(path))
            return "/";

        if (mode == TrailingSlashMode.Never)
            return path.EndsWith("/") && path.Length > 1 ? path.TrimEnd('/') : path;

        if (mode == TrailingSlashMode.Always && !path.EndsWith("/"))
            return path + "/";

        return path;
    }
}

