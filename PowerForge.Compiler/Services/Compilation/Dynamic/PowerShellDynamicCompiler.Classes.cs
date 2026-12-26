using System.Globalization;
using System.Management.Automation.Language;
using System.Reflection;
using System.Text;

namespace PowerForge;

/// <summary>Classes and enumerations that a script defines. They become C# types whose members call compiled script code.</summary>
internal sealed partial class PowerShellDynamicCompiler
{
    private const string TypeNamespace = "global::PowerForge.Compiled.Types.";
    private const string Helper = "global::PowerForge.Generated.Dynamic.";
    private const string Code = "global::PowerForge.Compiled.CompiledScript.";

    /// <summary>One class or enumeration, and the script or module it belongs to.</summary>
    private sealed class OwnedType(TypeDefinitionAst syntax, Unit unit)
    {
        internal TypeDefinitionAst Syntax { get; } = syntax;
        internal Unit Unit { get; } = unit;
        internal string Name => Syntax.Name;
        internal string Written => TypeNamespace + "@" + Name;
        internal bool Queued { get; set; }
        internal string Members { get; set; } = "";
        /// <summary>Ways to call a method of a base class that this class replaces.</summary>
        internal StringBuilder Bridges { get; } = new();
        internal OwnedType? Base { get; set; }
        internal Type? BaseType { get; set; }
    }

    private readonly List<OwnedType> _classes = new();
    private readonly Queue<OwnedType> _pendingTypes = new();
    /// <summary>Modules that a using statement loads before the script starts.</summary>
    private readonly List<Unit> _using = new();
    /// <summary>The class whose code is being compiled.</summary>
    private OwnedType? _class;

    /// <summary>A class can build on one from a file that was loaded before it, which the parser does not know.</summary>
    private static bool IsLoaded(ParseError error, Unit unit) => error.ErrorId is "TypeNotFound" && unit.Types.Keys.Any(name => error.Extent.Text.IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0);

    private bool UseModule(Unit into, UsingStatementAst use)
    {
        var name = use.Name?.Value;
        if (name is null) return false;
        if (FindModule(name, FolderOf(use)) is not { } file) { Block(use, PowerShellDynamicBlockerKind.Command, "using module", $"The module '{name}' was not found, so its commands and types cannot be compiled."); return true; }
        if (LoadModule(file, use) is not { } unit) return true;
        Expose(into, unit);
        foreach (var type in unit.Types) if (!into.Types.ContainsKey(type.Key)) into.Types[type.Key] = type.Value;
        if (into != _script) into.Requires.Add(unit);
        else if (!_using.Contains(unit)) _using.Add(unit);
        return true;
    }

    private void DeclareTypes(Unit unit, Ast code)
    {
        foreach (var syntax in code.FindAll(static node => node is TypeDefinitionAst, true).Cast<TypeDefinitionAst>())
        {
            if (_classes.Any(item => item.Name.Equals(syntax.Name, StringComparison.OrdinalIgnoreCase))) { Block(syntax, PowerShellDynamicBlockerKind.Syntax, "two types named " + syntax.Name); continue; }
            var type = new OwnedType(syntax, unit);
            _classes.Add(type);
            unit.Types[syntax.Name] = type;
            // The types of a module are compiled when something uses them.
            if (unit == _script) Queue(type);
        }
    }

    private void Queue(OwnedType type)
    {
        if (type.Queued) return;
        type.Queued = true;
        _pendingTypes.Enqueue(type);
    }

    /// <summary>The C# name of a type that the script or module defines.</summary>
    private string? OwnType(string name)
    {
        if (!_unit.Types.TryGetValue(name, out var type)) return _codeTypes.TryGetValue(name.Replace('+', '.'), out var written) ? written : null;
        Queue(type);
        return type.Written;
    }

