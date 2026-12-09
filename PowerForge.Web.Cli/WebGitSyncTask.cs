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
    private sealed class GitSyncRequest
    {
        public string RepoInput { get; init; } = string.Empty;
        public string? RepoBaseUrl { get; init; }
        public string Repo { get; init; } = string.Empty;
        public string DestinationInput { get; init; } = string.Empty;
        public string DestinationFull { get; init; } = string.Empty;
        public string? Reference { get; init; }
        public bool Clean { get; init; }
        public bool FetchTags { get; init; }
        public int Depth { get; init; }
        public int TimeoutSeconds { get; init; }
        public int Retry { get; init; }
        public int RetryDelayMs { get; init; }
        public string AuthType { get; init; } = "auto";
        public string? AuthHeader { get; init; }
        public string[] SparseCheckout { get; init; } = Array.Empty<string>();
        public bool Submodules { get; init; }
        public bool SubmodulesRecursive { get; init; }
        public int SubmoduleDepth { get; init; }
        public string BaseDirectory { get; init; } = string.Empty;
    }

    private sealed class GitSyncManifestEntry
    {
        public string RepoInput { get; init; } = string.Empty;
        public string? RepoBaseUrl { get; init; }
        public string Repo { get; init; } = string.Empty;
        public string Destination { get; init; } = string.Empty;
        public string AuthType { get; init; } = "auto";
        public string? RequestedReference { get; init; }
        public string? ResolvedReference { get; init; }
        public string? ResolvedCommit { get; init; }
    }

    private sealed class GitSyncExecutionResult
    {
        public string? DisplayReference { get; init; }
        public string? Commit { get; init; }
    }

    private sealed class GitSyncLockEntry
    {
        public string? RepoInput { get; init; }
        public string? Repo { get; init; }
        public string Destination { get; init; } = string.Empty;
        public string Commit { get; init; } = string.Empty;
    }

    internal static void Execute(
        JsonElement step,
        string baseDir,
        WebConsoleLogger? logger,
        WebPipelineStepResult stepResult)
    {
        var hasInlineToken = HasInlineGitToken(step);
        if (hasInlineToken)
        {
            logger?.Warn("[PFWEB.GITSYNC.SECURITY] git-sync detected inline 'token' value in pipeline configuration. Prefer tokenEnv + CI secrets.");
        }

        var requests = ResolveGitSyncRequests(step, baseDir);
        if (requests.Length == 0)
            throw new InvalidOperationException("git-sync has no repositories to sync.");
        var manifestPath = ResolveGitSyncManifestPath(step, baseDir);
        var lockMode = NormalizeGitLockMode(GetString(step, "lockMode") ?? GetString(step, "lock-mode"));
        var lockPath = ResolveGitSyncLockPath(step, baseDir, lockMode);
        var lockEntries = lockMode == "verify"
            ? LoadGitSyncLock(lockPath!, baseDir)
            : new Dictionary<string, GitSyncLockEntry>(StringComparer.OrdinalIgnoreCase);
        var lockUpdates = lockMode == "update"
            ? new List<GitSyncLockEntry>()
            : null;

        var summaries = new List<string>();
        var manifestEntries = new List<GitSyncManifestEntry>();
        for (var i = 0; i < requests.Length; i++)
        {
            var request = requests[i];
            if (lockUpdates is not null && Path.IsPathRooted(request.DestinationInput))
            {
                logger?.Warn($"[PFWEB.GITSYNC.PORTABILITY] git-sync repos[{i}] uses absolute destination '{request.DestinationInput}'. Prefer a repo-relative destination so committed lock files remain portable.");
            }

            string? lockedCommit = null;
            if (lockMode == "verify")
            {
                lockedCommit = ResolveLockedCommit(lockEntries, request, i);
                if (string.IsNullOrWhiteSpace(request.Reference))
                    request = WithReference(request, lockedCommit!);
                else if (!string.Equals(request.Reference.Trim(), lockedCommit, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException($"git-sync verify mode: repos[{i}] requested ref '{request.Reference}' does not match lock commit '{lockedCommit}'.");
            }

            var execution = ExecuteGitSyncRequest(request);
            if (lockMode == "verify")
            {
                var resolvedCommit = execution.Commit?.Trim();
                if (string.IsNullOrWhiteSpace(resolvedCommit) ||
                    !CommitMatchesLockedCommit(resolvedCommit, lockedCommit))
                {
                    throw new InvalidOperationException($"git-sync verify mode: repos[{i}] resolved commit '{resolvedCommit ?? "unknown"}' does not match lock commit '{lockedCommit}'.");
                }
            }

            if (lockUpdates is not null && !string.IsNullOrWhiteSpace(execution.Commit))
            {
                lockUpdates.Add(new GitSyncLockEntry
                {
                    RepoInput = request.RepoInput,
                    Repo = request.Repo,
                    Destination = request.DestinationInput,
                    Commit = execution.Commit!
                });
            }

            var summary = string.IsNullOrWhiteSpace(execution.DisplayReference)
                ? $"{request.RepoInput} -> {request.DestinationFull}"
                : $"{request.RepoInput} -> {request.DestinationFull} ({execution.DisplayReference})";
            summaries.Add(summary);

            manifestEntries.Add(new GitSyncManifestEntry
            {
                RepoInput = request.RepoInput,
                RepoBaseUrl = request.RepoBaseUrl,
                Repo = request.Repo,
                Destination = request.DestinationFull,
                AuthType = request.AuthType,
                RequestedReference = request.Reference,
                ResolvedReference = execution.DisplayReference,
                ResolvedCommit = execution.Commit
            });
        }

        if (!string.IsNullOrWhiteSpace(manifestPath))
            WriteGitSyncManifest(manifestPath, manifestEntries);
        if (lockUpdates is { Count: > 0 })
            WriteGitSyncLock(lockPath!, lockUpdates);

        stepResult.Success = true;
        var message = summaries.Count == 1
            ? $"git-sync ok: {summaries[0]}"
            : $"git-sync ok: synchronized {summaries.Count} repositories.";
        if (!string.IsNullOrWhiteSpace(manifestPath))
            message += $" manifest={manifestPath}";
        if (!string.IsNullOrWhiteSpace(lockPath))
            message += $" lock={lockPath} mode={lockMode}";
        if (hasInlineToken)
            message += " warning=[PFWEB.GITSYNC.SECURITY]";
        if (lockUpdates is not null && Array.Exists(requests, request => Path.IsPathRooted(request.DestinationInput)))
            message += " warning=[PFWEB.GITSYNC.PORTABILITY]";
        stepResult.Message = message;
    }

    internal static WebPipelineStepResult RunGitSyncStepForCli(JsonElement step, string baseDir, WebConsoleLogger? logger)
    {
        var stepResult = new WebPipelineStepResult { Task = "git-sync" };
        Execute(step, baseDir, logger, stepResult);
        return stepResult;
    }

    private static bool HasInlineGitToken(JsonElement step)
    {
        if (!string.IsNullOrWhiteSpace(GetString(step, "token")))
            return true;

        var entries = GetArrayOfObjects(step, "repos") ?? GetArrayOfObjects(step, "repositories");
        if (entries is null || entries.Length == 0)
            return false;

        foreach (var entry in entries)
        {
            if (!string.IsNullOrWhiteSpace(GetString(entry, "token")))
                return true;
        }

        return false;
    }

    private static GitSyncRequest[] ResolveGitSyncRequests(JsonElement step, string baseDir)
    {
        var entries = GetArrayOfObjects(step, "repos") ?? GetArrayOfObjects(step, "repositories");
        if (entries is null || entries.Length == 0)
            return new[] { ParseGitSyncRequest(step, step, baseDir, null) };

        var requests = new List<GitSyncRequest>();
        for (var index = 0; index < entries.Length; index++)
            requests.Add(ParseGitSyncRequest(entries[index], step, baseDir, index));
        return requests.ToArray();
    }

    private static GitSyncRequest ParseGitSyncRequest(JsonElement source, JsonElement defaults, string baseDir, int? index)
    {
        var repoValue = GetStringFrom(source, defaults, "repo", "repository", "url");
        var repoBaseUrl = GetStringFrom(source, defaults,
            "repoBaseUrl", "repo-base-url",
            "repositoryBaseUrl", "repository-base-url",
            "repoHost", "repo-host");
        var destinationValue = GetStringFrom(source, defaults, "destination", "dest", "path");
        if (string.IsNullOrWhiteSpace(repoValue))
            throw new InvalidOperationException(index.HasValue
                ? $"git-sync repos[{index.Value}] requires repo."
                : "git-sync requires repo.");
        if (string.IsNullOrWhiteSpace(destinationValue))
            throw new InvalidOperationException(index.HasValue
                ? $"git-sync repos[{index.Value}] requires destination."
                : "git-sync requires destination.");

        var reference = GetStringFrom(source, defaults, "ref", "branch", "tag", "commit");
        var clean = GetBoolFrom(source, defaults, "clean") ?? false;
        var fetchTags = GetBoolFrom(source, defaults, "fetchTags", "fetch-tags") ?? false;
        var depth = GetIntFrom(source, defaults, "depth") ?? 0;
        var timeoutSeconds = GetIntFrom(source, defaults, "timeoutSeconds", "timeout-seconds") ?? 600;
        var retry = GetIntFrom(source, defaults, "retry", "retries", "retryCount", "retry-count") ?? 0;
        var retryDelayMs = GetIntFrom(source, defaults, "retryDelayMs", "retry-delay-ms", "retryDelay", "retry-delay") ?? 500;
        var tokenEnv = GetStringFrom(source, defaults, "tokenEnv", "token-env") ?? "GITHUB_TOKEN";
        var token = GetStringFrom(source, defaults, "token");
        if (string.IsNullOrWhiteSpace(token))
            token = Environment.GetEnvironmentVariable(tokenEnv);
        var username = GetStringFrom(source, defaults, "username") ?? "x-access-token";
        var authTypeRaw = GetStringFrom(source, defaults, "authType", "auth-type", "auth", "authentication");
        var authType = NormalizeGitAuthType(authTypeRaw, index);
        var authHeader = ResolveGitAuthHeader(authType, token, username, index);
        var sparseCheckout = GetStringArrayFrom(source, defaults, "sparseCheckout", "sparse-checkout");
        if (sparseCheckout is null || sparseCheckout.Length == 0)
        {
            sparseCheckout = CliPatternHelper.SplitPatterns(
                GetStringFrom(source, defaults, "sparsePaths", "sparse-paths"));
        }

        var submodules = GetBoolFrom(source, defaults, "submodules", "submodule") ?? false;
        var submodulesRecursive = GetBoolFrom(source, defaults,
                                      "submodulesRecursive", "submodules-recursive",
                                      "recursiveSubmodules", "recursive-submodules") ??
                                  submodules;
        var submoduleDepth = GetIntFrom(source, defaults, "submoduleDepth", "submodule-depth") ?? 0;

        var destination = ResolvePath(baseDir, destinationValue);
        if (string.IsNullOrWhiteSpace(destination))
            throw new InvalidOperationException(index.HasValue
                ? $"git-sync repos[{index.Value}] has invalid destination."
                : "git-sync has invalid destination.");

        if (timeoutSeconds <= 0)
            timeoutSeconds = 600;
        if (retry < 0)
            retry = 0;
        if (retryDelayMs < 0)
            retryDelayMs = 0;

        return new GitSyncRequest
        {
            RepoInput = repoValue!,
            RepoBaseUrl = repoBaseUrl,
            Repo = NormalizeGitRepo(repoValue!, baseDir, repoBaseUrl, authType),
            DestinationInput = destinationValue!,
            DestinationFull = Path.GetFullPath(destination),
            Reference = reference,
            Clean = clean,
            FetchTags = fetchTags,
            Depth = depth,
            TimeoutSeconds = timeoutSeconds,
            Retry = retry,
            RetryDelayMs = retryDelayMs,
            AuthType = authType,
            AuthHeader = authHeader,
            SparseCheckout = sparseCheckout,
            Submodules = submodules,
            SubmodulesRecursive = submodulesRecursive,
            SubmoduleDepth = submoduleDepth,
            BaseDirectory = baseDir
        };
    }

    private static string? GetStringFrom(JsonElement source, JsonElement defaults, params string[] names)
    {
        foreach (var name in names)
        {
            var value = GetString(source, name);
            if (!string.IsNullOrWhiteSpace(value))
                return value;
        }

        foreach (var name in names)
        {
            var value = GetString(defaults, name);
            if (!string.IsNullOrWhiteSpace(value))
                return value;
        }

        return null;
    }

    private static bool? GetBoolFrom(JsonElement source, JsonElement defaults, params string[] names)
    {
        foreach (var name in names)
        {
            var value = GetBool(source, name);
            if (value.HasValue)
                return value;
        }

        foreach (var name in names)
        {
            var value = GetBool(defaults, name);
            if (value.HasValue)
                return value;
        }

        return null;
    }

    private static int? GetIntFrom(JsonElement source, JsonElement defaults, params string[] names)
    {
        foreach (var name in names)
        {
            var value = GetInt(source, name);
            if (value.HasValue)
                return value;
        }

        foreach (var name in names)
        {
            var value = GetInt(defaults, name);
            if (value.HasValue)
                return value;
        }

        return null;
    }

    private static string[]? GetStringArrayFrom(JsonElement source, JsonElement defaults, params string[] names)
    {
        foreach (var name in names)
        {
            var value = GetArrayOfStrings(source, name);
            if (value is { Length: > 0 })
                return value;
        }

        foreach (var name in names)
        {
            var value = GetArrayOfStrings(defaults, name);
            if (value is { Length: > 0 })
                return value;
        }

        return null;
    }

    private static GitSyncRequest WithReference(GitSyncRequest source, string reference)
    {
        return new GitSyncRequest
        {
            RepoInput = source.RepoInput,
            RepoBaseUrl = source.RepoBaseUrl,
            Repo = source.Repo,
            DestinationInput = source.DestinationInput,
            DestinationFull = source.DestinationFull,
            Reference = reference,
            Clean = source.Clean,
            FetchTags = source.FetchTags,
            Depth = source.Depth,
            TimeoutSeconds = source.TimeoutSeconds,
            Retry = source.Retry,
            RetryDelayMs = source.RetryDelayMs,
            AuthType = source.AuthType,
            AuthHeader = source.AuthHeader,
            SparseCheckout = source.SparseCheckout,
            Submodules = source.Submodules,
            SubmodulesRecursive = source.SubmodulesRecursive,
            SubmoduleDepth = source.SubmoduleDepth,
            BaseDirectory = source.BaseDirectory
        };
    }
}
