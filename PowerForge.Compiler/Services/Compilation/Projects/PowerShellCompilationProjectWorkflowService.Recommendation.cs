namespace PowerForge;

public sealed partial class PowerShellCompilationProjectWorkflowService
{
    private static void ApplyWorkloadProfile(
        PowerShellCompilationProjectManifestService.ProjectContext context,
        PowerShellCompilationProjectArtifact artifact,
        ValidatedProjectBuild build,
        PowerShellCompilationWorkloadProfile profile,
        PowerShellCompilationProfileRecommendation recommendation)
    {
        ValidateWorkloadProfile(artifact.Target, profile);
        var test = ReadTestEvidence(context, artifact, build);
        if (artifact.ModuleTest is { } acceptance)
            _ = ReadReviewedModuleAcceptance(context, acceptance);
        if (!string.Equals(profile.ArtifactSetSha256, test.ArtifactSetSha256, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(profile.TestEvidenceSha256, test.EvidenceSha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Workload profile does not match the verified artifact set and project test receipt.");

        recommendation.WorkloadProfile = profile;
        var (action, reason) = DecideQualifiedMode(artifact.Target, build.Manifest, profile);
        recommendation.Action = action;
        recommendation.Reasons = new[]
        {
            $"Workload '{profile.Workload}' used the verified artifact set and project test receipt for {profile.RuntimeIdentifier}.",
            reason
        };
    }

    private static void ValidateWorkloadProfile(
        PowerShellCompilationTargetContract target,
        PowerShellCompilationWorkloadProfile profile)
    {
        if (profile.SchemaVersion != 1 || string.IsNullOrWhiteSpace(profile.Workload) ||
            string.IsNullOrWhiteSpace(profile.RuntimeIdentifier) ||
            !string.Equals(profile.TargetContractSha256, target.ContractSha256, StringComparison.OrdinalIgnoreCase) ||
            (target.RuntimeIdentifier.Length > 0 && !target.RuntimeIdentifier.Equals(profile.RuntimeIdentifier, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("Workload profile must identify the exact selected target and measured runtime.");

        var legacy = target.SemanticProfileId == PowerShellCompilationSemanticOracleCatalog.WindowsPowerShell51ProfileId;
        var pinnedVersion = PowerShellCompilationSemanticHostArtifactPinCatalog.Get(target.SemanticProfileId).GetHostArtifact().HostVersion;
        var matchesHost = legacy
            ? profile.ReferenceHostVersions?.Any(value => Version.TryParse(value, out var version) &&
                version.Major == 5 && version.Minor == 1 && version.Build >= 0 && version.Revision >= 0) == true
            : profile.ReferenceHostVersions?.Contains(pinnedVersion, StringComparer.Ordinal) == true;
        if (!matchesHost)
        {
            var expected = legacy ? "the full installed Windows PowerShell 5.1 build version" : $"PowerShell {pinnedVersion}";
            throw new InvalidDataException($"Workload profile reference host evidence must include {expected}.");
        }
        if (profile.MatchedCases < 0 || profile.DifferentCases < 0 || profile.SkippedCases < 0 ||
            (long)profile.MatchedCases + profile.DifferentCases + profile.SkippedCases == 0 ||
            profile.RuntimeFreeCases < 0 || profile.RuntimeFreeCases > profile.MatchedCases ||
            profile.EmittedCases < 0 || profile.EmittedCases > profile.MatchedCases || profile.Timing is null ||
            profile.Timing.Any(static row => row is null ||
                !IsNonnegativeFinite(row.WarmThroughputLowerBound) ||
                !IsNonnegativeFinite(row.WarmAllocationRatio) ||
                !IsNonnegativeFinite(row.FirstStartP95Milliseconds) ||
                !IsNonnegativeFinite(row.FirstStartBudgetMilliseconds) || row.FirstStartBudgetMilliseconds == 0))
            throw new InvalidDataException("Workload profile has incomplete reference, case, or timing observations.");
    }

    private static bool IsNonnegativeFinite(double? value) => value is >= 0 and < double.PositiveInfinity;

    private static (string Action, string Reason) DecideQualifiedMode(
        PowerShellCompilationTargetContract target,
        PowerShellCompilationArtifactManifest manifest,
        PowerShellCompilationWorkloadProfile profile)
    {
        if (profile.MatchedCases == 0 || profile.DifferentCases > 0 || profile.SkippedCases > 0)
            return ("ResolveQualificationDifferences", "The declared source comparisons include skipped or differing cases.");

        if (target.Mode == PowerShellCompilationMode.Package)
            return ("UsePackage", "The tested package preserved the observed behavior through its PowerShell execution path.");

        if (target.Mode == PowerShellCompilationMode.Hybrid)
        {
            if (manifest.EmittedUnits == 0 || profile.EmittedCases == 0)
                return ("EvaluatePackage", "The declared entry path has no observed execution of an emitted CLR method.");
            if (profile.Timing.Length == 0)
                return ("MeasureHybrid", "The artifact matched the declared behavior. Compare the same entry path with source to establish throughput, startup, and allocations.");
            const double throughputFloor = 0.90d;
            const double allocationCeiling = 1.10d;
            var throughput = profile.Timing.Min(static row => row.WarmThroughputLowerBound.GetValueOrDefault());
            var allocations = profile.Timing.Max(static row => row.WarmAllocationRatio.GetValueOrDefault());
            var startup = profile.Timing.OrderByDescending(static row => row.FirstStartP95Milliseconds - row.FirstStartBudgetMilliseconds).First();
            var misses = new List<string>();
            if (throughput < throughputFloor)
                misses.Add(FormattableString.Invariant($"The warm throughput lower bound was {throughput}× source against a minimum of {throughputFloor}×."));
            if (allocations > allocationCeiling)
                misses.Add(FormattableString.Invariant($"Warm allocations were {allocations}× source against a maximum of {allocationCeiling}×."));
            if (startup.FirstStartP95Milliseconds > startup.FirstStartBudgetMilliseconds)
                misses.Add(FormattableString.Invariant($"First start p95 was {startup.FirstStartP95Milliseconds} ms against its {startup.FirstStartBudgetMilliseconds} ms budget."));
            if (misses.Count != 0)
                return ("EvaluatePackage", "Evaluate Package for this entry path. " + string.Join(" ", misses));
            return ("UseHybrid", "The compiled path matched the declared behavior and met the measured warm throughput, startup, and allocation budgets.");
        }

        // PowerShell always hosts a binary module's cmdlets. The dependency is a diagnostic
        // only for a target, such as a Strict executable, that declares no PowerShell runtime.
        if (manifest.RequiresPowerShellRuntime && target.RuntimeRequirement != PowerShellCompilationRuntimeRequirement.PowerShell)
            return ("ResolveDiagnostics", "The verified artifact declares a PowerShell runtime dependency.");
        if (target.ArtifactKind == PowerShellCompilationArtifactKind.BinaryModule)
            return ("UseStrictModule", "The Strict binary module matched the declared behavior. Import it in the PowerShell version its target declares.");
        if (target.Deployment != PowerShellCompilationDeploymentModel.NativeAot)
            return ("UseStrictManaged", "The Strict managed artifact matched the declared behavior. Deploy it with its declared .NET runtime requirements.");
        if (profile.RuntimeFreeCases != profile.MatchedCases)
            return ("VerifyRuntimeFreeDelivery", "Execute the declared cases on the exact native target without PowerShell or a shared .NET runtime.");
        return target.SupportLevel == "Supported"
            ? ("UseStrictNative", "The NativeAOT artifact matched the declared behavior and ran every case on its runtime-free target.")
            : ("ValidateExperimentalTarget", "The declared behavior passed on a runtime-free host. The target remains experimental.");
    }
}
