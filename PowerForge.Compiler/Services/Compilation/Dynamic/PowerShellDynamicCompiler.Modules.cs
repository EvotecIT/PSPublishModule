using System.Collections;
using System.Management.Automation;
using System.Management.Automation.Language;
using PowerForge.Generated.Dynamic;

namespace PowerForge;

/// <summary>Script modules that a script imports. Their source is compiled into the executable, limited to the functions the script can reach.</summary>
internal sealed partial class PowerShellDynamicCompiler
{
    /// <summary>The script, or one module: code that shares $script: variables and private functions.</summary>
    private sealed class Unit(string name, string path)
    {
        internal string Name { get; } = name;
        internal string Path { get; } = path;
        internal string Version { get; set; } = "0.0";
        internal string Field { get; set; } = "";
        /// <summary>The field that holds the scope its classes run in.</summary>
        internal string Home => Field.Length == 0 ? "home" : Field + "Home";
        /// <summary>The classes and enumerations it can name.</summary>
        internal Dictionary<string, OwnedType> Types { get; } = new(StringComparer.OrdinalIgnoreCase);
        internal string Setup { get; set; } = "null";
        internal bool Strict { get; set; }
        /// <summary>Functions defined at the top of a module, which are compiled only when something calls them.</summary>
        internal Dictionary<string, FunctionDefinitionAst> Functions { get; } = new(StringComparer.OrdinalIgnoreCase);
        /// <summary>Functions that the surrounding code defines while it runs.</summary>
        internal HashSet<string> Inner { get; } = new(StringComparer.OrdinalIgnoreCase);
        internal Dictionary<string, string> Aliases { get; } = new(StringComparer.OrdinalIgnoreCase);
        internal Dictionary<string, List<Unit>> Imported { get; } = new(StringComparer.OrdinalIgnoreCase);
        internal List<StatementAst> Statements { get; } = new();
        internal List<Unit> Requires { get; } = new();
        internal HashSet<string> Exports { get; } = new(StringComparer.OrdinalIgnoreCase);
        /// <summary>Aliases that the module gives to everyone, whether it exports them or not.</summary>
        internal HashSet<string> Shared { get; } = new(StringComparer.OrdinalIgnoreCase);
        internal Dictionary<string, string?> Needed { get; } = new(StringComparer.OrdinalIgnoreCase);
        internal bool Contains(string item) => Inner.Contains(item) || Functions.ContainsKey(item) || Aliases.ContainsKey(item) || Imported.ContainsKey(item);
    }

    /// <summary>What Export-ModuleMember asked for. Without it, a module exports its functions and aliases.</summary>
    private sealed class Exported
    {
        internal bool Given { get; set; }
        internal List<string> Functions { get; } = new();
        internal List<string> Aliases { get; } = new();
        internal List<string> Variables { get; } = new();
    }

    private readonly Dictionary<string, Unit> _modules = new(StringComparer.Ordinal);
    private readonly Dictionary<CommandAst, List<Unit>> _imports = new();
    private readonly Queue<(Unit Unit, string? Function)> _pending = new();
    private Unit _script = null!;
    private Unit _unit = null!;

    private bool Calls(string name) => _unit.Contains(name) || _script.Contains(name);

    /// <summary>Marks a function as called, so that it is compiled if a module defines it.</summary>
    private void Demand(string name)
    {
        Demand(_unit, name);
        if (_unit != _script) Demand(_script, name);
    }

    private void Demand(Unit unit, string name)
    {
        if (unit.Imported.TryGetValue(name, out var modules)) foreach (var module in modules) Demand(module, name);
        if (unit.Needed.ContainsKey(name)) return;
        if (unit.Aliases.TryGetValue(name, out var target))
        {
            unit.Needed[name] = null;
            Demand(unit, target);
            // An alias for something the runtime does not have would only fail while the program runs.
            if (!unit.Contains(target) && !Resolves(target))
                _blockers.Add(new(PowerShellDynamicBlockerKind.Command, name, $"The alias '{name}' stands for '{target}', which is not available without PowerShell.", 1, Path.GetFileName(unit.Path)));
        }
        else if (unit.Functions.ContainsKey(name)) { unit.Needed[name] = null; _pending.Enqueue((unit, name)); }
    }

