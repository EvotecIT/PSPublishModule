using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Xml.Linq;

namespace PowerForge;

/// <summary>
/// Emits the production service settings that ServiceInstall alone does not cover: recovery, dependencies, account and
/// start-type preservation, data-folder access, firewall rules, URL shortcuts and machine environment variables.
/// </summary>
/// <remarks>
/// Preserved values follow the same precedence as remembered settings: a value given on the command line wins, then the
/// value read from the existing service's SCM registry key, then the authored default. The registry search writes to a
/// separate <c>*_EXISTING</c> property so AppSearch never replaces a command-line value.
/// </remarks>
internal static class PowerForgeWixInstallerServiceConfigurationEmitter
{
    internal static readonly XNamespace FirewallNamespace = "http://wixtoolset.org/schemas/v4/wxs/firewall";
    private static readonly XNamespace WixNamespace = "http://wixtoolset.org/schemas/v4/wxs";
    private static readonly XNamespace UtilNamespace = "http://wixtoolset.org/schemas/v4/wxs/util";
    private const string ServicesKey = @"SYSTEM\CurrentControlSet\Services\";
    private const string LocalSystemAclAccount = @"NT AUTHORITY\SYSTEM";
    private const string QuotePropertyName = "PfEnvQuote";
    private const string GuardAnchor = "PowerForge.GuardAnchor";
    private const string MachineEnvironmentKey = @"SYSTEM\CurrentControlSet\Control\Session Manager\Environment";

    internal static readonly string[] StartTypes = { "auto", "demand", "disabled" };

    internal static bool RequiresUtilExtension(PowerForgeInstallerDefinition definition)
        => definition.Components.OfType<PowerForgeInstallerUrlShortcutComponent>().Any() ||
           definition.Components.OfType<PowerForgeInstallerEnvironmentVariableComponent>().Any(variable => HasValue(variable.ValueProperty)) ||
           definition.Components.OfType<PowerForgeInstallerFolderComponent>().Any(folder => folder.Permissions.Count > 0) ||
           definition.Components.OfType<PowerForgeInstallerServiceComponent>()
               .Any(service => HasStartProperty(service) || (service.ScriptInstall is null && service.Recovery is not null));

    internal static bool RequiresFirewallExtension(PowerForgeInstallerDefinition definition)
        => definition.Components.OfType<PowerForgeInstallerServiceComponent>().Any(service => service.FirewallExceptions.Count > 0);

    internal static string ExistingPropertyName(string propertyName) => propertyName.Trim() + "_EXISTING";

    internal static string AclAccountPropertyName(PowerForgeInstallerServiceComponent service)
        => "PfSvc_" + Hash(service) + "_AclAccount";

    internal static string PasswordExemptPropertyName(PowerForgeInstallerServiceComponent service)
        => "PfSvc_" + Hash(service) + "_PasswordExempt";

    internal static string ActionPrefix(PowerForgeInstallerServiceComponent service) => "PFSvc_" + Hash(service);

    internal static string EnvironmentActionPrefix(PowerForgeInstallerEnvironmentVariableComponent variable)
        => "PFEnv_" + PowerForgeWixInstallerServiceScriptEmitter.HashId(variable.Id).ToUpperInvariant();

    internal static string EnvironmentExistingPropertyName(PowerForgeInstallerEnvironmentVariableComponent variable)
        => "PFENV_" + PowerForgeWixInstallerServiceScriptEmitter.HashId(variable.Id).ToUpperInvariant() + "_EXISTING";

    internal static string StartControlComponentId(PowerForgeInstallerServiceComponent service) => ActionPrefix(service) + ".Start";

    /// <summary>Generated identifiers, so the validator can reject collisions with authored ones.</summary>
    internal static IEnumerable<string> GetGeneratedPropertyNames(PowerForgeInstallerDefinition definition)
    {
        foreach (var service in definition.Components.OfType<PowerForgeInstallerServiceComponent>())
        {
            if (service.PreserveExistingAccount && HasValue(service.AccountPropertyName))
                yield return ExistingPropertyName(service.AccountPropertyName!);
            if (service.PreserveExistingStartType && HasStartProperty(service))
                yield return ExistingPropertyName(service.StartPropertyName!);
            if (UsesAclAccountProperty(definition, service))
                yield return AclAccountPropertyName(service);
        }

        foreach (var variable in definition.Components.OfType<PowerForgeInstallerEnvironmentVariableComponent>())
        {
            if (HasValue(variable.ValueProperty))
                yield return EnvironmentExistingPropertyName(variable);
        }
    }

