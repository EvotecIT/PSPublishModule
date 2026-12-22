using System.Diagnostics;
using System.Runtime.ExceptionServices;

namespace PowerForge;

public sealed partial class DotNetRepositoryReleaseService
{
    // Only closed sets of prepared transports can share a release-wide validation.
    // Later admissions and every retry have to return to the owner independently.
    private sealed class LaunchGroup(string[] paths, NuGetUploadGuard owner)
    {
        private readonly TaskCompletionSource<bool> _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _waiting = paths.Length;

        internal Task<bool> Arrive()
        {
            if (Interlocked.Decrement(ref _waiting) == 0)
                owner.Post(() =>
                {
                    if (_ready.Task.IsCompleted) return;
                    try { owner.Validate(paths); _ready.TrySetResult(true); }
                    catch (Exception error) { _ready.TrySetException(error); }
                });
            return _ready.Task;
        }

        internal void Abort() => _ready.TrySetResult(false);
    }

    internal sealed class AdmissionStoppedException(Exception? cause = null) : Exception("NuGet admission stopped.", cause) { }

    private sealed class UploadNode
    {
        internal readonly DotNetRepositoryProjectResult Project;
        internal readonly NuGetUploadTiming Timing;
        internal readonly BufferedLogger Log;
        internal readonly SortedSet<string> Dependencies;
        internal string Path => Project.Packages[0];
        internal string Id => Timing.PackageId;
        internal bool Eligible;

        internal UploadNode(DotNetRepositoryProjectResult project, PublishPlan plan, NuGetPublicationMetrics metrics, bool verbose)
        {
            Project = project;
            var id = GetEffectivePackageId(project);
            Dependencies = plan.DependenciesByPackageId[id];
            Timing = new NuGetUploadTiming(metrics, id, new System.IO.FileInfo(Path).Length);
            metrics.Packages.Add(Timing);
            Log = new BufferedLogger { IsVerbose = verbose };
        }
    }

