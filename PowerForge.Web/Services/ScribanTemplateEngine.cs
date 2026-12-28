using Scriban;
using Scriban.Runtime;
using Scriban.Parsing;
using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
namespace PowerForge.Web;

internal sealed class ScribanTemplateEngine : ITemplateEngine
{
    private const int RenderCharacterLimit = 32 * 1024 * 1024;
    private static readonly ConcurrentDictionary<string, Template> ParsedTemplateCache = new(StringComparer.Ordinal);
    private static readonly ConditionalWeakTable<IReadOnlyDictionary<string, object?>, ScriptObject> DataScriptCache = new();

    public string Render(string template, ThemeRenderContext context, Func<string, string?> partialResolver)
    {
        // Pages render in parallel and share the site data, which is read-only below its first level. A template
        // that assigns to a nested value fails on it, and renders again with a copy of all the data.
        var shared = ToScriptData(context.Data);
        try
        {
            return Render(template, context, partialResolver, (ScriptObject)shared.Clone(deep: false));
        }
        catch (Scriban.Syntax.ScriptRuntimeException)
        {
            return Render(template, context, partialResolver, (ScriptObject)CopyWritable(shared)!);
        }
    }

    private static string Render(string template, ThemeRenderContext context, Func<string, string?> partialResolver, ScriptObject data)
    {
        if (string.IsNullOrEmpty(template)) return string.Empty;

        var parsed = ParsedTemplateCache.GetOrAdd(template, static text => Template.Parse(text));
        if (parsed.HasErrors)
        {
            var messages = string.Join(Environment.NewLine, parsed.Messages.Select(m => m.Message));
            throw new InvalidOperationException($"Scriban template errors:{Environment.NewLine}{messages}");
        }

        var globals = new ScriptObject();
        globals.Add("site", context.Site);
        globals.Add("page", context.Page);
        globals.Add("items", context.Items);
        globals.Add("content", context.Page.HtmlContent);
        globals.Add("toc", context.Page.TocHtml);
        globals.Add("project", context.Project);
        globals.Add("navigation", context.Navigation);
        globals.Add("localization", context.Localization);
        globals.Add("languages", context.Localization.Languages);
        globals.Add("current_language", context.Localization.Current);
        globals.Add("versioning", context.Versioning);
        globals.Add("versions", context.Versioning.Versions);
        globals.Add("current_version", context.Versioning.Current);
        globals.Add("latest_version", context.Versioning.Latest);
        globals.Add("outputs", context.Outputs);
        globals.Add("feed_url", context.FeedUrl ?? string.Empty);
        globals.Add("breadcrumbs", context.Breadcrumbs);
        globals.Add("shortcode", context.Shortcode);
        globals.Add("taxonomy", context.Taxonomy);
        globals.Add("term", context.Term);
        globals.Add("taxonomy_index", ToTaxonomyIndexScript(context.TaxonomyIndex));
        globals.Add("taxonomy_terms", ToTaxonomyTermsScript(context.TaxonomyTerms));
        globals.Add("taxonomy_term_summary", ToTaxonomyTermSummaryScript(context.TaxonomyTermSummary));
        globals.Add("pagination", ToPaginationScript(context.Pagination));
        globals.Add("assets", new
        {
            css_html = context.CssHtml,
            js_html = context.JsHtml,
            preloads_html = context.PreloadsHtml,
            critical_css_html = context.CriticalCssHtml
        });
        globals.Add("head_html", context.HeadHtml);
        globals.Add("opengraph_html", context.OpenGraphHtml);
        globals.Add("structured_data_html", context.StructuredDataHtml);
        globals.Add("extra_css_html", context.ExtraCssHtml);
        globals.Add("extra_scripts_html", context.ExtraScriptsHtml);
        globals.Add("body_class", context.BodyClass);
        globals.Add("edit_url", context.Page.EditUrl ?? string.Empty);
        globals.Add("data", data);
        globals.Add("canonical_html", context.CanonicalHtml);
        globals.Add("title_html", context.TitleHtml);
        globals.Add("description_meta_html", context.DescriptionMetaHtml);
        globals.Add("site_name", context.Site.Name ?? string.Empty);
        globals.Add("base_url", context.Site.BaseUrl ?? string.Empty);
        globals.Add("current_path", context.CurrentPath);

        // Expose stable, snake_case helpers for themes.
        // Scriban does not support importing instance methods from an object directly (MethodInstance is obsolete),
        // so we register explicit delegates.
        var helpers = new ScribanThemeHelpers(context);
        var pf = new ScriptObject();
        pf.Import("menu", new Func<string?, NavigationMenu?>(helpers.Menu));
        pf.Import("structured_data", new Func<object?, string>(helpers.StructuredData));
        pf.Import("json_string", new Func<string?, string>(helpers.JsonString));
        pf.Import("surface", new Func<string?, NavigationSurfaceRuntime?>(helpers.Surface));
        pf.Import("nav_actions", new Func<string>(helpers.NavActions));
        pf.Add("nav_links", new PfNavLinksFunction(helpers));
        pf.Add("menu_tree", new PfMenuTreeFunction(helpers));
        pf.Add("release_button", new PfReleaseButtonFunction(helpers));
        pf.Add("release_buttons", new PfReleaseButtonsFunction(helpers));
        pf.Add("release_changelog", new PfReleaseChangelogFunction(helpers));
        pf.Add("editorial_cards", new PfEditorialCardsFunction(helpers));
        pf.Add("editorial_pager", new PfEditorialPagerFunction(helpers));
        pf.Add("editorial_post_nav", new PfEditorialPostNavFunction(helpers));
        globals.Add("pf", pf);

        var templateContext = new CachedPartialTemplateContext
        {
            TemplateLoader = new InlineTemplateLoader(partialResolver),
            StrictVariables = false,
            // Nested partials and captures share this budget. The default silently truncates
            // ordinary large galleries; exhaustion must fail the build, not publish broken HTML.
            LimitToString = RenderCharacterLimit,
            OutputLimit = RenderCharacterLimit,
            OnStringLimit = ScriptLimitBehavior.Throw,
            OnOutputLimit = ScriptLimitBehavior.Throw,
            // HTML fragments such as rendered Markdown and code samples already carry
            // intentional whitespace. Scriban's automatic indentation would otherwise
            // inject the template line's leading spaces after every newline in a fragment.
            AutoIndent = false
        };
        // Data-heavy layouts (benchmark tables, catalogs) can exceed Scriban's default of 1000 iterations;
        // sites raise or remove it in site.json rather than restructuring templates around it.
        if (context.Site.Templates?.LoopLimit is int loopLimit)
            templateContext.LoopLimit = loopLimit;
        templateContext.PushGlobal(globals);

        return parsed.Render(templateContext);
    }

