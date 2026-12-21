using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace PowerForge;

/// <summary>
/// High-level build pipeline that stages a module into a temporary folder, builds it in-place, and optionally installs it.
/// </summary>
public sealed class ModuleBuildPipeline
{
    private readonly ILogger _logger;
    private readonly IModuleManifestMutator _manifestMutator;
    private readonly IScriptFunctionExportDetector _scriptFunctionExportDetector;

    /// <summary>
    /// Creates a new pipeline that logs progress via <paramref name="logger"/> and builds modules using the supplied
    /// manifest mutator and script export detector seams.
    /// </summary>
    public ModuleBuildPipeline(
        ILogger logger,
        IModuleManifestMutator manifestMutator,
        IScriptFunctionExportDetector scriptFunctionExportDetector)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _manifestMutator = manifestMutator ?? throw new ArgumentNullException(nameof(manifestMutator));
        _scriptFunctionExportDetector = scriptFunctionExportDetector ?? throw new ArgumentNullException(nameof(scriptFunctionExportDetector));
    }

    internal sealed class StagingResult
    {
        public string SourcePath { get; }
        public string StagingPath { get; }
        public int NormalizedLineEndingsCount { get; }
        public int LineEndingNormalizationErrors { get; }

        public StagingResult(
            string sourcePath,
            string stagingPath,
            int normalizedLineEndingsCount,
            int lineEndingNormalizationErrors)
        {
            SourcePath = sourcePath;
            StagingPath = stagingPath;
            NormalizedLineEndingsCount = normalizedLineEndingsCount;
            LineEndingNormalizationErrors = lineEndingNormalizationErrors;
        }
    }

    /// <summary>
    /// Copies the module from <see cref="ModuleBuildSpec.SourcePath"/> into staging and builds it there.
    /// </summary>
    /// <param name="spec">Build specification.</param>
    /// <returns>Build result including staging path and computed exports.</returns>
    public ModuleBuildResult BuildToStaging(ModuleBuildSpec spec)
    {
        var staged = StageToStaging(spec);
        return BuildInStaging(spec, staged.StagingPath);
    }

    internal StagingResult StageToStaging(ModuleBuildSpec spec)
    {
        if (spec is null) throw new ArgumentNullException(nameof(spec));
        if (string.IsNullOrWhiteSpace(spec.Name)) throw new ArgumentException("Name is required.", nameof(spec));
        if (string.IsNullOrWhiteSpace(spec.SourcePath)) throw new ArgumentException("SourcePath is required.", nameof(spec));

        SharedAssemblyOptions.Validate(spec.SharedAssemblies, spec.PreloadSharedAssemblies, spec.ExportAssemblies);
        var source = Path.GetFullPath(spec.SourcePath);
        if (!Directory.Exists(source)) throw new DirectoryNotFoundException($"Source directory not found: {source}");

        spec.Version = ResolveModuleVersionFromManifestIfAuto(
            version: spec.Version,
            manifestPath: Path.Combine(source, $"{spec.Name}.psd1"),
            fallbackVersion: "1.0.0");

        var hasExplicitStagingPath = !string.IsNullOrWhiteSpace(spec.StagingPath);
        var staging = !hasExplicitStagingPath
            ? Path.Combine(PathLinks.ResolvePhysicalPath(Path.GetTempPath()), "PowerForge", "build", Guid.NewGuid().ToString("N"))
            : Path.GetFullPath(spec.StagingPath!);

        // Persist resolved staging path on the spec. This enables best-effort cleanup even when staging fails mid-copy.
        // (Important for callers that want to always clean up generated staging directories on failure.)
        spec.StagingPath = staging;

        if (IsChildPath(staging, source) ||
            IsChildPath(PathLinks.ResolvePhysicalPath(staging), PathLinks.ResolvePhysicalPath(source)))
            throw new InvalidOperationException($"Staging path must not be under SourcePath. SourcePath='{source}', StagingPath='{staging}'.");

        if (spec.ReuseStaging)
        {
            if (!spec.SkipDotNetBuild)
                throw new InvalidOperationException("ReuseStaging requires SkipDotNetBuild so the checkpointed binary payload cannot be rebuilt.");
            if (!hasExplicitStagingPath)
                throw new InvalidOperationException("ReuseStaging requires an explicit StagingPath.");
            if (!Directory.Exists(staging) || !Directory.EnumerateFileSystemEntries(staging).Any())
                throw new InvalidOperationException($"Reusable staging directory is missing or empty: {staging}");

            var stagedManifestPath = Path.Combine(staging, $"{spec.Name}.psd1");
            if (!File.Exists(stagedManifestPath))
                throw new FileNotFoundException($"Reusable staging manifest was not found: {stagedManifestPath}", stagedManifestPath);

            spec.Version = ResolveModuleVersionFromManifestIfAuto(
                version: spec.Version,
                manifestPath: stagedManifestPath,
                fallbackVersion: "1.0.0");
            ValidateExistingBinaryPayloadForNoBuild(spec, staging);
            _logger.Info($"Reusing staged module '{spec.Name}' from '{staging}'");
            return new StagingResult(source, staging, 0, 0);
        }

        if (Directory.Exists(staging) && Directory.EnumerateFileSystemEntries(staging).Any())
            throw new InvalidOperationException($"Staging directory already exists and is not empty: {staging}");

        Directory.CreateDirectory(staging);

        var excluded = new HashSet<string>((spec.ExcludeDirectories ?? Array.Empty<string>())
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Select(s => s.Trim()), StringComparer.OrdinalIgnoreCase);
        if (spec.SkipDotNetBuild)
            excluded.Remove("Lib");

        var excludedFiles = new HashSet<string>((spec.ExcludeFiles ?? Array.Empty<string>())
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Select(s => s.Trim()), StringComparer.OrdinalIgnoreCase);

        _logger.Info($"Staging module '{spec.Name}' from '{source}' to '{staging}'");
        CopyDirectoryFiltered(source, staging, excluded, excludedFiles);
        ValidateExistingBinaryPayloadForNoBuild(spec, staging);
        CleanReplaceSingleFileStagedBinaryPayload(spec, staging);
        var normalization = NormalizeMixedPowerShellLineEndings(staging, excluded, excludedFiles);

        return new StagingResult(
            source,
            staging,
            normalization.Converted,
            normalization.Errors);
    }

    private static void ValidateExistingBinaryPayloadForNoBuild(ModuleBuildSpec spec, string stagingPath)
    {
        if (!spec.SkipDotNetBuild || spec.CsprojRequiredReasons is not { Length: > 0 })
            return;

        var libPath = Path.Combine(stagingPath, "Lib");
        var dlls = ModuleBinaryFileLocator.Enumerate(libPath, SearchOption.AllDirectories).ToArray();
        if (dlls.Length == 0)
        {
            throw new InvalidOperationException(
                $"SkipDotNetBuild was requested for binary module '{spec.Name}', but the source module has no existing Lib/*.dll payload to reuse.");
        }

        var availableNames = new HashSet<string>(
            dlls.Select(Path.GetFileName).OfType<string>(),
            StringComparer.OrdinalIgnoreCase);
        var missingExports = (spec.ExportAssemblies ?? Array.Empty<string>())
            .Where(static assembly => !string.IsNullOrWhiteSpace(assembly))
            .Select(Path.GetFileName)
            .OfType<string>()
            .Select(static name => name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ? name : name + ".dll")
            .Where(name => !availableNames.Contains(name))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (missingExports.Length > 0)
        {
            throw new InvalidOperationException(
                $"SkipDotNetBuild was requested for binary module '{spec.Name}', but the existing Lib payload is missing: {string.Join(", ", missingExports)}.");
        }

        ModuleBinaryExportSurfaceValidator.ValidateConfiguredAssemblies(
            stagingPath,
            spec.Name,
            spec.ExportAssemblies);
    }

    internal ModuleBuildResult BuildInStaging(ModuleBuildSpec spec, string stagingPath)
    {
        if (spec is null) throw new ArgumentNullException(nameof(spec));
        if (string.IsNullOrWhiteSpace(spec.Name)) throw new ArgumentException("Name is required.", nameof(spec));
        if (string.IsNullOrWhiteSpace(stagingPath)) throw new ArgumentException("StagingPath is required.", nameof(stagingPath));

        var staging = Path.GetFullPath(stagingPath);
        if (!Directory.Exists(staging)) throw new DirectoryNotFoundException($"Staging directory not found: {staging}");

        if (spec.ReuseStaging && spec.PowerShellCompilation?.Enabled == true)
        {
            var compiledManifest = Path.Combine(staging, $"{spec.Name}.psd1");
            if (!File.Exists(compiledManifest))
                throw new FileNotFoundException($"Reusable compiled staging manifest was not found: {compiledManifest}", compiledManifest);
            var compiledExports = ModuleManifestExportReader.ReadExports(compiledManifest);
            _logger.Info($"Preserving checkpointed compiled module '{spec.Name}' in reusable staging.");
            return new ModuleBuildResult(staging, compiledManifest, compiledExports, Array.Empty<ModuleOwnerNote>());
        }

        var tfms = ResolveEffectiveFrameworks(spec.Frameworks);
        var assemblyTypeAcceleratorMode = AssemblyTypeAcceleratorOptions.ResolveMode(
            spec.AssemblyTypeAcceleratorMode,
            spec.AssemblyTypeAccelerators,
            spec.AssemblyTypeAcceleratorAssemblies);
        var useAssemblyLoadContext = spec.UseAssemblyLoadContext
            || assemblyTypeAcceleratorMode != AssemblyTypeAcceleratorExportMode.None;
        if (useAssemblyLoadContext && !spec.UseAssemblyLoadContext)
            _logger.Info("Assembly type accelerators requested; UseAssemblyLoadContext automatically enabled.");

        var resolvedCsprojPath = spec.RefreshManifestOnly || spec.SkipDotNetBuild || string.IsNullOrWhiteSpace(spec.CsprojPath)
            ? string.Empty
            : Path.GetFullPath(spec.CsprojPath);
        var forceBootstrapperWrite = ShouldCleanReplaceSingleFileBinaryPayload(spec);
        var rootModuleScriptWillBeReplaced = !spec.RefreshManifestOnly &&
                                              (!string.IsNullOrWhiteSpace(resolvedCsprojPath) ||
                                               ModuleBootstrapperGenerator.ShouldWriteBootstrapper(
                                                   staging,
                                                   spec.Name,
                                                   spec.ExportAssemblies,
                                                   forceBootstrapperWrite));

        var builder = new ModuleBuilder(
            _logger,
            _manifestMutator,
            _scriptFunctionExportDetector);
        var buildOptions = new ModuleBuilder.Options
        {
            ProjectRoot = staging,
            ModuleName = spec.Name,
            CsprojPath = resolvedCsprojPath,
            ModuleVersion = spec.Version,
            Configuration = string.IsNullOrWhiteSpace(spec.Configuration) ? "Release" : spec.Configuration,
            Frameworks = tfms,
            NuGetRestoreSources = spec.NuGetRestoreSources ?? Array.Empty<string>(),
            Author = spec.Author,
            CompanyName = spec.CompanyName,
            Description = spec.Description,
            Tags = spec.Tags ?? Array.Empty<string>(),
            IconUri = spec.IconUri,
            ProjectUri = spec.ProjectUri,
            ExportAssemblies = spec.ExportAssemblies ?? Array.Empty<string>(),
            DisableBinaryCmdletScan = spec.DisableBinaryCmdletScan,
            BinaryConflictSearchRoots = spec.BinaryConflictSearchRoots ?? Array.Empty<string>(),
            BinaryConflictPriorityModuleNames = spec.BinaryConflictPriorityModuleNames ?? Array.Empty<string>(),
            BinaryConflictReportRoot = spec.BinaryConflictReportRoot,
            UseAssemblyLoadContext = useAssemblyLoadContext,
            ExcludeLibraryFilter = spec.ExcludeLibraryFilter ?? Array.Empty<string>(),
            DoNotCopyLibrariesRecursively = spec.DoNotCopyLibrariesRecursively,
            HandleRuntimes = spec.HandleRuntimes,
            ReadyToRun = spec.RefreshManifestOnly || spec.SkipDotNetBuild ? null : spec.ReadyToRun,
            DesktopDependencyAssetFrameworks = spec.RefreshManifestOnly || spec.SkipDotNetBuild
                ? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, string>(spec.DesktopDependencyAssetFrameworks, StringComparer.OrdinalIgnoreCase),
            CsprojRequiredReasons = spec.RefreshManifestOnly || spec.SkipDotNetBuild
                ? Array.Empty<string>()
                : spec.CsprojRequiredReasons ?? Array.Empty<string>(),
            EmitBinaryConflictOwnerNotes = false,
            RootModuleScriptWillBeReplaced = rootModuleScriptWillBeReplaced,
        };
        _ = builder.BuildInPlace(buildOptions);

        var psd1 = Path.Combine(staging, $"{spec.Name}.psd1");
        if (!File.Exists(psd1))
            throw new FileNotFoundException($"Manifest not found after build: {psd1}");

        var exports = ModuleManifestExportReader.ReadExports(psd1);
        string? generatedRootBootstrapper = null;

        // Ensure the staged module has a clean, deterministic bootstrapper and (when binaries exist) a Libraries.ps1 file.
        // This keeps artefacts and installs aligned with historical PSPublishModule behavior for binary/mixed modules.
        if (!spec.RefreshManifestOnly && !(spec.ReuseStaging && spec.PowerShellCompilation?.Enabled == true))
        {
            if (ModuleBootstrapperGenerator.Generate(
                staging,
                spec.Name,
                exports,
                spec.ExportAssemblies,
                spec.HandleRuntimes,
                useAssemblyLoadContext,
                assemblyTypeAcceleratorMode,
                spec.AssemblyTypeAccelerators,
                spec.AssemblyTypeAcceleratorAssemblies,
                spec.IgnoreLibraryOnLoad,
                sharedAssemblies: spec.SharedAssemblies,
                preloadSharedAssemblies: spec.PreloadSharedAssemblies,
                minimumCorePowerShellVersion: spec.MinimumCorePowerShellVersion,
                targetFrameworks: ResolveVersionCheckFrameworks(spec),
                forceBootstrapperWrite: forceBootstrapperWrite,
                log: message => _logger.Info(message)))
            {
                generatedRootBootstrapper = File.ReadAllText(Path.Combine(staging, spec.Name + ".psm1"));
            }
        }
        else
        {
            _logger.Info(spec.RefreshManifestOnly
                ? "RefreshPSD1Only enabled: skipping bootstrapper/libraries regeneration."
                : "ReuseStaging enabled for a compiled module: preserving the checkpointed binary entry point.");
        }

        var buildNotes = spec.AnalyzeInstalledBinaryConflictsDuringBuild
            ? builder.AnalyzeInstalledBinaryConflicts(buildOptions)
            : Array.Empty<ModuleOwnerNote>();
        return new ModuleBuildResult(staging, psd1, exports, buildNotes)
        {
            GeneratedRootBootstrapper = generatedRootBootstrapper
        };
    }

    /// <summary>
    /// Installs a staged module to versioned roots, resolving the final version first.
    /// </summary>
    /// <param name="spec">Install specification.</param>
    /// <param name="updateManifestToResolvedVersion">When true, patches the PSD1 ModuleVersion to the resolved version.</param>
    /// <returns>Installer result including resolved version and installed paths.</returns>
    public ModuleInstallerResult InstallFromStaging(ModuleInstallSpec spec, bool? updateManifestToResolvedVersion = null)
        => InstallFromStagingCore(
            spec,
            updateManifestToResolvedVersion,
            finalizeChangedManifest: null,
            validateInstalledPaths: null,
            requireAllDestinationRoots: false);

    internal ModuleInstallerResult InstallFromStagingWithManifestFinalizer(
        ModuleInstallSpec spec,
        Action<string, string>? finalizeChangedManifest,
        Action<IReadOnlyList<string>>? validateInstalledPaths,
        bool requireAllDestinationRoots,
        Action<string>? validatePreparedDestination = null,
        Action<string>? validateCommittedDestination = null)
        => InstallFromStagingCore(
            spec,
            updateManifestToResolvedVersion: null,
            finalizeChangedManifest,
            validateInstalledPaths,
            requireAllDestinationRoots,
            validatePreparedDestination,
            validateCommittedDestination);

    private ModuleInstallerResult InstallFromStagingCore(
        ModuleInstallSpec spec,
        bool? updateManifestToResolvedVersion,
        Action<string, string>? finalizeChangedManifest,
        Action<IReadOnlyList<string>>? validateInstalledPaths,
        bool requireAllDestinationRoots,
        Action<string>? validatePreparedDestination = null,
        Action<string>? validateCommittedDestination = null)
    {
        if (spec is null) throw new ArgumentNullException(nameof(spec));        
        if (string.IsNullOrWhiteSpace(spec.Name)) throw new ArgumentException("Name is required.", nameof(spec));
        if (string.IsNullOrWhiteSpace(spec.StagingPath)) throw new ArgumentException("StagingPath is required.", nameof(spec));

        var staging = Path.GetFullPath(spec.StagingPath);
        if (!Directory.Exists(staging)) throw new DirectoryNotFoundException($"Staging directory not found: {staging}");

        spec.Version = ResolveModuleVersionFromManifestIfAuto(
            version: spec.Version,
            manifestPath: Path.Combine(staging, $"{spec.Name}.psd1"),
            fallbackVersion: null);

        var originalStrategy = spec.Strategy;
        using var installLock = originalStrategy is InstallationStrategy.AutoRevision or InstallationStrategy.Exact
            ? ModuleInstallOperationLock.Acquire(spec.Roots, spec.Name, requireAllDestinationRoots)
            : null;
        var installRoots = installLock?.LockedRoots ?? spec.Roots;
        if (installLock is not null)
        {
            foreach (var failure in installLock.Failures)
                _logger.Warn($"Skipping module root because its install lock could not be acquired: {failure}");
        }

        var resolved = ModuleInstaller.ResolveTargetVersion(installRoots, spec.Name, spec.Version, originalStrategy);
        var manifestPath = Path.Combine(staging, $"{spec.Name}.psd1");
        var patchManifest = updateManifestToResolvedVersion ?? spec.UpdateManifestToResolvedVersion;
        if (patchManifest && finalizeChangedManifest is not null)
        {
            if (!ModuleManifestValueReader.TryGetTopLevelString(manifestPath, "ModuleVersion", out var currentVersion) ||
                string.IsNullOrWhiteSpace(currentVersion))
            {
                throw new InvalidOperationException(
                    $"The install manifest ModuleVersion could not be read before finalized delivery: '{manifestPath}'.");
            }

            if (!string.Equals(currentVersion, resolved, StringComparison.OrdinalIgnoreCase))
            {
                if (!_manifestMutator.TrySetTopLevelModuleVersion(manifestPath, resolved))
                {
                    throw new InvalidOperationException(
                        $"The install manifest could not be updated to resolved version '{resolved}': '{manifestPath}'.");
                }
                finalizeChangedManifest(manifestPath, resolved);
            }
        }
        else if (patchManifest)
        {
            try { _manifestMutator.TrySetTopLevelModuleVersion(manifestPath, resolved); }
            catch { /* best effort */ }
        }

        var installer = new ModuleInstaller(_logger);
        var options = new ModuleInstallerOptions(
            destinationRoots: installRoots,
            strategy: InstallationStrategy.Exact,
            keepVersions: spec.KeepVersions,
            legacyFlatHandling: spec.LegacyFlatHandling,
            preserveVersions: spec.PreserveVersions,
            requireNewDestination: originalStrategy == InstallationStrategy.AutoRevision,
            requireAllDestinationRoots: requireAllDestinationRoots)
        {
            OperationLockHeld = installLock is not null
        };
        return requireAllDestinationRoots && validateInstalledPaths is not null
            ? installer.InstallFromStagingTransactional(
                staging,
                spec.Name,
                resolved,
                options,
                validateInstalledPaths,
                validatePreparedDestination)
            : validatePreparedDestination is not null
                ? installer.InstallFromStagingWithPreparedValidation(
                    staging, spec.Name, resolved, options, validatePreparedDestination, validateCommittedDestination)
                : installer.InstallFromStaging(staging, spec.Name, resolved, options);
    }

    private string ResolveModuleVersionFromManifestIfAuto(string? version, string manifestPath, string? fallbackVersion)
    {
        if (!IsAutoVersion(version)) return version ?? string.Empty;

        try
        {
            if (File.Exists(manifestPath) &&
                ModuleManifestValueReader.TryGetTopLevelString(manifestPath, "ModuleVersion", out var v) &&
                !string.IsNullOrWhiteSpace(v))
            {
                _logger.Verbose($"Resolved ModuleVersion from manifest: {manifestPath} -> {v}");
                return v!;
            }
        }
        catch (Exception ex)
        {
            _logger.Warn($"Failed to read ModuleVersion from manifest: {manifestPath}. Error: {ex.Message}");
        }

        if (!string.IsNullOrWhiteSpace(fallbackVersion))
        {
            _logger.Warn($"Version was 'auto' but ModuleVersion could not be read from: {manifestPath}. Falling back to {fallbackVersion}.");
            return fallbackVersion!;
        }

        throw new InvalidOperationException($"Version was 'auto' but ModuleVersion could not be read from: {manifestPath}. Provide Version explicitly.");
    }

    private static bool IsAutoVersion(string? value)
        => string.IsNullOrWhiteSpace(value) ||
           value!.Trim().Equals("Auto", StringComparison.OrdinalIgnoreCase);

    private static void CopyDirectoryFiltered(string sourceDir, string destDir, ISet<string> excludedDirectoryNames, ISet<string> excludedFileNames)
    {
        var sourceFull = Path.GetFullPath(sourceDir);
        var destFull = Path.GetFullPath(destDir);

        var stack = new Stack<string>();
        stack.Push(sourceFull);

        while (stack.Count > 0)
        {
            var current = stack.Pop();
            var rel = ComputeRelativePath(sourceFull, current);
            var targetDir = string.IsNullOrEmpty(rel) || rel == "." ? destFull : Path.Combine(destFull, rel);
            Directory.CreateDirectory(targetDir);

            foreach (var file in Directory.EnumerateFiles(current, "*", SearchOption.TopDirectoryOnly))
            {
                var fileName = Path.GetFileName(file);
                if (!string.IsNullOrEmpty(fileName) &&
                    (excludedFileNames.Contains(fileName) ||
                     (fileName.Equals(".git", StringComparison.OrdinalIgnoreCase) && excludedDirectoryNames.Contains(fileName)))) continue;
                var destFile = Path.Combine(targetDir, fileName);
                File.Copy(file, destFile, overwrite: true);
            }

            foreach (var dir in Directory.EnumerateDirectories(current, "*", SearchOption.TopDirectoryOnly))
            {
                var name = Path.GetFileName(dir);
                if (!string.IsNullOrEmpty(name) && excludedDirectoryNames.Contains(name)) continue;
                stack.Push(dir);
            }
        }
    }

    private void CleanReplaceSingleFileStagedBinaryPayload(ModuleBuildSpec spec, string stagingPath)
    {
        if (!ShouldCleanReplaceSingleFileBinaryPayload(spec))
            return;

        var stagePath = Path.GetFullPath(stagingPath);
        var libPath = Path.GetFullPath(Path.Combine(stagePath, "Lib"));
        if (!IsDirectChildPath(libPath, stagePath, "Lib"))
            return;

        if (Directory.Exists(libPath))
        {
            Directory.Delete(libPath, recursive: true);
            _logger.Info($"Removed staged development Lib payload before regenerating '{spec.Name}' bootstrapper: {libPath}");
        }

        var librariesPath = Path.Combine(stagePath, spec.Name + ".Libraries.ps1");
        if (File.Exists(librariesPath))
        {
            File.Delete(librariesPath);
            _logger.Info($"Removed staged development libraries script before regenerating '{spec.Name}' bootstrapper: {librariesPath}");
        }
    }

    private static bool ShouldCleanReplaceSingleFileBinaryPayload(ModuleBuildSpec spec)
        => !spec.RefreshManifestOnly &&
           !spec.SkipDotNetBuild &&
           spec.DevelopmentBinariesMode != ModuleDevelopmentBinaryMode.Off &&
           spec.DevelopmentSourceBootstrapperMode == ModuleDevelopmentSourceBootstrapperMode.ReplaceSingleFile &&
           !string.IsNullOrWhiteSpace(ResolveDevelopmentBinaryRoot(spec));

    private static string? ResolveDevelopmentBinaryRoot(ModuleBuildSpec spec)
    {
        if (!string.IsNullOrWhiteSpace(spec.DevelopmentBinariesPath))
            return PathValueResolver.Resolve(spec.SourcePath, spec.DevelopmentBinariesPath!);

        if (string.IsNullOrWhiteSpace(spec.CsprojPath))
            return null;

        var projectDirectory = Path.GetDirectoryName(Path.GetFullPath(spec.CsprojPath));
        return string.IsNullOrWhiteSpace(projectDirectory)
            ? null
            : Path.Combine(projectDirectory!, "bin");
    }

    private static bool IsDirectChildPath(string candidatePath, string parentPath, string childName)
    {
        var parent = Path.GetFullPath(parentPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var candidate = Path.GetFullPath(candidatePath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return string.Equals(candidate, Path.Combine(parent, childName), StringComparison.OrdinalIgnoreCase);
    }

    private static string ComputeRelativePath(string baseDir, string fullPath)
    {
        try
        {
            var baseFull = AppendDirectorySeparatorChar(Path.GetFullPath(baseDir));
            var full = Path.GetFullPath(fullPath);
            var pathForUri = Directory.Exists(full) ? AppendDirectorySeparatorChar(full) : full;

            var baseUri = new Uri(baseFull);
            var pathUri = new Uri(pathForUri);
            var rel = Uri.UnescapeDataString(baseUri.MakeRelativeUri(pathUri).ToString());
            return rel.Replace('/', Path.DirectorySeparatorChar);
        }
        catch { return Path.GetFileName(fullPath) ?? fullPath; }
    }

    private static string AppendDirectorySeparatorChar(string path)
        => path.EndsWith(Path.DirectorySeparatorChar.ToString(), StringComparison.Ordinal)
            ? path
            : path + Path.DirectorySeparatorChar;

    private static bool IsChildPath(string candidateChildPath, string parentPath)
    {
        var parent = Path.GetFullPath(parentPath).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var child = Path.GetFullPath(candidateChildPath).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return child.StartsWith(parent, StringComparison.Ordinal) ||
            (child.StartsWith(parent, StringComparison.OrdinalIgnoreCase) &&
                FileSystemPathSafety.ExistingPathComparer.Equals(parent, child.Substring(0, parent.Length)));
    }

    private (int Converted, int Errors) NormalizeMixedPowerShellLineEndings(string stagingPath, ISet<string> excludedDirectoryNames, ISet<string> excludedFileNames)
    {
        try
        {
            var excludes = new HashSet<string>(excludedDirectoryNames, StringComparer.OrdinalIgnoreCase)
            {
                ".git", ".vs", ".vscode", "bin", "obj", "packages", "node_modules", "Artefacts", "Modules", "Ignore"
            };

            var enumeration = new ProjectEnumeration(
                rootPath: stagingPath,
                kind: ProjectKind.PowerShell,
                customExtensions: null,
                excludeDirectories: excludes,
                excludeFiles: excludedFileNames);

            var converter = new LineEndingConverter();
            var result = converter.Convert(new LineEndingConversionOptions(
                enumeration: enumeration,
                target: LineEnding.CRLF,
                createBackups: false,
                backupDirectory: null,
                force: true,
                onlyMixed: false,
                ensureFinalNewline: false,
                onlyMissingNewline: false,
                preferUtf8BomForPowerShell: true));

            if (result.Converted > 0)
                _logger.Info($"Normalized staged line endings to CRLF ({result.Converted} file(s)).");
            if (result.Errors > 0)
                _logger.Warn($"Failed to normalize line endings for {result.Errors} staged file(s).");
            return (result.Converted, result.Errors);
        }
        catch (Exception ex)
        {
            _logger.Warn($"Mixed line-ending normalization in staging failed: {ex.Message}");
            // This outer catch can fire before the converter returns per-file totals, so the error count is an
            // approximate "normalization failed" signal rather than an exact count of failed files.
            return (0, 1);
        }
    }

    /// <summary>Returns the frameworks a module build publishes: the configured list, or net472 and net10.0 when none is set.</summary>
    internal static string[] ResolveEffectiveFrameworks(string[]? frameworks)
        => frameworks is { Length: > 0 } ? frameworks : new[] { "net472", "net10.0" };

    /// <summary>
    /// Returns the frameworks the PowerShell 7 version check is derived from. A build that reuses an existing binary
    /// payload publishes nothing, so only frameworks configured explicitly count; the publish defaults don't apply.
    /// </summary>
    internal static string[] ResolveVersionCheckFrameworks(ModuleBuildSpec? spec)
    {
        if (spec is null)
            return ResolveEffectiveFrameworks(null);
        return spec.SkipDotNetBuild ? spec.Frameworks : ResolveEffectiveFrameworks(spec.Frameworks);
    }
}
