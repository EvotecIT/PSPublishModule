using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Management.Automation;
using PowerForge;
using PowerForge.ConsoleUi;

namespace PSPublishModule;

/// <summary>
/// Executes the unified repository release workflow from a JSON configuration.
/// </summary>
/// <remarks>
/// <para>
/// This cmdlet is the PowerShell entry point for the same unified release engine used by
/// <c>powerforge release</c>. It can coordinate repository package publishing and downloadable
/// tool/app artefacts from one configuration file.
/// </para>
/// </remarks>
/// <example>
/// <summary>Plan the configured release without running build/publish steps</summary>
/// <code>Invoke-PowerForgeRelease -ConfigPath '.\Build\release.json' -Plan</code>
/// </example>
/// <example>
/// <summary>Run tool releases only and publish tool assets to GitHub</summary>
/// <code>Invoke-PowerForgeRelease -ConfigPath '.\Build\release.json' -ToolsOnly -PublishToolGitHub -ExitCode</code>
/// </example>
[Cmdlet(VerbsLifecycle.Invoke, "PowerForgeRelease", SupportsShouldProcess = true, DefaultParameterSetName = ParameterSetConfig)]
[OutputType(typeof(PowerForgeReleaseResult), typeof(PowerForgeAppleReleaseReceipt), typeof(PowerForgeGuardedReleaseResult))]
public sealed partial class InvokePowerForgeReleaseCommand : PSCmdlet
{
    private const string ParameterSetConfig = "Config";
    private const string ParameterSetProject = "Project";

    /// <summary>
    /// Path to the unified release configuration file. When omitted, the cmdlet searches current
    /// and parent directories for standard release config file names.
    /// </summary>
    [Parameter(ParameterSetName = ParameterSetConfig)]
    [Parameter(ParameterSetName = ParameterSetGuarded)]
    public string? ConfigPath { get; set; }

    /// <summary>
    /// PowerShell-authored project/release object that is translated into the unified release engine.
    /// </summary>
    [Parameter(Mandatory = true, ParameterSetName = ParameterSetProject)]
    public ConfigurationProject Project { get; set; } = new();

    /// <summary>
    /// Builds the release plan without executing steps.
    /// </summary>
    [Parameter(ParameterSetName = ParameterSetConfig)]
    [Parameter(ParameterSetName = ParameterSetProject)]
    public SwitchParameter Plan { get; set; }

    /// <summary>
    /// Validates configuration through plan-only execution.
    /// </summary>
    [Parameter(ParameterSetName = ParameterSetConfig)]
    [Parameter(ParameterSetName = ParameterSetProject)]
    public SwitchParameter Validate { get; set; }

    /// <summary>
    /// Executes only the package portion of the release.
    /// </summary>
    [Parameter(ParameterSetName = ParameterSetConfig)]
    [Parameter(ParameterSetName = ParameterSetProject)]
    public SwitchParameter PackagesOnly { get; set; }

    /// <summary>
    /// Executes only the module portion of the release.
    /// </summary>
    [Parameter(ParameterSetName = ParameterSetConfig)]
    [Parameter(ParameterSetName = ParameterSetProject)]
    public SwitchParameter ModuleOnly { get; set; }

    /// <summary>
    /// Executes only the tool/app portion of the release.
    /// </summary>
    [Parameter(ParameterSetName = ParameterSetConfig)]
    [Parameter(ParameterSetName = ParameterSetProject)]
    public SwitchParameter ToolsOnly { get; set; }

    /// <summary>
    /// Enables NuGet publishing for this run.
    /// </summary>
    [Parameter(ParameterSetName = ParameterSetConfig)]
    [Parameter(ParameterSetName = ParameterSetProject)]
    public SwitchParameter PublishNuget { get; set; }

    /// <summary>
    /// Enables project/package GitHub release publishing for this run.
    /// </summary>
    [Parameter(ParameterSetName = ParameterSetConfig)]
    [Parameter(ParameterSetName = ParameterSetProject)]
    public SwitchParameter PublishProjectGitHub { get; set; }

    /// <summary>
    /// Enables tool/app GitHub release publishing for this run.
    /// </summary>
    [Parameter(ParameterSetName = ParameterSetConfig)]
    [Parameter(ParameterSetName = ParameterSetProject)]
    public SwitchParameter PublishToolGitHub { get; set; }

    /// <summary>Supply the token file for a unified GitHub release without storing credentials in its build configuration.</summary>
    [Parameter(ParameterSetName = ParameterSetConfig)]
    [ValidateNotNullOrEmpty]
    public string? GitHubTokenFilePath { get; set; }

    /// <summary>
    /// Optional configuration override.
    /// </summary>
    [Parameter(ParameterSetName = ParameterSetConfig)]
    [Parameter(ParameterSetName = ParameterSetProject)]
    public string? Configuration { get; set; }

    /// <summary>
    /// Effective configuration created outside the checkout by the trusted public-release wrapper.
    /// The original <see cref="ConfigPath"/> remains the source/provenance anchor.
    /// </summary>
    [Parameter(ParameterSetName = ParameterSetConfig, DontShow = true)]
    [Parameter(ParameterSetName = ParameterSetProject, DontShow = true)]
    public string? EffectiveConfigurationPath { get; set; }

    /// <summary>
    /// Git checkout whose source state must still match immediately after the module build and before publication.
    /// </summary>
    [Parameter(ParameterSetName = ParameterSetConfig, DontShow = true)]
    [Parameter(ParameterSetName = ParameterSetProject, DontShow = true)]
    [Parameter(ParameterSetName = ParameterSetGuarded)]
    public string? SourceRepositoryRoot { get; set; }

    /// <summary>
    /// Exact Git object id required by the post-build source-state guard.
    /// </summary>
    [Parameter(ParameterSetName = ParameterSetConfig, DontShow = true)]
    [Parameter(ParameterSetName = ParameterSetProject, DontShow = true)]
    [Parameter(Mandatory = true, ParameterSetName = ParameterSetGuarded)]
    [ValidatePattern("^[0-9a-fA-F]{40}([0-9a-fA-F]{24})?$")]
    public string? ExpectedSourceRevision { get; set; }

    /// <summary>
    /// Caller-owned configuration and build inputs that must remain regular tracked files.
    /// </summary>
    [Parameter(ParameterSetName = ParameterSetConfig, DontShow = true)]
    [Parameter(ParameterSetName = ParameterSetProject, DontShow = true)]
    public string[]? SourceInputPath { get; set; }

