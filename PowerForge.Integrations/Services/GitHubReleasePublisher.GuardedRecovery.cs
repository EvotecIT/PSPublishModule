using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;

namespace PowerForge;

public sealed partial class GitHubReleasePublisher
{
    /// <summary>Verifies write access and binds any existing public release to the authorized Git commit.</summary>
    internal GuardedReleaseRecovery InspectGuardedRecovery(
        string owner, string repository, string token, string tag, string revision, CancellationToken cancellationToken)
    {
        const string api = "https://api.github.com";
        var uri = BuildApiUri(api, $"/repos/{owner}/{repository}");
        using (var request = new HttpRequestMessage(HttpMethod.Get, uri))
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using var response = SharedClient.SendAsync(request, cancellationToken).ConfigureAwait(false).GetAwaiter().GetResult();
            if (!response.IsSuccessStatusCode)
                throw new InvalidOperationException($"GitHub repository '{owner}/{repository}' permission check failed (HTTP {(int)response.StatusCode}).");
            using var content = response.Content.ReadAsStreamAsync().ConfigureAwait(false).GetAwaiter().GetResult();
            using var document = JsonDocument.Parse(content);
            if (!document.RootElement.TryGetProperty("permissions", out var permissions) ||
                (!HasPermission(permissions, "push") && !HasPermission(permissions, "admin")))
                throw new InvalidOperationException($"GitHub repository '{owner}/{repository}' is not writable with the configured release token.");
        }

        GitHubReleaseApiResponse? release;
        try { release = GetReleaseByTag(owner, repository, token, api, tag, reusedExistingRelease: true, cancellationToken); }
        catch (GitHubApiRequestException exception) when (exception.StatusCode == HttpStatusCode.NotFound) { release = null; }
        var observed = TryGetTagCommitSha(owner, repository, token, api, tag, cancellationToken);
        if (release is null && observed is null)
            EnsureNoMatchingRelease(owner, repository, token, api, tag, cancellationToken);
        return ResolveGuardedRecovery(tag, revision, observed, release?.Id, release?.TagName,
            release?.IsDraft ?? false, release?.IsPreRelease ?? false, release?.PublishedAt);
    }

    internal static GuardedReleaseRecovery ResolveGuardedRecovery(
        string tag, string revision, string? observed, long? releaseId, string? tagName,
        bool isDraft, bool isPreRelease, string? publishedAt)
    {
        if (releaseId is null && observed is null)
            return new GuardedReleaseRecovery { TagName = tag };
        if (releaseId is null or <= 0 ||
            !string.Equals(tagName, tag, StringComparison.Ordinal) ||
            isDraft || isPreRelease || string.IsNullOrWhiteSpace(publishedAt) ||
            !string.Equals(observed, revision, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"GitHub tag '{tag}' is not an exact stable release at authorized commit '{revision}'.");

        return new GuardedReleaseRecovery
        {
            ReuseEnabled = true, TagName = tag, ReleaseId = releaseId, ModulePublished = true
        };
    }

    private static bool HasPermission(JsonElement permissions, string name)
        => permissions.ValueKind == JsonValueKind.Object &&
           permissions.TryGetProperty(name, out var property) && property.ValueKind == JsonValueKind.True;
}
