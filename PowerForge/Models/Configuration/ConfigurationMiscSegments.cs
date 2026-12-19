namespace PowerForge;

/// <summary>
/// Configuration segment that defines placeholder replacements.
/// </summary>
public sealed class ConfigurationPlaceHolderSegment : IConfigurationSegment
{
    /// <inheritdoc />
    public string Type => "PlaceHolder";

    /// <summary>Placeholder replacement configuration payload.</summary>
    public PlaceHolderReplacement Configuration { get; set; } = new();
}

/// <summary>
/// Placeholder replacement configuration payload.
/// </summary>
public sealed class PlaceHolderReplacement
{
    /// <summary>The string to find in script/module content.</summary>
    public string Find { get; set; } = string.Empty;

    /// <summary>The string to replace the Find string with.</summary>
    public string Replace { get; set; } = string.Empty;
}

/// <summary>
/// Configuration segment that defines placeholder build options.
/// </summary>
public sealed class ConfigurationPlaceHolderOptionSegment : IConfigurationSegment
{
    /// <inheritdoc />
    public string Type => "PlaceHolderOption";

    /// <summary>Placeholder option payload.</summary>
    public PlaceHolderOptionConfiguration PlaceHolderOption { get; set; } = new();
}

/// <summary>
/// Placeholder option payload for <see cref="ConfigurationPlaceHolderOptionSegment"/>.
/// </summary>
public sealed class PlaceHolderOptionConfiguration
{
    /// <summary>When true, skips built-in replacements during build.</summary>
    public bool SkipBuiltinReplacements { get; set; }
}

/// <summary>
/// Configuration segment that describes import-module behavior.
/// </summary>
public sealed class ConfigurationImportModulesSegment : IConfigurationSegment
{
    /// <inheritdoc />
    public string Type => "ImportModules";

    /// <summary>Import configuration payload.</summary>
    public ImportModulesConfiguration ImportModules { get; set; } = new();
}

/// <summary>
/// ImportModules configuration payload for <see cref="ConfigurationImportModulesSegment"/>.
/// </summary>
public sealed class ImportModulesConfiguration
{
    /// <summary>Import the module under test/build itself.</summary>
    public bool? Self { get; set; }

    /// <summary>Import required modules from the manifest.</summary>
    public bool? RequiredModules { get; set; }

    /// <summary>
    /// Analyze likely binary assembly conflicts across required modules and the module under build.
    /// When not specified, conflict analysis is enabled when required modules are imported.
    /// </summary>
    public bool? AnalyzeBinaryConflicts { get; set; }

    /// <summary>
    /// When true, reorder RequiredModules using a conflict-aware heuristic before writing the manifest and validating imports.
    /// </summary>
    public bool? PreferBinaryConflictOrder { get; set; }

    /// <summary>Skip binary dependency preflight before importing the built module.</summary>
    public bool? SkipBinaryDependencyCheck { get; set; }

    /// <summary>
    /// Optional assembly references, keyed by the referring DLL filename. Values
    /// are exact optional DLL filenames; wildcards and manifest entries are not supported.
    /// Import validation still runs and all other missing references remain errors.
    /// </summary>
    public Dictionary<string, string[]>? OptionalBinaryDependencies { get; set; }

    /// <summary>Enable verbose output.</summary>
    public bool? Verbose { get; set; }
}

/// <summary>
/// Configuration segment that specifies module-skip behavior (ignore modules/commands).
/// </summary>
public sealed class ConfigurationModuleSkipSegment : IConfigurationSegment
{
    /// <inheritdoc />
    public string Type => "ModuleSkip";

    /// <summary>Module skip configuration payload.</summary>
    public ModuleSkipConfiguration Configuration { get; set; } = new();
}

/// <summary>
/// ModuleSkip configuration payload for <see cref="ConfigurationModuleSkipSegment"/>.
/// </summary>
public sealed class ModuleSkipConfiguration
{
    /// <summary>Allow specific literal script data referenced by merged helpers, as Module:Variable.</summary>
    public string[]? ApprovedModuleVariable { get; set; }

    /// <summary>Consumer callbacks known to invoke external commands or caller code, as Function:Variable.</summary>
    public string[]? ExternalCommandCallback { get; set; }

    /// <summary>Ignore module name(s) during missing-command validation and transitive dependency resolution.</summary>
    public string[]? IgnoreModuleName { get; set; }

    /// <summary>Ignore command/function name(s) during missing-command validation.</summary>
    public string[]? IgnoreFunctionName { get; set; }

