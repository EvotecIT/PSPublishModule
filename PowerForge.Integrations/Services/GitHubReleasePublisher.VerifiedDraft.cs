using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;

namespace PowerForge;

public sealed partial class GitHubReleasePublisher
{
    internal static void ValidateDraftRequest(GitHubReleasePublishRequest request, string[] paths)
    {
        if (request.IsDraft || request.IsPreRelease || request.ReuseExistingReleaseOnConflict ||
            request.RequireExpectedExistingRelease || request.ExpectedExistingReleaseId.HasValue ||
            request.ReplaceExistingAssets || request.RequirePublishedStableRelease ||
            request.RevalidateBeforePromotion == null || request.CompleteRegistryVerification == null ||
            request.ExpectedTagCommitSha?.Length != 40 || !request.ExpectedTagCommitSha.All(Uri.IsHexDigit) ||
            !string.Equals(request.ExpectedTagCommitSha, request.Commitish, StringComparison.OrdinalIgnoreCase) ||
            request.IndependentDraftAssets.Length == 0 ||
            request.IndependentDraftAssets.Length >= paths.Length ||
            request.IndependentDraftAssets.Any(p => !paths.Contains(p, StringComparer.Ordinal)) ||
            paths.Select(Path.GetFileName).Distinct(StringComparer.OrdinalIgnoreCase).Count() != paths.Length)
            throw new InvalidOperationException("Draft staging requires a fresh release, exact revision and independent assets.");
    }