    /// <summary>
    /// Exact PSPublishModule binary used to host the module lane while the release source remains separately pinned.
    /// </summary>
    [Parameter(ParameterSetName = ParameterSetConfig, DontShow = true)]
    [Parameter(ParameterSetName = ParameterSetProject, DontShow = true)]
    public string? ModuleHostPath { get; set; }

    /// <summary>
    /// Target framework the module build uses instead of its configured framework list. Auto keeps the configured list.
    /// The build itself always runs in PowerShell 7.6 or later (or Windows PowerShell for net472).
    /// </summary>
    [Parameter(ParameterSetName = ParameterSetConfig)]
    [Parameter(ParameterSetName = ParameterSetProject)]
    [ValidateSet("auto", "net10.0", "net8.0")]
    public string? ModuleFramework { get; set; }

    /// <summary>
    /// Exact x.y.z version for a guarded release, metadata preparation, or an explicitly tool-only release.
    /// </summary>
    [Parameter(ParameterSetName = ParameterSetConfig)]
    [Parameter(ParameterSetName = ParameterSetProject)]
    [Parameter(Mandatory = true, ParameterSetName = ParameterSetGuarded)]
    public string? ReleaseVersion { get; set; }

    /// <summary>Directory containing the Windows and Linux x64 native PowerForge archives for a build-only run at the shared version.</summary>
    [Parameter(ParameterSetName = ParameterSetConfig)]
    [Parameter(ParameterSetName = ParameterSetProject)]
    public string? NativeArchiveRoot { get; set; }

    /// <summary>
    /// Module pipeline gate used by the native module-release lane.
    /// </summary>
    [Parameter(ParameterSetName = ParameterSetConfig)]
    [Parameter(ParameterSetName = ParameterSetProject)]
    [ValidateSet("Manifest", "Documentation", "Build", "Publish")]
    public ConfigurationGateMode? ModuleRunMode { get; set; }

    /// <summary>
    /// Skips the dotnet build step inside the native module-release lane.
    /// </summary>
    [Parameter(ParameterSetName = ParameterSetConfig)]
    [Parameter(ParameterSetName = ParameterSetProject)]
    public SwitchParameter ModuleNoDotnetBuild { get; set; }

    /// <summary>
    /// Optional module version override for the native module-release lane.
    /// </summary>
    [Parameter(ParameterSetName = ParameterSetConfig)]
    [Parameter(ParameterSetName = ParameterSetProject)]
    public string? ModuleVersion { get; set; }

    /// <summary>
    /// Optional prerelease tag override for the native module-release lane.
    /// </summary>
    [Parameter(ParameterSetName = ParameterSetConfig)]
    [Parameter(ParameterSetName = ParameterSetProject)]
    public string? ModulePreReleaseTag { get; set; }

    /// <summary>
    /// Disables signing for the native module-release lane.
    /// </summary>
    [Parameter(ParameterSetName = ParameterSetConfig)]
    [Parameter(ParameterSetName = ParameterSetProject)]
    public SwitchParameter ModuleNoSign { get; set; }

    /// <summary>
    /// Skips installation after the native module-release lane completes.
    /// </summary>
    [Parameter(ParameterSetName = ParameterSetConfig)]
    [Parameter(ParameterSetName = ParameterSetProject)]
    public SwitchParameter ModuleSkipInstall { get; set; }

    /// <summary>
    /// Enables signing for the native module-release lane.
    /// </summary>
    [Parameter(ParameterSetName = ParameterSetConfig)]
    [Parameter(ParameterSetName = ParameterSetProject)]
    public SwitchParameter ModuleSignModule { get; set; }

    /// <summary>Maximum runtime in seconds for the native module-release lane.</summary>
    [Parameter(ParameterSetName = ParameterSetConfig)]
    [Parameter(ParameterSetName = ParameterSetProject)]
    [ValidateRange(1, int.MaxValue)]
    public int? ModuleTimeoutSeconds { get; set; }

    /// <summary>Optional signing certificate thumbprint for the native module-release lane.</summary>
    [Parameter(ParameterSetName = ParameterSetConfig)]
    [Parameter(ParameterSetName = ParameterSetProject)]
    public string? ModuleCertificateThumbprint { get; set; }

    /// <summary>Controls whether the native module-release lane signs binaries.</summary>
    [Parameter(ParameterSetName = ParameterSetConfig)]
    [Parameter(ParameterSetName = ParameterSetProject)]
    public bool ModuleSignIncludeBinaries { get; set; }

    /// <summary>Controls whether the native module-release lane signs internal files.</summary>
    [Parameter(ParameterSetName = ParameterSetConfig)]
    [Parameter(ParameterSetName = ParameterSetProject)]
    public bool ModuleSignIncludeInternals { get; set; }

    /// <summary>Controls whether the native module-release lane signs executables.</summary>
    [Parameter(ParameterSetName = ParameterSetConfig)]
    [Parameter(ParameterSetName = ParameterSetProject)]
    public bool ModuleSignIncludeExe { get; set; }

    /// <summary>Optional diagnostics baseline path for the native module-release lane.</summary>
    [Parameter(ParameterSetName = ParameterSetConfig)]
    [Parameter(ParameterSetName = ParameterSetProject)]
    public string? ModuleDiagnosticsBaselinePath { get; set; }

    /// <summary>Controls diagnostics baseline generation in the native module-release lane.</summary>
    [Parameter(ParameterSetName = ParameterSetConfig)]
    [Parameter(ParameterSetName = ParameterSetProject)]
    public bool ModuleGenerateDiagnosticsBaseline { get; set; }

    /// <summary>Controls diagnostics baseline updates in the native module-release lane.</summary>
    [Parameter(ParameterSetName = ParameterSetConfig)]
    [Parameter(ParameterSetName = ParameterSetProject)]
    public bool ModuleUpdateDiagnosticsBaseline { get; set; }

    /// <summary>Controls failure on new diagnostics in the native module-release lane.</summary>
    [Parameter(ParameterSetName = ParameterSetConfig)]
    [Parameter(ParameterSetName = ParameterSetProject)]
    public bool ModuleFailOnNewDiagnostics { get; set; }

    /// <summary>Optional diagnostics severity threshold for the native module-release lane.</summary>
    [Parameter(ParameterSetName = ParameterSetConfig)]
    [Parameter(ParameterSetName = ParameterSetProject)]
    [ValidateSet("Warning", "Error")]
    public string? ModuleFailOnDiagnosticsSeverity { get; set; }

