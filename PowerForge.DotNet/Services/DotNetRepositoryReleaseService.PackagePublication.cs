using System.Diagnostics;

namespace PowerForge;

public sealed partial class DotNetRepositoryReleaseService
{
    internal static void ApplyPublishedNuGetArtifactOutcomes(
        DotNetRepositoryReleaseResult release,
        NuGetPackagePublishResult publish,
        bool publishSymbolsSeparately = false,
        bool skipDuplicate = true)
    {
        var publishedPrimaryPackages = new HashSet<string>(publish.PublishedItems, StringComparer.OrdinalIgnoreCase);
        var skippedPrimaryPackages = new HashSet<string>(publish.SkippedDuplicateItems, StringComparer.OrdinalIgnoreCase);
        var failedPrimaryPackages = new HashSet<string>(publish.FailedItems, StringComparer.OrdinalIgnoreCase);
        var publishedArtifacts = new HashSet<string>(release.PublishedPackages, StringComparer.OrdinalIgnoreCase);
        var skippedArtifacts = new HashSet<string>(release.SkippedDuplicatePackages, StringComparer.OrdinalIgnoreCase);
        var failedArtifacts = new HashSet<string>(release.FailedPackages, StringComparer.OrdinalIgnoreCase);
        var attemptedPackages = publish.PackagePushResults.Keys
            .Concat(publish.PublishedItems)
            .Concat(publish.FailedItems)
            .Distinct(StringComparer.OrdinalIgnoreCase);
        foreach (var package in attemptedPackages)
        {
            var project = release.Projects.FirstOrDefault(candidate =>
                candidate.Packages.Contains(package, StringComparer.OrdinalIgnoreCase) ||
                candidate.SymbolPackages.Contains(package, StringComparer.OrdinalIgnoreCase));
            var artifacts = GetPublishedArtifacts(
                project,
                package,
                includeCompanionSymbols: !publishSymbolsSeparately);
            if (!publish.PackagePushResults.TryGetValue(package, out var pushResult))
            {
                pushResult = new PackagePushResult
                {
                    Outcome = failedPrimaryPackages.Contains(package)
                        ? PackagePushOutcome.Failed
                        : skippedPrimaryPackages.Contains(package)
                            ? PackagePushOutcome.SkippedDuplicate
                            : publishedPrimaryPackages.Contains(package)
                                ? PackagePushOutcome.Published
                                : PackagePushOutcome.Failed
                };
            }

            var outcomes = ClassifyPublishedArtifacts(artifacts, pushResult, skipDuplicate);
            foreach (var artifact in artifacts)
            {
                if (outcomes[artifact] == PackagePushOutcome.SkippedDuplicate)
                {
                    if (skippedArtifacts.Add(artifact))
                        release.SkippedDuplicatePackages.Add(artifact);
                }
                else if (outcomes[artifact] == PackagePushOutcome.Published)
                {
                    if (publishedArtifacts.Add(artifact))
                        release.PublishedPackages.Add(artifact);
                }
                else if (failedArtifacts.Add(artifact))
                {
                    release.FailedPackages.Add(artifact);
                }
            }
        }
    }

