using System.Diagnostics;
using System.Runtime.Versioning;
using Microsoft.Win32;

namespace PowerForge.Tests;

/// <summary>
/// Installs real per-user packages, so it needs no elevation. Opt in with POWERFORGE_RUN_MSI_INSTALL_TESTS=1.
/// </summary>
[SupportedOSPlatform("windows")]
[Collection(WindowsInstallerCollection.Name)]
public sealed class PowerForgeInstallerRememberedFolderInstallTests
{
    [Fact]
    public async Task MajorUpgrade_KeepsCustomFolderAndSettings_AndCommandLineMovesIt_WhenOptedIn()
    {
        if (!OperatingSystem.IsWindows() ||
            !string.Equals(Environment.GetEnvironmentVariable("POWERFORGE_RUN_MSI_INSTALL_TESTS"), "1", StringComparison.Ordinal))
        {
            return;
        }

        var testId = Guid.NewGuid().ToString("N");
        var root = Path.Combine(Path.GetTempPath(), "powerforge-msi-remember-" + testId);
        var firstFolder = Path.Combine(root, "first-location") + Path.DirectorySeparatorChar;
        var movedFolder = Path.Combine(root, "moved-location") + Path.DirectorySeparatorChar;
        var productName = "PowerForge Remembered Folder Proof " + testId;
        var settingsKey = @"Software\Evotec\" + productName;
        var upgradeCode = Guid.NewGuid().ToString("B").ToUpperInvariant();
        var packages = new List<string>();

        Directory.CreateDirectory(root);
        try
        {
            foreach (var version in new[] { "1.0.0", "1.0.1", "1.0.2" })
                packages.Add(await CompileAsync(root, productName, version, upgradeCode));

            var installLog = await RunMsiExecAsync(root, "v1.log", "/i", packages[0],
                "INSTALLFOLDER=" + firstFolder, "DATA_DIR=D:\\CustomData");
            Assert.True(File.Exists(Path.Combine(firstFolder, "probe.exe")));
            Assert.Equal("D:\\CustomData", ReadSetting(settingsKey, "DATA_DIR"));
            // A Quiet action copies the program's output into the MSI log; a direct EXE action would not.
            Assert.Contains(
                File.ReadLines(installLog),
                line => line.Contains("WixQuietExec:", StringComparison.Ordinal) &&
                        line.Contains(Environment.UserName, StringComparison.OrdinalIgnoreCase));

            await RunMsiExecAsync(root, "v2.log", "/i", packages[1]);
            Assert.True(File.Exists(Path.Combine(firstFolder, "probe.exe")));
            Assert.Equal(firstFolder, ReadSetting(settingsKey, "InstallFolder"));
            Assert.Equal("D:\\CustomData", ReadSetting(settingsKey, "DATA_DIR"));

            await RunMsiExecAsync(root, "v3.log", "/i", packages[2], "INSTALLFOLDER=" + movedFolder);
            Assert.True(File.Exists(Path.Combine(movedFolder, "probe.exe")));
            Assert.False(File.Exists(Path.Combine(firstFolder, "probe.exe")));
            Assert.Equal(movedFolder, ReadSetting(settingsKey, "InstallFolder"));
            Assert.Equal("D:\\CustomData", ReadSetting(settingsKey, "DATA_DIR"));
        }
        finally
        {
            foreach (var package in Enumerable.Reverse(packages))
                await TryRunMsiExecAsync(root, "uninstall-" + Path.GetFileNameWithoutExtension(package) + ".log", "/x", package);
            try
            {
                Registry.CurrentUser.DeleteSubKeyTree(settingsKey, throwOnMissingSubKey: false);
            }
            catch
            {
                // Best-effort cleanup keeps the original assertion as the useful failure.
            }

            TryDeleteDirectory(root);
        }
    }

    private static string? ReadSetting(string key, string name)
    {
        using var settings = Registry.CurrentUser.OpenSubKey(key);
        return settings?.GetValue(name) as string;
    }

