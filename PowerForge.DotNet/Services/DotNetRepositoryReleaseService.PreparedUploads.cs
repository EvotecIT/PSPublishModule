using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace PowerForge;

public sealed partial class DotNetRepositoryReleaseService
{
    internal NuGetPackagePublishResult PublishPrepared(
        IReadOnlyList<DotNetRepositoryProjectResult> projects, string workingDirectory,
        string apiKey, string source, bool skipDuplicate, bool publishFailFast,
        bool includeSymbols, int limit, Action? remotePublishAttempted,
        IProjectBuildProgressReporter? progress, CancellationToken cancellationToken = default,
        Func<DotNetNuGetPushRequest, PackagePushResult>? push = null)
    {
        if (limit is < 1 or > 32) throw new ArgumentOutOfRangeException(nameof(limit));
        cancellationToken.ThrowIfCancellationRequested();
        var local = IsLocalPublishSource(source);
        var separate = includeSymbols && local;
        var packages = GetPackagesForPublish(projects, separate);
        var selected = projects.Where(p => p.Packages.Count > 0).ToArray();
        // Keep local feeds, symbol companions and multi-artifact tools on their original ordered path.
        if (limit == 1 || local || packages.Length < 2 || selected.Length != packages.Length ||
            selected.Any(p => p.Packages.Count != 1 || p.ToolPackageRuntimeIdentifiers.Count != 0))
            return new NuGetPackagePublishService(_logger, push, workingDirectory).ExecutePackages(
                packages, apiKey, source, skipDuplicate, publishFailFast, !includeSymbols || separate,
                remotePublishAttempted, progress, cancellationToken);

        var watch = Stopwatch.StartNew();
        var plan = CreatePublishPlan(selected, false, null, DotNetRepositoryPackStrategy.MSBuild, includeSymbols, null,
            cancellationToken: cancellationToken);
        var remaining = plan.OrderedProjects.ToList();
        var done = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        var result = new NuGetPackagePublishResult();
        var phase = ProjectBuildProgressPhase.NuGetPublish;
        progress?.PhaseStarted(phase, packages.Length, "Publishing prepared packages");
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
                if (plan.DependenciesByPackageId[id].Any(dep => !done[dep]))
                {
                    outcomes[i] = new NuGetPackagePublishResult { Success = false, ErrorMessage = $"A dependency of {id} failed to publish." };
                    outcomes[i].FailedItems.Add(wave[i].Packages[0]);
                    continue;
                }
                progress?.PhaseUpdated(phase, done.Count, packages.Length, id);
                ready.Add(i);
            }

            // Persist the remote-attempt guard on the calling thread before dispatch. Drain the
            // entire admitted wave before reporting failure or starting a dependent upload.
            if (ready.Count > 0) remotePublishAttempted?.Invoke();
            try
            {
                Parallel.ForEach(ready, new ParallelOptions { MaxDegreeOfParallelism = limit, CancellationToken = cancellationToken }, i =>
                {
                    outcomes[i] = new NuGetPackagePublishService(logs[i], push, workingDirectory).ExecutePackages(
                        wave[i].Packages, apiKey, source, skipDuplicate, publishFailFast, !includeSymbols,
                        cancellationToken: cancellationToken);
                });
            }
            finally
            {
                foreach (var log in logs) ReplayBufferedLogs(log);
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
