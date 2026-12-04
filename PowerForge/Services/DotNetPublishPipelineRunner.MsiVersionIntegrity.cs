using System.Collections.Concurrent;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;

namespace PowerForge;

public sealed partial class DotNetPublishPipelineRunner
{
    private static readonly ConcurrentDictionary<string, ConcurrentDictionary<string, MsiVersionStateWrite>>
        MsiVersionStateWrites = new(StringComparer.Ordinal);

    internal static string CreateMsiReservationOwner()
        => Guid.NewGuid().ToString("N");

    internal static void EnsureVersionedOutputDoesNotExist(
        string? outputDirectory,
        string? outputName,
        string? version,
        bool allowOutputOverwrite,
        string installerId)
    {
        if (string.IsNullOrWhiteSpace(version))
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(outputDirectory) || string.IsNullOrWhiteSpace(outputName))
        {
            throw new InvalidOperationException(
                $"Versioned MSI installer '{installerId}' requires explicit OutputPath and OutputName values " +
                "so immutable output protection can resolve the exact target file.");
        }

        if (allowOutputOverwrite)
        {
            return;
        }

        var outputPath = Path.Combine(outputDirectory!, outputName! + ".msi");
        if (!File.Exists(outputPath))
            return;

        throw new InvalidOperationException(
            $"MSI output '{outputPath}' already exists for immutable version {version}. " +
            $"Advance the version state for installer '{installerId}' or explicitly set " +
            $"Versioning.AllowOutputOverwrite=true for a non-release rebuild.");
    }

    internal static IDisposable ReserveVersionedOutput(
        string? outputDirectory,
        string? outputName,
        string? version,
        bool allowOutputOverwrite,
        string installerId,
        string reservationOwner)
    {
        EnsureVersionedOutputDoesNotExist(
            outputDirectory,
            outputName,
            version,
            allowOutputOverwrite,
            installerId);
        if (string.IsNullOrWhiteSpace(version))
            return EmptyReservation.Instance;

        var outputPath = Path.Combine(outputDirectory!, outputName! + ".msi");
        var reservationPath = outputPath + ".powerforge-reservation";
        FileStream stream;
        try
        {
            stream = new FileStream(
                reservationPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None);
        }
        catch (IOException ex)
        {
            throw new InvalidOperationException(
                $"MSI output '{outputPath}' is already reserved by another publish. " +
                "Wait for that publish to finish or advance the version state.",
                ex);
        }

        try
        {
            if (!allowOutputOverwrite && File.Exists(outputPath))
            {
                throw new InvalidOperationException(
                    $"MSI output '{outputPath}' appeared while immutable version {version} was being reserved.");
            }

            var reservation = Encoding.UTF8.GetBytes(
                $"owner={reservationOwner}{Environment.NewLine}" +
                $"version={version}{Environment.NewLine}" +
                $"createdUtc={DateTime.UtcNow:o}{Environment.NewLine}");
            stream.Write(reservation, 0, reservation.Length);
            stream.Flush(flushToDisk: true);
            return new OutputReservation(stream, reservationPath);
        }
        catch
        {
            stream.Dispose();
            TryDeleteReservation(reservationPath);
            throw;
        }
    }

    internal static SourceProvenance ReadSourceProvenance(
        string projectRoot,
        IEnumerable<string>? generatedPaths = null,
        IEnumerable<string>? explicitInputPaths = null,
        IEnumerable<string>? trackedGeneratedPaths = null,
        IReadOnlyDictionary<string, string>? cleanTrackedGeneratedProvenanceState = null,
        string? msiReservationOwner = null,
        IEnumerable<string>? trustedExternalInputPaths = null,
        IEnumerable<string>? buildProjectPaths = null,
        string? buildConfiguration = null,
        DotNetPublishPlan? buildPlan = null,
        IEnumerable<string>? sourceRootPaths = null,
        DotNetPublishStep? buildStep = null)
    {
        var gitRevision = ReadGitText(projectRoot, "rev-parse HEAD");
        var environmentRevision = Environment.GetEnvironmentVariable("GITHUB_SHA")?.Trim();
        var revision = string.IsNullOrWhiteSpace(gitRevision) ? environmentRevision : gitRevision;
        var gitRoot = ReadGitText(projectRoot, "rev-parse --show-toplevel");
        if (string.IsNullOrWhiteSpace(gitRoot))
        {
            return new SourceProvenance(
                string.IsNullOrWhiteSpace(revision) ? null : revision,
                null);
        }
        var replacementRefs = ReadGitRawText(
            gitRoot!,
            "for-each-ref --format=\"%(refname)\" refs/replace");
        bool replacementRefQueryFailed = replacementRefs is null;
        bool hasReplacementRefs = !string.IsNullOrWhiteSpace(replacementRefs);

        var trackedStatus = ReadGitRawText(gitRoot!, "status --porcelain=v1 -z --untracked-files=no --ignore-submodules=none");
        var hasWriterContext = cleanTrackedGeneratedProvenanceState is not null
            && !string.IsNullOrWhiteSpace(msiReservationOwner);
        if (hasWriterContext && trackedStatus is not null)
        {
            trackedGeneratedPaths = GetVerifiedMsiVersionStateWrites(
                projectRoot,
                cleanTrackedGeneratedProvenanceState!,
                msiReservationOwner!,
                trackedStatus);
        }

        var finalTrackedStatus = hasWriterContext
            ? ReadGitRawText(gitRoot!, "status --porcelain=v1 -z --untracked-files=no --ignore-submodules=none")
            : trackedStatus;
        var untrackedOutput = ReadGitRawText(gitRoot!, "ls-files --others --exclude-standard -z");
        var statusChangedDuringVerification = hasWriterContext
            && !string.Equals(trackedStatus, finalTrackedStatus, StringComparison.Ordinal);
        string[] bundleSourceInputs = EnumerateBundleSourceInputs(buildPlan);
        string[] commandHookSourceInputs = EnumerateCommandHookSourceInputs(buildPlan);
        string[] hookGeneratedOutputs = EnumerateCommandHookGeneratedOutputs(buildPlan);
        string[] hookDeclaredOutputs = EnumerateCommandHookDeclaredOutputs(buildPlan);
        IEnumerable<string> allExplicitInputPaths = (explicitInputPaths ?? Array.Empty<string>())
            .Concat(bundleSourceInputs)
            .Concat(commandHookSourceInputs)
            .Where(path => !IsAdmittedCommandHookGeneratedInput(
                projectRoot,
                path,
                hookDeclaredOutputs,
                hookGeneratedOutputs));
        string[] allGeneratedPaths = (generatedPaths ?? Array.Empty<string>())
            .Concat(hookGeneratedOutputs)
            .Where(static path => !string.IsNullOrWhiteSpace(path))
            .ToArray();
        string[] trackedGeneratedPathArray = (trackedGeneratedPaths ?? Array.Empty<string>())
            .Where(static path => !string.IsNullOrWhiteSpace(path))
            .ToArray();
        SourceDirtyScope dirtyScope = BuildSourceDirtyScope(
            projectRoot,
            gitRoot!,
            allExplicitInputPaths,
            sourceRootPaths,
            buildProjectPaths,
            buildConfiguration,
            buildPlan,
            buildStep);
        var postEvaluationTrackedStatus = ReadGitRawText(
            gitRoot!,
            "status --porcelain=v1 -z --untracked-files=no --ignore-submodules=none");
        var postEvaluationUntrackedOutput = ReadGitRawText(
            gitRoot!,
            "ls-files --others --exclude-standard -z");
        var postEvaluationRevision = ReadGitText(projectRoot, "rev-parse HEAD");
        bool revisionChangedDuringVerification =
            string.IsNullOrWhiteSpace(gitRevision) ||
            string.IsNullOrWhiteSpace(postEvaluationRevision) ||
            !string.Equals(gitRevision, postEvaluationRevision, StringComparison.OrdinalIgnoreCase);
        bool evaluationStatusChanged =
            !string.Equals(finalTrackedStatus, postEvaluationTrackedStatus, StringComparison.Ordinal) ||
            !string.Equals(untrackedOutput, postEvaluationUntrackedOutput, StringComparison.Ordinal);
        string[]? trackedSourceChanges = FindTrackedSourceChanges(
            projectRoot,
            gitRoot!,
            postEvaluationTrackedStatus,
            trackedGeneratedPathArray,
            dirtyScope);
        string[] untrackedSourceFiles = FindUntrackedSourceFiles(
            projectRoot,
            gitRoot!,
            postEvaluationUntrackedOutput,
            allGeneratedPaths,
            dirtyScope);
        statusChangedDuringVerification = statusChangedDuringVerification ||
            (evaluationStatusChanged &&
             (trackedSourceChanges is null ||
              trackedSourceChanges.Length > 0 ||
              untrackedSourceFiles.Length > 0));
        bool generatedOutputOverlapsInput = HasGeneratedOutputInputOverlap(
            projectRoot,
            allGeneratedPaths,
            allExplicitInputPaths);
        bool untrustedExplicitInput = HasUntrustedExplicitInputs(
            projectRoot,
            gitRoot!,
            allExplicitInputPaths,
            trustedExternalInputPaths,
            new HashSet<string>(untrackedSourceFiles, SourceTreeLocalChanges.PathComparer));
        string[] untrustedBuildInputs = FindUntrustedBuildInputs(
            projectRoot,
            gitRoot!,
            allGeneratedPaths,
            dirtyScope);
        bool untrustedIgnoredBuildInput = untrustedBuildInputs.Length > 0;
        // Integrity failures include inputs the source snapshot cannot safely account for.
        var integrityReasons = new List<string>();
        if (trackedStatus is null || postEvaluationTrackedStatus is null)
            integrityReasons.Add("tracked Git status query failed");
        if (replacementRefQueryFailed)
            integrityReasons.Add("Git replacement-ref query failed");
        if (hasReplacementRefs)
            integrityReasons.Add("Git replacement refs are active");
        if (untrackedOutput is null || postEvaluationUntrackedOutput is null)
            integrityReasons.Add("untracked Git status query failed");
        if (statusChangedDuringVerification)
            integrityReasons.Add("Git status changed during provenance verification");
        if (revisionChangedDuringVerification)
            integrityReasons.Add("Git HEAD changed during provenance verification");
        if (generatedOutputOverlapsInput)
            integrityReasons.Add("a generated output overlaps a release input");
        if (trackedSourceChanges is null)
            integrityReasons.Add("tracked Git status could not be parsed");
        if (untrustedExplicitInput)
            integrityReasons.Add("an explicit release input is ignored, external, linked, or could not be verified");
        if (untrustedIgnoredBuildInput)
        {
            const int maximumReportedBuildInputs = 10;
            string summary = string.Join(", ", untrustedBuildInputs.Take(maximumReportedBuildInputs));
            if (untrustedBuildInputs.Length > maximumReportedBuildInputs)
                summary += $" (+{untrustedBuildInputs.Length - maximumReportedBuildInputs} more)";
            integrityReasons.Add("untrusted evaluated build input(s): " + summary);
        }
        bool? dirty = trackedStatus is null || untrackedOutput is null ||
                      replacementRefQueryFailed ||
                      postEvaluationTrackedStatus is null || postEvaluationUntrackedOutput is null
            ? null
            : statusChangedDuringVerification
              || generatedOutputOverlapsInput
              || trackedSourceChanges is null
              || trackedSourceChanges.Length > 0
              || untrackedSourceFiles.Length > 0
              || untrustedExplicitInput
              || untrustedIgnoredBuildInput
              || hasReplacementRefs
              || revisionChangedDuringVerification;
        string[] publishInputFiles = dirtyScope.BuildInputs
            .Concat(dirtyScope.SourceInputs)
            .Concat(allExplicitInputPaths
                .Where(path => !string.IsNullOrWhiteSpace(path))
                .Select(path => Path.GetFullPath(Path.IsPathRooted(path)
                    ? path
                    : Path.Combine(projectRoot, path)))
                .Where(File.Exists))
            .Distinct(IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal)
            .OrderBy(path => path, IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal)
            .ToArray();
        string[] dirtyPaths = (trackedSourceChanges ?? Array.Empty<string>())
            .Concat(untrackedSourceFiles)
            .Distinct(IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal)
            .OrderBy(path => path, IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal)
            .ToArray();
        // Local changes present now are allowed; later checks reject only changes made after this point.
        var localChanges = buildPlan is { UseControlledSourceProvenance: false }
            ? null
            : SourceTreeLocalChanges.Capture(gitRoot!, dirtyPaths);
        return new SourceProvenance(
            string.IsNullOrWhiteSpace(revision) ? null : revision,
            dirty,
            dirtyPaths,
            integrityReasons.ToArray(),
            dirtyScope.NoBuildPublishInputs,
            publishInputFiles,
            validateCurrentSourceWithTrackedGeneratedPaths: localChanges is null
                ? null
                : additionalTrackedGeneratedPaths =>
                ValidateCurrentSourceProvenance(
                    projectRoot,
                    gitRoot!,
                    postEvaluationRevision!,
                    postEvaluationUntrackedOutput!,
                    allGeneratedPaths,
                    trackedGeneratedPathArray.Concat(
                        additionalTrackedGeneratedPaths ?? Array.Empty<string>()),
                    dirtyScope,
                    localChanges),
            integrityReasons: integrityReasons.ToArray());
    }

    private static bool HasGeneratedOutputInputOverlap(
        string projectRoot,
        IEnumerable<string>? generatedPaths,
        IEnumerable<string>? inputPaths)
    {
        var comparison = IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        string[] generated = (generatedPaths ?? Array.Empty<string>())
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .Select(path => Path.GetFullPath(Path.IsPathRooted(path)
                ? path
                : Path.Combine(projectRoot, path)))
            .Distinct(IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal)
            .ToArray();
        foreach (string inputPath in inputPaths ?? Array.Empty<string>())
        {
            if (string.IsNullOrWhiteSpace(inputPath))
                continue;
            string input = Path.GetFullPath(Path.IsPathRooted(inputPath)
                ? inputPath
                : Path.Combine(projectRoot, inputPath));
            if (generated.Any(path =>
                    string.Equals(path, input, comparison) ||
                    input.StartsWith(
                        path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) +
                        Path.DirectorySeparatorChar,
                        comparison)))
            {
                return true;
            }
        }
        return false;
    }

    private static bool HasUntrustedExplicitInputs(
        string projectRoot,
        string gitRoot,
        IEnumerable<string>? explicitInputPaths,
        IEnumerable<string>? trustedExternalInputPaths,
        HashSet<string> capturedUntrackedPaths)
    {
        var trustedExternalInputs = new HashSet<string>(
            (trustedExternalInputPaths ?? Array.Empty<string>())
                .Where(path => !string.IsNullOrWhiteSpace(path))
                .Select(Path.GetFullPath),
            IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        foreach (string path in explicitInputPaths ?? Array.Empty<string>())
        {
            if (string.IsNullOrWhiteSpace(path))
                continue;
            string fullPath = Path.GetFullPath(Path.IsPathRooted(path)
                ? path
                : Path.Combine(projectRoot, path));
            string? relative = ToGitRelativeExclusion(projectRoot, gitRoot, path);
            if (string.IsNullOrWhiteSpace(relative))
            {
                if (trustedExternalInputs.Contains(fullPath))
                    continue;
                return true;
            }
            if (HasReparsePointBelowRoot(fullPath, gitRoot))
                return true;
            if (!capturedUntrackedPaths.Contains(relative!) &&
                ReadGitRawText(gitRoot, $"ls-files --error-unmatch -- {QuoteLiteralGitPath(relative!)}") is null)
                return true;
        }
        return false;
    }

    private static string[] FindUntrustedBuildInputs(
        string projectRoot,
        string gitRoot,
        IEnumerable<string>? generatedPaths,
        SourceDirtyScope dirtyScope)
    {
        if (!dirtyScope.BuildInputsResolved)
            return new[]
            {
                string.IsNullOrWhiteSpace(dirtyScope.BuildInputFailureReason)
                    ? "MSBuild input evaluation failed"
                    : dirtyScope.BuildInputFailureReason!
            };
        string[] projectDirectories = dirtyScope.ProjectDirectories;
        HashSet<string> buildInputs = dirtyScope.BuildInputs;
        HashSet<string> sourceInputs = dirtyScope.SourceInputs;
        var reparsePointCache = new Dictionary<string, bool>(
            IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        if (HasGeneratedOutputInputOverlap(projectRoot, generatedPaths, buildInputs))
            return new[] { "a generated output overlaps an evaluated build input" };
        string[] untrustedProjectDirectories = projectDirectories
            .Where(directory => !IsBuildProjectDirectoryAdmitted(
                directory,
                projectRoot,
                gitRoot,
                reparsePointCache))
            .OrderBy(path => path, IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal)
            .ToArray();
        if (untrustedProjectDirectories.Length > 0)
        {
            return untrustedProjectDirectories;
        }
        string[] untrustedSourceInputs = sourceInputs
            .Where(path => !IsBuildSourceInputAdmitted(
                path,
                projectRoot,
                gitRoot,
                reparsePointCache))
            .OrderBy(path => path, IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal)
            .ToArray();
        if (untrustedSourceInputs.Length > 0)
        {
            return untrustedSourceInputs;
        }
        string[]? ignoredPaths = ReadIgnoredBuildInputPaths(
            gitRoot,
            buildInputs.Where(path =>
                File.Exists(path) &&
                ToGitRelativeExclusion(projectRoot, gitRoot, path) is not null));
        if (ignoredPaths is null)
            return new[] { "Git ignored-input query failed" };
        return ignoredPaths
            .Distinct(IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal)
            .OrderBy(path => path, IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal)
            .ToArray();
    }

    private static bool IsBuildProjectDirectoryAdmitted(
        string directory,
        string projectRoot,
        string gitRoot,
        Dictionary<string, bool> reparsePointCache)
    {
        string fullDirectory = Path.GetFullPath(directory)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string fullGitRoot = Path.GetFullPath(gitRoot)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var comparison = IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (!string.Equals(fullDirectory, fullGitRoot, comparison) &&
            ToGitRelativeExclusion(projectRoot, gitRoot, fullDirectory) is null)
        {
            return false;
        }
        return !HasReparsePointBelowRoot(fullDirectory, fullGitRoot, reparsePointCache);
    }

    private static bool IsBuildSourceInputAdmitted(
        string path,
        string projectRoot,
        string gitRoot,
        Dictionary<string, bool> reparsePointCache)
    {
        string fullPath = Path.GetFullPath(path);
        if (ToGitRelativeExclusion(projectRoot, gitRoot, fullPath) is null)
            return false;
        return !HasReparsePointBelowRoot(fullPath, gitRoot, reparsePointCache);
    }

    internal static bool HasReparsePointBelowRoot(string path, string root)
        => HasReparsePointBelowRoot(
            path,
            root,
            new Dictionary<string, bool>(
                IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal));

    private static bool HasReparsePointBelowRoot(
        string path,
        string root,
        Dictionary<string, bool> cache)
    {
        string current = Path.GetFullPath(path);
        string boundary = Path.GetFullPath(root)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var comparison = IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        var traversed = new List<string>();

        while (!string.Equals(
                   current.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                   boundary,
                   comparison))
        {
            if (cache.TryGetValue(current, out bool cached))
            {
                foreach (string traversedPath in traversed)
                    cache[traversedPath] = cached;
                return cached;
            }

            traversed.Add(current);
            try
            {
                if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                {
                    foreach (string traversedPath in traversed)
                        cache[traversedPath] = true;
                    return true;
                }
            }
            catch
            {
                foreach (string traversedPath in traversed)
                    cache[traversedPath] = true;
                return true;
            }

            string? parent = Path.GetDirectoryName(current);
            if (string.IsNullOrWhiteSpace(parent) || string.Equals(parent, current, comparison))
            {
                foreach (string traversedPath in traversed)
                    cache[traversedPath] = true;
                return true;
            }
            current = parent;
        }

        foreach (string traversedPath in traversed)
            cache[traversedPath] = false;
        return false;
    }

    internal static IEnumerable<string> EnumerateGeneratedProvenancePaths(
        DotNetPublishPlan plan,
        IEnumerable<DotNetPublishArtefactResult> artefacts,
        IEnumerable<DotNetPublishStorePackageResult> storePackages,
        IEnumerable<DotNetPublishMsiBuildResult> msiBuilds)
    {
        foreach (string provenancePath in plan.GeneratedProvenancePaths ?? Array.Empty<string>())
            yield return provenancePath;

        yield return plan.Outputs.ManifestJsonPath ?? string.Empty;
        yield return plan.Outputs.ManifestTextPath ?? string.Empty;
        yield return plan.Outputs.ChecksumsPath ?? string.Empty;
        yield return plan.Outputs.RunReportPath ?? string.Empty;
        yield return plan.Outputs.RunReportMarkdownPath ?? string.Empty;

        foreach (var version in plan.MsiVersions.Values)
            yield return version.StatePath ?? string.Empty;

        foreach (var step in plan.Steps ?? Array.Empty<DotNetPublishStep>())
        {
            yield return step.StagingPath ?? string.Empty;
            yield return step.ManifestPath ?? string.Empty;
            yield return step.HarvestPath ?? string.Empty;
            yield return step.BundleOutputPath ?? string.Empty;
            yield return step.BundleZipPath ?? string.Empty;
            if (!string.IsNullOrWhiteSpace(step.BundleZipPath))
            {
                yield return step.BundleZipPath + PowerForgePortablePayloadInventory.DirectInventorySuffix;
                yield return step.BundleZipPath + PowerForgePortablePayloadInventory.DirectSignatureSuffix;
            }
            yield return step.StorePackageOutputPath ?? string.Empty;
        }

        foreach (var artefact in artefacts)
        {
            yield return artefact.PublishDir;
            yield return artefact.OutputDir;
            yield return artefact.ZipPath ?? string.Empty;
            foreach (string evidencePath in artefact.EvidencePaths)
                yield return evidencePath;
            foreach (var outputFile in artefact.OutputFiles ?? Array.Empty<string>())
                yield return outputFile;
        }

        foreach (var storePackage in storePackages)
        {
            yield return storePackage.OutputDir;
            foreach (var outputFile in EnumerateStorePackageFiles(storePackage))
                yield return outputFile;
        }

        foreach (var msiBuild in msiBuilds)
        {
            yield return msiBuild.VersionStatePath ?? string.Empty;
            if (msiBuild.GeneratedProject)
                yield return Path.GetDirectoryName(msiBuild.ProjectPath) ?? string.Empty;
            foreach (var outputFile in msiBuild.OutputFiles ?? Array.Empty<string>())
                yield return outputFile;
        }
    }

    private static IEnumerable<string> EnumerateTrackedGeneratedProvenancePaths(
        DotNetPublishPlan plan,
        IEnumerable<DotNetPublishMsiBuildResult> msiBuilds)
    {
        yield return plan.Outputs.ManifestJsonPath ?? string.Empty;
        yield return plan.Outputs.ManifestTextPath ?? string.Empty;
        yield return plan.Outputs.ChecksumsPath ?? string.Empty;

        foreach (var statePath in EnumeratePlannedMsiVersionStatePaths(plan))
            yield return statePath;

        foreach (var version in plan.MsiVersions.Values)
            yield return version.StatePath ?? string.Empty;

        foreach (var msiBuild in msiBuilds)
            yield return msiBuild.VersionStatePath ?? string.Empty;
    }

    private static void ValidateTrackedGeneratedProvenancePaths(DotNetPublishPlan plan)
    {
        foreach (var candidate in EnumerateTrackedGeneratedProvenancePaths(
                     plan,
                     Array.Empty<DotNetPublishMsiBuildResult>()))
        {
            if (string.IsNullOrWhiteSpace(candidate))
                continue;

            _ = Path.GetFullPath(
                Path.IsPathRooted(candidate)
                    ? candidate
                    : Path.Combine(plan.ProjectRoot, candidate));
        }
    }

    internal static IEnumerable<string> EnumeratePlannedMsiVersionStatePaths(DotNetPublishPlan plan)
    {
        foreach (var step in (plan.Steps ?? Array.Empty<DotNetPublishStep>())
                     .Where(step => step.Kind == DotNetPublishStepKind.MsiBuild))
        {
            var installer = plan.Installers.FirstOrDefault(candidate =>
                string.Equals(candidate.Id, step.InstallerId, StringComparison.OrdinalIgnoreCase));
            if (installer?.Versioning is not { Enabled: true, Monotonic: true })
                continue;

            var tokens = BuildMsiVersionTemplateTokens(plan, installer, step);
            yield return ResolveMsiVersionStatePath(plan, installer, tokens);
        }
    }

    internal static void RecordMsiVersionStateWrite(
        string reservationOwner,
        string statePath,
        string previousContentHash,
        string contentHash)
    {
        if (string.IsNullOrWhiteSpace(reservationOwner)
            || string.IsNullOrWhiteSpace(statePath)
            || string.IsNullOrWhiteSpace(previousContentHash)
            || string.IsNullOrWhiteSpace(contentHash))
            return;

        var writes = MsiVersionStateWrites.GetOrAdd(
            reservationOwner,
            _ => new ConcurrentDictionary<string, MsiVersionStateWrite>(
                IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal));
        writes.AddOrUpdate(
            Path.GetFullPath(statePath),
            _ => new MsiVersionStateWrite(previousContentHash, contentHash, isContinuous: true),
            (_, priorWrite) => new MsiVersionStateWrite(
                priorWrite.PreviousContentHash,
                contentHash,
                priorWrite.IsContinuous
                && string.Equals(
                    priorWrite.ContentHash,
                    previousContentHash,
                    StringComparison.Ordinal)));
    }

    internal static string[] GetVerifiedMsiVersionStateWrites(
        string projectRoot,
        IReadOnlyDictionary<string, string> cleanTrackedGeneratedPaths,
        string reservationOwner,
        string? trackedStatus = null)
    {
        if (!MsiVersionStateWrites.TryGetValue(reservationOwner, out var writes))
            return Array.Empty<string>();

        var gitRoot = ReadGitText(projectRoot, "rev-parse --show-toplevel");
        if (string.IsNullOrWhiteSpace(gitRoot))
            return Array.Empty<string>();
        trackedStatus ??= ReadGitRawText(
            gitRoot!,
            "status --porcelain=v1 -z --untracked-files=no --ignore-submodules=none");
        if (trackedStatus is null)
            return Array.Empty<string>();

        var verified = new List<string>();
        foreach (var candidate in cleanTrackedGeneratedPaths)
        {
            try
            {
                var fullPath = Path.GetFullPath(candidate.Key);
                if (!writes.TryGetValue(fullPath, out var write)
                    || !write.IsContinuous
                    || !File.Exists(fullPath))
                    continue;

                var gitRelativePath = ToGitRelativeExclusion(projectRoot, gitRoot!, fullPath);
                if (string.IsNullOrWhiteSpace(gitRelativePath)
                    || !HasExactTrackedStatus(trackedStatus, gitRelativePath!, " M")
                    || !IsRegularTrackedFile(gitRoot!, gitRelativePath!)
                    || (File.GetAttributes(fullPath) & FileAttributes.ReparsePoint) != 0)
                    continue;

                var workingTreeMetadataDiff = ReadGitRawText(
                    gitRoot!,
                    $"diff --summary HEAD -- {QuoteLiteralGitPath(gitRelativePath!)}");
                if (workingTreeMetadataDiff is null
                    || !string.IsNullOrWhiteSpace(workingTreeMetadataDiff))
                    continue;

                var actualHash = ComputeSha256Hex(File.ReadAllBytes(fullPath));
                if (string.Equals(write.PreviousContentHash, candidate.Value, StringComparison.Ordinal)
                    && string.Equals(actualHash, write.ContentHash, StringComparison.Ordinal))
                    verified.Add(fullPath);
            }
            catch
            {
                // Fail closed: an unreadable or invalid state path remains dirty.
            }
        }

        return verified.ToArray();
    }

    private static bool HasExactTrackedStatus(
        string trackedStatus,
        string gitRelativePath,
        string expectedStatus)
    {
        var comparison = IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var records = trackedStatus.Split(new[] { '\0' }, StringSplitOptions.RemoveEmptyEntries);
        for (var index = 0; index < records.Length; index++)
        {
            var record = records[index];
            if (record.Length < 4 || record[2] != ' ')
                return false;

            var status = record.Substring(0, 2);
            var path = SourceTreeLocalChanges.NormalizeGitPath(record.Substring(3));
            if (string.Equals(path, gitRelativePath, comparison))
                return string.Equals(status, expectedStatus, StringComparison.Ordinal);

            bool renameOrCopy = status.IndexOf('R') >= 0 || status.IndexOf('C') >= 0;
            if (renameOrCopy && ++index >= records.Length)
                return false;
        }

        return false;
    }

    private static bool IsRegularTrackedFile(string gitRoot, string gitRelativePath)
    {
        var stage = ReadGitText(
            gitRoot,
            $"ls-files --stage -- {QuoteLiteralGitPath(gitRelativePath)}");
        if (string.IsNullOrWhiteSpace(stage))
            return false;

        var separator = stage!.IndexOf(' ');
        if (separator <= 0)
            return false;

        var mode = stage.Substring(0, separator);
        return string.Equals(mode, "100644", StringComparison.Ordinal)
            || string.Equals(mode, "100755", StringComparison.Ordinal);
    }

    internal static IReadOnlyDictionary<string, string> CaptureCleanTrackedGeneratedProvenanceState(
        string projectRoot,
        IEnumerable<string>? generatedPaths)
    {
        var comparison = IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var state = new Dictionary<string, string>(comparison);
        foreach (var candidate in CaptureCleanTrackedGeneratedProvenancePaths(projectRoot, generatedPaths))
        {
            var fullPath = Path.GetFullPath(candidate);
            var content = File.Exists(fullPath) ? File.ReadAllBytes(fullPath) : Array.Empty<byte>();
            state[fullPath] = ComputeSha256Hex(content);
        }

        return state;
    }

    internal static void ClearMsiVersionStateWrites(string reservationOwner)
    {
        if (!string.IsNullOrWhiteSpace(reservationOwner))
            MsiVersionStateWrites.TryRemove(reservationOwner, out _);
    }

    private static string ComputeSha256Hex(byte[] content)
    {
        using var sha256 = SHA256.Create();
        return ToUpperHex(sha256.ComputeHash(content));
    }

    private static string ComputeSha256Hex(Stream stream)
    {
        using var sha256 = SHA256.Create();
        return ToUpperHex(sha256.ComputeHash(stream));
    }

    private static string ToUpperHex(byte[] value)
        => BitConverter.ToString(value).Replace("-", string.Empty);

    internal static string[] CaptureCleanTrackedGeneratedProvenancePaths(
        string projectRoot,
        IEnumerable<string>? generatedPaths)
    {
        var gitRoot = ReadGitText(projectRoot, "rev-parse --show-toplevel");
        if (string.IsNullOrWhiteSpace(gitRoot))
            return Array.Empty<string>();

        var trackedOutput = ReadGitRawText(gitRoot!, "status --porcelain=v1 -z --untracked-files=no --ignore-submodules=none");
        if (trackedOutput is null || !TryParseTrackedStatusPaths(trackedOutput, out var changedPaths))
            return Array.Empty<string>();

        var comparison = IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return (generatedPaths ?? Array.Empty<string>())
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .Select(path => Path.GetFullPath(
                Path.IsPathRooted(path)
                    ? path
                    : Path.Combine(projectRoot, path)))
            .Select(path => new
            {
                FullPath = path,
                GitRelativePath = ToGitRelativeExclusion(projectRoot, gitRoot!, path)
            })
            .Where(candidate => !string.IsNullOrWhiteSpace(candidate.GitRelativePath))
            .Where(candidate => !changedPaths.Any(path =>
                IsGeneratedPath(
                    path,
                    new[] { candidate.GitRelativePath! },
                    comparison)))
            .Select(candidate => candidate.FullPath)
            .Distinct(IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal)
            .ToArray();
    }

    private static bool TryParseTrackedStatusPaths(string trackedOutput, out string[] paths)
    {
        var parsed = new List<string>();
        var records = trackedOutput.Split(new[] { '\0' }, StringSplitOptions.RemoveEmptyEntries);
        for (var index = 0; index < records.Length; index++)
        {
            var record = records[index];
            if (record.Length < 4 || record[2] != ' ')
            {
                paths = Array.Empty<string>();
                return false;
            }

            var status = record.Substring(0, 2);
            parsed.Add(SourceTreeLocalChanges.NormalizeGitPath(record.Substring(3)));
            bool renameOrCopy = status.IndexOf('R') >= 0 || status.IndexOf('C') >= 0;
            if (!renameOrCopy)
                continue;

            if (++index >= records.Length)
            {
                paths = Array.Empty<string>();
                return false;
            }

            parsed.Add(SourceTreeLocalChanges.NormalizeGitPath(records[index]));
        }

        paths = parsed.ToArray();
        return true;
    }

    private static string[] BuildGeneratedPathExclusions(
        string projectRoot,
        string gitRoot,
        IEnumerable<string>? generatedPaths)
        => (generatedPaths ?? Array.Empty<string>())
            .Select(path => ToGitRelativeExclusion(projectRoot, gitRoot, path))
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .Distinct(IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal)
            .ToArray()!;

    private static bool IsGeneratedPath(
        string path,
        IEnumerable<string> exclusions,
        StringComparison comparison)
        => exclusions.Any(exclusion =>
            string.Equals(path, exclusion, comparison)
            || path.StartsWith(exclusion + "/", comparison));

    private static string? ToGitRelativeExclusion(string projectRoot, string gitRoot, string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return null;

        var fullPath = Path.GetFullPath(
            Path.IsPathRooted(path)
                ? path
                : Path.Combine(projectRoot, path));
        var comparison = IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

        var root = Path.GetFullPath(gitRoot)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string? relativePath = GetPathBelowRoot(root, fullPath, comparison);
        if (relativePath is not null)
            return relativePath;

#if NET472
        return null;
#else
        string fullProjectRoot = Path.GetFullPath(projectRoot)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string? projectRelativePath = GetPathBelowRoot(fullProjectRoot, fullPath, comparison);
        if (projectRelativePath is null)
            return null;

        try
        {
            FileSystemInfo? resolvedProjectRoot = new DirectoryInfo(fullProjectRoot)
                .ResolveLinkTarget(returnFinalTarget: true);
            if (resolvedProjectRoot is null)
                return null;

            string resolvedPath = Path.GetFullPath(Path.Combine(
                resolvedProjectRoot.FullName,
                projectRelativePath.Replace('/', Path.DirectorySeparatorChar)));
            return GetPathBelowRoot(root, resolvedPath, comparison);
        }
        catch
        {
            return null;
        }
#endif
    }

    private static string? GetPathBelowRoot(
        string root,
        string path,
        StringComparison comparison)
    {
        if (string.Equals(root, path, comparison))
            return string.Empty;

        string rootPrefix = root + Path.DirectorySeparatorChar;
        if (!path.StartsWith(rootPrefix, comparison))
            return null;

        return path.Substring(rootPrefix.Length)
            .Replace('\\', '/')
            .Trim('/');
    }

    private static string? ReadGitText(string projectRoot, string arguments)
    {
        var output = ReadGitRawText(projectRoot, arguments);
        return output?.Trim();
    }

    private static string? ReadGitRawText(string projectRoot, string arguments)
    {
        try
        {
            string gitPath = ResolveGitChildExecutable("git");
            using var process = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = gitPath,
                    Arguments = "--no-replace-objects " + arguments,
                    WorkingDirectory = projectRoot,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                }
            };
            foreach (KeyValuePair<string, string?> variable in CreateTrustedGitEnvironment())
            {
                if (variable.Value is null)
                    process.StartInfo.EnvironmentVariables.Remove(variable.Key);
                else
                    process.StartInfo.EnvironmentVariables[variable.Key] = variable.Value;
            }
            if (!process.Start()) return null;
            var output = process.StandardOutput.ReadToEnd();
            if (!process.WaitForExit(5000) || process.ExitCode != 0) return null;
            return output;
        }
        catch
        {
            return null;
        }
    }

    private static string QuoteGitPath(string path)
        => "\"" + path.Replace("\\", "/").Replace("\"", "\\\"") + "\"";

    private static string QuoteLiteralGitPath(string path)
        => QuoteGitPath(":(literal)" + path.Replace('\\', '/'));

    internal sealed class SourceProvenance
    {
        public SourceProvenance(
            string? revision,
            bool? dirty,
            string[]? dirtyPaths = null,
            string[]? dirtyReasons = null,
            NoBuildPublishInput[]? noBuildPublishInputs = null,
            string[]? publishInputFiles = null,
            Action? validateCurrentSource = null,
            Action<IEnumerable<string>?>? validateCurrentSourceWithTrackedGeneratedPaths = null,
            string[]? integrityReasons = null)
        {
            Revision = revision;
            Dirty = dirty;
            DirtyPaths = dirtyPaths ?? Array.Empty<string>();
            DirtyReasons = dirtyReasons ?? Array.Empty<string>();
            IntegrityReasons = integrityReasons ?? Array.Empty<string>();
            NoBuildPublishInputs = noBuildPublishInputs ?? Array.Empty<NoBuildPublishInput>();
            PublishInputFiles = publishInputFiles ?? Array.Empty<string>();
            _validateCurrentSource = validateCurrentSource;
            _validateCurrentSourceWithTrackedGeneratedPaths =
                validateCurrentSourceWithTrackedGeneratedPaths;
        }

        public string? Revision { get; }

        public bool? Dirty { get; }

        public string[] DirtyPaths { get; }

        public string[] DirtyReasons { get; }

        /// <summary>
        /// Dirty reasons that are not ordinary local changes: Git failures, replacement refs, or
        /// source changes observed while provenance was being read. These still block a release.
        /// </summary>
        public string[] IntegrityReasons { get; }

        /// <summary>
        /// True when the source state cannot be trusted for reasons other than local changes.
        /// </summary>
        public bool HasIntegrityFailure => Dirty is null || IntegrityReasons.Length > 0;

        internal NoBuildPublishInput[] NoBuildPublishInputs { get; }

        internal string[] PublishInputFiles { get; }

        private readonly Action? _validateCurrentSource;

        private readonly Action<IEnumerable<string>?>? _validateCurrentSourceWithTrackedGeneratedPaths;

        internal void ValidateCurrentSource()
            => ValidateCurrentSource(additionalTrackedGeneratedPaths: null);

        internal void ValidateCurrentSource(IEnumerable<string>? additionalTrackedGeneratedPaths)
        {
            if (_validateCurrentSourceWithTrackedGeneratedPaths is not null)
            {
                _validateCurrentSourceWithTrackedGeneratedPaths(additionalTrackedGeneratedPaths);
                return;
            }
            _validateCurrentSource?.Invoke();
        }
    }

    private sealed class MsiVersionStateWrite
    {
        internal MsiVersionStateWrite(
            string previousContentHash,
            string contentHash,
            bool isContinuous)
        {
            PreviousContentHash = previousContentHash;
            ContentHash = contentHash;
            IsContinuous = isContinuous;
        }

        internal string PreviousContentHash { get; }

        internal string ContentHash { get; }

        internal bool IsContinuous { get; }
    }

    private static void TryDeleteReservation(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch
        {
            // A stale reservation sidecar is safer than silently reusing an artifact identity.
        }
    }

    private sealed class OutputReservation : IDisposable
    {
        private readonly string _path;
        private FileStream? _stream;

        public OutputReservation(FileStream stream, string path)
        {
            _stream = stream;
            _path = path;
        }

        public void Dispose()
        {
            _stream?.Dispose();
            _stream = null;
            TryDeleteReservation(_path);
        }
    }

    private sealed class EmptyReservation : IDisposable
    {
        internal static EmptyReservation Instance { get; } = new();

        public void Dispose()
        {
        }
    }
}
