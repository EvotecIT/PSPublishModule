using System.Management.Automation.Language;
using PowerForge.Generated.Dynamic;

namespace PowerForge;

internal sealed partial class PowerShellDynamicCompiler
{
    private static readonly Dictionary<string, TokenKind> Comparisons = new(StringComparer.OrdinalIgnoreCase)
    {
        ["eq"] = TokenKind.Ieq, ["ne"] = TokenKind.Ine, ["gt"] = TokenKind.Igt, ["ge"] = TokenKind.Ige, ["lt"] = TokenKind.Ilt, ["le"] = TokenKind.Ile,
        ["like"] = TokenKind.Ilike, ["notlike"] = TokenKind.Inotlike, ["match"] = TokenKind.Imatch, ["notmatch"] = TokenKind.Inotmatch,
        ["contains"] = TokenKind.Icontains, ["notcontains"] = TokenKind.Inotcontains, ["in"] = TokenKind.Iin, ["notin"] = TokenKind.Inotin,
        ["ceq"] = TokenKind.Ceq, ["cne"] = TokenKind.Cne, ["clike"] = TokenKind.Clike, ["cmatch"] = TokenKind.Cmatch, ["is"] = TokenKind.Is
    };

    /// <summary>PowerShell's own aliases, which win over a function with the same name.</summary>
    private static readonly HashSet<string> BuiltInAliases = new(("? % ac cat cd chdir clc clear clhy cli clp cls clv cnsn compare copy cp cpi cpp cvpa dbp del diff dir dnsn ebp echo epal epcsv erase etsn exsn fc fhx fl foreach ft fw gal gbp gc gci gcm gcs gdr gerr ghy gi gjb gl gm gmo gp gps gpv group gsn gsv gu gv h history icm iex ihy ii ipal ipcsv ipmo irm iwr kill ls man md measure mi mount move mp mv nal ndr ni nmo nsn nv ogv oh popd ps pushd pwd r rbp rcjb rcsn rd rdr ren ri rjb rm rmdir rmo rni rnp rp rsn rv rvpa sajb sal saps sasv sbp select set shcm si sl sleep sls sort sp spjb spps spsv start sv tee type where wjb write").Split(' '), StringComparer.OrdinalIgnoreCase);

    private string Pipeline(PipelineAst pipeline, Frame frame, string output)
    {
        if (pipeline.Background) Block(pipeline, PowerShellDynamicBlockerKind.Syntax, "background job");
        return Pipeline(pipeline.PipelineElements, frame, output);
    }

    private string Pipeline(IReadOnlyList<CommandBaseAst> elements, Frame frame, string output)
    {
        // Discarding only the results of the last command needs no stream of its own.
        if (elements[elements.Count - 1].Redirections is { Count: 1 } last && last[0] is FileRedirectionAst { FromStream: RedirectionStream.Output } only && IsNull(only.Location)) output = "Discard.Output";
        if (elements.Count == 1 && Pure(elements[0]) is { } expression) return Emit(expression, frame, output);

        var source = "null";
        var start = 0;
        if (elements[0] is CommandExpressionAst first && Redirects(first, last: elements.Count == 1).Length == 0)
        {
            start = 1;
            var sink = Name("p");
            source = first.Expression is BinaryExpressionAst { Operator: TokenKind.DotDot } range && Whole(range.Left) && Whole(range.Right)
                ? $"{sink} => {{ foreach (var i in {Steps(range)}) {sink}.Write(Ps.Box(i)); }}"
                : $"{sink} => {sink}.WriteAll({Expression(first.Expression, frame, raw: true)})";
            if (elements.Count == 1) return $"{output}.WriteAll({Expression(first.Expression, frame, raw: true)});";
        }
        var stages = elements.Skip(start).Select(element =>
        {
            var stage = element is CommandAst command ? Command(command, frame, piped: element != elements[0]) : element == elements[0] ? $"new SourceStage(p => p.WriteAll({Expression(((CommandExpressionAst)element).Expression, frame, raw: true)}))" : Block(element, PowerShellDynamicBlockerKind.Syntax, "expression inside a pipeline");
            var redirections = Redirects(element, last: element == elements[elements.Count - 1]);
            return redirections.Length == 0 ? stage : $"new RedirectStage(s, {stage}, {string.Join(", ", redirections.Select(item => Redirect(item, frame)))})";
        });
        var before = Name("q");
        return OnlyStatus($"bool {before} = s.Script.Begin(); try {{") + $" Pipe.Run({output}, {source}, {string.Join(", ", stages)}); " + OnlyStatus($"s.Script.Ok = !s.Script.Failed; }} finally {{ s.Script.Failed = {before}; }}");
    }

