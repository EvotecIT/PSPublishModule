namespace PowerForge.Tests;

public sealed partial class DotNetNuGetClientTests
{
    [Theory]
    [InlineData("This package ID has been reserved. Please request access to upload to this reserved namespace.")]
    [InlineData("Conflict")]
    public async Task PushPackageAsync_DoesNotSkipRejectedUploads(string rejection)
    {
        var root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "pf-push-conflict-" + Guid.NewGuid().ToString("N")));
        var package = Path.Combine(root.FullName, "Sample.1.0.0.nupkg");
        var failure = $"error: Response status code does not indicate success: 409 ({rejection}).";
        var runner = new StubProcessRunner(request =>
        {
            // The CLI masks every HTTP 409 when --skip-duplicate is present, including namespace denials.
            var masked = File.ReadAllLines(request.Arguments.Single()[1..]).Contains("--skip-duplicate");
            return new ProcessRunResult(masked ? 0 : 1,
                masked ? $"Package '{package}' already exists at feed 'https://example.test'." : $"Pushing {package}...",
                masked ? string.Empty : failure, request.FileName, TimeSpan.Zero, timedOut: false);
        });
        try
        {
            var result = await new DotNetNuGetClient(runner, runtimeDirectoryRoot: root.FullName)
                .PushPackageAsync(new DotNetNuGetPushRequest(package, "test-key", "https://example.test/v3/index.json", true));
            Assert.False(result.Succeeded);
            Assert.Equal(1, result.ExitCode);
            Assert.Contains(rejection, result.StdErr, StringComparison.Ordinal);
        }
        finally { root.Delete(recursive: true); }
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public async Task PushPackageAsync_AcceptsConfirmedDuplicatesOnlyWhenRequested(bool skipDuplicate, bool expectedSuccess)
    {
        var root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "pf-push-duplicate-" + Guid.NewGuid().ToString("N")));
        var runner = new StubProcessRunner(request => new ProcessRunResult(1, "Pushing Sample.1.0.0.nupkg...",
            "error: Response status code does not indicate success: 409 (A package with this ID and version already exists and cannot be modified).",
            request.FileName, TimeSpan.Zero, timedOut: false));
        try
        {
            var result = await new DotNetNuGetClient(runner, runtimeDirectoryRoot: root.FullName)
                .PushPackageAsync(new DotNetNuGetPushRequest(Path.Combine(root.FullName, "Sample.1.0.0.nupkg"), "test-key", "https://example.test", skipDuplicate));
            Assert.Equal(expectedSuccess, result.Succeeded);
            Assert.Equal(1, result.ExitCode);
            Assert.Equal(expectedSuccess, result.ErrorMessage is null);
        }
        finally { root.Delete(recursive: true); }
    }

    [Theory]
    [InlineData(".nupkg", 1, true)]
    [InlineData(".snupkg", 1, true)]
    [InlineData(".snupkg", 2, true)]
    [InlineData(".snupkg", 2, false)]
    public async Task External_staged_files_are_checked_after_each_approval(string extension, int tamperAt, bool allowPins)
    {
        var root = Directory.CreateTempSubdirectory("pf-staged-pair-");
        try
        {
            var work = root.CreateSubdirectory("work");
            var package = Path.Combine(root.FullName, "Sample.1.0.0.nupkg");
            File.WriteAllText(package, "primary");
            File.WriteAllText(Path.ChangeExtension(package, ".snupkg"), "symbols");
            int approvals = 0, sends = 0;
            using var reads = new PublicationIntegrityReads(allowPins ? 4 : 0);
            IOException? denied = null;
            var client = new DotNetNuGetClient(new StubProcessRunner(request =>
            {
                sends++;
                return new ProcessRunResult(1, $"Pushing {package}...",
                    "error: 409 (Package already exists and cannot be modified).", request.FileName, TimeSpan.Zero, false);
            }), runtimeDirectoryRoot: root.FullName)
            {
                CreateStagingReads = () => reads,
                BeforeFirstPushAsync = () =>
                {
                    if (++approvals == tamperAt)
                    {
                        var staging = Assert.Single(work.GetDirectories(".powerforge-nuget-push-*"));
                        var target = Path.Combine(staging.FullName, "Sample.1.0.0" + extension);
                        // Simulate tampering by the file owner before admission completes.
                        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(target, UnixFileMode.UserRead | UnixFileMode.UserWrite);
                        try { File.WriteAllText(target, "changed"); }
                        catch (IOException ex) when (tamperAt == 2 && reads.HeldCount == 4 && (ex.HResult & 0xffff) == 32)
                        {
                            denied = ex;
                            throw;
                        }
                    }
                    return Task.CompletedTask;
                }
            };
            DotNetNuGetPushResult? response = null;
            var error = await Record.ExceptionAsync(async () =>
            {
                response = await client.PushPackageAsync(
                    new DotNetNuGetPushRequest(package, "fixture", "https://example.test", true, work.FullName));
            });
            if (denied != null) Assert.Same(denied, error);
            else if (tamperAt == 2)
            {
                Assert.Null(error);
                Assert.NotNull(response);
                Assert.False(response.Succeeded);
                Assert.Contains("409", response.StdOut);
                Assert.Equal("Staged NuGet package or symbols changed before upload.", response.StdErr);
            }
            else Assert.Equal("Staged NuGet package or symbols changed before upload.",
                Assert.IsType<InvalidOperationException>(error).Message);
            Assert.Equal(tamperAt, approvals);
            Assert.Equal(tamperAt - 1, sends);
            Assert.Empty(work.GetDirectories());
            Assert.Empty(root.GetFiles("*.rsp"));
        }
        finally { root.Delete(true); }
    }

    [Theory]
    [InlineData(-2, "", "refused", false)]
    [InlineData(-1, "", "stopped", false)]
    [InlineData(0, "Your package was pushed.", "", true)]
    [InlineData(1, "", "error: 409 (Package already exists and cannot be modified).", true)]
    [InlineData(1, "", "error: 409 (This package ID has been reserved).", false)]
    [InlineData(127, "", "The executable could not be started.", false)]
    [InlineData(130, "", "The operation was canceled.", false)]
    public async Task PushPackageAsync_PublishesCompanionAfterConfirmedPrimaryDuplicate(int symbolExitCode, string symbolOut, string symbolError, bool expectedSuccess)
    {
        var root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "pf-push-symbol-" + Guid.NewGuid().ToString("N")));
        var package = Path.Combine(root.FullName, "Sample.1.0.0.nupkg");
        var symbols = Path.ChangeExtension(package, ".snupkg");
        File.WriteAllText(package, "primary");
        File.WriteAllText(symbols, "symbols");
        var attempts = new List<string>();
        var runner = new StubProcessRunner(request =>
        {
            var lines = File.ReadAllLines(request.Arguments.Single()[1..]);
            attempts.Add(lines[2]);
            if (attempts.Count == 1)
                return new ProcessRunResult(1, $"Pushing {package}...", "error: 409 (Package already exists and cannot be modified).", request.FileName, TimeSpan.Zero, false);
            Assert.DoesNotContain("--no-symbols", lines);
            return new ProcessRunResult(symbolExitCode, symbolExitCode is 127 or 130 ? symbolOut : $"Pushing {symbols}...\n{symbolOut}", symbolError, request.FileName, TimeSpan.Zero, false);
        });
        try
        {
            var admissions = 0;
            var timing = new NuGetUploadTiming(new NuGetPublicationMetrics(), "Sample", new FileInfo(package).Length);
            var result = await new DotNetNuGetClient(runner, runtimeDirectoryRoot: root.FullName)
            {
                BeforeFirstPushAsync = () =>
                {
                    if (++admissions == 2 && symbolExitCode == -2) return RefusedFollowUp(package);
                    if (admissions == 2 && symbolExitCode == -1)
                        throw new DotNetRepositoryReleaseService.AdmissionStoppedException();
                    return Task.CompletedTask;
                },
                UploadTiming = timing
            }.PushPackageAsync(new DotNetNuGetPushRequest(package, "test-key", "https://example.test", true));
            Assert.Equal(symbolExitCode < 0 ? new[] { package } : new[] { package, symbols }, attempts);
            Assert.Equal(2, admissions);
            Assert.Equal(attempts.Count, timing.Attempts);
            Assert.Equal(0, timing.Retries);
            Assert.Equal(expectedSuccess, result.Succeeded);
            var aggregate = DotNetRepositoryReleaseService.ClassifyNuGetPushOutcome(result);
            Assert.Equal(expectedSuccess, aggregate.Outcome != DotNetRepositoryReleaseService.PackagePushOutcome.Failed);
            var outcomes = DotNetRepositoryReleaseService.ClassifyPublishedArtifacts(new[] { package, symbols }, aggregate, true);
            Assert.Equal(DotNetRepositoryReleaseService.PackagePushOutcome.SkippedDuplicate, outcomes[package]);
            Assert.Equal(expectedSuccess ? (symbolExitCode == 0 ? DotNetRepositoryReleaseService.PackagePushOutcome.Published : DotNetRepositoryReleaseService.PackagePushOutcome.SkippedDuplicate) : DotNetRepositoryReleaseService.PackagePushOutcome.Failed, outcomes[symbols]);
        }
        finally { root.Delete(recursive: true); }
    }
}
