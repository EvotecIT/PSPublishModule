using System.IO.Compression;
using System.Text.RegularExpressions;

namespace PowerForge;

/// <summary>
/// Reusable typed client for <c>dotnet nuget</c> operations.
/// </summary>
public sealed partial class DotNetNuGetClient
{
    private readonly IProcessRunner _processRunner;
    private readonly string _dotNetExecutable;
    private readonly TimeSpan _defaultTimeout;
    private readonly string _runtimeDirectoryRoot;

    /// <summary>
    /// Initializes a new instance of the <see cref="DotNetNuGetClient"/> class.
    /// </summary>
    /// <param name="processRunner">Optional process runner implementation.</param>
    /// <param name="dotNetExecutable">Optional dotnet executable name or path.</param>
    /// <param name="defaultTimeout">Optional default timeout.</param>
    /// <param name="runtimeDirectoryRoot">Optional runtime directory root for temporary response files.</param>
    public DotNetNuGetClient(
        IProcessRunner? processRunner = null,
        string dotNetExecutable = "dotnet",
        TimeSpan? defaultTimeout = null,
        string? runtimeDirectoryRoot = null)
    {
        _processRunner = processRunner ?? new ProcessRunner();
        _dotNetExecutable = string.IsNullOrWhiteSpace(dotNetExecutable) ? "dotnet" : dotNetExecutable;
        _defaultTimeout = defaultTimeout ?? TimeSpan.FromMinutes(10);
        _runtimeDirectoryRoot = NormalizeRuntimeDirectoryRoot(runtimeDirectoryRoot);
    }

    /// <summary>
    /// Optional logger. When set, pushes and signing report a heartbeat while <c>dotnet nuget</c> is running,
    /// so a slow feed or a signing prompt never looks like a hung release.
    /// </summary>
    public ILogger? Logger { get; set; }

    internal Func<PublicationIntegrityReads> CreateStagingReads { get; set; } = static () => new PublicationIntegrityReads();

    private OperationHeartbeat? StartHeartbeat(string label)
        => Logger is null ? null : OperationHeartbeat.Start(Logger, label);

    /// <summary>
    /// Executes <c>dotnet nuget push</c> using a temporary response file.
    /// </summary>
    /// <param name="request">Push request.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Structured push result.</returns>
    public Task<DotNetNuGetPushResult> PushPackageAsync(DotNetNuGetPushRequest request, CancellationToken cancellationToken = default)
        => PushPackageCoreAsync(request, cancellationToken, null);

