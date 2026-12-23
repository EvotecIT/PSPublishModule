using System.Text.Json;

namespace PowerForge.Tests;

public sealed class ModuleSigningReceiptsTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void UncoordinatedReleaseResolvesSigningOverridesBeforeStartingTheModule(bool enabled)
    {
        if (!OperatingSystem.IsWindows()) return;
        var root = Directory.CreateTempSubdirectory();
        try
        {
            string script = Path.Combine(root.FullName, "Build-Module.ps1");
            File.WriteAllText(script, "# simulated module host");
            string? path = null;
            bool called = false;
            var service = new PowerForgeReleaseService(new NullLogger(),
                executePackages: (_, _, _) => throw new InvalidOperationException(),
                planTools: (_, _, _) => throw new InvalidOperationException(),
                runTools: _ => throw new InvalidOperationException(),
                loadDotNetToolsSpec: (_, _) => throw new InvalidOperationException(),
                planDotNetTools: (_, _, _, _) => throw new InvalidOperationException(),
                runDotNetTools: _ => throw new InvalidOperationException(),
                publishGitHubRelease: _ => throw new InvalidOperationException(),
                executeModuleBuild: (request, _) =>
                {
                    path = request.ModuleSigningCheckpoint;
                    Assert.Equal(enabled, Directory.Exists(path));
                    called = true;
                    return new ModuleBuildHostExecutionResult { ExitCode = 1, StandardError = "Stop after module" };
                });
            var result = service.Execute(new PowerForgeReleaseSpec
            {
                Packages = new ProjectBuildConfiguration { RootPath = ".", CertificateThumbprint = enabled ? null : "ABC" },
                Module = new PowerForgeModuleReleaseOptions
                {
                    RepositoryRoot = root.FullName, ModuleName = "Sample", ModuleVersion = "1.0.0", ScriptPath = script,
                    SignModule = true
                }
            }, new PowerForgeReleaseRequest
            {
                ConfigPath = Path.Combine(root.FullName, "release.json"), ModuleRunMode = ConfigurationGateMode.Build,
                EnableSigning = enabled, PackageSignThumbprint = enabled ? "ABC" : null
            });
            Assert.True(called, result.ErrorMessage);
            Assert.False(result.Success);
            Assert.False(Directory.Exists(path));
        }
        finally { root.Delete(true); }
    }

    [Theory]
    [InlineData("memory")]
    [InlineData("reuse")]
    [InlineData("changed-input")]
    [InlineData("changed-output")]
    [InlineData("other-policy")]
    [InlineData("other-cert")]
    [InlineData("not-verified")]
    [InlineData("failed")]
    public void ModuleReceiptsBindExactInputsAndRecheckBothCopies(string scenario)
    {
        if (!OperatingSystem.IsWindows()) return;
        var root = Directory.CreateTempSubdirectory();
        try
        {
            string checkpoint = Path.Combine(root.FullName, "checkpoint");
            string module = Path.Combine(root.FullName, "module.dll");
            string package = Path.Combine(root.FullName, "package.dll");
            File.WriteAllText(module, "input");
            File.Copy(module, package);
            var current = new SignedFileCache();
            var receipts = new ModuleSigningReceipts(scenario == "memory" ? null : checkpoint, root.FullName,
                ["module.dll"], "ABC", new(), current);
            if (scenario == "changed-input") File.WriteAllText(module, "replacement");
            string key = ".dll" + SignedFileCache.Digest(module);
            File.AppendAllText(module, "-signed");
            var entries = JsonSerializer.SerializeToElement(new[] { new { key, path = module, digest = SignedFileCache.Digest(module) } });
            if (scenario == "changed-output") File.AppendAllText(module, "extra");
            var result = new ModuleSigningResult
            {
                Failed = scenario == "failed" ? 1 : 0,
                CertificateThumbprint = scenario == "other-cert" ? "XYZ" : "ABC",
                VerifiedFilePaths = scenario == "not-verified" ? [] : [module]
            };
            if (scenario is not ("reuse" or "other-policy" or "memory"))
            {
                Assert.Throws<InvalidDataException>(() => receipts.Save(result, entries));
                Assert.Empty(Directory.GetFileSystemEntries(checkpoint));
                return;
            }

            receipts.Save(result, entries);
            if (scenario != "memory")
            {
                File.Delete(module);
                var later = new ModuleSigningReceipts(checkpoint, root.FullName, ["package.dll"], "ABC", new());
                var restored = new SignedFileCache();
                later.LoadPersisted(restored);
                Assert.NotNull(ModuleSigningReceipts.PackageInventory([restored], "ABC", new()));
                Assert.Null(ModuleSigningReceipts.PackageInventory([restored], "DEF", new()));
            }
            else Assert.False(Directory.Exists(checkpoint));
            string policy = AuthenticodeSigningService.WindowsPolicy("ABC", "SHA256", "All",
                "http://timestamp.digicert.com", SigningRecoverySettings.Timestamp(null), scenario == "other-policy");
            int calls = 0, checks = 0;
            string Sign(string path) { calls++; File.AppendAllText(path, "-signed"); return path; }
            string Verify(string path) { checks++; Assert.Equal("input-signed", File.ReadAllText(path)); return path; }
            var cache = scenario == "memory" ? new SignedFileCache(upstream: current) : new SignedFileCache(checkpoint);
            cache.Sign(package, policy, Sign, Verify, out bool reused);
            Assert.Equal(scenario is "reuse" or "memory", reused);
            Assert.Equal(reused ? 0 : 1, calls);
            Assert.Equal(2, checks);
        }
        finally { root.Delete(true); }
    }
}
