using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace PowerForge;

/// <summary>Optional local retry directory. Bind the input and signing policy to the exact verified output.</summary>
internal sealed class SigningCheckpoint
{
    private readonly string root;

    internal static void ValidateDirectory(string directory)
    {
        if (!Path.IsPathRooted(directory) || directory.Length < 3 || directory[1] != ':' ||
            (directory[2] != '\\' && directory[2] != '/'))
            throw new ArgumentException("Expected an absolute local signing checkpoint directory.", nameof(directory));
    }

    internal SigningCheckpoint(string directory)
    {
        ValidateDirectory(directory);
        root = Directory.CreateDirectory(Path.GetFullPath(directory)).FullName;
        if ((File.GetAttributes(root) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("Signing checkpoint directory cannot be a reparse point.");
    }

    private string Entry(string key)
    {
        using var hash = SHA256.Create();
        var digest = hash.ComputeHash(Encoding.UTF8.GetBytes("PowerForge-Signing-1|" + key));
        return Path.Combine(root, BitConverter.ToString(digest).Replace("-", ""));
    }

    internal (string Path, string Hash)? Read(string key)
    {
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) return null;
        string directory = Entry(key);
        if (!Directory.Exists(directory)) return null;
        string path = Path.Combine(directory, "payload");
        string record = Path.Combine(directory, "receipt");
        if (!File.Exists(path) || !File.Exists(record) || new FileInfo(record).Length > 4096 ||
            ((File.GetAttributes(directory) | File.GetAttributes(path) | File.GetAttributes(record)) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("Incomplete signing checkpoint: " + directory);
        byte[] receipt = ProtectedData.Unprotect(File.ReadAllBytes(record), Encoding.UTF8.GetBytes(key), DataProtectionScope.CurrentUser);
        return (path, Convert.ToBase64String(receipt));
    }

    private void ValidatePublishedEntry(string key)
    {
        var entry = Read(key);
        if (!entry.HasValue || SignedFileCache.Digest(entry.Value.Path) != entry.Value.Hash)
            throw new InvalidDataException("Invalid signing checkpoint payload: " + Entry(key));
    }

    internal void Save(string key, string signedPath, string digest)
    {
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) return;
        string destination = Entry(key);
        if (Directory.Exists(destination)) { ValidatePublishedEntry(key); return; }
        string pending = Directory.CreateDirectory(destination + "." + Guid.NewGuid().ToString("N")).FullName;
        string payload = Path.Combine(pending, "payload");
        string record = Path.Combine(pending, "receipt");
        try
        {
            File.Copy(signedPath, payload);
            new FileInfo(payload).IsReadOnly = false;
            var receipt = ProtectedData.Protect(Convert.FromBase64String(digest), Encoding.UTF8.GetBytes(key), DataProtectionScope.CurrentUser);
            File.WriteAllBytes(record, receipt);
            try { Directory.Move(pending, destination); }
            catch (IOException) when (Directory.Exists(destination))
            {
                // A separate callback won the race. Keep its independently timestamped result.
                ValidatePublishedEntry(key);
            }
        }
        finally
        {
            if (Directory.Exists(pending))
            {
                File.Delete(payload);
                File.Delete(record);
                Directory.Delete(pending);
            }
        }
    }
}