    private static bool IsNull(ExpressionAst location) => location is VariableExpressionAst { VariablePath.UserPath: var name } && name.Equals("null", StringComparison.OrdinalIgnoreCase);

    /// <summary>The redirections of a command, without one that the whole pipeline already takes care of.</summary>
    private static RedirectionAst[] Redirects(CommandBaseAst element, bool last)
        => last && element.Redirections is { Count: 1 } only && only[0] is FileRedirectionAst { FromStream: RedirectionStream.Output } file && IsNull(file.Location) ? System.Array.Empty<RedirectionAst>() : element.Redirections.ToArray();

    private string Redirect(RedirectionAst redirection, Frame frame)
    {
        var from = redirection.FromStream == RedirectionStream.All ? 0 : (int)redirection.FromStream;
        return redirection is FileRedirectionAst file ? $"new Redirection({from}, false, {Expression(file.Location, frame)}, {(file.Append ? "true" : "false")})"
            : redirection is MergingRedirectionAst { ToStream: RedirectionStream.Output } ? $"new Redirection({from}, true)" : "new Redirection(0, true, " + Block(redirection, PowerShellDynamicBlockerKind.Syntax, "redirection") + ")";
    }

    /// <summary>Writes the value of an expression statement. A bare ++ or -- writes nothing.</summary>
    private string Emit(ExpressionAst expression, Frame frame, string output)
    {
        if (expression is UnaryExpressionAst { TokenKind: TokenKind.PlusPlus or TokenKind.MinusMinus or TokenKind.PostfixPlusPlus or TokenKind.PostfixMinusMinus } step)
            return Store(step.Child, step.TokenKind is TokenKind.PlusPlus or TokenKind.PostfixPlusPlus ? TokenKind.PlusEquals : TokenKind.MinusEquals, Constant("Ps.Box(1)"), frame, step: true) + ";";
        if (expression is ConvertExpressionAst { Type.TypeName: var name } discarded && name.FullName.Equals("void", StringComparison.OrdinalIgnoreCase))
            return $"_ = {Expression(discarded.Child, frame, raw: true)};";
        return $"{output}.WriteAll({Expression(expression, frame, raw: true)});";
    }

