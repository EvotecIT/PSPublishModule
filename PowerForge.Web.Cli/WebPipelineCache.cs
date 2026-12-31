using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using PowerForge.Web;
using static PowerForge.Web.Cli.WebPipelineStepArgs;

namespace PowerForge.Web.Cli;

internal static partial class WebPipelineCache
{
    private const long MaxStateFileSizeBytes = 10 * 1024 * 1024;

    internal sealed class WebPipelineCacheState
    {
        public int Version { get; set; } = 1;
        public Dictionary<string, WebPipelineCacheEntry> Entries { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    }

    internal sealed class WebPipelineCacheEntry
    {
        public string Fingerprint { get; set; } = string.Empty;
        public string? OutputStamp { get; set; }
        public string? Message { get; set; }
    }

    private static bool IsCacheableTask(string task)
    {
        if (string.IsNullOrWhiteSpace(task))
            return false;

        // Tasks with external side-effects should not be cached.
        if (task.Equals("cloudflare", StringComparison.OrdinalIgnoreCase))
            return false;
        if (task.Equals("engine-lock", StringComparison.OrdinalIgnoreCase))
            return false;
        if (task.Equals("enginelock", StringComparison.OrdinalIgnoreCase))
            return false;
        if (task.Equals("github-artifacts-prune", StringComparison.OrdinalIgnoreCase))
            return false;
        if (task.Equals("github-artifacts", StringComparison.OrdinalIgnoreCase))
            return false;
        if (task.Equals("private-gallery-index", StringComparison.OrdinalIgnoreCase) ||
            task.Equals("private-gallery", StringComparison.OrdinalIgnoreCase))
            return false;
        if (task.Equals("indexnow", StringComparison.OrdinalIgnoreCase))
            return false;
        if (task.Equals("exec", StringComparison.OrdinalIgnoreCase))
            return false;
        // Explicit source paths live in a separate configuration; always observe their current bytes.
        if (task.Equals("docs-sync", StringComparison.OrdinalIgnoreCase))
            return false;
        // The guides come from a checkout another step refreshes.
        if (task.Equals("docs-import", StringComparison.OrdinalIgnoreCase))
            return false;
        // MSBuild owns transitive source/resource freshness and output validation.
        // A pipeline fingerprint of project paths cannot replace that graph.
        if (task.Equals("dotnet-build", StringComparison.OrdinalIgnoreCase) ||
            task.Equals("dotnet-publish", StringComparison.OrdinalIgnoreCase))
            return false;
        if (task.Equals("visual-story", StringComparison.OrdinalIgnoreCase) ||
            task.Equals("visualstory", StringComparison.OrdinalIgnoreCase))
            return false;
        if (task.Equals("hook", StringComparison.OrdinalIgnoreCase))
            return false;
        if (task.Equals("html-transform", StringComparison.OrdinalIgnoreCase))
            return false;
        if (task.Equals("data-transform", StringComparison.OrdinalIgnoreCase))
            return false;
        if (task.Equals("git-sync", StringComparison.OrdinalIgnoreCase))
            return false;
        if (task.Equals("sources-sync", StringComparison.OrdinalIgnoreCase))
            return false;
        if (task.Equals("wordpress-media-sync", StringComparison.OrdinalIgnoreCase))
            return false;
        if (task.Equals("wordpress-sync-media", StringComparison.OrdinalIgnoreCase))
            return false;
        if (task.Equals("sync-wordpress-media", StringComparison.OrdinalIgnoreCase))
            return false;
        if (task.Equals("wordpress-import-snapshot", StringComparison.OrdinalIgnoreCase))
            return false;
        if (task.Equals("wordpress-snapshot-import", StringComparison.OrdinalIgnoreCase))
            return false;
        if (task.Equals("import-wordpress-snapshot", StringComparison.OrdinalIgnoreCase))
            return false;
        if (task.Equals("wordpress-export-snapshot", StringComparison.OrdinalIgnoreCase))
            return false;
        if (task.Equals("wordpress-snapshot-export", StringComparison.OrdinalIgnoreCase))
            return false;
        if (task.Equals("export-wordpress-snapshot", StringComparison.OrdinalIgnoreCase))
            return false;

        return true;
    }

