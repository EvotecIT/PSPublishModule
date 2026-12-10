using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using Xunit;

namespace PowerForge.Tests;

public sealed class DotNetPublishPipelineRunnerBundleTests
{
    [Fact]
    public void ExamplePackageBundleMsi_DeserializesPackageLayoutPrimitives()
    {
        var repoRoot = RepoRootLocator.Find();
        var examplePath = Path.Combine(repoRoot, "Module", "Examples", "DotNetPublish", "Example.PackageBundleMsi.json");

        Assert.True(File.Exists(examplePath), $"Example file not found: {examplePath}");

        var options = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
        options.Converters.Add(new JsonStringEnumConverter());
        var spec = JsonSerializer.Deserialize<DotNetPublishSpec>(File.ReadAllText(examplePath), options);

        Assert.NotNull(spec);
        var bundle = Assert.Single(spec.Bundles);
        Assert.Equal("package", bundle.Id);
        Assert.Equal("Service", bundle.PrimarySubdirectory);
        Assert.Single(bundle.CopyItems);
        Assert.Single(bundle.ModuleIncludes);
        Assert.Single(bundle.GeneratedScripts);
        Assert.Equal("package", Assert.Single(spec.Installers).PrepareFromBundleId);
    }

    [Fact]
    public void Plan_BindsInstallerPrepareFromBundleId_ToMsiPrepareStep()
    {
        var root = CreateTempRoot();
        try
        {
            var app = CreateProject(root, "App/App.csproj");
            var installer = CreateProject(root, "Installer/Package.wixproj");

            var spec = CreateBaseSpec(root, app);
            spec.Bundles = new[]
            {
                new DotNetPublishBundle
                {
                    Id = "portable",
                    PrepareFromTarget = "app"
                }
            };
            spec.Installers = new[]
            {
                new DotNetPublishInstaller
                {
                    Id = "app.msi",
                    PrepareFromTarget = "app",
                    PrepareFromBundleId = "portable",
                    InstallerProjectPath = installer
                }
            };

            var plan = new DotNetPublishPipelineRunner(new NullLogger()).Plan(spec, null);
            var msiPrepare = Assert.Single(plan.Steps, step => step.Kind == DotNetPublishStepKind.MsiPrepare);
            Assert.Equal("portable", msiPrepare.BundleId);
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public void Plan_NormalizesBundlePackageLayoutPrimitives()
    {
        var root = CreateTempRoot();
        try
        {
            var app = CreateProject(root, "App/App.csproj");

            var spec = CreateBaseSpec(root, app);
            spec.Profile = "release";
            spec.Profiles = new[]
            {
                new DotNetPublishProfile
                {
                    Name = "release",
                    Default = true,
                    Targets = new[] { "app" }
                }
            };
            spec.Bundles = new[]
            {
                new DotNetPublishBundle
                {
                    Id = "package",
                    PrepareFromTarget = "app",
                    PrimarySubdirectory = " Service ",
                    CopyItems = new[]
                    {
                        new DotNetPublishBundleCopyItem
                        {
                            SourcePath = " Build/README.md ",
                            DestinationPath = " README.md "
                        }
                    },
                    ModuleIncludes = new[]
                    {
                        new DotNetPublishBundleModuleInclude
                        {
                            ModuleName = " PowerTierBridge ",
                            SourcePath = " Artifacts/Modules/{moduleName} "
                        }
                    },
                    GeneratedScripts = new[]
                    {
                        new DotNetPublishBundleGeneratedScript
                        {
                            Template = "{{CommandName}}",
                            OutputPath = " Scripts/Install-Service.ps1 ",
                            Tokens = new System.Collections.Generic.Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                            {
                                ["CommandName"] = "Install-TierBridgeService"
                            }
                        }
                    }
                }
            };

            var plan = new DotNetPublishPipelineRunner(new NullLogger()).Plan(spec, null);
            var bundle = Assert.Single(plan.Bundles);

            Assert.Equal("Build/README.md", bundle.CopyItems[0].SourcePath);
            Assert.Equal("README.md", bundle.CopyItems[0].DestinationPath);
            Assert.Equal("Service", bundle.PrimarySubdirectory);
            Assert.Equal("PowerTierBridge", bundle.ModuleIncludes[0].ModuleName);
            Assert.Equal("Artifacts/Modules/{moduleName}", bundle.ModuleIncludes[0].SourcePath);
            Assert.Equal("Modules/{moduleName}", bundle.ModuleIncludes[0].DestinationPath);
            Assert.Equal("Scripts/Install-Service.ps1", bundle.GeneratedScripts[0].OutputPath);
            Assert.Equal("Install-TierBridgeService", bundle.GeneratedScripts[0].Tokens["CommandName"]);
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public void Plan_ResolvesBundlePostProcessSigningProfile()
    {
        var root = CreateTempRoot();
        try
        {
            var app = CreateProject(root, "App/App.csproj");

            var spec = CreateBaseSpec(root, app);
            spec.SigningProfiles = new System.Collections.Generic.Dictionary<string, DotNetPublishSignOptions>(StringComparer.OrdinalIgnoreCase)
            {
                ["evotec"] = new DotNetPublishSignOptions
                {
                    Enabled = true,
                    IncludeDlls = true,
                    OverwriteSigned = true,
                    Thumbprint = "ABC123",
                    TimestampUrl = "http://timestamp.example"
                }
            };
            spec.Bundles = new[]
            {
                new DotNetPublishBundle
                {
                    Id = "package",
                    PrepareFromTarget = "app",
                    PostProcess = new DotNetPublishBundlePostProcessOptions
                    {
                        SignProfile = " evotec ",
                        SignPatterns = new[] { " **/*.ps1 ", "**/*.dll" },
                        SignOverrides = new DotNetPublishSignPatch
                        {
                            Description = "TierBridge Package",
                            OverwriteSigned = false
                        }
                    }
                }
            };

            var plan = new DotNetPublishPipelineRunner(new NullLogger()).Plan(spec, null);
            var postProcess = Assert.Single(plan.Bundles).PostProcess;

            Assert.NotNull(postProcess);
            Assert.Equal(new[] { "**/*.ps1", "**/*.dll" }, postProcess!.SignPatterns);
            Assert.NotNull(postProcess.Sign);
            Assert.True(postProcess.Sign!.Enabled);
            Assert.True(postProcess.Sign.IncludeDlls);
            Assert.False(postProcess.Sign.OverwriteSigned);
            Assert.Equal("ABC123", postProcess.Sign.Thumbprint);
            Assert.Equal("http://timestamp.example", postProcess.Sign.TimestampUrl);
            Assert.Equal("TierBridge Package", postProcess.Sign.Description);
            Assert.Null(postProcess.SignProfile);
            Assert.Null(postProcess.SignOverrides);
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public void FindBundleSignTargets_MatchesNestedFilesAndExactPaths()
    {
        var root = CreateTempRoot();
        try
        {
            var bundleRoot = Directory.CreateDirectory(Path.Combine(root, "bundle")).FullName;
            File.WriteAllText(Path.Combine(bundleRoot, "App.exe"), "app");
            File.WriteAllText(Path.Combine(bundleRoot, "RootLibrary.dll"), "dll");
            File.WriteAllText(Path.Combine(bundleRoot, "README.md"), "readme");

            var scripts = Directory.CreateDirectory(Path.Combine(bundleRoot, "Scripts")).FullName;
            File.WriteAllText(Path.Combine(scripts, "Install-TierBridgeService.ps1"), "script");

            var module = Directory.CreateDirectory(Path.Combine(bundleRoot, "Modules", "PowerTierBridge")).FullName;
            File.WriteAllText(Path.Combine(module, "PowerTierBridge.psm1"), "module");
            File.WriteAllText(Path.Combine(module, "PowerTierBridge.psd1"), "manifest");

            var lib = Directory.CreateDirectory(Path.Combine(module, "Lib", "Core")).FullName;
            File.WriteAllText(Path.Combine(lib, "TierBridge.PowerShell.dll"), "dll");
            File.WriteAllText(Path.Combine(lib, "createdump.exe"), "diag");

            var targets = DotNetPublishPipelineRunner.FindBundleSignTargets(
                bundleRoot,
                new[] { "**/*.ps1", "**/*.psm1", "**/*.psd1", "**/*.dll", "App.exe", "createdump.exe" });

            Assert.Equal(7, targets.Length);
            Assert.Contains(targets, path => path.EndsWith("App.exe", StringComparison.OrdinalIgnoreCase));
            Assert.Contains(targets, path => path.EndsWith("RootLibrary.dll", StringComparison.OrdinalIgnoreCase));
            Assert.Contains(targets, path => path.EndsWith("Install-TierBridgeService.ps1", StringComparison.OrdinalIgnoreCase));
            Assert.Contains(targets, path => path.EndsWith("PowerTierBridge.psm1", StringComparison.OrdinalIgnoreCase));
            Assert.Contains(targets, path => path.EndsWith("PowerTierBridge.psd1", StringComparison.OrdinalIgnoreCase));
            Assert.Contains(targets, path => path.EndsWith("TierBridge.PowerShell.dll", StringComparison.OrdinalIgnoreCase));
            Assert.Contains(targets, path => path.EndsWith("createdump.exe", StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(targets, path => path.EndsWith("README.md", StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public void BuildBundle_AppliesPostProcessArchiveDeleteAndMetadata()
    {
        var root = CreateTempRoot();
        try
        {
            var publishDir = Directory.CreateDirectory(Path.Combine(root, "publish", "app")).FullName;
            File.WriteAllText(Path.Combine(publishDir, "App.exe"), "app");
            File.WriteAllText(Path.Combine(publishDir, "createdump.exe"), "diag");
            File.WriteAllText(Path.Combine(publishDir, "notes.pdb"), "symbols");

            var pluginOne = Directory.CreateDirectory(Path.Combine(publishDir, "plugins", "Plugin.One")).FullName;
            var pluginTwo = Directory.CreateDirectory(Path.Combine(publishDir, "plugins", "Plugin.Two")).FullName;
            File.WriteAllText(Path.Combine(pluginOne, "plugin.dll"), "one");
            File.WriteAllText(Path.Combine(pluginTwo, "plugin.dll"), "two");

            var plan = new DotNetPublishPlan
            {
                UseControlledSourceProvenance = true,
                ProjectRoot = root,
                Bundles = new[]
                {
                    new DotNetPublishBundlePlan
                    {
                        Id = "portable",
                        PrepareFromTarget = "app",
                        PostProcess = new DotNetPublishBundlePostProcessOptions
                        {
                            ArchiveDirectories = new[]
                            {
                                new DotNetPublishBundleArchiveRule
                                {
                                    Path = "plugins",
                                    Mode = DotNetPublishBundleArchiveMode.ChildDirectories,
                                    ArchiveNameTemplate = "{name}.ix-plugin.zip",
                                    DeleteSource = true
                                }
                            },
                            DeletePatterns = new[] { "**/*.pdb", "**/createdump.exe" },
                            Metadata = new DotNetPublishBundleMetadataOptions
                            {
                                Path = "portable-bundle.json",
                                Properties = new System.Collections.Generic.Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                                {
                                    ["primaryExecutable"] = "App.exe",
                                    ["bundleName"] = "{bundleId}"
                                }
                            }
                        }
                    }
                }
            };

            var artefacts = new[]
            {
                new DotNetPublishArtefactResult
                {
                    Category = DotNetPublishArtefactCategory.Publish,
                    Target = "app",
                    Framework = "net10.0",
                    Runtime = "win-x64",
                    Style = DotNetPublishStyle.PortableCompat,
                    OutputDir = publishDir,
                    PublishDir = publishDir
                }
            };

            var outputDir = Path.Combine(root, "Artifacts", "Bundles", "portable");
            var step = new DotNetPublishStep
            {
                Key = "bundle:portable:app:net10.0:win-x64:PortableCompat",
                Kind = DotNetPublishStepKind.Bundle,
                BundleId = "portable",
                TargetName = "app",
                Framework = "net10.0",
                Runtime = "win-x64",
                Style = DotNetPublishStyle.PortableCompat,
                BundleOutputPath = outputDir
            };

            var result = InvokeBuildBundle(plan, artefacts, step);

            Assert.NotNull(result);
            Assert.True(File.Exists(Path.Combine(outputDir, "App.exe")));
            Assert.False(File.Exists(Path.Combine(outputDir, "createdump.exe")));
            Assert.False(File.Exists(Path.Combine(outputDir, "notes.pdb")));

            var pluginZipOne = Path.Combine(outputDir, "plugins", "Plugin.One.ix-plugin.zip");
            var pluginZipTwo = Path.Combine(outputDir, "plugins", "Plugin.Two.ix-plugin.zip");
            Assert.True(File.Exists(pluginZipOne));
            Assert.True(File.Exists(pluginZipTwo));
            Assert.False(Directory.Exists(Path.Combine(outputDir, "plugins", "Plugin.One")));
            Assert.False(Directory.Exists(Path.Combine(outputDir, "plugins", "Plugin.Two")));

            using (var archive = ZipFile.OpenRead(pluginZipOne))
            {
                Assert.Contains(archive.Entries, entry => entry.FullName.EndsWith("plugin.dll", StringComparison.OrdinalIgnoreCase));
            }

            var metadataPath = Path.Combine(outputDir, "portable-bundle.json");
            Assert.True(File.Exists(metadataPath));
            var metadata = File.ReadAllText(metadataPath);
            Assert.Contains("\"bundleId\": \"portable\"", metadata, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("\"primaryExecutable\": \"App.exe\"", metadata, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("\"bundleName\": \"portable\"", metadata, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public void BuildBundle_ServiceFileListMatchesFilesLeftAfterPostProcessDeletes()
    {
        var root = CreateTempRoot();
        try
        {
            var publishDir = Directory.CreateDirectory(Path.Combine(root, "publish", "svc")).FullName;
            File.WriteAllText(Path.Combine(publishDir, "Svc.exe"), "svc");
            File.WriteAllText(Path.Combine(publishDir, "Svc.pdb"), "symbols");
            Directory.CreateDirectory(Path.Combine(publishDir, "Templates"));
            File.WriteAllText(Path.Combine(publishDir, "Templates", "Mail.html"), "<p/>");
            new DotNetPublishPipelineRunner(new NullLogger()).ServicePackager.TryCreateServicePackage(
                publishDir, "svc", "win-x64", new DotNetPublishServicePackageOptions { ServiceName = "Svc" });

            var plan = new DotNetPublishPlan
            {
                UseControlledSourceProvenance = true,
                ProjectRoot = root,
                Bundles = new[]
                {
                    new DotNetPublishBundlePlan
                    {
                        Id = "package",
                        PrepareFromTarget = "svc",
                        PrimarySubdirectory = "Service",
                        PostProcess = new DotNetPublishBundlePostProcessOptions { DeletePatterns = new[] { "**/*.pdb" } }
                    }
                }
            };
            var artefacts = new[]
            {
                new DotNetPublishArtefactResult
                {
                    Category = DotNetPublishArtefactCategory.Publish,
                    Target = "svc",
                    Framework = "net10.0",
                    Runtime = "win-x64",
                    Style = DotNetPublishStyle.PortableCompat,
                    OutputDir = publishDir,
                    PublishDir = publishDir
                }
            };
            var outputDir = Path.Combine(root, "Artifacts", "Bundles", "package");
            var step = new DotNetPublishStep
            {
                Key = "bundle:package:svc:net10.0:win-x64:PortableCompat",
                Kind = DotNetPublishStepKind.Bundle,
                BundleId = "package",
                TargetName = "svc",
                Framework = "net10.0",
                Runtime = "win-x64",
                Style = DotNetPublishStyle.PortableCompat,
                BundleOutputPath = outputDir
            };

            InvokeBuildBundle(plan, artefacts, step);

            using var metadata = System.Text.Json.JsonDocument.Parse(
                File.ReadAllText(Path.Combine(outputDir, "Service", "ServicePackage.json")));
            var files = metadata.RootElement.GetProperty("Files").EnumerateArray().Select(file => file.GetString()).ToArray();
            Assert.Equal(
                new[] { "Install-Service.ps1", "ServicePackage.json", "Svc.exe", @"Templates\Mail.html", "Uninstall-Service.ps1" },
                files);
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public void BuildBundle_RefreshesTheFileListOfAnIncludedService()
    {
        var root = CreateTempRoot();
        try
        {
            var runner = new DotNetPublishPipelineRunner(new NullLogger());
            var mainDir = Directory.CreateDirectory(Path.Combine(root, "publish", "main")).FullName;
            File.WriteAllText(Path.Combine(mainDir, "Main.exe"), "main");
            var workerDir = Directory.CreateDirectory(Path.Combine(root, "publish", "worker")).FullName;
            File.WriteAllText(Path.Combine(workerDir, "Worker.exe"), "worker");
            File.WriteAllText(Path.Combine(workerDir, "Worker.pdb"), "symbols");
            runner.ServicePackager.TryCreateServicePackage(
                workerDir, "worker", "win-x64", new DotNetPublishServicePackageOptions { ServiceName = "Worker" });
            var installedState = Path.Combine(workerDir, "ServicePackage.Installed.json");
            File.WriteAllText(installedState, "local upgrade history");

            var plan = new DotNetPublishPlan
            {
                UseControlledSourceProvenance = true,
                ProjectRoot = root,
                Bundles = new[]
                {
                    new DotNetPublishBundlePlan
                    {
                        Id = "package",
                        PrepareFromTarget = "main",
                        PrimarySubdirectory = "Main",
                        Includes = new[] { new DotNetPublishBundleIncludePlan { Target = "worker", Subdirectory = "Worker", Required = true } },
                        PostProcess = new DotNetPublishBundlePostProcessOptions { DeletePatterns = new[] { "**/*.pdb" } }
                    }
                }
            };
            DotNetPublishArtefactResult Artefact(string target, string dir) => new()
            {
                Category = DotNetPublishArtefactCategory.Publish,
                Target = target,
                Framework = "net10.0",
                Runtime = "win-x64",
                Style = DotNetPublishStyle.PortableCompat,
                OutputDir = dir,
                PublishDir = dir
            };
            var outputDir = Path.Combine(root, "Artifacts", "Bundles", "package");
            var step = new DotNetPublishStep
            {
                Key = "bundle:package:main:net10.0:win-x64:PortableCompat",
                Kind = DotNetPublishStepKind.Bundle,
                BundleId = "package",
                TargetName = "main",
                Framework = "net10.0",
                Runtime = "win-x64",
                Style = DotNetPublishStyle.PortableCompat,
                BundleOutputPath = outputDir
            };

            InvokeBuildBundle(plan, new[] { Artefact("main", mainDir), Artefact("worker", workerDir) }, step);

            using var metadata = System.Text.Json.JsonDocument.Parse(
                File.ReadAllText(Path.Combine(outputDir, "Worker", "ServicePackage.json")));
            var files = metadata.RootElement.GetProperty("Files").EnumerateArray().Select(file => file.GetString()).ToArray();
            Assert.DoesNotContain("Worker.pdb", files);
            Assert.Contains("Worker.exe", files);
            Assert.False(File.Exists(Path.Combine(outputDir, "Worker", "ServicePackage.Installed.json")));
            Assert.Equal("local upgrade history", File.ReadAllText(installedState));
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public void BuildBundle_CopiesPackageItemsModulesAndGeneratedScripts()
    {
        var root = CreateTempRoot();
        try
        {
            var publishDir = Directory.CreateDirectory(Path.Combine(root, "publish", "app")).FullName;
            File.WriteAllText(Path.Combine(publishDir, "App.exe"), "app");

            var readmePath = Path.Combine(root, "Build", "README.package.md");
            Directory.CreateDirectory(Path.GetDirectoryName(readmePath)!);
            File.WriteAllText(readmePath, "# Package");

            var moduleRoot = Directory.CreateDirectory(Path.Combine(root, "Artifacts", "Modules", "PowerTierBridge")).FullName;
            File.WriteAllText(Path.Combine(moduleRoot, "PowerTierBridge.psd1"), "@{}");
            File.WriteAllText(Path.Combine(moduleRoot, "PowerTierBridge.psm1"), "");

            var plan = new DotNetPublishPlan
            {
                UseControlledSourceProvenance = true,
                ProjectRoot = root,
                Bundles = new[]
                {
                    new DotNetPublishBundlePlan
                    {
                        Id = "package",
                        PrepareFromTarget = "app",
                        PrimarySubdirectory = "Service",
                        CopyItems = new[]
                        {
                            new DotNetPublishBundleCopyItemPlan
                            {
                                SourcePath = "Build/README.package.md",
                                DestinationPath = "README.md"
                            }
                        },
                        ModuleIncludes = new[]
                        {
                            new DotNetPublishBundleModuleIncludePlan
                            {
                                ModuleName = "PowerTierBridge",
                                SourcePath = "Artifacts/Modules/{moduleName}",
                                DestinationPath = "Modules/{moduleName}"
                            }
                        },
                        GeneratedScripts = new[]
                        {
                            new DotNetPublishBundleGeneratedScriptPlan
                            {
                                Template = "Import-Module \"$PSScriptRoot\\Modules\\{{ModuleName}}\\{{ModuleName}}.psd1\" -Force\r\n{{CommandName}}\r\n",
                                OutputPath = "Install-Service.ps1",
                                Tokens = new System.Collections.Generic.Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                                {
                                    ["ModuleName"] = "PowerTierBridge",
                                    ["CommandName"] = "Install-TierBridgeService"
                                }
                            }
                        }
                    }
                }
            };

            var artefacts = new[]
            {
                new DotNetPublishArtefactResult
                {
                    Category = DotNetPublishArtefactCategory.Publish,
                    Target = "app",
                    Framework = "net10.0",
                    Runtime = "win-x64",
                    Style = DotNetPublishStyle.PortableCompat,
                    OutputDir = publishDir,
                    PublishDir = publishDir
                }
            };

            var outputDir = Path.Combine(root, "Artifacts", "Bundles", "package");
            var step = new DotNetPublishStep
            {
                Key = "bundle:package:app:net10.0:win-x64:PortableCompat",
                Kind = DotNetPublishStepKind.Bundle,
                BundleId = "package",
                TargetName = "app",
                Framework = "net10.0",
                Runtime = "win-x64",
                Style = DotNetPublishStyle.PortableCompat,
                BundleOutputPath = outputDir
            };

            var result = InvokeBuildBundle(plan, artefacts, step);

            Assert.NotNull(result);
            Assert.True(File.Exists(Path.Combine(outputDir, "Service", "App.exe")));
            Assert.False(File.Exists(Path.Combine(outputDir, "App.exe")));
            Assert.True(File.Exists(Path.Combine(outputDir, "README.md")));
            Assert.True(File.Exists(Path.Combine(outputDir, "Modules", "PowerTierBridge", "PowerTierBridge.psd1")));

            var generatedScript = Path.Combine(outputDir, "Install-Service.ps1");
            Assert.True(File.Exists(generatedScript));
            var script = File.ReadAllText(generatedScript);
            Assert.Contains("PowerTierBridge.psd1", script, StringComparison.Ordinal);
            Assert.Contains("Install-TierBridgeService", script, StringComparison.Ordinal);
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public void BuildBundle_SignedZipEmitsPublisherBoundCompletePayloadInventory()
    {
        if (!DotNetPublishPaths.IsWindows()) return;
        var root = CreateTempRoot();
        try
        {
            string projectPath = CreateSignedBundleProject(root);
            string sourceRevision = RunGit(root, "rev-parse", "HEAD").Trim();
            string publishDir = Directory.CreateDirectory(Path.Combine(root, "publish", "app")).FullName;
            string executable = Path.Combine(publishDir, "PowerForge.Tests.dll");
            File.Copy(typeof(DotNetPublishPipelineRunnerBundleTests).Assembly.Location, executable);
            File.WriteAllText(Path.Combine(publishDir, "runtime-data.json"), "{\"data\":true}");
            File.WriteAllText(
                Path.Combine(root, "source.zip") + PowerForgePortablePayloadInventory.DirectInventorySuffix,
                "source inventory");
            File.WriteAllText(
                Path.Combine(root, "source.zip") + PowerForgePortablePayloadInventory.DirectSignatureSuffix,
                "source signature");
            string outputDir = Path.Combine(root, "Artifacts", "Bundles", "package");
            string zipPath = Path.Combine(root, "Artifacts", "Bundles", "package.zip");
            var sign = new DotNetPublishSignOptions
            {
                Enabled = true,
                IncludeDlls = true,
                SubjectName = "CN=Publisher"
            };
            var plan = new DotNetPublishPlan
            {
                UseControlledSourceProvenance = true,
                ProjectRoot = root,
                SourceRevision = sourceRevision,
                Targets =
                [
                    new DotNetPublishTargetPlan
                    {
                        Name = "app",
                        Kind = DotNetPublishTargetKind.Cli,
                        ExecutableIdentities = new[] { "PowerForge.Tests" },
                        Publish = new DotNetPublishPublishOptions { Sign = sign, Zip = true },
                        ProjectPath = projectPath,
                        Combinations = new[] { new DotNetPublishTargetCombination { Framework = "net10.0", Runtime = "win-x64", Style = DotNetPublishStyle.PortableCompat } }
                    }
                ],
                Bundles =
                [
                    new DotNetPublishBundlePlan
                    {
                        Id = "package",
                        PrepareFromTarget = "app",
                        Zip = true
                    }
                ]
            };
            var artefacts = new[]
            {
                new DotNetPublishArtefactResult
                {
                    Category = DotNetPublishArtefactCategory.Publish,
                    Target = "app",
                    Kind = DotNetPublishTargetKind.Cli,
                    Framework = "net10.0",
                    Runtime = "win-x64",
                    Style = DotNetPublishStyle.PortableCompat,
                    OutputDir = publishDir,
                    PublishDir = publishDir,
                    ExePath = executable,
                    EvidencePaths = new[]
                    {
                        Path.Combine(root, "source.zip") + PowerForgePortablePayloadInventory.DirectInventorySuffix,
                        Path.Combine(root, "source.zip") + PowerForgePortablePayloadInventory.DirectSignatureSuffix
                    }
                }
            };
            var step = new DotNetPublishStep
            {
                Key = "bundle:package:app:net10.0:win-x64:PortableCompat",
                Kind = DotNetPublishStepKind.Bundle,
                BundleId = "package",
                TargetName = "app",
                Framework = "net10.0",
                Runtime = "win-x64",
                Style = DotNetPublishStyle.PortableCompat,
                BundleOutputPath = outputDir,
                BundleZipPath = zipPath
            };
            var runner = new DotNetPublishPipelineRunner(
                new NullLogger(),
                new BundleProcessRunner(_ => throw new InvalidOperationException("Process execution was not expected.")),
                _ => true,
                signPortableInventory: (_, _) => new byte[] { 1 },
                signatureMatchesPublisher: (_, _) => true,
                readAuthenticodeSignature: _ => new DotNetPublishReleaseArtifactVerifier.AuthenticodeResult(
                    true,
                    0,
                    "CN=Publisher",
                    "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"));

            DotNetPublishArtefactResult result = runner.BuildBundle(plan, artefacts, step);

            Assert.Equal(1, result.SignedFiles);
            Assert.True(File.Exists(result.ZipPath));
            using (ZipArchive archive = ZipFile.OpenRead(result.ZipPath!))
            {
                Assert.DoesNotContain(archive.Entries, entry => entry.FullName == PowerForgePortablePayloadInventory.InventoryFileName);
                Assert.DoesNotContain(archive.Entries, entry => entry.FullName == PowerForgePortablePayloadInventory.SignatureFileName);
                Assert.Equal(new[] { zipPath + PowerForgePortablePayloadInventory.DirectInventorySuffix,
                    zipPath + PowerForgePortablePayloadInventory.DirectSignatureSuffix }, result.EvidencePaths);
                using Stream inventoryStream = File.OpenRead(result.EvidencePaths[0]);
                PowerForgePortablePayloadInventory inventory = JsonSerializer.Deserialize<PowerForgePortablePayloadInventory>(inventoryStream)!;
                Assert.Equal(5, inventory.SchemaVersion);
                Assert.Equal("app", inventory.Target);
                Assert.Equal("package", inventory.BundleId);
                Assert.Contains(inventory.Entries, entry => entry.Path == "runtime-data.json");
                Assert.Contains(inventory.SignedFilePaths, path => path == "PowerForge.Tests.dll");
            }

            using (ZipArchive mutableArchive = ZipFile.Open(result.ZipPath!, ZipArchiveMode.Update))
            {
                ZipArchiveEntry hookOutput = mutableArchive.CreateEntry("after-hook.txt");
                using StreamWriter writer = new(hookOutput.Open());
                writer.Write("added after bundle creation");
            }

            runner.FinalizePortableEvidence(
                plan,
                new[]
                {
                    result,
                    new DotNetPublishArtefactResult
                    {
                        Category = DotNetPublishArtefactCategory.Installer,
                        OutputDir = publishDir,
                        PublishDir = publishDir
                    }
                });

            using (ZipArchive finalizedArchive = ZipFile.OpenRead(result.ZipPath!))
            {
                Assert.DoesNotContain(finalizedArchive.Entries, entry => entry.FullName == PowerForgePortablePayloadInventory.InventoryFileName);
                using Stream finalizedInventoryStream = File.OpenRead(result.EvidencePaths[0]);
                PowerForgePortablePayloadInventory finalizedInventory =
                    JsonSerializer.Deserialize<PowerForgePortablePayloadInventory>(finalizedInventoryStream)!;
                Assert.Contains(finalizedInventory.Entries, entry => entry.Path == "after-hook.txt");
            }

            using (ZipArchive mutableArchive = ZipFile.Open(result.ZipPath!, ZipArchiveMode.Update))
            {
                ZipArchiveEntry unsignedExecutable = mutableArchive.CreateEntry("after-hook.exe");
                using StreamWriter writer = new(unsignedExecutable.Open());
                writer.Write("unsigned executable added after signing");
            }

            InvalidOperationException exception = Assert.Throws<InvalidOperationException>(() =>
                runner.FinalizePortableEvidence(
                    plan,
                    new[]
                    {
                        result,
                        new DotNetPublishArtefactResult
                        {
                            Category = DotNetPublishArtefactCategory.Installer,
                            OutputDir = publishDir,
                            PublishDir = publishDir
                        }
                    }));
            Assert.Contains("after publisher signing", exception.Message, StringComparison.OrdinalIgnoreCase);

            byte[] previousEvidence = File.ReadAllBytes(result.EvidencePaths[0]);
            using (ZipArchive mutableArchive = ZipFile.Open(result.ZipPath!, ZipArchiveMode.Update))
            {
                mutableArchive.GetEntry("after-hook.exe")!.Delete();
                foreach (string name in new[] { PowerForgePortablePayloadInventory.InventoryFileName,
                             PowerForgePortablePayloadInventory.SignatureFileName })
                {
                    using StreamWriter writer = new(mutableArchive.CreateEntry(name).Open());
                    writer.Write("reserved evidence added by hook");
                }
            }
            InvalidOperationException embeddedEvidence = Assert.Throws<InvalidOperationException>(() =>
                runner.FinalizePortableEvidence(plan, new[] { result }));
            Assert.Contains("embedded release-inventory", embeddedEvidence.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(previousEvidence, File.ReadAllBytes(result.EvidencePaths[0]));
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void BuildBundle_SignedDirectOutputEmitsPublisherBoundMatrixAndSourceEvidence(bool stalePlannedRevision)
    {
        if (!DotNetPublishPaths.IsWindows()) return;
        var root = CreateTempRoot();
        try
        {
            string projectPath = CreateSignedBundleProject(root);
            string sourceRevision = RunGit(root, "rev-parse", "HEAD").Trim();
            string publishDir = Directory.CreateDirectory(Path.Combine(root, "publish", "app")).FullName;
            string executable = Path.Combine(publishDir, "PowerForge.Tests.dll");
            File.Copy(typeof(DotNetPublishPipelineRunnerBundleTests).Assembly.Location, executable);
            File.WriteAllText(
                executable + PowerForgePortablePayloadInventory.DirectInventorySuffix,
                "source inventory");
            File.WriteAllText(
                executable + PowerForgePortablePayloadInventory.DirectSignatureSuffix,
                "source signature");
            string outputDir = Path.Combine(root, "Artifacts", "Bundles", "package");
            var sign = new DotNetPublishSignOptions
            {
                Enabled = true,
                IncludeDlls = true,
                SubjectName = "CN=Publisher"
            };
            var plan = new DotNetPublishPlan
            {
                UseControlledSourceProvenance = !stalePlannedRevision,
                ProjectRoot = root,
                SourceRevision = stalePlannedRevision ? new string('a', 40) : sourceRevision,
                Targets =
                [
                    new DotNetPublishTargetPlan
                    {
                        Name = "app",
                        Kind = DotNetPublishTargetKind.Cli,
                        ExecutableIdentities = new[] { "PowerForge.Tests" },
                        Publish = new DotNetPublishPublishOptions { Sign = sign },
                        ProjectPath = projectPath,
                        Combinations = new[] { new DotNetPublishTargetCombination { Framework = "net10.0", Runtime = "win-x64", Style = DotNetPublishStyle.PortableCompat } }
                    }
                ],
                Bundles =
                [
                    new DotNetPublishBundlePlan
                    {
                        Id = "package",
                        PrepareFromTarget = "app",
                        Zip = false
                    }
                ]
            };
            var artefacts = new[]
            {
                new DotNetPublishArtefactResult
                {
                    Category = DotNetPublishArtefactCategory.Publish,
                    Target = "app",
                    Kind = DotNetPublishTargetKind.Cli,
                    Framework = "net10.0",
                    Runtime = "win-x64",
                    Style = DotNetPublishStyle.PortableCompat,
                    OutputDir = publishDir,
                    PublishDir = publishDir,
                    ExePath = executable,
                    EvidencePaths = new[]
                    {
                        executable + PowerForgePortablePayloadInventory.DirectInventorySuffix,
                        executable + PowerForgePortablePayloadInventory.DirectSignatureSuffix
                    }
                }
            };
            var step = new DotNetPublishStep
            {
                Key = "bundle:package:app:net10.0:win-x64:PortableCompat",
                Kind = DotNetPublishStepKind.Bundle,
                BundleId = "package",
                TargetName = "app",
                Framework = "net10.0",
                Runtime = "win-x64",
                Style = DotNetPublishStyle.PortableCompat,
                BundleOutputPath = outputDir
            };
            var runner = new DotNetPublishPipelineRunner(
                new NullLogger(),
                new BundleProcessRunner(_ => throw new InvalidOperationException("Process execution was not expected.")),
                _ => true,
                signPortableInventory: (_, _) => new byte[] { 1 },
                signatureMatchesPublisher: (_, _) => true,
                readAuthenticodeSignature: _ => new DotNetPublishReleaseArtifactVerifier.AuthenticodeResult(
                    true,
                    0,
                    "CN=Publisher",
                    "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"));

            DotNetPublishArtefactResult result = runner.BuildBundle(plan, artefacts, step);

            Assert.Null(result.ZipPath);
            Assert.NotNull(result.ExePath);
            string inventoryPath = result.ExePath + PowerForgePortablePayloadInventory.DirectInventorySuffix;
            string signaturePath = result.ExePath + PowerForgePortablePayloadInventory.DirectSignatureSuffix;
            Assert.True(File.Exists(inventoryPath));
            Assert.True(File.Exists(signaturePath));
            Assert.Equal(new[] { inventoryPath, signaturePath }, result.EvidencePaths);
            PowerForgePortablePayloadInventory inventory = JsonSerializer.Deserialize<PowerForgePortablePayloadInventory>(
                File.ReadAllBytes(inventoryPath))!;
            Assert.Equal(5, inventory.SchemaVersion);
            Assert.Equal("win-x64", inventory.Runtime);
            Assert.Equal("net10.0", inventory.Framework);
            Assert.Equal("PortableCompat", inventory.Style);
            Assert.False(inventory.SourceDirty);
            Assert.Equal(sourceRevision, inventory.SourceRevision);
            runner.FinalizePortableEvidence(plan, new[] { result });
            var finalized = JsonSerializer.Deserialize<PowerForgePortablePayloadInventory>(File.ReadAllBytes(inventoryPath))!;
            Assert.Equal(sourceRevision, finalized.SourceRevision);
            Assert.Single(inventory.Entries);
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public void BuildBundle_SignedOutputRejectsDirtySourceBeforeAssemblyOrSigning()
    {
        var root = CreateTempRoot();
        try
        {
            string sourceRevision = InitializeGitRepository(root);
            string publishDir = Directory.CreateDirectory(Path.Combine(root, "publish", "app")).FullName;
            File.WriteAllText(Path.Combine(publishDir, "app.exe"), "payload");
            File.AppendAllText(Path.Combine(root, "source.txt"), Environment.NewLine + "changed");
            string outputDir = Path.Combine(root, "Artifacts", "Bundles", "package");
            var plan = new DotNetPublishPlan
            {
                UseControlledSourceProvenance = true,
                ProjectRoot = root,
                SourceRevision = sourceRevision,
                Targets =
                [
                    new DotNetPublishTargetPlan
                    {
                        Name = "app",
                        ExecutableIdentities = ["app"],
                        Publish = new DotNetPublishPublishOptions
                        {
                            Sign = new DotNetPublishSignOptions { Enabled = true }
                        }
                    }
                ],
                Bundles =
                [
                    new DotNetPublishBundlePlan
                    {
                        Id = "package",
                        PrepareFromTarget = "app"
                    }
                ]
            };
            var artefacts = new[]
            {
                new DotNetPublishArtefactResult
                {
                    Category = DotNetPublishArtefactCategory.Publish,
                    Target = "app",
                    Framework = "net8.0",
                    Runtime = "win-x64",
                    Style = DotNetPublishStyle.PortableCompat,
                    OutputDir = publishDir,
                    PublishDir = publishDir
                }
            };
            var step = new DotNetPublishStep
            {
                Key = "bundle",
                Kind = DotNetPublishStepKind.Bundle,
                BundleId = "package",
                TargetName = "app",
                Framework = "net8.0",
                Runtime = "win-x64",
                Style = DotNetPublishStyle.PortableCompat,
                BundleOutputPath = outputDir
            };
            var runner = new DotNetPublishPipelineRunner(
                new NullLogger(),
                new BundleProcessRunner(_ => throw new InvalidOperationException("Process execution was not expected.")));

            InvalidOperationException exception = Assert.Throws<InvalidOperationException>(() =>
                runner.BuildBundle(plan, artefacts, step));

            Assert.Contains("portable signing is blocked", exception.Message, StringComparison.OrdinalIgnoreCase);
            Assert.False(Directory.Exists(outputDir));
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public void Plan_PublishesBundleIncludesBeforeBundleStep()
    {
        var root = CreateTempRoot();
        try
        {
            var app = CreateProject(root, "App/App.csproj");
            var cli = CreateProject(root, "Cli/Cli.csproj");

            var spec = CreateBaseSpec(root, app);
            spec.Targets = new[]
            {
                spec.Targets[0],
                new DotNetPublishTarget
                {
                    Name = "cli",
                    ProjectPath = cli,
                    Publish = new DotNetPublishPublishOptions
                    {
                        Framework = "net10.0",
                        Runtimes = new[] { "win-x64" },
                        Styles = new[] { DotNetPublishStyle.AotSpeed },
                        UseStaging = false
                    }
                }
            };
            spec.Bundles = new[]
            {
                new DotNetPublishBundle
                {
                    Id = "package",
                    PrepareFromTarget = "app",
                    Includes = new[]
                    {
                        new DotNetPublishBundleInclude
                        {
                            Target = "cli",
                            Style = DotNetPublishStyle.AotSpeed,
                            Subdirectory = "CLI"
                        }
                    }
                }
            };

            var plan = new DotNetPublishPipelineRunner(new NullLogger()).Plan(spec, null);
            var keys = plan.Steps.Select(step => step.Key).ToArray();

            var cliPublish = Array.FindIndex(keys, key => key.StartsWith("publish:cli:", StringComparison.OrdinalIgnoreCase));
            var appPublish = Array.FindIndex(keys, key => key.StartsWith("publish:app:", StringComparison.OrdinalIgnoreCase));
            var bundle = Array.FindIndex(keys, key => key.StartsWith("bundle:package:", StringComparison.OrdinalIgnoreCase));

            Assert.True(cliPublish >= 0);
            Assert.True(appPublish >= 0);
            Assert.True(bundle > appPublish);
            Assert.True(bundle > cliPublish);
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public void BuildBundle_RejectsPostProcessPathsOutsideBundleRoot()
    {
        var root = CreateTempRoot();
        try
        {
            var publishDir = Directory.CreateDirectory(Path.Combine(root, "publish", "app")).FullName;
            File.WriteAllText(Path.Combine(publishDir, "App.exe"), "app");

            var outputDir = Path.Combine(root, "Artifacts", "Bundles", "portable");
            var plan = new DotNetPublishPlan
            {
                UseControlledSourceProvenance = true,
                ProjectRoot = root,
                Bundles = new[]
                {
                    new DotNetPublishBundlePlan
                    {
                        Id = "portable",
                        PrepareFromTarget = "app",
                        PostProcess = new DotNetPublishBundlePostProcessOptions
                        {
                            Metadata = new DotNetPublishBundleMetadataOptions
                            {
                                Path = "../portable_sibling/outside.json"
                            }
                        }
                    }
                }
            };

            var artefacts = new[]
            {
                new DotNetPublishArtefactResult
                {
                    Category = DotNetPublishArtefactCategory.Publish,
                    Target = "app",
                    Framework = "net10.0",
                    Runtime = "win-x64",
                    Style = DotNetPublishStyle.PortableCompat,
                    OutputDir = publishDir,
                    PublishDir = publishDir
                }
            };

            var step = new DotNetPublishStep
            {
                Key = "bundle:portable:app:net10.0:win-x64:PortableCompat",
                Kind = DotNetPublishStepKind.Bundle,
                BundleId = "portable",
                TargetName = "app",
                Framework = "net10.0",
                Runtime = "win-x64",
                Style = DotNetPublishStyle.PortableCompat,
                BundleOutputPath = outputDir
            };

            var ex = Assert.Throws<InvalidOperationException>(() => InvokeBuildBundle(plan, artefacts, step));
            Assert.Contains("metadata path", ex.Message, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public void PrepareMsiPackage_UsesBundleArtefact_WhenInstallerPrepareFromBundleIdConfigured()
    {
        var root = CreateTempRoot();
        try
        {
            var rawPublishDir = Directory.CreateDirectory(Path.Combine(root, "publish", "raw")).FullName;
            var bundleDir = Directory.CreateDirectory(Path.Combine(root, "publish", "bundle")).FullName;
            File.WriteAllText(Path.Combine(rawPublishDir, "Raw.exe"), "raw");
            File.WriteAllText(Path.Combine(bundleDir, "Portable.exe"), "bundle");

            var stagingPath = Path.Combine(root, "Artifacts", "Msi", "app.msi", "payload");
            var manifestPath = Path.Combine(root, "Artifacts", "Msi", "app.msi", "prepare.manifest.json");

            var step = new DotNetPublishStep
            {
                Key = "msi.prepare:app.msi:app:net10.0:win-x64:PortableCompat",
                Kind = DotNetPublishStepKind.MsiPrepare,
                Title = "MSI prepare",
                InstallerId = "app.msi",
                TargetName = "app",
                Framework = "net10.0",
                Runtime = "win-x64",
                Style = DotNetPublishStyle.PortableCompat,
                StagingPath = stagingPath,
                ManifestPath = manifestPath
            };

            var plan = new DotNetPublishPlan
            {
                UseControlledSourceProvenance = true,
                ProjectRoot = root,
                AllowOutputOutsideProjectRoot = false,
                Installers = new[]
                {
                    new DotNetPublishInstallerPlan
                    {
                        Id = "app.msi",
                        PrepareFromTarget = "app",
                        PrepareFromBundleId = "portable"
                    }
                }
            };

            var artefacts = new[]
            {
                new DotNetPublishArtefactResult
                {
                    Category = DotNetPublishArtefactCategory.Publish,
                    Target = "app",
                    Framework = "net10.0",
                    Runtime = "win-x64",
                    Style = DotNetPublishStyle.PortableCompat,
                    OutputDir = rawPublishDir,
                    PublishDir = rawPublishDir
                },
                new DotNetPublishArtefactResult
                {
                    Category = DotNetPublishArtefactCategory.Bundle,
                    BundleId = "portable",
                    Target = "app",
                    Framework = "net10.0",
                    Runtime = "win-x64",
                    Style = DotNetPublishStyle.PortableCompat,
                    OutputDir = bundleDir,
                    PublishDir = bundleDir
                }
            };

            var result = InvokePrepareMsiPackage(plan, artefacts, step);

            Assert.NotNull(result);
            Assert.Equal(DotNetPublishArtefactCategory.Bundle, result!.SourceCategory);
            Assert.Equal("portable", result.BundleId);
            Assert.Equal(Path.GetFullPath(bundleDir), Path.GetFullPath(result.SourceOutputDir));
            Assert.True(File.Exists(Path.Combine(result.StagingDir, "Portable.exe")));
            Assert.False(File.Exists(Path.Combine(result.StagingDir, "Raw.exe")));
        }
        finally
        {
            TryDelete(root);
        }
    }

    private static DotNetPublishArtefactResult InvokeBuildBundle(
        DotNetPublishPlan plan,
        DotNetPublishArtefactResult[] artefacts,
        DotNetPublishStep step)
    {
        var runner = new DotNetPublishPipelineRunner(new NullLogger());
        var result = runner.BuildBundle(plan, artefacts, step);
        Assert.NotNull(result);
        return result!;
    }

    private static DotNetPublishMsiPrepareResult InvokePrepareMsiPackage(
        DotNetPublishPlan plan,
        DotNetPublishArtefactResult[] artefacts,
        DotNetPublishStep step)
    {
        var runner = new DotNetPublishPipelineRunner(new NullLogger());
        var result = runner.MsiBuilder.PrepareMsiPackage(plan, artefacts, step);
        Assert.NotNull(result);
        return result!;
    }

    private static DotNetPublishSpec CreateBaseSpec(string root, string projectPath)
    {
        return new DotNetPublishSpec
        {
            DotNet = new DotNetPublishDotNetOptions
            {
                ProjectRoot = root,
                Restore = false,
                Build = false,
                Runtimes = new[] { "win-x64" }
            },
            Targets = new[]
            {
                new DotNetPublishTarget
                {
                    Name = "app",
                    ProjectPath = projectPath,
                    Publish = new DotNetPublishPublishOptions
                    {
                        Framework = "net10.0",
                        Runtimes = new[] { "win-x64" },
                        Styles = new[] { DotNetPublishStyle.PortableCompat },
                        UseStaging = false
                    }
                }
            }
        };
    }

    private static string CreateProject(string root, string relativePath)
    {
        var fullPath = Path.Combine(root, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        File.WriteAllText(fullPath, "<Project Sdk=\"Microsoft.NET.Sdk\"></Project>");
        return fullPath;
    }

    private static string CreateTempRoot()
    {
        var root = Path.Combine(Path.GetTempPath(), "PowerForge.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        return root;
    }

    private static string InitializeGitRepository(string root)
    {
        RunGit(root, "init", "--quiet");
        RunGit(root, "config", "user.name", "PowerForge Tests");
        RunGit(root, "config", "user.email", "powerforge-tests@example.invalid");
        File.WriteAllText(Path.Combine(root, "source.txt"), "tracked source");
        RunGit(root, "add", "source.txt");
        RunGit(root, "commit", "--quiet", "-m", "Tracked source");
        return RunGit(root, "rev-parse", "HEAD").Trim();
    }

    private static string CreateSignedBundleProject(string root)
    {
        InitializeGitRepository(root);
        string project = Path.Combine(root, "app.csproj");
        File.WriteAllText(project, "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>");
        RunGit(root, "add", "app.csproj");
        RunGit(root, "commit", "--quiet", "-m", "Add bundle source project");
        return project;
    }

    private static string RunGit(string workingDirectory, params string[] arguments)
    {
        var startInfo = new ProcessStartInfo("git")
        {
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        foreach (string argument in arguments)
            startInfo.ArgumentList.Add(argument);
        using Process process = Process.Start(startInfo)!;
        string output = process.StandardOutput.ReadToEnd();
        string error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        Assert.True(process.ExitCode == 0, $"git {string.Join(' ', arguments)} failed: {error}");
        return output;
    }

    private sealed class BundleProcessRunner : IProcessRunner
    {
        private readonly Func<ProcessRunRequest, ProcessRunResult> _execute;

        internal BundleProcessRunner(Func<ProcessRunRequest, ProcessRunResult> execute)
            => _execute = execute;

        public Task<ProcessRunResult> RunAsync(
            ProcessRunRequest request,
            CancellationToken cancellationToken = default)
            => Task.FromResult(_execute(request));
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch
        {
            // best effort
        }
    }
}
