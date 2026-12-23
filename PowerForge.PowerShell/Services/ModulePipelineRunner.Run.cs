namespace PowerForge;

public sealed partial class ModulePipelineRunner
{
    /// <summary>
    /// Executes the pipeline described by <paramref name="spec"/>.
    /// </summary>
    public ModulePipelineResult Run(ModulePipelineSpec spec)
    {
        EnsureDocumentationGateConfigured(spec);
        DependencyResolver.EnsureRequiredModuleOnlineResolutionToolInstalledIfNeededForRun(spec);
        var plan = Plan(spec);
        return Run(spec, plan, progress: null, preflightPrecomputedPlan: false);
    }

    /// <summary>
    /// Executes the pipeline described by <paramref name="spec"/> using a precomputed <paramref name="plan"/>.
    /// </summary>
    public ModulePipelineResult Run(ModulePipelineSpec spec, ModulePipelinePlan plan, IModulePipelineProgressReporter? progress = null)
        => Run(spec, plan, progress, preflightPrecomputedPlan: true);

    private ModulePipelineResult Run(
        ModulePipelineSpec spec,
        ModulePipelinePlan plan,
        IModulePipelineProgressReporter? progress,
        bool preflightPrecomputedPlan)
    {
        if (spec is null) throw new ArgumentNullException(nameof(spec));
        if (plan is null) throw new ArgumentNullException(nameof(plan));
        if (plan.Release?.Configuration is { VerifyPublished: true, VerificationTimeoutSeconds: < 1 or > 86400 })
            throw new InvalidOperationException("Release VerificationTimeoutSeconds must be between 1 and 86400.");

        if (plan.Release?.Configuration is { PrepareOnly: true } prepare &&
            (!prepare.SynchronizeModuleVersion || prepare.ResumeIncompleteRelease ||
             prepare.ReusePreparedPackages || plan.ReleaseCheckpoint || plan.RequireReleaseSourceUnchanged ||
             plan.GenerateReleaseProvenance || plan.GateMode is not (null or ConfigurationGateMode.Publish) ||
             !PublishesFromThisRun(plan)))
            throw new InvalidOperationException("PrepareOnly requires a synchronized publish plan without resume, package reuse or controlled provenance.");

        using var signing = (_hostedOperations as PowerShellModulePipelineHostedOperations)?.BeginSigning();
        using var versionCommit = ReleaseVersionCommitSession.Begin(
            _logger,
            plan.ProjectRoot,
            plan.Release?.Configuration?.CommitVersionChanges ?? ReleaseVersionCommitMode.Off,
            PublishesFromThisRun(plan));
        ModulePipelineResult result;
        bool coordinatedReleaseFinalized;
        try
        {
            result = RunPipeline(spec, plan, progress, preflightPrecomputedPlan, out coordinatedReleaseFinalized);
        }
        catch
        {
            versionCommit.Complete(releaseSucceeded: false, plan.ModuleName, FormatReleaseVersion(plan));
            throw;
        }

        var finalPlan = result.Plan ?? plan;
        // Preparation records tracked version stamps for the later publish run without committing them.
        var deferVersionCommit = finalPlan.Release?.Configuration?.PrepareOnly == true;
        versionCommit.Complete(
            releaseSucceeded: coordinatedReleaseFinalized || deferVersionCommit,
            plan.ModuleName,
            FormatReleaseVersion(finalPlan),
            CollectReleaseVersions(finalPlan, result),
            deferUntilPublished: deferVersionCommit);
        VerifyPublishedRelease(finalPlan, result);
        return result;
    }

    /// <summary>The versions this run wrote, so only those count as version stamps.</summary>
    private static IEnumerable<string?> CollectReleaseVersions(ModulePipelinePlan plan, ModulePipelineResult result)
    {
        var versions = new List<string?> { plan.ResolvedVersion, FormatReleaseVersion(plan) };
        foreach (var lane in result.ProjectBuildResults ?? Array.Empty<ProjectBuildHostExecutionResult>())
        {
            var release = lane?.Result?.Release;
            if (release is null)
                continue;
            versions.Add(release.ResolvedVersion);
            versions.AddRange(release.ResolvedVersionsByProject.Values);
            versions.AddRange(release.Projects.Select(static project => project.NewVersion));
        }

        return versions;
    }

