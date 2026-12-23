using System.IO.Compression;
using System.Text.Json.Nodes;

namespace PowerForge.Tests;

public sealed partial class ModulePipelineUnifiedReleaseTests
{
    [Theory]
    [InlineData("none")]
    [InlineData("prepare")]
    [InlineData("prepare-json")]
    [InlineData("prepare-restart")]
    [InlineData("prepare-interrupted")]
    [InlineData("prepare-source")]
    [InlineData("prepare-package")]
    [InlineData("prepare-dependencies")]
    [InlineData("prepare-signing")]
    [InlineData("package")]
    [InlineData("archive")]
    [InlineData("module")]
    [InlineData("source")]
    [InlineData("resume-disabled")]
    [InlineData("dependency-order")]
    [InlineData("payload-free")]
    public void Run_ReusesPreparedPackagesWithoutCallingTheBuilderAndRejectsChangedPayloads(string damage)
    {
        string root = Path.Combine(Path.GetTempPath(), "PowerForge.Tests", Guid.NewGuid().ToString("N"));
        string staging = Path.Combine(Path.GetTempPath(), "PowerForge.Tests.Staging", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            const string name = "TestModule";
            const string version = "2.0.11";
            WriteMinimalModule(root, name, "2.0.10");
            WriteSynchronizedProjectBuildConfig(root, "project.build.json", name, publishNuGet: false);
            string configPath = Path.Combine(root, "Build", "project.build.json");
            var configuration = JsonNode.Parse(File.ReadAllText(configPath))!.AsObject();
            configuration["RootPath"] = "..";
            configuration["OutputPath"] = "Artifacts/NuGet";
            configuration["ReleaseZipOutputPath"] = "Artifacts/Archives";
            if (damage == "dependency-order")
                configuration["ExpectedVersionMap"]!["Dependency"] = "2.0.X";
            if (damage == "payload-free")
                configuration["ExpectedVersionMap"]!["NoPackage"] = "2.0.X";
            File.WriteAllText(configPath, configuration.ToJsonString());
            bool preparing = damage.StartsWith("prepare", StringComparison.Ordinal);
            var assets = Path.Combine(root, "obj", "project.assets.json");
            if (damage == "prepare-dependencies")
            {
                Directory.CreateDirectory(Path.GetDirectoryName(assets)!);
                File.WriteAllText(assets, "{}");
                var other = Path.Combine(root, "Second", "obj");
                Directory.CreateDirectory(other);
                File.WriteAllText(Path.Combine(other, "project.assets.json"), "{}");
            }
            bool restart = damage is "prepare-interrupted" or "prepare-restart";
            int builds = 0;
            int plans = 0;
            int publishes = 0;
            byte[]? originalPackage = null;
            byte[]? originalArchive = null;

            ProjectBuildHostExecutionResult Build(ProjectBuildHostRequest request, ProjectBuildConfiguration? config, string? path)
            {
                if (request.PlanOnly == true)
                {
                    plans++;
                    Assert.Equal("payload-free", damage);
                    Assert.False(request.ExecuteBuild);
                    Assert.False(request.Build);
                    Assert.False(request.UpdateVersions);
                    Assert.False(request.PublishNuget);
                    Assert.False(request.PublishGitHub);
                    Assert.NotNull(config);
                    Assert.Contains("NoPackage", config.ExpectedVersionMap!.Keys);
                    return new ProjectBuildHostExecutionResult
                    {
                        Success = true,
                        Result = new ProjectBuildResult
                        {
                            Success = true,
                            Release = new DotNetRepositoryReleaseResult
                            {
                                IsPlan = true,
                                Projects = new()
                                {
                                    new DotNetRepositoryProjectResult { ProjectName = "NoPackage", PackageId = "Distinct.Identity", IsPackable = false }
                                }
                            }
                        }
                    };
                }
                builds++;
                Assert.True(builds == 1 || (restart && builds == 2));
                if (damage == "prepare-interrupted" && builds == 1)
                    throw new InvalidOperationException("Simulated preparation failure");
                var result = CreateProjectBuildResult(root, name, version, Path.Combine(root, "Artifacts", "NuGet"), request, path);
                var project = Assert.Single(result.Result.Release!.Projects);
                string package = Assert.Single(project.Packages);
                File.Delete(package);
                WritePreparedRecoveryPackage(package, name, version, damage == "dependency-order" ? "Dependency" : null);
                if (damage == "dependency-order")
                {
                    string dependencyPath = Path.Combine(Path.GetDirectoryName(package)!, "Dependency." + version + ".nupkg");
                    WritePreparedRecoveryPackage(dependencyPath, "Dependency", version);
                    result.Result.Release.Projects.Add(new DotNetRepositoryProjectResult
                    {
                        ProjectName = "Dependency", PackageId = "Dependency", IsPackable = true,
                        NewVersion = version, Packages = new() { dependencyPath }
                    });
                    result.Result.Release.ResolvedVersionsByProject.Add("Dependency", version);
                }
                if (damage == "payload-free")
                {
                    result.Result.Release.Projects.Add(new DotNetRepositoryProjectResult
                    {
                        ProjectName = "NoPackage", PackageId = "Distinct.Identity", IsPackable = false
                    });
                }
                project.ReleaseZipPath = Path.Combine(root, "Artifacts", "Archives", name + "-" + version + ".zip");
                result.ReleaseZipOutputPath = Path.GetDirectoryName(project.ReleaseZipPath);
                Directory.CreateDirectory(Path.GetDirectoryName(project.ReleaseZipPath)!);
                File.WriteAllText(project.ReleaseZipPath, "original timestamped release archive");
                originalPackage = File.ReadAllBytes(package);
                originalArchive = File.ReadAllBytes(project.ReleaseZipPath);
                return result;
            }

            GitHubReleasePublishResult Publish(GitHubReleasePublishRequest request)
            {
                publishes++;
                if (!preparing && publishes == 1)
                    throw new InvalidOperationException("Simulated remote outage");
                Assert.Equal(originalPackage, File.ReadAllBytes(Assert.Single(request.AssetFilePaths, path => Path.GetFileName(path) == name + "." + version + ".nupkg")));
                return new GitHubReleasePublishResult
                {
                    Succeeded = true,
                    ReleaseCreationSucceeded = true,
                    AllAssetUploadsSucceeded = true,
                    HtmlUrl = "https://github.com/EvotecIT/TestModule/releases/tag/v2.0.11"
                };
            }

            var events = new List<string>();
            FakeHostedOperations Hosted() => new(events)
            {
                ModuleAction = (action, context) => CreateActionResult(action, context, succeeded: true)
            };
            var first = CreateRunner(Hosted(), Build, Publish);
            var initial = CreateGalleryAndGitHubReleaseSpec(root, staging, name);
            string releasePath = Path.Combine(root, "release.json");
            if (preparing)
            {
                var preparation = Assert.Single(initial.Segments.OfType<ConfigurationReleaseSegment>()).Configuration;
                preparation.ResumeIncompleteRelease = false;
                preparation.PrepareOnly = true;
                if (damage == "prepare-json")
                    File.WriteAllText(releasePath, System.Text.Json.JsonSerializer.Serialize(preparation));
                if (damage == "prepare-interrupted")
                {
                    var failure = Assert.ThrowsAny<Exception>(() => first.Run(initial));
                    Assert.Contains("Simulated preparation failure", failure.ToString());
                    var premature = CreateGalleryAndGitHubReleaseSpec(root, staging + "-resumed", name);
                    Assert.Single(premature.Segments.OfType<ConfigurationReleaseSegment>()).Configuration.ReusePreparedPackages = true;
                    var error = Assert.Throws<InvalidOperationException>(() => CreateRunner(Hosted(), Build, Publish).Run(premature));
                    Assert.Contains("Preparation did not finish", error.Message);
                    Assert.Equal(1, builds);
                }
                else
                    Assert.Empty(first.Run(initial).PublishResults);
                if (restart)
                {
                    preparation.ContinuePreparation(restart: true);
                    var replacement = CreateGalleryAndGitHubReleaseSpec(root, staging + "-replacement", name);
                    Assert.Single(replacement.Segments.OfType<ConfigurationReleaseSegment>()).Configuration = preparation;
                    Assert.Empty(CreateRunner(Hosted(), Build, Publish).Run(replacement).PublishResults);
                    Assert.True(Directory.Exists(Path.Combine(GetCoordinatedReleaseCheckpointRoot(root), "archive")));
                }
                Assert.DoesNotContain("module:PowerShellGallery", events);
                Assert.Equal(0, publishes);
            }
            else
            {
                var failure = Assert.Throws<InvalidOperationException>(() => first.Run(initial));
                Assert.Contains("Simulated remote outage", failure.Message);
            }
            string cache = Assert.Single(Directory.GetDirectories(GetCoordinatedReleaseCheckpointRoot(root), "*.payload"));
            string checkpoint = Path.ChangeExtension(cache, ".json");
            byte[] originalCheckpoint = File.ReadAllBytes(checkpoint);
            string? corrupt = damage switch
            {
                "package" or "prepare-package" => Assert.Single(Directory.GetFiles(cache, "*.nupkg", SearchOption.AllDirectories)),
                "archive" => Assert.Single(Directory.GetFiles(Path.Combine(cache, "package-lane"), "*.zip", SearchOption.AllDirectories)),
                "module" => Path.Combine(cache, "module", name + ".psm1"),
                "prepare-dependencies" => assets,
                "source" or "prepare-source" => Path.Combine(root, name + ".psm1"),
                _ => null
            };
            if (corrupt is not null)
                File.AppendAllText(corrupt, "\n# changed bytes\n");
            var resumed = CreateGalleryAndGitHubReleaseSpec(root, staging + "-resumed", name, signed: damage == "prepare-signing");
            var recovery = Assert.Single(resumed.Segments.OfType<ConfigurationReleaseSegment>()).Configuration;
            if (damage == "prepare-json")
            {
                var segment = Assert.Single(resumed.Segments.OfType<ConfigurationReleaseSegment>());
                segment.Configuration = System.Text.Json.JsonSerializer.Deserialize<ReleaseConfiguration>(File.ReadAllText(releasePath))!;
                segment.Configuration.ContinuePreparation(restart: false);
            }
            else
            {
                recovery.ReusePreparedPackages = true;
                recovery.ResumeIncompleteRelease = damage != "resume-disabled";
            }
            var second = CreateRunner(Hosted(), Build, Publish);
            if (damage is "none" or "prepare" or "prepare-json" or "prepare-restart" or "prepare-interrupted" or "dependency-order" or "payload-free")
            {
                var result = second.Run(resumed);
                Assert.Equal(version, result.Plan.ResolvedVersion);
                var projects = Assert.Single(result.ProjectBuildResults).Result.Release!.Projects;
                Assert.Equal(originalArchive, File.ReadAllBytes(Assert.Single(projects, project => project.ProjectName == name).ReleaseZipPath!));
                if (damage == "dependency-order")
                    Assert.Equal(new[] { "Dependency", name }, projects.Select(project => project.PackageId));
                if (damage == "payload-free")
                {
                    var payloadFree = Assert.Single(projects, project => project.ProjectName == "NoPackage");
                    Assert.False(payloadFree.IsPackable);
                    Assert.Null(payloadFree.NewVersion);
                }
                Assert.Equal(preparing ? 1 : 2, publishes);
                AssertNoCoordinatedReleaseCheckpoint(root);
            }
            else
            {
                var rejected = Assert.Throws<InvalidOperationException>(() => second.Run(resumed));
                string expectedFailure = damage switch
                {
                    "source" or "prepare-source" or "prepare-dependencies" => "source differs",
                    "prepare-signing" => "signing policy changed",
                    "resume-disabled" => "requires ResumeIncompleteRelease",
                    _ => "missing or corrupt"
                };
                Assert.Contains(expectedFailure, rejected.Message, StringComparison.OrdinalIgnoreCase);
                Assert.Equal(preparing ? 0 : 1, publishes);
                Assert.True(Directory.Exists(cache));
                if (expectedFailure != "source differs")
                    Assert.Equal(originalCheckpoint, File.ReadAllBytes(checkpoint));
            }
            Assert.Equal(restart ? 2 : 1, builds);
            Assert.Equal(damage == "payload-free" ? 1 : 0, plans);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
            if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true);
            if (Directory.Exists(staging + "-replacement")) Directory.Delete(staging + "-replacement", recursive: true);
            if (Directory.Exists(staging + "-resumed")) Directory.Delete(staging + "-resumed", recursive: true);
        }
    }

    private static void WritePreparedRecoveryPackage(string path, string id, string version, string? dependency = null)
    {
        using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
        using var writer = new StreamWriter(archive.CreateEntry(id + ".nuspec").Open());
        string dependencies = dependency is null ? string.Empty : $"<dependencies><dependency id='{dependency}' version='[{version}]'/></dependencies>";
        writer.Write($"<package><metadata><id>{id}</id><version>{version}</version><authors>Test</authors><description>Prepared payload</description>{dependencies}</metadata></package>");
    }

    [Fact]
    public void Run_RejectsPreparedPackageReuseWithoutAnIncompleteCheckpoint()
    {
        string root = Path.Combine(Path.GetTempPath(), "PowerForge.Tests", Guid.NewGuid().ToString("N"));
        string staging = Path.Combine(Path.GetTempPath(), "PowerForge.Tests.Staging", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            WriteMinimalModule(root, "TestModule", "2.0.10");
            WriteSynchronizedProjectBuildConfig(root, "project.build.json", "TestModule", publishNuGet: false);
            var spec = CreateGalleryAndGitHubReleaseSpec(root, staging, "TestModule");
            Assert.Single(spec.Segments.OfType<ConfigurationReleaseSegment>()).Configuration.ReusePreparedPackages = true;
            var runner = CreateRunner(new FakeHostedOperations(new List<string>()), (_, _, _) => throw new InvalidOperationException("Builder must not run"));
            var failure = Assert.Throws<InvalidOperationException>(() => runner.Run(spec));
            Assert.Contains("requires ResumeIncompleteRelease", failure.Message);
            var configuration = Assert.Single(spec.Segments.OfType<ConfigurationReleaseSegment>()).Configuration;
            configuration.PrepareOnly = true;
            configuration.ReusePreparedPackages = false;
            configuration.ResumeIncompleteRelease = false;
            configuration.RestartRelease = true;
            configuration.ReusePreparedPackages = true;
            Assert.Contains("PrepareOnly requires", Assert.Throws<InvalidOperationException>(() => runner.Run(spec)).Message);
            AssertNoCoordinatedReleaseCheckpoint(root);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
            if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true);
        }
    }
}
