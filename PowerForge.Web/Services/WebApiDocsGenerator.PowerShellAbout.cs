using System.Text;
using System.Text.RegularExpressions;

namespace PowerForge.Web;

/// <summary>Generates API documentation artifacts from XML docs.</summary>
public static partial class WebApiDocsGenerator
{
    /// <summary>
    /// One headed part of an about topic. The body stays Markdown until the page links are known.
    /// The source title is the heading as the topic writes it, which its links are named after; the page may need another id.
    /// </summary>
    private sealed record ApiTopicSection(string Id, string Title, string Markdown, string SourceTitle);

    /// <summary>The page id behind each heading name that links can use, and the ids of the subheadings in page order.</summary>
    private sealed record AboutTopicAnchors(IReadOnlyDictionary<string, string> PageIds, IReadOnlyList<string> Subheadings);

    private sealed record PowerShellAboutContent(string? Summary, IReadOnlyList<ApiTopicSection> Sections, IReadOnlyList<string> SeeAlso);

    private static readonly Regex AboutHeadingRegex = new(
        @"^ {0,3}(?<level>#{1,6})[ \t]+(?<title>.*?)(?:[ \t]+#+)?[ \t]*$", RegexOptions.Compiled | RegexOptions.CultureInvariant, RegexTimeout);
    private static readonly Regex AboutFenceRegex = new(
        @"^ {0,3}(?<fence>`{3,}|~{3,})", RegexOptions.Compiled | RegexOptions.CultureInvariant, RegexTimeout);
    private static readonly Regex AboutMarkdownLinkRegex = new(
        @"^\[(?<label>[^\]]+)\]\((?<url>[^)\s]+)\)$", RegexOptions.Compiled | RegexOptions.CultureInvariant, RegexTimeout);
    private static readonly Regex AboutLabelledUrlRegex = new(
        @"^(?<label>.*?)[\s:\-]*<?(?<url>https?://[^\s>]+)>?$", RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, RegexTimeout);
    private static readonly Regex AboutHelpNameRegex = new(
        @"^(?:about_[A-Za-z0-9_.-]+|[A-Za-z][A-Za-z0-9]*-[A-Za-z0-9_.]+)$", RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, RegexTimeout);
    private static readonly Regex AboutCodeBlockRegex = new(
        @"<pre[^>]*>\s*<code(?<attrs>[^>]*)>(?<code>.*?)</code>\s*</pre>", RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.Singleline, RegexTimeout);
    private static readonly Regex AboutArticleRegex = new(
        @"\A<article\b[^>]*>(?<body>.*)</article>\z", RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.Singleline, RegexTimeout);
    private static readonly Regex AboutContinuationPromptRegex = new(
        @"(?<=\n)>> ?", RegexOptions.Compiled | RegexOptions.CultureInvariant, RegexTimeout);
    private static readonly Regex AboutLanguageClassRegex = new(
        @"language-(?<name>[A-Za-z0-9_+#-]+)", RegexOptions.Compiled | RegexOptions.CultureInvariant, RegexTimeout);
    private static readonly Regex AboutHeadingIdRegex = new(
        "(?<open><h[1-6][^>]*\\sid=\")(?<id>[^\"]+)(?=\")", RegexOptions.Compiled | RegexOptions.CultureInvariant, RegexTimeout);
    private static readonly Regex AboutDocumentLinkRegex = new(
        "(?<open><a\\b[^>]*?\\shref=\")(?<url>[^\"#]+?)\\.(?:md|markdown|help\\.txt)(?<fragment>#[^\"]*)?(?=\")",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, RegexTimeout);

    private static readonly Regex AboutFragmentLinkRegex = new(
        "(?<open><a\\b[^>]*?\\shref=\"#)(?<id>[^\"]+)(?=\")", RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, RegexTimeout);

