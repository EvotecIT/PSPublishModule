namespace PowerForge.Web;

/// <summary>
/// Exposes a benchmark evidence catalog to templates as a comparison view, under <c>data.&lt;Name&gt;</c>.
/// </summary>
/// <remarks>
/// The view is built at build time by <see cref="PowerForge.BenchmarkComparisonViewBuilder"/> from the catalog
/// and the result files beside it: every comparison, every run, each contender and case side by side, with
/// relative times and the subject library against each competitor. Templates render it as plain HTML.
/// </remarks>
public sealed class BenchmarkEvidenceDataSpec
{
    /// <summary>Data key the view is published under, such as "benchmarks".</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Path to the evidence catalog (index.json), relative to the site root.</summary>
    public string Catalog { get; set; } = string.Empty;

    /// <summary>
    /// Optional site output directory, such as "data/benchmarks". When set, the build writes the view there as
    /// <c>index.json</c> plus one file per area, so pages can load an area's comparisons on demand.
    /// </summary>
    public string? Output { get; set; }

    /// <summary>
    /// When true, templates receive only the index (areas and comparison summaries) under <c>data.&lt;Name&gt;</c>;
    /// pages load full area data from <see cref="Output"/>. Requires <see cref="Output"/>.
    /// </summary>
    public bool IndexOnly { get; set; }

    /// <summary>
    /// When true, the build renders each area with the benchmark components as a small page under
    /// <c>_powerforge/fragments/benchmarks/&lt;name&gt;-&lt;hash&gt;/&lt;area&gt;.html</c>. The index component links to
    /// it and loads it when an area is opened. Off by default, so JSON-only publication renders nothing extra.
    /// </summary>
    public bool AreaFragments { get; set; }

    /// <summary>
    /// How pages get the component stylesheet and script. Defaults to <see cref="BenchmarkComponentAssets.Inject"/>.
    /// Every entry must use the same value.
    /// </summary>
    public BenchmarkComponentAssets? ComponentAssets { get; set; }
}

/// <summary>How pages that render a benchmark component get its stylesheet and script.</summary>
public enum BenchmarkComponentAssets
{
    /// <summary>The build links <c>assets/powerforge/benchmarks.v1.css</c> and <c>.js</c> into every page that renders a component.</summary>
    Inject,

    /// <summary>
    /// The build leaves pages alone so the site serves the files through its own bundle. The files are still written
    /// and area pages still link them.
    /// </summary>
    None,
}

/// <summary>Template engine limits.</summary>
public sealed class TemplateLimitsSpec
{
    /// <summary>
    /// Maximum loop iterations Scriban allows while rendering one template; 0 removes the limit.
    /// Scriban's default is 1000, which data-heavy pages such as benchmark tables exceed.
    /// </summary>
    public int? LoopLimit { get; set; }
}
