namespace PowerForge;

/// <summary>Promotes the unreleased Markdown entries after a successful release.</summary>
public sealed class ReleaseChangelogConfiguration
{
    /// <summary>Changelog path relative to the repository root.</summary>
    public string Path { get; set; } = "CHANGELOG.MD";

    /// <summary>Markdown heading that contains the next release's entries.</summary>
    public string UnreleasedHeading { get; set; } = "### Unreleased";

    /// <summary>Heading template. Supports {Version} and the UTC {Date} (yyyy-MM-dd).</summary>
    public string SectionFormat { get; set; } = "### {Version} - {Date}";

    /// <summary>Require notes before publishing. An existing section for the same version also qualifies.</summary>
    public bool RequireEntries { get; set; }
}