    /// <summary>
    /// A publish run with somewhere to publish: module destinations or project/package lanes that
    /// publish to NuGet or GitHub. Builds, plans and documentation runs never commit.
    /// </summary>
    private bool PublishesFromThisRun(ModulePipelinePlan plan)
    {
        if (plan.GateMode is not (null or ConfigurationGateMode.Publish))
            return false;
        if ((plan.Publishes?.Length ?? 0) > 0)
            return true;

        try
        {
            foreach (var destination in new[] { PackageBuildPublishDestination.NuGet, PackageBuildPublishDestination.GitHub })
            {
                // A lane that only plans never publishes, matching the project-build workflow.
                if ((plan.ProjectBuilds ?? Array.Empty<ConfigurationProjectBuildSegment>())
                        .Any(segment => segment?.Configuration is { Enabled: true } &&
                                        !IsPlanOnlyProjectBuild(plan, segment) &&
                                        ShouldExecuteProjectBuildPublish(plan, segment, destination)) ||
                    (plan.PackageBuilds ?? Array.Empty<ConfigurationPackageBuildSegment>())
                        .Any(segment => segment?.Configuration is { Enabled: true, PlanOnly: not true } &&
                                        ShouldExecutePackageBuildPublish(plan, segment, destination)))
                {
                    return true;
                }
            }
        }
        catch
        {
            // The pipeline reports configuration problems itself; this check only decides eligibility.
        }

        return false;
    }

    private bool IsPlanOnlyProjectBuild(ModulePipelinePlan plan, ConfigurationProjectBuildSegment segment)
    {
        var reference = segment.Configuration!;
        return !string.IsNullOrWhiteSpace(reference.ConfigPath) &&
               LoadProjectBuildConfiguration(ResolvePackageBuildPath(plan.ProjectRoot, reference.ConfigPath), reference).PlanOnly == true;
    }

    private static string? FormatReleaseVersion(ModulePipelinePlan plan)
        => string.IsNullOrWhiteSpace(plan.ResolvedVersion)
            ? null
            : string.IsNullOrWhiteSpace(plan.PreRelease)
                ? plan.ResolvedVersion
                : $"{plan.ResolvedVersion}-{plan.PreRelease}";

