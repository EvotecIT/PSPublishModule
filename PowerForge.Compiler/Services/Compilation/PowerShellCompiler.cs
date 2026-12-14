using System.Runtime.InteropServices;

namespace PowerForge;

/// <summary>Checks, prepares, and builds PowerShell artifacts.</summary>
public sealed partial class PowerShellCompiler
{
    /// <summary>Gets the compiler's default executable RID for the current process.</summary>
    public static string GetDefaultExecutableRuntimeIdentifier()
        => PowerShellCompilationArtifactBuilder.GetDefaultRuntimeIdentifier(
            RuntimeInformation.IsOSPlatform(OSPlatform.Windows),
            RuntimeInformation.IsOSPlatform(OSPlatform.OSX),
            PowerShellCompilationArtifactBuilder.GetHostRuntimeIdentifier(),
            RuntimeInformation.ProcessArchitecture);

    /// <summary>Checks source and dependency eligibility for one exact selection without executing the source.</summary>
    public PowerShellCompilationCheckResult Check(PowerShellCompilationRequest request,
        CancellationToken cancellationToken = default, IProgress<PowerShellCompilationProgress>? progress = null)
    {
        if (request is null) throw new ArgumentNullException(nameof(request));
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            PowerShellCompilationProgress.Report(progress, PowerShellCompilationHostPhase.Resolving);
            cancellationToken.ThrowIfCancellationRequested();
            var (input, spec, target) = Resolve(request);
            PowerShellCompilationArtifactBuilder.GetValidatedRuntimeManifestHooks(spec);
            PowerShellCompilationOutputPolicy.EnsureDoesNotOverlapRecursiveLoaderRoot(spec.SourcePath, spec.OutputDirectory, input.SourceSnapshot);
            cancellationToken.ThrowIfCancellationRequested();
            var analyzer = new PowerShellCompilationAnalyzer(Array.Empty<PowerShellCompilationCommandProviderContract>(),
                target.SemanticProfileId);
            PowerShellCompilationProgress.Report(progress, PowerShellCompilationHostPhase.Analyzing);
            var plan = analyzer.Analyze(input, input.Mode, target.TargetFramework,
                spec.ResourceMode, spec.IncludeResource, spec.ExcludeResource, spec.OutputDirectory, target, null, null,
                cancellationToken: cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            PowerShellCompilationProgress.Report(progress, PowerShellCompilationHostPhase.Shaping);
            cancellationToken.ThrowIfCancellationRequested();
            var ledger = PowerShellCompilationExplainShaper.CreateLedger(input, plan, target.TargetFramework,
                Array.Empty<PowerShellCompilationCommandProviderContract>());
            var explanation = PowerShellCompilationExplanationService.CreateFinal(plan, ledger);
            cancellationToken.ThrowIfCancellationRequested();
            var lockGraph = plan.DependencyGraph!;
            var diagnostics = GetDiagnostics(input.ModuleRoot, explanation).ToList();
            foreach (var problem in PowerShellFunctionRequirements.FindProblems(spec.RequiredTypedFunctions, ledger))
                diagnostics.Add(Error("powershell.function.required", problem, input.SourcePath,
                    "Choose a unique function with a typed body or remove the requirement."));
            foreach (var conflict in lockGraph.Conflicts)
                diagnostics.Add(Error("powershell.dependency.conflict", conflict, input.SourcePath, "Resolve the conflicting dependency before checking again."));
            foreach (var cycle in lockGraph.Cycles)
                diagnostics.Add(Error("powershell.dependency.cycle", string.Join(" -> ", cycle), input.SourcePath, "Remove the static dependency cycle before checking again."));
            var canProceed = explanation.CanProceed && diagnostics.All(static item => item.Severity != PowerShellCompilationHostSeverity.Error);
            return new PowerShellCompilationCheckResult
            {
                ArtifactKind = input.Kind,
                SourcePath = input.SourcePath,
                SourceFiles = input.SourceFiles,
                ModuleSourceDirectory = input.Kind == PowerShellCompilationArtifactKind.BinaryModule ||
                    PowerShellCompilationDependencyPlanner.IsModuleInput(input.SourcePath, input.ModuleManifestPath)
                    ? input.ModuleRoot : null,
                Explanation = explanation,
                Recommendation = !canProceed && plan.CanProceed ? null :
                    new PowerShellCompilationProfileRecommendationService().Create(plan, target, spec.BoundaryRuntimeProfile),
                Dependencies = plan.Dependencies,
                Diagnostics = diagnostics.OrderBy(static diagnostic => diagnostic.FilePath, StringComparer.Ordinal)
                    .ThenBy(static diagnostic => diagnostic.Line).ThenBy(static diagnostic => diagnostic.Column).ToArray(),
                ProposedReview = canProceed
                    ? new PowerShellCompilationReview
                    {
                        SchemaVersion = spec.RequiredTypedFunctions.Length == 0 ? 1 : 2,
                        Target = target,
                        DependencyLock = lockGraph,
                        RequiredTypedFunctions = spec.RequiredTypedFunctions
                    }
                    : null
            };
        }
        catch (PowerShellCompilationPrerequisiteException error)
        {
            return new PowerShellCompilationCheckResult
            {
                Diagnostics = new[] { PrerequisiteDiagnostic(error) }
            };
        }
        catch (Exception error) when (IsInputFailure(error))
        {
            var location = PowerShellCompilationSourceFailure.GetDiagnostic(error);
            return new PowerShellCompilationCheckResult
            {
                Diagnostics = new[] { Error("powershell.check.input", error.Message, location?.FilePath ?? request.Paths.FirstOrDefault() ?? string.Empty,
                    "Check the source path, mode, and target options.", location?.Line ?? 0, location?.Column ?? 0) }
            };
        }
    }

