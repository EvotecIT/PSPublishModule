namespace PowerForge;

public sealed partial class PowerForgeInstallerDefinition
{
    /// <summary>
    /// Records the chosen install folder and reuses it for upgrades and repairs. An <c>INSTALLFOLDER</c> value given on the
    /// command line still wins, so an upgrade can move the application. Ignored when an install-folder input declares its
    /// own <see cref="PowerForgeInstallerInput.RegistrySearch"/>.
    /// </summary>
    public bool RememberInstallFolder { get; set; } = true;

    /// <summary>
    /// Registry key below HKLM (per-machine) or HKCU (per-user) that holds remembered values.
    /// Defaults to <c>Software\{Manufacturer}\{Product name}</c>.
    /// </summary>
    public string? SettingsRegistryKey { get; set; }
}

public sealed partial class PowerForgeInstallerInput
{
    /// <summary>
    /// Records the value under <see cref="PowerForgeInstallerDefinition.SettingsRegistryKey"/> and reuses it on later upgrades.
    /// A value given on the command line wins, then the remembered value, then <see cref="DefaultValue"/>.
    /// Not available for passwords, license keys, hidden inputs or checkboxes.
    /// </summary>
    public bool Remember { get; set; }
}
