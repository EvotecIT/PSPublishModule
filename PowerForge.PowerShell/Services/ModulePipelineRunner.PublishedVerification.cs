using NuGet.Packaging;

namespace PowerForge;

public sealed partial class ModulePipelineRunner
{
    private static void RecordModuleVerification(
        ModulePipelinePlan plan, ModulePipelineRunState state, string operationKey, ModulePublishResult publish)
    {
        if (plan.Release?.Configuration?.VerifyPublished != true || !publish.Succeeded)
            return;

        var target = publish.Destination == PublishDestination.GitHub
            ? GitHubVerificationTarget(publish.UserName, publish.RepositoryName, publish.TagName,
                publish.AssetPaths.Select(static path => Path.GetFileName(path)!))
            : GalleryVerificationTarget(plan.ModuleName, publish.VersionText,
                publish.EffectiveRepositoryPublishSource ?? publish.DiagnosticReport?.PublishSourceUri ?? publish.DiagnosticReport?.RegisteredUri);
        RecordVerificationTargets(state, operationKey, [target]);
    }

    private void CompletePackagePublication(
        ModulePipelinePlan plan, ModulePipelineRunState state, object segment,
        PackageBuildPublishDestination destination, string operationKey)
    {
        if (destination != PackageBuildPublishDestination.NuGet ||
            !state.NuGetPublishResults.TryGetValue(segment, out var result))
            state.PackageBuildResultsBySegment.TryGetValue(segment, out result);

        if (destination == PackageBuildPublishDestination.NuGet &&
            state.SynchronizedReleaseCheckpoint is { } checkpoint)
            checkpoint.NuGetPackageCounts[operationKey] = GetPublishedNuGetPackages(result?.Result.Release).Count();

        if (plan.Release?.Configuration?.VerifyPublished == true)
        {
            var targets = destination == PackageBuildPublishDestination.NuGet
                ? NuGetVerificationTargets(result?.Result.Release)
                : (result?.Result.GitHub.Where(static release => release.Success)
                    .Select(static release => GitHubVerificationTarget(release.Owner, release.Repository, release.TagName, release.AssetNames))
                    .ToArray() ?? Array.Empty<PublishVerificationRequest>());
            RecordVerificationTargets(state, operationKey, targets.Length > 0 ? targets : [UnrecordedVerificationTarget()]);
        }

        SynchronizedReleaseCheckpointStore.MarkSynchronizedReleaseOperationCompleted(_logger, state, operationKey,
            ResolveSynchronizedGitHubReleaseCheckpoints(state, segment, destination, operationKey),
            destination == PackageBuildPublishDestination.NuGet ? "NuGet" : "GitHub");
    }

    private static PublishVerificationRequest[] NuGetVerificationTargets(DotNetRepositoryReleaseResult? release)
    {
        if (release is null)
            return Array.Empty<PublishVerificationRequest>();

        bool isNuGetOrg = Uri.TryCreate(release.PublishSource, UriKind.Absolute, out var source) &&
            PublishVerificationHostService.IsPublicHttpsUri(source) &&
            (source.Host.Equals("nuget.org", StringComparison.OrdinalIgnoreCase) ||
             source.Host.EndsWith(".nuget.org", StringComparison.OrdinalIgnoreCase));

        return GetPublishedNuGetPackages(release)
            .Select(path => NuGetVerificationTarget(path, isNuGetOrg))
            .ToArray();
    }

