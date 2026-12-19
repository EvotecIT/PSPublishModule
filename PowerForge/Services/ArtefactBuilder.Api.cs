using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace PowerForge;

public sealed partial class ArtefactBuilder
{
    /// <summary>
    /// Builds a single artefact while preserving the original binary-compatible API contract.
    /// </summary>
    /// <param name="segment">Artefact configuration segment.</param>
    /// <param name="projectRoot">Project root used for resolving relative paths.</param>
    /// <param name="stagingPath">Path to the built module staging folder.</param>
    /// <param name="moduleName">Module name.</param>
    /// <param name="moduleVersion">Resolved module version (without prerelease).</param>
    /// <param name="preRelease">Optional prerelease tag.</param>
    /// <param name="requiredModules">Required modules from configuration.</param>
    /// <param name="information">Optional include/exclude configuration for packaging.</param>
    /// <param name="delivery">Optional delivery configuration.</param>
    /// <param name="includeScriptFolders">When false, skips packaging script-only folders.</param>
    public ArtefactBuildResult Build(
        ConfigurationArtefactSegment segment,
        string projectRoot,
        string stagingPath,
        string moduleName,
        string moduleVersion,
        string? preRelease,
        IReadOnlyList<RequiredModuleReference> requiredModules,
        InformationConfiguration? information = null,
        DeliveryOptionsConfiguration? delivery = null,
        bool includeScriptFolders = true)
        => BuildWithFinalizer(
            segment,
            projectRoot,
            stagingPath,
            moduleName,
            moduleVersion,
            preRelease,
            requiredModules,
            finalizePackedArtefact: null,
            information: information,
            delivery: delivery,
            includeScriptFolders: includeScriptFolders);

    /// <summary>
    /// Builds a single artefact described by <paramref name="segment"/> using the built module from <paramref name="stagingPath"/>.
    /// </summary>
    /// <param name="segment">Artefact configuration segment.</param>
    /// <param name="projectRoot">Project root used for resolving relative paths.</param>
    /// <param name="stagingPath">Path to the built module staging folder.</param>
    /// <param name="moduleName">Module name.</param>
    /// <param name="moduleVersion">Resolved module version (without prerelease).</param>
    /// <param name="preRelease">Optional prerelease tag.</param>
    /// <param name="requiredModules">Required modules from configuration (used when AddRequiredModules is enabled).</param>
    /// <param name="information">Optional include/exclude configuration for packaging.</param>
    /// <param name="delivery">Optional delivery configuration used to auto-include bundled internals.</param>
    /// <param name="includeScriptFolders">When false, skips packaging script-only folders (Public/Private/Classes/Enums).</param>
    /// <param name="finalizePackedArtefact">Optional finalizer invoked after the complete module or script layout is assembled and before delivery. Returned files are recorded as release evidence and remain owned by the callback.</param>
    public ArtefactBuildResult BuildWithFinalizer(
        ConfigurationArtefactSegment segment,
        string projectRoot,
        string stagingPath,
        string moduleName,
        string moduleVersion,
        string? preRelease,
        IReadOnlyList<RequiredModuleReference> requiredModules,
        Func<PackedArtefactFinalizationContext, IReadOnlyList<string>?>? finalizePackedArtefact,
        InformationConfiguration? information = null,
        DeliveryOptionsConfiguration? delivery = null,
        bool includeScriptFolders = true)
        => BuildWithFinalizer(
            segment,
            projectRoot,
            stagingPath,
            moduleName,
            moduleVersion,
            preRelease,
            requiredModules,
            finalizePackedArtefact,
            information,
            delivery,
            includeScriptFolders,
            finalizedPayloadFiles: null);

