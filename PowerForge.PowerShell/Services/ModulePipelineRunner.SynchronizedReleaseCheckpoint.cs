using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace PowerForge;

public sealed partial class ModulePipelineRunner
{
    private void RestoreSynchronizedReleaseCheckpoint(
        ModulePipelinePlan plan,
        ModulePipelineRunState state)
    {
        var path = ResolveSynchronizedReleaseCheckpointPath(plan);
        if (HasSynchronizedReleaseCheckpointArchiveTransaction(path))
        {
            ArchiveSynchronizedReleaseCheckpoint(
                path,
                "Recovered an interrupted archive operation.");
        }
        var checkpointExists = HasSynchronizedReleaseCheckpoint(path);
        var shouldUseCheckpoint = ShouldUseSynchronizedReleaseCheckpoint(plan, state);
        var release = plan.Release?.Configuration;
        if (checkpointExists && shouldUseCheckpoint && release?.RestartRelease == true)
        {
            state.SynchronizedReleaseCheckpointPath = path;
            ArchiveSynchronizedReleaseCheckpoint(
                path,
                "RestartRelease was requested.");
            return;
        }
        var sourceMutatingGate = plan.GateMode is ConfigurationGateMode.Manifest or
            ConfigurationGateMode.Documentation or
            ConfigurationGateMode.Build;
        var inspectSourceMutatingGateCheckpoint = checkpointExists && sourceMutatingGate;
        if (!shouldUseCheckpoint && !inspectSourceMutatingGateCheckpoint)
        {
            if (plan.GateMode is ConfigurationGateMode.Manifest or
                ConfigurationGateMode.Documentation or
                ConfigurationGateMode.Build)
            {
                return;
            }
            if (!checkpointExists)
                return;
        }

        state.SynchronizedReleaseCheckpointPath = path;
        if (!checkpointExists)
            return;

        var checkpointRead = ReadSynchronizedReleaseCheckpoint(path);
        var checkpoint = checkpointRead.Checkpoint;

        if (!shouldUseCheckpoint && !sourceMutatingGate)
        {
            if (IsResettableSynchronizedReleaseCheckpoint(checkpoint, path))
            {
                DeleteResettableSynchronizedReleaseCheckpoint(
                    path,
                    "because release synchronization changed before any publish operation or remote side effect started");
                return;
            }

            throw new InvalidOperationException(
                $"Coordinated release configuration no longer matches incomplete checkpoint '{path}'. Restore synchronization and publishing or delete the checkpoint only if that release should be abandoned.");
        }

        if (sourceMutatingGate)
        {
            if (IsResettableSynchronizedReleaseCheckpoint(checkpoint, path))
            {
                DeleteResettableSynchronizedReleaseCheckpoint(
                    path,
                    $"before running the {plan.GateMode} gate because no publish operation or remote side effect had started");
                return;
            }

            throw new InvalidOperationException(
                $"Gate mode {plan.GateMode} cannot run while coordinated release checkpoint '{path}' is incomplete because it may mutate release-bound source files. Resume or explicitly abandon the coordinated release before running this gate.");
        }

        if (release is { ResumeIncompleteRelease: false, ReusePreparedPackages: false } &&
            GetReleaseCheckpointIdentityChange(plan, release, checkpoint) is { } identityChange)
        {
            ArchiveSynchronizedReleaseCheckpoint(path, identityChange);
            return;
        }

        try
        {
            ValidateSynchronizedReleaseCheckpoint(plan, checkpoint, path);
        }
        catch (InvalidOperationException) when (IsResettableSynchronizedReleaseCheckpoint(checkpoint, path))
        {
            DeleteResettableSynchronizedReleaseCheckpoint(
                path,
                "because release configuration changed before any publish operation or remote side effect started");
            return;
        }

        if (checkpointRead.TemporaryPath is not null)
        {
            PromoteSynchronizedReleaseCheckpointFile(checkpointRead.TemporaryPath, path);
            _logger.Info("Recovered a newer coordinated release checkpoint.");
            _logger.Verbose($"Recovered checkpoint: {checkpointRead.TemporaryPath}");
        }

        state.SynchronizedReleaseCheckpoint = checkpoint;
        state.IsResumingSynchronizedRelease = true;
        var versionDescription = string.IsNullOrWhiteSpace(checkpoint.Version)
            ? "pending version resolution"
            : checkpoint.Version;
        ReportCoordinatedReleaseStatus(state, ReleaseStatusKind.Info, "Coordinated release",
            $"Resuming coordinated release {versionDescription}. · {DescribeReleaseProgress(plan, checkpoint)}");
        foreach (var failure in checkpoint.OperationFailures.Where(entry =>
                     !checkpoint.CompletedOperations.Contains(entry.Key, StringComparer.OrdinalIgnoreCase)).Select(entry => entry.Value))
        {
            const int consoleExcerptLength = 180;
            string excerpt = failure.Message.Length <= consoleExcerptLength
                ? failure.Message
                : failure.Message.Substring(0, consoleExcerptLength - 3) + "...";
            AppendCoordinatedReleaseLog(state, $"{failure.Destination} · Last attempt failed: {failure.Message}");
            _logger.ReleaseStatus(ReleaseStatusKind.Warning, failure.Destination,
                $"Last attempt failed: {excerpt} · continuing from the checkpoint.");
        }
        _logger.Verbose($"Resume checkpoint: {path}");
    }

