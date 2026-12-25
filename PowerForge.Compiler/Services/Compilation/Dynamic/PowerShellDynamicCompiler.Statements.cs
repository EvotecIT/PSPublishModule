using System.Management.Automation.Language;
using System.Text;

namespace PowerForge;

internal sealed partial class PowerShellDynamicCompiler
{
    private string Statements(IEnumerable<StatementAst> statements, Frame frame, string output)
    {
        var result = new StringBuilder();
        foreach (var statement in statements) result.Append(Statement(statement, frame, output)).Append('\n');
        return result.ToString();
    }

    /// <summary>Wraps a statement so that an error in it is reported and the next statement still runs.</summary>
    private string Statement(StatementAst statement, Frame frame, string output)
    {
        if (statement is TypeDefinitionAst) return "";
        var body = _loads.TryGetValue(statement, out var load) ? Load(load.Files, load.Item, output) : Body(statement, frame, output);
        if (statement is BreakStatementAst or ContinueStatementAst or FunctionDefinitionAst) return body;
        var depth = Name("d");
        var error = Name("e");
        return $"int {depth} = h.TryDepth; try {{ {body} }} catch (System.Exception {error}) when (h.Resume({error}, s, {depth})) {{ h.TryDepth = {depth}; h.Report({error}, s); }}";
    }

    private string Body(StatementAst statement, Frame frame, string output)
    {
        switch (statement)
        {
            case PipelineAst pipeline: return Pipeline(pipeline, frame, output);
            // The right side of an assignment, when it has a redirection.
            case CommandExpressionAst single: return Pipeline(new CommandBaseAst[] { single }, frame, output);
            case AssignmentStatementAst assignment: return Assignment(assignment, frame) + ";";
            case FunctionDefinitionAst function: return Function(function);
            case IfStatementAst choice: return If(choice, frame, output);
            case ForEachStatementAst loop: return ForEach(loop, frame, output);
            case ForStatementAst loop: return For(loop, frame, output);
            case WhileStatementAst loop when loop.Label is null:
                return $"while ({Condition(loop.Condition, frame)}) {{ {Loop(loop.Body, frame, output)} }}";
            case DoWhileStatementAst loop when loop.Label is null:
                return $"do {{ {Loop(loop.Body, frame, output)} }} while ({Condition(loop.Condition, frame)});";
            case DoUntilStatementAst loop when loop.Label is null:
                return $"do {{ {Loop(loop.Body, frame, output)} }} while (!({Condition(loop.Condition, frame)}));";
            case SwitchStatementAst choice: return Switch(choice, frame, output);
            case TryStatementAst attempted: return Try(attempted, frame, output);
            case ThrowStatementAst thrown:
                return "throw h.Throw(" + (thrown.IsRethrow ? Read("_", frame) : thrown.Pipeline is null ? "null" : Value(thrown.Pipeline, frame)) + ");";
            case ReturnStatementAst when frame.Value: return Block(statement, PowerShellDynamicBlockerKind.Syntax, "return inside a value", "'return' inside a statement used as a value is not supported.") + ";";
            case ReturnStatementAst given when frame.Member:
                return given.Pipeline is null ? "return null;" : $"return {Value(given.Pipeline, frame)};";
            case ReturnStatementAst result:
                return result.Pipeline is null ? "return;" : "{ " + (result.Pipeline is PipelineAst returned ? Pipeline(returned, frame, output) : $"{output}.WriteAll({Value(result.Pipeline, frame)});") + " return; }";
            case ExitStatementAst exit:
                return "throw new PsExit(" + (exit.Pipeline is null ? "0" : $"(int)Ps.Convert({Value(exit.Pipeline, frame)}, typeof(int))") + ");";
            case BreakStatementAst { Label: null } when frame.Loops > 0: return "break;";
            case ContinueStatementAst { Label: null } when frame.Loops > 0: return "continue;";
            case BreakStatementAst or ContinueStatementAst: return Block(statement, PowerShellDynamicBlockerKind.Syntax, "break or continue outside a loop") + ";";
            case BlockStatementAst or DataStatementAst or LoopStatementAst:
            default:
                Block(statement, PowerShellDynamicBlockerKind.Syntax, Describe(statement));
                return ";";
        }
    }

    private static string Describe(Ast node) => node switch
    {
        LabeledStatementAst { Label: not null } => "loop label",
        _ => node.GetType().Name.Replace("StatementAst", "").Replace("ExpressionAst", "").Replace("Ast", "")
    };

    private string Loop(StatementBlockAst body, Frame frame, string output)
    {
        foreach (var trap in body.Traps ?? Enumerable.Empty<TrapStatementAst>()) Block(trap, PowerShellDynamicBlockerKind.Syntax, "trap");
        frame.Loops++;
        try { return Statements(body.Statements, frame, output); }
        finally { frame.Loops--; }
    }

    private string Nested(StatementBlockAst body, Frame frame, string output)
    {
        foreach (var trap in body.Traps ?? Enumerable.Empty<TrapStatementAst>()) Block(trap, PowerShellDynamicBlockerKind.Syntax, "trap");
        return Statements(body.Statements, frame, output);
    }

