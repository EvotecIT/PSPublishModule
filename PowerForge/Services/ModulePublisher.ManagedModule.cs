using static PowerForge.RequiredModuleVersionConstraint;
namespace PowerForge;

/// <content>
/// Managed C# repository publish integration.
/// </content>
public sealed partial class ModulePublisher
{
    internal static bool ShouldUseManagedModuleForAuto(PublishConfiguration publish, string? baseDirectory = null)
    {
        if (publish is null)
            throw new ArgumentNullException(nameof(publish));
        if (publish.Tool == PublishTool.ManagedModule)
            return true;
        if (publish.Tool != PublishTool.Auto)
            return false;
        if (publish.Repository?.CredentialProvider is { Kind: not RepositoryCredentialProviderKind.None })
            return false;

        var (repositoryName, repository) = ResolveRepository(publish);
        if (!ManagedRequiredModuleRepositoryValidator.CanResolveSourceRepository(publish, repositoryName))
            return false;
        try
        {
            var support = ManagedModuleProviderSupportEvaluator.Evaluate(
                CreateManagedPublishRepository(repositoryName, repository, baseDirectory));
            return support.Level == ManagedModuleProviderSupportLevel.Supported;
        }
        catch (InvalidOperationException)
        {
            // Named repositories without an explicit URI still require the compatibility registration path.
            return false;
        }
    }

    private string PublishToRepositoryWithManagedModule(
        PublishConfiguration publish,
        ModulePipelinePlan plan,
        string modulePath,
        string repositoryName,
        PublishRepositoryConfiguration? repoConfig,
        RepositoryCredential? readCredential,
        RepositoryCredential? publishCredential,
        string versionText,
        string temporaryPackagePath,
        bool skipDependenciesCheck,
        Action? remotePublishAttempted,
        Action<string?>? galleryPayloadPrepared)
    {
        var publishRepository = CreateManagedPublishRepository(repositoryName, repoConfig, plan.ProjectRoot);
        var managedResult = new ManagedModulePublishService(_logger, _managedRepositoryClient).PublishAsync(
                new ManagedModulePublishRequest
                {
                    ModulePath = modulePath,
                    ManifestPath = Path.Combine(modulePath, $"{plan.ModuleName}.psd1"),
                    Name = plan.ModuleName,
                    Repository = CreateManagedReadRepository(repositoryName, repoConfig, plan.ProjectRoot),
                    PublishRepository = publishRepository,
                    OutputDirectory = temporaryPackagePath,
                    Credential = readCredential,
                    PublishCredential = publishCredential,
                    ApiKey = publish.ApiKey,
                    SkipDependenciesCheck = skipDependenciesCheck,
                    SkipModuleManifestValidate = false,
                    Force = publish.Force,
                    PackagePreparedForPublish = galleryPayloadPrepared is not null
                        ? (path, uploadAddress) => galleryPayloadPrepared(uploadAddress is not null &&
                            RepositoryUploadRetry.IsPublicGalleryEndpoint(uploadAddress)
                            ? PublishedModuleAssetRecoveryService.ReadPackagePayloadHash(path, plan.ModuleName)
                            : null)
                        : null,
                    RemotePublishAttempted = remotePublishAttempted
                })
            .GetAwaiter()
            .GetResult();

        if (!managedResult.Published)
            throw new InvalidOperationException(managedResult.Message ?? $"Managed module publish did not publish {plan.ModuleName} {versionText}.");

        _logger.Info($"Published {plan.ModuleName} {versionText} to repository '{repositoryName}' using {PublishTool.ManagedModule}.");
        return publishRepository.Source;
    }

    private static ManagedModuleRepository CreateManagedPublishRepository(
        string repositoryName,
        PublishRepositoryConfiguration? repoConfig,
        string? baseDirectory)
    {
        var source = ModulePublishDependencyPolicy.PublishUri(repoConfig);
        if (string.IsNullOrWhiteSpace(source))
            source = ResolveDefaultManagedRepositorySource(repositoryName);
        else
            source = NormalizeManagedRepositorySource(source!, baseDirectory);

        return new ManagedModuleRepository(
            repositoryName,
            source!,
            ManagedModuleRepositoryKind.Auto,
            repoConfig?.Trusted ?? true);
    }

