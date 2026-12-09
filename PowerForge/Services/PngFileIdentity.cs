using System.Security.Cryptography;

namespace PowerForge;

/// <summary>
/// Reads the hash and pixel size that identify PNG screenshots and store art files.
/// </summary>
internal static class PngFileIdentity
{
    internal static bool TryReadDimensions(string path, out int width, out int height)
    {
        width = 0;
        height = 0;
        var header = new byte[24];
        using var stream = File.OpenRead(path);
        if (stream.Read(header, 0, header.Length) != header.Length)
            return false;
        var signature = new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 };
        if (!header.Take(8).SequenceEqual(signature) ||
            header[12] != (byte)'I' ||
            header[13] != (byte)'H' ||
            header[14] != (byte)'D' ||
            header[15] != (byte)'R')
        {
            return false;
        }

        width = ReadBigEndianInt32(header, 16);
        height = ReadBigEndianInt32(header, 20);
        return width > 0 && height > 0;
    }

    internal static string ComputeSha256(string path)
    {
        using var sha256 = SHA256.Create();
        using var stream = File.OpenRead(path);
        return BitConverter.ToString(sha256.ComputeHash(stream)).Replace("-", string.Empty);
    }

    private static int ReadBigEndianInt32(byte[] value, int offset)
        => value[offset] << 24 |
           value[offset + 1] << 16 |
           value[offset + 2] << 8 |
           value[offset + 3];
}
