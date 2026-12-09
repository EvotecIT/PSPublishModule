using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace PowerForge.Tests;

public sealed partial class ModulePipelineUnifiedReleaseTests
{
    [Theory]
    [InlineData("restart")]
    [InlineData("commit")]
    [InlineData("package commit")]
    [InlineData("version")]
    [InlineData("shadowed version")]
    public void Run_ArchivesIncompleteCheckpointWhenReleaseIdentityChangesOrRestartIsRequested(string change)
    {
        var root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "PowerForge.Tests", Guid.NewGuid().ToString("N")));
        var firstStagingPath = Path.Combine(Path.GetTempPath(), "PowerForge.Tests.Staging", Guid.NewGuid().ToString("N"));
        var secondStagingPath = Path.Combine(Path.GetTempPath(), "PowerForge.Tests.Staging", Guid.NewGuid().ToString("N"));
        string? separatePackageRoot = change == "package commit" ? root.FullName + ".package" : null;
        try
        {
            const string moduleName = "TestModule";
            WriteMinimalModule(root.FullName, moduleName, "2.0.10");
            WriteSynchronizedProjectBuildConfig(root.FullName, "project.build.json", moduleName, publishNuGet: false);
            var projectConfigurationPath = Path.Combine(root.FullName, "Build", "project.build.json");
            var sourceConfig = File.ReadAllText(projectConfigurationPath);
            bool shadowed = change == "shadowed version";
            const string packageId = "Contoso.Test";
            if (change == "version")
                File.WriteAllText(projectConfigurationPath, sourceConfig.Replace("2.0.X", "2.0.11"));
            if (shadowed)
            {
                sourceConfig = sourceConfig.Replace($"\"{moduleName}\":\"2.0.X\"", "\"Test*\":\"2.0.X\"")
                    .Replace("{\"RootPath\"", "{\"ExpectedVersionMapUseWildcards\":true,\"ExpectedVersion\":\"2.0.11\",\"RootPath\"");
                File.WriteAllText(projectConfigurationPath, sourceConfig);
            }
            if (separatePackageRoot is not null)
            {
                Directory.CreateDirectory(separatePackageRoot);
                File.WriteAllText(Path.Combine(separatePackageRoot, "package.txt"), "Independent package repository.");
                InitializeModuleSourceGit(separatePackageRoot);
                var configuration = JsonNode.Parse(sourceConfig)!;
                configuration["RootPath"] = separatePackageRoot;
                File.WriteAllText(projectConfigurationPath, configuration.ToJsonString());
            }
            InitializeModuleSourceGit(root.FullName);

            ProjectBuildHostExecutionResult CreateResult(ProjectBuildHostRequest request, string? configPath, string version)
            {
                var result = CreateProjectBuildResult(root.FullName, moduleName, version,
                    Path.Combine(root.FullName, "Artifacts", "NuGet"), request, configPath, includePackage: false);
                result.Result.Release!.Projects[0].PackageId = packageId;
                if (separatePackageRoot is not null)
                    result.Result.Release.SourceCommitSha = ReleaseSourceCommit.Capture(separatePackageRoot);
                return result;
            }

            var firstHosted = new FakeHostedOperations(new List<string>())
            {
                ModulePublishAction = (_, _) => throw new InvalidOperationException("Simulated interruption after the remote side effect.")
            };
            var firstRunner = CreateRunner(firstHosted, (request, _, configPath) => CreateResult(request, configPath, "2.0.11"));
            var firstSpec = CreateGalleryReleaseSpec(root.FullName, firstStagingPath, moduleName);
            if (shadowed)
                Assert.IsType<ConfigurationReleaseSegment>(firstSpec.Segments[^1]).Configuration.PrimaryProject = packageId;
            Assert.Contains("Simulated interruption", Assert.Throws<InvalidOperationException>(() => firstRunner.Run(firstSpec)).Message);

            var freshSpec = CreateGalleryReleaseSpec(root.FullName, secondStagingPath, moduleName);
            var release = Assert.IsType<ConfigurationReleaseSegment>(freshSpec.Segments[^1]).Configuration;
            if (shadowed)
            {
                release.PrimaryProject = packageId;
                File.WriteAllText(projectConfigurationPath, sourceConfig.Replace("\"2.0.11\"", "\"2.0.12\""));
            }
            release.ResumeIncompleteRelease = false;
            release.RestartRelease = change == "restart";
            if (change == "commit")
                RunModuleSourceGit(root.FullName, "commit", "--quiet", "--allow-empty", "-m", "New source commit");
            if (separatePackageRoot is not null)
                RunModuleSourceGit(separatePackageRoot, "commit", "--quiet", "--allow-empty", "-m", "New package source commit");
            if (change == "version")
                File.WriteAllText(projectConfigurationPath, sourceConfig.Replace("2.0.X", "2.0.12"));
            var repeatedPublishes = 0;
            var secondHosted = new FakeHostedOperations(new List<string>())
            {
                ModulePublishAction = (_, _) => repeatedPublishes++
            };
            var secondRunner = CreateRunner(secondHosted, (request, _, configPath) => CreateResult(request, configPath, "2.0.12"));
            var checkpointRoot = GetCoordinatedReleaseCheckpointRoot(root.FullName);
            var archiveRoot = Path.Combine(checkpointRoot, "archive");
            if (shadowed)
            {
                var error = Assert.Throws<InvalidOperationException>(() => secondRunner.Run(freshSpec));
                Assert.Contains("no longer matches incomplete checkpoint", error.Message);
                Assert.Single(Directory.GetFiles(checkpointRoot, "*.json"));
                Assert.False(Directory.Exists(archiveRoot));
                Assert.Equal(0, repeatedPublishes);
                return;
            }

            secondRunner.Run(freshSpec);

            Assert.Equal(1, repeatedPublishes);
            AssertNoCoordinatedReleaseCheckpoint(root.FullName);
            Assert.Single(Directory.GetFiles(archiveRoot, "checkpoint.json", SearchOption.AllDirectories));
        }
        finally
        {
            try { root.Delete(recursive: true); } catch { }
            try { if (separatePackageRoot is not null) Directory.Delete(separatePackageRoot, recursive: true); } catch { }
            try { if (Directory.Exists(firstStagingPath)) Directory.Delete(firstStagingPath, recursive: true); } catch { }
            try { if (Directory.Exists(secondStagingPath)) Directory.Delete(secondStagingPath, recursive: true); } catch { }
        }
    }

    [Theory]
    [InlineData(0, false, true)]
    [InlineData(1, false, false)]
    [InlineData(2, false, false)]
    [InlineData(3, false, false)]
    [InlineData(4, false, false)]
    [InlineData(3, true, false)]
    public void Run_RestartReleaseCompletesInterruptedArchiveTransaction(
        int completedMoves,
        bool holdReleaseLock,
        bool leaveTornMarkerWrite)
    {
        var root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "PowerForge.Tests", Guid.NewGuid().ToString("N")));
        var firstStagingPath = Path.Combine(Path.GetTempPath(), "PowerForge.Tests.Staging", Guid.NewGuid().ToString("N"));
        var secondStagingPath = Path.Combine(Path.GetTempPath(), "PowerForge.Tests.Staging", Guid.NewGuid().ToString("N"));
        try
        {
            const string moduleName = "TestModule";
            WriteMinimalModule(root.FullName, moduleName, "2.0.10");
            WriteSynchronizedProjectBuildConfig(root.FullName, "project.build.json", moduleName, publishNuGet: false);

            var firstHosted = new FakeHostedOperations(new List<string>())
            {
                ModulePublishAction = (_, _) => throw new InvalidOperationException("Simulated interruption after the remote side effect.")
            };
            var firstRunner = CreateRunner(
                firstHosted,
                (request, configuration, configPath) => CreateProjectBuildResult(
                    root.FullName,
                    moduleName,
                    "2.0.11",
                    Path.Combine(root.FullName, "Artifacts", "NuGet"),
                    request,
                    configPath,
                    includePackage: false));
            Assert.Throws<InvalidOperationException>(() => firstRunner.Run(
                CreateGalleryReleaseSpec(root.FullName, firstStagingPath, moduleName)));

            var checkpointRoot = GetCoordinatedReleaseCheckpointRoot(root.FullName);
            var checkpointPath = Assert.Single(Directory.GetFiles(checkpointRoot, "*.json"));
            var temporaryPath = checkpointPath + ".tmp";
            File.Copy(checkpointPath, temporaryPath, overwrite: true);
            var payloadPath = Path.Combine(
                Path.GetDirectoryName(checkpointPath)!,
                Path.GetFileNameWithoutExtension(checkpointPath) + ".payload");
            if (!Directory.Exists(payloadPath))
            {
                Directory.CreateDirectory(payloadPath);
                File.WriteAllText(Path.Combine(payloadPath, "payload.txt"), "preserved");
            }

            var archiveRoot = Directory.CreateDirectory(Path.Combine(checkpointRoot, "archive")).FullName;
            var finalName = $"{moduleName}-interrupted-{Guid.NewGuid():N}";
            var pendingName = ".pending-" + finalName;
            var pendingPath = Path.Combine(archiveRoot, pendingName);
            var finalPath = Path.Combine(archiveRoot, finalName);
            var transactionPath = checkpointPath + ".archive.json";
            var transactionJson = JsonSerializer.Serialize(new
            {
                PendingDirectoryName = pendingName,
                FinalDirectoryName = finalName,
                PrimaryCheckpointExists = true,
                TemporaryCheckpointExists = true,
                PayloadKind = "directory"
            });
            var tornWritePath = transactionPath + $".{Guid.NewGuid():N}.tmp";
            if (leaveTornMarkerWrite)
            {
                File.WriteAllText(tornWritePath, "{");
            }
            else
            {
                Directory.CreateDirectory(pendingPath);
                File.WriteAllText(transactionPath, transactionJson);
                if (completedMoves >= 1)
                    Directory.Move(payloadPath, Path.Combine(pendingPath, "payload"));
                if (completedMoves >= 2)
                    File.Move(temporaryPath, Path.Combine(pendingPath, "checkpoint.json.tmp"));
                if (completedMoves >= 3)
                    File.Move(checkpointPath, Path.Combine(pendingPath, "checkpoint.json"));
                if (completedMoves >= 4)
                    Directory.Move(pendingPath, finalPath);
            }

            var repeatedPublishes = 0;
            var secondHosted = new FakeHostedOperations(new List<string>())
            {
                ModulePublishAction = (_, _) => repeatedPublishes++
            };
            var secondRunner = CreateRunner(
                secondHosted,
                (request, configuration, configPath) => CreateProjectBuildResult(
                    root.FullName,
                    moduleName,
                    "2.0.12",
                    Path.Combine(root.FullName, "Artifacts", "NuGet"),
                    request,
                    configPath,
                    includePackage: false));
            var freshSpec = CreateGalleryReleaseSpec(root.FullName, secondStagingPath, moduleName);
            var release = Assert.IsType<ConfigurationReleaseSegment>(freshSpec.Segments[^1]).Configuration;
            release.ResumeIncompleteRelease = false;
            release.RestartRelease = true;

            if (holdReleaseLock)
            {
                freshSpec.Segments = freshSpec.Segments
                    .Append(new ConfigurationGateSegment
                    {
                        Configuration = new GateConfiguration { Mode = ConfigurationGateMode.Build }
                    })
                    .ToArray();
                using var releaseLock = new FileStream(
                    checkpointPath + ".lock",
                    FileMode.OpenOrCreate,
                    FileAccess.ReadWrite,
                    FileShare.None);
                var exception = Assert.Throws<InvalidOperationException>(() => secondRunner.Run(freshSpec));
                Assert.Contains("already active", exception.Message, StringComparison.OrdinalIgnoreCase);
                Assert.True(File.Exists(transactionPath));
                Assert.True(Directory.Exists(pendingPath));
                Assert.False(Directory.Exists(finalPath));
                return;
            }

            secondRunner.Run(freshSpec);

            Assert.Equal(1, repeatedPublishes);
            Assert.False(File.Exists(transactionPath));
            Assert.False(File.Exists(tornWritePath));
            Assert.False(Directory.Exists(pendingPath));
            Assert.True(Directory.Exists(finalPath) || leaveTornMarkerWrite);
            var completedArchive = leaveTornMarkerWrite
                ? Assert.Single(
                    Directory.GetDirectories(archiveRoot),
                    path => !Path.GetFileName(path).StartsWith(".pending-", StringComparison.Ordinal))
                : finalPath;
            Assert.True(Directory.Exists(Path.Combine(completedArchive, "payload")));
            Assert.True(File.Exists(Path.Combine(completedArchive, "checkpoint.json.tmp")));
            Assert.True(File.Exists(Path.Combine(completedArchive, "checkpoint.json")));
            AssertNoCoordinatedReleaseCheckpoint(root.FullName);
        }
        finally
        {
            try { root.Delete(recursive: true); } catch { }
            try { if (Directory.Exists(firstStagingPath)) Directory.Delete(firstStagingPath, recursive: true); } catch { }
            try { if (Directory.Exists(secondStagingPath)) Directory.Delete(secondStagingPath, recursive: true); } catch { }
        }
    }

    [Fact]
    public void Run_RecoversNewerTemporaryCheckpointWithoutRepeatingCompletedPublish()
    {
        var root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "PowerForge.Tests", Guid.NewGuid().ToString("N")));
        var firstStagingPath = Path.Combine(Path.GetTempPath(), "PowerForge.Tests.Staging", Guid.NewGuid().ToString("N"));
        var secondStagingPath = Path.Combine(Path.GetTempPath(), "PowerForge.Tests.Staging", Guid.NewGuid().ToString("N"));
        try
        {
            const string moduleName = "TestModule";
            WriteMinimalModule(root.FullName, moduleName, "2.0.10");
            WriteSynchronizedProjectBuildConfig(root.FullName, "project.build.json", moduleName, publishNuGet: false);

            var firstHosted = new FakeHostedOperations(new List<string>())
            {
                ModulePublishAction = (_, _) => throw new InvalidOperationException("Simulated interruption after the remote side effect.")
            };
            var firstRunner = CreateRunner(
                firstHosted,
                (request, configuration, configPath) => CreateProjectBuildResult(
                    root.FullName,
                    moduleName,
                    "2.0.11",
                    Path.Combine(root.FullName, "Artifacts", "NuGet"),
                    request,
                    configPath,
                    includePackage: false));
            Assert.Throws<InvalidOperationException>(() => firstRunner.Run(
                CreateGalleryReleaseSpec(root.FullName, firstStagingPath, moduleName)));

            var checkpointPath = Assert.Single(Directory.GetFiles(
                GetCoordinatedReleaseCheckpointRoot(root.FullName),
                "*.json"));
            WriteCompletedTemporaryCheckpoint(checkpointPath);

            var repeatedPublishes = 0;
            var secondHosted = new FakeHostedOperations(new List<string>())
            {
                ModulePublishAction = (_, _) => repeatedPublishes++
            };
            var secondRunner = CreateRunner(
                secondHosted,
                (request, configuration, configPath) => CreateProjectBuildResult(
                    root.FullName,
                    moduleName,
                    "2.0.11",
                    Path.Combine(root.FullName, "Artifacts", "NuGet"),
                    request,
                    configPath,
                    includePackage: false));

            secondRunner.Run(CreateGalleryReleaseSpec(root.FullName, secondStagingPath, moduleName));

            Assert.Equal(0, repeatedPublishes);
            Assert.False(File.Exists(checkpointPath));
            Assert.False(File.Exists(checkpointPath + ".tmp"));
            AssertNoCoordinatedReleaseCheckpoint(root.FullName);
        }
        finally
        {
            try { root.Delete(recursive: true); } catch { }
            try { if (Directory.Exists(firstStagingPath)) Directory.Delete(firstStagingPath, recursive: true); } catch { }
            try { if (Directory.Exists(secondStagingPath)) Directory.Delete(secondStagingPath, recursive: true); } catch { }
        }
    }

    [Fact]
    public void Run_RejectsTemporaryCheckpointThatChangesReleaseIdentity()
    {
        var root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "PowerForge.Tests", Guid.NewGuid().ToString("N")));
        var firstStagingPath = Path.Combine(Path.GetTempPath(), "PowerForge.Tests.Staging", Guid.NewGuid().ToString("N"));
        var secondStagingPath = Path.Combine(Path.GetTempPath(), "PowerForge.Tests.Staging", Guid.NewGuid().ToString("N"));
        try
        {
            const string moduleName = "TestModule";
            WriteMinimalModule(root.FullName, moduleName, "2.0.10");
            WriteSynchronizedProjectBuildConfig(root.FullName, "project.build.json", moduleName, publishNuGet: false);

            var firstHosted = new FakeHostedOperations(new List<string>())
            {
                ModulePublishAction = (_, _) => throw new InvalidOperationException("Simulated interruption after the remote side effect.")
            };
            var firstRunner = CreateRunner(
                firstHosted,
                (request, configuration, configPath) => CreateProjectBuildResult(
                    root.FullName,
                    moduleName,
                    "2.0.11",
                    Path.Combine(root.FullName, "Artifacts", "NuGet"),
                    request,
                    configPath,
                    includePackage: false));
            Assert.Throws<InvalidOperationException>(() => firstRunner.Run(
                CreateGalleryReleaseSpec(root.FullName, firstStagingPath, moduleName)));

            var checkpointPath = Assert.Single(Directory.GetFiles(
                GetCoordinatedReleaseCheckpointRoot(root.FullName),
                "*.json"));
            var temporary = WriteCompletedTemporaryCheckpoint(checkpointPath);
            temporary["ModuleName"] = "DifferentModule";
            File.WriteAllText(
                checkpointPath + ".tmp",
                temporary.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));

            var repeatedPublishes = 0;
            var secondHosted = new FakeHostedOperations(new List<string>())
            {
                ModulePublishAction = (_, _) => repeatedPublishes++
            };
            var secondRunner = CreateRunner(
                secondHosted,
                (request, configuration, configPath) => CreateProjectBuildResult(
                    root.FullName,
                    moduleName,
                    "2.0.11",
                    Path.Combine(root.FullName, "Artifacts", "NuGet"),
                    request,
                    configPath,
                    includePackage: false));

            var exception = Assert.Throws<InvalidOperationException>(() => secondRunner.Run(
                CreateGalleryReleaseSpec(root.FullName, secondStagingPath, moduleName)));

            Assert.Contains("cannot be proven", exception.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(0, repeatedPublishes);
            Assert.True(File.Exists(checkpointPath));
            Assert.True(File.Exists(checkpointPath + ".tmp"));
        }
        finally
        {
            try { root.Delete(recursive: true); } catch { }
            try { if (Directory.Exists(firstStagingPath)) Directory.Delete(firstStagingPath, recursive: true); } catch { }
            try { if (Directory.Exists(secondStagingPath)) Directory.Delete(secondStagingPath, recursive: true); } catch { }
        }
    }

    [Fact]
    public void Run_FailsClosedWhenTemporaryCheckpointIsUnreadable()
    {
        var root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "PowerForge.Tests", Guid.NewGuid().ToString("N")));
        var firstStagingPath = Path.Combine(Path.GetTempPath(), "PowerForge.Tests.Staging", Guid.NewGuid().ToString("N"));
        var secondStagingPath = Path.Combine(Path.GetTempPath(), "PowerForge.Tests.Staging", Guid.NewGuid().ToString("N"));
        try
        {
            const string moduleName = "TestModule";
            WriteMinimalModule(root.FullName, moduleName, "2.0.10");
            WriteSynchronizedProjectBuildConfig(root.FullName, "project.build.json", moduleName, publishNuGet: false);

            var firstHosted = new FakeHostedOperations(new List<string>())
            {
                ModulePublishAction = (_, _) => throw new InvalidOperationException("Simulated interruption after the remote side effect.")
            };
            var firstRunner = CreateRunner(
                firstHosted,
                (request, configuration, configPath) => CreateProjectBuildResult(
                    root.FullName,
                    moduleName,
                    "2.0.11",
                    Path.Combine(root.FullName, "Artifacts", "NuGet"),
                    request,
                    configPath,
                    includePackage: false));
            Assert.Throws<InvalidOperationException>(() => firstRunner.Run(
                CreateGalleryReleaseSpec(root.FullName, firstStagingPath, moduleName)));

            var checkpointPath = Assert.Single(Directory.GetFiles(
                GetCoordinatedReleaseCheckpointRoot(root.FullName),
                "*.json"));
            File.WriteAllText(checkpointPath + ".tmp", "{");

            var repeatedPublishes = 0;
            var secondHosted = new FakeHostedOperations(new List<string>())
            {
                ModulePublishAction = (_, _) => repeatedPublishes++
            };
            var secondRunner = CreateRunner(
                secondHosted,
                (request, configuration, configPath) => CreateProjectBuildResult(
                    root.FullName,
                    moduleName,
                    "2.0.11",
                    Path.Combine(root.FullName, "Artifacts", "NuGet"),
                    request,
                    configPath,
                    includePackage: false));

            var exception = Assert.Throws<InvalidOperationException>(() => secondRunner.Run(
                CreateGalleryReleaseSpec(root.FullName, secondStagingPath, moduleName)));

            Assert.Contains("could not be read", exception.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(0, repeatedPublishes);
            Assert.True(File.Exists(checkpointPath));
            Assert.True(File.Exists(checkpointPath + ".tmp"));
        }
        finally
        {
            try { root.Delete(recursive: true); } catch { }
            try { if (Directory.Exists(firstStagingPath)) Directory.Delete(firstStagingPath, recursive: true); } catch { }
            try { if (Directory.Exists(secondStagingPath)) Directory.Delete(secondStagingPath, recursive: true); } catch { }
        }
    }

    [Fact]
    public void ResolveCheckpointStateRoot_UsesUserLocalStorageOutsideNonGitProject()
    {
        var root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "PowerForge.Tests", Guid.NewGuid().ToString("N")));
        try
        {
            var stateRoot = SynchronizedReleaseCheckpointStore.ResolveSynchronizedReleaseStateRoot(root.FullName);
            var aliasStateRoot = SynchronizedReleaseCheckpointStore.ResolveSynchronizedReleaseStateRoot(
                root.FullName + Path.DirectorySeparatorChar);
            var projectPrefix = Path.GetFullPath(root.FullName)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;

            Assert.False(stateRoot.StartsWith(projectPrefix, StringComparison.OrdinalIgnoreCase));
            Assert.Contains("PowerForge", stateRoot, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("coordinated-release-projects", stateRoot, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(stateRoot, aliasStateRoot);
        }
        finally
        {
            try { root.Delete(recursive: true); } catch { }
        }
    }

    [Fact]
    public void ResolveCheckpointPath_ScopesSameModuleNameByProjectRootInsideRepository()
    {
        var repositoryRoot = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "PowerForge.Tests", Guid.NewGuid().ToString("N")));
        try
        {
            Directory.CreateDirectory(Path.Combine(repositoryRoot.FullName, ".git"));
            var firstRoot = Path.Combine(repositoryRoot.FullName, "src", "First");
            var secondRoot = Path.Combine(repositoryRoot.FullName, "src", "Second");
            const string moduleName = "TestModule";
            WriteMinimalModule(firstRoot, moduleName, "2.0.10");
            WriteMinimalModule(secondRoot, moduleName, "2.0.10");
            Directory.Delete(Path.Combine(firstRoot, ".git"), recursive: true);
            Directory.Delete(Path.Combine(secondRoot, ".git"), recursive: true);
            WriteSynchronizedProjectBuildConfig(firstRoot, "project.build.json", moduleName, publishNuGet: false);
            WriteSynchronizedProjectBuildConfig(secondRoot, "project.build.json", moduleName, publishNuGet: false);

            var runner = new ModulePipelineRunner(new NullLogger());
            var firstPlan = runner.Plan(CreateGalleryReleaseSpec(
                firstRoot,
                Path.Combine(repositoryRoot.FullName, "staging", "First"),
                moduleName));
            var secondPlan = runner.Plan(CreateGalleryReleaseSpec(
                secondRoot,
                Path.Combine(repositoryRoot.FullName, "staging", "Second"),
                moduleName));

            var firstPath = SynchronizedReleaseCheckpointStore.ResolveSynchronizedReleaseCheckpointPath(firstPlan);
            var secondPath = SynchronizedReleaseCheckpointStore.ResolveSynchronizedReleaseCheckpointPath(secondPlan);

            Assert.Equal(Path.GetDirectoryName(firstPath), Path.GetDirectoryName(secondPath));
            Assert.NotEqual(firstPath, secondPath, ModuleStatePathIdentity.Comparer);
            Assert.StartsWith($"{moduleName}-", Path.GetFileName(firstPath), StringComparison.OrdinalIgnoreCase);
            Assert.StartsWith($"{moduleName}-", Path.GetFileName(secondPath), StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            try { repositoryRoot.Delete(recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task Run_RejectsConcurrentCoordinatedReleaseForSameModuleAsync()
    {
        var root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "PowerForge.Tests", Guid.NewGuid().ToString("N")));
        var firstStagingPath = Path.Combine(Path.GetTempPath(), "PowerForge.Tests.Staging", Guid.NewGuid().ToString("N"));
        var secondStagingPath = Path.Combine(Path.GetTempPath(), "PowerForge.Tests.Staging", Guid.NewGuid().ToString("N"));
        using var enteredPackageBuild = new ManualResetEventSlim(false);
        using var releasePackageBuild = new ManualResetEventSlim(false);
        Task<ModulePipelineResult>? firstRun = null;
        try
        {
            const string moduleName = "TestModule";
            WriteMinimalModule(root.FullName, moduleName, "2.0.10");
            WriteSynchronizedProjectBuildConfig(root.FullName, "project.build.json", moduleName, publishNuGet: false);

            var firstRunner = CreateRunner(
                new FakeHostedOperations(new List<string>()),
                (request, configuration, configPath) =>
                {
                    enteredPackageBuild.Set();
                    if (!releasePackageBuild.Wait(TimeSpan.FromSeconds(10)))
                        throw new TimeoutException("Timed out waiting to complete the first package build.");
                    return CreateProjectBuildResult(
                        root.FullName,
                        moduleName,
                        "2.0.11",
                        Path.Combine(root.FullName, "Artifacts", "NuGet"),
                        request,
                        configPath,
                        includePackage: false);
                });
            firstRun = Task.Run(() => firstRunner.Run(
                CreateGalleryReleaseSpec(root.FullName, firstStagingPath, moduleName)));
            Assert.True(enteredPackageBuild.Wait(TimeSpan.FromSeconds(10)));

            var secondExecutorCalls = 0;
            var secondRunner = CreateRunner(
                new FakeHostedOperations(new List<string>()),
                (request, configuration, configPath) =>
                {
                    secondExecutorCalls++;
                    return CreateProjectBuildResult(
                        root.FullName,
                        moduleName,
                        "2.0.11",
                        Path.Combine(root.FullName, "Artifacts", "NuGet"),
                        request,
                        configPath,
                        includePackage: false);
                });
            var exception = Assert.Throws<InvalidOperationException>(() => secondRunner.Run(
                CreateGalleryReleaseSpec(root.FullName, secondStagingPath, moduleName)));

            Assert.Contains("already active", exception.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(0, secondExecutorCalls);
        }
        finally
        {
            releasePackageBuild.Set();
            if (firstRun is not null)
                await firstRun;
            try { root.Delete(recursive: true); } catch { }
            try { if (Directory.Exists(firstStagingPath)) Directory.Delete(firstStagingPath, recursive: true); } catch { }
            try { if (Directory.Exists(secondStagingPath)) Directory.Delete(secondStagingPath, recursive: true); } catch { }
        }
    }

    private static JsonObject WriteCompletedTemporaryCheckpoint(string checkpointPath)
    {
        var checkpoint = JsonNode.Parse(File.ReadAllText(checkpointPath))!.AsObject();
        var attempted = checkpoint["AttemptedOperations"]!.AsArray();
        var completed = new JsonArray();
        foreach (var operation in attempted)
            completed.Add(operation!.GetValue<string>());
        checkpoint["CompletedOperations"] = completed;
        File.WriteAllText(
            checkpointPath + ".tmp",
            checkpoint.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        return checkpoint;
    }
}
