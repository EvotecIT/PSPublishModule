namespace PowerForge;

/// <summary>
/// A dotnet publish target entry (project + publish settings).
/// </summary>
public sealed class DotNetPublishTarget
{
    /// <summary>Friendly name used in output folders and summaries.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Optional project catalog ID. When set, resolves project path from <c>DotNetPublishSpec.Projects</c>.</summary>
    public string? ProjectId { get; set; }

    /// <summary>Path to the project file (*.csproj) to publish.</summary>
    public string ProjectPath { get; set; } = string.Empty;

    /// <summary>Target kind (optional; affects heuristics like executable discovery).</summary>
    public DotNetPublishTargetKind Kind { get; set; } = DotNetPublishTargetKind.Unknown;

    /// <summary>Optional supported runtime set. Supplies the default target matrix and rejects incompatible runtime overrides.</summary>
    public string[] SupportedRuntimes { get; set; } = Array.Empty<string>();

    /// <summary>Publish options for this target.</summary>
    public DotNetPublishPublishOptions Publish { get; set; } = new();
}

/// <summary>
/// Publish options for a single target.
/// </summary>
public sealed class DotNetPublishPublishOptions
{
    /// <summary>
    /// Publish style (Portable/AOT etc).
    /// </summary>
    public DotNetPublishStyle Style { get; set; } = DotNetPublishStyle.Portable;

    /// <summary>
    /// Optional publish styles to expand as a matrix dimension.
    /// When provided and non-empty, this takes precedence over <see cref="Style"/>.
    /// </summary>
    public DotNetPublishStyle[] Styles { get; set; } = Array.Empty<DotNetPublishStyle>();

    /// <summary>
    /// Target framework to publish (e.g. net10.0, net10.0-windows).      
    /// </summary>
    public string Framework { get; set; } = string.Empty;

    /// <summary>
    /// Optional target frameworks to publish (e.g. net10.0, net10.0-windows).
    /// When provided and non-empty, this takes precedence over <see cref="Framework"/>.
    /// </summary>
    public string[] Frameworks { get; set; } = Array.Empty<string>();

    /// <summary>
    /// Runtime identifiers to publish for. When omitted/empty, uses <see cref="DotNetPublishDotNetOptions.Runtimes"/>.
    /// </summary>
    public string[] Runtimes { get; set; } = Array.Empty<string>();

    /// <summary>
    /// Optional output path template. Supports tokens: {target}, {rid}, {framework}, {style}, {configuration}.
    /// When omitted, defaults to <c>Artifacts/DotNetPublish/{target}/{rid}/{framework}/{style}</c>.
    /// </summary>
    public string? OutputPath { get; set; }

    /// <summary>
    /// When true, publishes into a temporary staging directory and then copies the output to the final directory.
    /// </summary>
    public bool UseStaging { get; set; } = true;

    /// <summary>
    /// When true, clears the final output directory before copying new files.
    /// </summary>
    public bool ClearOutput { get; set; } = true;

    /// <summary>
    /// When true, applies aggressive cleanup (recursive removals) to reduce output size.
    /// </summary>
    public bool Slim { get; set; } = true;

    /// <summary>
    /// When true, keeps debug symbols (*.pdb). Default: false.
    /// </summary>
    public bool KeepSymbols { get; set; }

    /// <summary>
    /// When true, keeps documentation files (*.xml, *.pdf). Default: false.
    /// </summary>
    public bool KeepDocs { get; set; }

    /// <summary>
    /// When true, prunes the <c>ref/</c> folder from publish output (where applicable).
    /// </summary>
    public bool PruneReferences { get; set; } = true;

    /// <summary>
    /// When true, creates a zip file next to the output directory.
    /// </summary>
    public bool Zip { get; set; }

    /// <summary>
    /// Optional zip output path. Supports the same tokens as <see cref="OutputPath"/>.
    /// When omitted, a zip is created in the parent directory of the output folder.
    /// </summary>
    public string? ZipPath { get; set; }