    private static ManagedModuleRepository CreateManagedReadRepository(
        string repositoryName,
        PublishRepositoryConfiguration? repoConfig,
        string? baseDirectory)
    {
        var source = ModulePublishDependencyPolicy.ReadUri(repoConfig);
        if (string.IsNullOrWhiteSpace(source))
            source = ResolveDefaultManagedRepositorySource(repositoryName);
        else
            source = NormalizeManagedRepositorySource(source!, baseDirectory);

        return new ManagedModuleRepository(
            repositoryName,
            source!,
            ManagedModuleRepositoryKind.Auto,
            repoConfig?.Trusted ?? true);
    }

    internal static string ResolveDefaultManagedRepositorySource(string repositoryName)
    {
        if (string.Equals(repositoryName, "PSGallery", StringComparison.OrdinalIgnoreCase))
            return ManagedModuleCatalogDefaults.PowerShellGalleryV2;

        throw new InvalidOperationException(
            $"Managed module publishing requires a repository Uri, SourceUri, or PublishUri for repository '{repositoryName}'.");
    }

    internal static string NormalizeManagedRepositorySource(string source, string? baseDirectory = null)
    {
        var normalized = source.Trim().TrimEnd('/');
        normalized = normalized.Equals(ManagedModuleCatalogDefaults.PowerShellGalleryV3, StringComparison.OrdinalIgnoreCase)
            ? ManagedModuleCatalogDefaults.PowerShellGalleryV2
            : normalized;
        return ManagedModuleRepositoryPathResolver.NormalizeSource(normalized, baseDirectory);
    }

    private static RepositoryCredential? ResolveManagedReadCredential(PublishRepositoryConfiguration? repoConfig)
    {
        if (repoConfig?.CredentialProvider is { Kind: not RepositoryCredentialProviderKind.None })
        {
            throw new InvalidOperationException(
                "Managed module publishing does not use external runtime credential providers. Provide ApiKey or static repository credentials, or use a compatibility publish tool.");
        }

        return RepositoryCredentialResolver.Resolve(repoConfig?.Credential);
    }

    private static RepositoryCredential? ResolveManagedPublishCredential(
        PublishConfiguration publish,
        PublishRepositoryConfiguration? repoConfig)
    {
        var credential = ResolveManagedReadCredential(repoConfig);
        if (credential is not null)
            return credential;

        if (!string.IsNullOrWhiteSpace(publish.ApiKey))
            return new RepositoryCredential { Secret = publish.ApiKey };

        return repoConfig?.Credential;
    }

    private bool EnsureManagedVersionIsGreaterThanRepository(
        ManagedModuleRepository repository,
        string moduleName,
        string moduleVersion,
        string? preRelease,
        RepositoryCredential? credential,
        bool allowExistingExactVersion = false)
    {
        var publishVersionText = FormatSemVer(moduleVersion, preRelease);
        if (!TryParseSemVer(publishVersionText, out var publishVersion))
            throw new InvalidOperationException($"Could not parse module version for publish: '{publishVersionText}'.");

        SemVer? current = null;
        var exactVersionExists = false;
        try
        {
            var versions = _managedRepositoryClient
                .GetVersionsAsync(repository, moduleName, includePrerelease: true, credential: credential)
                .GetAwaiter()
                .GetResult();

            foreach (var version in versions)
            {
                if (!TryParseSemVer(version.Version, out var parsed))
                    continue;

                if (parsed.CompareTo(publishVersion) == 0)
                    exactVersionExists = true;
                if (current is null || parsed.CompareTo(current.Value) > 0)
                    current = parsed;
            }
        }
        catch (Exception ex) when (IsRepositoryPackageNotFound(moduleName, ex))
        {
            _logger.Verbose($"No existing repository version was found for {moduleName} on '{repository.Name}'. Treating this as a first publish.");
            return false;
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException($"Failed to query repository version for {moduleName} on '{repository.Name}'. Use -Force to publish without version check. {ex.Message}");
        }

        if (current is null)
            return false;

        if (allowExistingExactVersion && exactVersionExists)
            return true;

        var comparison = publishVersion.CompareTo(current.Value);
        if (comparison <= 0)
            throw new InvalidOperationException($"Module version '{publishVersionText}' is not greater than repository version '{FormatSemVer(current.Value.Version.ToString(), current.Value.PreRelease)}' for '{moduleName}'. Use -Force to publish anyway.");

        return false;
    }
}
