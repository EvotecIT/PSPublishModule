using System.Management.Automation.Language;
using System.Text;

namespace PowerForge;

/// <summary>Other script files that a script runs or dot-sources. They are compiled into the executable.</summary>
internal sealed partial class PowerShellDynamicCompiler
{
    /// <summary>One script file. The place is where it is, seen from the script.</summary>
    private sealed record ScriptFile(string Place, string Field, ScriptBlockAst Syntax)
    {
        internal string Name => Path.GetFileName(Place);
        internal string Folder => Path.GetDirectoryName(Place)!.Replace('\\', '/');
    }

    private readonly Dictionary<string, ScriptFile> _scripts = new(StringComparer.Ordinal);
    /// <summary>The file that each command runs.</summary>
    private readonly Dictionary<CommandAst, ScriptFile> _runs = new();
    /// <summary>Statements that only load files: the files take their place. Statements that prepare such a list have none.</summary>
    private readonly Dictionary<StatementAst, (List<ScriptFile> Files, string Item)> _loads = new();
    /// <summary>The file whose code is being compiled, or null for the script itself.</summary>
    private ScriptFile? _file;

    /// <summary>Reads what must be known about a script or script file before any code is compiled, and follows the files it uses.</summary>
    private void Declare(ScriptBlockAst syntax)
    {
        foreach (var use in syntax.UsingStatements)
            if (use.UsingStatementKind == UsingStatementKind.Namespace) _types.Import(use.Name.Value);
            else if (use.UsingStatementKind != UsingStatementKind.Module || !UseModule(_script, use)) Block(use, PowerShellDynamicBlockerKind.Syntax, "using " + use.UsingStatementKind.ToString().ToLowerInvariant());
        if (syntax.ScriptRequirements is { } required && (required.RequiredModules.Count > 0 || required.IsElevationRequired))
            Block(syntax, PowerShellDynamicBlockerKind.Syntax, "#Requires", "A #Requires statement for modules or elevation is not supported.");
        // The runtime behaves like PowerShell 7, so a script that asks for something else is not for it.
        else if (SnapIn.IsMatch(syntax.Extent.Text) || syntax.ScriptRequirements is { } needs && (needs.RequiredPSEditions.Count > 0 && !needs.RequiredPSEditions.Contains("Core", StringComparer.OrdinalIgnoreCase) ||
            needs.RequiredPSVersion > Version.Parse(PowerShellCompilationGeneratedPackageCatalog.GetVersion("Microsoft.PowerShell.SDK"))))
            Block(syntax, PowerShellDynamicBlockerKind.Syntax, "#Requires", "The script requires a different PowerShell than the one a compiled script behaves like.");
        foreach (var function in syntax.FindAll(static node => node is FunctionDefinitionAst { Parent: not FunctionMemberAst }, true).Cast<FunctionDefinitionAst>())
            _script.Inner.Add(FunctionName(function));
        DeclareTypes(_script, syntax);
        _strict |= MayBeStrict(syntax);
        _defaults |= MentionsDefaults(syntax);
        Imports(syntax);
        foreach (var command in syntax.FindAll(static node => node is CommandAst, true).Cast<CommandAst>())
        {
            if (IsAliasing(command) && Alias(command) is { } alias) _script.Inner.Add(alias.Name);
            else if (RunsFile(command) is { } path) { if (LoadScript(path, command) is { } file) _runs[command] = file; }
            else if (command.InvocationOperator == TokenKind.Dot) LoadListed(command);
        }
    }

    /// <summary>The script file that a command names, if there is one.</summary>
    private string? RunsFile(CommandAst command)
    {
        var target = command.CommandElements[0];
        if (target is ScriptBlockExpressionAst || (command.InvocationOperator == TokenKind.Unknown ? command.GetCommandName() : Text(target, FolderOf(command))) is not { } name || !IsScript(name) || name.IndexOfAny(new[] { '/', '\\' }) < 0) return null;
        name = name.Replace('\\', Path.DirectorySeparatorChar);
        if (!Path.IsPathRooted(name)) { if (Here(command) is not { } here) return null; name = Path.Combine(here, name); }
        var path = Path.GetFullPath(name);
        return File.Exists(path) ? path : null;
    }