    // Existing links, code blocks and headings keep their text; tags are never searched for command names.
    private static readonly Regex AboutLinkableTextRegex = new(
        @"<a\b.*?</a>|<pre\b.*?</pre>|<h[1-6]\b.*?</h[1-6]>|<[^>]+>|(?<name>(?<![\w./\\-])(?:about_[A-Za-z0-9_-]+|[A-Za-z][A-Za-z0-9]*-[A-Za-z0-9_]+)(?![\w/\\-]))",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.Singleline | RegexOptions.IgnoreCase, RegexTimeout);

    /// <summary>
    /// Reads an about topic written as Markdown or as classic help text (TOPIC, SHORT DESCRIPTION, LONG DESCRIPTION).
    /// Both go through the converter that builds the module's own documentation, so a topic reads the same everywhere.
    /// </summary>
    private static PowerShellAboutContent ParsePowerShellAboutContent(string file, string aboutName, string content)
    {
        var isMarkdown = Path.GetExtension(file) is var extension &&
                         (extension.Equals(".md", StringComparison.OrdinalIgnoreCase) ||
                          extension.Equals(".markdown", StringComparison.OrdinalIgnoreCase));
        var converted = isMarkdown
            ? AboutTopicMarkdown.ConvertMarkdown(aboutName, content)
            : AboutTopicMarkdown.Convert(aboutName, content);
        var lines = AboutTopicMarkdown.RemoveYamlFrontMatter(converted.Markdown)
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .Split('\n');

        string? summary = null;
        var seeAlso = new List<string>();
        var sections = new List<ApiTopicSection>();
        var usedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "overview", "see-also", "guides-and-samples", "usage" };
        foreach (var (title, body) in SplitAboutSections(lines, aboutName))
        {
            var markdown = PromoteAboutSubheadings(body);
            if (markdown.Length == 0)
                continue;

            var normalizedTitle = title.Trim().TrimEnd(':').ToUpperInvariant();
            if (normalizedTitle == "TOPIC")
                continue;
            if (normalizedTitle == "SHORT DESCRIPTION" && summary is null)
            {
                summary = GetAboutPlainText(markdown);
                continue;
            }
            if (normalizedTitle is "SEE ALSO" or "RELATED LINKS" && TryParseAboutLinks(markdown, out var links))
            {
                seeAlso.AddRange(links);
                continue;
            }

            var isDescription = normalizedTitle is "" or "CONTENT" or "LONG DESCRIPTION" or "DESCRIPTION";
            var label = isDescription ? "Description" : title.Trim().TrimEnd(':');
            // The description keeps the anchor that about pages have always had.
            var baseId = isDescription ? "remarks" : Slugify(label);
            if (string.IsNullOrWhiteSpace(baseId))
                baseId = "section";
            var id = baseId;
            for (var suffix = 2; !usedIds.Add(id); suffix++)
                id = $"{baseId}-{suffix}";
            sections.Add(new ApiTopicSection(id, label, markdown, title));
        }

        if (summary is null && sections.Count > 0)
        {
            var split = sections[0].Markdown.Split("\n\n", 2, StringSplitOptions.None);
            var isProse = !split[0].StartsWith("    ", StringComparison.Ordinal) && !split[0].StartsWith('\t') &&
                          !AboutFenceRegex.IsMatch(split[0]) && !AboutHeadingRegex.IsMatch(split[0].Split('\n')[0]);
            if (isProse)
            {
                summary = GetAboutPlainText(split[0]);
                // Without its own short description, the opening paragraph moves up unless that would drop its markup.
                if (string.Equals(summary, Regex.Replace(split[0], @"\s+", " ", RegexOptions.CultureInvariant, RegexTimeout).Trim(), StringComparison.Ordinal))
                {
                    var rest = split.Length > 1 ? split[1].Trim('\n') : string.Empty;
                    if (rest.Length == 0)
                        sections.RemoveAt(0);
                    else
                        sections[0] = sections[0] with { Markdown = rest };
                }
            }
        }

