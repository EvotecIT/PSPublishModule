using System.Diagnostics;
using System.Text.Json;

namespace PowerForge.Tests;

/// <summary>
/// Runs the generated Deploy-Service.ps1 and Install-Service.ps1 on real files and permissions. Only the commands that
/// reach the service manager are replaced, and this user stands in for the administrators.
/// </summary>
public sealed class ServiceDeploymentProcessTests : IClassFixture<ServiceDeploymentProcessTests.ServiceProgram>, IDisposable
{
    private const string LocalService = "S-1-5-19";
    private const string LocalSystem = "S-1-5-18";
    private const string Users = "S-1-5-32-545";

    private readonly string _root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "PowerForge.Tests", Guid.NewGuid().ToString("N"))).FullName;
    private readonly ServiceProgram _program;
    private readonly string _package;
    private readonly string _installed;

    public ServiceDeploymentProcessTests(ServiceProgram program)
    {
        _program = program;
        _package = Path.Combine(_root, "Package");
        _installed = Path.Combine(_root, "Installed");
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { /* best effort */ }
    }

    [WindowsTheory]
    [InlineData("powershell.exe")]
    [InlineData("pwsh")]
    public async Task ANewServiceGetsAProtectedFolderAndAConfigurationToEdit(string powerShell)
    {
        CreatePackage(protectedFolder: true);

        var outcome = await Deploy(powerShell, ("InstallPath", _installed), ("Account", "LocalService"));

        Assert.Null(outcome.Error);
        Assert.Equal("Stopped", outcome.Service!.State);
        Assert.Equal(@"NT AUTHORITY\LocalService", outcome.Service.StartName);
        Assert.Equal("example", Read("settings.json"));
        // A service starts in the system folder, so a path relative to the program would not be found.
        Assert.Contains($"--config \"{Path.Combine(_installed, "settings.json")}\"", outcome.Service.PathName, StringComparison.Ordinal);
        Assert.Contains(outcome.Warnings, warning => warning.Contains($"Edit {Path.Combine(_installed, "settings.json")}", StringComparison.Ordinal));
        Assert.Equal(new[] { LocalSystem, LocalService, "me" }.Order(), outcome.Access[""].Keys.Order());
        Assert.Equal("ReadAndExecute, Synchronize", outcome.Access[""][LocalService]);
        Assert.StartsWith("Modify", outcome.Access["Output"][LocalService], StringComparison.Ordinal);
        Assert.StartsWith("Modify", outcome.Access["Logs"][LocalService], StringComparison.Ordinal);
        Assert.Equal("ReadAndExecute, Synchronize", outcome.Access["settings.json"][LocalService]);
    }

    [WindowsFact]
    public async Task AVirtualAccountNeedsNoPasswordAndANewServiceWithItsConfigurationStarts()
    {
        CreatePackage(protectedFolder: true, delayedAutoStart: true);
        Write(_installed, "settings.json", "mine");

        var outcome = await Deploy("powershell.exe", ("InstallPath", _installed), ("Account", @"NT SERVICE\Svc"));

        Assert.Null(outcome.Error);
        Assert.Equal("Running", outcome.Service!.State);
        Assert.Equal(@"NT SERVICE\Svc", outcome.Service.StartName);
        Assert.Equal("mine", Read("settings.json"));
        Assert.Contains(outcome.Access["Output"], rule => rule.Key.StartsWith("S-1-5-80-", StringComparison.Ordinal) && rule.Value.StartsWith("Modify", StringComparison.Ordinal));
        Assert.Contains("sc config Svc start= delayed-auto", outcome.Log);
    }

    [WindowsFact]
    public async Task AProtectedFolderIsNotTakenFromOtherFiles()
    {
        CreatePackage(protectedFolder: true);
        Write(_installed, "other.txt", "other");

        var outcome = await Deploy("powershell.exe", ("InstallPath", _installed));

        Assert.Contains("has files of something else", outcome.Error, StringComparison.Ordinal);
        Assert.Null(outcome.Service);
        Assert.Equal(new[] { "other.txt" }, ListInstalled());
    }

    [WindowsFact]
    public async Task AConfigurationOutsideTheInstallationIsMadeThereAndNotBesideTheProgram()
    {
        CreatePackage();
        var config = Path.Combine(_root, "Data", "settings.json");

        var outcome = await Deploy("powershell.exe", ("InstallPath", _installed), ("ConfigPath", config));

        Assert.Null(outcome.Error);
        Assert.Equal("example", File.ReadAllText(config));
        Assert.False(File.Exists(Path.Combine(_installed, "settings.json")));
        Assert.Contains($"--config \"{config}\"", outcome.Service!.PathName, StringComparison.Ordinal);
    }

    [WindowsTheory]
    [InlineData("powershell.exe", "Running")]
    [InlineData("pwsh", "Stopped")]
    public async Task AnUpdateKeepsWhatBelongsToTheInstallation(string powerShell, string state)
    {
        CreatePackage(protectedFolder: true);
        InstallEarlierVersion(state);

        var outcome = await Deploy(powerShell);

        Assert.Null(outcome.Error);
        Assert.Equal(state, outcome.Service!.State);
        Assert.Equal(@"CONTOSO\svc", outcome.Service.StartName);
        Assert.Contains("--label \"kept value\"", outcome.Service.PathName, StringComparison.Ordinal);
        Assert.Equal("new", Read("Svc.dll"));
        Assert.Equal("mine", Read("settings.json"));
        Assert.Equal("state", Read(@"Output\state.db"));
        Assert.False(File.Exists(Path.Combine(_installed, "Retired.dll")));
        Assert.False(Directory.Exists(Path.Combine(_installed, ".rollback")));
        Assert.DoesNotContain("settings.json", InstalledRecord());
        // The permissions stay, and the warning names the switch.
        Assert.Contains(Users, outcome.Access[""].Keys);
        Assert.Contains(outcome.Warnings, warning => warning.Contains("Ordinary users can change files", StringComparison.Ordinal) && warning.Contains("-ProtectFolder", StringComparison.Ordinal));
    }

    [WindowsFact]
    public async Task ProtectFolderReplacesThePermissionsOfAnInstalledService()
    {
        CreatePackage(protectedFolder: true);
        InstallEarlierVersion(startName: @"NT AUTHORITY\LocalService");

        var outcome = await Deploy("powershell.exe", ("ProtectFolder", "$true"));

        Assert.Null(outcome.Error);
        Assert.Equal(new[] { LocalSystem, LocalService, "me" }.Order(), outcome.Access[""].Keys.Order());
        Assert.DoesNotContain(Users, outcome.Access["Output"].Keys);
        Assert.StartsWith("Modify", outcome.Access["Output"][LocalService], StringComparison.Ordinal);
        Assert.DoesNotContain(outcome.Warnings, warning => warning.Contains("Ordinary users", StringComparison.Ordinal));
    }

    [WindowsTheory]
    [InlineData("start")]
    [InlineData("exit")]
    public async Task AFailedUpdatePutsTheEarlierVersionBack(string failure)
    {
        CreatePackage(protectedFolder: true);
        InstallEarlierVersion(startName: @"CONTOSO\svc$");
        var before = ReadInstalled();

        var outcome = await Deploy("powershell.exe", failure, ("Account", "LocalService"));

        Assert.NotNull(outcome.Error);
        Assert.Equal(before, ReadInstalled());
        Assert.Equal("Running", outcome.Service!.State);
        Assert.Equal(@"CONTOSO\svc$", outcome.Service.StartName);
        Assert.Equal("Earlier", outcome.Service.DisplayName);
        Assert.Equal(EarlierCommandLine, outcome.Service.PathName);
        Assert.Empty(Directory.GetDirectories(Path.Combine(_root, "Backup")));
    }

    [WindowsFact]
    public async Task AFailedChangeFromAnAccountWithAPasswordSaysWhatIsLeftToDo()
    {
        CreatePackage();
        InstallEarlierVersion();

        var outcome = await Deploy("powershell.exe", "start", ("Account", "LocalService"));

        Assert.Contains(@"Set the account CONTOSO\svc with its password", outcome.Error, StringComparison.Ordinal);
        Assert.Equal("Stopped", outcome.Service!.State);
        Assert.Equal("old", Read("Svc.dll"));
    }

    [WindowsFact]
    public async Task AConfigurationThatTheNewVersionCannotReadStopsTheUpdate()
    {
        CreatePackage(protectedFolder: true);
        InstallEarlierVersion();
        Write(_installed, "settings.json", "broken");

        var outcome = await Deploy("powershell.exe");

        Assert.Contains("can't read its configuration", outcome.Error, StringComparison.Ordinal);
        Assert.Equal("Running", outcome.Service!.State);
        Assert.Equal("old", Read("Svc.dll"));
    }

    [WindowsTheory]
    [InlineData("Stopped", "none")]
    [InlineData("Running", "start")]
    public async Task AnInterruptedUpdateRemembersTheVersionAndStateBeforeIt(string state, string failure)
    {
        CreatePackage();
        InstallEarlierVersion(state);
        // The power went out after the files were copied: the service is stopped and only .rollback has the old version.
        Write(_installed, @".rollback\Files\Svc.dll", "old");
        Write(_installed, @".rollback\Service.json", JsonSerializer.Serialize(new
        {
            PathName = EarlierCommandLine, StartName = @"CONTOSO\svc", DisplayName = "Earlier", State = state, CleanupFolders = Array.Empty<string>()
        }));
        Write(_installed, "Svc.dll", "new");
        _service = _service! with { State = "Stopped", PathName = _service.PathName + " --changed" };

        var outcome = await Deploy("powershell.exe", failure);

        Assert.Equal(state, outcome.Service!.State);
        Assert.Equal(failure == "none" ? "new" : "old", Read("Svc.dll"));
        Assert.Equal(failure == "none", outcome.Service.PathName.Contains("--changed", StringComparison.Ordinal));
        Assert.False(Directory.Exists(Path.Combine(_installed, ".rollback")));
    }

    [WindowsTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WhatIfChangesNothing(bool update)
    {
        CreatePackage(protectedFolder: true);
        if (update) InstallEarlierVersion();
        var before = ReadInstalled();
        var service = _service;

        var outcome = await Deploy("powershell.exe", ("InstallPath", _installed), ("WhatIf", "$true"));

        Assert.Null(outcome.Error);
        Assert.Equal(before, ReadInstalled());
        Assert.Equal(service, outcome.Service);
        Assert.Empty(outcome.Log);
    }

    [WindowsFact]
    public async Task TheServiceOfAnotherProgramIsLeftAlone()
    {
        CreatePackage();
        InstallEarlierVersion();
        _service = _service! with { PathName = @"""C:\Other\Other.exe"" --config settings.json" };

        var outcome = await Deploy("powershell.exe");

        Assert.Contains("isn't the Svc.exe of this package", outcome.Error, StringComparison.Ordinal);
        Assert.Empty(outcome.Log);
    }

    private ServiceState? _service;

    private string EarlierCommandLine => $"\"{Path.Combine(_installed, "Svc.exe")}\" --config settings.json --label \"kept value\"";

    private void CreatePackage(bool protectedFolder = false, bool delayedAutoStart = false)
    {
        Directory.CreateDirectory(_package);
        File.Copy(_program.Path, Path.Combine(_package, "Svc.exe"));
        Write(_package, "Svc.dll", "new");
        Write(_package, "Added.dll", "new");
        Write(_package, "settings.example.json", "example");
        new DotNetPublishPipelineRunner(new NullLogger()).ServicePackager.TryCreateServicePackage(
            _package,
            "svc",
            "win-x64",
            new DotNetPublishServicePackageOptions
            {
                ServiceName = "Svc",
                ExecutablePath = "Svc.exe",
                Arguments = "--config settings.json",
                GenerateInstallScript = false,
                DelayedAutoStart = delayedAutoStart,
                ConfigBootstrap = new[] { new DotNetPublishConfigBootstrapRule { SourcePath = "settings.example.json", DestinationPath = "settings.json" } },
                FileCleanup = new DotNetPublishServiceFileCleanupOptions { LegacyFiles = new[] { "Retired.dll" } },
                Deployment = new DotNetPublishServiceDeploymentOptions
                {
                    ProtectedFolder = protectedFolder
                        ? new DotNetPublishServiceProtectedFolderOptions { WritablePaths = new[] { "Logs" }, WritablePathsCommand = new[] { "--folders" } }
                        : null
                }
            });
    }

    private void InstallEarlierVersion(string state = "Running", string startName = @"CONTOSO\svc")
    {
        Directory.CreateDirectory(_installed);
        Directory.CreateDirectory(Path.Combine(_root, "Backup"));
        File.Copy(_program.Path, Path.Combine(_installed, "Svc.exe"));
        Write(_installed, "Svc.dll", "old");
        Write(_installed, "Retired.dll", "old");
        Write(_installed, "settings.json", "mine");
        Write(_installed, @"Output\state.db", "state");
        _service = new ServiceState("Svc", EarlierCommandLine, startName, "Earlier", state, "Auto");
    }

    private Task<Outcome> Deploy(string powerShell, params (string Name, string Value)[] parameters)
        => Deploy(powerShell, "none", parameters);

    private async Task<Outcome> Deploy(string powerShell, string failure, params (string Name, string Value)[] parameters)
    {
        // Without elevation the administrators are replaced by this user and the check for elevation is skipped.
        var script = File.ReadAllText(Path.Combine(_package, "Deploy-Service.ps1"));
        const string check = "if (-not ([Security.Principal.WindowsPrincipal]";
        Assert.Contains(check, script, StringComparison.Ordinal);
        Assert.Contains("'S-1-5-32-544'", script, StringComparison.Ordinal);
        File.WriteAllText(Path.Combine(_package, "Deploy-Service.ps1"), script
            .Replace(check, "if ($false -and -not ([Security.Principal.WindowsPrincipal]", StringComparison.Ordinal)
            .Replace("'S-1-5-32-544'", "([Security.Principal.WindowsIdentity]::GetCurrent().User)", StringComparison.Ordinal));

        Write(_root, "Input.json", JsonSerializer.Serialize(new { Service = _service, Failure = failure, Installed = _installed, Parameters = parameters.ToDictionary(p => p.Name, p => p.Value) }));
        Write(_root, "Run.ps1", Harness);
        var start = new ProcessStartInfo(powerShell) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", Path.Combine(_root, "Run.ps1") }) start.ArgumentList.Add(argument);
        // PowerShell 7 hands its module path to Windows PowerShell, which can't load those modules.
        start.Environment.Remove("PSModulePath");
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        try { await process.WaitForExitAsync(timeout.Token); }
        catch (OperationCanceledException) { process.Kill(entireProcessTree: true); throw; }
        var result = Path.Combine(_root, "Output.json");
        Assert.True(process.ExitCode == 0 && File.Exists(result), await output + Environment.NewLine + await error);
        return JsonSerializer.Deserialize<Outcome>(File.ReadAllText(result))!;
    }

    private string Read(string relativePath) => File.ReadAllText(Path.Combine(_installed, relativePath)).Trim();

    private string[] ListInstalled()
        => Directory.Exists(_installed)
            ? Directory.EnumerateFiles(_installed, "*", SearchOption.AllDirectories).Select(path => Path.GetRelativePath(_installed, path)).Order(StringComparer.Ordinal).ToArray()
            : Array.Empty<string>();

    private string[] ReadInstalled()
        => ListInstalled().Select(path => path + "=" + Convert.ToBase64String(File.ReadAllBytes(Path.Combine(_installed, path)))).ToArray();

    private string[] InstalledRecord()
    {
        using var record = JsonDocument.Parse(Read("ServicePackage.Installed.json"));
        return record.RootElement.GetProperty("Files").EnumerateArray().Select(file => file.GetString()!).ToArray();
    }

    private static void Write(string root, string relativePath, string content)
    {
        var path = Path.Combine(root, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    public sealed record ServiceState(string Name, string PathName, string StartName, string DisplayName, string State, string StartMode);

    public sealed record Outcome(string? Error, string[] Warnings, string[] Log, ServiceState? Service, Dictionary<string, Dictionary<string, string>> Access);

    /// <summary>A program that prints the folders in its configuration, and refuses a broken one.</summary>
    public sealed class ServiceProgram : IDisposable
    {
        private readonly string _root = Directory.CreateDirectory(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "PowerForge.Tests", Guid.NewGuid().ToString("N"))).FullName;

        public ServiceProgram()
        {
            if (!OperatingSystem.IsWindows()) return;
            File.WriteAllText(System.IO.Path.Combine(_root, "Build.ps1"), """
                Add-Type -OutputType ConsoleApplication -OutputAssembly (Join-Path $PSScriptRoot 'Svc.exe') -TypeDefinition @'
                public static class Program {
                    public static int Main(string[] args) {
                        if (args.Length != 3 || args[0] != "--folders" || args[1] != "--config") return 2;
                        if (System.IO.File.ReadAllText(args[2]).StartsWith("broken")) return 1;
                        System.Console.WriteLine(System.IO.Path.Combine(System.IO.Path.GetDirectoryName(args[2]), "Output"));
                        return 0;
                    }
                }
                '@
                """);
            var start = new ProcessStartInfo("powershell.exe") { UseShellExecute = false, CreateNoWindow = true };
            foreach (var argument in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", System.IO.Path.Combine(_root, "Build.ps1") }) start.ArgumentList.Add(argument);
            start.Environment.Remove("PSModulePath");
            using var process = Process.Start(start)!;
            process.WaitForExit();
            Assert.True(File.Exists(Path), "The test program was not built.");
        }

        public string Path => System.IO.Path.Combine(_root, "Svc.exe");

        public void Dispose() => Directory.Delete(_root, recursive: true);
    }

    private const string Harness = """
        $ErrorActionPreference = 'Stop'
        $in = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'Input.json') -Raw -Encoding UTF8 | ConvertFrom-Json
        $global:failure = $in.Failure
        $global:installed = $in.Installed
        $global:svc = $in.Service
        $global:log = @()
        $me = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
        & icacls.exe $PSScriptRoot /grant '*S-1-5-32-545:(OI)(CI)(M)' | Out-Null

        function global:Test-NewVersion { (Get-Content -LiteralPath (Join-Path $global:installed 'Svc.dll') -Raw).Trim() -eq 'new' }
        function global:Get-CimInstance { param($ClassName, $Filter) if ($global:svc) { $global:svc.PSObject.Copy() } }
        function global:Get-Service {
            param($Name, $ErrorAction)
            if ($global:svc) { [pscustomobject]@{ Name = $Name; Status = $global:svc.State } | Add-Member -MemberType ScriptMethod -Name WaitForStatus -Value { } -PassThru }
        }
        function global:Stop-Service { param($Name, [switch]$Force, $ErrorAction) $global:log += "stop $Name"; $global:svc.State = 'Stopped' }
        function global:Start-Service {
            param($Name)
            $global:log += "start $Name"
            if ($global:failure -eq 'start' -and (Test-NewVersion)) { throw 'The service did not start.' }
            $global:svc.State = if ($global:failure -eq 'exit' -and (Test-NewVersion)) { 'Stopped' } else { 'Running' }
        }
        function global:Start-Sleep { param($Seconds) }
        function global:Get-Credential { throw 'No password may be asked for.' }
        function global:Set-Service { param($Name, $DisplayName, $Description) if ($DisplayName) { $global:svc.DisplayName = $DisplayName } }
        function global:New-Service {
            param($Name, $BinaryPathName, $DisplayName, $Description, $StartupType, $Credential)
            $global:log += "create $Name"
            $global:svc = [pscustomobject]@{ Name = $Name; PathName = $BinaryPathName; StartName = 'LocalSystem'; DisplayName = $DisplayName; State = 'Stopped'; StartMode = 'Auto' }
        }
        function global:Invoke-CimMethod {
            param($InputObject, $ClassName, $MethodName, $Arguments)
            $global:log += "$MethodName service"
            if ($MethodName -eq 'Create') {
                $global:svc = [pscustomobject]@{ Name = $Arguments.Name; PathName = $Arguments.PathName; StartName = $Arguments.StartName; DisplayName = $Arguments.DisplayName; State = 'Stopped'; StartMode = 'Auto' }
            } else {
                foreach ($name in 'PathName', 'StartName', 'DisplayName') { if ($Arguments.ContainsKey($name)) { $global:svc.$name = $Arguments[$name] } }
            }
            [pscustomobject]@{ ReturnValue = 0 }
        }
        function global:sc.exe {
            # showsid only calculates.
            if ($args[0] -eq 'showsid') { & "$env:windir\System32\sc.exe" @args } else { $global:log += "sc $args"; $global:LASTEXITCODE = 0 }
        }

        $parameters = @{}
        foreach ($property in $in.Parameters.PSObject.Properties) { $parameters[$property.Name] = if ($property.Value -eq '$true') { $true } else { $property.Value } }
        $failed = $null
        $warnings = @()
        try { $null = & (Join-Path $PSScriptRoot 'Package\Deploy-Service.ps1') @parameters -WarningVariable +warnings -WarningAction SilentlyContinue } catch { $failed = "$_" }

        $access = [ordered]@{}
        foreach ($path in '', 'settings.json', 'Output', 'Logs') {
            $full = Join-Path $in.Installed $path
            if (-not (Test-Path -LiteralPath $full)) { continue }
            $access[$path] = [ordered]@{}
            foreach ($rule in (Get-Acl -LiteralPath $full).GetAccessRules($true, $true, [Security.Principal.SecurityIdentifier])) {
                # The own entry of a folder comes before the inherited one and has more rights.
                $sid = $rule.IdentityReference.Value
                $name = if ($sid -eq $me) { 'me' } else { $sid }
                if (-not $access[$path].Contains($name)) { $access[$path][$name] = "$($rule.FileSystemRights)" }
            }
        }

        $outcome = [ordered]@{ Error = $failed; Warnings = @($warnings | ForEach-Object { "$_" }); Log = @($global:log); Service = $global:svc; Access = $access }
        [IO.File]::WriteAllText((Join-Path $PSScriptRoot 'Output.json'), ($outcome | ConvertTo-Json -Depth 5))
        exit 0
        """;
}
