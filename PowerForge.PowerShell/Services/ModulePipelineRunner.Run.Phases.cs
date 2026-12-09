using System.IO;
using System.Linq;

namespace PowerForge;

public sealed partial class ModulePipelineRunner
{
    private void ExecutePreparationAndBuildPhases(
        ModulePipelinePlan plan,
        ModulePipelineExecutionSession session,
        RequiredModuleReference[] manifestRequiredModules,
        string[] manifestExternalModuleDependencies,
        ModuleBuildPipeline pipeline,
        ModulePipelineRunState state)
    {
        if (plan.Release?.Configuration is { RestartRelease: true } release && release.ResumeIncompleteRelease)
            throw new ReleasePreflightException("RestartRelease conflicts with release recovery options.",
                "Choose RestartRelease or keep the existing checkpoint and retry.");
        if (plan.Release?.Configuration is { ReusePreparedPackages: true, ResumeIncompleteRelease: false })
            throw new InvalidOperationException("ReusePreparedPackages requires ResumeIncompleteRelease. The existing checkpoint must be preserved.");
        EnterSynchronizedReleaseCheckpointScope(plan, state);
        RestoreSynchronizedReleaseCheckpoint(plan, state);
        if (plan.ChangelogRecoveryPaths.Length > 0)
        {
            // The plan is read-only. Recheck the exact recovery files under the publish lock.
            if (!state.IsResumingSynchronizedRelease ||
                !plan.ChangelogRecoveryPaths.SequenceEqual(
                    FindChangelogRecoveryPaths(plan, plan.SourceCommitSha ?? ReleaseSourceCommit.Capture(plan.ProjectRoot),
                        state.SynchronizedReleaseCheckpoint)))
                throw new ReleasePreflightException("The changelog recovery state changed after planning.",
                    "Restore the prepared changelog and run Publish again.");
            if (plan.RequireReleaseSourceUnchanged)
                ValidateReleaseSourceUnchanged(plan, generatedOutputPaths: null, trackedGeneratedOutputPaths: null);
        }
        SynchronizedReleaseCheckpointStore.ValidatePreparedPackageRecovery(plan, state);
        PreflightSynchronizedPackageGitHubConfigurationRetrySafety(plan, state);
        var synchronizeVersionBeforeLifecycleActions = ShouldSynchronizeModuleVersionForRun(
            plan.Release,
            plan.GateMode);
        if (synchronizeVersionBeforeLifecycleActions)
        {
            PrepareSynchronizedReleaseCheckpoint(plan, state);
            ExecutePackageBuildsBeforeModule(plan, session, state);
            SynchronizeModuleVersionAndCheckpoint(plan, session, state);
        }

        ExecuteActions(ModulePipelineActionStage.BeforeDependencies, plan, session, state);
        state.DependencyInstallResults = session.Run(session.DependenciesStep, () => EnsureBuildDependenciesInstalledIfNeeded(plan));
        ExecuteActions(ModulePipelineActionStage.AfterDependencies, plan, session, state);

        if (!synchronizeVersionBeforeLifecycleActions)
        {
            ExecutePackageBuildsBeforeModule(plan, session, state);
            SynchronizeModuleVersionAndCheckpoint(plan, session, state);
        }

        SynchronizedReleaseCheckpointStore.PrepareCoordinatedChangelog(plan, state);
        ExecuteActions(ModulePipelineActionStage.BeforeVersioning, plan, session, state);
        SyncSourceProjectVersionIfRequested(plan);
        ExecuteAppleVersioningPhase(plan, session, state);
        ExecuteActions(ModulePipelineActionStage.AfterVersioning, plan, session, state);

        ModuleBuildPipeline.StagingResult staged;
        ExecuteActions(ModulePipelineActionStage.BeforeStaging, plan, session, state);
        ValidateExternalAssets(plan);
        session.Start(session.StageStep);
        try
        {
            staged = pipeline.StageToStaging(plan.BuildSpec);
            state.Staged = staged;
            state.StagingPathForCleanup = staged.StagingPath;
            if (!IsReusingCompiledPowerShellModule(plan))
            {
                ExecuteExternalAssets(plan, session, state);
                SyncExternalAssetsToStaging(plan, state);
            }
            session.Done(session.StageStep);
        }
        catch (Exception ex)
        {
            session.Fail(session.StageStep, ex);
            state.StagingPathForCleanup ??= plan.BuildSpec.StagingPath;
            throw;
        }
        ExecuteActions(ModulePipelineActionStage.AfterStaging, plan, session, state);

        ModuleBuildResult buildResult;
        ExecuteActions(ModulePipelineActionStage.BeforeBuild, plan, session, state);
        session.Start(session.BuildStep);
        try
        {
            buildResult = pipeline.BuildInStaging(plan.BuildSpec, staged.StagingPath);
            state.BuildResult = buildResult;
            session.Done(session.BuildStep);
        }
        catch (Exception ex)
        {
            session.Fail(session.BuildStep, ex);
            throw;
        }
        ExecuteActions(ModulePipelineActionStage.AfterBuild, plan, session, state);

        session.Start(session.PrepareStep);
        try
        {
            session.Progress(session.PrepareStep, 0, 0, "Merging module sources and approved dependencies");
            state.MergeExecution = plan.BuildSpec.RefreshManifestOnly || IsReusingCompiledPowerShellModule(plan)
                ? MergeExecutionResult.None
                : ApplyMerge(plan, buildResult);
            manifestRequiredModules = ModuleDependencyResolver.ResolveOutputRequiredModules(
                plan.RequiredModules,
                plan.ApprovedModules);
            if (!plan.BuildSpec.RefreshManifestOnly && !IsReusingCompiledPowerShellModule(plan))
                ApplyPlaceholders(plan, buildResult);

            if (!IsReusingCompiledPowerShellModule(plan))
            {
                session.Progress(session.PrepareStep, 0, 0, "Embedding module dependencies");
                EmbedModuleDependencies(plan, buildResult);
            }
            else
            {
                EmbeddedModuleDependencyService.ValidateStagedRefreshComplete(buildResult.StagingPath, plan.Delivery);
            }
            session.Done(session.PrepareStep);
        }
        catch (Exception ex)
        {
            session.Fail(session.PrepareStep, ex);
            throw;
        }

        ExecuteActions(ModulePipelineActionStage.BeforeManifest, plan, session, state);
        session.Start(session.ManifestStep);
        try
        {
            if (!IsReusingCompiledPowerShellModule(plan))
                RefreshManifestFromPlan(
                    plan,
                    buildResult,
                    manifestRequiredModules,
                    manifestExternalModuleDependencies);

            if (!IsReusingCompiledPowerShellModule(plan) && plan.Delivery is not null && plan.Delivery.Enable)
            {
                ApplyDeliveryMetadata(buildResult.ManifestPath, plan.Delivery);

                if (plan.Delivery.GenerateInstallCommand || plan.Delivery.GenerateUpdateCommand)
                    UpdateManifestForGeneratedDeliveryCommands(plan, buildResult, state.HasMergedRootModule);
            }

            if (!IsReusingCompiledPowerShellModule(plan) && state.MergeExecution.MergedModule) {
                SynchronizeMergedPsm1ExportsFromManifest(buildResult, plan);
            }

            if (!state.MergeExecution.MergedModule &&
                !state.PackageWithoutScriptFolders &&
                !plan.BuildSpec.RefreshManifestOnly &&
                !IsReusingCompiledPowerShellModule(plan))
                TryRegenerateBootstrapperFromManifest(
                    buildResult,
                    plan.ModuleName,
                    plan.BuildSpec.ExportAssemblies,
                    plan.BuildSpec.HandleRuntimes,
                    plan);

            if (!plan.BuildSpec.RefreshManifestOnly && !IsReusingCompiledPowerShellModule(plan))
                TryRegenerateSourceDevelopmentBootstrapperFromManifest(buildResult, plan);

            session.Done(session.ManifestStep);
        }
        catch (Exception ex)
        {
            session.Fail(session.ManifestStep, ex);
            throw;
        }
        ExecuteActions(ModulePipelineActionStage.AfterManifest, plan, session, state);
    }

