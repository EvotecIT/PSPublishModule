using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using PowerForge.Web.Cli;

namespace PowerForge.Tests;

public sealed partial class WebPipelineRunnerIndexNowSitemapStateTests
{
    [Fact]
    public async Task StatefulSitemap_AcceptedStatusWithBrokenPreviewAdvancesCheckpointWithoutResending()
    {
        var root = Path.Combine(Path.GetTempPath(), "pf-indexnow-ack-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        using var cancellation = new CancellationTokenSource();
        Task? server = null;
        int calls = 0;
        try
        {
            listener.Start();
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            server = Task.Run(async () =>
            {
                while (!cancellation.IsCancellationRequested)
                {
                    TcpClient client;
                    try { client = await listener.AcceptTcpClientAsync(cancellation.Token); }
                    catch (OperationCanceledException) { break; }
                    using (client)
                    {
                        Interlocked.Increment(ref calls);
                        var stream = client.GetStream();
                        var buffer = new byte[4096];
                        if (await stream.ReadAsync(buffer, cancellation.Token) == 0)
                            continue;
                        await stream.WriteAsync("HTTP/1.1 202 Accepted\r\nContent-Length: 100\r\nConnection: close\r\n\r\nx"u8.ToArray(), cancellation.Token);
                        // End the response early, then read what is left so that the client always receives the status.
                        client.Client.Shutdown(SocketShutdown.Send);
                        while (await stream.ReadAsync(buffer, cancellation.Token) > 0) { }
                    }
                }
            });
            File.WriteAllText(Path.Combine(root, "sitemap.xml"), Sitemap(("/one", "2026-09-01")));
            var pipeline = Path.Combine(root, "pipeline.json");
            File.WriteAllText(pipeline, $$"""
                { "steps": [{
                    "task": "indexnow", "baseUrl": "https://example.com/",
                    "sitemap": "./sitemap.xml", "sitemapStatePath": "./state.json",
                    "endpoint": "http://127.0.0.1:{{port}}/indexnow/", "key": "examplekey",
                    "retryCount": 1, "retryDelayMs": 0, "timeoutSeconds": 30,
                    "reportPath": "./report.json", "summaryPath": "./summary.md"
                }] }
                """);

            var result = WebPipelineRunner.RunPipeline(pipeline, logger: null);

            Assert.True(result.Success, result.Steps[0].Message);
            Assert.Equal(1, calls);
            Assert.True(File.Exists(Path.Combine(root, "state.json")));
            using var report = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "report.json")));
            Assert.Equal(0, report.RootElement.GetProperty("failedRequestCount").GetInt32());
            Assert.Empty(report.RootElement.GetProperty("errors").EnumerateArray());
            Assert.Single(report.RootElement.GetProperty("warnings").EnumerateArray());
            var request = report.RootElement.GetProperty("requests")[0];
            Assert.True(request.GetProperty("success").GetBoolean());
            Assert.Equal(202, request.GetProperty("statusCode").GetInt32());
            Assert.Equal(1, request.GetProperty("attemptCount").GetInt32());
            Assert.Contains("response preview unavailable", File.ReadAllText(Path.Combine(root, "summary.md")));

            var unchanged = WebPipelineRunner.RunPipeline(pipeline, logger: null);
            Assert.True(unchanged.Success, unchanged.Steps[0].Message);
            Assert.Equal(1, calls);
        }
        finally
        {
            cancellation.Cancel();
            listener.Stop();
            if (server is not null)
                await server.WaitAsync(TimeSpan.FromSeconds(5));
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }
}
