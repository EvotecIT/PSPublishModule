using PowerForge;

namespace PowerForge.Tests;

public sealed class BuildConfigurationFactoryTests
{
    [Fact]
    public void Create_emits_build_signing_library_and_placeholder_segments()
    {
        var factory = new BuildConfigurationFactory();

        var segments = factory.Create(new BuildConfigurationRequest
        {
            EnableSpecified = true,
            Enable = true,
            MergeModuleOnBuildSpecified = true,
            MergeModuleOnBuild = true,
            SignModuleSpecified = true,
            SignModule = true,
            SyncNETProjectVersionSpecified = true,
            SyncNETProjectVersion = true,
            SignParallelism = 3,
            SignIncludeInternalsSpecified = true,
            SignIncludeInternals = true,
            CertificateThumbprintSpecified = true,
            CertificateThumbprint = "thumb",
            NETConfigurationSpecified = true,
            NETConfiguration = "Release",
            NETProjectPathSpecified = true,
            NETProjectPath = "src/Sample.csproj",
            NETAssemblyLoadContextSpecified = true,
            NETAssemblyLoadContext = true,
            NETAssemblyTypeAcceleratorModeSpecified = true,
            NETAssemblyTypeAcceleratorMode = AssemblyTypeAcceleratorExportMode.AllowList,
            NETAssemblyTypeAcceleratorsSpecified = true,
            NETAssemblyTypeAccelerators = new[] { "HtmlAgilityPack.HtmlEntity" },
            SkipBuiltinReplacementsSpecified = true,
            SkipBuiltinReplacements = true
        });

        Assert.Equal(4, segments.Count);

        var build = Assert.IsType<ConfigurationBuildSegment>(segments[0]);
        Assert.True(build.BuildModule.Enable);
        Assert.True(build.BuildModule.Merge);
        Assert.True(build.BuildModule.SignMerged);
        Assert.True(build.BuildModule.SyncNETProjectVersion);

        var options = Assert.IsType<ConfigurationOptionsSegment>(segments[1]);
        var signing = Assert.IsType<SigningOptionsConfiguration>(options.Options.Signing);
        Assert.Equal(3, signing.Parallelism);
        Assert.True(signing.IncludeInternals);
        Assert.Equal("thumb", signing.CertificateThumbprint);

        var libraries = Assert.IsType<ConfigurationBuildLibrariesSegment>(segments[2]);
        Assert.True(libraries.BuildLibraries.Enable);
        Assert.Equal("Release", libraries.BuildLibraries.Configuration);
        Assert.Equal(Normalize("src/Sample.csproj"), libraries.BuildLibraries.NETProjectPath);
        Assert.True(libraries.BuildLibraries.UseAssemblyLoadContext);
        Assert.Equal(AssemblyTypeAcceleratorExportMode.AllowList, libraries.BuildLibraries.AssemblyTypeAcceleratorMode);
        Assert.Equal(new[] { "HtmlAgilityPack.HtmlEntity" }, libraries.BuildLibraries.AssemblyTypeAccelerators);

        var placeholder = Assert.IsType<ConfigurationPlaceHolderOptionSegment>(segments[3]);
        Assert.True(placeholder.PlaceHolderOption.SkipBuiltinReplacements);
    }

    [Fact]
    public void Create_normalizes_net_project_path_separators()
    {
        var factory = new BuildConfigurationFactory();

        var segments = factory.Create(new BuildConfigurationRequest
        {
            NETProjectPathSpecified = true,
            NETProjectPath = "$PSScriptRoot\\..\\Sources\\Sample\\Sample.csproj"
        });

        var libraries = Assert.IsType<ConfigurationBuildLibrariesSegment>(Assert.Single(segments));
        Assert.Equal(Normalize("$PSScriptRoot/../Sources/Sample/Sample.csproj"), libraries.BuildLibraries.NETProjectPath);
    }

    [Fact]
    public void Create_emits_development_binary_options()
    {
        var factory = new BuildConfigurationFactory();

        var segments = factory.Create(new BuildConfigurationRequest
        {
            NETDevelopmentBinariesSpecified = true,
            NETDevelopmentBinaries = true,
            NETDevelopmentBinariesModeSpecified = true,
            NETDevelopmentBinariesMode = ModuleDevelopmentBinaryMode.Auto,
            NETDevelopmentBinariesPathSpecified = true,
            NETDevelopmentBinariesPath = "Sources\\Sample\\bin",
            NETDevelopmentBinariesEnvironmentVariableSpecified = true,
            NETDevelopmentBinariesEnvironmentVariable = "SAMPLE_DEV",
            NETDevelopmentConfigurationEnvironmentVariableSpecified = true,
            NETDevelopmentConfigurationEnvironmentVariable = "SAMPLE_CONFIG",
            NETDevelopmentSourceBootstrapperModeSpecified = true,
            NETDevelopmentSourceBootstrapperMode = ModuleDevelopmentSourceBootstrapperMode.ReplaceSingleFile
        });

        var libraries = Assert.IsType<ConfigurationBuildLibrariesSegment>(Assert.Single(segments));
        Assert.True(libraries.BuildLibraries.DevelopmentBinaries);
        Assert.Equal(ModuleDevelopmentBinaryMode.Auto, libraries.BuildLibraries.DevelopmentBinariesMode);
        Assert.Equal(Normalize("Sources/Sample/bin"), libraries.BuildLibraries.DevelopmentBinariesPath);
        Assert.Equal("SAMPLE_DEV", libraries.BuildLibraries.DevelopmentBinariesEnvironmentVariable);
        Assert.Equal("SAMPLE_CONFIG", libraries.BuildLibraries.DevelopmentConfigurationEnvironmentVariable);
        Assert.Equal(ModuleDevelopmentSourceBootstrapperMode.ReplaceSingleFile, libraries.BuildLibraries.DevelopmentSourceBootstrapperMode);
    }