    /// <summary>
    /// Optional zip name template (when <see cref="ZipPath"/> is not provided). Supports tokens: {target}, {rid}, {framework}, {style}, {configuration}.
    /// Default: {target}-{framework}-{rid}-{style}.zip
    /// </summary>
    public string? ZipNameTemplate { get; set; }

    /// <summary>
    /// Optional executable rename (applied after publish). For Windows runtimes, <c>.exe</c> is appended when missing.
    /// Must be a file name without folders. Publishing fails when the output has no program matching the
    /// project identity, or when the program can't be renamed.
    /// </summary>
    public string? RenameTo { get; set; }

    /// <summary>
    /// Optional expected signed product or assembly identity for the primary executable.
    /// When omitted, PowerForge derives the identity from the project file name and simple
    /// <c>Product</c>/<c>AssemblyName</c> project properties.
    /// </summary>
    public string? ExecutableIdentity { get; set; }

    /// <summary>
    /// Optional ReadyToRun toggle for non-AOT publish styles. When null, the project default is used.
    /// </summary>
    public bool? ReadyToRun { get; set; }

    /// <summary>
    /// Optional publish-specific MSBuild properties passed as <c>/p:Name=Value</c>.
    /// Values here override matching entries from <see cref="DotNetPublishDotNetOptions.MsBuildProperties"/>.
    /// </summary>
    public Dictionary<string, string>? MsBuildProperties { get; set; }

    /// <summary>
    /// Optional style-specific publish overrides keyed by <see cref="DotNetPublishStyle"/> name.
    /// These overrides are applied after <see cref="MsBuildProperties"/> for the selected style.
    /// </summary>
    public Dictionary<string, DotNetPublishStyleOverride>? StyleOverrides { get; set; }

    /// <summary>
    /// Optional signing configuration (Windows only).
    /// </summary>
    public DotNetPublishSignOptions? Sign { get; set; }

    /// <summary>
    /// Optional named signing profile reference used when <see cref="Sign"/> is not set.
    /// </summary>
    public string? SignProfile { get; set; }

    /// <summary>
    /// Optional partial overrides applied on top of <see cref="SignProfile"/>.
    /// Ignored when <see cref="Sign"/> is set.
    /// </summary>
    public DotNetPublishSignPatch? SignOverrides { get; set; }

    /// <summary>
    /// Optional service package settings (script generation + metadata).
    /// </summary>
    public DotNetPublishServicePackageOptions? Service { get; set; }

    /// <summary>
    /// Optional preserve/restore state rules applied around publish.
    /// Useful for rebuild scenarios where config/data/log/license files should survive deployment.
    /// </summary>
    public DotNetPublishStatePreservationOptions? State { get; set; }

    /// <summary>
    /// Optional component list and license texts of the packages built into the program.
    /// Written before signing and zipping, so both cover them.
    /// </summary>
    public DotNetPublishComponentOptions? Components { get; set; }
}

/// <summary>
/// Style-specific publish overrides for a single target.
/// </summary>
public sealed class DotNetPublishStyleOverride
{
    /// <summary>
    /// Optional publish-specific MSBuild properties passed as <c>/p:Name=Value</c>.
    /// Values here override matching entries from both global and target-level properties.
    /// </summary>
    public Dictionary<string, string>? MsBuildProperties { get; set; }
}

/// <summary>
/// Windows code-signing options for published outputs.
/// </summary>
public sealed class DotNetPublishSignOptions
{
    /// <summary>Signing provider. Local certificate-store signing remains the default.</summary>
    public DotNetPublishSigningProvider Provider { get; set; } = DotNetPublishSigningProvider.CertificateStore;

    /// <summary>Azure Artifact Signing settings used only when <see cref="Provider"/> selects it.</summary>
    public DotNetPublishAzureArtifactSigningOptions? AzureArtifactSigning { get; set; }

    /// <summary>Enables Authenticode signing of executables under the output folder.</summary>
    public bool Enabled { get; set; }

