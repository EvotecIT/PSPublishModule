using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace PowerForge.Tests;

[Trait("Category", "PowerShellCompilation")]
public sealed class PowerShellCompilationProjectWorkflowTests
{
    private static void VerifyWorkloadRecommendation(
        PowerShellCompilationProjectWorkflowService workflow, ProjectFixture fixture,
        PowerShellCompilationProjectArtifact artifact, string framework)
    {
        var testPath = Path.Combine(fixture.Root, ".powerforge", "test", artifact.Name + ".json");
        using var proof = JsonDocument.Parse(File.ReadAllText(testPath));
        var profile = new PowerShellCompilationWorkloadProfile
        {
            Workload = "generic-module-command",
            RuntimeIdentifier = OperatingSystem.IsWindows() ? "win-x64" : "linux-x64",
            TargetContractSha256 = proof.RootElement.GetProperty("targetContractSha256").GetString()!,
            ArtifactSetSha256 = proof.RootElement.GetProperty("artifactSetSha256").GetString()!,
            TestEvidenceSha256 = proof.RootElement.GetProperty("evidenceSha256").GetString()!,
            ReferenceHostVersions = new[] { framework == "net472" ? "5.1.26100.9818" : "7.6.11" },
            MatchedCases = 2,
            EmittedCases = 2,
            Timing = new[] { new PowerShellCompilationWorkloadTiming
            {
                WarmThroughputLowerBound = 1.02,
                FirstStartP95Milliseconds = 50,
                FirstStartBudgetMilliseconds = 100,
                WarmAllocationRatio = 0.97
            } }
        };

        var profilePath = Path.Combine(fixture.Root, ".powerforge", "workload.json");
        PowerShellCompilationProjectResult Recommend()
        {
            File.WriteAllText(profilePath, JsonSerializer.Serialize(profile, PowerShellCompilationProjectManifestService.JsonOptions));
            return workflow.Recommend(fixture.ProjectPath, null, new[] { artifact.Name }, profilePath);
        }

        string[] AssertAction(string expected)
        {
            var result = Recommend();
            var target = Assert.Single(result.Targets);
            Assert.True(result.Succeeded, target.Message);
            using var output = JsonDocument.Parse(File.ReadAllText(target.Path!));
            Assert.True(output.RootElement.GetProperty("action").GetString() == expected,
                $"Expected {expected}. {output.RootElement.GetRawText()}");
            return output.RootElement.GetProperty("reasons").EnumerateArray().Select(reason => reason.GetString()!).ToArray();
        }

        AssertAction("UseHybrid");
        var referenceHosts = profile.ReferenceHostVersions;
        profile.ReferenceHostVersions = new[] { framework == "net472" ? "5.1" : "7.6.0" };
        var wrongReference = Recommend();
        Assert.False(wrongReference.Succeeded);
        Assert.Contains("reference host", Assert.Single(wrongReference.Targets).Message, StringComparison.Ordinal);
        profile.ReferenceHostVersions = referenceHosts;
        profile.Timing[0].FirstStartP95Milliseconds = null;
        var incomplete = Recommend();
        Assert.False(incomplete.Succeeded);
        Assert.Contains("incomplete", Assert.Single(incomplete.Targets).Message, StringComparison.Ordinal);
        profile.Timing[0].FirstStartP95Milliseconds = 50;
        profile.Timing[0].WarmAllocationRatio = null;
        incomplete = Recommend();
        Assert.False(incomplete.Succeeded);
        Assert.Contains("incomplete", Assert.Single(incomplete.Targets).Message, StringComparison.Ordinal);
        profile.Timing[0].WarmAllocationRatio = 1.25;
        profile.Timing[0].FirstStartP95Milliseconds = 180;
        profile.Timing[0].WarmThroughputLowerBound = 0.30;
        var reasons = AssertAction("EvaluatePackage");
        Assert.Contains(reasons, reason => reason.Contains("0.3× source against a minimum of 0.9×", StringComparison.Ordinal));
        Assert.Contains(reasons, reason => reason.Contains("1.25× source against a maximum of 1.1×", StringComparison.Ordinal));
        Assert.Contains(reasons, reason => reason.Contains("180 ms against its 100 ms budget", StringComparison.Ordinal));
        profile.SkippedCases = 1;
        AssertAction("ResolveQualificationDifferences");
        profile.ArtifactSetSha256 = new string('0', 64);
        var invalid = Recommend();
        Assert.False(invalid.Succeeded);
        Assert.Contains("verified artifact set", Assert.Single(invalid.Targets).Message, StringComparison.Ordinal);
    }

    public static IEnumerable<object[]> ProjectModuleFrameworks()
    {
        yield return new object[] { "net10.0" };
        if (OperatingSystem.IsWindows()) yield return new object[] { "net472" };
    }

    [Fact]
    [Trait("Category", "PowerShellCompilerGate")]
    public void ProjectCreatePreservesAnExistingManifest()
    {
        using var fixture = ProjectFixture.Create(specialPath: true);
        var service = new PowerShellCompilationProjectManifestService();
        var target = PowerShellCompilationTargetContractService.Create(
            PowerShellCompilationArtifactKind.BinaryModule, PowerShellCompilationMode.Hybrid, "net10.0",
            runtimeIdentifier: null, selfContained: false, singleFile: false,
            PowerShellCompilationExecutableOptimization.None, explicitContract: true);
        var original = service.Create(fixture.ProjectPath, fixture.ManifestPath, "Original", target);
        service.Save(fixture.ProjectPath, original, overwrite: false);
        var originalBytes = File.ReadAllBytes(fixture.ProjectPath);
        var replacement = service.Create(fixture.ProjectPath, fixture.ManifestPath, "Replacement", target);

        Assert.ThrowsAny<IOException>(() => service.Save(fixture.ProjectPath, replacement, overwrite: false));

        Assert.Equal(originalBytes, File.ReadAllBytes(fixture.ProjectPath));
        Assert.Equal("Original", service.Load(fixture.ProjectPath).Name);
    }