        return new PowerShellAboutContent(string.IsNullOrWhiteSpace(summary) ? null : summary, sections, seeAlso);
    }

    private static IEnumerable<(string Title, string[] Body)> SplitAboutSections(IReadOnlyList<string> lines, string aboutName)
    {
        var title = string.Empty;
        var body = new List<string>();
        foreach (var (line, isCode) in ReadAboutLines(lines))
        {
            var heading = isCode ? null : AboutHeadingRegex.Match(line);
            if (heading is not { Success: true } || heading.Groups["level"].Length > 2)
            {
                body.Add(line);
                continue;
            }

            if (body.Any(static text => !string.IsNullOrWhiteSpace(text)))
                yield return (title, body.ToArray());
            body.Clear();
            var headingText = GetAboutPlainText(heading.Groups["title"].Value);
            // The page heading already names the topic.
            title = IsAboutTopicName(headingText, aboutName) ? string.Empty : headingText;
        }

        if (body.Any(static text => !string.IsNullOrWhiteSpace(text)))
            yield return (title, body.ToArray());
    }

    private static bool IsAboutTopicName(string heading, string aboutName)
    {
        static string Key(string value) => new(value.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());
        return Key(heading) == Key(aboutName);
    }

    /// <summary>Pairs every line with whether it belongs to a fenced code block.</summary>
    private static IEnumerable<(string Line, bool IsCode)> ReadAboutLines(IEnumerable<string> lines)
    {
        string? fence = null;
        foreach (var line in lines)
        {
            var match = AboutFenceRegex.Match(line);
            if (fence is null)
            {
                if (match.Success)
                    fence = match.Groups["fence"].Value;
                yield return (line, fence is not null);
                continue;
            }

            yield return (line, true);
            if (match.Success && match.Groups["fence"].Value.StartsWith(fence, StringComparison.Ordinal) && line.Trim().Trim(fence[0]).Length == 0)
                fence = null;
        }
    }

    /// <summary>Help authors title parts of a section with a line in capitals; those lines become headings.</summary>
    private static string PromoteAboutSubheadings(IReadOnlyList<string> body)
    {
        var lines = ReadAboutLines(body).ToArray();
        var output = new StringBuilder();
        for (var index = 0; index < lines.Length; index++)
        {
            var (line, isCode) = lines[index];
            var text = line.Trim();
            var standsAlone = (index == 0 || string.IsNullOrWhiteSpace(lines[index - 1].Line)) &&
                              (index == lines.Length - 1 || string.IsNullOrWhiteSpace(lines[index + 1].Line));
            var isIndentedCode = line.StartsWith("    ", StringComparison.Ordinal) || line.StartsWith('\t');
            var isTitle = !isCode && !isIndentedCode && standsAlone && text.Count(char.IsLetter) >= 4 && char.IsLetterOrDigit(text[0]) &&
                          !text.Contains('_', StringComparison.Ordinal) && !text.EndsWith('.') &&
                          AboutTopicMarkdown.IsAllCapsLike(text);
            output.Append(isTitle ? "### " + text.TrimEnd(':') : line.TrimEnd()).Append('\n');
        }

        // Spaces before the first line stay: they can mark indented code.
        return output.ToString().Trim('\n');
    }

    /// <summary>Prepares every topic for links into it, from its own page and from others.</summary>
    private static void PrepareAboutTopicAnchors(IReadOnlyList<ApiTypeModel> types)
    {
        var topics = new Dictionary<string, AboutTopicAnchors>(StringComparer.OrdinalIgnoreCase);
        foreach (var type in types.Where(static type => type.Kind == "About"))
        {
            topics[type.Slug] = BuildAboutTopicAnchors(type.TopicSections);
            type.TopicAnchors = topics;
        }
    }

    private static AboutTopicAnchors BuildAboutTopicAnchors(IReadOnlyList<ApiTopicSection> sections)
    {
        static string[] HeadingIds(string markdown)
            => AboutHeadingIdRegex.Matches(MarkdownRenderer.RenderToHtml(markdown)).Select(static match => match.Groups["id"].Value).ToArray();

        // Rendered as one document, repeated headings get the numbers that links in the source use.
        var names = HeadingIds(string.Join("\n\n", sections.Select(static section =>
            section.SourceTitle.Length == 0 ? section.Markdown : "## " + section.SourceTitle + "\n\n" + section.Markdown)));
        var usedIds = new HashSet<string>(sections.Select(static section => section.Id), StringComparer.OrdinalIgnoreCase)
        {
            "overview", "see-also", "guides-and-samples", "usage"
        };
        var pageIds = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var subheadings = new List<string>();
        var index = 0;
        void Add(string pageId)
        {
            if (index < names.Length)
                pageIds.TryAdd(names[index++], pageId);
        }

        foreach (var section in sections)
        {
            if (section.SourceTitle.Length > 0)
                Add(section.Id);
            foreach (var heading in HeadingIds(section.Markdown))
            {
                var id = heading;
                for (var suffix = 2; !usedIds.Add(id); suffix++)
                    id = $"{heading}-{suffix}";
                subheadings.Add(id);
                Add(id);
            }
        }

        return new AboutTopicAnchors(pageIds, subheadings);
    }

    private static string GetAboutPlainText(string markdown)
    {
        var html = MarkdownRenderer.RenderToHtml(markdown);
        var text = System.Web.HttpUtility.HtmlDecode(Regex.Replace(html, "<[^>]+>", string.Empty, RegexOptions.CultureInvariant, RegexTimeout));
        return Regex.Replace(text, @"\s+", " ", RegexOptions.CultureInvariant, RegexTimeout).Trim();
    }

    /// <summary>Reads a list of names and links. Text that reads as sentences stays an ordinary section.</summary>
    private static bool TryParseAboutLinks(string markdown, out List<string> links)
    {
        links = new List<string>();
        foreach (var raw in markdown.Split('\n'))
        {
            var line = Regex.Replace(raw.Trim(), @"^(?:[-*+]|\d+[.)])\s+", string.Empty, RegexOptions.CultureInvariant, RegexTimeout).TrimEnd('\\').Trim();
            if (line.Length == 0)
                continue;

            var names = line.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                .Select(static name => name.Trim('`'))
                .ToArray();
            if (names.Length > 0 && names.All(name => AboutHelpNameRegex.IsMatch(name)))
            {
                links.AddRange(names);
                continue;
            }

            var link = AboutMarkdownLinkRegex.Match(line);
            if (!link.Success)
                link = AboutLabelledUrlRegex.Match(line);
            if (!link.Success)
                return false;
            var item = BuildPowerShellLink(link.Groups["label"].Value.Trim('`'), link.Groups["url"].Value);
            if (item is not null)
                links.Add(item);
        }

        return links.Count > 0;
    }

    /// <summary>Writes the sections of an about topic.</summary>
    private static void AppendPowerShellAboutSections(
        HtmlFragmentBuilder html,
        ApiTypeModel type,
        Func<string, string> pageUrl,
        IReadOnlyDictionary<string, string> slugMap)
    {
        var anchors = type.TopicAnchors[type.Slug];
        var subheadings = new Queue<string>(anchors.Subheadings);
        foreach (var section in type.TopicSections)
        {
            var linked = ResolveAboutFragments(
                RenderPowerShellAboutMarkdown(section.Markdown, type, pageUrl, slugMap, subheadings),
                anchors.PageIds);
            html.Line($"<section class=\"about-section\" id=\"{System.Web.HttpUtility.HtmlAttributeEncode(section.Id)}\">");
            using (html.Indent())
            {
                html.Line($"<h2>{System.Web.HttpUtility.HtmlEncode(section.Title)}</h2>");
                // Raw output: indentation added inside a code block would become part of the code.
                html.AppendRaw(linked + Environment.NewLine);
            }
            html.Line("</section>");
        }
    }

    private static string ResolveAboutFragments(string html, IReadOnlyDictionary<string, string> anchors)
        => AboutFragmentLinkRegex.Replace(html, match =>
            match.Groups["open"].Value + (anchors.TryGetValue(match.Groups["id"].Value, out var id) ? id : match.Groups["id"].Value));

    private static string RenderPowerShellAboutMarkdown(
        string markdown,
        ApiTypeModel topic,
        Func<string, string> pageUrl,
        IReadOnlyDictionary<string, string> slugMap,
        Queue<string> subheadings)
    {
        var html = MarkdownRenderer.RenderToHtml(markdown).Trim();
        // The page is already an article; the renderer's own wrapper would nest a second one.
        var wrapped = AboutArticleRegex.Match(html);
        if (wrapped.Success)
            html = wrapped.Groups["body"].Value;
        html = AboutHeadingIdRegex.Replace(html, match => match.Groups["open"].Value + subheadings.Dequeue());

        // Code uses the same markup as command examples, so themes style and copy it the same way.
        html = AboutCodeBlockRegex.Replace(html, match =>
        {
            var language = AboutLanguageClassRegex.Match(match.Groups["attrs"].Value);
            var code = System.Web.HttpUtility.HtmlDecode(match.Groups["code"].Value);
            var languageName = language.Success ? language.Groups["name"].Value : string.Empty;
            if (TrySplitPowerShellPrompt(code, languageName, out _, out _))
                code = AboutContinuationPromptRegex.Replace(code, string.Empty);
            var block = new HtmlFragmentBuilder(initialIndent: 0);
            AppendExampleCodeBlock(
                block,
                code,
                languageName);
            return block.ToString().Trim();
        });

        html = ResolveAboutDocumentLinks(html, topic, pageUrl, slugMap);

        return AboutLinkableTextRegex.Replace(html, match =>
        {
            var name = match.Groups["name"].Value;
            return name.Length == 0 || name.Equals(topic.Name, StringComparison.OrdinalIgnoreCase) || !slugMap.TryGetValue(name, out var slug)
                ? match.Value
                : $"<a href=\"{System.Web.HttpUtility.HtmlAttributeEncode(pageUrl(slug))}\">{name}</a>";
        });
    }

    /// <summary>A See Also entry of a topic, with links to files and headings opening their pages here.</summary>
    private static string RenderAboutRelatedLink(string item, ApiTypeModel topic, Func<string, string> pageUrl, IReadOnlyDictionary<string, string> slugMap)
    {
        var html = ResolveAboutDocumentLinks(RenderPowerShellRelatedLink(item, pageUrl, slugMap), topic, pageUrl, slugMap);
        return topic.TopicAnchors.TryGetValue(topic.Slug, out var anchors) ? ResolveAboutFragments(html, anchors.PageIds) : html;
    }

    /// <summary>Links to the source file of another topic open its page, at the heading they name.</summary>
    private static string ResolveAboutDocumentLinks(
        string html,
        ApiTypeModel topic,
        Func<string, string> pageUrl,
        IReadOnlyDictionary<string, string> slugMap)
        => AboutDocumentLinkRegex.Replace(html, match =>
        {
            var url = match.Groups["url"].Value;
            // Only files next to this topic are pages here; an address elsewhere keeps its target.
            var isLocal = !url.StartsWith('/') && !url.Contains(':', StringComparison.Ordinal);
            var name = Uri.UnescapeDataString(url.Split('/')[^1]);
            if (!isLocal || !slugMap.TryGetValue(name, out var slug))
                return match.Value;
            var fragment = match.Groups["fragment"].Value;
            if (fragment.Length > 1 && topic.TopicAnchors.TryGetValue(slug, out var target) && target.PageIds.TryGetValue(fragment[1..], out var id))
                fragment = "#" + id;
            return match.Groups["open"].Value + System.Web.HttpUtility.HtmlAttributeEncode(pageUrl(slug)) + fragment;
        });
}
