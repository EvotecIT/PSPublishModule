using System.Security.Cryptography;
using System.Text;
using PowerForge;
using Xunit;

namespace PowerForge.Tests;

public sealed partial class PowerShellCompilationArtifactBuilderTests
{
    // Use the unmodified PowerShell distributions. No install or Gallery access during the test.
    [PowerShellGetLoaderFact]
    public void Build_PowerShellGetLoaderPreservesCommandsAndFindModuleParameters()
    {
        foreach (var (variable, digest) in new[]
        {
            ("POWERFORGE_PSGET_225", "40738DAFDC2DC0D24EDB0DFAA4EBA6202B57794728D979E5A8EA23D7798275BF"),
            ("POWERFORGE_PSGET_226", "4DFE017059805C92DA2281D23AD1BF50CABB0255AB166EDDEAF825ECD8049C2E")
        })
        {
            var root = Environment.GetEnvironmentVariable(variable)!;
            var files = Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
                .Select(file => Path.GetRelativePath(root, file).Replace('\\', '/'))
                .OrderBy(name => name, StringComparer.Ordinal)
                .Select(name => name + " " + Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Path.Combine(root, name)))));
            Assert.Equal(digest, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\n", files)))));

            using var fixture = ArtifactFixture.Create(string.Empty);
            var manifest = Path.Combine(root, "PowerShellGet.psd1");
            var compiler = new PowerShellCompiler();
            var request = new PowerShellCompilationRequest(manifest)
            {
                Mode = PowerShellCompilationMode.Hybrid,
                ResourceMode = PowerShellCompilationResourceMode.Declared,
                OutputDirectory = fixture.OutputPath
            };
            var check = compiler.Check(request);
            Assert.True(check.CanProceed, string.Join(Environment.NewLine, check.Diagnostics.Select(d => d.Message)));
            var result = compiler.BuildReviewed(compiler.Prepare(request), check.ProposedReview!);
            Assert.True(result.Succeeded, result.Error + result.BuildOutput);
            Assert.Equal(Observe(manifest), Observe(result.ArtifactPath!));
        }

        static string Observe(string path)
        {
            var run = RunProcess(Environment.GetEnvironmentVariable("POWERFORGE_PWSH76_PATH") ?? "pwsh",
                "-NoProfile", "-NonInteractive", "-Command",
                $"$ErrorActionPreference = 'Stop'; $m = Import-Module '{path.Replace("'", "''")}' -PassThru; " +
                "$m.Version.ToString(); $m.ExportedCommands.Keys | Sort-Object; " +
                "$m.ExportedCommands['Find-Module'].Parameters.Keys | Sort-Object");
            Assert.True(run.ExitCode == 0, run.StandardError);
            Assert.Contains("Find-Module", run.StandardOutput, StringComparison.Ordinal);
            Assert.Contains("Repository", run.StandardOutput, StringComparison.Ordinal);
            return run.StandardOutput;
        }
    }

    private sealed class PowerShellGetLoaderFactAttribute : FactAttribute
    {
        public PowerShellGetLoaderFactAttribute()
        {
            if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("POWERFORGE_PSGET_225")) &&
                string.IsNullOrEmpty(Environment.GetEnvironmentVariable("POWERFORGE_PSGET_226")))
                Skip = "Set POWERFORGE_PSGET_225 and POWERFORGE_PSGET_226 to the pinned PowerShellGet module directories.";
        }
    }
}
