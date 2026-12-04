using System.Net;
using System.Text;
using System.Text.Json;

namespace PowerForge.Tests;

public sealed class GitHubArtifactCleanupListingTests
{
    [Theory]
    [InlineData("count-change")]
    [InlineData("duplicate")]
    [InlineData("short-page")]
    [InlineData("excess-count")]
    public void Prune_ChangingListing_RestartsAndUsesOnlyCompleteFreshInventory(string change)
    {
        using var handler = new ListingHandler();
        AddUnstableAttempt(handler, change);
        handler.Add(1, Page(2, Artifact(11, 1), Artifact(12, 30)));
        using var client = new HttpClient(handler);

        var result = new GitHubArtifactCleanupService(new NullLogger(), client).Prune(Spec());

        Assert.True(result.Success);
        Assert.Equal(2, result.ScannedArtifacts);
        Assert.Equal(1, result.KeptByRecentWindow);
        Assert.Equal(12, Assert.Single(result.Deleted).Id);
        Assert.Equal(new long[] { 12 }, handler.DeletedIds);
        Assert.Equal(new[] { 1, 2, 1 }, handler.Pages);
        Assert.Empty(handler.Responses);
    }

    [Theory]
    [InlineData("count-change", 2, 2)]
    [InlineData("duplicate", 3, 2)]
    [InlineData("short-page", 3, 2)]
    [InlineData("excess-count", 3, 4)]
    public void Prune_PersistentListingInstability_ReportsPaginationAndStopsWithoutDeleting(
        string change, int reportedTotal, int collected)
    {
        using var handler = new ListingHandler();
        for (var attempt = 0; attempt < 3; attempt++)
            AddUnstableAttempt(handler, change);
        using var client = new HttpClient(handler);

        var failure = Assert.Throws<InvalidOperationException>(() =>
            new GitHubArtifactCleanupService(new NullLogger(), client).Prune(Spec()));

        Assert.Contains("no deletions were attempted", failure.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("page 2", failure.Message);
        Assert.Contains($"total_count={reportedTotal}", failure.Message);
        Assert.Contains($"{collected} unique artifacts collected", failure.Message);
        Assert.Equal(new[] { 1, 2, 1, 2, 1, 2 }, handler.Pages);
        Assert.Empty(handler.Responses);
        Assert.Empty(handler.DeletedIds);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    public void Prune_StableTerminalCountMismatch_UsesConfirmedArtifactsForRetention(int pageSize)
    {
        using var handler = new ListingHandler();
        var newest = Artifact(11, 1);
        var next = Artifact(12, 14);
        var oldest = Artifact(13, 30);
        if (pageSize == 2)
        {
            handler.Add(1, Page(4, newest, next), pageSize: 2, nextPage: true);
            handler.Add(2, Page(4, oldest), pageSize: 2);
        }
        else
        {
            handler.Add(1, Page(4, newest, next, oldest), pageSize: 3);
            handler.Add(2, Page(4), pageSize: 3);
        }
        handler.Add(1, Page(4, newest, next, oldest), pageSize: 100);
        using var client = new HttpClient(handler);
        var spec = Spec();
        spec.KeepLatestPerName = 2;
        spec.PageSize = pageSize;

        var result = new GitHubArtifactCleanupService(new NullLogger(), client).Prune(spec);

        Assert.Equal(3, result.ScannedArtifacts);
        Assert.Equal(2, result.KeptByRecentWindow);
        Assert.Equal(13, Assert.Single(result.Deleted).Id);
        Assert.Equal(new long[] { 13 }, handler.DeletedIds);
    }

    [Fact]
    public void Prune_ChangingTerminalRecords_StopsWithoutDeleting()
    {
        using var handler = new ListingHandler();
        var newest = Artifact(11, 1);
        var oldest = Artifact(12, 30);
        var replacement = Artifact(13, 30);
        for (var attempt = 0; attempt < 3; attempt++)
        {
            handler.Add(1, Page(3, newest, oldest), pageSize: 3);
            handler.Add(1, Page(4, newest, replacement), pageSize: 100);
        }
        using var client = new HttpClient(handler);
        var spec = Spec();
        spec.PageSize = 3;

        var failure = Assert.Throws<InvalidOperationException>(() =>
            new GitHubArtifactCleanupService(new NullLogger(), client).Prune(spec));

        Assert.Contains("artifact records changed", failure.Message);
        Assert.Contains("page 1 (page size 3, total_count=3, 2 unique artifacts collected)", failure.Message);
        Assert.Contains("page 1 (page size 100, total_count=4, 2 unique artifacts collected)", failure.Message);
        Assert.Empty(handler.Responses);
        Assert.Empty(handler.DeletedIds);
    }

    [Theory]
    [InlineData("")]
    [InlineData(",\"expired\":\"false\"")]
    public void Prune_InvalidExpiryInOverstatedInventory_StopsWithoutDeleting(string expiredProperty)
    {
        using var handler = new ListingHandler();
        var unknownExpiry = JsonSerializer.Deserialize<JsonElement>(
            "{\"id\":11,\"name\":\"reports\",\"created_at\":\"2025-01-02T00:00:00Z\",\"updated_at\":\"2025-01-02T00:00:00Z\"" +
            expiredProperty + "}");
        handler.Add(1, Page(3, unknownExpiry, Artifact(12, 400)));
        using var client = new HttpClient(handler);

        var failure = Assert.Throws<InvalidOperationException>(() =>
            new GitHubArtifactCleanupService(new NullLogger(), client).Prune(Spec()));

        Assert.Contains("valid expired flag", failure.Message);
        Assert.Empty(handler.Responses);
        Assert.Empty(handler.DeletedIds);
    }

    [Fact]
    public void Prune_LaterExactNameChanges_RestartsAllNamesBeforePlanning()
    {
        using var handler = new ListingHandler();
        handler.Add(1, Page(1, Artifact(999, 60, "first")), "first");
        handler.Add(1, Page(3, Artifact(998, 60, "second"), Artifact(997, 50, "second")), "second");
        handler.Add(2, Page(2, Artifact(996, 40, "second")), "second");
        handler.Add(1, Page(1, Artifact(11, 1, "first")), "first");
        handler.Add(1, Page(2, Artifact(21, 1, "second"), Artifact(22, 30, "second")), "second");
        using var client = new HttpClient(handler);
        var spec = Spec();
        spec.IncludeNames = Array.Empty<string>();
        spec.ExactIncludeNames = new[] { "first", "second" };

        var result = new GitHubArtifactCleanupService(new NullLogger(), client).Prune(spec);

        Assert.Equal(3, result.ScannedArtifacts);
        Assert.Equal(22, Assert.Single(result.Deleted).Id);
        Assert.Equal(new long[] { 22 }, handler.DeletedIds);
        Assert.Empty(handler.Responses);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Prune_MalformedOrFailedListing_IsNotRetriedOrDeleted(bool malformed)
    {
        using var handler = new ListingHandler();
        handler.Add(1, malformed ? "{\"total_count\":1,\"artifacts\":[{\"id\":7,\"name\":\"reports\"}]}" : "{}",
            status: malformed ? HttpStatusCode.OK : HttpStatusCode.Forbidden);
        using var client = new HttpClient(handler);

        Assert.Throws<InvalidOperationException>(() =>
            new GitHubArtifactCleanupService(new NullLogger(), client).Prune(Spec()));

        Assert.Equal(new[] { 1 }, handler.Pages);
        Assert.Empty(handler.Responses);
        Assert.Empty(handler.DeletedIds);
    }

    private static GitHubArtifactCleanupSpec Spec() => new()
    {
        Repository = "owner/repository",
        Token = "synthetic-token",
        IncludeNames = new[] { "reports" },
        KeepLatestPerName = 1,
        MaxAgeDays = 7,
        PageSize = 2,
        DryRun = false
    };

    private static void AddUnstableAttempt(ListingHandler handler, string change)
    {
        handler.Add(1, Page(3, Artifact(999, 60), Artifact(998, 50)), nextPage: true);
        handler.Add(2, change switch
        {
            "count-change" => Page(2, Artifact(997, 40)),
            "duplicate" => Page(3, Artifact(998, 50)),
            "short-page" => Page(3),
            "excess-count" => Page(3, Artifact(997, 40), Artifact(996, 30)),
            _ => throw new ArgumentException(nameof(change))
        });
    }

    private static object Artifact(long id, int ageDays, string name = "reports") => new
    {
        id,
        name,
        size_in_bytes = 100,
        created_at = DateTimeOffset.UtcNow.AddDays(-ageDays).ToString("O"),
        updated_at = DateTimeOffset.UtcNow.AddDays(-ageDays).ToString("O"),
        expired = false
    };

    private static string Page(int count, params object[] artifacts) =>
        JsonSerializer.Serialize(new { total_count = count, artifacts });

    private sealed class ListingHandler : HttpMessageHandler
    {
        public Queue<(int Page, string? Name, string Body, HttpStatusCode Status, int? PageSize, bool NextPage)> Responses { get; } = new();
        public List<int> Pages { get; } = new();
        public List<long> DeletedIds { get; } = new();

        public void Add(int page, string body, string? name = null, HttpStatusCode status = HttpStatusCode.OK, int? pageSize = null, bool nextPage = false) =>
            Responses.Enqueue((page, name, body, status, pageSize, nextPage));

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Method == HttpMethod.Delete)
            {
                // No deletion can precede the last complete inventory, including all exact names.
                Assert.Empty(Responses);
                DeletedIds.Add(long.Parse(request.RequestUri!.Segments.Last()));
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent));
            }

            Assert.Equal(HttpMethod.Get, request.Method);
            var response = Responses.Dequeue();
            var query = request.RequestUri!.Query;
            Assert.Contains($"&page={response.Page}", query);
            if (response.PageSize is int pageSize) Assert.Contains($"?per_page={pageSize}&", query);
            Assert.Equal(response.Name is null, !query.Contains("&name="));
            if (response.Name is not null) Assert.Contains($"&name={response.Name}", query);
            Pages.Add(response.Page);
            var message = new HttpResponseMessage(response.Status)
            {
                Content = new StringContent(response.Body, Encoding.UTF8, "application/json")
            };
            if (response.NextPage)
                message.Headers.Add("Link", $"<https://api.github.com/repositories/123/actions/artifacts?page={response.Page + 1}>; rel=\"next\"");
            return Task.FromResult(message);
        }
    }
}
