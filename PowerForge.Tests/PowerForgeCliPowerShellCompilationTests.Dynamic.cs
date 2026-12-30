using System.Text.Json;

namespace PowerForge.Tests;

public sealed partial class PowerForgeCliPowerShellCompilationTests
{
    [Theory]
    [InlineData("'a' | Sort-Object", "--without-powershell", 0, "none", null)]
    [InlineData("Get-WinEvent", "--check", 0, "packaged", null)]
    [InlineData("Get-WinEvent", "--without-powershell", 1, "none", "Line 1: The command 'Get-WinEvent' is not available without PowerShell.")]
    public async Task Dynamic_WritesOnlyItsResultAsJson(string text, string option, int exitCode, string powerShell, string? problem)
    {
        var folder = Directory.CreateTempSubdirectory("powerforge-dynamic-cli-").FullName;
        try
        {
            var script = Path.Combine(folder, "script.ps1");
            File.WriteAllText(script, text);

            var result = await RunCliAsync(FindRepositoryRoot(), new[] { "powershell", "dynamic", script, "--check", "--output", "json" }.Append(option).Distinct().ToArray());

            Assert.Equal((exitCode, ""), (result.ExitCode, result.StdErr.Trim()));
            using var document = JsonDocument.Parse(result.StdOut);
            Assert.Equal(exitCode == 0, document.RootElement.GetProperty("success").GetBoolean());
            var value = document.RootElement.GetProperty("result");
            Assert.Equal(powerShell, value.GetProperty("powerShell").GetString());
            Assert.Equal(problem is null ? Array.Empty<string?>() : new[] { problem }, value.GetProperty("problems").EnumerateArray().Select(static item => item.GetString()));
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    [Fact]
    public async Task Dynamic_ReportsAnOutputFolderThatCannotBeWritten()
    {
        var folder = Directory.CreateTempSubdirectory("powerforge-dynamic-cli-").FullName;
        try
        {
            var script = Path.Combine(folder, "script.ps1");
            File.WriteAllText(script, "1");

            // The output folder is a file.
            var result = await RunCliAsync(FindRepositoryRoot(), new[] { "powershell", "dynamic", script, "--out", script, "--output", "json" });

            Assert.Equal((1, ""), (result.ExitCode, result.StdErr.Trim()));
            using var document = JsonDocument.Parse(result.StdOut);
            Assert.False(document.RootElement.GetProperty("success").GetBoolean());
            Assert.Contains("script.ps1", document.RootElement.GetProperty("error").GetString(), StringComparison.Ordinal);
        }
        finally { Directory.Delete(folder, recursive: true); }
    }
}
