using System.Management.Automation.Language;
using System.Text;

namespace PowerForge;

/// <summary>Another script file that the script runs or dot-sources.</summary>
/// <param name="Number">Names the variables through which the scripts reach the file, its folder and its path.</param>
/// <param name="Path">Where the file is on this machine.</param>
/// <param name="Source">The file, with its own folder and the files it uses read from those variables.</param>
internal sealed record PowerShellHostedFile(int Number, string Path, string Source)
{
    /// <summary>A using statement loads the file as a module, by its name.</summary>
    internal bool IsModule { get; init; }
}

/// <summary>Script files that a packaged script uses. They stay files, so scopes, return and exit work as they do in PowerShell.</summary>
internal sealed partial class PowerShellDynamicCompiler
{
    private readonly Dictionary<string, int> _fileNumbers = new(StringComparer.Ordinal);
    private readonly List<PowerShellHostedFile> _files = new();

    /// <summary>Settles everything in one file that would otherwise depend on where it is. The script itself has number 0.</summary>
    private string HostSource(ScriptBlockAst syntax, string text, ParseError[] errors, int number)
    {
        foreach (var error in errors.Where(error => !IsWorkflow(error, errors) && !IsUsing(error, syntax))) _blockers.Add(new(PowerShellDynamicBlockerKind.Syntax, "ParseError", error.Message, error.Extent.StartLineNumber, number == 0 ? null : _unit.Path));
        if (_windows && syntax.Find(IsNewSyntax, true) is { } later) Block(later, PowerShellDynamicBlockerKind.Syntax, "syntax", $"Windows PowerShell 5.1 doesn't know this syntax: {later.Extent.Text.Split('\n')[0]}");
        var changes = new List<(IScriptExtent Place, string Text)>();
        var data = HostData(syntax);
        foreach (var use in syntax.UsingStatements) if (HostUsing(use) is { } change) changes.Add(change);
        foreach (var function in syntax.FindAll(static node => node is FunctionDefinitionAst, true).Cast<FunctionDefinitionAst>()) _defined.Add(FunctionName(function));
        foreach (var command in syntax.FindAll(static node => node is CommandAst, true).Cast<CommandAst>())
        {
            var name = command.GetCommandName();
            if (name is not null && !_called.ContainsKey(name)) _called[name] = (command, _unit);
            if (Unqualified(name)?.ToLowerInvariant() is "import-module" or "ipmo") changes.AddRange(HostImport(command));
            else if (Unqualified(name)?.ToLowerInvariant() is "set-alias" or "new-alias" or "sal" or "nal") { if (Alias(command) is { } alias) _defined.Add(alias.Name); }
            else changes.AddRange(HostFiles(command, data.Exists(item => item.Start >= command.CommandElements[0].Extent.StartOffset && item.End <= command.CommandElements[0].Extent.EndOffset)));
        }
        foreach (var variable in syntax.FindAll(static node => node is VariableExpressionAst, true).Cast<VariableExpressionAst>())
        {
            var path = variable.VariablePath.UserPath.ToLowerInvariant();
            if (path is "myinvocation" or "script:myinvocation") { if (OwnPath(variable, number) is { } change) changes.Add(change); }
            else if (path is "psscriptroot" or "pscommandpath" or "using:psscriptroot" or "using:pscommandpath")
            {
                if (variable.Parent is ParameterAst parameter && parameter.Name == variable) { Block(variable, PowerShellDynamicBlockerKind.Syntax, "$" + path, "A parameter cannot have the name of a variable that PowerShell sets."); continue; }
                changes.Add((variable.Extent, "${" + (path.StartsWith("using:", StringComparison.Ordinal) ? "using:env:" : "env:") + (path.EndsWith("root", StringComparison.Ordinal) ? "HostedFolder" : "HostedPath") + number + "}"));
            }
        }
        foreach (var part in syntax.FindAll(static node => node is ExpandableStringExpressionAst or CommandAst, true))
            if (part.Extent.Text.IndexOf("PSScriptRoot", StringComparison.OrdinalIgnoreCase) >= 0 && Text(part, FolderOf(part)) is { } file && Path.GetExtension(file).ToLowerInvariant() is not ("" or ".ps1" or ".psd1" or ".psm1" or ".dll") && File.Exists(file) && Included(file) is null)
                _data.Add(Path.GetRelativePath(Path.GetDirectoryName(_script.Path)!, Path.GetFullPath(file)));

        var source = new StringBuilder();
        var end = 0;
        // A path that is replaced as a whole can contain a variable that would be replaced as well.
        foreach (var (from, to, replacement) in data.Concat(changes.Select(static item => (Start: item.Place.StartOffset, End: item.Place.EndOffset, item.Text))).OrderBy(static item => item.Start).ThenByDescending(static item => item.End))
        {
            if (from < end) continue;
            source.Append(text, end, from - end).Append(replacement);
            end = to;
        }
        return source.Append(text, end, text.Length - end).ToString();
    }

