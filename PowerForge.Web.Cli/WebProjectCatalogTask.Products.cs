using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace PowerForge.Web.Cli;

internal static partial class WebProjectCatalogTask
{
    private static readonly string[] AllowedProjectKinds = { "project", "product" };
    private static readonly string[] AllowedProductAvailability = { "available", "beta", "coming-soon", "private", "discontinued" };
    private static readonly string[] AllowedProductMediaRoles = { "hero", "gallery" };
    private static readonly string[] AllowedProductMediaFrames = { "auto", "phone", "tablet", "desktop", "square", "wide" };
    private static readonly string[] AllowedProductMediaFits = { "contain", "cover" };
    private static readonly string[] AllowedProductChannelStatuses = { "available", "beta", "coming-soon" };

    // Distribution channels a product page can present. The label is the default shown to visitors;
    // data can override it per channel.
    private static readonly Dictionary<string, string> ProductChannelLabels = new(StringComparer.OrdinalIgnoreCase)
    {
        ["microsoftStore"] = "Microsoft Store",
        ["appStore"] = "App Store",
        ["macAppStore"] = "Mac App Store",
        ["googlePlay"] = "Google Play",
        ["winget"] = "WinGet",
        ["homebrew"] = "Homebrew",
        ["chocolatey"] = "Chocolatey",
        ["scoop"] = "Scoop",
        ["nuget"] = "NuGet",
        ["powershellGallery"] = "PowerShell Gallery",
        ["npm"] = "npm",
        ["docker"] = "Docker",
        ["githubReleases"] = "GitHub Releases",
        ["download"] = "Download",
        ["web"] = "Open in the browser"
    };

    // Channels whose URL is a download or store listing, in the order preferred for SoftwareApplication downloadUrl.
    private static readonly string[] ProductDownloadChannelKinds =
    {
        "microsoftStore", "appStore", "macAppStore", "googlePlay", "download", "githubReleases"
    };

    private static string NormalizeProjectKind(string? value, string fallback)
    {
        value = NormalizeOptionalString(value);
        return string.IsNullOrWhiteSpace(value) ? fallback : value.ToLowerInvariant();
    }

    private static bool IsProductProject(ProjectCatalogEntry project)
    {
        return NormalizeProjectKind(project.Kind, project.Product is null ? "project" : "product")
            .Equals("product", StringComparison.OrdinalIgnoreCase);
    }

    private static string ResolveProjectPageLayout(ProjectCatalogEntry project)
    {
        if (!IsProductProject(project))
            return "project";

        // With separate product pages the project page keeps the engineering layout (docs, API, examples, stats);
        // the product layout belongs to the product page.
        if (HasSeparateProductPage(project))
            return "project";

        return NormalizeOptionalString(project.Product?.Layout) ?? "project";
    }

    private static bool HasSeparateProductPage(ProjectCatalogEntry project) =>
        IsProductProject(project) && !string.IsNullOrWhiteSpace(project.Product?.Path);

    /// <summary>
    /// A product keeps a project page when it has something an engineer would look for: public source or a
    /// docs, API, or examples surface. Private products only get the product page.
    /// </summary>
    private static bool HasProjectPage(ProjectCatalogEntry project)
    {
        if (!HasSeparateProductPage(project))
            return true;
        if (project.Product?.ProjectPage is bool explicitValue)
            return explicitValue;
        if (!string.IsNullOrWhiteSpace(project.GitHubRepo) || !string.IsNullOrWhiteSpace(TryGetProjectDictionaryValue(project.Links, "source")))
            return true;
        return project.Surfaces is not null &&
               new[] { "docs", "apiDotNet", "apiPowerShell", "examples" }.Any(key => project.Surfaces.TryGetValue(key, out var enabled) && enabled);
    }

    private static string? NormalizeProductRoute(string? value)
    {
        value = NormalizeOptionalString(value);
        if (string.IsNullOrWhiteSpace(value))
            return null;
        value = "/" + value.Replace('\\', '/').Trim('/') + "/";
        return value == "//" ? "/" : value;
    }

