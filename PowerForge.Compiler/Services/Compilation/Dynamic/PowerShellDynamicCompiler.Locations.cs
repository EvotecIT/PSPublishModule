using System.Management.Automation.Language;
using System.Text.RegularExpressions;

namespace PowerForge;

/// <summary>
/// Follows the script through the commands that change the current location, because PowerShell resolves relative paths from there.
/// The script is taken to start in its own folder. A location that depends on how the script runs is unknown.
/// </summary>
internal sealed partial class PowerShellDynamicCompiler
{
    private static readonly Regex Saves = new(@"^\(?(\$pwd|get-location|gl|pwd)\)?(\.path)?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private readonly Dictionary<string, (ScriptBlockAst Syntax, string Text, ParseError[] Errors)> _read = new(StringComparer.Ordinal);
    /// <summary>The location at each command that can run, or null where it is unknown.</summary>
    private readonly Dictionary<CommandAst, string?> _places = new();
    private readonly HashSet<Ast> _located = new();
    private readonly Dictionary<string, FunctionDefinitionAst> _reachable = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string?> _saved = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string?[]> _ends = new(StringComparer.Ordinal);
    private readonly HashSet<string> _following = new(StringComparer.Ordinal);
    private bool _moves;
    /// <summary>The current location, after those that Pop-Location goes back to.</summary>
    private string?[] _at = System.Array.Empty<string?>();

    private void Locate(ScriptBlockAst script)
    {
        _at = new string?[] { Home };
        Known(script);
        Follow(script);
    }

    private string Home => Path.GetDirectoryName(Path.GetFullPath(_script.Path))!;

    /// <summary>The location at a command. A module isn't followed, so its own folder is the best guess.</summary>
    private string? Here(CommandAst command)
    {
        if (_places.TryGetValue(command, out var place)) return place;
        Ast root = command;
        while (root.Parent is not null) root = root.Parent;
        return !_located.Contains(root) ? FolderOf(command) : _moves ? null : Home;
    }

    /// <summary>Where to look for a module that is given as a relative path, or null if that is unknown.</summary>
    private string? ModuleFolder(string name, CommandAst command)
        => name.IndexOfAny(new[] { '/', '\\' }) >= 0 && !Path.IsPathRooted(name) ? Here(command) : FolderOf(command);

    /// <summary>Reads a script file once, so that what is known about its commands is found again.</summary>
    private (ScriptBlockAst Syntax, string Text, ParseError[] Errors) ReadFile(string path)
    {
        if (_read.TryGetValue(Actual(path), out var known)) return known;
        var text = ReadScript(path);
        var syntax = Parser.ParseInput(text, path, out _, out var errors);
        Known(syntax);
        return _read[Actual(path)] = (syntax, text, errors);
    }

    private void Known(ScriptBlockAst syntax)
    {
        _located.Add(syntax);
        _moves |= syntax.Find(static node => node is CommandAst command && IsMove(command) || node is InvokeMemberExpressionAst call && IsMove(call), true) is not null;
    }

    private static bool IsMove(CommandAst command)
        => Unqualified(command.GetCommandName())?.ToLowerInvariant() is "set-location" or "push-location" or "pop-location" or "cd" or "chdir" or "sl" or "pushd" or "popd" or "cd.." or "cd\\" or "cd~";

    private static bool IsMove(InvokeMemberExpressionAst call) => call.Member is StringConstantExpressionAst { Value: var name } && name.EndsWith("Location", StringComparison.OrdinalIgnoreCase);

    private void Follow(Ast? node)
    {
        switch (node)
        {
            case null or TypeDefinitionAst: return;
            case FunctionDefinitionAst function: _reachable[FunctionName(function)] = function; return;
            case IfStatementAst choice:
                var ends = new List<string?[]>();
                foreach (var (condition, body) in choice.Clauses)
                {
                    Follow(condition);
                    Branch(_at, body, ends);
                }
                if (choice.ElseClause is null) ends.Add(_at); else Branch(_at, choice.ElseClause, ends);
                Join(ends);
                return;
            case SwitchStatementAst choice:
                Follow(choice.Condition);
                var cases = new List<string?[]> { _at };
                foreach (var (_, body) in choice.Clauses) Branch(_at, body, cases);
                if (choice.Default is not null) Branch(_at, choice.Default, cases);
                Join(cases);
                return;
            case TryStatementAst attempt:
                var before = _at;
                var results = new List<string?[]>();
                Follow(attempt.Body);
                if (!Leaves(attempt.Body)) results.Add(_at);
                // The error can come before or after a change.
                var failed = Merge(before, _at);
                foreach (var handler in attempt.CatchClauses) Branch(failed, handler.Body, results);
                Join(results);
                Follow(attempt.Finally);
                return;
            case LoopStatementAst or TrapStatementAst or ScriptBlockExpressionAst:
                // This can run any number of times, and starts again where it ended.
                var start = _at;
                Inside(node);
                if (start.SequenceEqual(_at)) return;
                _at = Merge(start, _at);
                Inside(node);
                _at = Merge(start, _at);
                return;
            case AssignmentStatementAst { Left: VariableExpressionAst variable } assignment:
                Follow(assignment.Right);
                if (assignment.Operator == TokenKind.Equals && Saves.IsMatch(assignment.Right.Extent.Text)) _saved[variable.VariablePath.UserPath] = _at[^1];
                else _saved.Remove(variable.VariablePath.UserPath);
                return;
            case InvokeMemberExpressionAst call when IsMove(call):
                Inside(call);
                Move(null);
                return;
            case CommandAst command:
                Inside(command);
                Run(command);
                return;
            default: Inside(node); return;
        }
    }

    private void Inside(Ast node)
    {
        foreach (var child in node.FindAll(item => item.Parent == node, true)) Follow(child);
    }

    private void Branch(string?[] start, StatementBlockAst body, List<string?[]> ends)
    {
        var after = _at;
        _at = start;
        Follow(body);
        if (!Leaves(body)) ends.Add(_at);
        _at = after;
    }

    /// <summary>Nothing after such a block runs with the location that it leaves.</summary>
    private static bool Leaves(StatementBlockAst body) => body.Statements.LastOrDefault() is ReturnStatementAst or ExitStatementAst or ThrowStatementAst;

    private void Join(List<string?[]> ends) { if (ends.Count > 0) _at = ends.Aggregate(Merge); }

    private static string?[] Merge(string?[] left, string?[] right)
        => left.Length != right.Length ? new string?[] { null } : left.Zip(right, static (one, other) => one == other ? one : null).ToArray();

    private void Move(string? place) => _at = _at.Take(_at.Length - 1).Append(place).ToArray();

    private void Run(CommandAst command)
    {
        _places[command] = _places.TryGetValue(command, out var other) && other != _at[^1] ? null : _at[^1];
        if (IsMove(command))
        {
            var name = Unqualified(command.GetCommandName())!.ToLowerInvariant();
            if (name is "pop-location" or "popd")
            {
                if (command.CommandElements.Count > 1) Move(null);
                else if (_at.Length > 1) _at = _at.Take(_at.Length - 1).ToArray();
                return;
            }
            var pushes = name is "push-location" or "pushd";
            var place = pushes && command.CommandElements.Count == 1 ? _at[^1] : Target(command);
            if (pushes) _at = _at.Append(place).ToArray(); else Move(place);
        }
        else if (RunsFile(command) is { } path) Through(Actual(path), () => ReadFile(path).Syntax);
        else if (command.GetCommandName() is { } called && _reachable.TryGetValue(called, out var function)) Through("function " + function.Extent.File + function.Extent.StartOffset, () => function.Body);
    }

    /// <summary>Follows a file or function that is called. The location it leaves is also the caller's.</summary>
    private void Through(string name, Func<ScriptBlockAst> code)
    {
        var key = name + "\n" + string.Join("\n", _at.Select(static place => place ?? "?"));
        if (_ends.TryGetValue(key, out var end)) { _at = end; return; }
        if (!_following.Add(name)) return;
        Follow(code());
        _following.Remove(name);
        _ends[key] = _at;
    }

    /// <summary>The folder that Set-Location or Push-Location goes to, if it is known.</summary>
    private string? Target(CommandAst command)
    {
        CommandElementAst? given = null;
        for (var index = 1; index < command.CommandElements.Count; index++)
        {
            var element = command.CommandElements[index];
            if (element is not CommandParameterAst parameter) { if (given is not null) return null; given = element; continue; }
            switch (parameter.ParameterName.ToLowerInvariant())
            {
                case "path" or "literalpath": if (parameter.Argument is not null) given = parameter.Argument; break;
                case "erroraction" or "ea": if (parameter.Argument is null) index++; break;
                case "passthru": break;
                default: return null;
            }
        }
        if (given is VariableExpressionAst variable && _saved.TryGetValue(variable.VariablePath.UserPath, out var saved)) return saved;
        // Other drives, the home folder and the history of locations are not followed.
        if (Text(given, FolderOf(command)) is not { Length: > 0 } text || text is "-" or "+" || text[0] == '~' || text.IndexOfAny(new[] { '*', '?', '[' }) >= 0) return null;
        text = text.Replace('\\', Path.DirectorySeparatorChar);
        if (Path.IsPathRooted(text)) return Path.GetFullPath(text);
        return text.IndexOf(':') >= 0 || _at[^1] is not { } here ? null : Path.GetFullPath(Path.Combine(here, text));
    }
}
