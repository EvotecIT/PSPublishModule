#nullable enable
using System.Collections;
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;

namespace PowerForge.Generated.Dynamic;

/// <summary>A result with columns of a fixed width, as PowerShell's own format files describe them.</summary>
internal interface IRow
{
    /// <summary>The line above the rows, or null for rows without one.</summary>
    string? Header { get; }
    string Row();
    /// <summary>The properties that Format-List shows, when they are known.</summary>
    string[]? Listed => null;
}

/// <summary>What Get-FileHash returns.</summary>
internal sealed class PsFileHash(string algorithm, string hash, string? path) : IRow
{
    public string Algorithm { get; } = algorithm;
    public string Hash { get; } = hash;
    public string? Path { get; } = path;
    string? IRow.Header => $"{"Algorithm",-15} {"Hash",-70} Path";
    string IRow.Row() => $"{Algorithm,-15} {Hash,-70} {Path}";
}

/// <summary>A variable as an object, from Get-Variable.</summary>
internal sealed class PsVariable(string name, Func<object?> read, Action<object?> write) : IRow
{
    public string Name { get; } = name;
    public object? Value { get => read(); set => write(value); }
    public override string ToString() => "System.Management.Automation.PSVariable";
    string? IRow.Header => $"{"Name",-30} Value";
    string IRow.Row() => $"{Name,-30} {ConsoleSink.Show(Value)}";
}

internal sealed partial class CommandStage
{
    private ConsoleSink? _host;

    // Location

    private void SetLocation(object? value)
    {
        // Without a path, or with an empty one, this goes home.
        if (!Has("LiteralPath") && value is null or "") value = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (Go(value) && On("PassThru")) Next.Write(new PsPathInfo(Environment.CurrentDirectory));
    }

    private void PushLocation(object? value)
    {
        var before = Environment.CurrentDirectory;
        if ((value is not (null or "") || Has("LiteralPath")) && !Go(value)) return;
        scope.Script.Locations.Push(before);
        if (On("PassThru")) Next.Write(new PsPathInfo(Environment.CurrentDirectory));
    }

    private void PopLocation()
    {
        if (!scope.Script.Locations.TryPop(out var folder)) return;
        if (Directory.Exists(folder)) Environment.CurrentDirectory = folder; else { Fail(new ItemNotFoundException(string.Format(Missing, folder))); return; }
        if (On("PassThru")) Next.Write(new PsPathInfo(folder));
    }

    private bool Go(object? value)
    {
        foreach (var (path, literal) in Paths(value))
        {
            if (path is "-" or "+") throw RuntimeException.Unsupported($"{name} {path} is not supported in a compiled script. Use Push-Location and Pop-Location.");
            var found = Find(path, literal, true);
            if (found.Count > 1 && found.OfType<DirectoryInfo>().Count() > 1) Fail($"Cannot set the location because path '{path}' resolved to multiple containers. You can only set the location to a single container at a time.");
            else if (found.OfType<DirectoryInfo>().FirstOrDefault() is { } folder) { Environment.CurrentDirectory = folder.FullName; return true; }
            else if (found.Count > 0 || !literal && IsPattern(path)) Fail(new ItemNotFoundException(string.Format(Missing, path)));
            return false;
        }
        return false;
    }

    // Input and output

    private void ReadHost()
    {
        var prompt = Has("Prompt") ? string.Join(" ", Ps.Items(this["Prompt"]).Select(Ps.Str)) : null;
#if WINDOWLESS
        throw new RuntimeException("This program has no console, so Read-Host cannot ask anything.");
#else
        Console.Out.Flush();
        if (On("AsSecureString") || On("MaskInput"))
        {
            if (prompt is not null) Console.Out.Write(prompt + ": ");
            var secret = Secrets.Read();
            Next.Write(On("AsSecureString") ? secret : Secrets.Reveal(secret));
            return;
        }
        if (Console.IsInputRedirected)
        {
            // PowerShell shows the line it read instead of the prompt.
            if (Console.In.ReadLine() is not { } line) return;
            Console.Out.Write(line + "\n");
            Next.Write(line);
            return;
        }
        if (prompt is not null) Console.Out.Write(prompt + ": ");
        Console.Out.Flush();
        if (Console.In.ReadLine() is { } typed) Next.Write(typed);
#endif
    }

    /// <summary>Out-Host and Out-Default write to the console, whatever happens to the results of the script.</summary>
    private void ToHost(object? value) => (_host ??= new ConsoleSink(Console.Out) { Shown = true }).Write(value);

    // Time and chance

    private void Span()
    {
        if (new[] { "Days", "Hours", "Minutes", "Seconds", "Milliseconds" }.Any(Has))
        {
            if (Has("Start") || Has("End")) throw new RuntimeException("Parameter set cannot be resolved using the specified named parameters. One or more parameters issued cannot be used together or an insufficient number of parameters were provided.");
            int Part(string parameter) => Has(parameter) ? Number(parameter) : 0;
            Next.Write(new TimeSpan(Part("Days"), Part("Hours"), Part("Minutes"), Part("Seconds"), Part("Milliseconds")));
            return;
        }
        // Both ends are the same moment when neither is given.
        var now = DateTime.Now;
        DateTime When(string parameter) => Has(parameter) ? (DateTime)Ps.Convert(this[parameter], typeof(DateTime)) : now;
        Next.Write(When("End") - When("Start"));
    }

