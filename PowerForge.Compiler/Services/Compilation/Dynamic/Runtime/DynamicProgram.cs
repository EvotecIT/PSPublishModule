#nullable enable
using System.Collections;
using PowerForge.Generated.Dynamic;

namespace PowerForge.Compiled;

internal static class Program
{
    private static int Main(string[] args)
#if WINDOWLESS
        => Windowless.Run(() => Start(args));
#else
        => Start(args);
#endif

    private static int Start(string[] args)
    {
        // PowerShell also knows the older encodings, such as Windows-1250.
        System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
        var output = new ConsoleSink(Console.Out) { Shown = true };
        var script = new Script(output);
        try
        {
            // The default value of a parameter can already use the classes of the script.
            CompiledScript.Open(script.Root);
            PsFunction.Enter(script.Root, Path.GetFileName(script.File), script.File, CompiledScript.Parameters, CompiledScript.Options, Read(args), false, CompiledScript.Options.Advanced, output);
            try { CompiledScript.Run(script.Root, output); }
            // A break without a loop ends the script.
            catch (PsFlow flow) { flow.Flush(output); }
            output.Flush();
            return 0;
        }
        catch (PsExit exit) { output.Flush(); return exit.Code; }
        catch (PsFlow) { output.Flush(); return 0; }
        catch (Exception error)
        {
            output.Flush();
            script.Report(error);
            return 1;
        }
    }

    /// <summary>Accepts -Name value, -Name:value and --Name=value.</summary>
    private static Arguments Read(string[] args)
    {
        var result = new Arguments();
        for (var index = 0; index < args.Length; index++)
        {
            var argument = args[index];
            if (argument.Length < 2 || argument[0] != '-' || !char.IsLetter(argument.TrimStart('-').FirstOrDefault())) { result.Value(argument); continue; }
            var name = argument.TrimStart('-');
            var split = name.IndexOfAny(new[] { ':', '=' });
            if (split < 0)
            {
                result.Named(name);
                // What follows a parameter that takes a value is that value, also when it looks like a parameter.
                if (index + 1 < args.Length && Parameter.Find(CompiledScript.Parameters, name) is { Length: 1 } known && !known[0].Switch) result.Value(args[++index]);
                continue;
            }
            var value = name[(split + 1)..];
            // PowerShell reads true after a colon as a switch does. After an equals sign, text stays as it is.
            if (name[split] == '=' && Parameter.Find(CompiledScript.Parameters, name[..split]) is { Length: 1 } given && !given[0].Switch && given[0].Type != typeof(bool)) { result.Pair(name[..split], value); continue; }
            result.Pair(name[..split], value.ToLowerInvariant() switch { "$true" or "true" => true, "$false" or "false" => false, _ => value });
        }
        return result;
    }
}