    private void ExecuteDocumentationPhase(
        ModulePipelinePlan plan,
        ModulePipelineExecutionSession session,
        IModulePipelineProgressReporter reporter,
        ModulePipelineRunState state)
    {
        var buildResult = state.RequireBuildResult();

        ExecuteActions(ModulePipelineActionStage.BeforeDocumentation, plan, session, state);
        if (plan.Documentation is null || plan.DocumentationBuild?.Enable != true)
        {
            ExecuteActions(ModulePipelineActionStage.AfterDocumentation, plan, session, state);
            return;
        }

        try
        {
            var documentationForBuild = NormalizeDocumentationForStaging(plan, buildResult.StagingPath);
            state.DocumentationResult = _hostedOperations.BuildDocumentation(
                moduleName: plan.ModuleName,
                stagingPath: buildResult.StagingPath,
                moduleManifestPath: buildResult.ManifestPath,
                documentation: documentationForBuild,
                buildDocumentation: plan.DocumentationBuild,
                progress: reporter,
                extractStep: session.DocsExtractStep,
                writeStep: session.DocsWriteStep,
                externalHelpStep: session.DocsMamlStep);

            if (state.DocumentationResult is not null && !state.DocumentationResult.Succeeded)
                throw new InvalidOperationException($"Documentation generation failed. {state.DocumentationResult.ErrorMessage}");

            if (state.DocumentationResult is not null &&
                state.DocumentationResult.Succeeded)
            {
                var parity = DocumentationParityValidator.Validate(
                    docsPath: state.DocumentationResult.DocsPath,
                    externalHelpFilePath: plan.DocumentationBuild.GenerateExternalHelp
                        ? state.DocumentationResult.ExternalHelpFilePath
                        : null,
                    exports: ModuleManifestExportReader.ReadExports(buildResult.ManifestPath));
                if (!parity.Succeeded)
                    throw new InvalidOperationException($"Documentation parity check failed. {string.Join(" ", parity.Errors)}");

                var mamlSummary = parity.MamlCommandCount.HasValue
                    ? $", {parity.MamlCommandCount.Value} MAML command(s)"
                    : string.Empty;
                _logger.Info($"Documentation parity verified: {parity.MarkdownCommandCount} Markdown command page(s){mamlSummary}.");

                try
                {
                    SyncGeneratedDocumentationToProjectRoot(plan, state.DocumentationResult);
                }
                catch (Exception ex)
                {
                    if (plan.GateMode == ConfigurationGateMode.Documentation)
                        throw new InvalidOperationException($"Failed to update project documentation. {ex.Message}", ex);

                    _logger.Warn($"Failed to update project docs folder. Error: {ex.Message}");
                    if (_logger.IsVerbose) _logger.Verbose(ex.ToString());
                }
            }
        }
        catch (Exception ex)
        {
            session.Fail(session.DocsExtractStep, ex);
            session.Fail(session.DocsWriteStep, ex);
            session.Fail(session.DocsMamlStep, ex);
            throw;
        }
        ExecuteActions(ModulePipelineActionStage.AfterDocumentation, plan, session, state);
    }

