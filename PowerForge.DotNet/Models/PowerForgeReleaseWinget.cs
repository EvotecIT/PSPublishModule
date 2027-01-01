using System.Text.Json.Serialization;

namespace PowerForge;

/// <summary>
/// Per-run overrides for WinGet submission, supplied by the host request.
/// </summary>
internal interface IPowerForgeWingetSubmissionRequest
{
    bool? SubmitWinget { get; }

    PowerForgeWingetSubmissionMode? WingetSubmitMode { get; }

    string? WingetSubmitToolPath { get; }

    string? WingetSubmitToken { get; }

    string? WingetSubmitTokenFilePath { get; }

    string? WingetSubmitTokenEnvName { get; }

    string? WingetSubmitPrTitle { get; }

    bool? WingetSubmitNoOpen { get; }

    bool? WingetSubmitReplace { get; }

    string? WingetSubmitReplaceVersion { get; }

    bool? WingetSubmitAllowInteractiveAuthentication { get; }

    int? WingetSubmitTimeoutSeconds { get; }
}

internal sealed class PowerForgeReleaseWingetOptions
{
    public bool Enabled { get; set; }

    public string? OutputPath { get; set; }

    public string? InstallerUrlTemplate { get; set; }

    public string ManifestVersion { get; set; } = "1.28.0";

    public string PackageLocale { get; set; } = "en-US";

    public bool Submit { get; set; }

    public PowerForgeReleaseWingetSubmissionOptions Submission { get; set; } = new();

    public PowerForgeReleaseWingetPackage[] Packages { get; set; } = Array.Empty<PowerForgeReleaseWingetPackage>();
}

internal sealed class PowerForgeReleaseWingetSubmissionOptions
{
    public bool? Enabled { get; set; }

    public PowerForgeWingetSubmissionMode Mode { get; set; } = PowerForgeWingetSubmissionMode.Manifest;

    public string ToolPath { get; set; } = "wingetcreate";

    public string? Token { get; set; }

    public string? TokenFilePath { get; set; }

    public string TokenEnvName { get; set; } = "WINGET_CREATE_GITHUB_TOKEN";

    public string? PullRequestTitle { get; set; }

    public bool NoOpen { get; set; } = true;

    public bool Replace { get; set; }

    public string? ReplaceVersion { get; set; }

    public bool AllowInteractiveAuthentication { get; set; }

    public int TimeoutSeconds { get; set; } = 900;
}

internal enum PowerForgeWingetSubmissionMode
{
    Manifest,
    Update
}

internal sealed class PowerForgeWingetManifestArtifact
{
    public string PackageIdentifier { get; set; } = string.Empty;

    public string PackageVersion { get; set; } = string.Empty;

    public string ManifestPath { get; set; } = string.Empty;

    public string? ManifestDirectory { get; set; }

    public string[] InstallerUrls { get; set; } = Array.Empty<string>();
}

internal sealed class PowerForgeWingetSubmissionPlan
{
    public bool Enabled { get; set; }

    public PowerForgeWingetSubmissionMode Mode { get; set; }

    public string ToolPath { get; set; } = "wingetcreate";

    public string WorkingDirectory { get; set; } = string.Empty;

    public int TimeoutSeconds { get; set; } = 900;

    public bool UsesToken { get; set; }

    public bool UsesInteractiveAuthentication { get; set; }

    public bool NoOpen { get; set; }

    public PowerForgeWingetSubmissionEntryPlan[] Entries { get; set; } = Array.Empty<PowerForgeWingetSubmissionEntryPlan>();
}

internal sealed class PowerForgeWingetSubmissionEntryPlan
{
    public string PackageIdentifier { get; set; } = string.Empty;

    public string PackageVersion { get; set; } = string.Empty;

    public string ManifestPath { get; set; } = string.Empty;

    public string[] InstallerUrls { get; set; } = Array.Empty<string>();

    [JsonIgnore]
    internal string[] Arguments { get; set; } = Array.Empty<string>();

    public string[] RedactedArguments { get; set; } = Array.Empty<string>();
}

internal sealed class PowerForgeWingetSubmissionResult
{
    public bool Succeeded { get; set; }

    public string? ErrorMessage { get; set; }

    public PowerForgeWingetSubmissionEntryResult[] Entries { get; set; } = Array.Empty<PowerForgeWingetSubmissionEntryResult>();
}

internal sealed class PowerForgeWingetSubmissionEntryResult
{
    public string PackageIdentifier { get; set; } = string.Empty;

    public string PackageVersion { get; set; } = string.Empty;

    public string ManifestPath { get; set; } = string.Empty;

    public string[] RedactedArguments { get; set; } = Array.Empty<string>();

    public int ExitCode { get; set; }

    public bool Succeeded { get; set; }

    public bool TimedOut { get; set; }

    public string StdOut { get; set; } = string.Empty;

    public string StdErr { get; set; } = string.Empty;
}

internal sealed class PowerForgeReleaseWingetPackage
{
    public string PackageIdentifier { get; set; } = string.Empty;

    public string? PackageVersion { get; set; }

    public string? PackageLocale { get; set; }

    public string Publisher { get; set; } = string.Empty;

    public string? PublisherUrl { get; set; }

    public string? PublisherSupportUrl { get; set; }

    public string? PrivacyUrl { get; set; }

    public string PackageName { get; set; } = string.Empty;

    public string? PackageUrl { get; set; }

    public string License { get; set; } = string.Empty;

    public string? LicenseUrl { get; set; }

    public string ShortDescription { get; set; } = string.Empty;

    public string? Description { get; set; }

    public string? Moniker { get; set; }

    public string[] Tags { get; set; } = Array.Empty<string>();

    public string? ReleaseNotesUrl { get; set; }

    public string[] Commands { get; set; } = Array.Empty<string>();

    public string[] Platform { get; set; } = new[] { "Windows.Desktop" };

    public string? MinimumOSVersion { get; set; }

    public string? ManifestVersion { get; set; }

    public PowerForgeReleaseWingetInstaller[] Installers { get; set; } = Array.Empty<PowerForgeReleaseWingetInstaller>();
}

internal sealed class PowerForgeReleaseWingetInstaller
{
    public PowerForgeReleaseAssetCategory Category { get; set; } = PowerForgeReleaseAssetCategory.Portable;

    public string? Target { get; set; }

    public string? Runtime { get; set; }

    public string? Framework { get; set; }

    public DotNetPublishStyle? Style { get; set; }

    public string? Architecture { get; set; }

    public string InstallerType { get; set; } = "zip";

    public string? NestedInstallerType { get; set; } = "portable";

    public string? RelativeFilePath { get; set; }

    public string? PortableCommandAlias { get; set; }

    public string? UrlTemplate { get; set; }
}
