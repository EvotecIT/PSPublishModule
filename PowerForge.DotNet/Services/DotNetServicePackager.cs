using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace PowerForge;

/// <summary>
/// Generates Windows service packages (install, uninstall and run-once scripts, metadata and config bootstrap files)
/// for publish outputs and runs the configured service lifecycle (stop, delete, install, recovery, start, verify and
/// health checks) through <c>sc.exe</c>, applying the runner's failure policies.
/// </summary>
internal sealed partial class DotNetServicePackager
{
    /// <summary>Name of the metadata file written next to the service executable.</summary>
    internal const string MetadataFileName = "ServicePackage.json";

    /// <summary>
    /// Name of the file <c>Install-Service.ps1</c> writes after an install, recording what that install shipped.
    /// It is runtime state and never part of the package.
    /// </summary>
    internal const string InstalledStateFileName = "ServicePackage.Installed.json";

    internal static bool IsInstalledStateFile(string path) =>
        string.Equals(Path.GetFileName(path), InstalledStateFileName, StringComparison.OrdinalIgnoreCase);

    private readonly ILogger _logger;
    private readonly Action<DotNetPublishPolicyMode, string> _handlePolicy;

    /// <param name="logger">Logger for service package and lifecycle progress.</param>
    /// <param name="handlePolicy">The runner's failure policy handler.</param>
    internal DotNetServicePackager(ILogger logger, Action<DotNetPublishPolicyMode, string> handlePolicy)
    {
        _logger = logger;
        _handlePolicy = handlePolicy;
    }

