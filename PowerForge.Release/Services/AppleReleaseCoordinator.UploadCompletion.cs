namespace PowerForge;

internal sealed partial class AppleReleaseCoordinator
{
    private PowerForgeAppleAppReleaseResult[] FinishAppleUploads(
        PowerForgeAppleReleasePlan plan,
        PowerForgeAppleAppReleaseTargetPlan[] apps,
        Dictionary<PowerForgeAppleAppReleaseTargetPlan, PowerForgeAppleAppReleaseResult> results,
        Action<PowerForgeAppleAppReleaseTargetPlan> deliver,
        Func<PowerForgeAppleAppReleaseTargetPlan, Exception, PowerForgeAppleAppReleaseResult[]> fail)
    {
        // All uploads have durable checkpoints. No store or beta mutations until
        // every selected build is valid. Keep the approved order for delivery.
        foreach (var app in apps)
        {
            var result = results[app];
            if (result.ResumedExistingBuild)
                continue; // TryResumeAppleUpload already verified processing.
            try
            {
                result.RemoteState = WaitForAppleBuild(plan, app, buildUploadId: result.Upload!.BuildUploadId);
            }
            catch (Exception exception)
            {
                return fail(app, exception);
            }
        }

        foreach (var app in apps)
        {
            try
            {
                deliver(app);
            }
            catch (Exception exception)
            {
                return fail(app, exception);
            }
        }

        return plan.Apps.Select(app => results[app]).ToArray();
    }

    private static PowerForgeAppleAppReleaseResult[] CompleteAppleExecutionFailure(
        PowerForgeAppleReleasePlan plan,
        Dictionary<PowerForgeAppleAppReleaseTargetPlan, PowerForgeAppleAppReleaseResult> resultsByApp,
        PowerForgeAppleAppReleaseTargetPlan failedApp,
        bool pipelineUploads)
    {
        var failedIndex = Array.IndexOf(plan.Apps, failedApp);
        for (var index = 0; index < plan.Apps.Length; index++)
        {
            var target = resultsByApp[plan.Apps[index]];
            if (index == failedIndex)
                continue;
            if (pipelineUploads && (target.ResumedExistingBuild || target.Upload?.Succeeded == true))
            {
                if (target.Distribution is not null || target.TestFlight is not null ||
                    target.ReviewSubmission is not null || target.TestFlightBetaReviewSubmission is not null)
                    continue;
                target.Success = false;
                target.SkippedSteps = MergeAppleSkippedSteps(target.SkippedSteps, new[] { "delivery" });
            }
            else if (index > failedIndex)
            {
                target.Success = false;
                target.SkippedSteps = MergeAppleSkippedSteps(target.SkippedSteps, new[] { "notAttempted" });
            }
        }

        return plan.Apps.Select(app => resultsByApp[app]).ToArray();
    }
}