    internal static bool IsCacheableStep(string task, JsonElement step)
    {
        if (!IsCacheableTask(task))
            return false;
        if (task.Equals("build", StringComparison.OrdinalIgnoreCase) &&
            (GetBool(step, "syncSources") ?? GetBool(step, "sync-sources") ?? false))
            return false;
        // Publication eligibility changes with the clock even when every input byte is unchanged.
        if (task.Equals("sitemap", StringComparison.OrdinalIgnoreCase) && WebSitemapTask.IsSitemapNewsEnabled(step))
            return false;
        if (task.Equals("apidocs", StringComparison.OrdinalIgnoreCase) &&
            step.GetRawText().Contains("{revision}", StringComparison.OrdinalIgnoreCase))
            return false;

        if (task.Equals("release-hub", StringComparison.OrdinalIgnoreCase))
        {
            // Only explicit file input is deterministic. Auto and GitHub can fetch
            // newer releases without any local file changing.
            return string.Equals(GetString(step, "source"), "file", StringComparison.OrdinalIgnoreCase);
        }

        // A configured audit can check live owned domains even with unchanged local inputs.
        if ((task.Equals("audit", StringComparison.OrdinalIgnoreCase) || task.Equals("doctor", StringComparison.OrdinalIgnoreCase)) &&
            !string.IsNullOrWhiteSpace(GetString(step, "config")))
            return false;

        if (task.Equals("audit", StringComparison.OrdinalIgnoreCase) &&
            (GetBool(step, "checkAgentContentSecurity") ?? GetBool(step, "check-agent-content-security") ?? false))
        {
            // Owner catalogs have freshness windows and registry/DNS evidence is live.
            // A cache hit must never bypass those security checks.
            return false;
        }

        if (task.Equals("agent-ready", StringComparison.OrdinalIgnoreCase) ||
            task.Equals("agentready", StringComparison.OrdinalIgnoreCase))
        {
            var operation = (GetString(step, "operation") ?? "prepare").Trim();
            return operation.Equals("prepare", StringComparison.OrdinalIgnoreCase);
        }

        return true;
    }

    internal static WebPipelineCacheState LoadPipelineCache(string cachePath, WebConsoleLogger? logger)
    {
        try
        {
            if (!File.Exists(cachePath))
                return new WebPipelineCacheState();

            var fileInfo = new FileInfo(cachePath);
            if (fileInfo.Length > MaxStateFileSizeBytes)
            {
                logger?.Warn($"Pipeline cache file too large ({fileInfo.Length} bytes), ignoring cache.");
                return new WebPipelineCacheState();
            }

            using var stream = File.OpenRead(cachePath);
            var state = JsonSerializer.Deserialize<WebPipelineCacheState>(stream, new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true
            });
            return state ?? new WebPipelineCacheState();
        }
        catch (Exception ex)
        {
            logger?.Warn($"Pipeline cache load failed: {ex.Message}");
            return new WebPipelineCacheState();
        }
    }

    internal static void SavePipelineCache(string cachePath, WebPipelineCacheState state, WebConsoleLogger? logger)
    {
        try
        {
            var directory = Path.GetDirectoryName(cachePath);
            if (!string.IsNullOrWhiteSpace(directory))
                Directory.CreateDirectory(directory);
            var json = JsonSerializer.Serialize(state, PowerForgeJson.Report);
            WritePipelineTextAtomically(cachePath, json);
        }
        catch (Exception ex)
        {
            logger?.Warn($"Pipeline cache save failed: {ex.Message}");
        }
    }

    internal static void WritePipelineProfile(string profilePath, WebPipelineResult result, WebConsoleLogger? logger)
    {
        try
        {
            var directory = Path.GetDirectoryName(profilePath);
            if (!string.IsNullOrWhiteSpace(directory))
                Directory.CreateDirectory(directory);
            var json = JsonSerializer.Serialize(result, WebCliJson.Context.WebPipelineResult);
            WritePipelineTextAtomically(profilePath, json);
        }
        catch (Exception ex)
        {
            logger?.Warn($"Pipeline profile write failed: {ex.Message}");
        }
    }

    internal static void WritePipelineTextAtomically(string path, string content)
    {
        var directory = Path.GetDirectoryName(path);
        if (string.IsNullOrWhiteSpace(directory))
            throw new InvalidOperationException("Pipeline output path has no parent directory.");
        Directory.CreateDirectory(directory);
        var temporaryPath = Path.Combine(directory, "." + Path.GetFileName(path) + "." + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            File.WriteAllText(temporaryPath, content);
            File.Move(temporaryPath, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporaryPath))
                File.Delete(temporaryPath);
        }
    }
}