    /// <summary>Microsoft.PowerShell.Core\Start-Job is Start-Job.</summary>
    private static string? Unqualified(string? name)
        => name is not null && (name.StartsWith("Microsoft.PowerShell.", StringComparison.OrdinalIgnoreCase) || name.StartsWith("ThreadJob\\", StringComparison.OrdinalIgnoreCase)) ? name.Substring(name.LastIndexOf('\\') + 1) : name;

    /// <summary>Packages the script files a command runs, and points the command at them.</summary>
    private IEnumerable<(IScriptExtent, string)> HostFiles(CommandAst command, bool included)
    {
        // Invoke-Command and the job commands can take a script file.
        for (var index = 1; index < command.CommandElements.Count && Unqualified(command.GetCommandName())?.ToLowerInvariant() is "invoke-command" or "icm" or "start-job" or "sajb" or "start-threadjob"; index++)
            if (command.CommandElements[index] is CommandParameterAst parameter && parameter.ParameterName.Equals("FilePath", StringComparison.OrdinalIgnoreCase) && (parameter.Argument ?? command.CommandElements.ElementAtOrDefault(index + 1)) is { } given &&
                Text(given, FolderOf(command)) is { } file && IsScript(file) && HostFile(file, command) is { } passed) yield return (given.Extent, passed);

        var target = command.CommandElements[0];
        if (target is ScriptBlockExpressionAst) yield break;
        if ((command.InvocationOperator == TokenKind.Unknown ? command.GetCommandName() : Text(target, FolderOf(command))) is { } name)
        {
            if (IsScript(name) && HostFile(name, command) is { } packaged) yield return (target.Extent, (command.InvocationOperator == TokenKind.Unknown ? "& " : "") + packaged);
            yield break;
        }
        var listings = new List<(CommandAst Command, List<string> Files)>();
        if (command.CommandElements.Count == 1 && Sourced(command, FolderOf(command), listings) is not null)
        {
            foreach (var (listing, files) in listings)
            {
                var items = files.Select(file => HostFile(file, command)).Where(static item => item is not null).ToArray();
                yield return (listing.Extent, items.Length == 0 ? "@()" : "(Get-Item -LiteralPath " + string.Join(", ", items) + ")");
            }
        }
        else if (target is VariableExpressionAst { VariablePath.UserPath: var own } && own.Equals("PSCommandPath", StringComparison.OrdinalIgnoreCase)) Block(command, PowerShellDynamicBlockerKind.Command, "$PSCommandPath", "A packaged script cannot start its own file.");
        else if (command.InvocationOperator == TokenKind.Dot ? !IsBlock(target) : Mentions(target, static node => node is StringConstantExpressionAst text && IsScript(text.Value) || node is ExpandableStringExpressionAst expandable && IsScript(expandable.Value)))
        {
            if (included) yield break;
            if (IsLocal(target)) Block(command, PowerShellDynamicBlockerKind.Command, target.Extent.Text, $"The script file that {target.Extent.Text} names is in the script's own folder, but which one it is must be known when the script is packaged.");
            else LeaveToRunTime(command, $"runs {target.Extent.Text}");
        }
    }

    /// <summary>A place that the environment, the registry or a parameter decides is meant to be on the machine that runs the program.</summary>
    private void LeaveToRunTime(CommandAst command, string what)
        => _notes.Add($"{(_unit == _script ? "Line" : Path.GetFileName(_unit.Path) + " line")} {command.Extent.StartLineNumber} {what}, which is only known at run time, so it isn't included. It must be available where the program runs.");

    private static bool IsLocal(Ast target) => Mentions(target, static node => node is VariableExpressionAst variable && variable.VariablePath.UserPath.ToLowerInvariant() is "psscriptroot" or "pscommandpath" or "myinvocation");

    /// <summary>Whether a dot-sourced expression is a script block, or can be.</summary>
    private static bool IsBlock(Ast target)
        => target.Find(IsBlockType, true) is not null || target is VariableExpressionAst variable && Values(variable).Any(static value => value.Find(IsBlockType, true) is not null || value is AssignmentStatementAst { Right: CommandExpressionAst { Expression: ScriptBlockExpressionAst } or PipelineAst { PipelineElements: { Count: 1 } } } assignment && assignment.Right.Find(static node => node is CommandExpressionAst { Expression: ScriptBlockExpressionAst }, false) is not null);

