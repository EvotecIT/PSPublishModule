namespace PowerForge.Tests;

public sealed class DotnetPublisherGraphTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("graph space workspace@2-").FullName;

    private string Write(string name, string content)
    {
        var path = Path.Combine(_root, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    [Fact]
    public void IsolatedGeneratedSourcesUseTheSameDebugPathsAsThePackage()
    {
        string project = Write("Sources/Library/Library.csproj", "<Project />");
        string obj = Path.Combine(_root, "isolated", "obj");
        string assets = Path.Combine(obj, "Library", "project.assets.json");
        char sep = Path.DirectorySeparatorChar;
        string map = $"{obj}{sep}=/_/obj/,{_root}{sep}=/_/";
        string? Read(string value, string file, string configuration = "Release", string pivot = "release_net10.0", bool append = true) =>
            DotnetPublisher.GeneratedSourceMap(project, "net10.0", configuration, Path.Combine(_root, "isolated"),
                new DotnetPublisher.ProjectBuildContext(value, [], [], file, "", Path.Combine(obj, "Library", pivot) + sep, append));
        Assert.Equal(Path.Combine(obj, "Library", "release") + sep + "=/_/Sources/Library/obj/Release/net10.0/",
            Read(map, assets, pivot: "release"));
        Assert.Equal(Path.Combine(obj, "Library", "release") + sep + "=/_/Sources/Library/obj/Release/",
            Read(map, assets, pivot: "release", append: false));
        Assert.Null(Read(map, assets, pivot: "custom"));
        Assert.Null(Read(map, assets, pivot: "release_net8.0"));
        Assert.Equal(Path.Combine(obj, "Library", "release_net10.0") + sep + "=/_/Sources/Library/obj/Release/net10.0/",
            Read(map, assets));
        Assert.Null(Read(map, assets, "Debug"));
        Assert.Null(Read(map.Replace("workspace@2", "workspace@(Compile)"), assets));
        Assert.Null(Read(map, Path.Combine(_root, "custom.json")));
        Assert.Null(Read("custom=target," + map, assets));
        Assert.Null(Read(map.Replace("/_/obj/", "/custom/"), assets));
        Assert.Null(Read(map.Replace(_root + sep + "=", _root + "-sibling" + sep + "="), assets));
    }

    [Theory]
    [InlineData("net10.0", true)]
    [InlineData("net8.0", false)]
    public void SingleTargetReferenceUsesItsDeclaredFramework(string framework, bool expected)
    {
        var root = Write("Root.csproj", "<Project><ItemGroup><ProjectReference Include=\"Lib/Lib.csproj\" /></ItemGroup></Project>");
        var sep = Path.DirectorySeparatorChar;
        var obj = Path.Combine(_root, "obj");
        Write("Lib/Lib.csproj", $"""
            <Project>
              <PropertyGroup>
                <TargetFramework>{framework}</TargetFramework>
                <PathMap>{obj}{sep}=/_/obj/,{_root}{sep}=/_/</PathMap>
                <ProjectAssetsFile>{Path.Combine(obj, "Lib", "project.assets.json")}</ProjectAssetsFile>
                <IntermediateOutputPath>{Path.Combine(obj, "Lib", "release")}</IntermediateOutputPath>
              </PropertyGroup>
            </Project>
            """);
        var publisher = new DotnetPublisher(new BufferedLogger());
        var map = publisher.ReadFrameworkMaps(root, ["net10.0"], "Release", _root)["net10.0"];
        Assert.Equal(expected, map.Contains("=/_/Lib/obj/Release/net10.0/"));
    }

    [Fact]
    public void LongMapsUseOneQuotedResponseArgumentAndCleanup()
    {
        string map = "-p:PathMap=" + string.Join("%2C", Enumerable.Range(1, 2000).Select(i => $"some path/workspace@2/cache$2/{i}=/_/{i}"));
        string path;
        using (var arguments = new DotnetPublisher.PublishArguments(["publish", map, "--output", "out"]))
        {
            path = arguments.Values[1].Substring(1);
            Assert.Equal(["publish", "@" + path, "--output", "out"], arguments.Values);
            Assert.Equal("\"" + map + "\"", Assert.Single(File.ReadAllLines(path)));
        }
        Assert.False(File.Exists(path));
        foreach (var suffix in new[] { "$(Configuration)", "@(Compile)", "\n", "\"", "\\" })
            Assert.Throws<InvalidOperationException>(() => new DotnetPublisher.PublishArguments([map + suffix]));
        Assert.Throws<InvalidOperationException>(() => new DotnetPublisher.PublishArguments([map + "\"\n-p:Other=true"]));
    }

    [Fact]
    public void SharedSdkEvaluatesConditionalReferencesAndPreservesRootMetadata()
    {
        var root = Write("Root.csproj", """
            <Project>
              <PropertyGroup>
                <PathMap>root=$(TargetFramework)</PathMap>
                <ProjectAssetsFile>obj/$(TargetFramework).json</ProjectAssetsFile>
              </PropertyGroup>
              <ItemGroup><ProjectReference Include="sub folder/Lib.csproj" /></ItemGroup>
            </Project>
            """);
        var lib = Write("sub folder/Lib.csproj", """
            <Project>
              <PropertyGroup>
                <TargetFrameworks>net8.0;net10.0</TargetFrameworks>
                <PathMap>lib=$(Configuration)-$(TargetFramework)</PathMap>
                <ProjectAssetsFile>assets.json</ProjectAssetsFile>
                <IntermediateOutputPath>obj/$(TargetFramework)/</IntermediateOutputPath>
                <AppendTargetFrameworkToOutputPath>false</AppendTargetFrameworkToOutputPath>
                <CustomAfterMicrosoftCommonTargets>custom.targets</CustomAfterMicrosoftCommonTargets>
              </PropertyGroup>
              <ItemGroup Condition="'$(TargetFramework)' == 'net8.0'">
                <ProjectReference Include="../Leaf.csproj" />
              </ItemGroup>
              <Target Name="DoNotRun"><Error Text="Unexpected execution" /></Target>
            </Project>
            """);
        Write("Leaf.csproj", """
            <Project>
              <PropertyGroup Condition="'$(ContinuousIntegrationBuild)' == 'true' And '$(UseArtifactsOutput)' == 'true'">
                <PathMap>leaf=$(ArtifactsPath)</PathMap>
              </PropertyGroup>
            </Project>
            """);
        var publisher = new DotnetPublisher(new BufferedLogger());
        using var session = new DotnetPublisher.EvaluationSession(publisher, root, "Release", _root);
        var maps = publisher.ReadFrameworkMaps(root, ["net472", "net10.0"], session.Read);
        Assert.Equal(5, session.WorkerReads);
        foreach (var tfm in new[] { "net472", "net10.0" })
        {
            Assert.Equal($"root={tfm},lib=Release-,lib=Release-net8.0,lib=Release-net10.0,leaf={_root}", maps[tfm]);
            Assert.Equal(Path.Combine(_root, "obj", tfm + ".json"), publisher.GetProjectAssetsFile(tfm));
        }

        var context = session.Read(lib, "net10.0");
        Assert.Empty(context.ProjectReferences);
        Assert.Equal("custom.targets", context.CustomAfterMicrosoftCommonTargets);
        Assert.False(context.AppendFramework);
        Assert.Equal("obj/net10.0/", context.IntermediateOutputPath.Replace('\\', '/'));
        Assert.Equal(Path.Combine(_root, "sub folder", "assets.json"), context.ProjectAssetsFile);
    }

    [Theory]
    [InlineData("global.json")]
    [InlineData("Directory.Build.rsp")]
    [InlineData("startup.props")]
    [InlineData("function.props")]
    public void RespectsPerDirectoryEvaluation(string name)
    {
        var root = Write("Root.csproj", "<Project />");
        var lib = Write("child/Lib.csproj", """
            <Project>
              <Import Project="startup.props" Condition="Exists('startup.props')" />
              <PropertyGroup><PathMap>lib=$(Value)</PathMap></PropertyGroup>
            </Project>
            """);
        Write("child/" + (name == "function.props" ? "startup.props" : name), name switch
        {
            "global.json" => "{}",
            "Directory.Build.rsp" => "-p:Value=local",
            "function.props" => "<Project><PropertyGroup><Value>$(MSBuildStartupDirectory.ToLowerInvariant())</Value></PropertyGroup></Project>",
            _ => "<Project><PropertyGroup><Value>$(MSBuildStartupDirectory)</Value></PropertyGroup></Project>"
        });
        using var session = new DotnetPublisher.EvaluationSession(
            new DotnetPublisher(new BufferedLogger()), root, "Release", _root);
        var context = session.Read(lib, null);
        Assert.Equal(0, session.WorkerReads);
        Assert.Equal("lib=" + (name switch
        {
            "global.json" => "",
            "Directory.Build.rsp" => "local",
            "function.props" => Path.GetDirectoryName(lib)!.ToLowerInvariant(),
            _ => Path.GetDirectoryName(lib)
        }), context.PathMap);
    }

    [Fact]
    public void BrokenReferenceFailsAndNextSnapshotSeesRepair()
    {
        var root = Write("Root.csproj", "<Project><ItemGroup><ProjectReference Include=\"Lib.csproj\" /></ItemGroup></Project>");
        Write("Lib.csproj", "<Project>");
        var publisher = new DotnetPublisher(new BufferedLogger());
        var error = Assert.Throws<InvalidOperationException>(() => publisher.ReadFrameworkMaps(root, ["net8.0"], "Release", _root));
        Assert.Contains("Lib.csproj", error.Message);
        foreach (var value in new[] { "one", "two" })
        {
            Write("Lib.csproj", $"<Project><PropertyGroup><PathMap>lib={value}</PathMap></PropertyGroup></Project>");
            Assert.Equal($"lib={value}", publisher.ReadFrameworkMaps(root, ["net8.0"], "Release", _root)["net8.0"]);
        }
    }

    public void Dispose() => Directory.Delete(_root, true);
}
