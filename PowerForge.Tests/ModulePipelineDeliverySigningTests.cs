using System;
using System.IO;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Xunit;

namespace PowerForge.Tests;

public sealed class ModulePipelineDeliverySigningTests
{
    [Fact]
    public void Plan_DeliverySign_EnablesSigningAndIncludesInternals()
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
                    KeepStaging = true
                },
                Install = new ModulePipelineInstallOptions { Enabled = false },
                Segments = new IConfigurationSegment[]
                {
                    new ConfigurationOptionsSegment
                    {
                        Options = new ConfigurationOptions
                        {
                            Delivery = new DeliveryOptionsConfiguration
                            {
                                Enable = true,
                                Sign = true,
                                InternalsPath = "Assets"
                            },
                            Signing = new SigningOptionsConfiguration
                            {
                                CertificateThumbprint = "ABC123",
                                IncludeInternals = false,
                                ExcludePaths = new[] { "Assets", "Modules" }
                            }
                        }
                    }
                }
            };

            var plan = new ModulePipelineRunner(new NullLogger()).Plan(spec);

            Assert.True(plan.SignModule);
            Assert.NotNull(plan.Signing);
            Assert.True(plan.Signing!.IncludeInternals);
            Assert.Equal("ABC123", plan.Signing.CertificateThumbprint);
            Assert.DoesNotContain("Assets", plan.Signing.ExcludePaths!);
            Assert.Contains("Modules", plan.Signing.ExcludePaths!);
        }
        finally
        {
            try { root.Delete(recursive: true); } catch { /* best effort */ }
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Run_WhenSigningHasNoCertificate_FailsBeforeStaging(bool deliverySigning)
    {
        var root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "PowerForge.Tests", Guid.NewGuid().ToString("N")));
        try
        {
            const string moduleName = "TestModule";
            var spec = CreateSigningSpec(
                root.FullName, moduleName, new SigningOptionsConfiguration(),
                moduleSigning: !deliverySigning, deliverySigning: deliverySigning);

            var runner = new ModulePipelineRunner(new NullLogger());
            var plan = runner.Plan(spec);

            var ex = Assert.Throws<InvalidOperationException>(() =>
                deliverySigning ? runner.Run(spec, plan) : runner.Run(spec));
            Assert.Contains(deliverySigning ? "Delivery.Sign is enabled" : "module signing is enabled", ex.Message);
            Assert.Contains("no signing certificate was configured", ex.Message, StringComparison.OrdinalIgnoreCase);
            Assert.False(Directory.Exists(spec.Build.StagingPath));
        }
        finally
        {
            try { root.Delete(recursive: true); } catch { /* best effort */ }
        }
    }

    [Fact]
    public void Run_WhenConfiguredPfxHasExpired_FailsBeforeStaging()
    {
        if (OperatingSystem.IsMacOS()) return; // Ephemeral PFX imports require a keychain on macOS.

        var root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "PowerForge.Tests", Guid.NewGuid().ToString("N")));
        try
        {
            using var key = RSA.Create(2048);
            var request = new CertificateRequest("CN=Signing preflight fixture", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new("1.3.6.1.5.5.7.3.3") }, false));
            using var cert = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-2), DateTimeOffset.UtcNow.AddDays(-1));
            var pfxPath = Path.Combine(root.FullName, "fixture.pfx");
            File.WriteAllBytes(pfxPath, cert.Export(X509ContentType.Pfx));
            var spec = CreateSigningSpec(root.FullName, "TestModule",
                new SigningOptionsConfiguration { CertificatePFXPath = pfxPath },
                moduleSigning: true, deliverySigning: false);
            var runner = new ModulePipelineRunner(new NullLogger());

            var plan = runner.Plan(spec);
            Assert.True(plan.SignModule);
            var error = Assert.Throws<InvalidOperationException>(() => runner.Run(spec, plan));

            Assert.Contains("expired", error.Message, StringComparison.OrdinalIgnoreCase);
            Assert.False(Directory.Exists(spec.Build.StagingPath));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public void Preflight_ModuleSigning_AcceptsPfxWithTheSigningHostsImportRules()
    {
        if (OperatingSystem.IsMacOS()) return; // Ephemeral PFX imports require a keychain on macOS.

        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=Signing preflight fixture", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new("1.3.6.1.5.5.7.3.3") }, false));
        using var cert = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        var collection = new X509Certificate2Collection(cert);
        var pbe = new PbeParameters(PbeEncryptionAlgorithm.Aes256Cbc, HashAlgorithmName.SHA256, 310_000);
        const string password = "fixture-password";
        var signing = new SigningOptionsConfiguration
        {
            CertificatePFXBase64 = Convert.ToBase64String(collection.ExportPkcs12(pbe, password)),
            CertificatePFXPassword = password,
            AllowedCertificateThumbprints = [cert.Thumbprint]
        };

        new PowerShellModulePipelineHostedOperations(new NullLogger()).ValidateSigningCertificate(signing);
    }

    [Fact]
    public void Sign_WhenExclusionsRemoveAllMatches_ReportsTheEffectiveFilters()
    {
        if (OperatingSystem.IsMacOS()) return; // Ephemeral PFX imports require a keychain on macOS.

        var root = Directory.CreateTempSubdirectory("powerforge-signing-filters-");
        try
        {
            using var key = RSA.Create(2048);
            var request = new CertificateRequest("CN=Signing filters fixture", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            using var cert = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
            const string password = "fixture-password";
            var signing = new SigningOptionsConfiguration
            {
                CertificatePFXBase64 = Convert.ToBase64String(cert.Export(X509ContentType.Pfx, password)),
                CertificatePFXPassword = password
            };
            string path = Path.Combine(Directory.CreateDirectory(Path.Combine(root.FullName, "Files")).FullName, "Test.ps1");
            File.WriteAllText(path, "# fixture");

            var hosted = new PowerShellModulePipelineHostedOperations(new NullLogger());
            var error = Assert.Throws<ModuleSigningException>(() => hosted.SignModuleOutput(
                "TestModule", root.FullName, [path], ["*.ps1"], ["Files"], signing));

            Assert.Contains("Considered 1 packaged file(s)", error.Message);
            Assert.Contains("Include patterns [*.ps1] matched 1 file(s)", error.Message);
            Assert.Contains("Exclude paths [Files] left 0", error.Message);
            Assert.Contains("Signing.ExcludePaths", error.Message);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public void Run_WhenSigningIsDisabled_BuildsWithoutLoadingTheConfiguredPfx()
    {
        var root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "PowerForge.Tests", Guid.NewGuid().ToString("N")));
        try
        {
            var spec = CreateSigningSpec(root.FullName, "TestModule",
                new SigningOptionsConfiguration { CertificatePFXPath = Path.Combine(root.FullName, "does-not-exist.pfx") },
                moduleSigning: false, deliverySigning: false);

            var result = new ModulePipelineRunner(new NullLogger()).Run(spec);

            Assert.True(File.Exists(result.BuildResult.ManifestPath));
            Assert.Null(result.SigningResult);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    private static ModulePipelineSpec CreateSigningSpec(
        string root, string moduleName, SigningOptionsConfiguration signing, bool moduleSigning, bool deliverySigning)
    {
        var source = Path.Combine(root, "source");
        WriteMinimalModule(source, moduleName, "1.0.0");
        var internals = Directory.CreateDirectory(Path.Combine(source, "Internals"));
        File.WriteAllText(Path.Combine(internals.FullName, "helper.ps1"), "function Get-Helper { 'ok' }");

        return new ModulePipelineSpec
        {
            Build = new ModuleBuildSpec
            {
                Name = moduleName,
                SourcePath = source,
                StagingPath = Path.Combine(root, "staging"),
                Version = "1.0.0",
                KeepStaging = true
            },
            Install = new ModulePipelineInstallOptions { Enabled = false },
            Segments =
            [
                new ConfigurationBuildSegment { BuildModule = new BuildModuleConfiguration { SignMerged = moduleSigning } },
                new ConfigurationOptionsSegment
                {
                    Options = new ConfigurationOptions
                    {
                        Delivery = new DeliveryOptionsConfiguration { Enable = true, Sign = deliverySigning, InternalsPath = "Internals" },
                        Signing = signing
                    }
                }
            ]
        };
    }

    private static void WriteMinimalModule(string root, string moduleName, string version)
    {
        Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root, $"{moduleName}.psd1"), $"@{{ ModuleVersion = '{version}'; RootModule = '{moduleName}.psm1'; FunctionsToExport = @(); CmdletsToExport = @(); AliasesToExport = @() }}");
        File.WriteAllText(Path.Combine(root, $"{moduleName}.psm1"), string.Empty);
    }
}
