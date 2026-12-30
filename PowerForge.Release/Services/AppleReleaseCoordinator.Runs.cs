using static PowerForge.PowerForgeReleaseService;

namespace PowerForge;

internal sealed class AppleShipRunStatus
{
    public string PlanSha256 { get; set; } = string.Empty;
    public string? Phase { get; set; }
    public string? LastCheckpoint { get; set; }
    public DateTimeOffset CheckedAt { get; set; }
    public string? Version { get; set; }
    public string? Build { get; set; }
    public string[] TestFlight { get; set; } = Array.Empty<string>();
    public string[] AppStore { get; set; } = Array.Empty<string>();
    public bool Replacement { get; set; }
    public bool Completed { get; set; }
    public string? HistoryPath { get; set; }
}

internal sealed partial class AppleReleaseCoordinator
{
    internal static AppleShipRunStatus[] ReadShipRuns(string configPath, string sourceCommit)
    {
        var path = Path.GetFullPath(configPath);
        var plan = PrepareLocalAppleEvidencePlan(LoadConfiguration(path), path, sourceCommit);
        if (!GitObjectId.IsFull(sourceCommit) || !string.Equals(sourceCommit,
            new GitWorkingTreeService(GitClient.CreateTrustedSystemClient()).GetHeadSha(plan.ProjectRoot),
            StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Run history requires the current full Git source commit.");
        return ReadShipRuns(plan);
    }

    internal static AppleShipRunStatus[] ReadShipRuns(PowerForgeAppleReleasePlan plan)
    {
        using var lease = AppleReleaseReceiptJournalLease.InspectExisting(plan);
        var result = new List<AppleShipRunStatus>();
        foreach (var group in new AppleReleaseReceiptStore().ReadAll(plan)
                     .Where(r => r.Action == PowerForgeAppleReleaseAction.Ship &&
                                 !string.IsNullOrEmpty(r.PlanSha256) &&
                                 string.Equals(r.SourceCommit, plan.SourceCommit, StringComparison.OrdinalIgnoreCase))
                     .GroupBy(r => r.PlanSha256!, StringComparer.OrdinalIgnoreCase))
        {
            var latest = group.First();
            var intent = group.FirstOrDefault(r => r.ShipRun != null && r.ShipPhase == PowerForgeAppleShipPhase.Release);
            if (intent?.ShipRun is not { } run) continue;
            result.Add(new AppleShipRunStatus
            {
                PlanSha256 = group.Key, Phase = latest.OperationPhase, CheckedAt = latest.CheckedAt,
                LastCheckpoint = group.FirstOrDefault(r => r.OperationPhase is not ("Started" or "Completed"))?.OperationPhase,
                Version = intent.Versioning?.MarketingVersion, Build = intent.Versioning?.BuildNumber,
                AppStore = run.AppStore, TestFlight = run.TestFlight, Replacement = run.Replacement != null,
                Completed = latest.OperationPhase == "Completed" && latest.Success,
                HistoryPath = latest.HistoryPath
            });
        }
        return result.ToArray();
    }
}
