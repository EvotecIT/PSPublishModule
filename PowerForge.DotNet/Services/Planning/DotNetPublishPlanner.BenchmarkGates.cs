namespace PowerForge;

internal static partial class DotNetPublishPlanner
{
    private static DotNetPublishBenchmarkGatePlan[] BuildBenchmarkGatePlans(
        IEnumerable<DotNetPublishBenchmarkGate>? gates,
        string projectRoot)
    {
        var plans = new List<DotNetPublishBenchmarkGatePlan>();
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var gate in gates ?? Array.Empty<DotNetPublishBenchmarkGate>())
        {
            if (gate is null) continue;
            var id = (gate.Id ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(id))
                throw new ArgumentException("BenchmarkGates[].Id is required.");
            if (!ids.Add(id))
                throw new ArgumentException($"Duplicate benchmark gate ID detected: {id}");

            var sourcePath = DotNetPublishPaths.ResolvePath(projectRoot, gate.SourcePath ?? string.Empty);
            if (string.IsNullOrWhiteSpace(gate.SourcePath))
                throw new ArgumentException($"Benchmark gate '{id}' SourcePath is required.");

            var baselinePath = DotNetPublishPaths.ResolvePath(projectRoot, gate.BaselinePath ?? string.Empty);
            if (string.IsNullOrWhiteSpace(gate.BaselinePath))
                throw new ArgumentException($"Benchmark gate '{id}' BaselinePath is required.");

            if (gate.RelativeTolerance < 0)
                throw new ArgumentException($"Benchmark gate '{id}' RelativeTolerance must be >= 0.");
            if (gate.AbsoluteToleranceMs < 0)
                throw new ArgumentException($"Benchmark gate '{id}' AbsoluteToleranceMs must be >= 0.");

            var metrics = NormalizeBenchmarkMetrics(id, gate.Metrics);
            if (metrics.Length == 0)
                throw new ArgumentException($"Benchmark gate '{id}' requires at least one metric.");

            plans.Add(new DotNetPublishBenchmarkGatePlan
            {
                Id = id,
                Enabled = gate.Enabled,
                SourcePath = sourcePath,
                BaselinePath = baselinePath,
                BaselineMode = gate.BaselineMode,
                FailOnNew = gate.FailOnNew,
                RelativeTolerance = gate.RelativeTolerance,
                AbsoluteToleranceMs = gate.AbsoluteToleranceMs,
                OnRegression = gate.OnRegression,
                OnMissingMetric = gate.OnMissingMetric,
                Metrics = metrics
            });
        }

        return plans.ToArray();
    }

    private static DotNetPublishBenchmarkMetricPlan[] NormalizeBenchmarkMetrics(
        string gateId,
        IEnumerable<DotNetPublishBenchmarkMetric>? metrics)
    {
        var list = new List<DotNetPublishBenchmarkMetricPlan>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var metric in metrics ?? Array.Empty<DotNetPublishBenchmarkMetric>())
        {
            if (metric is null) continue;
            var name = (metric.Name ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(name))
                throw new ArgumentException($"Benchmark gate '{gateId}' has metric with empty Name.");
            if (!names.Add(name))
                throw new ArgumentException($"Benchmark gate '{gateId}' has duplicate metric name '{name}'.");

            var group = metric.Group < 0 ? 0 : metric.Group;
            if (metric.Source == DotNetPublishBenchmarkMetricSource.JsonPath)
            {
                if (string.IsNullOrWhiteSpace(metric.Path))
                    throw new ArgumentException($"Benchmark gate '{gateId}' metric '{name}' requires Path for JsonPath source.");
            }
            else if (metric.Source == DotNetPublishBenchmarkMetricSource.Regex)
            {
                if (string.IsNullOrWhiteSpace(metric.Pattern))
                    throw new ArgumentException($"Benchmark gate '{gateId}' metric '{name}' requires Pattern for Regex source.");
                if (group < 1)
                    throw new ArgumentException($"Benchmark gate '{gateId}' metric '{name}' Group must be >= 1 for Regex source.");
            }

            list.Add(new DotNetPublishBenchmarkMetricPlan
            {
                Name = name,
                Source = metric.Source,
                Path = string.IsNullOrWhiteSpace(metric.Path) ? null : metric.Path!.Trim(),
                Pattern = string.IsNullOrWhiteSpace(metric.Pattern) ? null : metric.Pattern!.Trim(),
                Group = group,
                Aggregation = metric.Aggregation,
                Required = metric.Required
            });
        }

        return list.ToArray();
    }
}