    private sealed class PfNavLinksFunction : IScriptCustomFunction
    {
        private readonly ScribanThemeHelpers _helpers;

        public PfNavLinksFunction(ScribanThemeHelpers helpers)
        {
            _helpers = helpers ?? throw new ArgumentNullException(nameof(helpers));
        }

        public int RequiredParameterCount => 0;
        public int ParameterCount => 2;
        public ScriptVarParamKind VarParamKind => ScriptVarParamKind.None;
        public Type ReturnType => typeof(string);

        public ScriptParameterInfo GetParameterInfo(int index)
        {
            return index switch
            {
                0 => new ScriptParameterInfo(typeof(string), "menu_name", "main"),
                1 => new ScriptParameterInfo(typeof(int), "max_depth", 1),
                _ => new ScriptParameterInfo(typeof(object), "arg")
            };
        }

        public object? Invoke(TemplateContext context, Scriban.Syntax.ScriptNode? callerContext, ScriptArray arguments, Scriban.Syntax.ScriptBlockStatement? blockStatement)
        {
            var menu = arguments.Count > 0 ? arguments[0]?.ToString() : "main";
            var depthArg = arguments.Count > 1 ? arguments[1] : null;
            var depth = ScribanThemeHelpers.ParseInt(depthArg, 1);
            return _helpers.NavLinks(menu, depth);
        }

        public ValueTask<object?> InvokeAsync(TemplateContext context, Scriban.Syntax.ScriptNode? callerContext, ScriptArray arguments, Scriban.Syntax.ScriptBlockStatement? blockStatement)
        {
            return new ValueTask<object?>(Invoke(context, callerContext, arguments, blockStatement));
        }
    }

