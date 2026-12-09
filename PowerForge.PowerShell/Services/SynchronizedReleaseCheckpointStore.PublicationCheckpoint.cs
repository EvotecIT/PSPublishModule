using System.Text.Json;
using System.Security.Cryptography;
using static PowerForge.ModulePipelineRunner;

namespace PowerForge;

internal static partial class SynchronizedReleaseCheckpointStore {
    // Persist only finalized output identity and selection, never publish configuration or credentials.
    // The release coordinator includes this file in the validation input checkpoint.
    internal static void SavePublicationCheckpoint(ModulePipelinePlan plan, ModulePipelineRunState state) {
        var build = state.RequireBuildResult();
        var paths = new[] { build.StagingPath }
            .Concat(state.ArtefactResults.SelectMany(EnumerateOwnedArtefactPaths))
            .Select(Path.GetFullPath).Distinct(PowerShellCompilationPathSafety.PathComparer).ToArray();
        var checkpoint = new ModulePublicationCheckpoint {
            ModuleName = plan.ModuleName, Version = plan.ResolvedVersion, PreRelease = plan.PreRelease,
            StagingPath = build.StagingPath, SourceCommitSha = plan.SourceCommitSha,
            SigningResult = state.SigningResult,
            CompilationContractSha256 = state.PowerShellCompilationReleaseContract?.Sha256,
            CompilationRequiredModules = state.PowerShellCompilationReleaseContract?.RequiredModules ?? [],
            CompilationExternalModules = state.PowerShellCompilationReleaseContract?.ExternalModuleDependencies ?? [],
            PayloadFiles = ArtefactBuilder.ResolveModulePackageSourceFiles(
                build.StagingPath, plan.Information, plan.Delivery, !state.PackageWithoutScriptFolders, build.FinalizedPayloadFiles),
            Artefacts = state.ArtefactResults.Select(artefact => new PublicationArtefactCheckpoint {
                Type = artefact.Type, Id = artefact.Id, OutputPath = artefact.OutputPath,
                Modules = artefact.Modules, CopiedItems = artefact.CopiedItems,
                EvidencePaths = artefact.EvidencePaths, EntryPointRelativePath = artefact.EntryPointRelativePath
            }).ToArray(),
            Paths = paths,
            Hashes = PowerForgeReleaseService.CaptureValidationIntegrity(paths, CancellationToken.None),
            UnixModes = state.FinalizedPackedArtefactUnixModes
                .Concat(state.FinalizedLooseArtefactDirectoryUnixModes)
                .ToDictionary(entry => entry.Key, entry => entry.Value, PowerShellCompilationPathSafety.PathComparer)
        };
        string path = ModuleBuildSpec.GetPublicationCheckpointPath(build.StagingPath);
        FileSystemPathSafety.RejectReparsePoints(path, Path.GetDirectoryName(path), "Module publication checkpoint");
        File.WriteAllText(path, JsonSerializer.Serialize(checkpoint));
    }

    internal static void ValidatePublicationCheckpointIntegrity(ModulePipelineRunState state) {
        if (state.PublicationIntegrity is { } checkpoint) {
            PowerForgeReleaseService.ValidateIntegrityUnchanged(checkpoint.Paths, checkpoint.Hashes, CancellationToken.None);
        }
        foreach (var entry in state.PublicationUnixModes) {
            if (ReadFinalizedArtefactUnixMode(entry.Key) != entry.Value) {
                ThrowFinalizedArtefactChanged(entry.Key, state.SigningResult is not null);
            }
        }
    }

    internal static ReleaseValidationIntegrityCheckpoint ValidateFinalizedRepositoryPayload(
        ModulePipelineRunState state, string uploadRoot) {
        ValidatePublicationCheckpointIntegrity(state);
        var build = state.RequireBuildResult();
        var original = state.PublicationIntegrity
            ?? throw new InvalidOperationException("Finalized publication requires an integrity checkpoint.");
        // Bind the copied upload inventory to the original validated hashes, never to a new snapshot.
        var expected = new Dictionary<string, string>(PowerShellCompilationPathSafety.PathComparer) {
            [uploadRoot] = "directory"
        };
        foreach (string file in build.FinalizedPayloadFiles
            ?? throw new InvalidOperationException("Finalized publication requires an explicit payload inventory.")) {
            string relative = PathNormalization.GetRelativePath(build.StagingPath, file);
            expected.Add(Path.GetFullPath(Path.Combine(uploadRoot, relative)), original.Hashes[file]);
        }
        var checkpoint = new ReleaseValidationIntegrityCheckpoint([uploadRoot], expected);
        PowerForgeReleaseService.ValidateIntegrityUnchanged(checkpoint.Paths, checkpoint.Hashes, CancellationToken.None);
        return checkpoint;
    }

    internal sealed class ModulePublicationCheckpoint {
        public string ModuleName { get; set; } = string.Empty;
        public string Version { get; set; } = string.Empty;
        public string? PreRelease { get; set; }
        public string StagingPath { get; set; } = string.Empty;
        public string? SourceCommitSha { get; set; }
        public ModuleSigningResult? SigningResult { get; set; }
        public string? CompilationContractSha256 { get; set; }
        public RequiredModuleReference[] CompilationRequiredModules { get; set; } = [];
        public string[] CompilationExternalModules { get; set; } = [];
        public string[] PayloadFiles { get; set; } = [];
        public PublicationArtefactCheckpoint[] Artefacts { get; set; } = [];
        public string[] Paths { get; set; } = [];
        public Dictionary<string, string> Hashes { get; set; } = new();
        public Dictionary<string, int> UnixModes { get; set; } = new();
    }

    internal sealed class PublicationArtefactCheckpoint {
        public ArtefactType Type { get; set; }
        public string? Id { get; set; }
        public string OutputPath { get; set; } = string.Empty;
        public ArtefactModuleEntry[] Modules { get; set; } = [];
        public ArtefactCopyEntry[] CopiedItems { get; set; } = [];
        public string[] EvidencePaths { get; set; } = [];
        public string? EntryPointRelativePath { get; set; }
    }
}
