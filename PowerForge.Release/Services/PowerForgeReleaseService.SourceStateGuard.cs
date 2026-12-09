using System.Text.RegularExpressions;

namespace PowerForge;

internal sealed partial class PowerForgeReleaseService
{
    private static readonly Regex ExactSourceRevisionPattern = new(
        "^[0-9a-fA-F]{40}([0-9a-fA-F]{24})?$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static bool HasPostBuildSourceStateGuard(PowerForgeReleaseRequest request)
        => !string.IsNullOrWhiteSpace(request.ExpectedSourceRevision);

    internal static void IncludeReleaseOutputsInSourceGuard(
        PowerForgeReleaseRequest request, string projectRoot, IEnumerable<string> generatedPaths,
        IEnumerable<string?>? replacedFiles = null)
    {
        if (request.SourceLocalChangesAtStart is not { } openingChanges)
            return;

        string[] outputs = generatedPaths.Where(static path => !string.IsNullOrWhiteSpace(path))
            .Select(path => Path.GetFullPath(Path.Combine(projectRoot, path)))
            .Distinct(SourceTreeLocalChanges.PathComparer)
            .ToArray();
        request.GeneratedProvenancePaths = request.GeneratedProvenancePaths.Concat(outputs)
            .Distinct(SourceTreeLocalChanges.PathComparer).ToArray();
        if (replacedFiles is not null)
        {
            var writtenPaths = replacedFiles.Where(static path => !string.IsNullOrWhiteSpace(path))
                .Select(path => Path.GetFullPath(Path.Combine(projectRoot, path!)));
            request.SourceLocalChangesAtStart = openingChanges.WithoutReplacedUntrackedFiles(writtenPaths);
        }
    }

    private static void BindToolReleaseSourceGuard(PowerForgeReleaseRequest request, string sourceRoot, string? revision)
    {
        if (HasPostBuildSourceStateGuard(request) || revision is null)
            return;

        var localChanges = SourceTreeLocalChanges.TryCaptureCheckout(
                sourceRoot, request.GeneratedProvenancePaths, request.CancellationToken)
            ?? throw new InvalidOperationException("Unable to read the Git status of the tool checkout before the build.");
        request.SourceRepositoryRoot = localChanges.GitRoot;
        request.ExpectedSourceRevision = revision;
        request.SourceLocalChangesAtStart = localChanges;
    }

    internal static void ValidatePostBuildSourceState(PowerForgeReleaseRequest request)
    {
        DotNetPublishPipelineRunner.ValidateGeneratedConfigurationInputs(request.DotNetPublishPlan);
        if (!HasPostBuildSourceStateGuard(request))
            return;
        if (string.IsNullOrWhiteSpace(request.SourceRepositoryRoot))
        {
            throw new InvalidOperationException(
                "ExpectedSourceRevision requires SourceRepositoryRoot for the post-build source-state guard.");
        }

        string expectedRevision = request.ExpectedSourceRevision!.Trim();
        if (!ExactSourceRevisionPattern.IsMatch(expectedRevision))
        {
            throw new InvalidOperationException(
                "ExpectedSourceRevision must be a full 40- or 64-character Git object id.");
        }

        string repositoryRoot = Path.GetFullPath(request.SourceRepositoryRoot!.Trim().Trim('"'));
        GitCommandResult topLevel = GitClient.CreateTrustedSystemClient()
            .ShowTopLevelAsync(repositoryRoot, request.CancellationToken)
            .GetAwaiter()
            .GetResult();
        if (!topLevel.Succeeded || string.IsNullOrWhiteSpace(topLevel.StdOut))
            throw new InvalidOperationException("The post-build source-state guard requires a Git checkout.");

        string actualTopLevel = Path.GetFullPath(topLevel.StdOut.Trim());
        if (!AppleReleaseCoordinator.AppleReleasePathsEqual(actualTopLevel, repositoryRoot))
        {
            throw new InvalidOperationException(
                "SourceRepositoryRoot must identify the actual Git top-level checkout.");
        }

        // ExpectedSourceRevision is an explicit checkout-integrity guard. Keep it
        // about the checkout: package-cache imports and MSBuild provenance are
        // validated by the build and artifact validation lanes and must not be
        // reclassified as working-tree mutations here.
        PublishSourceProvenance.SourceProvenance source =
            PublishSourceProvenance.ReadSourceProvenance(
                repositoryRoot,
                generatedPaths: request.GeneratedProvenancePaths,
                explicitInputPaths: request.SourceInputPaths,
                sourceRootPaths: new[] { repositoryRoot });
        ValidateExpectedSourceSnapshot(source, expectedRevision, request.SourceLocalChangesAtStart);
    }

    /// <summary>
    /// Records the local changes present when a release with a post-build source-state guard starts, so
    /// the guard can reject only changes made during the run.
    /// </summary>
    private void CaptureReleaseSourceLocalChanges(PowerForgeReleaseRequest request)
    {
        if (!HasPostBuildSourceStateGuard(request) ||
            request.SourceLocalChangesAtStart is not null ||
            string.IsNullOrWhiteSpace(request.SourceRepositoryRoot))
            return;

        SourceTreeLocalChanges? localChanges = SourceTreeLocalChanges.TryCaptureCheckout(
            Path.GetFullPath(request.SourceRepositoryRoot!.Trim().Trim('"')),
            request.GeneratedProvenancePaths,
            request.CancellationToken);
        if (localChanges is null)
            throw new InvalidOperationException("Unable to read the Git status of the release checkout before the build.");
        request.SourceLocalChangesAtStart = localChanges;
        if (!localChanges.IsEmpty)
            _logger.Warn(SourceTreeLocalChanges.FormatWarning("The release checkout", localChanges.Paths));
    }

    internal static void ValidateExpectedSourceSnapshot(
        PublishSourceProvenance.SourceProvenance source,
        string expectedRevision,
        SourceTreeLocalChanges? localChangesAtStart)
    {
        if (string.IsNullOrWhiteSpace(source.Revision) ||
            !string.Equals(source.Revision, expectedRevision, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"Release source revision changed after the release build; expected '{expectedRevision}', " +
                $"received '{source.Revision ?? "unknown"}'.");
        }
        if (source.HasIntegrityFailure)
        {
            string reasons = source.IntegrityReasons.Length == 0
                ? "Git could not report the working-tree state"
                : string.Join("; ", source.IntegrityReasons);
            throw new InvalidOperationException(
                "Release source could not be verified. The next publication operation is blocked; earlier lanes may already have published. " +
                $"Reason: {reasons}.");
        }

        // Local changes that were present when the release started are reported and recorded, not
        // rejected. Paths that appeared or changed afterwards mean the source moved during the run.
        string[] changedDuringRun = localChangesAtStart?.FindChangedSince(source.DirtyPaths) ?? Array.Empty<string>();
        if (changedDuringRun.Length > 0)
        {
            throw new InvalidOperationException(
                "Release source changed after the release build started. The next publication operation is blocked; earlier lanes may already have published. " +
                $"Changed paths: {SourceTreeLocalChanges.Describe(changedDuringRun)}.");
        }
    }
}
