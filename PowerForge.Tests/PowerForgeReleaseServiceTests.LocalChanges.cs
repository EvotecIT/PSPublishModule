namespace PowerForge.Tests;

public sealed partial class PowerForgeReleaseServiceTests
{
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