    private void InitializeSynchronizedReleaseCheckpoint(
        ModulePipelinePlan plan,
        ModulePipelineRunState state)
    {
        if (!ShouldUseSynchronizedReleaseCheckpoint(plan, state))
            return;

        var synchronizedVersion = ModulePathTokenFormatter.FormatVersionWithPreRelease(
            plan.ResolvedVersion,
            plan.PreRelease);
        if (!PackageVersionUtility.TryNormalizeExact(synchronizedVersion, out var normalizedVersion))
        {
            throw new InvalidOperationException(
                $"Coordinated release version '{synchronizedVersion}' is not a valid exact package version.");
        }

        PrepareSynchronizedReleaseCheckpoint(plan, state);
        var checkpoint = state.SynchronizedReleaseCheckpoint ?? throw new InvalidOperationException(
            "Coordinated release checkpoint was not prepared before version synchronization.");
        if (!string.IsNullOrWhiteSpace(checkpoint.Version) &&
            !string.Equals(checkpoint.Version, normalizedVersion, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"The resumed package build resolved version '{normalizedVersion}', but the coordinated release checkpoint requires '{checkpoint.Version}'.");
        }

        checkpoint.Version = normalizedVersion;
        CaptureRequestedCoordinatedVersion(plan, state, checkpoint);
        foreach (var candidate in state.ReleaseVersionCandidates)
        {
            RecordSynchronizedReleaseLaneCheckpoint(
                state,
                candidate.Source,
                candidate.Label,
                candidate.CheckpointKey,
                candidate.Result);
        }

        if (checkpoint.Lanes.Length == 0)
        {
            throw new InvalidOperationException(
                "A coordinated release checkpoint could not be finalized because no release-source version result was available.");
        }

        SaveSynchronizedReleaseCheckpoint(state);
    }

    private void PrepareSynchronizedReleaseCheckpoint(
        ModulePipelinePlan plan,
        ModulePipelineRunState state)
    {
        if (!ShouldUseSynchronizedReleaseCheckpoint(plan, state) ||
            state.SynchronizedReleaseCheckpoint is not null)
        {
            return;
        }

        var release = plan.Release!.Configuration;
        var plannedOperations = ResolvePlannedSynchronizedPublishOperationKeys(plan);
        var checkpoint = new SynchronizedReleaseCheckpoint
        {
            ModuleName = plan.ModuleName,
            ReleaseSource = release.VersionSource,
            PrimaryProject = NormalizeCheckpointValue(release.PrimaryProject),
            PlannedOperations = plannedOperations
                .OrderBy(static operation => operation, StringComparer.OrdinalIgnoreCase)
                .ToArray(),
            PlannedLanes = ResolveSynchronizedReleaseLaneKeys(plan),
            OperationFingerprints = ResolveSynchronizedReleaseOperationFingerprints(plan),
            CreatedUtc = DateTimeOffset.UtcNow,
            SourceCommitSha = plan.SourceCommitSha
        };

        state.SynchronizedReleaseCheckpoint = checkpoint;
        state.SynchronizedReleaseCheckpointPath ??= ResolveSynchronizedReleaseCheckpointPath(plan);
        SaveSynchronizedReleaseCheckpoint(state);
        _logger.Verbose($"Coordinated release checkpoint created at '{state.SynchronizedReleaseCheckpointPath}'.");
    }

    private static string[] ResolveSynchronizedReleaseLaneKeys(ModulePipelinePlan plan)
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