    /// <summary>
    /// Skips workspace validation defined by the release config.
    /// </summary>
    [Parameter(ParameterSetName = ParameterSetConfig)]
    [Parameter(ParameterSetName = ParameterSetProject)]
    public SwitchParameter SkipWorkspaceValidation { get; set; }

    /// <summary>
    /// Optional workspace validation config override.
    /// </summary>
    [Parameter(ParameterSetName = ParameterSetConfig)]
    [Parameter(ParameterSetName = ParameterSetProject)]
    public string? WorkspaceConfigPath { get; set; }

    /// <summary>
    /// Optional workspace validation profile override.
    /// </summary>
    [Parameter(ParameterSetName = ParameterSetConfig)]
    [Parameter(ParameterSetName = ParameterSetProject)]
    public string? WorkspaceProfile { get; set; }

    /// <para>Optional TestimoX workspace root passed to shared workspace validation.</para>
    [Parameter(ParameterSetName = ParameterSetConfig)]
    [Parameter(ParameterSetName = ParameterSetProject)]
    public string? WorkspaceTestimoXRoot { get; set; }

    /// <summary>
    /// Optional workspace feature enable list override.
    /// </summary>
    [Parameter(ParameterSetName = ParameterSetConfig)]
    [Parameter(ParameterSetName = ParameterSetProject)]
    public string[]? WorkspaceEnableFeature { get; set; }

    /// <summary>
    /// Optional workspace feature disable list override.
    /// </summary>
    [Parameter(ParameterSetName = ParameterSetConfig)]
    [Parameter(ParameterSetName = ParameterSetProject)]
    public string[]? WorkspaceDisableFeature { get; set; }

    /// <summary>
    /// Disables restore operations for the tool/app publish flow.
    /// </summary>
    [Parameter(ParameterSetName = ParameterSetConfig)]
    [Parameter(ParameterSetName = ParameterSetProject)]
    public SwitchParameter SkipRestore { get; set; }

    /// <summary>
    /// Disables build operations for the tool/app publish flow.
    /// </summary>
    [Parameter(ParameterSetName = ParameterSetConfig)]
    [Parameter(ParameterSetName = ParameterSetProject)]
    public SwitchParameter SkipBuild { get; set; }

    /// <summary>
    /// Optional target-name filter.
    /// </summary>
    [Parameter(ParameterSetName = ParameterSetConfig)]
    [Parameter(ParameterSetName = ParameterSetProject)]
    [Alias("Targets")]
    public string[]? Target { get; set; }

    /// <summary>
    /// Selects one explicit Apple release operation. Configured preserves legacy JSON action flags.
    /// </summary>
    [Parameter(ParameterSetName = ParameterSetConfig)]
    [Parameter(ParameterSetName = ParameterSetProject)]
    public PowerForgeAppleReleaseAction AppleAction { get; set; } = PowerForgeAppleReleaseAction.Configured;

    /// <summary>Overrides the Apple marketing version selected for this operation.</summary>
    [Parameter(ParameterSetName = ParameterSetConfig)]
    [Parameter(ParameterSetName = ParameterSetProject)]
    public string? AppleVersion { get; set; }

    /// <summary>Binds Apple release evidence to a full 40-character SHA-1 or 64-character SHA-256 source commit.</summary>
    [Parameter(ParameterSetName = ParameterSetConfig)]
    [Parameter(ParameterSetName = ParameterSetProject)]
    public string? AppleSourceCommit { get; set; }

    /// <summary>Requires the persisted Apple plan receipt to match this exact SHA-256.</summary>
    [Parameter(ParameterSetName = ParameterSetConfig)]
    [Parameter(ParameterSetName = ParameterSetProject)]
    public string? AppleExpectedPlanSha256 { get; set; }

    /// <summary>Apple target names or schemes that should receive the Ship build through internal TestFlight.</summary>
    [Parameter(ParameterSetName = ParameterSetConfig)]
    [Parameter(ParameterSetName = ParameterSetProject)]
    public string[]? AppleShipTestFlightTarget { get; set; }

    /// <summary>Apple target names or schemes that should be submitted to App Store Review by Ship.</summary>
    [Parameter(ParameterSetName = ParameterSetConfig)]
    [Parameter(ParameterSetName = ParameterSetProject)]
    public string[]? AppleShipAppStoreTarget { get; set; }

    /// <summary>Publishes reviewed local screenshot bytes during Ship instead of reusing complete remote screenshots.</summary>
    [Parameter(ParameterSetName = ParameterSetConfig)]
    [Parameter(ParameterSetName = ParameterSetProject)]
    public SwitchParameter AppleShipSyncScreenshots { get; set; }

    /// <summary>
    /// Explicitly confirms a risky Apple screenshot replacement, review submission, or public release action.
    /// </summary>
    [Parameter(ParameterSetName = ParameterSetConfig)]
    [Parameter(ParameterSetName = ParameterSetProject)]
    public SwitchParameter ConfirmAppleAction { get; set; }

    /// <summary>
    /// Explicitly adopts a verified remote Apple build or accepted notarization operation.
    /// Local receipts provide continuity evidence but never authorize cross-process recovery by themselves;
    /// this switch requires ConfirmAppleAction and is intended only for deliberate recovery.
    /// </summary>
    [Parameter(ParameterSetName = ParameterSetConfig)]
    [Parameter(ParameterSetName = ParameterSetProject)]
    public SwitchParameter AdoptExistingAppleBuild { get; set; }

    /// <summary>Enables recovery discovery; deliberate cross-process reuse also requires AdoptExistingAppleBuild and ConfirmAppleAction.</summary>
    [Parameter(ParameterSetName = ParameterSetConfig)]
    [Parameter(ParameterSetName = ParameterSetProject)]
    public SwitchParameter AppleResume { get; set; }

    /// <summary>Disables exact remote-build reuse on this run.</summary>
    [Parameter(ParameterSetName = ParameterSetConfig)]
    [Parameter(ParameterSetName = ParameterSetProject)]
    public SwitchParameter NoAppleResume { get; set; }

    /// <summary>Waits for App Store Connect build processing on this run.</summary>
    [Parameter(ParameterSetName = ParameterSetConfig)]
    [Parameter(ParameterSetName = ParameterSetProject)]
    public SwitchParameter AppleWaitForProcessing { get; set; }

