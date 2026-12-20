using PowerForge;
using Scope = PowerForge.ArtefactBuilder.DownloadScope;

namespace PowerForge.Tests;

public sealed class ArtefactDownloadScopeTests
{
    [Fact]
    public void ReusesOnlyExplicitUnauthenticatedGalleryDownloads()
    {
        Assert.True(Scope.Eligible("psgallery", null, RequiredModulesSource.Download));
        Assert.False(Scope.Eligible("PSGallery", new RepositoryCredential(), RequiredModulesSource.Download));
        Assert.False(Scope.Eligible(null, null, RequiredModulesSource.Download));
        Assert.False(Scope.Eligible("Private", null, RequiredModulesSource.Download));
        Assert.False(Scope.Eligible("PSGallery", null, RequiredModulesSource.Installed));
        Assert.False(Scope.Eligible("PSGallery", null, RequiredModulesSource.Auto));
    }

    [Fact]
    public void BothOutputsUseTheOriginalBytesAndCleanupSurvivesFailure()
    {
        var roots = new List<string>();
        var output = Directory.CreateTempSubdirectory();
        var module = new RequiredModuleReference("Example", requiredVersion: "1.0");
        (string, string?) Download(string root)
        {
            roots.Add(root);
            string folder = Directory.CreateDirectory(Path.Combine(root, "Example", "1.0")).FullName;
            File.WriteAllText(Path.Combine(folder, "Example.psm1"), "original");
            return (folder, "1.0");
        }

        try
        {
            using var scope = new Scope(new NullLogger());
            var first = scope.Copy(module, ModuleSaveTool.Auto, Path.Combine(output.FullName, "one"), Download);
            File.WriteAllText(Path.Combine(first.Path, "Example.psm1"), "mutated");
            var second = scope.Copy(module, ModuleSaveTool.Auto, Path.Combine(output.FullName, "two"), Download);
            Assert.Single(roots);
            Assert.Equal("1.0", second.Version);
            Assert.Equal("original", File.ReadAllText(Path.Combine(second.Path, "Example.psm1")));
            scope.Copy(module, ModuleSaveTool.PowerShellGet, Path.Combine(output.FullName, "three"), Download);
            var other = new RequiredModuleReference("Example", moduleVersion: "1.0");
            Assert.Throws<IOException>(() => scope.Copy(other, ModuleSaveTool.Auto, output.FullName, root =>
            {
                roots.Add(root);
                throw new IOException("interrupted");
            }));
            Assert.False(Directory.Exists(roots.Last()));
            scope.Copy(other, ModuleSaveTool.Auto, output.FullName, Download);
            Assert.Equal(4, roots.Count);
        }
        finally
        {
            output.Delete(true);
        }
        Assert.All(roots, root => Assert.False(Directory.Exists(root)));
    }
}
