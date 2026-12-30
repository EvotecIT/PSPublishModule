using System.Text.Json;
using System.Text.Json.Serialization;
using PowerForge;

public sealed class ModuleBootstrapperGeneratorCoreVersionTests
{
    [Theory]
    [InlineData(new[] { "net472", "net10.0" }, null, "7.6")]
    [InlineData(new[] { "net472", "net8.0", "net10.0" }, null, "7.4")]
    [InlineData(new[] { "net10.0-windows" }, null, "7.6")]
    [InlineData(new[] { "netstandard2.0", "net10.0" }, null, null)]
    [InlineData(new[] { "net472" }, null, null)]
    [InlineData(new[] { "net472", "net8.0" }, "7.6", "7.6")]
    public void ResolveMinimumCorePowerShellVersion_FollowsLowestCoreFrameworkUnlessConfigured(string[] frameworks, string? configured, string? expected)
    {
        Version? minimum = ModuleBootstrapperGenerator.ResolveMinimumCorePowerShellVersion(frameworks, configured);

        Assert.Equal(expected, minimum?.ToString());
    }

    [Fact]
    public void ResolveMinimumCorePowerShellVersion_InvalidConfiguredValue_FailsTheBuild()
    {
        var error = Assert.Throws<InvalidOperationException>(() =>
            ModuleBootstrapperGenerator.ResolveMinimumCorePowerShellVersion(new[] { "net10.0" }, "latest"));

        Assert.Contains("'latest'", error.Message);
    }

    [Theory]
    [InlineData("Core", "7.4.6", "DemoModule needs PowerShell 7.6 or later on PowerShell 7; this is 7.4.6. Windows PowerShell 5.1 is also supported.")]
    [InlineData("Core", "7.6.0-preview.5", null)]
    [InlineData("Core", "7.6.1", null)]
    [InlineData("Desktop", "5.1.26100", null)]
    public void Generate_Net10Module_StopsOlderPowerShell7BeforeLoadingAssemblies(string edition, string hostVersion, string? expectedError)
    {
        string bootstrapper = GenerateBootstrapper(new[] { "net472", "net10.0" }, configuredMinimum: null);
        string check = ExtractVersionCheck(bootstrapper);

        string? error = RunVersionCheck(check, edition, hostVersion);

        Assert.Equal(expectedError, error);
        Assert.True(
            bootstrapper.IndexOf("needs PowerShell", StringComparison.Ordinal) <
            bootstrapper.IndexOf("try {", StringComparison.Ordinal),
            "The version check must run before the binary loader.");
    }

    [Fact]
    public void Generate_ConfiguredMinimum_ReplacesTheDerivedVersion()
    {
        string bootstrapper = GenerateBootstrapper(new[] { "net8.0" }, configuredMinimum: "7.6");
        string check = ExtractVersionCheck(bootstrapper);

        Assert.Null(RunVersionCheck(check, "Core", "7.6.0"));
        Assert.Equal(
            "DemoModule needs PowerShell 7.6 or later on PowerShell 7; this is 7.4.6.",
            RunVersionCheck(check, "Core", "7.4.6"));
    }

    [Fact]
    public void Generate_WindowsPowerShellOnlyModule_HasNoVersionCheck()
    {
        string bootstrapper = GenerateBootstrapper(new[] { "net472" }, configuredMinimum: null);

        Assert.DoesNotContain("needs PowerShell", bootstrapper, StringComparison.Ordinal);
    }