    /// <summary>Returns after upload instead of waiting for build processing.</summary>
    [Parameter(ParameterSetName = ParameterSetConfig)]
    [Parameter(ParameterSetName = ParameterSetProject)]
    public SwitchParameter NoAppleWaitForProcessing { get; set; }

    /// <summary>Maximum App Store Connect processing wait in seconds.</summary>
    [Parameter(ParameterSetName = ParameterSetConfig)]
    [Parameter(ParameterSetName = ParameterSetProject)]
    [ValidateRange(1, int.MaxValue)]
    public int? AppleProcessingTimeoutSeconds { get; set; }

    /// <summary>App Store Connect processing poll interval in seconds.</summary>
    [Parameter(ParameterSetName = ParameterSetConfig)]
    [Parameter(ParameterSetName = ParameterSetProject)]
    [ValidateRange(1, int.MaxValue)]
    public int? ApplePollIntervalSeconds { get; set; }

    /// <summary>Requests compact Apple receipt-oriented output from compatible hosts.</summary>
    [Parameter(ParameterSetName = ParameterSetConfig)]
    [Parameter(ParameterSetName = ParameterSetProject)]
    public SwitchParameter AppleSummary { get; set; }

    /// <summary>
    /// Optional runtime filter.
    /// </summary>
    [Parameter(ParameterSetName = ParameterSetConfig)]
    [Parameter(ParameterSetName = ParameterSetProject)]
    [Alias("Runtime", "Rid")]
    public string[]? Runtimes { get; set; }

    /// <summary>
    /// Optional framework filter.
    /// </summary>
    [Parameter(ParameterSetName = ParameterSetConfig)]
    [Parameter(ParameterSetName = ParameterSetProject)]
    [Alias("Framework")]
    public string[]? Frameworks { get; set; }

    /// <summary>
    /// Optional publish style filter.
    /// </summary>
    [Parameter(ParameterSetName = ParameterSetConfig)]
    [Parameter(ParameterSetName = ParameterSetProject)]
    [Alias("Style")]
    public DotNetPublishStyle[]? Styles { get; set; }

    /// <summary>
    /// Optional legacy tool flavor filter.
    /// </summary>
    [Parameter(ParameterSetName = ParameterSetConfig)]
    [Parameter(ParameterSetName = ParameterSetProject)]
    [Alias("Flavor")]
    [ValidateSet("SingleContained", "SingleFx", "Portable", "Fx")]
    public string[]? Flavors { get; set; }

    /// <summary>
    /// Optional tool/app output selection for DotNetPublish-backed release flows.
    /// </summary>
    [Parameter(ParameterSetName = ParameterSetConfig)]
    [Parameter(ParameterSetName = ParameterSetProject)]
    [ValidateSet("Tool", "Portable", "Installer", "Store")]
    public string[]? ToolOutput { get; set; }

    /// <summary>
    /// Optional tool/app output exclusion for DotNetPublish-backed release flows.
    /// </summary>
    [Parameter(ParameterSetName = ParameterSetConfig)]
    [Parameter(ParameterSetName = ParameterSetProject)]
    [ValidateSet("Tool", "Portable", "Installer", "Store")]
    public string[]? SkipToolOutput { get; set; }

    /// <summary>
    /// Optional output root override for tool/app assets.
    /// </summary>
    [Parameter(ParameterSetName = ParameterSetConfig)]
    [Parameter(ParameterSetName = ParameterSetProject)]
    public string? OutputRoot { get; set; }

    /// <summary>
    /// Optional staged release root override.
    /// </summary>
    [Parameter(ParameterSetName = ParameterSetConfig)]
    [Parameter(ParameterSetName = ParameterSetProject)]
    public string? StageRoot { get; set; }

    /// <summary>
    /// Optional release manifest output path override.
    /// </summary>
    [Parameter(ParameterSetName = ParameterSetConfig)]
    [Parameter(ParameterSetName = ParameterSetProject)]
    public string? ManifestJsonPath { get; set; }

    /// <summary>
    /// Allows DotNetPublish-backed outputs to resolve outside the configured project root.
    /// </summary>
    [Parameter(ParameterSetName = ParameterSetConfig)]
    [Parameter(ParameterSetName = ParameterSetProject)]
    public SwitchParameter AllowOutputOutsideProjectRoot { get; set; }

    /// <summary>
    /// Allows DotNetPublish-backed manifest/report paths to resolve outside the configured project root.
    /// </summary>
    [Parameter(ParameterSetName = ParameterSetConfig)]
    [Parameter(ParameterSetName = ParameterSetProject)]
    public SwitchParameter AllowManifestOutsideProjectRoot { get; set; }

    /// <summary>
    /// Optional release checksums output path override.
    /// </summary>
    [Parameter(ParameterSetName = ParameterSetConfig)]
    [Parameter(ParameterSetName = ParameterSetProject)]
    public string? ChecksumsPath { get; set; }

    /// <summary>
    /// Skips top-level release checksums generation.
    /// </summary>
    [Parameter(ParameterSetName = ParameterSetConfig)]
    [Parameter(ParameterSetName = ParameterSetProject)]
    public SwitchParameter SkipReleaseChecksums { get; set; }

    /// <summary>
    /// Keeps symbol files for tool/app artefacts.
    /// </summary>
    [Parameter(ParameterSetName = ParameterSetConfig)]
    [Parameter(ParameterSetName = ParameterSetProject)]
    public SwitchParameter KeepSymbols { get; set; }

    /// <summary>
    /// Enables signing for tool/app outputs when supported by the release config.
    /// </summary>
    [Parameter(ParameterSetName = ParameterSetConfig)]
    [Parameter(ParameterSetName = ParameterSetProject)]
    public SwitchParameter Sign { get; set; }

    /// <summary>
    /// Optional signing profile override.
    /// </summary>
    [Parameter(ParameterSetName = ParameterSetConfig)]
    [Parameter(ParameterSetName = ParameterSetProject)]
    public string? SignProfile { get; set; }

    /// <summary>
    /// Optional signing tool path override.
    /// </summary>
    [Parameter(ParameterSetName = ParameterSetConfig)]
    [Parameter(ParameterSetName = ParameterSetProject)]
    public string? SignToolPath { get; set; }

    /// <summary>
    /// Optional signing thumbprint override.
    /// </summary>
    [Parameter(ParameterSetName = ParameterSetConfig)]
    [Parameter(ParameterSetName = ParameterSetProject)]
    public string? SignThumbprint { get; set; }

