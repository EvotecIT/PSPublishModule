using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace PowerForge;

public sealed partial class DotNetRepositoryReleaseService
{
    internal static int ResolvePublishParallelism(int? configured)
    {
        if (configured is < 1 or > 32) throw new ArgumentOutOfRangeException(nameof(configured));
        return configured ?? 4;
    }

    private static bool CanScheduleUploads(IReadOnlyList<DotNetRepositoryProjectResult> projects, bool local)
        => !local && projects.Count > 0 &&
           projects.All(p => p.Packages.Count == 1 || p.ToolPackageRuntimeIdentifiers.Count > 0) &&
           (projects.Count > 1 || projects.Any(p => p.ToolPackageRuntimeIdentifiers.Count > 0));

    private static IEnumerable<DotNetRepositoryProjectResult> ExpandToolUploads(DotNetRepositoryProjectResult project)
    {
        if (project.ToolPackageRuntimeIdentifiers.Count == 0)
        {
            yield return project;
            yield break;
        }

        // Give every runtime its own graph node so ordinary libraries remain parallelizable.
        var ids = GetToolRuntimePackageIds(project).Concat(new[] { GetEffectivePackageId(project) }).ToArray();
        if (project.Packages.Count != ids.Length)
            throw new InvalidOperationException($"Incomplete tool package set for '{project.PackageId}'.");
        foreach (var id in ids)
        {
            string fileName = $"{id}.{project.NewVersion}.nupkg";
            string? path = project.Packages.FirstOrDefault(p =>
                string.Equals(System.IO.Path.GetFileName(p), fileName, StringComparison.OrdinalIgnoreCase));
            if (path is null)
                throw new InvalidOperationException($"Missing prepared tool package '{fileName}'.");
            yield return new DotNetRepositoryProjectResult
            {
                ProjectName = project.ProjectName, PackageId = id, NewVersion = project.NewVersion,
                Packages = new List<string> { path }
            };
        }
    }

