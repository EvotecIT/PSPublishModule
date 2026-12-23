using System.Collections;
using System.Management.Automation;
using System.Reflection;
using System.Text.Json;

namespace PowerForge.Tests;

public sealed class PowerForgeProjectCmdletTests
{
    private static void AssertRecoveryOverrides(ProjectBuildConfiguration project)
    {
        Assert.Equal("https://backup.test", project.TimestampFallbackUrl);
        Assert.Equal(@"D:\retry", project.SigningCheckpointDirectory);
        Assert.Equal(1, project.SignParallelism);
        Assert.Equal(5, project.VersionLookupParallelism);
        Assert.Equal(6, project.PackageValidationParallelism);
        Assert.Equal(6, project.ToolPublishParallelism);
        Assert.True(project.GraphRestore);
        Assert.Equal(3, project.PublishParallelism);
    }

    [Fact]
    public void ModuleSigningFallbackBindsToSigningOptions()
    {
        using var ps = CreatePowerShellWithModuleImported();
        ps.AddCommand("New-ConfigurationBuild").AddParameter("SignTimestampFallbackUrl", "https://backup.test");
        var options = ps.Invoke().Select(r => r.BaseObject).OfType<ConfigurationOptionsSegment>().Single();
        Assert.Equal("https://backup.test", options.Options.Signing!.TimestampFallbackUrl);
    }

    [Theory]
    [InlineData("NETSharedAssemblies", "NETPreloadSharedAssemblies")]
    [InlineData("SharedAssemblies", "PreloadSharedAssemblies")]
    public void NewConfigurationBuild_SharedAssemblyParameters_EmitDeclarativePolicy(string sharedParameter, string preloadParameter)
    {
        using var ps = CreatePowerShellWithModuleImported();
        ps.AddCommand("New-ConfigurationBuild")
            .AddParameter(sharedParameter, new[] { "Common.Runtime", "Common.Display" })
            .AddParameter(preloadParameter, new[] { "Common.Runtime" });

        var results = ps.Invoke();
        Assert.False(ps.HadErrors);
        var libraries = results.Select(result => result.BaseObject).OfType<ConfigurationBuildLibrariesSegment>().Single().BuildLibraries;
        Assert.Equal(new[] { "Common.Runtime", "Common.Display" }, libraries.SharedAssemblies);
        Assert.Equal(new[] { "Common.Runtime" }, libraries.PreloadSharedAssemblies);
    }

    [Fact]
    public void NewConfigurationModule_DefaultsToInstalledSource_AndSupportsExplicitPSGallery()
    {
        using var defaultPs = CreatePowerShellWithModuleImported();
        defaultPs.AddCommand("New-ConfigurationModule")
            .AddParameter("Type", ModuleDependencyKind.RequiredModule)
            .AddParameter("Name", new[] { "PSSharedGoods" })
            .AddParameter("MinimumVersion", "1.0.5");
        var defaultSegment = Assert.IsType<ConfigurationModuleSegment>(Assert.Single(defaultPs.Invoke()).BaseObject);
        Assert.False(defaultPs.HadErrors);
        Assert.Equal(ModuleDependencyVersionSource.Installed, defaultSegment.Configuration.VersionSource);

        using var galleryPs = CreatePowerShellWithModuleImported();
        galleryPs.AddCommand("New-ConfigurationModule")
            .AddParameter("Type", ModuleDependencyKind.RequiredModule)
            .AddParameter("Name", new[] { "PSSharedGoods" })
            .AddParameter("MinimumVersion", "1.0.5")
            .AddParameter("VersionSource", ModuleDependencyVersionSource.PSGallery);
        var gallerySegment = Assert.IsType<ConfigurationModuleSegment>(Assert.Single(galleryPs.Invoke()).BaseObject);
        Assert.False(galleryPs.HadErrors);
        Assert.Equal(ModuleDependencyVersionSource.PSGallery, gallerySegment.Configuration.VersionSource);
    }

    [Fact]
    public void InvokePowerForgeRelease_Configuration_DoesNotRestrictAppleBuildConfigurations()
    {
        var property = typeof(PSPublishModule.InvokePowerForgeReleaseCommand)
            .GetProperty(nameof(PSPublishModule.InvokePowerForgeReleaseCommand.Configuration));

        Assert.NotNull(property);
        Assert.DoesNotContain(
            property!.GetCustomAttributes(inherit: true),
            attribute => attribute.GetType().FullName == "System.Management.Automation.ValidateSetAttribute");
    }

