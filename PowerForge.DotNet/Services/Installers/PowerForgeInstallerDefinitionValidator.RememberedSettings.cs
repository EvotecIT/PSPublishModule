using System;
using System.Collections.Generic;
using System.Linq;

namespace PowerForge;

internal static partial class PowerForgeInstallerDefinitionValidator
{
    private static readonly string[] RememberedSettingsPrefixes =
    {
        "PowerForgeRemember_",
        "PowerForgeDefault_",
        "PowerForgeSearch_"
    };

    private const int MaxWixIdentifierLength = 72;

    private static void ValidateRememberedSettings(PowerForgeInstallerDefinition definition)
    {
        var installFolderInput = PowerForgeWixInstallerRememberedSettingsEmitter.FindInstallFolderInput(definition);
        if (!string.IsNullOrWhiteSpace(definition.UpgradeSummary) &&
            !PowerForgeWixInstallerRememberedSettingsEmitter.ResolvesExistingInstallFolder(definition))
        {
            throw new InvalidOperationException(
                "UpgradeSummary skips the folder page during upgrades, so the installer must remember the install folder. " +
                "Enable RememberInstallFolder.");
        }

        if (definition.SettingsRegistryKey is { } settingsKey &&
            (string.IsNullOrWhiteSpace(settingsKey) || settingsKey.Trim().StartsWith(@"\", StringComparison.Ordinal)))
        {
            throw new InvalidOperationException(
                @"SettingsRegistryKey must be a relative key such as Software\Evotec\Product, or omitted.");
        }

        // A mixed-case directory ID is a private property: the folder picked in the dialogs would not reach the elevated
        // execute sequence, which would then install into the remembered or default folder instead.
        if (PowerForgeWixInstallerRememberedSettingsEmitter.RemembersInstallFolderAutomatically(definition) &&
            !PublicMsiPropertyPattern.IsMatch(definition.InstallDirectoryId.Trim()))
        {
            throw new InvalidOperationException(
                $"RememberInstallFolder needs an uppercase InstallDirectoryId such as INSTALLFOLDER; '{definition.InstallDirectoryId}' is a private property. " +
                "Rename it or set RememberInstallFolder to false.");
        }

        foreach (var input in definition.Inputs.Where(input => input.Remember))
        {
            if (installFolderInput is not null && ReferenceEquals(input, installFolderInput))
            {
                throw new InvalidOperationException(
                    $"Input '{input.Id}' sets Remember on the install folder. Use RememberInstallFolder instead.");
            }

            if (input.RegistrySearch is not null)
            {
                throw new InvalidOperationException(
                    $"Input '{input.Id}' sets both Remember and RegistrySearch. Remember writes and reads the value itself; remove RegistrySearch.");
            }

            // Secrets must not land in the registry, and an unchecked checkbox is an empty value that cannot be told
            // apart from "nothing remembered", so the default would silently return.
            if (input.Hidden ||
                input.Kind is PowerForgeInstallerInputKind.Password
                    or PowerForgeInstallerInputKind.LicenseKey
                    or PowerForgeInstallerInputKind.Checkbox)
            {
                throw new InvalidOperationException(
                    $"Input '{input.Id}' cannot use Remember: passwords, license keys, hidden inputs and checkboxes are not stored.");
            }

            // Windows Installer needs a fixed starting value for a radio group, which would hide the remembered one.
            if (input.Kind == PowerForgeInstallerInputKind.RadioGroup)
            {
                throw new InvalidOperationException(
                    $"Input '{input.Id}' cannot use Remember because it is a radio group. Use Kind ComboBox to offer the same choices.");
            }

            // A cleared optional value is saved as empty, which reads back the same as "nothing remembered", so the
            // default would return on the next upgrade.
            if (!input.Required && !string.IsNullOrWhiteSpace(input.DefaultValue))
            {
                throw new InvalidOperationException(
                    $"Input '{input.Id}' uses Remember with a DefaultValue but is optional, so clearing it would bring the default back on the next upgrade. " +
                    "Set Required or remove the default.");
            }

            // Windows Installer reads a registry value starting with '#' as a number, so it would not round-trip.
            if (input.DefaultValue?.TrimStart().StartsWith("#", StringComparison.Ordinal) == true)
            {
                throw new InvalidOperationException(
                    $"Input '{input.Id}' cannot use Remember with a DefaultValue starting with '#': Windows Installer stores it as a number.");
            }
        }

        if (PowerForgeWixInstallerRememberedSettingsEmitter.RemembersInstallFolderAutomatically(definition) &&
            !string.IsNullOrWhiteSpace(installFolderInput?.DefaultValue))
        {
            throw new InvalidOperationException(
                $"Input '{installFolderInput!.Id}' gives the install folder a DefaultValue, which would always replace the remembered folder. " +
                "Remove the default or set RememberInstallFolder to false.");
        }

        var settings = PowerForgeWixInstallerRememberedSettingsEmitter.Resolve(definition);
        if (settings.Count == 0)
            return;

        var root = PowerForgeWixInstallerRememberedSettingsEmitter.ResolveRegistryRoot(definition);
        var key = PowerForgeWixInstallerRememberedSettingsEmitter.ResolveRegistryKey(definition);
        foreach (var registryValue in definition.Components.OfType<PowerForgeInstallerRegistryValueComponent>())
        {
            var duplicate = settings.FirstOrDefault(setting =>
                string.Equals(registryValue.Root?.Trim(), root, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(registryValue.Key?.Trim(), key, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(registryValue.Name?.Trim(), setting.ValueName, StringComparison.OrdinalIgnoreCase));
            if (duplicate is not null)
            {
                throw new InvalidOperationException(
                    $"Registry value component '{registryValue.Id}' writes {root}\\{key}\\{duplicate.ValueName}, which the installer already remembers. Remove the component.");
            }
        }

        var authoredIds = definition.Components.Select(component => component.Id)
            .Concat(definition.ExecutableActions.Select(action => action.Id))
            .Concat(definition.Inputs.Select(input => input.RegistrySearch?.Id));
        foreach (var id in authoredIds)
        {
            if (id is not null && RememberedSettingsPrefixes.Any(prefix => id.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException($"IDs starting with '{id.Split('_')[0]}_' are reserved for remembered installer settings: '{id}'.");
        }

        // A search result written into a directory or input property would replace that value on every upgrade.
        var authoredProperties = definition.Inputs.Select(input => input.PropertyName)
            .Append(definition.InstallDirectoryId)
            .Concat(definition.Directories.SelectMany(tree => tree.Segments).Select(segment => segment.Id))
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Select(name => name.Trim())
            .ToList();
        // WiX identifiers are limited to 72 characters, and the generated ones add a prefix to the property name.
        var longestPrefix = RememberedSettingsPrefixes.Max(prefix => prefix.Length);
        foreach (var setting in settings.Where(setting => setting.PropertyName.Length + longestPrefix > MaxWixIdentifierLength))
        {
            throw new InvalidOperationException(
                $"Remembered setting '{setting.PropertyName}' is too long: keep remembered property names to {MaxWixIdentifierLength - longestPrefix} characters.");
        }

        var savedNames = new HashSet<string>(StringComparer.Ordinal);
        // Registry value names are case-insensitive, and WiX derives the same component GUID for both, so InstallFolder
        // and an input named INSTALLFOLDER would collide.
        var valueNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var setting in settings)
        {
            if (authoredProperties.Contains(setting.SavedPropertyName, StringComparer.Ordinal))
            {
                throw new InvalidOperationException(
                    $"Property or directory '{setting.SavedPropertyName}' is reserved for the remembered value of '{setting.PropertyName}'.");
            }

            if (!savedNames.Add(setting.SavedPropertyName))
            {
                throw new InvalidOperationException(
                    $"Remembered settings '{setting.PropertyName}' and another setting both store their value in '{setting.SavedPropertyName}'. Rename one of them.");
            }

            if (!valueNames.Add(setting.ValueName))
            {
                throw new InvalidOperationException(
                    $"Remembered setting '{setting.PropertyName}' writes the registry value '{setting.ValueName}', which another remembered setting already writes. Rename one of them.");
            }
        }
    }
}
