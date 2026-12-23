using System.Net;
using System.Text;

namespace PowerForge.Tests;

public sealed partial class GitHubReleasePublisherTests
{
    [Fact]
    public void FailedUploadKeepsProgressUntilActiveWorkersDrainWithoutWaitingForQueuedItems()
    {
        var completion = new GitHubAssetCompletion();
        void Report(int index, GitHubReleaseAssetProgressState state) => completion.Update(
            new GitHubReleaseAssetProgress { Position = index, State = state, TotalAssets = 4 });
        Report(1, GitHubReleaseAssetProgressState.Uploading);
        Report(2, GitHubReleaseAssetProgressState.Failed);
        Assert.False(completion.Complete);
        Report(1, GitHubReleaseAssetProgressState.Uploaded);
        Assert.True(completion.FinishBatch());
        Assert.True(completion.Complete);
        Assert.False(completion.FinishBatch());
    }

    [Fact]
    public void LastPositionFinishingFirstDoesNotCompleteUploadProgress()
    {
        var completion = new GitHubAssetCompletion();
        int Report(int index, GitHubReleaseAssetProgressState state) => completion.Update(
            new GitHubReleaseAssetProgress { Position = index, State = state, TotalAssets = 2,
                TotalBytes = 10, BytesTransferred = 5 });
        Assert.Equal(50, Report(2, GitHubReleaseAssetProgressState.Uploaded));
        Assert.False(completion.Complete);
        Assert.Equal(75, Report(1, GitHubReleaseAssetProgressState.Uploading));
        Assert.Equal(75, Report(1, GitHubReleaseAssetProgressState.Uploading));
        Assert.Equal(100, Report(1, GitHubReleaseAssetProgressState.Skipped));
        Assert.True(completion.Complete);
    }

    private sealed class DrainProgress : IGitHubReleaseProgressReporter
    {
        internal readonly TaskCompletionSource<bool> Failed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal int Completed;

