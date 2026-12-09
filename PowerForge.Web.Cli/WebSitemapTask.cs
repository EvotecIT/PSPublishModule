using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using PowerForge;
using PowerForge.Web;
using static PowerForge.Web.Cli.WebPipelineStepArgs;

namespace PowerForge.Web.Cli;

internal static partial class WebSitemapTask
{
    internal static void ExecuteSitemap(JsonElement step, string baseDir, string lastBuildOutPath, WebPipelineStepResult stepResult)
    {
        var siteRoot = ResolvePath(baseDir, GetString(step, "siteRoot") ?? GetString(step, "site-root"));
        var baseUrl = GetString(step, "baseUrl") ?? GetString(step, "base-url");
        var language = GetString(step, "language") ?? GetString(step, "lang");
        var configPath = ResolvePath(baseDir, GetString(step, "config"));
        if (!string.IsNullOrWhiteSpace(configPath) && File.Exists(configPath))
        {
            var (spec, _) = WebSiteSpecLoader.LoadWithPath(configPath, WebCliJson.Options);
            if (string.IsNullOrWhiteSpace(baseUrl))
                baseUrl = ResolveSitemapBaseUrl(spec, language);
        }

        if (string.IsNullOrWhiteSpace(siteRoot) && !string.IsNullOrWhiteSpace(lastBuildOutPath))
            siteRoot = lastBuildOutPath;

        if (string.IsNullOrWhiteSpace(siteRoot) || string.IsNullOrWhiteSpace(baseUrl))
            throw new InvalidOperationException("sitemap requires siteRoot and baseUrl (or config + prior build output).");

        var entries = GetSitemapEntries(step, "entries");
        var entriesJson = ResolvePath(baseDir,
            GetString(step, "entriesJson") ??
            GetString(step, "entriesFile") ??
            GetString(step, "entries-json") ??
            GetString(step, "entries-file"));
        var includeHtml = GetBool(step, "includeHtmlFiles");
        var includeNoIndexHtml = GetBool(step, "includeNoIndexHtml") ?? GetBool(step, "include-noindex-html");
        var includeText = GetBool(step, "includeTextFiles");
        var includeNoIndexPages = GetBool(step, "includeNoIndexPages") ?? GetBool(step, "include-no-index-pages");
        var noDefaultExclude = GetBool(step, "noDefaultExclude") ?? GetBool(step, "no-default-exclude");
        var excludePatterns = GetArrayOfStrings(step, "excludePatterns") ?? GetArrayOfStrings(step, "exclude-patterns");
        var includeLanguageAlternates = GetBool(step, "includeLanguageAlternates");
        var useGeneratedSitemapMetadata =
            GetBool(step, "useGeneratedSitemapMetadata") ??
            GetBool(step, "use-generated-sitemap-metadata") ??
            (!(GetBool(step, "noGeneratedSitemapMetadata") ??
               GetBool(step, "no-generated-sitemap-metadata") ??
               false));
        var generateBrowserStylesheet =
            GetBool(step, "generateBrowserStylesheet") ??
            GetBool(step, "generate-browser-stylesheet") ??
            GetBool(step, "browserStylesheet") ??
            GetBool(step, "browser-stylesheet");
        var browserStylesheetHref =
            GetString(step, "browserStylesheetHref") ??
            GetString(step, "browser-stylesheet-href");
        var includeGeneratedHtmlRouteInXml =
            GetBool(step, "includeGeneratedHtmlRouteInXml") ??
            GetBool(step, "include-generated-html-route-in-xml") ??
            false;
        var sitemapIndex = ResolvePath(baseDir,
            GetString(step, "sitemapIndex") ??
            GetString(step, "sitemap-index") ??
            GetString(step, "indexOut") ??
            GetString(step, "index-out"));
        var newsOutput = ResolvePath(baseDir,
            GetString(step, "newsOutput") ??
            GetString(step, "newsOut") ??
            GetString(step, "news-output") ??
            GetString(step, "news-out"));
        var newsPaths = GetArrayOfStrings(step, "newsPaths") ?? GetArrayOfStrings(step, "news-paths");
        var newsMetadata = GetSitemapNewsMetadata(step);
        var newsEnabled = IsSitemapNewsEnabled(step);
        var imageOutput = ResolvePath(baseDir,
            GetString(step, "imageOutput") ??
            GetString(step, "imageOut") ??
            GetString(step, "image-output") ??
            GetString(step, "image-out"));
        var imagePaths = GetArrayOfStrings(step, "imagePaths") ?? GetArrayOfStrings(step, "image-paths");
        var imageEnabled = !string.IsNullOrWhiteSpace(imageOutput) ||
                           (imagePaths?.Length ?? 0) > 0;
        var videoOutput = ResolvePath(baseDir,
            GetString(step, "videoOutput") ??
            GetString(step, "videoOut") ??
            GetString(step, "video-output") ??
            GetString(step, "video-out"));
        var videoPaths = GetArrayOfStrings(step, "videoPaths") ?? GetArrayOfStrings(step, "video-paths");
        var videoEnabled = !string.IsNullOrWhiteSpace(videoOutput) ||
                           (videoPaths?.Length ?? 0) > 0;
        var jsonEnabled = GetBool(step, "json") ?? false;
        var jsonOutput = ResolvePath(baseDir,
            GetString(step, "jsonOutput") ??
            GetString(step, "jsonOut") ??
            GetString(step, "json-output") ??
            GetString(step, "json-out"));
        var htmlEnabled = GetBool(step, "html") ?? false;
        var htmlOutput = ResolvePath(baseDir, GetString(step, "htmlOutput") ?? GetString(step, "htmlOut") ?? GetString(step, "html-out"));
        var htmlTemplate = ResolvePath(baseDir, GetString(step, "htmlTemplate") ?? GetString(step, "html-template"));
        var htmlCss = GetString(step, "htmlCss") ?? GetString(step, "html-css");
        var htmlTitle = GetString(step, "htmlTitle") ?? GetString(step, "html-title");
        if (!htmlEnabled)
        {
            htmlEnabled = !string.IsNullOrWhiteSpace(htmlOutput) ||
                          !string.IsNullOrWhiteSpace(htmlTemplate) ||
                          !string.IsNullOrWhiteSpace(htmlCss) ||
                          !string.IsNullOrWhiteSpace(htmlTitle);
        }
        if (!jsonEnabled)
            jsonEnabled = !string.IsNullOrWhiteSpace(jsonOutput) || htmlEnabled;

        var res = WebSitemapGenerator.Generate(new WebSitemapOptions
        {
            SiteRoot = siteRoot,
            BaseUrl = baseUrl,
            OutputPath = ResolvePath(baseDir, GetString(step, "out") ?? GetString(step, "output")),
            ApiSitemapPath = ResolvePath(baseDir, GetString(step, "apiSitemap") ?? GetString(step, "api-sitemap")),
            ExtraPaths = GetArrayOfStrings(step, "extraPaths") ?? GetArrayOfStrings(step, "extra-paths"),
            Entries = entries.Length == 0 ? null : entries,
            EntriesJsonPath = entriesJson,
            UseGeneratedSitemapMetadata = useGeneratedSitemapMetadata,
            IncludeHtmlFiles = includeHtml ?? true,
            IncludeNoIndexHtml = includeNoIndexHtml ?? false,
            UseDefaultExcludePatterns = !(noDefaultExclude ?? false),
            ExcludePatterns = excludePatterns,
            IncludeTextFiles = includeText ?? true,
            IncludeNoIndexPages = includeNoIndexPages ?? false,
            IncludeLanguageAlternates = includeLanguageAlternates ?? true,
            GenerateHtml = htmlEnabled,
            GenerateJson = jsonEnabled,
            JsonOutputPath = jsonOutput,
            HtmlOutputPath = htmlOutput,
            HtmlTemplatePath = htmlTemplate,
            HtmlCssHref = htmlCss,
            HtmlTitle = htmlTitle,
            IncludeGeneratedHtmlRouteInXml = includeGeneratedHtmlRouteInXml,
            GenerateBrowserStylesheet = generateBrowserStylesheet ?? true,
            BrowserStylesheetHref = browserStylesheetHref,
            SitemapIndexPath = sitemapIndex,
            NewsSitemap = !newsEnabled
                ? null
                : new WebSitemapNewsOptions
                {
                    OutputPath = newsOutput,
                    PathPatterns = newsPaths,
                    PublicationName = newsMetadata?.PublicationName,
                    PublicationLanguage = newsMetadata?.PublicationLanguage,
                    Genres = newsMetadata?.Genres,
                    Access = newsMetadata?.Access,
                    Keywords = newsMetadata?.Keywords
                },
            ImageSitemap = !imageEnabled
                ? null
                : new WebSitemapImageOptions
                {
                    OutputPath = imageOutput,
                    PathPatterns = imagePaths
                },
            VideoSitemap = !videoEnabled
                ? null
                : new WebSitemapVideoOptions
                {
                    OutputPath = videoOutput,
                    PathPatterns = videoPaths
                }
        });

        stepResult.Success = true;
        var details = new List<string> { $"{res.UrlCount} urls", $"{res.LastModifiedCount} lastmod" };
        if (!string.IsNullOrWhiteSpace(res.NewsOutputPath))
            details.Add("news");
        if (!string.IsNullOrWhiteSpace(res.ImageOutputPath))
            details.Add("images");
        if (!string.IsNullOrWhiteSpace(res.VideoOutputPath))
            details.Add("videos");
        if (!string.IsNullOrWhiteSpace(res.IndexOutputPath))
            details.Add("index");
        stepResult.Message = $"Sitemap {string.Join(", ", details)}";
        if (res.Warnings is { Length: > 0 })
            stepResult.Message += $"; warnings: {string.Join(" | ", res.Warnings)}";
    }