    private static void NormalizeProductCatalogContract(
        ProjectCatalogEntry project,
        Dictionary<string, string?> links,
        string slug,
        string? productRoute)
    {
        if (!IsProductProject(project))
            return;

        project.Kind = "product";
        project.Brand ??= new ProjectBrandData();
        project.Brand.Accent = NormalizeOptionalString(project.Brand.Accent);
        project.Brand.Icon = NormalizeOptionalString(project.Brand.Icon);
        project.Brand.SocialImage = NormalizeOptionalString(project.Brand.SocialImage);

        project.Product ??= new ProductPresentationData();
        var product = project.Product;
        product.Layout = NormalizeOptionalString(product.Layout);
        product.Category = NormalizeOptionalString(product.Category);
        product.Tagline = NormalizeOptionalString(product.Tagline);
        product.ApplicationCategory = NormalizeOptionalString(product.ApplicationCategory) ?? "UtilitiesApplication";
        product.Availability = (NormalizeOptionalString(product.Availability) ?? "available").ToLowerInvariant();
        product.AvailabilityLabel = NormalizeOptionalString(product.AvailabilityLabel);
        product.Platforms = NormalizeProductStringArray(product.Platforms);

        product.Highlights = (product.Highlights ?? new List<ProductHighlightData>())
            .Where(static highlight => highlight is not null)
            .Select(static highlight =>
            {
                highlight.Title = NormalizeOptionalString(highlight.Title);
                highlight.Text = NormalizeOptionalString(highlight.Text);
                return highlight;
            })
            .Where(static highlight => !string.IsNullOrWhiteSpace(highlight.Title) || !string.IsNullOrWhiteSpace(highlight.Text))
            .ToList();

        product.Media = (product.Media ?? new List<ProductMediaData>())
            .Where(static media => media is not null)
            .Select(static media =>
            {
                media.Src = NormalizeOptionalString(media.Src);
                media.Alt = NormalizeOptionalString(media.Alt);
                media.Caption = NormalizeOptionalString(media.Caption);
                media.Role = NormalizeOptionalString(media.Role)?.ToLowerInvariant();
                media.Frame = (NormalizeOptionalString(media.Frame) ?? "auto").ToLowerInvariant();
                media.Fit = (NormalizeOptionalString(media.Fit) ?? "contain").ToLowerInvariant();
                media.Position = NormalizeOptionalString(media.Position);
                media.Light = NormalizeOptionalString(media.Light);
                media.Dark = NormalizeOptionalString(media.Dark);
                return media;
            })
            .Where(static media => !string.IsNullOrWhiteSpace(media.Src))
            .GroupBy(static media => media.Src!, StringComparer.OrdinalIgnoreCase)
            .Select(static group => group.First())
            .ToList();

        if (product.Media.Count > 0 && !product.Media.Any(static media => media.Role?.Equals("hero", StringComparison.OrdinalIgnoreCase) == true))
        {
            var implicitHero = product.Media.FirstOrDefault(static media => string.IsNullOrWhiteSpace(media.Role));
            if (implicitHero is not null)
                implicitHero.Role = "hero";
        }

        foreach (var media in product.Media.Where(static media => string.IsNullOrWhiteSpace(media.Role)))
            media.Role = "gallery";

        product.Channels = (product.Channels ?? new List<ProductChannelData>())
            .Where(static channel => channel is not null)
            .Select(static channel =>
            {
                channel.Kind = NormalizeOptionalString(channel.Kind);
                if (channel.Kind is not null)
                {
                    var known = ProductChannelLabels.Keys.FirstOrDefault(key => key.Equals(channel.Kind, StringComparison.OrdinalIgnoreCase));
                    if (known is not null)
                        channel.Kind = known;
                }
                channel.Status = (NormalizeOptionalString(channel.Status) ?? "available").ToLowerInvariant();
                channel.Url = NormalizeOptionalString(channel.Url);
                channel.Command = NormalizeOptionalString(channel.Command);
                channel.Note = NormalizeOptionalString(channel.Note);
                channel.Platforms = NormalizeProductStringArray(channel.Platforms);
                channel.Label = NormalizeOptionalString(channel.Label) ??
                                (channel.Kind is not null && ProductChannelLabels.TryGetValue(channel.Kind, out var label) ? label : channel.Kind);
                return channel;
            })
            .Where(static channel => !string.IsNullOrWhiteSpace(channel.Kind))
            .ToList();

        // productRoute is set when the site generates separate product pages (project-catalog productContentRoot).
        product.Path = productRoute is null ? null : NormalizeProductRoute(product.Path) ?? $"{productRoute}{slug}/";
        // Lets themes link a product to its project page, or straight to the product page when there is none.
        product.ProjectPath = productRoute is not null && HasProjectPage(project) ? ResolveProjectHubPath(project, slug) : null;

        product.PrimaryAction = NormalizeProductAction(product.PrimaryAction);
        product.SecondaryAction = NormalizeProductAction(product.SecondaryAction);

        var externalUrl = NormalizeOptionalString(project.ExternalUrl);
        var websiteUrl = TryGetDictionaryValue(links, "website");
        var appStoreUrl = TryGetDictionaryValue(links, "appStore");
        var downloadsUrl = TryGetDictionaryValue(links, "downloads");
        var sourceUrl = TryGetDictionaryValue(links, "source");
        if (product.PrimaryAction is null)
        {
            if (!string.IsNullOrWhiteSpace(externalUrl))
                product.PrimaryAction = new ProductActionData { Label = "Visit product website", Url = externalUrl };
            else if (!string.IsNullOrWhiteSpace(websiteUrl))
                product.PrimaryAction = new ProductActionData { Label = "Visit product website", Url = websiteUrl };
            else if (!string.IsNullOrWhiteSpace(appStoreUrl))
                product.PrimaryAction = new ProductActionData { Label = "Get the app", Url = appStoreUrl };
            else if (!string.IsNullOrWhiteSpace(downloadsUrl))
                product.PrimaryAction = new ProductActionData { Label = "Download", Url = downloadsUrl };
            else if (!string.IsNullOrWhiteSpace(sourceUrl))
                product.PrimaryAction = new ProductActionData { Label = "View source", Url = sourceUrl };
        }

        var secondaryDownloadUrl = appStoreUrl ?? downloadsUrl;
        if (product.SecondaryAction is null &&
            !string.IsNullOrWhiteSpace(secondaryDownloadUrl) &&
            !string.Equals(product.PrimaryAction?.Url, secondaryDownloadUrl, StringComparison.OrdinalIgnoreCase))
        {
            product.SecondaryAction = new ProductActionData
            {
                Label = !string.IsNullOrWhiteSpace(appStoreUrl) ? "View on the App Store" : "Download",
                Url = secondaryDownloadUrl
            };
        }

        if (string.IsNullOrWhiteSpace(product.AvailabilityLabel))
        {
            product.AvailabilityLabel = product.Availability switch
            {
                "coming-soon" => "Coming soon",
                "beta" => "Beta",
                "private" => "Private release",
                "discontinued" => "Discontinued",
                _ => "Available now"
            };
        }

        project.HubPath = string.IsNullOrWhiteSpace(project.HubPath) ? $"/projects/{slug}/" : project.HubPath;
    }

