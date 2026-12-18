using System.IO.Compression;
using System.Runtime.CompilerServices;
using PowerForge;

public sealed partial class ModuleBootstrapperGeneratorWindowsPowerShellTests
{
    private static readonly string[] DevelopmentFrameworks = { "netstandard2.0" };

    // A build server or reused MSBuild node started by a child build keeps its output pipe open after the build exits.
    private const string IsolatedBuildArguments = "-nodeReuse:false -p:UseSharedCompilation=false";

    // Importing from source on Windows PowerShell applies the packaged module's dependency rule: a copy of the
    // same version another module loaded is reused silently, an incompatible one stops the import with its name.
    [Theory]
    [InlineData("1.2.0.0", "1.2.0.0", "Stop", true)]
    [InlineData("1.1.0.0", "1.2.0.0", "Stop", false)]
    [InlineData("1.1.0.0", "1.2.0.0", "Continue", false)]
    [Trait("Category", "Integration")]
    public void DevelopmentBootstrapper_DesktopAppliesTheDependencyRule(string loadedVersion, string developmentVersion, string errorAction, bool imports)
    {
        if (!OperatingSystem.IsWindows()) return;
        var host = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "WindowsPowerShell", "v1.0", "powershell.exe");
        var root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "pf-development-dependency-" + Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            BuildDevelopmentFixture(root);
            EmitVersionedAssembly(Path.Combine(root, "Fixture", "bin", "Debug", "netstandard2.0"), "DevelopmentDependency", developmentVersion);
            EmitVersionedAssembly(Directory.CreateDirectory(Path.Combine(root, "Other")).FullName, "DevelopmentDependency", loadedVersion);
            var script = Path.Combine(root, "Test-DevelopmentDependency.ps1");
            File.WriteAllText(script, """
$ErrorActionPreference = '__ERROR_ACTION__'
[Reflection.Assembly]::LoadFrom((Join-Path $PSScriptRoot 'Other/DevelopmentDependency.dll')) | Out-Null
try {
    Import-Module (Join-Path $PSScriptRoot 'AliasModule/AliasModule.psd1') -ErrorAction Stop -WarningVariable warnings 3>$null
} catch {
    'DEVELOPMENT_REFUSED: ' + $_.Exception.Message
    return
}
if ($warnings) { throw "Unexpected warning: $warnings" }
if ((Get-AliasFixture) -ne 'alias-fixture') { throw 'Development module did not import.' }
'DEVELOPMENT_IMPORTED'
""".Replace("__ERROR_ACTION__", errorAction));
            var result = RunProcess(host, $"-NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"{script}\"", root, timeoutMilliseconds: 60000);
            Assert.True(result.ExitCode == 0, result.StandardOutput + Environment.NewLine + result.StandardError);
            if (imports)
            {
                Assert.Contains("DEVELOPMENT_IMPORTED", result.StandardOutput);
            }
            else
            {
                Assert.Contains("DEVELOPMENT_REFUSED", result.StandardOutput);
                Assert.Contains("DevelopmentDependency", result.StandardOutput);
            }
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }

    // A fresh checkout runs only dotnet build before Import-Module. With the PowerForge.ModuleLoader package the
    // build puts the loader in bin and the source bootstrapper imports; without it the import names the fix.
    [Theory]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [Trait("Category", "Integration")]
    public void DevelopmentBootstrapper_ImportsAfterCleanDotnetBuild(bool desktop, bool withLoaderPackage)
    {
        if (desktop && !OperatingSystem.IsWindows()) return;
        var host = desktop
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "WindowsPowerShell", "v1.0", "powershell.exe")
            : FindExecutableOnPath(OperatingSystem.IsWindows() ? "pwsh.exe" : "pwsh");
        if (host is null) return;
        var root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "pf-development-import-" + Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            BuildDevelopmentFixture(root);
            var binaryRoot = Path.Combine(root, "Fixture", "bin");
            Directory.Delete(binaryRoot, recursive: true);
            if (withLoaderPackage)
            {
                // The package layout: build/PowerForge.ModuleLoader.targets and tools/loader/{Core,Desktop}.
                var package = Path.Combine(root, "package");
                Directory.CreateDirectory(Path.Combine(package, "build"));
                File.Copy(Path.Combine(FindRepositoryRoot(), "PowerForge.ModuleLoader", "build", "PowerForge.ModuleLoader.targets"),
                    Path.Combine(package, "build", "PowerForge.ModuleLoader.targets"));
                ModuleLoaderAssets.Write(Path.Combine(package, "tools", "loader"));
                File.WriteAllText(Path.Combine(root, "Fixture", "Directory.Build.targets"),
                    "<Project><Import Project=\"../package/build/PowerForge.ModuleLoader.targets\" /></Project>");
            }

            var built = RunProcess("dotnet", "build Fixture/AliasFixture.csproj -c Debug -nologo -v:q " + IsolatedBuildArguments, root, timeoutMilliseconds: 300000);
            Assert.True(built.ExitCode == 0, built.StandardOutput + Environment.NewLine + built.StandardError);
            Assert.Equal(withLoaderPackage, File.Exists(Path.Combine(binaryRoot, ModuleLoaderAssets.DevelopmentFolderName, desktop ? "Desktop" : "Core", ModuleLoaderAssets.FileName)));

            var script = Path.Combine(root, "Test-DevelopmentImport.ps1");
            File.WriteAllText(script, """
$ErrorActionPreference = 'Stop'
$manifest = Join-Path $PSScriptRoot 'AliasModule/AliasModule.psd1'
try {
    Import-Module $manifest
} catch {
    'DEVELOPMENT_IMPORT_FAILED: ' + $_.Exception.Message
    return
}
if ((gaf) -ne 'alias-fixture') { throw 'Development command is unavailable.' }
$assembly = (Get-Command Get-AliasFixture).ImplementingType.Assembly
$expected = Join-Path $PSScriptRoot 'Fixture/bin/Debug/netstandard2.0/AliasFixture.dll'
if ($assembly.Location -ne $expected) { throw "Loaded wrong assembly: $($assembly.Location)" }
Remove-Module AliasModule
Import-Module $manifest -Force
if ((gaf) -ne 'alias-fixture') { throw 'Development command is unavailable after reimport.' }
'DEVELOPMENT_IMPORT_OK'
""");
            var result = RunProcess(host, $"-NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"{script}\"", root, timeoutMilliseconds: 60000);
            Assert.True(result.ExitCode == 0, result.StandardOutput + Environment.NewLine + result.StandardError);
            if (withLoaderPackage)
            {
                Assert.Contains("DEVELOPMENT_IMPORT_OK", result.StandardOutput);
            }
            else
            {
                Assert.Contains("DEVELOPMENT_IMPORT_FAILED", result.StandardOutput);
                Assert.Contains("PowerForge.ModuleLoader package", result.StandardOutput);
            }
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }

    // A source bootstrapper has no packaged Lib to fall back to, so a missing or unloadable binary stops the import
    // even when the caller continues on errors; otherwise the module would import with none of its commands.
    [Theory]
    [InlineData(false, "Build the module project")]
    [InlineData(true, "AliasFixture")]
    [Trait("Category", "Integration")]
    public void DevelopmentBootstrapper_WithoutUsableBinary_FailsTheImport(bool binaryBuilt, string expectedMessage)
    {
        var host = FindExecutableOnPath(OperatingSystem.IsWindows() ? "pwsh.exe" : "pwsh");
        if (host is null) return;
        var root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "pf-development-unusable-" + Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            BuildDevelopmentFixture(root);
            var binary = Path.Combine(root, "Fixture", "bin", "Debug", "netstandard2.0", "AliasFixture.dll");
            if (binaryBuilt)
                File.WriteAllText(binary, "not an assembly");
            else
                Directory.Delete(Path.Combine(root, "Fixture", "bin"), recursive: true);

            var script = Path.Combine(root, "Test-DevelopmentImport.ps1");
            File.WriteAllText(script, """
try {
    Import-Module (Join-Path $PSScriptRoot 'AliasModule/AliasModule.psd1') -ErrorAction Continue 3>$null
} catch {
    'DEVELOPMENT_IMPORT_FAILED: ' + $_.Exception.Message
    return
}
'DEVELOPMENT_IMPORTED: ' + @(Get-Command -Module AliasModule).Count
""");
            var result = RunProcess(host, $"-NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"{script}\"", root, timeoutMilliseconds: 60000);
            Assert.True(result.ExitCode == 0, result.StandardOutput + Environment.NewLine + result.StandardError);
            Assert.Contains("DEVELOPMENT_IMPORT_FAILED", result.StandardOutput);
            Assert.Contains(expectedMessage, result.StandardOutput);
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }

    // The package and the packaged modules must carry the same loader: a byte-different copy with the V4 identity
    // would win or lose depending on which module a session imports first.
    [Fact]
    [Trait("Category", "Integration")]
    public void ModuleLoaderPackage_CarriesTheEmbeddedLoaderBuilds()
    {
        var root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "pf-loader-package-" + Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            var project = Path.Combine(FindRepositoryRoot(), "PowerForge.ModuleLoader", "PowerForge.ModuleLoader.csproj");
            var configuration = typeof(ModuleLoaderAssets).Assembly.Location.Contains($"{Path.DirectorySeparatorChar}Debug{Path.DirectorySeparatorChar}") ? "Debug" : "Release";
            var packed = RunProcess("dotnet", $"pack \"{project}\" -c {configuration} -o \"{root}\" -nologo -v:q {IsolatedBuildArguments}", root, timeoutMilliseconds: 300000);
            Assert.True(packed.ExitCode == 0, packed.StandardOutput + Environment.NewLine + packed.StandardError);

            var embedded = Path.Combine(root, "embedded");
            ModuleLoaderAssets.Write(embedded);
            using var archive = ZipFile.OpenRead(Directory.GetFiles(root, "PowerForge.ModuleLoader.*.nupkg").Single());
            Assert.Contains(archive.Entries, entry => entry.FullName == "build/PowerForge.ModuleLoader.targets");
            Assert.DoesNotContain(archive.Entries, entry => entry.FullName.StartsWith("lib/", StringComparison.Ordinal));
            foreach (var edition in new[] { "Core", "Desktop" })
            {
                var entry = archive.GetEntry($"tools/loader/{edition}/{ModuleLoaderAssets.FileName}");
                Assert.NotNull(entry);
                using var stream = entry!.Open();
                using var buffer = new MemoryStream();
                stream.CopyTo(buffer);
                Assert.Equal(File.ReadAllBytes(Path.Combine(embedded, edition, ModuleLoaderAssets.FileName)), buffer.ToArray());
            }
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }

    // AliasModule with a source bootstrapper that loads Fixture/bin/Debug/netstandard2.0, built and in place.
    private static string BuildDevelopmentFixture(string root)
    {
        var module = BuildAliasFixtureModule(root);
        var debug = Directory.CreateDirectory(Path.Combine(root, "Fixture", "bin", "Debug", "netstandard2.0")).FullName;
        File.Copy(Path.Combine(module, "Lib", "Core", "AliasFixture.dll"), Path.Combine(debug, "AliasFixture.dll"));
        Directory.Delete(Path.Combine(module, "Lib"), recursive: true);
        var options = new ModuleDevelopmentBinaryBootstrapperOptions(ModuleDevelopmentBinaryMode.Auto, Path.Combine(root, "Fixture", "bin"),
            "ALIAS_USE_DEV", "ALIAS_CONFIG", DevelopmentFrameworks, DevelopmentFrameworks);
        ModuleBootstrapperGenerator.Generate(module, "AliasModule",
            new ExportSet(Array.Empty<string>(), new[] { "Get-AliasFixture" }, new[] { "gaf" }),
            new[] { "AliasFixture.dll" }, handleRuntimes: false, useAssemblyLoadContext: true, developmentBinaries: options);
        File.WriteAllText(Path.Combine(module, "AliasModule.psd1"),
            "@{ RootModule = 'AliasModule.psm1'; ModuleVersion = '1.0.0'; GUID = '0b3a51f3-6d38-4c55-a5e5-6a2d6d1c2b77'; CmdletsToExport = @('Get-AliasFixture'); AliasesToExport = @('gaf'); FunctionsToExport = @() }");
        return module;
    }

    private static string FindRepositoryRoot([CallerFilePath] string sourceFile = "")
    {
        for (var directory = Path.GetDirectoryName(sourceFile); directory is not null; directory = Path.GetDirectoryName(directory))
        {
            if (File.Exists(Path.Combine(directory, "PowerForge.ModuleLoader", "PowerForge.ModuleLoader.csproj")))
                return directory;
        }
        throw new InvalidOperationException("The PSPublishModule repository root was not found from " + sourceFile);
    }
}
