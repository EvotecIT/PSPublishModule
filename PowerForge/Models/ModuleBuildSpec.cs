namespace PowerForge;

/// <summary>
/// Typed specification for staging a module build (copy source to staging and build in staging).
/// </summary>
public sealed class ModuleBuildSpec
{
    /// <summary>Process-local transport for the release coordinator's finalized checkpoint fingerprint.</summary>
    internal const string PublicationCheckpointHashEnvironmentVariable = "POWERFORGE_MODULE_PUBLICATION_CHECKPOINT_SHA256";

    /// <summary>Expected checkpoint fingerprint supplied by the build that preceded release validation.</summary>
    internal string? PublicationCheckpointSha256 { get; set; }
    internal string? PreparedSourceManifestPath { get; set; }

    /// <summary>Locates the finalized publication checkpoint beside its persistent staging directory.</summary>
    internal static string GetPublicationCheckpointPath(string stagingPath)
        => Path.GetFullPath(stagingPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
           + ".powerforge-publication.json";

    /// <summary>Name of the module being built.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Path to the module source folder (repo working directory).</summary>
    public string SourcePath { get; set; } = string.Empty;

    /// <summary>
    /// Optional staging path. When null/empty, a temporary staging folder is generated.
    /// </summary>
    public string? StagingPath { get; set; }

    /// <summary>
    /// Reuses the existing contents of <see cref="StagingPath"/> instead of copying the source module again.
    /// Intended for a deferred publish pass over an output produced earlier in the same release.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool ReuseStaging { get; set; }

    /// <summary>
    /// Optional path to a .NET project (.csproj) to publish into the module. When null/empty, binary build is skipped.
    /// </summary>
    public string? CsprojPath { get; set; }

    /// <summary>
    /// When true, skips the configured .NET project build for this run and reuses the existing module binary payload.
    /// </summary>
    public bool SkipDotNetBuild { get; set; }

    /// <summary>Base module version used for manifest patching and install resolution.</summary>
    public string Version { get; set; } = "1.0.0";

    /// <summary>
    /// Optional prerelease override for this invocation. A non-null empty value explicitly clears
    /// a prerelease label inherited from the source manifest or a manifest segment.
    /// </summary>
    public string? PreReleaseTag { get; set; }

    /// <summary>Build configuration used for publishing (e.g., Release or Debug).</summary>
    public string Configuration { get; set; } = "Release";

    /// <summary>Target frameworks to publish (e.g., net472, net10.0).</summary>
    public string[] Frameworks { get; set; } = Array.Empty<string>();

    /// <summary>
    /// Additional local or remote NuGet sources used when publishing the module binary project.
    /// These sources are appended to the normal project restore sources.
    /// </summary>
    public string[] NuGetRestoreSources { get; set; } = Array.Empty<string>();

    /// <summary>Author value written to the manifest (when provided).</summary>
    public string? Author { get; set; }

    /// <summary>CompanyName value written to the manifest (when provided).</summary>
    public string? CompanyName { get; set; }

    /// <summary>Description value written to the manifest (when provided).</summary>
    public string? Description { get; set; }

    /// <summary>Tags written to the manifest PrivateData.PSData (when provided).</summary>
    public string[] Tags { get; set; } = Array.Empty<string>();

    /// <summary>IconUri written to the manifest PrivateData.PSData (when provided).</summary>
    public string? IconUri { get; set; }

    /// <summary>ProjectUri written to the manifest PrivateData.PSData (when provided).</summary>
    public string? ProjectUri { get; set; }

    /// <summary>
    /// Directory names excluded from staging copy (matched by directory name, not by path).
    /// </summary>
    public string[] ExcludeDirectories { get; set; } =
    {
        ".git", ".vs", ".vscode", "bin", "obj", "packages", "node_modules", "Artefacts", "Artifacts"
    };

    /// <summary>
    /// File names excluded from staging copy (matched by file name, not by path).
    /// </summary>
    public string[] ExcludeFiles { get; set; } = Array.Empty<string>();

    /// <summary>
    /// Optional assembly file names (for example: <c>My.Module.dll</c>) to scan for cmdlets/aliases when updating manifest exports.
    /// When empty, defaults to <c>&lt;Name&gt;.dll</c>.
    /// </summary>
    public string[] ExportAssemblies { get; set; } = Array.Empty<string>();

    /// <summary>
    /// When true, skips binary cmdlet/alias scanning and keeps existing manifest <c>CmdletsToExport</c>/<c>AliasesToExport</c> values.
    /// </summary>
    public bool DisableBinaryCmdletScan { get; set; }

    /// <summary>
    /// Optional module roots to scan for binary conflict advisories during build.
    /// When empty, the builder uses default local PowerShell module roots for warning-only checks.
    /// </summary>
    public string[] BinaryConflictSearchRoots { get; set; } = Array.Empty<string>();

    /// <summary>
    /// Declared module names that should be treated as higher-priority during binary conflict analysis.
    /// This helps distinguish true module dependency overlap from unrelated locally installed modules.
    /// </summary>
    public string[] BinaryConflictPriorityModuleNames { get; set; } = Array.Empty<string>();

    /// <summary>
    /// Optional project-root path used for writing human-readable binary conflict reports.
    /// </summary>
    public string? BinaryConflictReportRoot { get; set; }

    /// <summary>
    /// When true, scans installed module roots for binary conflict advisories immediately after staging.
    /// The normal module pipeline performs conflict validation as an explicit ordered validation step, so this is opt-in.
    /// </summary>
    public bool AnalyzeInstalledBinaryConflictsDuringBuild { get; set; }

    /// <summary>
    /// Optional filters used to exclude copied binary libraries by package id, target key, relative path, or file name.
    /// </summary>
    public string[] ExcludeLibraryFilter { get; set; } = Array.Empty<string>();

    /// <summary>
    /// Optional library file names that should be packaged but not loaded by the generated PowerShell bootstrapper.
    /// This is intended for native dependency DLLs that sit beside managed assemblies.
    /// </summary>
    public string[] IgnoreLibraryOnLoad { get; set; } = Array.Empty<string>();

    /// <summary>
    /// When true, copies only top-level published binaries and skips recursive runtime/native payload folders.
    /// </summary>
    public bool DoNotCopyLibrariesRecursively { get; set; }

    /// <summary>
    /// When true, the generated binary bootstrapper adds supported Windows runtime-native folders to PATH.
    /// Non-Windows platforms keep their default native library probing behavior.
    /// </summary>
    public bool HandleRuntimes { get; set; }

    private Dictionary<string, string> _desktopDependencyAssetFrameworks = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Explicit NuGet package IDs mapped to asset TFMs for .NET Framework Desktop publishing.</summary>
    public Dictionary<string, string> DesktopDependencyAssetFrameworks
    {
        get => _desktopDependencyAssetFrameworks;
        set => _desktopDependencyAssetFrameworks = value is null
            ? new(StringComparer.OrdinalIgnoreCase)
            : new(value, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// When true, the generated binary bootstrapper loads the binary module through a custom AssemblyLoadContext on
    /// PowerShell Core, isolating the module's managed dependency graph from other modules in the session.
    /// </summary>
    public bool UseAssemblyLoadContext { get; set; }

    /// <summary>
    /// Optional ReadyToRun payloads compiled per runtime identifier for PowerShell 7. Null or disabled builds the module
    /// exactly as before.
    /// </summary>
    public ModuleReadyToRunOptions? ReadyToRun { get; set; }

    /// <summary>Exact assembly simple names shared process-wide; empty preserves private dependency loading.</summary>
    public string[] SharedAssemblies { get; set; } = Array.Empty<string>();

    /// <summary>Subset of shared names to preload before the binary data host. Other shared assemblies remain lazy.</summary>
    public string[] PreloadSharedAssemblies { get; set; } = Array.Empty<string>();

    /// <summary>
    /// Lowest PowerShell 7 release the module supports, such as "7.6". Empty derives it from the lowest .NET Core target
    /// framework (net8.0 is 7.4, net10.0 is 7.6); the generated bootstrapper stops with a clear message on older releases.
    /// Only binary modules get the check, and a module with a netstandard payload gets no derived one.
    /// </summary>
    public string? MinimumCorePowerShellVersion { get; set; }

    /// <summary>
    /// Controls whether the checked-in source module bootstrapper should load binaries from local build output.
    /// Packaged/staged bootstrapper generation remains production-only.
    /// </summary>
    public ModuleDevelopmentBinaryMode DevelopmentBinariesMode { get; set; } = ModuleDevelopmentBinaryMode.Off;

    /// <summary>
    /// Optional root folder containing development binary outputs. When empty, PowerForge derives it from the .csproj path.
    /// </summary>
    public string? DevelopmentBinariesPath { get; set; }

    /// <summary>
    /// Optional environment variable used by Environment mode. Defaults to MODULE_USE_DEVELOPMENT_BINARIES.
    /// </summary>
    public string? DevelopmentBinariesEnvironmentVariable { get; set; }

    /// <summary>
    /// Optional environment variable used to choose the development build configuration. Defaults to MODULE_DEVELOPMENT_CONFIGURATION.
    /// </summary>
    public string? DevelopmentConfigurationEnvironmentVariable { get; set; }

    /// <summary>
    /// Controls how the source PSM1 is maintained when development binary bootstrapping is enabled.
    /// </summary>
    public ModuleDevelopmentSourceBootstrapperMode DevelopmentSourceBootstrapperMode { get; set; } =
        ModuleDevelopmentSourceBootstrapperMode.PreserveSingleFile;

    /// <summary>
    /// Controls optional type accelerator exposure for assemblies loaded in the module AssemblyLoadContext.
    /// </summary>
    public AssemblyTypeAcceleratorExportMode? AssemblyTypeAcceleratorMode { get; set; }

    /// <summary>
    /// Fully-qualified type names to expose as PowerShell type accelerators from the module AssemblyLoadContext.
    /// </summary>
    public string[] AssemblyTypeAccelerators { get; set; } = Array.Empty<string>();

    /// <summary>
    /// Assembly simple names whose public types may be exposed as PowerShell type accelerators when assembly mode is enabled.
    /// </summary>
    public string[] AssemblyTypeAcceleratorAssemblies { get; set; } = Array.Empty<string>();

    /// <summary>
    /// When true, keeps the staging directory after a successful build.
    /// </summary>
    public bool KeepStaging { get; set; }

    /// <summary>
    /// Explicit binary-build settings that require a resolvable .csproj path for this build.
    /// When populated and <see cref="CsprojPath"/> is empty, the builder should fail rather than reuse a stale Lib payload.
    /// </summary>
    public string[] CsprojRequiredReasons { get; set; } = Array.Empty<string>();

    /// <summary>
    /// When true, only refreshes the manifest (PSD1) and skips binary publish/merge operations.
    /// </summary>
    public bool RefreshManifestOnly { get; set; }

    /// <summary>
    /// Optional script-to-binary module compilation performed after the normal module staging and manifest phases.
    /// </summary>
    public PowerShellModuleCompilationConfiguration? PowerShellCompilation { get; set; }
}
