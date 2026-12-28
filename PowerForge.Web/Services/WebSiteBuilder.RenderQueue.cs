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
        // Pages that share an output folder stay in queue order, so the last one still wins.
        var pages = renderItems
            .GroupBy(item => ResolveOutputDirectory(outDir, item.OutputPath), StringComparer.OrdinalIgnoreCase)
            .Select(static group => group.ToArray())
            .ToArray();
        var total = renderItems.Count;
        var progress = new RenderProgress(total, reportProgress);

        RunOrdered(pages.Length, index =>
        {
            foreach (var item in pages[index])
            {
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
                    WriteContentItem(outDir, spec, rootPath, item, allItems, data, projectMap, menuSpecs);
                }

                progress.Complete(route, elapsed.Elapsed);
            }
        });
    }

    /// <summary>
    /// Runs independent work in parallel. When several entries fail, the exception of the first one in order is
    /// rethrown as is, so a failing build reports the same error on every run.
    /// </summary>
    private static void RunOrdered(int count, Action<int> action)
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