    private string Command(CommandAst command, Frame frame, bool piped)
    {
        var elements = command.CommandElements;
        if (_unit == _script && _runs.TryGetValue(command, out var file)) return RunFile(command, file, frame);
        // Why the file cannot be compiled is already reported.
        if (_unit == _script && RunsFile(command) is not null) return "null";
        if (command.InvocationOperator == TokenKind.Dot) return Dot(command, frame);
        if (command.GetCommandName() is not { } name)
        {
            if (command.InvocationOperator != TokenKind.Ampersand || elements[0] is not ExpressionAst target) return Block(command, PowerShellDynamicBlockerKind.Syntax, "computed command name");
            if (target is ScriptBlockExpressionAst) return $"((PsScriptBlock){Expression(target, frame)}).Call(s, {Arguments(elements.Skip(1), frame)})";
            return Computed(command, target, frame);
        }
        if (_unit == _script && IsAliasing(command) && Alias(command) is { } given)
        {
            if (!Calls(given.Target) && !Resolves(given.Target)) return BlockCommand(command, given.Target, frame);
            if (Calls(given.Target)) Demand(given.Target);
            var isNew = name.ToLowerInvariant() is "new-alias" or "nal" && !given.Force;
            return $"s.Aliased({Quote(given.Name)}, {Quote(given.Target)}, {Quote(given.Scope)}, {(isNew ? "true" : "false")}, {(given.Action is null ? "null" : Quote(given.Action))})";
        }
        if (Calls(name) && BuiltInAliases.Contains(name)) return Block(command, PowerShellDynamicBlockerKind.Command, name, $"'{name}' is also a PowerShell alias, which wins over the function. Rename the function.");
        // PowerShell runs this too, but passes the values as one array. Strict mode makes it an error.
        if (_strict && Calls(name) && elements.Count == 2 && elements[1] is ParenExpressionAst { Pipeline: PipelineAst inside } && elements[1].Extent.StartOffset == elements[0].Extent.EndOffset && Pure(inside) is ArrayLiteralAst)
            return Block(command, PowerShellDynamicBlockerKind.Syntax, "function called like a method", $"'{name}(...)' is an error under Set-StrictMode. Separate the arguments with spaces.");
        if (Calls(name)) Demand(name);
        if (Calls(name)) return $"s.Function({Quote(name)}).Call(s, {Arguments(elements.Skip(1), frame)})";
        var resolved = DynamicCommandTable.Aliases.TryGetValue(name, out var alias) ? alias : name;
        // An alias of PowerShell reaches a function that replaces its command.
        if (alias is not null && Calls(alias)) { Demand(alias); return $"Blocks.Call(s, {Quote(alias)}, s, {Arguments(elements.Skip(1), frame)})"; }
        if (resolved.StartsWith("Microsoft.PowerShell.", StringComparison.OrdinalIgnoreCase) || resolved.StartsWith("CimCmdlets\\", StringComparison.OrdinalIgnoreCase)) resolved = resolved.Substring(resolved.IndexOf('\\') + 1);
        // Tab completion has no meaning in an executable.
        if (name.Equals("Register-ArgumentCompleter", StringComparison.OrdinalIgnoreCase)) return "new CommandStage(\"Out-Null\", s, new Arguments())";
        if (Unqualified(name)?.ToLowerInvariant() is "import-module" or "ipmo") return ImportsNothing(command) ? "new CommandStage(\"Out-Null\", s, new Arguments())" : Import(command);
        if (IsProgram(name)) return $"new NativeStage(s, {Quote(name)}, {NativeArguments(elements.Skip(1), frame)})";
        if (resolved.Equals("Add-Type", StringComparison.OrdinalIgnoreCase)) return AddType(command);
        if (!DynamicCommandTable.Commands.TryGetValue(resolved, out var declared)) return BlockCommand(command, name, frame);
        resolved = DynamicCommandTable.Commands.Keys.First(key => key.Equals(resolved, StringComparison.OrdinalIgnoreCase));
        if (resolved is "Where-Object" or "ForEach-Object")
        {
            var (own, kept) = Split(elements, frame);
            if ((resolved == "Where-Object" ? Where(command, own, frame) : Each(own, frame)) is { } inline) return $"Kept.Inline(s, {inline}, {Quote(resolved)}{(kept.Length == 0 ? "" : $", new Arguments(){kept}")})";
        }
        if (resolved == "New-Object" && Create(command, frame) is { } create) return create;
        CheckParameters(command, resolved, declared);
        if (resolved == "Get-Variable" && elements.Count == 1 && !piped) return Block(command, PowerShellDynamicBlockerKind.Command, "Get-Variable without a name");
        if (resolved == "Get-PSDrive" && elements.Count == 1 && !piped) return Block(command, PowerShellDynamicBlockerKind.Command, "Get-PSDrive without a name");
        if (resolved == "Get-Command")
        {
            if (elements.Count == 1) return Block(command, PowerShellDynamicBlockerKind.Command, "Get-Command without a name");
            // A function that the script only asks about still has to be there.
            foreach (var asked in elements.Skip(1).SelectMany(static item => item is ArrayLiteralAst list ? list.Elements : Enumerable.Repeat(item, 1).OfType<ExpressionAst>()).OfType<StringConstantExpressionAst>()) if (Calls(asked.Value)) Demand(asked.Value);
        }
        return $"CommandStage.Run({Quote(resolved)}, s, {Arguments(elements.Skip(1), frame)})";
    }