    internal static string ResolveSitemapBaseUrl(SiteSpec spec, string? language)
    {
        if (spec is null)
            return string.Empty;

        if (spec.Localization?.Enabled == true &&
            spec.Localization.Languages is { Length: > 0 } &&
            !string.IsNullOrWhiteSpace(language))
        {
            var targetLanguage = NormalizeLanguageKey(language);
            foreach (var languageSpec in spec.Localization.Languages)
            {
                if (languageSpec is null || languageSpec.Disabled || string.IsNullOrWhiteSpace(languageSpec.Code))
                    continue;

                var code = NormalizeLanguageKey(languageSpec.Code);
                var prefix = string.IsNullOrWhiteSpace(languageSpec.Prefix)
                    ? code
                    : NormalizeLanguageKey(languageSpec.Prefix);
                if (code.Equals(targetLanguage, StringComparison.OrdinalIgnoreCase) ||
                    prefix.Equals(targetLanguage, StringComparison.OrdinalIgnoreCase))
                {
                    if (!string.IsNullOrWhiteSpace(languageSpec.BaseUrl))
                        return languageSpec.BaseUrl!;
                    break;
                }
            }
        }

        return spec.BaseUrl;
    }

    private static string NormalizeLanguageKey(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return string.Empty;

        return value.Trim().Replace('_', '-').Trim('/').ToLowerInvariant();
    }

    internal static bool IsSitemapNewsEnabled(JsonElement step) =>
        !string.IsNullOrWhiteSpace(GetString(step, "newsOutput") ?? GetString(step, "newsOut") ??
            GetString(step, "news-output") ?? GetString(step, "news-out")) ||
        (GetArrayOfStrings(step, "newsPaths") ?? GetArrayOfStrings(step, "news-paths")) is { Length: > 0 } ||
        GetSitemapNewsMetadata(step) is not null;

    private static WebSitemapNewsOptions? GetSitemapNewsMetadata(JsonElement step)
    {
        if (!TryGetObject(step, "newsMetadata", out var metadata) &&
            !TryGetObject(step, "news-metadata", out metadata))
        {
            return null;
        }

        return new WebSitemapNewsOptions
        {
            PublicationName = GetString(metadata, "publicationName") ??
                              GetString(metadata, "publication-name") ??
                              GetString(metadata, "name"),
            PublicationLanguage = GetString(metadata, "publicationLanguage") ??
                                  GetString(metadata, "publication-language") ??
                                  GetString(metadata, "language"),
            Genres = GetString(metadata, "genres"),
            Access = GetString(metadata, "access"),
            Keywords = GetString(metadata, "keywords")
        };
    }
}
