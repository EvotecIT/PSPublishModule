using System.Globalization;
using System.Management.Automation.Language;

namespace PowerForge;

internal sealed partial class PowerShellDynamicCompiler
{
    private static readonly HashSet<string> Unwritable = new(StringComparer.OrdinalIgnoreCase) { "true", "false", "null", "?", "$", "^", "Error", "OFS", "MyInvocation", "PSCmdlet", "PSCommandPath", "PSStyle", "OutputEncoding" };
    private static readonly HashSet<string> Unsupported = new(StringComparer.OrdinalIgnoreCase)
    {
        "$", "^", "ExecutionContext", "OFS", "StackTrace", "PSHOME", "ShellId",
        "PROFILE", "PSStyle", "EnabledExperimentalFeatures", "this", "PSDebugContext", "PSSenderInfo", "NestedPromptLevel", "OutputEncoding"
    };
    private static readonly HashSet<string> Automatic = new(StringComparer.OrdinalIgnoreCase) { "IsWindows", "IsLinux", "IsMacOS", "IsCoreCLR", "PSEdition", "PID", "PWD", "HOME", "PSCulture", "PSUICulture" };

    /// <summary>The PowerShell whose behavior a compiled script follows.</summary>
    private static string PowerShellVersion { get; } = typeof(System.Management.Automation.PSObject).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
        .OfType<System.Reflection.AssemblyInformationalVersionAttribute>().Select(static item => item.InformationalVersion.Split(' ', '+', '-')[0]).FirstOrDefault(static text => System.Version.TryParse(text, out var version) && version.Major is >= 7 and < 10) ?? "7.6.0";

    // Variables

    private string Cell(VariableExpressionAst variable, Frame frame)
    {
        var path = variable.VariablePath;
        if (path.IsDriveQualified) { Block(variable, PowerShellDynamicBlockerKind.Syntax, variable.Extent.Text); return Cell("_", frame); }
        var name = path.UserPath;
        if (path.IsScript || path.IsGlobal) return (path.IsScript ? "s.Top.Cell(" : "h.Root.Cell(") + Quote(name.Substring(name.IndexOf(':') + 1)) + ")";
        if (path.IsPrivate) Block(variable, PowerShellDynamicBlockerKind.Syntax, "$private:");
        if (path.IsLocal && name.IndexOf(':') > 0) name = name.Substring(name.IndexOf(':') + 1);
        if (name.StartsWith("using:", StringComparison.OrdinalIgnoreCase)) Block(variable, PowerShellDynamicBlockerKind.Syntax, "$using:");
        return Cell(name, frame);
    }

    private string Cell(string name, Frame frame)
    {
        if (name.Equals("PSItem", StringComparison.OrdinalIgnoreCase)) name = "_";
        if (frame.Direct) return "s.Cell(" + Quote(name) + ")";
        if (!frame.Cells.TryGetValue(name, out var cell)) frame.Cells[name] = cell = Name("c");
        return cell;
    }

    private string Read(string name, Frame frame) => Cell(name, frame) + ".Get()";

