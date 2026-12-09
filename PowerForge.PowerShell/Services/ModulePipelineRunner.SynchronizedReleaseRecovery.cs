using System.Collections.Generic;
using System.Linq;

namespace PowerForge;

public sealed partial class ModulePipelineRunner
{
    private string? GetReleaseCheckpointIdentityChange(
        ModulePipelinePlan plan, ReleaseConfiguration release, SynchronizedReleaseCheckpointStore.SynchronizedReleaseCheckpoint checkpoint)
    {
        if (GitObjectId.IsFull(checkpoint.SourceCommitSha) && GitObjectId.IsFull(plan.SourceCommitSha) &&
            !string.Equals(checkpoint.SourceCommitSha, plan.SourceCommitSha, StringComparison.OrdinalIgnoreCase))
            return "The source commit changed.";

        if (HasCoordinatedPackageSourceChanged(plan, checkpoint))
            return "A package lane source commit changed.";

        string? next = ResolveExplicitCoordinatedVersion(plan, release, checkpoint.PrimaryVersionProjectName);
        // Old checkpoints did not store the caller's version request.
        string? previous = checkpoint.RequestedVersion == string.Empty ? checkpoint.Version : checkpoint.RequestedVersion;
        return previous is not null && next is not null &&
               !string.Equals(previous, next, StringComparison.OrdinalIgnoreCase)
            ? $"The requested version changed from {previous} to {next}."
            : null;
    }

    private bool HasCoordinatedPackageSourceChanged(ModulePipelinePlan plan, SynchronizedReleaseCheckpointStore.SynchronizedReleaseCheckpoint checkpoint)
    {
        if (!checkpoint.CapturedSourceCommits || checkpoint.PackageSourceCommitShas is not { Count: > 0 })
            return false;

        bool SourceChanged(string key, ProjectBuildConfiguration configuration, string configDirectory)
        {
            if (!checkpoint.PackageSourceCommitShas.TryGetValue(key, out string? previous) || !GitObjectId.IsFull(previous))
                return false;
            string root = ProjectBuildConfigurationLoader.ResolveOptionalPath(configuration.RootPath, configDirectory) ?? configDirectory;
            string? current = ReleaseSourceCommit.Capture(root);
            return GitObjectId.IsFull(current) && !string.Equals(previous, current, StringComparison.OrdinalIgnoreCase);
        }

        foreach (var segment in plan.ProjectBuilds)
        {
            var reference = segment.Configuration;
            if (!IsSynchronizedReleaseLaneActive(plan.GateMode, reference.Enabled))
                continue;
            string path = ResolvePackageBuildPath(plan.ProjectRoot, reference.ConfigPath);
            string key = SynchronizedReleaseCheckpointStore.ResolveSynchronizedReleaseLaneKey(plan, ReleaseVersionSource.ProjectBuild, segment, reference.Name ?? path);
            if (SourceChanged(key, LoadProjectBuildConfiguration(path, reference), System.IO.Path.GetDirectoryName(path)!))
                return true;
        }

        foreach (var segment in plan.PackageBuilds)
        {
            var configuration = segment.Configuration;
            if (!IsSynchronizedReleaseLaneActive(plan.GateMode, configuration.Enabled))
                continue;
            string label = configuration.Name ?? System.IO.Path.Combine(plan.ProjectRoot, "module.packagebuild.inline.json");
            string key = SynchronizedReleaseCheckpointStore.ResolveSynchronizedReleaseLaneKey(plan, ReleaseVersionSource.PackageBuild, segment, label);
            if (SourceChanged(key, MapPackageBuildConfiguration(configuration, plan.ProjectRoot), plan.ProjectRoot))
                return true;
        }

        return false;
    }

    private string? ResolveExplicitCoordinatedVersion(
        ModulePipelinePlan plan, ReleaseConfiguration release, string? projectName)
    {
        if (string.IsNullOrWhiteSpace(projectName))
            return null;

        ProjectBuildConfiguration? configuration = null;
        if (release.VersionSource == ReleaseVersionSource.ProjectBuild)
        {
            var lane = plan.ProjectBuilds.FirstOrDefault(s => s.Configuration.UseAsReleaseVersionSource &&
                IsSynchronizedReleaseLaneActive(plan.GateMode, s.Configuration.Enabled));
            if (lane is not null)
                configuration = LoadProjectBuildConfiguration(
                    ResolvePackageBuildPath(plan.ProjectRoot, lane.Configuration.ConfigPath), lane.Configuration);
        }
        else if (release.VersionSource == ReleaseVersionSource.PackageBuild)
        {
            var lane = plan.PackageBuilds.FirstOrDefault(s => s.Configuration.UseAsReleaseVersionSource &&
                IsSynchronizedReleaseLaneActive(plan.GateMode, s.Configuration.Enabled));
            if (lane is not null)
                configuration = MapPackageBuildConfiguration(lane.Configuration, plan.ProjectRoot);
        }
        if (configuration is null)
            return null;

        // Only a pinned project version signals intent to start a different release.
        // A version pattern may advance after a partial publish.
        string? requested = DotNetRepositoryReleaseService.ResolveExpectedVersion(
            projectName!, configuration.ExpectedVersion,
            DotNetRepositoryReleaseService.BuildExpectedVersionMap(configuration.ExpectedVersionMap),
            configuration.ExpectedVersionMapUseWildcards, out _);
        return PackageVersionUtility.TryNormalizeExact(requested, out var normalized) ? normalized : null;
    }

