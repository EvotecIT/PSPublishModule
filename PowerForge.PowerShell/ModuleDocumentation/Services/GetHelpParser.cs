using System;
using System.Collections.Generic;
using System.Linq;
using System.Management.Automation;
using System.Management.Automation.Language;
using System.Management.Automation.Runspaces;
using System.Threading;

namespace PowerForge;

/// <summary>
/// Parses PowerShell Get-Help output into a structured model (syntax, parameters, examples)
/// and optionally extracts raw EXAMPLES text for verbatim rendering. Optimized for PS5.1+.
/// </summary>
internal sealed partial class GetHelpParser
{
    // Qualified names keep a module that exports its own Get-Help or Out-String from replacing the built-in commands.
    internal const string GetHelpCommand = @"Microsoft.PowerShell.Core\Get-Help";
    internal const string OutStringCommand = @"Microsoft.PowerShell.Utility\Out-String";

    private readonly Runspace? _runspace;

    /// <summary>Creates a parser that runs its help calls in <paramref name="runspace"/>, or in a new runspace per call.</summary>
    public GetHelpParser(Runspace? runspace = null) => _runspace = runspace;

    public CommandHelpModel? Parse(string commandName, int timeoutSeconds = 5, ExamplesMode examplesMode = ExamplesMode.Auto)
        => Parse(commandName, timeoutSeconds, examplesMode, CancellationToken.None);

    public CommandHelpModel? Parse(string commandName, int timeoutSeconds, ExamplesMode examplesMode, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var ps = CreatePowerShell(_runspace);
        ps.AddCommand(GetHelpCommand)
            .AddParameter("Name", commandName)
            .AddParameter("Full")
            .AddParameter("ErrorAction", ActionPreference.SilentlyContinue);
        var help = InvokeHelp(ps, timeoutSeconds, cancellationToken)?.FirstOrDefault();
        if (help == null) return null;

        var model = new CommandHelpModel
        {
            Name = GetString(help, "Name") ?? commandName,
            Synopsis = GetSynopsis(help) ?? string.Empty,
            Description = string.Join(Environment.NewLine + Environment.NewLine, GetParagraphs(help, "Description"))
        };

        // Syntax sets
        foreach (var s in GetArray(help, "Syntax", "SyntaxItem"))
        {
            var syntax = new SyntaxSet
            {
                Name = GetString(s, "Name") ?? commandName
            };
            foreach (var p in GetArray(s, "Parameter"))
            {
                var ph = new ParameterHelp
                {
                    Name = GetString(p, "Name") ?? string.Empty,
                    Type = Get(p, "Type", t => GetString(t, "Name") ?? string.Empty) ?? string.Empty,
                    Position = GetString(p, "Position"),
                    Required = GetBool(p, "Required"),
                    PipelineInput = GetString(p, "PipelineInput"),
                    Globbing = GetBool(p, "Globbing"),
                    DefaultValue = GetString(p, "DefaultValue")
                };
                var aliases = GetArray(p, "Aliases").Select(a => SafeToString(a)).Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x!.Trim()).ToList();
                if (aliases.Count > 0) ph.Aliases = aliases;
                syntax.Parameters.Add(ph);
            }
            model.Syntax.Add(syntax);
        }

