namespace PowerForge;

/// <summary>
/// Configuration segment that describes legacy .NET library build settings.
/// </summary>
public sealed class ConfigurationBuildLibrariesSegment : IConfigurationSegment
{
    /// <inheritdoc />
    public string Type => "BuildLibraries";

    /// <summary>
    /// BuildLibraries configuration payload.
    /// </summary>
    public BuildLibrariesConfiguration BuildLibraries { get; set; } = new();
}

/// <summary>
/// BuildLibraries configuration payload for <see cref="ConfigurationBuildLibrariesSegment"/>.
/// </summary>
public sealed class BuildLibrariesConfiguration
{
    /// <summary>Enables library build.</summary>
    public bool? Enable { get; set; }

    /// <summary>.NET build configuration (e.g., Release or Debug).</summary>
    public string? Configuration { get; set; }

    /// <summary>Target frameworks to build/publish.</summary>
    public string[]? Framework { get; set; }

    /// <summary>.NET project name (legacy field).</summary>
    public string? ProjectName { get; set; }

    /// <summary>Exclude the main library when copying output.</summary>
    public bool? ExcludeMainLibrary { get; set; }

    /// <summary>Optional filter for excluding libraries.</summary>
    public string[]? ExcludeLibraryFilter { get; set; }

    /// <summary>Library names to ignore on load (legacy).</summary>
    public string[]? IgnoreLibraryOnLoad { get; set; }

    /// <summary>Binary module name (legacy).</summary>
    public string[]? BinaryModule { get; set; }

    /// <summary>Handle assemblies with the same name (legacy).</summary>
    public bool? HandleAssemblyWithSameName { get; set; }

    /// <summary>Use line-by-line Add-Type (legacy).</summary>
    public bool? NETLineByLineAddType { get; set; }

    /// <summary>Path to the .NET project (legacy key: NETProjectPath).</summary>
    public string? NETProjectPath { get; set; }

    /// <summary>Disable cmdlet scan for binary modules (legacy).</summary>
    public bool? BinaryModuleCmdletScanDisabled { get; set; }

    /// <summary>Search class used for cmdlet scan (legacy).</summary>
    public string? SearchClass { get; set; }

    /// <summary>Generate documentation for binary modules (legacy).</summary>
    public bool? NETBinaryModuleDocumentation { get; set; }

    /// <summary>Handle runtimes folder when copying libraries.</summary>
    public bool? HandleRuntimes { get; set; }

    private Dictionary<string, string>? _desktopDependencyAssetFrameworks;