    /// <summary>
    /// Builds an artefact using an exact authoritative module payload.
    /// </summary>
    public ArtefactBuildResult BuildWithFinalizer(
        ConfigurationArtefactSegment segment,
        string projectRoot,
        string stagingPath,
        string moduleName,
        string moduleVersion,
        string? preRelease,
        IReadOnlyList<RequiredModuleReference> requiredModules,
        Func<PackedArtefactFinalizationContext, IReadOnlyList<string>?>? finalizePackedArtefact,
        InformationConfiguration? information,
        DeliveryOptionsConfiguration? delivery,
        bool includeScriptFolders,
        IReadOnlyList<string>? finalizedPayloadFiles = null)
    {
        if (segment is null) throw new ArgumentNullException(nameof(segment));
        if (string.IsNullOrWhiteSpace(projectRoot)) throw new ArgumentException("ProjectRoot is required.", nameof(projectRoot));
        if (string.IsNullOrWhiteSpace(stagingPath)) throw new ArgumentException("StagingPath is required.", nameof(stagingPath));
        if (string.IsNullOrWhiteSpace(moduleName)) throw new ArgumentException("ModuleName is required.", nameof(moduleName));
        if (string.IsNullOrWhiteSpace(moduleVersion)) throw new ArgumentException("ModuleVersion is required.", nameof(moduleVersion));

        var cfg = segment.Configuration ?? new ArtefactConfiguration();
        if (cfg.Enabled != true)
            throw new InvalidOperationException($"Artefact '{segment.ArtefactType}' is not enabled.");

        // Resolve and validate configured package inputs before any artefact builder can clear
        // an existing destination. Individual builders resolve the same selection again when
        // constructing their copy plan.
        _ = ResolveModulePackageSourceFiles(
            stagingPath,
            information,
            delivery,
            includeScriptFolders,
            finalizedPayloadFiles,
            includeManifestLoadedFiles: segment.ArtefactType is not (ArtefactType.Script or ArtefactType.ScriptPacked));

        var root = ResolveOutputRoot(cfg.Path, projectRoot, moduleName, moduleVersion, preRelease, segment.ArtefactType);
        if (finalizePackedArtefact is { } callback)
        {
            finalizePackedArtefact = context =>
            {
                context.OutputPath = context.ArtefactType is ArtefactType.Packed or ArtefactType.ScriptPacked
                    ? Path.Combine(root, Path.GetFileName(context.PendingOutputPath)) : root;
                return callback(context);
            };
        }

        ValidateDeliveryLayout(segment.ArtefactType, cfg, root, stagingPath, moduleName,
            moduleVersion, preRelease, requiredModules, information, delivery, includeScriptFolders, finalizedPayloadFiles);

        ValidateExtraCopyMappings(cfg, segment.ArtefactType, projectRoot, root,
            stagingPath, moduleName, moduleVersion, preRelease, requiredModules,
            information, delivery, includeScriptFolders, finalizedPayloadFiles);

        using var preparedDependencies = PrepareMappingDependencies(cfg, segment.ArtefactType, root, requiredModules);
        if (preparedDependencies is not null)
            ValidateExtraCopyMappings(cfg, segment.ArtefactType, projectRoot, root,
                stagingPath, moduleName, moduleVersion, preRelease, requiredModules,
                information, delivery, includeScriptFolders, finalizedPayloadFiles, preparedDependencies.Modules);

        if (segment.ArtefactType is ArtefactType.Unpacked or ArtefactType.Script && CanStageLayout(cfg))
        {
            string required = ResolveRequiredModulesRootForUnpacked(cfg, root, projectRoot, moduleName, moduleVersion, preRelease);
            string modules = ResolveModulesRootForUnpacked(cfg, root, required, projectRoot, moduleName, moduleVersion, preRelease);
            ValidateScriptBuildRootsDoNotOverlapStaging(stagingPath, root, projectRoot, modules,
                cfg.RequiredModules.Enabled == true ? required : null, null, rejectOutputRootContainingProject: true);
            if (segment.ArtefactType == ArtefactType.Script)
                ValidateScriptPackageDestinationsDoNotTraverseReparsePoints(modules, stagingPath,
                    information, delivery, includeScriptFolders, finalizedPayloadFiles);
            return BuildAndPromote(root, BuildLayout);
        }
        return BuildLayout(root);

        ArtefactBuildResult BuildLayout(string root) => segment.ArtefactType switch
        {
            ArtefactType.Unpacked => BuildUnpacked(cfg, root, projectRoot, stagingPath, moduleName, moduleVersion, preRelease, requiredModules, information, delivery, includeScriptFolders, finalizePackedArtefact, finalizedPayloadFiles, preparedDependencies?.Modules),
            ArtefactType.Packed => BuildPacked(cfg, root, projectRoot, stagingPath, moduleName, moduleVersion, preRelease, requiredModules, information, delivery, includeScriptFolders, finalizePackedArtefact, finalizedPayloadFiles, preparedDependencies?.Modules),
            ArtefactType.Script => BuildScript(cfg, root, projectRoot, stagingPath, moduleName, moduleVersion, preRelease, requiredModules, information, delivery, includeScriptFolders, finalizePackedArtefact, finalizedPayloadFiles),
            ArtefactType.ScriptPacked => BuildScriptPacked(cfg, root, projectRoot, stagingPath, moduleName, moduleVersion, preRelease, requiredModules, information, delivery, includeScriptFolders, finalizePackedArtefact, finalizedPayloadFiles),
            _ => throw new NotSupportedException($"Artefact type '{segment.ArtefactType}' is not supported.")
        };
    }

