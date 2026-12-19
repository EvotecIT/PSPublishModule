namespace PowerForge;

/// <summary>Track completion independently of plan position. The caller serializes updates.</summary>
internal sealed class GitHubAssetCompletion
{
    private readonly Dictionary<int, double> fractions = new();
    private readonly HashSet<int> finished = new();
    private double sum;
    internal bool Complete { get; private set; }

    // Called once the publisher has joined all workers, including after cancellation or failure.
    internal bool FinishBatch()
    {
        if (Complete || fractions.Count == 0) return false;
        Complete = true;
        return true;
    }

    internal int Update(GitHubReleaseAssetProgress progress)
    {
        if (progress.TotalAssets < 1) return -1;
        if (!Complete && !finished.Contains(progress.Position))
        {
            bool terminal = progress.State is GitHubReleaseAssetProgressState.Uploaded
                or GitHubReleaseAssetProgressState.Skipped or GitHubReleaseAssetProgressState.Failed;
            if (terminal) finished.Add(progress.Position);
            fractions.TryGetValue(progress.Position, out double previous);
            double current = terminal ? 1d : progress.TotalBytes > 0
                ? Math.Min(1d, Math.Max(0d, (double)progress.BytesTransferred / progress.TotalBytes)) : 0d;
            sum += current - previous;
            fractions[progress.Position] = current;
            Complete = finished.Count == progress.TotalAssets;
        }
        return finished.Count == progress.TotalAssets ? 100 : (int)Math.Min(99, sum * 100 / progress.TotalAssets);
    }
}
