using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace PowerForge;

/// <summary>
/// Hashing, path and certificate identity helpers shared by signing evidence, payload inventories and release verifiers.
/// </summary>
internal static class SigningEvidence
{
    /// <summary>Matches a certificate subject against a full distinguished name or a bare common name.</summary>
    internal static bool CertificateSubjectsEqual(string actual, string expected)
    {
        try
        {
            X500DistinguishedName actualName = new(actual);
            if (expected.IndexOf('=') >= 0)
            {
                X500DistinguishedName expectedName = new(expected);
                return actualName.RawData.SequenceEqual(expectedName.RawData);
            }

            string expectedValue = expected.Trim();
            return actualName
                .Decode(X500DistinguishedNameFlags.UseNewLines)
                .Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(component => component.Split(new[] { '=' }, 2))
                .Any(component => component.Length == 2 &&
                                  string.Equals(component[0].Trim(), "CN", StringComparison.OrdinalIgnoreCase) &&
                                  string.Equals(component[1].Trim().Trim('"'), expectedValue, StringComparison.OrdinalIgnoreCase));
        }
        catch (CryptographicException)
        {
            return false;
        }
    }

    /// <summary>Returns the uppercase hexadecimal SHA-256 of a file.</summary>
    internal static string ComputeSha256(string path)
    {
        using var input = File.OpenRead(path);
        using var hash = SHA256.Create();
        return BitConverter.ToString(hash.ComputeHash(input)).Replace("-", string.Empty);
    }

    /// <summary>Returns <paramref name="path"/> relative to <paramref name="root"/> on every target framework.</summary>
    internal static string GetRelativePath(string root, string path)
    {
#if NET472
        return GetRelativePathViaUri(root, path);
#else
        return Path.GetRelativePath(root, path);
#endif
    }

    /// <summary>Computes a relative path through <see cref="Uri"/>, as .NET Framework has no Path.GetRelativePath.</summary>
    internal static string GetRelativePathViaUri(string root, string path)
    {
        var fullRoot = Path.GetFullPath(root);
        var fullPath = Path.GetFullPath(path);
        if (!string.Equals(Path.GetPathRoot(fullRoot), Path.GetPathRoot(fullPath), StringComparison.OrdinalIgnoreCase))
            return fullPath;

        var basePath = fullRoot
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            + Path.DirectorySeparatorChar;
        var baseUri = new Uri(basePath);
        var targetUri = new Uri(fullPath);
        var relativeUri = baseUri.MakeRelativeUri(targetUri);
        if (relativeUri.IsAbsoluteUri)
            return fullPath;
        return Uri.UnescapeDataString(relativeUri.ToString())
            .Replace('/', Path.DirectorySeparatorChar);
    }

    /// <summary>Requires a full 40- or 64-character hexadecimal Git object id.</summary>
    internal static string RequireFullGitObjectId(string? value, string name)
    {
        var normalized = RequireText(value, name);
        if ((normalized.Length != 40 && normalized.Length != 64) || normalized.Any(ch => !Uri.IsHexDigit(ch)))
            throw Invalid($"PowerForge manifest does not contain a full valid {name}.");
        return normalized;
    }

    /// <summary>Removes spaces, uppercases and validates a certificate thumbprint.</summary>
    internal static string NormalizeThumbprint(string? value)
    {
        var normalized = RequireText(value, "signing certificate thumbprint")
            .Replace(" ", string.Empty)
            .ToUpperInvariant();
        if (normalized.Length < 40 || normalized.Any(ch => !Uri.IsHexDigit(ch)))
            throw Invalid("PowerForge signing certificate thumbprint is invalid.");
        return normalized;
    }

    private static string RequireText(string? value, string name)
    {
        var normalized = value?.Trim() ?? string.Empty;
        return normalized.Length > 0 ? normalized : throw new InvalidDataException($"{name} is required.");
    }

    private static InvalidDataException Invalid(string message) => new(message);
}
