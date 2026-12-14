using System;
using System.Diagnostics;
using System.IO;
using PowerForge;
using Xunit;

namespace PowerForge.Tests;

public sealed partial class PowerShellCompilationArtifactBuilderTests
{
    [Fact]
    public void Check_BareNestedScriptRequiresHybridEvenWhenTheRootHasNoFunctions()
    {
        using var fixture = ArtifactFixture.Create("# Entry point for the nested scripts", ".psm1");
        var helper = Path.Combine(fixture.RootPath, "Helpers.ps1");
        File.WriteAllText(helper, "function Get-NestedValue { 42 }");
        var manifest = Path.ChangeExtension(fixture.ScriptPath, ".psd1");
        File.WriteAllText(manifest, "@{ RootModule = 'input.psm1'; ModuleVersion = '1.0'; NestedModules = @('Helpers.ps1') }");
        var compiler = new PowerShellCompiler();
        var request = new PowerShellCompilationRequest(manifest)
        {
            Mode = PowerShellCompilationMode.Strict,
            OutputDirectory = fixture.OutputPath
        };

        var strict = compiler.Check(request);
        Assert.False(strict.CanProceed);
        Assert.Null(strict.ProposedReview);
        Assert.Contains(strict.Diagnostics, diagnostic =>
            diagnostic.Message.Contains("runtime script hook", StringComparison.OrdinalIgnoreCase) &&
            diagnostic.Message.Contains("Helpers.ps1", StringComparison.OrdinalIgnoreCase));

        request.Mode = PowerShellCompilationMode.Hybrid;
        var hybrid = compiler.Check(request);
        Assert.True(hybrid.CanProceed, string.Join(Environment.NewLine, hybrid.Diagnostics.Select(d => d.Message)));
        Assert.Contains(helper, hybrid.SourceFiles);
        var build = compiler.BuildReviewed(compiler.Prepare(request), hybrid.ProposedReview!);
        Assert.True(build.Succeeded, build.Error + build.BuildOutput);
        var run = RunProcess(Environment.GetEnvironmentVariable("POWERFORGE_PWSH76_PATH") ?? "pwsh",
            "-NoProfile", "-NonInteractive", "-Command",
            $"Import-Module '{build.ArtifactPath!.Replace("'", "''")}' -ErrorAction Stop; Get-NestedValue");
        Assert.Equal((0, "42", string.Empty), (run.ExitCode, run.StandardOutput.Trim(), run.StandardError.Trim()));
    }

    [Fact]
    public void Build_RejectsManifestFileReferenceOutsideModuleRoot()
    {
        using var fixture = ArtifactFixture.Create("function Get-PublicValue { return 1 }", ".psm1");
        File.WriteAllText(Path.ChangeExtension(fixture.ScriptPath, ".psd1"),
            "@{ RootModule = 'input.psm1'; FunctionsToExport = @('Get-PublicValue'); CmdletsToExport = @(); VariablesToExport = @(); AliasesToExport = @(); FormatsToProcess = @('../outside.format.ps1xml') }");
        var result = BuildManifestFixture(fixture, "PowerForge.EscapingManifest");

        Assert.False(result.Succeeded);
        Assert.Contains("escapes the module root", result.Error, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(Directory.EnumerateFileSystemEntries(fixture.OutputPath));
    }

    [Theory]
    [InlineData("C:\\outside\\Helper.dll")]
    [InlineData("\\\\server\\share\\Helper.dll")]
    public void Build_RejectsWindowsRootedManifestFileReferenceOnEveryPlatform(string manifestPath)
    {
        using var fixture = ArtifactFixture.Create("function Get-PublicValue { return 1 }", ".psm1");
        File.WriteAllText(Path.ChangeExtension(fixture.ScriptPath, ".psd1"),
            $"@{{ RootModule = 'input.psm1'; FunctionsToExport = @('Get-PublicValue'); CmdletsToExport = @(); VariablesToExport = @(); AliasesToExport = @(); RequiredAssemblies = @('{manifestPath}') }}");

        var result = BuildManifestFixture(fixture, "PowerForge.RootedManifestReference");

        Assert.False(result.Succeeded);
        Assert.Contains("must remain relative", result.Error, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(Directory.EnumerateFileSystemEntries(fixture.OutputPath));
    }

    [Theory]
    [InlineData("FormatsToProcess", "missing.format.ps1xml")]
    [InlineData("TypesToProcess", "missing.types.ps1xml")]
    [InlineData("NestedModules", "Missing.ps1")]
    [InlineData("RequiredAssemblies", "lib/missing.dll")]
    public void Build_RejectsMissingRequiredManifestFileReference(string key, string relativePath)
    {
        using var fixture = ArtifactFixture.Create("function Get-PublicValue { return 1 }", ".psm1");
        File.WriteAllText(Path.ChangeExtension(fixture.ScriptPath, ".psd1"),
            $"@{{ RootModule = 'input.psm1'; FunctionsToExport = @('Get-PublicValue'); CmdletsToExport = @(); VariablesToExport = @(); AliasesToExport = @(); {key} = @('{relativePath}') }}");
        var result = BuildManifestFixture(fixture, "PowerForge.MissingManifestReference");

        Assert.False(result.Succeeded);
        Assert.Contains("Required module manifest file reference", result.Error, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(Directory.EnumerateFileSystemEntries(fixture.OutputPath));
    }

    [Fact]
    public void Build_CopiesAndImportsContainedRequiredAssembly()
    {
        using var fixture = ArtifactFixture.Create("function Get-PublicValue { return 1 }", ".psm1");
        var dependencyDirectory = Path.Combine(fixture.RootPath, "lib");
        Directory.CreateDirectory(dependencyDirectory);
        File.Copy(
            typeof(System.Management.Automation.PSObject).Assembly.Location,
            Path.Combine(dependencyDirectory, "System.Management.Automation.dll"));
        File.WriteAllText(Path.ChangeExtension(fixture.ScriptPath, ".psd1"),
            "@{ RootModule = 'input.psm1'; ModuleVersion = '1.0.0'; GUID = '178592f4-f773-4059-878f-dc366ecaf262'; FunctionsToExport = @('Get-PublicValue'); CmdletsToExport = @(); VariablesToExport = @(); AliasesToExport = @(); RequiredAssemblies = @('lib/System.Management.Automation.dll') }");

        var result = BuildManifestFixture(fixture, "PowerForge.RequiredAssembly");

        Assert.True(result.Succeeded, result.Error + Environment.NewLine + result.BuildOutput);
        Assert.True(File.Exists(Path.Combine(Path.GetDirectoryName(result.ArtifactPath!)!, "lib", "System.Management.Automation.dll")));
        var escapedPath = result.ArtifactPath!.Replace("'", "''", StringComparison.Ordinal);
        var run = RunPowerShell(
            "-NoProfile",
            "-NonInteractive",
            "-Command",
            $"Import-Module -Name '{escapedPath}' -Force -ErrorAction Stop; Get-PublicValue");
        Assert.True(run.ExitCode == 0, run.StandardError + Environment.NewLine + run.StandardOutput);
        Assert.Equal("1", run.StandardOutput.Trim());
        Assert.True(string.IsNullOrWhiteSpace(run.StandardError), run.StandardError);
    }

    [Theory]
    [InlineData("lib/PowerForge.dll", "PowerForge.dll")]
    [InlineData("PowerForge.dll", "PowerForge.PowerForge.Compiled.dll")]
    public void Build_HybridModuleKeepsGeneratedAssemblyIdentityDistinctFromSameNamedAuthoredAssembly(
        string requiredAssembly, string publishedAssemblyName)
    {
        const string artifactName = "PowerForge";
        using var fixture = ArtifactFixture.Create("function Get-PublicValue { return 1 }", ".psm1");
        var authoredAssemblyPath = Path.Combine(fixture.RootPath, requiredAssembly);
        Directory.CreateDirectory(Path.GetDirectoryName(authoredAssemblyPath)!);
        File.Copy(typeof(AboutTopicTemplateResult).Assembly.Location, authoredAssemblyPath);
        File.WriteAllText(Path.ChangeExtension(fixture.ScriptPath, ".psd1"),
            $"@{{ RootModule = 'input.psm1'; ModuleVersion = '1.0.0'; GUID = 'e8d5ff5c-d829-4b9b-9729-11daf14828fd'; FunctionsToExport = @('Get-PublicValue'); CmdletsToExport = @(); VariablesToExport = @(); AliasesToExport = @(); RequiredAssemblies = @('{requiredAssembly}'); FileList = @('input.psm1', '{requiredAssembly}') }}");

        var result = new PowerShellCompilationArtifactBuilder().Build(new PowerShellCompilationBuildSpec(
            fixture.ScriptPath,
            fixture.OutputPath,
            artifactName,
            PowerShellCompilationArtifactKind.BinaryModule,
            PowerShellCompilationMode.Hybrid,
            allowUnreviewedDependencyResolution: true));

        Assert.True(result.Succeeded, result.Error + Environment.NewLine + result.BuildOutput);
        var moduleRoot = Path.GetDirectoryName(result.ArtifactPath!)!;
        var generatedAssemblyPath = Path.Combine(moduleRoot, publishedAssemblyName);
        Assert.Equal(
            artifactName + ".PowerForge.Compiled",
            System.Reflection.AssemblyName.GetAssemblyName(generatedAssemblyPath).Name);
        Assert.Equal(File.ReadAllBytes(authoredAssemblyPath), File.ReadAllBytes(Path.Combine(moduleRoot, requiredAssembly)));
        var fileList = ModuleManifestValueReader.ReadTopLevelLiteralStringOrArrayOrThrow(result.ArtifactPath!, "FileList");
        Assert.Contains(requiredAssembly, fileList!);
        Assert.Contains(publishedAssemblyName, fileList!);

        var escapedPath = result.ArtifactPath!.Replace("'", "''", StringComparison.Ordinal);
        var run = RunPowerShell(
            "-NoProfile",
            "-NonInteractive",
            "-Command",
            $"Import-Module -Name '{escapedPath}' -Force -ErrorAction Stop; Get-PublicValue");
        Assert.True(run.ExitCode == 0, run.StandardError + Environment.NewLine + run.StandardOutput);
        Assert.Equal("1", run.StandardOutput.Trim());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Build_HybridModuleDisambiguatesSelectedAssemblyFileWithADifferentClrIdentity(bool manifestBacked)
    {
        const string artifactName = "IndependentModule";
        var authoredName = artifactName + ".dll";
        using var fixture = ArtifactFixture.Create("function Get-PublicValue { return 1 }", ".psm1");
        var authoredPath = Path.Combine(fixture.RootPath, authoredName);
        File.Copy(typeof(AboutTopicTemplateResult).Assembly.Location, authoredPath);
        if (manifestBacked)
            File.WriteAllText(Path.ChangeExtension(fixture.ScriptPath, ".psd1"),
                "@{ RootModule = 'input.psm1'; ModuleVersion = '1.0.0'; FunctionsToExport = @('Get-PublicValue') }");
        var result = new PowerShellCompilationArtifactBuilder().Build(new PowerShellCompilationBuildSpec(
            fixture.ScriptPath, fixture.OutputPath, artifactName, PowerShellCompilationArtifactKind.BinaryModule,
            PowerShellCompilationMode.Hybrid, allowUnreviewedDependencyResolution: true)
        {
            IncludeResource = new[] { authoredName }
        });

        Assert.True(result.Succeeded, result.Error + Environment.NewLine + result.BuildOutput);
        var moduleRoot = Path.GetDirectoryName(result.ArtifactPath!)!;
        var authored = Path.Combine(moduleRoot, authoredName);
        Assert.Equal(File.ReadAllBytes(authoredPath), File.ReadAllBytes(authored));
        var generated = Assert.Single(result.Manifest!.Files, file => Path.GetFileName(file.Path) == artifactName + ".PowerForge.Compiled.dll");
        Assert.Equal(artifactName + ".PowerForge.Compiled.dll", Path.GetFileName(generated.Path));
        Assert.Equal(artifactName + ".PowerForge.Compiled",
            System.Reflection.AssemblyName.GetAssemblyName(generated.Path).Name);
        var escapedPath = result.ArtifactPath!.Replace("'", "''", StringComparison.Ordinal);
        var run = RunPowerShell("-NoProfile", "-NonInteractive", "-Command",
            $"Import-Module -Name '{escapedPath}' -Force -ErrorAction Stop; Get-PublicValue");
        Assert.Equal((0, "1", string.Empty), (run.ExitCode, run.StandardOutput.Trim(), run.StandardError.Trim()));
    }

    [Fact]
    public void Build_HybridModulePreservesManifestFunctionsLoadedByRuntimeDirectoryDiscovery()
    {
        using var fixture = ArtifactFixture.Create(
            "foreach ($file in Get-ChildItem -Path \"$PSScriptRoot/Public/*.ps1\") { . $file.FullName }",
            ".psm1");
        var publicDirectory = Path.Combine(fixture.RootPath, "Public");
        Directory.CreateDirectory(publicDirectory);
        File.WriteAllText(Path.Combine(publicDirectory, "Get-DynamicValue.ps1"), "function Get-DynamicValue { return 42 }");
        File.WriteAllText(Path.ChangeExtension(fixture.ScriptPath, ".psd1"),
            "@{ RootModule = 'input.psm1'; ModuleVersion = '1.0.0'; GUID = 'f5bc074f-ea7a-47d3-bfa7-77799015280e'; FunctionsToExport = @('Get-DynamicValue'); CmdletsToExport = @(); VariablesToExport = @(); AliasesToExport = @() }");

        var result = new PowerShellCompilationArtifactBuilder().Build(new PowerShellCompilationBuildSpec(
            fixture.ScriptPath,
            fixture.OutputPath,
            "PowerForge.RuntimeDirectoryExports",
            PowerShellCompilationArtifactKind.BinaryModule,
            PowerShellCompilationMode.Hybrid,
            allowUnreviewedDependencyResolution: true)
        {
            ResourceMode = PowerShellCompilationResourceMode.CompleteModule
        });

        Assert.True(result.Succeeded, result.Error + Environment.NewLine + result.BuildOutput);
        var manifest = File.ReadAllText(result.ArtifactPath!);
        Assert.Contains("Get-DynamicValue", manifest, StringComparison.Ordinal);
        var escapedPath = result.ArtifactPath!.Replace("'", "''", StringComparison.Ordinal);
        var run = RunPowerShell(
            "-NoProfile",
            "-NonInteractive",
            "-Command",
            $"Import-Module -Name '{escapedPath}' -Force -ErrorAction Stop; Get-DynamicValue");
        Assert.True(run.ExitCode == 0, run.StandardError + Environment.NewLine + run.StandardOutput);
        Assert.Equal("42", run.StandardOutput.Trim());
    }

    [Theory]
    [InlineData("FormatsToProcess", ".\\Formats\\Demo.ps1xml", "Formats", "Demo.ps1xml")]
    [InlineData("RequiredAssemblies", "lib\\Helper.dll", "lib", "Helper.dll")]
    public void Build_NormalizesWindowsStyleManifestFileReferences(string key, string manifestPath, string directory, string fileName)
    {
        using var fixture = ArtifactFixture.Create("function Get-PublicValue { return 1 }", ".psm1");
        var dependencyDirectory = Path.Combine(fixture.RootPath, directory);
        Directory.CreateDirectory(dependencyDirectory);
        File.WriteAllText(Path.Combine(dependencyDirectory, fileName), "dependency");
        File.WriteAllText(Path.ChangeExtension(fixture.ScriptPath, ".psd1"),
            $"@{{ RootModule = 'input.psm1'; FunctionsToExport = @('Get-PublicValue'); CmdletsToExport = @(); VariablesToExport = @(); AliasesToExport = @(); {key} = @('{manifestPath}') }}");

        var result = BuildManifestFixture(fixture, "PowerForge.PortableManifestPath");

        Assert.True(result.Succeeded, result.Error + Environment.NewLine + result.BuildOutput);
        Assert.True(File.Exists(Path.Combine(Path.GetDirectoryName(result.ArtifactPath!)!, directory, fileName)));
    }

    [Fact]
    public void Build_PreservesNamedExternalRequiredAssemblyWithoutTreatingItAsAFile()
    {
        using var fixture = ArtifactFixture.Create("function Get-PublicValue { return 1 }", ".psm1");
        File.WriteAllText(Path.ChangeExtension(fixture.ScriptPath, ".psd1"),
            "@{ RootModule = 'input.psm1'; ModuleVersion = '1.0.0'; GUID = 'da7fd1ed-759a-4168-b5cb-bd1ee3ba68cd'; FunctionsToExport = @('Get-PublicValue'); CmdletsToExport = @(); VariablesToExport = @(); AliasesToExport = @(); RequiredAssemblies = @('System.Xml') }");

        var result = BuildManifestFixture(fixture, "PowerForge.ExternalAssembly");

        Assert.True(result.Succeeded, result.Error + Environment.NewLine + result.BuildOutput);
        var manifest = File.ReadAllText(Path.ChangeExtension(result.ArtifactPath!, ".psd1"));
        Assert.Contains("System.Xml", manifest, StringComparison.Ordinal);
    }

    [Fact]
    public void Build_RejectsLinkedManifestFileReferenceBeforePublication()
    {
        using var fixture = ArtifactFixture.Create("function Get-PublicValue { return 1 }", ".psm1");
        var outsidePath = Path.Combine(Path.GetTempPath(), "PowerForge.Tests", Guid.NewGuid().ToString("N") + ".format.ps1xml");
        Directory.CreateDirectory(Path.GetDirectoryName(outsidePath)!);
        File.WriteAllText(outsidePath, "<Configuration />");
        var linkPath = Path.Combine(fixture.RootPath, "linked.format.ps1xml");
        try
        {
            File.CreateSymbolicLink(linkPath, outsidePath);
        }
        catch (UnauthorizedAccessException)
        {
            File.Delete(outsidePath);
            return;
        }
        catch (PlatformNotSupportedException)
        {
            File.Delete(outsidePath);
            return;
        }

        try
        {
            File.WriteAllText(Path.ChangeExtension(fixture.ScriptPath, ".psd1"),
                "@{ RootModule = 'input.psm1'; FunctionsToExport = @('Get-PublicValue'); CmdletsToExport = @(); VariablesToExport = @(); AliasesToExport = @(); FormatsToProcess = @('linked.format.ps1xml') }");
            var result = BuildManifestFixture(fixture, "PowerForge.LinkedManifestReference");

            Assert.False(result.Succeeded);
            Assert.Contains("symbolic link or junction", result.Error, StringComparison.OrdinalIgnoreCase);
            Assert.Empty(Directory.EnumerateFileSystemEntries(fixture.OutputPath));
        }
        finally
        {
            File.Delete(outsidePath);
        }
    }

    [Fact]
    public void Build_RejectsManifestFileReferenceThatCollidesWithGeneratedAssembly()
    {
        using var fixture = ArtifactFixture.Create("function Get-PublicValue { return 1 }", ".psm1");
        const string artifactName = "PowerForge.CollidingManifest";
        File.WriteAllText(Path.Combine(Path.GetDirectoryName(fixture.ScriptPath)!, artifactName + ".dll"), "source dependency");
        File.WriteAllText(Path.ChangeExtension(fixture.ScriptPath, ".psd1"),
            $"@{{ RootModule = 'input.psm1'; FunctionsToExport = @('Get-PublicValue'); CmdletsToExport = @(); VariablesToExport = @(); AliasesToExport = @(); FileList = @('{artifactName}.dll') }}");
        var result = BuildManifestFixture(fixture, artifactName);

        Assert.False(result.Succeeded);
        Assert.Contains("collides with a generated compilation artifact", result.Error, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(Directory.EnumerateFileSystemEntries(fixture.OutputPath));
    }

    [Fact]
    public void Build_HybridModuleRewritesManifestFileListForGeneratedLayout()
    {
        using var fixture = ArtifactFixture.Create(
            "function Get-PublicValue { return 1 }; function Get-FallbackValue { throw 'fallback' }",
            ".psm1");
        var assets = Directory.CreateDirectory(Path.Combine(fixture.RootPath, "Assets"));
        File.WriteAllText(Path.Combine(assets.FullName, "data.txt"), "payload");
        File.WriteAllText(
            Path.ChangeExtension(fixture.ScriptPath, ".psd1"),
            "@{ RootModule = 'input.psm1'; FunctionsToExport = @('Get-PublicValue', 'Get-FallbackValue'); CmdletsToExport = @(); VariablesToExport = @(); AliasesToExport = @(); FileList = @('input.psm1', 'Assets/data.txt') }");
        const string artifactName = "PowerForge.FileListManifest";

        var result = new PowerShellCompilationArtifactBuilder().Build(new PowerShellCompilationBuildSpec(
            fixture.ScriptPath,
            fixture.OutputPath,
            artifactName,
            PowerShellCompilationArtifactKind.BinaryModule,
            PowerShellCompilationMode.Hybrid, allowUnreviewedDependencyResolution: true));

        Assert.True(result.Succeeded, result.Error + Environment.NewLine + result.BuildOutput);
        var fileList = ModuleManifestValueReader.ReadTopLevelStringOrArray(result.ArtifactPath!, "FileList");
        Assert.DoesNotContain("input.psm1", fileList, StringComparer.OrdinalIgnoreCase);
        Assert.Contains(artifactName + ".psm1", fileList, StringComparer.OrdinalIgnoreCase);
        Assert.Contains(artifactName + ".dll", fileList, StringComparer.OrdinalIgnoreCase);
        Assert.Contains("Assets/data.txt", fileList, StringComparer.OrdinalIgnoreCase);
        Assert.True(File.Exists(Path.Combine(Path.GetDirectoryName(result.ArtifactPath!)!, "Assets", "data.txt")));
    }

    [Fact]
    public void Build_HybridModuleCopiesDirectoryEntriesDeclaredByFileList()
    {
        using var fixture = ArtifactFixture.Create(
            "function Get-PublicValue { return 1 }; function Get-FallbackValue { throw 'fallback' }",
            ".psm1");
        var nested = Directory.CreateDirectory(Path.Combine(fixture.RootPath, "Assets", "Nested"));
        File.WriteAllText(Path.Combine(nested.FullName, "data.txt"), "payload");
        File.WriteAllText(
            Path.ChangeExtension(fixture.ScriptPath, ".psd1"),
            "@{ RootModule = 'input.psm1'; FunctionsToExport = @('Get-PublicValue', 'Get-FallbackValue'); CmdletsToExport = @(); VariablesToExport = @(); AliasesToExport = @(); FileList = @('Assets') }");

        var result = new PowerShellCompilationArtifactBuilder().Build(new PowerShellCompilationBuildSpec(
            fixture.ScriptPath,
            fixture.OutputPath,
            "PowerForge.FileListDirectory",
            PowerShellCompilationArtifactKind.BinaryModule,
            PowerShellCompilationMode.Hybrid,
            allowUnreviewedDependencyResolution: true));

        Assert.True(result.Succeeded, result.Error + Environment.NewLine + result.BuildOutput);
        Assert.True(File.Exists(Path.Combine(Path.GetDirectoryName(result.ArtifactPath!)!, "Assets", "Nested", "data.txt")));
        Assert.Contains("Assets", ModuleManifestValueReader.ReadTopLevelStringOrArray(result.ArtifactPath!, "FileList"), StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public void Build_HybridModulePreservesExternalNestedModuleSpecificationWithoutFileStaging()
    {
        using var fixture = ArtifactFixture.Create(
            "function Get-PublicValue { return 1 }; function Get-FallbackValue { try { return 2 } catch { return 3 } }",
            ".psm1");
        File.WriteAllText(
            Path.ChangeExtension(fixture.ScriptPath, ".psd1"),
            "@{ RootModule = 'input.psm1'; FunctionsToExport = @('Get-PublicValue', 'Get-FallbackValue'); CmdletsToExport = @(); VariablesToExport = @(); AliasesToExport = @(); NestedModules = @(@{ ModuleName = 'External.Tools'; ModuleVersion = '1.0' }) }");

        var result = new PowerShellCompilationArtifactBuilder().Build(new PowerShellCompilationBuildSpec(
            fixture.ScriptPath,
            fixture.OutputPath,
            "PowerForge.ExternalNestedModule",
            PowerShellCompilationArtifactKind.BinaryModule,
            PowerShellCompilationMode.Hybrid, allowUnreviewedDependencyResolution: true));

        Assert.True(result.Succeeded, result.Error + Environment.NewLine + result.BuildOutput);
        var generatedManifest = File.ReadAllText(result.ArtifactPath!);
        Assert.Contains("ModuleName = 'External.Tools'", generatedManifest, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(result.Manifest!.Files, file =>
            file.Path.EndsWith("External.Tools", StringComparison.OrdinalIgnoreCase));
    }

    private static PowerShellCompilationBuildResult BuildManifestFixture(ArtifactFixture fixture, string artifactName)
        => new PowerShellCompilationArtifactBuilder().Build(new PowerShellCompilationBuildSpec(
            fixture.ScriptPath,
            fixture.OutputPath,
            artifactName,
            PowerShellCompilationArtifactKind.BinaryModule,
            PowerShellCompilationMode.Strict, allowUnreviewedDependencyResolution: true));

    private static (int ExitCode, string StandardOutput, string StandardError) RunPowerShell(params string[] arguments)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = "pwsh",
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        foreach (var argument in arguments) startInfo.ArgumentList.Add(argument);
        using var process = Process.Start(startInfo)!;
        var standardOutput = process.StandardOutput.ReadToEnd();
        var standardError = process.StandardError.ReadToEnd();
        Assert.True(process.WaitForExit(60_000), "PowerShell module import did not exit within 60 seconds.");
        return (process.ExitCode, standardOutput, standardError);
    }
}