    /// <summary>
    /// Optional signing certificate subject name override.
    /// </summary>
    [Parameter(ParameterSetName = ParameterSetConfig)]
    [Parameter(ParameterSetName = ParameterSetProject)]
    public string? SignSubjectName { get; set; }

    /// <summary>
    /// Optional policy when the configured signing tool is missing.
    /// </summary>
    [Parameter(ParameterSetName = ParameterSetConfig)]
    [Parameter(ParameterSetName = ParameterSetProject)]
    public DotNetPublishPolicyMode? SignOnMissingTool { get; set; }

    /// <summary>
    /// Optional policy when signing fails.
    /// </summary>
    [Parameter(ParameterSetName = ParameterSetConfig)]
    [Parameter(ParameterSetName = ParameterSetProject)]
    public DotNetPublishPolicyMode? SignOnFailure { get; set; }

    /// <para>Maximum signing process duration in seconds.</para>
    [Parameter(ParameterSetName = ParameterSetConfig)]
    [Parameter(ParameterSetName = ParameterSetProject)]
    [ValidateRange(1, int.MaxValue)]
    public int? SignTimeoutSeconds { get; set; }

    /// <summary>
    /// Optional signing timestamp URL override.
    /// </summary>
    [Parameter(ParameterSetName = ParameterSetConfig)]
    [Parameter(ParameterSetName = ParameterSetProject)]
    public string? SignTimestampUrl { get; set; }

    /// <summary>
    /// Optional signing description override.
    /// </summary>
    [Parameter(ParameterSetName = ParameterSetConfig)]
    [Parameter(ParameterSetName = ParameterSetProject)]
    public string? SignDescription { get; set; }

    /// <summary>
    /// Optional signing URL override.
    /// </summary>
    [Parameter(ParameterSetName = ParameterSetConfig)]
    [Parameter(ParameterSetName = ParameterSetProject)]
    public string? SignUrl { get; set; }

    /// <summary>
    /// Optional signing CSP override.
    /// </summary>
    [Parameter(ParameterSetName = ParameterSetConfig)]
    [Parameter(ParameterSetName = ParameterSetProject)]
    public string? SignCsp { get; set; }

    /// <summary>
    /// Optional signing key container override.
    /// </summary>
    [Parameter(ParameterSetName = ParameterSetConfig)]
    [Parameter(ParameterSetName = ParameterSetProject)]
    public string? SignKeyContainer { get; set; }

    /// <summary>
    /// Optional package-signing thumbprint override.
    /// </summary>
    [Parameter(ParameterSetName = ParameterSetConfig)]
    [Parameter(ParameterSetName = ParameterSetProject)]
    public string? PackageSignThumbprint { get; set; }

    /// <summary>
    /// Optional package-signing certificate store override.
    /// </summary>
    [Parameter(ParameterSetName = ParameterSetConfig)]
    [Parameter(ParameterSetName = ParameterSetProject)]
    [ValidateSet("CurrentUser", "LocalMachine")]
    public string? PackageSignStore { get; set; }

    /// <summary>
    /// Optional package-signing timestamp URL override.
    /// </summary>
    [Parameter(ParameterSetName = ParameterSetConfig)]
    [Parameter(ParameterSetName = ParameterSetProject)]
    public string? PackageSignTimestampUrl { get; set; }

    /// <summary>
    /// Optional installer MSBuild property overrides in <c>Name=Value</c> form.
    /// </summary>
    [Parameter(ParameterSetName = ParameterSetConfig)]
    [Parameter(ParameterSetName = ParameterSetProject)]
    public string[]? InstallerProperty { get; set; }

    /// <summary>
    /// Sets host exit code: 0 on success, 1 on failure.
    /// </summary>
    [Parameter]
    public SwitchParameter ExitCode { get; set; }

    /// <summary>Disables the interactive progress view while preserving structured pipeline output.</summary>
    [Parameter]
    public SwitchParameter NoInteractive { get; set; }

    /// <summary>
    /// Executes the unified release workflow.
    /// </summary>
    protected override void ProcessRecord()
    {
        using (CmdletConsole.Use(this))
            ProcessRecordCore();
    }

