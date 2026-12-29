using System.IO.Compression;

namespace PowerForge.Tests;

public sealed partial class PowerForgeReleaseServiceTests
{
    [Fact]
    public void StandaloneToolDraftRejectsMissingCredentialsBeforeBuild()
    {
        var root = CreateSandbox();
        try
        {
            bool ran = false;
            var service = new PowerForgeReleaseService(new NullLogger(),
                executePackages: (_, _, _) => throw new InvalidOperationException("unexpected packages"),
                publishGitHubRelease: _ => throw new InvalidOperationException("unexpected publication"),
                planTools: (_, _, _) => new PowerForgeToolReleasePlan(),
                runTools: _ => { ran = true; throw new InvalidOperationException("unexpected build"); });
            var spec = new PowerForgeReleaseSpec
            {
                Tools = new PowerForgeToolReleaseSpec
                {
                    Targets = [new PowerForgeToolReleaseTarget { Name = "Application", ProjectPath = "Application.csproj" }]
                },
                GitHub = new PowerForgeReleaseGitHubOptions
                {
                    Owner = "org", Repository = "repo", IsDraft = true,
                    VersionSource = PowerForgeReleaseVersionSource.Assets
                }
            };
            var error = Assert.Throws<InvalidOperationException>(() => service.Execute(spec, new PowerForgeReleaseRequest
            {
                ConfigPath = Path.Combine(root, "release.json"), ToolsOnly = true, PublishToolGitHub = true
            }));
            Assert.Contains("GitHub token", error.Message);
            Assert.False(ran);
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public void StandaloneStudioDraftKeepsEvidenceButNotBuildRecords()
    {
        var root = CreateSandbox();
        try
        {
            string FileAt(string name)
            {
                string path = Path.Combine(root, name);
                File.WriteAllText(path, name);
                return path;
            }
            var entries = new[] { "win-x64", "win-arm64" }.SelectMany(rid =>
                new[] { ".msi", ".zip", ".zip.release-inventory.json", ".zip.release-inventory.p7s" }
                    .Select(ext => new PowerForgeReleaseAssetEntry
                    {
                        Path = FileAt(rid + ext), Version = "0.1.9769", IsFinalPackageOutput = true,
                        Source = "DotNetPublish", Category = ext == ".msi" ? PowerForgeReleaseAssetCategory.Installer :
                            ext == ".zip" ? PowerForgeReleaseAssetCategory.Tool : PowerForgeReleaseAssetCategory.Metadata
                    })).Append(new PowerForgeReleaseAssetEntry
                    { Path = FileAt("configuration.json"), Category = PowerForgeReleaseAssetCategory.Metadata }).ToArray();
            var built = new PowerForgeReleaseResult
            {
                ReleaseAssetEntries = entries, ReleaseAssets = entries.Select(e => e.Path).ToArray(),
                ReleaseManifestPath = FileAt("windows-release-manifest.json"),
                ReleaseChecksumsPath = FileAt("windows-SHA256SUMS.txt")
            };
            var calls = new List<GitHubReleasePublishRequest>();
            var publisher = new ReleaseGitHubPublisher(new NullLogger(), (call, _) =>
            {
                calls.Add(call);
                return new GitHubReleasePublishResult { Succeeded = true };
            }, null, null, (_, _, _, _) => throw new InvalidOperationException(), (_, _, _, _, _, _) => true);
            var spec = new PowerForgeReleaseSpec
            {
                Tools = new PowerForgeToolReleaseSpec(),
                GitHub = new PowerForgeReleaseGitHubOptions
                {
                    Owner = "EvotecIT", Repository = "OfficeIMO", Token = "fixture",
                    IsDraft = true, VersionSource = PowerForgeReleaseVersionSource.Assets,
                    Commitish = new string('a', 40), TagTemplate = "Studio-v{Version}",
                    ReleaseNameTemplate = "OfficeIMO Studio {Version}", ReuseExistingRelease = false
                }
            };
            var request = new PowerForgeReleaseRequest { ToolsOnly = true, PublishToolGitHub = true };
            var result = publisher.PublishUnifiedGitHubRelease(spec, root, built, null, request);
            Assert.True(result.Success, result.ErrorMessage);
            var call = Assert.Single(calls);
            Assert.True(call.IsDraft);
            Assert.False(call.ReuseExistingReleaseOnConflict);
            Assert.False(call.ReplaceExistingAssets);
            Assert.Equal(spec.GitHub.Commitish, call.ExpectedTagCommitSha);
            Assert.Equal("Studio-v0.1.9769", call.TagName);
            Assert.Equal("OfficeIMO Studio 0.1.9769", call.ReleaseName);
            Assert.Equal(10, call.AssetFilePaths.Count);
            Assert.DoesNotContain(entries.Last().Path, call.AssetFilePaths);
            File.Delete(entries[3].Path);
            Assert.False(publisher.PublishUnifiedGitHubRelease(spec, root, built, null, request).Success);
            foreach (var entry in entries) entry.IsFinalPackageOutput = false;
            var empty = publisher.PublishUnifiedGitHubRelease(spec, root, built, null, request);
            Assert.False(empty.Success);
            Assert.Equal("0.1.9769", empty.Version);
            Assert.Contains("No final tool outputs", empty.ErrorMessage);
            Assert.Single(calls);
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public void UnifiedGitHubRelease_ModuleVersionSourceUsesResolvedManifestVersion()
    {
        var root = CreateSandbox();
        try
        {
            var manifestPath = Path.Combine(root, "Company.Tools.psd1");
            File.WriteAllText(manifestPath, """
@{
    ModuleVersion = '3.0.74'
    PrivateData = @{
        PSData = @{
            Prerelease = 'preview1'
        }
    }
}
""");
            var plan = new PowerForgeModuleReleasePlanSummary
            {
                ManifestPath = manifestPath,
                ModuleVersion = "3.0.X"
            };
            var result = new PowerForgeReleaseResult
            {
                ModulePlan = plan,
                ReleaseAssetEntries = new[]
                {
                    new PowerForgeReleaseAssetEntry { Version = "1.0.7" }
                }
            };

            PowerForgeReleaseService.UpdateResolvedModuleVersion(plan);
            var version = ReleaseGitHubPublisher.ResolveUnifiedReleaseVersion(
                new PowerForgeReleaseGitHubOptions { VersionSource = PowerForgeReleaseVersionSource.Module },
                result,
                sharedReleaseVersion: null);

            Assert.Equal("3.0.74", plan.ModuleVersion);
            Assert.Equal("preview1", plan.PreReleaseTag);
            Assert.Equal("3.0.74-preview1", version);

            var explicitPlan = new PowerForgeModuleReleasePlanSummary
            {
                ManifestPath = manifestPath,
                ModuleVersion = "4.0.0"
            };
            PowerForgeReleaseService.UpdateResolvedModuleVersion(explicitPlan);
            Assert.Equal("4.0.0", explicitPlan.ModuleVersion);
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public void UnifiedGitHubRelease_ExpandsJsonScaffoldModuleArtifactTokensAfterVersionResolution()
    {
        var paths = PowerForgeReleaseService.ExpandModuleArtifactPaths(
            new[] { Path.Combine("CustomModule", "Output", "<TagModuleVersionWithPreRelease>") },
            "Sample",
            "1.2.3",
            "preview1");

        Assert.Equal(
            Path.Combine("CustomModule", "Output", "v1.2.3-preview1"),
            Assert.Single(paths));
    }

    [Fact]
    public void UnifiedGitHubRelease_ModuleVersionSourcePrefersBuiltArchiveManifest()
    {
        var root = CreateSandbox();
        try
        {
            var sourceManifestPath = Path.Combine(root, "Company.Tools.psd1");
            File.WriteAllText(sourceManifestPath, "@{ ModuleVersion = '3.0.73' }");
            var packedPath = Path.Combine(root, "Company.Tools.3.0.74.zip");
            using (var archive = ZipFile.Open(packedPath, ZipArchiveMode.Create))
            {
                var entry = archive.CreateEntry("Company.Tools/Company.Tools.psd1");
                using var writer = new StreamWriter(entry.Open());
                writer.Write("""
@{
    ModuleVersion = '3.0.74'
    PrivateData = @{
        PSData = @{
            Prerelease = 'preview1'
        }
    }
}
""");
            }

            var plan = new PowerForgeModuleReleasePlanSummary
            {
                ManifestPath = sourceManifestPath,
                ModuleVersion = "3.0.X"
            };
            var result = new PowerForgeReleaseResult { ModulePlan = plan };

            PowerForgeReleaseService.UpdateResolvedModuleVersion(plan, new[] { packedPath });
            var version = ReleaseGitHubPublisher.ResolveUnifiedReleaseVersion(
                new PowerForgeReleaseGitHubOptions { VersionSource = PowerForgeReleaseVersionSource.Module },
                result,
                sharedReleaseVersion: null);

            Assert.Equal("3.0.74", plan.ModuleVersion);
            Assert.Equal("preview1", plan.PreReleaseTag);
            Assert.Equal("3.0.74-preview1", version);
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public void UnifiedGitHubRelease_ModuleVersionSourceResolvesTokenizedBuiltDirectory()
    {
        var root = CreateSandbox();
        try
        {
            var sourceManifestPath = Path.Combine(root, "Company.Tools.psd1");
            File.WriteAllText(sourceManifestPath, "@{ ModuleVersion = '3.0.73' }");
            var staleDirectory = Directory.CreateDirectory(
                Path.Combine(root, "Artifacts", "Unpacked", "v3.0.73")).FullName;
            var staleManifest = Path.Combine(staleDirectory, "Company.Tools.psd1");
            File.WriteAllText(staleManifest, "@{ ModuleVersion = '3.0.73' }");
            File.SetLastWriteTimeUtc(staleManifest, DateTime.UtcNow.AddDays(-1));
            var builtDirectory = Directory.CreateDirectory(
                Path.Combine(root, "Artifacts", "Unpacked", "v3.0.74")).FullName;
            var builtManifest = Path.Combine(builtDirectory, "Company.Tools.psd1");
            File.WriteAllText(builtManifest, "@{ ModuleVersion = '3.0.74' }");
            File.SetLastWriteTimeUtc(builtManifest, DateTime.UtcNow);

            var plan = new PowerForgeModuleReleasePlanSummary
            {
                ModuleName = "Company.Tools",
                ManifestPath = sourceManifestPath,
                ModuleVersion = "3.0.X"
            };

            PowerForgeReleaseService.UpdateResolvedModuleVersion(
                plan,
                new[]
                {
                    Path.Combine(root, "Artifacts", "Unpacked", "<TagModuleVersionWithPreRelease>")
                });

            Assert.Equal("3.0.74", plan.ModuleVersion);
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public void UnifiedGitHubRelease_ModuleVersionSourceUsesProducedPackagePrerelease()
    {
        var root = CreateSandbox();
        try
        {
            var sourceManifestPath = Path.Combine(root, "Sample.psd1");
            File.WriteAllText(
                sourceManifestPath,
                "@{ ModuleVersion = '1.2.X'; PrivateData = @{ PSData = @{ Prerelease = 'stale' } } }");
            var packagePath = Path.Combine(root, "Sample.1.2.3-preview1.nupkg");
            using (var archive = ZipFile.Open(packagePath, ZipArchiveMode.Create))
            {
                var entry = archive.CreateEntry("Sample.nuspec");
                using var writer = new StreamWriter(entry.Open());
                writer.Write(
                    "<package><metadata><id>Sample</id><version>1.2.3-preview1</version></metadata></package>");
            }

            var plan = new PowerForgeModuleReleasePlanSummary
            {
                ManifestPath = sourceManifestPath,
                ModuleVersion = "1.2.X",
                IncludesPackages = true
            };

            PowerForgeReleaseService.UpdateResolvedModuleVersion(plan, new[] { packagePath });

            Assert.Equal("1.2.3", plan.ModuleVersion);
            Assert.Equal("preview1", plan.PreReleaseTag);
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public void UnifiedGitHubRelease_AcceptsXInsidePrereleaseLabel()
    {
        var result = new PowerForgeReleaseResult
        {
            ReleaseAssetEntries = new[]
            {
                new PowerForgeReleaseAssetEntry { Version = "1.2.3-next.1" }
            }
        };

        var version = ReleaseGitHubPublisher.ResolveUnifiedReleaseVersion(
            new PowerForgeReleaseGitHubOptions { VersionSource = PowerForgeReleaseVersionSource.Assets },
            result,
            sharedReleaseVersion: null);

        Assert.Equal("1.2.3-next.1", version);
    }

    [Fact]
    public void UnifiedGitHubRelease_ExpandsTopLevelModuleArchiveDirectoryToFiles()
    {
        var root = CreateSandbox();
        try
        {
            var packedPath = Path.Combine(root, "Company.Tools.3.0.74.zip");
            File.WriteAllText(packedPath, "zip");
            var unpackedPath = Path.Combine(root, "3.0.74", "Company.Tools.psd1");
            Directory.CreateDirectory(Path.GetDirectoryName(unpackedPath)!);
            File.WriteAllText(unpackedPath, "manifest");

            var entries = PowerForgeReleaseManifestWriter.CreateModuleAssetEntries(root).ToArray();

            var entry = Assert.Single(entries);
            Assert.Equal(packedPath, entry.Path);
            Assert.Equal(PowerForgeReleaseAssetCategory.Module, entry.Category);
            Assert.Equal("Module", entry.Source);
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public void UnifiedGitHubRelease_FiltersModuleArchiveDirectoryToResolvedBuildVersion()
    {
        var root = CreateSandbox();
        try
        {
            var manifestPath = Path.Combine(root, "Company.Tools.psd1");
            File.WriteAllText(manifestPath, "@{ ModuleVersion = '3.0.74' }");
            var stalePath = Path.Combine(root, "Company.Tools.v3.0.73.zip");
            var currentPath = Path.Combine(root, "Company.Tools.v3.0.74.zip");
            var currentFullPath = Path.Combine(root, "Company.Tools.v3.0.74-FullPackage.zip");

            CreateModuleArchive(stalePath, "3.0.73");
            CreateModuleArchive(currentPath, "3.0.74");
            CreateModuleArchive(currentFullPath, "3.0.74");

            var plan = new PowerForgeModuleReleasePlanSummary
            {
                ManifestPath = manifestPath,
                ModuleVersion = "3.0.74"
            };
            var entries = PowerForgeReleaseManifestWriter.CreateModuleAssetEntries(root, plan).ToArray();

            Assert.Equal(
                new[] { currentFullPath, currentPath }.OrderBy(static path => path, StringComparer.OrdinalIgnoreCase),
                entries.Select(static entry => entry.Path));
            Assert.DoesNotContain(entries, entry => string.Equals(entry.Path, stalePath, StringComparison.OrdinalIgnoreCase));

            void CreateModuleArchive(string archivePath, string version)
            {
                using var archive = ZipFile.Open(archivePath, ZipArchiveMode.Create);
                var entry = archive.CreateEntry("Company.Tools/Company.Tools.psd1");
                using var writer = new StreamWriter(entry.Open());
                writer.Write($"@{{ ModuleVersion = '{version}' }}");
            }
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Theory]
    [InlineData("net8.0", "net10.0")]
    [InlineData("auto", "net10.0")]
    public void ModuleReleasePlan_ConsumerFrameworkOverride_ImportsTheNet10Host(string moduleFramework, string hostFramework)
    {
        var root = CreateSandbox();
        try
        {
            var configPath = Path.Combine(root, "release.json");
            var scriptPath = Path.Combine(root, "Build-Module.ps1");
            var manifestPath = Path.Combine(root, "Company.Tools.psd1");
            var hostPath = Path.Combine(root, "bin", "Release", hostFramework, "PSPublishModule.dll");
            Directory.CreateDirectory(Path.GetDirectoryName(hostPath)!);
            File.WriteAllText(configPath, "{}");
            File.WriteAllText(scriptPath, "param([switch] $PowerForgeReleaseStage)");
            File.WriteAllText(manifestPath, "@{ ModuleVersion = '1.0.0' }");
            File.WriteAllText(hostPath, string.Empty);

            var result = new PowerForgeReleaseService(new NullLogger()).Execute(
                new PowerForgeReleaseSpec
                {
                    Module = new PowerForgeModuleReleaseOptions
                    {
                        RepositoryRoot = root,
                        ScriptPath = scriptPath,
                        ManifestPath = manifestPath
                    }
                },
                new PowerForgeReleaseRequest
                {
                    ConfigPath = configPath,
                    ModuleOnly = true,
                    PlanOnly = true,
                    ModuleHostPath = Path.Combine(root, "bin", "{Configuration}", "{Framework}", "PSPublishModule.dll"),
                    ModuleFramework = moduleFramework,
                    ModuleSkipInstall = true
                });

            Assert.True(result.Success, result.ErrorMessage);
            Assert.Equal(hostPath, result.ModulePlan!.ModulePath);
            Assert.Equal(moduleFramework, result.ModulePlan.Framework);
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ModuleReleaseStage_TracksUnifiedGitHubPublishing(bool publishUnifiedGitHub)
    {
        var root = CreateSandbox();
        try
        {
            var configPath = Path.Combine(root, "release.json");
            var scriptPath = Path.Combine(root, "Build-Module.ps1");
            var manifestPath = Path.Combine(root, "Company.Tools.psd1");
            var moduleHostPath = Path.Combine(root, "PSPublishModule.psd1");
            File.WriteAllText(configPath, "{}");
            File.WriteAllText(scriptPath, "param([switch] $PowerForgeReleaseStage)");
            File.WriteAllText(manifestPath, "@{ ModuleVersion = '1.0.0' }");
            File.WriteAllText(moduleHostPath, "@{ ModuleVersion = '1.0.0' }");

            var result = new PowerForgeReleaseService(new NullLogger()).Execute(
                new PowerForgeReleaseSpec
                {
                    Module = new PowerForgeModuleReleaseOptions
                    {
                        RepositoryRoot = root,
                        ScriptPath = scriptPath,
                        ManifestPath = manifestPath
                    },
                    GitHub = publishUnifiedGitHub
                        ? new PowerForgeReleaseGitHubOptions { Publish = true }
                        : null
                },
                new PowerForgeReleaseRequest
                {
                    ConfigPath = configPath,
                    ModuleOnly = true,
                    PlanOnly = true,
                    ModuleHostPath = moduleHostPath,
                    ModuleSkipInstall = true,
                    ModuleRunMode = publishUnifiedGitHub
                        ? ConfigurationGateMode.Publish
                        : ConfigurationGateMode.Build
                });

            Assert.True(result.Success);
            Assert.NotNull(result.ModulePlan);
            Assert.True(result.ModulePlan!.PowerForgeReleaseStage);
            Assert.Equal(moduleHostPath, result.ModulePlan.ModulePath);
            Assert.True(result.ModulePlan.SkipInstall);
            Assert.Equal(publishUnifiedGitHub, result.ModulePlan.UnifiedGitHubRelease);
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public void ModuleReleaseStage_OmittedRunModeDefaultsToBuildAndSuppressesUnifiedGitHubPublishing()
    {
        var root = CreateSandbox();
        try
        {
            var configPath = Path.Combine(root, "release.json");
            var scriptPath = Path.Combine(root, "Build-Module.ps1");
            File.WriteAllText(configPath, "{}");
            File.WriteAllText(scriptPath, "param([switch] $PowerForgeReleaseStage)");

            var result = new PowerForgeReleaseService(new NullLogger()).Execute(
                new PowerForgeReleaseSpec
                {
                    Module = new PowerForgeModuleReleaseOptions
                    {
                        RepositoryRoot = root,
                        ScriptPath = scriptPath
                    },
                    GitHub = new PowerForgeReleaseGitHubOptions { Publish = true }
                },
                new PowerForgeReleaseRequest
                {
                    ConfigPath = configPath,
                    ModuleOnly = true,
                    PlanOnly = true
                });

            Assert.True(result.Success);
            Assert.NotNull(result.ModulePlan);
            Assert.Equal(ConfigurationGateMode.Build, result.ModulePlan!.RunMode);
            Assert.False(result.ModulePlan.UnifiedGitHubRelease);
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Theory]
    [InlineData(ConfigurationGateMode.Manifest, false)]
    [InlineData(ConfigurationGateMode.Documentation, false)]
    [InlineData(ConfigurationGateMode.Build, false)]
    [InlineData(ConfigurationGateMode.Publish, true)]
    public void ModuleReleaseStage_PreservesLegacyHostFallbackAndOnlyPublishesUnifiedGitHubAtPublishGate(
        ConfigurationGateMode runMode,
        bool expectedUnifiedGitHub)
    {
        var root = CreateSandbox();
        try
        {
            var configPath = Path.Combine(root, "release.json");
            var scriptPath = Path.Combine(root, "Build-Module.ps1");
            File.WriteAllText(configPath, "{}");
            File.WriteAllText(scriptPath, "param([switch] $PowerForgeReleaseStage)");

            var result = new PowerForgeReleaseService(new NullLogger()).Execute(
                new PowerForgeReleaseSpec
                {
                    Module = new PowerForgeModuleReleaseOptions
                    {
                        RepositoryRoot = root,
                        ScriptPath = scriptPath
                    },
                    GitHub = new PowerForgeReleaseGitHubOptions { Publish = true }
                },
                new PowerForgeReleaseRequest
                {
                    ConfigPath = configPath,
                    ModuleOnly = true,
                    PlanOnly = true,
                    ModuleRunMode = runMode
                });

            Assert.True(result.Success);
            Assert.NotNull(result.ModulePlan);
            Assert.Null(result.ModulePlan!.Framework);
            Assert.Equal(expectedUnifiedGitHub, result.ModulePlan.UnifiedGitHubRelease);
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Theory]
    [InlineData("no validation")]
    [InlineData("valid restored asset")]
    [InlineData("invalid restored asset")]
    [InlineData("unrelated asset changed")]
    public void FullUnifiedGitHubRelease_PublishesAllZippedToolFamiliesToOneRelease(string validationMode)
    {
        var root = CreateSandbox();
        try
        {
            var powerForgeZip = Path.Combine(root, "PowerForge-1.0.7-osx-arm64.zip");
            var powerForgeWebZip = Path.Combine(root, "PowerForgeWeb-1.0.7-osx-arm64.zip");
            var powerForgeExecutable = Path.Combine(root, "PowerForge");
            var powerForgeWebExecutable = Path.Combine(root, "PowerForgeWeb");
            var recoveredPackageZip = Path.Combine(root, "PowerForge.1.0.7.zip");
            var validationPath = Path.Combine(root, "verify.ps1");
            File.WriteAllText(validationPath, "exit 0");
            var validate = validationMode != "no validation";
            var rejectRestoredAsset = validationMode == "invalid restored asset";
            var mutateUnrelatedAsset = validationMode == "unrelated asset changed";
            File.WriteAllText(powerForgeZip, "zip");
            File.WriteAllText(powerForgeWebZip, "zip");
            File.WriteAllText(powerForgeExecutable, "exe");
            File.WriteAllText(powerForgeWebExecutable, "exe");

            var publishCalls = new List<GitHubReleasePublishRequest>();
            var publishedNuGetRecoveryCalls = 0;
            var validatedPayloads = new List<string>();
            var service = new PowerForgeReleaseService(
                new NullLogger(),
                executePackages: (_, _, _) => throw new InvalidOperationException("Packages should not run."),
                planTools: (_, _, _) => new PowerForgeToolReleasePlan(),
                loadDotNetToolsSpec: (_, _) => throw new InvalidOperationException("No .NET publish configuration."),
                planDotNetTools: (_, _, _, _) => throw new InvalidOperationException("No .NET publish plan."),
                runDotNetTools: _ => throw new InvalidOperationException("No .NET publish build."),
                runTools: _ => new PowerForgeToolReleaseResult
                {
                    Success = true,
                    Artefacts = new[]
                    {
                        new PowerForgeToolReleaseArtifactResult
                        {
                            Target = "PowerForge",
                            Version = "1.0.7",
                            ExecutablePath = powerForgeExecutable,
                            ZipPath = powerForgeZip
                        },
                        new PowerForgeToolReleaseArtifactResult
                        {
                            Target = "PowerForgeWeb",
                            Version = "1.0.7",
                            ExecutablePath = powerForgeWebExecutable,
                            ZipPath = powerForgeWebZip
                        }
                    }
                },
                publishGitHubRelease: request =>
                {
                    publishCalls.Add(request);
                    return new GitHubReleasePublishResult
                    {
                        Succeeded = true,
                        ReusedExistingRelease = true,
                        HtmlUrl = "https://github.com/EvotecIT/PSPublishModule/releases/tag/v1.0.7"
                    };
                },
                restorePublishedNuGetAssets: (_, version, paths, _) =>
                {
                    publishedNuGetRecoveryCalls++;
                    Assert.Equal("1.0.7", version);
                    Assert.Equal(
                        new[] { Path.GetFileName(powerForgeZip), Path.GetFileName(powerForgeWebZip) }.Order(),
                        paths.Select(Path.GetFileName).Order());
                    if (!validate)
                        return ["PowerForge.1.0.7.nupkg", recoveredPackageZip];

                    var restoredZip = paths.Single(path => Path.GetFileName(path) == Path.GetFileName(powerForgeZip));
                    File.WriteAllText(restoredZip, "restored zip");
                    if (mutateUnrelatedAsset)
                        File.WriteAllText(paths.Single(path => Path.GetFileName(path) == Path.GetFileName(powerForgeWebZip)), "unrelated change");
                    return ["PowerForge.1.0.7.nupkg", restoredZip];
                },
                runReleaseValidation: (_, context, _, _) =>
                {
                    var stagedZip = context.StagedAssets.Single(path => Path.GetFileName(path) == Path.GetFileName(powerForgeZip));
                    var payload = File.ReadAllText(stagedZip);
                    validatedPayloads.Add(payload);
                    var success = !rejectRestoredAsset || payload == "zip";
                    return new() { Succeeded = success, ExitCode = success ? 0 : 1, StdErr = success ? "" : "Restored asset rejected" };
                });

            var result = service.Execute(
                new PowerForgeReleaseSpec
                {
                    Tools = new PowerForgeToolReleaseSpec
                    {
                        GitHub = new PowerForgeToolReleaseGitHubOptions { Publish = false }
                    },
                    Validation = validate ? new() { AfterStaging = [new() { FilePath = validationPath, PublishOnly = true }] } : null,
                    GitHub = new PowerForgeReleaseGitHubOptions
                    {
                        Publish = true,
                        VersionSource = PowerForgeReleaseVersionSource.Assets,
                        Owner = "EvotecIT",
                        Repository = "PSPublishModule",
                        TokenEnvName = "PATH",
                        Commitish = "0123456789abcdef0123456789abcdef01234567",
                        ReuseExistingRelease = true,
                        RequireExpectedExistingRelease = true,
                        ExpectedExistingReleaseId = 42,
                        RequirePublishedStableRelease = true,
                        ReplaceExistingAssets = true,
                        RequirePublishedNuGetAssets = true,
                        RequirePublishedModuleAssets = true,
                        PublishedModuleSource = "https://www.powershellgallery.com/api/v2"
                    }
                },
                new PowerForgeReleaseRequest
                {
                    ConfigPath = Path.Combine(root, "release.json"),
                    StageRoot = validate ? Path.Combine(root, "stage") : null
                });

            Assert.Equal(1, publishedNuGetRecoveryCalls);
            if (mutateUnrelatedAsset)
            {
                Assert.False(result.Success);
                Assert.Contains("changed a release input", result.ErrorMessage);
                Assert.Equal("zip", Assert.Single(validatedPayloads));
                Assert.Empty(publishCalls);
                return;
            }
            Assert.Equal(validate ? new[] { "zip", "restored zip" } : Array.Empty<string>(), validatedPayloads);
            if (rejectRestoredAsset)
            {
                Assert.False(result.Success);
                Assert.Contains("Restored asset rejected", result.ErrorMessage);
                Assert.Empty(publishCalls);
                return;
            }
            Assert.True(result.Success, result.ErrorMessage);
            Assert.Equal(
                "PowerForge.1.0.7.nupkg",
                Assert.Single(result.UnifiedGitHubRelease!.RecoveredPublishedNuGetAssets));
            Assert.Equal(
                Path.GetFileName(validate ? powerForgeZip : recoveredPackageZip),
                Path.GetFileName(Assert.Single(result.UnifiedGitHubRelease.RecoveredPublishedPackageReleaseZips)));
            Assert.Empty(result.ToolGitHubReleases);
            var publish = Assert.Single(publishCalls);
            Assert.Equal("v1.0.7", publish.TagName);
            Assert.Equal("0123456789abcdef0123456789abcdef01234567", publish.Commitish);
            Assert.Equal("0123456789abcdef0123456789abcdef01234567", publish.ExpectedTagCommitSha);
            Assert.True(publish.ReuseExistingReleaseOnConflict);
            Assert.True(publish.RequireExpectedExistingRelease);
            Assert.Equal(42, publish.ExpectedExistingReleaseId);
            Assert.True(publish.RequirePublishedStableRelease);
            Assert.True(publish.ReplaceExistingAssets);
            Assert.Equal(
                new[] { Path.GetFileName(powerForgeZip), Path.GetFileName(powerForgeWebZip) }.Order(),
                publish.AssetFilePaths.Where(path => path.EndsWith(".zip", StringComparison.Ordinal)).Select(Path.GetFileName).Order());
            Assert.DoesNotContain(powerForgeExecutable, publish.AssetFilePaths);
            Assert.DoesNotContain(powerForgeWebExecutable, publish.AssetFilePaths);
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public void PublishBuiltReleaseOutputs_PropagatesCancellationFromPublishedAssetRecovery()
    {
        var root = CreateSandbox();
        try
        {
            var packagePath = Path.Combine(root, "PowerForge.1.0.7.nupkg");
            File.WriteAllText(packagePath, "rebuilt package");
            using var cancellation = new CancellationTokenSource();
            var service = new PowerForgeReleaseService(
                new NullLogger(),
                executePackages: (_, _, _) => throw new InvalidOperationException("Packages must not run."),
                planTools: (_, _, _) => throw new InvalidOperationException("Tools must not plan."),
                runTools: _ => throw new InvalidOperationException("Tools must not run."),
                publishGitHubRelease: _ => throw new InvalidOperationException("GitHub must not run after cancellation."),
                restorePublishedNuGetAssets: (_, _, _, cancellationToken) =>
                {
                    cancellation.Cancel();
                    cancellationToken.ThrowIfCancellationRequested();
                    return Array.Empty<string>();
                });
            var built = new PowerForgeReleaseResult
            {
                Success = true,
                ReleaseAssets = [packagePath],
                ReleaseAssetEntries =
                [
                    new PowerForgeReleaseAssetEntry
                    {
                        Path = packagePath,
                        Version = "1.0.7",
                        Category = PowerForgeReleaseAssetCategory.Package
                    }
                ]
            };

            Assert.Throws<OperationCanceledException>(() => service.PublishBuiltReleaseOutputs(
                new PowerForgeReleaseSpec
                {
                    Packages = new ProjectBuildConfiguration
                    {
                        PublishSource = "https://packages.example/v3/index.json"
                    },
                    GitHub = new PowerForgeReleaseGitHubOptions
                    {
                        Publish = true,
                        VersionSource = PowerForgeReleaseVersionSource.Assets,
                        Owner = "EvotecIT",
                        Repository = "PSPublishModule",
                        TokenEnvName = "PATH",
                        Commitish = "0123456789abcdef0123456789abcdef01234567",
                        ReuseExistingRelease = true,
                        RequireExpectedExistingRelease = true,
                        ExpectedExistingReleaseId = 42,
                        RequirePublishedStableRelease = true,
                        ReplaceExistingAssets = true,
                        RequirePublishedNuGetAssets = true,
                        RequirePublishedModuleAssets = true,
                        PublishedModuleSource = "https://www.powershellgallery.com/api/v2"
                    }
                },
                new PowerForgeReleaseRequest
                {
                    ConfigPath = Path.Combine(root, "release.json"),
                    CancellationToken = cancellation.Token
                },
                built));
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public void PublishBuiltReleaseOutputs_UsesCapturedArtifactsWithoutRebuilding()
    {
        var root = CreateSandbox();
        try
        {
            var zipPath = Path.Combine(root, "PowerForge-1.0.7-win-x64.zip");
            var manifestPath = Path.Combine(root, "release-manifest.json");
            var checksumsPath = Path.Combine(root, "SHA256SUMS.txt");
            File.WriteAllText(zipPath, "zip");
            File.WriteAllText(manifestPath, "approved manifest");
            File.WriteAllText(checksumsPath, "approved checksums");
            var publishCalls = new List<GitHubReleasePublishRequest>();
            var service = new PowerForgeReleaseService(
                new NullLogger(),
                executePackages: (_, _, _) => throw new InvalidOperationException("Packages must not rebuild during staged publishing."),
                planTools: (_, _, _) => throw new InvalidOperationException("Tools must not replan during staged publishing."),
                runTools: _ => throw new InvalidOperationException("Tools must not rebuild during staged publishing."),
                publishGitHubRelease: request =>
                {
                    publishCalls.Add(request);
                    return new GitHubReleasePublishResult {
                        Succeeded = true,
                        HtmlUrl = "https://github.com/EvotecIT/PSPublishModule/releases/tag/v1.0.7"
                    };
                });
            var spec = new PowerForgeReleaseSpec {
                GitHub = new PowerForgeReleaseGitHubOptions {
                    Publish = true,
                    VersionSource = PowerForgeReleaseVersionSource.Assets,
                    Owner = "EvotecIT",
                    Repository = "PSPublishModule",
                    TokenEnvName = "PATH"
                }
            };
            var built = new PowerForgeReleaseResult {
                Success = true,
                ReleaseAssets = [zipPath],
                ReleaseManifestPath = manifestPath,
                ReleaseChecksumsPath = checksumsPath,
                ReleaseAssetEntries = [
                    new PowerForgeReleaseAssetEntry {
                        Path = zipPath,
                        Version = "1.0.7",
                        Category = PowerForgeReleaseAssetCategory.Portable
                    }
                ]
            };

            var result = service.PublishBuiltReleaseOutputs(
                spec,
                new PowerForgeReleaseRequest {
                    ConfigPath = Path.Combine(root, "release.json")
                },
                built);

            Assert.True(result.Success);
            Assert.NotNull(result.UnifiedGitHubRelease);
            Assert.Equal(
                new[] { zipPath, manifestPath, checksumsPath }.OrderBy(static path => path),
                Assert.Single(publishCalls).AssetFilePaths.OrderBy(static path => path));
            Assert.False(Assert.Single(publishCalls).ReuseExistingReleaseOnConflict);
            Assert.False(Assert.Single(publishCalls).ReplaceExistingAssets);
            Assert.Equal("approved manifest", File.ReadAllText(manifestPath));
            Assert.Equal("approved checksums", File.ReadAllText(checksumsPath));
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public void PublishBuiltReleaseOutputs_ForwardsCancellationIntoUnifiedGitHubUpload()
    {
        var root = CreateSandbox();
        try
        {
            var zipPath = Path.Combine(root, "PowerForge-1.0.7-win-x64.zip");
            File.WriteAllText(zipPath, "zip");
            using var cancellation = new CancellationTokenSource();
            var publishInvoked = false;
            var service = new PowerForgeReleaseService(
                new NullLogger(),
                executePackages: (_, _, _) => throw new InvalidOperationException("Packages must not run."),
                planTools: (_, _, _) => throw new InvalidOperationException("Tools must not plan."),
                runTools: _ => throw new InvalidOperationException("Tools must not run."),
                loadDotNetToolsSpec: (_, _) => throw new InvalidOperationException("DotNet tools must not load."),
                planDotNetTools: (_, _, _, _) => throw new InvalidOperationException("DotNet tools must not plan."),
                runDotNetTools: _ => throw new InvalidOperationException("DotNet tools must not run."),
                publishGitHubRelease: _ => throw new InvalidOperationException("The cancellation-aware publisher must be used."),
                publishGitHubReleaseWithCancellation: (_, cancellationToken) =>
                {
                    publishInvoked = true;
                    Assert.Equal(cancellation.Token, cancellationToken);
                    cancellation.Cancel();
                    cancellationToken.ThrowIfCancellationRequested();
                    return new GitHubReleasePublishResult { Succeeded = true };
                });
            var built = new PowerForgeReleaseResult
            {
                Success = true,
                ReleaseAssets = [zipPath],
                ReleaseAssetEntries =
                [
                    new PowerForgeReleaseAssetEntry
                    {
                        Path = zipPath,
                        Version = "1.0.7",
                        Category = PowerForgeReleaseAssetCategory.Portable
                    }
                ]
            };

            Assert.Throws<OperationCanceledException>(() =>
                service.PublishBuiltReleaseOutputs(
                    new PowerForgeReleaseSpec
                    {
                        GitHub = new PowerForgeReleaseGitHubOptions
                        {
                            Publish = true,
                            VersionSource = PowerForgeReleaseVersionSource.Assets,
                            Owner = "EvotecIT",
                            Repository = "PSPublishModule",
                            TokenEnvName = "PATH"
                        }
                    },
                    new PowerForgeReleaseRequest
                    {
                        ConfigPath = Path.Combine(root, "release.json"),
                        CancellationToken = cancellation.Token
                    },
                    built));

            Assert.True(publishInvoked);
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public void PublishBuiltReleaseOutputs_RejectsDuplicateGitHubAssetFileNames()
    {
        var root = CreateSandbox();
        try
        {
            var firstDirectory = Path.Combine(root, "first");
            var secondDirectory = Path.Combine(root, "second");
            Directory.CreateDirectory(firstDirectory);
            Directory.CreateDirectory(secondDirectory);
            var firstAsset = Path.Combine(firstDirectory, "Sample-1.0.7.zip");
            var secondAsset = Path.Combine(secondDirectory, "Sample-1.0.7.zip");
            File.WriteAllText(firstAsset, "first");
            File.WriteAllText(secondAsset, "second");
            var publishCalls = new List<GitHubReleasePublishRequest>();
            var service = new PowerForgeReleaseService(
                new NullLogger(),
                executePackages: (_, _, _) => throw new InvalidOperationException("Packages must not run."),
                planTools: (_, _, _) => throw new InvalidOperationException("Tools must not plan."),
                runTools: _ => throw new InvalidOperationException("Tools must not run."),
                publishGitHubRelease: request =>
                {
                    publishCalls.Add(request);
                    return new GitHubReleasePublishResult { Succeeded = true };
                });
            var built = new PowerForgeReleaseResult
            {
                Success = true,
                ReleaseAssets = [firstAsset, secondAsset],
                ReleaseAssetEntries =
                [
                    new PowerForgeReleaseAssetEntry { Path = firstAsset, Version = "1.0.7" },
                    new PowerForgeReleaseAssetEntry { Path = secondAsset, Version = "1.0.7" }
                ]
            };

            var result = service.PublishBuiltReleaseOutputs(
                new PowerForgeReleaseSpec
                {
                    GitHub = new PowerForgeReleaseGitHubOptions
                    {
                        Publish = true,
                        VersionSource = PowerForgeReleaseVersionSource.Assets,
                        Owner = "EvotecIT",
                        Repository = "Sample",
                        TokenEnvName = "PATH"
                    }
                },
                new PowerForgeReleaseRequest
                {
                    ConfigPath = Path.Combine(root, "release.json")
                },
                built);

            Assert.False(result.Success);
            Assert.Contains("unique file names", result.ErrorMessage, StringComparison.OrdinalIgnoreCase);
            Assert.Contains(firstAsset, result.ErrorMessage, StringComparison.OrdinalIgnoreCase);
            Assert.Contains(secondAsset, result.ErrorMessage, StringComparison.OrdinalIgnoreCase);
            Assert.Empty(publishCalls);
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public void PublishBuiltReleaseOutputs_PreservesDraftReleaseIntentForQualifiedAssets()
    {
        var root = CreateSandbox();
        try
        {
            var asset = Path.Combine(root, "Studio-0.1.9759-win-x64.msi");
            File.WriteAllText(asset, "signed asset fixture");
            GitHubReleasePublishRequest? published = null;
            var service = new PowerForgeReleaseService(
                new NullLogger(),
                executePackages: (_, _, _) => throw new InvalidOperationException("Packages must not run."),
                planTools: (_, _, _) => throw new InvalidOperationException("Tools must not plan."),
                runTools: _ => throw new InvalidOperationException("Tools must not run."),
                publishGitHubRelease: request =>
                {
                    published = request;
                    return new GitHubReleasePublishResult { Succeeded = true };
                });
            var built = new PowerForgeReleaseResult
            {
                Success = true,
                ReleaseAssets = [asset],
                ReleaseAssetEntries = [new PowerForgeReleaseAssetEntry { Path = asset, Version = "0.1.9759" }]
            };
            var result = service.PublishBuiltReleaseOutputs(
                new PowerForgeReleaseSpec
                {
                    GitHub = new PowerForgeReleaseGitHubOptions
                    {
                        Publish = true,
                        IsDraft = true,
                        VersionSource = PowerForgeReleaseVersionSource.Assets,
                        Owner = "EvotecIT",
                        Repository = "OfficeIMO",
                        TokenEnvName = "PATH"
                    }
                },
                new PowerForgeReleaseRequest { ConfigPath = Path.Combine(root, "release.json") },
                built);

            Assert.True(result.Success);
            Assert.NotNull(published);
            Assert.True(published.IsDraft);
            Assert.Equal([asset], published.AssetFilePaths);
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public void PublishBuiltReleaseOutputs_SubmitsPreviouslyGeneratedWingetManifests()
    {
        var root = CreateSandbox();
        try
        {
            PowerForgeWingetSubmissionPlan? capturedPlan = null;
            var service = new PowerForgeReleaseService(
                new NullLogger(),
                executePackages: (_, _, _) => throw new InvalidOperationException("Packages must not run during staged publishing."),
                planTools: (_, _, _) => throw new InvalidOperationException("Tools must not plan during staged publishing."),
                runTools: _ => throw new InvalidOperationException("Tools must not run during staged publishing."),
                loadDotNetToolsSpec: (_, _) => throw new InvalidOperationException("DotNet tools must not load during staged publishing."),
                planDotNetTools: (_, _, _, _) => throw new InvalidOperationException("DotNet tools must not plan during staged publishing."),
                runDotNetTools: _ => throw new InvalidOperationException("DotNet tools must not run during staged publishing."),
                publishGitHubRelease: _ => throw new InvalidOperationException("GitHub must not run during this WinGet-only publish."),
                submitWinget: plan =>
                {
                    capturedPlan = plan;
                    return new PowerForgeWingetSubmissionResult { Succeeded = true };
                });
            var spec = new PowerForgeReleaseSpec {
                Winget = new PowerForgeReleaseWingetOptions {
                    Enabled = true,
                    Submit = true,
                    Submission = new PowerForgeReleaseWingetSubmissionOptions {
                        Token = "secret"
                    }
                }
            };
            var manifestPath = Path.Combine(root, "manifests", "EvotecIT.Tool.yaml");
            Directory.CreateDirectory(Path.GetDirectoryName(manifestPath)!);
            File.WriteAllText(manifestPath, "PackageIdentifier: EvotecIT.Tool");
            var built = new PowerForgeReleaseResult {
                Success = true,
                WingetManifestPaths = [manifestPath],
                WingetManifests = [
                    new PowerForgeWingetManifestArtifact {
                        PackageIdentifier = "EvotecIT.Tool",
                        PackageVersion = "1.0.0",
                        ManifestPath = manifestPath
                    }
                ]
            };

            var result = service.PublishBuiltReleaseOutputs(
                spec,
                new PowerForgeReleaseRequest {
                    ConfigPath = Path.Combine(root, "release.json")
                },
                built);

            Assert.True(result.Success);
            Assert.NotNull(capturedPlan);
            Assert.True(capturedPlan!.Enabled);
            Assert.True(result.WingetSubmission?.Succeeded);
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public void ShouldPublishUnifiedGitHub_ToolsOnlyBuildMode_DoesNotPublish()
    {
        var spec = new PowerForgeReleaseSpec {
            GitHub = new PowerForgeReleaseGitHubOptions {
                Publish = true,
                VersionSource = PowerForgeReleaseVersionSource.Module
            }
        };
        var request = new PowerForgeReleaseRequest {
            ToolsOnly = true,
            ModuleRunMode = ConfigurationGateMode.Build
        };

        Assert.False(PowerForgeReleaseService.ShouldPublishUnifiedGitHub(spec, request, moduleSelected: false));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(false)]
    [InlineData(true)]
    public void ShouldPublishUnifiedGitHub_ExplicitToolsOnlyNeverOwnsTheUnifiedTag(bool? publishToolGitHub)
    {
        var spec = new PowerForgeReleaseSpec
        {
            GitHub = new PowerForgeReleaseGitHubOptions { Publish = true }
        };
        var request = new PowerForgeReleaseRequest
        {
            ToolsOnly = true,
            PublishToolGitHub = publishToolGitHub,
            ReleaseVersion = "3.0.80"
        };

        Assert.False(PowerForgeReleaseService.ShouldPublishUnifiedGitHub(spec, request, moduleSelected: false));
    }

    [Fact]
    public void StandaloneToolDraftRequiresExplicitSelectionAndNoCompetingPublisher()
    {
        var spec = new PowerForgeReleaseSpec
        {
            Tools = new PowerForgeToolReleaseSpec(),
            GitHub = new PowerForgeReleaseGitHubOptions { IsDraft = true, VersionSource = PowerForgeReleaseVersionSource.Assets }
        };
        var request = new PowerForgeReleaseRequest { ToolsOnly = true };
        bool Selected() => PowerForgeReleaseService.ShouldPublishUnifiedGitHub(spec, request, false);
        Assert.False(Selected());
        request.PublishToolGitHub = true;
        Assert.True(Selected());
        spec.Tools.GitHub.Owner = "another";
        Assert.False(Selected());
        spec.Tools.GitHub.Owner = null;
        spec.GitHub.IsDraft = false;
        Assert.False(Selected());
        spec.GitHub.IsDraft = true;
        spec.Module = new PowerForgeModuleReleaseOptions();
        Assert.False(Selected());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TargetedToolRelease_DoesNotApplyTheInactiveModuleBuildGateToUnifiedGitHubPublishing(bool standalone)
    {
        var root = CreateSandbox();
        try
        {
            var zipPath = Path.Combine(root, "PowerForge-1.0.7-osx-arm64.zip");
            File.WriteAllText(zipPath, "zip");
            var publishCalls = new List<GitHubReleasePublishRequest>();
            var service = new PowerForgeReleaseService(
                new NullLogger(),
                executePackages: (_, _, _) => throw new InvalidOperationException("Packages should not run."),
                planTools: (_, _, _) => new PowerForgeToolReleasePlan(),
                runTools: _ => new PowerForgeToolReleaseResult
                {
                    Success = true,
                    Artefacts =
                    [
                        new PowerForgeToolReleaseArtifactResult
                        {
                            Target = "PowerForge",
                            Version = "1.0.7",
                            ZipPath = zipPath
                        }
                    ]
                },
                publishGitHubRelease: request =>
                {
                    publishCalls.Add(request);
                    return new GitHubReleasePublishResult { Succeeded = true };
                });

            var result = service.Execute(
                new PowerForgeReleaseSpec
                {
                    Module = standalone ? null : new PowerForgeModuleReleaseOptions
                    {
                        RepositoryRoot = root,
                        ScriptPath = "Missing-Build-Module.ps1"
                    },
                    Tools = new PowerForgeToolReleaseSpec
                    {
                        Targets =
                        [
                            new PowerForgeToolReleaseTarget
                            {
                                Name = "PowerForge",
                                ProjectPath = "PowerForge.Cli.csproj"
                            }
                        ],
                        GitHub = new PowerForgeToolReleaseGitHubOptions { Publish = false }
                    },
                    GitHub = new PowerForgeReleaseGitHubOptions
                    {
                        Publish = !standalone,
                        IsDraft = standalone,
                        VersionSource = PowerForgeReleaseVersionSource.Assets,
                        Owner = "EvotecIT",
                        Repository = "PSPublishModule",
                        TokenEnvName = "PATH"
                    }
                },
                new PowerForgeReleaseRequest
                {
                    ConfigPath = Path.Combine(root, "release.json"),
                    ToolsOnly = standalone,
                    PublishToolGitHub = standalone,
                    Targets = ["PowerForge"]
                });

            Assert.True(result.Success);
            Assert.Null(result.ModulePlan);
            Assert.Equal(standalone, Assert.Single(publishCalls).IsDraft);
            Assert.Empty(result.ToolGitHubReleases);
            Assert.NotNull(result.UnifiedGitHubRelease);
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public void ToolsOnly_ExplicitToolGitHubPublishBypassesModuleVersionedUnifiedRelease()
    {
        var root = CreateSandbox();
        try
        {
            var zipPath = Path.Combine(root, "PowerForge-1.0.7-osx-arm64.zip");
            File.WriteAllText(zipPath, "zip");
            var publishCalls = new List<GitHubReleasePublishRequest>();
            var service = new PowerForgeReleaseService(
                new NullLogger(),
                executePackages: (_, _, _) => throw new InvalidOperationException("Packages should not run."),
                planTools: (_, _, _) => new PowerForgeToolReleasePlan(),
                runTools: _ => new PowerForgeToolReleaseResult
                {
                    Success = true,
                    Artefacts = new[]
                    {
                        new PowerForgeToolReleaseArtifactResult
                        {
                            Target = "PowerForge",
                            Version = "1.0.7",
                            ZipPath = zipPath
                        }
                    }
                },
                publishGitHubRelease: request =>
                {
                    publishCalls.Add(request);
                    return new GitHubReleasePublishResult { Succeeded = true };
                });

            var result = service.Execute(
                new PowerForgeReleaseSpec
                {
                    Tools = new PowerForgeToolReleaseSpec
                    {
                        GitHub = new PowerForgeToolReleaseGitHubOptions
                        {
                            Publish = false,
                            Owner = "EvotecIT",
                            Repository = "PSPublishModule",
                            TokenEnvName = "PATH"
                        }
                    },
                    GitHub = new PowerForgeReleaseGitHubOptions
                    {
                        Publish = true,
                        VersionSource = PowerForgeReleaseVersionSource.Module,
                        Owner = "EvotecIT",
                        Repository = "PSPublishModule",
                        TokenEnvName = "PATH"
                    }
                },
                new PowerForgeReleaseRequest
                {
                    ConfigPath = Path.Combine(root, "release.json"),
                    ToolsOnly = true,
                    PublishToolGitHub = true
                });

            Assert.True(result.Success);
            Assert.Null(result.UnifiedGitHubRelease);
            var publish = Assert.Single(publishCalls);
            Assert.Equal("PowerForge-v1.0.7", publish.TagName);
        }
        finally
        {
            TryDelete(root);
        }
    }
}
