using System.IO.Compression;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Http;

namespace PowerForge.Tests;

public sealed class PublishVerificationHostServiceTests
{
    [Fact]
    public async Task VerifyAsync_NuGetFeed_VerifiesPackageAgainstResolvedFlatContainer()
    {
        using var packageScope = CreateTemporaryPackage("Contoso.ReleaseOps", "1.2.3");
        using var client = new HttpClient(new StubHttpMessageHandler(request => CreateResponse(request.RequestUri)));
        using var service = new PublishVerificationHostService(
            client,
            new PowerShellRepositoryResolver(new StubPowerShellRunner(_ => new PowerShellRunResult(1, string.Empty, string.Empty, "pwsh"))),
            new ModuleManifestMetadataReader());

        var result = await service.VerifyAsync(new PublishVerificationRequest {
            RootPath = packageScope.RootPath,
            RepositoryName = "Contoso.ReleaseOps",
            AdapterKind = "ProjectBuild",
            TargetName = "Contoso.ReleaseOps.1.2.3.nupkg",
            TargetKind = "NuGet",
            Destination = "https://packages.contoso.test/nuget/v3/index.json",
            SourcePath = packageScope.PackagePath
        });

        Assert.Equal(PublishVerificationStatus.Verified, result.Status);
        Assert.Contains("packages.contoso.test", result.Summary);
    }

    [Fact]
    public async Task VerifyAsync_PowerShellRepository_UsesSharedRepositoryResolverAndManifestReader()
    {
        using var moduleScope = CreateTemporaryModule("ContosoModule", "2.5.0", "preview1");
        using var client = new HttpClient(new StubHttpMessageHandler(request => CreateResponse(request.RequestUri)));
        using var service = new PublishVerificationHostService(
            client,
            new PowerShellRepositoryResolver(new StubPowerShellRunner(request => {
                if (request.CommandText is not null && request.CommandText.Contains("Get-PSResourceRepository", StringComparison.Ordinal))
                {
                    return new PowerShellRunResult(
                        0,
                        "{\"Name\":\"PrivateGallery\",\"SourceUri\":\"https://packages.contoso.test/powershell/v3/index.json\",\"PublishUri\":\"https://packages.contoso.test/powershell/api/v2/package\"}",
                        string.Empty,
                        "pwsh");
                }

                return new PowerShellRunResult(1, string.Empty, "Unexpected script", "pwsh");
            })),
            new ModuleManifestMetadataReader());

        var result = await service.VerifyAsync(new PublishVerificationRequest {
            RootPath = moduleScope.RootPath,
            RepositoryName = "ContosoModule",
            AdapterKind = "ModuleBuild",
            TargetName = "ContosoModule",
            TargetKind = "PowerShellRepository",
            Destination = "PrivateGallery",
            SourcePath = moduleScope.ModuleRoot
        });

        Assert.Equal(PublishVerificationStatus.Verified, result.Status);
        Assert.Contains("packages.contoso.test", result.Summary);
        Assert.Contains("2.5.0-preview1", result.Summary);
    }

