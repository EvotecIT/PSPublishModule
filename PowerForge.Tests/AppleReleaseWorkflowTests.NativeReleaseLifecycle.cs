using System.Text.Json;

namespace PowerForge.Tests;

public sealed partial class AppleReleaseWorkflowTests
{
    public static IEnumerable<object[]> ReleaseShells()
    {
        yield return ["pwsh"];
        if (OperatingSystem.IsWindows())
            yield return ["powershell"];
    }

    [Theory]
    [MemberData(nameof(ReleaseShells))]
    public void BuildProjectJsonRetainsFailedReleaseAssetsAndExitCode(string shell)
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            string scriptPath = Path.Combine(FindRepoRoot(), "Build", "Build-Project.ps1");
            string command = $$"""
                function dotnet { $global:LASTEXITCODE = 0 }
                function Import-Module { }
                function Invoke-PowerForgeRelease {
                    [pscustomobject]@{
                        Success = $false
                        ErrorMessage = 'registry indexing failed'
                        ReleaseAssetEntries = @(@{ Path = 'original-signed.nupkg'; Category = 'Package'; SourceCommit = 'release-source' })
                        Packages = @{ Result = @{ Release = @{ PublishedPackages = @('original-signed.nupkg') } } }
                        UnifiedGitHubRelease = @{ Success = $false; ErrorMessage = 'HTTP 404' }
                    }
                    throw 'registry indexing failed'
                }
                & '{{scriptPath.Replace("'", "''", StringComparison.Ordinal)}}' -Json
                """;

            var result = Run(shell, root.FullName, "-NoProfile", "-Command", command);

            Assert.Equal(1, result.ExitCode);
            using var receipt = JsonDocument.Parse(result.StandardOutput);
            var release = receipt.RootElement;
            Assert.False(release.GetProperty("Success").GetBoolean());
            Assert.Equal("registry indexing failed", release.GetProperty("ErrorMessage").GetString());
            Assert.Equal("original-signed.nupkg", release.GetProperty("ReleaseAssetEntries")[0].GetProperty("Path").GetString());
            Assert.Equal("original-signed.nupkg", release.GetProperty("Packages").GetProperty("Result")
                .GetProperty("Release").GetProperty("PublishedPackages")[0].GetString());
            Assert.False(release.GetProperty("UnifiedGitHubRelease").GetProperty("Success").GetBoolean());
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public void PrepareMetadataUpdatesOnlyTwelveProjectsManifestAndHelpVersion(bool json, bool nestedModuleConfiguration)
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            string modulePath = Path.Combine(root.FullName, "Module");
            Directory.CreateDirectory(Path.Combine(modulePath, "Docs"));
            Directory.CreateDirectory(Path.Combine(root.FullName, "Build"));
            File.WriteAllText(Path.Combine(modulePath, "Fixture.psm1"), "function Get-Fixture { 'fixture' }\n");
            File.WriteAllText(Path.Combine(modulePath, "Fixture.psd1"), """
                @{
                    RootModule = 'Fixture.psm1'
                    ModuleVersion = '3.0.188'
                    GUID = '10000000-0000-0000-0000-000000000001'
                    FunctionsToExport = @('Get-Fixture')
                }
                """);
            const string readme = "---\r\nModule Name: Fixture\r\nHelp Version: 3.0.188\r\n---\r\n# Fixture\r\nRetained generated command index.\r\n";
            string readmePath = Path.Combine(modulePath, "Docs", "Readme.md");
            File.WriteAllText(readmePath, readme);
            string signedPath = Path.Combine(root.FullName, "signed-staging", "original.nupkg");
            Directory.CreateDirectory(Path.GetDirectoryName(signedPath)!);
            File.WriteAllText(signedPath, "original-signed-bytes");