        // Parameters (detailed docs)
        foreach (var p in GetArray(help, "Parameters", "Parameter"))
        {
            var ph = new ParameterHelp
            {
                Name = GetString(p, "Name") ?? string.Empty,
                Type = Get(p, "Type", t => GetString(t, "Name") ?? string.Empty) ?? string.Empty,
                Description = string.Join(Environment.NewLine + Environment.NewLine, GetParagraphs(p, "Description")),
                Required = GetBool(p, "Required"),
                Position = GetString(p, "Position"),
                PipelineInput = GetString(p, "PipelineInput"),
                Globbing = GetBool(p, "Globbing"),
                DefaultValue = GetString(p, "DefaultValue")
            };
            var aliases = GetArray(p, "Aliases").Select(a => SafeToString(a)).Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x!.Trim()).ToList();
            if (aliases.Count > 0) ph.Aliases = aliases;
            model.Parameters.Add(ph);
        }

        // Choose examples according to requested mode
        cancellationToken.ThrowIfCancellationRequested();
        var rawExamples = (examplesMode == ExamplesMode.Maml) ? null : TryExtractRawExamples(commandName, timeoutSeconds, cancellationToken);
        if (examplesMode == ExamplesMode.Raw && (rawExamples == null || rawExamples.Count == 0))
        {
            // Forced Raw but none found: leave empty; caller will still have rest of help
        }
        else if (examplesMode == ExamplesMode.Raw && rawExamples != null)
        {
            model.Examples.AddRange(rawExamples);
        }
        else if (examplesMode == ExamplesMode.Auto && rawExamples != null && rawExamples.Count > 0)
        {
            model.Examples.AddRange(rawExamples);
        }
        else
        {
            // Fall back to MAML examples
            foreach (var ex in GetArray(help, "Examples", "Example"))
            {
                var title      = (GetString(ex, "Title") ?? string.Empty).Trim();
                var codeRaw    = (GetString(ex, "Code") ?? string.Empty) ?? string.Empty;
                var remarksRaw = string.Join("\n\n", GetParagraphs(ex, "Remarks"));

                var exItem = new ExampleHelp
                {
                    Title = title,
                    Code = (codeRaw ?? string.Empty).Replace("\r\n", "\n").TrimEnd('\n', '\r'),
                    Remarks = string.IsNullOrWhiteSpace(remarksRaw) ? string.Empty : remarksRaw.Replace("\r\n", "\n").TrimEnd('\n', '\r'),
                    Mode = "structured:maml"
                };
                exItem.CodeLines = string.IsNullOrEmpty(exItem.Code) ? 0 : exItem.Code.Split(new[]{'\n'}, StringSplitOptions.None).Length;
                exItem.RemarksLines = string.IsNullOrEmpty(exItem.Remarks) ? 0 : exItem.Remarks.Split(new[]{'\n'}, StringSplitOptions.None).Length;
                model.Examples.Add(exItem);
            }
        }

        // Inputs
        foreach (var it in GetArray(help, "InputTypes", "InputType"))
        {
            var type = ResolveTypeName(it) ?? Get(it, "Type", t => GetString(t, "Name"));
            var desc = string.Join(" ", GetParagraphs(it, "Description"));
            if (!string.IsNullOrWhiteSpace(type)) model.Inputs.Add(new TypeHelp { TypeName = type!.Trim(), Description = string.IsNullOrWhiteSpace(desc) ? null : desc });
        }

        // Outputs
        foreach (var ot in GetArray(help, "ReturnValues", "ReturnValue"))
        {
            var type = ResolveTypeName(ot) ?? Get(ot, "Type", t => GetString(t, "Name"));
            var desc = string.Join(" ", GetParagraphs(ot, "Description"));
            if (!string.IsNullOrWhiteSpace(type)) model.Outputs.Add(new TypeHelp { TypeName = type!.Trim(), Description = string.IsNullOrWhiteSpace(desc) ? null : desc });
        }

        // Notes
        var notes = string.Join(Environment.NewLine + Environment.NewLine, GetParagraphs(help, "AlertSet").Concat(GetParagraphs(help, "Notes")));
        model.Notes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim();

        // Related links
        foreach (var link in GetArray(help, "RelatedLinks", "NavigationLink"))
        {
            var text = GetString(link, "LinkText") ?? string.Empty;
            var uri = GetString(link, "Uri") ?? string.Empty;
            if (!string.IsNullOrEmpty(text) || !string.IsNullOrEmpty(uri)) model.RelatedLinks.Add(new RelatedLink { Title = text, Uri = uri });
        }

        cancellationToken.ThrowIfCancellationRequested();
        return model;
    }

    internal static PowerShell CreatePowerShell(Runspace? runspace)
    {
        var ps = PowerShell.Create();
        if (runspace != null) ps.Runspace = runspace;
        return ps;
    }

    /// <summary>Waits for help output while allowing cancellation to stop the active pipeline.</summary>
    internal static PSDataCollection<PSObject>? InvokeHelp(PowerShell ps, int timeoutSeconds, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var async = ps.BeginInvoke();
        using var completed = async.AsyncWaitHandle;
        try
        {
            var signaled = WaitHandle.WaitAny(new[] { cancellationToken.WaitHandle, completed },
                TimeSpan.FromSeconds(Math.Max(1, timeoutSeconds)));
            cancellationToken.ThrowIfCancellationRequested();
            if (signaled == WaitHandle.WaitTimeout)
            {
                try { ps.Stop(); } catch { }
                cancellationToken.ThrowIfCancellationRequested();
                return null;
            }

            var result = ps.EndInvoke(async);
            cancellationToken.ThrowIfCancellationRequested();
            return result;
        }
        catch (OperationCanceledException)
        {
            try { ps.Stop(); } catch { }
            throw;
        }
        catch (PipelineStoppedException) when (cancellationToken.IsCancellationRequested)
        {
            throw new OperationCanceledException(cancellationToken);
        }
    }

    // Try to detect trailing narrative that accidentally landed inside Code and split it out to Remarks

    // Try to move the leading remarks lines that are actual code (by AST/token inspection) back into the Code block

    // Heuristic reclassification: treat leading lines in remarks as code continuation when they look like code

    // Helpers
    private static string? GetString(PSObject obj, string name)
        => obj.Properties[name]?.Value?.ToString();

    private static string? GetSynopsis(PSObject help)
    {
        var v = help.Properties["Synopsis"]?.Value;
        if (v is string s) return s;
        if (v is PSObject p)
        {
            var t = p.Properties["Text"]?.Value as string;
            if (!string.IsNullOrWhiteSpace(t)) return t;
            var tt = p.Properties["#text"]?.Value as string;
            if (!string.IsNullOrWhiteSpace(tt)) return tt;
            // Do not enumerate arbitrary properties here to avoid picking up syntax
        }
        return v?.ToString();
    }

    private static bool? GetBool(PSObject obj, string name)
    {
        var v = obj.Properties[name]?.Value;
        if (v is bool b) return b;
        if (v == null) return null;
        if (bool.TryParse(v.ToString(), out var bb)) return bb;
        return null;
    }

    private static T? Get<T>(PSObject obj, string name, Func<PSObject, T?> map)
    {
        var v = obj.Properties[name]?.Value as PSObject;
        if (v == null) return default;
        return map(v);
    }

    private static IEnumerable<string> GetParagraphs(PSObject obj, string name)
    {
        var v = obj.Properties[name]?.Value;
        foreach (var s in ExtractTextList(v))
        {
            var trimmed = s?.Trim();
            if (!string.IsNullOrEmpty(trimmed)) yield return trimmed!;
        }
    }

    private static IEnumerable<PSObject> GetArray(PSObject obj, string containerName, string? itemName = null)
    {
        var v = obj.Properties[containerName]?.Value;
        if (v is PSObject p)
        {
            if (!string.IsNullOrEmpty(itemName))
            {
                var inner = p.Properties[itemName]?.Value;
                foreach (var o in Flatten(inner)) yield return o;
            }
            else
            {
                foreach (var o in Flatten(p.BaseObject)) yield return o;
            }
        }
        else
        {
            foreach (var o in Flatten(v)) yield return o;
        }
    }

    private static IEnumerable<PSObject> Flatten(object? value)
    {
        if (value == null) yield break;
        if (value is PSObject po) { yield return po; yield break; }
        if (value is IEnumerable<object> e && value is not string)
        {
            foreach (var item in e)
            {
                if (item is PSObject px) yield return px; else if (item != null) yield return new PSObject(item);
            }
            yield break;
        }
        yield return new PSObject(value);
    }

    private static string? ResolveTypeName(PSObject obj)
    {
        // Try common shapes under a container (e.g., ReturnValue, InputType)
        var typeProp = obj.Properties["Type"]?.Value;
        if (typeProp is PSObject tp)
        {
            var name = tp.Properties["Name"]?.Value as string;
            if (!string.IsNullOrWhiteSpace(name)) return name;
            var text = tp.Properties["Text"]?.Value as string;
            if (!string.IsNullOrWhiteSpace(text)) return text;
            var t2 = tp.Properties["#text"]?.Value as string;
            if (!string.IsNullOrWhiteSpace(t2)) return t2;
            if (tp.BaseObject is string s0) return s0;
        }
        if (typeProp is string s1 && !string.IsNullOrWhiteSpace(s1)) return s1;

        // Or the object itself is a type descriptor
        var directName = obj.Properties["Name"]?.Value as string;
        if (!string.IsNullOrWhiteSpace(directName)) return directName;
        var directText = obj.Properties["Text"]?.Value as string;
        if (!string.IsNullOrWhiteSpace(directText)) return directText;
        var directT = obj.Properties["#text"]?.Value as string;
        if (!string.IsNullOrWhiteSpace(directT)) return directT;
        if (obj.BaseObject is string s) return s;
        return null;
    }

    private static IEnumerable<string> ExtractTextList(object? v)
    {
        if (v == null) yield break;
        if (v is string s) { yield return s; yield break; }
        if (v is PSObject p)
        {
            if (p.BaseObject is string s2) { yield return s2; yield break; }
            var textProp = p.Properties["Text"]?.Value;
            if (textProp != null)
            {
                foreach (var t in ExtractTextList(textProp)) yield return t;
            }
            var paraProp = p.Properties["para"]?.Value;
            if (paraProp != null)
            {
                foreach (var t in ExtractTextList(paraProp)) yield return t;
            }
            var innerText = p.Properties["#text"]?.Value;
            if (innerText != null)
            {
                foreach (var t in ExtractTextList(innerText)) yield return t;
            }
            if (textProp == null && paraProp == null && innerText == null)
            {
                foreach (var prop in p.Properties)
                {
                    if (prop?.Value == null) continue;
                    foreach (var t in ExtractTextList(prop.Value)) yield return t;
                }
            }
            yield break;
        }
        if (v is IEnumerable<object> en && v is not string)
        {
            foreach (var item in en)
            {
                foreach (var t in ExtractTextList(item)) yield return t;
            }
            yield break;
        }
        yield return v.ToString() ?? string.Empty;
    }

    private static string? SafeToString(PSObject? po)
    {
        if (po == null) return null;
        var v = po.BaseObject;
        if (v is string s) return s;
        var name = (po.Properties["Name"]?.Value ?? po.Properties["Text"]?.Value ?? po.Properties["#text"]?.Value)?.ToString();
        if (!string.IsNullOrWhiteSpace(name)) return name;
        return po.ToString();
    }
}

