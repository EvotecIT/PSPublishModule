using System.Diagnostics;
using System.Text.Json;

namespace PowerForge.Tests;

public sealed class ServicePackageFileCleanupTests
{
    [WindowsFact]
    public async Task InstallScriptMovesOnlyRecognisedFilesTheNewVersionNoLongerShips()
    {
        var root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "PowerForge.Tests", Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            var service = Directory.CreateDirectory(Path.Combine(root, "Install", "Service")).FullName;
            Write(service, "Svc.exe");
            Write(service, "appsettings.json");
            Write(service, @"Templates\Email\Mail.html");
            new DotNetPublishPipelineRunner(new NullLogger()).ServicePackager.TryCreateServicePackage(
                service,
                "svc",
                "win-x64",
                new DotNetPublishServicePackageOptions
                {
                    ServiceName = "Svc",
                    FileCleanup = new DotNetPublishServiceFileCleanupOptions
                    {
                        ProtectedPaths = new[] { "appsettings*.json", "*.admin-history", "Database" },
                        LegacyFiles = new[] { "*.xml", "sni.dll", "Email" }
                    }
                });

            // The previous version shipped Old.dll, a nested Admin copy and the history file next to the settings.
            File.WriteAllText(
                Path.Combine(service, "ServicePackage.Installed.json"),
                JsonSerializer.Serialize(new { Files = new[] { "Svc.exe", "Old.dll", @"Admin\Admin\pack.json", "appsettings.admin-history" } }));
            foreach (var old in new[] { "Old.dll", @"Admin\Admin\pack.json", "appsettings.admin-history", "Svc.xml", "sni.dll", @"Email\Old.html" })
                Write(service, old);
            // Files no version shipped, including one a legacy pattern would match below the top level.
            foreach (var unknown in new[] { "custom.txt", @"Database\Svc.db", @"Templates\Email\Custom.xml" })
                Write(service, unknown);

            await RunCleanup(service);

            var backups = Directory.GetDirectories(Path.Combine(root, "Install", "Backup"));
            var backup = Assert.Single(backups);
            Assert.StartsWith("Service-", Path.GetFileName(backup), StringComparison.Ordinal);
            Assert.Equal(
                new[] { @"Admin\Admin\pack.json", @"Email\Old.html", "Old.dll", "sni.dll", "Svc.xml" },
                ListFiles(backup));
            Assert.Equal(
                new[]
                {
                    "appsettings.admin-history", "appsettings.json", "custom.txt", @"Database\Svc.db",
                    "Install-Service.ps1", "ServicePackage.Installed.json", "ServicePackage.json", "Svc.exe",
                    @"Templates\Email\Custom.xml", @"Templates\Email\Mail.html", "Uninstall-Service.ps1"
                },
                ListFiles(service));
            Assert.False(Directory.Exists(Path.Combine(service, "Admin")));
            Assert.False(Directory.Exists(Path.Combine(service, "Email")));

            using (var state = JsonDocument.Parse(File.ReadAllText(Path.Combine(service, "ServicePackage.Installed.json"))))
            using (var metadata = JsonDocument.Parse(File.ReadAllText(Path.Combine(service, "ServicePackage.json"))))
            {
                Assert.Equal(
                    metadata.RootElement.GetProperty("Files").EnumerateArray().Select(file => file.GetString()).OrderBy(file => file, StringComparer.OrdinalIgnoreCase),
                    state.RootElement.GetProperty("Files").EnumerateArray().Select(file => file.GetString()).OrderBy(file => file, StringComparer.OrdinalIgnoreCase));
            }

            // Reinstalling the same version finds nothing to move.
            await RunCleanup(service);
            Assert.Single(Directory.GetDirectories(Path.Combine(root, "Install", "Backup")));
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { /* best effort */ }
        }
    }

    [WindowsFact]
    public async Task ARecordedFileBelowAJunctionIsNeverMoved()
    {
        var root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "PowerForge.Tests", Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            var service = CreateCleanupService(root);
            var outside = Directory.CreateDirectory(Path.Combine(root, "Outside")).FullName;
            Write(outside, "Old.html");
            await RunProcess("cmd.exe", "/c", "mklink", "/J", Path.Combine(service, "Email"), outside);
            File.WriteAllText(
                Path.Combine(service, "ServicePackage.Installed.json"),
                JsonSerializer.Serialize(new { Files = new[] { "Svc.exe", @"Email\Old.html" } }));

            await RunCleanup(service);

            Assert.True(File.Exists(Path.Combine(outside, "Old.html")));
            Assert.False(Directory.Exists(Path.Combine(root, "Install", "Backup")));
        }
        finally
        {
            var junction = Path.Combine(root, "Install", "Service", "Email");
            if (Directory.Exists(junction)) Directory.Delete(junction);
            try { Directory.Delete(root, recursive: true); } catch { /* best effort */ }
        }
    }

    // v2 records a UTF-8 filename with -SkipFileCleanup; v3 must read it back to retire it.
    [WindowsFact]
    public async Task AnInstallThatSkipsCleanupStillRecordsItsFiles()
    {
        var root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "PowerForge.Tests", Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            var service = CreateCleanupService(root);
            const string onlyV2File = "Résumé.dll";
            Write(service, onlyV2File);
            DotNetServicePackager.RefreshPackageFileList(service);
            // v1 shipped Old.dll; v2 doesn't.
            Write(service, "Old.dll");
            File.WriteAllText(
                Path.Combine(service, "ServicePackage.Installed.json"),
                JsonSerializer.Serialize(new { Files = new[] { "Svc.exe", "Old.dll" } }));

            await RunCleanup(service, recordOnly: true);

            Assert.True(File.Exists(Path.Combine(service, "Old.dll")));
            var metadataPath = Path.Combine(service, "ServicePackage.json");
            var metadata = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(metadataPath))!.AsObject();
            metadata["Files"] = new System.Text.Json.Nodes.JsonArray(
                metadata["Files"]!.AsArray().Select(file => file!.GetValue<string>()).Where(file => file != onlyV2File)
                    .Select(file => (System.Text.Json.Nodes.JsonNode?)file).ToArray());
            File.WriteAllText(metadataPath, metadata.ToJsonString());

            await RunCleanup(service);

            var backup = Assert.Single(Directory.GetDirectories(Path.Combine(root, "Install", "Backup")));
            Assert.Equal(new[] { "Old.dll", onlyV2File }, ListFiles(backup));
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { /* best effort */ }
        }
    }

    // A configuration belongs to the administrator: recording it would let a later version move it away.
    [WindowsFact]
    public async Task AConfigurationIsNeverRecordedAsAShippedFile()
    {
        var root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "PowerForge.Tests", Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            var service = CreateCleanupService(root);
            Write(service, "logging.json");
            Write(service, "Old.dll");
            var metadataPath = Path.Combine(service, "ServicePackage.json");
            var metadata = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(metadataPath))!.AsObject();
            metadata["ConfigBootstrapRetainedFiles"] = new System.Text.Json.Nodes.JsonArray("logging.json");
            File.WriteAllText(metadataPath, metadata.ToJsonString());
            var recordPath = Path.Combine(service, "ServicePackage.Installed.json");
            File.WriteAllText(recordPath, JsonSerializer.Serialize(new { Files = new[] { "logging.json", "Old.dll" } }));

            await RunCleanup(service, recordOnly: true);

            using var record = JsonDocument.Parse(File.ReadAllText(recordPath));
            var files = record.RootElement.GetProperty("Files").EnumerateArray().Select(file => file.GetString()).ToArray();
            Assert.Contains("Old.dll", files);
            Assert.DoesNotContain("logging.json", files);
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { /* best effort */ }
        }
    }

    private static string CreateCleanupService(string root)
    {
        var service = Directory.CreateDirectory(Path.Combine(root, "Install", "Service")).FullName;
        Write(service, "Svc.exe");
        new DotNetPublishPipelineRunner(new NullLogger()).ServicePackager.TryCreateServicePackage(
            service,
            "svc",
            "win-x64",
            new DotNetPublishServicePackageOptions
            {
                ServiceName = "Svc",
                FileCleanup = new DotNetPublishServiceFileCleanupOptions { Enabled = true }
            });
        return service;
    }

    private static async Task RunProcess(string fileName, params string[] arguments)
    {
        var start = new ProcessStartInfo(fileName) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        Assert.True(process.ExitCode == 0, $"{fileName} exit {process.ExitCode}: {await output}{await error}");
    }

    private static void Write(string root, string relativePath)
    {
        var path = Path.Combine(root, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, relativePath);
    }

    private static string[] ListFiles(string root)
        => Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(root, path))
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
            .ToArray();

    // Loads the generated script's own cleanup functions, so registration is never reached.
    private static async Task RunCleanup(string service, bool recordOnly = false)
    {
        const string runner = """
            param([string]$Script, [string]$Root, [switch]$RecordOnly)
            $ErrorActionPreference = 'Stop'
            $ast = [System.Management.Automation.Language.Parser]::ParseFile($Script, [ref]$null, [ref]$null)
            $functions = $ast.FindAll({ param($node) $node -is [System.Management.Automation.Language.FunctionDefinitionAst] }, $false)
            foreach ($function in $functions) { . ([scriptblock]::Create($function.Extent.Text)) }
            Invoke-ServicePackageFileCleanup -Root $Root -RecordOnly:$RecordOnly
            """;
        var runnerPath = Path.Combine(Path.GetDirectoryName(service)!, "Run-Cleanup.ps1");
        File.WriteAllText(runnerPath, runner);
        try
        {
            var start = new ProcessStartInfo("powershell.exe")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            foreach (var argument in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", runnerPath, "-Script", Path.Combine(service, "Install-Service.ps1"), "-Root", service })
                start.ArgumentList.Add(argument);
            if (recordOnly)
                start.ArgumentList.Add("-RecordOnly");
            using var process = Process.Start(start)!;
            var output = process.StandardOutput.ReadToEndAsync();
            var error = process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();
            Assert.True(process.ExitCode == 0 && (await error).Length == 0, $"Exit {process.ExitCode}: {await output}{await error}");
        }
        finally
        {
            File.Delete(runnerPath);
        }
    }
}