    internal static IEnumerable<XElement> EmitPackageElements(PowerForgeInstallerDefinition definition)
    {
        var elements = new List<XElement>();
        var sequence = new XElement(WixNamespace + "InstallExecuteSequence");
        foreach (var service in definition.Components.OfType<PowerForgeInstallerServiceComponent>())
        {
            var prefix = ActionPrefix(service);
            var previous = "AppSearch";
            if (HasValue(service.AccountPropertyName) && (service.PreserveExistingAccount || UsesAclAccountProperty(definition, service)))
                AddDeclaredProperty(definition, elements, service.AccountPropertyName!);
            if (HasStartProperty(service))
                AddDeclaredProperty(definition, elements, service.StartPropertyName!);

            if (service.PreserveExistingAccount && HasValue(service.AccountPropertyName))
                previous = EmitAccountPreservation(service, prefix, previous, elements, sequence);
            if (HasStartProperty(service))
                EmitStartType(service, prefix, ref previous, elements, sequence);
            if (UsesAclAccountProperty(definition, service))
                EmitAclAccount(service, prefix, previous, elements);
            if (service.ScriptInstall is null && service.Recovery is { } recovery)
                EmitRecovery(service, recovery, prefix, elements, sequence);
        }

        foreach (var variable in definition.Components.OfType<PowerForgeInstallerEnvironmentVariableComponent>())
        {
            if (HasValue(variable.ValueProperty))
                EmitEnvironmentCommands(variable, elements, sequence);
        }

        // reg.exe does not notify running programs, so the util broadcast after InstallFinalize lets Explorer pick up
        // the change, as MSI does for Environment rows.
        if (definition.Components.OfType<PowerForgeInstallerEnvironmentVariableComponent>().Any(variable => HasValue(variable.ValueProperty)))
            elements.Add(new XElement(UtilNamespace + "BroadcastEnvironmentChange"));

        // Guards run after InstallValidate, which sets REMOVE="ALL" when the top feature is removed, and before an
        // upgrade removes the old product or any change starts, so a rejected upgrade leaves the old version installed.
        var guardAnchor = definition.Product.MajorUpgradeSchedule == PowerForgeInstallerMajorUpgradeSchedule.AfterInstallValidate
            ? "RemoveExistingProducts"
            : "InstallInitialize";
        foreach (var guard in sequence.Elements().Where(custom => (string?)custom.Attribute("Before") == GuardAnchor))
            guard.SetAttributeValue("Before", guardAnchor);

        foreach (var element in elements)
            yield return element;
        if (sequence.HasElements)
            yield return sequence;
    }

