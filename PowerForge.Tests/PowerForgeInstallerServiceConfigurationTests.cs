using System.Xml.Linq;

namespace PowerForge.Tests;

public sealed class PowerForgeInstallerServiceConfigurationTests
{
    private static readonly XNamespace Wix = "http://wixtoolset.org/schemas/v4/wxs";
    private static readonly XNamespace Util = "http://wixtoolset.org/schemas/v4/wxs/util";
    private static readonly XNamespace Firewall = "http://wixtoolset.org/schemas/v4/wxs/firewall";

    [Fact]
    public void EmitSource_ConfiguresRecoveryDependenciesAndFirewallForTheService()
    {
        var definition = CreateServiceInstaller("$(var.PayloadDir)\\App.exe");
        var emitter = new PowerForgeWixInstallerSourceEmitter();

        var doc = XDocument.Parse(emitter.EmitSource(definition));
        var serviceInstall = doc.Descendants(Wix + "ServiceInstall").Single();

        // Recovery runs once the service is registered, with the same sc.exe calls as the service lifecycle.
        var recovery = FindServiceCommand(doc, ".Recovery");
        Assert.Equal(
            "\"[SystemFolder]sc.exe\" failure \"PowerForge.Proof\" reset= 3600 actions= restart/5000/restart/30000/restart/120000",
            recovery.Command);
        Assert.Equal("InstallServices", recovery.After);
        var flag = FindServiceCommand(doc, ".RecoveryFlag");
        Assert.Equal("\"[SystemFolder]sc.exe\" failureflag \"PowerForge.Proof\" 1", flag.Command);
        Assert.EndsWith(".Recovery", flag.After, StringComparison.Ordinal);
        Assert.Equal(
            new[] { "Tcpip:", "NetworkProvider:yes" },
            serviceInstall.Elements(Wix + "ServiceDependency").Select(d => (string?)d.Attribute("Id") + ":" + (string?)d.Attribute("Group")));

        var rule = doc.Descendants(Firewall + "FirewallException").Single();
        Assert.Equal("[#AppServiceExe]", (string?)rule.Attribute("Program"));
        Assert.Equal("9837", (string?)rule.Attribute("Port"));
        Assert.Equal("domain", (string?)rule.Attribute("Profile"));
        Assert.Null(rule.Attribute("Scope"));
        Assert.Equal("10.0.0.0/8", (string?)rule.Element(Firewall + "RemoteAddress")!.Attribute("Value"));

        var project = emitter.EmitProjectFile(definition, new PowerForgeWixInstallerProjectOptions { SourceFile = "Product.wxs" });
        Assert.Contains("WixToolset.Firewall.wixext", project, StringComparison.Ordinal);
    }

