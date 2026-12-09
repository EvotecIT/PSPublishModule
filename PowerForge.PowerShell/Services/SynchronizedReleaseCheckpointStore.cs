using System.Collections.Generic;
using System.IO;
using System.Linq;
using static PowerForge.ModulePipelineRunner;

namespace PowerForge;

internal static partial class SynchronizedReleaseCheckpointStore
{
    internal static string[] ResolveSynchronizedReleaseLaneKeys(ModulePipelinePlan plan)
    {
        var keys = new List<string>();
        foreach (var segment in plan.ProjectBuilds ?? Array.Empty<ConfigurationProjectBuildSegment>())
        {
            if (segment?.Configuration is null)
                continue;

            var reference = segment.Configuration;
            var laneLabel = reference.Name ?? ResolvePackageBuildPath(plan.ProjectRoot, reference.ConfigPath);
            keys.Add(ResolveSynchronizedReleaseLaneKey(
                plan,
                ReleaseVersionSource.ProjectBuild,
                segment,
                laneLabel));
        }

        foreach (var segment in plan.PackageBuilds ?? Array.Empty<ConfigurationPackageBuildSegment>())
        {
            if (segment?.Configuration is null)
                continue;

            var packageBuild = segment.Configuration;
            var laneLabel = packageBuild.Name ?? Path.Combine(plan.ProjectRoot, "module.packagebuild.inline.json");
            keys.Add(ResolveSynchronizedReleaseLaneKey(
                plan,
                ReleaseVersionSource.PackageBuild,
                segment,
                laneLabel));
        }

        return keys
            .OrderBy(static key => key, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    internal static void ApplySynchronizedReleaseCheckpointVersion(
        ModulePipelinePlan plan,
        ModulePipelineRunState state,
        ReleaseVersionSource source,
        string laneLabel,
        string checkpointKey,
        ProjectBuildConfiguration configuration)
    {
        var checkpoint = state.SynchronizedReleaseCheckpoint;
        if (checkpoint is null)
        {
            return;
        }

        var lane = checkpoint.Lanes.FirstOrDefault(candidate =>
            candidate.Source == source &&
            string.Equals(candidate.CheckpointKey, checkpointKey, StringComparison.OrdinalIgnoreCase));
        if (lane is null)
        {
            if (state.IsResumingSynchronizedRelease &&
                checkpoint.AttemptedLanes.Contains(checkpointKey, StringComparer.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(
                    $"The incomplete coordinated release records an interrupted {source} lane '{laneLabel}' without exact version state. Delete the checkpoint only if that release should be abandoned.");
            }
            return;
        }

        configuration.ExpectedVersion = lane.DefaultVersion;
        configuration.ExpectedVersionMap ??= new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in lane.VersionsByProject)
            configuration.ExpectedVersionMap[entry.Key] = entry.Value;
    }

    internal static string ResolveSynchronizedReleaseLaneKey(
        ModulePipelinePlan plan,
        ReleaseVersionSource source,
        object segment,
        string laneLabel)
    {
        var index = segment switch
        {
            ConfigurationProjectBuildSegment projectBuild => Array.IndexOf(plan.ProjectBuilds, projectBuild),
            ConfigurationPackageBuildSegment packageBuild => Array.IndexOf(plan.PackageBuilds, packageBuild),
            _ => -1
        };
        if (index < 0)
        {
            throw new InvalidOperationException(
                $"Package lane '{laneLabel}' is not present in the active module pipeline plan.");
        }

        return CreateSynchronizedReleaseFingerprint(
            "Lane",
            source.ToString(),
            index.ToString(),
            laneLabel);
    }

    internal static void RecordSynchronizedReleaseLaneCheckpoint(
        ModulePipelineRunState state,
        ReleaseVersionSource source,
        string laneLabel,
        string checkpointKey,
        ProjectBuildHostExecutionResult result)
    {
        var checkpoint = state.SynchronizedReleaseCheckpoint;
        if (checkpoint is null || !HasCheckpointableReleaseVersions(result))
            return;

        EnsureSynchronizedReleaseLaneIsPlanned(checkpoint, checkpointKey);
        if (!checkpoint.AttemptedLanes.Contains(checkpointKey, StringComparer.OrdinalIgnoreCase))
        {
            checkpoint.AttemptedLanes = checkpoint.AttemptedLanes
                .Append(checkpointKey)
                .OrderBy(static key => key, StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }

        var updatedLane = CreateSynchronizedReleaseLaneCheckpoint(
            source,
            laneLabel,
            checkpointKey,
            result);
        var existingIndex = Array.FindIndex(
            checkpoint.Lanes,
            lane => lane.Source == source &&
                    string.Equals(lane.CheckpointKey, checkpointKey, StringComparison.OrdinalIgnoreCase));
        if (existingIndex >= 0)
        {
            var existingLane = checkpoint.Lanes[existingIndex];
            if (!SynchronizedReleaseLaneVersionsEqual(existingLane, updatedLane))
            {
                throw new InvalidOperationException(
                    $"Package lane '{laneLabel}' resolved versions that do not match incomplete coordinated release {checkpoint.Version}.");
            }
            return;
        }

        checkpoint.Lanes = checkpoint.Lanes
            .Append(updatedLane)
            .OrderBy(static lane => lane.Source)
            .ThenBy(static lane => lane.Label, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        SaveSynchronizedReleaseCheckpoint(state);
    }

    internal static void MarkSynchronizedReleaseLaneAttempted(
        ModulePipelineRunState state,
        string checkpointKey)
    {
        var checkpoint = state.SynchronizedReleaseCheckpoint;
        if (checkpoint is null)
            return;

        EnsureSynchronizedReleaseLaneIsPlanned(checkpoint, checkpointKey);
        if (checkpoint.AttemptedLanes.Contains(checkpointKey, StringComparer.OrdinalIgnoreCase))
            return;

        checkpoint.AttemptedLanes = checkpoint.AttemptedLanes
            .Append(checkpointKey)
            .OrderBy(static key => key, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        SaveSynchronizedReleaseCheckpoint(state);
    }

    private static void EnsureSynchronizedReleaseLaneIsPlanned(
        SynchronizedReleaseCheckpoint checkpoint,
        string checkpointKey)
    {
        if (!checkpoint.PlannedLanes.Contains(checkpointKey, StringComparer.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                "A coordinated release package lane does not match the initialized checkpoint.");
        }
    }

    internal static bool ShouldUseSynchronizedReleaseCheckpoint(
        ModulePipelinePlan plan,
        ModulePipelineRunState state)
        => plan.Release?.Configuration?.SynchronizeModuleVersion == true &&
           state.PlannedSynchronizedOperationCount > 0;

    internal static bool ShouldSkipSynchronizedReleaseOperation(
        ModulePipelineRunState state,
        string operationKey)
        => state.SynchronizedReleaseCheckpoint is not null &&
           state.SynchronizedReleaseCheckpoint.CompletedOperations.Contains(
               operationKey,
               StringComparer.OrdinalIgnoreCase);

    internal static bool WasSynchronizedReleaseOperationAttempted(
        ModulePipelineRunState state,
        string operationKey)
        => state.SynchronizedReleaseCheckpoint is not null &&
           (state.SynchronizedReleaseCheckpoint.AttemptedOperations.Contains(
                operationKey,
                StringComparer.OrdinalIgnoreCase) ||
            state.SynchronizedReleaseCheckpoint.CompletedOperations.Contains(
                operationKey,
                StringComparer.OrdinalIgnoreCase));

    internal static void MarkSynchronizedReleaseOperationAttempted(
        ILogger logger,
        ModulePipelineRunState state,
        string operationKey,
        string destination,
        string? galleryPayloadHash = null,
        bool uploadDestinationVerified = false)
    {
        var checkpoint = state.SynchronizedReleaseCheckpoint;
        if (checkpoint is null)
            return;

        EnsureSynchronizedReleaseOperationIsPlanned(checkpoint, operationKey);
        if (checkpoint.RepositoryUploadPayloads.TryGetValue(operationKey, out string? previousHash) &&
            (!uploadDestinationVerified || !string.Equals(previousHash, galleryPayloadHash, StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidOperationException("The prepared package or its publication destination differs from the earlier upload attempt.");
        }
        if (uploadDestinationVerified)
            checkpoint.RepositoryUploadPayloads[operationKey] = galleryPayloadHash;
        if (!checkpoint.AttemptedOperations.Contains(operationKey, StringComparer.OrdinalIgnoreCase))
        {
            checkpoint.AttemptedOperations = checkpoint.AttemptedOperations
                .Append(operationKey)
                .OrderBy(static value => value, StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }
        checkpoint.OperationAttempts.TryGetValue(operationKey, out int attempts);
        checkpoint.OperationAttempts[operationKey] = attempts + 1;
        SaveSynchronizedReleaseCheckpoint(state);
        state.CoordinatedOperationsAttemptedThisRun.Add(operationKey);
        AppendCoordinatedReleaseLog(logger, state, $"{destination} · attempt {attempts + 1} started.");
    }

    internal static void MarkSynchronizedReleaseRemoteSideEffectObserved(ModulePipelineRunState state)
    {
        var checkpoint = state.SynchronizedReleaseCheckpoint;
        if (checkpoint is null || checkpoint.AuxiliaryRemoteSideEffectsObserved)
            return;

        checkpoint.AuxiliaryRemoteSideEffectsObserved = true;
        SaveSynchronizedReleaseCheckpoint(state);
    }

    internal static void MarkSynchronizedReleaseOperationCompleted(
        ILogger logger,
        ModulePipelineRunState state,
        string operationKey,
        IReadOnlyCollection<SynchronizedGitHubReleaseCheckpoint>? gitHubReleases = null,
        string? destination = null)
    {
        var checkpoint = state.SynchronizedReleaseCheckpoint;
        if (checkpoint is null)
            return;

        EnsureSynchronizedReleaseOperationIsPlanned(checkpoint, operationKey);
        var releaseStateChanged = false;
        foreach (var release in gitHubReleases ?? Array.Empty<SynchronizedGitHubReleaseCheckpoint>())
        {
            if (release.ReleaseId <= 0 ||
                string.IsNullOrWhiteSpace(release.Owner) ||
                string.IsNullOrWhiteSpace(release.Repository) ||
                string.IsNullOrWhiteSpace(release.TagName) ||
                !string.Equals(release.OperationKey, operationKey, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(
                    "A coordinated GitHub release identity is incomplete or belongs to a different publish operation.");
            }

            var identity = CreateSynchronizedGitHubReleaseCheckpointIdentity(release);
            if (checkpoint.GitHubReleases.Any(existing =>
                    string.Equals(
                        CreateSynchronizedGitHubReleaseCheckpointIdentity(existing),
                        identity,
                        StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            checkpoint.GitHubReleases = checkpoint.GitHubReleases
                .Append(release)
                .OrderBy(static value => value.OperationKey, StringComparer.OrdinalIgnoreCase)
                .ThenBy(static value => value.Owner, StringComparer.OrdinalIgnoreCase)
                .ThenBy(static value => value.Repository, StringComparer.OrdinalIgnoreCase)
                .ThenBy(static value => value.TagName, StringComparer.OrdinalIgnoreCase)
                .ThenBy(static value => value.ReleaseId)
                .ToArray();
            releaseStateChanged = true;
        }

        if (!checkpoint.AttemptedOperations.Contains(operationKey, StringComparer.OrdinalIgnoreCase))
        {
            checkpoint.AttemptedOperations = checkpoint.AttemptedOperations
                .Append(operationKey)
                .OrderBy(static value => value, StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }
        if (checkpoint.CompletedOperations.Contains(operationKey, StringComparer.OrdinalIgnoreCase))
        {
            if (releaseStateChanged)
                SaveSynchronizedReleaseCheckpoint(state);
            return;
        }

        checkpoint.CompletedOperations = checkpoint.CompletedOperations
            .Append(operationKey)
            .OrderBy(static value => value, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        SaveSynchronizedReleaseCheckpoint(state);
        AppendCoordinatedReleaseLog(logger, state, (destination ?? "Release operation") + " · completed.");
    }

    private static void EnsureSynchronizedReleaseOperationIsPlanned(
        SynchronizedReleaseCheckpoint checkpoint,
        string operationKey)
    {
        if (!checkpoint.PlannedOperations.Contains(operationKey, StringComparer.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                "A coordinated release publish operation does not match the initialized checkpoint.");
        }
    }

    internal static void CompleteSynchronizedReleaseCheckpoint(ILogger logger, ModulePipelineRunState state)
    {
        var checkpoint = state.SynchronizedReleaseCheckpoint;
        var path = state.SynchronizedReleaseCheckpointPath;
        if (checkpoint is null || string.IsNullOrWhiteSpace(path))
            return;

        var complete = checkpoint.PlannedOperations.All(operation =>
            checkpoint.CompletedOperations.Contains(operation, StringComparer.OrdinalIgnoreCase));
        if (!complete)
            return;

        if (File.Exists(path))
            File.Delete(path);
        var temporaryPath = path + ".tmp";
        if (File.Exists(temporaryPath))
            File.Delete(temporaryPath);
        var payloadCachePath = ResolveSynchronizedReleasePayloadCachePath(path!);
        if (Directory.Exists(payloadCachePath))
        {
            try
            {
                ModuleFileSystemRetries.DeleteDirectoryWithRetries(payloadCachePath);
            }
            catch (Exception ex)
            {
                logger.Warn($"Failed to delete completed coordinated release payload cache '{payloadCachePath}': {ex.Message}");
            }
        }
        DeleteEmptySynchronizedReleaseCheckpointDirectories(path!);
        state.SynchronizedReleaseCheckpoint = null;
        ReportCoordinatedReleaseStatus(logger, state, ReleaseStatusKind.Success, "Coordinated release",
            $"Coordinated release {checkpoint.Version} completed.");
    }

    private static SynchronizedReleaseLaneCheckpoint CreateSynchronizedReleaseLaneCheckpoint(
        ReleaseVersionSource source,
        string laneLabel,
        string checkpointKey,
        ProjectBuildHostExecutionResult result)
    {
        var release = result.Result.Release ?? throw new InvalidOperationException(
            $"Package lane '{laneLabel}' did not return release version details.");
        var versions = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var project in release.Projects)
        {
            var projectVersion = ResolveExactSynchronizedReleaseProjectVersion(release, project);
            if (string.IsNullOrWhiteSpace(projectVersion))
            {
                if (project.IsPackable)
                {
                    throw new InvalidOperationException(
                        $"Package lane '{laneLabel}' did not return exact version state for project '{ResolveSynchronizedReleaseProjectLabel(project)}'.");
                }

                continue;
            }

            if (!string.IsNullOrWhiteSpace(project.ProjectName))
                versions[project.ProjectName.Trim()] = projectVersion!;
        }

        var defaultVersionCandidate = string.IsNullOrWhiteSpace(release.ResolvedVersion)
            ? versions.Values.FirstOrDefault()
            : release.ResolvedVersion;
        if (!PackageVersionUtility.TryNormalizeExact(defaultVersionCandidate, out var defaultVersion))
        {
            throw new InvalidOperationException(
                $"Package lane '{laneLabel}' did not return an exact release version.");
        }

        return new SynchronizedReleaseLaneCheckpoint
        {
            Source = source,
            Label = laneLabel,
            CheckpointKey = checkpointKey,
            DefaultVersion = defaultVersion,
            VersionsByProject = versions
        };
    }

    private static bool HasCheckpointableReleaseVersions(ProjectBuildHostExecutionResult result)
    {
        var release = result.Result.Release;
        if (release is null)
            return false;

        if ((!string.IsNullOrWhiteSpace(release.ResolvedVersion) &&
             !PackageVersionUtility.TryNormalizeExact(release.ResolvedVersion, out _)) ||
            release.ResolvedVersionsByProject.Any(static entry =>
                !string.IsNullOrWhiteSpace(entry.Key) &&
                !PackageVersionUtility.TryNormalizeExact(entry.Value, out _)))
        {
            return false;
        }

        var participatingProjects = release.Projects
            .Where(static project => project.IsPackable)
            .ToArray();
        if (participatingProjects.Length == 0)
            return PackageVersionUtility.TryNormalizeExact(release.ResolvedVersion, out _);

        return participatingProjects.All(project =>
            (!string.IsNullOrWhiteSpace(project.ProjectName) || !string.IsNullOrWhiteSpace(project.PackageId)) &&
            !string.IsNullOrWhiteSpace(ResolveExactSynchronizedReleaseProjectVersion(release, project)));
    }

    private static string? ResolveExactSynchronizedReleaseProjectVersion(
        DotNetRepositoryReleaseResult release,
        DotNetRepositoryProjectResult project)
    {
        string? version = null;
        if (!string.IsNullOrWhiteSpace(project.ProjectName) &&
            release.ResolvedVersionsByProject.TryGetValue(project.ProjectName, out var projectVersion))
        {
            version = projectVersion;
        }
        else if (!string.IsNullOrWhiteSpace(project.PackageId) &&
                 release.ResolvedVersionsByProject.TryGetValue(project.PackageId, out var packageVersion))
        {
            version = packageVersion;
        }
        else
        {
            version = project.NewVersion;
        }

        return PackageVersionUtility.TryNormalizeExact(version, out var normalizedVersion)
            ? normalizedVersion
            : null;
    }

    private static string ResolveSynchronizedReleaseProjectLabel(DotNetRepositoryProjectResult project)
        => !string.IsNullOrWhiteSpace(project.ProjectName)
            ? project.ProjectName.Trim()
            : !string.IsNullOrWhiteSpace(project.PackageId)
                ? project.PackageId.Trim()
                : "<unknown>";

    private static bool SynchronizedReleaseLaneVersionsEqual(
        SynchronizedReleaseLaneCheckpoint first,
        SynchronizedReleaseLaneCheckpoint second)
    {
        if (!string.Equals(first.DefaultVersion, second.DefaultVersion, StringComparison.OrdinalIgnoreCase) ||
            first.VersionsByProject.Count != second.VersionsByProject.Count)
        {
            return false;
        }

        foreach (var entry in first.VersionsByProject)
        {
            if (!second.VersionsByProject.TryGetValue(entry.Key, out var otherVersion) ||
                !string.Equals(entry.Value, otherVersion, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        return true;
    }

    internal static string? NormalizeCheckpointValue(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value!.Trim();
}
