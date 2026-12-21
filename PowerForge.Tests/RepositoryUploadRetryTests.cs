namespace PowerForge.Tests;

public sealed class RepositoryUploadRetryTests
{
    private const string StreamFailure = "Error while copying content to a stream.";

    [Theory]
    [InlineData("PSGallery", null, null, true)]
    [InlineData("PublicGallery", null, "https://www.powershellgallery.com/api/v2", true)]
    [InlineData("PublicGallery", "https://www.powershellgallery.com/api/v2", null, true)]
    [InlineData("PublicGallery", "https://packages.example.invalid/api/v2", "https://www.powershellgallery.com/api/v2", true)]
    [InlineData("PublicGallery", null, null, false)]
    [InlineData("PublicGallery", "https://www.powershellgallery.com/api/v2", "https://packages.example.invalid/api/v2", false)]
    public void IsPublicGalleryPublish_RecognizesExplicitGalleryEndpoints(string name, string? sourceUri, string? publishUri, bool expected)
    {
        var publish = new PublishConfiguration
        {
            RepositoryName = name,
            Repository = new PublishRepositoryConfiguration { SourceUri = sourceUri, PublishUri = publishUri }
        };

        Assert.Equal(expected, ModulePublisher.IsPublicGalleryPublish(publish));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Execute_RecoversOnlyWhenPublicPackageMatchesPreparedPayload(bool publishTheSamePayload)
    {
        string root = Path.Combine(Path.GetTempPath(), "PowerForge.Tests", Guid.NewGuid().ToString("N"));
        string payload = Directory.CreateDirectory(Path.Combine(root, "payload")).FullName;
        try
        {
            const string moduleName = "TestModule";
            File.WriteAllText(Path.Combine(payload, moduleName + ".psd1"), "@{ ModuleVersion = '1.0.0' }");
            string expectedHash = PowerForgePayloadInventoryHash.ComputeDirectory(payload);
            if (!publishTheSamePayload)
                File.WriteAllText(Path.Combine(payload, moduleName + ".psd1"), "@{ ModuleVersion = '1.0.0'; Author = 'different' }");
            string packagePath = Path.Combine(root, "TestModule.1.0.0.nupkg");
            System.IO.Compression.ZipFile.CreateFromDirectory(payload, packagePath);
            var failure = Failure(StreamFailure);
            int checks = 0;
            int uploads = 0;

            RepositoryPublishResult? Execute() => RepositoryUploadRetry.Execute(
                () => { uploads++; throw failure; }, () => ++checks > 1, null, new NullLogger(),
                CancellationToken.None, (_, _) => { }, requireInitialAbsence: true,
                verifyPublishedPackage: () => PublishedModuleAssetRecoveryService.MatchesPackagePayload(packagePath, moduleName, expectedHash));

            if (publishTheSamePayload)
                Assert.Null(Execute());
            else
                Assert.Same(failure, Assert.Throws<ReleasePreflightException>(() => Execute()).InnerException);
            Assert.Equal(1, uploads);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Execute_ChecksExactVersionBeforeRetrying(bool alreadyPublished)
    {
        var events = new List<string>();
        var logger = new BufferedLogger();
        var result = new RepositoryPublishResult("test", false, "PSGallery", PublishTool.PSResourceGet, false, false);
        var failure = Failure(StreamFailure);
        int uploads = 0;
        int reads = 0;

        RepositoryPublishResult? Execute() => RepositoryUploadRetry.Execute(
            () =>
            {
                events.Add("upload");
                if (++uploads == 1) throw failure;
                return result;
            },
            () =>
            {
                events.Add("exact version");
                return ++reads == 2 && alreadyPublished;
            },
            error => { Assert.Same(failure, error); events.Add("save failure"); },
            logger, CancellationToken.None,
            (delay, _) => events.Add($"wait {delay.TotalSeconds:0}"));

        var expected = new[] { "exact version", "upload", "save failure", "wait 30", "exact version" };
        if (alreadyPublished)
        {
            var error = Assert.Throws<ReleasePreflightException>(() => Execute());
            Assert.Same(failure, error.InnerException);
            Assert.Contains("package could not be confirmed", error.Status);
            Assert.Equal(expected, events);
            Assert.DoesNotContain(logger.Entries, entry => entry.Message.Contains("continuing the release"));
        }
        else
        {
            Assert.Same(result, Execute());
            Assert.Equal(expected.Append("upload"), events);
            Assert.Contains(logger.Entries, entry => entry.Message.Contains("retrying upload (2/3)"));
        }
    }

    [Fact]
    public void Execute_StopsAfterThreeAttemptsAndKeepsTheFinalError()
    {
        var delays = new List<TimeSpan>();
        int uploads = 0, checks = 0, failures = 0;
        var error = Failure("The server returned (504) Gateway Timeout.");
        var final = Assert.Throws<RepositoryPublishDiagnosticException>(() => RepositoryUploadRetry.Execute(
            () => { uploads++; throw error; },
            () => { checks++; return false; },
            _ => failures++, new NullLogger(), CancellationToken.None,
            (delay, _) => delays.Add(delay)));

        Assert.Same(error, final);
        Assert.Equal(3, uploads);
        Assert.Equal(3, failures);
        Assert.Equal(4, checks);
        Assert.Equal(new[] { TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(90) }, delays);
    }

    [Theory]
    [InlineData(true, 2)]
    [InlineData(false, 3)]
    public void Execute_VerifiesThePackageAfterAConflictOrTheFinalAmbiguousAttempt(bool conflict, int expectedUploads)
    {
        int uploads = 0;
        int checks = 0;
        var outcome = RepositoryUploadRetry.Execute(
            () => throw Failure(++uploads > 1 && conflict ? "HTTP 409 Conflict" : StreamFailure),
            () => ++checks > expectedUploads, null, new NullLogger(), CancellationToken.None,
            (_, _) => { }, requireInitialAbsence: true, verifyPublishedPackage: () => true);

        Assert.Null(outcome);
        Assert.Equal(expectedUploads, uploads);
        Assert.Equal(expectedUploads + 1, checks);
    }

    [Theory]
    [InlineData("HTTP 401 Unauthorized")]
    [InlineData("HTTP 403 · connection reset")]
    [InlineData("HTTP status '403'. Connection reset")]
    [InlineData("HTTP 409: This version already exists")]
    [InlineData("Response status code does not indicate success: 400 (Bad Request). Error while copying content to a stream.")]
    [InlineData("Module manifest validation failed")]
    [InlineData("An unrelated filesystem error")]
    public void Execute_FailsImmediatelyForNonTransientErrors(string detail)
    {
        var error = Failure(detail);
        int failures = 0, checks = 0;
        var final = Assert.Throws<RepositoryPublishDiagnosticException>(() => RepositoryUploadRetry.Execute(
            () => throw error,
            () => { checks++; return false; },
            _ => failures++, new NullLogger(), CancellationToken.None,
            (_, _) => throw new Xunit.Sdk.XunitException("A permanent error reached the backoff.")));

        Assert.Same(error, final);
        Assert.Equal(1, failures);
        Assert.Equal(1, checks);
    }

    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, 0)]
    public void Execute_DoesNotCountAnExistingVersionAsTheResultOfThisUpload(bool coordinated, int expectedUploads)
    {
        int uploads = 0;
        var error = Assert.Throws<ReleasePreflightException>(() => RepositoryUploadRetry.Execute(
            () => { uploads++; throw Failure(StreamFailure); },
            () => true,
            null, new NullLogger(), CancellationToken.None,
            (_, _) => { }, requireInitialAbsence: coordinated));

        Assert.Contains("version", error.Status);
        Assert.Equal(expectedUploads, uploads);
    }

    [Theory]
    [InlineData(1, "", false)]
    [InlineData(4, "", false)]
    [InlineData(124, "", false)]
    [InlineData(124, "PFPWSGET::PUBLISH::START", true)]
    public void Failure_ClassifiesTimeoutOnlyDuringPublishing(int exitCode, string stdout, bool retry)
        => Assert.Equal(retry, RepositoryDiagnosticService.PublishFailure(
            PublishTool.PowerShellGet, exitCode, "The operation timed out.", stdout, "PSGallery", "TestModule", null, null).IsTransientUpload);

    [Theory]
    [InlineData("Response status code does not indicate success: 500 (Internal Server Error).")]
    [InlineData("HTTP 408")]
    [InlineData("HTTP 429")]
    [InlineData("Response status code does not indicate success: 413 (Request Entity Too Large).")]
    [InlineData("The underlying connection was closed")]
    [InlineData("The operation timed out")]
    public void Failure_ClassifiesTransientChildDiagnostics(string detail)
        => Assert.True(Failure(detail).IsTransientUpload);

    private static RepositoryPublishDiagnosticException Failure(string detail)
        => RepositoryDiagnosticService.PublishFailure(
            PublishTool.PSResourceGet, 1, detail, "PFPSRG::PUBLISH::START", "PSGallery", "TestModule", null, null);
}
