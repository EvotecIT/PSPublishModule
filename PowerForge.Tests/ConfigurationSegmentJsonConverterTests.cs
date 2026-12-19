using System.Text.Json;
using Xunit;

namespace PowerForge.Tests;

public sealed class ConfigurationSegmentJsonConverterTests
{
    [Fact]
    public void EmbeddedModuleHelpersOnlyIsAnExplicitOptIn()
    {
        const string json = """
            {"Build":{"Name":"Demo"},"Segments":[
              {"Type":"EmbeddedModule","Configuration":{"ModuleName":"Whole"}},
              {"Type":"EmbeddedModule","Configuration":{"ModuleName":"Selected","HelpersOnly":true}}
            ]}
            """;
        var options = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
        options.Converters.Add(new ConfigurationSegmentJsonConverter());
        var spec = JsonSerializer.Deserialize<ModulePipelineSpec>(json, options)!;
        var modules = spec.Segments.Cast<ConfigurationModuleSegment>().ToArray();
        Assert.All(modules, segment => Assert.Equal(ModuleDependencyKind.EmbeddedModule, segment.Kind));
        Assert.False(modules[0].Configuration.HelpersOnly);
        Assert.True(modules[1].Configuration.HelpersOnly);
    }

    [Fact]
    public void Artefact_DeliveryLayoutIsPreservedBySegmentJsonAndDeclaredBySchema()
    {
        const string json = """
            {"Build":{"Name":"Demo"},"Segments":[{"Type":"Packed","Configuration":{"Enabled":true,"Layout":"Delivery","DeliveryPath":"Launchers","DeliveryMappings":[{"Source":"Run.ps1","Destination":"bin/Start.ps1"}]}}]}
            """;
        var options = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
        options.Converters.Add(new System.Text.Json.Serialization.JsonStringEnumConverter());
        options.Converters.Add(new ConfigurationSegmentJsonConverter());
        var spec = JsonSerializer.Deserialize<ModulePipelineSpec>(json, options)!;
        Assert.Equal(ArtefactLayout.Delivery,
            Assert.IsType<ConfigurationArtefactSegment>(Assert.Single(spec.Segments)).Configuration.Layout);
        Assert.Equal("Launchers", Assert.IsType<ConfigurationArtefactSegment>(Assert.Single(spec.Segments)).Configuration.DeliveryPath);

        using var schema = JsonDocument.Parse(File.ReadAllText(SchemaPath("powerforge.segments.schema.json")));
        var layout = schema.RootElement.GetProperty("$defs").GetProperty("ArtefactConfiguration")
            .GetProperty("properties").GetProperty("Layout");
        Assert.Contains(layout.GetProperty("enum").EnumerateArray(), value => value.ValueKind == JsonValueKind.String && value.GetString() == "Delivery");
        var deliveryPath = schema.RootElement.GetProperty("$defs").GetProperty("ArtefactConfiguration")
            .GetProperty("properties").GetProperty("DeliveryPath");
        Assert.Contains(deliveryPath.GetProperty("type").EnumerateArray(), value => value.GetString() == "string");
        var mapping = Assert.Single(Assert.IsType<ConfigurationArtefactSegment>(Assert.Single(spec.Segments)).Configuration.DeliveryMappings!);
        Assert.Equal("Run.ps1", mapping.Source);
        Assert.Equal("bin/Start.ps1", mapping.Destination);
        string roundTrip = JsonSerializer.Serialize(spec, options);
        Assert.Contains("DeliveryMappings", roundTrip);
        var restored = JsonSerializer.Deserialize<ModulePipelineSpec>(roundTrip, options)!;
        Assert.Equal("bin/Start.ps1", Assert.Single(Assert.IsType<ConfigurationArtefactSegment>(Assert.Single(restored.Segments)).Configuration.DeliveryMappings!).Destination);
        var mappingSchema = schema.RootElement.GetProperty("$defs").GetProperty("DeliveryMapping");
        Assert.Equal(new[] { "Source", "Destination" }, mappingSchema.GetProperty("required").EnumerateArray().Select(value => value.GetString()));
        Assert.False(mappingSchema.GetProperty("additionalProperties").GetBoolean());
        Assert.Equal(1, mappingSchema.GetProperty("properties").GetProperty("Source").GetProperty("minLength").GetInt32());
        Assert.Equal("#/$defs/DeliveryMapping", schema.RootElement.GetProperty("$defs").GetProperty("ArtefactConfiguration")
            .GetProperty("properties").GetProperty("DeliveryMappings").GetProperty("items").GetProperty("$ref").GetString());
    }

