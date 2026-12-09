using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using PowerForge.Web;
using static PowerForge.Web.Cli.WebPipelineStepArgs;

namespace PowerForge.Web.Cli;

internal static partial class WebProjectApiDocsTask
{
    private sealed class ProjectApiInputCandidate
    {
        public string Type { get; init; } = string.Empty;
        public string RootPath { get; init; } = string.Empty;
        public string? HelpPath { get; init; }
        public string? PowerShellManifestPath { get; init; }
        public string? PowerShellCommandMetadataPath { get; init; }
        public string? PowerShellExamplesPath { get; init; }
        public string? XmlPath { get; init; }
        public string[] XmlPaths { get; init; } = Array.Empty<string>();
        public string? AssemblyPath { get; init; }
        public string[] AssemblyPaths { get; init; } = Array.Empty<string>();
        public bool HasPlaceholderContent { get; init; }
        public string PlaceholderPath { get; init; } = string.Empty;
    }

    private sealed class ProjectApiDocsPreparedInput
    {
        public string Slug { get; init; } = string.Empty;
        public string OutputPath { get; init; } = string.Empty;
        public JsonObject InputNode { get; init; } = new();
        public WebApiDocsSuiteEntry SuiteEntry { get; init; } = new();
        public bool CleanOutput { get; init; }
        public bool HasQuickStartTypes { get; init; }
        public IReadOnlyList<string> RelatedContentManifestPaths { get; init; } = Array.Empty<string>();
    }

    private sealed class ProjectApiDocsCatalogOverrides
    {
        public string? RelatedContentManifest { get; init; }
        public string[]? RelatedContentManifests { get; init; }
        public string? QuickStartTypes { get; init; }
        public IReadOnlyList<string> RelatedContentManifestPaths
        {
            get
            {
                var paths = new List<string>();
                if (!string.IsNullOrWhiteSpace(RelatedContentManifest))
                    paths.Add(RelatedContentManifest);
                if (RelatedContentManifests is { Length: > 0 })
                    paths.AddRange(RelatedContentManifests.Where(static path => !string.IsNullOrWhiteSpace(path)));
                return paths
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray();
            }
        }
    }

    private sealed class ProjectApiSuiteArtifacts
    {
        public string? SearchOutputPath { get; set; }
        public string? XrefMapOutputPath { get; set; }
        public string? CoverageOutputPath { get; set; }
        public string? RelatedContentOutputPath { get; set; }
        public string? NarrativeOutputPath { get; set; }
        public string? SearchPath { get; set; }
        public string? XrefMapPath { get; set; }
        public string? CoveragePath { get; set; }
        public string? RelatedContentPath { get; set; }
        public string? NarrativePath { get; set; }
    }

    private sealed class ProjectApiSuiteNarrativeThresholds
    {
        public int? MinSectionCount { get; init; }
        public int? MinItemCount { get; init; }
        public bool RequireSummary { get; init; }
        public double? MinSuiteEntryCoveragePercent { get; init; }
        public int? MaxUncoveredSuiteEntryCount { get; init; }

        public bool HasRequirements =>
            MinSectionCount.HasValue ||
            MinItemCount.HasValue ||
            RequireSummary ||
            MinSuiteEntryCoveragePercent.HasValue ||
            MaxUncoveredSuiteEntryCount.HasValue;
    }

    private sealed class ProjectApiSuiteNarrativeSection
    {
        public string Id { get; init; } = string.Empty;
        public string Title { get; init; } = string.Empty;
        public string? Summary { get; set; }
        public int Order { get; set; }
        public List<ProjectApiSuiteNarrativeItem> Items { get; init; } = new();
    }

    private sealed class ProjectApiSuiteNarrativeItem
    {
        public string Title { get; init; } = string.Empty;
        public string Url { get; init; } = string.Empty;
        public string? Summary { get; init; }
        public string Kind { get; init; } = "guide";
        public string? Audience { get; init; }
        public string? EstimatedTime { get; init; }
        public int Order { get; init; }
        public string[] SuiteEntryIds { get; init; } = Array.Empty<string>();
        public string[] SuiteEntryLabels { get; init; } = Array.Empty<string>();
    }
}
