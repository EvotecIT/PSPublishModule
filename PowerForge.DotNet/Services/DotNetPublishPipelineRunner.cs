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
        _readAuthenticodeSignature = readAuthenticodeSignature ?? DotNetPublishReleaseArtifactVerifier.VerifyAuthenticode;
    }

    /// <summary>
    /// Signs this runner's outputs; hosts use it to sign finalized tool outputs with the runner's policies.
    /// </summary>
    internal DotNetPublishSigner Signer => _signer;

}
