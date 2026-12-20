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

    internal SignedFileCache(string? checkpointDirectory = null)
    {
        if (!string.IsNullOrWhiteSpace(checkpointDirectory))
            checkpoint = new SigningCheckpoint(checkpointDirectory!);
    }

    private readonly Dictionary<string, (string Path, string Hash)> entries = new(StringComparer.Ordinal);
    private readonly object[] gates = Enumerable.Range(0, 32).Select(_ => new object()).ToArray();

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
            (string Path, string Hash) entry;
            lock (entries)
                entries.TryGetValue(key, out entry);
            if (checkpoint != null && (entry.Path == null || !File.Exists(entry.Path) || Digest(entry.Path) != entry.Hash))
                entry = checkpoint.Read(key) ?? default;

            // Work beside the target so replacement stays on the same volume, including long paths.
            string temporary = Path.Combine(Path.GetDirectoryName(file)!, Guid.NewGuid().ToString("N") + extension);
            if (temporary.Length >= 260 && Path.DirectorySeparatorChar == '\\')
                temporary = WindowsNativePath.GetExtendedPath(temporary);
            bool created = false;
            try
            {
                if (entry.Path != null && File.Exists(entry.Path))
                {
                    try
                    {
                        File.Copy(entry.Path, temporary);
                        created = true;
                        new FileInfo(temporary).IsReadOnly = false;
                    }
                    catch (FileNotFoundException) when (!File.Exists(entry.Path)) { }
                    reused = created && Digest(temporary) == entry.Hash;
                }
                if (checkpoint != null && entry.Path != null && !reused)
                    throw new InvalidDataException("The signing checkpoint payload changed: " + entry.Path);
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
                lock (entries)
                    entries[key] = (file, signed);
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
