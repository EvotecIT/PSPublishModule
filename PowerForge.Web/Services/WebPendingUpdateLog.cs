using System.Text;

namespace PowerForge.Web;

/// <summary>
/// Remembers the files a build has changed until a build succeeds. A build that fails or is stopped has already
/// changed some files. The next build finds them unchanged, but its caller has never been told about them.
/// </summary>
internal sealed class WebPendingUpdateLog : IDisposable
{
    // File names can contain line breaks on Linux and macOS, but never this character.
    private const char Separator = '\0';

    private readonly object _lock = new();
    private readonly string _path;
    private StreamWriter? _writer;

    internal WebPendingUpdateLog(string metaDir)
    {
        _path = Path.Combine(metaDir, "pending-updates.txt");
        Unreported = File.Exists(_path)
            ? File.ReadAllText(_path).Split(Separator, StringSplitOptions.RemoveEmptyEntries)
            : Array.Empty<string>();
    }

    /// <summary>Output files changed by earlier builds that did not finish, relative to the output folder.</summary>
    internal IReadOnlyList<string> Unreported { get; }

    internal void Add(string relativePath)
    {
        lock (_lock)
        {
            // Flushed for every file, so that the list also survives a build that is killed.
            _writer ??= new StreamWriter(_path, append: true, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)) { AutoFlush = true };
            // The separator comes first, so that a path cut off when a build was killed stays apart from this one.
            _writer.Write(Separator + relativePath);
        }
    }

    /// <summary>Forgets the files, because the finished build reports them.</summary>
    internal void Complete()
    {
        Dispose();
        File.Delete(_path);
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _writer?.Dispose();
            _writer = null;
        }
    }
}