    private sealed class PfMenuTreeFunction : IScriptCustomFunction
    {
        private readonly ScribanThemeHelpers _helpers;

        public PfMenuTreeFunction(ScribanThemeHelpers helpers)
        {
            _helpers = helpers ?? throw new ArgumentNullException(nameof(helpers));
        }

        public int RequiredParameterCount => 0;
        public int ParameterCount => 2;
        public ScriptVarParamKind VarParamKind => ScriptVarParamKind.None;
        public Type ReturnType => typeof(string);

        public ScriptParameterInfo GetParameterInfo(int index)
        {
            return index switch
            {
                0 => new ScriptParameterInfo(typeof(string), "menu_name", "main"),
                1 => new ScriptParameterInfo(typeof(int), "max_depth", 3),
                _ => new ScriptParameterInfo(typeof(object), "arg")
            };
        }

        public object? Invoke(TemplateContext context, Scriban.Syntax.ScriptNode? callerContext, ScriptArray arguments, Scriban.Syntax.ScriptBlockStatement? blockStatement)
        {
            var menu = arguments.Count > 0 ? arguments[0]?.ToString() : "main";
            var depthArg = arguments.Count > 1 ? arguments[1] : null;
            var depth = ScribanThemeHelpers.ParseInt(depthArg, 3);
            return _helpers.MenuTree(menu, depth);
        }

        public ValueTask<object?> InvokeAsync(TemplateContext context, Scriban.Syntax.ScriptNode? callerContext, ScriptArray arguments, Scriban.Syntax.ScriptBlockStatement? blockStatement)
        {
            return new ValueTask<object?>(Invoke(context, callerContext, arguments, blockStatement));
        }
    }

    private sealed class PfReleaseButtonFunction : IScriptCustomFunction
    {
        private readonly ScribanThemeHelpers _helpers;

        public PfReleaseButtonFunction(ScribanThemeHelpers helpers)
        {
            _helpers = helpers ?? throw new ArgumentNullException(nameof(helpers));
        }

        public int RequiredParameterCount => 1;
        public int ParameterCount => 8;
        public ScriptVarParamKind VarParamKind => ScriptVarParamKind.None;
        public Type ReturnType => typeof(string);

        public ScriptParameterInfo GetParameterInfo(int index)
        {
            return index switch
            {
                0 => new ScriptParameterInfo(typeof(string), "product", string.Empty),
                1 => new ScriptParameterInfo(typeof(string), "channel", string.Empty),
                2 => new ScriptParameterInfo(typeof(string), "platform", string.Empty),
                3 => new ScriptParameterInfo(typeof(string), "arch", string.Empty),
                4 => new ScriptParameterInfo(typeof(string), "kind", string.Empty),
                5 => new ScriptParameterInfo(typeof(string), "label", string.Empty),
                6 => new ScriptParameterInfo(typeof(string), "css_class", string.Empty),
                7 => new ScriptParameterInfo(typeof(string), "data_path", string.Empty),
                _ => new ScriptParameterInfo(typeof(object), "arg")
            };
        }

        public object? Invoke(TemplateContext context, Scriban.Syntax.ScriptNode? callerContext, ScriptArray arguments, Scriban.Syntax.ScriptBlockStatement? blockStatement)
        {
            var product = arguments.Count > 0 ? arguments[0]?.ToString() : null;
            var channel = arguments.Count > 1 ? arguments[1]?.ToString() : null;
            var platform = arguments.Count > 2 ? arguments[2]?.ToString() : null;
            var arch = arguments.Count > 3 ? arguments[3]?.ToString() : null;
            var kind = arguments.Count > 4 ? arguments[4]?.ToString() : null;
            var label = arguments.Count > 5 ? arguments[5]?.ToString() : null;
            var cssClass = arguments.Count > 6 ? arguments[6]?.ToString() : null;
            var dataPath = arguments.Count > 7 ? arguments[7]?.ToString() : null;
            return _helpers.ReleaseButton(product, channel, platform, arch, kind, label, cssClass, dataPath);
        }

        public ValueTask<object?> InvokeAsync(TemplateContext context, Scriban.Syntax.ScriptNode? callerContext, ScriptArray arguments, Scriban.Syntax.ScriptBlockStatement? blockStatement)
        {
            return new ValueTask<object?>(Invoke(context, callerContext, arguments, blockStatement));
        }
    }

