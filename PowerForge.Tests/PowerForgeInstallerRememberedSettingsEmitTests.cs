using System.Linq;
using System.Xml.Linq;

namespace PowerForge.Tests;

public sealed class PowerForgeInstallerRememberedSettingsEmitTests
{
    private static readonly XNamespace Wix = "http://wixtoolset.org/schemas/v4/wxs";

    [Fact]
    public void EmitSource_RemembersFolderBeforeDialogsAndKeepsLiteralDefaults()
    {
        var definition = new PowerForgeInstallerDefinition
        {
            Product =
            {
                Name = "Remembered Settings Emit",
                Manufacturer = "Evotec",
                Version = "1.0.0",
                UpgradeCode = "{7f3b8f0e-4f5a-4d55-9f0c-1f2d3c4b5a69}"
            },
            InstallDirectoryId = "APPLICATIONFOLDER",
            InstallDirectoryName = "Remembered Settings Emit",
            PayloadComponentGroupId = "ProductFiles"
        };
        definition.Inputs.Add(new PowerForgeInstallerInput
        {
            Id = "ArchiveFolder",
            PropertyName = "ARCHIVE_DIR",
            Kind = PowerForgeInstallerInputKind.FolderPath,
            DefaultValue = @"C:\Data\[archive]",
            Required = true,
            Remember = true
        });

        PowerForgeInstallerDefinitionValidator.Validate(definition);
        var doc = XDocument.Parse(new PowerForgeWixInstallerSourceEmitter().EmitSource(definition));

        // The folder is restored before the dialogs only, so it must be allowed to reach the elevated install.
        Assert.Single(doc.Descendants(Wix + "Property"), e =>
            (string?)e.Attribute("Id") == "APPLICATIONFOLDER" && (string?)e.Attribute("Secure") == "yes");
        var saved = Assert.Single(doc.Descendants(Wix + "Property"), e => (string?)e.Attribute("Id") == "APPLICATIONFOLDER_SAVED");
        Assert.NotNull(saved.Element(Wix + "RegistrySearch"));
        Assert.Single(doc.Descendants(Wix + "SetProperty"), e =>
            (string?)e.Attribute("Id") == "APPLICATIONFOLDER" &&
            (string?)e.Attribute("Value") == "[APPLICATIONFOLDER_SAVED]");

        // SetProperty formats its value, so the literal brackets of the default must be escaped.
        Assert.Single(doc.Descendants(Wix + "SetProperty"), e =>
            (string?)e.Attribute("Id") == "ARCHIVE_DIR" &&
            (string?)e.Attribute("Value") == @"C:\Data\[\[]archive[\]]");

        // Set only before the dialogs, so a value the user changed or cleared is not replaced afterwards.
        Assert.All(
            doc.Descendants(Wix + "SetProperty").Where(e => ((string?)e.Attribute("Action"))?.StartsWith("PowerForge", System.StringComparison.Ordinal) == true),
            e => Assert.Equal("first", (string?)e.Attribute("Sequence")));
    }
}
