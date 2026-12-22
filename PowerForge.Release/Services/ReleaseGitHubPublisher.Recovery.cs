using static PowerForge.PowerForgeReleaseService;

namespace PowerForge;

internal sealed partial class ReleaseGitHubPublisher
{
    internal static bool ApplyVerifiedGitHubRecoveryPublishingOverrides(
        PowerForgeReleaseSpec spec,
        PowerForgeReleaseRequest request)
    {
        var gitHub = spec.GitHub;
        if (gitHub is null ||
            request.ModuleRunMode != ConfigurationGateMode.Publish ||
            request.PublishProjectGitHub == false ||
            !gitHub.Publish ||
            !IsVerifiedGitHubRecoveryRequested(gitHub))
        {
            return false;
        }

        ValidateVerifiedGitHubRecoveryConfiguration(gitHub);
        if (gitHub.RecoverPublishedRegistryAssetsBeforeGitHubRelease)
        {
            if (gitHub.PublishedModuleAlreadyExists)
                request.ModuleIncludePublishing = false;
            return gitHub.PublishedModuleAlreadyExists && request.PublishNuget == false;
        }

        request.PublishNuget = false;
        request.ModuleIncludePublishing = false;
        return true;
    }

    internal static void ValidateVerifiedGitHubRecoveryConfiguration(PowerForgeReleaseGitHubOptions gitHub)
    {
        var error = GetVerifiedGitHubRecoveryConfigurationError(gitHub);
        if (error is not null)
            throw new InvalidOperationException(error);
    }

    private static string? GetVerifiedGitHubRecoveryConfigurationError(PowerForgeReleaseGitHubOptions gitHub)
    {
        if (gitHub.NuGetIndexingTimeoutSeconds is < 1 or > 86400)
            return "NuGetIndexingTimeoutSeconds must be between 1 and 86400.";
        if (!IsExactGitCommitSha(gitHub.Commitish))
            return "Verified GitHub recovery requires GitHub.Commitish to be an exact 40-character commit SHA.";
        if (!gitHub.RequirePublishedNuGetAssets)
            return "Verified GitHub recovery requires exact published NuGet-byte restoration.";
        if (!gitHub.RequirePublishedModuleAssets || string.IsNullOrWhiteSpace(gitHub.PublishedModuleSource))
            return "Verified GitHub recovery requires exact published module-payload restoration and its repository source.";
        if (gitHub.RecoverPublishedRegistryAssetsBeforeGitHubRelease)
        {
            if (gitHub.ReuseExistingRelease ||
                gitHub.RequireExpectedExistingRelease ||
                gitHub.ExpectedExistingReleaseId.HasValue ||
                gitHub.RequirePublishedStableRelease ||
                gitHub.ReplaceExistingAssets)
            {
                return "Pre-GitHub registry recovery requires a new release and cannot enable existing-release reuse or replacement.";
            }
            return null;
        }
        if (gitHub.PublishedModuleAlreadyExists)
            return "PublishedModuleAlreadyExists is valid only for pre-GitHub registry recovery.";
        if (!gitHub.RequireExpectedExistingRelease || gitHub.ExpectedExistingReleaseId.GetValueOrDefault() <= 0)
            return "Verified GitHub recovery requires an exact preflight-bound existing release ID.";
        if (!gitHub.RequirePublishedStableRelease)
            return "Verified GitHub recovery requires the existing release to remain published and stable.";
        if (!gitHub.ReplaceExistingAssets)
            return "Verified GitHub recovery requires same-name asset replacement mode.";
        return null;
    }

    internal static bool IsVerifiedGitHubRecoveryRequested(PowerForgeReleaseGitHubOptions gitHub)
        => gitHub.RequirePublishedNuGetAssets ||
           gitHub.RequirePublishedModuleAssets ||
           gitHub.RecoverPublishedRegistryAssetsBeforeGitHubRelease ||
           gitHub.PublishedModuleAlreadyExists;

