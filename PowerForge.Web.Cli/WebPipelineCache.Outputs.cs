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
    internal static string[] GetExpectedStepOutputs(string task, JsonElement step, string baseDir, string lastBuildOutPath)
    {
        switch (task)
        {
            case "build":
                return ResolveOutputCandidates(baseDir, GetString(step, "out") ?? GetString(step, "output"));
            case "nav-export":
            {
                var configuredOut = GetString(step, "out") ?? GetString(step, "output");
                try
                {
                    if (!string.IsNullOrWhiteSpace(configuredOut))
                        return ResolveOutputCandidates(baseDir, configuredOut);
                    var config = ResolvePath(baseDir, GetString(step, "config"));
                    if (string.IsNullOrWhiteSpace(config))
                        return Array.Empty<string>();
                    var (spec, specPath) = WebSiteSpecLoader.LoadWithPath(config, WebCliJson.Options);
                    var plan = WebSitePlanner.Plan(spec, specPath, WebCliJson.Options);
                    return new[] { WebCliHelpers.GetDefaultNavExportOutputPath(spec, plan.RootPath) };
                }
                catch
                {
                    // Invalid configuration is reported by task execution.
                    return Array.Empty<string>();
                }
            }
            case "apidocs":
            {
                var outputs = new List<string>();
                outputs.AddRange(ResolveOutputCandidates(baseDir, GetString(step, "out") ?? GetString(step, "output")));

                var inputs = GetArrayOfObjects(step, "inputs") ?? GetArrayOfObjects(step, "entries");
                if (inputs is { Length: > 0 })
                {
                    foreach (var input in inputs)
                        outputs.AddRange(ResolveOutputCandidates(baseDir, GetString(input, "out") ?? GetString(input, "output")));
                }

                return outputs
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray();
            }
            case "project-apidocs":
            case "project-apidoc":
            case "project-api-docs":
            {
                var outputs = new List<string>();
                var siteRoot = ResolvePath(baseDir,
                    GetString(step, "siteRoot") ??
                    GetString(step, "site-root") ??
                    GetString(step, "siteOut") ??
                    GetString(step, "site-out"));
                var outRoot = ResolvePath(baseDir,
                    GetString(step, "outRoot") ??
                    GetString(step, "out-root") ??
                    GetString(step, "projectsOut") ??
                    GetString(step, "projects-out"));
                if (!string.IsNullOrWhiteSpace(outRoot))
                {
                    outputs.AddRange(ResolveOutputCandidates(baseDir, outRoot));
                }
                else if (!string.IsNullOrWhiteSpace(siteRoot))
                {
                    outputs.AddRange(ResolveOutputCandidates(baseDir, Path.Combine(siteRoot, "projects")));
                }

                outputs.AddRange(ResolveOutputCandidates(baseDir,
                    GetString(step, "summaryPath") ??
                    GetString(step, "summary-path") ??
                    "./Build/project-apidocs-last-run.json"));

                return outputs
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray();
            }
            case "dotnet-publish":
                return ResolveOutputCandidates(baseDir, GetString(step, "out") ?? GetString(step, "output"));
            case "overlay":
                return ResolveOutputCandidates(baseDir, GetString(step, "destination") ?? GetString(step, "dest"));
            case "route-fallbacks":
            case "routefallbacks":
            case "templated-routes":
                return GetExpectedRouteFallbackOutputs(baseDir, step);
            case "html-transform":
            {
                var outputs = new List<string>();
                outputs.AddRange(ResolveOutputCandidates(baseDir, GetString(step, "siteRoot") ?? GetString(step, "site-root")));
                outputs.AddRange(ResolveOutputCandidates(baseDir, GetString(step, "reportPath") ?? GetString(step, "report-path")));
                return outputs
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray();
            }
            case "data-transform":
            {
                var outputs = new List<string>();
                outputs.AddRange(ResolveOutputCandidates(baseDir,
                    GetString(step, "out") ??
                    GetString(step, "output") ??
                    GetString(step, "outputPath") ??
                    GetString(step, "output-path") ??
                    GetString(step, "destination") ??
                    GetString(step, "dest")));
                outputs.AddRange(ResolveOutputCandidates(baseDir, GetString(step, "reportPath") ?? GetString(step, "report-path")));
                return outputs
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray();
            }
            case "model-transform":
            {
                var outputs = new List<string>();
                outputs.AddRange(ResolveOutputCandidates(baseDir,
                    GetString(step, "out") ??
                    GetString(step, "output") ??
                    GetString(step, "outputPath") ??
                    GetString(step, "output-path") ??
                    GetString(step, "destination") ??
                    GetString(step, "dest")));
                outputs.AddRange(ResolveOutputCandidates(baseDir, GetString(step, "reportPath") ?? GetString(step, "report-path")));
                return outputs
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray();
            }
            case "git-sync":
            {
                var outputs = new List<string>();
                outputs.AddRange(ResolveOutputCandidates(baseDir, GetString(step, "destination") ?? GetString(step, "dest") ?? GetString(step, "path")));

                var repos = GetArrayOfObjects(step, "repos") ?? GetArrayOfObjects(step, "repositories");
                if (repos is { Length: > 0 })
                {
                    foreach (var repo in repos)
                        outputs.AddRange(ResolveOutputCandidates(baseDir, GetString(repo, "destination") ?? GetString(repo, "dest") ?? GetString(repo, "path")));
                }

                var manifestPath = WebPipelineRunner.ResolveGitSyncManifestPath(step, baseDir);
                if (!string.IsNullOrWhiteSpace(manifestPath))
                    outputs.Add(manifestPath);
                var lockMode = WebPipelineRunner.NormalizeGitLockMode(GetString(step, "lockMode") ?? GetString(step, "lock-mode"));
                var lockPath = WebPipelineRunner.ResolveGitSyncLockPath(step, baseDir, lockMode);
                if (!string.IsNullOrWhiteSpace(lockPath))
                    outputs.Add(lockPath);

                return outputs
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray();
            }
            case "hosting":
            {
                var siteRoot = ResolvePath(baseDir, GetString(step, "siteRoot") ?? GetString(step, "site-root"));
                if (string.IsNullOrWhiteSpace(siteRoot))
                    return Array.Empty<string>();

                var outputs = new List<string> { Path.GetFullPath(siteRoot) };
                string[] targets;
                try
                {
                    targets = WebPipelineRunner.ResolveHostingTargets(step);
                }
                catch
                {
                    targets = WebPipelineRunner.HostingTargetsAll;
                }

                foreach (var target in targets)
                {
                    var file = WebPipelineRunner.ResolveHostingFileName(target);
                    if (string.IsNullOrWhiteSpace(file))
                        continue;
                    outputs.Add(Path.GetFullPath(Path.Combine(siteRoot, file)));
                }

                return outputs
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray();
            }
            case "changelog":
                return ResolveOutputCandidates(baseDir, GetString(step, "out") ?? GetString(step, "output"));
            case "release-hub":
                return ResolveOutputCandidates(baseDir, GetString(step, "out") ?? GetString(step, "output"));
            case "version-hub":
                return ResolveOutputCandidates(baseDir, GetString(step, "out") ?? GetString(step, "output"));
            case "compat-matrix":
            {
                var outputs = new List<string>();
                outputs.AddRange(ResolveOutputCandidates(baseDir, GetString(step, "out") ?? GetString(step, "output")));
                outputs.AddRange(ResolveOutputCandidates(baseDir,
                    GetString(step, "markdownOut") ??
                    GetString(step, "markdown-out") ??
                    GetString(step, "markdownOutput") ??
                    GetString(step, "markdown-output")));
                return outputs
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray();
            }
            case "xref-merge":
                return ResolveOutputCandidates(baseDir, GetString(step, "out") ?? GetString(step, "output"));
            case "package-hub":
                return ResolveOutputCandidates(baseDir, GetString(step, "out") ?? GetString(step, "output"));
            case "portal-docs-index":
            case "portal-docs":
            case "company-portal-docs":
            {
                var outRoot = ResolvePath(baseDir,
                    GetString(step, "out") ??
                    GetString(step, "output") ??
                    GetString(step, "outputDirectory") ??
                    GetString(step, "output-directory") ??
                    "./data/portal");
                return string.IsNullOrWhiteSpace(outRoot)
                    ? Array.Empty<string>()
                    : new[]
                    {
                        Path.Combine(outRoot, "docs.json"),
                        Path.Combine(outRoot, "search.json")
                    };
            }
            case "portal-module-pages":
            case "private-gallery-pages":
            case "company-portal-module-pages":
            {
                var outRoot = ResolvePath(baseDir,
                    GetString(step, "out") ??
                    GetString(step, "output") ??
                    GetString(step, "outputDirectory") ??
                    GetString(step, "output-directory") ??
                    "./content/generated/modules");
                return string.IsNullOrWhiteSpace(outRoot)
                    ? Array.Empty<string>()
                    : new[] { outRoot };
            }
            case "llms":
            {
                var siteRoot = ResolvePath(baseDir, GetString(step, "siteRoot") ?? GetString(step, "site-root"));
                if (string.IsNullOrWhiteSpace(siteRoot))
                    return Array.Empty<string>();
                return new[]
                {
                    Path.Combine(siteRoot, "llms.txt"),
                    Path.Combine(siteRoot, "llms.json"),
                    Path.Combine(siteRoot, "llms-full.txt")
                };
            }
            case "sitemap":
            {
                var siteRoot = ResolvePath(baseDir, GetString(step, "siteRoot") ?? GetString(step, "site-root"));
                if (string.IsNullOrWhiteSpace(siteRoot)) siteRoot = lastBuildOutPath;
                var outPath = ResolvePath(baseDir, GetString(step, "out") ?? GetString(step, "output"));
                if (string.IsNullOrWhiteSpace(outPath) && !string.IsNullOrWhiteSpace(siteRoot))
                    outPath = Path.Combine(siteRoot, "sitemap.xml");
                var outputs = new List<string>();
                outputs.AddRange(ResolveOutputCandidates(baseDir, outPath));
                var xmlOutputs = new List<string>(outputs);

                var htmlEnabled = GetBool(step, "html") ?? false;
                var htmlOutput = ResolvePath(baseDir,
                    GetString(step, "htmlOutput") ??
                    GetString(step, "htmlOut") ??
                    GetString(step, "html-out"));
                if (htmlEnabled || !string.IsNullOrWhiteSpace(htmlOutput))
                {
                    if (string.IsNullOrWhiteSpace(htmlOutput) && !string.IsNullOrWhiteSpace(siteRoot))
                        htmlOutput = Path.Combine(siteRoot, "sitemap", "index.html");
                    outputs.AddRange(ResolveOutputCandidates(baseDir, htmlOutput));
                }

                var jsonEnabled = GetBool(step, "json") ?? htmlEnabled;
                var jsonOutput = ResolvePath(baseDir,
                    GetString(step, "jsonOutput") ??
                    GetString(step, "jsonOut") ??
                    GetString(step, "json-output") ??
                    GetString(step, "json-out"));
                if (jsonEnabled || !string.IsNullOrWhiteSpace(jsonOutput))
                {
                    if (string.IsNullOrWhiteSpace(jsonOutput) && !string.IsNullOrWhiteSpace(siteRoot))
                        jsonOutput = Path.Combine(siteRoot, "sitemap", "index.json");
                    outputs.AddRange(ResolveOutputCandidates(baseDir, jsonOutput));
                }

                var newsOutput = ResolvePath(baseDir,
                    GetString(step, "newsOutput") ??
                    GetString(step, "newsOut") ??
                    GetString(step, "news-output") ??
                    GetString(step, "news-out"));
                var newsEnabled = WebPipelineRunner.IsSitemapNewsEnabled(step);
                if (newsEnabled)
                {
                    if (string.IsNullOrWhiteSpace(newsOutput) && !string.IsNullOrWhiteSpace(siteRoot))
                        newsOutput = Path.Combine(siteRoot, "sitemap-news.xml");
                    outputs.AddRange(ResolveOutputCandidates(baseDir, newsOutput));
                    xmlOutputs.AddRange(ResolveOutputCandidates(baseDir, newsOutput));
                }

                var imageOutput = ResolvePath(baseDir,
                    GetString(step, "imageOutput") ??
                    GetString(step, "imageOut") ??
                    GetString(step, "image-output") ??
                    GetString(step, "image-out"));
                var imageEnabled = !string.IsNullOrWhiteSpace(imageOutput) ||
                                   (GetArrayOfStrings(step, "imagePaths")?.Length ?? 0) > 0 ||
                                   (GetArrayOfStrings(step, "image-paths")?.Length ?? 0) > 0;
                if (imageEnabled)
                {
                    if (string.IsNullOrWhiteSpace(imageOutput) && !string.IsNullOrWhiteSpace(siteRoot))
                        imageOutput = Path.Combine(siteRoot, "sitemap-images.xml");
                    outputs.AddRange(ResolveOutputCandidates(baseDir, imageOutput));
                    xmlOutputs.AddRange(ResolveOutputCandidates(baseDir, imageOutput));
                }

                var videoOutput = ResolvePath(baseDir,
                    GetString(step, "videoOutput") ??
                    GetString(step, "videoOut") ??
                    GetString(step, "video-output") ??
                    GetString(step, "video-out"));
                var videoEnabled = !string.IsNullOrWhiteSpace(videoOutput) ||
                                   (GetArrayOfStrings(step, "videoPaths")?.Length ?? 0) > 0 ||
                                   (GetArrayOfStrings(step, "video-paths")?.Length ?? 0) > 0;
                if (videoEnabled)
                {
                    if (string.IsNullOrWhiteSpace(videoOutput) && !string.IsNullOrWhiteSpace(siteRoot))
                        videoOutput = Path.Combine(siteRoot, "sitemap-videos.xml");
                    outputs.AddRange(ResolveOutputCandidates(baseDir, videoOutput));
                    xmlOutputs.AddRange(ResolveOutputCandidates(baseDir, videoOutput));
                }

                var indexOutput = ResolvePath(baseDir,
                    GetString(step, "sitemapIndex") ??
                    GetString(step, "sitemap-index") ??
                    GetString(step, "indexOut") ??
                    GetString(step, "index-out"));
                if (!string.IsNullOrWhiteSpace(indexOutput))
                {
                    outputs.AddRange(ResolveOutputCandidates(baseDir, indexOutput));
                    xmlOutputs.AddRange(ResolveOutputCandidates(baseDir, indexOutput));
                }
                var baseUrl = GetString(step, "baseUrl") ?? GetString(step, "base-url");
                try
                {
                    var config = ResolvePath(baseDir, GetString(step, "config"));
                    if (string.IsNullOrWhiteSpace(baseUrl) && !string.IsNullOrWhiteSpace(config) && File.Exists(config))
                        baseUrl = WebPipelineRunner.ResolveSitemapBaseUrl(WebSiteSpecLoader.LoadWithPath(config).Spec,
                            GetString(step, "language") ?? GetString(step, "lang"));
                    foreach (var xml in xmlOutputs.Where(File.Exists))
                        outputs.AddRange(WebLocalSitemapReader.Read(xml, baseUrl, siteRoot, allowMissing: true).InputPaths);
                }
                catch (Exception error) when (error is IOException or InvalidOperationException or System.Xml.XmlException or JsonException)
                {
                    // Changed/corrupt endpoints invalidate the stored output stamp; execution reports input errors.
                }

                return outputs
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray();
            }
            case "agent-ready":
            case "agentready":
                return GetExpectedAgentReadyPrepareOutputs(step, baseDir, lastBuildOutPath);
            case "optimize":
            {
                var outputs = new List<string>();
                var siteRoot = ResolvePath(baseDir, GetString(step, "siteRoot") ?? GetString(step, "site-root"));
                var reportPath = GetString(step, "reportPath") ?? GetString(step, "report-path");
                var hashManifest = GetString(step, "hashManifest") ?? GetString(step, "hash-manifest");
                var cacheHeaders = GetBool(step, "cacheHeaders") ?? GetBool(step, "headers") ?? false;
                var cacheHeadersOut = GetString(step, "cacheHeadersOut") ?? GetString(step, "headersOut") ?? GetString(step, "headers-out");

                if (!string.IsNullOrWhiteSpace(siteRoot))
                {
                    if (!string.IsNullOrWhiteSpace(reportPath))
                        outputs.AddRange(ResolveOutputCandidates(siteRoot, reportPath));
                    if (!string.IsNullOrWhiteSpace(hashManifest))
                        outputs.AddRange(ResolveOutputCandidates(siteRoot, hashManifest));
                    if (cacheHeaders)
                    {
                        var headersPath = string.IsNullOrWhiteSpace(cacheHeadersOut) ? "_headers" : cacheHeadersOut;
                        outputs.AddRange(ResolveOutputCandidates(siteRoot, headersPath));
                    }
                }

                return outputs
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray();
            }
            case "audit":
            {
                var outputs = new List<string>();
                var summaryEnabled = GetBool(step, "summary") ?? false;
                var summaryPath = GetString(step, "summaryPath");
                var siteRoot = ResolvePath(baseDir, GetString(step, "siteRoot") ?? GetString(step, "site-root"));
                if (summaryEnabled || !string.IsNullOrWhiteSpace(summaryPath))
                {
                    if (string.IsNullOrWhiteSpace(summaryPath))
                        summaryPath = "audit-summary.json";
                    if (!string.IsNullOrWhiteSpace(siteRoot) && !Path.IsPathRooted(summaryPath))
                        summaryPath = Path.Combine(siteRoot, summaryPath);
                    outputs.AddRange(ResolveOutputCandidates(baseDir, summaryPath));
                }

                var sarifEnabled = GetBool(step, "sarif") ?? false;
                var sarifPath = GetString(step, "sarifPath") ?? GetString(step, "sarif-path");
                if (sarifEnabled || !string.IsNullOrWhiteSpace(sarifPath))
                {
                    if (string.IsNullOrWhiteSpace(sarifPath))
                        sarifPath = "audit.sarif.json";
                    if (!string.IsNullOrWhiteSpace(siteRoot) && !Path.IsPathRooted(sarifPath))
                        sarifPath = Path.Combine(siteRoot, sarifPath);
                    outputs.AddRange(ResolveOutputCandidates(baseDir, sarifPath));
                }

                return outputs
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray();
            }
            case "seo-doctor":
            {
                var outputs = new List<string>();
                var reportPath = GetString(step, "reportPath") ?? GetString(step, "report-path");
                if (!string.IsNullOrWhiteSpace(reportPath))
                    outputs.AddRange(ResolveOutputCandidates(baseDir, reportPath));

                var summaryPath = GetString(step, "summaryPath") ?? GetString(step, "summary-path");
                if (!string.IsNullOrWhiteSpace(summaryPath))
                    outputs.AddRange(ResolveOutputCandidates(baseDir, summaryPath));

                var baselineGenerate = GetBool(step, "baselineGenerate") ?? false;
                var baselineUpdate = GetBool(step, "baselineUpdate") ?? false;
                if (baselineGenerate || baselineUpdate)
                {
                    var baselinePath = GetString(step, "baselinePath") ?? GetString(step, "baseline");
                    if (string.IsNullOrWhiteSpace(baselinePath))
                        baselinePath = ".powerforge/seo-baseline.json";
                    outputs.AddRange(ResolveOutputCandidates(baseDir, baselinePath));
                }

                return outputs
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray();
            }
            case "indexnow":
            {
                var outputs = new List<string>();
                var reportPath = GetString(step, "reportPath") ?? GetString(step, "report-path");
                if (!string.IsNullOrWhiteSpace(reportPath))
                    outputs.AddRange(ResolveOutputCandidates(baseDir, reportPath));

                var summaryPath = GetString(step, "summaryPath") ?? GetString(step, "summary-path");
                if (!string.IsNullOrWhiteSpace(summaryPath))
                    outputs.AddRange(ResolveOutputCandidates(baseDir, summaryPath));

                return outputs
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray();
            }
            case "engine-lock":
            case "enginelock":
            {
                var outputs = new List<string>();
                var operation = (GetString(step, "operation") ??
                                 GetString(step, "action") ??
                                 GetString(step, "lockMode") ??
                                 GetString(step, "lock-mode") ??
                                 "verify").Trim();

                if (operation.Equals("update", StringComparison.OrdinalIgnoreCase))
                {
                    var lockPath = GetString(step, "path") ??
                                   GetString(step, "lockPath") ??
                                   GetString(step, "lock-path") ??
                                   GetString(step, "lock") ??
                                   Path.Combine(".powerforge", "engine-lock.json");
                    if (!string.IsNullOrWhiteSpace(lockPath))
                        outputs.AddRange(ResolveOutputCandidates(baseDir, lockPath));
                }

                var reportPath = GetString(step, "reportPath") ?? GetString(step, "report-path");
                if (!string.IsNullOrWhiteSpace(reportPath))
                    outputs.AddRange(ResolveOutputCandidates(baseDir, reportPath));

                var summaryPath = GetString(step, "summaryPath") ?? GetString(step, "summary-path");
                if (!string.IsNullOrWhiteSpace(summaryPath))
                    outputs.AddRange(ResolveOutputCandidates(baseDir, summaryPath));

                return outputs
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray();
            }
            case "github-artifacts-prune":
            case "github-artifacts":
            {
                var outputs = new List<string>();
                var reportPath = GetString(step, "reportPath") ?? GetString(step, "report-path");
                if (!string.IsNullOrWhiteSpace(reportPath))
                    outputs.AddRange(ResolveOutputCandidates(baseDir, reportPath));

                var summaryPath = GetString(step, "summaryPath") ?? GetString(step, "summary-path");
                if (!string.IsNullOrWhiteSpace(summaryPath))
                    outputs.AddRange(ResolveOutputCandidates(baseDir, summaryPath));

                return outputs
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray();
            }
            case "doctor":
            {
                var outputs = new List<string>();
                var configPath = ResolvePath(baseDir, GetString(step, "config"));
                var outPath = ResolvePath(baseDir, GetString(step, "out") ?? GetString(step, "output"));
                var siteRoot = ResolvePath(baseDir, GetString(step, "siteRoot") ?? GetString(step, "site-root"));
                var runBuild = GetBool(step, "build");
                var noBuild = GetBool(step, "noBuild") ?? false;
                var executeBuild = runBuild ?? !noBuild;
                if (string.IsNullOrWhiteSpace(outPath) && !string.IsNullOrWhiteSpace(configPath))
                    outPath = Path.Combine(Path.GetDirectoryName(configPath) ?? ".", "_site");
                var effectiveSiteRoot = string.IsNullOrWhiteSpace(siteRoot) ? outPath : siteRoot;

                if (executeBuild && !string.IsNullOrWhiteSpace(outPath))
                    outputs.AddRange(ResolveOutputCandidates(baseDir, outPath));

                var runAudit = GetBool(step, "audit");
                var noAudit = GetBool(step, "noAudit") ?? false;
                var executeAudit = runAudit ?? !noAudit;
                if (executeAudit && !string.IsNullOrWhiteSpace(effectiveSiteRoot))
                {
                    var summaryEnabled = GetBool(step, "summary") ?? false;
                    var summaryPath = GetString(step, "summaryPath");
                    if (summaryEnabled || !string.IsNullOrWhiteSpace(summaryPath))
                    {
                        if (string.IsNullOrWhiteSpace(summaryPath))
                            summaryPath = "audit-summary.json";
                        if (!Path.IsPathRooted(summaryPath))
                            summaryPath = Path.Combine(effectiveSiteRoot, summaryPath);
                        outputs.AddRange(ResolveOutputCandidates(baseDir, summaryPath));
                    }

                    var sarifEnabled = GetBool(step, "sarif") ?? false;
                    var sarifPath = GetString(step, "sarifPath") ?? GetString(step, "sarif-path");
                    if (sarifEnabled || !string.IsNullOrWhiteSpace(sarifPath))
                    {
                        if (string.IsNullOrWhiteSpace(sarifPath))
                            sarifPath = "audit.sarif.json";
                        if (!Path.IsPathRooted(sarifPath))
                            sarifPath = Path.Combine(effectiveSiteRoot, sarifPath);
                        outputs.AddRange(ResolveOutputCandidates(baseDir, sarifPath));
                    }
                }

                return outputs
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray();
            }
            case "ecosystem-stats":
            case "ecosystemstats":
            {
                var outputs = new List<string>();
                outputs.AddRange(ResolveOutputCandidates(baseDir,
                    GetString(step, "out") ??
                    GetString(step, "output") ??
                    GetString(step, "outputPath") ??
                    GetString(step, "output-path") ??
                    "./data/ecosystem/stats.json"));
                outputs.AddRange(ResolveOutputCandidates(baseDir,
                    GetString(step, "publishPath") ??
                    GetString(step, "publish-path")));
                outputs.AddRange(ResolveOutputCandidates(baseDir,
                    GetString(step, "summaryPath") ??
                    GetString(step, "summary-path")));
                outputs.AddRange(ResolveOutputCandidates(baseDir,
                    GetString(step, "reportPath") ??
                    GetString(step, "report-path")));
                outputs.AddRange(ResolveOutputCandidates(baseDir,
                    GetString(step, "duplicateReportPath") ??
                    GetString(step, "duplicate-report-path")));
                if ((GetBool(step, "baselineGenerate") ?? GetBool(step, "baseline-generate") ?? false) ||
                    (GetBool(step, "baselineUpdate") ?? GetBool(step, "baseline-update") ?? false))
                {
                    outputs.AddRange(ResolveOutputCandidates(baseDir,
                        GetString(step, "baselinePath") ??
                        GetString(step, "baseline-path") ??
                        GetString(step, "baseline") ??
                        ".powerforge/link-baseline.json"));
                }

                return outputs
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray();
            }
            case "search-index-export":
            case "search-index":
            case "search-export":
            {
                var outputs = new List<string>();
                outputs.AddRange(ResolveOutputCandidates(baseDir,
                    GetString(step, "out") ??
                    GetString(step, "output") ??
                    GetString(step, "outputPath") ??
                    GetString(step, "output-path") ??
                    "./_site/search-index.json"));
                outputs.AddRange(ResolveOutputCandidates(baseDir,
                    GetString(step, "summaryPath") ??
                    GetString(step, "summary-path") ??
                    "./Build/generate-search-index-last-run.json"));

                return outputs
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray();
            }
            case "project-docs-sync":
            case "sync-project-docs":
            case "project-docs":
            {
                var outputs = new List<string>();
                outputs.AddRange(ResolveOutputCandidates(baseDir,
                    GetString(step, "contentRoot") ??
                    GetString(step, "content-root") ??
                    "./content/docs"));
                var syncApi = GetBool(step, "syncApi") ?? GetBool(step, "sync-api") ?? false;
                if (syncApi)
                {
                    outputs.AddRange(ResolveOutputCandidates(baseDir,
                        GetString(step, "apiRoot") ??
                        GetString(step, "api-root") ??
                        "./data/apidocs"));
                }
                var syncExamples = GetBool(step, "syncExamples") ?? GetBool(step, "sync-examples") ?? true;
                if (syncExamples)
                {
                    outputs.AddRange(ResolveOutputCandidates(baseDir,
                        GetString(step, "examplesRoot") ??
                        GetString(step, "examples-root") ??
                        "./content/examples"));
                }
                outputs.AddRange(ResolveOutputCandidates(baseDir,
                    GetString(step, "summaryPath") ??
                    GetString(step, "summary-path") ??
                    "./Build/sync-project-docs-last-run.json"));

                return outputs
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray();
            }
            case "project-catalog":
            case "projectcatalog":
            {
                var outputs = new List<string>();
                outputs.AddRange(ResolveOutputCandidates(baseDir,
                    GetString(step, "catalog") ??
                    GetString(step, "catalogPath") ??
                    GetString(step, "catalog-path") ??
                    "./data/projects/catalog.json"));
                outputs.AddRange(ResolveOutputCandidates(baseDir,
                    GetString(step, "publishPath") ??
                    GetString(step, "publish-path")));
                outputs.AddRange(ResolveOutputCandidates(baseDir,
                    GetString(step, "summaryPath") ??
                    GetString(step, "summary-path")));

                var generatePages = GetBool(step, "generatePages") ?? GetBool(step, "generate-pages") ?? true;
                var generateSections = GetBool(step, "generateSections") ?? GetBool(step, "generate-sections") ?? true;
                if (generatePages || generateSections)
                {
                    outputs.AddRange(ResolveOutputCandidates(baseDir,
                        GetString(step, "contentRoot") ??
                        GetString(step, "content-root") ??
                        "./content/projects"));
                }

                return outputs
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray();
            }
            default:
                return GetExpectedLinkAndWordPressStepOutputs(task, step, baseDir);
        }
    }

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

    internal static bool AreExpectedOutputsPresent(string[] outputs)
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
}
