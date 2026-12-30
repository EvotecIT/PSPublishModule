namespace PowerForge;

public sealed partial class AppStoreConnectReviewSubmissionService
{
    internal async Task<AppleReviewReplacement> PlanReplacementAsync(
        AppStoreConnectReviewWithdrawalRequest request, string version, string build, string buildId)
    {
        var old = await PlanWithdrawalAsync(request).ConfigureAwait(false);
        var replacement = new AppleReviewReplacement { Previous = old, Version = version, Build = build, BuildId = buildId };
        if (old.SubmissionState is not ("WAITING_FOR_REVIEW" or "IN_REVIEW") ||
            !ReviewStates(old.AppStoreState, old.AppVersionState).All(s => s is "WAITING_FOR_REVIEW" or "IN_REVIEW") ||
            old.BuildId == buildId || (old.VersionString == version && old.BuildNumber == build))
            throw new InvalidOperationException("Replace only a pending review with a different build.");
        await VerifyReplacementBuildAsync(replacement).ConfigureAwait(false);
        await RefuseConflictingDraftAsync(replacement).ConfigureAwait(false);
        return replacement;
    }

    private static string?[] ReviewStates(params string?[] states)
        => states.Where(s => !string.IsNullOrWhiteSpace(s)).ToArray();

    private async Task VerifyReplacementBuildAsync(AppleReviewReplacement next)
    {
        var old = next.Previous;
        next.RequireBuild(await _client.GetBuildsAsync(old.AppId, next.Build,
            marketingVersion: next.Version, platform: old.Platform).ConfigureAwait(false));
    }

    private async Task RefuseConflictingDraftAsync(AppleReviewReplacement next)
    {
        var old = next.Previous;
        if (old.VersionString != next.Version &&
            (await _client.GetVersionsAsync(old.AppId, next.Version, old.Platform).ConfigureAwait(false)).Length != 0)
            throw new InvalidOperationException("A different App Store version already owns the replacement version.");
    }

    // Only the release coordinator calls this after confirming the plan hash and taking the app lease.
    internal async Task<ReplacementDraft?> PrepareReplacementAsync(AppleReviewReplacement next, bool cancellationAttempted,
        bool renameAttempted, Action<string> checkpoint, Action<TimeSpan> delay, int polls, TimeSpan interval, bool previouslyPrepared = false)
    {
        var old = next.Previous;
        var platform = AppStoreConnectClient.ToAppStoreConnectPlatform(old.Platform);
        if (!cancellationAttempted)
        {
            await RefuseConflictingDraftAsync(next).ConfigureAwait(false);
            await WithdrawCoreAsync(old, async () =>
            {
                await VerifyReplacementBuildAsync(next).ConfigureAwait(false);
                checkpoint("ReviewCancellationStarted");
            }, CancellationToken.None).ConfigureAwait(false);
        }

        // A crash after sending a PATCH is ambiguous. Observe only, never replay the write.
        for (var attempt = 0; attempt < polls; attempt++)
        {
            if (attempt != 0) delay(interval);
            var expectedVersion = renameAttempted ? next.Version : old.VersionString;
            var versions = await _client.GetVersionsAsync(old.AppId, expectedVersion, old.Platform).ConfigureAwait(false);
            if (versions.Length == 0 && renameAttempted) continue;
            var version = RequireOneWithdrawalTarget(versions, "review replacement version");
            if (version.Id != old.AppStoreVersionId || version.Platform != platform || version.VersionString != expectedVersion)
                throw new InvalidOperationException("Review replacement version identity changed.");
            var states = ReviewStates(version.AppVersionState, version.AppStoreState);
            var selected = await _client.GetVersionBuildIdAsync(version.Id).ConfigureAwait(false);
            if (states.Length == 0)
                throw new InvalidOperationException("Missing review replacement version state.");
            if (previouslyPrepared && cancellationAttempted && expectedVersion == next.Version &&
                selected == next.BuildId && states.All(s => s == "READY_FOR_REVIEW"))
            {
                await VerifyReplacementBuildAsync(next).ConfigureAwait(false);
                var draft = RequireOneWithdrawalTarget((await _client.GetReviewSubmissionsAsync(old.AppId, old.Platform)
                    .ConfigureAwait(false)).Where(IsReadyForReview).ToArray(), "ready replacement draft");
                var items = await _client.GetReviewSubmissionItemsAsync(draft.Id).ConfigureAwait(false);
                var item = await VerifyReadyReplacementItemAsync(next, draft, items, CancellationToken.None).ConfigureAwait(false);
                return new ReplacementDraft { Submission = draft, Item = item };
            }
            if (!states.All(s => s == "DEVELOPER_REJECTED"))
            {
                if (!renameAttempted && selected == old.BuildId &&
                    states.All(s => s is "WAITING_FOR_REVIEW" or "IN_REVIEW" or "DEVELOPER_REJECTED"))
                    continue;
                throw new InvalidOperationException("The exact withdrawn version is not developer rejected.");
            }

            if (selected != old.BuildId && !(expectedVersion == next.Version &&
                (selected == next.BuildId || (renameAttempted && selected == null))))
                throw new InvalidOperationException("Selected build changed while replacing the review.");
            await VerifyReplacementBuildAsync(next).ConfigureAwait(false);
            if (expectedVersion == next.Version)
            {
                checkpoint("ReviewReplacementReady");
                return null;
            }

            await RefuseConflictingDraftAsync(next).ConfigureAwait(false);
            checkpoint("ReviewRenameStarted");
            var renamed = await _client.RenameRejectedVersionAsync(old.AppStoreVersionId, next.Version).ConfigureAwait(false);
            if (renamed.Id != old.AppStoreVersionId || renamed.Platform != platform || renamed.VersionString != next.Version)
                throw new InvalidOperationException("Unexpected version returned after replacement rename.");
            renameAttempted = true;
            attempt = -1; // Start a separate bounded readback window for the rename.
        }

        throw new TimeoutException("Apple review replacement is pending. Reconcile with --apple-continue using the original approved plan.");
    }