    internal static void CopyModulePackageForInstall(
        string stagingRoot,
        string destinationModuleRoot,
        InformationConfiguration? information,
        DeliveryOptionsConfiguration? delivery,
        bool includeScriptFolders = true,
        IReadOnlyList<string>? finalizedPayloadFiles = null)
    {
        var include = ResolvePackagingInformation(information, delivery, includeScriptFolders);
        CopyModulePackage(stagingRoot, destinationModuleRoot, include, finalizedPayloadFiles);
    }

    private ArtefactBuildResult BuildUnpacked(
        ArtefactConfiguration cfg,
        string outputRoot,
        string projectRoot,
        string stagingPath,
        string moduleName,
        string moduleVersion,
        string? preRelease,
        IReadOnlyList<RequiredModuleReference> requiredModules,
        InformationConfiguration? information,
        DeliveryOptionsConfiguration? delivery,
        bool includeScriptFolders,
        Func<PackedArtefactFinalizationContext, IReadOnlyList<string>?>? finalizeArtefact,
        IReadOnlyList<string>? finalizedPayloadFiles,
        IReadOnlyList<ArtefactModuleEntry>? preparedDependencies)
    {
        var include = ResolvePackagingInformation(information, delivery, includeScriptFolders);

        var requiredRoot = ResolveRequiredModulesRootForUnpacked(cfg, outputRoot, projectRoot, moduleName, moduleVersion, preRelease);
        var modulesRoot = ResolveModulesRootForUnpacked(cfg, outputRoot, requiredRoot, projectRoot, moduleName, moduleVersion, preRelease);
        var deliveryCopyPlan = ResolveDeliveryCopyPlan(cfg, stagingPath, outputRoot, information, delivery,
            includeScriptFolders, finalizedPayloadFiles, ResolveDeliveryLayoutPathComparison(ArtefactType.Unpacked, cfg, outputRoot));

        if (cfg.DoNotClear == true && deliveryCopyPlan.Count > 0)
        {
            var files = deliveryCopyPlan.Select(entry => entry.DestinationPath).ToArray();
            ValidateExistingCopyDestinationKinds(cfg, ArtefactType.Unpacked, outputRoot, Array.Empty<string>(), files,
                files.Select(path => Path.GetDirectoryName(path)!));
        }
        if (cfg.DoNotClear != true)
            ClearDirectorySafe(outputRoot);
        Directory.CreateDirectory(outputRoot);

        var copied = new List<ArtefactCopyEntry>();
        var modules = new List<ArtefactModuleEntry>();

        var mainModuleDest = Path.Combine(modulesRoot, moduleName);
        _logger.Info($"Creating unpacked artefact at '{outputRoot}'");
        CopyModulePackage(stagingPath, mainModuleDest, include, finalizedPayloadFiles);
        modules.Add(new ArtefactModuleEntry(moduleName, isMainModule: true, version: moduleVersion, path: mainModuleDest));

        AddRequiredModules(cfg, requiredRoot, requiredModules, modules, preparedDependencies);

        CopyDeliveryFiles(deliveryCopyPlan, copied);
        CopyExtraMappings(
            cfg,
            projectRoot,
            outputRoot,
            moduleName,
            moduleVersion,
            preRelease,
            copied);

        var evidencePaths = Array.Empty<string>();
        if (finalizeArtefact is not null)
        {
            string manifestPath = Path.Combine(mainModuleDest, moduleName + ".psd1");
            string[] ownedFiles = ResolveUnpackedFinalizationFiles(modules, copied);
            var context = new PackedArtefactFinalizationContext(ArtefactType.Unpacked,
                outputRoot, mainModuleDest, manifestPath,
                ResolvePackedEntryPointPath(mainModuleDest, manifestPath), outputRoot,
                moduleName, ModulePathTokenFormatter.FormatVersionWithPreRelease(moduleVersion, preRelease))
            {
                FinalizationFilePaths = ownedFiles,
                FinalizationRoots = modules.Select(module => Path.GetFullPath(module.Path))
                    .Concat(copied.Select(entry => Path.GetFullPath(entry.IsDirectory ? entry.Destination : Path.GetDirectoryName(entry.Destination)!)))
                    .Distinct(PathComparison.FileSystemAware).ToArray(),
                PromotedDeliveryFilePaths = deliveryCopyPlan.Select(entry => entry.DestinationPath).ToArray()
            };
            context.DependencyRoots = modules.Where(m => !m.IsMainModule).Select(m => Path.GetFullPath(m.Path)).ToArray();
            evidencePaths = FinalizeArtefactLayout(finalizeArtefact, context);
        }

        return new ArtefactBuildResult(ArtefactType.Unpacked, cfg.ID, outputRoot, modules.ToArray(), copied.ToArray(), evidencePaths);
    }

