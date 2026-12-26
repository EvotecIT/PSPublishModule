using System.Management.Automation.Language;
using System.Text;

namespace PowerForge;

internal sealed partial class PowerShellDynamicCompiler
{
    private string Statements(IEnumerable<StatementAst> statements, Frame frame, string output, IReadOnlyList<TrapStatementAst>? traps = null)
    {
        var result = new StringBuilder();
        var handlers = traps is { Count: > 0 } ? Traps(traps) : null;
        foreach (var statement in statements) result.Append(Statement(statement, frame, output, handlers)).Append('\n');
        return result.ToString();
    }

    /// <summary>The traps of a block, each compiled to a method of its own. One for a type wins over one for every error.</summary>
    private string Traps(IReadOnlyList<TrapStatementAst> traps)
        => "new Trap[] { " + string.Join(", ", traps.OrderBy(static item => item.TrapType is null).Select(item =>
            $"new({(item.TrapType is null ? "null" : TypeOf(item.TrapType.TypeName, item))}, {Method(frame => { frame.Trap = true; return Nested(item.Body, frame, "o"); })})")) + " }";

    /// <summary>Wraps a statement so that an error in it is reported and the next statement still runs.</summary>
    private string Statement(StatementAst statement, Frame frame, string output, string? traps = null)
    {
        if (statement is TypeDefinitionAst) return "";
        var body = _loads.TryGetValue(statement, out var load) ? Load(load.Files, load.Item, output) : Body(statement, frame, output);
        if (statement is BreakStatementAst or ContinueStatementAst or FunctionDefinitionAst) return body;
        var depth = Name("d");
        var error = Name("e");
        if (Succeeds(statement)) body += OnlyStatus("s.Script.Ok = true;");
        // Inside a block with traps an error leaves the whole statement, also one of a function it calls.
        if (traps is not null)
            return $"int {depth} = h.TryDepth; try {{ h.TryDepth = {depth} + 1; {body} }} catch (System.Exception {error}) when (Script.CanCatch({error})) {{ h.TryDepth = {depth}; if (!h.Trapped({error}, s, {output}, {traps})) throw; }} finally {{ h.TryDepth = {depth}; }}";
        return $"int {depth} = h.TryDepth; try {{ {body} }} catch (System.Exception {error}) when (h.Resume({error}, s, {depth})) {{ h.TryDepth = {depth}; h.Report({error}, s); }}";
    }

    /// <summary>True for a statement without a command of its own, after which $? is true. A command says itself how it went.</summary>
    private static bool Succeeds(StatementAst statement) => statement switch
    {
        AssignmentStatementAst assignment => Succeeds(assignment.Right),
        _ => Pure(statement) is { } expression && Succeeds(expression)
    };

    private static bool Succeeds(ExpressionAst expression) => expression switch
    {
        ParenExpressionAst paren => paren.Pipeline is StatementAst inner && Succeeds(inner),
        SubExpressionAst { SubExpression.Statements: { Count: > 0 } inside } => Succeeds(inside[inside.Count - 1]),
        ArrayExpressionAst { SubExpression.Statements: { Count: > 0 } inside } => Succeeds(inside[inside.Count - 1]),
        _ => true
    };

    /// <summary>The program asks how the last statement went, with $? or with a chain such as a || b.</summary>
    private bool _status;
    private const string StatusStart = "\u0004", StatusEnd = "\u0005";
    private static string OnlyStatus(string code) => StatusStart + code + StatusEnd;

    /// <summary>Keeps the code that follows how statements went only in a program that asks.</summary>
    private string Status(string source) => new System.Text.RegularExpressions.Regex(StatusStart + "([^" + StatusEnd + "]*)" + StatusEnd).Replace(source, _status ? "$1" : "");

    /// <summary>a &amp;&amp; b and a || b run the right side depending on how the left side went.</summary>
    private string Chain(PipelineChainAst chain, Frame frame, string output)
    {
        if (chain.Background) Block(chain, PowerShellDynamicBlockerKind.Syntax, "background job");
        _status = true;
        return $"{Statement(chain.LhsPipelineChain, frame, output)} if ({(chain.Operator == TokenKind.OrOr ? "!" : "")}s.Script.Ok) {{ {Statement(chain.RhsPipeline, frame, output)} }}";
    }