    /// <summary>What a using statement names is looked up here instead of by the parser, and so are the types from it.</summary>
    private static bool IsUsing(ParseError error, ScriptBlockAst syntax)
        => syntax.UsingStatements.Any(static use => use.UsingStatementKind is UsingStatementKind.Module or UsingStatementKind.Assembly) &&
            (error.ErrorId is "TypeNotFound" || syntax.UsingStatements.Any(use => use.Extent.StartOffset <= error.Extent.StartOffset && use.Extent.EndOffset >= error.Extent.EndOffset));

    private (IScriptExtent, string)? HostUsing(UsingStatementAst use)
    {
        if (use.UsingStatementKind == UsingStatementKind.Assembly && use.Name.Value.IndexOfAny(new[] { '/', '\\' }) >= 0) Block(use, PowerShellDynamicBlockerKind.Syntax, "using assembly", "A library file that 'using assembly' names is not packaged yet.");
        if (use.UsingStatementKind != UsingStatementKind.Module) return null;
        var place = use.Name ?? use.ModuleSpecification.KeyValuePairs.FirstOrDefault(static item => item.Item1.Extent.Text.Trim('\'', '"').Equals("ModuleName", StringComparison.OrdinalIgnoreCase))?.Item2.Find(static node => node is StringConstantExpressionAst, true) as StringConstantExpressionAst;
        Version? Limit(string key) => Version.TryParse(use.ModuleSpecification?.KeyValuePairs.FirstOrDefault(item => item.Item1.Extent.Text.Trim('\'', '"').Equals(key, StringComparison.OrdinalIgnoreCase))?.Item2.Extent.Text.Trim('\'', '"').Replace("*", "65535"), out var version) ? version : null;
        if (place is null || HostModule(place.Value, FolderOf(use), use, version => Fits(version, Limit("ModuleVersion"), Limit("MaximumVersion"), Limit("RequiredVersion"))) is not { } name || name == place.Value) return null;
        // The statement only takes a fixed name or path, so a module that is just a file gets a place among the packaged modules.
        var index = _files.FindIndex(item => name == Variable(item.Number));
        if (index >= 0)
        {
            name = Path.GetFileNameWithoutExtension(_files[index].Path);
            // Both would become the same file among the packaged modules.
            if (_files.Exists(item => item.IsModule && item.Path != _files[index].Path && Path.GetFileNameWithoutExtension(item.Path).Equals(name, StringComparison.OrdinalIgnoreCase)))
            {
                Block(use, PowerShellDynamicBlockerKind.Syntax, "using module", $"The script uses two different modules named '{name}'. Give one of the files another name.");
                return null;
            }
            _files[index] = _files[index] with { IsModule = true };
        }
        return (place.Extent, "'" + name.Replace("'", "''") + "'");
    }

    /// <summary>Workflows exist only in Windows PowerShell, and so do the parallel loops in them.</summary>
    private bool IsWorkflow(ParseError error, ParseError[] all)
    {
        if (error.ErrorId == "WorkflowNotSupportedInPowerShellCore") _legacy.Add("workflow");
        return _windows && (error.ErrorId == "WorkflowNotSupportedInPowerShellCore" || error.ErrorId == "KeywordParameterReservedForFutureUse" && all.Any(static other => other.ErrorId == "WorkflowNotSupportedInPowerShellCore"));
    }

    private static bool IsNewSyntax(Ast node) => node is TernaryExpressionAst or PipelineChainAst or MemberExpressionAst { NullConditional: true } or IndexExpressionAst { NullConditional: true }
        or BinaryExpressionAst { Operator: TokenKind.QuestionQuestion } or AssignmentStatementAst { Operator: TokenKind.QuestionQuestionEquals } or PipelineAst { Background: true } or ScriptBlockAst { CleanBlock: not null };

