using PowerForge;

namespace PowerForge.Cli;

// A projection for terminal output only. Never persist it in place of an
// approval plan or use it as evidence for resuming a mutation.
internal sealed record AppleReleaseBrief(
    PowerForgeAppleReleaseAction Action,
    string? SourceCommit,
    string? OperationPhase,
    PowerForgeAppleShipPhase? ShipPhase,
    string? PlanSha256,
    string? ReceiptPath,
    string? HistoryPath,
    string? MarketingVersion,
    string? BuildNumber,
    AppleTargetBrief[] Targets,
    AppleDiagnosticBrief[] Diagnostics,
    string[] NextActions,
    AppleReviewReplacement? Replacement)
{
    internal static AppleReleaseBrief From(PowerForgeAppleReleaseReceipt receipt)
        => new(receipt.Action, receipt.SourceCommit, receipt.OperationPhase, receipt.ShipPhase,
            receipt.PlanSha256, receipt.ReceiptPath, receipt.HistoryPath,
            receipt.Versioning?.MarketingVersion, receipt.Versioning?.BuildNumber,
            receipt.Targets.Where(t => !t.SkippedSteps.Contains("independentRelease") ||
                                       t.ErrorMessage != null || t.Diagnostics.Length > 0)
                .Select(t => new AppleTargetBrief(t.Name, t.Platform, t.AppId, t.Version, t.Build,
                    t.UploadPerformed, t.ResumedExistingBuild, t.AdoptedExistingBuild, t.BuildUploadId,
                    t.BuildId, t.BuildProcessingState, t.BuildSelected, t.DistributionState,
                    t.AppReviewSubmissionId, t.AppReviewState, t.TestFlightInternalState,
                    t.TestFlightExternalState, t.TestFlightReviewState, t.ReadyForSubmission,
                    t.NotarizationStatus, t.Stapled, t.GatekeeperAccepted,
                    t.WaitingForAppleBuildProcessing, t.MutationGateClosed, t.SkippedSteps))
                .ToArray(),
            receipt.Diagnostics.Select(d => new AppleDiagnosticBrief(d.Severity, d.Code, d.Summary,
                d.Action, d.Retryable)).Distinct().ToArray(),
            receipt.NextActions, receipt.ShipRun?.Replacement);
}

internal sealed record AppleTargetBrief(
    string Name, ApplePlatform Platform, string? AppId, string? Version, string? Build,
    bool UploadPerformed, bool ResumedExistingBuild, bool AdoptedExistingBuild, string? BuildUploadId,
    string? BuildId, string? BuildProcessingState, bool? BuildSelected, string? DistributionState,
    string? AppReviewSubmissionId, string? AppReviewState, string? TestFlightInternalState,
    string? TestFlightExternalState, string? TestFlightReviewState, bool? ReadyForSubmission,
    string? NotarizationStatus, bool? Stapled, bool? GatekeeperAccepted,
    bool WaitingForAppleBuildProcessing, bool MutationGateClosed, string[] SkippedSteps);

internal sealed record AppleDiagnosticBrief(
    string Severity, string Code, string Summary, string Action, bool Retryable);
