using static PowerForge.PowerForgeReleaseService;

namespace PowerForge;

internal sealed partial class AppleReleaseCoordinator
{
    internal static void RestoreShipRun(PowerForgeAppleReleaseOptions? options, PowerForgeReleaseRequest request, string config)
    {
        if (request.AppleAction != PowerForgeAppleReleaseAction.Ship &&
            (request.AppleContinue || request.AppleReplaceReview != null || request.AppleConfirmReplacement))
            throw new InvalidOperationException("Continuation and review replacement require Ship.");

        if (request.AppleContinue)
        {
            if (options is null || request.PlanOnly || request.ValidateOnly || !request.AppleActionConfirmed ||
                string.IsNullOrWhiteSpace(request.AppleExpectedPlanSha256) || string.IsNullOrWhiteSpace(request.AppleSourceCommit) ||
                request.AppleShipAppStoreTargets.Length != 0 || request.AppleShipTestFlightTargets.Length != 0 ||
                request.AppleMarketingVersion != null || request.AppleAdoptExistingBuild || request.AppleReplaceReview != null ||
                request.AppleShipSubmitBetaReview || !request.AppleShipReuseRemoteScreenshots ||
                request.AppleWaitForProcessing != null || request.AppleResume != null ||
                request.AppleProcessingTimeoutSeconds != null || request.ApplePollIntervalSeconds != null)
                throw new InvalidOperationException("Continue requires explicit confirmation, source and reviewed plan hash without Ship route overrides.");

            var root = ResolveOutputPath(Path.GetDirectoryName(config)!, options.ProjectRoot ?? ".");
            var automation = options.Automation ?? new PowerForgeAppleReleaseAutomationOptions();
            var journal = new PowerForgeAppleReleasePlan
            {
                ProjectRoot = root,
                ReceiptPath = ResolveOutputPath(root, automation.ReceiptPath),
                ReceiptHistoryPath = ResolveOutputPath(root, automation.ReceiptHistoryPath)
            };
            // History supplies the selectors, never approval. The release coordinator
            // independently rebuilds and compares the entire plan under the operation lock.
            using var lease = AppleReleaseReceiptJournalLease.InspectExisting(journal);
            var run = new AppleReleaseReceiptStore().ReadAll(journal)
                .FirstOrDefault(r => r.Action == PowerForgeAppleReleaseAction.Ship &&
                    r.ShipPhase == PowerForgeAppleShipPhase.Release && r.ShipRun != null &&
                    string.Equals(r.SourceCommit, request.AppleSourceCommit, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(r.PlanSha256, request.AppleExpectedPlanSha256, StringComparison.OrdinalIgnoreCase))?.ShipRun;
            if (run == null)
            {
                var saved = AppleReleaseReceiptStore.ReadShipPlan(root, ResolveOutputPath(root, automation.PlanReceiptPath));
                if (saved.PlanOnly && saved.Success && saved.Action == PowerForgeAppleReleaseAction.Ship &&
                    saved.ShipPhase == PowerForgeAppleShipPhase.Release &&
                    string.Equals(saved.SourceCommit, request.AppleSourceCommit, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(saved.PlanSha256, request.AppleExpectedPlanSha256, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(AppleReleaseSpecInputs.ComputeApplePlanSha256(saved), saved.PlanSha256, StringComparison.OrdinalIgnoreCase))
                    run = saved.ShipRun;
            }
            if (!automation.WriteReceipt || run == null || !run.Resume)
                throw new InvalidOperationException("The saved Ship run does not match the reviewed release plan and source.");

            request.AppleMarketingVersion = run.MarketingVersion;
            request.AppleShipAppStoreTargets = run.AppStore;
            request.AppleShipTestFlightTargets = run.TestFlight;
            request.AppleShipReuseRemoteScreenshots = !run.SyncScreenshots;
            request.AppleShipSubmitBetaReview = run.BetaReview;
            request.AppleAdoptExistingBuild = run.Adopt;
            request.AppleWaitForProcessing = run.Wait;
            request.AppleProcessingTimeoutSeconds = run.TimeoutSeconds;
            request.ApplePollIntervalSeconds = run.PollSeconds;
            request.AppleResume = true;
            if (run.Replacement is { } replacement)
                request.AppleReplaceReview = Selector(replacement.Previous);
        }

        if (request.AppleReplaceReview != null && !request.PlanOnly && !request.AppleConfirmReplacement)
            throw new InvalidOperationException("A reviewed replacement also requires --confirm-apple-replacement.");
        if (request.AppleConfirmReplacement && request.AppleReplaceReview == null)
            throw new InvalidOperationException("No review replacement is included in this Ship run.");
    }

    private static string Selector(AppStoreConnectReviewWithdrawalPlan prior)
        => $"{prior.VersionString}:{prior.BuildNumber}:{prior.ReviewSubmissionId}";

    private AppleShipRun CreateShipRun(PowerForgeAppleReleasePlan plan, PowerForgeAppleReleaseTargetReceipt[] targets)
    {
        var run = new AppleShipRun
        {
            TestFlight = plan.ShipTestFlightTargets,
            AppStore = plan.ShipAppStoreTargets,
            MarketingVersion = plan.RequestedMarketingVersion!,
            Adopt = plan.AdoptExistingBuild,
            SyncScreenshots = plan.SyncScreenshots,
            BetaReview = plan.SubmitTestFlightBetaReview,
            TimeoutSeconds = plan.Automation.ProcessingTimeoutSeconds,
            PollSeconds = plan.Automation.PollIntervalSeconds,
            Resume = plan.Automation.Resume,
            Wait = plan.Automation.WaitForProcessing
        };
        if (plan.ReplaceReview == null)
            return run;

        var parts = plan.ReplaceReview.Split(':');
        if (parts.Length != 3 || parts.Any(string.IsNullOrWhiteSpace))
            throw new InvalidOperationException("Specify --apple-replace-review version:build:submissionId.");
        var target = targets.Single(t => t.ShipToAppStoreReview);
        if (target.BuildProcessingState != "VALID" || target.BuildExpired != false ||
            string.IsNullOrWhiteSpace(target.BuildId) || string.IsNullOrWhiteSpace(target.AppId))
            throw new InvalidOperationException("The exact replacement build must be VALID and unexpired.");

        var saved = string.IsNullOrEmpty(plan.ApprovedPlanSha256) ? null : _appleReceiptStore.ReadAll(plan)
            .FirstOrDefault(r => r.ShipRun?.Replacement != null && r.Action == plan.Action &&
                string.Equals(r.PlanSha256, plan.ApprovedPlanSha256, StringComparison.OrdinalIgnoreCase) &&
                r.SourceCommit == plan.SourceCommit)?.ShipRun?.Replacement;
        if (saved != null)
        {
            if (Selector(saved.Previous) != plan.ReplaceReview || saved.Previous.AppId != target.AppId ||
                saved.Previous.Platform != target.Platform || saved.BuildId != target.BuildId ||
                saved.Version != target.Version || saved.Build != target.Build)
                throw new InvalidOperationException("The saved replacement no longer matches this exact Ship target.");
            run.Replacement = saved;
            return run;
        }

        using var client = new AppStoreConnectClient(CreateAppStoreConnectCredential(plan));
        run.Replacement = new AppStoreConnectReviewSubmissionService(client).PlanReplacementAsync(
            new AppStoreConnectReviewWithdrawalRequest
            {
                AppId = target.AppId!, Platform = target.Platform, VersionString = parts[0],
                BuildNumber = parts[1], ReviewSubmissionId = parts[2]
            }, target.Version!, target.Build!, target.BuildId!).GetAwaiter().GetResult();
        return run;
    }
}
