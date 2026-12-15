namespace PowerForge.Tests;

public sealed partial class PowerShellCompilationArtifactBuilderTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void StrictFilePipeline_QueriesReplacementFileAtCapturedPath(bool hidden, bool force)
    {
        using var fixture = ArtifactFixture.Create("'test'");
        var root = Directory.CreateDirectory(Path.Combine(fixture.RootPath, "data"));
        root.CreateSubdirectory(hidden ? ".child" : "child");
        var captured = Assert.Single(Generated.Runtime.PowerShellStrictFileSystemReader.ReadDirectories(root.FullName, true));
        captured.Delete();
        File.WriteAllText(captured.FullName, "replacement");
        if (hidden && OperatingSystem.IsWindows()) File.SetAttributes(captured.FullName, FileAttributes.Hidden);
        using var errors = new StringWriter();
        Assert.Equal(hidden && !force, Generated.Runtime.PowerShellStrictFileSystemReader.IsEmptyDirectoryCore(captured, force, errors));
        if (hidden && !force) Assert.Contains(captured.FullName, errors.ToString());
        else Assert.Empty(errors.ToString());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void StrictFilePipeline_ReportsVanishedDirectoryOnlyForExplicitChildQuery(bool force)
    {
        using var fixture = ArtifactFixture.Create("'test'");
        var root = Directory.CreateDirectory(Path.Combine(fixture.RootPath, "data"));
        root.CreateSubdirectory("child");
        var captured = Assert.Single(Generated.Runtime.PowerShellStrictFileSystemReader.ReadDirectories(root.FullName, force));
        using var errors = new StringWriter();
        Assert.True(Generated.Runtime.PowerShellStrictFileSystemReader.IsEmptyDirectoryCore(captured, force, errors));
        Assert.Empty(errors.ToString());
        captured.Delete();
        Assert.True(Generated.Runtime.PowerShellStrictFileSystemReader.IsEmptyDirectoryCore(captured, force, errors));
        Assert.Equal($"Get-ChildItem: Cannot find path '{captured.FullName}' because it does not exist.", errors.ToString().TrimEnd());
    }

    [Theory]
    [Trait("Category", "PowerShellCompilerGate")]
    [InlineData("-File | Where-Object Extension -eq '.txt' | Select-Object -ExpandProperty Name")]
    [InlineData("-Directory | Where-Object -Property Name -cne 'skip' | Select-Object -ExpandProperty FullName")]
    [InlineData("-Attributes Hidden | Select-Object -ExpandProperty Name")]
    [InlineData("-Attributes Directory | Select-Object -ExpandProperty FullName")]
    [InlineData("-Attributes Directory -Force | Where-Object { @(Get-ChildItem $_.FullName -Force).Count -eq 0 } | ForEach-Object { \"empty $($_.FullName)\" }")]
    [InlineData("-Directory -Force | Where-Object { @(Get-ChildItem $_.FullName).Count -eq 0 } | Select-Object -ExpandProperty Name")]
    [InlineData("-File -Force | Select-Object -ExpandProperty FullName")]
    [InlineData("-Attributes !Directory | Select-Object -ExpandProperty FullName")]
    [InlineData("-Hidden | Where-Object Name -ne 'skip' | Select-Object -ExpandProperty FullName")]
    public void StrictFilePipeline_MatchesRecursivePowerShellOutput(string stages)
    {
        using var fixture = ArtifactFixture.Create("param([string]$Path)\nGet-ChildItem -Path $Path -Recurse " + stages);
        var root = Path.Combine(fixture.RootPath, "data");
        var hidden = OperatingSystem.IsWindows() ? "hidden" : ".hidden";
        if (stages.Contains("-Force", StringComparison.Ordinal))
        {
            Directory.CreateDirectory(Path.Combine(root, "empty"));
            if (stages.Contains("FullName -Force", StringComparison.Ordinal))
            {
                Directory.CreateDirectory(Path.Combine(root, ".d[1]"));
                var match = Directory.CreateDirectory(Path.Combine(root, ".d1"));
                if (OperatingSystem.IsWindows()) match.Attributes |= FileAttributes.Hidden;
            }
            var folder = Directory.CreateDirectory(Path.Combine(root, "only-hidden"));
            var path = Path.Combine(folder.FullName, hidden);
            File.WriteAllText(path, "hidden");
            if (OperatingSystem.IsWindows()) File.SetAttributes(path, FileAttributes.Hidden);
        }
        foreach (var name in new[] { "visible", hidden, "skip" })
        {
            var folder = Directory.CreateDirectory(Path.Combine(root, name));
            if (name == hidden && OperatingSystem.IsWindows()) folder.Attributes |= FileAttributes.Hidden;
            foreach (var leaf in new[] { "entry.TXT", "other.csv", hidden + ".txt" })
            {
                var path = Path.Combine(folder.FullName, leaf);
                File.WriteAllText(path, name);
                if (leaf.StartsWith(hidden, StringComparison.Ordinal) && OperatingSystem.IsWindows())
                    File.SetAttributes(path, FileAttributes.Hidden);
            }
        }
        var result = new PowerShellCompilationArtifactBuilder().Build(new PowerShellCompilationBuildSpec(
            fixture.ScriptPath, fixture.OutputPath, "RecursiveFilePipeline", PowerShellCompilationArtifactKind.Executable,
            PowerShellCompilationMode.Strict, allowUnreviewedDependencyResolution: true));
        Assert.True(result.Succeeded, result.Error + result.BuildOutput);
        Assert.False(result.Manifest!.RequiresPowerShellRuntime);
        var reference = RunProcess(Environment.GetEnvironmentVariable("POWERFORGE_PWSH76_PATH") ?? "pwsh",
            "-NoProfile", "-File", fixture.ScriptPath, root);
        var actual = RunProcess(result.ArtifactPath!, root);
        Assert.Equal(0, reference.ExitCode);
        Assert.Empty(reference.StandardError);
        Assert.NotEmpty(reference.StandardOutput);
        Assert.Equal(0, actual.ExitCode);
        Assert.Empty(actual.StandardError);
        Assert.Equal(reference.StandardOutput, actual.StandardOutput);
        var missing = RunProcess(result.ArtifactPath!, Path.Combine(root, "absent", "file.txt"));
        Assert.Equal(0, missing.ExitCode);
        Assert.Empty(missing.StandardOutput);
        Assert.Contains("Get-ChildItem: Cannot find path", missing.StandardError);
        Assert.Contains(Path.Combine(root, "absent"), missing.StandardError);
        var missingGlob = RunProcess(result.ArtifactPath!, Path.Combine(root, "absent", "*"));
        Assert.Equal(missing.StandardError, missingGlob.StandardError);
        var unmatched = RunProcess(result.ArtifactPath!, Path.Combine(root, "absent*.txt"));
        Assert.Equal(0, unmatched.ExitCode);
        Assert.Empty(unmatched.StandardOutput);
        Assert.Empty(unmatched.StandardError);
        if (stages.StartsWith("-Attributes", StringComparison.Ordinal) || stages.StartsWith("-Directory", StringComparison.Ordinal))
        {
            Directory.CreateDirectory(Path.Combine(root, "visible", "child"));
            var star = Path.Combine(root, "*");
            var expected = RunProcess(Environment.GetEnvironmentVariable("POWERFORGE_PWSH76_PATH") ?? "pwsh",
                "-NoProfile", "-File", fixture.ScriptPath, star);
            var compiled = RunProcess(result.ArtifactPath!, star);
            Assert.Equal(0, expected.ExitCode);
            Assert.Equal(expected.ExitCode, compiled.ExitCode);
            Assert.Equal(expected.StandardOutput, compiled.StandardOutput);
        }
        if (stages.StartsWith("-Hidden", StringComparison.Ordinal))
        {
            ComparePattern("*");
            ComparePattern("*/*.txt");
            var leaf = Path.Combine(root, hidden + ".txt");
            File.WriteAllText(leaf, "hidden");
            if (OperatingSystem.IsWindows()) File.SetAttributes(leaf, FileAttributes.Hidden);
            ComparePattern("*");
            File.WriteAllText(Path.Combine(root, "visible.txt"), "visible");
            ComparePattern("*");
            var nested = Directory.CreateDirectory(Path.Combine(root, "visible", hidden));
            var nestedFile = Path.Combine(nested.FullName, hidden + ".txt");
            File.WriteAllText(nestedFile, "nested");
            if (OperatingSystem.IsWindows())
            {
                nested.Attributes |= FileAttributes.Hidden;
                File.SetAttributes(nestedFile, FileAttributes.Hidden);
            }
            ComparePattern("*/" + hidden + "/*.txt");
            ComparePattern("*/*/*.txt");

            void ComparePattern(string suffix)
            {
                var pattern = Path.Combine(root, suffix);
                var expected = RunProcess(Environment.GetEnvironmentVariable("POWERFORGE_PWSH76_PATH") ?? "pwsh",
                    "-NoProfile", "-File", fixture.ScriptPath, pattern);
                var compiled = RunProcess(result.ArtifactPath!, pattern);
                Assert.Equal(0, expected.ExitCode);
                Assert.NotEmpty(expected.StandardOutput);
                Assert.Equal(expected.ExitCode, compiled.ExitCode);
                Assert.Equal(expected.StandardOutput, compiled.StandardOutput);
            }
        }
    }

    [Theory]
    [InlineData("-Directory -File")]
    [InlineData("-Hidden:$false")]
    [InlineData("-Directory -Force -Force")]
    [InlineData("-Directory -Force:$false")]
    [InlineData("-Directory | Where-Object { @(Get-ChildItem $_.FullName -Force:$false).Count -eq 0 }")]
    [InlineData("-Directory | Where-Object { @(Get-ChildItem $_.FullName -Recurse).Count -eq 0 }")]
    [InlineData("-Directory | Where-Object { @(Get-ChildItem $_.FullName; 1).Count -eq 0 }")]
    [InlineData("-Attributes Hidden+Directory")]
    [InlineData("-File | Where-Object Extension -eq $Path")]
    public void StrictFilePipeline_RejectsUnprovenFilters(string stages)
    {
        using var fixture = ArtifactFixture.Create("param([string]$Path)\nGet-ChildItem -Path $Path -Recurse " +
            stages + " | Select-Object -ExpandProperty Name");
        var check = new PowerShellCompiler().Check(new PowerShellCompilationRequest(fixture.ScriptPath)
        {
            Mode = PowerShellCompilationMode.Strict
        });
        Assert.False(check.CanProceed);
    }
}
