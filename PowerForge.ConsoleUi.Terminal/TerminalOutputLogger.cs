using PowerForge;

namespace PowerForge.ConsoleUi;

internal class TerminalOutputLogger : ILogger, IReleaseStatusLogger
{
    public bool IsVerbose { get; set; }

    public void Info(string message) => Write("info", message);
    public void Success(string message) => Write("pass", message);
    public void Warn(string message) => Write("warn", message);
    public void Error(string message) => Write("err", message);

    public void Verbose(string message)
    {
        if (IsVerbose) Write("verbose", message);
    }

    public void WriteReleaseStatus(ReleaseStatusKind kind, string destination, string detail)
    {
        string level = kind switch
        {
            ReleaseStatusKind.Success => "pass",
            ReleaseStatusKind.Warning => "warn",
            ReleaseStatusKind.Failure => "err",
            _ => "info"
        };
        Write(level, detail, destination);
    }

    protected virtual void Write(string level, string message, string? destination = null)
        => ConsoleOutput.Write(new MessageLine(level, message ?? string.Empty, destination));
}
