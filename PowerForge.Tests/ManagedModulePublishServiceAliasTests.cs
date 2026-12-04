using PowerForge;

namespace PowerForge.Tests;

public sealed class ManagedModulePublishServiceAliasTests
{
    [Fact]
    public async Task Publish_records_hash_of_the_packed_payload_before_the_upload()
    {
        using var root = new TemporaryDirectory();
        string payload = Directory.CreateDirectory(Path.Combine(root.Path, "Module")).FullName;
        var manifest = Path.Combine(payload, "TestModule.psd1");
        File.WriteAllText(manifest, "@{ ModuleVersion = '1.0.0'; Author = 'Tests'; Description = 'Test module'; RootModule = 'TestModule.psm1' }");
        File.WriteAllText(Path.Combine(payload, "TestModule.psm1"), "function Get-Example { 42 }");
        string obj = Directory.CreateDirectory(Path.Combine(payload, "obj")).FullName;
        File.WriteAllText(Path.Combine(obj, "not-shipped.txt"), "intermediate output");
        var requests = new List<ManagedModuleRepositoryClientTests.RecordedRequest>();
        using var client = new HttpClient(new ManagedModuleRepositoryClientTests.ManagedModuleHandler(requests));
        var publisher = new ManagedModulePublishService(new NullLogger(), new ManagedModuleRepositoryClient(new NullLogger(), client));
        string? recordedHash = null;

        var result = await publisher.PublishAsync(new ManagedModulePublishRequest
        {
            ModulePath = payload,
            Name = "TestModule",
            ManifestPath = manifest,
            Repository = new ManagedModuleRepository("Remote", "https://example.test/v3/index.json"),
            OutputDirectory = Path.Combine(root.Path, "packages"),
            SkipDependenciesCheck = true,
            PackagePreparedForPublish = (path, address) =>
            {
                Assert.Equal("https://example.test/publish/", address);
                recordedHash = PublishedModuleAssetRecoveryService.ReadPackagePayloadHash(path, "TestModule");
            },
            RemotePublishAttempted = () => Assert.NotNull(recordedHash)
        });

        Assert.True(result.Published);
        Assert.NotEqual(PowerForgePayloadInventoryHash.ComputeDirectory(payload), recordedHash);
        Assert.True(PublishedModuleAssetRecoveryService.MatchesPackagePayload(result.PackagePath, "TestModule", recordedHash!));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Publish_existing_package_reuses_aliased_output_before_remote_publish(bool force)
    {
        using var root = new TemporaryDirectory();
        var sourceDirectory = Path.Combine(root.Path, "packages");
        var outputDirectory = Path.Combine(root.Path, "output");
        Directory.CreateDirectory(sourceDirectory);
        Directory.CreateDirectory(outputDirectory);
        var packagePath = Path.Combine(sourceDirectory, "Company.Tools.1.0.0.nupkg");
        var destinationPath = Path.Combine(outputDirectory, Path.GetFileName(packagePath));
        TestPackageFactory.Create(packagePath, "Company.Tools", "1.0.0");
        TestFileLink.CreateHardLink(destinationPath, packagePath);
        var requests = new List<ManagedModuleRepositoryClientTests.RecordedRequest>();
        using var httpClient = new HttpClient(new ManagedModuleRepositoryClientTests.ManagedModuleHandler(requests));
        var repositoryClient = new ManagedModuleRepositoryClient(new NullLogger(), httpClient);
        var service = new ManagedModulePublishService(new NullLogger(), repositoryClient);

        var result = await service.PublishAsync(new ManagedModulePublishRequest
        {
            PackagePath = packagePath,
            Repository = new ManagedModuleRepository("Remote", "https://example.test/v3/index.json"),
            OutputDirectory = outputDirectory,
            SkipDependenciesCheck = true,
            Force = force
        });

        Assert.True(result.Published);
        Assert.False(result.Duplicate);
        Assert.Equal(destinationPath, result.PackagePath);
        Assert.Equal(File.ReadAllBytes(packagePath), File.ReadAllBytes(destinationPath));
        Assert.Contains(requests, request => request.Url == "https://example.test/publish/" && request.Method == HttpMethod.Put);
    }
}
