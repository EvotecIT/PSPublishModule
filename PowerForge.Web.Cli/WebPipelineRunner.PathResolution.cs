using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using PowerForge.Web;
using static PowerForge.Web.Cli.WebPipelineStepArgs;

namespace PowerForge.Web.Cli;

internal static partial class WebPipelineRunner
{
    private static string[] ResolveOutputCandidates(string baseDir, string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return Array.Empty<string>();
        if (IsExternalUri(value))
            return Array.Empty<string>();
        var resolved = ResolvePath(baseDir, value);
        if (string.IsNullOrWhiteSpace(resolved))
            return Array.Empty<string>();
        return new[] { Path.GetFullPath(resolved) };
    }

    private static bool AreExpectedOutputsPresent(string[] outputs)
    {
        if (outputs.Length == 0)
            return true;

        foreach (var output in outputs)
        {
            if (File.Exists(output))
                continue;
            if (Directory.Exists(output))
                continue;
            return false;
        }

        return true;
    }

    private static void TryResolveApiFragmentsFromTheme(string siteConfigPath, ref string? head, ref string? header, ref string? footer)
    {
        if (string.IsNullOrWhiteSpace(siteConfigPath))
            return;

        try
        {
            var (spec, specPath) = WebSiteSpecLoader.LoadWithPath(siteConfigPath, WebCliJson.Options);
            if (string.IsNullOrWhiteSpace(spec.DefaultTheme))
                return;

            var plan = WebSitePlanner.Plan(spec, specPath, WebCliJson.Options);
            var themesRoot = string.IsNullOrWhiteSpace(plan.ThemesRoot)
                ? Path.Combine(plan.RootPath, "themes")
                : plan.ThemesRoot;
            var themeRoot = Path.Combine(themesRoot, spec.DefaultTheme);
            if (!Directory.Exists(themeRoot))
                return;

            var loader = new ThemeLoader();
            var manifest = loader.Load(themeRoot, themesRoot);
            if (manifest is null)
                return;

            if (string.IsNullOrWhiteSpace(head))
            {
                var candidate = loader.ResolvePartialPath(themeRoot, manifest, "api-head");
                if (!string.IsNullOrWhiteSpace(candidate) && File.Exists(candidate))
                    head = candidate;
            }

            if (string.IsNullOrWhiteSpace(header))
            {
                var candidate = loader.ResolvePartialPath(themeRoot, manifest, "api-header");
                if (!string.IsNullOrWhiteSpace(candidate) && File.Exists(candidate))
                    header = candidate;
                else
                {
                    candidate = loader.ResolvePartialPath(themeRoot, manifest, "header");
                    if (!string.IsNullOrWhiteSpace(candidate) && File.Exists(candidate))
                        header = candidate;
                }
            }

            if (string.IsNullOrWhiteSpace(footer))
            {
                var candidate = loader.ResolvePartialPath(themeRoot, manifest, "api-footer");
                if (!string.IsNullOrWhiteSpace(candidate) && File.Exists(candidate))
                    footer = candidate;
                else
                {
                    candidate = loader.ResolvePartialPath(themeRoot, manifest, "footer");
                    if (!string.IsNullOrWhiteSpace(candidate) && File.Exists(candidate))
                        footer = candidate;
                }
            }
        }
        catch
        {
            // best-effort
        }
    }

    private static void TryResolveApiSuiteFragmentsFromTheme(string siteConfigPath, ref string? head, ref string? header, ref string? footer)
    {
        if (string.IsNullOrWhiteSpace(siteConfigPath))
            return;

        try
        {
            var (spec, specPath) = WebSiteSpecLoader.LoadWithPath(siteConfigPath, WebCliJson.Options);
            if (string.IsNullOrWhiteSpace(spec.DefaultTheme))
                return;

            var plan = WebSitePlanner.Plan(spec, specPath, WebCliJson.Options);
            var themesRoot = string.IsNullOrWhiteSpace(plan.ThemesRoot)
                ? Path.Combine(plan.RootPath, "themes")
                : plan.ThemesRoot;
            var themeRoot = Path.Combine(themesRoot, spec.DefaultTheme);
            if (!Directory.Exists(themeRoot))
                return;

            var loader = new ThemeLoader();
            var manifest = loader.Load(themeRoot, themesRoot);
            if (manifest is null)
                return;

            if (string.IsNullOrWhiteSpace(head))
            {
                var candidate = loader.ResolvePartialPath(themeRoot, manifest, "api-head");
                if (!string.IsNullOrWhiteSpace(candidate) && File.Exists(candidate))
                    head = candidate;
            }

            if (string.IsNullOrWhiteSpace(header))
            {
                foreach (var partialName in new[] { "api-suite-header", "api-header" })
                {
                    var candidate = loader.ResolvePartialPath(themeRoot, manifest, partialName);
                    if (string.IsNullOrWhiteSpace(candidate) || !File.Exists(candidate))
                        continue;

                    header = candidate;
                    break;
                }
            }

            if (string.IsNullOrWhiteSpace(footer))
            {
                foreach (var partialName in new[] { "api-suite-footer", "api-footer" })
                {
                    var candidate = loader.ResolvePartialPath(themeRoot, manifest, partialName);
                    if (string.IsNullOrWhiteSpace(candidate) || !File.Exists(candidate))
                        continue;

                    footer = candidate;
                    break;
                }
            }
        }
        catch
        {
            // best-effort
        }
    }