    private static void EmitEnvironmentCommands(
        PowerForgeInstallerEnvironmentVariableComponent variable,
        ICollection<XElement> elements,
        XElement sequence)
    {
        // The Environment and Registry tables log the formatted value in their ActionData even when the property is
        // hidden, so a value taken from an input is written by reg.exe through WixSilentExec, which logs nothing.
        var property = variable.ValueProperty!.Trim();
        var prefix = EnvironmentActionPrefix(variable);
        var existing = EnvironmentExistingPropertyName(variable);
        elements.Add(new XElement(
            WixNamespace + "Property",
            new XAttribute("Id", existing),
            new XAttribute("Secure", "yes"),
            new XAttribute("Hidden", "yes"),
            new XElement(
                WixNamespace + "RegistrySearch",
                new XAttribute("Id", existing + "_SEARCH"),
                new XAttribute("Root", "HKLM"),
                new XAttribute("Key", MachineEnvironmentKey),
                new XAttribute("Name", variable.Name.Trim()),
                new XAttribute("Type", "raw"))));

        // reg.exe receives the value as a quoted argument, which cannot carry a quote or a trailing backslash.
        if (!elements.Any(element => element.Name == WixNamespace + "Property" && (string?)element.Attribute("Id") == QuotePropertyName))
            elements.Add(new XElement(WixNamespace + "Property", new XAttribute("Id", QuotePropertyName), new XAttribute("Value", "\"")));
        var guardId = prefix + ".Invalid";
        elements.Add(new XElement(
            WixNamespace + "CustomAction",
            new XAttribute("Id", guardId),
            new XAttribute("Error", property + " cannot contain double quotes or end with a backslash.")));
        sequence.Add(new XElement(
            WixNamespace + "Custom",
            new XAttribute("Action", guardId),
            new XAttribute("Before", GuardAnchor),
            new XAttribute("Condition", RequireConditionLength(
                "NOT REMOVE=\"ALL\" AND (" + property + " >< " + QuotePropertyName + " OR " + property + " >> \"\\\")"))));

        var value = "\"HKLM\\" + MachineEnvironmentKey + "\" /v \"" + variable.Name.Trim() + "\"";
        var writeId = prefix + ".Write";
        AddQuietExec(elements, sequence, writeId, "reg.exe",
            "add " + value + " /t REG_SZ /d \"[" + property + "]\" /f /reg:64",
            "NOT REMOVE=\"ALL\" AND " + property, "After", "WriteRegistryValues", hideTarget: true);
        // Each change has a rollback inverse: delete a variable that did not exist, or put back the previous value.
        // A raw registry search returns a plain string unchanged but prefixes '#' to an expandable string or to a
        // string that starts with '#', so only plain values without a quote or trailing backslash can be put back.
        var restorable = " AND " + existing + " AND NOT " + existing + " << \"#\" AND NOT " + existing + " >< " + QuotePropertyName +
            " AND NOT " + existing + " >> \"\\\"";
        var delete = "delete " + value + " /f /reg:64";
        var restore = "add " + value + " /t REG_SZ /d \"[" + existing + "]\" /f /reg:64";
        var writeCondition = "NOT REMOVE=\"ALL\" AND " + property;
        AddQuietExec(elements, sequence, prefix + ".WriteRollback", "reg.exe", delete,
            writeCondition + " AND NOT " + existing, "Before", writeId, execute: "rollback", ignoreFailure: true);
        AddQuietExec(elements, sequence, prefix + ".WriteRestore", "reg.exe", restore,
            writeCondition + restorable, "Before", writeId, execute: "rollback", hideTarget: true, ignoreFailure: true);
        if (!variable.PreserveExistingValue)
        {
            var clearId = prefix + ".Clear";
            var clearCondition = "NOT REMOVE=\"ALL\" AND NOT " + property;
            AddQuietExec(elements, sequence, clearId, "reg.exe", delete, clearCondition, "After", "WriteRegistryValues", ignoreFailure: true);
            AddQuietExec(elements, sequence, prefix + ".ClearRestore", "reg.exe", restore,
                clearCondition + restorable, "Before", clearId, execute: "rollback", hideTarget: true, ignoreFailure: true);
        }

        // A major upgrade removes the old product with UPGRADINGPRODUCTCODE set, so the variable survives it.
        var removeId = prefix + ".Remove";
        var removeCondition = "REMOVE=\"ALL\" AND NOT UPGRADINGPRODUCTCODE";
        AddQuietExec(elements, sequence, removeId, "reg.exe", delete, removeCondition, "After", "RemoveRegistryValues", ignoreFailure: true);
        AddQuietExec(elements, sequence, prefix + ".RemoveRestore", "reg.exe", restore,
            removeCondition + restorable, "Before", removeId, execute: "rollback", hideTarget: true, ignoreFailure: true);
    }