    [Fact]
    public void Generate_ScriptOnlyModuleWithConfiguredMinimum_HasNoVersionCheck()
    {
        var root = Path.Combine(Path.GetTempPath(), "pf-bootstrapper-core-version-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "Public"));
        File.WriteAllText(Path.Combine(root, "Public", "Get-Demo.ps1"), "function Get-Demo { 'demo' }");
        try
        {
            ModuleBootstrapperGenerator.Generate(
                root,
                "DemoModule",
                new ExportSet(new[] { "Get-Demo" }, Array.Empty<string>(), Array.Empty<string>()),
                null,
                handleRuntimes: false,
                minimumCorePowerShellVersion: "7.6");

            Assert.DoesNotContain("needs PowerShell", File.ReadAllText(Path.Combine(root, "DemoModule.psm1")), StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Theory]
    [InlineData("7.6", "7.6")]
    [InlineData("", "")]
    public void Plan_SegmentMinimum_ReplacesTheBuildSpecValueIncludingAnEmptyOne(string segmentValue, string expected)
    {
        var root = Path.Combine(Path.GetTempPath(), "pf-plan-core-version-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var segments = new BuildConfigurationFactory().Create(new BuildConfigurationRequest
            {
                NETMinimumCorePowerShellVersionSpecified = true,
                NETMinimumCorePowerShellVersion = segmentValue
            });
            var spec = new ModulePipelineSpec
            {
                Build = new ModuleBuildSpec { Name = "Product", SourcePath = root, Version = "1.0.0", MinimumCorePowerShellVersion = "7.5" },
                Segments = segments.ToArray(),
                Install = new ModulePipelineInstallOptions { Enabled = false }
            };
            var options = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
            options.Converters.Add(new JsonStringEnumConverter());
            options.Converters.Add(new ConfigurationSegmentJsonConverter());
            var copy = JsonSerializer.Deserialize<ModulePipelineSpec>(JsonSerializer.Serialize(spec, options), options)!;

            var plan = new ModulePipelineRunner(new NullLogger()).Plan(copy);

            Assert.Equal(expected, plan.BuildSpec.MinimumCorePowerShellVersion);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void ForPublish_NoFrameworksConfigured_BuildsNet472AndNet10ForPowerShell76()
    {
        string[] frameworks = ModuleTargetFrameworks.ForPublish(Array.Empty<string>());

        Assert.Equal(new[] { "net472", "net10.0" }, frameworks);
        Assert.Equal(new Version(7, 6), ModuleBootstrapperGenerator.ResolveMinimumCorePowerShellVersion(frameworks, null));
    }

    [Theory]
    [InlineData(true, "Demo.csproj")]
    [InlineData(false, "")]
    public void ForVersionCheck_BuildKeepsItsPayloadWithoutFrameworks_DerivesNoMinimum(bool skipDotNetBuild, string csprojPath)
    {
        var spec = new ModuleBuildSpec { Name = "DemoModule", SourcePath = ".", Version = "1.0.0", SkipDotNetBuild = skipDotNetBuild, CsprojPath = csprojPath };

        string[] frameworks = ModuleTargetFrameworks.ForVersionCheck(spec);

        Assert.Empty(frameworks);
        Assert.Null(ModuleBootstrapperGenerator.ResolveMinimumCorePowerShellVersion(frameworks, null));
    }

    [Fact]
    public void ForVersionCheck_BuildPublishesWithoutFrameworks_FollowsTheDefaults()
    {
        var spec = new ModuleBuildSpec { Name = "DemoModule", SourcePath = ".", Version = "1.0.0", CsprojPath = "Demo.csproj" };

        Assert.Equal(new[] { "net472", "net10.0" }, ModuleTargetFrameworks.ForVersionCheck(spec));
    }

    [Fact]
    public void Generate_ScriptOnlyModuleWithInvalidMinimum_FailsTheBuild()
    {
        var root = Path.Combine(Path.GetTempPath(), "pf-bootstrapper-core-version-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "Public"));
        File.WriteAllText(Path.Combine(root, "Public", "Get-Demo.ps1"), "function Get-Demo { 'demo' }");
        try
        {
            var exception = Assert.Throws<InvalidOperationException>(() => ModuleBootstrapperGenerator.Generate(
                root,
                "DemoModule",
                new ExportSet(new[] { "Get-Demo" }, Array.Empty<string>(), Array.Empty<string>()),
                null,
                handleRuntimes: false,
                minimumCorePowerShellVersion: "latest"));

            Assert.Contains("'latest'", exception.Message, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void Generate_NothingToWriteWithInvalidMinimum_FailsTheBuild()
    {
        var root = Path.Combine(Path.GetTempPath(), "pf-bootstrapper-core-version-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            Assert.Throws<InvalidOperationException>(() => ModuleBootstrapperGenerator.Generate(
                root,
                "DemoModule",
                new ExportSet(Array.Empty<string>(), Array.Empty<string>(), Array.Empty<string>()),
                null,
                handleRuntimes: false,
                minimumCorePowerShellVersion: "latest"));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void InvokeModuleBuild_NoDotnetBuildWithoutFrameworks_KeepsTheFrameworkListEmpty()
    {
        var root = Path.Combine(Path.GetTempPath(), "pf-module-frameworks-" + Guid.NewGuid().ToString("N"));
        var module = Path.Combine(root, "DemoModule");
        Directory.CreateDirectory(module);
        try
        {
            File.WriteAllText(Path.Combine(module, "DemoModule.psm1"), "function Get-Demo { 'demo' }");
            File.WriteAllText(Path.Combine(module, "DemoModule.psd1"), "@{RootModule='DemoModule.psm1';ModuleVersion='1.0.0';GUID='5a0e7c44-55a1-4b44-9a43-2f1f8b0f6c11';FunctionsToExport=@('Get-Demo')}");
            var json = Path.Combine(root, "pipeline.json");
            var state = System.Management.Automation.Runspaces.InitialSessionState.CreateDefault();
            state.Commands.Add(new System.Management.Automation.Runspaces.SessionStateCmdletEntry("Invoke-ModuleBuild", typeof(PSPublishModule.InvokeModuleBuildCommand), null));
            using var shell = System.Management.Automation.PowerShell.Create(state);
            shell.AddScript($"$ErrorActionPreference='Stop'; Invoke-ModuleBuild -Path '{root.Replace("'", "''")}' -ModuleName DemoModule -CsprojPath 'Sources/DemoModule/DemoModule.csproj' -NoDotnetBuild -JsonOnly -JsonPath '{json.Replace("'", "''")}' -NoInteractive");
            shell.Invoke();

            using var document = JsonDocument.Parse(File.ReadAllText(json));
            var build = document.RootElement.GetProperty("Build");
            Assert.True(!build.TryGetProperty("Frameworks", out var frameworks)
                || frameworks.ValueKind == JsonValueKind.Null
                || frameworks.GetArrayLength() == 0);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void BuildDevelopmentFrameworkCandidates_NoFrameworksDeclared_StillProbesNet8Builds()
    {
        string[] core = ModulePipelineRunner.BuildDevelopmentFrameworkCandidates(null, core: true);

        Assert.Equal(new[] { "net10.0", "net8.0", "netstandard2.0", "net472" }, core);
    }

    [Fact]
    public void BinaryProfile_NoFrameworksGiven_LeavesThemToTheBuild()
    {
        var profile = new ModuleBuildProfileFactory().Create(new ModuleBuildProfileRequest
        {
            Profile = ModuleBuildProfileKind.Binary,
            NETProjectPath = "Sources/Demo/Demo.csproj",
            NETProjectName = "Demo"
        });

        var libraries = Assert.Single(profile.OfType<ConfigurationBuildLibrariesSegment>());
        Assert.True(libraries.BuildLibraries.Framework is null or { Length: 0 });
    }

    [Theory]
    [InlineData("powerforge.buildspec.schema.json")]
    [InlineData("powerforge.segments.schema.json")]
    public void Schemas_MinimumCorePowerShellVersion_AcceptsEmptyAndVersionsOnly(string schemaFile)
    {
        string schemaPath = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "Schemas", schemaFile));
        var match = System.Text.RegularExpressions.Regex.Match(
            File.ReadAllText(schemaPath),
            "\"MinimumCorePowerShellVersion\"\\s*:\\s*\\{[^}]*\"pattern\"\\s*:\\s*(\"(?:[^\"\\\\]|\\\\.)*\")");
        Assert.True(match.Success);
        string pattern = JsonSerializer.Deserialize<string>(match.Groups[1].Value)!;

        Assert.Matches(pattern, "");
        Assert.Matches(pattern, "7.6");
        Assert.DoesNotMatch(pattern, "latest");
    }

    private static string GenerateBootstrapper(string[] frameworks, string? configuredMinimum)
    {
        var root = Path.Combine(Path.GetTempPath(), "pf-bootstrapper-core-version-" + Guid.NewGuid().ToString("N"));
        var folder = frameworks.Any(ModuleBinaryPayloadLayout.IsCoreFramework) ? "Core" : "Default";
        Directory.CreateDirectory(Path.Combine(root, "Lib", folder));
        File.Copy(
            typeof(ModuleBootstrapperGeneratorCoreVersionTests).Assembly.Location,
            Path.Combine(root, "Lib", folder, "DemoModule.dll"),
            overwrite: true);

        try
        {
            var exports = new ExportSet(Array.Empty<string>(), new[] { "Get-Demo" }, Array.Empty<string>());
            ModuleBootstrapperGenerator.Generate(
                root,
                "DemoModule",
                exports,
                new[] { "DemoModule.dll" },
                handleRuntimes: false,
                targetFrameworks: frameworks,
                minimumCorePowerShellVersion: configuredMinimum);
            return File.ReadAllText(Path.Combine(root, "DemoModule.psm1"));
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, true);
        }
    }

    private static string ExtractVersionCheck(string bootstrapper)
    {
        const string start = "# PowerForge script preamble end";
        int from = bootstrapper.IndexOf(start, StringComparison.Ordinal) + start.Length;
        int to = bootstrapper.IndexOf("$PowerForgeModuleName = ", from, StringComparison.Ordinal);
        string check = bootstrapper.Substring(from, to - from).Trim();
        Assert.Contains("needs PowerShell", check, StringComparison.Ordinal);
        return check;
    }

    private static string? RunVersionCheck(string check, string edition, string hostVersion)
    {
        // The in-process host is PowerShell 7, so the edition and version it would report are substituted.
        string script = check
            .Replace("$PSEdition", "'" + edition + "'", StringComparison.Ordinal)
            .Replace("$PSVersionTable.PSVersion", "([System.Management.Automation.SemanticVersion]'" + hostVersion + "')", StringComparison.Ordinal);

        using var powerShell = System.Management.Automation.PowerShell.Create();
        powerShell.AddScript(script);
        try
        {
            powerShell.Invoke();
        }
        catch (System.Management.Automation.RuntimeException exception)
        {
            return exception.Message;
        }

        return powerShell.Streams.Error.Count > 0 ? powerShell.Streams.Error[0].ToString() : null;
    }
}