    /// <summary>Explicit NuGet package IDs mapped to Desktop asset TFMs; null leaves previous configuration unchanged.</summary>
    public Dictionary<string, string>? DesktopDependencyAssetFrameworks
    {
        get => _desktopDependencyAssetFrameworks;
        set => _desktopDependencyAssetFrameworks = value is null ? null : new(value, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Load the binary module and its dependencies through a custom AssemblyLoadContext on PowerShell Core.</summary>
    public bool? UseAssemblyLoadContext { get; set; }

    /// <summary>Exact assembly simple names shared process-wide; empty preserves private dependency loading.</summary>
    public string[]? SharedAssemblies { get; set; }

    /// <summary>Subset of shared names to preload before the binary data host. Other shared assemblies remain lazy.</summary>
    public string[]? PreloadSharedAssemblies { get; set; }

    /// <summary>
    /// Lowest PowerShell 7 release the module supports, such as "7.6". Empty derives it from the lowest .NET Core target
    /// framework (net8.0 is 7.4, net10.0 is 7.6); the generated bootstrapper stops with a clear message on older releases.
    /// Only binary modules get the check, and a module with a netstandard payload gets no derived one.
    /// </summary>
    public string? MinimumCorePowerShellVersion { get; set; }

    /// <summary>Legacy alias for <see cref="UseAssemblyLoadContext"/>.</summary>
    public bool? NETAssemblyLoadContext { get; set; }

    /// <summary>Generate source-module development bootstrapper logic for local binary build outputs.</summary>
    public bool? DevelopmentBinaries { get; set; }

    /// <summary>Legacy .NET build alias for <see cref="DevelopmentBinaries"/>.</summary>
    public bool? NETDevelopmentBinaries { get; set; }

    /// <summary>Controls when the generated source bootstrapper loads local development binaries.</summary>
    public ModuleDevelopmentBinaryMode? DevelopmentBinariesMode { get; set; }

    /// <summary>Legacy .NET build alias for <see cref="DevelopmentBinariesMode"/>.</summary>
    public ModuleDevelopmentBinaryMode? NETDevelopmentBinariesMode { get; set; }

    /// <summary>Optional root folder that contains configuration/framework development binary outputs.</summary>
    public string? DevelopmentBinariesPath { get; set; }

    /// <summary>Legacy .NET build alias for <see cref="DevelopmentBinariesPath"/>.</summary>
    public string? NETDevelopmentBinariesPath { get; set; }

    /// <summary>Optional environment variable used when <see cref="DevelopmentBinariesMode"/> is Environment.</summary>
    public string? DevelopmentBinariesEnvironmentVariable { get; set; }

    /// <summary>Legacy .NET build alias for <see cref="DevelopmentBinariesEnvironmentVariable"/>.</summary>
    public string? NETDevelopmentBinariesEnvironmentVariable { get; set; }

    /// <summary>Optional environment variable that chooses the development build configuration.</summary>
    public string? DevelopmentConfigurationEnvironmentVariable { get; set; }

    /// <summary>Legacy .NET build alias for <see cref="DevelopmentConfigurationEnvironmentVariable"/>.</summary>
    public string? NETDevelopmentConfigurationEnvironmentVariable { get; set; }

    /// <summary>Controls how the source PSM1 is maintained when development binary bootstrapping is enabled.</summary>
    public ModuleDevelopmentSourceBootstrapperMode? DevelopmentSourceBootstrapperMode { get; set; }

    /// <summary>Legacy .NET build alias for <see cref="DevelopmentSourceBootstrapperMode"/>.</summary>
    public ModuleDevelopmentSourceBootstrapperMode? NETDevelopmentSourceBootstrapperMode { get; set; }

    /// <summary>Controls optional PowerShell type accelerator exposure for assemblies loaded in the module AssemblyLoadContext.</summary>
    public AssemblyTypeAcceleratorExportMode? AssemblyTypeAcceleratorMode { get; set; }

    /// <summary>Legacy .NET build alias for <see cref="AssemblyTypeAcceleratorMode"/>.</summary>
    public AssemblyTypeAcceleratorExportMode? NETAssemblyTypeAcceleratorMode { get; set; }

    /// <summary>Fully-qualified type names to expose as PowerShell type accelerators from the module AssemblyLoadContext.</summary>
    public string[]? AssemblyTypeAccelerators { get; set; }

    /// <summary>Legacy .NET build alias for <see cref="AssemblyTypeAccelerators"/>.</summary>
    public string[]? NETAssemblyTypeAccelerators { get; set; }

    /// <summary>Assembly simple names whose public types may be exposed as PowerShell type accelerators when assembly mode is enabled.</summary>
    public string[]? AssemblyTypeAcceleratorAssemblies { get; set; }

    /// <summary>Legacy .NET build alias for <see cref="AssemblyTypeAcceleratorAssemblies"/>.</summary>
    public string[]? NETAssemblyTypeAcceleratorAssemblies { get; set; }

    /// <summary>Adds a precompiled ReadyToRun payload per runtime identifier for PowerShell 7 hosts.</summary>
    public bool? ReadyToRun { get; set; }

    /// <summary>Target framework of the ReadyToRun payloads (defaults to net10.0).</summary>
    public string? ReadyToRunFramework { get; set; }

    /// <summary>Runtime identifiers that get a ReadyToRun payload (defaults to win-x64).</summary>
    public string[]? ReadyToRunRuntimeIdentifiers { get; set; }

    /// <summary>Assemblies the ReadyToRun payloads precompile (defaults to the module's own assemblies).</summary>
    public ModuleReadyToRunScope? ReadyToRunScope { get; set; }

    /// <summary>Do not copy libraries recursively (legacy).</summary>
    public bool? NETDoNotCopyLibrariesRecursively { get; set; }
}

/// <summary>
/// Controls how PowerForge exposes types loaded in a module-scoped AssemblyLoadContext to PowerShell callers.
/// </summary>
public enum AssemblyTypeAcceleratorExportMode
{
    /// <summary>Do not register type accelerators for ALC-loaded dependency types.</summary>
    None = 0,

    /// <summary>Register only explicitly configured fully-qualified type names.</summary>
    AllowList = 1,

    /// <summary>
    /// Register all public types from explicitly configured assemblies, plus any explicitly configured type names.
    /// </summary>
    Assembly = 2,

    /// <summary>
    /// Register public enum types from explicitly configured assemblies, plus any explicitly configured type names.
    /// </summary>
    Enums = 3
}
