namespace PowerForge;

/// <summary>
/// State shared by the phases of one unified release execution.
/// </summary>
internal sealed class ReleaseExecutionContext
{
    internal string? ModuleSigningCheckpoint { get; set; }

    internal ReleaseExecutionContext(
        PowerForgeReleaseSpec spec,
        PowerForgeReleaseRequest request,
        PowerForgeReleaseService.TemporaryReleaseDirectory temporaryReleaseDirectory)
    {
        Spec = spec;
        Request = request;
        TemporaryReleaseDirectory = temporaryReleaseDirectory;
    }

    internal PowerForgeReleaseSpec Spec { get; }

    internal PowerForgeReleaseRequest Request { get; }

    internal PowerForgeReleaseService.TemporaryReleaseDirectory TemporaryReleaseDirectory { get; }

    internal PowerForgeReleaseResult Result { get; set; } = null!;

    internal string ConfigPath { get; set; } = string.Empty;

    internal string ExpectedLoadedConfigurationPath { get; set; } = string.Empty;

    internal string ConfigDirectory { get; set; } = string.Empty;

    internal bool RegistryPublishingSkippedForVerifiedGitHubRecovery { get; set; }

    internal bool ExplicitAppleAction { get; set; }

    internal HashSet<PowerForgeReleaseToolOutputKind> SelectedToolOutputs { get; set; } = null!;

    internal string[] SelectedTargets { get; set; } = Array.Empty<string>();

    internal bool RunModule { get; set; }

    internal bool RunPackages { get; set; }

    internal bool RunTools { get; set; }

    internal bool RunAppleApps { get; set; }

    internal bool RunWorkspaceValidation { get; set; }

    internal string[] AppleTargetMatches { get; set; } = Array.Empty<string>();

    internal string[] ToolTargetMatches { get; set; } = Array.Empty<string>();

    internal DotNetPublishSpec? DotNetSpecForTools { get; set; }

    internal string? DotNetSourcePathForTools { get; set; }

    internal string? PublicReleaseModuleDirectory { get; set; }

    internal bool PublishUnifiedGitHub { get; set; }

    internal bool WillRunTools { get; set; }

    internal bool WillRunAppleApps { get; set; }

    internal string? ConfigurationOverride { get; set; }

    internal string? AppleConfigurationOverride { get; set; }

    internal bool PublishVirusTotalMonitor { get; set; }

    internal string? VirusTotalApiKey { get; set; }

    internal bool CaptureModuleArtifactProvenance { get; set; }

    internal bool CoordinateModuleAndPackageVersions { get; set; }

    internal ModuleBuildHostBuildRequest? DeferredModulePublishRequest { get; set; }

    internal IReadOnlyDictionary<string, PowerForgeReleaseService.ModuleArtifactSnapshot>? ModuleArtifactBaseline { get; set; }

    internal PowerForgeToolReleasePlan? PreparedNativeToolPlan { get; set; }

    internal PowerForgeReleaseAssetEntry[] NativeArchives { get; set; } = Array.Empty<PowerForgeReleaseAssetEntry>();

    internal string? SharedReleaseVersion { get; set; }

    internal PowerForgeAppleReleasePlan? ApplePlan { get; set; }

    internal bool DeferConfiguredAppleMutation { get; set; }

    internal PowerForgeAppleAppReleaseResult[]? DeferredAppleCheckpointResults { get; set; }

    internal string? DeferredApplePlanSha256 { get; set; }

    internal bool DeferredAppleCheckpointStarted { get; set; }
}
