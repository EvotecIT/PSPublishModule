using PowerForge;
using System.Diagnostics;
using System.Text.Json;
using Xunit;

namespace PowerForge.Tests;

public sealed partial class PowerShellCompilationArtifactBuilderTests
{
    [Fact]
    public void Build_EmitSourcePublishesHashedRebuildableProject()
    {
        using var fixture = ArtifactFixture.Create(
            "function Get-GeneratedProof {\n" +
            "    param([int] $Value)\n" +
            "    [int] $next = $Value\n" +
            "    $next += 1\n" +
            "    return $next\n" +
            "}");
        var spec = new PowerShellCompilationBuildSpec(
            fixture.ScriptPath,
            fixture.OutputPath,
            "GeneratedProof",
            PowerShellCompilationArtifactKind.Library,
            PowerShellCompilationMode.Strict, allowUnreviewedDependencyResolution: true)
        {
            EmitSource = true
        };

        var result = new PowerShellCompilationArtifactBuilder().Build(spec);

        Assert.True(result.Succeeded, result.Error + Environment.NewLine + result.BuildOutput);
        Assert.Equal(Path.Combine(fixture.OutputPath, "GeneratedProof.generated"), result.GeneratedSourcePath);
        Assert.Equal(result.GeneratedSourcePath, result.Manifest!.GeneratedSourcePath);
        PowerShellCompilationDebugSourceAssert.HasPortableAuthoredSource(
            Path.ChangeExtension(result.ArtifactPath!, ".pdb"), fixture.ScriptPath, fixture.RootPath);
        Assert.True(File.Exists(Path.Combine(result.GeneratedSourcePath!, "CompiledPowerShell.cs")));
        Assert.True(File.Exists(Path.Combine(result.GeneratedSourcePath!, "GeneratedProof.csproj")));
        Assert.True(File.Exists(Path.Combine(result.GeneratedSourcePath!, "Directory.Build.props")));
        Assert.True(File.Exists(Path.Combine(result.GeneratedSourcePath!, "Directory.Build.targets")));
        Assert.True(File.Exists(Path.Combine(result.GeneratedSourcePath!, "Directory.Packages.props")));
        Assert.True(File.Exists(Path.Combine(result.GeneratedSourcePath!, "global.json")));
        var mappedDocumentId = PowerShellSourceParser.CreateDocumentId(fixture.ScriptPath, fixture.RootPath);
        Assert.Equal(File.ReadAllBytes(fixture.ScriptPath), File.ReadAllBytes(Path.Combine(result.GeneratedSourcePath!, mappedDocumentId)));
        var sourceMapPath = Path.Combine(result.GeneratedSourcePath!, "source-map.json");
        Assert.True(File.Exists(sourceMapPath));
        using (var sourceMap = JsonDocument.Parse(File.ReadAllText(sourceMapPath)))
        {
            Assert.Equal(2, sourceMap.RootElement.GetProperty("schemaVersion").GetInt32());
            Assert.Equal("input.ps1", sourceMap.RootElement.GetProperty("rootSource").GetString());
            var method = Assert.Single(sourceMap.RootElement.GetProperty("methods").EnumerateArray());
            Assert.Equal("Get-GeneratedProof", method.GetProperty("powershellName").GetString());
            Assert.Equal("input.ps1", method.GetProperty("sourceFile").GetString());
            Assert.Equal(1, method.GetProperty("sourceLine").GetInt32());
            Assert.Equal("CompiledPowerShell.cs", method.GetProperty("generatedFile").GetString());
            Assert.True(method.GetProperty("generatedMethodLine").GetInt32() > 0);
            var methodSource = method.GetProperty("sourceRange");
            Assert.Equal(1, methodSource.GetProperty("startLine").GetInt32());
            Assert.Equal(6, methodSource.GetProperty("endLine").GetInt32());
            var statements = method.GetProperty("statements").EnumerateArray().ToArray();
            Assert.NotEmpty(statements);
            Assert.Contains(statements, statement =>
                statement.GetProperty("sourceRange").GetProperty("startLine").GetInt32() == 3);
            Assert.All(statements, statement =>
            {
                var source = statement.GetProperty("sourceRange");
                var generated = statement.GetProperty("generatedRange");
                Assert.True(source.GetProperty("startColumn").GetInt32() > 0);
                Assert.True(source.GetProperty("endColumn").GetInt32() > 0);
                Assert.True(generated.GetProperty("startLine").GetInt32() >= method.GetProperty("generatedMethodLine").GetInt32());
                Assert.True(generated.GetProperty("endLine").GetInt32() >= generated.GetProperty("startLine").GetInt32());
            });
            PowerShellCompilationSourceMapAssert.PointsToEmittedCode(result.GeneratedSourcePath!, sourceMap);
        }
        Assert.Contains(result.Manifest.Files, file => file.Role == "GeneratedSource" && file.Path.EndsWith("CompiledPowerShell.cs", StringComparison.Ordinal));
        Assert.Contains(result.Manifest.Files, file => file.Role == "GeneratedProject" && file.Path.EndsWith("GeneratedProof.csproj", StringComparison.Ordinal));
        Assert.Contains(result.Manifest.Files, file => file.Role == "GeneratedSourceMap" && file.Path.EndsWith("source-map.json", StringComparison.Ordinal));
        Assert.Equal(4, result.Manifest.Files.Count(file => file.Role == "GeneratedBuildIsolation"));
        Assert.All(
            result.Manifest.Files.Where(file => file.Path.StartsWith(result.GeneratedSourcePath!, StringComparison.OrdinalIgnoreCase)),
            file =>
            {
                Assert.NotEmpty(file.Sha256);
                Assert.Equal(new FileInfo(file.Path).Length, file.SizeBytes);
            });
    }