    private async Task<DotNetNuGetPushResult> PushPackageCoreAsync(
        DotNetNuGetPushRequest request, CancellationToken cancellationToken, StagedPair? staging)
    {
        if (request is null)
            throw new ArgumentNullException(nameof(request));
        if (string.IsNullOrWhiteSpace(request.PackagePath))
            throw new ArgumentException("PackagePath is required.", nameof(request));
        if (string.IsNullOrWhiteSpace(request.ApiKey))
            throw new ArgumentException("ApiKey is required.", nameof(request));
        if (string.IsNullOrWhiteSpace(request.Source))
            throw new ArgumentException("Source is required.", nameof(request));

        Directory.CreateDirectory(_runtimeDirectoryRoot);
        var responseFilePath = Path.Combine(_runtimeDirectoryRoot, $"nuget-push-{Guid.NewGuid():N}.rsp");
        PushExecutionContext? pushContext = null;

        try
        {
            pushContext = PreparePushExecutionContext(request);
            using var pins = pushContext.Value.OriginalPackage is null ? null : CreateStagingReads();
            if (pins != null && pushContext.Value.OriginalPackage is string original)
            {
                var staged = pushContext.Value.PackagePath;
                var read = pins.BeginPass(cancellationToken);
                var primary = read(original);
                var symbols = read(Path.ChangeExtension(original, ".snupkg")!);
                // Recheck the transport paths after admission, including a separate
                // symbol send following a duplicate. Hold both files until it ends.
                staging = new StagedPair(staged, () =>
                {
                    var verify = pins.BeginPass(cancellationToken);
                    if (verify(staged) != primary || verify(Path.ChangeExtension(staged, ".snupkg")!) != symbols)
                        throw new InvalidOperationException("Staged NuGet package or symbols changed before upload.");
                });
            }
            var pushTimeout = ResolvePushTimeout(request.Timeout, _defaultTimeout, PushPayloadBytes(pushContext.Value.PackagePath, request.SuppressCompanionSymbols));
            File.WriteAllText(
                responseFilePath,
                BuildPushResponseFileContent(
                    request,
                    pushContext.Value.PackagePath,
                    pushContext.Value.Source,
                    pushTimeout));

            ProcessRunResult processResult;
            using (StartHeartbeat($"dotnet nuget push {Path.GetFileName(pushContext.Value.PackagePath)}"))
            {
                ProcessRunRequest CreateCommand()
                {
                    return new ProcessRunRequest(
                        _dotNetExecutable,
                        pushContext.Value.WorkingDirectory,
                        [$"@{responseFilePath}"],
                        pushTimeout + TimeSpan.FromMinutes(1),
                        environmentVariables: new Dictionary<string, string?> { ["DOTNET_CLI_UI_LANGUAGE"] = "en-US" });
                }
                processResult = await RunPushAsync(CreateCommand, pushContext.Value, request.SuppressCompanionSymbols,
                    cancellationToken, staging).ConfigureAwait(false);
            }

            var transcript = string.Join(Environment.NewLine, processResult.StdOut, processResult.StdErr);
            bool duplicate = request.SkipDuplicate && !processResult.TimedOut &&
                DotNetRepositoryReleaseService.LooksLikeSkippedDuplicate(transcript);
            var symbolsPath = Path.ChangeExtension(pushContext.Value.PackagePath, ".snupkg");
            if (duplicate && !request.SuppressCompanionSymbols &&
                request.PackagePath.EndsWith(".nupkg", StringComparison.OrdinalIgnoreCase) &&
                File.Exists(symbolsPath) &&
                processResult.StdOut.IndexOf(Path.GetFileName(symbolsPath), StringComparison.OrdinalIgnoreCase) < 0)
            {
                // Strict push stops at an existing primary package. Continue the requested companion
                // separately, retaining the complete primary response and the companion's final error.
                DotNetNuGetPushResult companion;
                try
                {
                    companion = await PushPackageCoreAsync(new DotNetNuGetPushRequest(
                        symbolsPath, request.ApiKey, pushContext.Value.Source, request.SkipDuplicate,
                        pushContext.Value.WorkingDirectory, request.Timeout, suppressCompanionSymbols: false),
                        cancellationToken, staging).ConfigureAwait(false);
                }
                catch (DotNetRepositoryReleaseService.AdmissionStoppedException)
                {
                    // The primary already exists. Preserve that response while the
                    // incomplete pair remains a failure for dependency scheduling.
                    var message = $"Stopped before sending {Path.GetFileName(symbolsPath)}.";
                    return new DotNetNuGetPushResult(1,
                        string.Join(Environment.NewLine, Path.GetFileName(pushContext.Value.PackagePath), transcript),
                        message, processResult.Executable, processResult.Duration, false, message);
                }
                return new DotNetNuGetPushResult(
                    companion.ExitCode,
                    string.Join(Environment.NewLine, processResult.StdOut, processResult.StdErr, companion.StdOut),
                    companion.StdErr, companion.Executable, processResult.Duration + companion.Duration,
                    companion.TimedOut, companion.ErrorMessage)
                { SkippedDuplicate = companion.Succeeded };
            }

            return new DotNetNuGetPushResult(
                processResult.ExitCode,
                processResult.StdOut,
                processResult.StdErr,
                processResult.Executable,
                processResult.Duration,
                processResult.TimedOut,
                (processResult.ExitCode == 0 || duplicate) && !processResult.TimedOut
                    ? null
                    : SummarizeFailureOutput(processResult.StdErr, processResult.StdOut) ?? $"dotnet nuget push failed with exit code {processResult.ExitCode}.")
            { SkippedDuplicate = duplicate };
        }
        finally
        {
            TryDeleteFile(responseFilePath);
            if (pushContext?.StagingDirectory is string stagingDirectory)
                TryDeleteDirectory(stagingDirectory);
        }
    }