    private PowerForgeUnifiedGitHubReleaseResult? RestorePublishedNuGetAssetsForGitHubRecovery(
        PowerForgeReleaseSpec spec,
        PowerForgeReleaseGitHubOptions gitHub,
        PowerForgeReleaseResult result,
        string owner,
        string repository,
        string version,
        CancellationToken cancellationToken,
        out string[] recoveredAssets,
        out string[] recoveredReleaseZips)
    {
        recoveredAssets = Array.Empty<string>();
        recoveredReleaseZips = Array.Empty<string>();
        if (!gitHub.RequirePublishedNuGetAssets)
            return null;

        var exactExistingReleaseBound = gitHub.ReuseExistingRelease &&
                                        gitHub.RequireExpectedExistingRelease &&
                                        gitHub.ExpectedExistingReleaseId.GetValueOrDefault() > 0;
        if (!exactExistingReleaseBound &&
            !gitHub.RecoverPublishedRegistryAssetsBeforeGitHubRelease)
        {
            return CreateNuGetRecoveryError(
                owner,
                repository,
                version,
                "Published NuGet byte recovery requires either an exact existing GitHub release or pre-GitHub registry recovery binding.");
        }

        var verification = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            var recovered = _restorePublishedNuGetAssets is null
                ? new PublishedNuGetAssetRecoveryService(_logger, indexingTimeout:
                    gitHub.NuGetIndexingTimeoutSeconds is int seconds ? TimeSpan.FromSeconds(seconds) : null).Restore(
                    spec.Packages?.PublishSource ?? string.Empty,
                    version,
                    result.ReleaseAssets,
                    cancellationToken)
                : _restorePublishedNuGetAssets(
                    spec.Packages?.PublishSource ?? string.Empty,
                    version,
                    result.ReleaseAssets,
                    cancellationToken);
            recoveredAssets = recovered
                .Where(path => string.Equals(Path.GetExtension(path), ".nupkg", StringComparison.OrdinalIgnoreCase))
                .ToArray();
            recoveredReleaseZips = recovered
                .Where(path => string.Equals(Path.GetExtension(path), ".zip", StringComparison.OrdinalIgnoreCase))
                .ToArray();
            if (_restorePublishedNuGetAssets is null)
            {
                PublishedRegistryProvenanceValidator.ValidateNuGetPackages(
                    recoveredAssets,
                    version,
                    $"https://github.com/{owner}/{repository}",
                    gitHub.Commitish!);
            }
            return null;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            return CreateNuGetRecoveryError(
                owner,
                repository,
                version,
                "Unable to restore exact published NuGet bytes for verified GitHub recovery. " +
                exception.Message);
        }
        finally
        {
            if (result.Packages?.Result.Release?.NuGetPublication is { } metrics)
                metrics.RegistryVerification = verification.Elapsed;
        }
    }

    private static bool IsExactGitCommitSha(string? value)
        => value is { Length: 40 } && value.All(Uri.IsHexDigit);

    private PowerForgeUnifiedGitHubReleaseResult? RestorePublishedModuleAssetsForGitHubRecovery(
        PowerForgeReleaseGitHubOptions gitHub,
        PowerForgeReleaseResult result,
        string owner,
        string repository,
        string version,
        CancellationToken cancellationToken,
        out string[] recoveredAssets)
    {
        recoveredAssets = Array.Empty<string>();
        if (!gitHub.RequirePublishedModuleAssets)
            return null;

        var moduleAssets = result.ReleaseAssetEntries
            .Where(static entry => entry.Category == PowerForgeReleaseAssetCategory.Module)
            .Select(static entry => entry.StagedPath ?? entry.Path)
            .Where(static path => !string.IsNullOrWhiteSpace(path))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (moduleAssets.Length == 0)
            return null;

        try
        {
            recoveredAssets = _restorePublishedModuleAssets is null
                ? new PublishedModuleAssetRecoveryService(_logger).Restore(
                    gitHub.PublishedModuleSource ?? string.Empty,
                    result.ModulePlan?.ModuleName ?? string.Empty,
                    version,
                    moduleAssets,
                    cancellationToken)
                : _restorePublishedModuleAssets(
                    gitHub.PublishedModuleSource ?? string.Empty,
                    result.ModulePlan?.ModuleName ?? string.Empty,
                    version,
                    moduleAssets,
                    cancellationToken);
            if (_restorePublishedModuleAssets is null)
            {
                PublishedRegistryProvenanceValidator.ValidateModuleArchives(
                    recoveredAssets,
                    result.ModulePlan?.ModuleName ?? string.Empty,
                    version,
                    $"https://github.com/{owner}/{repository}",
                    gitHub.Commitish!);
            }
            return null;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            return CreateNuGetRecoveryError(
                owner,
                repository,
                version,
                "Unable to restore the published module payload for verified GitHub recovery. " +
                exception.Message);
        }
    }

    private static PowerForgeUnifiedGitHubReleaseResult CreateNuGetRecoveryError(
        string owner,
        string repository,
        string version,
        string message)
        => new()
        {
            Owner = owner,
            Repository = repository,
            Version = version,
            Success = false,
            ErrorMessage = message
        };
}
