using System.Text.Json;
using PowerForge;

namespace PowerForge.Tests;

public sealed partial class PowerForgeCliPowerShellCompilationTests
{
    [Fact]
    public async Task ReviewedBuild_UsesCheckedTargetAndRejectsChangedSource()
    {
        var repository = FindRepositoryRoot();
        var root = Path.Combine(Path.GetTempPath(), "PowerForge reviewed build", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var source = Path.Combine(root, "Example.ps1");
            var review = Path.Combine(root, "review.json");
            var output = Path.Combine(root, "output");
            File.WriteAllText(source, "param([int] $Count = 3); function Get-Offset { return 4 }; return [int]($Count + (Get-Offset))");

            var check = await RunCliAsync(repository,
                new[] { "powershell", "check", source, "--mode", "Strict", "--out", output, "--require-typed-function", "Get-Offset",
                    "--write-review", review, "--output", "json" });
            Assert.True(check.ExitCode == 0, check.StdOut + check.StdErr);
            Assert.False(Directory.Exists(output));
            using var checkedResult = JsonDocument.Parse(check.StdOut);
            var result = checkedResult.RootElement.GetProperty("result");
            Assert.True(result.GetProperty("canProceed").GetBoolean());
            Assert.Equal(1, result.GetProperty("schemaVersion").GetInt32());
            Assert.Equal(result.GetProperty("proposedReview").GetRawText(), File.ReadAllText(review));

            var wrongTarget = await RunCliAsync(repository,
                new[] { "powershell", "build", source, "--mode", "Package", "--out", output, "--require-typed-function", "Get-Offset",
                    "--reviewed-check", review, "--output", "json" });
            Assert.Equal(1, wrongTarget.ExitCode);
            Assert.Contains("differs from the reviewed target", wrongTarget.StdOut, StringComparison.Ordinal);
            Assert.False(Directory.Exists(output));

            var buildArguments = new[] { "powershell", "build", source, "--mode", "Strict", "--out", output, "--require-typed-function", "Get-Offset",
                "--reviewed-check", review, "--output", "json" };
            var build = await RunCliAsync(repository, buildArguments);
            Assert.True(build.ExitCode == 0, build.StdOut + build.StdErr);
            using var built = JsonDocument.Parse(build.StdOut);
            var artifact = built.RootElement.GetProperty("result").GetProperty("artifactPath").GetString()!;
            var run = await new ProcessRunner().RunAsync(new ProcessRunRequest(
                artifact, root, new[] { "--Count", "10" }, TimeSpan.FromSeconds(30)));
            Assert.True(run.Succeeded, run.StdOut + run.StdErr);
            Assert.Equal("14", run.StdOut.Trim());

            var artifactBytes = File.ReadAllBytes(artifact);
            File.WriteAllText(source, "param([int] $Count = 3); function Get-Offset { return 5 }; return [int]($Count + (Get-Offset))");
            var changed = await RunCliAsync(repository, buildArguments);
            Assert.Equal(1, changed.ExitCode);
            Assert.Contains("dependency lock drifted", changed.StdOut, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(artifactBytes, File.ReadAllBytes(artifact));
        }
        finally
        {
            DeleteBuiltExecutableRoot(root);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ReviewedBuild_PreservesTheCommonRootForLooseSources(bool reverseOrder)
    {
        var root = Directory.CreateTempSubdirectory("pfc-prepare-").FullName;
        try
        {
            var first = Path.Combine(Directory.CreateDirectory(Path.Combine(root, "Public")).FullName, "First.ps1");
            var second = Path.Combine(Directory.CreateDirectory(Path.Combine(root, "Private")).FullName, "Second.ps1");
            File.WriteAllText(first, "function Get-First { return 1 }");
            File.WriteAllText(second, "function Get-Second { return 2 }");
            var compiler = new PowerShellCompiler();
            var paths = reverseOrder ? new[] { second, first } : new[] { first, second };
            var request = new PowerShellCompilationRequest(paths.Append(paths[0]))
            {
                Kind = PowerShellCompilationArtifactKind.BinaryModule,
                OutputDirectory = Path.Combine(root, "output")
            };

            var spec = compiler.Prepare(request);
            var check = compiler.Check(request);

            Assert.Equal(PowerShellCompilationMode.Strict, spec.Mode);
            Assert.Equal(paths, spec.CompilationSourcePaths);
            Assert.True(check.CanProceed, string.Join(Environment.NewLine, check.Diagnostics.Select(item => item.Message)));
            Assert.Equal(PowerShellCompilationArtifactKind.BinaryModule, check.ArtifactKind);
            Assert.Equal(paths[0], check.SourcePath);
            Assert.Equal(spec.CompilationSourcePaths, check.SourceFiles);
            Assert.Equal(spec.Mode, check.Explanation?.Mode);
            Assert.False(Directory.Exists(spec.OutputDirectory));

            spec.EmitSource = true;
            var built = compiler.BuildReviewed(spec, check.ProposedReview!);
            Assert.True(built.Succeeded, built.Error + built.BuildOutput);
            Assert.Equal(2, built.Manifest!.CompiledMethods);
            Assert.Equal(check.ProposedReview!.DependencyLock!.LockSha256, built.Manifest.DependencyGraph!.LockSha256);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Build_MapsOmittedLooseSourceToThePublishedDocument()
    {
        var root = Directory.CreateTempSubdirectory("pfc-loose-map-").FullName;
        try
        {
            var typed = Path.Combine(Directory.CreateDirectory(Path.Combine(root, "Public")).FullName, "Typed.ps1");
            var omitted = Path.Combine(Directory.CreateDirectory(Path.Combine(root, "Private")).FullName, "Dynamic.ps1");
            const string omittedSource = "function Get-DynamicValue { param([string] $Path) return Get-Item -LiteralPath $Path }";
            File.WriteAllText(typed, "function Get-TypedValue { return 42 }");
            File.WriteAllText(omitted, omittedSource);
            var compiler = new PowerShellCompiler();
            var request = new PowerShellCompilationRequest(new[] { typed, omitted })
            {
                Kind = PowerShellCompilationArtifactKind.Library,
                Mode = PowerShellCompilationMode.Hybrid,
                OutputDirectory = Path.Combine(root, "output")
            };
            var spec = compiler.Prepare(request);
            spec.EmitSource = true;
            var dependencyLock = new PowerShellCompilationDependencyPlanner().AnalyzeGraph(spec);
            var target = PowerShellCompilationTargetContractService.Create(spec.Kind, spec.Mode, spec.TargetFramework,
                spec.RuntimeIdentifier, spec.SelfContained, spec.SingleFile, spec.Optimization,
                explicitContract: false, semanticProfileId: spec.SemanticProfileId);

            Assert.False(compiler.Check(request).CanProceed);
            var reviewed = compiler.BuildReviewed(spec, new PowerShellCompilationReview { Target = target, DependencyLock = dependencyLock });
            Assert.False(reviewed.Succeeded);
            Assert.Equal(PowerShellCompilationFailureStage.Analysis, reviewed.Failure!.Stage);
            Assert.Contains("cannot omit authored units", reviewed.Error, StringComparison.Ordinal);

            spec.ExpectedDependencyLock = dependencyLock;
            var built = compiler.Build(spec);

            Assert.True(built.Succeeded, built.Error + built.BuildOutput);
            Assert.Equal(1, built.Manifest!.OmittedUnits);
            var mapped = Assert.Single(built.Manifest.FailureMap!.Entries, entry => entry.UnitName == "Get-DynamicValue");
            Assert.Equal("Private/Dynamic.ps1", mapped.RelativePath);
            Assert.Equal(omittedSource, File.ReadAllText(Path.Combine(built.GeneratedSourcePath!, mapped.DocumentId)));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void ReviewedBuild_RejectsStagedResourceDriftAndPreservesPublishedModule()
    {
        var root = Path.Combine(Path.GetTempPath(), "PowerForge reviewed resource", Guid.NewGuid().ToString("N"));
        var moduleRoot = Path.Combine(root, "Example");
        var output = Path.Combine(root, "output");
        Directory.CreateDirectory(moduleRoot);
        try
        {
            var source = Path.Combine(moduleRoot, "Example.psm1");
            var resource = Path.Combine(moduleRoot, "label.txt");
            File.WriteAllText(source, "function Get-Example { return 42 }");
            var manifest = Path.Combine(moduleRoot, "Example.psd1");
            File.WriteAllText(manifest, "@{ RootModule = 'Example.psm1'; ModuleVersion = '1.0.0'; FunctionsToExport = @('Get-Example') }");
            File.WriteAllText(resource, "reviewed content");
            var host = new PowerShellCompiler();
            var request = new PowerShellCompilationRequest(manifest)
            {
                OutputDirectory = output, IncludeResource = new[] { "label.txt" }
            };
            var check = host.Check(request);
            Assert.True(check.CanProceed, string.Join(Environment.NewLine, check.Diagnostics.Select(item => item.Message)));
            Assert.Contains(check.Dependencies, item => item.RelativePath == "label.txt" &&
                item.Disposition == PowerShellCompilationDependencyDisposition.CopiedAdjacent);
            var spec = host.Prepare(request);
            var built = host.BuildReviewed(spec, check.ProposedReview!);
            Assert.True(built.Succeeded, built.Error + built.BuildOutput);
            var deployed = Path.Combine(Path.GetDirectoryName(built.ArtifactPath)!, "label.txt");
            Assert.Equal("reviewed content", File.ReadAllText(deployed));
            var artifactBytes = File.ReadAllBytes(built.ArtifactPath!);

            var changed = host.BuildReviewed(spec, check.ProposedReview!, progress: new AtPhase(PowerShellCompilationHostPhase.Publishing,
                () => File.WriteAllText(resource, "changed during publication")));

            Assert.False(changed.Succeeded);
            Assert.Equal(PowerShellCompilationFailureStage.Publication, changed.Failure!.Stage);
            Assert.Contains("Staged PowerShell compilation payload 'label.txt' differs from the dependency lock",
                changed.Error, StringComparison.Ordinal);
            Assert.Equal("reviewed content", File.ReadAllText(deployed));
            Assert.Equal(artifactBytes, File.ReadAllBytes(built.ArtifactPath!));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData("label.txt", false)]
    [InlineData("label.ps1", true)]
    public void ReviewedBuild_RejectsChangedEmbeddedInputBeforeCompilation(string fileName, bool scriptDependency)
    {
        var root = Path.Combine(Path.GetTempPath(), "PowerForge reviewed package", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var source = Path.Combine(root, "Example.ps1");
            var resource = Path.Combine(root, fileName);
            var output = Path.Combine(root, "output");
            File.WriteAllText(source, scriptDependency
                ? ". \"$PSScriptRoot/label.ps1\""
                : "Get-Content -LiteralPath \"$PSScriptRoot/label.txt\"");
            File.WriteAllText(resource, scriptDependency ? "'reviewed content'" : "reviewed content");
            var host = new PowerShellCompiler();
            var request = new PowerShellCompilationRequest(source)
            {
                Mode = PowerShellCompilationMode.Package,
                OutputDirectory = output,
                IncludeResource = scriptDependency ? Array.Empty<string>() : new[] { fileName }
            };
            var check = host.Check(request);
            Assert.True(check.CanProceed, string.Join(Environment.NewLine, check.Diagnostics.Select(item => item.Message)));
            Assert.Contains(check.Dependencies, item => item.RelativePath == fileName &&
                item.Disposition == PowerShellCompilationDependencyDisposition.EmbeddedAndExtracted);
            var spec = new PowerShellCompilationBuildSpec(source, output, "Example",
                PowerShellCompilationArtifactKind.Executable, PowerShellCompilationMode.Package)
            {
                IncludeResource = request.IncludeResource,
                CompilationSourcePaths = scriptDependency ? new[] { resource } : Array.Empty<string>()
            };
            var changed = host.BuildReviewed(spec, check.ProposedReview!, progress: new AtPhase(
                PowerShellCompilationHostPhase.Shaping, () => File.WriteAllText(resource, "unreviewed content")));

            Assert.False(changed.Succeeded);
            Assert.Contains($"Staged PowerShell compilation payload '{fileName}' differs from the dependency lock",
                changed.Error, StringComparison.Ordinal);
            Assert.Empty(Directory.EnumerateFiles(output));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData("Missing.ps1", PowerShellCompilationMode.Hybrid, "Missing.ps1")]
    [InlineData("../Outside.ps1", PowerShellCompilationMode.Hybrid, "dot-source expression")]
    [InlineData("Present.ps1", PowerShellCompilationMode.Strict, "dot-source expression")]
    public void CheckRejectsUnqualifiedModulePathAlternatives(string fallback, PowerShellCompilationMode mode, string diagnostic)
    {
        var root = Path.Combine(Path.GetTempPath(), "PowerForge module paths", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var source = Path.Combine(root, "Example.psm1");
            File.WriteAllText(Path.Combine(root, "Present.ps1"), "$script:answer = 21");
            File.WriteAllText(source, $$"""
                $path = switch ($PSVersionTable.PSVersion.Major) {
                    { $_ -ge 7 } { 'Present.ps1' }
                    default { '{{fallback}}' }
                }
                . (Join-Path $PSScriptRoot $path)
                """);
            var check = new PowerShellCompiler().Check(new PowerShellCompilationRequest(source)
            {
                Mode = mode,
                OutputDirectory = Path.Combine(root, "output")
            });

            Assert.False(check.CanProceed);
            Assert.Null(check.ProposedReview);
            Assert.Contains(check.Diagnostics, item => item.Severity == PowerShellCompilationHostSeverity.Error &&
                item.Message.Contains(diagnostic, StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void ModuleSwitchAlternativesRequireRuntimeOwnershipAndRemainLockedWhenInactive()
    {
        var root = Path.Combine(Path.GetTempPath(), "PowerForge module review", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var source = Path.Combine(root, "Example.psm1");
            var active = Path.Combine(root, "Active.ps1");
            var inactive = Path.Combine(root, "Inactive.ps1");
            var output = Path.Combine(root, "output");
            File.WriteAllText(active, "$script:value = 21");
            File.WriteAllText(inactive, "$script:value = 13");
            File.WriteAllText(source, """
                $path = switch ('active') { 'active' { 'Active.ps1' } default { 'Inactive.ps1' } }
                . (Join-Path $PSScriptRoot $path)
                function Get-Example { $script:value }
                Export-ModuleMember -Function Get-Example
                """);
            var host = new PowerShellCompiler();
            var check = host.Check(new PowerShellCompilationRequest(source) { OutputDirectory = output });
            Assert.True(check.CanProceed, string.Join(Environment.NewLine, check.Diagnostics.Select(item => item.Message)));
            foreach (var file in new[] { "Active.ps1", "Inactive.ps1" })
                Assert.Contains(check.Dependencies, item => item.RelativePath == file &&
                    item.Disposition == PowerShellCompilationDependencyDisposition.PreservedScript);

            var spec = new PowerShellCompilationBuildSpec(source, output, "Example",
                PowerShellCompilationArtifactKind.BinaryModule, PowerShellCompilationMode.Hybrid,
                allowUnreviewedDependencyResolution: true);
            spec.ExcludeResource = new[] { "Inactive.ps1" };
            var excluded = new PowerShellCompilationArtifactBuilder().Build(spec);
            Assert.False(excluded.Succeeded);
            Assert.Contains("Inactive.ps1' cannot be excluded", excluded.Error, StringComparison.OrdinalIgnoreCase);

            spec.ExcludeResource = Array.Empty<string>();
            spec.CompilationSourcePaths = new[] { inactive };
            var compiled = new PowerShellCompilationArtifactBuilder().Build(spec);
            Assert.False(compiled.Succeeded);
            Assert.Contains("cannot also be a compilation source", compiled.Error, StringComparison.OrdinalIgnoreCase);

            spec.CompilationSourcePaths = Array.Empty<string>();
            spec.AllowUnreviewedDependencyResolution = false;
            File.WriteAllText(inactive, "$script:value = 15");
            var changed = host.BuildReviewed(spec, check.ProposedReview!);
            Assert.False(changed.Succeeded);
            Assert.Contains("dependency lock drifted", changed.Error, StringComparison.OrdinalIgnoreCase);
            Assert.Empty(Directory.EnumerateFileSystemEntries(output));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private sealed class AtPhase(PowerShellCompilationHostPhase phase, Action callback) : IProgress<PowerShellCompilationProgress>
    {
        public void Report(PowerShellCompilationProgress value)
        {
            if (value.Phase == phase)
                callback();
        }
    }

    [Theory]
    [InlineData("dll", "Hybrid", ".psm1")]
    [InlineData("dll", "Hybrid", ".ps1")]
    [InlineData("library", "Strict", ".psm1")]
    public async Task Check_RejectsWritingReviewIntoModuleInventory(string kind, string mode, string extension)
    {
        var repository = FindRepositoryRoot();
        var root = Path.Combine(Path.GetTempPath(), "PowerForge review location", Guid.NewGuid().ToString("N"));
        var moduleRoot = Path.Combine(root, "Example");
        Directory.CreateDirectory(moduleRoot);
        try
        {
            var source = Path.Combine(moduleRoot, "Example" + extension);
            var resources = Directory.CreateDirectory(Path.Combine(moduleRoot, "Resources")).FullName;
            File.WriteAllText(Path.Combine(resources, "data.txt"), "module resource");
            var review = Path.Combine(resources, "review.json");
            File.WriteAllText(source, "function Get-Example { return 42 }");
            var arguments = new[] { "powershell", "check", source, "--kind", kind, "--mode", mode,
                "--include-resource", "Resources/**", "--output", "json" };
            Task<(int ExitCode, string StdOut, string StdErr)> WriteReview(string path)
                => RunCliAsync(repository, arguments.Concat(new[] { "--write-review", path }).ToArray());
            var check = await WriteReview(review);
            Assert.Equal(1, check.ExitCode);
            Assert.Contains("Save the review outside the module source directory", check.StdOut, StringComparison.Ordinal);
            Assert.False(File.Exists(review));
            if (OperatingSystem.IsWindows())
            {
                var extended = await WriteReview(WindowsNativePath.GetExtendedPath(review));
                Assert.Equal(1, extended.ExitCode);
                Assert.Contains("Save the review outside the module source directory", extended.StdOut, StringComparison.Ordinal);
                Assert.False(File.Exists(review));
            }

            var outsideReview = Path.Combine(root, "review.json");
            var outside = await WriteReview(outsideReview);
            Assert.True(outside.ExitCode == 0, outside.StdOut + outside.StdErr);
            var originalReview = File.ReadAllBytes(outsideReview);

            var repeated = await WriteReview(outsideReview);
            Assert.Equal(1, repeated.ExitCode);
            Assert.Equal(originalReview, File.ReadAllBytes(outsideReview));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ConcurrentReviewSavesPreserveTheFirstWrittenFile()
    {
        var root = Directory.CreateTempSubdirectory("PowerForge-Review-").FullName;
        try
        {
            var source = Path.Combine(root, "Example.ps1");
            File.WriteAllText(source, "return 21");
            var proposed = new PowerShellCompiler().Check(new PowerShellCompilationRequest(source)
            {
                Mode = PowerShellCompilationMode.Strict
            }).ProposedReview;
            var review = Assert.IsType<PowerShellCompilationReview>(proposed);
            var destination = Path.Combine(root, "review.json");
            var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var attempts = Enumerable.Range(0, 8).Select(async _ =>
            {
                await start.Task;
                try
                {
                    PowerShellCompilationReviewFile.Write(destination, review, null);
                    return true;
                }
                catch (IOException)
                {
                    return false;
                }
            }).ToArray();
            start.SetResult();

            Assert.Single(await Task.WhenAll(attempts), static written => written);
            PowerShellCompilationReviewFile.EnsureMatches(PowerShellCompilationReviewFile.Read(destination), review);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Doctor_RejectsAnUnknownOracleAndAnIncompatibleRuntimeContract()
    {
        var host = new PowerShellCompiler();
        var target = PowerShellCompilationTargetContractService.Create(PowerShellCompilationArtifactKind.Executable,
            PowerShellCompilationMode.Strict, "net10.0", null, false, true,
            PowerShellCompilationExecutableOptimization.None, explicitContract: true);
        var profile = target.SemanticProfileId;
        target.SemanticProfileId = "Unknown/Profile";
        target.ContractSha256 = string.Empty;
        var unknown = Assert.Single(host.CheckEnvironment(target).Diagnostics);
        Assert.Equal("powershell.doctor.target", unknown.FeatureId);
        Assert.Contains("Unknown PowerForge semantic-oracle profile", unknown.Message, StringComparison.Ordinal);

        target.SemanticProfileId = profile;
        target.RuntimeRequirement = PowerShellCompilationRuntimeRequirement.PowerShell;
        var invalid = Assert.Single(host.CheckEnvironment(target).Diagnostics);
        Assert.Contains("conflicts with the resolved semantic, runtime, or deployment build contract", invalid.Message,
            StringComparison.Ordinal);

        var unsupported = PowerShellCompilationTargetContractService.Create(PowerShellCompilationArtifactKind.Executable,
            PowerShellCompilationMode.Hybrid, "net10.0", "win-x64", true, true,
            PowerShellCompilationExecutableOptimization.NativeAot, explicitContract: true);
        var invalidOptimization = Assert.Single(host.CheckEnvironment(unsupported).Diagnostics);
        Assert.Contains("optimization is supported only for Strict", invalidOptimization.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ReviewedBuildFindsTheConfiguredSdkWithoutDotnetOnPath()
    {
        var repository = FindRepositoryRoot();
        var sdk = PowerShellCompilationToolchainFingerprint.ResolveSelectedSdk();
        var sdkRoot = Directory.GetParent(Directory.GetParent(sdk.RootPath)!.FullName)!.FullName;
        var dotnet = Path.Combine(sdkRoot, OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet");
        var cli = PowerForgeCliTestHost.ResolveAssemblyPath(repository,
            Environment.GetEnvironmentVariable(PowerForgeCliTestHost.AssemblyPathEnvironmentVariable));
        var root = Path.Combine(PowerShellCompilationWorkspace.TemporaryRoot, "pfc-fallback-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var source = Path.Combine(root, "A.ps1");
            var review = Path.Combine(root, "A.review.json");
            var output = Path.Combine(root, "artifact");
            var minimalPath = OperatingSystem.IsWindows() ? Environment.SystemDirectory : "/usr/bin:/bin";
            var environment = new Dictionary<string, string?>
            {
                ["PATH"] = minimalPath,
                ["DOTNET_ROOT"] = sdkRoot,
                ["DOTNET_ROOT_" + System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture.ToString().ToUpperInvariant()] = sdkRoot
            };
            File.WriteAllText(source, "return 42");

            Task<ProcessRunResult> Invoke(params string[] arguments) => new ProcessRunner().RunAsync(new ProcessRunRequest(
                dotnet, repository, new[] { cli, "powershell" }.Concat(arguments).ToArray(), TimeSpan.FromMinutes(3), environment));

            var check = await Invoke("check", source, "--mode", "Strict", "--write-review", review, "--output", "json");
            Assert.True(check.Succeeded, check.StdOut + check.StdErr);
            var build = await Invoke("build", source, "--mode", "Strict", "--reviewed-check", review, "--out", output, "--output", "json");
            Assert.True(build.Succeeded, build.StdOut + build.StdErr);
            using var result = JsonDocument.Parse(build.StdOut);
            var executable = result.RootElement.GetProperty("result").GetProperty("artifactPath").GetString()!;
            var run = await new ProcessRunner().RunAsync(new ProcessRunRequest(executable, root, Array.Empty<string>(),
                TimeSpan.FromSeconds(30), environment));
            Assert.True(run.Succeeded, run.StdOut + run.StdErr);
            Assert.Equal("42", run.StdOut.Trim());
        }
        finally
        {
            DeleteBuiltExecutableRoot(root);
        }
    }

    private static void DeleteBuiltExecutableRoot(string root)
    {
        try
        {
            Directory.Delete(root, recursive: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // Windows can keep a program locked for a moment after it exits; the folder stays in temp.
        }
    }

    [Fact]
    public async Task Doctor_ReportsExactRuntimePackMissingFromTheSelectedCache()
    {
        var root = Directory.CreateTempSubdirectory("pfc-doctor-").FullName;
        try
        {
            var target = PowerShellCompilationTargetContractService.Create(PowerShellCompilationArtifactKind.Executable,
                PowerShellCompilationMode.Package, "net10.0", "osx-arm64", true, true,
                PowerShellCompilationExecutableOptimization.None, explicitContract: true);
            var contract = Path.Combine(root, "target.json");
            File.WriteAllText(contract, JsonSerializer.Serialize(target, new JsonSerializerOptions
            {
                Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() }
            }));

            var result = await RunCliAsync(FindRepositoryRoot(),
                new[] { "powershell", "doctor", "--target-contract", contract, "--output", "json" },
                new Dictionary<string, string> { ["NUGET_PACKAGES"] = root });

            Assert.Equal(1, result.ExitCode);
            using var json = JsonDocument.Parse(result.StdOut);
            var environment = json.RootElement.GetProperty("result");
            Assert.False(environment.GetProperty("succeeded").GetBoolean());
            Assert.True(Path.IsPathRooted(environment.GetProperty("dotNetSdkPath").GetString()!));
            var diagnostic = Assert.Single(environment.GetProperty("diagnostics").EnumerateArray());
            Assert.Equal("powershell.doctor.runtimePack", diagnostic.GetProperty("featureId").GetString());
            Assert.Contains("microsoft.netcore.app.runtime.osx-arm64/", diagnostic.GetProperty("message").GetString(), StringComparison.Ordinal);
            Assert.Contains("dotnet restore --runtime osx-arm64", diagnostic.GetProperty("fix").GetString(), StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData("Package", "-Version 99.0", "PowerShell 99.0", false)]
    [InlineData("Hybrid", "-Version 99.0", "PowerShell 99.0", false)]
    [InlineData("Package", "-Version 6.9", "PowerShell 6.9", false)]
    [InlineData("Package", "\u2013Modules ExampleNotInstalled", "-Modules", false)]
    [InlineData("Package", "-PSEdition Desktop", "'Desktop'", false)]
    [InlineData("Hybrid", "-Version 99.0", "Helper.ps1", true)]
    public async Task Check_ReportsPackageDirectiveDiagnosticWithoutWritingReview(
        string mode, string requirement, string expectedFinding, bool onDependency)
    {
        var repository = FindRepositoryRoot();
        var root = Path.Combine(Path.GetTempPath(), "PowerForge blocked check", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var source = Path.Combine(root, "Directive.ps1");
            var review = Path.Combine(root, "review.json");
            if (onDependency)
                File.WriteAllText(source, ". \"$PSScriptRoot/Helper.ps1\"");
            File.WriteAllText(onDependency ? Path.Combine(root, "Helper.ps1") : source,
                $"#requires {requirement}\n'example'");

            var check = await RunCliAsync(repository,
                new[] { "powershell", "check", source, "--mode", mode, "--write-review", review, "--output", "json" });

            Assert.Equal(1, check.ExitCode);
            Assert.False(File.Exists(review));
            using var json = JsonDocument.Parse(check.StdOut);
            var diagnostics = json.RootElement.GetProperty("result").GetProperty("diagnostics");
            var finding = Assert.Single(diagnostics.EnumerateArray(),
                item => item.GetProperty("severity").GetString() == "Error" &&
                        item.GetProperty("message").GetString()!.Contains("#requires", StringComparison.Ordinal));
            Assert.Contains(expectedFinding, finding.GetProperty("message").GetString(), StringComparison.Ordinal);
            Assert.Equal(1, finding.GetProperty("line").GetInt32());
            Assert.Equal("powershell.package.validation", finding.GetProperty("featureId").GetString());
            Assert.False(string.IsNullOrWhiteSpace(finding.GetProperty("fix").GetString()));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Check_CancelsAtTheShapingBoundaryWithoutProducingAReview()
    {
        var source = Path.GetTempFileName();
        var script = Path.ChangeExtension(source, ".ps1");
        File.Move(source, script);
        try
        {
            File.WriteAllText(script, "return 42");
            using var cancellation = new CancellationTokenSource();
            var progress = new CancelAtShaping(cancellation);
            var request = new PowerShellCompilationRequest(script) { Mode = PowerShellCompilationMode.Strict };

            Assert.Throws<OperationCanceledException>(() => new PowerShellCompiler().Check(
                request, cancellation.Token, progress));
            Assert.Equal(new[] { PowerShellCompilationHostPhase.Resolving, PowerShellCompilationHostPhase.Analyzing,
                PowerShellCompilationHostPhase.Shaping }, progress.Observed);
        }
        finally
        {
            File.Delete(script);
        }
    }

    private sealed class CancelAtShaping(CancellationTokenSource cancellation) : IProgress<PowerShellCompilationProgress>
    {
        public List<PowerShellCompilationHostPhase> Observed { get; } = new();

        public void Report(PowerShellCompilationProgress value)
        {
            Observed.Add(value.Phase);
            if (value.Phase == PowerShellCompilationHostPhase.Shaping)
                cancellation.Cancel();
        }
    }

    [Fact]
    public void CompilerDiagnosticCatalog_ProvidesActionForEveryCode()
    {
        foreach (var code in Enum.GetValues<PowerShellCompilationDiagnosticCode>())
            Assert.False(string.IsNullOrWhiteSpace(PowerShellCompilationHostDiagnosticCatalog.GetFix(code)));
    }
}