    private static bool IsAliasing(CommandAst command) => command.GetCommandName()?.ToLowerInvariant() is "set-alias" or "new-alias" or "sal" or "nal";

    private static bool Resolves(string name) => DynamicCommandTable.Commands.ContainsKey(name) || DynamicCommandTable.Aliases.ContainsKey(name);

    /// <summary>Reports an unknown command, and keeps looking for other reasons inside its arguments.</summary>
    private string BlockCommand(CommandAst command, string name, Frame frame)
    {
        Block(command, PowerShellDynamicBlockerKind.Command, name, $"The command '{name}' is not available without PowerShell.");
        Arguments(command.CommandElements.Skip(1), frame);
        return "null";
    }

    /// <summary>Libraries that are part of .NET need no loading, and those that are not only matter for their types. Whether a type is available shows where the script uses it.</summary>
    private string AddType(CommandAst command)
    {
        if (Written(command) is { } written) return written;
        var elements = command.CommandElements;
        var names = elements.Count > 1 && elements[1] is CommandParameterAst { ParameterName: var parameter } first && ("AssemblyName".StartsWith(parameter, StringComparison.OrdinalIgnoreCase) && parameter.Length > 1 || parameter.Equals("AN", StringComparison.OrdinalIgnoreCase))
            ? first.Argument is { } joined ? elements.Skip(2).Prepend(joined) : elements.Skip(2) : null;
        if (elements.Count > 3 && elements[elements.Count - 2] is CommandParameterAst { Argument: null } common && common.ParameterName.ToLowerInvariant() is "erroraction" or "ea") names = names?.Take(names.Count() - 2);
        var all = names?.SelectMany(static item => item is ArrayLiteralAst list ? list.Elements.ToArray<Ast>() : new Ast[] { item }).ToArray();
        if (all is not { Length: > 0 } || !all.All(static item => item is StringConstantExpressionAst { Value: var name } && Libraries.Contains(name.Split(',')[0])))
            return Block(command, PowerShellDynamicBlockerKind.Command, "Add-Type", "Add-Type is only supported for C# code that is part of the script, and for the libraries of .NET itself, named with -AssemblyName.");
        return "new CommandStage(\"Out-Null\", s, new Arguments())";
    }

    private static readonly HashSet<string> Libraries = new(("System System.Core System.Data System.IO.Compression System.IO.Compression.FileSystem System.IO.Compression.ZipFile System.Net System.Net.Http System.Net.Mail System.Numerics System.Runtime " +
        "System.Drawing System.Drawing.Common System.Windows.Forms PresentationCore PresentationFramework WindowsBase System.Management.Automation System.Security System.Security.Cryptography System.Security.Cryptography.X509Certificates System.Text.Encoding System.Text.Json System.Text.RegularExpressions System.Web System.Xml System.Xml.Linq Microsoft.Win32.Registry").Split(' '), StringComparer.OrdinalIgnoreCase);

