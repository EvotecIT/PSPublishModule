namespace PowerForge;

/// <summary>
/// Host-facing request for executing or planning a project build using a <c>project.build.json</c> file.
/// </summary>
public sealed class ProjectBuildHostRequest
{
    internal IProjectBuildProgressReporter? Progress { get; set; }
    internal Action? RemotePublishAttempted { get; set; }
    // Only the release owner may opt a whole-inventory check into joint launch admission.
    internal bool ShareReleaseValidation { get; set; }
    internal NuGetPublicationMetrics? ReleaseValidationMetrics { get; set; }
    internal Action<DotNetRepositoryReleaseSpec>? BuildSpecPrepared { get; set; }
    internal bool CoordinatedReleaseCheckpointActive { get; set; }
    internal string? ReleaseVersionFloor { get; set; }
    internal string? ReleaseVersionFloorProject { get; set; }
    /// <summary>Build the requested artifacts but retain publication for the outer release validation gate.</summary>
    internal bool DeferPublishing { get; set; }
    /// <summary>Publish this completed checkpoint without planning, versioning, or rebuilding.</summary>
    internal ProjectBuildHostExecutionResult? PublicationCheckpoint { get; set; }
    internal PowerForgeReleaseAssetEntry[] PublicationAssets { get; set; } = Array.Empty<PowerForgeReleaseAssetEntry>();
    /// <summary>Requires every checkpoint publication input to resolve to the validated staging set.</summary>
    internal bool RequireStagedPublicationAssets { get; set; } = true;

    /// <summary>
    /// Cancels active project build and package child processes.
    /// </summary>
    public CancellationToken CancellationToken { get; set; }

    /// <summary>
    /// Path to the <c>project.build.json</c> configuration file.
    /// </summary>
    public string ConfigPath { get; set; } = string.Empty;

    /// <summary>
    /// Optional path where the generated plan JSON should be written.
    /// </summary>
    public string? PlanOutputPath { get; set; }

    /// <summary>
    /// When true, executes the real build path after the planning pass.
    /// When false, only the what-if/plan pass runs.
    /// </summary>
    public bool ExecuteBuild { get; set; }

    /// <summary>
    /// Optional override for plan-only mode.
    /// </summary>
    public bool? PlanOnly { get; set; }

    /// <summary>
    /// Optional override for version updates.
    /// </summary>
    public bool? UpdateVersions { get; set; }

    /// <summary>
    /// Optional override for building/packing projects.
    /// </summary>
    public bool? Build { get; set; }

    /// <summary>
    /// Optional override for NuGet publishing.
    /// </summary>
    public bool? PublishNuget { get; set; }

    /// <summary>Stage signed NuGet assets in a draft GitHub release instead of pushing to NuGet.</summary>
    public bool? StageNuget { get; set; }

    /// <summary>
    /// Optional override for GitHub release publishing.
    /// </summary>
    public bool? PublishGitHub { get; set; }
}
