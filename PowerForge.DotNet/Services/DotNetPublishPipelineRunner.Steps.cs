using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using System.Text.Json;

namespace PowerForge;

public sealed partial class DotNetPublishPipelineRunner
{
    private void Restore(DotNetPublishPlan plan, string? runtime)
    {
        var workDir = plan.ProjectRoot;

        if (!string.IsNullOrWhiteSpace(runtime))
        {
            var runtimeValue = runtime!;
            var restoreRequests = new HashSet<(string ProjectPath, string Framework)>();
            foreach (var target in plan.Targets ?? Array.Empty<DotNetPublishTargetPlan>())
            {
                var combinations = (target.Combinations ?? Array.Empty<DotNetPublishTargetCombination>())
                    .Where(combination => string.Equals(combination.Runtime, runtimeValue, StringComparison.OrdinalIgnoreCase))
                    .ToArray();
                if (combinations.Length == 0)
                {
                    restoreRequests.Add((target.ProjectPath, string.Empty));
                    continue;
                }

                foreach (var framework in combinations.Select(combination => combination.Framework).Distinct(StringComparer.OrdinalIgnoreCase))
                    restoreRequests.Add((target.ProjectPath, framework ?? string.Empty));
            }

            foreach (var request in restoreRequests)
            {
                var framework = request.Framework;
                var label = string.IsNullOrWhiteSpace(framework) ? runtimeValue : $"{runtimeValue}, {framework}";
                _logger.Info($"Restore ({label}) -> {request.ProjectPath}");

                var restoreArguments = BuildRestoreArguments(plan, request.ProjectPath, runtimeValue, framework);
                KeepNativeAotInProject(restoreArguments, plan, request.ProjectPath, framework);
                _processExecutor.RunDotnet(workDir, restoreArguments, plan.EnvironmentVariables);
            }

            return;
        }

        var props = BuildMsBuildPropertyArgs(plan.MsBuildProperties);
        if (!string.IsNullOrWhiteSpace(plan.SolutionPath))
        {
            _logger.Info($"Restore -> {plan.SolutionPath}");
            _processExecutor.RunDotnet(workDir, new[] { "restore", plan.SolutionPath!, "--nologo" }.Concat(props).ToArray(), plan.EnvironmentVariables);
            return;
        }

        foreach (var p in plan.Targets.Select(t => t.ProjectPath).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            _logger.Info($"Restore -> {p}");
            _processExecutor.RunDotnet(workDir, new[] { "restore", p, "--nologo" }.Concat(props).ToArray(), plan.EnvironmentVariables);
        }
    }

