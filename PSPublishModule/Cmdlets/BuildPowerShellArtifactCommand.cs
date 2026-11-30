using System;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Linq;
using System.Management.Automation;
using System.Threading.Tasks;
using PowerForge;

namespace PSPublishModule;

/// <summary>
/// Builds a packaged executable, typed CLR library, or importable binary/hybrid module from PowerShell source.
/// </summary>
/// <example>
/// <summary>Build after reviewing the selection in PowerShell, the desktop app, or the CLI</summary>
/// <code>Build-PowerShellArtifact -Path .\tool.ps1 -ReviewedCheck .\tool.review.json</code>
/// </example>
/// <example>
/// <summary>Build a module from a separately reviewed dependency graph</summary>
/// <code>$lock = (powerforge powershell analyze .\MyModule --output json | ConvertFrom-Json).result.dependencyGraph; Build-PowerShellArtifact -Path .\MyModule -EmitSource -DependencyLock $lock</code>
/// </example>
/// <example>
/// <summary>Package a standalone script as a single-file executable</summary>
/// <code>Build-PowerShellArtifact -Path .\tool.ps1 -AllowUnreviewedDependencies</code>
/// </example>
/// <example>
/// <summary>Compile several loose scripts into one typed cmdlet module</summary>
/// <code>Build-PowerShellArtifact -Path .\Public\Get-One.ps1, .\Public\Get-Two.ps1 -Kind BinaryModule -AllowUnreviewedDependencies</code>
/// </example>
[Cmdlet("Build", "PowerShellArtifact", SupportsShouldProcess = true)]
[OutputType(typeof(PowerShellCompilationBuildResult))]
public sealed class BuildPowerShellArtifactCommand : AsyncPSCmdlet
{
    /// <summary>One PowerShell script/module path, or several loose .ps1 files for a typed library or strict binary module.</summary>
    [Parameter(Mandatory = true, Position = 0)]
    [ValidateNotNullOrEmpty]
    public string[] Path { get; set; } = Array.Empty<string>();

    /// <summary>Explicit root .ps1 application entrypoint when several script paths are supplied for an executable.</summary>
    [Parameter]
    public string? EntryPoint { get; set; }

    /// <summary>Optional artifact shape. Defaults to Executable for .ps1 and BinaryModule for module inputs.</summary>
    [Parameter]
    public PowerShellCompilationArtifactKind? Kind { get; set; }

    /// <summary>Destination for durable artifacts and the compilation manifest.</summary>
    [Parameter]
    public string? OutputDirectory { get; set; }

    /// <summary>Artifact file and assembly name. Defaults to the source file name.</summary>
    [Parameter]
    public string? Name { get; set; }

    /// <summary>Fallback policy. Defaults to Package for executables and Hybrid for module/library inputs. Analyze is not a build mode.</summary>
    [Parameter]
    public PowerShellCompilationMode? Mode { get; set; }

    /// <summary>Optional payload policy. Declared includes manifest, explicit, and safely inferred resources.</summary>
    [Parameter]
    public PowerShellCompilationResourceMode ResourceMode { get; set; } = PowerShellCompilationResourceMode.Declared;

    /// <summary>Contained resource paths or glob patterns to include beside the artifact.</summary>
    [Parameter]
    public string[] IncludeResource { get; set; } = Array.Empty<string>();

    /// <summary>Contained resource paths or glob patterns to exclude from optional payload.</summary>
    [Parameter]
    public string[] ExcludeResource { get; set; } = Array.Empty<string>();

    /// <summary>Generated .NET target framework.</summary>
    [Parameter]
    [ValidateNotNullOrEmpty]
    public string TargetFramework { get; set; } = PowerShellCompilationTargetFrameworkPolicy.Default;

    /// <summary>Optional runtime identifier used when publishing an executable.</summary>
    [Parameter]
    public string? RuntimeIdentifier { get; set; }

    /// <summary>Include the .NET runtime when publishing an executable.</summary>
    [Parameter]
    public SwitchParameter SelfContained { get; set; }

    /// <summary>Publish an executable as one file.</summary>
    [Parameter]
    public bool SingleFile { get; set; } = true;

