using System.Diagnostics;
using System.Net;
using System.Text;

namespace PowerForge.Tests;

public sealed class GitHubPagesPublishCandidateTests
{
    [Theory]
    [InlineData("ahead", true)]
    [InlineData("behind", false)]
    [InlineData("diverged", false)]
    [InlineData("unguarded", false)]
    [InlineData("other-ref", false)]
    [InlineData("unknown-ancestry", false)]
    [InlineData(null, false)]
    public async Task SkipsOnlyWhenASuccessfulPagesDeploymentContainsTheCandidate(string? comparison, bool superseded)
    {
        const string candidate = "1111111111111111111111111111111111111111";
        const string deployed = "2222222222222222222222222222222222222222";
        const string repo = "/repos/example/docs";
        const string branch = "docs/main";
        var responses = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [$"{repo}/deployments"] = $$"""
                [{"id":3,"sha":"{{new string('3', 40)}}"}, {"id":2,"sha":"{{new string('4', 40)}}"}, {"id":1,"ref":"{{(comparison == "other-ref" ? "docs/rollback" : branch)}}","sha":"{{deployed}}"}]
                """,
            [$"{repo}/deployments/3/statuses"] = """
                [{"state":"success","environment_url":"","log_url":"https://github.com/example/docs/actions/runs/8/job/9"}]
                """,
            [$"{repo}/deployments/2/statuses"] = """
                [{"state":"failure","environment_url":"https://docs.example/","log_url":"https://github.com/example/docs/actions/runs/6/job/7"}]
                """,
            [$"{repo}/deployments/1/statuses"] = comparison is null ? "[]" : """
                [{"state":"success","environment_url":"https://docs.example/","log_url":"https://github.com/example/docs/actions/runs/4/job/5"}]
                """,
            [$"{repo}/actions/jobs/5"] = $$"""
                {"run_id":4,"steps":[{"name":"Record Pages source as the event commit","conclusion":"{{(comparison == "unguarded" ? "skipped" : "success")}}"}]}
                """
        };
        if (comparison is "ahead" or "behind" or "diverged")
            responses.Add($"{repo}/compare/{candidate}...{deployed}", $$"""{"status":"{{comparison}}"}""");

        var port = LoopbackHttpListener.GetCandidatePort();
        using var listener = LoopbackHttpListener.Start(ref port);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var server = ServeAsync(listener, responses, timeout.Token);
        var output = Path.GetTempFileName();
        var startInfo = new ProcessStartInfo("pwsh")
        {
            UseShellExecute = false,
            RedirectStandardError = true,
            RedirectStandardOutput = true
        };
        foreach (var arg in new[] { "-NoProfile", "-File", Path.Combine(RepoRootLocator.Find(), "Build", "Resolve-PowerForgePagesPublish.ps1"), "-SourceSha", candidate, "-Branch", branch })
            startInfo.ArgumentList.Add(arg);
        startInfo.Environment["GITHUB_API_URL"] = $"http://127.0.0.1:{port}";
        startInfo.Environment["GITHUB_SERVER_URL"] = "https://github.com";
        startInfo.Environment["GITHUB_REPOSITORY"] = "example/docs";
        startInfo.Environment["GITHUB_TOKEN"] = "fixture-token";
        startInfo.Environment["GITHUB_OUTPUT"] = output;

        using var process = Process.Start(startInfo)!;
        try
        {
            var errors = process.StandardError.ReadToEndAsync(timeout.Token);
            var log = process.StandardOutput.ReadToEndAsync(timeout.Token);
            await process.WaitForExitAsync(timeout.Token);
            Assert.True(process.ExitCode == 0, await errors);
            Assert.Equal(superseded ? "superseded=true" : string.Empty, (await File.ReadAllTextAsync(output, timeout.Token)).Trim());
            if (comparison == "unknown-ancestry")
                Assert.Contains("There is no verified descendant deployment", await log, StringComparison.Ordinal);
        }
        finally
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
            listener.Stop();
            File.Delete(output);
            await server;
        }
    }

    private static async Task ServeAsync(HttpListener listener, Dictionary<string, string> responses, CancellationToken cancellationToken)
    {
        while (listener.IsListening)
        {
            HttpListenerContext context;
            try { context = await listener.GetContextAsync().WaitAsync(cancellationToken); }
            catch (Exception error) when (!listener.IsListening && error is HttpListenerException or ObjectDisposedException) { return; }

            var request = context.Request;
            var path = request.Url!.AbsolutePath;
            using var response = context.Response;
            if (!responses.TryGetValue(path, out var json) ||
                (path.EndsWith("/deployments", StringComparison.Ordinal) &&
                 (request.QueryString["environment"] != "github-pages" || request.QueryString["ref"] is not null)))
            {
                response.StatusCode = 404;
                continue;
            }
            var bytes = Encoding.UTF8.GetBytes(json);
            response.ContentType = "application/json";
            response.ContentLength64 = bytes.Length;
            await response.OutputStream.WriteAsync(bytes, cancellationToken);
        }
    }
}
