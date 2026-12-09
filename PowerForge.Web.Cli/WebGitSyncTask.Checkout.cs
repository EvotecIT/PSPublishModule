using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading;
using static PowerForge.Web.Cli.WebPipelineStepArgs;

namespace PowerForge.Web.Cli;

internal static partial class WebGitSyncTask
{
    private static GitSyncExecutionResult ExecuteGitSyncRequest(GitSyncRequest request)
    {
        if (request.Clean && Directory.Exists(request.DestinationFull))
            DeleteDirectoryForGitSyncClean(request.DestinationFull);

        var gitFolder = Path.Combine(request.DestinationFull, ".git");
        var cloned = false;
        var cloneArgs = BuildGitSyncCloneArgs(request);
        if (!Directory.Exists(gitFolder))
        {
            if (Directory.Exists(request.DestinationFull))
                DeleteDirectoryForGitSyncClean(request.DestinationFull);

            var parent = Path.GetDirectoryName(request.DestinationFull);
            if (!string.IsNullOrWhiteSpace(parent))
                Directory.CreateDirectory(parent);

            var clone = RunGitCommandWithRetry(
                ResolveGitSyncCloneWorkingDirectory(request),
                cloneArgs,
                request.AuthHeader,
                request.TimeoutSeconds,
                request.Retry,
                request.RetryDelayMs);
            if (clone.ExitCode != 0)
            {
                var preview = FirstGitFailureLine(clone.Error, clone.Output) ?? "unknown error";
                throw new InvalidOperationException($"git-sync clone failed: {preview}");
            }

            cloned = true;
        }
        else
        {
            PrepareExistingGitSyncCheckout(request);

            var fetchArgs = new List<string> { "-C", request.DestinationFull, "fetch", "--prune", "origin" };
            if (request.FetchTags)
                fetchArgs.Add("--tags");
            var fetch = RunGitCommandWithRetry(
                request.BaseDirectory,
                fetchArgs,
                request.AuthHeader,
                request.TimeoutSeconds,
                request.Retry,
                request.RetryDelayMs);
            if (fetch.ExitCode != 0 &&
                ShouldRetryGitSyncFetchWithFreshClone(request, fetch) &&
                IsGitAuthenticationFailure(fetch))
            {
                DeleteDirectoryForGitSyncClean(request.DestinationFull);
                fetch = RunGitCommandWithRetry(
                    ResolveGitSyncCloneWorkingDirectory(request),
                    cloneArgs,
                    request.AuthType.Equals("none", StringComparison.OrdinalIgnoreCase) ? null : request.AuthHeader,
                    request.TimeoutSeconds,
                    request.Retry,
                    request.RetryDelayMs);
                cloned = fetch.ExitCode == 0;
            }

            if (fetch.ExitCode != 0)
            {
                var preview = FirstGitFailureLine(fetch.Error, fetch.Output) ?? "unknown error";
                throw new InvalidOperationException($"git-sync fetch failed: {preview}");
            }
        }

        if (request.SparseCheckout.Length > 0)
            ConfigureSparseCheckout(request.DestinationFull, request.SparseCheckout, request.AuthHeader, request.TimeoutSeconds, request.Retry, request.RetryDelayMs);

        string? checkedOutCommit = null;
        if (!string.IsNullOrWhiteSpace(request.Reference))
        {
            CheckoutReference(request.DestinationFull, request.Reference!, request.AuthHeader, request.TimeoutSeconds, request.Retry, request.RetryDelayMs);
            if (IsFullGitCommitSha(request.Reference))
                checkedOutCommit = request.Reference!.Trim();
        }
        else if (!cloned)
            TryFastForwardPull(request.DestinationFull, request.AuthHeader, request.TimeoutSeconds, request.Retry, request.RetryDelayMs);

        if (request.Submodules)
            UpdateSubmodules(request.DestinationFull, request.SubmodulesRecursive, request.SubmoduleDepth, request.AuthHeader, request.TimeoutSeconds, request.Retry, request.RetryDelayMs);

        var resolvedHeadCommit = ResolveHeadCommit(request.DestinationFull, request.AuthHeader, request.TimeoutSeconds, request.Retry, request.RetryDelayMs);
        return new GitSyncExecutionResult
        {
            DisplayReference = ResolveHeadReference(request.DestinationFull, request.AuthHeader, request.TimeoutSeconds, request.Retry, request.RetryDelayMs),
            Commit = SelectResolvedCommit(resolvedHeadCommit, checkedOutCommit)
        };
    }

