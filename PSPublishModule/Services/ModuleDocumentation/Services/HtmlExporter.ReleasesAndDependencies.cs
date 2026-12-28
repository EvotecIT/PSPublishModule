using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using ChartForgeX.Primitives;
using ChartForgeX.Topology;
using HtmlForgeX;
using PowerForge;

namespace PSPublishModule;

internal sealed partial class HtmlExporter
{
    private static void AddReleases(PageSet pages, DocumentItem? item)
    {
        if (item == null) return;
        if (item.Releases is not { Count: > 0 } releases)
        {
            pages.Add(null, "Releases", Icons.Package, (page, id) => AddMarkdown(page, pages.Module, item.Content, id, item));
            return;
        }

        var releaseList = OrderReleases(releases);
        if (releaseList.Count == 0)
        {
            pages.Add(null, "Releases", Icons.Package, (page, _) => page.Text("No releases available."));
            return;
        }

        var latest = releaseList[0];
        var latestStable = releaseList.FirstOrDefault(r => !IsPrerelease(r));
        var latestPreview = releaseList.FirstOrDefault(IsPrerelease);
        var totalAssets = releaseList.Sum(r => r.Assets.Count);
        string Status(RepoRelease release) => ResolveReleaseStatus(release, latestStable, latestPreview);

        var group = pages.Group("Releases", releaseList.Count);
        group.InitiallyOpen = true;
        pages.Add(group, "Timeline", Icons.Clock, (page, id) =>
        {
            page.Card("Release overview", card => card.Facts(facts =>
            {
                facts.Fact("Total releases", releaseList.Count.ToString(CultureInfo.InvariantCulture));
                facts.Fact("Total assets", totalAssets.ToString(CultureInfo.InvariantCulture));
                facts.Fact("Latest release", ResolveReleaseLabel(latest), fact => fact.Target = WebAddress(latest.Url));
                if (latest.PublishedAt.HasValue) facts.Fact("Latest published", Day(latest.PublishedAt));
                if (latestStable is not null) facts.Fact("Latest stable", ResolveReleaseLabel(latestStable));
                if (latestPreview is not null) facts.Fact("Latest preview", ResolveReleaseLabel(latestPreview));
            }));

            if (releaseList.Count > 1 || totalAssets > 0)
            {
                AddGrid(page, "Release index", ReportDataset.Create("releases", releaseList, columns => columns
                    .Column("release", r => LinkCell(ResolveReleaseLabel(r), r.Url), c => LinkColumn(c, "Release"))
                    .Column("tag", r => r.Tag ?? string.Empty, c => c.Label = "Tag")
                    .Column("status", Status, c => c.Label = "Status")
                    .Column("published", r => Day(r.PublishedAt), c => c.Label = "Published")
                    .Column("assets", r => r.Assets.Count, c => c.Label = "Assets")));
            }

            for (var index = 0; index < releaseList.Count; index++)
                AddRelease(page, pages.Module, releaseList[index], Status(releaseList[index]), id + "-" + (index + 1).ToString(CultureInfo.InvariantCulture));
        });

        if (totalAssets == 0) return;
        pages.Add(group, "Downloads", Icons.Download, (page, _) => AddGrid(page, "Release downloads", ReportDataset.Create("downloads",
            releaseList.SelectMany(release => release.Assets.Select(asset => (Release: release, Asset: asset))), columns => columns
                .Column("release", r => ResolveReleaseLabel(r.Release), c => c.Label = "Release")
                .Column("tag", r => r.Release.Tag ?? string.Empty, c => c.Label = "Tag")
                .Column("status", r => Status(r.Release), c => c.Label = "Status")
                .Column("published", r => Day(r.Release.PublishedAt), c => c.Label = "Published")
                .Column("name", r => LinkCell(r.Asset.Name, r.Asset.DownloadUrl), c => LinkColumn(c, "Name"))
                .Column("size", r => AssetSize(r.Asset), c => c.Label = "Size")
                .Column("type", r => r.Asset.ContentType ?? string.Empty, c => c.Label = "Type"))));
    }