    private sealed class PfReleaseButtonsFunction : IScriptCustomFunction
    {
        private readonly ScribanThemeHelpers _helpers;

        public PfReleaseButtonsFunction(ScribanThemeHelpers helpers)
        {
            _helpers = helpers ?? throw new ArgumentNullException(nameof(helpers));
        }

        public int RequiredParameterCount => 1;
        public int ParameterCount => 9;
        public ScriptVarParamKind VarParamKind => ScriptVarParamKind.None;
        public Type ReturnType => typeof(string);

        public ScriptParameterInfo GetParameterInfo(int index)
        {
            return index switch
            {
                0 => new ScriptParameterInfo(typeof(string), "product", string.Empty),
                1 => new ScriptParameterInfo(typeof(string), "channel", string.Empty),
                2 => new ScriptParameterInfo(typeof(int), "limit", 0),
                3 => new ScriptParameterInfo(typeof(string), "group_by", string.Empty),
                4 => new ScriptParameterInfo(typeof(string), "platform", string.Empty),
                5 => new ScriptParameterInfo(typeof(string), "arch", string.Empty),
                6 => new ScriptParameterInfo(typeof(string), "kind", string.Empty),
                7 => new ScriptParameterInfo(typeof(string), "css_class", string.Empty),
                8 => new ScriptParameterInfo(typeof(string), "data_path", string.Empty),
                _ => new ScriptParameterInfo(typeof(object), "arg")
            };
        }

        public object? Invoke(TemplateContext context, Scriban.Syntax.ScriptNode? callerContext, ScriptArray arguments, Scriban.Syntax.ScriptBlockStatement? blockStatement)
        {
            var product = arguments.Count > 0 ? arguments[0]?.ToString() : null;
            var channel = arguments.Count > 1 ? arguments[1]?.ToString() : null;
            var limit = arguments.Count > 2 ? ScribanThemeHelpers.ParseInt(arguments[2], 0) : 0;
            var groupBy = arguments.Count > 3 ? arguments[3]?.ToString() : null;
            var platform = arguments.Count > 4 ? arguments[4]?.ToString() : null;
            var arch = arguments.Count > 5 ? arguments[5]?.ToString() : null;
            var kind = arguments.Count > 6 ? arguments[6]?.ToString() : null;
            var cssClass = arguments.Count > 7 ? arguments[7]?.ToString() : null;
            var dataPath = arguments.Count > 8 ? arguments[8]?.ToString() : null;
            return _helpers.ReleaseButtons(product, channel, limit, groupBy, platform, arch, kind, cssClass, dataPath);
        }

        public ValueTask<object?> InvokeAsync(TemplateContext context, Scriban.Syntax.ScriptNode? callerContext, ScriptArray arguments, Scriban.Syntax.ScriptBlockStatement? blockStatement)
        {
            return new ValueTask<object?>(Invoke(context, callerContext, arguments, blockStatement));
        }
    }

    private sealed class PfReleaseChangelogFunction : IScriptCustomFunction
    {
        private readonly ScribanThemeHelpers _helpers;

        public PfReleaseChangelogFunction(ScribanThemeHelpers helpers)
        {
            _helpers = helpers ?? throw new ArgumentNullException(nameof(helpers));
        }

        public int RequiredParameterCount => 0;
        public int ParameterCount => 7;
        public ScriptVarParamKind VarParamKind => ScriptVarParamKind.None;
        public Type ReturnType => typeof(string);

        public ScriptParameterInfo GetParameterInfo(int index)
        {
            return index switch
            {
                0 => new ScriptParameterInfo(typeof(string), "product", string.Empty),
                1 => new ScriptParameterInfo(typeof(int), "limit", 20),
                2 => new ScriptParameterInfo(typeof(bool), "include_preview", true),
                3 => new ScriptParameterInfo(typeof(string), "css_class", string.Empty),
                4 => new ScriptParameterInfo(typeof(string), "data_path", string.Empty),
                5 => new ScriptParameterInfo(typeof(bool), "include_links", true),
                6 => new ScriptParameterInfo(typeof(bool), "include_assets", true),
                _ => new ScriptParameterInfo(typeof(object), "arg")
            };
        }