    /// <summary>Optional trimmed or native-AOT publication for a Strict typed executable.</summary>
    [Parameter]
    public PowerShellCompilationExecutableOptimization Optimization { get; set; }

    /// <summary>Explicit semantic, execution, and deployment target. Its kind and mode must match the resolved input.</summary>
    [Parameter]
    public PowerShellCompilationTargetContract? TargetContract { get; set; }

    /// <summary>Use the verified content-addressed generated-build cache.</summary>
    [Parameter]
    public bool UseBuildCache { get; set; } = true;

    /// <summary>Optional machine-local content-addressed build-cache root.</summary>
    [Parameter]
    public string? BuildCacheDirectory { get; set; }

    /// <summary>Authenticode-sign generated signable files before integrity hashes are recorded.</summary>
    [Parameter]
    public SwitchParameter SignArtifact { get; set; }

    /// <summary>Optional code-signing certificate thumbprint.</summary>
    [Parameter]
    public string? CertificateThumbprint { get; set; }

    /// <summary>Certificate store used for Authenticode signing.</summary>
    [Parameter]
    public CertificateStoreLocation CertificateStoreLocation { get; set; } = CertificateStoreLocation.CurrentUser;

    /// <summary>RFC3161 timestamp service used for Authenticode signing.</summary>
    [Parameter]
    public string TimeStampServer { get; set; } = "http://timestamp.digicert.com";

    /// <summary>Maximum time allowed for Authenticode signing.</summary>
    [Parameter]
    [ValidateRange(1, int.MaxValue)]
    public int SigningTimeoutSeconds { get; set; } = 120;

    /// <summary>Retain the generated project workspace for inspection.</summary>
    [Parameter]
    public SwitchParameter KeepBuildWorkspace { get; set; }

    /// <summary>Publish an independently buildable generated C# source project beside the artifact.</summary>
    [Parameter]
    public SwitchParameter EmitSource { get; set; }

    /// <summary>Publish a redacted semantic-only bound/lowered IR snapshot beside canonical evidence.</summary>
    [Parameter]
    public SwitchParameter EmitIrSnapshots { get; set; }

    /// <summary>Reviewed public ABI SHA-256 that the generated artifact must match.</summary>
    [Parameter]
    public string? ExpectedPublicAbiSha256 { get; set; }

    /// <summary>Maximum restore and compile time in seconds.</summary>
    [Parameter]
    [ValidateRange(1, int.MaxValue)]
    public int TimeoutSeconds { get; set; } = 300;

    /// <summary>Dependency graph produced by analysis and reviewed before this build.</summary>
    [Parameter]
    public PowerShellCompilationDependencyGraph? DependencyLock { get; set; }

    /// <summary>Review file from Test-PowerShellArtifact, the desktop app, or powerforge powershell check.</summary>
    [Parameter]
    public string? ReviewedCheck { get; set; }

    /// <summary>Explicitly allow a development build to resolve dependencies without a separately reviewed lock.</summary>
    [Parameter]
    public SwitchParameter AllowUnreviewedDependencies { get; set; }

