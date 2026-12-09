using System.IO.Compression;

namespace PowerForge.Tests;

public sealed class PowerForgeReleaseModulePackageProvenanceTests
{
    [Fact]
    public void CreateDotNetArtefactEntries_ExecutableOnlyPublish_IsVerifiedFinalPackage()
    {
        var root = Path.Combine(Path.GetTempPath(), "PowerForge.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var executablePath = Path.Combine(root, "Example.exe");
        try
        {
            File.WriteAllText(executablePath, "signed executable");
            var entry = Assert.Single(PowerForgeReleaseManifestWriter.CreateDotNetArtefactEntries(
                new DotNetPublishArtefactResult
                {
                    Target = "Example",
                    ExePath = executablePath,
                    Runtime = "win-x64",
                    Framework = "net10.0"
                },
                new DotNetPublishPlan
                {
                    UseControlledSourceProvenance = true,
                    Targets = [new DotNetPublishTargetPlan { Name = "Example", Version = "2.3.4" }]
                },
                sharedReleaseVersion: null));

            Assert.Equal(executablePath, entry.Path);
            Assert.Equal("2.3.4", entry.Version);
            Assert.True(entry.IsFinalPackageOutput);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void CreateDotNetArtefactEntries_DirectSignedPublishIncludesInventoryEvidence()
    {
        string root = Directory.CreateTempSubdirectory().FullName;
        try
        {
            string executablePath = Path.Combine(root, "Example.exe");
            string inventoryPath = executablePath + PowerForgePortablePayloadInventory.DirectInventorySuffix;
            string signaturePath = executablePath + PowerForgePortablePayloadInventory.DirectSignatureSuffix;
            File.WriteAllText(executablePath, "signed executable");
            File.WriteAllText(inventoryPath, "inventory");
            File.WriteAllText(signaturePath, "signature");

            PowerForgeReleaseAssetEntry[] entries = PowerForgeReleaseManifestWriter.CreateDotNetArtefactEntries(
                new DotNetPublishArtefactResult
                {
                    Target = "Example",
                    ExePath = executablePath,
                    Runtime = "win-x64",
                    Framework = "net10.0",
                    SignedFiles = 1,
                    EvidencePaths = new[] { inventoryPath, signaturePath }
                },
                new DotNetPublishPlan
                {
                    UseControlledSourceProvenance = true,
                    Targets = [new DotNetPublishTargetPlan { Name = "Example", Version = "2.3.4" }]
                },
                sharedReleaseVersion: null).ToArray();

            Assert.Equal(3, entries.Length);
            Assert.Contains(entries, entry => entry.Path == executablePath && entry.IsFinalPackageOutput);
            Assert.Contains(entries, entry => entry.Path == inventoryPath && entry.Category == PowerForgeReleaseAssetCategory.Metadata);
            Assert.Contains(entries, entry => entry.Path == signaturePath && entry.Category == PowerForgeReleaseAssetCategory.Metadata);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void CreateDotNetArtefactEntries_SignedArchiveRejectsIncompleteEvidence(
        bool includeInventory, bool includeSignature)
    {
        string root = Directory.CreateTempSubdirectory().FullName;
        try
        {
            string archivePath = Path.Combine(root, "Example.zip");
            string inventoryPath = archivePath + PowerForgePortablePayloadInventory.DirectInventorySuffix;
            string signaturePath = archivePath + PowerForgePortablePayloadInventory.DirectSignatureSuffix;
            File.WriteAllText(archivePath, "archive");
            if (includeInventory) File.WriteAllText(inventoryPath, "inventory");
            if (includeSignature) File.WriteAllText(signaturePath, "signature");

            var artifact = new DotNetPublishArtefactResult
            {
                Target = "Example",
                ZipPath = archivePath,
                Runtime = "win-x64",
                Framework = "net10.0",
                SignedFiles = 1,
                EvidencePaths = [inventoryPath, signaturePath]
            };

            InvalidOperationException error = Assert.Throws<InvalidOperationException>(() =>
                PowerForgeReleaseManifestWriter.CreateDotNetArtefactEntries(artifact, null, "2.3.4").ToArray());
            Assert.Contains("complete detached inventory and signature evidence pair", error.Message);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void CreateDotNetArtefactEntries_SignedArchiveIncludesCompleteEvidence()
    {
        string root = Directory.CreateTempSubdirectory().FullName;
        try
        {
            string archivePath = Path.Combine(root, "Example.zip");
            string inventoryPath = archivePath + PowerForgePortablePayloadInventory.DirectInventorySuffix;
            string signaturePath = archivePath + PowerForgePortablePayloadInventory.DirectSignatureSuffix;
            File.WriteAllText(archivePath, "archive");
            File.WriteAllText(inventoryPath, "inventory");
            File.WriteAllText(signaturePath, "signature");
            PowerForgeReleaseAssetEntry[] entries = PowerForgeReleaseManifestWriter.CreateDotNetArtefactEntries(
                new DotNetPublishArtefactResult
                {
                    Target = "Example",
                    ZipPath = archivePath,
                    Runtime = "win-x64",
                    Framework = "net10.0",
                    SignedFiles = 1,
                    EvidencePaths = [inventoryPath, signaturePath]
                }, null, "2.3.4").ToArray();

            Assert.Equal(3, entries.Length);
            Assert.Equal(archivePath, entries[0].Path);
            Assert.Equal(new[] { inventoryPath, signaturePath }, entries.Skip(1).Select(entry => entry.Path));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData("linux-x64", "officeimo-studio_0.1.42_amd64.deb")]
    [InlineData("osx-arm64", "OfficeIMO-Studio-0.1.42-osx-arm64.zip")]
    public void CreateDotNetArtefactEntries_NativeInstallerIsFinalReleaseAsset(string runtime, string fileName)
    {
        string root = Directory.CreateTempSubdirectory().FullName;
        try
        {
            string installerPath = Path.Combine(root, fileName);
            File.WriteAllText(installerPath, "native installer");

            var entry = Assert.Single(PowerForgeReleaseManifestWriter.CreateDotNetArtefactEntries(
                new DotNetPublishArtefactResult
                {
                    Category = DotNetPublishArtefactCategory.Installer,
                    Target = "Studio",
                    Runtime = runtime,
                    Framework = "net10.0",
                    OutputFiles = [installerPath]
                },
                new DotNetPublishPlan
                {
                    UseControlledSourceProvenance = true,
                    Targets = [new DotNetPublishTargetPlan { Name = "Studio", Version = "0.1.42" }]
                },
                sharedReleaseVersion: null));

            Assert.Equal(installerPath, entry.Path);
            Assert.Equal(PowerForgeReleaseAssetCategory.Installer, entry.Category);
            Assert.Equal("0.1.42", entry.Version);
            Assert.Equal(runtime, entry.Runtime);
            Assert.True(entry.IsFinalPackageOutput);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void FilterDotNetToolResult_InstallerOnlyRetainsNativePackageForRelease()
    {
        string root = Directory.CreateTempSubdirectory().FullName;
        try
        {
            string installerPath = Path.Combine(root, "officeimo-studio_0.1.42_amd64.deb");
            File.WriteAllText(installerPath, "native installer");
            var installer = new DotNetPublishArtefactResult
            {
                Category = DotNetPublishArtefactCategory.Installer,
                Target = "Studio",
                Runtime = "linux-x64",
                Framework = "net10.0",
                OutputFiles = [installerPath]
            };
            var result = new DotNetPublishResult
            {
                Artefacts =
                [
                    installer,
                    new DotNetPublishArtefactResult { Category = DotNetPublishArtefactCategory.Publish }
                ]
            };

            PowerForgeReleaseService.FilterDotNetToolResult(result,
                new HashSet<PowerForgeReleaseToolOutputKind> { PowerForgeReleaseToolOutputKind.Installer });

            Assert.Same(installer, Assert.Single(result.Artefacts));
            Assert.Equal(installerPath, Assert.Single(PowerForgeReleaseManifestWriter.CreateDotNetArtefactEntries(
                installer,
                new DotNetPublishPlan
                {
                    UseControlledSourceProvenance = true,
                    Targets = [new DotNetPublishTargetPlan { Name = "Studio", Version = "0.1.42" }]
                },
                sharedReleaseVersion: null)).Path);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void ResolveWingetInstallerAsset_RejectsAmbiguousNativeAndWindowsInstallers()
    {
        var package = new PowerForgeReleaseWingetPackage { PackageIdentifier = "EvotecIT.OfficeIMO.Studio" };
        var installer = new PowerForgeReleaseWingetInstaller
        {
            Category = PowerForgeReleaseAssetCategory.Installer,
            Target = "Studio"
        };
        PowerForgeReleaseAssetEntry[] assets =
        [
            new() { Category = PowerForgeReleaseAssetCategory.Installer, Target = "Studio", Runtime = "linux-x64", Path = "studio.deb" },
            new() { Category = PowerForgeReleaseAssetCategory.Installer, Target = "Studio", Runtime = "win-x64", Path = "studio.msi" }
        ];

        var error = Assert.Throws<InvalidOperationException>(() =>
            PowerForgeWingetReleaseOutputs.ResolveWingetInstallerAsset(installer, package, assets));
        Assert.Contains("matched multiple assets", error.Message, StringComparison.Ordinal);

        installer.Runtime = "win-x64";
        Assert.Same(assets[1], PowerForgeWingetReleaseOutputs.ResolveWingetInstallerAsset(installer, package, assets));
    }

    [Fact]
    public void CreateDotNetStorePackageEntries_UsesMatchingTargetVersion()
    {
        var root = Path.Combine(Path.GetTempPath(), "PowerForge.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var packagePath = Path.Combine(root, "Example.msixupload");
        try
        {
            File.WriteAllText(packagePath, "signed store package");
            var entry = Assert.Single(PowerForgeReleaseManifestWriter.CreateDotNetStorePackageEntries(
                new DotNetPublishStorePackageResult
                {
                    Target = "Example",
                    OutputFiles = [packagePath]
                },
                new DotNetPublishPlan
                {
                    UseControlledSourceProvenance = true,
                    Targets = [new DotNetPublishTargetPlan { Name = "Example", Version = "2.3.4" }]
                },
                sharedReleaseVersion: null));

            Assert.Equal("2.3.4", entry.Version);
            Assert.True(entry.IsFinalPackageOutput);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void CreateModuleAssetEntries_ValidBuiltModuleArchive_IsVerifiedFinalPackage()
    {
        var root = Path.Combine(Path.GetTempPath(), "PowerForge.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var archivePath = Path.Combine(root, "ExampleModule.v1.0.0.zip");
        try
        {
            using (var archive = ZipFile.Open(archivePath, ZipArchiveMode.Create))
            {
                archive.CreateEntry("ExampleModule/ExampleModule.psd1");
                archive.CreateEntry("ExampleModule/ExampleModule.psm1");
            }

            var entry = Assert.Single(PowerForgeReleaseManifestWriter.CreateModuleAssetEntries(
                archivePath,
                new PowerForgeModuleReleasePlanSummary { ModuleVersion = "1.2.3" },
                producedArtifactPaths: new[] { archivePath }));

            Assert.True(entry.IsFinalPackageOutput);
            Assert.Equal("1.2.3", entry.Version);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void CreateModuleAssetEntries_IncludesSigningEvidenceBoundToSiblingArchiveVersion()
    {
        var root = Path.Combine(Path.GetTempPath(), "PowerForge.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        string archivePath = Path.Combine(root, "ExampleModule.zip");
        string evidencePath = archivePath + ".signing.json";
        try
        {
            using (var archive = ZipFile.Open(archivePath, ZipArchiveMode.Create))
            {
                ZipArchiveEntry manifest = archive.CreateEntry("ExampleModule/ExampleModule.psd1");
                using (var writer = new StreamWriter(manifest.Open()))
                    writer.Write("@{ ModuleVersion = '1.2.3'; RootModule = 'ExampleModule.psm1' }");
                archive.CreateEntry("ExampleModule/ExampleModule.psm1");
            }
            File.WriteAllText(evidencePath, "{}");

            PowerForgeReleaseAssetEntry[] entries = PowerForgeReleaseManifestWriter.CreateModuleAssetEntries(
                root,
                new PowerForgeModuleReleasePlanSummary
                {
                    ModuleName = "ExampleModule",
                    ModuleVersion = "1.2.3",
                    ManifestPath = Path.Combine(root, "ExampleModule.psd1")
                }).ToArray();

            Assert.Contains(entries, entry => entry.Path == archivePath);
            Assert.Contains(entries, entry => entry.Path == evidencePath);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void CreateModuleAssetEntries_SourceRepositoryArchive_IsNotVerifiedFinalPackage()
    {
        var root = Path.Combine(Path.GetTempPath(), "PowerForge.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var archivePath = Path.Combine(root, "ExampleModule-source.zip");
        try
        {
            using (var archive = ZipFile.Open(archivePath, ZipArchiveMode.Create))
            {
                archive.CreateEntry("ExampleModule-main/ExampleModule-main.psd1");
                archive.CreateEntry("ExampleModule-main/ExampleModule-main.psm1");
                archive.CreateEntry("ExampleModule-main/.github/workflows/build.yml");
                archive.CreateEntry("ExampleModule-main/tests/Example.Tests.ps1");
            }

            var entry = Assert.Single(PowerForgeReleaseManifestWriter.CreateModuleAssetEntries(
                archivePath,
                producedArtifactPaths: new[] { archivePath }));

            Assert.False(entry.IsFinalPackageOutput);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void CreateModuleAssetEntries_ConfiguredArchiveWithoutProducerProof_IsNotFinalPackage()
    {
        var root = Path.Combine(Path.GetTempPath(), "PowerForge.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var archivePath = Path.Combine(root, "ExampleModule.v1.0.0.zip");
        try
        {
            using (var archive = ZipFile.Open(archivePath, ZipArchiveMode.Create))
            {
                archive.CreateEntry("ExampleModule/ExampleModule.psd1");
                archive.CreateEntry("ExampleModule/ExampleModule.psm1");
            }

            var entry = Assert.Single(PowerForgeReleaseManifestWriter.CreateModuleAssetEntries(archivePath));

            Assert.False(entry.IsFinalPackageOutput);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void CreateModuleAssetEntries_PackedModuleWithSiblingDependencies_IsVerifiedFinalPackage()
    {
        var root = Path.Combine(Path.GetTempPath(), "PowerForge.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var archivePath = Path.Combine(root, "ExampleModule.v1.0.0.zip");
        try
        {
            using (var archive = ZipFile.Open(archivePath, ZipArchiveMode.Create))
            {
                archive.CreateEntry("ExampleModule/ExampleModule.psd1");
                archive.CreateEntry("ExampleModule/ExampleModule.psm1");
                archive.CreateEntry("ExampleModule/Sources/Internal.cs");
                archive.CreateEntry("BundledDependency/BundledDependency.psd1");
                archive.CreateEntry("BundledDependency/BundledDependency.psm1");
            }

            var entry = Assert.Single(PowerForgeReleaseManifestWriter.CreateModuleAssetEntries(
                archivePath,
                new PowerForgeModuleReleasePlanSummary
                {
                    ManifestPath = Path.Combine(root, "ExampleModule.psd1")
                },
                new[] { archivePath }));

            Assert.True(entry.IsFinalPackageOutput);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void CreateModuleAssetEntries_ProducerBuiltModuleWithMsBuildAssets_IsVerifiedFinalPackage()
    {
        var root = Path.Combine(Path.GetTempPath(), "PowerForge.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var archivePath = Path.Combine(root, "ExampleModule.v1.0.0.zip");
        try
        {
            using (var archive = ZipFile.Open(archivePath, ZipArchiveMode.Create))
            {
                archive.CreateEntry("ExampleModule/ExampleModule.psd1");
                archive.CreateEntry("ExampleModule/ExampleModule.psm1");
                archive.CreateEntry("ExampleModule/build/ExampleModule.props");
                archive.CreateEntry("ExampleModule/build/ExampleModule.targets");
            }

            var entry = Assert.Single(PowerForgeReleaseManifestWriter.CreateModuleAssetEntries(
                archivePath,
                new PowerForgeModuleReleasePlanSummary
                {
                    ManifestPath = Path.Combine(root, "ExampleModule.psd1")
                },
                [archivePath]));

            Assert.True(entry.IsFinalPackageOutput);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void CreateModuleAssetEntries_PackedModuleUnderConfiguredRoot_IsVerifiedFinalPackage()
    {
        var root = Path.Combine(Path.GetTempPath(), "PowerForge.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var archivePath = Path.Combine(root, "ExampleModule.v1.0.0.zip");
        try
        {
            using (var archive = ZipFile.Open(archivePath, ZipArchiveMode.Create))
            {
                archive.CreateEntry("Modules/ExampleModule/ExampleModule.psd1");
                archive.CreateEntry("Modules/ExampleModule/ExampleModule.psm1");
            }

            var entry = Assert.Single(PowerForgeReleaseManifestWriter.CreateModuleAssetEntries(
                archivePath,
                new PowerForgeModuleReleasePlanSummary
                {
                    ModuleName = "ExampleModule",
                    ManifestPath = Path.Combine(root, "ExampleModule.psd1"),
                    PackedModuleRoots = ["Modules"]
                },
                new[] { archivePath }));

            Assert.True(entry.IsFinalPackageOutput);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void ResolvePackedModuleRoots_UsesEnabledPackedArtefactConfiguration()
    {
        var roots = PowerForgeReleaseService.ResolvePackedModuleRoots(
            new ModulePipelineConfigurationContext
            {
                ProjectRoot = Path.GetTempPath(),
                Spec = new ModulePipelineSpec
                {
                    Segments =
                    [
                        new ConfigurationArtefactSegment
                        {
                            ArtefactType = ArtefactType.Packed,
                            Configuration = new ArtefactConfiguration
                            {
                                Enabled = true,
                                RequiredModules = new ArtefactRequiredModulesConfiguration
                                {
                                    ModulesPath = "Payload/Modules"
                                }
                            }
                        }
                    ]
                }
            },
            "ExampleModule",
            "1.2.3",
            preRelease: null);

        Assert.Equal(new[] { "Payload/Modules" }, roots);
    }

    [Fact]
    public void ResolvePackedModuleRoots_UsesRequiredModulesPathWhenModulesPathIsOmitted()
    {
        var roots = PowerForgeReleaseService.ResolvePackedModuleRoots(
            new ModulePipelineConfigurationContext
            {
                ProjectRoot = Path.GetTempPath(),
                Spec = new ModulePipelineSpec
                {
                    Segments =
                    [
                        new ConfigurationArtefactSegment
                        {
                            ArtefactType = ArtefactType.Packed,
                            Configuration = new ArtefactConfiguration
                            {
                                Enabled = true,
                                RequiredModules = new ArtefactRequiredModulesConfiguration
                                {
                                    Path = "Payload/RequiredModules"
                                }
                            }
                        }
                    ]
                }
            },
            "ExampleModule",
            "1.2.3",
            preRelease: null);

        Assert.Equal(new[] { "Payload/RequiredModules" }, roots);
    }

    [Fact]
    public void ResolveProducedModuleArtifacts_OnlyReturnsNewOrChangedFiles()
    {
        var root = Path.Combine(Path.GetTempPath(), "PowerForge.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var unchanged = Path.Combine(root, "unchanged.zip");
        var changed = Path.Combine(root, "changed.zip");
        var deterministicallyRebuilt = Path.Combine(root, "deterministic.zip");
        var added = Path.Combine(root, "added.zip");
        try
        {
            File.WriteAllText(unchanged, "same");
            File.WriteAllText(changed, "before");
            File.WriteAllText(deterministicallyRebuilt, "same payload");
            var rebuiltWriteTime = File.GetLastWriteTimeUtc(deterministicallyRebuilt);
            var baseline = PowerForgeReleaseService.CaptureModuleArtifactBaseline(new[] { root });

            File.WriteAllText(changed, "after");
            File.WriteAllText(deterministicallyRebuilt, "same payload");
            File.SetLastWriteTimeUtc(deterministicallyRebuilt, rebuiltWriteTime.AddMinutes(1));
            File.WriteAllText(added, "new");
            var produced = PowerForgeReleaseService.ResolveProducedModuleArtifacts(new[] { root }, baseline);

            Assert.DoesNotContain(unchanged, produced, StringComparer.OrdinalIgnoreCase);
            Assert.Contains(changed, produced, StringComparer.OrdinalIgnoreCase);
            Assert.Contains(deterministicallyRebuilt, produced, StringComparer.OrdinalIgnoreCase);
            Assert.Contains(added, produced, StringComparer.OrdinalIgnoreCase);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