        public object? Invoke(TemplateContext context, Scriban.Syntax.ScriptNode? callerContext, ScriptArray arguments, Scriban.Syntax.ScriptBlockStatement? blockStatement)
        {
            var product = arguments.Count > 0 ? arguments[0]?.ToString() : null;
            var limit = arguments.Count > 1 ? ScribanThemeHelpers.ParseInt(arguments[1], 20) : 20;
            var includePreview = arguments.Count > 2 ? ScribanThemeHelpers.ParseBool(arguments[2], true) : true;
            var cssClass = arguments.Count > 3 ? arguments[3]?.ToString() : null;
            var dataPath = arguments.Count > 4 ? arguments[4]?.ToString() : null;
            var includeLinks = arguments.Count > 5 ? ScribanThemeHelpers.ParseBool(arguments[5], true) : true;
            var includeAssets = arguments.Count > 6 ? ScribanThemeHelpers.ParseBool(arguments[6], true) : true;
            return _helpers.ReleaseChangelog(product, limit, includePreview, cssClass, dataPath, includeLinks, includeAssets);
        }

        public ValueTask<object?> InvokeAsync(TemplateContext context, Scriban.Syntax.ScriptNode? callerContext, ScriptArray arguments, Scriban.Syntax.ScriptBlockStatement? blockStatement)
        {
            return new ValueTask<object?>(Invoke(context, callerContext, arguments, blockStatement));
        }
    }

    private sealed class PfEditorialCardsFunction : IScriptCustomFunction
    {
        private readonly ScribanThemeHelpers _helpers;

        public PfEditorialCardsFunction(ScribanThemeHelpers helpers)
        {
            _helpers = helpers ?? throw new ArgumentNullException(nameof(helpers));
        }

        public int RequiredParameterCount => 0;
        public int ParameterCount => 13;
        public ScriptVarParamKind VarParamKind => ScriptVarParamKind.None;
        public Type ReturnType => typeof(string);

        public ScriptParameterInfo GetParameterInfo(int index)
        {
            return index switch
            {
                0 => new ScriptParameterInfo(typeof(int), "max_items", 0),
                1 => new ScriptParameterInfo(typeof(int), "excerpt_length", 160),
                2 => new ScriptParameterInfo(typeof(bool), "show_collection", true),
                3 => new ScriptParameterInfo(typeof(bool), "show_date", true),
                4 => new ScriptParameterInfo(typeof(bool), "show_tags", true),
                5 => new ScriptParameterInfo(typeof(bool), "show_image", true),
                6 => new ScriptParameterInfo(typeof(string), "image_aspect", string.Empty),
                7 => new ScriptParameterInfo(typeof(string), "fallback_image", string.Empty),
                8 => new ScriptParameterInfo(typeof(string), "variant", string.Empty),
                9 => new ScriptParameterInfo(typeof(string), "grid_class", string.Empty),
                10 => new ScriptParameterInfo(typeof(string), "card_class", string.Empty),
                11 => new ScriptParameterInfo(typeof(object), "show_categories", null),
                12 => new ScriptParameterInfo(typeof(object), "link_taxonomy", null),
                _ => new ScriptParameterInfo(typeof(object), "arg")
            };
        }

        public object? Invoke(TemplateContext context, Scriban.Syntax.ScriptNode? callerContext, ScriptArray arguments, Scriban.Syntax.ScriptBlockStatement? blockStatement)
        {
            var maxItems = arguments.Count > 0 ? ScribanThemeHelpers.ParseInt(arguments[0], 0) : 0;
            var excerptLength = arguments.Count > 1 ? ScribanThemeHelpers.ParseInt(arguments[1], 160) : 160;
            var showCollection = arguments.Count > 2 ? ScribanThemeHelpers.ParseBool(arguments[2], true) : true;
            var showDate = arguments.Count > 3 ? ScribanThemeHelpers.ParseBool(arguments[3], true) : true;
            var showTags = arguments.Count > 4 ? ScribanThemeHelpers.ParseBool(arguments[4], true) : true;
            var showImage = arguments.Count > 5 ? ScribanThemeHelpers.ParseBool(arguments[5], true) : true;
            var imageAspect = arguments.Count > 6 ? arguments[6]?.ToString() : null;
            var fallbackImage = arguments.Count > 7 ? arguments[7]?.ToString() : null;
            var variant = arguments.Count > 8 ? arguments[8]?.ToString() : null;
            var gridClass = arguments.Count > 9 ? arguments[9]?.ToString() : null;
            var cardClass = arguments.Count > 10 ? arguments[10]?.ToString() : null;
            var showCategoriesArg = arguments.Count > 11 ? arguments[11] : null;
            var linkTaxonomyArg = arguments.Count > 12 ? arguments[12] : null;
            bool? showCategories = showCategoriesArg is null
                ? null
                : ScribanThemeHelpers.ParseBool(showCategoriesArg, false);
            bool? linkTaxonomy = linkTaxonomyArg is null
                ? null
                : ScribanThemeHelpers.ParseBool(linkTaxonomyArg, false);
            return _helpers.EditorialCards(maxItems, excerptLength, showCollection, showDate, showTags, showImage, imageAspect, fallbackImage, variant, gridClass, cardClass, showCategories, linkTaxonomy);
        }