    /// <summary>Opts into signing *.dll files in addition to executables.</summary>
    public bool IncludeDlls { get; set; }

    /// <summary>Explicitly replaces existing signatures instead of preserving already signed files.</summary>
    public bool OverwriteSigned { get; set; }

    /// <summary>Optional path to signtool.exe (defaults to "signtool.exe").</summary>
    public string? ToolPath { get; set; } = "signtool.exe";

    /// <summary>
    /// Policy applied when signing is enabled but signtool cannot be resolved or current OS cannot sign.
    /// </summary>
    public DotNetPublishPolicyMode OnMissingTool { get; set; } = DotNetPublishPolicyMode.Warn;

    /// <summary>
    /// Policy applied when signing a specific file fails.
    /// </summary>
    public DotNetPublishPolicyMode OnSignFailure { get; set; } = DotNetPublishPolicyMode.Warn;

    /// <summary>Maximum time allowed for each signtool invocation. Defaults to 300 seconds.</summary>
    public int TimeoutSeconds { get; set; } = 300;

    /// <summary>Optional certificate thumbprint (SHA1) used for signing (signtool /sha1).</summary>
    public string? Thumbprint { get; set; }

    /// <summary>Optional certificate subject name used for signing (signtool /n).</summary>
    public string? SubjectName { get; set; }

    /// <summary>Optional timestamp URL (signtool /tr). Default: http://timestamp.digicert.com</summary>
    public string? TimestampUrl { get; set; } = "http://timestamp.digicert.com";

    /// <summary>Optional signature description (signtool /d).</summary>
    public string? Description { get; set; }

    /// <summary>Optional URL displayed in signature (signtool /du).</summary>
    public string? Url { get; set; }

    /// <summary>Optional CSP name (signtool /csp).</summary>
    public string? Csp { get; set; }

    /// <summary>Optional key container name (signtool /kc).</summary>
    public string? KeyContainer { get; set; }
}

/// <summary>
/// Partial signing overrides used with named signing profiles.
/// </summary>
public sealed class DotNetPublishSignPatch
{
    /// <summary>Optional signing provider override.</summary>
    public DotNetPublishSigningProvider? Provider { get; set; }

    /// <summary>Optional Azure Artifact Signing settings replacement.</summary>
    public DotNetPublishAzureArtifactSigningOptions? AzureArtifactSigning { get; set; }

    /// <summary>Optional enable/disable override.</summary>
    public bool? Enabled { get; set; }

    /// <summary>Optional include-DLLs override. Set <c>false</c> to explicitly disable DLL signing even if the base profile enables it.</summary>
    public bool? IncludeDlls { get; set; }

    /// <summary>Optional existing-signature overwrite override.</summary>
    public bool? OverwriteSigned { get; set; }

    /// <summary>Optional path to signtool.exe override.</summary>
    public string? ToolPath { get; set; }

    /// <summary>Optional missing-tool policy override.</summary>
    public DotNetPublishPolicyMode? OnMissingTool { get; set; }

    /// <summary>Optional sign-failure policy override.</summary>
    public DotNetPublishPolicyMode? OnSignFailure { get; set; }

    /// <summary>Optional per-file signtool timeout override in seconds.</summary>
    public int? TimeoutSeconds { get; set; }

    /// <summary>Optional certificate thumbprint override.</summary>
    public string? Thumbprint { get; set; }

    /// <summary>Optional certificate subject override.</summary>
    public string? SubjectName { get; set; }

    /// <summary>Optional timestamp server override.</summary>
    public string? TimestampUrl { get; set; }

    /// <summary>Optional signature description override.</summary>
    public string? Description { get; set; }

    /// <summary>Optional signature URL override.</summary>
    public string? Url { get; set; }

    /// <summary>Optional CSP override.</summary>
    public string? Csp { get; set; }

    /// <summary>Optional key container override.</summary>
    public string? KeyContainer { get; set; }
}

