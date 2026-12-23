using System.Collections.Generic;

namespace PowerForge;

/// <summary>
/// Deserialized configuration used by <c>Invoke-ProjectBuild</c>.
/// </summary>
internal sealed class ProjectBuildConfiguration
{
    public string? RootPath { get; set; }
    public ReleaseChangelogConfiguration? Changelog { get; set; }
    internal string? CoordinatedReleaseNotes { get; set; }
    public string? ExpectedVersion { get; set; }
    public Dictionary<string, string>? ExpectedVersionMap { get; set; }
    public Dictionary<string, ProjectBuildVersionTrack>? VersionTracks { get; set; }
    public ProjectVersionBinding[]? VersionBindings { get; set; }
    public bool ExpectedVersionMapAsInclude { get; set; }
    public bool ExpectedVersionMapUseWildcards { get; set; }
    public bool AlignPackageVersions { get; set; }
    public string[]? IncludeProjects { get; set; }
    public string[]? ExcludeProjects { get; set; }
    public string[]? ExcludeDirectories { get; set; }
    public string[]? NugetSource { get; set; }
    public bool IncludePrerelease { get; set; }
    public string? Configuration { get; set; }
    public string? OutputPath { get; set; }
    public string? ReleaseZipOutputPath { get; set; }
    public string? StagingPath { get; set; }
    public bool? CleanStaging { get; set; }
    public bool? PlanOnly { get; set; }
    public string? PlanOutputPath { get; set; }
    public bool? UpdateVersions { get; set; }
    public bool? Build { get; set; }
    public string? PackStrategy { get; set; }
    public bool? IncludeSymbols { get; set; }
    public bool? PublishNuget { get; set; }

    /// <summary>Build and sign NuGet packages, verify them, and upload packages and a manifest to a draft GitHub release without a NuGet key.</summary>
    public bool? StageNuget { get; set; }
    public bool? PublishGitHub { get; set; }

    /// <summary>
    /// Saves the version numbers this build wrote into tracked files to Git after every publish step succeeds:
    /// <c>Off</c> (default), <c>Commit</c> or <c>Push</c>. Problems become a warning and never fail the build.
    /// Ignored when the project build runs inside a release that already owns this step.
    /// </summary>
    public ReleaseVersionCommitMode? CommitVersionChanges { get; set; }
    public bool? CreateReleaseZip { get; set; }
    public bool UseGitHubPackages { get; set; }
    public string? GitHubPackagesOwner { get; set; }
    public string? PublishSource { get; set; }
    public string? PublishApiKey { get; set; }
    public string? PublishApiKeyFilePath { get; set; }
    public string? PublishApiKeyEnvName { get; set; }
    public bool? SkipDuplicate { get; set; }
    public bool? PublishFailFast { get; set; }
    public string? CertificateThumbprint { get; set; }
    public string? CertificateStore { get; set; }
    public string? TimeStampServer { get; set; }
    public bool? SignAssemblies { get; set; }

    /// <summary>Optional HTTPS fallback for Windows Authenticode timestamp recovery.</summary>
    public string? TimestampFallbackUrl { get; set; }

    /// <summary>Absolute private local Windows directory for reusing verified assembly signatures across retries.</summary>
    public string? SigningCheckpointDirectory { get; set; }

    /// <summary>Maximum simultaneous assembly signing operations (1 to 32). Use 1 for hardware keys.</summary>
    public int? SignParallelism { get; set; }

    /// <summary>Maximum concurrent aligned NuGet version lookups (1-32, default 4).</summary>
    public int? VersionLookupParallelism { get; set; }

    /// <summary>Maximum concurrent project payload checks after MSBuild batch packing (1-32, default up to 8).</summary>
    public int? PackageValidationParallelism { get; set; }

    /// <summary>Maximum concurrent publishes for isolated tool runtimes (1-8, default 2 with at least four logical processors, otherwise 1).</summary>
    public int? ToolPublishParallelism { get; set; }

    /// <summary>Restore selected SDK projects together in MSBuild batch mode. Leave disabled for custom restore targets.</summary>
    public bool? GraphRestore { get; set; }

    /// <summary>Maximum concurrent independent remote NuGet uploads (1-32, default 4). Set to 1 for sequential uploads.</summary>
    public int? PublishParallelism { get; set; }
    public bool? SignDependencyAssemblies { get; set; }
    public bool? SignPackages { get; set; }
    public bool? OverwriteSignedAssemblies { get; set; }
    public bool? OverwriteSignedPackages { get; set; }
    public string? NugetCredentialUserName { get; set; }
    public string? NugetCredentialSecret { get; set; }
    public string? NugetCredentialSecretFilePath { get; set; }
    public string? NugetCredentialSecretEnvName { get; set; }
    public string? GitHubAccessToken { get; set; }
    public string? GitHubAccessTokenFilePath { get; set; }
    public string? GitHubAccessTokenEnvName { get; set; }
    public string? GitHubUsername { get; set; }
    public string? GitHubRepositoryName { get; set; }
    public bool GitHubIsPreRelease { get; set; }
    public bool GitHubIncludeProjectNameInTag { get; set; } = true;
    public bool GitHubGenerateReleaseNotes { get; set; }
    public string? GitHubReleaseName { get; set; }
    public string? GitHubTagName { get; set; }
    public string? GitHubTagTemplate { get; set; }
    public string? GitHubReleaseMode { get; set; }
    public string? GitHubPrimaryProject { get; set; }
    public string? GitHubTagConflictPolicy { get; set; }
}