    private bool ExecutePackageSigning(
        DotNetRepositoryReleaseSpec spec,
        DotNetRepositoryReleaseResult result,
        IReadOnlyList<DotNetRepositoryProjectResult> projects,
        string signingCertificateSha256,
        IProjectBuildProgressReporter? progress,
        IProjectBuildProgressReporterV2? detailedProgress)
    {
        var packages = projects
            .Where(project => string.IsNullOrWhiteSpace(project.ErrorMessage))
            .SelectMany(project => project.Packages.Concat(project.SymbolPackages))
            .Where(package => !string.IsNullOrWhiteSpace(package))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (packages.Length == 0)
            return false;

        var items = CreateArtifactProgressItems(
            packages,
            ProjectBuildProgressPhase.PackageSigning,
            detailedProgress);
        progress?.PhaseStarted(ProjectBuildProgressPhase.PackageSigning, packages.Length, "Signing NuGet packages");
        var signedCount = 0;
        var reportedPackages = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var attemptedPackages = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void ReportSigning(string package, int attempt, DotNetNuGetSignResult? outcome)
        {
            attemptedPackages.Add(package);
            var detail = outcome is null
                ? "Signing and timestamping"
                : outcome.Succeeded ? "signed" : outcome.ErrorMessage ?? "signing failed";
            UpdateArtifactProgress(
                detailedProgress,
                items[package],
                outcome is null ? ProjectBuildProgressItemState.Started
                    : outcome.Succeeded ? ProjectBuildProgressItemState.Completed
                    : ProjectBuildProgressItemState.Failed,
                detail,
                outcome?.Duration);
            if (outcome is not null)
            {
                if (reportedPackages.Add(package))
                {
                    signedCount++;
                    if (signedCount == 1 || signedCount % 10 == 0 || signedCount == packages.Length || !outcome.Succeeded)
                        _logger.Info($"NuGet signing {signedCount}/{packages.Length} · {Path.GetFileName(package)} · {(outcome.Succeeded ? "signed" : "failed")}");
                }
            }
            progress?.PhaseUpdated(ProjectBuildProgressPhase.PackageSigning, signedCount, packages.Length,
                $"{Path.GetFileName(package)} — {detail}");
        }

        _logger.Info($"Signing {packages.Length} NuGet package(s)...");
        var watch = Stopwatch.StartNew();
        if (!_signPackages(packages, spec, signingCertificateSha256, ReportSigning, out var failedPackages, out var error))
        {
            watch.Stop();
            result.ErrorMessage = error;
            result.Success = false;
            MarkPackageSigningFailure(projects, failedPackages, error);
            // Unsigned packages are never published, so this ends the release as a failure.
            _logger.Error($"Package signing failed; nothing will be published. {error}");
            foreach (var package in packages)
            {
                if (reportedPackages.Contains(package)) continue;
                bool failed = failedPackages.Contains(package, StringComparer.OrdinalIgnoreCase);
                bool attempted = attemptedPackages.Contains(package);
                UpdateArtifactProgress(
                    detailedProgress,
                    items[package],
                    failed ? attempted ? ProjectBuildProgressItemState.Failed : ProjectBuildProgressItemState.Skipped
                        : ProjectBuildProgressItemState.Completed,
                    failed ? attempted ? error : "not attempted; skipped after signing failure"
                        : "signed; publication blocked by another package signing failure",
                    attempted ? watch.Elapsed : null);
            }

            progress?.PhaseFailed(ProjectBuildProgressPhase.PackageSigning, error);
            return true;
        }

        watch.Stop();
        _logger.Success($"Signed {packages.Length} NuGet package(s) in {OperationDisplay.FormatDuration(watch.Elapsed)}.");
        foreach (var package in packages)
        {
            if (reportedPackages.Contains(package)) continue;
            UpdateArtifactProgress(
                detailedProgress,
                items[package],
                ProjectBuildProgressItemState.Completed,
                "signed",
                watch.Elapsed);
        }

        progress?.PhaseCompleted(ProjectBuildProgressPhase.PackageSigning, $"{packages.Length} package(s) signed");
        return false;
    }

