using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Threading;

namespace PowerForge;

/// <summary>
/// Minimal GitHub Releases client for creating releases and uploading assets.
/// </summary>
public sealed partial class GitHubReleasePublisher : IGitHubReleasePublisher
{
    private readonly ILogger _logger;
    private readonly Action<TimeSpan, CancellationToken> _assetRetryDelay;
    private static readonly HttpClient SharedClient = CreateSharedClient();

    /// <summary>
    /// Creates a new publisher using the provided logger.
    /// </summary>
    public GitHubReleasePublisher(ILogger logger)
        : this(logger, assetRetryDelay: null)
    {
    }

    internal GitHubReleasePublisher(
        ILogger logger,
        Action<TimeSpan, CancellationToken>? assetRetryDelay)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _assetRetryDelay = assetRetryDelay ?? WaitReportingRemaining;
    }

    /// <summary>
    /// Creates a GitHub release and uploads assets.
    /// </summary>
    public GitHubReleasePublishResult PublishRelease(GitHubReleasePublishRequest request)
        => PublishRelease(request, CancellationToken.None);

    /// <summary>
    /// Creates a GitHub release and uploads assets with cancellation support.
    /// </summary>
    public GitHubReleasePublishResult PublishRelease(
        GitHubReleasePublishRequest request,
        CancellationToken cancellationToken)
    {
        if (request is null) throw new ArgumentNullException(nameof(request));
        cancellationToken.ThrowIfCancellationRequested();

        var owner = request.Owner;
        var repo = request.Repository;
        var token = request.Token;
        var apiBaseUrl = NormalizeApiBaseUrl(request.ApiBaseUrl);
        var tagName = request.TagName;
        var releaseName = request.ReleaseName;
        var releaseNotes = request.ReleaseNotes is { } notes ? GitHubReleaseNotes.Prepare(notes) : null;
        bool shortened = request.ReleaseNotes?.Length > GitHubReleaseNotes.MaximumLength;
        if (shortened && !string.IsNullOrWhiteSpace(request.ExpectedReleaseBodyMarker) &&
            releaseNotes!.IndexOf(request.ExpectedReleaseBodyMarker!, StringComparison.Ordinal) < 0)
            throw new InvalidOperationException("Shortening release notes would remove the required release marker.");
        var commitish = request.Commitish;
        var generateReleaseNotes = request.GenerateReleaseNotes && !shortened;
        var overlap = request.CompleteRegistryVerification != null;
        var isDraft = request.IsDraft || overlap;
        var isPreRelease = request.IsPreRelease;
        var reuseExistingReleaseOnConflict = request.ReuseExistingReleaseOnConflict;
        var requireExpectedExistingRelease = request.RequireExpectedExistingRelease;
        var expectedExistingReleaseId = request.ExpectedExistingReleaseId;
        var requirePublishedStableRelease = request.RequirePublishedStableRelease;
        var expectedReleaseBodyMarker = request.ExpectedReleaseBodyMarker;
        var expectedTagCommitSha = request.ExpectedTagCommitSha;
        var replaceExistingAssets = request.ReplaceExistingAssets;
        var progress = request.Progress;

        if (string.IsNullOrWhiteSpace(owner)) throw new ArgumentException("Owner is required.", nameof(request));
        if (string.IsNullOrWhiteSpace(repo)) throw new ArgumentException("Repository is required.", nameof(request));
        if (string.IsNullOrWhiteSpace(token)) throw new ArgumentException("Token is required.", nameof(request));
        if (string.IsNullOrWhiteSpace(tagName)) throw new ArgumentException("TagName is required.", nameof(request));
        if (isDraft && requirePublishedStableRelease)
            throw new InvalidOperationException("A draft release cannot require an already published stable release.");
        if (string.IsNullOrWhiteSpace(releaseName)) releaseName = tagName;
        var assets = (request.AssetFilePaths ?? Array.Empty<string>())
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Select(p => Path.GetFullPath(p.Trim().Trim('"')))
            .ToArray();

        foreach (var assetPath in assets)
        {
            if (!File.Exists(assetPath))
                throw new FileNotFoundException($"GitHub asset not found: {assetPath}");
        }

        for (var index = 0; index < assets.Length; index++)
        {
            ReportAssetProgress(
                progress,
                assets[index],
                index,
                assets.Length,
                GitHubReleaseAssetProgressState.Planned);
        }

        if (overlap)
        {
            ValidateDraftRequest(request, assets);
            EnsureNoMatchingRelease(owner, repo, token, apiBaseUrl, tagName, cancellationToken);
        }
        if (isDraft && !string.IsNullOrWhiteSpace(expectedTagCommitSha))
        {
            var existingTagCommit = TryGetTagCommitSha(owner, repo, token!, apiBaseUrl, tagName!, cancellationToken);
            if (overlap && existingTagCommit != null)
                throw new InvalidOperationException("The GitHub tag already exists. Refusing to stage a second release.");
            if (existingTagCommit is not null &&
                !string.Equals(existingTagCommit, expectedTagCommitSha, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException(
                    $"GitHub tag '{tagName}' changed from expected commit {expectedTagCommitSha} to {existingTagCommit} before draft creation.");
        }

        var releaseWatch = Stopwatch.StartNew();
        var release = CreateRelease(
            owner,
            repo,
            token,
            apiBaseUrl,
            tagName,
            releaseName!,
            releaseNotes,
            commitish,
            generateReleaseNotes,
            isDraft,
            isPreRelease,
            reuseExistingReleaseOnConflict,
            requireExpectedExistingRelease,
            expectedExistingReleaseId,
            requirePublishedStableRelease,
            cancellationToken);
        if (request.RequireReleaseNotesMatchOnReuse && release.ReusedExistingRelease &&
            !HasPreparedReleaseNotes(release.Body, releaseNotes, generateReleaseNotes || request.AcceptGeneratedNotesOnReuse))
        {
            throw new ReleasePreflightException($"The existing GitHub release for '{tagName}' has different notes.",
                "Update the GitHub release body to match the prepared changelog, then run Publish again.");
        }
        if (release.Id <= 0)
        {
            throw new InvalidOperationException(
                $"GitHub returned an invalid release identifier for tag '{tagName}'.");
        }
        releaseWatch.Stop();
        _logger.Success($"GitHub release ready in {OperationDisplay.FormatDuration(releaseWatch.Elapsed)}: {release.HtmlUrl}");

        var result = new GitHubReleasePublishResult
        {
            Succeeded = true,
            ReleaseCreationSucceeded = true,
            ReleaseId = release.Id,
            AllAssetUploadsSucceeded = assets.Length == 0 ? null : true,
            HtmlUrl = release.HtmlUrl,
            UploadUrl = release.UploadUrl,
            ReusedExistingRelease = release.ReusedExistingRelease
        };

        if (overlap)
        {
            PublishVerifiedDraft(request, release, assets, apiBaseUrl, result, cancellationToken);
        }
        else if (assets.Length > 0)
        {
            var uploadUrl = RemoveUploadUrlTemplate(release.UploadUrl);
            var assetUploadWatch = Stopwatch.StartNew();
            result.SkippedExistingAssets.AddRange(UploadAssets(
                uploadUrl,
                assets,
                token,
                owner,
                repo,
                apiBaseUrl,
                release.Id,
                tagName,
                expectedReleaseBodyMarker,
                expectedTagCommitSha,
                requirePublishedStableRelease,
                release.IsDraft,
                release.ReusedExistingRelease,
                replaceExistingAssets && release.ReusedExistingRelease,
                result.ReplacedExistingAssets,
                result.UploadedAssets,
                progress,
                cancellationToken));
            assetUploadWatch.Stop();
            var uploaded = assets.Length - result.SkippedExistingAssets.Count;
            _logger.Success($"GitHub release asset upload phase completed in {OperationDisplay.FormatDuration(assetUploadWatch.Elapsed)} ({uploaded} uploaded, {result.SkippedExistingAssets.Count} skipped).");
        }

        return result;
    }

    /// <summary>
    /// Creates a GitHub release and uploads assets using the legacy parameter surface.
    /// </summary>
    public (string HtmlUrl, string UploadUrl) PublishRelease(
        string owner,
        string repo,
        string token,
        string tagName,
        string releaseName,
        string? releaseNotes,
        string? commitish,
        bool generateReleaseNotes,
        bool isDraft,
        bool isPreRelease,
        IReadOnlyList<string> assetFilePaths)
    {
        var result = PublishRelease(new GitHubReleasePublishRequest
        {
            Owner = owner,
            Repository = repo,
            Token = token,
            ApiBaseUrl = "https://api.github.com",
            TagName = tagName,
            ReleaseName = releaseName,
            ReleaseNotes = releaseNotes,
            Commitish = commitish,
            GenerateReleaseNotes = generateReleaseNotes,
            IsDraft = isDraft,
            IsPreRelease = isPreRelease,
            ReuseExistingReleaseOnConflict = true,
            AssetFilePaths = assetFilePaths ?? Array.Empty<string>()
        });

        return (result.HtmlUrl ?? string.Empty, result.UploadUrl ?? string.Empty);
    }

    private GitHubReleaseApiResponse CreateRelease(
        string owner,
        string repo,
        string token,
        string apiBaseUrl,
        string tagName,
        string releaseName,
        string? releaseNotes,
        string? commitish,
        bool generateReleaseNotes,
        bool isDraft,
        bool isPreRelease,
        bool reuseExistingReleaseOnConflict,
        bool requireExpectedExistingRelease,
        long? expectedExistingReleaseId,
        bool requirePublishedStableRelease,
        CancellationToken cancellationToken)
    {
        var uri = BuildApiUri(apiBaseUrl, $"/repos/{owner}/{repo}/releases");

        if (reuseExistingReleaseOnConflict &&
            requireExpectedExistingRelease &&
            expectedExistingReleaseId.HasValue)
        {
            var expected = GetReleaseByTag(owner, repo, token, apiBaseUrl, tagName, reusedExistingRelease: true, cancellationToken);
            ValidateExpectedExistingRelease(tagName, true, expectedExistingReleaseId, expected.Id);
            ValidatePublishedStableRelease(tagName, requirePublishedStableRelease, expected);
            _logger.Info($"GitHub release for tag '{tagName}' already exists; reusing preflight-verified release {expected.Id}.");
            return expected;
        }

        var normalizedCommitish = string.IsNullOrWhiteSpace(commitish) ? null : commitish!.Trim();
        var normalizedReleaseNotes =
            string.IsNullOrWhiteSpace(releaseNotes) ? null : releaseNotes;
        var body = new CreateReleaseRequest
        {
            TagName = tagName,
            TargetCommitish = normalizedCommitish,
            Name = releaseName,
            Body = normalizedReleaseNotes,
            GenerateReleaseNotes = generateReleaseNotes,
            Draft = isDraft,
            Prerelease = isPreRelease
        };

        var json = Serialize(body);
        using var request = new HttpRequestMessage(HttpMethod.Post, uri)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/vnd.github+json")
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

        var response = SharedClient.SendAsync(request, cancellationToken).ConfigureAwait(false).GetAwaiter().GetResult();
        var responseText = response.Content.ReadAsStringAsync().ConfigureAwait(false).GetAwaiter().GetResult();
        if (!response.IsSuccessStatusCode)
        {
            // Idempotency: reruns frequently hit "tag already exists" (release already created).
            if (reuseExistingReleaseOnConflict &&
                (int)response.StatusCode == 422 &&
                IsAlreadyExistsValidationError(responseText, fieldName: "tag_name"))
            {
                var existing = GetReleaseByTag(owner, repo, token, apiBaseUrl, tagName, reusedExistingRelease: true, cancellationToken);
                ValidateExpectedExistingRelease(
                    tagName,
                    requireExpectedExistingRelease,
                    expectedExistingReleaseId,
                    existing.Id);
                ValidatePublishedStableRelease(tagName, requirePublishedStableRelease, existing);

                _logger.Info(requireExpectedExistingRelease
                    ? $"GitHub release for tag '{tagName}' already exists; reusing preflight-verified release {existing.Id}."
                    : $"GitHub release for tag '{tagName}' already exists; reusing existing release {existing.Id}.");
                return existing;
            }

            throw new InvalidOperationException($"GitHub release creation failed ({(int)response.StatusCode} {response.ReasonPhrase}). {TrimForMessage(responseText)}");
        }

        var parsed = Deserialize<CreateReleaseResponse>(responseText);
        var html = parsed.HtmlUrl ?? string.Empty;
        var upload = parsed.UploadUrl ?? string.Empty;
        if (string.IsNullOrWhiteSpace(upload))
            throw new InvalidOperationException("GitHub release creation succeeded but upload_url was empty.");

        return new GitHubReleaseApiResponse(
            parsed.Id,
            html,
            upload,
            reusedExistingRelease: false,
            parsed.Body,
            parsed.Draft,
            parsed.Prerelease,
            parsed.PublishedAt,
            parsed.TargetCommitish,
            parsed.TagName, parsed.Name);
    }

    private static bool HasPreparedReleaseNotes(string? body, string? prepared, bool includesGeneratedNotes)
    {
        if (string.IsNullOrWhiteSpace(prepared))
            return true;
        string expected = prepared!.Replace("\r\n", "\n").TrimEnd();
        string actual = (body ?? string.Empty).Replace("\r\n", "\n").TrimEnd();
        return string.Equals(actual, expected, StringComparison.Ordinal) ||
               includesGeneratedNotes && actual.StartsWith(expected + "\n", StringComparison.Ordinal);
    }

    private GitHubReleaseApiResponse GetReleaseByTag(
        string owner,
        string repo,
        string token,
        string apiBaseUrl,
        string tagName,
        bool reusedExistingRelease,
        CancellationToken cancellationToken = default)
    {
        var uri = BuildApiUri(apiBaseUrl, $"/repos/{owner}/{repo}/releases/tags/{Uri.EscapeDataString(tagName)}");
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

        var response = SharedClient.SendAsync(request, cancellationToken).ConfigureAwait(false).GetAwaiter().GetResult();
        var responseText = response.Content.ReadAsStringAsync().ConfigureAwait(false).GetAwaiter().GetResult();
        if (!response.IsSuccessStatusCode)
            throw new GitHubApiRequestException(
                $"GitHub get-release-by-tag failed for '{tagName}' ({(int)response.StatusCode} {response.ReasonPhrase}). {TrimForMessage(responseText)}",
                response.StatusCode,
                GetAssetRetryAfterDelay(response, responseText));

        var parsed = Deserialize<CreateReleaseResponse>(responseText);
        var html = parsed.HtmlUrl ?? string.Empty;
        var upload = parsed.UploadUrl ?? string.Empty;
        if (string.IsNullOrWhiteSpace(upload))
            throw new InvalidOperationException($"GitHub get-release-by-tag succeeded for '{tagName}' but upload_url was empty.");

        return new GitHubReleaseApiResponse(
            parsed.Id,
            html,
            upload,
            reusedExistingRelease,
            parsed.Body,
            parsed.Draft,
            parsed.Prerelease,
            parsed.PublishedAt,
            parsed.TargetCommitish,
            parsed.TagName, parsed.Name);
    }

    private GitHubReleaseApiResponse GetReleaseById(
        string owner, string repo, string token, string apiBaseUrl, long releaseId,
        CancellationToken cancellationToken, Action<EntityTagHeaderValue?>? captureTag = null)
    {
        var uri = BuildApiUri(apiBaseUrl, $"/repos/{owner}/{repo}/releases/{releaseId}");
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = SharedClient.SendAsync(request, cancellationToken).ConfigureAwait(false).GetAwaiter().GetResult();
        var responseText = response.Content.ReadAsStringAsync().ConfigureAwait(false).GetAwaiter().GetResult();
        if (!response.IsSuccessStatusCode)
            throw new GitHubApiRequestException(
                $"GitHub get-release-by-id failed for release {releaseId} ({(int)response.StatusCode} {response.ReasonPhrase}). {TrimForMessage(responseText)}",
                response.StatusCode,
                GetAssetRetryAfterDelay(response, responseText));

        var parsed = Deserialize<CreateReleaseResponse>(responseText);
        if (string.IsNullOrWhiteSpace(parsed.UploadUrl))
            throw new InvalidOperationException($"GitHub get-release-by-id succeeded for release {releaseId} but upload_url was empty.");
        captureTag?.Invoke(response.Headers.ETag);
        return new GitHubReleaseApiResponse(parsed.Id, parsed.HtmlUrl ?? string.Empty, parsed.UploadUrl!,
            reusedExistingRelease: true, parsed.Body, parsed.Draft, parsed.Prerelease,
            parsed.PublishedAt, parsed.TargetCommitish, parsed.TagName, parsed.Name);
    }

    private IReadOnlyList<string> UploadAssets(
        string uploadUrl,
        string[] assets,
        string token,
        string owner,
        string repo,
        string apiBaseUrl,
        long releaseId,
        string tagName,
        string? expectedReleaseBodyMarker,
        string? expectedTagCommitSha,
        bool requirePublishedStableRelease,
        bool isDraft,
        bool reusedExistingRelease,
        bool replaceExistingAssets,
        List<string> replacedExistingAssets,
        List<string> uploadedAssets,
        IGitHubReleaseProgressReporter? progress,
        CancellationToken cancellationToken,
        Dictionary<string, long>? priorAssets = null, Action? checkDraft = null)
    {
        var skippedAssets = new List<string>();
        var authorizedAssetNames = CreateAuthorizedAssetNameSet(assets);
        var verifiedAssetIds = priorAssets ?? new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        var replaceableAssets = replaceExistingAssets
            ? CreateReplaceableAssetMap(ListReleaseAssetsWithRetry(
                "GitHub replacement asset inventory",
                owner,
                repo,
                token,
                apiBaseUrl,
                releaseId,
                cancellationToken))
            : new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        if (replaceExistingAssets)
            ValidateExistingAssetNamesAuthorized(replaceableAssets.Keys, authorizedAssetNames);

        // Replacement and reconciliation mutate existing remote state and remain ordered.
        int workers = replaceExistingAssets || reusedExistingRelease || assets.Length < 4 ? 1 : 4;
        // Keep result and progress indexes in caller order, including recovery.
        var order = AssetUploadOrder(assets, workers);
        int uploadedCount = 0;
        _logger.Info($"GitHub upload batch: {assets.Length} assets, concurrency limit {workers}.");
        if (workers > 1 && progress != null) progress = new SerializedProgress(progress);
        var completed = new string?[assets.Length];
        int admissionClosed = 0;
        try
        {
            ReleaseBatch.Run(assets.Length, workers, cancellationToken, (slot, admission) => UploadOne(order[slot], admission));
        }
        finally
        {
            foreach (var name in completed)
                if (name != null) uploadedAssets.Add(name);
        }

        void UploadOne(int index, CancellationToken admissionToken)
        {
            admissionToken.ThrowIfCancellationRequested();
            if (Volatile.Read(ref admissionClosed) != 0) return;
            var assetPath = assets[index];
            var fileName = Path.GetFileName(assetPath) ?? assetPath;
            var assetSize = new FileInfo(assetPath).Length;

            ValidateReleaseBeforeAssetMutationWithRetry(
                $"GitHub pre-upload verification for '{fileName}'",
                owner,
                repo,
                token,
                apiBaseUrl,
                releaseId,
                tagName,
                expectedReleaseBodyMarker,
                expectedTagCommitSha,
                requirePublishedStableRelease,
                admissionToken);

            // Stop admitting work on sibling failure. Once a mutation starts, let it drain and
            // reconcile with the caller token so a sibling cannot strand a partial GitHub asset.
            admissionToken.ThrowIfCancellationRequested();
            if (Volatile.Read(ref admissionClosed) != 0) return;
            var deletedExistingAsset = false;
            if (replaceExistingAssets &&
                TryReserveExistingAssetForReplacement(replaceableAssets, fileName, out var expectedAssetId))
            {
                ReportAssetProgress(
                    progress,
                    assetPath,
                    index,
                    assets.Length,
                    GitHubReleaseAssetProgressState.Replacing,
                    totalBytes: assetSize);
                if (DeleteExpectedExistingAssetWithRetry(
                    $"GitHub replacement deletion for '{fileName}'",
                    owner,
                    repo,
                    token,
                    apiBaseUrl,
                    releaseId,
                    fileName,
                    expectedAssetId,
                    requiredState: null,
                    validateReleaseBeforeDelete: () => ValidateReleaseBeforeAssetMutation(
                        owner,
                        repo,
                        token,
                        apiBaseUrl,
                        releaseId,
                        tagName,
                        expectedReleaseBodyMarker,
                        expectedTagCommitSha,
                        requirePublishedStableRelease,
                        cancellationToken),
                    cancellationToken: cancellationToken))
                {
                    replacedExistingAssets.Add(fileName);
                    deletedExistingAsset = true;
                }
            }

            if (deletedExistingAsset)
            {
                ValidateReleaseBeforeAssetMutationWithRetry(
                    $"GitHub post-replacement verification for '{fileName}'",
                    owner,
                    repo,
                    token,
                    apiBaseUrl,
                    releaseId,
                    tagName,
                    expectedReleaseBodyMarker,
                    expectedTagCommitSha,
                    requirePublishedStableRelease,
                    cancellationToken);
            }

            try
            {
                UploadStartedAsset(index, assetPath, fileName, assetSize);
            }
            catch (OperationCanceledException)
            {
                ReportAssetProgress(progress, assetPath, index, assets.Length,
                    GitHubReleaseAssetProgressState.Failed, totalBytes: assetSize, detail: "Upload cancelled");
                throw;
            }
        }

        void UploadStartedAsset(int index, string assetPath, string fileName, long assetSize)
        {
            void ReportFailure(string detail)
            {
                // A progress callback may block while another worker finishes its request.
                // Close admission before reporting failure, without cancelling active uploads.
                Interlocked.Exchange(ref admissionClosed, 1);
                ReportAssetProgress(progress, assetPath, index, assets.Length,
                    GitHubReleaseAssetProgressState.Failed, totalBytes: assetSize, detail: detail);
            }

            _logger.Info($"Uploading GitHub release asset: {fileName} ({OperationDisplay.FormatBytes(assetSize)})");
            ReportAssetProgress(
                progress,
                assetPath,
                index,
                assets.Length,
                GitHubReleaseAssetProgressState.Uploading,
                totalBytes: assetSize);

            var assetWatch = Stopwatch.StartNew();
            var resp = UploadAsset(
                uploadUrl,
                assetPath,
                fileName,
                token,
                (transferred, total) => ReportAssetProgress(
                    progress,
                    assetPath,
                    index,
                    assets.Length,
                    GitHubReleaseAssetProgressState.Uploading,
                    transferred,
                    total),
                () => ValidateReleaseBeforeAssetMutationWithRetry(
                    $"GitHub pre-retry verification for '{fileName}'",
                    owner,
                    repo,
                    token,
                    apiBaseUrl,
                    releaseId,
                    tagName,
                    expectedReleaseBodyMarker,
                    expectedTagCommitSha,
                    requirePublishedStableRelease,
                    cancellationToken),
                () =>
                {
                    checkDraft?.Invoke();
                    return ReconcileReleaseAssetAfterUploadFailure(owner, repo, token, apiBaseUrl, releaseId, fileName, cancellationToken);
                },
                cancellationToken, checkDraft);
            var respText = resp.Content.ReadAsStringAsync().ConfigureAwait(false).GetAwaiter().GetResult();

            using (resp)
            {
                if (!resp.IsSuccessStatusCode)
                {
                    // Non-replacement idempotency: reruns can safely leave an existing asset untouched.
                    if (!replaceExistingAssets &&
                        (int)resp.StatusCode == 422 &&
                        IsAlreadyExistsValidationError(respText, fieldName: "name"))
                    {
                        if (!reusedExistingRelease)
                        {
                            ReportFailure("Unverified same-name asset appeared on a newly created release");
                            throw new InvalidOperationException(
                                $"GitHub release asset '{fileName}' appeared during first publication; refusing to accept unverified bytes.");
                        }

                        var skippedAssetId = ReadCurrentAssetIdWithRetry(
                            $"GitHub skipped asset identity verification for '{fileName}'",
                            owner,
                            repo,
                            token,
                            apiBaseUrl,
                            releaseId,
                            fileName,
                            cancellationToken);
                        verifiedAssetIds.Add(fileName, skippedAssetId);
                        assetWatch.Stop();
                        _logger.Info($"GitHub release asset '{fileName}' already exists; skipping upload after {OperationDisplay.FormatDuration(assetWatch.Elapsed)}.");
                        skippedAssets.Add(fileName);
                        ReportAssetProgress(
                            progress,
                            assetPath,
                            index,
                            assets.Length,
                            GitHubReleaseAssetProgressState.Skipped,
                            totalBytes: assetSize,
                            detail: "Already exists");
                        return;
                    }

                    if (replaceExistingAssets &&
                        (int)resp.StatusCode == 422 &&
                        IsAlreadyExistsValidationError(respText, fieldName: "name"))
                    {
                        ReportFailure("Unverified same-name asset appeared during replacement");
                        throw new InvalidOperationException(
                            $"GitHub release asset '{fileName}' appeared or changed after the verified replacement snapshot; refusing to skip unverified bytes.");
                    }

                    ReportFailure(TrimForMessage(respText));
                    throw new InvalidOperationException($"GitHub asset upload failed for '{fileName}' ({(int)resp.StatusCode} {resp.ReasonPhrase}). {TrimForMessage(respText)}");
                }
            }

            var uploadedAssetId = ReadUploadedAssetId(fileName, respText);
            ValidateUploadedAssetWithRetry(
                $"GitHub post-upload verification for '{fileName}'",
                owner,
                repo,
                token,
                apiBaseUrl,
                releaseId,
                tagName,
                expectedReleaseBodyMarker,
                expectedTagCommitSha,
                requirePublishedStableRelease,
                fileName,
                uploadedAssetId,
                cancellationToken);
            lock (verifiedAssetIds) verifiedAssetIds.Add(fileName, uploadedAssetId);

            assetWatch.Stop();
            completed[index] = fileName;
            ReportAssetProgress(
                progress,
                assetPath,
                index,
                assets.Length,
                GitHubReleaseAssetProgressState.Uploaded,
                assetSize,
                assetSize);
            var uploaded = Interlocked.Increment(ref uploadedCount);
            _logger.Success($"Uploaded GitHub release asset: {fileName} in {OperationDisplay.FormatDuration(assetWatch.Elapsed)} ({OperationDisplay.FormatBytes(assetSize)}). " +
                $"Batch uploads: {uploaded}/{assets.Length}.");
        }

        if (verifiedAssetIds.Count > 0) {
            ValidateFinalAssetSetWithRetry(
                "GitHub final release asset verification",
                owner,
                repo,
                token,
                apiBaseUrl,
                releaseId,
                tagName,
                expectedReleaseBodyMarker,
                expectedTagCommitSha,
                requirePublishedStableRelease,
                verifiedAssetIds,
                // Published-release workflows can attach their own assets while this publisher uploads.
                // Fresh drafts and explicit replacement recovery retain an exclusive asset set.
                requireExactAssetSet: replaceExistingAssets || (isDraft && !reusedExistingRelease),
                cancellationToken);
        }

        return skippedAssets;
    }

    internal static int[] AssetUploadOrder(string[] paths, int workers)
    {
        var indices = Enumerable.Range(0, paths.Length);
        return workers <= 1 ? indices.ToArray() :
            indices.OrderByDescending(index => new FileInfo(paths[index]).Length).ToArray();
    }

    private sealed class SerializedProgress(IGitHubReleaseProgressReporter reporter) : IGitHubReleaseProgressReporter
    {
        private readonly object gate = new();
        public void Report(GitHubReleaseAssetProgress update)
        {
            lock (gate) reporter.Report(update);
        }
    }

    private static HttpClient CreateSharedClient()
    {
        HttpMessageHandler handler;
#if NETFRAMEWORK
        handler = new HttpClientHandler
        {
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
        };
#else
        handler = new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            MaxConnectionsPerServer = 16
        };
#endif

        var client = new HttpClient(handler, disposeHandler: true)
        {
            Timeout = TimeSpan.FromMinutes(10)
        };
        client.DefaultRequestHeaders.UserAgent.Clear();
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("PowerForge", "1.0"));
        client.DefaultRequestHeaders.Accept.Clear();
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        client.DefaultRequestHeaders.Add("X-GitHub-Api-Version", "2022-11-28");
        return client;
    }

    private static string RemoveUploadUrlTemplate(string uploadUrl)
    {
        if (string.IsNullOrWhiteSpace(uploadUrl)) return uploadUrl;
        var idx = uploadUrl.IndexOf('{');
        return idx >= 0 ? uploadUrl.Substring(0, idx) : uploadUrl;
    }

    private static string NormalizeApiBaseUrl(string? apiBaseUrl)
        => string.IsNullOrWhiteSpace(apiBaseUrl)
            ? "https://api.github.com"
            : apiBaseUrl!.Trim().TrimEnd('/');

    internal static Uri BuildApiUri(string apiBaseUrl, string path)
        => new(NormalizeApiBaseUrl(apiBaseUrl) + path);

    private static string Serialize<T>(T value)
    {
        var serializer = new DataContractJsonSerializer(typeof(T));
        using var ms = new MemoryStream();
        serializer.WriteObject(ms, value);
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    private static T Deserialize<T>(string json)
    {
        var serializer = new DataContractJsonSerializer(typeof(T));
        using var ms = new MemoryStream(Encoding.UTF8.GetBytes(json ?? string.Empty));
        return (T)serializer.ReadObject(ms)!;
    }

    private static string TrimForMessage(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return string.Empty;
        var t = text!.Trim();
        return t.Length > 4000 ? t.Substring(0, 4000) + "..." : t;
    }

    private static bool IsAlreadyExistsValidationError(string? responseJson, string fieldName)
    {
        if (string.IsNullOrWhiteSpace(responseJson)) return false;
        try
        {
            var parsed = Deserialize<GitHubValidationErrorResponse>(responseJson!);
            var errors = parsed.Errors ?? Array.Empty<GitHubValidationError>();
            return errors.Any(e =>
                string.Equals(e.Code, "already_exists", StringComparison.OrdinalIgnoreCase) &&
                string.Equals(e.Field, fieldName, StringComparison.OrdinalIgnoreCase));
        }
        catch
        {
            // Best-effort parse only. If GitHub changes the error schema (or returns non-JSON), just treat it as non-matching.
            return false;
        }
    }

    [DataContract]
    private sealed class CreateReleaseRequest
    {
        [DataMember(Name = "tag_name", EmitDefaultValue = true)]
        public string TagName { get; set; } = string.Empty;

        [DataMember(Name = "target_commitish", EmitDefaultValue = false)]
        public string? TargetCommitish { get; set; }

        [DataMember(Name = "name", EmitDefaultValue = true)]
        public string Name { get; set; } = string.Empty;

        [DataMember(Name = "body", EmitDefaultValue = false)]
        public string? Body { get; set; }

        [DataMember(Name = "generate_release_notes", EmitDefaultValue = false)]
        public bool GenerateReleaseNotes { get; set; }

        [DataMember(Name = "draft", EmitDefaultValue = true)]
        public bool Draft { get; set; }

        [DataMember(Name = "prerelease", EmitDefaultValue = true)]
        public bool Prerelease { get; set; }
    }

    [DataContract]
    private sealed class CreateReleaseResponse
    {
        [DataMember(Name = "name")]
        public string? Name { get; set; }

        [DataMember(Name = "tag_name")]
        public string? TagName { get; set; }

        [DataMember(Name = "target_commitish")]
        public string? TargetCommitish { get; set; }

        [DataMember(Name = "html_url")]
        public string? HtmlUrl { get; set; }

        [DataMember(Name = "id")]
        public long Id { get; set; }

        [DataMember(Name = "upload_url")]
        public string? UploadUrl { get; set; }

        [DataMember(Name = "body")]
        public string? Body { get; set; }

        [DataMember(Name = "draft")]
        public bool Draft { get; set; }

        [DataMember(Name = "prerelease")]
        public bool Prerelease { get; set; }

        [DataMember(Name = "published_at")]
        public string? PublishedAt { get; set; }
    }

    [DataContract]
    private sealed class GitHubReleaseAssetResponse
    {
        [DataMember(Name = "id")]
        public long Id { get; set; }

        [DataMember(Name = "name")]
        public string? Name { get; set; }

        [DataMember(Name = "state")]
        public string? State { get; set; }

        [DataMember(Name = "digest")]
        public string? Digest { get; set; }
    }

    [DataContract]
    private sealed class GitHubValidationErrorResponse
    {
        [DataMember(Name = "message", EmitDefaultValue = false)]
        public string? Message { get; set; }

        [DataMember(Name = "errors", EmitDefaultValue = false)]
        public GitHubValidationError[]? Errors { get; set; }
    }

    [DataContract]
    private sealed class GitHubValidationError
    {
        [DataMember(Name = "resource", EmitDefaultValue = false)]
        public string? Resource { get; set; }

        [DataMember(Name = "code", EmitDefaultValue = false)]
        public string? Code { get; set; }

        [DataMember(Name = "field", EmitDefaultValue = false)]
        public string? Field { get; set; }

        [DataMember(Name = "message", EmitDefaultValue = false)]
        public string? Message { get; set; }
    }

    private sealed class GitHubReleaseApiResponse
    {
        public GitHubReleaseApiResponse(
            long id,
            string htmlUrl,
            string uploadUrl,
            bool reusedExistingRelease,
            string? body = null,
            bool isDraft = false,
            bool isPreRelease = false,
            string? publishedAt = null,
            string? targetCommitish = null,
            string? tagName = null,
            string? name = null)
        {
            Name = name;
            Id = id;
            HtmlUrl = htmlUrl;
            UploadUrl = uploadUrl;
            ReusedExistingRelease = reusedExistingRelease;
            Body = body;
            IsDraft = isDraft;
            IsPreRelease = isPreRelease;
            PublishedAt = publishedAt;
            TargetCommitish = targetCommitish;
            TagName = tagName;
        }

        public string? Name { get; }
        public long Id { get; }
        public string HtmlUrl { get; }
        public string UploadUrl { get; }
        public bool ReusedExistingRelease { get; }
        public string? Body { get; }
        public bool IsDraft { get; }
        public bool IsPreRelease { get; }
        public string? PublishedAt { get; }
        public string? TargetCommitish { get; }
        public string? TagName { get; }
    }
}
