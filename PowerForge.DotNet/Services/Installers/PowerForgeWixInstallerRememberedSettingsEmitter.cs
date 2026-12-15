using System;
using System.Collections.Generic;
using System.Linq;
using System.Xml.Linq;

namespace PowerForge;

/// <summary>
/// Emits the registry round trip that keeps install folders and selected inputs across upgrades.
/// </summary>
/// <remarks>
/// The registry search writes to a separate <c>*_SAVED</c> property, so AppSearch never replaces a value given on the
/// command line. The saved value is copied only when the property is still empty, and an input default applies last.
/// </remarks>
internal static class PowerForgeWixInstallerRememberedSettingsEmitter
{
    internal const string InstallFolderValueName = "InstallFolder";
    private static readonly XNamespace WixNamespace = "http://wixtoolset.org/schemas/v4/wxs";

    internal sealed class RememberedSetting
    {
        internal RememberedSetting(string propertyName, string valueName, string? defaultValue, bool isInstallFolder = false)
        {
            PropertyName = propertyName;
            ValueName = valueName;
            DefaultValue = defaultValue;
            IsInstallFolder = isInstallFolder;
        }

        /// <summary>True for the install folder, which is restored in both sequences.</summary>
        internal bool IsInstallFolder { get; }

        internal string PropertyName { get; }

        internal string ValueName { get; }

        internal string? DefaultValue { get; }

        /// <summary>
        /// Public, secure property that receives the registry search result. Uppercase so Windows Installer accepts it
        /// as a search and secure property, even when the setting itself is a mixed-case directory ID.
        /// </summary>
        internal string SavedPropertyName => PropertyName.ToUpperInvariant() + "_SAVED";
    }

    internal static IReadOnlyList<RememberedSetting> Resolve(PowerForgeInstallerDefinition definition)
    {
        var settings = new List<RememberedSetting>();
        if (RemembersInstallFolderAutomatically(definition))
            settings.Add(new RememberedSetting(definition.InstallDirectoryId, InstallFolderValueName, defaultValue: null, isInstallFolder: true));

        foreach (var input in definition.Inputs.Where(input => input.Remember))
        {
            var defaultValue = string.IsNullOrWhiteSpace(input.DefaultValue) ? null : input.DefaultValue;
            settings.Add(new RememberedSetting(input.PropertyName, input.PropertyName, defaultValue));
        }

        return settings;
    }

    /// <summary>True when the install folder is remembered by this emitter rather than by an authored registry search.</summary>
    internal static bool RemembersInstallFolderAutomatically(PowerForgeInstallerDefinition definition)
        => definition.RememberInstallFolder && FindInstallFolderInput(definition)?.RegistrySearch is null;

    /// <summary>True when an upgrade can find the existing install folder without asking.</summary>
    internal static bool ResolvesExistingInstallFolder(PowerForgeInstallerDefinition definition)
        => definition.RememberInstallFolder || FindInstallFolderInput(definition)?.RegistrySearch is not null;

    internal static PowerForgeInstallerInput? FindInstallFolderInput(PowerForgeInstallerDefinition definition)
        => definition.Inputs.FirstOrDefault(input =>
            string.Equals(input.PropertyName, definition.InstallDirectoryId, StringComparison.Ordinal));

    internal static string ResolveRegistryRoot(PowerForgeInstallerDefinition definition)
        => definition.Product.Scope == PowerForgeInstallerScope.PerUser ? "HKCU" : "HKLM";

    internal static string ResolveRegistryKey(PowerForgeInstallerDefinition definition)
        => string.IsNullOrWhiteSpace(definition.SettingsRegistryKey)
            ? @"Software\" + definition.Product.Manufacturer.Trim() + @"\" + definition.Product.Name.Trim()
            : definition.SettingsRegistryKey!.Trim();

    internal static string BuildComponentId(RememberedSetting setting)
        => "PowerForgeRemember_" + setting.PropertyName;

