using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using static PowerForge.ModulePipelineRunner;

namespace PowerForge;

internal static partial class SynchronizedReleaseCheckpointStore
{
    private const string PayloadCachePromotionFailure =
        "The exact signed coordinated release payload could not be committed to its durable cache before any remote publish attempt. Resolve the local filesystem lock and retry; the release checkpoint will resume without duplicating publication.";

    private const string PayloadRestoreFailure =
        "The exact signed coordinated release payload could not be restored from its durable cache. Resolve the local filesystem lock and retry the incomplete release.";

    internal static ModuleBuildResult BindSynchronizedReleasePayload(
        ILogger logger,
        ModulePipelinePlan plan,
        ModuleBuildResult buildResult,
        ModulePipelineRunState state)
    {
        var checkpoint = state.SynchronizedReleaseCheckpoint;
        if (checkpoint is null)
            return buildResult;

        ValidateSynchronizedReleaseArtefactPayloadContainment(state);
        var sourceComponents = CreateSynchronizedReleaseSourceComponents(plan, state);
        var sourceFingerprint = CreateSynchronizedReleaseFingerprint(sourceComponents);
        var cachePath = ResolveSynchronizedReleasePayloadCachePath(state);
        DeleteStaleSynchronizedReleasePayloadCaches(cachePath);
        if (string.IsNullOrWhiteSpace(checkpoint.PayloadFingerprint))
        {
            CaptureSynchronizedReleaseSourceCommits(plan, state, checkpoint);
            CreateSynchronizedReleasePayloadCache(cachePath, buildResult, state);
            var payloadComponents = CreateCachedSynchronizedReleasePayloadComponents(
                cachePath,
                state);
            checkpoint.SourceFingerprint = sourceFingerprint;
            checkpoint.SourceComponents = sourceComponents;
            checkpoint.PayloadFingerprint = CreateSynchronizedReleaseFingerprint(payloadComponents);
            checkpoint.PayloadComponents = payloadComponents;
            SaveSynchronizedReleaseCheckpoint(state);
            logger.Verbose($"Exact coordinated release payload cached at '{cachePath}'.");
            return buildResult;
        }

        if (!string.Equals(
                checkpoint.SourceFingerprint,
                sourceFingerprint,
                StringComparison.OrdinalIgnoreCase))
        {
            var changedComponents = DescribeChangedSynchronizedReleaseComponents(
                checkpoint.SourceComponents,
                sourceComponents);
            throw new InvalidOperationException(
                $"The coordinated release source differs from the snapshot bound before its first publish attempt ({changedComponents}). Restore the original source or abandon the incomplete release checkpoint explicitly.");
        }

        var cachedPayloadComponents = CreateCachedSynchronizedReleasePayloadComponents(cachePath, state);
        var cachedPayloadFingerprint = CreateSynchronizedReleaseFingerprint(cachedPayloadComponents);
        if (!string.Equals(
                checkpoint.PayloadFingerprint,
                cachedPayloadFingerprint,
                StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                "The exact signed payload cache for the incomplete coordinated release is missing or corrupt. Restore that cache or abandon the incomplete release checkpoint explicitly.");
        }

        RestoreSynchronizedReleaseSourceCommits(plan, state, checkpoint);
        RestoreCachedSynchronizedReleasePayloadPaths(cachePath, buildResult, state);
        RefreshFinalizedReleasePayloadIntegrity(plan, state);
        logger.Verbose($"Using the cached payload at '{cachePath}'.");
        return buildResult;
    }

    private static void ValidateSynchronizedReleaseArtefactPayloadContainment(
        ModulePipelineRunState state)
    {
        foreach (ArtefactBuildResult artefact in state.ArtefactResults.Where(static result =>
                     result.Type is ArtefactType.Unpacked or ArtefactType.Script))
        {
            string outputRoot = Path.GetFullPath(artefact.OutputPath);
            ArtefactModuleEntry? externalModule = artefact.Modules.FirstOrDefault(module =>
                module is not null &&
                !string.IsNullOrWhiteSpace(module.Path) &&
                !ModulePipelinePaths.IsSameOrChildPath(outputRoot, module.Path));
            if (externalModule is null)
                continue;

            throw new InvalidOperationException(
                $"Coordinated release artefact '{artefact.Type}' uses a split layout whose module root '{Path.GetFullPath(externalModule.Path)}' is outside its cached output root '{outputRoot}'. " +
                "Keep ModulesPath and RequiredModules.Path within the artefact Path, or use a packed artefact, so resume can bind the complete release payload.");
        }
    }

