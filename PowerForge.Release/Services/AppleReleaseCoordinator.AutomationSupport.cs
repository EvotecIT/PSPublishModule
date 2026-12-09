namespace PowerForge;

internal sealed partial class AppleReleaseCoordinator
{
    private static string? ComputeAppleRehearsalArtifactSha256(string? artifactPath)
    {
        if (string.IsNullOrWhiteSpace(artifactPath))
            return null;

        return File.Exists(artifactPath!)
            ? AppleNotarizationService.ComputeFileSha256(artifactPath!)
            : AppleNotarizationService.ComputeArtifactSha256(artifactPath!);
    }

    private static string? GetAppleRehearsalArtifactSha256Kind(string? artifactPath)
    {
        if (string.IsNullOrWhiteSpace(artifactPath))
            return null;
        if (File.Exists(artifactPath))
            return "file-content";
        return Directory.Exists(artifactPath) ? "filesystem-identity-v2" : null;
    }

    internal static AppleRehearsalArtifactEvidence ValidateAppleRehearsalArtifactEvidence(
        AppleAppArchiveUploadResult upload)
    {
        if (string.IsNullOrWhiteSpace(upload.ExportArtifactPath) ||
            string.IsNullOrWhiteSpace(upload.RehearsalArtifactSha256) ||
            string.IsNullOrWhiteSpace(upload.RehearsalArtifactSha256Kind))
        {
            throw new InvalidOperationException(
                "A successful Apple rehearsal export must retain producer-bound artifact hash evidence.");
        }

        var actualKind = GetAppleRehearsalArtifactSha256Kind(upload.ExportArtifactPath);
        var actualSha256 = ComputeAppleRehearsalArtifactSha256(upload.ExportArtifactPath);
        if (!string.Equals(actualKind, upload.RehearsalArtifactSha256Kind, StringComparison.Ordinal) ||
            !string.Equals(actualSha256, upload.RehearsalArtifactSha256, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"The published Apple rehearsal export changed before its receipt was written. " +
                $"Expected '{upload.RehearsalArtifactSha256}' ({upload.RehearsalArtifactSha256Kind}), " +
                $"received '{actualSha256 ?? "<missing>"}' ({actualKind ?? "<missing>"}).");
        }

        return new AppleRehearsalArtifactEvidence(
            upload.RehearsalArtifactSha256!,
            upload.RehearsalArtifactSha256Kind!);
    }

    internal static AppleRehearsalArtifactEvidence? ResolveAppleRehearsalArtifactEvidence(
        bool rehearse,
        bool targetSucceeded,
        AppleAppArchiveUploadResult? upload)
        => rehearse && targetSucceeded && upload?.Succeeded == true
            ? ValidateAppleRehearsalArtifactEvidence(upload)
            : null;

    private static bool HasAppleRemoteMutation(PowerForgeAppleReleasePlan plan)
        => plan.PrepareDistribution ||
           plan.SyncScreenshots ||
           plan.SyncMetadata ||
           plan.SyncAppInfo ||
           plan.DistributeTestFlight ||
           plan.SubmitTestFlightBetaReview ||
           plan.SubmitForReview ||
           plan.ReleaseApprovedVersion;

    private static bool HasAppleReleaseStateMutation(PowerForgeAppleReleasePlan plan)
        => plan.PrepareDistribution ||
           plan.SyncScreenshots ||
           plan.SyncMetadata ||
           plan.DistributeTestFlight ||
           plan.SubmitTestFlightBetaReview ||
           plan.SubmitForReview ||
           plan.ReleaseApprovedVersion;

    private static PowerForgeAppleReleaseDiagnostic[] CreateAdoptedBuildDiagnostics(
        PowerForgeAppleAppReleaseResult? result)
        => result?.AdoptedExistingBuild == true
            ? new[]
            {
                new PowerForgeAppleReleaseDiagnostic
                {
                    Severity = "warning",
                    Category = "provenance",
                    Code = "APPLE_BUILD_ADOPTED_WITHOUT_UPLOAD_ATTESTATION",
                    Summary = "The existing App Store Connect build was deliberately adopted without a matching local upload attestation.",
                    Evidence = "The operator supplied --apple-adopt-existing-build and explicit Apple-action confirmation.",
                    Action = "Retain independent evidence for the adopted binary and use a new build number for future source changes.",
                    Retryable = false
                }
            }
            : Array.Empty<PowerForgeAppleReleaseDiagnostic>();

