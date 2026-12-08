namespace PowerForge;

internal sealed class DotNetPublishReleaseProgressAdapter : IDotNetPublishProgressReporterV2
{
    private readonly IPowerForgeReleaseProgressReporterV2 _release;
    private readonly IReadOnlyDictionary<string, PowerForgeReleaseProgressItem> _items;

    internal DotNetPublishReleaseProgressAdapter(
        IPowerForgeReleaseProgressReporterV2 release,
        DotNetPublishPlan plan)
    {
        _release = release;
        var steps = plan.Steps ?? Array.Empty<DotNetPublishStep>();
        var items = steps.Select((step, index) => new PowerForgeReleaseProgressItem
        {
            Phase = PowerForgeReleaseProgressPhase.Tools,
            Key = step.Key,
            Title = BuildTitle(step),
            Kind = step.Kind.ToString(),
            Position = index + 1,
            Total = steps.Length
        }).ToArray();
        _items = items.ToDictionary(item => item.Key, StringComparer.OrdinalIgnoreCase);
        _release.ItemsPlanned(PowerForgeReleaseProgressPhase.Tools, items);
    }

    public void StepStarting(DotNetPublishStep step)
        => Update(step, PowerForgeReleaseProgressItemState.Started);

    public void StepProgress(DotNetPublishStep step, string kind, string detail)
    {
        if (!_items.TryGetValue(step.Key, out var item)) return;
        _release.ItemUpdated(new PowerForgeReleaseProgressItem
        {
            Phase = item.Phase,
            Key = item.Key,
            Title = kind == "Signing" ? $"Sign outputs ({step.TargetName ?? "release evidence"})" : item.Title,
            Kind = kind,
            Position = item.Position,
            Total = item.Total
        }, PowerForgeReleaseProgressItemState.Started, detail);
    }

    public void StepCompleted(DotNetPublishStep step)
        => Update(step, PowerForgeReleaseProgressItemState.Completed);

    public void StepFailed(DotNetPublishStep step, Exception error)
        => Update(step, PowerForgeReleaseProgressItemState.Failed, error.Message);

    private void Update(
        DotNetPublishStep step,
        PowerForgeReleaseProgressItemState state,
        string? detail = null)
    {
        if (step is null || !_items.TryGetValue(step.Key, out var item))
            return;

        _release.ItemUpdated(item, state, detail);
    }

    private static string BuildTitle(DotNetPublishStep step)
    {
        var dimensions = new[]
        {
            step.TargetName,
            step.Framework,
            step.Runtime,
            step.Style?.ToString()
        }.Where(value => !string.IsNullOrWhiteSpace(value));
        var suffix = string.Join(", ", dimensions);
        return string.IsNullOrWhiteSpace(suffix)
            ? step.Title
            : $"{step.Title} ({suffix})";
    }
}