        public void Report(GitHubReleaseAssetProgress update)
        {
            if (update.State == GitHubReleaseAssetProgressState.Failed) Failed.TrySetResult(true);
            if (update.State == GitHubReleaseAssetProgressState.Uploaded) Interlocked.Increment(ref Completed);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FreshUploadsOverlapAndDrainStartedUploadsAfterFailure(bool failFirst)
    {
        int port = LoopbackHttpListener.GetCandidatePort();
        using var listener = LoopbackHttpListener.Start(ref port);
        var url = $"http://127.0.0.1:{port}/";
        var directory = Directory.CreateTempSubdirectory();
        var files = Enumerable.Range(1, 6).Select(i => Path.Combine(directory.FullName, $"{i}.zip")).ToArray();
        foreach (var file in files) File.WriteAllText(file, Path.GetFileName(file));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var uploaded = new Dictionary<string, object>();
        var pending = new List<(HttpListenerContext Context, string Name)>();
        var progress = new DrainProgress();
        var drained = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        static async Task Respond(HttpListenerContext context, object value, int status)
        {
            var bytes = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(value);
            context.Response.StatusCode = status;
            context.Response.ContentType = "application/json";
            context.Response.ContentLength64 = bytes.Length;
            await context.Response.OutputStream.WriteAsync(bytes);
            context.Response.Close();
        }
        var server = Task.Run(async () =>
        {
            try
            {
                var create = await listener.GetContextAsync().WaitAsync(timeout.Token);
                await create.Request.InputStream.CopyToAsync(Stream.Null);
                await Respond(create, new { id = 42, html_url = url, upload_url = url + "uploads", draft = false }, 201);
                int reads = 0;
                while (reads < files.Length + 1)
                {
                    var incoming = listener.GetContextAsync();
                    if (failFirst && await Task.WhenAny(incoming, drained.Task) == drained.Task) break;
                    var context = await incoming.WaitAsync(timeout.Token);
                    if (context.Request.HttpMethod == "GET")
                    {
                        reads++;
                        await Respond(context, uploaded.Values.ToArray(), 200);
                        continue;
                    }
                    var name = context.Request.QueryString["name"]!;
                    using var reader = new StreamReader(context.Request.InputStream);
                    Assert.Equal(name, await reader.ReadToEndAsync(timeout.Token));
                    pending.Add((context, name));
                    // Count actual in-flight HTTP requests, independently of configured concurrency.
                    if (pending.Count < 4 && uploaded.Count == 0) continue;
                    if (failFirst && uploaded.Count == 0)
                    {
                        // Fail while the other request is still waiting for its HTTP response.
                        await Respond(pending[0].Context, new { message = "invalid asset" }, 400);
                        pending.RemoveAt(0);
                        await progress.Failed.Task.WaitAsync(timeout.Token);
                    }
                    foreach (var item in pending.AsEnumerable().Reverse())
                    {
                        var asset = new { id = 101 + uploaded.Count, name = item.Name };
                        uploaded.Add(item.Name, asset);
                        await Respond(item.Context, asset, 201);
                    }
                    pending.Clear();
                }
            }
            finally { listener.Stop(); }
        });
        try
        {
            var logger = new BufferedLogger();
            GitHubReleasePublishResult Publish() => new GitHubReleasePublisher(logger).PublishRelease(new GitHubReleasePublishRequest
            {
                Owner = "EvotecIT", Repository = "example", Token = "synthetic-token",
                ApiBaseUrl = url, TagName = "v1.2.3", AssetFilePaths = files, Progress = progress
            }, cancellationToken: timeout.Token);
            if (failFirst)
            {
                var failure = Assert.Throws<InvalidOperationException>(Publish);
                drained.TrySetResult(true);
                await server;
                Assert.Contains("invalid asset", failure.Message);
                Assert.Equal(3, progress.Completed);
                Assert.Equal(uploaded.Count, progress.Completed);
                return;
            }
            var result = Publish();
            await server;
            Assert.True(result.AllAssetUploadsSucceeded);
            Assert.Equal(files.Select(Path.GetFileName), result.UploadedAssets);
            Assert.Equal(files.Length, uploaded.Count);
            Assert.Contains(logger.Entries, entry => entry.Message.Contains("6 assets, concurrency limit 4"));
            Assert.Contains(logger.Entries, entry => entry.Message.Contains("Batch uploads: 6/6"));
            Assert.Contains(logger.Entries, entry => entry.Message.Contains("asset upload phase completed in") &&
                entry.Message.Contains("6 uploaded, 0 skipped"));
        }
        finally
        {
            listener.Stop();
            directory.Delete(true);
        }
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, true, false)]
    [InlineData(false, false, true)]
    [InlineData(true, false, true)]
    [InlineData(false, true, true)]
    [InlineData(true, true, true)]
    public async Task PublishRelease_FreshReleaseAllowsConcurrentAssetsOnlyWhenPublished(
        bool appearDuringUploads, bool replaceExistingAssets, bool isDraft)
    {
        var port = GetAvailablePort();
        var apiBaseUrl = $"http://127.0.0.1:{port}/";
        using var listener = new HttpListener();
        listener.Prefixes.Add(apiBaseUrl);
        listener.Start();

        var assetDirectory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(assetDirectory);
        var firstAssetPath = Path.Combine(assetDirectory, "library.zip");
        var secondAssetPath = Path.Combine(assetDirectory, "tool.zip");
        await File.WriteAllTextAsync(firstAssetPath, "library");
        await File.WriteAllTextAsync(secondAssetPath, "tool");
        var requests = new List<string>();
        const string firstAsset = "{\"id\":100,\"name\":\"library.zip\"}";
        const string secondAsset = "{\"id\":200,\"name\":\"tool.zip\"}";
        const string otherAssets = "{\"id\":300,\"name\":\"plugin.zip\"}, {\"id\":301,\"name\":\"plugin.zip.sha256\"}";

        async Task Respond(HttpListenerContext context, string json, int statusCode = 200)
        {
            requests.Add($"{context.Request.HttpMethod} {context.Request.Url!.AbsolutePath}");
            await context.Request.InputStream.CopyToAsync(Stream.Null);
            var bytes = Encoding.UTF8.GetBytes(json);
            context.Response.StatusCode = statusCode;
            context.Response.ContentType = "application/json";
            context.Response.ContentLength64 = bytes.Length;
            await context.Response.OutputStream.WriteAsync(bytes);
            context.Response.Close();
        }

        var server = Task.Run(async () =>
        {
            await Respond(await listener.GetContextAsync(),
                $$"""{"id":42,"html_url":"{{apiBaseUrl}}release","upload_url":"{{apiBaseUrl}}uploads{?name,label}","draft":{{isDraft.ToString().ToLowerInvariant()}}}""", 201);
            var uploadedCount = 0;
            var readsAfterLastUpload = 0;
            while (true)
            {
                var context = await listener.GetContextAsync();
                if (context.Request.HttpMethod == "POST" && context.Request.Url!.AbsolutePath == "/uploads")
                {
                    uploadedCount++;
                    await Respond(context, uploadedCount == 1 ? firstAsset : secondAsset, 201);
                }
                else
                {
                    Assert.Equal("GET", context.Request.HttpMethod);
                    Assert.Equal("/repos/EvotecIT/example/releases/42/assets", context.Request.Url!.AbsolutePath);
                    var finalRead = uploadedCount == 2 && ++readsAfterLastUpload == 2;
                    var listedAssets = new List<string>();
                    if (uploadedCount > 0) listedAssets.Add(firstAsset);
                    if (uploadedCount > 1) listedAssets.Add(secondAsset);
                    if (appearDuringUploads || finalRead) listedAssets.Add(otherAssets);
                    await Respond(context, $"[{string.Join(",", listedAssets)}]");
                    if (finalRead) break;
                }
            }
        });

        try
        {
            var request = new GitHubReleasePublishRequest
            {
                Owner = "EvotecIT",
                Repository = "example",
                Token = "synthetic-token",
                ApiBaseUrl = apiBaseUrl,
                TagName = "v1.2.3",
                ReplaceExistingAssets = replaceExistingAssets,
                IsDraft = isDraft,
                AssetFilePaths = [firstAssetPath, secondAssetPath]
            };
            var publisher = new GitHubReleasePublisher(new NullLogger());
            if (isDraft)
            {
                var exception = Assert.Throws<InvalidOperationException>(() => publisher.PublishRelease(request));
                Assert.Contains("outside the authorized recovery set", exception.Message, StringComparison.OrdinalIgnoreCase);
            }
            else
            {
                var result = publisher.PublishRelease(request);
                Assert.True(result.Succeeded);
                Assert.True(result.AllAssetUploadsSucceeded);
                Assert.False(result.ReusedExistingRelease);
                Assert.Equal(["library.zip", "tool.zip"], result.UploadedAssets);
                Assert.Empty(result.ReplacedExistingAssets);
                Assert.Empty(result.SkippedExistingAssets);
            }

            await server.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(2, requests.Count(request => request == "POST /uploads"));
            Assert.DoesNotContain(requests, request => request.StartsWith("DELETE ", StringComparison.Ordinal));
        }
        finally
        {
            listener.Close();
            try
            {
                await server.WaitAsync(TimeSpan.FromSeconds(10));
            }
            catch (HttpListenerException) when (!listener.IsListening)
            {
                // A publisher failure can leave the server waiting for its next scripted request.
            }
            catch (ObjectDisposedException) when (!listener.IsListening)
            {
                // Listener shutdown must not replace the original publisher failure.
            }
            finally
            {
                Directory.Delete(assetDirectory, recursive: true);
            }
        }
    }
}
