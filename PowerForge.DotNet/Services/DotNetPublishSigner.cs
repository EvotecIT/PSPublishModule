using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace PowerForge;

/// <summary>
/// Signs publish outputs, bundle and installer files and portable inventories with signtool or Azure Artifact
/// Signing, applying the configured missing-tool and sign-failure policies.
/// </summary>
internal sealed partial class DotNetPublishSigner
{
    private readonly ILogger _logger;
    private readonly DotNetPublishProcessExecutor _processExecutor;
    private readonly AsyncLocal<CancellationToken> _cancellationToken;
    private readonly Action<DotNetPublishPolicyMode, string> _handlePolicy;
    private readonly Func<string, bool> _hasAuthenticodeSignature;
    private readonly Func<string, DotNetPublishSignOptions, bool> _signatureMatchesPublisher;
    private readonly Func<byte[], DotNetPublishSignOptions, byte[]> _signPortableInventory;
    private readonly Func<byte[], byte[], PowerForgePayloadInventorySignature> _verifyPortableInventory;

    /// <param name="logger">Logger for signing progress and policy warnings.</param>
    /// <param name="processExecutor">Runs signtool.</param>
    /// <param name="cancellationToken">The runner's ambient cancellation token; its current value is read on each call.</param>
    /// <param name="handlePolicy">The runner's missing-tool and failure policy handler.</param>
    /// <param name="hasAuthenticodeSignature">Optional Authenticode presence check (tests).</param>
    /// <param name="signPortableInventory">Optional portable inventory signer (tests).</param>
    /// <param name="signatureMatchesPublisher">Optional publisher match check (tests).</param>
    /// <param name="verifyPortableInventory">Optional portable inventory signature verifier (tests).</param>
    internal DotNetPublishSigner(
        ILogger logger,
        DotNetPublishProcessExecutor processExecutor,
        AsyncLocal<CancellationToken> cancellationToken,
        Action<DotNetPublishPolicyMode, string> handlePolicy,
        Func<string, bool>? hasAuthenticodeSignature,
        Func<byte[], DotNetPublishSignOptions, byte[]>? signPortableInventory,
        Func<string, DotNetPublishSignOptions, bool>? signatureMatchesPublisher,
        Func<byte[], byte[], PowerForgePayloadInventorySignature>? verifyPortableInventory)
    {
        _logger = logger;
        _processExecutor = processExecutor;
        _cancellationToken = cancellationToken;
        _handlePolicy = handlePolicy;
        _hasAuthenticodeSignature = hasAuthenticodeSignature ?? WindowsAuthenticodeSignatureInspector.HasSignature;
        _signatureMatchesPublisher = signatureMatchesPublisher ?? SignatureMatchesPublisher;
        _signPortableInventory = signPortableInventory ?? SignPortableInventory;
        _verifyPortableInventory = verifyPortableInventory ?? PowerForgePortablePayloadInventoryCms.Verify;
    }

    internal string[] TrySignOutput(string outputDir, DotNetPublishSignOptions sign, Action<string>? progress = null)
    {
        if (sign is null || !sign.Enabled) return Array.Empty<string>();
        var targets = new List<string>();
        try
        {
            targets.AddRange(Directory.EnumerateFiles(outputDir, "*.exe", SearchOption.AllDirectories));
            if (sign.IncludeDlls)
                targets.AddRange(Directory.EnumerateFiles(outputDir, "*.dll", SearchOption.AllDirectories));
        }
        catch
        {
            // ignore
        }

        return TrySignFiles(targets, outputDir, sign, scope: "publish outputs", progress);
    }