    private void ExecuteFormattingAndSigningPhases(
        ModulePipelinePlan plan,
        ModulePipelineExecutionSession session,
        RequiredModuleReference[] manifestRequiredModules,
        string[] manifestExternalModuleDependencies,
        ModulePipelineRunState state)
    {
        var buildResult = state.RequireBuildResult();

        ExecuteActions(ModulePipelineActionStage.BeforeFormatting, plan, session, state);
        if (plan.Formatting is not null && !IsReusingCompiledPowerShellModule(plan))
        {
            var formattingPipeline = new FormattingPipeline(_logger);
            using var formatterSession = formattingPipeline.BeginSession();

            session.Start(session.FormatStagingStep);
            try
            {
                formattingPipeline.FileProgress = (done, total, file) => session.Progress(session.FormatStagingStep, done, total, file);
                state.FormattingStagingResults = FormatPowerShellTree(
                    rootPath: buildResult.StagingPath,
                    moduleName: plan.ModuleName,
                    manifestPath: buildResult.ManifestPath,
                    includeMergeFormatting: true,
                    mergedRootPsm1: state.MergeExecution.MergedModule ||
                        (plan.MergeMissing && state.MergeExecution.TotalInlinedFunctions > 0),
                    formatting: plan.Formatting,
                    pipeline: formattingPipeline);

                var stagingFmt = FormattingSummary.FromResults(state.FormattingStagingResults);
                if (stagingFmt.Status == CheckStatus.Fail)
                {
                    LogFormattingIssues(buildResult.StagingPath, state.FormattingStagingResults, "staging root");
                    throw new InvalidOperationException(
                        BuildFormattingFailureMessage("staging root", buildResult.StagingPath, stagingFmt, state.FormattingStagingResults));
                }
                session.Done(session.FormatStagingStep);
            }
            catch (Exception ex)
            {
                session.Fail(session.FormatStagingStep, ex);
                throw;
            }

            if (plan.Formatting.Options.UpdateProjectRoot)
            {
                session.Start(session.FormatProjectStep);
                try
                {
                    formattingPipeline.FileProgress = (done, total, file) => session.Progress(session.FormatProjectStep, done, total, file);
                    var projectManifest = Path.Combine(plan.ProjectRoot, $"{plan.ModuleName}.psd1");
                    state.FormattingProjectResults = FormatPowerShellTree(
                        rootPath: plan.ProjectRoot,
                        moduleName: plan.ModuleName,
                        manifestPath: projectManifest,
                        includeMergeFormatting: false,
                        mergedRootPsm1: false,
                        formatting: plan.Formatting,
                        pipeline: formattingPipeline);

                    var projectFmt = FormattingSummary.FromResults(state.FormattingProjectResults);
                    if (projectFmt.Status == CheckStatus.Fail)
                    {
                        LogFormattingIssues(plan.ProjectRoot, state.FormattingProjectResults, "project root");
                        throw new InvalidOperationException(
                            BuildFormattingFailureMessage("project root", plan.ProjectRoot, projectFmt, state.FormattingProjectResults));
                    }
                    session.Done(session.FormatProjectStep);
                }
                catch (Exception ex)
                {
                    session.Fail(session.FormatProjectStep, ex);
                    throw;
                }
            }
        }
        ExecuteActions(ModulePipelineActionStage.AfterFormatting, plan, session, state);

        try
        {
            if (!IsReusingCompiledPowerShellModule(plan))
                RefreshManifestFromPlan(
                    plan,
                    buildResult,
                    manifestRequiredModules,
                    manifestExternalModuleDependencies);
            if (state.MergeExecution.MergedModule) {
                SynchronizeMergedPsm1ExportsFromManifest(buildResult, plan);
            }
        }
        catch (Exception ex)
        {
            _logger.Warn($"Post-format manifest patch failed. {ex.Message}");
            if (_logger.IsVerbose) _logger.Verbose(ex.ToString());
        }

        ExecuteCompilationPhase(plan, session, state, manifestRequiredModules, manifestExternalModuleDependencies);
        buildResult = state.RequireBuildResult();

        ExecuteActions(ModulePipelineActionStage.BeforeSigning, plan, session, state);
        if (plan.SignModule)
        {
            session.Start(session.SignStep);
            try
            {
                state.SigningResult = SignFinalizedModuleOutput(
                    moduleName: plan.ModuleName,
                    rootPath: buildResult.StagingPath,
                    signing: plan.Signing,
                    information: plan.Information,
                    delivery: plan.Delivery,
                    includeScriptFolders: !state.PackageWithoutScriptFolders,
                    finalizedPayloadFiles: buildResult.FinalizedPayloadFiles,
                    // A host that shows step detail renders the certificate-provider guidance under the signing row.
                    progress: session.Detail(session.SignStep) is null
                        ? null
                        : (completed, total, detail) => session.Progress(session.SignStep, completed, total, detail));
                session.Done(session.SignStep);
            }
            catch (Exception ex)
            {
                session.Fail(session.SignStep, ex);
                throw;
            }
        }
        ExecuteActions(ModulePipelineActionStage.AfterSigning, plan, session, state);
    }