    private static ProductActionData? NormalizeProductAction(ProductActionData? action)
    {
        if (action is null)
            return null;

        action.Label = NormalizeOptionalString(action.Label);
        action.Url = NormalizeOptionalString(action.Url);
        return string.IsNullOrWhiteSpace(action.Label) && string.IsNullOrWhiteSpace(action.Url) ? null : action;
    }

    private static void MergeManifestBrand(ProjectCatalogEntry project, ProjectBrandData manifestBrand)
    {
        project.Brand ??= new ProjectBrandData();
        var target = project.Brand;

        if (!string.IsNullOrWhiteSpace(manifestBrand.Accent))
            target.Accent = manifestBrand.Accent;
        if (!string.IsNullOrWhiteSpace(manifestBrand.Icon))
            target.Icon = manifestBrand.Icon;
        if (manifestBrand.IconWidth > 0)
            target.IconWidth = manifestBrand.IconWidth;
        if (manifestBrand.IconHeight > 0)
            target.IconHeight = manifestBrand.IconHeight;
        if (!string.IsNullOrWhiteSpace(manifestBrand.SocialImage))
            target.SocialImage = manifestBrand.SocialImage;
        if (manifestBrand.SocialImageWidth > 0)
            target.SocialImageWidth = manifestBrand.SocialImageWidth;
        if (manifestBrand.SocialImageHeight > 0)
            target.SocialImageHeight = manifestBrand.SocialImageHeight;
    }

