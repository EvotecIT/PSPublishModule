namespace PowerForge.Web;

/// <summary>Chooses which Markdown guides of a repository a site publishes, how they are grouped, and where they go.</summary>
public sealed class WebDocsImportManifest
{
    /// <summary>Optional JSON schema reference.</summary>
    [System.Text.Json.Serialization.JsonPropertyName("$schema")]
    public string? Schema { get; set; }

    /// <summary>Name of this documentation set: the menu file name, the route folder and the <c>meta.docs_set</c> value.</summary>
    public string Id { get; set; } = string.Empty;

    /// <summary>Slug of the repository in <see cref="SiteSpec.Sources"/>.</summary>
    public string Source { get; set; } = string.Empty;

    /// <summary>Folder with the guides, relative to the repository root.</summary>
    public string Folder { get; set; } = "Docs";

    /// <summary>Title of the first page, which lists every guide.</summary>
    public string Title { get; set; } = string.Empty;

    /// <summary>Description of the first page.</summary>
    public string? Description { get; set; }

    /// <summary>Optional Markdown shown on the first page above the list of guides.</summary>
    public string? Intro { get; set; }

    /// <summary>Theme layout used by the pages.</summary>
    public string Layout { get; set; } = "docs";

    /// <summary>Guides that are deliberately not published. Links to them go to the repository.</summary>
    public string[] Exclude { get; set; } = Array.Empty<string>();

    /// <summary>Site addresses for repository files that have their own page. <c>*</c> in the key stands for the file name, <c>{name}</c> in the value repeats it in lower case.</summary>
    public Dictionary<string, string> Links { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Groups of guides in reading order.</summary>
    public WebDocsImportGroup[] Groups { get; set; } = Array.Empty<WebDocsImportGroup>();
}

/// <summary>One group of guides in a documentation set.</summary>
public sealed class WebDocsImportGroup
{
    /// <summary>Heading of the group.</summary>
    public string Title { get; set; } = string.Empty;

    /// <summary>Guides in reading order.</summary>
    public WebDocsImportPage[] Pages { get; set; } = Array.Empty<WebDocsImportPage>();
}

/// <summary>One published guide.</summary>
public sealed class WebDocsImportPage
{
    /// <summary>File path relative to the documentation folder.</summary>
    public string File { get; set; } = string.Empty;

    /// <summary>Address segment. The file name is used when empty.</summary>
    public string? Slug { get; set; }

    /// <summary>Page title. The first heading is used when empty.</summary>
    public string? Title { get; set; }

    /// <summary>Shorter title for the menu. The page title is used when empty.</summary>
    public string? MenuTitle { get; set; }

    /// <summary>Page description. The first sentence is used when empty.</summary>
    public string? Description { get; set; }

    /// <summary>Publishes every second-level section on its own page, and keeps a first page that lists them.</summary>
    public bool Split { get; set; }
}

/// <summary>Where a documentation set is read from and written to.</summary>
public sealed class WebDocsImportOptions
{
    /// <summary>Which guides to publish.</summary>
    public WebDocsImportManifest Manifest { get; set; } = new();

    /// <summary>Local checkout of the repository.</summary>
    public string SourceRoot { get; set; } = string.Empty;

    /// <summary>Repository web address, used for links to files the site doesn't publish.</summary>
    public string RepositoryUrl { get; set; } = string.Empty;

    /// <summary>Tag, branch or commit of the checkout.</summary>
    public string Ref { get; set; } = string.Empty;

    /// <summary>Folder that receives this set's generated Markdown. The importer owns it and replaces its content.</summary>
    public string ContentRoot { get; set; } = string.Empty;

    /// <summary>Folder that receives the images the guides use. The importer owns it and replaces its content.</summary>
    public string AssetsRoot { get; set; } = string.Empty;

    /// <summary>File that receives the grouped menu.</summary>
    public string MenuPath { get; set; } = string.Empty;

    /// <summary>Site address of the set, such as <c>/docs/product/</c>.</summary>
    public string Route { get; set; } = string.Empty;

    /// <summary>Site address of the copied images.</summary>
    public string AssetsRoute { get; set; } = string.Empty;
}

/// <summary>Outcome of importing one documentation set.</summary>
public sealed class WebDocsImportResult
{
    /// <summary>Published pages, including the first page.</summary>
    public int Pages { get; set; }

    /// <summary>Copied images.</summary>
    public int Images { get; set; }

    /// <summary>Problems that don't stop the import, such as a guide the manifest doesn't mention.</summary>
    public string[] Warnings { get; set; } = Array.Empty<string>();
}

/// <summary>Grouped menu of one documentation set, for theme templates.</summary>
public sealed class WebDocsImportMenu
{
    /// <summary>Name of the documentation set.</summary>
    public string Id { get; set; } = string.Empty;

    /// <summary>Title of the first page.</summary>
    public string Title { get; set; } = string.Empty;

    /// <summary>Address of the first page.</summary>
    public string Url { get; set; } = string.Empty;

    /// <summary>Repository the guides come from.</summary>
    public string Repository { get; set; } = string.Empty;

    /// <summary>Tag, branch or commit the guides come from.</summary>
    public string Ref { get; set; } = string.Empty;

    /// <summary>Groups in reading order.</summary>
    public WebDocsImportMenuGroup[] Groups { get; set; } = Array.Empty<WebDocsImportMenuGroup>();
}

/// <summary>One group of a documentation menu.</summary>
public sealed class WebDocsImportMenuGroup
{
    /// <summary>Heading of the group.</summary>
    public string Title { get; set; } = string.Empty;

    /// <summary>Pages in reading order.</summary>
    public WebDocsImportMenuItem[] Pages { get; set; } = Array.Empty<WebDocsImportMenuItem>();
}

/// <summary>One page of a documentation menu.</summary>
public sealed class WebDocsImportMenuItem
{
    /// <summary>Menu title.</summary>
    public string Title { get; set; } = string.Empty;

    /// <summary>Page address.</summary>
    public string Url { get; set; } = string.Empty;

    /// <summary>What the page is about.</summary>
    public string Description { get; set; } = string.Empty;

    /// <summary>Pages a split guide consists of.</summary>
    public WebDocsImportMenuItem[] Pages { get; set; } = Array.Empty<WebDocsImportMenuItem>();
}