    private static string EmitAccountPreservation(
        PowerForgeInstallerServiceComponent service,
        string prefix,
        string previous,
        ICollection<XElement> elements,
        XElement sequence)
    {
        var account = service.AccountPropertyName!.Trim();
        var existing = ExistingPropertyName(account);
        elements.Add(CreateExistingServiceSearch(existing, service, "ObjectName"));
        previous = AddSetProperty(elements, prefix + ".AccountExisting", account, "[" + existing + "]", previous,
            existing + " AND NOT " + account);
        if (HasValue(service.Account))
        {
            previous = AddSetProperty(elements, prefix + ".AccountDefault", account,
                PowerForgeWixInstallerFormatting.EscapeFormattedText(service.Account.Trim()), previous, "NOT " + account);
        }

        // Windows keeps no readable copy of a service password, so a preserved user account needs one again.
        // Built-in, virtual and group managed service accounts do not.
        var guardId = prefix + ".AccountPassword";
        var password = HasValue(service.PasswordPropertyName) ? service.PasswordPropertyName!.Trim() : null;
        elements.Add(new XElement(
            WixNamespace + "CustomAction",
            new XAttribute("Id", guardId),
            new XAttribute("Error",
                "The existing " + PowerForgeWixInstallerFormatting.EscapeFormattedText(service.ServiceName) +
                " service runs as [" + account + "], which needs a password. " +
                (password is null
                    ? "Pass " + account + " with a managed service account on the command line."
                    : "Pass " + password + " on the command line, or " + account + " with another account."))));
        // Sequence conditions are limited to 255 characters, so the exemptions are resolved into a property first.
        var exempt = PasswordExemptPropertyName(service);
        previous = AddSetProperty(elements, prefix + ".AccountManaged", exempt, "1", previous,
            account + " >> \"$\" OR " + account + " ~= \"LocalSystem\"");
        previous = AddSetProperty(elements, prefix + ".AccountBuiltIn", exempt, "1", previous,
            account + " ~<< \"NT AUTHORITY\\\" OR " + account + " ~<< \"NT SERVICE\\\"");
        sequence.Add(new XElement(
            WixNamespace + "Custom",
            new XAttribute("Action", guardId),
            new XAttribute("Before", GuardAnchor),
            new XAttribute("Condition", RequireConditionLength(
                "NOT REMOVE=\"ALL\" AND " + existing + " AND " + account + " = " + existing + " AND NOT " + exempt +
                (password is null ? string.Empty : " AND NOT " + password)))));
        return previous;
    }

    private static void EmitStartType(
        PowerForgeInstallerServiceComponent service,
        string prefix,
        ref string previous,
        ICollection<XElement> elements,
        XElement sequence)
    {
        var start = service.StartPropertyName!.Trim();
        if (service.PreserveExistingStartType)
        {
            var existing = ExistingPropertyName(start);
            elements.Add(CreateExistingServiceSearch(existing, service, "Start"));
            // The SCM stores the start type as a DWORD, which a raw registry search returns as "#2".
            for (var i = 0; i < StartTypes.Length; i++)
            {
                var value = (i + 2).ToString(CultureInfo.InvariantCulture);
                previous = AddSetProperty(elements, prefix + ".StartExisting" + value, start, StartTypes[i], previous,
                    "NOT " + start + " AND " + existing + " = \"#" + value + "\"");
            }
        }

        previous = AddSetProperty(elements, prefix + ".StartDefault", start, service.Start.Trim().ToLowerInvariant(), previous,
            "NOT " + start);

        var invalidId = prefix + ".StartInvalid";
        elements.Add(new XElement(
            WixNamespace + "CustomAction",
            new XAttribute("Id", invalidId),
            new XAttribute("Error",
                start + " must be auto, demand or disabled for the " +
                PowerForgeWixInstallerFormatting.EscapeFormattedText(service.ServiceName) + " service.")));
        sequence.Add(new XElement(
            WixNamespace + "Custom",
            new XAttribute("Action", invalidId),
            new XAttribute("Before", GuardAnchor),
            new XAttribute("Condition", RequireConditionLength(
                "NOT REMOVE=\"ALL\" AND " + string.Join(" AND ", StartTypes.Select(type => start + " <> \"" + type + "\""))))));

        // ServiceInstall stores the start type as a number that MSI does not format, so a different start type is
        // applied after the service is registered and before it is started.
        // In maintenance a service kept by ControlRemove="uninstall" can hold another start type, such as disabled,
        // so the resolved one is applied even when it equals the authored default.
        AddServiceCommand(elements, sequence, prefix + ".StartType", "InstallServices",
            "config \"" + service.ServiceName + "\" start= [" + start + "]",
            "NOT REMOVE=\"ALL\" AND (" + start + " <> \"" + service.Start.Trim().ToLowerInvariant() + "\" OR Installed)");
    }

    private static void EmitRecovery(
        PowerForgeInstallerServiceComponent service,
        PowerForgeInstallerServiceRecovery recovery,
        string prefix,
        ICollection<XElement> elements,
        XElement sequence)
    {
        // The MsiServiceConfig tables behind WiX ServiceConfig are documented as unreliable, so recovery uses the same
        // sc.exe failure and failureflag calls as the service lifecycle, after the service is registered.
        var actions = string.Join("/", ResolveRestartDelays(recovery)
            .Select(delay => "restart/" + checked(delay * 1000).ToString(CultureInfo.InvariantCulture)));
        const string condition = "NOT REMOVE=\"ALL\"";
        var failureId = prefix + ".Recovery";
        AddServiceCommand(elements, sequence, failureId, "InstallServices",
            "failure \"" + service.ServiceName + "\" reset= " + recovery.ResetPeriodSeconds.ToString(CultureInfo.InvariantCulture) +
            " actions= " + actions, condition);
        AddServiceCommand(elements, sequence, prefix + ".RecoveryFlag", failureId,
            "failureflag \"" + service.ServiceName + "\" " + (recovery.ApplyToNonCrashFailures ? "1" : "0"), condition);
    }