    private static void AddRelease(Content page, ModuleInfoModel module, RepoRelease release, string status, string anchor) => page.Card(ResolveReleaseLabel(release), card =>
    {
        card.Facts(facts =>
        {
            if (!string.IsNullOrWhiteSpace(release.Tag)) facts.Fact("Tag", release.Tag);
            facts.Fact("Status", status);
            if (release.PublishedAt.HasValue) facts.Fact("Published", Day(release.PublishedAt));
            if (WebAddress(release.Url) is string address) facts.Fact("Release page", address, fact => { fact.Target = address; fact.Wide = true; });
        });
        if (!string.IsNullOrWhiteSpace(release.Body)) AddMarkdown(card, module, release.Body.Trim(), anchor);
        if (release.Assets.Count > 0)
        {
            card.Table(release.Assets, table =>
            {
                table.Label = "Assets";
                // Every asset is in the Downloads grid as well, so the list under a release stays a plain table.
                table.DataStore = DataStore.Html;
                table.Column("Asset", asset => asset.Name, column => column.CellTarget = asset => WebAddress(asset.DownloadUrl))
                    .Column("Size", AssetSize)
                    .Column("Type", asset => asset.ContentType ?? string.Empty);
            });
        }
    });

    private static void AddGrid<T>(Content page, string title, ReportDataset<T> dataset) => page.Section(title, section => section.Grid(dataset, view =>
    {
        view.Label = title;
        view.Exports = GridExports.Office;
    }));

    private static ReportCell LinkCell(string text, string? address) => new(text) { Href = WebAddress(address) };

    private static void LinkColumn(ReportColumn column, string label)
    {
        column.Label = label;
        column.Kind = ColumnKind.Text;
        column.Link = ColumnLink.FromCells();
    }

    private static string Day(DateTimeOffset? time) => time?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? string.Empty;

    private static string AssetSize(RepoReleaseAsset asset) => asset.Size.HasValue ? FormatBytes(asset.Size.Value) : string.Empty;

    private static void AddDependencies(PageSet pages)
    {
        var module = pages.Module;
        if (module.SkipDependencies || module.Dependencies.Count == 0) return;

        var group = pages.Group("Dependencies", module.Dependencies.Count);
        group.InitiallyOpen = true;
        pages.Add(group, "Declared", Icons.List, (page, _) =>
        {
            var root = new[] { new { Relation = "Root", Level = 0, Parent = string.Empty, module.Name, Kinds = string.Empty, Version = module.Version ?? string.Empty, Guid = string.Empty } };
            var direct = module.Dependencies
                .GroupBy(d => d.Name, StringComparer.OrdinalIgnoreCase)
                .Select(g => new
                {
                    Relation = "Direct",
                    Level = 1,
                    Parent = module.Name,
                    Name = g.Key,
                    Kinds = string.Join(", ", g.Select(x => x.Kind == DocumentationDocumentationModuleDependencyKind.External ? "External" : "Required").Distinct().OrderBy(k => k == "External" ? 0 : 1)),
                    Version = g.Select(x => x.Version).FirstOrDefault(v => !string.IsNullOrEmpty(v)) ?? string.Empty,
                    Guid = g.Select(x => x.Guid).FirstOrDefault(v => !string.IsNullOrEmpty(v)) ?? string.Empty
                });
            var nested = module.Dependencies.SelectMany(d => d.Children.Select(c => new
            {
                Relation = "Nested",
                Level = 2,
                Parent = d.Name,
                c.Name,
                Kinds = "Required",
                Version = c.Version ?? string.Empty,
                Guid = c.Guid ?? string.Empty
            }));
            var rows = root.Concat(direct).Concat(nested).OrderBy(r => r.Level).ThenBy(r => r.Parent).ThenBy(r => r.Name).ToList();
            AddGrid(page, "Declared dependencies", ReportDataset.Create("dependencies", rows, columns => columns
                .Column("relation", r => r.Relation, c => c.Label = "Relation")
                .Column("level", r => r.Level, c => c.Label = "Level")
                .Column("parent", r => r.Parent, c => c.Label = "Parent")
                .Column("name", r => r.Name, c => c.Label = "Name")
                .Column("kinds", r => r.Kinds, c => c.Label = "Kinds")
                .Column("version", r => r.Version, c => c.Label = "Version")
                .Column("guid", r => r.Guid, c => c.Label = "GUID")));
        });
        pages.Add(group, "Diagram", Icons.Hierarchy, (page, _) => page.Chart(DependencyDiagram(module)));
    }