    private NuGetPackagePublishResult ScheduleUploads(
        PublishPlan plan, string[] packages, string workingDirectory, string apiKey, string source,
        bool skipDuplicate, bool publishFailFast, bool includeSymbols, int limit, Action<string[]> validate, Action<string[]> verifyInputs,
        IProjectBuildProgressReporter? progress, CancellationToken token,
        Func<DotNetNuGetPushRequest, PackagePushResult>? push, IProjectBuildProgressReporterV2? detailed,
        Action<NuGetPackagePublishResult>? recordOutcome, bool guardEachUpload, NuGetPublicationMetrics metrics)
    {
        var clock = Stopwatch.StartNew();
        metrics.Limit = limit;
        var pending = plan.OrderedProjects.Select(p => new UploadNode(p, plan, metrics, _logger.IsVerbose)).ToList();
        if (limit > 1) pending = pending.OrderByDescending(n => n.Timing.Bytes).ToList();
        var done = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        var result = new NuGetPackagePublishResult();
        var phase = ProjectBuildProgressPhase.NuGetPublish;
        detailed ??= progress as IProjectBuildProgressReporterV2;
        var items = CreateArtifactProgressItems(packages, phase, detailed);
        progress?.PhaseStarted(phase, packages.Length, $"Publishing packages (up to {limit} concurrent uploads)");
        int running = 0;
        bool draining = false;
        var available = Enumerable.Repeat(TimeSpan.Zero, limit).ToList();
        var finished = new Dictionary<string, TimeSpan>(StringComparer.OrdinalIgnoreCase);
        var errors = new List<Exception>();
        Exception? refusal = null;
        using var owner = new NuGetUploadGuard(paths =>
        {
            if (draining || errors.Count > 0 || (publishFailFast && !result.Success))
                throw new AdmissionStoppedException();
            var start = clock.Elapsed;
            try
            {
                token.ThrowIfCancellationRequested();
                validate(paths);
                token.ThrowIfCancellationRequested();
            }
            catch (Exception error) { refusal = error; throw; }
            finally { metrics.Validation += clock.Elapsed - start; }
        });

        void Complete(UploadNode node, NuGetPackagePublishResult outcome)
        {
            done.Add(node.Id, outcome.Success);
            if (!finished.ContainsKey(node.Id)) finished.Add(node.Id, clock.Elapsed);
            node.Timing.Outcome = !outcome.Success ? "Failed" : outcome.SkippedDuplicateItems.Count > 0 ? "Duplicate" : "Published";
            result.Success &= outcome.Success;
            result.ErrorMessage ??= outcome.ErrorMessage;
            result.PublishedItems.AddRange(outcome.PublishedItems);
            result.SkippedDuplicateItems.AddRange(outcome.SkippedDuplicateItems);
            result.FailedItems.AddRange(outcome.FailedItems);
            foreach (var pair in outcome.PackagePushResults) result.PackagePushResults.Add(pair.Key, pair.Value);
            recordOutcome?.Invoke(outcome);
            if (done.Count % 10 == 0 || done.Count == packages.Length)
                _logger.Info($"NuGet uploads: {done.Count}/{packages.Length} finished, {running} active, limit {limit}.");
            UpdateArtifactProgress(detailed, items[node.Path],
                outcome.Success ? ProjectBuildProgressItemState.Completed : ProjectBuildProgressItemState.Failed,
                outcome.ErrorMessage ?? (outcome.SkippedDuplicateItems.Count > 0 ? "already existed" : "published"));
        }

        void Start(UploadNode node, LaunchGroup? group)
        {
            progress?.PhaseUpdated(phase, done.Count, packages.Length, node.Id);
            UpdateArtifactProgress(detailed, items[node.Path], ProjectBuildProgressItemState.Started, "publishing");
            var availableSince = available.Min();
            available.Remove(availableSince);
            var dispatched = clock.Elapsed;
            node.Timing.QueueWait = dispatched - node.Timing.DependencyWait;
            metrics.IdleReadySlots += dispatched - (availableSince > node.Timing.DependencyWait ? availableSince : node.Timing.DependencyWait);
            _ = Task.Run(() =>
            {
                NuGetPackagePublishResult? outcome = null;
                Exception? failure = null;
                try
                {
                    outcome = UploadOne(node, group, owner, verifyInputs, workingDirectory, apiKey, source, skipDuplicate,
                        publishFailFast, includeSymbols, token, push);
                }
                catch (Exception error) { failure = error; }
                finally
                {
                    var ended = clock.Elapsed;
                    group?.Abort();
                    owner.Post(() =>
                    {
                        running--;
                        available.Add(ended);
                        finished.Add(node.Id, ended);
                        if (failure != null)
                        {
                            node.Timing.Outcome = "Interrupted";
                            if (failure is not AdmissionStoppedException) errors.Add(failure);
                        }
                        try { if (outcome != null) Complete(node, outcome); }
                        finally { ReplayBufferedLogs(node.Log); }
                    });
                }
            });
            running++;
            if (done.Count == 0 && (running == limit || running == 1))
                _logger.Info($"NuGet uploads: {done.Count}/{packages.Length} finished, {running} active, limit {limit}.");
        }
        bool Stopped() => refusal != null || errors.Count > 0 || token.IsCancellationRequested || (publishFailFast && !result.Success);
        void Fill()
        {
            var ready = new List<UploadNode>();
            foreach (var node in pending)
            {
                if (!node.Eligible && node.Dependencies.All(done.ContainsKey))
                {
                    node.Eligible = true;
                    node.Timing.DependencyWait = node.Dependencies.Count == 0 ? TimeSpan.Zero : node.Dependencies.Max(id => finished[id]);
                }
                if (node.Eligible && ready.Count < limit - running) ready.Add(node);
            }
            if (ready.Count == 0 && running == 0)
                throw new InvalidOperationException("No independent NuGet packages remain.");

            foreach (var node in ready.ToArray())
            {
                pending.Remove(node);
                var failed = node.Dependencies.Where(dep => !done[dep]).ToArray();
                if (failed.Length == 0) continue;
                ready.Remove(node);
                var blocked = new NuGetPackagePublishResult { Success = false,
                    ErrorMessage = $"Publish blocked for {node.Id}: required selected package(s) {string.Join(", ", failed)} did not publish successfully." };
                blocked.FailedItems.Add(node.Path);
                Complete(node, blocked);
                node.Timing.Outcome = "Blocked";
            }
            if (Stopped()) return;
            var group = !guardEachUpload && ready.Count > 1 ? new LaunchGroup(ready.Select(n => n.Path).ToArray(), owner) : null;
            try
            {
                foreach (var node in ready)
                {
                    token.ThrowIfCancellationRequested();
                    Start(node, group);
                }
            }
            catch { group?.Abort(); throw; }
        }

        try
        {
            while (pending.Count != 0 || running != 0)
            {
                while (owner.TryDispatch()) { }
                if (Stopped()) break;
                if (running < limit && pending.Count != 0)
                {
                    var before = pending.Count;
                    Fill();
                    if (pending.Count < before) continue;
                }
                if (running > 0) owner.Dispatch();
            }
        }
        finally
        {
            // Callback failures and cancellation must never strand a worker waiting
            // for the owner, or lose completed side effects from other workers.
            draining = true;
            while (running > 0)
            {
                try { owner.Dispatch(); }
                catch (Exception error) { errors.Add(error); }
            }
            metrics.Elapsed = clock.Elapsed;
        }
        if (refusal != null) ExceptionDispatchInfo.Capture(refusal).Throw();
        token.ThrowIfCancellationRequested();
        if (errors.Count != 0) throw new AggregateException(errors);
        var summary = $"{done.Count}/{packages.Length} packages processed in {OperationDisplay.FormatDuration(metrics.Elapsed)} " +
            $"(limit {limit}, peak {metrics.PeakUploads}, retries {metrics.Packages.Sum(p => p.Retries)}, " +
            $"validation {metrics.Validation.TotalSeconds:F2}s, source {metrics.SourceValidation.TotalSeconds:F2}s, " +
            $"artifacts {metrics.ArtifactValidation.TotalSeconds:F2}s, idle ready slots {metrics.IdleReadySlots.TotalSeconds:F2}s).";
        _logger.Info(summary);
        if (result.Success) progress?.PhaseCompleted(phase, summary);
        else progress?.PhaseFailed(phase, result.ErrorMessage ?? summary);
        return result;
    }

