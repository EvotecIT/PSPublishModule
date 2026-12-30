namespace PowerForge;

// Stored in the reviewed plan and journal. Credentials and confirmation never persist.
internal sealed class AppleShipRun
{
    public string[] TestFlight { get; set; } = Array.Empty<string>();
    public string[] AppStore { get; set; } = Array.Empty<string>();
    public string MarketingVersion { get; set; } = string.Empty;
    public bool Adopt { get; set; }
    public bool SyncScreenshots { get; set; }
    public bool BetaReview { get; set; }
    public int TimeoutSeconds { get; set; }
    public int PollSeconds { get; set; }
    public bool Resume { get; set; }
    public bool Wait { get; set; }
    public AppleReviewReplacement? Replacement { get; set; }
}

internal sealed class AppleReviewReplacement
{
    public AppStoreConnectReviewWithdrawalPlan Previous { get; set; } = new();
    public string Version { get; set; } = string.Empty;
    public string Build { get; set; } = string.Empty;
    public string BuildId { get; set; } = string.Empty;

    internal AppStoreConnectVersionInfo RequireVersion(AppStoreConnectVersionInfo[] versions)
    {
        if (versions.Length != 1 || versions[0].Id != Previous.AppStoreVersionId ||
            versions[0].VersionString != Version ||
            versions[0].Platform != AppStoreConnectClient.ToAppStoreConnectPlatform(Previous.Platform))
            throw new InvalidOperationException("The approved replacement version is missing, ambiguous or changed.");
        return versions[0];
    }

    internal AppStoreConnectBuildInfo RequireBuild(AppStoreConnectBuildInfo[] builds)
    {
        if (builds.Length != 1 || string.IsNullOrWhiteSpace(BuildId) || builds[0].Id != BuildId ||
            builds[0].Version != Build || builds[0].MarketingVersion != Version ||
            builds[0].Platform != AppStoreConnectClient.ToAppStoreConnectPlatform(Previous.Platform) ||
            builds[0].Expired != false || builds[0].ProcessingState != "VALID")
            throw new InvalidOperationException("The exact replacement build must be VALID and unexpired.");
        return builds[0];
    }
}
