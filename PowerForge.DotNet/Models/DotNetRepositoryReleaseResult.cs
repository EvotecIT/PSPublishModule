using System.Collections.Generic;

namespace PowerForge;

/// <summary>
/// Aggregate result for repository-wide .NET release operations.
/// </summary>
public sealed class DotNetRepositoryReleaseResult
{
    internal RepositoryTextFileUpdate[] PlannedVersionUpdates { get; set; } = Array.Empty<RepositoryTextFileUpdate>();

    /// <summary>Whether the workflow completed without fatal errors.</summary>
    public bool Success { get; set; } = true;

    /// <summary>Whether this result describes a preview rather than executed operations.</summary>
    public bool IsPlan { get; set; }

    // Hosts can time validation before the publisher selects a transport.
    internal NuGetPublicationMetrics? UploadMetrics { get; set; }

    /// <summary>Timings for scheduled NuGet publication. Ordered transports do not collect these metrics.</summary>
    public NuGetPublicationMetrics? NuGetPublication => UploadMetrics is { Limit: > 0 } measured ? measured : null;

    /// <summary>
    /// Full Git commit captured before build and version updates, or null for non-Git input.
    /// Describes source context; it does not attest that the working tree was clean.
    /// </summary>
    public string? SourceCommitSha { get; set; }

    /// <summary>Whether publish ordering must be validated from artifacts during execution.</summary>
    public bool PublishOrderDeferred { get; set; }

    /// <summary>Optional error message for fatal failures.</summary>
    public string? ErrorMessage { get; set; }

    /// <summary>Resolved version used for the release.</summary>
    public string? ResolvedVersion { get; set; }

    /// <summary>Resolved versions per project (project name -> version).</summary>
    public Dictionary<string, string> ResolvedVersionsByProject { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Project-level results.</summary>
    public List<DotNetRepositoryProjectResult> Projects { get; set; } = new();

    /// <summary>Packages pushed to the feed (if publishing).</summary>
    public List<string> PublishedPackages { get; } = new();

    /// <summary>Packages that were skipped during publish because they already existed in the feed.</summary>
    public List<string> SkippedDuplicatePackages { get; } = new();

    /// <summary>Packages that failed to publish.</summary>
    public List<string> FailedPackages { get; } = new();

    /// <summary>NuGet-compatible source used for package publishing, when publishing was executed.</summary>
    public string? PublishSource { get; set; }
}

/// <summary>
/// Per-project outcome for repository releases.
/// </summary>
public sealed class DotNetRepositoryProjectResult
{
    /// <summary>Project name (csproj file name without extension).</summary>
    public string ProjectName { get; set; } = string.Empty;

    /// <summary>Resolved csproj path.</summary>
    public string CsprojPath { get; set; } = string.Empty;

    /// <summary>Resolved NuGet package identifier.</summary>
    public string PackageId { get; set; } = string.Empty;

    /// <summary>Whether the project is considered packable.</summary>
    public bool IsPackable { get; set; }

    /// <summary>Previous version detected in the project file.</summary>
    public string? OldVersion { get; set; }

    /// <summary>New version applied to the project file.</summary>
    public string? NewVersion { get; set; }

    internal bool HasPendingVersionUpdate { get; set; }

    /// <summary>Packages produced for this project.</summary>
    public List<string> Packages { get; set; } = new();

    /// <summary>
    /// Runtime identifiers of a RID-specific .NET tool. Each one produces its own <c>{PackageId}.{rid}</c> package
    /// beside the <c>{PackageId}</c> package that points the .NET SDK at them. Empty for other projects.
    /// </summary>
    public List<string> ToolPackageRuntimeIdentifiers { get; set; } = new();

    /// <summary>Portable symbol packages produced for this project.</summary>
    public List<string> SymbolPackages { get; set; } = new();

    /// <summary>Release zip path (if created).</summary>
    public string? ReleaseZipPath { get; set; }

    /// <summary>Total time spent building packages and release archives for this project.</summary>
    public TimeSpan PackageBuildDuration { get; set; }

    /// <summary>Optional error message for the project.</summary>
    public string? ErrorMessage { get; set; }
}