    private string Body(StatementAst statement, Frame frame, string output)
    {
        switch (statement)
        {
            case PipelineAst pipeline: return Pipeline(pipeline, frame, output);
            case PipelineChainAst chain: return Chain(chain, frame, output);
            // The right side of an assignment, when it has a redirection.
            case CommandExpressionAst single: return Pipeline(new CommandBaseAst[] { single }, frame, output);
            case AssignmentStatementAst assignment: return Assignment(assignment, frame) + ";";
            case FunctionDefinitionAst function: return Function(function);
            case IfStatementAst choice: return If(choice, frame, output);
            case ForEachStatementAst loop: return ForEach(loop, frame, output);
            case ForStatementAst loop: return For(loop, frame, output);
            case WhileStatementAst loop:
                return $"while ({Condition(loop.Condition, frame)}) {{ {Loop(loop.Body, frame, output, loop.Label, out var left)} }} {left}";
            case DoWhileStatementAst loop:
                return $"do {{ {Loop(loop.Body, frame, output, loop.Label, out var done)} }} while ({Condition(loop.Condition, frame)}); {done}";
            case DoUntilStatementAst loop:
                return $"do {{ {Loop(loop.Body, frame, output, loop.Label, out var reached)} }} while (!({Condition(loop.Condition, frame)})); {reached}";
            case SwitchStatementAst choice: return Switch(choice, frame, output);
            case TryStatementAst attempted: return Try(attempted, frame, output);
            case ThrowStatementAst thrown:
                return "throw h.Throws(" + (thrown.IsRethrow ? "h.Handled" : thrown.Pipeline is null ? "null" : Value(thrown.Pipeline, frame)) + ");";
            case ReturnStatementAst when frame.Trap: return Block(statement, PowerShellDynamicBlockerKind.Syntax, "return inside trap") + ";";
            case ReturnStatementAst when frame.Direct: return Block(statement, PowerShellDynamicBlockerKind.Syntax, "return inside a default value") + ";";
            case ReturnStatementAst inside when frame.Value:
                frame.Place ??= Name("r");
                if (frame.Member) return $"throw new PsReturn({frame.Place}, {(inside.Pipeline is null ? "null" : Value(inside.Pipeline, frame))});";
                return "{ " + (inside.Pipeline is null ? "" : inside.Pipeline is PipelineAst final ? Pipeline(final, frame, output) : $"{output}.WriteAll({Value(inside.Pipeline, frame)});") + $" throw new PsReturn({frame.Place}); }}";
            case ReturnStatementAst given when frame.Member:
                return given.Pipeline is null ? "return null;" : $"return {Value(given.Pipeline, frame)};";
            case ReturnStatementAst result:
                return result.Pipeline is null ? "return;" : "{ " + (result.Pipeline is PipelineAst returned ? Pipeline(returned, frame, output) : $"{output}.WriteAll({Value(result.Pipeline, frame)});") + " return; }";
            case ExitStatementAst exit:
                return "throw new PsExit(" + (exit.Pipeline is null ? "0" : $"(int)Ps.Convert({Value(exit.Pipeline, frame)}, typeof(int))") + ");";
            case BreakStatementAst { Label: null } when frame.Loops > 0: return "break;";
            case ContinueStatementAst { Label: null } when frame.Loops > 0: return "continue;";
            case BreakStatementAst leave: return Jump(leave, leave.Label, frame, repeats: false);
            case ContinueStatementAst repeat: return Jump(repeat, repeat.Label, frame, repeats: true);
            case DataStatementAst data when data.CommandsAllowed.Any(static item => item is not StringConstantExpressionAst):
                return Block(statement, PowerShellDynamicBlockerKind.Syntax, "data section with a computed list of commands") + ";";
            case DataStatementAst data:
                return data.Variable is null ? Nested(data.Body, frame, output) : $"{Cell(data.Variable, frame)}.Set(Pipe.Capture({Capture(data.Body.Statements, frame, nested: true)}));";
            case BlockStatementAst or LoopStatementAst:
            default:
                Block(statement, PowerShellDynamicBlockerKind.Syntax, Describe(statement));
                return ";";
        }
    }

    private static string Describe(Ast node) => node switch
    {
        _ => node.GetType().Name.Replace("StatementAst", "").Replace("ExpressionAst", "").Replace("Ast", "")
    };

