using System.IO.Compression;
using System.Text.Json;

namespace PowerForge.Tests;

public sealed class DotNetPublishComponentsTests : IDisposable
{
    private readonly string _root = Directory.CreateDirectory(
        Path.Combine(Path.GetTempPath(), "PowerForge.Tests", Guid.NewGuid().ToString("N"))).FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public void Publish_PacksComponentListAndLicensesOfThePackagesInTheProgram()
    {
        WriteRestore();
        AddPackage("With.Text/1.2.0", "MIT", ("LICENSE.md", "With.Text terms"), ("THIRD-PARTY-NOTICES.txt", "Borrowed parts"));
        AddPackage("Without.Text/2.0.0", "MIT", ("README.md", "Read me"));
        AddPackage("Notices.Only/3.0.0", null, ("NOTICE.txt", "Borrowed parts"));
        AddPackage("Build.Only/4.0.0", "MIT");
        AddPackage("microsoft.netcore.app.runtime.nativeaot.win-x64/10.0.1", "MIT", ("LICENSE.TXT", "Runtime terms"));
        File.WriteAllText(Path.Combine(_root, "mit.txt"), "Permission is hereby granted");
        File.WriteAllText(Path.Combine(_root, "notices-only.txt"), "Notices.Only terms");

        DotNetPublishResult result = Publish(new Dictionary<string, string>
        {
            ["MIT"] = "mit.txt",
            ["Notices.Only"] = "notices-only.txt"
        });

        Assert.True(result.Succeeded, result.ErrorMessage);
        using ZipArchive archive = ZipFile.OpenRead(Assert.Single(result.Artefacts).ZipPath!);
        Assert.Equal("With.Text terms", Read(archive, "licenses/With.Text/LICENSE.md"));
        Assert.Equal("Borrowed parts", Read(archive, "licenses/With.Text/THIRD-PARTY-NOTICES.txt"));
        Assert.Equal("Copyright Without.Text\n\nPermission is hereby granted", Read(archive, "licenses/Without.Text/LICENSE.txt"));
        Assert.Equal("Notices.Only terms", Read(archive, "licenses/Notices.Only/LICENSE.txt"));
        Assert.Contains("Without.Text 2.0.0 (MIT)", Read(archive, "licenses/PACKAGES.md"));

        using JsonDocument list = JsonDocument.Parse(Read(archive, "mytool.cdx.json"));
        JsonElement program = list.RootElement.GetProperty("metadata").GetProperty("component");
        Assert.Equal("mytool", program.GetProperty("name").GetString());
        Assert.Equal("5.0.0", program.GetProperty("version").GetString());
        JsonElement[] components = list.RootElement.GetProperty("components").EnumerateArray().ToArray();
        Assert.Equal(
            ["My.Library", "microsoft.netcore.app.runtime.nativeaot.win-x64", "Notices.Only", "With.Text", "Without.Text"],
            components.Select(component => component.GetProperty("name").GetString()));
        JsonElement package = components.Single(component => component.GetProperty("name").GetString() == "With.Text");
        Assert.Equal("pkg:nuget/With.Text@1.2.0", package.GetProperty("purl").GetString());
        Assert.Equal("MIT", package.GetProperty("licenses")[0].GetProperty("expression").GetString());
        Assert.Equal("0102ff", package.GetProperty("hashes")[0].GetProperty("content").GetString());
    }

    [Fact]
    public void Publish_FailsWhenAPackageHasNoLicenseText()
    {
        WriteRestore();
        AddPackage("With.Text/1.2.0", "MIT", ("LICENSE", "With.Text terms"));
        AddPackage("Without.Text/2.0.0", "MIT", ("LICENSE", "Without.Text terms"));
        AddPackage("Notices.Only/3.0.0", null, ("NOTICE.txt", "Borrowed parts"));
        AddPackage("microsoft.netcore.app.runtime.nativeaot.win-x64/10.0.1", "MIT", ("LICENSE.TXT", "Runtime terms"));

        DotNetPublishResult result = Publish(licenseTexts: null);

        Assert.False(result.Succeeded);
        Assert.Contains("Notices.Only", result.ErrorMessage);
        Assert.Contains("LicenseTexts", result.ErrorMessage);
    }