    private ArtefactBuildResult BuildPacked(
        ArtefactConfiguration cfg,
        string outputRoot,
        string projectRoot,
        string stagingPath,
        string moduleName,
        string moduleVersion,
        string? preRelease,
        IReadOnlyList<RequiredModuleReference> requiredModules,
        InformationConfiguration? information,
        DeliveryOptionsConfiguration? delivery,
        bool includeScriptFolders,
        Func<PackedArtefactFinalizationContext, IReadOnlyList<string>?>? finalizePackedArtefact,
        IReadOnlyList<string>? finalizedPayloadFiles,
        IReadOnlyList<ArtefactModuleEntry>? preparedDependencies)
    {
        var artefactName = ResolveArtefactFileName(cfg, moduleName, moduleVersion, preRelease);
        var zipPath = Path.Combine(outputRoot, artefactName);

        var include = ResolvePackagingInformation(information, delivery, includeScriptFolders);

        var tempRoot = Path.Combine(PackedArtefactsTemporaryRoot, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);

        var copied = new List<ArtefactCopyEntry>();
        var modules = new List<ArtefactModuleEntry>();
        var evidencePaths = Array.Empty<string>();

        try
        {
            var requiredRoot = ResolveRequiredModulesRootForPacked(cfg, outputRoot, tempRoot, moduleName, moduleVersion, preRelease);
            var modulesRoot = ResolveModulesRootForPacked(cfg, outputRoot, tempRoot, requiredRoot, moduleName, moduleVersion, preRelease);
            var deliveryCopyPlan = ResolveDeliveryCopyPlan(cfg, stagingPath, tempRoot, information, delivery,
                includeScriptFolders, finalizedPayloadFiles);
            if (cfg.Layout == ArtefactLayout.Delivery)
            {
                // The temporary ZIP layout can have different case rules from the archive's output directory.
                var moduleDirectories = GetDeliveryModuleDirectories(cfg, moduleName, modulesRoot, requiredRoot, requiredModules);
                ValidateDeliveryModuleCollisions(ArtefactType.Packed, tempRoot, deliveryCopyPlan, moduleDirectories, stagingPath);
            }

            Directory.CreateDirectory(outputRoot);

            var mainModuleDest = Path.Combine(modulesRoot, moduleName);
            _logger.Info($"Staging packed artefact '{zipPath}'");
            CopyModulePackage(stagingPath, mainModuleDest, include, finalizedPayloadFiles);
            modules.Add(new ArtefactModuleEntry(moduleName, isMainModule: true, version: moduleVersion, path: mainModuleDest));

            AddRequiredModules(cfg, requiredRoot, requiredModules, modules, preparedDependencies);

            CopyDeliveryFiles(deliveryCopyPlan, copied);
            CopyExtraMappings(
                cfg,
                projectRoot,
                tempRoot,
                moduleName,
                moduleVersion,
                preRelease,
                copied,
                enforceRelativeDestination: true);

            evidencePaths = BuildArchive(zipPath, cfg.DoNotClear == true, pendingArchive =>
            {
                string[] pendingEvidence = Array.Empty<string>();
                if (finalizePackedArtefact is not null)
                {
                    string version = ModulePathTokenFormatter.FormatVersionWithPreRelease(moduleVersion, preRelease);
                    string manifestPath = Path.Combine(mainModuleDest, moduleName + ".psd1");
                    string entryPointPath = ResolvePackedEntryPointPath(mainModuleDest, manifestPath);
                    var context = new PackedArtefactFinalizationContext(
                        ArtefactType.Packed,
                        tempRoot,
                        mainModuleDest,
                        manifestPath,
                        entryPointPath,
                        pendingArchive,
                        moduleName,
                        version)
                    {
                        PromotedDeliveryFilePaths = deliveryCopyPlan.Select(entry => entry.DestinationPath).ToArray()
                    };
                    context.DependencyRoots = modules.Where(m => !m.IsMainModule).Select(m => Path.GetFullPath(m.Path)).ToArray();
                    pendingEvidence = FinalizeArtefactLayout(finalizePackedArtefact, context);
                }

                CreateZipFromDirectoryContents(tempRoot, pendingArchive);
                return pendingEvidence;
            });
        }
        finally
        {
            CleanupOwned(tempRoot, _logger.Warn);
        }

        return new ArtefactBuildResult(
            ArtefactType.Packed,
            cfg.ID,
            zipPath,
            modules.ToArray(),
            copied.ToArray(),
            evidencePaths);
    }