        public ValueTask<object?> InvokeAsync(TemplateContext context, Scriban.Syntax.ScriptNode? callerContext, ScriptArray arguments, Scriban.Syntax.ScriptBlockStatement? blockStatement)
        {
            return new ValueTask<object?>(Invoke(context, callerContext, arguments, blockStatement));
        }
    }

    private sealed class PfEditorialPostNavFunction : IScriptCustomFunction
    {
        private readonly ScribanThemeHelpers _helpers;

        public PfEditorialPostNavFunction(ScribanThemeHelpers helpers)
        {
            _helpers = helpers ?? throw new ArgumentNullException(nameof(helpers));
        }

        public int RequiredParameterCount => 0;
        public int ParameterCount => 6;
        public ScriptVarParamKind VarParamKind => ScriptVarParamKind.None;
        public Type ReturnType => typeof(string);

        public ScriptParameterInfo GetParameterInfo(int index)
        {
            return index switch
            {
                0 => new ScriptParameterInfo(typeof(string), "back_label", "Back to list"),
                1 => new ScriptParameterInfo(typeof(string), "newer_label", "Newer post"),
                2 => new ScriptParameterInfo(typeof(string), "older_label", "Older post"),
                3 => new ScriptParameterInfo(typeof(string), "related_heading", "Related posts"),
                4 => new ScriptParameterInfo(typeof(int), "related_count", 3),
                5 => new ScriptParameterInfo(typeof(string), "css_class", "pf-post-nav"),
                _ => new ScriptParameterInfo(typeof(object), "arg")
            };
        }

        public object? Invoke(TemplateContext context, Scriban.Syntax.ScriptNode? callerContext, ScriptArray arguments, Scriban.Syntax.ScriptBlockStatement? blockStatement)
        {
            var backLabel = arguments.Count > 0 ? arguments[0]?.ToString() : "Back to list";
            var newerLabel = arguments.Count > 1 ? arguments[1]?.ToString() : "Newer post";
            var olderLabel = arguments.Count > 2 ? arguments[2]?.ToString() : "Older post";
            var relatedHeading = arguments.Count > 3 ? arguments[3]?.ToString() : "Related posts";
            var relatedCount = arguments.Count > 4 ? ScribanThemeHelpers.ParseInt(arguments[4], 3) : 3;
            var cssClass = arguments.Count > 5 ? arguments[5]?.ToString() : "pf-post-nav";
            return _helpers.EditorialPostNav(
                backLabel ?? "Back to list",
                newerLabel ?? "Newer post",
                olderLabel ?? "Older post",
                relatedHeading ?? "Related posts",
                relatedCount,
                cssClass ?? "pf-post-nav");
        }

        public ValueTask<object?> InvokeAsync(TemplateContext context, Scriban.Syntax.ScriptNode? callerContext, ScriptArray arguments, Scriban.Syntax.ScriptBlockStatement? blockStatement)
        {
            return new ValueTask<object?>(Invoke(context, callerContext, arguments, blockStatement));
        }
    }

    private sealed class PfEditorialPagerFunction : IScriptCustomFunction
    {
        private readonly ScribanThemeHelpers _helpers;

        public PfEditorialPagerFunction(ScribanThemeHelpers helpers)
        {
            _helpers = helpers ?? throw new ArgumentNullException(nameof(helpers));
        }

