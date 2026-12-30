using System.Net;
using PowerForge.Web;

namespace PowerForge.Tests;

public partial class WebAgentReadinessTests
{
    [Fact]
    public async Task RequestPacingHandler_SpacesRequestStarts()
    {
        var recorder = new RequestStartRecorder();
        using var client = new HttpClient(new WebAgentReadiness.RequestPacingHandler(
            recorder,
            TimeSpan.FromMilliseconds(100)));

        // The recorder can see the first request later than the handler started it, so the time counts from before it.
        DateTimeOffset beforeFirst = DateTimeOffset.UtcNow;
        _ = await client.GetAsync("https://example.test/first");
        _ = await client.GetAsync("https://example.test/second");

        Assert.Equal(2, recorder.StartedAt.Count);
        TimeSpan untilSecond = recorder.StartedAt[1] - beforeFirst;
        Assert.True(
            untilSecond >= TimeSpan.FromMilliseconds(75),
            $"The second request started after only {untilSecond.TotalMilliseconds:F0} ms.");
    }

    private sealed class RequestStartRecorder : HttpMessageHandler
    {
        internal List<DateTimeOffset> StartedAt { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            StartedAt.Add(DateTimeOffset.UtcNow);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        }
    }
}