    private string If(IfStatementAst choice, Frame frame, string output)
    {
        var result = new StringBuilder();
        foreach (var clause in choice.Clauses)
            result.Append(result.Length == 0 ? "if (" : " else if (").Append(Condition(clause.Item1, frame)).Append(") { ").Append(Nested(clause.Item2, frame, output)).Append(" }");
        if (choice.ElseClause is { } otherwise) result.Append(" else { ").Append(Nested(otherwise, frame, output)).Append(" }");
        return result.ToString();
    }

    private string ForEach(ForEachStatementAst loop, Frame frame, string output)
    {
        if (loop.Label is not null) Block(loop, PowerShellDynamicBlockerKind.Syntax, "loop label");
        if (loop.Flags != ForEachFlags.None || loop.ThrottleLimit is not null) Block(loop, PowerShellDynamicBlockerKind.Syntax, "foreach -parallel");
        var item = Name("i");
        var variable = Cell(loop.Variable, frame);
        var source = Pure(loop.Condition) is BinaryExpressionAst { Operator: TokenKind.DotDot } range && Whole(range.Left) && Whole(range.Right)
            ? Steps(range) : null;
        return $"foreach (var {item} in {source ?? $"Ps.Loop({Value(loop.Condition, frame, raw: true)})"}) {{ {variable}.Set({(source is null ? item : $"Ps.Box({item})")}); {Loop(loop.Body, frame, output)} }}";
    }

    private static string Steps(BinaryExpressionAst range) => string.Format(System.Globalization.CultureInfo.InvariantCulture, "Ps.Steps({0}, {1})", ((ConstantExpressionAst)range.Left).Value, ((ConstantExpressionAst)range.Right).Value);

    private static bool Whole(ExpressionAst expression) => expression is ConstantExpressionAst { Value: int } and not StringConstantExpressionAst;

    private string For(ForStatementAst loop, Frame frame, string output)
    {
        if (loop.Label is not null) Block(loop, PowerShellDynamicBlockerKind.Syntax, "loop label");
        // The step runs as a local function so that continue reaches it.
        var step = Name("n");
        var start = loop.Initializer is null ? "" : Statement(loop.Initializer, frame, "Discard.Output");
        var advance = loop.Iterator is null ? "" : Statement(loop.Iterator, frame, "Discard.Output");
        return $"{start} void {step}() {{ {advance} }} for (; {(loop.Condition is null ? "true" : Condition(loop.Condition, frame))}; {step}()) {{ {Loop(loop.Body, frame, output)} }}";
    }

    private string Switch(SwitchStatementAst choice, Frame frame, string output)
    {
        if (choice.Label is not null) Block(choice, PowerShellDynamicBlockerKind.Syntax, "loop label");
        if ((choice.Flags & (SwitchFlags.File | SwitchFlags.Parallel)) != 0) Block(choice, PowerShellDynamicBlockerKind.Syntax, "switch -File");
        var sensitive = (choice.Flags & SwitchFlags.CaseSensitive) != 0 ? "true" : "false";
        var (item, matched, save, was) = (Name("i"), Name("m"), Name("v"), Name("v"));
        var current = Cell("_", frame);
        var body = new StringBuilder();
        foreach (var clause in choice.Clauses)
        {
            string test;
            if (clause.Item1 is ScriptBlockExpressionAst block) test = Test(block.ScriptBlock, frame);
            else
            {
                var wanted = Expression(clause.Item1, frame);
                test = (choice.Flags & SwitchFlags.Regex) != 0 ? $"Ps.Truth(Ps.Match({item}, {wanted}, {sensitive}, false, {Cell("Matches", frame)}))"
                    : (choice.Flags & SwitchFlags.Wildcard) != 0 ? $"Ps.Truth(Ps.Like({item}, {wanted}, {sensitive}, false))" : $"Ps.Same({item}, {wanted}, {sensitive})";
            }
            body.Append($"if ({test}) {{ {matched} = true; {Loop(clause.Item2, frame, output)} }}\n");
        }
        if (choice.Default is { } otherwise) body.Append($"if (!{matched}) {{ {Loop(otherwise, frame, output)} }}\n");
        // break leaves the switch and continue moves to the next value, as in PowerShell.
        return $"var {save} = {current}.Peek(); var {was} = {current}.Assigned; try {{ foreach (var {item} in Ps.Cases({Value(choice.Condition, frame, raw: true)})) {{ {current}.Set({item}); bool {matched} = false; {body} }} }} finally {{ {current}.Restore({save}, {was}); }}";
    }

