using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using HtmlForgeX;
using PowerForge;

namespace PSPublishModule;

/// <summary>
/// Builds the interactive HTML documentation (navigation, rendered Markdown, tables, dependency diagram)
/// from a module's metadata and planned document items.
/// </summary>
internal sealed partial class HtmlExporter
{
    public string Export(ModuleInfoModel module, IEnumerable<DocumentItem> items, string? destinationPath, bool open, Action<string>? log = null,
        IReadOnlyList<DocumentationCommandHelpItem>? commandHelp = null)
    {
        var app = BuildApp(module, items, log, commandHelp);

        log?.Invoke("Finalizing HTML...");
        var html = app.ToHtml();
        var moduleTitle = module?.Name ?? "Module";
        string path = destinationPath ?? Path.Combine(Path.GetTempPath(), $"{Sanitize(moduleTitle)}_{DateTime.Now:yyyyMMdd_HHmmss}.html");
        // If a directory was provided, create a name inside it
        if (Directory.Exists(path))
        {
            path = Path.Combine(path, $"{Sanitize(moduleTitle)}_{DateTime.Now:yyyyMMdd_HHmmss}.html");
        }
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        File.WriteAllText(path, html);

        if (open)
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true });
        }
        return path;
    }

    /// <summary>Builds the documentation: one page per document or command, in reading order.</summary>
    internal static App BuildApp(ModuleInfoModel module, IEnumerable<DocumentItem> items, Action<string>? log = null,
        IReadOnlyList<DocumentationCommandHelpItem>? commandHelp = null)
    {
        var list = items?.ToList() ?? new List<DocumentItem>();
        var pages = new PageSet(module, log);

        // The documentation opens on its first page: the readme or introduction, then the commands. History and license go last.
        var selected = SelectStandardDocuments(module, list, log);
        var opening = selected.Where(IsOpening).ToList();
        if (opening.Count == 0)
            pages.Add(null, "Overview", Icons.InfoCircle, (page, _) => AddModuleInformation(page, module));
        foreach (var item in opening)
            AddDocumentPage(pages, item, item == opening[0]);

        AddCommands(pages, commandHelp);
        foreach (var item in selected.Where(item => !IsOpening(item) && !IsReference(item)))
            AddDocumentPage(pages, item);

        AddFileGroup(pages, "Scripts", Icons.Code, OfKind(list, "SCRIPT"), FileTitle, item => item.Content);
        AddFileGroupBySource(pages, "Documentation", Icons.FileText, OfKind(list, "DOC"), item => item.Content);
        AddFileGroupBySource(pages, "Source docs", Icons.FileText, OfKind(list, "DOCSOURCE"), item => ContentOrFile(item,
            text => RepositoryContentNormalizer.WrapAsSourceCodeBlock(text, "markdown")));
        AddFileGroup(pages, "About", Icons.HelpCircle, ByName(OfKind(list, "ABOUT")), FileTitle, item => ContentOrFile(item, text => $"```text\n{text}\n```"));
        AddFileGroup(pages, "Formats and types", Icons.Table, ByName(OfKind(list, "FORMAT", "TYPE")), FileTitle, item => string.IsNullOrWhiteSpace(item.Content)
            ? ContentOrFile(item, text => RepositoryContentNormalizer.WrapAsSourceCodeBlock(text, "text"))
            : NormalizeSourceLikeMarkdown(item.Content));
        AddFileGroup(pages, "Community", Icons.Users, ByName(OfKind(list, "COMMUNITY")), FileTitle, item => ContentOrFile(item, text => text));

        AddReleases(pages, OfKind(list, "RELEASES").LastOrDefault());
        AddDependencies(pages);
        foreach (var item in selected.Where(IsReference))
            AddDocumentPage(pages, item);

        return pages.App;
    }

    private static readonly string[] GroupedKinds = { "SCRIPT", "DOC", "DOCSOURCE", "ABOUT", "FORMAT", "TYPE", "COMMUNITY", "RELEASES" };

    private static List<DocumentItem> OfKind(IEnumerable<DocumentItem> items, params string[] kinds)
        => items.Where(item => kinds.Contains(item.Kind, StringComparer.OrdinalIgnoreCase)).ToList();

    private static List<DocumentItem> ByName(IEnumerable<DocumentItem> items)
        => items.OrderBy(item => item.FileName ?? item.Title, StringComparer.OrdinalIgnoreCase).ToList();

    private static bool IsOpening(DocumentItem item) => Describe(item).Title is var title && (title.Contains("README") || title.Contains("Introduction"));

    private static bool IsReference(DocumentItem item) => !IsOpening(item) && BaseLabel(item.Title ?? string.Empty, item.FileName) is "CHANGELOG" or "LICENSE";

    // One README, CHANGELOG and LICENSE per source: identical copies are shown once, and the mode decides between local and remote.
    private static List<DocumentItem> SelectStandardDocuments(ModuleInfoModel module, IEnumerable<DocumentItem> items, Action<string>? log)
    {
        var standard = items.Where(item => !GroupedKinds.Contains(item.Kind, StringComparer.OrdinalIgnoreCase));
        var groups = standard.GroupBy(s => BaseLabel(s.Title ?? string.Empty, s.FileName), StringComparer.OrdinalIgnoreCase);
        var selected = new System.Collections.Generic.List<DocumentItem>();
        foreach (var g in groups)
        {
            var label = g.Key;
            if (!(label == "README" || label == "CHANGELOG" || label == "LICENSE"))
            {
                // Non-standard files (should be rare here) - include as-is
                selected.AddRange(g);
                continue;
            }
            var locals = g.Where(x => string.Equals(x.Source, "Local", StringComparison.OrdinalIgnoreCase)).ToList();
            var remotes = g.Where(x => string.Equals(x.Source, "Remote", StringComparison.OrdinalIgnoreCase)).ToList();

            // de-dup identical local copies (if multiple appear)
            if (locals.Count > 1 && !module.ShowDuplicates)
            {
                var first = locals.First();
                var firstN = NormalizeForCompare(first.Content ?? string.Empty);
                var uniq = new System.Collections.Generic.List<DocumentItem> { first };
                foreach (var it in locals.Skip(1))
                {
                    if (NormalizeForCompare(it.Content ?? string.Empty) != firstN) { uniq.Add(it); }
                }
                var removed = locals.Count - uniq.Count;
                if (removed > 0)
                    log?.Invoke($"[INFO] {label}: removed {removed} duplicate Local copy/copies (identical content).");
                locals = uniq;
            }
            // de-dup identical remote copies
            if (remotes.Count > 1 && !module.ShowDuplicates)
            {
                var first = remotes.First();
                var firstN = NormalizeForCompare(first.Content ?? string.Empty);
                var uniq = new System.Collections.Generic.List<DocumentItem> { first };
                foreach (var it in remotes.Skip(1))
                {
                    if (NormalizeForCompare(it.Content ?? string.Empty) != firstN) { uniq.Add(it); }
                }
                var removed = remotes.Count - uniq.Count;
                if (removed > 0)
                    log?.Invoke($"[INFO] {label}: removed {removed} duplicate Remote copy/copies (identical content).");
                remotes = uniq;
            }

            var hasLocal = locals.Count > 0;
            var hasRemote = module.Online && remotes.Count > 0;

            DocumentItem? pickLocal = hasLocal ? locals.First() : null;
            DocumentItem? pickRemote = hasRemote ? remotes.First() : null;

            bool equalLR = false;
            if (pickLocal != null && pickRemote != null)
            {
                equalLR = NormalizeForCompare(pickLocal.Content ?? string.Empty) == NormalizeForCompare(pickRemote.Content ?? string.Empty);
            }

            if (!module.Online)
            {
                // Local-only
                if (pickLocal != null) selected.Add(pickLocal);
                continue;
            }

            switch (module.Mode)
            {
                case DocumentationMode.All:
                    if (pickLocal != null && pickRemote != null)
                    {
                        if (equalLR && !module.ShowDuplicates)
                        {
                            // collapse to one (prefer Local)
                            log?.Invoke($"[INFO] {label}: Remote identical to Local - showing one page (Local).");
                            selected.Add(pickLocal);
                        }
                        else
                        {
                            selected.Add(pickLocal);
                            selected.Add(pickRemote);
                            if (!equalLR)
                                log?.Invoke($"[INFO] {label}: Local and Remote differ - showing both.");
                        }
                    }
                    else if (pickLocal != null) selected.Add(pickLocal);
                    else if (pickRemote != null) selected.Add(pickRemote);
                    break;
                case DocumentationMode.PreferRemote:
                    if (pickRemote != null)
                    {
                        if (pickLocal != null && equalLR && !module.ShowDuplicates)
                            log?.Invoke($"[INFO] {label}: Local identical to Remote - hiding Local (PreferRemote).");
                        selected.Add(pickRemote);
                    }
                    else if (pickLocal != null)
                    {
                        log?.Invoke($"[INFO] {label}: Remote missing - using Local (PreferRemote fallback).");
                        selected.Add(pickLocal);
                    }
                    break;
                default: // PreferLocal
                    if (pickLocal != null)
                    {
                        if (pickRemote != null && equalLR && !module.ShowDuplicates)
                            log?.Invoke($"[INFO] {label}: Remote identical to Local - hiding Remote (PreferLocal).");
                        selected.Add(pickLocal);
                    }
                    else if (pickRemote != null)
                    {
                        log?.Invoke($"[INFO] {label}: Local missing - using Remote (PreferLocal fallback).");
                        selected.Add(pickRemote);
                    }
                    break;
            }
        }
        return selected;
    }

    private static string NormalizeForCompare(string s)
        => string.Join("\n", (s ?? string.Empty).Replace("\r\n","\n").Split('\n').Select(l => l.TrimEnd())).TrimEnd();

    private static string BaseLabel(string t, string? fileName)
    {
        if (!string.IsNullOrEmpty(fileName))
        {
            var fn = (fileName ?? string.Empty).Trim();
            if (fn.StartsWith("README", StringComparison.OrdinalIgnoreCase)) return "README";
            if (fn.StartsWith("CHANGELOG", StringComparison.OrdinalIgnoreCase)) return "CHANGELOG";
            if (fn.StartsWith("LICENSE", StringComparison.OrdinalIgnoreCase)) return "LICENSE";
        }
        if (string.IsNullOrEmpty(t)) return t;
        var u = t.Trim();
        if (u.StartsWith("README", StringComparison.OrdinalIgnoreCase)) return "README";
        if (u.StartsWith("CHANGELOG", StringComparison.OrdinalIgnoreCase)) return "CHANGELOG";
        if (u.StartsWith("LICENSE", StringComparison.OrdinalIgnoreCase)) return "LICENSE";
        return u;
    }

    private static (string Title, Icon Icon) Describe(DocumentItem item)
    {
        // Prefer file name cues. A "(local)" suffix in the title stays; "(remote)" is shown as the page's badge.
        var upper = (item.FileName ?? item.Title ?? item.Kind ?? string.Empty).ToUpperInvariant();
        var title = (item.Title ?? string.Empty).Trim();
        var start = title.IndexOf('(');
        var suffix = start < 0 || title.IndexOf("(remote)", start, StringComparison.OrdinalIgnoreCase) >= 0 ? string.Empty : " " + title.Substring(start);
        if (upper.Contains("README")) return ("README" + suffix, Icons.Book);
        if (upper.Contains("CHANGELOG")) return ("CHANGELOG" + suffix, Icons.History);
        if (upper.Contains("LICENSE")) return ("LICENSE" + suffix, Icons.Certificate);
        if (upper.Contains("UPGRADE")) return ("Upgrade" + suffix, Icons.ArrowUp);
        if (upper.Contains("INTRO")) return ("Introduction" + suffix, Icons.InfoCircle);
        if (upper.Contains("LINKS")) return ("Links", Icons.Link);
        return (item.Title ?? item.Kind ?? "Document", Icons.FileText);
    }

    private static string MakePageTitle(ModuleInfoModel module)
        => string.IsNullOrWhiteSpace(module.Name)
            ? "Module documentation"
            : $"{module.Name} {module.Version}".TrimEnd() + " documentation";

    private static string Sanitize(string s)
    {
        foreach (var c in Path.GetInvalidFileNameChars()) s = s.Replace(c, '_');
        return string.IsNullOrWhiteSpace(s) ? "Document" : s;
    }

    private static string PrepareMarkdown(ModuleInfoModel module, string? markdown)
    {
        var text = ApplyHeadingRules(markdown ?? string.Empty, module.HeadingRules);
        if (!module.DisableTokenizer || text.Length == 0)
            return text;

        var usesCrLf = text.Contains("\r\n", StringComparison.Ordinal);
        var lines = text.Replace("\r\n", "\n").Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            var leading = line.Length - line.TrimStart().Length;
            var trimmed = line.Substring(leading);
            if (trimmed.StartsWith("```", StringComparison.Ordinal) || trimmed.StartsWith("~~~", StringComparison.Ordinal))
            {
                var markerChar = trimmed[0];
                var markerLength = 0;
                while (markerLength < trimmed.Length && trimmed[markerLength] == markerChar)
                    markerLength++;

                if (markerLength >= 3)
                    lines[i] = line.Substring(0, leading) + new string(markerChar, markerLength);
            }
        }

        var prepared = string.Join("\n", lines);
        return usesCrLf ? prepared.Replace("\n", "\r\n") : prepared;
    }

    internal static string PrepareMarkdownForTesting(ModuleInfoModel module, string? markdown)
        => PrepareMarkdown(module, markdown);

    private static string ApplyHeadingRules(string markdown, DocumentationHeadingRules headingRules)
    {
        if (headingRules == DocumentationHeadingRules.None || string.IsNullOrEmpty(markdown))
            return markdown;

        var usesCrLf = markdown.Contains("\r\n", StringComparison.Ordinal);
        var lines = markdown.Replace("\r\n", "\n").Split('\n');
        var output = new List<string>(lines.Length + 8);
        var inFence = false;
        char fenceChar = '\0';
        var fenceLength = 0;

        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            var trimmed = line.TrimStart();
            var markerLength = CountFenceMarker(trimmed, out var markerChar);
            if (markerLength >= 3)
            {
                if (!inFence)
                {
                    inFence = true;
                    fenceChar = markerChar;
                    fenceLength = markerLength;
                }
                else if (markerChar == fenceChar && markerLength >= fenceLength)
                {
                    inFence = false;
                    fenceChar = '\0';
                    fenceLength = 0;
                }

                output.Add(line);
                continue;
            }

            output.Add(line);
            if (inFence)
                continue;

            var level = GetAtxHeadingLevel(trimmed);
            if (level == 1 || (level == 2 && headingRules == DocumentationHeadingRules.H1AndH2))
            {
                var next = NextNonEmpty(lines, i + 1);
                if (!IsHorizontalRule(next))
                {
                    output.Add(string.Empty);
                    output.Add("---");
                    output.Add(string.Empty);
                }
            }
        }

        var prepared = string.Join("\n", output);
        return usesCrLf ? prepared.Replace("\n", "\r\n") : prepared;
    }

    private static int CountFenceMarker(string text, out char markerChar)
    {
        markerChar = '\0';
        if (string.IsNullOrEmpty(text) || (text[0] != '`' && text[0] != '~'))
            return 0;

        markerChar = text[0];
        var length = 0;
        while (length < text.Length && text[length] == markerChar)
            length++;
        return length;
    }

    private static int GetAtxHeadingLevel(string trimmed)
    {
        if (string.IsNullOrEmpty(trimmed) || trimmed[0] != '#')
            return 0;

        var level = 0;
        while (level < trimmed.Length && trimmed[level] == '#')
            level++;

        if (level == 0 || level > 6)
            return 0;

        return level < trimmed.Length && char.IsWhiteSpace(trimmed[level]) ? level : 0;
    }

    private static string? NextNonEmpty(string[] lines, int index)
    {
        for (var i = index; i < lines.Length; i++)
        {
            if (!string.IsNullOrWhiteSpace(lines[i]))
                return lines[i].Trim();
        }

        return null;
    }

    private static bool IsHorizontalRule(string? line)
    {
        if (string.IsNullOrWhiteSpace(line))
            return false;

        var trimmed = line!.Trim();
        if (trimmed.Equals("<hr>", StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("<hr/>", StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("<hr />", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var compact = new string(trimmed.Where(c => !char.IsWhiteSpace(c)).ToArray());
        return compact.Length >= 3
               && compact.All(c => c == compact[0])
               && (compact[0] == '-' || compact[0] == '_' || compact[0] == '*');
    }

}