    private static IEnumerable<string> GetPublishedNuGetPackages(DotNetRepositoryReleaseResult? release)
    {
        if (release is null)
            return Array.Empty<string>();
        return release.PublishedPackages.Concat(release.SkippedDuplicatePackages)
            .Where(static path => path.EndsWith(".nupkg", StringComparison.OrdinalIgnoreCase) &&
                                  !path.EndsWith(".symbols.nupkg", StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase);
    }

    private static PublishVerificationRequest NuGetVerificationTarget(string path, bool isNuGetOrg)
    {
        if (!isNuGetOrg)
            return new PublishVerificationRequest { TargetKind = "NuGet", TargetName = Path.GetFileName(path)! };

        try
        {
            using var package = new PackageArchiveReader(path);
            var identity = package.GetIdentity();
            return new PublishVerificationRequest
            {
                TargetKind = "NuGet",
                TargetName = Path.GetFileName(path)!,
                Destination = "https://api.nuget.org/v3/index.json",
                PackageId = identity.Id,
                NuGetContentHash = package.GetContentHash(CancellationToken.None),
                Version = identity.Version.ToNormalizedString()
            };
        }
        catch (Exception)
        {
            return UnrecordedVerificationTarget(Path.GetFileName(path));
        }
    }

    private static PublishVerificationRequest GitHubVerificationTarget(string? owner, string? repo, string? tag, IEnumerable<string> assets)
    {
        if (string.IsNullOrWhiteSpace(owner) || string.IsNullOrWhiteSpace(repo) || string.IsNullOrWhiteSpace(tag))
            return UnrecordedVerificationTarget();

        return new PublishVerificationRequest
        {
            TargetKind = "GitHub",
            TargetName = $"{owner}/{repo} {tag}",
            Destination = $"https://api.github.com/repos/{Uri.EscapeDataString(owner!)}/{Uri.EscapeDataString(repo!)}/releases/tags/{Uri.EscapeDataString(tag!)}",
            Version = tag,
            ExpectedAssets = assets.Distinct(StringComparer.Ordinal).ToArray()
        };
    }

    private static PublishVerificationRequest GalleryVerificationTarget(string name, string version, string? endpoint)
    {
        bool publicGallery = Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) &&
            PublishVerificationHostService.IsPublicHttpsUri(uri) && uri.IsDefaultPort &&
            (uri.Host.Equals("powershellgallery.com", StringComparison.OrdinalIgnoreCase) ||
             uri.Host.Equals("www.powershellgallery.com", StringComparison.OrdinalIgnoreCase));
        return new PublishVerificationRequest
        {
            TargetKind = "PowerShellRepository",
            TargetName = $"{name} {version}",
            PackageId = name,
            Version = version,
            Destination = publicGallery ? "PSGallery" : null
        };
    }

    private static PublishVerificationRequest UnrecordedVerificationTarget(string? name = null)
        => new() { TargetKind = "Unrecorded", TargetName = name ?? "Earlier or unrecorded publication" };

    private static void RecordVerificationTargets(ModulePipelineRunState state, string operationKey, PublishVerificationRequest[] targets)
    {
        state.VerificationTargets[operationKey] = targets;
        if (state.SynchronizedReleaseCheckpoint is { } checkpoint)
        {
            checkpoint.VerificationTargets ??= new Dictionary<string, PublishVerificationRequest[]>(StringComparer.OrdinalIgnoreCase);
            checkpoint.VerificationTargets[operationKey] = targets;
        }
    }

    private static PublishedReleaseVerificationReport? CreatePublishedVerificationReport(ModulePipelinePlan plan, ModulePipelineRunState state)
    {
        if (plan.Release?.Configuration is not { VerifyPublished: true, PrepareOnly: false } || plan.GateMode is not (null or ConfigurationGateMode.Publish))
            return null;

        var recorded = state.SynchronizedReleaseCheckpoint?.VerificationTargets ?? state.VerificationTargets;
        IEnumerable<PublishVerificationRequest> targets = recorded.Values.SelectMany(static entries => entries);
        if (state.SynchronizedReleaseCheckpoint is { } checkpoint &&
            checkpoint.CompletedOperations.Any(operation => operation != SynchronizedReleaseCheckpointStore.ChangelogOperationKey && !recorded.ContainsKey(operation)))
            targets = targets.Append(UnrecordedVerificationTarget());

        var checks = targets.GroupBy(static target => (target.TargetKind, target.Destination, target.TargetName))
            .Select(group =>
            {
                var target = group.First();
                target.ExpectedAssets = group.SelectMany(static entry => entry.ExpectedAssets)
                    .Distinct(StringComparer.Ordinal).ToArray();
                return new PublishedReleaseVerificationCheck { Target = target };
            })
            .ToArray();
        return checks.Length == 0 ? null : new PublishedReleaseVerificationReport
        {
            ReleaseVersion = state.ReleaseCoordinationResult?.ReleaseVersion ?? FormatReleaseVersion(plan) ?? plan.ResolvedVersion,
            Checks = checks
        };
    }