    [Theory]
    [Trait("Category", "PowerShellCompilerGate")]
    [MemberData(nameof(ProjectModuleFrameworks))]
    public async Task ProjectWorkflow_UsesReviewedLocksOfflineEnvironmentAndQualifiedPackage(string framework)
    {
        using var fixture = ProjectFixture.Create(specialPath: true, advancedFunction: true);
        var manifestService = new PowerShellCompilationProjectManifestService();
        var target = PowerShellCompilationTargetContractService.Create(
            PowerShellCompilationArtifactKind.BinaryModule,
            PowerShellCompilationMode.Hybrid,
            framework,
            runtimeIdentifier: null,
            selfContained: false,
            singleFile: false,
            PowerShellCompilationExecutableOptimization.None,
            explicitContract: true);
        var manifest = manifestService.Create(fixture.ProjectPath, fixture.ManifestPath, "GenericProject", target);
        var artifact = Assert.Single(manifest.Artifacts);
        artifact.ArtifactName = "Generic Name";
        manifestService.Save(fixture.ProjectPath, manifest);
        Assert.Equal("Generic_Name", Assert.Single(manifestService.Load(fixture.ProjectPath).Artifacts).ArtifactName);
        var workflow = new PowerShellCompilationProjectWorkflowService();

        Assert.True(workflow.Analyze(fixture.ProjectPath).Succeeded);
        Assert.True(workflow.Explain(fixture.ProjectPath).Succeeded);
        Assert.True(workflow.Recommend(fixture.ProjectPath).Succeeded);
        Assert.True(workflow.Lock(fixture.ProjectPath).Succeeded);
        var acquired = workflow.Restore(fixture.ProjectPath);
        Assert.True(acquired.Succeeded, string.Join(Environment.NewLine, acquired.Targets.Select(static result => result.Message)));
        var offline = workflow.Restore(fixture.ProjectPath, offline: true);
        Assert.True(offline.Succeeded, string.Join(Environment.NewLine, offline.Targets.Select(static result => result.Message)));
        var build = workflow.Build(fixture.ProjectPath);
        Assert.True(build.Succeeded, string.Join(Environment.NewLine, build.Targets.Select(static result => result.Message)));
        Assert.Equal("Generic_Name.psd1", Path.GetFileName(Assert.Single(build.Targets).Path));
        var debugPlan = workflow.CreateDebugPlan(fixture.ProjectPath);
        Assert.Equal("BinaryModule", debugPlan.ArtifactKind);
        Assert.Equal(Assert.Single(build.Targets).Path, debugPlan.ArtifactPath);
        var mappedSource = Assert.Single(debugPlan.SourceFileMap);
        Assert.Equal(Path.Combine(fixture.Root, "Generic.psm1"), mappedSource.Value);
        Assert.StartsWith("/_/src/", mappedSource.Key, StringComparison.Ordinal);
        var environmentAfterBuild = JsonSerializer.Deserialize<PowerShellCompilationProjectEnvironment>(
            File.ReadAllText(Path.Combine(fixture.Root, ".powerforge", "environment", "environment.json")),
            PowerShellCompilationProjectManifestService.JsonOptions)!;
        var builtManifest = JsonSerializer.Deserialize<PowerShellCompilationArtifactManifest>(
            File.ReadAllText(Path.Combine(
                fixture.Root,
                Assert.Single(manifest.Artifacts).OutputDirectory.Replace('/', Path.DirectorySeparatorChar),
                "Generic_Name.powerforge-compilation.json")),
            PowerShellCompilationProjectManifestService.JsonOptions)!;
        Assert.Equal("Generic_Name", builtManifest.ArtifactName);
        Assert.Equal(Assert.Single(environmentAfterBuild.ResolvedLocks).Sha256, builtManifest.ResolvedPackageLockSha256);
        var prematurePack = workflow.Pack(fixture.ProjectPath);
        Assert.False(prematurePack.Succeeded);
        Assert.Contains("project test", Assert.Single(prematurePack.Targets).Message, StringComparison.OrdinalIgnoreCase);
        var tested = workflow.Test(fixture.ProjectPath);
        Assert.True(tested.Succeeded, string.Join(Environment.NewLine, tested.Targets.Select(static result => result.Message)));
        VerifyWorkloadRecommendation(workflow, fixture, artifact, framework);
        var diagnosed = workflow.Diagnose(fixture.ProjectPath);
        Assert.True(diagnosed.Succeeded, string.Join(Environment.NewLine, diagnosed.Targets.Select(static result => result.Message)));
        var pack = workflow.Pack(fixture.ProjectPath);
        Assert.True(pack.Succeeded);
        var packagePath = Assert.Single(pack.Targets).Path!;
        Assert.Equal("GenericProject." + artifact.Name + ".zip", Path.GetFileName(packagePath));
        var packageHash = PowerShellCompilationProjectManifestService.ComputeSha256(packagePath);
        var repeatedPack = workflow.Pack(fixture.ProjectPath);
        Assert.True(repeatedPack.Succeeded);
        Assert.Equal(packageHash, PowerShellCompilationProjectManifestService.ComputeSha256(Assert.Single(repeatedPack.Targets).Path!));
        var install = workflow.Install(fixture.ProjectPath);
        Assert.True(install.Succeeded, string.Join(Environment.NewLine, install.Targets.Select(static result => result.Message)));
        var installRoot = Assert.Single(install.Targets).Path!;
        var installDirectory = new DirectoryInfo(installRoot);
        Assert.Equal(43, installDirectory.Name.Length);
        using (var qualifiedArchive = ZipFile.OpenRead(packagePath))
        using (var descriptor = JsonDocument.Parse(qualifiedArchive.GetEntry("powerforge-package.json")!.Open()))
            Assert.Equal(
                PowerShellCompilationProjectWorkflowService.ComputeQualifiedInstallationIdentity(
                    Assert.Single(manifest.Artifacts).Target.ContractSha256,
                    descriptor.RootElement.GetProperty("artifactSetSha256").GetString()!,
                    PowerShellCompilationProjectManifestService.ComputeSha256(Path.Combine(installRoot, "powerforge-package.json"))),
                installDirectory.Name,
                ignoreCase: true);
        var repeatedInstall = workflow.Install(fixture.ProjectPath);
        Assert.True(repeatedInstall.Succeeded, string.Join(Environment.NewLine, repeatedInstall.Targets.Select(static result => result.Message)));
        var installedManifest = Path.Combine(installRoot, "artifact", Path.GetRelativePath(
            Path.Combine(fixture.Root, artifact.OutputDirectory), Assert.Single(build.Targets).Path!));
        var host = framework == "net472"
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "WindowsPowerShell", "v1.0", "powershell.exe")
            : "pwsh";
        var import = await new ProcessRunner().RunAsync(new ProcessRunRequest(
            host,
            Path.GetDirectoryName(installedManifest)!,
            new[]
            {
                "-NoProfile", "-NonInteractive", "-Command",
                "$ErrorActionPreference='Stop'; $env:PSModulePath=[IO.Path]::Combine($PSHOME,'Modules'); $module=Import-Module -Name '" + installedManifest.Replace("'", "''") +
                "' -Force -PassThru; @($module.Name,(Get-Command 'Generic_Name\\Get-GenericValue').ModuleName,(& 'Generic_Name\\Get-GenericValue')) | ConvertTo-Json -Compress"
            },
            TimeSpan.FromMinutes(2)));
        Assert.True(import.Succeeded, import.StdOut + Environment.NewLine + import.StdErr);
        using (var imported = JsonDocument.Parse(import.StdOut))
        {
            Assert.Equal("Generic_Name", imported.RootElement[0].GetString());
            Assert.Equal("Generic_Name", imported.RootElement[1].GetString());
            Assert.Equal(42, imported.RootElement[2].GetInt32());
        }

