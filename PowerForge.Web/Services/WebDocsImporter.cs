using OfficeIMO.Markdown;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace PowerForge.Web;

/// <summary>Publishes selected Markdown guides of a repository as pages of a site.</summary>
public static partial class WebDocsImporter
{
    private const string OwnerFile = ".docs-import";

    // The index cuts an entry at 4,096 characters, which also hold its title and description.
    private const int MaximumSearchTerms = WebSearchIndexPolicy.MaximumSearchTextCharacters - 512;

    /// <summary>Imports one documentation set.</summary>
    /// <param name="options">Manifest, source and targets.</param>
    /// <returns>Counts and warnings.</returns>
    public static WebDocsImportResult Import(WebDocsImportOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return new Session(options).Run();
    }

    private sealed class Section
    {
        internal string Slug = string.Empty;
        internal string Title = string.Empty;
        internal string Description = string.Empty;
        internal string Markdown = string.Empty;
        internal string Url = string.Empty;
    }

    private sealed class Guide
    {
        internal WebDocsImportPage Page = new();
        internal string RepositoryPath = string.Empty;
        internal string Slug = string.Empty;
        internal string Title = string.Empty;
        internal string Description = string.Empty;
        internal string Url = string.Empty;
        internal string Lead = string.Empty;
        internal List<Section> Sections = new();

        // Heading anchors as GitHub writes them, with the address the heading has on the site.
        internal Dictionary<string, string> Anchors = new(StringComparer.OrdinalIgnoreCase);
    }

    private sealed class Session(WebDocsImportOptions options)
    {
        private readonly WebDocsImportManifest _manifest = options.Manifest;
        private readonly string _sourceRoot = Path.GetFullPath(options.SourceRoot);
        private readonly string _repository = options.RepositoryUrl.TrimEnd('/');
        private readonly string _route = "/" + options.Route.Trim('/') + "/";
        private readonly string _assetsRoute = "/" + options.AssetsRoute.Trim('/') + "/";
        private readonly List<string> _warnings = new();
        private readonly Dictionary<string, Guide> _guides = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, string> _images = new(StringComparer.Ordinal);
        private int _pages;

        internal WebDocsImportResult Run()
        {
            Validate();
            var docsRoot = ResolveSource(_manifest.Folder);
            if (!Directory.Exists(docsRoot))
                throw new DirectoryNotFoundException($"docs-import: '{_manifest.Id}' has no folder '{_manifest.Folder}' in {_sourceRoot}.");

            foreach (var page in _manifest.Groups.SelectMany(static group => group.Pages))
            {
                var guide = Read(page);
                if (!_guides.TryAdd(guide.RepositoryPath, guide))
                    throw new InvalidOperationException($"docs-import: '{page.File}' is listed twice in '{_manifest.Id}'.");
            }
            var duplicate = _guides.Values.GroupBy(static guide => guide.Slug, StringComparer.OrdinalIgnoreCase).FirstOrDefault(static group => group.Count() > 1);
            if (duplicate is not null)
                throw new InvalidOperationException($"docs-import: two guides of '{_manifest.Id}' use the address '{duplicate.Key}'.");

            var excluded = _manifest.Exclude.Select(file => Combine(_manifest.Folder, file)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var file in Directory.EnumerateFiles(docsRoot, "*.md", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint }).Order(StringComparer.Ordinal))
            {
                var path = Combine(_manifest.Folder, Path.GetRelativePath(docsRoot, file));
                if (!_guides.ContainsKey(path) && !excluded.Contains(path))
                    _warnings.Add($"{path} is neither published nor excluded.");
            }

            PrepareOwnedFolder(options.ContentRoot);
            PrepareOwnedFolder(options.AssetsRoot);
            var order = 1;
            foreach (var guide in _guides.Values)
                order = Write(guide, order);
            WriteIndex();
            foreach (var image in _images)
            {
                var target = Path.Combine(options.AssetsRoot, image.Value.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(ResolveSource(image.Key), target, overwrite: true);
            }
            WriteMenu();
            return new WebDocsImportResult { Pages = _pages, Images = _images.Count, Warnings = _warnings.ToArray() };
        }