    private void ProcessRecordCore()
    {
        var boundParameters = MyInvocation?.BoundParameters;
        var isVerbose = boundParameters?.ContainsKey("Verbose") == true;
        var exitCodeMode = ExitCode.IsPresent;

        try
        {
            if (string.Equals(ParameterSetName, ParameterSetGuarded, StringComparison.Ordinal))
            {
                InvokeGuardedRelease();
                return;
            }
            if (PrepareMetadata.IsPresent)
            {
                if (Plan.IsPresent || Validate.IsPresent || PackagesOnly.IsPresent ||
                    ModuleOnly.IsPresent || ToolsOnly.IsPresent ||
                    PublishNuget.IsPresent || PublishProjectGitHub.IsPresent || PublishToolGitHub.IsPresent)
                    throw new PSArgumentException("PrepareMetadata cannot be combined with planning, validation, publication, or lane selection.");
                var config = ResolveConfigPath(ConfigPath);
                if (ShouldProcess(config, "Prepare release version metadata"))
                    WriteObject(CreateGuardedReleaseService().PrepareReleaseMetadata(
                        config, ResolveOptionalGuardedPath(EffectiveConfigurationPath),
                        ReleaseVersion ?? ModuleVersion ?? throw new PSArgumentException("PrepareMetadata requires ReleaseVersion."),
                        PrepareModuleManifest));
                if (exitCodeMode)
                    Host.SetShouldExit(0);
                return;
            }
            var scopedCount = (PackagesOnly.IsPresent ? 1 : 0) + (ModuleOnly.IsPresent ? 1 : 0) + (ToolsOnly.IsPresent ? 1 : 0);
            if (scopedCount > 1)
                throw new PSArgumentException("Use at most one of -PackagesOnly, -ModuleOnly, or -ToolsOnly.");

            var usingProjectObject = string.Equals(ParameterSetName, ParameterSetProject, StringComparison.Ordinal);
            PowerForgeReleaseSpec spec;
            PowerForgeReleaseRequest requestDefaults;
            string configFullPath;

            if (usingProjectObject)
            {
                var projectRoot = ResolveProjectRoot(Project.ProjectRoot);
                configFullPath = Path.Combine(projectRoot, ".powerforge", "project.release.json");
                (spec, requestDefaults) = PowerForgeProjectDslMapper.CreateRelease(Project, configFullPath, projectRoot);
            }
            else
            {
                configFullPath = ResolveConfigPath(ConfigPath);
                string configurationToLoad = string.IsNullOrWhiteSpace(EffectiveConfigurationPath)
                    ? configFullPath
                    : Path.GetFullPath(EffectiveConfigurationPath!.Trim().Trim('"'));
                spec = LoadConfig(configurationToLoad);
                if (!string.IsNullOrWhiteSpace(GitHubTokenFilePath))
                {
                    if (spec.GitHub is null || !string.IsNullOrWhiteSpace(spec.GitHub.Token) ||
                        !string.IsNullOrWhiteSpace(spec.GitHub.TokenFilePath) || !string.IsNullOrWhiteSpace(spec.GitHub.TokenEnvName))
                        throw new InvalidOperationException("GitHubTokenFilePath requires a root GitHub section without another token source.");
                    spec.GitHub.TokenFilePath = SessionState.Path.GetUnresolvedProviderPathFromPSPath(GitHubTokenFilePath);
                }
                requestDefaults = new PowerForgeReleaseRequest
                {
                    ConfigPath = configFullPath
                };
            }

            if (!Plan.IsPresent && !Validate.IsPresent &&
                !ShouldProcess(configFullPath, "Execute unified release workflow"))
            {
                if (exitCodeMode)
                    Host.SetShouldExit(0);
                return;
            }

            var request = BuildRequest(configFullPath, requestDefaults, boundParameters);
            using var consoleEncoding = ConsoleEncoding.UseUtf8();
            var interactive = !NoInteractive.IsPresent && ModulePipelineConsoleUi.ShouldUseInteractiveView(isVerbose);
            ILogger outputLogger = interactive
                ? new ConsoleOutputLogger { IsVerbose = isVerbose }
                : new CmdletLogger(this, isVerbose);
            var logger = new CmdletWarningLogger(this, outputLogger);
            var service = new PowerForgeReleaseService(
                logger,
                DotNetAssemblySigningCallbackFactory.Create(logger),
                DotNetAssemblySigningCallbackFactory.CreatePreflight(logger));
            var watch = Stopwatch.StartNew();
            PowerForgeReleaseResult result;
            if (interactive)
            {
                result = PowerForgeReleaseConsoleUi.RunInteractive(
                    spec,
                    request,
                    progress =>
                    {
                        request.Progress = progress;
                        return service.Execute(spec, request);
                    });
                watch.Stop();
                logger.RethrowWarningStop();
                PowerForgeReleaseConsoleUi.WriteSummary(result, watch.Elapsed);
            }
            else
            {
                result = service.Execute(spec, request);
                watch.Stop();
                logger.RethrowWarningStop();
            }
            WriteObject(AppleSummary.IsPresent && result.AppleReceipt is not null
                ? result.AppleReceipt
                : result);

            if (!result.Success)
                throw new InvalidOperationException(result.ErrorMessage ?? "Unified release workflow failed.");

            if (exitCodeMode)
                Host.SetShouldExit(0);
        }
        catch (Exception ex) when (ex is not PipelineStoppedException && ex is not ActionPreferenceStopException)
        {
            WriteError(new ErrorRecord(ex, "InvokePowerForgeReleaseFailed", ErrorCategory.NotSpecified, ConfigPath));
            if (exitCodeMode)
                Host.SetShouldExit(1);
        }
    }

    private string ResolveConfigPath(string? path)
    {
        if (!string.IsNullOrWhiteSpace(path))
            return SessionState.Path.GetUnresolvedProviderPathFromPSPath(path);

        var currentDirectory = SessionState?.Path?.CurrentFileSystemLocation?.Path ?? Environment.CurrentDirectory;
        var found = FindDefaultConfigPath(currentDirectory);
        if (!string.IsNullOrWhiteSpace(found))
            return found!;

        throw new PSArgumentException(
            "ConfigPath is required when no default release config could be found. Searched: powerforge.release.json, .powerforge/release.json, Build/release.json, release.json.");
    }

    private string ResolveProjectRoot(string? path)
    {
        if (!string.IsNullOrWhiteSpace(path))
            return SessionState.Path.GetUnresolvedProviderPathFromPSPath(path);

        return SessionState?.Path?.CurrentFileSystemLocation?.Path ?? Environment.CurrentDirectory;
    }

    private static string? FindDefaultConfigPath(string baseDirectory, bool includeParents = true)
    {
        var candidates = new[]
        {
            "powerforge.release.json",
            Path.Combine(".powerforge", "release.json"),
            Path.Combine("Build", "release.json"),
            "release.json"
        };

        var directories = includeParents ? EnumerateSelfAndParents(baseDirectory) : new[] { baseDirectory };
        foreach (var directory in directories)
        {
            foreach (var relativePath in candidates)
            {
                try
                {
                    var fullPath = Path.GetFullPath(Path.Combine(directory, relativePath));
                    if (File.Exists(fullPath))
                        return fullPath;
                }
                catch (IOException)
                {
                    // best effort only
                }
                catch (UnauthorizedAccessException)
                {
                    // best effort only
                }
            }
        }

        return null;
    }

    private static IEnumerable<string> EnumerateSelfAndParents(string startDirectory)
    {
        var current = string.IsNullOrWhiteSpace(startDirectory)
            ? Directory.GetCurrentDirectory()
            : Path.GetFullPath(startDirectory);

        while (!string.IsNullOrWhiteSpace(current))
        {
            yield return current;
            var parent = Directory.GetParent(current);
            if (parent is null)
                yield break;

            current = parent.FullName;
        }
    }

    private static PowerForgeReleaseSpec LoadConfig(string configPath)
        => PowerForgeReleaseService.LoadConfiguration(configPath);

    private static bool? ResolveRequestedFlag(IDictionary<string, object>? boundParameters, string parameterName)
    {
        if (boundParameters?.TryGetValue(parameterName, out var value) != true)
            return null;

        return value switch
        {
            SwitchParameter switchParameter => switchParameter.IsPresent,
            bool boolValue => boolValue,
            _ => true
        };
    }

