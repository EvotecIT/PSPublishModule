using System.Management.Automation.Language;

namespace PowerForge;

/// <summary>A file or folder that is packaged for the script to read.</summary>
/// <param name="Number">Names the variable through which the scripts reach it.</param>
/// <param name="Path">Where it is on this machine.</param>
internal sealed record PowerShellHostedData(int Number, string Path);

/// <summary>Files that a packaged script reads, such as templates, settings and tools.</summary>
internal sealed partial class PowerShellDynamicCompiler
{
    private static readonly StringComparison PathComparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
    private readonly List<PowerShellHostedData> _included = new();
    private readonly HashSet<PowerShellHostedData> _reached = new();

    /// <summary>
    /// Points paths to included files at the packaged copy. A path that is only known at run time is changed up to the
    /// included folder, so that "$PSScriptRoot/templates/$name.html" works too.
    /// </summary>
    private List<(int Start, int End, string Text)> HostData(ScriptBlockAst syntax)
    {
        var changes = new List<(int, int, string)>();
        if (_included.Count == 0) return changes;
        foreach (var node in syntax.FindAll(static node => node is ExpandableStringExpressionAst or BinaryExpressionAst or InvokeMemberExpressionAst or CommandAst, true))
        {
            var folder = FolderOf(node);
            // These give an object that knows more than its path. The path in them is changed on its own.
            if (node is CommandAst getter && getter.GetCommandName()?.ToLowerInvariant() is "get-item" or "gi" or "resolve-path" or "rvpa") continue;
            if (Text(node, folder) is { } path)
            {
                // Scripts and modules are packaged with the paths in them settled.
                if (Path.IsPathRooted(path) && Path.GetExtension(path).ToLowerInvariant() is not (".ps1" or ".psm1" or ".psd1") && Included(path) is var (data, rest))
                    changes.Add((node.Extent.StartOffset, node.Extent.EndOffset, rest.Length == 0 ? Variable(data) : "\"" + Variable(data) + rest.Replace("`", "``").Replace("$", "`$").Replace("\"", "`\"") + "\""));
            }
            else if (node is ExpandableStringExpressionAst { StringConstantType: StringConstantType.DoubleQuoted or StringConstantType.BareWord } text && text.NestedExpressions[0] is var first && first.Extent.StartOffset == ContentOf(text) && Text(first, folder) is { } start)
            {
                if (Known(text, first.Extent.EndOffset, start, "") is var (data, length)) changes.Add((first.Extent.StartOffset, first.Extent.EndOffset + length, Variable(data)));
            }
            else if (node is CommandAst command && command.GetCommandName() is { } name && name.Equals("Join-Path", StringComparison.OrdinalIgnoreCase) && !(command.CommandElements.ElementAtOrDefault(1) is CommandParameterAst parameter && parameter.ParameterName.StartsWith("c", StringComparison.OrdinalIgnoreCase)) &&
                command.CommandElements.Skip(1).Where(static item => item is not CommandParameterAst).Take(2).ToArray() is [var parent, ExpandableStringExpressionAst { StringConstantType: StringConstantType.DoubleQuoted or StringConstantType.BareWord } child] && Text(parent, folder) is { } place && Known(child, ContentOf(child), place, "/") is var (item, used))
            {
                changes.Add((parent.Extent.StartOffset, parent.Extent.EndOffset, Variable(item)));
                changes.Add((ContentOf(child), ContentOf(child) + used, ""));
            }
        }
        return changes;
    }

    private static string Variable(PowerShellHostedData data) => "${env:HostedData" + data.Number + "}";

    private static int ContentOf(ExpandableStringExpressionAst text) => text.Extent.StartOffset + (text.StringConstantType == StringConstantType.DoubleQuoted ? 1 : 0);

    /// <summary>The included file or folder that a path is, or is in, and the rest of the path.</summary>
    private (PowerShellHostedData Data, string Below)? Included(string path)
    {
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path.Replace('\\', Path.DirectorySeparatorChar)));
        foreach (var data in _included)
        {
            if (!full.StartsWith(data.Path, PathComparison) || full.Length > data.Path.Length && full[data.Path.Length] != Path.DirectorySeparatorChar) continue;
            _reached.Add(data);
            return (data, full.Substring(data.Path.Length).Replace('\\', '/'));
        }
        return null;
    }

    /// <summary>How much of the fixed text at a position in a string leads to an included folder.</summary>
    private (PowerShellHostedData Data, int Length)? Known(ExpandableStringExpressionAst text, int position, string folder, string separator)
    {
        var next = text.NestedExpressions.Select(static item => item.Extent.StartOffset).First(offset => offset >= position);
        var known = text.Extent.Text.Substring(position - text.Extent.StartOffset, next - position);
        for (var end = known.IndexOfAny(new[] { '/', '\\' }, Math.Min(1, known.Length)); end > 0; end = known.IndexOfAny(new[] { '/', '\\' }, end + 1))
            if (known.IndexOf('`', 0, end) < 0 && Included(folder + separator + known.Substring(0, end)) is var (data, rest) && rest.Length == 0) return (data, end);
        return null;
    }
}
