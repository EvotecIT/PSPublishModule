namespace PowerForge;

internal sealed partial class AppleReleaseCoordinator
{
    private ReplacementDraft? PrepareReplacement(PowerForgeAppleReleasePlan plan, PowerForgeAppleAppReleaseTargetPlan app,
        AppleReviewReplacement replacement)
    {
        var history = _appleReceiptStore.ReadAll(plan)
            .Where(r => r.Action == plan.Action && r.SourceCommit == plan.SourceCommit &&
                string.Equals(r.PlanSha256, plan.ApprovedPlanSha256, StringComparison.OrdinalIgnoreCase))
            .Select(r => r.OperationPhase).ToArray();
        if (history.Contains("ReviewSubmitStarted"))
            throw new InvalidOperationException("Review submission was attempted. Verify the exact selected build and submission on Apple before continuing.");
        using var client = new AppStoreConnectClient(CreateAppStoreConnectCredential(plan));
        var pollSeconds = Math.Max(1, plan.Automation.PollIntervalSeconds);
        return new AppStoreConnectReviewSubmissionService(client).PrepareReplacementAsync(replacement,
            history.Contains("ReviewCancellationStarted"), history.Contains("ReviewRenameStarted"),
            phase => RecordReplacementCheckpoint(plan, app, phase), _delay, 1 + plan.Automation.ProcessingTimeoutSeconds / pollSeconds,
            TimeSpan.FromSeconds(pollSeconds), history.Contains("ReviewReplacementReady")).GetAwaiter().GetResult();
    }

    private void RecordReplacementCheckpoint(PowerForgeAppleReleasePlan plan, PowerForgeAppleAppReleaseTargetPlan app, string phase)
    {
        AppleReleaseAppState.AssertMutationAllowed(plan, _appleAppStateRoot);
        _appleReceiptStore.WriteAttempt(plan, new PowerForgeAppleReleaseReceipt
        {
            Action = plan.Action, ShipPhase = plan.ShipPhase, ShipRun = plan.ShipRun,
            SourceCommit = plan.SourceCommit, PlanSha256 = plan.ApprovedPlanSha256,
            Versioning = plan.ApprovedVersioning, OperationPhase = phase,
            Targets = new[] { CreateAppleCheckpointTarget(plan, app) }
        });
    }

}
