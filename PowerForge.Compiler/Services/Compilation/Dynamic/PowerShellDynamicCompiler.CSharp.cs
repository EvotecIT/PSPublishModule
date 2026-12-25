using System.Management.Automation.Language;
using System.Text;
using System.Text.RegularExpressions;

namespace PowerForge;

/// <summary>C# code that a script gives to Add-Type. It becomes part of the program, so its types are there from the start.</summary>
internal sealed partial class PowerShellDynamicCompiler
{
    private readonly List<string> _code = new();
    private readonly Dictionary<string, string> _codeTypes = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _readCode = new(StringComparer.Ordinal);

    /// <summary>Libraries that a program without PowerShell does not have.</summary>
    private static readonly Regex Foreign = new(@"\bSystem\.(Windows\.(Forms|Controls|Media|Markup|Input|Interop|Threading)|Drawing\.(Imaging|Drawing2D|Printing|Text|Bitmap|Graphics|Icon|Image|Font)|Management|DirectoryServices|ServiceProcess|Speech|Web\.(UI|Script|Services)|Configuration|Data\.SqlClient)\b|\bMicrosoft\.(VisualBasic|CSharp|Office|PowerShell|Management)\b");

    /// <summary>The value of a constant text, also through a variable that the script sets once.</summary>
    private static string? Text(Ast? value)
    {
        switch (value)
        {
            case StringConstantExpressionAst text: return text.Value;
            case ExpandableStringExpressionAst { NestedExpressions.Count: 0 } text: return text.Value;
            case ParenExpressionAst { Pipeline: { } inside }: return Text(Pure(inside));
            case VariableExpressionAst { Splatted: false } variable:
                Ast root = variable;
                while (root.Parent is not null) root = root.Parent;
                var name = variable.VariablePath.UserPath;
                var writes = root.FindAll(node => node is AssignmentStatementAst assignment && assignment.Left.FindAll(part => part is VariableExpressionAst target && target.VariablePath.UserPath.Equals(name, StringComparison.OrdinalIgnoreCase), true).Any()
                    || node is ParameterAst parameter && parameter.Name.VariablePath.UserPath.Equals(name, StringComparison.OrdinalIgnoreCase)
                    || node is ForEachStatementAst loop && loop.Variable.VariablePath.UserPath.Equals(name, StringComparison.OrdinalIgnoreCase), true).Take(2).ToArray();
                return writes.Length == 1 && writes[0] is AssignmentStatementAst { Operator: TokenKind.Equals, Left: VariableExpressionAst } only && Pure(only.Right) is { } given and not VariableExpressionAst ? Text(given) : null;
            default: return null;
        }
    }

    /// <summary>Finds the C# code of Add-Type, before anything in the script asks for its types.</summary>
    private void ReadCode(ScriptBlockAst syntax)
    {
        foreach (var command in syntax.FindAll(static node => node is CommandAst item && item.GetCommandName() is { } name && name.Equals("Add-Type", StringComparison.OrdinalIgnoreCase), true).Cast<CommandAst>())
        {
            if (ReadCode(command) is not { } code || !_readCode.Add(code.Source)) continue;
            _code.Add(code.Source);
            foreach (var type in code.Types) _codeTypes[type] = "global::" + type;
        }
    }