    [Theory]
    [InlineData("net10.0-windows")]
    [InlineData("net10.0-windows7.0")]
    public void Publish_ListsTheDesktopRuntimeThatAReferencedProjectBrings(string restoredName)
    {
        WriteRestore(restoredName, """
            { "My.Controls/1.0.0": { "type": "project", "frameworkReferences": [ "Microsoft.WindowsDesktop.App.WPF" ] } }
            """, """
            "frameworkReferences": { "Microsoft.NETCore.App": {} },
            "downloadDependencies": [
              { "name": "Microsoft.AspNetCore.App.Runtime.win-x64", "version": "[10.0.1, 10.0.1]" },
              { "name": "Microsoft.NETCore.App.Runtime.win-x64", "version": "[10.0.1, 10.0.1]" },
              { "name": "Microsoft.WindowsDesktop.App.Runtime.win-x64", "version": "[10.0.1, 10.0.1]" }
            ]
            """, otherFramework: "net10.0");
        AddPackage("microsoft.netcore.app.runtime.win-x64/10.0.1", "MIT", ("LICENSE.TXT", "Runtime terms"));
        AddPackage("microsoft.windowsdesktop.app.runtime.win-x64/10.0.1", "MIT", ("LICENSE.TXT", "Desktop terms"));

        DotNetPublishResult result = Publish(licenseTexts: null, framework: "net10.0-windows", style: DotNetPublishStyle.Portable);

        Assert.Equal(
            ["My.Controls", "microsoft.netcore.app.runtime.win-x64", "microsoft.windowsdesktop.app.runtime.win-x64"],
            ComponentNames(result));
    }

    [Fact]
    public void Publish_ListsTheWebRuntimeOfANativeProgram()
    {
        WriteRestore("net10.0", "{}", """
            "frameworkReferences": { "Microsoft.AspNetCore.App": {}, "Microsoft.NETCore.App": {} },
            "downloadDependencies": [
              { "name": "Microsoft.AspNetCore.App.Runtime.win-x64", "version": "[10.0.1, 10.0.1]" },
              { "name": "Microsoft.NETCore.App.Runtime.NativeAOT.win-x64", "version": "[10.0.1, 10.0.1]" },
              { "name": "Microsoft.NETCore.App.Runtime.win-x64", "version": "[10.0.1, 10.0.1]" }
            ]
            """);
        AddPackage("microsoft.aspnetcore.app.runtime.win-x64/10.0.1", "MIT", ("LICENSE.TXT", "Web terms"));
        AddPackage("microsoft.netcore.app.runtime.nativeaot.win-x64/10.0.1", "MIT", ("LICENSE.TXT", "Runtime terms"));

        DotNetPublishResult result = Publish(licenseTexts: null);

        Assert.Equal(
            ["microsoft.aspnetcore.app.runtime.win-x64", "microsoft.netcore.app.runtime.nativeaot.win-x64"],
            ComponentNames(result));
        using ZipArchive archive = ZipFile.OpenRead(Assert.Single(result.Artefacts).ZipPath!);
        Assert.Equal("Web terms", Read(archive, "licenses/microsoft.aspnetcore.app.runtime.win-x64/LICENSE.TXT"));
    }