    private static string[] BuildIgnoreNavPatternsForPipeline(List<string> userPatterns, bool useDefaults)
    {
        if (!useDefaults)
            return userPatterns.Where(p => !string.IsNullOrWhiteSpace(p)).ToArray();

        var defaults = new WebAuditOptions().IgnoreNavFor;
        if (userPatterns.Count == 0)
            return defaults;

        return defaults.Concat(userPatterns)
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static string[] BuildIgnoreMediaPatternsForPipeline(List<string> userPatterns, bool useDefaults)
    {
        if (!useDefaults)
            return userPatterns.Where(p => !string.IsNullOrWhiteSpace(p)).ToArray();

        var defaults = new WebAuditOptions().IgnoreMediaFor;
        if (userPatterns.Count == 0)
            return defaults;

        return defaults.Concat(userPatterns)
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static string? ResolveSummaryPathForPipeline(bool summaryEnabled, string? summaryPath)
    {
        if (!summaryEnabled && string.IsNullOrWhiteSpace(summaryPath))
            return null;

        return string.IsNullOrWhiteSpace(summaryPath) ? "audit-summary.json" : summaryPath;
    }

    private static string? ResolveSarifPathForPipeline(bool sarifEnabled, string? sarifPath)
    {
        if (!sarifEnabled && string.IsNullOrWhiteSpace(sarifPath))
            return null;

        return string.IsNullOrWhiteSpace(sarifPath) ? "audit.sarif.json" : sarifPath;
    }

    private static WebAuditNavProfile[] LoadAuditNavProfilesForPipeline(string baseDir, string? navProfilesPath)
    {
        if (string.IsNullOrWhiteSpace(navProfilesPath))
            return Array.Empty<WebAuditNavProfile>();

        var resolvedPath = ResolvePath(baseDir, navProfilesPath);
        if (string.IsNullOrWhiteSpace(resolvedPath) || !File.Exists(resolvedPath))
            throw new FileNotFoundException($"Nav profile file not found: {navProfilesPath}", resolvedPath ?? navProfilesPath);

        using var stream = File.OpenRead(resolvedPath);
        var profiles = JsonSerializer.Deserialize(stream, WebCliJson.Context.WebAuditNavProfileArray)
                       ?? Array.Empty<WebAuditNavProfile>();
        return profiles
            .Where(profile => !string.IsNullOrWhiteSpace(profile.Match))
            .ToArray();
    }

    private static WebAuditMediaProfile[] LoadAuditMediaProfilesForPipeline(string baseDir, string? mediaProfilesPath)
    {
        if (string.IsNullOrWhiteSpace(mediaProfilesPath))
            return Array.Empty<WebAuditMediaProfile>();

        var resolvedPath = ResolvePath(baseDir, mediaProfilesPath);
        if (string.IsNullOrWhiteSpace(resolvedPath) || !File.Exists(resolvedPath))
            throw new FileNotFoundException($"Media profile file not found: {mediaProfilesPath}", resolvedPath ?? mediaProfilesPath);

        using var stream = File.OpenRead(resolvedPath);
        var profiles = JsonSerializer.Deserialize(stream, WebCliJson.Context.WebAuditMediaProfileArray)
                       ?? Array.Empty<WebAuditMediaProfile>();
        return profiles
            .Where(profile => !string.IsNullOrWhiteSpace(profile.Match))
            .ToArray();
    }
}
