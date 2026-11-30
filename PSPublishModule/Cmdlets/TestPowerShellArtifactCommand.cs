using System;
using System.IO;
using System.Linq;
using System.Management.Automation;
using System.Threading.Tasks;
using PowerForge;

namespace PSPublishModule;

/// <summary>Checks a PowerShell artifact selection or reports compiler prerequisites.</summary>
/// <example>
/// <summary>Check a script and write the proposed review for a later build</summary>
/// <code>Test-PowerShellArtifact -Path .\tool.ps1 -WriteReview .\tool.review.json</code>
/// </example>
/// <example>
/// <summary>Check whether the local compiler can find the .NET SDK and reference assemblies</summary>
/// <code>Test-PowerShellArtifact -Environment</code>
/// </example>
[Cmdlet(VerbsDiagnostic.Test, "PowerShellArtifact", DefaultParameterSetName = "Source", SupportsShouldProcess = true)]
[OutputType(typeof(PowerShellCompilationCheckResult), typeof(PowerShellCompilationEnvironmentResult))]
public sealed class TestPowerShellArtifactCommand : AsyncPSCmdlet
{
    /// <summary>Script, module, or ordered set of loose script paths to check.</summary>
    [Parameter(Mandatory = true, Position = 0, ParameterSetName = "Source")]
    [ValidateNotNullOrEmpty]
    public string[] Path { get; set; } = Array.Empty<string>();

    /// <summary>Check the installed build prerequisites without analyzing source.</summary>
    [Parameter(Mandatory = true, ParameterSetName = "Environment")]
    public SwitchParameter Environment { get; set; }

    /// <summary>Entrypoint for multiple scripts that form an executable.</summary>
    [Parameter(ParameterSetName = "Source")]
    public string? EntryPoint { get; set; }

    /// <summary>Artifact kind when the inferred kind is unsuitable.</summary>
    [Parameter(ParameterSetName = "Source")]
    public PowerShellCompilationArtifactKind? Kind { get; set; }

    /// <summary>Compilation mode when the inferred mode is unsuitable.</summary>
    [Parameter(ParameterSetName = "Source")]
    public PowerShellCompilationMode? Mode { get; set; }

    /// <summary>Exact target to check, including runtime and deployment settings.</summary>
    [Parameter]
    public PowerShellCompilationTargetContract? TargetContract { get; set; }

    /// <summary>Framework used when constructing the default artifact target.</summary>
    [Parameter(ParameterSetName = "Source")]
    public string? TargetFramework { get; set; }

    /// <summary>Runtime identifier for an executable target.</summary>
    [Parameter(ParameterSetName = "Source")]
    public string? RuntimeIdentifier { get; set; }

    /// <summary>Include the .NET runtime in the executable.</summary>
    [Parameter(ParameterSetName = "Source")]
    public SwitchParameter SelfContained { get; set; }

    /// <summary>Publish an executable as one file.</summary>
    [Parameter(ParameterSetName = "Source")]
    public bool SingleFile { get; set; } = true;

    /// <summary>Optional trimming or NativeAOT deployment.</summary>
    [Parameter(ParameterSetName = "Source")]
    public PowerShellCompilationExecutableOptimization? Optimization { get; set; }

    /// <summary>Resource inclusion policy for dependency analysis.</summary>
    [Parameter(ParameterSetName = "Source")]
    public PowerShellCompilationResourceMode ResourceMode { get; set; } = PowerShellCompilationResourceMode.Declared;

    /// <summary>Resource paths or glob patterns explicitly included in the review.</summary>
    [Parameter(ParameterSetName = "Source")]
    public string[] IncludeResource { get; set; } = Array.Empty<string>();

    /// <summary>Resource paths or glob patterns excluded from the review.</summary>
    [Parameter(ParameterSetName = "Source")]
    public string[] ExcludeResource { get; set; } = Array.Empty<string>();

    /// <summary>Output directory considered when resolving the resource inventory.</summary>
    [Parameter(ParameterSetName = "Source")]
    public string? OutputDirectory { get; set; }

    /// <summary>Artifact name when overriding the inferred name.</summary>
    [Parameter(ParameterSetName = "Source")]
    public string? Name { get; set; }

    /// <summary>New file in which to save the proposed review.</summary>
    [Parameter(ParameterSetName = "Source")]
    public string? WriteReview { get; set; }

    /// <inheritdoc />
    protected override async Task ProcessRecordAsync()
    {
        var compiler = new PowerShellCompiler();
        if (ParameterSetName == "Environment")
        {
            var target = TargetContract;
            var environment = await Task.Run(() => compiler.CheckEnvironment(target, CancelToken), CancelToken);
            WriteObject(environment);
            return;
        }

        var request = new PowerShellCompilationRequest(Path.Select(path => ResolvePath(path)!))
        {
            EntryPoint = ResolvePath(EntryPoint),
            OutputDirectory = ResolvePath(OutputDirectory),
            ArtifactName = Name,
            Kind = Kind,
            Mode = Mode,
            Target = TargetContract,
            TargetFramework = TargetFramework,
            RuntimeIdentifier = RuntimeIdentifier,
            SelfContained = MyInvocation.BoundParameters.ContainsKey(nameof(SelfContained)) ? SelfContained.IsPresent : null,
            SingleFile = MyInvocation.BoundParameters.ContainsKey(nameof(SingleFile)) ? SingleFile : null,
            Optimization = Optimization,
            ResourceMode = ResourceMode,
            IncludeResource = IncludeResource,
            ExcludeResource = ExcludeResource
        };
        var reviewPath = ResolvePath(WriteReview);
        var result = await Task.Run(() => compiler.Check(request, CancelToken), CancelToken);
        if (reviewPath is not null && result.ProposedReview is { } review &&
            ShouldProcess(reviewPath, "Write PowerShell compilation review"))
        {
            try
            {
                PowerShellCompilationReviewFile.Write(reviewPath, review, result.ModuleSourceDirectory);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                ThrowTerminatingError(new ErrorRecord(ex, "PowerShellArtifactReviewWriteFailed", ErrorCategory.WriteError, reviewPath));
                return;
            }
        }
        WriteObject(result);
    }

    private string? ResolvePath(string? value) => string.IsNullOrWhiteSpace(value)
        ? null : PowerShellArtifactPaths.Resolve(SessionState, value!);
}