        using (var archive = ZipFile.OpenRead(packagePath))
        {
            Assert.Contains(archive.Entries, static entry => entry.FullName == "powerforge-package.json");
            Assert.Contains(archive.Entries, static entry => entry.FullName.EndsWith(".powerforge-sbom.cdx.json", StringComparison.Ordinal));
            Assert.Contains(archive.Entries, static entry => entry.FullName.EndsWith(".powerforge-provenance.json", StringComparison.Ordinal));
            Assert.All(archive.Entries, static entry => Assert.Equal(new DateTime(2000, 1, 1, 0, 0, 0), entry.LastWriteTime.DateTime));
        }

        File.AppendAllText(Path.Combine(Assert.Single(install.Targets).Path!, "powerforge-package.json"), "tamper");
        var tamperedInstall = workflow.Install(fixture.ProjectPath);
        Assert.False(tamperedInstall.Succeeded);
        Assert.Contains("differs", Assert.Single(tamperedInstall.Targets).Message, StringComparison.OrdinalIgnoreCase);

        Directory.Delete(Assert.Single(install.Targets).Path!, recursive: true);
        Assert.True(workflow.Pack(fixture.ProjectPath).Succeeded);
        using (var update = ZipFile.Open(packagePath, ZipArchiveMode.Update))
        using (var writer = new StreamWriter(update.CreateEntry("artifact/unexpected.txt").Open()))
            writer.Write("tamper");
        var tamperedPackage = workflow.Install(fixture.ProjectPath);
        Assert.False(tamperedPackage.Succeeded);
        Assert.Contains("inventory", Assert.Single(tamperedPackage.Targets).Message, StringComparison.OrdinalIgnoreCase);

