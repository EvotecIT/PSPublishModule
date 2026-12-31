namespace PowerForge;

/// <summary>
/// Describes the packages built into a published program: a CycloneDX component list and their license texts.
/// Both come from the restored packages, so they follow every dependency update.
/// </summary>
public sealed class DotNetPublishComponentOptions
{
    /// <summary>
    /// Optional CycloneDX JSON file to write, relative to the publish output, for example <c>mytool.cdx.json</c>.
    /// </summary>
    public string? ComponentListPath { get; set; }

    /// <summary>
    /// Optional folder for the license texts, relative to the publish output, for example <c>licenses</c>.
    /// Each package gets its own folder, and <c>PACKAGES.md</c> lists them.
    /// </summary>
    public string? LicensesPath { get; set; }

    /// <summary>
    /// License texts for packages that don't contain one. Keys are package IDs or SPDX license expressions, values are
    /// files relative to the project root. For an expression, the package's copyright line is written above the text.
    /// Publishing fails when a package has no license text and none is configured here.
    /// </summary>
    public Dictionary<string, string>? LicenseTexts { get; set; }
}