    /// <summary>Compiles module code until nothing new is called, and returns the declarations of the modules.</summary>
    private string Modules()
    {
        var strict = _strict;
        while (_pending.Count + _pendingTypes.Count > 0)
        {
            if (_pendingTypes.Count > 0)
            {
                _strict = strict;
                CompileType(_pendingTypes.Dequeue());
                continue;
            }
            var (unit, function) = _pending.Dequeue();
            _unit = unit;
            _strict = unit.Strict;
            if (function is null) unit.Setup = Method(frame => Statements(unit.Statements, frame, "o"));
            else
            {
                Imports(unit.Functions[function]);
                unit.Needed[function] = Function(unit.Functions[function]);
            }
        }
        _unit = _script;
        _strict = strict;
        return string.Concat(_modules.Values.Reverse().Select(unit => $"    private static readonly PsModule {unit.Field} = new({Quote(unit.Name)}, static s => {{ var h = s.Script; {unit.Home} = s; " +
            string.Concat(unit.Needed.Values.Where(static item => item is not null).Select(static item => item + " ")) +
            string.Concat(unit.Needed.Where(item => item.Value is null).Select(item => $"s.Alias({Quote(item.Key)}, {Quote(unit.Aliases[item.Key])}); ")) + $"}}, {unit.Setup}, " +
            $"{Names(unit.Exports.Where(unit.Needed.ContainsKey))}, {Names(unit.Exports.Where(item => !unit.Needed.ContainsKey(item)))}, () => new PsModule[] {{ {string.Join(", ", unit.Requires.Select(static item => item.Field))} }});\n"));
    }

    private static string Names(IEnumerable<string> names) => "new string[] { " + string.Join(", ", names.Select(Quote)) + " }";

    /// <summary>Loads the modules that the code imports, so that calls to their functions are known before it is compiled.</summary>
    private void Imports(Ast code)
    {
        foreach (var command in code.FindAll(static node => node is CommandAst command && Unqualified(command.GetCommandName())?.ToLowerInvariant() is "import-module" or "ipmo", true).Cast<CommandAst>())
        {
            if (_imports.ContainsKey(command) || ImportsNothing(command) || ModuleNames(command) is not { } names) continue;
            var units = new List<Unit>();
            foreach (var name in names)
            {
                if (SilentModules.Contains(name)) continue;
                if ((ModuleFolder(name, command) is { } folder ? FindModule(name, folder) : null) is not { } file) { Block(command, PowerShellDynamicBlockerKind.Command, "Import-Module", $"The module '{name}' was not found, so its commands cannot be compiled."); continue; }
                if (LoadModule(file, command) is not { } unit) continue;
                units.Add(unit);
                Expose(_unit, unit);
            }
            _imports[command] = units;
        }
    }

    private static void Expose(Unit into, Unit module)
    {
        foreach (var name in module.Exports)
        {
            if (!into.Imported.TryGetValue(name, out var known)) into.Imported[name] = known = new();
            if (!known.Contains(module)) known.Add(module);
        }
    }

    private string Import(CommandAst command)
    {
        // Imports reported why when it could not load a module.
        if (!_imports.TryGetValue(command, out var units)) return "null";
        var force = command.CommandElements.OfType<CommandParameterAst>().Any(static item => item.ParameterName.Equals("Force", StringComparison.OrdinalIgnoreCase));
        return $"new ImportStage(s, {(force ? "true" : "false")}, () => new PsModule[] {{ {string.Join(", ", units.Select(static item => item.Field))} }})";
    }

    /// <summary>The modules a command names, or null after reporting that they are not known until the script runs.</summary>
    private List<string>? ModuleNames(CommandAst command)
    {
        CommandElementAst? module = null;
        for (var index = 1; index < command.CommandElements.Count; index++)
        {
            var element = command.CommandElements[index];
            if (element is not CommandParameterAst parameter) { module ??= element; continue; }
            switch (parameter.ParameterName.ToLowerInvariant())
            {
                case "name": module = parameter.Argument ?? command.CommandElements.ElementAtOrDefault(++index); break;
                case "force" or "global" or "disablenamechecking": break;
                case "erroraction" or "ea" or "warningaction" or "wa": if (parameter.Argument is null) index++; break;
                default: Block(parameter, PowerShellDynamicBlockerKind.Command, "Import-Module -" + parameter.ParameterName); return null;
            }
        }
        var items = module is ArrayLiteralAst list ? list.Elements.Cast<Ast>().ToList() : module is null ? new List<Ast>() : new List<Ast> { module };
        var names = items.Select(item => Text(item, FolderOf(command))).ToList();
        if (names.Count > 0 && names.All(static item => !string.IsNullOrEmpty(item))) return names!;
        Block(command, PowerShellDynamicBlockerKind.Command, "Import-Module", "The module to import must be known when the script is compiled: a name, or a path built from $PSScriptRoot.");
        return null;
    }

    private static string FolderOf(Ast node) => Path.GetDirectoryName(Path.GetFullPath(node.Extent.File ?? "."))!;

