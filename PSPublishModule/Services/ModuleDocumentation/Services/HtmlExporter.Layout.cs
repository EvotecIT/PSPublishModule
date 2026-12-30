using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using HtmlForgeX;
using HtmlForgeX.Markdown;
using OfficeIMO.Markdown;
using PowerForge;

namespace PSPublishModule;

internal sealed partial class HtmlExporter
{
    // Longer groups start closed, so what follows them in the navigation stays in view.
    private const int OpenGroupLimit = 15;

    /// <summary>The app being built, its navigation and the page ids already taken.</summary>
    private sealed class PageSet
    {
        private readonly HashSet<string> _ids = new(StringComparer.OrdinalIgnoreCase);

        internal PageSet(ModuleInfoModel module, Action<string>? log)
        {
            Module = module;
            Log = log;
            App = new App(MakePageTitle(module))
            {
                Icon = Icons.Package,
                Theme = new Theme { Mode = ThemeMode.Auto },
                Brand = new Brand { Name = string.IsNullOrWhiteSpace(module.Name) ? "Module documentation" : module.Name },
                Subtitle = string.IsNullOrWhiteSpace(module.Version) ? null : module.Version,
                SearchBar = new AppSearch(),
                // Print uses the pages themselves, so the file doesn't carry every document twice.
                SingleFilePrint = SingleFilePrint.Report
            };
        }

        internal ModuleInfoModel Module { get; }
        internal Action<string>? Log { get; }
        internal App App { get; }

        internal NavigationGroup Group(string label, int count)
        {
            Log?.Invoke($"Adding {label} with {count} items...");
            var group = new NavigationGroup(label) { Collapsible = true, InitiallyOpen = count <= OpenGroupLimit };
            App.Items.Add(group);
            return group;
        }

        /// <summary>Adds a page to a group, or to the navigation itself; the second argument of the callback is the page id.</summary>
        internal AppPage Add(NavigationGroup? group, string title, Icon icon, Action<AppPage, string> compose)
        {
            var id = UniqueId(group?.Label == null ? title : group.Label + "-" + title);
            var page = new AppPage(id, title) { Icon = icon };
            compose(page, id);
            (group?.Items ?? App.Items).Add(page);
            return page;
        }

        private string UniqueId(string text)
        {
            var slug = Regex.Replace(text.ToLowerInvariant(), "[^a-z0-9]+", "-", RegexOptions.CultureInvariant).Trim('-');
            if (slug.Length == 0) slug = "page";
            var id = slug;
            for (var number = 2; !_ids.Add(id); number++) id = slug + "-" + number.ToString(System.Globalization.CultureInfo.InvariantCulture);
            return id;
        }
    }

    private static void AddModuleInformation(Content content, ModuleInfoModel module) => content.Card("Module information", card => card.Facts(facts =>
    {
        facts.Fact("Name", module.Name);
        facts.Fact("Version", module.Version);
        if (!string.IsNullOrWhiteSpace(module.Author)) facts.Fact("Author", module.Author);
        if (!string.IsNullOrWhiteSpace(module.PowerShellVersion)) facts.Fact("Minimum PowerShell version", module.PowerShellVersion);
        if (module.RequireLicenseAcceptance is bool required) facts.Fact("Requires license acceptance", required ? "Yes" : "No", fact => fact.Tone = required ? Tone.Warning : Tone.None);
        if (!string.IsNullOrWhiteSpace(module.ProjectUri)) facts.Fact("Project", module.ProjectUri, fact => fact.Target = WebAddress(module.ProjectUri));
        if (!string.IsNullOrWhiteSpace(module.Description)) facts.Fact("Description", module.Description, fact => fact.Wide = true);
    }));

    private static void AddDocumentPage(PageSet pages, DocumentItem item, bool first = false)
    {
        var (title, icon) = Describe(item);
        pages.Log?.Invoke($"Adding document page: {title} [source: {(string.IsNullOrEmpty(item.Source) ? "unknown" : item.Source)}]");
        var page = pages.Add(null, title, icon, (page, id) =>
        {
            if (first) AddModuleInformation(page, pages.Module);
            AddMarkdown(page, pages.Module, item.Content, id, item);
        });
        if (string.Equals(item.Source, "Local", StringComparison.OrdinalIgnoreCase)) page.Badge = "local";
        else if (string.Equals(item.Source, "Remote", StringComparison.OrdinalIgnoreCase)) page.Badge = "remote";
    }

    private static string FileTitle(DocumentItem item) => string.IsNullOrWhiteSpace(item.FileName) ? item.Title ?? string.Empty : item.FileName!;

    private static string DocumentTitle(DocumentItem item) => string.IsNullOrWhiteSpace(item.FileName) ? Describe(item).Title : item.FileName!;

    private static void AddFileGroup(PageSet pages, string label, Icon icon, IReadOnlyList<DocumentItem> items, Func<DocumentItem, string> title, Func<DocumentItem, string?> markdown)
    {
        if (items.Count == 0) return;
        var group = pages.Group(label, items.Count);
        foreach (var item in items)
            pages.Add(group, title(item), icon, (page, id) => AddMarkdown(page, pages.Module, markdown(item), id, item));
    }

