using System.Management.Automation.Language;

namespace PowerForge;

/// <summary>Programs a script runs, and the parts of a command that only programs have.</summary>
internal sealed partial class PowerShellDynamicCompiler
{
    /// <summary>Programs that a script may call by their bare name. Any other unknown name stops the compilation, because it may be a module's command.</summary>
    private static readonly HashSet<string> Programs = new(("dotnet git gh hub npm npx pnpm yarn node deno bun nuget msbuild vstest.console docker podman kubectl helm terraform az aws gcloud python python3 py pip pip3 uv ruby perl java javac mvn gradle go cargo rustc cmake ninja make gcc clang cl link " +
        "cmd pwsh powershell wsl bash winget choco scoop robocopy xcopy icacls takeown attrib reg regsvr32 schtasks sc net netsh nltest netdom dcdiag repadmin gpupdate gpresult ipconfig ping nslookup tracert whoami hostname systeminfo tasklist taskkill shutdown wevtutil certutil certreq dism sfc bcdedit diskpart msiexec " +
        "signtool makeappx makecert openssl ssh scp sftp ssh-keygen curl tar zip unzip 7z ffmpeg magick code explorer notepad rundll32 cscript wscript findstr").Split(' '), StringComparer.OrdinalIgnoreCase);

    private static readonly HashSet<string> SilentModules = new(StringComparer.OrdinalIgnoreCase)
        { "PSWriteColor", "Microsoft.PowerShell.Management", "Microsoft.PowerShell.Utility", "Microsoft.PowerShell.Core" };

