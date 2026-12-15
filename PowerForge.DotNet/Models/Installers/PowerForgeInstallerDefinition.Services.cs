using System;
using System.Collections.Generic;

namespace PowerForge;

public sealed partial class PowerForgeInstallerServiceComponent
{
    /// <summary>
    /// Restart-on-failure policy applied when the service is installed. Not available when
    /// <see cref="ScriptInstall"/> owns service registration.
    /// </summary>
    public PowerForgeInstallerServiceRecovery? Recovery { get; set; }

    /// <summary>
    /// Services or load-order groups that must start before this service.
    /// </summary>
    public List<PowerForgeInstallerServiceDependency> Dependencies { get; set; } = new();

    /// <summary>
    /// Optional public MSI property holding the start type: <c>auto</c>, <c>demand</c> or <c>disabled</c>.
    /// A value given on the command line wins, then the existing service's start type when
    /// <see cref="PreserveExistingStartType"/> is set, then <see cref="Start"/>.
    /// </summary>
    public string? StartPropertyName { get; set; }

    /// <summary>
    /// Reuses the account of an already registered service with the same name when
    /// <see cref="AccountPropertyName"/> is not given on the command line, so a major upgrade keeps the account an
    /// operator chose. <see cref="Account"/> is used when no service exists. Requires <see cref="AccountPropertyName"/>.
    /// </summary>
    public bool PreserveExistingAccount { get; set; }

    /// <summary>
    /// Reuses the start type of an already registered service with the same name when
    /// <see cref="StartPropertyName"/> is not given on the command line. Requires <see cref="StartPropertyName"/>.
    /// </summary>
    public bool PreserveExistingStartType { get; set; }

    /// <summary>
    /// Windows Firewall rules that allow inbound traffic to the service executable.
    /// </summary>
    public List<PowerForgeInstallerFirewallException> FirewallExceptions { get; set; } = new();
}

/// <summary>
/// Service recovery policy, matching the shape of <see cref="DotNetPublishServiceRecoveryOptions"/>.
/// </summary>
public sealed class PowerForgeInstallerServiceRecovery
{
    /// <summary>
    /// Seconds without a failure after which the failure count resets.
    /// </summary>
    public int ResetPeriodSeconds { get; set; } = 86400;

    /// <summary>
    /// Delay in seconds before each restart when <see cref="RestartDelaySequenceSeconds"/> is empty.
    /// </summary>
    public int RestartDelaySeconds { get; set; } = 60;

    /// <summary>
    /// Ordered restart delays in seconds, one per failure. When empty, <see cref="RestartDelaySeconds"/> is used for
    /// three restarts. Windows repeats the last action for later failures.
    /// </summary>
    public int[] RestartDelaySequenceSeconds { get; set; } = Array.Empty<int>();

    /// <summary>
    /// Also restarts the service when it stops with a non-zero exit code instead of crashing.
    /// </summary>
    public bool ApplyToNonCrashFailures { get; set; } = true;
}

/// <summary>
/// Service or load-order group the service depends on.
/// </summary>
public sealed class PowerForgeInstallerServiceDependency
{
    /// <summary>
    /// Service name or load-order group name.
    /// </summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>
    /// Whether <see cref="Name"/> is a load-order group rather than a service.
    /// </summary>
    public bool Group { get; set; }
}

/// <summary>
/// Inbound Windows Firewall rule for a service executable.
/// </summary>
public sealed class PowerForgeInstallerFirewallException
{
    /// <summary>
    /// WiX firewall exception id.
    /// </summary>
    public string Id { get; set; } = string.Empty;

    /// <summary>
    /// Rule name shown in Windows Firewall.
    /// </summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>
    /// Optional rule description.
    /// </summary>
    public string? Description { get; set; }

    /// <summary>
    /// Port number from 1 to 65535, or a single public MSI property reference such as <c>[HTTP_PORT]</c>.
    /// </summary>
    public string Port { get; set; } = string.Empty;

    /// <summary>
    /// Network protocol.
    /// </summary>
    public PowerForgeInstallerFirewallProtocol Protocol { get; set; } = PowerForgeInstallerFirewallProtocol.Tcp;

    /// <summary>
    /// Network profile the rule applies to.
    /// </summary>
    public PowerForgeInstallerFirewallProfile Profile { get; set; } = PowerForgeInstallerFirewallProfile.Domain;

    /// <summary>
    /// Remote addresses allowed by the rule. Ignored when <see cref="RemoteAddresses"/> is set.
    /// </summary>
    public PowerForgeInstallerFirewallScope Scope { get; set; } = PowerForgeInstallerFirewallScope.Any;

