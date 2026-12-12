using System.Management.Automation;

namespace PowerForge.Tests;

public sealed class ModuleManifestLocatorTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "pf-manifest-locator-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
    }

    [Theory]
    [InlineData("DemoModule", null)]
    [InlineData("DemoModule/1.2.3", null)]
    [InlineData("Source", "demomodule")]
    public void Find_WithDataFileThatSortsFirst_ReturnsManifestNamedAfterModule(string folder, string? moduleName)
    {
        var moduleBase = CreateModule(folder);

        Assert.Equal(Path.Combine(moduleBase, "DemoModule.psd1"), ModuleManifestLocator.Find(moduleBase, moduleName));
    }

    [Fact]
    public void Find_InFolderWithUnrelatedName_PrefersManifestNextToScriptModule()
    {
        var moduleBase = CreateModule("Source");
        File.WriteAllText(Path.Combine(moduleBase, "DemoModule.psm1"), string.Empty);

        Assert.Equal(Path.Combine(moduleBase, "DemoModule.psd1"), ModuleManifestLocator.Find(moduleBase));
    }

    [Fact]
    public void Find_WithSingleOrNoDataFile_ReturnsThatFileOrNull()
    {
        var moduleBase = Directory.CreateDirectory(Path.Combine(_root, "Source")).FullName;
        Assert.Null(ModuleManifestLocator.Find(moduleBase));

        var only = Path.Combine(moduleBase, "Other.psd1");
        File.WriteAllText(only, "@{}");
        Assert.Equal(only, ModuleManifestLocator.Find(moduleBase));
    }

    [Fact]
    public void ShowModuleDocumentation_WithDataFileThatSortsFirst_RendersModuleManifest()
    {
        var moduleBase = CreateModule("DemoModule");
        var output = Path.Combine(_root, "page.html");
        using var ps = PowerShell.Create();
        ps.AddCommand("Import-Module").AddParameter("Name", typeof(PSPublishModule.ShowModuleDocumentationCommand).Assembly.Location);
        ps.Invoke();
        ps.Commands.Clear();
        ps.AddCommand("Show-ModuleDocumentation")
            .AddParameter("ModuleBase", moduleBase)
            .AddParameter("OutputPath", output)
            .AddParameter("Fast")
            .AddParameter("DoNotShow");

        ps.Invoke();

        Assert.Empty(ps.Streams.Error);
        Assert.Contains("<title>DemoModule 1.2.3 documentation</title>", File.ReadAllText(output), StringComparison.Ordinal);
    }

    private string CreateModule(string folder)
    {
        var moduleBase = Directory.CreateDirectory(Path.Combine(_root, Path.Combine(folder.Split('/')))).FullName;
        File.WriteAllText(Path.Combine(moduleBase, "Build.Provenance.psd1"), "@{ SchemaVersion = 1; ModuleName = 'DemoModule' }");
        File.WriteAllText(Path.Combine(moduleBase, "DemoModule.psd1"),
            "@{ ModuleVersion = '1.2.3'; GUID = 'f0a7c1de-58a4-4c2c-9d8d-6d3a0f3a9b11'; Author = 'Demo'; Description = 'Demo module' }");
        return moduleBase;
    }
}
