using System.Diagnostics;

namespace PowerForge.Tests;

public sealed class PowerForgeCliModuleBuildFrameworkTests
{
    [Fact]
    public async Task Build_WithoutProjectOrFrameworks_KeepsTheExistingPayloadWithoutAVersionCheck()
    {
        var repoRoot = FindRepositoryRoot();
        var root = Path.Combine(Path.GetTempPath(), "pf-cli-frameworks-" + Guid.NewGuid().ToString("N"));
        var source = Path.Combine(root, "DemoModule");
        var staging = Path.Combine(root, "Staging");
        Directory.CreateDirectory(Path.Combine(source, "Public"));
        Directory.CreateDirectory(Path.Combine(source, "Lib", "Core"));
        try
        {
            File.WriteAllText(Path.Combine(source, "Public", "Get-Demo.ps1"), "function Get-Demo { 'demo' }");
            File.WriteAllText(
                Path.Combine(source, "DemoModule.psd1"),
                "@{RootModule='DemoModule.psm1';ModuleVersion='1.0.0';GUID='0c7d3a4e-3b8f-4e0b-9d8e-5c2a1f6b7e90';FunctionsToExport=@('Get-Demo')}");
            File.Copy(
                Path.Combine(AppContext.BaseDirectory, "PowerForge.Abstractions.dll"),
                Path.Combine(source, "Lib", "Core", "DemoModule.dll"));

            var result = await RunCliAsync(
                repoRoot,
                $"\"{GetCliAssemblyPath(repoRoot)}\" build --name DemoModule --source \"{source}\" --staging \"{staging}\" --version 1.0.0");

            Assert.True(result.ExitCode == 0, $"CLI exit code {result.ExitCode}\nSTDOUT:\n{result.StdOut}\nSTDERR:\n{result.StdErr}");
            var psm1 = Directory.GetFiles(staging, "DemoModule.psm1", SearchOption.AllDirectories).Single();
            Assert.DoesNotContain("needs PowerShell", File.ReadAllText(psm1), StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }

    private static async Task<(int ExitCode, string StdOut, string StdErr)> RunCliAsync(string workingDirectory, string arguments)
    {
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = "dotnet",
                Arguments = arguments,
                WorkingDirectory = workingDirectory,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            }
        };

        process.Start();
        var stdoutTask = process.StandardOutput.ReadToEndAsync();
        var stderrTask = process.StandardError.ReadToEndAsync();
        var exitTask = process.WaitForExitAsync();

        if (await Task.WhenAny(exitTask, Task.Delay(TimeSpan.FromSeconds(120))) != exitTask)
        {
            try { process.Kill(entireProcessTree: true); } catch { /* best effort */ }
            throw new TimeoutException("PowerForge CLI module build test timed out.");
        }

        return (process.ExitCode, await stdoutTask, await stderrTask);
    }

    private static string GetCliAssemblyPath(string repoRoot)
        => Path.Combine(repoRoot, "PowerForge.Cli", "bin", "Release", "net10.0", "PowerForge.Cli.dll");

    private static string FindRepositoryRoot()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current is not null)
        {
            if (File.Exists(Path.Combine(current.FullName, "PowerForge.Cli", "PowerForge.Cli.csproj")))
                return current.FullName;

            current = current.Parent;
        }

        throw new DirectoryNotFoundException("Unable to locate repository root for PowerForge CLI tests.");
    }
}
