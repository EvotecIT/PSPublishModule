namespace PowerForge;

internal enum PowerForgeReleaseAssetCategory
{
    Module,
    Package,
    Portable,
    Installer,
    Store,
    Tool,
    Metadata,
    Other
}

internal sealed class PowerForgeReleaseAssetEntry
{
    public string Path { get; set; } = string.Empty;

    public PowerForgeReleaseAssetCategory Category { get; set; }

    public string? Source { get; set; }

    public string? Target { get; set; }

    public string? PackageId { get; set; }

    public string? Version { get; set; }

    public string? Runtime { get; set; }

    public string? Framework { get; set; }

    public string? Style { get; set; }

    public string? BundleId { get; set; }

    public string? RelativeStagePath { get; set; }

    public string? StagedPath { get; set; }

    internal string? StagedSha256 { get; set; }

    public bool IsFinalPackageOutput { get; set; }
}