    [Fact]
    public void ModuleDependency_DefaultsToInstalled_AndJsonCanSelectPSGallery()
    {
        Assert.Equal(ModuleDependencyVersionSource.Installed, new ModuleDependencyConfiguration().VersionSource);

        const string json = """
            {
              "Build": { "Name": "Generic.Module", "SourcePath": ".", "Version": "1.0.0" },
              "Segments": [
                {
                  "Type": "RequiredModule",
                  "Configuration": {
                    "ModuleName": "PSSharedGoods",
                    "MinimumVersion": "1.0.5",
                    "VersionSource": "PSGallery"
                  }
                }
              ]
            }
            """;
        var options = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
        options.Converters.Add(new System.Text.Json.Serialization.JsonStringEnumConverter());
        options.Converters.Add(new ConfigurationSegmentJsonConverter());

        var spec = JsonSerializer.Deserialize<ModulePipelineSpec>(json, options);
        var segment = Assert.IsType<ConfigurationModuleSegment>(Assert.Single(spec!.Segments));
        Assert.Equal(ModuleDependencyVersionSource.PSGallery, segment.Configuration.VersionSource);
        Assert.Equal("1.0.5", segment.Configuration.MinimumVersion);

        using var schema = JsonDocument.Parse(File.ReadAllText(SchemaPath("powerforge.segments.schema.json")));
        Assert.True(schema.RootElement
            .GetProperty("$defs")
            .GetProperty("ModuleDependencyConfiguration")
            .GetProperty("properties")
            .TryGetProperty("VersionSource", out _));
        using var commonSchema = JsonDocument.Parse(File.ReadAllText(SchemaPath("powerforge.common.schema.json")));
        Assert.Equal(
            "Installed",
            commonSchema.RootElement
                .GetProperty("$defs")
                .GetProperty("ModuleDependencyVersionSource")
                .GetProperty("default")
                .GetString());
    }

    [Fact]
    [Trait("Category", "PowerShellCompilation")]
    public void Deserialize_reads_build_module_powershell_compilation()
    {
        const string json = """
            {
              "Build": {
                "Name": "Generic.Module",
                "SourcePath": ".",
                "Version": "1.0.0"
              },
              "Segments": [
                {
                  "Type": "Build",
                  "BuildModule": {
                    "PowerShellCompilation": {
                      "Enabled": true,
                      "Mode": "Hybrid",
                      "TargetFramework": "net10.0",
                      "AllowUnreviewedDependencies": true
                    }
                  }
                }
              ]
            }
            """;

        var options = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
        options.Converters.Add(new System.Text.Json.Serialization.JsonStringEnumConverter());
        options.Converters.Add(new ConfigurationSegmentJsonConverter());

        var spec = JsonSerializer.Deserialize<ModulePipelineSpec>(json, options);

        var segment = Assert.IsType<ConfigurationBuildSegment>(Assert.Single(spec!.Segments));
        var compilation = Assert.IsType<PowerShellModuleCompilationConfiguration>(segment.BuildModule.PowerShellCompilation);
        Assert.True(compilation.Enabled);
        Assert.Equal(PowerShellCompilationMode.Hybrid, compilation.Mode);
        Assert.Equal("net10.0", compilation.TargetFramework);
        Assert.True(compilation.AllowUnreviewedDependencies);
    }