    private static void EnsureNoMatchingRelease(string owner, string repo, string token, string api, string tag,
        CancellationToken cancellation)
    {
        // Lookup by tag alone can miss a draft. Never adopt or replace a partial draft on retry.
        for (int page = 1; ; page++)
        {
            var uri = BuildApiUri(api, $"/repos/{owner}/{repo}/releases?per_page=100&page={page}");
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using var response = SharedClient.SendAsync(request, cancellation).GetAwaiter().GetResult();
            response.EnsureSuccessStatusCode();
            var releases = Deserialize<CreateReleaseResponse[]>(response.Content.ReadAsStringAsync().GetAwaiter().GetResult());
            foreach (var existing in releases)
                if (string.Equals(tag, existing.TagName, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException($"Inspect existing release {existing.Id} for '{tag}' before resuming. No assets were changed.");
            if (releases.Length < 100) return;
        }
    }

    internal static void RunDraftStages(Action<CancellationToken> upload, Action<CancellationToken> verify,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        // Keep registry recovery, checkpoint mutation and source checks on the caller.
        var worker = Task.Run(() =>
        {
            try { upload(stop.Token); }
            catch { stop.Cancel(); throw; }
        });
        try { verify(stop.Token); }
        catch (Exception failure)
        {
            stop.Cancel();
            try { worker.GetAwaiter().GetResult(); }
            catch when (failure is not OperationCanceledException || token.IsCancellationRequested) { }
            throw;
        }
        worker.GetAwaiter().GetResult();
        token.ThrowIfCancellationRequested();
    }

    private void PublishVerifiedDraft(GitHubReleasePublishRequest request, GitHubReleaseApiResponse draft,
        string[] paths, string api, GitHubReleasePublishResult result, CancellationToken token)
    {
        var owner = request.Owner;
        var repo = request.Repository;
        var key = request.Token;
        var tag = request.TagName;
        var revision = request.ExpectedTagCommitSha!;
        var ids = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        var early = request.IndependentDraftAssets;
        var late = paths.Except(early, StringComparer.Ordinal).ToArray();
        void CheckDraft(GitHubReleaseApiResponse current)
        {
            if (!current.IsDraft || current.IsPreRelease || current.Id != draft.Id ||
                !string.IsNullOrEmpty(current.PublishedAt) || current.TagName != tag ||
                current.Body != draft.Body || current.Name != draft.Name ||
                current.Name != (string.IsNullOrWhiteSpace(request.ReleaseName) ? tag : request.ReleaseName) ||
                !string.Equals(current.TargetCommitish, revision, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"Draft {draft.Id} no longer matches '{tag}' at {revision}.");
        }
        void Upload(string[] files, CancellationToken cancellation)
        {
            void RequirePrivateDraft() => ExecuteAssetVerificationWithRetry(
                $"GitHub draft {draft.Id} verification", Verify, cancellation);
            void Verify()
            {
                if (TryGetTagCommitSha(owner, repo, key, api, tag, cancellation) != null)
                    throw new InvalidOperationException($"Tag '{tag}' appeared during draft upload.");
                CheckDraft(GetReleaseById(owner, repo, key, api, draft.Id, cancellation));
            }
            UploadAssets(RemoveUploadUrlTemplate(draft.UploadUrl), files, key, owner, repo, api, draft.Id, tag,
                request.ExpectedReleaseBodyMarker, revision, false, true, false, false,
                result.ReplacedExistingAssets, result.UploadedAssets, request.Progress, cancellation, ids, RequirePrivateDraft);
        }

        bool promotionStarted = false;
        try
        {
            CheckDraft(draft);
            RunDraftStages(ct => Upload(early, ct), request.CompleteRegistryVerification!, token);
            request.RevalidateBeforePromotion!();
            Upload(late, token);
            EntityTagHeaderValue? validator = null;
            void VerifyPromotion()
            {
                var approved = request.RevalidateBeforePromotion!();
                if (TryGetTagCommitSha(owner, repo, key, api, tag, token) != null)
                    throw new InvalidOperationException($"GitHub tag '{tag}' appeared before promotion.");
                var inventory = ListReleaseAssets(owner, repo, key, api, draft.Id, token);
                if (inventory.Count != paths.Length) throw new InvalidOperationException("Draft inventory changed.");
                foreach (var path in paths)
                {
                    token.ThrowIfCancellationRequested();
                    var name = Path.GetFileName(path);
                    var remote = FindUniqueReleaseAsset(inventory, name);
                    if (!approved.TryGetValue(path, out var hash) || hash.Length != 64 || !hash.All(Uri.IsHexDigit))
                        throw new InvalidOperationException($"Missing approved digest for '{name}'.");
                    var digest = "sha256:" + hash;
                    if (remote == null || remote.Id != ids[name] || remote.State != "uploaded" ||
                        !string.Equals(remote.Digest, digest, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException($"Unverified draft asset '{name}'.");
                }

                CheckDraft(GetReleaseById(owner, repo, key, api, draft.Id, token, value => validator = value));
            }
            ExecuteAssetVerificationWithRetry("GitHub pre-promotion verification", VerifyPromotion, token);
            token.ThrowIfCancellationRequested();
            // Never replay an ambiguous PATCH. A later run must reconcile by exact ID.
            using var publish = new HttpRequestMessage(new HttpMethod("PATCH"),
                BuildApiUri(api, $"/repos/{owner}/{repo}/releases/{draft.Id}"))
            {
                Content = new StringContent("{\"draft\":false}", Encoding.UTF8, "application/json")
            };
            publish.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
            // Weak validators cannot be used with If-Match. Always verify the published state too.
            if (validator is { IsWeak: false } && validator.Tag != "*")
                publish.Headers.IfMatch.Add(validator);
            promotionStarted = true;
            using var response = SharedClient.SendAsync(publish, token).GetAwaiter().GetResult();
            response.EnsureSuccessStatusCode();
            ValidateFinalAssetSetWithRetry("GitHub promoted asset verification", owner, repo, key, api,
                draft.Id, tag, request.ExpectedReleaseBodyMarker, revision, true, ids, true, token);
            ExecuteAssetVerificationWithRetry("GitHub published metadata verification", () =>
            {
                var current = GetReleaseById(owner, repo, key, api, draft.Id, token);
                if (current.Id != draft.Id || current.IsDraft || current.IsPreRelease ||
                    current.TagName != tag || current.Name != draft.Name || current.Body != draft.Body ||
                    string.IsNullOrEmpty(current.PublishedAt))
                    throw new InvalidOperationException($"Published release {draft.Id} no longer matches the verified draft.");
                result.HtmlUrl = current.HtmlUrl;
            }, token);
        }
        catch (OperationCanceledException ex)
        {
            var state = promotionStarted ? "Promotion may have completed." : "Promotion was not attempted.";
            var message = $"Canceled. {state} Inspect GitHub release {draft.Id} for '{tag}' before retrying.";
            _logger.Warn(message);
            throw new OperationCanceledException(message, ex, ex.CancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new InvalidOperationException($"Inspect GitHub release {draft.Id} for '{tag}' before retrying. {ex.Message}", ex);
        }
    }
}
