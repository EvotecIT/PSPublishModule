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
        var path = SynchronizedReleaseCheckpointStore.ResolveSynchronizedReleaseCheckpointPath(plan);
        if (SynchronizedReleaseCheckpointStore.HasSynchronizedReleaseCheckpointArchiveTransaction(path))
        {
            SynchronizedReleaseCheckpointStore.ArchiveSynchronizedReleaseCheckpoint(
                _logger,
                path,
                "Recovered an interrupted archive operation.");
        }
        var checkpointExists = SynchronizedReleaseCheckpointStore.HasSynchronizedReleaseCheckpoint(path);
        var shouldUseCheckpoint = SynchronizedReleaseCheckpointStore.ShouldUseSynchronizedReleaseCheckpoint(plan, state);
        var release = plan.Release?.Configuration;
        if (checkpointExists && shouldUseCheckpoint && release?.RestartRelease == true)
        {
            if (release.PrepareOnly)
            {
                var old = SynchronizedReleaseCheckpointStore.ReadSynchronizedReleaseCheckpoint(path).Checkpoint;
                if (!old.PreparedCandidate || old.AttemptedOperations.Length != 0 || old.CompletedOperations.Length != 0 ||
                    old.GitHubReleases.Length != 0 || old.AuxiliaryRemoteSideEffectsObserved)
                    throw new InvalidOperationException("Only an unsubmitted prepared candidate can be replaced during preparation.");
            }
            state.SynchronizedReleaseCheckpointPath = path;
            SynchronizedReleaseCheckpointStore.ArchiveSynchronizedReleaseCheckpoint(
                _logger,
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

        var checkpointRead = SynchronizedReleaseCheckpointStore.ReadSynchronizedReleaseCheckpoint(path);
        var checkpoint = checkpointRead.Checkpoint;

        if (!shouldUseCheckpoint && !sourceMutatingGate)
        {
            if (SynchronizedReleaseCheckpointStore.IsResettableSynchronizedReleaseCheckpoint(checkpoint, path))
            {
                SynchronizedReleaseCheckpointStore.DeleteResettableSynchronizedReleaseCheckpoint(
                    _logger,
                    path,
                    "because release synchronization changed before any publish operation or remote side effect started");
                return;
            }

            throw new InvalidOperationException(
                $"Coordinated release configuration no longer matches incomplete checkpoint '{path}'. Restore synchronization and publishing or delete the checkpoint only if that release should be abandoned.");
        }

        if (sourceMutatingGate)
        {
            if (SynchronizedReleaseCheckpointStore.IsResettableSynchronizedReleaseCheckpoint(checkpoint, path))
            {
                SynchronizedReleaseCheckpointStore.DeleteResettableSynchronizedReleaseCheckpoint(
                    _logger,
                    path,
                    $"before running the {plan.GateMode} gate because no publish operation or remote side effect had started");
                return;
            }

            throw new InvalidOperationException(
                $"Gate mode {plan.GateMode} cannot run while coordinated release checkpoint '{path}' is incomplete because it may mutate release-bound source files. Resume or explicitly abandon the coordinated release before running this gate.");
        }

        if (release?.PrepareOnly == true || (checkpoint.PreparedCandidate &&
            release is not { ResumeIncompleteRelease: true, ReusePreparedPackages: true }))
            throw new InvalidOperationException("A release checkpoint exists. Resume a prepared candidate with ResumeIncompleteRelease and ReusePreparedPackages or explicitly restart.");

        if (checkpoint.PreparedCandidate && string.IsNullOrWhiteSpace(checkpoint.PayloadFingerprint))
            throw new InvalidOperationException("Preparation did not finish. Use PrepareOnly with RestartRelease or --restart-preparation to start over.");

        if (checkpoint.PreparedCandidate &&
            !checkpoint.SourceComponents.Contains(SynchronizedReleaseCheckpointStore.PreparedSigningPolicy(plan), StringComparer.Ordinal))
            throw new InvalidOperationException("The prepared module signing policy changed. Prepare a new candidate before publishing.");

        if (release is { ResumeIncompleteRelease: false, ReusePreparedPackages: false } &&
            GetReleaseCheckpointIdentityChange(plan, release, checkpoint) is { } identityChange)
        {
            SynchronizedReleaseCheckpointStore.ArchiveSynchronizedReleaseCheckpoint(_logger, path, identityChange);
            return;
        }

        try
        {
            ValidateSynchronizedReleaseCheckpoint(plan, checkpoint, path);
        }
        catch (InvalidOperationException) when (!checkpoint.PreparedCandidate && SynchronizedReleaseCheckpointStore.IsResettableSynchronizedReleaseCheckpoint(checkpoint, path))
        {
            SynchronizedReleaseCheckpointStore.DeleteResettableSynchronizedReleaseCheckpoint(
                _logger,
                path,
                "because release configuration changed before any publish operation or remote side effect started");
            return;
        }

        if (checkpointRead.TemporaryPath is not null)
        {
            SynchronizedReleaseCheckpointStore.PromoteSynchronizedReleaseCheckpointFile(checkpointRead.TemporaryPath, path);
            _logger.Info("Recovered a newer coordinated release checkpoint.");
            _logger.Verbose($"Recovered checkpoint: {checkpointRead.TemporaryPath}");
        }

        state.SynchronizedReleaseCheckpoint = checkpoint;
        state.IsResumingSynchronizedRelease = true;
        var versionDescription = string.IsNullOrWhiteSpace(checkpoint.Version)
            ? "pending version resolution"
            : checkpoint.Version;
        SynchronizedReleaseCheckpointStore.ReportCoordinatedReleaseStatus(_logger, state, ReleaseStatusKind.Info, "Coordinated release",
            $"Resuming coordinated release {versionDescription}. · {DescribeReleaseProgress(plan, checkpoint)}");
        foreach (var failure in checkpoint.OperationFailures.Where(entry =>
                     !checkpoint.CompletedOperations.Contains(entry.Key, StringComparer.OrdinalIgnoreCase)).Select(entry => entry.Value))
        {
            const int consoleExcerptLength = 180;
            string excerpt = failure.Message.Length <= consoleExcerptLength
                ? failure.Message
                : failure.Message.Substring(0, consoleExcerptLength - 3) + "...";
            SynchronizedReleaseCheckpointStore.AppendCoordinatedReleaseLog(_logger, state, $"{failure.Destination} · Last attempt failed: {failure.Message}");
            _logger.ReleaseStatus(ReleaseStatusKind.Warning, failure.Destination,
                $"Last attempt failed: {excerpt} · continuing from the checkpoint.");
        }
        _logger.Verbose($"Resume checkpoint: {path}");
    }

    private void InitializeSynchronizedReleaseCheckpoint(
        ModulePipelinePlan plan,
        ModulePipelineRunState state)
    {
        if (!SynchronizedReleaseCheckpointStore.ShouldUseSynchronizedReleaseCheckpoint(plan, state))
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
            SynchronizedReleaseCheckpointStore.RecordSynchronizedReleaseLaneCheckpoint(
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

        SynchronizedReleaseCheckpointStore.SaveSynchronizedReleaseCheckpoint(state);
    }

    private void PrepareSynchronizedReleaseCheckpoint(
        ModulePipelinePlan plan,
        ModulePipelineRunState state)
    {
        if (!SynchronizedReleaseCheckpointStore.ShouldUseSynchronizedReleaseCheckpoint(plan, state) ||
            state.SynchronizedReleaseCheckpoint is not null)
        {
            return;
        }

        var release = plan.Release!.Configuration;
        var plannedOperations = ResolvePlannedSynchronizedPublishOperationKeys(plan);
        var checkpoint = new SynchronizedReleaseCheckpointStore.SynchronizedReleaseCheckpoint
        {
            // Bind preparation intent before the first build. Only a bound payload can be promoted.
            PreparedCandidate = release.PrepareOnly,
            ModuleName = plan.ModuleName,
            ReleaseSource = release.VersionSource,
            PrimaryProject = SynchronizedReleaseCheckpointStore.NormalizeCheckpointValue(release.PrimaryProject),
            PlannedOperations = plannedOperations
                .OrderBy(static operation => operation, StringComparer.OrdinalIgnoreCase)
                .ToArray(),
            PlannedLanes = SynchronizedReleaseCheckpointStore.ResolveSynchronizedReleaseLaneKeys(plan),
            OperationFingerprints = ResolveSynchronizedReleaseOperationFingerprints(plan),
            CreatedUtc = DateTimeOffset.UtcNow,
            SourceCommitSha = plan.SourceCommitSha
        };

        state.SynchronizedReleaseCheckpoint = checkpoint;
        state.SynchronizedReleaseCheckpointPath ??= SynchronizedReleaseCheckpointStore.ResolveSynchronizedReleaseCheckpointPath(plan);
        SynchronizedReleaseCheckpointStore.SaveSynchronizedReleaseCheckpoint(state);
        _logger.Verbose($"Coordinated release checkpoint created at '{state.SynchronizedReleaseCheckpointPath}'.");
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
            ? operations.Append(SynchronizedReleaseCheckpointStore.ChangelogOperationKey).ToArray()
            : operations;
    }

    private void ValidateSynchronizedReleaseCheckpoint(
        ModulePipelinePlan plan,
        SynchronizedReleaseCheckpointStore.SynchronizedReleaseCheckpoint checkpoint,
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
            !SynchronizedReleaseCheckpointStore.HasValidOperationDiagnostics(checkpoint) ||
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
        var currentLanes = SynchronizedReleaseCheckpointStore.ResolveSynchronizedReleaseLaneKeys(plan);
        var storedLanes = checkpoint.PlannedLanes
            .OrderBy(static key => key, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var hasExactVersion = PackageVersionUtility.TryNormalizeExact(checkpoint.Version, out _);
        var hasBoundPayload = SynchronizedReleaseCheckpointStore.IsValidSynchronizedReleaseFingerprintState(
                                  checkpoint.SourceFingerprint,
                                  checkpoint.SourceComponents) &&
                              SynchronizedReleaseCheckpointStore.IsValidSynchronizedReleaseFingerprintState(
                                  checkpoint.PayloadFingerprint,
                                  checkpoint.PayloadComponents);
        var hasNoBoundPayload = string.IsNullOrWhiteSpace(checkpoint.SourceFingerprint) &&
                                checkpoint.SourceComponents.Length == 0 &&
                                string.IsNullOrWhiteSpace(checkpoint.PayloadFingerprint) &&
                                checkpoint.PayloadComponents.Length == 0;
        var valid = string.Equals(checkpoint.ModuleName, plan.ModuleName, StringComparison.OrdinalIgnoreCase) &&
                    checkpoint.ReleaseSource == release.VersionSource &&
                    string.Equals(checkpoint.PrimaryProject, SynchronizedReleaseCheckpointStore.NormalizeCheckpointValue(release.PrimaryProject), StringComparison.OrdinalIgnoreCase) &&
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
                    SynchronizedReleaseCheckpointStore.IsValidSynchronizedGitHubReleaseCheckpoints(checkpoint) &&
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

    private void EnterSynchronizedReleaseCheckpointScope(
        ModulePipelinePlan plan,
        ModulePipelineRunState state)
    {
        state.PlannedSynchronizedOperationCount = ResolvePlannedSynchronizedPublishOperationKeys(plan).Length;
        var checkpointPath = SynchronizedReleaseCheckpointStore.ResolveSynchronizedReleaseCheckpointPath(plan);
        if (state.PlannedSynchronizedOperationCount == 0 &&
            !SynchronizedReleaseCheckpointStore.HasSynchronizedReleaseCheckpoint(checkpointPath) &&
            !SynchronizedReleaseCheckpointStore.HasSynchronizedReleaseCheckpointArchiveTransaction(checkpointPath))
            return;

        var lockPath = checkpointPath + ".lock";
        var directory = Path.GetDirectoryName(lockPath) ?? throw new InvalidOperationException(
            $"Coordinated release lock path '{lockPath}' has no parent directory.");
        Directory.CreateDirectory(directory);
        try
        {
            state.SynchronizedReleaseCheckpointLock = new FileStream(
                lockPath,
                FileMode.OpenOrCreate,
                FileAccess.ReadWrite,
                FileShare.None);
        }
        catch (IOException ex)
        {
            throw new InvalidOperationException(
                $"Another coordinated release is already active for module '{plan.ModuleName}' and project '{plan.ProjectRoot}'.",
                ex);
        }
        if (state.PlannedSynchronizedOperationCount > 0)
        {
            state.CoordinatedReleaseLogPath = Path.ChangeExtension(checkpointPath, ".log");
            SynchronizedReleaseCheckpointStore.AppendCoordinatedReleaseLog(_logger, state, $"Run started for {plan.ModuleName}.");
        }
    }
}