        private void Validate()
        {
            if (!SlugPattern().IsMatch(_manifest.Id))
                throw new InvalidOperationException("docs-import: the manifest needs an id of lower-case letters, digits and hyphens.");
            if (string.IsNullOrWhiteSpace(_manifest.Title))
                throw new InvalidOperationException($"docs-import: '{_manifest.Id}' needs a title.");
            if (string.IsNullOrWhiteSpace(options.Ref))
                throw new InvalidOperationException($"docs-import: '{_manifest.Id}' needs the ref its source was checked out at.");
            if (!Uri.TryCreate(_repository, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
                throw new InvalidOperationException($"docs-import: '{_manifest.Id}' needs an https repository address.");
            if (_manifest.Groups.Length == 0 || _manifest.Groups.Any(static group => string.IsNullOrWhiteSpace(group.Title) || group.Pages.Length == 0))
                throw new InvalidOperationException($"docs-import: every group of '{_manifest.Id}' needs a title and at least one page.");
        }

        private Guide Read(WebDocsImportPage page)
        {
            var guide = new Guide { Page = page, RepositoryPath = Combine(_manifest.Folder, page.File) };
            var file = ResolveSource(guide.RepositoryPath);
            if (!File.Exists(file))
                throw new FileNotFoundException($"docs-import: '{_manifest.Id}' lists '{page.File}', which the source doesn't have.", file);
            guide.Slug = string.IsNullOrWhiteSpace(page.Slug) ? MarkdownRenderer.Slugify(Path.GetFileNameWithoutExtension(page.File)) : page.Slug.Trim();
            if (!SlugPattern().IsMatch(guide.Slug) || guide.Slug == "index")
                throw new InvalidOperationException($"docs-import: '{guide.Slug}' can't be the address of '{page.File}'.");
            guide.Url = _route + guide.Slug + "/";

            var markdown = FrontMatterParser.Parse(File.ReadAllText(file).TrimStart('\uFEFF')).Body.Replace("\r\n", "\n", StringComparison.Ordinal);
            var lines = markdown.Split('\n');
            var headings = ReadHeadings(markdown);
            var first = headings.FirstOrDefault(static heading => heading.Level == 1);
            guide.Title = !string.IsNullOrWhiteSpace(page.Title) ? page.Title : first?.Text ?? Path.GetFileNameWithoutExtension(page.File).Replace('-', ' ');

            // The layout shows the title, so the first heading isn't repeated in the body.
            if (first is not null)
            {
                Array.Fill(lines, string.Empty, first.Line, first.Lines);
                headings.Remove(first);
            }
            var starts = page.Split ? headings.Where(static heading => heading.Level == 2).ToList() : new List<Heading>();
            var leadEnd = starts.Count > 0 ? starts[0].Line : lines.Length;
            var definitions = starts.Count > 0 ? ReadDefinitions(lines) : [];
            guide.Lead = AddDefinitions(Join(lines, 0, leadEnd), definitions);
            guide.Description = !string.IsNullOrWhiteSpace(page.Description) ? page.Description : Describe(guide.Lead, guide.Title);

            var github = new Dictionary<string, int>(StringComparer.Ordinal);
            if (first is not null)
                guide.Anchors[GitHubAnchor(first.Text, github)] = guide.Url;
            AddAnchors(guide, headings.Where(heading => heading.Line < leadEnd), guide.Url, github);

            var slugs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (var index = 0; index < starts.Count; index++)
            {
                var start = starts[index];
                var end = index + 1 < starts.Count ? starts[index + 1].Line : lines.Length;
                var section = new Section { Slug = MarkdownRenderer.Slugify(start.Text), Title = start.Text };
                if (section.Slug.Length == 0 || section.Slug == "index" || !slugs.Add(section.Slug))
                    throw new InvalidOperationException($"docs-import: the section '{start.Text}' of '{page.File}' has no address of its own.");
                section.Url = guide.Url + section.Slug + "/";
                var inner = headings.Where(heading => heading.Line > start.Line && heading.Line < end).ToList();
                // The section heading becomes the page title, so the headings below it move up one level.
                var body = lines[(start.Line + start.Lines)..end];
                foreach (var heading in inner.Where(static heading => heading.Level > 2 && heading.IsAtx))
                    body[heading.Line - start.Line - start.Lines] = RemoveOneMarker(body[heading.Line - start.Line - start.Lines]);
                var text = Join(body, 0, body.Length);
                section.Markdown = AddDefinitions(text, definitions);
                section.Description = Describe(text, section.Title);
                guide.Anchors[GitHubAnchor(start.Text, github)] = section.Url;
                AddAnchors(guide, inner, section.Url, github);
                guide.Sections.Add(section);
            }
            return guide;
        }

        private static void AddAnchors(Guide guide, IEnumerable<Heading> headings, string url, Dictionary<string, int> github)
        {
            // The renderer numbers repeated headings per page: "name", "name-2".
            var used = new HashSet<string>(StringComparer.Ordinal);
            foreach (var heading in headings)
            {
                var id = MarkdownRenderer.CreateHeadingId(WebUtility.HtmlEncode(heading.Text), used);
                guide.Anchors[GitHubAnchor(heading.Text, github)] = url + "#" + id;
            }
        }

        private int Write(Guide guide, int order)
        {
            var split = guide.Sections.Count > 0;
            var lead = MapLinks(guide.Lead, guide);
            if (split)
            {
                var list = new StringBuilder(lead).Append("\n\n");
                foreach (var section in guide.Sections)
                    list.Append(ListItem(section.Title, section.Url, section.Description));
                lead = list.ToString();
            }
            var folder = split ? Path.Combine(options.ContentRoot, guide.Slug) : options.ContentRoot;
            WritePage(Path.Combine(folder, (split ? "index" : guide.Slug) + ".md"), guide.Title, guide.Description, lead, guide, order++, split);
            foreach (var section in guide.Sections)
                WritePage(Path.Combine(folder, section.Slug + ".md"), section.Title, section.Description, MapLinks(section.Markdown, guide), guide, order++, false, guide.Title);
            return order;
        }

        private void WriteIndex()
        {
            var body = new StringBuilder((_manifest.Intro ?? string.Empty).Trim()).Append("\n\n");
            foreach (var group in _manifest.Groups)
            {
                body.Append("## ").Append(group.Title).Append("\n\n");
                foreach (var page in group.Pages)
                {
                    var guide = _guides[Combine(_manifest.Folder, page.File)];
                    body.Append(ListItem(guide.Title, guide.Url, guide.Description));
                }
                body.Append('\n');
            }
            WritePage(Path.Combine(options.ContentRoot, "index.md"), _manifest.Title, _manifest.Description ?? string.Empty, body.ToString(), null, 0, true);
        }

        private void WritePage(string path, string title, string description, string body, Guide? guide, int order, bool list, string? parent = null)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var text = new StringBuilder("---\n");
            void Add(string key, string value) => text.Append(key).Append(": ").Append(JsonSerializer.Serialize(value, WebJson.Options)).Append('\n');
            Add("title", title);
            Add("description", description);
            Add("layout", _manifest.Layout);
            text.Append("order: ").Append(order).Append('\n');
            Add("meta.generated_by", "powerforge.docs-import");
            Add("meta.docs_set", _manifest.Id);
            if (list)
                text.Append("meta.docs_list: true\n");
            if (parent is not null)
                Add("meta.docs_parent", parent);
            if (guide is not null)
            {
                Add("meta.source_url", Blob(guide.RepositoryPath));
                // The set has its own grouped menu; only its first page belongs in the collection's menu.
                text.Append("meta.nav.hidden: true\n");
                var terms = SearchTerms(body);
                if (terms.Length > 0)
                    Add("meta.search_terms", terms);
            }
            text.Append("---\n\n").Append(body.Trim()).Append('\n');
            File.WriteAllText(path, text.ToString(), new UTF8Encoding(false));
            _pages++;
        }

        private void WriteMenu()
        {
            var menu = new WebDocsImportMenu
            {
                Id = _manifest.Id,
                Title = _manifest.Title,
                Url = _route,
                Repository = _repository,
                Ref = options.Ref,
                Groups = _manifest.Groups.Select(group => new WebDocsImportMenuGroup
                {
                    Title = group.Title,
                    Pages = group.Pages.Select(page =>
                    {
                        var guide = _guides[Combine(_manifest.Folder, page.File)];
                        return new WebDocsImportMenuItem
                        {
                            Title = string.IsNullOrWhiteSpace(page.MenuTitle) ? guide.Title : page.MenuTitle,
                            Url = guide.Url,
                            Description = guide.Description,
                            Pages = guide.Sections.Select(static section => new WebDocsImportMenuItem
                            {
                                Title = section.Title,
                                Url = section.Url,
                                Description = section.Description
                            }).ToArray()
                        };
                    }).ToArray()
                }).ToArray()
            };
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(options.MenuPath))!);
            File.WriteAllText(options.MenuPath, JsonSerializer.Serialize(menu, WebJson.Options) + "\n", new UTF8Encoding(false));
        }

