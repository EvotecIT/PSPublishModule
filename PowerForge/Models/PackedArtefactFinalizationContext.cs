namespace PowerForge;

/// <summary>
/// Describes a complete on-disk artefact layout immediately before final delivery.
/// </summary>
public sealed class PackedArtefactFinalizationContext
{
    // Exact promoted destinations from the builder's copy plan; separate from module payload files.
    internal string[] PromotedDeliveryFilePaths { get; set; } = System.Array.Empty<string>();

    // Unpacked module/script roots can retain unrelated files. Null keeps the isolated packed contract.
    internal string[]? FinalizationFilePaths { get; set; }
    internal string[] DependencyRoots { get; set; } = System.Array.Empty<string>();
    internal string[] FinalizationRoots { get; set; } = System.Array.Empty<string>();

    /// <summary>Kind of artefact whose completed layout is being finalized.</summary>
    public ArtefactType ArtefactType { get; }

    /// <summary>Root directory containing the layout to finalize.</summary>
    public string RootPath { get; }

    /// <summary>Full path to the primary module directory within <see cref="RootPath"/>.</summary>
    public string MainModulePath { get; }

    /// <summary>Full path to the primary module manifest, or an empty value for script artefacts.</summary>
    public string ManifestPath { get; }

    /// <summary>Primary executable module or script file within <see cref="MainModulePath"/>.</summary>
    public string EntryPointPath { get; }

    /// <summary>Final archive, script, or unpacked directory output path.</summary>
    public string OutputPath { get; internal set; }

    /// <summary>Write sidecars next to this pending output and return their paths for promotion.</summary>
    public string PendingOutputPath { get; }

    /// <summary>Primary module name.</summary>
    public string ModuleName { get; }

    /// <summary>Resolved module version, including the prerelease label when configured.</summary>
    public string Version { get; }

    /// <summary>Creates a packed artefact finalization context.</summary>
    public PackedArtefactFinalizationContext(
        string rootPath,
        string mainModulePath,
        string manifestPath,
        string outputPath,
        string moduleName,
        string version)
        : this(
            ArtefactType.Packed,
            rootPath,
            mainModulePath,
            manifestPath,
            manifestPath,
            outputPath,
            moduleName,
            version)
    {
    }

    /// <summary>Creates an artefact finalization context for a completed module or script layout.</summary>
    public PackedArtefactFinalizationContext(
        ArtefactType artefactType,
        string rootPath,
        string mainModulePath,
        string manifestPath,
        string entryPointPath,
        string outputPath,
        string moduleName,
        string version)
    {
        ArtefactType = artefactType;
        RootPath = rootPath;
        MainModulePath = mainModulePath;
        ManifestPath = manifestPath;
        EntryPointPath = entryPointPath;
        OutputPath = PendingOutputPath = outputPath;
        ModuleName = moduleName;
        Version = version;
    }
}