    /// <summary>
    /// Remote addresses or ranges allowed to connect, for example <c>10.0.0.0/8</c>. Cannot be combined with a
    /// non-default <see cref="Scope"/>.
    /// </summary>
    public List<string> RemoteAddresses { get; set; } = new();

    /// <summary>
    /// Continue the installation when the rule cannot be created, for example when the firewall service is off.
    /// </summary>
    public bool IgnoreFailure { get; set; }
}

/// <summary>Firewall protocol.</summary>
public enum PowerForgeInstallerFirewallProtocol
{
    /// <summary>TCP.</summary>
    Tcp,
    /// <summary>UDP.</summary>
    Udp
}

/// <summary>Firewall network profile.</summary>
public enum PowerForgeInstallerFirewallProfile
{
    /// <summary>Domain networks.</summary>
    Domain,
    /// <summary>Private networks.</summary>
    Private,
    /// <summary>Public networks.</summary>
    Public,
    /// <summary>All networks.</summary>
    All
}

/// <summary>Remote addresses allowed by a firewall rule.</summary>
public enum PowerForgeInstallerFirewallScope
{
    /// <summary>Any remote address.</summary>
    Any,
    /// <summary>Addresses on the local subnet only.</summary>
    LocalSubnet
}

public sealed partial class PowerForgeInstallerFolderComponent
{
    /// <summary>
    /// Access granted on the folder to service accounts. Only folders below <c>CommonAppDataFolder</c> are allowed,
    /// so a service account can never change installed program files.
    /// </summary>
    public List<PowerForgeInstallerFolderPermission> Permissions { get; set; } = new();
}

/// <summary>
/// Access to a data folder for the account a service runs as.
/// </summary>
public sealed class PowerForgeInstallerFolderPermission
{
    /// <summary>
    /// Component id of the service whose account receives access.
    /// </summary>
    public string ServiceId { get; set; } = string.Empty;

    /// <summary>
    /// Access level, inherited by files and subfolders.
    /// </summary>
    public PowerForgeInstallerFolderAccess Access { get; set; } = PowerForgeInstallerFolderAccess.Modify;
}

/// <summary>Folder access levels.</summary>
public enum PowerForgeInstallerFolderAccess
{
    /// <summary>Read, write, execute and delete.</summary>
    Modify,
    /// <summary>Read and execute.</summary>
    ReadExecute
}

/// <summary>
/// Internet shortcut (<c>.url</c> file) that opens an address in the default browser, for example a local admin console.
/// </summary>
public sealed class PowerForgeInstallerUrlShortcutComponent : PowerForgeInstallerComponent
{
    /// <summary>
    /// WiX shortcut id.
    /// </summary>
    public string ShortcutId { get; set; } = string.Empty;

    /// <summary>
    /// Shortcut display name, without the <c>.url</c> extension.
    /// </summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>
    /// HTTP or HTTPS address. MSI property references such as <c>[HTTP_PORT]</c> are resolved.
    /// </summary>
    public string Url { get; set; } = string.Empty;

    /// <summary>
    /// Whether square brackets in <see cref="Url"/> are literal characters, for example an IPv6 host, rather than
    /// MSI property references.
    /// </summary>
    public bool EscapeLiteralBrackets { get; set; }

    /// <summary>
    /// Optional icon file, for example <c>[#AppExe]</c>.
    /// </summary>
    public string? IconFile { get; set; }

    /// <summary>
    /// Registry key below HKCU used as the component key path, as Windows Installer requires for shortcut folders.
    /// </summary>
    public string RegistryKey { get; set; } = @"Software\Evotec\PowerForge";

    /// <summary>
    /// Registry value name used as the component key path.
    /// </summary>
    public string RegistryValueName { get; set; } = "installed";
}

/// <summary>
/// Machine environment variable set while the product is installed and removed on uninstall.
/// </summary>
public sealed class PowerForgeInstallerEnvironmentVariableComponent : PowerForgeInstallerComponent
{
    /// <summary>
    /// Variable name.
    /// </summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>
    /// Literal value. Supports MSI formatted values such as <c>[INSTALLFOLDER]</c>.
    /// </summary>
    public string? Value { get; set; }

    /// <summary>
    /// Declared input whose value is written. Password and license-key inputs must be hidden so the value stays out
    /// of the installer log.
    /// </summary>
    public string? ValueProperty { get; set; }

    /// <summary>
    /// Keeps the variable's current machine value when <see cref="ValueProperty"/> is empty, so an upgrade does not
    /// clear a configured secret. When false, an empty <see cref="ValueProperty"/> removes the variable.
    /// </summary>
    public bool PreserveExistingValue { get; set; } = true;

    /// <summary>
    /// Registry key used as the component key path below HKLM.
    /// </summary>
    public string RegistryKey { get; set; } = @"Software\Evotec\PowerForge";
}
