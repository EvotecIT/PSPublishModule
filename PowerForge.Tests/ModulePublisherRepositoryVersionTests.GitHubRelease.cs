using System;
using System.Collections.Generic;
using System.IO;
using Xunit;

namespace PowerForge.Tests;

public sealed partial class ModulePublisherRepositoryVersionTests
{
    [Fact]
    public void Publish_GitHub_SendsPackedArchiveAndChecksumsToTheGivenReleasePublisher()
    {
        string root = Path.Combine(Path.GetTempPath(), "PowerForgeTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            string archive = Path.Combine(root, "PSPublishModule.zip");
            File.WriteAllText(archive, "archive");
            var packed = new ArtefactBuildResult(
                ArtefactType.Packed,
                "zip",
                archive,
                Array.Empty<ArtefactModuleEntry>(),
                Array.Empty<ArtefactCopyEntry>());
            var publish = new PublishConfiguration
            {
                Destination = PublishDestination.GitHub,
                Enabled = true,
                UserName = "owner",
                RepositoryName = "repo",
                ApiKey = "fixture",
                ID = "zip"
            };
            var plan = CreatePlan("2.0.0");
            var gitHub = new RecordingGitHubReleasePublisher("https://github.com/owner/repo/releases/tag/v2.0.0-created");
            var publisher = new ModulePublisher(
                new NullLogger(),
                new StubPowerShellRunner(_ => throw new InvalidOperationException("GitHub publishing must not run PowerShell.")),
                client: null,
                gitHubPublisher: gitHub);

            ModulePublishResult result = publisher.Publish(
                publish,
                plan,
                new ModuleBuildResult(plan.ProjectRoot, "Unused.psd1", new ExportSet([], [], []), buildNotes: null),
                new[] { packed });

            GitHubReleasePublishRequest request = Assert.Single(gitHub.Requests);
            Assert.Equal("owner", request.Owner);
            Assert.Equal("repo", request.Repository);
            Assert.Equal("v2.0.0", request.TagName);
            Assert.Equal(2, request.AssetFilePaths.Count);
            Assert.Equal(archive, request.AssetFilePaths[0]);
            Assert.Contains(File.ReadAllLines(request.AssetFilePaths[1]), line => line.EndsWith("*PSPublishModule.zip", StringComparison.Ordinal));
            Assert.True(result.Succeeded);
            Assert.Equal(PublishDestination.GitHub, result.Destination);
            Assert.Equal("https://github.com/owner/repo/releases/tag/v2.0.0-created", result.ReleaseUrl);
            Assert.Equal(request.AssetFilePaths, result.AssetPaths);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Publish_GitHub_FailsWhenTheReleasePublisherReportsAnIncompleteRelease()
    {
        string root = Path.Combine(Path.GetTempPath(), "PowerForgeTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            string archive = Path.Combine(root, "PSPublishModule.zip");
            File.WriteAllText(archive, "archive");
            var packed = new ArtefactBuildResult(
                ArtefactType.Packed,
                "zip",
                archive,
                Array.Empty<ArtefactModuleEntry>(),
                Array.Empty<ArtefactCopyEntry>());
            var publish = new PublishConfiguration
            {
                Destination = PublishDestination.GitHub,
                Enabled = true,
                UserName = "owner",
                RepositoryName = "repo",
                ApiKey = "fixture",
                ID = "zip"
            };
            var plan = CreatePlan("2.0.0");
            var gitHub = new RecordingGitHubReleasePublisher("https://github.com/owner/repo/releases/tag/v2.0.0", succeeded: false);
            var publisher = new ModulePublisher(
                new NullLogger(),
                new StubPowerShellRunner(_ => throw new InvalidOperationException("GitHub publishing must not run PowerShell.")),
                gitHub);

            var error = Assert.Throws<InvalidOperationException>(() => publisher.Publish(
                publish,
                plan,
                new ModuleBuildResult(plan.ProjectRoot, "Unused.psd1", new ExportSet([], [], []), buildNotes: null),
                new[] { packed }));

            Assert.Single(gitHub.Requests);
            Assert.Contains("owner/repo tag 'v2.0.0' did not complete", error.Message, StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    private sealed class RecordingGitHubReleasePublisher : IGitHubReleasePublisher
    {
        private readonly string _htmlUrl;
        private readonly bool _succeeded;

        public RecordingGitHubReleasePublisher(string htmlUrl, bool succeeded = true)
        {
            _htmlUrl = htmlUrl;
            _succeeded = succeeded;
        }

        public List<GitHubReleasePublishRequest> Requests { get; } = new();

        public GitHubReleasePublishResult PublishRelease(GitHubReleasePublishRequest request)
        {
            Requests.Add(request);
            return new GitHubReleasePublishResult { Succeeded = _succeeded, ReleaseCreationSucceeded = true, HtmlUrl = _htmlUrl };
        }
    }
}