    private static void AddServiceCommand(
        ICollection<XElement> elements,
        XElement sequence,
        string actionId,
        string after,
        string arguments,
        string condition)
        => AddQuietExec(elements, sequence, actionId, "sc.exe", arguments, condition, "After", after);

    private static void AddQuietExec(
        ICollection<XElement> elements,
        XElement sequence,
        string actionId,
        string executable,
        string arguments,
        string condition,
        string position,
        string anchor,
        string execute = "deferred",
        bool hideTarget = false,
        bool ignoreFailure = false)
    {
        // The command is stored in the 255-character CustomAction Target column.
        var command = "\"[SystemFolder]" + executable + "\" " + arguments;
        if (command.Length > 255)
        {
            throw new InvalidOperationException(
                $"Generated installer command is longer than 255 characters; use shorter service or variable names. Command: {command}");
        }

        condition = RequireConditionLength(condition);
        var setId = actionId + ".Set";
        if (hideTarget)
            elements.Add(new XElement(WixNamespace + "Property", new XAttribute("Id", actionId), new XAttribute("Hidden", "yes")));
        elements.Add(new XElement(
            WixNamespace + "CustomAction",
            new XAttribute("Id", setId),
            new XAttribute("Property", actionId),
            new XAttribute("Value", command),
            new XAttribute("Execute", "immediate")));
        var action = new XElement(
            WixNamespace + "CustomAction",
            new XAttribute("Id", actionId),
            new XAttribute("BinaryRef", "Wix4UtilCA_$(sys.BUILDARCHSHORT)"),
            // WixQuietExec logs the command line even with HideTarget, so a command that carries a secret runs silently.
            new XAttribute("DllEntry", hideTarget ? "WixSilentExec" : "WixQuietExec"),
            new XAttribute("Execute", execute),
            new XAttribute("Return", ignoreFailure ? "ignore" : "check"),
            new XAttribute("Impersonate", "no"));
        if (hideTarget)
            action.Add(new XAttribute("HideTarget", "yes"));
        elements.Add(action);
        sequence.Add(
            new XElement(WixNamespace + "Custom", new XAttribute("Action", setId),
                new XAttribute("Before", actionId), new XAttribute("Condition", condition)),
            new XElement(WixNamespace + "Custom", new XAttribute("Action", actionId),
                new XAttribute(position, anchor), new XAttribute("Condition", condition)));
    }

    private static void EmitAclAccount(
        PowerForgeInstallerServiceComponent service,
        string prefix,
        string previous,
        ICollection<XElement> elements)
    {
        // util:PermissionEx resolves names with LookupAccountName, which does not know the SCM aliases.
        var account = service.AccountPropertyName!.Trim();
        var acl = AclAccountPropertyName(service);
        previous = AddSetProperty(elements, prefix + ".AclAccount", acl, "[" + account + "]", previous, account);
        previous = AddSetProperty(elements, prefix + ".AclSystem", acl, LocalSystemAclAccount, previous,
            "NOT " + acl + " OR " + acl + " ~= \"LocalSystem\" OR " + acl + " ~= \".\\LocalSystem\" OR " + acl +
            " ~= \"NT AUTHORITY\\LocalSystem\"");
        previous = AddSetProperty(elements, prefix + ".AclLocalService", acl, @"NT AUTHORITY\LOCAL SERVICE", previous,
            acl + " ~= \"NT AUTHORITY\\LocalService\"");
        AddSetProperty(elements, prefix + ".AclNetworkService", acl, @"NT AUTHORITY\NETWORK SERVICE", previous,
            acl + " ~= \"NT AUTHORITY\\NetworkService\"");
    }

