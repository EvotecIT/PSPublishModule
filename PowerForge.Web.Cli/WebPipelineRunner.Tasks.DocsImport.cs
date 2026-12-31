using System.Text.Json;
using PowerForge.Web;
using static PowerForge.Web.Cli.WebPipelineStepArgs;

namespace PowerForge.Web.Cli;

internal static partial class WebPipelineRunner
{
    private static void ExecuteDocsImport(JsonElement step, string baseDir, WebPipelineStepResult stepResult)
    {
        var config = ResolvePath(baseDir, GetString(step, "config"));
        if (string.IsNullOrWhiteSpace(config))
            throw new InvalidOperationException("docs-import requires config.");
        var (spec, specPath) = WebSiteSpecLoader.LoadWithPath(config, WebCliJson.Options);
        var siteRoot = WebSitePlanner.Plan(spec, specPath, WebCliJson.Options).RootPath;

        var patterns = GetArrayOfStrings(step, "manifests") ?? (GetString(step, "manifests") is { } single ? [single] : []);
        var manifests = patterns.SelectMany(pattern => ExpandDocsManifests(baseDir, pattern)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (manifests.Length == 0)
            throw new InvalidOperationException("docs-import found no manifest. Set manifests to a file, a list of files or a path with * for a folder name.");

        var contentRoot = GetString(step, "contentRoot") ?? "./content/docs";
        var assetsRoot = GetString(step, "assetsRoot") ?? "./static/docs-assets";
        var menuRoot = GetString(step, "menuRoot") ?? "./data/docs-sets";
        var route = "/" + (GetString(step, "route") ?? "/docs/").Trim('/') + "/";
        var assetsRoute = "/" + (GetString(step, "assetsRoute") ?? "/docs-assets/").Trim('/') + "/";

        var messages = new List<string>();
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in manifests)
        {
            var manifest = JsonSerializer.Deserialize(File.ReadAllText(path), WebCliJson.Context.WebDocsImportManifest)
                ?? throw new InvalidDataException($"docs-import: {path} is empty.");
            if (!ids.Add(manifest.Id))
                throw new InvalidOperationException($"docs-import: two manifests use the id '{manifest.Id}'.");
            var source = (spec.Sources ?? []).FirstOrDefault(item => string.Equals(item.Slug, manifest.Source, StringComparison.OrdinalIgnoreCase))
                ?? throw new InvalidOperationException($"docs-import: '{manifest.Id}' names the source '{manifest.Source}', which is not in Sources of {specPath}.");

            var result = WebDocsImporter.Import(new WebDocsImportOptions
            {
                Manifest = manifest,
                SourceRoot = Path.Combine(siteRoot, GetSourceDestination(spec, source, source.Slug!.Trim())),
                RepositoryUrl = DocsImportRepositoryUrl(source),
                Ref = source.Ref ?? string.Empty,
                ContentRoot = Path.Combine(ResolvePath(baseDir, contentRoot)!, manifest.Id),
                AssetsRoot = Path.Combine(ResolvePath(baseDir, assetsRoot)!, manifest.Id),
                MenuPath = Path.Combine(ResolvePath(baseDir, menuRoot)!, manifest.Id + ".json"),
                Route = route + manifest.Id,
                AssetsRoute = assetsRoute + manifest.Id
            });
            messages.Add($"{manifest.Id} {source.Ref}: {result.Pages} pages, {result.Images} images" +
                         (result.Warnings.Length == 0 ? string.Empty : $", {result.Warnings.Length} warnings: {string.Join(" ", result.Warnings)}"));
        }
        stepResult.Success = true;
        stepResult.Message = "docs-import ok: " + string.Join("; ", messages);
    }

    private static string DocsImportRepositoryUrl(SourceRepoSpec source)
    {
        var repo = source.Repo.Trim().TrimEnd('/');
        if (repo.EndsWith(".git", StringComparison.OrdinalIgnoreCase))
            repo = repo[..^4];
        // git@host:owner/name
        if (!repo.Contains("://", StringComparison.Ordinal) && repo.IndexOf('@', StringComparison.Ordinal) is var at and >= 0 &&
            repo.IndexOf(':', at) is var colon and > 0)
            return $"https://{repo[(at + 1)..colon]}/{repo[(colon + 1)..].TrimStart('/')}";
        // The address is published with every page, so a user name or password in it stays out.
        if (Uri.TryCreate(repo, UriKind.Absolute, out var uri))
            return uri.Scheme == "ssh" ? $"https://{uri.Host}{uri.AbsolutePath}" : $"{uri.Scheme}://{uri.Authority}{uri.AbsolutePath}";
        return repo.Contains("://", StringComparison.Ordinal)
            ? repo
            : (string.IsNullOrWhiteSpace(source.RepoBaseUrl) ? "https://github.com" : source.RepoBaseUrl.TrimEnd('/')) + "/" + repo;
    }

    // A single * stands for one folder name, so a new documentation set needs no pipeline change.
    private static IEnumerable<string> ExpandDocsManifests(string baseDir, string pattern)
    {
        var star = pattern.IndexOf('*', StringComparison.Ordinal);
        if (star < 0)
            return [Path.GetFullPath(Path.Combine(baseDir, pattern))];
        var before = pattern[..star];
        var after = pattern[(star + 1)..];
        if (!before.EndsWith('/') || !after.StartsWith('/') || after.Contains('*', StringComparison.Ordinal))
            throw new InvalidOperationException($"docs-import: '{pattern}' may use one * in place of a folder name.");
        var root = Path.GetFullPath(Path.Combine(baseDir, before));
        return !Directory.Exists(root) ? [] : Directory.EnumerateDirectories(root)
            .Select(folder => Path.GetFullPath(Path.Combine(folder, after[1..])))
            .Where(File.Exists)
            .Order(StringComparer.Ordinal);
    }
}