/// <summary>Configuration for the Azure Artifact Signing SignTool integration.</summary>
public sealed class DotNetPublishAzureArtifactSigningOptions
{
    /// <summary>Artifact Signing account endpoint, for example <c>https://wus.codesigning.azure.net/</c>.</summary>
    public string? Endpoint { get; set; }

    /// <summary>Artifact Signing account name.</summary>
    public string? AccountName { get; set; }

    /// <summary>Certificate profile name within the account.</summary>
    public string? CertificateProfileName { get; set; }

    /// <summary>Path to the Azure.CodeSigning.Dlib.dll SignTool integration library.</summary>
    public string? DlibPath { get; set; }

    /// <summary>Optional correlation identifier recorded by Artifact Signing.</summary>
    public string? CorrelationId { get; set; }

    /// <summary>Optional DefaultAzureCredential implementations to exclude.</summary>
    public string[]? ExcludeCredentials { get; set; }
}

/// <summary>
/// Service package settings for published outputs.
/// </summary>
public sealed class DotNetPublishServicePackageOptions
{
    /// <summary>
    /// Optional Windows service name. Defaults to target name when omitted.
    /// </summary>
    public string? ServiceName { get; set; }

    /// <summary>
    /// Optional display name shown in service manager. Defaults to <see cref="ServiceName"/>.
    /// </summary>
    public string? DisplayName { get; set; }

    /// <summary>
    /// Optional service description. Defaults to "&lt;ServiceName&gt; service".
    /// </summary>
    public string? Description { get; set; }

    /// <summary>
    /// Optional executable path relative to output folder.
    /// When omitted, the pipeline attempts to auto-detect the main executable.
    /// </summary>
    public string? ExecutablePath { get; set; }

    /// <summary>
    /// Optional command-line arguments appended to the service executable path.
    /// </summary>
    public string? Arguments { get; set; }

    /// <summary>
    /// When true, generates <c>Install-Service.ps1</c>. Also forced when <see cref="GenerateRunOnceScript"/> is true.
    /// </summary>
    public bool GenerateInstallScript { get; set; } = true;

    /// <summary>
    /// When true, generates <c>Uninstall-Service.ps1</c>.
    /// </summary>
    public bool GenerateUninstallScript { get; set; } = true;

    /// <summary>
    /// When true, generates <c>Run-Once.ps1</c> that invokes the install script and starts the service.
    /// </summary>
    public bool GenerateRunOnceScript { get; set; }

    /// <summary>
    /// Optional service lifecycle execution behavior (stop/delete/install/start/verify).
    /// </summary>
    public DotNetPublishServiceLifecycleOptions? Lifecycle { get; set; }

    /// <summary>
    /// Optional service recovery policy (SC failure actions).
    /// </summary>
    public DotNetPublishServiceRecoveryOptions? Recovery { get; set; }

    /// <summary>
    /// Optional config bootstrap copy rules (example -> runtime config when missing).
    /// </summary>
    public DotNetPublishConfigBootstrapRule[] ConfigBootstrap { get; set; } = Array.Empty<DotNetPublishConfigBootstrapRule>();

    /// <summary>
    /// Optional upgrade cleanup. When set, <c>Install-Service.ps1</c> moves files that an earlier version of the
    /// package shipped and this version no longer ships into a dated backup folder.
    /// </summary>
    public DotNetPublishServiceFileCleanupOptions? FileCleanup { get; set; }

    /// <summary>
    /// When true, <c>Install-Service.ps1</c> and the service lifecycle register a new service with a delayed automatic
    /// start. An update keeps the start mode of the installed service.
    /// </summary>
    public bool DelayedAutoStart { get; set; }

    /// <summary>
    /// Optional installation from the package. When set, the package gets a <c>Deploy-Service.ps1</c> that installs the
    /// service or updates the installed one, and puts the earlier version back when that fails.
    /// </summary>
    public DotNetPublishServiceDeploymentOptions? Deployment { get; set; }
}

