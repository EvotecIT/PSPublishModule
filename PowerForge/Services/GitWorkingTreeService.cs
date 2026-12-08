namespace PowerForge;

/// <summary>
/// Checks the state of a Git working tree before a workflow changes or trusts it.
/// </summary>
internal sealed class GitWorkingTreeService
{
    private readonly ReleaseGitRunner _git;

    internal GitWorkingTreeService(GitClient? git = null)
    {
        _git = new ReleaseGitRunner(git);
    }

    /// <summary>Throws when the working tree has staged, unstaged or untracked changes.</summary>
    internal void EnsureClean(string repositoryRoot)
    {
        var result = _git.Run(repositoryRoot, "status", "--porcelain", "--untracked-files=normal");
        if (!string.IsNullOrWhiteSpace(result.StdOut))
            throw new InvalidOperationException("The release checkout must be clean before PowerForge changes version metadata.\n" + result.StdOut.Trim());
    }

    /// <summary>Throws when HEAD does not contain <paramref name="mergeCommitSha"/>. A blank commit id is ignored.</summary>
    internal void EnsureContainsMerge(string repositoryRoot, string mergeCommitSha)
    {
        if (string.IsNullOrWhiteSpace(mergeCommitSha)) return;
        var result = _git.RunAllowFailure(repositoryRoot, "merge-base", "--is-ancestor", mergeCommitSha, "HEAD");
        if (result.ExitCode != 0)
            throw new InvalidOperationException($"The checked-out default branch does not contain merge commit {mergeCommitSha}.");
    }

    /// <summary>Returns the commit id of HEAD.</summary>
    internal string GetHeadSha(string repositoryRoot)
        => _git.GetHeadSha(repositoryRoot);
}
