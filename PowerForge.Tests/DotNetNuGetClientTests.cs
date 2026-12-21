using System.IO.Compression;
using PowerForge;

namespace PowerForge.Tests;

public sealed partial class DotNetNuGetClientTests
{
    // dotnet nuget push stops at 300 seconds by default; the client always passes its own budget, scaled to
    // the payload when the caller sets none, so a large package is not cut off mid-upload.
    [Theory]
    [InlineData(null, 0L, 600)]
    [InlineData(null, 228L * 1024 * 1024, 1944)]
    [InlineData(90, 228L * 1024 * 1024, 90)]
    public void ResolvePushTimeout_ScalesWithThePayloadUnlessSet(int? requestedSeconds, long payloadBytes, int expectedSeconds)
    {
        var requested = requestedSeconds is int seconds ? TimeSpan.FromSeconds(seconds) : (TimeSpan?)null;

        var timeout = DotNetNuGetClient.ResolvePushTimeout(requested, TimeSpan.FromMinutes(10), payloadBytes);

        Assert.Equal(expectedSeconds, (int)Math.Ceiling(timeout.TotalSeconds));
    }

    [Fact]
    public async Task PushPackageAsync_UsesResponseFileAndCleansItUp()
    {
        ProcessRunRequest? captured = null;
        string? responseFilePath = null;
        string? responseFileContent = null;
        var processRunner = new StubProcessRunner(request => {
            captured = request;
            responseFilePath = request.Arguments.Single()[1..];
            responseFileContent = File.ReadAllText(responseFilePath);
            return new ProcessRunResult(0, "ok", string.Empty, request.FileName, TimeSpan.Zero, timedOut: false);
        });
        var runtimeDirectory = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "PowerForge.Tests", Guid.NewGuid().ToString("N"))).FullName;
        var packagePath = Path.Combine(runtimeDirectory, "Artifacts", "Test.1.0.0.nupkg");
        var client = new DotNetNuGetClient(processRunner, runtimeDirectoryRoot: runtimeDirectory);

        try
        {
            var result = await client.PushPackageAsync(new DotNetNuGetPushRequest(
                packagePath,
                apiKey: "secret",
                source: "https://api.nuget.org/v3/index.json",
                skipDuplicate: true,
                workingDirectory: null,
                timeout: null,
                suppressCompanionSymbols: true));

            Assert.NotNull(captured);
            Assert.Equal("dotnet", captured!.FileName);
            Assert.Single(captured.Arguments);
            Assert.StartsWith("@", captured.Arguments[0], StringComparison.Ordinal);
            Assert.NotNull(responseFileContent);
            Assert.Equal(
                string.Join(Environment.NewLine,
                [
                    "nuget",
                    "push",
                    packagePath,
                    "--api-key",
                    "secret",
                    "--source",
                    "https://api.nuget.org/v3/index.json",
                    "--timeout",
                    "600",
                    "--no-symbols"
                ]),
                responseFileContent);
            Assert.Equal(TimeSpan.FromMinutes(11), captured.Timeout);
            Assert.True(result.Succeeded);
            Assert.NotNull(responseFilePath);
            Assert.False(File.Exists(responseFilePath!));
        }
        finally
        {
            try { Directory.Delete(runtimeDirectory, recursive: true); } catch { }
        }
    }

    [Fact]
    public void PushRequest_RetainsOriginalSixArgumentConstructor()
    {
        var constructor = typeof(DotNetNuGetPushRequest).GetConstructor(new[]
        {
            typeof(string),
            typeof(string),
            typeof(string),
            typeof(bool),
            typeof(string),
            typeof(TimeSpan?)
        });

        Assert.NotNull(constructor);
        var request = Assert.IsType<DotNetNuGetPushRequest>(constructor!.Invoke(new object?[]
        {
            "Sample.1.0.0.nupkg",
            "key",
            "https://api.nuget.org/v3/index.json",
            true,
            null,
            null
        }));
        Assert.False(request.SuppressCompanionSymbols);
    }

    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 0)]
    [InlineData(true, 1)]
    public async Task PushPackageAsync_StagesCompanionSymbolsUnderConfigurationDirectory(bool readOnly, int exitCode)
    {
        var root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "PowerForge.Tests", Guid.NewGuid().ToString("N")));
        var configurationDirectory = Directory.CreateDirectory(Path.Combine(root.FullName, "repository"));
        var packageDirectory = Directory.CreateDirectory(Path.Combine(root.FullName, "artifacts"));
        var packagePath = Path.Combine(packageDirectory.FullName, "Sample.1.0.0.nupkg");
        var symbolPackagePath = Path.ChangeExtension(packagePath, ".snupkg");
        File.WriteAllText(packagePath, "primary");
        File.WriteAllText(symbolPackagePath, "symbols");
        if (readOnly)
        {
            File.SetAttributes(packagePath, FileAttributes.ReadOnly);
            File.SetAttributes(symbolPackagePath, FileAttributes.ReadOnly);
        }

        ProcessRunRequest? captured = null;
        string? stagedPackagePath = null;
        string? pushedSource = null;
        var processRunner = new StubProcessRunner(request =>
        {
            captured = request;
            var responseFile = request.Arguments.Single()[1..];
            var responseFileLines = File.ReadAllLines(responseFile);
            stagedPackagePath = responseFileLines[2];
            pushedSource = responseFileLines[6];
            Assert.True(File.Exists(stagedPackagePath));
            Assert.True(File.Exists(Path.ChangeExtension(stagedPackagePath, ".snupkg")));
            foreach (var staged in new[] { stagedPackagePath, Path.ChangeExtension(stagedPackagePath, ".snupkg")! })
            {
                if (OperatingSystem.IsWindows())
                {
                    if (readOnly) continue;
                    var denied = Assert.Throws<IOException>(() => File.WriteAllText(staged, "changed"));
                    Assert.Equal(32, denied.HResult & 0xffff);
                }
                else
                {
                    Assert.Equal(UnixFileMode.UserRead, File.GetUnixFileMode(staged));
                    Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserExecute, File.GetUnixFileMode(Path.GetDirectoryName(staged)!));
                }
            }
            return new ProcessRunResult(exitCode, "ok", string.Empty, request.FileName, TimeSpan.Zero, timedOut: false);
        });
        var client = new DotNetNuGetClient(
            processRunner,
            runtimeDirectoryRoot: Path.Combine(root.FullName, "runtime")) { CreateStagingReads = () => new PublicationIntegrityReads(0) };

        try
        {
            var result = await client.PushPackageAsync(new DotNetNuGetPushRequest(
                packagePath,
                "key",
                "./feed",
                skipDuplicate: true,
                workingDirectory: configurationDirectory.FullName,
                timeout: null,
                suppressCompanionSymbols: false));

            Assert.Equal(exitCode == 0, result.Succeeded);
            Assert.NotNull(captured);
            Assert.StartsWith(configurationDirectory.FullName, captured!.WorkingDirectory, StringComparison.OrdinalIgnoreCase);
            Assert.NotEqual(configurationDirectory.FullName, captured.WorkingDirectory);
            Assert.NotEqual(packagePath, stagedPackagePath);
            Assert.Equal(Path.Combine(configurationDirectory.FullName, "feed"), pushedSource);
            Assert.False(Directory.Exists(captured.WorkingDirectory));
            Assert.True(File.Exists(packagePath));
            Assert.True(File.Exists(symbolPackagePath));
            Assert.Equal(readOnly, new FileInfo(packagePath).IsReadOnly);
            Assert.Equal(readOnly, new FileInfo(symbolPackagePath).IsReadOnly);
        }
        finally
        {
            File.SetAttributes(packagePath, FileAttributes.Normal);
            File.SetAttributes(symbolPackagePath, FileAttributes.Normal);
            try { root.Delete(recursive: true); } catch { }
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task PushPackageAsync_UsesPackageDirectoryWithinConfigurationHierarchy(int primaryExitCode)
    {
        var root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "PowerForge.Tests", Guid.NewGuid().ToString("N")));
        var packageDirectory = Directory.CreateDirectory(Path.Combine(root.FullName, "artifacts", "packages"));
        var packagePath = Path.Combine(packageDirectory.FullName, "Sample.1.0.0.nupkg");
        var symbolPackagePath = Path.ChangeExtension(packagePath, ".snupkg");
        File.WriteAllText(packagePath, "primary");
        File.WriteAllText(symbolPackagePath, "symbols");

        ProcessRunRequest? captured = null;
        string? pushedPackagePath = null;
        string? pushedSource = null;
        var attempts = 0;
        var processRunner = new StubProcessRunner(request =>
        {
            captured = request;
            var responseFileLines = File.ReadAllLines(request.Arguments.Single()[1..]);
            pushedPackagePath = responseFileLines[2];
            pushedSource = responseFileLines[6];
            var exitCode = attempts++ == 0 ? primaryExitCode : 0;
            return new ProcessRunResult(exitCode, "ok", exitCode == 1 ? "error: Package already exists and cannot be modified." : string.Empty, request.FileName, TimeSpan.Zero, timedOut: false);
        });
        var client = new DotNetNuGetClient(
            processRunner,
            runtimeDirectoryRoot: Path.Combine(root.FullName, "runtime"));

        try
        {
            var result = await client.PushPackageAsync(new DotNetNuGetPushRequest(
                Path.GetRelativePath(root.FullName, packagePath),
                "key",
                "./feed",
                skipDuplicate: true,
                workingDirectory: root.FullName,
                timeout: null,
                suppressCompanionSymbols: false));

            Assert.True(result.Succeeded);
            Assert.NotNull(captured);
            Assert.Equal(packageDirectory.FullName, captured!.WorkingDirectory);
            Assert.Equal(primaryExitCode == 0 ? packagePath : symbolPackagePath, pushedPackagePath);
            Assert.Equal(primaryExitCode == 0 ? 1 : 2, attempts);
            Assert.Equal(Path.Combine(root.FullName, "feed"), pushedSource);
        }
        finally
        {
            try { root.Delete(recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task PushPackageAsync_PreservesResponseFileValuesWithSpacesWithoutLiteralQuotes()
    {
        string? responseFileContent = null;
        var processRunner = new StubProcessRunner(request => {
            responseFileContent = File.ReadAllText(request.Arguments.Single()[1..]);
            return new ProcessRunResult(0, "ok", string.Empty, request.FileName, TimeSpan.Zero, timedOut: false);
        });
        var runtimeDirectory = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "PowerForge Tests", Guid.NewGuid().ToString("N"))).FullName;
        var packagePath = Path.Combine(runtimeDirectory, "repo with spaces", "Artifacts", "Test.1.0.0.nupkg");
        var source = Path.Combine(runtimeDirectory, "local feed with spaces");
        var client = new DotNetNuGetClient(processRunner, runtimeDirectoryRoot: runtimeDirectory);

        try
        {
            var result = await client.PushPackageAsync(new DotNetNuGetPushRequest(
                packagePath,
                apiKey: "secret value",
                source));

            Assert.Equal(
                string.Join(Environment.NewLine,
                [
                    "nuget",
                    "push",
                    packagePath,
                    "--api-key",
                    "secret value",
                    "--source",
                    source,
                    "--timeout",
                    "600"
                ]),
                responseFileContent);
            Assert.True(result.Succeeded);
        }
        finally
        {
            try { Directory.Delete(runtimeDirectory, recursive: true); } catch { }
        }
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task PushPackageAsync_PublishesRelativePathsWithSpacesUsingDotNetCli()
    {
        var root = Directory.CreateDirectory(Path.Combine(
            Path.GetTempPath(),
            "PowerForge NuGet Push",
            Guid.NewGuid().ToString("N")));
        var repositoryDirectory = Directory.CreateDirectory(Path.Combine(root.FullName, "Repository With Spaces"));
        var packageDirectory = Directory.CreateDirectory(Path.Combine(repositoryDirectory.FullName, "Artifacts With Spaces"));
        var feedDirectory = Directory.CreateDirectory(Path.Combine(repositoryDirectory.FullName, "Feed With Spaces"));
        var packageFileName = "Sample.Package.1.0.0.nupkg";
        var packagePath = Path.Combine(packageDirectory.FullName, packageFileName);
        TestPackageFactory.Create(packagePath, "Sample.Package", "1.0.0");
        var client = new DotNetNuGetClient(
            runtimeDirectoryRoot: Path.Combine(root.FullName, "Runtime With Spaces"));

        try
        {
            var result = await client.PushPackageAsync(new DotNetNuGetPushRequest(
                packagePath: Path.Combine("Artifacts With Spaces", packageFileName),
                apiKey: "unused key",
                source: Path.Combine(".", "Feed With Spaces"),
                skipDuplicate: true,
                workingDirectory: repositoryDirectory.FullName,
                timeout: TimeSpan.FromMinutes(1),
                suppressCompanionSymbols: true));

            Assert.True(
                result.Succeeded,
                $"{result.ErrorMessage}{Environment.NewLine}{result.StdOut}{Environment.NewLine}{result.StdErr}");
            Assert.Single(Directory.GetFiles(
                feedDirectory.FullName,
                packageFileName,
                SearchOption.AllDirectories));
        }
        finally
        {
            try { root.Delete(recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task SignPackageAsync_BuildsStructuredArguments()
    {
        ProcessRunRequest? captured = null;
        var processRunner = new StubProcessRunner(request => {
            captured = request;
            return new ProcessRunResult(0, string.Empty, string.Empty, request.FileName, TimeSpan.Zero, timedOut: false);
        });
        var client = new DotNetNuGetClient(processRunner);

        var result = await client.SignPackageAsync(new DotNetNuGetSignRequest(
            packagePath: @"C:\repo\Artifacts\Test.1.0.0.nupkg",
            certificateFingerprint: "ABC123",
            certificateStoreLocation: "CurrentUser",
            timeStampServer: "http://timestamp.digicert.com"));

        Assert.NotNull(captured);
        Assert.Equal(
            [
                "nuget",
                "sign",
                @"C:\repo\Artifacts\Test.1.0.0.nupkg",
                "--certificate-fingerprint",
                "ABC123",
                "--certificate-store-location",
                "CurrentUser",
                "--certificate-store-name",
                "My",
                "--timestamper",
                "http://timestamp.digicert.com"
            ],
            captured!.Arguments);
        Assert.True(result.Succeeded);
    }

    [Fact]
    public async Task SignPackageAsync_FailureMessageKeepsTheNuGetErrorCodeLines()
    {
        // dotnet nuget sign prints a progress line first; the NU3xxx cause comes later on stdout.
        var processRunner = new StubProcessRunner(request => new ProcessRunResult(
            1,
            "Signing package(s) with certificate:" + Environment.NewLine +
            "  Subject Name: CN=Test" + Environment.NewLine +
            "error: NU3018: The author primary signature found a chain building issue: RevocationStatusUnknown" + Environment.NewLine +
            "error: NU3037: The timestamp signature validity period has expired.",
            string.Empty,
            request.FileName,
            TimeSpan.Zero,
            timedOut: false));
        var client = new DotNetNuGetClient(processRunner);

        var result = await client.SignPackageAsync(new DotNetNuGetSignRequest(
            packagePath: @"C:\repo\Artifacts\Test.1.0.0.nupkg",
            certificateFingerprint: "ABC123",
            certificateStoreLocation: "CurrentUser",
            timeStampServer: "http://timestamp.digicert.com"));

        Assert.False(result.Succeeded);
        Assert.Contains("NU3018", result.ErrorMessage, StringComparison.Ordinal);
        Assert.Contains("NU3037", result.ErrorMessage, StringComparison.Ordinal);
        Assert.DoesNotContain("Subject Name", result.ErrorMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SignPackageAsync_AcceptsMultiplePackagesInOneProcess()
    {
        ProcessRunRequest? captured = null;
        var processRunner = new StubProcessRunner(request => {
            captured = request;
            return new ProcessRunResult(0, string.Empty, string.Empty, request.FileName, TimeSpan.Zero, timedOut: false);
        });
        var client = new DotNetNuGetClient(processRunner);

        var result = await client.SignPackageAsync(new DotNetNuGetSignRequest(
            packagePaths: new[]
            {
                @"C:\repo\Artifacts\One.1.0.0.nupkg",
                @"C:\repo\Artifacts\Two.1.0.0.nupkg"
            },
            certificateFingerprint: "ABC123",
            certificateStoreLocation: "CurrentUser",
            timeStampServer: "http://timestamp.digicert.com",
            overwrite: true));

        Assert.NotNull(captured);
        Assert.Equal(
            [
                "nuget",
                "sign",
                @"C:\repo\Artifacts\One.1.0.0.nupkg",
                @"C:\repo\Artifacts\Two.1.0.0.nupkg",
                "--certificate-fingerprint",
                "ABC123",
                "--certificate-store-location",
                "CurrentUser",
                "--certificate-store-name",
                "My",
                "--timestamper",
                "http://timestamp.digicert.com",
                "--overwrite"
            ],
            captured!.Arguments);
        Assert.True(result.Succeeded);
    }

    [Fact]
    public async Task SignPackagesIndividuallyAsync_ReportsEachSuccessfulPackageOnce()
    {
        var events = new List<string>();
        var completedDurations = new Dictionary<string, TimeSpan>();
        var attempts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var processRunner = new StubProcessRunner(request =>
        {
            string package = request.Arguments[2];
            attempts[package] = attempts.TryGetValue(package, out int count) ? count + 1 : 1;
            Assert.Equal($"{Path.GetFileName(package)}:start:{attempts[package]}", events[^1]);
            return new ProcessRunResult(0, "Package(s) signed successfully.", string.Empty, request.FileName, TimeSpan.FromSeconds(2), timedOut: false);
        });
        var client = new DotNetNuGetClient(processRunner);
        string first = @"C:\repo\Artifacts\One.1.0.0.nupkg";
        string second = @"C:\repo\Artifacts\Two.1.0.0.nupkg";

        var outcome = await client.SignPackagesIndividuallyAsync(new DotNetNuGetSignRequest(
            new[] { first, second },
            certificateFingerprint: "ABC123",
            certificateStoreLocation: "CurrentUser",
            timeStampServer: "http://timestamp.digicert.com"),
            progress: (package, attempt, result) =>
            {
                events.Add($"{Path.GetFileName(package)}:{(result is null ? $"start:{attempt}" : $"end:{result.Succeeded}")}");
                if (result is not null) completedDurations.Add(package, result.Duration);
            });

        Assert.True(outcome.Result.Succeeded, outcome.Result.ErrorMessage);
        Assert.Empty(outcome.FailedPackages);
        Assert.Equal(1, attempts[first]);
        Assert.Equal(1, attempts[second]);
        Assert.Equal(TimeSpan.FromSeconds(2), completedDurations[first]);
        Assert.Equal(TimeSpan.FromSeconds(2), completedDurations[second]);
        Assert.Contains($"{Path.GetFileName(first)}: signed", outcome.Result.StdOut, StringComparison.Ordinal);
        Assert.Equal([
            $"{Path.GetFileName(first)}:start:1",
            $"{Path.GetFileName(first)}:end:True",
            $"{Path.GetFileName(second)}:start:1",
            $"{Path.GetFileName(second)}:end:True"], events);
    }

    [Theory]
    [InlineData(false, 0)]
    [InlineData(false, 1)]
    [InlineData(true, 1)]
    public async Task SignPackagesIndividuallyAsync_StopsAtFailureAndReportsUnattemptedPackages(bool timedOut, int failedIndex)
    {
        string[] packages = [Path.GetFullPath("One.1.0.0.nupkg"), Path.GetFullPath("Two.1.0.0.nupkg"), Path.GetFullPath("Three.1.0.0.nupkg")];
        var attempted = new List<string>();
        var processRunner = new StubProcessRunner(request =>
        {
            string package = request.Arguments[2];
            attempted.Add(package);
            return package == packages[failedIndex]
                ? new ProcessRunResult(timedOut ? -1 : 1, string.Empty, timedOut ? "Timeout" : "Access denied", request.FileName, TimeSpan.Zero, timedOut)
                : new ProcessRunResult(0, "Package(s) signed successfully.", string.Empty, request.FileName, TimeSpan.Zero, timedOut: false);
        });
        var client = new DotNetNuGetClient(processRunner);

        var outcome = await client.SignPackagesIndividuallyAsync(new DotNetNuGetSignRequest(
            packages,
            certificateFingerprint: "ABC123",
            certificateStoreLocation: "CurrentUser",
            timeStampServer: "http://timestamp.digicert.com"));

        Assert.False(outcome.Result.Succeeded);
        Assert.Equal(packages.Take(failedIndex + 1), attempted);
        Assert.Equal(packages.Skip(failedIndex), outcome.FailedPackages);
        Assert.Equal(timedOut, outcome.Result.TimedOut);
        Assert.Contains($"{2 - failedIndex} remaining package(s) were not attempted", outcome.Result.ErrorMessage, StringComparison.Ordinal);
        Assert.Contains(Path.GetFileName(packages[failedIndex]), outcome.Result.ErrorMessage, StringComparison.Ordinal);
        if (failedIndex > 0)
        {
            Assert.Contains($"{Path.GetFileName(packages[0])}: signed", outcome.Result.StdOut, StringComparison.Ordinal);
            Assert.DoesNotContain($"{Path.GetFileName(packages[0])}:", outcome.Result.ErrorMessage, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SignPackagesIndividuallyAsync_SignsUntilTheKeyIsUsedThenRunsTheRestConcurrently(bool firstAlreadySigned)
    {
        var root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "PowerForge.Tests", Guid.NewGuid().ToString("N")));
        try
        {
            string[] packages = Enumerable.Range(1, 5).Select(index => Path.Combine(root.FullName, $"Package{index}.1.0.0.nupkg")).ToArray();
            if (firstAlreadySigned)
            {
                // A preserved package does not use the key, so it must not start parallel signing.
                using var archive = ZipFile.Open(packages[0], ZipArchiveMode.Create);
                archive.CreateEntry(".signature.p7s");
            }
            string unlockPackage = firstAlreadySigned ? packages[1] : packages[0];
            var unlockFinished = false;
            var startedBeforeUnlock = new List<string>();
            var running = 0;
            var maxRunning = 0;
            var gated = 0;
            using var gate = new CountdownEvent(3);
            var callerThread = Environment.CurrentManagedThreadId;
            var progressThreads = new HashSet<int>();
            var progressEvents = new List<string>();
            var processRunner = new StubProcessRunner(request =>
            {
                string package = request.Arguments[2];
                lock (startedBeforeUnlock)
                {
                    if (!Volatile.Read(ref unlockFinished) && package != unlockPackage) startedBeforeUnlock.Add(package);
                }
                InterlockedMax(ref maxRunning, Interlocked.Increment(ref running));
                if (package != unlockPackage && Interlocked.Increment(ref gated) <= 3)
                {
                    // Hold the first three packages after the unlock until all three are running.
                    gate.Signal();
                    if (!gate.Wait(TimeSpan.FromSeconds(30)))
                        throw new TimeoutException("Fewer than three packages were signed concurrently.");
                }
                Interlocked.Decrement(ref running);
                if (package == unlockPackage) Volatile.Write(ref unlockFinished, true);
                return new ProcessRunResult(0, "Package(s) signed successfully.", string.Empty, request.FileName, TimeSpan.Zero, timedOut: false);
            });
            var client = new DotNetNuGetClient(processRunner);

            var outcome = await client.SignPackagesIndividuallyAsync(new DotNetNuGetSignRequest(
                packages,
                certificateFingerprint: "ABC123",
                certificateStoreLocation: "CurrentUser",
                timeStampServer: "http://timestamp.digicert.com"),
                progress: (package, _, result) =>
                {
                    progressThreads.Add(Environment.CurrentManagedThreadId);
                    progressEvents.Add($"{Path.GetFileName(package)}:{(result is null ? "start" : "end")}");
                },
                maxParallelism: 3);

            Assert.True(outcome.Result.Succeeded, outcome.Result.ErrorMessage);
            Assert.Empty(startedBeforeUnlock);
            Assert.Equal(3, maxRunning);
            // Release progress handlers are not thread-safe; every callback stays on the caller's thread.
            Assert.Equal(new[] { callerThread }, progressThreads);
            Assert.All(packages, package =>
            {
                Assert.Single(progressEvents, item => item == $"{Path.GetFileName(package)}:start");
                Assert.Single(progressEvents, item => item == $"{Path.GetFileName(package)}:end");
            });
        }
        finally
        {
            try { root.Delete(recursive: true); } catch { /* best effort */ }
        }
    }

    [Fact]
    public async Task SignPackagesIndividuallyAsync_CanceledBeforeStartDoesNotSign()
    {
        var calls = 0;
        var progressCalls = 0;
        var client = new DotNetNuGetClient(new StubProcessRunner(request =>
        {
            calls++;
            return new ProcessRunResult(0, string.Empty, string.Empty, request.FileName, TimeSpan.Zero, timedOut: false);
        }));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.SignPackagesIndividuallyAsync(
            new DotNetNuGetSignRequest(
                new[] { Path.GetFullPath("One.1.0.0.nupkg") },
                certificateFingerprint: "ABC123",
                certificateStoreLocation: "CurrentUser",
                timeStampServer: "http://timestamp.digicert.com"),
            cancellation.Token,
            progress: (_, _, _) => progressCalls++));

        Assert.Equal(0, calls);
        Assert.Equal(0, progressCalls);
    }

    private static void InterlockedMax(ref int target, int value)
    {
        int current;
        while (value > (current = Volatile.Read(ref target)) &&
               Interlocked.CompareExchange(ref target, value, current) != current)
        {
        }
    }

    [Fact]
    public async Task SignPackageAsync_DefaultPreservesAlreadySignedPackage()
    {
        var root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "PowerForge.Tests", Guid.NewGuid().ToString("N")));
        try
        {
            var packagePath = Path.Combine(root.FullName, "Test.1.0.0.nupkg");
            using (var archive = ZipFile.Open(packagePath, ZipArchiveMode.Create))
            {
                archive.CreateEntry("Test.nuspec");
                archive.CreateEntry(".signature.p7s");
            }

            var calls = 0;
            var client = new DotNetNuGetClient(new StubProcessRunner(request =>
            {
                calls++;
                return new ProcessRunResult(0, string.Empty, string.Empty, request.FileName, TimeSpan.Zero, timedOut: false);
            }));

            var result = await client.SignPackageAsync(new DotNetNuGetSignRequest(
                packagePath,
                certificateFingerprint: "ABC123",
                certificateStoreLocation: "CurrentUser",
                timeStampServer: "http://timestamp.digicert.com"));

            Assert.True(result.Succeeded);
            Assert.Equal(0, calls);
            Assert.Contains("Preserved 1 already signed", result.StdOut, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            try { root.Delete(recursive: true); } catch { }
        }
    }

    private sealed class StubProcessRunner : IProcessRunner
    {
        private readonly Func<ProcessRunRequest, ProcessRunResult> _execute;

        public StubProcessRunner(Func<ProcessRunRequest, ProcessRunResult> execute)
        {
            _execute = execute;
        }

        public Task<ProcessRunResult> RunAsync(ProcessRunRequest request, CancellationToken cancellationToken = default)
            => Task.FromResult(_execute(request));
    }
}