    private static bool IsProgram(string name)
    {
        if (name.EndsWith(".ps1", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".psm1", StringComparison.OrdinalIgnoreCase)) return false;
        return Programs.Contains(name) || name.IndexOf('/') >= 0 || name.StartsWith(".\\", StringComparison.Ordinal) || name.StartsWith("..\\", StringComparison.Ordinal) || Path.IsPathRooted(name) ||
            new[] { ".exe", ".cmd", ".bat", ".com" }.Any(ending => name.EndsWith(ending, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>True when the command is a program, or can turn out to be one while the script runs.</summary>
    private bool MayBeProgram(CommandAst command)
        => command.GetCommandName() is { } name ? !Calls(name) && IsProgram(name) : command.InvocationOperator == TokenKind.Ampersand && command.CommandElements[0] is not ScriptBlockExpressionAst;

    /// <summary>Reads 2&gt;$null and 2&gt;&amp;1 for a program. Returns null for a redirection that is not supported.</summary>
    private static string? ErrorTarget(CommandAst command, out bool silent)
    {
        silent = false;
        var result = "Errors.Show";
        foreach (var redirection in command.Redirections)
        {
            var nowhere = redirection is FileRedirectionAst { Append: false, Location: VariableExpressionAst { VariablePath.UserPath: var target } } && target.Equals("null", StringComparison.OrdinalIgnoreCase);
            if (redirection is MergingRedirectionAst { FromStream: RedirectionStream.Error, ToStream: RedirectionStream.Output }) result = "Errors.Merge";
            else if (nowhere && redirection.FromStream == RedirectionStream.Error) result = "Errors.Drop";
            else if (nowhere && redirection.FromStream == RedirectionStream.All) (result, silent) = ("Errors.Drop", true);
            else if (nowhere && redirection.FromStream == RedirectionStream.Output) silent = true;
            else return null;
        }
        return result;
    }

    private string NativeArguments(IEnumerable<CommandElementAst> elements, Frame frame)
        => "new NativeArguments()" + string.Concat(elements.Select(element =>
        {
            var text = element.Extent.Text;
            if (text is "--%") return Block(element, PowerShellDynamicBlockerKind.Syntax, "--%");
            switch (element)
            {
                case CommandParameterAst { Argument: { } value } parameter:
                    var name = text.Substring(0, value.Extent.StartOffset - parameter.Extent.StartOffset);
                    return name.Length > 0 && char.IsWhiteSpace(name[name.Length - 1])
                        ? $".Text({Quote(name.TrimEnd())})" + (IsNumber(value) ? $".Text({Quote(value.Extent.Text)})" : $".Value({Expression(value, frame)})")
                        // A number keeps the way it is written.
                        : IsNumber(value) ? $".Text({Quote(text)})" : value is ArrayLiteralAst items ? List(items, text) : $".Joined({Quote(name)}, {Expression(value, frame)})";
                case CommandParameterAst: return $".Text({Quote(text)})";
                case VariableExpressionAst { Splatted: true } splat: return $".Splat({Cell(splat.VariablePath.UserPath, frame)}.Get())";
                case StringConstantExpressionAst { StringConstantType: StringConstantType.BareWord } word:
                    return word.Value.StartsWith("~", StringComparison.Ordinal) ? Block(element, PowerShellDynamicBlockerKind.Syntax, "~ in a program's argument") : $".Text({Quote(word.Value)})";
                case ConstantExpressionAst and not StringConstantExpressionAst: return $".Text({Quote(text)})";
                case ArrayLiteralAst list:
                    return List(list, text);
                case ExpressionAst value: return $".Value({Expression(value, frame)})";
                default: return Block(element, PowerShellDynamicBlockerKind.Syntax, "command argument");
            }
        }));

    private static bool IsNumber(ExpressionAst value) => value is ConstantExpressionAst and not StringConstantExpressionAst;

    /// <summary>PowerShell 7 passes a list to a program as it is written, even a variable in it, which no script means.</summary>
    private string List(ArrayLiteralAst list, string text)
        => list.Elements.All(item => IsNumber(item) || item is StringConstantExpressionAst { StringConstantType: StringConstantType.BareWord }) && !text.Any(char.IsWhiteSpace) ? $".Text({Quote(text)})"
            : Block(list, PowerShellDynamicBlockerKind.Syntax, "list as a program's argument", "PowerShell 7 passes a list to a program as it is written, without the values of its variables. Put it in double quotes instead.");

    /// <summary>A command whose name is only known while the script runs. The runtime decides whether it gets PowerShell's or a program's arguments.</summary>
    private string Computed(CommandAst command, ExpressionAst target, Frame frame)
    {
        if (NamesScript(target)) return Block(command, PowerShellDynamicBlockerKind.Syntax, "running another script", "Running another script file is not supported in a script compiled without PowerShell.");
        var elements = command.CommandElements.Skip(1).ToArray();
        var name = Expression(target, frame);
        var arguments = Arguments(elements, frame);
        var before = _blockers.Count;
        var native = NativeArguments(elements, frame);
        // The same arguments compiled twice would report their blockers twice.
        for (var index = _blockers.Count - 1; index >= before; index--) if (_blockers.IndexOf(_blockers[index]) < before) _blockers.RemoveAt(index);
        return $"Blocks.Invoke(s, {name}, () => {arguments}, () => {native}, {ErrorTarget(command, out _) ?? "Errors.Show"})";
    }

    /// <summary>True when the command is a script file, or a variable that the script fills with the path of one.</summary>
    private static bool NamesScript(ExpressionAst target)
    {
        static bool Mentions(Ast node) => node.Extent.Text.IndexOf(".ps1", StringComparison.OrdinalIgnoreCase) >= 0;
        if (Mentions(target)) return true;
        if (target is not VariableExpressionAst { VariablePath.UserPath: var name }) return false;
        Ast root = target;
        while (root.Parent is not null) root = root.Parent;
        bool Same(Ast? node) => node is VariableExpressionAst { VariablePath.UserPath: var other } && other.Equals(name, StringComparison.OrdinalIgnoreCase);
        return root.Find(node => node is AssignmentStatementAst assignment && Same(assignment.Left is ConvertExpressionAst typed ? typed.Child : assignment.Left) && Mentions(assignment.Right) ||
            node is ParameterAst { DefaultValue: { } fallback } parameter && Same(parameter.Name) && Mentions(fallback), true) is not null;
    }

    /// <summary>Importing a module whose commands are built in needs no work. Every other module stops the compilation.</summary>
    private static bool ImportsNothing(CommandAst command)
        => command.CommandElements.Count > 1 && !command.CommandElements.OfType<CommandParameterAst>().Any(static item => item.ParameterName.StartsWith("P", StringComparison.OrdinalIgnoreCase) || item.ParameterName.StartsWith("As", StringComparison.OrdinalIgnoreCase)) &&
            (command.CommandElements[1] is CommandParameterAst first && first.ParameterName.Equals("Name", StringComparison.OrdinalIgnoreCase) ? command.CommandElements.ElementAtOrDefault(2) : command.CommandElements[1]) is StringConstantExpressionAst module && SilentModules.Contains(module.Value);
}