    private string Try(TryStatementAst attempted, Frame frame, string output)
    {
        var depth = Name("t");
        var result = new StringBuilder($"int {depth} = h.TryDepth; try {{ h.TryDepth = {depth} + 1; {Nested(attempted.Body, frame, output)} }}");
        var current = Cell("_", frame);
        foreach (var clause in attempted.CatchClauses)
        {
            var (error, save, was) = (Name("e"), Name("v"), Name("v"));
            var types = string.Join(", ", clause.CatchTypes.Select(type => TypeOf(type.TypeName, type)));
            var (test, found) = clause.IsCatchAll ? ($"Script.CanCatch({error})", error) : ($"Script.Match({error}, {types}) is not null", $"Script.Match({error}, {types})!");
            result.Append($" catch (System.Exception {error}) when ({test}) {{ h.TryDepth = {depth} + 1; var {save} = {current}.Peek(); var {was} = {current}.Assigned; {current}.Set(Script.Record({found})); ")
                .Append($"try {{ {Nested(clause.Body, frame, output)} }} finally {{ {current}.Restore({save}, {was}); }} }}");
        }
        result.Append($" finally {{ h.TryDepth = {depth}; ");
        if (attempted.Finally is { } last)
        {
            // Leaving the method from finally is not valid C#, and PowerShell rejects break and continue there too.
            var loops = frame.Loops; frame.Loops = 0;
            if (last.FindAll(static node => node is ReturnStatementAst, false).FirstOrDefault() is { } leaving) Block(leaving, PowerShellDynamicBlockerKind.Syntax, "return inside finally");
            else result.Append(Nested(last, frame, output));
            frame.Loops = loops;
        }
        return result.Append(" }").ToString();
    }

    // Assignments

    private string Assignment(AssignmentStatementAst assignment, Frame frame)
    {
        var value = Value(assignment.Right, frame, raw: assignment.Operator == TokenKind.Equals);
        return Store(assignment.Left, assignment.Operator, value, frame);
    }

    private string Store(ExpressionAst target, TokenKind operation, string value, Frame frame, bool step = false)
    {
        string Combine(string current) => operation switch
        {
            TokenKind.PlusEquals => $"Ps.Add({current}, {value})",
            TokenKind.MinusEquals => $"Ps.Subtract({current}, {value})",
            TokenKind.MultiplyEquals => $"Ps.Multiply({current}, {value})",
            TokenKind.DivideEquals => $"Ps.Divide({current}, {value})",
            TokenKind.RemainderEquals => $"Ps.Remainder({current}, {value})",
            _ => $"({current} ?? {value})"
        };
        var plain = operation == TokenKind.Equals;
        switch (target)
        {
            case ConvertExpressionAst { Child: VariableExpressionAst variable } typed when plain:
                return $"{Cell(variable, frame)}.Constrain({TypeOf(typed.Type.TypeName, typed)}, {value})";
            case ConvertExpressionAst { Child: MemberExpressionAst or IndexExpressionAst } typed when plain:
                return Store(typed.Child, operation, $"Ps.Convert({value}, {TypeOf(typed.Type.TypeName, typed)})", frame);
            case VariableExpressionAst { VariablePath: { IsDriveQualified: true } path }:
                if (!path.DriveName.Equals("env", StringComparison.OrdinalIgnoreCase)) return Block(target, PowerShellDynamicBlockerKind.Syntax, "$" + path.DriveName + ":");
                return $"Assign.Environment({Quote(path.UserPath.Substring(4))}, {(plain ? value : Combine(Expression(target, frame)))})";
            case VariableExpressionAst { VariablePath.UserPath: var ignored } when plain && ignored.Equals("null", StringComparison.OrdinalIgnoreCase): return "_ = (object?)" + value;
            case VariableExpressionAst variable:
                if (Unwritable.Contains(variable.VariablePath.UserPath)) return Block(target, PowerShellDynamicBlockerKind.Syntax, "$" + variable.VariablePath.UserPath);
                var cell = Cell(variable, frame);
                return $"{cell}.Set({(plain ? value : Combine(cell + (IsOwn(variable.VariablePath) ? ".Own()" : step ? ".Get()" : ".Peek()")))})";
            case MemberExpressionAst { Static: true, Expression: TypeExpressionAst type } member and not InvokeMemberExpressionAst:
                var shared = Name("x");
                return $"Assign.Static({TypeOf(type.TypeName, type)}, {MemberName(member.Member, frame)}, {(plain ? $"(object?){value}" : $"{shared} => {Combine(shared)}")})";
            case MemberExpressionAst { Static: false } member and not InvokeMemberExpressionAst:
                var old = Name("x");
                return plain ? $"Assign.SetMember({Expression(member.Expression, frame)}, {MemberName(member.Member, frame)}, {value})"
                    : $"Assign.Member({Expression(member.Expression, frame)}, {MemberName(member.Member, frame)}, {old} => {Combine(old)}{(_strict ? ", s" : "")})";
            case IndexExpressionAst index:
                var before = Name("x");
                return plain ? $"Assign.SetIndex({value}, {Expression(index.Target, frame)}, {Expression(index.Index, frame)})"
                    : $"Assign.Index({Expression(index.Target, frame)}, {Expression(index.Index, frame)}, {before} => {Combine(before)})";
            case ArrayLiteralAst many when plain:
                return $"Assign.Many({value}, {string.Join(", ", many.Elements.Select(item => { var part = Name("x"); return part + " => " + Store(item, operation, part, frame); }))})";
            case ParenExpressionAst or AttributedExpressionAst:
            default:
                return Block(target, PowerShellDynamicBlockerKind.Syntax, "assignment to " + Describe(target));
        }
    }
}