    internal static string ResolveSynchronizedReleasePayloadCachePath(ModulePipelineRunState state)
    {
        var checkpointPath = state.SynchronizedReleaseCheckpointPath ?? throw new InvalidOperationException(
            "Coordinated release checkpoint path is not initialized.");
        return ResolveSynchronizedReleasePayloadCachePath(checkpointPath);
    }

    internal static string ResolveSynchronizedReleasePayloadCachePath(string checkpointPath)
        => Path.Combine(
            Path.GetDirectoryName(checkpointPath) ?? throw new InvalidOperationException(
                $"Coordinated release checkpoint path '{checkpointPath}' has no parent directory."),
            Path.GetFileNameWithoutExtension(checkpointPath) + ".payload");

    internal static string PreparedSigningPolicy(ModulePipelinePlan plan)
    {
        var signing = plan.Signing;
        var signingPolicy = CreateSynchronizedReleaseFingerprint(
            plan.SignModule.ToString(), plan.Delivery?.Sign.ToString(),
            signing?.CertificateThumbprint, signing?.CertificatePFXPath,
            signing?.CertificatePFXBase64, signing?.CertificatePFXBase64EnvironmentVariable,
            SerializeSynchronizedReleaseValues(signing?.AllowedCertificateThumbprints),
            SerializeSynchronizedReleaseValues(signing?.Include),
            SerializeSynchronizedReleaseValues(signing?.ExcludePaths),
            signing?.DependencyPolicy, signing?.IncludeInternals.ToString(),
            signing?.IncludeBinaries.ToString(), signing?.IncludeExe.ToString(),
            signing?.OverwriteSigned.ToString(), SigningRecoverySettings.Timestamp(signing?.TimestampFallbackUrl));
        return $"module-signing|{signingPolicy}";
    }

    private static string[] CreateSynchronizedReleaseSourceComponents(
        ModulePipelinePlan plan,
        ModulePipelineRunState state)
    {
        var projectRoot = Path.GetFullPath(plan.ProjectRoot);
        var exclusions = ResolveSynchronizedReleaseSourceExclusions(plan, state);
        var prepared = state.SynchronizedReleaseCheckpoint?.PreparedCandidate == true;
        var components = new List<string>();
        if (state.ReleaseChangelog is not null)
            components.Add($"changelog|{state.SynchronizedReleaseCheckpoint!.ChangelogOriginalHash}");
        foreach (var entry in Directory.EnumerateFileSystemEntries(projectRoot)
                     .OrderBy(static entry => entry, StringComparer.Ordinal))
        {
            AddSynchronizedReleaseSourceComponent(
                components,
                $"source/{Path.GetFileName(entry)}",
                entry,
                exclusions, prepared);
        }

        if (prepared)
        {
            // A module may live several levels below the package tree (e.g. PowerShell/PSWriteOffice).
            components.Add($"engine|{typeof(ModulePipelineRunner).Module.ModuleVersionId}");
            components.Add($"revision|{plan.SourceCommitSha}");
            components.Add(PreparedSigningPolicy(plan));
            foreach (var root in state.ProjectBuildResults.Select(lane => Path.GetFullPath(lane.RootPath))
                         .Distinct(PathComparison.Platform == StringComparison.OrdinalIgnoreCase ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal))
            {
                var sdk = new ProcessRunner().RunAsync(new ProcessRunRequest(
                    "dotnet", root, new[] { "--version" }, TimeSpan.FromSeconds(30))).GetAwaiter().GetResult();
                if (!sdk.Succeeded || string.IsNullOrWhiteSpace(sdk.StdOut))
                    throw new InvalidOperationException("Could not verify the package SDK for the prepared candidate.");
                components.Add($"sdk|{root}|{sdk.StdOut.Trim()}");
                if (!string.Equals(root, projectRoot, PathComparison.Platform))
                    AddSynchronizedReleaseSourceComponent(components, $"package-root/{root}", root, exclusions, true);
            }
        }

        if (components.Count == 0)
            components.Add("source|empty");
        components.Sort(StringComparer.Ordinal);
        return components.ToArray();
    }

