#nullable enable
using System.Text;

namespace PowerForge.Generated.Dynamic;

/// <summary>A warning, or another message, that a redirection sent somewhere else.</summary>
internal abstract class PsMessage(string message)
{
    public string Message { get; } = message;
    /// <summary>What PowerShell shows before the message in the console, but not in a file.</summary>
    internal virtual string Prefix => "";
    public override string ToString() => Message;
}

internal sealed class PsWarningRecord(string message) : PsMessage(message) { internal override string Prefix => "WARNING: "; }
internal sealed class PsVerboseRecord(string message) : PsMessage(message) { internal override string Prefix => "VERBOSE: "; }
internal sealed class PsDebugRecord(string message) : PsMessage(message) { internal override string Prefix => "DEBUG: "; }
internal sealed class PsInformationRecord(string message, object? data) : PsMessage(message) { public object? MessageData { get; } = data; }

/// <summary>What Write-Host showed, as the data of its information record.</summary>
internal sealed class PsHostInformationMessage(string message, bool noNewLine, object? foreground, object? background)
{
    public string Message { get; } = message;
    public bool NoNewLine { get; } = noNewLine;
    public ConsoleColor ForegroundColor { get; } = foreground is null ? Console.ForegroundColor : (ConsoleColor)Ps.Convert(foreground, typeof(ConsoleColor))!;
    public ConsoleColor BackgroundColor { get; } = background is null ? Console.BackgroundColor : (ConsoleColor)Ps.Convert(background, typeof(ConsoleColor))!;
    public override string ToString() => Message;
}

/// <summary>Where one stream of a command goes. Stream 0 stands for all of them. No file means nowhere.</summary>
internal sealed record Redirection(int From, bool Merge, object? File = null, bool Append = false);

/// <summary>Runs a command with some of its streams sent elsewhere. What the next command writes is not affected.</summary>
internal sealed class RedirectStage(Scope scope, Stage inner, params Redirection[] redirections) : Stage
{
    internal const int Output = 1, Errors = 2, Warnings = 3, Verbose = 4, Debug = 5, Information = 6;
    private readonly List<FileOut> _files = new();
    private Out?[] _streams = null!;
    private Out?[] _outside = null!;

    internal override void Prepare()
    {
        _streams = (Out?[])scope.Script.Streams.Clone();
        Out own = new Leaving(this);
        foreach (var item in redirections) if (!item.Merge && item.From is 0 or Output) own = Target(item);
        foreach (var item in redirections)
        {
            if (item.From == Output) continue;
            var target = item.Merge || item.From == 0 ? own : Target(item);
            for (var stream = Errors; stream <= Information; stream++) if (item.From == 0 || item.From == stream) _streams[stream] = target;
        }
        inner.Next = own;
        inner.HasInput = HasInput;
        if (inner is NativeStage program && own is FileOut file && _streams[Errors] != own) program.Copy = file;
        Within(inner.Prepare);
    }

    private Out Target(Redirection item)
    {
        if (Ps.N(item.File) is not { } name) return Discard.Output;
        // A file is a change as well, which -WhatIf on the calling function only shows.
        if (Ps.Truth(scope.Cell("WhatIfPreference").Peek())) { PsCmdlet.Preview(PsCmdlet.Operation("Output to File", Ps.Str(name))); return Discard.Output; }
        if (PsCmdlet.Confirms(scope, 2)) throw RuntimeException.Unsupported("Writing to a file under -Confirm is not supported in a compiled script. Nothing was changed.");
        var file = new FileOut(CommandStage.Full(Ps.Str(name)), item.Append, this);
        _files.Add(file);
        return file;
    }

    protected override void Begin() => Within(inner.Start);
    public override void Write(object? value) => Within(() => inner.Write(value));

    protected override void End()
    {
        // A later command that has enough input ends this one here.
        try { Within(inner.Finish); }
        finally { Close(); }
    }

    internal override void Abort()
    {
        try { if (!inner.Finished) inner.Abort(); }
        finally { Close(); }
    }

    /// <summary>Closes every file, also when one of them cannot take its last output.</summary>
    private void Close()
    {
        Exception? failed = null;
        foreach (var file in _files) try { file.Close(); } catch (Exception error) { failed ??= error; }
        if (failed is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failed).Throw();
    }

    private void Within(Action run)
    {
        var script = scope.Script;
        _outside = script.Streams;
        script.Streams = _streams;
        try { run(); }
        catch (PsStopPipeline stop) when (stop.Owner == inner) { throw new PsStopPipeline(this); }
        finally { script.Streams = _outside; }
    }

    /// <summary>Passes results on to what comes after the redirected command, whose own messages go where they always go.</summary>
    private sealed class Leaving(RedirectStage stage) : Out
    {
        internal override bool IsConsole => stage.Next.IsConsole;

        public override void Write(object? value) => stage.Outside(() => stage.Next.Write(value));
    }

    /// <summary>Writes a result. Code of the script that runs for this, such as a method that makes the text, is not part of the redirected command.</summary>
    internal void Outside(Action write)
    {
        var script = scope.Script;
        var inside = script.Streams;
        script.Streams = _outside;
        try { write(); }
        finally { script.Streams = inside; }
    }
}

/// <summary>A file that receives results as Out-File writes them.</summary>
internal sealed class FileOut : Out
{
    private readonly RedirectStage _stage;
    private readonly FileStream _file;
    private readonly StreamWriter _writer;
    private readonly ConsoleSink _sink;
    private bool _closed;

    internal FileOut(string path, bool append, RedirectStage stage)
    {
        _stage = stage;
        try { _file = new FileStream(path, append ? FileMode.Append : FileMode.Create, FileAccess.Write, FileShare.Read); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { throw new RuntimeException(error.Message, error); }
        _writer = new StreamWriter(_file, new UTF8Encoding(false));
        _sink = new ConsoleSink(_writer, ConsoleSink.TextWidth());
    }

    /// <summary>The output of a program is written as it is, whatever its encoding.</summary>
    internal Stream Bytes => _file;

    public override void Write(object? value) => _stage.Outside(() => _sink.Write(value));

    internal void Close()
    {
        if (_closed) return;
        _closed = true;
        try { _sink.Flush(); }
        finally { _writer.Dispose(); }
    }
}

/// <summary>An expression at the start of a pipeline that has a redirection.</summary>
internal sealed class SourceStage(Action<Out> source) : Stage
{
    public override void Write(object? value) { }
    protected override void End() => source(Next);
}