/// <summary>
/// Installation of a service package with the generated <c>Deploy-Service.ps1</c>.
/// </summary>
/// <remarks>
/// The script runs from the package, outside the installation, and calls <c>Install-Service.ps1</c>, which is always
/// generated with it. It never replaces files that <see cref="DotNetPublishServicePackageOptions.ConfigBootstrap"/>
/// creates; it copies them only when they are missing.
/// </remarks>
public sealed class DotNetPublishServiceDeploymentOptions
{
    /// <summary>
    /// Folder of a new service. Environment variables are expanded on the computer that installs it.
    /// Default: <c>%ProgramFiles%\&lt;ServiceName&gt;</c>.
    /// </summary>
    public string? InstallPath { get; set; }

    /// <summary>
    /// Optional permissions of the installation folder. When omitted, the folder keeps the permissions it inherits.
    /// </summary>
    public DotNetPublishServiceProtectedFolderOptions? ProtectedFolder { get; set; }
}

/// <summary>
/// Leaves the folder of a new installation to SYSTEM, administrators and the account of the service.
/// </summary>
/// <remarks>
/// The account of the service can read the program, and change files only in the folders named here. An update leaves
/// permissions alone and warns when ordinary users can read or change files; <c>-ProtectFolder</c> then applies them.
/// </remarks>
public sealed class DotNetPublishServiceProtectedFolderOptions
{
    /// <summary>
    /// Further accounts or groups that can read the folder, as names or security identifiers (SIDs).
    /// </summary>
    public string[] ReadAccess { get; set; } = Array.Empty<string>();

    /// <summary>
    /// Folders in which the account of the service can change files, relative to the installation folder.
    /// </summary>
    public string[] WritablePaths { get; set; } = Array.Empty<string>();

    /// <summary>
    /// Optional arguments with which the service executable prints the folders it writes to, a full path on each line,
    /// and exits with 0. <c>--config</c> and the full path of the installed configuration follow when the service has one.
    /// The command runs from the package; a folder that it names beside the program is used in the installation.
    /// </summary>
    public string[] WritablePathsCommand { get; set; } = Array.Empty<string>();
}

/// <summary>
/// Upgrade cleanup for files that an earlier version of a service package shipped.
/// </summary>
/// <remarks>
/// Every service package records the files it ships in <c>ServicePackage.json</c>. After a successful install,
/// <c>Install-Service.ps1</c> stores that list in <c>ServicePackage.Installed.json</c>. On the next install, files
/// from the stored list, or matching <see cref="LegacyFiles"/>, that the new package does not ship are moved to
/// <see cref="BackupPath"/>. Files the package never shipped, and files matching <see cref="ProtectedPaths"/>, are
/// never touched.
/// </remarks>
public sealed class DotNetPublishServiceFileCleanupOptions
{
    /// <summary>
    /// Enables the cleanup. Default: <c>true</c>.
    /// </summary>
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// Backup root, absolute or relative to the service folder. Each install that moves files creates a dated
    /// subfolder here. Default: <c>..\Backup</c> (a <c>Backup</c> folder next to the service folder).
    /// </summary>
    public string? BackupPath { get; set; }

    /// <summary>
    /// Paths relative to the service folder that cleanup never moves, such as settings, logs or databases.
    /// Wildcards are supported. A pattern without a folder separator matches names directly in the service
    /// folder; a pattern that matches a folder protects everything inside it.
    /// </summary>
    public string[] ProtectedPaths { get; set; } = Array.Empty<string>();

    /// <summary>
    /// Files or folders that versions released before the package recorded its file list used to ship, relative to
    /// the service folder. Wildcards follow the same rules as <see cref="ProtectedPaths"/>; a matching folder is
    /// treated as shipped together with everything inside it.
    /// </summary>
    public string[] LegacyFiles { get; set; } = Array.Empty<string>();
}