    /// <summary>Builds with the selected target and explicitly confirmed dependency graph.</summary>
    public PowerShellCompilationBuildResult BuildReviewed(PowerShellCompilationBuildSpec spec,
        PowerShellCompilationReview review, ILogger? logger = null, CancellationToken cancellationToken = default,
        IProgress<PowerShellCompilationProgress>? progress = null)
    {
        if (spec is null) throw new ArgumentNullException(nameof(spec));
        if (review is null) throw new ArgumentNullException(nameof(review));
        cancellationToken.ThrowIfCancellationRequested();
        if (!review.IsSupported || review.Target is null || review.DependencyLock is null ||
            spec.AllowUnreviewedDependencyResolution || spec.ExpectedDependencyLock is not null)
            return Refuse(PowerShellCompilationFailureStage.Dependency, "Use one confirmed dependency review from Check.");
        if (spec.ProviderPackages.Length > 0 || spec.CommandProviders.Length > 0 ||
            spec.ExpectedProviderLock is not null || spec.AllowUnreviewedProviderResolution)
            return Refuse(PowerShellCompilationFailureStage.Dependency, "Check does not review custom command providers. Use the provider and dependency lock build options.");
        try
        {
            spec = spec.Copy();
            spec.RequiredTypedFunctions = PowerShellFunctionRequirements.Normalize(spec.RequiredTypedFunctions);
            if (!spec.RequiredTypedFunctions.SequenceEqual(PowerShellFunctionRequirements.Normalize(review.RequiredTypedFunctions),
                StringComparer.OrdinalIgnoreCase))
                return Refuse(PowerShellCompilationFailureStage.Input, "Required typed functions changed. Run Check again.");
            var target = ResolveTarget(spec);
            var approved = PowerShellCompilationTargetContractService.Normalize(review.Target.Copy());
            if (!string.Equals(target.ContractSha256, approved.ContractSha256, StringComparison.OrdinalIgnoreCase))
                return Refuse(PowerShellCompilationFailureStage.Dependency, "The selected target differs from the reviewed target. Run Check again for this selection.");

            if (spec.TargetContract is not null)
                spec.TargetContract = target;
            spec.ExpectedDependencyLock = review.DependencyLock;
            return new PowerShellCompilationArtifactBuilder().Build(spec, logger, cancellationToken, progress,
                approvedDependencyHash: review.DependencyLock.LockSha256);
        }
        catch (Exception error) when (IsInputFailure(error))
        {
            return Refuse(PowerShellCompilationFailureStage.Input, error.Message);
        }
    }