    /// <summary>Dependency children of ServiceInstall.</summary>
    internal static IEnumerable<XElement> EmitServiceInstallChildren(PowerForgeInstallerServiceComponent service)
    {
        foreach (var dependency in service.Dependencies)
        {
            var element = new XElement(WixNamespace + "ServiceDependency", new XAttribute("Id", dependency.Name.Trim()));
            if (dependency.Group)
                element.Add(new XAttribute("Group", "yes"));
            yield return element;
        }
    }

    internal static IReadOnlyList<int> ResolveRestartDelays(PowerForgeInstallerServiceRecovery recovery)
        => recovery.RestartDelaySequenceSeconds is { Length: > 0 } sequence
            ? sequence
            : new[] { recovery.RestartDelaySeconds, recovery.RestartDelaySeconds, recovery.RestartDelaySeconds };

    internal static IEnumerable<XElement> EmitFirewallExceptions(PowerForgeInstallerServiceComponent service)
    {
        foreach (var rule in service.FirewallExceptions)
        {
            var element = new XElement(
                FirewallNamespace + "FirewallException",
                new XAttribute("Id", rule.Id.Trim()),
                new XAttribute("Name", rule.Name),
                new XAttribute("Port", rule.Port.Trim()),
                new XAttribute("Protocol", rule.Protocol == PowerForgeInstallerFirewallProtocol.Udp ? "udp" : "tcp"),
                new XAttribute("Profile", rule.Profile.ToString().ToLowerInvariant()),
                new XAttribute("Program", "[#" + service.FileId + "]"));
            if (!string.IsNullOrWhiteSpace(rule.Description))
                element.Add(new XAttribute("Description", rule.Description!));
            if (rule.IgnoreFailure)
                element.Add(new XAttribute("IgnoreFailure", "yes"));
            if (rule.RemoteAddresses.Count > 0)
            {
                element.Add(rule.RemoteAddresses.Select(address =>
                    new XElement(FirewallNamespace + "RemoteAddress", new XAttribute("Value", address.Trim()))));
            }
            else
            {
                element.Add(new XAttribute("Scope", rule.Scope == PowerForgeInstallerFirewallScope.LocalSubnet ? "localSubnet" : "any"));
            }

            yield return element;
        }
    }

    /// <summary>
    /// ServiceControl start value for the service component. When the start type comes from a property, starting on
    /// install moves to a conditioned component so a disabled service is not started.
    /// </summary>
    internal static string? ResolveServiceControlStart(PowerForgeInstallerServiceComponent service)
    {
        if (!MovesInstallStart(service))
            return service.ControlStart;

        return string.Equals(service.ControlStart.Trim(), "both", StringComparison.OrdinalIgnoreCase) ? "uninstall" : null;
    }

    internal static XElement? EmitComponents(PowerForgeInstallerDefinition definition)
    {
        var fragment = new XElement(WixNamespace + "Fragment");
        foreach (var service in definition.Components.OfType<PowerForgeInstallerServiceComponent>().Where(MovesInstallStart))
        {
            var start = service.StartPropertyName!.Trim();
            fragment.Add(new XElement(
                WixNamespace + "DirectoryRef",
                new XAttribute("Id", service.DirectoryRefId),
                new XElement(
                    WixNamespace + "Component",
                    new XAttribute("Id", StartControlComponentId(service)),
                    new XAttribute("Guid", "*"),
                    new XAttribute("Condition", start + " <> \"disabled\""),
                    // Re-evaluate the condition on repair and reinstall, so a changed start type takes effect.
                    new XAttribute("Transitive", "yes"),
                    new XElement(
                        WixNamespace + "ServiceControl",
                        new XAttribute("Id", ActionPrefix(service) + ".StartControl"),
                        new XAttribute("Name", service.ServiceName),
                        new XAttribute("Start", "install"),
                        new XAttribute("Wait", "yes")),
                    new XElement(
                        WixNamespace + "RegistryValue",
                        new XAttribute("Root", "HKLM"),
                        new XAttribute("Key", ResolveProductRegistryKey(definition)),
                        new XAttribute("Name", service.ServiceName + ".Start"),
                        new XAttribute("Type", "string"),
                        new XAttribute("Value", "[" + start + "]"),
                        new XAttribute("KeyPath", "yes")))));
        }

        return fragment.HasElements ? fragment : null;
    }

