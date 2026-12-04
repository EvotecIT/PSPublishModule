namespace PowerForge;

/// <content>Repository publishing workflow and dependency validation.</content>
public sealed partial class ModulePublisher
{
    internal static bool IsPublicGalleryPublish(PublishConfiguration publish)
    {
        var (repositoryName, repository) = ResolveRepository(publish);
        string? uploadUri = ModulePublishDependencyPolicy.PublishUri(repository);
        return uploadUri is null
            ? string.Equals(repositoryName, "PSGallery", StringComparison.OrdinalIgnoreCase)
            : RepositoryUploadRetry.IsPublicGalleryEndpoint(uploadUri);
    }

    private bool? ObserveRegisteredPublicGallery(PublishTool tool, string repositoryName, string projectRoot, CancellationToken cancellationToken)
    {
        try
        {
            string? endpoint;
            if (tool == PublishTool.PowerShellGet)
                endpoint = _powerShellGet.GetPublishLocation(repositoryName, cancellationToken);
            else
            {
                var report = _repositoryDiagnostics.Inspect(new RepositoryDiagnosticRequest
                {
                    Tool = tool,
                    RepositoryName = repositoryName,
                    WorkingDirectory = projectRoot
                }, cancellationToken);
                endpoint = report.RepositoryFound == true ? report.RegisteredUri : null;
            }
            return string.IsNullOrWhiteSpace(endpoint) ? null : RepositoryUploadRetry.IsPublicGalleryEndpoint(endpoint);
        }
        catch (Exception error) when (!cancellationToken.IsCancellationRequested &&
                                      (error is InvalidOperationException or IOException or TimeoutException))
        {
            return null;
        }
    }

    internal static void ValidateCoordinatedGalleryPublishKey(PublishConfiguration publish, string projectRoot)
    {
        if (publish.Enabled &&
            (IsPublicGalleryPublish(publish) ||
             string.Equals(ResolveRepository(publish).RepositoryName, "PSGallery", StringComparison.OrdinalIgnoreCase)) &&
            string.IsNullOrWhiteSpace(ResolvePublishApiKey(publish, projectRoot)))
            throw MissingGalleryPublishKey();
    }

    private static ReleasePreflightException MissingGalleryPublishKey()
        => new("PowerShell Gallery publishing needs an API key.",
            "Set the PowerShell Gallery publishing key or key file and run Publish again.");