        var environmentPath = Path.Combine(fixture.Root, ".powerforge", "environment", "environment.json");
        var environment = JsonSerializer.Deserialize<PowerShellCompilationProjectEnvironment>(
            File.ReadAllText(environmentPath),
            PowerShellCompilationProjectManifestService.JsonOptions)!;
        var package = Assert.Single(environment.Packages, static item => item.Id.Equals("System.Collections.Immutable", StringComparison.OrdinalIgnoreCase));
        var packageRoot = Path.Combine(environment.PackageRoot, package.Id.ToLowerInvariant(), package.Version.ToLowerInvariant());
        var nuGetPackagePath = Path.Combine(packageRoot, package.Id.ToLowerInvariant() + "." + package.Version.ToLowerInvariant() + ".nupkg");
        var archiveHashPath = nuGetPackagePath + ".sha512";
        var originalArchive = File.ReadAllBytes(nuGetPackagePath);
        var originalArchiveHash = File.ReadAllText(archiveHashPath);
        try
        {
            using (var archive = ZipFile.Open(nuGetPackagePath, ZipArchiveMode.Update))
            using (var writer = new StreamWriter(archive.CreateEntry("unreviewed-content.bin").Open()))
                writer.Write("mutable sidecars must not authenticate altered package content");
            using var hash = SHA512.Create();
            File.WriteAllText(archiveHashPath, Convert.ToBase64String(hash.ComputeHash(File.ReadAllBytes(nuGetPackagePath))));
            var firstAcquisition = new PowerShellCompilationProjectPackage
            {
                Id = package.Id,
                Version = package.Version,
                ContentHash = package.ContentHash
            };
            var canonicalException = Assert.Throws<InvalidDataException>(() =>
                PowerShellCompilationNuGetPackageVerifier.Verify(environment.PackageRoot, firstAcquisition));
            Assert.Contains("reviewed NuGet content hash", canonicalException.Message, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            File.WriteAllBytes(nuGetPackagePath, originalArchive);
            File.WriteAllText(archiveHashPath, originalArchiveHash);
        }
        var extractedFile = Directory.EnumerateFiles(packageRoot, "*", SearchOption.AllDirectories)
            .First(path => !path.EndsWith(".nupkg", StringComparison.OrdinalIgnoreCase) &&
                           !path.EndsWith(".nupkg.sha512", StringComparison.OrdinalIgnoreCase) &&
                           !Path.GetFileName(path).Equals(".nupkg.metadata", StringComparison.OrdinalIgnoreCase));
        File.AppendAllText(extractedFile, "tamper");
        var environmentException = Assert.Throws<InvalidDataException>(() => workflow.Build(fixture.ProjectPath));
        Assert.Contains("extracted package payload", environmentException.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ProjectTestRejectsEditedReceiptAndPackRejectsPostBuildPayload()
    {
        using var fixture = ProjectFixture.Create();
        var service = new PowerShellCompilationProjectManifestService();
        var target = PowerShellCompilationTargetContractService.Create(
            PowerShellCompilationArtifactKind.BinaryModule,
            PowerShellCompilationMode.Hybrid,
            "net10.0",
            null,
            false,
            false,
            PowerShellCompilationExecutableOptimization.None,
            explicitContract: true);
        var manifest = service.Create(fixture.ProjectPath, fixture.ManifestPath, "ReceiptProject", target);
        service.Save(fixture.ProjectPath, manifest);
        var workflow = new PowerShellCompilationProjectWorkflowService();
        Assert.True(workflow.Lock(fixture.ProjectPath).Succeeded);
        Assert.True(workflow.Restore(fixture.ProjectPath).Succeeded);
        Assert.True(workflow.Build(fixture.ProjectPath).Succeeded);

        var targetName = Assert.Single(manifest.Artifacts).Name;
        var receiptPath = Path.Combine(fixture.Root, ".powerforge", "build", targetName + ".json");
        var originalReceipt = File.ReadAllText(receiptPath);
        var edited = JsonNode.Parse(originalReceipt)!.AsObject();
        edited["artifactPath"] = Environment.ProcessPath;
        File.WriteAllText(receiptPath, edited.ToJsonString(PowerShellCompilationProjectManifestService.JsonOptions));
        var redirected = workflow.Test(fixture.ProjectPath);
        Assert.False(redirected.Succeeded);
        Assert.Contains("primary path", Assert.Single(redirected.Targets).Message, StringComparison.OrdinalIgnoreCase);
        Assert.Throws<InvalidDataException>(() => workflow.CreateDebugPlan(fixture.ProjectPath));

        File.WriteAllText(receiptPath, originalReceipt);
        Assert.True(workflow.Test(fixture.ProjectPath).Succeeded);
        var outputRoot = Path.Combine(fixture.Root, Assert.Single(manifest.Artifacts).OutputDirectory.Replace('/', Path.DirectorySeparatorChar));
        var unexpectedPath = Path.Combine(outputRoot, "unexpected.txt");
        File.WriteAllText(unexpectedPath, "post-build mutation");
        var pack = workflow.Pack(fixture.ProjectPath);
        Assert.False(pack.Succeeded);
        Assert.Contains("inventory differs", Assert.Single(pack.Targets).Message, StringComparison.OrdinalIgnoreCase);
        Assert.Throws<InvalidDataException>(() => workflow.CreateDebugPlan(fixture.ProjectPath));
        File.Delete(unexpectedPath);
        File.AppendAllText(Path.Combine(fixture.Root, "Generic.psm1"), "\n# changed after build");
        Assert.Throws<InvalidDataException>(() => workflow.CreateDebugPlan(fixture.ProjectPath));
    }

    [Fact]
    [Trait("Category", "PowerShellCompilerGate")]
    public void ProjectRecommend_KeepsThePowerShellHostOfAQualifiedStrictModule()
    {
        using var fixture = ProjectFixture.Create(advancedFunction: true);
        var service = new PowerShellCompilationProjectManifestService();
        var target = PowerShellCompilationTargetContractService.Create(
            PowerShellCompilationArtifactKind.BinaryModule, PowerShellCompilationMode.Strict,
            "net10.0", null, false, false, PowerShellCompilationExecutableOptimization.None, explicitContract: true);
        var manifest = service.Create(fixture.ProjectPath, fixture.ManifestPath, "StrictModule", target);
        service.Save(fixture.ProjectPath, manifest);
        var workflow = new PowerShellCompilationProjectWorkflowService();
        foreach (var step in new Func<PowerShellCompilationProjectResult>[]
                 {
                     () => workflow.Lock(fixture.ProjectPath), () => workflow.Restore(fixture.ProjectPath),
                     () => workflow.Build(fixture.ProjectPath), () => workflow.Test(fixture.ProjectPath)
                 })
        {
            var result = step();
            Assert.True(result.Succeeded, string.Join(Environment.NewLine, result.Targets.Select(static item => item.Message)));
        }
        var artifact = Assert.Single(manifest.Artifacts);
        using var proof = JsonDocument.Parse(File.ReadAllText(Path.Combine(fixture.Root, ".powerforge", "test", artifact.Name + ".json")));
        var profilePath = Path.Combine(fixture.Root, ".powerforge", "workload.json");
        File.WriteAllText(profilePath, JsonSerializer.Serialize(new PowerShellCompilationWorkloadProfile
        {
            Workload = "strict-module-command",
            RuntimeIdentifier = OperatingSystem.IsWindows() ? "win-x64" : "linux-x64",
            TargetContractSha256 = proof.RootElement.GetProperty("targetContractSha256").GetString()!,
            ArtifactSetSha256 = proof.RootElement.GetProperty("artifactSetSha256").GetString()!,
            TestEvidenceSha256 = proof.RootElement.GetProperty("evidenceSha256").GetString()!,
            ReferenceHostVersions = new[] { "7.6.11" },
            MatchedCases = 1,
            EmittedCases = 1
        }, PowerShellCompilationProjectManifestService.JsonOptions));

        var recommended = workflow.Recommend(fixture.ProjectPath, null, new[] { artifact.Name }, profilePath);

        var advice = Assert.Single(recommended.Targets);
        Assert.True(recommended.Succeeded, advice.Message);
        using var output = JsonDocument.Parse(File.ReadAllText(advice.Path!));
        Assert.True(output.RootElement.GetProperty("action").GetString() == "UseStrictModule", output.RootElement.GetRawText());
    }

    [Fact]
    public void ProjectManifestRejectsLinkedGeneratedStateRoot()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var fixture = ProjectFixture.Create();
        var service = new PowerShellCompilationProjectManifestService();
        var target = PowerShellCompilationTargetContractService.Create(
            PowerShellCompilationArtifactKind.BinaryModule,
            PowerShellCompilationMode.Hybrid,
            "net10.0",
            null,
            false,
            false,
            PowerShellCompilationExecutableOptimization.None,
            explicitContract: true);
        var manifest = service.Create(fixture.ProjectPath, fixture.ManifestPath, "LinkedProject", target);
        service.Save(fixture.ProjectPath, manifest);
        var outside = Path.Combine(Path.GetTempPath(), "PowerForgeProjectOutside", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(outside);
        var link = Path.Combine(fixture.Root, ".powerforge");
        try
        {
            Directory.CreateSymbolicLink(link, outside);
            var exception = Assert.Throws<InvalidOperationException>(() => new PowerShellCompilationProjectWorkflowService().Analyze(fixture.ProjectPath));
            Assert.Contains("symbolic link or junction", exception.Message, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            try { if (Directory.Exists(link)) Directory.Delete(link); } catch { }
            try { Directory.Delete(outside, recursive: true); } catch { }
        }
    }

    [Fact]
    public void ProjectBuild_FailsWhenManifestChangesAfterEnvironmentAcquisition()
    {
        using var fixture = ProjectFixture.Create();
        var service = new PowerShellCompilationProjectManifestService();
        var target = PowerShellCompilationTargetContractService.Create(
            PowerShellCompilationArtifactKind.BinaryModule,
            PowerShellCompilationMode.Hybrid,
            "net10.0",
            null,
            false,
            false,
            PowerShellCompilationExecutableOptimization.None,
            explicitContract: true);
        var manifest = service.Create(fixture.ProjectPath, fixture.ManifestPath, "DriftProject", target);
        service.Save(fixture.ProjectPath, manifest);
        var workflow = new PowerShellCompilationProjectWorkflowService();
        Assert.True(workflow.Lock(fixture.ProjectPath).Succeeded);
        var restored = workflow.Restore(fixture.ProjectPath);
        Assert.True(restored.Succeeded, string.Join(Environment.NewLine, restored.Targets.Select(static result => result.Message)));

        manifest.Diagnostics.RecommendedFailureBundleRetentionDays = 11;
        service.Save(fixture.ProjectPath, manifest);

        var exception = Assert.Throws<InvalidOperationException>(() => workflow.Build(fixture.ProjectPath));
        Assert.Contains("different project-manifest revision", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ProjectManifest_RejectsDuplicateExactArtifactVariants()
    {
        using var fixture = ProjectFixture.Create();
        var service = new PowerShellCompilationProjectManifestService();
        var target = PowerShellCompilationTargetContractService.Create(
            PowerShellCompilationArtifactKind.BinaryModule,
            PowerShellCompilationMode.Hybrid,
            "net10.0",
            null,
            false,
            false,
            PowerShellCompilationExecutableOptimization.None,
            explicitContract: true);
        var manifest = service.Create(fixture.ProjectPath, fixture.ManifestPath, "DuplicateProject", target);
        manifest.Artifacts = manifest.Artifacts.Concat(new[]
        {
            new PowerShellCompilationProjectArtifact
            {
                Name = "duplicate",
                Target = target,
                OutputDirectory = "artifacts/duplicate",
                DependencyLock = ".powerforge/locks/duplicate.lock.json"
            }
        }).ToArray();

        var exception = Assert.Throws<InvalidDataException>(() => service.Save(fixture.ProjectPath, manifest));
        Assert.Contains("duplicates another exact artifact variant", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ProjectManifest_MigratesLegacyNet472TargetWithProjectSemanticProfile()
    {
        using var fixture = ProjectFixture.Create();
        var target = PowerShellCompilationTargetContractService.Create(
            PowerShellCompilationArtifactKind.BinaryModule,
            PowerShellCompilationMode.Hybrid,
            "net472",
            null,
            false,
            false,
            PowerShellCompilationExecutableOptimization.None,
            explicitContract: true);
        target.SchemaVersion = 2;
        target.ContractSha256 = PowerShellCompilationTargetContractService.ComputeSha256(target);
        var manifest = new PowerShellCompilationProjectManifest
        {
            SchemaVersion = 1,
            Name = "LegacyDesktopProject",
            SemanticProfileId = PowerShellCompilationSemanticOracleCatalog.PowerShell76ProfileId,
            Sources = new[] { Path.GetFileName(fixture.ManifestPath) },
            Artifacts = new[]
            {
                new PowerShellCompilationProjectArtifact
                {
                    Name = "legacy-net472",
                    Target = target,
                    OutputDirectory = "artifacts/legacy-net472",
                    DependencyLock = ".powerforge/locks/legacy-net472.lock.json"
                }
            }
        };
        File.WriteAllText(
            fixture.ProjectPath,
            JsonSerializer.Serialize(manifest, PowerShellCompilationProjectManifestService.JsonOptions));

        var loaded = new PowerShellCompilationProjectManifestService().Load(fixture.ProjectPath);

        Assert.Equal(PowerShellCompilationSemanticOracleCatalog.PowerShell76ProfileId, loaded.SemanticProfileId);
        var migratedTarget = Assert.Single(loaded.Artifacts).Target;
        Assert.Equal(3, migratedTarget.SchemaVersion);
        Assert.Equal(PowerShellCompilationSemanticOracleCatalog.PowerShell76ProfileId, migratedTarget.SemanticProfileId);
        Assert.Equal(PowerShellCompilationTargetContractService.ComputeSha256(migratedTarget), migratedTarget.ContractSha256);
    }

    [Fact]
    public void ProjectManifest_ArtifactNamesPreserveDefaultsAndDistinctVariantPackages()
    {
        using var fixture = ProjectFixture.Create();
        var service = new PowerShellCompilationProjectManifestService();
        var target = PowerShellCompilationTargetContractService.Create(
            PowerShellCompilationArtifactKind.BinaryModule, PowerShellCompilationMode.Hybrid,
            "net10.0", null, false, false, PowerShellCompilationExecutableOptimization.None, explicitContract: true);
        var manifest = service.Create(fixture.ProjectPath, fixture.ManifestPath, "Names", target);
        var artifact = Assert.Single(manifest.Artifacts);
        Assert.Null(artifact.ArtifactName);
        service.Save(fixture.ProjectPath, manifest);
        var loadedDefault = Assert.Single(service.Load(fixture.ProjectPath).Artifacts);
        Assert.Null(loadedDefault.ArtifactName);
        Assert.Equal("Names." + artifact.Name, PowerShellCompilationProjectWorkflowService.GetPackageName(manifest, loadedDefault));

        artifact.ArtifactName = " Generic Name ";
        manifest.Artifacts = new[]
        {
            artifact,
            new PowerShellCompilationProjectArtifact
            {
                Name = "strict",
                ArtifactName = "Generic_Name",
                Target = PowerShellCompilationTargetContractService.Create(
                    PowerShellCompilationArtifactKind.BinaryModule, PowerShellCompilationMode.Strict,
                    "net10.0", null, false, false, PowerShellCompilationExecutableOptimization.None, explicitContract: true),
                OutputDirectory = "artifacts/strict",
                DependencyLock = ".powerforge/locks/strict.lock.json"
            }
        };
        service.Save(fixture.ProjectPath, manifest);
        var loaded = service.Load(fixture.ProjectPath);
        Assert.All(loaded.Artifacts, static variant => Assert.Equal("Generic_Name", variant.ArtifactName));
        Assert.Equal(2, loaded.Artifacts.Select(variant =>
            PowerShellCompilationProjectWorkflowService.GetPackageName(loaded, variant)).Distinct(StringComparer.Ordinal).Count());
        Assert.Equal("Names.strict", PowerShellCompilationProjectWorkflowService.GetPackageName(loaded, loaded.Artifacts[1]));
    }

    [Theory]
    [InlineData("Generic", "Generic")]
    [InlineData("My Module", "My_Module")]
    [InlineData("Łódź-v1_2.3", "Łódź-v1_2.3")]
    [InlineData("One's Module", "One_s_Module")]
    public void ProjectManifest_ArtifactNameUsesTheBuilderCanonicalBasename(string authoredName, string expectedName)
    {
        using var fixture = ProjectFixture.Create();
        var service = new PowerShellCompilationProjectManifestService();
        var target = PowerShellCompilationTargetContractService.Create(
            PowerShellCompilationArtifactKind.BinaryModule, PowerShellCompilationMode.Hybrid,
            "net10.0", null, false, false, PowerShellCompilationExecutableOptimization.None, explicitContract: true);
        var manifest = service.Create(fixture.ProjectPath, fixture.ManifestPath, "Names", target);
        Assert.Single(manifest.Artifacts).ArtifactName = authoredName;

        service.Save(fixture.ProjectPath, manifest);
        var loaded = service.Load(fixture.ProjectPath);
        var artifact = Assert.Single(loaded.Artifacts);

        Assert.Equal(expectedName, artifact.ArtifactName);
        Assert.Equal(expectedName, PowerShellCompilationArtifactName.ResolveProjectArtifactName(loaded, artifact));
        Assert.Equal(expectedName, PowerShellCompilationArtifactName.Normalize(authoredName, nameof(authoredName)));
    }

    [Fact]
    public void ProjectManifest_DefaultArtifactNameNormalizesWithoutChangingProjectOrTargetLookupNames()
    {
        using var fixture = ProjectFixture.Create();
        var service = new PowerShellCompilationProjectManifestService();
        var target = PowerShellCompilationTargetContractService.Create(
            PowerShellCompilationArtifactKind.BinaryModule, PowerShellCompilationMode.Hybrid,
            "net10.0", null, false, false, PowerShellCompilationExecutableOptimization.None, explicitContract: true);
        var manifest = service.Create(fixture.ProjectPath, fixture.ManifestPath, "My Project", target);
        Assert.Single(manifest.Artifacts).Name = "module target";

        service.Save(fixture.ProjectPath, manifest);
        var loaded = service.Load(fixture.ProjectPath);
        var artifact = Assert.Single(loaded.Artifacts);

        Assert.Equal("My Project", loaded.Name);
        Assert.Equal("module target", artifact.Name);
        Assert.Null(artifact.ArtifactName);
        Assert.Equal("My_Project.module_target", PowerShellCompilationArtifactName.ResolveProjectArtifactName(loaded, artifact));
        Assert.Equal("My Project.module target", PowerShellCompilationProjectWorkflowService.GetPackageName(loaded, artifact));
    }

    [Theory]
    [InlineData("My Module", "My_Module", "artifacts/shared", "artifacts/shared")]
    [InlineData("Generic", "Generic", "artifacts/shared", "artifacts/child/../shared")]
    [InlineData(null, null, "artifacts/shared", "artifacts/shared")]
    [InlineData("First", "Second", "artifacts/shared", "artifacts/shared")]
    [InlineData("First", "Second", "artifacts/shared", "artifacts/shared/nested")]
    [InlineData("First", "Second", "artifacts/shared/nested", "artifacts/shared")]
    public void ProjectManifest_RejectsOverlappingArtifactOutputDirectoriesBeforeWorkflowWrites(
        string? firstName, string? secondName, string firstOutput, string secondOutput)
    {
        using var fixture = ProjectFixture.Create();
        var service = new PowerShellCompilationProjectManifestService();
        var manifest = CreateOutputVariantManifest(fixture, firstName, secondName, firstOutput, secondOutput);
        var first = manifest.Artifacts[0];
        var second = manifest.Artifacts[1];
        manifest.Artifacts = new[] { first };
        service.Save(fixture.ProjectPath, manifest);
        var originalProject = File.ReadAllBytes(fixture.ProjectPath);
        manifest.Artifacts = new[] { first, second };

        var exception = Assert.Throws<InvalidDataException>(() => service.Save(fixture.ProjectPath, manifest));

        Assert.Contains("module target", exception.Message, StringComparison.Ordinal);
        Assert.Contains("module_target", exception.Message, StringComparison.Ordinal);
        Assert.Contains("overlapping output directories", exception.Message, StringComparison.Ordinal);
        Assert.Contains("Each target requires a separate artifact output directory", exception.Message, StringComparison.Ordinal);
        Assert.Equal(originalProject, File.ReadAllBytes(fixture.ProjectPath));
        Assert.False(Directory.Exists(Path.Combine(fixture.Root, "artifacts")));
        Assert.False(Directory.Exists(Path.Combine(fixture.Root, ".powerforge")));

        File.WriteAllText(fixture.ProjectPath, JsonSerializer.Serialize(
            manifest, PowerShellCompilationProjectManifestService.JsonOptions));
        Assert.Throws<InvalidDataException>(() => service.Load(fixture.ProjectPath));
        Assert.Throws<InvalidDataException>(() => service.Load(fixture.ProjectPath, requireInputs: false));
        Assert.Throws<InvalidDataException>(() => new PowerShellCompilationProjectWorkflowService().Build(fixture.ProjectPath));
        Assert.False(Directory.Exists(Path.Combine(fixture.Root, "artifacts")));
        Assert.False(Directory.Exists(Path.Combine(fixture.Root, ".powerforge")));
    }

    [Theory]
    [InlineData("artifacts/shared", "ARTIFACTS/SHARED")]
    [InlineData("artifacts/shared", "artifacts/shared-other")]
    public void ProjectManifest_ArtifactOutputDirectoriesFollowFileSystemCaseSemantics(
        string firstOutput, string secondOutput)
    {
        using var fixture = ProjectFixture.Create();
        var service = new PowerShellCompilationProjectManifestService();
        var manifest = CreateOutputVariantManifest(fixture, "Generic", "Generic", firstOutput, secondOutput);
        var firstDirectory = Path.Combine(fixture.Root, firstOutput.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(firstDirectory);
        var firstFile = Path.Combine(firstDirectory, "Generic.dll");
        File.WriteAllText(firstFile, "pre-existing artifact payload");
        var secondDirectory = Path.Combine(fixture.Root, secondOutput.Replace('/', Path.DirectorySeparatorChar));
        var sameFileSystemIdentity = Directory.Exists(secondDirectory);

        if (sameFileSystemIdentity)
        {
            var exception = Assert.Throws<InvalidDataException>(() => service.Save(fixture.ProjectPath, manifest));
            Assert.Contains("overlapping output directories", exception.Message, StringComparison.Ordinal);
            Assert.False(File.Exists(fixture.ProjectPath));
        }
        else
        {
            service.Save(fixture.ProjectPath, manifest);
            Assert.Equal(2, service.Load(fixture.ProjectPath).Artifacts.Length);
        }
        Assert.Equal("pre-existing artifact payload", File.ReadAllText(firstFile));
    }

    private static PowerShellCompilationProjectManifest CreateOutputVariantManifest(
        ProjectFixture fixture, string? firstName, string? secondName, string firstOutput, string secondOutput)
    {
        var service = new PowerShellCompilationProjectManifestService();
        var target = PowerShellCompilationTargetContractService.Create(
            PowerShellCompilationArtifactKind.BinaryModule, PowerShellCompilationMode.Hybrid,
            "net10.0", null, false, false, PowerShellCompilationExecutableOptimization.None, explicitContract: true);
        var manifest = service.Create(fixture.ProjectPath, fixture.ManifestPath, "Names", target);
        var first = Assert.Single(manifest.Artifacts);
        first.Name = "module target";
        first.ArtifactName = firstName;
        first.OutputDirectory = firstOutput;
        manifest.Artifacts = new[]
        {
            first,
            new PowerShellCompilationProjectArtifact
            {
                Name = "module_target",
                ArtifactName = secondName,
                Target = PowerShellCompilationTargetContractService.Create(
                    PowerShellCompilationArtifactKind.BinaryModule, PowerShellCompilationMode.Strict,
                    "net10.0", null, false, false, PowerShellCompilationExecutableOptimization.None, explicitContract: true),
                OutputDirectory = secondOutput,
                DependencyLock = ".powerforge/locks/strict.lock.json"
            }
        };
        return manifest;
    }

    [Theory]
    [InlineData("CON")]
    [InlineData("NUL.txt")]
    [InlineData("Name.")]
    [InlineData("Name.dll")]
    [InlineData(".name.artifact-publish.lock")]
    public void ProjectManifest_ArtifactNameRejectsReservedPublicationBasenamesBeforeSaving(string artifactName)
    {
        using var fixture = ProjectFixture.Create();
        var service = new PowerShellCompilationProjectManifestService();
        var target = PowerShellCompilationTargetContractService.Create(
            PowerShellCompilationArtifactKind.BinaryModule, PowerShellCompilationMode.Hybrid,
            "net10.0", null, false, false, PowerShellCompilationExecutableOptimization.None, explicitContract: true);
        var manifest = service.Create(fixture.ProjectPath, fixture.ManifestPath, "Names", target);
        Assert.Single(manifest.Artifacts).ArtifactName = artifactName;

        var exception = Assert.Throws<InvalidDataException>(() => service.Save(fixture.ProjectPath, manifest));

        Assert.Contains("artifact name", exception.Message, StringComparison.OrdinalIgnoreCase);
        Assert.False(File.Exists(fixture.ProjectPath));
    }

    [Theory]
    [InlineData("CON", "module")]
    [InlineData("Names", "module.dll")]
    [InlineData(".names", "artifact-publish.lock")]
    public void ProjectManifest_DefaultArtifactNameRejectsReservedPublicationBasenamesBeforeSaving(string projectName, string targetName)
    {
        using var fixture = ProjectFixture.Create();
        var service = new PowerShellCompilationProjectManifestService();
        var target = PowerShellCompilationTargetContractService.Create(
            PowerShellCompilationArtifactKind.BinaryModule, PowerShellCompilationMode.Hybrid,
            "net10.0", null, false, false, PowerShellCompilationExecutableOptimization.None, explicitContract: true);
        var manifest = service.Create(fixture.ProjectPath, fixture.ManifestPath, "Names", target);
        manifest.Name = projectName;
        Assert.Single(manifest.Artifacts).Name = targetName;

        var exception = Assert.Throws<InvalidDataException>(() => service.Save(fixture.ProjectPath, manifest));

        Assert.Contains("artifact name", exception.Message, StringComparison.OrdinalIgnoreCase);
        Assert.False(File.Exists(fixture.ProjectPath));
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData(".")]
    [InlineData("..")]
    [InlineData("../escape")]
    [InlineData("nested/name")]
    [InlineData("nested\\name")]
    [InlineData("bad\0name")]
    public void ProjectManifest_ArtifactNameRejectsInvalidPortableBasenames(string artifactName)
    {
        using var fixture = ProjectFixture.Create();
        var service = new PowerShellCompilationProjectManifestService();
        var target = PowerShellCompilationTargetContractService.Create(
            PowerShellCompilationArtifactKind.BinaryModule, PowerShellCompilationMode.Hybrid,
            "net10.0", null, false, false, PowerShellCompilationExecutableOptimization.None, explicitContract: true);
        var manifest = service.Create(fixture.ProjectPath, fixture.ManifestPath, "Names", target);
        Assert.Single(manifest.Artifacts).ArtifactName = artifactName;

        var exception = Assert.Throws<InvalidDataException>(() => service.Save(fixture.ProjectPath, manifest));

        Assert.Contains("artifact name", exception.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("portable identifier", exception.Message, StringComparison.OrdinalIgnoreCase);
        Assert.False(File.Exists(fixture.ProjectPath));
    }

    private sealed class ProjectFixture : IDisposable
    {
        private ProjectFixture(string root, string projectPath, string manifestPath)
        {
            Root = root;
            ProjectPath = projectPath;
            ManifestPath = manifestPath;
        }

        internal string Root { get; }
        internal string ProjectPath { get; }
        internal string ManifestPath { get; }

        internal static ProjectFixture Create(bool specialPath = false, bool advancedFunction = false)
        {
            var root = Path.Combine(Path.GetTempPath(), "PowerForgeProjectWorkflowTests",
                Guid.NewGuid().ToString("N") + (specialPath ? " Łódź ' sample" : string.Empty));
            Directory.CreateDirectory(root);
            var module = Path.Combine(root, "Generic.psm1");
            var manifest = Path.Combine(root, "Generic.psd1");
            var binding = advancedFunction ? "[CmdletBinding()] param(); " : string.Empty;
            File.WriteAllText(module, "function Get-GenericValue { " + binding +
                "[int] $value = 40; $value += 2; return $value }; Export-ModuleMember -Function Get-GenericValue");
            File.WriteAllText(manifest, "@{ RootModule = 'Generic.psm1'; ModuleVersion = '1.0.0'; GUID = '0c087599-00e7-4ab7-925e-a426c1914f55'; FunctionsToExport = @('Get-GenericValue'); CmdletsToExport = @(); VariablesToExport = @(); AliasesToExport = @() }");
            return new ProjectFixture(root, Path.Combine(root, "powerforge.psproject.json"), manifest);
        }

        public void Dispose()
        {
            try { Directory.Delete(Root, recursive: true); } catch { }
        }
    }
}
