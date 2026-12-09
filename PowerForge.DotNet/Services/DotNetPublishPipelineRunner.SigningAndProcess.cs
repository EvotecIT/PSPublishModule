using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;

namespace PowerForge;

public sealed partial class DotNetPublishPipelineRunner
{
    private string[] TrySignOutput(string outputDir, DotNetPublishSignOptions sign, Action<string>? progress = null)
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

    private string[] TrySignFiles(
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
            HandlePolicy(
                sign.OnMissingTool,
                "Signing requested but current OS is not Windows.");
            return Array.Empty<string>();
        }

        var signTool = ResolveSignToolPath(sign.ToolPath);
        if (string.IsNullOrWhiteSpace(signTool))
        {
            HandlePolicy(
                sign.OnMissingTool,
                "Signing requested but signtool.exe was not found.");
            return Array.Empty<string>();
        }

        var signToolPath = signTool!;
        if (!File.Exists(signToolPath))
        {
            HandlePolicy(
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
                HandlePolicy(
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
                var res = RunSigningTool(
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

    private static void ReportSigningProgress(IDotNetPublishProgressReporter progress, DotNetPublishStep step, string detail)
        => (progress as IDotNetPublishProgressReporterV2)?.StepProgress(
            step, string.IsNullOrEmpty(detail) ? step.Kind.ToString() : "Signing", detail);

    private byte[] SignPortableInventoryWithProgress(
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
            ProcessRunResult result = RunSigningTool(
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

    private static void ValidateAzureArtifactSigningOptions(DotNetPublishSignOptions sign)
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

    private ProcessRunResult RunSigningTool(
        string signToolPath,
        string workingDirectory,
        IReadOnlyList<string> arguments,
        TimeSpan timeout)
    {
        var result = _processRunner.RunAsync(
                new ProcessRunRequest(
                    signToolPath,
                    workingDirectory,
                    arguments,
                    timeout),
                _cancellationToken.Value)
            .GetAwaiter()
            .GetResult();
        _cancellationToken.Value.ThrowIfCancellationRequested();
        return result;
    }

    private void HandlePolicy(DotNetPublishPolicyMode policy, string message)
    {
        switch (policy)
        {
            case DotNetPublishPolicyMode.Fail:
                throw new InvalidOperationException(message);
            case DotNetPublishPolicyMode.Skip:
                if (_logger.IsVerbose) _logger.Verbose($"{message} (policy=Skip)");
                break;
            case DotNetPublishPolicyMode.Warn:
            default:
                _logger.Warn(message);
                break;
        }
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

    internal static string ApplyTemplate(string template, IReadOnlyDictionary<string, string> tokens)
    {
        var t = template ?? string.Empty;
        foreach (var kv in tokens)
            t = ReplaceOrdinalIgnoreCase(t, "{" + kv.Key + "}", kv.Value ?? string.Empty);
        return t;
    }

    private static string ReplaceOrdinalIgnoreCase(string input, string oldValue, string newValue)
    {
        if (string.IsNullOrEmpty(input)) return input ?? string.Empty;
        if (string.IsNullOrEmpty(oldValue)) return input;

        var startIndex = 0;
        var idx = input.IndexOf(oldValue, startIndex, StringComparison.OrdinalIgnoreCase);
        if (idx < 0) return input;

        var sb = new StringBuilder(input.Length);
        while (idx >= 0)
        {
            sb.Append(input, startIndex, idx - startIndex);
            sb.Append(newValue ?? string.Empty);
            startIndex = idx + oldValue.Length;
            idx = input.IndexOf(oldValue, startIndex, StringComparison.OrdinalIgnoreCase);
        }

        sb.Append(input, startIndex, input.Length - startIndex);
        return sb.ToString();
    }

    private void RunDotnet(
        string workingDir,
        IReadOnlyList<string> args,
        IReadOnlyDictionary<string, string?>? environmentVariables = null)
    {
        var result = RunCancellableProcess("dotnet", workingDir, args, environmentVariables);
        if (result.ExitCode != 0)
        {
            var stderr = (result.StdErr ?? string.Empty).TrimEnd();
            var stdout = (result.StdOut ?? string.Empty).TrimEnd();

            var stderrTail = TailLines(stderr, maxLines: 80, maxChars: 8000);
            var stdoutTail = TailLines(stdout, maxLines: 80, maxChars: 8000);

            var msg = ExtractBestFailureLine(!string.IsNullOrWhiteSpace(stderrTail) ? stderrTail : stdoutTail);
            if (string.IsNullOrWhiteSpace(msg)) msg = "dotnet failed.";

            throw new DotNetPublishCommandException(
                message: msg,
                fileName: DotNetToolchainScope.ActiveDotNetExecutablePath ?? "dotnet",
                workingDirectory: string.IsNullOrWhiteSpace(workingDir) ? Environment.CurrentDirectory : workingDir,
                args: args,
                exitCode: result.ExitCode,
                stdOut: stdout,
                stdErr: stderr);
        }

        DotNetRepositoryReleaseService.LogWarningLines(_logger, $"dotnet {FirstArgument(args)}", result.StdOut, result.StdErr);
        if (_logger.IsVerbose)
        {
            if (!string.IsNullOrWhiteSpace(result.StdOut)) _logger.Verbose(result.StdOut.TrimEnd());
            if (!string.IsNullOrWhiteSpace(result.StdErr)) _logger.Verbose(result.StdErr.TrimEnd());
        }
    }

    private (int ExitCode, string StdOut, string StdErr) RunCancellableProcess(
        string fileName,
        string workingDir,
        IReadOnlyList<string> args,
        IReadOnlyDictionary<string, string?>? environmentVariables,
        bool useDotNetEnvironment = true)
    {
        fileName = ResolveDotNetChildExecutable(fileName, workingDir);
        IEnumerable<string> inheritedVariableNames = Environment.GetEnvironmentVariables().Keys
            .Cast<object?>()
            .Select(key => key?.ToString())
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Select(name => name!);
        IReadOnlyDictionary<string, string?> safeEnvironment = useDotNetEnvironment
            ? CreateSafeDotNetChildEnvironment(
                environmentVariables,
                inheritedVariableNames,
                removeUnapprovedAmbient: DotNetToolchainScope.ActiveStrictDotNetEnvironment,
                resolvedDotNetExecutablePath: fileName)
            : CreateSafeMsBuildChildEnvironment(
                environmentVariables,
                inheritedVariableNames,
                removeUnapprovedAmbient: DotNetToolchainScope.ActiveStrictDotNetEnvironment);
        var lineReceived = DotNetToolchainScope.ActiveProcessLineReceived;
        var result = _processRunner.RunAsync(
                new ProcessRunRequest(
                    fileName,
                    string.IsNullOrWhiteSpace(workingDir) ? Environment.CurrentDirectory : workingDir,
                    args,
                    Timeout.InfiniteTimeSpan,
                    safeEnvironment,
                    captureOutput: true,
                    captureError: true,
                    outputLineReceived: lineReceived,
                    errorLineReceived: lineReceived),
                _cancellationToken.Value)
            .GetAwaiter()
            .GetResult();
        ValidateActiveDotNetInstallationSnapshot(fileName, verifyHashes: false);
        DotNetToolchainScope.ActiveNativeAotPathSnapshot?.ValidateUnchanged(verifyHashes: false);
        _cancellationToken.Value.ThrowIfCancellationRequested();
        return (result.ExitCode, result.StdOut, result.StdErr);
    }

    internal static string ResolveRunDotNetExecutablePath()
    {
        string? configuredPath = Environment.GetEnvironmentVariable("POWERFORGE_DOTNET_PATH");
        if (!string.IsNullOrWhiteSpace(configuredPath))
        {
            string candidate;
            try
            {
                candidate = Path.GetFullPath(configuredPath.Trim().Trim('"'));
            }
            catch (Exception exception)
            {
                throw new InvalidOperationException(
                    "POWERFORGE_DOTNET_PATH must identify a rooted trusted dotnet executable.",
                    exception);
            }
            if (!Path.IsPathRooted(configuredPath.Trim().Trim('"')) ||
                !TryResolveTrustedBuildTool("dotnet", out string configuredTool) ||
                !string.Equals(
                    candidate,
                    configuredTool,
                    DotNetPublishPaths.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    $"POWERFORGE_DOTNET_PATH does not identify a trusted dotnet installation: {configuredPath}.");
            }
            return configuredTool;
        }

        if (!TryResolveTrustedBuildTool("dotnet", out string dotNetPath))
        {
            throw new InvalidOperationException(
                "A trusted dotnet executable could not be resolved for the publish run.");
        }
        return dotNetPath;
    }

    internal static string ResolveDotNetChildExecutable(
        string fileName,
        string? workingDirectory = null)
    {
        if (!fileName.Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            return fileName;

        string? path = DotNetToolchainScope.ActiveDotNetExecutablePath;
        string? expectedSha256 = DotNetToolchainScope.ActiveDotNetExecutableSha256;
        if (string.IsNullOrWhiteSpace(path))
        {
            path = ResolveRunDotNetExecutablePath();
            string sha256 = PublishSourceProvenance.ComputeSha256Hex(File.ReadAllBytes(path));
            ValidateDotNetExecutableSnapshot(path, sha256);
            expectedSha256 = sha256;
            if (DotNetToolchainScope.ActiveToolSnapshotScope)
            {
                DotNetToolchainScope.ActiveDotNetExecutablePath = path;
                DotNetToolchainScope.ActiveDotNetExecutableSha256 = sha256;
            }
        }
        string resolvedPath = path!;
        ValidateDotNetExecutableSnapshot(resolvedPath, expectedSha256);
        if (DotNetToolchainScope.ActiveToolSnapshotScope && DotNetToolchainScope.ActiveStrictDotNetEnvironment)
        {
            string effectiveWorkingDirectory = string.IsNullOrWhiteSpace(workingDirectory)
                ? Environment.CurrentDirectory
                : workingDirectory!;
            TrustedDotNetInstallationSnapshot snapshot = DotNetToolchainScope.ActiveDotNetInstallationSnapshot ??=
                TrustedDotNetInstallationSnapshot.Create(
                    resolvedPath,
                    effectiveWorkingDirectory);
            snapshot.EnsureSelection(
                resolvedPath,
                effectiveWorkingDirectory);
            snapshot.ValidateUnchanged(verifyHashes: false);
        }
        return resolvedPath;
    }

    private static void ValidateActiveDotNetInstallationSnapshot(string fileName, bool verifyHashes)
    {
        string? activePath = DotNetToolchainScope.ActiveDotNetExecutablePath;
        if (string.IsNullOrWhiteSpace(activePath) ||
            !string.Equals(
                Path.GetFullPath(fileName),
                Path.GetFullPath(activePath),
                DotNetPublishPaths.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
        {
            return;
        }
        DotNetToolchainScope.ActiveDotNetInstallationSnapshot?.ValidateUnchanged(verifyHashes);
    }

    internal static string ResolveRunGitExecutablePath()
    {
        string? configuredPath = Environment.GetEnvironmentVariable("POWERFORGE_GIT_PATH");
        if (!string.IsNullOrWhiteSpace(configuredPath))
        {
            string candidate;
            try
            {
                candidate = Path.GetFullPath(configuredPath.Trim().Trim('"'));
            }
            catch (Exception exception)
            {
                throw new InvalidOperationException(
                    "POWERFORGE_GIT_PATH must identify a rooted trusted Git executable.",
                    exception);
            }
            if (!Path.IsPathRooted(configuredPath.Trim().Trim('"')) ||
                !TryResolveTrustedBuildTool("git", out string configuredTool) ||
                !string.Equals(
                    candidate,
                    configuredTool,
                    DotNetPublishPaths.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    $"POWERFORGE_GIT_PATH does not identify a trusted Git executable: {configuredPath}.");
            }
            return configuredTool;
        }

        if (!TryResolveTrustedBuildTool("git", out string gitPath))
            throw new InvalidOperationException("A trusted Git executable could not be resolved for the publish run.");
        return gitPath;
    }

    internal static string ResolveGitChildExecutable(string fileName)
    {
        if (!fileName.Equals("git", StringComparison.OrdinalIgnoreCase))
            return fileName;

        string? path = DotNetToolchainScope.ActiveGitExecutablePath;
        string? expectedSha256 = DotNetToolchainScope.ActiveGitExecutableSha256;
        if (string.IsNullOrWhiteSpace(path))
        {
            path = ResolveRunGitExecutablePath();
            string sha256 = PublishSourceProvenance.ComputeSha256Hex(File.ReadAllBytes(path));
            ValidateGitExecutableSnapshot(path, sha256);
            expectedSha256 = sha256;
            if (DotNetToolchainScope.ActiveToolSnapshotScope)
            {
                PublishProvenanceLease gitExecutableLease = PublishProvenanceLease.Create(new[] { path });
                try
                {
                    ValidateGitExecutableSnapshot(path, sha256);
                    DotNetToolchainScope.ActiveGitExecutablePath = path;
                    DotNetToolchainScope.ActiveGitExecutableSha256 = sha256;
                    DotNetToolchainScope.ActiveGitExecutableLease = gitExecutableLease;
                }
                catch
                {
                    gitExecutableLease.Dispose();
                    throw;
                }
            }
        }
        string resolvedPath = path!;
        PublishProvenanceLease? lease = DotNetToolchainScope.ActiveGitExecutableLease;
        if (DotNetToolchainScope.ActiveToolSnapshotScope && lease is not null)
            lease.ValidateUnchanged();
        else
            ValidateGitExecutableSnapshot(resolvedPath, expectedSha256);
        return resolvedPath;
    }

    internal static void ValidateGitExecutableSnapshot(string path, string? expectedSha256)
    {
        if (!IsIndependentlyTrustedGitExecutable(path))
            throw new InvalidOperationException($"The selected Git executable is not independently trusted: {path}.");
        if (string.IsNullOrWhiteSpace(expectedSha256))
            return;

        string actualSha256 = PublishSourceProvenance.ComputeSha256Hex(File.ReadAllBytes(path));
        if (!string.Equals(actualSha256, expectedSha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"The selected Git executable changed after admission: {path}.");
    }

    internal static void ValidateDotNetExecutableSnapshot(string path, string? expectedSha256)
    {
        if (!IsIndependentlyTrustedDotNetExecutable(path))
        {
            throw new InvalidOperationException(
                $"The selected dotnet executable is not independently trusted: {path}.");
        }
        if (string.IsNullOrWhiteSpace(expectedSha256))
            return;

        string actualSha256 = PublishSourceProvenance.ComputeSha256Hex(File.ReadAllBytes(path));
        if (!string.Equals(actualSha256, expectedSha256, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"The selected dotnet executable changed after admission: {path}.");
        }
    }

    private static void ValidateExplicitDotNetEnvironmentVariables(
        IReadOnlyDictionary<string, string?>? environmentVariables)
    {
        foreach (KeyValuePair<string, string?> variable in
                 environmentVariables ?? new Dictionary<string, string?>())
        {
            if (IsUncontrolledRuntimeInjectionEnvironmentVariable(variable.Key) &&
                !string.IsNullOrEmpty(variable.Value))
            {
                throw new InvalidOperationException(
                    $"Dotnet environment variable '{variable.Key}' is not allowed because it can inject executable runtime or build behavior.");
            }
        }
    }

    internal static void ValidateNativeAotEnvironmentVariables(DotNetPublishPlan plan)
    {
        bool hasNativeAot = PlanUsesNativeAot(plan);
        if (hasNativeAot &&
            plan.EnvironmentVariables.TryGetValue("PATH", out string? path) &&
            !string.IsNullOrWhiteSpace(path))
        {
            throw new InvalidOperationException(
                "An explicit PATH is not allowed for NativeAOT publish because it can replace native compiler or linker tools.");
        }
    }

    private static bool PlanUsesNativeAot(DotNetPublishPlan plan)
        => (plan.Targets ?? Array.Empty<DotNetPublishTargetPlan>())
            .SelectMany(target => target.Combinations ?? Array.Empty<DotNetPublishTargetCombination>())
            .Any(combination => combination.Style == DotNetPublishStyle.AotSpeed ||
                                combination.Style == DotNetPublishStyle.AotSize);

    internal static IReadOnlyDictionary<string, string?> CreateSafeDotNetChildEnvironment(
        IReadOnlyDictionary<string, string?>? environmentVariables)
        => CreateSafeDotNetChildEnvironment(
            environmentVariables,
            Environment.GetEnvironmentVariables().Keys
                .Cast<object?>()
                .Select(key => key?.ToString())
                .Where(name => !string.IsNullOrWhiteSpace(name))
                .Select(name => name!),
            removeUnapprovedAmbient: true,
            resolvedDotNetExecutablePath: null);

    internal static IReadOnlyDictionary<string, string?> CreateSafeDotNetChildEnvironment(
        IReadOnlyDictionary<string, string?>? environmentVariables,
        string resolvedDotNetExecutablePath)
        => CreateSafeDotNetChildEnvironment(
            environmentVariables,
            Environment.GetEnvironmentVariables().Keys
                .Cast<object?>()
                .Select(key => key?.ToString())
                .Where(name => !string.IsNullOrWhiteSpace(name))
                .Select(name => name!),
            removeUnapprovedAmbient: true,
            resolvedDotNetExecutablePath: resolvedDotNetExecutablePath);

    internal static IReadOnlyDictionary<string, string?> CreateSafeDotNetChildEnvironment(
        IReadOnlyDictionary<string, string?>? environmentVariables,
        IEnumerable<string> inheritedVariableNames)
        => CreateSafeDotNetChildEnvironment(
            environmentVariables,
            inheritedVariableNames,
            removeUnapprovedAmbient: true,
            resolvedDotNetExecutablePath: null);

    internal static IReadOnlyDictionary<string, string?> CreateSafeDotNetChildEnvironment(
        IReadOnlyDictionary<string, string?>? environmentVariables,
        IEnumerable<string> inheritedVariableNames,
        bool removeUnapprovedAmbient,
        string? resolvedDotNetExecutablePath = null)
        => CreateSafeBuildChildEnvironment(
            environmentVariables,
            inheritedVariableNames,
            removeUnapprovedAmbient,
            configureDotNetRuntime: true,
            resolvedDotNetExecutablePath: resolvedDotNetExecutablePath);

    internal static IReadOnlyDictionary<string, string?> CreateSafeMsBuildChildEnvironment(
        IReadOnlyDictionary<string, string?>? environmentVariables,
        IEnumerable<string> inheritedVariableNames,
        bool removeUnapprovedAmbient)
        => CreateSafeBuildChildEnvironment(
            environmentVariables,
            inheritedVariableNames,
            removeUnapprovedAmbient,
            configureDotNetRuntime: false,
            resolvedDotNetExecutablePath: null);

    private static IReadOnlyDictionary<string, string?> CreateSafeBuildChildEnvironment(
        IReadOnlyDictionary<string, string?>? environmentVariables,
        IEnumerable<string> inheritedVariableNames,
        bool removeUnapprovedAmbient,
        bool configureDotNetRuntime,
        string? resolvedDotNetExecutablePath)
    {
        ValidateExplicitDotNetEnvironmentVariables(environmentVariables);
        var values = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (KeyValuePair<string, string?> variable in
                 environmentVariables ?? new Dictionary<string, string?>())
        {
            values[variable.Key] = variable.Value;
        }
        foreach (string name in inheritedVariableNames)
        {
            if (!string.IsNullOrWhiteSpace(name) &&
                !values.ContainsKey(name) &&
                (IsUncontrolledRuntimeInjectionEnvironmentVariable(name) ||
                 (removeUnapprovedAmbient &&
                 !IsApprovedDotNetChildAmbientEnvironmentVariable(name))))
                values[name] = null;
        }
        string? resolvedDotNetPath = configureDotNetRuntime
            ? string.IsNullOrWhiteSpace(resolvedDotNetExecutablePath)
                ? ResolveDotNetChildExecutable("dotnet")
                : Path.GetFullPath(resolvedDotNetExecutablePath)
            : null;
        values["DOTNET_ROOT"] = resolvedDotNetPath is null
            ? null
            : Path.GetDirectoryName(resolvedDotNetPath);
        values["DOTNET_ROOT(x86)"] = null;
        values["DOTNET_MULTILEVEL_LOOKUP"] = configureDotNetRuntime ? "0" : null;
        foreach (string name in DisabledUserMsBuildImportEnvironmentVariables)
            values[name] = "false";
        if (configureDotNetRuntime && DotNetToolchainScope.ActiveNativeAotPublish)
        {
            string dotNetPath = resolvedDotNetPath!;
            string trustedNativeAotPath = BuildTrustedNativeAotPath(
                dotNetPath,
                Environment.GetEnvironmentVariable("PATH"));
            if (DotNetToolchainScope.ActiveToolSnapshotScope)
            {
                TrustedNativeAotPathSnapshot snapshot = DotNetToolchainScope.ActiveNativeAotPathSnapshot ??=
                    TrustedNativeAotPathSnapshot.Create(trustedNativeAotPath);
                snapshot.EnsurePath(trustedNativeAotPath);
                snapshot.ValidateUnchanged(verifyHashes: false);
            }
            values["PATH"] = trustedNativeAotPath;
        }
        return values;
    }

    private static readonly string[] DisabledUserMsBuildImportEnvironmentVariables =
    {
        "ImportUserLocationsByWildcardBeforeMicrosoftCommonProps",
        "ImportUserLocationsByWildcardAfterMicrosoftCommonProps",
        "ImportUserLocationsByWildcardBeforeMicrosoftCommonTargets",
        "ImportUserLocationsByWildcardAfterMicrosoftCommonTargets",
        "ImportUserLocationsByWildcardBeforeMicrosoftCSharpTargets",
        "ImportUserLocationsByWildcardAfterMicrosoftCSharpTargets",
        "ImportUserLocationsByWildcardBeforeMicrosoftVisualBasicTargets",
        "ImportUserLocationsByWildcardAfterMicrosoftVisualBasicTargets",
        "ImportUserLocationsByWildcardBeforeMicrosoftNetFrameworkProps",
        "ImportUserLocationsByWildcardAfterMicrosoftNetFrameworkProps",
        "ImportUserLocationsByWildcardBeforeMicrosoftNetFrameworkTargets",
        "ImportUserLocationsByWildcardAfterMicrosoftNetFrameworkTargets"
    };

    private static bool IsApprovedDotNetChildAmbientEnvironmentVariable(string name)
        => IsApprovedControlledBuildEnvironmentVariable(name) ||
           // Sanitizer-generated removals must not erase the runner's lifetime defaults.
           // Explicit caller values (including null) are still copied before filtering.
           name.Equals(DotNetProcessLifetime.DisableNodeReuseEnvironmentVariable, StringComparison.OrdinalIgnoreCase) ||
           name.Equals(DotNetProcessLifetime.DisableCliMsBuildServerEnvironmentVariable, StringComparison.OrdinalIgnoreCase) ||
           name.Equals("APPDATA", StringComparison.OrdinalIgnoreCase) ||
           name.Equals("HOME", StringComparison.OrdinalIgnoreCase) ||
           name.Equals("LOCALAPPDATA", StringComparison.OrdinalIgnoreCase) ||
           name.Equals("NUMBER_OF_PROCESSORS", StringComparison.OrdinalIgnoreCase) ||
           name.Equals("OS", StringComparison.OrdinalIgnoreCase) ||
           name.Equals("PATH", StringComparison.OrdinalIgnoreCase) ||
           name.Equals("SYSTEMDRIVE", StringComparison.OrdinalIgnoreCase) ||
           name.Equals("TEMP", StringComparison.OrdinalIgnoreCase) ||
           name.Equals("TMP", StringComparison.OrdinalIgnoreCase) ||
           name.Equals("TMPDIR", StringComparison.OrdinalIgnoreCase) ||
           name.Equals("USERPROFILE", StringComparison.OrdinalIgnoreCase);

    private static (int ExitCode, string StdOut, string StdErr) RunProcess(
        string fileName,
        string workingDir,
        IReadOnlyList<string> args,
        IReadOnlyDictionary<string, string?>? environmentVariables = null)
    {
        var result = RunProcessCore(fileName, workingDir, args, timeout: null, environmentVariables);
        return (result.ExitCode, result.StdOut, result.StdErr);
    }

    private static (int ExitCode, string StdOut, string StdErr, bool TimedOut) RunProcessWithTimeout(
        string fileName,
        string workingDir,
        IReadOnlyList<string> args,
        TimeSpan timeout,
        CancellationToken cancellationToken)
        => RunProcessCore(
            fileName,
            workingDir,
            args,
            timeout,
            environmentVariables: null,
            cancellationToken);

    internal static (int ExitCode, string StdOut, string StdErr, bool TimedOut) RunProcessCore(
        string fileName,
        string workingDir,
        IReadOnlyList<string> args,
        TimeSpan? timeout,
        IReadOnlyDictionary<string, string?>? environmentVariables,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        fileName = ResolveGitChildExecutable(fileName);
        var psi = new ProcessStartInfo
        {
            FileName = fileName,
            WorkingDirectory = string.IsNullOrWhiteSpace(workingDir) ? Environment.CurrentDirectory : workingDir,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        ProcessStartInfoEncoding.TryApplyUtf8(psi);

        DotNetProcessLifetime.DisableBuildServerReuse(psi);
        if (environmentVariables is not null)
        {
            foreach (var variable in environmentVariables)
            {
                if (string.IsNullOrWhiteSpace(variable.Key))
                    continue;

                if (variable.Value is null)
                    psi.EnvironmentVariables.Remove(variable.Key);
                else
                    psi.EnvironmentVariables[variable.Key] = variable.Value;
            }
        }

#if NET472
        psi.Arguments = BuildWindowsArgumentString(args);
#else
        foreach (var a in args) psi.ArgumentList.Add(a);
#endif

        using var p = Process.Start(psi)!;
        using var cancellationRegistration = cancellationToken.Register(
            static state => TryKillProcessTree((Process)state!),
            p);
        if (timeout.HasValue && timeout.Value > TimeSpan.Zero && timeout.Value != Timeout.InfiniteTimeSpan)
        {
            var stdoutCapture = new RedirectedProcessOutput();
            var stderrCapture = new RedirectedProcessOutput();
            var exited = false;
            var completed = false;
            try
            {
                stdoutCapture = RedirectedProcessOutput.Start(p.StandardOutput);
                stderrCapture = RedirectedProcessOutput.Start(p.StandardError);
                exited = p.WaitForExit(ToTimeoutMilliseconds(timeout.Value));
                if (!exited) TryKillProcessTree(p);
                // A short-lived parent can exit while an inherited pipe remains open in a
                // descendant. Give an already-armed reader enough time to drain the parent's
                // final chunk under loaded CI hosts before cancelling the inherited handle.
                DrainRedirectedOutputReads(stdoutCapture, stderrCapture, TimeSpan.FromSeconds(1));
                completed = true;
            }
            finally
            {
                if (!completed) TryKillProcessTree(p);
                try { StopRedirectedOutputReads(stdoutCapture, stderrCapture); }
                catch when (!completed) { /* Preserve the original failure after both readers finish. */ }
            }
            string timedStdout = stdoutCapture.Snapshot();
            string timedStderr = stderrCapture.Snapshot();
            if (!exited)
                timedStderr = AppendProcessTimeoutMessage(timedStderr, timeout.Value);
            cancellationToken.ThrowIfCancellationRequested();
            return exited
                ? (p.ExitCode, timedStdout, timedStderr, false)
                : (-1, timedStdout, timedStderr, true);
        }

        Task<string> stdoutReadTask = p.StandardOutput.ReadToEndAsync();
        Task<string> stderrReadTask = p.StandardError.ReadToEndAsync();
        p.WaitForExit();
        Task.WaitAll(stdoutReadTask, stderrReadTask);
        cancellationToken.ThrowIfCancellationRequested();
        return (p.ExitCode, stdoutReadTask.Result, stderrReadTask.Result, false);
    }

    private static string AppendProcessTimeoutMessage(string stderr, TimeSpan timeout)
    {
        string timeoutMessage = $"Process timed out after {Math.Ceiling(timeout.TotalSeconds)} second(s).";
        return string.IsNullOrEmpty(stderr)
            ? timeoutMessage
            : stderr.TrimEnd() + Environment.NewLine + timeoutMessage;
    }

    private static int ToTimeoutMilliseconds(TimeSpan timeout)
    {
        var milliseconds = timeout.TotalMilliseconds;
        if (milliseconds >= int.MaxValue) return int.MaxValue;
        return Math.Max(1, (int)Math.Ceiling(milliseconds));
    }

    private static void TryKillProcessTree(Process process)
    {
        try
        {
#if NET472
            process.Kill();
#else
            process.Kill(entireProcessTree: true);
#endif
        }
        catch
        {
            // best effort
        }
        try
        {
            process.WaitForExit(5000);
        }
        catch
        {
            // best effort
        }
    }

#if NET472
    private static string BuildWindowsArgumentString(IEnumerable<string> arguments)
        => string.Join(" ", arguments.Select(EscapeWindowsArgument));

    // Based on .NET's internal ProcessStartInfo quoting behavior for Windows CreateProcess.
    private static string EscapeWindowsArgument(string arg)
    {
        if (arg is null) return "\"\"";
        if (arg.Length == 0) return "\"\"";

        bool needsQuotes = arg.Any(ch => char.IsWhiteSpace(ch) || ch == '"');
        if (!needsQuotes) return arg;

        var sb = new StringBuilder();
        sb.Append('"');

        int backslashCount = 0;
        foreach (var ch in arg)
        {
            if (ch == '\\')
            {
                backslashCount++;
                continue;
            }

            if (ch == '"')
            {
                sb.Append('\\', backslashCount * 2 + 1);
                sb.Append('"');
                backslashCount = 0;
                continue;
            }

            if (backslashCount > 0)
            {
                sb.Append('\\', backslashCount);
                backslashCount = 0;
            }

            sb.Append(ch);
        }

        if (backslashCount > 0)
            sb.Append('\\', backslashCount * 2);

        sb.Append('"');
        return sb.ToString();
    }
#endif

    private static string? TailLines(string? text, int maxLines, int maxChars)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;

        var normalized = (text ?? string.Empty).Replace("\r\n", "\n");
        var end = normalized.Length;
        if (end == 0) return null;

        maxLines = Math.Max(1, maxLines);
        maxChars = Math.Max(1, maxChars);

        int lines = 0;
        int start = 0;
        for (int i = end - 1; i >= 0; i--)
        {
            if (normalized[i] == '\n')
            {
                lines++;
                if (lines > maxLines)
                {
                    start = i + 1;
                    break;
                }
            }
        }

        var tail = normalized.Substring(start).TrimEnd();
        if (tail.Length > maxChars)
            tail = tail.Substring(tail.Length - maxChars);
        return tail;
    }

}