    [Fact]
    public void SegmentsSchema_IncludesGateSegment()
    {
        using var schema = JsonDocument.Parse(File.ReadAllText(SchemaPath("powerforge.segments.schema.json")));
        var defs = schema.RootElement.GetProperty("$defs");

        Assert.True(defs.TryGetProperty("GateConfiguration", out var gateConfiguration));
        Assert.True(defs.TryGetProperty("GateSegment", out var gateSegment));
        var modes = gateConfiguration
            .GetProperty("properties")
            .GetProperty("Mode")
            .GetProperty("enum")
            .EnumerateArray()
            .Select(static item => item.GetString())
            .ToArray();
        Assert.Contains("Manifest", modes);
        Assert.Contains("Documentation", modes);
        Assert.Contains("Build", modes);
        Assert.Contains("Publish", modes);
        Assert.Contains("Mode", gateConfiguration.GetProperty("required").EnumerateArray().Select(static item => item.GetString()));
        Assert.Contains("Configuration", gateSegment.GetProperty("required").EnumerateArray().Select(static item => item.GetString()));

        var segmentRefs = defs
            .GetProperty("ConfigurationSegment")
            .GetProperty("oneOf")
            .EnumerateArray()
            .Select(static item => item.GetProperty("$ref").GetString())
            .ToArray();
        Assert.Contains("#/$defs/GateSegment", segmentRefs);
    }

    [Fact]
    public void SegmentsSchema_IncludesOptInReleaseProtectionSegment()
    {
        using var schema = JsonDocument.Parse(File.ReadAllText(SchemaPath("powerforge.segments.schema.json")));
        var defs = schema.RootElement.GetProperty("$defs");

        var protection = defs.GetProperty("ReleaseProtectionConfiguration").GetProperty("properties");
        Assert.True(protection.TryGetProperty("RequireCleanSource", out _));
        Assert.True(protection.TryGetProperty("RequireSourceUnchanged", out _));
        Assert.True(protection.TryGetProperty("GenerateProvenance", out _));
        var segmentRefs = defs
            .GetProperty("ConfigurationSegment")
            .GetProperty("oneOf")
            .EnumerateArray()
            .Select(static item => item.GetProperty("$ref").GetString())
            .ToArray();
        Assert.Contains("#/$defs/ReleaseProtectionSegment", segmentRefs);
    }

    [Fact]
    public void SegmentsSchema_IncludesManifestProcessorArchitecture()
    {
        using var schema = JsonDocument.Parse(File.ReadAllText(SchemaPath("powerforge.segments.schema.json")));
        var manifestProperties = schema.RootElement
            .GetProperty("$defs")
            .GetProperty("ManifestConfiguration")
            .GetProperty("properties");

        var processorArchitecture = manifestProperties.GetProperty("ProcessorArchitecture");
        var supportedValues = processorArchitecture
            .GetProperty("enum")
            .EnumerateArray()
            .Where(static item => item.ValueKind == JsonValueKind.String)
            .Select(static item => item.GetString())
            .ToArray();

        Assert.Equal(new[] { "None", "MSIL", "X86", "IA64", "Amd64", "Arm" }, supportedValues);
        Assert.Contains(
            processorArchitecture.GetProperty("enum").EnumerateArray(),
            static item => item.ValueKind == JsonValueKind.Null);
    }

    [Fact]
    public void Deserialize_ReadsReleaseProtectionSegment()
    {
        const string json = """
            {
              "Build": {
                "Name": "PSPublishModule",
                "SourcePath": ".",
                "Version": "1.0.0"
              },
              "Segments": [
                {
                  "Type": "ReleaseProtection",
                  "Configuration": {
                    "RequireCleanSource": true,
                    "RequireSourceUnchanged": true,
                    "GenerateProvenance": false
                  }
                }
              ]
            }
            """;

        var options = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
        options.Converters.Add(new System.Text.Json.Serialization.JsonStringEnumConverter());
        options.Converters.Add(new ConfigurationSegmentJsonConverter());

        var spec = JsonSerializer.Deserialize<ModulePipelineSpec>(json, options);

        var segment = Assert.IsType<ConfigurationReleaseProtectionSegment>(Assert.Single(spec!.Segments));
        Assert.True(segment.Configuration.RequireCleanSource);
        Assert.True(segment.Configuration.RequireSourceUnchanged);
        Assert.False(segment.Configuration.GenerateProvenance);
    }

    [Fact]
    public void ConfigurationGateMode_NumericValuesRemainStable()
    {
        Assert.Equal(0, (int)ConfigurationGateMode.Manifest);
        Assert.Equal(1, (int)ConfigurationGateMode.Build);
        Assert.Equal(2, (int)ConfigurationGateMode.Publish);
        Assert.Equal(3, (int)ConfigurationGateMode.Documentation);
    }

