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
    private static void ConfigureSparseCheckout(string destination, string[] patterns, string? authHeader, int timeoutSeconds, int retry, int retryDelayMs)
    {
        var init = RunGitCommandWithRetry(destination, new[] { "sparse-checkout", "init", "--cone" }, authHeader, timeoutSeconds, retry, retryDelayMs);
        if (init.ExitCode != 0)
        {
            init = RunGitCommandWithRetry(destination, new[] { "sparse-checkout", "init" }, authHeader, timeoutSeconds, retry, retryDelayMs);
            if (init.ExitCode != 0)
            {
                var preview = WebPipelineRunner.FirstNonEmptyLine(init.Error, init.Output) ?? "unknown error";
                throw new InvalidOperationException($"git-sync sparse-checkout init failed: {preview}");
            }
        }

        var setArgs = new List<string> { "sparse-checkout", "set" };
        foreach (var pattern in patterns)
        {
            if (!string.IsNullOrWhiteSpace(pattern))
                setArgs.Add(pattern.Trim());
        }

        var set = RunGitCommandWithRetry(destination, setArgs, authHeader, timeoutSeconds, retry, retryDelayMs);
        if (set.ExitCode != 0)
        {
            var preview = WebPipelineRunner.FirstNonEmptyLine(set.Error, set.Output) ?? "unknown error";
            throw new InvalidOperationException($"git-sync sparse-checkout set failed: {preview}");
        }
    }

    private static void CheckoutReference(string destination, string reference, string? authHeader, int timeoutSeconds, int retry, int retryDelayMs)
    {
        var checkout = RunGitCommandWithRetry(destination, new[] { "checkout", "--force", reference }, authHeader, timeoutSeconds, retry, retryDelayMs);
        if (checkout.ExitCode == 0)
            return;

        var fetch = RunGitCommandWithRetry(destination, new[] { "fetch", "origin", reference }, authHeader, timeoutSeconds, retry, retryDelayMs);
        if (fetch.ExitCode != 0)
        {
            var preview = WebPipelineRunner.FirstNonEmptyLine(fetch.Error, checkout.Error, fetch.Output, checkout.Output) ?? "unknown error";
            throw new InvalidOperationException($"git-sync checkout failed for ref '{reference}': {preview}");
        }

        var checkoutFetched = RunGitCommandWithRetry(destination, new[] { "checkout", "--force", "FETCH_HEAD" }, authHeader, timeoutSeconds, retry, retryDelayMs);
        if (checkoutFetched.ExitCode != 0)
        {
            var preview = WebPipelineRunner.FirstNonEmptyLine(checkoutFetched.Error, checkoutFetched.Output) ?? "unknown error";
            throw new InvalidOperationException($"git-sync checkout FETCH_HEAD failed for ref '{reference}': {preview}");
        }
    }

    private static void TryFastForwardPull(string destination, string? authHeader, int timeoutSeconds, int retry, int retryDelayMs)
    {
        _ = RunGitCommandWithRetry(destination, new[] { "pull", "--ff-only" }, authHeader, timeoutSeconds, retry, retryDelayMs);
    }

    private static void UpdateSubmodules(string destination, bool recursive, int depth, string? authHeader, int timeoutSeconds, int retry, int retryDelayMs)
    {
        var updateArgs = new List<string> { "submodule", "update", "--init" };
        if (recursive)
            updateArgs.Add("--recursive");
        if (depth > 0)
        {
            updateArgs.Add("--depth");
            updateArgs.Add(depth.ToString());
        }

        var update = RunGitCommandWithRetry(destination, updateArgs, authHeader, timeoutSeconds, retry, retryDelayMs);
        if (update.ExitCode == 0)
            return;

        var withProtocolArgs = new List<string> { "-c", "protocol.file.allow=always" };
        withProtocolArgs.AddRange(updateArgs);
        var updateWithProtocol = RunGitCommandWithRetry(destination, withProtocolArgs, authHeader, timeoutSeconds, retry, retryDelayMs);
        if (updateWithProtocol.ExitCode == 0)
            return;

        var preview = WebPipelineRunner.FirstNonEmptyLine(updateWithProtocol.Error, update.Error, updateWithProtocol.Output, update.Output) ?? "unknown error";
        throw new InvalidOperationException($"git-sync submodule update failed: {preview}");
    }

    private static string? ResolveHeadReference(string destination, string? authHeader, int timeoutSeconds, int retry, int retryDelayMs)
    {
        var branch = RunGitCommandWithRetry(destination, new[] { "rev-parse", "--abbrev-ref", "HEAD" }, authHeader, timeoutSeconds, retry, retryDelayMs);
        var branchName = branch.Output?.Trim();
        if (branch.ExitCode == 0 && !string.IsNullOrWhiteSpace(branchName) && !string.Equals(branchName, "HEAD", StringComparison.OrdinalIgnoreCase))
            return branchName;

        var commit = RunGitCommandWithRetry(destination, new[] { "rev-parse", "--short", "HEAD" }, authHeader, timeoutSeconds, retry, retryDelayMs);
        return commit.ExitCode == 0 && !string.IsNullOrWhiteSpace(commit.Output)
            ? commit.Output.Trim()
            : null;
    }

    private static string? ResolveHeadCommit(string destination, string? authHeader, int timeoutSeconds, int retry, int retryDelayMs)
    {
        var commit = RunGitCommandWithRetry(destination, new[] { "rev-parse", "HEAD" }, authHeader, timeoutSeconds, retry, retryDelayMs);
        return commit.ExitCode == 0 && !string.IsNullOrWhiteSpace(commit.Output)
            ? commit.Output.Trim()
            : null;
    }

    private static (int ExitCode, string Output, string Error) RunGitCommandWithRetry(
        string workingDirectory,
        IReadOnlyList<string> args,
        string? authHeader,
        int timeoutSeconds,
        int retry,
        int retryDelayMs)
    {
        var attempts = Math.Max(1, retry + 1);
        (int ExitCode, string Output, string Error) last = (1, string.Empty, string.Empty);
        for (var attempt = 1; attempt <= attempts; attempt++)
        {
            last = RunGitCommand(workingDirectory, args, authHeader, timeoutSeconds);
            if (last.ExitCode == 0 || attempt >= attempts)
                break;

            if (retryDelayMs > 0)
                System.Threading.Thread.Sleep(retryDelayMs);
        }

        if (!string.IsNullOrWhiteSpace(authHeader) && IsGitAuthenticationFailure(last))
        {
            ClearGitAuthConfigForAnonymousRetry(workingDirectory, args);
            for (var attempt = 1; attempt <= attempts; attempt++)
            {
                last = RunGitCommand(workingDirectory, args, null, timeoutSeconds);
                if (last.ExitCode == 0 || attempt >= attempts)
                    return last;

                if (retryDelayMs > 0)
                    System.Threading.Thread.Sleep(retryDelayMs);
            }
        }

        return last;
    }

    internal static bool IsGitAuthenticationFailure((int ExitCode, string Output, string Error) result)
    {
        if (result.ExitCode == 0)
            return false;

        var message = string.Concat(result.Error, Environment.NewLine, result.Output);
        return message.Contains("Authentication failed", StringComparison.OrdinalIgnoreCase) ||
               message.Contains("Invalid username or token", StringComparison.OrdinalIgnoreCase) ||
               message.Contains("could not read Username", StringComparison.OrdinalIgnoreCase);
    }

    private static string? FirstGitFailureLine(params string[] candidates)
    {
        foreach (var candidate in candidates)
        {
            if (string.IsNullOrWhiteSpace(candidate))
                continue;

            using var reader = new StringReader(candidate);
            while (reader.ReadLine() is { } line)
            {
                var trimmed = line.Trim();
                if (string.IsNullOrWhiteSpace(trimmed) ||
                    trimmed.StartsWith("Cloning into ", StringComparison.OrdinalIgnoreCase))
                    continue;

                return trimmed;
            }
        }

        return WebPipelineRunner.FirstNonEmptyLine(candidates);
    }

    private static void ClearGitAuthConfigForAnonymousRetry(string workingDirectory, IReadOnlyList<string> args)
    {
        var targetDirectory = ResolveGitCommandWorkingDirectory(workingDirectory, args);
        ClearGitAuthConfigForDirectory(targetDirectory);
    }

    private static void ClearGitAuthConfigForDirectory(string targetDirectory)
    {
        foreach (var key in new[] { "http.extraHeader", "http.https://github.com/.extraheader" })
            _ = RunGitCommand(targetDirectory, new[] { "config", "--local", "--unset-all", key }, null, 30);
    }

    internal static string ResolveGitCommandWorkingDirectory(string workingDirectory, IReadOnlyList<string> args)
    {
        if (args.Count >= 2 && string.Equals(args[0], "-C", StringComparison.Ordinal))
            return args[1];

        return workingDirectory;
    }

    internal static (int ExitCode, string Output, string Error) RunGitCommand(
        string workingDirectory,
        IReadOnlyList<string> args,
        string? authHeader,
        int timeoutSeconds)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = "git",
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        startInfo.Environment["GIT_TERMINAL_PROMPT"] = "0";
        startInfo.Environment["GIT_CONFIG_GLOBAL"] = EnsureEmptyGitConfig();
        startInfo.Environment["GIT_CONFIG_NOSYSTEM"] = "1";

        if (!string.IsNullOrWhiteSpace(authHeader))
        {
            startInfo.ArgumentList.Add("-c");
            startInfo.ArgumentList.Add($"http.extraHeader=AUTHORIZATION: basic {authHeader}");
        }

        foreach (var arg in args)
        {
            if (!string.IsNullOrWhiteSpace(arg))
                startInfo.ArgumentList.Add(arg);
        }

        using var process = new Process { StartInfo = startInfo };
        var stdout = new StringBuilder();
        var stderr = new StringBuilder();

        process.OutputDataReceived += (_, e) =>
        {
            if (e.Data is not null)
                stdout.AppendLine(e.Data);
        };
        process.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is not null)
                stderr.AppendLine(e.Data);
        };

        try
        {
            process.Start();
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException($"git-sync failed to start git: {ex.Message}", ex);
        }

        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        var finished = process.WaitForExit(Math.Max(1, timeoutSeconds) * 1000);
        if (!finished)
        {
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch
            {
                // best-effort cleanup
            }

            throw new InvalidOperationException($"git-sync timed out after {timeoutSeconds}s.");
        }

        // Timed waits do not drain asynchronous output handlers before returning.
        process.WaitForExit();

        return (process.ExitCode, stdout.ToString().Trim(), stderr.ToString().Trim());
    }

    private static string EnsureEmptyGitConfig()
    {
        var path = Path.Combine(Path.GetTempPath(), "powerforge-empty-gitconfig");
        if (!File.Exists(path))
            File.WriteAllText(path, string.Empty);
        return path;
    }
}