    // A module that is both a direct and a nested dependency has a node at each level.
    private static TopologyChart DependencyDiagram(ModuleInfoModel module)
    {
        var chart = TopologyChart.Create();
        chart.LayoutMode = TopologyLayoutMode.Layered;
        chart.LayoutDirection = TopologyLayoutDirection.LeftToRight;
        chart.DefaultRenderOptions = new TopologyRenderOptions { Html = { ViewportControls = true, FindControls = true, FullscreenControl = true } };

        var nodes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var edges = new HashSet<string>(StringComparer.Ordinal);
        string Node(string name, string? version, int level)
        {
            var key = level.ToString(CultureInfo.InvariantCulture) + "|" + name;
            if (nodes.TryGetValue(key, out var known)) return known;
            var id = nodes[key] = "module-" + (nodes.Count + 1).ToString(CultureInfo.InvariantCulture);
            chart.AddAutoNode(id, string.IsNullOrWhiteSpace(name) ? "Module" : name, subtitle: string.IsNullOrWhiteSpace(version) ? null : version,
                width: Math.Min(360, Math.Max(160, 70 + name.Length * 8)));
            return id;
        }
        void Edge(string from, string to, bool nested)
        {
            var id = from + "-" + to;
            if (!edges.Add(id)) return;
            chart.AddEdge(id, from, to, direction: VisualLinkDirection.Forward);
            if (nested) chart.UpdateEdge(id, edge => edge.LineStyle = TopologyEdgeLineStyle.Dashed);
        }

        var root = Node(module.Name, module.Version, 0);
        foreach (var dependency in module.Dependencies)
        {
            var direct = Node(dependency.Name, dependency.Version, 1);
            Edge(root, direct, nested: false);
            foreach (var child in dependency.Children) Edge(direct, Node(child.Name, child.Version, 2), nested: true);
        }
        return chart;
    }

    private static string ResolveReleaseLabel(RepoRelease release)
    {
        if (!string.IsNullOrWhiteSpace(release.Name))
            return release.Name;
        if (!string.IsNullOrWhiteSpace(release.Tag))
            return release.Tag;
        return "Release";
    }

    private static List<RepoRelease> OrderReleases(IEnumerable<RepoRelease> releases)
    {
        var releaseList = releases
            .Where(r => r is not null && !r.IsDraft)
            .ToList();

        releaseList.Sort(CompareReleasesDescending);
        return releaseList;
    }

    private static int CompareReleasesDescending(RepoRelease? left, RepoRelease? right)
    {
        if (ReferenceEquals(left, right))
            return 0;
        if (left is null)
            return 1;
        if (right is null)
            return -1;

        var publishedComparison = Nullable.Compare(right.PublishedAt, left.PublishedAt);
        if (publishedComparison != 0)
            return publishedComparison;

        var versionComparison = CompareReleaseVersions(left, right);
        if (versionComparison != 0)
            return -versionComparison;

        return string.Compare(ResolveReleaseLabel(right), ResolveReleaseLabel(left), StringComparison.OrdinalIgnoreCase);
    }

