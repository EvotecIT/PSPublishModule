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
        // The program runs from the package, so a folder beside it is meant in the installation.
        Assert.StartsWith("Modify", outcome.Access["State"][LocalService], StringComparison.Ordinal);
        Assert.Equal("ReadAndExecute, Synchronize", outcome.Access["settings.json"][LocalService]);
    }

    [WindowsFact]
    public async Task AVirtualAccountNeedsNoPasswordAndANewServiceWithItsConfigurationStarts()
    {
        CreatePackage(protectedFolder: true, delayedAutoStart: true);
        Write(_installed, "settings.json", "mine");
        Write(_installed, "logging.json", "mine");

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
    [InlineData(@"A\settings.json")]
    [InlineData(@"C\settings.json")]
    public async Task ConfigurationsWithTheSameNameAreMadeInTheirOwnFolders(string config)
    {
        Write(_package, "a.example.json", "A");
        Write(_package, "b.example.json", "B");
        CreatePackage(configurations: new[] { ("a.example.json", @"A\settings.json"), ("b.example.json", @"B\settings.json") });

        var outcome = await Deploy("powershell.exe", ("InstallPath", _installed), ("ConfigPath", config));

        Assert.Null(outcome.Error);
        Assert.Equal("A", Read(@"A\settings.json"));
        Assert.Equal("B", Read(@"B\settings.json"));
        Assert.False(File.Exists(Path.Combine(_installed, @"C\settings.json")));
    }

    [WindowsTheory]
    [InlineData("powershell.exe", "Running")]
    [InlineData("pwsh", "Stopped")]
    public async Task AnUpdateKeepsWhatBelongsToTheInstallation(string powerShell, string state)
    {
        CreatePackage(protectedFolder: true);
        InstallEarlierVersion(state);
        // The program would not start beside this file, as it would load a library that somebody else put there.
        Write(_installed, "Svc.exe.config", "planted");

        var outcome = await Deploy(powerShell);

        Assert.Null(outcome.Error);
        Assert.Equal(state, outcome.Service!.State);
        Assert.Equal(state, outcome.Dependent);
        Assert.Contains(outcome.Log, line => line.StartsWith("sc failure Svc", StringComparison.Ordinal));
        Assert.Equal(@"CONTOSO\svc", outcome.Service.StartName);
        Assert.Contains("--label \"kept value\"", outcome.Service.PathName, StringComparison.Ordinal);
        Assert.Equal("new", Read("Svc.dll"));
        Assert.Equal("mine", Read("settings.json"));
        Assert.Equal("mine", Read("logging.json"));
        Assert.Equal("state", Read(@"Output\state.db"));
        Assert.False(File.Exists(Path.Combine(_installed, "Retired.dll")));
        var backup = Assert.Single(Directory.GetDirectories(Path.Combine(_root, "Backup")));
        Assert.Equal(new[] { "Retired.dll" }, Directory.EnumerateFiles(backup, "*", SearchOption.AllDirectories).Select(Path.GetFileName));
        Assert.False(Directory.Exists(Path.Combine(_installed, ".rollback")));
        Assert.DoesNotContain("settings.json", InstalledRecord());
        Assert.DoesNotContain("logging.json", InstalledRecord());
        // Reading is only worth a warning that names the switch.
        Assert.Contains(Users, outcome.Access[""].Keys);
        Assert.Contains(outcome.Warnings, warning => warning.Contains("Ordinary users can read files", StringComparison.Ordinal) && warning.Contains("-ProtectFolder", StringComparison.Ordinal));
    }

    [WindowsFact]
    public async Task RetiredFilesThatCannotBeMovedToTheBackupAreKept()
    {
        CreatePackage();
        InstallEarlierVersion();
        Directory.Delete(Path.Combine(_root, "Backup"));
        Write(_root, "Backup", "a file in the place of the folder");

        var outcome = await Deploy("powershell.exe");

        Assert.Null(outcome.Error);
        Assert.Equal("Running", outcome.Service!.State);
        Assert.Equal("new", Read("Svc.dll"));
        var kept = Assert.Single(Directory.GetDirectories(_installed, ".rollback*"));
        Assert.Equal("old", File.ReadAllText(Path.Combine(kept, @"Update\Files\Retired.dll")));
        Assert.Contains(outcome.Warnings, warning => warning.Contains(Path.Combine(kept, @"Update\Files"), StringComparison.Ordinal));
        Assert.False(Directory.Exists(Path.Combine(_installed, ".rollback")));
    }

    [WindowsFact]
    public async Task ProtectFolderReplacesThePermissionsOfAnInstalledService()
    {
        CreatePackage(protectedFolder: true);
        InstallEarlierVersion(startName: @"NT AUTHORITY\LocalService");
        _usersCanChange = true;
        // Logs is on another drive, and the service writes to a folder below it.
        var target = Directory.CreateDirectory(Path.Combine(_root, "LogsTarget")).FullName;
        await CreateJunction(Path.Combine(_installed, "Logs"), target);

        var outcome = await Deploy("powershell.exe", ("ProtectFolder", "$true"));

        Assert.Null(outcome.Error);
        Assert.Equal(new[] { LocalSystem, LocalService, "me" }.Order(), outcome.Access[""].Keys.Order());
        Assert.DoesNotContain(Users, outcome.Access["Output"].Keys);
        Assert.StartsWith("Modify", outcome.Access["Output"][LocalService], StringComparison.Ordinal);
        Assert.DoesNotContain(outcome.Warnings, warning => warning.Contains("Ordinary users", StringComparison.Ordinal));
        // Others can change the backup folder too, so the retired file stays in the closed installation folder.
        Assert.Empty(Directory.GetFileSystemEntries(Path.Combine(_root, "Backup")));
        Assert.True(File.Exists(Path.Combine(Assert.Single(Directory.GetDirectories(_installed, ".rollback*")), @"Update\Files\Retired.dll")));
        // The program names it as a folder inside the installation: <installation>\..\Elsewhere.
        Assert.False(Directory.Exists(Path.Combine(_root, "Elsewhere")));
        Assert.Empty(Directory.GetDirectories(target));
        Assert.Contains(outcome.Warnings, warning => warning.Contains($"{Path.Combine(_installed, "Logs")} is a link", StringComparison.Ordinal));
    }

    [WindowsTheory]
    [InlineData(true, "-ProtectFolder")]
    [InlineData(false, "icacls.exe")]
    public async Task AFolderThatUsersCanChangeIsNotUpdated(bool protectedFolder, string advice)
    {
        CreatePackage(protectedFolder);
        InstallEarlierVersion();
        _usersCanChange = true;
        var before = ReadInstalled();

        var outcome = await Deploy("powershell.exe");

        Assert.Contains("Ordinary users can change files", outcome.Error, StringComparison.Ordinal);
        Assert.Contains(advice, outcome.Error, StringComparison.Ordinal);
        Assert.Empty(outcome.Log);
        Assert.Equal(before, ReadInstalled());
    }

    [WindowsFact]
    public async Task NothingIsWrittenThroughALink()
    {
        Write(_package, @"Plugins\Plugin.dll", "new");
        CreatePackage(protectedFolder: true);
        InstallEarlierVersion(startName: @"NT AUTHORITY\LocalService");
        _usersCanChange = true;
        var target = Directory.CreateDirectory(Path.Combine(_root, "Target")).FullName;
        await CreateJunction(Path.Combine(_installed, "Plugins"), target);

        var outcome = await Deploy("powershell.exe", ("ProtectFolder", "$true"));

        Assert.Contains($"{Path.Combine(_installed, "Plugins")}. Replace it", outcome.Error, StringComparison.Ordinal);
        Assert.Empty(outcome.Log);
        Assert.Empty(Directory.GetFiles(target));
    }

    [WindowsFact]
    public async Task TheConfigurationInUseStaysAlsoWhenItIsNoLongerShipped()
    {
        CreatePackage();
        InstallEarlierVersion("Stopped");
        Write(_installed, "active.json", "mine");
        Write(_installed, "ServicePackage.Installed.json", JsonSerializer.Serialize(new { Files = new[] { "active.json", "Svc.exe" } }));
        _service = _service! with { PathName = _service.PathName.Replace("settings.json", "active.json", StringComparison.Ordinal) };

        var outcome = await Deploy("powershell.exe");

        Assert.Null(outcome.Error);
        Assert.Equal("mine", Read("active.json"));
    }

    [WindowsFact]
    public async Task AFailedInstallationLeavesNoExampleThatTheNextOneWouldStart()
    {
        CreatePackage();

        var failed = await Deploy("powershell.exe", "register", ("InstallPath", _installed));
        var repeated = await Deploy("powershell.exe", ("InstallPath", _installed));

        Assert.Contains("can't be registered", failed.Error, StringComparison.Ordinal);
        Assert.Null(repeated.Error);
        Assert.Equal("Stopped", repeated.Service!.State);
        Assert.Contains(repeated.Warnings, warning => warning.StartsWith("Edit ", StringComparison.Ordinal));
    }

    [WindowsTheory]
    [InlineData("start", "Retired.dll")]
    [InlineData("exit", "Retired.dll")]
    [InlineData("start", "*.*")]
    public async Task AFailedUpdatePutsTheEarlierVersionBack(string failure, string legacyFiles)
    {
        CreatePackage(protectedFolder: true, legacyFiles: legacyFiles);
        InstallEarlierVersion(startName: @"CONTOSO\svc$");
        var before = ReadInstalled();

        var outcome = await Deploy("powershell.exe", failure, ("Account", "LocalService"));

        Assert.NotNull(outcome.Error);
        Assert.Equal(before, ReadInstalled());
        Assert.Equal("Running", outcome.Service!.State);
        Assert.Equal(@"CONTOSO\svc$", outcome.Service.StartName);
        Assert.Equal("Earlier", outcome.Service.DisplayName);
        Assert.Equal(EarlierCommandLine, outcome.Service.PathName);
        // Another installation with the same folder name made its own backup in the meantime. Users can change that folder,
        // and what they put in any backup before the update failed isn't in the installation.
        Assert.Equal(new[] { "Installed-other" }, Directory.GetDirectories(Path.Combine(_root, "Backup")).Select(Path.GetFileName));
        Assert.Equal("Running", outcome.Dependent);
        Assert.DoesNotContain(outcome.Log, line => line.StartsWith("sc failure", StringComparison.Ordinal) || line.StartsWith("describe", StringComparison.Ordinal));
    }

    [WindowsFact]
    public async Task TheStateBeforeAFailedUpdateIsRememberedUntilTheServiceRunsAgain()
    {
        CreatePackage();
        InstallEarlierVersion();

        var failed = await Deploy("powershell.exe", "always");
        _service = failed.Service;
        _dependent = failed.Dependent;
        var repeated = await Deploy("powershell.exe");

        Assert.Contains("it doesn't start", failed.Error, StringComparison.Ordinal);
        Assert.Equal("Stopped", failed.Service!.State);
        Assert.Null(repeated.Error);
        Assert.Equal("Running", repeated.Service!.State);
        Assert.Equal("Running", repeated.Dependent);
        Assert.False(Directory.Exists(Path.Combine(_installed, ".rollback")));
    }

    [WindowsFact]
    public async Task AnotherPackageAfterAFailedUpdateIsUndoneCompletelyToo()
    {
        CreatePackage();
        InstallEarlierVersion();
        Write(_installed, "Keep.dll", "mine");

        var failed = await Deploy("powershell.exe", "always");
        _service = failed.Service;
        _dependent = failed.Dependent;
        Directory.Delete(_package, recursive: true);
        Write(_package, "Keep.dll", "new");
        CreatePackage();
        var outcome = await Deploy("powershell.exe", "start");

        Assert.NotNull(outcome.Error);
        Assert.Equal("Running", outcome.Service!.State);
        Assert.Equal("mine", Read("Keep.dll"));
        Assert.Equal("old", Read("Svc.dll"));
    }

    [WindowsTheory]
    [InlineData("slow")]
    [InlineData("stuck")]
    public async Task TheFilesComeBackOnlyAfterTheProcessOfTheNewVersionEnded(string failure)
    {
        CreatePackage();
        InstallEarlierVersion();

        var outcome = await Deploy("powershell.exe", failure);

        if (failure == "slow")
        {
            Assert.Equal("The service did not start.", outcome.Error);
            Assert.Equal("old", Read("Svc.dll"));
            Assert.Equal("Running", outcome.Service!.State);
        }
        else
        {
            Assert.Contains("still runs and uses the files. End it, then run Deploy-Service.ps1 again", outcome.Error, StringComparison.Ordinal);
            Assert.True(File.Exists(Path.Combine(_installed, @".rollback\Update\Files\Svc.dll")));
            Assert.Equal("new", Read("Added.dll"));
        }
    }

    [WindowsFact]
    public async Task AnEarlierVersionThatAnotherUserCouldHaveWrittenIsNotUsed()
    {
        CreatePackage();
        InstallEarlierVersion();
        Write(_installed, @".rollback\Service.json", "{}");

        var outcome = await Deploy("powershell.exe");

        Assert.Contains("can't be trusted", outcome.Error, StringComparison.Ordinal);
        Assert.Empty(outcome.Log);
    }

    [WindowsFact]
    public async Task AFolderInThePlaceOfAFileIsFoundBeforeAnythingStops()
    {
        CreatePackage();
        InstallEarlierVersion();
        Directory.CreateDirectory(Path.Combine(_installed, "Added.dll"));

        var outcome = await Deploy("powershell.exe");

        Assert.Contains("has a folder where the package has a file: Added.dll", outcome.Error, StringComparison.Ordinal);
        Assert.Empty(outcome.Log);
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
    public async Task AnotherAttemptWaitsForTheEarlierAccountOrANewOne()
    {
        CreatePackage();
        InstallEarlierVersion();
        var failed = await Deploy("powershell.exe", "start", ("Account", "LocalService"));
        _service = failed.Service;
        _dependent = failed.Dependent;
        var before = ReadInstalled();

        var repeated = await Deploy("powershell.exe");
        var after = ReadInstalled();
        var chosen = await Deploy("powershell.exe", ("Account", "LocalService"));

        Assert.Contains(@"Set CONTOSO\svc with its password in services.msc, or choose the account with -Account", repeated.Error, StringComparison.Ordinal);
        Assert.Empty(repeated.Log);
        Assert.Contains(before, file => file.StartsWith(@".rollback\Service.json=", StringComparison.Ordinal));
        Assert.Equal(before, after);
        Assert.Null(chosen.Error);
        Assert.Equal("Running", chosen.Service!.State);
    }

    [WindowsFact]
    public async Task AConfigurationThatTheNewVersionCannotReadStopsTheUpdate()
    {
        CreatePackage(protectedFolder: true);
        InstallEarlierVersion();
        Write(_installed, "settings.json", "broken");

        var outcome = await Deploy("powershell.exe");

        Assert.Contains("can't read its configuration", outcome.Error, StringComparison.Ordinal);
        Assert.Empty(outcome.Log);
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
        Write(_installed, @".rollback\Update\Files\Svc.dll", "old");
        File.Copy(_program.Path, Path.Combine(_installed, @".rollback\Update\Files\Svc.exe"));
        // That version was another one, and it had a file that this package doesn't have.
        Write(_installed, @".rollback\Update\Files.txt", "Svc.dll\r\nSvc.exe");
        Write(_installed, @".rollback\Update\Added.txt", "Interrupted.dll");
        Write(_installed, "Interrupted.dll", "interrupted");
        Write(_installed, @".rollback\Service.json", JsonSerializer.Serialize(new
        {
            PathName = EarlierCommandLine, StartName = @"CONTOSO\svc", DisplayName = "Earlier", State = state,
            Dependents = state == "Running" ? new[] { "Dependent" } : Array.Empty<string>()
        }));
        _rollbackIsOurs = true;
        _dependent = "Stopped";
        Write(_installed, "Svc.dll", "new");
        _service = _service! with { State = "Stopped", PathName = _service.PathName + " --changed" };

        var outcome = await Deploy("powershell.exe", failure);

        Assert.Equal(state, outcome.Service!.State);
        Assert.Equal(state, outcome.Dependent);
        Assert.Equal(failure == "none" ? "new" : "old", Read("Svc.dll"));
        Assert.False(File.Exists(Path.Combine(_installed, "Interrupted.dll")));
        Assert.DoesNotContain("--changed", outcome.Service.PathName, StringComparison.Ordinal);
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
    private string _dependent = "Stopped";
    private bool _rollbackIsOurs;
    private bool _usersCanChange;

    private static async Task CreateJunction(string path, string target)
    {
        using var process = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{path}\" \"{target}\"") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true })!;
        await process.WaitForExitAsync();
        Assert.True(Directory.Exists(path));
    }

    [WindowsFact]
    public async Task TheAccountThatAnInterruptedUpdateReplacedGetsThePermissions()
    {
        CreatePackage(protectedFolder: true);
        InstallEarlierVersion("Stopped", @"NT AUTHORITY\LocalService");
        Write(_installed, @".rollback\Update\Files\Svc.dll", "old");
        Write(_installed, @".rollback\Update\Files.txt", "Svc.dll");
        Write(_installed, @".rollback\Update\Added.txt", "");
        Write(_installed, @".rollback\Service.json", JsonSerializer.Serialize(new
        {
            PathName = EarlierCommandLine, _service!.StartName, _service.DisplayName, _service.State, Dependents = Array.Empty<string>()
        }));
        _rollbackIsOurs = true;
        _service = _service with { StartName = @"NT AUTHORITY\NetworkService" };

        var outcome = await Deploy("powershell.exe", ("ProtectFolder", "$true"));

        Assert.Null(outcome.Error);
        Assert.Equal(@"NT AUTHORITY\LocalService", outcome.Service!.StartName);
        Assert.Equal(new[] { LocalSystem, LocalService, "me" }.Order(), outcome.Access[""].Keys.Order());
    }

    private string EarlierCommandLine => $"\"{Path.Combine(_installed, "Svc.exe")}\" --config settings.json --label \"kept value\"";

    private void CreatePackage(bool protectedFolder = false, bool delayedAutoStart = false, string legacyFiles = "Retired.dll", (string Source, string Destination)[]? configurations = null)
    {
        configurations ??= new[] { ("settings.example.json", "settings.json"), ("logging.example.json", "logging.json") };
        Directory.CreateDirectory(_package);
        File.Copy(_program.Path, Path.Combine(_package, "Svc.exe"));
        Write(_package, "Svc.dll", "new");
        Write(_package, "Added.dll", "new");
        Write(_package, "settings.example.json", "example");
        Write(_package, "logging.example.json", "example");
        Write(_package, "logging.json", "published with the program");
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
                ConfigBootstrap = configurations.Select(file => new DotNetPublishConfigBootstrapRule { SourcePath = file.Source, DestinationPath = file.Destination }).ToArray(),
                Recovery = new DotNetPublishServiceRecoveryOptions(),
                FileCleanup = new DotNetPublishServiceFileCleanupOptions { LegacyFiles = new[] { legacyFiles } },
                Deployment = new DotNetPublishServiceDeploymentOptions
                {
                    ProtectedFolder = protectedFolder
                        ? new DotNetPublishServiceProtectedFolderOptions { WritablePaths = new[] { "Logs", @"Logs\App" }, WritablePathsCommand = new[] { "--folders" } }
                        : null
                }
            });

        // Without elevation the administrators are replaced by this user and the check for elevation is skipped.
        var script = File.ReadAllText(Path.Combine(_package, "Deploy-Service.ps1"));
        const string check = "if (-not ([Security.Principal.WindowsPrincipal]";
        Assert.Contains(check, script, StringComparison.Ordinal);
        Assert.Contains("'S-1-5-32-544'", script, StringComparison.Ordinal);
        File.WriteAllText(Path.Combine(_package, "Deploy-Service.ps1"), script
            .Replace(check, "if ($false -and -not ([Security.Principal.WindowsPrincipal]", StringComparison.Ordinal)
            .Replace("'S-1-5-32-544'", "([Security.Principal.WindowsIdentity]::GetCurrent().User)", StringComparison.Ordinal));
    }

    private void InstallEarlierVersion(string state = "Running", string startName = @"CONTOSO\svc")
    {
        Directory.CreateDirectory(_installed);
        Directory.CreateDirectory(Path.Combine(_root, "Backup"));
        File.Copy(_program.Path, Path.Combine(_installed, "Svc.exe"));
        Write(_installed, "Svc.dll", "old");
        Write(_installed, "Retired.dll", "old");
        Write(_installed, "settings.json", "mine");
        Write(_installed, "logging.json", "mine");
        Write(_installed, @"Output\state.db", "state");
        _service = new ServiceState("Svc", EarlierCommandLine, startName, "Earlier", state, "Auto");
        _dependent = state;
    }

    private Task<Outcome> Deploy(string powerShell, params (string Name, string Value)[] parameters)
        => Deploy(powerShell, "none", parameters);

    private async Task<Outcome> Deploy(string powerShell, string failure, params (string Name, string Value)[] parameters)
    {
        Write(_root, "Input.json", JsonSerializer.Serialize(new { Service = _service, Dependent = _dependent, RollbackIsOurs = _rollbackIsOurs, UsersCanChange = _usersCanChange, Failure = failure, Installed = _installed, Parameters = parameters.ToDictionary(p => p.Name, p => p.Value) }));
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

    public sealed record Outcome(string? Error, string[] Warnings, string[] Log, ServiceState? Service, string Dependent, Dictionary<string, Dictionary<string, string>> Access);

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
                        System.Console.WriteLine(System.AppDomain.CurrentDomain.BaseDirectory + "State");
                        System.Console.WriteLine(System.IO.Path.GetDirectoryName(args[2]) + "\\..\\Elsewhere");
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
        $global:dependent = $in.Dependent
        $me = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
        & icacls.exe $PSScriptRoot /inheritance:r /grant:r "*${me}:(OI)(CI)(F)" '*S-1-5-18:(OI)(CI)(F)' "*S-1-5-32-545:(OI)(CI)($(if ($in.UsersCanChange) { 'M' } else { 'RX' }))" | Out-Null
        if ($in.RollbackIsOurs) {
            $rollback = Join-Path $in.Installed '.rollback'
            & icacls.exe $rollback /setowner "*$me" | Out-Null
            & icacls.exe $rollback /inheritance:r /grant:r "*${me}:(OI)(CI)(F)" '*S-1-5-18:(OI)(CI)(F)' | Out-Null
        }

        function global:Test-NewVersion { (Get-Content -LiteralPath (Join-Path $global:installed 'Svc.dll') -Raw).Trim() -eq 'new' }
        function global:Get-CimInstance { param($ClassName, $Filter) if ($global:svc) { $global:svc.PSObject.Copy() } }
        function global:Get-Service {
            param($Name, $ErrorAction)
            $dependents = [pscustomobject]@{ Name = 'Dependent'; Status = $global:dependent }, [pscustomobject]@{ Name = 'Unused'; Status = 'Stopped' }
            if ($global:svc) { [pscustomobject]@{ Name = $Name; Status = $global:svc.State; DependentServices = $dependents } | Add-Member -MemberType ScriptMethod -Name WaitForStatus -Value { } -PassThru }
        }
        function global:Stop-Service { param($Name, [switch]$Force, $ErrorAction) $global:log += "stop $Name"; $global:svc.State = $global:dependent = 'Stopped' }
        function global:Start-Service {
            param($Name)
            $global:log += "start $Name"
            if ($Name -eq 'Dependent') {
                if ($global:svc.State -ne 'Running') { throw 'The service it depends on is stopped.' }
                $global:dependent = 'Running'
                return
            }

            if (-not (Test-Path -LiteralPath $global:svc.PathName.Split('"')[1])) { throw 'The program of the service is missing.' }
            if ($global:failure -eq 'always') { throw 'The service did not start.' }
            if ($global:failure -in 'start', 'exit' -and (Test-NewVersion)) {
                $null = New-Item -ItemType Directory -Path "$PSScriptRoot\Backup\Installed-other" -Force
                foreach ($backup in Get-ChildItem "$PSScriptRoot\Backup") { foreach ($file in 'Planted.dll', 'Retired.dll') { Set-Content "$($backup.FullName)\$file" 'planted' } }
            }

            if ($global:failure -in 'start', 'slow', 'stuck' -and (Test-NewVersion)) {
                if ($global:failure -ne 'start') {
                    # The process keeps a file open, and ends some time after the service was stopped or not at all.
                    $hold = "`$file = [IO.File]::Open('$global:installed\Svc.dll', 'Open', 'Read', 'None'); Set-Content '$PSScriptRoot\held.txt' held; Start-Sleep $(if ($global:failure -eq 'slow') { 4 } else { 60 })"
                    $global:holder = Start-Process powershell.exe -ArgumentList '-NoProfile', '-NonInteractive', '-EncodedCommand', ([Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($hold))) -WindowStyle Hidden -PassThru
                    while (-not (Test-Path "$PSScriptRoot\held.txt")) { [Threading.Thread]::Sleep(50) }
                    $global:svc | Add-Member ProcessId $global:holder.Id -Force
                }

                throw 'The service did not start.'
            }

            $global:svc.State = if ($global:failure -eq 'exit' -and (Test-NewVersion)) { 'Stopped' } else { 'Running' }
        }
        function global:Start-Sleep { param($Seconds) }
        function global:Wait-Process {
            param($Id, $Timeout, $ErrorAction)
            Microsoft.PowerShell.Management\Wait-Process -Id $Id -Timeout $(if ($global:failure -eq 'stuck') { 1 } else { $Timeout }) -ErrorAction SilentlyContinue
        }
        function global:Get-Credential { throw 'No password may be asked for.' }
        function global:Set-Service { param($Name, $DisplayName, $Description) $global:log += "describe $Name"; if ($DisplayName) { $global:svc.DisplayName = $DisplayName } }
        function global:New-Service {
            param($Name, $BinaryPathName, $DisplayName, $Description, $StartupType, $Credential)
            $global:log += "create $Name"
            if ($global:failure -eq 'register') { throw "The service can't be registered." }
            $global:svc = [pscustomobject]@{ Name = $Name; PathName = $BinaryPathName; StartName = 'LocalSystem'; DisplayName = $DisplayName; State = 'Stopped'; StartMode = 'Auto' }
        }
        function global:Invoke-CimMethod {
            param($InputObject, $ClassName, $MethodName, $Arguments)
            $global:log += "$MethodName service"
            if (Get-PSCallStack | Where-Object { "$($_.ScriptName)".StartsWith($global:installed) }) { throw 'A script of the installation runs with the rights of an administrator.' }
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

        if ($global:holder -and -not $global:holder.HasExited) { $global:holder.Kill(); $global:holder.WaitForExit() }

        $access = [ordered]@{}
        foreach ($path in '', 'settings.json', 'Output', 'Logs', 'State') {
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

        $outcome = [ordered]@{ Error = $failed; Warnings = @($warnings | ForEach-Object { "$_" }); Log = @($global:log); Service = $global:svc; Dependent = $global:dependent; Access = $access }
        [IO.File]::WriteAllText((Join-Path $PSScriptRoot 'Output.json'), ($outcome | ConvertTo-Json -Depth 5))
        exit 0
        """;
}