    [Fact]
    public void Deserialize_ReadsGateSegment()
    {
        const string json = """
            {
              "Build": {
                "Name": "PSPublishModule",
                "SourcePath": ".",
                "Version": "1.0.0"
              },
              "Install": {
                "Enabled": false
              },
              "Segments": [
                {
                  "Type": "Gate",
                  "Configuration": {
                    "Mode": "Build"
                  }
                }
              ]
            }
            """;

        var options = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
        options.Converters.Add(new System.Text.Json.Serialization.JsonStringEnumConverter());
        options.Converters.Add(new ConfigurationSegmentJsonConverter());

        var spec = JsonSerializer.Deserialize<ModulePipelineSpec>(json, options);

        Assert.NotNull(spec);
        var segment = Assert.IsType<ConfigurationGateSegment>(Assert.Single(spec!.Segments));
        Assert.Equal(ConfigurationGateMode.Build, segment.Configuration.Mode);
    }

    [Fact]
    public void Deserialize_ReadsExecuteSegment()
    {
        const string json = """
            {
              "Build": {
                "Name": "PSPublishModule",
                "SourcePath": ".",
                "Version": "1.0.0"
              },
              "Install": {
                "Enabled": false
              },
              "Segments": [
                {
                  "Type": "Execute",
                  "Configuration": {
                    "Name": "Inspect staged module",
                    "At": "AfterStaging",
                    "InlineScript": "$ctx = Get-Content $env:POWERFORGE_CONTEXT | ConvertFrom-Json",
                    "WorkingDirectory": ".",
                    "Environment": {
                      "POWERFORGE_SAMPLE": "true"
                    },
                    "TimeoutSeconds": 30,
                    "ContinueOnError": true
                  }
                }
              ]
            }
            """;

        var options = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
        options.Converters.Add(new System.Text.Json.Serialization.JsonStringEnumConverter());
        options.Converters.Add(new ConfigurationSegmentJsonConverter());

        var spec = JsonSerializer.Deserialize<ModulePipelineSpec>(json, options);

        Assert.NotNull(spec);
        var segment = Assert.IsType<ConfigurationActionSegment>(Assert.Single(spec!.Segments));
        Assert.Equal("Inspect staged module", segment.Configuration.Name);
        Assert.Equal(ModulePipelineActionStage.AfterStaging, segment.Configuration.At);
        Assert.NotNull(segment.Configuration.InlineScript);
        Assert.Equal(".", segment.Configuration.WorkingDirectory);
        Assert.Equal("true", segment.Configuration.Environment?["POWERFORGE_SAMPLE"]);
        Assert.Equal(30, segment.Configuration.TimeoutSeconds);
        Assert.True(segment.Configuration.ContinueOnError);
    }

    [Fact]
    public void Deserialize_ReadsExternalAssetSegment()
    {
        const string json = """
            {
              "Build": {
                "Name": "PSPublishModule.Artefacts",
                "SourcePath": ".",
                "Version": "1.0.0"
              },
              "Install": {
                "Enabled": false
              },
              "Segments": [
                {
                  "Type": "ExternalAsset",
                  "Configuration": {
                    "Name": "AzureArtifactsCredentialProvider",
                    "Version": "2.0.2",
                    "OutputPath": "Artefacts/AzureArtifactsCredentialProvider",
                    "Source": "https://github.com/microsoft/artifacts-credprovider/releases/tag/v2.0.2",
                    "License": "MIT",
                    "SkipDownload": true,
                    "Files": [
                      {
                        "Runtime": "netcore",
                        "Architecture": "x64",
                        "FileName": "Microsoft.win-x64.NuGet.CredentialProvider.zip",
                        "Uri": "https://example.test/Microsoft.win-x64.NuGet.CredentialProvider.zip"
                      }
                    ]
                  }
                }
              ]
            }
            """;

        var options = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
        options.Converters.Add(new System.Text.Json.Serialization.JsonStringEnumConverter());
        options.Converters.Add(new ConfigurationSegmentJsonConverter());

        var spec = JsonSerializer.Deserialize<ModulePipelineSpec>(json, options);

        Assert.NotNull(spec);
        var segment = Assert.IsType<ConfigurationExternalAssetSegment>(Assert.Single(spec!.Segments));
        Assert.Equal("AzureArtifactsCredentialProvider", segment.Configuration.Name);
        Assert.Equal("2.0.2", segment.Configuration.Version);
        Assert.Equal("Artefacts/AzureArtifactsCredentialProvider", segment.Configuration.OutputPath);
        Assert.True(segment.Configuration.SkipDownload);
        var file = Assert.Single(segment.Configuration.Files);
        Assert.Equal("netcore", file.Runtime);
        Assert.Equal("x64", file.Architecture);
    }

