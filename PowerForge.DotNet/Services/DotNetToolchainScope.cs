using static PowerForge.DotNetPublishPipelineRunner;
using static PowerForge.ControlledBuildProvenance;

namespace PowerForge;

/// <summary>
/// Owns the ambient toolchain selection of a publish run: the admitted dotnet and Git executables, their snapshots
/// and leases, and the run-wide NativeAOT, strict environment and progress line settings.
/// </summary>
/// <remarks>
/// <see cref="Enter"/> captures the current values and starts a fresh tool snapshot scope; <see cref="Dispose"/>
/// restores the captured values, so a nested run leaves the outer run's selection in place. Enter and dispose from
/// the same synchronous method so the values flow to its callees and back to the caller.
/// </remarks>
internal sealed class DotNetToolchainScope : IDisposable
{
    private static readonly AsyncLocal<string?> DotNetExecutablePathSlot = new();
    private static readonly AsyncLocal<string?> DotNetExecutableSha256Slot = new();
    private static readonly AsyncLocal<TrustedDotNetInstallationSnapshot?> DotNetInstallationSnapshotSlot = new();
    private static readonly AsyncLocal<TrustedNativeAotPathSnapshot?> NativeAotPathSnapshotSlot = new();
    private static readonly AsyncLocal<string?> GitExecutablePathSlot = new();
    private static readonly AsyncLocal<string?> GitExecutableSha256Slot = new();
    private static readonly AsyncLocal<PublishProvenanceLease?> GitExecutableLeaseSlot = new();
    private static readonly AsyncLocal<bool> NativeAotPublishSlot = new();
    private static readonly AsyncLocal<bool> StrictDotNetEnvironmentSlot = new();
    private static readonly AsyncLocal<bool> ToolSnapshotScopeSlot = new();
    private static readonly AsyncLocal<Action<string>?> ProcessLineReceivedSlot = new();

    private readonly string? _previousDotNetExecutablePath;
    private readonly string? _previousDotNetExecutableSha256;
    private readonly TrustedDotNetInstallationSnapshot? _previousDotNetInstallationSnapshot;
    private readonly TrustedNativeAotPathSnapshot? _previousNativeAotPathSnapshot;
    private readonly string? _previousGitExecutablePath;
    private readonly string? _previousGitExecutableSha256;
    private readonly PublishProvenanceLease? _previousGitExecutableLease;
    private readonly bool _previousNativeAotPublish;
    private readonly bool _previousStrictDotNetEnvironment;
    private readonly bool _previousToolSnapshotScope;
    private bool _disposed;

    private DotNetToolchainScope()
    {
        _previousDotNetExecutablePath = DotNetExecutablePathSlot.Value;
        _previousDotNetExecutableSha256 = DotNetExecutableSha256Slot.Value;
        _previousDotNetInstallationSnapshot = DotNetInstallationSnapshotSlot.Value;
        _previousNativeAotPathSnapshot = NativeAotPathSnapshotSlot.Value;
        _previousGitExecutablePath = GitExecutablePathSlot.Value;
        _previousGitExecutableSha256 = GitExecutableSha256Slot.Value;
        _previousGitExecutableLease = GitExecutableLeaseSlot.Value;
        _previousNativeAotPublish = NativeAotPublishSlot.Value;
        _previousStrictDotNetEnvironment = StrictDotNetEnvironmentSlot.Value;
        _previousToolSnapshotScope = ToolSnapshotScopeSlot.Value;
    }

    /// <summary>Admitted dotnet executable path for the current run, if one was resolved.</summary>
    internal static string? ActiveDotNetExecutablePath
    {
        get => DotNetExecutablePathSlot.Value;
        set => DotNetExecutablePathSlot.Value = value;
    }

    /// <summary>SHA-256 of the admitted dotnet executable.</summary>
    internal static string? ActiveDotNetExecutableSha256
    {
        get => DotNetExecutableSha256Slot.Value;
        set => DotNetExecutableSha256Slot.Value = value;
    }