        public int RequiredParameterCount => 0;
        public int ParameterCount => 3;
        public ScriptVarParamKind VarParamKind => ScriptVarParamKind.None;
        public Type ReturnType => typeof(string);

        public ScriptParameterInfo GetParameterInfo(int index)
        {
            return index switch
            {
                0 => new ScriptParameterInfo(typeof(string), "newer_label", "Newer posts"),
                1 => new ScriptParameterInfo(typeof(string), "older_label", "Older posts"),
                2 => new ScriptParameterInfo(typeof(string), "css_class", "pf-pagination"),
                _ => new ScriptParameterInfo(typeof(object), "arg")
            };
        }

        public object? Invoke(TemplateContext context, Scriban.Syntax.ScriptNode? callerContext, ScriptArray arguments, Scriban.Syntax.ScriptBlockStatement? blockStatement)
        {
            var newer = arguments.Count > 0 ? arguments[0]?.ToString() : "Newer posts";
            var older = arguments.Count > 1 ? arguments[1]?.ToString() : "Older posts";
            var css = arguments.Count > 2 ? arguments[2]?.ToString() : "pf-pagination";
            return _helpers.EditorialPager(newer ?? "Newer posts", older ?? "Older posts", css ?? "pf-pagination");
        }

        public ValueTask<object?> InvokeAsync(TemplateContext context, Scriban.Syntax.ScriptNode? callerContext, ScriptArray arguments, Scriban.Syntax.ScriptBlockStatement? blockStatement)
        {
            return new ValueTask<object?>(Invoke(context, callerContext, arguments, blockStatement));
        }
    }

    private static object? ToScriptValue(object? value)
    {
        if (value is null) return null;

        if (value is IReadOnlyDictionary<string, object?> readOnlyMap)
        {
            var script = new ScriptObject();
            foreach (var kvp in readOnlyMap)
            {
                script.Add(kvp.Key, ToScriptValue(kvp.Value));
            }
            return script;
        }

        if (value is Dictionary<string, object?> map)
        {
            var script = new ScriptObject();
            foreach (var kvp in map)
            {
                script.Add(kvp.Key, ToScriptValue(kvp.Value));
            }
            return script;
        }

        if (value is IEnumerable<object?> list && value is not string)
        {
            var scriptArray = new SharedScriptArray();
            foreach (var item in list)
            {
                scriptArray.Add(ToScriptValue(item));
            }
            return scriptArray;
        }

        return value;
    }

    private static object? CopyWritable(object? value)
    {
        switch (value)
        {
            case ScriptObject map:
                var mapCopy = new ScriptObject();
                foreach (var entry in map)
                    mapCopy.Add(entry.Key, CopyWritable(entry.Value));
                return mapCopy;
            case ScriptArray list:
                var listCopy = new ScriptArray();
                foreach (var item in list)
                    listCopy.Add(CopyWritable(item));
                return listCopy;
            default:
                return value;
        }
    }

    /// <summary>
    /// A list that refuses changes once it is read-only. Scriban writes to lists by index through
    /// <see cref="System.Collections.IList"/>, which ignores the flag.
    /// </summary>
    private sealed class SharedScriptArray : ScriptArray, System.Collections.IList
    {
        object? System.Collections.IList.this[int index]
        {
            get => this[index];
            set
            {
                ThrowIfReadOnly();
                this[index] = value;
            }
        }

        int System.Collections.IList.Add(object? value)
        {
            ThrowIfReadOnly();
            Add(value);
            return Count - 1;
        }

        private void ThrowIfReadOnly()
        {
            if (IsReadOnly)
                throw new Scriban.Syntax.ScriptRuntimeException(default, "The list is read-only.");
        }
    }

    private static void MakeNestedReadOnly(IEnumerable<object?> values)
    {
        foreach (var value in values)
        {
            if (value is ScriptObject map)
            {
                MakeNestedReadOnly(map.Values);
                map.IsReadOnly = true;
            }
            else if (value is ScriptArray list)
            {
                MakeNestedReadOnly(list);
                list.IsReadOnly = true;
            }
        }
    }