        private string MapLinks(string markdown, Guide guide) =>
            MarkdownLinkMapper.Rewrite(markdown, (url, isImage) => Map(url, isImage, guide));

        private string? Map(string url, bool isImage, Guide guide)
        {
            var (path, suffix) = SplitSuffix(url);
            string target;
            if (path.Length == 0)
            {
                target = guide.RepositoryPath;
            }
            else if (path.StartsWith(_repository + "/blob/", StringComparison.OrdinalIgnoreCase) || path.StartsWith(_repository + "/tree/", StringComparison.OrdinalIgnoreCase))
            {
                // A full link to a file of the same repository, on whatever branch, is treated like a relative one when the site has that page.
                // A branch name can contain slashes, so the path is the longest ending that the site knows.
                var rest = Uri.UnescapeDataString(path[(_repository.Length + "/blob/".Length)..]);
                do
                {
                    var slash = rest.IndexOf('/', StringComparison.Ordinal);
                    if (slash < 0)
                        return null;
                    rest = rest[(slash + 1)..];
                }
                while (!_guides.ContainsKey(rest) && FindLink(rest) is null);
                target = rest;
            }
            else if (path.StartsWith('/') || path.StartsWith('\\') || SchemePattern().IsMatch(path))
            {
                return null;
            }
            else
            {
                target = Combine(Path.GetDirectoryName(guide.RepositoryPath)!, Uri.UnescapeDataString(path));
            }

            if (_guides.TryGetValue(target, out var linked))
                return Anchor(linked, suffix, guide);
            if (FindLink(target) is { } mapped)
                return mapped + suffix;
            if (isImage)
            {
                if (!ImageExtensions.Contains(Path.GetExtension(target)))
                    throw new InvalidOperationException($"docs-import: '{guide.RepositoryPath}' shows '{url}' as an image, which it isn't.");
                var local = ResolveSource(target);
                if (!File.Exists(local))
                    throw new FileNotFoundException($"docs-import: '{guide.RepositoryPath}' shows '{url}', which the source doesn't have.", local);
                _images[target] = target;
                return _assetsRoute + string.Join('/', target.Split('/').Select(Uri.EscapeDataString)) + suffix;
            }
            return (path.EndsWith('/') || Directory.Exists(Resolve(target)) ? Tree(target) : Blob(target)) + suffix;
        }