    /// <summary>The program has a break or continue outside a loop, which leaves the loop of whoever called that code.</summary>
    private bool _flow;
    private const string FlowStart = "\u0001", FlowEnd = "\u0002", FlowStop = "\u0003";

    /// <summary>The body of a loop. What follows the loop is where a labelled break goes.</summary>
    private string Loop(StatementBlockAst body, Frame frame, string output, string? name, out string after, LoopLabel? shared = null)
    {
        // The clauses of a switch leave and continue the same loop.
        var label = shared ?? new LoopLabel(name ?? "", Name("l"));
        frame.Loops++;
        frame.Labels.Add(label);
        try
        {
            var code = Statements(body.Statements, frame, output, body.Traps);
            after = shared is null && label.Leaves ? $"{label.Id}b: ;" : "";
            return FlowStart + (name ?? "") + FlowEnd + code + (shared is null && label.Repeats ? $"{label.Id}c: ;" : "") + FlowStop + output + "|" + (name ?? "") + FlowEnd;
        }
        finally { frame.Loops--; frame.Labels.Remove(label); }
    }

    /// <summary>A labelled break or continue, or one that belongs to a loop outside this piece of code.</summary>
    private string Jump(StatementAst statement, ExpressionAst? label, Frame frame, bool repeats)
    {
        if (label is not (null or StringConstantExpressionAst)) return Block(statement, PowerShellDynamicBlockerKind.Syntax, "computed loop label") + ";";
        var name = (label as StringConstantExpressionAst)?.Value;
        if (name is not null && frame.Loops > 0 && frame.Labels.LastOrDefault(item => item.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) is { } target)
        {
            if (repeats) target.Repeats = true; else target.Leaves = true;
            return $"goto {target.Id}{(repeats ? "c" : "b")};";
        }
        // In a trap these say what happens after the error.
        if (frame.Trap && name is null) return $"throw new PsFlow(null, {(repeats ? "true" : "false")});";
        _flow = true;
        return $"throw new PsFlow({(name is null ? "null" : Quote(name))}, {(repeats ? "true" : "false")});";
    }

    /// <summary>Loops only listen for a break from elsewhere when the program has one.</summary>
    private string Flow(string source)
    {
        var part = new System.Text.RegularExpressions.Regex("([" + FlowStart + FlowStop + "])([^" + FlowEnd + "]*)" + FlowEnd);
        return part.Replace(source, found => !_flow ? "" : found.Groups[1].Value == FlowStart ? "try { "
            : $" }} catch (PsFlow __flow) when (__flow.Reaches({Quote(found.Groups[2].Value.Substring(found.Groups[2].Value.IndexOf('|') + 1))})) {{ __flow.Flush({found.Groups[2].Value.Substring(0, found.Groups[2].Value.IndexOf('|'))}); if (__flow.Repeats) continue; break; }}");
    }

