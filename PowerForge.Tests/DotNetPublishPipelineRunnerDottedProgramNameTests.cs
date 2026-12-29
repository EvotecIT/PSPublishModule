using System.IO.Compression;

namespace PowerForge.Tests;

public sealed class DotNetPublishPipelineRunnerDottedProgramNameTests
{
    private const int ExecutableFileAttributes = unchecked((int)0x81ED0000u);

    [Theory]
    [InlineData("linux-x64", null, "My.Tool")]
    [InlineData("linux-x64", "mytool", "mytool")]
    [InlineData("linux-x64", "my.renamed.tool", "my.renamed.tool")]
    [InlineData("osx-arm64", null, "My.Tool")]
    [InlineData("osx-arm64", "mytool", "mytool")]
    [InlineData("osx-arm64", "my.renamed.tool", "my.renamed.tool")]
    public void Publish_FindsDottedProgramForRenameAndArchivePermissions(
        string runtime,
        string? renameTo,
        string expectedName)
    {
        string root = CreateTempRoot();
        try
        {
            string[] companions = ["My.Tool.deps.json", "My.Tool.dll", "My.Tool.runtimeconfig.json"];
            DotNetPublishResult result = Publish(root, runtime, renameTo, ["My.Tool", .. companions]);

            Assert.True(result.Succeeded, result.ErrorMessage);
            DotNetPublishArtefactResult artefact = Assert.Single(result.Artefacts);
            using ZipArchive archive = ZipFile.OpenRead(artefact.ZipPath!);
            Assert.Equal(
                companions.Append(expectedName).OrderBy(name => name, StringComparer.Ordinal),
                archive.Entries.Select(entry => entry.FullName).OrderBy(name => name, StringComparer.Ordinal));
            Assert.Equal(ExecutableFileAttributes, archive.GetEntry(expectedName)!.ExternalAttributes);
            Assert.All(companions, name =>
                Assert.NotEqual(ExecutableFileAttributes, archive.GetEntry(name)!.ExternalAttributes));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData("linux-x64")]
    [InlineData("osx-arm64")]
    public void Publish_FailsWhenRenameToHasNoMatchingProgram(string runtime)
    {
        string root = CreateTempRoot();
        try
        {
            DotNetPublishResult result = Publish(root, runtime, "mytool", ["My.Tool.dll", "My.Tool.json", "My.Other"]);

            Assert.False(result.Succeeded);
            Assert.Contains("RenameTo", result.ErrorMessage);
            Assert.Contains("My.Tool", result.ErrorMessage);
            Assert.Contains("ExecutableIdentity", result.ErrorMessage);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData("My.Tool", "My.Tool")]
    [InlineData("My.Tool.exe", "My.Tool")]
    [InlineData("My.Tool.dll", "My.Tool")]
    [InlineData("My.Tool.json", "My.Tool.json")]
    public void ResolvePortableExecutableIdentity_StripsOnlyProgramExtensions(string fileName, string expected)
    {
        Assert.Equal(expected, DotNetPublishPipelineRunner.ResolvePortableExecutableIdentity(
            productName: null,
            internalName: null,
            originalFileName: null,
            executablePath: Path.Combine("Artifacts", fileName)));
    }

    private static DotNetPublishResult Publish(string root, string runtime, string? renameTo, string[] publishedFiles)
    {
        string projectPath = Path.Combine(root, "My.Tool.csproj");
        File.WriteAllText(projectPath, "<Project Sdk=\"Microsoft.NET.Sdk\" />");
        var plan = new DotNetPublishPlan
        {
            ProjectRoot = root,
            Targets =
            [
                new DotNetPublishTargetPlan
                {
                    Name = "tool",
                    ProjectPath = projectPath,
                    ExecutableIdentities =
                        DotNetPublishPipelineRunner.ResolvePortableExecutableIdentities(projectPath, configuredIdentity: null),
                    Publish = new DotNetPublishPublishOptions
                    {
                        Framework = "net10.0",
                        Runtimes = [runtime],
                        Style = DotNetPublishStyle.PortableCompat,
                        OutputPath = Path.Combine("Artifacts", "tool"),
                        RenameTo = renameTo,
                        Zip = true
                    }
                }
            ],
            Steps =
            [
                new DotNetPublishStep
                {
                    Key = "publish",
                    Kind = DotNetPublishStepKind.Publish,
                    TargetName = "tool",
                    Framework = "net10.0",
                    Runtime = runtime,
                    Style = DotNetPublishStyle.PortableCompat
                }
            ]
        };
        var runner = new DotNetPublishPipelineRunner(new NullLogger(), new PublishingProcessRunner(publishedFiles));
        return runner.Run(plan, progress: null);
    }

    private static string CreateTempRoot() =>
        Directory.CreateDirectory(
            Path.Combine(Path.GetTempPath(), "PowerForge.Tests", Guid.NewGuid().ToString("N"))).FullName;

    /// <summary>Stands in for <c>dotnet publish</c> by writing the files to its output folder.</summary>
    private sealed class PublishingProcessRunner(string[] publishedFiles) : IProcessRunner
    {
        public Task<ProcessRunResult> RunAsync(ProcessRunRequest request, CancellationToken cancellationToken = default)
        {
            string[] arguments = request.Arguments.ToArray();
            int output = Array.IndexOf(arguments, "--output");
            if (output >= 0)
            {
                foreach (string file in publishedFiles)
                    File.WriteAllText(Path.Combine(arguments[output + 1], file), file);
            }
            return Task.FromResult(
                new ProcessRunResult(0, string.Empty, string.Empty, request.FileName, TimeSpan.Zero, timedOut: false));
        }
    }
}
