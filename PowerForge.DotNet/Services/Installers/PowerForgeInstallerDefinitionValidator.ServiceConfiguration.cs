using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace PowerForge;

internal static partial class PowerForgeInstallerDefinitionValidator
{
    private const int MaxRestartDelaySeconds = int.MaxValue / 1000;

    private static readonly Regex FirewallPortPropertyPattern = new(
        @"^\[[A-Z_][A-Z0-9_]*\]$",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    // Remote address values that Windows Firewall treats as "any address".
    private static readonly HashSet<string> UnrestrictedRemoteAddresses = new(StringComparer.OrdinalIgnoreCase)
    {
        "*", "Any", "Internet", "0.0.0.0/0", "::/0", "0.0.0.0-255.255.255.255"
    };

    private static readonly HashSet<string> ProtectedEnvironmentVariables = new(StringComparer.OrdinalIgnoreCase)
    {
        "PATH", "PATHEXT", "PSModulePath", "ComSpec", "windir", "SystemRoot", "SystemDrive", "TEMP", "TMP",
        "ProgramData", "ProgramFiles", "ProgramFiles(x86)", "ProgramW6432", "ALLUSERSPROFILE", "PUBLIC",
        "OS", "PROCESSOR_ARCHITECTURE", "NUMBER_OF_PROCESSORS", "DriverData"
    };

    private static void ValidateServiceConfiguration(PowerForgeInstallerDefinition definition)
    {
        var services = definition.Components.OfType<PowerForgeInstallerServiceComponent>().ToArray();
        foreach (var service in services)
        {
            ValidateServiceRecovery(service);
            ValidateServiceDependencies(service);
            ValidateServiceStartProperty(definition, service);
            ValidateServiceAccountPreservation(definition, service);
            ValidateFirewallExceptions(service);
        }

        EnsureUnique(
            services.SelectMany(service => service.FirewallExceptions).Select(rule => rule.Id),
            "installer firewall exception ID");

        var inputProperties = new HashSet<string>(
            definition.Inputs.Select(input => input.PropertyName?.Trim() ?? string.Empty),
            StringComparer.Ordinal);
        var generatedProperties = new HashSet<string>(StringComparer.Ordinal);
        foreach (var generated in PowerForgeWixInstallerServiceConfigurationEmitter.GetGeneratedPropertyNames(definition))
        {
            RequireWixIdentifier(generated, $"generated property '{generated}'");
            if (!generatedProperties.Add(generated))
                throw new InvalidOperationException(
                    $"Generated property '{generated}' is produced by more than one service setting. Use a separate input property for each service.");
            if (inputProperties.Contains(generated))
                throw new InvalidOperationException($"Input property '{generated}' collides with a property generated for service settings.");
        }

        var programDataDirectories = ResolveProgramDataDirectoryIds(definition);
        foreach (var folder in definition.Components.OfType<PowerForgeInstallerFolderComponent>())
            ValidateFolderPermissions(definition, folder, programDataDirectories);

        foreach (var shortcut in definition.Components.OfType<PowerForgeInstallerUrlShortcutComponent>())
            ValidateUrlShortcut(shortcut);

        var variables = definition.Components.OfType<PowerForgeInstallerEnvironmentVariableComponent>().ToArray();
        foreach (var variable in variables)
            ValidateEnvironmentVariable(definition, variable);
        EnsureUnique(variables.Select(variable => variable.Name), "installer environment variable name");
    }

    private static void ValidateServiceRecovery(PowerForgeInstallerServiceComponent service)
    {
        if (service.Recovery is not { } recovery)
            return;

        if (service.ScriptInstall is not null)
            throw new InvalidOperationException(
                $"Service component '{service.Id}' cannot set Recovery when ScriptInstall owns service registration. Configure recovery in the install script.");
        if (recovery.ResetPeriodSeconds < 0)
            throw new InvalidOperationException($"Service component '{service.Id}' Recovery.ResetPeriodSeconds must be greater than or equal to 0.");

        foreach (var delay in PowerForgeWixInstallerServiceConfigurationEmitter.ResolveRestartDelays(recovery))
        {
            if (delay < 0 || delay > MaxRestartDelaySeconds)
            {
                throw new InvalidOperationException(
                    $"Service component '{service.Id}' Recovery restart delays must be between 0 and {MaxRestartDelaySeconds.ToString(CultureInfo.InvariantCulture)} seconds.");
            }
        }
    }

    private static void ValidateServiceDependencies(PowerForgeInstallerServiceComponent service)
    {
        if (service.Dependencies.Count == 0)
            return;

        if (service.ScriptInstall is not null)
            throw new InvalidOperationException(
                $"Service component '{service.Id}' cannot set Dependencies when ScriptInstall owns service registration.");
        foreach (var dependency in service.Dependencies)
        {
            Require(dependency?.Name, $"service component '{service.Id}' dependency Name");
            var name = dependency!.Name.Trim();
            if (name.IndexOfAny(new[] { '/', '\\', '"' }) >= 0)
                throw new InvalidOperationException($"Service component '{service.Id}' dependency '{name}' contains an invalid character.");
            if (!dependency.Group && string.Equals(name, service.ServiceName?.Trim(), StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"Service component '{service.Id}' cannot depend on itself.");
        }

        EnsureUnique(
            service.Dependencies.Select(dependency => (dependency.Group ? "+" : string.Empty) + dependency.Name.Trim()),
            $"service component '{service.Id}' dependency");
    }

    private static void ValidateServiceStartProperty(PowerForgeInstallerDefinition definition, PowerForgeInstallerServiceComponent service)
    {
        if (string.IsNullOrWhiteSpace(service.StartPropertyName))
        {
            if (service.PreserveExistingStartType)
                throw new InvalidOperationException($"Service component '{service.Id}' PreserveExistingStartType requires StartPropertyName.");
            return;
        }

        if (service.ScriptInstall is not null)
            throw new InvalidOperationException(
                $"Service component '{service.Id}' cannot set StartPropertyName when ScriptInstall owns service registration.");
        RequirePublicMsiProperty(service.StartPropertyName!.Trim(), $"service component '{service.Id}' StartPropertyName");
        if (!PowerForgeWixInstallerServiceConfigurationEmitter.StartTypes.Contains(service.Start?.Trim().ToLowerInvariant() ?? string.Empty))
            throw new InvalidOperationException(
                $"Service component '{service.Id}' Start must be auto, demand or disabled when StartPropertyName is set.");
        if (service.ServiceName.IndexOf('"') >= 0)
            throw new InvalidOperationException($"Service component '{service.Id}' ServiceName cannot contain quotes when StartPropertyName is set.");
        // A start type and an account resolve to different values, so they cannot share one property.
        var start = service.StartPropertyName!.Trim();
        if (definition.Components.OfType<PowerForgeInstallerServiceComponent>().Any(other =>
                string.Equals(other.AccountPropertyName?.Trim(), start, StringComparison.Ordinal) ||
                string.Equals(other.PasswordPropertyName?.Trim(), start, StringComparison.Ordinal)))
        {
            throw new InvalidOperationException(
                $"Service component '{service.Id}' StartPropertyName '{start}' is also used as a service account or password property.");
        }

        RequirePrecedenceInput(definition, service, service.StartPropertyName!, "StartPropertyName", "Start");
    }

    private static void ValidateServiceAccountPreservation(PowerForgeInstallerDefinition definition, PowerForgeInstallerServiceComponent service)
    {
        if (!service.PreserveExistingAccount)
            return;

        if (string.IsNullOrWhiteSpace(service.AccountPropertyName))
            throw new InvalidOperationException($"Service component '{service.Id}' PreserveExistingAccount requires AccountPropertyName.");
        RequirePrecedenceInput(definition, service, service.AccountPropertyName!, "AccountPropertyName", "Account");
    }

    private static void RequirePrecedenceInput(
        PowerForgeInstallerDefinition definition,
        PowerForgeInstallerServiceComponent service,
        string propertyName,
        string propertyLabel,
        string defaultLabel)
    {
        // The command-line value must stay distinguishable from the default, so the default comes from the service.
        var input = definition.Inputs.FirstOrDefault(item => string.Equals(item.PropertyName?.Trim(), propertyName.Trim(), StringComparison.Ordinal));
        if (input is null)
            return;
        if (!input.Secure)
            throw new InvalidOperationException(
                $"Input '{input.Id}' must be Secure because service component '{service.Id}' reads it through {propertyLabel}.");
        if (!string.IsNullOrWhiteSpace(input.DefaultValue) || input.RegistrySearch is not null || input.Remember)
            throw new InvalidOperationException(
                $"Input '{input.Id}' cannot set DefaultValue, RegistrySearch or Remember because service component '{service.Id}' resolves {propertyLabel}. Set the service {defaultLabel} instead.");
    }

    private static void ValidateFirewallExceptions(PowerForgeInstallerServiceComponent service)
    {
        foreach (var rule in service.FirewallExceptions)
        {
            Require(rule?.Id, $"service component '{service.Id}' firewall exception Id");
            RequireWixIdentifier(rule!.Id.Trim(), $"service component '{service.Id}' firewall exception '{rule.Id}' Id");
            Require(rule.Name, $"firewall exception '{rule.Id}' Name");
            Require(rule.Port, $"firewall exception '{rule.Id}' Port");
            var port = rule.Port.Trim();
            if (!(int.TryParse(port, NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number is >= 1 and <= 65535) &&
                !FirewallPortPropertyPattern.IsMatch(port))
            {
                throw new InvalidOperationException(
                    $"Firewall exception '{rule.Id}' Port must be a number from 1 to 65535 or a single public property reference such as [HTTP_PORT].");
            }

            if (!Enum.IsDefined(typeof(PowerForgeInstallerFirewallProtocol), rule.Protocol) ||
                !Enum.IsDefined(typeof(PowerForgeInstallerFirewallProfile), rule.Profile) ||
                !Enum.IsDefined(typeof(PowerForgeInstallerFirewallScope), rule.Scope))
            {
                throw new InvalidOperationException($"Firewall exception '{rule.Id}' has an invalid Protocol, Profile or Scope.");
            }

            if (rule.RemoteAddresses.Count > 0)
            {
                if (rule.RemoteAddresses.Any(string.IsNullOrWhiteSpace))
                    throw new InvalidOperationException($"Firewall exception '{rule.Id}' RemoteAddresses cannot contain empty values.");
                if (rule.Scope != PowerForgeInstallerFirewallScope.Any)
                    throw new InvalidOperationException($"Firewall exception '{rule.Id}' cannot combine Scope with RemoteAddresses.");
                if (rule.Profile is PowerForgeInstallerFirewallProfile.Public or PowerForgeInstallerFirewallProfile.All &&
                    rule.RemoteAddresses.Any(address => UnrestrictedRemoteAddresses.Contains(address.Trim())))
                {
                    throw new InvalidOperationException(
                        $"Firewall exception '{rule.Id}' would accept any address on public networks. List specific RemoteAddresses or use the Domain or Private profile.");
                }
            }
            else if (rule.Scope == PowerForgeInstallerFirewallScope.Any &&
                     rule.Profile is PowerForgeInstallerFirewallProfile.Public or PowerForgeInstallerFirewallProfile.All)
            {
                throw new InvalidOperationException(
                    $"Firewall exception '{rule.Id}' would accept any address on public networks. Use the Domain or Private profile, Scope LocalSubnet, or RemoteAddresses.");
            }
        }
    }

    private static void ValidateFolderPermissions(
        PowerForgeInstallerDefinition definition,
        PowerForgeInstallerFolderComponent folder,
        IReadOnlyCollection<string> programDataDirectories)
    {
        if (folder.Permissions.Count == 0)
            return;

        if (!programDataDirectories.Contains(folder.DirectoryRefId?.Trim() ?? string.Empty))
        {
            throw new InvalidOperationException(
                $"Folder component '{folder.Id}' can grant permissions only on directories below CommonAppDataFolder, so a service account cannot change installed program files.");
        }

        foreach (var permission in folder.Permissions)
        {
            Require(permission?.ServiceId, $"folder component '{folder.Id}' permission ServiceId");
            var service = PowerForgeWixInstallerServiceConfigurationEmitter.FindService(definition, permission!.ServiceId)
                ?? throw new InvalidOperationException(
                    $"Folder component '{folder.Id}' permission references unknown service component '{permission.ServiceId}'.");
            if (!Enum.IsDefined(typeof(PowerForgeInstallerFolderAccess), permission.Access))
                throw new InvalidOperationException($"Folder component '{folder.Id}' permission has an invalid Access value.");
            if (service.ScriptInstall is not null)
                throw new InvalidOperationException(
                    $"Folder component '{folder.Id}' cannot grant access to service '{service.Id}' because ScriptInstall owns its account.");
            if (string.IsNullOrWhiteSpace(service.AccountPropertyName) &&
                PowerForgeWixInstallerServiceConfigurationEmitter.IsLocalSystemAccount(service.Account))
            {
                throw new InvalidOperationException(
                    $"Folder component '{folder.Id}' grants access to service '{service.Id}', which runs as LocalSystem and already has full control.");
            }
        }

        EnsureUnique(folder.Permissions.Select(permission => permission.ServiceId), $"folder component '{folder.Id}' permission service");
    }

    private static HashSet<string> ResolveProgramDataDirectoryIds(PowerForgeInstallerDefinition definition)
    {
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool added;
        do
        {
            added = false;
            foreach (var tree in definition.Directories)
            {
                var rooted = string.Equals(tree.StandardDirectoryId?.Trim(), "CommonAppDataFolder", StringComparison.Ordinal) ||
                             (!string.IsNullOrWhiteSpace(tree.DirectoryRefId) && ids.Contains(tree.DirectoryRefId!.Trim()));
                if (!rooted)
                    continue;
                foreach (var segment in tree.Segments)
                    added |= !string.IsNullOrWhiteSpace(segment.Id) && ids.Add(segment.Id.Trim());
            }
        }
        while (added);

        return ids;
    }

    private static void ValidateUrlShortcut(PowerForgeInstallerUrlShortcutComponent shortcut)
    {
        Require(shortcut.ShortcutId, $"URL shortcut component '{shortcut.Id}' ShortcutId");
        RequireWixIdentifier(shortcut.ShortcutId, $"URL shortcut component '{shortcut.Id}' ShortcutId");
        Require(shortcut.Name, $"URL shortcut component '{shortcut.Id}' Name");
        if (shortcut.Name.IndexOfAny(new[] { '\\', '/', ':', '*', '?', '"', '<', '>', '|' }) >= 0)
            throw new InvalidOperationException($"URL shortcut component '{shortcut.Id}' Name cannot contain path or wildcard characters.");
        Require(shortcut.Url, $"URL shortcut component '{shortcut.Id}' Url");
        var url = shortcut.Url.Trim();
        if (!url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
            !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"URL shortcut component '{shortcut.Id}' Url must start with http:// or https://.");
        }

        Require(shortcut.RegistryKey, $"URL shortcut component '{shortcut.Id}' RegistryKey");
        Require(shortcut.RegistryValueName, $"URL shortcut component '{shortcut.Id}' RegistryValueName");
    }

    private static void ValidateEnvironmentVariable(
        PowerForgeInstallerDefinition definition,
        PowerForgeInstallerEnvironmentVariableComponent variable)
    {
        if (definition.Product.Scope != PowerForgeInstallerScope.PerMachine)
            throw new InvalidOperationException($"Environment variable component '{variable.Id}' requires a per-machine installer.");
        Require(variable.Name, $"environment variable component '{variable.Id}' Name");
        var name = variable.Name.Trim();
        if (name.IndexOfAny(new[] { '=', '"' }) >= 0 || name.Any(char.IsWhiteSpace) || "+-!*".IndexOf(name[0]) >= 0)
            throw new InvalidOperationException(
                $"Environment variable component '{variable.Id}' Name cannot contain '=', quotes or spaces, or start with +, -, ! or *.");
        if (ProtectedEnvironmentVariables.Contains(name))
            throw new InvalidOperationException($"Environment variable component '{variable.Id}' cannot replace the system variable '{name}'.");
        Require(variable.RegistryKey, $"environment variable component '{variable.Id}' RegistryKey");

        var hasValue = !string.IsNullOrWhiteSpace(variable.Value);
        var hasProperty = !string.IsNullOrWhiteSpace(variable.ValueProperty);
        if (hasValue == hasProperty)
            throw new InvalidOperationException($"Environment variable component '{variable.Id}' requires exactly one of Value or ValueProperty.");
        if (!hasProperty)
            return;

        var property = variable.ValueProperty!.Trim();
        var input = definition.Inputs.FirstOrDefault(item => string.Equals(item.PropertyName?.Trim(), property, StringComparison.Ordinal))
            ?? throw new InvalidOperationException(
                $"Environment variable component '{variable.Id}' ValueProperty '{property}' must name a declared input.");
        if (!input.Secure)
            throw new InvalidOperationException(
                $"Input '{input.Id}' must be Secure so environment variable component '{variable.Id}' receives the value entered in the installer.");
        if (!input.Hidden && input.Kind is PowerForgeInstallerInputKind.Password or PowerForgeInstallerInputKind.LicenseKey)
            throw new InvalidOperationException(
                $"Input '{input.Id}' must be Hidden so environment variable component '{variable.Id}' keeps the secret out of the installer log.");
        // Remember would copy the value into the product's registry key in plain text; the variable itself already persists.
        if (input.Remember)
            throw new InvalidOperationException(
                $"Input '{input.Id}' cannot set Remember because environment variable component '{variable.Id}' already keeps its value across upgrades.");
        if (variable.PreserveExistingValue && (!string.IsNullOrWhiteSpace(input.DefaultValue) || input.RegistrySearch is not null))
            throw new InvalidOperationException(
                $"Input '{input.Id}' cannot set DefaultValue or RegistrySearch while environment variable component '{variable.Id}' preserves the existing value.");
    }
}
