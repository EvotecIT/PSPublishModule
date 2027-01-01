using System.Net;
using System.Net.Http;
using System.Net.Sockets;

namespace PowerForge.Tests;

public sealed class ManagedModuleGalleryUploadRecoveryTests
{
    private static readonly ManagedModuleRepository Gallery = new("PSGallery", ManagedModuleCatalogDefaults.PowerShellGalleryV2);

    [Fact]
    public async Task Publish_reports_the_servers_answer_when_it_refuses_the_package_before_reading_it()
    {
        using var temp = new TemporaryDirectory();
        var path = Path.Combine(temp.Path, "Company.Tools.1.0.0.nupkg");
        File.WriteAllBytes(path, new byte[16 * 1024 * 1024]);
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            var refusal = RefuseAfterHeadersAsync(listener);
            var repository = new ManagedModuleRepository("Local", $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/api/v2/package");
            var client = new ManagedModuleRepositoryClient(new NullLogger());

            var failure = await Assert.ThrowsAsync<ManagedModuleRepositoryException>(() => client.PublishPackageAsync(repository, path));

            Assert.Equal(413, failure.StatusCode);
            await refusal;
        }
        finally
        {
            listener.Stop();
        }
    }

    [Theory]
    [InlineData(2, 0.5)]
    [InlineData(100, 10)]
    [InlineData(-0.001, 10)]
    public void Uploads_wait_for_the_servers_answer_for_a_part_of_the_request_timeout(double requestTimeout, double expectedWait)
    {
        var options = new ManagedModuleRepositoryClientOptions { RequestTimeout = TimeSpan.FromSeconds(requestTimeout) };

        using var handler = Assert.IsType<SocketsHttpHandler>(ManagedModuleRepositoryClient.CreateDefaultHttpMessageHandler(options));

        Assert.Equal(TimeSpan.FromSeconds(expectedWait), handler.Expect100ContinueTimeout);
    }

    [Fact]
    public async Task Publish_sends_the_package_without_asking_when_the_server_rejects_the_question()
    {
        using var temp = new TemporaryDirectory();
        var (path, bytes) = CreatePackage(temp);
        using var handler = new GalleryHandler(bytes, Respond(HttpStatusCode.ExpectationFailed), Respond(HttpStatusCode.Created));
        using var http = new HttpClient(handler);
        var client = CreateClient(http, new NullLogger());

        var result = await client.PublishPackageAsync(Gallery, path);

        Assert.True(result.Published);
        Assert.Equal(new bool?[] { true, false }, handler.AskedFirst);
    }

    private static async Task RefuseAfterHeadersAsync(TcpListener listener)
    {
        using var connection = await listener.AcceptTcpClientAsync();
        connection.LingerState = new LingerOption(true, 0);
        var stream = connection.GetStream();
        using var reader = new StreamReader(stream, leaveOpen: true);
        while (!string.IsNullOrEmpty(await reader.ReadLineAsync())) { }
        await stream.WriteAsync("HTTP/1.1 413 Payload Too Large\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"u8.ToArray());
        await Task.Delay(200);
    }

    [Theory]
    [InlineData(false, null)]
    [InlineData(true, null)]
    [InlineData(false, "https://www.powershellgallery.com/api/v2/package")]
    [InlineData(false, "https://www.powershellgallery.com/api/v2/package/")]
    public async Task Publish_confirms_an_accepted_upload_without_repeating_it(bool serverError, string? directEndpoint)
    {
        using var temp = new TemporaryDirectory();
        var (path, bytes) = CreatePackage(temp, directEndpoint is null ? "1.0.0" : "1.0.0.0");
        var logger = new BufferedLogger();
        const string secret = "sentinel-upload-api-key";
        using var handler = new GalleryHandler(bytes, serverError ? Respond(HttpStatusCode.ServiceUnavailable) : ResetConnection,
            Respond(HttpStatusCode.OK, bytes))
        {
            UploadEndpoint = directEndpoint ?? "https://www.powershellgallery.com/api/v2/package"
        };
        using var http = new HttpClient(handler);
        var client = CreateClient(http, logger);

        var repository = directEndpoint is null ? Gallery : new ManagedModuleRepository("Public", directEndpoint);
        var result = await client.PublishPackageAsync(repository, path, credential: null, apiKey: secret, force: false, CancellationToken.None);

        Assert.True(result.Published);
        Assert.Equal(new[] { HttpMethod.Put, HttpMethod.Get }, handler.Methods);
        Assert.Contains("matching the exact package bytes", result.Message);
        var messages = string.Join("\n", logger.Entries.Select(entry => entry.Message));
        Assert.Contains("'Company.Tools' version '1.0.0' to www.powershellgallery.com", messages);
        Assert.Contains(serverError ? "HTTP 503" : "socket error ConnectionReset", messages);
        Assert.DoesNotContain(secret, messages);
    }

