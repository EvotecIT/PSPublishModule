namespace PowerForge;

internal sealed partial class PowerForgeReleaseService
{
    private static int CountConfiguredPackageProjects(ProjectBuildConfiguration packages)
    {
        if (packages.ExpectedVersionMapAsInclude && packages.ExpectedVersionMap?.Count > 0)
            return packages.ExpectedVersionMap.Count;
        if (packages.VersionTracks?.Count > 0)
        {
            return packages.VersionTracks.Values.Sum(track =>
                1 + (track.Projects?.Length ?? 0));
        }
        return 1;
    }

    private static int CountConfiguredToolOutputs(PowerForgeToolReleaseSpec tools, DotNetPublishSpec? dotNetSpec)
    {
        if (dotNetSpec is not null)
            return Math.Max(1, dotNetSpec.Targets.Sum(target =>
                Math.Max(1, target.Publish.Frameworks?.Length ?? 0) *
                Math.Max(1, target.Publish.Runtimes?.Length ?? 0) *
                Math.Max(1, target.Publish.Styles?.Length ?? 0)));

        return Math.Max(1, (tools.Targets ?? Array.Empty<PowerForgeToolReleaseTarget>()).Sum(target =>
            Math.Max(1, target.Frameworks?.Length ?? 0) *
            Math.Max(1, target.Runtimes?.Length ?? 0) *
            Math.Max(1, target.Flavors?.Length ?? 0)));
    }

    private void ValidateVersionCoordinationConfiguration(PowerForgeReleaseSpec spec, bool runModule)
    {
        if (!runModule || spec.Module?.SynchronizeVersionWithPackages != true)
            return;

        if (spec.Module.IncludesPackages)
        {
            throw new InvalidOperationException(
                "Module.SynchronizeVersionWithPackages cannot be combined with Module.IncludesPackages. " +
                "The outer release must own the package lane so it can resolve the shared version before building the module.");
        }

        if (spec.Packages is null)
            throw new InvalidOperationException("Module.SynchronizeVersionWithPackages requires a Packages section.");
        if (string.IsNullOrWhiteSpace(spec.Module.VersionPrimaryProject))
            throw new InvalidOperationException("Module.VersionPrimaryProject is required when package version synchronization is enabled.");
    }

    private static bool ShouldCoordinateModuleAndPackageVersions(
        PowerForgeReleaseSpec spec,
        bool runModule,
        bool runPackages)
        => runModule && runPackages && spec.Module?.SynchronizeVersionWithPackages == true;

    private string ResolveCoordinatedModuleVersionFloor(
        PowerForgeModuleReleaseOptions options,
        string releaseConfigPath,
        PowerForgeReleaseRequest request)
    {
        var expectedVersion = request.ModuleVersion ?? options.ModuleVersion;
        if (string.IsNullOrWhiteSpace(expectedVersion))
        {
            throw new InvalidOperationException(
                "Module.ModuleVersion is required when package version synchronization is enabled. " +
                "Use an exact version or an X-pattern such as 3.0.X.");
        }

        var configDirectory = Path.GetDirectoryName(releaseConfigPath) ?? Directory.GetCurrentDirectory();
        var repositoryRoot = Path.GetFullPath(Path.IsPathRooted(options.RepositoryRoot)
            ? options.RepositoryRoot!
            : Path.Combine(configDirectory, string.IsNullOrWhiteSpace(options.RepositoryRoot) ? "." : options.RepositoryRoot!));
        if (string.IsNullOrWhiteSpace(options.ManifestPath))
            throw new InvalidOperationException("Module.ManifestPath is required when package version synchronization is enabled.");

        var manifestPath = Path.GetFullPath(Path.IsPathRooted(options.ManifestPath)
            ? options.ManifestPath!
            : Path.Combine(repositoryRoot, options.ManifestPath!));
        if (!File.Exists(manifestPath))
            throw new FileNotFoundException($"Module manifest was not found: {manifestPath}", manifestPath);

        var moduleName = Path.GetFileNameWithoutExtension(manifestPath);
        var preRelease = request.ModulePreReleaseTag ?? options.PreReleaseTag;
        var step = new ModuleVersionStepper(_logger).Step(
            expectedVersion!,
            moduleName,
            manifestPath,
            prerelease: !string.IsNullOrWhiteSpace(preRelease),
            verifyRepositoryAvailability:
                request.ModuleRunMode == ConfigurationGateMode.Publish);
        var candidate = ModulePathTokenFormatter.FormatVersionWithPreRelease(step.Version, preRelease);
        if (!PackageVersionUtility.TryNormalizeExact(candidate, out var normalizedFloor))
            throw new InvalidOperationException($"Coordinated module version floor '{candidate}' is not a valid exact package version.");

        _logger.Info(
            $"Shared release version floor resolved from module '{moduleName}': {normalizedFloor}. " +
            $"Package project '{options.VersionPrimaryProject}' may resolve a higher version.");
        return normalizedFloor;
    }

