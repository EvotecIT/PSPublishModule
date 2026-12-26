#nullable enable
using System.Collections;
using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace PowerForge.Generated.Dynamic;

/// <summary>The arguments of a program, split and converted as PowerShell does.</summary>
internal sealed class NativeArguments
{
    internal List<string> Items { get; } = new();
    internal NativeArguments Text(string text) { Items.Add(text); return this; }

    /// <summary>Null disappears, and an array becomes one argument per item.</summary>
    internal NativeArguments Value(object? value) { foreach (var item in Each(value)) Items.Add(Ps.Str(item)); return this; }

    /// <summary>A parameter written with a colon, such as -p:Name.</summary>
    internal NativeArguments Joined(string name, object? value) { foreach (var item in Each(value)) Items.Add(name + Ps.Str(item)); return this; }

    internal NativeArguments Splat(object? value) => value is IDictionary ? throw RuntimeException.Unsupported("Splatting a hashtable to a program is not supported in a compiled script.") : Value(value);

    private static IEnumerable<object?> Each(object? value) => value is null or PsNothing ? Enumerable.Empty<object?>() : value is IDictionary ? new[] { value } : Ps.Items(value).Where(static item => item is not null);
}

/// <summary>Runs a program and sets $LASTEXITCODE.</summary>
internal sealed class NativeStage(Scope scope, string name, NativeArguments arguments) : Stage
{
    /// <summary>The file that receives the output unchanged.</summary>
    internal FileOut? Copy { get; set; }

    private readonly BlockingCollection<object?> _lines = new();
    private string _file = "";
    private Process? _process;
    private ConsoleSink? _input;
    private Out? _errors;
    private Task? _copying;
    private bool _captured;
    private bool _detached;

    internal static string NotFound(string name) => $"The term '{name}' is not recognized as a name of a cmdlet, function, script file, or executable program.{Environment.NewLine}Check the spelling of the name, or if a path was included, verify that the path is correct and try again.";

    internal override void Prepare() => _file = Find(name) ?? throw new CommandNotFoundException(NotFound(name));

    protected override void Begin()
    {
        var file = _file;
        // Output that nothing reads goes straight to the console, so programs keep their colors and progress.
        _errors = scope.Script.Streams[RedirectStage.Errors];
        _captured = !Next.IsConsole || _errors is not (null or Discard or FileOut);
        var start = new ProcessStartInfo(file)
        {
            UseShellExecute = false, WorkingDirectory = Environment.CurrentDirectory,
            RedirectStandardInput = HasInput, RedirectStandardOutput = _captured, RedirectStandardError = _errors is not null
        };
        if (HasInput) start.StandardInputEncoding = new UTF8Encoding(false);
        var passing = Ps.Str(scope.Cell("PSNativeCommandArgumentPassing").Peek());
        if (passing.Equals("Legacy", StringComparison.OrdinalIgnoreCase) || passing.Equals("Windows", StringComparison.OrdinalIgnoreCase) && Legacy(file)) start.Arguments = string.Join(" ", arguments.Items.Select(Quoted));
        else foreach (var item in arguments.Items) start.ArgumentList.Add(item);
        Console.Out.Flush();
        try { _process = Process.Start(start)!; }
        catch (Win32Exception error) { throw new RuntimeException($"Program '{Path.GetFileName(file)}' failed to run: {error.Message}", error); }
        // PowerShell does not wait for a program with its own window.
        _detached = !HasInput && !_captured && _errors is null && OperatingSystem.IsWindows() && Windowed(file);
        if (_detached) return;
        var open = (_captured && Copy is null ? 1 : 0) + (_errors is not null ? 1 : 0);
        void Received(string? line, bool error)
        {
            if (line is null) { if (Interlocked.Decrement(ref open) == 0) _lines.CompleteAdding(); }
            else if (!error) _lines.Add(line);
            else if (_errors is not Discard) _lines.Add(new PsErrorRecord(new Exception(line), line) { Plain = true });
        }
        if (open == 0) _lines.CompleteAdding();
        _process.OutputDataReceived += (_, line) => Received(line.Data, false);
        _process.ErrorDataReceived += (_, line) => Received(line.Data, true);
        if (Copy is not null) _copying = _process.StandardOutput.BaseStream.CopyToAsync(Copy.Bytes);
        else if (_captured) _process.BeginOutputReadLine();
        if (_errors is not null) _process.BeginErrorReadLine();
        if (HasInput) _input = new ConsoleSink(_process.StandardInput);
    }

    public override void Write(object? value)
    {
        try { _input!.Write(value); }
        // The program may stop reading before the input ends.
        catch (IOException) { }
        // What the program has written so far moves on, so that a later command can stop an endless input.
        while (_lines.TryTake(out var line)) Pass(line);
    }

    private void Pass(object? line) { if (line is PsErrorRecord) _errors!.Write(line); else Next.Write(line); }

    /// <summary>The program would otherwise wait for the rest of its input.</summary>
    internal override void Abort()
    {
        if (_process is null || _detached) return;
        Stop(_process);
        _process.Dispose();
    }