    internal static IEnumerable<XElement> EmitComponentRefs(PowerForgeInstallerDefinition definition)
        => definition.Components.OfType<PowerForgeInstallerServiceComponent>()
            .Where(MovesInstallStart)
            .Select(service => new XElement(WixNamespace + "ComponentRef", new XAttribute("Id", StartControlComponentId(service))));

    internal static IEnumerable<XElement> EmitFolderPermissions(
        PowerForgeInstallerDefinition definition,
        PowerForgeInstallerFolderComponent folder)
    {
        foreach (var permission in folder.Permissions)
        {
            var service = FindService(definition, permission.ServiceId)
                ?? throw new InvalidOperationException($"Folder component '{folder.Id}' references unknown service '{permission.ServiceId}'.");
            var user = HasValue(service.AccountPropertyName)
                ? "[" + AclAccountPropertyName(service) + "]"
                : NormalizeAclAccount(service.Account);
            var element = new XElement(UtilNamespace + "PermissionEx", new XAttribute("User", user));
            element.Add(new XAttribute("GenericRead", "yes"), new XAttribute("GenericExecute", "yes"));
            if (permission.Access == PowerForgeInstallerFolderAccess.Modify)
                element.Add(new XAttribute("GenericWrite", "yes"), new XAttribute("Delete", "yes"));
            yield return element;
        }
    }

    internal static XElement EmitUrlShortcutComponent(PowerForgeInstallerUrlShortcutComponent shortcut)
    {
        var internetShortcut = new XElement(
            UtilNamespace + "InternetShortcut",
            new XAttribute("Id", shortcut.ShortcutId),
            new XAttribute("Directory", shortcut.DirectoryRefId),
            new XAttribute("Name", shortcut.Name),
            new XAttribute("Target", shortcut.EscapeLiteralBrackets
                ? PowerForgeWixInstallerFormatting.EscapeFormattedText(shortcut.Url.Trim())
                : shortcut.Url.Trim()),
            new XAttribute("Type", "url"));
        if (!string.IsNullOrWhiteSpace(shortcut.IconFile))
            internetShortcut.Add(new XAttribute("IconFile", shortcut.IconFile!));

        return new XElement(
            WixNamespace + "Component",
            new XAttribute("Id", shortcut.Id),
            new XAttribute("Guid", shortcut.Guid),
            internetShortcut,
            new XElement(WixNamespace + "RemoveFolder", new XAttribute("Id", shortcut.Id + "RemoveFolder"), new XAttribute("On", "uninstall")),
            new XElement(
                WixNamespace + "RegistryValue",
                // Start menu and desktop folders count as user profile locations for ICE38.
                new XAttribute("Root", "HKCU"),
                new XAttribute("Key", shortcut.RegistryKey),
                new XAttribute("Name", shortcut.RegistryValueName),
                new XAttribute("Type", "integer"),
                new XAttribute("Value", "1"),
                new XAttribute("KeyPath", "yes")));
    }

    internal static XElement EmitEnvironmentVariableComponent(PowerForgeInstallerEnvironmentVariableComponent variable)
    {
        // A value taken from an input is written by EmitEnvironmentCommands; the component only tracks the feature.
        return new XElement(
            WixNamespace + "Component",
            new XAttribute("Id", variable.Id),
            new XAttribute("Guid", variable.Guid),
            HasValue(variable.ValueProperty) ? null : new XElement(
                WixNamespace + "Environment",
                new XAttribute("Id", variable.Id),
                new XAttribute("Name", variable.Name.Trim()),
                new XAttribute("Value", variable.Value!),
                new XAttribute("Action", "set"),
                new XAttribute("Part", "all"),
                new XAttribute("System", "yes"),
                new XAttribute("Permanent", "no")),
            new XElement(
                WixNamespace + "RegistryValue",
                new XAttribute("Root", "HKLM"),
                new XAttribute("Key", variable.RegistryKey),
                new XAttribute("Name", variable.Id),
                new XAttribute("Type", "integer"),
                new XAttribute("Value", "1"),
                new XAttribute("KeyPath", "yes")));
    }

    internal static PowerForgeInstallerServiceComponent? FindService(PowerForgeInstallerDefinition definition, string? serviceId)
        => definition.Components.OfType<PowerForgeInstallerServiceComponent>()
            .FirstOrDefault(service => string.Equals(service.Id, serviceId?.Trim(), StringComparison.OrdinalIgnoreCase));