    private ProjectBuildHostExecutionResult ExecutePackageRelease(
        ProjectBuildConfiguration packages,
        string configPath,
        PowerForgeReleaseRequest request,
        string? configurationOverride,
        bool publishUnifiedGitHub,
        string? releaseVersionFloor = null,
        string? releaseVersionFloorProject = null,
        bool forcePlanOnly = false,
        bool suppressPublishing = false,
        bool deferPublishing = false)
    {
        ApplyPackageRequestOverrides(packages, request, configurationOverride);
        var canApplyReleaseVersionFloor = packages.UpdateVersions != false;
        var packageRequest = new ProjectBuildHostRequest
        {
            ConfigPath = configPath,
            ExecuteBuild = !forcePlanOnly && !request.PlanOnly && !request.ValidateOnly,
            PlanOnly = forcePlanOnly || request.PlanOnly || request.ValidateOnly ? true : null,
            PublishNuget = suppressPublishing ? false : request.PublishNuget,
            PublishGitHub = suppressPublishing || publishUnifiedGitHub ? false : request.PublishProjectGitHub,
            ReleaseVersionFloor = canApplyReleaseVersionFloor ? releaseVersionFloor : null,
            ReleaseVersionFloorProject = canApplyReleaseVersionFloor ? releaseVersionFloorProject : null,
            BuildSpecPrepared = preparedSpec =>
            {
                ValidateAuthorizedPackageProjectSelection(request, preparedSpec);
                request.PackageBuildSpec = preparedSpec;
            },
            RemotePublishAttempted = () => ValidatePostBuildSourceState(request),
            CancellationToken = request.CancellationToken
        };
        packageRequest.DeferPublishing = deferPublishing;
        if (request.Progress is IPowerForgeReleaseProgressReporterV2 detailedProgress)
        {
            packageRequest.Progress = new ProjectBuildReleaseProgressAdapter(
                detailedProgress,
                forcePlanOnly
                    ? PowerForgeReleaseProgressPhase.Versioning
                    : PowerForgeReleaseProgressPhase.Packages);
        }

        request.CancellationToken.ThrowIfCancellationRequested();
        var result = _executePackages(packageRequest, packages, configPath);
        request.CancellationToken.ThrowIfCancellationRequested();
        return result;
    }

