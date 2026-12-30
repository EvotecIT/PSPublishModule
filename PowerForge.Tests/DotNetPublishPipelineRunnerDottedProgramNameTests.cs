using System.Diagnostics;
using System.IO.Compression;
using System.Text.Json;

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
            Assert.Equal(Path.Combine(artefact.OutputDir, expectedName), artefact.ExePath);
            Assert.Equal(new FileInfo(artefact.ExePath!).Length, artefact.ExeBytes);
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
    [InlineData("linux-x64", "mytool")]
    [InlineData("linux-x64", "my.renamed.tool")]
    [InlineData("osx-arm64", "mytool")]
    [InlineData("osx-arm64", "my.renamed.tool")]
    public void Publish_UsesRenamedProgramWhenTheOldNameIsStillInTheOutput(string runtime, string renameTo)
    {
        string root = CreateTempRoot();
        try
        {
            string output = Directory.CreateDirectory(Path.Combine(root, "Artifacts", "tool")).FullName;
            File.WriteAllText(Path.Combine(output, "My.Tool"), "left by an earlier publish");

            DotNetPublishResult result = Publish(root, runtime, renameTo, ["My.Tool"], clearOutput: false);

            Assert.True(result.Succeeded, result.ErrorMessage);
            DotNetPublishArtefactResult artefact = Assert.Single(result.Artefacts);
            Assert.Equal(Path.Combine(output, renameTo), artefact.ExePath);
            using ZipArchive archive = ZipFile.OpenRead(artefact.ZipPath!);
            Assert.Equal(ExecutableFileAttributes, archive.GetEntry(renameTo)!.ExternalAttributes);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData("linux-x64", "mytool")]
    [InlineData("linux-x64", "my.renamed.tool")]
    [InlineData("osx-arm64", "mytool")]
    [InlineData("osx-arm64", "my.renamed.tool")]
    public void BuildBundle_ReportsRenamedProgram(string runtime, string renameTo)
    {
        string root = CreateTempRoot();
        try
        {
            string publishDir = Directory.CreateDirectory(Path.Combine(root, "publish")).FullName;
            File.WriteAllText(Path.Combine(publishDir, renameTo), "program");
            File.WriteAllText(Path.Combine(publishDir, "My.Tool.dll"), "library");
            var plan = new DotNetPublishPlan
            {
                ProjectRoot = root,
                Targets =
                [
                    new DotNetPublishTargetPlan
                    {
                        Name = "tool",
                        ExecutableIdentities = ["My.Tool"],
                        Publish = new DotNetPublishPublishOptions { RenameTo = renameTo }
                    }
                ],
                Bundles = [new DotNetPublishBundlePlan { Id = "portable", PrepareFromTarget = "tool", Zip = true }]
            };
            var source = new DotNetPublishArtefactResult
            {
                Category = DotNetPublishArtefactCategory.Publish,
                Target = "tool",
                Framework = "net10.0",
                Runtime = runtime,
                Style = DotNetPublishStyle.PortableCompat,
                OutputDir = publishDir,
                PublishDir = publishDir
            };
            string bundleDir = Path.Combine(root, "bundle");

            DotNetPublishArtefactResult bundle = new DotNetPublishPipelineRunner(new NullLogger()).BuildBundle(
                plan,
                [source],
                new DotNetPublishStep
                {
                    Key = "bundle",
                    Kind = DotNetPublishStepKind.Bundle,
                    BundleId = "portable",
                    TargetName = "tool",
                    Framework = "net10.0",
                    Runtime = runtime,
                    Style = DotNetPublishStyle.PortableCompat,
                    BundleOutputPath = bundleDir,
                    BundleZipPath = Path.Combine(root, "bundle.zip")
                });

            Assert.Equal(Path.Combine(bundleDir, renameTo), bundle.ExePath);
            Assert.NotNull(bundle.ExeBytes);
            using ZipArchive archive = ZipFile.OpenRead(bundle.ZipPath!);
            Assert.Equal(ExecutableFileAttributes, archive.GetEntry(renameTo)!.ExternalAttributes);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData("mytool", true)]
    [InlineData("my.renamed.tool", false)]
    public void Publish_FinalizesSignedWindowsProgramAfterRename(string renameTo, bool zip)
    {
        if (!DotNetPublishPaths.IsWindows()) return;
        string root = CreateTempRoot();
        try
        {
            InitializeRepository(root);
            string signTool = Path.Combine(root, "Artifacts", "signtool.exe");
            Directory.CreateDirectory(Path.GetDirectoryName(signTool)!);
            File.WriteAllText(signTool, "never started: every file already counts as signed");

            DotNetPublishResult result = Publish(
                root,
                "win-x64",
                renameTo,
                ["PowerForge.Tests.exe"],
                zip: zip,
                sign: new DotNetPublishSignOptions { Enabled = true, ToolPath = signTool, SubjectName = "CN=Publisher" },
                configuredIdentity: "PowerForge.Tests",
                sourceFile: typeof(DotNetPublishPipelineRunnerDottedProgramNameTests).Assembly.Location);

            Assert.True(result.Succeeded, result.ErrorMessage);
            DotNetPublishArtefactResult artefact = Assert.Single(result.Artefacts);
            Assert.Equal(Path.Combine(artefact.OutputDir, renameTo + ".exe"), artefact.ExePath);
            PowerForgePortablePayloadInventory inventory = JsonSerializer.Deserialize<PowerForgePortablePayloadInventory>(
                File.ReadAllBytes(artefact.EvidencePaths[0]))!;
            Assert.Equal(renameTo + ".exe", inventory.ExecutablePath);
            Assert.Equal("PowerForge.Tests", inventory.ExecutableIdentity);
        }
        finally
        {
            DeleteRepository(root);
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
    [InlineData("linux-x64")]
    [InlineData("osx-arm64")]
    public void Publish_FailsWhenProgramCannotBeRenamed(string runtime)
    {
        string root = CreateTempRoot();
        try
        {
            // A folder with the wanted name blocks the rename on every operating system.
            Directory.CreateDirectory(Path.Combine(root, "Artifacts", "tool", "mytool"));

            DotNetPublishResult result = Publish(root, runtime, "mytool", ["My.Tool"], useStaging: false);

            Assert.False(result.Succeeded);
            Assert.Contains("could not rename 'My.Tool' to 'mytool'", result.ErrorMessage);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("config/appsettings.json", false)]
    public void Publish_PutsPreservedStateBackWhenRenameFails(string? destinationPath, bool overwrite)
    {
        string root = CreateTempRoot();
        try
        {
            string output = Directory.CreateDirectory(Path.Combine(root, "Artifacts", "tool")).FullName;
            string settings = Path.Combine(output, "appsettings.json");
            File.WriteAllText(settings, "customized");

            DotNetPublishResult result = Publish(
                root, "linux-x64", "mytool", ["appsettings.json"], useStaging: false,
                state: PreserveSettings(destinationPath, overwrite));

            Assert.False(result.Succeeded);
            Assert.Contains("has no program matching", result.ErrorMessage);
            Assert.Equal("customized", File.ReadAllText(settings));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Publish_ReportsPublishErrorAndKeepsBackupWhenStateCannotBePutBack()
    {
        string root = CreateTempRoot();
        try
        {
            string output = Directory.CreateDirectory(Path.Combine(root, "Artifacts", "tool")).FullName;
            File.WriteAllText(Path.Combine(output, "appsettings.json"), "customized");

            // The published output has a folder where the preserved file belongs.
            DotNetPublishResult result = Publish(
                root, "linux-x64", "mytool", ["appsettings.json/"], useStaging: false,
                state: PreserveSettings(destinationPath: null, overwrite: true));

            Assert.False(result.Succeeded);
            Assert.Contains("has no program matching", result.ErrorMessage);
            Assert.Equal("customized", File.ReadAllText(Path.Combine(root, "Artifacts", "state", "appsettings.json")));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData("a.json", "a.json", "shared.json", "shared.json")]
    [InlineData("data", "data/a.json", "keep", "keep/b.json")]
    public void Publish_PutsEachStateSourceBackWhenRulesShareStorage(
        string firstSource, string firstFile, string firstDestination, string secondDestination)
    {
        string root = CreateTempRoot();
        try
        {
            string output = Path.Combine(root, "Artifacts", "tool");
            string first = Path.Combine(output, firstFile);
            string second = Path.Combine(output, "b.json");
            Directory.CreateDirectory(Path.GetDirectoryName(first)!);
            File.WriteAllText(first, "customized a");
            File.WriteAllText(second, "customized b");

            DotNetPublishResult result = Publish(
                root, "linux-x64", "mytool", ["b.json"], useStaging: false,
                state: Preserve((firstSource, firstDestination, true), ("b.json", secondDestination, true)));

            Assert.False(result.Succeeded);
            Assert.Contains("has no program matching", result.ErrorMessage);
            Assert.Equal("customized a", File.ReadAllText(first));
            Assert.Equal("customized b", File.ReadAllText(second));
            Assert.False(File.Exists(Path.Combine(output, "data", "b.json")));
            Assert.Empty(Directory.GetDirectories(Path.Combine(root, "Artifacts"), "*.rollback-*"));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Publish_StillAcceptsStateRulesThatShareStorage()
    {
        string root = CreateTempRoot();
        try
        {
            string output = Directory.CreateDirectory(Path.Combine(root, "Artifacts", "tool")).FullName;
            File.WriteAllText(Path.Combine(output, "a.json"), "customized a");
            File.WriteAllText(Path.Combine(output, "b.json"), "customized b");

            DotNetPublishResult result = Publish(
                root, "linux-x64", "mytool", ["My.Tool"],
                state: Preserve(("a.json", "shared.json", true), ("b.json", "shared.json", true)));

            Assert.True(result.Succeeded, result.ErrorMessage);
            Assert.Equal("customized b", File.ReadAllText(Path.Combine(output, "shared.json")));
            Assert.Empty(Directory.GetDirectories(Path.Combine(root, "Artifacts"), "*.rollback-*"));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Publish_KeepsSeparateStateCopiesWhenRestoreOnlyWarns()
    {
        string root = CreateTempRoot();
        try
        {
            string output = Directory.CreateDirectory(Path.Combine(root, "Artifacts", "tool")).FullName;
            File.WriteAllText(Path.Combine(output, "a.json"), "customized a");
            File.WriteAllText(Path.Combine(output, "b.json"), "customized b");
            var logger = new WarningLogger();

            // The published output has a folder where the restored file belongs.
            DotNetPublishResult result = Publish(
                root, "linux-x64", "mytool", ["My.Tool", "shared.json/"],
                state: Preserve(("a.json", "shared.json", true), ("b.json", "shared.json", true)),
                logger: logger);

            Assert.True(result.Succeeded, result.ErrorMessage);
            string copies = Assert.Single(Directory.GetDirectories(Path.Combine(root, "Artifacts"), "*.rollback-*"));
            string copy = Path.Combine(copies, "0");
            Assert.Equal("customized a", File.ReadAllText(copy));
            Assert.Contains(logger.Warnings, warning => warning.Contains(copy));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Publish_PutsRemainingStateBackWhenLoggingThrows()
    {
        string root = CreateTempRoot();
        try
        {
            string output = Directory.CreateDirectory(Path.Combine(root, "Artifacts", "tool")).FullName;
            File.WriteAllText(Path.Combine(output, "a.json"), "customized a");
            File.WriteAllText(Path.Combine(output, "b.json"), "customized b");

            DotNetPublishResult result = Publish(
                root, "linux-x64", "mytool", ["a.json/", "b.json"], useStaging: false,
                state: Preserve(("a.json", null, true), ("b.json", null, true)),
                logger: new ThrowingLogger());

            Assert.False(result.Succeeded);
            Assert.Contains("has no program matching", result.ErrorMessage);
            Assert.Equal("customized b", File.ReadAllText(Path.Combine(output, "b.json")));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData("linux-x64", true)]
    [InlineData("linux-x64", false)]
    [InlineData("osx-arm64", true)]
    [InlineData("osx-arm64", false)]
    public void Publish_AppliesRenameThatChangesOnlyCase(string runtime, bool useStaging)
    {
        string root = CreateTempRoot();
        try
        {
            DotNetPublishResult result = Publish(root, runtime, "my.tool", ["My.Tool"], useStaging: useStaging);

            Assert.True(result.Succeeded, result.ErrorMessage);
            DotNetPublishArtefactResult artefact = Assert.Single(result.Artefacts);
            Assert.Equal("my.tool", Path.GetFileName(Assert.Single(Directory.GetFiles(artefact.OutputDir))));
            Assert.Equal(Path.Combine(artefact.OutputDir, "my.tool"), artefact.ExePath);
            Assert.Equal("My.Tool", File.ReadAllText(artefact.ExePath!));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Publish_FailsWhenEarlierRenamedProgramCannotBeToldApart()
    {
        string root = CreateTempRoot();
        try
        {
            // The product name is also the new name, but the assembly is called App.
            DotNetPublishResult PublishApp() => Publish(
                root, "win-x64", "PowerForge.Tests", ["App.exe"], zip: false, useStaging: false,
                configuredIdentity: "PowerForge.Tests",
                sourceFile: typeof(DotNetPublishPipelineRunnerDottedProgramNameTests).Assembly.Location);
            DotNetPublishResult first = PublishApp();
            Assert.True(first.Succeeded, first.ErrorMessage);

            DotNetPublishResult second = PublishApp();

            Assert.False(second.Succeeded);
            Assert.Contains("App.exe", second.ErrorMessage);
            Assert.Contains("PowerForge.Tests.exe", second.ErrorMessage);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void BuildBundle_ReportsPrimaryProgramWhenIncludedProgramHasTheSameName()
    {
        string root = CreateTempRoot();
        try
        {
            DotNetPublishArtefactResult CreateSource(string runtime)
            {
                string directory = Directory.CreateDirectory(Path.Combine(root, "publish", runtime)).FullName;
                File.WriteAllText(Path.Combine(directory, "mytool"), runtime);
                return new DotNetPublishArtefactResult
                {
                    Category = DotNetPublishArtefactCategory.Publish,
                    Target = "tool",
                    Framework = "net10.0",
                    Runtime = runtime,
                    Style = DotNetPublishStyle.PortableCompat,
                    OutputDir = directory,
                    PublishDir = directory
                };
            }
            var plan = new DotNetPublishPlan
            {
                ProjectRoot = root,
                Targets =
                [
                    new DotNetPublishTargetPlan
                    {
                        Name = "tool",
                        ExecutableIdentities = ["My.Tool"],
                        Publish = new DotNetPublishPublishOptions { RenameTo = "mytool" }
                    }
                ],
                Bundles =
                [
                    new DotNetPublishBundlePlan
                    {
                        Id = "portable",
                        PrepareFromTarget = "tool",
                        Includes =
                        [
                            new DotNetPublishBundleIncludePlan
                            {
                                Target = "tool", Runtime = "linux-arm64", Subdirectory = "arm64", Required = true
                            }
                        ]
                    }
                ]
            };
            string bundleDir = Path.Combine(root, "bundle");

            DotNetPublishArtefactResult bundle = new DotNetPublishPipelineRunner(new NullLogger()).BuildBundle(
                plan,
                [CreateSource("linux-x64"), CreateSource("linux-arm64")],
                new DotNetPublishStep
                {
                    Key = "bundle",
                    Kind = DotNetPublishStepKind.Bundle,
                    BundleId = "portable",
                    TargetName = "tool",
                    Framework = "net10.0",
                    Runtime = "linux-x64",
                    Style = DotNetPublishStyle.PortableCompat,
                    BundleOutputPath = bundleDir
                });

            Assert.True(File.Exists(Path.Combine(bundleDir, "arm64", "mytool")));
            Assert.Equal(Path.Combine(bundleDir, "mytool"), bundle.ExePath);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData("sub/tool")]
    [InlineData("sub\\tool")]
    [InlineData("../tool.exe")]
    public void Plan_RejectsRenameToWithFolder(string renameTo)
    {
        string root = CreateTempRoot();
        try
        {
            File.WriteAllText(Path.Combine(root, "My.Tool.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk\" />");
            var spec = new DotNetPublishSpec
            {
                DotNet = new DotNetPublishDotNetOptions { ProjectRoot = root },
                Targets =
                [
                    new DotNetPublishTarget
                    {
                        Name = "tool",
                        ProjectPath = "My.Tool.csproj",
                        Publish = new DotNetPublishPublishOptions
                        {
                            Framework = "net10.0",
                            Runtimes = ["linux-x64"],
                            RenameTo = renameTo
                        }
                    }
                ]
            };

            ArgumentException error = Assert.Throws<ArgumentException>(
                () => new DotNetPublishPipelineRunner(new NullLogger()).Plan(spec, null));

            Assert.Contains("RenameTo", error.Message);
            Assert.Contains(renameTo, error.Message);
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

    private static DotNetPublishStatePreservationOptions PreserveSettings(string? destinationPath, bool overwrite) =>
        Preserve(("appsettings.json", destinationPath, overwrite));

    private static DotNetPublishStatePreservationOptions Preserve(
        params (string Source, string? Destination, bool Overwrite)[] rules) => new()
    {
        Enabled = true,
        StoragePath = "Artifacts/state",
        Rules = rules
            .Select(rule => new DotNetPublishStateRule
            {
                SourcePath = rule.Source,
                DestinationPath = rule.Destination,
                Overwrite = rule.Overwrite
            })
            .ToArray()
    };

    private static DotNetPublishResult Publish(
        string root,
        string runtime,
        string? renameTo,
        string[] publishedFiles,
        bool clearOutput = true,
        bool zip = true,
        DotNetPublishSignOptions? sign = null,
        string? configuredIdentity = null,
        string? sourceFile = null,
        bool useStaging = true,
        DotNetPublishStatePreservationOptions? state = null,
        ILogger? logger = null)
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
                        DotNetPublishPipelineRunner.ResolvePortableExecutableIdentities(projectPath, configuredIdentity),
                    Publish = new DotNetPublishPublishOptions
                    {
                        Framework = "net10.0",
                        Runtimes = [runtime],
                        Style = DotNetPublishStyle.PortableCompat,
                        OutputPath = Path.Combine("Artifacts", "tool"),
                        RenameTo = renameTo,
                        UseStaging = useStaging,
                        State = state,
                        ClearOutput = clearOutput,
                        Sign = sign,
                        Zip = zip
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
        var runner = new DotNetPublishPipelineRunner(
            logger ?? new NullLogger(),
            new PublishingProcessRunner(publishedFiles, sourceFile),
            hasAuthenticodeSignature: _ => true,
            signPortableInventory: (_, _) => [1],
            signatureMatchesPublisher: (_, _) => true,
            readAuthenticodeSignature: _ => new DotNetPublishReleaseArtifactVerifier.AuthenticodeResult(
                true, 0, "CN=Publisher", new string('A', 40)));
        return runner.Run(plan, progress: null);
    }

    private static string CreateTempRoot() =>
        Directory.CreateDirectory(
            Path.Combine(Path.GetTempPath(), "PowerForge.Tests", Guid.NewGuid().ToString("N"))).FullName;

    private static void InitializeRepository(string root)
    {
        File.WriteAllText(Path.Combine(root, "My.Tool.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk\" />");
        File.WriteAllText(Path.Combine(root, ".gitignore"), "Artifacts/\n");
        RunGit(root, "init", "--quiet");
        RunGit(root, "add", ".");
        RunGit(root, "-c", "user.name=PowerForge Tests", "-c", "user.email=powerforge-tests@example.invalid",
            "-c", "commit.gpgsign=false", "commit", "--quiet", "-m", "source");
    }

    private static void RunGit(string root, params string[] arguments)
    {
        var startInfo = new ProcessStartInfo("git") { WorkingDirectory = root, UseShellExecute = false };
        foreach (string argument in arguments)
            startInfo.ArgumentList.Add(argument);
        using Process process = Process.Start(startInfo)!;
        process.WaitForExit();
        Assert.Equal(0, process.ExitCode);
    }

    private static void DeleteRepository(string root)
    {
        // Git marks its object files read-only, which blocks deletion on Windows.
        foreach (string file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
            File.SetAttributes(file, FileAttributes.Normal);
        Directory.Delete(root, recursive: true);
    }

    private sealed class WarningLogger : ILogger
    {
        public List<string> Warnings { get; } = [];
        public bool IsVerbose => false;
        public void Info(string message) { }
        public void Success(string message) { }
        public void Verbose(string message) { }
        public void Warn(string message) => Warnings.Add(message);
        public void Error(string message) { }
    }

    /// <summary>Throws like the PowerShell logger does under <c>-ErrorAction Stop</c>.</summary>
    private sealed class ThrowingLogger : ILogger
    {
        public bool IsVerbose => false;
        public void Info(string message) { }
        public void Success(string message) { }
        public void Verbose(string message) { }
        public void Warn(string message) => ThrowForRollback(message);
        public void Error(string message) => ThrowForRollback(message);

        private static void ThrowForRollback(string message)
        {
            if (message.Contains("could not be put back"))
                throw new InvalidOperationException("logger stopped");
        }
    }

    /// <summary>Stands in for <c>dotnet publish</c> by writing the files to its output folder.</summary>
    private sealed class PublishingProcessRunner(string[] publishedFiles, string? sourceFile) : IProcessRunner
    {
        public Task<ProcessRunResult> RunAsync(ProcessRunRequest request, CancellationToken cancellationToken = default)
        {
            string[] arguments = request.Arguments.ToArray();
            int output = Array.IndexOf(arguments, "--output");
            if (output >= 0)
            {
                foreach (string file in publishedFiles)
                {
                    string path = Path.Combine(arguments[output + 1], file);
                    if (file.EndsWith('/'))
                    {
                        File.Delete(path.TrimEnd('/'));
                        Directory.CreateDirectory(path);
                    }
                    else if (sourceFile is null)
                        File.WriteAllText(path, file);
                    else
                        File.Copy(sourceFile, path);
                }
            }
            return Task.FromResult(
                new ProcessRunResult(0, string.Empty, string.Empty, request.FileName, TimeSpan.Zero, timedOut: false));
        }
    }
}