    private ModulePipelineResult RunPipeline(
        ModulePipelineSpec spec,
        ModulePipelinePlan plan,
        IModulePipelineProgressReporter? progress,
        bool preflightPrecomputedPlan,
        out bool coordinatedReleaseFinalized)
    {
        coordinatedReleaseFinalized = true;
        if (plan.GateMode == ConfigurationGateMode.Documentation)
            EnsureDocumentationGateConfigured(plan);

        if (preflightPrecomputedPlan && DependencyResolver.ShouldRefreshPrecomputedPlanAfterOnlineRequiredModulePreflight(spec, plan))
        {
            DependencyResolver.EnsureRequiredModuleOnlineResolutionToolInstalledIfNeededForRun(spec);
            var preparing = plan.Release?.Configuration?.PrepareOnly == true;
            plan = Plan(spec);
            if (preparing != (plan.Release?.Configuration?.PrepareOnly == true))
                throw new InvalidOperationException("PrepareOnly changed during dependency resolution.");
            if (plan.GateMode == ConfigurationGateMode.Documentation)
                EnsureDocumentationGateConfigured(plan);
        }

        var publishFinalizedCheckpoint = plan.ReleaseCheckpoint && plan.BuildSpec.ReuseStaging &&
                                         plan.GateMode == ConfigurationGateMode.Publish;
        if (!publishFinalizedCheckpoint)
            PreflightModuleSigning(plan);

        var manifestRequiredModules = plan.RequiredModules ?? Array.Empty<RequiredModuleReference>();
        var packagingRequiredModules = plan.RequiredModulesForPackaging ?? Array.Empty<RequiredModuleReference>();
        var manifestExternalModuleDependencies = plan.ExternalModuleDependencies ?? Array.Empty<string>();

        // Without a live view (CI, redirected output, -Verbose) steps are reported as log lines with a heartbeat.
        var session = ModulePipelineExecutionSession.Create(
            plan,
            progress ?? new LoggingModulePipelineProgressReporter(_logger, ModulePipelineStep.Create(plan)));
        var cleanupStep = session.CleanupStep;

        var pipeline = ModuleBuildPipelineFactory.Create(_logger);
        var state = new ModulePipelineRunState(plan.BuildSpec.StagingPath);

        try
        {
            // Existing staging may contain an earlier or mixed payload. Its owning
            // compilation or release checkpoint restores commit context when recorded.
            plan.SourceCommitSha = plan.BuildSpec.ReuseStaging
                ? null
                : ReleaseSourceCommit.Capture(plan.ProjectRoot);
            if (plan.RequireReleaseSourceUnchanged && plan.ChangelogRecoveryPaths.Length == 0)
                ValidateReleaseSourceUnchanged(plan, generatedOutputPaths: null, trackedGeneratedOutputPaths: null);
            if (publishFinalizedCheckpoint)
                return PublishFinalizedCheckpoint(spec, plan, session, pipeline, state);
            ExecutePreparationAndBuildPhases(plan, session, manifestRequiredModules, manifestExternalModuleDependencies, pipeline, state);
            var approvedForOutput = plan.ApprovedModules ?? Array.Empty<string>();
            var retainedApprovedModules = approvedForOutput.Except(
                ModuleDependencyResolver.ResolveApprovedModulesSatisfiedByFinalPayload(plan, state.BuildResult!,
                    Path.Combine(state.BuildResult!.StagingPath, $"{plan.ModuleName}.psm1"), approvedForOutput, AnalyzeMissingFunctions),
                StringComparer.OrdinalIgnoreCase).ToArray();
            if (retainedApprovedModules.Length > 0)
                throw new InvalidOperationException($"Approved modules cannot remain runtime dependencies of retained manifest-loaded files: {string.Join(", ", retainedApprovedModules)}. Merge those files into the root module or declare their runtime modules only as RequiredModule.");

            manifestRequiredModules = ModuleDependencyResolver.ResolveOutputRequiredModules(
                plan.RequiredModules,
                approvedForOutput);
            packagingRequiredModules = ModuleDependencyResolver.ResolveOutputRequiredModules(
                plan.RequiredModulesForPackaging,
                approvedForOutput);
            if (plan.GateMode == ConfigurationGateMode.Documentation)
            {
                ExecuteCompilationPhase(
                    plan,
                    session,
                    state,
                    manifestRequiredModules,
                    manifestExternalModuleDependencies);
                ExecuteDocumentationPhase(plan, session, session.Reporter, state);
                state.ProjectManifestSyncMessage = SyncBuildManifestToProjectRoot(
                    plan,
                    state.BuildResult,
                    syncGeneratedBootstrapper: false,
                    syncStagedExports: state.PowerShellCompilationResult is null);
                PersistPowerShellModuleCompilationCheckpoint(
                    plan,
                    state,
                    manifestRequiredModules,
                    manifestExternalModuleDependencies);
                return BuildPipelineResult(spec, plan, state);
            }

            ExecuteFormattingAndSigningPhases(plan, session, manifestRequiredModules, manifestExternalModuleDependencies, state);
            ExecuteTypeAcceleratorSurfaceReportPhase(plan, session, state);
            ExecuteDocumentationPhase(plan, session, session.Reporter, state);
            // Refresh the project-root manifest before validation or tests can abort the run so callers always see current metadata.
            state.ProjectManifestSyncMessage = SyncBuildManifestToProjectRoot(
                plan,
                state.BuildResult,
                syncGeneratedBootstrapper: state.PowerShellCompilationResult is null,
                syncStagedExports: state.PowerShellCompilationResult is null);
            PersistPowerShellModuleCompilationCheckpoint(
                plan,
                state,
                manifestRequiredModules,
                manifestExternalModuleDependencies);
            CaptureAuthorizedProjectManifest(plan, state);
            ExecuteValidationPhases(plan, session, state);
            ExecuteTestPhases(plan, session, state);
            ExecutePackagingPublishAndInstallPhases(spec, plan, session, packagingRequiredModules, pipeline, state);
            if (plan.Release?.Configuration?.PrepareOnly == true)
            {
                coordinatedReleaseFinalized = false;
                return BuildPipelineResult(spec, plan, state);
            }

            var result = BuildPipelineResult(spec, plan, state);
            // Save the retry input before retiring the durable publication evidence.
            if (TrySavePublishedVerificationReport(plan, result, state))
            {
                SynchronizedReleaseCheckpointStore.CompleteCoordinatedChangelog(_logger, state);
                SynchronizedReleaseCheckpointStore.CompleteSynchronizedReleaseCheckpoint(_logger, state);
            }
            else if (state.SynchronizedReleaseCheckpoint is not null)
            {
                coordinatedReleaseFinalized = false;
            }
            if (plan.ReleaseCheckpoint && !plan.DeleteGeneratedStagingAfterRun)
                SynchronizedReleaseCheckpointStore.SavePublicationCheckpoint(plan, state);
            return result;
        }
        catch (Exception ex)
        {
            state.PipelineFailure = ex;
            if (state.CoordinatedReleaseLogPath is not null)
            {
                if (ex is ReleasePreflightException preflight)
                    SynchronizedReleaseCheckpointStore.AppendCoordinatedReleaseLog(_logger, state, $"Run blocked · {preflight.Message}");
                else if (ReferenceEquals(state.RecordedOperationFailure, ex))
                    SynchronizedReleaseCheckpointStore.AppendCoordinatedReleaseLog(_logger, state, "Run stopped · see the failed operation above.");
                else
                    SynchronizedReleaseCheckpointStore.AppendCoordinatedReleaseLog(_logger, state, $"Run stopped during {ex.GetType().Name}.");
            }
            throw;
        }
        finally
        {
            if (plan.DeleteGeneratedStagingAfterRun &&
                state.PipelineFailure is not EmbeddedModuleDependencyService.RecoveryRequiredException)
            {
                session.Start(cleanupStep);
                try
                {
                    ModuleFileSystemRetries.DeleteDirectoryWithRetries(state.StagingPathForCleanup);
                    session.Done(cleanupStep);
                }
                catch (Exception ex)
                {
                    _logger.Warn($"Failed to delete staging folder '{state.StagingPathForCleanup}': {ex.Message}");
                    session.Fail(cleanupStep, ex);
                }
            }

            if (state.PipelineFailure is not null)
                session.NotifySkippedOnFailure();

            SynchronizedReleaseCheckpointStore.ExitSynchronizedReleaseCheckpointScope(state);
        }
    }

