using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Xunit;

namespace PowerForge.Tests;

public sealed class ModulePipelineRegressionParityTests
{
    [Fact]
    public void Plan_UsesProjectManifestAsBaseline_WhenManifestSegmentIsMissing()
    {
        var root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "PowerForge.Tests", Guid.NewGuid().ToString("N")));
        try
        {
            const string moduleName = "TestModule";
            WriteModuleWithManifestMetadata(root.FullName, moduleName, "1.0.0");

            var spec = new ModulePipelineSpec
            {
                Build = new ModuleBuildSpec
                {
                    Name = moduleName,
                    SourcePath = root.FullName,
                    Version = "1.0.0",
                    CsprojPath = null
                },
                Install = new ModulePipelineInstallOptions { Enabled = false },
                Segments = Array.Empty<IConfigurationSegment>()
            };

            var plan = new ModulePipelineRunner(new NullLogger()).Plan(spec);

            Assert.NotNull(plan.Manifest);
            Assert.Equal("Baseline Author", plan.Manifest!.Author);
            Assert.Equal("Baseline Company", plan.Manifest.CompanyName);
            Assert.Equal("Baseline module", plan.Manifest.Description);
            Assert.Equal("5.1", plan.Manifest.PowerShellVersion);
            Assert.Contains("Desktop", plan.Manifest.CompatiblePSEditions, StringComparer.OrdinalIgnoreCase);
            Assert.Contains("Core", plan.Manifest.CompatiblePSEditions, StringComparer.OrdinalIgnoreCase);
            Assert.NotNull(plan.Manifest.Tags);
            Assert.Contains("Telemetry", plan.Manifest.Tags!, StringComparer.OrdinalIgnoreCase);
            Assert.Equal("https://example.test/project", plan.Manifest.ProjectUri);
            Assert.Equal("https://example.test/icon.png", plan.Manifest.IconUri);
            Assert.Equal("https://example.test/license", plan.Manifest.LicenseUri);
            Assert.Equal("preview1", plan.Manifest.Prerelease);
            Assert.Empty(plan.ExternalModuleDependencies);
            Assert.Empty(plan.EmbeddedModules);
            Assert.Empty(plan.RequiredModules);
            Assert.Empty(plan.RequiredModulesForPackaging);
        }
        finally
        {
            try { root.Delete(recursive: true); } catch { /* best effort */ }
        }
    }

    [Fact]
    public void Plan_TracksEmbeddedModulesSeparately_AndInboxModulesAreIgnored()
    {
        var root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "PowerForge.Tests", Guid.NewGuid().ToString("N")));
        try
        {
            const string moduleName = "TestModule";
            WriteMinimalModule(root.FullName, moduleName, "1.0.0");

            var spec = new ModulePipelineSpec
            {
                Build = new ModuleBuildSpec
                {
                    Name = moduleName,
                    SourcePath = root.FullName,
                    Version = "1.0.0",
                    CsprojPath = null
                },
                Install = new ModulePipelineInstallOptions { Enabled = false },
                Segments = new IConfigurationSegment[]
                {
                    new ConfigurationModuleSegment
                    {
                        Kind = ModuleDependencyKind.EmbeddedModule,
                        Configuration = new ModuleDependencyConfiguration
                        {
                            ModuleName = "Microsoft.Graph.Authentication",
                            RequiredVersion = "2.25.0"
                        }
                    },
                    new ConfigurationModuleSegment
                    {
                        Kind = ModuleDependencyKind.EmbeddedModule,
                        Configuration = new ModuleDependencyConfiguration
                        {
                            ModuleName = "Microsoft.PowerShell.Utility"
                        }
                    }
                }
            };

            var plan = new ModulePipelineRunner(new NullLogger()).Plan(spec);

            var embedded = Assert.Single(plan.EmbeddedModules);
            Assert.Equal("Microsoft.Graph.Authentication", embedded.ModuleName);
            Assert.Equal("2.25.0", embedded.RequiredVersion);
            Assert.Empty(plan.RequiredModules);
            Assert.Empty(plan.RequiredModulesForPackaging);
            Assert.Empty(plan.ExternalModuleDependencies);
        }
        finally
        {
            try { root.Delete(recursive: true); } catch { /* best effort */ }
        }
    }

    [Fact]
    public void Run_EmbedsConfiguredModulesIntoBuiltModuleInternals()
    {
        var root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "PowerForge.Tests", Guid.NewGuid().ToString("N")));
        try
        {
            const string moduleName = "TestModule";
            const string dependencyName = "Z.Dependency";
            const string dependencyVersion = "1.2.3";
            var projectRoot = Directory.CreateDirectory(Path.Combine(root.FullName, "Project"));
            WriteMinimalModule(projectRoot.FullName, moduleName, "1.0.0");
            var dependencyRoot = WriteDependencyModule(root.FullName, dependencyName, dependencyVersion);

            var spec = new ModulePipelineSpec
            {
                Build = new ModuleBuildSpec
                {
                    Name = moduleName,
                    SourcePath = projectRoot.FullName,
                    Version = "1.0.0",
                    CsprojPath = null,
                    KeepStaging = true
                },
                Install = new ModulePipelineInstallOptions { Enabled = false },
                Segments = new IConfigurationSegment[]
                {
                    new ConfigurationModuleSegment
                    {
                        Kind = ModuleDependencyKind.EmbeddedModule,
                        Configuration = new ModuleDependencyConfiguration
                        {
                            ModuleName = dependencyName,
                            RequiredVersion = dependencyVersion
                        }
                    }
                }
            };

            var provider = new InstalledMetadataProvider(
                new InstalledModuleMetadata(dependencyName, dependencyVersion, guid: null, moduleBasePath: dependencyRoot));
            var runner = new ModulePipelineRunner(new NullLogger(), powerShellRunner: null, provider);
            var plan = runner.Plan(spec);
            var result = runner.Run(spec, plan);

            var embeddedManifestPath = Path.Combine(result.BuildResult.StagingPath, "Internals", "Modules", "module-dependencies.json");
            Assert.True(File.Exists(embeddedManifestPath));

            var embeddedManifest = EmbeddedModuleDependencyService.ReadManifest(embeddedManifestPath);
            var embedded = Assert.Single(embeddedManifest.Dependencies);
            Assert.Equal(dependencyName, embedded.Name);
            Assert.Equal(dependencyVersion, embedded.Version);
            Assert.Equal("Z.Dependency/1.2.3", embedded.RelativePath);
            Assert.True(File.Exists(Path.Combine(result.BuildResult.StagingPath, "Internals", "Modules", dependencyName, dependencyVersion, $"{dependencyName}.psd1")));

            Assert.True(ManifestEditor.TryGetRequiredModules(result.BuildResult.ManifestPath, out RequiredModuleReference[]? required));
            Assert.Empty(required!);
            Assert.True(ManifestEditor.TryGetPsDataStringArray(result.BuildResult.ManifestPath, "ExternalModuleDependencies", out var external));
            Assert.Empty(external!);
        }
        finally
        {
            try { root.Delete(recursive: true); } catch { /* best effort */ }
        }
    }

    [Fact]
    public void Run_RemovesStaleEmbeddedPayloads_WhenNoEmbeddedModulesRemain()
    {
        var root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "PowerForge.Tests", Guid.NewGuid().ToString("N")));
        try
        {
            const string moduleName = "TestModule";
            var projectRoot = Directory.CreateDirectory(Path.Combine(root.FullName, "Project"));
            WriteMinimalModule(projectRoot.FullName, moduleName, "1.0.0");
            var stalePayloadRoot = Directory.CreateDirectory(Path.Combine(projectRoot.FullName, "Internals", "Modules", "Stale.Dependency", "1.0.0"));
            File.WriteAllText(Path.Combine(stalePayloadRoot.FullName, "Stale.Dependency.psd1"), "@{ ModuleVersion = '1.0.0' }");
            File.WriteAllText(Path.Combine(projectRoot.FullName, "Internals", "Modules", "module-dependencies.json"), """
                {
                  "ModulesRoot": "Modules",
                  "Dependencies": [
                    { "Name": "Stale.Dependency", "Version": "1.0.0", "RelativePath": "Stale.Dependency/1.0.0" }
                  ]
                }
                """);
            string stagingRoot = Path.Combine(root.FullName, "Stage") + Path.DirectorySeparatorChar;

            var spec = new ModulePipelineSpec
            {
                Build = new ModuleBuildSpec
                {
                    Name = moduleName,
                    SourcePath = projectRoot.FullName,
                    StagingPath = stagingRoot,
                    Version = "1.0.0",
                    CsprojPath = null,
                    KeepStaging = true
                },
                Install = new ModulePipelineInstallOptions { Enabled = false },
                Segments = Array.Empty<IConfigurationSegment>()
            };

            var runner = new ModulePipelineRunner(new NullLogger());
            var plan = runner.Plan(spec);
            var result = runner.Run(spec, plan);

            Assert.False(Directory.Exists(Path.Combine(result.BuildResult.StagingPath, "Internals", "Modules")));
        }
        finally
        {
            try { root.Delete(recursive: true); } catch { /* best effort */ }
        }
    }

    [Fact]
    public void Plan_TracksExternalModulesSeparately_AndInboxModulesAreIgnored()
    {
        var root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "PowerForge.Tests", Guid.NewGuid().ToString("N")));
        try
        {
            const string moduleName = "TestModule";
            WriteMinimalModule(root.FullName, moduleName, "1.0.0");

            var spec = new ModulePipelineSpec
            {
                Build = new ModuleBuildSpec
                {
                    Name = moduleName,
                    SourcePath = root.FullName,
                    Version = "1.0.0",
                    CsprojPath = null
                },
                Install = new ModulePipelineInstallOptions { Enabled = false },
                Segments = new IConfigurationSegment[]
                {
                    new ConfigurationModuleSegment
                    {
                        Kind = ModuleDependencyKind.ExternalModule,
                        Configuration = new ModuleDependencyConfiguration
                        {
                            ModuleName = "Az.Accounts"
                        }
                    },
                    new ConfigurationModuleSegment
                    {
                        Kind = ModuleDependencyKind.ExternalModule,
                        Configuration = new ModuleDependencyConfiguration
                        {
                            ModuleName = "Microsoft.PowerShell.Utility"
                        }
                    },
                    new ConfigurationModuleSegment
                    {
                        Kind = ModuleDependencyKind.ExternalModule,
                        Configuration = new ModuleDependencyConfiguration
                        {
                            ModuleName = "Microsoft.PowerShell.Management"
                        }
                    },
                    new ConfigurationModuleSegment
                    {
                        Kind = ModuleDependencyKind.ExternalModule,
                        Configuration = new ModuleDependencyConfiguration
                        {
                            ModuleName = "Microsoft.PowerShell.Diagnostics"
                        }
                    }
                }
            };

            var plan = new ModulePipelineRunner(new NullLogger()).Plan(spec);

            Assert.Contains("Az.Accounts", plan.ExternalModuleDependencies, StringComparer.OrdinalIgnoreCase);
            Assert.DoesNotContain("Microsoft.PowerShell.Utility", plan.ExternalModuleDependencies, StringComparer.OrdinalIgnoreCase);
            Assert.DoesNotContain("Microsoft.PowerShell.Management", plan.ExternalModuleDependencies, StringComparer.OrdinalIgnoreCase);
            Assert.DoesNotContain("Microsoft.PowerShell.Diagnostics", plan.ExternalModuleDependencies, StringComparer.OrdinalIgnoreCase);

            Assert.DoesNotContain(plan.RequiredModules, m => string.Equals(m.ModuleName, "Az.Accounts", StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(plan.RequiredModules, m => string.Equals(m.ModuleName, "Microsoft.PowerShell.Utility", StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(plan.RequiredModules, m => string.Equals(m.ModuleName, "Microsoft.PowerShell.Management", StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(plan.RequiredModules, m => string.Equals(m.ModuleName, "Microsoft.PowerShell.Diagnostics", StringComparison.OrdinalIgnoreCase));

            Assert.DoesNotContain(plan.RequiredModulesForPackaging, m => string.Equals(m.ModuleName, "Az.Accounts", StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(plan.RequiredModulesForPackaging, m => string.Equals(m.ModuleName, "Microsoft.PowerShell.Utility", StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(plan.RequiredModulesForPackaging, m => string.Equals(m.ModuleName, "Microsoft.PowerShell.Management", StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(plan.RequiredModulesForPackaging, m => string.Equals(m.ModuleName, "Microsoft.PowerShell.Diagnostics", StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            try { root.Delete(recursive: true); } catch { /* best effort */ }
        }
    }

    [Fact]
    public void Run_WritesNonInboxExternalModulesOnlyToPsData()
    {
        var root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "PowerForge.Tests", Guid.NewGuid().ToString("N")));
        try
        {
            const string moduleName = "TestModule";
            WriteMinimalModule(root.FullName, moduleName, "1.0.0");

            var spec = new ModulePipelineSpec
            {
                Build = new ModuleBuildSpec
                {
                    Name = moduleName,
                    SourcePath = root.FullName,
                    Version = "1.0.0",
                    CsprojPath = null,
                    KeepStaging = true
                },
                Install = new ModulePipelineInstallOptions { Enabled = false },
                Segments = new IConfigurationSegment[]
                {
                    new ConfigurationModuleSegment
                    {
                        Kind = ModuleDependencyKind.ExternalModule,
                        Configuration = new ModuleDependencyConfiguration
                        {
                            ModuleName = "Az.Accounts"
                        }
                    },
                    new ConfigurationModuleSegment
                    {
                        Kind = ModuleDependencyKind.ExternalModule,
                        Configuration = new ModuleDependencyConfiguration
                        {
                            ModuleName = "Microsoft.PowerShell.Utility"
                        }
                    },
                    new ConfigurationModuleSegment
                    {
                        Kind = ModuleDependencyKind.ExternalModule,
                        Configuration = new ModuleDependencyConfiguration
                        {
                            ModuleName = "Microsoft.PowerShell.Management"
                        }
                    },
                    new ConfigurationModuleSegment
                    {
                        Kind = ModuleDependencyKind.ExternalModule,
                        Configuration = new ModuleDependencyConfiguration
                        {
                            ModuleName = "Microsoft.PowerShell.Diagnostics"
                        }
                    }
                }
            };

            var runner = new ModulePipelineRunner(new NullLogger());
            var plan = runner.Plan(spec);
            var result = runner.Run(spec, plan);

            Assert.True(ManifestEditor.TryGetRequiredModules(result.BuildResult.ManifestPath, out RequiredModuleReference[]? required));
            Assert.NotNull(required);
            Assert.Empty(required!);

            Assert.True(ManifestEditor.TryGetPsDataStringArray(result.BuildResult.ManifestPath, "ExternalModuleDependencies", out var external));
            Assert.NotNull(external);
            Assert.Contains("Az.Accounts", external!, StringComparer.OrdinalIgnoreCase);
            Assert.DoesNotContain("Microsoft.PowerShell.Utility", external!, StringComparer.OrdinalIgnoreCase);
            Assert.DoesNotContain("Microsoft.PowerShell.Management", external!, StringComparer.OrdinalIgnoreCase);
            Assert.DoesNotContain("Microsoft.PowerShell.Diagnostics", external!, StringComparer.OrdinalIgnoreCase);
        }
        finally
        {
            try { root.Delete(recursive: true); } catch { /* best effort */ }
        }
    }

    [Fact]
    public void Plan_EmitsGuidAutoWarningOnlyOnce_WhenPackagingAndManifestDraftsMatch()
    {
        var root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "PowerForge.Tests", Guid.NewGuid().ToString("N")));
        try
        {
            const string moduleName = "TestModule";
            const string missingModuleName = "PSEventViewer-Missing-For-Tests";
            WriteMinimalModule(root.FullName, moduleName, "1.0.0");

            var spec = new ModulePipelineSpec
            {
                Build = new ModuleBuildSpec
                {
                    Name = moduleName,
                    SourcePath = root.FullName,
                    Version = "1.0.0",
                    CsprojPath = null
                },
                Install = new ModulePipelineInstallOptions { Enabled = false },
                Segments = new IConfigurationSegment[]
                {
                    new ConfigurationModuleSegment
                    {
                        Kind = ModuleDependencyKind.RequiredModule,
                        Configuration = new ModuleDependencyConfiguration
                        {
                            ModuleName = missingModuleName,
                            ModuleVersion = "1.0.0",
                            Guid = "Auto"
                        }
                    }
                }
            };

            var logger = new CollectingLogger();
            var plan = new ModulePipelineRunner(logger).Plan(spec);

            var guidWarnings = logger.Warnings
                .Where(w => w.Contains("RequiredModules set Guid=Auto but module not installed", StringComparison.OrdinalIgnoreCase))
                .Where(w => w.Contains(missingModuleName, StringComparison.OrdinalIgnoreCase))
                .ToArray();

            Assert.Single(guidWarnings);
            Assert.False(ReferenceEquals(plan.RequiredModules, plan.RequiredModulesForPackaging));
        }
        finally
        {
            try { root.Delete(recursive: true); } catch { /* best effort */ }
        }
    }

    [Fact]
    public void MissingFunctionsAnalyzer_DoesNotTreatScriptBlockAsCommand()
    {
        var analyzer = new MissingFunctionsAnalyzer();
        var code = "& { process { if ($_.TrustedDomain -eq $Trust.Target ) { $_ } } }";

        var report = analyzer.Analyze(filePath: null, code: code);

        Assert.DoesNotContain(report.Summary, c =>
            !string.IsNullOrWhiteSpace(c.Name) &&
            c.Name.Contains("process { if ($_.TrustedDomain -eq $Trust.Target ) { $_ } }", StringComparison.Ordinal));
    }

    [Fact]
    public void Run_KeepsCommandModuleDependenciesInPlanWithoutPersistingManifestKey()
    {
        var root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "PowerForge.Tests", Guid.NewGuid().ToString("N")));
        try
        {
            const string moduleName = "TestModule";
            WriteMinimalModule(root.FullName, moduleName, "1.0.0");

            var spec = new ModulePipelineSpec
            {
                Build = new ModuleBuildSpec
                {
                    Name = moduleName,
                    SourcePath = root.FullName,
                    Version = "1.0.0",
                    CsprojPath = null,
                    KeepStaging = true
                },
                Install = new ModulePipelineInstallOptions { Enabled = false },
                Segments = new IConfigurationSegment[]
                {
                    new ConfigurationCommandSegment
                    {
                        Configuration = new CommandConfiguration
                        {
                            ModuleName = "ActiveDirectory",
                            CommandName = new[] { "Get-ADUser", "Get-ADGroup" }
                        }
                    }
                }
            };

            var runner = new ModulePipelineRunner(new NullLogger());
            var plan = runner.Plan(spec);
            var result = runner.Run(spec, plan);

            Assert.True(plan.CommandModuleDependencies.TryGetValue("ActiveDirectory", out var activeDirectoryDeps));
            Assert.Contains("Get-ADUser", activeDirectoryDeps, StringComparer.OrdinalIgnoreCase);
            Assert.Contains("Get-ADGroup", activeDirectoryDeps, StringComparer.OrdinalIgnoreCase);

            var manifest = File.ReadAllText(result.BuildResult.ManifestPath);
            Assert.DoesNotContain("CommandModuleDependencies", manifest, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Get-ADUser", manifest, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Get-ADGroup", manifest, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            try { root.Delete(recursive: true); } catch { /* best effort */ }
        }
    }

    [Fact]
    public void Plan_KeepsModuleOnlyCommandDependencies()
    {
        var root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "PowerForge.Tests", Guid.NewGuid().ToString("N")));
        try
        {
            const string moduleName = "TestModule";
            WriteMinimalModule(root.FullName, moduleName, "1.0.0");

            var spec = new ModulePipelineSpec
            {
                Build = new ModuleBuildSpec
                {
                    Name = moduleName,
                    SourcePath = root.FullName,
                    Version = "1.0.0",
                    CsprojPath = null
                },
                Install = new ModulePipelineInstallOptions { Enabled = false },
                Segments = new IConfigurationSegment[]
                {
                    new ConfigurationCommandSegment
                    {
                        Configuration = new CommandConfiguration
                        {
                            ModuleName = "ActiveDirectory"
                        }
                    }
                }
            };

            var plan = new ModulePipelineRunner(new NullLogger()).Plan(spec);

            Assert.True(plan.CommandModuleDependencies.TryGetValue("ActiveDirectory", out var activeDirectoryDeps));
            Assert.Empty(activeDirectoryDeps);
        }
        finally
        {
            try { root.Delete(recursive: true); } catch { /* best effort */ }
        }
    }
    [Fact]
    public void ValidateMissingFunctions_InfersLikelyModule_FromCommandModuleDependencies()
    {
        var root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "PowerForge.Tests", Guid.NewGuid().ToString("N")));
        try
        {
            const string moduleName = "TestModule";
            WriteMinimalModule(root.FullName, moduleName, "1.0.0");

            var spec = new ModulePipelineSpec
            {
                Build = new ModuleBuildSpec
                {
                    Name = moduleName,
                    SourcePath = root.FullName,
                    Version = "1.0.0",
                    CsprojPath = null
                },
                Install = new ModulePipelineInstallOptions { Enabled = false },
                Segments = new IConfigurationSegment[]
                {
                    new ConfigurationCommandSegment
                    {
                        Configuration = new CommandConfiguration
                        {
                            ModuleName = "ActiveDirectory",
                            CommandName = new[] { "Get-ADUser" }
                        }
                    }
                }
            };

            var logger = new CollectingLogger();
            var runner = new ModulePipelineRunner(logger);
            var plan = runner.Plan(spec);
            var report = CreateMissingFunctionAnalysisResult("Get-ADUser");

            var exception = AssertValidateMissingFunctionsFails(runner, report, plan);

            Assert.Contains(logger.Errors, e =>
                e.Contains("Get-ADUser", StringComparison.OrdinalIgnoreCase) &&
                e.Contains("ActiveDirectory", StringComparison.OrdinalIgnoreCase) &&
                e.Contains("CommandModuleDependencies", StringComparison.OrdinalIgnoreCase));
            Assert.Contains("Get-ADUser", exception.Message, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            try { root.Delete(recursive: true); } catch { /* best effort */ }
        }
    }

    [Fact]
    public void ValidateMissingFunctions_AllowsInferredCommand_WhenModuleIsRequired()
    {
        var root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "PowerForge.Tests", Guid.NewGuid().ToString("N")));
        try
        {
            const string moduleName = "TestModule";
            WriteMinimalModule(root.FullName, moduleName, "1.0.0");

            var spec = new ModulePipelineSpec
            {
                Build = new ModuleBuildSpec
                {
                    Name = moduleName,
                    SourcePath = root.FullName,
                    Version = "1.0.0",
                    CsprojPath = null
                },
                Install = new ModulePipelineInstallOptions { Enabled = false },
                Segments = new IConfigurationSegment[]
                {
                    new ConfigurationModuleSegment
                    {
                        Kind = ModuleDependencyKind.RequiredModule,
                        Configuration = new ModuleDependencyConfiguration
                        {
                            ModuleName = "ActiveDirectory",
                            ModuleVersion = "1.0.0"
                        }
                    },
                    new ConfigurationCommandSegment
                    {
                        Configuration = new CommandConfiguration
                        {
                            ModuleName = "ActiveDirectory",
                            CommandName = new[] { "Get-ADUser" }
                        }
                    }
                }
            };

            var runner = new ModulePipelineRunner(new NullLogger());
            var plan = runner.Plan(spec);
            var report = CreateMissingFunctionAnalysisResult("Get-ADUser");

            InvokeValidateMissingFunctions(runner, report, plan);
        }
        finally
        {
            try { root.Delete(recursive: true); } catch { /* best effort */ }
        }
    }

    [Theory]
    [InlineData("Get-DnsServerZone", "DnsServer")]
    [InlineData("Get-DhcpServerv4Scope", "DhcpServer")]
    [InlineData("Get-ADDomain", "ActiveDirectory")]
    public void ValidateMissingFunctions_InfersLikelyModule_FromKnownCommandPatterns(string commandName, string expectedModule)
    {
        var root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "PowerForge.Tests", Guid.NewGuid().ToString("N")));
        try
        {
            const string moduleName = "TestModule";
            WriteMinimalModule(root.FullName, moduleName, "1.0.0");

            var spec = new ModulePipelineSpec
            {
                Build = new ModuleBuildSpec
                {
                    Name = moduleName,
                    SourcePath = root.FullName,
                    Version = "1.0.0",
                    CsprojPath = null
                },
                Install = new ModulePipelineInstallOptions { Enabled = false }
            };

            var logger = new CollectingLogger();
            var runner = new ModulePipelineRunner(logger);
            var plan = runner.Plan(spec);
            var report = CreateMissingFunctionAnalysisResult(commandName);

            var exception = AssertValidateMissingFunctionsFails(runner, report, plan);

            Assert.Contains(logger.Errors, e =>
                e.Contains(commandName, StringComparison.OrdinalIgnoreCase) &&
                e.Contains(expectedModule, StringComparison.OrdinalIgnoreCase) &&
                e.Contains("command pattern", StringComparison.OrdinalIgnoreCase));
            Assert.Contains(commandName, exception.Message, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            try { root.Delete(recursive: true); } catch { /* best effort */ }
        }
    }

    [Fact]
    public void ValidateMissingFunctions_AllowsModuleCommand_WhenModuleIsExternal()
    {
        var root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "PowerForge.Tests", Guid.NewGuid().ToString("N")));
        try
        {
            const string moduleName = "TestModule";
            WriteMinimalModule(root.FullName, moduleName, "1.0.0");

            var spec = new ModulePipelineSpec
            {
                Build = new ModuleBuildSpec
                {
                    Name = moduleName,
                    SourcePath = root.FullName,
                    Version = "1.0.0",
                    CsprojPath = null
                },
                Install = new ModulePipelineInstallOptions { Enabled = false },
                Segments = new IConfigurationSegment[]
                {
                    new ConfigurationModuleSegment
                    {
                        Kind = ModuleDependencyKind.ExternalModule,
                        Configuration = new ModuleDependencyConfiguration
                        {
                            ModuleName = "Az.Accounts"
                        }
                    }
                }
            };

            var runner = new ModulePipelineRunner(new NullLogger());
            var plan = runner.Plan(spec);
            var report = new MissingFunctionAnalysisResult(
                summary: new[] { new MissingCommandReference("Connect-AzAccount", "Az.Accounts", "Function", isAlias: false, isPrivate: false, error: string.Empty) },
                summaryFiltered: Array.Empty<MissingCommandReference>(),
                functions: Array.Empty<string>(),
                functionsTopLevelOnly: Array.Empty<string>());

            InvokeValidateMissingFunctions(runner, report, plan);
        }
        finally
        {
            try { root.Delete(recursive: true); } catch { /* best effort */ }
        }
    }

    [Fact]
    public void ValidateMissingFunctions_AllowsModuleCommand_WhenModuleIsEmbedded()
    {
        var root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "PowerForge.Tests", Guid.NewGuid().ToString("N")));
        try
        {
            const string moduleName = "TestModule";
            WriteMinimalModule(root.FullName, moduleName, "1.0.0");

            var spec = new ModulePipelineSpec
            {
                Build = new ModuleBuildSpec
                {
                    Name = moduleName,
                    SourcePath = root.FullName,
                    Version = "1.0.0",
                    CsprojPath = null
                },
                Install = new ModulePipelineInstallOptions { Enabled = false },
                Segments = new IConfigurationSegment[]
                {
                    new ConfigurationModuleSegment
                    {
                        Kind = ModuleDependencyKind.EmbeddedModule,
                        Configuration = new ModuleDependencyConfiguration
                        {
                            ModuleName = "Microsoft.Graph.Authentication"
                        }
                    }
                }
            };

            var runner = new ModulePipelineRunner(new NullLogger());
            var plan = runner.Plan(spec);
            var report = new MissingFunctionAnalysisResult(
                summary: new[] { new MissingCommandReference("Connect-MgGraph", "Microsoft.Graph.Authentication", "Function", isAlias: false, isPrivate: false, error: string.Empty) },
                summaryFiltered: Array.Empty<MissingCommandReference>(),
                functions: Array.Empty<string>(),
                functionsTopLevelOnly: Array.Empty<string>());

            InvokeValidateMissingFunctions(runner, report, plan);
        }
        finally
        {
            try { root.Delete(recursive: true); } catch { /* best effort */ }
        }
    }

    [Fact]
    public void ValidateMissingFunctions_HonorsIgnoreModule_ForInferredModule()
    {
        var root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "PowerForge.Tests", Guid.NewGuid().ToString("N")));
        try
        {
            const string moduleName = "TestModule";
            WriteMinimalModule(root.FullName, moduleName, "1.0.0");

            var spec = new ModulePipelineSpec
            {
                Build = new ModuleBuildSpec
                {
                    Name = moduleName,
                    SourcePath = root.FullName,
                    Version = "1.0.0",
                    CsprojPath = null
                },
                Install = new ModulePipelineInstallOptions { Enabled = false },
                Segments = new IConfigurationSegment[]
                {
                    new ConfigurationModuleSkipSegment
                    {
                        Configuration = new ModuleSkipConfiguration
                        {
                            IgnoreModuleName = new[] { "ActiveDirectory" }
                        }
                    }
                }
            };

            var logger = new CollectingLogger();
            var runner = new ModulePipelineRunner(logger);
            var plan = runner.Plan(spec);
            var report = CreateMissingFunctionAnalysisResult("Get-ADUser");

            InvokeValidateMissingFunctions(runner, report, plan);

            Assert.DoesNotContain(logger.Errors, e => e.Contains("Get-ADUser", StringComparison.OrdinalIgnoreCase));
            Assert.Contains(logger.Warnings, w =>
                w.Contains("Get-ADUser", StringComparison.OrdinalIgnoreCase) &&
                w.Contains("ActiveDirectory", StringComparison.OrdinalIgnoreCase) &&
                w.Contains("ignored by configuration", StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            try { root.Delete(recursive: true); } catch { /* best effort */ }
        }
    }

    [Fact]
    public void ValidateMissingFunctions_IgnoresScriptBlockLikeUnresolvedTokens()
    {
        var root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "PowerForge.Tests", Guid.NewGuid().ToString("N")));
        try
        {
            const string moduleName = "TestModule";
            WriteMinimalModule(root.FullName, moduleName, "1.0.0");

            var spec = new ModulePipelineSpec
            {
                Build = new ModuleBuildSpec
                {
                    Name = moduleName,
                    SourcePath = root.FullName,
                    Version = "1.0.0",
                    CsprojPath = null
                },
                Install = new ModulePipelineInstallOptions { Enabled = false }
            };

            var logger = new CollectingLogger();
            var runner = new ModulePipelineRunner(logger);
            var plan = runner.Plan(spec);
            var report = CreateMissingFunctionAnalysisResult("{ process { if ($_.TrustedDomain -eq $Trust.Target ) { $_ } } }");

            InvokeValidateMissingFunctions(runner, report, plan);

            Assert.DoesNotContain(logger.Errors, e => e.Contains("TrustedDomain", StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(logger.Warnings, w => w.Contains("Missing commands detected during merge", StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            try { root.Delete(recursive: true); } catch { /* best effort */ }
        }
    }

    [Fact]
    public void AreRequiredModuleDraftListsEquivalent_AllowsDuplicateEntries_WhenMultisetMatches()
    {
        var left = new (string ModuleName, string? ModuleVersion, string? MinimumVersion, string? RequiredVersion, string? Guid)[]
        {
            ("ModuleA", "1.0.0", (string?)null, (string?)null, (string?)null),
            ("ModuleA", "2.0.0", (string?)null, (string?)null, (string?)null),
            ("ModuleB", "1.0.0", (string?)null, (string?)null, (string?)null)
        };
        var right = new (string ModuleName, string? ModuleVersion, string? MinimumVersion, string? RequiredVersion, string? Guid)[]
        {
            ("ModuleB", "1.0.0", (string?)null, (string?)null, (string?)null),
            ("ModuleA", "2.0.0", (string?)null, (string?)null, (string?)null),
            ("ModuleA", "1.0.0", (string?)null, (string?)null, (string?)null)
        };

        Assert.True(InvokeAreRequiredModuleDraftListsEquivalent(left, right));
    }

    [Fact]
    public void AreRequiredModuleDraftListsEquivalent_ReturnsFalse_WhenDuplicateEntriesDiffer()
    {
        var left = new (string ModuleName, string? ModuleVersion, string? MinimumVersion, string? RequiredVersion, string? Guid)[]
        {
            ("ModuleA", "1.0.0", (string?)null, (string?)null, (string?)null),
            ("ModuleA", "2.0.0", (string?)null, (string?)null, (string?)null)
        };
        var right = new (string ModuleName, string? ModuleVersion, string? MinimumVersion, string? RequiredVersion, string? Guid)[]
        {
            ("ModuleA", "1.0.0", (string?)null, (string?)null, (string?)null),
            ("ModuleA", "1.0.0", (string?)null, (string?)null, (string?)null)
        };

        Assert.False(InvokeAreRequiredModuleDraftListsEquivalent(left, right));
    }

    [Fact]
    public void AreRequiredModuleDraftListsEquivalent_TreatsNullAndEmptyVersionFieldsAsEqual()
    {
        var left = new (string ModuleName, string? ModuleVersion, string? MinimumVersion, string? RequiredVersion, string? Guid)[]
        {
            ("ModuleA", (string?)null, (string?)null, (string?)null, (string?)null)
        };
        var right = new (string ModuleName, string? ModuleVersion, string? MinimumVersion, string? RequiredVersion, string? Guid)[]
        {
            ("ModuleA", string.Empty, "  ", string.Empty, " ")
        };

        Assert.True(InvokeAreRequiredModuleDraftListsEquivalent(left, right));
    }

    [Fact]
    public void Plan_ResolvesLegacyFlatHandling_FromBuildSegment_WhenInstallOptionsDoNotOverride()
    {
        var root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "PowerForge.Tests", Guid.NewGuid().ToString("N")));
        try
        {
            const string moduleName = "TestModule";
            WriteMinimalModule(root.FullName, moduleName, "1.0.0");

            var spec = new ModulePipelineSpec
            {
                Build = new ModuleBuildSpec
                {
                    Name = moduleName,
                    SourcePath = root.FullName,
                    Version = "1.0.0",
                    CsprojPath = null
                },
                Install = new ModulePipelineInstallOptions
                {
                    Enabled = false,
                    LegacyFlatHandling = null,
                    PreserveVersions = null
                },
                Segments = new IConfigurationSegment[]
                {
                    new ConfigurationBuildSegment
                    {
                        BuildModule = new BuildModuleConfiguration
                        {
                            LegacyFlatHandling = LegacyFlatModuleHandling.Convert,
                            PreserveInstallVersions = new[] { "2.0.26", "2.0.27" }
                        }
                    }
                }
            };

            var plan = new ModulePipelineRunner(new NullLogger()).Plan(spec);

            Assert.Equal(LegacyFlatModuleHandling.Convert, plan.InstallLegacyFlatHandling);
            Assert.Contains("2.0.26", plan.InstallPreserveVersions, StringComparer.OrdinalIgnoreCase);
            Assert.Contains("2.0.27", plan.InstallPreserveVersions, StringComparer.OrdinalIgnoreCase);
        }
        finally
        {
            try { root.Delete(recursive: true); } catch { /* best effort */ }
        }
    }

    private static void WriteMinimalModule(string moduleRoot, string moduleName, string version)
    {
        Directory.CreateDirectory(moduleRoot);
        File.WriteAllText(Path.Combine(moduleRoot, $"{moduleName}.psm1"), string.Empty);

        var psd1 = string.Join(Environment.NewLine, new[]
        {
            "@{",
            $"    RootModule = '{moduleName}.psm1'",
            $"    ModuleVersion = '{version}'",
            "    FunctionsToExport = @()",
            "    CmdletsToExport = @()",
            "    AliasesToExport = @()",
            "}"
        }) + Environment.NewLine;

        File.WriteAllText(Path.Combine(moduleRoot, $"{moduleName}.psd1"), psd1);
    }

    private static string WriteDependencyModule(string root, string moduleName, string version)
    {
        var moduleRoot = Path.Combine(root, "Dependencies", moduleName, version);
        WriteMinimalModule(moduleRoot, moduleName, version);
        return moduleRoot;
    }

    private static void WriteModuleWithManifestMetadata(string moduleRoot, string moduleName, string version)
    {
        Directory.CreateDirectory(moduleRoot);
        File.WriteAllText(Path.Combine(moduleRoot, $"{moduleName}.psm1"), string.Empty);

        var psd1 = string.Join(Environment.NewLine, new[]
        {
            "@{",
            $"    RootModule = '{moduleName}.psm1'",
            $"    ModuleVersion = '{version}'",
            "    GUID = '11111111-1111-1111-1111-111111111111'",
            "    Author = 'Baseline Author'",
            "    CompanyName = 'Baseline Company'",
            "    Description = 'Baseline module'",
            "    PowerShellVersion = '5.1'",
            "    CompatiblePSEditions = @('Desktop', 'Core')",
            "    FunctionsToExport = @()",
            "    CmdletsToExport = @()",
            "    AliasesToExport = @()",
            "    PrivateData = @{",
            "        PSData = @{",
            "            Tags = @('Telemetry', 'Events')",
            "            IconUri = 'https://example.test/icon.png'",
            "            ProjectUri = 'https://example.test/project'",
            "            LicenseUri = 'https://example.test/license'",
            "            Prerelease = 'preview1'",
            "            ExternalModuleDependencies = @('Microsoft.PowerShell.Utility', 'Microsoft.PowerShell.Management')",
            "        }",
            "    }",
            "}"
        }) + Environment.NewLine;

        File.WriteAllText(Path.Combine(moduleRoot, $"{moduleName}.psd1"), psd1);
    }

    private static void InvokeValidateMissingFunctions(
        ModulePipelineRunner runner,
        MissingFunctionAnalysisResult report,
        ModulePipelinePlan plan,
        IReadOnlyCollection<string>? dependentModules = null)
    {
        var method = typeof(ModulePipelineRunner).GetMethod("ValidateMissingFunctions", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.True(method is not null, "ValidateMissingFunctions method signature may have changed.");
        method!.Invoke(runner, new object?[] { report, plan, dependentModules });
    }

    private static InvalidOperationException AssertValidateMissingFunctionsFails(
        ModulePipelineRunner runner,
        MissingFunctionAnalysisResult report,
        ModulePipelinePlan plan,
        IReadOnlyCollection<string>? dependentModules = null)
    {
        var exception = Record.Exception(() => InvokeValidateMissingFunctions(runner, report, plan, dependentModules));
        if (exception is TargetInvocationException { InnerException: InvalidOperationException inner })
            return inner;

        return Assert.IsType<InvalidOperationException>(exception);
    }

    private static MissingFunctionAnalysisResult CreateMissingFunctionAnalysisResult(params string[] commandNames)
    {
        return new MissingFunctionAnalysisResult(
            summary: commandNames
                .Select(static name => new MissingCommandReference(name, string.Empty, string.Empty, false, false, string.Empty))
                .ToArray(),
            summaryFiltered: Array.Empty<MissingCommandReference>(),
            functions: Array.Empty<string>(),
            functionsTopLevelOnly: Array.Empty<string>());
    }

    private static bool InvokeAreRequiredModuleDraftListsEquivalent(
        (string ModuleName, string? ModuleVersion, string? MinimumVersion, string? RequiredVersion, string? Guid)[] left,
        (string ModuleName, string? ModuleVersion, string? MinimumVersion, string? RequiredVersion, string? Guid)[] right)
    {
        var runnerType = typeof(ModulePipelineRunner);
        var draftType = runnerType.GetNestedType("RequiredModuleDraft", BindingFlags.NonPublic);
        Assert.True(draftType is not null, "RequiredModuleDraft nested type may have changed.");

        var method = typeof(ModuleDependencyResolver).GetMethod("AreRequiredModuleDraftListsEquivalent", BindingFlags.Static | BindingFlags.NonPublic);
        Assert.True(method is not null, "AreRequiredModuleDraftListsEquivalent method signature may have changed.");

        var leftArray = CreateDraftArray(draftType!, left);
        var rightArray = CreateDraftArray(draftType!, right);

        return (bool)method!.Invoke(null, new object?[] { leftArray, rightArray })!;
    }

    private static Array CreateDraftArray(
        Type draftType,
        (string ModuleName, string? ModuleVersion, string? MinimumVersion, string? RequiredVersion, string? Guid)[] items)
    {
        var result = Array.CreateInstance(draftType, items.Length);
        for (var i = 0; i < items.Length; i++)
        {
            var entry = items[i];
            var instance = Activator.CreateInstance(
                draftType,
                entry.ModuleName,
                entry.ModuleVersion,
                entry.MinimumVersion,
                entry.RequiredVersion,
                entry.Guid);
            result.SetValue(instance, i);
        }

        return result;
    }

    private sealed class InstalledMetadataProvider : IModuleDependencyMetadataProvider
    {
        private readonly IReadOnlyDictionary<string, InstalledModuleMetadata> _installed;

        public InstalledMetadataProvider(params InstalledModuleMetadata[] installed)
        {
            _installed = installed.ToDictionary(static module => module.Name, StringComparer.OrdinalIgnoreCase);
        }

        public IReadOnlyDictionary<string, InstalledModuleMetadata> GetLatestInstalledModules(IReadOnlyList<string> names)
            => (names ?? Array.Empty<string>())
                .Where(name => !string.IsNullOrWhiteSpace(name) && _installed.ContainsKey(name))
                .ToDictionary(static name => name, name => _installed[name], StringComparer.OrdinalIgnoreCase);

        public IReadOnlyList<RequiredModuleReference> GetRequiredModulesForInstalledModule(string moduleName)
            => Array.Empty<RequiredModuleReference>();

        public IReadOnlyDictionary<string, (string? Version, string? Guid)> ResolveLatestOnlineVersions(
            IReadOnlyCollection<string> names,
            string? repository,
            RepositoryCredential? credential,
            bool prerelease)
            => new Dictionary<string, (string? Version, string? Guid)>(StringComparer.OrdinalIgnoreCase);
    }

    private sealed class CollectingLogger : ILogger
    {
        public List<string> Infos { get; } = new();
        public List<string> Successes { get; } = new();
        public List<string> Warnings { get; } = new();
        public List<string> Errors { get; } = new();
        public List<string> VerboseMessages { get; } = new();

        public bool IsVerbose => false;

        public void Info(string message) => Infos.Add(message ?? string.Empty);
        public void Success(string message) => Successes.Add(message ?? string.Empty);
        public void Warn(string message) => Warnings.Add(message ?? string.Empty);
        public void Error(string message) => Errors.Add(message ?? string.Empty);
        public void Verbose(string message) => VerboseMessages.Add(message ?? string.Empty);
    }
}