    private static void MergeManifestProduct(ProjectCatalogEntry project, ProductPresentationData manifestProduct)
    {
        project.Product ??= new ProductPresentationData();
        var target = project.Product;

        if (!string.IsNullOrWhiteSpace(manifestProduct.Layout))
            target.Layout = manifestProduct.Layout;
        if (!string.IsNullOrWhiteSpace(manifestProduct.Category))
            target.Category = manifestProduct.Category;
        if (!string.IsNullOrWhiteSpace(manifestProduct.Tagline))
            target.Tagline = manifestProduct.Tagline;
        if (!string.IsNullOrWhiteSpace(manifestProduct.ApplicationCategory))
            target.ApplicationCategory = manifestProduct.ApplicationCategory;
        if (manifestProduct.Platforms is { Length: > 0 })
            target.Platforms = manifestProduct.Platforms;
        if (!string.IsNullOrWhiteSpace(manifestProduct.Availability))
            target.Availability = manifestProduct.Availability;
        if (!string.IsNullOrWhiteSpace(manifestProduct.AvailabilityLabel))
            target.AvailabilityLabel = manifestProduct.AvailabilityLabel;
        if (manifestProduct.PrimaryAction is not null)
            target.PrimaryAction = MergeManifestProductAction(target.PrimaryAction, manifestProduct.PrimaryAction);
        if (manifestProduct.SecondaryAction is not null)
            target.SecondaryAction = MergeManifestProductAction(target.SecondaryAction, manifestProduct.SecondaryAction);
        if (manifestProduct.Highlights is { Count: > 0 })
            target.Highlights = manifestProduct.Highlights;
        if (manifestProduct.Media is { Count: > 0 })
            target.Media = manifestProduct.Media;
        if (manifestProduct.Channels is not null)
            target.Channels = manifestProduct.Channels;
        if (manifestProduct.ProjectPage is not null)
            target.ProjectPage = manifestProduct.ProjectPage;
        if (!string.IsNullOrWhiteSpace(manifestProduct.Path))
            target.Path = manifestProduct.Path;
    }

    private static ProductActionData MergeManifestProductAction(ProductActionData? target, ProductActionData manifestAction)
    {
        target ??= new ProductActionData();
        if (!string.IsNullOrWhiteSpace(manifestAction.Label))
            target.Label = manifestAction.Label;
        if (!string.IsNullOrWhiteSpace(manifestAction.Url))
            target.Url = manifestAction.Url;
        return target;
    }

