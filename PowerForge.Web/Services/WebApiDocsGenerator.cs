using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Runtime.Loader;
using System.Xml;
using System.Xml.Linq;

namespace PowerForge.Web;

/// <summary>Options for API documentation generation.</summary>
public sealed class WebApiDocsOptions
{
    /// <summary>Owning package identifier displayed in API search. Defaults to the assembly name.</summary>
    public string? PackageId { get; set; }
    /// <summary>Documentation source type.</summary>
    public ApiDocsType Type { get; set; } = ApiDocsType.CSharp;
    /// <summary>Path to the XML documentation file.</summary>
    public string XmlPath { get; set; } = string.Empty;
    /// <summary>Optional additional XML documentation files that belong to the same project API.</summary>
    public IReadOnlyList<string> XmlPaths { get; set; } = Array.Empty<string>();
    /// <summary>Path to PowerShell help XML or folder.</summary>
    public string? HelpPath { get; set; }
    /// <summary>Optional path to a PowerShell module manifest used for detached website artifacts.</summary>
    public string? PowerShellModuleManifestPath { get; set; }
    /// <summary>Optional path to exported PowerShell command metadata (kind + aliases).</summary>
    public string? PowerShellCommandMetadataPath { get; set; }
    /// <summary>When true, compute git-based freshness metadata for API pages.</summary>
    public bool GenerateGitFreshness { get; set; }
    /// <summary>Max age in days for a page to be marked as <c>new</c>.</summary>
    public int GitFreshnessNewDays { get; set; } = 14;
    /// <summary>Max age in days for a page to be marked as <c>updated</c> before falling back to <c>stable</c>.</summary>
    public int GitFreshnessUpdatedDays { get; set; } = 90;
    /// <summary>Optional assembly path for version metadata.</summary>
    public string? AssemblyPath { get; set; }
    /// <summary>Additional assemblies whose public API is documented by <see cref="XmlPaths"/>.</summary>
    public IReadOnlyList<string> AssemblyPaths { get; set; } = Array.Empty<string>();
    /// <summary>Output directory for generated docs.</summary>
    public string OutputPath { get; set; } = string.Empty;
    /// <summary>Documentation title.</summary>
    public string Title { get; set; } = "API Reference";
    /// <summary>Optional plain-text lead displayed on the API or command index.</summary>
    public string? IndexLead { get; set; }
    /// <summary>Optional plain-text index description used for search and social metadata.</summary>
    public string? IndexDescription { get; set; }
    /// <summary>
    /// Optional short label naming the reference section in breadcrumbs, the sidebar heading and the overview eyebrow.
    /// Defaults to <c>Commands</c> for PowerShell references and <c>API Reference</c> for C# references.
    /// </summary>
    public string? SectionLabel { get; set; }
    /// <summary>
    /// Optional PowerShell module display name (for example <c>ImagePlayground</c>). When omitted, the name comes from the
    /// module manifest file, a matching <see cref="PackageId"/>, or the help file name.
    /// </summary>
    public string? PowerShellModuleName { get; set; }
    /// <summary>Base URL for API documentation routes.</summary>
    public string BaseUrl { get; set; } = "/api";
    /// <summary>Optional absolute site base URL used for canonical/OpenGraph URL generation.</summary>
    public string? SiteBaseUrl { get; set; }
    /// <summary>Optional language code used for hreflang output on generated API pages.</summary>
    public string? LanguageCode { get; set; }
      /// <summary>Optional docs home URL for the "Back to Docs" link.</summary>
      public string? DocsHomeUrl { get; set; }
      /// <summary>Sidebar position for docs template (left or right).</summary>
      public string? SidebarPosition { get; set; }
    /// <summary>Optional CSS class applied to the &lt;body&gt; element.</summary>
    public string? BodyClass { get; set; }
    /// <summary>
    /// Legacy flat alias behavior for docs template type pages (`/api/&lt;slug&gt;.html`).
    /// Supported values: <c>noindex</c> (default), <c>redirect</c>, <c>omit</c>.
    /// </summary>
    public string? LegacyAliasMode { get; set; }
    /// <summary>Whether Prism assets should be injected for API code highlighting.</summary>
    public bool InjectPrismAssets { get; set; } = true;
    /// <summary>Optional Prism configuration inherited from site settings.</summary>
    public PrismSpec? Prism { get; set; }
    /// <summary>Optional global asset policy mode (used when Prism source is not explicitly set).</summary>
    public string? AssetPolicyMode { get; set; }
    /// <summary>Output format hint (json, html, hybrid, both).</summary>
    public string? Format { get; set; }
    /// <summary>Optional stylesheet href for HTML output.</summary>
    public string? CssHref { get; set; }
    /// <summary>
    /// Optional critical CSS HTML injected into the &lt;head&gt; of generated API pages.
    /// Intended to match site-wide critical styles so API reference pages don't look "unstyled" during initial paint.
    /// </summary>
    public string? CriticalCssHtml { get; set; }
    /// <summary>
    /// Optional path to a critical CSS file to inline into the &lt;head&gt; of generated API pages.
    /// If <see cref="CriticalCssHtml"/> is set, it takes precedence.
    /// </summary>
    public string? CriticalCssPath { get; set; }
    /// <summary>Optional path to additional HTML injected into the &lt;head&gt; of generated API pages.</summary>
    public string? HeadHtmlPath { get; set; }
    /// <summary>Optional title for a multi-project API suite that contains the current API.</summary>
    public string? ApiSuiteTitle { get; set; }
    /// <summary>Optional current suite entry identifier for the current API.</summary>
    public string? ApiSuiteCurrentId { get; set; }
    /// <summary>Optional suite home URL shown in switchers and JSON metadata.</summary>
    public string? ApiSuiteHomeUrl { get; set; }
    /// <summary>Optional suite home label shown in switchers and JSON metadata.</summary>
    public string? ApiSuiteHomeLabel { get; set; }
    /// <summary>Optional suite-wide search artifact URL used for cross-project API search.</summary>
    public string? ApiSuiteSearchUrl { get; set; }
    /// <summary>Optional suite-wide xref map URL for downstream tooling.</summary>
    public string? ApiSuiteXrefMapUrl { get; set; }
    /// <summary>Optional suite-wide coverage report URL for downstream tooling.</summary>
    public string? ApiSuiteCoverageUrl { get; set; }
    /// <summary>Optional suite-wide curated related-content index URL for portal experiences.</summary>
    public string? ApiSuiteRelatedContentUrl { get; set; }
    /// <summary>Optional suite-wide narrative/index URL for guided onboarding and workflow portals.</summary>
    public string? ApiSuiteNarrativeUrl { get; set; }
    /// <summary>Optional suite entries for project/module switching inside generated API docs.</summary>
    public List<WebApiDocsSuiteEntry> ApiSuiteEntries { get; } = new();
    /// <summary>Optional path to header HTML fragment.</summary>
    public string? HeaderHtmlPath { get; set; }
    /// <summary>Optional path to footer HTML fragment.</summary>
    public string? FooterHtmlPath { get; set; }
    /// <summary>Optional nav config path (site.json or site-nav.json) for header/footer tokens.</summary>
    public string? NavJsonPath { get; set; }
    /// <summary>Optional site config path (site.json) used for theme and token resolution on generated API pages.</summary>
    public string? SiteConfigPath { get; set; }
    /// <summary>
    /// Optional navigation context path used when <see cref="NavJsonPath"/> points to a site-nav.json that contains profile definitions.
    /// When set, PowerForge can select the most appropriate Navigation.Profile for API docs header/footer tokens.
    /// </summary>
    public string? NavContextPath { get; set; }
    /// <summary>Optional navigation context collection used for profile matching.</summary>
    public string? NavContextCollection { get; set; }
    /// <summary>Optional navigation context layout used for profile matching.</summary>
    public string? NavContextLayout { get; set; }
    /// <summary>Optional navigation context project slug used for profile matching.</summary>
    public string? NavContextProject { get; set; }
    /// <summary>
    /// Optional navigation surface name used when NavJsonPath points to site-nav.json with "surfaces".
    /// When set, API docs nav injection prefers that surface over context-based inference.
    /// </summary>
    public string? NavSurfaceName { get; set; }
    /// <summary>Optional site display name override.</summary>
    public string? SiteName { get; set; }
    /// <summary>Optional social preview image URL override for generated API HTML pages.</summary>
    public string? SocialImage { get; set; }
    /// <summary>Optional social preview image width for generated API HTML pages.</summary>
    public int? SocialImageWidth { get; set; }
    /// <summary>Optional social preview image height for generated API HTML pages.</summary>
    public int? SocialImageHeight { get; set; }
    /// <summary>Optional Twitter card override for generated API HTML pages.</summary>
    public string? SocialTwitterCard { get; set; }
    /// <summary>Optional Twitter site handle override (for example: @myproject).</summary>
    public string? SocialTwitterSite { get; set; }
    /// <summary>Optional Twitter creator handle override (for example: @author).</summary>
    public string? SocialTwitterCreator { get; set; }
    /// <summary>When true, generate per-page API social card PNG files from page content.</summary>
    public bool AutoGenerateSocialCards { get; set; }
    /// <summary>Output URL prefix for generated API social card files.</summary>
    public string? SocialCardPath { get; set; } = "/assets/social/generated/api";
    /// <summary>Width of generated API social card PNG files.</summary>
    public int SocialCardWidth { get; set; } = 1200;
    /// <summary>Height of generated API social card PNG files.</summary>
    public int SocialCardHeight { get; set; } = 630;
    /// <summary>Optional named theme from the site's Social.GeneratedCardThemes. Requires SiteConfigPath.</summary>
    public string? SocialCardTheme { get; set; }
    /// <summary>API card title source: seo (default) or name (type/command name without namespace or SEO suffix).</summary>
    public string? SocialCardTitle { get; set; }
    /// <summary>Fail generation when a requested API social card cannot be rendered.</summary>
    public bool SocialCardsRequired { get; set; }
    /// <summary>Optional brand URL override.</summary>
    public string? BrandUrl { get; set; }
    /// <summary>Optional brand icon URL override.</summary>
    public string? BrandIcon { get; set; }
    /// <summary>
    /// Optional template tokens injected into custom API header/footer fragments.
    /// Values are inserted verbatim, so callers should HTML-encode plain-text tokens when appropriate.
    /// </summary>
    public Dictionary<string, string?> TemplateTokens { get; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Optional HTML template name (simple, docs).</summary>
    public string? Template { get; set; }
    /// <summary>Optional root folder for API docs templates/assets overrides.</summary>
    public string? TemplateRootPath { get; set; }
    /// <summary>Optional override for index template.</summary>
    public string? IndexTemplatePath { get; set; }
    /// <summary>Optional override for type template.</summary>
    public string? TypeTemplatePath { get; set; }
    /// <summary>Optional override for docs index template.</summary>
    public string? DocsIndexTemplatePath { get; set; }
    /// <summary>Optional override for docs type template.</summary>
    public string? DocsTypeTemplatePath { get; set; }
    /// <summary>Optional override for docs script.</summary>
    public string? DocsScriptPath { get; set; }
    /// <summary>Optional override for search script.</summary>
    public string? SearchScriptPath { get; set; }
    /// <summary>Optional root path for source link generation.</summary>
    public string? SourceRootPath { get; set; }
    /// <summary>
    /// Optional path prefix prepended to resolved source paths before URL token expansion.
    /// Useful when generated source paths need a stable repo-relative prefix in mixed-repo layouts.
    /// </summary>
    public string? SourcePathPrefix { get; set; }
    /// <summary>Optional source URL pattern (use {path}, {line}, and {revision} for the source repository's current commit).</summary>
    public string? SourceUrlPattern { get; set; }
    /// <summary>
    /// Optional source URL mapping rules used for mixed-source API docs.
    /// The first rule with the longest matching <see cref="WebApiDocsSourceUrlMapping.PathPrefix"/> wins.
    /// </summary>
    public List<WebApiDocsSourceUrlMapping> SourceUrlMappings { get; } = new();
    /// <summary>Include undocumented public types when XML docs are partial.</summary>
    public bool IncludeUndocumentedTypes { get; set; } = true;
    /// <summary>Optional list of namespace prefixes to include.</summary>
    public List<string> IncludeNamespacePrefixes { get; } = new();
    /// <summary>Optional list of namespace prefixes to exclude.</summary>
    public List<string> ExcludeNamespacePrefixes { get; } = new();
    /// <summary>Optional list of type full names to include.</summary>
    public List<string> IncludeTypeNames { get; } = new();
    /// <summary>Optional list of type full names to exclude.</summary>
    public List<string> ExcludeTypeNames { get; } = new();
    /// <summary>
    /// Optional preferred type names shown in the API "Quick Start" and sidebar "Main API" sections.
    /// Values are matched case-insensitively against type simple names.
    /// </summary>
    public List<string> QuickStartTypeNames { get; } = new();
    /// <summary>
    /// Controls type display labels in docs output and JSON metadata.
    /// Supported values: <c>short</c>, <c>namespace-suffix</c>, <c>full</c>.
    /// </summary>
    public string? DisplayNameMode { get; set; }
    /// <summary>
    /// Generates a machine-readable coverage report with API documentation completeness stats.
    /// </summary>
    public bool GenerateCoverageReport { get; set; } = true;
    /// <summary>
    /// Optional coverage report output path. Relative paths are resolved under <see cref="OutputPath"/>.
    /// Defaults to <c>coverage.json</c> when not set.
    /// </summary>
    public string? CoverageReportPath { get; set; }

    /// <summary>Source-link member coverage scope: all (default), or assembly to exclude inherited members from undocumented assemblies.</summary>
    public string SourceMemberCoverageScope { get; set; } = "all";
    /// <summary>
    /// Generates a DocFX-compatible xref map for API symbols.
    /// </summary>
    public bool GenerateXrefMap { get; set; } = true;
    /// <summary>
    /// Includes member-level entries (methods/properties/fields/events/parameters) in generated xref maps.
    /// </summary>
    public bool GenerateMemberXrefs { get; set; } = true;
    /// <summary>
    /// Optional member xref kinds filter. Empty means all supported kinds.
    /// Supported values: constructors, methods, properties, fields, events, extensions, parameters.
    /// </summary>
    public List<string> MemberXrefKinds { get; } = new();
    /// <summary>
    /// Optional cap for emitted member xref entries per type/command. 0 means unlimited.
    /// </summary>
    public int MemberXrefMaxPerType { get; set; }
    /// <summary>
    /// Optional xref map output path. Relative paths are resolved under <see cref="OutputPath"/>.
    /// Defaults to <c>xrefmap.json</c> when not set.
    /// </summary>
    public string? XrefMapPath { get; set; }
    /// <summary>
    /// Enables fallback code examples for PowerShell commands when help XML does not provide examples.
    /// </summary>
    public bool GeneratePowerShellFallbackExamples { get; set; } = true;

    /// <summary>Show example provenance badges in generated HTML. Defaults to false for published references.</summary>
    public bool ShowExampleOrigins { get; set; }
    /// <summary>
    /// Optional path to PowerShell example scripts (file or directory). When omitted, generator probes common module paths.
    /// </summary>
    public string? PowerShellExamplesPath { get; set; }
    /// <summary>
    /// Optional curated guide/sample manifest paths used to attach authored content to API types and members.
    /// </summary>
    public List<string> RelatedContentManifestPaths { get; } = new();
    /// <summary>
    /// Optional PowerShell example validation result used to enrich imported examples with execution media.
    /// </summary>
    public WebApiDocsPowerShellExampleValidationResult? PowerShellExampleValidationResult { get; set; }
    /// <summary>
    /// Maximum number of fallback code examples imported per PowerShell command.
    /// </summary>
    public int PowerShellFallbackExampleLimitPerCommand { get; set; } = 2;
}

/// <summary>Path-based source URL mapping for API source/edit links.</summary>
public sealed class WebApiDocsSourceUrlMapping
{
    /// <summary>
    /// Relative path prefix used to match discovered source paths (for example: <c>HtmlForgeX.Email/</c>).
    /// Matching is case-insensitive and slash-normalized.
    /// </summary>
    public string PathPrefix { get; set; } = string.Empty;

