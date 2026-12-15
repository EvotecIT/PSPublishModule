using System.Diagnostics;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Win32;

namespace PowerForge.Tests;

/// <summary>
/// Opt-in Windows Installer checks that a generated service MSI keeps the operator's service account, start type and
/// secret environment variable across a major upgrade. They install real packages, so they need elevation and
/// <c>POWERFORGE_RUN_MSI_INSTALL_TESTS=1</c>.
/// </summary>
[Collection(WindowsInstallerCollection.Name)]
public sealed class PowerForgeInstallerServiceUpgradeInstallTests
{
    private const string ServiceKey = @"SYSTEM\CurrentControlSet\Services\PowerForge.Proof";

    [Fact]
    public async Task MajorUpgrade_KeepsOperatorServiceSettingsAndSecret_WhenOptedIn()
    {
        if (!OperatingSystem.IsWindows() ||
            !string.Equals(Environment.GetEnvironmentVariable("POWERFORGE_RUN_MSI_INSTALL_TESTS"), "1", StringComparison.Ordinal))
        {
            return;
        }

        var root = Path.Combine(Path.GetTempPath(), "powerforge-msi-service-" + Guid.NewGuid().ToString("N"));
        var upgradeCode = Guid.NewGuid().ToString("B").ToUpperInvariant();
        var secret = "pf-secret-" + Guid.NewGuid().ToString("N");
        string? v1 = null;
        string? v2 = null;
        string? installed = null;
        var passed = false;
        Directory.CreateDirectory(root);
        try
        {
            v1 = await CompileAsync(root, "1.0.0", upgradeCode);
            v2 = await CompileAsync(root, "1.0.1", upgradeCode);

            var installLog = await RunMsiExecAsync(root, "install-v1.log", "/i", v1,
                @"SERVICE_ACCOUNT=NT AUTHORITY\LocalService", "API_KEY=" + secret);
            installed = v1;
            Assert.Equal(@"NT AUTHORITY\LocalService", ReadServiceValue("ObjectName"));
            Assert.NotNull(ReadServiceValue("FailureActions"));
            Assert.Equal(1, ReadServiceValue("FailureActionsOnNonCrashFailures"));
            Assert.Equal(secret, Environment.GetEnvironmentVariable("POWERFORGE_PROOF_API_KEY", EnvironmentVariableTarget.Machine));
            Assert.DoesNotContain(secret, await File.ReadAllTextAsync(installLog), StringComparison.Ordinal);
            AssertLocalServiceCanWrite(Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "PowerForge Service Proof"));

            // An operator changes the start type by hand; the upgrade gets no settings on the command line.
            Assert.Equal(0, await RunAsync("sc.exe", "config", "PowerForge.Proof", "start=", "demand"));
            var upgradeLog = await RunMsiExecAsync(root, "upgrade-v2.log", "/i", v2);
            installed = v2;

            Assert.Equal(3, ReadServiceValue("Start"));
            Assert.Equal(@"NT AUTHORITY\LocalService", ReadServiceValue("ObjectName"));
            Assert.Equal(secret, Environment.GetEnvironmentVariable("POWERFORGE_PROOF_API_KEY", EnvironmentVariableTarget.Machine));
            Assert.DoesNotContain(secret, await File.ReadAllTextAsync(upgradeLog), StringComparison.Ordinal);
            passed = true;
        }
        finally
        {
            // Only the last installed package is present: the upgrade already removed the older one.
            string? cleanupFailure = null;
            if (installed is not null)
            {
                try { await RunMsiExecAsync(root, "uninstall.log", "/x", installed); }
                catch (Exception ex) { cleanupFailure = ex.Message; }
            }

            // Keep the logs for any failure. A failed test body stays the reported failure.
            if (passed && cleanupFailure is null)
            {
                try { Directory.Delete(root, recursive: true); } catch { /* best effort */ }
            }

            if (passed && cleanupFailure is not null)
                Assert.Fail($"Uninstalling the test package failed; logs are in {root}. {cleanupFailure}");
        }
    }

    private static async Task<string> CompileAsync(string root, string version, string upgradeCode)
    {
        var versionRoot = Path.Combine(root, version);
        Directory.CreateDirectory(versionRoot);
        var payload = Path.Combine(versionRoot, "App.exe");
        await File.WriteAllBytesAsync(payload, new byte[] { 0x4D, 0x5A });

        var definition = PowerForgeInstallerServiceConfigurationTests.CreateServiceInstaller(payload, version, upgradeCode);
        var service = definition.Components.OfType<PowerForgeInstallerServiceComponent>().Single();
        service.ControlStart = "none"; // the payload is not a real service executable
        service.FirewallExceptions.Clear(); // compile tests cover the rule; keep the machine's firewall untouched

        var workspace = Path.Combine(versionRoot, "installer");
        var result = await new PowerForgeWixInstallerCompiler().CompileAsync(
            definition,
            new PowerForgeWixInstallerCompileRequest { WorkingDirectory = workspace });
        Assert.True(result.Succeeded, result.StdOut + Environment.NewLine + result.StdErr);
        return Assert.Single(
            Directory.GetFiles(workspace, "*.msi", SearchOption.AllDirectories),
            path => !path.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));
    }

    [SupportedOSPlatform("windows")]
    private static object? ReadServiceValue(string name)
    {
        using var key = Registry.LocalMachine.OpenSubKey(ServiceKey);
        return key?.GetValue(name);
    }

    [SupportedOSPlatform("windows")]
    private static void AssertLocalServiceCanWrite(string path)
    {
        var localService = new SecurityIdentifier(WellKnownSidType.LocalServiceSid, null);
        var rules = new DirectoryInfo(path).GetAccessControl().GetAccessRules(true, false, typeof(SecurityIdentifier));
        Assert.Contains(rules.Cast<FileSystemAccessRule>(), rule =>
            rule.AccessControlType == AccessControlType.Allow &&
            localService.Equals(rule.IdentityReference) &&
            ((rule.FileSystemRights & FileSystemRights.WriteData) != 0 || ((int)rule.FileSystemRights & 0x40000000) != 0));
    }

    private static async Task<string> RunMsiExecAsync(string root, string logName, string operation, string msi, params string[] properties)
    {
        var log = Path.Combine(root, logName);
        // msiexec only accepts NAME="value"; a fully quoted "NAME=value with spaces" token makes it show its help and return 1639.
        var arguments = string.Join(" ", new[] { operation, Quote(msi), "/qn", "/norestart", "/l*v", Quote(log) }
            .Concat(properties.Select(property =>
            {
                var separator = property.IndexOf('=');
                return property.Substring(0, separator + 1) + Quote(property.Substring(separator + 1));
            })));
        var exitCode = await RunAsync(new ProcessStartInfo("msiexec.exe", arguments));
        Assert.True(exitCode is 0 or 3010, $"Windows Installer returned {exitCode}. Log: {log}");
        return log;
    }

    private static string Quote(string value) => "\"" + value.Replace("\"", "\"\"") + "\"";

    private static Task<int> RunAsync(string fileName, params string[] arguments)
    {
        var startInfo = new ProcessStartInfo(fileName);
        foreach (var argument in arguments)
            startInfo.ArgumentList.Add(argument);
        return RunAsync(startInfo);
    }

    private static async Task<int> RunAsync(ProcessStartInfo startInfo)
    {
        var fileName = startInfo.FileName;
        startInfo.UseShellExecute = false;
        startInfo.CreateNoWindow = true;
        using var process = new Process { StartInfo = startInfo };
        Assert.True(process.Start(), $"Failed to start {fileName}.");
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            // Leave no msiexec behind: a running install holds the installer mutex for later tests.
            process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync();
            Assert.Fail($"{fileName} did not finish within 3 minutes and was stopped.");
        }

        return process.ExitCode;
    }
}
