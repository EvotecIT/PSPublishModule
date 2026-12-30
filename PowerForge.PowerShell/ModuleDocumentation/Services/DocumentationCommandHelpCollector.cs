using System;
using System.Collections.Generic;
using System.Linq;
using System.Collections;
using System.Management.Automation;
using System.Management.Automation.Language;
using System.Management.Automation.Runspaces;
using System.Threading.Tasks;
using System.Threading;

namespace PowerForge;

/// <summary>Collects command help in the calling host before isolated HTML rendering loads older dependencies.</summary>
internal sealed class DocumentationCommandHelpCollector
{
    /// <summary>Materializes existing command-help Markdown without loading the HTML renderer in the calling host.</summary>
    internal DocumentationCommandHelpItem[] Collect(ModuleInfoModel module, Action<string>? log, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (module.SkipCommands) return Array.Empty<DocumentationCommandHelpItem>();
        var commands = ResolveExportedCommands(module.Name).Take(Math.Max(0, module.MaxCommands)).ToList();
        return BuildHelpMap(module.Name, commands, module.HelpTimeoutSeconds, module.ExamplesMode,
            module.ExamplesLayout, log, cancellationToken)
            .Select(entry => new DocumentationCommandHelpItem
            {
                Command = entry.Command,
                Help = entry.Help,
                Structured = entry.Structured
            }).ToArray();
    }

