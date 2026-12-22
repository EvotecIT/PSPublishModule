using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace PowerForge;

internal sealed partial class PowerShellModulePipelineHostedOperations :
    IModulePipelineHostedOperations,
    IModulePipelinePublishPreflightOperations,
    IModulePipelineSigningPreflightOperations
{
    private readonly System.Threading.AsyncLocal<SigningScope?> signingScope = new();
    internal SigningScope? CurrentSigning => signingScope.Value;
    internal SigningScope BeginSigning() => new(this);

    internal sealed class SigningScope : IDisposable
    {
        private readonly PowerShellModulePipelineHostedOperations host;
        private readonly SigningScope? previous;
        internal Action<DotNetReleaseBuildAssemblySigningRequest> Signer { get; }
        internal SignedFileCache ModuleSignatures { get; } = new();
        internal Func<IEnumerable<SignedFileCache>>? PackageSignatures { get; set; }

        internal SigningScope(PowerShellModulePipelineHostedOperations host)
        {
            this.host = host;
            previous = host.CurrentSigning;
            Signer = DotNetAssemblySigningCallbackFactory.Create(host._logger, this);
            host.signingScope.Value = this;
        }

        public void Dispose()
        {
            PackageSignatures = null;
            host.signingScope.Value = previous;
        }
    }

    private readonly IPowerShellRunner _runner;
    private readonly ILogger _logger;
    private readonly bool _isWindows;
    private readonly BinaryDependencyPreflightService _dependencyPreflight;
    private readonly string _moduleSearchPath;

    internal PowerShellModulePipelineHostedOperations(IPowerShellRunner runner, ILogger logger)
        : this(runner, logger, Path.DirectorySeparatorChar == '\\')
    {
    }

    internal PowerShellModulePipelineHostedOperations(IPowerShellRunner runner, ILogger logger, bool isWindows)
    {
        _runner = runner ?? throw new ArgumentNullException(nameof(runner));
        _logger = logger ?? new NullLogger();
        _isWindows = isWindows;
        _moduleSearchPath = Environment.GetEnvironmentVariable("PSModulePath") ?? string.Empty;
        _dependencyPreflight = new BinaryDependencyPreflightService(_logger, _runner);
    }

    internal PowerShellModulePipelineHostedOperations(ILogger logger)
        : this(new PowerShellRunner(), logger)
    {
    }

    public IReadOnlyList<ModuleDependencyInstallResult> EnsureDependenciesInstalled(
        ModuleDependency[] dependencies,
        ModuleSkipConfiguration? skipModules,
        bool force,
        string? repository,
        RepositoryCredential? credential,
        bool prerelease)
    {
        var installer = new ModuleDependencyInstaller(_runner, _logger);
        return installer.EnsureInstalled(
            dependencies: dependencies,
            skipModules: skipModules?.IgnoreModuleName,
            force: force,
            repository: repository,
            credential: credential,
            prerelease: prerelease);
    }

    public DocumentationBuildResult BuildDocumentation(
        string moduleName,
        string stagingPath,
        string moduleManifestPath,
        DocumentationConfiguration documentation,
        BuildDocumentationConfiguration buildDocumentation,
        IModulePipelineProgressReporter progress,
        ModulePipelineStep? extractStep,
        ModulePipelineStep? writeStep,
        ModulePipelineStep? externalHelpStep)
    {
        var engine = new DocumentationEngine(_runner, _logger);
        return engine.BuildWithProgress(
            moduleName: moduleName,
            stagingPath: stagingPath,
            moduleManifestPath: moduleManifestPath,
            documentation: documentation,
            buildDocumentation: buildDocumentation,
            timeout: null,
            progress: progress,
            extractStep: extractStep,
            writeStep: writeStep,
            externalHelpStep: externalHelpStep);
    }

    public ModuleValidationReport ValidateModule(ModuleValidationSpec spec)
        => new ModuleValidationService(_logger, _runner).Run(spec);

    public void EnsureBinaryDependenciesValid(string moduleRoot, string powerShellEdition, string? modulePath, string? validationTarget, IReadOnlyDictionary<string, string[]>? optionalDependencies = null)
    {
        var result = _dependencyPreflight.Analyze(moduleRoot, powerShellEdition, modulePath, optionalDependencies);
        if (!result.HasIssues)
            return;

        throw new InvalidOperationException(
            BinaryDependencyPreflightService.BuildFailureMessage(
                result,
                modulePath,
                validationTarget));
    }

    public ModuleTestSuiteResult RunModuleTestSuite(ModuleTestSuiteSpec spec)
        => new ModuleTestSuiteService(_runner, _logger).Run(spec);

    public ModulePublishResult PublishModule(
        PublishConfiguration publish,
        ModulePipelinePlan plan,
        ModuleBuildResult buildResult,
        IReadOnlyList<ArtefactBuildResult> artefactResults,
        bool includeScriptFolders,
        Action? remotePublishAttempted,
        Action? remoteSideEffectObserved,
        Action<string, string>? finalizeRepositoryModule,
        IGitHubReleaseProgressReporter? gitHubProgress,
        Action<RepositoryPublishDiagnosticException>? uploadFailed,
        Action<string?>? galleryPayloadPrepared)
        => new ModulePublisher(_logger, _runner, client: null, gitHubPublisher: new GitHubReleasePublisher(_logger)).Publish(
            publish,
            plan,
            buildResult,
            artefactResults,
            includeScriptFolders,
            remotePublishAttempted,
            remoteSideEffectObserved,
            finalizeRepositoryModule: finalizeRepositoryModule,
            gitHubProgress: gitHubProgress,
            uploadFailed: uploadFailed,
            galleryPayloadPrepared: galleryPayloadPrepared);

    public ModulePublishVersionPreflightResult ValidateModulePublishVersion(
        PublishConfiguration publish,
        ModulePipelinePlan plan,
        bool allowExistingExactVersion)
    {
        ModulePublisher.ValidateCoordinatedGalleryPublishKey(publish, plan.ProjectRoot);
        return new ModulePublisher(_logger, _runner).ValidateVersionForPublish(
            publish,
            plan,
            allowExistingExactVersion);
    }

    public ModulePipelineActionResult RunAction(
        ModulePipelineActionConfiguration action,
        ModulePipelineActionContext context,
        string contextPath,
        string projectRoot)
    {
        if (action is null) throw new ArgumentNullException(nameof(action));
        if (context is null) throw new ArgumentNullException(nameof(context));
        if (string.IsNullOrWhiteSpace(contextPath)) throw new ArgumentException("Context path is required.", nameof(contextPath));

        var name = string.IsNullOrWhiteSpace(action.Name) ? action.At.ToString() : action.Name!.Trim();
        var workingDirectory = PathValueResolver.ResolveNullable(projectRoot, action.WorkingDirectory) ?? projectRoot;
        var timeoutSeconds = action.TimeoutSeconds.GetValueOrDefault(300);
        if (timeoutSeconds < 1) timeoutSeconds = 1;

        var environment = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        if (action.Environment is not null)
        {
            foreach (var entry in action.Environment)
            {
                if (string.IsNullOrWhiteSpace(entry.Key)) continue;
                environment[entry.Key.Trim()] = entry.Value;
            }
        }

        environment["POWERFORGE_CONTEXT"] = contextPath;
        environment["POWERFORGE_ACTION_STAGE"] = action.At.ToString();
        environment["POWERFORGE_ACTION_NAME"] = name;
        environment["POWERFORGE_MODULE_NAME"] = context.ModuleName;
        environment["POWERFORGE_PROJECT_ROOT"] = context.ProjectRoot;
        environment["POWERFORGE_STAGING_PATH"] = context.StagingPath;
        environment["POWERFORGE_MANIFEST_PATH"] = context.ManifestPath;
        environment["POWERFORGE_RESOLVED_VERSION"] = context.ResolvedVersion;

        PowerShellRunRequest request;
        var filePath = PathValueResolver.ResolveNullable(projectRoot, action.FilePath);
        var hasFile = !string.IsNullOrWhiteSpace(filePath);
        var hasInline = !string.IsNullOrWhiteSpace(action.InlineScript);
        if (hasFile && hasInline)
            throw new InvalidOperationException($"Lifecycle action '{name}' can define FilePath or InlineScript, not both.");
        if (!hasFile && !hasInline)
            throw new InvalidOperationException($"Lifecycle action '{name}' requires FilePath or InlineScript.");

        if (hasFile)
        {
            if (!File.Exists(filePath))
                throw new FileNotFoundException($"Lifecycle action script was not found: {filePath}", filePath);

            request = new PowerShellRunRequest(
                filePath!,
                Array.Empty<string>(),
                TimeSpan.FromSeconds(timeoutSeconds),
                preferPwsh: !action.PreferWindowsPowerShell,
                workingDirectory: workingDirectory,
                environmentVariables: environment);
        }
        else
        {
            request = PowerShellRunRequest.ForCommand(
                action.InlineScript!,
                TimeSpan.FromSeconds(timeoutSeconds),
                preferPwsh: !action.PreferWindowsPowerShell,
                workingDirectory: workingDirectory,
                environmentVariables: environment);
        }

        _logger.Info($"Running lifecycle action '{name}' at {action.At}.");
        var result = _runner.Run(request.WithOutputLineReceived(line =>
        {
            if (!string.IsNullOrWhiteSpace(line)) _logger.Info(line);
        }));
        // Warning preferences and prompts belong on the synchronous host thread.
        if (!string.IsNullOrWhiteSpace(result.StdErr)) _logger.Warn(result.StdErr.TrimEnd());
        return new ModulePipelineActionResult
        {
            Name = name,
            Stage = action.At,
            Succeeded = result.ExitCode == 0,
            ExitCode = result.ExitCode,
            Executable = result.Executable,
            FilePath = hasFile ? filePath : null,
            Inline = hasInline,
            WorkingDirectory = workingDirectory,
            ContextPath = contextPath,
            StdOut = result.StdOut,
            StdErr = result.StdErr
        };
    }

    public void ValidateModuleImports(
        string manifestPath,
        ImportModuleEntry[] modules,
        bool importRequired,
        bool importSelf,
        bool verbose,
        ModuleImportValidationTarget[] targets,
        Action<string>? outputLineReceived = null)
    {
        var modulesB64 = EncodeImportModules(modules);
        var args = new List<string>(6)
        {
            modulesB64,
            importRequired ? "1" : "0",
            importSelf ? "1" : "0",
            manifestPath,
            verbose ? "1" : "0",
            Convert.ToBase64String(Encoding.UTF8.GetBytes(_moduleSearchPath))
        };

        var script = EmbeddedScripts.Load("Scripts/ModulePipeline/Import-Modules.ps1");
        foreach (var target in targets ?? Array.Empty<ModuleImportValidationTarget>())
        {
            var result = RunScript(
                scriptText: script,
                args: args,
                timeout: TimeSpan.FromMinutes(5),
                preferPwsh: target.PreferPwsh,
                outputLineReceived: outputLineReceived);

            if (result.ExitCode != 0)
            {
                throw new InvalidOperationException(
                    ModuleImportFailureFormatter.BuildFailureMessage(
                        result,
                        manifestPath,
                        validationTarget: target.Label));
            }

            // Warnings printed while importing (deprecated commands, missing optional dependencies) are part of the result.
            ChildProcessOutput.WarnAboutDiagnostics(_logger, $"Import-Module ({target.Label})", result.StdOut, result.StdErr);
        }
    }

    public void ValidateSigningCertificate(SigningOptionsConfiguration signing)
    {
        var diagnostics = new List<string>();
        ResolvedModuleSigningInput signingInput;
        try
        {
            signingInput = ModuleSigningCertificateResolver.ResolveInput(signing, diagnostics.Add);
        }
        catch (InvalidOperationException error) when (diagnostics.Count > 0)
        {
            throw new InvalidOperationException($"{error.Message} {string.Join(" ", diagnostics)}", error);
        }

        // Validate with the same PowerShell runtime, certificate provider and PFX import as final signing.
        var args = CreateModuleSigningArguments(signing, signingInput);
        args.Add("1");
        var result = RunModuleSigningScript(signing, signingInput, args, TimeSpan.FromMinutes(1),
            outputLineReceived: line =>
            {
                if (ModuleSigningProgressProtocol.TryParse(line, out _, out _, out var detail))
                    diagnostics.Add(detail);
            });
        if (result.ExitCode != 0)
            throw new InvalidOperationException($"{FormatSigningFailure(result, summary: null)} {string.Join(" ", diagnostics)}".TrimEnd());

        foreach (var detail in diagnostics)
            _logger.Verbose(detail);
    }

    public ModuleSigningResult SignModuleOutput(
        string moduleName,
        string rootPath,
        string[] packageFilePaths,
        string[] includePatterns,
        string[] excludeSubstrings,
        SigningOptionsConfiguration signing,
        Action<int, int, string>? progress = null)
    {
        var signingInput = ModuleSigningCertificateResolver.ResolveInput(signing, _logger.Info);
        var warnings = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var normalizedPackageFilePaths = NormalizePackageFilePaths(packageFilePaths);
        // A caller that reports progress shows the guidance with the running signing step; log it only otherwise.
        if (progress is null) _logger.Info(ModuleSigningProgressProtocol.UserGuidance);
        progress?.Invoke(0, 0, "Starting signing host");
        var directory = Environment.GetEnvironmentVariable(ModuleBuildHostBuildRequest.SigningReceiptDirectory);
        var scope = CurrentSigning;
        var receipts = _isWindows && signingInput.Thumbprint.Length > 0 && (scope != null || !string.IsNullOrWhiteSpace(directory))
            ? new ModuleSigningReceipts(SigningRecoverySettings.Checkpoint(directory), rootPath,
                normalizedPackageFilePaths, signingInput.Thumbprint, signing, scope?.ModuleSignatures)
            : null;
        var moduleSignatures = scope?.ModuleSignatures ?? new SignedFileCache();
        receipts?.LoadPersisted(moduleSignatures);
        string? inventory = null;
        string? dependencies = null;
        var packageFileListPath = WriteTemporaryLineFile(normalizedPackageFilePaths);
        PowerShellRunResult result;
        ModuleSigningResult? summary;
        ModuleSigningResult? attemptSummary;
        try
        {
            var args = CreateModuleSigningArguments(signing, signingInput, rootPath, packageFileListPath,
                EncodeLines(includePatterns), EncodeLines(excludeSubstrings));
            args.Add("0");
            args.Add(signing.DependencyPolicy ?? "Preserve");
            args.Add(signing.AllowEmptySelection ? "1" : "0");
            args.Add(signing.MandatoryContent ? "Loaded" : signing.AllowEmptySelection ? "Supplemental" : "Package");
            if (signing.DependencyRoots.Length > 0)
            {
                dependencies = WriteTemporaryLineFile(signing.DependencyRoots);
                args.Add(dependencies);
            }
            if (receipts != null && ModuleSigningReceipts.PackageInventory(
                (scope?.PackageSignatures?.Invoke() ?? []).Append(moduleSignatures), signingInput.Thumbprint, signing) is { } bytes)
            {
                if (dependencies == null) args.Add(string.Empty);
                using var sha = System.Security.Cryptography.SHA256.Create();
                var path = packageFileListPath + ".verified";
                using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    inventory = path;
                    stream.Write(bytes, 0, bytes.Length);
                }
                args.Add(path);
                args.Add(Convert.ToBase64String(sha.ComputeHash(bytes)));
            }
            result = RunModuleSigningScript(
                signing,
                signingInput,
                args,
                CalculateSigningTimeout(normalizedPackageFilePaths.Length),
                outputLineReceived: line =>
                {
                    if (ModuleSigningProgressProtocol.TryParse(line, out var completed, out var total, out var detail))
                    {
                        progress?.Invoke(completed, total, detail);
                        if (detail.StartsWith("Preserved dependency", StringComparison.Ordinal)) warnings.Enqueue(detail);
                        else _logger.Verbose(detail);
                    }
                });
            foreach (var warning in warnings) _logger.Warn(warning);
            attemptSummary = TryExtractSigningSummary(result.StdOut, result.ExitCode == 0 ? receipts : null);
            summary = attemptSummary;
        }
        finally
        {
            if (inventory != null)
            {
                try { File.Delete(inventory); } catch (Exception ex) { _logger.Warn($"Could not remove signing receipts {inventory}: {ex.Message}"); }
            }
            if (dependencies is not null)
            {
                try { File.Delete(dependencies); } catch (Exception ex) { _logger.Warn($"Could not remove dependency inventory {dependencies}: {ex.Message}"); }
            }
            try { File.Delete(packageFileListPath); } catch (Exception ex) { _logger.Warn($"Could not remove signing inventory {packageFileListPath}: {ex.Message}"); }
        }

        if (result.ExitCode != 0 || (attemptSummary?.Failed ?? 0) > 0)
        {
            var full = FormatSigningFailure(result, attemptSummary);
            full += SigningScheduler.ProviderHint(
                new[] { full }.Concat(attemptSummary?.FailedFiles ?? Array.Empty<string>()),
                SigningScheduler.ResolveParallelism(signing.Parallelism ?? 0));
            LogSigningDiagnostics(result);

            throw new ModuleSigningException(full, summary);
        }

        summary ??= new ModuleSigningResult
        {
            Attempted = ParseSignedCount(result.StdOut),
            SignedNew = ParseSignedCount(result.StdOut)
        };

        _logger.Verbose(
            $"Authenticode signing for '{moduleName}' used '{DescribePowerShellHost(result.Executable)}'.");

        if (summary.SignedTotal > 0)
        {
            _logger.Success(
                $"Signed {summary.SignedNew} new file(s), re-signed {summary.Resigned} file(s) for '{moduleName}'. " +
                $"(Already signed: {summary.AlreadySignedOther} third-party, {summary.AlreadySignedByThisCert} by this cert)");
        }
        else
        {
            _logger.Info(
                $"No files required signing for '{moduleName}'. " +
                $"(Already signed: {summary.AlreadySignedOther} third-party, {summary.AlreadySignedByThisCert} by this cert)");
        }

        return summary;
    }

    private static List<string> CreateModuleSigningArguments(
        SigningOptionsConfiguration signing,
        ResolvedModuleSigningInput input,
        string rootPath = "",
        string packageFileListPath = "",
        string include = "",
        string exclude = "")
        => new(12)
        {
            rootPath,
            packageFileListPath,
            include,
            exclude,
            input.Thumbprint,
            string.Empty, // The three legacy PFX positions are reserved. Secrets travel via the child environment.
            string.Empty,
            string.Empty,
            signing.OverwriteSigned == true ? "1" : "0",
            Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(input.ApprovedThumbprints)),
            SigningScheduler.ResolveParallelism(signing.Parallelism ?? 0).ToString(System.Globalization.CultureInfo.InvariantCulture)
        };

    private PowerShellRunResult RunModuleSigningScript(
        SigningOptionsConfiguration signing,
        ResolvedModuleSigningInput input,
        IReadOnlyList<string> args,
        TimeSpan timeout,
        Action<string> outputLineReceived)
    {
        var useWindowsPowerShellStoreCertificate = _isWindows && input.Thumbprint.Length != 0;
        return RunScript(EmbeddedScripts.Load("Scripts/Signing/Sign-Module.ps1"), args, timeout,
            preferPwsh: !useWindowsPowerShellStoreCertificate,
            hostRequirement: useWindowsPowerShellStoreCertificate
                ? PowerShellHostRequirement.WindowsPowerShell
                : PowerShellHostRequirement.Any,
            outputLineReceived: outputLineReceived,
            environmentVariables: CreateSigningEnvironment(signing, input.PfxBase64, input.PfxPassword, useWindowsPowerShellStoreCertificate && CurrentSigning != null));
    }

    private void LogSigningDiagnostics(PowerShellRunResult result)
    {
        if (!_logger.IsVerbose) return;
        if (!string.IsNullOrWhiteSpace(result.StdOut)) _logger.Verbose(result.StdOut.Trim());
        if (!string.IsNullOrWhiteSpace(result.StdErr)) _logger.Verbose(result.StdErr.Trim());
    }

    private static string FormatSigningFailure(PowerShellRunResult result, ModuleSigningResult? summary)
    {
        var message = TryExtractSigningError(result.StdOut) ?? result.StdErr;
        var extra = summary is null ? string.Empty : $" {FormatSigningSummary(summary)}";
        return $"Signing failed using '{DescribePowerShellHost(result.Executable)}' (exit {result.ExitCode}). {message}{extra}".Trim();
    }

    private static string DescribePowerShellHost(string? executable)
        => string.IsNullOrWhiteSpace(executable) ? "unknown PowerShell host" : Path.GetFileName(executable);

    internal static TimeSpan CalculateSigningTimeout(int packageFileCount)
    {
        const int minimumTimeoutSeconds = 10 * 60;
        const int secondsPerPackageFile = 5;
        const int maximumTimeoutSeconds = 60 * 60;

        var boundedFileCount = Math.Max(0, packageFileCount);
        var scaledTimeoutSeconds = minimumTimeoutSeconds + ((long)boundedFileCount * secondsPerPackageFile);
        return TimeSpan.FromSeconds(Math.Min(scaledTimeoutSeconds, maximumTimeoutSeconds));
    }

    private static string[] NormalizePackageFilePaths(IEnumerable<string> paths)
        => (paths ?? Array.Empty<string>())
            .Where(static path => !string.IsNullOrWhiteSpace(path))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

    private static string WriteTemporaryLineFile(IEnumerable<string> lines)
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "PowerForge", "modulepipeline");
        Directory.CreateDirectory(tempDir);
        var path = Path.Combine(tempDir, $"modulepackage_{Guid.NewGuid():N}.txt");
        File.WriteAllLines(
            path,
            lines ?? Array.Empty<string>(),
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        return path;
    }

    private static string EncodeImportModules(IEnumerable<ImportModuleEntry> modules)
    {
        var list = modules?.Where(static module => module is not null && !string.IsNullOrWhiteSpace(module.Name)).ToArray()
            ?? Array.Empty<ImportModuleEntry>();
        if (list.Length == 0)
            return string.Empty;

        var json = JsonSerializer.Serialize(list);
        return Convert.ToBase64String(Encoding.UTF8.GetBytes(json));
    }

    private PowerShellRunResult RunScript(
        string scriptText,
        IReadOnlyList<string> args,
        TimeSpan timeout,
        bool preferPwsh,
        PowerShellHostRequirement hostRequirement = PowerShellHostRequirement.Any,
        Action<string>? outputLineReceived = null,
        IReadOnlyDictionary<string, string?>? environmentVariables = null)
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "PowerForge", "modulepipeline");
        Directory.CreateDirectory(tempDir);
        var scriptPath = Path.Combine(tempDir, $"modulepipeline_{Guid.NewGuid():N}.ps1");
        File.WriteAllText(scriptPath, scriptText, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        try
        {
            var request = hostRequirement == PowerShellHostRequirement.Any
                ? new PowerShellRunRequest(scriptPath, args, timeout, preferPwsh, environmentVariables: environmentVariables)
                : new PowerShellRunRequest(scriptPath, args, timeout, preferPwsh, hostRequirement, environmentVariables: environmentVariables);
            return _runner.Run(request.WithOutputLineReceived(outputLineReceived));
        }
        finally
        {
            try { File.Delete(scriptPath); } catch { /* best effort */ }
        }
    }

    private static string EncodeLines(IEnumerable<string> lines)
    {
        var joined = string.Join("\n", lines ?? Array.Empty<string>());
        return Convert.ToBase64String(Encoding.UTF8.GetBytes(joined));
    }

    private static IEnumerable<string> SplitLines(string? text)
        => (text ?? string.Empty).Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);

    private static string Decode(string? b64)
    {
        if (string.IsNullOrWhiteSpace(b64)) return string.Empty;
        try { return Encoding.UTF8.GetString(Convert.FromBase64String(b64)); }
        catch { return string.Empty; }
    }

    private static int ParseSignedCount(string stdout)
    {
        foreach (var line in SplitLines(stdout))
        {
            if (!line.StartsWith("PFSIGN::COUNT::", StringComparison.Ordinal)) continue;
            var value = line.Substring("PFSIGN::COUNT::".Length);
            if (int.TryParse(value, out var number)) return number;
        }

        return 0;
    }

    private static string? TryExtractSigningError(string stdout)
    {
        foreach (var line in SplitLines(stdout))
        {
            if (!line.StartsWith("PFSIGN::ERROR::", StringComparison.Ordinal)) continue;
            var b64 = line.Substring("PFSIGN::ERROR::".Length);
            var decoded = Decode(b64);
            return string.IsNullOrWhiteSpace(decoded) ? null : decoded;
        }

        return null;
    }

    private static ModuleSigningResult? TryExtractSigningSummary(string stdout, ModuleSigningReceipts? receipts)
    {
        foreach (var line in SplitLines(stdout))
        {
            if (!line.StartsWith("PFSIGN::SUMMARY::", StringComparison.Ordinal)) continue;
            var b64 = line.Substring("PFSIGN::SUMMARY::".Length);
            var decoded = Decode(b64);
            if (string.IsNullOrWhiteSpace(decoded)) return null;

            try
            {
                var result = JsonSerializer.Deserialize<ModuleSigningResult>(
                    decoded,
                    new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                if (receipts != null && result?.Success == true)
                {
                    using var document = JsonDocument.Parse(decoded);
                    if (document.RootElement.TryGetProperty("binaryReceipts", out var entries))
                        receipts.Save(result, entries);
                }
                return result;
            }
            catch (JsonException) when (receipts == null)
            {
                return null;
            }
        }

        return null;
    }

    private static string FormatSigningSummary(ModuleSigningResult summary)
    {
        var breakdown = summary.NotAttempted > 0
            ? $" ({summary.SigningFailures} signing errors, {summary.PrecheckFailure} precheck errors, {summary.NotAttempted} not attempted)"
            : string.Empty;
        var details = summary.FailedFiles is { Length: > 0 }
            ? $" Failed files: {string.Join(" | ", summary.FailedFiles.Take(5))}."
            : string.Empty;
        return $"matched {summary.TotalAfterExclude}, signed {summary.SignedNew} new, re-signed {summary.Resigned}, " +
               $"already signed {summary.AlreadySignedOther} third-party/{summary.AlreadySignedByThisCert} by this cert, failed {summary.Failed}{breakdown}.{details}";
    }
}