    private static string[] ResolveSynchronizedReleaseSourceExclusions(
        ModulePipelinePlan plan,
        ModulePipelineRunState state)
    {
        var exclusions = new HashSet<string>(
            Path.DirectorySeparatorChar == '\\'
                ? StringComparer.OrdinalIgnoreCase
                : StringComparer.Ordinal);
        AddSynchronizedReleaseSourceExclusion(exclusions, plan.BuildSpec.StagingPath);
        AddSynchronizedReleaseSourceExclusion(exclusions, state.ReleaseChangelog?.Path);
        AddSynchronizedReleaseSourceExclusion(exclusions, state.ReleaseChangelog?.BackupPath);
        AddSynchronizedReleaseSourceExclusion(exclusions, state.ReleaseChangelog?.TemporaryPath);
        if (plan.Release?.Configuration is not null)
        {
            AddSynchronizedReleaseSourceExclusion(
                exclusions,
                ResolveReleaseStageRoot(plan, plan.Release.Configuration));
        }
        foreach (var artefact in state.ArtefactResults)
        {
            AddSynchronizedReleaseSourceExclusion(exclusions, artefact.OutputPath);
            foreach (string evidencePath in artefact.EvidencePaths)
                AddSynchronizedReleaseSourceExclusion(exclusions, evidencePath);
        }
        foreach (var execution in state.ProjectBuildResults)
        {
            AddSynchronizedReleaseSourceExclusion(exclusions, execution.StagingPath);
            AddSynchronizedReleaseSourceExclusion(exclusions, execution.OutputPath);
            AddSynchronizedReleaseSourceExclusion(exclusions, execution.ReleaseZipOutputPath);
            AddSynchronizedReleaseSourceExclusion(exclusions, execution.PlanOutputPath);
            var release = execution.Result.Release;
            if (release is null)
                continue;
            foreach (var project in release.Projects)
            {
                foreach (var package in project.Packages)
                    AddSynchronizedReleaseSourceExclusion(exclusions, package);
                foreach (var package in project.SymbolPackages)
                    AddSynchronizedReleaseSourceExclusion(exclusions, package);
                AddSynchronizedReleaseSourceExclusion(exclusions, project.ReleaseZipPath);
            }
        }

        return exclusions.ToArray();
    }

    private static void AddSynchronizedReleaseSourceExclusion(
        ISet<string> exclusions,
        string? path)
    {
        if (!string.IsNullOrWhiteSpace(path))
            exclusions.Add(Path.GetFullPath(path!));
    }

