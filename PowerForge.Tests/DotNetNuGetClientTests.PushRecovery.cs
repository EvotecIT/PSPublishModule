namespace PowerForge.Tests;

public sealed partial class DotNetNuGetClientTests
{
    [Theory]
    [InlineData("transient", 2, true)]
    [InlineData("persistent", 2, false)]
    [InlineData("changed", 1, false)]
    [InlineData("symbols", 1, false)]
    [InlineData("private", 1, false)]
    [InlineData("unauthorized", 1, false)]
    [InlineData("timeout", 1, false)]
    public async Task PublicPushRetriesOnlyAnUnchangedRejectedPackage(string scenario, int attempts, bool success)
    {
        var root = Directory.CreateTempSubdirectory("pf-upload-");
        try
        {
            var package = Path.Combine(root.FullName, "Library.1.0.0.nupkg");
            File.WriteAllText(package, "original");
            if (scenario == "symbols") File.WriteAllText(Path.ChangeExtension(package, ".snupkg"), "symbols");
            var source = scenario == "private" ? "https://example.test" : "https://api.nuget.org/v3/index.json";
            int calls = 0;
            var runner = new StubProcessRunner(request =>
            {
                Assert.Equal("en-US", request.EnvironmentVariables!["DOTNET_CLI_UI_LANGUAGE"]);
                calls++;
                if (scenario == "changed") File.WriteAllText(package, "modified");
                var accepted = scenario == "transient" && calls == 2;
                var status = scenario == "unauthorized" ? "401" : "413";
                return new ProcessRunResult(accepted ? 0 : 1, string.Empty,
                    accepted ? "" : $"error: Response status code does not indicate success: {status} (Rejected).",
                    request.FileName, TimeSpan.Zero, timedOut: scenario == "timeout");
            });
            var result = await new DotNetNuGetClient(runner, runtimeDirectoryRoot: root.FullName)
                .PushPackageAsync(new DotNetNuGetPushRequest(package, "test-key", source, true));
            Assert.Equal(attempts, calls);
            Assert.Equal(success, result.Succeeded);
            Assert.Empty(root.GetFiles("*.rsp"));
        }
        finally { root.Delete(recursive: true); }
    }
}