    private static string[] NormalizeStrings(string[]? values)
    {
        if (values is null || values.Length == 0)
            return Array.Empty<string>();

        return values
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(value => value.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static Dictionary<string, string> ParseKeyValuePairs(string[]? values)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var rawValue in values ?? Array.Empty<string>())
        {
            if (string.IsNullOrWhiteSpace(rawValue))
                continue;

            var separatorIndex = rawValue.IndexOf('=');
            if (separatorIndex <= 0 || separatorIndex == rawValue.Length - 1)
                throw new PSArgumentException($"InstallerProperty entries must use Name=Value form. Invalid value: '{rawValue}'.");

            var key = rawValue.Substring(0, separatorIndex).Trim();
            var value = rawValue.Substring(separatorIndex + 1).Trim();
            if (string.IsNullOrWhiteSpace(key) || string.IsNullOrWhiteSpace(value))
                throw new PSArgumentException($"InstallerProperty entries must use Name=Value form. Invalid value: '{rawValue}'.");

            result[key] = value;
        }

        return result;
    }

    private static string? NormalizeNullable(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value!.Trim();

    private PowerForgeReleaseRequest BuildRequest(
        string configFullPath,
        PowerForgeReleaseRequest defaults,
        IDictionary<string, object>? boundParameters)
    {
        return PowerForgeReleaseRequestMapper.Build(configFullPath, defaults, BuildInvocationOptions(boundParameters));
    }

    private PowerForgeReleaseInvocationOptions BuildInvocationOptions(IDictionary<string, object>? boundParameters)
    {
        var options = new PowerForgeReleaseInvocationOptions
        {
            PlanOnly = Plan.IsPresent,
            ValidateOnly = Validate.IsPresent,
            PackagesOnly = PackagesOnly.IsPresent,
            ModuleOnly = ModuleOnly.IsPresent,
            ToolsOnly = ResolveRequestedFlag(boundParameters, nameof(ToolsOnly)),
            PublishNuget = ResolveRequestedFlag(boundParameters, nameof(PublishNuget)),
            PublishProjectGitHub = ResolveRequestedFlag(boundParameters, nameof(PublishProjectGitHub)),
            PublishToolGitHub = ResolveRequestedFlag(boundParameters, nameof(PublishToolGitHub)),
            SubmitWinget = ResolveWingetSubmitFlag(boundParameters),
            WingetSubmitMode = ParseWingetSubmitMode(WingetSubmitMode),
            WingetSubmitToolPath = NormalizeNullable(WingetToolPath),
            WingetSubmitTokenEnvName = NormalizeNullable(WingetTokenEnvName),
            WingetSubmitTokenFilePath = NormalizeNullable(WingetTokenFilePath),
            WingetSubmitPrTitle = NormalizeNullable(WingetPullRequestTitle),
            WingetSubmitNoOpen = ResolveRequestedFlag(boundParameters, nameof(WingetOpenBrowser)) == true ? false : null,
            WingetSubmitReplace = ResolveRequestedFlag(boundParameters, nameof(WingetReplace)),
            WingetSubmitReplaceVersion = NormalizeNullable(WingetReplaceVersion),
            WingetSubmitAllowInteractiveAuthentication = ResolveRequestedFlag(boundParameters, nameof(WingetAllowInteractiveAuthentication)),
            WingetSubmitTimeoutSeconds = WingetTimeoutSeconds,
            ModuleFramework = NormalizeNullable(ModuleFramework),
            ModuleRunMode = ModuleRunMode,
            ModuleNoDotnetBuild = ResolveRequestedFlag(boundParameters, nameof(ModuleNoDotnetBuild)),
            ModuleNoSign = ResolveRequestedFlag(boundParameters, nameof(ModuleNoSign)),
            ModuleSkipInstall = ResolveRequestedFlag(boundParameters, nameof(ModuleSkipInstall)),
            ModuleSignModule = ResolveRequestedFlag(boundParameters, nameof(ModuleSignModule)),
            ModuleTimeoutSeconds = ModuleTimeoutSeconds,
            ModuleCertificateThumbprint = NormalizeNullable(ModuleCertificateThumbprint),
            ModuleSignIncludeBinaries = ResolveRequestedFlag(boundParameters, nameof(ModuleSignIncludeBinaries)),
            ModuleSignIncludeInternals = ResolveRequestedFlag(boundParameters, nameof(ModuleSignIncludeInternals)),
            ModuleSignIncludeExe = ResolveRequestedFlag(boundParameters, nameof(ModuleSignIncludeExe)),
            ModuleDiagnosticsBaselinePath = NormalizeNullable(ModuleDiagnosticsBaselinePath),
            ModuleGenerateDiagnosticsBaseline = ResolveRequestedFlag(boundParameters, nameof(ModuleGenerateDiagnosticsBaseline)),
            ModuleUpdateDiagnosticsBaseline = ResolveRequestedFlag(boundParameters, nameof(ModuleUpdateDiagnosticsBaseline)),
            ModuleFailOnNewDiagnostics = ResolveRequestedFlag(boundParameters, nameof(ModuleFailOnNewDiagnostics)),
            ModuleFailOnDiagnosticsSeverity = NormalizeNullable(ModuleFailOnDiagnosticsSeverity),
            SkipWorkspaceValidation = SkipWorkspaceValidation.IsPresent,
            SkipRestore = SkipRestore.IsPresent,
            SkipBuild = SkipBuild.IsPresent,
            SkipReleaseChecksums = SkipReleaseChecksums.IsPresent,
            KeepSymbols = ResolveRequestedFlag(boundParameters, nameof(KeepSymbols)),
            EnableSigning = ResolveRequestedFlag(boundParameters, nameof(Sign)),
            Configuration = NormalizeNullable(Configuration),
            EffectiveConfigurationPath = NormalizeNullable(EffectiveConfigurationPath),
            SourceRepositoryRoot = NormalizeNullable(SourceRepositoryRoot),
            ExpectedSourceRevision = NormalizeNullable(ExpectedSourceRevision),
            SourceInputPaths = SourceInputPath ?? Array.Empty<string>(),
            ModuleHostPath = NormalizeNullable(ModuleHostPath),
            ReleaseVersion = NormalizeNullable(ReleaseVersion),
            NativeArchiveRoot = NormalizeNullable(NativeArchiveRoot) is { } archiveRoot
                ? SessionState.Path.GetUnresolvedProviderPathFromPSPath(archiveRoot)
                : null,
            ModuleVersion = NormalizeNullable(ModuleVersion),
            ModulePreReleaseTag = NormalizeNullable(ModulePreReleaseTag),
            WorkspaceConfigPath = NormalizeNullable(WorkspaceConfigPath),
            WorkspaceProfile = NormalizeNullable(WorkspaceProfile),
            WorkspaceTestimoXRoot = NormalizeNullable(WorkspaceTestimoXRoot),
            SignTimeoutSeconds = SignTimeoutSeconds,
            OutputRoot = NormalizeNullable(OutputRoot),
            StageRoot = NormalizeNullable(StageRoot),
            ManifestJsonPath = NormalizeNullable(ManifestJsonPath),
            AllowOutputOutsideProjectRoot = AllowOutputOutsideProjectRoot.IsPresent,
            AllowManifestOutsideProjectRoot = AllowManifestOutsideProjectRoot.IsPresent,
            ChecksumsPath = NormalizeNullable(ChecksumsPath),
            SignProfile = NormalizeNullable(SignProfile),
            SignToolPath = NormalizeNullable(SignToolPath),
            SignThumbprint = NormalizeNullable(SignThumbprint),
            SignSubjectName = NormalizeNullable(SignSubjectName),
            SignOnMissingTool = SignOnMissingTool,
            SignOnFailure = SignOnFailure,
            SignTimestampUrl = NormalizeNullable(SignTimestampUrl),
            SignDescription = NormalizeNullable(SignDescription),
            SignUrl = NormalizeNullable(SignUrl),
            SignCsp = NormalizeNullable(SignCsp),
            SignKeyContainer = NormalizeNullable(SignKeyContainer),
            PackageSignThumbprint = NormalizeNullable(PackageSignThumbprint),
            PackageSignStore = NormalizeNullable(PackageSignStore),
            PackageSignTimestampUrl = NormalizeNullable(PackageSignTimestampUrl),
            AppleAction = AppleAction,
            AppleMarketingVersion = NormalizeNullable(AppleVersion),
            AppleSourceCommit = NormalizeNullable(AppleSourceCommit),
            AppleExpectedPlanSha256 = NormalizeNullable(AppleExpectedPlanSha256),
            AppleShipTestFlightTargets = NormalizeStrings(AppleShipTestFlightTarget),
            AppleShipAppStoreTargets = NormalizeStrings(AppleShipAppStoreTarget),
            AppleShipReuseRemoteScreenshots = !AppleShipSyncScreenshots.IsPresent,
            AppleActionConfirmed = ConfirmAppleAction.IsPresent,
            AppleAdoptExistingBuild = AdoptExistingAppleBuild.IsPresent,
            AppleResume = ResolveMutuallyExclusiveFlag(
                boundParameters,
                nameof(AppleResume),
                nameof(NoAppleResume)),
            AppleWaitForProcessing = ResolveMutuallyExclusiveFlag(
                boundParameters,
                nameof(AppleWaitForProcessing),
                nameof(NoAppleWaitForProcessing)),
            AppleProcessingTimeoutSeconds = AppleProcessingTimeoutSeconds,
            ApplePollIntervalSeconds = ApplePollIntervalSeconds,
            AppleSummaryOnly = AppleSummary.IsPresent
        };

        if (boundParameters?.ContainsKey(nameof(WorkspaceEnableFeature)) == true)
            options.WorkspaceEnableFeatures = NormalizeStrings(WorkspaceEnableFeature);
        if (boundParameters?.ContainsKey(nameof(WorkspaceDisableFeature)) == true)
            options.WorkspaceDisableFeatures = NormalizeStrings(WorkspaceDisableFeature);
        if (boundParameters?.ContainsKey(nameof(Target)) == true)
            options.Targets = NormalizeStrings(Target);
        if (boundParameters?.ContainsKey(nameof(Runtimes)) == true)
            options.Runtimes = NormalizeStrings(Runtimes);
        if (boundParameters?.ContainsKey(nameof(Frameworks)) == true)
            options.Frameworks = NormalizeStrings(Frameworks);
        if (boundParameters?.ContainsKey(nameof(Styles)) == true)
            options.Styles = Styles?.Distinct().ToArray() ?? Array.Empty<DotNetPublishStyle>();
        if (boundParameters?.ContainsKey(nameof(Flavors)) == true)
            options.Flavors = ParseFlavors(Flavors);
        if (boundParameters?.ContainsKey(nameof(ToolOutput)) == true)
            options.ToolOutputs = ParseToolOutputs(ToolOutput);
        if (boundParameters?.ContainsKey(nameof(SkipToolOutput)) == true)
            options.SkipToolOutputs = ParseToolOutputs(SkipToolOutput);
        if (boundParameters?.ContainsKey(nameof(InstallerProperty)) == true)
            options.InstallerMsBuildProperties = ParseKeyValuePairs(InstallerProperty);

        return options;
    }

    private static bool? ResolveMutuallyExclusiveFlag(
        IDictionary<string, object>? boundParameters,
        string enabledName,
        string disabledName)
    {
        var enabled = boundParameters?.ContainsKey(enabledName) == true;
        var disabled = boundParameters?.ContainsKey(disabledName) == true;
        if (enabled && disabled)
            throw new PSArgumentException($"Use only one of -{enabledName} or -{disabledName}.");
        return enabled ? true : disabled ? false : null;
    }

    private static PowerForgeToolReleaseFlavor[] ParseFlavors(string[]? values)
    {
        if (values is null || values.Length == 0)
            return Array.Empty<PowerForgeToolReleaseFlavor>();

        return values
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(value => value.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(ParseFlavor)
            .ToArray();
    }

    private static PowerForgeToolReleaseFlavor ParseFlavor(string value)
    {
        if (Enum.TryParse(value, ignoreCase: true, out PowerForgeToolReleaseFlavor flavor))
            return flavor;

        throw new PSArgumentException(
            $"Unknown release flavor '{value}'. Expected one of: {string.Join(", ", Enum.GetNames(typeof(PowerForgeToolReleaseFlavor)))}");
    }

    private static PowerForgeReleaseToolOutputKind[] ParseToolOutputs(string[]? values)
    {
        if (values is null || values.Length == 0)
            return Array.Empty<PowerForgeReleaseToolOutputKind>();

        return values
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(value => value.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(ParseToolOutput)
            .ToArray();
    }

    private static PowerForgeReleaseToolOutputKind ParseToolOutput(string value)
    {
        if (Enum.TryParse(value, ignoreCase: true, out PowerForgeReleaseToolOutputKind kind))
            return kind;

        throw new PSArgumentException(
            $"Unknown tool output '{value}'. Expected one of: {string.Join(", ", Enum.GetNames(typeof(PowerForgeReleaseToolOutputKind)))}");
    }
}