    [Fact]
    public void EmitSource_ResolvesAccountAndStartTypeFromCommandLineThenExistingServiceThenDefault()
    {
        var doc = XDocument.Parse(new PowerForgeWixInstallerSourceEmitter().EmitSource(CreateServiceInstaller("App.exe")));
        var setProperties = doc.Descendants(Wix + "SetProperty").ToArray();

        // AppSearch reads the SCM values into separate properties, so a command-line value is never replaced.
        Assert.Equal("ObjectName", (string?)FindSearch(doc, "SERVICE_ACCOUNT_EXISTING").Attribute("Name"));
        Assert.Equal("Start", (string?)FindSearch(doc, "SERVICE_START_EXISTING").Attribute("Name"));
        Assert.All(new[] { "SERVICE_ACCOUNT_EXISTING", "SERVICE_START_EXISTING" }, id =>
            Assert.Equal(@"SYSTEM\CurrentControlSet\Services\PowerForge.Proof", (string?)FindSearch(doc, id).Attribute("Key")));
        Assert.Null(doc.Descendants(Wix + "Property").Single(p => (string?)p.Attribute("Id") == "SERVICE_ACCOUNT").Attribute("Value"));

        var accountExisting = setProperties.Single(p => ((string)p.Attribute("Action")!).EndsWith(".AccountExisting", StringComparison.Ordinal));
        var accountDefault = setProperties.Single(p => ((string)p.Attribute("Action")!).EndsWith(".AccountDefault", StringComparison.Ordinal));
        Assert.Equal("SERVICE_ACCOUNT_EXISTING AND NOT SERVICE_ACCOUNT", (string?)accountExisting.Attribute("Condition"));
        Assert.Equal("AppSearch", (string?)accountExisting.Attribute("After"));
        Assert.Equal((string?)accountExisting.Attribute("Action"), (string?)accountDefault.Attribute("After"));
        Assert.Equal("NOT SERVICE_ACCOUNT", (string?)accountDefault.Attribute("Condition"));
        Assert.Equal("LocalSystem", (string?)accountDefault.Attribute("Value"));

        var demand = setProperties.Single(p => ((string)p.Attribute("Action")!).EndsWith(".StartExisting3", StringComparison.Ordinal));
        Assert.Equal("demand", (string?)demand.Attribute("Value"));
        Assert.Equal("NOT SERVICE_START AND SERVICE_START_EXISTING = \"#3\"", (string?)demand.Attribute("Condition"));
        var startDefault = setProperties.Single(p => ((string)p.Attribute("Action")!).EndsWith(".StartDefault", StringComparison.Ordinal));
        Assert.Equal("auto", (string?)startDefault.Attribute("Value"));

        var applyStart = FindServiceCommand(doc, ".StartType");
        Assert.Equal("\"[SystemFolder]sc.exe\" config \"PowerForge.Proof\" start= [SERVICE_START]", applyStart.Command);
        Assert.Equal("InstallServices", applyStart.After);
        // In maintenance the existing service may hold another start type, so it is applied even when it is the default.
        Assert.Equal("NOT REMOVE=\"ALL\" AND (SERVICE_START <> \"auto\" OR Installed)", applyStart.Condition);

        // A disabled service cannot be started, so starting on install moves to a component that skips it.
        var controls = doc.Descendants(Wix + "ServiceControl").ToArray();
        Assert.Null(controls.Single(c => (string?)c.Attribute("Id") == "AppServiceControl").Attribute("Start"));
        var startControl = controls.Single(c => (string?)c.Attribute("Start") == "install");
        Assert.Equal("SERVICE_START <> \"disabled\"", (string?)startControl.Parent!.Attribute("Condition"));
        Assert.Contains(doc.Descendants(Wix + "ComponentRef"), r => (string?)r.Attribute("Id") == (string?)startControl.Parent!.Attribute("Id"));

        var guard = doc.Descendants(Wix + "Custom").Single(c => ((string)c.Attribute("Action")!).EndsWith(".AccountPassword", StringComparison.Ordinal));
        var guardCondition = (string)guard.Attribute("Condition")!;
        Assert.Contains("NOT SERVICE_PASSWORD", guardCondition, StringComparison.Ordinal);
        Assert.Contains("SERVICE_ACCOUNT = SERVICE_ACCOUNT_EXISTING", guardCondition, StringComparison.Ordinal);
        // Group managed service accounts end with '$' and, like built-in accounts, need no password.
        var exempt = doc.Descendants(Wix + "SetProperty").Single(p => ((string)p.Attribute("Action")!).EndsWith(".AccountManaged", StringComparison.Ordinal));
        Assert.Contains("NOT " + (string)exempt.Attribute("Id")!, guardCondition, StringComparison.Ordinal);
        Assert.Contains("SERVICE_ACCOUNT >> \"$\"", (string)exempt.Attribute("Condition")!, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(PowerForgeInstallerMajorUpgradeSchedule.AfterInstallValidate, "RemoveExistingProducts")]
    [InlineData(PowerForgeInstallerMajorUpgradeSchedule.AfterInstallInitialize, "InstallInitialize")]
    [InlineData(PowerForgeInstallerMajorUpgradeSchedule.AfterInstallExecute, "InstallInitialize")]
    public void EmitSource_RunsGuardsBeforeTheOldProductIsRemoved(PowerForgeInstallerMajorUpgradeSchedule schedule, string anchor)
    {
        var definition = CreateServiceInstaller("App.exe");
        definition.Product.MajorUpgradeSchedule = schedule;
        var doc = XDocument.Parse(new PowerForgeWixInstallerSourceEmitter().EmitSource(definition));

        // A guard that fails after RemoveExistingProducts would leave neither version installed.
        var guards = doc.Descendants(Wix + "Custom").Where(c =>
            (string?)c.Attribute("Action") is { } action &&
            (action.EndsWith(".AccountPassword", StringComparison.Ordinal) ||
             action.EndsWith(".StartInvalid", StringComparison.Ordinal) ||
             action.EndsWith(".Invalid", StringComparison.Ordinal))).ToArray();
        Assert.Equal(3, guards.Length);
        Assert.All(guards, guard =>
        {
            Assert.Equal(anchor, (string?)guard.Attribute("Before"));
            Assert.Null(guard.Attribute("After"));
        });
    }

    [Fact]
    public void EmitSource_GrantsTheResolvedServiceAccountModifyAccessOnTheDataFolder()
    {
        var doc = XDocument.Parse(new PowerForgeWixInstallerSourceEmitter().EmitSource(CreateServiceInstaller("App.exe")));

        var permission = doc.Descendants(Wix + "CreateFolder").Single().Element(Util + "PermissionEx");
        Assert.NotNull(permission);
        var aclProperty = ((string)permission!.Attribute("User")!).Trim('[', ']');
        Assert.Equal(
            new[] { "GenericRead", "GenericExecute", "GenericWrite", "Delete" },
            permission.Attributes().Where(a => (string)a == "yes").Select(a => a.Name.LocalName));

        // LookupAccountName does not resolve the SCM alias LocalSystem, which is also the default service account.
        var systemMapping = doc.Descendants(Wix + "SetProperty").Single(p =>
            (string?)p.Attribute("Id") == aclProperty && (string?)p.Attribute("Value") == @"NT AUTHORITY\SYSTEM");
        Assert.Contains("~= \"LocalSystem\"", (string)systemMapping.Attribute("Condition")!, StringComparison.Ordinal);
    }

    [Fact]
    public void EmitSource_ModelsUrlShortcutAndEnvironmentVariableFromHiddenInput()
    {
        var doc = XDocument.Parse(new PowerForgeWixInstallerSourceEmitter().EmitSource(CreateServiceInstaller("App.exe")));

        var shortcut = doc.Descendants(Util + "InternetShortcut").Single();
        Assert.Equal("http://127.0.0.1:9837", (string?)shortcut.Attribute("Target"));
        Assert.Equal("url", (string?)shortcut.Attribute("Type"));
        Assert.Equal("ProductMenuFolder", (string?)shortcut.Attribute("Directory"));
        Assert.Equal("HKCU", (string?)shortcut.Parent!.Element(Wix + "RegistryValue")!.Attribute("Root"));

        // The Environment table would log the secret in its action data, so the value is written by an action
        // whose target and data MSI keeps out of the log.
        Assert.Empty(doc.Descendants(Wix + "Environment"));
        Assert.Equal("yes", (string?)doc.Descendants(Wix + "Property").Single(p => (string?)p.Attribute("Id") == "API_KEY").Attribute("Hidden"));
        const string key = "\"HKLM\\SYSTEM\\CurrentControlSet\\Control\\Session Manager\\Environment\" /v \"POWERFORGE_PROOF_API_KEY\"";
        var write = FindServiceCommand(doc, ".Write");
        Assert.Equal("\"[SystemFolder]reg.exe\" add " + key + " /t REG_SZ /d \"[API_KEY]\" /f /reg:64", write.Command);
        Assert.Equal("NOT REMOVE=\"ALL\" AND API_KEY", write.Condition);
        var writeAction = doc.Descendants(Wix + "CustomAction").Single(c => ((string)c.Attribute("Id")!).EndsWith(".Write", StringComparison.Ordinal));
        Assert.Equal("yes", (string?)writeAction.Attribute("HideTarget"));
        Assert.Equal("WixSilentExec", (string?)writeAction.Attribute("DllEntry"));
        Assert.Equal("yes", (string?)doc.Descendants(Wix + "Property").Single(p => (string?)p.Attribute("Id") == (string?)writeAction.Attribute("Id")).Attribute("Hidden"));

        // An upgrade without the secret leaves the current value alone: nothing clears it, and the old product's
        // removal skips the delete while UPGRADINGPRODUCTCODE is set.
        Assert.DoesNotContain(doc.Descendants(Wix + "Custom"), c => ((string)c.Attribute("Action")!).EndsWith(".Clear", StringComparison.Ordinal));
        var remove = FindServiceCommand(doc, ".Remove");
        Assert.Equal("\"[SystemFolder]reg.exe\" delete " + key + " /f /reg:64", remove.Command);
        Assert.Equal("REMOVE=\"ALL\" AND NOT UPGRADINGPRODUCTCODE", remove.Condition);

        // reg.exe takes the value as a quoted argument, so values that would break the quoting stop the install.
        var guard = doc.Descendants(Wix + "Custom").Single(c => ((string)c.Attribute("Action")!).EndsWith(".Invalid", StringComparison.Ordinal));
        Assert.Equal("NOT REMOVE=\"ALL\" AND (API_KEY >< PfEnvQuote OR API_KEY >> \"\\\")", (string?)guard.Attribute("Condition"));
        Assert.Equal("\"", (string?)doc.Descendants(Wix + "Property").Single(p => (string?)p.Attribute("Id") == "PfEnvQuote").Attribute("Value"));

        // reg.exe does not notify running programs, so the package broadcasts the environment change.
        Assert.Single(doc.Descendants(Util + "BroadcastEnvironmentChange"));

        // Rollback puts back a plain previous value without logging it, and deletes a variable that did not exist.
        var restore = doc.Descendants(Wix + "CustomAction").Single(c => ((string)c.Attribute("Id")!).EndsWith(".WriteRestore", StringComparison.Ordinal));
        Assert.Equal("rollback", (string?)restore.Attribute("Execute"));
        Assert.Equal("WixSilentExec", (string?)restore.Attribute("DllEntry"));
        var existing = (string)doc.Descendants(Wix + "RegistrySearch").Single(r => (string?)r.Attribute("Name") == "POWERFORGE_PROOF_API_KEY").Parent!.Attribute("Id")!;
        var restoreValue = doc.Descendants(Wix + "CustomAction").Single(c => (string?)c.Attribute("Property") == (string?)restore.Attribute("Id"));
        Assert.Equal("\"[SystemFolder]reg.exe\" add " + key + " /t REG_SZ /d \"[" + existing + "]\" /f /reg:64", (string?)restoreValue.Attribute("Value"));
        var restoreRun = doc.Descendants(Wix + "Custom").Single(c => (string?)c.Attribute("Action") == (string?)restore.Attribute("Id"));
        Assert.Equal((string?)writeAction.Attribute("Id"), (string?)restoreRun.Attribute("Before"));
        Assert.Contains("AND NOT " + existing + " << \"#\"", (string)restoreRun.Attribute("Condition")!, StringComparison.Ordinal);
        Assert.Contains(doc.Descendants(Wix + "Custom"), c =>
            ((string)c.Attribute("Action")!).EndsWith(".RemoveRestore", StringComparison.Ordinal) &&
            ((string)c.Attribute("Condition")!).StartsWith("REMOVE=\"ALL\" AND NOT UPGRADINGPRODUCTCODE AND " + existing, StringComparison.Ordinal));
    }

    [Fact]
    public void EmitProjectFile_IncludesUtilExtensionForEnvironmentVariableFromInput()
    {
        var definition = CreateServiceInstaller("App.exe");
        definition.Components.RemoveAll(component => component is not PowerForgeInstallerEnvironmentVariableComponent);

        var project = XDocument.Parse(new PowerForgeWixInstallerSourceEmitter().EmitProjectFile(
            definition,
            new PowerForgeWixInstallerProjectOptions { SourceFile = "Generated.wxs" }));

        Assert.Contains(project.Descendants("PackageReference"), e => (string?)e.Attribute("Include") == "WixToolset.Util.wixext");
    }

    public static TheoryData<string, Action<PowerForgeInstallerDefinition>, string> UnsafeConfigurations => new()
    {
        { "recovery with script install", d => { var s = Service(d); s.AccountPropertyName = s.PasswordPropertyName = null; s.PreserveExistingAccount = false; s.ScriptInstall = new PowerForgeInstallerServiceScriptInstall { Command = "x" }; }, "cannot set Recovery" },
        { "negative restart delay", d => Service(d).Recovery!.RestartDelaySequenceSeconds = new[] { -1 }, "restart delays must be between" },
        { "self dependency", d => Service(d).Dependencies.Add(new PowerForgeInstallerServiceDependency { Name = "PowerForge.Proof" }), "cannot depend on itself" },
        { "preserved start type without property", d => Service(d).StartPropertyName = null, "PreserveExistingStartType requires StartPropertyName" },
        { "preserved account without property", d => Service(d).AccountPropertyName = null, "PreserveExistingAccount requires AccountPropertyName" },
        { "preserved account input with default", d => Input(d, "SERVICE_ACCOUNT").DefaultValue = "LocalSystem", "cannot set DefaultValue, RegistrySearch or Remember" },
        { "preserved start input not secure", d => Input(d, "SERVICE_START").Secure = false, "must be Secure" },
        { "start and account share a property", d => Service(d).StartPropertyName = "SERVICE_ACCOUNT", "is also used as a service account or password property" },
        { "boot start type from property", d => Service(d).Start = "boot", "Start must be auto, demand or disabled" },
        { "firewall open to any public address", d => { var rule = Service(d).FirewallExceptions[0]; rule.RemoteAddresses.Clear(); rule.Profile = PowerForgeInstallerFirewallProfile.Public; }, "would accept any address on public networks" },
        { "firewall wildcard address on public networks", d => { var rule = Service(d).FirewallExceptions[0]; rule.RemoteAddresses[0] = "*"; rule.Profile = PowerForgeInstallerFirewallProfile.All; }, "would accept any address on public networks" },
        { "firewall scope with remote addresses", d => Service(d).FirewallExceptions[0].Scope = PowerForgeInstallerFirewallScope.LocalSubnet, "cannot combine Scope with RemoteAddresses" },
        { "firewall port out of range", d => Service(d).FirewallExceptions[0].Port = "70000", "Port must be a number from 1 to 65535" },
        { "permission on program files", d => Folder(d).DirectoryRefId = "INSTALLFOLDER", "only on directories below CommonAppDataFolder" },
        { "permission for local system literal", d => { Service(d).AccountPropertyName = null; Service(d).PasswordPropertyName = null; Service(d).PreserveExistingAccount = false; }, "already has full control" },
        { "permission for unknown service", d => Folder(d).Permissions[0].ServiceId = "Missing", "unknown service component 'Missing'" },
        { "url shortcut with file scheme", d => d.Components.OfType<PowerForgeInstallerUrlShortcutComponent>().Single().Url = "file://C:/Windows", "must start with http:// or https://" },
        { "environment replaces PATH", d => Variable(d).Name = "Path", "cannot replace the system variable" },
        { "environment secret not hidden", d => Input(d, "API_KEY").Hidden = false, "must be Hidden" },
        { "environment from undeclared property", d => Variable(d).ValueProperty = "OTHER_KEY", "must name a declared input" },
        { "environment with value and property", d => Variable(d).Value = "literal", "exactly one of Value or ValueProperty" },
        { "environment name with quote", d => Variable(d).Name = "API\"KEY", "cannot contain '=', quotes or spaces" },
        { "account property preserved by two services", d => d.Components.Add(new PowerForgeInstallerServiceComponent { Id = "SecondService", FileId = "SecondServiceExe", Source = Service(d).Source, ServiceName = "PowerForge.Second", DisplayName = "Second", AccountPropertyName = "SERVICE_ACCOUNT", PasswordPropertyName = "SERVICE_PASSWORD", PreserveExistingAccount = true }), "produced by more than one service setting" },
        { "environment input remembered", d => { var input = Input(d, "API_KEY"); input.Kind = PowerForgeInstallerInputKind.Text; input.Hidden = false; input.Remember = true; }, "cannot set Remember because environment variable" },
        { "service start input remembered", d => Input(d, "SERVICE_START").Remember = true, "cannot set DefaultValue, RegistrySearch or Remember" },
        { "environment in per-user installer", d => d.Product.Scope = PowerForgeInstallerScope.PerUser, "requires a per-machine installer" }
    };

    [Theory]
    [MemberData(nameof(UnsafeConfigurations))]
    public void Validate_RejectsUnsafeServiceConfiguration(string scenario, Action<PowerForgeInstallerDefinition> mutate, string expectedMessage)
    {
        var definition = CreateServiceInstaller("App.exe");
        PowerForgeInstallerDefinitionValidator.Validate(definition);
        mutate(definition);

        var ex = Assert.Throws<InvalidOperationException>(() => PowerForgeInstallerDefinitionValidator.Validate(definition));

        Assert.True(ex.Message.Contains(expectedMessage, StringComparison.Ordinal), $"{scenario}: {ex.Message}");
    }

    [Fact]
    public async Task CompileAsync_BuildsProductionServiceInstaller_WhenOptedIn()
    {
        if (!string.Equals(Environment.GetEnvironmentVariable("POWERFORGE_RUN_WIX_COMPILE_TESTS"), "1", StringComparison.Ordinal))
            return;

        var root = Path.Combine(Path.GetTempPath(), "powerforge-wix-service-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var payload = Path.Combine(root, "App.exe");
            File.WriteAllBytes(payload, new byte[] { 0x4D, 0x5A });
            var result = await new PowerForgeWixInstallerCompiler().CompileAsync(
                CreateServiceInstaller(payload),
                new PowerForgeWixInstallerCompileRequest { WorkingDirectory = Path.Combine(root, "installer") });

            Assert.True(result.Succeeded, result.StdOut + Environment.NewLine + result.StdErr);
            Assert.DoesNotContain("warning WIX", result.StdOut, StringComparison.Ordinal);
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { /* best effort */ }
        }
    }

    internal static PowerForgeInstallerDefinition CreateServiceInstaller(string payload, string version = "1.0.0", string? upgradeCode = null)
    {
        var definition = new PowerForgeInstallerDefinition
        {
            Product =
            {
                Name = "PowerForge Service Proof",
                Version = version,
                UpgradeCode = upgradeCode ?? "{3f0b6a4e-7d39-4c5e-9a43-8f3a2f6c1d10}"
            },
            InstallDirectoryName = "PowerForge Service Proof"
        };
        definition.Directories.Add(Tree("CommonAppDataFolder", "ServiceDataFolder", "PowerForge Service Proof"));
        definition.Directories.Add(Tree("ProgramMenuFolder", "ProductMenuFolder", "PowerForge Service Proof"));
        definition.Inputs.Add(new PowerForgeInstallerInput { Id = "ServiceAccount", PropertyName = "SERVICE_ACCOUNT", Label = "Account", Secure = true });
        definition.Inputs.Add(new PowerForgeInstallerInput { Id = "ServicePassword", PropertyName = "SERVICE_PASSWORD", Label = "Password", Kind = PowerForgeInstallerInputKind.Password, Secure = true, Hidden = true });
        definition.Inputs.Add(new PowerForgeInstallerInput { Id = "ServiceStart", PropertyName = "SERVICE_START", Label = "Start type", Secure = true });
        definition.Inputs.Add(new PowerForgeInstallerInput { Id = "ApiKey", PropertyName = "API_KEY", Label = "API key", Kind = PowerForgeInstallerInputKind.Password, Secure = true, Hidden = true });
        definition.Components.Add(new PowerForgeInstallerServiceComponent
        {
            Id = "AppService",
            FileId = "AppServiceExe",
            Source = payload,
            ServiceName = "PowerForge.Proof",
            DisplayName = "PowerForge Proof",
            ControlStart = "install",
            AccountPropertyName = "SERVICE_ACCOUNT",
            PasswordPropertyName = "SERVICE_PASSWORD",
            PreserveExistingAccount = true,
            StartPropertyName = "SERVICE_START",
            PreserveExistingStartType = true,
            Recovery = new PowerForgeInstallerServiceRecovery { ResetPeriodSeconds = 3600, RestartDelaySequenceSeconds = new[] { 5, 30, 120 } },
            Dependencies =
            {
                new PowerForgeInstallerServiceDependency { Name = "Tcpip" },
                new PowerForgeInstallerServiceDependency { Name = "NetworkProvider", Group = true }
            },
            FirewallExceptions =
            {
                new PowerForgeInstallerFirewallException { Id = "AppHttp", Name = "PowerForge Proof HTTP", Port = "9837", RemoteAddresses = { "10.0.0.0/8" } }
            }
        });
        definition.Components.Add(new PowerForgeInstallerFolderComponent
        {
            Id = "ServiceData",
            DirectoryRefId = "ServiceDataFolder",
            Guid = "{b6b8f0d2-2a4e-4f7c-9d0e-5c1a7e3f9a21}",
            Permissions = { new PowerForgeInstallerFolderPermission { ServiceId = "AppService" } }
        });
        definition.Components.Add(new PowerForgeInstallerUrlShortcutComponent
        {
            Id = "AdminConsole",
            DirectoryRefId = "ProductMenuFolder",
            ShortcutId = "AdminConsoleUrl",
            Name = "Admin console",
            Url = "http://127.0.0.1:9837",
            RegistryKey = @"Software\Evotec\PowerForge Service Proof"
        });
        definition.Components.Add(new PowerForgeInstallerEnvironmentVariableComponent
        {
            Id = "ApiKeyVariable",
            Name = "POWERFORGE_PROOF_API_KEY",
            ValueProperty = "API_KEY",
            RegistryKey = @"Software\Evotec\PowerForge Service Proof"
        });
        return definition;
    }

    private static PowerForgeInstallerDirectoryTree Tree(string root, string id, string name)
        => new() { StandardDirectoryId = root, Segments = { new PowerForgeInstallerDirectorySegment { Id = id, Name = name } } };

    private static XElement FindSearch(XDocument doc, string propertyId)
        => doc.Descendants(Wix + "Property").Single(p => (string?)p.Attribute("Id") == propertyId).Element(Wix + "RegistrySearch")!;

    private static (string Command, string After, string Condition) FindServiceCommand(XDocument doc, string suffix)
    {
        var run = doc.Descendants(Wix + "Custom").Single(c => ((string)c.Attribute("Action")!).EndsWith(suffix, StringComparison.Ordinal));
        var action = (string)run.Attribute("Action")!;
        var command = doc.Descendants(Wix + "CustomAction").Single(c => (string?)c.Attribute("Property") == action);
        Assert.Contains((string?)doc.Descendants(Wix + "CustomAction").Single(c => (string?)c.Attribute("Id") == action).Attribute("DllEntry"), new[] { "WixQuietExec", "WixSilentExec" });
        return ((string)command.Attribute("Value")!, (string)run.Attribute("After")!, (string)run.Attribute("Condition")!);
    }

    private static PowerForgeInstallerServiceComponent Service(PowerForgeInstallerDefinition d)
        => d.Components.OfType<PowerForgeInstallerServiceComponent>().Single();

    private static PowerForgeInstallerFolderComponent Folder(PowerForgeInstallerDefinition d)
        => d.Components.OfType<PowerForgeInstallerFolderComponent>().Single();

    private static PowerForgeInstallerEnvironmentVariableComponent Variable(PowerForgeInstallerDefinition d)
        => d.Components.OfType<PowerForgeInstallerEnvironmentVariableComponent>().Single();

    private static PowerForgeInstallerInput Input(PowerForgeInstallerDefinition d, string property)
        => d.Inputs.Single(input => input.PropertyName == property);
}
