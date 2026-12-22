using static PowerForge.DotNetPublishPipelineRunner;

namespace PowerForge;

/// <summary>
/// Reads Git source state for release provenance: revision, dirty paths and integrity failures.
/// </summary>
internal static partial class PublishSourceProvenance
{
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
        // Keep both snapshots around scope evaluation. Only independent, read-only
        // Git commands within a snapshot can run together. Never reuse a previous
        // admission's view of the index, checkout, or replacement refs.
        string? replacementRefs = null, trackedStatus = null, untrackedOutput = null;
        const string replacementCommand = "for-each-ref --format=\"%(refname)\" refs/replace";
        const string trackedCommand = "status --porcelain=v1 -z --untracked-files=no --ignore-submodules=none";
        const string othersCommand = "ls-files --others --exclude-standard -z";
        var hasWriterContext = cleanTrackedGeneratedProvenanceState is not null
            && !string.IsNullOrWhiteSpace(msiReservationOwner);
        Parallel.Invoke(
            () => replacementRefs = ReadGitRawText(gitRoot!, replacementCommand),
            () => trackedStatus = ReadGitRawText(gitRoot!, trackedCommand),
            () => { if (!hasWriterContext) untrackedOutput = ReadGitRawText(gitRoot!, othersCommand); });
        if (hasWriterContext && trackedStatus is not null)
        {
            trackedGeneratedPaths = MsiVersionStateLedger.GetVerifiedMsiVersionStateWrites(
                projectRoot,
                cleanTrackedGeneratedProvenanceState!,
                msiReservationOwner!,
                trackedStatus);
        }

        var finalTrackedStatus = hasWriterContext
            ? ReadGitRawText(gitRoot!, trackedCommand)
            : trackedStatus;
        if (hasWriterContext) untrackedOutput = ReadGitRawText(gitRoot!, othersCommand);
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
        string? postEvaluationTrackedStatus = null, postEvaluationUntrackedOutput = null, finalReplacementRefs = null;
        Parallel.Invoke(
            () => finalReplacementRefs = ReadGitRawText(gitRoot!, replacementCommand),
            () => postEvaluationTrackedStatus = ReadGitRawText(gitRoot!, trackedCommand),
            () => postEvaluationUntrackedOutput = ReadGitRawText(gitRoot!, othersCommand));
        bool replacementRefQueryFailed = replacementRefs is null || finalReplacementRefs is null;
        bool hasReplacementRefs = !string.IsNullOrWhiteSpace(replacementRefs) || !string.IsNullOrWhiteSpace(finalReplacementRefs);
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
            .Distinct(DotNetPublishPaths.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal)
            .OrderBy(path => path, DotNetPublishPaths.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal)
            .ToArray();
        string[] dirtyPaths = (trackedSourceChanges ?? Array.Empty<string>())
            .Concat(untrackedSourceFiles)
            .Distinct(DotNetPublishPaths.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal)
            .OrderBy(path => path, DotNetPublishPaths.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal)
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
        var comparison = DotNetPublishPaths.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        string[] generated = (generatedPaths ?? Array.Empty<string>())
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .Select(path => Path.GetFullPath(Path.IsPathRooted(path)
                ? path
                : Path.Combine(projectRoot, path)))
            .Distinct(DotNetPublishPaths.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal)
            .ToArray();
        foreach (string inputPath in inputPaths ?? Array.Empty<string>())
        {
            if (string.IsNullOrWhiteSpace(inputPath))
                continue;
            string input = Path.GetFullPath(Path.IsPathRooted(inputPath)
                ? inputPath
                : Path.Combine(projectRoot, inputPath));
            if (generated.Any(path => PathContainment.IsWithin(path, input, comparison: comparison)))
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
            DotNetPublishPaths.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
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
            if (PathLinks.HasReparsePointBelowRoot(fullPath, gitRoot))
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
            DotNetPublishPaths.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        if (HasGeneratedOutputInputOverlap(projectRoot, generatedPaths, buildInputs))
            return new[] { "a generated output overlaps an evaluated build input" };
        string[] untrustedProjectDirectories = projectDirectories
            .Where(directory => !IsBuildProjectDirectoryAdmitted(
                directory,
                projectRoot,
                gitRoot,
                reparsePointCache))
            .OrderBy(path => path, DotNetPublishPaths.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal)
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
            .OrderBy(path => path, DotNetPublishPaths.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal)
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
            .Distinct(DotNetPublishPaths.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal)
            .OrderBy(path => path, DotNetPublishPaths.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal)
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
        var comparison = DotNetPublishPaths.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (!string.Equals(fullDirectory, fullGitRoot, comparison) &&
            ToGitRelativeExclusion(projectRoot, gitRoot, fullDirectory) is null)
        {
            return false;
        }
        return !PathLinks.HasReparsePointBelowRoot(fullDirectory, fullGitRoot, reparsePointCache);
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
        return !PathLinks.HasReparsePointBelowRoot(fullPath, gitRoot, reparsePointCache);
    }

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
}