    private static void ApplySynchronizedReleaseCheckpointVersion(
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

    private static string ResolveSynchronizedReleaseLaneKey(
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

    private void RecordSynchronizedReleaseLaneCheckpoint(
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

    private void MarkSynchronizedReleaseLaneAttempted(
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

    private string[] ResolvePlannedSynchronizedPublishOperationKeys(ModulePipelinePlan plan)
    {
        if (plan.Release?.Configuration?.SynchronizeModuleVersion != true ||
            plan.GateMode is ConfigurationGateMode.Manifest or ConfigurationGateMode.Documentation or ConfigurationGateMode.Build)
        {
            return Array.Empty<string>();
        }

        var operations = ResolveSynchronizedReleasePublishOperationKeys(plan);
        return operations.Length > 0 && plan.Changelog is not null
            ? operations.Append(ChangelogOperationKey).ToArray()
            : operations;
    }

    private static bool ShouldUseSynchronizedReleaseCheckpoint(
        ModulePipelinePlan plan,
        ModulePipelineRunState state)
        => plan.Release?.Configuration?.SynchronizeModuleVersion == true &&
           state.PlannedSynchronizedOperationCount > 0;

    private static bool ShouldSkipSynchronizedReleaseOperation(
        ModulePipelineRunState state,
        string operationKey)
        => state.SynchronizedReleaseCheckpoint is not null &&
           state.SynchronizedReleaseCheckpoint.CompletedOperations.Contains(
               operationKey,
               StringComparer.OrdinalIgnoreCase);

    private static bool WasSynchronizedReleaseOperationAttempted(
        ModulePipelineRunState state,
        string operationKey)
        => state.SynchronizedReleaseCheckpoint is not null &&
           (state.SynchronizedReleaseCheckpoint.AttemptedOperations.Contains(
                operationKey,
                StringComparer.OrdinalIgnoreCase) ||
            state.SynchronizedReleaseCheckpoint.CompletedOperations.Contains(
                operationKey,
                StringComparer.OrdinalIgnoreCase));

    private void MarkSynchronizedReleaseOperationAttempted(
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
        AppendCoordinatedReleaseLog(state, $"{destination} · attempt {attempts + 1} started.");
    }

    private void MarkSynchronizedReleaseRemoteSideEffectObserved(ModulePipelineRunState state)
    {
        var checkpoint = state.SynchronizedReleaseCheckpoint;
        if (checkpoint is null || checkpoint.AuxiliaryRemoteSideEffectsObserved)
            return;

        checkpoint.AuxiliaryRemoteSideEffectsObserved = true;
        SaveSynchronizedReleaseCheckpoint(state);
    }

    private void MarkSynchronizedReleaseOperationCompleted(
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
        AppendCoordinatedReleaseLog(state, (destination ?? "Release operation") + " · completed.");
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

    private void CompleteSynchronizedReleaseCheckpoint(ModulePipelineRunState state)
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
                DeleteDirectoryWithRetries(payloadCachePath);
            }
            catch (Exception ex)
            {
                _logger.Warn($"Failed to delete completed coordinated release payload cache '{payloadCachePath}': {ex.Message}");
            }
        }
        DeleteEmptySynchronizedReleaseCheckpointDirectories(path!);
        state.SynchronizedReleaseCheckpoint = null;
        ReportCoordinatedReleaseStatus(state, ReleaseStatusKind.Success, "Coordinated release",
            $"Coordinated release {checkpoint.Version} completed.");
    }

    private static SynchronizedReleaseLaneCheckpoint CreateSynchronizedReleaseLaneCheckpoint(
        ReleaseVersionCandidate candidate)
        => CreateSynchronizedReleaseLaneCheckpoint(
            candidate.Source,
            candidate.Label,
            candidate.CheckpointKey,
            candidate.Result);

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

    private void ValidateSynchronizedReleaseCheckpoint(
        ModulePipelinePlan plan,
        SynchronizedReleaseCheckpoint checkpoint,
        string path)
    {
        var release = plan.Release!.Configuration;
        if (checkpoint.PlannedOperations is null ||
            checkpoint.PlannedOperations.Length == 0 ||
            checkpoint.AttemptedOperations is null ||
            checkpoint.CompletedOperations is null ||
            checkpoint.OperationFingerprints is null ||
            checkpoint.OperationFingerprints.Length == 0 ||
            checkpoint.SourceFingerprint is null ||
            checkpoint.SourceComponents is null ||
            checkpoint.PayloadFingerprint is null ||
            checkpoint.PayloadComponents is null ||
            checkpoint.PlannedLanes is null ||
            checkpoint.PlannedLanes.Length == 0 ||
            checkpoint.AttemptedLanes is null ||
            checkpoint.Lanes is null ||
            checkpoint.GitHubReleases is null ||
            !HasValidOperationDiagnostics(checkpoint) ||
            checkpoint.NuGetPackageCounts is null ||
            checkpoint.NuGetPackageCounts.Any(entry => entry.Value < 0 ||
                !checkpoint.CompletedOperations.Contains(entry.Key, StringComparer.OrdinalIgnoreCase)) ||
            checkpoint.Lanes.Any(static lane =>
                lane is null ||
                string.IsNullOrWhiteSpace(lane.Label) ||
                string.IsNullOrWhiteSpace(lane.CheckpointKey) ||
                !PackageVersionUtility.TryNormalizeExact(lane.DefaultVersion, out _) ||
                lane.VersionsByProject is null ||
                lane.VersionsByProject.Any(static entry =>
                    string.IsNullOrWhiteSpace(entry.Key) ||
                    !PackageVersionUtility.TryNormalizeExact(entry.Value, out _))))
        {
            throw new InvalidOperationException(
                $"Coordinated release checkpoint '{path}' is incomplete or invalid. Delete it only if the incomplete release should be abandoned.");
        }

        var planned = ResolvePlannedSynchronizedPublishOperationKeys(plan)
            .OrderBy(static operation => operation, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var storedPlanned = checkpoint.PlannedOperations
            .OrderBy(static operation => operation, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var currentOperations = ResolveSynchronizedReleaseOperationFingerprints(plan);
        var storedOperations = checkpoint.OperationFingerprints
            .OrderBy(static fingerprint => fingerprint, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var currentLanes = ResolveSynchronizedReleaseLaneKeys(plan);
        var storedLanes = checkpoint.PlannedLanes
            .OrderBy(static key => key, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var hasExactVersion = PackageVersionUtility.TryNormalizeExact(checkpoint.Version, out _);
        var hasBoundPayload = IsValidSynchronizedReleaseFingerprintState(
                                  checkpoint.SourceFingerprint,
                                  checkpoint.SourceComponents) &&
                              IsValidSynchronizedReleaseFingerprintState(
                                  checkpoint.PayloadFingerprint,
                                  checkpoint.PayloadComponents);
        var hasNoBoundPayload = string.IsNullOrWhiteSpace(checkpoint.SourceFingerprint) &&
                                checkpoint.SourceComponents.Length == 0 &&
                                string.IsNullOrWhiteSpace(checkpoint.PayloadFingerprint) &&
                                checkpoint.PayloadComponents.Length == 0;
        var valid = string.Equals(checkpoint.ModuleName, plan.ModuleName, StringComparison.OrdinalIgnoreCase) &&
                    checkpoint.ReleaseSource == release.VersionSource &&
                    string.Equals(checkpoint.PrimaryProject, NormalizeCheckpointValue(release.PrimaryProject), StringComparison.OrdinalIgnoreCase) &&
                    planned.SequenceEqual(storedPlanned, StringComparer.OrdinalIgnoreCase) &&
                    currentLanes.SequenceEqual(storedLanes, StringComparer.OrdinalIgnoreCase) &&
                    currentOperations.SequenceEqual(storedOperations, StringComparer.OrdinalIgnoreCase) &&
                    checkpoint.AttemptedLanes.All(lane =>
                        storedLanes.Contains(lane, StringComparer.OrdinalIgnoreCase)) &&
                    checkpoint.Lanes.All(lane =>
                        checkpoint.AttemptedLanes.Contains(lane.CheckpointKey, StringComparer.OrdinalIgnoreCase)) &&
                    checkpoint.AttemptedOperations.All(operation =>
                        storedPlanned.Contains(operation, StringComparer.OrdinalIgnoreCase)) &&
                    checkpoint.CompletedOperations.All(operation =>
                        checkpoint.AttemptedOperations.Contains(operation, StringComparer.OrdinalIgnoreCase)) &&
                    IsValidSynchronizedGitHubReleaseCheckpoints(checkpoint) &&
                    (hasBoundPayload ||
                     (hasNoBoundPayload && checkpoint.AttemptedOperations.Length == 0)) &&
                    (hasExactVersion ||
                     (string.IsNullOrWhiteSpace(checkpoint.Version) &&
                      checkpoint.AttemptedOperations.Length == 0 &&
                      checkpoint.CompletedOperations.Length == 0));
        if (!valid)
        {
            _logger.Verbose($"Incomplete checkpoint: {path}");
            throw new InvalidOperationException("Coordinated release configuration no longer matches incomplete checkpoint." +
                Environment.NewLine + "Restore the original configuration to resume, or pass RestartRelease to start fresh.");
        }
    }

    private static string? NormalizeCheckpointValue(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value!.Trim();

}
