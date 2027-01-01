using System.Net;
using System.Net.Sockets;
using PowerForge.Web.Cli;

namespace PowerForge.Tests;

public sealed class WebCliWebsiteBuildTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "pf-web-website-build-" + Guid.NewGuid().ToString("N"));

    public WebCliWebsiteBuildTests() => Directory.CreateDirectory(Path.Combine(_root, "content"));

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Theory]
    [InlineData("", null, null, false)]
    [InlineData("--serve", null, "dev", true)]
    [InlineData("--serve --no-dev", null, null, true)]
    [InlineData("--serve --no-dev --no-fast", null, null, false)]
    [InlineData("--serve --ci", null, "ci", false)]
    [InlineData("--serve", "TRUE", "ci", false)]
    [InlineData("--dev", "true", "dev", true)]
    [InlineData("--fast", "true", "ci", true)]
    public void Mode_FollowsServeAndCiUnlessChosen(string arguments, string? ciVariable, string? mode, bool fast)
    {
        var options = WebsiteBuildOptions.Parse(Split(arguments), name => name == "GITHUB_ACTIONS" ? ciVariable : null);

        Assert.Equal(mode, options.Mode);
        Assert.Equal(fast, options.Fast);
    }

    [Fact]
    public void DevMode_LeavesOutHeavyTasksUnlessTasksAreChosen()
    {
        Assert.Equal(new[] { "optimize", "audit" }, WebsiteBuildOptions.Parse(Split("--dev"), _ => null).SkipTasks);

        var chosen = WebsiteBuildOptions.Parse(Split("--dev --only build,audit"), _ => null);
        Assert.Null(chosen.SkipTasks);
        Assert.Equal(new[] { "build", "audit" }, chosen.OnlyTasks);
    }

    [Theory]
    [InlineData("--sevre")]
    [InlineData("--port")]
    [InlineData("--port http")]
    public void UnusableArguments_StopBeforeBuilding(string arguments)
    {
        WriteSite("""{"task":"build","id":"build-site","config":"site.json","out":"_site"}""");

        Assert.NotEqual(0, Run(arguments));
        Assert.False(Directory.Exists(Path.Combine(_root, "_site")));
    }

    [Fact]
    public void Build_NeedsA404PageOnlyWhenItBuildsTheSite()
    {
        WriteSite(
            """{"task":"build","id":"build-site","config":"site.json","out":"_site"}""",
            """{"task":"nav-export","id":"navigation","config":"site.json","overwrite":true}""");

        Assert.Equal(1, Run(string.Empty));
        Assert.Equal(0, Run("--only navigation"));

        WriteNotFoundPage();
        Assert.Equal(0, Run(string.Empty));
        Assert.True(File.Exists(Path.Combine(_root, "_site", "404.html")));
    }

    [Fact]
    public async Task ServeAndWatch_ServeTheRebuiltPage()
    {
        WriteSite("""{"task":"build","id":"build-site","config":"site.json","out":"_site"}""");
        WriteNotFoundPage();
        var port = FreePort();
        var options = WebsiteBuildOptions.Parse(new[] { "--website-root", _root, "--serve", "--watch", "--port", port.ToString() }, _ => null);
        using var cancellation = new CancellationTokenSource();
        var run = Task.Factory.StartNew(
            () => WebCliCommandHandlers.RunWebsiteBuild(options, new WebConsoleLogger(), cancellation),
            CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        try
        {
            await WaitForPage(port, "First text", run);
            WriteHomePage("Second text");
            await WaitForPage(port, "Second text", run);
        }
        finally
        {
            cancellation.Cancel();
        }

        Assert.Equal(0, await run.WaitAsync(TimeSpan.FromMinutes(1)));
    }

    private static async Task WaitForPage(int port, string text, Task run)
    {
        using var client = new HttpClient();
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(1));
        while (true)
        {
            Assert.False(run.IsCompleted, "The command ended early.");
            try
            {
                if ((await client.GetStringAsync($"http://localhost:{port}/", timeout.Token)).Contains(text, StringComparison.Ordinal))
                    return;
            }
            catch (HttpRequestException)
            {
                // The server is not up yet, or the page is being rewritten.
            }
            await Task.Delay(100, timeout.Token);
        }
    }

    private int Run(string arguments)
        => WebCliCommandHandlers.HandleSubCommand(
            "website-build",
            new[] { "--website-root", _root }.Concat(Split(arguments)).ToArray(),
            outputJson: false,
            new WebConsoleLogger(),
            outputSchemaVersion: 1);

    private void WriteSite(params string[] steps)
    {
        File.WriteAllText(Path.Combine(_root, "pipeline.json"), $$"""{"steps":[{{string.Join(",", steps)}}]}""");
        File.WriteAllText(Path.Combine(_root, "site.json"), """{"collections":[{"name":"pages","input":"content","output":"/"}]}""");
        WriteHomePage("First text");
    }

    private void WriteHomePage(string text)
        => File.WriteAllText(Path.Combine(_root, "content", "index.md"), $"---\ntitle: Home\nslug: index\n---\n{text}");

    private void WriteNotFoundPage()
    {
        Directory.CreateDirectory(Path.Combine(_root, "static"));
        File.WriteAllText(Path.Combine(_root, "static", "404.html"), "<html><body>Not found</body></html>");
        File.WriteAllText(Path.Combine(_root, "site.json"),
            """{"collections":[{"name":"pages","input":"content","output":"/"}],"staticAssets":[{"source":"static","destination":""}]}""");
    }

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private static string[] Split(string arguments) => arguments.Split(' ', StringSplitOptions.RemoveEmptyEntries);
}
