using System.Text.Json;

namespace PowerForge.Tests;

public sealed class PowerForgeReleaseConfigScaffoldServicePathTests
{
    [Theory]
    [InlineData("project.build.json", "..", "../plans/release.json")]
    [InlineData(".powerforge/project.build.json", "..", "../.powerforge/plans/release.json")]
    public void Generate_rebases_embedded_package_paths_to_the_release_config(
        string packageConfigRelativePath,
        string expectedRootPath,
        string expectedPlanPath)
    {
        var root = Directory.CreateDirectory(Path.Combine(
            Path.GetTempPath(),
            "pf-release-scaffold-rebase-" + Guid.NewGuid().ToString("N")));
        try
        {
            var packageConfig = Path.Combine(
                root.FullName,
                packageConfigRelativePath.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(packageConfig)!);
            File.WriteAllText(
                packageConfig,
                """
                {
                  "RootPath": "..",
                  "PlanOutputPath": "plans/release.json",
                  "PublishApiKeyFilePath": "secrets/nuget.txt",
                  "Build": true
                }
                """.Replace(
                    "\"RootPath\": \"..\"",
                    packageConfigRelativePath.StartsWith(".powerforge/", StringComparison.Ordinal)
                        ? "\"RootPath\": \"..\""
                        : "\"RootPath\": \".\""));

            var result = new PowerForgeReleaseConfigScaffoldService().Generate(
                new PowerForgeReleaseConfigScaffoldRequest
                {
                    ProjectRoot = root.FullName,
                    WorkingDirectory = root.FullName,
                    PackagesConfigPath = packageConfigRelativePath,
                    SkipTools = true
                });

            using var release = JsonDocument.Parse(File.ReadAllText(result.ConfigPath));
            var packages = release.RootElement.GetProperty("Packages");
            Assert.Equal(expectedRootPath, packages.GetProperty("RootPath").GetString());
            Assert.Equal(expectedPlanPath, packages.GetProperty("PlanOutputPath").GetString());
            Assert.Equal(
                packageConfigRelativePath.StartsWith(".powerforge/", StringComparison.Ordinal)
                    ? "../.powerforge/secrets/nuget.txt"
                    : "../secrets/nuget.txt",
                packages.GetProperty("PublishApiKeyFilePath").GetString());
        }
        finally
        {
            try { root.Delete(recursive: true); } catch { }
        }
    }

    [Fact]
    public void ResolveOutputPath_accepts_folder_names_starting_with_dots_but_rejects_parent_escape()
    {
        var root = Directory.CreateDirectory(Path.Combine(
            Path.GetTempPath(),
            "pf-release-scaffold-dots-" + Guid.NewGuid().ToString("N")));
        try
        {
            var service = new PowerForgeReleaseConfigScaffoldService();

            var insideRoot = service.ResolveOutputPath(new PowerForgeReleaseConfigScaffoldRequest
            {
                ProjectRoot = root.FullName,
                OutputPath = Path.Combine("..config", "release.json")
            });
            var escape = Assert.Throws<InvalidOperationException>(() => service.ResolveOutputPath(
                new PowerForgeReleaseConfigScaffoldRequest
                {
                    ProjectRoot = root.FullName,
                    OutputPath = Path.Combine("..", "release.json")
                }));

            Assert.Equal(Path.Combine(root.FullName, "..config", "release.json"), insideRoot);
            Assert.Contains("must stay within project root", escape.Message, StringComparison.Ordinal);
        }
        finally
        {
            try { root.Delete(recursive: true); } catch { }
        }
    }
}
