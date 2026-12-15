using System.Linq;
using System.Xml.Linq;

namespace PowerForge.Tests;

public sealed class PowerForgeInstallerRememberedSettingsEmitTests
{
    private static readonly XNamespace Wix = "http://wixtoolset.org/schemas/v4/wxs";

    [Fact]
    public void EmitSource_RemembersMixedCaseFolderThroughPublicPropertyAndKeepsLiteralDefaults()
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
            InstallDirectoryId = "ApplicationFolder",
            InstallDirectoryName = "Remembered Settings Emit",
            PayloadComponentGroupId = "ProductFiles"
        };
        definition.Inputs.Add(new PowerForgeInstallerInput
        {
            Id = "ArchiveFolder",
            PropertyName = "ARCHIVE_DIR",
            Kind = PowerForgeInstallerInputKind.FolderPath,
            DefaultValue = @"C:\Data\[archive]",
            Remember = true
        });

        PowerForgeInstallerDefinitionValidator.Validate(definition);
        var doc = XDocument.Parse(new PowerForgeWixInstallerSourceEmitter().EmitSource(definition));

        // Search and secure properties must be uppercase, even when the directory ID is not.
        var saved = Assert.Single(doc.Descendants(Wix + "Property"), e => (string?)e.Attribute("Id") == "APPLICATIONFOLDER_SAVED");
        Assert.NotNull(saved.Element(Wix + "RegistrySearch"));
        Assert.Single(doc.Descendants(Wix + "SetProperty"), e =>
            (string?)e.Attribute("Id") == "ApplicationFolder" &&
            (string?)e.Attribute("Value") == "[APPLICATIONFOLDER_SAVED]");

        // SetProperty formats its value, so the literal brackets of the default must be escaped.
        Assert.Single(doc.Descendants(Wix + "SetProperty"), e =>
            (string?)e.Attribute("Id") == "ARCHIVE_DIR" &&
            (string?)e.Attribute("Value") == @"C:\Data\[\[]archive[\]]");

        // Running these only before the dialogs keeps a value the user cleared from being restored.
        Assert.All(
            doc.Descendants(Wix + "SetProperty").Where(e => ((string?)e.Attribute("Action"))?.StartsWith("PowerForge", System.StringComparison.Ordinal) == true),
            e => Assert.Equal("first", (string?)e.Attribute("Sequence")));
    }
}
