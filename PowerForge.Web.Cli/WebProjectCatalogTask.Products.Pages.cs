using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace PowerForge.Web.Cli;

internal static partial class WebProjectCatalogTask
{
    private static void AppendProductFrontMatterExtensions(List<string> lines, ProjectCatalogEntry project)
    {
        if (!IsProductProject(project) || project.Product is null)
            return;

        var product = project.Product;
        lines.Add("meta.product_presentation:");
        AddNestedString(lines, 2, "category", product.Category);
        AddNestedString(lines, 2, "tagline", product.Tagline);
        AddNestedString(lines, 2, "application_category", product.ApplicationCategory);
        AddNestedString(lines, 2, "availability", product.Availability);
        AddNestedString(lines, 2, "availability_label", product.AvailabilityLabel);
        AddNestedStringArray(lines, 2, "platforms", product.Platforms);
        AddNestedAction(lines, 2, "primary_action", product.PrimaryAction);
        AddNestedAction(lines, 2, "secondary_action", product.SecondaryAction);
        AddNestedString(lines, 2, "path", product.Path);
        if (HasSeparateProductPage(project))
            lines.Add($"  project_page: {HasProjectPage(project).ToString().ToLowerInvariant()}");

        if (product.Channels is { Count: > 0 })
        {
            lines.Add("  channels:");
            foreach (var channel in product.Channels)
            {
                lines.Add($"    - kind: {YamlQuote(channel.Kind)}");
                AddNestedString(lines, 6, "label", channel.Label);
                AddNestedString(lines, 6, "status", channel.Status);
                AddNestedString(lines, 6, "url", channel.Url);
                AddNestedString(lines, 6, "command", channel.Command);
                AddNestedString(lines, 6, "note", channel.Note);
                AddNestedStringArray(lines, 6, "platforms", channel.Platforms);
            }
        }

        if (product.Highlights is { Count: > 0 })
        {
            lines.Add("  highlights:");
            foreach (var highlight in product.Highlights)
            {
                lines.Add($"    - title: {YamlQuote(highlight.Title)}");
                AddNestedString(lines, 6, "text", highlight.Text);
            }
        }

        if (product.Media is { Count: > 0 })
        {
            lines.Add("  media:");
            foreach (var media in product.Media)
            {
                lines.Add($"    - src: {YamlQuote(media.Src)}");
                AddNestedString(lines, 6, "alt", media.Alt);
                AddNestedString(lines, 6, "caption", media.Caption);
                lines.Add($"      width: {media.Width}");
                lines.Add($"      height: {media.Height}");
                AddNestedString(lines, 6, "role", media.Role);
                AddNestedString(lines, 6, "frame", media.Frame);
                AddNestedString(lines, 6, "fit", media.Fit);
                AddNestedString(lines, 6, "position", media.Position);
                AddNestedString(lines, 6, "light", media.Light);
                AddNestedString(lines, 6, "dark", media.Dark);
            }
        }

        if (project.Brand is not null)
        {
            lines.Add("meta.brand:");
            AddNestedString(lines, 2, "accent", project.Brand.Accent);
            AddNestedString(lines, 2, "icon", project.Brand.Icon);
            if (!string.IsNullOrWhiteSpace(project.Brand.Icon))
            {
                lines.Add($"  icon_width: {project.Brand.IconWidth}");
                lines.Add($"  icon_height: {project.Brand.IconHeight}");
            }
            AddNestedString(lines, 2, "social_image", project.Brand.SocialImage);
            if (!string.IsNullOrWhiteSpace(project.Brand.SocialImage))
            {
                lines.Add($"  social_image_width: {project.Brand.SocialImageWidth}");
                lines.Add($"  social_image_height: {project.Brand.SocialImageHeight}");
            }
        }

        var hero = product.Media?.FirstOrDefault(static media => media.Role?.Equals("hero", StringComparison.OrdinalIgnoreCase) == true)
                   ?? product.Media?.FirstOrDefault();
        WriteMetaString(lines, "meta.software.name", project.Name);
        WriteMetaString(lines, "meta.software.description", project.Description);
        WriteMetaString(lines, "meta.software.application_category", product.ApplicationCategory);
        WriteMetaString(lines, "meta.software.operating_system", product.Platforms is { Length: > 0 } ? string.Join(", ", product.Platforms) : null);
        WriteMetaString(lines, "meta.software.version", project.Version);
        WriteMetaString(lines, "meta.software.download_url", ResolveProductDownloadUrl(project));
        WriteMetaString(lines, "meta.software.website_url", project.ExternalUrl ?? TryGetProjectDictionaryValue(project.Links, "website"));
        WriteMetaString(lines, "meta.software.image", hero?.Src);
        WriteMetaString(lines, "meta.social_image", project.Brand?.SocialImage ?? hero?.Src);
        var socialImageWidth = project.Brand is { SocialImageWidth: > 0 } ? project.Brand.SocialImageWidth : hero?.Width ?? 0;
        var socialImageHeight = project.Brand is { SocialImageHeight: > 0 } ? project.Brand.SocialImageHeight : hero?.Height ?? 0;
        WriteMetaInteger(lines, "meta.social_image_width", socialImageWidth);
        WriteMetaInteger(lines, "meta.social_image_height", socialImageHeight);
        WriteMetaString(lines, "meta.social_card_image", project.Brand?.SocialImage ?? hero?.Src);
        WriteMetaString(lines, "meta.social_card_logo", project.Brand?.Icon);
        WriteMetaString(lines, "meta.social_card_badge", product.Category);
    }