/// <summary>
/// Preserve/restore options for stateful files and folders in publish output.
/// </summary>
public sealed class DotNetPublishStatePreservationOptions
{
    /// <summary>
    /// Enables state preservation around publish.
    /// </summary>
    public bool Enabled { get; set; }

    /// <summary>
    /// Optional storage path template for preserved state.
    /// Supports tokens: {target}, {rid}, {framework}, {style}, {configuration}.
    /// Default: <c>Artifacts/DotNetPublish/State/{target}/{rid}/{framework}/{style}</c>.
    /// </summary>
    public string? StoragePath { get; set; }

    /// <summary>
    /// When true, clears the storage path before preserving state.
    /// </summary>
    public bool ClearStorage { get; set; } = true;

    /// <summary>
    /// Policy applied when a configured source path does not exist during preserve.
    /// </summary>
    public DotNetPublishPolicyMode OnMissingSource { get; set; } = DotNetPublishPolicyMode.Warn;

    /// <summary>
    /// Policy applied when restore copy operations fail.
    /// </summary>
    public DotNetPublishPolicyMode OnRestoreFailure { get; set; } = DotNetPublishPolicyMode.Warn;

    /// <summary>
    /// Source/destination rules to preserve and restore.
    /// </summary>
    public DotNetPublishStateRule[] Rules { get; set; } = Array.Empty<DotNetPublishStateRule>();
}

/// <summary>
/// Single preserve/restore rule for stateful files/folders.
/// </summary>
public sealed class DotNetPublishStateRule
{
    /// <summary>
    /// Source path relative to publish output directory to preserve.
    /// </summary>
    public string SourcePath { get; set; } = string.Empty;

    /// <summary>
    /// Optional destination path relative to publish output for restore.
    /// When omitted, <see cref="SourcePath"/> is used.
    /// </summary>
    public string? DestinationPath { get; set; }

    /// <summary>
    /// When true, restore overwrites existing files in destination.
    /// </summary>
    public bool Overwrite { get; set; } = true;
}

/// <summary>
/// Service lifecycle execution options.
/// </summary>
public sealed class DotNetPublishServiceLifecycleOptions
{
    /// <summary>
    /// Enables service lifecycle execution for this target/runtime combination.
    /// </summary>
    public bool Enabled { get; set; }

    /// <summary>
    /// Service lifecycle execution mode.
    /// Default: <see cref="DotNetPublishServiceLifecycleMode.Step"/>.
    /// </summary>
    public DotNetPublishServiceLifecycleMode Mode { get; set; } = DotNetPublishServiceLifecycleMode.Step;

    /// <summary>
    /// When true, stops an existing service before delete/install.
    /// </summary>
    public bool StopIfExists { get; set; } = true;

    /// <summary>
    /// When true, deletes an existing service before install.
    /// </summary>
    public bool DeleteIfExists { get; set; } = true;

    /// <summary>
    /// When true, creates/recreates service definition from package metadata.
    /// </summary>
    public bool Install { get; set; } = true;

    /// <summary>
    /// When true, starts the service after install.
    /// </summary>
    public bool Start { get; set; } = true;

    /// <summary>
    /// When true, verifies service state after actions complete.
    /// </summary>
    public bool Verify { get; set; } = true;

    /// <summary>
    /// Stop wait timeout in seconds when waiting for service to stop.
    /// </summary>
    public int StopTimeoutSeconds { get; set; } = 30;

    /// <summary>
    /// Optional HTTP readiness checks executed after service state verification.
    /// </summary>
    public DotNetPublishServiceHealthCheck[] HealthChecks { get; set; } = Array.Empty<DotNetPublishServiceHealthCheck>();

    /// <summary>
    /// When true, logs intended actions without changing local services.
    /// </summary>
    public bool WhatIf { get; set; }

    /// <summary>
    /// Policy used when lifecycle is enabled on non-Windows platforms.
    /// </summary>
    public DotNetPublishPolicyMode OnUnsupportedPlatform { get; set; } = DotNetPublishPolicyMode.Warn;

