namespace PowerForge;

public sealed partial class DotNetPublishPipelineRunner
{
    internal static bool IsRecordedNestedGitRepository(string repositoryRoot, string outerGitRoot)
    {
        string currentRoot = NormalizeBuildInputPathRoot(repositoryRoot);
        string outerRoot = NormalizeBuildInputPathRoot(outerGitRoot);
        if (!HasNoGitReplacementRefs(currentRoot) ||
            (!FileSystemPathSafety.ExistingPathComparer.Equals(currentRoot, outerRoot) &&
             !HasCleanNestedGitWorktree(currentRoot)))
            return false;
        while (!FileSystemPathSafety.ExistingPathComparer.Equals(currentRoot, outerRoot))
        {
            string? parentDirectory = Path.GetDirectoryName(currentRoot);
            if (string.IsNullOrWhiteSpace(parentDirectory))
                return false;

            string? parentRepository = PublishSourceProvenance.ReadGitText(parentDirectory!, "rev-parse --show-toplevel");
            if (string.IsNullOrWhiteSpace(parentRepository))
                return false;
            parentRepository = NormalizeBuildInputPathRoot(parentRepository!);
            if (FileSystemPathSafety.ExistingPathComparer.Equals(parentRepository, currentRoot) ||
                !IsSameOrBelowBuildInputPath(currentRoot, parentRepository) ||
                !IsSameOrBelowBuildInputPath(parentRepository, outerRoot) ||
                !HasNoGitReplacementRefs(parentRepository) ||
                (!FileSystemPathSafety.ExistingPathComparer.Equals(parentRepository, outerRoot) &&
                 !HasCleanNestedGitWorktree(parentRepository)))
            {
                return false;
            }

            string relativePath = PathNormalization.GetRelativePath(parentRepository, currentRoot)
                .Replace('\\', '/')
                .TrimStart('/');
            string? stagedEntry = PublishSourceProvenance.ReadGitRawText(
                parentRepository,
                $"ls-files --stage -- {PublishSourceProvenance.QuoteLiteralGitPath(relativePath)}");
            string? nestedRevision = PublishSourceProvenance.ReadGitText(currentRoot, "rev-parse HEAD");
            if (string.IsNullOrWhiteSpace(stagedEntry) ||
                string.IsNullOrWhiteSpace(nestedRevision))
            {
                return false;
            }

            int tab = stagedEntry!.IndexOf('\t');
            string[] metadata = (tab < 0 ? stagedEntry : stagedEntry.Substring(0, tab))
                .Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (metadata.Length < 2 ||
                !metadata[0].Equals("160000", StringComparison.Ordinal) ||
                !metadata[1].Equals(nestedRevision, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            currentRoot = parentRepository;
        }

        return true;
    }

    private static bool HasCleanNestedGitWorktree(string repositoryRoot)
    {
        string? revision = PublishSourceProvenance.ReadGitText(repositoryRoot, "rev-parse HEAD");
        if (string.IsNullOrWhiteSpace(revision) ||
            !TryCollectControlledGitFilterNames(repositoryRoot, revision!, out string[] filterNames))
        {
            return false;
        }
        string temporaryRoot = Path.Combine(
            Path.GetTempPath(),
            "powerforge-git-index-" + Guid.NewGuid().ToString("N"));
        string isolatedIndex = Path.Combine(temporaryRoot, "index");
        try
        {
            Directory.CreateDirectory(temporaryRoot);
            IReadOnlyList<KeyValuePair<string, string>> configuration =
                BuildControlledGitConfiguration(filterNames);
            var initialize = RunBuildInputEvaluationProcess(
                "git",
                repositoryRoot,
                new[] { "read-tree", revision! },
                environmentVariables: null,
                TimeSpan.FromSeconds(30),
                configuration,
                isolatedIndex);
            if (initialize.ExitCode != 0 || initialize.TimedOut)
                return false;

            var status = RunBuildInputEvaluationProcess(
                "git",
                repositoryRoot,
                new[]
                {
                    "status",
                    "--porcelain=v1",
                    "-z",
                    "--untracked-files=all"
                },
                environmentVariables: null,
                TimeSpan.FromSeconds(30),
                configuration,
                isolatedIndex);
            return status.ExitCode == 0 && !status.TimedOut && status.StdOut.Length == 0;
        }
        catch
        {
            return false;
        }
        finally
        {
            try
            {
                if (Directory.Exists(temporaryRoot))
                    Directory.Delete(temporaryRoot, recursive: true);
            }
            catch
            {
                // Failure to remove a private temporary index does not make the source trusted.
            }
        }
    }

    private static bool HasNoGitReplacementRefs(string repositoryRoot)
    {
        string? replacementRefs = PublishSourceProvenance.ReadGitRawText(
            repositoryRoot,
            "for-each-ref --format=\"%(refname)\" refs/replace");
        return replacementRefs is not null && string.IsNullOrWhiteSpace(replacementRefs);
    }
}