    internal static bool IsLocalSystemAccount(string? account)
        => string.IsNullOrWhiteSpace(account) ||
           account!.Trim() is var trimmed &&
           (string.Equals(trimmed, "LocalSystem", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(trimmed, @".\LocalSystem", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(trimmed, @"NT AUTHORITY\LocalSystem", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(trimmed, @"NT AUTHORITY\SYSTEM", StringComparison.OrdinalIgnoreCase));

    private static string NormalizeAclAccount(string account)
    {
        var trimmed = account.Trim();
        if (string.Equals(trimmed, @"NT AUTHORITY\LocalService", StringComparison.OrdinalIgnoreCase))
            return @"NT AUTHORITY\LOCAL SERVICE";
        if (string.Equals(trimmed, @"NT AUTHORITY\NetworkService", StringComparison.OrdinalIgnoreCase))
            return @"NT AUTHORITY\NETWORK SERVICE";
        return PowerForgeWixInstallerFormatting.EscapeFormattedText(trimmed);
    }

    private static bool UsesAclAccountProperty(PowerForgeInstallerDefinition definition, PowerForgeInstallerServiceComponent service)
        => HasValue(service.AccountPropertyName) &&
           definition.Components.OfType<PowerForgeInstallerFolderComponent>()
               .SelectMany(folder => folder.Permissions)
               .Any(permission => string.Equals(permission.ServiceId?.Trim(), service.Id, StringComparison.OrdinalIgnoreCase));

    private static bool MovesInstallStart(PowerForgeInstallerServiceComponent service)
        => HasStartProperty(service) &&
           (string.Equals(service.ControlStart?.Trim(), "install", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(service.ControlStart?.Trim(), "both", StringComparison.OrdinalIgnoreCase));

    private static bool HasStartProperty(PowerForgeInstallerServiceComponent service)
        => service.ScriptInstall is null && HasValue(service.StartPropertyName);

    private static void AddDeclaredProperty(PowerForgeInstallerDefinition definition, ICollection<XElement> elements, string propertyName)
    {
        // Declared inputs already emit their Property element; the validator requires those to be Secure.
        var name = propertyName.Trim();
        if (definition.Inputs.Any(input => string.Equals(input.PropertyName, name, StringComparison.Ordinal)) ||
            elements.Any(element => element.Name == WixNamespace + "Property" && (string?)element.Attribute("Id") == name))
        {
            return;
        }

        elements.Add(new XElement(WixNamespace + "Property", new XAttribute("Id", name), new XAttribute("Secure", "yes")));
    }

    private static XElement CreateExistingServiceSearch(string propertyId, PowerForgeInstallerServiceComponent service, string valueName)
        => new(
            WixNamespace + "Property",
            new XAttribute("Id", propertyId),
            new XAttribute("Secure", "yes"),
            new XElement(
                WixNamespace + "RegistrySearch",
                new XAttribute("Id", propertyId + "_SEARCH"),
                new XAttribute("Root", "HKLM"),
                new XAttribute("Key", ServicesKey + service.ServiceName),
                new XAttribute("Name", valueName),
                new XAttribute("Type", "raw")));

    private static string AddSetProperty(
        ICollection<XElement> elements,
        string actionId,
        string propertyId,
        string value,
        string after,
        string condition)
    {
        elements.Add(new XElement(
            WixNamespace + "SetProperty",
            new XAttribute("Action", actionId),
            new XAttribute("Id", propertyId),
            new XAttribute("Value", value),
            new XAttribute("After", after),
            new XAttribute("Sequence", "both"),
            new XAttribute("Condition", RequireConditionLength(condition))));
        return actionId;
    }

    private static string RequireConditionLength(string condition)
    {
        // Windows Installer stores sequence conditions in a 255-character column.
        if (condition.Length > 255)
        {
            throw new InvalidOperationException(
                $"Generated installer condition is longer than 255 characters; use shorter service property names. Condition: {condition}");
        }

        return condition;
    }

    private static string ResolveProductRegistryKey(PowerForgeInstallerDefinition definition)
        => @"Software\" + definition.Product.Manufacturer.Trim() + @"\" + definition.Product.Name.Trim();

    private static string Hash(PowerForgeInstallerServiceComponent service)
        => PowerForgeWixInstallerServiceScriptEmitter.HashId(service.Id).ToUpperInvariant();

    private static bool HasValue(string? value) => !string.IsNullOrWhiteSpace(value);
}
