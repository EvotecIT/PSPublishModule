using static PowerForge.RequiredModuleVersionConstraint;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;

namespace PowerForge;

/// <summary>
/// Publishes built modules to repositories or GitHub releases based on publish configuration.
/// </summary>
public sealed partial class ModulePublisher
{
    private readonly ILogger _logger;
    private readonly RepositoryPublisher _repositoryPublisher;
    private readonly PSResourceGetClient _psResourceGet;
    private readonly PowerShellGetClient _powerShellGet;
    private readonly IGitHubReleasePublisher? _gitHub;
    private readonly PowerShellGalleryVersionFeedClient _powerShellGalleryFeed;
    private readonly RequiredModuleRepositoryPublisher _requiredModuleRepositoryPublisher;
    private readonly RequiredModuleRepositoryValidator _requiredModuleRepositoryValidator;
    private readonly ManagedRequiredModuleRepositoryValidator _managedRequiredModuleRepositoryValidator;
    private readonly ManagedModuleRepositoryClient _managedRepositoryClient;
    private readonly RepositoryDiagnosticService _repositoryDiagnostics;

    /// <summary>
    /// Creates a new publisher using the provided logger and the default out-of-process PowerShell runner.
    /// </summary>
    public ModulePublisher(ILogger logger)
        : this(logger, new PowerShellRunner(), client: null)
    {
    }

    /// <summary>
    /// Creates a new publisher using the provided logger and runner.
    /// </summary>
    public ModulePublisher(ILogger logger, IPowerShellRunner runner)
        : this(logger, runner, client: null)
    {
    }

    /// <summary>
    /// Creates a new publisher that can also publish GitHub releases, for example with <c>GitHubReleasePublisher</c> from the PowerForge.Integrations package.
    /// </summary>
    public ModulePublisher(ILogger logger, IPowerShellRunner runner, IGitHubReleasePublisher gitHubPublisher)
        : this(logger, runner, client: null, gitHubPublisher: gitHubPublisher ?? throw new ArgumentNullException(nameof(gitHubPublisher)))
    {
    }

    private readonly Action<TimeSpan, CancellationToken>? _repositoryRetryDelay;

