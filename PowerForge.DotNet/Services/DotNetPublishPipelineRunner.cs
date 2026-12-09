using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using System.Text.Json;

namespace PowerForge;

/// <summary>
/// Plans and executes a configuration-driven dotnet publish workflow using <c>dotnet</c>.
/// </summary>
public sealed partial class DotNetPublishPipelineRunner
{
    private readonly ILogger _logger;
    private readonly DotNetPublishProcessExecutor _processExecutor;
    private readonly DotNetPublishSigner _signer;
    private readonly DotNetServicePackager _servicePackager;
    private readonly MsiInstallerBuilder _msiBuilder;
    private readonly DebianPackageBuilder _debianBuilder;
    private readonly MacAppPackageBuilder _macAppBuilder;
    private readonly StorePackageBuilder _storeBuilder;
    private readonly Func<string, DotNetPublishReleaseArtifactVerifier.AuthenticodeResult> _readAuthenticodeSignature;
    private readonly AsyncLocal<CancellationToken> _cancellationToken = new();

    /// <summary>
    /// Creates a new instance using the provided logger.
    /// </summary>
    public DotNetPublishPipelineRunner(ILogger logger)
        : this(logger, new ProcessRunner())
    {
    }

    internal DotNetPublishPipelineRunner(
        ILogger logger,
        IProcessRunner processRunner,
        Func<string, bool>? hasAuthenticodeSignature = null,
        Func<byte[], DotNetPublishSignOptions, byte[]>? signPortableInventory = null,
        Func<string, DotNetPublishSignOptions, bool>? signatureMatchesPublisher = null,
        Func<string, DotNetPublishReleaseArtifactVerifier.AuthenticodeResult>? readAuthenticodeSignature = null,
        Func<byte[], byte[], PowerForgePayloadInventorySignature>? verifyPortableInventory = null)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _processExecutor = new DotNetPublishProcessExecutor(_logger, processRunner, _cancellationToken);
        _signer = new DotNetPublishSigner(
            _logger,
            _processExecutor,
            _cancellationToken,
            HandlePolicy,
            hasAuthenticodeSignature,
            signPortableInventory,
            signatureMatchesPublisher,
            verifyPortableInventory);
        _servicePackager = new DotNetServicePackager(_logger, HandlePolicy);
        _msiBuilder = new MsiInstallerBuilder(_logger, _processExecutor, _signer, HandlePolicy);
        _debianBuilder = new DebianPackageBuilder(_logger);
        _macAppBuilder = new MacAppPackageBuilder(_logger);
        _storeBuilder = new StorePackageBuilder(_logger, _processExecutor);
        _readAuthenticodeSignature = readAuthenticodeSignature ?? DotNetPublishReleaseArtifactVerifier.VerifyAuthenticode;
    }

    /// <summary>
    /// Resolves paths/defaults from <paramref name="spec"/> and produces an ordered execution plan.
    /// </summary>
    /// <param name="spec">Publish spec.</param>
    /// <param name="configPath">
    /// Optional path to the JSON config file. When provided, relative paths are resolved against its directory,
    /// unless <see cref="DotNetPublishDotNetOptions.ProjectRoot"/> is set.
    /// </param>
    public DotNetPublishPlan Plan(DotNetPublishSpec spec, string? configPath)
        => Plan(spec, configPath, enforceRequiredEnvironmentVariables: true);

    /// <summary>
    /// Resolves paths/defaults from <paramref name="spec"/> and produces an ordered execution plan.
    /// </summary>
    /// <param name="spec">Publish spec.</param>
    /// <param name="configPath">
    /// Optional path to the JSON config file. When provided, relative paths are resolved against its directory,
    /// unless <see cref="DotNetPublishDotNetOptions.ProjectRoot"/> is set.
    /// </param>
    /// <param name="enforceRequiredEnvironmentVariables">
    /// When true, missing required dotnet environment variables fail planning. Plan-only and validate-only callers
    /// can set this to false so configuration inspection does not require private feed credentials.
    /// </param>
    public DotNetPublishPlan Plan(
        DotNetPublishSpec spec,
        string? configPath,
        bool enforceRequiredEnvironmentVariables)
        => DotNetPublishPlanner.Plan(_logger, spec, configPath, enforceRequiredEnvironmentVariables);

    /// <summary>
    /// Signs this runner's outputs; hosts use it to sign finalized tool outputs with the runner's policies.
    /// </summary>
    internal DotNetPublishSigner Signer => _signer;

    /// <summary>
    /// Generates service packages and runs the service lifecycle with this runner's failure policies.
    /// </summary>
    internal DotNetServicePackager ServicePackager => _servicePackager;

    /// <summary>
    /// Prepares, builds and signs MSI installers with this runner's process executor, signer and failure policies.
    /// </summary>
    internal MsiInstallerBuilder MsiBuilder => _msiBuilder;

    /// <summary>
    /// Builds Debian packages with this runner's logger.
    /// </summary>
    internal DebianPackageBuilder DebianBuilder => _debianBuilder;

    /// <summary>
    /// Builds macOS application bundles and Mac App Store packages with this runner's logger.
    /// </summary>
    internal MacAppPackageBuilder MacAppBuilder => _macAppBuilder;

    /// <summary>
    /// Builds MSIX/APPX Store packages with this runner's process executor.
    /// </summary>
    internal StorePackageBuilder StoreBuilder => _storeBuilder;

}