    /// <summary>
    /// Policy used for lifecycle command failures.
    /// </summary>
    public DotNetPublishPolicyMode OnExecutionFailure { get; set; } = DotNetPublishPolicyMode.Fail;
}

/// <summary>
/// HTTP readiness check executed by a service lifecycle verification step.
/// </summary>
public sealed class DotNetPublishServiceHealthCheck
{
    /// <summary>
    /// Optional check identifier used in logs and failure messages.
    /// </summary>
    public string? Id { get; set; }

    /// <summary>
    /// Absolute HTTP or HTTPS endpoint to poll.
    /// Supports service lifecycle tokens such as {serviceName}, {outputDir}, and {executablePath}.
    /// </summary>
    public string Uri { get; set; } = string.Empty;

    /// <summary>
    /// Expected HTTP status code. Defaults to 200.
    /// </summary>
    public int ExpectedStatusCode { get; set; } = 200;

    /// <summary>
    /// Optional dot-separated JSON path to validate in the response body.
    /// Array indexes can be expressed as property[0].
    /// </summary>
    public string? JsonPath { get; set; }

    /// <summary>
    /// Optional expected JSON scalar value at <see cref="JsonPath"/>.
    /// When omitted, the check only verifies that the path exists.
    /// </summary>
    public string? ExpectedValue { get; set; }

    /// <summary>
    /// Maximum time in seconds to wait for the endpoint to pass.
    /// </summary>
    public int TimeoutSeconds { get; set; } = 30;

    /// <summary>
    /// Delay in milliseconds between polling attempts.
    /// </summary>
    public int PollIntervalMilliseconds { get; set; } = 500;

    /// <summary>
    /// Policy used when the health check does not pass before timeout.
    /// </summary>
    public DotNetPublishPolicyMode OnFailure { get; set; } = DotNetPublishPolicyMode.Fail;
}

/// <summary>
/// Service recovery policy options applied after service install.
/// </summary>
public sealed class DotNetPublishServiceRecoveryOptions
{
    /// <summary>
    /// Enables applying service recovery policy via <c>sc.exe failure</c>.
    /// </summary>
    public bool Enabled { get; set; }

    /// <summary>
    /// Reset period in seconds for failure count.
    /// </summary>
    public int ResetPeriodSeconds { get; set; } = 86400;

    /// <summary>
    /// Delay in seconds before restart actions.
    /// </summary>
    public int RestartDelaySeconds { get; set; } = 60;

    /// <summary>
    /// Optional ordered restart delays in seconds. When empty, <see cref="RestartDelaySeconds"/>
    /// is repeated for three recovery attempts for backward compatibility.
    /// </summary>
    public int[] RestartDelaySequenceSeconds { get; set; } = Array.Empty<int>();

    /// <summary>
    /// When true, enables recovery actions for non-crash failures.
    /// </summary>
    public bool ApplyToNonCrashFailures { get; set; } = true;

    /// <summary>
    /// Policy used when recovery configuration command fails.
    /// </summary>
    public DotNetPublishPolicyMode OnFailure { get; set; } = DotNetPublishPolicyMode.Warn;
}

/// <summary>
/// Config bootstrap rule for copying template/example files into runtime paths.
/// </summary>
public sealed class DotNetPublishConfigBootstrapRule
{
    /// <summary>
    /// Source path relative to publish output folder.
    /// </summary>
    public string SourcePath { get; set; } = string.Empty;

    /// <summary>
    /// Destination path relative to publish output folder.
    /// </summary>
    public string DestinationPath { get; set; } = string.Empty;

    /// <summary>
    /// When true, allows overwriting an existing destination file. Default: false.
    /// </summary>
    public bool Overwrite { get; set; }

    /// <summary>
    /// Policy used when source file is missing.
    /// </summary>
    public DotNetPublishPolicyMode OnMissingSource { get; set; } = DotNetPublishPolicyMode.Warn;
}
