using System.IO.Compression;
using System.Net;
using System.Text;

namespace PowerForge.Tests;

public sealed class PublishedNuGetAssetRecoveryServiceTests
{
    [Theory]
    [InlineData(0, 600)]
    [InlineData(30, 0)]
    public void Constructor_RejectsNonPositiveRecoveryRequestTimeouts(
        int serviceIndexRequestTimeoutSeconds,
        int downloadRequestTimeoutSeconds)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new PublishedNuGetAssetRecoveryService(
            new NullLogger(),
            serviceIndexRequestTimeoutSeconds: serviceIndexRequestTimeoutSeconds,
            downloadRequestTimeoutSeconds: downloadRequestTimeoutSeconds));
    }

    [Fact]
    public void Restore_ReportsRegistryAndLocalPhasesForTwoHundredPackages()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            const string version = "1.2.3";
            var ids = Enumerable.Range(1, 200).Select(i => "Package" + i).ToArray();
            var packages = ids.ToDictionary(id => id, id => CreatePackage(id, version, "published-" + id));
            var paths = ids.Select(id => Path.Combine(directory.FullName, id + ".nupkg")).ToArray();
            for (int i = 0; i < ids.Length; i++)
                File.WriteAllBytes(paths[i], CreatePackage(ids[i], version, "rebuilt"));

            var logger = new BufferedLogger();
            var handler = new NuGetRecoveryHandler(packages);
            var service = new PublishedNuGetAssetRecoveryService(logger, new NuGetV3PackageDownloader(handler));
            var restored = service.Restore("https://packages.example/v3/index.json", version, paths, CancellationToken.None);

            Assert.Equal(paths, restored);
            Assert.Equal(paths.Length, directory.GetFiles().Length);
            for (int i = 0; i < paths.Length; i++) Assert.Equal(packages[ids[i]], File.ReadAllBytes(paths[i]));
            var timing = Assert.Single(logger.Entries, entry => entry.Message.StartsWith("NuGet recovery completed for 200 packages")).Message;
            Assert.Contains("Registry download and validation", timing);
            Assert.Contains("local archive and replacement", timing);
            Assert.DoesNotContain("not started", timing);
        }
        finally { directory.Delete(true); }
    }

    [Fact]
    public void InvalidPackageCancelsAnotherPackagesIndexingWaitAndPreservesTheOriginalFailure()
    {
        var directory = Directory.CreateTempSubdirectory();
        using var waiting = new ManualResetEventSlim();
        try
        {
            const string version = "1.2.3";
            var paths = new[] { "Pending", "Broken" }.Select(id =>
            {
                var path = Path.Combine(directory.FullName, id + ".nupkg");
                File.WriteAllBytes(path, CreatePackage(id, version, "rebuilt"));
                return path;
            }).ToArray();
            var handler = new NuGetRecoveryHandler(CreatePackage("Wrong", version, "published"))
            {
                BeforePackage = uri =>
                {
                    if (uri.Contains("/pending/")) return new HttpResponseMessage(HttpStatusCode.NotFound);
                    Assert.True(waiting.Wait(TimeSpan.FromSeconds(15)));
                    return null;
                }
            };
            bool cancelled = false;
            var service = new PublishedNuGetAssetRecoveryService(new NullLogger(), new NuGetV3PackageDownloader(handler),
                delay: (_, token) =>
                {
                    waiting.Set();
                    cancelled = token.WaitHandle.WaitOne(TimeSpan.FromSeconds(15));
                    if (!cancelled) throw new TimeoutException();
                    token.ThrowIfCancellationRequested();
                });
            var error = Assert.Throws<InvalidOperationException>(() =>
                service.Restore("https://packages.example/v3/index.json", version, paths, CancellationToken.None));
            Assert.Contains("Wrong", error.Message);
            Assert.True(cancelled);
            Assert.Equal(2, directory.GetFiles().Length);
        }
        finally { directory.Delete(true); }
    }

    [Fact]
    public void Restore_ConcurrentReadbackDoesNotPromotePartialResults()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            const string version = "1.2.3";
            var ids = Enumerable.Range(1, 12).Select(i => "Package" + i).ToArray();
            var paths = ids.Select(id => Path.Combine(directory.FullName, id + ".nupkg")).ToArray();
            var packages = ids.ToDictionary(id => id, id => CreatePackage(id, version, "published"));
            var originals = ids.Select(id => CreatePackage(id, version, "original")).ToArray();
            for (int i = 0; i < ids.Length; i++) File.WriteAllBytes(paths[i], originals[i]);
            packages[ids.Last()] = CreatePackage("Wrong", version, "published");
            var handler = new NuGetRecoveryHandler(packages);
            var service = new PublishedNuGetAssetRecoveryService(new NullLogger(), new NuGetV3PackageDownloader(handler));
            var error = Assert.Throws<InvalidOperationException>(() =>
                service.Restore("https://packages.example/v3/index.json", version, paths, CancellationToken.None));
            Assert.Contains("Wrong", error.Message);
            Assert.Equal(paths.Length, directory.GetFiles().Length);
            for (int i = 0; i < paths.Length; i++) Assert.Equal(originals[i], File.ReadAllBytes(paths[i]));
        }
        finally { directory.Delete(true); }
    }

    [Fact]
    public void Restore_AppliesConfiguredPackageDownloadTimeout()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            const string packageId = "PowerForge.Build";
            const string version = "3.0.81";
            var packagePath = Path.Combine(root.FullName, $"{packageId}.{version}.nupkg");
            File.WriteAllBytes(packagePath, CreateToolPackage(packageId, version, "rebuilt"));
            var service = new PublishedNuGetAssetRecoveryService(
                new NullLogger(),
                new NuGetV3PackageDownloader(new NeverCompletingPackageHandler()),
                downloadRequestTimeoutSeconds: 1);

            Assert.ThrowsAny<OperationCanceledException>(() => service.Restore(
                "https://packages.example/v3/index.json",
                version,
                [packagePath],
                CancellationToken.None));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public void Restore_KeepsServiceIndexTimeoutIndependentFromPackageDownloadTimeout()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            const string packageId = "PowerForge.Build";
            const string version = "3.0.81";
            var packagePath = Path.Combine(root.FullName, $"{packageId}.{version}.nupkg");
            File.WriteAllBytes(packagePath, CreateToolPackage(packageId, version, "rebuilt"));
            var service = new PublishedNuGetAssetRecoveryService(
                new NullLogger(),
                new NuGetV3PackageDownloader(new NeverCompletingIndexHandler()),
                serviceIndexRequestTimeoutSeconds: 1,
                downloadRequestTimeoutSeconds: 10 * 60);

            Assert.ThrowsAny<OperationCanceledException>(() => service.Restore(
                "https://packages.example/v3/index.json",
                version,
                [packagePath],
                CancellationToken.None));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public void Restore_ReplacesRebuiltPackageWithExactPublishedBytes()
    {
        var root = Directory.CreateDirectory(Path.Combine(
            Path.GetTempPath(),
            "PowerForge.Tests",
            Guid.NewGuid().ToString("N")));
        try
        {
            const string packageId = "PowerForge.Web.Build";
            const string version = "3.0.81";
            var packagePath = Path.Combine(root.FullName, $"{packageId}.{version}.nupkg");
            var releaseZipPath = Path.Combine(root.FullName, $"{packageId}.{version}.zip");
            var rebuiltBytes = CreatePackage(packageId, version, "rebuilt-timestamped-signature");
            var publishedBytes = CreatePackage(packageId, version, "published-original-signature");
            File.WriteAllBytes(packagePath, rebuiltBytes);
            CreateReleaseZip(releaseZipPath, packageId, "rebuilt-timestamped-signature");

            var handler = new NuGetRecoveryHandler(publishedBytes);
            var service = new PublishedNuGetAssetRecoveryService(
                new NullLogger(),
                new NuGetV3PackageDownloader(handler));

            var restored = service.Restore(
                "https://packages.example/v3/index.json",
                version,
                [packagePath, releaseZipPath],
                CancellationToken.None);

            Assert.Equal(new[] { packagePath, releaseZipPath }, restored);
            Assert.Equal(publishedBytes, File.ReadAllBytes(packagePath));
            Assert.NotEqual(rebuiltBytes, File.ReadAllBytes(packagePath));
            using (var releaseZip = ZipFile.OpenRead(releaseZipPath))
            {
                Assert.Equal(
                    "published-original-signature",
                    ReadText(Assert.Single(
                        releaseZip.Entries,
                        entry => entry.FullName == $"net10.0\\{packageId}.dll")));
                Assert.Equal(
                    "preserve dependency",
                    ReadText(Assert.Single(
                        releaseZip.Entries,
                        entry => entry.FullName == "net10.0\\Dependency.dll")));
            }
            Assert.Equal(
                [
                    "https://packages.example/v3/index.json",
                    "https://packages.example/v3-flatcontainer/powerforge.web.build/3.0.81/powerforge.web.build.3.0.81.nupkg"
                ],
                handler.RequestUris);
            Assert.Empty(Directory.GetFiles(root.FullName, "*.tmp"));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public void Restore_RejectsSymbolPackageBeforeDownloadingOrReplacingAnything()
    {
        var root = Directory.CreateDirectory(Path.Combine(
            Path.GetTempPath(),
            "PowerForge.Tests",
            Guid.NewGuid().ToString("N")));
        try
        {
            var packagePath = Path.Combine(root.FullName, "PowerForge.3.0.81.nupkg");
            var symbolPath = Path.Combine(root.FullName, "PowerForge.3.0.81.snupkg");
            var packageBytes = CreatePackage("PowerForge", "3.0.81", "rebuilt");
            File.WriteAllBytes(packagePath, packageBytes);
            File.WriteAllText(symbolPath, "symbol-package");
            var handler = new NuGetRecoveryHandler(CreatePackage("PowerForge", "3.0.81", "published"));
            var service = new PublishedNuGetAssetRecoveryService(
                new NullLogger(),
                new NuGetV3PackageDownloader(handler));

            var exception = Assert.Throws<InvalidOperationException>(() => service.Restore(
                "https://packages.example/v3/index.json",
                "3.0.81",
                [packagePath, symbolPath],
                CancellationToken.None));

            Assert.Contains("cannot prove byte identity", exception.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Empty(handler.RequestUris);
            Assert.Equal(packageBytes, File.ReadAllBytes(packagePath));
            Assert.Equal("symbol-package", File.ReadAllText(symbolPath));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public void Restore_MapsPublishedDotNetToolPayloadIntoReleaseZip()
    {
        var root = Directory.CreateDirectory(Path.Combine(
            Path.GetTempPath(),
            "PowerForge.Tests",
            Guid.NewGuid().ToString("N")));
        try
        {
            const string packageId = "PowerForge.Build";
            const string version = "3.0.81";
            var packagePath = Path.Combine(root.FullName, $"{packageId}.{version}.nupkg");
            var releaseZipPath = Path.Combine(root.FullName, $"{packageId}.{version}.zip");
            var rebuiltBytes = CreateToolPackage(packageId, version, "rebuilt-tool-payload");
            var publishedBytes = CreateToolPackage(packageId, version, "published-tool-payload");
            File.WriteAllBytes(packagePath, rebuiltBytes);
            using (var releaseZip = ZipFile.Open(releaseZipPath, ZipArchiveMode.Create))
            {
                WriteTextEntry(releaseZip, "net10.0/PowerForge.Cli.dll", "rebuilt-tool-payload");
                WriteTextEntry(releaseZip, "net10.0/PowerForge.dll", "rebuilt-tool-payload");
            }
            var service = new PublishedNuGetAssetRecoveryService(
                new NullLogger(),
                new NuGetV3PackageDownloader(new NuGetRecoveryHandler(publishedBytes)));

            var restored = service.Restore(
                "https://packages.example/v3/index.json",
                version,
                [packagePath, releaseZipPath],
                CancellationToken.None);

            Assert.Equal(new[] { packagePath, releaseZipPath }, restored);
            using var recoveredZip = ZipFile.OpenRead(releaseZipPath);
            Assert.Equal(
                "published-tool-payload",
                ReadText(Assert.Single(recoveredZip.Entries, entry => entry.FullName == "net10.0/PowerForge.Cli.dll")));
            Assert.Equal(
                "published-tool-payload",
                ReadText(Assert.Single(recoveredZip.Entries, entry => entry.FullName == "net10.0/PowerForge.dll")));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public void Restore_MapsCustomToolsLayoutByRebuiltContent()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            const string packageId = "PowerForge.ModuleLoader";
            const string version = "3.0.81";
            var packagePath = Path.Combine(root.FullName, $"{packageId}.{version}.nupkg");
            var releaseZipPath = Path.Combine(root.FullName, $"{packageId}.{version}.zip");
            File.WriteAllBytes(packagePath, CreateLoaderPackage(packageId, version, "rebuilt"));
            var publishedBytes = CreateLoaderPackage(packageId, version, "published");
            using (var release = ZipFile.Open(releaseZipPath, ZipArchiveMode.Create))
            {
                WriteTextEntry(release, "net472/PowerForge.ModuleLoader.V4.dll", "rebuilt-desktop");
                WriteTextEntry(release, "netcoreapp3.1/PowerForge.ModuleLoader.V4.dll", "rebuilt-core");
            }

            var service = new PublishedNuGetAssetRecoveryService(
                new NullLogger(),
                new NuGetV3PackageDownloader(new NuGetRecoveryHandler(publishedBytes)));

            var restored = service.Restore(
                "https://packages.example/v3/index.json",
                version,
                [packagePath, releaseZipPath],
                CancellationToken.None);

            Assert.Equal([packagePath, releaseZipPath], restored);
            using var recovered = ZipFile.OpenRead(releaseZipPath);
            Assert.Equal("published-desktop", ReadText(Assert.Single(recovered.Entries, entry => entry.FullName == "net472/PowerForge.ModuleLoader.V4.dll")));
            Assert.Equal("published-core", ReadText(Assert.Single(recovered.Entries, entry => entry.FullName == "netcoreapp3.1/PowerForge.ModuleLoader.V4.dll")));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Restore_ReplacesOnlyTheReleaseEntryMatchingTheRebuiltAnalyzer(bool hasCollidingLibrary)
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            const string packageId = "PowerForge.Generators";
            const string version = "3.0.81";
            const string packageEntry = "analyzers/dotnet/cs/PowerForge.Generators.dll";
            const string releaseEntry = "netstandard2.0/PowerForge.Generators.dll";
            const string unrelatedEntry = "net8.0/PowerForge.Generators.dll";
            var packagePath = Path.Combine(root.FullName, $"{packageId}.{version}.nupkg");
            var releaseZipPath = Path.Combine(root.FullName, $"{packageId}.{version}.zip");
            var libraryEntry = hasCollidingLibrary ? $"lib/{releaseEntry}" : null;
            File.WriteAllBytes(packagePath, CreatePackage(packageId, version, "rebuilt-analyzer", packageEntry, libraryEntry));
            var publishedBytes = CreatePackage(packageId, version, "published-analyzer", packageEntry, libraryEntry);
            using (var release = ZipFile.Open(releaseZipPath, ZipArchiveMode.Create))
            {
                WriteTextEntry(release, releaseEntry, "rebuilt-analyzer");
                WriteTextEntry(release, unrelatedEntry, "unrelated-assembly");
            }

            var service = new PublishedNuGetAssetRecoveryService(
                new NullLogger(),
                new NuGetV3PackageDownloader(new NuGetRecoveryHandler(publishedBytes)));

            var restored = service.Restore(
                "https://packages.example/v3/index.json",
                version,
                [packagePath, releaseZipPath],
                CancellationToken.None);

            Assert.Equal([packagePath, releaseZipPath], restored);
            Assert.Equal(publishedBytes, File.ReadAllBytes(packagePath));
            using var recovered = ZipFile.OpenRead(releaseZipPath);
            Assert.Equal("published-analyzer", ReadText(Assert.Single(recovered.Entries, entry => entry.FullName == releaseEntry)));
            Assert.Equal("unrelated-assembly", ReadText(Assert.Single(recovered.Entries, entry => entry.FullName == unrelatedEntry)));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public void Restore_PrefersEachReleaseZipOwningPackageWhenToolAndLibraryPayloadsCollide()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            const string libraryPackageId = "PowerForge.Web";
            const string toolPackageId = "PowerForge.Web.Build";
            const string version = "3.0.81";
            const string assemblyName = "PowerForge.Web.dll";
            var libraryPackagePath = Path.Combine(root.FullName, $"{libraryPackageId}.{version}.nupkg");
            var toolPackagePath = Path.Combine(root.FullName, $"{toolPackageId}.{version}.nupkg");
            var libraryReleaseZipPath = Path.Combine(root.FullName, $"{libraryPackageId}.{version}.zip");
            var toolReleaseZipPath = Path.Combine(root.FullName, $"{toolPackageId}.{version}.zip");
            var publishedLibrary = CreatePackage(libraryPackageId, version, "published-library");
            var publishedTool = CreateToolPackageWithLibrary(
                toolPackageId,
                version,
                assemblyName,
                "published-tool");
            File.WriteAllBytes(libraryPackagePath, CreatePackage(libraryPackageId, version, "rebuilt-library"));
            File.WriteAllBytes(
                toolPackagePath,
                CreateToolPackageWithLibrary(toolPackageId, version, assemblyName, "rebuilt-tool"));
            CreateReleaseZipWithEntry(libraryReleaseZipPath, $"net10.0/{assemblyName}", "rebuilt-library");
            CreateReleaseZipWithEntry(toolReleaseZipPath, $"net10.0/{assemblyName}", "rebuilt-tool-zip");
            var service = new PublishedNuGetAssetRecoveryService(
                new NullLogger(),
                new NuGetV3PackageDownloader(new NuGetRecoveryHandler(
                    new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase)
                    {
                        [libraryPackageId] = publishedLibrary,
                        [toolPackageId] = publishedTool
                    })));

            var restored = service.Restore(
                "https://packages.example/v3/index.json",
                version,
                [libraryPackagePath, toolPackagePath, libraryReleaseZipPath, toolReleaseZipPath],
                CancellationToken.None);

            Assert.Equal(
                [libraryPackagePath, libraryReleaseZipPath, toolPackagePath, toolReleaseZipPath],
                restored);
            using (var libraryRelease = ZipFile.OpenRead(libraryReleaseZipPath))
            {
                Assert.Equal(
                    "published-library",
                    ReadText(Assert.Single(libraryRelease.Entries, entry => entry.FullName == $"net10.0/{assemblyName}")));
            }
            using (var toolRelease = ZipFile.OpenRead(toolReleaseZipPath))
            {
                Assert.Equal(
                    "published-tool",
                    ReadText(Assert.Single(toolRelease.Entries, entry => entry.FullName == $"net10.0/{assemblyName}")));
            }
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public void Restore_PrefersOwningPackageWhenLibraryPayloadsCollide()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            const string firstPackageId = "Shared.First";
            const string secondPackageId = "Shared.Second";
            const string version = "3.0.81";
            const string assemblyName = "Shared.Common.dll";
            var firstPackagePath = Path.Combine(root.FullName, $"{firstPackageId}.{version}.nupkg");
            var secondPackagePath = Path.Combine(root.FullName, $"{secondPackageId}.{version}.nupkg");
            var firstReleaseZipPath = Path.Combine(root.FullName, $"{firstPackageId}.{version}.zip");
            var publishedFirst = CreateLibraryPackageWithLibrary(
                firstPackageId,
                version,
                assemblyName,
                "published-first");
            var publishedSecond = CreateLibraryPackageWithLibrary(
                secondPackageId,
                version,
                assemblyName,
                "published-second");
            File.WriteAllBytes(
                firstPackagePath,
                CreateLibraryPackageWithLibrary(firstPackageId, version, assemblyName, "rebuilt-first"));
            File.WriteAllBytes(
                secondPackagePath,
                CreateLibraryPackageWithLibrary(secondPackageId, version, assemblyName, "rebuilt-second"));
            CreateReleaseZipWithEntry(firstReleaseZipPath, $"net10.0/{assemblyName}", "rebuilt-first");
            var service = new PublishedNuGetAssetRecoveryService(
                new NullLogger(),
                new NuGetV3PackageDownloader(new NuGetRecoveryHandler(
                    new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase)
                    {
                        [firstPackageId] = publishedFirst,
                        [secondPackageId] = publishedSecond
                    })));

            var restored = service.Restore(
                "https://packages.example/v3/index.json",
                version,
                [firstPackagePath, secondPackagePath, firstReleaseZipPath],
                CancellationToken.None);

            Assert.Equal(
                [firstPackagePath, firstReleaseZipPath, secondPackagePath],
                restored);
            using (var firstPackage = ZipFile.OpenRead(firstPackagePath))
            {
                Assert.Equal(
                    "published-first",
                    ReadText(Assert.Single(
                        firstPackage.Entries,
                        entry => entry.FullName == $"lib/net10.0/{assemblyName}")));
            }
            using var release = ZipFile.OpenRead(firstReleaseZipPath);
            Assert.Equal(
                "published-first",
                ReadText(Assert.Single(release.Entries, entry => entry.FullName == $"net10.0/{assemblyName}")));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public void Restore_PrefersOwningPackageBeforeMultipleDependenciesCollide()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            const string ownerPackageId = "Owner.Package";
            const string firstDependencyId = "Shared.First";
            const string secondDependencyId = "Shared.Second";
            const string version = "3.0.81";
            const string assemblyName = "Shared.Common.dll";
            var ownerPackagePath = Path.Combine(root.FullName, $"{ownerPackageId}.{version}.nupkg");
            var firstDependencyPath = Path.Combine(root.FullName, $"{firstDependencyId}.{version}.nupkg");
            var secondDependencyPath = Path.Combine(root.FullName, $"{secondDependencyId}.{version}.nupkg");
            var ownerReleaseZipPath = Path.Combine(root.FullName, $"{ownerPackageId}.{version}.zip");
            File.WriteAllBytes(
                ownerPackagePath,
                CreateLibraryPackageWithLibrary(ownerPackageId, version, assemblyName, "rebuilt-owner"));
            File.WriteAllBytes(
                firstDependencyPath,
                CreateLibraryPackageWithLibrary(firstDependencyId, version, assemblyName, "rebuilt-first"));
            File.WriteAllBytes(
                secondDependencyPath,
                CreateLibraryPackageWithLibrary(secondDependencyId, version, assemblyName, "rebuilt-second"));
            CreateReleaseZipWithEntry(ownerReleaseZipPath, $"net10.0/{assemblyName}", "rebuilt-owner");
            var service = new PublishedNuGetAssetRecoveryService(
                new NullLogger(),
                new NuGetV3PackageDownloader(new NuGetRecoveryHandler(
                    new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase)
                    {
                        [ownerPackageId] = CreateLibraryPackageWithLibrary(
                            ownerPackageId,
                            version,
                            assemblyName,
                            "published-owner"),
                        [firstDependencyId] = CreateLibraryPackageWithLibrary(
                            firstDependencyId,
                            version,
                            assemblyName,
                            "published-first"),
                        [secondDependencyId] = CreateLibraryPackageWithLibrary(
                            secondDependencyId,
                            version,
                            assemblyName,
                            "published-second")
                    })));

            var restored = service.Restore(
                "https://packages.example/v3/index.json",
                version,
                [ownerPackagePath, firstDependencyPath, secondDependencyPath, ownerReleaseZipPath],
                CancellationToken.None);

            Assert.Equal(
                [ownerPackagePath, ownerReleaseZipPath, firstDependencyPath, secondDependencyPath],
                restored);
            using var release = ZipFile.OpenRead(ownerReleaseZipPath);
            Assert.Equal(
                "published-owner",
                ReadText(Assert.Single(release.Entries, entry => entry.FullName == $"net10.0/{assemblyName}")));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public void Restore_RejectsConflictingLibraryPayloadsFromNonOwningPackages()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            const string ownerPackageId = "Owner.Package";
            const string firstDependencyId = "Shared.First";
            const string secondDependencyId = "Shared.Second";
            const string version = "3.0.81";
            const string sharedAssemblyName = "Shared.Common.dll";
            var ownerPackagePath = Path.Combine(root.FullName, $"{ownerPackageId}.{version}.nupkg");
            var firstDependencyPath = Path.Combine(root.FullName, $"{firstDependencyId}.{version}.nupkg");
            var secondDependencyPath = Path.Combine(root.FullName, $"{secondDependencyId}.{version}.nupkg");
            var ownerReleaseZipPath = Path.Combine(root.FullName, $"{ownerPackageId}.{version}.zip");
            File.WriteAllBytes(ownerPackagePath, CreatePackage(ownerPackageId, version, "rebuilt-owner"));
            File.WriteAllBytes(
                firstDependencyPath,
                CreateLibraryPackageWithLibrary(firstDependencyId, version, sharedAssemblyName, "rebuilt-first"));
            File.WriteAllBytes(
                secondDependencyPath,
                CreateLibraryPackageWithLibrary(secondDependencyId, version, sharedAssemblyName, "rebuilt-second"));
            CreateReleaseZipWithEntry(ownerReleaseZipPath, $"net10.0/{sharedAssemblyName}", "rebuilt-unknown");
            var service = new PublishedNuGetAssetRecoveryService(
                new NullLogger(),
                new NuGetV3PackageDownloader(new NuGetRecoveryHandler(
                    new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase)
                    {
                        [ownerPackageId] = CreatePackage(ownerPackageId, version, "published-owner"),
                        [firstDependencyId] = CreateLibraryPackageWithLibrary(
                            firstDependencyId,
                            version,
                            sharedAssemblyName,
                            "published-first"),
                        [secondDependencyId] = CreateLibraryPackageWithLibrary(
                            secondDependencyId,
                            version,
                            sharedAssemblyName,
                            "published-second")
                    })));

            var exception = Assert.Throws<InvalidOperationException>(() => service.Restore(
                "https://packages.example/v3/index.json",
                version,
                [ownerPackagePath, firstDependencyPath, secondDependencyPath, ownerReleaseZipPath],
                CancellationToken.None));

            Assert.Contains("conflicting library payload", exception.Message, StringComparison.Ordinal);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public void Restore_SelectsDependencyMatchingRebuiltAggregateReleasePayload()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            const string ownerPackageId = "Owner.Package";
            const string firstDependencyId = "Shared.First";
            const string secondDependencyId = "Shared.Second";
            const string version = "3.0.81";
            const string sharedAssemblyName = "Shared.Common.dll";
            var ownerPackagePath = Path.Combine(root.FullName, $"{ownerPackageId}.{version}.nupkg");
            var firstDependencyPath = Path.Combine(root.FullName, $"{firstDependencyId}.{version}.nupkg");
            var secondDependencyPath = Path.Combine(root.FullName, $"{secondDependencyId}.{version}.nupkg");
            var ownerReleaseZipPath = Path.Combine(root.FullName, $"{ownerPackageId}.{version}.zip");
            File.WriteAllBytes(ownerPackagePath, CreatePackage(ownerPackageId, version, "rebuilt-owner"));
            File.WriteAllBytes(
                firstDependencyPath,
                CreateLibraryPackageWithLibrary(firstDependencyId, version, sharedAssemblyName, "rebuilt-first"));
            File.WriteAllBytes(
                secondDependencyPath,
                CreateLibraryPackageWithLibrary(secondDependencyId, version, sharedAssemblyName, "rebuilt-second"));
            CreateReleaseZipWithEntry(ownerReleaseZipPath, $"net10.0/{sharedAssemblyName}", "rebuilt-second");
            var service = new PublishedNuGetAssetRecoveryService(
                new NullLogger(),
                new NuGetV3PackageDownloader(new NuGetRecoveryHandler(
                    new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase)
                    {
                        [ownerPackageId] = CreatePackage(ownerPackageId, version, "published-owner"),
                        [firstDependencyId] = CreateLibraryPackageWithLibrary(
                            firstDependencyId,
                            version,
                            sharedAssemblyName,
                            "published-first"),
                        [secondDependencyId] = CreateLibraryPackageWithLibrary(
                            secondDependencyId,
                            version,
                            sharedAssemblyName,
                            "published-second")
                    })));

            var restored = service.Restore(
                "https://packages.example/v3/index.json",
                version,
                [ownerPackagePath, firstDependencyPath, secondDependencyPath, ownerReleaseZipPath],
                CancellationToken.None);

            Assert.Equal(
                [ownerPackagePath, ownerReleaseZipPath, firstDependencyPath, secondDependencyPath],
                restored);
            using var release = ZipFile.OpenRead(ownerReleaseZipPath);
            Assert.Equal(
                "published-second",
                ReadText(Assert.Single(
                    release.Entries,
                    entry => entry.FullName == $"net10.0/{sharedAssemblyName}")));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public void Restore_ReportsThirtyMinuteIndexingBudgetAndHonorsCancellation()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            const string version = "3.0.188";
            string packagePath = Path.Combine(root.FullName, "PowerForge.Web.Build.3.0.188.nupkg");
            byte[] original = CreatePackage("PowerForge.Web.Build", version, "original-signed-payload");
            File.WriteAllBytes(packagePath, original);
            using var cancellation = new CancellationTokenSource();
            var logger = new BufferedLogger();
            var handler = new NuGetRecoveryHandler(original, packageNotFoundResponses: 1);
            var service = new PublishedNuGetAssetRecoveryService(
                logger,
                new NuGetV3PackageDownloader(handler),
                delay: (_, token) =>
                {
                    cancellation.Cancel();
                    token.ThrowIfCancellationRequested();
                });

            Assert.ThrowsAny<OperationCanceledException>(() => service.Restore(
                "https://packages.example/v3/index.json", version, [packagePath], cancellation.Token));

            var timing = Assert.Single(logger.Entries, entry => entry.Message.StartsWith("NuGet recovery interrupted")).Message;
            Assert.Contains("local archive and replacement not started", timing);
            string progress = Assert.Single(logger.Entries, entry => entry.Message.Contains("HTTP status 404")).Message;
            Assert.Contains("elapsed ", progress);
            Assert.Contains("budget 00:30:00", progress);
            Assert.Contains("HTTP status 404", progress);
            Assert.Equal(original, File.ReadAllBytes(packagePath));
            Assert.Equal([packagePath], Directory.GetFiles(root.FullName));

            var expired = new PublishedNuGetAssetRecoveryService(
                new NullLogger(),
                new NuGetV3PackageDownloader(new NuGetRecoveryHandler(original, packageNotFoundResponses: 1)),
                indexingTimeout: TimeSpan.Zero);
            var failure = Assert.Throws<InvalidOperationException>(() => expired.Restore(
                "https://packages.example/v3/index.json", version, [packagePath], CancellationToken.None));
            Assert.Contains("still unreadable after ", failure.Message);
            Assert.Contains("indexing budget 00:00:00", failure.Message);
            Assert.Contains("HTTP status 404", failure.Message);
            Assert.NotNull(failure.InnerException);
            Assert.Equal(original, File.ReadAllBytes(packagePath));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public void Restore_RetriesUntilNewlyPublishedPackageIsReadable()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            const string packageId = "PowerForge";
            const string version = "3.0.81";
            var packagePath = Path.Combine(root.FullName, $"{packageId}.{version}.nupkg");
            var publishedBytes = CreatePackage(packageId, version, "published");
            File.WriteAllBytes(packagePath, CreatePackage(packageId, version, "rebuilt"));
            var handler = new NuGetRecoveryHandler(publishedBytes, packageNotFoundResponses: 1);
            var service = new PublishedNuGetAssetRecoveryService(
                new NullLogger(),
                new NuGetV3PackageDownloader(handler),
                indexingTimeout: TimeSpan.FromSeconds(1),
                retryDelay: TimeSpan.Zero);

            service.Restore(
                "https://packages.example/v3/index.json",
                version,
                [packagePath],
                CancellationToken.None);

            Assert.Equal(3, handler.RequestUris.Count);
            Assert.Equal(publishedBytes, File.ReadAllBytes(packagePath));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public void Restore_DoesNotRetryInvalidPublishedPayload()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var packagePath = Path.Combine(root.FullName, "PowerForge.3.0.81.nupkg");
            File.WriteAllBytes(packagePath, CreatePackage("PowerForge", "3.0.81", "rebuilt"));
            var handler = new NuGetRecoveryHandler(Encoding.UTF8.GetBytes("not a NuGet package"));
            var service = new PublishedNuGetAssetRecoveryService(
                new NullLogger(),
                new NuGetV3PackageDownloader(handler),
                indexingTimeout: TimeSpan.FromSeconds(1),
                retryDelay: TimeSpan.Zero);

            Assert.Throws<InvalidOperationException>(() => service.Restore(
                "https://packages.example/v3/index.json",
                "3.0.81",
                [packagePath],
                CancellationToken.None));

            Assert.Equal(2, handler.RequestUris.Count);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    private static byte[] CreatePackage(
        string packageId,
        string version,
        string signatureMarker,
        string? payloadPath = null,
        string? collidingLibraryPath = null)
    {
        using var memory = new MemoryStream();
        using (var archive = new ZipArchive(memory, ZipArchiveMode.Create, leaveOpen: true))
        {
            var nuspec = archive.CreateEntry($"{packageId}.nuspec");
            using (var writer = new StreamWriter(nuspec.Open(), new UTF8Encoding(false)))
            {
                writer.Write(
                    $"<package><metadata><id>{packageId}</id><version>{version}</version></metadata></package>");
            }

            var signature = archive.CreateEntry(".signature.p7s");
            using (var signatureWriter = new StreamWriter(signature.Open(), new UTF8Encoding(false)))
                signatureWriter.Write(signatureMarker);

            if (collidingLibraryPath is not null)
                WriteTextEntry(archive, collidingLibraryPath, "unrelated-library");

            var payload = archive.CreateEntry(payloadPath ?? $"lib/net10.0/{packageId}.dll");
            using (var payloadWriter = new StreamWriter(payload.Open(), new UTF8Encoding(false)))
                payloadWriter.Write(signatureMarker);
        }

        return memory.ToArray();
    }

    private static byte[] CreateToolPackage(string packageId, string version, string payload)
    {
        using var memory = new MemoryStream();
        using (var archive = new ZipArchive(memory, ZipArchiveMode.Create, leaveOpen: true))
        {
            WriteTextEntry(
                archive,
                $"{packageId}.nuspec",
                $"<package><metadata><id>{packageId}</id><version>{version}</version></metadata></package>");
            WriteTextEntry(archive, "tools/net10.0/any/DotnetToolSettings.xml", "package-only metadata");
            WriteTextEntry(archive, "tools/net10.0/any/PowerForge.Cli.dll", payload);
            WriteTextEntry(archive, "tools/net10.0/any/PowerForge.dll", payload);
        }
        return memory.ToArray();
    }

    private static byte[] CreateLoaderPackage(string packageId, string version, string marker)
    {
        using var memory = new MemoryStream();
        using (var archive = new ZipArchive(memory, ZipArchiveMode.Create, leaveOpen: true))
        {
            WriteTextEntry(
                archive,
                $"{packageId}.nuspec",
                $"<package><metadata><id>{packageId}</id><version>{version}</version></metadata></package>");
            WriteTextEntry(archive, $"build/{packageId}.targets", "<Project />");
            WriteTextEntry(archive, "tools/loader/Core/PowerForge.ModuleLoader.V4.dll", $"{marker}-core");
            WriteTextEntry(archive, "tools/loader/Desktop/PowerForge.ModuleLoader.V4.dll", $"{marker}-desktop");
        }
        return memory.ToArray();
    }

    private static byte[] CreateToolPackageWithLibrary(
        string packageId,
        string version,
        string assemblyName,
        string payload)
    {
        using var memory = new MemoryStream();
        using (var archive = new ZipArchive(memory, ZipArchiveMode.Create, leaveOpen: true))
        {
            WriteTextEntry(
                archive,
                $"{packageId}.nuspec",
                $"<package><metadata><id>{packageId}</id><version>{version}</version></metadata></package>");
            WriteTextEntry(archive, "tools/net10.0/any/DotnetToolSettings.xml", "package-only metadata");
            WriteTextEntry(archive, $"tools/net10.0/any/{assemblyName}", payload);
        }
        return memory.ToArray();
    }

    private static byte[] CreateLibraryPackageWithLibrary(
        string packageId,
        string version,
        string assemblyName,
        string payload)
    {
        using var memory = new MemoryStream();
        using (var archive = new ZipArchive(memory, ZipArchiveMode.Create, leaveOpen: true))
        {
            WriteTextEntry(
                archive,
                $"{packageId}.nuspec",
                $"<package><metadata><id>{packageId}</id><version>{version}</version></metadata></package>");
            WriteTextEntry(archive, $"lib/net10.0/{assemblyName}", payload);
        }
        return memory.ToArray();
    }

    private static void WriteTextEntry(ZipArchive archive, string name, string value)
    {
        var entry = archive.CreateEntry(name);
        using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
        writer.Write(value);
    }

    private static void CreateReleaseZip(string path, string packageId, string payload)
    {
        using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
        var packageEntry = archive.CreateEntry($"net10.0\\{packageId}.dll");
        using (var writer = new StreamWriter(packageEntry.Open(), new UTF8Encoding(false)))
            writer.Write(payload);
        var dependency = archive.CreateEntry("net10.0\\Dependency.dll");
        using var dependencyWriter = new StreamWriter(dependency.Open(), new UTF8Encoding(false));
        dependencyWriter.Write("preserve dependency");
    }

    private static void CreateReleaseZipWithEntry(string path, string entryName, string payload)
    {
        using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
        WriteTextEntry(archive, entryName, payload);
    }

    private static string ReadText(ZipArchiveEntry entry)
    {
        using var reader = new StreamReader(entry.Open(), Encoding.UTF8);
        return reader.ReadToEnd();
    }

    private sealed class NuGetRecoveryHandler : HttpMessageHandler
    {
        private readonly byte[]? _packageBytes;
        private readonly IReadOnlyDictionary<string, byte[]>? _packageBytesById;
        private int _packageNotFoundResponses;
        internal Func<string, HttpResponseMessage?>? BeforePackage { get; init; }

        internal NuGetRecoveryHandler(byte[] packageBytes, int packageNotFoundResponses = 0)
        {
            _packageBytes = packageBytes;
            _packageNotFoundResponses = packageNotFoundResponses;
        }

        internal NuGetRecoveryHandler(IReadOnlyDictionary<string, byte[]> packageBytesById)
        {
            _packageBytesById = packageBytesById;
        }

        internal List<string> RequestUris { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var uri = request.RequestUri?.AbsoluteUri ?? string.Empty;
            lock (RequestUris) RequestUris.Add(uri);
            if (uri.EndsWith("/v3/index.json", StringComparison.Ordinal))
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        "{\"resources\":[{\"@id\":\"https://packages.example/v3-flatcontainer/\",\"@type\":\"PackageBaseAddress/3.0.0\"}]}",
                        Encoding.UTF8,
                        "application/json")
                });
            }

            if (BeforePackage?.Invoke(uri) is { } response) return Task.FromResult(response);
            if (Interlocked.Decrement(ref _packageNotFoundResponses) >= 0)
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound)
                {
                    Content = new StringContent("not indexed")
                });
            }

            var responseBytes = _packageBytes ?? _packageBytesById!
                .Single(item => uri.Contains(
                    $"/{item.Key.ToLowerInvariant()}/",
                    StringComparison.OrdinalIgnoreCase))
                .Value;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(responseBytes)
            });
        }
    }

    private sealed class NeverCompletingPackageHandler : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            if (request.RequestUri?.AbsoluteUri.EndsWith("/v3/index.json", StringComparison.Ordinal) == true)
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        "{\"resources\":[{\"@id\":\"https://packages.example/v3-flatcontainer/\",\"@type\":\"PackageBaseAddress/3.0.0\"}]}",
                        Encoding.UTF8,
                        "application/json")
                };
            }

            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            throw new InvalidOperationException("The canceled recovery request unexpectedly continued.");
        }
    }

    private sealed class NeverCompletingIndexHandler : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            throw new InvalidOperationException("The canceled service-index request unexpectedly continued.");
        }
    }
}
