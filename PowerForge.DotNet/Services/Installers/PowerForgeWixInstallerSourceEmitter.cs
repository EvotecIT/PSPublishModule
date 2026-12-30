using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Xml.Linq;

namespace PowerForge;

/// <summary>
/// Emits WiX v4 source from a PowerForge installer definition.
/// </summary>
public sealed class PowerForgeWixInstallerSourceEmitter
{
    private static readonly XNamespace WixNamespace = "http://wixtoolset.org/schemas/v4/wxs";
    private static readonly XNamespace UtilNamespace = "http://wixtoolset.org/schemas/v4/wxs/util";
    private static readonly XNamespace UiNamespace = "http://wixtoolset.org/schemas/v4/wxs/ui";
    private const int MaxRequiredInputLabelsInMessage = 4;

    /// <summary>
    /// Emits a WiX v4 source document.
    /// </summary>
    /// <param name="definition">Installer definition to emit.</param>
    /// <returns>WiX source XML.</returns>
    public string EmitSource(PowerForgeInstallerDefinition definition)
    {
        if (definition is null) throw new ArgumentNullException(nameof(definition));
        PowerForgeInstallerDefinitionValidator.Validate(definition);

        var needsUi = RequiresUiExtension(definition);
        var needsUtil = RequiresUtilExtension(definition);
        var rootAttributes = new List<XAttribute>();
        if (needsUtil)
            rootAttributes.Add(new XAttribute(XNamespace.Xmlns + "util", UtilNamespace.NamespaceName));
        if (needsUi)
            rootAttributes.Add(new XAttribute(XNamespace.Xmlns + "ui", UiNamespace.NamespaceName));
        if (PowerForgeWixInstallerServiceConfigurationEmitter.RequiresFirewallExtension(definition))
            rootAttributes.Add(new XAttribute(XNamespace.Xmlns + "fw", PowerForgeWixInstallerServiceConfigurationEmitter.FirewallNamespace.NamespaceName));

        var package = new XElement(
            WixNamespace + "Package",
            new XAttribute("Name", definition.Product.Name),
            new XAttribute("Manufacturer", definition.Product.Manufacturer),
            new XAttribute("Version", definition.Product.Version),
            new XAttribute("UpgradeCode", definition.Product.UpgradeCode),
            new XAttribute("Scope", PowerForgeWixInstallerFormatting.ToWixScope(definition.Product.Scope)),
            new XAttribute("Compressed", "yes"),
            EmitMajorUpgrade(definition.Product),
            new XElement(WixNamespace + "MediaTemplate", new XAttribute("EmbedCab", "yes")));

        EmitLaunchConditions(package, definition);
        EmitProductIcon(package, definition.Product);
        EmitProperties(package, definition);
        package.Add(PowerForgeWixInstallerRememberedSettingsEmitter.EmitPackageElements(definition));
        package.Add(PowerForgeWixInstallerServiceConfigurationEmitter.EmitPackageElements(definition));
        EmitLicenseAgreement(package, definition);
        EmitExitLaunchAction(package, definition);
        EmitDialogShellExecuteAction(package, definition);
        if (needsUi)
            package.Add(EmitUi(definition));

        package.Add(EmitFeature(definition));
        package.Add(PowerForgeWixInstallerServiceScriptEmitter.EmitScriptInstallActions(definition));
        package.Add(PowerForgeWixInstallerExecutableActionEmitter.EmitActions(definition));

        var root = new XElement(WixNamespace + "Wix", rootAttributes, package);
        root.Add(EmitDirectories(definition));
        root.Add(EmitComponents(definition));
        root.Add(PowerForgeWixInstallerRememberedSettingsEmitter.EmitComponents(definition));
        root.Add(PowerForgeWixInstallerServiceConfigurationEmitter.EmitComponents(definition));

        var document = new XDocument(new XDeclaration("1.0", "utf-8", null), root);
        return document.ToString(SaveOptions.None);
    }

    private static XElement EmitMajorUpgrade(PowerForgeInstallerProduct product)
    {
        var element = new XElement(
            WixNamespace + "MajorUpgrade",
            new XAttribute("DowngradeErrorMessage", product.DowngradeErrorMessage));

        if (product.MajorUpgradeSchedule != PowerForgeInstallerMajorUpgradeSchedule.AfterInstallValidate)
        {
            element.Add(new XAttribute(
                "Schedule",
                PowerForgeWixInstallerFormatting.ToWixMajorUpgradeSchedule(product.MajorUpgradeSchedule)));
        }

        return element;
    }