    protected override void End()
    {
        using var process = _process!;
        if (_detached) return;
        try { if (_input is not null) { _input.Flush(); process.StandardInput.Close(); } }
        catch (IOException) { }
        var finished = false;
        try
        {
            foreach (var line in _lines.GetConsumingEnumerable()) Pass(line);
            _copying?.GetAwaiter().GetResult();
            process.WaitForExit();
            finished = true;
        }
        finally { if (!finished) Stop(process); }
        scope.Script.Root.Cell("LASTEXITCODE").Set(process.ExitCode);
        if (process.ExitCode != 0) scope.Script.Failed = true;
        if (process.ExitCode != 0 && Ps.Truth(scope.Cell("PSNativeCommandUseErrorActionPreference").Peek()))
            scope.Script.Fail(scope, null, $"Program \"{Path.GetFileName(process.StartInfo.FileName)}\" ended with non-zero exit code: {process.ExitCode} (0x{process.ExitCode:X8}).");
    }

    private static void Stop(Process process)
    {
        try { process.Kill(entireProcessTree: true); }
        catch (Exception error) when (error is InvalidOperationException or Win32Exception or AggregateException) { }
    }

    /// <summary>Finds a program by path, or by name in the folders of PATH. The current folder is not searched, as in PowerShell.</summary>
    internal static string? Find(string name)
    {
        if (name.EndsWith(".ps1", StringComparison.OrdinalIgnoreCase)) throw RuntimeException.Unsupported($"Running the script '{name}' is not supported in a compiled script.");
        var windows = OperatingSystem.IsWindows();
        var endings = Endings();
        var folders = name.IndexOfAny(new[] { '/', '\\' }) >= 0 ? new[] { Environment.CurrentDirectory } : (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries);
        foreach (var folder in folders)
            foreach (var ending in endings)
            {
                var file = Path.Combine(folder.Trim('"'), name + ending);
                if (!File.Exists(file) || !Runs(file)) continue;
                if (!windows || Path.GetExtension(file).ToLowerInvariant() is ".exe" or ".com" or ".bat" or ".cmd") return new DirectoryInfo(Path.GetDirectoryName(Path.GetFullPath(file))!).EnumerateFiles(Path.GetFileName(file)).FirstOrDefault()?.FullName ?? file;
                if (folders.Length == 1 && ending.Length == 0) throw RuntimeException.Unsupported($"Opening the file '{name}' as a command is not supported in a compiled script.");
            }
        return null;
    }

    /// <summary>Other systems than Windows mark the files that can be run. The rest doesn't hide a program in a later folder.</summary>
    private static bool Runs(string file)
        => OperatingSystem.IsWindows() || (File.GetUnixFileMode(file) & (UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute)) != 0;

    /// <summary>What can be left out of the name of a program, in the order that the system is set to.</summary>
    private static string[] Endings() => OperatingSystem.IsWindows() ? (Environment.GetEnvironmentVariable("PATHEXT") ?? ".COM;.EXE;.BAT;.CMD").Split(';', StringSplitOptions.RemoveEmptyEntries).Prepend("").ToArray() : new[] { "" };

    /// <summary>Every program with a name, in the order in which they are found. Unlike a call, this ignores files that are not programs.</summary>
    internal static IEnumerable<string> All(string name)
    {
        var windows = OperatingSystem.IsWindows();
        var endings = Endings();
        var folders = name.IndexOfAny(new[] { '/', '\\' }) >= 0 ? new[] { Environment.CurrentDirectory } : (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries);
        foreach (var folder in folders)
            foreach (var ending in endings)
            {
                var file = Path.Combine(folder.Trim('"'), name + ending);
                if (!File.Exists(file) || !Runs(file) || windows && Path.GetExtension(file).ToLowerInvariant() is not (".exe" or ".com" or ".bat" or ".cmd")) continue;
                yield return new DirectoryInfo(Path.GetDirectoryName(Path.GetFullPath(file))!).EnumerateFiles(Path.GetFileName(file)).FirstOrDefault()?.FullName ?? file;
            }
    }

    internal static Version VersionOf(string file)
    {
        var details = FileVersionInfo.GetVersionInfo(file);
        return new Version(details.FileMajorPart, details.FileMinorPart, details.FileBuildPart, details.FilePrivatePart);
    }

    // Batch files and the script hosts read the command line themselves, so PowerShell passes quotes to them unchanged.
    private static bool Legacy(string file) => Path.GetExtension(file).ToLowerInvariant() is ".bat" or ".cmd" || Path.GetFileName(file).ToLowerInvariant() is "cmd.exe" or "cscript.exe" or "wscript.exe" or "find.exe" or "sqlcmd.exe";

    private static string Quoted(string text)
    {
        var (quotes, escaped, needed) = (0, false, false);
        foreach (var letter in text)
        {
            if (letter == '"' && !escaped) quotes++;
            else if (char.IsWhiteSpace(letter) && quotes % 2 == 0) needed = true;
            escaped = letter == '\\';
        }
        return needed ? '"' + text + (text.EndsWith('\\') ? "\\\"" : "\"") : text;
    }

    private static bool Windowed(string file)
    {
        if (!file.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return false;
        try
        {
            using var reader = new BinaryReader(new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
            reader.BaseStream.Position = 0x3C;
            // The subsystem field of the PE header. 2 means a graphical program.
            reader.BaseStream.Position = reader.ReadInt32() + 0x5C;
            return reader.ReadUInt16() == 2;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return false; }
    }
}