// Helper methods for recovering examples from source files to preserve exact formatting
internal sealed partial class GetHelpParser
{
    private List<ExampleHelp>? TryExtractRawExamples(string commandName, int timeoutSeconds, CancellationToken cancellationToken)
    {
        try
        {
            using var ps = CreatePowerShell(_runspace);
            ps.AddCommand(GetHelpCommand)
                .AddParameter("Full")
                .AddParameter("Name", commandName)
                .AddParameter("ErrorAction", ActionPreference.SilentlyContinue)
                .AddCommand(OutStringCommand)
                .AddParameter("Width", 1048576);
            var output = InvokeHelp(ps, timeoutSeconds, cancellationToken);
            if (output == null) return null;
            var text = string.Join("", output.Select(o => o?.ToString()));
            if (string.IsNullOrWhiteSpace(text)) return null;

            var nl = text.Replace("\r\n", "\n");
            var lines = nl.Split(new[]{'\n'}, StringSplitOptions.None);
            // Locate EXAMPLES section
            int exStart = -1; int exEnd = lines.Length;
            for (int i=0;i<lines.Length;i++)
            {
                var t = (lines[i] ?? string.Empty).Trim();
                if (string.Equals(t, "EXAMPLES", StringComparison.OrdinalIgnoreCase)) { exStart = i + 1; break; }
            }
            if (exStart < 0) return null;
            // End at next major header
            var headers = new[] { "INPUTS","OUTPUTS","NOTES","RELATED LINKS","ALIASES","REMARKS","SYNTAX","DESCRIPTION","PARAMETERS" };
            for (int i=exStart;i<lines.Length;i++)
            {
                var t = (lines[i] ?? string.Empty).Trim();
                if (headers.Any(h => string.Equals(t, h, StringComparison.OrdinalIgnoreCase))) { exEnd = i; break; }
            }
            var body = lines.Skip(exStart).Take(Math.Max(0, exEnd - exStart)).ToList();
            if (body.Count == 0) return null;

            // Split by EXAMPLE headers
            var idxs = new System.Collections.Generic.List<int>();
            for (int i=0;i<body.Count;i++)
            {
                var t = (body[i] ?? string.Empty).Trim();
                if (t.StartsWith("EXAMPLE", StringComparison.OrdinalIgnoreCase) || t.StartsWith("Example", StringComparison.OrdinalIgnoreCase)) idxs.Add(i);
            }
            if (idxs.Count == 0) { idxs.Add(0); }
            idxs.Add(body.Count);

            var results = new List<ExampleHelp>(); int n = 1;
            for (int k=0;k<idxs.Count-1;k++)
            {
                int s = idxs[k]; int e = idxs[k+1];
                var chunk = body.Skip(s).Take(e - s).ToList();
                if (chunk.Count == 0) continue;
                var title = (chunk.FirstOrDefault() ?? string.Empty).Trim();
                // remove header line if it looks like EXAMPLE heading
                if (title.StartsWith("EXAMPLE", StringComparison.OrdinalIgnoreCase) || title.StartsWith("Example", StringComparison.OrdinalIgnoreCase))
                {
                    chunk = chunk.Skip(1).ToList();
                }
                var content = string.Join("\n", chunk);
                var ex = new ExampleHelp
                {
                    Title = string.IsNullOrWhiteSpace(title) ? $"Example {n}" : title,
                    Code = content.TrimEnd('\n','\r'),
                    Remarks = string.Empty,
                    Mode = "raw:text"
                };
                ex.CodeLines = string.IsNullOrEmpty(ex.Code) ? 0 : ex.Code.Split(new[]{'\n'}, StringSplitOptions.None).Length;
                ex.RemarksLines = 0;
                results.Add(ex);
                n++;
            }
            return results;
        }
        catch (OperationCanceledException) { throw; }
        catch { return null; }
    }
}