    [Fact]
    public async Task ReleaseVerification_RetriesUnindexedPackagesAndMissingAssetsWithoutRepeatingVerifiedChecks()
    {
        var calls = new ConcurrentDictionary<string, int>();
        using var client = new HttpClient(new StubHttpMessageHandler(request =>
        {
            Assert.Contains(request.Method, new[] { HttpMethod.Get, HttpMethod.Head });
            var address = request.RequestUri!;
            int count = calls.AddOrUpdate(address.Host, 1, (_, previous) => previous + 1);
            if (address.Host == "api.github.com")
            {
                var assets = count == 1 ? "[]" : """[{"name":"module.zip","state":"uploaded"}]""";
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent($$"""{"tag_name":"v1.2.3","draft":false,"assets":{{assets}}}""")
                };
            }

            if (address.Host == "api.nuget.org")
            {
                Assert.EndsWith("/contoso/1.2.3/contoso.1.2.3.nupkg", address.AbsolutePath, StringComparison.Ordinal);
                return new HttpResponseMessage(count <= 2 ? HttpStatusCode.NotFound : HttpStatusCode.OK);
            }

            Assert.Equal("https://www.powershellgallery.com/api/v2/package/Contoso/1.2.3", address.AbsoluteUri);
            return new HttpResponseMessage(HttpStatusCode.OK);
        }));
        using var service = new PublishVerificationHostService(client, new PowerShellRepositoryResolver());
        var report = new PublishedReleaseVerificationReport
        {
            ReleaseVersion = "1.2.3",
            Checks =
            [
                new() { Target = new() { TargetKind = "GitHub", TargetName = "Contoso/Repo v1.2.3",
                    Version = "v1.2.3", Destination = "https://api.github.com/repos/Contoso/Repo/releases/tags/v1.2.3",
                    ExpectedAssets = ["module.zip"] } },
                new() { Target = new() { TargetKind = "NuGet", TargetName = "Contoso",
                    Version = "1.2.3+build.7", PackageId = "Contoso", Destination = "https://api.nuget.org/v3/index.json" } },
                new() { Target = new() { TargetKind = "PowerShellRepository", TargetName = "Contoso",
                    Version = "1.2.3", PackageId = "Contoso", Destination = "PSGallery" } }
            ]
        };