    private static string ResolvePackedEntryPointPath(string mainModulePath, string manifestPath)
    {
        var entryPoint = ModuleManifestValueReader.ReadModuleEntryPoint(manifestPath, out var propertyName);
        if (string.IsNullOrWhiteSpace(entryPoint))
            return manifestPath;

        var normalizedEntryPoint = entryPoint!
            .Replace('\\', Path.DirectorySeparatorChar)
            .Replace('/', Path.DirectorySeparatorChar);
        var entryPointPath = Path.GetFullPath(Path.Combine(mainModulePath, normalizedEntryPoint));
        if (!IsSameOrBelowPath(entryPointPath, mainModulePath))
        {
            throw new InvalidOperationException(
                $"Packed artefact {propertyName} '{entryPoint}' resolves outside the primary module directory '{Path.GetFullPath(mainModulePath)}'.");
        }
        if (!File.Exists(entryPointPath))
            throw new FileNotFoundException($"The packed artefact {propertyName} entry point was not found.", entryPointPath);

        return entryPointPath;
    }

    private static bool IsSameOrBelowPath(string path, string root, StringComparison? pathComparison = null)
        => PathContainment.IsWithin(
            root,
            path,
            comparison: pathComparison ?? GetArtefactPathComparison(PathNormalization.GetFullDirectoryPath(root)));

