using PowerForge;

public sealed class ModuleBootstrapperGeneratorCoreVersionTests
{
    [Theory]
    [InlineData(new[] { "net472", "net10.0" }, null, "7.6")]
    [InlineData(new[] { "net472", "net8.0", "net10.0" }, null, "7.4")]
    [InlineData(new[] { "net10.0-windows" }, null, "7.6")]
    [InlineData(new[] { "netstandard2.0", "net10.0" }, null, null)]
    [InlineData(new[] { "net472" }, null, null)]
    [InlineData(new[] { "net472", "net10.0" }, "7.4", "7.4")]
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
        string bootstrapper = GenerateBootstrapper(new[] { "net10.0" }, configuredMinimum: "7.4");
        string check = ExtractVersionCheck(bootstrapper);

        Assert.Null(RunVersionCheck(check, "Core", "7.4.0"));
        Assert.Equal(
            "DemoModule needs PowerShell 7.4 or later on PowerShell 7; this is 7.2.18.",
            RunVersionCheck(check, "Core", "7.2.18"));
    }

    [Fact]
    public void Generate_WindowsPowerShellOnlyModule_HasNoVersionCheck()
    {
        string bootstrapper = GenerateBootstrapper(new[] { "net472" }, configuredMinimum: null);

        Assert.DoesNotContain("needs PowerShell", bootstrapper, StringComparison.Ordinal);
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
            .Replace("$PSVersionTable.PSVersion", "[System.Management.Automation.SemanticVersion]'" + hostVersion + "'", StringComparison.Ordinal);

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