    [Fact]
    public void Deserialize_ReadsXcodeProjectVersionSegment()
    {
        const string json = """
            {
              "Build": {
                "Name": "PSPublishModule",
                "SourcePath": ".",
                "Version": "1.0.0"
              },
              "Install": {
                "Enabled": false
              },
              "Segments": [
                {
                  "Type": "XcodeProjectVersion",
                  "Configuration": {
                    "Path": "Tactra.xcodeproj",
                    "UseResolvedVersion": true,
                    "BuildNumber": "4"
                  }
                }
              ]
            }
            """;

        var options = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
        options.Converters.Add(new ConfigurationSegmentJsonConverter());

        var spec = JsonSerializer.Deserialize<ModulePipelineSpec>(json, options);

        Assert.NotNull(spec);
        var segment = Assert.IsType<ConfigurationXcodeProjectVersionSegment>(Assert.Single(spec!.Segments));
        Assert.Equal("Tactra.xcodeproj", segment.Configuration.Path);
        Assert.True(segment.Configuration.UseResolvedVersion);
        Assert.Equal("4", segment.Configuration.BuildNumber);
    }

    [Fact]
    public void Deserialize_ReadsAppleAppSegment()
    {
        const string json = """
            {
              "Build": {
                "Name": "PSPublishModule",
                "SourcePath": ".",
                "Version": "1.0.0"
              },
              "Install": {
                "Enabled": false
              },
              "Segments": [
                {
                  "Type": "AppleApp",
                  "Configuration": {
                    "Name": "Tactra",
                    "BundleId": "com.example.Tactra",
                    "Platform": "iOS",
                    "ProjectPath": "Tactra.xcodeproj",
                    "Scheme": "Tactra",
                    "UseResolvedVersion": true,
                    "BuildNumberPolicy": "IncrementExisting"
                  }
                }
              ]
            }
            """;

        var options = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
        options.Converters.Add(new System.Text.Json.Serialization.JsonStringEnumConverter());
        options.Converters.Add(new ConfigurationSegmentJsonConverter());

        var spec = JsonSerializer.Deserialize<ModulePipelineSpec>(json, options);

        Assert.NotNull(spec);
        var segment = Assert.IsType<ConfigurationAppleAppSegment>(Assert.Single(spec!.Segments));
        Assert.Equal("Tactra", segment.Configuration.Name);
        Assert.Equal("com.example.Tactra", segment.Configuration.BundleId);
        Assert.Equal(ApplePlatform.iOS, segment.Configuration.Platform);
        Assert.Equal("Tactra.xcodeproj", segment.Configuration.ProjectPath);
        Assert.True(segment.Configuration.UseResolvedVersion);
        Assert.Equal(AppleBuildNumberPolicy.IncrementExisting, segment.Configuration.BuildNumberPolicy);
    }