    private static void PrepareExistingGitSyncCheckout(GitSyncRequest request)
    {
        if (request.AuthType.Equals("none", StringComparison.OrdinalIgnoreCase))
            ClearGitAuthConfigForDirectory(request.DestinationFull);
        else if (string.IsNullOrWhiteSpace(request.AuthHeader))
            return;

        var setOrigin = RunGitCommandWithRetry(
            request.DestinationFull,
            new[] { "remote", "set-url", "origin", request.Repo },
            null,
            request.TimeoutSeconds,
            request.Retry,
            request.RetryDelayMs);

        if (setOrigin.ExitCode != 0)
        {
            var addOrigin = RunGitCommandWithRetry(
                request.DestinationFull,
                new[] { "remote", "add", "origin", request.Repo },
                null,
                request.TimeoutSeconds,
                request.Retry,
                request.RetryDelayMs);

            if (addOrigin.ExitCode != 0)
            {
                var preview = WebPipelineRunner.FirstNonEmptyLine(addOrigin.Error, setOrigin.Error, addOrigin.Output, setOrigin.Output) ?? "unknown error";
                throw new InvalidOperationException($"git-sync remote origin update failed: {preview}");
            }
        }
    }

    private static bool ShouldRetryGitSyncFetchWithFreshClone(GitSyncRequest request, (int ExitCode, string Output, string Error) fetch)
    {
        if (fetch.ExitCode == 0)
            return false;

        return !string.IsNullOrWhiteSpace(request.AuthHeader) ||
               request.AuthType.Equals("none", StringComparison.OrdinalIgnoreCase);
    }

    private static string ResolveGitSyncCloneWorkingDirectory(GitSyncRequest request)
    {
        if (!IsRemoteGitRepo(request.Repo))
            return request.BaseDirectory;

        var parent = Path.GetDirectoryName(request.DestinationFull);
        return string.IsNullOrWhiteSpace(parent)
            ? request.BaseDirectory
            : parent;
    }

    private static bool IsRemoteGitRepo(string repo)
    {
        if (string.IsNullOrWhiteSpace(repo))
            return false;

        var trimmed = repo.Trim();
        return trimmed.Contains("://", StringComparison.Ordinal) ||
               trimmed.StartsWith("git@", StringComparison.OrdinalIgnoreCase);
    }

    private static List<string> BuildGitSyncCloneArgs(GitSyncRequest request)
    {
        var cloneArgs = new List<string> { "clone", request.Repo, request.DestinationFull };
        if (!request.FetchTags)
            cloneArgs.Add("--no-tags");
        if (request.Depth > 0)
        {
            cloneArgs.Add("--depth");
            cloneArgs.Add(request.Depth.ToString());
        }

        return cloneArgs;
    }

    private static string? SelectResolvedCommit(string? resolvedHeadCommit, string? checkedOutCommit)
    {
        if (IsFullGitCommitSha(resolvedHeadCommit))
            return resolvedHeadCommit!.Trim();

        if (IsFullGitCommitSha(checkedOutCommit))
            return checkedOutCommit!.Trim();

        return string.IsNullOrWhiteSpace(resolvedHeadCommit)
            ? checkedOutCommit?.Trim()
            : resolvedHeadCommit.Trim();
    }

    private static bool CommitMatchesLockedCommit(string resolvedCommit, string? lockedCommit)
    {
        if (string.IsNullOrWhiteSpace(resolvedCommit) || string.IsNullOrWhiteSpace(lockedCommit))
            return false;

        var resolved = resolvedCommit.Trim();
        var locked = lockedCommit.Trim();
        if (string.Equals(resolved, locked, StringComparison.OrdinalIgnoreCase))
            return true;

        return resolved.Length >= 12 &&
               resolved.Length < locked.Length &&
               IsHexString(resolved) &&
               IsHexString(locked) &&
               locked.StartsWith(resolved, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsFullGitCommitSha(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return false;

        var text = value.Trim();
        if (text.Length != 40)
            return false;

        return IsHexString(text);
    }

    private static bool IsHexString(string value)
    {
        foreach (var ch in value)
        {
            var isHex = ch is >= '0' and <= '9' or >= 'a' and <= 'f' or >= 'A' and <= 'F';
            if (!isHex)
                return false;
        }

        return true;
    }

    private static void DeleteDirectoryForGitSyncClean(string path)
    {
        const int attempts = 5;
        for (var attempt = 1; attempt <= attempts; attempt++)
        {
            try
            {
                if (!Directory.Exists(path))
                    return;

                ClearReadOnlyAttributes(path);
                Directory.Delete(path, recursive: true);
                return;
            }
            catch (IOException) when (attempt < attempts)
            {
                Thread.Sleep(150 * attempt);
            }
            catch (UnauthorizedAccessException) when (attempt < attempts)
            {
                Thread.Sleep(150 * attempt);
            }
        }

        if (Directory.Exists(path))
        {
            ClearReadOnlyAttributes(path);
            Directory.Delete(path, recursive: true);
        }
    }

    private static void ClearReadOnlyAttributes(string path)
    {
        foreach (var file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
        {
            try
            {
                var attributes = File.GetAttributes(file);
                if ((attributes & FileAttributes.ReadOnly) != 0)
                    File.SetAttributes(file, attributes & ~FileAttributes.ReadOnly);
            }
            catch
            {
                // Best-effort cleanup. The retrying delete reports persistent failures.
            }
        }
    }
}