    private static string[] NormalizeProductStringArray(string[]? values)
    {
        return (values ?? Array.Empty<string>())
            .Where(static value => !string.IsNullOrWhiteSpace(value))
            .Select(static value => value.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static void ValidateProductCatalogContract(
        List<ProjectCatalogFinding> findings,
        ProjectCatalogEntry project,
        string slug,
        string mode,
        string contentMode)
    {
        if (!IsProductProject(project))
            return;

        if (project.Product is null)
        {
            findings.Add(ProjectCatalogFinding.Error("missing-product-presentation", slug, "Product projects must define a product presentation object."));
            return;
        }

        var product = project.Product;
        if (!string.IsNullOrWhiteSpace(product.Layout) &&
            !Regex.IsMatch(product.Layout, "^[A-Za-z0-9][A-Za-z0-9._-]*$", RegexOptions.CultureInvariant))
        {
            findings.Add(ProjectCatalogFinding.Error(
                "invalid-product-layout",
                slug,
                $"Product layout '{product.Layout}' must be a theme layout name containing only letters, digits, dots, underscores, or hyphens."));
        }
        RequireProductValue(findings, slug, "missing-product-category", product.Category, "Product projects must define product.category.");
        RequireProductValue(findings, slug, "missing-product-tagline", product.Tagline, "Product projects must define product.tagline.");
        if (product.Platforms is not { Length: > 0 })
            findings.Add(ProjectCatalogFinding.Error("missing-product-platforms", slug, "Product projects must define at least one product.platforms value."));

        if (!AllowedProductAvailability.Contains(product.Availability ?? string.Empty, StringComparer.OrdinalIgnoreCase))
        {
            findings.Add(ProjectCatalogFinding.Error(
                "invalid-product-availability",
                slug,
                $"Product availability '{product.Availability}' is not supported. Allowed: {string.Join(", ", AllowedProductAvailability)}."));
        }

        if (project.Brand is null)
        {
            findings.Add(ProjectCatalogFinding.Error("missing-product-brand", slug, "Product projects must define brand metadata."));
        }
        else
        {
            RequireProductValue(findings, slug, "missing-product-accent", project.Brand.Accent, "Product projects must define brand.accent.");
            RequireProductValue(findings, slug, "missing-product-icon", project.Brand.Icon, "Product projects must define brand.icon.");
            if (!string.IsNullOrWhiteSpace(project.Brand.Accent) &&
                !Regex.IsMatch(project.Brand.Accent, "^#[0-9a-fA-F]{6}$", RegexOptions.CultureInvariant))
            {
                findings.Add(ProjectCatalogFinding.Error("invalid-product-accent", slug, $"brand.accent '{project.Brand.Accent}' must be a six-digit hexadecimal color such as #3366CC."));
            }

            ValidateProductImageDimensions(findings, slug, "brand.icon", project.Brand.Icon, project.Brand.IconWidth, project.Brand.IconHeight);
            ValidateProductImageDimensions(findings, slug, "brand.socialImage", project.Brand.SocialImage, project.Brand.SocialImageWidth, project.Brand.SocialImageHeight);
        }

        if (product.Media is not { Count: > 0 })
        {
            findings.Add(ProjectCatalogFinding.Error("missing-product-media", slug, "Product projects must define at least one product.media image."));
        }
        else
        {
            var heroCount = 0;
            foreach (var media in product.Media)
            {
                if (string.IsNullOrWhiteSpace(media.Src))
                    continue;

                if (media.Role?.Equals("hero", StringComparison.OrdinalIgnoreCase) == true)
                    heroCount++;
                RequireProductValue(findings, slug, "missing-product-media-alt", media.Alt, $"Product media '{media.Src}' must define meaningful alt text.");
                ValidateProductImageDimensions(findings, slug, $"product.media '{media.Src}'", media.Src, media.Width, media.Height);
                foreach (var variant in new[] { media.Light, media.Dark })
                {
                    if (!string.IsNullOrWhiteSpace(variant) && !IsValidProductViewerSource(variant))
                        findings.Add(ProjectCatalogFinding.Error("invalid-product-image-source", slug, $"Product media variant '{variant}' must be an HTTPS URL or root-relative route."));
                }
                ValidateProductMediaToken(findings, slug, "role", media.Role, AllowedProductMediaRoles, media.Src);
                ValidateProductMediaToken(findings, slug, "frame", media.Frame, AllowedProductMediaFrames, media.Src);
                ValidateProductMediaToken(findings, slug, "fit", media.Fit, AllowedProductMediaFits, media.Src);
            }

            if (heroCount != 1)
                findings.Add(ProjectCatalogFinding.Error("invalid-product-hero-count", slug, $"Product projects must define exactly one hero image; found {heroCount}."));
        }

        ValidateProductAction(findings, slug, "primary", product.PrimaryAction, required: true);
        ValidateProductAction(findings, slug, "secondary", product.SecondaryAction, required: false);

        if (!string.IsNullOrWhiteSpace(product.Path) &&
            !Regex.IsMatch(product.Path, "^/[A-Za-z0-9][A-Za-z0-9/_-]*/$", RegexOptions.CultureInvariant))
        {
            findings.Add(ProjectCatalogFinding.Error("invalid-product-path", slug, $"product.path '{product.Path}' must be a root-relative route such as /products/{slug}/."));
        }

        foreach (var channel in product.Channels ?? new List<ProductChannelData>())
        {
            if (!ProductChannelLabels.ContainsKey(channel.Kind ?? string.Empty))
            {
                findings.Add(ProjectCatalogFinding.Error(
                    "invalid-product-channel-kind",
                    slug,
                    $"Product channel '{channel.Kind}' is not supported. Allowed: {string.Join(", ", ProductChannelLabels.Keys)}."));
            }
            if (!AllowedProductChannelStatuses.Contains(channel.Status ?? string.Empty, StringComparer.OrdinalIgnoreCase))
            {
                findings.Add(ProjectCatalogFinding.Error(
                    "invalid-product-channel-status",
                    slug,
                    $"Product channel '{channel.Kind}' has unsupported status '{channel.Status}'. Allowed: {string.Join(", ", AllowedProductChannelStatuses)}."));
            }
            if (string.IsNullOrWhiteSpace(channel.Url) && string.IsNullOrWhiteSpace(channel.Command) &&
                !string.Equals(channel.Status, "coming-soon", StringComparison.OrdinalIgnoreCase))
            {
                findings.Add(ProjectCatalogFinding.Error("missing-product-channel-target", slug, $"Product channel '{channel.Kind}' must define a url or an install command unless it is coming-soon."));
            }
            if (!string.IsNullOrWhiteSpace(channel.Url) && !IsValidProductViewerSource(channel.Url))
                findings.Add(ProjectCatalogFinding.Error("invalid-product-channel-url", slug, $"Product channel '{channel.Kind}' URL '{channel.Url}' must be an HTTPS URL or root-relative route."));
        }

        foreach (var highlight in product.Highlights ?? new List<ProductHighlightData>())
        {
            RequireProductValue(findings, slug, "missing-product-highlight-title", highlight.Title, "Each product highlight must define a title.");
            RequireProductValue(findings, slug, "missing-product-highlight-text", highlight.Text, $"Product highlight '{highlight.Title}' must define text.");
        }

        var support = TryGetProjectDictionaryValue(project.Links, "support");
        var privacy = TryGetProjectDictionaryValue(project.Links, "privacy");
        if (string.IsNullOrWhiteSpace(support))
            findings.Add(ProjectCatalogFinding.Error("missing-product-support-link", slug, "Product projects must define links.support."));
        if (string.IsNullOrWhiteSpace(privacy))
            findings.Add(ProjectCatalogFinding.Error("missing-product-privacy-link", slug, "Product projects must define links.privacy."));

        if ((mode.Equals("dedicated-external", StringComparison.OrdinalIgnoreCase) || contentMode.Equals("external", StringComparison.OrdinalIgnoreCase)) &&
            string.IsNullOrWhiteSpace(project.ExternalUrl))
        {
            findings.Add(ProjectCatalogFinding.Error("missing-product-website", slug, "Dedicated product projects must define externalUrl."));
        }
    }

    private static bool IsValidProductViewerSource(string value) =>
        !value.Any(char.IsControl) && !value.Contains('\\') && IsValidProjectLinkTarget(value) &&
        (value.StartsWith('/') || Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps);

    private static void ValidateProductImageDimensions(
        List<ProjectCatalogFinding> findings,
        string slug,
        string field,
        string? source,
        int width,
        int height)
    {
        if (string.IsNullOrWhiteSpace(source))
            return;

        if (!IsValidProjectLinkTarget(source))
            findings.Add(ProjectCatalogFinding.Error("invalid-product-image-source", slug, $"{field} source '{source}' must be an absolute URL or root-relative route."));
        if (width <= 0 || height <= 0)
            findings.Add(ProjectCatalogFinding.Error("missing-product-image-dimensions", slug, $"{field} must define positive width and height values so layouts can preserve its aspect ratio."));
    }

    private static void ValidateProductMediaToken(
        List<ProjectCatalogFinding> findings,
        string slug,
        string field,
        string? value,
        IReadOnlyCollection<string> allowed,
        string? source)
    {
        if (allowed.Contains(value ?? string.Empty, StringComparer.OrdinalIgnoreCase))
            return;

        findings.Add(ProjectCatalogFinding.Error(
            $"invalid-product-media-{field}",
            slug,
            $"Product media '{source}' has unsupported {field} '{value}'. Allowed: {string.Join(", ", allowed)}."));
    }

    private static void ValidateProductAction(
        List<ProjectCatalogFinding> findings,
        string slug,
        string name,
        ProductActionData? action,
        bool required)
    {
        if (action is null)
        {
            if (required)
                findings.Add(ProjectCatalogFinding.Error($"missing-product-{name}-action", slug, $"Product projects must define or resolve a {name} action."));
            return;
        }

        RequireProductValue(findings, slug, $"missing-product-{name}-action-label", action.Label, $"Product {name} action must define a label.");
        RequireProductValue(findings, slug, $"missing-product-{name}-action-url", action.Url, $"Product {name} action must define a URL.");
        if (!string.IsNullOrWhiteSpace(action.Url) && !IsValidProjectLinkTarget(action.Url))
            findings.Add(ProjectCatalogFinding.Error($"invalid-product-{name}-action-url", slug, $"Product {name} action URL '{action.Url}' must be absolute or root-relative."));
    }

    private static void RequireProductValue(
        List<ProjectCatalogFinding> findings,
        string slug,
        string code,
        string? value,
        string message)
    {
        if (string.IsNullOrWhiteSpace(value))
            findings.Add(ProjectCatalogFinding.Error(code, slug, message));
    }
}