    /// <summary>Follows a loop that dot-sources every file of a folder. The folder isn't there when the program runs, so the files take the place of the loop.</summary>
    private void LoadListed(CommandAst dot)
    {
        StatementAst statement = dot.Parent as StatementAst ?? throw new InvalidOperationException("A command belongs to a statement.");
        for (Ast node = dot; node is not null; node = node.Parent) if (node is StatementAst outer) { statement = outer; if (node.Parent is NamedBlockAst { Parent: ScriptBlockAst { Parent: null } }) break; }
        var listings = new List<(CommandAst Command, List<string> Files)>();
        if (statement.Parent is not NamedBlockAst || !OnlyLoads(statement, dot) || statement.FindAll(static node => node is CommandAst { InvocationOperator: TokenKind.Dot }, true).Count() != 1 || Sourced(dot, FolderOf(dot), listings) is not { } paths || listings.Count == 0) return;
        var prepared = new List<StatementAst>();
        foreach (var (listing, _) in listings.Where(item => !Contains(statement, item.Command)))
        {
            // The variable that holds the list must have no other use.
            StatementAst? from = null;
            for (Ast node = listing; node is not null; node = node.Parent) if (node is AssignmentStatementAst { Parent: NamedBlockAst } found) from = found;
            if (from is not AssignmentStatementAst { Left: VariableExpressionAst list }) return;
            if (statement.Parent.FindAll(node => node is VariableExpressionAst other && other != list && other.VariablePath.UserPath.Equals(list.VariablePath.UserPath, StringComparison.OrdinalIgnoreCase), true).Any(use => !Contains(statement, use))) return;
            prepared.Add(from);
        }
        var files = new List<ScriptFile>();
        foreach (var path in paths) if (LoadScript(path, dot) is { } file) files.Add(file);
        // The variable that stands for each file. The files can read it, and so can the code after a foreach loop.
        _loads[statement] = (files, ((VariableExpressionAst)dot.CommandElements[0].Find(static node => node is VariableExpressionAst, true)).VariablePath.UserPath);
        foreach (var item in prepared) _loads[item] = (new(), "");
    }

    private static bool Contains(Ast outer, Ast inner) => inner.Extent.StartOffset >= outer.Extent.StartOffset && inner.Extent.EndOffset <= outer.Extent.EndOffset;

    private ScriptFile? LoadScript(string path, Ast source)
    {
        if (_scripts.TryGetValue(Actual(path), out var known)) return known;
        if (SameFile(path, Path.GetFullPath(_script.Path))) { Block(source, PowerShellDynamicBlockerKind.Syntax, "script that runs itself"); return null; }
        var place = Path.GetRelativePath(Path.GetDirectoryName(Path.GetFullPath(_script.Path))!, path).Replace('\\', '/');
        if (Path.IsPathRooted(place)) { Block(source, PowerShellDynamicBlockerKind.Syntax, Path.GetFileName(path), $"The script file '{path}' is on another drive than the script."); return null; }
        var (syntax, _, errors) = ReadFile(path);
        errors = errors.Where(error => !IsUsing(error, syntax) && !IsLoaded(error, _script)).ToArray();
        foreach (var error in errors) _blockers.Add(new(PowerShellDynamicBlockerKind.Syntax, "ParseError", error.Message, error.Extent.StartLineNumber, Path.GetFileName(path)));
        if (errors.Length > 0) return null;
        // Files can use each other, so this one is known before what it uses is read.
        var file = _scripts[Actual(path)] = new(place, "file" + _scripts.Count, syntax);
        Declare(syntax);
        return file;
    }

    /// <summary>Compiles the script files, and returns their declarations.</summary>
    private string Scripts()
    {
        var result = new StringBuilder();
        foreach (var file in _scripts.Values)
        {
            _file = file;
            Lifecycle(file.Syntax);
            result.Append($"    private static readonly PsFunction {file.Field} = new({Quote(file.Name)}, {Parameters(file.Syntax.ParamBlock, null)}, {Options(file.Syntax.ParamBlock)}, {Method(file.Syntax.BeginBlock)}, {Method(file.Syntax.ProcessBlock)}, {Method(file.Syntax.EndBlock)}) {{ File = {Quote(file.Place)} }};\n");
        }
        _file = null;
        return result.ToString();
    }

    private string Load(IEnumerable<ScriptFile> files, string item, string output)
        => ";" + string.Concat(files.Select(file => $" Blocks.Load(s, {output}, {file.Field}, {Quote(item)});"));

    private string RunFile(CommandAst command, ScriptFile file, Frame frame)
        => $"{file.Field}.Call(s, {Arguments(command.CommandElements.Skip(1), frame)}, {(command.InvocationOperator switch { TokenKind.Dot => "\".\"", TokenKind.Ampersand => "\"&\"", _ => Quote(command.GetCommandName()) })})";

    private string Dot(CommandAst command, Frame frame)
    {
        var target = command.CommandElements[0];
        string Given() => Arguments(command.CommandElements.Skip(1), frame);
        if (target is ScriptBlockExpressionAst || target is not StringConstantExpressionAst && IsBlock(target)) return $"Blocks.Dot(s, {Expression((ExpressionAst)target, frame)}, {Given()})";
        if (command.GetCommandName() is { } name && Calls(name)) { Demand(name); return $"s.Function({Quote(name)}).Call(s, {Given()}, \".\")"; }
        return Block(command, PowerShellDynamicBlockerKind.Syntax, "dot-sourcing", "The file to dot-source must be known when the script is compiled: a path built from $PSScriptRoot, or a loop over Get-ChildItem. A relative path also needs a known location.");
    }
}