    internal NuGetPackagePublishResult PublishPrepared(
        IReadOnlyList<DotNetRepositoryProjectResult> projects, string workingDirectory,
        string apiKey, string source, bool skipDuplicate, bool publishFailFast,
        bool includeSymbols, int limit, Action? remotePublishAttempted,
        IProjectBuildProgressReporter? progress, CancellationToken cancellationToken = default,
        Func<DotNetNuGetPushRequest, PackagePushResult>? push = null,
        IProjectBuildProgressReporterV2? detailedProgress = null,
        Action<NuGetPackagePublishResult>? recordOutcome = null,
        bool guardEachUpload = false)
    {
        if (limit is < 1 or > 32) throw new ArgumentOutOfRangeException(nameof(limit));
        cancellationToken.ThrowIfCancellationRequested();
        var local = IsLocalPublishSource(source);
        // Serializing a mutable named feed must not disable the dependency graph.
        // Eligibility depends on the artifacts, independently of the upload limit.
        if (!Uri.TryCreate(source, UriKind.Absolute, out var endpoint) ||
            (endpoint.Scheme != Uri.UriSchemeHttps && endpoint.Scheme != Uri.UriSchemeHttp))
            limit = 1;
        var separate = includeSymbols && local;
        var packages = GetPackagesForPublish(projects, separate);
        var selected = projects.Where(p => p.Packages.Count > 0).ToArray();
        // Keep local feeds and non-tool multi-artifact projects on their ordered path.
        if (!CanScheduleUploads(selected, local))
        {
            // Keep symbol companions separate on local feeds. Normalize runtime order
            // even when a caller supplied the tool parent first.
            var prerequisites = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
            var ordered = new List<string>();
            foreach (var project in selected)
            {
                if (project.ToolPackageRuntimeIdentifiers.Count == 0)
                    ordered.AddRange(project.Packages);
                else
                {
                    var paths = ExpandToolUploads(project).Select(upload => upload.Packages.Single()).ToArray();
                    prerequisites.Add(paths.Last(), paths.Take(paths.Length - 1).ToArray());
                    ordered.AddRange(paths);
                }
                if (separate) ordered.AddRange(project.SymbolPackages);
            }
            var orderedResult = new NuGetPackagePublishResult();
            try
            {
                return new NuGetPackagePublishService(_logger, push, workingDirectory).ExecutePackages(
                    prerequisites.Count == 0 ? packages : ordered, apiKey, source, skipDuplicate, publishFailFast, !includeSymbols || separate,
                    remotePublishAttempted, progress, cancellationToken, prerequisites, orderedResult);
            }
            finally { recordOutcome?.Invoke(orderedResult); }
        }

        var watch = Stopwatch.StartNew();
        var uploads = selected.SelectMany(ExpandToolUploads).ToArray();
        if (uploads.Length != packages.Length)
            throw new InvalidOperationException("Prepared upload paths must identify distinct packages.");
        var plan = CreatePublishPlan(uploads, false, null, DotNetRepositoryPackStrategy.MSBuild, includeSymbols, null,
            cancellationToken: cancellationToken);
        // Tool runtime requirements need not appear as nuspec dependencies. Validate the
        // combined graph before the first remote operation, even if some libraries are ready.
        if (selected.Any(p => p.ToolPackageRuntimeIdentifiers.Count > 0))
        {
            foreach (var tool in selected.Where(p => p.ToolPackageRuntimeIdentifiers.Count > 0))
                plan.DependenciesByPackageId[GetEffectivePackageId(tool)].UnionWith(GetToolRuntimePackageIds(tool));
            var byId = uploads.ToDictionary(GetEffectivePackageId, StringComparer.OrdinalIgnoreCase);
            plan = new PublishPlan(OrderProjects(byId, plan.DependenciesByPackageId), plan.DependenciesByPackageId);
        }
        var remaining = plan.OrderedProjects.ToList();
        var done = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        var result = new NuGetPackagePublishResult();
        var phase = ProjectBuildProgressPhase.NuGetPublish;
        detailedProgress ??= progress as IProjectBuildProgressReporterV2;
        var items = CreateArtifactProgressItems(packages, phase, detailedProgress);
        progress?.PhaseStarted(phase, packages.Length, $"Publishing packages (up to {limit} concurrent uploads)");
        while (remaining.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var wave = remaining.Where(p => plan.DependenciesByPackageId[GetEffectivePackageId(p)].All(done.ContainsKey))
                .Take(limit).ToArray();
            if (wave.Length == 0) throw new InvalidOperationException("No independent NuGet packages remain.");
            var logs = new BufferedLogger[wave.Length];
            var outcomes = new NuGetPackagePublishResult[wave.Length];
            var ready = new List<int>();
            for (var i = 0; i < wave.Length; i++)
            {
                var id = GetEffectivePackageId(wave[i]);
                logs[i] = new BufferedLogger { IsVerbose = _logger.IsVerbose };
                var failed = plan.DependenciesByPackageId[id].Where(dep => !done[dep]).ToArray();
                if (failed.Length != 0)
                {
                    outcomes[i] = new NuGetPackagePublishResult { Success = false,
                        ErrorMessage = $"Publish blocked for {id}: required selected package(s) {string.Join(", ", failed)} did not publish successfully." };
                    outcomes[i].FailedItems.Add(wave[i].Packages[0]);
                    continue;
                }
                progress?.PhaseUpdated(phase, done.Count, packages.Length, id);
                UpdateArtifactProgress(detailedProgress, items[wave[i].Packages[0]], ProjectBuildProgressItemState.Started, "publishing");
                ready.Add(i);
            }

            using var guard = remotePublishAttempted == null ? null : new NuGetUploadGuard(remotePublishAttempted);
            void Upload(int i)
            {
                var handler = push;
                if (guard != null)
                    handler = request =>
                    {
                        if (push == null)
                            return PushPackage(request, cancellationToken, logs[i], guard.ValidateAsync, guardEachUpload);
                        if (guardEachUpload) guard.ValidateAsync().GetAwaiter().GetResult();
                        cancellationToken.ThrowIfCancellationRequested();
                        return push(request);
                    };
                outcomes[i] = new NuGetPackagePublishService(logs[i], handler, workingDirectory).ExecutePackages(
                    wave[i].Packages, apiKey, source, skipDuplicate, publishFailFast, !includeSymbols,
                    cancellationToken: cancellationToken);
            }

            try
            {
                if (guard != null)
                {
                    if (!guardEachUpload && ready.Count > 0) guard.Validate();
                    var admitted = new List<Task>(ready.Count);
                    try
                    {
                        foreach (var i in ready)
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            admitted.Add(Task.Run(() => Upload(i), cancellationToken));
                        }
                    }
                    finally
                    {
                        guard.Wait(Task.WhenAll(admitted));
                    }
                }
                else
                {
                    Parallel.ForEach(ready, new ParallelOptions { MaxDegreeOfParallelism = limit, CancellationToken = cancellationToken }, Upload);
                }
            }
            finally
            {
                // Preserve completed pushes even when another worker throws or a later guard cancels.
                if (recordOutcome != null)
                    for (var i = 0; i < wave.Length; i++)
                        if (outcomes[i] is { } completed)
                            recordOutcome(completed);
                foreach (var log in logs) ReplayBufferedLogs(log);
                for (var i = 0; i < wave.Length; i++)
                {
                    if (outcomes[i] is not { } outcome) continue;
                    UpdateArtifactProgress(detailedProgress, items[wave[i].Packages[0]],
                        outcome.Success ? ProjectBuildProgressItemState.Completed : ProjectBuildProgressItemState.Failed,
                        outcome.ErrorMessage ?? (outcome.SkippedDuplicateItems.Count > 0 ? "already existed" : "published"));
                }
            }
            for (var i = 0; i < wave.Length; i++)
            {
                var outcome = outcomes[i];
                remaining.Remove(wave[i]);
                done.Add(GetEffectivePackageId(wave[i]), outcome.Success);
                result.Success &= outcome.Success;
                result.ErrorMessage ??= outcome.ErrorMessage;
                result.PublishedItems.AddRange(outcome.PublishedItems);
                result.SkippedDuplicateItems.AddRange(outcome.SkippedDuplicateItems);
                result.FailedItems.AddRange(outcome.FailedItems);
                foreach (var pair in outcome.PackagePushResults) result.PackagePushResults.Add(pair.Key, pair.Value);
            }
            if (!result.Success && publishFailFast) break;
        }
        var summary = $"{done.Count}/{packages.Length} packages processed in {OperationDisplay.FormatDuration(watch.Elapsed)} (limit {limit}).";
        _logger.Info(summary);
        if (result.Success) progress?.PhaseCompleted(phase, summary);
        else progress?.PhaseFailed(phase, result.ErrorMessage ?? summary);
        return result;
    }
}