    private static void AddNestedAction(List<string> lines, int indent, string key, ProductActionData? action)
    {
        if (action is null)
            return;

        lines.Add($"{new string(' ', indent)}{key}:");
        AddNestedString(lines, indent + 2, "label", action.Label);
        AddNestedString(lines, indent + 2, "url", action.Url);
    }

    private static void AddNestedStringArray(List<string> lines, int indent, string key, string[]? values)
    {
        if (values is not { Length: > 0 })
            return;

        lines.Add($"{new string(' ', indent)}{key}:");
        foreach (var value in values)
            lines.Add($"{new string(' ', indent + 2)}- {YamlQuote(value)}");
    }

    private static void AddNestedString(List<string> lines, int indent, string key, string? value)
    {
        value = NormalizeOptionalString(value);
        if (string.IsNullOrWhiteSpace(value))
            return;
        lines.Add($"{new string(' ', indent)}{key}: {YamlQuote(value)}");
    }

    private static string? ResolveProductDownloadUrl(ProjectCatalogEntry project)
    {
        var channels = project.Product?.Channels;
        if (channels is { Count: > 0 })
        {
            foreach (var kind in ProductDownloadChannelKinds)
            {
                var match = channels.FirstOrDefault(channel =>
                    string.Equals(channel.Kind, kind, StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(channel.Status, "coming-soon", StringComparison.OrdinalIgnoreCase) &&
                    !string.IsNullOrWhiteSpace(channel.Url) &&
                    IsValidProductViewerSource(channel.Url!));
                if (match is not null)
                    return match.Url;
            }
        }

        return TryGetProjectDictionaryValue(project.Links, "appStore") ?? TryGetProjectDictionaryValue(project.Links, "downloads");
    }

    /// <summary>
    /// Store, legacy app, and product routes belong to the product page; everything else stays with the project page.
    /// A product without a project page also takes over its old project route so existing links redirect.
    /// </summary>
    private static (string[] ProjectAliases, string[] ProductAliases) SplitProductAliases(ProjectCatalogEntry project, string slug)
    {
        var productPath = project.Product?.Path;
        var all = (project.Aliases ?? Array.Empty<string>())
            .Where(static alias => !string.IsNullOrWhiteSpace(alias))
            .Select(static alias => alias.Trim())
            .Where(alias => !string.Equals(alias.TrimEnd('/') + "/", productPath, StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (!HasProjectPage(project))
        {
            all.Add(ResolveProjectHubPath(project, slug));
            return (Array.Empty<string>(), all.Distinct(StringComparer.OrdinalIgnoreCase).ToArray());
        }

        static bool IsProductRoute(string alias) =>
            alias.StartsWith("/products/", StringComparison.OrdinalIgnoreCase) ||
            alias.StartsWith("/apps/", StringComparison.OrdinalIgnoreCase);

        return (all.Where(alias => !IsProductRoute(alias)).ToArray(), all.Where(IsProductRoute).ToArray());
    }

    private static void GenerateProductPages(
        IReadOnlyList<ProjectCatalogEntry> projects,
        string productContentRoot,
        bool forceOverwriteExisting,
        out int written,
        out int skipped,
        out int deleted)
    {
        written = 0;
        skipped = 0;
        deleted = 0;
        if (string.IsNullOrWhiteSpace(productContentRoot))
            return;
        Directory.CreateDirectory(productContentRoot);
        var expected = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var project in projects)
        {
            var slug = NormalizeSlug(project.Slug);
            if (string.IsNullOrWhiteSpace(slug) || !HasSeparateProductPage(project) || project.Product is null)
                continue;

            var outputPath = Path.Combine(productContentRoot, slug + ".md");
            expected.Add(Path.GetFullPath(outputPath));
            if (!CanOverwriteGenerated(outputPath, forceOverwriteExisting))
            {
                skipped++;
                continue;
            }

            var product = project.Product;
            var name = string.IsNullOrWhiteSpace(project.Name) ? slug : project.Name!;
            var description = string.IsNullOrWhiteSpace(project.Description) ? product.Tagline ?? name : project.Description!;
            var mode = NormalizeProjectMode(project.Mode, "hub-full");
            var status = NormalizeProjectStatus(project.Status, "active");
            var listed = project.Listed ?? !status.Equals("archived", StringComparison.OrdinalIgnoreCase);
            var hubPath = ResolveProjectHubPath(project, slug);
            var hasProjectPage = HasProjectPage(project);
            var (_, productAliases) = SplitProductAliases(project, slug);

            var lines = new List<string>
            {
                "---",
                $"title: {YamlQuote(name)}",
                $"description: {YamlQuote(description)}",
                $"slug: {YamlQuote(slug)}",
                $"layout: {NormalizeOptionalString(product.Layout) ?? "product"}"
            };
            if (productAliases.Length > 0)
            {
                lines.Add("aliases:");
                foreach (var alias in productAliases)
                    lines.Add($"  - {YamlQuote(alias)}");
            }

            lines.Add("meta.product_page: true");
            lines.Add($"meta.product_path: {YamlQuote(product.Path)}");
            lines.Add($"meta.project_mode: {YamlQuote(mode)}");
            lines.Add("meta.project_kind: \"product\"");
            lines.Add($"meta.project_status: {YamlQuote(status)}");
            lines.Add($"meta.project_listed: {listed.ToString().ToLowerInvariant()}");
            lines.Add($"meta.project_base_slug: {YamlQuote(slug)}");
            if (hasProjectPage)
                lines.Add($"meta.product_project_path: {YamlQuote(hubPath)}");
            if (!string.IsNullOrWhiteSpace(project.ExternalUrl))
                lines.Add($"meta.project_external_url: {YamlQuote(project.ExternalUrl)}");
            if (!string.IsNullOrWhiteSpace(project.GitHubRepo))
                lines.Add($"meta.project_github_repo: {YamlQuote(project.GitHubRepo)}");
            if (!string.IsNullOrWhiteSpace(project.Version))
                lines.Add($"meta.project_version: {YamlQuote(project.Version)}");
            AppendProjectFrontMatterExtensions(lines, project, includeProductPresentation: true);
            lines.Add("meta.generated_by: powerforge.project-catalog");
            lines.Add("---");
            lines.Add(string.Empty);
            lines.Add(description);
            lines.Add(string.Empty);
            if (!string.IsNullOrWhiteSpace(project.ExternalUrl))
            {
                lines.Add($"- Website: [{project.ExternalUrl}]({project.ExternalUrl})");
                lines.Add(string.Empty);
            }

            WriteMarkdown(outputPath, lines);
            written++;
        }

        foreach (var filePath in Directory.EnumerateFiles(productContentRoot, "*.md", SearchOption.TopDirectoryOnly))
        {
            if (Path.GetFileName(filePath).StartsWith("_", StringComparison.Ordinal) || expected.Contains(Path.GetFullPath(filePath)))
                continue;
            if (!CanOverwriteGenerated(filePath, forceOverwriteExisting: false))
                continue;
            File.Delete(filePath);
            deleted++;
        }
    }
}