    private ModulePublishResult PublishToRepository(
        PublishConfiguration publish,
        ModulePipelinePlan plan,
        ModuleBuildResult buildResult,
        bool includeScriptFolders,
        Action? remotePublishAttempted,
        Action? remoteSideEffectObserved,
        CancellationToken cancellationToken,
        Action<string, string>? finalizeRepositoryModule,
        Action<RepositoryPublishDiagnosticException>? uploadFailed,
        Action<string?>? galleryPayloadPrepared)
    {
        ModulePublishDependencyPolicy.Validate(publish, publish.Tool);
        var (repositoryName, repoConfig) = ResolveRepository(publish);
        repoConfig = NormalizeRepositoryPaths(repoConfig, plan.ProjectRoot);
        var isPsGallery = string.Equals(repositoryName, "PSGallery", StringComparison.OrdinalIgnoreCase);

        var credential = repoConfig?.Credential;
        var hasCredential = credential is not null &&
                            !string.IsNullOrWhiteSpace(credential.UserName) &&
                            RepositoryCredentialResolver.HasSecretSource(credential);
        var hasRuntimeCredentialProvider = repoConfig?.CredentialProvider is { Kind: not RepositoryCredentialProviderKind.None };

        if (isPsGallery && string.IsNullOrWhiteSpace(publish.ApiKey))
            throw MissingGalleryPublishKey();

        var useManagedModule = publish.Tool == PublishTool.ManagedModule ||
                               publish.Tool == PublishTool.Auto && ShouldUseManagedModuleForAuto(publish, plan.ProjectRoot);
        var managedRepository = useManagedModule
            ? CreateManagedPublishRepository(repositoryName, repoConfig, plan.ProjectRoot)
            : null;
        var managedLocalFolder = managedRepository?.Kind == ManagedModuleRepositoryKind.LocalFolder;

        if (!isPsGallery && !managedLocalFolder && string.IsNullOrWhiteSpace(publish.ApiKey) && !hasCredential && !hasRuntimeCredentialProvider)
            throw new InvalidOperationException("Publish API key or credential is required for repository publishing.");

        var tool = publish.Tool;
        if (tool == PublishTool.Auto)
        {
            if (useManagedModule)
            {
                _logger.Info($"Publish tool Auto: using the built-in managed module publisher for repository '{repositoryName}'.");
                return PublishToRepositoryWithTool(
                    PublishTool.ManagedModule,
                    publish,
                    plan,
                    buildResult,
                    repositoryName,
                    repoConfig,
                    includeScriptFolders,
                    remotePublishAttempted,
                    remoteSideEffectObserved,
                    cancellationToken,
                    finalizeRepositoryModule,
                    uploadFailed,
                    galleryPayloadPrepared);
            }

            _logger.Info($"Publish tool Auto: using PSResourceGet for repository '{repositoryName}' because the built-in publisher does not support this repository configuration.");
            try
            {
                return PublishToRepositoryWithTool(PublishTool.PSResourceGet, publish, plan, buildResult, repositoryName, repoConfig, includeScriptFolders, remotePublishAttempted, remoteSideEffectObserved, cancellationToken, finalizeRepositoryModule, uploadFailed, galleryPayloadPrepared);
            }
            catch (PowerShellToolNotAvailableException ex)
            {
                _logger.Warn($"PSResourceGet is not available, so publishing to '{repositoryName}' falls back to PowerShellGet. {ex.Message}");
                return PublishToRepositoryWithTool(PublishTool.PowerShellGet, publish, plan, buildResult, repositoryName, repoConfig, includeScriptFolders, remotePublishAttempted, remoteSideEffectObserved, cancellationToken, finalizeRepositoryModule, uploadFailed, galleryPayloadPrepared);
            }
        }

        return PublishToRepositoryWithTool(tool, publish, plan, buildResult, repositoryName, repoConfig, includeScriptFolders, remotePublishAttempted, remoteSideEffectObserved, cancellationToken, finalizeRepositoryModule, uploadFailed, galleryPayloadPrepared);
    }