    internal ModulePublisher(ILogger logger, IPowerShellRunner runner, HttpClient? client, IProcessRunner? processRunner = null,
        Action<TimeSpan, CancellationToken>? repositoryRetryDelay = null, IGitHubReleasePublisher? gitHubPublisher = null)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        if (runner is null) throw new ArgumentNullException(nameof(runner));
        _repositoryPublisher = processRunner is null
            ? new RepositoryPublisher(_logger, runner)
            : new RepositoryPublisher(_logger, runner, processRunner);
        _repositoryDiagnostics = new RepositoryDiagnosticService(runner);
        _psResourceGet = new PSResourceGetClient(runner, _logger);
        _requiredModuleRepositoryPublisher = new RequiredModuleRepositoryPublisher(_logger, _psResourceGet, _repositoryPublisher);
        _requiredModuleRepositoryValidator = new RequiredModuleRepositoryValidator(_logger, _psResourceGet, _requiredModuleRepositoryPublisher);
        _managedRepositoryClient = new ManagedModuleRepositoryClient(_logger, client);
        _managedRequiredModuleRepositoryValidator = new ManagedRequiredModuleRepositoryValidator(_logger, _managedRepositoryClient);
        _powerShellGet = new PowerShellGetClient(runner, _logger);
        _gitHub = gitHubPublisher;
        _powerShellGalleryFeed = new PowerShellGalleryVersionFeedClient(_logger, client);
        _repositoryRetryDelay = repositoryRetryDelay;
    }

    /// <summary>
    /// Publishes based on <paramref name="publish"/> configuration.
    /// </summary>
    public ModulePublishResult Publish(
        PublishConfiguration publish,
        ModulePipelinePlan plan,
        ModuleBuildResult buildResult,
        IReadOnlyList<ArtefactBuildResult> artefactResults,
        bool includeScriptFolders = true)
        => Publish(
            publish,
            plan,
            buildResult,
            artefactResults,
            includeScriptFolders,
            remotePublishAttempted: null,
            remoteSideEffectObserved: null,
            CancellationToken.None,
            finalizeRepositoryModule: null,
            gitHubProgress: null);

    internal ModulePublishResult Publish(
        PublishConfiguration publish,
        ModulePipelinePlan plan,
        ModuleBuildResult buildResult,
        IReadOnlyList<ArtefactBuildResult> artefactResults,
        bool includeScriptFolders,
        Action? remotePublishAttempted,
        Action? remoteSideEffectObserved,
        CancellationToken cancellationToken = default,
        Action<string, string>? finalizeRepositoryModule = null,
        IGitHubReleaseProgressReporter? gitHubProgress = null,
        Action<RepositoryPublishDiagnosticException>? uploadFailed = null,
        Action<string?>? galleryPayloadPrepared = null)
    {
        if (publish is null) throw new ArgumentNullException(nameof(publish));
        if (plan is null) throw new ArgumentNullException(nameof(plan));
        if (buildResult is null) throw new ArgumentNullException(nameof(buildResult));
        if (artefactResults is null) throw new ArgumentNullException(nameof(artefactResults));

        if (!publish.Enabled)
        {
            return new ModulePublishResult(
                destination: publish.Destination,
                repositoryName: publish.RepositoryName,
                userName: publish.UserName,
                tagName: null,
                versionText: string.Empty,
                isPreRelease: false,
                assetPaths: Array.Empty<string>(),
                releaseUrl: null,
                succeeded: true,
                errorMessage: null);
        }

        publish = ResolveRuntimePublishSecrets(publish, plan.ProjectRoot);

        return publish.Destination switch
        {
            PublishDestination.PowerShellGallery => PublishToRepository(
                publish,
                plan,
                buildResult,
                includeScriptFolders,
                remotePublishAttempted,
                remoteSideEffectObserved,
                cancellationToken,
                finalizeRepositoryModule,
                uploadFailed,
                galleryPayloadPrepared),
            PublishDestination.GitHub => PublishToGitHub(
                publish,
                plan,
                artefactResults,
                remotePublishAttempted,
                gitHubProgress),
            _ => throw new NotSupportedException($"Unsupported publish destination: {publish.Destination}")
        };
    }

    internal ModulePublishVersionPreflightResult ValidateVersionForPublish(
        PublishConfiguration publish,
        ModulePipelinePlan plan,
        bool allowExistingExactVersion = false)
    {
        if (publish is null)
        {
            throw new ArgumentNullException(nameof(publish));
        }
        if (plan is null)
        {
            throw new ArgumentNullException(nameof(plan));
        }
        if (!publish.Enabled ||
            publish.Destination != PublishDestination.PowerShellGallery)
        {
            return ModulePublishVersionPreflightResult.Available;
        }

        ModulePublishDependencyPolicy.Validate(publish, publish.Tool);
        var (repositoryName, repoConfig) = ResolveRepository(publish);
        repoConfig = NormalizeRepositoryPaths(repoConfig, plan.ProjectRoot);
        bool useManagedModule = publish.Tool == PublishTool.ManagedModule ||
            publish.Tool == PublishTool.Auto && ShouldUseManagedModuleForAuto(publish, plan.ProjectRoot);
        bool configuredPublicGallery = IsPublicGalleryPublish(publish) &&
            (useManagedModule || repoConfig is { EnsureRegistered: true } &&
                HasRepositoryUris(repoConfig) && publish.Tool != PublishTool.PowerShellGet);
        bool publicGallery = configuredPublicGallery || allowExistingExactVersion &&
            !useManagedModule &&
            ObserveRegisteredPublicGallery(publish.Tool == PublishTool.PowerShellGet ? PublishTool.PowerShellGet : PublishTool.PSResourceGet,
                repositoryName, plan.ProjectRoot, CancellationToken.None) == true;
        if (allowExistingExactVersion && publicGallery)
        {
            string version = ModulePathTokenFormatter.FormatVersionWithPreRelease(plan.ResolvedVersion, plan.PreRelease);
            if (_powerShellGalleryFeed.VersionExists(plan.ModuleName, version, TimeSpan.FromSeconds(30)))
                return configuredPublicGallery ? ModulePublishVersionPreflightResult.AlreadyPublished :
                    ModulePublishVersionPreflightResult.AlreadyPublishedInPublicGallery;
            allowExistingExactVersion = false;
        }
        if (publish.Force && !allowExistingExactVersion)
            return ModulePublishVersionPreflightResult.Available;

        if (useManagedModule)
        {
            var alreadyPublished = EnsureManagedVersionIsGreaterThanRepository(
                CreateManagedReadRepository(repositoryName, repoConfig, plan.ProjectRoot),
                plan.ModuleName,
                plan.ResolvedVersion,
                plan.PreRelease,
                ResolveManagedReadCredential(repoConfig),
                allowExistingExactVersion);
            return alreadyPublished
                ? ModulePublishVersionPreflightResult.AlreadyPublished
                : ModulePublishVersionPreflightResult.Available;
        }

        if (publish.Tool == PublishTool.Auto)
        {
            try
            {
                return ValidateVersionForPublishWithTool(
                    publish,
                    PublishTool.PSResourceGet,
                    plan,
                    repositoryName,
                    repoConfig,
                    allowExistingExactVersion);
            }
            catch (PowerShellToolNotAvailableException)
            {
                return ValidateVersionForPublishWithTool(
                    publish,
                    PublishTool.PowerShellGet,
                    plan,
                    repositoryName,
                    repoConfig,
                    allowExistingExactVersion);
            }
        }

        return ValidateVersionForPublishWithTool(
            publish,
            publish.Tool,
            plan,
            repositoryName,
            repoConfig,
            allowExistingExactVersion);
    }

    private ModulePublishVersionPreflightResult ValidateVersionForPublishWithTool(
        PublishConfiguration publish,
        PublishTool tool,
        ModulePipelinePlan plan,
        string repositoryName,
        PublishRepositoryConfiguration? repoConfig,
        bool allowExistingExactVersion)
    {
        ModulePublishDependencyPolicy.Validate(publish, tool);
        var repositoryCreated = false;
        var readCredential = _repositoryPublisher.ResolveCredentialForRepository(repoConfig);
        try
        {
            if (!ModulePublishDependencyPolicy.HasSeparateEndpoints(repoConfig) &&
                repoConfig is not null && repoConfig.EnsureRegistered && HasRepositoryUris(repoConfig))
            {
                repositoryCreated = EnsureRepositoryRegistered(tool, repositoryName, repoConfig);
            }

            bool? verifiedGallery = null;
            if (allowExistingExactVersion)
            {
                verifiedGallery = ObserveRegisteredPublicGallery(tool, repositoryName, plan.ProjectRoot, CancellationToken.None);
                if (verifiedGallery == true)
                {
                    string version = ModulePathTokenFormatter.FormatVersionWithPreRelease(plan.ResolvedVersion, plan.PreRelease);
                    if (_powerShellGalleryFeed.VersionExists(plan.ModuleName, version, TimeSpan.FromSeconds(30)))
                        return ModulePublishVersionPreflightResult.AlreadyPublishedInPublicGallery;
                    if (publish.Force)
                        return ModulePublishVersionPreflightResult.Available;
                    allowExistingExactVersion = false;
                }
            }

            var alreadyPublished = ModulePublishDependencyPolicy.HasSeparateEndpoints(repoConfig)
                ? EnsureManagedVersionIsGreaterThanRepository(
                    CreateManagedReadRepository(repositoryName, repoConfig, plan.ProjectRoot),
                    plan.ModuleName,
                    plan.ResolvedVersion,
                    plan.PreRelease,
                    readCredential,
                    allowExistingExactVersion)
                : EnsureVersionIsGreaterThanRepository(
                    tool,
                    plan.ModuleName,
                    plan.ResolvedVersion,
                    plan.PreRelease,
                    repositoryName,
                    readCredential,
                    allowExistingExactVersion);
            if (!alreadyPublished)
                return ModulePublishVersionPreflightResult.Available;
            return verifiedGallery is null && !string.Equals(repositoryName, "PSGallery", StringComparison.OrdinalIgnoreCase)
                ? ModulePublishVersionPreflightResult.AlreadyPublishedWithoutVerifiedEndpoint
                : ModulePublishVersionPreflightResult.AlreadyPublished;
        }
        finally
        {
            if (repositoryCreated && repoConfig is { UnregisterAfterUse: true })
            {
                try
                {
                    UnregisterRepository(tool, repositoryName);
                }
                catch (Exception ex)
                {
                    _logger.Warn($"Failed to unregister repository '{repositoryName}' after version preflight: {ex.Message}");
                }
            }
        }
    }

    /// <summary>
    /// Resolves an inline or file-backed publish API key immediately before a publish operation.
    /// </summary>
    /// <param name="publish">Publish configuration containing the key or deferred key path.</param>
    /// <param name="basePath">Optional project root used to resolve relative key paths.</param>
    /// <returns>The resolved single-line key, or an empty string when no key source is configured.</returns>
    public static string ResolvePublishApiKey(PublishConfiguration publish, string? basePath = null)
    {
        if (publish is null) throw new ArgumentNullException(nameof(publish));

        if (!string.IsNullOrWhiteSpace(publish.ApiKey))
            return ValidateSingleLineSecret(publish.ApiKey, nameof(PublishConfiguration.ApiKey));

        if (!string.IsNullOrWhiteSpace(publish.ApiKeyFilePath))
        {
            try
            {
                return ReadSingleLineSecretFile(
                    ResolvePublishApiKeyFilePath(publish.ApiKeyFilePath!, basePath),
                    nameof(PublishConfiguration.ApiKeyFilePath));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new ReleasePreflightException($"The {publish.Destination} publishing key file is unavailable or invalid.",
                    "Check the configured key file and supply a single-line key, then run Publish again.", ex);
            }
        }

        return string.Empty;
    }

    private static PublishConfiguration ResolveRuntimePublishSecrets(PublishConfiguration publish, string? basePath)
    {
        var apiKey = ResolvePublishApiKey(publish, basePath);
        if (string.Equals(apiKey, publish.ApiKey, StringComparison.Ordinal))
            return publish;

        return new PublishConfiguration
        {
            Destination = publish.Destination,
            Tool = publish.Tool,
            ApiKey = apiKey,
            ApiKeyFilePath = publish.ApiKeyFilePath,
            ID = publish.ID,
            Enabled = publish.Enabled,
            UserName = publish.UserName,
            RepositoryName = publish.RepositoryName,
            Repository = publish.Repository,
            Force = publish.Force,
            OverwriteTagName = publish.OverwriteTagName,
            DoNotMarkAsPreRelease = publish.DoNotMarkAsPreRelease,
            GenerateReleaseNotes = publish.GenerateReleaseNotes,
            ReuseExistingRelease = publish.ReuseExistingRelease,
            ReplaceExistingAssets = publish.ReplaceExistingAssets,
            UseAsDependencyVersionSource = publish.UseAsDependencyVersionSource,
            PublishRequiredModules = publish.PublishRequiredModules,
            SkipDependenciesCheck = publish.SkipDependenciesCheck,
            RequiredModuleSourceRepository = publish.RequiredModuleSourceRepository,
            RequiredModuleSourceRepositoryUri = publish.RequiredModuleSourceRepositoryUri,
            Verbose = publish.Verbose
        };
    }

    private static string ResolvePublishApiKeyFilePath(string filePath, string? basePath)
    {
        if (string.IsNullOrWhiteSpace(basePath))
            return Path.GetFullPath(PathValueResolver.Clean(filePath));

        return PathValueResolver.Resolve(basePath!, filePath);
    }

    private static string ReadSingleLineSecretFile(string filePath, string parameterName)
    {
        var path = filePath.Trim();
        var value = File.ReadAllText(path).Trim();
        return ValidateSingleLineSecret(value, parameterName, path);
    }

    private static string ValidateSingleLineSecret(string value, string parameterName, string? path = null)
    {
        if (value.Contains('\r') || value.Contains('\n'))
        {
            var location = string.IsNullOrWhiteSpace(path)
                ? parameterName
                : $"{parameterName} '{path}'";
            throw new ArgumentException(
                $"{location} resolved to a multi-line secret. Publish API keys and repository credential secrets must be a single line; check that the path points to a secret file, not a script or configuration file.",
                parameterName);
        }

        return value.Trim();
    }

    internal static string PrepareModulePackageForRepositoryPublish(
        string stagingPath,
        string moduleName,
        InformationConfiguration? information,
        DeliveryOptionsConfiguration? delivery,
        bool includeScriptFolders,
        IReadOnlyList<string>? finalizedPayloadFiles = null)
    {
        if (string.IsNullOrWhiteSpace(stagingPath))
            throw new ArgumentException("StagingPath is required.", nameof(stagingPath));
        if (string.IsNullOrWhiteSpace(moduleName))
            throw new ArgumentException("ModuleName is required.", nameof(moduleName));

        var source = Path.GetFullPath(stagingPath);
        if (!Directory.Exists(source))
            throw new DirectoryNotFoundException($"Staging directory not found: {source}");

        var publishPath = Path.Combine(Path.GetTempPath(), "PowerForge", "publish", $"{moduleName}_{Guid.NewGuid():N}");
        Directory.CreateDirectory(publishPath);

        ArtefactBuilder.CopyModulePackageForInstall(
            stagingRoot: source,
            destinationModuleRoot: publishPath,
            information: information,
            delivery: delivery,
            includeScriptFolders: includeScriptFolders,
            finalizedPayloadFiles: finalizedPayloadFiles);

        return publishPath;
    }

    internal static void CleanupTemporaryPublishPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return;

        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch
        {
            // best effort
        }
    }

    internal static RequiredModuleReference[] GetRequiredModulesForPublish(
        ModuleBuildResult buildResult,
        ModulePipelinePlan plan)
    {
        if (!string.IsNullOrWhiteSpace(buildResult.ManifestPath) &&
            File.Exists(buildResult.ManifestPath))
        {
            var manifestModules = ModuleManifestValueReader.ReadRequiredModules(buildResult.ManifestPath);
            return manifestModules
                .Where(m => m is not null && !string.IsNullOrWhiteSpace(m.ModuleName))
                .ToArray()!;
        }

        var planned = plan.RequiredModules ?? Array.Empty<RequiredModuleReference>();
        if (planned.Length == 0)
            return Array.Empty<RequiredModuleReference>();

        return planned
            .Where(m => m is not null && !string.IsNullOrWhiteSpace(m.ModuleName))
            .ToArray()!;
    }

    internal static bool HasMatchingRequiredModuleVersion(
        RequiredModuleReference requiredModule,
        IReadOnlyList<string> repositoryVersions)
    {
        if (requiredModule is null || string.IsNullOrWhiteSpace(requiredModule.ModuleName))
            return false;

        if (repositoryVersions is null || repositoryVersions.Count == 0)
            return false;

        foreach (var candidateVersion in repositoryVersions)
        {
            if (DoesVersionMatchRequiredModule(requiredModule, candidateVersion))
                return true;
        }

        return false;
    }

    internal static bool ShouldSkipRepositoryDependencyValidation(
        RequiredModuleReference requiredModule,
        ISet<string> externalModuleDependencies)
    {
        if (requiredModule is null || string.IsNullOrWhiteSpace(requiredModule.ModuleName))
            return false;

        if (externalModuleDependencies is null || externalModuleDependencies.Count == 0)
            return false;

        return externalModuleDependencies.Contains(requiredModule.ModuleName.Trim());
    }

    internal bool EnsureVersionIsGreaterThanRepository(
        PublishTool tool,
        string moduleName,
        string moduleVersion,
        string? preRelease,
        string repositoryName,
        RepositoryCredential? credential,
        bool allowExistingExactVersion = false)
    {
        var publishVersionText = FormatSemVer(moduleVersion, preRelease);
        if (!TryParseSemVer(publishVersionText, out var publishVersion))
            throw new InvalidOperationException($"Could not parse module version for publish: '{publishVersionText}'.");

        RepositoryVersionState state;
        try
        {
            state = GetRepositoryVersionState(
                tool,
                moduleName,
                repositoryName,
                credential,
                publishVersion,
                publishVersionText,
                checkExactVersion: allowExistingExactVersion);
        }
        catch (PowerShellToolNotAvailableException)
        {
            throw;
        }
        catch (Exception ex) when (IsRepositoryPackageNotFound(moduleName, ex))
        {
            _logger.Verbose($"No existing repository version was found for {moduleName} on '{repositoryName}'. Treating this as a first publish.");
            return false;
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException($"Failed to query repository version for {moduleName} on '{repositoryName}'. Use -Force to publish without version check. {ex.Message}");
        }

        if (state.Latest is null)
            return false;

        if (allowExistingExactVersion && state.ExactVersionExists)
            return true;

        var comparison = publishVersion.CompareTo(state.Latest.Value);
        if (comparison <= 0)
            throw new InvalidOperationException($"Module version '{publishVersionText}' is not greater than repository version '{FormatSemVer(state.Latest.Value.Version.ToString(), state.Latest.Value.PreRelease)}' for '{moduleName}'. Use -Force to publish anyway.");

        return false;
    }

    internal static bool IsRepositoryPackageNotFound(string moduleName, Exception exception)
    {
        if (string.IsNullOrWhiteSpace(moduleName) || exception is null)
            return false;

        if (exception is ManagedModuleRepositoryException managedException &&
            managedException.Operation.Equals("VersionQuery", StringComparison.OrdinalIgnoreCase) &&
            managedException.StatusCode == 404)
        {
            return true;
        }

        if (exception is ManagedModuleRepositoryException localRepositoryException &&
            localRepositoryException.Operation.Equals("VersionQuery", StringComparison.OrdinalIgnoreCase) &&
            localRepositoryException.StatusCode is null &&
            localRepositoryException.Message.IndexOf("Local repository folder was not found", StringComparison.OrdinalIgnoreCase) >= 0)
        {
            return true;
        }

        var message = exception.ToString();
        return message.IndexOf(moduleName, StringComparison.OrdinalIgnoreCase) >= 0 &&
               (message.IndexOf("could not be found in repository", StringComparison.OrdinalIgnoreCase) >= 0 ||
                message.IndexOf("no match was found", StringComparison.OrdinalIgnoreCase) >= 0 ||
                message.IndexOf("no packages found", StringComparison.OrdinalIgnoreCase) >= 0 ||
                message.IndexOf("no results", StringComparison.OrdinalIgnoreCase) >= 0);
    }

    internal static string GetRepositoryVersionText(PSResourceInfo resource)
    {
        if (resource is null)
            throw new ArgumentNullException(nameof(resource));

        return FormatSemVer(resource.Version, resource.PreRelease);
    }

    private static bool HasRepositoryUris(PublishRepositoryConfiguration repo)
        => repo is not null &&
           (!string.IsNullOrWhiteSpace(repo.Uri) ||
            !string.IsNullOrWhiteSpace(repo.SourceUri) ||
            !string.IsNullOrWhiteSpace(repo.PublishUri));

    private bool EnsureRepositoryRegistered(PublishTool tool, string repositoryName, PublishRepositoryConfiguration repo)
    {
        if (tool == PublishTool.PowerShellGet)
        {
            var sourceUri = string.IsNullOrWhiteSpace(repo.SourceUri)
                ? (string.IsNullOrWhiteSpace(repo.Uri) ? repo.PublishUri : repo.Uri)
                : repo.SourceUri;
            var publishUri = string.IsNullOrWhiteSpace(repo.PublishUri)
                ? (string.IsNullOrWhiteSpace(repo.Uri) ? repo.SourceUri : repo.Uri)
                : repo.PublishUri;

            if (string.IsNullOrWhiteSpace(sourceUri) || string.IsNullOrWhiteSpace(publishUri))
            {
                throw new InvalidOperationException(
                    $"Repository '{repositoryName}' is missing SourceUri/PublishUri/Uri for PowerShellGet registration.");
            }

            return _powerShellGet.EnsureRepositoryRegistered(
                repositoryName,
                sourceUri!,
                publishUri!,
                trusted: repo.Trusted,
                timeout: TimeSpan.FromMinutes(2));
        }

        var uri = ModulePublishDependencyPolicy.PSResourceGetRegistrationUri(repo);

        if (string.IsNullOrWhiteSpace(uri))
            throw new InvalidOperationException($"Repository '{repositoryName}' is missing Uri/PublishUri/SourceUri for PSResourceGet registration.");

        return _psResourceGet.EnsureRepositoryRegistered(
            name: repositoryName,
            uri: uri!,
            trusted: repo.Trusted,
            priority: repo.Priority,
            apiVersion: repo.ApiVersion,
            timeout: TimeSpan.FromMinutes(2));
    }

    private void UnregisterRepository(PublishTool tool, string repositoryName)
    {
        if (tool == PublishTool.PowerShellGet)
        {
            _powerShellGet.UnregisterRepository(repositoryName, timeout: TimeSpan.FromMinutes(2));
            return;
        }

        _psResourceGet.UnregisterRepository(repositoryName, timeout: TimeSpan.FromMinutes(2));
    }

    private static PublishRepositoryConfiguration CloneRegisteredRepository(PublishRepositoryConfiguration repo, RepositoryCredential? credential)
        => CloneRepositoryForPublish(repo, credential, ensureRegistered: false, unregisterAfterUse: false);

    private static PublishRepositoryConfiguration CloneRepositoryForPublish(
        PublishRepositoryConfiguration repo,
        RepositoryCredential? credential,
        bool ensureRegistered = false,
        bool unregisterAfterUse = false)
        => new()
        {
            Name = repo.Name,
            Uri = repo.Uri,
            SourceUri = repo.SourceUri,
            PublishUri = repo.PublishUri,
            UseProviderEndpointDefaults = repo.UseProviderEndpointDefaults,
            Trusted = repo.Trusted,
            Priority = repo.Priority,
            ApiVersion = repo.ApiVersion,
            EnsureRegistered = ensureRegistered,
            UnregisterAfterUse = unregisterAfterUse,
            Credential = credential,
            CredentialProvider = credential is null ? CloneCredentialProvider(repo.CredentialProvider) : null
        };

    private static PublishRepositoryConfiguration? NormalizeRepositoryPaths(
        PublishRepositoryConfiguration? repository,
        string projectRoot)
        => repository is null
            ? null
            : new PublishRepositoryConfiguration
            {
                Name = repository.Name,
                Uri = NormalizeRepositoryPath(repository.Uri, projectRoot),
                SourceUri = NormalizeRepositoryPath(repository.SourceUri, projectRoot),
                PublishUri = NormalizeRepositoryPath(repository.PublishUri, projectRoot),
                UseProviderEndpointDefaults = repository.UseProviderEndpointDefaults,
                Trusted = repository.Trusted,
                Priority = repository.Priority,
                ApiVersion = repository.ApiVersion,
                EnsureRegistered = repository.EnsureRegistered,
                UnregisterAfterUse = repository.UnregisterAfterUse,
                Credential = repository.Credential is null ? null : new RepositoryCredential
                {
                    UserName = repository.Credential.UserName,
                    Secret = repository.Credential.Secret,
                    SecretFilePath = string.IsNullOrWhiteSpace(repository.Credential.SecretFilePath)
                        ? repository.Credential.SecretFilePath
                        : Path.GetFullPath(Path.Combine(projectRoot, repository.Credential.SecretFilePath!)),
                    SecretEnvironmentVariable = repository.Credential.SecretEnvironmentVariable,
                    Source = repository.Credential.Source
                },
                CredentialProvider = CloneCredentialProvider(repository.CredentialProvider)
            };

    private static string? NormalizeRepositoryPath(string? source, string projectRoot)
        => string.IsNullOrWhiteSpace(source)
            ? source
            : ManagedModuleRepositoryPathResolver.NormalizeSource(source!, projectRoot);

    private static RepositoryCredentialProviderConfiguration? CloneCredentialProvider(RepositoryCredentialProviderConfiguration? provider)
        => provider is null
            ? null
            : new RepositoryCredentialProviderConfiguration
            {
                Kind = provider.Kind,
                UserName = provider.UserName,
                JFrogPlatformUri = provider.JFrogPlatformUri,
                JFrogOidcProvider = provider.JFrogOidcProvider,
                JFrogOidcTokenId = provider.JFrogOidcTokenId,
                JFrogOidcTokenIdEnvironmentVariable = provider.JFrogOidcTokenIdEnvironmentVariable,
                JFrogOidcProviderType = provider.JFrogOidcProviderType
            };

    private static (string RepositoryName, PublishRepositoryConfiguration? Repository) ResolveRepository(PublishConfiguration publish)
    {
        var repoConfig = publish.Repository;

        var name = repoConfig is not null && !string.IsNullOrWhiteSpace(repoConfig.Name)
            ? repoConfig.Name!.Trim()
            : (string.IsNullOrWhiteSpace(publish.RepositoryName) ? "PSGallery" : publish.RepositoryName!.Trim());

        return (name, repoConfig);
    }

    private ModulePublishResult PublishToGitHub(
        PublishConfiguration publish,
        ModulePipelinePlan plan,
        IReadOnlyList<ArtefactBuildResult> artefactResults,
        Action? remotePublishAttempted,
        IGitHubReleaseProgressReporter? gitHubProgress)
    {
        if (string.IsNullOrWhiteSpace(publish.UserName))
            throw new InvalidOperationException("UserName is required for GitHub publishing.");
        if (string.IsNullOrWhiteSpace(publish.ApiKey))
            throw new InvalidOperationException("API key (token) is required for GitHub publishing.");

        var owner = publish.UserName!.Trim();
        var repo = string.IsNullOrWhiteSpace(publish.RepositoryName) ? plan.ModuleName : publish.RepositoryName!.Trim();
        var versionText = ModulePathTokenFormatter.FormatVersionWithPreRelease(plan.ResolvedVersion, plan.PreRelease);
        var tag = GetGitHubTag(publish, plan.ModuleName, plan.ResolvedVersion, plan.PreRelease);

        var isPreRelease = !string.IsNullOrWhiteSpace(plan.PreRelease) && !publish.DoNotMarkAsPreRelease;

        var selected = SelectPackedArtefacts(artefactResults, publish.ID, owner, repo, tag);
        ValidateDirectGitHubArtefactAssets(selected);
        var assets = selected
            .SelectMany(static artefact => new[] { artefact.OutputPath }.Concat(artefact.EvidencePaths))
            .Where(static path => !string.IsNullOrWhiteSpace(path))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var missingAsset = assets.FirstOrDefault(static asset => string.IsNullOrWhiteSpace(asset) || !File.Exists(asset));
        if (missingAsset is not null)
            throw new FileNotFoundException($"GitHub release asset was not found: {missingAsset}", missingAsset);
        var gitHub = _gitHub ?? throw new InvalidOperationException(
            "GitHub publishing needs a GitHub release publisher. Create the module publisher with the constructor that takes an IGitHubReleasePublisher.");
        string checksumCatalog = WriteDirectGitHubChecksumCatalog(selected, assets);
        assets = assets.Concat(new[] { checksumCatalog }).ToArray();

        _logger.Info($"Publishing GitHub release {owner}/{repo} tag '{tag}' with {assets.Length} asset(s)");
        remotePublishAttempted?.Invoke();
        var created = gitHub.PublishRelease(CreateGitHubReleaseRequest(publish, plan, assets, gitHubProgress));
        if (created is null || !created.Succeeded)
            throw new InvalidOperationException($"GitHub release publisher reported that release {owner}/{repo} tag '{tag}' did not complete.");

        var releaseUrl = string.IsNullOrWhiteSpace(created.HtmlUrl)
            ? $"https://github.com/{owner}/{repo}/releases/tag/{tag}"
            : created.HtmlUrl;

        _logger.Info($"Published GitHub release {owner}/{repo} tag '{tag}' ({versionText}) => {releaseUrl}");

        return new ModulePublishResult(
            destination: PublishDestination.GitHub,
            repositoryName: repo,
            userName: owner,
            tagName: tag,
            versionText: versionText,
            isPreRelease: isPreRelease,
            assetPaths: assets,
            releaseUrl: releaseUrl,
            succeeded: true,
            errorMessage: null);
    }

    internal static string GetGitHubTag(PublishConfiguration publish, string moduleName, string resolvedVersion, string? preRelease)
    {
        if (publish is null)
            throw new ArgumentNullException(nameof(publish));

        if (string.IsNullOrWhiteSpace(publish.OverwriteTagName))
            return "v" + ModulePathTokenFormatter.FormatVersionWithPreRelease(resolvedVersion, preRelease);

        return ModulePathTokenFormatter.ReplacePathTokens(publish.OverwriteTagName!, moduleName, resolvedVersion, preRelease);
    }

    private static ArtefactBuildResult[] SelectPackedArtefacts(
        IReadOnlyList<ArtefactBuildResult> artefactResults, string? id, string owner, string repository, string tag)
    {
        var packed = artefactResults
            .Where(a => a is not null && (a.Type == ArtefactType.Packed || a.Type == ArtefactType.ScriptPacked))
            .ToArray();

        if (packed.Length == 0)
        {
            var produced = artefactResults.Where(static artefact => artefact is not null)
                .Select(static artefact => string.IsNullOrWhiteSpace(artefact.Id) ? artefact.Type.ToString() : $"{artefact.Type} (ID '{artefact.Id}')")
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
            string producedText = produced.Length == 0 ? "(none)" : string.Join(", ", produced);
            string requested = string.IsNullOrWhiteSpace(id) ? string.Empty : $" Publish requests artefact ID '{id}'.";
            throw new InvalidOperationException(
                $"GitHub release {owner}/{repository} tag '{tag}' needs a Packed or ScriptPacked artefact.{requested} " +
                $"Produced artefacts [{producedText}]. Enable a Packed or ScriptPacked artefact in the build configuration.");
        }

        if (string.IsNullOrWhiteSpace(id))
            return new[] { packed[0] };

        var idValue = id!.Trim();
        var selected = packed.Where(a => string.Equals(a.Id, idValue, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (selected.Length == 0)
        {
            var available = packed.Select(a => a.Id).Where(s => !string.IsNullOrWhiteSpace(s)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            var availText = available.Length == 0 ? "(none)" : string.Join(", ", available);
            throw new InvalidOperationException($"No packed artefacts matched ID '{id}'. Available IDs: {availText}");
        }
        return selected;
    }


}