    /// <summary>Saved-value properties and the actions that apply them, for the package element.</summary>
    internal static IEnumerable<XElement> EmitPackageElements(PowerForgeInstallerDefinition definition)
    {
        var root = ResolveRegistryRoot(definition);
        var key = ResolveRegistryKey(definition);
        foreach (var setting in Resolve(definition))
        {
            yield return new XElement(
                WixNamespace + "Property",
                new XAttribute("Id", setting.SavedPropertyName),
                new XAttribute("Secure", "yes"),
                new XElement(
                    WixNamespace + "RegistrySearch",
                    new XAttribute("Id", "PowerForgeSearch_" + setting.PropertyName),
                    new XAttribute("Root", root),
                    new XAttribute("Key", key),
                    new XAttribute("Name", setting.ValueName),
                    new XAttribute("Type", "raw")));

            var rememberAction = "PowerForgeRemember_" + setting.PropertyName;
            yield return new XElement(
                WixNamespace + "SetProperty",
                new XAttribute("Action", rememberAction),
                new XAttribute("Id", setting.PropertyName),
                new XAttribute("Value", "[" + setting.SavedPropertyName + "]"),
                new XAttribute("After", "AppSearch"),
                // Inputs use "first" (the UI sequence, or the execute sequence only for a silent install), so a value
                // the user cleared in the dialogs is not restored afterwards. The install folder runs in both: a
                // mixed-case directory ID is a private property that does not reach the elevated execute sequence,
                // and the folder always has a value, so the execute-side copy never undoes a change made in the UI.
                new XAttribute("Sequence", setting.IsInstallFolder ? "both" : "first"),
                new XAttribute("Condition", setting.SavedPropertyName + " AND NOT " + setting.PropertyName));

            if (setting.DefaultValue is not null)
            {
                yield return new XElement(
                    WixNamespace + "SetProperty",
                    new XAttribute("Action", "PowerForgeDefault_" + setting.PropertyName),
                    new XAttribute("Id", setting.PropertyName),
                    // Property values are literal, but SetProperty values are formatted: escape brackets so the
                    // default means the same thing it would without Remember.
                    new XAttribute("Value", PowerForgeWixInstallerFormatting.EscapeFormattedText(setting.DefaultValue)),
                    new XAttribute("After", rememberAction),
                    new XAttribute("Sequence", "first"),
                    new XAttribute("Condition", "NOT " + setting.PropertyName));
            }
        }
    }

    /// <summary>Registry components that record the values, for the install folder directory.</summary>
    internal static XElement? EmitComponents(PowerForgeInstallerDefinition definition)
    {
        var settings = Resolve(definition);
        if (settings.Count == 0)
            return null;

        var root = ResolveRegistryRoot(definition);
        var key = ResolveRegistryKey(definition);
        var directoryRef = new XElement(WixNamespace + "DirectoryRef", new XAttribute("Id", definition.InstallDirectoryId));
        foreach (var setting in settings)
        {
            // A registry key path gives the component a stable generated GUID, so the newer package takes over the
            // value during a major upgrade instead of the older package removing it.
            directoryRef.Add(new XElement(
                WixNamespace + "Component",
                new XAttribute("Id", BuildComponentId(setting)),
                new XAttribute("Guid", "*"),
                new XElement(
                    WixNamespace + "RegistryValue",
                    new XAttribute("Root", root),
                    new XAttribute("Key", key),
                    new XAttribute("Name", setting.ValueName),
                    new XAttribute("Type", "string"),
                    new XAttribute("Value", "[" + setting.PropertyName + "]"),
                    new XAttribute("KeyPath", "yes"))));
        }

        return new XElement(WixNamespace + "Fragment", directoryRef);
    }

    internal static IEnumerable<XElement> EmitComponentRefs(PowerForgeInstallerDefinition definition)
        => Resolve(definition).Select(setting =>
            new XElement(WixNamespace + "ComponentRef", new XAttribute("Id", BuildComponentId(setting))));
}