internal sealed class CommandHelpModel
{
    public string Name { get; set; } = string.Empty;
    public string Synopsis { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public List<SyntaxSet> Syntax { get; } = new();
    public List<ParameterHelp> Parameters { get; } = new();
    public List<ExampleHelp> Examples { get; } = new();
    public List<TypeHelp> Inputs { get; } = new();
    public List<TypeHelp> Outputs { get; } = new();
    public string? Notes { get; set; }
    public List<RelatedLink> RelatedLinks { get; } = new();
}

internal sealed class SyntaxSet
{
    public string Name { get; set; } = string.Empty;
    public List<ParameterHelp> Parameters { get; } = new();
}

internal sealed class ParameterHelp
{
    public string Name { get; set; } = string.Empty;
    public string Type { get; set; } = string.Empty;
    public string? Description { get; set; }
    public string? Position { get; set; }
    public bool? Required { get; set; }
    public string? PipelineInput { get; set; }
    public bool? Globbing { get; set; }
    public string? DefaultValue { get; set; }
    public List<string>? Aliases { get; set; }
}

internal sealed class ExampleHelp
{
    public string Title { get; set; } = string.Empty;
    public string Code { get; set; } = string.Empty;
    public string? Remarks { get; set; }
    // Diagnostics for verbose logging
    public string? Mode { get; set; }
    public int CodeLines { get; set; }
    public int RemarksLines { get; set; }
}

internal sealed class TypeHelp
{
    public string TypeName { get; set; } = string.Empty;
    public string? Description { get; set; }
}

internal sealed class RelatedLink
{
    public string Title { get; set; } = string.Empty;
    public string? Uri { get; set; }
}