    /// <summary>Snapshot of the selected dotnet installation for strict runs.</summary>
    internal static TrustedDotNetInstallationSnapshot? ActiveDotNetInstallationSnapshot
    {
        get => DotNetInstallationSnapshotSlot.Value;
        set => DotNetInstallationSnapshotSlot.Value = value;
    }

    /// <summary>Snapshot of the trusted NativeAOT tool path.</summary>
    internal static TrustedNativeAotPathSnapshot? ActiveNativeAotPathSnapshot
    {
        get => NativeAotPathSnapshotSlot.Value;
        set => NativeAotPathSnapshotSlot.Value = value;
    }

    /// <summary>Admitted Git executable path for the current run, if one was resolved.</summary>
    internal static string? ActiveGitExecutablePath
    {
        get => GitExecutablePathSlot.Value;
        set => GitExecutablePathSlot.Value = value;
    }

    /// <summary>SHA-256 of the admitted Git executable.</summary>
    internal static string? ActiveGitExecutableSha256
    {
        get => GitExecutableSha256Slot.Value;
        set => GitExecutableSha256Slot.Value = value;
    }

    /// <summary>Lease that keeps the admitted Git executable unchanged for the run.</summary>
    internal static PublishProvenanceLease? ActiveGitExecutableLease
    {
        get => GitExecutableLeaseSlot.Value;
        set => GitExecutableLeaseSlot.Value = value;
    }

    /// <summary>Whether the current run publishes NativeAOT output.</summary>
    internal static bool ActiveNativeAotPublish
    {
        get => NativeAotPublishSlot.Value;
        set => NativeAotPublishSlot.Value = value;
    }

    /// <summary>Whether child dotnet processes drop unapproved ambient environment variables.</summary>
    internal static bool ActiveStrictDotNetEnvironment
    {
        get => StrictDotNetEnvironmentSlot.Value;
        set => StrictDotNetEnvironmentSlot.Value = value;
    }

    /// <summary>Whether resolved tools are recorded for the rest of the run.</summary>
    internal static bool ActiveToolSnapshotScope
    {
        get => ToolSnapshotScopeSlot.Value;
        set => ToolSnapshotScopeSlot.Value = value;
    }

    /// <summary>Receives child process output lines for the running step. Set per step; not restored by the scope.</summary>
    internal static Action<string>? ActiveProcessLineReceived
    {
        get => ProcessLineReceivedSlot.Value;
        set => ProcessLineReceivedSlot.Value = value;
    }

    /// <summary>
    /// Captures the current toolchain values, clears the executable selection and its snapshots and lease, and
    /// starts a tool snapshot scope. NativeAOT and strict environment settings keep their values until the run sets them.
    /// </summary>
    internal static DotNetToolchainScope Enter()
    {
        var scope = new DotNetToolchainScope();
        DotNetExecutablePathSlot.Value = null;
        DotNetExecutableSha256Slot.Value = null;
        DotNetInstallationSnapshotSlot.Value = null;
        NativeAotPathSnapshotSlot.Value = null;
        GitExecutablePathSlot.Value = null;
        GitExecutableSha256Slot.Value = null;
        GitExecutableLeaseSlot.Value = null;
        ToolSnapshotScopeSlot.Value = true;
        return scope;
    }

    /// <summary>Restores the values captured by <see cref="Enter"/>.</summary>
    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        DotNetExecutablePathSlot.Value = _previousDotNetExecutablePath;
        DotNetExecutableSha256Slot.Value = _previousDotNetExecutableSha256;
        DotNetInstallationSnapshotSlot.Value = _previousDotNetInstallationSnapshot;
        NativeAotPathSnapshotSlot.Value = _previousNativeAotPathSnapshot;
        GitExecutablePathSlot.Value = _previousGitExecutablePath;
        GitExecutableSha256Slot.Value = _previousGitExecutableSha256;
        GitExecutableLeaseSlot.Value = _previousGitExecutableLease;
        NativeAotPublishSlot.Value = _previousNativeAotPublish;
        StrictDotNetEnvironmentSlot.Value = _previousStrictDotNetEnvironment;
        ToolSnapshotScopeSlot.Value = _previousToolSnapshotScope;
    }
}
