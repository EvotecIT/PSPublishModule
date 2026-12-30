namespace PowerForge;

/// <summary>
/// Submits prepared App Store Connect Distribution versions to App Review.
/// </summary>
public sealed partial class AppStoreConnectReviewSubmissionService
{
    private readonly AppStoreConnectClient _client;

    /// <summary>
    /// Initializes an App Review submission service.
    /// </summary>
    public AppStoreConnectReviewSubmissionService(AppStoreConnectClient client)
    {
        _client = client ?? throw new ArgumentNullException(nameof(client));
    }

    /// <summary>
    /// Creates a review submission, adds the App Store version, and submits it.
    /// </summary>
    public async Task<AppStoreConnectReviewSubmissionResult> SubmitAsync(
        AppStoreConnectReviewSubmissionRequest request,
        CancellationToken cancellationToken = default)
    {
        if (request is null)
            throw new ArgumentNullException(nameof(request));
        if (string.IsNullOrWhiteSpace(request.AppId))
            throw new ArgumentException("AppId is required.", nameof(request));
        if (string.IsNullOrWhiteSpace(request.VersionString))
            throw new ArgumentException("VersionString is required.", nameof(request));
        if (string.IsNullOrWhiteSpace(request.BuildNumber))
            throw new ArgumentException("BuildNumber is required.", nameof(request));

        var appId = request.AppId.Trim();
        var versionString = request.VersionString.Trim();
        var buildNumber = request.BuildNumber.Trim();
        var messages = new List<string>();

        var versions = await _client.GetVersionsAsync(
            appId,
            versionString,
            request.Platform,
            limit: 10,
            cancellationToken).ConfigureAwait(false);
        var version = request.Replacement?.RequireVersion(versions) ?? versions.FirstOrDefault()
            ?? throw new InvalidOperationException($"App Store version '{versionString}' was not found for app '{appId}' and platform '{request.Platform}'.");
        messages.Add($"Found App Store version '{versionString}' for platform '{request.Platform}'.");

        var build = await ResolveSelectedBuildAsync(version.Id, appId, versionString, buildNumber, request, cancellationToken).ConfigureAwait(false);
        AppStoreConnectReleaseReadinessResult? readiness = null;
        if (IsSubmittedVersion(version))
        {
            if (!request.RequireSelectedBuild)
                throw new InvalidOperationException("Reusing an App Review submission requires verification of the exact selected build.");

            var submissions = await _client.GetReviewSubmissionsAsync(appId, request.Platform, limit: 50, cancellationToken)
                .ConfigureAwait(false);
            foreach (var submission in submissions.Where(IsActiveSubmission))
            {
                var items = await _client.GetReviewSubmissionItemsAsync(submission.Id, cancellationToken: cancellationToken)
                    .ConfigureAwait(false);
                var item = request.Replacement is { } active
                    ? await VerifyReplacementItemAsync(active, submission, items, false, cancellationToken).ConfigureAwait(false)
                    : items.FirstOrDefault(candidate => MatchesAppStoreVersion(candidate, version.Id));
                if (item is not null)
                {
                    var selectedBuildId = await _client.GetVersionBuildIdAsync(version.Id, cancellationToken).ConfigureAwait(false);
                    if (build is null || !string.Equals(selectedBuildId, build.Id, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException($"App Store version '{versionString}' changed its selected build while verifying the existing submission.");
                    messages.Add($"Verified existing App Review submission '{submission.Id}' for version '{versionString}'.");
                    return BuildResult(submission, item);
                }
            }

            throw new InvalidOperationException($"App Store version '{versionString}' is already in review, but no matching submission could be verified.");
        }

        if (request.CheckReadiness)
        {
            readiness = await new AppStoreConnectReleaseReadinessService(_client)
                .CheckAsync(CreateReadinessRequest(request, appId, versionString, buildNumber), cancellationToken)
                .ConfigureAwait(false);
            messages.Add(readiness.IsReady
                ? "App Store version readiness check passed."
                : "App Store version readiness check failed.");
            if (request.RequireReady && !readiness.IsReady)
                throw new InvalidOperationException("App Store version is not ready for review submission: " +
                    string.Join("; ", readiness.Checks.Where(static check => !check.Passed).Select(static check => check.Message)));
        }

        var resumed = request.ResumedDraft;
        if (resumed != null)
        {
            var states = ReviewStates(version.AppStoreState, version.AppVersionState);
            if (request.Replacement == null || states.Length == 0 || states.Any(s => s != "READY_FOR_REVIEW"))
                throw new InvalidOperationException("Replacement draft state changed before submission.");
        }
        var (reviewSubmission, reviewSubmissionItem) = resumed == null
            ? await ResolveReviewSubmissionAsync(appId, request.Platform, version.Id, versionString, messages, cancellationToken)
                .ConfigureAwait(false)
            : (resumed.Submission, resumed.Item);

        if (request.Replacement is { } replacement)
        {
            if (resumed != null)
            {
                var current = await _client.GetReviewSubmissionAsync(reviewSubmission.Id, cancellationToken).ConfigureAwait(false);
                if (current == null || current.Id != reviewSubmission.Id)
                    throw new InvalidOperationException("Replacement draft changed before submission.");
                reviewSubmission = current;
            }
            var items = await _client.GetReviewSubmissionItemsAsync(reviewSubmission.Id, cancellationToken: cancellationToken)
                .ConfigureAwait(false);
            var verified = await VerifyReplacementItemAsync(replacement, reviewSubmission, items, true, cancellationToken)
                .ConfigureAwait(false);
            if (verified.Id != reviewSubmissionItem.Id)
                throw new InvalidOperationException("Replacement review item changed before submission.");
            (request.BeforeReplacementSubmission ?? throw new InvalidOperationException("Missing replacement journal."))();
        }
        var submittedId = reviewSubmission.Id;
        reviewSubmission = await _client.SubmitReviewSubmissionAsync(submittedId, cancellationToken).ConfigureAwait(false);
        if (request.Replacement != null)
        {
            var observed = await _client.GetReviewSubmissionAsync(submittedId, cancellationToken).ConfigureAwait(false);
            if (reviewSubmission.Id != submittedId || observed == null || observed.Id != submittedId ||
                observed.Platform != version.Platform || !IsActiveSubmission(observed) ||
                await _client.GetVersionBuildIdAsync(version.Id, cancellationToken).ConfigureAwait(false) != build?.Id)
                throw new InvalidOperationException("Replacement submission was attempted but could not be verified. Reconcile before continuing.");
            reviewSubmission = observed;
        }
        messages.Add($"Submitted App Store version '{versionString}' to App Review.");

        return BuildResult(reviewSubmission, reviewSubmissionItem);

        AppStoreConnectReviewSubmissionResult BuildResult(AppStoreConnectReviewSubmissionInfo submission,
            AppStoreConnectReviewSubmissionItemInfo item) => new()
        {
            AppId = appId,
            VersionString = versionString,
            BuildNumber = buildNumber,
            Platform = request.Platform,
            Version = version,
            Build = build,
            ReviewSubmission = submission,
            ReviewSubmissionItem = item,
            Readiness = readiness,
            Messages = messages.ToArray()
        };
    }

    internal static bool IsSubmittedVersion(AppStoreConnectVersionInfo version)
        => IsReviewState(version.AppStoreState) || IsReviewState(version.AppVersionState);

    private static bool IsActiveSubmission(AppStoreConnectReviewSubmissionInfo submission)
        => IsReviewState(submission.State);

    private static bool IsReviewState(string? state) => state is "WAITING_FOR_REVIEW" or "IN_REVIEW";

    private async Task<(AppStoreConnectReviewSubmissionInfo Submission, AppStoreConnectReviewSubmissionItemInfo Item)> ResolveReviewSubmissionAsync(
        string appId,
        ApplePlatform platform,
        string appStoreVersionId,
        string versionString,
        List<string> messages,
        CancellationToken cancellationToken)
    {
        AppStoreConnectReviewSubmissionInfo? emptyReadySubmission = null;

        var existingSubmissions = await _client.GetReviewSubmissionsAsync(
            appId,
            platform,
            limit: 50,
            cancellationToken).ConfigureAwait(false);

        foreach (var existingSubmission in existingSubmissions.Where(IsReadyForReview))
        {
            var existingItems = await _client.GetReviewSubmissionItemsAsync(
                existingSubmission.Id,
                cancellationToken: cancellationToken).ConfigureAwait(false);
            var existingVersionItem = existingItems.FirstOrDefault(item => MatchesAppStoreVersion(item, appStoreVersionId));
            if (existingVersionItem is not null)
            {
                messages.Add($"Reused review submission '{existingSubmission.Id}' already containing App Store version '{versionString}'.");
                return (existingSubmission, existingVersionItem);
            }

            if (emptyReadySubmission is null && existingItems.Length == 0)
                emptyReadySubmission = existingSubmission;
        }

        var reviewSubmission = emptyReadySubmission;
        if (reviewSubmission is null)
        {
            reviewSubmission = await _client.CreateReviewSubmissionAsync(appId, platform, cancellationToken).ConfigureAwait(false);
            messages.Add($"Created review submission '{reviewSubmission.Id}' for platform '{platform}'.");
        }
        else
        {
            messages.Add($"Reused empty review submission '{reviewSubmission.Id}' for platform '{platform}'.");
        }

        var reviewSubmissionItem = await _client.CreateReviewSubmissionItemAsync(
            reviewSubmission.Id,
            appStoreVersionId,
            cancellationToken).ConfigureAwait(false);
        messages.Add($"Added App Store version '{versionString}' to review submission '{reviewSubmission.Id}'.");

        return (reviewSubmission, reviewSubmissionItem);
    }

    private static bool IsReadyForReview(AppStoreConnectReviewSubmissionInfo submission)
        => string.Equals(submission.State, "READY_FOR_REVIEW", StringComparison.OrdinalIgnoreCase);

    private static bool MatchesAppStoreVersion(AppStoreConnectReviewSubmissionItemInfo item, string appStoreVersionId)
        => string.Equals(item.AppStoreVersionId, appStoreVersionId, StringComparison.OrdinalIgnoreCase)
           || string.Equals(item.EncodedAppStoreVersionId, appStoreVersionId, StringComparison.OrdinalIgnoreCase);

    private async Task<AppStoreConnectBuildInfo?> ResolveSelectedBuildAsync(
        string versionId,
        string appId,
        string versionString,
        string buildNumber,
        AppStoreConnectReviewSubmissionRequest request,
        CancellationToken cancellationToken)
    {
        var builds = await _client.GetBuildsAsync(
            appId,
            buildNumber,
            limit: 20,
            marketingVersion: versionString,
            platform: request.Platform,
            cancellationToken: cancellationToken).ConfigureAwait(false);
        var expectedBuild = request.Replacement?.RequireBuild(builds) ?? builds.FirstOrDefault()
            ?? throw new InvalidOperationException($"Build '{buildNumber}' was not found for app '{appId}', version '{versionString}', and platform '{request.Platform}'.");

        if (request.RequireValidBuild)
            ValidateBuildIsSubmittable(expectedBuild, buildNumber);

        if (!request.RequireSelectedBuild)
            return expectedBuild;

        var selectedBuildId = await _client.GetVersionBuildIdAsync(versionId, cancellationToken).ConfigureAwait(false);
        if (!string.Equals(selectedBuildId, expectedBuild.Id, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"App Store version '{versionString}' does not have build '{buildNumber}' selected for platform '{request.Platform}'. Run PrepareDistribution first.");

        return expectedBuild;
    }

    private static AppStoreConnectReleaseReadinessRequest CreateReadinessRequest(
        AppStoreConnectReviewSubmissionRequest request,
        string appId,
        string versionString,
        string buildNumber)
    {
        var source = request.ReadinessRequest ?? new AppStoreConnectReleaseReadinessRequest();
        return new AppStoreConnectReleaseReadinessRequest
        {
            AppId = appId,
            VersionString = versionString,
            BuildNumber = buildNumber,
            Platform = request.Platform,
            Locale = string.IsNullOrWhiteSpace(source.Locale) ? "en-US" : source.Locale.Trim(),
            MetadataLocales = source.MetadataLocales,
            RequireSelectedBuild = source.RequireSelectedBuild,
            RequireValidBuild = source.RequireValidBuild,
            RequireDescription = source.RequireDescription,
            RequireKeywords = source.RequireKeywords,
            RequireSupportUrl = source.RequireSupportUrl,
            RequireMarketingUrl = source.RequireMarketingUrl,
            RequirePromotionalText = source.RequirePromotionalText,
            RequireWhatsNew = source.RequireWhatsNew,
            RequireScreenshots = source.RequireScreenshots,
            RequireCompleteScreenshots = source.RequireCompleteScreenshots,
            MinimumScreenshotsPerSet = source.MinimumScreenshotsPerSet,
            RequiredScreenshotDisplayTypes = source.RequiredScreenshotDisplayTypes,
            ScreenshotSpec = source.ScreenshotSpec,
            ScreenshotSpecs = source.ScreenshotSpecs
        };
    }

    private static void ValidateBuildIsSubmittable(AppStoreConnectBuildInfo build, string buildNumber)
    {
        if (!string.Equals(build.ProcessingState, "VALID", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"Build '{buildNumber}' cannot be submitted because processing state is '{build.ProcessingState ?? "unknown"}'.");
        if (build.Expired == true)
            throw new InvalidOperationException($"Build '{buildNumber}' cannot be submitted because it is expired.");
    }
}