    /// <summary>Continue build even if modules/commands are not available.</summary>
    public bool Force { get; set; }

    /// <summary>Fail build when unresolved commands are detected during merge. This is the default and is retained for compatibility.</summary>
    public bool FailOnMissingCommands { get; set; }
}

/// <summary>
/// Configuration segment that describes command reference imports.
/// </summary>
public sealed class ConfigurationCommandSegment : IConfigurationSegment
{
    /// <inheritdoc />
    public string Type => "Command";

    /// <summary>Command configuration payload.</summary>
    public CommandConfiguration Configuration { get; set; } = new();
}

/// <summary>
/// Command configuration payload for <see cref="ConfigurationCommandSegment"/>.
/// </summary>
public sealed class CommandConfiguration
{
    /// <summary>Name of the module that contains the commands.</summary>
    public string? ModuleName { get; set; }

    /// <summary>One or more command names to reference from the module.</summary>
    public string[]? CommandName { get; set; }
}

/// <summary>
/// Configuration segment that updates version values in an Xcode project.
/// </summary>
public sealed class ConfigurationXcodeProjectVersionSegment : IConfigurationSegment
{
    /// <inheritdoc />
    public string Type => "XcodeProjectVersion";

    /// <summary>Xcode project version configuration payload.</summary>
    public XcodeProjectVersionConfiguration Configuration { get; set; } = new();
}

/// <summary>
/// Xcode project version payload for <see cref="ConfigurationXcodeProjectVersionSegment"/>.
/// </summary>
public sealed class XcodeProjectVersionConfiguration
{
    /// <summary>Enable the project version update.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Path to a .xcodeproj directory or project.pbxproj file. Relative paths resolve from the pipeline project root.</summary>
    public string Path { get; set; } = string.Empty;

    /// <summary>Marketing version to assign to MARKETING_VERSION entries.</summary>
    public string? MarketingVersion { get; set; }

    /// <summary>Use the pipeline resolved version as MARKETING_VERSION.</summary>
    public bool UseResolvedVersion { get; set; }

    /// <summary>Optional build number to assign to CURRENT_PROJECT_VERSION entries.</summary>
    public string? BuildNumber { get; set; }
}

/// <summary>
/// Configuration segment that describes a local Apple app release target.
/// </summary>
public sealed class ConfigurationAppleAppSegment : IConfigurationSegment
{
    /// <inheritdoc />
    public string Type => "AppleApp";

    /// <summary>Apple app configuration payload.</summary>
    public AppleAppConfiguration Configuration { get; set; } = new();
}

/// <summary>
/// Apple app release configuration payload for <see cref="ConfigurationAppleAppSegment"/>.
/// </summary>
public sealed class AppleAppConfiguration
{
    /// <summary>Enable the app release preparation entry.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Friendly app name used in logs and reports.</summary>
    public string? Name { get; set; }

    /// <summary>Bundle identifier, e.g. com.example.Tactra.</summary>
    public string? BundleId { get; set; }

    /// <summary>Apple platform for this app target.</summary>
    public ApplePlatform Platform { get; set; } = ApplePlatform.iOS;

    /// <summary>Optional archive destination variant, such as Mac Catalyst.</summary>
    public AppleArchiveVariant ArchiveVariant { get; set; } = AppleArchiveVariant.Default;

    /// <summary>How this target is delivered. Existing configurations default to public App Store distribution.</summary>
    public AppleDistributionRoute DistributionRoute { get; set; } = AppleDistributionRoute.AppStore;

    /// <summary>Role this target plays in the complete product.</summary>
    public AppleProductRole ProductRole { get; set; } = AppleProductRole.PrimaryApp;

    /// <summary>Name of the primary target that embeds or owns this surface.</summary>
    public string? ParentTarget { get; set; }

    /// <summary>
    /// Open-ended Apple capabilities carried by this target, for example CarPlay, AppleIntelligence,
    /// AppIntents, LiveActivities, Widgets, or Watch. Strings keep the config forward-compatible
    /// with capabilities Apple introduces after this PowerForge version.
    /// </summary>
    public string[] Capabilities { get; set; } = Array.Empty<string>();

    /// <summary>Explicit TestFlight distribution intent for this target.</summary>
    public AppleTestFlightPolicy TestFlightPolicy { get; set; } = AppleTestFlightPolicy.Automatic;

    /// <summary>Bundle identifiers that must be present inside the independently distributed archive.</summary>
    public string[] RequiredEmbeddedBundleIds { get; set; } = Array.Empty<string>();

