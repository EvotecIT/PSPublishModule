using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;

namespace PowerForge.Tests;

public sealed partial class ModulePipelineInstallSigningTests
{
    [Fact]
    public void SignedAutoRevisionInstall_ResignsOnlyChangedManifestBeforeDelivery()
    {
        var root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "PowerForge.Tests", Guid.NewGuid().ToString("N")));
        try
        {
            const string moduleName = "SignedTestModule";
            var sourceRoot = Directory.CreateDirectory(Path.Combine(root.FullName, "source"));
            WriteMinimalModule(sourceRoot.FullName, moduleName, "1.0.0");
            var installRoot = Directory.CreateDirectory(Path.Combine(root.FullName, "modules"));
            Directory.CreateDirectory(Path.Combine(installRoot.FullName, moduleName, "1.0.0"));
            var hosted = new RecordingHostedOperations { MarkSignedFiles = true };
            var spec = CreateSpec(sourceRoot.FullName, moduleName, installRoot.FullName);
            var runner = new ModulePipelineRunner(
                new NullLogger(),
                powerShellRunner: null,
                moduleDependencyMetadataProvider: null,
                hostedOperations: hosted);

            var plan = runner.Plan(spec);
            var result = runner.Run(spec, plan);

            Assert.Equal(InstallationStrategy.AutoRevision, plan.InstallStrategy);
            Assert.Equal("1.0.0.1", result.InstallResult?.Version);
            var installedRoot = Assert.Single(result.InstallResult?.InstalledPaths ?? Array.Empty<string>());
            var installedManifest = Path.Combine(installedRoot, moduleName + ".psd1");
            Assert.True(ManifestEditor.TryGetTopLevelString(installedManifest, "ModuleVersion", out var installedVersion));
            Assert.Equal("1.0.0.1", installedVersion);

            var installSigningCall = Assert.Single(hosted.SigningCalls, static call => call.OverwriteSigned);
            var signedManifest = Assert.Single(installSigningCall.FilePaths);
            Assert.EndsWith(moduleName + ".psd1", signedManifest, StringComparison.OrdinalIgnoreCase);
            Assert.Equal("1.0.0.1", installSigningCall.ManifestVersion);
            Assert.Equal(hosted.InstallManifestSha256, ComputeSha256(installedManifest));
            Assert.DoesNotContain(
                installSigningCall.FilePaths,
                static path => path.EndsWith(".psm1", StringComparison.OrdinalIgnoreCase));
            Assert.NotNull(result.SigningResult);
            Assert.Equal(1, result.SigningResult.Resigned);
            Assert.Contains(
                Path.GetFullPath(installedManifest),
                result.SigningResult.VerifiedFilePaths.Select(Path.GetFullPath),
                StringComparer.OrdinalIgnoreCase);
        }
        finally
        {
            try { root.Delete(recursive: true); } catch { /* best effort */ }
        }
    }

    [Fact]
    public void SignedAutoRevisionInstall_DoesNotSignManifestExcludedByPolicy()
    {
        var root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "PowerForge.Tests", Guid.NewGuid().ToString("N")));
        try
        {
            const string moduleName = "SignedTestModule";
            var sourceRoot = Directory.CreateDirectory(Path.Combine(root.FullName, "source"));
            WriteMinimalModule(sourceRoot.FullName, moduleName, "1.0.0");
            var installRoot = Directory.CreateDirectory(Path.Combine(root.FullName, "modules"));
            Directory.CreateDirectory(Path.Combine(installRoot.FullName, moduleName, "1.0.0"));
            var hosted = new RecordingHostedOperations { HonorSigningPatterns = true };
            var spec = CreateSpec(sourceRoot.FullName, moduleName, installRoot.FullName);
            var signing = spec.Segments.OfType<ConfigurationOptionsSegment>().Single().Options.Signing!;
            signing.Include = new[] { "*.psm1" };
            var runner = new ModulePipelineRunner(
                new NullLogger(),
                powerShellRunner: null,
                moduleDependencyMetadataProvider: null,
                hostedOperations: hosted);

            var result = runner.Run(spec, runner.Plan(spec));

            var installedRoot = Assert.Single(result.InstallResult?.InstalledPaths ?? Array.Empty<string>());
            var installedManifest = Path.Combine(installedRoot, moduleName + ".psd1");
            Assert.True(ManifestEditor.TryGetTopLevelString(installedManifest, "ModuleVersion", out var installedVersion));
            Assert.Equal("1.0.0.1", installedVersion);
            Assert.DoesNotContain(hosted.SigningCalls, static call => call.OverwriteSigned);
            Assert.DoesNotContain("# test install signature", File.ReadAllText(installedManifest), StringComparison.Ordinal);
            Assert.NotNull(result.SigningResult);
            Assert.Equal(0, result.SigningResult.Resigned);
        }
        finally
        {
            try { root.Delete(recursive: true); } catch { /* best effort */ }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SignedAutoRevisionInstall_RollsBackWhenSignedPayloadIsChangedOrMissing(bool deletePayload)
    {
        var root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "PowerForge.Tests", Guid.NewGuid().ToString("N")));
        try
        {
            const string moduleName = "SignedTestModule";
            var sourceRoot = Directory.CreateDirectory(Path.Combine(root.FullName, "source"));
            WriteMinimalModule(sourceRoot.FullName, moduleName, "1.0.0");
            var installRoot = Directory.CreateDirectory(Path.Combine(root.FullName, "modules"));
            Directory.CreateDirectory(Path.Combine(installRoot.FullName, moduleName, "1.0.0"));
            var hosted = new RecordingHostedOperations
            {
                AfterInstallManifestVersionObserved = (_, manifestPath) =>
                {
                    var payloadPath = Path.Combine(Path.GetDirectoryName(manifestPath)!, moduleName + ".psm1");
                    if (deletePayload)
                        File.Delete(payloadPath);
                    else
                        File.AppendAllText(payloadPath, "tampered");
                }
            };
            var spec = CreateSpec(sourceRoot.FullName, moduleName, installRoot.FullName);
            var runner = new ModulePipelineRunner(
                new NullLogger(),
                powerShellRunner: null,
                moduleDependencyMetadataProvider: null,
                hostedOperations: hosted);

            var exception = Assert.Throws<InvalidOperationException>(() => runner.Run(spec, runner.Plan(spec)));

            Assert.Contains("Signed payload", exception.Message, StringComparison.OrdinalIgnoreCase);
            Assert.False(Directory.Exists(Path.Combine(installRoot.FullName, moduleName, "1.0.0.1")));
        }
        finally
        {
            try { root.Delete(recursive: true); } catch { /* best effort */ }
        }
    }

    [Fact]
    public void SignedAutoRevisionInstall_DoesNotDeliverManifestWhenResigningFails()
    {
        var root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "PowerForge.Tests", Guid.NewGuid().ToString("N")));
        try
        {
            const string moduleName = "SignedTestModule";
            var sourceRoot = Directory.CreateDirectory(Path.Combine(root.FullName, "source"));
            WriteMinimalModule(sourceRoot.FullName, moduleName, "1.0.0");

            var installRoot = Directory.CreateDirectory(Path.Combine(root.FullName, "modules"));
            Directory.CreateDirectory(Path.Combine(installRoot.FullName, moduleName, "1.0.0"));
            var hosted = new RecordingHostedOperations { FailInstallManifestSigning = true };
            var spec = CreateSpec(sourceRoot.FullName, moduleName, installRoot.FullName);
            var runner = new ModulePipelineRunner(
                new NullLogger(),
                powerShellRunner: null,
                moduleDependencyMetadataProvider: null,
                hostedOperations: hosted);

            var exception = Assert.Throws<InvalidOperationException>(() => runner.Run(spec, runner.Plan(spec)));

            Assert.Contains("install manifest signing failed", exception.Message, StringComparison.OrdinalIgnoreCase);
            Assert.False(Directory.Exists(Path.Combine(installRoot.FullName, moduleName, "1.0.0.1")));
        }
        finally
        {
            try { root.Delete(recursive: true); } catch { /* best effort */ }
        }
    }

    [Fact]
    public void SignedAutoRevisionInstall_DoesNotOverwriteDestinationCreatedWhileSigning()
    {
        var root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "PowerForge.Tests", Guid.NewGuid().ToString("N")));
        try
        {
            const string moduleName = "SignedTestModule";
            var sourceRoot = Directory.CreateDirectory(Path.Combine(root.FullName, "source"));
            WriteMinimalModule(sourceRoot.FullName, moduleName, "1.0.0");

            var installRoot = Directory.CreateDirectory(Path.Combine(root.FullName, "modules"));
            Directory.CreateDirectory(Path.Combine(installRoot.FullName, moduleName, "1.0.0"));
            var concurrentDestination = Path.Combine(installRoot.FullName, moduleName, "1.0.0.1");
            var sentinelPath = Path.Combine(concurrentDestination, "sentinel.txt");
            var hosted = new RecordingHostedOperations
            {
                AfterInstallManifestVersionObserved = (_, _) =>
                {
                    Directory.CreateDirectory(concurrentDestination);
                    File.WriteAllText(sentinelPath, "concurrent install");
                }
            };
            var spec = CreateSpec(sourceRoot.FullName, moduleName, installRoot.FullName);
            var runner = new ModulePipelineRunner(
                new NullLogger(),
                powerShellRunner: null,
                moduleDependencyMetadataProvider: null,
                hostedOperations: hosted);

            var exception = Assert.Throws<UnauthorizedAccessException>(() => runner.Run(spec, runner.Plan(spec)));

            Assert.Contains("will not be overwritten", exception.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Equal("concurrent install", File.ReadAllText(sentinelPath));
            Assert.False(File.Exists(Path.Combine(concurrentDestination, moduleName + ".psd1")));
            Assert.Empty(Directory.EnumerateDirectories(
                Path.Combine(installRoot.FullName, moduleName),
                ".tmp_install_*",
                SearchOption.TopDirectoryOnly));
        }
        finally
        {
            try { root.Delete(recursive: true); } catch { /* best effort */ }
        }
    }

    [Fact]
    public void DestinationRoots_CanonicalizeTrailingSeparators()
    {
        var root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "PowerForge.Tests", Guid.NewGuid().ToString("N")));
        try
        {
            var roots = ModuleInstaller.ResolveDestinationRoots(new[]
            {
                root.FullName,
                root.FullName + Path.DirectorySeparatorChar
            });

            Assert.Single(roots);
            Assert.Equal(root.FullName, roots[0]);
        }
        finally
        {
            try { root.Delete(recursive: true); } catch { /* best effort */ }
        }
    }

    [CaseSensitiveTempFact]
    public void DestinationRoots_PreserveCaseDistinctDirectoriesOnCaseSensitiveFileSystems()
    {
        var root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "PowerForge.Tests", Guid.NewGuid().ToString("N")));
        try
        {
            var upper = Directory.CreateDirectory(Path.Combine(root.FullName, "User"));
            var lower = Directory.CreateDirectory(Path.Combine(root.FullName, "user"));

            var roots = ModuleInstaller.ResolveDestinationRoots(new[] { upper.FullName, lower.FullName });

            Assert.Equal(2, roots.Count);
        }
        finally
        {
            try { root.Delete(recursive: true); } catch { /* best effort */ }
        }
    }

    [Fact]
    public void InstallLock_BestEffortRetainsWritableRoots()
    {
        var root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "PowerForge.Tests", Guid.NewGuid().ToString("N")));
        try
        {
            var usableRoot = Directory.CreateDirectory(Path.Combine(root.FullName, "usable"));
            var blockedRoot = Directory.CreateDirectory(Path.Combine(root.FullName, "blocked"));
            File.WriteAllText(Path.Combine(blockedRoot.FullName, ".powerforge"), "blocks lock directory creation");

            using var installLock = ModuleInstallOperationLock.Acquire(
                new[] { blockedRoot.FullName, usableRoot.FullName },
                "SignedTestModule",
                requireAllRoots: false);

            Assert.Single(installLock.LockedRoots);
            Assert.Equal(usableRoot.FullName, installLock.LockedRoots[0]);
            Assert.Single(installLock.Failures);
            Assert.Contains(blockedRoot.FullName, installLock.Failures[0], StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            try { root.Delete(recursive: true); } catch { /* best effort */ }
        }
    }

    [Fact]
    public void InstallLock_DeduplicatesPhysicalRootAliases()
    {
        var root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "PowerForge.Tests", Guid.NewGuid().ToString("N")));
        try
        {
            var physicalRoot = Directory.CreateDirectory(Path.Combine(root.FullName, "physical"));
            var aliasRoot = Path.Combine(root.FullName, "alias");
            try { Directory.CreateSymbolicLink(aliasRoot, physicalRoot.FullName); }
            catch (Exception exception) when (exception is UnauthorizedAccessException or IOException or PlatformNotSupportedException)
            {
                return;
            }

            using var installLock = ModuleInstallOperationLock.Acquire(
                new[] { physicalRoot.FullName, aliasRoot },
                "SignedTestModule",
                requireAllRoots: true);

            Assert.Single(installLock.LockedRoots);
            Assert.Empty(installLock.Failures);
        }
        finally
        {
            try { root.Delete(recursive: true); } catch { /* best effort */ }
        }
    }

    [Fact]
    public void SignedAutoRevisionInstall_RollsBackWhenAnyDestinationRootFails()
    {
        var root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "PowerForge.Tests", Guid.NewGuid().ToString("N")));
        try
        {
            const string moduleName = "SignedTestModule";
            var sourceRoot = Directory.CreateDirectory(Path.Combine(root.FullName, "source"));
            WriteMinimalModule(sourceRoot.FullName, moduleName, "1.0.0");

            var firstRoot = Directory.CreateDirectory(Path.Combine(root.FullName, "modules-first"));
            var secondRoot = Directory.CreateDirectory(Path.Combine(root.FullName, "modules-second"));
            var firstModuleRoot = Directory.CreateDirectory(Path.Combine(firstRoot.FullName, moduleName));
            Directory.CreateDirectory(Path.Combine(firstModuleRoot.FullName, "1.0.0"));
            WriteMinimalModule(firstModuleRoot.FullName, moduleName, "0.9.0");
            Directory.CreateDirectory(Path.Combine(secondRoot.FullName, moduleName, "1.0.0"));
            File.WriteAllText(Path.Combine(secondRoot.FullName, moduleName + ".blocked"), "unrelated");
            var blockedModuleRoot = Path.Combine(secondRoot.FullName, moduleName);
            Directory.Delete(blockedModuleRoot, recursive: true);
            File.WriteAllText(blockedModuleRoot, "blocks module directory creation");

            var hosted = new RecordingHostedOperations();
            var spec = CreateSpec(sourceRoot.FullName, moduleName, firstRoot.FullName, secondRoot.FullName);
            spec.Install!.LegacyFlatHandling = LegacyFlatModuleHandling.Delete;
            var runner = new ModulePipelineRunner(
                new NullLogger(),
                powerShellRunner: null,
                moduleDependencyMetadataProvider: null,
                hostedOperations: hosted);

            var exception = Assert.Throws<UnauthorizedAccessException>(() => runner.Run(spec, runner.Plan(spec)));

            Assert.Contains("every module root", exception.Message, StringComparison.OrdinalIgnoreCase);
            Assert.False(Directory.Exists(Path.Combine(firstRoot.FullName, moduleName, "1.0.0.1")));
            Assert.True(File.Exists(Path.Combine(firstModuleRoot.FullName, moduleName + ".psd1")));
            Assert.True(File.Exists(Path.Combine(firstModuleRoot.FullName, moduleName + ".psm1")));
            Assert.True(File.Exists(blockedModuleRoot));
            Assert.Equal("blocks module directory creation", File.ReadAllText(blockedModuleRoot));
        }
        finally
        {
            try { root.Delete(recursive: true); } catch { /* best effort */ }
        }
    }

    [Fact]
    public void TransactionalInstall_RollsBackWhenDeliveredValidationFails()
    {
        var root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "PowerForge.Tests", Guid.NewGuid().ToString("N")));
        try
        {
            const string moduleName = "SignedTestModule";
            var sourceRoot = Directory.CreateDirectory(Path.Combine(root.FullName, "source"));
            WriteMinimalModule(sourceRoot.FullName, moduleName, "1.0.0.1");
            var installRoot = Directory.CreateDirectory(Path.Combine(root.FullName, "modules"));
            var destination = Path.Combine(installRoot.FullName, moduleName, "1.0.0.1");
            var installer = new ModuleInstaller(new NullLogger());
            var options = new ModuleInstallerOptions(
                destinationRoots: new[] { installRoot.FullName },
                strategy: InstallationStrategy.Exact,
                keepVersions: 5,
                legacyFlatHandling: LegacyFlatModuleHandling.Ignore,
                preserveVersions: null,
                requireNewDestination: true,
                requireAllDestinationRoots: true);

            var exception = Assert.Throws<InvalidOperationException>(() =>
                installer.InstallFromStagingTransactional(
                    sourceRoot.FullName,
                    moduleName,
                    "1.0.0.1",
                    options,
                    installedPaths =>
                    {
                        var installedPath = Assert.Single(installedPaths);
                        File.AppendAllText(Path.Combine(installedPath, moduleName + ".psd1"), "corrupted");
                        throw new InvalidOperationException("delivered byte validation failed");
                    }));

            Assert.Contains("delivered byte validation failed", exception.Message, StringComparison.OrdinalIgnoreCase);
            Assert.False(Directory.Exists(destination));
        }
        finally
        {
            try { root.Delete(recursive: true); } catch { /* best effort */ }
        }
    }

    [Fact]
    public void TransactionalInstall_KeepsValidatedInstallWhenLegacyHousekeepingFails()
    {
        var root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "PowerForge.Tests", Guid.NewGuid().ToString("N")));
        try
        {
            const string moduleName = "SignedTestModule";
            var sourceRoot = Directory.CreateDirectory(Path.Combine(root.FullName, "source"));
            WriteMinimalModule(sourceRoot.FullName, moduleName, "1.0.0.1");
            var installRoot = Directory.CreateDirectory(Path.Combine(root.FullName, "modules"));
            var moduleRoot = Directory.CreateDirectory(Path.Combine(installRoot.FullName, moduleName));
            WriteMinimalModule(moduleRoot.FullName, moduleName, "0.9.0");
            var blockedLegacyDestination = Path.Combine(moduleRoot.FullName, "0.9.0");
            File.WriteAllText(blockedLegacyDestination, "blocks legacy conversion directory");
            var installedDestination = Path.Combine(moduleRoot.FullName, "1.0.0.1");
            var logger = new CollectingLogger();
            var installer = new ModuleInstaller(logger);
            var options = new ModuleInstallerOptions(
                destinationRoots: new[] { installRoot.FullName },
                strategy: InstallationStrategy.Exact,
                keepVersions: 5,
                legacyFlatHandling: LegacyFlatModuleHandling.Convert,
                preserveVersions: null,
                requireNewDestination: true,
                requireAllDestinationRoots: true);

            var result = installer.InstallFromStagingTransactional(
                sourceRoot.FullName,
                moduleName,
                "1.0.0.1",
                options,
                installedPaths => Assert.Single(installedPaths));

            Assert.Equal(installedDestination, Assert.Single(result.InstalledPaths));
            Assert.True(Directory.Exists(installedDestination));
            Assert.True(File.Exists(Path.Combine(moduleRoot.FullName, moduleName + ".psd1")));
            Assert.Equal("blocks legacy conversion directory", File.ReadAllText(blockedLegacyDestination));
            Assert.Contains(logger.Warnings, warning =>
                warning.Contains("post-install legacy/pruning housekeeping failed", StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            try { root.Delete(recursive: true); } catch { /* best effort */ }
        }
    }

    private static ModulePipelineSpec CreateSpec(string sourceRoot, string moduleName, params string[] installRoots)
        => new()
        {
            Build = new ModuleBuildSpec
            {
                Name = moduleName,
                SourcePath = sourceRoot,
                Version = "1.0.0",
                ExcludeDirectories = Array.Empty<string>(),
                ExcludeFiles = Array.Empty<string>()
            },
            Install = new ModulePipelineInstallOptions
            {
                Enabled = true,
                Strategy = InstallationStrategy.AutoRevision,
                KeepVersions = 5,
                Roots = installRoots,
                UpdateManifestToResolvedVersion = true
            },
            Segments = new IConfigurationSegment[]
            {
                new ConfigurationBuildSegment
                {
                    BuildModule = new BuildModuleConfiguration { SignMerged = true }
                },
                new ConfigurationOptionsSegment
                {
                    Options = new ConfigurationOptions
                    {
                        Signing = new SigningOptionsConfiguration { CertificateThumbprint = "AABBCC" }
                    }
                }
            }
        };

    private static void WriteMinimalModule(string root, string moduleName, string version)
    {
        File.WriteAllText(
            Path.Combine(root, moduleName + ".psd1"),
            $"@{{ ModuleVersion = '{version}'; RootModule = '{moduleName}.psm1'; FunctionsToExport = @(); CmdletsToExport = @(); AliasesToExport = @() }}");
        File.WriteAllText(Path.Combine(root, moduleName + ".psm1"), string.Empty);
    }

    private static string ComputeSha256(string path)
        => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));

    private sealed class CollectingLogger : ILogger
    {
        public List<string> Warnings { get; } = new();
        public bool IsVerbose => false;
        public void Info(string message) { }
        public void Success(string message) { }
        public void Warn(string message) => Warnings.Add(message);
        public void Error(string message) { }
        public void Verbose(string message) { }
    }

    private sealed class RecordingHostedOperations : IModulePipelineHostedOperations
    {
        public List<SigningCall> SigningCalls { get; } = new();
        public List<string> SignedFilePaths { get; } = new();
        public bool MarkSignedFiles { get; set; }
        public bool FailInstallManifestSigning { get; set; }
        public bool HonorSigningPatterns { get; set; }
        public bool RequireExistingSigningFiles { get; set; }
        public Action<string, string>? AfterInstallManifestVersionObserved { get; set; }
        public string? InstallManifestSha256 { get; private set; }

        public ModuleSigningResult SignModuleOutput(
            string moduleName,
            string rootPath,
            string[] packageFilePaths,
            string[] includePatterns,
            string[] excludeSubstrings,
            SigningOptionsConfiguration signing, Action<int, int, string>? progress = null)
        {
            var paths = packageFilePaths.Select(Path.GetFullPath).ToArray();
            if (RequireExistingSigningFiles)
                Assert.All(paths, path => Assert.True(File.Exists(path), "Missing signing candidate: " + path));
            var verifiedPaths = HonorSigningPatterns
                ? paths.Where(path => includePatterns.Any(pattern =>
                    pattern == "*" ||
                    string.Equals(pattern, "*" + Path.GetExtension(path), StringComparison.OrdinalIgnoreCase)))
                    .Where(path => !excludeSubstrings.Any(exclude =>
                        path.Contains(exclude, StringComparison.OrdinalIgnoreCase)))
                    .ToArray()
                : paths;
            string? manifestVersion = null;
            if (signing.OverwriteSigned == true && paths.Length == 1 &&
                paths[0].EndsWith(".psd1", StringComparison.OrdinalIgnoreCase))
            {
                Assert.True(ManifestEditor.TryGetTopLevelString(paths[0], "ModuleVersion", out manifestVersion));
            }

            SigningCalls.Add(new SigningCall(paths, signing.OverwriteSigned == true, manifestVersion));
            SignedFilePaths.AddRange(verifiedPaths);
            if (MarkSignedFiles)
                foreach (string path in verifiedPaths)
                {
                    // Like the signing script, refuse a changed manifest that still carries its old signature.
                    if (manifestVersion is not null)
                        Assert.DoesNotContain("# SIG # Begin signature block", File.ReadAllText(path), StringComparison.Ordinal);
                    File.AppendAllText(path, string.Join(
                        Environment.NewLine,
                        string.Empty,
                        "# SIG # Begin signature block",
                        "# synthetic delivery signature",
                        "# SIG # End signature block",
                        string.Empty));
                }
            if (manifestVersion is not null)
            {
                if (FailInstallManifestSigning)
                    throw new InvalidOperationException("install manifest signing failed");

                AfterInstallManifestVersionObserved?.Invoke(manifestVersion, paths[0]);
                File.AppendAllText(paths[0], Environment.NewLine + "# test install signature");
                InstallManifestSha256 = ComputeSha256(paths[0]);
            }

            return new ModuleSigningResult
            {
                TotalMatched = verifiedPaths.Length,
                TotalAfterExclude = verifiedPaths.Length,
                Attempted = verifiedPaths.Length,
                SignedNew = manifestVersion is null ? verifiedPaths.Length : 0,
                Resigned = manifestVersion is null ? 0 : verifiedPaths.Length,
                CertificateThumbprint = "AABBCC",
                VerifiedFilePaths = verifiedPaths
            };
        }

        public IReadOnlyList<ModuleDependencyInstallResult> EnsureDependenciesInstalled(
            ModuleDependency[] dependencies,
            ModuleSkipConfiguration? skipModules,
            bool force,
            string? repository,
            RepositoryCredential? credential,
            bool prerelease)
            => Array.Empty<ModuleDependencyInstallResult>();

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
            => throw new InvalidOperationException("Not used in this test.");

        public ModuleValidationReport ValidateModule(ModuleValidationSpec spec)
            => throw new InvalidOperationException("Not used in this test.");

        public void EnsureBinaryDependenciesValid(string moduleRoot, string powerShellEdition, string? modulePath, string? validationTarget, IReadOnlyDictionary<string, string[]>? optionalDependencies = null)
            => throw new InvalidOperationException("Not used in this test.");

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
            => throw new InvalidOperationException("Not used in this test.");

        public ModulePipelineActionResult RunAction(
            ModulePipelineActionConfiguration action,
            ModulePipelineActionContext context,
            string contextPath,
            string projectRoot)
            => throw new InvalidOperationException("Not used in this test.");

        public void ValidateModuleImports(
            string manifestPath,
            ImportModuleEntry[] modules,
            bool importRequired,
            bool importSelf,
            bool verbose,
            ModuleImportValidationTarget[] targets,
            Action<string>? outputLineReceived = null)
            => throw new InvalidOperationException("Not used in this test.");
    }

    private sealed record SigningCall(string[] FilePaths, bool OverwriteSigned, string? ManifestVersion);
}
