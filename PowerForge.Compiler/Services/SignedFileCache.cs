using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;

namespace PowerForge;

/// <summary>One release callback owns the index. Retain hashes and paths, never open files or private keys.</summary>
internal sealed class SignedFileCache
{
    private readonly SigningCheckpoint? checkpoint;

    private readonly SignedFileCache? upstream;

    internal SignedFileCache(string? checkpointDirectory = null, SignedFileCache? upstream = null)
    {
        this.upstream = upstream;
        if (!string.IsNullOrWhiteSpace(checkpointDirectory))
            checkpoint = new SigningCheckpoint(checkpointDirectory!);
    }

    // Staging cleanup often removes the most recent copy. Retain a small set
    // of independently verified paths, never a global cache or key material.
    private readonly Dictionary<string, (string Path, string Hash)[]> entries = new(StringComparer.Ordinal);
    private readonly object[] gates = Enumerable.Range(0, 32).Select(_ => new object()).ToArray();

    internal IEnumerable<(string Key, string Path, string Hash)> Snapshot(string policy)
    {
        var prefix = policy + "|";
        lock (entries)
            return entries.Where(pair => pair.Key.StartsWith(prefix, StringComparison.Ordinal))
                .SelectMany(pair => pair.Value.Select(item =>
                    (pair.Key.Substring(prefix.Length).Replace("|", ""), item.Path, item.Hash))).ToArray();
    }

    // A module host supplied this receipt after verifying its output. It is only a candidate:
    // the consumer still verifies the copied bytes, signer and timestamp before and after replacing.
    internal void Remember(string key, string path, string digest)
    {
        lock (entries)
        {
            entries.TryGetValue(key, out var existing);
            entries[key] = new[] { (Path: path, Hash: digest) }
                .Concat((existing ?? []).Where(item => !string.Equals(item.Path, path, StringComparison.Ordinal)))
                .Take(4).ToArray();
        }
    }

    private (string Path, string Hash)[] Candidates(string key)
    {
        lock (entries) return entries.TryGetValue(key, out var found) ? found : [];
    }

    internal T Sign<T>(string file, string policy, Func<string, T> sign, Func<string, T> verify, out bool reused, bool overwrite = false)
    {
        reused = false;
        string extension = Path.GetExtension(file).ToLowerInvariant();
        if (extension != ".dll" && extension != ".exe")
            return sign(file);

        if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0)
            throw new IOException($"Signing requires a regular binary: '{file}'.");
        string input = Digest(file);
        string key = policy + "|" + extension + "|" + input;
        lock (gates[(key.GetHashCode() & int.MaxValue) % gates.Length])
        {
            var candidates = Candidates(key);
            // Work beside the target so replacement stays on the same volume, including long paths.
            string temporary = Path.Combine(Path.GetDirectoryName(file)!, Guid.NewGuid().ToString("N") + extension);
            if (temporary.Length >= 260 && Path.DirectorySeparatorChar == '\\')
                temporary = WindowsNativePath.GetExtendedPath(temporary);
            bool created = false;
            try
            {
                bool CopyVerified((string Path, string Hash) candidate)
                {
                    try
                    {
                        if ((File.GetAttributes(candidate.Path) & FileAttributes.ReparsePoint) != 0)
                            return false;
                        File.Copy(candidate.Path, temporary);
                    }
                    catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
                    {
                        return false;
                    }
                    created = true;
                    new FileInfo(temporary).IsReadOnly = false;
                    if (Digest(temporary) == candidate.Hash) return true;
                    File.Delete(temporary);
                    created = false;
                    return false;
                }

                var entry = candidates.FirstOrDefault(CopyVerified);
                if (entry.Path == null && upstream != null)
                    entry = upstream.Candidates(key).FirstOrDefault(CopyVerified);
                if (entry.Path == null && checkpoint?.Read(key) is { } persisted)
                {
                    if (!CopyVerified(persisted))
                        throw new InvalidDataException("The signing checkpoint payload changed: " + persisted.Path);
                    entry = persisted;
                }
                reused = entry.Path != null;
                if (!reused)
                {
                    File.Copy(file, temporary, created);
                    created = true;
                    if (overwrite) new FileInfo(temporary).IsReadOnly = false;
                    if (Digest(temporary) != input)
                        throw new IOException($"Signing input changed during copy: '{file}'.");
                    sign(temporary);
                }
                string signed = reused ? entry.Hash : Digest(temporary);
                verify(temporary);
                if (Digest(temporary) != signed)
                    throw new IOException($"Signed binary changed during verification: '{file}'.");
                if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0 || Digest(file) != input)
                    throw new IOException($"Signing input changed before replacement: '{file}'.");
                var target = new FileInfo(file);
                bool readOnly = target.IsReadOnly;
                if (readOnly && !overwrite) throw new UnauthorizedAccessException($"Signing target is read-only: '{file}'.");
                if (readOnly) target.IsReadOnly = false;
                try
                {
                    File.Replace(temporary, file, null);
                    created = false;
                }
                finally
                {
                    if (readOnly) new FileInfo(file).IsReadOnly = true;
                }
                T result = verify(file);
                if (Digest(file) != signed)
                    throw new IOException($"Signed output changed during verification: '{file}'.");
                if (!reused) checkpoint?.Save(key, file, signed);
                Remember(key, file, signed);
                return result;
            }
            finally
            {
                if (created && File.Exists(temporary))
                {
                    new FileInfo(temporary).IsReadOnly = false;
                    File.Delete(temporary);
                }
            }
        }
    }

    internal static string Digest(string file)
    {
        using var stream = File.OpenRead(file);
        using var hash = SHA256.Create();
        return Convert.ToBase64String(hash.ComputeHash(stream));
    }
}
