using System.Text.Json;
using System.Security.Cryptography;

namespace PowerForge;

public sealed partial class ModulePipelineRunner {
    private ModulePipelineResult PublishFinalizedCheckpoint(
        ModulePipelineSpec spec, ModulePipelinePlan plan, ModulePipelineExecutionSession session,
        ModuleBuildPipeline pipeline, ModulePipelineRunState state) {
        if (plan.InstallEnabled || plan.ProjectBuilds.Length > 0 || plan.PackageBuilds.Length > 0) {
            throw new InvalidOperationException("Finalized module publication requires SkipInstall and IncludeProjectPackages=false; publish prerequisite packages through the release coordinator.");
        }
        string staging = Path.GetFullPath(plan.BuildSpec.StagingPath
            ?? throw new InvalidOperationException("Checkpoint publication requires an explicit StagingPath."));
        string path = ModuleBuildSpec.GetPublicationCheckpointPath(staging);
        FileSystemPathSafety.RequireRegularFile(path);
        byte[] checkpointBytes = File.ReadAllBytes(path);
        using var sha256 = SHA256.Create();
        string checkpointSha256 = BitConverter.ToString(sha256.ComputeHash(checkpointBytes)).Replace("-", string.Empty);
        if (!string.IsNullOrWhiteSpace(plan.BuildSpec.PublicationCheckpointSha256) &&
            !string.Equals(plan.BuildSpec.PublicationCheckpointSha256, checkpointSha256, StringComparison.OrdinalIgnoreCase)) {
            throw new InvalidOperationException($"Release validation changed a release input: '{path}'. Probes must leave release assets unchanged.");
        }
        var checkpoint = JsonSerializer.Deserialize<SynchronizedReleaseCheckpointStore.ModulePublicationCheckpoint>(checkpointBytes)
            ?? throw new InvalidOperationException("The finalized module publication checkpoint is empty.");
        if (!string.Equals(checkpoint.ModuleName, plan.ModuleName, StringComparison.Ordinal) ||
            !string.Equals(checkpoint.Version, plan.ResolvedVersion, StringComparison.Ordinal) ||
            !string.Equals(checkpoint.PreRelease, plan.PreRelease, StringComparison.Ordinal) ||
            !PowerShellCompilationPathSafety.PathComparer.Equals(checkpoint.StagingPath, staging) ||
            checkpoint.PayloadFiles.Length == 0 || !checkpoint.Paths.Contains(staging, PowerShellCompilationPathSafety.PathComparer) ||
            checkpoint.Hashes.Count == 0) {
            throw new InvalidOperationException("The finalized module publication checkpoint does not match the requested module output.");
        }

        // The enclosing release already checked this file. Include it in the local guard as well
        // so a module validation/action cannot rewrite it between restore and the upload callback.
        var publicationHashes = new Dictionary<string, string>(checkpoint.Hashes, PowerShellCompilationPathSafety.PathComparer) {
            [path] = checkpointSha256
        };
        state.PublicationIntegrity = new ReleaseValidationIntegrityCheckpoint(
            checkpoint.Paths.Append(path).ToArray(), publicationHashes);
        state.PublicationUnixModes = checkpoint.UnixModes;
        SynchronizedReleaseCheckpointStore.ValidatePublicationCheckpointIntegrity(state);
        state.Staged = pipeline.StageToStaging(plan.BuildSpec);
        state.StagingPathForCleanup = state.Staged.StagingPath;
        string manifest = Path.Combine(staging, plan.ModuleName + ".psd1");
        state.BuildResult = new ModuleBuildResult(staging, manifest, ModuleManifestExportReader.ReadExports(manifest),
            buildNotes: null, finalizedPayloadFiles: checkpoint.PayloadFiles);
        plan.SourceCommitSha = checkpoint.SourceCommitSha;
        state.SigningResult = checkpoint.SigningResult;
        if (plan.BuildSpec.PowerShellCompilation?.Enabled == true) {
            // Build and publication deliberately select different operations. Keep the original
            // build contract; Restore still checks its signed receipt, signer and exact inventory.
            state.PowerShellCompilationReleaseContract = new PowerShellModuleCompilationReleaseContract(
                checkpoint.CompilationContractSha256
                    ?? throw new InvalidOperationException("The finalized module checkpoint has no compilation contract."),
                checkpoint.ModuleName, checkpoint.Version, checkpoint.PreRelease?.Trim() ?? string.Empty,
                checkpoint.CompilationRequiredModules, checkpoint.CompilationExternalModules);
        }
        foreach (var artefact in checkpoint.Artefacts) {
            state.ArtefactResults.Add(new ArtefactBuildResult(artefact.Type, artefact.Id, artefact.OutputPath,
                artefact.Modules, artefact.CopiedItems, artefact.EvidencePaths, artefact.EntryPointRelativePath));
        }
        ExecuteCompilationPhase(plan, session, state, plan.RequiredModules, plan.ExternalModuleDependencies);
        CaptureAuthorizedProjectManifest(plan, state);
        RefreshFinalizedReleasePayloadIntegrity(plan, state);
        ExecuteValidationPhases(plan, session, state);
        ExecuteTestPhases(plan, session, state);
        ValidateRequestedReleaseVersion(plan, state);
        ExecuteActions(ModulePipelineActionStage.BeforePublish, plan, session, state);
        SynchronizedReleaseCheckpointStore.ValidatePublicationCheckpointIntegrity(state);
        ValidateDeliveredArtefactIntegrity(plan, state);
        ExecutePublishOperations(plan, session, state.RequireBuildResult(), state);
        ExecuteActions(ModulePipelineActionStage.AfterPublish, plan, session, state);
        SynchronizedReleaseCheckpointStore.ValidatePublicationCheckpointIntegrity(state);
        ValidateDeliveredArtefactIntegrity(plan, state);
        var result = BuildPipelineResult(spec, plan, state);
        TrySavePublishedVerificationReport(plan, result, state);
        return result;
    }
}
