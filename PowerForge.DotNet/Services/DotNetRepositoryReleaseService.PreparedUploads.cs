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
        bool guardEachUpload = false, NuGetPublicationMetrics? metrics = null)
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

        var uploads = selected.SelectMany(ExpandToolUploads).ToArray();
        if (uploads.Length != packages.Length)
            throw new InvalidOperationException("Prepared upload paths must identify distinct packages.");
        // Bind the dependency graph to the bytes that will be sent. A prepared
        // module build may have no outer release snapshot. Keep the read handles
        // until all workers drain and recheck identity on every admission.
        using var reads = new PublicationIntegrityReads();
        metrics ??= new NuGetPublicationMetrics();
        var verifyInputs = CapturePreparedInputs(packages, includeSymbols, reads, metrics, cancellationToken);
        void Admit(string[] paths)
        {
            remotePublishAttempted?.Invoke();
            verifyInputs(paths);
        }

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
        return ScheduleUploads(plan, packages, workingDirectory, apiKey, source, skipDuplicate, publishFailFast,
            includeSymbols, limit, Admit, verifyInputs, progress, cancellationToken, push, detailedProgress,
            recordOutcome, guardEachUpload, metrics);
    }

    internal static Action<string[]> CapturePreparedInputs(string[] packages, bool includeSymbols,
        PublicationIntegrityReads reads, NuGetPublicationMetrics metrics, CancellationToken cancellationToken)
    {
        var expected = new Dictionary<string, string?>(StringComparer.Ordinal);
        void CheckInputs(IEnumerable<string> paths, bool capture)
        {
            var read = reads.BeginPass(cancellationToken);
            foreach (var path in paths)
            {
                Check(path, read(path));
                if (!includeSymbols) continue;
                var symbols = System.IO.Path.ChangeExtension(path, ".snupkg")!;
                Check(symbols, System.IO.File.Exists(symbols) ? read(symbols) : null);
            }

            void Check(string path, string? digest)
            {
                if (capture) expected.Add(path, digest);
                else if (expected[path] != digest)
                    throw new InvalidOperationException($"Prepared NuGet input changed before upload: '{path}'.");
            }
        }
        metrics.Measure(() => CheckInputs(packages, true), source: false);
        return paths => metrics.Measure(() => CheckInputs(paths, false), source: false);
    }
}
