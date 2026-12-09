namespace PowerForge;

/// <summary>
/// Prepares, builds and signs MSI installers for a publish run: stages the payload and harvests it into WiX source,
/// generates or resolves the installer project, builds it with <c>dotnet build</c> from a short workspace and signs
/// the resulting packages, applying the runner's failure policies.
/// </summary>
internal sealed partial class MsiInstallerBuilder
{
    private readonly ILogger _logger;
    private readonly DotNetPublishProcessExecutor _processExecutor;
    private readonly DotNetPublishSigner _signer;
    private readonly Action<DotNetPublishPolicyMode, string> _handlePolicy;

    /// <param name="logger">Logger for MSI prepare, build and sign progress.</param>
    /// <param name="processExecutor">The runner's process executor, used to run <c>dotnet build</c>.</param>
    /// <param name="signer">The runner's signer, used to sign MSI outputs.</param>
    /// <param name="handlePolicy">The runner's failure policy handler.</param>
    internal MsiInstallerBuilder(
        ILogger logger,
        DotNetPublishProcessExecutor processExecutor,
        DotNetPublishSigner signer,
        Action<DotNetPublishPolicyMode, string> handlePolicy)
    {
        _logger = logger;
        _processExecutor = processExecutor;
        _signer = signer;
        _handlePolicy = handlePolicy;
    }
}