    [Fact]
    public void Deserialize_ReadsPackageBuildSegments()
    {
        const string json = """
            {
              "Build": {
                "Name": "PSParseHTML",
                "SourcePath": ".",
                "Version": "1.0.0"
              },
              "Install": {
                "Enabled": false
              },
              "Segments": [
                {
                  "Type": "ProjectBuild",
                  "Configuration": {
                    "Name": "Libraries",
                    "ConfigPath": "Build/project.build.json",
                    "BuildBeforeModule": true,
                    "UseAsReleaseVersionSource": true,
                    "ProvideLocalNuGetFeed": true
                  }
                },
                {
                  "Type": "PackageBuild",
                  "Configuration": {
                    "RootPath": "Sources",
                    "ExpectedVersionMap": {
                      "HtmlTinkerX": "2.0.X"
                    },
                    "BuildBeforeModule": true,
                    "PublishNuget": true
                  }
                },
                {
                  "Type": "Release",
                  "Configuration": {
                    "StageRoot": "Artifacts/Release",
                    "VersionSource": "PackageBuild",
                    "PrimaryProject": "HtmlTinkerX",
                    "SynchronizeModuleVersion": true,
                    "ResumeIncompleteRelease": true,
                    "ReusePreparedPackages": true
                  }
                }
              ]
            }
            """;

        var options = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
        options.Converters.Add(new System.Text.Json.Serialization.JsonStringEnumConverter());
        options.Converters.Add(new ConfigurationSegmentJsonConverter());

        var spec = JsonSerializer.Deserialize<ModulePipelineSpec>(json, options);

        Assert.NotNull(spec);
        var projectBuild = Assert.IsType<ConfigurationProjectBuildSegment>(spec!.Segments[0]);
        Assert.Equal("Build/project.build.json", projectBuild.Configuration.ConfigPath);
        Assert.True(projectBuild.Configuration.BuildBeforeModule);
        Assert.True(projectBuild.Configuration.UseAsReleaseVersionSource);
        Assert.True(projectBuild.Configuration.ProvideLocalNuGetFeed);

        var packageBuild = Assert.IsType<ConfigurationPackageBuildSegment>(spec.Segments[1]);
        Assert.Equal("Sources", packageBuild.Configuration.RootPath);
        Assert.Equal("2.0.X", packageBuild.Configuration.ExpectedVersionMap?["HtmlTinkerX"]);
        Assert.True(packageBuild.Configuration.BuildBeforeModule);
        Assert.True(packageBuild.Configuration.PublishNuget);

        var release = Assert.IsType<ConfigurationReleaseSegment>(spec.Segments[2]);
        Assert.Equal("Artifacts/Release", release.Configuration.StageRoot);
        Assert.Equal(ReleaseVersionSource.PackageBuild, release.Configuration.VersionSource);
        Assert.Equal("HtmlTinkerX", release.Configuration.PrimaryProject);
        Assert.True(release.Configuration.SynchronizeModuleVersion);
        Assert.True(release.Configuration.ResumeIncompleteRelease);
        Assert.True(release.Configuration.ReusePreparedPackages);
    }

    [Fact]
    public void Deserialize_ReadsBuildLibrariesNetDevelopmentAliases()
    {
        const string json = """
            {
              "Build": {
                "Name": "DemoModule",
                "SourcePath": ".",
                "Version": "1.0.0"
              },
              "Install": {
                "Enabled": false
              },
              "Segments": [
                {
                  "Type": "BuildLibraries",
                  "BuildLibraries": {
                    "NETDevelopmentBinaries": true,
                    "NETDevelopmentBinariesMode": "Auto",
                    "NETDevelopmentBinariesPath": "Sources/Demo/bin",
                    "NETDevelopmentBinariesEnvironmentVariable": "DEMO_DEV",
                    "NETDevelopmentConfigurationEnvironmentVariable": "DEMO_CONFIGURATION",
                    "NETDevelopmentSourceBootstrapperMode": "ReplaceSingleFile"
                  }
                }
              ]
            }
            """;

        var options = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
        options.Converters.Add(new System.Text.Json.Serialization.JsonStringEnumConverter());
        options.Converters.Add(new ConfigurationSegmentJsonConverter());

        var spec = JsonSerializer.Deserialize<ModulePipelineSpec>(json, options);

        Assert.NotNull(spec);
        var segment = Assert.IsType<ConfigurationBuildLibrariesSegment>(Assert.Single(spec!.Segments));
        Assert.True(segment.BuildLibraries.NETDevelopmentBinaries);
        Assert.Equal(ModuleDevelopmentBinaryMode.Auto, segment.BuildLibraries.NETDevelopmentBinariesMode);
        Assert.Equal("Sources/Demo/bin", segment.BuildLibraries.NETDevelopmentBinariesPath);
        Assert.Equal("DEMO_DEV", segment.BuildLibraries.NETDevelopmentBinariesEnvironmentVariable);
        Assert.Equal("DEMO_CONFIGURATION", segment.BuildLibraries.NETDevelopmentConfigurationEnvironmentVariable);
        Assert.Equal(ModuleDevelopmentSourceBootstrapperMode.ReplaceSingleFile, segment.BuildLibraries.NETDevelopmentSourceBootstrapperMode);
    }

    private static string SchemaPath(string fileName)
        => Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "Schemas", fileName));
}