    /// <inheritdoc />
    protected override async Task ProcessRecordAsync()
    {
        var requestedPaths = Path.Select(path => PowerShellArtifactPaths.Resolve(SessionState, path))
            .ToArray();
        var entryPointPath = string.IsNullOrWhiteSpace(EntryPoint)
            ? null
            : PowerShellArtifactPaths.Resolve(SessionState, EntryPoint!);
        if (Mode == PowerShellCompilationMode.Analyze)
        {
            ThrowTerminatingError(new ErrorRecord(
                new ArgumentException("Analyze mode reports eligibility and does not produce artifacts."),
                "PowerShellArtifactAnalyzeModeDoesNotBuild",
                ErrorCategory.InvalidArgument,
                Mode));
            return;
        }
        if (ReviewedCheck is not null && (DependencyLock is not null || AllowUnreviewedDependencies.IsPresent))
        {
            ThrowTerminatingError(new ErrorRecord(
                new ArgumentException("Use ReviewedCheck, DependencyLock, or AllowUnreviewedDependencies individually."),
                "PowerShellArtifactConflictingReview", ErrorCategory.InvalidArgument, ReviewedCheck));
            return;
        }
        var compiler = new PowerShellCompiler();
        PowerShellCompilationBuildSpec spec;
        try
        {
            spec = compiler.Prepare(new PowerShellCompilationRequest(requestedPaths)
            {
                EntryPoint = entryPointPath,
                OutputDirectory = string.IsNullOrWhiteSpace(OutputDirectory)
                    ? null
                    : PowerShellArtifactPaths.Resolve(SessionState, OutputDirectory!),
                ArtifactName = string.IsNullOrWhiteSpace(Name) ? null : Name,
                Kind = Kind,
                Mode = Mode,
                Target = TargetContract,
                TargetFramework = MyInvocation.BoundParameters.ContainsKey(nameof(TargetFramework)) ? TargetFramework : null,
                RuntimeIdentifier = RuntimeIdentifier,
                SelfContained = MyInvocation.BoundParameters.ContainsKey(nameof(SelfContained)) ? SelfContained.IsPresent : null,
                SingleFile = MyInvocation.BoundParameters.ContainsKey(nameof(SingleFile)) ? SingleFile : null,
                Optimization = MyInvocation.BoundParameters.ContainsKey(nameof(Optimization)) ? Optimization : null,
                ResourceMode = ResourceMode,
                IncludeResource = IncludeResource,
                ExcludeResource = ExcludeResource
            }, CancelToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            ThrowTerminatingError(new ErrorRecord(ex, "PowerShellArtifactInputResolutionFailed", ErrorCategory.InvalidArgument, requestedPaths));
            return;
        }
        if (!ShouldProcess(spec.OutputDirectory, $"Build {spec.Kind} artifact '{spec.ArtifactName}' from '{entryPointPath ?? requestedPaths[0]}'"))
            return;

        PowerShellCompilationReview? review = null;
        if (ReviewedCheck is not null)
        {
            try
            {
                review = PowerShellCompilationReviewFile.Read(PowerShellArtifactPaths.Resolve(SessionState, ReviewedCheck));
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or JsonException)
            {
                ThrowTerminatingError(new ErrorRecord(ex, "PowerShellArtifactReviewReadFailed", ErrorCategory.InvalidData, ReviewedCheck));
                return;
            }
        }

        spec.UseBuildCache = UseBuildCache;
        spec.BuildCacheDirectory = BuildCacheDirectory;
        spec.SignArtifact = SignArtifact.IsPresent;
        spec.CertificateThumbprint = CertificateThumbprint;
        spec.CertificateStoreLocation = (PowerForge.CertificateStoreLocation)(int)CertificateStoreLocation;
        spec.TimeStampServer = TimeStampServer;
        spec.SigningTimeoutSeconds = SigningTimeoutSeconds;
        spec.KeepBuildWorkspace = KeepBuildWorkspace.IsPresent;
        spec.EmitSource = EmitSource.IsPresent;
        spec.EmitIrSnapshots = EmitIrSnapshots.IsPresent;
        spec.ExpectedPublicAbiSha256 = ExpectedPublicAbiSha256;
        spec.TimeoutSeconds = TimeoutSeconds;
        spec.ExpectedDependencyLock = DependencyLock;
        spec.AllowUnreviewedDependencyResolution = AllowUnreviewedDependencies.IsPresent;
        // Phases, heartbeats and build warnings are host lines; the generated build output streams to Verbose.
        var logger = new CmdletLogger(this, MyInvocation.BoundParameters.ContainsKey("Verbose"));
        var stopwatch = Stopwatch.StartNew();
        var result = await Task.Run(() => review is null
            ? compiler.Build(spec, logger, CancelToken)
            : compiler.BuildReviewed(spec, review, logger, CancelToken), CancelToken);
        stopwatch.Stop();
        if (!result.Succeeded)
        {
            var message = PowerShellCompilationBuildReport.FormatFailure(result, logger.IsVerbose
                ? null
                : "Run again with -Verbose to see the full build output.");
            ThrowTerminatingError(new ErrorRecord(
                new InvalidOperationException(message),
                "PowerShellArtifactBuildFailed",
                ErrorCategory.InvalidResult,
                spec));
            return;
        }
        PowerShellCompilationBuildReport.WriteSuccess(logger, result, stopwatch.Elapsed);
        WriteObject(result);
    }

}