    [Theory]
    [InlineData(HttpStatusCode.Created, false, false)]
    [InlineData(HttpStatusCode.Conflict, false, false)]
    [InlineData(HttpStatusCode.Created, true, false)]
    [InlineData(HttpStatusCode.Created, false, true)]
    [InlineData(HttpStatusCode.Created, false, true, true)]
    public async Task Publish_retries_the_same_bytes_only_after_gallery_reports_the_exact_version_missing(
        HttpStatusCode retryStatus, bool rateLimited, bool replaceOriginal, bool sizeRejected = false)
    {
        using var temp = new TemporaryDirectory();
        var (path, bytes) = CreatePackage(temp);
        var missing = Respond(HttpStatusCode.NotFound);
        var firstUpload = sizeRejected ? Respond(HttpStatusCode.RequestEntityTooLarge) : rateLimited ? Respond(HttpStatusCode.TooManyRequests) : ResetConnection;
        HttpResponseMessage FirstReadback()
        {
            if (replaceOriginal)
                File.WriteAllBytes(path, TestPackageFactory.CreateBytes("Company.Tools", "2.0.0"));
            return missing();
        }

        var steps = new List<Func<HttpResponseMessage>> { firstUpload, FirstReadback, missing, missing, missing, Respond(retryStatus) };
        if (retryStatus == HttpStatusCode.Conflict)
            steps.Add(Respond(HttpStatusCode.OK, bytes));
        using var handler = new GalleryHandler(bytes, steps.ToArray());
        using var http = new HttpClient(handler);
        var client = CreateClient(http, new NullLogger());

        var result = await client.PublishPackageAsync(Gallery, path);

        Assert.True(result.Published);
        Assert.Equal(path, result.PackagePath);
        Assert.Equal(2, handler.Methods.Count(method => method == HttpMethod.Put));
        Assert.All(handler.Methods.Skip(1).Take(4), method => Assert.Equal(HttpMethod.Get, method));
        Assert.Equal(HttpMethod.Put, handler.Methods[5]);
        Assert.Equal(retryStatus == HttpStatusCode.Conflict ? 7 : 6, handler.Methods.Count);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Publish_keeps_uploading_while_the_gallery_refuses_the_package(bool acceptedInTheEnd)
    {
        using var temp = new TemporaryDirectory();
        var (path, bytes) = CreatePackage(temp);
        var missing = Respond(HttpStatusCode.NotFound);
        var refusal = Respond(HttpStatusCode.RequestEntityTooLarge);
        Func<HttpResponseMessage>[] refused = { refusal, missing, missing, missing, missing };
        using var handler = new GalleryHandler(bytes, refused.Concat(refused)
            .Concat(acceptedInTheEnd ? new[] { Respond(HttpStatusCode.Created) } : refused).ToArray());
        using var http = new HttpClient(handler);
        var client = CreateClient(http, new NullLogger(), TimeSpan.Zero, TimeSpan.Zero);

        if (acceptedInTheEnd)
            Assert.True((await client.PublishPackageAsync(Gallery, path)).Published);
        else
            Assert.Contains("after 3 upload attempt(s)",
                (await Assert.ThrowsAsync<ManagedModuleRepositoryException>(() => client.PublishPackageAsync(Gallery, path))).Message);

        Assert.Equal(3, handler.Methods.Count(method => method == HttpMethod.Put));
    }

    [Theory]
    [InlineData(HttpStatusCode.OK, "bytes differ")]
    [InlineData(HttpStatusCode.Forbidden, "inconclusive (HTTP 403)")]
    public async Task Publish_stops_if_gallery_readback_differs_or_cannot_be_verified(HttpStatusCode status, string reason)
    {
        using var temp = new TemporaryDirectory();
        var (path, bytes) = CreatePackage(temp);
        var different = TestPackageFactory.CreateBytes("Company.Tools", "1.0.0",
            files: new Dictionary<string, string> { ["Company.Tools.psm1"] = "different content" });
        using var handler = new GalleryHandler(bytes, ResetConnection, Respond(status, different));
        using var http = new HttpClient(handler);
        var client = CreateClient(http, new NullLogger());

        var error = await Assert.ThrowsAsync<ManagedModuleRepositoryException>(() => client.PublishPackageAsync(Gallery, path));

        Assert.Contains(reason, error.Message);
        Assert.Contains("socket error ConnectionReset", error.Message);
        Assert.DoesNotContain("sentinel-upload-api-key", error.ToString());
        Assert.Equal(new[] { HttpMethod.Put, HttpMethod.Get }, handler.Methods);
    }

    [Fact]
    public async Task Publish_does_not_reconcile_or_retry_after_caller_cancellation()
    {
        using var temp = new TemporaryDirectory();
        var (path, bytes) = CreatePackage(temp);
        using var cancellation = new CancellationTokenSource();
        using var handler = new GalleryHandler(bytes, () =>
        {
            cancellation.Cancel();
            throw new OperationCanceledException(cancellation.Token);
        });
        using var http = new HttpClient(handler);
        var client = CreateClient(http, new NullLogger());

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            client.PublishPackageAsync(Gallery, path, cancellationToken: cancellation.Token));

        Assert.Equal(new[] { HttpMethod.Put }, handler.Methods);
    }