    /// <summary>
    /// URL pattern used when the prefix matches. Supports tokens:
    /// <c>{path}</c>, <c>{line}</c>, <c>{root}</c>, <c>{pathNoRoot}</c>, and <c>{pathNoPrefix}</c>.
    /// </summary>
    public string UrlPattern { get; set; } = string.Empty;

    /// <summary>
    /// When true, trims <see cref="PathPrefix"/> from <c>{path}</c> for this rule.
    /// </summary>
    public bool StripPathPrefix { get; set; }
}

/// <summary>One project/module entry inside a multi-project API suite.</summary>
public sealed class WebApiDocsSuiteEntry
{
    /// <summary>Stable suite entry identifier.</summary>
    public string Id { get; set; } = string.Empty;
    /// <summary>Visible project/module label.</summary>
    public string Label { get; set; } = string.Empty;
    /// <summary>Root URL for this API entry.</summary>
    public string Href { get; set; } = string.Empty;
    /// <summary>Optional short description shown in suite UI.</summary>
    public string? Summary { get; set; }
    /// <summary>Ordering hint for rendered switchers.</summary>
    public int? Order { get; set; }
}

/// <summary>Generates API documentation artifacts from XML docs.</summary>
public static partial class WebApiDocsGenerator
{
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromSeconds(1);
    private static readonly Regex GenericArityRegex = new("`{1,2}\\d+", RegexOptions.Compiled | RegexOptions.CultureInvariant, RegexTimeout);
    private static readonly Regex WhitespaceRegex = new("\\s+", RegexOptions.Compiled | RegexOptions.CultureInvariant, RegexTimeout);
    private static readonly Regex SlugNonAlnumRegex = new("[^a-z0-9]+", RegexOptions.Compiled | RegexOptions.CultureInvariant, RegexTimeout);
    private static readonly Regex SlugDashRegex = new("-{2,}", RegexOptions.Compiled | RegexOptions.CultureInvariant, RegexTimeout);
    private static readonly Regex CrefTokenRegex = new("\\[\\[cref:(?<name>(?:[^\\]]|\\](?!\\]))+)\\]\\]", RegexOptions.Compiled | RegexOptions.CultureInvariant, RegexTimeout);
    private static readonly Regex HrefTokenRegex = new("\\[\\[href:(?<url>[^|\\]]+)\\|(?<label>[^\\]]*)\\]\\]", RegexOptions.Compiled | RegexOptions.CultureInvariant, RegexTimeout);
    private static readonly Regex AboutTokenRegex = new("<a\\b.*?</a>|<[^>]+>|(?<name>\\babout_[A-Za-z0-9_.-]+\\b)", RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.Singleline, RegexTimeout);
    private static readonly Regex CultureFolderRegex = new(
        "^[a-z]{2,3}(?:-[a-z0-9]{2,8})*$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase,
        RegexTimeout);
    private static readonly Regex ParagraphSplitRegex = new("\\n\\s*\\n", RegexOptions.Compiled | RegexOptions.CultureInvariant, RegexTimeout);
    private static readonly Regex ParagraphLineBreakNormalizeRegex = new("\\s*\\n\\s*", RegexOptions.Compiled | RegexOptions.CultureInvariant, RegexTimeout);