    private static PowerForgeAppleReleaseDiagnostic[] CreateGovernanceDiagnostics(AppStoreConnectGovernancePlan? plan)
    {
        if (plan is null || plan.IsConverged) return Array.Empty<PowerForgeAppleReleaseDiagnostic>();
        var code = plan.Findings.Any(finding => finding.IsError)
            ? "APPLE_GOVERNANCE_CONFIG_INVALID"
            : plan.BlockedCount > 0
                ? "APPLE_GOVERNANCE_BLOCKED"
                : "APPLE_GOVERNANCE_DRIFT";
        return new[]
        {
            new PowerForgeAppleReleaseDiagnostic
            {
                Severity = "error",
                Category = "governance",
                Code = code,
                Summary = $"Declared Apple commerce/compliance state has {plan.DriftCount} change(s), {plan.BlockedCount} blocked change(s), and {plan.Findings.Count(finding => finding.IsError)} configuration error(s).",
                Evidence = string.Join("; ", plan.Changes.Take(5).Select(change => $"{change.Action} {change.ResourceType} {change.Key}")),
                Action = "Review the compact governance plan receipt, correct blocked/configuration items, then run powerforge apple-governance apply --reviewed-plan <plan-receipt> --confirm.",
                Retryable = plan.BlockedCount == 0 && plan.Findings.All(finding => !finding.IsError)
            }
        };
    }

    private static string[] BuildAppleReceiptNextActions(
        string[]? actions,
        bool betaGroupsConfigured,
        AppleTestFlightPolicy testFlightPolicy,
        bool appIdDiscovered)
    {
        const string submitBetaReview = "Submit the TestFlight build to Beta App Review.";
        const string configureBetaGroup =
            "External TestFlight is eligible; configure the intended beta group before explicitly requesting Beta App Review.";
        var allowsExternalTestFlight = testFlightPolicy == AppleTestFlightPolicy.Automatic ||
                                       testFlightPolicy == AppleTestFlightPolicy.External;

        var filtered = (actions ?? Array.Empty<string>())
            .Where(action => allowsExternalTestFlight ||
                             !action.Contains("external TestFlight", StringComparison.OrdinalIgnoreCase) &&
                             !action.Contains("Beta App Review", StringComparison.OrdinalIgnoreCase))
            .Select(action =>
                !betaGroupsConfigured &&
                string.Equals(action, submitBetaReview, StringComparison.OrdinalIgnoreCase)
                    ? configureBetaGroup
                    : action)
            .Distinct(StringComparer.OrdinalIgnoreCase);
        if (appIdDiscovered)
            filtered = filtered.Append("Persist the discovered App Store Connect app id in powerforge.release.json.");
        return filtered.ToArray();
    }

    private static bool IsAppleBuildValid(
        AppStoreConnectReleaseStateResult? state,
        PowerForgeAppleAppReleaseTargetPlan app)
    {
        var platform = state?.Platforms.SingleOrDefault(value => value.Platform == app.Platform);
        return string.Equals(platform?.MatchedBuild?.ProcessingState, "VALID", StringComparison.OrdinalIgnoreCase);
    }

    private static PowerForgeAppleReleaseCleanupReceipt MergeCleanup(
        PowerForgeAppleReleaseCleanupReceipt first,
        PowerForgeAppleReleaseCleanupReceipt second)
        => new()
        {
            RemovedPaths = first.RemovedPaths
                .Concat(second.RemovedPaths)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray(),
            ReclaimedBytes = first.ReclaimedBytes + second.ReclaimedBytes,
            FreeSpaceGB = second.FreeSpaceGB ?? first.FreeSpaceGB
        };

    private static AppStoreConnectReleaseStateResult GetAppleReleaseState(AppStoreConnectReleaseStateRequest request)
    {
        if (request is null)
            throw new ArgumentNullException(nameof(request));
        if (request.Credential is null)
            throw new ArgumentException("Credential is required.", nameof(request));

        using var client = new AppStoreConnectClient(request.Credential);
        return new AppStoreConnectReleaseStateService(client).GetAsync(request).GetAwaiter().GetResult();
    }

    private static AppStoreConnectBuildUploadInfo? GetAppleBuildUpload(
        AppStoreConnectApiCredential credential,
        string buildUploadId)
    {
        using var client = new AppStoreConnectClient(credential);
        return client.GetBuildUploadAsync(buildUploadId).GetAwaiter().GetResult();
    }

    private static AppStoreConnectAppInfo[] FindAppleApps(
        AppStoreConnectApiCredential credential,
        string bundleId)
    {
        using var client = new AppStoreConnectClient(credential);
        return client.FindAppsAsync(bundleId: bundleId, limit: 20).GetAwaiter().GetResult();
    }

    private sealed class AppleBuildProcessingException : InvalidOperationException
    {
        internal AppleBuildProcessingException(
            string message,
            AppStoreConnectReleaseStateResult state,
            bool waitingForProcessing = false)
            : base(message)
        {
            State = state;
            WaitingForProcessing = waitingForProcessing;
        }

        internal AppStoreConnectReleaseStateResult State { get; }
        internal bool WaitingForProcessing { get; }
    }
}