    [Fact]
    public void ExportConfigurationProject_ExistingFileWithoutForce_ReturnsResourceExistsError()
    {
        var tempRoot = CreateTempDirectory();
        try
        {
            var outputPath = Path.Combine(tempRoot, "project.release.json");
            File.WriteAllText(outputPath, "{}");

            var project = new ConfigurationProject
            {
                Name = "Demo",
                Targets = new[]
                {
                    new ConfigurationProjectTarget
                    {
                        Name = "Cli",
                        ProjectPath = "src/Cli/Cli.csproj",
                        Framework = "net10.0"
                    }
                }
            };

            using var ps = CreatePowerShellWithModuleImported();
            ps.AddCommand("Export-ConfigurationProject")
                .AddParameter("Project", project)
                .AddParameter("OutputPath", outputPath);

            var ex = Assert.Throws<CmdletInvocationException>(() => ps.Invoke());
            Assert.IsType<IOException>(ex.InnerException);
            Assert.Contains("Use -Force to overwrite.", ex.Message, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public void ExportConfigurationProject_Force_OverwritesExistingFile()
    {
        var tempRoot = CreateTempDirectory();
        try
        {
            var outputPath = Path.Combine(tempRoot, "project.release.json");
            File.WriteAllText(outputPath, "{}");

            var project = new ConfigurationProject
            {
                Name = "Demo",
                Targets = new[]
                {
                    new ConfigurationProjectTarget
                    {
                        Name = "Cli",
                        ProjectPath = "src/Cli/Cli.csproj",
                        Framework = "net10.0"
                    }
                }
            };

            using var ps = CreatePowerShellWithModuleImported();
            ps.AddCommand("Export-ConfigurationProject")
                .AddParameter("Project", project)
                .AddParameter("OutputPath", outputPath)
                .AddParameter("Force");

            var results = ps.Invoke();

            Assert.False(ps.HadErrors);
            Assert.Single(results);
            Assert.Equal(Path.GetFullPath(outputPath), Assert.IsType<string>(results[0].BaseObject));
            Assert.Contains("\"Name\": \"Demo\"", File.ReadAllText(outputPath), StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public void NewConfigurationProjectBuild_EmitsSegment()
    {
        using var ps = CreatePowerShellWithModuleImported();
        ps.AddCommand("New-ConfigurationProjectBuild")
            .AddParameter("Name", "Libraries")
            .AddParameter("BuildBeforeModule")
            .AddParameter("UseAsReleaseVersionSource")
            .AddParameter("ProvideLocalNuGetFeed")
            .AddParameter("Build")
            .AddParameter("IncludeSymbols")
            .AddParameter("TimestampFallbackUrl", "https://backup.test")
            .AddParameter("SignParallelism", 1)
            .AddParameter("VersionLookupParallelism", 5)
            .AddParameter("PackageValidationParallelism", 6)
            .AddParameter("ToolPublishParallelism", 6)
            .AddParameter("GraphRestore", true)
            .AddParameter("PublishParallelism", 3)
            .AddParameter("SigningCheckpointDirectory", @"D:\retry")
            .AddParameter("OverwriteSignedAssemblies")
            .AddParameter("OverwriteSignedPackages")
            .AddParameter("PublishNuget", false)
            .AddParameter("PublishGitHub", false)
            .AddParameter("CreateReleaseZip", false)
            .AddParameter("Options", new Hashtable { ["StagingPath"] = ".\\Artifacts\\ProjectBuild" });

        var results = ps.Invoke();

        Assert.False(ps.HadErrors);
        var segment = Assert.IsType<ConfigurationProjectBuildSegment>(Assert.Single(results).BaseObject);
        Assert.Equal("Libraries", segment.Configuration.Name);
        var project = JsonSerializer.Deserialize<ProjectBuildConfiguration>("""
            {"SignParallelism": 4, "TimestampFallbackUrl": "https://initial.test", "SigningCheckpointDirectory":"D:\\original"}
            """)!;
        Assert.Equal(4, project.SignParallelism);
        Assert.Equal("https://initial.test", project.TimestampFallbackUrl);
        Assert.Equal(@"D:\original", project.SigningCheckpointDirectory);
        AssertRecoveryOverrides(ProjectBuildConfigurationAdapter.ApplyReference(project, segment.Configuration));
        Assert.Equal(Path.Combine("Build", "project.build.json"), segment.Configuration.ConfigPath);
        Assert.True(segment.Configuration.BuildBeforeModule);
        Assert.True(segment.Configuration.UseAsReleaseVersionSource);
        Assert.True(segment.Configuration.ProvideLocalNuGetFeed);
        Assert.True(segment.Configuration.Enabled);
        Assert.True(segment.Configuration.Build);
        Assert.True(segment.Configuration.IncludeSymbols);
        Assert.True(segment.Configuration.OverwriteSignedAssemblies);
        Assert.True(segment.Configuration.OverwriteSignedPackages);
        Assert.False(segment.Configuration.PublishNuget);
        Assert.False(segment.Configuration.PublishGitHub);
        Assert.False(segment.Configuration.CreateReleaseZip);
        Assert.Equal(".\\Artifacts\\ProjectBuild", segment.Configuration.Options?["StagingPath"]);
    }

    [Fact]
    public void NewConfigurationPackageBuild_EmitsInlineSegment()
    {
        using var ps = CreatePowerShellWithModuleImported();
        ps.AddCommand("New-ConfigurationPackageBuild")
            .AddParameter("RootPath", ".\\Sources")
            .AddParameter("ExpectedVersionMap", new Hashtable { ["HtmlTinkerX"] = "2.0.X" })
            .AddParameter("VersionTracks", new Hashtable
            {
                ["Core"] = new Hashtable
                {
                    ["ExpectedVersion"] = "2.0.X",
                    ["Projects"] = new[] { "HtmlTinkerX" },
                    ["IncludePrerelease"] = true
                }
            })
            .AddParameter("VersionBindings", new[]
            {
                new ProjectVersionBinding
                {
                    Path = "tool.json",
                    Project = "HtmlTinkerX",
                    Pattern = @"(?<=HtmlTinkerX@)\d+\.\d+\.\d+"
                }
            })
            .AddParameter("AlignPackageVersions")
            .AddParameter("BuildBeforeModule")
            .AddParameter("IncludeSymbols")
            .AddParameter("TimestampFallbackUrl", "https://backup.test")
            .AddParameter("SignParallelism", 1)
            .AddParameter("VersionLookupParallelism", 5)
            .AddParameter("PackageValidationParallelism", 6)
            .AddParameter("ToolPublishParallelism", 6)
            .AddParameter("GraphRestore", true)
            .AddParameter("PublishParallelism", 3)
            .AddParameter("SigningCheckpointDirectory", @"D:\retry")
            .AddParameter("OverwriteSignedAssemblies")
            .AddParameter("OverwriteSignedPackages")
            .AddParameter("PublishNuget", false)
            .AddParameter("UseGitHubPackages")
            .AddParameter("GitHubPackagesOwner", "EvotecIT")
            .AddParameter("GitHubIncludeProjectNameInTag", false);

        var results = ps.Invoke();

        Assert.False(ps.HadErrors);
        var segment = Assert.IsType<ConfigurationPackageBuildSegment>(Assert.Single(results).BaseObject);
        AssertRecoveryOverrides(ProjectBuildConfigurationAdapter.FromPackageBuild(segment.Configuration));
        Assert.Equal(".\\Sources", segment.Configuration.RootPath);
        Assert.Equal("2.0.X", segment.Configuration.ExpectedVersionMap?["HtmlTinkerX"]);
        Assert.True(segment.Configuration.AlignPackageVersions);
        Assert.True(segment.Configuration.BuildBeforeModule);
        Assert.True(segment.Configuration.IncludeSymbols);
        Assert.True(segment.Configuration.OverwriteSignedAssemblies);
        Assert.True(segment.Configuration.OverwriteSignedPackages);
        Assert.False(segment.Configuration.PublishNuget);
        Assert.True(segment.Configuration.UseGitHubPackages);
        Assert.Equal("EvotecIT", segment.Configuration.GitHubPackagesOwner);
        Assert.False(segment.Configuration.GitHubIncludeProjectNameInTag);
        var binding = Assert.Single(segment.Configuration.VersionBindings!);
        Assert.Equal("tool.json", binding.Path);
        Assert.NotNull(segment.Configuration.VersionTracks);
        var track = segment.Configuration.VersionTracks!["Core"];
        Assert.Equal("2.0.X", track.ExpectedVersion);
        Assert.Equal(new[] { "HtmlTinkerX" }, track.Projects);
        Assert.True(track.IncludePrerelease);
    }

    [Fact]
    public void NewConfigurationPackageBuild_MirrorsProjectBuildJsonOptions()
    {
        var schemaPath = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "..",
            "..",
            "..",
            "..",
            "Schemas",
            "project.build.schema.json"));

        using var schema = JsonDocument.Parse(File.ReadAllText(schemaPath));
        var schemaProperties = schema.RootElement
            .GetProperty("properties")
            .EnumerateObject()
            .Select(property => property.Name)
            .Where(static name => name != "$schema")
            .OrderBy(static name => name, StringComparer.Ordinal)
            .ToArray();

        var projectBuildProperties = WritablePropertyNames(typeof(ProjectBuildConfiguration));
        var packageBuildProperties = WritablePropertyNames(typeof(PackageBuildConfiguration));
        var cmdletProperties = WritablePropertyNames(typeof(PSPublishModule.NewConfigurationPackageBuildCommand));

        Assert.Equal(schemaProperties, projectBuildProperties);
        // Draft NuGet staging is standalone and is rejected in deferred module lanes.
        // Version commits and changelog promotion belong to the outer release host.
        Assert.Contains(nameof(ProjectBuildConfiguration.Changelog), WritablePropertyNames(typeof(PSPublishModule.NewConfigurationReleaseCommand)));
        Assert.DoesNotContain(nameof(ProjectBuildConfiguration.Changelog), packageBuildProperties);
        Assert.Empty(projectBuildProperties
            .Except(new[] { nameof(ProjectBuildConfiguration.StageNuget), nameof(ProjectBuildConfiguration.CommitVersionChanges), nameof(ProjectBuildConfiguration.Changelog) }, StringComparer.Ordinal)
            .Except(packageBuildProperties, StringComparer.Ordinal));
        Assert.Empty(packageBuildProperties.Except(cmdletProperties, StringComparer.Ordinal));
    }

    [Fact]
    public void NewConfigurationRelease_EmitsSegment()
    {
        using var ps = CreatePowerShellWithModuleImported();
        ps.AddCommand("New-ConfigurationRelease")
            .AddParameter("VersionSource", ReleaseVersionSource.PackageBuild)
            .AddParameter("PrimaryProject", "HtmlTinkerX")
            .AddParameter("PrepareOnly")
            .AddParameter("VerificationTimeoutSeconds", 7200)
            .AddParameter("BuildOrder", new[] { "PackageBuild", "Module" })
            .AddParameter("PublishOrder", new[] { "NuGet", "PowerShellGallery", "GitHub" });

        var results = ps.Invoke();

        Assert.False(ps.HadErrors);
        var segment = Assert.IsType<ConfigurationReleaseSegment>(Assert.Single(results).BaseObject);
        Assert.Equal(Path.Combine("Artefacts", "UploadReady"), segment.Configuration.StageRoot);
        Assert.Equal(ReleaseVersionSource.PackageBuild, segment.Configuration.VersionSource);
        Assert.Equal("HtmlTinkerX", segment.Configuration.PrimaryProject);
        Assert.True(segment.Configuration.SynchronizeModuleVersion);
        Assert.False(segment.Configuration.ResumeIncompleteRelease);
        Assert.True(segment.Configuration.PrepareOnly);
        Assert.Equal(7200, segment.Configuration.VerificationTimeoutSeconds);
        Assert.False(segment.Configuration.ReusePreparedPackages);
        Assert.Equal(new[] { "PackageBuild", "Module" }, segment.Configuration.BuildOrder);
        Assert.Equal(new[] { "NuGet", "PowerShellGallery", "GitHub" }, segment.Configuration.PublishOrder);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void NewConfigurationRelease_OptsIntoPreparedPackagesOnlyWhenRequested(bool reusePackages)
    {
        using var ps = CreatePowerShellWithModuleImported();
        ps.AddCommand("New-ConfigurationRelease")
            .AddParameter("VersionSource", ReleaseVersionSource.PackageBuild)
            .AddParameter("PrimaryProject", "HtmlTinkerX")
            .AddParameter("ResumeIncompleteRelease");
        if (reusePackages)
            ps.AddParameter("ReusePreparedPackages");

        var results = ps.Invoke();

        Assert.False(ps.HadErrors);
        var segment = Assert.IsType<ConfigurationReleaseSegment>(Assert.Single(results).BaseObject);
        Assert.True(segment.Configuration.ResumeIncompleteRelease);
        Assert.Equal(reusePackages, segment.Configuration.ReusePreparedPackages);
    }

    [Fact]
    public void NewConfigurationReleaseProtection_EmitsOnlyRequestedOptInProtections()
    {
        using var ps = CreatePowerShellWithModuleImported();
        ps.AddCommand("New-ConfigurationReleaseProtection")
            .AddParameter("RequireSourceUnchanged");

        var results = ps.Invoke();

        Assert.False(ps.HadErrors);
        var segment = Assert.IsType<ConfigurationReleaseProtectionSegment>(Assert.Single(results).BaseObject);
        Assert.False(segment.Configuration.RequireCleanSource);
        Assert.True(segment.Configuration.RequireSourceUnchanged);
        Assert.False(segment.Configuration.GenerateProvenance);
    }

    [Fact]
    public void NewConfigurationGate_EmitsSegment()
    {
        using var ps = CreatePowerShellWithModuleImported();
        ps.AddCommand("New-ConfigurationGate")
            .AddParameter("Type", ConfigurationGateMode.Build);

        var results = ps.Invoke();

        Assert.False(ps.HadErrors);
        var segment = Assert.IsType<ConfigurationGateSegment>(Assert.Single(results).BaseObject);
        Assert.Equal(ConfigurationGateMode.Build, segment.Configuration.Mode);
    }

    [Fact]
    public void NewConfigurationExternalAsset_EmitsSegment()
    {
        using var ps = CreatePowerShellWithModuleImported();
        ps.AddScript("""
            $file = New-ConfigurationExternalAssetFile -Runtime netcore -Architecture x64 -FileName tool.zip -Uri 'https://example.test/tool.zip'
            New-ConfigurationExternalAsset -Name VendorTool -Version '1.2.3' -OutputPath 'Artefacts\VendorTool' -Source 'https://example.test/vendor-tool' -License 'MIT' -SkipDownload -Files @($file)
            """);

        var results = ps.Invoke();

        Assert.False(ps.HadErrors);
        var segment = Assert.IsType<ConfigurationExternalAssetSegment>(Assert.Single(results).BaseObject);
        Assert.Equal("VendorTool", segment.Configuration.Name);
        Assert.Equal("1.2.3", segment.Configuration.Version);
        Assert.Equal("Artefacts\\VendorTool", segment.Configuration.OutputPath);
        Assert.True(segment.Configuration.SkipDownload);
        var file = Assert.Single(segment.Configuration.Files);
        Assert.Equal("netcore", file.Runtime);
        Assert.Equal("x64", file.Architecture);
        Assert.Equal("tool.zip", file.FileName);
        Assert.Equal("https://example.test/tool.zip", file.Uri);
    }

    [Fact]
    public void NewConfigurationModuleBuildProfile_EmitsReusableStandardSegments()
    {
        using var ps = CreatePowerShellWithModuleImported();
        ps.AddCommand("New-ConfigurationModuleBuildProfile")
            .AddParameter("Documentation", false)
            .AddParameter("SignModule", false);

        var results = ps.Invoke();

        Assert.False(ps.HadErrors);
        var segments = results.Select(static result => result.BaseObject).OfType<IConfigurationSegment>().ToArray();
        Assert.Contains(segments, static segment => segment is ConfigurationFormattingSegment);
        Assert.Contains(segments, static segment => segment is ConfigurationValidationSegment);
        Assert.Contains(segments, static segment => segment is ConfigurationFileConsistencySegment);
        Assert.Contains(segments, static segment => segment is ConfigurationCompatibilitySegment);
        Assert.Contains(segments, static segment => segment is ConfigurationImportModulesSegment);
        Assert.Contains(segments, static segment => segment is ConfigurationBuildSegment);
        Assert.DoesNotContain(segments, static segment => segment is ConfigurationDocumentationSegment);

        var mergedPsm1Formatting = segments
            .OfType<ConfigurationFormattingSegment>()
            .Select(static segment => segment.Options.Merge.FormatCodePSM1)
            .Single(static formatting => formatting is not null);
        Assert.False(mergedPsm1Formatting!.FormatterSettings!.Rules.PSPlaceCloseBrace!.NewLineAfter);

        var build = segments.OfType<ConfigurationBuildSegment>().Single().BuildModule;
        Assert.True(build.Enable);
        Assert.True(build.Merge);
        Assert.Null(build.MergeMissing);
        Assert.False(build.SignMerged);
        Assert.True(build.InstallMissingModules);
        Assert.Equal(InstallationStrategy.Exact, build.VersionedInstallStrategy);
        Assert.Equal(3, build.VersionedInstallKeep);
    }

    [Fact]
    public void NewConfigurationModuleBuildProfile_EmitsApprovedModuleMergeOnlyWhenRequested()
    {
        using var ps = CreatePowerShellWithModuleImported();
        ps.AddCommand("New-ConfigurationModuleBuildProfile")
            .AddParameter("Documentation", false)
            .AddParameter("MergeFunctionsFromApprovedModules", true);

        var results = ps.Invoke();

        Assert.False(ps.HadErrors);
        var build = results
            .Select(static result => result.BaseObject)
            .OfType<ConfigurationBuildSegment>()
            .Single()
            .BuildModule;
        Assert.True(build.MergeMissing);
    }

    [Fact]
    public void NewConfigurationModuleBuildProfile_BinaryRequiresProjectIdentity()
    {
        using var ps = CreatePowerShellWithModuleImported();
        ps.AddCommand("New-ConfigurationModuleBuildProfile")
            .AddParameter("Profile", ModuleBuildProfileKind.Binary);

        var ex = Assert.Throws<CmdletInvocationException>(() => ps.Invoke());
        Assert.Contains("NETProjectPath and NETProjectName are required", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void NewConfigurationModuleBuildProfile_EmitsBinaryBuildLibraries()
    {
        using var ps = CreatePowerShellWithModuleImported();
        ps.AddCommand("New-ConfigurationModuleBuildProfile")
            .AddParameter("Profile", ModuleBuildProfileKind.Binary)
            .AddParameter("Documentation", false)
            .AddParameter("NETProjectName", "DemoModule")
            .AddParameter("NETProjectPath", "Sources\\DemoModule")
            .AddParameter("NETFramework", new[] { "net8.0", "net472" })
            .AddParameter("ResolveBinaryConflicts")
            .AddParameter("ResolveBinaryConflictsName", "DemoModule")
            .AddParameter("NETAssemblyLoadContext");

        var results = ps.Invoke();

        Assert.False(ps.HadErrors);
        var segments = results.Select(static result => result.BaseObject).OfType<IConfigurationSegment>().ToArray();
        var libraries = segments.OfType<ConfigurationBuildLibrariesSegment>().Single().BuildLibraries;
        Assert.True(libraries.Enable);
        Assert.Equal("DemoModule", libraries.ProjectName);
        Assert.Equal("Sources\\DemoModule", libraries.NETProjectPath);
        Assert.Equal(new[] { "net8.0", "net472" }, libraries.Framework);
        Assert.True(libraries.UseAssemblyLoadContext);

        var build = segments.OfType<ConfigurationBuildSegment>().Single().BuildModule;
        Assert.Equal("DemoModule", build.ResolveBinaryConflicts?.ProjectName);
    }

    [Fact]
    public void GetConfigurationBoolean_UsesEnvironmentValueOrDefault()
    {
        var name = "POWERFORGE_TEST_BOOL_" + Guid.NewGuid().ToString("N");
        try
        {
            using (var ps = CreatePowerShellWithModuleImported())
            {
                ps.AddCommand("Get-ConfigurationBoolean")
                    .AddArgument(name)
                    .AddParameter("Default", true);

                var results = ps.Invoke();

                Assert.False(ps.HadErrors);
                Assert.True(Assert.IsType<bool>(Assert.Single(results).BaseObject));
            }

            Environment.SetEnvironmentVariable(name, "false");

            using (var ps = CreatePowerShellWithModuleImported())
            {
                ps.AddCommand("Get-ConfigurationBoolean")
                    .AddArgument(name)
                    .AddParameter("Default", true);

                var results = ps.Invoke();

                Assert.False(ps.HadErrors);
                Assert.False(Assert.IsType<bool>(Assert.Single(results).BaseObject));
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable(name, null);
        }
    }

    private static PowerShell CreatePowerShellWithModuleImported()
    {
        var ps = PowerShell.Create();
        ps.AddCommand("Import-Module")
            .AddParameter("Name", typeof(PSPublishModule.ExportConfigurationProjectCommand).Assembly.Location)
            .AddParameter("Force");
        _ = ps.Invoke();
        if (ps.HadErrors)
            throw new InvalidOperationException(string.Join(Environment.NewLine, ps.Streams.Error.Select(error => error.ToString())));

        ps.Commands.Clear();
        return ps;
    }

    private static string[] WritablePropertyNames(Type type)
    {
        return type.GetProperties(BindingFlags.Instance | BindingFlags.Public)
            .Where(static property => property.CanRead && property.CanWrite)
            .Select(static property => property.Name)
            .OrderBy(static name => name, StringComparer.Ordinal)
            .ToArray();
    }

    private static string CreateTempDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), "PowerForgeProjectCmdlets-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }
}