    private static NuGetPackagePublishResult UploadOne(UploadNode node, LaunchGroup? group,
        NuGetUploadGuard owner, Action<string[]> verifyInputs, string directory, string apiKey, string source, bool skipDuplicate,
        bool failFast, bool includeSymbols, CancellationToken token, Func<DotNetNuGetPushRequest, PackagePushResult>? push)
    {
        bool first = true;
        async Task Admit(bool retry)
        {
            var clock = Stopwatch.StartNew();
            try
            {
                var followUp = !first || retry;
                var joint = !followUp && group != null;
                first = false;
                if (!joint) await owner.ValidateAsync(new[] { node.Path }, followUp).ConfigureAwait(false);
                else if (!await group!.Arrive().ConfigureAwait(false))
                    throw new InvalidOperationException("A package failed to prepare for upload.");
                token.ThrowIfCancellationRequested();
                // A worker can resume later than its peers. Recheck its own paths
                // here even if the group passed the release-wide admission.
                verifyInputs(new[] { node.Path });
            }
            finally { node.Timing.AdmissionWait += clock.Elapsed; }
        }

        PackagePushResult Send(DotNetNuGetPushRequest request)
        {
            if (push == null)
                return PushPackage(request, token, node.Log, () => Admit(true),
                    beforeFirstPush: () => Admit(false), timing: node.Timing);
            Admit(false).GetAwaiter().GetResult();
            token.ThrowIfCancellationRequested();
            return node.Timing.Transport(() => Task.FromResult(push(request))).GetAwaiter().GetResult();
        }
        return new NuGetPackagePublishService(node.Log, Send, directory).ExecutePackages(
            node.Project.Packages, apiKey, source, skipDuplicate, failFast, !includeSymbols, cancellationToken: token);
    }
}
