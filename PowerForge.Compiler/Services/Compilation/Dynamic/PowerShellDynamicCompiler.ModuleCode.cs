using System.Management.Automation.Language;
using System.Text.RegularExpressions;

namespace PowerForge;

/// <summary>Follows the calls a script makes into packaged script modules, whose code can need other modules or a certain PowerShell.</summary>
internal sealed partial class PowerShellDynamicCompiler
{
    /// <summary>More code than this belongs to modules that are generated, and reading it would take longer than the build.</summary>
    private const long MostModuleCode = 10_000_000;

    /// <summary>Code that looks where it runs before it uses something that only one PowerShell has.</summary>
    private static readonly Regex Checked = new(@"PSVersionTable|PSEdition|IsCoreCLR|Get-Command\b", RegexOptions.IgnoreCase);

    private readonly Dictionary<string, Dictionary<string, List<Ast>>> _moduleCode = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<Ast> _followed = new();
    /// <summary>Commands that only the code of a module calls, with the name of that module.</summary>
    private readonly Dictionary<string, string> _inModules = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Commands that a module only calls after it has looked whether it can.</summary>
    private readonly HashSet<string> _optional = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Adds the commands that the called functions of packaged modules use. False when that found nothing new.</summary>
    private bool FollowModules()
    {
        var found = false;
        for (var grown = true; grown;)
        {
            grown = false;
            foreach (var module in _hosted.Values.ToArray())
            {
                if (!_moduleCode.TryGetValue(module.Folder, out var code)) _moduleCode[module.Folder] = code = ReadModuleCode(module);
                // Tools\Get-Item only means the function of that module.
                foreach (var name in _called.Keys.Append("").Select(name => name.StartsWith(module.Name + "\\", StringComparison.OrdinalIgnoreCase) ? name.Substring(module.Name.Length + 1) : name).Where(code.ContainsKey).Distinct(StringComparer.OrdinalIgnoreCase).ToArray())
                    foreach (var body in code[name])
                        if (_followed.Add(body)) { Follow(body, module, code); grown = found = true; }
            }
        }
        return found;
    }

    private void Follow(Ast body, PowerShellHostedModule module, Dictionary<string, List<Ast>> code)
    {
        var looks = Checked.IsMatch(body.Extent.Text);
        foreach (var command in body.FindAll(static node => node is CommandAst, true).Cast<CommandAst>())
        {
            if (body is ScriptBlockAst && IsInFunction(command) || command.GetCommandName() is not { } name) continue;
            if (name.Equals("Import-Module", StringComparison.OrdinalIgnoreCase) || name.Equals("ipmo", StringComparison.OrdinalIgnoreCase)) { ImportFrom(command, module); continue; }
            if (_called.ContainsKey(name)) continue;
            var guarded = looks && IsGuarded(command, body);
            if (guarded && PowerShellPackagedCommands.OnlyInWindowsPowerShell.Contains(name)) continue;
            if (guarded) _optional.Add(name);
            _called[name] = (command, _script);
            if (!code.ContainsKey(name)) _inModules[name] = module.Name;
            else _defined.Add(name);
        }
    }