            var projectNames = Enumerable.Range(1, 12).Select(index => $"Project{index}").ToArray();
            foreach (string name in projectNames)
            {
                Directory.CreateDirectory(Path.Combine(root.FullName, name));
                File.WriteAllText(Path.Combine(root.FullName, name, name + ".csproj"), $$"""
                    <Project Sdk="Microsoft.NET.Sdk"><PropertyGroup>
                    <TargetFramework>net8.0</TargetFramework><VersionPrefix>3.0.188</VersionPrefix>
                    <PackageVersion>3.0.188</PackageVersion><PackageId>{{name}}</PackageId>
                    </PropertyGroup></Project>
                    """);
            }
            var moduleConfiguration = nestedModuleConfiguration ? "Build/powerforge.json" : "powerforge.json";
            var moduleSource = nestedModuleConfiguration ? "../Module" : "Module";
            File.WriteAllText(Path.Combine(root.FullName, moduleConfiguration), $$"""
                {
                  "SchemaVersion": 1,
                  "Build": { "Name": "Fixture", "SourcePath": "{{moduleSource}}", "Version": "3.0.X" },
                  "Install": { "Enabled": true },
                  "Segments": [
                    { "Type": "Manifest", "Configuration": { "ModuleVersion": "3.0.X" } },
                    { "Type": "Documentation", "Configuration": { "Path": "Docs", "PathReadme": "Docs/Readme.md" } }
                  ]
                }
                """);
            string configPath = Path.Combine(root.FullName, "Build", "release.json");
            File.WriteAllText(configPath, JsonSerializer.Serialize(new
            {
                Module = new { RepositoryRoot = "..", ConfigPath = moduleConfiguration, ModuleVersion = "3.0.X" },
                Packages = new
                {
                    RootPath = root.FullName,
                    StagingPath = "signed-staging",
                    CleanStaging = true,
                    VersionBindings = nestedModuleConfiguration
                        ? new[] { new ProjectVersionBinding
                            {
                                Path = "Module/Docs/Readme.md",
                                Project = projectNames[0],
                                Pattern = @"(?m)^Help Version: [^\r\n]*",
                                Replacement = "Help Version: {Version}"
                            } }
                        : Array.Empty<ProjectVersionBinding>(),
                    VersionTracks = new Dictionary<string, object>
                    {
                        ["Fixture"] = new { ExpectedVersion = "3.0.X", AnchorProject = projectNames[0], Projects = projectNames.Skip(1).ToArray() }
                    },
                    ExpectedVersionMapAsInclude = true,
                    UpdateVersions = true,
                    Build = true,
                    PublishNuget = true,
                    PublishGitHub = true
                }
            }));
            var before = Directory.GetFiles(root.FullName, "*", SearchOption.AllDirectories)
                .ToDictionary(path => path, File.ReadAllText);
            string scriptPath = Path.Combine(FindRepoRoot(), "Build", "Build-Project.ps1");
            string binaryPath = typeof(PSPublishModule.InvokeModuleBuildCommand).Assembly.Location;
            string command = $$"""
                $ErrorActionPreference = 'Stop'
                Import-Module '{{binaryPath.Replace("'", "''", StringComparison.Ordinal)}}'
                function dotnet { $global:LASTEXITCODE = 0 }
                function Import-Module { Microsoft.PowerShell.Core\Import-Module '{{binaryPath.Replace("'", "''", StringComparison.Ordinal)}}' -Force }
                & '{{scriptPath.Replace("'", "''", StringComparison.Ordinal)}}' -PrepareMetadata `
                    -ConfigPath '{{configPath.Replace("'", "''", StringComparison.Ordinal)}}' -ModuleVersion 3.0.189
                """;
            var result = Run("pwsh", root.FullName, "-NoProfile", "-Command", command + (json ? " -Json" : string.Empty))
                .EnsureSuccess();
            if (json)
            {
                using var receipt = JsonDocument.Parse(result.StandardOutput);
                Assert.True(receipt.RootElement.GetProperty("Success").GetBoolean());
                Assert.Equal("PrepareMetadata", receipt.RootElement.GetProperty("Operation").GetString());
                Assert.Equal("3.0.189", receipt.RootElement.GetProperty("Version").GetString());
                var module = receipt.RootElement.GetProperty("Module");
                Assert.Equal(JsonValueKind.Object, module.GetProperty("Plan").ValueKind);
                Assert.Equal(JsonValueKind.Object, module.GetProperty("BuildResult").ValueKind);
            }
            else
            {
                Assert.Contains("No export assemblies found for 'Fixture' under staging", result.StandardOutput);
            }

            var changed = before.Keys.Where(path => before[path] != File.ReadAllText(path)).ToArray();
            Assert.Equal(14, changed.Length);
            foreach (string name in projectNames)
            {
                string project = File.ReadAllText(Path.Combine(root.FullName, name, name + ".csproj"));
                Assert.Contains("<VersionPrefix>3.0.189</VersionPrefix>", project);
                Assert.Contains("<PackageVersion>3.0.189</PackageVersion>", project);
            }
            Assert.Contains("3.0.189", File.ReadAllText(Path.Combine(modulePath, "Fixture.psd1")));
            Assert.Equal(readme.Replace("3.0.188", "3.0.189", StringComparison.Ordinal), File.ReadAllText(readmePath));
            Assert.Equal("original-signed-bytes", File.ReadAllText(signedPath));
            Assert.Equal(before[Path.Combine(modulePath, "Fixture.psm1")], File.ReadAllText(Path.Combine(modulePath, "Fixture.psm1")));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }
}
