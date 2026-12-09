using System.IO;
using System.Linq;
using static PowerForge.ModulePipelineRunner;

namespace PowerForge;

internal static partial class SynchronizedReleaseCheckpointStore
{
    // Planned and completed like the publish operations, but always executed last.
    internal static readonly string ChangelogOperationKey = CreateSynchronizedReleaseFingerprint("FinalizeChangelog");

    internal static void PrepareCoordinatedChangelog(ModulePipelinePlan plan, ModulePipelineRunState state)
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

    internal static void CompleteCoordinatedChangelog(ILogger logger, ModulePipelineRunState state)
    {
        if (state.ReleaseChangelog is not { } changelog || state.SynchronizedReleaseCheckpoint is not { } checkpoint ||
            ShouldSkipSynchronizedReleaseOperation(state, ChangelogOperationKey))
            return;
        if (checkpoint.PlannedOperations.Any(operation => operation != ChangelogOperationKey &&
                !ShouldSkipSynchronizedReleaseOperation(state, operation)))
            throw new InvalidOperationException("The changelog is waiting for all release destinations to finish.");

        MarkSynchronizedReleaseOperationAttempted(logger, state, ChangelogOperationKey, "Changelog");
        try
        {
            changelog.Apply(checkpoint.ChangelogOriginalHash);
        }
        catch (Exception error)
        {
            RecordCoordinatedOperationFailure(logger, state, ChangelogOperationKey, "Changelog", error);
            throw;
        }
        MarkSynchronizedReleaseOperationCompleted(logger, state, ChangelogOperationKey, destination: "Changelog");
        ReportCoordinatedReleaseStatus(logger, state, ReleaseStatusKind.Success, "Changelog",
            $"Finalized for {checkpoint.Version} · release notes are ready.");
    }
}