    private bool TrySavePublishedVerificationReport(ModulePipelinePlan plan, ModulePipelineResult result, ModulePipelineRunState state)
    {
        if (result.PublishedVerification is not { } report || plan.Release?.Configuration is not { } release)
            return true;

        try
        {
            var defaultRoot = Path.Combine(plan.ProjectRoot, "Artefacts", "UploadReady");
            var root = ResolveReleaseStageRoot(plan, release) ?? defaultRoot;
            var fileName = $"published-release-{plan.ModuleName}-{report.ReleaseVersion}.json";
            var path = Path.Combine(root, "metadata", fileName);
            if (plan.DeleteGeneratedStagingAfterRun && state.StagingPathForCleanup is { } staging &&
                PowerShellCompilationPathSafety.IsContained(staging, path))
            {
                path = Path.Combine(defaultRoot, "metadata", fileName);
            }
            PublishedReleaseVerifier.WriteReport(path, report);
            result.PublishedVerificationReportPath = path;
            return true;
        }
        catch (Exception ex)
        {
            if (state.SynchronizedReleaseCheckpoint is not null)
            {
                SynchronizedReleaseCheckpointStore.AppendCoordinatedReleaseLog(_logger, state, $"Release verification · {ex.Message}");
                SynchronizedReleaseCheckpointStore.ReportCoordinatedReleaseStatus(_logger, state, ReleaseStatusKind.Warning, "Release verification",
                    "Could not save the verification report · fix the report directory and run Publish again.");
                _logger.Verbose(ex.Message);
            }
            else
            {
                WarnPublishedVerification($"Publication finished, but the verification report could not be saved: {ex.Message}");
            }
            return false;
        }
    }

    // A fresh publish lane can return a different release from the build retained in
    // ProjectBuildResults. Keep its verification identities without changing build paths.
    internal static void RecordNuGetMetrics(DotNetRepositoryReleaseResult build, DotNetRepositoryReleaseResult publication)
    {
        build.UploadMetrics = publication.NuGetPublication;
        if (build.NuGetPublication is { } metrics)
            metrics.VerificationFileNames = GetPublishedNuGetPackages(publication)
                .Select(path => Path.GetFileName(path)!).ToArray();
    }

    private void VerifyPublishedRelease(ModulePipelinePlan plan, ModulePipelineResult result)
    {
        if (result.PublishedVerification is not { } report || result.PublishedVerificationReportPath is not { } path ||
            plan.Release?.Configuration is not { } release)
            return;

        try
        {
            _logger.Info($"Checking public release destinations. Retry with: powerforge release verify-published --report \"{path}\"");
            var timeout = release.VerificationTimeoutSeconds is int seconds
                ? TimeSpan.FromSeconds(seconds)
                : PublishedReleaseVerifier.DefaultTimeout;
            var targets = report.Checks.Where(check => check.Target.NuGetContentHash != null).ToArray();
            void ReportProgress()
            {
                if (targets.Length == 0) return;
                // Take each observation once so counts stay consistent while workers complete.
                var observations = targets.Select(c => c.Result).ToArray();
                _logger.Info($"NuGet verification: {targets.Length} accepted or duplicate, {observations.Count(r => r?.Indexed == true)} indexed, " +
                    $"{observations.Count(r => r?.Downloaded == true)} downloaded, {observations.Count(r => r?.ContentVerified == true)} content verified.");
            }

            using var stop = new CancellationTokenSource();
            var verification = PublishedReleaseVerifier.VerifyAndSaveAsync(report, path, timeout, stop.Token);
            try
            {
                while (!verification.IsCompleted && Task.WhenAny(verification, Task.Delay(30000)).GetAwaiter().GetResult() != verification)
                    ReportProgress();
            }
            finally
            {
                if (!verification.IsCompleted) stop.Cancel();
                verification.GetAwaiter().GetResult();
            }
            ReportProgress();
            var checks = report.Checks.Where(check => check.Target.TargetKind == "NuGet").ToArray();
            foreach (var build in result.ProjectBuildResults)
            {
                if (build.Result.Release is not { NuGetPublication: { } metrics } packages) continue;
                var names = new HashSet<string>(metrics.VerificationFileNames ??
                    GetPublishedNuGetPackages(packages).Select(path => Path.GetFileName(path)!).ToArray(), StringComparer.OrdinalIgnoreCase);
                metrics.RegistryVerification = checks.Where(c => names.Contains(c.Target.TargetName))
                    .Select(c => c.VerificationDuration).Max();
            }
            foreach (var group in report.Checks.GroupBy(static check => check.Target.TargetKind))
            {
                int total = group.Count();
                int verified = group.Count(PublishedReleaseVerifier.IsVerified);
                string summary = $"Publish verification ({group.Key}): {verified}/{total} verified.";
                if (verified == total) _logger.Success(summary);
                else WarnPublishedVerification(summary + " See the verification report for details.");
            }
        }
        catch (Exception ex)
        {
            WarnPublishedVerification($"Publication finished, but public verification could not complete: {ex.Message}");
        }
    }

    private void WarnPublishedVerification(string message)
    {
        try
        {
            if (_logger is IAdvisoryWarningLogger advisory)
                advisory.WarnAdvisory(message);
            else
                _logger.Warn(message);
        }
        catch
        {
            // Publication is already complete.
        }
    }
}