    // Local and repository copies get a group each; a single source needs no label.
    private static void AddFileGroupBySource(PageSet pages, string label, Icon icon, IReadOnlyList<DocumentItem> items, Func<DocumentItem, string?> markdown)
    {
        var local = items.Where(item => string.Equals(item.Source, "Local", StringComparison.OrdinalIgnoreCase)).ToList();
        var repository = items.Where(item => string.Equals(item.Source, "Remote", StringComparison.OrdinalIgnoreCase)).ToList();
        var both = local.Count > 0 && repository.Count > 0;
        AddFileGroup(pages, both ? label + " (local)" : label, icon, local, DocumentTitle, markdown);
        AddFileGroup(pages, both ? label + " (repository)" : label, icon, repository, DocumentTitle, markdown);
    }

    // A repository document has a repository path, which says nothing about this computer.
    private static bool HasLocalFile(DocumentItem item)
        => !string.Equals(item.Source, "Remote", StringComparison.OrdinalIgnoreCase) && File.Exists(item.Path);

    private static string? ContentOrFile(DocumentItem item, Func<string, string> read)
        => string.IsNullOrWhiteSpace(item.Content) && HasLocalFile(item)
            ? read(File.ReadAllText(item.Path!))
            : item.Content;

    // HtmlForgeX keeps the text and pictures of raw HTML and drops its tags, scripts and styles, and never loads a picture from the web.
    private static void AddMarkdown(Content content, ModuleInfoModel module, string? markdown, string anchorPrefix, DocumentItem? item = null)
    {
        var document = MarkdownDocument.Parse(PrepareMarkdown(module, markdown), new MarkdownLoadOptions
        {
            CaptureSyntaxTree = false,
            BaseUri = item?.BaseUri
        });
        var folder = item != null && HasLocalFile(item) ? Path.GetDirectoryName(Path.GetFullPath(item.Path!)) : null;
        content.Markdown(document, options =>
        {
            options.AnchorPrefix = anchorPrefix;
            if (folder != null) options.PictureFolder = folder;
        });
    }

    private static string? WebAddress(string? address)
        => Uri.TryCreate(address, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp) ? address : null;

    private static void AddCommands(PageSet pages, IReadOnlyList<DocumentationCommandHelpItem>? commandHelp)
    {
        var module = pages.Module;
        if (module.SkipCommands)
            return;

        var helpItems = commandHelp ?? new DocumentationCommandHelpCollector().Collect(module, pages.Log, CancellationToken.None);
        if (helpItems.Count == 0)
            return;

        var group = pages.Group("Commands", helpItems.Count);
        foreach (var entry in helpItems)
        {
            var content = entry.Help ?? "No help available.";
            if (entry.Structured)
                content = UseSentenceCaseHeadings(RemoveTitle(content, entry.Command));
            else if (module.HelpAsCode)
                content = $"```powershell\n{content}\n```";
            pages.Add(group, entry.Command, IconForCommand(entry.Command), (page, id) => AddMarkdown(page, module, content, id));
        }
    }

    // The page heading already names the command, so the title that follows the front matter goes.
    private static string RemoveTitle(string markdown, string command)
        => new Regex(@"\A(?<front>\s*(?:---[ \t]*\r?\n[\s\S]*?\n---[ \t]*(?:\r?\n|\z))?\s*)# " + Regex.Escape(command) + @"[ \t]*(?:\r?\n|\z)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant).Replace(markdown, "${front}", 1);

    // External help files need capitalized section names; on the page they read better in sentence case.
    // A fenced block matches as a whole first, so example code is left as written.
    private static readonly Regex HelpHeading = new(
        @"^ {0,3}(?<fence>`{3,}|~{3,})[\s\S]*?(?:^ {0,3}\k<fence>[`~]*[ \t]*\r?$|\z)|^(?<start>## (?=(?:SYNOPSIS|SYNTAX|DESCRIPTION|EXAMPLES|PARAMETERS|INPUTS|OUTPUTS|RELATED LINKS|NOTES)\r?$)[A-Z]|### E(?=XAMPLE \d+\r?$))(?<rest>[^\r\n]*)",
        RegexOptions.Multiline | RegexOptions.CultureInvariant);

    private static string UseSentenceCaseHeadings(string markdown)
        => HelpHeading.Replace(markdown, static match => match.Groups["fence"].Success
            ? match.Value
            : match.Groups["start"].Value + match.Groups["rest"].Value.ToLowerInvariant());

    private static Icon IconForCommand(string name)
    {
        var verb = (name ?? string.Empty).Split('-')[0].ToUpperInvariant();
        return verb switch
        {
            "GET" => Icons.Search,
            "SET" => Icons.Tool,
            "NEW" => Icons.Plus,
            "REMOVE" => Icons.Trash,
            "SHOW" => Icons.Eye,
            "INSTALL" or "IMPORT" => Icons.Download,
            "EXPORT" => Icons.Upload,
            "TEST" => Icons.Checklist,
            "START" => Icons.PlayerPlay,
            "STOP" => Icons.PlayerStop,
            "UPDATE" => Icons.Refresh,
            "INVOKE" => Icons.Bolt,
            _ => Icons.Settings
        };
    }
}
