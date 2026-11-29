using System.Net;
using System.Text.Json.Nodes;
using PowerForge.Web.Cli;

namespace PowerForge.Tests;

public sealed partial class CloudflareIncrementalCachePurgeTests
{
    [Fact]
    public void OverflowPurge_ShouldPurgeGeneratedDirectoryAndRetainExactUrls()
    {
        const string baseUrl = "https://example.test/site/";
        var root = NewTempDirectory();
        try
        {
            var unchanged = Entry("index.html", 'b');
            var previousPath = WriteManifest(root, "previous.json", [unchanged], baseUrl: baseUrl);
            var currentFiles = Enumerable.Range(0, CloudflareIncrementalCachePurger.MaxIncrementalTargets + 1)
                .Select(index => Entry($"api/{index}.html", 'a'))
                .Concat([unchanged, Entry("api-notes/index.html", 'a')])
                .ToArray();
            var currentPath = WriteManifest(root, "current.json", currentFiles, baseUrl: baseUrl);
            var handler = new RecordingHandler(SuccessResponse(), SuccessResponse());
            using var client = NewClient(handler);

            var result = CloudflareIncrementalCachePurger.Purge(
                ZoneId, "secret-token", baseUrl, currentPath, previousPath,
                dryRun: false, logger: null, client,
                alwaysPurgePaths: ["/api/example.html?format=json"], purgeOverflowPrefixes: ["/api/"]);

            Assert.True(result.Success, result.Message);
            Assert.False(result.UsedFallback);
            Assert.Equal(CloudflareCachePurgeMode.Prefixes, result.ActualMode);
            Assert.Equal(3, result.TargetCount);
            Assert.Equal(1, result.PrefixCount);
            Assert.Collection(handler.Bodies,
                body => Assert.Equal("example.test/site/api/", Assert.Single(JsonNode.Parse(body)!["prefixes"]!.AsArray())!.GetValue<string>()),
                body => Assert.Equal(
                    ["https://example.test/site/api-notes/index.html", "https://example.test/site/api/example.html?format=json"],
                    JsonNode.Parse(body)!["files"]!.AsArray().Select(value => value!.GetValue<string>())));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void OverflowPurge_ShouldReportFailureWhenFilesAreRejectedAfterPrefixSucceeds()
    {
        var root = NewTempDirectory();
        try
        {
            var previousPath = WriteManifest(root, "previous.json", []);
            var currentFiles = Enumerable.Range(0, CloudflareIncrementalCachePurger.MaxIncrementalTargets + 1)
                .Select(index => Entry($"api/{index}.html", 'a'))
                .Append(Entry("index.html", 'b'))
                .ToArray();
            var currentPath = WriteManifest(root, "current.json", currentFiles);
            using var rejection = new HttpResponseMessage(HttpStatusCode.BadRequest)
            {
                Content = new StringContent("""{"success":false,"errors":[{"code":1004,"message":"Invalid URL"}]}""")
            };
            var handler = new RecordingHandler(SuccessResponse(), rejection);
            using var client = NewClient(handler);

            var result = CloudflareIncrementalCachePurger.Purge(
                ZoneId, "secret-token", "https://example.test/", currentPath, previousPath,
                dryRun: false, logger: null, client, purgeOverflowPrefixes: ["/api/"]);

            Assert.False(result.Success);
            Assert.False(result.UsedFallback);
            Assert.Equal(2, result.RequestCount);
            Assert.Contains("Invalid URL", result.Message, StringComparison.Ordinal);
            Assert.Collection(handler.Bodies,
                body => Assert.NotNull(JsonNode.Parse(body)!["prefixes"]),
                body => Assert.NotNull(JsonNode.Parse(body)!["files"]));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/../private/")]
    [InlineData("//another.test/docs/")]
    public void OverflowPurge_ShouldRejectPrefixesThatCanEscapeTheSiteDirectory(string prefix)
    {
        Assert.Throws<InvalidDataException>(() =>
            CloudflareIncrementalCachePurger.ResolveOverflowPrefixes("https://example.test/site/", [prefix]));
    }
}
