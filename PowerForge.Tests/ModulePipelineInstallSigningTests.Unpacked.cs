namespace PowerForge.Tests;

public sealed partial class ModulePipelineInstallSigningTests
{
    [Fact]
    public void SeparateDependencyPolicyRetainsExplicitSigningCertificate()
    {
        var root = Directory.CreateTempSubdirectory("pf-signing-plan-");
        try
        {
            WriteMinimalModule(root.FullName, "DemoModule", "1.0.0");
            var spec = CreateSpec(root.FullName, "DemoModule");
            spec.Install.Enabled = false;
            spec.Segments = spec.Segments.Append(new ConfigurationOptionsSegment
            {
                Options = new ConfigurationOptions { Signing = new SigningOptionsConfiguration { DependencyPolicy = "RequireSigned" } }
            }).Append(new ConfigurationOptionsSegment
            {
                Options = new ConfigurationOptions { Signing = new SigningOptionsConfiguration { TimestampFallbackUrl = "https://backup.test" } }
            }).Append(new ConfigurationOptionsSegment
            {
                Options = new ConfigurationOptions { Signing = new SigningOptionsConfiguration { Parallelism = 2 } }
            }).ToArray();
            var plan = new ModulePipelineRunner(new NullLogger()).Plan(spec);
            Assert.Equal("AABBCC", plan.Signing!.CertificateThumbprint);
            Assert.Equal("RequireSigned", plan.Signing.DependencyPolicy);
            Assert.Equal(2, plan.Signing.Parallelism);
            Assert.Equal("https://backup.test/", plan.Signing.TimestampFallbackUrl);
        }
        finally { root.Delete(true); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SignedUnpackedArtefact_FinalizesDeclaredModuleDestination(bool externalModuleDirectory)
    {
        string root = Path.Combine(Path.GetTempPath(), "PowerForge.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            string source = Path.Combine(root, "source");
            Directory.CreateDirectory(source);
            WriteMinimalModule(source, "DemoModule", "1.0.0");
            File.WriteAllText(Path.Combine(source, "PowerForge.ReleaseProvenance.psd1"), "stale provenance");
            File.WriteAllText(Path.Combine(source, "PowerForge.ReleaseProvenance.json"), "stale provenance");
            string output = Path.Combine(root, "output");
            Directory.CreateDirectory(output);
            string retained = Path.Combine(output, "Caller.ps1");
            File.WriteAllText(retained, "caller owned");
            string modules = externalModuleDirectory ? Path.Combine(root, "external") : output;
            var spec = CreateSpec(source, "DemoModule", Path.Combine(root, "install"));
            spec.Install.Enabled = false;
            spec.Segments = spec.Segments.Concat(new IConfigurationSegment[]
            {
                new ConfigurationInformationSegment
                {
                    Configuration = new InformationConfiguration { IncludeRoot = ["*.psd1", "*.psm1", "*.json"] }
                },
                new ConfigurationArtefactSegment
                {
                    ArtefactType = ArtefactType.Unpacked,
                    Configuration = new ArtefactConfiguration
                    {
                        Enabled = true, Path = output, DoNotClear = true,
                        RequiredModules = new ArtefactRequiredModulesConfiguration { ModulesPath = modules }
                    }
                }
            }).ToArray();
            var hosted = new RecordingHostedOperations { HonorSigningPatterns = true, MarkSignedFiles = true, RequireExistingSigningFiles = true };
            var runner = new ModulePipelineRunner(new NullLogger(), powerShellRunner: null,
                moduleDependencyMetadataProvider: null, hostedOperations: hosted);
            var result = runner.Run(spec, runner.Plan(spec));

            Assert.Equal(output, Assert.Single(result.ArtefactResults).OutputPath);
            string module = Path.Combine(modules, "DemoModule", "DemoModule.psm1");
            Assert.Contains(module, hosted.SignedFilePaths);
            Assert.Contains("# synthetic delivery signature", File.ReadAllText(module), StringComparison.Ordinal);
            Assert.DoesNotContain(retained, hosted.SignedFilePaths);
            Assert.Equal("caller owned", File.ReadAllText(retained));
            foreach (string extension in new[] { "psd1", "json" })
            {
                string removedProvenance = Path.Combine(modules, "DemoModule", "PowerForge.ReleaseProvenance." + extension);
                Assert.False(File.Exists(removedProvenance));
                Assert.DoesNotContain(removedProvenance, hosted.SigningCalls.SelectMany(call => call.FilePaths));
            }
        }
        finally { Directory.Delete(root, recursive: true); }
    }
}