    private void CheckParameters(CommandAst command, string name, string declared)
    {
        // Each parameter with its aliases, so that a beginning that fits several names of one parameter is not ambiguous.
        var known = declared.Split(' ').Select(static part => part.TrimEnd('!', '|', '+', '*', '=').Split('@')[0].Split('/')).ToArray();
        var common = Common.Where(names => !known.Any(own => own.Contains(names[0], StringComparer.OrdinalIgnoreCase))).ToArray();
        foreach (var parameter in command.CommandElements.OfType<CommandParameterAst>())
        {
            if (Keeps(parameter.ParameterName) || known.Concat(common).Any(names => names.Contains(parameter.ParameterName, StringComparer.OrdinalIgnoreCase))) continue;
            int Matches(string[][] all) => all.Where(names => names.Any(item => item.StartsWith(parameter.ParameterName, StringComparison.OrdinalIgnoreCase))).Select(static names => names[0]).Distinct(StringComparer.OrdinalIgnoreCase).Count();
            // A shortened name means one of the command's own parameters first.
            if (Matches(known) != 1 && Matches(known.Concat(common).ToArray()) != 1) Block(parameter, PowerShellDynamicBlockerKind.Command, name + " -" + parameter.ParameterName);
        }
    }

    private string Arguments(IEnumerable<CommandElementAst> elements, Frame frame)
        => "new Arguments()" + string.Concat(elements.Select(element => element switch
        {
            CommandParameterAst { Argument: { } value } parameter => $".Pair({Quote(parameter.ParameterName)}, {Expression(value, frame)})",
            CommandParameterAst parameter => $".Named({Quote(parameter.ParameterName)})",
            VariableExpressionAst { Splatted: true } splat => Splat(splat, frame),
            ExpressionAst value => $".Value({Expression(value, frame)})",
            _ => Block(element, PowerShellDynamicBlockerKind.Syntax, "command argument")
        }));

    private static bool IsPlainBlock(CommandElementAst element, out ScriptBlockAst block)
    {
        block = (element as ScriptBlockExpressionAst)?.ScriptBlock!;
        return block is not null && IsPlain(block);
    }

    private static bool IsPlain(ScriptBlockAst block)
    {
        return block is { ParamBlock: null, BeginBlock: null, ProcessBlock: null, DynamicParamBlock: null, CleanBlock: null };
    }

    /// <summary>Sets apart the parameters that keep output in a variable, for a command that is compiled into the calling method.</summary>
    private (List<CommandElementAst> Own, string Kept) Split(IReadOnlyList<CommandElementAst> elements, Frame frame)
    {
        var own = new List<CommandElementAst>();
        var kept = "";
        for (var index = 1; index < elements.Count; index++)
        {
            if (elements[index] is CommandParameterAst parameter && Keeps(parameter.ParameterName) && (parameter.Argument ?? elements.ElementAtOrDefault(index + 1) as ExpressionAst) is { } variable)
            {
                kept += $".Pair({Quote(parameter.ParameterName)}, {Expression(variable, frame)})";
                if (parameter.Argument is null) index++;
            }
            else own.Add(elements[index]);
        }
        return (own, kept);
    }

    private static readonly string[][] Common = { new[] { "ErrorAction", "ea" }, new[] { "WarningAction", "wa" }, new[] { "InformationAction", "infa" }, new[] { "ProgressAction", "proga" }, new[] { "OutBuffer", "ob" }, new[] { "Verbose", "vb" }, new[] { "Debug", "db" } };

    /// <summary>Whether a parameter keeps output in a variable. The runtime decides the same way.</summary>
    private static bool Keeps(string name) => name.ToLowerInvariant() is "ev" or "wv" or "iv" or "ov" or "pv" ||
        new[] { ("ErrorVariable", 6), ("WarningVariable", 8), ("InformationVariable", 12), ("OutVariable", 4), ("PipelineVariable", 9) }.Any(item => name.Length >= item.Item2 && item.Item1.StartsWith(name, StringComparison.OrdinalIgnoreCase));