    /// <summary>
    /// Executes <c>dotnet nuget sign</c>.
    /// </summary>
    /// <param name="request">Sign request.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Structured sign result.</returns>
    public async Task<DotNetNuGetSignResult> SignPackageAsync(DotNetNuGetSignRequest request, CancellationToken cancellationToken = default)
    {
        if (request is null)
            throw new ArgumentNullException(nameof(request));
        if (request.PackagePaths.Length == 0)
            throw new ArgumentException("At least one package path is required.", nameof(request));
        if (string.IsNullOrWhiteSpace(request.CertificateFingerprint))
            throw new ArgumentException("CertificateFingerprint is required.", nameof(request));
        if (string.IsNullOrWhiteSpace(request.CertificateStoreLocation))
            throw new ArgumentException("CertificateStoreLocation is required.", nameof(request));
        if (string.IsNullOrWhiteSpace(request.CertificateStoreName))
            throw new ArgumentException("CertificateStoreName is required.", nameof(request));
        if (string.IsNullOrWhiteSpace(request.TimeStampServer))
            throw new ArgumentException("TimeStampServer is required.", nameof(request));

        var packagePaths = request.Overwrite
            ? request.PackagePaths
            : request.PackagePaths
                .Where(path => !HasNuGetSignature(path, request.WorkingDirectory))
                .ToArray();
        var skippedSignedPackages = request.PackagePaths.Length - packagePaths.Length;
        if (packagePaths.Length == 0)
        {
            return new DotNetNuGetSignResult(
                exitCode: 0,
                stdOut: $"Preserved {skippedSignedPackages} already signed NuGet package(s).",
                stdErr: string.Empty,
                executable: _dotNetExecutable,
                duration: TimeSpan.Zero,
                timedOut: false,
                errorMessage: null);
        }

        var arguments = new List<string> {
            "nuget",
            "sign"
        };
        arguments.AddRange(packagePaths);
        arguments.AddRange(new[]
        {
            "--certificate-fingerprint",
            request.CertificateFingerprint,
            "--certificate-store-location",
            request.CertificateStoreLocation,
            "--certificate-store-name",
            request.CertificateStoreName,
            "--timestamper",
            request.TimeStampServer
        });

        if (request.Overwrite)
            arguments.Add("--overwrite");

        var signLabel = packagePaths.Length == 1
            ? Path.GetFileName(packagePaths[0])
            : $"{packagePaths.Length} packages";
        ProcessRunResult processResult;
        using (StartHeartbeat($"Signing {signLabel} (dotnet nuget sign waits here while the certificate or hardware token asks for a PIN)"))
        {
            processResult = await _processRunner.RunAsync(
                new ProcessRunRequest(
                    _dotNetExecutable,
                    ResolveWorkingDirectory(request.WorkingDirectory, request.PackagePath),
                    arguments,
                    request.Timeout ?? _defaultTimeout),
                cancellationToken).ConfigureAwait(false);
        }

        var preservationMessage = skippedSignedPackages > 0
            ? $"Preserved {skippedSignedPackages} already signed NuGet package(s)."
            : null;
        var stdOut = string.IsNullOrWhiteSpace(preservationMessage)
            ? processResult.StdOut
            : string.IsNullOrWhiteSpace(processResult.StdOut)
                ? preservationMessage!
                : processResult.StdOut.TrimEnd() + Environment.NewLine + preservationMessage;

        return new DotNetNuGetSignResult(
            processResult.ExitCode,
            stdOut,
            processResult.StdErr,
            processResult.Executable,
            processResult.Duration,
            processResult.TimedOut,
            processResult.ExitCode == 0 && !processResult.TimedOut
                ? null
                : SummarizeFailureOutput(processResult.StdErr, processResult.StdOut) ?? $"dotnet nuget sign failed with exit code {processResult.ExitCode}.");
    }

    private static bool HasNuGetSignature(string packagePath, string? workingDirectory)
    {
        try
        {
            var baseDirectory = string.IsNullOrWhiteSpace(workingDirectory)
                ? Environment.CurrentDirectory
                : Path.GetFullPath(workingDirectory!);
            var resolvedPath = Path.IsPathRooted(packagePath)
                ? Path.GetFullPath(packagePath)
                : Path.GetFullPath(Path.Combine(baseDirectory, packagePath));
            if (!File.Exists(resolvedPath))
                return false;

            using var stream = File.Open(resolvedPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var archive = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: false);
            return archive.Entries.Any(entry =>
                string.Equals(entry.FullName, ".signature.p7s", StringComparison.OrdinalIgnoreCase));
        }
        catch
        {
            // Let dotnet nuget sign report missing or malformed package errors.
            return false;
        }
    }

    // dotnet nuget push gives up after 300 seconds unless told otherwise, which a large package on an ordinary
    // uplink cannot meet. Without an explicit timeout, allow two minutes plus the time to send the payload at
    // 128 KB/s, and never less than the client default.
    internal static TimeSpan ResolvePushTimeout(TimeSpan? requested, TimeSpan defaultTimeout, long payloadBytes)
    {
        if (requested is TimeSpan explicitTimeout && explicitTimeout > TimeSpan.Zero)
            return explicitTimeout;
        var sizeBased = TimeSpan.FromSeconds(120 + Math.Max(0, payloadBytes) / (128d * 1024));
        return sizeBased > defaultTimeout ? sizeBased : defaultTimeout;
    }