    [Fact]
    public async Task Publish_does_not_forward_default_client_credentials_to_gallery_cdn()
    {
        using var temp = new TemporaryDirectory();
        var (path, bytes) = CreatePackage(temp);
        var logger = new BufferedLogger();
        const string secret = "sentinel-default-api-key";
        using var handler = new GalleryHandler(bytes, ResetConnection);
        using var http = new HttpClient(handler);
        http.DefaultRequestHeaders.Add("X-NuGet-ApiKey", secret);
        var client = CreateClient(http, logger);

        var error = await Assert.ThrowsAsync<ManagedModuleRepositoryException>(() => client.PublishPackageAsync(Gallery, path));

        Assert.Equal(new[] { HttpMethod.Put }, handler.Methods);
        Assert.Contains("default headers", error.Message);
        Assert.DoesNotContain(secret, error.ToString());
        Assert.DoesNotContain(logger.Entries, entry => entry.Message.Contains(secret, StringComparison.Ordinal));
    }

    private static ManagedModuleRepositoryClient CreateClient(HttpClient http, ILogger logger, params TimeSpan[] uploadRetryDelays)
        => new(logger, http, options: new ManagedModuleRepositoryClientOptions
        {
            MaxRetries = 1,
            RetryDelay = TimeSpan.Zero,
            GalleryUploadRetryDelays = uploadRetryDelays.Length > 0 ? uploadRetryDelays : new[] { TimeSpan.Zero }
        });

    private static (string Path, byte[] Bytes) CreatePackage(TemporaryDirectory temp, string version = "1.0.0")
    {
        var path = Path.Combine(temp.Path, "upload.nupkg");
        var bytes = TestPackageFactory.CreateBytes("Company.Tools", version);
        File.WriteAllBytes(path, bytes);
        return (path, bytes);
    }

    private static HttpResponseMessage ResetConnection()
        => throw new HttpRequestException("Upload stream error: sentinel-upload-api-key", new SocketException((int)SocketError.ConnectionReset));

    private static Func<HttpResponseMessage> Respond(HttpStatusCode status, byte[]? body = null)
        => () => new HttpResponseMessage(status) { Content = new ByteArrayContent(body ?? []) };

    private sealed class GalleryHandler(byte[] expectedPackage, params Func<HttpResponseMessage>[] responses) : HttpMessageHandler
    {
        public List<HttpMethod> Methods { get; } = new();
        public List<bool?> AskedFirst { get; } = new();
        public string UploadEndpoint { get; init; } = "https://www.powershellgallery.com/api/v2/package";

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var index = Methods.Count;
            Methods.Add(request.Method);
            Assert.InRange(index, 0, responses.Length - 1);
            if (request.Method == HttpMethod.Put)
            {
                AskedFirst.Add(request.Headers.ExpectContinue);
                Assert.Equal(UploadEndpoint, request.RequestUri!.AbsoluteUri);
                var part = Assert.Single(Assert.IsType<MultipartFormDataContent>(request.Content));
                Assert.Equal(expectedPackage, await part.ReadAsByteArrayAsync(cancellationToken));
            }
            else
            {
                Assert.Equal(HttpMethod.Get, request.Method);
                Assert.Equal("https://cdn.powershellgallery.com/packages/company.tools.1.0.0.nupkg", request.RequestUri!.AbsoluteUri);
                Assert.Null(request.Headers.Authorization);
                Assert.False(request.Headers.Contains("X-NuGet-ApiKey"));
            }
            return responses[index]();
        }
    }
}