    private string Variable(VariableExpressionAst variable, Frame frame, bool raw)
    {
        var path = variable.VariablePath;
        if (path.IsDriveQualified)
            return path.DriveName.Equals("env", StringComparison.OrdinalIgnoreCase) ? $"System.Environment.GetEnvironmentVariable({Quote(path.UserPath.Substring(4))})"
                : Block(variable, PowerShellDynamicBlockerKind.Syntax, "$" + path.DriveName + ":");
        var name = path.UserPath;
        if (name.IndexOf(':') is > 0 and var colon && !name.StartsWith("using:", StringComparison.OrdinalIgnoreCase))
        {
            var (scope, plain) = (name.Substring(0, colon).ToLowerInvariant(), name.Substring(colon + 1));
            var place = plain.ToLowerInvariant() is "psscriptroot" or "pscommandpath" or "myinvocation";
            // Every scope has the first ones, and every function its own place. The rest is in the global scope, where the program's script runs.
            if (plain.ToLowerInvariant() is "true" or "false" or "null" or "host" or "psversiontable" || Automatic.Contains(plain) && !plain.Equals("PWD", StringComparison.OrdinalIgnoreCase) || scope == "local" && place) name = plain;
            else if (scope == "global" || _unit == _script && (scope == "script" || scope == "local" && IsOutside(variable)))
            {
                if (place && _file is not null) return Block(variable, PowerShellDynamicBlockerKind.Syntax, "$" + name);
                if (place) return plain.ToLowerInvariant() switch { "psscriptroot" => "s.Script.Folder", "pscommandpath" => "s.Script.File", _ => "s.Script.Root.Invocation" };
                if (plain.Equals("PWD", StringComparison.OrdinalIgnoreCase) || plain.Equals("Error", StringComparison.OrdinalIgnoreCase) || Unsupported.Contains(plain) && !IsSet(variable, plain)) name = plain;
            }
        }
        switch (name.ToLowerInvariant())
        {
            case "true": return "Ps.True";
            case "false": return "Ps.False";
            case "null": return "null";
            case "args" when frame.Piped: return NoArguments;
            case "?": _status = true; return "Ps.Box(s.Script.Ok)";
            case "psscriptroot" or "pscommandpath" when _unit != _script:
                return Block(variable, PowerShellDynamicBlockerKind.Syntax, "$" + name + " in a module", "The files next to a module are not part of the executable, so its code cannot look for them.");
            case "psscriptroot": return _file is { } here ? $"s.Script.Place({Quote(here.Folder)})" : "s.Script.Folder";
            case "pscommandpath": return _file is { } itself ? $"s.Script.Place({Quote(itself.Place)})" : "s.Script.File";
            // Elsewhere these are names like any other.
            case "foreach" when IsIn<ForEachStatementAst>(variable):
            case "switch" when IsIn<SwitchStatementAst>(variable):
                return Block(variable, PowerShellDynamicBlockerKind.Syntax, "$" + name);
            case "this" when _class is not null: return Read("this", frame);
            case "myinvocation":
                Ast? owner = variable.Parent;
                while (owner is not null and not ScriptBlockAst) owner = owner.Parent;
                // A script block has an invocation of its own, which the compiled form does not keep.
                return owner?.Parent is FunctionDefinitionAst || owner?.Parent is null && _unit == _script ? "s.Invocation" : Block(variable, PowerShellDynamicBlockerKind.Syntax, "$MyInvocation in a script block");
        }
        if (name.Equals("Error", StringComparison.OrdinalIgnoreCase)) return "s.Script.Errors";
        if (name.Equals("ExecutionContext", StringComparison.OrdinalIgnoreCase) && KnownPart.IsMatch(Chain(variable))) return "new PsEngine(s)";
        if (name.Equals("Host", StringComparison.OrdinalIgnoreCase)) return "PsHost.Current";
        if (name.Equals("PSVersionTable", StringComparison.OrdinalIgnoreCase)) return $"PsHost.Versions({Quote(PowerShellVersion)})";
        if (Automatic.Contains(name)) return $"Script.Variable({Quote(name)})";
        if (Unsupported.Contains(name) && !(name.ToLowerInvariant() is "profile" or "stacktrace" && IsSet(variable, name))) return Block(variable, PowerShellDynamicBlockerKind.Syntax, "$" + name);
        if (IsOwn(path)) return Cell(variable, frame) + (raw ? ".OwnRaw()" : ".Own()");
        return Cell(variable, frame) + (raw ? ".Raw()" : ".Get()");
    }

