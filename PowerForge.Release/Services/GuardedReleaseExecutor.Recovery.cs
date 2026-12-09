using System.Net;
using System.Net.Http;
using System.Text.RegularExpressions;
using static PowerForge.PowerForgeReleaseService;
using static PowerForge.ReleaseGitHubPublisher;

namespace PowerForge;

internal sealed partial class GuardedReleaseExecutor
{
    private const string GuardedGallerySource = "https://www.powershellgallery.com/api/v2";
    private const string GuardedNuGetSource = "https://api.nuget.org/v3/index.json";

    private static void ValidateGuardedRecoveryConfiguration(
        PowerForgeReleaseSpec spec, ModulePipelineConfigurationContext module, string version)
    {
        var github = spec.GitHub ?? throw new InvalidOperationException("Guarded publication requires a GitHub section.");
        if (!github.Publish || github.IsPreRelease || github.IsDraft || !string.IsNullOrWhiteSpace(spec.Module?.PreReleaseTag))
            throw new InvalidOperationException("Guarded publication requires a stable unified GitHub release.");
        var source = spec.Packages!.PublishSource ?? GuardedNuGetSource;
        if (!string.Equals(source.TrimEnd('/'), GuardedNuGetSource, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Guarded recovery currently supports the public NuGet.org feed.");
        var galleries = module.Spec.Segments.OfType<ConfigurationPublishSegment>().Select(segment => segment.Configuration)
            .Where(configuration => configuration.Enabled && configuration.Destination == PublishDestination.PowerShellGallery).ToArray();
        if (galleries.Length != 1 || !IsGuardedPublicGallery(galleries[0]))
            throw new InvalidOperationException("Guarded publication requires one enabled public PSGallery destination.");
        if (galleries[0].Tool != PublishTool.ManagedModule && galleries[0].Tool != PublishTool.PSResourceGet)
            throw new InvalidOperationException("Guarded PSGallery publication requires an explicit ManagedModule or PSResourceGet tool so the verified endpoint cannot change.");
        var owner = FirstNonEmpty(github.Owner, spec.Packages.GitHubUsername)?.Trim();
        var repository = FirstNonEmpty(github.Repository, spec.Packages.GitHubRepositoryName)?.Trim();
        if (string.IsNullOrWhiteSpace(owner) || string.IsNullOrWhiteSpace(repository) ||
            !IsGuardedPublicIdentifier(owner!) || !IsGuardedPublicIdentifier(repository!))
            throw new InvalidOperationException("GitHub release owner or repository contains unsupported characters or is missing.");
        var tag = ApplyUnifiedGitHubTemplate(FirstNonEmpty(github.TagTemplate, "v{Version}")!, repository!, version);
        if (string.IsNullOrWhiteSpace(tag) || tag.IndexOfAny(new[] { '{', '}' }) >= 0)
            throw new InvalidOperationException("The GitHub release tag template did not resolve to an exact tag.");
    }

    private static void ValidateGuardedRegistryIdentifiers(string moduleName, IEnumerable<string> packages)
    {
        foreach (var package in packages)
            if (!IsGuardedPublicIdentifier(package))
                throw new InvalidOperationException($"Invalid public NuGet package id '{package}'.");
        if (!IsGuardedPublicIdentifier(moduleName))
            throw new InvalidOperationException($"Invalid public PowerShell module name '{moduleName}'.");
    }

    internal void ApplyGuardedNuGetReadback(
        ProjectBuildConfiguration packages, PowerForgeReleaseRequest request,
        GuardedReleaseRecovery recovery, string[] packageIds)
    {
        // The package feed readback cannot establish that companion symbols were uploaded.
        if (packages.IncludeSymbols == true || packageIds.Length == 0 ||
            !new HashSet<string>(recovery.PublishedPackages, StringComparer.OrdinalIgnoreCase).SetEquals(packageIds))
            return;

        // The publish flag also triggers packing when Build is omitted or false.
        // Keep the staged package inventory that GitHub recovery will replace with public bytes.
        packages.Build = true;
        request.PublishNuget = false;
        _logger.Info("All selected NuGet packages already match this release. Skipping NuGet uploads and restoring the published bytes for GitHub.");
    }

    private GuardedReleaseRecovery PrepareGuardedRecovery(
        PowerForgeReleaseSpec spec, string source, ModulePipelineConfigurationContext module,
        string moduleName, string version, string revision,
        string[] packages, string evidence, CancellationToken cancellationToken)
    {
        var github = spec.GitHub!;
        spec.Packages!.PublishSource = GuardedNuGetSource;
        var galleries = module.Spec.Segments.OfType<ConfigurationPublishSegment>().Select(segment => segment.Configuration)
            .Where(configuration => configuration.Enabled && configuration.Destination == PublishDestination.PowerShellGallery)
            .ToArray();
        ValidateGuardedGalleryEndpoint(galleries[0], module.ProjectRoot, cancellationToken);
        var configDirectory = Path.GetDirectoryName(source)!;
        var destination = ResolveUnifiedGitHubConfiguration(spec, github, configDirectory);
        if (destination.Error is not null)
            throw new InvalidOperationException(destination.Error.ErrorMessage);
        var owner = destination.Owner!;
        var repository = destination.Repository!;
        var tag = ApplyUnifiedGitHubTemplate(FirstNonEmpty(github.TagTemplate, "v{Version}")!, repository, version);
        github.TagTemplate = tag;
        var state = new GitHubReleasePublisher(_logger)
            .InspectGuardedRecovery(owner, repository, destination.Token!, tag, revision, cancellationToken);
        github.Owner = owner;
        github.Repository = repository;
        github.ReuseExistingRelease = state.ReuseEnabled;
        github.ReplaceExistingAssets = state.ReuseEnabled;
        github.RequireExpectedExistingRelease = state.ReuseEnabled;
        github.ExpectedExistingReleaseId = state.ReleaseId;
        github.RequirePublishedStableRelease = state.ReuseEnabled;
        github.RequirePublishedNuGetAssets = true;
        github.RequirePublishedModuleAssets = true;
        github.PublishedModuleSource = GuardedGallerySource;
        github.RecoverPublishedRegistryAssetsBeforeGitHubRelease = !state.ReuseEnabled;
        if (!state.ReuseEnabled)
        {
            ProbeGuardedRegistries(state, packages, moduleName, version, $"https://github.com/{owner}/{repository}",
                revision, evidence, cancellationToken);
        }
        github.PublishedModuleAlreadyExists = !state.ReuseEnabled && state.ModulePublished;
        return state;
    }

    private static bool IsGuardedPublicGallery(PublishConfiguration configuration)
    {
        var repository = configuration.Repository;
        var name = FirstNonEmpty(repository?.Name, configuration.RepositoryName, "PSGallery");
        return string.Equals(name, "PSGallery", StringComparison.OrdinalIgnoreCase) &&
            new[] { repository?.Uri, repository?.SourceUri, repository?.PublishUri }
                .Where(uri => !string.IsNullOrWhiteSpace(uri))
                .All(uri => string.Equals(uri!.TrimEnd('/'), GuardedGallerySource, StringComparison.OrdinalIgnoreCase));
    }

    private static void ValidateGuardedGalleryEndpoint(
        PublishConfiguration publish, string projectRoot, CancellationToken cancellationToken)
    {
        if (ModulePublisher.ShouldUseManagedModuleForAuto(publish, projectRoot))
            return;

        var tool = publish.Tool == PublishTool.Auto ? PublishTool.PSResourceGet : publish.Tool;
        var diagnostic = new RepositoryDiagnosticService();
        var registration = diagnostic.Inspect(new RepositoryDiagnosticRequest
        {
            RepositoryName = "PSGallery",
            RepositoryUri = GuardedGallerySource,
            Tool = tool,
            WorkingDirectory = projectRoot
        }, cancellationToken);

        if (registration.RepositoryFound != true || !string.Equals(
                registration.RegisteredUri?.TrimEnd('/'), GuardedGallerySource, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"Guarded publication could not verify the public PSGallery publish endpoint for {tool}.");
    }

    private static void ProbeGuardedRegistries(
        GuardedReleaseRecovery state, string[] packages, string moduleName, string version, string repositoryUrl,
        string revision, string evidence, CancellationToken cancellationToken)
    {
        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
        var published = new List<string>();
        foreach (var package in packages.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var id = package.ToLowerInvariant();
            var url = $"https://api.nuget.org/v3-flatcontainer/{id}/{version}/{id}.{version}.nupkg";
            if (VerifyGuardedRegistryPackage(client, url, evidence, cancellationToken,
                    path => PublishedRegistryProvenanceValidator.ValidateNuGetPackages(new[] { path }, version, repositoryUrl, revision)))
                published.Add(package);
        }
        var galleryUrl = $"https://cdn.powershellgallery.com/packages/{moduleName.ToLowerInvariant()}.{version}.nupkg";
        state.ModulePublished = VerifyGuardedRegistryPackage(client, galleryUrl, evidence, cancellationToken,
            path => PublishedRegistryProvenanceValidator.ValidateModuleArchives(new[] { path }, moduleName, version, repositoryUrl, revision));
        state.PublishedPackages = published.ToArray();
    }

    private static bool VerifyGuardedRegistryPackage(
        HttpClient client, string url, string evidence, CancellationToken cancellationToken, Action<string> validate)
    {
        using var transfer = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        transfer.CancelAfter(TimeSpan.FromMinutes(2));
        var path = Path.Combine(evidence, $"registry-readback-{Guid.NewGuid():N}.nupkg");
        try
        {
            using var response = client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, transfer.Token)
                .ConfigureAwait(false).GetAwaiter().GetResult();
            if (response.StatusCode == HttpStatusCode.NotFound)
                return false;
            response.EnsureSuccessStatusCode();
            using (var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write))
            using (var stream = response.Content.ReadAsStreamAsync().ConfigureAwait(false).GetAwaiter().GetResult())
                stream.CopyToAsync(output, 81920, transfer.Token).ConfigureAwait(false).GetAwaiter().GetResult();
            validate(path);
            return true;
        }
        catch (OperationCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException($"Timed out reading the exact registry package at '{url}'.", exception);
        }
        finally
        {
            if (File.Exists(path))
                File.Delete(path);
        }
    }

    private static bool IsGuardedPublicIdentifier(string? value)
        => !string.IsNullOrWhiteSpace(value) && Regex.IsMatch(value!, "^[A-Za-z0-9_.-]+$", RegexOptions.CultureInvariant);
}