        private string Anchor(Guide linked, string suffix, Guide from)
        {
            var hash = suffix.IndexOf('#', StringComparison.Ordinal);
            if (hash < 0)
                return linked.Url + suffix;
            if (linked.Anchors.TryGetValue(Uri.UnescapeDataString(suffix[(hash + 1)..]), out var address))
                return address.IndexOf('#', StringComparison.Ordinal) is var at and >= 0 ? address.Insert(at, suffix[..hash]) : address + suffix[..hash];
            _warnings.Add($"{from.RepositoryPath} links to {linked.RepositoryPath}{suffix}, which has no such heading.");
            return linked.Url + suffix[..hash];
        }

        private string? FindLink(string target)
        {
            foreach (var link in _manifest.Links)
            {
                var star = link.Key.IndexOf('*', StringComparison.Ordinal);
                if (star < 0)
                {
                    if (string.Equals(link.Key, target, StringComparison.OrdinalIgnoreCase))
                        return link.Value;
                    continue;
                }
                var before = link.Key[..star];
                var after = link.Key[(star + 1)..];
                if (target.Length <= before.Length + after.Length || !target.StartsWith(before, StringComparison.OrdinalIgnoreCase) || !target.EndsWith(after, StringComparison.OrdinalIgnoreCase))
                    continue;
                var name = target[before.Length..^after.Length];
                if (!name.Contains('/', StringComparison.Ordinal))
                    return link.Value.Replace("{name}", name.ToLowerInvariant(), StringComparison.Ordinal);
            }
            return null;
        }

        private string Blob(string path) => $"{_repository}/blob/{options.Ref}/{EscapePath(path)}";

        private string Tree(string path) => $"{_repository}/tree/{options.Ref}/{EscapePath(path)}";

        private static string EscapePath(string path) => string.Join('/', path.Trim('/').Split('/').Select(Uri.EscapeDataString));

        private string Resolve(string repositoryPath) => Path.Combine(_sourceRoot, repositoryPath.Replace('/', Path.DirectorySeparatorChar));

