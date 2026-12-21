namespace PowerForge.Tests;

public sealed partial class DotNetNuGetClientTests
{
    [Fact]
    public void QueuedPushNeedsApprovalAtLaunch()
    {
        var caller = Environment.CurrentManagedThreadId;
        using var guard = new NuGetUploadGuard(() =>
        {
            Assert.Equal(caller, Environment.CurrentManagedThreadId);
            throw new InvalidOperationException("changed before launch");
        });
        var runner = new StubProcessRunner(_ => throw new InvalidOperationException("unexpected process"));
        var client = new DotNetNuGetClient(runner) { BeforeFirstPushAsync = guard.ValidateAsync };
        var upload = Task.Run(() => client.PushPackageAsync(
            new DotNetNuGetPushRequest("Sample.1.0.0.nupkg", "test-key", "https://feed.invalid", true)));
        Assert.Equal("changed before launch", Assert.Throws<InvalidOperationException>(() => guard.Wait(upload)).Message);
    }

    [Fact]
    public void RefusedAdmissionAlsoStopsPendingRetries()
    {
        int calls = 0;
        using var guard = new NuGetUploadGuard(() =>
        {
            if (++calls == 2) throw new InvalidOperationException("admission refused");
        });
        guard.Validate();
        var pending = guard.ValidateAsync();
        var refusal = Assert.Throws<InvalidOperationException>(guard.Validate);
        Assert.Same(refusal, Assert.Throws<InvalidOperationException>(() => guard.Wait(pending)));
        Assert.Equal(2, calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RetryIsRefusedOnTheOwnerThreadWhenReleaseStateChanges(bool addReleaseAsset)
    {
        var root = Directory.CreateTempSubdirectory("pf-guard-");
        try
        {
            var package = Path.Combine(root.FullName, "Library.1.0.0.nupkg");
            File.WriteAllText(package, "unchanged");
            string[] inputs = [package, Path.Combine(root.FullName, "alternate.zip")];
            var expected = PowerForgeReleaseService.CaptureValidationIntegrity(inputs, default);
            using var reads = new PublicationIntegrityReads();
            var caller = Environment.CurrentManagedThreadId;
            var calls = 0;
            var runner = new StubProcessRunner(request =>
            {
                calls++;
                if (addReleaseAsset) File.WriteAllText(inputs[1], "new release input");
                return new ProcessRunResult(1, "", "error: Response status code does not indicate success: 413 (Rejected).",
                    request.FileName, TimeSpan.Zero, timedOut: false);
            });
            using var guard = new NuGetUploadGuard(() =>
            {
                Assert.Equal(caller, Environment.CurrentManagedThreadId);
                if (calls > 0 && !addReleaseAsset) throw new InvalidOperationException("source changed");
                PowerForgeReleaseService.ValidateIntegrityUnchanged(inputs, expected, default, reads);
            });
            var client = new DotNetNuGetClient(runner, runtimeDirectoryRoot: root.FullName)
            {
                BeforeFirstPushAsync = guard.ValidateAsync,
                BeforeRetryAsync = guard.ValidateAsync
            };
            var upload = Task.Run(() => client.PushPackageAsync(
                new DotNetNuGetPushRequest(package, "test-key", "https://api.nuget.org/v3/index.json", true)));
            var failure = Assert.Throws<InvalidOperationException>(() => guard.Wait(upload));
            if (addReleaseAsset) Assert.Contains("changed a release input", failure.Message);
            else Assert.Equal("source changed", failure.Message);
            Assert.Equal(1, calls);
            Assert.Empty(root.GetFiles("*.rsp"));
        }
        finally { root.Delete(recursive: true); }
    }

    private static Task RefusedFollowUp(string package)
    {
        var refusal = new InvalidOperationException("Release state changed.");
        using var guard = new NuGetUploadGuard(() => throw refusal);
        Assert.Same(refusal, Assert.Throws<InvalidOperationException>(() => guard.Validate()));
        var pending = guard.ValidateAsync(new[] { package }, followUp: true);
        guard.Dispatch();
        Assert.Same(refusal, Assert.Throws<InvalidOperationException>(() => guard.Validate()));
        return pending;
    }

    [Fact]
    public async Task FollowUpPreservesCancellation()
    {
        var cancelled = new OperationCanceledException();
        using var guard = new NuGetUploadGuard(() => throw cancelled);
        var pending = guard.ValidateAsync(new[] { "sample.nupkg" }, followUp: true);
        guard.Dispatch();
        Assert.Same(cancelled, await Assert.ThrowsAsync<OperationCanceledException>(() => pending));
    }

    [Theory]
    [InlineData("refused", 1, false)]
    [InlineData("stopped", 1, false)]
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
                    request.FileName, TimeSpan.FromSeconds(2), timedOut: scenario == "timeout");
            });
            var timing = new NuGetUploadTiming(new NuGetPublicationMetrics(), "Library", new FileInfo(package).Length);
            var result = await new DotNetNuGetClient(runner, runtimeDirectoryRoot: root.FullName)
                {
                    UploadTiming = timing,
                    BeforeRetryAsync = scenario == "refused" ? () => RefusedFollowUp(package) : scenario == "stopped"
                        ? () => throw new DotNetRepositoryReleaseService.AdmissionStoppedException()
                        : null
                }
                .PushPackageAsync(new DotNetNuGetPushRequest(package, "test-key", source, true));
            Assert.Equal(attempts, calls);
            Assert.Equal(attempts, timing.Attempts);
            Assert.Equal(attempts - 1, timing.Retries);
            if (scenario is "changed" or "stopped" or "refused") Assert.True(result.Duration >= TimeSpan.FromSeconds(6));
            if (scenario is "stopped" or "refused") Assert.Contains("413", result.StdErr);
            if (attempts == 2) Assert.True(result.Duration >= TimeSpan.FromSeconds(8));
            Assert.Equal(success, result.Succeeded);
            Assert.Empty(root.GetFiles("*.rsp"));
        }
        finally { root.Delete(recursive: true); }
    }
}