    private void CompileType(OwnedType type)
    {
        (_unit, _strict, _class) = (type.Unit, type.Unit == _script ? _strict : type.Unit.Strict, type);
        // Its code can stand in another script file, which $PSScriptRoot has to name.
        _file = type.Unit == _script && type.Syntax.Extent.File is { Length: > 0 } from && _scripts.TryGetValue(Path.GetFullPath(from), out var file) ? file : null;
        foreach (var attribute in type.Syntax.Attributes.Where(static item => item.TypeName.Name.ToLowerInvariant() is not ("flags" or "norunspaceaffinity"))) Block(attribute, PowerShellDynamicBlockerKind.Syntax, "[" + attribute.TypeName.Name + "] on a type");
        type.Members = type.Syntax.IsEnum ? EnumMembers(type) : ClassMembers(type);
        (_class, _file) = (null, null);
    }

    /// <summary>The C# declarations of all types that are in use.</summary>
    private string Types()
    {
        var used = _classes.Where(static item => item.Members.Length > 0).ToArray();
        return used.Length == 0 ? "" : "\nnamespace PowerForge.Compiled.Types\n{\n" + string.Concat(used.Select(static item => item.Members + item.Bridges + "    }\n")) + "}\n";
    }

    // Enumerations

    private string EnumMembers(OwnedType type)
    {
        var under = type.Syntax.BaseTypes.Count > 0 ? _types.Find(type.Syntax.BaseTypes[0].TypeName) ?? typeof(int) : typeof(int);
        var result = new StringBuilder();
        if (type.Syntax.Attributes.Any(static item => item.TypeName.Name.Equals("Flags", StringComparison.OrdinalIgnoreCase))) result.Append("    [global::System.Flags]\n");
        result.Append($"    internal enum @{type.Name} : {PowerShellCSharpSymbolRenderer.TypeName(under)}\n    {{\n");
        var next = 0m;
        foreach (var member in type.Syntax.Members.OfType<PropertyMemberAst>())
        {
            if (member.InitialValue is { } value)
            {
                try { next = Convert.ToDecimal(value.SafeGetValue(), CultureInfo.InvariantCulture); }
                catch (Exception error) when (error is InvalidOperationException or FormatException or InvalidCastException or OverflowException) { Block(value, PowerShellDynamicBlockerKind.Syntax, "computed enum value"); }
            }
            result.Append($"        @{member.Name} = {next.ToString(CultureInfo.InvariantCulture)},\n");
            next++;
        }
        return result.ToString();
    }

    // Classes

    private string ClassMembers(OwnedType type)
    {
        var syntax = type.Syntax;
        var bases = new List<string>();
        foreach (var item in syntax.BaseTypes)
        {
            if (TypeOf(item.TypeName, item) is not { } written || written == "typeof(object)") continue;
            bases.Add(written.Substring(7, written.Length - 8));
            if (_unit.Types.TryGetValue(item.TypeName.FullName, out var own)) { type.Base = own; continue; }
            if (_types.Find(item.TypeName) is not { } known) { Block(item, PowerShellDynamicBlockerKind.Syntax, "base type [" + item.TypeName.FullName + "]"); continue; }
            if (known.IsInterface) CheckInterface(syntax, item, known); else type.BaseType = known;
            if (known.IsSealed) Block(item, PowerShellDynamicBlockerKind.Syntax, "sealed base type [" + item.TypeName.FullName + "]");
        }
        var properties = syntax.Members.OfType<PropertyMemberAst>().ToArray();
        var methods = syntax.Members.OfType<FunctionMemberAst>().ToArray();
        // C# gives these names one meaning only.
        foreach (var name in syntax.Members.GroupBy(static item => item.Name).Where(group => group.Any(item => item is PropertyMemberAst) && (group.Count() > 1 || group.Key == syntax.Name)))
            Block(name.First(), PowerShellDynamicBlockerKind.Syntax, "property named like another member", $"The class [{syntax.Name}] uses the name '{name.Key}' twice, for a property and for something else.");
        foreach (var name in methods.Where(item => !item.IsConstructor && item.Name == syntax.Name)) Block(name, PowerShellDynamicBlockerKind.Syntax, "method named like its class");

        var result = new StringBuilder($"    internal class @{syntax.Name}{(bases.Count > 0 ? " : " + string.Join(", ", bases) : "")}\n    {{\n");
        var home = Code + type.Unit.Home;
        // PowerShell sets the initial values before the constructor of the base class runs, which C# only allows for values that do not use the object.
        var (late, shared) = (new StringBuilder(), new StringBuilder());
        foreach (var property in properties) result.Append(Property(property, home, late, shared, type.Base is not null || type.BaseType is not null && type.BaseType != typeof(object)));
        if (late.Length > 0) result.Append("        private void __Start() { ").Append(late).Append(" }\n");
        var constructors = methods.Where(static item => item.IsConstructor && !item.IsStatic).ToArray();
        foreach (var item in constructors) result.Append(Constructor(type, item, home, late.Length > 0));
        if (constructors.Length == 0)
        {
            if (!Parents(type).SelectMany(ConstructorsOf).Any(static item => item.Length == 0)) Block(syntax, PowerShellDynamicBlockerKind.Syntax, "base class without a default constructor");
            result.Append($"        public @{syntax.Name}() {{ {(late.Length > 0 ? "__Start();" : "")} }}\n");
        }
        if (methods.FirstOrDefault(static item => item.IsConstructor && item.IsStatic) is { } starting) shared.Append($" {Helper}Classes.Run({home}, null, {Code}{Member(starting)});");
        if (shared.Length > 0) result.Append($"        static @{syntax.Name}() {{{shared} }}\n");
        foreach (var method in methods.Where(static item => !item.IsConstructor)) result.Append(MethodOf(type, method, home));
        if (!methods.Any(static item => item is { Name: "ToString", Parameters.Count: 0 }) && FindVirtual(type, "ToString", System.Array.Empty<string>()) is { Own: null, Declaring: var from } && from == typeof(object))
            result.Append($"        public override string ToString() => {Quote(syntax.Name)};\n");
        return result.ToString();
    }