    private static void EnsureDocumentationGateConfigured(ModulePipelinePlan plan)
    {
        if (plan.Documentation is not null && plan.DocumentationBuild?.Enable == true)
        {
            EnsureDocumentationPathIsSafe(plan.ProjectRoot, plan.Documentation);
            return;
        }

        throw new InvalidOperationException("Gate mode Documentation requires an enabled Documentation and BuildDocumentation configuration.");
    }

    private static void EnsureDocumentationGateConfigured(ModulePipelineSpec spec)
    {
        if (spec is null)
            throw new ArgumentNullException(nameof(spec));

        var documentationGate = false;
        DocumentationConfiguration? documentation = null;
        var hasEnabledDocumentationBuild = false;

        foreach (var segment in spec.Segments ?? Array.Empty<IConfigurationSegment>())
        {
            switch (segment)
            {
                case ConfigurationGateSegment gate:
                    documentationGate = gate.Configuration.Mode == ConfigurationGateMode.Documentation;
                    break;
                case ConfigurationDocumentationSegment docs:
                    documentation = docs.Configuration;
                    break;
                case ConfigurationBuildDocumentationSegment buildDocs:
                    hasEnabledDocumentationBuild = buildDocs.Configuration?.Enable == true;
                    break;
            }
        }

        if (!documentationGate)
            return;

        if (documentation is not null && hasEnabledDocumentationBuild)
        {
            var sourcePath = spec.Build?.SourcePath ?? string.Empty;
            if (!string.IsNullOrWhiteSpace(sourcePath))
                EnsureDocumentationPathIsSafe(sourcePath, documentation);

            return;
        }

        throw new InvalidOperationException("Gate mode Documentation requires an enabled Documentation and BuildDocumentation configuration.");
    }

    private static void EnsureDocumentationPathIsSafe(string projectRoot, DocumentationConfiguration documentation)
    {
        if (documentation is null)
            throw new ArgumentNullException(nameof(documentation));

        NormalizeProjectPathForStaging(projectRoot, documentation.Path, rejectProjectRoot: true);
    }

}