    // Helpers for Commands tab
    private List<string> ResolveExportedCommands(string moduleName)
    {
        using var ps = PowerShell.Create();
        ps.AddCommand("Get-Module")
            .AddParameter("ListAvailable")
            .AddParameter("Name", moduleName)
            .AddCommand("Sort-Object")
            .AddParameter("Property", "Version")
            .AddParameter("Descending")
            .AddCommand("Select-Object")
            .AddParameter("First", 1);

        var module = ps.Invoke().FirstOrDefault();
        var exportedCommands = module?.Properties["ExportedCommands"]?.Value;
        var commands = new List<string>();
        if (exportedCommands is IDictionary dictionary)
        {
            foreach (DictionaryEntry entry in dictionary)
            {
                var command = entry.Value as CommandInfo ?? (entry.Value as PSObject)?.BaseObject as CommandInfo;
                if (command == null || (command.CommandType != CommandTypes.Function && command.CommandType != CommandTypes.Cmdlet))
                    continue;

                if (!string.IsNullOrWhiteSpace(command.Name))
                    commands.Add(command.Name);
            }
        }

        return commands.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    private string? GetHelpMarkdown(string moduleName, string command, int timeoutSeconds, Runspace? runspace, CancellationToken cancellationToken)
    {
        using var ps = GetHelpParser.CreatePowerShell(runspace);
        // Use -Full for richer content; convert basic sections to markdown headings
        ps.AddCommand(GetHelpParser.GetHelpCommand)
            .AddParameter("Full")
            .AddParameter("Name", command)
            .AddParameter("ErrorAction", ActionPreference.SilentlyContinue)
            .AddCommand(GetHelpParser.OutStringCommand);
        var output = GetHelpParser.InvokeHelp(ps, timeoutSeconds, cancellationToken);
        if (output == null) return "_Get-Help timed out._";
        var text = string.Join("", output.Select(p => p?.ToString()));
        if (string.IsNullOrWhiteSpace(text)) return null;
        try { return FormatRawHelpMarkdown(text); } catch { }
        // Naive fallback
        var md = text.Replace("SYNTAX", "# Syntax").Replace("DESCRIPTION", "# Description").Replace("PARAMETERS", "# Parameters").Replace("EXAMPLES", "# Examples");
        return md;
    }

    // --- Raw Get-Help text -> Markdown with robust Examples handling ---
    private static readonly string[] RawHelpHeaders = new[] { "NAME", "SYNOPSIS", "SYNTAX", "DESCRIPTION", "PARAMETERS", "EXAMPLES", "INPUTS", "OUTPUTS", "NOTES", "RELATED LINKS" };

    private string FormatRawHelpMarkdown(string raw)
    {
        var nl = (raw ?? string.Empty).Replace("\r\n", "\n");
        var lines = nl.Split(new[] {'\n'}, StringSplitOptions.None);
        var idx = new Dictionary<string,int>(StringComparer.OrdinalIgnoreCase);
        for (int i=0;i<lines.Length;i++)
        {
            var t = (lines[i] ?? string.Empty).Trim();
            if (Array.IndexOf(RawHelpHeaders, t.ToUpperInvariant()) >= 0 && !idx.ContainsKey(t)) idx[t] = i;
        }
        var sb = new System.Text.StringBuilder(nl.Length + 1024);
        void AppendSection(string h)
        {
            if (!idx.TryGetValue(h, out var start)) return;
            int end = lines.Length;
            foreach (var oh in RawHelpHeaders)
            {
                if (oh.Equals(h, StringComparison.OrdinalIgnoreCase)) continue;
                if (idx.TryGetValue(oh, out var pos) && pos > start && pos < end) end = pos;
            }
            var body = lines.Skip(start + 1).Take(end - start - 1).ToList();
            if (h.Equals("EXAMPLES", StringComparison.OrdinalIgnoreCase))
            {
                sb.AppendLine("# Examples");
                AppendExamplesBlock(body, sb);
            }
            else
            {
                sb.AppendLine("# " + ToTitle(h));
                foreach (var l in body) sb.AppendLine(l);
                sb.AppendLine();
            }
        }
        foreach (var h in RawHelpHeaders) AppendSection(h);
        return sb.ToString();
    }

    private static string ToTitle(string s)
        => System.Globalization.CultureInfo.InvariantCulture.TextInfo.ToTitleCase((s ?? string.Empty).ToLowerInvariant());

    private void AppendExamplesBlock(List<string> body, System.Text.StringBuilder sb)
    {
        var boundaries = new List<int>();
        for (int i=0;i<body.Count;i++)
        {
            var t = (body[i] ?? string.Empty).Trim();
            if (t.StartsWith("EXAMPLE", StringComparison.OrdinalIgnoreCase) || t.StartsWith("Example", StringComparison.OrdinalIgnoreCase)) boundaries.Add(i);
        }
        if (boundaries.Count == 0)
        {
            sb.AppendLine("````"); foreach (var l in body) sb.AppendLine(l); sb.AppendLine("````"); return;
        }
        boundaries.Add(body.Count);
        for (int b=0;b<boundaries.Count-1;b++)
        {
            int start = boundaries[b]; int end = boundaries[b+1];
            var chunk = body.Skip(start).Take(end-start).ToList();
            var title = (chunk.FirstOrDefault() ?? string.Empty).Trim();
            var content = string.Join("\n", chunk.Skip(1));
            // Prefer AST-based split using ExampleClassifier; fall back to internal heuristic
            string codeOut, remarksOut, mode;
            var classifier = new ExampleClassifier();
            if (!classifier.Classify(content, out codeOut, out remarksOut, out mode))
            {
                if (!TrySplitExampleWithAst(content, out codeOut, out remarksOut))
                {
                    ReclassifyExample(string.Empty, content, out codeOut, out remarksOut);
                }
            }
            if (!string.IsNullOrWhiteSpace(title)) sb.AppendLine("## " + title);
            var block = string.IsNullOrEmpty(remarksOut) ? codeOut : ((codeOut ?? string.Empty) + "\n\n" + remarksOut);
            sb.AppendLine("```powershell");
            sb.AppendLine((block ?? string.Empty).TrimEnd());
            sb.AppendLine("```");
            sb.AppendLine();
        }
    }

    // Attempt AST/token-based split of example content into code and remarks.
    // Returns true on success with code/remarks assigned; false to allow caller fallback.
    private bool TrySplitExampleWithAst(string exampleBody, out string codeOut, out string remarksOut)
    {
        codeOut = string.Empty; remarksOut = string.Empty;
        if (exampleBody == null) return false;
        var text = exampleBody.Replace("\r\n", "\n");
        // Quick skip: if it looks empty, bail
        if (string.IsNullOrWhiteSpace(text)) { codeOut = string.Empty; remarksOut = string.Empty; return true; }

        try
        {
            // Parse the entire example body. We tolerate errors and still use tokens/AST extents.
            Token[] tokens; ParseError[] errors;
            var ast = Parser.ParseInput(text, out tokens, out errors);

            var lines = text.Split(new[] { '\n' }, StringSplitOptions.None);
            var isCode = new bool[lines.Length];

            // Mark lines covered by significant AST nodes as code
            // We include statements, pipelines, commands, hashtables, arrays, scriptblocks, assignments, etc.
            Func<Ast, bool> selector = a =>
                a is PipelineAst || a is CommandAst || a is CommandExpressionAst ||
                a is AssignmentStatementAst || a is HashtableAst || a is ArrayLiteralAst || a is ArrayExpressionAst ||
                a is ScriptBlockAst || a is FunctionDefinitionAst || a is IfStatementAst || a is ForEachStatementAst || a is ForStatementAst ||
                a is WhileStatementAst || a is DoWhileStatementAst || a is DoUntilStatementAst || a is TryStatementAst || a is SwitchStatementAst ||
                a is TrapStatementAst || a is ReturnStatementAst || a is ThrowStatementAst || a is BreakStatementAst || a is ContinueStatementAst;

            foreach (var node in ast.FindAll(selector, true))
            {
                var start = Math.Max(1, node.Extent.StartLineNumber) - 1;
                var end = Math.Max(start, node.Extent.EndLineNumber - 1);
                for (int i = start; i <= end && i < isCode.Length; i++) isCode[i] = true;
            }

            // Avoid treating arbitrary tokens as code; rely on AST nodes only to minimize false positives.

            // Build code and remarks while preserving blank lines. Attach blank lines to the active block kind.
            var codeSb = new System.Text.StringBuilder();
            var remSb = new System.Text.StringBuilder();
            bool lastWasCode = false;
            for (int i = 0; i < lines.Length; i++)
            {
                var l = lines[i];
                if (isCode[i] || (string.IsNullOrWhiteSpace(l) && lastWasCode))
                {
                    codeSb.AppendLine(l);
                    lastWasCode = true;
                }
                else
                {
                    remSb.AppendLine(l);
                    lastWasCode = false;
                }
            }

            codeOut = codeSb.ToString().TrimEnd();
            remarksOut = remSb.ToString().Trim();
            return true;
        }
        catch
        {
            return false;
        }
    }

    // Heuristic similar to the structured path: reclassify leading remarks back into code when appropriate
    private void ReclassifyExample(string codeRaw, string remarksRaw, out string codeOut, out string remarksOut)
    {
        var code = (codeRaw ?? string.Empty).Replace("\r\n", "\n");
        var remarks = (remarksRaw ?? string.Empty).Replace("\r\n", "\n");
        if (string.IsNullOrWhiteSpace(remarks)) { codeOut = code.TrimEnd(); remarksOut = string.Empty; return; }
        var lines = remarks.Split(new[] {'\n'}, StringSplitOptions.None).ToList();
        var prefix = new System.Text.StringBuilder();
        int idx = 0; int curly = 0, paren = 0; bool inDQ=false,inSQ=false,inHereD=false,inHereS=false;
        bool IsLikelyCode(string line)
        {
            var t=(line??string.Empty); var trimmed=t.TrimStart();
            if (trimmed.Length==0) return true; if (trimmed.StartsWith("PS ")||trimmed.StartsWith("PS>")||trimmed.StartsWith("C:\\")) return true;
            if (trimmed.StartsWith("#")) return true; if (trimmed.StartsWith("@{")||trimmed.StartsWith("@(")||trimmed.StartsWith("param(")) return true;
            if (trimmed.StartsWith("function ", StringComparison.OrdinalIgnoreCase)||trimmed.StartsWith("if (", StringComparison.OrdinalIgnoreCase)) return true;
            if (trimmed.StartsWith("$")) return true; if (trimmed.Contains(" = ")||trimmed.Contains(" -" )||trimmed.Contains("`")) return true;
            if (trimmed.StartsWith("Email", StringComparison.OrdinalIgnoreCase)) return true; return false;
        }
        void ScanDepth(string l)
        {
            for (int i=0;i<l.Length;i++)
            {
                var ch=l[i];
                if (!inHereD && !inHereS)
                {
                    if (ch=='"' && !inSQ) inDQ=!inDQ; else if (ch=='\'' && !inDQ) inSQ=!inSQ;
                    if (!inDQ && !inSQ) { if (ch=='{') curly++; else if (ch=='}') curly=Math.Max(0,curly-1); else if (ch=='(') paren++; else if (ch==')') paren=Math.Max(0,paren-1);}
                    if (i+1<l.Length && l[i]=='@' && (l[i+1]=='"' || l[i+1]=='\'')) { if (l[i+1]=='"' && !inSQ) { inHereD=true; i++; } else if (l[i+1]=='\'' && !inDQ) { inHereS=true; i++; } }
                }
                else { var s=l.TrimStart(); if (inHereD && s.StartsWith("\"@")) inHereD=false; if (inHereS && s.StartsWith("'@")) inHereS=false; }
            }
        }
        while (idx<lines.Count)
        {
            var line=lines[idx]; ScanDepth(line);
            if (IsLikelyCode(line) || inHereD || inHereS || curly>0 || paren>0) { prefix.AppendLine(line); idx++; continue; }
            break;
        }
        if (prefix.Length>0)
        {
            codeOut = string.IsNullOrEmpty(code) ? prefix.ToString().TrimEnd() : (code.TrimEnd()+"\n\n"+prefix.ToString().TrimEnd());
            remarksOut = string.Join("\n", lines.Skip(idx)).TrimStart('\n');
        }
        else { codeOut = code.TrimEnd(); remarksOut = remarks.TrimStart('\n'); }
    }

    private List<(string Command, string? Help, int Lines, bool Structured)> BuildHelpMap(
        string moduleName,
        List<string> commands,
        int timeoutSeconds,
        ExamplesMode examplesMode,
        ExamplesLayout examplesLayout,
        Action<string>? log,
        CancellationToken cancellationToken)
    {
        if (commands.Count == 0)
            return new List<(string, string?, int, bool)>();

        var results = new HelpRenderResult[commands.Count];
#if NETFRAMEWORK
        // Binary modules can register a script block as an AssemblyResolve handler while they import. Windows PowerShell
        // shares that handler across the process, and it can recurse until the stack overflows when a thread without a
        // runspace needs an assembly, such as one opening another runspace. One runspace, opened before the module is
        // imported, never reaches that state.
        log?.Invoke("Rendering command help...");
        using var runspace = RunspaceFactory.CreateRunspace();
        runspace.Open();
        ImportModule(moduleName, runspace, timeoutSeconds, log, cancellationToken);
        for (var index = 0; index < commands.Count; index++)
        {
            results[index] = RenderCommandHelp(moduleName, commands[index], timeoutSeconds, examplesMode, examplesLayout, runspace, cancellationToken);
        }
#else
        var degree = Math.Max(1, Math.Min(Math.Min(Environment.ProcessorCount, commands.Count), 4));
        log?.Invoke($"Rendering command help in parallel (degree {degree})...");
        Parallel.ForEach(
            Enumerable.Range(0, commands.Count),
            new ParallelOptions { MaxDegreeOfParallelism = degree, CancellationToken = cancellationToken },
            index =>
            {
                results[index] = RenderCommandHelp(moduleName, commands[index], timeoutSeconds, examplesMode, examplesLayout, runspace: null, cancellationToken);
            });
#endif

        var list = new List<(string, string?, int, bool)>(results.Length);
        foreach (var result in results)
        {
            foreach (var message in result.Messages)
            {
                log?.Invoke(message);
            }

            list.Add((result.Command, result.Help, result.Lines, result.Structured));
        }

        return list;
    }

#if NETFRAMEWORK
    // Importing first keeps a slow import out of the first command's help timeout. Stopping an import part way also
    // leaves its AssemblyResolve handler registered, so it gets a longer limit.
    private static void ImportModule(string moduleName, Runspace runspace, int timeoutSeconds, Action<string>? log, CancellationToken cancellationToken)
    {
        using var ps = GetHelpParser.CreatePowerShell(runspace);
        ps.AddCommand("Import-Module")
            .AddParameter("Name", moduleName)
            .AddParameter("ErrorAction", ActionPreference.Continue);
        try
        {
            if (GetHelpParser.InvokeHelp(ps, Math.Max(timeoutSeconds, 120), cancellationToken) == null)
                log?.Invoke($"[WARN]Importing {moduleName} for command help timed out.");
            // Some failures, such as a missing required module, only write an error.
            foreach (var error in ps.Streams.Error)
                log?.Invoke($"Importing {moduleName} for command help reported an error: {error}");
        }
        catch (RuntimeException ex)
        {
            // Get-Help can still describe commands of a module that fails to import.
            log?.Invoke($"Importing {moduleName} for command help failed: {ex.Message}");
        }
    }
#endif

    private HelpRenderResult RenderCommandHelp(
        string moduleName,
        string cmd,
        int timeoutSeconds,
        ExamplesMode examplesMode,
        ExamplesLayout examplesLayout,
        Runspace? runspace,
        CancellationToken cancellationToken)
    {
        var messages = new List<string>();
        var parser = new GetHelpParser(runspace);
        string? content = null;
        var structured = false;
        var model = parser.Parse(cmd, timeoutSeconds, examplesMode, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (model != null)
        {
            content = CommandHelpMarkdownFormatter.Render(moduleName, model, examplesLayout);
            structured = true;
        }
        else
        {
            // Fallback to raw Get-Help text -> markdown
            content = GetHelpMarkdown(moduleName, cmd, timeoutSeconds, runspace, cancellationToken);
        }
        cancellationToken.ThrowIfCancellationRequested();
        var lines = string.IsNullOrEmpty(content) ? 0 : content!.Split(new[] {'\n'}, StringSplitOptions.None).Length;
        if (model != null)
        {
            var sets = model.Syntax?.Count ?? 0;
            var pcount = model.Parameters?.Count ?? 0;
            var ex = model.Examples?.Count ?? 0;
            messages.Add($"Rendering help for {cmd}... (structured: sets={sets}, params={pcount}, examples={ex})");
            // Per-example diagnostics
            if (model.Examples != null && model.Examples.Count > 0)
            {
                for (int i = 0; i < model.Examples.Count; i++)
                {
                    var e = model.Examples[i];
                    var mode = string.IsNullOrEmpty(e.Mode) ? "structured" : e.Mode!;
                    messages.Add($"  • Example {i + 1}: mode={mode}, codeLines={e.CodeLines}, remarksLines={e.RemarksLines}");
                }
            }
        }
        else
        {
            messages.Add($"Rendering help for {cmd}... ({lines} lines)");
        }

        return new HelpRenderResult(cmd, content, lines, structured, messages);
    }

    private sealed class HelpRenderResult
    {
        public HelpRenderResult(string command, string? help, int lines, bool structured, IReadOnlyList<string> messages)
        {
            Command = command;
            Help = help;
            Lines = lines;
            Structured = structured;
            Messages = messages;
        }

        public string Command { get; }

        public string? Help { get; }

        public int Lines { get; }

        public bool Structured { get; }

        public IReadOnlyList<string> Messages { get; }
    }

}

/// <summary>Final help content suitable for rendering in a host that cannot import the original module.</summary>
internal sealed class DocumentationCommandHelpItem
{
    public string Command { get; set; } = string.Empty;
    public string? Help { get; set; }
    public bool Structured { get; set; }
}