    /// <summary>Compiles a filter into the calling method, so that it reads the caller's variables without a lookup.</summary>
    private string? Where(CommandAst command, List<CommandElementAst> elements, Frame frame)
    {
        // The parts of a comparison can come in any order when they are named.
        if (elements.Any(static item => item is CommandParameterAst part && part.ParameterName.ToLowerInvariant() is "property" or "value"))
        {
            CommandElementAst? member = null, wanted = null, test = null;
            var loose = new Queue<CommandElementAst>();
            for (var index = 0; index < elements.Count; index++)
            {
                if (elements[index] is not CommandParameterAst part) { loose.Enqueue(elements[index]); continue; }
                if (part.ParameterName.ToLowerInvariant() is not ("property" or "value")) { if (test is not null || part.Argument is not null) return null; test = part; continue; }
                var given = part.Argument ?? elements.ElementAtOrDefault(++index);
                if (part.ParameterName.Equals("Property", StringComparison.OrdinalIgnoreCase)) member = given; else wanted = given;
            }
            member ??= loose.Count > 0 ? loose.Dequeue() : null;
            wanted ??= loose.Count > 0 ? loose.Dequeue() : null;
            if (loose.Count > 0 || member is null || test is null != wanted is null) return null;
            elements = test is null ? new() { member } : new() { member, test, wanted! };
        }
        if (elements.Count > 0 && elements[0] is CommandParameterAst { Argument: null } named && "FilterScript".StartsWith(named.ParameterName, StringComparison.OrdinalIgnoreCase)) elements.RemoveAt(0);
        if (elements.Count == 1 && IsPlainBlock(elements[0], out var block)) return $"new WhereStage({Cell("_", frame)}, () => {Test(block, frame)})";
        if (elements.Count > 0 && elements[0] is CommandParameterAst { Argument: null } first && first.ParameterName.Equals("Property", StringComparison.OrdinalIgnoreCase)) elements.RemoveAt(0);
        if (elements.Count == 0 || elements[0] is not StringConstantExpressionAst property) return null;
        Plainly(property);
        var value = $"Members.Get({Read("_", frame)}, {Quote(property.Value)})";
        var known = _strict ? $"Members.Known(s, {Read("_", frame)}, {Quote(property.Value)}, \"property\") && " : "";
        if (elements.Count == 1) return $"new WhereStage({Cell("_", frame)}, () => {known}Ps.Truth({value}))";
        if (elements[1] is not CommandParameterAst comparison || !Comparisons.TryGetValue(comparison.ParameterName, out var operation)) return null;
        var other = comparison.Argument ?? (elements.Count == 3 ? elements[2] as ExpressionAst : null);
        if (other is null || elements.Count > 3) return null;
        if (other is ConstantExpressionAst) return $"new WhereStage({Cell("_", frame)}, () => {known}Ps.Truth({Operate(command, operation, value, Expression(other, frame), frame)}))";
        var held = Name("x");
        return $"Blocks.Given({Expression(other, frame)}, {held} => new WhereStage({Cell("_", frame)}, () => {known}Ps.Truth({Operate(command, operation, value, held, frame)})))";
    }

    private string Test(ScriptBlockAst block, Frame frame)
    {
        var piped = frame.Piped;
        frame.Piped = true;
        try { return Condition(block, frame); }
        finally { frame.Piped = piped; }
    }

    private string Condition(ScriptBlockAst block, Frame frame)
    {
        if (!IsPlain(block)) return "Ps.Truth(" + Block(block, PowerShellDynamicBlockerKind.Syntax, "begin or process in a condition") + ")";
        var statements = block.EndBlock.Statements;
        if (block.EndBlock.Traps is not { Count: > 0 } && statements.Count == 1 && Pure(statements[0]) is { } single) return Truth(single, frame);
        return "Ps.Truth(Pipe.Capture(" + Inline(block, frame) + "))";
    }

    private const string NoArguments = "System.Array.Empty<object?>()";

    private string Splat(VariableExpressionAst splat, Frame frame)
        => $".Splat({(frame.Piped && splat.VariablePath.UserPath.Equals("args", StringComparison.OrdinalIgnoreCase) ? NoArguments : Cell(splat, frame) + ".Get()")})";

