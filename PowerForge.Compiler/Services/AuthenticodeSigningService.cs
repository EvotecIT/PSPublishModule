using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Management.Automation;
using System.Management.Automation.Runspaces;
using System.Runtime.ExceptionServices;
using System.Security.Cryptography.X509Certificates;
using System.Runtime.InteropServices;

namespace PowerForge;

/// <summary>
/// Provides reusable Authenticode signing helpers for module and .NET release workflows.
/// </summary>
public sealed class AuthenticodeSigningService
{
    internal static string WindowsPolicy(string thumbprint, string? algorithm, string? chain, string? server,
        string? fallback, bool overwrite) =>
        string.Join("|", new[] { thumbprint, algorithm, chain, server, fallback, overwrite.ToString() }
            .Select(value => $"{value?.Length}:{value}"));

    private readonly ILogger _logger;
    private readonly SignedFileCache _signedFiles;
    internal SignedFileCache SignedFiles => _signedFiles;
    private readonly string? _timestampFallbackUrl;

    /// <summary>
    /// Creates a new signing service.
    /// </summary>
    public AuthenticodeSigningService(ILogger logger) : this(logger, null) { }

    internal AuthenticodeSigningService(ILogger logger, string? checkpointDirectory, string? timestampFallbackUrl = null, SignedFileCache? upstream = null)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _signedFiles = new SignedFileCache(checkpointDirectory, upstream);
        _timestampFallbackUrl = timestampFallbackUrl;
    }

    /// <summary>
    /// Loads a PFX certificate from disk.
    /// </summary>
    public X509Certificate2? TryLoadPfx(string pfxPath, out string? errorMessage)
    {
        errorMessage = null;

        if (string.IsNullOrWhiteSpace(pfxPath))
        {
            errorMessage = "PFX path is required.";
            return null;
        }

        var resolved = Path.GetFullPath(pfxPath.Trim().Trim('"'));
        if (!File.Exists(resolved))
        {
            errorMessage = "PFX not found.";
            return null;
        }

        try
        {
            var flags = X509KeyStorageFlags.Exportable | X509KeyStorageFlags.PersistKeySet;
#if NET10_0_OR_GREATER
            var data = File.ReadAllBytes(resolved);
            return X509CertificateLoader.LoadPkcs12(data, (string?)null, flags);
#else
            return new X509Certificate2(resolved, (string?)null, flags);
#endif
        }
        catch (Exception ex)
        {
            errorMessage = $"No certificates found for PFX ({ex.Message})";
            return null;
        }
    }

    /// <summary>
    /// Selects a code-signing certificate from the specified store.
    /// </summary>
    public CodeSigningCertificateLookupResult SelectCertificateFromStore(CertificateStoreLocation storeLocation, string? thumbprint)
    {
        try
        {
            var loc = storeLocation == CertificateStoreLocation.LocalMachine ? StoreLocation.LocalMachine : StoreLocation.CurrentUser;
            using var store = new X509Store(StoreName.My, loc);
            store.Open(OpenFlags.ReadOnly);

            var certs = store.Certificates.Cast<X509Certificate2>().Where(IsCodeSigningCert).ToArray();
            if (certs.Length == 0)
            {
                return new CodeSigningCertificateLookupResult
                {
                    Certificate = null,
                    AvailableCertificates = Array.Empty<X509Certificate2>()
                };
            }

            if (!string.IsNullOrWhiteSpace(thumbprint))
            {
                var normalized = NormalizeThumbprint(thumbprint);
                return new CodeSigningCertificateLookupResult
                {
                    Certificate = SelectValidCertificate(certs.FirstOrDefault(c => NormalizeThumbprint(c.Thumbprint) == normalized)),
                    AvailableCertificates = certs
                };
            }

            certs = certs.Where(c => c.NotBefore.ToUniversalTime() <= DateTime.UtcNow &&
                                     c.NotAfter.ToUniversalTime() > DateTime.UtcNow).ToArray();
            return new CodeSigningCertificateLookupResult
            {
                Certificate = certs.Length == 1 ? certs[0] : null,
                AvailableCertificates = certs
            };
        }
        catch (InvalidOperationException)
        {
            throw;
        }
        catch (Exception ex)
        {
            // Keep the real cause: an access or provider failure is not the same as an empty store.
            _logger.Warn($"Could not read code-signing certificates from the {storeLocation} certificate store: {ex.Message}");
            return new CodeSigningCertificateLookupResult
            {
                Certificate = null,
                AvailableCertificates = Array.Empty<X509Certificate2>()
            };
        }
    }

    /// <summary>
    /// Enumerates files matching the supplied include patterns while excluding common internal paths.
    /// </summary>
    public string[] EnumerateFiles(string root, IEnumerable<string> includePatterns, string[]? excludePathSubstrings = null)
    {
        if (string.IsNullOrWhiteSpace(root))
            throw new ArgumentException("Root path is required.", nameof(root));

        var fullRoot = Path.GetFullPath(root.Trim().Trim('"'));
        if (!Directory.Exists(fullRoot))
            throw new DirectoryNotFoundException($"Path '{fullRoot}' not found.");

        var includes = (includePatterns ?? Array.Empty<string>())
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Select(p => new WildcardPattern(p, WildcardOptions.IgnoreCase | WildcardOptions.CultureInvariant))
            .ToArray();

        var results = new List<string>();
        foreach (var file in Directory.EnumerateFiles(fullRoot, "*", SearchOption.AllDirectories))
        {
            var fileName = Path.GetFileName(file);
            if (includes.Length > 0 && !includes.Any(pattern => pattern.IsMatch(fileName)))
                continue;

            if (IsInternalsPath(file))
                continue;

            if (excludePathSubstrings is not null &&
                excludePathSubstrings.Any(x => !string.IsNullOrWhiteSpace(x) && file.IndexOf(x, StringComparison.OrdinalIgnoreCase) >= 0))
            {
                continue;
            }

            results.Add(file);
        }

        return results.ToArray();
    }

    /// <summary>
    /// Signs the requested files using the current PowerShell runspace when available.
    /// </summary>
    public IReadOnlyList<PSObject> SignFiles(AuthenticodeSignRequest request) => SignFiles(request, allowReuse: true);

    private IReadOnlyList<PSObject> SignFiles(AuthenticodeSignRequest request, bool allowReuse)
    {
        if (request is null) throw new ArgumentNullException(nameof(request));
        if (request.Certificate is null) throw new ArgumentException("Certificate is required.", nameof(request));
        CodeSigningCertificateValidation.Validate(request.Certificate);

        var files = (request.FilePaths ?? Array.Empty<string>())
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .Select(path => Path.GetFullPath(path))
            .GroupBy(path => IsWindows() ? WindowsNativePath.GetExtendedPath(path) : path, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.First())
            .ToArray();

        if (files.Length == 0)
            return Array.Empty<PSObject>();

        EnsureSigningCommandsAvailable();
        return IsWindows()
            ? SignWithWindowsAuthenticode(files, request, allowReuse)
            : SignWithOpenAuthenticode(files, request);
    }

    /// <summary>
    /// Signs and timestamps one file with the certificate's private key, in the current process.
    /// Used to unlock a hardware token before a long run so its PIN prompt comes first.
    /// </summary>
    /// <param name="certificate">Signing certificate with a private key.</param>
    /// <param name="filePath">File to sign; existing signatures are replaced.</param>
    /// <param name="timeStampServer">RFC3161 timestamp server URL.</param>
    public void SignProofFile(X509Certificate2 certificate, string filePath, string timeStampServer)
    {
        if (certificate is null) throw new ArgumentNullException(nameof(certificate));
        if (string.IsNullOrWhiteSpace(filePath)) throw new ArgumentException("File path is required.", nameof(filePath));
        var signatures = SignFiles(new AuthenticodeSignRequest
        {
            Certificate = certificate,
            FilePaths = new[] { filePath },
            TimeStampServer = timeStampServer,
            HashAlgorithm = "SHA256",
            OverwriteSigned = true,
            MaxDegreeOfParallelism = 1
        }, allowReuse: false);
        if (signatures.Count != 1)
            throw new InvalidOperationException($"Signing '{filePath}' did not return a signature.");
    }

    /// <summary>
    /// Signs a throwaway file so the signing key is unlocked now, in this process. A hardware
    /// token asks for its PIN here (once) instead of when release signing starts later.
    /// </summary>
    /// <param name="certificate">Signing certificate with a private key.</param>
    /// <param name="timeStampServer">RFC3161 timestamp server URL.</param>
    /// <returns>How long the unlock took, including any time spent at the PIN prompt.</returns>
    public TimeSpan UnlockSigningKey(X509Certificate2 certificate, string timeStampServer)
    {
        var watch = Stopwatch.StartNew();
        var directory = Path.Combine(Path.GetTempPath(), "PowerForge", "SigningUnlock", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var proof = Path.Combine(directory, "signing-unlock.ps1");
            File.WriteAllText(proof, "# Signing key unlock proof; discarded after signing.\r\n$null = '" + Guid.NewGuid().ToString("D") + "'\r\n", new System.Text.UTF8Encoding(true));
            SignProofFile(certificate, proof, timeStampServer);
        }
        finally
        {
            try { Directory.Delete(directory, recursive: true); } catch { /* best effort */ }
        }
        return watch.Elapsed;
    }

    /// <summary>
    /// Ensures that the platform-specific Authenticode signing commands are available.
    /// </summary>
    public void EnsureSigningCommandsAvailable()
    {
        if (IsWindows())
        {
            EnsureCommandAvailable("Get-AuthenticodeSignature");
            EnsureCommandAvailable("Set-AuthenticodeSignature");
            return;
        }

        EnsureCommandAvailable("Get-OpenAuthenticodeSignature");
        EnsureCommandAvailable("Set-OpenAuthenticodeSignature");
    }

    private IReadOnlyList<PSObject> SignWithWindowsAuthenticode(string[] files, AuthenticodeSignRequest request, bool allowReuse)
    {
        var partialSignatures = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var filesToSign = request.OverwriteSigned
            ? files
            : GetFilesRequiringSignature("Get-AuthenticodeSignature", files, request, partialSignatures);
        if (filesToSign.Length == 0)
            return Array.Empty<PSObject>();

        var fallback = SigningRecoverySettings.Timestamp(_timestampFallbackUrl);
        var policy = WindowsPolicy(request.Certificate.Thumbprint, request.HashAlgorithm,
            request.WindowsIncludeChain, request.TimeStampServer, fallback, request.OverwriteSigned);
        int reused = 0, timestampOnlyCount = 0;
        long providerTicks = 0, validationTicks = 0, repairTicks = 0;
        var signedFiles = SignScheduled(filesToSign, request, new[] { "Set-AuthenticodeSignature", "Get-AuthenticodeSignature" }, (createPowerShell, target, onCaller) =>
        {
            PSObject Verify(string path)
            {
                var watch = Stopwatch.StartNew();
                var result = InvokeMany("Get-AuthenticodeSignature", ps =>
                    ps.AddParameter("LiteralPath", GetWindowsAuthenticodePath(path)), createPowerShell).Single();
                System.Threading.Interlocked.Add(ref validationTicks, watch.Elapsed.Ticks);
                if (result.Properties["Status"]?.Value?.ToString() != "Valid" ||
                    result.Properties["SignerCertificate"]?.Value is not X509Certificate2 signer ||
                    signer.Thumbprint != request.Certificate.Thumbprint ||
                    (!string.IsNullOrWhiteSpace(request.TimeStampServer) && result.Properties["TimeStamperCertificate"]?.Value is null))
                    throw new InvalidOperationException($"Signed file verification failed for '{target}'.");
                return result;
            }

            bool timestampOnly = partialSignatures.Contains(target);
            PSObject Sign(string file)
            {
                if (onCaller is null) return SignCore(file, createPowerShell);
                PSObject? signature = null;
                onCaller(() => signature = SignCore(file, CreatePowerShell));
                return signature!;
            }

            PSObject SignCore(string file, Func<PowerShell> provider)
            {
                if (timestampOnly)
                {
                    var existing = InvokeMany("Get-AuthenticodeSignature", ps =>
                        ps.AddParameter("LiteralPath", GetWindowsAuthenticodePath(file)), provider).Single();
                    if (existing.Properties["Status"]?.Value?.ToString() != "Valid" ||
                        existing.Properties["SignerCertificate"]?.Value is not X509Certificate2 certificate ||
                        certificate.Thumbprint != request.Certificate.Thumbprint)
                        throw new InvalidOperationException($"Signature changed before timestamp recovery for '{target}'.");
                    return FinishTimestamp(existing, file, provider);
                }
                var watch = Stopwatch.StartNew();
                var result = InvokeMany("Set-AuthenticodeSignature", ps =>
                {
                    ps.AddParameter("LiteralPath", GetWindowsAuthenticodePath(file));
                    ps.AddParameter("Certificate", request.Certificate);
                    ps.AddParameter("TimestampServer", request.TimeStampServer);
                    ps.AddParameter("IncludeChain", request.WindowsIncludeChain);
                    ps.AddParameter("HashAlgorithm", request.HashAlgorithm);
                    if (request.OverwriteSigned) ps.AddParameter("Force");
                }, provider);
                System.Threading.Interlocked.Add(ref providerTicks, watch.Elapsed.Ticks);
                if (result.Count != 1)
                    throw new InvalidOperationException($"Authenticode signing did not return exactly one signature for '{target}'.");
                var signature = result[0];
                var status = signature.Properties["Status"]?.Value?.ToString();
                if (!string.Equals(status, "Valid", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException($"Authenticode signing failed for '{target}': {status}. {signature.Properties["StatusMessage"]?.Value}");
                return FinishTimestamp(signature, file, provider);
            }

            PSObject FinishTimestamp(PSObject signature, string file, Func<PowerShell> provider)
            {
                if (!string.IsNullOrWhiteSpace(request.TimeStampServer) &&
                    signature.Properties["TimeStamperCertificate"] is { Value: null })
                {
                    var watch = Stopwatch.StartNew();
                    using var repair = provider();
                    using var script = new StreamReader(typeof(AuthenticodeSigningService).Assembly.GetManifestResourceStream("PowerForge.Repair-Timestamp.ps1")!);
                    repair.AddScript(script.ReadToEnd())
                        .AddArgument(signature).AddArgument(GetWindowsAuthenticodePath(file))
                        .AddArgument(request.Certificate.Thumbprint).AddArgument(request.TimeStampServer).AddArgument(fallback);
                    var repaired = repair.Invoke();
                    System.Threading.Interlocked.Add(ref repairTicks, watch.Elapsed.Ticks);
                    if (repaired.Count != 1 || repaired[0].Properties["TimeStamperCertificate"]?.Value is null)
                        throw new InvalidOperationException($"Timestamp recovery failed for '{target}'.", repair.Streams.Error.FirstOrDefault()?.Exception);
                    return repaired[0];
                }
                return signature;
            }

            if (!allowReuse) return (Sign(target), true);
            var output = _signedFiles.Sign(GetWindowsAuthenticodePath(target), policy, Sign, Verify, out bool hit, request.OverwriteSigned);
            if (hit) System.Threading.Interlocked.Increment(ref reused);
            else if (timestampOnly) System.Threading.Interlocked.Increment(ref timestampOnlyCount);
            return (output, !hit && !timestampOnly);
        }, pipelineBinaries: allowReuse && filesToSign.Length >= 32 &&
            filesToSign.All(path => path.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ||
                                    path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)));
        _logger.Info($"Authenticode: {signedFiles.Count - reused - timestampOnlyCount} signed, {reused} reused, {timestampOnlyCount} timestamped without re-signing. " +
            $"Cumulative signing and timestamping {TimeSpan.FromTicks(providerTicks):c}, " +
            $"timestamp recovery {TimeSpan.FromTicks(repairTicks):c}, verification {TimeSpan.FromTicks(validationTicks):c}.");
        return signedFiles;
    }

    private IReadOnlyList<PSObject> SignWithOpenAuthenticode(string[] files, AuthenticodeSignRequest request)
    {
        return SignScheduled(files, request, new[] { "Set-OpenAuthenticodeSignature", "Get-OpenAuthenticodeSignature" }, (createPowerShell, file, _) =>
        {
            if (!request.OverwriteSigned && GetOpenSignatures(file, allowUnsigned: true, createPowerShell).Count > 0)
                return (null, false);

            // The writer normally has no output; only a separate read validates the file.
            InvokeMany("Set-OpenAuthenticodeSignature", ps =>
            {
                ps.AddParameter("LiteralPath", file);
                ps.AddParameter("Certificate", request.Certificate);
                ps.AddParameter("TimeStampServer", request.TimeStampServer);
                ps.AddParameter("IncludeOption", request.NonWindowsIncludeChain);
                ps.AddParameter("HashAlgorithm", request.HashAlgorithm);
            }, createPowerShell);
            var result = GetOpenSignatures(file, allowUnsigned: false, createPowerShell);
            if (result.Count != 1)
                throw new InvalidOperationException($"Authenticode signing did not return exactly one signature for '{file}'.");
            var certificate = (X509Certificate2)result[0].Properties["Certificate"].Value;
            if (NormalizeThumbprint(certificate.Thumbprint) != NormalizeThumbprint(request.Certificate.Thumbprint))
                throw new InvalidOperationException($"Authenticode signing returned an unexpected signer for '{file}'.");
            return (result[0], true);
        });
    }

    /// <summary>
    /// Signs the first file in the current runspace so any PIN or consent prompt happens once,
    /// then signs the rest concurrently in a runspace pool. Signs serially when the request asks
    /// for it or when the signing commands cannot be loaded into separate runspaces.
    /// </summary>
    private IReadOnlyList<PSObject> SignScheduled(
        string[] files,
        AuthenticodeSignRequest request,
        string[] signingCommands,
        Func<Func<PowerShell>, string, Action<Action>?, (PSObject? Signature, bool UsedKey)> signOne,
        bool pipelineBinaries = false)
    {
        var results = new PSObject?[files.Length];
        var progress = new SigningProgress(_logger, files.Length);
        var parallelism = files.Length > 1 ? SigningScheduler.ResolveParallelism(request.MaxDegreeOfParallelism) : 1;
        // Keep explicit serial mode entirely inline. By default overlap binary I/O
        // and verification, but marshal every private-key operation to this thread.
        bool pipeline = pipelineBinaries && parallelism == 1 && request.MaxDegreeOfParallelism == 0 &&
                        string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(SigningScheduler.ParallelismEnvironmentVariable));
        if (pipeline) parallelism = 2;
        var pool = parallelism > 1 ? TryCreateSigningRunspacePool(signingCommands, Math.Min(parallelism, files.Length - 1)) : null;
        if (pool is null)
            parallelism = 1;
        else if (pipeline)
            _logger.Verbose("Preparing and verifying two binaries at a time with serial key access on the caller.");
        else
            _logger.Verbose($"Signing files one at a time until the key is used, then up to {parallelism} file(s) at a time.");

        try
        {
            // Serial items (until the key is unlocked) run on this thread in the current runspace;
            // worker threads use the pool.
            var callerThread = Environment.CurrentManagedThreadId;
            Func<PowerShell> createPooled = () =>
            {
                var ps = PowerShell.Create();
                ps.RunspacePool = pool;
                return ps;
            };
            var outcome = SigningScheduler.RunWithCaller(
                files.Length,
                parallelism,
                (index, dispatch) =>
                {
                    var onCaller = pool is null || Environment.CurrentManagedThreadId == callerThread;
                    var item = signOne(onCaller ? CreatePowerShell : createPooled, files[index], pipeline && !onCaller ? dispatch : null);
                    results[index] = item.Signature;
                    // Recovered and preserved signatures cannot unlock a hardware key.
                    return item.UsedKey ? SigningItemOutcome.Signed : SigningItemOutcome.Skipped;
                },
                started: index => progress.Next(files[index]));

            var failures = outcome.Failures;
            if (failures.Count > 0)
            {
                foreach (var later in failures.Skip(1))
                    _logger.Warn($"Signing also failed for '{files[later.Index]}': {later.Error?.Message}");
                var first = failures[0];
                var hint = SigningScheduler.ProviderHint(failures.Select(failure => failure.Error?.Message), pipeline ? 1 : parallelism);
                _logger.Warn($"Signing failed for {failures.Count} file(s), {outcome.Attempted.Count(value => !value)} not attempted.{hint}");
                ExceptionDispatchInfo.Capture(
                    first.Error ?? new InvalidOperationException($"Authenticode signing failed for '{files[first.Index]}'.")).Throw();
            }
        }
        finally
        {
            pool?.Dispose();
        }

        var signatures = results.Where(signature => signature is not null).Select(signature => signature!).ToArray();
        progress.Complete(signatures.Length);
        return signatures;
    }

    /// <summary>
    /// Opens a runspace pool that loads the modules providing the signing commands. Returns null
    /// when a command is not a module command (for example a function defined in the session)
    /// or the pool cannot run it, so the caller signs serially in the current runspace.
    /// </summary>
    private RunspacePool? TryCreateSigningRunspacePool(string[] commandNames, int size)
    {
        RunspacePool? pool = null;
        try
        {
            var state = InitialSessionState.CreateDefault2();
            // The execution policy is left unset: worker runspaces use the process policy, and
            // setting it here would change the process-level policy when the pool opens.
            foreach (var name in commandNames)
            {
                using var ps = CreatePowerShell();
                ps.AddCommand("Get-Command").AddParameter("Name", name).AddParameter("ErrorAction", ActionPreference.SilentlyContinue);
                var command = ps.Invoke().Select(item => item.BaseObject).OfType<CommandInfo>().FirstOrDefault();
                var module = command?.Module;
                if (command is null || module is null ||
                    (command.CommandType != CommandTypes.Cmdlet && command.CommandType != CommandTypes.Function))
                {
                    _logger.Verbose($"Signing serially: '{name}' is not provided by a module that worker runspaces can load.");
                    return null;
                }

                state.ImportPSModule(new[] { !string.IsNullOrWhiteSpace(module.Path) && File.Exists(module.Path) ? module.Path : module.Name });
            }

            pool = RunspaceFactory.CreateRunspacePool(state);
            pool.SetMaxRunspaces(size);
            pool.SetMinRunspaces(1);
            pool.Open();
            foreach (var name in commandNames)
            {
                using var probe = PowerShell.Create();
                probe.RunspacePool = pool;
                probe.AddCommand("Get-Command").AddParameter("Name", name).AddParameter("ErrorAction", ActionPreference.SilentlyContinue);
                if (probe.Invoke().Count == 0)
                {
                    _logger.Verbose($"Signing serially: '{name}' is not available in worker runspaces.");
                    pool.Dispose();
                    return null;
                }
            }

            return pool;
        }
        catch (Exception ex)
        {
            _logger.Verbose($"Signing serially: worker runspaces could not be prepared ({ex.Message}).");
            pool?.Dispose();
            return null;
        }
    }

    private IReadOnlyList<PSObject> GetOpenSignatures(string file, bool allowUnsigned, Func<PowerShell> createPowerShell)
    {
        using var ps = createPowerShell();
        ps.AddCommand("Get-OpenAuthenticodeSignature")
            .AddParameter("LiteralPath", file)
            .AddParameter("ErrorAction", ActionPreference.Continue);
        var result = ps.Invoke();
        if (ps.HadErrors)
        {
            // NoSignature is the provider's unsigned-file contract. Validation/read
            // failures must never turn into permission to replace an existing signature.
            if (allowUnsigned && result.Count == 0 && ps.Streams.Error.Count > 0 &&
                ps.Streams.Error.All(error => string.Equals(error.FullyQualifiedErrorId.Split(',')[0], "NoSignature", StringComparison.Ordinal)))
                return Array.Empty<PSObject>();
            throw new InvalidOperationException($"Authenticode signature validation failed for '{file}'.", ps.Streams.Error.FirstOrDefault()?.Exception);
        }
        if (result.Count == 0 || result.Any(signature =>
                signature.Properties["Certificate"]?.Value is not X509Certificate2 certificate ||
                string.IsNullOrWhiteSpace(certificate.Thumbprint)))
            throw new InvalidOperationException($"Authenticode signature validation did not return a signer certificate for '{file}'.");
        return result.ToArray();
    }

    internal static string GetWindowsAuthenticodePath(string path)
        => path.Length >= 260 ? WindowsNativePath.GetExtendedPath(path) : path;

    private IReadOnlyList<PSObject> ReadWindowsSignatures(string command, string[] paths)
    {
        // Keep small project checks cheap and session-local providers on their calling thread.
        const int workers = 4;
        using var pool = paths.Length >= 32 ? TryCreateSigningRunspacePool(new[] { command }, workers) : null;
        if (pool is null)
            return InvokeMany(command, ps => ps.AddParameter("LiteralPath", paths));

        var batches = new IReadOnlyList<PSObject>[workers];
        try
        {
            System.Threading.Tasks.Parallel.For(0, workers, index =>
            {
                var chunk = paths.Skip(index * paths.Length / workers)
                    .Take((index + 1) * paths.Length / workers - index * paths.Length / workers).ToArray();
                batches[index] = InvokeMany(command, ps => ps.AddParameter("LiteralPath", chunk), () =>
                {
                    var ps = PowerShell.Create();
                    ps.RunspacePool = pool;
                    return ps;
                });
            });
        }
        catch (AggregateException ex) when (ex.InnerExceptions.Count == 1)
        {
            ExceptionDispatchInfo.Capture(ex.InnerExceptions[0]).Throw();
            throw;
        }
        return batches.SelectMany(batch => batch).ToArray();
    }

    private string[] GetFilesRequiringSignature(string commandName, string[] files, AuthenticodeSignRequest request, HashSet<string> partialSignatures)
    {
        var remaining = files.ToDictionary(WindowsNativePath.GetExtendedPath, file => file, StringComparer.OrdinalIgnoreCase);
        var literalPaths = files.Select(GetWindowsAuthenticodePath).ToArray();
        var timer = Stopwatch.StartNew();
        var signatures = ReadWindowsSignatures(commandName, literalPaths);
        _logger.Verbose($"Checked {literalPaths.Length} signatures in {timer.Elapsed:c}.");
        if (signatures.Count != literalPaths.Length)
            throw new InvalidOperationException($"Authenticode precheck incomplete. Received {signatures.Count} results for {literalPaths.Length} files.");
        var unsigned = new List<string>();
        int sameSigner = 0, thirdParty = 0;

        foreach (var signature in signatures)
        {
            var path = signature.Properties["Path"]?.Value?.ToString();
            if (string.IsNullOrWhiteSpace(path) || !Path.IsPathRooted(path))
                throw new InvalidOperationException("Authenticode precheck returned no absolute file path.");
            var key = WindowsNativePath.GetExtendedPath(path!);
            if (!remaining.TryGetValue(key, out var originalPath))
                throw new InvalidOperationException($"Authenticode precheck returned an unexpected or duplicate path '{path}'.");
            remaining.Remove(key);
            var status = signature.Properties["Status"]?.Value?.ToString();
            if (!string.Equals(status, "Valid", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(status, "NotSigned", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"Authenticode precheck failed for '{originalPath}': {status}. {signature.Properties["StatusMessage"]?.Value}");
            var signer = signature.Properties["SignerCertificate"]?.Value as X509Certificate2;
            // A failed timestamp request can leave a valid code signature behind.
            // Repair only this identity's partial output; preserve vendor signatures.
            var needsTimestamp = !string.IsNullOrWhiteSpace(request.TimeStampServer) &&
                string.Equals(status, "Valid", StringComparison.OrdinalIgnoreCase) &&
                signer is not null &&
                NormalizeThumbprint(signer.Thumbprint) == NormalizeThumbprint(request.Certificate.Thumbprint) &&
                signature.Properties["TimeStamperCertificate"]?.Value is null;
            if (!string.Equals(status, "NotSigned", StringComparison.OrdinalIgnoreCase) && !needsTimestamp)
            {
                if (signer != null && NormalizeThumbprint(signer.Thumbprint) == NormalizeThumbprint(request.Certificate.Thumbprint))
                    sameSigner++;
                else
                    thirdParty++;
                continue;
            }

            if (needsTimestamp) partialSignatures.Add(originalPath);
            unsigned.Add(originalPath);
        }

        _logger.Info($"Authenticode precheck: {unsigned.Count} pending, {sameSigner} already signed by this certificate, {thirdParty} third-party preserved.");
        return unsigned.ToArray();
    }

    private void EnsureCommandAvailable(string name)
    {
        using var ps = CreatePowerShell();
        ps.AddCommand("Get-Command").AddParameter("Name", name);
        var result = ps.Invoke();
        if (ps.HadErrors || result.Count == 0)
        {
            throw new InvalidOperationException($"Required signing command '{name}' is not available.");
        }
    }

    private IReadOnlyList<PSObject> InvokeMany(string commandName, Action<PowerShell> configure, Func<PowerShell>? createPowerShell = null)
    {
        using var ps = (createPowerShell ?? CreatePowerShell)();
        ps.AddCommand(commandName);
        configure(ps);
        var result = ps.Invoke();
        foreach (var warning in ps.Streams.Warning)
            _logger.Warn($"{commandName}: {warning.Message}");
        if (ps.HadErrors)
        {
            var error = ps.Streams.Error.FirstOrDefault();
            throw error?.Exception ?? new InvalidOperationException($"PowerShell command '{commandName}' failed.");
        }

        return result.ToArray();
    }

    /// <summary>
    /// Reports signing progress at Info. Small batches show every file; large batches (a module can carry
    /// thousands of scripts) show a line every <see cref="ReportEveryFiles"/> files or <see cref="ReportInterval"/>.
    /// </summary>
    internal sealed class SigningProgress
    {
        internal const int ReportEveryFiles = 25;
        internal static readonly TimeSpan ReportInterval = TimeSpan.FromSeconds(5);

        private readonly ILogger _logger;
        private readonly int _total;
        private readonly Stopwatch _stopwatch = Stopwatch.StartNew();
        private TimeSpan _lastReport;
        private int _position;

        internal SigningProgress(ILogger logger, int total)
        {
            _logger = logger;
            _total = total;
        }

        internal void Next(string file)
        {
            _position++;
            var elapsed = _stopwatch.Elapsed;
            var everyFile = _total <= ReportEveryFiles;
            if (everyFile || _position == 1 || _position % ReportEveryFiles == 0 || elapsed - _lastReport >= ReportInterval)
            {
                _lastReport = elapsed;
                _logger.Info($"Signing {_position}/{_total}: {(everyFile ? Path.GetFileName(file) : file)}");
            }
            else
            {
                _logger.Verbose($"Signing {_position}/{_total}: {file}");
            }
        }

        internal void Complete(int signed)
        {
            _stopwatch.Stop();
            var skipped = _total - signed;
            _logger.Info(
                $"Signed {signed} of {_total} file(s) in {OperationDisplay.FormatDuration(_stopwatch.Elapsed)}" +
                (skipped > 0 ? $" ({skipped} already signed)." : "."));
        }
    }

    private static PowerShell CreatePowerShell()
    {
        if (Runspace.DefaultRunspace is not null)
            return PowerShell.Create(RunspaceMode.CurrentRunspace);

        return PowerShell.Create();
    }

    private static bool IsInternalsPath(string filePath)
    {
        return filePath.IndexOf($"{Path.DirectorySeparatorChar}Internals{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase) >= 0 ||
               filePath.IndexOf("/Internals/", StringComparison.OrdinalIgnoreCase) >= 0 ||
               filePath.IndexOf("\\Internals\\", StringComparison.OrdinalIgnoreCase) >= 0;
    }

    private static X509Certificate2? SelectValidCertificate(X509Certificate2? certificate)
    {
        if (certificate is not null)
            CodeSigningCertificateValidation.Validate(certificate);
        return certificate;
    }

    private static bool IsCodeSigningCert(X509Certificate2 cert)
    {
        if (!cert.HasPrivateKey)
            return false;

        foreach (var ext in cert.Extensions)
        {
            if (ext is not X509EnhancedKeyUsageExtension eku)
                continue;

            foreach (var oid in eku.EnhancedKeyUsages)
            {
                if (string.Equals(oid.Value, "1.3.6.1.5.5.7.3.3", StringComparison.Ordinal))
                    return true;
            }
        }

        return false;
    }

    private static string NormalizeThumbprint(string? thumbprint)
        => (thumbprint ?? string.Empty).Replace(" ", string.Empty).ToUpperInvariant();

    private static bool IsWindows()
    {
#if NET472
        return Environment.OSVersion.Platform == PlatformID.Win32NT;
#else
        return RuntimeInformation.IsOSPlatform(OSPlatform.Windows);
#endif
    }
}