    /// <summary>Privacy purpose-string keys that must contain non-empty values in the final archived app before upload.</summary>
    public string[] RequiredPrivacyUsageDescriptionKeys { get; set; } = Array.Empty<string>();

    /// <summary>Entitlement keys required in the final primary app's verified code signature.</summary>
    public string[] RequiredEntitlementKeys { get; set; } = Array.Empty<string>();

    /// <summary>Path to a .xcodeproj directory or project.pbxproj file. Relative paths resolve from the pipeline project root.</summary>
    public string ProjectPath { get; set; } = string.Empty;

    /// <summary>For native .NET macOS apps, ProjectPath is a dotnet-publish JSON config and this selects its MacApp installer.</summary>
    public string? DotNetPublishInstallerId { get; set; }


    /// <summary>Xcode scheme name for future archive/export automation.</summary>
    public string? Scheme { get; set; }

    /// <summary>Optional built .app product name when it differs from Scheme.</summary>
    public string? ProductName { get; set; }

    /// <summary>Optional App Store Connect app id for future remote metadata checks.</summary>
    public string? AppStoreConnectAppId { get; set; }

    /// <summary>Marketing version to assign to MARKETING_VERSION entries.</summary>
    public string? MarketingVersion { get; set; }

    /// <summary>Use the pipeline resolved version as MARKETING_VERSION.</summary>
    public bool UseResolvedVersion { get; set; }

    /// <summary>Optional explicit build number.</summary>
    public string? BuildNumber { get; set; }

    /// <summary>Build number policy used when preparing the local Xcode project.</summary>
    public AppleBuildNumberPolicy BuildNumberPolicy { get; set; } = AppleBuildNumberPolicy.KeepExisting;

    /// <summary>Generate a missing Xcode project from project.yml before archive creation.</summary>
    public bool GenerateProjectIfMissing { get; set; }

    /// <summary>Regenerate the Xcode project even when it already exists.</summary>
    public bool RegenerateProject { get; set; }

    /// <summary>XcodeGen executable used for project generation.</summary>
    public string XcodeGenExecutable { get; set; } = "xcodegen";

    /// <summary>Maximum XcodeGen execution time in seconds.</summary>
    public int ProjectGenerationTimeoutSeconds { get; set; } = 120;
}

/// <summary>
/// Configuration segment that describes general build information (include/exclude patterns).
/// </summary>
public sealed class ConfigurationInformationSegment : IConfigurationSegment
{
    /// <inheritdoc />
    public string Type => "Information";

    /// <summary>Information configuration payload.</summary>
    public InformationConfiguration Configuration { get; set; } = new();
}

/// <summary>
/// Information configuration payload for <see cref="ConfigurationInformationSegment"/>.
/// </summary>
public sealed class InformationConfiguration
{
    /// <summary>Folder name containing public functions to export (e.g., Public).</summary>
    public string? FunctionsToExportFolder { get; set; }

    /// <summary>Folder name containing public aliases to export (e.g., Public).</summary>
    public string? AliasesToExportFolder { get; set; }

    /// <summary>Paths or patterns to exclude from artefacts.</summary>
    public string[]? ExcludeFromPackage { get; set; }

    /// <summary>File patterns from the root to include.</summary>
    public string[]? IncludeRoot { get; set; }

    /// <summary>Folder names where PS1 files should be included.</summary>
    public string[]? IncludePS1 { get; set; }

    /// <summary>Folder names to include entirely.</summary>
    public string[]? IncludeAll { get; set; }

    /// <summary>Script text executed during staging to add custom files/folders.</summary>
    public string? IncludeCustomCode { get; set; }

    /// <summary>Advanced form for include rules.</summary>
    public IncludeToArrayEntry[]? IncludeToArray { get; set; }

    /// <summary>Relative path to libraries compiled for Core (default Lib/Core).</summary>
    public string? LibrariesCore { get; set; }

    /// <summary>Relative path to libraries for classic .NET (default Lib/Default).</summary>
    public string? LibrariesDefault { get; set; }

    /// <summary>Relative path to libraries for .NET Standard (default Lib/Standard).</summary>
    public string? LibrariesStandard { get; set; }
}

/// <summary>
/// Entry used by <see cref="InformationConfiguration.IncludeToArray"/>.
/// </summary>
public sealed class IncludeToArrayEntry
{
    /// <summary>Include group key (e.g., IncludeRoot).</summary>
    public string Key { get; set; } = string.Empty;

    /// <summary>Include values for the key.</summary>
    public string[] Values { get; set; } = Array.Empty<string>();
}