    internal static Dictionary<string, string> BuildRestoreMsBuildProperties(
        DotNetPublishPlan plan,
        string projectPath,
        string runtime,
        string? framework = null)
    {
        if (plan is null) throw new ArgumentNullException(nameof(plan));

        var merged = new Dictionary<string, string>(plan.MsBuildProperties, StringComparer.OrdinalIgnoreCase);
        foreach (var target in plan.Targets ?? Array.Empty<DotNetPublishTargetPlan>())
        {
            if (!string.Equals(target.ProjectPath, projectPath, StringComparison.OrdinalIgnoreCase))
                continue;

            var restoreCombinations = target.RestoreCombinations is { Length: > 0 }
                ? target.RestoreCombinations
                : target.Combinations ?? Array.Empty<DotNetPublishTargetCombination>();
            var styles = restoreCombinations
                .Where(combination => string.Equals(combination.Runtime, runtime, StringComparison.OrdinalIgnoreCase))
                .Where(combination => string.IsNullOrWhiteSpace(framework)
                    || string.Equals(combination.Framework, framework, StringComparison.OrdinalIgnoreCase))
                .Select(combination => combination.Style)
                .Distinct()
                .ToArray();

            foreach (var style in styles)
            {
                foreach (var property in BuildPublishMsBuildProperties(plan, target, style))
                    merged[property.Key] = property.Value;

                if (IsPortableStyle(style))
                {
                    if (!merged.ContainsKey("SelfContained"))
                        merged["SelfContained"] = "true";
                    if (!merged.ContainsKey("PublishSingleFile"))
                        merged["PublishSingleFile"] = "true";
                    if (!merged.ContainsKey("IncludeNativeLibrariesForSelfExtract"))
                        merged["IncludeNativeLibrariesForSelfExtract"] = "true";
                    if (!merged.ContainsKey("PortableTrim"))
                        merged["PortableTrim"] = (style == DotNetPublishStyle.PortableSize).ToString().ToLowerInvariant();
                    if (!merged.ContainsKey("PortableTrimMode"))
                        merged["PortableTrimMode"] = style == DotNetPublishStyle.PortableSize ? "full" : "partial";
                    if (target.Publish.ReadyToRun.HasValue && !merged.ContainsKey("PublishReadyToRun"))
                        merged["PublishReadyToRun"] = target.Publish.ReadyToRun.Value.ToString().ToLowerInvariant();
                }

                if (style == DotNetPublishStyle.SelfContained)
                {
                    if (!merged.ContainsKey("SelfContained"))
                        merged["SelfContained"] = "true";
                    // Keep restore on the single-file superset so one committed lock can serve
                    // both portable single-file and multi-file self-contained release lanes.
                    // Build and publish still force PublishSingleFile=false for this style.
                    if (!merged.ContainsKey("PublishSingleFile"))
                        merged["PublishSingleFile"] = "true";
                    if (target.Publish.ReadyToRun.HasValue && !merged.ContainsKey("PublishReadyToRun"))
                        merged["PublishReadyToRun"] = target.Publish.ReadyToRun.Value.ToString().ToLowerInvariant();
                }

                if (style == DotNetPublishStyle.AotSpeed || style == DotNetPublishStyle.AotSize)
                {
                    if (!merged.ContainsKey("SelfContained"))
                        merged["SelfContained"] = "true";
                    if (!merged.ContainsKey("PublishAot"))
                        merged["PublishAot"] = "true";
                }
            }
        }

        return merged;
    }

    internal static List<string> BuildRestoreArguments(
        DotNetPublishPlan plan,
        string projectPath,
        string runtime,
        string? framework = null)
    {
        if (plan is null) throw new ArgumentNullException(nameof(plan));

        var args = new List<string> { "restore", projectPath, "--nologo" };
        Dictionary<string, string> properties = BuildRestoreMsBuildProperties(
            plan,
            projectPath,
            runtime,
            framework);
        bool hasExplicitRuntimeIdentifiers = properties.TryGetValue(
            "RuntimeIdentifiers",
            out string? configuredRuntimeIdentifiers) &&
            !string.IsNullOrWhiteSpace(configuredRuntimeIdentifiers);
        if (hasExplicitRuntimeIdentifiers)
        {
            properties.Remove("RuntimeIdentifiers");
            string[] configuredRuntimes = configuredRuntimeIdentifiers!
                .Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(value => value.Trim())
                .Where(value => value.Length > 0)
                .ToArray();
            args.Add($"/p:RuntimeIdentifiers={MsBuildCommandLine.BuildListPropertyValue(configuredRuntimes)}");
        }
        else
        {
            var runtimeIdentifiers = BuildRestoreRuntimeIdentifiers(plan, projectPath, runtime, framework);
            if (runtimeIdentifiers.Length <= 1)
                args.AddRange(new[] { "-r", runtime });
            else
                args.Add($"/p:RuntimeIdentifiers={MsBuildCommandLine.BuildListPropertyValue(runtimeIdentifiers)}");
        }
        args.Add("--disable-build-servers");
        args.AddRange(BuildMsBuildPropertyArgs(properties));
        return args;
    }

