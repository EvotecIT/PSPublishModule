using System.ComponentModel;

namespace PowerForge;

/// <summary>
/// One serialized publication phase. A digest is reusable only while a read handle
/// denies both writes and deletion, and the current pathname still identifies that file.
/// </summary>
internal sealed class PublicationIntegrityReads : IDisposable
{
    private readonly Dictionary<string, (FileStream Handle, string Identity, string Digest)> _held = new(StringComparer.Ordinal);
    private readonly int _capacity;
    private bool _disposed;

    internal PublicationIntegrityReads(int capacity = 1024) => _capacity = capacity;

    internal int HeldCount => _held.Count;

    // Each upload or retry gets a fresh inventory and fresh ancestor checks.
    internal Func<string, string> BeginPass(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var parents = new Dictionary<string, bool>(StringComparer.Ordinal);
        return path =>
        {
            lock (_held)
                return Compute(path, parents, token);
        };
    }

    private string Compute(string path, Dictionary<string, bool> parents, CancellationToken token)
    {
        if (_disposed) throw new ObjectDisposedException(nameof(PublicationIntegrityReads));
        token.ThrowIfCancellationRequested();
        FileSystemPathSafety.RequireRegularFile(path);
        if (!RuntimePlatform.IsWindows || path.Length < 3 || path[1] != ':' || path.IndexOf(':', 2) >= 0)
            return Hash(path, token);

        var parent = Path.GetDirectoryName(path)!;
        if (!parents.TryGetValue(parent, out var eligible))
        {
            // A junction above the validated root can be legitimate (e.g. redirected
            // TEMP). Keep the caller's root policy and disable reuse for that tree.
            eligible = HasPlainAncestors(parent);
            parents.Add(parent, eligible);
        }
        if (!eligible) return Hash(path, token);

        if (_held.TryGetValue(path, out var pin))
        {
            // A path may be redirected by replacing its parent. Never trust a timestamp,
            // length or a path alone. The original handle keeps the file ID live.
            if (pin.Handle.SafeFileHandle.IsClosed ||
                ExistingFilePathIdentityResolver.ResolveStatus(path).MutationIdentity != pin.Identity)
                throw new InvalidOperationException($"Publication input changed while held: '{path}'.");
            return pin.Digest;
        }

        if (_held.Count >= _capacity) return Hash(path, token);
        var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1, useAsync: true);
        var retained = false;
        try
        {
            var identity = TryGetLocalIdentity(path, stream);
            var digest = DotNetPublishReleaseArtifactVerifier.ComputeSha256Async(stream, token).GetAwaiter().GetResult();
            if (identity != null)
            {
                if (ExistingFilePathIdentityResolver.ResolveStatus(path).MutationIdentity != identity)
                    throw new InvalidOperationException($"Publication input changed during hashing: '{path}'.");
                _held.Add(path, (stream, identity, digest));
                retained = true;
            }
            return digest;
        }
        finally
        {
            if (!retained) stream.Dispose();
        }
    }

    private static bool HasPlainAncestors(string parent)
    {
        try
        {
            FileSystemPathSafety.RejectReparsePoints(parent, null, "Publication input");
            return true;
        }
        catch (Exception error) when (error is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static string? TryGetLocalIdentity(string path, FileStream stream)
    {
        try
        {
            if (new DriveInfo(path.Substring(0, 3)).DriveType != DriveType.Fixed ||
                !ExistingFilePathIdentityResolver.IsNtfsVolume(stream.SafeFileHandle))
                return null;
            return ExistingFilePathIdentityResolver.ResolveStatus(stream.SafeFileHandle).MutationIdentity;
        }
        catch (Exception error) when (error is IOException or Win32Exception or UnauthorizedAccessException or NotSupportedException or EntryPointNotFoundException)
        {
            // No reliable local identity. Hash the open stream and retain nothing.
            return null;
        }
    }

    private static string Hash(string path, CancellationToken token)
        => DotNetPublishReleaseArtifactVerifier.ComputeSha256Async(path, token).GetAwaiter().GetResult();

    public void Dispose()
    {
        lock (_held)
        {
            if (_disposed) return;
            _disposed = true;
            foreach (var pin in _held.Values) pin.Handle.Dispose();
            _held.Clear();
        }
    }
}