    /// <summary>A block compiled as a C# lambda. Its return leaves only the block, as in PowerShell.</summary>
    private string Inline(ScriptBlockAst block, Frame frame)
    {
        if (block.EndBlock.Traps?.Count > 0) Block(block, PowerShellDynamicBlockerKind.Syntax, "trap");
        var output = Name("o");
        var (loops, value, labels) = (frame.Loops, frame.Value, frame.Labels);
        var (member, piped, place) = (frame.Member, frame.Piped, frame.Place);
        (frame.Loops, frame.Value, frame.Member, frame.Piped, frame.Labels, frame.Place) = (0, false, false, true, new(), null);
        try { var body = Statements(block.EndBlock.Statements, frame, output); return $"{output} => {{ {Leavable(body, frame.Place, output)} }}"; }
        finally { (frame.Loops, frame.Value, frame.Member, frame.Piped, frame.Labels, frame.Place) = (loops, value, member, piped, labels, place); }
    }

    /// <summary>The short forms of ForEach-Object and Where-Object read one member, which wildcards don't name.</summary>
    private void Plainly(StringConstantExpressionAst member)
    {
        if (member.Value.IndexOfAny(new[] { '*', '?', '[' }) >= 0) Block(member, PowerShellDynamicBlockerKind.Syntax, member.Value, $"The wildcard '{member.Value}' for a member is not supported in a script compiled without PowerShell. Name the member instead.");
    }