    /// <summary>Reads a script. One without a mark that isn't UTF-8 was written in the code page of this machine, as Windows PowerShell expects.</summary>
    internal static string ReadScript(string path)
    {
        var data = File.ReadAllBytes(path);
        try { new UTF8Encoding(false, true).GetCharCount(data); }
        catch (DecoderFallbackException) when (data.Length < 2 || (data[0], data[1]) is not ((0xFF, 0xFE) or (0xFE, 0xFF)))
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            return Encoding.GetEncoding(System.Globalization.CultureInfo.CurrentCulture.TextInfo.ANSICodePage).GetString(data);
        }
        catch (DecoderFallbackException) { }
        return File.ReadAllText(path);
    }

    /// <summary>The path with the upper and lower case that the disk has. Only some systems tell files apart by case, so this is what tells whether two paths are the same file.</summary>
    internal static string Actual(string path)
    {
        path = Path.GetFullPath(path);
        var result = Path.GetPathRoot(path)!;
        foreach (var part in path.Substring(result.Length).Split(new[] { Path.DirectorySeparatorChar }, StringSplitOptions.RemoveEmptyEntries))
        {
            string? found = null;
            try
            {
                foreach (var item in Directory.EnumerateFileSystemEntries(result).Select(Path.GetFileName))
                {
                    if (item == part) { found = part; break; }
                    if (part.Equals(item, StringComparison.OrdinalIgnoreCase)) found = item;
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            result = Path.Combine(result, found ?? part);
        }
        return result.Length > 1 && result[1] == ':' ? char.ToUpperInvariant(result[0]) + result.Substring(1) : result;
    }

    private static bool SameFile(string left, string right) => left == right || left.Equals(right, StringComparison.OrdinalIgnoreCase) && Actual(left) == Actual(right);

    private static bool IsScript(string path) => path.EndsWith(".ps1", StringComparison.OrdinalIgnoreCase);

    private static bool IsBlockType(Ast node) => node is TypeExpressionAst { TypeName.Name: var type } && type.EndsWith("scriptblock", StringComparison.OrdinalIgnoreCase) || node is TypeConstraintAst { TypeName.Name: var constraint } && constraint.EndsWith("scriptblock", StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether an expression, or anything assigned to the variables it uses, contains something.</summary>
    private static bool Mentions(Ast target, Func<Ast, bool> what)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var open = new Queue<Ast>(new[] { target });
        while (open.Count > 0)
        {
            var node = open.Dequeue();
            if (node.Find(what, true) is not null) return true;
            foreach (var variable in node.FindAll(static item => item is VariableExpressionAst, true).Cast<VariableExpressionAst>())
                if (seen.Add(variable.VariablePath.UserPath)) foreach (var value in Values(variable)) open.Enqueue(value);
        }
        return false;
    }

    /// <summary>The assignments, loops and parameters that give a variable its value.</summary>
    private static IEnumerable<Ast> Values(VariableExpressionAst variable)
    {
        Ast root = variable;
        while (root.Parent is not null) root = root.Parent;
        bool Same(Ast? node) => node is VariableExpressionAst other && other.VariablePath.UserPath.Equals(variable.VariablePath.UserPath, StringComparison.OrdinalIgnoreCase);
        foreach (var node in root.FindAll(static node => node is AssignmentStatementAst or ParameterAst or ForEachStatementAst, true))
        {
            if (node is AssignmentStatementAst assignment && Same(assignment.Left is ConvertExpressionAst typed ? typed.Child : assignment.Left) || node is ParameterAst parameter && Same(parameter.Name)) yield return node;
            else if (node is ForEachStatementAst loop && Same(loop.Variable)) yield return loop.Condition;
        }
    }

    /// <summary>Adds a script file and what it uses, and returns the variable that holds its path while the program runs.</summary>
    private string? HostFile(string name, Ast source)
    {
        var place = name.Replace('\\', Path.DirectorySeparatorChar);
        if (!Path.IsPathRooted(place) && source is CommandAst command)
        {
            if (Here(command) is not { } here) { LeaveToRunTime(command, $"runs {name} from a location"); return null; }
            place = Path.Combine(here, place);
        }
        var path = Path.GetFullPath(Path.Combine(FolderOf(source), place));
        if (!File.Exists(path)) { Block(source, PowerShellDynamicBlockerKind.Command, name, $"The script file '{name}' was not found, so it cannot be packaged."); return null; }
        if (Path.IsPathRooted(Path.GetRelativePath(Path.GetDirectoryName(_script.Path)!, path))) { Block(source, PowerShellDynamicBlockerKind.Command, name, $"The script file '{path}' is on another drive than the script."); return null; }
        if (!_fileNumbers.TryGetValue(Actual(path), out var number))
        {
            _fileNumbers[Actual(path)] = number = _fileNumbers.Count + 1;
            var (syntax, text, errors) = ReadFile(path);
            var outer = _unit;
            _unit = new Unit("", path);
            Requirements(syntax);
            _files.Add(new(number, path, HostSource(syntax, text, errors, number)));
            _unit = outer;
        }
        return Variable(number);
    }

    private static string Variable(int number) => "${env:HostedFile" + number + "}";
}