    internal DotNetPublishServicePackageResult TryCreateServicePackage(
        string outputDir,
        string targetName,
        string rid,
        DotNetPublishServicePackageOptions service,
        string? stagedPayloadDir = null)
    {
        if (string.IsNullOrWhiteSpace(outputDir))
            throw new ArgumentException("Output directory must not be empty.", nameof(outputDir));
        if (service is null)
            throw new ArgumentNullException(nameof(service));

        var serviceName = string.IsNullOrWhiteSpace(service.ServiceName)
            ? targetName
            : service.ServiceName!.Trim();
        if (string.IsNullOrWhiteSpace(serviceName))
            throw new InvalidOperationException("Service package requires a non-empty service name.");

        var displayName = string.IsNullOrWhiteSpace(service.DisplayName)
            ? serviceName
            : service.DisplayName!.Trim();
        var description = string.IsNullOrWhiteSpace(service.Description)
            ? $"{serviceName} service"
            : service.Description!.Trim();
        var arguments = string.IsNullOrWhiteSpace(service.Arguments)
            ? null
            : service.Arguments!.Trim();

        var executablePath = ResolveServiceExecutablePath(outputDir, rid, service);
        DotNetPublishPaths.EnsurePathWithinRoot(outputDir, executablePath, "Service executable path");
        var executableRelativePath = DotNetPublishPaths.GetRelativePath(outputDir, executablePath)
            .Replace('/', '\\');

        var generateInstall = service.GenerateInstallScript || service.GenerateRunOnceScript || service.Deployment is not null;
        var installPath = generateInstall ? Path.Combine(outputDir, "Install-Service.ps1") : null;
        var uninstallPath = service.GenerateUninstallScript ? Path.Combine(outputDir, "Uninstall-Service.ps1") : null;
        var runOncePath = service.GenerateRunOnceScript ? Path.Combine(outputDir, "Run-Once.ps1") : null;
        var deployPath = service.Deployment is null ? null : Path.Combine(outputDir, "Deploy-Service.ps1");
        var metadataPath = Path.Combine(outputDir, MetadataFileName);

        if (!string.IsNullOrWhiteSpace(installPath))
            File.WriteAllText(
                installPath!,
                BuildInstallServiceScript(serviceName, displayName, description, executableRelativePath, arguments, service.Recovery, service.DelayedAutoStart),
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        if (!string.IsNullOrWhiteSpace(uninstallPath))
            File.WriteAllText(
                uninstallPath!,
                BuildUninstallServiceScript(serviceName),
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        if (!string.IsNullOrWhiteSpace(runOncePath))
            File.WriteAllText(
                runOncePath!,
                BuildRunOnceServiceScript(),
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        if (!string.IsNullOrWhiteSpace(deployPath))
            File.WriteAllText(
                deployPath!,
                BuildDeployServiceScript(serviceName),
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

        var (bootstrapFiles, retainedBootstrapPaths) = ApplyConfigBootstrapRules(outputDir, service.ConfigBootstrap);

        var package = new DotNetPublishServicePackageResult
        {
            ServiceName = serviceName,
            DisplayName = displayName,
            Description = description,
            ExecutablePath = executableRelativePath,
            Arguments = arguments,
            InstallScriptPath = installPath,
            UninstallScriptPath = uninstallPath,
            RunOnceScriptPath = runOncePath,
            DeployScriptPath = deployPath,
            MetadataPath = metadataPath,
            Recovery = service.Recovery is null
                ? null
                : new DotNetPublishServiceRecoveryOptions
                {
                    Enabled = service.Recovery.Enabled,
                    ResetPeriodSeconds = service.Recovery.ResetPeriodSeconds,
                    RestartDelaySeconds = service.Recovery.RestartDelaySeconds,
                    RestartDelaySequenceSeconds = service.Recovery.RestartDelaySequenceSeconds?.ToArray() ?? Array.Empty<int>(),
                    ApplyToNonCrashFailures = service.Recovery.ApplyToNonCrashFailures,
                    OnFailure = service.Recovery.OnFailure
                },
            ConfigBootstrapFiles = bootstrapFiles,
            ConfigBootstrapRetainedFiles = retainedBootstrapPaths
                .Select(path => DotNetPublishPaths.GetRelativePath(outputDir, path).Replace('/', '\\'))
                .Except(bootstrapFiles, StringComparer.OrdinalIgnoreCase)
                .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
                .ToArray(),
            FileCleanup = CloneFileCleanup(service.FileCleanup),
            DelayedAutoStart = service.DelayedAutoStart,
            Deployment = ResolveDeployment(outputDir, serviceName, service.Deployment)
        };
        package.Files = ListPackageFiles(outputDir, stagedPayloadDir is null
            ? null
            : DotNetPublishPipelineRunner.CaptureStagedPublishChecksumFiles(stagedPayloadDir, outputDir, package)
                .Concat(retainedBootstrapPaths));

        // The file travels with the package, so it names the scripts beside it instead of the folders of this computer.
        var metadata = JsonSerializer.SerializeToNode(package, PowerForgeJson.Report)!.AsObject();
        foreach (var name in new[] { nameof(package.InstallScriptPath), nameof(package.UninstallScriptPath), nameof(package.RunOnceScriptPath), nameof(package.DeployScriptPath), nameof(package.MetadataPath) })
        {
            if (metadata[name] is { } path)
                metadata[name] = Path.GetFileName(path.GetValue<string>());
        }
        File.WriteAllText(metadataPath, metadata.ToJsonString(PowerForgeJson.Report), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

        _logger.Info($"Generated service package metadata for '{targetName}' ({rid}) -> {metadataPath}");
        if (!string.IsNullOrWhiteSpace(installPath))
            _logger.Info($"Generated service install script -> {installPath}");
        if (!string.IsNullOrWhiteSpace(uninstallPath))
            _logger.Info($"Generated service uninstall script -> {uninstallPath}");
        if (!string.IsNullOrWhiteSpace(runOncePath))
            _logger.Info($"Generated service run-once script -> {runOncePath}");
        if (!string.IsNullOrWhiteSpace(deployPath))
            _logger.Info($"Generated service deploy script -> {deployPath}");
        if (bootstrapFiles.Length > 0)
            _logger.Info($"Applied {bootstrapFiles.Length} config bootstrap file(s) for '{targetName}' ({rid}).");

        return package;
    }

    /// <summary>
    /// Lists the files under a service folder as sorted paths relative to it, with backslash separators.
    /// The metadata file is included; installed-state files are not.
    /// </summary>
    internal static string[] ListPackageFiles(string serviceRoot, IEnumerable<string>? payloadPaths = null)
    {
        var root = Path.GetFullPath(serviceRoot);
        var files = (payloadPaths ?? Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
            .Where(path => !IsInstalledStateFile(path))
            .Select(path => DotNetPublishPaths.GetRelativePath(root, path).Replace('/', '\\'))
            .ToList();
        if (!files.Contains(MetadataFileName, StringComparer.OrdinalIgnoreCase))
            files.Add(MetadataFileName);

        return files
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    /// <summary>
    /// Rewrites the <c>Files</c> list of an existing <c>ServicePackage.json</c> to match the folder it sits in.
    /// Call after the package contents are finalized, before any archive inventory hashes the metadata.
    /// </summary>
    /// <returns>The refreshed paths, or <c>null</c> when the folder has no service metadata.</returns>
    internal static string[]? RefreshPackageFileList(string serviceRoot, IEnumerable<string>? payloadPaths = null)
    {
        var metadataPath = Path.Combine(serviceRoot, MetadataFileName);
        if (!File.Exists(metadataPath))
            return null;

        var metadata = JsonNode.Parse(File.ReadAllText(metadataPath)) as JsonObject
            ?? throw new InvalidOperationException($"Service package metadata is not a JSON object: {metadataPath}");
        var files = ListPackageFiles(serviceRoot, payloadPaths);
        var fileArray = new JsonArray();
        foreach (var file in files)
            fileArray.Add(file);
        metadata["Files"] = fileArray;

        File.WriteAllText(
            metadataPath,
            metadata.ToJsonString(new JsonSerializerOptions { WriteIndented = true }),
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        return files;
    }

    private static DotNetPublishServiceFileCleanupOptions? CloneFileCleanup(DotNetPublishServiceFileCleanupOptions? cleanup)
    {
        if (cleanup is null) return null;
        return new DotNetPublishServiceFileCleanupOptions
        {
            Enabled = cleanup.Enabled,
            BackupPath = string.IsNullOrWhiteSpace(cleanup.BackupPath) ? @"..\Backup" : cleanup.BackupPath!.Trim(),
            ProtectedPaths = cleanup.ProtectedPaths?.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p.Trim()).ToArray()
                ?? Array.Empty<string>(),
            LegacyFiles = cleanup.LegacyFiles?.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p.Trim()).ToArray()
                ?? Array.Empty<string>()
        };
    }

    private static DotNetPublishServiceDeploymentOptions? ResolveDeployment(
        string outputDir, string serviceName, DotNetPublishServiceDeploymentOptions? deployment)
    {
        if (deployment is null) return null;
        foreach (var path in deployment.ProtectedFolder?.WritablePaths ?? Array.Empty<string>())
            DotNetPublishPaths.EnsurePathWithinRoot(outputDir, DotNetPublishPaths.ResolvePath(outputDir, path), $"Writable service folder '{path}'");

        return new DotNetPublishServiceDeploymentOptions
        {
            InstallPath = string.IsNullOrWhiteSpace(deployment.InstallPath) ? $@"%ProgramFiles%\{serviceName}" : deployment.InstallPath,
            ProtectedFolder = deployment.ProtectedFolder
        };
    }

    private (string[] Applied, List<string> RetainedPaths) ApplyConfigBootstrapRules(
        string outputDir, DotNetPublishConfigBootstrapRule[]? rules)
    {
        var applied = new List<string>();
        var retained = new List<string>();
        foreach (var rule in rules ?? Array.Empty<DotNetPublishConfigBootstrapRule>())
        {
            if (rule is null) continue;

            var sourceRel = (rule.SourcePath ?? string.Empty).Trim();
            var destinationRel = (rule.DestinationPath ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(sourceRel) || string.IsNullOrWhiteSpace(destinationRel))
                continue;

            var source = DotNetPublishPaths.ResolvePath(outputDir, sourceRel);
            var destination = DotNetPublishPaths.ResolvePath(outputDir, destinationRel);

            DotNetPublishPaths.EnsurePathWithinRoot(outputDir, source, $"Config bootstrap source '{sourceRel}'");
            DotNetPublishPaths.EnsurePathWithinRoot(outputDir, destination, $"Config bootstrap destination '{destinationRel}'");

            if (!File.Exists(source))
            {
                _handlePolicy(
                    rule.OnMissingSource,
                    $"Config bootstrap source file not found: {source}.");
                if (File.Exists(destination))
                    retained.Add(destination);
                continue;
            }

            if (File.Exists(destination) && !rule.Overwrite)
            {
                retained.Add(destination);
                _logger.Info($"Config bootstrap skipped existing file: {destination}");
                continue;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Copy(source, destination, overwrite: rule.Overwrite);

            var relative = DotNetPublishPaths.GetRelativePath(outputDir, destination).Replace('/', '\\');
            applied.Add(relative);
            _logger.Info($"Config bootstrap applied: {sourceRel} -> {relative}");
        }

        var appliedFiles = applied
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        return (appliedFiles, retained);
    }

    private static string ResolveServiceExecutablePath(string outputDir, string rid, DotNetPublishServicePackageOptions service)
    {
        if (!string.IsNullOrWhiteSpace(service.ExecutablePath))
        {
            var resolved = DotNetPublishPaths.ResolvePath(outputDir, service.ExecutablePath!);
            if (!File.Exists(resolved))
                throw new FileNotFoundException(
                    $"Service executable path not found: {resolved}. " +
                    "Set Publish.Service.ExecutablePath to a valid file in the output folder.",
                    resolved);
            return resolved;
        }

        var detected = DotNetPublishPipelineRunner.FindMainExecutable(outputDir, rid);
        if (string.IsNullOrWhiteSpace(detected) || !File.Exists(detected))
        {
            throw new FileNotFoundException(
                $"Failed to auto-detect service executable in output: {outputDir}. " +
                "Set Publish.Service.ExecutablePath explicitly.");
        }

        return detected!;
    }

    internal static string BuildInstallServiceScript(
        string serviceName,
        string displayName,
        string description,
        string executableRelativePath,
        string? arguments,
        DotNetPublishServiceRecoveryOptions? recovery,
        bool delayedAutoStart = false)
    {
        var recoveryConfigured = recovery is not null;
        var recoveryEnabled = recovery?.Enabled == true;
        var recoveryResetPeriodSeconds = recovery is null || recovery.ResetPeriodSeconds <= 0
            ? 86400
            : recovery.ResetPeriodSeconds;
        int[] recoveryRestartDelayMilliseconds = ResolveRecoveryRestartDelaySeconds(recovery)
            .Select(static delay => checked(delay * 1000))
            .ToArray();
        var tokens = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["ServiceName"] = EscapePowerShellSingleQuoted(serviceName),
            ["DisplayName"] = EscapePowerShellSingleQuoted(displayName),
            ["Description"] = EscapePowerShellSingleQuoted(description),
            ["ExecutableRelativePath"] = EscapePowerShellSingleQuoted(executableRelativePath),
            ["Arguments"] = EscapePowerShellSingleQuoted(arguments ?? string.Empty),
            ["ServiceFunctions"] = LoadServiceFunctions(),
            ["DelayedAutoStart"] = delayedAutoStart ? "$true" : "$false",
            ["RecoveryConfigured"] = recoveryConfigured ? "$true" : "$false",
            ["RecoveryEnabled"] = recoveryEnabled ? "$true" : "$false",
            ["RecoveryResetPeriodSeconds"] = recoveryResetPeriodSeconds.ToString(CultureInfo.InvariantCulture),
            ["RecoveryRestartDelayMilliseconds"] = string.Join(", ", recoveryRestartDelayMilliseconds.Select(static delay => delay.ToString(CultureInfo.InvariantCulture))),
            ["RecoveryApplyToNonCrashFailures"] = recovery?.ApplyToNonCrashFailures == false ? "$false" : "$true",
            ["RecoveryFailureMode"] = (recovery?.OnFailure ?? DotNetPublishPolicyMode.Warn).ToString()
        };

        return RenderServiceTemplate(
            "Install-Service.ps1",
            EmbeddedScripts.Load("Scripts/DotNetPublish/Install-Service.Template.ps1"),
            tokens);
    }

    private static int[] ResolveRecoveryRestartDelaySeconds(DotNetPublishServiceRecoveryOptions? recovery) {
        int[] configured = recovery?.RestartDelaySequenceSeconds?
            .Where(static delay => delay > 0)
            .ToArray() ?? Array.Empty<int>();
        if (configured.Length > 0) {
            return configured;
        }

        int fallback = recovery is null || recovery.RestartDelaySeconds <= 0 ? 60 : recovery.RestartDelaySeconds;
        return [fallback, fallback, fallback];
    }

    private static string LoadServiceFunctions()
        => EmbeddedScripts.Load("Scripts/DotNetPublish/Service.Functions.ps1").Trim();

    private static string BuildDeployServiceScript(string serviceName)
    {
        var tokens = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["ServiceName"] = EscapePowerShellSingleQuoted(serviceName),
            ["ServiceFunctions"] = LoadServiceFunctions()
        };

        return RenderServiceTemplate(
            "Deploy-Service.ps1",
            EmbeddedScripts.Load("Scripts/DotNetPublish/Deploy-Service.Template.ps1"),
            tokens);
    }

    private static string BuildUninstallServiceScript(string serviceName)
    {
        var tokens = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["ServiceName"] = EscapePowerShellSingleQuoted(serviceName)
        };

        return RenderServiceTemplate(
            "Uninstall-Service.ps1",
            EmbeddedScripts.Load("Scripts/DotNetPublish/Uninstall-Service.Template.ps1"),
            tokens);
    }

    private static string BuildRunOnceServiceScript()
    {
        return RenderServiceTemplate(
            "Run-Once.ps1",
            EmbeddedScripts.Load("Scripts/DotNetPublish/Run-Once.Template.ps1"),
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase));
    }

    internal static string RenderServiceTemplate(
        string templateName,
        string template,
        IReadOnlyDictionary<string, string> tokens)
    {
        return ScriptTemplateRenderer.Render(templateName, template, tokens);
    }

    private static string EscapePowerShellSingleQuoted(string value)
    {
        return (value ?? string.Empty).Replace("'", "''");
    }
}