    // A staged push sends the package and its companion symbols in one command, unless symbols are suppressed.
    private static long PushPayloadBytes(string packagePath, bool suppressCompanionSymbols)
    {
        long total = 0;
        var symbolsPath = Path.ChangeExtension(packagePath, ".snupkg");
        var paths = suppressCompanionSymbols || string.Equals(symbolsPath, packagePath, StringComparison.OrdinalIgnoreCase)
            ? new[] { packagePath }
            : new[] { packagePath, symbolsPath };
        foreach (var path in paths)
        {
            try
            {
                if (File.Exists(path))
                    total += new FileInfo(path).Length;
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        return total;
    }

    private static string BuildPushResponseFileContent(
        DotNetNuGetPushRequest request,
        string packagePath,
        string source,
        TimeSpan timeout)
    {
        // The .NET CLI keeps quotes as literal characters when one response-file token is written per line.
        // Keep whitespace-bearing values raw so paths and keys remain single tokens without embedded quotes.
        var lines = new List<string> {
            "nuget",
            "push",
            packagePath,
            "--api-key",
            request.ApiKey,
            "--source",
            source,
            "--timeout",
            ((long)Math.Ceiling(timeout.TotalSeconds)).ToString(System.Globalization.CultureInfo.InvariantCulture)
        };

        // The CLI's --skip-duplicate masks every HTTP 409, including reserved namespaces.
        // Keep the full server response and apply the requested duplicate policy ourselves.
        if (request.SuppressCompanionSymbols)
            lines.Add("--no-symbols");

        return string.Join(Environment.NewLine, lines);
    }

    /// <summary>
    /// Keeps the NuGet.config lookup context while placing an implicit companion symbol package beside
    /// the primary package in the process working directory, as required by <c>dotnet nuget push</c>.
    /// </summary>
    private static PushExecutionContext PreparePushExecutionContext(DotNetNuGetPushRequest request)
    {
        var configurationDirectory = string.IsNullOrWhiteSpace(request.WorkingDirectory)
            ? Environment.CurrentDirectory
            : PathValueResolver.Resolve(Environment.CurrentDirectory, request.WorkingDirectory!);
        var packagePath = PathValueResolver.Resolve(
            string.IsNullOrWhiteSpace(request.WorkingDirectory)
                ? Environment.CurrentDirectory
                : configurationDirectory,
            request.PackagePath);
        var workingDirectory = string.IsNullOrWhiteSpace(request.WorkingDirectory)
            ? Path.GetDirectoryName(packagePath) ?? configurationDirectory
            : configurationDirectory;
        var source = ResolvePushSource(request.Source, workingDirectory);
        if (request.SuppressCompanionSymbols ||
            string.IsNullOrWhiteSpace(request.WorkingDirectory) ||
            packagePath.EndsWith(".snupkg", StringComparison.OrdinalIgnoreCase) ||
            !packagePath.EndsWith(".nupkg", StringComparison.OrdinalIgnoreCase))
        {
            return new PushExecutionContext(packagePath, source, workingDirectory, stagingDirectory: null);
        }

        var symbolPackagePath = Path.ChangeExtension(packagePath, ".snupkg");
        if (!File.Exists(symbolPackagePath))
            return new PushExecutionContext(packagePath, source, workingDirectory, stagingDirectory: null);

        if (!Directory.Exists(configurationDirectory))
            throw new DirectoryNotFoundException($"NuGet push working directory not found: {configurationDirectory}");

        var packageDirectory = Path.GetDirectoryName(packagePath);
        if (!string.IsNullOrWhiteSpace(packageDirectory) &&
            PathContainment.IsWithin(configurationDirectory, packageDirectory!))
        {
            return new PushExecutionContext(packagePath, source, packageDirectory!, stagingDirectory: null);
        }

        var stagingDirectory = Path.Combine(
            configurationDirectory,
            $".powerforge-nuget-push-{Guid.NewGuid():N}");
        try
        {
            StagedPair.CreateDirectory(stagingDirectory);
            var stagedPackagePath = Path.Combine(stagingDirectory, Path.GetFileName(packagePath));
            var stagedSymbolPackagePath = Path.Combine(stagingDirectory, Path.GetFileName(symbolPackagePath));
            File.Copy(packagePath, stagedPackagePath);
            File.Copy(symbolPackagePath, stagedSymbolPackagePath);
            StagedPair.Seal(stagingDirectory, stagedPackagePath, stagedSymbolPackagePath);
            return new PushExecutionContext(stagedPackagePath, source, stagingDirectory, stagingDirectory, packagePath);
        }
        catch
        {
            TryDeleteDirectory(stagingDirectory);
            throw;
        }
    }

    /// <summary>
    /// Anchors explicit relative filesystem sources to the caller's NuGet configuration context before
    /// companion-symbol handling moves the process into a package or staging directory. Bare NuGet.config
    /// source names and absolute URIs retain their original meaning.
    /// </summary>
    private static string ResolvePushSource(string source, string workingDirectory)
    {
        var trimmed = source.Trim();
        if (Uri.TryCreate(trimmed, UriKind.Absolute, out _))
            return trimmed;

        var normalized = PathValueResolver.NormalizeSeparators(trimmed);
        if (Path.IsPathRooted(normalized))
            return Path.GetFullPath(normalized);

        return normalized.StartsWith(".", StringComparison.Ordinal) ||
               normalized.IndexOf(Path.DirectorySeparatorChar) >= 0
            ? PathValueResolver.Resolve(workingDirectory, normalized)
            : trimmed;
    }

    private static string ResolveWorkingDirectory(string? workingDirectory, string packagePath)
    {
        if (!string.IsNullOrWhiteSpace(workingDirectory))
            return workingDirectory!;

        var packageDirectory = Path.GetDirectoryName(packagePath);
        if (!string.IsNullOrWhiteSpace(packageDirectory))
            return packageDirectory!;

        return Environment.CurrentDirectory;
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch
        {
            // Best-effort cleanup only.
        }
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) return;
                StagedPair.AllowCleanup(path);
                if (RuntimePlatform.IsWindows)
                {
                    // This directory contains only this push's copies; snapshots can be read-only.
                    foreach (var file in new DirectoryInfo(path).EnumerateFiles())
                        if ((file.Attributes & FileAttributes.ReparsePoint) == 0 && file.IsReadOnly) file.IsReadOnly = false;
                }
                Directory.Delete(path, recursive: true);
            }
        }
        catch
        {
            // Best-effort cleanup only.
        }
    }

    private const int MaxFailureLines = 20;
    private const int FailureTailLines = 5;

    private static readonly Regex DiagnosticLinePattern = new(
        @"\b(?:NU|MSB|CS)\d{4}\b|^\s*(?:error|warn(?:ing)?)\b|:\s*(?:error|warning)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>
    /// Builds a failure message that keeps the real cause: every line carrying a NuGet/MSBuild code
    /// (NU1xxx, NU3xxx, ...) or an error/warning marker, and otherwise the last lines of output.
    /// </summary>
    internal static string? SummarizeFailureOutput(string? stdErr, string? stdOut)
    {
        var lines = SplitLines(stdErr).Concat(SplitLines(stdOut)).ToArray();
        if (lines.Length == 0)
            return null;

        var diagnostics = lines
            .Where(line => DiagnosticLinePattern.IsMatch(line))
            .Distinct(StringComparer.Ordinal)
            .Take(MaxFailureLines)
            .ToArray();
        if (diagnostics.Length > 0)
            return string.Join(Environment.NewLine, diagnostics);

        var source = SplitLines(stdErr).ToArray();
        if (source.Length == 0)
            source = lines;
        return string.Join(Environment.NewLine, source.Skip(Math.Max(0, source.Length - FailureTailLines)));
    }

    private static IEnumerable<string> SplitLines(string? value)
        => string.IsNullOrWhiteSpace(value)
            ? Array.Empty<string>()
            : value!.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries)
                .Select(line => line.Trim())
                .Where(line => line.Length > 0);

    private static string NormalizeRuntimeDirectoryRoot(string? runtimeDirectoryRoot)
        => string.IsNullOrWhiteSpace(runtimeDirectoryRoot)
            ? Path.Combine(Path.GetTempPath(), "PowerForge", "runtime", "dotnet-nuget")
            : runtimeDirectoryRoot!;

    private readonly struct PushExecutionContext
    {
        public PushExecutionContext(
            string packagePath,
            string source,
            string workingDirectory,
            string? stagingDirectory,
            string? originalPackage = null)
        {
            PackagePath = packagePath;
            Source = source;
            WorkingDirectory = workingDirectory;
            StagingDirectory = stagingDirectory;
            OriginalPackage = originalPackage;
        }

        public string PackagePath { get; }
        public string Source { get; }
        public string WorkingDirectory { get; }
        public string? StagingDirectory { get; }
        public string? OriginalPackage { get; }
    }
}
