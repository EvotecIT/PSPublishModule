using System.Management.Automation;
using PowerForge;

namespace PSPublishModule;

/// <summary>Configures a Markdown changelog for a coordinated release.</summary>
/// <example>
/// <code>New-ConfigurationRelease -VersionSource ProjectBuild -PrimaryProject Contoso.Core -Changelog (New-ConfigurationChangelog -Path CHANGELOG.MD -RequireEntries)</code>
/// </example>
[Cmdlet(VerbsCommon.New, "ConfigurationChangelog")]
[OutputType(typeof(ReleaseChangelogConfiguration))]
public sealed class NewConfigurationChangelogCommand : PSCmdlet
{
    /// <summary>Changelog path relative to the repository root.</summary>
    [Parameter] public string Path { get; set; } = "CHANGELOG.MD";

    /// <summary>Markdown heading that contains the next release's entries.</summary>
    [Parameter] public string UnreleasedHeading { get; set; } = "### Unreleased";

    /// <summary>Heading template with {Version} and an optional UTC {Date}.</summary>
    [Parameter] public string SectionFormat { get; set; } = "### {Version} - {Date}";

    /// <summary>Require release notes before uploading any artifacts.</summary>
    [Parameter] public SwitchParameter RequireEntries { get; set; }

    /// <inheritdoc />
    protected override void ProcessRecord()
        => WriteObject(new ReleaseChangelogConfiguration
        {
            Path = Path,
            UnreleasedHeading = UnreleasedHeading,
            SectionFormat = SectionFormat,
            RequireEntries = RequireEntries.IsPresent
        });
}
