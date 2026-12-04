using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace PowerForge;

/// <summary>
/// GitHub Actions artifact cleanup service used to reclaim storage quota.
/// </summary>
public sealed class GitHubArtifactCleanupService
{
    private readonly ILogger _logger;
    private readonly HttpClient _client;
    private static readonly HttpClient SharedClient = CreateSharedClient();

    private static readonly string[] DefaultIncludePatterns =
    {
        "github-pages",
        "test-results*",
        "coverage*",
        "*-analysis*",
        "*-report*",
        "site-audit*",
        "seo-doctor*"
    };

    /// <summary>
    /// Creates a cleanup service with a logger and optional custom HTTP client.
    /// </summary>
    /// <param name="logger">Logger used for progress and diagnostics.</param>
    /// <param name="client">Optional HTTP client (for tests/custom transports).</param>
    public GitHubArtifactCleanupService(ILogger logger, HttpClient? client = null)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _client = client ?? SharedClient;
    }

    /// <summary>
    /// Executes a cleanup run against GitHub Actions artifacts.
    /// </summary>
    /// <param name="spec">Cleanup specification.</param>
    /// <returns>Run summary with planned/deleted items and counters.</returns>
    public GitHubArtifactCleanupResult Prune(GitHubArtifactCleanupSpec spec)
    {
        if (spec is null) throw new ArgumentNullException(nameof(spec));

        var normalized = NormalizeSpec(spec);
        var allArtifacts = ListArtifacts(normalized.ApiBaseUri, normalized.Repository, normalized.Token, normalized.PageSize, normalized.ExactIncludeNames);
        var now = DateTimeOffset.UtcNow;
        var ageCutoff = normalized.MaxAgeDays is > 0
            ? now.AddDays(-normalized.MaxAgeDays.Value)
            : (DateTimeOffset?)null;

        var matched = allArtifacts
            .Where(a => MatchesAnyPattern(a.Name, normalized.IncludeNames, defaultWhenEmpty: true))
            .Where(a => !MatchesAnyPattern(a.Name, normalized.ExcludeNames, defaultWhenEmpty: false))
            .ToArray();

        var planned = new List<GitHubArtifactCleanupItem>();
        var keptByRecentWindow = 0;
        var keptByAgeThreshold = 0;

        foreach (var byName in matched.GroupBy(a => a.Name, StringComparer.OrdinalIgnoreCase))
        {
            var ordered = byName
                .OrderByDescending(GetSortTimestamp)
                .ThenByDescending(a => a.Id)
                .ToArray();
            var nonExpiredIndex = 0;

            for (var index = 0; index < ordered.Length; index++)
            {
                var artifact = ordered[index];
                if (artifact.Expired)
                {
                    planned.Add(ToItem(artifact, reason: "expired"));
                    continue;
                }

                if (nonExpiredIndex < normalized.KeepLatestPerName)
                {
                    keptByRecentWindow++;
                    nonExpiredIndex++;
                    continue;
                }
                nonExpiredIndex++;

                if (ageCutoff is not null && GetSortTimestamp(artifact) > ageCutoff.Value)
                {
                    keptByAgeThreshold++;
                    continue;
                }

                planned.Add(ToItem(artifact, reason: BuildSelectionReason(normalized, ageCutoff)));
            }
        }

        var orderedPlanned = planned
            .OrderBy(a => a.UpdatedAt ?? a.CreatedAt ?? DateTimeOffset.MinValue)
            .ThenBy(a => a.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(a => a.Id)
            .Take(normalized.MaxDelete)
            .ToArray();

        var result = new GitHubArtifactCleanupResult
        {
            Repository = normalized.Repository,
            IncludeNames = normalized.IncludeNames,
            ExcludeNames = normalized.ExcludeNames,
            KeepLatestPerName = normalized.KeepLatestPerName,
            MaxAgeDays = normalized.MaxAgeDays is > 0 ? normalized.MaxAgeDays : null,
            MaxDelete = normalized.MaxDelete,
            DryRun = normalized.DryRun,
            ScannedArtifacts = allArtifacts.Length,
            MatchedArtifacts = matched.Length,
            KeptByRecentWindow = keptByRecentWindow,
            KeptByAgeThreshold = keptByAgeThreshold,
            Planned = orderedPlanned,
            PlannedDeletes = orderedPlanned.Length,
            PlannedDeleteBytes = orderedPlanned.Sum(p => p.SizeInBytes),
            Success = true
        };

        _logger.Info($"GitHub artifacts scanned: {result.ScannedArtifacts}, matched: {result.MatchedArtifacts}, planned: {result.PlannedDeletes}.");

        if (normalized.DryRun || orderedPlanned.Length == 0)
        {
            if (normalized.DryRun)
                _logger.Info("GitHub artifact cleanup dry-run enabled. No delete requests were sent.");
            return result;
        }

        var deleted = new List<GitHubArtifactCleanupItem>();
        var failed = new List<GitHubArtifactCleanupItem>();

        foreach (var item in orderedPlanned)
        {
            var deleteResult = DeleteArtifact(normalized.ApiBaseUri, normalized.Repository, normalized.Token, item.Id);
            if (deleteResult.Ok)
            {
                deleted.Add(item);
                _logger.Verbose($"Deleted artifact #{item.Id} ({item.Name}).");
                continue;
            }

            item.DeleteStatusCode = deleteResult.StatusCode;
            item.DeleteError = deleteResult.Error;
            failed.Add(item);
            _logger.Warn($"Failed to delete artifact #{item.Id} ({item.Name}): {deleteResult.Error}");
        }

        result.Deleted = deleted.ToArray();
        result.Failed = failed.ToArray();
        result.DeletedArtifacts = deleted.Count;
        result.DeletedBytes = deleted.Sum(p => p.SizeInBytes);
        result.FailedDeletes = failed.Count;
        result.Success = failed.Count == 0 || !normalized.FailOnDeleteError;

        if (!result.Success)
            result.Message = "One or more artifact delete operations failed.";
        else if (failed.Count > 0)
            result.Message = "Cleanup finished with non-fatal delete errors.";

        return result;
    }

    private sealed record GitHubArtifactRecord
    {
        public long Id { get; set; }
        public string Name { get; set; } = string.Empty;
        public long SizeInBytes { get; set; }
        public DateTimeOffset? CreatedAt { get; set; }
        public DateTimeOffset? UpdatedAt { get; set; }
        public bool Expired { get; set; }
        public long? WorkflowRunId { get; set; }
    }

    private sealed class NormalizedSpec
    {
        public Uri ApiBaseUri { get; set; } = new Uri("https://api.github.com/", UriKind.Absolute);
        public string Repository { get; set; } = string.Empty;
        public string Token { get; set; } = string.Empty;
        public string[] IncludeNames { get; set; } = Array.Empty<string>();
        public string[] ExactIncludeNames { get; set; } = Array.Empty<string>();
        public string[] ExcludeNames { get; set; } = Array.Empty<string>();
        public int KeepLatestPerName { get; set; }
        public int? MaxAgeDays { get; set; }
        public int MaxDelete { get; set; }
        public int PageSize { get; set; }
        public bool DryRun { get; set; }
        public bool FailOnDeleteError { get; set; }
    }

    private NormalizedSpec NormalizeSpec(GitHubArtifactCleanupSpec spec)
    {
        var repository = NormalizeRepository(spec.Repository);
        if (string.IsNullOrWhiteSpace(repository))
            throw new InvalidOperationException("Repository is required (owner/repo).");

        var token = (spec.Token ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(token))
            throw new InvalidOperationException("GitHub token is required.");

        var include = NormalizePatterns(spec.IncludeNames);
        var exactInclude = NormalizeExactNames(spec.ExactIncludeNames);
        if (include.Length > 0 && exactInclude.Length > 0)
            throw new InvalidOperationException("IncludeNames and ExactIncludeNames cannot be combined.");
        if (exactInclude.Length > 0)
            include = exactInclude;
        else if (include.Length == 0)
            include = DefaultIncludePatterns.ToArray();

        var exclude = NormalizePatterns(spec.ExcludeNames);

        return new NormalizedSpec
        {
            ApiBaseUri = NormalizeApiBaseUri(spec.ApiBaseUrl),
            Repository = repository,
            Token = token,
            IncludeNames = include,
            ExactIncludeNames = exactInclude,
            ExcludeNames = exclude,
            KeepLatestPerName = Math.Max(0, spec.KeepLatestPerName),
            MaxAgeDays = spec.MaxAgeDays is < 1 ? null : spec.MaxAgeDays,
            MaxDelete = Math.Max(1, spec.MaxDelete),
            PageSize = Clamp(spec.PageSize, 1, 100),
            DryRun = spec.DryRun,
            FailOnDeleteError = spec.FailOnDeleteError
        };
    }

    private GitHubArtifactRecord[] ListArtifacts(Uri apiBaseUri, string repository, string token, int pageSize, string[] exactIncludeNames)
    {
        const int maxAttempts = 3;
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                var artifacts = ListArtifactsAttempt(apiBaseUri, repository, token, pageSize, exactIncludeNames, out var firstShortPage);
                if (firstShortPage is null)
                    return artifacts;

                var verificationPageSize = pageSize == 100 ? 50 : 100;
                var verified = ListArtifactsAttempt(apiBaseUri, repository, token, verificationPageSize, exactIncludeNames,
                    out var verificationShortPage);
                if (verificationShortPage is null)
                    return verified;

                var terminalPages = $"The initial scan returned a short result at {firstShortPage}. " +
                                    $"The verification scan returned a short result at {verificationShortPage}.";
                if (!artifacts.OrderBy(a => a.Id).SequenceEqual(verified.OrderBy(a => a.Id)))
                    throw new ArtifactListingChangedException(
                        $"GitHub artifact records changed when verifying the terminal page. {terminalPages} No deletions were attempted.");

                // Only records with enough newer copies in this inventory qualify for pruning.
                // Omitting records can retain more artifacts, but cannot make another artifact qualify.
                _logger.Warn($"GitHub reported more artifacts than it returned. " +
                             $"Two scans with different page sizes confirmed the same {verified.Length} artifact records. {terminalPages}");
                return verified;
            }
            catch (ArtifactListingChangedException exception)
            {
                if (attempt == maxAttempts)
                    throw new InvalidOperationException($"GitHub artifact listing remained unstable after {maxAttempts} attempts. {exception.Message}", exception);

                // Offset pages can shift while another workflow uploads or removes artifacts.
                // Discard the entire inventory, including earlier exact-name queries, before retrying.
                _logger.Warn($"GitHub artifact inventory changed during listing (attempt {attempt}/{maxAttempts}). " +
                             $"{exception.Message} Restarting from the first page.");
            }
        }
    }

    private sealed class ArtifactListingChangedException : Exception
    {
        public ArtifactListingChangedException(string message) : base(message) { }
    }

    private GitHubArtifactRecord[] ListArtifactsAttempt(Uri apiBaseUri, string repository, string token, int pageSize,
        string[] exactIncludeNames, out string? firstShortPage)
    {
        firstShortPage = null;
        var records = new List<GitHubArtifactRecord>();
        var seenIds = new HashSet<long>();
        var names = exactIncludeNames.Length == 0 ? new string?[] { null } : exactIncludeNames;
        foreach (var name in names)
        {
            var page = 1;
            var listedForName = 0;
            int? totalCount = null;
            var previousPageAdvertisedNext = false;
            while (true)
            {
                var query = $"actions/artifacts?per_page={pageSize}&page={page}";
                if (name is not null)
                    query += $"&name={Uri.EscapeDataString(name)}";
                var uri = BuildApiUri(apiBaseUri, repository, query);
                using var request = new HttpRequestMessage(HttpMethod.Get, uri);
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

                using var response = _client.SendAsync(request).ConfigureAwait(false).GetAwaiter().GetResult();
                var body = response.Content.ReadAsStringAsync().ConfigureAwait(false).GetAwaiter().GetResult();
                if (!response.IsSuccessStatusCode)
                    throw BuildHttpFailure("listing artifacts", response, body);

                using var doc = JsonDocument.Parse(body);
                var root = doc.RootElement;
                if (!root.TryGetProperty("total_count", out var totalElement) ||
                    totalElement.ValueKind != JsonValueKind.Number ||
                    !totalElement.TryGetInt32(out var currentTotal) || currentTotal < 0)
                    throw new InvalidOperationException("GitHub artifact listing did not contain a valid total_count.");
                totalCount ??= currentTotal;
                if (currentTotal != totalCount.Value)
                    throw new ArtifactListingChangedException(
                        $"GitHub artifact total_count changed from {totalCount.Value} during listing at " +
                        $"{DescribeListingProgress(page, pageSize, currentTotal, listedForName)}. No deletions were attempted.");

                if (!root.TryGetProperty("artifacts", out var artifactsElement) || artifactsElement.ValueKind != JsonValueKind.Array)
                    throw new InvalidOperationException("GitHub artifact listing did not contain an artifacts array.");

                var pageCount = 0;
                foreach (var item in artifactsElement.EnumerateArray())
                {
                    var artifact = ParseArtifact(item);
                    if (artifact.Id <= 0 || string.IsNullOrWhiteSpace(artifact.Name) ||
                        artifact.CreatedAt is null || artifact.UpdatedAt is null ||
                        artifact.UpdatedAt < artifact.CreatedAt)
                        throw new InvalidOperationException("GitHub artifact listing contained an artifact without a valid ID, name, or timestamps; no deletions were attempted.");
                    if (name is not null && !string.Equals(artifact.Name, name, StringComparison.Ordinal))
                        throw new InvalidOperationException($"GitHub artifact name filter returned an unexpected name for '{name}'.");
                    if (!seenIds.Add(artifact.Id))
                        throw new ArtifactListingChangedException(
                            $"GitHub artifact listing repeated artifact #{artifact.Id} at " +
                            $"{DescribeListingProgress(page, pageSize, currentTotal, listedForName + pageCount)}. No deletions were attempted.");
                    records.Add(artifact);
                    pageCount++;
                }

                listedForName += pageCount;
                if (listedForName > totalCount.Value)
                    throw new ArtifactListingChangedException(
                        $"GitHub artifact listing exceeded total_count at " +
                        $"{DescribeListingProgress(page, pageSize, currentTotal, listedForName)}. No deletions were attempted.");
                if (listedForName == totalCount.Value)
                    break;
                var advertisesNext = HasNextPage(response);
                if (pageCount < pageSize)
                {
                    var progress = DescribeListingProgress(page, pageSize, currentTotal, listedForName);
                    if (advertisesNext || (pageCount == 0 && previousPageAdvertisedNext))
                        throw new ArtifactListingChangedException(
                            $"GitHub artifact listing ended before total_count was reached at {progress}. No deletions were attempted.");

                    firstShortPage ??= progress;
                    break;
                }

                previousPageAdvertisedNext = advertisesNext;
                page++;
            }
        }

        return records.ToArray();
    }

    private static string DescribeListingProgress(int page, int pageSize, int totalCount, int collected)
        => $"page {page} (page size {pageSize}, total_count={totalCount}, {collected} unique artifacts collected)";

    private static bool HasNextPage(HttpResponseMessage response)
        => response.Headers.TryGetValues("Link", out var links) &&
           links.Any(link => link.IndexOf("rel=\"next\"", StringComparison.OrdinalIgnoreCase) >= 0);

    private (bool Ok, int? StatusCode, string? Error) DeleteArtifact(Uri apiBaseUri, string repository, string token, long artifactId)
    {
        var uri = BuildApiUri(apiBaseUri, repository, $"actions/artifacts/{artifactId}");
        using var request = new HttpRequestMessage(HttpMethod.Delete, uri);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

        using var response = _client.SendAsync(request).ConfigureAwait(false).GetAwaiter().GetResult();
        if (response.StatusCode == HttpStatusCode.NoContent || response.StatusCode == HttpStatusCode.NotFound || (int)response.StatusCode == 410)
            return (true, (int)response.StatusCode, null);

        var body = response.Content.ReadAsStringAsync().ConfigureAwait(false).GetAwaiter().GetResult();
        var error = BuildHttpFailure("deleting artifact", response, body).Message;
        return (false, (int)response.StatusCode, error);
    }

    private static DateTimeOffset GetSortTimestamp(GitHubArtifactRecord artifact)
        => artifact.UpdatedAt ?? artifact.CreatedAt ?? DateTimeOffset.MinValue;

    private static GitHubArtifactCleanupItem ToItem(GitHubArtifactRecord record, string? reason)
    {
        return new GitHubArtifactCleanupItem
        {
            Id = record.Id,
            Name = record.Name,
            SizeInBytes = record.SizeInBytes,
            CreatedAt = record.CreatedAt,
            UpdatedAt = record.UpdatedAt,
            Expired = record.Expired,
            WorkflowRunId = record.WorkflowRunId,
            Reason = reason
        };
    }

    private static string BuildSelectionReason(NormalizedSpec spec, DateTimeOffset? ageCutoff)
    {
        if (ageCutoff is null)
            return $"older-than-keep-window:{spec.KeepLatestPerName}";

        return $"older-than-keep-window:{spec.KeepLatestPerName};older-than-days:{spec.MaxAgeDays}";
    }

    private static string[] NormalizePatterns(string[]? patterns)
    {
        return (patterns ?? Array.Empty<string>())
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Select(p => p.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static string[] NormalizeExactNames(string[]? names)
    {
        if (names?.Any(string.IsNullOrWhiteSpace) == true)
            throw new InvalidOperationException("ExactIncludeNames cannot contain an empty name.");
        var normalized = (names ?? Array.Empty<string>())
            .Select(name => name.Trim())
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        if (normalized.Any(name => name.Contains('*') || name.Contains('?') || name.StartsWith("re:", StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("ExactIncludeNames accepts exact artifact names only; wildcards and regular expressions are not supported.");
        if (normalized.Distinct(StringComparer.OrdinalIgnoreCase).Count() != normalized.Length)
            throw new InvalidOperationException("ExactIncludeNames cannot contain names that differ only by case.");
        return normalized;
    }

    private static bool MatchesAnyPattern(string value, string[] patterns, bool defaultWhenEmpty)
    {
        if (patterns is null || patterns.Length == 0)
            return defaultWhenEmpty;

        foreach (var pattern in patterns)
        {
            if (MatchSinglePattern(value, pattern))
                return true;
        }

        return false;
    }

    private static bool MatchSinglePattern(string value, string pattern)
    {
        if (string.IsNullOrWhiteSpace(pattern))
            return false;

        var trimmed = pattern.Trim();
        if (trimmed.StartsWith("re:", StringComparison.OrdinalIgnoreCase))
        {
            var expression = trimmed.Substring(3);
            if (string.IsNullOrWhiteSpace(expression))
                return false;

            return Regex.IsMatch(value, expression, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        }

        if (!trimmed.Contains('*') && !trimmed.Contains('?'))
            return string.Equals(value, trimmed, StringComparison.OrdinalIgnoreCase);

        var regexPattern = "^" + Regex.Escape(trimmed)
            .Replace("\\*", ".*")
            .Replace("\\?", ".") + "$";

        return Regex.IsMatch(value, regexPattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }

    private static GitHubArtifactRecord ParseArtifact(JsonElement artifact)
    {
        if (!TryGetProperty(artifact, "expired", out var expired) ||
            expired.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            throw new InvalidOperationException("GitHub artifact listing contained an artifact without a valid expired flag; no deletions were attempted.");

        var workflowRunId = TryGetProperty(artifact, "workflow_run", out var workflowElement) &&
                            workflowElement.ValueKind == JsonValueKind.Object &&
                            TryGetProperty(workflowElement, "id", out var workflowIdElement) &&
                            workflowIdElement.ValueKind == JsonValueKind.Number
            ? workflowIdElement.GetInt64()
            : (long?)null;

        return new GitHubArtifactRecord
        {
            Id = TryGetInt64(artifact, "id"),
            Name = TryGetString(artifact, "name") ?? string.Empty,
            SizeInBytes = TryGetInt64(artifact, "size_in_bytes"),
            Expired = expired.GetBoolean(),
            CreatedAt = TryGetDateTimeOffset(artifact, "created_at"),
            UpdatedAt = TryGetDateTimeOffset(artifact, "updated_at"),
            WorkflowRunId = workflowRunId
        };
    }

    private static bool TryGetProperty(JsonElement element, string propertyName, out JsonElement value)
    {
        if (element.ValueKind == JsonValueKind.Object && element.TryGetProperty(propertyName, out value))
            return true;

        value = default;
        return false;
    }

    private static string? TryGetString(JsonElement element, string propertyName)
    {
        if (!TryGetProperty(element, propertyName, out var value))
            return null;

        return value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    }

    private static long TryGetInt64(JsonElement element, string propertyName)
    {
        if (!TryGetProperty(element, propertyName, out var value))
            return 0;

        if (value.ValueKind != JsonValueKind.Number)
            return 0;

        return value.TryGetInt64(out var parsed) ? parsed : 0;
    }

    private static DateTimeOffset? TryGetDateTimeOffset(JsonElement element, string propertyName)
    {
        var text = TryGetString(element, propertyName);
        if (string.IsNullOrWhiteSpace(text))
            return null;

        return DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsed)
            ? parsed
            : (DateTimeOffset?)null;
    }

    private static Exception BuildHttpFailure(string operation, HttpResponseMessage response, string? body)
    {
        var status = (int)response.StatusCode;
        var reason = response.ReasonPhrase ?? "HTTP error";
        var trimmedBody = TrimForMessage(body);
        var rateLimitHint = BuildRateLimitHint(response);
        var details = string.IsNullOrWhiteSpace(trimmedBody) ? reason : $"{reason}. {trimmedBody}";
        if (!string.IsNullOrWhiteSpace(rateLimitHint))
            details = $"{details} {rateLimitHint}";

        return new InvalidOperationException($"GitHub API error while {operation} (HTTP {status}). {details}".Trim());
    }

    private static string? BuildRateLimitHint(HttpResponseMessage response)
    {
        if (response.StatusCode != HttpStatusCode.Forbidden)
            return null;

        if (!response.Headers.TryGetValues("X-RateLimit-Remaining", out var remainingValues))
            return null;

        var remaining = (remainingValues ?? Array.Empty<string>()).FirstOrDefault();
        if (!string.Equals(remaining, "0", StringComparison.OrdinalIgnoreCase))
            return null;

        var resetText = string.Empty;
        if (response.Headers.TryGetValues("X-RateLimit-Reset", out var resetValues))
        {
            var raw = (resetValues ?? Array.Empty<string>()).FirstOrDefault();
            if (long.TryParse(raw, out var epoch))
            {
                var resetUtc = DateTimeOffset.FromUnixTimeSeconds(epoch).UtcDateTime;
                resetText = $"Rate limit resets at {resetUtc:O} UTC.";
            }
        }

        return string.IsNullOrWhiteSpace(resetText)
            ? "GitHub API rate limit exceeded."
            : $"GitHub API rate limit exceeded. {resetText}";
    }

    private static string TrimForMessage(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return string.Empty;

        var normalized = text!.Trim();
        const int maxLength = 2000;
        if (normalized.Length <= maxLength)
            return normalized;

        return normalized.Substring(0, maxLength) + "...";
    }

    private static string NormalizeRepository(string? repository)
    {
        if (string.IsNullOrWhiteSpace(repository))
            return string.Empty;

        var normalized = repository!.Trim().Trim('"').Trim();
        normalized = normalized.Trim('/');
        return normalized;
    }

    private static Uri NormalizeApiBaseUri(string? apiBaseUrl)
    {
        var raw = (apiBaseUrl ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(raw))
            return new Uri("https://api.github.com/", UriKind.Absolute);

        if (!raw.EndsWith("/", StringComparison.Ordinal))
            raw += "/";

        if (!Uri.TryCreate(raw, UriKind.Absolute, out var uri))
            throw new InvalidOperationException($"Invalid GitHub API base URL: {apiBaseUrl}");

        if (!uri.Scheme.Equals(Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) &&
            !uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"Unsupported GitHub API base URL scheme: {uri.Scheme}");

        return uri;
    }

    private static Uri BuildApiUri(Uri apiBaseUri, string repository, string relativePathWithQuery)
    {
        var repoPath = repository.Trim().Trim('/');
        var relative = $"repos/{repoPath}/{relativePathWithQuery.TrimStart('/')}";
        return new Uri(apiBaseUri, relative);
    }

    private static int Clamp(int value, int min, int max)
    {
        if (value < min) return min;
        if (value > max) return max;
        return value;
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
            Timeout = TimeSpan.FromMinutes(5)
        };
        client.DefaultRequestHeaders.UserAgent.Clear();
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("PowerForge", "1.0"));
        client.DefaultRequestHeaders.Accept.Clear();
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        client.DefaultRequestHeaders.Add("X-GitHub-Api-Version", "2022-11-28");
        return client;
    }
}
