using System.Net;
using System.Security.Cryptography;
using System.Text.Json;

namespace PowerForge.Tests;

public sealed class ReleaseThroughputTests : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("release-throughput-");
    private const string Sha = "0011223344556677889900112233445566778899";
    public void Dispose() => root.Delete(true);

    private string Asset(string name, string content)
    {
        string path = Path.Combine(root.FullName, name);
        File.WriteAllText(path, content);
        return path;
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, true)]
    [InlineData(7200, true)]
    [InlineData(86400, true)]
    [InlineData(86401, false)]
    public void VerifiedRecoveryValidatesIndexingTimeBeforePublishing(int seconds, bool valid)
    {
        var options = new PowerForgeReleaseGitHubOptions
        {
            Commitish = Sha, RequirePublishedModuleAssets = true, RequirePublishedNuGetAssets = true,
            PublishedModuleSource = "https://www.powershellgallery.com/api/v2",
            RecoverPublishedRegistryAssetsBeforeGitHubRelease = true,
            NuGetIndexingTimeoutSeconds = seconds
        };
        if (valid)
            ReleaseGitHubPublisher.ValidateVerifiedGitHubRecoveryConfiguration(options);
        else
            Assert.Contains("NuGetIndexingTimeoutSeconds", Assert.Throws<InvalidOperationException>(() =>
                ReleaseGitHubPublisher.ValidateVerifiedGitHubRecoveryConfiguration(options)).Message);
    }

    [Fact]
    public void OnlyIndependentCheckpointedToolsCanOverlapRegistryVerification()
    {
        string digest = new('a', 64);
        var options = new PowerForgeReleaseGitHubOptions
        {
            Commitish = Sha, RequirePublishedModuleAssets = true, RequirePublishedNuGetAssets = true,
            RecoverPublishedRegistryAssetsBeforeGitHubRelease = true
        };
        var request = new PowerForgeReleaseRequest { ExpectedSourceRevision = Sha };
        string[] paths = ["tool.zip", "package.nupkg", "package.zip", "unverified.zip", "module.zip", "metadata.json"];
        var result = new PowerForgeReleaseResult
        {
            ReleaseAssets = paths,
            ReleaseAssetEntries = paths.Select(path => new PowerForgeReleaseAssetEntry
            {
                StagedPath = path, StagedSha256 = digest, IsFinalPackageOutput = true,
                Source = ReleaseToolPlanner.NativePowerForgeArchiveSource,
                Category = path switch
                {
                    "module.zip" => PowerForgeReleaseAssetCategory.Module,
                    "metadata.json" => PowerForgeReleaseAssetCategory.Metadata,
                    _ => PowerForgeReleaseAssetCategory.Tool
                }
            }).ToArray(),
            ReleaseValidationIntegrity = new(paths, paths.Where(p => p != "unverified.zip").ToDictionary(p => p, _ => digest))
        };
        string[] Eligible() => ReleaseGitHubPublisher.IndependentDraftAssets(options, result, request);
        Assert.Equal(["tool.zip"], Eligible());
        options.ReuseExistingRelease = true;
        Assert.Empty(Eligible());
        options.ReuseExistingRelease = false;
        request.ExpectedSourceRevision = new string('b', 40);
        Assert.Empty(Eligible());
        request.ExpectedSourceRevision = Sha;
        result.ReleaseAssetEntries[0].StagedSha256 = new string('c', 64);
        Assert.Empty(Eligible());
    }

    [Fact]
    public void FreshUploadsStartLargestFirstAndKeepStableTiesAndRecoveryOrder()
    {
        string[] paths = [Asset("first", "a"), Asset("big", "abcd"), Asset("same", "x"), Asset("mid", "yz")];
        Assert.Equal([1, 3, 0, 2], GitHubReleasePublisher.AssetUploadOrder(paths, 4));
        Assert.Equal([0, 1, 2, 3], GitHubReleasePublisher.AssetUploadOrder(paths, 1));
    }

    [Fact]
    public void IndexingUsesBoundedBackoffAndHonorsLongerRateLimits()
    {
        TimeSpan Delay(int misses, int? retry = null) =>
            PublishedNuGetAssetRecoveryService.IndexingDelay(TimeSpan.FromSeconds(5), misses,
                retry.HasValue ? TimeSpan.FromSeconds(retry.Value) : null);
        Assert.Equal(new double[] { 5, 10, 20, 30, 30 }, Enumerable.Range(0, 5).Select(i => Delay(i).TotalSeconds));
        Assert.Equal(90, Delay(5, 90).TotalSeconds);
        Assert.Equal(30, Delay(5, 1).TotalSeconds);
    }

    [Fact]
    public void StagingCleanupCanReuseAnEarlierVerifiedCopyButNeverAChangedCopy()
    {
        var cache = new SignedFileCache();
        int calls = 0;
        string Sign(string path) { calls++; File.AppendAllText(path, "-signed"); return path; }
        string Verify(string path) { Assert.Equal("payload-signed", File.ReadAllText(path)); return path; }
        string Stage(string name) => cache.Sign(Asset(name, "payload"), "same policy", Sign, Verify, out _);
        var original = Stage("original.dll");
        File.Delete(Stage("temporary.dll"));
        var next = Stage("new-stage.dll");
        Assert.Equal(1, calls);
        File.Delete(next);
        File.WriteAllText(original, "corrupt");
        Stage("fresh.dll");
        Assert.Equal(2, calls);
    }

    [Fact]
    public void CancellationDrainsDraftWorkerBeforeReturning()
    {
        using var started = new ManualResetEventSlim();
        using var stop = new CancellationTokenSource();
        bool drained = false;
        Assert.ThrowsAny<OperationCanceledException>(() => GitHubReleasePublisher.RunDraftStages(token =>
        {
            started.Set();
            try { token.WaitHandle.WaitOne(TimeSpan.FromSeconds(10)); token.ThrowIfCancellationRequested(); }
            finally { drained = true; }
        }, token =>
        {
            Assert.True(started.Wait(TimeSpan.FromSeconds(10)));
            stop.Cancel();
            token.ThrowIfCancellationRequested();
        }, stop.Token));
        Assert.True(drained);
    }

    [Theory]
    [InlineData("success")]
    [InlineData("registry-timeout")]
    [InlineData("tamper")]
    [InlineData("retry-upload-read")]
    [InlineData("retry-promotion-read")]
    [InlineData("published-title")]
    [InlineData("published-body")]
    [InlineData("canceled")]
    [InlineData("precondition")]
    [InlineData("prior-draft")]
    [InlineData("external-promotion")]
    [InlineData("renamed")]
    [InlineData("changed-id")]
    [InlineData("source-changed")]
    [InlineData("unplanned")]
    public async Task OnlyVerifiedFreshDraftCanBecomePublic(string scenario)
    {
        var early = Asset("tool.zip", "tool");
        var late = Asset("package.nupkg", "local");
        int port = LoopbackHttpListener.GetCandidatePort();
        using var listener = LoopbackHttpListener.Start(ref port);
        var api = $"http://127.0.0.1:{port}/";
        using var first = new ManualResetEventSlim();
        var uploads = new Dictionary<string, byte[]>();
        int promotions = 0, creates = 0, validations = 0;
        bool verified = false, interrupted = false;
        int attempts = 0, delays = 0;
        bool success = scenario is "success" or "retry-upload-read" or "retry-promotion-read";
        object Release() => new { id = 42, tag_name = "v1",
            name = (scenario == "renamed" && validations == 2) ||
                   (scenario == "published-title" && promotions > 0) ? "other" : "v1",
            body = scenario == "published-body" && promotions > 0 ? "changed" : null,
            draft = promotions == 0 && !(scenario == "external-promotion" && creates > 0),
            target_commitish = Sha, html_url = api + "release", upload_url = api + "uploads{?name,label}",
            published_at = promotions == 0 ? null : "2026-01-02T03:04:05Z" };
        using var stopping = new CancellationTokenSource();
        var server = Task.Run(async () =>
        {
            while (!stopping.IsCancellationRequested)
            {
                HttpListenerContext ctx;
                try { ctx = await listener.GetContextAsync(); }
                catch (HttpListenerException) when (stopping.IsCancellationRequested) { return; }
                catch (ObjectDisposedException) when (stopping.IsCancellationRequested) { return; }
                var req = ctx.Request;
                string path = req.Url!.AbsolutePath;
                object data = Release();
                using var response = ctx.Response;
                if (path.Contains("/git/ref/"))
                {
                    if (promotions == 0) response.StatusCode = 404;
                    else data = new { @object = new { type = "commit", sha = Sha } };
                }
                else if (path.EndsWith("/uploads"))
                {
                    using var bytes = new MemoryStream();
                    await req.InputStream.CopyToAsync(bytes);
                    var name = req.QueryString["name"]!;
                    uploads.Add(name, bytes.ToArray());
                    if (name == "tool.zip") first.Set();
                    else Assert.True(verified);
                    data = new { id = uploads.Count, name, state = "uploaded" };
                    response.StatusCode = 201;
                }
                else if (path.EndsWith("/assets"))
                {
                    var items = uploads.Select((pair, i) => (object)new
                    {
                        id = scenario == "changed-id" && verified ? 123 : i + 1,
                        name = pair.Key, state = "uploaded",
                        digest = "sha256:" + (scenario == "tamper" ? "bad" : Convert.ToHexString(SHA256.HashData(pair.Value)))
                    }).ToList();
                    if (scenario == "unplanned") items.Add(new { id = 90, name = "stray" });
                    data = items;
                }
                else if (path.EndsWith("/releases/42") && req.HttpMethod == "GET")
                {
                    if (!interrupted && ((scenario == "retry-upload-read" && uploads.Count == 0) ||
                        (scenario == "retry-promotion-read" && validations == 2)))
                    {
                        interrupted = true;
                        response.StatusCode = 503;
                    }
                    if (scenario != "retry-upload-read")
                        response.Headers["ETag"] = scenario == "retry-promotion-read" ? "W/\"weak\"" : "\"verified\"";
                }
                else if (req.HttpMethod == "PATCH")
                {
                    attempts++;
                    if (scenario.StartsWith("retry-", StringComparison.Ordinal)) Assert.Null(req.Headers["If-Match"]);
                    else Assert.Equal("\"verified\"", req.Headers["If-Match"]);
                    if (scenario == "precondition")
                    {
                        response.StatusCode = 412;
                        response.Close();
                        continue;
                    }
                    using var body = await JsonDocument.ParseAsync(req.InputStream);
                    Assert.False(body.RootElement.GetProperty("draft").GetBoolean());
                    promotions++;
                    data = Release();
                }
                else if (req.HttpMethod == "POST")
                {
                    using var body = await JsonDocument.ParseAsync(req.InputStream);
                    Assert.True(body.RootElement.GetProperty("draft").GetBoolean());
                    creates++;
                    response.StatusCode = 201;
                }
                else if (path.EndsWith("/releases"))
                    data = scenario == "prior-draft" ? new[] { Release() } : Array.Empty<object>();
                var payload = JsonSerializer.SerializeToUtf8Bytes(data);
                response.ContentType = "application/json";
                response.ContentLength64 = payload.Length;
                await response.OutputStream.WriteAsync(payload);
            }
        });
        var request = new GitHubReleasePublishRequest
        {
            Owner = "local", Repository = "fixture", ApiBaseUrl = api, Token = "test", TagName = "v1",
            Commitish = Sha, ExpectedTagCommitSha = Sha, AssetFilePaths = [early, late],
            IndependentDraftAssets = [early],
            CompleteRegistryVerification = token =>
            {
                Assert.True(first.Wait(TimeSpan.FromSeconds(10), token));
                if (scenario == "canceled") throw new OperationCanceledException(token);
                if (scenario == "registry-timeout") throw new TimeoutException("Indexing timeout");
                File.WriteAllText(late, "registry");
                verified = true;
            },
            RevalidateBeforePromotion = () =>
            {
                if (++validations == 2 && scenario == "source-changed") throw new InvalidOperationException("Changed");
                return new[] { early, late }.ToDictionary(p => p, p => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(p))));
            }
        };
        try
        {
            var publisher = new GitHubReleasePublisher(new NullLogger(), (_, _) => Interlocked.Increment(ref delays));
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            if (success)
                Assert.True(publisher.PublishRelease(request, timeout.Token).Succeeded);
            else if (scenario == "canceled")
            {
                var canceled = Assert.ThrowsAny<OperationCanceledException>(() => publisher.PublishRelease(request, timeout.Token));
                Assert.Contains("Inspect GitHub release 42", canceled.Message);
                Assert.Contains("not attempted", canceled.Message);
            }
            else
            {
                var error = Assert.Throws<InvalidOperationException>(() => publisher.PublishRelease(request, timeout.Token));
                if (scenario == "registry-timeout") Assert.Contains("Indexing timeout", error.Message);
                if (scenario == "tamper") Assert.Contains("Unverified draft asset", error.Message);
                if (scenario == "source-changed") Assert.Contains("Changed", error.Message);
                if (scenario == "renamed") Assert.Contains("no longer matches", error.Message);
                if (scenario == "external-promotion") Assert.Empty(uploads);
                if (scenario.StartsWith("published-")) Assert.Contains("Published release 42", error.Message);
                if (scenario == "precondition") Assert.Contains("412", error.Message);
            }
        }
        finally
        {
            // Stop can abort a pending accept before IsListening changes on Windows.
            stopping.Cancel();
            listener.Stop();
            await server.WaitAsync(TimeSpan.FromSeconds(5));
        }
        Assert.Equal(scenario.StartsWith("retry-") ? 1 : 0, delays);
        Assert.Equal(success || scenario.StartsWith("published-") ? 1 : 0, promotions);
        Assert.Equal(promotions + (scenario == "precondition" ? 1 : 0), attempts);
        Assert.Equal(scenario == "prior-draft" ? 0 : 1, creates);
        if (success) Assert.Equal("registry"u8.ToArray(), uploads["package.nupkg"]);
        if (scenario == "registry-timeout") Assert.Equal("tool.zip", Assert.Single(uploads.Keys));
    }
}