    [Fact]
    public void Publish_CopiesTheLicenseFileThatAPackageDeclares()
    {
        WriteRestore();
        AddPackage("With.Text/1.2.0", "MIT", ("LICENSE", "With.Text terms"));
        AddPackage("Without.Text/2.0.0", "MIT", ("LICENSE", "Without.Text terms"));
        AddPackage("Notices.Only/3.0.0", null, ("NOTICE.txt", "Borrowed parts"), ("legal/EULA.txt", "Agreed terms"));
        string nuspec = Path.Combine(_root, "packages", "notices.only", "3.0.0", "package.nuspec");
        File.WriteAllText(nuspec, File.ReadAllText(nuspec).Replace(
            "</metadata>", "<license type=\"file\">legal/EULA.txt</license></metadata>"));
        AddPackage("microsoft.netcore.app.runtime.nativeaot.win-x64/10.0.1", "MIT", ("LICENSE.TXT", "Runtime terms"));

        DotNetPublishResult result = Publish(licenseTexts: null);

        Assert.True(result.Succeeded, result.ErrorMessage);
        using ZipArchive archive = ZipFile.OpenRead(Assert.Single(result.Artefacts).ZipPath!);
        Assert.Equal("Agreed terms", Read(archive, "licenses/Notices.Only/legal/EULA.txt"));
    }

    [Theory]
    [InlineData("true", false, false)]
    [InlineData("", false, true)]
    [InlineData("true", true, true)]
    public void Publish_PassesNativeAotUnlessOnlyTheProjectSetsIt(string projectValue, bool configured, bool passed)
    {
        var runner = new PublishingProcessRunner(projectValue);

        DotNetPublishResult result = Publish(licenseTexts: null, runner, components: false, configureNativeAot: configured);

        Assert.True(result.Succeeded, result.ErrorMessage);
        Assert.Equal(passed, runner.RestoreArguments.Contains("/p:PublishAot=true"));
        Assert.Equal(passed, runner.BuildArguments.Contains("/p:PublishAot=true"));
        Assert.Equal(passed, runner.PublishArguments.Contains("/p:PublishAot=true"));
    }

    [Theory]
    [InlineData("/p:Configuration=Release")]
    [InlineData("/p:RuntimeIdentifier=win-x64")]
    public void Restore_PassesNativeAotWhenTheProjectSetsItOnlyForValuesThatRestoreLacks(string condition)
    {
        var runner = new PublishingProcessRunner("true", condition);

        DotNetPublishResult result = Publish(licenseTexts: null, runner, components: false);

        Assert.True(result.Succeeded, result.ErrorMessage);
        Assert.Contains("/p:PublishAot=true", runner.RestoreArguments);
        Assert.DoesNotContain("/p:PublishAot=true", runner.BuildArguments);
        Assert.DoesNotContain("/p:PublishAot=true", runner.PublishArguments);
    }

