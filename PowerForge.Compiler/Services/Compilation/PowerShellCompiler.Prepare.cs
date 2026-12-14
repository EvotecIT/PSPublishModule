namespace PowerForge;

public sealed partial class PowerShellCompiler
{
    /// <summary>Resolves source, target, and resource settings without producing an artifact.</summary>
    /// <remarks>The returned specification can be configured with build controls such as caching and signing.</remarks>
    public PowerShellCompilationBuildSpec Prepare(PowerShellCompilationRequest request,
        CancellationToken cancellationToken = default)
    {
        if (request is null) throw new ArgumentNullException(nameof(request));
        cancellationToken.ThrowIfCancellationRequested();
        var (_, spec, _) = Resolve(request);
        cancellationToken.ThrowIfCancellationRequested();
        return spec;
    }

    /// <summary>Builds an artifact using the specification's dependency approval policy.</summary>
    public PowerShellCompilationBuildResult Build(PowerShellCompilationBuildSpec spec,
        ILogger? logger = null, CancellationToken cancellationToken = default,
        IProgress<PowerShellCompilationProgress>? progress = null)
        => new PowerShellCompilationArtifactBuilder().Build(spec, logger, cancellationToken, progress);

    private static (PowerShellCompilationResolvedInput Input, PowerShellCompilationBuildSpec Spec,
        PowerShellCompilationTargetContract Target) Resolve(PowerShellCompilationRequest request)
    {
        var paths = PowerShellCompilationInputResolver.NormalizeRequestedPaths(request.Paths);
        var selected = request.Target is null ? null : PowerShellCompilationTargetContractService.Normalize(request.Target.Copy());
        var kind = selected?.ArtifactKind ?? request.Kind ??
            (!string.IsNullOrWhiteSpace(request.EntryPoint) ? PowerShellCompilationArtifactKind.Executable :
                paths.Length > 1 ? PowerShellCompilationArtifactKind.Library :
                PowerShellCompilationInputResolver.InferDefaultArtifactKind(paths[0]));
        var mode = selected?.Mode ?? request.Mode ?? PowerShellCompilationInputResolver.GetDefaultMode(kind, paths.Length > 1);
        var profileId = string.IsNullOrWhiteSpace(request.SemanticProfileId)
            ? null : PowerShellCompilationSemanticOracleCatalog.Get(request.SemanticProfileId!.Trim()).ProfileId;
        if (selected is not null)
            ValidateSelection(request, selected, profileId);
        profileId = selected?.SemanticProfileId ?? profileId ??
            PowerShellCompilationArtifactBuilder.GetDefaultBuildSemanticProfileId(mode, request.TargetFramework);

        var input = new PowerShellCompilationInputResolver(profileId).ResolveNormalizedPaths(paths, kind, mode,
            request.EntryPoint, request.ResourceMode == PowerShellCompilationResourceMode.CompleteModule &&
                                mode != PowerShellCompilationMode.Strict);
        var spec = CreateBuildSpec(input, request.OutputDirectory ?? PowerShellCompilationOutputPolicy.GetDefaultOutputDirectory(input),
            request.ArtifactName ?? input.ArtifactName);
        spec.TargetFramework = request.TargetFramework ?? PowerShellCompilationTargetFrameworkPolicy.Default;
        spec.RuntimeIdentifier = request.RuntimeIdentifier;
        spec.SelfContained = request.SelfContained ?? false;
        spec.SingleFile = request.SingleFile ?? true;
        spec.Optimization = request.Optimization ?? PowerShellCompilationExecutableOptimization.None;
        spec.SemanticProfileId = profileId;
        spec.TargetContract = selected;
        spec.RequiredTypedFunctions = PowerShellFunctionRequirements.Normalize(request.RequiredTypedFunctions);
        spec.BoundaryRuntimeProfile = request.BoundaryRuntimeProfile?.Copy();
        spec.ResourceMode = request.ResourceMode;
        spec.IncludeResource = request.IncludeResource?.ToArray() ?? Array.Empty<string>();
        spec.ExcludeResource = request.ExcludeResource?.ToArray() ?? Array.Empty<string>();
        var target = ResolveTarget(spec);
        PowerShellCompilationProfileRecommendationService.ValidateBoundaryProfile(target, spec.BoundaryRuntimeProfile);
        PowerShellCompilationArtifactBuilder.ValidateSpec(spec);
        return (input, spec, target);
    }

    // Project builds already resolved their source for the lock. Keep that
    // exact source set when applying project-specific build settings.
    internal static PowerShellCompilationBuildSpec CreateBuildSpec(PowerShellCompilationResolvedInput input,
        string outputDirectory, string artifactName)
        => new(input.SourcePath, outputDirectory,
            PowerShellCompilationArtifactName.Normalize(artifactName, nameof(artifactName)), input.Kind, input.Mode)
        {
            ResolvedSourceRoot = input.ModuleRoot,
            ModuleManifestPath = input.ModuleManifestPath,
            CompilationSourcePaths = input.CompilationSourceFiles,
            RuntimeSourcePaths = input.SourceFiles
        };

    private static void ValidateSelection(PowerShellCompilationRequest request, PowerShellCompilationTargetContract target,
        string? profileId)
    {
        var selfContained = target.Deployment is PowerShellCompilationDeploymentModel.SelfContained or
            PowerShellCompilationDeploymentModel.Trimmed or PowerShellCompilationDeploymentModel.NativeAot;
        var optimization = target.Deployment switch
        {
            PowerShellCompilationDeploymentModel.Trimmed => PowerShellCompilationExecutableOptimization.Trimmed,
            PowerShellCompilationDeploymentModel.NativeAot => PowerShellCompilationExecutableOptimization.NativeAot,
            _ => PowerShellCompilationExecutableOptimization.None
        };
        if ((request.Kind is { } kind && kind != target.ArtifactKind) ||
            (request.Mode is { } mode && mode != target.Mode) ||
            (profileId is not null && !string.Equals(profileId, target.SemanticProfileId, StringComparison.Ordinal)) ||
            (request.TargetFramework is { } framework && !string.Equals(framework.Trim(), target.TargetFramework, StringComparison.OrdinalIgnoreCase)) ||
            (request.RuntimeIdentifier is { } rid && !string.Equals(rid.Trim(), target.RuntimeIdentifier, StringComparison.OrdinalIgnoreCase)) ||
            (request.SelfContained is { } contained && contained != selfContained) ||
            (request.SingleFile is { } singleFile && singleFile != target.SingleFile) ||
            (request.Optimization is { } requestedOptimization && requestedOptimization != optimization))
            throw new ArgumentException("The explicit artifact settings conflict with the selected target.", nameof(request));
    }
}