    [Fact]
    [Trait("Category", "PowerShellCompilation")]
    public void Create_emits_generic_powershell_module_compilation_options()
    {
        var factory = new BuildConfigurationFactory();

        var segments = factory.Create(new BuildConfigurationRequest
        {
            CompilePowerShellSpecified = true,
            CompilePowerShell = true,
            PowerShellCompilationModeSpecified = true,
            PowerShellCompilationMode = PowerShellCompilationMode.Strict,
            PowerShellCompilationTargetFrameworkSpecified = true,
            PowerShellCompilationTargetFramework = "net10.0",
            PowerShellCompilationIncludeResourceSpecified = true,
            PowerShellCompilationIncludeResource = new[] { "assets/**" },
            PowerShellCompilationEmitIrSnapshotsSpecified = true,
            PowerShellCompilationEmitIrSnapshots = true,
            PowerShellCompilationExpectedPublicAbiSha256Specified = true,
            PowerShellCompilationExpectedPublicAbiSha256 = new string('a', 64),
            PowerShellCompilationAllowUnreviewedDependenciesSpecified = true,
            PowerShellCompilationAllowUnreviewedDependencies = true
        });

        var build = Assert.IsType<ConfigurationBuildSegment>(Assert.Single(segments));
        var compilation = Assert.IsType<PowerShellModuleCompilationConfiguration>(build.BuildModule.PowerShellCompilation);
        Assert.True(compilation.Enabled);
        Assert.Equal(PowerShellCompilationMode.Strict, compilation.Mode);
        Assert.Equal("net10.0", compilation.TargetFramework);
        Assert.Equal(new[] { "assets/**" }, compilation.IncludeResource);
        Assert.True(compilation.AllowUnreviewedDependencies);
        Assert.True(compilation.UseBuildCache);
        Assert.True(compilation.EmitIrSnapshots);
        Assert.Equal(new string('a', 64), compilation.ExpectedPublicAbiSha256);
    }

    [Fact]
    [Trait("Category", "PowerShellCompilation")]
    public void Create_rejects_executable_mode_for_build_module_compilation()
    {
        var factory = new BuildConfigurationFactory();

        var error = Assert.Throws<ArgumentException>(() => factory.Create(new BuildConfigurationRequest
        {
            CompilePowerShellSpecified = true,
            CompilePowerShell = true,
            PowerShellCompilationModeSpecified = true,
            PowerShellCompilationMode = PowerShellCompilationMode.Package
        }));

        Assert.Contains("Build-PowerShellArtifact", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Category", "PowerShellCompilation")]
    public void Create_rejects_compilation_options_without_explicit_opt_in()
    {
        var request = new BuildConfigurationRequest
        {
            PowerShellCompilationModeSpecified = true,
            PowerShellCompilationMode = PowerShellCompilationMode.Hybrid
        };

        var error = Assert.Throws<ArgumentException>(() => new BuildConfigurationFactory().Create(request));

        Assert.Contains("explicit CompilePowerShell", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Create_reads_missing_module_secret_from_file()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".txt");
        File.WriteAllText(path, "secret-value");
        try
        {
            var factory = new BuildConfigurationFactory();

            var segments = factory.Create(new BuildConfigurationRequest
            {
                InstallMissingModulesCredentialUserNameSpecified = true,
                InstallMissingModulesCredentialUserName = "user",
                InstallMissingModulesCredentialSecretFilePathSpecified = true,
                InstallMissingModulesCredentialSecretFilePath = path
            });

            var build = Assert.IsType<ConfigurationBuildSegment>(Assert.Single(segments));
            var credential = Assert.IsType<RepositoryCredential>(build.BuildModule.InstallMissingModulesCredential);
            Assert.Equal("user", credential.UserName);
            Assert.Equal("secret-value", credential.Secret);
        }
        finally
        {
            if (File.Exists(path))
                File.Delete(path);
        }
    }

    [Fact]
    public void Create_throws_when_missing_module_secret_has_no_username()
    {
        var factory = new BuildConfigurationFactory();

        var ex = Assert.Throws<ArgumentException>(() => factory.Create(new BuildConfigurationRequest
        {
            InstallMissingModulesCredentialSecretSpecified = true,
            InstallMissingModulesCredentialSecret = "secret-value"
        }));

        Assert.Contains("InstallMissingModulesCredentialUserName", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Create_throws_when_pfx_path_has_no_password()
    {
        var factory = new BuildConfigurationFactory();

        var ex = Assert.Throws<ArgumentException>(() => factory.Create(new BuildConfigurationRequest
        {
            CertificatePFXPathSpecified = true,
            CertificatePFXPath = "code-signing.pfx"
        }));

        Assert.Contains("CertificatePFXPassword", ex.Message, StringComparison.Ordinal);
    }

    private static string Normalize(string value)
    {
        return OperatingSystem.IsWindows()
            ? value.Replace('/', '\\')
            : value.Replace('\\', '/');
    }
}
