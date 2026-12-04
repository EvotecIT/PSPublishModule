using System.IO;
using System.Linq;

namespace PowerForge;

public sealed partial class ModulePipelineRunner
{
    // Planned and completed like the publish operations, but always executed last.
    private static readonly string ChangelogOperationKey = CreateSynchronizedReleaseFingerprint("FinalizeChangelog");

    private ReleaseChangelogConfiguration? ResolveCoordinatedChangelog(ModulePipelinePlan plan)
    {
        if (plan.GateMode is not (null or ConfigurationGateMode.Publish) || plan.ReleaseCheckpoint)
            return null;

        var configured = plan.Release?.Configuration?.Changelog;
        var projectChangelogs = (plan.ProjectBuilds ?? Array.Empty<ConfigurationProjectBuildSegment>())
            .Where(s => s.Configuration is { ConfigPath: { Length: > 0 } } reference &&
                IsSynchronizedReleaseLaneActive(plan.GateMode, reference.Enabled))
            .Select(s => ResolvePackageBuildPath(plan.ProjectRoot, s.Configuration.ConfigPath))
            .Where(File.Exists)
            .Select(path => LoadProjectBuildConfiguration(path).Changelog)
            .OfType<ReleaseChangelogConfiguration>().ToArray();
        if (projectChangelogs.Length + (configured is null ? 0 : 1) > 1)
            throw new ReleasePreflightException("Multiple changelogs are configured for this release.",
                "Keep one Changelog setting in the release configuration or a project build JSON file.");
        configured ??= projectChangelogs.SingleOrDefault();
        if (configured is not null && plan.Release?.Configuration?.SynchronizeModuleVersion != true)
            throw new ReleasePreflightException("The changelog requires a synchronized module release.",
                "Configure a primary project and enable SynchronizeModuleVersion.");
        return configured;
    }

    private string[] FindChangelogRecoveryPaths(
        ModulePipelinePlan plan, string? sourceCommit, SynchronizedReleaseCheckpoint? checkpoint = null)
    {
        if (plan.Changelog is not { } configuration || !GitObjectId.IsFull(sourceCommit) ||
            plan.Release?.Configuration is not { RestartRelease: false } release ||
            ReleaseSourceCommit.FindRepositoryRoot(plan.ProjectRoot) is not { } repositoryRoot)
            return Array.Empty<string>();

        try
        {
            string path = ResolveSynchronizedReleaseCheckpointPath(plan);
            if (checkpoint is null)
            {
                if (!HasSynchronizedReleaseCheckpoint(path) || HasSynchronizedReleaseCheckpointArchiveTransaction(path))
                    return Array.Empty<string>();
                checkpoint = ReadSynchronizedReleaseCheckpoint(path).Checkpoint;
                ValidateSynchronizedReleaseCheckpoint(plan, checkpoint, path);
            }

            // Only admit outputs of an in-progress local finalization. No remote
            // operation may be admitted with the moved file excluded as generated output.
            if (!string.Equals(checkpoint.SourceCommitSha, sourceCommit, StringComparison.OrdinalIgnoreCase) ||
                GetReleaseCheckpointIdentityChange(plan, release, checkpoint) is not null ||
                checkpoint.ChangelogOriginalHash is null ||
                !checkpoint.AttemptedOperations.Contains(ChangelogOperationKey, StringComparer.OrdinalIgnoreCase) ||
                !checkpoint.PlannedOperations.All(operation =>
                    operation == ChangelogOperationKey ||
                    checkpoint.CompletedOperations.Contains(operation, StringComparer.OrdinalIgnoreCase)))
                return Array.Empty<string>();

            var prepared = ReleaseChangelog.Prepare(configuration, repositoryRoot, checkpoint.Version, checkpoint.CreatedUtc);
            if (prepared.UpdatedHash != checkpoint.ChangelogUpdatedHash)
                return Array.Empty<string>();

            prepared.VerifyUnchangedForPublication(checkpoint.ChangelogOriginalHash);
            if (prepared.OriginalHash == prepared.UpdatedHash)
                return File.Exists(prepared.BackupPath)
                    ? new[] { prepared.Path, prepared.BackupPath }
                    : new[] { prepared.Path };
            return prepared.OriginalHash == checkpoint.ChangelogOriginalHash && prepared.HasPreparedTemporaryFile()
                ? new[] { prepared.TemporaryPath }
                : Array.Empty<string>();
        }
        catch (Exception ex) when (ex is not ReleasePreflightException &&
                                   ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            _logger.Verbose($"Changelog recovery was not admitted: {ex.Message}");
            return Array.Empty<string>();
        }
    }

    private static void PrepareCoordinatedChangelog(ModulePipelinePlan plan, ModulePipelineRunState state)
    {
        if (plan.Changelog is not { } configuration || state.SynchronizedReleaseCheckpoint is not { } checkpoint)
            return;

        string root = ReleaseSourceCommit.FindRepositoryRoot(plan.ProjectRoot) ?? plan.ProjectRoot;
        var changelog = ReleaseChangelog.Prepare(configuration, root, checkpoint.Version, checkpoint.CreatedUtc);
        if (checkpoint.ChangelogOriginalHash is null)
        {
            checkpoint.ChangelogOriginalHash = changelog.OriginalHash;
            checkpoint.ChangelogUpdatedHash = changelog.UpdatedHash;
            SaveSynchronizedReleaseCheckpoint(state);
        }
        else
        {
            bool original = checkpoint.ChangelogOriginalHash == changelog.OriginalHash &&
                            checkpoint.ChangelogUpdatedHash == changelog.UpdatedHash &&
                            !ShouldSkipSynchronizedReleaseOperation(state, ChangelogOperationKey);
            bool alreadyMoved = checkpoint.ChangelogUpdatedHash == changelog.OriginalHash &&
                                checkpoint.ChangelogUpdatedHash == changelog.UpdatedHash &&
                                WasSynchronizedReleaseOperationAttempted(state, ChangelogOperationKey);
            if (!original && !alreadyMoved)
                throw new ReleasePreflightException("The changelog differs from the prepared release notes.",
                    "Restore the prepared changelog and run Publish again.");
        }
        state.ReleaseChangelog = changelog;
    }

    private void CompleteCoordinatedChangelog(ModulePipelineRunState state)
    {
        if (state.ReleaseChangelog is not { } changelog || state.SynchronizedReleaseCheckpoint is not { } checkpoint ||
            ShouldSkipSynchronizedReleaseOperation(state, ChangelogOperationKey))
            return;
        if (checkpoint.PlannedOperations.Any(operation => operation != ChangelogOperationKey &&
                !ShouldSkipSynchronizedReleaseOperation(state, operation)))
            throw new InvalidOperationException("The changelog is waiting for all release destinations to finish.");

        MarkSynchronizedReleaseOperationAttempted(state, ChangelogOperationKey, "Changelog");
        try
        {
            changelog.Apply(checkpoint.ChangelogOriginalHash);
        }
        catch (Exception error)
        {
            RecordCoordinatedOperationFailure(state, ChangelogOperationKey, "Changelog", error);
            throw;
        }
        MarkSynchronizedReleaseOperationCompleted(state, ChangelogOperationKey, destination: "Changelog");
        ReportCoordinatedReleaseStatus(state, ReleaseStatusKind.Success, "Changelog",
            $"Finalized for {checkpoint.Version} · release notes are ready.");
    }
}