    private static (string Source, string[] Types, bool PassThru)? ReadCode(CommandAst command)
    {
        var given = new Dictionary<string, Ast?>(StringComparer.OrdinalIgnoreCase);
        var elements = command.CommandElements;
        var known = new[] { "TypeDefinition", "MemberDefinition", "Name", "Namespace", "UsingNamespace", "ReferencedAssemblies", "Language", "PassThru", "IgnoreWarnings", "ErrorAction", "WarningAction", "AssemblyName", "Path", "LiteralPath", "OutputAssembly", "OutputType", "CompilerOptions" };
        for (var index = 1; index < elements.Count; index++)
        {
            if (elements[index] is not CommandParameterAst parameter)
            {
                if (given.ContainsKey("TypeDefinition")) return null;
                given["TypeDefinition"] = elements[index];
                continue;
            }
            var name = parameter.ParameterName.ToLowerInvariant() switch { "ea" => "ErrorAction", "wa" => "WarningAction", "ns" => "Namespace", "ra" => "ReferencedAssemblies", "an" => "AssemblyName", _ => known.FirstOrDefault(item => item.Equals(parameter.ParameterName, StringComparison.OrdinalIgnoreCase)) ?? known.FirstOrDefault(item => item.StartsWith(parameter.ParameterName, StringComparison.OrdinalIgnoreCase)) };
            if (name is null) return null;
            if (name is "PassThru" or "IgnoreWarnings")
            {
                // -PassThru:$false means the same as leaving it out. What a variable holds isn't known here.
                if (parameter.Argument is null || parameter.Argument is VariableExpressionAst { VariablePath.UserPath: var on } && on.Equals("true", StringComparison.OrdinalIgnoreCase)) given[name] = null;
                else if (parameter.Argument is not VariableExpressionAst { VariablePath.UserPath: var off } || !off.Equals("false", StringComparison.OrdinalIgnoreCase)) return null;
                continue;
            }
            given[name] = parameter.Argument ?? (index + 1 < elements.Count ? elements[++index] : null);
        }
        if (given.Keys.Any(static name => name is "AssemblyName" or "Path" or "LiteralPath" or "OutputAssembly" or "OutputType" or "CompilerOptions")) return null;
        if (given.TryGetValue("Language", out var language) && Text(language)?.ToLowerInvariant() is not ("csharp" or "csharpversion7" or "csharpversion3" or "csharpversion2")) return null;
        if (given.TryGetValue("ReferencedAssemblies", out var references) && !Names(references).All(static name => name is not null && Libraries.Contains(Path.GetExtension(name).Equals(".dll", StringComparison.OrdinalIgnoreCase) ? Path.GetFileNameWithoutExtension(name) : name.Split(',')[0]))) return null;
        var prefix = "";
        string? source;
        if (given.TryGetValue("MemberDefinition", out var members))
        {
            var (body, name) = (Text(members), Text(given.TryGetValue("Name", out var named) ? named : null));
            var space = given.TryGetValue("Namespace", out var within) ? Text(within) : "Microsoft.PowerShell.Commands.AddType.AutoGeneratedTypes";
            var uses = given.TryGetValue("UsingNamespace", out var using_) ? Names(using_).ToArray() : System.Array.Empty<string?>();
            if (body is null || name is null || space is null || uses.Any(static item => item is null)) return null;
            foreach (var use in uses.Append("System").Append("System.Runtime.InteropServices").Distinct()) prefix += "using " + use + ";\n";
            source = $"{(space.Length > 0 ? $"namespace {space}\n{{\n" : "")}public class {name}\n{{\n{body}\n}}\n{(space.Length > 0 ? "}\n" : "")}";
        }
        else source = given.TryGetValue("TypeDefinition", out var definition) ? Text(definition) : null;
        if (source is null || Foreign.IsMatch(prefix + source)) return null;
        source = Active(prefix + source);
        var types = PublicTypes(source).ToArray();
        return types.Length == 0 ? null : (source, types, given.ContainsKey("PassThru"));

        static IEnumerable<string?> Names(Ast? value) => value is ArrayLiteralAst list ? list.Elements.Select(Text) : value is ArrayExpressionAst { SubExpression.Statements: { Count: 1 } only } && Pure(only[0]) is { } inside ? Names(inside) : new[] { Text(value) };
    }

    /// <summary>
    /// Empties the parts of C# code that #if leaves out. Add-Type defines no symbols, but the build of the program does, so the
    /// directives are answered here.
    /// </summary>
    private static string Active(string source)
    {
        if (!Regex.IsMatch(source, @"(?m)^[ \t]*#[ \t]*if\b")) return source;
        var symbols = new HashSet<string>(StringComparer.Ordinal) { "true" };
        // For each open #if: whether its code counts now, and whether one of its branches has counted.
        var open = new Stack<(bool Now, bool Done, bool Outer)>();
        var lines = source.Split('\n');
        for (var index = 0; index < lines.Length; index++)
        {
            var now = open.Count == 0 || open.Peek().Now;
            var found = Regex.Match(lines[index], @"^[ \t]*#[ \t]*(if|elif|else|endif|define|undef)\b(.*)$");
            if (!found.Success) { if (!now) lines[index] = ""; continue; }
            var rest = Regex.Replace(found.Groups[2].Value, "//.*", "").Trim();
            lines[index] = "";
            switch (found.Groups[1].Value)
            {
                case "if": var holds = now && Holds(rest); open.Push((holds, holds, now)); break;
                case "elif" when open.Count > 0: var last = open.Pop(); var next = last.Outer && !last.Done && Holds(rest); open.Push((next, last.Done || next, last.Outer)); break;
                case "else" when open.Count > 0: var before = open.Pop(); open.Push((before.Outer && !before.Done, true, before.Outer)); break;
                case "endif" when open.Count > 0: open.Pop(); break;
                case "define" when now: symbols.Add(rest); break;
                case "undef" when now: symbols.Remove(rest); break;
            }
        }
        return string.Join("\n", lines);

        // Works from the inside out: a name becomes 1 or 0, and then !, ==, && and || in that order.
        bool Holds(string condition)
        {
            var text = Regex.Replace(Regex.Replace(condition, @"\s", ""), @"\w+", item => symbols.Contains(item.Value) ? "1" : "0");
            for (var changed = true; changed;)
            {
                var before = text;
                text = Regex.Replace(text, @"\(([01])\)", "$1").Replace("!0", "1").Replace("!1", "0");
                if (text == before) text = Regex.Replace(text, "([01])(==|!=)([01])", static item => (item.Groups[1].Value == item.Groups[3].Value) == (item.Groups[2].Value == "==") ? "1" : "0");
                if (text == before) text = Regex.Replace(text, "([01])&&([01])", static item => item.Groups[1].Value == "1" && item.Groups[2].Value == "1" ? "1" : "0");
                if (text == before) text = Regex.Replace(text, @"(?<!&&)([01])\|\|([01])(?!&&)", static item => item.Groups[1].Value == "1" || item.Groups[2].Value == "1" ? "1" : "0");
                changed = text != before;
            }
            return text == "1";
        }
    }

    /// <summary>The command itself has nothing left to do, other than to return the types.</summary>
    private string? Written(CommandAst command)
    {
        if (_unit != _script || ReadCode(command) is not { } code || !_readCode.Contains(code.Source)) return null;
        if (!code.PassThru) return "new CommandStage(\"Out-Null\", s, new Arguments())";
        var types = code.Types.Select(static type => $"typeof(global::{type})").ToArray();
        return $"new SourceStage(p => p.WriteAll(new object?[] {{ {string.Join(", ", types)} }}))";
    }

    /// <summary>The name that .NET itself uses, with a slash before a nested type.</summary>
    private string MetadataName(string type)
        => type.LastIndexOf('.') is > 0 and var cut && _codeTypes.ContainsKey(type.Substring(0, cut)) ? MetadataName(type.Substring(0, cut)) + "/" + type.Substring(cut + 1) : type;

    /// <summary>The type with a name that the script writes as text, or null when there is none.</summary>
    private string Known(string name)
    {
        var parsed = Parser.ParseInput("[" + name + "]", out _, out var errors);
        return errors.Length == 0 && parsed.Find(static node => node is TypeExpressionAst, true) is TypeExpressionAst type && _types.Resolve(type.TypeName) is { } found ? $"((object?)typeof({found}))" : "((object?)null)";
    }

    /// <summary>Reads the names of the public types in C# code, those of nested types included.</summary>
    private static IEnumerable<string> PublicTypes(string source)
    {
        var tokens = Regex.Matches(source, """
            //[^\n]* | /\*.*?\*/ | ^[ \t]*\#[^\n]* | \$?@"(?:[^"]|"")*" | @\$"(?:[^"]|"")*" | \$?"(?:\\.|[^"\\\n])*" | '(?:\\.|[^'\\\n])+' | @?[A-Za-z_][\w]*(?:\s*\.\s*[A-Za-z_]\w*)* | [{};<\[\]()]
            """, RegexOptions.IgnorePatternWhitespace | RegexOptions.Singleline | RegexOptions.Multiline).Cast<Match>().Select(static match => match.Value).Where(static token => token[0] is not ('/' or '#' or '"' or '\'' or '$') && !token.StartsWith("@\"", StringComparison.Ordinal) && !token.TrimStart().StartsWith("#", StringComparison.Ordinal)).ToArray();
        // Each open brace belongs to a namespace, to a public type, or to something whose content does not matter.
        var open = new Stack<string?>();
        var prefix = "";
        var isPublic = false;
        string? next = null;
        for (var index = 0; index < tokens.Length; index++)
        {
            var token = tokens[index];
            if (token == "{") { open.Push(next); next = null; isPublic = false; continue; }
            if (token == "}") { if (open.Count > 0) open.Pop(); next = null; isPublic = false; continue; }
            if (token == ";") { if (next is { } whole && whole.EndsWith(".", StringComparison.Ordinal)) prefix = whole; next = null; isPublic = false; continue; }
            if (open.Any(static item => item is null) || next is not null) continue;
            if (token == "public") { isPublic = true; continue; }
            if (token is "private" or "internal" or "protected") { isPublic = false; continue; }
            if (index + 1 >= tokens.Length) continue;
            var within = prefix + (open.Count > 0 ? open.Peek() : "");
            if (token == "namespace") next = (open.Count > 0 ? open.Peek() : "") + Regex.Replace(tokens[++index], @"\s", "") + ".";
            else if (token is "class" or "struct" or "enum" or "interface" && char.IsLetter(tokens[index + 1][0]) | tokens[index + 1][0] == '_')
            {
                var name = within + tokens[++index];
                // A generic type cannot be named without its arguments.
                if (isPublic && !(index + 1 < tokens.Length && tokens[index + 1] == "<")) { yield return name; next = name + "."; }
            }
        }
    }
}
