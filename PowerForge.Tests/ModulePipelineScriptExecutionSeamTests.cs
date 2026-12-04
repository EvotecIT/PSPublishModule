using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Xunit;

namespace PowerForge.Tests;

public sealed partial class ModulePipelineScriptExecutionSeamTests
{
    [Fact]
    public void RunImportModules_UsesInjectedHostedOperations()
    {
        var root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "PowerForge.Tests", Guid.NewGuid().ToString("N")));
        try
        {
            const string moduleName = "TestModule";
            WriteMinimalModule(root.FullName, moduleName, "1.0.0");

            var hostedOperations = new FakeHostedOperations();
            var runner = new ModulePipelineRunner(
                new NullLogger(),
                new ThrowingPowerShellRunner(),
                new FakeMetadataProvider(),
                hostedOperations);

            var spec = new ModulePipelineSpec
            {
                Build = new ModuleBuildSpec
                {
                    Name = moduleName,
                    SourcePath = root.FullName,
                    Version = "1.0.0"
                },
                Install = new ModulePipelineInstallOptions { Enabled = false },
                Segments = new IConfigurationSegment[]
                {
                    new ConfigurationModuleSegment
                    {
                        Kind = ModuleDependencyKind.RequiredModule,
                        Configuration = new ModuleDependencyConfiguration
                        {
                            ModuleName = "Pester",
                            RequiredVersion = "5.6.1"
                        }
                    },
                    new ConfigurationImportModulesSegment
                    {
                        ImportModules = new ImportModulesConfiguration
                        {
                            RequiredModules = true,
                            Self = true,
                            Verbose = true
                        }
                    }
                }
            };

            var plan = runner.Plan(spec);
            var buildResult = new ModuleBuildResult(
                stagingPath: root.FullName,
                manifestPath: Path.Combine(root.FullName, $"{moduleName}.psd1"),
                exports: new ExportSet(Array.Empty<string>(), Array.Empty<string>(), Array.Empty<string>()));

            InvokeRunImportModules(runner, plan, buildResult);

            Assert.Equal(1, hostedOperations.ImportValidationCalls);
            Assert.True(hostedOperations.LastImportSelf);
            Assert.True(hostedOperations.LastImportRequired);
            Assert.True(hostedOperations.LastImportVerbose);
            Assert.Equal("Pester", hostedOperations.LastImportModules.Single().Name);
            Assert.NotEmpty(hostedOperations.LastTargets);
        }
        finally
        {
            try { root.Delete(recursive: true); } catch { /* best effort */ }
        }
    }

    [Fact]
    public void Run_SignsBeforeDocumentationExtraction()
    {
        var root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "PowerForge.Tests", Guid.NewGuid().ToString("N")));
        try
        {
            const string moduleName = "TestModule";
            WriteMinimalModule(root.FullName, moduleName, "1.0.0");

            var hostedOperations = new FakeHostedOperations();
            var runner = new ModulePipelineRunner(
                new NullLogger(),
                new ThrowingPowerShellRunner(),
                new FakeMetadataProvider(),
                hostedOperations);

            var spec = new ModulePipelineSpec
            {
                Build = new ModuleBuildSpec
                {
                    Name = moduleName,
                    SourcePath = root.FullName,
                    Version = "1.0.0"
                },
                Install = new ModulePipelineInstallOptions { Enabled = false },
                Segments = new IConfigurationSegment[]
                {
                    new ConfigurationOptionsSegment
                    {
                        Options = new ConfigurationOptions
                        {
                            Signing = new SigningOptionsConfiguration
                            {
                                CertificateThumbprint = "ABC123"
                            }
                        }
                    },
                    new ConfigurationBuildSegment
                    {
                        BuildModule = new BuildModuleConfiguration
                        {
                            SignMerged = true
                        }
                    },
                    new ConfigurationDocumentationSegment
                    {
                        Configuration = new DocumentationConfiguration
                        {
                            Path = "Docs",
                            PathReadme = "Docs\\Readme.md"
                        }
                    },
                    new ConfigurationBuildDocumentationSegment
                    {
                        Configuration = new BuildDocumentationConfiguration
                        {
                            Enable = true,
                            GenerateExternalHelp = false
                        }
                    }
                }
            };

            var plan = runner.Plan(spec);
            runner.Run(spec, plan);

            Assert.Equal(new[] { "Sign", "Docs" }, hostedOperations.OperationOrder);
        }
        finally
        {
            try { root.Delete(recursive: true); } catch { /* best effort */ }
        }
    }

    [Fact]
    public void Run_DocumentationParityUsesRefreshedManifestExports()
    {
        var root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "PowerForge.Tests", Guid.NewGuid().ToString("N")));
        try
        {
            const string moduleName = "TestModule";
            WriteMinimalModule(root.FullName, moduleName, "1.0.0", functionsToExport: new[] { "Get-StaleCommand" });

            var hostedOperations = new FakeHostedOperations();
            var runner = new ModulePipelineRunner(
                new NullLogger(),
                new ThrowingPowerShellRunner(),
                new FakeMetadataProvider(),
                hostedOperations);

            var spec = new ModulePipelineSpec
            {
                Build = new ModuleBuildSpec
                {
                    Name = moduleName,
                    SourcePath = root.FullName,
                    Version = "1.0.0"
                },
                Install = new ModulePipelineInstallOptions { Enabled = false },
                Segments = new IConfigurationSegment[]
                {
                    new ConfigurationManifestSegment
                    {
                        Configuration = new ManifestConfiguration
                        {
                            FunctionsToExport = new[] { "Get-DocumentedCommand" },
                            CmdletsToExport = Array.Empty<string>(),
                            AliasesToExport = Array.Empty<string>()
                        }
                    },
                    new ConfigurationDocumentationSegment
                    {
                        Configuration = new DocumentationConfiguration
                        {
                            Path = "Docs",
                            PathReadme = "Docs\\Readme.md"
                        }
                    },
                    new ConfigurationBuildDocumentationSegment
                    {
                        Configuration = new BuildDocumentationConfiguration
                        {
                            Enable = true,
                            GenerateExternalHelp = false
                        }
                    }
                }
            };

            var plan = runner.Plan(spec);
            runner.Run(spec, plan);

            Assert.Equal(new[] { "Docs" }, hostedOperations.OperationOrder);
            Assert.Equal("Get-DocumentedCommand", hostedOperations.LastDocumentationCommands.Single());
        }
        finally
        {
            try { root.Delete(recursive: true); } catch { /* best effort */ }
        }
    }

    [Fact]
    public void Run_DocumentationValidationReceivesAuthoredHelpSnapshot()
    {
        var root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "PowerForge.Tests", Guid.NewGuid().ToString("N")));
        try
        {
            const string moduleName = "TestModule";
            WriteMinimalModule(root.FullName, moduleName, "1.0.0");

            var authoredPayload = new DocumentationExtractionPayload
            {
                ModuleName = moduleName,
                Commands =
                {
                    new DocumentationCommandHelp
                    {
                        Name = "Get-Test",
                        Parameters =
                        {
                            new DocumentationParameterHelp { Name = "Name", Description = string.Empty }
                        }
                    }
                }
            };
            var hostedOperations = new FakeHostedOperations
            {
                NextAuthoredHelpPayload = authoredPayload
            };
            var runner = new ModulePipelineRunner(
                new NullLogger(),
                new ThrowingPowerShellRunner(),
                new FakeMetadataProvider(),
                hostedOperations);

            var spec = new ModulePipelineSpec
            {
                Build = new ModuleBuildSpec
                {
                    Name = moduleName,
                    SourcePath = root.FullName,
                    Version = "1.0.0"
                },
                Install = new ModulePipelineInstallOptions { Enabled = false },
                Segments = new IConfigurationSegment[]
                {
                    new ConfigurationDocumentationSegment
                    {
                        Configuration = new DocumentationConfiguration
                        {
                            Path = "Docs",
                            PathReadme = "Docs\\Readme.md"
                        }
                    },
                    new ConfigurationBuildDocumentationSegment
                    {
                        Configuration = new BuildDocumentationConfiguration
                        {
                            Enable = true,
                            GenerateExternalHelp = false
                        }
                    },
                    new ConfigurationValidationSegment
                    {
                        Settings = new ModuleValidationSettings
                        {
                            Enable = true
                        }
                    }
                }
            };

            var plan = runner.Plan(spec);
            runner.Run(spec, plan);

            Assert.NotNull(hostedOperations.LastValidationSpec);
            Assert.Same(authoredPayload, hostedOperations.LastValidationSpec!.AuthoredHelpPayload);
        }
        finally
        {
            try { root.Delete(recursive: true); } catch { /* best effort */ }
        }
    }

    [Fact]
    public void Run_DocumentationGateSyncsRefreshedManifestToProjectRoot()
    {
        var root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "PowerForge.Tests", Guid.NewGuid().ToString("N")));
        try
        {
            const string moduleName = "TestModule";
            WriteMinimalModule(root.FullName, moduleName, "1.0.0", functionsToExport: new[] { "Get-StaleCommand" });

            var hostedOperations = new FakeHostedOperations();
            var runner = new ModulePipelineRunner(
                new NullLogger(),
                new ThrowingPowerShellRunner(),
                new FakeMetadataProvider(),
                hostedOperations);

            var spec = new ModulePipelineSpec
            {
                Build = new ModuleBuildSpec
                {
                    Name = moduleName,
                    SourcePath = root.FullName,
                    Version = "1.0.0"
                },
                Install = new ModulePipelineInstallOptions { Enabled = false },
                Segments = new IConfigurationSegment[]
                {
                    new ConfigurationGateSegment
                    {
                        Configuration = new GateConfiguration
                        {
                            Mode = ConfigurationGateMode.Documentation
                        }
                    },
                    new ConfigurationManifestSegment
                    {
                        Configuration = new ManifestConfiguration
                        {
                            FunctionsToExport = new[] { "Get-DocumentedCommand" },
                            CmdletsToExport = Array.Empty<string>(),
                            AliasesToExport = Array.Empty<string>()
                        }
                    },
                    new ConfigurationDocumentationSegment
                    {
                        Configuration = new DocumentationConfiguration
                        {
                            Path = "Docs",
                            PathReadme = "Docs\\Readme.md"
                        }
                    },
                    new ConfigurationBuildDocumentationSegment
                    {
                        Configuration = new BuildDocumentationConfiguration
                        {
                            Enable = true,
                            GenerateExternalHelp = false
                        }
                    }
                }
            };

            var plan = runner.Plan(spec);
            runner.Run(spec, plan);

            var projectManifest = File.ReadAllText(Path.Combine(root.FullName, moduleName + ".psd1"));
            Assert.Contains("Get-DocumentedCommand", projectManifest, StringComparison.Ordinal);
            Assert.DoesNotContain("Get-StaleCommand", projectManifest, StringComparison.Ordinal);
        }
        finally
        {
            try { root.Delete(recursive: true); } catch { /* best effort */ }
        }
    }

    [Fact]
    public void Plan_DocumentationGatePreservesManifestVersionAndSuppressesDelivery()
    {
        var root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "PowerForge.Tests", Guid.NewGuid().ToString("N")));
        try
        {
            const string moduleName = "TestModule";
            WriteMinimalModule(root.FullName, moduleName, "1.2.3");

            var runner = new ModulePipelineRunner(
                new NullLogger(),
                new ThrowingPowerShellRunner(),
                new FakeMetadataProvider(),
                new FakeHostedOperations());

            var spec = new ModulePipelineSpec
            {
                Build = new ModuleBuildSpec
                {
                    Name = moduleName,
                    SourcePath = root.FullName,
                    Version = "9.9.9"
                },
                Install = new ModulePipelineInstallOptions { Enabled = false },
                Segments = new IConfigurationSegment[]
                {
                    new ConfigurationGateSegment
                    {
                        Configuration = new GateConfiguration
                        {
                            Mode = ConfigurationGateMode.Documentation
                        }
                    },
                    new ConfigurationOptionsSegment
                    {
                        Options = new ConfigurationOptions
                        {
                            Delivery = new DeliveryOptionsConfiguration
                            {
                                Enable = true,
                                IncludeRootReadme = true
                            }
                        }
                    },
                    new ConfigurationDocumentationSegment
                    {
                        Configuration = new DocumentationConfiguration
                        {
                            Path = "Docs",
                            PathReadme = "Docs\\Readme.md"
                        }
                    },
                    new ConfigurationBuildDocumentationSegment
                    {
                        Configuration = new BuildDocumentationConfiguration
                        {
                            Enable = true,
                            GenerateExternalHelp = false
                        }
                    }
                }
            };

            var plan = runner.Plan(spec);

            Assert.Equal("1.2.3", plan.ExpectedVersion);
            Assert.Equal("1.2.3", plan.ResolvedVersion);
            Assert.Equal("1.2.3", plan.BuildSpec.Version);
            Assert.Null(plan.Delivery);
        }
        finally
        {
            try { root.Delete(recursive: true); } catch { /* best effort */ }
        }
    }

    [Fact]
    public void Run_DocumentationGateRequiresDocumentationConfiguration()
    {
        var root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "PowerForge.Tests", Guid.NewGuid().ToString("N")));
        try
        {
            const string moduleName = "TestModule";
            WriteMinimalModule(root.FullName, moduleName, "1.0.0");

            var hostedOperations = new FakeHostedOperations();
            var runner = new ModulePipelineRunner(
                new NullLogger(),
                new ThrowingPowerShellRunner(),
                new FakeMetadataProvider(),
                hostedOperations);

            var spec = new ModulePipelineSpec
            {
                Build = new ModuleBuildSpec
                {
                    Name = moduleName,
                    SourcePath = root.FullName,
                    Version = "1.0.0"
                },
                Install = new ModulePipelineInstallOptions { Enabled = false },
                Segments = new IConfigurationSegment[]
                {
                    new ConfigurationGateSegment
                    {
                        Configuration = new GateConfiguration
                        {
                            Mode = ConfigurationGateMode.Documentation
                        }
                    },
                    new ConfigurationBuildSegment
                    {
                        BuildModule = new BuildModuleConfiguration
                        {
                            ResolveMissingModulesOnline = true
                        }
                    },
                    new ConfigurationModuleSegment
                    {
                        Kind = ModuleDependencyKind.RequiredModule,
                        Configuration = new ModuleDependencyConfiguration
                        {
                            ModuleName = "Pester",
                            RequiredVersion = "Latest"
                        }
                    }
                }
            };

            var ex = Assert.Throws<InvalidOperationException>(() => runner.Run(spec));

            Assert.Contains("Gate mode Documentation requires", ex.Message, StringComparison.Ordinal);
            Assert.Empty(hostedOperations.OperationOrder);
        }
        finally
        {
            try { root.Delete(recursive: true); } catch { /* best effort */ }
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData(".")]
    public void Run_DocumentationGateRejectsProjectRootDocumentationPathBeforeDependencyPreflight(string docsPath)
    {
        var root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "PowerForge.Tests", Guid.NewGuid().ToString("N")));
        try
        {
            const string moduleName = "TestModule";
            WriteMinimalModule(root.FullName, moduleName, "1.0.0");

            var hostedOperations = new FakeHostedOperations();
            var runner = new ModulePipelineRunner(
                new NullLogger(),
                new ThrowingPowerShellRunner(),
                new FakeMetadataProvider(),
                hostedOperations);

            var spec = new ModulePipelineSpec
            {
                Build = new ModuleBuildSpec
                {
                    Name = moduleName,
                    SourcePath = root.FullName,
                    Version = "1.0.0"
                },
                Install = new ModulePipelineInstallOptions { Enabled = false },
                Segments = new IConfigurationSegment[]
                {
                    new ConfigurationGateSegment
                    {
                        Configuration = new GateConfiguration
                        {
                            Mode = ConfigurationGateMode.Documentation
                        }
                    },
                    new ConfigurationBuildSegment
                    {
                        BuildModule = new BuildModuleConfiguration
                        {
                            ResolveMissingModulesOnline = true
                        }
                    },
                    new ConfigurationModuleSegment
                    {
                        Kind = ModuleDependencyKind.RequiredModule,
                        Configuration = new ModuleDependencyConfiguration
                        {
                            ModuleName = "Pester",
                            RequiredVersion = "Latest"
                        }
                    },
                    new ConfigurationDocumentationSegment
                    {
                        Configuration = new DocumentationConfiguration
                        {
                            Path = docsPath,
                            PathReadme = "Readme.md"
                        }
                    },
                    new ConfigurationBuildDocumentationSegment
                    {
                        Configuration = new BuildDocumentationConfiguration
                        {
                            Enable = true
                        }
                    }
                }
            };

            var ex = Assert.Throws<InvalidOperationException>(() => runner.Run(spec));

            Assert.Contains("project root", ex.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Empty(hostedOperations.OperationOrder);
        }
        finally
        {
            try { root.Delete(recursive: true); } catch { /* best effort */ }
        }
    }

    private static void WriteMinimalModule(string moduleRoot, string moduleName, string version, string[]? functionsToExport = null)
    {
        var functions = functionsToExport ?? Array.Empty<string>();
        Directory.CreateDirectory(moduleRoot);
        File.WriteAllText(Path.Combine(moduleRoot, $"{moduleName}.psm1"), string.Empty);
        File.WriteAllText(
            Path.Combine(moduleRoot, $"{moduleName}.psd1"),
            $"@{{ ModuleVersion = '{version}'; RootModule = '{moduleName}.psm1'; FunctionsToExport = @({FormatStringArray(functions)}); CmdletsToExport = @(); AliasesToExport = @() }}");
    }

    private static string FormatStringArray(string[] values)
        => string.Join(", ", values.Select(static value => "'" + value.Replace("'", "''") + "'"));

    private static void InvokeRunImportModules(ModulePipelineRunner runner, ModulePipelinePlan plan, ModuleBuildResult buildResult)
    {
        var method = typeof(ModulePipelineRunner).GetMethod("RunImportModules", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.True(method is not null, "RunImportModules method signature may have changed.");
        method!.Invoke(runner, new object?[] { plan, buildResult, null });
    }

    private sealed class FakeMetadataProvider : IModuleDependencyMetadataProvider
    {
        public IReadOnlyDictionary<string, InstalledModuleMetadata> GetLatestInstalledModules(IReadOnlyList<string> names)
            => (names ?? Array.Empty<string>())
                .Where(static name => !string.IsNullOrWhiteSpace(name))
                .ToDictionary(
                    static name => name,
                    static name => new InstalledModuleMetadata(name, null, null, null),
                    StringComparer.OrdinalIgnoreCase);

        public IReadOnlyList<RequiredModuleReference> GetRequiredModulesForInstalledModule(string moduleName)
            => Array.Empty<RequiredModuleReference>();

        public IReadOnlyDictionary<string, (string? Version, string? Guid)> ResolveLatestOnlineVersions(
            IReadOnlyCollection<string> names,
            string? repository,
            RepositoryCredential? credential,
            bool prerelease)
            => new Dictionary<string, (string? Version, string? Guid)>(StringComparer.OrdinalIgnoreCase);
    }

    private sealed class FakeHostedOperations : IModulePipelineHostedOperations
    {
        public int ImportValidationCalls { get; private set; }
        public bool LastImportRequired { get; private set; }
        public bool LastImportSelf { get; private set; }
        public bool LastImportVerbose { get; private set; }
        public ImportModuleEntry[] LastImportModules { get; private set; } = Array.Empty<ImportModuleEntry>();
        public ModuleImportValidationTarget[] LastTargets { get; private set; } = Array.Empty<ModuleImportValidationTarget>();
        public int SignCalls { get; private set; }
        public int PublishCalls { get; private set; }
        public string[] LastPackageFilePaths { get; private set; } = Array.Empty<string>();
        public string[] LastIncludePatterns { get; private set; } = Array.Empty<string>();
        public string[] LastExcludePatterns { get; private set; } = Array.Empty<string>();
        public SigningOptionsConfiguration? LastSigningOptions { get; private set; }
        public ModuleSigningResult NextSigningResult { get; set; } = new();
        public Queue<ModuleSigningResult> SigningResults { get; } = new();
        public bool AutoSuccessfulSigningResult { get; set; }
        public bool RejectIncompleteBinaryPayload { get; set; }
        public bool AutoSuccessfulPublishResult { get; set; }
        public ModulePublisher? RepositoryPublisher { get; set; }
        public bool SatisfyDependencies { get; set; }
        public Action<int>? SigningCallStarted { get; set; }
        public Action<int, string[]>? SigningFilesCompleted { get; set; }
        public Action? BeforeRemotePublishAttempted { get; set; }
        public Action? BeforeRemoteSideEffectObserved { get; set; }
        public bool InvokeRemoteSideEffectObserved { get; set; }
        public Action<ModulePipelineActionConfiguration, ModulePipelineActionContext>? ActionStarted { get; set; }
        public List<string> SigningRootPaths { get; } = new();
        public List<string> BinaryDependencyRootPaths { get; } = new();
        public List<string> OperationOrder { get; } = new();
        public string[] LastDocumentationCommands { get; private set; } = Array.Empty<string>();
        public ArtefactBuildResult[] LastPublishedArtefacts { get; private set; } = Array.Empty<ArtefactBuildResult>();
        public DocumentationExtractionPayload? NextAuthoredHelpPayload { get; set; }
        public ModuleValidationSpec? LastValidationSpec { get; private set; }

        public IReadOnlyList<ModuleDependencyInstallResult> EnsureDependenciesInstalled(
            ModuleDependency[] dependencies,
            ModuleSkipConfiguration? skipModules,
            bool force,
            string? repository,
            RepositoryCredential? credential,
            bool prerelease)
        {
            if (!SatisfyDependencies)
                throw new InvalidOperationException("Not used in this test.");
            return dependencies.Select(dependency => new ModuleDependencyInstallResult(
                dependency.Name, dependency.RequiredVersion ?? dependency.MinimumVersion,
                dependency.RequiredVersion ?? dependency.MinimumVersion,
                dependency.RequiredVersion ?? dependency.MinimumVersion,
                ModuleDependencyInstallStatus.Satisfied, "test-host", "Already available in the test host.")).ToArray();
        }

        public DocumentationBuildResult BuildDocumentation(
            string moduleName,
            string stagingPath,
            string moduleManifestPath,
            DocumentationConfiguration documentation,
            BuildDocumentationConfiguration buildDocumentation,
            IModulePipelineProgressReporter progress,
            ModulePipelineStep? extractStep,
            ModulePipelineStep? writeStep,
            ModulePipelineStep? externalHelpStep)
        {
            OperationOrder.Add("Docs");
            var docsPath = Path.Combine(stagingPath, "Docs");
            Directory.CreateDirectory(docsPath);
            File.WriteAllText(Path.Combine(docsPath, "Readme.md"), "# TestModule" + Environment.NewLine);
            var exports = ModuleManifestExportReader.ReadExports(moduleManifestPath);
            LastDocumentationCommands = exports.Functions
                .Concat(exports.Cmdlets)
                .Where(static name => !string.IsNullOrWhiteSpace(name) &&
                                      name.IndexOf("*", StringComparison.OrdinalIgnoreCase) < 0 &&
                                      name.IndexOf("?", StringComparison.OrdinalIgnoreCase) < 0)
                .OrderBy(static name => name, StringComparer.OrdinalIgnoreCase)
                .ToArray();

            foreach (var commandName in LastDocumentationCommands)
            {
                File.WriteAllText(
                    Path.Combine(docsPath, commandName + ".md"),
                    "---" + Environment.NewLine +
                    "external help file: TestModule-help.xml" + Environment.NewLine +
                    "schema: 2.0.0" + Environment.NewLine +
                    "---" + Environment.NewLine +
                    "# " + commandName + Environment.NewLine);
            }

            return new DocumentationBuildResult(
                enabled: true,
                docsPath: docsPath,
                readmePath: Path.Combine(docsPath, "Readme.md"),
                succeeded: true,
                exitCode: 0,
                markdownFiles: LastDocumentationCommands.Length,
                externalHelpFilePath: string.Empty,
                errorMessage: null,
                externalHelpFilePaths: Array.Empty<string>(),
                authoredHelpPayload: NextAuthoredHelpPayload);
        }

        public ModuleValidationReport ValidateModule(ModuleValidationSpec spec)
        {
            LastValidationSpec = spec;
            return new ModuleValidationReport(Array.Empty<ModuleValidationCheckResult>());
        }

        public void EnsureBinaryDependenciesValid(string moduleRoot, string powerShellEdition, string? modulePath, string? validationTarget, IReadOnlyDictionary<string, string[]>? optionalDependencies = null)
        {
            BinaryDependencyRootPaths.Add(Path.GetFullPath(moduleRoot));
            if (!RejectIncompleteBinaryPayload)
                throw new InvalidOperationException("Not used in this test.");

            string corePath = Path.Combine(moduleRoot, "Lib", "Core");
            if (File.Exists(Path.Combine(corePath, "Consumer.dll")) &&
                !File.Exists(Path.Combine(corePath, "Dependency.dll")))
            {
                throw new InvalidOperationException("Delivered binary dependency is missing: Dependency.dll");
            }
        }

        public ModuleTestSuiteResult RunModuleTestSuite(ModuleTestSuiteSpec spec)
            => throw new InvalidOperationException("Not used in this test.");

        public ModulePublishResult PublishModule(
            PublishConfiguration publish,
            ModulePipelinePlan plan,
            ModuleBuildResult buildResult,
            IReadOnlyList<ArtefactBuildResult> artefactResults,
            bool includeScriptFolders,
            Action? remotePublishAttempted,
            Action? remoteSideEffectObserved,
            Action<string, string>? finalizeRepositoryModule,
            IGitHubReleaseProgressReporter? gitHubProgress,
            Action<RepositoryPublishDiagnosticException>? uploadFailed,
            Action<string?>? galleryPayloadPrepared)
        {
            PublishCalls++;
            if (RepositoryPublisher is not null)
            {
                return RepositoryPublisher.Publish(
                    publish, plan, buildResult, artefactResults, includeScriptFolders,
                    remotePublishAttempted, remoteSideEffectObserved,
                    finalizeRepositoryModule: finalizeRepositoryModule,
                    gitHubProgress: gitHubProgress);
            }
            if (!AutoSuccessfulPublishResult)
                throw new InvalidOperationException("Not used in this test.");

            if (InvokeRemoteSideEffectObserved)
            {
                BeforeRemoteSideEffectObserved?.Invoke();
                remoteSideEffectObserved?.Invoke();
            }
            BeforeRemotePublishAttempted?.Invoke();
            remotePublishAttempted?.Invoke();
            remoteSideEffectObserved?.Invoke();
            LastPublishedArtefacts = artefactResults.ToArray();
            string[] assets = LastPublishedArtefacts
                .SelectMany(static artefact => new[] { artefact.OutputPath }.Concat(artefact.EvidencePaths))
                .ToArray();
            return new ModulePublishResult(
                publish.Destination,
                publish.RepositoryName,
                publish.UserName,
                "v" + plan.ResolvedVersion,
                plan.ResolvedVersion,
                isPreRelease: false,
                assets,
                "https://example.invalid/release",
                succeeded: true,
                errorMessage: null);
        }

        public void ValidateModuleImports(
            string manifestPath,
            ImportModuleEntry[] modules,
            bool importRequired,
            bool importSelf,
            bool verbose,
            ModuleImportValidationTarget[] targets,
            Action<string>? outputLineReceived = null)
        {
            ImportValidationCalls++;
            LastImportModules = modules ?? Array.Empty<ImportModuleEntry>();
            LastImportRequired = importRequired;
            LastImportSelf = importSelf;
            LastImportVerbose = verbose;
            LastTargets = targets ?? Array.Empty<ModuleImportValidationTarget>();
        }

        public ModulePipelineActionResult RunAction(
            ModulePipelineActionConfiguration action,
            ModulePipelineActionContext context,
            string contextPath,
            string projectRoot)
        {
            if (ActionStarted is null)
                throw new InvalidOperationException("Not used in this test.");
            ActionStarted(action, context);
            return new ModulePipelineActionResult
            {
                Name = context.ActionName,
                Stage = context.Stage,
                Succeeded = true,
                ExitCode = 0,
                ContextPath = contextPath,
                WorkingDirectory = projectRoot
            };
        }

        public ModuleSigningResult SignModuleOutput(
            string moduleName,
            string rootPath,
            string[] packageFilePaths,
            string[] includePatterns,
            string[] excludeSubstrings,
            SigningOptionsConfiguration signing, Action<int, int, string>? progress = null)
        {
            OperationOrder.Add("Sign");
            SignCalls++;
            SigningCallStarted?.Invoke(SignCalls);
            SigningRootPaths.Add(Path.GetFullPath(rootPath));
            LastPackageFilePaths = packageFilePaths ?? Array.Empty<string>();
            LastIncludePatterns = includePatterns ?? Array.Empty<string>();
            LastExcludePatterns = excludeSubstrings ?? Array.Empty<string>();
            LastSigningOptions = signing;
            if (SigningResults.Count > 0)
                return SigningResults.Dequeue();
            if (!AutoSuccessfulSigningResult)
                return NextSigningResult;

            string[] verified = LastPackageFilePaths
                .Where(path => LastIncludePatterns.Any(pattern =>
                    string.Equals("*", pattern, StringComparison.Ordinal) ||
                    string.Equals("*" + Path.GetExtension(path), pattern, StringComparison.OrdinalIgnoreCase)))
                .Where(path => !LastExcludePatterns.Any(excluded =>
                    path.IndexOf(excluded, StringComparison.OrdinalIgnoreCase) >= 0))
                .ToArray();
            SigningFilesCompleted?.Invoke(SignCalls, verified);
            return new ModuleSigningResult
            {
                TotalMatched = verified.Length,
                TotalAfterExclude = verified.Length,
                SignedNew = verified.Length,
                VerifiedFilePaths = verified
            };
        }
    }

    private sealed class ThrowingPowerShellRunner : IPowerShellRunner
    {
        public PowerShellRunResult Run(PowerShellRunRequest request)
            => throw new InvalidOperationException("PowerShell runner should not be used in this test.");
    }
}