    private static async Task<string> CompileAsync(string root, string productName, string version, string upgradeCode)
    {
        var versionRoot = Path.Combine(root, version);
        Directory.CreateDirectory(versionRoot);
        var probe = Path.Combine(versionRoot, "probe.exe");
        File.Copy(Path.Combine(Environment.SystemDirectory, "whoami.exe"), probe);

        var definition = new PowerForgeInstallerDefinition
        {
            Product =
            {
                Name = productName,
                Manufacturer = "Evotec",
                Version = version,
                UpgradeCode = upgradeCode,
                Scope = PowerForgeInstallerScope.PerUser
            },
            UseCompanyFolder = false,
            InstallDirectoryName = "Remembered Folder Proof"
        };
        definition.Inputs.Add(new PowerForgeInstallerInput
        {
            Id = "DataDirectory",
            PropertyName = "DATA_DIR",
            Kind = PowerForgeInstallerInputKind.FolderPath,
            DefaultValue = "auto",
            Required = true,
            Remember = true
        });
        definition.Components.Add(new PowerForgeInstallerFileComponent
        {
            Id = "ProbeComponent",
            DirectoryRefId = "INSTALLFOLDER",
            Guid = "*",
            FileId = "ProbeExe",
            Source = probe,
            Name = "probe.exe"
        });
        definition.ExecutableActions.Add(new PowerForgeInstallerExecutableAction
        {
            Id = "RunProbe",
            FileRef = "ProbeExe",
            Arguments = "/user",
            Condition = "NOT REMOVE=\"ALL\"",
            Host = PowerForgeInstallerExecutableActionHost.Quiet,
            HideTarget = false
        });

        var workspace = new PowerForgeWixInstallerCompiler().PrepareWorkspace(
            definition,
            new PowerForgeWixInstallerCompileRequest
            {
                WorkingDirectory = Path.Combine(versionRoot, "installer"),
                ProjectFileName = "RememberedFolderProof.wixproj"
            });
        // Per-user packages place files in the user profile, and the generated file components use the file as key
        // path. ICE38 and ICE64 reject that layout; this proof is about folder memory and hidden actions, so it
        // suppresses only those two rules instead of requiring an elevated per-machine install.
        var project = System.Xml.Linq.XDocument.Load(workspace.ProjectPath);
        project.Root!.Element("PropertyGroup")!.Add(new System.Xml.Linq.XElement("SuppressIces", "ICE38;ICE64"));
        project.Save(workspace.ProjectPath);
        using var build = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = "dotnet",
                WorkingDirectory = workspace.WorkingDirectory,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            }
        };
        foreach (var argument in new[] { "build", workspace.ProjectPath, "-c", "Release", "--nologo" })
            build.StartInfo.ArgumentList.Add(argument);
        Assert.True(build.Start(), "Failed to start the WiX build.");
        var output = build.StandardOutput.ReadToEndAsync();
        var errors = build.StandardError.ReadToEndAsync();
        await WaitOrStopAsync(build, TimeSpan.FromMinutes(5), "WiX build");
        Assert.True(build.ExitCode == 0, $"WiX build failed for {version}.{Environment.NewLine}{await output}{Environment.NewLine}{await errors}");

        return Assert.Single(
            Directory.GetFiles(workspace.WorkingDirectory, "*.msi", SearchOption.AllDirectories),
            path => !path.Contains(
                Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar,
                StringComparison.OrdinalIgnoreCase));
    }

    private static async Task<string> RunMsiExecAsync(
        string root,
        string logName,
        string operation,
        string package,
        params string[] properties)
    {
        var logPath = Path.Combine(root, logName);
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = "msiexec.exe",
                UseShellExecute = false,
                CreateNoWindow = true
            }
        };
        process.StartInfo.ArgumentList.Add(operation);
        process.StartInfo.ArgumentList.Add(package);
        process.StartInfo.ArgumentList.Add("/qn");
        process.StartInfo.ArgumentList.Add("/norestart");
        process.StartInfo.ArgumentList.Add("/l*v");
        process.StartInfo.ArgumentList.Add(logPath);
        foreach (var property in properties)
            process.StartInfo.ArgumentList.Add(property);

        Assert.True(process.Start(), "Failed to start Windows Installer.");
        await WaitOrStopAsync(process, TimeSpan.FromMinutes(3), "Windows Installer");
        Assert.True(process.ExitCode is 0 or 3010, $"Windows Installer returned {process.ExitCode}. Log: {logPath}");
        return logPath;
    }

    /// <summary>
    /// A cancelled wait leaves the process running, so stop it before cleanup starts deleting what it still uses.
    /// </summary>
    private static async Task WaitOrStopAsync(Process process, TimeSpan limit, string description)
    {
        using var timeout = new CancellationTokenSource(limit);
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync();
            throw new TimeoutException($"{description} did not finish within {limit.TotalMinutes} minutes and was stopped.");
        }
    }

    private static async Task TryRunMsiExecAsync(string root, string logName, string operation, string package)
    {
        try
        {
            await RunMsiExecAsync(root, logName, operation, package);
        }
        catch
        {
            // Best-effort cleanup keeps the original assertion as the useful failure.
        }
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch
        {
            // Best-effort cleanup for installer test artifacts.
        }
    }
}