    /// <summary>
    /// Finds a module as PowerShell does. PowerShell resolves relative paths from the current folder, which is usually the
    /// script's folder or one above it, so the nearest match among those is used.
    /// </summary>
    private string? FindModule(string name, string folder, Func<Version?, bool>? accepts = null)
    {
        static string? In(string place, string leaf) => new[] { ".psd1", ".psm1", ".dll" }.Select(ending => Path.Combine(place, leaf + ending)).FirstOrDefault(File.Exists);
        if (name.IndexOfAny(new[] { '/', '\\' }) >= 0)
        {
            for (var start = folder; start is not null; start = Path.IsPathRooted(name) ? null : Path.GetDirectoryName(start))
            {
                var path = Path.GetFullPath(Path.Combine(start, name.Replace('\\', Path.DirectorySeparatorChar)));
                if (File.Exists(path)) return path;
                if (Directory.Exists(path) && In(path, Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar))) is { } inside) return inside;
            }
            return null;
        }
        var places = ModulePlaces();
        foreach (var place in places.Select(place => Path.Combine(place, name)).Where(Directory.Exists))
        {
            var versions = Directory.GetDirectories(place).Select(static item => (Folder: item, Version: Version.TryParse(Path.GetFileName(item), out var version) ? version : null)).Where(item => item.Version is not null && accepts?.Invoke(item.Version) != false).OrderByDescending(static item => item.Version);
            if (versions.Select(item => In(item.Folder, name)).FirstOrDefault(static item => item is not null) is { } found) return found;
            if (In(place, name) is { } direct && (accepts is null || accepts(Version.TryParse($"{ReadManifest(direct)?["ModuleVersion"]}", out var own) ? own : new Version(0, 0)))) return direct;
        }
        return null;
    }

    /// <summary>The folders PowerShell searches, also when the compiler isn't started from PowerShell.</summary>
    private IEnumerable<string> ModulePlaces()
    {
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var programs = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var given = (Environment.GetEnvironmentVariable("PSModulePath") ?? "").Split(new[] { Path.PathSeparator }, StringSplitOptions.RemoveEmptyEntries).Select(Trim).Where(place => !_windows || !IsForSeven(place)).ToArray();
        var own = (_windows ? new[] { Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "WindowsPowerShell", "Modules"), Path.Combine(programs, "WindowsPowerShell", "Modules"), Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "Modules") }
            : OperatingSystem.IsWindows() ? new[] { Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "PowerShell", "Modules"), Path.Combine(programs, "PowerShell", "Modules"), Path.Combine(programs, "PowerShell", "7", "Modules") }
            : new[] { Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "powershell", "Modules"), "/usr/local/share/powershell/Modules", "/opt/microsoft/powershell/7/Modules", "/usr/local/microsoft/powershell/7/Modules" }).Select(Trim).ToArray();
        static bool IsForSeven(string place) => place.Contains(@"\PowerShell\Modules", StringComparison.OrdinalIgnoreCase) || place.Contains(@"\PowerShell\7", StringComparison.OrdinalIgnoreCase);
        static string Trim(string place) => place.TrimEnd('/', '\\');
        // PowerShell puts its own folders first when it starts, so in a PowerShell session they are already in the variable.
        return (given.Contains(own[0], StringComparer.OrdinalIgnoreCase) ? given.Concat(own) : own.Concat(given)).Distinct(StringComparer.OrdinalIgnoreCase)
            // Windows has older copies of modules that also come with PowerShell, such as Microsoft.PowerShell.Archive.
            .OrderBy(place => windows.Length > 0 && place.StartsWith(windows, StringComparison.OrdinalIgnoreCase));
    }

    private Unit? LoadModule(string file, Ast source)
    {
        if (_modules.TryGetValue(Actual(file), out var known)) return known;
        Unit? Refuse(string reason)
        {
            Block(source, PowerShellDynamicBlockerKind.Command, "Import-Module", $"The module '{Path.GetFileNameWithoutExtension(file)}' {reason}");
            _blockers[_blockers.Count - 1] = _blockers[_blockers.Count - 1] with { NeedsPowerShell = true };
            return null;
        }
        var root = file;
        var manifest = new Hashtable(StringComparer.OrdinalIgnoreCase);
        if (file.EndsWith(".psd1", StringComparison.OrdinalIgnoreCase))
        {
            try { manifest = (Hashtable)Parser.ParseFile(file, out _, out _).Find(static node => node is HashtableAst, true).SafeGetValue(); }
            catch (Exception error) when (error is InvalidOperationException or NullReferenceException or IOException) { return Refuse("has a manifest that cannot be read."); }
        }
        string[] List(string key) => manifest[key] is { } value ? (value as IEnumerable is { } many and not string and not IDictionary ? many.Cast<object>() : new[] { value }).Select(static item => $"{item}").Where(static item => item.Length > 0).ToArray() : System.Array.Empty<string>();
        if (file.EndsWith(".psd1", StringComparison.OrdinalIgnoreCase))
        {
            var main = $"{manifest["RootModule"] ?? manifest["ModuleToProcess"]}";
            if (main.Length == 0) return Refuse("has no root module.");
            root = Path.Combine(Path.GetDirectoryName(file)!, main.Replace('\\', Path.DirectorySeparatorChar));
            if (Path.GetExtension(root).Length == 0 && File.Exists(root + ".psm1")) root += ".psm1";
        }
        if (!root.EndsWith(".psm1", StringComparison.OrdinalIgnoreCase)) return Refuse("is a binary module, which needs PowerShell.");
        // The root script of a binary module only loads its library.
        if (List("CmdletsToExport").Any(static item => item != "*")) return Refuse("is a binary module, which needs PowerShell.");
        foreach (var key in new[] { "NestedModules", "ScriptsToProcess", "TypesToProcess", "FormatsToProcess", "DefaultCommandPrefix" })
            if (List(key).Length > 0) return Refuse($"uses {key}, which is not supported in a script compiled without PowerShell.");
        if (!File.Exists(root)) return Refuse("has no root module file.");

        var unit = new Unit(Path.GetFileNameWithoutExtension(file), file) { Version = $"{manifest["ModuleVersion"] ?? "0.0"}", Field = "module" + _modules.Count };
        _modules[Actual(file)] = unit;
        // Commands of a required module that is missing or binary are reported where they are called.
        foreach (var item in manifest["RequiredModules"] is IEnumerable required and not string and not IDictionary ? required.Cast<object?>() : new[] { manifest["RequiredModules"] })
        {
            var limits = item as IDictionary;
            var needed = limits is null ? $"{item}" : $"{limits["ModuleName"]}";
            Version? Limit(string key) => Version.TryParse($"{limits?[key]}".Replace("*", "65535"), out var version) ? version : null;
            if (needed.Length == 0 || SilentModules.Contains(needed)) continue;
            if (FindModule(needed, Path.GetDirectoryName(file)!, limits is null ? null : version => Fits(version, Limit("ModuleVersion"), Limit("MaximumVersion"), Limit("RequiredVersion"))) is not { } path || Manifest(path) is not true) continue;
            if (LoadModule(path, source) is not { } other) continue;
            unit.Requires.Add(other);
            Expose(_script, other);
        }
        var exported = new Exported();
        Collect(unit, root, exported);
        string[] Allowed(string key) => !manifest.ContainsKey(key) ? new[] { "*" } : manifest[key] is string one ? new[] { one } : manifest[key] is IEnumerable many ? many.Cast<object>().Select(static item => $"{item}").ToArray() : System.Array.Empty<string>();
        bool Matches(IEnumerable<string> patterns, string name) => patterns.Any(pattern => new WildcardPattern(pattern, WildcardOptions.IgnoreCase).IsMatch(name));
        var (functions, aliases) = (Allowed("FunctionsToExport"), Allowed("AliasesToExport"));
        foreach (var name in unit.Functions.Keys) if ((!exported.Given || Matches(exported.Functions, name)) && Matches(functions, name)) unit.Exports.Add(name);
        foreach (var name in unit.Aliases.Keys) if ((!exported.Given || Matches(exported.Aliases, name)) && Matches(aliases, name)) unit.Exports.Add(name);
        unit.Exports.UnionWith(unit.Shared);
        if (exported.Variables.Count > 0 && Allowed("VariablesToExport").Length > 0) Block(source, PowerShellDynamicBlockerKind.Command, "Import-Module", $"The module '{unit.Name}' exports variables, which is not supported in a script compiled without PowerShell.");

        var before = _unit;
        _unit = unit;
        foreach (var statement in unit.Statements) Imports(statement);
        _unit = before;
        _pending.Enqueue((unit, null));
        return unit;
    }

    /// <summary>True when a module can be compiled at all, judged by its files.</summary>
    private static bool? Manifest(string path)
    {
        if (!path.EndsWith(".psd1", StringComparison.OrdinalIgnoreCase)) return path.EndsWith(".psm1", StringComparison.OrdinalIgnoreCase);
        try { return Parser.ParseFile(path, out _, out _).Find(static node => node is HashtableAst, true)?.SafeGetValue() is Hashtable table && $"{table["RootModule"] ?? table["ModuleToProcess"]}".EndsWith(".psm1", StringComparison.OrdinalIgnoreCase); }
        catch (InvalidOperationException) { return false; }
    }

    /// <summary>Reads a module file, following the dot-sourcing that splits a module over several files.</summary>
    private void Collect(Unit unit, string file, Exported exported)
    {
        var syntax = Parser.ParseFile(file, out _, out var errors);
        errors = errors.Where(error => !IsUsing(error, syntax) && !IsLoaded(error, unit)).ToArray();
        foreach (var error in errors) _blockers.Add(new(PowerShellDynamicBlockerKind.Syntax, "ParseError", error.Message, error.Extent.StartLineNumber, Path.GetFileName(file)));
        if (errors.Length > 0) return;
        foreach (var use in syntax.UsingStatements)
            if (use.UsingStatementKind == UsingStatementKind.Namespace) _types.Import(use.Name.Value);
            else if (use.UsingStatementKind != UsingStatementKind.Module || !UseModule(unit, use)) Block(use, PowerShellDynamicBlockerKind.Syntax, "using " + use.UsingStatementKind.ToString().ToLowerInvariant());
        if (syntax.ParamBlock is { Parameters.Count: > 0 }) Block(syntax.ParamBlock, PowerShellDynamicBlockerKind.Syntax, "param in a module");
        foreach (var trap in syntax.EndBlock?.Traps ?? Enumerable.Empty<TrapStatementAst>()) Block(trap, PowerShellDynamicBlockerKind.Syntax, "trap in a module");
        if (MayBeStrict(syntax)) unit.Strict = true;
        _defaults |= MentionsDefaults(syntax);
        var folder = Path.GetDirectoryName(file)!;
        var statements = (syntax.EndBlock?.Statements ?? Enumerable.Empty<StatementAst>()).ToList();
        var sources = new Dictionary<StatementAst, List<string>>();
        var loading = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var statement in statements.Where(static item => item is not FunctionDefinitionAst))
        {
            var files = new List<string>();
            foreach (var dot in statement.FindAll(static node => node is CommandAst { InvocationOperator: TokenKind.Dot }, true).Cast<CommandAst>())
            {
                if (!OnlyLoads(statement, dot) || Sourced(dot, folder) is not { } found) { files = null; break; }
                files!.AddRange(found);
            }
            if (files is null || files.Count == 0 && statement.Find(static node => node is CommandAst { InvocationOperator: TokenKind.Dot }, true) is null) continue;
            sources[statement] = files;
            foreach (var variable in Variables(statement)) loading.Add(variable);
        }
        // Whatever only prepares or checks the loading of these files has nothing left to do.
        for (var grown = sources.Count > 0; grown;)
        {
            grown = false;
            foreach (var statement in statements.Where(item => item is not FunctionDefinitionAst && item.Find(node => node is AssignmentStatementAst { Left: VariableExpressionAst left } && loading.Contains(left.VariablePath.UserPath), true) is not null))
                foreach (var variable in Variables(statement)) grown |= loading.Add(variable);
        }
        foreach (var statement in statements)
        {
            if (sources.TryGetValue(statement, out var files)) { foreach (var source in files) Collect(unit, source, exported); continue; }
            if (statement is FunctionDefinitionAst function)
            {
                var name = FunctionName(function);
                unit.Functions[name] = function;
                foreach (var inner in function.Body.FindAll(static node => node is FunctionDefinitionAst, true).Cast<FunctionDefinitionAst>()) unit.Inner.Add(FunctionName(inner));
                foreach (var alias in (function.Body.ParamBlock?.Attributes ?? Enumerable.Empty<AttributeAst>()).Where(static item => item.TypeName.Name.Equals("Alias", StringComparison.OrdinalIgnoreCase)).SelectMany(static item => item.PositionalArguments).OfType<StringConstantExpressionAst>())
                    unit.Aliases[alias.Value] = name;
                continue;
            }
            // Using one of these types is reported where it happens.
            if (statement is TypeDefinitionAst) { DeclareTypes(unit, statement); continue; }
            var command = statement is PipelineAst { PipelineElements: { Count: 1 } elements } ? elements[0] as CommandAst : null;
            switch (command?.GetCommandName()?.ToLowerInvariant())
            {
                case "add-type": continue;
                case "set-alias" or "new-alias" when Alias(command!) is { } alias:
                    unit.Aliases[alias.Name] = alias.Target;
                    if (alias.Scope.Equals("global", StringComparison.OrdinalIgnoreCase)) unit.Shared.Add(alias.Name);
                    continue;
                case "export-modulemember": Export(command!, exported, folder); continue;
            }
            if (loading.Count > 0 && Variables(statement).Any(loading.Contains)) continue;
            foreach (var inner in statement.FindAll(static node => node is FunctionDefinitionAst, true).Cast<FunctionDefinitionAst>()) unit.Inner.Add(FunctionName(inner));
            unit.Statements.Add(statement);
        }
    }

    /// <summary>True when a statement does nothing but load the file, so that the file can take its place.</summary>
    private static bool OnlyLoads(StatementAst statement, CommandAst dot)
    {
        static bool IsMessage(StatementAst item) => item is PipelineAst { PipelineElements: { Count: 1 } parts } && parts[0] is CommandAst command && command.GetCommandName()?.ToLowerInvariant() is "write-verbose" or "write-debug";
        for (Ast node = dot; node != statement; node = node.Parent)
        {
            if (node.Parent is IfStatementAst choice)
            {
                // The usual question before loading files is whether they are there, which is known now.
                if (choice.Clauses.Count != 1 || choice.ElseClause is not null || choice.Clauses[0].Item2 != node || choice.Clauses[0].Item1 is not PipelineAst { PipelineElements: { Count: 1 } test } || test[0] is not CommandAst check ||
                    !"Test-Path".Equals(check.GetCommandName(), StringComparison.OrdinalIgnoreCase)) return false;
            }
            else if (node.Parent is SwitchStatementAst or WhileStatementAst or DoWhileStatementAst or DoUntilStatementAst or ForStatementAst or PipelineChainAst || node.Parent is TryStatementAst { Finally: not null }) return false;
            var siblings = node.Parent switch { StatementBlockAst block => block.Statements, NamedBlockAst block => block.Statements, _ => null };
            if (siblings?.Any(item => item != node && !IsMessage(item) && item.Find(static inner => inner is CommandAst { InvocationOperator: TokenKind.Dot }, true) is null) == true) return false;
        }
        return true;
    }

    private static IEnumerable<string> Variables(Ast node)
        => node.FindAll(static item => item is VariableExpressionAst, true).Cast<VariableExpressionAst>().Select(static item => item.VariablePath.UserPath)
            .Where(static item => item.ToLowerInvariant() is not ("psscriptroot" or "_" or "null" or "true" or "false" or "psitem" or "error" or "erroractionpreference"));

    /// <summary>The files a dot-sourcing command loads: one fixed path, or each file that a Get-ChildItem lists.</summary>
    private List<string>? Sourced(CommandAst dot, string folder, List<(CommandAst, List<string>)>? listings = null)
    {
        if (dot.CommandElements.Count != 1) return null;
        if (Text(dot.CommandElements[0], folder) is { } path) return File.Exists(path) && path.EndsWith(".ps1", StringComparison.OrdinalIgnoreCase) ? new() { path } : null;
        if (dot.CommandElements[0].Find(static node => node is VariableExpressionAst, true) is not VariableExpressionAst { VariablePath.UserPath: var item }) return null;
        for (var parent = dot.Parent; parent is not null; parent = parent.Parent)
        {
            if (parent is ForEachStatementAst loop && loop.Variable.VariablePath.UserPath.Equals(item, StringComparison.OrdinalIgnoreCase)) return Listed(loop.Condition, folder, listings);
            if (item == "_" && parent is PipelineAst { PipelineElements.Count: > 1 } pipeline) return Listed(pipeline.PipelineElements[0], folder, listings);
        }
        return null;
    }

    /// <summary>Lists the files that Get-ChildItem commands in an expression would return, following variables with one value.</summary>
    private List<string>? Listed(Ast expression, string folder, List<(CommandAst, List<string>)>? listings = null)
    {
        var result = new List<string>();
        foreach (var node in expression.FindAll(static node => node is CommandAst or VariableExpressionAst, true))
        {
            if (node is VariableExpressionAst variable)
            {
                if (variable.Parent is ExpandableStringExpressionAst || variable.VariablePath.UserPath.ToLowerInvariant() is "psscriptroot" or "null") continue;
                if (Assigned(variable) is not { } value || Listed(value, folder, listings) is not { } files) return null;
                result.AddRange(files);
                continue;
            }
            var command = (CommandAst)node;
            if (command.Parent is PipelineAst { PipelineElements.Count: > 1 } && !command.Parent.Parent.Equals(expression.Parent) && expression != command) return null;
            if (command.GetCommandName()?.ToLowerInvariant() is not ("get-childitem" or "gci" or "dir" or "ls")) { if (command.GetCommandName()?.ToLowerInvariant() is "join-path") continue; return null; }
            string? path = null, filter = null;
            var recurse = false;
            for (var index = 1; index < command.CommandElements.Count; index++)
            {
                if (command.CommandElements[index] is not CommandParameterAst parameter) { if (path is null) path = Text(command.CommandElements[index], folder); else filter = Text(command.CommandElements[index], folder); continue; }
                switch (parameter.ParameterName.ToLowerInvariant())
                {
                    case "path" or "literalpath": path = Text(command.CommandElements[++index], folder); break;
                    case "filter" or "include": filter = Text(command.CommandElements[++index], folder); break;
                    case "erroraction" or "ea": index++; break;
                    case "recurse": recurse = true; break;
                    case "file" or "force": break;
                    default: return null;
                }
            }
            if (path is null) return null;
            // PowerShell takes both separators on every system.
            path = path.Replace('\\', Path.DirectorySeparatorChar);
            if (!Path.IsPathRooted(path)) { if (Here(command) is not { } here) return null; path = Path.Combine(here, path); }
            if (filter is null && Path.GetFileName(path).IndexOf('*') >= 0) (path, filter) = (Path.GetDirectoryName(path)!, Path.GetFileName(path));
            if (filter is null || path.IndexOf('*') >= 0 || !filter.EndsWith(".ps1", StringComparison.OrdinalIgnoreCase)) return null;
            var before = result.Count;
            void Add(string place)
            {
                result.AddRange(Directory.GetFiles(place, filter!).OrderBy(static item => item, StringComparer.OrdinalIgnoreCase));
                if (recurse) foreach (var inner in Directory.GetDirectories(place).OrderBy(static item => item, StringComparer.OrdinalIgnoreCase)) Add(inner);
            }
            if (Directory.Exists(path)) Add(path);
            listings?.Add((command, result.Skip(before).ToList()));
        }
        return result;
    }

    /// <summary>The value of a variable that is assigned exactly once, at the top of its file.</summary>
    private static StatementAst? Assigned(VariableExpressionAst variable)
    {
        Ast root = variable;
        while (root.Parent is not null) root = root.Parent;
        var name = variable.VariablePath.UserPath;
        var found = root.FindAll(node => node is ForEachStatementAst loop && loop.Variable.VariablePath.UserPath.Equals(name, StringComparison.OrdinalIgnoreCase) || node is AssignmentStatementAst assignment && assignment.Left.Find(item => item is VariableExpressionAst left && left.VariablePath.UserPath.Equals(name, StringComparison.OrdinalIgnoreCase), true) is not null ||
            node is ParameterAst parameter && parameter.Name.VariablePath.UserPath.Equals(name, StringComparison.OrdinalIgnoreCase), true).ToArray();
        return found.Length == 1 && found[0] is AssignmentStatementAst { Operator: TokenKind.Equals, Left: VariableExpressionAst, Parent: NamedBlockAst { Parent: ScriptBlockAst { Parent: null } } } single && single.Extent.StartOffset < variable.Extent.StartOffset ? single.Right : null;
    }

    /// <summary>Works out a path or name that does not depend on anything only known while the script runs.</summary>
    private static string? Text(Ast? node, string folder)
    {
        switch (node)
        {
            case StringConstantExpressionAst constant: return constant.Value;
            case ExpandableStringExpressionAst text:
                // An escaped dollar sign looks like the start of a variable once it is read.
                if (text.Extent.Text.IndexOf("`$", StringComparison.Ordinal) >= 0) return null;
                var result = new System.Text.StringBuilder();
                var done = 0;
                foreach (var nested in text.NestedExpressions.OrderBy(static item => item.Extent.StartOffset))
                {
                    var at = text.Value.IndexOf(nested.Extent.Text, done, StringComparison.Ordinal);
                    if (at < 0 || Text(nested, folder) is not { } part) return null;
                    result.Append(text.Value, done, at - done).Append(part);
                    done = at + nested.Extent.Text.Length;
                }
                return result.Append(text.Value, done, text.Value.Length - done).ToString();
            case VariableExpressionAst { Splatted: false } variable:
                return variable.VariablePath.UserPath.ToLowerInvariant() switch { "psscriptroot" => folder, "pscommandpath" => variable.Extent.File, _ => Assigned(variable) is { } value ? Text(value, folder) : null };
            // $x = if ($PSScriptRoot) { $PSScriptRoot } else { ... } is a common way to support very old versions.
            case IfStatementAst { Clauses: { Count: > 0 } clauses } when Text(clauses[0].Item1, folder) is { Length: > 0 } && clauses[0].Item2.Statements.Count == 1: return Text(clauses[0].Item2.Statements[0], folder);
            case MemberExpressionAst { Static: false, Member: StringConstantExpressionAst { Value: var last }, Expression: MemberExpressionAst { Static: false, Member: StringConstantExpressionAst { Value: var middle }, Expression: VariableExpressionAst own } } invoked
                when own.VariablePath.UserPath.Equals("MyInvocation", StringComparison.OrdinalIgnoreCase) && middle.Equals("MyCommand", StringComparison.OrdinalIgnoreCase) && (last.ToLowerInvariant() is "path" or "definition" or "source"):
                for (var parent = invoked.Parent; parent is not null; parent = parent.Parent) if (parent is FunctionDefinitionAst or ScriptBlockExpressionAst) return null;
                return invoked.Extent.File;
            case ParenExpressionAst paren: return Text(paren.Pipeline, folder);
            case SubExpressionAst { SubExpression.Statements: { Count: 1 } statements }: return Text(statements[0], folder);
            case PipelineAst { PipelineElements: { Count: 1 } elements }: return Text(elements[0], folder);
            case CommandExpressionAst expression: return Text(expression.Expression, folder);
            case BinaryExpressionAst { Operator: TokenKind.Plus } sum: return Text(sum.Left, folder) is { } left && Text(sum.Right, folder) is { } right ? left + right : null;
            case MemberExpressionAst { Static: false, Member: StringConstantExpressionAst { Value: var member } } property and not InvokeMemberExpressionAst when member.ToLowerInvariant() is "path" or "providerpath" or "fullname" or "parent" or "directory" or "directoryname":
                return Text(property.Expression, folder) is not { } place ? null : member.ToLowerInvariant() is "parent" or "directory" or "directoryname" ? Path.GetDirectoryName(Path.GetFullPath(place)) : place;
            case InvokeMemberExpressionAst { Static: true, Expression: TypeExpressionAst type, Member: StringConstantExpressionAst { Value: var method }, Arguments: { } parts } when type.TypeName.Name.EndsWith("IO.Path", StringComparison.OrdinalIgnoreCase):
                var pieces = parts.Select(part => Text(part, folder)).ToArray();
                if (pieces.Any(static piece => piece is null)) return null;
                return method.ToLowerInvariant() switch { "combine" => Path.Combine(pieces!), "getfullpath" when pieces.Length == 1 && Path.IsPathRooted(pieces[0]!) => Path.GetFullPath(pieces[0]!), _ => null };
            case CommandAst { InvocationOperator: TokenKind.Unknown } command:
                var name = command.GetCommandName()?.ToLowerInvariant();
                if (name is not ("join-path" or "resolve-path" or "split-path" or "get-item" or "convert-path")) return null;
                var values = new List<string>();
                foreach (var element in command.CommandElements.Skip(1))
                {
                    if (element is CommandParameterAst parameter)
                    {
                        if (parameter.Argument is not null || parameter.ParameterName.ToLowerInvariant() is not ("path" or "childpath" or "additionalchildpath" or "parent" or "literalpath")) return null;
                        continue;
                    }
                    if (Text(element, folder) is not { } item) return null;
                    values.Add(item);
                }
                // -ChildPath before -Path would change the order.
                if (values.Count == 0 || command.CommandElements[1] is CommandParameterAst first && first.ParameterName.Equals("ChildPath", StringComparison.OrdinalIgnoreCase)) return null;
                if (name == "join-path") return values.Count > 1 ? values.Aggregate(static (left, right) => left.TrimEnd('/', '\\') + Path.DirectorySeparatorChar + right.TrimStart('/', '\\')) : null;
                return values.Count > 1 ? null : name == "split-path" ? Path.GetDirectoryName(values[0].Replace('\\', Path.DirectorySeparatorChar)) : values[0];
            default: return null;
        }
    }

    /// <summary>What Set-Alias or New-Alias says, or null when a part of it is only known at run time.</summary>
    private static (string Name, string Target, string Scope, bool Force, string? Action)? Alias(CommandAst command)
    {
        string? name = null, target = null, scope = null, action = null;
        var force = false;
        for (var index = 1; index < command.CommandElements.Count; index++)
        {
            if (command.CommandElements[index] is CommandParameterAst parameter)
            {
                var value = parameter.Argument is null && command.CommandElements.ElementAtOrDefault(index + 1) is ConstantExpressionAst given ? $"{given.Value}" : null;
                switch (parameter.ParameterName.ToLowerInvariant())
                {
                    case "name" when value is not null: name = value; index++; break;
                    case "value" when value is not null: target = value; index++; break;
                    case "force": force = true; break;
                    case "scope" when value is not null && (value.ToLowerInvariant() is "global" or "script" or "local" || int.TryParse(value, out var level) && level >= 0): scope = value; index++; break;
                    case "erroraction" or "ea" when value is not null: action = value; index++; break;
                    case "description" or "option" when value is not null: index++; break;
                    default: return null;
                }
            }
            else if (command.CommandElements[index] is not StringConstantExpressionAst constant) return null;
            else if (name is null) name = constant.Value;
            else target = constant.Value;
        }
        return name is null || target is null ? null : (name, target, scope ?? "local", force, action);
    }

    private void Export(CommandAst command, Exported exported, string folder)
    {
        exported.Given = true;
        var list = exported.Functions;
        foreach (var element in command.CommandElements.Skip(1))
        {
            if (element is CommandParameterAst { Argument: null } parameter)
            {
                list = parameter.ParameterName.ToLowerInvariant() switch { "function" => exported.Functions, "alias" => exported.Aliases, "variable" => exported.Variables, _ => new() };
                continue;
            }
            if (Items(element, folder) is not { } names) { Block(element, PowerShellDynamicBlockerKind.Command, "Export-ModuleMember", "The names a module exports must be known when the script is compiled."); return; }
            list.AddRange(names);
        }

        List<string>? Items(Ast node, string folder)
        {
            if (Text(node, folder) is { } one) return new() { one };
            switch (node)
            {
                case MemberExpressionAst { Member: StringConstantExpressionAst { Value: var member } } files when member.Equals("BaseName", StringComparison.OrdinalIgnoreCase):
                    return Listed(files.Expression, folder)?.Select(static file => Path.GetFileNameWithoutExtension(file)!).ToList();
                case ParenExpressionAst { Pipeline: PipelineAst { PipelineElements: { Count: 1 } inner } } when inner[0] is CommandExpressionAst value: return Items(value.Expression, folder);
                case ArrayExpressionAst list: return All(list.SubExpression.Statements.Select(static item => item is PipelineAst { PipelineElements: { Count: 1 } elements } && elements[0] is CommandExpressionAst value ? (Ast)value.Expression : item));
                case ArrayLiteralAst literal: return All(literal.Elements);
                case BinaryExpressionAst { Operator: TokenKind.Plus } sum: return All(new[] { sum.Left, sum.Right });
                case PipelineAst { PipelineElements: { Count: 1 } single } when single[0] is CommandExpressionAst value: return Items(value.Expression, folder);
                case CommandExpressionAst value: return Items(value.Expression, folder);
                // Built modules keep the names in a variable first.
                case VariableExpressionAst { Splatted: false } variable when Assigned(variable) is { } value && !Variables(value).Contains(variable.VariablePath.UserPath, StringComparer.OrdinalIgnoreCase): return Items(value, folder);
                default: return null;
            }
            List<string>? All(IEnumerable<Ast> parts)
            {
                var result = new List<string>();
                foreach (var part in parts) if (Items(part, folder) is { } found) result.AddRange(found); else return null;
                return result;
            }
        }
    }
}