    private async Task<AppStoreConnectReviewSubmissionItemInfo?> FindActiveReplacementItemAsync(
        AppleReviewReplacement replacement, AppStoreConnectReviewSubmissionInfo submission,
        AppStoreConnectReviewSubmissionItemInfo[] items, CancellationToken cancellationToken)
    {
        // Content-only submissions can be active alongside the app version.
        // An alternate relationship ID must resolve to the approved version.
        foreach (var item in items)
        {
            if (string.IsNullOrWhiteSpace(item.AppStoreVersionId)) continue;
            var bound = await _client.GetReviewWithdrawalVersionAsync(item.AppStoreVersionId!, cancellationToken).ConfigureAwait(false);
            if (!bound.HasValue || bound.Value.Version.Id != replacement.Previous.AppStoreVersionId) continue;
            RequireSingleReplacementItem(replacement, submission, items, false);
            RequireReplacementBinding(replacement, submission, bound);
            return item;
        }
        return null;
    }

    private async Task<AppStoreConnectReviewSubmissionItemInfo> VerifyReadyReplacementItemAsync(
        AppleReviewReplacement replacement, AppStoreConnectReviewSubmissionInfo submission,
        AppStoreConnectReviewSubmissionItemInfo[] items, CancellationToken cancellationToken)
    {
        RequireSingleReplacementItem(replacement, submission, items, true);
        var bound = await _client.GetReviewWithdrawalVersionAsync(items[0].AppStoreVersionId!, cancellationToken).ConfigureAwait(false);
        RequireReplacementBinding(replacement, submission, bound);
        return items[0];
    }

    private static void RequireSingleReplacementItem(AppleReviewReplacement replacement,
        AppStoreConnectReviewSubmissionInfo submission, AppStoreConnectReviewSubmissionItemInfo[] items, bool requireReady)
    {
        var old = replacement.Previous;
        if (items.Length != 1 || string.IsNullOrWhiteSpace(items[0].Id) ||
            string.IsNullOrWhiteSpace(items[0].AppStoreVersionId) || string.IsNullOrWhiteSpace(submission.Id) ||
            submission.Platform != AppStoreConnectClient.ToAppStoreConnectPlatform(old.Platform) ||
            (requireReady && (!IsReadyForReview(submission) || items[0].State != "READY_FOR_REVIEW")) ||
            (!string.IsNullOrEmpty(items[0].ReviewSubmissionId) && items[0].ReviewSubmissionId != submission.Id))
            throw new InvalidOperationException("Replacement submission must contain only the exact reviewed version.");
    }

    private static void RequireReplacementBinding(AppleReviewReplacement replacement,
        AppStoreConnectReviewSubmissionInfo submission,
        (AppStoreConnectVersionInfo Version, string? AppId, string? BuildId)? bound)
    {
        var old = replacement.Previous;
        if (!bound.HasValue || bound.Value.AppId != old.AppId || bound.Value.BuildId != replacement.BuildId ||
            bound.Value.Version.Id != old.AppStoreVersionId || bound.Value.Version.VersionString != replacement.Version ||
            bound.Value.Version.Platform != submission.Platform)
            throw new InvalidOperationException("Replacement version or selected build changed during review verification.");
    }
}
