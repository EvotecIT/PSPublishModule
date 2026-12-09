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
    internal static string? ResolveGitSyncManifestPath(JsonElement step, string baseDir)
    {
        var writeManifest = GetBool(step, "writeManifest") ?? GetBool(step, "write-manifest") ?? false;
        var manifestPath = GetString(step, "manifestPath") ?? GetString(step, "manifest-path") ?? GetString(step, "manifest");
        if (!writeManifest && string.IsNullOrWhiteSpace(manifestPath))
            return null;

        var effectivePath = string.IsNullOrWhiteSpace(manifestPath)
            ? Path.Combine(".powerforge", "git-sync-manifest.json")
            : manifestPath!;
        var resolved = ResolvePath(baseDir, effectivePath);
        return string.IsNullOrWhiteSpace(resolved)
            ? null
            : Path.GetFullPath(resolved);
    }

    private static void WriteGitSyncManifest(string path, IReadOnlyList<GitSyncManifestEntry> entries)
    {
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(directory))
            Directory.CreateDirectory(directory);

        var payloadEntries = new List<object>();
        foreach (var entry in entries)
        {
            payloadEntries.Add(new
            {
                repoInput = entry.RepoInput,
                repoBaseUrl = entry.RepoBaseUrl,
                repo = entry.Repo,
                destination = entry.Destination,
                authType = entry.AuthType,
                requestedRef = entry.RequestedReference,
                resolvedRef = entry.ResolvedReference
            });
        }

        var payload = new
        {
            generatedAtUtc = DateTime.UtcNow.ToString("O"),
            entries = payloadEntries
        };
        var json = JsonSerializer.Serialize(payload, PowerForgeJson.Report);
        File.WriteAllText(path, json);
    }

    internal static string NormalizeGitLockMode(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return "off";

        var normalized = value.Trim().ToLowerInvariant();
        return normalized switch
        {
            "off" or "none" or "disabled" => "off",
            "verify" or "check" => "verify",
            "update" or "write" => "update",
            _ => throw new InvalidOperationException($"git-sync has unsupported lockMode '{value}'. Supported values: off, verify, update.")
        };
    }

    internal static string? ResolveGitSyncLockPath(JsonElement step, string baseDir, string lockMode)
    {
        var lockPath = GetString(step, "lockPath") ?? GetString(step, "lock-path") ?? GetString(step, "lock");
        if (string.IsNullOrWhiteSpace(lockPath))
        {
            if (lockMode == "off")
                return null;
            lockPath = Path.Combine(".powerforge", "git-sync-lock.json");
        }

        var resolved = ResolvePath(baseDir, lockPath);
        return string.IsNullOrWhiteSpace(resolved)
            ? null
            : Path.GetFullPath(resolved);
    }

    private static Dictionary<string, GitSyncLockEntry> LoadGitSyncLock(string lockPath, string baseDir)
    {
        if (string.IsNullOrWhiteSpace(lockPath) || !File.Exists(lockPath))
            throw new InvalidOperationException($"git-sync verify mode requires lock file: {lockPath}");

        using var doc = JsonDocument.Parse(File.ReadAllText(lockPath));
        if (!doc.RootElement.TryGetProperty("entries", out var entries) || entries.ValueKind != JsonValueKind.Array)
            throw new InvalidOperationException($"git-sync lock file is invalid: {lockPath}");

        var result = new Dictionary<string, GitSyncLockEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in entries.EnumerateArray())
        {
            if (entry.ValueKind != JsonValueKind.Object)
                continue;
            var destination = entry.TryGetProperty("destination", out var destElement) && destElement.ValueKind == JsonValueKind.String
                ? destElement.GetString()
                : null;
            var commit = entry.TryGetProperty("commit", out var commitElement) && commitElement.ValueKind == JsonValueKind.String
                ? commitElement.GetString()
                : null;
            if (string.IsNullOrWhiteSpace(destination) || string.IsNullOrWhiteSpace(commit))
                continue;

            var resolvedDestination = Path.IsPathRooted(destination)
                ? destination
                : ResolvePath(baseDir, destination);
            if (string.IsNullOrWhiteSpace(resolvedDestination))
                throw new InvalidOperationException($"git-sync lock file entry has invalid destination '{destination}': {lockPath}");

            var key = Path.GetFullPath(resolvedDestination);
            result[key] = new GitSyncLockEntry
            {
                RepoInput = entry.TryGetProperty("repoInput", out var repoInputElement) && repoInputElement.ValueKind == JsonValueKind.String
                    ? repoInputElement.GetString()
                    : null,
                Repo = entry.TryGetProperty("repo", out var repoElement) && repoElement.ValueKind == JsonValueKind.String
                    ? repoElement.GetString()
                    : null,
                // Keep the original lock value so update mode can preserve portable relative destinations.
                Destination = destination,
                Commit = commit.Trim()
            };
        }

        return result;
    }

    private static string ResolveLockedCommit(IReadOnlyDictionary<string, GitSyncLockEntry> lockEntries, GitSyncRequest request, int index)
    {
        var key = Path.GetFullPath(request.DestinationFull);
        if (!lockEntries.TryGetValue(key, out var entry) || string.IsNullOrWhiteSpace(entry.Commit))
            throw new InvalidOperationException($"git-sync verify mode: repos[{index}] is missing lock entry for destination '{request.DestinationFull}'.");
        return entry.Commit;
    }

    private static void WriteGitSyncLock(string lockPath, IReadOnlyList<GitSyncLockEntry> entries)
    {
        var directory = Path.GetDirectoryName(lockPath);
        if (!string.IsNullOrWhiteSpace(directory))
            Directory.CreateDirectory(directory);

        var payloadEntries = new List<object>();
        foreach (var entry in entries)
        {
            payloadEntries.Add(new
            {
                repoInput = entry.RepoInput,
                repo = entry.Repo,
                destination = entry.Destination,
                commit = entry.Commit
            });
        }

        var payload = new
        {
            generatedAtUtc = DateTime.UtcNow.ToString("O"),
            entries = payloadEntries
        };

        var json = JsonSerializer.Serialize(payload, PowerForgeJson.Report);
        File.WriteAllText(lockPath, json);
    }
}