    private void Measured()
    {
        var watch = Stopwatch.StartNew();
        Code("Expression").Here(scope, null, Discard.Output);
        Next.Write(watch.Elapsed);
    }

    private PsScriptBlock Code(string parameter) => this[parameter] as PsScriptBlock ?? throw new RuntimeException($"Cannot bind parameter '{parameter}'. Cannot convert the value to type \"System.Management.Automation.ScriptBlock\".");

    private void InvokeCommand()
    {
        var given = new Arguments();
        if (Has("ArgumentList")) foreach (var item in Ps.Items(this["ArgumentList"])) given.Value(item);
        Pipe.Run(Next, HasInput ? first => { foreach (var item in _items) first.Write(item); } : null, Code("ScriptBlock").Call(scope, given));
    }

    private void Chance()
    {
        // A list in the first position is what to choose from. Anything else there is the upper limit.
        var list = Has("InputObject") ? this["InputObject"] : this["Maximum"] is System.Collections.IList several ? several : null;
        if (HasInput || list is not null || Has("InputObject"))
        {
            var items = list is not null || Has("InputObject") ? (object?[])Ps.Array(list).Clone() : _items.ToArray();
            if (Has("Minimum") || Has("Maximum") && list != this["Maximum"]) throw new RuntimeException("Get-Random takes either a list or limits, not both.");
            Random.Shared.Shuffle(items);
            foreach (var item in items.Take(On("Shuffle") ? items.Length : Has("Count") ? Number("Count") : 1)) Next.Write(item);
            return;
        }
        object Limit(string parameter, object other)
        {
            var value = this[parameter];
            if (value is null) return other;
            if (value is string text) value = int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var whole) ? whole : long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var large) ? large : Ps.Convert(text, typeof(double));
            return value is int or long or double ? value : value is byte or short or sbyte or ushort ? Ps.Convert(value, typeof(int)) : Ps.IsNumber(value) ? Ps.Convert(value, value is uint ? typeof(long) : typeof(double))
                : throw new RuntimeException($"Cannot process argument transformation on parameter '{parameter}'. Give a number, or a list with -InputObject.");
        }
        var low = Limit("Minimum", 0);
        var high = Limit("Maximum", low switch { double => double.MaxValue, long => long.MaxValue, _ => (object)int.MaxValue });
        if (Ps.Truth(Ps.Ge(low, high))) throw new RuntimeException($"The Minimum value ({Ps.Str(low)}) cannot be greater than or equal to the Maximum value ({Ps.Str(high)}).");
        for (var left = Has("Count") ? Number("Count") : 1; left > 0; left--)
        {
            if (low is int first && high is int last) Next.Write(Ps.Box(Random.Shared.Next(first, last)));
            else if (low is double || high is double)
            {
                var (from, to) = ((double)Ps.Convert(low, typeof(double)), (double)Ps.Convert(high, typeof(double)));
                var part = Random.Shared.NextDouble();
                Next.Write(from * (1 - part) + to * part);
            }
            else Next.Write(Random.Shared.NextInt64((long)Ps.Convert(low, typeof(long)), (long)Ps.Convert(high, typeof(long))));
        }
    }

    // Files

    private void HashFiles(object? value)
    {
        var kind = Has("Algorithm") ? Ps.Str(this["Algorithm"]).ToUpperInvariant() : "SHA256";
        Func<Stream, byte[]> compute = kind switch
        {
            "SHA256" => SHA256.HashData, "SHA1" => SHA1.HashData, "SHA384" => SHA384.HashData, "SHA512" => SHA512.HashData, "MD5" => MD5.HashData,
            _ => throw new RuntimeException($"Cannot validate argument on parameter 'Algorithm'. The argument \"{Ps.Str(this["Algorithm"])}\" does not belong to the set \"SHA1,SHA256,SHA384,SHA512,MD5\" specified by the ValidateSet attribute. Supply an argument that is in the set and then try the command again.")
        };
        if (Has("InputStream")) { Next.Write(new PsFileHash(kind, Convert.ToHexString(compute(this["InputStream"] as Stream ?? throw new RuntimeException("Cannot bind parameter 'InputStream'. The value is not a stream."))), null)); return; }
        foreach (var (path, literal) in Paths(value))
            foreach (var item in Find(path, literal, true))
                Attempt(() =>
                {
                    using var file = new FileStream(item.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    Next.Write(new PsFileHash(kind, Convert.ToHexString(compute(file)), item.FullName));
                });
    }

    // Commands

    private void FindCommands(object? value)
    {
        var kinds = Has("CommandType") ? Ps.Items(this["CommandType"]).SelectMany(static item => Ps.Str(item).Split(',')).Select(static item => item.Trim()).ToArray() : null;
        bool Wanted(string kind) => kinds is null || kinds.Contains(kind, StringComparer.OrdinalIgnoreCase) || kinds.Contains("All", StringComparer.OrdinalIgnoreCase);
        foreach (var item in Ps.Items(value))
        {
            var text = Ps.Str(item);
            if (IsPattern(text)) throw RuntimeException.Unsupported("Get-Command with a wildcard is not supported in a compiled script.");
            if (text.EndsWith(".ps1", StringComparison.OrdinalIgnoreCase)) throw RuntimeException.Unsupported("Get-Command for a script file is not supported in a compiled script.");
            var own = scope.Defines(text) ? scope.Function(text) : null;
            PsCommandInfo? found = null;
            if (Wanted("Alias") && (own is { Target: { } target } ? target : own is null && DynamicCommandTable.Aliases.TryGetValue(text, out var known) && known != "Write-Color" ? known : null) is { } stands) found = new(text, stands, "Alias");
            else if (Wanted("Function") && own is { Target: null }) found = new(own.Name, null) { Source = own.Home?.Module ?? "" };
            else if (Wanted("Function") && scope.Script.Omitted.Contains(text)) found = new(text, null);
            else if (DynamicCommandTable.Commands.Keys.FirstOrDefault(key => key.Equals(text, StringComparison.OrdinalIgnoreCase)) is { } built)
            {
                var function = built is "Clear-Host" or "Write-Color";
                if (Wanted(function ? "Function" : "Cmdlet")) found = function ? new(built, null) { Source = built == "Write-Color" ? "PSWriteColor" : "" } : new(built, null, "Cmdlet") { Source = DynamicCommandTable.ModuleOf(built), Version = new Version(7, 0, 0, 0) };
            }
            if (found is not null) { Next.Write(found); continue; }
            var programs = Wanted("Application") ? NativeStage.All(text).Take(kinds is null ? 1 : int.MaxValue).ToArray() : System.Array.Empty<string>();
            foreach (var program in programs) Next.Write(new PsCommandInfo(Path.GetFileName(program), program, "Application") { Source = program, Version = NativeStage.VersionOf(program) });
            if (programs.Length == 0) Fail(new CommandNotFoundException(NativeStage.NotFound(text)));
        }
    }

    // Variables

    private Scope Place() => Has("Scope") ? scope.At(Ps.Str(this["Scope"])) : scope;

    private void GetVariables(object? value)
    {
        foreach (var item in Ps.Items(value))
        {
            var text = Named(item);
            var cell = Has("Scope") ? Place().Cell(text) : scope.Holder(text);
            if (cell is { Assigned: true }) { if (On("ValueOnly")) Next.Write(cell.Peek()); else Next.Write(new PsVariable(text, cell.Peek, given => cell.Set(given))); continue; }
            if (Script.IsAutomatic(text)) { var fixedValue = Script.Variable(text); if (On("ValueOnly")) Next.Write(fixedValue); else Next.Write(new PsVariable(text, () => fixedValue, _ => throw ReadOnly(text))); continue; }
            Fail($"Cannot find a variable with the name '{text}'.");
        }
    }

    private static string Named(object? item)
    {
        var text = Ps.Str(item);
        if (IsPattern(text) && text != "?") throw RuntimeException.Unsupported("A wildcard in the name of a variable is not supported in a compiled script.");
        return Script.IsMissing(text) ? throw RuntimeException.Unsupported($"The automatic variable '{text}' is not supported in a compiled script.") : text;
    }

    private static RuntimeException ReadOnly(string name) => new($"Cannot overwrite variable {name} because it is read-only or constant.");

    /// <summary>Set-Variable and New-Variable.</summary>
    private void SetVariables(bool create)
    {
        var piped = _fromPipeline && HasInput;
        var value = !piped ? this["Value"] : _items.Count == 1 ? _items[0] : _items.ToArray();
        foreach (var item in Ps.Items(this["Name"]))
        {
            var text = Named(item);
            if (Script.IsAutomatic(text)) throw ReadOnly(text);
            var cell = Place().Cell(text);
            if (create && cell.Assigned && !On("Force")) { Fail($"A variable with name '{text}' already exists."); continue; }
            // Without a value, a variable that exists keeps the one it has.
            try { if (piped || Has("Value") || !cell.Assigned) cell.Set(value); }
            catch (RuntimeException error) { Fail(error.Message, error); continue; }
            if (On("PassThru")) Next.Write(new PsVariable(text, cell.Peek, given => cell.Set(given)));
        }
    }

    private void RemoveVariables(object? names, bool clear)
    {
        foreach (var item in Ps.Items(clear ? this["Name"] : names))
        {
            var text = Named(item);
            if (Script.IsAutomatic(text)) throw ReadOnly(text);
            if (Place().Cell(text) is not { Assigned: true } cell) Fail($"Cannot find a variable with the name '{text}'.");
            else if (clear)
            {
                cell.Set(null);
                if (On("PassThru")) Next.Write(new PsVariable(text, cell.Peek, given => cell.Set(given)));
            }
            else { cell.Free(); cell.Restore(null, false); }
        }
    }
}
