using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;

namespace PowerForge;

public sealed partial class ModulePipelineRunner
{
    private IReadOnlyList<string> FinalizeSignedPackedArtefact(
        ModulePipelinePlan plan,
        ModulePipelineRunState state,
        PackedArtefactFinalizationContext context)
    {
        if (context.ArtefactType == ArtefactType.Script || context.ArtefactType == ArtefactType.ScriptPacked)
            return FinalizeSignedScriptArtefact(plan, state, context);

        if (context.ArtefactType == ArtefactType.Unpacked)
            return FinalizeSignedUnpackedArtefact(plan, state, context);

        return FinalizeSignedModuleLayout(plan, state, context);
    }

    private IReadOnlyList<string> FinalizeSignedModuleLayout(
        ModulePipelinePlan plan,
        ModulePipelineRunState state,
        PackedArtefactFinalizationContext context)
    {
        PreparePackedReleaseProtection(plan, state, context);
        ValidateDeliveredBinaryDependencies(plan, context.MainModulePath, context.ManifestPath);
        SigningOptionsConfiguration signing = CloneSigningOptions(plan.Signing) ?? throw new InvalidOperationException(
            "Signing is enabled but no signing options were provided.");
        signing.DependencyRoots = context.DependencyRoots;
        string[] loadedContentFiles = ResolveManifestLoadedSigningFiles(context.RootPath, context.ManifestPath);
        string sourceAttestationPath = Path.Combine(
            context.MainModulePath,
            PowerForgeModuleSourceAttestationWriter.FileName);
        string projectManifestPath = Path.Combine(plan.ProjectRoot, plan.ModuleName + ".psd1");
        if (plan.GenerateReleaseProvenance)
        {
            if (string.IsNullOrWhiteSpace(plan.SourceRevision) ||
                plan.SourceDirty ||
                string.IsNullOrWhiteSpace(plan.SourceRepositoryUrl))
            {
                throw new InvalidOperationException(
                    "Signed GitHub module release provenance was not resolved from a clean source checkout.");
            }

            string? authorizedProjectManifestSha256 = state.AuthorizedProjectManifestSha256;
            string? authorizedStagingManifestSha256 = state.AuthorizedStagingManifestSha256;
            if (string.IsNullOrWhiteSpace(authorizedProjectManifestSha256) ||
                string.IsNullOrWhiteSpace(authorizedStagingManifestSha256) ||
                !File.Exists(projectManifestPath) ||
                (File.GetAttributes(projectManifestPath) & FileAttributes.ReparsePoint) != 0 ||
                !string.Equals(ComputeFileSha256(projectManifestPath), authorizedProjectManifestSha256, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(ComputeFileSha256(context.ManifestPath), authorizedStagingManifestSha256, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(
                    "The generated project manifest changed after its pipeline-owned synchronization or does not match the final packed module manifest.");
            }

            PowerForgeModuleSourceAttestationWriter.WriteReleaseProvenance(
                context.ManifestPath,
                context.ModuleName,
                context.Version,
                plan.SourceRepositoryUrl!,
                plan.SourceRevision!,
                sourceDirty: false);
        }
        string[] packageFiles = (context.FinalizationFilePaths ?? Directory.EnumerateFiles(context.RootPath, "*", SearchOption.AllDirectories).ToArray())
            .Select(Path.GetFullPath)
            .Where(path => IncludeFinalizedFile(path, context, plan))
            .Except(loadedContentFiles, StringComparer.OrdinalIgnoreCase)
            .Except(signing.IncludeInternals == true || plan.Delivery?.Sign == true
                    ? Array.Empty<string>() : context.PromotedDeliveryFilePaths,
                PathComparison.FileSystemAware)
            .ToArray();
        string[] includePatterns = BuildSigningIncludePatterns(signing);
        string[] excludeSubstrings = BuildSigningExcludeSubstrings(
            signing,
            plan.Delivery,
            excludeBundledRequiredModules: false);
        ModuleSigningResult signingResult = _hostedOperations.SignModuleOutput(
            context.ModuleName,
            context.RootPath,
            packageFiles,
            includePatterns,
            excludeSubstrings,
            signing);
        if (loadedContentFiles.Length > 0)
        {
            ModuleSigningResult loadedContentResult = SignManifestLoadedContent(
                context.ModuleName,
                context.RootPath,
                loadedContentFiles,
                signing);
            signingResult = AggregateSigningResults(signingResult, loadedContentResult);
        }

        var externalEvidence = new List<string>();
        if (File.Exists(sourceAttestationPath))
        {
            PowerForgeModuleSourceAttestationWriter.BindSigningInventory(
                context.ManifestPath,
                context.RootPath,
                signingResult);
            SigningOptionsConfiguration attestationSigning = CloneSigningOptions(signing)
                ?? throw new InvalidOperationException("Signing options could not be cloned.");
            attestationSigning.OverwriteSigned = true;
            ModuleSigningResult attestationSigningResult = _hostedOperations.SignModuleOutput(
                context.ModuleName,
                context.RootPath,
                new[] { sourceAttestationPath },
                new[] { "*.psd1" },
                Array.Empty<string>(),
                attestationSigning);
            string normalizedAttestation = Path.GetFullPath(sourceAttestationPath);
            if (attestationSigningResult.Failed > 0 ||
                !(attestationSigningResult.VerifiedFilePaths ?? Array.Empty<string>())
                    .Select(Path.GetFullPath)
                    .Contains(normalizedAttestation, StringComparer.OrdinalIgnoreCase) ||
                !string.Equals(
                    NormalizeOptionalThumbprint(signingResult.CertificateThumbprint),
                    NormalizeOptionalThumbprint(attestationSigningResult.CertificateThumbprint),
                    StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(
                    "The signed module source attestation could not be rebound to the packed signing inventory.");
            }

            string evidencePath = context.PendingOutputPath + ".signing.json";
            externalEvidence.Add(PowerForgeModuleSigningEvidenceWriter.WriteFromSignedSourceAttestation(
                evidencePath,
                context.RootPath,
                context.ModuleName,
                context.Version,
                context.ManifestPath,
                signingResult));
        }

        _ = PowerShellModuleCompilationIntegrator.FinalizeDeliveredCanonicalManifest(
            context.MainModulePath,
            context.ModuleName,
            signingResult,
            signing);
        ValidateDeliveredBinaryDependencies(plan, context.MainModulePath, context.ManifestPath);
        state.SigningResult = AggregateSigningResults(state.SigningResult, signingResult);
        return externalEvidence;
    }

    private IReadOnlyList<string> FinalizeSignedScriptArtefact(
        ModulePipelinePlan plan,
        ModulePipelineRunState state,
        PackedArtefactFinalizationContext context)
    {
        PreparePackedReleaseProtection(plan, state, context);
        ValidateDeliveredBinaryDependencies(plan, context.MainModulePath, state.RequireBuildResult().ManifestPath);
        SigningOptionsConfiguration signing = CloneSigningOptions(plan.Signing) ?? throw new InvalidOperationException(
            "Signing is enabled but no signing options were provided.");
        signing.DependencyRoots = context.DependencyRoots;
        string rootPath = Path.GetFullPath(context.RootPath);
        string entryPointPath = Path.GetFullPath(context.EntryPointPath);
        if (!File.Exists(entryPointPath) || !ModulePipelinePaths.IsSameOrChildPath(rootPath, entryPointPath))
        {
            throw new InvalidOperationException(
                "The finalized script entry point must exist inside the completed script artefact layout before signing.");
        }

        ArtefactBuilder.ValidateDirectoryTreeContainsNoReparsePoints(rootPath);
        string[] packageFiles = (context.FinalizationFilePaths ?? Directory.EnumerateFiles(rootPath, "*", SearchOption.AllDirectories).ToArray())
            .Select(Path.GetFullPath)
            .Where(path => IncludeFinalizedFile(path, context, plan))
            .ToArray();
        ModuleSigningResult signingResult = _hostedOperations.SignModuleOutput(
            context.ModuleName,
            rootPath,
            packageFiles,
            BuildSigningIncludePatterns(signing),
            BuildSigningExcludeSubstrings(signing, plan.Delivery, excludeBundledRequiredModules: false),
            signing);
        string[] verifiedPaths = (signingResult.VerifiedFilePaths ?? Array.Empty<string>())
            .Where(static path => !string.IsNullOrWhiteSpace(path))
            .Select(Path.GetFullPath)
            .ToArray();
        if (signingResult.Failed > 0 ||
            !verifiedPaths.Contains(entryPointPath, PowerShellCompilationPathSafety.PathComparer))
        {
            throw new InvalidOperationException(
                $"The finalized script entry point was not successfully signed: '{entryPointPath}'.");
        }

        ValidateDeliveredBinaryDependencies(plan, context.MainModulePath, state.RequireBuildResult().ManifestPath);
        state.SigningResult = AggregateSigningResults(state.SigningResult, signingResult);
        return Array.Empty<string>();
    }

    private static void CaptureAuthorizedProjectManifest(
        ModulePipelinePlan plan,
        ModulePipelineRunState state)
    {
        if (!plan.GenerateReleaseProvenance)
            return;

        string projectManifestPath = Path.Combine(plan.ProjectRoot, plan.ModuleName + ".psd1");
        string stagingManifestPath = state.RequireBuildResult().ManifestPath;
        if (!File.Exists(projectManifestPath) ||
            (File.GetAttributes(projectManifestPath) & FileAttributes.ReparsePoint) != 0 ||
            !File.Exists(stagingManifestPath) ||
            (File.GetAttributes(stagingManifestPath) & FileAttributes.ReparsePoint) != 0)
        {
            throw new InvalidOperationException(
                "The pipeline-owned manifest synchronization did not produce regular project and staging manifest files.");
        }

        state.AuthorizedProjectManifestSha256 = ComputeFileSha256(projectManifestPath);
        state.AuthorizedStagingManifestSha256 = ComputeFileSha256(stagingManifestPath);
    }

    private static string ComputeFileSha256(string path)
    {
        using FileStream input = File.OpenRead(path);
        using SHA256 hash = SHA256.Create();
        return BitConverter.ToString(hash.ComputeHash(input)).Replace("-", string.Empty);
    }

    private IReadOnlyList<string> FinalizeUnsignedPackedArtefact(
        ModulePipelinePlan plan,
        ModulePipelineRunState state,
        PackedArtefactFinalizationContext context)
    {
        PreparePackedReleaseProtection(plan, state, context);
        if (context.ArtefactType == ArtefactType.Script || context.ArtefactType == ArtefactType.ScriptPacked)
        {
            ValidateDeliveredBinaryDependencies(plan, context.MainModulePath, state.RequireBuildResult().ManifestPath);
            return Array.Empty<string>();
        }

        ValidateDeliveredBinaryDependencies(plan, context.MainModulePath, context.ManifestPath);
        _ = PowerShellModuleCompilationIntegrator.FinalizeDeliveredCanonicalManifest(
            context.MainModulePath,
            context.ModuleName,
            signingResult: null,
            signing: plan.Signing);
        ValidateDeliveredBinaryDependencies(plan, context.MainModulePath, context.ManifestPath);
        return Array.Empty<string>();
    }

    private static bool IncludeFinalizedFile(string path, PackedArtefactFinalizationContext context, ModulePipelinePlan plan)
    {
        if (File.Exists(path)) return true;
        // PreparePackedReleaseProtection deliberately removes stale provenance.
        if (!plan.GenerateReleaseProvenance &&
            (PathComparison.FileSystemAware.Equals(path, Path.Combine(context.MainModulePath, PowerForgeModuleSourceAttestationWriter.FileName)) ||
             PathComparison.FileSystemAware.Equals(path, Path.Combine(context.MainModulePath, PublishedRegistryProvenanceValidator.ModuleProvenanceFileName))))
            return false;
        throw new FileNotFoundException("File disappeared from the finalized signing inventory.", path);
    }

    private static void PreparePackedReleaseProtection(
        ModulePipelinePlan plan,
        ModulePipelineRunState state,
        PackedArtefactFinalizationContext context)
    {
        if (!plan.GenerateReleaseProvenance)
        {
            DeleteDisabledReleaseProvenance(Path.Combine(
                context.MainModulePath,
                PowerForgeModuleSourceAttestationWriter.FileName));
            DeleteDisabledReleaseProvenance(Path.Combine(
                context.MainModulePath,
                PublishedRegistryProvenanceValidator.ModuleProvenanceFileName));
        }
        if (!plan.RequireReleaseSourceUnchanged)
            return;

        string projectManifestPath = Path.Combine(plan.ProjectRoot, plan.ModuleName + ".psd1");
        string[] generatedOutputs = state.ArtefactResults
            .SelectMany(static result =>
                new[] { result.OutputPath }.Concat(result.EvidencePaths ?? Array.Empty<string>()))
            .Concat(new[]
            {
                context.RootPath,
                context.OutputPath,
                context.PendingOutputPath,
                plan.BuildSpec.StagingPath ?? string.Empty
            })
            .ToArray();
        ValidateReleaseSourceUnchanged(
            plan,
            generatedOutputs,
            File.Exists(projectManifestPath) ? new[] { projectManifestPath } : Array.Empty<string>());
    }

    private static void DeleteDisabledReleaseProvenance(string path)
    {
        if (!File.Exists(path))
            return;
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidOperationException("Disabled release provenance resolved to a reparse point inside package staging.");
        File.Delete(path);
    }

    private static ModuleSigningResult AggregateSigningResults(
        ModuleSigningResult? existing,
        ModuleSigningResult current)
    {
        if (existing is null)
            return current;
        string? existingThumbprint = NormalizeOptionalThumbprint(existing.CertificateThumbprint);
        string? currentThumbprint = NormalizeOptionalThumbprint(current.CertificateThumbprint);
        if (existingThumbprint is not null && currentThumbprint is not null &&
            !string.Equals(existingThumbprint, currentThumbprint, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Packed artefact signing results used different certificates.");

        return new ModuleSigningResult
        {
            TotalMatched = existing.TotalMatched + current.TotalMatched,
            TotalAfterExclude = existing.TotalAfterExclude + current.TotalAfterExclude,
            AlreadySignedByThisCert = existing.AlreadySignedByThisCert + current.AlreadySignedByThisCert,
            AlreadySignedOther = existing.AlreadySignedOther + current.AlreadySignedOther,
            Attempted = existing.Attempted + current.Attempted,
            NotAttempted = existing.NotAttempted + current.NotAttempted,
            SignedNew = existing.SignedNew + current.SignedNew,
            Resigned = existing.Resigned + current.Resigned,
            Failed = existing.Failed + current.Failed,
            PrecheckFailure = existing.PrecheckFailure + current.PrecheckFailure,
            UnknownError = existing.UnknownError + current.UnknownError,
            SigningException = existing.SigningException + current.SigningException,
            CertificateThumbprint = existingThumbprint ?? currentThumbprint,
            FailedFiles = Concat(existing.FailedFiles, current.FailedFiles),
            FailedFilePaths = Concat(existing.FailedFilePaths, current.FailedFilePaths),
            PreservedDependencyPaths = Concat(existing.PreservedDependencyPaths, current.PreservedDependencyPaths),
            VerifiedFilePaths = Concat(existing.VerifiedFilePaths, current.VerifiedFilePaths),
            PreservedThirdPartySignatures = (existing.PreservedThirdPartySignatures ?? Array.Empty<ModuleSigningPreservedSignature>())
                .Concat(current.PreservedThirdPartySignatures ?? Array.Empty<ModuleSigningPreservedSignature>())
                .ToArray()
        };
    }

    private static string[] Concat(string[]? existing, string[]? current)
        => (existing ?? Array.Empty<string>()).Concat(current ?? Array.Empty<string>()).ToArray();

    internal static ModuleSigningResult? CreateDeliveredSigningResult(
        ModuleSigningResult? signingResult,
        string signedSourceRoot,
        string deliveredRoot,
        IEnumerable<string>? replacedSourcePaths = null,
        IEnumerable<string>? expectedSourcePaths = null)
    {
        if (signingResult is null || !signingResult.Success ||
            signingResult.VerifiedFilePaths is not { Length: > 0 })
            return null;

        var sourceRoot = Path.GetFullPath(signedSourceRoot)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var sourcePrefix = sourceRoot + Path.DirectorySeparatorChar;
        var targetRoot = Path.GetFullPath(deliveredRoot);
        var replaced = (replacedSourcePaths ?? Array.Empty<string>())
            .Where(static path => !string.IsNullOrWhiteSpace(path))
            .Select(Path.GetFullPath)
            .ToHashSet(PowerShellCompilationPathSafety.PathComparer);
        var verifiedDeliveredPaths = new List<string>();
        var verifiedSourcePaths = signingResult.VerifiedFilePaths
            .Where(static path => !string.IsNullOrWhiteSpace(path))
            .Select(Path.GetFullPath)
            .Where(sourcePath => sourcePath.StartsWith(
                sourcePrefix,
                PowerShellCompilationPathSafety.GetPathComparison(sourcePrefix)))
            .Distinct(PowerShellCompilationPathSafety.PathComparer)
            .ToArray();
        var requireCompleteDelivery = expectedSourcePaths is not null;
        var sourcePathsToMap = expectedSourcePaths is null
            ? verifiedSourcePaths
            : expectedSourcePaths
                .Where(static path => !string.IsNullOrWhiteSpace(path))
                .Select(Path.GetFullPath)
                .ToArray();
        if (requireCompleteDelivery && sourcePathsToMap.Any(path =>
                !verifiedSourcePaths.Contains(path, PowerShellCompilationPathSafety.PathComparer)))
        {
            throw new InvalidOperationException(
                "Expected delivered signing evidence was not present in the verified source signing result.");
        }

        foreach (var sourcePath in sourcePathsToMap
            .Where(sourcePath => !replaced.Contains(sourcePath))
            .Distinct(PowerShellCompilationPathSafety.PathComparer))
        {
            var relativePath = PathNormalization.GetRelativePath(sourceRoot, sourcePath);
            var targetPath = Path.GetFullPath(Path.Combine(targetRoot, relativePath));
            PowerShellCompilationPathSafety.EnsureContained(
                targetRoot,
                targetPath,
                $"Delivered signing evidence path '{relativePath}' escapes the installed module root.");
            if (!File.Exists(sourcePath))
            {
                if (requireCompleteDelivery)
                {
                    throw new InvalidOperationException(
                        $"Signed source payload is missing before delivery validation: '{sourcePath}'.");
                }
                continue;
            }

            if (!File.Exists(targetPath))
            {
                if (requireCompleteDelivery)
                {
                    throw new InvalidOperationException(
                        $"Signed payload was not delivered to the expected path: '{targetPath}'.");
                }
                continue;
            }

            if (!string.Equals(ComputeFileSha256(sourcePath), ComputeFileSha256(targetPath), StringComparison.OrdinalIgnoreCase))
            {
                if (requireCompleteDelivery)
                {
                    throw new InvalidOperationException(
                        $"Signed payload was not delivered byte-for-byte: '{targetPath}'.");
                }
                continue;
            }

            verifiedDeliveredPaths.Add(targetPath);
        }

        if (verifiedDeliveredPaths.Count == 0) return null;
        return new ModuleSigningResult
        {
            TotalMatched = verifiedDeliveredPaths.Count,
            TotalAfterExclude = verifiedDeliveredPaths.Count,
            AlreadySignedByThisCert = verifiedDeliveredPaths.Count,
            CertificateThumbprint = signingResult.CertificateThumbprint,
            VerifiedFilePaths = verifiedDeliveredPaths
                .Distinct(PowerShellCompilationPathSafety.PathComparer)
                .OrderBy(static path => path, StringComparer.Ordinal)
                .ToArray()
        };
    }

    private static string? NormalizeOptionalThumbprint(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value!.Trim().Replace(" ", string.Empty);
}