    private static ScriptObject ToScriptData(IReadOnlyDictionary<string, object?> data)
    {
        // Pages render in parallel and site data can be large, so it is converted only once.
        lock (DataScriptCache)
        {
            if (DataScriptCache.TryGetValue(data, out var cached))
                return cached;

            var converted = ToScriptValue(data) as ScriptObject ?? new ScriptObject();
            MakeNestedReadOnly(converted.Values);
            DataScriptCache.Add(data, converted);
            return converted;
        }
    }

    private static ScriptObject ToPaginationScript(PaginationRuntime pagination)
    {
        var script = new ScriptObject
        {
            ["page"] = pagination.Page,
            ["total_pages"] = pagination.TotalPages,
            ["page_size"] = pagination.PageSize,
            ["total_items"] = pagination.TotalItems,
            ["has_previous"] = pagination.HasPrevious,
            ["has_next"] = pagination.HasNext,
            ["previous_url"] = pagination.PreviousUrl,
            ["next_url"] = pagination.NextUrl,
            ["first_url"] = pagination.FirstUrl,
            ["last_url"] = pagination.LastUrl,
            ["path_segment"] = pagination.PathSegment
        };
        return script;
    }

    private static ScriptObject? ToTaxonomyIndexScript(TaxonomyIndexRuntime? index)
    {
        if (index is null)
            return null;

        return new ScriptObject
        {
            ["name"] = index.Name,
            ["language"] = index.Language,
            ["total_terms"] = index.TotalTerms,
            ["total_items"] = index.TotalItems,
            ["terms"] = ToTaxonomyTermsScript(index.Terms)
        };
    }

    private static ScriptArray ToTaxonomyTermsScript(IEnumerable<TaxonomyTermRuntime>? terms)
    {
        var result = new ScriptArray();
        foreach (var term in terms ?? Array.Empty<TaxonomyTermRuntime>())
        {
            var item = new ScriptObject
            {
                ["name"] = term.Name,
                ["url"] = term.Url,
                ["count"] = term.Count,
                ["latest_date_utc"] = term.LatestDateUtc
            };
            result.Add(item);
        }

        return result;
    }

    private static ScriptObject? ToTaxonomyTermSummaryScript(TaxonomyTermSummaryRuntime? summary)
    {
        if (summary is null)
            return null;

        return new ScriptObject
        {
            ["name"] = summary.Name,
            ["count"] = summary.Count,
            ["latest_date_utc"] = summary.LatestDateUtc
        };
    }

    /// <summary>Reuses parsed partials between pages; Scriban on its own parses every include again for each page.</summary>
    private sealed class CachedPartialTemplateContext : TemplateContext
    {
        private const int MaxParsedPartials = 1024;
        private static readonly ConcurrentDictionary<(string Path, string Text), Template> ParsedPartialCache = new();

        protected override Template CreateTemplate(string templatePath, Scriban.Syntax.ScriptNode? callerContext)
        {
            var text = ((InlineTemplateLoader)TemplateLoader!).Load(this, callerContext?.Span ?? CurrentSpan, templatePath);
            if (ParsedPartialCache.TryGetValue((templatePath, text), out var cached))
            {
                CachedTemplates.Add(templatePath, cached);
                return cached;
            }

            var template = base.CreateTemplate(templatePath, callerContext);
            if (ParsedPartialCache.Count >= MaxParsedPartials)
                ParsedPartialCache.Clear();
            ParsedPartialCache.TryAdd((templatePath, text), template);
            return template;
        }
    }

    private sealed class InlineTemplateLoader : ITemplateLoader
    {
        private readonly Func<string, string?> _resolver;
        // Parsed partials are cached by their text, so a file that changes during a render must not be read twice.
        private readonly Dictionary<string, string> _loaded = new(StringComparer.Ordinal);

        public InlineTemplateLoader(Func<string, string?> resolver)
        {
            _resolver = resolver;
        }

        public string GetPath(TemplateContext context, SourceSpan callerSpan, string templateName)
        {
            return templateName;
        }

        public string Load(TemplateContext context, SourceSpan callerSpan, string templatePath)
        {
            if (!_loaded.TryGetValue(templatePath, out var text))
                _loaded[templatePath] = text = _resolver(templatePath) ?? string.Empty;
            return text;
        }

        public ValueTask<string?> LoadAsync(TemplateContext context, SourceSpan callerSpan, string templatePath)
        {
            return new ValueTask<string?>(Load(context, callerSpan, templatePath));
        }
    }
}
