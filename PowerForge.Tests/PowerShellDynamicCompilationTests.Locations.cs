using PowerForge;

namespace PowerForge.Tests;

public sealed partial class PowerShellDynamicCompilationTests
{
    [Theory]
    [InlineData("Push-Location \"$PSScriptRoot/sub\"; . ./helper.ps1; Pop-Location; Get-Place", "sub")]
    [InlineData("Push-Location $PSScriptRoot/sub; Pop-Location; . ./helper.ps1; Get-Place", "top")]
    [InlineData("Set-Location $PSScriptRoot; cd sub; cd ..; . ./helper.ps1; Get-Place", "top")]
    [InlineData("$old = Get-Location; cd $PSScriptRoot/sub; cd $old; . ./helper.ps1; Get-Place", "top")]
    [InlineData("try { pushd sub; . ./helper.ps1 } finally { popd }; Get-Place", "sub")]
    [InlineData(". ./helper.ps1; cd sub; Get-Place", "top")]
    [InlineData("function Enter-It { cd $PSScriptRoot/sub }; Enter-It; . ./helper.ps1; Get-Place", "sub")]
    [InlineData("function Use-It { . ./helper.ps1; Get-Place }; cd sub; Use-It", "sub")]
    [InlineData("if ($args) { cd $args[0]; return }; . ./helper.ps1; Get-Place", "top")]
    [InlineData(". ./enter.ps1; . ./helper.ps1; Get-Place", "sub")]
    [InlineData("cd sub; . $PSScriptRoot/helper.ps1; Get-Place", "top")]
    // The file that a file in another folder names is still looked up from the current location.
    [InlineData(". ./sub/uses.ps1; Get-Place", "top")]
    [InlineData("cd sub; foreach ($file in Get-ChildItem ./only/*.ps1) { . $file.FullName }; Get-Place", "only")]
    public void RelativeScriptIsLookedUpFromTheCurrentLocation(string text, string expected)
    {
        var script = WriteHelpers(text);

        var compilation = PowerShellDynamicCompiler.Compile(text, script);

        Assert.Empty(compilation.Blockers);
        Assert.Equal(new[] { expected }, new[] { "top", "sub", "only" }.Where(place => compilation.Source.Contains($"\"at {place}\"")));
        var hosted = PowerShellDynamicCompiler.Host(text, script);
        Assert.Empty(hosted.Blockers);
        Assert.Equal(new[] { expected }, new[] { "top", "sub", "only" }.Where(place => hosted.Files.Any(file => file.Source.Contains($"'at {place}'"))));
    }

    [Theory]
    [InlineData("cd $env:PLACE; . ./helper.ps1")]
    [InlineData("if ($args) { cd sub }; . ./helper.ps1")]
    [InlineData("foreach ($i in 1, 2) { . ./helper.ps1; cd sub }")]
    [InlineData("function Use-It { . ./helper.ps1 }; Use-It; cd sub; Use-It")]
    [InlineData("$ExecutionContext.SessionState.Path.SetLocation($env:PLACE); . ./helper.ps1")]
    public void RelativeScriptFromAnUnknownLocationIsNotGuessed(string text)
    {
        var script = WriteHelpers(text);

        Assert.Contains(PowerShellDynamicCompiler.Compile(text, script).Blockers, static item => item.Name == "dot-sourcing");
        var hosted = PowerShellDynamicCompiler.Host(text, script);
        Assert.Empty(hosted.Files);
        Assert.Contains(hosted.Notes, static note => note.Contains("only known at run time"));
    }

    [Fact]
    public async Task IncludedProgramCanRunOnUnix()
    {
        if (OperatingSystem.IsWindows()) return;
        var tools = Directory.CreateDirectory(Path.Combine(_root, "tools")).FullName;
        foreach (var name in new[] { "helper", "plain" }) File.WriteAllText(Path.Combine(tools, name), "#!/bin/sh\necho helped\n");
        File.SetUnixFileMode(Path.Combine(tools, "helper"), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var script = Write("& \"$PSScriptRoot/tools/helper\"\n(Get-Item \"$PSScriptRoot/tools/plain\").UnixMode");
        var hosted = PowerShellDynamicCompiler.Host(File.ReadAllText(script), script, data: new[] { tools });
        Assert.Empty(hosted.Blockers);
        var program = await PowerShellDynamicExecutableBuilder.BuildAsync(hosted, new(script, Path.Combine(_root, "out")), Path.Combine(_root, "work"));
        Directory.Delete(tools, recursive: true);
        _extract = Path.Combine(_root, "extracted");

        var (code, output) = Run(program);

        Assert.Equal(0, code);
        Assert.StartsWith("helped\n-rw", output);
        Assert.DoesNotContain("x", output);
    }

    private string WriteHelpers(string text)
    {
        foreach (var (name, content) in new[] { ("helper.ps1", "function Get-Place { 'at top' }"), ("sub/helper.ps1", "function Get-Place { 'at sub' }"), ("sub/only/one.ps1", "function Get-Place { 'at only' }"), ("enter.ps1", "cd $PSScriptRoot/sub"), ("sub/uses.ps1", ". ./helper.ps1") })
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(_root, name))!);
            File.WriteAllText(Path.Combine(_root, name), content);
        }
        return Write(text);
    }
}