    private static void AddSynchronizedReleaseSourceComponent(
        ICollection<string> components,
        string label,
        string path,
        IReadOnlyCollection<string> exclusions,
        bool prepared = false)
    {
        if (prepared) AddResolvedDependencies(path);
        if (ShouldExcludeSynchronizedReleaseSourcePath(path, exclusions))
            return;
        if (File.Exists(path))
        {
            components.Add($"{label}|file|{ComputeSynchronizedReleaseFileHash(path)}");
            return;
        }
        if (!Directory.Exists(path) ||
            (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
        {
            return;
        }

        // Bind the resolved dependency graph without hashing volatile intermediate outputs.
        void AddResolvedDependencies(string entry)
        {
            if (!string.Equals(Path.GetFileName(entry), "obj", PathComparison.Platform) || !Directory.Exists(entry))
                return;
            var assets = Path.Combine(entry, "project.assets.json");
            if ((File.GetAttributes(entry) & FileAttributes.ReparsePoint) == 0 && File.Exists(assets))
                components.Add($"dependencies|{assets}|{ComputeSynchronizedReleaseFileHash(assets)}");
        }

        var records = new List<string>();
        var pending = new Stack<string>();
        pending.Push(path);
        while (pending.Count > 0)
        {
            var directory = pending.Pop();
            foreach (var entry in Directory.EnumerateFileSystemEntries(directory))
            {
                if (prepared) AddResolvedDependencies(entry);
                if (ShouldExcludeSynchronizedReleaseSourcePath(entry, exclusions))
                    continue;
                if (File.Exists(entry))
                {
                    var relativePath = PathNormalization.GetRelativePath(path, entry)
                        .Replace('\\', '/');
                    records.Add($"{relativePath}|{ComputeSynchronizedReleaseFileHash(entry)}");
                }
                else if (Directory.Exists(entry) &&
                         (File.GetAttributes(entry) & FileAttributes.ReparsePoint) == 0)
                {
                    pending.Push(entry);
                }
            }
        }

        if (records.Count == 0)
            return;
        records.Sort(StringComparer.Ordinal);
        components.Add($"{label}|directory|{CreateSynchronizedReleaseFingerprint(records.ToArray())}");
    }

    private static bool ShouldExcludeSynchronizedReleaseSourcePath(
        string path,
        IReadOnlyCollection<string> exclusions)
    {
        var name = Path.GetFileName(path);
        if (Directory.Exists(path) && SynchronizedReleaseSourceExcludedDirectoryNames.Contains(name))
            return true;

        var fullPath = Path.GetFullPath(path);
        foreach (var exclusion in exclusions)
        {
            if (IsSameOrBelowSynchronizedReleaseSourcePath(fullPath, exclusion))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsSameOrBelowSynchronizedReleaseSourcePath(string path, string root)
    {
        var comparison = PathComparison.Platform;
        var fullPath = Path.GetFullPath(path);
        var fullRoot = Path.GetFullPath(root);
        if (string.Equals(fullPath, fullRoot, comparison))
            return true;

        var rootPrefix = fullRoot.TrimEnd(
            Path.DirectorySeparatorChar,
            Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return fullPath.StartsWith(rootPrefix, comparison);
    }

    private static readonly HashSet<string> SynchronizedReleaseSourceExcludedDirectoryNames = new(
        new[]
        {
            ".git", ".vs", ".vscode", "bin", "obj", "packages", "node_modules",
            "Artefacts", "Artifacts", "TestResults"
        },
        StringComparer.OrdinalIgnoreCase);

    private static void CreateSynchronizedReleasePayloadCache(
        string cachePath,
        ModuleBuildResult buildResult,
        ModulePipelineRunState state)
    {
        var temporaryPath = cachePath + ".tmp-" + Guid.NewGuid().ToString("N");
        Exception? operationFailure = null;
        try
        {
            CopySynchronizedReleaseDirectory(buildResult.StagingPath, Path.Combine(temporaryPath, "module"));
            foreach (var artefact in ResolveSynchronizedReleasePayloadArtefacts(state))
            {
                CopySynchronizedReleasePayloadPath(
                    artefact.Result.OutputPath,
                    ResolveSynchronizedReleaseArtefactPayloadCacheEntry(temporaryPath, artefact));
                foreach (SynchronizedReleasePayloadEvidence evidence in artefact.Evidence)
                {
                    CopySynchronizedReleasePayloadPath(
                        evidence.Path,
                        ResolveSynchronizedReleaseArtefactEvidenceCacheEntry(temporaryPath, artefact, evidence));
                }
            }
            foreach (var lane in ResolveSynchronizedReleasePayloadLanes(state))
            {
                var release = lane.Execution.Result.Release;
                if (release is null)
                    continue;
                foreach (var project in ResolveSynchronizedReleasePayloadProjects(lane, release))
                {
                    foreach (var package in ResolveSynchronizedReleasePayloadFiles(
                                 project,
                                 project.Project.Packages,
                                 "package"))
                    {
                        CopySynchronizedReleasePayloadPath(
                            package.SourcePath,
                            ResolveSynchronizedReleasePackageCacheEntry(
                                temporaryPath, lane, project, package));
                    }
                    foreach (var package in ResolveSynchronizedReleasePayloadFiles(
                                 project,
                                 project.Project.SymbolPackages,
                                 "symbols"))
                    {
                        CopySynchronizedReleasePayloadPath(
                            package.SourcePath,
                            ResolveSynchronizedReleasePackageCacheEntry(
                                temporaryPath, lane, project, package));
                    }
                    if (!string.IsNullOrWhiteSpace(project.Project.ReleaseZipPath))
                    {
                        var releaseZip = ResolveSynchronizedReleasePayloadFiles(
                            project,
                            new[] { project.Project.ReleaseZipPath! },
                            "release-zip")[0];
                        CopySynchronizedReleasePayloadPath(
                            releaseZip.SourcePath,
                            ResolveSynchronizedReleasePackageCacheEntry(
                                temporaryPath, lane, project, releaseZip));
                    }
                }
            }

            if (Directory.Exists(cachePath))
            {
                try
                {
                    ModuleFileSystemRetries.DeleteDirectoryWithRetries(cachePath);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    throw new InvalidOperationException(
                        $"{PayloadCachePromotionFailure} Failed while deleting the previous cache '{cachePath}'.",
                        ex);
                }
            }
            ModuleFileSystemRetries.MoveDirectoryWithRetries(
                temporaryPath,
                cachePath,
                PayloadCachePromotionFailure);
        }
        catch (Exception ex)
        {
            operationFailure = ex;
            throw;
        }
        finally
        {
            if (Directory.Exists(temporaryPath))
            {
                ModuleFileSystemRetries.CleanupTemporaryPath(
                    temporaryPath,
                    operationFailure,
                    () => ModuleFileSystemRetries.DeleteDirectoryWithRetries(temporaryPath));
            }
        }
    }

    private static void CopySynchronizedReleasePayloadPath(string sourcePath, string cacheEntryPath)
    {
        if (File.Exists(sourcePath))
        {
            var destinationDirectory = Path.Combine(cacheEntryPath, "file");
            Directory.CreateDirectory(destinationDirectory);
            File.Copy(sourcePath, Path.Combine(destinationDirectory, Path.GetFileName(sourcePath)), overwrite: true);
            return;
        }
        if (Directory.Exists(sourcePath))
        {
            CopySynchronizedReleaseDirectory(sourcePath, Path.Combine(cacheEntryPath, "directory"));
            return;
        }

        throw new InvalidOperationException(
            $"Coordinated release payload '{sourcePath}' does not exist and cannot be cached.");
    }

    private static void CopySynchronizedReleaseDirectory(string sourcePath, string destinationPath)
    {
        var pending = new Stack<(string Source, string Destination)>();
        pending.Push((sourcePath, destinationPath));
        while (pending.Count > 0)
        {
            var current = pending.Pop();
            Directory.CreateDirectory(current.Destination);
            foreach (var directory in Directory.EnumerateDirectories(current.Source))
            {
                if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0)
                {
                    throw new InvalidOperationException(
                        $"Coordinated release payload directory '{directory}' is a reparse point and cannot be cached safely.");
                }
                pending.Push((directory, Path.Combine(current.Destination, Path.GetFileName(directory))));
            }
            foreach (var file in Directory.EnumerateFiles(current.Source))
            {
                if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0)
                {
                    throw new InvalidOperationException(
                        $"Coordinated release payload file '{file}' is a reparse point and cannot be cached safely.");
                }
                File.Copy(file, Path.Combine(current.Destination, Path.GetFileName(file)), overwrite: true);
            }
        }
    }

    private static string[] CreateCachedSynchronizedReleasePayloadComponents(
        string cachePath,
        ModulePipelineRunState state)
    {
        var components = new List<string>();
        AddSynchronizedReleaseExactPayloadPath(components, "module", Path.Combine(cachePath, "module"));
        foreach (var artefact in ResolveSynchronizedReleasePayloadArtefacts(state))
        {
            components.Add($"artefact/{artefact.CacheKey}|identity");
            AddSynchronizedReleaseExactPayloadPath(
                components,
                $"artefact/{artefact.CacheKey}/payload",
                ResolveCachedSynchronizedReleasePayloadPath(
                    ResolveSynchronizedReleaseArtefactPayloadCacheEntry(cachePath, artefact),
                    artefact.IsDirectory));
            foreach (SynchronizedReleasePayloadEvidence evidence in artefact.Evidence)
            {
                AddSynchronizedReleaseExactPayloadPath(
                    components,
                    $"artefact/{artefact.CacheKey}/evidence/{evidence.CacheKey}",
                    ResolveCachedSynchronizedReleasePayloadPath(
                        ResolveSynchronizedReleaseArtefactEvidenceCacheEntry(cachePath, artefact, evidence),
                        directory: false));
            }
        }
        foreach (var lane in ResolveSynchronizedReleasePayloadLanes(state))
        {
            var release = lane.Execution.Result.Release;
            if (release is null)
                continue;
            components.Add($"package-lane/{lane.CacheKey}|identity");
            foreach (var project in ResolveSynchronizedReleasePayloadProjects(lane, release))
            {
                components.Add($"package-lane/{lane.CacheKey}/project/{project.CacheKey}|identity");
                foreach (var package in ResolveSynchronizedReleasePayloadFiles(
                             project,
                             project.Project.Packages,
                             "package"))
                {
                    AddSynchronizedReleaseExactPayloadPath(
                        components,
                        ResolveSynchronizedReleasePayloadComponentLabel(lane, project, package),
                        ResolveCachedSynchronizedReleasePayloadPath(
                            ResolveSynchronizedReleasePackageCacheEntry(
                                cachePath, lane, project, package),
                            directory: false));
                }
                foreach (var package in ResolveSynchronizedReleasePayloadFiles(
                             project,
                             project.Project.SymbolPackages,
                             "symbols"))
                {
                    AddSynchronizedReleaseExactPayloadPath(
                        components,
                        ResolveSynchronizedReleasePayloadComponentLabel(lane, project, package),
                        ResolveCachedSynchronizedReleasePayloadPath(
                            ResolveSynchronizedReleasePackageCacheEntry(
                                cachePath, lane, project, package),
                            directory: false));
                }
                if (!string.IsNullOrWhiteSpace(project.Project.ReleaseZipPath))
                {
                    var releaseZip = ResolveSynchronizedReleasePayloadFiles(
                        project,
                        new[] { project.Project.ReleaseZipPath! },
                        "release-zip")[0];
                    AddSynchronizedReleaseExactPayloadPath(
                        components,
                        ResolveSynchronizedReleasePayloadComponentLabel(lane, project, releaseZip),
                        ResolveCachedSynchronizedReleasePayloadPath(
                            ResolveSynchronizedReleasePackageCacheEntry(
                                cachePath, lane, project, releaseZip),
                            directory: false));
                }
            }
        }

        components.Sort(StringComparer.Ordinal);
        return components.ToArray();
    }

    private static void RestoreCachedSynchronizedReleasePayloadPaths(
        string cachePath,
        ModuleBuildResult buildResult,
        ModulePipelineRunState state)
    {
        RestoreSynchronizedReleaseDirectory(
            Path.Combine(cachePath, "module"),
            buildResult.StagingPath);
        foreach (var artefact in ResolveSynchronizedReleasePayloadArtefacts(state))
        {
            RestoreCachedSynchronizedReleasePayloadPath(
                ResolveSynchronizedReleaseArtefactPayloadCacheEntry(cachePath, artefact),
                artefact.Result.OutputPath,
                artefact.IsDirectory);
            foreach (SynchronizedReleasePayloadEvidence evidence in artefact.Evidence)
            {
                RestoreCachedSynchronizedReleasePayloadPath(
                    ResolveSynchronizedReleaseArtefactEvidenceCacheEntry(cachePath, artefact, evidence),
                    evidence.Path,
                    directory: false);
            }
        }
        foreach (var lane in ResolveSynchronizedReleasePayloadLanes(state))
        {
            var release = lane.Execution.Result.Release;
            if (release is null)
                continue;
            foreach (var project in ResolveSynchronizedReleasePayloadProjects(lane, release))
            {
                foreach (var package in ResolveSynchronizedReleasePayloadFiles(
                             project,
                             project.Project.Packages,
                             "package"))
                {
                    RestoreCachedSynchronizedReleasePayloadPath(
                        ResolveSynchronizedReleasePackageCacheEntry(
                            cachePath, lane, project, package),
                        project.Project.Packages[package.ItemIndex],
                        directory: false);
                }
                foreach (var package in ResolveSynchronizedReleasePayloadFiles(
                             project,
                             project.Project.SymbolPackages,
                             "symbols"))
                {
                    RestoreCachedSynchronizedReleasePayloadPath(
                        ResolveSynchronizedReleasePackageCacheEntry(
                            cachePath, lane, project, package),
                        project.Project.SymbolPackages[package.ItemIndex],
                        directory: false);
                }
                if (!string.IsNullOrWhiteSpace(project.Project.ReleaseZipPath))
                {
                    var releaseZip = ResolveSynchronizedReleasePayloadFiles(
                        project,
                        new[] { project.Project.ReleaseZipPath! },
                        "release-zip")[0];
                    RestoreCachedSynchronizedReleasePayloadPath(
                        ResolveSynchronizedReleasePackageCacheEntry(
                            cachePath, lane, project, releaseZip),
                        project.Project.ReleaseZipPath!,
                        directory: false);
                }
            }
        }
        state.ReleaseCoordinationResult = null;
    }

    private static void RestoreCachedSynchronizedReleasePayloadPath(
        string cacheEntryPath,
        string destinationPath,
        bool directory)
    {
        var cachedPath = ResolveCachedSynchronizedReleasePayloadPath(cacheEntryPath, directory);
        if (directory)
            RestoreSynchronizedReleaseDirectory(cachedPath, destinationPath);
        else
            RestoreSynchronizedReleaseFile(cachedPath, destinationPath);
    }

    private static void RestoreSynchronizedReleaseDirectory(string sourcePath, string destinationPath)
    {
        DeleteStaleSynchronizedReleaseRestorePaths(destinationPath);
        var temporaryPath = destinationPath + ".restore-" + Guid.NewGuid().ToString("N");
        Exception? operationFailure = null;
        try
        {
            CopySynchronizedReleaseDirectory(sourcePath, temporaryPath);
            if (Directory.Exists(destinationPath))
            {
                try
                {
                    ModuleFileSystemRetries.DeleteDirectoryWithRetries(destinationPath);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    throw new InvalidOperationException(
                        $"{PayloadRestoreFailure} Failed while deleting the previous destination '{destinationPath}'.",
                        ex);
                }
            }
            ModuleFileSystemRetries.MoveDirectoryWithRetries(
                temporaryPath,
                destinationPath,
                PayloadRestoreFailure);
        }
        catch (Exception ex)
        {
            operationFailure = ex;
            throw;
        }
        finally
        {
            if (Directory.Exists(temporaryPath))
            {
                ModuleFileSystemRetries.CleanupTemporaryPath(
                    temporaryPath,
                    operationFailure,
                    () => ModuleFileSystemRetries.DeleteDirectoryWithRetries(temporaryPath));
            }
        }
    }

    private static void RestoreSynchronizedReleaseFile(string sourcePath, string destinationPath)
    {
        var destinationDirectory = Path.GetDirectoryName(destinationPath);
        if (string.IsNullOrWhiteSpace(destinationDirectory))
        {
            throw new InvalidOperationException(
                $"Coordinated release payload destination '{destinationPath}' has no parent directory.");
        }

        Directory.CreateDirectory(destinationDirectory);
        DeleteStaleSynchronizedReleaseRestorePaths(destinationPath);
        var temporaryPath = destinationPath + ".restore-" + Guid.NewGuid().ToString("N");
        Exception? operationFailure = null;
        try
        {
            ModuleFileSystemRetries.RunFileSystemOperationWithRetries(
                () => File.Copy(sourcePath, temporaryPath, overwrite: true),
                PayloadRestoreFailure,
                $"copying cached file '{sourcePath}' to temporary path '{temporaryPath}'");
            if (File.Exists(destinationPath))
            {
                ModuleFileSystemRetries.RunFileSystemOperationWithRetries(
                    () => File.Delete(destinationPath),
                    PayloadRestoreFailure,
                    $"deleting previous destination file '{destinationPath}'");
            }
            ModuleFileSystemRetries.RunFileSystemOperationWithRetries(
                () => File.Move(temporaryPath, destinationPath),
                PayloadRestoreFailure,
                $"moving temporary file '{temporaryPath}' to '{destinationPath}'");
        }
        catch (Exception ex)
        {
            operationFailure = ex;
            throw;
        }
        finally
        {
            if (File.Exists(temporaryPath))
            {
                ModuleFileSystemRetries.CleanupTemporaryPath(
                    temporaryPath,
                    operationFailure,
                    () => ModuleFileSystemRetries.RunFileSystemOperationWithRetries(
                        () => File.Delete(temporaryPath),
                        PayloadRestoreFailure,
                        $"deleting temporary file '{temporaryPath}'"));
            }
        }
    }

    private static string ResolveCachedSynchronizedReleasePayloadPath(
        string cacheEntryPath,
        bool directory)
    {
        if (directory)
        {
            var directoryPath = Path.Combine(cacheEntryPath, "directory");
            if (!Directory.Exists(directoryPath))
                throw new InvalidOperationException($"Coordinated release payload cache '{directoryPath}' is missing.");
            return directoryPath;
        }

        var fileDirectory = Path.Combine(cacheEntryPath, "file");
        if (!Directory.Exists(fileDirectory))
            throw new InvalidOperationException($"Coordinated release payload cache '{fileDirectory}' is missing.");
        var files = Directory.GetFiles(fileDirectory);
        if (files.Length != 1)
        {
            throw new InvalidOperationException(
                $"Coordinated release payload cache '{fileDirectory}' must contain exactly one file.");
        }
        return files[0];
    }

    private static void AddSynchronizedReleaseExactPayloadPath(
        ICollection<string> components,
        string label,
        string path)
    {
        if (File.Exists(path))
        {
            components.Add($"{label}|file|{Path.GetFileName(path)}|{CreateSynchronizedReleaseFileFingerprint(path)}");
            return;
        }
        if (!Directory.Exists(path))
            throw new InvalidOperationException($"Coordinated release payload cache '{path}' is missing.");

        var records = Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories)
            .Select(file =>
                $"{PathNormalization.GetRelativePath(path, file).Replace('\\', '/')}|{CreateSynchronizedReleaseFileFingerprint(file)}")
            .OrderBy(static record => record, StringComparer.Ordinal)
            .ToArray();
        components.Add(records.Length == 0
            ? $"{label}|directory|empty"
            : $"{label}|directory|{CreateSynchronizedReleaseFingerprint(records)}");
    }

    private static string CreateSynchronizedReleaseFileFingerprint(string path)
        => ComputeSynchronizedReleaseFileHash(path);

    private static string ComputeSynchronizedReleaseFileHash(string path)
    {
        using var file = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        return ComputeSynchronizedReleaseStreamHash(file);
    }

    private static string ComputeSynchronizedReleaseStreamHash(Stream stream)
    {
        using var sha256 = SHA256.Create();
        return BitConverter.ToString(sha256.ComputeHash(stream))
            .Replace("-", string.Empty)
            .ToLowerInvariant();
    }

    private static string DescribeChangedSynchronizedReleaseComponents(
        IReadOnlyCollection<string>? expected,
        IReadOnlyCollection<string> actual)
    {
        if (expected is null || expected.Count == 0)
            return "stored source components are unavailable";

        var expectedByLabel = expected.ToDictionary(
            GetSynchronizedReleaseComponentLabel,
            static value => value,
            StringComparer.Ordinal);
        var actualByLabel = actual.ToDictionary(
            GetSynchronizedReleaseComponentLabel,
            static value => value,
            StringComparer.Ordinal);
        var changed = expectedByLabel.Keys
            .Union(actualByLabel.Keys, StringComparer.Ordinal)
            .Where(label =>
                !expectedByLabel.TryGetValue(label, out var expectedValue) ||
                !actualByLabel.TryGetValue(label, out var actualValue) ||
                !string.Equals(expectedValue, actualValue, StringComparison.Ordinal))
            .OrderBy(static label => label, StringComparer.Ordinal)
            .Take(5)
            .ToArray();

        return changed.Length == 0
            ? "source fingerprint changed"
            : $"changed component(s): {string.Join(", ", changed)}";
    }

    private static string GetSynchronizedReleaseComponentLabel(string record)
    {
        var separator = record.IndexOf('|');
        return separator < 0 ? record : record.Substring(0, separator);
    }
}