    private static bool IsReusingCompiledPowerShellModule(ModulePipelinePlan plan)
        => plan.BuildSpec.ReuseStaging && plan.BuildSpec.PowerShellCompilation?.Enabled == true;

    private void ExecuteValidationPhases(
        ModulePipelinePlan plan,
        ModulePipelineExecutionSession session,
        ModulePipelineRunState state)
    {
        var buildResult = state.RequireBuildResult();

        ExecuteActions(ModulePipelineActionStage.BeforeValidation, plan, session, state);
        if (plan.FileConsistencySettings?.Enable == true)
        {
            var s = plan.FileConsistencySettings;
            var scope = s.ResolveScope();
            var runStaging = scope != FileConsistencyScope.ProjectOnly;
            var runProject = scope != FileConsistencyScope.StagingOnly;

            var fileConsistencySeverity = ResolveFileConsistencySeverity(s);

            if (runStaging)
            {
                session.Start(session.FileConsistencyStep);
                try
                {
                    var excludeDirs = ModulePipelinePaths.MergeExcludeDirectories(
                        s.ExcludeDirectories,
                        new[] { ".git", ".vs", "bin", "obj", "packages", "node_modules", ".vscode", "Artefacts", "Ignore", "Lib", "Modules" });
                    var excludeFiles = s.ExcludeFiles ?? Array.Empty<string>();
                    var kind = s.ProjectKind ?? ProjectKind.Mixed;
                    var includePatterns = s.IncludePatterns is { Length: > 0 }
                        ? s.IncludePatterns.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p.Trim()).ToArray()
                        : null;

                    var enumeration = new ProjectEnumeration(
                        rootPath: buildResult.StagingPath,
                        kind: kind,
                        customExtensions: includePatterns,
                        excludeDirectories: excludeDirs,
                        excludeFiles: excludeFiles);

                    var encodingOverrides = s.EncodingOverrides;
                    var lineEndingOverrides = s.LineEndingOverrides;
                    var recommendedEncoding = s.RequiredEncoding.ToTextEncodingKind();
                    var exportPath = s.ExportReport
                        ? ModulePipelinePaths.BuildArtefactsReportPath(plan.ProjectRoot, s.ReportFileName, fallbackFileName: "FileConsistencyReport.csv")
                        : null;

                    var analyzer = new ProjectConsistencyAnalyzer(_logger);
                    session.Progress(session.FileConsistencyStep, 0, 0, "Checking encodings and line endings");
                    state.FileConsistencyReport = analyzer.Analyze(
                        enumeration: enumeration,
                        projectType: kind.ToString(),
                        recommendedEncoding: recommendedEncoding,
                        recommendedLineEnding: s.RequiredLineEnding,
                        includeDetails: false,
                        exportPath: exportPath,
                        encodingOverrides: encodingOverrides,
                        lineEndingOverrides: lineEndingOverrides);

                    if (s.AutoFix)
                    {
                        session.Progress(session.FileConsistencyStep, 0, 0, "Fixing file encodings");
                        var enc = new EncodingConverter();
                        var encOptions = new EncodingConversionOptions(
                            enumeration: enumeration,
                            sourceEncoding: TextEncodingKind.Any,
                            targetEncoding: recommendedEncoding,
                            createBackups: s.CreateBackups,
                            backupDirectory: null,
                            force: false,
                            noRollbackOnMismatch: false,
                            preferUtf8BomForPowerShell: s.RequiredEncoding == FileConsistencyEncoding.UTF8BOM);
                        if (encodingOverrides is { Count: > 0 })
                        {
                            encOptions.TargetEncodingResolver = path =>
                            {
                                var rel = ProjectTextInspection.ComputeRelativePath(enumeration.RootPath, path);
                                var overrideEncoding = FileConsistencyOverrideResolver.ResolveEncodingOverride(rel, encodingOverrides);
                                return overrideEncoding?.ToTextEncodingKind();
                            };
                        }
                        state.FileConsistencyEncodingFix = enc.Convert(encOptions);

                        session.Progress(session.FileConsistencyStep, 0, 0, "Fixing line endings");
                        var le = new LineEndingConverter();
                        var target = s.RequiredLineEnding.ToLineEnding();
                        var lineEndingOptions = new LineEndingConversionOptions(
                            enumeration: enumeration,
                            target: target,
                            createBackups: s.CreateBackups,
                            backupDirectory: null,
                            force: false,
                            onlyMixed: false,
                            ensureFinalNewline: s.CheckMissingFinalNewline,
                            onlyMissingNewline: false,
                            preferUtf8BomForPowerShell: s.RequiredEncoding == FileConsistencyEncoding.UTF8BOM);
                        if (lineEndingOverrides is { Count: > 0 })
                        {
                            lineEndingOptions.TargetResolver = path =>
                            {
                                var rel = ProjectTextInspection.ComputeRelativePath(enumeration.RootPath, path);
                                var overrideLineEnding = FileConsistencyOverrideResolver.ResolveLineEndingOverride(rel, lineEndingOverrides);
                                return overrideLineEnding?.ToLineEnding();
                            };
                        }
                        state.FileConsistencyLineEndingFix = le.Convert(lineEndingOptions);

                        session.Progress(session.FileConsistencyStep, 0, 0, "Re-checking after fixes");
                        state.FileConsistencyReport = analyzer.Analyze(
                            enumeration: enumeration,
                            projectType: kind.ToString(),
                            recommendedEncoding: recommendedEncoding,
                            recommendedLineEnding: s.RequiredLineEnding,
                            includeDetails: false,
                            exportPath: exportPath,
                            encodingOverrides: encodingOverrides,
                            lineEndingOverrides: lineEndingOverrides);
                    }

                    var finalReport = state.FileConsistencyReport ?? throw new InvalidOperationException("File consistency analysis produced no report.");
                    state.FileConsistencyStatus = EvaluateFileConsistency(finalReport, s, fileConsistencySeverity);
                    if (fileConsistencySeverity != ValidationSeverity.Off)
                        LogFileConsistencyIssues(finalReport, s, "staging", state.FileConsistencyStatus ?? CheckStatus.Warning);
                    if (fileConsistencySeverity == ValidationSeverity.Error && state.FileConsistencyStatus == CheckStatus.Fail)
                        throw new InvalidOperationException($"File consistency check failed. {BuildFileConsistencyMessage(finalReport, s)}");

                    session.Done(session.FileConsistencyStep);
                }
                catch (Exception ex)
                {
                    session.Fail(session.FileConsistencyStep, ex);
                    throw;
                }
            }

            if (runProject)
            {
                session.Start(session.ProjectFileConsistencyStep);
                try
                {
                    var excludeDirs = ModulePipelinePaths.MergeExcludeDirectories(
                        s.ExcludeDirectories,
                        new[] { ".git", ".vs", "bin", "obj", "packages", "node_modules", ".vscode", "Artefacts", "Ignore", "Lib", "Modules" });
                    var excludeFiles = s.ExcludeFiles ?? Array.Empty<string>();
                    var kind = s.ProjectKind ?? ProjectKind.Mixed;
                    var includePatterns = s.IncludePatterns is { Length: > 0 }
                        ? s.IncludePatterns.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p.Trim()).ToArray()
                        : null;

                    var enumeration = new ProjectEnumeration(
                        rootPath: plan.ProjectRoot,
                        kind: kind,
                        customExtensions: includePatterns,
                        excludeDirectories: excludeDirs,
                        excludeFiles: excludeFiles);

                    var encodingOverrides = s.EncodingOverrides;
                    var lineEndingOverrides = s.LineEndingOverrides;
                    var recommendedEncoding = s.RequiredEncoding.ToTextEncodingKind();
                    var exportPath = s.ExportReport
                        ? ModulePipelinePaths.BuildArtefactsReportPath(plan.ProjectRoot, ModulePipelinePaths.AddFileNameSuffix(s.ReportFileName, "Project"), fallbackFileName: "FileConsistencyReport.Project.csv")
                        : null;

                    var analyzer = new ProjectConsistencyAnalyzer(_logger);
                    session.Progress(session.ProjectFileConsistencyStep, 0, 0, "Checking encodings and line endings");
                    state.ProjectFileConsistencyReport = analyzer.Analyze(
                        enumeration: enumeration,
                        projectType: kind.ToString(),
                        recommendedEncoding: recommendedEncoding,
                        recommendedLineEnding: s.RequiredLineEnding,
                        includeDetails: false,
                        exportPath: exportPath,
                        encodingOverrides: encodingOverrides,
                        lineEndingOverrides: lineEndingOverrides);

                    if (s.AutoFix)
                    {
                        session.Progress(session.ProjectFileConsistencyStep, 0, 0, "Fixing file encodings");
                        var enc = new EncodingConverter();
                        var encOptions = new EncodingConversionOptions(
                            enumeration: enumeration,
                            sourceEncoding: TextEncodingKind.Any,
                            targetEncoding: recommendedEncoding,
                            createBackups: s.CreateBackups,
                            backupDirectory: null,
                            force: false,
                            noRollbackOnMismatch: false,
                            preferUtf8BomForPowerShell: s.RequiredEncoding == FileConsistencyEncoding.UTF8BOM);
                        if (encodingOverrides is { Count: > 0 })
                        {
                            encOptions.TargetEncodingResolver = path =>
                            {
                                var rel = ProjectTextInspection.ComputeRelativePath(enumeration.RootPath, path);
                                var overrideEncoding = FileConsistencyOverrideResolver.ResolveEncodingOverride(rel, encodingOverrides);
                                return overrideEncoding?.ToTextEncodingKind();
                            };
                        }
                        state.ProjectFileConsistencyEncodingFix = enc.Convert(encOptions);

                        session.Progress(session.ProjectFileConsistencyStep, 0, 0, "Fixing line endings");
                        var le = new LineEndingConverter();
                        var target = s.RequiredLineEnding.ToLineEnding();
                        var lineEndingOptions = new LineEndingConversionOptions(
                            enumeration: enumeration,
                            target: target,
                            createBackups: s.CreateBackups,
                            backupDirectory: null,
                            force: false,
                            onlyMixed: false,
                            ensureFinalNewline: s.CheckMissingFinalNewline,
                            onlyMissingNewline: false,
                            preferUtf8BomForPowerShell: s.RequiredEncoding == FileConsistencyEncoding.UTF8BOM);
                        if (lineEndingOverrides is { Count: > 0 })
                        {
                            lineEndingOptions.TargetResolver = path =>
                            {
                                var rel = ProjectTextInspection.ComputeRelativePath(enumeration.RootPath, path);
                                var overrideLineEnding = FileConsistencyOverrideResolver.ResolveLineEndingOverride(rel, lineEndingOverrides);
                                return overrideLineEnding?.ToLineEnding();
                            };
                        }
                        state.ProjectFileConsistencyLineEndingFix = le.Convert(lineEndingOptions);

                        session.Progress(session.ProjectFileConsistencyStep, 0, 0, "Re-checking after fixes");
                        state.ProjectFileConsistencyReport = analyzer.Analyze(
                            enumeration: enumeration,
                            projectType: kind.ToString(),
                            recommendedEncoding: recommendedEncoding,
                            recommendedLineEnding: s.RequiredLineEnding,
                            includeDetails: false,
                            exportPath: exportPath,
                            encodingOverrides: encodingOverrides,
                            lineEndingOverrides: lineEndingOverrides);
                    }

                    var finalReport = state.ProjectFileConsistencyReport ?? throw new InvalidOperationException("Project-root file consistency analysis produced no report.");
                    state.ProjectFileConsistencyStatus = EvaluateFileConsistency(finalReport, s, fileConsistencySeverity);
                    if (fileConsistencySeverity != ValidationSeverity.Off)
                        LogFileConsistencyIssues(finalReport, s, "project", state.ProjectFileConsistencyStatus ?? CheckStatus.Warning);
                    if (fileConsistencySeverity == ValidationSeverity.Error && state.ProjectFileConsistencyStatus == CheckStatus.Fail)
                        throw new InvalidOperationException($"File consistency (project) check failed. {BuildFileConsistencyMessage(finalReport, s)}");

                    session.Done(session.ProjectFileConsistencyStep);
                }
                catch (Exception ex)
                {
                    session.Fail(session.ProjectFileConsistencyStep, ex);
                    throw;
                }
            }
        }

        if (plan.CompatibilitySettings?.Enable == true)
        {
            session.Start(session.CompatibilityStep);
            try
            {
                var s = plan.CompatibilitySettings;
                var compatibilitySeverity = ResolveCompatibilitySeverity(s);
                var excludeDirs = ModulePipelinePaths.MergeExcludeDirectories(
                    s.ExcludeDirectories,
                    new[] { ".git", ".vs", "bin", "obj", "packages", "node_modules", ".vscode", "Artefacts", "Ignore", "Lib", "Modules" });

                var exportPath = s.ExportReport
                    ? ModulePipelinePaths.BuildArtefactsReportPath(plan.ProjectRoot, s.ReportFileName, fallbackFileName: "PowerShellCompatibilityReport.csv")
                    : null;

                var analyzer = new PowerShellCompatibilityAnalyzer(_logger);
                var specCompat = new PowerShellCompatibilitySpec(buildResult.StagingPath, recurse: true, excludeDirectories: excludeDirs);
                var raw = analyzer.Analyze(
                    specCompat,
                    progress: p => session.Progress(session.CompatibilityStep, p.Current, p.Total, Path.GetFileName(p.FilePath)),
                    exportPath: exportPath);
                var adjusted = ApplyCompatibilitySettings(raw, s, compatibilitySeverity);
                state.CompatibilityReport = adjusted;

                if (compatibilitySeverity == ValidationSeverity.Error && adjusted.Summary.Status == CheckStatus.Fail)
                    throw new InvalidOperationException($"PowerShell compatibility check failed. {adjusted.Summary.Message}");

                session.Done(session.CompatibilityStep);
            }
            catch (Exception ex)
            {
                session.Fail(session.CompatibilityStep, ex);
                throw;
            }
        }

        if (plan.ValidationSettings?.Enable == true)
        {
            session.Start(session.ModuleValidationStep);
            try
            {
                state.ValidationReport = _hostedOperations.ValidateModule(new ModuleValidationSpec
                {
                    ProjectRoot = plan.ProjectRoot,
                    StagingPath = buildResult.StagingPath,
                    ModuleName = plan.ModuleName,
                    ManifestPath = buildResult.ManifestPath,
                    BuildSpec = plan.BuildSpec,
                    Settings = plan.ValidationSettings ?? new ModuleValidationSettings(),
                    AuthoredHelpPayload = state.DocumentationResult?.AuthoredHelpPayload
                });

                if (state.ValidationReport.Status == CheckStatus.Fail)
                    throw new InvalidOperationException($"Module validation failed ({state.ValidationReport.Summary}).");

                session.Done(session.ModuleValidationStep);
            }
            catch (Exception ex)
            {
                session.Fail(session.ModuleValidationStep, ex);
                throw;
            }
        }
        ExecuteActions(ModulePipelineActionStage.AfterValidation, plan, session, state);
    }

    private void ExecuteTestPhases(
        ModulePipelinePlan plan,
        ModulePipelineExecutionSession session,
        ModulePipelineRunState state)
    {
        var buildResult = state.RequireBuildResult();

        ExecuteActions(ModulePipelineActionStage.BeforeTests, plan, session, state);
        if (plan.ImportModules is not null &&
            (plan.ImportModules.Self == true || plan.ImportModules.RequiredModules == true))
        {
            if (plan.ImportModules.RequiredModules == true &&
                DependencyResolver.ShouldAnalyzeBinaryConflicts(plan.ImportModules, importRequired: true))
            {
                session.Start(session.BinaryConflictAnalysisStep);
                try
                {
                    state.AutomaticBinaryConflictDiagnostics = DependencyResolver.AnalyzeAutomaticBinaryConflicts(plan, buildResult);
                    DependencyResolver.LogAutomaticBinaryConflictDiagnostics(state.AutomaticBinaryConflictDiagnostics);
                    session.Done(session.BinaryConflictAnalysisStep);
                }
                catch (Exception ex)
                {
                    session.Fail(session.BinaryConflictAnalysisStep, ex);
                    throw;
                }
            }

            if (plan.ImportModules.Self == true && plan.ImportModules.SkipBinaryDependencyCheck != true)
            {
                session.Start(session.BinaryDependenciesStep);
                try
                {
                    RunBinaryDependencyPreflight(plan, buildResult);
                    session.Done(session.BinaryDependenciesStep);
                }
                catch (Exception ex)
                {
                    session.Fail(session.BinaryDependenciesStep, ex);
                    throw;
                }
            }

            session.Start(session.ImportModulesStep);
            try
            {
                RunImportModules(plan, buildResult, session.Detail(session.ImportModulesStep));
                session.Done(session.ImportModulesStep);
            }
            catch (Exception ex)
            {
                session.Fail(session.ImportModulesStep, ex);
                throw;
            }
        }

        if (plan.TestsAfterMerge is { Length: > 0 })
        {
            for (int i = 0; i < plan.TestsAfterMerge.Length; i++)
            {
                var cfg = plan.TestsAfterMerge[i];
                var step = session.TestSteps.Length > i ? session.TestSteps[i] : null;
                session.Start(step);
                try
                {
                    RunTestsAfterMerge(plan, buildResult, cfg, session.Detail(step));
                    session.Done(step);
                }
                catch (Exception ex)
                {
                    session.Fail(step, ex);
                    throw;
                }
            }
        }
        ExecuteActions(ModulePipelineActionStage.AfterTests, plan, session, state);
    }

    internal void UpdateManifestForGeneratedDeliveryCommands(
        ModulePipelinePlan plan,
        ModuleBuildResult buildResult,
        bool synchronizeMergedRootModule)
    {
        var generator = new DeliveryCommandGenerator(_logger);
        var generated = generator.Generate(buildResult.StagingPath, plan.ModuleName, plan.Delivery!);

        if (generated.Length == 0)
            return;

        try
        {
            var publicFolder = Path.Combine(buildResult.StagingPath, "Public");
            if (Directory.Exists(publicFolder))
            {
                var scripts = Directory.GetFiles(publicFolder, "*.ps1", SearchOption.AllDirectories);
                var functions = _scriptFunctionExportDetector.DetectScriptFunctions(scripts);
                _manifestMutator.TrySetManifestExports(buildResult.ManifestPath, functions.ToArray(), cmdlets: null, aliases: null);
            }

            if (synchronizeMergedRootModule)
            {
                var exports = ModuleManifestExportReader.ReadExports(buildResult.ManifestPath);
                var conditionalExportDependencies = ResolveConditionalExportDependencies(
                    plan,
                    ModuleMergeComposer.ResolveScriptFiles(buildResult.StagingPath, plan.Information),
                    exports);
                SyncMergedPsm1WithGeneratedScripts(
                    buildResult.ManifestPath,
                    buildResult.StagingPath,
                    plan.ModuleName,
                    generated.Select(static g => g.ScriptPath),
                    conditionalExportDependencies);
            }
        }
        catch (Exception ex)
        {
            _logger.Warn($"Failed to update manifest exports after generating delivery commands. Error: {ex.Message}");
            if (_logger.IsVerbose) _logger.Verbose(ex.ToString());
        }
    }
}