    private ModulePublishResult PublishToRepositoryWithTool(
        PublishTool tool,
        PublishConfiguration publish,
        ModulePipelinePlan plan,
        ModuleBuildResult buildResult,
        string repositoryName,
        PublishRepositoryConfiguration? repoConfig,
        bool includeScriptFolders,
        Action? remotePublishAttempted,
        Action? remoteSideEffectObserved,
        CancellationToken cancellationToken,
        Action<string, string>? finalizeRepositoryModule,
        Action<RepositoryPublishDiagnosticException>? uploadFailed,
        Action<string?>? galleryPayloadPrepared)
    {
        ModulePublishDependencyPolicy.Validate(publish, tool);
        var readCredential = tool == PublishTool.ManagedModule
            ? ResolveManagedReadCredential(repoConfig)
            : _repositoryPublisher.ResolveCredentialForRepository(repoConfig);
        var publishCredential = tool == PublishTool.ManagedModule
            ? ResolveManagedPublishCredential(publish, repoConfig)
            : readCredential;
        string? temporaryPublishPath = null;
        string? temporaryPackagePath = null;
        var repositoryCreated = false;
        var temporaryRepository = false;
        RepositoryDiagnosticReport? diagnosticReport = null;
        var uploadRepositoryName = repositoryName;
        PublishRepositoryConfiguration? repositoryForPublish = repoConfig is null
            ? null
            : CloneRepositoryForPublish(repoConfig, publishCredential);
        var versionText = ModulePathTokenFormatter.FormatVersionWithPreRelease(plan.ResolvedVersion, plan.PreRelease);
        bool publicGalleryUpload = false;

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            temporaryPublishPath = PrepareModulePackageForRepositoryPublish(
                stagingPath: buildResult.StagingPath,
                moduleName: plan.ModuleName,
                information: plan.Information,
                delivery: plan.Delivery,
                includeScriptFolders: includeScriptFolders,
                finalizedPayloadFiles: buildResult.FinalizedPayloadFiles);
            finalizeRepositoryModule?.Invoke(temporaryPublishPath, plan.ModuleName);

            if (tool != PublishTool.ManagedModule && repoConfig is not null && repoConfig.EnsureRegistered && HasRepositoryUris(repoConfig))
            {
                if (tool == PublishTool.PSResourceGet && ModulePublishDependencyPolicy.HasSeparateEndpoints(repoConfig))
                {
                    (uploadRepositoryName, repositoryCreated) = _psResourceGet.AcquirePublishRepository(
                        ModulePublishDependencyPolicy.PublishUri(repoConfig)!, repoConfig.Trusted, repoConfig.Priority, repoConfig.ApiVersion);
                    temporaryRepository = repositoryCreated;
                }
                else
                {
                    repositoryCreated = EnsureRepositoryRegistered(tool, repositoryName, repoConfig);
                }
                repositoryForPublish = CloneRegisteredRepository(repoConfig, publishCredential);
                repositoryForPublish.Name = uploadRepositoryName;
            }

            if (!publish.Force)
            {
                if (tool == PublishTool.ManagedModule || ModulePublishDependencyPolicy.HasSeparateEndpoints(repoConfig))
                {
                    EnsureManagedVersionIsGreaterThanRepository(
                        CreateManagedReadRepository(repositoryName, repoConfig, plan.ProjectRoot),
                        plan.ModuleName,
                        plan.ResolvedVersion,
                        plan.PreRelease,
                        readCredential);
                }
                else
                {
                    EnsureVersionIsGreaterThanRepository(tool, plan.ModuleName, plan.ResolvedVersion, plan.PreRelease, repositoryName, readCredential);
                }
            }

            _logger.Info($"Publishing {plan.ModuleName} {versionText} to repository '{repositoryName}' using {tool}");

            var modulePath = Path.GetFullPath(temporaryPublishPath);

            if (tool == PublishTool.ManagedModule)
            {
                _managedRequiredModuleRepositoryValidator.Validate(
                    publish,
                    CreateManagedReadRepository(repositoryName, repoConfig, plan.ProjectRoot),
                    readCredential,
                    publishCredential,
                    plan,
                    buildResult,
                    remoteSideEffectObserved,
                    publishRepository: CreateManagedPublishRepository(repositoryName, repoConfig, plan.ProjectRoot),
                    cancellationToken: cancellationToken);

                temporaryPackagePath = Path.Combine(Path.GetTempPath(), "PowerForge", "managed-publish", Guid.NewGuid().ToString("N"));
                var publishSource = PublishToRepositoryWithManagedModule(
                    publish,
                    plan,
                    modulePath,
                    repositoryName,
                    repoConfig,
                    readCredential,
                    publishCredential,
                    versionText,
                    temporaryPackagePath,
                    skipDependenciesCheck: true,
                    remotePublishAttempted: remotePublishAttempted,
                    galleryPayloadPrepared: galleryPayloadPrepared);
                CleanupTemporaryPublishPath(temporaryPublishPath);
                temporaryPublishPath = null;
                var result = CreateRepositoryPublishResult(repositoryName, versionText, tool);
                result.EffectiveRepositoryPublishSource = publishSource;
                return result;
            }

            if (tool != PublishTool.PowerShellGet)
            {
                if (ModulePublishDependencyPolicy.HasSeparateEndpoints(repoConfig))
                {
                    _managedRequiredModuleRepositoryValidator.Validate(
                        publish,
                        CreateManagedReadRepository(repositoryName, repoConfig, plan.ProjectRoot),
                        readCredential,
                        publishCredential,
                        plan,
                        buildResult,
                        remoteSideEffectObserved,
                        publishRepository: CreateManagedPublishRepository(repositoryName, repoConfig, plan.ProjectRoot),
                        cancellationToken: cancellationToken,
                        mirrorRequiredModule: ManagedRequiredModuleRepositoryValidator.CanResolveSourceRepository(publish, repositoryName)
                            ? null
                            : _requiredModuleRepositoryValidator.CreateMirroringCallback(
                                publish, uploadRepositoryName, readCredential, repositoryForPublish, remoteSideEffectObserved));
                }
                else
                {
                    _requiredModuleRepositoryValidator.Validate(
                        publish,
                        repositoryName,
                        readCredential,
                        repositoryForPublish,
                        plan,
                        buildResult,
                        remoteSideEffectObserved);
                }
            }

            var request = new RepositoryPublishRequest
                {
                    Path = modulePath,
                    IsNupkg = false,
                    RepositoryName = uploadRepositoryName,
                    Tool = tool,
                    ApiKey = string.IsNullOrWhiteSpace(publish.ApiKey) ? null : publish.ApiKey,
                    ApiKeySource = string.IsNullOrWhiteSpace(publish.ApiKeyFilePath) ? "Supplied configuration" : "Secret file: " + publish.ApiKeyFilePath,
                    Repository = repositoryForPublish,
                    DestinationPath = null,
                    SkipDependenciesCheck = tool != PublishTool.PowerShellGet,
                    SkipModuleManifestValidate = false,
                    RemotePublishAttempted = remotePublishAttempted,
                    CancellationToken = cancellationToken
                };

            bool? verifiedGallery = uploadFailed is not null || IsPublicGalleryPublish(publish)
                ? ObserveRegisteredPublicGallery(tool, uploadRepositoryName, plan.ProjectRoot, cancellationToken)
                : null;
            if (verifiedGallery is null && uploadFailed is not null)
            {
                if (tool == PublishTool.PSResourceGet && !_psResourceGet.IsAvailable(out var availabilityMessage))
                    throw new PowerShellToolNotAvailableException("PSResourceGet", availabilityMessage ?? "PSResourceGet is not available.");
                throw new ReleasePreflightException($"The upload endpoint for repository '{repositoryName}' could not be verified.",
                    $"Check the repository registration used by {tool}, then run Publish again.");
            }
            publicGalleryUpload = verifiedGallery == true;
            if (publicGalleryUpload)
            {
                string payloadHash = PowerForgePayloadInventoryHash.ComputeDirectory(modulePath);
                galleryPayloadPrepared?.Invoke(payloadHash);
                var readback = new PublishedModuleAssetRecoveryService(_logger, _managedRepositoryClient);
                var repositoryPublishResult = RepositoryUploadRetry.Execute(
                    () => _repositoryPublisher.Publish(request),
                    () => _powerShellGalleryFeed.VersionExists(plan.ModuleName, versionText, TimeSpan.FromSeconds(30)),
                    uploadFailed, _logger, cancellationToken, _repositoryRetryDelay,
                    requireInitialAbsence: uploadFailed is not null,
                    verifyPublishedPackage: () => readback.MatchesPublicGalleryPayload(plan.ModuleName, versionText, payloadHash, cancellationToken));
                diagnosticReport = repositoryPublishResult?.DiagnosticReport;
            }
            else
            {
                if (verifiedGallery == false)
                    galleryPayloadPrepared?.Invoke(null);
                diagnosticReport = _repositoryPublisher.Publish(request).DiagnosticReport;
            }

            _logger.Info($"Published {plan.ModuleName} {versionText} to repository '{repositoryName}' using {tool}.");

            CleanupTemporaryPublishPath(temporaryPublishPath);
            temporaryPublishPath = null;
        }
        finally
        {
            if (repositoryCreated && (temporaryRepository || repoConfig is { UnregisterAfterUse: true }))
            {
                try
                {
                    UnregisterRepository(tool, uploadRepositoryName);
                }
                catch (Exception ex)
                {
                    _logger.Warn($"Failed to unregister repository '{uploadRepositoryName}': {ex.Message}");
                }
            }

            if (!string.IsNullOrWhiteSpace(temporaryPublishPath))
                CleanupTemporaryPublishPath(temporaryPublishPath);
            if (!string.IsNullOrWhiteSpace(temporaryPackagePath))
                CleanupTemporaryPublishPath(temporaryPackagePath);
        }

        var publication = CreateRepositoryPublishResult(repositoryName, versionText, tool, diagnosticReport);
        if (publicGalleryUpload)
            publication.EffectiveRepositoryPublishSource = PublishedModuleAssetRecoveryService.PublicGallerySource;
        return publication;
    }

    private static ModulePublishResult CreateRepositoryPublishResult(string repositoryName, string versionText, PublishTool tool, RepositoryDiagnosticReport? diagnosticReport = null)
    {
        return new ModulePublishResult(
            destination: PublishDestination.PowerShellGallery,
            repositoryName: repositoryName,
            userName: null,
            tagName: null,
            versionText: versionText,
            isPreRelease: false,
            assetPaths: Array.Empty<string>(),
            releaseUrl: null,
            succeeded: true,
            errorMessage: null,
            tool: tool) { DiagnosticReport = diagnosticReport };
    }

}