    private static string[] FinalizeArtefactLayout(
        Func<PackedArtefactFinalizationContext, IReadOnlyList<string>?> finalizer,
        PackedArtefactFinalizationContext context)
    {
        string[] normalizedEvidencePaths = (finalizer(context) ?? Array.Empty<string>())
            .Where(static path => !string.IsNullOrWhiteSpace(path))
            .Select(Path.GetFullPath)
            .ToArray();
        var evidencePaths = new List<string>(normalizedEvidencePaths.Length);
        foreach (string path in normalizedEvidencePaths)
        {
            bool duplicate = evidencePaths.Any(existing =>
                string.Equals(existing, path, GetPathComparison(existing, path)));
            if (!duplicate)
                evidencePaths.Add(path);
        }

        string? internalEvidence = evidencePaths.FirstOrDefault(path => IsSameOrBelowPath(path, context.RootPath));
        if (internalEvidence is not null)
            throw new InvalidOperationException(
                $"Artefact evidence must be emitted outside its finalized layout: {internalEvidence}");
        string? missingEvidence = evidencePaths.FirstOrDefault(static path => !File.Exists(path));
        if (missingEvidence is not null)
            throw new FileNotFoundException("Artefact finalization evidence was not found.", missingEvidence);

        return evidencePaths.ToArray();
    }

    private static StringComparison GetPathComparison(string firstPath, string secondPath)
        => GetArtefactPathComparison(firstPath) == StringComparison.OrdinalIgnoreCase ||
           GetArtefactPathComparison(secondPath) == StringComparison.OrdinalIgnoreCase
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

    private IReadOnlyList<RequiredModuleReference> FilterRequiredModulesForArtefact(
        IReadOnlyList<RequiredModuleReference>? requiredModules,
        IReadOnlyList<string>? excludedModuleNames,
        bool logExclusions = true)
    {
        var modules = (requiredModules ?? Array.Empty<RequiredModuleReference>())
            .Where(static module => module is not null && !string.IsNullOrWhiteSpace(module.ModuleName))
            .ToArray();
        if (modules.Length == 0)
            return Array.Empty<RequiredModuleReference>();

        var excluded = new HashSet<string>(
            (excludedModuleNames ?? Array.Empty<string>())
                .Where(static name => !string.IsNullOrWhiteSpace(name))
                .Select(static name => name.Trim()),
            StringComparer.OrdinalIgnoreCase);
        if (excluded.Count == 0)
            return modules;

        var filtered = new List<RequiredModuleReference>(modules.Length);
        foreach (var module in modules)
        {
            if (excluded.Contains(module.ModuleName!))
            {
                if (logExclusions)
                    _logger.Info($"Skipping required module '{module.ModuleName}' for artefact because it is excluded.");
                continue;
            }

            filtered.Add(module);
        }

        return filtered;
    }

