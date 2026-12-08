namespace PowerForge;

/// <summary>
/// Publishes a GitHub release and its assets for callers that do not own the GitHub integration.
/// </summary>
internal interface IGitHubReleasePublisher
{
    /// <summary>Creates or reuses the release described by <paramref name="request"/> and uploads its assets.</summary>
    GitHubReleasePublishResult PublishRelease(GitHubReleasePublishRequest request);
}