    /// <summary>
    /// Emits a WiX SDK project file that can compile generated WiX source.
    /// </summary>
    /// <param name="definition">Installer definition used to detect extension references.</param>
    /// <param name="options">Project output options.</param>
    /// <returns>WiX SDK project XML.</returns>
    public string EmitProjectFile(PowerForgeInstallerDefinition definition, PowerForgeWixInstallerProjectOptions options)
    {
        if (definition is null) throw new ArgumentNullException(nameof(definition));
        if (options is null) throw new ArgumentNullException(nameof(options));
        if (string.IsNullOrWhiteSpace(options.SourceFile))
            throw new InvalidOperationException("WiX project options require SourceFile.");

        var sourceFiles = new[] { options.SourceFile }
            .Concat(options.AdditionalSourceFiles)
            .Where(file => !string.IsNullOrWhiteSpace(file))
            .Select(file => file.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(file => string.Equals(file, options.SourceFile, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .ThenBy(file => file, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var needsUi = RequiresUiExtension(definition);

        var project = new XElement(
            "Project",
            new XAttribute("Sdk", "WixToolset.Sdk/" + options.SdkVersion),
            new XElement(
                "PropertyGroup",
                new XElement("OutputType", "Package"),
                new XElement("ManagePackageVersionsCentrally", "false"),
                new XElement("EnableDefaultItems", "false"),
                new XElement("Platform", options.Platform)));

        if (options.DefineConstants.Count > 0)
        {
            project.Add(new XElement(
                "PropertyGroup",
                new XElement(
                    "DefineConstants",
                    string.Join(
                        ";",
                        options.DefineConstants
                            .OrderBy(entry => entry.Key, StringComparer.OrdinalIgnoreCase)
                            .Select(entry => entry.Key + "=" + entry.Value)))));
        }

        var packageReferences = new List<XElement>();
        if (RequiresUtilExtension(definition))
        {
            packageReferences.Add(new XElement(
                "PackageReference",
                new XAttribute("Include", "WixToolset.Util.wixext"),
                new XAttribute("Version", options.SdkVersion)));
        }

        if (needsUi)
        {
            packageReferences.Add(new XElement(
                "PackageReference",
                new XAttribute("Include", "WixToolset.UI.wixext"),
                new XAttribute("Version", options.SdkVersion)));
        }

        if (PowerForgeWixInstallerServiceConfigurationEmitter.RequiresFirewallExtension(definition))
        {
            packageReferences.Add(new XElement(
                "PackageReference",
                new XAttribute("Include", "WixToolset.Firewall.wixext"),
                new XAttribute("Version", options.SdkVersion)));
        }

        if (packageReferences.Count > 0)
            project.Add(new XElement("ItemGroup", packageReferences));

        project.Add(new XElement(
            "ItemGroup",
            sourceFiles.Select(file => new XElement("Compile", new XAttribute("Include", file)))));
        project.Add(new XElement(
            "Target",
            new XAttribute("Name", "PowerForgeRestrictWixCompileItems"),
            new XAttribute("BeforeTargets", "CoreCompile"),
            new XElement(
                "ItemGroup",
                new XElement(
                    "Compile",
                    new XAttribute("Remove", "@(Compile)"),
                    new XAttribute("Condition", "'%(Compile.Extension)' != '.wxs'")))));

        return new XDocument(new XDeclaration("1.0", "utf-8", null), project)
            .ToString(SaveOptions.None);
    }

    private static void EmitProperties(XElement package, PowerForgeInstallerDefinition definition)
    {
        package.Add(new XElement(
            WixNamespace + "Property",
            new XAttribute("Id", "WIXUI_INSTALLDIR"),
            new XAttribute("Value", definition.InstallDirectoryId)));

        // A remembered folder is restored before the dialogs only, so the elevated install must be allowed to receive it.
        var remembersFolder = PowerForgeWixInstallerRememberedSettingsEmitter.RemembersInstallFolderAutomatically(definition);
        var installFolderInput = PowerForgeWixInstallerRememberedSettingsEmitter.FindInstallFolderInput(definition);
        if (remembersFolder && installFolderInput is null)
        {
            package.Add(new XElement(
                WixNamespace + "Property",
                new XAttribute("Id", definition.InstallDirectoryId),
                new XAttribute("Secure", "yes")));
        }

        foreach (var input in definition.Inputs)
        {
            // A remembered input gets its default from a later SetProperty, after the saved value is applied.
            string? defaultValue = input.Remember ? null : NormalizeDefaultValue(input);
            var secure = input.Secure || input.Remember || (remembersFolder && ReferenceEquals(input, installFolderInput));
            if (string.IsNullOrWhiteSpace(defaultValue) &&
                !secure &&
                !input.Hidden &&
                input.RegistrySearch is null)
            {
                continue;
            }

            var property = new XElement(
                WixNamespace + "Property",
                new XAttribute("Id", input.PropertyName));

            if (!string.IsNullOrWhiteSpace(defaultValue))
                property.Add(new XAttribute("Value", defaultValue!));
            if (secure)
                property.Add(new XAttribute("Secure", "yes"));
            if (input.Hidden)
                property.Add(new XAttribute("Hidden", "yes"));
            if (input.RegistrySearch is not null)
            {
                property.Add(new XElement(
                    WixNamespace + "RegistrySearch",
                    new XAttribute("Id", input.RegistrySearch.Id),
                    new XAttribute("Root", input.RegistrySearch.Root),
                    new XAttribute("Key", input.RegistrySearch.Key),
                    new XAttribute("Name", input.RegistrySearch.Name),
                    new XAttribute("Type", input.RegistrySearch.Type)));
            }

            package.Add(property);
        }
    }

    private static string? NormalizeDefaultValue(PowerForgeInstallerInput input)
    {
        if (input.Kind != PowerForgeInstallerInputKind.Checkbox)
            return input.DefaultValue;

        string? defaultValue = input.DefaultValue;
        if (string.IsNullOrWhiteSpace(defaultValue))
            return null;

        string value = defaultValue!.Trim();
        if (string.Equals(value, "1", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(value, "true", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(value, "yes", StringComparison.OrdinalIgnoreCase))
        {
            return "1";
        }

        return null;
    }

    private static void EmitProductIcon(XElement package, PowerForgeInstallerProduct product)
    {
        if (string.IsNullOrWhiteSpace(product.IconPath))
            return;

        // Windows Installer requires the icon id to end with the file extension.
        const string iconId = "ProductIcon.ico";
        package.Add(
            new XElement(
                WixNamespace + "Icon",
                new XAttribute("Id", iconId),
                new XAttribute("SourceFile", product.IconPath!)),
            new XElement(
                WixNamespace + "Property",
                new XAttribute("Id", "ARPPRODUCTICON"),
                new XAttribute("Value", iconId)));
    }

    private static void EmitLaunchConditions(XElement package, PowerForgeInstallerDefinition definition)
    {
        foreach (var condition in definition.LaunchConditions)
        {
            package.Add(new XElement(
                WixNamespace + "Launch",
                new XAttribute("Condition", condition.Condition),
                new XAttribute("Message", condition.Message)));
        }
    }

    private static void EmitLicenseAgreement(XElement package, PowerForgeInstallerDefinition definition)
    {
        if (definition.LicenseAgreement is not { Enabled: true } licenseAgreement)
            return;

        package.Add(new XElement(
            WixNamespace + "WixVariable",
            new XAttribute("Id", licenseAgreement.VariableId),
            new XAttribute("Value", licenseAgreement.Path)));
    }

    private static void EmitExitLaunchAction(XElement package, PowerForgeInstallerDefinition definition)
    {
        if (definition.ExitLaunch is not { Enabled: true } exitLaunch)
            return;

        package.Add(
            new XElement(
                WixNamespace + "Property",
                new XAttribute("Id", "WIXUI_EXITDIALOGOPTIONALCHECKBOXTEXT"),
                new XAttribute("Value", exitLaunch.Text)),
            new XElement(
                WixNamespace + "Property",
                new XAttribute("Id", "WixShellExecTarget"),
                new XAttribute("Value", "about:blank")),
            new XElement(
                WixNamespace + "CustomAction",
                new XAttribute("Id", "PowerForgeLaunchOnExit"),
                new XAttribute("BinaryRef", "Wix4UtilCA_$(sys.BUILDARCHSHORT)"),
                new XAttribute("DllEntry", "WixShellExec"),
                new XAttribute("Impersonate", "yes")));
    }

    private static void EmitDialogShellExecuteAction(XElement package, PowerForgeInstallerDefinition definition)
    {
        if (!HasDialogActions(definition))
            return;

        package.Add(new XElement(
            WixNamespace + "CustomAction",
            new XAttribute("Id", "PowerForgeDialogShellExecute"),
            new XAttribute("BinaryRef", "Wix4UtilCA_$(sys.BUILDARCHSHORT)"),
            new XAttribute("DllEntry", "WixShellExec"),
            new XAttribute("Impersonate", "yes")));
    }

    private static XElement EmitUi(PowerForgeInstallerDefinition definition)
    {
        var ui = new XElement(
            WixNamespace + "UI",
            new XElement(UiNamespace + "WixUI", new XAttribute("Id", "WixUI_InstallDir")));

        var dialogs = definition.Dialogs.ToArray();
        var dialogInputs = dialogs.ToDictionary(
            dialog => dialog.Id,
            dialog => ResolveDialogInputs(dialog, definition.Inputs),
            StringComparer.OrdinalIgnoreCase);
        var requiredDialogIds = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var requiredDialogIndex = 0;
        foreach (var dialog in dialogs)
        {
            var requiredInputs = dialogInputs[dialog.Id]
                .Where(input => input.Required)
                .ToArray();
            if (requiredInputs.Length == 0)
                continue;

            var requiredDialogId = BuildRequiredInputDialogId(requiredDialogIndex++);
            requiredDialogIds[dialog.Id] = requiredDialogId;
            ui.Add(EmitRequiredInputDialog(requiredDialogId, requiredInputs));
        }

        for (var i = 0; i < dialogs.Length; i++)
        {
            var previousDialogId = i == 0 ? "InstallDirDlg" : dialogs[i - 1].Id;
            var nextDialogId = i == dialogs.Length - 1 ? "VerifyReadyDlg" : dialogs[i + 1].Id;
            requiredDialogIds.TryGetValue(dialogs[i].Id, out var requiredDialogId);
            ui.Add(EmitDialog(dialogs[i], dialogInputs[dialogs[i].Id], previousDialogId, nextDialogId, requiredDialogId, definition.ExitLaunch));
        }

        ui.Add(EmitDialogSequence(dialogs));
        if (!string.IsNullOrWhiteSpace(definition.UpgradeSummary))
            AddUpgradeSummary(ui, definition.UpgradeSummary!);
        if (definition.ExitLaunch is { Enabled: true } exitLaunch)
            ui.Add(EmitExitLaunchPublish(exitLaunch));

        return ui;
    }

    private static IEnumerable<XElement> EmitExitLaunchPublish(PowerForgeInstallerExitLaunch exitLaunch)
    {
        return new[]
        {
            new XElement(
                WixNamespace + "Publish",
                new XAttribute("Dialog", "ExitDialog"),
                new XAttribute("Control", "Finish"),
                new XAttribute("Property", "WixShellExecTarget"),
                new XAttribute("Value", FormatShellTarget(exitLaunch.Target, exitLaunch.EscapeLiteralBrackets)),
                new XAttribute("Order", "1"),
                new XAttribute("Condition", exitLaunch.Condition)),
            new XElement(
                WixNamespace + "Publish",
                new XAttribute("Dialog", "ExitDialog"),
                new XAttribute("Control", "Finish"),
                new XAttribute("Event", "DoAction"),
                new XAttribute("Value", "PowerForgeLaunchOnExit"),
                new XAttribute("Order", "2"),
                new XAttribute("Condition", exitLaunch.Condition))
        };
    }

    private static string FormatShellTarget(string target, bool escapeLiteralBrackets)
    {
        if (!escapeLiteralBrackets)
        {
            return target;
        }

        var formatted = new StringBuilder(target.Length);
        for (var index = 0; index < target.Length; index++)
        {
            if (target[index] == '[')
            {
                formatted.Append("[\\[]");
            }
            else if (target[index] == ']')
            {
                formatted.Append("[\\]]");
            }
            else
            {
                formatted.Append(target[index]);
            }
        }

        return formatted.ToString();
    }

    private static string BuildRequiredInputDialogId(int index)
    {
        // Keep the first generated ID stable for existing one-dialog installer output; suffix only additional prompts.
        return index == 0
            ? PowerForgeInstallerDefinitionValidator.RequiredInputDialogIdPrefix
            : PowerForgeInstallerDefinitionValidator.RequiredInputDialogIdPrefix + (index + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    private static XElement EmitRequiredInputDialog(
        string dialogId,
        IReadOnlyList<PowerForgeInstallerInput> requiredInputs)
    {
        return new XElement(
            WixNamespace + "Dialog",
            new XAttribute("Id", dialogId),
            new XAttribute("Width", "300"),
            new XAttribute("Height", "110"),
            new XAttribute("Title", "[ProductName]"),
            new XElement(
                WixNamespace + "Control",
                new XAttribute("Id", "Message"),
                new XAttribute("Type", "Text"),
                new XAttribute("X", "15"),
                new XAttribute("Y", "15"),
                new XAttribute("Width", "270"),
                new XAttribute("Height", "50"),
                new XAttribute("Text", BuildRequiredInputMessage(requiredInputs))),
            new XElement(
                WixNamespace + "Control",
                new XAttribute("Id", "Ok"),
                new XAttribute("Type", "PushButton"),
                new XAttribute("X", "122"),
                new XAttribute("Y", "85"),
                new XAttribute("Width", "56"),
                new XAttribute("Height", "17"),
                new XAttribute("Default", "yes"),
                new XAttribute("Cancel", "yes"),
                new XAttribute("Text", "OK"),
                new XElement(
                    WixNamespace + "Publish",
                    new XAttribute("Event", "EndDialog"),
                    new XAttribute("Value", "Return"),
                    new XAttribute("Condition", "1"))));
    }

    private static string BuildRequiredInputMessage(IReadOnlyList<PowerForgeInstallerInput> requiredInputs)
    {
        if (requiredInputs.Count == 1 &&
            !string.IsNullOrWhiteSpace(requiredInputs[0].RequiredMessage))
        {
            return PowerForgeWixInstallerFormatting.EscapeFormattedText(requiredInputs[0].RequiredMessage!.Trim());
        }

        var labels = requiredInputs
            .Select(input => PowerForgeWixInstallerFormatting.EscapeFormattedText(string.IsNullOrWhiteSpace(input.Label) ? input.Id : input.Label))
            .ToArray();
        var visibleLabels = labels.Take(MaxRequiredInputLabelsInMessage).ToArray();
        var remaining = labels.Length - visibleLabels.Length;
        var labelText = string.Join("; ", visibleLabels);
        if (remaining > 0)
        {
            labelText += $"; and {remaining.ToString(System.Globalization.CultureInfo.InvariantCulture)} more";
        }

        return labels.Length == 1
            ? $"Fill the required field before continuing: {labelText}."
            : $"Fill required fields before continuing: {labelText}.";
    }

    private static void AddUpgradeSummary(XElement ui, string summary)
    {
        const string id = "PowerForgeUpgradeDlg";
        const string condition = "NOT Installed AND WIX_UPGRADE_DETECTED";
        var dialog = EmitDialog(new PowerForgeInstallerDialog
        {
            Id = id,
            Title = "Upgrade [ProductName] to [ProductVersion]",
            Description = PowerForgeWixInstallerFormatting.EscapeFormattedText(summary)
        }, Array.Empty<PowerForgeInstallerInput>(), "LicenseAgreementDlg", "VerifyReadyDlg", null, null);
        dialog.Elements(WixNamespace + "Control").Single(c => (string?)c.Attribute("Id") == "Description")
            .SetAttributeValue("Height", "190");
        ui.Add(dialog);

        // A later matching NewDialog wins over the stock WixUI_InstallDir and custom Back events.
        foreach (var route in new[] { ("LicenseAgreementDlg", "Next"), ("VerifyReadyDlg", "Back") })
        {
            ui.Add(new XElement(WixNamespace + "Publish",
                new XAttribute("Dialog", route.Item1), new XAttribute("Control", route.Item2),
                new XAttribute("Event", "NewDialog"), new XAttribute("Value", id),
                new XAttribute("Order", "10"), new XAttribute("Condition", condition)));
        }
    }

    private static IEnumerable<XElement> EmitDialogSequence(IReadOnlyList<PowerForgeInstallerDialog> dialogs)
    {
        if (dialogs.Count == 0)
            return Array.Empty<XElement>();

        var firstDialogId = dialogs[0].Id;
        var lastDialogId = dialogs[dialogs.Count - 1].Id;
        return new[]
        {
            new XElement(
                WixNamespace + "Publish",
                new XAttribute("Dialog", "InstallDirDlg"),
                new XAttribute("Control", "Next"),
                new XAttribute("Event", "NewDialog"),
                new XAttribute("Value", firstDialogId),
                new XAttribute("Order", "5"),
                new XAttribute("Condition", "WIXUI_DONTVALIDATEPATH OR WIXUI_INSTALLDIR_VALID=\"1\"")),
            new XElement(
                WixNamespace + "Publish",
                new XAttribute("Dialog", "VerifyReadyDlg"),
                new XAttribute("Control", "Back"),
                new XAttribute("Event", "NewDialog"),
                new XAttribute("Value", lastDialogId),
                new XAttribute("Order", "1"),
                new XAttribute("Condition", "NOT Installed"))
        };
    }

    private static XElement EmitDialog(
        PowerForgeInstallerDialog dialog,
        IReadOnlyList<PowerForgeInstallerInput> dialogInputs,
        string previousDialogId,
        string nextDialogId,
        string? requiredDialogId,
        PowerForgeInstallerExitLaunch? exitLaunch)
    {
        var element = new XElement(
            WixNamespace + "Dialog",
            new XAttribute("Id", dialog.Id),
            new XAttribute("Width", "370"),
            new XAttribute("Height", "270"),
            new XAttribute("Title", dialog.Title));

        element.Add(new XElement(
            WixNamespace + "Control",
            new XAttribute("Id", "Title"),
            new XAttribute("Type", "Text"),
            new XAttribute("X", "15"),
            new XAttribute("Y", "6"),
            new XAttribute("Width", "340"),
            new XAttribute("Height", "15"),
            new XAttribute("Transparent", "yes"),
            new XAttribute("NoPrefix", "yes"),
            new XAttribute("Text", dialog.Title)));

        if (!string.IsNullOrWhiteSpace(dialog.Description))
        {
            element.Add(new XElement(
                WixNamespace + "Control",
                new XAttribute("Id", "Description"),
                new XAttribute("Type", "Text"),
                new XAttribute("X", "20"),
                new XAttribute("Y", "24"),
                new XAttribute("Width", "330"),
                new XAttribute("Height", "30"),
                new XAttribute("Text", dialog.Description!)));
        }

        var y = 60;
        foreach (var input in dialogInputs)
        {
            AddInputControls(element, input, y);
            y += input.Kind == PowerForgeInstallerInputKind.RadioGroup
                ? Math.Max(36, input.Choices.Count * 18 + 24)
                : 42;
        }

        var nextPublishes = BuildNextDialogPublishes(dialogInputs, nextDialogId, requiredDialogId);
        AddDialogActionControls(element, dialog.Actions, exitLaunch);

        element.Add(
            new XElement(
                WixNamespace + "Control",
                new XAttribute("Id", "Back"),
                new XAttribute("Type", "PushButton"),
                new XAttribute("X", "180"),
                new XAttribute("Y", "243"),
                new XAttribute("Width", "56"),
                new XAttribute("Height", "17"),
                new XAttribute("Text", "&Back"),
                new XElement(
                    WixNamespace + "Publish",
                    new XAttribute("Event", "NewDialog"),
                    new XAttribute("Value", previousDialogId),
                    new XAttribute("Condition", "1"))),
            new XElement(
                WixNamespace + "Control",
                new XAttribute("Id", "Next"),
                new XAttribute("Type", "PushButton"),
                new XAttribute("X", "236"),
                new XAttribute("Y", "243"),
                new XAttribute("Width", "56"),
                new XAttribute("Height", "17"),
                new XAttribute("Default", "yes"),
                new XAttribute("Text", "&Next"),
                nextPublishes),
            new XElement(
                WixNamespace + "Control",
                new XAttribute("Id", "Cancel"),
                new XAttribute("Type", "PushButton"),
                new XAttribute("X", "304"),
                new XAttribute("Y", "243"),
                new XAttribute("Width", "56"),
                new XAttribute("Height", "17"),
                new XAttribute("Cancel", "yes"),
                new XAttribute("Text", "Cancel"),
                new XElement(
                    WixNamespace + "Publish",
                    new XAttribute("Event", "SpawnDialog"),
                    new XAttribute("Value", "CancelDlg"),
                    new XAttribute("Condition", "1"))));

        return element;
    }

    private static void AddDialogActionControls(
        XElement dialog,
        IReadOnlyList<PowerForgeInstallerDialogAction> actions,
        PowerForgeInstallerExitLaunch? exitLaunch)
    {
        var visibleActions = actions
            .Where(action => action is not null)
            .Take(3)
            .ToArray();
        if (visibleActions.Length == 0)
            return;

        const int startX = 20;
        const int actionY = 218;
        const int actionWidth = 104;
        const int gap = 8;
        for (var i = 0; i < visibleActions.Length; i++)
        {
            var action = visibleActions[i];
            var x = startX + (i * (actionWidth + gap));
            dialog.Add(new XElement(
                WixNamespace + "Control",
                new XAttribute("Id", action.Id),
                new XAttribute("Type", "PushButton"),
                new XAttribute("X", x.ToString(System.Globalization.CultureInfo.InvariantCulture)),
                new XAttribute("Y", actionY.ToString(System.Globalization.CultureInfo.InvariantCulture)),
                new XAttribute("Width", actionWidth.ToString(System.Globalization.CultureInfo.InvariantCulture)),
                new XAttribute("Height", "17"),
                new XAttribute("Text", action.Text),
                new XElement(
                    WixNamespace + "Publish",
                    new XAttribute("Property", "WixShellExecTarget"),
                    new XAttribute("Value", FormatShellTarget(action.Target, action.EscapeLiteralBrackets)),
                    new XAttribute("Order", "1"),
                    new XAttribute("Condition", action.Condition)),
                new XElement(
                    WixNamespace + "Publish",
                    new XAttribute("Event", "DoAction"),
                    new XAttribute("Value", "PowerForgeDialogShellExecute"),
                    new XAttribute("Order", "2"),
                    new XAttribute("Condition", action.Condition)),
                CreateExitLaunchTargetRestorePublish(exitLaunch, action.Target, action.Condition)));
        }
    }

    private static XElement? CreateExitLaunchTargetRestorePublish(
        PowerForgeInstallerExitLaunch? exitLaunch,
        string actionTarget,
        string condition)
    {
        if (exitLaunch is not { Enabled: true } || string.IsNullOrWhiteSpace(exitLaunch.Target))
            return null;
        if (string.Equals(exitLaunch.Target, actionTarget, StringComparison.Ordinal))
            return null;

        return new XElement(
            WixNamespace + "Publish",
            new XAttribute("Property", "WixShellExecTarget"),
            new XAttribute("Value", FormatShellTarget(exitLaunch.Target, exitLaunch.EscapeLiteralBrackets)),
            new XAttribute("Order", "3"),
            new XAttribute("Condition", string.IsNullOrWhiteSpace(condition) ? "1" : condition));
    }

    private static IEnumerable<XElement> BuildNextDialogPublishes(
        IReadOnlyList<PowerForgeInstallerInput> dialogInputs,
        string nextDialogId,
        string? requiredDialogId)
    {
        var requiredInputs = dialogInputs
            .Where(input => input.Required)
            .ToArray();

        if (requiredInputs.Length == 0)
        {
            return new[]
            {
                new XElement(
                    WixNamespace + "Publish",
                    new XAttribute("Event", "NewDialog"),
                    new XAttribute("Value", nextDialogId),
                    new XAttribute("Condition", "1"))
            };
        }

        var missingCondition = string.Join(" OR ", requiredInputs.Select(BuildRequiredInputMissingCondition));
        var satisfiedCondition = string.Join(" AND ", requiredInputs.Select(BuildRequiredInputPresentCondition));
        if (requiredDialogId is null)
        {
            throw new InvalidOperationException("A required-input dialog ID is required when a dialog has required inputs.");
        }

        return new[]
        {
            new XElement(
                WixNamespace + "Publish",
                new XAttribute("Event", "SpawnDialog"),
                new XAttribute("Value", requiredDialogId),
                new XAttribute("Order", "1"),
                new XAttribute("Condition", missingCondition)),
            new XElement(
                WixNamespace + "Publish",
                new XAttribute("Event", "NewDialog"),
                new XAttribute("Value", nextDialogId),
                new XAttribute("Order", "2"),
                new XAttribute("Condition", satisfiedCondition))
        };
    }

    private static string BuildRequiredInputPresentCondition(PowerForgeInstallerInput input)
    {
        return $"{input.PropertyName} <> \"\"";
    }

    private static string BuildRequiredInputMissingCondition(PowerForgeInstallerInput input)
    {
        return $"{input.PropertyName} = \"\"";
    }

    private static IReadOnlyList<PowerForgeInstallerInput> ResolveDialogInputs(
        PowerForgeInstallerDialog dialog,
        IReadOnlyList<PowerForgeInstallerInput> inputs)
    {
        var dialogInputs = new List<PowerForgeInstallerInput>();
        foreach (var inputId in dialog.InputIds)
        {
            var input = inputs.FirstOrDefault(i => string.Equals(i.Id, inputId, StringComparison.OrdinalIgnoreCase));
            if (input is null)
                throw new InvalidOperationException($"Dialog '{dialog.Id}' references unknown input '{inputId}'.");

            dialogInputs.Add(input);
        }

        return dialogInputs;
    }

    private static void AddInputControls(XElement dialog, PowerForgeInstallerInput input, int y)
    {
        if (input.Kind != PowerForgeInstallerInputKind.Checkbox ||
            (!string.IsNullOrWhiteSpace(input.Description) && input.Description != input.Label))
        {
            dialog.Add(new XElement(
                WixNamespace + "Control",
                new XAttribute("Id", input.Id + "Label"),
                new XAttribute("Type", "Text"),
                new XAttribute("X", "20"),
                new XAttribute("Y", y.ToString(System.Globalization.CultureInfo.InvariantCulture)),
                new XAttribute("Width", "330"),
                new XAttribute("Height", "15"),
                new XAttribute("Text", input.Label)));
        }

        if (input.Kind == PowerForgeInstallerInputKind.Checkbox)
        {
            dialog.Add(new XElement(
                WixNamespace + "Control",
                new XAttribute("Id", input.Id),
                new XAttribute("Type", "CheckBox"),
                new XAttribute("X", "20"),
                new XAttribute("Y", (y + 18).ToString(System.Globalization.CultureInfo.InvariantCulture)),
                new XAttribute("Width", "330"),
                new XAttribute("Height", "18"),
                new XAttribute("Property", input.PropertyName),
                new XAttribute("CheckBoxValue", "1"),
                new XAttribute("Text", string.IsNullOrWhiteSpace(input.Description) ? input.Label : input.Description!)));
            return;
        }

        if (input.Kind == PowerForgeInstallerInputKind.RadioGroup)
        {
            var control = new XElement(
                WixNamespace + "Control",
                new XAttribute("Id", input.Id),
                new XAttribute("Type", "RadioButtonGroup"),
                new XAttribute("X", "30"),
                new XAttribute("Y", (y + 18).ToString(System.Globalization.CultureInfo.InvariantCulture)),
                new XAttribute("Width", "320"),
                new XAttribute("Height", Math.Max(18, input.Choices.Count * 18).ToString(System.Globalization.CultureInfo.InvariantCulture)),
                new XAttribute("Property", input.PropertyName));
            var group = new XElement(WixNamespace + "RadioButtonGroup", new XAttribute("Property", input.PropertyName));
            for (var i = 0; i < input.Choices.Count; i++)
            {
                var choice = input.Choices[i];
                group.Add(new XElement(
                    WixNamespace + "RadioButton",
                    new XAttribute("Value", choice.Value),
                    new XAttribute("Text", choice.Text),
                    new XAttribute("X", "0"),
                    new XAttribute("Y", (i * 18).ToString(System.Globalization.CultureInfo.InvariantCulture)),
                    new XAttribute("Width", "320"),
                    new XAttribute("Height", "16")));
            }

            control.Add(group);
            dialog.Add(control);
            return;
        }

        if (input.Kind == PowerForgeInstallerInputKind.ComboBox)
        {
            var control = new XElement(
                WixNamespace + "Control",
                new XAttribute("Id", input.Id),
                new XAttribute("Type", "ComboBox"),
                new XAttribute("X", "20"),
                new XAttribute("Y", (y + 18).ToString(System.Globalization.CultureInfo.InvariantCulture)),
                new XAttribute("Width", "330"),
                new XAttribute("Height", "18"),
                new XAttribute("Property", input.PropertyName));
            var combo = new XElement(WixNamespace + "ComboBox", new XAttribute("Property", input.PropertyName));
            foreach (var choice in input.Choices)
            {
                combo.Add(new XElement(
                    WixNamespace + "ListItem",
                    new XAttribute("Value", choice.Value),
                    new XAttribute("Text", choice.Text)));
            }

            control.Add(combo);
            dialog.Add(control);
            return;
        }

        var edit = new XElement(
            WixNamespace + "Control",
            new XAttribute("Id", input.Id),
            new XAttribute("Type", "Edit"),
            new XAttribute("X", "20"),
            new XAttribute("Y", (y + 18).ToString(System.Globalization.CultureInfo.InvariantCulture)),
            new XAttribute("Width", "330"),
            new XAttribute("Height", "18"),
            new XAttribute("Property", input.PropertyName));

        if (input.Kind == PowerForgeInstallerInputKind.Password || input.Kind == PowerForgeInstallerInputKind.LicenseKey)
            edit.Add(new XAttribute("Password", "yes"));

        dialog.Add(edit);
    }

    private static XElement EmitFeature(PowerForgeInstallerDefinition definition)
    {
        var feature = new XElement(
            WixNamespace + "Feature",
            new XAttribute("Id", "ProductFeature"),
            new XAttribute("Title", definition.Product.Name),
            new XAttribute("Level", "1"));

        foreach (var component in definition.Components)
            feature.Add(new XElement(WixNamespace + "ComponentRef", new XAttribute("Id", component.Id)));
        feature.Add(PowerForgeWixInstallerRememberedSettingsEmitter.EmitComponentRefs(definition));
        feature.Add(PowerForgeWixInstallerServiceConfigurationEmitter.EmitComponentRefs(definition));

        if (!string.IsNullOrWhiteSpace(definition.PayloadComponentGroupId))
        {
            feature.Add(new XElement(
                WixNamespace + "ComponentGroupRef",
                new XAttribute("Id", definition.PayloadComponentGroupId!)));
        }

        return feature;
    }

    private static object[] EmitDirectories(PowerForgeInstallerDefinition definition)
    {
        var installDirectory = new XElement(
            WixNamespace + "Directory",
            new XAttribute("Id", definition.InstallDirectoryId),
            new XAttribute("Name", definition.InstallDirectoryName));
        XElement programFilesChild = definition.UseCompanyFolder
            ? new XElement(
                WixNamespace + "Directory",
                new XAttribute("Id", "CompanyFolder"),
                new XAttribute("Name", definition.CompanyFolderName),
                installDirectory)
            : installDirectory;

        var fragments = new List<object>
        {
            new XElement(
                WixNamespace + "Fragment",
                new XElement(
                    WixNamespace + "StandardDirectory",
                    new XAttribute("Id", PowerForgeWixInstallerFormatting.ResolveInstallRootDirectoryId(definition.Product.Scope)),
                    programFilesChild))
        };

        foreach (var tree in definition.Directories)
        {
            XElement? current = null;
            foreach (var segment in tree.Segments.AsEnumerable().Reverse())
            {
                current = current is null
                    ? new XElement(
                        WixNamespace + "Directory",
                        new XAttribute("Id", segment.Id),
                        new XAttribute("Name", segment.Name))
                    : new XElement(
                        WixNamespace + "Directory",
                        new XAttribute("Id", segment.Id),
                        new XAttribute("Name", segment.Name),
                        current);
            }

            if (current is not null)
            {
                var root = string.IsNullOrWhiteSpace(tree.DirectoryRefId)
                    ? new XElement(
                        WixNamespace + "StandardDirectory",
                        new XAttribute("Id", tree.StandardDirectoryId),
                        current)
                    : new XElement(
                        WixNamespace + "DirectoryRef",
                        new XAttribute("Id", tree.DirectoryRefId!),
                        current);

                fragments.Add(new XElement(WixNamespace + "Fragment", root));
            }
        }

        return fragments.ToArray();
    }

    private static XElement EmitComponents(PowerForgeInstallerDefinition definition)
    {
        var fragment = new XElement(WixNamespace + "Fragment");
        foreach (var group in definition.Components.GroupBy(c => c.DirectoryRefId, StringComparer.OrdinalIgnoreCase))
        {
            var directoryRef = new XElement(
                WixNamespace + (IsShellFolder(group.Key) ? "StandardDirectory" : "DirectoryRef"),
                new XAttribute("Id", group.Key));
            foreach (var component in group)
                directoryRef.Add(EmitComponent(definition, component));
            fragment.Add(directoryRef);
        }

        return fragment;
    }

    private static XElement EmitComponent(PowerForgeInstallerDefinition definition, PowerForgeInstallerComponent component)
    {
        if (component is PowerForgeInstallerFileComponent file)
            return EmitFileComponent(file);
        if (component is PowerForgeInstallerFolderComponent folder)
            return EmitFolderComponent(definition, folder);
        if (component is PowerForgeInstallerRemoveFolderComponent removeFolder)
            return EmitRemoveFolderComponent(removeFolder);
        if (component is PowerForgeInstallerServiceComponent service)
            return EmitServiceComponent(service);
        if (component is PowerForgeInstallerRegistryValueComponent registryValue)
            return EmitRegistryValueComponent(registryValue);
        if (component is PowerForgeInstallerShortcutComponent shortcut)
            return EmitShortcutComponent(shortcut);
        if (component is PowerForgeInstallerUrlShortcutComponent urlShortcut)
            return PowerForgeWixInstallerServiceConfigurationEmitter.EmitUrlShortcutComponent(urlShortcut);
        if (component is PowerForgeInstallerEnvironmentVariableComponent environmentVariable)
            return PowerForgeWixInstallerServiceConfigurationEmitter.EmitEnvironmentVariableComponent(environmentVariable);

        throw new NotSupportedException($"Unsupported installer component type '{component.GetType().FullName}'.");
    }

    private static XElement EmitFileComponent(PowerForgeInstallerFileComponent file)
    {
        var component = CreateComponent(file);
        if (file.Permanent)
            component.Add(new XAttribute("Permanent", "yes"));
        if (file.NeverOverwrite)
            component.Add(new XAttribute("NeverOverwrite", "yes"));

        var fileElement = new XElement(
            WixNamespace + "File",
            new XAttribute("Id", file.FileId),
            new XAttribute("Source", file.Source));
        if (!string.IsNullOrWhiteSpace(file.Name))
            fileElement.Add(new XAttribute("Name", file.Name!));
        if (file.KeyPath)
            fileElement.Add(new XAttribute("KeyPath", "yes"));
        component.Add(fileElement);
        return component;
    }

    private static XElement EmitFolderComponent(PowerForgeInstallerDefinition definition, PowerForgeInstallerFolderComponent folder)
    {
        var component = CreateComponent(folder);
        if (folder.Permanent)
            component.Add(new XAttribute("Permanent", "yes"));
        component.Add(new XElement(
            WixNamespace + "CreateFolder",
            PowerForgeWixInstallerServiceConfigurationEmitter.EmitFolderPermissions(definition, folder)));
        return component;
    }

    private static XElement EmitRemoveFolderComponent(PowerForgeInstallerRemoveFolderComponent removeFolder)
    {
        var component = CreateComponent(removeFolder);
        var element = new XElement(
            UtilNamespace + "RemoveFolderEx",
            new XAttribute("On", "uninstall"),
            new XAttribute("Property", removeFolder.PropertyName));
        if (!string.IsNullOrWhiteSpace(removeFolder.Condition))
            element.Add(new XAttribute("Condition", removeFolder.Condition));
        component.Add(element);
        return component;
    }

    private static XElement EmitServiceComponent(PowerForgeInstallerServiceComponent service)
    {
        var component = CreateComponent(service);
        component.Add(new XElement(
            WixNamespace + "File",
            new XAttribute("Id", service.FileId),
            new XAttribute("Source", service.Source),
            new XAttribute("KeyPath", "yes")));

        if (service.ScriptInstall is null)
            component.Add(EmitServiceInstall(service));

        if (service.DelayedAutoStart)
        {
            component.Add(new XElement(
                WixNamespace + "RegistryValue",
                new XAttribute("Root", "HKLM"),
                new XAttribute("Key", @"SYSTEM\CurrentControlSet\Services\" + service.ServiceName),
                new XAttribute("Name", "DelayedAutoStart"),
                new XAttribute("Type", "integer"),
                new XAttribute("Value", "1")));
        }

        if (service.ScriptInstall?.SuppressServiceControl != true)
        {
            var controlStart = PowerForgeWixInstallerServiceConfigurationEmitter.ResolveServiceControlStart(service);
            component.Add(new XElement(
                WixNamespace + "ServiceControl",
                new XAttribute("Id", service.Id + "Control"),
                new XAttribute("Name", service.ServiceName),
                controlStart is null ? null : new XAttribute("Start", controlStart),
                new XAttribute("Stop", service.ControlStop),
                new XAttribute("Remove", service.ControlRemove),
                new XAttribute("Wait", "yes")));
        }

        component.Add(PowerForgeWixInstallerServiceConfigurationEmitter.EmitFirewallExceptions(service));

        return component;
    }

    private static bool RequiresUiExtension(PowerForgeInstallerDefinition definition)
        => !string.IsNullOrWhiteSpace(definition.UpgradeSummary) || definition.Dialogs.Count > 0 ||
           definition.ExitLaunch is { Enabled: true } ||
           definition.LicenseAgreement is { Enabled: true };

    private static bool RequiresUtilExtension(PowerForgeInstallerDefinition definition)
        => definition.Components.OfType<PowerForgeInstallerRemoveFolderComponent>().Any() ||
           definition.ExitLaunch is { Enabled: true } ||
           HasDialogActions(definition) ||
           PowerForgeWixInstallerExecutableActionEmitter.RequiresUtilExtension(definition) ||
           PowerForgeWixInstallerServiceConfigurationEmitter.RequiresUtilExtension(definition) ||
           PowerForgeWixInstallerServiceScriptEmitter.RequiresUtilExtension(definition);

    private static bool HasDialogActions(PowerForgeInstallerDefinition definition)
        => definition.Dialogs.Any(dialog => dialog.Actions.Count > 0);

    private static XElement EmitServiceInstall(PowerForgeInstallerServiceComponent service)
    {
        var serviceInstall = new XElement(
            WixNamespace + "ServiceInstall",
            new XAttribute("Id", service.Id + "Install"),
            new XAttribute("Name", service.ServiceName),
            new XAttribute("DisplayName", service.DisplayName),
            new XAttribute("Start", service.Start),
            new XAttribute("Type", "ownProcess"),
            new XAttribute("ErrorControl", "normal"),
            new XAttribute("Vital", "yes"));
        var accountValue = ResolveServicePropertyValue(service.AccountPropertyName);
        if (!string.IsNullOrWhiteSpace(accountValue))
        {
            serviceInstall.Add(new XAttribute("Account", accountValue!));
        }
        else if (!IsLocalSystemAccount(service.Account))
        {
            serviceInstall.Add(new XAttribute("Account", service.Account));
        }

        var passwordValue = ResolveServicePropertyValue(service.PasswordPropertyName);
        if (!string.IsNullOrWhiteSpace(passwordValue))
            serviceInstall.Add(new XAttribute("Password", passwordValue!));
        if (!string.IsNullOrWhiteSpace(service.Description))
            serviceInstall.Add(new XAttribute("Description", service.Description!));
        if (!string.IsNullOrWhiteSpace(service.Arguments))
            serviceInstall.Add(new XAttribute("Arguments", service.Arguments!));
        serviceInstall.Add(PowerForgeWixInstallerServiceConfigurationEmitter.EmitServiceInstallChildren(service));
        return serviceInstall;
    }

    private static string? ResolveServicePropertyValue(string? propertyName)
    {
        var trimmed = propertyName?.Trim();
        if (string.IsNullOrWhiteSpace(trimmed))
            return null;

        return "[" + trimmed + "]";
    }

    private static bool IsLocalSystemAccount(string? account)
    {
        return string.IsNullOrWhiteSpace(account)
            || string.Equals(account, "LocalSystem", StringComparison.OrdinalIgnoreCase)
            || string.Equals(account, @"NT AUTHORITY\LocalSystem", StringComparison.OrdinalIgnoreCase);
    }

    private static XElement EmitRegistryValueComponent(PowerForgeInstallerRegistryValueComponent registryValue)
    {
        var component = CreateComponent(registryValue);
        AddCondition(component, registryValue.Condition);
        var value = !string.IsNullOrWhiteSpace(registryValue.ValueProperty)
            ? "[" + registryValue.ValueProperty!.Trim() + "]"
            : registryValue.Value;
        var element = new XElement(
            WixNamespace + "RegistryValue",
            new XAttribute("Root", registryValue.Root),
            new XAttribute("Key", registryValue.Key),
            new XAttribute("Name", registryValue.Name),
            new XAttribute("Type", registryValue.ValueType),
            new XAttribute("Value", value ?? string.Empty));
        if (registryValue.KeyPath)
            element.Add(new XAttribute("KeyPath", "yes"));
        component.Add(element);
        return component;
    }

    private static XElement EmitShortcutComponent(PowerForgeInstallerShortcutComponent shortcut)
    {
        var component = CreateComponent(shortcut);
        AddCondition(component, shortcut.Condition);
        if (string.IsNullOrWhiteSpace(shortcut.Target) && string.IsNullOrWhiteSpace(shortcut.TargetFileId))
            throw new InvalidOperationException($"Shortcut component '{shortcut.Id}' requires TargetFileId or Target.");

        var target = !string.IsNullOrWhiteSpace(shortcut.Target)
            ? shortcut.Target!
            : "[#" + shortcut.TargetFileId + "]";
        var shortcutElement = new XElement(
            WixNamespace + "Shortcut",
            new XAttribute("Id", shortcut.ShortcutId),
            new XAttribute("Name", shortcut.Name),
            new XAttribute("Target", target),
            new XAttribute("WorkingDirectory", shortcut.WorkingDirectoryId));
        if (!string.IsNullOrWhiteSpace(shortcut.Arguments))
            shortcutElement.Add(new XAttribute("Arguments", shortcut.Arguments!));
        component.Add(shortcutElement);
        // Windows owns the shell folders; only a folder created for this product is removed with it.
        if (!IsShellFolder(shortcut.DirectoryRefId))
        {
            component.Add(new XElement(
                WixNamespace + "RemoveFolder",
                new XAttribute("Id", shortcut.Id + "RemoveFolder"),
                new XAttribute("On", "uninstall")));
        }

        component.Add(new XElement(
            WixNamespace + "RegistryValue",
            new XAttribute("Root", "HKCU"),
            new XAttribute("Key", shortcut.RegistryKey),
            new XAttribute("Name", shortcut.RegistryValueName),
            new XAttribute("Type", "integer"),
            new XAttribute("Value", "1"),
            new XAttribute("KeyPath", "yes")));
        return component;
    }

    private static bool IsShellFolder(string directoryId)
        => directoryId is "ProgramMenuFolder" or "StartMenuFolder" or "StartupFolder" or "DesktopFolder";

    private static void AddCondition(XElement component, string? condition)
    {
        if (!string.IsNullOrWhiteSpace(condition))
            component.Add(new XAttribute("Condition", condition!.Trim()));
    }

    private static XElement CreateComponent(PowerForgeInstallerComponent component)
    {
        return new XElement(
            WixNamespace + "Component",
            new XAttribute("Id", component.Id),
            new XAttribute("Guid", component.Guid));
    }

}