    private ArtefactModuleEntry SaveRequiredModuleToFolder(
        RequiredModuleReference requiredModule,
        string destinationRoot,
        string? repository,
        RepositoryCredential? credential,
        ModuleSaveTool tool,
        RequiredModulesSource source)
    {
        if (requiredModule is null) throw new ArgumentNullException(nameof(requiredModule));
        if (string.IsNullOrWhiteSpace(requiredModule.ModuleName))
            throw new ArgumentException("Required module name is empty.", nameof(requiredModule));
        if (string.IsNullOrWhiteSpace(destinationRoot))
            throw new ArgumentException("DestinationRoot is required.", nameof(destinationRoot));

        var name = requiredModule.ModuleName.Trim();
        var minimumVersionArgument = NormalizeVersionArgument(requiredModule.ModuleVersion);
        var requiredVersionArgument = NormalizeVersionArgument(requiredModule.RequiredVersion);
        var maximumVersionArgument = NormalizeVersionArgument(requiredModule.MaximumVersion);

        Directory.CreateDirectory(destinationRoot);

        var runner = new PowerShellRunner();
        if (source != RequiredModulesSource.Download)
        {
            try
            {
                var installed = TryGetInstalledModule(
                    runner,
                    name,
                    requiredVersionArgument,
                    minimumVersionArgument,
                    maximumVersionArgument);
                if (installed is not null)
                {
                    var dest = Path.Combine(destinationRoot, name);
                    CopyDirectory(installed.ModuleBasePath, dest, excludeBuildHostMetadata: true);
                    return new ArtefactModuleEntry(name, isMainModule: false, version: installed.Version, path: dest);
                }

                if (source == RequiredModulesSource.Installed)
                {
                    var reqText = requiredVersionArgument ?? minimumVersionArgument ?? string.Empty;
                    var versionText = string.IsNullOrWhiteSpace(reqText) ? string.Empty : $" (requested: {reqText})";
                    throw new InvalidOperationException($"Required module '{name}' was not found locally{versionText}. Install it (Install-Module {name}) or set RequiredModules.Source to 'Auto'/'Download'.");
                }
            }
            catch (Exception ex) when (source == RequiredModulesSource.Auto)
            {
                _logger.Warn($"Failed to resolve required module '{name}' from local module paths; attempting download. {ex.Message}");
            }
        }

        (string Folder, string? Version) Download(string root) =>
            DownloadRequiredModule(root, name, runner, tool, repository, credential,
                requiredVersionArgument, minimumVersionArgument);
        if (_downloads is not null && DownloadScope.Eligible(repository, credential, source))
            return _downloads.Copy(requiredModule, tool, destinationRoot, Download);

        string root = CreateDownloadRoot();
        try
        {
            var result = Download(root);
            return CopyDownload(name, result.Folder, result.Version, destinationRoot);
        }
        finally
        {
            CleanupOwned(root, _logger.Warn);
        }
    }

