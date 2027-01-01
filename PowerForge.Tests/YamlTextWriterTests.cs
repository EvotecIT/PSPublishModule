using System;
using OfficeIMO.Yaml;
using Xunit;

namespace PowerForge.Tests;

public class YamlTextWriterTests
{
    [Fact]
    public void WriteSequenceAndNestedScalars_UseStableYamlLayout()
    {
        var writer = new YamlTextWriter();
        writer.WriteScalar("PackageIdentifier", "EvotecIT.IntelligenceX.Tray");
        writer.WriteKey("Installers");
        writer.WriteSequenceItem("Architecture", "x64");
        using (writer.Indent())
        {
            writer.WriteScalar("InstallerUrl", "https://example.test/downloads/tray raw.zip");
            writer.WriteScalar("InstallerSha256", "ABC123");
            writer.WriteKey("NestedInstallerFiles");
            writer.WriteSequenceItem("RelativeFilePath", @"IntelligenceX Tray\IntelligenceX.Tray.exe");
        }

        var yaml = writer.ToString();

        Assert.Equal(
            """
            PackageIdentifier: EvotecIT.IntelligenceX.Tray
            Installers:
            - Architecture: x64
              InstallerUrl: "https://example.test/downloads/tray raw.zip"
              InstallerSha256: ABC123
              NestedInstallerFiles:
              - RelativeFilePath: "IntelligenceX Tray\\IntelligenceX.Tray.exe"
            """
            .ReplaceLineEndings(Environment.NewLine) + Environment.NewLine,
            yaml);
    }

    [Fact]
    public void WriteSequence_SkipsBlankItems_AndEscapesSpecialValues()
    {
        var writer = new YamlTextWriter();
        writer.WriteSequence("Tags", new[] { "stable", "my-package", "-leading-dash", "- leading dash", "needs:quote", "", "two words" });

        var yaml = writer.ToString();

        Assert.Equal(
            """
            Tags:
            - stable
            - my-package
            - -leading-dash
            - "- leading dash"
            - "needs:quote"
            - "two words"
            """
            .ReplaceLineEndings(Environment.NewLine) + Environment.NewLine,
            yaml);
    }

    [Fact]
    public void WriteSequence_QuotesReservedScalars()
    {
        var writer = new YamlTextWriter();
        writer.WriteSequence("Tags", new[] { "true", "false", "null", "~", "---", "...", "yes", "on", "off", "no" });

        var yaml = writer.ToString();

        Assert.Equal(
            """
            Tags:
            - "true"
            - "false"
            - "null"
            - "~"
            - "---"
            - "..."
            - "yes"
            - "on"
            - "off"
            - "no"
            """
            .ReplaceLineEndings(Environment.NewLine) + Environment.NewLine,
            yaml);
    }

    [Theory]
    [InlineData("'Tool'", true)]
    [InlineData("'Tool", true)]
    [InlineData("`Tool`", true)]
    [InlineData("@scope", true)]
    [InlineData("%TEMP%", true)]
    [InlineData("-", true)]
    [InlineData("-\tTool", true)]
    [InlineData("Tool: details", true)]
    [InlineData("Tool #1", true)]
    [InlineData("Say \"hi\" \\ bye", true)]
    [InlineData("y", true)]
    [InlineData("N", true)]
    [InlineData("NULL", true)]
    [InlineData("42", true)]
    [InlineData("-1_000", true)]
    [InlineData("1.10", true)]
    [InlineData(".5", true)]
    [InlineData("12E4", true)]
    [InlineData("0x1F", true)]
    [InlineData("0o17", true)]
    [InlineData("-.inf", true)]
    [InlineData(".NaN", true)]
    [InlineData("2026-12-24", true)]
    [InlineData("bell\u0007", true)]
    [InlineData("next\u0085line\u2028end", true)]
    [InlineData("\uFEFFTool", true)]
    [InlineData("Tool's", false)]
    [InlineData("-leading-dash", false)]
    [InlineData("1.2.3", false)]
    [InlineData("10.0.17763.0", false)]
    [InlineData("1.0-preview", false)]
    [InlineData("en-US", false)]
    [InlineData("12AB", false)]
    [InlineData("Za\u017C\u00F3\u0142\u0107", false)]
    public void WriteScalar_QuotesOnlyWhatAReaderWouldChange(string value, bool quoted)
    {
        var writer = new YamlTextWriter();
        writer.WriteScalar("Name", value);
        writer.WriteSequence("Tags", new[] { value });
        var yaml = writer.ToString();

        Assert.Equal(quoted, yaml.StartsWith("Name: \"", StringComparison.Ordinal));
        foreach (var schema in new[] { YamlSchema.Yaml11, YamlSchema.Core })
        {
            using var document = YamlDocument.Parse(yaml, new YamlLoadOptions { Schema = schema });
            var root = Assert.IsType<YamlMapping>(document.Root);
            var items = Assert.IsType<YamlSequence>(root["Tags"]);
            foreach (var node in new[] { root["Name"], Assert.Single(items) })
            {
                var scalar = Assert.IsType<YamlScalar>(node);
                Assert.Equal(YamlScalarKind.String, scalar.Kind);
                Assert.Equal(value, scalar.AsString());
            }
        }
    }
}