    private void CaptureRequestedCoordinatedVersion(
        ModulePipelinePlan plan, ModulePipelineRunState state, SynchronizedReleaseCheckpointStore.SynchronizedReleaseCheckpoint checkpoint)
    {
        if (checkpoint.PrimaryVersionProjectName is not null)
            return;

        var release = plan.Release!.Configuration;
        var projects = state.ReleaseVersionCandidates
            .Where(candidate => candidate.ExplicitSource && candidate.Source == release.VersionSource)
            .SelectMany(candidate => candidate.Result.Result.Release?.Projects ?? new List<DotNetRepositoryProjectResult>())
            .ToArray();
        // The resolver matches the version map against the project name, not a package ID.
        string? selector = release.PrimaryProject?.Trim();
        var primary = projects.FirstOrDefault(project =>
            string.Equals(project.ProjectName, selector, StringComparison.OrdinalIgnoreCase))
            ?? projects.FirstOrDefault(project =>
                string.Equals(project.PackageId, selector, StringComparison.OrdinalIgnoreCase));
        if (primary is null || string.IsNullOrWhiteSpace(primary.ProjectName))
            return;

        checkpoint.PrimaryVersionProjectName = primary.ProjectName;
        checkpoint.RequestedVersion = ResolveExplicitCoordinatedVersion(plan, release, primary.ProjectName) ?? string.Empty;
    }

    private string DescribeReleaseProgress(ModulePipelinePlan plan, SynchronizedReleaseCheckpointStore.SynchronizedReleaseCheckpoint checkpoint)
    {
        var destinations = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        void Add(string name, string key)
        {
            if (!destinations.TryGetValue(name, out var keys))
                destinations[name] = keys = new List<string>();
            keys.Add(key);
        }

        foreach (var destination in ResolvePublishOrder(plan))
        {
            if (destination == ReleasePublishDestination.NuGet)
                destinations["NuGet"] = new List<string>();
            else if (destination == ReleasePublishDestination.PowerShellGallery)
                destinations["PowerShell Gallery"] = new List<string>();
            else if (destination == ReleasePublishDestination.GitHub)
                destinations["GitHub"] = new List<string>();
        }
        foreach (var publish in plan.Publishes)
            Add(publish.Configuration.Destination == PublishDestination.GitHub ? "GitHub" : "PowerShell Gallery",
                SynchronizedReleaseCheckpointStore.CreateModulePublishOperationFingerprint(plan, publish));
        foreach (var destination in new[] { PackageBuildPublishDestination.NuGet, PackageBuildPublishDestination.GitHub })
        {
            string label = destination == PackageBuildPublishDestination.NuGet ? "NuGet" : "GitHub";
            foreach (var segment in plan.ProjectBuilds.Where(s => ShouldExecuteProjectBuildPublish(plan, s, destination)))
                Add(label, CreateProjectBuildPublishOperationFingerprint(plan, segment, destination));
            foreach (var segment in plan.PackageBuilds.Where(s => ShouldExecutePackageBuildPublish(plan, s, destination)))
                Add(label, SynchronizedReleaseCheckpointStore.CreatePackageBuildPublishOperationFingerprint(plan, segment, destination));
        }
        if (plan.Changelog is not null)
            Add("changelog", SynchronizedReleaseCheckpointStore.ChangelogOperationKey);

        var done = new List<string>();
        var remaining = new List<string>();
        foreach (var entry in destinations.Where(e => e.Value.Count > 0))
        {
            int complete = entry.Value.Count(key => checkpoint.CompletedOperations.Contains(key, StringComparer.OrdinalIgnoreCase));
            if (complete == entry.Value.Count)
            {
                int count = entry.Key == "NuGet" ? entry.Value.Sum(key =>
                    checkpoint.NuGetPackageCounts.TryGetValue(key, out int packages) ? packages : 0) : 0;
                done.Add(count > 0 ? $"NuGet ({count} package{(count == 1 ? "" : "s")})" : entry.Key);
            }
            else
            {
                if (complete > 0)
                    done.Add($"{entry.Key} ({complete} of {entry.Value.Count})");
                remaining.Add(entry.Key);
            }
        }
        string completed = done.Count == 0 ? "No destinations completed" : $"{string.Join(", ", done)} already complete";
        return remaining.Count == 0 ? $"{completed}. Finalizing the release." :
            $"{completed} · continuing with {string.Join(" → ", remaining)}.";
    }
}
