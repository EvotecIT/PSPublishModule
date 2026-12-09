using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace PowerForge;

public sealed partial class ModulePipelineRunner
{
    private string[] ResolveSynchronizedReleaseOperationFingerprints(ModulePipelinePlan plan)
    {
        var fingerprints = new List<string>
        {
            SynchronizedReleaseCheckpointStore.CreateSynchronizedReleaseFingerprint(
                "Release",
                plan.Release?.Configuration?.StageRoot,
                plan.Release?.Configuration?.VersionSource.ToString(),
                plan.Release?.Configuration?.PrimaryProject,
                plan.Release?.Configuration?.VersionSource == ReleaseVersionSource.Manual
                    ? plan.Release.Configuration.Version
                    : null,
                plan.Release?.Configuration?.SynchronizeModuleVersion.ToString(),
                string.Join(",", plan.Release?.Configuration?.BuildOrder ?? Array.Empty<string>()),
                string.Join(",", plan.Release?.Configuration?.PublishOrder ?? Array.Empty<string>()))
        };

        if (plan.Changelog is { } changelog)
            fingerprints.Add(SynchronizedReleaseCheckpointStore.CreateSynchronizedReleaseFingerprint("Changelog", changelog.Path,
                changelog.UnreleasedHeading, changelog.SectionFormat, changelog.RequireEntries.ToString()));

        foreach (var artefact in plan.Artefacts ?? Array.Empty<ConfigurationArtefactSegment>())
        {
            if (artefact?.Configuration is null)
                continue;

            fingerprints.Add(SynchronizedReleaseCheckpointStore.CreateSynchronizedReleaseArtefactConfigurationFingerprint(artefact));
        }

        foreach (var publish in plan.Publishes ?? Array.Empty<ConfigurationPublishSegment>())
        {
            if (publish?.Configuration is null)
                continue;

            fingerprints.Add(SynchronizedReleaseCheckpointStore.CreateModulePublishOperationFingerprint(plan, publish));
        }

        foreach (var segment in plan.ProjectBuilds ?? Array.Empty<ConfigurationProjectBuildSegment>())
        {
            var reference = segment?.Configuration;
            if (reference is null || string.IsNullOrWhiteSpace(reference.ConfigPath))
                continue;

            var configPath = ResolvePackageBuildPath(plan.ProjectRoot, reference.ConfigPath);
            var configuration = LoadProjectBuildConfiguration(configPath, reference);
            var actions = ProjectBuildPreparationService.ResolveActions(configuration);
            var laneLabel = reference.Name ?? configPath;
            var checkpointKey = SynchronizedReleaseCheckpointStore.ResolveSynchronizedReleaseLaneKey(
                plan,
                ReleaseVersionSource.ProjectBuild,
                segment!,
                laneLabel);
            fingerprints.Add(SynchronizedReleaseCheckpointStore.CreateSynchronizedReleaseFingerprint(
                "ProjectBuildControl",
                checkpointKey,
                reference.Enabled.ToString(),
                reference.BuildBeforeModule.ToString(),
                reference.UseAsReleaseVersionSource.ToString(),
                reference.ProvideLocalNuGetFeed.ToString()));
            fingerprints.Add(SynchronizedReleaseCheckpointStore.CreatePackageLaneConfigurationFingerprint(
                "ProjectBuild",
                laneLabel,
                checkpointKey,
                configPath,
                configuration));
            if (actions.PublishNuGet)
            {
                fingerprints.Add(SynchronizedReleaseCheckpointStore.CreatePackagePublishOperationFingerprint(
                    "ProjectBuild",
                    laneLabel,
                    checkpointKey,
                    configPath,
                    ReleasePublishDestination.NuGet,
                    configuration));
            }
            if (actions.PublishGitHub)
            {
                fingerprints.Add(SynchronizedReleaseCheckpointStore.CreatePackagePublishOperationFingerprint(
                    "ProjectBuild",
                    laneLabel,
                    checkpointKey,
                    configPath,
                    ReleasePublishDestination.GitHub,
                    configuration));
            }
        }

        foreach (var segment in plan.PackageBuilds ?? Array.Empty<ConfigurationPackageBuildSegment>())
        {
            var packageBuild = segment?.Configuration;
            if (packageBuild is null)
                continue;

            var configuration = MapPackageBuildConfiguration(packageBuild, plan.ProjectRoot);
            var actions = ProjectBuildPreparationService.ResolveActions(configuration);
            var inlineConfigPath = Path.Combine(plan.ProjectRoot, "module.packagebuild.inline.json");
            var laneLabel = packageBuild.Name ?? inlineConfigPath;
            var checkpointKey = SynchronizedReleaseCheckpointStore.ResolveSynchronizedReleaseLaneKey(
                plan,
                ReleaseVersionSource.PackageBuild,
                segment!,
                laneLabel);
            fingerprints.Add(SynchronizedReleaseCheckpointStore.CreateSynchronizedReleaseFingerprint(
                "PackageBuildControl",
                checkpointKey,
                packageBuild.Enabled.ToString(),
                packageBuild.BuildBeforeModule.ToString(),
                packageBuild.UseAsReleaseVersionSource.ToString(),
                packageBuild.ProvideLocalNuGetFeed.ToString()));
            fingerprints.Add(SynchronizedReleaseCheckpointStore.CreatePackageLaneConfigurationFingerprint(
                "PackageBuild",
                laneLabel,
                checkpointKey,
                inlineConfigPath,
                configuration));
            if (actions.PublishNuGet)
            {
                fingerprints.Add(SynchronizedReleaseCheckpointStore.CreatePackagePublishOperationFingerprint(
                    "PackageBuild",
                    laneLabel,
                    checkpointKey,
                    inlineConfigPath,
                    ReleasePublishDestination.NuGet,
                    configuration));
            }
            if (actions.PublishGitHub)
            {
                fingerprints.Add(SynchronizedReleaseCheckpointStore.CreatePackagePublishOperationFingerprint(
                    "PackageBuild",
                    laneLabel,
                    checkpointKey,
                    inlineConfigPath,
                    ReleasePublishDestination.GitHub,
                    configuration));
            }
        }

        return fingerprints
            .OrderBy(static fingerprint => fingerprint, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private string[] ResolveSynchronizedReleasePublishOperationKeys(ModulePipelinePlan plan)
    {
        var operations = new List<string>();
        foreach (var publish in plan.Publishes ?? Array.Empty<ConfigurationPublishSegment>())
        {
            if (publish?.Configuration is null)
                continue;

            if (publish.Configuration.Destination is PublishDestination.PowerShellGallery or PublishDestination.GitHub)
            {
                operations.Add(SynchronizedReleaseCheckpointStore.CreateModulePublishOperationFingerprint(plan, publish));
            }
        }

        foreach (var segment in plan.ProjectBuilds ?? Array.Empty<ConfigurationProjectBuildSegment>())
        {
            if (segment?.Configuration is null)
                continue;

            if (ShouldExecuteProjectBuildPublish(plan, segment, PackageBuildPublishDestination.NuGet))
            {
                operations.Add(CreateProjectBuildPublishOperationFingerprint(
                    plan,
                    segment,
                    PackageBuildPublishDestination.NuGet));
            }
            if (ShouldExecuteProjectBuildPublish(plan, segment, PackageBuildPublishDestination.GitHub))
            {
                operations.Add(CreateProjectBuildPublishOperationFingerprint(
                    plan,
                    segment,
                    PackageBuildPublishDestination.GitHub));
            }
        }

        foreach (var segment in plan.PackageBuilds ?? Array.Empty<ConfigurationPackageBuildSegment>())
        {
            if (segment?.Configuration is null)
                continue;

            if (ShouldExecutePackageBuildPublish(plan, segment, PackageBuildPublishDestination.NuGet))
            {
                operations.Add(SynchronizedReleaseCheckpointStore.CreatePackageBuildPublishOperationFingerprint(
                    plan,
                    segment,
                    PackageBuildPublishDestination.NuGet));
            }
            if (ShouldExecutePackageBuildPublish(plan, segment, PackageBuildPublishDestination.GitHub))
            {
                operations.Add(SynchronizedReleaseCheckpointStore.CreatePackageBuildPublishOperationFingerprint(
                    plan,
                    segment,
                    PackageBuildPublishDestination.GitHub));
            }
        }

        return operations.ToArray();
    }

    private string CreateProjectBuildPublishOperationFingerprint(
        ModulePipelinePlan plan,
        ConfigurationProjectBuildSegment segment,
        PackageBuildPublishDestination destination)
    {
        var reference = segment.Configuration ?? throw new InvalidOperationException("ProjectBuild configuration is missing.");
        if (string.IsNullOrWhiteSpace(reference.ConfigPath))
            throw new InvalidOperationException("ProjectBuild ConfigPath is required.");

        var configPath = ResolvePackageBuildPath(plan.ProjectRoot, reference.ConfigPath);
        var configuration = LoadProjectBuildConfiguration(configPath, reference);
        var laneLabel = reference.Name ?? configPath;
        var checkpointKey = SynchronizedReleaseCheckpointStore.ResolveSynchronizedReleaseLaneKey(
            plan,
            ReleaseVersionSource.ProjectBuild,
            segment,
            laneLabel);
        return SynchronizedReleaseCheckpointStore.CreatePackagePublishOperationFingerprint(
            "ProjectBuild",
            laneLabel,
            checkpointKey,
            configPath,
            SynchronizedReleaseCheckpointStore.ToReleasePublishDestination(destination),
            configuration);
    }
}
