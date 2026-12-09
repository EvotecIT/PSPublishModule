using System.Collections.Generic;
using System.IO;
using System.Linq;
using NuGet.Packaging;

namespace PowerForge;

public sealed partial class ModulePipelineRunner
{
    /// <summary>Rehydrates package results from a schema-5 cache and restores their exact files to the configured output paths.</summary>
    private ProjectBuildHostExecutionResult RestorePreparedPackageLane(
        ModulePipelinePlan plan,
        ModulePipelineRunState state,
        ProjectBuildConfiguration configuration,
        string configPath,
        string checkpointKey)
    {
        var checkpoint = state.SynchronizedReleaseCheckpoint!;
        var lane = checkpoint.Lanes.Single(candidate =>
            string.Equals(candidate.CheckpointKey, checkpointKey, StringComparison.OrdinalIgnoreCase));
        string cachePath = SynchronizedReleaseCheckpointStore.ResolveSynchronizedReleasePayloadCachePath(state);
        string laneKey = SynchronizedReleaseCheckpointStore.CreateSynchronizedReleaseFingerprint("payload-lane", checkpointKey.ToUpperInvariant());
        string projectsPath = SynchronizedReleaseCheckpointStore.ResolvePreparedCacheEntry(cachePath, $"package-lane/{laneKey}/project");
        var preparation = new ProjectBuildPreparationService(_logger).Prepare(
            configuration,
            Path.GetDirectoryName(configPath)!,
            planPath: null,
            new ProjectBuildRequestedActions
            {
                PlanOnly = true,
                Build = false,
                UpdateVersions = false,
                PublishNuget = false,
                PublishGitHub = false
            });
        string packageOutput = preparation.OutputPath ?? throw new InvalidOperationException(
            "ReusePreparedPackages requires an explicit package OutputPath or StagingPath.");
        string archiveOutput = preparation.ReleaseZipOutputPath ?? packageOutput;
        var release = new DotNetRepositoryReleaseResult
        {
            ResolvedVersion = lane.DefaultVersion,
            SourceCommitSha = checkpoint.PackageSourceCommitShas.TryGetValue(checkpointKey, out string? commit) ? commit : null
        };
        foreach (var version in lane.VersionsByProject)
            release.ResolvedVersionsByProject.Add(version.Key, version.Value);

        foreach (string projectPath in (Directory.Exists(projectsPath) ? Directory.EnumerateDirectories(projectsPath) : Array.Empty<string>())
                     .OrderBy(static path => path, StringComparer.Ordinal))
        {
            string[] packages = SynchronizedReleaseCheckpointStore.ReadPreparedPackageFiles(projectPath, "package");
            if (packages.Length == 0)
                throw new InvalidOperationException("ReusePreparedPackages requires a cached primary package for every release project.");
            using var reader = new PackageArchiveReader(packages[0]);
            string id = reader.NuspecReader.GetId();
            string version = reader.NuspecReader.GetVersion().ToNormalizedString();
            string projectKey = Path.GetFileName(projectPath);
            string projectName = lane.VersionsByProject.Keys.Single(name => string.Equals(
                SynchronizedReleaseCheckpointStore.CreateSynchronizedReleaseFingerprint("payload-project", name.ToUpperInvariant(), id.ToUpperInvariant()),
                projectKey, StringComparison.OrdinalIgnoreCase));
            if (!PackageVersionUtility.TryNormalizeExact(lane.VersionsByProject[projectName], out string expectedVersion) ||
                !string.Equals(version, expectedVersion, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"Prepared package '{id}' does not match its checkpoint version.");
            var project = new DotNetRepositoryProjectResult
            {
                ProjectName = projectName,
                PackageId = id,
                IsPackable = true,
                NewVersion = version
            };
            foreach (string package in packages)
                project.Packages.Add(SynchronizedReleaseCheckpointStore.RestorePreparedPackageFile(package, packageOutput));
            foreach (string symbols in SynchronizedReleaseCheckpointStore.ReadPreparedPackageFiles(projectPath, "symbols"))
                project.SymbolPackages.Add(SynchronizedReleaseCheckpointStore.RestorePreparedPackageFile(symbols, packageOutput));
            string[] archives = SynchronizedReleaseCheckpointStore.ReadPreparedPackageFiles(projectPath, "release-zip");
            if (archives.Length > 1)
                throw new InvalidOperationException($"Prepared project '{projectName}' has multiple release archives.");
            if (archives.Length == 1)
                project.ReleaseZipPath = SynchronizedReleaseCheckpointStore.RestorePreparedPackageFile(archives[0], archiveOutput);
            release.Projects.Add(project);
        }
        RestorePreparedPayloadFreeProjects(state, configuration, configPath, checkpointKey, laneKey, release);
        if (lane.VersionsByProject.Keys.Any(name => !release.Projects.Any(project =>
                string.Equals(project.ProjectName, name, StringComparison.OrdinalIgnoreCase))))
            throw new InvalidOperationException("A version-bearing project is missing from the prepared package identities.");

        // Cache-directory hashes are storage identities, not a NuGet dependency order.
        release.Projects = new DotNetRepositoryReleaseService(_logger)
            .SortProjectsForPublish(release.Projects.Where(static project => project.IsPackable).ToArray())
            .Concat(release.Projects.Where(static project => !project.IsPackable))
            .ToList();

        _logger.Info($"Reusing {release.Projects.Count} exact prepared package projects without rebuilding or signing: {configPath}");
        return new ProjectBuildHostExecutionResult
        {
            Success = true,
            ConfigPath = configPath,
            RootPath = preparation.RootPath,
            StagingPath = preparation.StagingPath,
            OutputPath = packageOutput,
            ReleaseZipOutputPath = archiveOutput,
            PlanOutputPath = preparation.PlanOutputPath,
            Result = new ProjectBuildResult { Success = true, Release = release }
        };
    }

    /// <summary>Resolves descriptor-free, non-packable identities through the normal read-only project plan.</summary>
    private void RestorePreparedPayloadFreeProjects(
        ModulePipelineRunState state,
        ProjectBuildConfiguration configuration,
        string configPath,
        string checkpointKey,
        string laneKey,
        DotNetRepositoryReleaseResult release)
    {
        var checkpoint = state.SynchronizedReleaseCheckpoint!;
        string prefix = $"package-lane/{laneKey}/project/";
        var remaining = checkpoint.PayloadComponents
            .Where(record => record.StartsWith(prefix, StringComparison.Ordinal) && record.EndsWith("|identity", StringComparison.Ordinal))
            .Select(record => record.Substring(prefix.Length, record.Length - prefix.Length - "|identity".Length))
            .Where(static key => !key.Contains('/'))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var project in release.Projects)
        {
            if (!remaining.Remove(SynchronizedReleaseCheckpointStore.CreateSynchronizedReleaseFingerprint("payload-project", project.ProjectName.ToUpperInvariant(), project.PackageId.ToUpperInvariant())))
                throw new InvalidOperationException("A prepared package project is missing from the persisted identity set.");
        }
        if (remaining.Count == 0)
            return;

        var planned = _packageBuildExecutor(new ProjectBuildHostRequest
        {
            ConfigPath = configPath,
            ExecuteBuild = false,
            PlanOnly = true,
            UpdateVersions = false,
            Build = false,
            PublishNuget = false,
            PublishGitHub = false
        }, configuration, configPath);
        if (!planned.Success || planned.Result.Release is not { Success: true, IsPlan: true } metadata)
            throw new InvalidOperationException("Prepared payload-free project metadata could not be resolved through a read-only plan.");
        foreach (var project in metadata.Projects.Where(static project => !project.IsPackable))
        {
            string key = SynchronizedReleaseCheckpointStore.CreateSynchronizedReleaseFingerprint("payload-project", project.ProjectName.ToUpperInvariant(), project.PackageId.ToUpperInvariant());
            if (!remaining.Remove(key))
                continue;
            // Native checkpoints omit versions for non-packable projects. Older/custom
            // producers may retain one; preserve it when present without requiring it.
            release.ResolvedVersionsByProject.TryGetValue(project.ProjectName, out string? version);
            release.Projects.Add(new DotNetRepositoryProjectResult
            {
                ProjectName = project.ProjectName,
                PackageId = project.PackageId,
                CsprojPath = project.CsprojPath,
                IsPackable = false,
                NewVersion = version
            });
        }
        if (remaining.Count != 0)
            throw new InvalidOperationException($"Prepared package lane '{checkpointKey}' has identities without matching payloads or non-packable project metadata.");
    }
}
