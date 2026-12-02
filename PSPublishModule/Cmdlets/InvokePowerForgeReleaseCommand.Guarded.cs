using System;
using System.Management.Automation;
using System.Threading;
using PowerForge;

namespace PSPublishModule;

public sealed partial class InvokePowerForgeReleaseCommand
{
    private const string ParameterSetGuarded = "GuardedRelease";
    private readonly CancellationTokenSource _guardedCancellation = new();

    /// <summary>Plans, prepares, or publishes a release from an exact, clean Git source.</summary>
    [Parameter(Mandatory = true, ParameterSetName = ParameterSetGuarded)]
    public PowerForgeGuardedReleaseOperation GuardedOperation { get; set; }

    /// <summary>Exact confirmation required by guarded publication.</summary>
    [Parameter(ParameterSetName = ParameterSetGuarded)]
    public string? PublishConfirmation { get; set; }

    /// <summary>Expected commit embedded in the running PowerForge tool. Requires tool-bound publication confirmation.</summary>
    [Parameter(ParameterSetName = ParameterSetGuarded)]
    [ValidatePattern("^[0-9a-fA-F]{40}$")]
    public string? ExpectedToolRevision { get; set; }

    /// <summary>Path for the complete guarded release result and source authorization evidence.</summary>
    [Parameter(ParameterSetName = ParameterSetGuarded)]
    public string? ReceiptPath { get; set; }

    /// <summary>Name of a process environment variable containing the GitHub release credential.</summary>
    [Parameter(ParameterSetName = ParameterSetGuarded)]
    [ValidatePattern("^[A-Za-z_][A-Za-z0-9_]*$")]
    public string? GitHubTokenEnvironmentVariable { get; set; }

    /// <summary>Writes project and module version metadata without building, signing, or publishing.</summary>
    [Parameter(ParameterSetName = ParameterSetConfig)]
    public SwitchParameter PrepareMetadata { get; set; }

    private void InvokeGuardedRelease()
    {
        var sourceRoot = ResolveOptionalGuardedPath(SourceRepositoryRoot);
        var config = string.IsNullOrWhiteSpace(ConfigPath) && sourceRoot is not null
            ? FindDefaultConfigPath(sourceRoot, includeParents: false) ??
                throw new PSArgumentException($"No default release configuration was found within '{sourceRoot}'. Specify ConfigPath.")
            : ResolveConfigPath(ConfigPath);
        if (GuardedOperation != PowerForgeGuardedReleaseOperation.Plan && !ShouldProcess(config, GuardedOperation.ToString()))
        {
            if (ExitCode.IsPresent)
                Host.SetShouldExit(0);
            return;
        }

        var result = CreateGuardedReleaseService().ExecuteGuarded(new PowerForgeGuardedReleaseRequest
        {
            Operation = GuardedOperation,
            ConfigPath = config,
            Version = ReleaseVersion ?? throw new PSArgumentException("Guarded release requires ReleaseVersion."),
            ExpectedSourceRevision = ExpectedSourceRevision ?? throw new PSArgumentException("Guarded release requires ExpectedSourceRevision."),
            SourceRepositoryRoot = sourceRoot,
            ExpectedToolRevision = ExpectedToolRevision,
            PublicationConfirmation = PublishConfirmation,
            ReceiptPath = ResolveOptionalGuardedPath(ReceiptPath),
            GitHubTokenEnvironmentVariable = GitHubTokenEnvironmentVariable,
            ModuleHostPath = ThisModuleAssemblyPath(),
            CancellationToken = _guardedCancellation.Token
        }, PrepareModuleManifest);
        WriteObject(result);
        if (result.ReceiptError is { } receiptError)
            throw new InvalidOperationException(receiptError);
        if (!result.Success)
            throw new InvalidOperationException(result.ErrorMessage ?? "Guarded release failed.");
        if (ExitCode.IsPresent)
            Host.SetShouldExit(0);
    }

    /// <summary>Cancels a guarded release when the pipeline is stopped.</summary>
    protected override void StopProcessing()
    {
        try { _guardedCancellation.Cancel(); }
        catch (ObjectDisposedException) { }
    }

    /// <summary>Disposes the guarded release cancellation source after command execution.</summary>
    protected override void EndProcessing() => _guardedCancellation.Dispose();

    private string? ResolveOptionalGuardedPath(string? path)
        => string.IsNullOrWhiteSpace(path) ? null : SessionState.Path.GetUnresolvedProviderPathFromPSPath(path);

    private static string ThisModuleAssemblyPath() => typeof(InvokePowerForgeReleaseCommand).Assembly.Location;

    private ModulePipelineResult PrepareModuleManifest(string config, string version, string stage)
    {
        var logger = new CmdletLogger(this, MyInvocation.BoundParameters.ContainsKey("Verbose"));
        return new ModuleBuildWorkflowService(logger).PrepareManifest(config, version, stage);
    }

    private PowerForgeReleaseService CreateGuardedReleaseService()
    {
        var logger = new CmdletLogger(this, MyInvocation.BoundParameters.ContainsKey("Verbose"));
        return new PowerForgeReleaseService(logger,
            DotNetAssemblySigningCallbackFactory.Create(logger),
            DotNetAssemblySigningCallbackFactory.CreatePreflight(logger));
    }
}