    /// <summary>Whether a condition about where the code runs decides if a command is called.</summary>
    private static bool IsGuarded(CommandAst command, Ast body)
    {
        static string Unscoped(string name) => name.Substring(name.IndexOf(':') + 1);
        var answers = new HashSet<string>(body.FindAll(static node => node is AssignmentStatementAst { Left: VariableExpressionAst } known && Checked.IsMatch(known.Right.Extent.Text), true)
            .Select(static node => Unscoped(((VariableExpressionAst)((AssignmentStatementAst)node).Left).VariablePath.UserPath)), StringComparer.OrdinalIgnoreCase);
        bool Asks(Ast? node) => node is not null && (Checked.IsMatch(node.Extent.Text) || node.Find(item => item is VariableExpressionAst variable && answers.Contains(Unscoped(variable.VariablePath.UserPath)), true) is not null);
        static bool Leaves(StatementBlockAst block) => block.Statements.LastOrDefault() is ReturnStatementAst or ThrowStatementAst or ExitStatementAst or ContinueStatementAst or BreakStatementAst;
        for (Ast node = command; node != body && node.Parent is { } parent; node = parent)
        {
            switch (parent)
            {
                case IfStatementAst choice when choice.Clauses.All(clause => clause.Item1 != node) && choice.Clauses.Any(clause => Asks(clause.Item1)):
                case SwitchStatementAst selection when selection.Condition != node && (Asks(selection.Condition) || selection.Clauses.Any(clause => clause.Item1 != node && Asks(clause.Item1))):
                case TernaryExpressionAst either when either.Condition != node && Asks(either.Condition):
                case BinaryExpressionAst { Operator: TokenKind.And or TokenKind.Or } both when both.Right == node && Asks(both.Left):
                    return true;
            }
            var siblings = parent switch { StatementBlockAst block => block.Statements, NamedBlockAst block => block.Statements, _ => null };
            if (siblings?.TakeWhile(item => item != node).OfType<IfStatementAst>().Any(earlier => earlier.Clauses.Any(clause => Asks(clause.Item1) && Leaves(clause.Item2))) == true) return true;
        }
        return false;
    }

    /// <summary>The module's own files are packaged with it, so only other modules matter.</summary>
    private void ImportFrom(CommandAst command, PowerShellHostedModule module)
    {
        if (command.Extent.Text.IndexOfAny(new[] { '/', '\\' }) >= 0 || command.CommandElements.Skip(1).All(item => item is CommandParameterAst || Text(item, module.Folder) is null)) return;
        Quietly(module.Name, () => { foreach (var _ in HostImport(command)) { } });
    }

    /// <summary>A module that cannot be included stops the build only when the script itself asks for it.</summary>
    private void Quietly(string module, Action host)
    {
        var before = _blockers.Count;
        host();
        foreach (var blocker in _blockers.Skip(before).ToArray()) _notes.Add($"The module {module} uses another module that isn't included: {blocker.Message}");
        _blockers.RemoveRange(before, _blockers.Count - before);
    }

    private static bool IsInFunction(Ast node)
    {
        for (var parent = node.Parent; parent is not null; parent = parent.Parent) if (parent is FunctionDefinitionAst) return true;
        return false;
    }

    /// <summary>The functions of a module by name, also by their alias. The code that runs when it loads has no name.</summary>
    private static Dictionary<string, List<Ast>> ReadModuleCode(PowerShellHostedModule module)
    {
        var result = new Dictionary<string, List<Ast>>(StringComparer.OrdinalIgnoreCase);
        void Add(string name, Ast body) { if (!result.TryGetValue(name, out var known)) result[name] = known = new(); known.Add(body); }
        var files = new DirectoryInfo(module.Folder).EnumerateFiles("*.ps*1", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true })
            .Where(static file => file.Extension.ToLowerInvariant() is ".psm1" or ".ps1").ToArray();
        if (!files.Any(static file => file.Extension.Equals(".psm1", StringComparison.OrdinalIgnoreCase)) || files.Sum(static file => file.Length) > MostModuleCode) return result;
        foreach (var file in files)
        {
            ScriptBlockAst syntax;
            try { syntax = Parser.ParseFile(file.FullName, out _, out _); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { continue; }
            if (file.Name.Equals(module.Name + ".psm1", StringComparison.OrdinalIgnoreCase)) Add("", syntax);
            foreach (var function in syntax.FindAll(static node => node is FunctionDefinitionAst, true).Cast<FunctionDefinitionAst>())
            {
                Add(FunctionName(function), function);
                foreach (var alias in (function.Body.ParamBlock?.Attributes ?? Enumerable.Empty<AttributeAst>()).Where(static item => item.TypeName.Name.Equals("Alias", StringComparison.OrdinalIgnoreCase)).SelectMany(static item => item.PositionalArguments).OfType<StringConstantExpressionAst>())
                    Add(alias.Value, function);
            }
        }
        return result;
    }
}