    [Fact]
    public void Build_EmittedProjectIsShieldedFromAncestorMsBuildAndSdkPolicy()
    {
        using var fixture = ArtifactFixture.Create(
            "function Get-IsolatedProof { return 42 }\n" +
            "function Get-NullableEnvironmentProof { param([string] $Name) return [Environment]::GetEnvironmentVariable($Name, [EnvironmentVariableTarget]::Process) }\n" +
            "function Get-LegacyMemberProof { return [TimeZone]::CurrentTimeZone.StandardName }");
        File.WriteAllText(Path.Combine(fixture.RootPath, "Directory.Build.targets"), "<Project><Target Name=\"RejectInheritedBuild\" BeforeTargets=\"Build\"><Error Text=\"ancestor target imported\" /></Target></Project>");
        File.WriteAllText(Path.Combine(fixture.RootPath, "Directory.Packages.props"), "<Project><PropertyGroup><ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally></PropertyGroup></Project>");
        File.WriteAllText(Path.Combine(fixture.RootPath, "global.json"), "{ \"sdk\": { \"version\": \"3.1.100\", \"rollForward\": \"disable\" } }");
        var result = new PowerShellCompilationArtifactBuilder().Build(new PowerShellCompilationBuildSpec(
            fixture.ScriptPath,
            fixture.OutputPath,
            "GeneratedIsolation",
            PowerShellCompilationArtifactKind.Library,
            PowerShellCompilationMode.Strict, allowUnreviewedDependencyResolution: true)
        {
            EmitSource = true
        });
        Assert.True(result.Succeeded, result.Error + Environment.NewLine + result.BuildOutput);

        var startInfo = new ProcessStartInfo
        {
            FileName = "dotnet",
            WorkingDirectory = result.GeneratedSourcePath!,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        startInfo.ArgumentList.Add("build");
        startInfo.ArgumentList.Add("GeneratedIsolation.csproj");
        startInfo.ArgumentList.Add("-c");
        startInfo.ArgumentList.Add("Release");
        startInfo.ArgumentList.Add("/p:ContinuousIntegrationBuild=true");
        using var process = Process.Start(startInfo)!;
        var output = process.StandardOutput.ReadToEnd();
        var error = process.StandardError.ReadToEnd();
        Assert.True(process.WaitForExit(120_000), "Independent generated-project rebuild did not exit within 120 seconds.");
        Assert.True(process.ExitCode == 0, error + Environment.NewLine + output);
        Assert.DoesNotContain("ancestor target imported", output + error, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("warning CS", output + error, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("net10.0", "10.0.16")]
    public void Build_EmittedBinaryModulePinsServicedSecurityXmlDependency(string targetFramework, string expectedVersion)
    {
        using var fixture = ArtifactFixture.Create("function Get-SecurityDependencyProof { return 42 }");
        var result = new PowerShellCompilationArtifactBuilder().Build(new PowerShellCompilationBuildSpec(
            fixture.ScriptPath,
            fixture.OutputPath,
            "GeneratedSecurityDependency",
            PowerShellCompilationArtifactKind.BinaryModule,
            PowerShellCompilationMode.Strict, allowUnreviewedDependencyResolution: true)
        {
            EmitSource = true,
            TargetFramework = targetFramework
        });

        Assert.True(result.Succeeded, result.Error + Environment.NewLine + result.BuildOutput);
        var project = File.ReadAllText(Path.Combine(result.GeneratedSourcePath!, "GeneratedSecurityDependency.csproj"));
        Assert.Contains($"<PackageReference Include=\"System.Security.Cryptography.Xml\" Version=\"{expectedVersion}\"", project, StringComparison.Ordinal);
        Assert.Contains("ExcludeAssets=\"runtime\"", project, StringComparison.Ordinal);
    }

    [Fact]
    public void Build_EmittedPackagedExecutablePinsServicedSecurityXmlDependency()
    {
        using var fixture = ArtifactFixture.Create("param([int] $Value); return $Value");
        var result = new PowerShellCompilationArtifactBuilder().Build(new PowerShellCompilationBuildSpec(
            fixture.ScriptPath,
            fixture.OutputPath,
            "GeneratedPackagedSecurityDependency",
            PowerShellCompilationArtifactKind.Executable,
            PowerShellCompilationMode.Package, allowUnreviewedDependencyResolution: true)
        {
            EmitSource = true,
            TargetFramework = "net10.0"
        });

        Assert.True(result.Succeeded, result.Error + Environment.NewLine + result.BuildOutput);
        var project = File.ReadAllText(Path.Combine(result.GeneratedSourcePath!, "GeneratedPackagedSecurityDependency.csproj"));
        Assert.Contains("<PackageReference Include=\"System.Security.Cryptography.Xml\" Version=\"10.0.16\"", project, StringComparison.Ordinal);
        var compilerPackages = result.Manifest!.DependencyGraph!.Nodes
            .Where(static node => node.Kind == PowerShellCompilationDependencyNodeKind.NuGetPackage)
            .ToArray();
        Assert.Contains(compilerPackages, static node =>
            node.Identity.Name == "Microsoft.PowerShell.SDK" &&
            node.Identity.Version == "7.6.11" &&
            node.Identity.ContentHashAlgorithm == "SHA-512" &&
            !string.IsNullOrWhiteSpace(node.Identity.ContentHash) &&
            node.Roles.HasFlag(PowerShellCompilationDependencyGraphRole.Build));
        Assert.Contains(compilerPackages, static node =>
            node.Identity.Name == "System.Security.Cryptography.Xml" && node.Identity.Version == "10.0.16");
        var provenance = result.Manifest.Files.Single(static file => file.Role == "BuildProvenance");
        using (var document = JsonDocument.Parse(File.ReadAllText(provenance.Path)))
        {
            var resolvedPackages = document.RootElement.GetProperty("resolvedPackages").EnumerateArray().ToArray();
            Assert.Contains(resolvedPackages, static package =>
                package.GetProperty("id").GetString() == "Microsoft.PowerShell.SDK" &&
                package.GetProperty("version").GetString() == "7.6.11" &&
                package.GetProperty("directCompilerReference").GetBoolean());
            Assert.All(resolvedPackages, static package => Assert.False(string.IsNullOrWhiteSpace(package.GetProperty("contentHash").GetString())));
        }
        var sbom = result.Manifest.Files.Single(static file => file.Role == "Sbom");
        using (var document = JsonDocument.Parse(File.ReadAllText(sbom.Path)))
        {
            Assert.Contains(document.RootElement.GetProperty("components").EnumerateArray(), static component =>
                component.TryGetProperty("purl", out var purl) &&
                purl.GetString() == "pkg:nuget/Microsoft.PowerShell.SDK@7.6.11");
        }
    }

    [Fact]
    public void Build_StrictExecutableHostPinsUtf8AndKeepsAotParameterShapeReachable()
    {
        using var fixture = ArtifactFixture.Create("param([Parameter(Mandatory)] [string] $Text); return $Text");
        var result = new PowerShellCompilationArtifactBuilder().Build(new PowerShellCompilationBuildSpec(
            fixture.ScriptPath,
            fixture.OutputPath,
            "GeneratedStrictHost",
            PowerShellCompilationArtifactKind.Executable,
            PowerShellCompilationMode.Strict,
            allowUnreviewedDependencyResolution: true)
        {
            EmitSource = true,
            TargetFramework = "net10.0"
        });

        Assert.True(result.Succeeded, result.Error + Environment.NewLine + result.BuildOutput);
        PowerShellCompilationDebugSourceAssert.HasPortableAuthoredSource(
            Path.ChangeExtension(result.ArtifactPath!, ".pdb"), fixture.ScriptPath, fixture.RootPath);
        var program = File.ReadAllText(Path.Combine(result.GeneratedSourcePath!, "Program.cs"));
        Assert.Contains("private static readonly bool AcceptsSurplusPositionalArguments", program, StringComparison.Ordinal);
        Assert.Contains("Console.InputEncoding = new UTF8Encoding", program, StringComparison.Ordinal);
        Assert.Contains("Console.OutputEncoding = new UTF8Encoding", program, StringComparison.Ordinal);
    }

    [Fact]
    public void Build_StrictExecutableEntrySequencePointUsesAuthoredLinePastLocalFunction()
    {
        using var fixture = ArtifactFixture.Create(
            "function Add-One {\n" +
            "    param([int] $Value)\n" +
            "    [int] $next = $Value + 1\n" +
            "    return $next\n" +
            "}\n\n" +
            "[int] $result = Add-One -Value 6\n" +
            "return $result", compactPath: true);
        var result = new PowerShellCompilationArtifactBuilder().Build(new PowerShellCompilationBuildSpec(
            fixture.ScriptPath, fixture.OutputPath, "GeneratedDebugEntry",
            PowerShellCompilationArtifactKind.Executable, PowerShellCompilationMode.Strict,
            allowUnreviewedDependencyResolution: true)
        {
            EmitSource = true,
            TargetFramework = "net10.0"
        });
        Assert.True(result.Succeeded, result.Error + Environment.NewLine + result.BuildOutput);
        var pdbPath = Path.ChangeExtension(result.ArtifactPath!, ".pdb");
        PowerShellCompilationDebugSourceAssert.HasPortableAuthoredSource(
            pdbPath, fixture.ScriptPath, fixture.RootPath);
        PowerShellCompilationDebugSourceAssert.HasAuthoredSequencePoint(
            pdbPath, fixture.ScriptPath, fixture.RootPath, authoredLine: 7);
        PowerShellCompilationDebugSourceAssert.HasAuthoredSequencePoint(
            pdbPath, fixture.ScriptPath, fixture.RootPath, authoredLine: 8);
        using var map = JsonDocument.Parse(File.ReadAllText(Path.Combine(result.GeneratedSourcePath!, "source-map.json")));
        var entry = Assert.Single(map.RootElement.GetProperty("methods").EnumerateArray(),
            method => method.GetProperty("powershellName").GetString() == "<script>");
        Assert.Equal(1, entry.GetProperty("sourceLine").GetInt32());
        var methodRange = entry.GetProperty("sourceRange");
        Assert.Equal(1, methodRange.GetProperty("startLine").GetInt32());
        Assert.Equal(1, methodRange.GetProperty("startColumn").GetInt32());
        Assert.Equal(8, methodRange.GetProperty("endLine").GetInt32());
        Assert.Equal(15, methodRange.GetProperty("endColumn").GetInt32());
        Assert.Contains(entry.GetProperty("statements").EnumerateArray(), statement =>
            statement.GetProperty("sourceRange").GetProperty("startLine").GetInt32() == 7);
        Assert.Contains(entry.GetProperty("statements").EnumerateArray(), statement =>
            statement.GetProperty("sourceRange").GetProperty("startLine").GetInt32() == 8);
    }

    [Fact]
    public void Build_StrictExecutableMapsComposedPipelineFunctionsToTheirBodies()
    {
        // Each composed stage also has a forwarding overload with the same name.
        static string Stage(string name) =>
            $"function {name} {{\n" +
            "    [CmdletBinding()]\n" +
            "    [OutputType([int])]\n" +
            "    param([Parameter(ValueFromPipeline)][int] $Record)\n" +
            "    begin { Write-Output 7 }\n" +
            "    process { $Record }\n" +
            "    end { 8 }\n" +
            "}\n";
        using var fixture = ArtifactFixture.Create(Stage("Get-First") + Stage("Get-Second") + "1,2 | Get-First | Get-Second");
        var result = new PowerShellCompilationArtifactBuilder().Build(new PowerShellCompilationBuildSpec(
            fixture.ScriptPath, fixture.OutputPath, "GeneratedPipelineStage",
            PowerShellCompilationArtifactKind.Executable, PowerShellCompilationMode.Strict,
            allowUnreviewedDependencyResolution: true)
        {
            EmitSource = true,
            TargetFramework = "net10.0"
        });
        Assert.True(result.Succeeded, result.Error + Environment.NewLine + result.BuildOutput);
        using var map = JsonDocument.Parse(File.ReadAllText(Path.Combine(result.GeneratedSourcePath!, "source-map.json")));
        Assert.All(new[] { "Get-First", "Get-Second" }, name => Assert.Contains(
            map.RootElement.GetProperty("methods").EnumerateArray(), method =>
                method.GetProperty("powershellName").GetString() == name &&
                method.GetProperty("statements").GetArrayLength() > 0));
        PowerShellCompilationSourceMapAssert.PointsToEmittedCode(result.GeneratedSourcePath!, map);
    }

    [Fact]
    public void Build_RebuildWithoutEmitSourceRemovesPriorGeneratedProject()
    {
        using var fixture = ArtifactFixture.Create(
            "function Get-GeneratedProof { param([int] $Value) return $Value }");
        var firstSpec = new PowerShellCompilationBuildSpec(
            fixture.ScriptPath,
            fixture.OutputPath,
            "GeneratedProof",
            PowerShellCompilationArtifactKind.Library,
            PowerShellCompilationMode.Strict, allowUnreviewedDependencyResolution: true)
        {
            EmitSource = true
        };
        var first = new PowerShellCompilationArtifactBuilder().Build(firstSpec);
        Assert.True(first.Succeeded, first.Error + Environment.NewLine + first.BuildOutput);
        Assert.True(Directory.Exists(first.GeneratedSourcePath));

        var second = new PowerShellCompilationArtifactBuilder().Build(new PowerShellCompilationBuildSpec(
            fixture.ScriptPath,
            fixture.OutputPath,
            "GeneratedProof",
            PowerShellCompilationArtifactKind.Library,
            PowerShellCompilationMode.Strict, allowUnreviewedDependencyResolution: true));

        Assert.True(second.Succeeded, second.Error + Environment.NewLine + second.BuildOutput);
        Assert.Null(second.GeneratedSourcePath);
        Assert.False(Directory.Exists(Path.Combine(fixture.OutputPath, "GeneratedProof.generated")));
    }
}
