using static PowerForge.PowerForgeReleaseService;

namespace PowerForge;

internal sealed partial class ReleaseGitHubPublisher
{
    internal static string ApplyGitHubTemplate(string template, string target, string version, string repository)
    {
        var now = DateTime.Now;
        var utcNow = DateTime.UtcNow;
        return template
            .Replace("{Target}", target)
            .Replace("{Project}", target)
            .Replace("{Version}", version)
            .Replace("{Repo}", repository)
            .Replace("{Repository}", repository)
            .Replace("{Date}", now.ToString("yyyy.MM.dd"))
            .Replace("{UtcDate}", utcNow.ToString("yyyy.MM.dd"))
            .Replace("{DateTime}", now.ToString("yyyyMMddHHmmss"))
            .Replace("{UtcDateTime}", utcNow.ToString("yyyyMMddHHmmss"))
            .Replace("{Timestamp}", now.ToString("yyyyMMddHHmmss"))
            .Replace("{UtcTimestamp}", utcNow.ToString("yyyyMMddHHmmss"));
    }

    internal static string ApplyUnifiedGitHubTemplate(string template, string repository, string version)
    {
        var now = DateTime.Now;
        var utcNow = DateTime.UtcNow;
        return template
            .Replace("{Target}", string.Empty)
            .Replace("{Project}", string.Empty)
            .Replace("{Version}", version)
            .Replace("{Repo}", repository)
            .Replace("{Repository}", repository)
            .Replace("{Date}", now.ToString("yyyy.MM.dd"))
            .Replace("{UtcDate}", utcNow.ToString("yyyy.MM.dd"))
            .Replace("{DateTime}", now.ToString("yyyyMMddHHmmss"))
            .Replace("{UtcDateTime}", utcNow.ToString("yyyyMMddHHmmss"))
            .Replace("{Timestamp}", now.ToString("yyyyMMddHHmmss"))
            .Replace("{UtcTimestamp}", utcNow.ToString("yyyyMMddHHmmss"));
    }

    internal static (string? Owner, string? Repository, string? Token, PowerForgeUnifiedGitHubReleaseResult? Error) ResolveUnifiedGitHubConfiguration(
        PowerForgeReleaseSpec spec,
        PowerForgeReleaseGitHubOptions gitHub,
        string configDirectory)
    {
        var owner = FirstNonEmpty(gitHub.Owner, spec.Packages?.GitHubUsername)?.Trim();
        var repository = FirstNonEmpty(gitHub.Repository, spec.Packages?.GitHubRepositoryName)?.Trim();
        var token = ResolveSecret(FirstNonEmpty(gitHub.Token, spec.Packages?.GitHubAccessToken), FirstNonEmpty(gitHub.TokenFilePath, spec.Packages?.GitHubAccessTokenFilePath), FirstNonEmpty(gitHub.TokenEnvName, spec.Packages?.GitHubAccessTokenEnvName), configDirectory);

        if (string.IsNullOrWhiteSpace(owner) || string.IsNullOrWhiteSpace(repository))
        {
            return (owner, repository, token, new PowerForgeUnifiedGitHubReleaseResult
            {
                Owner = owner ?? string.Empty,
                Repository = repository ?? string.Empty,
                Success = false,
                ErrorMessage = "Unified GitHub release publishing requires Owner and Repository (or package GitHub defaults)."
            });
        }

        if (string.IsNullOrWhiteSpace(token))
        {
            return (owner, repository, token, new PowerForgeUnifiedGitHubReleaseResult
            {
                Owner = owner!,
                Repository = repository!,
                Success = false,
                ErrorMessage = "Unified GitHub release publishing requires a GitHub token (direct value, file, or environment variable)."
            });
        }

        return (owner, repository, token, null);
    }

    internal string EnsureUnifiedGitHubVersionAvailable(
        PowerForgeReleaseSpec spec,
        string releaseConfigPath,
        PowerForgeReleaseRequest request,
        string candidateVersion)
    {
        var gitHub = spec.GitHub
            ?? throw new InvalidOperationException("Unified GitHub release options were not configured.");
        var configDirectory = Path.GetDirectoryName(releaseConfigPath) ?? Directory.GetCurrentDirectory();
        var resolved = ResolveUnifiedGitHubConfiguration(spec, gitHub, configDirectory);
        if (resolved.Error is not null)
            throw new InvalidOperationException(resolved.Error.ErrorMessage);

        var expectedVersion = request.ModuleVersion ?? spec.Module?.ModuleVersion;
        if (string.IsNullOrWhiteSpace(expectedVersion))
            return candidateVersion;

        var tagTemplate = string.IsNullOrWhiteSpace(gitHub.TagTemplate)
            ? "v{Version}"
            : gitHub.TagTemplate!;
        var availability = new GitHubReleaseVersionAvailabilityService(
            _logger,
            _probeGitHubReleaseVersion);
        return availability.EnsureAvailable(
            expectedVersion!,
            candidateVersion,
            resolved.Owner!,
            resolved.Repository!,
            resolved.Token!,
            version => ApplyUnifiedGitHubTemplate(tagTemplate, resolved.Repository!, version),
            gitHub.ReuseExistingRelease);
    }

    internal static string? ResolveUnifiedReleaseVersion(
        PowerForgeReleaseGitHubOptions options,
        PowerForgeReleaseResult result,
        string? sharedReleaseVersion)
    {
        var packageVersion = NormalizeReleaseVersion(sharedReleaseVersion);
        var moduleVersion = ResolveModuleReleaseVersion(result.ModulePlan);
        var assetVersion = ResolveUniqueAssetVersion(result.ReleaseAssetEntries);

        return options.VersionSource switch
        {
            PowerForgeReleaseVersionSource.Module => moduleVersion,
            PowerForgeReleaseVersionSource.Packages => packageVersion,
            PowerForgeReleaseVersionSource.Assets => assetVersion,
            _ => packageVersion ?? moduleVersion ?? assetVersion
        };
    }

    private static string? ResolveBuiltReleaseCommitish(
        PowerForgeReleaseGitHubOptions gitHub, PowerForgeReleaseResult builtResult)
    {
        if (!string.IsNullOrWhiteSpace(gitHub.Commitish))
            return gitHub.Commitish!.Trim();

        var commits = new[]
            {
                ResolveBuiltToolSourceCommit(builtResult),
                builtResult.ModuleSourceCommitSha,
                builtResult.Packages?.Result.Release?.SourceCommitSha
            }
            .Concat(builtResult.ModulePackagePlans.Select(plan => plan.Release.SourceCommitSha))
            .Where(GitObjectId.IsFull)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (commits.Length > 1)
            throw new InvalidOperationException(
                "Unified GitHub release artifacts were built from different source commits. Configure GitHub.Commitish explicitly to choose the release tag source.");
        return commits.SingleOrDefault();
    }

    private static string? ResolveToolReleaseCommitish(PowerForgeReleaseSpec spec, string? sourceCommit)
    {
        var configured = spec.GitHub?.Commitish?.Trim();
        if (string.Equals(configured, "HEAD", StringComparison.Ordinal))
            throw new InvalidOperationException("GitHub.Commitish HEAD requires a verified DotNet publish source checkout before publishing.");
        return string.IsNullOrWhiteSpace(configured) ? sourceCommit : configured;
    }
}