    internal bool ExecuteNuGetPublishing(
        DotNetRepositoryReleaseSpec spec,
        DotNetRepositoryReleaseResult result,
        IReadOnlyList<DotNetRepositoryProjectResult> projects,
        string root,
        IProjectBuildProgressReporter? progress,
        IProjectBuildProgressReporterV2? detailedProgress,
        CancellationToken cancellationToken = default)
    {
        var preflight = ValidatePublishPreflight(projects, spec);
        if (!preflight.Success)
        {
            result.Success = false;
            result.ErrorMessage = preflight.ErrorMessage;
            return true;
        }

        if (!spec.WhatIf && string.IsNullOrWhiteSpace(spec.PublishApiKey))
        {
            result.Success = false;
            result.ErrorMessage = "PublishApiKey is required when Publish is enabled.";
            return true;
        }

        var source = string.IsNullOrWhiteSpace(spec.PublishSource)
            ? "https://api.nuget.org/v3/index.json"
            : spec.PublishSource!.Trim();
        result.PublishSource = source;

        if (spec.WhatIf && spec.HasPendingVersionBindingChanges)
        {
            result.PublishOrderDeferred = true;
            const string message = "NuGet publish ordering is deferred until version bindings are applied and package artifacts are available. Execution will validate the package dependency order before publishing.";
            _logger.Info(message);
            progress?.PhaseStarted(ProjectBuildProgressPhase.NuGetPublish, 0, message);
            progress?.PhaseCompleted(ProjectBuildProgressPhase.NuGetPublish, message);
            return false;
        }

        var limit = ResolvePublishParallelism(spec.PublishParallelism);
        // Keep the existing per-artifact result handling for split symbol outcomes.
        if (!spec.WhatIf && CanScheduleUploads(projects, IsLocalPublishSource(source)) &&
            (!spec.IncludeSymbols || projects.All(project => project.SymbolPackages.Count == 0)))
        {
            // Use the scheduler's buffered logger and cancellation-aware transport unless
            // the caller supplied its own push handler.
            var publication = PublishPrepared(projects, root, spec.PublishApiKey!, source, spec.SkipDuplicate,
                spec.PublishFailFast, spec.IncludeSymbols, limit, spec.RemotePublishAttempted, progress,
                cancellationToken, _pushPackage == PushPackageWithHeartbeat ? null :
                    request => _pushPackage(request.PackagePath, request.ApiKey, request.Source,
                        request.SkipDuplicate, request.SuppressCompanionSymbols, request.WorkingDirectory),
                detailedProgress, outcome =>
                {
                    ApplyPublishedNuGetArtifactOutcomes(result, outcome,
                        publishSymbolsSeparately: !spec.IncludeSymbols, skipDuplicate: spec.SkipDuplicate);
                    if (outcome.Success) return;
                    result.Success = false;
                    result.ErrorMessage ??= outcome.ErrorMessage;
                    foreach (var path in outcome.FailedItems)
                    {
                        var project = projects.First(p => p.Packages.Contains(path, StringComparer.OrdinalIgnoreCase));
                        project.ErrorMessage ??= outcome.ErrorMessage ?? $"Publish failed for {Path.GetFileName(path)}.";
                    }
                }, guardEachUpload: !spec.ShareReleaseValidation,
                metrics: result.UploadMetrics ??= new NuGetPublicationMetrics());
            return !publication.Success && spec.PublishFailFast;
        }

        var publishPlan = CreatePublishPlan(
            projects,
            usePlannedProjectGraph: spec.WhatIf,
            configuration: spec.Configuration,
            packStrategy: spec.PackStrategy,
            includeSymbols: spec.IncludeSymbols,
            packageOutputPath: string.IsNullOrWhiteSpace(spec.OutputPath)
                ? null
                : (Path.IsPathRooted(spec.OutputPath!) ? spec.OutputPath : Path.GetFullPath(Path.Combine(root, spec.OutputPath!))),
            progress: progress,
            cancellationToken: cancellationToken);
        var orderedProjects = publishPlan.OrderedProjects;
        var publishSymbolsSeparately = spec.IncludeSymbols && IsLocalPublishSource(source);
        var packages = GetPackagesForPublish(orderedProjects, publishSymbolsSeparately).ToArray();
        var packageLookup = orderedProjects
            .SelectMany(project => (publishSymbolsSeparately
                    ? project.Packages.Concat(project.SymbolPackages)
                    : project.Packages)
                .Select(package => new { Package = package, Project = project }))
            .GroupBy(entry => entry.Package, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.First().Project, StringComparer.OrdinalIgnoreCase);

        var watch = Stopwatch.StartNew();
        var items = CreateArtifactProgressItems(
            packages,
            ProjectBuildProgressPhase.NuGetPublish,
            detailedProgress);
        progress?.PhaseStarted(ProjectBuildProgressPhase.NuGetPublish, packages.Length, "Publishing package artifacts");
        var completed = 0;
        var unavailablePackageIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var package in packages)
        {
            var item = items[package];
            UpdateArtifactProgress(
                detailedProgress,
                item,
                ProjectBuildProgressItemState.Started,
                spec.WhatIf ? "planning publish" : "publishing");
            progress?.PhaseUpdated(ProjectBuildProgressPhase.NuGetPublish, completed, packages.Length, Path.GetFileName(package));
            packageLookup.TryGetValue(package, out var project);
            var artifacts = GetPublishedArtifacts(
                project,
                package,
                includeCompanionSymbols: !publishSymbolsSeparately);
            if (spec.WhatIf)
            {
                result.PublishedPackages.AddRange(artifacts);
                UpdateArtifactProgress(detailedProgress, item, ProjectBuildProgressItemState.Completed, "would publish");
                completed++;
                continue;
            }

            var projectPackageId = project is null ? null : GetEffectivePackageId(project);
            var unavailableDependencies = projectPackageId is null ||
                                          !publishPlan.DependenciesByPackageId.TryGetValue(projectPackageId, out var dependencies)
                ? Array.Empty<string>()
                : dependencies.Where(unavailablePackageIds.Contains).OrderBy(value => value, StringComparer.OrdinalIgnoreCase).ToArray();
            if (projectPackageId is not null &&
                (unavailablePackageIds.Contains(projectPackageId) || unavailableDependencies.Length > 0))
            {
                var reason = unavailableDependencies.Length > 0
                    ? $"required selected package(s) {string.Join(", ", unavailableDependencies)} did not publish successfully"
                    : "an earlier artifact for this project did not publish successfully";
                var message = $"Publish blocked for {projectPackageId}: {reason}.";
                result.Success = false;
                unavailablePackageIds.Add(projectPackageId);
                foreach (var artifact in artifacts)
                {
                    if (!result.FailedPackages.Contains(artifact, StringComparer.OrdinalIgnoreCase))
                        result.FailedPackages.Add(artifact);
                }
                _logger.Warn(message);
                if (project is not null && string.IsNullOrWhiteSpace(project.ErrorMessage))
                    project.ErrorMessage = message;
                UpdateArtifactProgress(detailedProgress, item, ProjectBuildProgressItemState.Failed, message);
                completed++;
                if (spec.PublishFailFast)
                {
                    result.ErrorMessage = message;
                    return true;
                }

                continue;
            }

            if (publishSymbolsSeparately &&
                !CanPublishSymbolPackage(
                    package,
                    (IEnumerable<string>?)project?.Packages ?? Array.Empty<string>(),
                    primaryPackage =>
                        result.PublishedPackages.Contains(primaryPackage, StringComparer.OrdinalIgnoreCase) ||
                        result.SkippedDuplicatePackages.Contains(primaryPackage, StringComparer.OrdinalIgnoreCase),
                    out var primaryPackage))
            {
                var blocked = CreateBlockedCompanionResult(package, primaryPackage);
                result.Success = false;
                result.FailedPackages.Add(package);
                _logger.Warn(blocked.Message!);
                if (project is not null && string.IsNullOrWhiteSpace(project.ErrorMessage))
                    project.ErrorMessage = blocked.Message;
                UpdateArtifactProgress(detailedProgress, item, ProjectBuildProgressItemState.Failed, blocked.Message);
                completed++;
                if (spec.PublishFailFast)
                {
                    result.ErrorMessage = blocked.Message;
                    return true;
                }

                continue;
            }

            _logger.Info($"Publishing {Path.GetFileName(package)}...");
            var packageWatch = Stopwatch.StartNew();
            spec.RemotePublishAttempted?.Invoke();
            var suppressSymbols = !spec.IncludeSymbols || publishSymbolsSeparately;
            var pushResult = _pushPackage == PushPackageWithHeartbeat && spec.RemotePublishAttempted != null
                ? PushPackage(new DotNetNuGetPushRequest(package, spec.PublishApiKey!, source, spec.SkipDuplicate,
                    root, timeout: null, suppressSymbols) { BeforeRetry = spec.RemotePublishAttempted }, cancellationToken, _logger)
                : _pushPackage(package, spec.PublishApiKey!, source, spec.SkipDuplicate, suppressSymbols, root);
            packageWatch.Stop();
            var outcomes = ClassifyPublishedArtifacts(artifacts, pushResult, spec.SkipDuplicate);
            foreach (var artifact in artifacts)
            {
                switch (outcomes[artifact])
                {
                    case PackagePushOutcome.SkippedDuplicate:
                        result.SkippedDuplicatePackages.Add(artifact);
                        _logger.Info($"Skipped duplicate {Path.GetFileName(artifact)} in {OperationDisplay.FormatDuration(packageWatch.Elapsed)}; package already exists in the feed.");
                        break;
                    case PackagePushOutcome.Published:
                        result.PublishedPackages.Add(artifact);
                        _logger.Success($"Published {Path.GetFileName(artifact)} in {OperationDisplay.FormatDuration(packageWatch.Elapsed)}.");
                        break;
                    default:
                        result.FailedPackages.Add(artifact);
                        // A failed push always fails the release; without fail-fast the remaining packages are still pushed.
                        _logger.Error(
                            $"NuGet push failed for {artifact} after {OperationDisplay.FormatDuration(packageWatch.Elapsed)}: {pushResult.Message}" +
                            (spec.PublishFailFast ? string.Empty : " Continuing with the remaining packages."));
                        break;
                }
            }

            var failures = artifacts
                .Where(artifact => outcomes[artifact] == PackagePushOutcome.Failed)
                .ToArray();
            if (failures.Length > 0)
            {
                UpdateArtifactProgress(
                    detailedProgress,
                    item,
                    ProjectBuildProgressItemState.Failed,
                    pushResult.Message,
                    packageWatch.Elapsed);
                result.Success = false;
                if (project is not null && string.IsNullOrWhiteSpace(project.ErrorMessage))
                    project.ErrorMessage = $"Publish failed for {string.Join(", ", failures.Select(Path.GetFileName))}: {pushResult.Message}";
                if (projectPackageId is not null &&
                    project is not null &&
                    failures.Any(failure => project.Packages.Contains(failure, StringComparer.OrdinalIgnoreCase)))
                {
                    unavailablePackageIds.Add(projectPackageId);
                }
                if (spec.PublishFailFast)
                {
                    if (string.IsNullOrWhiteSpace(result.ErrorMessage))
                        result.ErrorMessage = $"Publish failed for {string.Join(", ", failures.Select(Path.GetFileName))}.";
                    return true;
                }
            }
            else
            {
                var skipped = artifacts.All(artifact => outcomes[artifact] == PackagePushOutcome.SkippedDuplicate);
                UpdateArtifactProgress(
                    detailedProgress,
                    item,
                    ProjectBuildProgressItemState.Completed,
                    skipped ? "already existed" : "published",
                    packageWatch.Elapsed);
            }

            completed++;
        }

        watch.Stop();
        var summary = spec.WhatIf
            ? $"NuGet publish plan prepared in {OperationDisplay.FormatDuration(watch.Elapsed)} ({result.PublishedPackages.Count} package artifact(s) would be published)."
            : $"NuGet publish phase completed in {OperationDisplay.FormatDuration(watch.Elapsed)} ({result.PublishedPackages.Count} published, {result.SkippedDuplicatePackages.Count} skipped duplicate, {result.FailedPackages.Count} failed).";
        if (result.FailedPackages.Count == 0)
        {
            _logger.Success(summary);
            progress?.PhaseCompleted(ProjectBuildProgressPhase.NuGetPublish, summary);
        }
        else
        {
            _logger.Warn(summary);
            progress?.PhaseFailed(ProjectBuildProgressPhase.NuGetPublish, summary);
        }

        return false;
    }
}