    private string? Each(List<CommandElementAst> passed, Frame frame)
    {
        var blocks = new Dictionary<string, ScriptBlockAst>(StringComparer.OrdinalIgnoreCase);
        var loose = new List<ScriptBlockAst>();
        var elements = passed.ToArray();
        if (elements.Length > 1 && elements[0] is CommandParameterAst { Argument: null } first && first.ParameterName.Equals("MemberName", StringComparison.OrdinalIgnoreCase)) elements = elements.Skip(1).ToArray();
        if (elements.Length > 1 && elements[0] is StringConstantExpressionAst method)
        {
            var values = elements.Skip(elements[1] is CommandParameterAst { Argument: null } list && (list.ParameterName.Equals("ArgumentList", StringComparison.OrdinalIgnoreCase) || list.ParameterName.Equals("Args", StringComparison.OrdinalIgnoreCase)) ? 2 : 1).ToArray();
            if (values.Length == 0 || !values.All(static item => item is ExpressionAst)) return null;
            Plainly(method);
            var (result, held) = (Name("o"), Name("x"));
            var arguments = values.Length == 1 ? $"Ps.Array({Expression((ExpressionAst)values[0], frame)})" : $"new object?[] {{ {string.Join(", ", values.Select(item => Expression((ExpressionAst)item, frame)))} }}";
            return $"Blocks.Given({arguments}, {held} => new ForEachStage({Cell("_", frame)}, null, {result} => {result}.WriteAll(Members.Call({Read("_", frame)}, {Quote(method.Value)}, (object?[]){held}!)), null))";
        }
        if (elements.Length == 1 && elements[0] is StringConstantExpressionAst member)
        {
            Plainly(member);
            var target = Name("o");
            return $"new ForEachStage({Cell("_", frame)}, null, {target} => {{ {(_strict ? $"if (Members.Known(s, {Read("_", frame)}, {Quote(member.Value)}, \"member\")) " : "")}{target}.WriteAll(Assign.GetOrCall({Read("_", frame)}, {Quote(member.Value)})); }}, null)";
        }
        for (var index = 0; index < elements.Length; index++)
        {
            if (elements[index] is CommandParameterAst parameter)
            {
                var name = new[] { "Begin", "Process", "End" }.FirstOrDefault(item => item.StartsWith(parameter.ParameterName, StringComparison.OrdinalIgnoreCase));
                if (name is null || index + 1 >= elements.Length || !IsPlainBlock(parameter.Argument ?? elements[++index], out var given)) return null;
                blocks[name] = given;
            }
            else if (IsPlainBlock(elements[index], out var block)) loose.Add(block);
            else return null;
        }
        if (loose.Count > 3 || loose.Count > 1 && blocks.Count > 0) return null;
        var names = loose.Count switch { 0 => System.Array.Empty<string>(), 1 => new[] { "Process" }, 2 => new[] { "Begin", "Process" }, _ => new[] { "Begin", "Process", "End" } };
        for (var index = 0; index < loose.Count; index++) blocks[names[index]] = loose[index];
        string Part(string name) => blocks.TryGetValue(name, out var block) ? Inline(block, frame) : "null";
        if (!blocks.ContainsKey("Process")) return null;
        return $"new ForEachStage({Cell("_", frame)}, {Part("Begin")}, {Part("Process")}, {Part("End")}) {{ HasBlocks = true }}";
    }

    private string? Create(CommandAst command, Frame frame)
    {
        var elements = command.CommandElements;
        CommandElementAst? type = null, arguments = null, property = null, com = null;
        for (var index = 1; index < elements.Count; index++)
        {
            if (elements[index] is CommandParameterAst parameter)
            {
                if (parameter.ParameterName.Equals("Strict", StringComparison.OrdinalIgnoreCase)) continue;
                var value = parameter.Argument ?? (index + 1 < elements.Count ? elements[++index] : null);
                // Creating an object either works or ends the statement, whatever this says.
                if (parameter.ParameterName.ToLowerInvariant() is "erroraction" or "ea" && value is StringConstantExpressionAst { Value: var action } && action.Equals("Stop", StringComparison.OrdinalIgnoreCase)) continue;
                if ("TypeName".StartsWith(parameter.ParameterName, StringComparison.OrdinalIgnoreCase)) type = value;
                else if ("ArgumentList".StartsWith(parameter.ParameterName, StringComparison.OrdinalIgnoreCase)) arguments = value;
                else if ("ComObject".StartsWith(parameter.ParameterName, StringComparison.OrdinalIgnoreCase)) com = value;
                else if ("Property".StartsWith(parameter.ParameterName, StringComparison.OrdinalIgnoreCase)) property = value;
                else return Block(parameter, PowerShellDynamicBlockerKind.Command, "New-Object -" + parameter.ParameterName);
            }
            else if (type is null) type = elements[index];
            else if (arguments is null) arguments = elements[index];
            else return Block(command, PowerShellDynamicBlockerKind.Command, "New-Object arguments");
        }
        if (com is ExpressionAst program && type is null && arguments is null && property is null) return $"new ValueStage(() => Com.New(Ps.Str({Expression(program, frame)})))";
        if (type is not StringConstantExpressionAst name) return Block(command, PowerShellDynamicBlockerKind.Command, "New-Object with a computed type");
        var parsed = Parser.ParseInput("[" + name.Value + "]", out _, out var errors);
        if (errors.Length > 0 || parsed.Find(static node => node is TypeExpressionAst, true) is not TypeExpressionAst written) return BlockType(new TypeName(name.Extent, name.Value), name);
        var target = TypeOf(written.TypeName, name);
        if (target.EndsWith(".PSCustomObject)", StringComparison.Ordinal))
            return arguments is null ? null : Block(command, PowerShellDynamicBlockerKind.Command, "New-Object PSObject -ArgumentList");
        var given = arguments is ExpressionAst list ? $"Ps.Array({Expression(list, frame)})" : "null";
        return $"Kept.Watch(s, new ValueStage(() => UserTypes.Create(s, {target}, {given}, {(property is ExpressionAst values ? $"true, {Expression(values, frame)}" : "false, null")})), new Arguments(), \"New-Object\", System.Array.Empty<Parameter>())";
    }

    private string ScriptBlock(ScriptBlockAst block)
    {
        Lifecycle(block);
        var text = block.Extent.Text;
        return $"new PsScriptBlock(s, {Parameters(block.ParamBlock, null)}, {Options(block.ParamBlock)}, {Method(block.EndBlock)}, {Quote(text.Length >= 2 ? text.Substring(1, text.Length - 2) : text)}){(block.BeginBlock is null && block.ProcessBlock is null ? "" : $" {{ Begin = {Method(block.BeginBlock)}, Process = {Method(block.ProcessBlock)} }}")}";
    }
}