        // A link in the repository could lead to a file elsewhere on this computer, which must not be published.
        private string ResolveSource(string repositoryPath)
        {
            var path = _sourceRoot;
            foreach (var part in repositoryPath.Split('/', StringSplitOptions.RemoveEmptyEntries))
            {
                path = Path.Combine(path, part);
                if (new FileInfo(path).LinkTarget is not null)
                    throw new InvalidOperationException($"docs-import: '{repositoryPath}' is behind a symbolic link, which isn't followed.");
            }
            return path;
        }

        // Joins repository paths and refuses one that leaves the repository.
        private static string Combine(string folder, string path)
        {
            var parts = new List<string>();
            foreach (var part in $"{folder}/{path}".Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries))
            {
                if (part == ".")
                    continue;
                if (part != "..")
                {
                    parts.Add(part);
                    continue;
                }
                if (parts.Count == 0)
                    throw new InvalidOperationException($"docs-import: '{path}' leaves the repository.");
                parts.RemoveAt(parts.Count - 1);
            }
            return string.Join('/', parts);
        }

        private static void PrepareOwnedFolder(string path)
        {
            var folder = Path.GetFullPath(path);
            var owner = Path.Combine(folder, OwnerFile);
            if (Directory.Exists(folder) && Directory.EnumerateFileSystemEntries(folder).Any())
            {
                if (!File.Exists(owner))
                    throw new InvalidOperationException($"docs-import: {folder} has files this task didn't write. Move them or choose another folder.");
                Directory.Delete(folder, recursive: true);
            }
            Directory.CreateDirectory(folder);
            File.WriteAllText(owner, "Generated by the docs-import pipeline task. Every run replaces this folder.\n");
        }
    }

    private sealed record Heading(int Level, string Text, int Line, int Lines, bool IsAtx);

    private static List<Heading> ReadHeadings(string markdown)
    {
        var document = MarkdownDocument.Parse(markdown, new MarkdownLoadOptions { PreserveTrivia = true, DefinitionLists = false, CaptureSyntaxTree = true });
        return document.Blocks.OfType<HeadingBlock>()
            .Where(static heading => heading.SourceSpan.HasValue)
            .Select(static heading =>
            {
                var span = heading.SourceSpan!.Value;
                return new Heading(heading.Level, PlainText(heading.Text), span.StartLine - 1, span.EndLine - span.StartLine + 1, heading.OpeningMarkerSourceSpan.HasValue);
            })
            .ToList();
    }

    // Reference links can be defined anywhere in a guide. Each page of a split guide needs those it uses.
    private static List<(string Label, string Line)> ReadDefinitions(string[] lines)
    {
        var definitions = new List<(string, string)>();
        var fence = false;
        foreach (var line in lines)
        {
            var start = line.TrimStart();
            if (start.StartsWith("```", StringComparison.Ordinal) || start.StartsWith("~~~", StringComparison.Ordinal))
                fence = !fence;
            else if (!fence && DefinitionPattern().Match(line) is { Success: true } match)
                definitions.Add((match.Groups["label"].Value, line));
        }
        return definitions;
    }

    private static string AddDefinitions(string markdown, List<(string Label, string Line)> definitions)
    {
        var missing = definitions.Where(definition =>
            markdown.Contains($"[{definition.Label}]", StringComparison.OrdinalIgnoreCase) &&
            !markdown.Contains(definition.Line, StringComparison.Ordinal)).Select(static definition => definition.Line).ToArray();
        return missing.Length == 0 ? markdown : markdown + "\n\n" + string.Join('\n', missing);
    }

    private static string Join(string[] lines, int start, int end) => string.Join('\n', lines[start..end]).Trim('\n');

    private static string RemoveOneMarker(string line)
    {
        var marker = line.IndexOf('#', StringComparison.Ordinal);
        return marker < 0 ? line : line.Remove(marker, 1);
    }

    private static string ListItem(string title, string url, string description) =>
        $"- [{title.Replace("[", "\\[", StringComparison.Ordinal).Replace("]", "\\]", StringComparison.Ordinal)}]({url})" +
        (description.Length == 0 ? "\n" : $"  \n  {EscapeText(description)}\n");

    private static string EscapeText(string text) => MarkdownCharacters().Replace(text, "\\$0");

    // The first sentence of the first paragraph says what a page is about.
    private static string Describe(string markdown, string title)
    {
        var fence = false;
        var paragraph = new List<string>();
        foreach (var line in markdown.Split('\n'))
        {
            var trimmed = line.Trim();
            if (trimmed.StartsWith("```", StringComparison.Ordinal) || trimmed.StartsWith("~~~", StringComparison.Ordinal))
            {
                if (paragraph.Count > 0)
                    break;
                fence = !fence;
                continue;
            }
            if (fence)
                continue;
            if (trimmed.Length == 0 || trimmed[0] is '#' or '|' or '>' or '!' or '-' or '*' or '<' || char.IsAsciiDigit(trimmed[0]))
            {
                if (paragraph.Count > 0)
                    break;
                continue;
            }
            paragraph.Add(trimmed);
        }
        var text = PlainText(string.Join(' ', paragraph));
        if (text.Length == 0)
            return title;
        var sentence = SentencePattern().Match(text) is { Success: true } match ? match.Value.Trim() : text;
        if (sentence.Length > 200)
            sentence = sentence[..(sentence.LastIndexOf(' ', 199) is var cut and > 0 ? cut : 199)].TrimEnd(',', ';', ':') + "…";
        return sentence.EndsWith(':') ? sentence[..^1] + "." : sentence;
    }

    // Every word of a page once, so the search index finds what the text mentions without carrying the text.
    // Headings come first, then names, numbers and commands: they are what remains when a very long page is cut.
    private static string SearchTerms(string markdown)
    {
        var lines = LinkText().Replace(markdown, "$1").Split('\n');
        var words = lines.OrderByDescending(static line => line.StartsWith('#'))
            .SelectMany(static line => WordPattern().Matches(line).Select(match => (match.Value, Heading: line.StartsWith('#'))))
            .Where(static word => word.Value.Length > 2)
            .OrderBy(static word => word.Heading ? 0 : word.Value.Skip(1).Any(static c => !char.IsLower(c)) || char.IsDigit(word.Value[0]) ? 1 : 2);
        var terms = new StringBuilder(" ");
        foreach (var (value, _) in words)
        {
            // Search looks for parts of words, so "lockout" needs no entry beside "lockouts".
            var word = value.ToLowerInvariant();
            if (terms.Length + word.Length > MaximumSearchTerms)
                break;
            if (!terms.ToString().Contains(word, StringComparison.Ordinal))
                terms.Append(word).Append(' ');
        }
        return terms.ToString().Trim();
    }

    private static string PlainText(string markdown) =>
        MarkupCharacters().Replace(LinkText().Replace(markdown, "$1"), string.Empty).Trim();

    private static string GitHubAnchor(string text, Dictionary<string, int> used)
    {
        var anchor = GitHubDropped().Replace(text.Trim().ToLowerInvariant(), string.Empty).Replace(' ', '-');
        if (!used.TryAdd(anchor, 0))
            return $"{anchor}-{++used[anchor]}";
        return anchor;
    }

    private static (string Path, string Suffix) SplitSuffix(string url)
    {
        var index = url.IndexOfAny(['#', '?']);
        return index < 0 ? (url, string.Empty) : (url[..index], url[index..]);
    }

    private static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase) { ".svg", ".png", ".jpg", ".jpeg", ".gif", ".webp", ".avif" };

    [GeneratedRegex(@"^ {0,3}\[(?<label>[^\]^][^\]]*)\]:\s*\S")]
    private static partial Regex DefinitionPattern();

    [GeneratedRegex("^[a-z0-9]+(?:-[a-z0-9]+)*$")]
    private static partial Regex SlugPattern();

    [GeneratedRegex("^[A-Za-z][A-Za-z0-9+.-]*:")]
    private static partial Regex SchemePattern();

    [GeneratedRegex(@"^.+?[.!?](?=\s|$)")]
    private static partial Regex SentencePattern();

    [GeneratedRegex(@"!?\[([^\]]*)\]\([^)]*\)")]
    private static partial Regex LinkText();

    [GeneratedRegex(@"[\p{L}\p{N}]+(?:[-._][\p{L}\p{N}]+)*")]
    private static partial Regex WordPattern();

    [GeneratedRegex(@"`|\*\*|\*")]
    private static partial Regex MarkupCharacters();

    [GeneratedRegex(@"[\\`*_\[\]<>]")]
    private static partial Regex MarkdownCharacters();

    [GeneratedRegex(@"[^\p{L}\p{M}\p{N}\p{Pc} -]")]
    private static partial Regex GitHubDropped();
}