    private string Nested(StatementBlockAst body, Frame frame, string output) => Statements(body.Statements, frame, output, body.Traps);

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
        if (loop.Flags != ForEachFlags.None || loop.ThrottleLimit is not null) Block(loop, PowerShellDynamicBlockerKind.Syntax, "foreach -parallel");
        var item = Name("i");
        var variable = Cell(loop.Variable, frame);
        var source = Pure(loop.Condition) is BinaryExpressionAst { Operator: TokenKind.DotDot } range && Whole(range.Left) && Whole(range.Right)
            ? Steps(range) : null;
        return $"foreach (var {item} in {source ?? $"Ps.Loop({Value(loop.Condition, frame, raw: true)})"}) {{ {variable}.Set({(source is null ? item : $"Ps.Box({item})")}); {Loop(loop.Body, frame, output, loop.Label, out var after)} }} {after}";
    }

    private static string Steps(BinaryExpressionAst range) => string.Format(System.Globalization.CultureInfo.InvariantCulture, "Ps.Steps({0}, {1})", ((ConstantExpressionAst)range.Left).Value, ((ConstantExpressionAst)range.Right).Value);

    private static bool Whole(ExpressionAst expression) => expression is ConstantExpressionAst { Value: int } and not StringConstantExpressionAst;

    private string For(ForStatementAst loop, Frame frame, string output)
    {
        // The step runs as a local function so that continue reaches it.
        var step = Name("n");
        var start = loop.Initializer is null ? "" : Statement(loop.Initializer, frame, "Discard.Output");
        var advance = loop.Iterator is null ? "" : Statement(loop.Iterator, frame, "Discard.Output");
        return $"{start} void {step}() {{ {advance} }} for (; {(loop.Condition is null ? "true" : Condition(loop.Condition, frame))}; {step}()) {{ {Loop(loop.Body, frame, output, loop.Label, out var after)} }} {after}";
    }

    private string Switch(SwitchStatementAst choice, Frame frame, string output)
    {
        if ((choice.Flags & SwitchFlags.Parallel) != 0) Block(choice, PowerShellDynamicBlockerKind.Syntax, "switch -Parallel");
        var values = Value(choice.Condition, frame, raw: true);
        var sensitive = (choice.Flags & SwitchFlags.CaseSensitive) != 0 ? "true" : "false";
        var (item, matched, save, was) = (Name("i"), Name("m"), Name("v"), Name("v"));
        var current = Cell("_", frame);
        var body = new StringBuilder();
        var label = new LoopLabel(choice.Label ?? "", Name("l"));
        foreach (var clause in choice.Clauses)
        {
            string test;
            if (clause.Item1 is ScriptBlockExpressionAst block) test = Test(block.ScriptBlock, frame);
            else
            {
                var wanted = Expression(clause.Item1, frame);
                test = (choice.Flags & SwitchFlags.Regex) != 0 ? $"Ps.Truth(Ps.Match({item}, {wanted}, {sensitive}, false, {Cell("Matches", frame)}))"
                    : (choice.Flags & SwitchFlags.Wildcard) != 0 ? $"Ps.Truth(Ps.Like({item}, {wanted}, {sensitive}, false))" : $"Ps.Case({item}, {wanted}, {sensitive})";
            }
            body.Append($"if ({test}) {{ {matched} = true; {Loop(clause.Item2, frame, output, choice.Label, out _, label)} }}\n");
        }
        if (choice.Default is { } otherwise) body.Append($"if (!{matched}) {{ {Loop(otherwise, frame, output, choice.Label, out _, label)} }}\n");
        if (label.Repeats) body.Append($"{label.Id}c: ;");
        var after = label.Leaves ? $"{label.Id}b: ;" : "";
        // break leaves the switch and continue moves to the next value, as in PowerShell.
        return $"var {save} = {current}.Peek(); var {was} = {current}.Assigned; try {{ foreach (var {item} in {((choice.Flags & SwitchFlags.File) != 0 ? $"CommandStage.Lines({values})" : $"Ps.Cases({values})")}) {{ {current}.Set({item}); bool {matched} = false; {body} }} {after} }} finally {{ {current}.Restore({save}, {was}); }}";
    }

    private string Try(TryStatementAst attempted, Frame frame, string output)
    {
        var depth = Name("t");
        var result = new StringBuilder($"int {depth} = h.TryDepth; try {{ h.TryDepth = {depth} + 1; {Nested(attempted.Body, frame, output)} }}");
        var current = Cell("_", frame);
        foreach (var clause in attempted.CatchClauses)
        {
            var (error, save, was, outer) = (Name("e"), Name("v"), Name("v"), Name("v"));
            var types = string.Join(", ", clause.CatchTypes.Select(type => TypeOf(type.TypeName, type)));
            var (test, found) = clause.IsCatchAll ? ($"Script.CanCatch({error})", error) : ($"Script.Match({error}, {types}) is not null", $"Script.Match({error}, {types})!");
            result.Append($" catch (System.Exception {error}) when ({test}) {{ h.TryDepth = {depth} + 1; var {save} = {current}.Peek(); var {was} = {current}.Assigned; var {outer} = h.Handled; {current}.Set(h.Handled = h.Caught({found}, {error})); ")
                .Append($"try {{ {Nested(clause.Body, frame, output)} }} finally {{ h.Handled = {outer}; {current}.Restore({save}, {was}); }} }}");
        }
        result.Append($" finally {{ h.TryDepth = {depth}; ");
        if (attempted.Finally is { } last)
        {
            // Leaving the method from finally is not valid C#, and PowerShell rejects break and continue there too.
            var (loops, labels) = (frame.Loops, frame.Labels); (frame.Loops, frame.Labels) = (0, new());
            if (last.FindAll(static node => node is ReturnStatementAst, false).FirstOrDefault() is { } leaving) Block(leaving, PowerShellDynamicBlockerKind.Syntax, "return inside finally");
            else result.Append(Nested(last, frame, output));
            (frame.Loops, frame.Labels) = (loops, labels);
        }
        return result.Append(" }").ToString();
    }

    // Assignments

    private string Assignment(AssignmentStatementAst assignment, Frame frame)
    {
        var value = Value(assignment.Right, frame, raw: assignment.Operator == TokenKind.Equals);
        return Store(assignment.Left, assignment.Operator, value, frame);
    }

    private readonly Dictionary<Ast, bool> _inherits = new();

    /// <summary>
    /// Where a compound assignment reads the old value. PowerShell only looks at the scope of the code itself, except in a block that
    /// runs in the scope around it, and in code that sets variables by name or dot-sources something.
    /// </summary>
    private string Start(VariableExpressionAst variable)
    {
        if (variable.VariablePath.UserPath is "_") return ".Peek()";
        Ast block = variable;
        while (block is not ScriptBlockAst && block.Parent is not null) block = block.Parent;
        if (!_inherits.TryGetValue(block, out var inherits))
            _inherits[block] = inherits = block.Parent is ScriptBlockExpressionAst { Parent: var user } && (user is InvokeMemberExpressionAst || user is CommandAst { InvocationOperator: TokenKind.Dot } ||
                    user is CommandAst command && command.GetCommandName()?.ToLowerInvariant() is "foreach-object" or "%" or "foreach" or "where-object" or "?" or "where") ||
                block.Find(static node => node is CommandAst inner && (inner.InvocationOperator == TokenKind.Dot || inner.GetCommandName()?.ToLowerInvariant() is "set-variable" or "sv" or "set" or "new-variable" or "nv" or "remove-variable" or "rv"), false) is not null;
        return inherits ? ".Peek()" : ".Local()";
    }

    private string Store(ExpressionAst target, TokenKind operation, string value, Frame frame, bool step = false)
    {
        string Combine(string current) => step ? $"Ps.Step({current}, {(operation == TokenKind.PlusEquals ? "1" : "-1")})" : operation switch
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
            case ConvertExpressionAst { Child: VariableExpressionAst { VariablePath.IsDriveQualified: false } variable } typed:
                var known = Cell(variable, frame);
                return $"{known}.Constrain({TypeOf(typed.Type.TypeName, typed)}, {Combine(known + Start(variable))})";
            case ConvertExpressionAst { Child: MemberExpressionAst or IndexExpressionAst } typed when plain:
                return Store(typed.Child, operation, $"Ps.Convert({value}, {TypeOf(typed.Type.TypeName, typed)})", frame);
            case VariableExpressionAst { VariablePath: { IsDriveQualified: true } path }:
                if (!path.DriveName.Equals("env", StringComparison.OrdinalIgnoreCase)) return Block(target, PowerShellDynamicBlockerKind.Syntax, "$" + path.DriveName + ":");
                return $"Assign.Environment({Quote(path.UserPath.Substring(4))}, {(plain ? value : Combine(Expression(target, frame)))})";
            case VariableExpressionAst { VariablePath.UserPath: var ignored } when plain && ignored.Equals("null", StringComparison.OrdinalIgnoreCase): return "_ = (object?)" + value;
            case VariableExpressionAst variable:
                if (Unwritable.Contains(variable.VariablePath.UserPath)) return Block(target, PowerShellDynamicBlockerKind.Syntax, "$" + variable.VariablePath.UserPath);
                var cell = Cell(variable, frame);
                return $"{cell}.Set({(plain ? value : Combine(cell + (IsOwn(variable.VariablePath) ? ".Own()" : step ? ".Get()" : Start(variable))))})";
            // $x.Item('key') = 1, which COM objects need.
            case InvokeMemberExpressionAst { Static: false, Arguments: { Count: > 0 } places, Member: StringConstantExpressionAst { Value: var item } } call when plain && item.Equals("Item", StringComparison.OrdinalIgnoreCase):
                return $"Assign.SetIndex({value}, {Expression(call.Expression, frame)}, {(places.Count == 1 ? Expression(places[0], frame) : $"new object?[] {{ {string.Join(", ", places.Select(place => Expression(place, frame)))} }}")})";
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