    private (string Folder, string? Version) DownloadRequiredModule(
        string tempRoot, string name, PowerShellRunner runner, ModuleSaveTool tool,
        string? repository, RepositoryCredential? credential,
        string? requiredVersionArgument, string? minimumVersionArgument)
    {
        var versionArgument = requiredVersionArgument ?? minimumVersionArgument;
        var downloadVersionText = requiredVersionArgument ?? (minimumVersionArgument is null ? "latest" : $">= {minimumVersionArgument}");
        var repositoryText = string.IsNullOrWhiteSpace(repository) ? "the default repository" : $"'{repository}'";
        _logger.Info($"Downloading required module '{name}' ({downloadVersionText}) from {repositoryText}.");
        var heartbeat = OperationHeartbeat.Start(_logger, $"Download of required module '{name}'");
        try
        {
            IReadOnlyList<PSResourceInfo> saved;

            var effectiveTool = tool;
            if (effectiveTool == ModuleSaveTool.Auto && _skipPsResourceGetSave)
                effectiveTool = ModuleSaveTool.PowerShellGet;

            if (effectiveTool == ModuleSaveTool.PowerShellGet)
            {
                var psg = new PowerShellGetClient(runner, _logger);
                var psgOpts = new PowerShellGetSaveOptions(
                    name: name,
                    destinationPath: tempRoot,
                    minimumVersion: minimumVersionArgument,
                    requiredVersion: requiredVersionArgument,
                    repository: repository,
                    prerelease: false,
                    acceptLicense: true,
                    credential: credential);
                TryEnsurePowerShellGetDefaultRepository(psg, repository);
                saved = SaveRequiredModuleWithPowerShellGet(psg, psgOpts, name);
            }
            else
            {
                var psrg = new PSResourceGetClient(runner, _logger);
                var psrgOpts = new PSResourceSaveOptions(
                    name: name,
                    destinationPath: tempRoot,
                    version: versionArgument,
                    repository: repository,
                    prerelease: false,
                    trustRepository: true,
                    skipDependencyCheck: true,
                    acceptLicense: true,
                    credential: credential);

                try
                {
                    TryEnsurePsResourceGetDefaultRepository(psrg, repository);
                    saved = psrg.Save(psrgOpts, timeout: TimeSpan.FromMinutes(10));
                }
                catch (Exception ex)
                {
                    if (tool == ModuleSaveTool.PSResourceGet)
                    {
                        var raw = ex.GetBaseException().Message ?? ex.Message ?? string.Empty;
                        var reason = SimplifyPsResourceGetFailureMessage(raw);
                        var msg = string.IsNullOrWhiteSpace(reason)
                            ? $"Save-PSResource failed while downloading required module '{name}'."
                            : $"Save-PSResource failed while downloading required module '{name}'. {reason}";
                        throw new InvalidOperationException(msg, ex);
                    }

                    _skipPsResourceGetSave = true;

                    var rawAuto = ex.Message ?? string.Empty;
                    var reasonAuto = SimplifyPsResourceGetFailureMessage(rawAuto);

                    if (ex is PowerShellToolNotAvailableException)
                    {
                        _logger.Warn("PSResourceGet is not available; using Save-Module for required modules.");
                    }
                    else if (IsSecretStoreLockedMessage(rawAuto))
                    {
                        _logger.Warn("PSResourceGet cannot access SecretStore (locked); using Save-Module for required modules.");
                    }
                    else if (!string.IsNullOrWhiteSpace(reasonAuto))
                    {
                        _logger.Warn($"Save-PSResource failed; using Save-Module for required modules. {reasonAuto}");
                    }
                    else
                    {
                        _logger.Warn("Save-PSResource failed; using Save-Module for required modules.");
                    }

                    if (_logger.IsVerbose && !string.IsNullOrWhiteSpace(rawAuto))
                        _logger.Verbose(rawAuto.Trim());

                    var psg = new PowerShellGetClient(runner, _logger);
                    var psgOpts = new PowerShellGetSaveOptions(
                        name: name,
                        destinationPath: tempRoot,
                        minimumVersion: minimumVersionArgument,
                        requiredVersion: requiredVersionArgument,
                        repository: repository,
                        prerelease: false,
                        acceptLicense: true,
                        credential: credential);
                    TryEnsurePowerShellGetDefaultRepository(psg, repository);
                    saved = SaveRequiredModuleWithPowerShellGet(psg, psgOpts, name);
                }
            }
            var resolved = saved.FirstOrDefault(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase));
            var resolvedVersion = resolved?.Version;

            var moduleRoot = Path.Combine(tempRoot, name);
            if (!Directory.Exists(moduleRoot))
                throw new InvalidOperationException($"Save tool did not create expected folder '{moduleRoot}'.");

            string? versionFolder = null;
            if (!string.IsNullOrWhiteSpace(resolvedVersion))
            {
                var candidate = Path.Combine(moduleRoot, resolvedVersion!);
                if (Directory.Exists(candidate)) versionFolder = candidate;
            }

            versionFolder ??= Directory.EnumerateDirectories(moduleRoot).FirstOrDefault();
            if (string.IsNullOrWhiteSpace(versionFolder) || !Directory.Exists(versionFolder))
                throw new InvalidOperationException($"Unable to locate saved version folder under '{moduleRoot}'.");

            return (versionFolder!, resolvedVersion);
        }
        finally
        {
            heartbeat.Dispose();
        }
    }
}