    internal string[] TrySignFiles(
        IEnumerable<string> files,
        string workingDirectory,
        DotNetPublishSignOptions sign,
        string? scope,
        Action<string>? progress = null)
    {
        if (sign is null || !sign.Enabled)
            return Array.Empty<string>();

        if (!DotNetPublishPaths.IsWindows())
        {
            _handlePolicy(
                sign.OnMissingTool,
                "Signing requested but current OS is not Windows.");
            return Array.Empty<string>();
        }

        var signTool = ResolveSignToolPath(sign.ToolPath);
        if (string.IsNullOrWhiteSpace(signTool))
        {
            _handlePolicy(
                sign.OnMissingTool,
                "Signing requested but signtool.exe was not found.");
            return Array.Empty<string>();
        }

        var signToolPath = signTool!;
        if (!File.Exists(signToolPath))
        {
            _handlePolicy(
                sign.OnMissingTool,
                $"Signing requested but signtool.exe was not found: {signToolPath}.");
            return Array.Empty<string>();
        }

        var targets = (files ?? Array.Empty<string>())
            .Where(f => !string.IsNullOrWhiteSpace(f))
            .Select(f => Path.GetFullPath(f))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (targets.Length == 0)
        {
            var noTargetsScope = string.IsNullOrWhiteSpace(scope) ? "outputs" : scope!.Trim();
            HandleSigningFailure(
                sign.OnSignFailure,
                $"Signing requested for {noTargetsScope}, but no matching files were found. Set IncludeDlls=true to include DLL outputs when a publish produces no executables.");
            return Array.Empty<string>();
        }

        var label = string.IsNullOrWhiteSpace(scope) ? string.Empty : $" ({scope!.Trim()})";
        _logger.Info($"Signing {targets.Length} file(s){label} using {Path.GetFileName(signToolPath)}");

        var signed = new List<string>(targets.Length);
        var runDir = string.IsNullOrWhiteSpace(workingDirectory) ? Environment.CurrentDirectory : workingDirectory;
        string? metadataRoot = null;
        string? metadataPath = null;
        string? dlibPath = null;
        Exception? signingFailure = null;
        if (sign.Provider == DotNetPublishSigningProvider.AzureArtifactSigning)
        {
            ValidateAzureArtifactSigningOptions(sign);
            dlibPath = ResolveAzureArtifactSigningDlibPath(sign.AzureArtifactSigning!.DlibPath);
            if (string.IsNullOrWhiteSpace(dlibPath))
            {
                _handlePolicy(
                    sign.OnMissingTool,
                    "Azure Artifact Signing requested but Azure.CodeSigning.Dlib.dll was not found.");
                return Array.Empty<string>();
            }
            metadataRoot = Directory.CreateDirectory(Path.Combine(
                Path.GetTempPath(),
                "PowerForge.AzureArtifactSigning",
                Guid.NewGuid().ToString("N"))).FullName;
            metadataPath = Path.Combine(metadataRoot, "metadata.json");
            WriteAzureArtifactSigningMetadata(metadataPath, sign.AzureArtifactSigning);
        }

        try
        {
            for (var index = 0; index < targets.Length; index++)
            {
                var file = targets[index];
                progress?.Invoke($"Signing file {index + 1}/{targets.Length}: {Path.GetFileName(file)}");
                if (!File.Exists(file))
                {
                    HandleSigningFailure(sign.OnSignFailure, $"Signing target not found: {file}");
                    continue;
                }

                if (!sign.OverwriteSigned && _hasAuthenticodeSignature(file))
                {
                    if (_logger.IsVerbose)
                        _logger.Verbose($"Preserving existing signature: {file}");
                    if (_signatureMatchesPublisher(file, GetPublisherMatchOptions(sign)))
                    {
                        signed.Add(file);
                    }
                    else if (_logger.IsVerbose)
                    {
                        _logger.Verbose(
                            $"Preserved signature is not owned by the configured publisher and will remain payload-bound only: {file}");
                    }
                    continue;
                }

                var timeout = TimeSpan.FromSeconds(Math.Max(1, sign.TimeoutSeconds));
                List<string> args = BuildSignToolArguments(sign, file, dlibPath, metadataPath);
                var res = _processExecutor.RunSigningTool(
                    signToolPath,
                    runDir,
                    args,
                    timeout);
                if (res.ExitCode != 0)
                {
                    var details = SigningToolFailureDetails(res);
                    var message = string.IsNullOrWhiteSpace(details)
                        ? $"Signing failed for '{file}' (exit code: {res.ExitCode})."
                        : $"Signing failed for '{file}' (exit code: {res.ExitCode}). {details.Trim()}";
                    HandleSigningFailure(sign.OnSignFailure, message);
                    continue;
                }

                if (sign.Provider == DotNetPublishSigningProvider.AzureArtifactSigning
                    && !_signatureMatchesPublisher(file, GetPublisherMatchOptions(sign)))
                {
                    HandleSigningFailure(
                        sign.OnSignFailure,
                        $"Azure Artifact Signing produced a signature for '{file}' that does not match the configured publisher subject.");
                    continue;
                }

                signed.Add(file);
            }
        }
        catch (Exception exception)
        {
            signingFailure = exception;
            throw;
        }
        finally
        {
            progress?.Invoke(string.Empty);
            DeleteAzureArtifactSigningMetadata(metadataRoot, signingFailure);
        }

        return signed
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    internal static void ReportSigningProgress(IDotNetPublishProgressReporter progress, DotNetPublishStep step, string detail)
        => (progress as IDotNetPublishProgressReporterV2)?.StepProgress(
            step, string.IsNullOrEmpty(detail) ? step.Kind.ToString() : "Signing", detail);

    internal byte[] SignPortableInventoryWithProgress(
        byte[] content, DotNetPublishSignOptions sign, Action<string>? progress, string target)
    {
        progress?.Invoke($"Signing portable inventory: {target}");
        try { return _signPortableInventory(content, sign); }
        finally { progress?.Invoke(string.Empty); }
    }

    internal byte[] SignPortableInventory(byte[] content, DotNetPublishSignOptions sign)
    {
        if (sign.Provider != DotNetPublishSigningProvider.AzureArtifactSigning)
            return PowerForgePortablePayloadInventoryCms.Sign(
                content, new SigningCertificateSelection(sign.Thumbprint, sign.SubjectName));

        ValidateAzureArtifactSigningOptions(sign);
        string signToolPath = ResolveSignToolPath(sign.ToolPath)
            ?? throw new InvalidOperationException("Azure Artifact Signing requested but signtool.exe was not found.");
        string dlibPath = ResolveAzureArtifactSigningDlibPath(sign.AzureArtifactSigning!.DlibPath)
            ?? throw new InvalidOperationException("Azure Artifact Signing requested but Azure.CodeSigning.Dlib.dll was not found.");
        string tempRoot = Directory.CreateDirectory(Path.Combine(
            Path.GetTempPath(),
            "PowerForge.AzureArtifactSigning",
            Guid.NewGuid().ToString("N"))).FullName;
        Exception? signingFailure = null;
        try
        {
            string inventoryPath = Path.Combine(tempRoot, PowerForgePortablePayloadInventory.InventoryFileName);
            string metadataPath = Path.Combine(tempRoot, "metadata.json");
            string signatureRoot = Directory.CreateDirectory(Path.Combine(tempRoot, "signature")).FullName;
            File.WriteAllBytes(inventoryPath, content);
            WriteAzureArtifactSigningMetadata(metadataPath, sign.AzureArtifactSigning);
            List<string> arguments = BuildSignToolArguments(sign, inventoryPath, dlibPath, metadataPath);
            arguments.InsertRange(arguments.Count - 1, new[]
            {
                "/p7", signatureRoot,
                "/p7ce", "DetachedSignedData",
                "/p7co", "1.2.840.113549.1.7.1"
            });
            ProcessRunResult result = _processExecutor.RunSigningTool(
                signToolPath,
                tempRoot,
                arguments,
                TimeSpan.FromSeconds(Math.Max(1, sign.TimeoutSeconds)));
            if (result.ExitCode != 0)
            {
                string details = SigningToolFailureDetails(result);
                throw new InvalidOperationException(
                    string.IsNullOrWhiteSpace(details)
                        ? $"Azure Artifact Signing failed for the portable inventory (exit code: {result.ExitCode})."
                        : $"Azure Artifact Signing failed for the portable inventory (exit code: {result.ExitCode}). {details.Trim()}");
            }

            string[] signatures = Directory.GetFiles(signatureRoot, "*.p7", SearchOption.TopDirectoryOnly);
            if (signatures.Length != 1)
                throw new InvalidOperationException("Azure Artifact Signing did not produce exactly one detached portable inventory signature.");
            byte[] signature = File.ReadAllBytes(signatures[0]);
            PowerForgePayloadInventorySignature verifiedSignature;
            try
            {
                verifiedSignature = _verifyPortableInventory(content, signature);
            }
            catch (Exception exception) when (exception is CryptographicException || exception is InvalidDataException)
            {
                throw new InvalidOperationException(
                    "Azure Artifact Signing produced an invalid detached portable inventory signature.",
                    exception);
            }
            if (!verifiedSignature.CertificateTrusted)
            {
                throw new InvalidOperationException(
                    "Azure Artifact Signing produced a detached portable inventory signature without a trusted code-signing certificate chain.");
            }
            if (!SigningEvidence.CertificateSubjectsEqual(
                    verifiedSignature.Subject,
                    sign.SubjectName!))
            {
                throw new InvalidOperationException(
                    "Azure Artifact Signing produced a detached portable inventory signature that does not match the configured publisher subject.");
            }
            return signature;
        }
        catch (Exception exception)
        {
            signingFailure = exception;
            throw;
        }
        finally
        {
            DeleteAzureArtifactSigningMetadata(tempRoot, signingFailure);
        }
    }

    private static List<string> BuildSignToolArguments(
        DotNetPublishSignOptions sign,
        string file,
        string? dlibPath,
        string? metadataPath)
    {
        var args = new List<string> { "sign", "/fd", "SHA256" };
        if (!string.IsNullOrWhiteSpace(sign.TimestampUrl))
            args.AddRange(new[] { "/tr", sign.TimestampUrl!, "/td", "SHA256" });
        if (!string.IsNullOrWhiteSpace(sign.Description))
            args.AddRange(new[] { "/d", sign.Description! });
        if (!string.IsNullOrWhiteSpace(sign.Url))
            args.AddRange(new[] { "/du", sign.Url! });

        if (sign.Provider == DotNetPublishSigningProvider.AzureArtifactSigning)
        {
            args.AddRange(new[] { "/dlib", dlibPath!, "/dmdf", metadataPath! });
        }
        else
        {
            if (!string.IsNullOrWhiteSpace(sign.Thumbprint))
                args.AddRange(new[] { "/sha1", sign.Thumbprint! });
            else if (!string.IsNullOrWhiteSpace(sign.SubjectName))
                args.AddRange(new[] { "/n", sign.SubjectName! });
            else
                args.Add("/a");

            if (!string.IsNullOrWhiteSpace(sign.Csp))
                args.AddRange(new[] { "/csp", sign.Csp! });
            if (!string.IsNullOrWhiteSpace(sign.KeyContainer))
                args.AddRange(new[] { "/kc", sign.KeyContainer! });
        }

        args.Add(file);
        return args;
    }

    internal static void ValidateAzureArtifactSigningOptions(DotNetPublishSignOptions sign)
    {
        DotNetPublishAzureArtifactSigningOptions options = sign.AzureArtifactSigning
            ?? throw new ArgumentException("Azure Artifact Signing settings are required when that provider is selected.");
        if (!Uri.TryCreate(options.Endpoint?.Trim(), UriKind.Absolute, out Uri? endpoint) ||
            !string.Equals(endpoint.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Azure Artifact Signing Endpoint must be an absolute HTTPS URL.");
        if (string.IsNullOrWhiteSpace(options.AccountName))
            throw new ArgumentException("Azure Artifact Signing AccountName is required.");
        if (string.IsNullOrWhiteSpace(options.CertificateProfileName))
            throw new ArgumentException("Azure Artifact Signing CertificateProfileName is required.");
        if (string.IsNullOrWhiteSpace(options.DlibPath))
            throw new ArgumentException("Azure Artifact Signing DlibPath is required.");
        if (string.IsNullOrWhiteSpace(sign.SubjectName))
            throw new ArgumentException("Azure Artifact Signing requires the expected certificate SubjectName for release verification.");
    }

    private static string? ResolveAzureArtifactSigningDlibPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        string raw = path!.Trim().Trim('"');
        if (File.Exists(raw)) return Path.GetFullPath(raw);
        return DotNetPublishPaths.ResolveOnPath(raw);
    }

    private static void WriteAzureArtifactSigningMetadata(
        string path,
        DotNetPublishAzureArtifactSigningOptions options)
    {
        string endpoint = new Uri(options.Endpoint!.Trim(), UriKind.Absolute).AbsoluteUri;
        var metadata = new Dictionary<string, object?>
        {
            ["Endpoint"] = endpoint,
            ["CodeSigningAccountName"] = options.AccountName!.Trim(),
            ["CertificateProfileName"] = options.CertificateProfileName!.Trim()
        };
        if (!string.IsNullOrWhiteSpace(options.CorrelationId))
            metadata["CorrelationId"] = options.CorrelationId!.Trim();
        string[] excluded = (options.ExcludeCredentials ?? Array.Empty<string>())
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(value => value.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (excluded.Length > 0)
            metadata["ExcludeCredentials"] = excluded;
        File.WriteAllText(path, JsonSerializer.Serialize(metadata, PowerForgeJson.Report), Encoding.UTF8);
    }

    private void DeleteAzureArtifactSigningMetadata(string? root, Exception? activeFailure)
    {
        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root)) return;
        try
        {
            Directory.Delete(root, recursive: true);
        }
        catch (Exception cleanupFailure) when (activeFailure is not null)
        {
            _logger.Warn($"Azure Artifact Signing metadata cleanup failed after signing failed: {cleanupFailure.Message}");
        }
        catch (Exception cleanupFailure)
        {
            throw new IOException("Azure Artifact Signing metadata cleanup failed.", cleanupFailure);
        }
    }

    internal static bool HasConfiguredPublisherSignature(string filePath, DotNetPublishSignOptions sign)
        => SignatureMatchesPublisher(filePath, GetPublisherMatchOptions(sign));

    private static bool SignatureMatchesPublisher(string filePath, DotNetPublishSignOptions sign)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            return false;
        if (string.IsNullOrWhiteSpace(sign.Thumbprint) && string.IsNullOrWhiteSpace(sign.SubjectName))
            return false;

        try
        {
            DotNetPublishReleaseArtifactVerifier.AuthenticodeResult signature =
                DotNetPublishReleaseArtifactVerifier.VerifyAuthenticode(filePath);
            if (!signature.IsValid)
                return false;
            if (!string.IsNullOrWhiteSpace(sign.Thumbprint))
            {
                return string.Equals(
                    SigningEvidence.NormalizeThumbprint(signature.Thumbprint),
                    SigningEvidence.NormalizeThumbprint(sign.Thumbprint),
                    StringComparison.OrdinalIgnoreCase);
            }

            return SigningEvidence.CertificateSubjectsEqual(
                signature.Subject,
                sign.SubjectName!);
        }
        catch (System.Security.Cryptography.CryptographicException)
        {
            return false;
        }
    }