    /// <summary>Checks the selected SDK and the framework metadata required by a requested target.</summary>
    public PowerShellCompilationEnvironmentResult CheckEnvironment(PowerShellCompilationTargetContract? target = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (target is not null)
        {
            try
            {
                var spec = new PowerShellCompilationBuildSpec("check.ps1", ".", "Check",
                    target.ArtifactKind, target.Mode) { TargetContract = target };
                target = ResolveTarget(spec);
            }
            catch (Exception error) when (IsInputFailure(error))
            {
                return new PowerShellCompilationEnvironmentResult
                {
                    Diagnostics = new[] { Error("powershell.doctor.target", error.Message, string.Empty,
                        "Select a supported compilation target.") }
                };
            }
        }

        if (target?.Deployment == PowerShellCompilationDeploymentModel.NativeAot &&
            !IsNativeAotHost(target.OperatingSystem))
        {
            return new PowerShellCompilationEnvironmentResult
            {
                Diagnostics = new[]
                {
                    Error("powershell.doctor.nativeToolchain",
                        $"NativeAOT target '{target.RuntimeIdentifier}' needs a build host on '{target.OperatingSystem}'.",
                        string.Empty, "Build on the target operating system or select a managed deployment.")
                }
            };
        }

        PowerShellCompilationSdkSelection? sdk = null;
        try
        {
            sdk = PowerShellCompilationToolchainFingerprint.DiscoverSelectedSdk(cancellationToken);
            var framework = target?.TargetFramework ?? PowerShellCompilationTargetFrameworkPolicy.Default;
            if (PowerShellCompilationTargetFrameworkPolicy.IsModern(framework))
            {
                var referenceVersion = PowerShellCompilationToolchainFingerprint.ResolveReferencePackVersion(framework, sdk);
                var dotnetRoot = Directory.GetParent(Directory.GetParent(sdk.RootPath)!.FullName)!.FullName;
                var references = Path.Combine(dotnetRoot, "packs", "Microsoft.NETCore.App.Ref", referenceVersion, "ref", framework);
                if (!File.Exists(Path.Combine(references, "System.Runtime.dll")))
                    throw new PowerShellCompilationPrerequisiteException("referencePack",
                        $"The selected SDK's reference pack 'Microsoft.NETCore.App.Ref/{referenceVersion}' is missing in '{dotnetRoot}'.",
                        "Repair or reinstall the selected .NET SDK. A runtime-only installation does not include reference assemblies.");
                if (target?.Deployment is PowerShellCompilationDeploymentModel.SelfContained or
                    PowerShellCompilationDeploymentModel.Trimmed or PowerShellCompilationDeploymentModel.NativeAot)
                    _ = PowerShellCompilationDependencyGraphBuilder.ResolveRuntimePack(
                        framework, target.RuntimeIdentifier, packageRoot: null,
                        PowerShellCompilationToolchainFingerprint.ResolveRuntimePackVersion(framework, sdk));
            }
            else if (PowerShellGeneratedTypePolicy.GetReferenceAssemblyPaths(framework).Length == 0)
                throw PowerShellGeneratedTypePolicy.MissingReferencePack(framework);
            if (target?.Deployment == PowerShellCompilationDeploymentModel.NativeAot &&
                target.RuntimeIdentifier.StartsWith("osx-", StringComparison.Ordinal) &&
                RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
            {
                var clang = new ProcessRunner().RunAsync(new ProcessRunRequest("/usr/bin/xcrun", Directory.GetCurrentDirectory(),
                    new[] { "--find", "clang" }, TimeSpan.FromSeconds(10)), cancellationToken).GetAwaiter().GetResult();
                if (!clang.Succeeded || string.IsNullOrWhiteSpace(clang.StdOut))
                    throw new PowerShellCompilationPrerequisiteException("nativeToolchain", "Apple clang could not be located.",
                        "Run 'xcode-select --install' to install the Xcode command-line tools, then recheck the target.");
            }
            cancellationToken.ThrowIfCancellationRequested();
            return new PowerShellCompilationEnvironmentResult { DotNetSdkVersion = sdk.Version, DotNetSdkPath = sdk.RootPath };
        }
        catch (PowerShellCompilationPrerequisiteException error)
        {
            return new PowerShellCompilationEnvironmentResult
            {
                DotNetSdkVersion = sdk?.Version,
                DotNetSdkPath = sdk?.RootPath,
                Diagnostics = new[] { PrerequisiteDiagnostic(error) }
            };
        }
        catch (Exception error) when (IsInputFailure(error))
        {
            return new PowerShellCompilationEnvironmentResult
            {
                DotNetSdkVersion = sdk?.Version,
                DotNetSdkPath = sdk?.RootPath,
                Diagnostics = new[] { Error("powershell.doctor.sdk", error.Message, string.Empty,
                    "Install a .NET SDK that supports the selected target and is allowed by global.json.") }
            };
        }
    }

    private static bool IsNativeAotHost(string operatingSystem) => operatingSystem switch
    {
        "win" => RuntimeInformation.IsOSPlatform(OSPlatform.Windows),
        "linux" => RuntimeInformation.IsOSPlatform(OSPlatform.Linux),
        "osx" => RuntimeInformation.IsOSPlatform(OSPlatform.OSX),
        _ => false
    };

    private static PowerShellCompilationHostDiagnostic PrerequisiteDiagnostic(PowerShellCompilationPrerequisiteException error)
        => Error("powershell.doctor." + error.Prerequisite, error.Message, string.Empty, error.Fix);

    private static PowerShellCompilationTargetContract ResolveTarget(PowerShellCompilationBuildSpec spec)
    {
        PowerShellCompilationArtifactBuilder.ApplyExplicitTargetContract(spec);
        PowerShellCompilationArtifactBuilder.ValidateTargetOptions(spec);
        var rid = PowerShellCompilationArtifactBuilder.ResolveRuntimeIdentifier(spec);
        if (!string.IsNullOrWhiteSpace(rid))
            spec.RuntimeIdentifier = rid;
        return PowerShellCompilationTargetContractService.Normalize(
            PowerShellCompilationArtifactBuilder.ResolveTargetContract(spec, rid));
    }

    private static IEnumerable<PowerShellCompilationHostDiagnostic> GetDiagnostics(
        string root, PowerShellCompilationExplanation explanation)
    {
        foreach (var file in explanation.Files)
        {
            var path = Path.Combine(root, file.RelativePath);
            foreach (var cause in file.Causes)
                yield return Describe(cause, path, PowerShellCompilationHostSeverity.Error);
            foreach (var unit in file.Units)
            foreach (var cause in unit.Causes)
                yield return Describe(cause, path, unit.Rejected
                    ? PowerShellCompilationHostSeverity.Error
                    : PowerShellCompilationHostSeverity.Warning);
        }

        foreach (var dependency in explanation.DependencyCauses)
            yield return Error("powershell.dependency.missing", dependency.Message, dependency.RelativePath,
                "Provide the required input and check the build again.");
    }

    private static PowerShellCompilationHostDiagnostic Describe(PowerShellCompilationExplanationDiagnostic cause, string path,
        PowerShellCompilationHostSeverity severity)
        => new()
        {
            Severity = severity, Code = cause.Code, FeatureId = cause.FeatureId, Message = cause.Message,
            FilePath = path, Line = cause.Line, Column = cause.Column,
            Fix = PowerShellCompilationHostDiagnosticCatalog.GetFix(cause.Code)
        };

    private static PowerShellCompilationHostDiagnostic Error(string featureId, string message, string path, string fix,
        int line = 0, int column = 0)
        => new()
        {
            Severity = PowerShellCompilationHostSeverity.Error, Code = PowerShellCompilationDiagnosticCode.InputError,
            FeatureId = featureId, Message = message, FilePath = path, Fix = fix, Line = line, Column = column
        };

    private static bool IsInputFailure(Exception error)
        => error is ArgumentException or InvalidDataException or IOException or UnauthorizedAccessException or InvalidOperationException or KeyNotFoundException;

    private static PowerShellCompilationBuildResult Refuse(PowerShellCompilationFailureStage stage, string message)
        => new()
        {
            Error = message,
            Failure = new PowerShellCompilationFailure { Stage = stage, Summary = message, Reason = "ReviewedBuildRejected" }
        };
}
