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
            if (guarded && PowerShellPackagedCommands.OnlyInWindowsPowerShell.Contains(name) && IsLeftOut(command, body)) continue;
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

    /// <summary>Whether a condition about the edition or version keeps PowerShell 7 away from a command.</summary>
    private static bool IsLeftOut(CommandAst command, Ast body)
    {
        static bool Leaves(StatementBlockAst block) => block.Statements.LastOrDefault() is ReturnStatementAst or ThrowStatementAst or ExitStatementAst or ContinueStatementAst or BreakStatementAst;
        // Only a clause that certainly runs, after others that certainly do not, says anything about what follows.
        bool Ends(IfStatementAst choice)
        {
            foreach (var clause in choice.Clauses)
                switch (InPowerShell7(clause.Item1, body)) { case true: return Leaves(clause.Item2); case null: return false; }
            return choice.ElseClause is { } last && Leaves(last);
        }
        for (Ast node = command; node != body && node.Parent is { } parent; node = parent)
        {
            switch (parent)
            {
                case IfStatementAst choice:
                    var place = choice.Clauses.TakeWhile(clause => clause.Item1 != node && clause.Item2 != node).Count();
                    if (choice.Clauses.Take(place).Any(clause => InPowerShell7(clause.Item1, body) == true)) return true;
                    if (place < choice.Clauses.Count && choice.Clauses[place].Item2 == node && InPowerShell7(choice.Clauses[place].Item1, body) == false) return true;
                    break;
                case TernaryExpressionAst either when either.IfTrue == node && InPowerShell7(either.Condition, body) == false || either.IfFalse == node && InPowerShell7(either.Condition, body) == true:
                case BinaryExpressionAst { Operator: TokenKind.And } both when both.Right == node && InPowerShell7(both.Left, body) == false:
                case BinaryExpressionAst { Operator: TokenKind.Or } any when any.Right == node && InPowerShell7(any.Left, body) == true:
                    return true;
            }
            var siblings = parent switch { StatementBlockAst block => block.Statements, NamedBlockAst block => block.Statements, _ => null };
            if (siblings?.TakeWhile(item => item != node).OfType<IfStatementAst>().Any(Ends) == true) return true;
        }
        return false;
    }

    /// <summary>What a condition is in PowerShell 7, or null when that does not show.</summary>
    private static bool? InPowerShell7(Ast? node, Ast body)
    {
        switch (node)
        {
            case ParenExpressionAst paren: return InPowerShell7(paren.Pipeline, body);
            case PipelineAst { PipelineElements: { Count: 1 } elements }: return InPowerShell7(elements[0], body);
            case CommandExpressionAst expression: return InPowerShell7(expression.Expression, body);
            case UnaryExpressionAst { TokenKind: TokenKind.Not or TokenKind.Exclaim } not: return !InPowerShell7(not.Child, body);
            case BinaryExpressionAst { Operator: TokenKind.And } both:
                var (first, second) = (InPowerShell7(both.Left, body), InPowerShell7(both.Right, body));
                return first == false || second == false ? false : first == true && second == true ? true : null;
            case BinaryExpressionAst { Operator: TokenKind.Or } any:
                var (left, right) = (InPowerShell7(any.Left, body), InPowerShell7(any.Right, body));
                return left == true || right == true ? true : left == false && right == false ? false : null;
            case BinaryExpressionAst comparison when comparison.Right is ConstantExpressionAst or ConvertExpressionAst { Child: ConstantExpressionAst }: return Compares(comparison);
            case CommandAst command when "Get-Command".Equals(command.GetCommandName(), StringComparison.OrdinalIgnoreCase):
                var names = command.CommandElements.Skip(1).OfType<StringConstantExpressionAst>().Select(static item => item.Value).ToArray();
                return names.Any(PowerShellPackagedCommands.OnlyInWindowsPowerShell.Contains) ? false : null;
            case VariableExpressionAst variable:
                var name = variable.VariablePath.UserPath;
                if (name.Equals("IsCoreCLR", StringComparison.OrdinalIgnoreCase)) return true;
                bool Same(Ast? item) => item is VariableExpressionAst other && other.VariablePath.UserPath.Equals(name, StringComparison.OrdinalIgnoreCase);
                var values = body.FindAll(item => item switch
                {
                    AssignmentStatementAst change => change.Left.Find(Same, true) is not null,
                    UnaryExpressionAst { TokenKind: TokenKind.PlusPlus or TokenKind.MinusMinus or TokenKind.PostfixPlusPlus or TokenKind.PostfixMinusMinus } step => Same(step.Child),
                    ForEachStatementAst loop => Same(loop.Variable),
                    _ => false
                }, true).ToArray();
                return values.Length == 1 && values[0] is AssignmentStatementAst { Operator: TokenKind.Equals, Left: VariableExpressionAst } value && RunsBefore(value, variable) ? InPowerShell7(value.Right, body) : null;
            default: return null;
        }
    }

    /// <summary>Whether a statement always runs before a later place: it is in a block around that place, or in the begin block.</summary>
    private static bool RunsBefore(StatementAst statement, Ast place)
    {
        if (statement.Extent.EndOffset > place.Extent.StartOffset) return false;
        for (var around = place.Parent; around is not null; around = around.Parent)
            if (around == statement.Parent || around is ScriptBlockAst { BeginBlock: { } begin } && begin == statement.Parent) return true;
        return false;
    }

    private static bool? Compares(BinaryExpressionAst comparison)
    {
        var text = ((comparison.Right as ConvertExpressionAst)?.Child ?? comparison.Right) is ConstantExpressionAst constant ? string.Format(System.Globalization.CultureInfo.InvariantCulture, "{0}", constant.Value) : "";
        int order;
        switch (comparison.Left.Extent.Text.Replace("global:", "").ToLowerInvariant())
        {
            case "$psversiontable.psversion.major" when int.TryParse(text, out var major): order = 7.CompareTo(major); break;
            case "$psversiontable.psversion" when Version.TryParse(text.IndexOf('.') < 0 ? text + ".0" : text, out var version): order = Version.Parse(PowerShellCompilationGeneratedPackageCatalog.GetVersion("Microsoft.PowerShell.SDK")).CompareTo(version); break;
            case "$psversiontable.psedition" or "$psedition": order = text.Equals("Core", comparison.Operator is TokenKind.Ceq or TokenKind.Cne ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase) ? 0 : 1; break;
            default: return null;
        }
        return comparison.Operator switch
        {
            TokenKind.Ieq or TokenKind.Ceq => order == 0, TokenKind.Ine or TokenKind.Cne => order != 0, TokenKind.Igt => order > 0, TokenKind.Ige => order >= 0, TokenKind.Ilt => order < 0, TokenKind.Ile => order <= 0, _ => null
        };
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