    private static DotNetPublishSignOptions GetPublisherMatchOptions(DotNetPublishSignOptions sign)
    {
        if (sign.Provider != DotNetPublishSigningProvider.AzureArtifactSigning ||
            string.IsNullOrWhiteSpace(sign.Thumbprint))
        {
            return sign;
        }

        DotNetPublishSignOptions match = DotNetPublishSigningProfileResolver.CloneSignOptions(sign)!;
        match.Thumbprint = null;
        return match;
    }

    private static string? ResolveSignToolPath(string? toolPath)
    {
        if (!string.IsNullOrWhiteSpace(toolPath))
        {
            var raw = toolPath!.Trim().Trim('\"');
            if (File.Exists(raw)) return Path.GetFullPath(raw);

            var onPath = DotNetPublishPaths.ResolveOnPath(raw);
            if (!string.IsNullOrWhiteSpace(onPath)) return onPath;
        }

        try
        {
            var kitsRoot = Environment.GetEnvironmentVariable("ProgramFiles(x86)");
            if (string.IsNullOrWhiteSpace(kitsRoot)) return null;
            var baseDir = Path.Combine(kitsRoot, "Windows Kits", "10", "bin");
            if (!Directory.Exists(baseDir)) return null;

            var versions = Directory.EnumerateDirectories(baseDir)
                .Select(d => new DirectoryInfo(d))
                .OrderByDescending(d => d.Name)
                .ToArray();

            foreach (var ver in versions)
            {
                foreach (var arch in new[] { "x64", "x86" })
                {
                    var candidate = Path.Combine(ver.FullName, arch, "signtool.exe");
                    if (File.Exists(candidate)) return candidate;
                }
            }
        }
        catch
        {
            // ignore
        }

        return null;
    }
}
