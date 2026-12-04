using PowerForge;

public sealed class ModuleLoaderPackageReferenceTests
{
    [Fact]
    public void Apply_AddsADevelopmentReferenceBeforeTheProjectEnd()
    {
        const string project = "<Project Sdk=\"Microsoft.NET.Sdk\">\r\n  <PropertyGroup>\r\n    <TargetFramework>net8.0</TargetFramework>\r\n  </PropertyGroup>\r\n</Project>\r\n";

        var updated = ModuleLoaderPackageReference.Apply(project, "3.0.199", centralPackageVersions: false, out var message);

        Assert.Contains("<PackageReference Include=\"PowerForge.ModuleLoader\" Version=\"3.0.199\" PrivateAssets=\"all\" />", updated);
        Assert.EndsWith("  </ItemGroup>\r\n</Project>\r\n", updated);
        Assert.DoesNotContain("\n\n", updated.Replace("\r\n", "\n"));
        Assert.StartsWith("Added", message);
    }

    [Theory]
    [InlineData("3.0.198", "3.0.199", "Updated")]
    [InlineData("3.0.199", "3.0.199", "PowerForge.ModuleLoader 3.0.199 is already")]
    [InlineData("3.0.198", "3.0.199", "Updated", '\'')]
    public void Apply_KeepsAnInlineVersionInStep(string current, string version, string expectedMessage, char quote = '"')
    {
        var project = $"<Project>\n  <ItemGroup>\n    <PackageReference Include={quote}PowerForge.ModuleLoader{quote} Version={quote}{current}{quote} PrivateAssets=\"all\" />\n  </ItemGroup>\n</Project>\n";

        var updated = ModuleLoaderPackageReference.Apply(project, version, centralPackageVersions: false, out var message);

        Assert.Equal(project.Replace(current, version), updated);
        Assert.StartsWith(expectedMessage, message);
    }

    [Theory]
    [InlineData("<PackageReference Include=\"PowerForge.ModuleLoader\" Version=\"$(LoaderVersion)\" />", false)]
    [InlineData("<PackageReference Include=\"PowerForge.ModuleLoader\" />", true)]
    [InlineData("", true)]
    public void Apply_LeavesProjectManagedVersionsAlone(string reference, bool centralPackageVersions)
    {
        var project = $"<Project>\n  <ItemGroup>\n    {reference}\n  </ItemGroup>\n</Project>\n";

        var updated = ModuleLoaderPackageReference.Apply(project, "3.0.199", centralPackageVersions, out var message);

        Assert.Equal(project, updated);
        Assert.Contains("3.0.199", message);
    }

    [Fact]
    public void Apply_IgnoresACommentedOutReference()
    {
        const string project = "<Project>\n  <!-- <PackageReference Include=\"PowerForge.ModuleLoader\" Version=\"1.0.0\" /> -->\n</Project>\n";

        var updated = ModuleLoaderPackageReference.Apply(project, "3.0.199", centralPackageVersions: false, out var message);

        Assert.Contains("Version=\"1.0.0\" /> -->", updated);
        Assert.Contains("<PackageReference Include=\"PowerForge.ModuleLoader\" Version=\"3.0.199\" PrivateAssets=\"all\" />", updated);
        Assert.StartsWith("Added", message);
    }

    [Theory]
    [InlineData("<Project><PropertyGroup><ManagePackageVersionsCentrally Condition=\"'$(CI)' != ''\">true</ManagePackageVersionsCentrally></PropertyGroup></Project>")]
    [InlineData("<Project><Import Project=\"$([MSBuild]::GetPathOfFileAbove(Directory.Packages.props, $(MSBuildThisFileDirectory)..))\" /></Project>")]
    [InlineData("<Project><ItemGroup><PackageVersion Include=\"Other\" Version=\"1.0.0\" /></ItemGroup></Project>")]
    public void Ensure_LeavesPossiblyCentralProjectsAlone(string packagesProps)
    {
        var root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "pf-loader-central-" + Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            File.WriteAllText(Path.Combine(root, "Directory.Packages.props"), packagesProps);
            var path = Path.Combine(root, "Module.csproj");
            const string project = "<Project>\n</Project>\n";
            File.WriteAllText(path, project);

            ModuleLoaderPackageReference.Ensure(path, "3.0.199");

            Assert.Equal(project, File.ReadAllText(path));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Ensure_PreservesTheByteOrderMark()
    {
        var path = Path.Combine(Path.GetTempPath(), "pf-loader-reference-" + Guid.NewGuid().ToString("N") + ".csproj");
        try
        {
            File.WriteAllText(path, "<Project>\n</Project>\n", new System.Text.UTF8Encoding(true));

            ModuleLoaderPackageReference.Ensure(path, "3.0.199");

            var bytes = File.ReadAllBytes(path);
            Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, bytes.Take(3).ToArray());
            Assert.Contains("PowerForge.ModuleLoader", File.ReadAllText(path));
        }
        finally
        {
            File.Delete(path);
        }
    }
}