    private string Property(PropertyMemberAst property, string home, StringBuilder late, StringBuilder shared, bool derived)
    {
        var type = property.PropertyType is { } given ? Written(given.TypeName, given) : "object";
        var checks = new List<string>();
        foreach (var attribute in property.Attributes.OfType<AttributeAst>()) if (Check(attribute) is { } check) checks.Add(check); else Block(attribute, PowerShellDynamicBlockerKind.Syntax, "[" + attribute.TypeName.Name + "] on a property");
        var hidden = property.IsHidden ? $"[{Helper}Hidden] " : "";
        var level = property.IsStatic ? "static " : "";
        string? initial = null;
        if (property.InitialValue is { } value)
        {
            var body = Member(frame => $"return {Expression(value, frame)};\n");
            var uses = !property.IsStatic && value.Find(static node => node is VariableExpressionAst { VariablePath.UserPath: var name } && name.Equals("this", StringComparison.OrdinalIgnoreCase), true) is not null;
            initial = $"{Helper}Classes.Get<{type}>({home}, {(uses ? "this" : "null")}, {Code}{body})";
            if (property.IsStatic) { shared.Append($" @{property.Name} = {initial};"); initial = null; }
            else if (uses && derived) { Block(value, PowerShellDynamicBlockerKind.Syntax, "initial value that uses $this", "PowerShell works out this value before the base class is set up, which C# does not allow. Set the property in a constructor instead."); initial = null; }
            // The properties after one that uses the object wait with it, as PowerShell sets them in the order of the class.
            else if (uses || late.Length > 0) { late.Append($"@{property.Name} = {initial}; "); initial = null; }
        }
        if (checks.Count == 0) return $"        {hidden}public {level}{type} @{property.Name} {{ get; set; }}{(initial is null ? "" : " = " + initial + ";")}\n";
        var test = Name("V");
        _methods.Append($"\n    internal static void {test}(Scope s, string n, object? v) {{ {string.Join(" ", checks)} }}\n");
        return $"        private {level}{type} __{property.Name}{(initial is null ? "" : $" = {Helper}Classes.Checked({initial}, v => {Code}{test}({home}, \"\", v))")};\n        {hidden}public {level}{type} @{property.Name} {{ get => __{property.Name}; set {{ {Code}{test}({home}, \"\", value); __{property.Name} = value; }} }}\n";
    }

    private string Written(ITypeName name, Ast node) { var type = TypeOf(name, node); return type.Substring(7, type.Length - 8); }

    private string[] ParameterTypes(FunctionMemberAst method)
        => method.Parameters.Select(item => item.Attributes.OfType<TypeConstraintAst>().FirstOrDefault() is { } type ? Written(type.TypeName, type) : "object").ToArray();

    private (string Declared, string Passed) Signature(FunctionMemberAst method)
    {
        var types = ParameterTypes(method);
        foreach (var item in method.Parameters)
        {
            if (item.DefaultValue is not null) Block(item, PowerShellDynamicBlockerKind.Syntax, "default value of a method's parameter");
            foreach (var attribute in item.Attributes.OfType<AttributeAst>()) Block(attribute, PowerShellDynamicBlockerKind.Syntax, "[" + attribute.TypeName.Name + "] on a method's parameter");
        }
        return (string.Join(", ", types.Select(static (type, index) => $"{type} p{index}")),
            string.Concat(method.Parameters.Select((item, index) => $", new {Helper}Classes.Argument({Quote(item.Name.VariablePath.UserPath)}, {(types[index] == "object" ? "null" : $"typeof({types[index]})")}, p{index})")));
    }

    /// <summary>Compiles the code of a method or constructor. The call of a base constructor, which comes first, is left to C#.</summary>
    private string Member(FunctionMemberAst method)
    {
        var statements = method.Body.EndBlock?.Statements.Where(static item => BaseCall(item) is null).ToArray() ?? System.Array.Empty<StatementAst>();
        foreach (var trap in method.Body.EndBlock?.Traps ?? Enumerable.Empty<TrapStatementAst>()) Block(trap, PowerShellDynamicBlockerKind.Syntax, "trap");
        return Member(frame => Statements(statements, frame, "o"));
    }

    private string Member(Func<Frame, string> write)
    {
        var frame = new Frame { Member = true };
        var name = Name("M");
        var body = Leavable(write(frame), frame.Place, "o", member: true);
        _methods.Append("\n    internal static object? ").Append(name).Append("(Scope s, Out o)\n    {\n        var h = s.Script;\n");
        foreach (var cell in frame.Cells) _methods.Append("        var ").Append(cell.Value).Append(" = s.Cell(").Append(Quote(cell.Key)).Append(");\n");
        _methods.Append(body).Append("        return null;\n    }\n");
        return name;
    }

    private static BaseCtorInvokeMemberExpressionAst? BaseCall(StatementAst statement)
        => statement is CommandExpressionAst { Expression: BaseCtorInvokeMemberExpressionAst direct } ? direct : Pure(statement) as BaseCtorInvokeMemberExpressionAst;

    private string Constructor(OwnedType type, FunctionMemberAst method, string home, bool late)
    {
        var (declared, passed) = Signature(method);
        var given = method.Body.EndBlock?.Statements.Select(BaseCall).FirstOrDefault(static item => item is not null)?.Arguments?.ToArray() ?? System.Array.Empty<ExpressionAst>();
        var known = Parents(type).Take(1).SelectMany(ConstructorsOf).Where(item => item.Length == given.Length).ToArray();
        if (known.Length > 1)
        {
            var types = given.Select(item => Known(item, method)).ToArray();
            known = known.Where(item => item.Zip(types, static (wanted, have) => have is null || have == wanted).All(static fits => fits)).ToArray();
        }
        if (known.Length != 1) { Block(method, PowerShellDynamicBlockerKind.Syntax, "base constructor", $"Which constructor of the base class [{type.Name}] calls is not clear. Give the arguments types that match one of them."); return ""; }
        var arguments = given.Select((item, index) => $"{Helper}Classes.Get<{known[0][index]}>({home}, null, {Code}{Member(frame => $"return {Expression(item, frame)};\n")}{passed})");
        return $"        public @{type.Name}({declared}) : base({string.Join(", ", arguments)}) {{ {(late ? "__Start(); " : "")}{Helper}Classes.Run({home}, this, {Code}{Member(method)}{passed}); }}\n";
    }

    /// <summary>The type of an argument, when it shows without running the script.</summary>
    private string? Known(ExpressionAst argument, FunctionMemberAst method) => argument switch
    {
        ConvertExpressionAst typed => Written(typed.Type.TypeName, typed),
        StringConstantExpressionAst or ExpandableStringExpressionAst => "string",
        ConstantExpressionAst constant => PowerShellCSharpSymbolRenderer.TypeName(constant.StaticType),
        VariableExpressionAst variable when method.Parameters.Select(static (item, index) => (item, index)).FirstOrDefault(pair => pair.item.Name.VariablePath.UserPath.Equals(variable.VariablePath.UserPath, StringComparison.OrdinalIgnoreCase)) is { item: not null } found
            => ParameterTypes(method)[found.index] is var type && type != "object" ? type : null,
        _ => null
    };

    private string MethodOf(OwnedType type, FunctionMemberAst method, string home)
    {
        var (declared, passed) = Signature(method);
        var result = method.ReturnType is { } given ? Written(given.TypeName, given) : "void";
        var nothing = result is "void" or "global::System.Void";
        if (nothing) result = "void";
        var body = $"{home}, {(method.IsStatic ? "null" : "this")}, {Code}{Member(method)}{passed}";
        var replaced = method.IsStatic ? null : FindVirtual(type, method.Name, ParameterTypes(method));
        var level = method.IsStatic ? "static" : replaced is { } found && found.Result == result ? "override" : replaced is null ? "virtual" : "new virtual";
        return $"        public {level} {result} @{method.Name}({declared}) => {Helper}Classes.{(nothing ? "Run" : $"Get<{result}>")}({body});\n";
    }

    /// <summary>The class itself is not part of the list. Its own base classes come first, then the .NET one.</summary>
    private IEnumerable<object> Parents(OwnedType type)
    {
        var current = type;
        while (current.Base is { } own) { Relate(own); yield return own; current = own; }
        yield return current.BaseType ?? typeof(object);
    }

    /// <summary>A class can be compiled before its base class, whose own base is then not known yet.</summary>
    private void Relate(OwnedType type)
    {
        if (type.Members.Length > 0 || type.Base is not null || type.BaseType is not null) return;
        foreach (var item in type.Syntax.BaseTypes)
            if (type.Unit.Types.TryGetValue(item.TypeName.FullName, out var own)) type.Base = own;
            else if (_types.Find(item.TypeName) is { IsInterface: false } known) type.BaseType = known;
    }

    private IEnumerable<string[]> ConstructorsOf(object parent)
    {
        if (parent is Type known) return known.GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance).Where(static item => item.IsPublic || item.IsFamily)
            .Where(static item => item.GetParameters().All(static part => !part.ParameterType.IsByRef && !part.ParameterType.IsPointer)).Select(static item => item.GetParameters().Select(static part => PowerShellCSharpSymbolRenderer.TypeName(part.ParameterType)).ToArray());
        var own = ((OwnedType)parent).Syntax.Members.OfType<FunctionMemberAst>().Where(static item => item.IsConstructor && !item.IsStatic).ToArray();
        return own.Length == 0 ? new[] { System.Array.Empty<string>() } : own.Select(ParameterTypes);
    }

    /// <summary>The method of a base class that a method with this name and these parameters replaces.</summary>
    private (string Result, OwnedType? Own, Type? Declaring)? FindVirtual(OwnedType type, string name, string[] parameters)
    {
        foreach (var parent in Parents(type))
            if (parent is OwnedType own)
            {
                if (own.Syntax.Members.OfType<FunctionMemberAst>().FirstOrDefault(item => !item.IsStatic && !item.IsConstructor && item.Name == name && ParameterTypes(item).SequenceEqual(parameters)) is { } found)
                    return (found.ReturnType is { } result && !result.TypeName.FullName.Equals("void", StringComparison.OrdinalIgnoreCase) ? Written(result.TypeName, result) : "void", own, null);
            }
            else if (((Type)parent).GetMethods().FirstOrDefault(item => item is { IsVirtual: true, IsFinal: false } && item.Name == name && item.GetParameters().Select(static part => PowerShellCSharpSymbolRenderer.TypeName(part.ParameterType)).SequenceEqual(parameters)) is { } known)
                return (known.ReturnType == typeof(void) ? "void" : PowerShellCSharpSymbolRenderer.TypeName(known.ReturnType), null, known.DeclaringType);
        return null;
    }

    /// <summary>C# reports a missing method of an interface only when it builds the program, so this looks first.</summary>
    private void CheckInterface(TypeDefinitionAst syntax, TypeConstraintAst item, Type contract)
    {
        foreach (var needed in contract.GetInterfaces().Append(contract).SelectMany(static part => part.GetMethods()).Where(static method => method.IsAbstract))
        {
            var property = needed.IsSpecialName && needed.Name.IndexOf('_') is > 0 and var split ? needed.Name.Substring(split + 1) : null;
            if (property is not null ? syntax.Members.OfType<PropertyMemberAst>().Any(member => member.Name == property) : syntax.Members.OfType<FunctionMemberAst>().Any(member => member.Name == needed.Name && member.Parameters.Count == needed.GetParameters().Length)) continue;
            Block(item, PowerShellDynamicBlockerKind.Syntax, "interface [" + item.TypeName.FullName + "]", $"The class [{syntax.Name}] has no member '{property ?? needed.Name}' with the parameters that [{item.TypeName.FullName}] needs.");
            return;
        }
    }

    /// <summary>([Base]$this).Method() runs the method of the base class, also when the class replaces it.</summary>
    private string? BaseMethod(InvokeMemberExpressionAst call, Frame frame)
    {
        if (_class is not { } type || call.Static || call.Member is not StringConstantExpressionAst { Value: var name } || call.Expression is not ParenExpressionAst { Pipeline: PipelineAst inside } ||
            Pure(inside) is not ConvertExpressionAst { Child: VariableExpressionAst { VariablePath.UserPath: var self } } cast || !self.Equals("this", StringComparison.OrdinalIgnoreCase)) return null;
        var wanted = Written(cast.Type.TypeName, cast);
        if (wanted == type.Written) return null;
        var parents = Parents(type).ToArray();
        var from = System.Array.FindIndex(parents, item => (item is OwnedType own ? own.Written : PowerShellCSharpSymbolRenderer.TypeName((Type)item)) == wanted);
        if (from < 0 && wanted != "object") return null;
        var count = call.Arguments?.Count ?? 0;
        (string Result, string[] Parameters)[] In(object parent) => parent is OwnedType own
            ? own.Syntax.Members.OfType<FunctionMemberAst>().Where(item => !item.IsStatic && !item.IsConstructor && item.Name.Equals(name, StringComparison.OrdinalIgnoreCase) && item.Parameters.Count == count)
                .Select(item => (item.ReturnType is { } result && !result.TypeName.FullName.Equals("void", StringComparison.OrdinalIgnoreCase) ? "@" + item.Name : "void @" + item.Name, ParameterTypes(item))).ToArray()
            : ((Type)parent).GetMethods().Where(item => !item.IsStatic && !item.IsAbstract && item.Name.Equals(name, StringComparison.OrdinalIgnoreCase) && item.GetParameters().Length == count)
                .Select(static item => (item.ReturnType == typeof(void) ? "void @" + item.Name : "@" + item.Name, item.GetParameters().Select(static part => PowerShellCSharpSymbolRenderer.TypeName(part.ParameterType)).ToArray())).ToArray();
        var first = System.Array.FindIndex(parents, item => In(item).Length > 0);
        // C# reaches the nearest base class only.
        if (first < 0 || from < 0 || first < from || In(parents[first]) is not { Length: 1 } only) return Block(call, PowerShellDynamicBlockerKind.Syntax, "call of a base method", $"The method '{name}' of the base class cannot be called here. Only one that the nearest base class has, without other versions, is supported.");
        var bridge = Name("__Base");
        var arguments = string.Join(", ", only[0].Parameters.Select(static (part, index) => $"{Helper}Classes.To<{part}>(a[{index}])"));
        var nothing = only[0].Result.StartsWith("void ", StringComparison.Ordinal);
        type.Bridges.Append($"        internal object? {bridge}(params object?[] a) {{ {(nothing ? "" : "return ")}base.{only[0].Result.Replace("void ", "")}({arguments});{(nothing ? $" return {Helper}PsNothing.Value;" : "")} }}\n");
        return $"(({type.Written}){Read("this", frame)}!).{bridge}(new object?[] {{ {string.Join(", ", (call.Arguments ?? Enumerable.Empty<ExpressionAst>()).Select(item => Expression(item, frame)))} }})";
    }
}