    internal static void ValidateAuthorizedPackageProjectSelection(
        PowerForgeReleaseRequest request, DotNetRepositoryReleaseSpec packageBuild)
    {
        if (!HasPostBuildSourceStateGuard(request) ||
            string.IsNullOrWhiteSpace(request.EffectiveConfigurationPath) ||
            !AuthorizedConfigurationFileName.IsMatch(Path.GetFileName(request.EffectiveConfigurationPath)))
        {
            return;
        }

        // The guarded launcher adds precisely the committed package projects it
        // checked for version and registry recovery to its explicit source inputs.
        var packageInputs = request.SourceInputPaths
            .Where(path => string.Equals(Path.GetExtension(path), ".csproj", StringComparison.OrdinalIgnoreCase))
            .Select(Path.GetFullPath).ToArray();
        if (packageInputs.Length == 0)
            return;

        var comparison = System.Runtime.InteropServices.RuntimeInformation.IsOSPlatform(
            System.Runtime.InteropServices.OSPlatform.Windows) ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var expected = new HashSet<string>(packageInputs, comparison);
        var selected = DotNetRepositoryReleaseService.ResolveSelectedProjectPaths(packageBuild)
            .Select(Path.GetFullPath).ToArray();
        if (expected.SetEquals(selected))
            return;

        var missing = expected.Except(selected, comparison);
        var additional = selected.Except(expected, comparison);
        throw new InvalidOperationException(
            "The package build's selected projects do not match the authorized package projects. " +
            $"Missing from the build: [{string.Join(", ", missing)}]. " +
            $"Additional selected projects: [{string.Join(", ", additional)}].");
    }

    private static string ResolveCoordinatedPackageVersion(
        PowerForgeModuleReleaseOptions options,
        ProjectBuildHostExecutionResult packages,
        string versionFloor)
    {
        var release = packages.Result.Release
            ?? throw new InvalidOperationException("The package lane did not return a release plan with resolved versions.");
        var primaryProject = options.VersionPrimaryProject!.Trim();
        if (!release.ResolvedVersionsByProject.TryGetValue(primaryProject, out var resolvedVersion) ||
            string.IsNullOrWhiteSpace(resolvedVersion))
        {
            throw new InvalidOperationException(
                $"The package lane did not resolve a version for Module.VersionPrimaryProject '{primaryProject}'.");
        }

        if (!PackageVersionUtility.TryNormalizeExact(resolvedVersion, out var normalizedVersion))
            throw new InvalidOperationException($"Resolved package version '{resolvedVersion}' is not a valid exact package version.");
        if (PackageVersionUtility.Compare(normalizedVersion, versionFloor) < 0)
        {
            throw new InvalidOperationException(
                $"Resolved package version '{normalizedVersion}' is lower than the coordinated module version floor '{versionFloor}'.");
        }

        return normalizedVersion;
    }

    private static string? NullIfEmpty(string value)
        => string.IsNullOrWhiteSpace(value) ? null : value;

    private (ProjectBuildHostExecutionResult Packages, string Version) ResolveCoordinatedReleaseVersion(
        PowerForgeReleaseSpec spec,
        string configPath,
        PowerForgeReleaseRequest request,
        string? configurationOverride,
        bool publishUnifiedGitHub,
        string initialVersionFloor)
    {
        var versionFloor = initialVersionFloor;
        const int maximumCoordinationAttempts = 24;
        for (var attempt = 0; attempt < maximumCoordinationAttempts; attempt++)
        {
            var packages = ExecutePackageRelease(
                spec.Packages!,
                configPath,
                request,
                configurationOverride,
                publishUnifiedGitHub,
                versionFloor,
                spec.Module!.VersionPrimaryProject,
                forcePlanOnly: true,
                suppressPublishing: true);
            if (!packages.Success)
                return (packages, versionFloor);

            var resolvedVersion = ResolveCoordinatedPackageVersion(spec.Module!, packages, versionFloor);
            if (!publishUnifiedGitHub)
                return (packages, resolvedVersion);

            var availableVersion = EnsureUnifiedGitHubVersionAvailable(
                spec,
                configPath,
                request,
                resolvedVersion);
            if (string.Equals(availableVersion, resolvedVersion, StringComparison.OrdinalIgnoreCase))
                return (packages, resolvedVersion);

            versionFloor = availableVersion;
        }

        throw new InvalidOperationException(
            $"Unable to coordinate a release version that is available to both package and GitHub destinations after {maximumCoordinationAttempts} attempts.");
    }

    private string EnsureUnifiedGitHubVersionAvailable(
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
}