    private static int CompareReleaseVersions(RepoRelease left, RepoRelease right)
    {
        var leftVersion = TryParseReleaseVersion(left, out var parsedLeft, out var leftSuffix, out var leftIsPrerelease);
        var rightVersion = TryParseReleaseVersion(right, out var parsedRight, out var rightSuffix, out var rightIsPrerelease);

        if (leftVersion && rightVersion)
        {
            var versionComparison = parsedLeft.CompareTo(parsedRight);
            if (versionComparison != 0)
                return versionComparison;

            if (leftIsPrerelease != rightIsPrerelease)
                return leftIsPrerelease ? -1 : 1;

            return string.Compare(leftSuffix, rightSuffix, StringComparison.OrdinalIgnoreCase);
        }

        if (leftVersion)
            return 1;
        if (rightVersion)
            return -1;

        return string.Compare(ResolveReleaseLabel(left), ResolveReleaseLabel(right), StringComparison.OrdinalIgnoreCase);
    }

    private static bool TryParseReleaseVersion(RepoRelease release, out Version version, out string suffix, out bool isPrerelease)
    {
        var token = string.Join(" ", new[] { release.Tag ?? string.Empty, release.Name ?? string.Empty });
        var match = System.Text.RegularExpressions.Regex.Match(
            token,
            @"\bv?(?<version>\d+(?:\.\d+){1,3})(?<suffix>[-a-z][a-z0-9\.-]*)?\b",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

        if (!match.Success || !Version.TryParse(match.Groups["version"].Value, out version!))
        {
            version = new Version(0, 0);
            suffix = string.Empty;
            isPrerelease = false;
            return false;
        }

        suffix = match.Groups["suffix"].Success ? match.Groups["suffix"].Value : string.Empty;
        isPrerelease = !string.IsNullOrWhiteSpace(suffix);
        return true;
    }

    private static string ResolveReleaseStatus(RepoRelease release, RepoRelease? latestStable, RepoRelease? latestPreview)
    {
        if (latestStable is not null && ReferenceEquals(release, latestStable))
            return "Latest Stable";
        if (latestPreview is not null && ReferenceEquals(release, latestPreview))
            return "Latest Preview";
        return IsPrerelease(release) ? "Preview" : "Stable";
    }

    private static bool IsPrerelease(RepoRelease release)
    {
        if (release.IsPrerelease)
            return true;

        var combined = string.Join(" ", new[] { release.Tag ?? string.Empty, release.Name ?? string.Empty });
        return combined.Contains("preview", StringComparison.OrdinalIgnoreCase)
               || combined.Contains("prerelease", StringComparison.OrdinalIgnoreCase)
               || combined.Contains("pre-release", StringComparison.OrdinalIgnoreCase)
               || combined.Contains("alpha", StringComparison.OrdinalIgnoreCase)
               || combined.Contains("beta", StringComparison.OrdinalIgnoreCase)
               || System.Text.RegularExpressions.Regex.IsMatch(combined, @"(?<![a-z])rc[\.-]?\d*", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);
    }

    private static string NormalizeSourceLikeMarkdown(string? markdown)
    {
        if (string.IsNullOrWhiteSpace(markdown))
            return string.Empty;

        var trimmed = markdown!.Trim();
        if ((trimmed.StartsWith("```", StringComparison.Ordinal) || trimmed.StartsWith("~~~", StringComparison.Ordinal))
            && TryExtractSingleFencedBlock(trimmed, out var codeContent))
        {
            return RepositoryContentNormalizer.WrapAsSourceCodeBlock(codeContent, "text");
        }

        return RepositoryContentNormalizer.WrapAsSourceCodeBlock(trimmed, "text");
    }

    private static bool TryExtractSingleFencedBlock(string markdown, out string codeContent)
    {
        codeContent = string.Empty;
        if (string.IsNullOrWhiteSpace(markdown))
            return false;

        var normalized = markdown.Replace("\r\n", "\n");
        var lines = normalized.Split('\n');
        if (lines.Length < 3)
            return false;

        var firstLine = lines[0].Trim();
        if (!(firstLine.StartsWith("```", StringComparison.Ordinal) || firstLine.StartsWith("~~~", StringComparison.Ordinal)))
            return false;

        var markerChar = firstLine[0];
        var markerLength = 0;
        while (markerLength < firstLine.Length && firstLine[markerLength] == markerChar)
        {
            markerLength++;
        }

        var closingIndex = lines.Length - 1;
        while (closingIndex > 0 && string.IsNullOrWhiteSpace(lines[closingIndex]))
        {
            closingIndex--;
        }

        var closingLine = lines[closingIndex].Trim();
        if (closingLine.Length < markerLength || !closingLine.All(ch => ch == markerChar))
            return false;

        codeContent = string.Join("\n", lines.Skip(1).Take(closingIndex - 1));
        return true;
    }

    private static string FormatBytes(long size)
    {
        if (size < 1024)
            return size.ToString(System.Globalization.CultureInfo.InvariantCulture) + " B";

        double value = size;
        var suffixes = new[] { "KB", "MB", "GB", "TB" };
        var suffixIndex = -1;
        while (value >= 1024 && suffixIndex < suffixes.Length - 1)
        {
            value /= 1024;
            suffixIndex++;
        }

        return value.ToString(value >= 10 ? "0.#" : "0.##", System.Globalization.CultureInfo.InvariantCulture) + " " + suffixes[Math.Max(suffixIndex, 0)];
    }

    private static string RenderHelpMarkdown(CommandHelpModel m)
    {
        var sb = new System.Text.StringBuilder();
        if (!string.IsNullOrWhiteSpace(m.Synopsis))
        {
            sb.AppendLine("## Synopsis");
            sb.AppendLine(m.Synopsis.Trim());
            sb.AppendLine();
        }
        if (!string.IsNullOrWhiteSpace(m.Description))
        {
            sb.AppendLine("## Description");
            sb.AppendLine(m.Description.Trim());
            sb.AppendLine();
        }
        if (m.Syntax.Count > 0)
        {
            sb.AppendLine("## Syntax");
            var total = m.Syntax.Count;
            for (int i = 0; i < total; i++)
            {
                var s = m.Syntax[i];
                // Friendly preface between blocks
                sb.AppendLine($"_Parameter set {i + 1} of {total}_");
                var parts = new List<string>();
                foreach (var p in s.Parameters)
                {
                    var name = p.Name;
                    var type = string.IsNullOrEmpty(p.Type) ? string.Empty : $" <{p.Type}>";
                    var token = $"-{name}{type}";
                    if (!(p.Required ?? false)) token = $"[{token}]";
                    parts.Add(token);
                }
                var line = (s.Name ?? m.Name) + (parts.Count > 0 ? (" " + string.Join(" ", parts)) : string.Empty);
                sb.AppendLine("```powershell");
                sb.AppendLine(line);
                sb.AppendLine("```");
                sb.AppendLine();
            }
        }
        if (m.Parameters.Count > 0)
        {
            sb.AppendLine("## Parameters");
            sb.AppendLine("| Name | Type | Required | Position | Pipeline | Wildcards | Default | Aliases | Description |");
            sb.AppendLine("|:-----|:-----|:--------:|:--------:|:--------:|:---------:|:--------|:--------|:-----------|");
            foreach (var p in m.Parameters)
            {
                var name = $"-{p.Name}";
                var type = string.IsNullOrWhiteSpace(p.Type) ? "" : p.Type.Replace("|", "\\|");
                var req = p.Required.HasValue ? (p.Required.Value ? "Yes" : "No") : "";
                var pos = string.IsNullOrWhiteSpace(p.Position) ? "" : p.Position;
                var pipe = ((p.PipelineInput ?? string.Empty)).Replace("|", "\\|");
                var wc = p.Globbing.HasValue ? (p.Globbing.Value ? "Yes" : "No") : "";
                var def = ((p.DefaultValue ?? string.Empty)).Replace("|", "\\|");
                var aliases = (p.Aliases == null || p.Aliases.Count == 0) ? "" : string.Join(", ", p.Aliases).Replace("|", "\\|");
                var desc = string.IsNullOrWhiteSpace(p.Description) ? "" : p.Description!.Replace("\n", " ").Replace("|", "\\|");
                sb.AppendLine($"| {name} | {type} | {req} | {pos} | {pipe} | {wc} | {def} | {aliases} | {desc} |");
            }
            sb.AppendLine();
        }
        if (m.Examples.Count > 0)
        {
            sb.AppendLine("## Examples");
            int i = 1;
            foreach (var ex in m.Examples)
            {
                var title = string.IsNullOrWhiteSpace(ex.Title) ? $"Example {i}" : ex.Title.Trim();
                sb.AppendLine($"### {title}");
                var block = string.IsNullOrEmpty(ex.Remarks) ? (ex.Code ?? string.Empty) : ((ex.Code ?? string.Empty) + "\n\n" + ex.Remarks);
                sb.AppendLine("```powershell");
                sb.AppendLine((block ?? string.Empty).TrimEnd());
                sb.AppendLine("```");
                sb.AppendLine();
                i++;
            }
        }
        if (m.Inputs.Count > 0)
        {
            sb.AppendLine("## Inputs");
            AppendTypeHelpList(sb, m.Inputs);
            sb.AppendLine();
        }
        if (m.Outputs.Count > 0)
        {
            sb.AppendLine("## Outputs");
            AppendTypeHelpList(sb, m.Outputs);
            sb.AppendLine();
        }
        if (!string.IsNullOrWhiteSpace(m.Notes))
        {
            sb.AppendLine("## Notes");
            sb.AppendLine(m.Notes!.Trim());
            sb.AppendLine();
        }
        if (m.RelatedLinks.Count > 0)
        {
            sb.AppendLine("## Related Links");
            foreach (var l in m.RelatedLinks)
            {
                if (!string.IsNullOrEmpty(l.Uri)) sb.AppendLine($"- [{l.Title}]({l.Uri})"); else sb.AppendLine($"- {l.Title}");
            }
        }
        return sb.ToString();
    }

    internal static string RenderHelpMarkdownForTesting(CommandHelpModel model) => RenderHelpMarkdown(model);

    private static void AppendTypeHelpList(System.Text.StringBuilder sb, IEnumerable<TypeHelp> types)
    {
        foreach (var t in types)
        {
            var type = FormatCodeSpan(string.IsNullOrWhiteSpace(t.TypeName) ? "None" : t.TypeName.Trim());
            var desc = NormalizeListDescription(t.Description);
            sb.AppendLine(string.IsNullOrWhiteSpace(desc)
                ? $"- {type}"
                : $"- {type} - {desc}");
        }
    }

    private static string FormatCodeSpan(string value)
    {
        var delimiterLength = 1;
        var currentRun = 0;
        foreach (var ch in value)
        {
            if (ch == '`')
            {
                currentRun++;
                delimiterLength = Math.Max(delimiterLength, currentRun + 1);
                continue;
            }

            currentRun = 0;
        }

        var delimiter = new string('`', delimiterLength);
        var needsPadding = value.StartsWith("`", StringComparison.Ordinal) ||
                           value.EndsWith("`", StringComparison.Ordinal);
        var content = needsPadding ? $" {value} " : value;
        return $"{delimiter}{content}{delimiter}";
    }

    private static string NormalizeListDescription(string? value)
    {
        var text = value ?? string.Empty;
        return string.IsNullOrWhiteSpace(text)
            ? string.Empty
            : text.Replace("\r\n", "\n").Replace('\r', '\n').Replace("\n", " ").Trim();
    }

    private static string EscapePipe(string s)
    {
        return (s ?? string.Empty).Replace("|", "\\|");
    }
}
