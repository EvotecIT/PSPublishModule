using System.Diagnostics;

namespace PowerForge;

internal sealed class ProjectBuildWorkflowService
{
    private readonly ILogger _logger;
    private readonly ProjectBuildSupportService _support;
    private readonly Func<DotNetRepositoryReleaseSpec, Action<DotNetReleaseBuildAssemblySigningRequest>?, Action<DotNetReleaseBuildAssemblySigningPreflightRequest>?, IProjectBuildProgressReporter?, CancellationToken, DotNetRepositoryReleaseResult> _executeRelease;
    private readonly Func<ProjectBuildGitHubPublishRequest, ProjectBuildGitHubPublishSummary> _publishGitHub;
    private readonly Func<ProjectBuildConfiguration, DotNetRepositoryReleaseResult, string, string?> _validateGitHubPreflight;
    private readonly Action<DotNetReleaseBuildAssemblySigningRequest>? _signAssemblies;
    private readonly Action<DotNetReleaseBuildAssemblySigningPreflightRequest>? _validateAssemblySigning;

    public ProjectBuildWorkflowService(
        ILogger logger,
        Func<DotNetRepositoryReleaseSpec, DotNetRepositoryReleaseResult>? executeRelease = null,
        Func<ProjectBuildGitHubPublishRequest, ProjectBuildGitHubPublishSummary>? publishGitHub = null,
        Func<ProjectBuildConfiguration, DotNetRepositoryReleaseResult, string, string?>? validateGitHubPreflight = null,
        Action<DotNetReleaseBuildAssemblySigningRequest>? signAssemblies = null,
        Action<DotNetReleaseBuildAssemblySigningPreflightRequest>? validateAssemblySigning = null)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _support = new ProjectBuildSupportService(_logger);
        _executeRelease = executeRelease is null
            ? (spec, signing, preflight, progress, cancellationToken) => new DotNetRepositoryReleaseService(_logger).Execute(spec, signing, preflight, progress, cancellationToken)
            : (spec, _, _, _, _) => executeRelease(spec);
        _publishGitHub = publishGitHub ?? (request => new ProjectBuildGitHubPublisher(_logger).Publish(request));
        _validateGitHubPreflight = validateGitHubPreflight ?? ((config, plan, token) =>
            new ProjectBuildGitHubPreflightService(_logger).Validate(config, plan, token));
        _signAssemblies = signAssemblies;
        _validateAssemblySigning = validateAssemblySigning;
    }

    public ProjectBuildWorkflowResult Execute(
        ProjectBuildConfiguration config,
        string configDir,
        ProjectBuildPreparedContext preparation,
        bool executeBuild,
        Action? remotePublishAttempted = null,
        bool coordinatedReleaseCheckpointActive = false,
        IProjectBuildProgressReporter? progress = null,
        CancellationToken cancellationToken = default,
        bool deferPublishing = false)
    {
        if (config is null)
            throw new ArgumentNullException(nameof(config));
        if (string.IsNullOrWhiteSpace(configDir))
            throw new ArgumentException("Configuration directory is required.", nameof(configDir));
        if (preparation is null)
            throw new ArgumentNullException(nameof(preparation));

        // Only a run that publishes itself saves its version changes; plans, local builds,
        // staging and deferred publication leave them to whoever publishes.
        var publishes = executeBuild &&
                        !preparation.PlanOnly &&
                        !deferPublishing &&
                        !preparation.StageNuget &&
                        (preparation.PublishNuget || preparation.PublishGitHub);
        // A mutating run holds the workspace lease from before the snapshot until the commit is
        // done, so another run cannot stamp the same files in between.
        using var operationLock = executeBuild && !preparation.PlanOnly
            ? ProjectBuildOperationLock.Acquire(preparation)
            : null;
        using var versionCommit = ReleaseVersionCommitSession.Begin(
            _logger,
            string.IsNullOrWhiteSpace(preparation.RootPath) ? configDir : preparation.RootPath,
            config.CommitVersionChanges ?? ReleaseVersionCommitMode.Off,
            publishes);
        ProjectBuildWorkflowResult workflow;
        try
        {
            workflow = ExecuteWorkflow(
                config,
                configDir,
                preparation,
                executeBuild,
                remotePublishAttempted,
                coordinatedReleaseCheckpointActive,
                progress,
                cancellationToken,
                deferPublishing);
        }
        catch
        {
            versionCommit.Complete(releaseSucceeded: false, config.GitHubRepositoryName, version: null);
            throw;
        }

        var release = workflow.Result.Release;
        workflow.VersionCommit = versionCommit.Complete(
            workflow.Result.Success,
            config.GitHubRepositoryName,
            ResolveReleaseVersion(config, release),
            release is null
                ? null
                : release.Projects.Select(static project => project.NewVersion)
                    .Concat(release.ResolvedVersionsByProject.Values)
                    .Concat(new[] { release.ResolvedVersion }));
        return workflow;
    }

    private static void VerifyChangelogVersion(ProjectBuildConfiguration config, DotNetRepositoryReleaseResult release, string preparedVersion)
    {
        if (!PackageVersionUtility.TryNormalizeExact(ResolveReleaseVersion(config, release), out var actualVersion) ||
            !string.Equals(preparedVersion, actualVersion, StringComparison.OrdinalIgnoreCase))
        {
            throw new ReleasePreflightException($"The package build no longer resolves the prepared changelog version {preparedVersion}.",
                "Align the effective package version and the release version, then run Publish again.");
        }
    }

    private static string? ResolveReleaseVersion(ProjectBuildConfiguration config, DotNetRepositoryReleaseResult? release)
    {
        if (release is null)
            return null;

        var primary = config.GitHubPrimaryProject;
        if (!string.IsNullOrWhiteSpace(primary))
        {
            var project = release.Projects.FirstOrDefault(candidate =>
                string.Equals(candidate.ProjectName, primary, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(candidate.PackageId, primary, StringComparison.OrdinalIgnoreCase));
            if (!string.IsNullOrWhiteSpace(project?.NewVersion))
                return project!.NewVersion;
        }

        var versions = release.Projects
            .Where(static project => project.IsPackable && !string.IsNullOrWhiteSpace(project.NewVersion))
            .Select(static project => project.NewVersion!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        return versions.Length == 1 ? versions[0] : null;
    }

    private ProjectBuildWorkflowResult ExecuteWorkflow(
        ProjectBuildConfiguration config,
        string configDir,
        ProjectBuildPreparedContext preparation,
        bool executeBuild,
        Action? remotePublishAttempted,
        bool coordinatedReleaseCheckpointActive,
        IProjectBuildProgressReporter? progress,
        CancellationToken cancellationToken,
        bool deferPublishing)
    {

        var spec = preparation.Spec ?? throw new ArgumentException("Prepared spec is required.", nameof(preparation));
        spec.WhatIf = true;
        progress?.PhaseStarted(ProjectBuildProgressPhase.Plan, 1, "Discovering projects and resolving versions");
        var planWatch = Stopwatch.StartNew();
        cancellationToken.ThrowIfCancellationRequested();
        var preflightProgress = executeBuild && !preparation.PlanOnly && progress is not null
            ? new ProjectBuildPlanProgressReporter(progress)
            : progress;
        var plan = _executeRelease(spec, _signAssemblies, _validateAssemblySigning, preflightProgress, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        planWatch.Stop();
        if (plan.Success)
        {
            _logger.Success($"Project build plan prepared in {DotNetRepositoryReleaseService.FormatDuration(planWatch.Elapsed)}.");
            progress?.PhaseCompleted(
                ProjectBuildProgressPhase.Plan,
                $"{plan.Projects.Count} project(s), {plan.Projects.Count(project => project.IsPackable)} packable, {DotNetRepositoryReleaseService.FormatDuration(planWatch.Elapsed)}");
        }
        else
        {
            _logger.Warn($"Project build plan failed after {DotNetRepositoryReleaseService.FormatDuration(planWatch.Elapsed)}.");
            progress?.PhaseFailed(ProjectBuildProgressPhase.Plan, plan.ErrorMessage);
        }

        var preflightErrors = new List<string>();
        if (!plan.Success)
            preflightErrors.Add(plan.ErrorMessage ?? "Plan/preflight validation failed.");
        else if (TryCreateReusablePlanVersions(plan.ResolvedVersionsByProject, out var reusablePlanVersions) &&
                 (spec.VersionBindings is null || spec.VersionBindings.Count == 0))
        {
            spec.PlannedVersionsByProject = reusablePlanVersions;
            _logger.Info($"Reusing {plan.ResolvedVersionsByProject.Count} resolved project version(s) from the plan for release execution.");
        }
        else if (plan.ResolvedVersionsByProject.Count > 0)
        {
            spec.PlannedVersionsByProject = null;
            _logger.Info("Release execution will re-evaluate effective project versions because the plan cannot be reused safely.");
        }

        if (!executeBuild || preparation.PlanOnly)
        {
            _support.TryWritePlan(plan, preparation.PlanOutputPath);
            return new ProjectBuildWorkflowResult
            {
                Result = CreateResult(preflightErrors, plan)
            };
        }

        var preflightError = _support.ValidatePreflight(
            preparation.PublishNuget,
            preparation.PublishGitHub,
            preparation.CreateReleaseZip || preparation.StageNuget,
            preparation.PublishApiKey,
            preparation.GitHubToken,
            config.GitHubUsername,
            config.GitHubRepositoryName);
        if (!string.IsNullOrWhiteSpace(preflightError))
            preflightErrors.Add(preflightError!);

        var gitHubToken = preparation.PublishGitHub ? preparation.GitHubToken : null;
        if (preparation.PublishGitHub && coordinatedReleaseCheckpointActive)
        {
            var retrySafetyError = ProjectBuildGitHubRetrySafety.Validate(config, plan);
            if (!string.IsNullOrWhiteSpace(retrySafetyError))
                preflightErrors.Add(retrySafetyError!);
        }

        if (preparation.PublishGitHub && preflightErrors.Count == 0)
        {
            var gitHubPreflightError = _validateGitHubPreflight(config, plan, gitHubToken!);
            if (!string.IsNullOrWhiteSpace(gitHubPreflightError))
                preflightErrors.Add(gitHubPreflightError!);
        }

        ReleaseChangelog? changelog = null;
        string? preparedChangelogVersion = null;
        if (preflightErrors.Count == 0 && !deferPublishing && !preparation.StageNuget && !coordinatedReleaseCheckpointActive &&
            (preparation.PublishNuget || preparation.PublishGitHub) && config.Changelog is { } configuration)
        {
            try
            {
                string? version = ResolveReleaseVersion(config, plan);
                if (!PackageVersionUtility.TryNormalizeExact(version, out var exactVersion))
                    throw new ReleasePreflightException("The changelog requires one release version.",
                        "Configure a shared version or set the primary project for the release.");
                var root = ReleaseSourceCommit.FindRepositoryRoot(preparation.RootPath ?? configDir)
                    ?? (preparation.RootPath ?? configDir);
                changelog = ReleaseChangelog.Prepare(configuration, root, exactVersion, DateTimeOffset.UtcNow);
                changelog.VerifyUnchangedForPublication(changelog.OriginalHash);
                preparedChangelogVersion = exactVersion;
                spec.VerifyReleaseVersionBeforePublishing = result => VerifyChangelogVersion(config, result, exactVersion);
            }
            catch (ReleasePreflightException ex)
            {
                preflightErrors.Add(ex.Message);
            }
        }

        if (preflightErrors.Count > 0)
        {
            return new ProjectBuildWorkflowResult
            {
                Result = CreateResult(preflightErrors, plan)
            };
        }

        if (!string.IsNullOrWhiteSpace(preparation.StagingPath))
            _support.PrepareStaging(preparation.StagingPath!, config.CleanStaging ?? false);
        ProjectBuildSupportService.EnsureDirectory(preparation.OutputPath);
        ProjectBuildSupportService.EnsureDirectory(preparation.ReleaseZipOutputPath);
        _support.TryWritePlan(plan, preparation.PlanOutputPath);

        spec.WhatIf = false;
        spec.RemotePublishAttempted = remotePublishAttempted;
        var releaseWatch = Stopwatch.StartNew();
        cancellationToken.ThrowIfCancellationRequested();
        var release = _executeRelease(spec, _signAssemblies, _validateAssemblySigning, progress, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        releaseWatch.Stop();
        string? releaseFailureReport = release is null
            ? "Project build failed. Cause: The release pipeline returned no result."
            : release.Success
                ? null
                : new DotNetRepositoryReleaseSummaryService().CreateFailureReport(release);
        if (release is not null && release.Success)
            _logger.Success($"Project build release execution completed in {DotNetRepositoryReleaseService.FormatDuration(releaseWatch.Elapsed)}.");
        else
            _logger.Error(
                $"Project build release execution failed after {DotNetRepositoryReleaseService.FormatDuration(releaseWatch.Elapsed)}. " +
                releaseFailureReport);

        var result = new ProjectBuildResult { Release = release };
        if (release is { Success: true } && preparedChangelogVersion is not null)
        {
            try
            {
                VerifyChangelogVersion(config, release, preparedChangelogVersion);
            }
            catch (ReleasePreflightException error)
            {
                result.ErrorMessage = error.Message;
                return new ProjectBuildWorkflowResult { Result = result };
            }
        }

        if (release is null || !release.Success)
        {
            result.Success = false;
            result.ErrorMessage = releaseFailureReport;
            return new ProjectBuildWorkflowResult { Result = result };
        }

        if (!preparation.PublishGitHub || deferPublishing)
        {
            changelog?.Apply();
            result.Success = true;
            return new ProjectBuildWorkflowResult { Result = result };
        }

        string[]? stagedAssets = null;
        using var stagingSnapshot = preparation.StageNuget
            ? ModulePackagePublicationSnapshot.Create(ModulePackageReleaseCheckpointService.CreatePublicationRelease(
                release, releaseAssets: null, requireStagedAssets: false))
            : null;
        if (preparation.StageNuget)
        {
            var manifest = new NuGetTrustedPublishingService(_logger).StageAsync(stagingSnapshot!.Release, cancellationToken).GetAwaiter().GetResult();
            stagedAssets = stagingSnapshot.Release.Projects.Where(p => p.IsPackable).SelectMany(p => p.Packages.Concat(p.SymbolPackages))
                .Concat(new[] { manifest }).Distinct(StringComparer.Ordinal).ToArray();
        }

        gitHubToken ??= preparation.GitHubToken;
        if (string.IsNullOrWhiteSpace(gitHubToken))
        {
            result.Success = false;
            result.ErrorMessage = "GitHub access token is required for GitHub publishing.";
            return new ProjectBuildWorkflowResult { Result = result };
        }

        if (string.IsNullOrWhiteSpace(config.GitHubUsername) || string.IsNullOrWhiteSpace(config.GitHubRepositoryName))
        {
            result.Success = false;
            result.ErrorMessage = "GitHubUsername and GitHubRepositoryName are required for GitHub publishing.";
            return new ProjectBuildWorkflowResult { Result = result };
        }

        var gitHubWatch = Stopwatch.StartNew();
        progress?.PhaseStarted(ProjectBuildProgressPhase.GitHubPublish, 1, "Publishing GitHub release");
        stagingSnapshot?.ValidateUnchanged();
        remotePublishAttempted?.Invoke();
        var publishSummary = _publishGitHub(new ProjectBuildGitHubPublishRequest
        {
            Owner = config.GitHubUsername!,
            Repository = config.GitHubRepositoryName!,
            Token = gitHubToken!,
            Release = release,
            ReleaseMode = config.GitHubReleaseMode ?? "Single",
            IncludeProjectNameInTag = config.GitHubIncludeProjectNameInTag,
            IsPreRelease = config.GitHubIsPreRelease,
            IsDraft = preparation.StageNuget,
            StagedNuGetAssets = stagedAssets,
            GenerateReleaseNotes = config.GitHubGenerateReleaseNotes,
            ReleaseNotes = config.CoordinatedReleaseNotes ?? changelog?.Notes,
            AcceptGeneratedNotesOnReuse = config.CoordinatedReleaseNotes is not null,
            PublishFailFast = spec.PublishFailFast,
            ReleaseName = config.GitHubReleaseName,
            TagName = config.GitHubTagName,
            TagTemplate = config.GitHubTagTemplate,
            PrimaryProject = config.GitHubPrimaryProject,
            TagConflictPolicy = preparation.StageNuget ? "Fail" : config.GitHubTagConflictPolicy,
            Progress = progress as IProjectBuildProgressReporterV2
        });
        gitHubWatch.Stop();
        if (publishSummary.Success)
        {
            _logger.Success($"GitHub publish completed in {DotNetRepositoryReleaseService.FormatDuration(gitHubWatch.Elapsed)}.");
            progress?.PhaseCompleted(
                ProjectBuildProgressPhase.GitHubPublish,
                $"{publishSummary.Results.Count} release result(s), {DotNetRepositoryReleaseService.FormatDuration(gitHubWatch.Elapsed)}");
        }
        else
        {
            _logger.Warn($"GitHub publish failed after {DotNetRepositoryReleaseService.FormatDuration(gitHubWatch.Elapsed)}.");
            progress?.PhaseFailed(ProjectBuildProgressPhase.GitHubPublish, publishSummary.ErrorMessage);
        }

        result.GitHub.AddRange(publishSummary.Results);
        result.Success = publishSummary.Success;
        result.ErrorMessage = publishSummary.ErrorMessage;
        if (result.ErrorMessage is null)
            result.Success = result.GitHub.Count == 0 || result.GitHub.TrueForAll(gitHub => gitHub.Success);

        if (result.Success)
            changelog?.Apply();
        return new ProjectBuildWorkflowResult
        {
            Result = result,
            GitHubPublishSummary = publishSummary
        };
    }

    private static bool TryCreateReusablePlanVersions(
        IReadOnlyDictionary<string, string> resolvedVersions,
        out Dictionary<string, string> reusableVersions)
    {
        reusableVersions = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (resolvedVersions.Count == 0)
            return false;

        foreach (var pair in resolvedVersions)
        {
            if (!PackageVersionUtility.TryNormalizeExact(pair.Value, out var normalized))
            {
                reusableVersions.Clear();
                return false;
            }

            reusableVersions[pair.Key] = normalized;
        }

        return true;
    }

    private static ProjectBuildResult CreateResult(IReadOnlyCollection<string> errors, DotNetRepositoryReleaseResult plan)
    {
        return new ProjectBuildResult
        {
            Success = errors.Count == 0,
            ErrorMessage = errors.Count == 0 ? null : string.Join(Environment.NewLine, errors),
            Release = plan
        };
    }
}
