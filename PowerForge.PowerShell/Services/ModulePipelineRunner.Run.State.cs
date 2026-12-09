using System.Collections.Generic;

namespace PowerForge;

public sealed partial class ModulePipelineRunner
{
    internal sealed class ModulePipelineRunState
    {
        public ModulePipelineRunState(string? stagingPathForCleanup)
        {
            StagingPathForCleanup = stagingPathForCleanup;
        }

        public string? StagingPathForCleanup { get; set; }
        public Exception? PipelineFailure { get; set; }
        public ModuleDependencyInstallResult[] DependencyInstallResults { get; set; } = Array.Empty<ModuleDependencyInstallResult>();
        public ModuleBuildPipeline.StagingResult? Staged { get; set; }
        public ModuleBuildResult? BuildResult { get; set; }
        public ReleaseValidationIntegrityCheckpoint? PublicationIntegrity { get; set; }
        public Dictionary<string, int> PublicationUnixModes { get; set; } = new(PowerShellCompilationPathSafety.PathComparer);
        public PowerShellModuleCompilationResult? PowerShellCompilationResult { get; set; }
        public PowerShellModuleCompilationReleaseContract? PowerShellCompilationReleaseContract { get; set; }
        public MergeExecutionResult MergeExecution { get; set; } = MergeExecutionResult.None;
        public DocumentationBuildResult? DocumentationResult { get; set; }
        public FormatterResult[] FormattingStagingResults { get; set; } = Array.Empty<FormatterResult>();
        public FormatterResult[] FormattingProjectResults { get; set; } = Array.Empty<FormatterResult>();
        public ModuleSigningResult? SigningResult { get; set; }
        public ProjectConsistencyReport? FileConsistencyReport { get; set; }
        public CheckStatus? FileConsistencyStatus { get; set; }
        public ProjectConversionResult? FileConsistencyEncodingFix { get; set; }
        public ProjectConversionResult? FileConsistencyLineEndingFix { get; set; }
        public ProjectConsistencyReport? ProjectFileConsistencyReport { get; set; }
        public CheckStatus? ProjectFileConsistencyStatus { get; set; }
        public ProjectConversionResult? ProjectFileConsistencyEncodingFix { get; set; }
        public ProjectConversionResult? ProjectFileConsistencyLineEndingFix { get; set; }
        public PowerShellCompatibilityReport? CompatibilityReport { get; set; }
        public ModuleValidationReport? ValidationReport { get; set; }
        public ModuleTypeAcceleratorSurfaceReport? TypeAcceleratorSurfaceReport { get; set; }
        public BuildDiagnostic[] AutomaticBinaryConflictDiagnostics { get; set; } = Array.Empty<BuildDiagnostic>();
        public List<ArtefactBuildResult> ArtefactResults { get; } = new();
        public Dictionary<string, string> FinalizedPackedArtefactHashes { get; } = new(PowerShellCompilationPathSafety.PathComparer);
        public Dictionary<string, int> FinalizedPackedArtefactUnixModes { get; } = new(PowerShellCompilationPathSafety.PathComparer);
        public Dictionary<string, string[]> FinalizedLooseArtefactFileInventories { get; } = new(PowerShellCompilationPathSafety.PathComparer);
        public Dictionary<string, string[]> FinalizedLooseArtefactDirectoryInventories { get; } = new(PowerShellCompilationPathSafety.PathComparer);
        public Dictionary<string, int> FinalizedLooseArtefactDirectoryUnixModes { get; } = new(PowerShellCompilationPathSafety.PathComparer);
        public Dictionary<string, string> FinalizedModulePayloadHashes { get; } = new(PowerShellCompilationPathSafety.PathComparer);
        public List<ModulePublishResult> PublishResults { get; } = new();
        public Dictionary<string, PublishVerificationRequest[]> VerificationTargets { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<object, ProjectBuildHostExecutionResult> NuGetPublishResults { get; } = new();
        public List<ProjectBuildHostExecutionResult> ProjectBuildResults { get; } = new();
        public Dictionary<object, ProjectBuildHostExecutionResult> PackageBuildResultsBySegment { get; } = new();
        public List<ExternalAssetPreparationResult> ExternalAssetResults { get; } = new();
        public List<ReleaseVersionCandidate> ReleaseVersionCandidates { get; } = new();
        public string? CoordinatedVersionFloor { get; set; }
        public ModuleReleaseCoordinationResult? ReleaseCoordinationResult { get; set; }
        public SynchronizedReleaseCheckpointStore.SynchronizedReleaseCheckpoint? SynchronizedReleaseCheckpoint { get; set; }
        public ReleaseChangelog? ReleaseChangelog { get; set; }
        public string? CoordinatedReleaseLogPath { get; set; }
        public Exception? RecordedOperationFailure { get; set; }
        public HashSet<string> CoordinatedOperationsAttemptedThisRun { get; } = new(StringComparer.OrdinalIgnoreCase);
        public string? SynchronizedReleaseCheckpointPath { get; set; }
        public System.IO.FileStream? SynchronizedReleaseCheckpointLock { get; set; }
        public bool IsResumingSynchronizedRelease { get; set; }
        public int PlannedSynchronizedOperationCount { get; set; }
        public List<ModulePipelineActionResult> ActionResults { get; } = new();
        public List<XcodeProjectVersionUpdateResult> XcodeProjectVersionResults { get; } = new();
        public List<AppleAppReleasePreparationResult> AppleAppResults { get; } = new();
        public ModuleInstallerResult? InstallResult { get; set; }
        public string? ProjectManifestSyncMessage { get; set; }
        public string? AuthorizedProjectManifestSha256 { get; set; }
        public string? AuthorizedStagingManifestSha256 { get; set; }
        public bool PackageWithoutScriptFolders => !HasScriptsToProcess && HasMergedRootModule;

        public bool HasMergedRootModule =>
            PowerShellCompilationResult is not null
                ? !PowerShellCompilationResult.UsesPowerShellRuntimeFallback
                : MergeExecution.MergedModule ||
                  (MergeExecution.UsedExistingPsm1 && !MergeExecution.HasScriptSources);

        private bool HasScriptsToProcess => BuildResult is not null &&
            ModuleManifestValueReader.ReadTopLevelStringOrArray(
                BuildResult.ManifestPath,
                "ScriptsToProcess").Length > 0;

        public ModuleBuildResult RequireBuildResult()
            => BuildResult ?? throw new InvalidOperationException("Build result is not available for the current pipeline state.");

        public ModuleBuildPipeline.StagingResult RequireStaged()
            => Staged ?? throw new InvalidOperationException("Staging result is not available for the current pipeline state.");
    }

    internal sealed class ReleaseVersionCandidate
    {
        public ReleaseVersionCandidate(
            ReleaseVersionSource source,
            string label,
            string checkpointKey,
            bool explicitSource,
            ProjectBuildHostExecutionResult result)
        {
            Source = source;
            Label = label;
            CheckpointKey = checkpointKey;
            ExplicitSource = explicitSource;
            Result = result ?? throw new ArgumentNullException(nameof(result));
        }

        public ReleaseVersionSource Source { get; }
        public string Label { get; }
        public string CheckpointKey { get; }
        public bool ExplicitSource { get; }
        public ProjectBuildHostExecutionResult Result { get; }
    }
}
