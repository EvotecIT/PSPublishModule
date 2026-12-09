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
    private static string[] GetExpectedLinkAndWordPressStepOutputs(string task, JsonElement step, string baseDir)
    {
        switch (task)
        {
            case "apache-redirects":
            case "apache-redirect":
            {
                var outputs = new List<string>();
                outputs.AddRange(ResolveOutputCandidates(baseDir,
                    GetString(step, "out") ??
                    GetString(step, "output") ??
                    GetString(step, "outputPath") ??
                    GetString(step, "output-path") ??
                    GetString(step, "destination") ??
                    GetString(step, "dest") ??
                    "./deploy/apache/wordpress-redirects.conf"));
                outputs.AddRange(ResolveOutputCandidates(baseDir,
                    GetString(step, "summaryPath") ??
                    GetString(step, "summary-path")));
                outputs.AddRange(ResolveOutputCandidates(baseDir,
                    GetString(step, "reportPath") ??
                    GetString(step, "report-path")));
                outputs.AddRange(ResolveOutputCandidates(baseDir,
                    GetString(step, "duplicateReportPath") ??
                    GetString(step, "duplicate-report-path")));

                return outputs
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray();
            }
            case "links-validate":
            case "link-validate":
            case "links":
            {
                var outputs = new List<string>();
                outputs.AddRange(ResolveOutputCandidates(baseDir,
                    GetString(step, "summaryPath") ??
                    GetString(step, "summary-path")));
                outputs.AddRange(ResolveOutputCandidates(baseDir,
                    GetString(step, "reportPath") ??
                    GetString(step, "report-path")));
                outputs.AddRange(ResolveOutputCandidates(baseDir,
                    GetString(step, "duplicateReportPath") ??
                    GetString(step, "duplicate-report-path")));

                return outputs
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray();
            }
            case "links-export-apache":
            case "link-export-apache":
            case "links-export":
            {
                var configuredApacheOut = GetConfiguredLinkOutputPath(step, baseDir, static links => links.ApacheOut);
                var outputs = new List<string>();
                outputs.AddRange(ResolveOutputCandidates(baseDir,
                    GetString(step, "out") ??
                    GetString(step, "output") ??
                    GetString(step, "outputPath") ??
                    GetString(step, "output-path") ??
                    GetString(step, "apacheOut") ??
                    GetString(step, "apache-out") ??
                    configuredApacheOut ??
                    "./deploy/apache/link-service-redirects.conf"));
                outputs.AddRange(ResolveOutputCandidates(baseDir,
                    GetString(step, "summaryPath") ??
                    GetString(step, "summary-path")));
                outputs.AddRange(ResolveOutputCandidates(baseDir,
                    GetString(step, "reportPath") ??
                    GetString(step, "report-path")));
                outputs.AddRange(ResolveOutputCandidates(baseDir,
                    GetString(step, "duplicateReportPath") ??
                    GetString(step, "duplicate-report-path")));
                outputs.AddRange(ResolveOutputCandidates(baseDir,
                    GetString(step, "shortlinkMapOut") ??
                    GetString(step, "shortlink-map-out") ??
                    GetString(step, "shortlinkMapOutputPath") ??
                    GetString(step, "shortlink-map-output-path")));

                return outputs
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray();
            }
            case "links-import-wordpress":
            case "link-import-wordpress":
            case "links-import-pretty-links":
            case "links-import":
            {
                var configuredShortlinks = GetConfiguredLinkOutputPath(step, baseDir, static links => links.Shortlinks);
                var outputs = new List<string>();
                outputs.AddRange(ResolveOutputCandidates(baseDir,
                    GetString(step, "out") ??
                    GetString(step, "output") ??
                    GetString(step, "outputPath") ??
                    GetString(step, "output-path") ??
                    GetString(step, "shortlinks") ??
                    GetString(step, "shortlinksPath") ??
                    GetString(step, "shortlinks-path") ??
                    configuredShortlinks));
                outputs.AddRange(ResolveOutputCandidates(baseDir,
                    GetString(step, "summaryPath") ??
                    GetString(step, "summary-path")));

                return outputs
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray();
            }
            case "links-report-404":
            case "link-report-404":
            case "links-report":
            {
                var outputs = new List<string>();
                outputs.AddRange(ResolveOutputCandidates(baseDir,
                    GetString(step, "out") ??
                    GetString(step, "output") ??
                    GetString(step, "reportPath") ??
                    GetString(step, "report-path") ??
                    "./Build/link-reports/404-suggestions.json"));
                outputs.AddRange(ResolveOutputCandidates(baseDir,
                    GetString(step, "reviewCsv") ??
                    GetString(step, "review-csv") ??
                    GetString(step, "reviewCsvPath") ??
                    GetString(step, "review-csv-path") ??
                    GetString(step, "csvReport") ??
                    GetString(step, "csv-report")));

                return outputs
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray();
            }
            case "links-promote-404":
            case "link-promote-404":
            case "links-promote":
            {
                var configuredRedirects = GetConfiguredLinkOutputPath(step, baseDir, static links => links.Redirects);
                var outputs = new List<string>();
                outputs.AddRange(ResolveOutputCandidates(baseDir,
                    GetString(step, "out") ??
                    GetString(step, "output") ??
                    GetString(step, "outputPath") ??
                    GetString(step, "output-path") ??
                    GetString(step, "redirects") ??
                    GetString(step, "redirectsPath") ??
                    GetString(step, "redirects-path") ??
                    configuredRedirects));
                outputs.AddRange(ResolveOutputCandidates(baseDir,
                    GetString(step, "summaryPath") ??
                    GetString(step, "summary-path")));
                outputs.AddRange(ResolveOutputCandidates(baseDir,
                    GetString(step, "reviewCsv") ??
                    GetString(step, "review-csv") ??
                    GetString(step, "reviewCsvPath") ??
                    GetString(step, "review-csv-path") ??
                    GetString(step, "csvReport") ??
                    GetString(step, "csv-report")));

                return outputs
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray();
            }
            case "links-ignore-404":
            case "link-ignore-404":
            case "links-ignore":
            {
                var outputs = new List<string>();
                outputs.AddRange(ResolveOutputCandidates(baseDir,
                    GetString(step, "out") ??
                    GetString(step, "output") ??
                    GetString(step, "outputPath") ??
                    GetString(step, "output-path") ??
                    GetString(step, "ignored404") ??
                    GetString(step, "ignored-404") ??
                    GetString(step, "ignored404Path") ??
                    GetString(step, "ignored-404-path")));
                outputs.AddRange(ResolveOutputCandidates(baseDir,
                    GetString(step, "summaryPath") ??
                    GetString(step, "summary-path")));
                outputs.AddRange(ResolveOutputCandidates(baseDir,
                    GetString(step, "reviewCsv") ??
                    GetString(step, "review-csv") ??
                    GetString(step, "reviewCsvPath") ??
                    GetString(step, "review-csv-path") ??
                    GetString(step, "csvReport") ??
                    GetString(step, "csv-report")));

                return outputs
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray();
            }
            case "wordpress-normalize":
            case "wordpress-normalize-content":
            case "normalize-wordpress-content":
            {
                var outputs = new List<string>();
                outputs.AddRange(ResolveOutputCandidates(baseDir,
                    GetString(step, "summaryPath") ??
                    GetString(step, "summary-path") ??
                    "./Build/normalize-wordpress-last-run.json"));

                var targets = GetArrayOfStrings(step, "targets") ??
                              GetArrayOfStrings(step, "paths");
                if (targets is { Length: > 0 })
                {
                    foreach (var target in targets.Where(static value => !string.IsNullOrWhiteSpace(value)))
                        outputs.AddRange(ResolveOutputCandidates(baseDir, target));
                }
                else
                {
                    outputs.AddRange(ResolveOutputCandidates(baseDir, "./content/blog"));
                    outputs.AddRange(ResolveOutputCandidates(baseDir, "./content/pages"));
                }

                return outputs
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray();
            }
            case "wordpress-media-sync":
            case "wordpress-sync-media":
            case "sync-wordpress-media":
            {
                var outputs = new List<string>();
                outputs.AddRange(ResolveOutputCandidates(baseDir,
                    GetString(step, "summaryPath") ??
                    GetString(step, "summary-path") ??
                    "./Build/sync-wordpress-media-last-run.json"));

                var targets = GetArrayOfStrings(step, "targets") ??
                              GetArrayOfStrings(step, "paths");
                if (targets is { Length: > 0 })
                {
                    foreach (var target in targets.Where(static value => !string.IsNullOrWhiteSpace(value)))
                        outputs.AddRange(ResolveOutputCandidates(baseDir, target));
                }
                else
                {
                    outputs.AddRange(ResolveOutputCandidates(baseDir, "./content/blog"));
                    outputs.AddRange(ResolveOutputCandidates(baseDir, "./content/pages"));
                }

                outputs.AddRange(ResolveOutputCandidates(baseDir, "./static/wp-content/uploads"));

                return outputs
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray();
            }
            case "wordpress-import-snapshot":
            case "wordpress-snapshot-import":
            case "import-wordpress-snapshot":
            {
                var outputs = new List<string>();
                outputs.AddRange(ResolveOutputCandidates(baseDir,
                    GetString(step, "summaryPath") ??
                    GetString(step, "summary-path") ??
                    "./Build/import-wordpress-last-run.json"));
                outputs.AddRange(ResolveOutputCandidates(baseDir,
                    GetString(step, "redirectCsvPath") ??
                    GetString(step, "redirect-csv-path") ??
                    "./data/redirects/legacy-wordpress-generated.csv"));
                outputs.AddRange(ResolveOutputCandidates(baseDir, "./content/blog"));
                outputs.AddRange(ResolveOutputCandidates(baseDir, "./content/pages"));

                return outputs
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray();
            }
            case "wordpress-export-snapshot":
            case "wordpress-snapshot-export":
            case "export-wordpress-snapshot":
            {
                var outputs = new List<string>();
                outputs.AddRange(ResolveOutputCandidates(baseDir,
                    GetString(step, "out") ??
                    GetString(step, "output") ??
                    GetString(step, "outputPath") ??
                    GetString(step, "output-path") ??
                    GetString(step, "destination") ??
                    GetString(step, "dest") ??
                    GetString(step, "path")));
                outputs.AddRange(ResolveOutputCandidates(baseDir,
                    GetString(step, "manifestPath") ??
                    GetString(step, "manifest-path")));
                outputs.AddRange(ResolveOutputCandidates(baseDir,
                    GetString(step, "summaryPath") ??
                    GetString(step, "summary-path")));

                return outputs
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray();
            }
            default:
                try
                {
                    // Preserve output integrity for new file-producing tasks that
                    // declare an explicit conventional output path.
                    return ResolveOutputCandidates(baseDir, GetString(step, "out") ?? GetString(step, "output"));
                }
                catch
                {
                    // Execution owns the error for an invalid output path.
                    return Array.Empty<string>();
                }
        }
    }

    private static string? GetConfiguredLinkOutputPath(
        JsonElement step,
        string baseDir,
        Func<LinkServiceSpec, string?> selectPath)
    {
        try
        {
            var loaded = WebPipelineRunner.LoadLinksSpec(step, baseDir);
            if (loaded.Spec is null)
                return null;
            return ResolvePath(loaded.BaseDir ?? baseDir, selectPath(loaded.Spec));
        }
        catch
        {
            // Expected-output discovery must not bypass the task's normal
            // failure result for a missing or malformed links configuration.
            return null;
        }
    }
}