    /// <summary>The parts of $ExecutionContext that a compiled script has.</summary>
    private static readonly System.Text.RegularExpressions.Regex KnownPart = new(@"^\.SessionState(\.LanguageMode|\.Path\.(GetUnresolvedProviderPathFromPSPath/1|Combine/2|Current(FileSystem)?Location(\..*)?)|\.PSVariable\.(GetValue/[12]|Set/2|Remove/1))$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    /// <summary>The members that follow a variable, with the number of arguments of a call.</summary>
    private static string Chain(VariableExpressionAst variable)
    {
        var result = "";
        for (Ast node = variable; node.Parent is MemberExpressionAst { Member: StringConstantExpressionAst { Value: var member } } next && next.Expression == node; node = next)
            result += "." + member + (next is InvokeMemberExpressionAst call ? "/" + (call.Arguments?.Count ?? 0) : "");
        return result;
    }

    /// <summary>Whether code runs in the scope of the script itself.</summary>
    private static bool IsOutside(Ast node)
    {
        while (node.Parent is not null) { if (node.Parent is ScriptBlockExpressionAst or FunctionDefinitionAst or TypeDefinitionAst) return false; node = node.Parent; }
        return true;
    }

    /// <summary>Whether the file gives a variable a value of its own. $script:Profile is a common name for something else.</summary>
    private static bool IsSet(Ast node, string name)
    {
        while (node.Parent is not null) node = node.Parent;
        return node.Find(item => (item switch
        {
            AssignmentStatementAst { Left: ConvertExpressionAst typed } => typed.Child,
            AssignmentStatementAst assignment => assignment.Left,
            ForEachStatementAst loop => loop.Variable,
            ParameterAst parameter => parameter.Name,
            _ => null
        }) is VariableExpressionAst target && target.VariablePath.UserPath.Substring(target.VariablePath.UserPath.IndexOf(':') + 1).Equals(name, StringComparison.OrdinalIgnoreCase), true) is not null;
    }

    /// <summary>$local:x and $script:x name one scope and do not look further.</summary>
    private static bool IsOwn(System.Management.Automation.VariablePath path) => path.IsScript || path.IsLocal && path.UserPath.IndexOf(':') > 0;

    /// <summary>A block inside the loop sees the enumerator of the loop as well.</summary>
    private static bool IsIn<T>(Ast node) where T : Ast
    {
        for (var parent = node.Parent; parent is not null; parent = parent.Parent) if (parent is T) return true;
        return false;
    }

    // Values

    /// <summary>Returns the single expression a statement consists of, or null when it runs commands.</summary>
    private static ExpressionAst? Pure(StatementAst statement)
        => statement switch
        {
            PipelineAst { PipelineElements: { Count: 1 } elements, Background: false } when elements[0] is CommandExpressionAst { Redirections.Count: 0 } single => single.Expression,
            CommandExpressionAst { Redirections.Count: 0 } expression => expression.Expression,
            _ => null
        };

    /// <summary>The value of a statement. The raw form keeps "no output" apart from null.</summary>
    private string Value(StatementAst statement, Frame frame, bool raw = false)
    {
        if (Pure(statement) is { } expression) return Expression(expression, frame, raw);
        if (statement is AssignmentStatementAst assignment) return Assignment(assignment, frame);
        var captured = "Pipe.Capture(" + Capture(new[] { statement }, frame) + ")";
        return raw ? captured : "Ps.N(" + captured + ")";
    }

    /// <summary>Runs statements inside an expression and collects what they write.</summary>
    private string Capture(IReadOnlyList<StatementAst> statements, Frame frame, bool nested = false)
    {
        var output = Name("o");
        var (loops, value, labels) = (frame.Loops, frame.Value, frame.Labels);
        (frame.Loops, frame.Value, frame.Labels) = (0, true, new());
        try
        {
            // An error in a statement used as a value belongs to the statement that needs the value, except inside $( ) and @( ).
            var body = statements.Count == 1 && !nested ? Body(statements[0], frame, output) : Statements(statements, frame, output);
            return output + " => { " + body + " }";
        }
        finally { (frame.Loops, frame.Value, frame.Labels) = (loops, value, labels); }
    }

    private string Condition(PipelineBaseAst statement, Frame frame) => Pure(statement) is { } expression ? Truth(expression, frame) : $"{OnlyStatus("s.Script.Fine(")}Ps.Truth({Value(statement, frame)}){OnlyStatus(")")}";

    /// <summary>A C# condition. Comparisons skip the object that a PowerShell boolean would need.</summary>
    private string Truth(ExpressionAst expression, Frame frame)
    {
        switch (expression)
        {
            case ParenExpressionAst paren when Pure(paren.Pipeline) is { } inner: return Truth(inner, frame);
            case UnaryExpressionAst { TokenKind: TokenKind.Not or TokenKind.Exclaim } not: return "!(" + Truth(not.Child, frame) + ")";
            case BinaryExpressionAst binary:
                string Sides() => Expression(binary.Left, frame) + ", " + Expression(binary.Right, frame);
                switch (binary.Operator)
                {
                    case TokenKind.And: return $"({Truth(binary.Left, frame)} && {Truth(binary.Right, frame)})";
                    case TokenKind.Or: return $"({Truth(binary.Left, frame)} || {Truth(binary.Right, frame)})";
                    case TokenKind.Xor: return $"({Truth(binary.Left, frame)} != {Truth(binary.Right, frame)})";
                    case TokenKind.Ieq: return $"Ps.EqTrue({Sides()})";
                    case TokenKind.Ine: return $"Ps.NeTrue({Sides()})";
                    case TokenKind.Ilt: return $"Ps.LtTrue({Sides()})";
                    case TokenKind.Ile: return $"Ps.LeTrue({Sides()})";
                    case TokenKind.Igt: return $"Ps.GtTrue({Sides()})";
                    case TokenKind.Ige: return $"Ps.GeTrue({Sides()})";
                }
                break;
        }
        return $"Ps.Truth({Expression(expression, frame)})";
    }

    private string Expression(ExpressionAst expression, Frame frame, bool raw = false)
    {
        switch (expression)
        {
            case StringConstantExpressionAst text: return Quote(text.Value);
            case ConstantExpressionAst constant: return Literal(constant);
            case ExpandableStringExpressionAst text: return Expand(text, frame);
            case VariableExpressionAst variable: return Variable(variable, frame, raw);
            case ParenExpressionAst paren: return Value(paren.Pipeline, frame, raw);
            case SubExpressionAst sub: return Sub(sub.SubExpression, frame, raw);
            case ArrayExpressionAst array: return Array(array, frame);
            case ArrayLiteralAst array: return "new object?[] { " + string.Join(", ", array.Elements.Select(item => Expression(item, frame))) + " }";
            case HashtableAst table: return Table("Ps.Table", table, frame);
            case ConvertExpressionAst convert: return ConvertTo(convert, frame);
            case TypeExpressionAst type: return TypeOf(type.TypeName, type);
            case BinaryExpressionAst binary: return Binary(binary, frame);
            case UnaryExpressionAst unary: return Unary(unary, frame);
            case TernaryExpressionAst choice: return $"({Truth(choice.Condition, frame)} ? (object?){Expression(choice.IfTrue, frame)} : {Expression(choice.IfFalse, frame)})";
            case InvokeMemberExpressionAst call: return raw ? Invoke(call, frame) : "Ps.N(" + Invoke(call, frame) + ")";
            case MemberExpressionAst member:
                return member.Static
                    ? member.Expression is TypeExpressionAst owner ? $"Members.{(_strict ? "StrictStatic(s, " : "GetStatic(")}{TypeOf(owner.TypeName, owner)}, {MemberName(member.Member, frame)})" : $"Members.{(_strict ? "StrictStatic(s, " : "GetStatic(")}Members.TypeIn({Expression(member.Expression, frame)}), {MemberName(member.Member, frame)})"
                    : member.NullConditional ? NullConditional(member, frame, target => _strict ? $"Members.Strict(s, {target}, {MemberName(member.Member, frame)}, true)" : $"Members.Get({target}, {MemberName(member.Member, frame)})")
                    : _strict ? $"Members.Strict(s, {Expression(member.Expression, frame)}, {MemberName(member.Member, frame)})"
                    : $"Members.Get({Expression(member.Expression, frame)}, {MemberName(member.Member, frame)})";
            case IndexExpressionAst index:
                if (!index.NullConditional) return $"Members.{(_strict ? "StrictIndex(s, " : "Index(")}{Expression(index.Target, frame)}, {Expression(index.Index, frame)})";
                var held = Name("x");
                return $"({Expression(index.Target, frame)} is {{ }} {held} ? Members.{(_strict ? "StrictIndex(s, " : "Index(")}{held}, {Expression(index.Index, frame)}) : null)";
            case ScriptBlockExpressionAst block: return ScriptBlock(block.ScriptBlock);
            default: return Block(expression, PowerShellDynamicBlockerKind.Syntax, Describe(expression));
        }
    }

    private string Literal(ConstantExpressionAst constant)
    {
        var invariant = CultureInfo.InvariantCulture;
        return constant.Value switch
        {
            int number => Constant($"Ps.Box({(number == int.MinValue ? "int.MinValue" : number.ToString(invariant))})"),
            long number => Constant(number == long.MinValue ? "(object)long.MinValue" : "(object)" + number.ToString(invariant) + "L"),
            double number when !double.IsNaN(number) && !double.IsInfinity(number) => Constant("(object)" + number.ToString("R", invariant) + "D"),
            decimal number => Constant("(object)" + number.ToString(invariant) + "M"),
            System.Numerics.BigInteger number => Constant($"(object)System.Numerics.BigInteger.Parse({Quote(number.ToString(invariant))}, System.Globalization.CultureInfo.InvariantCulture)"),
            IFormattable number and (byte or short or sbyte or ushort or uint or ulong) => Constant($"(object)({PowerShellCSharpSymbolRenderer.TypeName(number.GetType())}){number.ToString(null, invariant)}"),
            _ => Block(constant, PowerShellDynamicBlockerKind.Syntax, "literal " + constant.Extent.Text)
        };
    }

    private string Expand(ExpandableStringExpressionAst text, Frame frame)
    {
        if (!PowerShellExpandableStringSyntax.TryRead(text, out var parts)) return Block(text, PowerShellDynamicBlockerKind.Syntax, "expandable string");
        return "string.Concat(new string?[] { " + string.Join(", ", parts.Select(part => part.ExpressionIndex is { } index ? $"Ps.Worded({Expression(text.NestedExpressions[index], frame)})" : Quote(part.Text!))) + " })";
    }

    private string Sub(StatementBlockAst block, Frame frame, bool raw)
    {
        if (block.Traps?.Count > 0) Block(block, PowerShellDynamicBlockerKind.Syntax, "trap");
        if (block.Statements.Count == 0) return raw ? "PsNothing.Value" : "null";
        if (block.Statements.Count == 1 && Pure(block.Statements[0]) is { } single && Certain(single)) return raw ? Direct(single, frame) : $"Ps.N({Direct(single, frame)})";
        var captured = "Pipe.Capture(" + Capture(block.Statements, frame, nested: true) + ")";
        return raw ? captured : "Ps.N(" + captured + ")";
    }

    /// <summary>
    /// True when an expression cannot fail. An error inside $( ) ends only the statement in there, and the code around it goes
    /// on, so anything else is compiled as a statement of its own. A single expression in @( ) is part of the code around it.
    /// </summary>
    private bool Certain(ExpressionAst expression) => expression switch
    {
        ConstantExpressionAst or ScriptBlockExpressionAst => true,
        VariableExpressionAst => !_strict,
        ExpandableStringExpressionAst text => text.NestedExpressions.All(item => item is SubExpressionAst || Certain(item)),
        ParenExpressionAst paren => Pure(paren.Pipeline) is { } inner && Certain(inner),
        SubExpressionAst or ArrayExpressionAst => true,
        ArrayLiteralAst list => list.Elements.All(Certain),
        InvokeMemberExpressionAst => false,
        MemberExpressionAst { Static: false, Member: StringConstantExpressionAst } member => !_strict && Certain(member.Expression),
        BinaryExpressionAst { Operator: TokenKind.Ieq or TokenKind.Ine or TokenKind.Ceq or TokenKind.Cne or TokenKind.And or TokenKind.Or } pair => Certain(pair.Left) && Certain(pair.Right),
        UnaryExpressionAst { TokenKind: TokenKind.Not or TokenKind.Exclaim } unary => Certain(unary.Child),
        _ => false
    };

    private string Direct(ExpressionAst expression, Frame frame)
    {
        var output = Name("o");
        return $"Pipe.Capture({output} => {output}.WriteAll({Expression(expression, frame, true)}))";
    }

    private string Array(ArrayExpressionAst array, Frame frame)
    {
        var statements = array.SubExpression.Statements;
        if (array.SubExpression.Traps?.Count > 0) Block(array, PowerShellDynamicBlockerKind.Syntax, "trap");
        if (statements.Count == 0) return "new object?[0]";
        if (statements.Count == 1 && Pure(statements[0]) is ArrayLiteralAst items) return Expression(items, frame);
        if (statements.Count == 1 && Pure(statements[0]) is { } single)
        {
            var output = Name("o");
            return $"Pipe.CaptureArray({output} => {output}.WriteAll({Expression(single, frame, true)}))";
        }
        return "Pipe.CaptureArray(" + Capture(statements, frame, nested: true) + ")";
    }

    private string Table(string factory, HashtableAst table, Frame frame)
        => factory + "(new object?[] { " + string.Join(", ", table.KeyValuePairs.Select(pair => Expression(pair.Item1, frame) + ", " + Value(pair.Item2, frame))) + " })";

    private string ConvertTo(ConvertExpressionAst convert, Frame frame)
    {
        var name = convert.Type.TypeName.FullName;
        if (convert.Child is HashtableAst table)
        {
            if (name.Equals("ordered", StringComparison.OrdinalIgnoreCase)) return Table("Ps.Ordered", table, frame);
            if (name.Equals("pscustomobject", StringComparison.OrdinalIgnoreCase)) return Table("Ps.Object", table, frame);
        }
        if (name.Equals("ref", StringComparison.OrdinalIgnoreCase) && convert.Child is VariableExpressionAst variable) return $"new PsReference({Cell(variable, frame)})";
        // Anything else is a value of its own, which the variable or property it came from doesn't follow.
        if (name.Equals("ref", StringComparison.OrdinalIgnoreCase)) return $"PsReference.To(s, {Expression(convert.Child, frame)})";
        // The usual question before Add-Type. The answer is known here, because the code of Add-Type is part of the program.
        if (name.EndsWith("PSTypeName", StringComparison.OrdinalIgnoreCase) && convert.Child is StringConstantExpressionAst asked) return $"Ps.Object(\"Name\", {Quote(asked.Value)}, \"Type\", {Known(asked.Value)})";
        return $"Ps.Convert({Expression(convert.Child, frame)}, {TypeOf(convert.Type.TypeName, convert)})";
    }

    private string MemberName(CommandElementAst member, Frame frame)
        => member is StringConstantExpressionAst name ? Quote(name.Value) : member is ExpressionAst computed ? $"Ps.Str({Expression(computed, frame)})" : Block(member, PowerShellDynamicBlockerKind.Syntax, "member name");

    /// <summary>Nothing after ?. runs when the value before it is null.</summary>
    private string NullConditional(MemberExpressionAst member, Frame frame, Func<string, string> use)
    {
        var held = Name("x");
        return $"({Expression(member.Expression, frame)} is {{ }} {held} ? {use(held)} : null)";
    }

    private string Invoke(InvokeMemberExpressionAst call, Frame frame)
    {
        if (BaseMethod(call, frame) is { } above) return above;
        var arguments = string.Concat((call.Arguments ?? Enumerable.Empty<ExpressionAst>()).Select(item => ", " + Expression(item, frame)));
        // One array argument must not become the whole argument list.
        arguments = ", new object?[] { " + (arguments.Length > 0 ? arguments.Substring(2) : "") + " }";
        var name = MemberName(call.Member, frame);
        if (call.GenericTypeArguments?.Count > 0) return Block(call, PowerShellDynamicBlockerKind.Syntax, "generic method call");
        if (call.Static)
            return call.Expression is TypeExpressionAst type ? $"Members.CallStatic({TypeOf(type.TypeName, type)}, {name}{arguments})" : $"Members.CallStatic(Members.TypeIn({Expression(call.Expression, frame)}), {name}{arguments})";
        // The name in a variable can be one of the two as well.
        if (call.Arguments?.Count > 0 && (call.Member is not StringConstantExpressionAst { Value: var member } || member.Equals("ForEach", StringComparison.OrdinalIgnoreCase) || member.Equals("Where", StringComparison.OrdinalIgnoreCase)))
            return call.NullConditional ? NullConditional(call, frame, target => $"Members.Each(s, {target}, {name}{arguments})") : $"Members.Each(s, {Expression(call.Expression, frame)}, {name}{arguments})";
        return call.NullConditional ? NullConditional(call, frame, target => $"Members.Call({target}, {name}{arguments})") : $"Members.Call({Expression(call.Expression, frame)}, {name}{arguments})";
    }

    private string Unary(UnaryExpressionAst unary, Frame frame)
    {
        string Child() => Expression(unary.Child, frame);
        switch (unary.TokenKind)
        {
            case TokenKind.Not or TokenKind.Exclaim: return $"Ps.Box(!({Truth(unary.Child, frame)}))";
            case TokenKind.Minus: return $"Ps.Negate({Child()})";
            case TokenKind.Plus: return $"Ps.Plus({Child()})";
            case TokenKind.Bnot: return $"Ps.BitNot({Child()})";
            case TokenKind.Join: return $"Ps.Join({Child()}, \"\")";
            case TokenKind.Isplit or TokenKind.Csplit: return $"Ps.SplitWords({Child()})";
            case TokenKind.Comma: return $"new object?[] {{ {Child()} }}";
            case TokenKind.PlusPlus or TokenKind.MinusMinus:
                return Store(unary.Child, unary.TokenKind == TokenKind.PlusPlus ? TokenKind.PlusEquals : TokenKind.MinusEquals, Constant("Ps.Box(1)"), frame, step: true);
            case TokenKind.PostfixPlusPlus or TokenKind.PostfixMinusMinus when unary.Child is VariableExpressionAst variable:
                return $"Assign.After({Cell(variable, frame)}, {(unary.TokenKind == TokenKind.PostfixPlusPlus ? "1" : "-1")})";
            default: return Block(unary, PowerShellDynamicBlockerKind.Syntax, "operator " + unary.TokenKind);
        }
    }

    private string Binary(BinaryExpressionAst binary, Frame frame)
    {
        if (binary.Operator is TokenKind.And or TokenKind.Or or TokenKind.Xor) return "Ps.Box(" + Truth(binary, frame) + ")";
        if (binary is { Operator: TokenKind.As, Left: StringConstantExpressionAst asked, Right: TypeExpressionAst { TypeName.FullName: var target } } && target.ToLowerInvariant() is "type" or "system.type") return Known(asked.Value);
        return Operate(binary, binary.Operator, Expression(binary.Left, frame), Expression(binary.Right, frame), frame);
    }

    private string Operate(Ast node, TokenKind operation, string left, string right, Frame frame) => operation switch
    {
        TokenKind.Plus => $"Ps.Add({left}, {right})",
        TokenKind.Minus => $"Ps.Subtract({left}, {right})",
        TokenKind.Multiply => $"Ps.Multiply({left}, {right})",
        TokenKind.Divide => $"Ps.Divide({left}, {right})",
        TokenKind.Rem => $"Ps.Remainder({left}, {right})",
        TokenKind.DotDot => $"Ps.Range({left}, {right})",
        TokenKind.Format => $"Ps.Format({left}, {right})",
        TokenKind.QuestionQuestion => $"(Ps.N({left}) ?? {right})",
        TokenKind.Ieq => $"Ps.Eq({left}, {right})", TokenKind.Ceq => $"Ps.Eq({left}, {right}, true)",
        TokenKind.Ine => $"Ps.Ne({left}, {right})", TokenKind.Cne => $"Ps.Ne({left}, {right}, true)",
        TokenKind.Ilt => $"Ps.Lt({left}, {right})", TokenKind.Clt => $"Ps.Lt({left}, {right}, true)",
        TokenKind.Ile => $"Ps.Le({left}, {right})", TokenKind.Cle => $"Ps.Le({left}, {right}, true)",
        TokenKind.Igt => $"Ps.Gt({left}, {right})", TokenKind.Cgt => $"Ps.Gt({left}, {right}, true)",
        TokenKind.Ige => $"Ps.Ge({left}, {right})", TokenKind.Cge => $"Ps.Ge({left}, {right}, true)",
        TokenKind.Ilike => $"Ps.Like({left}, {right}, false, false)", TokenKind.Clike => $"Ps.Like({left}, {right}, true, false)",
        TokenKind.Inotlike => $"Ps.Like({left}, {right}, false, true)", TokenKind.Cnotlike => $"Ps.Like({left}, {right}, true, true)",
        TokenKind.Imatch => $"Ps.Match({left}, {right}, false, false, {Cell("Matches", frame)})", TokenKind.Cmatch => $"Ps.Match({left}, {right}, true, false, {Cell("Matches", frame)})",
        TokenKind.Inotmatch => $"Ps.Match({left}, {right}, false, true, {Cell("Matches", frame)})", TokenKind.Cnotmatch => $"Ps.Match({left}, {right}, true, true, {Cell("Matches", frame)})",
        TokenKind.Ireplace => $"Ps.Replace({left}, {right}, false)", TokenKind.Creplace => $"Ps.Replace({left}, {right}, true)",
        TokenKind.Isplit => $"Ps.Split({left}, {right}, false)", TokenKind.Csplit => $"Ps.Split({left}, {right}, true)",
        TokenKind.Join => $"Ps.Join({left}, {right})",
        TokenKind.Icontains => $"Ps.Box(Ps.Contains({left}, {right}))", TokenKind.Ccontains => $"Ps.Box(Ps.Contains({left}, {right}, true))",
        TokenKind.Inotcontains => $"Ps.Box(!Ps.Contains({left}, {right}))", TokenKind.Cnotcontains => $"Ps.Box(!Ps.Contains({left}, {right}, true))",
        TokenKind.Iin => $"Ps.Box(Ps.In({left}, {right}))", TokenKind.Cin => $"Ps.Box(Ps.In({left}, {right}, true))",
        TokenKind.Inotin => $"Ps.Box(!Ps.In({left}, {right}))", TokenKind.Cnotin => $"Ps.Box(!Ps.In({left}, {right}, true))",
        TokenKind.Is => $"Ps.Box(Ps.Is({left}, {right}))", TokenKind.IsNot => $"Ps.Box(!Ps.Is({left}, {right}))",
        TokenKind.As => $"Ps.As({left}, {right})",
        TokenKind.Band => $"Ps.Bits('&', {left}, {right})", TokenKind.Bor => $"Ps.Bits('|', {left}, {right})", TokenKind.Bxor => $"Ps.Bits('^', {left}, {right})",
        TokenKind.Shl => $"Ps.Bits('<', {left}, {right})", TokenKind.Shr => $"Ps.Bits('>', {left}, {right})",
        _ => Block(node, PowerShellDynamicBlockerKind.Syntax, "operator " + operation)
    };
}