    internal static string[] BuildRestoreRuntimeIdentifiers(
        DotNetPublishPlan plan,
        string projectPath,
        string runtime,
        string? framework = null)
    {
        if (plan is null) throw new ArgumentNullException(nameof(plan));

        var baselineProperties = BuildRestoreMsBuildProperties(plan, projectPath, runtime, framework);
        var runtimes = (plan.Targets ?? Array.Empty<DotNetPublishTargetPlan>())
            .Where(target => string.Equals(target.ProjectPath, projectPath, StringComparison.OrdinalIgnoreCase))
            .SelectMany(target => target.RestoreCombinations is { Length: > 0 }
                ? target.RestoreCombinations
                : target.Combinations ?? Array.Empty<DotNetPublishTargetCombination>())
            .Where(combination => string.IsNullOrWhiteSpace(framework)
                || string.Equals(combination.Framework, framework, StringComparison.OrdinalIgnoreCase))
            .Select(combination => combination.Runtime)
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(candidate => RestorePropertiesEquivalent(
                baselineProperties,
                BuildRestoreMsBuildProperties(plan, projectPath, candidate!, framework)))
            .OrderBy(value => value, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        if (runtimes.Length == 0 && !string.IsNullOrWhiteSpace(runtime))
            return new[] { runtime };

        return runtimes;
    }

    private static bool RestorePropertiesEquivalent(
        IReadOnlyDictionary<string, string> left,
        IReadOnlyDictionary<string, string> right)
    {
        if (left.Count != right.Count)
            return false;

        foreach (var property in left)
        {
            if (!right.TryGetValue(property.Key, out var value))
                return false;
            if (!string.Equals(property.Value, value, StringComparison.Ordinal))
                return false;
        }

        return true;
    }

    private static bool IsPortableStyle(DotNetPublishStyle style)
    {
        return style == DotNetPublishStyle.Portable
            || style == DotNetPublishStyle.PortableCompat
            || style == DotNetPublishStyle.PortableSize;
    }

    private void Clean(DotNetPublishPlan plan)
    {
        var workDir = plan.ProjectRoot;
        if (!string.IsNullOrWhiteSpace(plan.SolutionPath))
        {
            _logger.Info($"Clean -> {plan.SolutionPath}");
            _processExecutor.RunDotnet(workDir, new[] { "clean", plan.SolutionPath!, "-c", plan.Configuration, "--nologo" }, plan.EnvironmentVariables);
            return;
        }

        foreach (var p in plan.Targets.Select(t => t.ProjectPath).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            _logger.Info($"Clean -> {p}");
            _processExecutor.RunDotnet(workDir, new[] { "clean", p, "-c", plan.Configuration, "--nologo" }, plan.EnvironmentVariables);
        }
    }

    private void Build(DotNetPublishPlan plan, DotNetPublishStep step)
    {
        if (!string.IsNullOrWhiteSpace(step.TargetName))
        {
            BuildTargetCombination(plan, step);
            return;
        }

        BuildGlobal(plan, step.Runtime);
    }

    private void BuildTargetCombination(DotNetPublishPlan plan, DotNetPublishStep step)
    {
        var target = (plan.Targets ?? Array.Empty<DotNetPublishTargetPlan>())
            .FirstOrDefault(candidate => string.Equals(candidate.Name, step.TargetName, StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException($"Build target not found: {step.TargetName}");
        var framework = step.Framework ?? string.Empty;
        var runtime = step.Runtime ?? string.Empty;
        var style = step.Style ?? target.Publish.Style;

        if (TargetUsesPublishMsiVersionProperties(plan, target.Name, framework, runtime, style))
        {
            _logger.Info($"Build skipped for {target.Name} ({framework}, {runtime}, {style}) because publish builds an isolated versioned MSI payload.");
            return;
        }

        _logger.Info($"Build {target.Name} ({framework}, {runtime}, {style}) -> {target.ProjectPath}");
        var buildArguments = BuildPreBuildArguments(plan, target, framework, runtime, style);
        KeepNativeAotInProject(buildArguments, plan, target, framework, runtime, style);
        _processExecutor.RunDotnet(plan.ProjectRoot, buildArguments, plan.EnvironmentVariables);
    }

    private void BuildGlobal(DotNetPublishPlan plan, string? runtime)
    {
        var workDir = plan.ProjectRoot;
        foreach (var path in GetGlobalBuildPaths(plan, runtime))
        {
            var label = string.IsNullOrWhiteSpace(runtime) ? string.Empty : $" ({runtime})";
            _logger.Info($"Build{label} -> {path}");

            var args = BuildGlobalBuildArguments(plan, path, runtime);
            _processExecutor.RunDotnet(workDir, args, plan.EnvironmentVariables);
        }
    }

    internal static List<string> BuildGlobalBuildArguments(DotNetPublishPlan plan, string path, string? runtime)
    {
        if (plan is null) throw new ArgumentNullException(nameof(plan));
        var args = new List<string> { "build", path, "-c", plan.Configuration, "--nologo", "--disable-build-servers" };
        if (!string.IsNullOrWhiteSpace(runtime)) args.AddRange(new[] { "-r", runtime! });
        if (plan.Restore || plan.SkipRestoreRequested) args.Add("--no-restore");
        args.AddRange(BuildMsBuildPropertyArgs(plan.MsBuildProperties));
        return args;
    }

    internal static string[] GetGlobalBuildPaths(DotNetPublishPlan plan, string? runtime)
    {
        if (plan is null) throw new ArgumentNullException(nameof(plan));

        if (string.IsNullOrWhiteSpace(runtime) && !string.IsNullOrWhiteSpace(plan.SolutionPath))
            return new[] { plan.SolutionPath! };

        return (plan.Targets ?? Array.Empty<DotNetPublishTargetPlan>())
            .Select(target => target.ProjectPath)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    internal static List<string> BuildPreBuildArguments(
        DotNetPublishPlan plan,
        DotNetPublishTargetPlan target,
        string framework,
        string runtime,
        DotNetPublishStyle style)
    {
        if (plan is null) throw new ArgumentNullException(nameof(plan));
        if (target is null) throw new ArgumentNullException(nameof(target));

        var args = new List<string>
        {
            "build",
            target.ProjectPath,
            "-c",
            plan.Configuration,
            "--nologo",
            "--disable-build-servers",
            "--no-incremental",
            "-t:Build;ComputeFilesToPublish"
        };
        if (!string.IsNullOrWhiteSpace(framework)) args.AddRange(new[] { "-f", framework });
        if (!string.IsNullOrWhiteSpace(runtime)) args.AddRange(new[] { "-r", runtime });
        if (plan.Restore || plan.SkipRestoreRequested) args.Add("--no-restore");
        AppendPublishStyleArgs(args, target.Publish, style);
        var properties = BuildPublishMsBuildProperties(plan, target, framework, runtime, style);
        ApplyCurrentWorkingTreeRevision(properties, plan);
        args.AddRange(BuildMsBuildPropertyArgs(properties));
        return args;
    }

    private static string FirstText(params string?[] values) =>
        values.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value))?.Trim()
        ?? throw new InvalidOperationException("Portable executable identity metadata is missing.");

    internal DotNetPublishSignOptions ResolvePortableInventorySigningOptions(
        IReadOnlyList<string> signedFilePaths,
        DotNetPublishSignOptions configured)
    {
        DotNetPublishReleaseArtifactVerifier.AuthenticodeResult[] signatures = signedFilePaths
            .Select(_readAuthenticodeSignature)
            .ToArray();
        if (signatures.Length == 0 || signatures.Any(signature => !signature.IsValid))
            throw new InvalidOperationException("Portable inventory signing requires valid Authenticode publisher signatures.");
        DotNetPublishSignOptions resolved = DotNetPublishSigningProfileResolver.CloneSignOptions(configured)
            ?? throw new InvalidOperationException("Portable inventory signing configuration is missing.");
        if (resolved.Provider == DotNetPublishSigningProvider.AzureArtifactSigning)
        {
            string expectedSubject = string.IsNullOrWhiteSpace(resolved.SubjectName)
                ? throw new InvalidOperationException(
                    "Azure portable inventory signing requires a configured publisher subject.")
                : resolved.SubjectName!;
            if (signatures.Any(signature =>
                    !SigningEvidence.CertificateSubjectsEqual(signature.Subject, expectedSubject)))
            {
                throw new InvalidOperationException(
                    "Azure portable inventory signing requires every payload signature to match the configured publisher subject.");
            }
            if (signatures.Any(signature => string.IsNullOrWhiteSpace(
                    SigningEvidence.NormalizeThumbprint(signature.Thumbprint))))
            {
                throw new InvalidOperationException("Portable inventory signing requires complete Authenticode publisher evidence.");
            }
            resolved.Thumbprint = null;
        }
        else
        {
            string[] thumbprints = signatures
                .Select(signature => SigningEvidence.NormalizeThumbprint(signature.Thumbprint))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
            if (thumbprints.Length != 1 || string.IsNullOrWhiteSpace(thumbprints[0]))
                throw new InvalidOperationException("Portable inventory signing requires one common Authenticode publisher certificate.");
            resolved.Thumbprint = thumbprints[0];
            resolved.SubjectName = null;
        }
        return resolved;
    }

    // NoBuildInPublish is a default preference; it is effective only in an explicit build mode.
    private static bool UsesExplicitNoBuildPublish(DotNetPublishPlan plan)
        => plan.NoBuildInPublish &&
           (plan.UseControlledSourceProvenance || plan.SkipBuildRequested || plan.SeparateBuildRequested);

    internal static List<string> BuildPublishArguments(
        DotNetPublishPlan plan,
        DotNetPublishTargetPlan target,
        string framework,
        string runtime,
        DotNetPublishStyle style,
        string outputDir,
        string? reservationOwner = null,
        string? noBuildInputTargetsPath = null)
    {
        if (plan is null) throw new ArgumentNullException(nameof(plan));
        if (target is null) throw new ArgumentNullException(nameof(target));

        var publishArgs = new List<string>
        {
            "publish",
            target.ProjectPath,
            "-c", plan.Configuration,
            "--nologo",
            "--disable-build-servers",
            "-f", framework,
            "--output", outputDir
        };

        if (!string.IsNullOrWhiteSpace(runtime))
        {
            publishArgs.Add("--runtime");
            publishArgs.Add(runtime);
        }

        if (plan.NoRestoreInPublish) publishArgs.Add("--no-restore");
        // Normal publishing rebuilds by default. Explicit skip-build and the
        // project DSL's separate-build mode preserve their no-build contract.
        if (UsesExplicitNoBuildPublish(plan) &&
            !TargetUsesPublishMsiVersionProperties(plan, target.Name, framework, runtime, style))
            publishArgs.Add("--no-build");

        AppendPublishStyleArgs(publishArgs, target.Publish, style);
        Dictionary<string, string> properties = BuildPublishMsBuildPropertiesForRun(
            plan,
            target,
            framework,
            runtime,
            style,
            reservationOwner);
        if (!string.IsNullOrWhiteSpace(noBuildInputTargetsPath))
            properties["CustomAfterMicrosoftCommonTargets"] = noBuildInputTargetsPath!;
        publishArgs.AddRange(BuildMsBuildPropertyArgs(properties));
        return publishArgs;
    }

    internal static Dictionary<string, string> BuildPublishMsBuildProperties(
        DotNetPublishPlan plan,
        DotNetPublishTargetPlan target,
        DotNetPublishStyle style)
        => BuildPublishMsBuildProperties(plan, target, target.Publish.Framework, string.Empty, style);

    internal static Dictionary<string, string> BuildPublishMsBuildProperties(
        DotNetPublishPlan plan,
        DotNetPublishTargetPlan target,
        string framework,
        string runtime,
        DotNetPublishStyle style)
    {
        if (plan is null) throw new ArgumentNullException(nameof(plan));
        if (target is null) throw new ArgumentNullException(nameof(target));

        var merged = new Dictionary<string, string>(plan.MsBuildProperties, StringComparer.OrdinalIgnoreCase);

        if (target.Publish.MsBuildProperties is not null)
        {
            foreach (var kv in target.Publish.MsBuildProperties)
                merged[kv.Key] = kv.Value;
        }

        if (target.Publish.StyleOverrides is not null
            && target.Publish.StyleOverrides.TryGetValue(style.ToString(), out var styleOverride)
            && styleOverride?.MsBuildProperties is not null)
        {
            foreach (var kv in styleOverride.MsBuildProperties)
                merged[kv.Key] = kv.Value;
        }

        // A RuntimeIdentifiers list from any configuration layer is a restore graph declaration.
        // Concrete build and publish steps already carry one explicit RuntimeIdentifier and must
        // not request every restore-only runtime pack again (notably for platform-specific desktop
        // frameworks). Apply this after target/style overrides so they cannot reintroduce it.
        if (!string.IsNullOrWhiteSpace(runtime))
            merged.Remove("RuntimeIdentifiers");

        if (!string.IsNullOrWhiteSpace(plan.SourceRevision))
        {
            // Command-line global properties ensure the publisher-signed ProductVersion carries the exact source object ID.
            merged["SourceRevisionId"] = plan.SourceRevision;
            merged["IncludeSourceRevisionInInformationalVersion"] = "true";
        }

        // Release builds must use stable source identities across the primary
        // checkout and the independent controlled rebuild. This also keeps
        // SourceLink content deterministic when those checkouts have different
        // physical paths (as they do on macOS and hosted runners).
        merged["ContinuousIntegrationBuild"] = "true";
        if (!target.Publish.KeepSymbols)
        {
            // Avalonia and other post-processors can otherwise retain the
            // checkout-specific PDB path in the release assembly even when the
            // portable symbol itself is excluded from the package.
            merged["DebugType"] = "None";
            merged["DebugSymbols"] = "false";
        }

        ApplyPublishMsiVersionProperties(merged, plan, target.Name, framework, runtime, style);
        return merged;
    }

    private static Dictionary<string, string> BuildPublishMsBuildPropertiesForRun(
        DotNetPublishPlan plan,
        DotNetPublishTargetPlan target,
        string framework,
        string runtime,
        DotNetPublishStyle style,
        string? reservationOwner)
    {
        if (plan is null) throw new ArgumentNullException(nameof(plan));
        if (target is null) throw new ArgumentNullException(nameof(target));

        var merged = BuildPublishMsBuildProperties(plan, target, framework, runtime, style);
        ApplyCurrentWorkingTreeRevision(merged, plan);
        ApplyPublishMsiVersionProperties(
            merged,
            plan,
            target.Name,
            framework,
            runtime,
            style,
            reserveMonotonicVersions: !string.IsNullOrWhiteSpace(reservationOwner),
            reservationOwner: reservationOwner);
        return merged;
    }

    private static void ApplyCurrentWorkingTreeRevision(Dictionary<string, string> properties, DotNetPublishPlan plan)
    {
        if (!plan.UseControlledSourceProvenance)
        {
            // Hooks may advance HEAD after planning. Stamp the revision selected
            // at invocation time without requiring a clean working tree.
            string? revision = PublishSourceProvenance.ReadGitText(plan.ProjectRoot, "rev-parse HEAD");
            if (revision is not null && !string.IsNullOrWhiteSpace(revision))
            {
                properties["SourceRevisionId"] = revision.Trim();
                properties["IncludeSourceRevisionInInformationalVersion"] = "true";
            }
            else
            {
                properties.Remove("SourceRevisionId");
                properties.Remove("IncludeSourceRevisionInInformationalVersion");
            }
        }
    }

    private static void ApplyPublishMsiVersionProperties(
        Dictionary<string, string> properties,
        DotNetPublishPlan plan,
        string targetName,
        string framework,
        string runtime,
        DotNetPublishStyle style,
        bool reserveMonotonicVersions = false,
        string? reservationOwner = null)
    {
        foreach (var installer in plan.Installers.Where(i =>
                     string.Equals(i.PrepareFromTarget, targetName, StringComparison.OrdinalIgnoreCase) ||
                     (i.Versioning?.AdditionalPublishTargets ?? Array.Empty<string>()).Contains(
                         targetName,
                         StringComparer.OrdinalIgnoreCase)))
        {
            var versioning = installer.Versioning;
            if (versioning is null || !versioning.Enabled || !versioning.ApplyToPublish)
                continue;

            var resolved = MsiVersionAuthority.FindResolvedMsiVersion(plan, installer.Id, targetName, framework, runtime, style);
            if (resolved is null)
                continue;

            if (reserveMonotonicVersions)
            {
                if (string.IsNullOrWhiteSpace(reservationOwner))
                    throw new InvalidOperationException("A per-run MSI reservation owner is required before publishing.");

                MsiVersionStateLedger.ReserveMsiVersionState(
                    resolved,
                    $"publish for installer '{installer.Id}'",
                    reservationOwner!,
                    resolved.AllowOutputOverwrite);
            }

            foreach (var propertyName in ResolvePublishVersionProperties(versioning))
            {
                var value = ResolvePublishVersionPropertyValue(propertyName, resolved);
                if (string.IsNullOrWhiteSpace(value))
                    continue;

                if (properties.TryGetValue(propertyName, out var existing))
                {
                    if (!PublishVersionPropertyMatches(propertyName, existing, value!, plan.SourceRevision))
                    {
                        throw new InvalidOperationException(
                            $"Installer '{installer.Id}' resolved publish property '{propertyName}' to '{value}', " +
                            $"but the target already has '{existing}'. Align installer versioning or publish the target separately.");
                    }

                    // Keep source metadata in InformationalVersion; numeric identities use MSI's canonical shape.
                    if (!propertyName.Equals("InformationalVersion", StringComparison.OrdinalIgnoreCase))
                        properties[propertyName] = value!;
                    continue;
                }

                properties[propertyName] = value!;
            }
        }
    }

    private static bool PublishVersionPropertyMatches(
        string propertyName, string existing, string resolved, string? sourceRevision)
    {
        if (string.Equals(existing, resolved, StringComparison.OrdinalIgnoreCase))
            return true;
        if (propertyName.Equals("AssemblyVersion", StringComparison.OrdinalIgnoreCase) ||
            propertyName.Equals("FileVersion", StringComparison.OrdinalIgnoreCase))
        {
            return string.Equals(existing + ".0", resolved, StringComparison.OrdinalIgnoreCase);
        }
        return propertyName.Equals("InformationalVersion", StringComparison.OrdinalIgnoreCase) &&
               !string.IsNullOrWhiteSpace(sourceRevision) &&
               string.Equals(existing, resolved + "+" + sourceRevision, StringComparison.OrdinalIgnoreCase);
    }

    internal static bool TargetUsesPublishMsiVersionProperties(
        DotNetPublishPlan plan,
        string targetName,
        string framework,
        string runtime,
        DotNetPublishStyle style)
        => TargetUsesPublishMsiVersionProperties(
            plan.Installers,
            plan.MsiVersions,
            targetName,
            framework,
            runtime,
            style);

    internal static void ValidateRequestedBuildModes(DotNetPublishPlan plan)
    {
        if (plan is null) throw new ArgumentNullException(nameof(plan));
        if (!plan.SkipBuildRequested) return;

        foreach (var step in plan.Steps ?? Array.Empty<DotNetPublishStep>())
        {
            if (step.Kind != DotNetPublishStepKind.Publish || string.IsNullOrWhiteSpace(step.TargetName))
                continue;

            var target = (plan.Targets ?? Array.Empty<DotNetPublishTargetPlan>())
                .FirstOrDefault(candidate => string.Equals(candidate.Name, step.TargetName, StringComparison.OrdinalIgnoreCase));
            if (target is null) continue;

            if (TargetUsesPublishMsiVersionProperties(
                    plan,
                    target.Name,
                    step.Framework ?? string.Empty,
                    step.Runtime ?? string.Empty,
                    step.Style ?? target.Publish.Style))
            {
                throw new InvalidOperationException(
                    $"SkipBuild cannot be combined with MSI versioning ApplyToPublish for target '{target.Name}': " +
                    "the versioned publish must compile the MSI payload.");
            }
        }
    }

    internal static bool TargetUsesPublishMsiVersionProperties(
        IEnumerable<DotNetPublishInstallerPlan> installers,
        IReadOnlyDictionary<string, DotNetPublishMsiVersionPlan> msiVersions,
        string targetName,
        string framework,
        string runtime,
        DotNetPublishStyle style)
    {
        return (installers ?? Array.Empty<DotNetPublishInstallerPlan>())
            .Where(installer =>
                string.Equals(installer.PrepareFromTarget, targetName, StringComparison.OrdinalIgnoreCase) ||
                (installer.Versioning?.AdditionalPublishTargets ?? Array.Empty<string>()).Contains(
                    targetName,
                    StringComparer.OrdinalIgnoreCase))
            .Any(installer =>
                installer.Versioning?.Enabled == true
                && installer.Versioning.ApplyToPublish
                && msiVersions.ContainsKey(MsiVersionAuthority.BuildMsiVersionKey(installer.Id, targetName, framework, runtime, style)));
    }

    internal static string? ResolvePublishReleaseVersion(
        DotNetPublishPlan plan,
        string targetName,
        string framework,
        string runtime,
        DotNetPublishStyle style)
    {
        string[] versions = (plan.Installers ?? Array.Empty<DotNetPublishInstallerPlan>())
            .Where(installer =>
                installer.Versioning is { Enabled: true, ApplyToPublish: true } &&
                (string.Equals(installer.PrepareFromTarget, targetName, StringComparison.OrdinalIgnoreCase) ||
                 (installer.Versioning.AdditionalPublishTargets ?? Array.Empty<string>()).Contains(
                     targetName,
                     StringComparer.OrdinalIgnoreCase)))
            .Select(installer => MsiVersionAuthority.FindResolvedMsiVersion(
                plan,
                installer.Id,
                targetName,
                framework,
                runtime,
                style)?.Version)
            .Where(version => !string.IsNullOrWhiteSpace(version))
            .Select(version => version!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (versions.Length > 1)
            throw new InvalidOperationException($"Publish target '{targetName}' resolved conflicting release versions.");
        if (versions.Length == 1)
            return versions[0];

        var target = (plan.Targets ?? Array.Empty<DotNetPublishTargetPlan>()).FirstOrDefault(candidate =>
            string.Equals(candidate.Name, targetName, StringComparison.OrdinalIgnoreCase));
        if (target is null)
            return null;
        var properties = BuildPublishMsBuildProperties(plan, target, framework, runtime, style);
        return properties.TryGetValue("Version", out var version) && !string.IsNullOrWhiteSpace(version)
            ? version.Trim()
            : null;
    }

    internal static string[] ResolvePublishVersionProperties(DotNetPublishMsiVersionOptions versioning)
    {
        var configured = versioning.PublishProperties ?? Array.Empty<string>();
        if (configured.Length > 0)
        {
            return configured
                .Where(value => !string.IsNullOrWhiteSpace(value))
                .Select(value => value.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }

        return new[]
        {
            "Version",
            "PackageVersion",
            "FileVersion",
            "AssemblyVersion",
            "InformationalVersion"
        };
    }

    private static string? ResolvePublishVersionPropertyValue(
        string propertyName,
        DotNetPublishMsiVersionPlan resolved)
    {
        return propertyName.Equals("AssemblyVersion", StringComparison.OrdinalIgnoreCase)
               || propertyName.Equals("FileVersion", StringComparison.OrdinalIgnoreCase)
            ? resolved.AssemblyVersion
            : resolved.Version;
    }

}
