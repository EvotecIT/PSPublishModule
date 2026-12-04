namespace PowerForge.Tests;

public sealed partial class PowerForgeReleaseServiceTests
{
    [Fact]
    public void LocalChangesSnapshot_RetainsATrackedDeletionWithAnUntrackedReplacement()
    {
        string root = CreateSandbox();
        try
        {
            string archive = Path.Combine(root, "tool.zip");
            File.WriteAllText(archive, "committed archive");
            RunSnapshotGit(root, "init", "--quiet");
            RunSnapshotGit(root, "config", "user.name", "PowerForge Tests");
            RunSnapshotGit(root, "config", "user.email", "powerforge-tests@example.invalid");
            RunSnapshotGit(root, "add", "tool.zip");
            RunSnapshotGit(root, "-c", "commit.gpgsign=false", "commit", "--quiet", "-m", "test source");
            RunSnapshotGit(root, "rm", "--cached", "tool.zip");
            File.WriteAllText(archive, "untracked replacement");

            var opening = Assert.IsType<SourceTreeLocalChanges>(SourceTreeLocalChanges.TryCaptureCheckout(root));
            var guarded = opening.WithoutReplacedUntrackedFiles([archive]);
            RunSnapshotGit(root, "restore", "--source=HEAD", "--staged", "--worktree", "--", "tool.zip");
            var current = Assert.IsType<SourceTreeLocalChanges>(SourceTreeLocalChanges.TryCaptureCheckout(root));
            Assert.Empty(current.Paths);
            Assert.Equal("tool.zip", Assert.Single(guarded.FindChangedSince(current.Paths)));
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public void LocalChangesSnapshot_DetectsEditsInAnUntrackedNestedCheckout()
    {
        string root = CreateSandbox();
        try
        {
            string nested = Directory.CreateDirectory(Path.Combine(root, "nested")).FullName;
            RunSnapshotGit(root, "init", "--quiet");
            RunSnapshotGit(nested, "init", "--quiet");
            RunSnapshotGit(nested, "config", "user.name", "PowerForge Tests");
            RunSnapshotGit(nested, "config", "user.email", "powerforge-tests@example.invalid");
            string source = Path.Combine(nested, "source.txt");
            File.WriteAllText(source, "before");
            RunSnapshotGit(nested, "add", "source.txt");
            RunSnapshotGit(nested, "-c", "commit.gpgsign=false", "commit", "--quiet", "-m", "test source");

            var opening = Assert.IsType<SourceTreeLocalChanges>(SourceTreeLocalChanges.TryCaptureCheckout(root));
            Assert.StartsWith("nested", Assert.Single(opening.Paths));
            Assert.Empty(opening.FindChangedSince(opening.Paths));

            File.WriteAllText(source, "after");
            var current = Assert.IsType<SourceTreeLocalChanges>(SourceTreeLocalChanges.TryCaptureCheckout(root));
            Assert.Equal(Assert.Single(opening.Paths), Assert.Single(opening.FindChangedSince(current.Paths)));
        }
        finally { TryDelete(root); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Execute_post_build_source_guard_allows_local_changes_present_before_the_release(bool editedDuringBuild)
    {
        var root = CreateSandbox();
        try
        {
            var releasePath = Path.Combine(root, "release.json");
            var trackedInput = Path.Combine(root, "tracked-input.txt");
            File.WriteAllText(releasePath, "{}");
            File.WriteAllText(trackedInput, "approved");
            RunGitForSourceGuard(root, "init");
            RunGitForSourceGuard(root, "config user.name \"PowerForge Tests\"");
            RunGitForSourceGuard(root, "config user.email \"powerforge-tests@example.invalid\"");
            RunGitForSourceGuard(root, "add .");
            RunGitForSourceGuard(root, "commit -m \"approved source\"");
            string revision = RunGitForSourceGuard(root, "rev-parse HEAD").Trim();
            File.WriteAllText(trackedInput, "local edit before the release");
            File.WriteAllText(Path.Combine(root, "untracked-note.txt"), "local file");
            var publicationChecks = 0;

            var service = CreateReleaseService(
                root,
                new List<ModuleExecutionSnapshot>(),
                new PowerForgeToolReleaseResult { Success = true },
                executePackages: (packageRequest, _, _) =>
                {
                    if (editedDuringBuild)
                        File.WriteAllText(trackedInput, "edited again during package build");
                    packageRequest.RemotePublishAttempted?.Invoke();
                    publicationChecks++;
                    return new ProjectBuildHostExecutionResult { Success = true };
                });
            var spec = new PowerForgeReleaseSpec
            {
                Packages = new ProjectBuildConfiguration { PublishNuget = true }
            };
            var request = new PowerForgeReleaseRequest
            {
                ConfigPath = releasePath,
                PackagesOnly = true,
                PublishNuget = true,
                SourceRepositoryRoot = root,
                ExpectedSourceRevision = revision,
                SourceInputPaths = [releasePath, trackedInput]
            };

            if (editedDuringBuild)
            {
                var exception = Assert.Throws<InvalidOperationException>(() => service.Execute(spec, request));
                Assert.Contains("tracked-input.txt", exception.Message, StringComparison.OrdinalIgnoreCase);
                Assert.Equal(0, publicationChecks);
                return;
            }

            var result = service.Execute(spec, request);

            Assert.True(result.Success, result.ErrorMessage);
            Assert.Equal(1, publicationChecks);
            Assert.Equal(
                new[] { "tracked-input.txt", "untracked-note.txt" },
                request.SourceLocalChangesAtStart!.Paths);
        }
        finally
        {
            TryDelete(root);
        }
    }
}
