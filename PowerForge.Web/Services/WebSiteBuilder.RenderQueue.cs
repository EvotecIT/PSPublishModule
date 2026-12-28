using System.Diagnostics;
using System.Runtime.ExceptionServices;

namespace PowerForge.Web;

/// <summary>Renders the page queue across the available processors.</summary>
public static partial class WebSiteBuilder
{
    private static void RenderContentItems(
        string outDir,
        SiteSpec spec,
        string rootPath,
        IReadOnlyList<ContentItem> renderItems,
        IReadOnlyList<ContentItem> allItems,
        IReadOnlyDictionary<string, object?> data,
        IReadOnlyDictionary<string, ProjectSpec> projectMap,
        MenuSpec[] menuSpecs,
        Action<string>? reportProgress)
    {
        var outputOwners = ResolveOutputOwners(outDir, spec, renderItems);
        var total = renderItems.Count;
        var progress = new RenderProgress(total, reportProgress);

        RunOrdered(total, index =>
        {
            var item = renderItems[index];
            var route = string.IsNullOrWhiteSpace(item.OutputPath) ? "/" : item.OutputPath;
            var elapsed = Stopwatch.StartNew();
            using (var heartbeat = reportProgress is null
                       ? null
                       : new Timer(
                           _ => reportProgress($"render working: route={route} elapsed={elapsed.Elapsed:mm\\:ss}"),
                           null,
                           TimeSpan.FromSeconds(5),
                           TimeSpan.FromSeconds(5)))
            {
                WriteContentItem(outDir, spec, rootPath, item, allItems, data, projectMap, menuSpecs, outputOwners);
            }

            progress.Complete(route, elapsed.Elapsed);
        });
    }

    /// <summary>
    /// Finds the page that writes each output file. Pages can share files: a section owns every file below it, so
    /// nested bundles have the same resources, and a resource can have the path of a rendered page. Only the last
    /// page in queue order writes a shared file, so the result does not depend on which page finishes first.
    /// </summary>
    private static Dictionary<string, ContentItem> ResolveOutputOwners(string outputRoot, SiteSpec spec, IReadOnlyList<ContentItem> renderItems)
    {
        StringComparison comparison;
        try
        {
            // The check lists the parent of the folder it gets, so this lists the output folder.
            comparison = WebVisualStoryStager.GetFileSystemPathComparison(Path.Combine(outputRoot, "_powerforge"));
        }
        catch (UnauthorizedAccessException)
        {
            // A build can write to a folder it may not list.
            comparison = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
                ? StringComparison.OrdinalIgnoreCase
                : StringComparison.Ordinal;
        }

        var owners = new Dictionary<string, ContentItem>(StringComparer.FromComparison(comparison));
        foreach (var item in renderItems.Where(static item => !item.Draft))
        {
            foreach (var format in ResolveOutputFormats(spec, item))
                owners[ResolvePageOutputFile(outputRoot, item, format)] = item;
            foreach (var (_, target) in EnumerateResourceCopies(outputRoot, item))
                owners[target] = item;
        }

        return owners;
    }

    private static string ResolvePageOutputFile(string outputRoot, ContentItem item, OutputFormatSpec format)
    {
        var fileName = ResolveOutputFileName(format);
        return Path.GetFullPath(IsNotFoundRoute(item) && string.Equals(fileName, "index.html", StringComparison.OrdinalIgnoreCase)
            ? Path.Combine(outputRoot, "404.html")
            : Path.Combine(ResolveOutputDirectory(outputRoot, item.OutputPath), fileName));
    }

    private static void CopyPageResources(string outputRoot, ContentItem item, IReadOnlyDictionary<string, ContentItem> owners)
    {
        foreach (var (source, target) in EnumerateResourceCopies(outputRoot, item))
        {
            if (ReferenceEquals(owners[target], item))
                CopyFileIfChanged(source, target);
        }
    }

    private static IEnumerable<(string Source, string Target)> EnumerateResourceCopies(string outputRoot, ContentItem item)
    {
        if (item.Resources is null || item.Resources.Length == 0)
            yield break;

        var targetDir = IsNotFoundRoute(item) ? outputRoot : ResolveOutputDirectory(outputRoot, item.OutputPath);
        foreach (var resource in item.Resources)
        {
            if (string.IsNullOrWhiteSpace(resource.SourcePath) || !File.Exists(resource.SourcePath))
                continue;

            var relative = string.IsNullOrWhiteSpace(resource.RelativePath)
                ? resource.Name
                : resource.RelativePath.Replace('/', Path.DirectorySeparatorChar);
            yield return (resource.SourcePath, Path.GetFullPath(Path.Combine(targetDir, relative)));
        }
    }

    private static bool IsNotFoundRoute(ContentItem item) =>
        string.Equals(NormalizePath(item.OutputPath), "404", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Runs independent work in parallel. When several entries fail, the exception of the first one in order is
    /// rethrown as is, so a failing build reports the same error on every run.
    /// </summary>
    internal static void RunOrdered(int count, Action<int> action)
    {
        var failures = new Exception?[count];
        var result = Parallel.For(
            0,
            count,
            new ParallelOptions { MaxDegreeOfParallelism = Environment.ProcessorCount },
            (index, state) =>
            {
                try
                {
                    action(index);
                }
                catch (Exception exception)
                {
                    failures[index] = exception;
                    // Break, unlike Stop, still runs every earlier entry.
                    state.Break();
                }
            });

        if (result.LowestBreakIteration is long failed)
            ExceptionDispatchInfo.Capture(failures[failed]!).Throw();
    }

    private sealed class RenderProgress(int total, Action<string>? report)
    {
        private readonly int _interval = total switch
        {
            >= 5000 => 250,
            >= 1000 => 50,
            >= 500 => 25,
            >= 100 => 10,
            _ => 2
        };
        private int _rendered;

        internal void Complete(string route, TimeSpan elapsed)
        {
            var rendered = Interlocked.Increment(ref _rendered);
            if (report is null)
                return;

            if (elapsed >= TimeSpan.FromSeconds(3))
                report($"render slow-item: route={route} took {elapsed.TotalSeconds:F1}s");
            if (rendered <= 3 || rendered == total || rendered % _interval == 0)
                report($"render progress: {rendered}/{total} ({(int)Math.Round((double)rendered * 100 / total)}%)");
        }
    }
}