    [Theory]
    [InlineData("../licenses")]
    [InlineData("licenses/../../other")]
    [InlineData("/licenses")]
    [InlineData(" /licenses")]
    public void Plan_RejectsPathsOutsideThePublishOutput(string path)
    {
        File.WriteAllText(Path.Combine(_root, "My.Tool.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk\" />");
        var spec = new DotNetPublishSpec
        {
            DotNet = new DotNetPublishDotNetOptions { ProjectRoot = _root },
            Targets =
            [
                new DotNetPublishTarget
                {
                    Name = "tool",
                    ProjectPath = "My.Tool.csproj",
                    Publish = new DotNetPublishPublishOptions
                    {
                        Framework = "net10.0",
                        Runtimes = ["win-x64"],
                        Components = new DotNetPublishComponentOptions { LicensesPath = path }
                    }
                }
            ]
        };

        ArgumentException error = Assert.Throws<ArgumentException>(
            () => new DotNetPublishPipelineRunner(new NullLogger()).Plan(spec, null));

        Assert.Contains(path, error.Message);
    }

    private void WriteRestore()
    {
        Directory.CreateDirectory(Path.Combine(_root, "obj"));
        File.WriteAllText(Path.Combine(_root, "obj", "project.assets.json"), """
            {
              "targets": {
                "net10.0": {},
                "net10.0/win-x64": {
                  "With.Text/1.2.0": { "type": "package", "runtime": { "lib/net10.0/With.Text.dll": {} } },
                  "Without.Text/2.0.0": { "type": "package", "native": { "runtimes/win-x64/native/x.dll": {} } },
                  "Notices.Only/3.0.0": { "type": "package", "runtime": { "lib/net10.0/Notices.Only.dll": {} } },
                  "Build.Only/4.0.0": { "type": "package", "compile": { "ref/b.dll": {} }, "runtime": { "lib/net10.0/_._": {} } },
                  "My.Library/5.0.0": { "type": "project", "runtime": { "bin/placeholder/My.Library.dll": {} } }
                }
              },
              "libraries": {
                "With.Text/1.2.0": { "path": "with.text/1.2.0" },
                "Without.Text/2.0.0": { "path": "without.text/2.0.0" },
                "Notices.Only/3.0.0": { "path": "notices.only/3.0.0" },
                "Build.Only/4.0.0": { "path": "build.only/4.0.0" }
              },
              "packageFolders": { PACKAGES: {} },
              "project": {
                "frameworks": {
                  "net10.0": {
                    "downloadDependencies": [
                      { "name": "Microsoft.NETCore.App.Runtime.NativeAOT.win-x64", "version": "[10.0.1, 10.0.1]" },
                      { "name": "Microsoft.NETCore.App.Runtime.NativeAOT.win-arm64", "version": "[10.0.1, 10.0.1]" }
                    ]
                  }
                }
              }
            }
            """.Replace("PACKAGES", JsonSerializer.Serialize(Path.Combine(_root, "packages"))));
    }

    private void WriteRestore(string framework, string libraries, string frameworkDetails, string? otherFramework = null)
    {
        string otherTarget = otherFramework is null ? string.Empty : $"\"{otherFramework}/win-x64\": {{}},";
        string otherDetails = otherFramework is null ? string.Empty : $"\"{otherFramework}\": {{}},";
        Directory.CreateDirectory(Path.Combine(_root, "obj"));
        File.WriteAllText(Path.Combine(_root, "obj", "project.assets.json"), $$"""
            {
              "targets": { {{otherTarget}} "{{framework}}/win-x64": {{libraries}} },
              "libraries": {},
              "packageFolders": { {{JsonSerializer.Serialize(Path.Combine(_root, "packages"))}}: {} },
              "project": { "frameworks": { {{otherDetails}} "{{framework}}": { {{frameworkDetails}} } } }
            }
            """);
    }

    private static string[] ComponentNames(DotNetPublishResult result)
    {
        Assert.True(result.Succeeded, result.ErrorMessage);
        using ZipArchive archive = ZipFile.OpenRead(Assert.Single(result.Artefacts).ZipPath!);
        using JsonDocument list = JsonDocument.Parse(Read(archive, "mytool.cdx.json"));
        return list.RootElement.GetProperty("components").EnumerateArray()
            .Select(component => component.GetProperty("name").GetString()!)
            .ToArray();
    }

    private void AddPackage(string identity, string? license, params (string Name, string Text)[] files)
    {
        string[] parts = identity.Split('/');
        string folder = Directory.CreateDirectory(
            Path.Combine(_root, "packages", parts[0].ToLowerInvariant(), parts[1])).FullName;
        string expression = license is null ? string.Empty : $"<license type=\"expression\">{license}</license>";
        File.WriteAllText(Path.Combine(folder, "package.nuspec"), $"""
            <package xmlns="http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd"><metadata>
              <id>{parts[0]}</id><version>{parts[1]}</version><authors>Someone</authors>
              <copyright>Copyright {parts[0]}</copyright>{expression}
            </metadata></package>
            """);
        File.WriteAllText(Path.Combine(folder, "package.nupkg.sha512"), Convert.ToBase64String([1, 2, 255]));
        foreach ((string name, string text) in files)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(folder, name))!);
            File.WriteAllText(Path.Combine(folder, name), text);
        }
    }

    private DotNetPublishResult Publish(
        Dictionary<string, string>? licenseTexts,
        PublishingProcessRunner? runner = null,
        bool components = true,
        string framework = "net10.0",
        DotNetPublishStyle style = DotNetPublishStyle.AotSpeed,
        bool configureNativeAot = false)
    {
        string project = Path.Combine(_root, "My.Tool.csproj");
        File.WriteAllText(project, "<Project Sdk=\"Microsoft.NET.Sdk\" />");
        var plan = new DotNetPublishPlan
        {
            ProjectRoot = _root,
            MsBuildProperties = configureNativeAot ? new() { ["PublishAot"] = "true" } : new(),
            Targets =
            [
                new DotNetPublishTargetPlan
                {
                    Name = "tool",
                    ProjectPath = project,
                    Version = "5.0.0",
                    ExecutableIdentities = ["My.Tool"],
                    Combinations = [new DotNetPublishTargetCombination { Framework = framework, Runtime = "win-x64", Style = style }],
                    Publish = new DotNetPublishPublishOptions
                    {
                        Framework = framework,
                        Runtimes = ["win-x64"],
                        Style = style,
                        OutputPath = Path.Combine("Artifacts", "tool"),
                        RenameTo = "mytool",
                        Zip = true,
                        Components = !components ? null : new DotNetPublishComponentOptions
                        {
                            ComponentListPath = "mytool.cdx.json",
                            LicensesPath = "licenses",
                            LicenseTexts = licenseTexts
                        }
                    }
                }
            ],
            Steps =
            [
                new DotNetPublishStep { Key = "restore", Kind = DotNetPublishStepKind.Restore, Runtime = "win-x64" },
                new DotNetPublishStep
                {
                    Key = "build",
                    Kind = DotNetPublishStepKind.Build,
                    TargetName = "tool",
                    Framework = framework,
                    Runtime = "win-x64",
                    Style = style
                },
                new DotNetPublishStep
                {
                    Key = "publish",
                    Kind = DotNetPublishStepKind.Publish,
                    TargetName = "tool",
                    Framework = framework,
                    Runtime = "win-x64",
                    Style = style
                }
            ]
        };
        return new DotNetPublishPipelineRunner(new NullLogger(), runner ?? new PublishingProcessRunner()).Run(plan, progress: null);
    }

    private static string Read(ZipArchive archive, string name)
    {
        ZipArchiveEntry? entry = archive.Entries.SingleOrDefault(item => item.FullName.Replace('\\', '/') == name);
        Assert.True(entry is not null, $"{name} is not in the archive");
        using var reader = new StreamReader(entry!.Open());
        return reader.ReadToEnd();
    }

    /// <summary>Stands in for <c>dotnet publish</c> by writing the program to its output folder.</summary>
    private sealed class PublishingProcessRunner(string projectPublishAot = "", string? condition = null) : IProcessRunner
    {
        public string[] RestoreArguments { get; private set; } = [];

        public string[] BuildArguments { get; private set; } = [];

        public string[] PublishArguments { get; private set; } = [];

        public Task<ProcessRunResult> RunAsync(ProcessRunRequest request, CancellationToken cancellationToken = default)
        {
            string[] arguments = request.Arguments.ToArray();
            if (arguments[0] == "restore") RestoreArguments = arguments;
            if (arguments[0] == "build") BuildArguments = arguments;
            int output = Array.IndexOf(arguments, "--output");
            if (output >= 0)
            {
                PublishArguments = arguments;
                File.WriteAllText(Path.Combine(arguments[output + 1], "My.Tool.exe"), "program");
            }
            string answer = arguments.Contains("-getProperty:PublishAot") && (condition is null || arguments.Contains(condition))
                ? projectPublishAot
                : string.Empty;
            return Task.FromResult(
                new ProcessRunResult(0, answer, string.Empty, request.FileName, TimeSpan.Zero, timedOut: false));
        }
    }
}