        var path = Path.Combine(Path.GetTempPath(), $"powerforge-published-{Guid.NewGuid():N}.json");
        try
        {
            PublishedReleaseVerifier.WriteReport(path, report);
            var saved = PublishedReleaseVerifier.ReadReport(path);
            await PublishedReleaseVerifier.VerifyAsync(saved, service, TimeSpan.FromSeconds(5), TimeSpan.Zero, CancellationToken.None);
            Assert.All(saved.Checks, check => Assert.Equal(PublishVerificationStatus.Verified, check.Result?.Status));
            Assert.Equal(2, calls["api.github.com"]);
            Assert.Equal(3, calls["api.nuget.org"]);
            Assert.Equal(1, calls["www.powershellgallery.com"]);

            PublishedReleaseVerifier.WriteReport(path, saved);
            var recovered = PublishedReleaseVerifier.ReadReport(path);
            Assert.All(recovered.Checks, item => Assert.True(item.VerificationDuration > TimeSpan.Zero));
            await PublishedReleaseVerifier.VerifyAsync(recovered, service,
                TimeSpan.FromSeconds(5), TimeSpan.Zero, CancellationToken.None);
            Assert.Equal(6, calls.Values.Sum());
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData("NuGet", "https://packages.contoso.test/index.json", null)]
    [InlineData("GitHub", "https://packages.contoso.test/tag/v1.2.3", null)]
    [InlineData("PowerShellRepository", "PrivateGallery", ".")]
    public async Task ReleaseVerification_RejectsTargetsThatRequirePrivateEndpointsOrLocalFiles(
        string kind, string destination, string? sourcePath)
    {
        int networkCalls = 0;
        int repositoryLookups = 0;
        using var client = new HttpClient(new StubHttpMessageHandler(_ =>
        {
            networkCalls++;
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }));
        using var service = new PublishVerificationHostService(client, new PowerShellRepositoryResolver(new StubPowerShellRunner(_ =>
        {
            repositoryLookups++;
            return new PowerShellRunResult(0, string.Empty, string.Empty, "pwsh");
        })));
        var check = new PublishedReleaseVerificationCheck
        {
            Target = new PublishVerificationRequest
            {
                TargetKind = kind,
                PackageId = kind == "NuGet" ? "Contoso" : null,
                Version = kind == "NuGet" ? "1.2.3" : null,
                Destination = destination,
                SourcePath = sourcePath
            }
        };
        var report = new PublishedReleaseVerificationReport { ReleaseVersion = "1.2.3", Checks = [check] };

        await PublishedReleaseVerifier.VerifyAsync(report, service, TimeSpan.FromSeconds(1),
            TimeSpan.FromSeconds(30), CancellationToken.None);

        Assert.Equal(PublishVerificationStatus.Failed, check.Result?.Status);
        Assert.Equal(0, networkCalls);
        Assert.Equal(0, repositoryLookups);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, PublishVerificationStatus.Pending)]
    [InlineData(HttpStatusCode.Forbidden, PublishVerificationStatus.Failed)]
    public async Task ReleaseVerification_ReportsIndexingTimeoutAndPermanentRejectionSeparately(
        HttpStatusCode response, PublishVerificationStatus expected)
    {
        using var client = new HttpClient(new StubHttpMessageHandler(_ => new HttpResponseMessage(response)));
        using var service = new PublishVerificationHostService(client, new PowerShellRepositoryResolver());
        var check = new PublishedReleaseVerificationCheck
        {
            Target = new PublishVerificationRequest
            {
                TargetKind = "NuGet",
                TargetName = "Contoso",
                PackageId = "Contoso",
                Version = "1.2.3",
                Destination = "https://api.nuget.org/v3/index.json"
            }
        };
        var report = new PublishedReleaseVerificationReport { ReleaseVersion = "1.2.3", Checks = [check] };
        await PublishedReleaseVerifier.VerifyAsync(report, service, TimeSpan.FromMilliseconds(250),
            TimeSpan.FromSeconds(30), CancellationToken.None);
        Assert.Equal(expected, check.Result?.Status);
        Assert.True(check.VerificationDuration > TimeSpan.Zero);
        Assert.Contains($"HTTP {(int)response}", check.Result!.Summary);
    }

    [Fact]
    public async Task ReleaseVerification_PreservesGitHubRateLimitResetAcrossSavedRetries()
    {
        int calls = 0;
        using var client = new HttpClient(new StubHttpMessageHandler(_ =>
        {
            calls++;
            var response = new HttpResponseMessage(HttpStatusCode.Forbidden);
            response.Headers.Add("X-RateLimit-Remaining", "0");
            response.Headers.Add("X-RateLimit-Reset", DateTimeOffset.UtcNow.AddMinutes(5).ToUnixTimeSeconds().ToString());
            return response;
        }));
        using var service = new PublishVerificationHostService(client, new PowerShellRepositoryResolver());
        var check = new PublishedReleaseVerificationCheck
        {
            Target = new PublishVerificationRequest
            {
                TargetKind = "GitHub",
                TargetName = "Contoso/Repo",
                Version = "v1.2.3",
                Destination = "https://api.github.com/repos/Contoso/Repo/releases/tags/v1.2.3"
            }
        };
        var report = new PublishedReleaseVerificationReport { ReleaseVersion = "1.2.3", Checks = [check] };

        await PublishedReleaseVerifier.VerifyAsync(report, service, TimeSpan.FromMilliseconds(250),
            TimeSpan.Zero, CancellationToken.None);

        Assert.Equal(PublishVerificationStatus.Pending, check.Result?.Status);
        Assert.Contains("HTTP 403", check.Result!.Summary);

        var path = Path.Combine(Path.GetTempPath(), $"powerforge-published-{Guid.NewGuid():N}.json");
        try
        {
            PublishedReleaseVerifier.WriteReport(path, report);
            var saved = PublishedReleaseVerifier.ReadReport(path);
            await PublishedReleaseVerifier.VerifyAsync(saved, service, TimeSpan.FromMilliseconds(250),
                TimeSpan.Zero, CancellationToken.None);
            var savedResult = Assert.Single(saved.Checks).Result;
            Assert.Equal(PublishVerificationStatus.Pending, savedResult?.Status);
            Assert.NotNull(savedResult!.RetryNotBeforeUtc);
            Assert.Equal(check.Result.RetryNotBeforeUtc, savedResult.RetryNotBeforeUtc);
        }
        finally
        {
            File.Delete(path);
        }
        Assert.Equal(1, calls);
    }

    private static HttpResponseMessage CreateResponse(Uri? requestUri)
    {
        var path = requestUri?.AbsolutePath ?? string.Empty;
        if (path.EndsWith("/index.json", StringComparison.OrdinalIgnoreCase))
        {
            return new HttpResponseMessage(HttpStatusCode.OK) {
                Content = new StringContent("{\"resources\":[{\"@id\":\"https://packages.contoso.test/v3-flatcontainer/\",\"@type\":\"PackageBaseAddress/3.0.0\"}]}")
            };
        }

        if (path.Contains("/v3-flatcontainer/", StringComparison.OrdinalIgnoreCase))
        {
            return new HttpResponseMessage(HttpStatusCode.OK);
        }

        return new HttpResponseMessage(HttpStatusCode.NotFound);
    }

    private static TemporaryPackageScope CreateTemporaryPackage(string packageId, string version)
    {
        var root = Path.Combine(Path.GetTempPath(), $"powerforge-package-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        var packagePath = Path.Combine(root, $"{packageId}.{version}.nupkg");
        using var archive = ZipFile.Open(packagePath, ZipArchiveMode.Create);
        var entry = archive.CreateEntry($"{packageId}.nuspec");
        using var stream = entry.Open();
        using var writer = new StreamWriter(stream);
        writer.Write($"""
            <?xml version="1.0" encoding="utf-8"?>
            <package>
              <metadata>
                <id>{packageId}</id>
                <version>{version}</version>
              </metadata>
            </package>
            """);

        return new TemporaryPackageScope(root, packagePath);
    }

    private static TemporaryModuleScope CreateTemporaryModule(string moduleName, string version, string preRelease)
    {
        var root = Path.Combine(Path.GetTempPath(), $"powerforge-module-{Guid.NewGuid():N}");
        var moduleRoot = Path.Combine(root, moduleName);
        Directory.CreateDirectory(moduleRoot);
        File.WriteAllText(
            Path.Combine(moduleRoot, $"{moduleName}.psd1"),
            "@{" + Environment.NewLine +
            $"    RootModule = '{moduleName}.psm1'" + Environment.NewLine +
            $"    ModuleVersion = '{version}'" + Environment.NewLine +
            "    PrivateData = @{" + Environment.NewLine +
            "        PSData = @{" + Environment.NewLine +
            $"            Prerelease = '{preRelease}'" + Environment.NewLine +
            "        }" + Environment.NewLine +
            "    }" + Environment.NewLine +
            "}" + Environment.NewLine);
        File.WriteAllText(Path.Combine(moduleRoot, $"{moduleName}.psm1"), "function Test-PowerForge { }");
        return new TemporaryModuleScope(root, moduleRoot);
    }

    private sealed class StubHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> responseFactory) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(responseFactory(request));
    }

    private sealed class StubPowerShellRunner : IPowerShellRunner
    {
        private readonly Func<PowerShellRunRequest, PowerShellRunResult> _execute;

        public StubPowerShellRunner(Func<PowerShellRunRequest, PowerShellRunResult> execute)
        {
            _execute = execute;
        }

        public PowerShellRunResult Run(PowerShellRunRequest request)
            => _execute(request);
    }

    private sealed class TemporaryPackageScope(string rootPath, string packagePath) : IDisposable
    {
        public string RootPath { get; } = rootPath;
        public string PackagePath { get; } = packagePath;

        public void Dispose()
        {
            if (Directory.Exists(RootPath))
            {
                Directory.Delete(RootPath, recursive: true);
            }
        }
    }

    private sealed class TemporaryModuleScope(string rootPath, string moduleRoot) : IDisposable
    {
        public string RootPath { get; } = rootPath;
        public string ModuleRoot { get; } = moduleRoot;

        public void Dispose()
        {
            if (Directory.Exists(RootPath))
            {
                Directory.Delete(RootPath, recursive: true);
            }
        }
    }
}