    // Minimal selector contract: enough to catch "API generator added new structure but theme CSS didn't follow".
    private static readonly string[] RequiredSelectorsSimple = { ".pf-api", ".pf-api-search", ".pf-api-types", ".pf-api-type", ".pf-api-section" };
    private static readonly string[] RequiredSelectorsDocs =
    {
        ".api-layout",
        ".api-sidebar",
        ".api-content",
        ".api-overview",
        ".namespace-group-header",
        ".namespace-group-actions",
        ".overview-group-toggle",
        ".type-chips",
        ".type-chip",
        ".chip-icon",
        ".sidebar-count",
        ".sidebar-toggle",
        ".pf-combobox",
        ".pf-combobox-trigger",
        ".pf-combobox-list",
        ".pf-combobox-option",
        ".pf-enhanced-native",
        ".type-item",
        ".type-detail-shell",
        ".type-detail-rail",
        ".type-toc",
        ".type-toc-header",
        ".type-toc-toggle",
        ".filter-button",
        ".member-card",
        ".member-signature",
        ".example-media-meta",
        ".member-toggle input",
        ".member-header pre.member-signature",
        ".member-card pre::-webkit-scrollbar",
        ".member-card pre::-webkit-scrollbar-track",
        ".member-card pre::-webkit-scrollbar-thumb"
    };
    private static readonly string[] RequiredSelectorsDocsExampleOrigins = { ".example-origin", ".example-origin-badge" };
    private static readonly string[] RequiredSelectorsDocsSuite =
    {
        ".api-suite-switcher",
        ".api-suite-list",
        ".api-suite-item",
        ".api-suite-overview",
        ".api-suite-grid",
        ".api-suite-card"
    };
    private static readonly string[] RequiredSelectorsDocsUsage =
    {
        ".type-usage",
        ".usage-group",
        ".usage-list"
    };
    private static readonly string[] RequiredSelectorsDocsRelatedContentType =
    {
        ".type-related-content",
        ".related-content-list",
        ".related-content-item",
        ".related-content-kind"
    };
    private static readonly string[] RequiredSelectorsDocsRelatedContentMember =
    {
        ".member-related-content"
        ,
        ".related-content-list",
        ".related-content-item",
        ".related-content-kind"
    };
    /// <summary>Generates API documentation output.</summary>
    /// <param name="options">Generation options.</param>
    /// <returns>Result payload describing generated artifacts.</returns>
    public static WebApiDocsResult Generate(WebApiDocsOptions options)
    {
        if (options is null) throw new ArgumentNullException(nameof(options));
        if (options.SourceMemberCoverageScope is null ||
            !(options.SourceMemberCoverageScope.Trim().Equals("all", StringComparison.OrdinalIgnoreCase) ||
              options.SourceMemberCoverageScope.Trim().Equals("assembly", StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException("SourceMemberCoverageScope must be 'all' or 'assembly'.", nameof(options));
        var xmlPaths = options.Type == ApiDocsType.CSharp
            ? ResolveCSharpXmlPaths(options)
            : Array.Empty<string>();
        if (options.Type == ApiDocsType.CSharp && xmlPaths.Length == 0)
            throw new ArgumentException("XmlPath or XmlPaths is required for CSharp API docs.", nameof(options));
        if (options.Type == ApiDocsType.PowerShell && string.IsNullOrWhiteSpace(options.HelpPath))
            throw new ArgumentException("HelpPath is required for PowerShell API docs.", nameof(options));
        if (string.IsNullOrWhiteSpace(options.OutputPath))
            throw new ArgumentException("OutputPath is required.", nameof(options));

        var xmlPath = xmlPaths.FirstOrDefault() ?? string.Empty;
        var helpPath = options.Type == ApiDocsType.PowerShell && !string.IsNullOrWhiteSpace(options.HelpPath)
            ? Path.GetFullPath(options.HelpPath)
            : string.Empty;
        var outputPath = Path.GetFullPath(options.OutputPath);
        Directory.CreateDirectory(outputPath);
        var previousTypeSlugs = ReadExistingApiTypeSlugs(outputPath);

        var warnings = new List<string>();
        if (options.Type == ApiDocsType.CSharp)
        {
            foreach (var missingXmlPath in xmlPaths.Where(static path => !File.Exists(path)))
                warnings.Add($"XML docs not found: {missingXmlPath}");
        }
        if (options.Type == ApiDocsType.PowerShell && !File.Exists(helpPath) && !Directory.Exists(helpPath))
            warnings.Add($"PowerShell help not found: {helpPath}");

        var assemblyPaths = options.Type == ApiDocsType.CSharp
            ? ResolveCSharpAssemblyPaths(options)
            : Array.Empty<string>();
        if (options.SourceMemberCoverageScope.Trim().Equals("assembly", StringComparison.OrdinalIgnoreCase) && assemblyPaths.Length == 0)
            throw new ArgumentException("SourceMemberCoverageScope 'assembly' requires AssemblyPath or AssemblyPaths to establish member ownership.", nameof(options));
        Assembly? assembly = null;
        ApiDocsAssemblyLoadContext? assemblyContext = null;
        var assemblies = new List<Assembly>();
        var assembliesByName = new Dictionary<string, Assembly>(StringComparer.OrdinalIgnoreCase);
        var assemblyPathsByName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (assemblyPaths.Length > 0)
        {
            var requestedAssemblyPath = assemblyPaths[0];
            foreach (var path in assemblyPaths)
                if (!File.Exists(path))
                    throw new FileNotFoundException(
                        $"Configured API documentation assembly was not found: {path}", path);

            assembly = TryLoadAssembly(assemblyPaths, warnings, out assemblyContext);
            if (assembly is null)
                throw new InvalidOperationException(
                    $"Configured API documentation assembly could not be inspected: {requestedAssemblyPath}. {warnings.LastOrDefault()}");
            assemblies.Add(assembly);
            assembliesByName.Add(assembly.GetName().Name!, assembly);
            assemblyPathsByName.Add(assembly.GetName().Name!, requestedAssemblyPath);
        }

        using var assemblyContextScope = assemblyContext;
        if (assemblyContext is not null)
        {
            foreach (var additionalPath in assemblyPaths.Skip(1))
            {
                using var additionalStream = new MemoryStream(File.ReadAllBytes(additionalPath), writable: false);
                var additional = assemblyContext.LoadFromStream(additionalStream);
                if (!assembliesByName.TryAdd(additional.GetName().Name!, additional))
                    throw new InvalidOperationException($"Duplicate API documentation assembly: {additional.GetName().Name}");
                assemblies.Add(additional);
                assemblyPathsByName.Add(additional.GetName().Name!, additionalPath);
            }
        }

        var apiDoc = options.Type == ApiDocsType.PowerShell
            ? ParsePowerShellHelp(helpPath, warnings, options)
            : ParseXmlDocuments(xmlPaths, assembliesByName, assemblyPathsByName, options, warnings);
        if (options.Type == ApiDocsType.CSharp && assembly is null)
            warnings.Add("XML-only API documentation does not verify public accessibility. Supply AssemblyPath or AssemblyPaths to restrict the reference to the public assembly surface.");
        var usedReflectionFallback = false;
        if (options.Type == ApiDocsType.CSharp && assembly is not null && options.IncludeUndocumentedTypes)
        {
            var beforeCount = apiDoc.Types.Count;
            foreach (var current in assemblies)
                PopulateFromAssembly(apiDoc, current);
            usedReflectionFallback = apiDoc.Types.Count > beforeCount;
            if (apiDoc.Types.Count == 0)
                warnings.Add("Reflection fallback produced 0 public types.");
        }
        else if (options.Type == ApiDocsType.CSharp && apiDoc.Types.Count == 0 && assembly is null && !string.IsNullOrWhiteSpace(options.AssemblyPath))
        {
            warnings.Add("Reflection fallback unavailable (assembly could not be loaded).");
        }

        if (options.Type == ApiDocsType.CSharp && assembly is not null)
        {
            foreach (var current in assemblies)
                EnrichFromAssembly(apiDoc, current, options, warnings,
                    assemblyPathsByName[current.GetName().Name!]);
            RestrictToPublicAssemblySurface(apiDoc, assemblies);
        }
        var assemblyName = apiDoc.AssemblyName;
        var assemblyVersion = apiDoc.AssemblyVersion;

        if (options.Type == ApiDocsType.CSharp && assemblyPaths.Length > 0 && File.Exists(assemblyPaths[0]))
        {
            try
            {
                var assemblyNameInfo = System.Reflection.AssemblyName.GetAssemblyName(assemblyPaths[0]);
                if (!string.IsNullOrWhiteSpace(assemblyNameInfo.Name))
                    assemblyName = assemblyNameInfo.Name;
                if (assemblyNameInfo.Version is not null)
                    assemblyVersion = assemblyNameInfo.Version.ToString();
            }
            catch (Exception ex)
            {
                warnings.Add($"Assembly inspection failed: {Path.GetFileName(assemblyPaths[0])} ({ex.GetType().Name}: {ex.Message})");
                Trace.TraceWarning($"Assembly inspection failed: {assemblyPaths[0]} ({ex.GetType().Name}: {ex.Message})");
            }
        }

        var types = apiDoc.Types.Values
            .Where(t => ShouldIncludeType(t, options))
            .OrderBy(t => t.FullName, StringComparer.OrdinalIgnoreCase)
            .ToList();
        EnsureUniqueTypeSlugs(types);
        RemoveStaleApiTypeArtifacts(outputPath, previousTypeSlugs, types);
        var typeDisplayNames = BuildTypeDisplayNameMap(types, options, warnings);
        var typeAliasMap = BuildTypeAliasMap(types, typeDisplayNames);
        var typeUsageMap = BuildTypeUsageMap(types);
        var typeRelatedContentMap = BuildTypeRelatedContentMap(types, options, warnings);
        var suiteJson = BuildApiSuiteJson(options, options.BaseUrl);

        ValidateSourceUrlPatternConsistency(options, types, warnings);
        ValidateConfiguredQuickStartTypes(types, options, warnings);
        ValidateDuplicateMemberSignatures(types, warnings);
        AppendGitFreshnessMetadata(types, options);

        var index = new Dictionary<string, object?>
        {
            ["title"] = options.Title,
            ["generatedAtUtc"] = DateTime.UtcNow.ToString("O"),
            ["suite"] = suiteJson,
            ["assembly"] = new Dictionary<string, object?>
            {
                ["assemblyName"] = assemblyName ?? string.Empty,
                ["assemblyVersion"] = assemblyVersion
            },
            ["typeCount"] = types.Count,
            ["types"] = types.Select(t =>
            {
                var displayName = ResolveTypeDisplayName(t, typeDisplayNames);
                var aliases = GetTypeAliases(t, displayName, typeAliasMap);
                return new Dictionary<string, object?>
                {
                    ["name"] = t.Name,
                    ["displayName"] = displayName,
                    ["aliases"] = aliases,
                    ["fullName"] = t.FullName,
                    ["namespace"] = t.Namespace,
                    ["kind"] = t.Kind,
                    ["freshness"] = BuildFreshnessJson(t.Freshness, options),
                    ["slug"] = t.Slug,
                    ["summary"] = t.Summary,
                    ["typeParameters"] = t.TypeParameters.Select(tp => new Dictionary<string, object?>
                    {
                        ["name"] = tp.Name,
                        ["summary"] = tp.Summary
                    }).ToList()
                };
            }).ToList()
        };

        var indexPath = Path.Combine(outputPath, "index.json");
        WriteJson(indexPath, index);
        WriteMemberSearchCatalog(outputPath, options, types);

        var search = types.Select(t =>
        {
            var displayName = ResolveTypeDisplayName(t, typeDisplayNames);
            var aliases = GetTypeAliases(t, displayName, typeAliasMap);
            return new Dictionary<string, object?>
            {
                ["suite"] = suiteJson,
                ["title"] = t.FullName,
                ["displayName"] = displayName,
                ["aliases"] = aliases,
                ["summary"] = t.Summary ?? string.Empty,
                ["kind"] = t.Kind,
                ["assembly"] = t.Assembly ?? assemblyName ?? string.Empty,
                ["packageId"] = options.PackageId ?? t.Assembly ?? assemblyName ?? string.Empty,
                ["namespace"] = t.Namespace,
                ["freshness"] = BuildFreshnessJson(t.Freshness, options),
                ["slug"] = t.Slug,
                ["url"] = $"{options.BaseUrl.TrimEnd('/')}/types/{t.Slug}.json"
            };
        }).ToList();

        var searchPath = Path.Combine(outputPath, "search.json");
        WriteJson(searchPath, search);

        var typesDir = Path.Combine(outputPath, "types");
        Directory.CreateDirectory(typesDir);
        foreach (var type in types)
        {
            var displayName = ResolveTypeDisplayName(type, typeDisplayNames);
            var aliases = GetTypeAliases(type, displayName, typeAliasMap);
            typeUsageMap.TryGetValue(type.FullName, out var usage);
            typeRelatedContentMap.TryGetValue(type.FullName, out var relatedContent);
            var typeModel = new Dictionary<string, object?>
            {
                ["name"] = type.Name,
                ["displayName"] = displayName,
                ["aliases"] = aliases,
                ["commandAliases"] = type.Aliases,
                ["fullName"] = type.FullName,
                ["namespace"] = type.Namespace,
                ["inputTypes"] = type.InputTypes,
                ["outputTypes"] = type.OutputTypes,
                ["assembly"] = type.Assembly,
                ["source"] = BuildSourceJson(type.Source),
                ["freshness"] = BuildFreshnessJson(type.Freshness, options),
                ["baseType"] = type.BaseType,
                ["interfaces"] = type.Interfaces,
                ["attributes"] = type.Attributes,
                ["kind"] = type.Kind,
                ["slug"] = type.Slug,
                ["suite"] = suiteJson,
                ["isStatic"] = type.IsStatic,
                ["isAbstract"] = type.IsAbstract,
                ["isSealed"] = type.IsSealed,
                ["summary"] = type.Summary,
                ["remarks"] = type.Remarks,
                ["typeParameters"] = type.TypeParameters.Select(tp => new Dictionary<string, object?>
                {
                    ["name"] = tp.Name,
                    ["summary"] = tp.Summary
                }).ToList(),
                ["usage"] = BuildUsageJson(usage, options.BaseUrl, typeDisplayNames),
                ["relatedContent"] = BuildRelatedContentJson(relatedContent),
                ["examples"] = SerializeExamples(type.Examples),
                ["seeAlso"] = type.SeeAlso,
                ["methods"] = type.Methods.Select(m => new Dictionary<string, object?>
                {
                    ["name"] = m.Name,
                    ["displayName"] = m.DisplayName,
                    ["summary"] = m.Summary,
                    ["kind"] = m.Kind,
                    ["parameterSetName"] = m.ParameterSetName,
                    ["includesCommonParameters"] = m.IncludesCommonParameters,
                    ["signature"] = m.Signature,
                    ["returnType"] = m.ReturnType,
                    ["declaringType"] = m.DeclaringType,
                    ["source"] = BuildSourceJson(m.Source),
                    ["isInherited"] = m.IsInherited,
                    ["isStatic"] = m.IsStatic,
                    ["access"] = m.Access,
                    ["modifiers"] = m.Modifiers,
                    ["isConstructor"] = m.IsConstructor,
                    ["isExtension"] = m.IsExtension,
                    ["attributes"] = m.Attributes,
                    ["returns"] = m.Returns,
                    ["value"] = m.Value,
                    ["valueSummary"] = m.ValueSummary,
                    ["typeParameters"] = m.TypeParameters.Select(tp => new Dictionary<string, object?>
                    {
                        ["name"] = tp.Name,
                        ["summary"] = tp.Summary
                    }).ToList(),
                    ["relatedContent"] = relatedContent is not null && relatedContent.MemberEntries.TryGetValue(m, out var methodRelatedContent)
                        ? SerializeRelatedContentEntries(methodRelatedContent)
                        : new List<Dictionary<string, object?>>(),
                    ["examples"] = SerializeExamples(m.Examples),
                    ["exceptions"] = m.Exceptions.Select(ex => new Dictionary<string, object?>
                    {
                        ["type"] = ex.Type,
                        ["summary"] = ex.Summary
                    }).ToList(),
                    ["seeAlso"] = m.SeeAlso,
                    ["parameters"] = m.Parameters.Select(p => new Dictionary<string, object?>
                    {
                        ["name"] = p.Name,
                        ["type"] = p.Type,
                        ["summary"] = p.Summary,
                        ["aliases"] = p.Aliases,
                        ["possibleValues"] = p.PossibleValues,
                        ["isOptional"] = p.IsOptional,
                        ["defaultValue"] = p.DefaultValue,
                        ["position"] = p.Position,
                        ["pipelineInput"] = p.PipelineInput
                    }).ToList()
                }).ToList(),
                ["constructors"] = type.Constructors.Select(m => new Dictionary<string, object?>
                {
                    ["name"] = m.Name,
                    ["displayName"] = m.DisplayName,
                    ["summary"] = m.Summary,
                    ["kind"] = m.Kind,
                    ["signature"] = m.Signature,
                    ["returnType"] = m.ReturnType,
                    ["declaringType"] = m.DeclaringType,
                    ["source"] = BuildSourceJson(m.Source),
                    ["isInherited"] = m.IsInherited,
                    ["isStatic"] = m.IsStatic,
                    ["access"] = m.Access,
                    ["modifiers"] = m.Modifiers,
                    ["isConstructor"] = m.IsConstructor,
                    ["attributes"] = m.Attributes,
                    ["returns"] = m.Returns,
                    ["value"] = m.Value,
                    ["valueSummary"] = m.ValueSummary,
                    ["typeParameters"] = m.TypeParameters.Select(tp => new Dictionary<string, object?>
                    {
                        ["name"] = tp.Name,
                        ["summary"] = tp.Summary
                    }).ToList(),
                    ["relatedContent"] = relatedContent is not null && relatedContent.MemberEntries.TryGetValue(m, out var constructorRelatedContent)
                        ? SerializeRelatedContentEntries(constructorRelatedContent)
                        : new List<Dictionary<string, object?>>(),
                    ["examples"] = SerializeExamples(m.Examples),
                    ["exceptions"] = m.Exceptions.Select(ex => new Dictionary<string, object?>
                    {
                        ["type"] = ex.Type,
                        ["summary"] = ex.Summary
                    }).ToList(),
                    ["seeAlso"] = m.SeeAlso,
                    ["parameters"] = m.Parameters.Select(p => new Dictionary<string, object?>
                    {
                        ["name"] = p.Name,
                        ["type"] = p.Type,
                        ["summary"] = p.Summary,
                        ["aliases"] = p.Aliases,
                        ["possibleValues"] = p.PossibleValues,
                        ["isOptional"] = p.IsOptional,
                        ["defaultValue"] = p.DefaultValue,
                        ["position"] = p.Position,
                        ["pipelineInput"] = p.PipelineInput
                    }).ToList()
                }).ToList(),
                ["properties"] = type.Properties.Select(p => new Dictionary<string, object?>
                {
                    ["name"] = p.Name,
                    ["displayName"] = p.DisplayName,
                    ["summary"] = p.Summary,
                    ["kind"] = p.Kind,
                    ["signature"] = string.IsNullOrWhiteSpace(p.Signature)
                        ? BuildSignature(p, "Properties")
                        : p.Signature,
                    ["returnType"] = p.ReturnType,
                    ["declaringType"] = p.DeclaringType,
                    ["source"] = BuildSourceJson(p.Source),
                    ["isInherited"] = p.IsInherited,
                    ["isStatic"] = p.IsStatic,
                    ["access"] = p.Access,
                    ["modifiers"] = p.Modifiers,
                    ["valueSummary"] = p.ValueSummary,
                    ["relatedContent"] = relatedContent is not null && relatedContent.MemberEntries.TryGetValue(p, out var propertyRelatedContent)
                        ? SerializeRelatedContentEntries(propertyRelatedContent)
                        : new List<Dictionary<string, object?>>(),
                    ["examples"] = SerializeExamples(p.Examples),
                    ["exceptions"] = p.Exceptions.Select(ex => new Dictionary<string, object?>
                    {
                        ["type"] = ex.Type,
                        ["summary"] = ex.Summary
                    }).ToList(),
                    ["seeAlso"] = p.SeeAlso,
                    ["parameters"] = p.Parameters.Select(parameter => new Dictionary<string, object?>
                    {
                        ["name"] = parameter.Name,
                        ["type"] = parameter.Type,
                        ["summary"] = parameter.Summary,
                        ["aliases"] = parameter.Aliases,
                        ["possibleValues"] = parameter.PossibleValues,
                        ["isOptional"] = parameter.IsOptional,
                        ["defaultValue"] = parameter.DefaultValue,
                        ["position"] = parameter.Position,
                        ["pipelineInput"] = parameter.PipelineInput
                    }).ToList()
                }).ToList(),
                ["fields"] = type.Fields.Select(f => new Dictionary<string, object?>
                {
                    ["name"] = f.Name,
                    ["displayName"] = f.DisplayName,
                    ["summary"] = f.Summary,
                    ["kind"] = f.Kind,
                    ["signature"] = f.Signature,
                    ["returnType"] = f.ReturnType,
                    ["declaringType"] = f.DeclaringType,
                    ["source"] = BuildSourceJson(f.Source),
                    ["isInherited"] = f.IsInherited,
                    ["isStatic"] = f.IsStatic,
                    ["access"] = f.Access,
                    ["modifiers"] = f.Modifiers,
                    ["value"] = f.Value,
                    ["valueSummary"] = f.ValueSummary,
                    ["relatedContent"] = relatedContent is not null && relatedContent.MemberEntries.TryGetValue(f, out var fieldRelatedContent)
                        ? SerializeRelatedContentEntries(fieldRelatedContent)
                        : new List<Dictionary<string, object?>>(),
                    ["examples"] = SerializeExamples(f.Examples),
                    ["exceptions"] = f.Exceptions.Select(ex => new Dictionary<string, object?>
                    {
                        ["type"] = ex.Type,
                        ["summary"] = ex.Summary
                    }).ToList(),
                    ["seeAlso"] = f.SeeAlso
                }).ToList(),
                ["events"] = type.Events.Select(e => new Dictionary<string, object?>
                {
                    ["name"] = e.Name,
                    ["displayName"] = e.DisplayName,
                    ["summary"] = e.Summary,
                    ["kind"] = e.Kind,
                    ["signature"] = e.Signature,
                    ["returnType"] = e.ReturnType,
                    ["declaringType"] = e.DeclaringType,
                    ["source"] = BuildSourceJson(e.Source),
                    ["isInherited"] = e.IsInherited,
                    ["isStatic"] = e.IsStatic,
                    ["access"] = e.Access,
                    ["modifiers"] = e.Modifiers,
                    ["relatedContent"] = relatedContent is not null && relatedContent.MemberEntries.TryGetValue(e, out var eventRelatedContent)
                        ? SerializeRelatedContentEntries(eventRelatedContent)
                        : new List<Dictionary<string, object?>>(),
                    ["examples"] = SerializeExamples(e.Examples),
                    ["exceptions"] = e.Exceptions.Select(ex => new Dictionary<string, object?>
                    {
                        ["type"] = ex.Type,
                        ["summary"] = ex.Summary
                    }).ToList(),
                    ["seeAlso"] = e.SeeAlso
                }).ToList(),
                ["extensionMethods"] = type.ExtensionMethods.Select(m => new Dictionary<string, object?>
                {
                    ["name"] = m.Name,
                    ["displayName"] = m.DisplayName,
                    ["summary"] = m.Summary,
                    ["kind"] = m.Kind,
                    ["signature"] = m.Signature,
                    ["returnType"] = m.ReturnType,
                    ["declaringType"] = m.DeclaringType,
                    ["source"] = BuildSourceJson(m.Source),
                    ["isInherited"] = m.IsInherited,
                    ["isStatic"] = m.IsStatic,
                    ["access"] = m.Access,
                    ["modifiers"] = m.Modifiers,
                    ["isConstructor"] = m.IsConstructor,
                    ["isExtension"] = m.IsExtension,
                    ["attributes"] = m.Attributes,
                    ["returns"] = m.Returns,
                    ["value"] = m.Value,
                    ["valueSummary"] = m.ValueSummary,
                    ["typeParameters"] = m.TypeParameters.Select(tp => new Dictionary<string, object?>
                    {
                        ["name"] = tp.Name,
                        ["summary"] = tp.Summary
                    }).ToList(),
                    ["relatedContent"] = relatedContent is not null && relatedContent.MemberEntries.TryGetValue(m, out var extensionRelatedContent)
                        ? SerializeRelatedContentEntries(extensionRelatedContent)
                        : new List<Dictionary<string, object?>>(),
                    ["examples"] = SerializeExamples(m.Examples),
                    ["exceptions"] = m.Exceptions.Select(ex => new Dictionary<string, object?>
                    {
                        ["type"] = ex.Type,
                        ["summary"] = ex.Summary
                    }).ToList(),
                    ["seeAlso"] = m.SeeAlso,
                    ["parameters"] = m.Parameters.Select(p => new Dictionary<string, object?>
                    {
                        ["name"] = p.Name,
                        ["type"] = p.Type,
                        ["summary"] = p.Summary,
                        ["aliases"] = p.Aliases,
                        ["possibleValues"] = p.PossibleValues,
                        ["isOptional"] = p.IsOptional,
                        ["defaultValue"] = p.DefaultValue,
                        ["position"] = p.Position,
                        ["pipelineInput"] = p.PipelineInput
                    }).ToList()
                }).ToList()
            };

            var typePath = Path.Combine(typesDir, $"{type.Slug}.json");
            WriteJson(typePath, typeModel);
        }

        var format = (options.Format ?? "json").Trim().ToLowerInvariant();
        if (format is "hybrid" or "html" or "both")
        {
            GenerateHtml(outputPath, options, types, typeUsageMap, typeRelatedContentMap, warnings);
            ValidateCssContract(outputPath, options, typeUsageMap, typeRelatedContentMap, warnings);
        }

        AppendSourceCoverageWarnings(types, warnings);
        AppendRelatedContentCoverageWarnings(types, options, typeRelatedContentMap, warnings);
        AppendPowerShellExampleQualityWarnings(types, warnings);
        var documentedAssemblies = assemblies.Select(static input => input.GetName().Name!).ToHashSet(StringComparer.Ordinal);
        var coveragePath = WriteCoverageReport(outputPath, options, types, typeRelatedContentMap, assemblyName, assemblyVersion, documentedAssemblies, warnings);
        var xrefPath = WriteXrefMap(outputPath, options, types, assemblyName, assemblyVersion, warnings);
        var powerShellExampleMediaManifestPath = WritePowerShellExampleMediaManifest(outputPath, options, types, warnings);

        var normalizedWarnings = warnings
            .Where(static w => !string.IsNullOrWhiteSpace(w))
            .Select(NormalizeWarningCode)
            .ToArray();

        return new WebApiDocsResult
        {
            OutputPath = outputPath,
            IndexPath = indexPath,
            SearchPath = searchPath,
            TypesPath = typesDir,
            CoveragePath = coveragePath,
            XrefPath = xrefPath,
            PowerShellExampleMediaManifestPath = powerShellExampleMediaManifestPath,
            TypeCount = types.Count,
            UsedReflectionFallback = usedReflectionFallback,
            Warnings = normalizedWarnings
        };
    }

    private static List<Dictionary<string, object?>> SerializeExamples(IEnumerable<ApiExampleModel> examples)
    {
        if (examples is null)
            return new List<Dictionary<string, object?>>();

        var items = new List<Dictionary<string, object?>>();
        foreach (var example in examples)
        {
            if (example is null)
                continue;

            var payload = new Dictionary<string, object?>
            {
                ["kind"] = example.Kind,
                ["text"] = example.Text
            };

            if (!string.IsNullOrWhiteSpace(example.Origin))
                payload["origin"] = example.Origin;
            if (example.Media is not null)
            {
                payload["media"] = new Dictionary<string, object?>
                {
                    ["type"] = example.Media.Type,
                    ["url"] = example.Media.Url,
                    ["title"] = example.Media.Title,
                    ["alt"] = example.Media.Alt,
                    ["caption"] = example.Media.Caption,
                    ["posterUrl"] = example.Media.PosterUrl,
                    ["mimeType"] = example.Media.MimeType,
                    ["width"] = example.Media.Width,
                    ["height"] = example.Media.Height
                };
                if (example.Media.DarkUrl is not null)
                    ((Dictionary<string, object?>)payload["media"]!)["darkUrl"] = example.Media.DarkUrl;
                if (example.Media.Text is not null)
                    ((Dictionary<string, object?>)payload["media"]!)["text"] = example.Media.Text;
                if (example.Media.CapturedAtUtc is not null)
                    ((Dictionary<string, object?>)payload["media"]!)["capturedAtUtc"] = example.Media.CapturedAtUtc.Value.ToString("O");
                if (example.Media.SourceUpdatedAtUtc is not null)
                    ((Dictionary<string, object?>)payload["media"]!)["sourceUpdatedAtUtc"] = example.Media.SourceUpdatedAtUtc.Value.ToString("O");
            }

            items.Add(payload);
        }

        return items;
    }

    private static string NormalizeWarningCode(string warning)
    {
        if (string.IsNullOrWhiteSpace(warning))
            return string.Empty;

        var trimmed = warning.TrimStart();
        if (trimmed.StartsWith("[", StringComparison.Ordinal))
            return warning;

        if (trimmed.StartsWith("API docs nav required:", StringComparison.OrdinalIgnoreCase))
            return "[PFWEB.APIDOCS.NAV.REQUIRED] " + warning;

        if (trimmed.StartsWith("API docs CSS contract:", StringComparison.OrdinalIgnoreCase))
            return "[PFWEB.APIDOCS.CSS.CONTRACT] " + warning;

        if (trimmed.StartsWith("API docs: quickStartTypes", StringComparison.OrdinalIgnoreCase))
            return "[PFWEB.APIDOCS.QUICKSTART] " + warning;
        if (trimmed.StartsWith("API docs display names:", StringComparison.OrdinalIgnoreCase))
            return "[PFWEB.APIDOCS.DISPLAY] " + warning;
        if (trimmed.StartsWith("API docs member signatures:", StringComparison.OrdinalIgnoreCase))
            return "[PFWEB.APIDOCS.MEMBER.SIGNATURES] " + warning;
        if (trimmed.StartsWith("API docs coverage:", StringComparison.OrdinalIgnoreCase))
            return "[PFWEB.APIDOCS.COVERAGE] " + warning;
        if (trimmed.StartsWith("API docs xref:", StringComparison.OrdinalIgnoreCase))
            return "[PFWEB.APIDOCS.XREF] " + warning;
        if (trimmed.StartsWith("API docs related content:", StringComparison.OrdinalIgnoreCase))
            return "[PFWEB.APIDOCS.RELATED] " + warning;

        if (trimmed.StartsWith("API docs: using embedded header/footer", StringComparison.OrdinalIgnoreCase))
            return "[PFWEB.APIDOCS.NAV.FALLBACK] " + warning;

        if (trimmed.StartsWith("API docs nav:", StringComparison.OrdinalIgnoreCase))
            return "[PFWEB.APIDOCS.NAV] " + warning;

        if (trimmed.StartsWith("API docs:", StringComparison.OrdinalIgnoreCase))
            return "[PFWEB.APIDOCS] " + warning;

        if (trimmed.StartsWith("XML docs not found:", StringComparison.OrdinalIgnoreCase))
            return "[PFWEB.APIDOCS.INPUT.XML] " + warning;

        if (trimmed.StartsWith("XML-only API documentation does not verify public accessibility.", StringComparison.OrdinalIgnoreCase))
            return "[PFWEB.APIDOCS.INPUT.ACCESSIBILITY] " + warning;

        if (trimmed.StartsWith("PowerShell help not found:", StringComparison.OrdinalIgnoreCase))
            return "[PFWEB.APIDOCS.INPUT.HELP] " + warning;

        if (trimmed.StartsWith("Assembly not found:", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("Assembly load failed:", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("Assembly inspection failed:", StringComparison.OrdinalIgnoreCase))
            return "[PFWEB.APIDOCS.INPUT.ASSEMBLY] " + warning;

        if (trimmed.StartsWith("Reflection fallback", StringComparison.OrdinalIgnoreCase))
            return "[PFWEB.APIDOCS.REFLECTION] " + warning;

        if (trimmed.StartsWith("Source links disabled:", StringComparison.OrdinalIgnoreCase))
            return "[PFWEB.APIDOCS.SOURCE] " + warning;
        if (trimmed.StartsWith("SourceUrlPattern repo", StringComparison.OrdinalIgnoreCase))
            return "[PFWEB.APIDOCS.SOURCE] " + warning;
        if (trimmed.StartsWith("API docs source coverage:", StringComparison.OrdinalIgnoreCase))
            return "[PFWEB.APIDOCS.SOURCE] " + warning;
        if (trimmed.StartsWith("API docs source:", StringComparison.OrdinalIgnoreCase))
            return "[PFWEB.APIDOCS.SOURCE] " + warning;
        if (trimmed.StartsWith("API docs PowerShell coverage:", StringComparison.OrdinalIgnoreCase))
            return "[PFWEB.APIDOCS.POWERSHELL] " + warning;

        if (trimmed.StartsWith("Failed to parse PowerShell help:", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("Multiple PowerShell help files found", StringComparison.OrdinalIgnoreCase))
            return "[PFWEB.APIDOCS.POWERSHELL] " + warning;

        return warning;
    }
}
