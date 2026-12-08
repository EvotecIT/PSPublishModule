using System.Net.Http;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace PowerForge;

internal static class FrameworkCompatibility
{
    public static T NotNull<T>(T value, string paramName) where T : class
    {
        if (value is null)
            throw new ArgumentNullException(paramName);

        return value;
    }

    public static string NotNullOrWhiteSpace(string value, string paramName)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw new ArgumentException("Value is required.", paramName);

        return value;
    }

    public static string GetSha256Hex(X509Certificate2 certificate)
    {
#if NET472
        using var sha = SHA256.Create();
        var hash = sha.ComputeHash(certificate.RawData);
        return BitConverter.ToString(hash).Replace("-", string.Empty).ToUpperInvariant();
#else
        return certificate.GetCertHashString(HashAlgorithmName.SHA256);
#endif
    }

    public static Task<Stream> ReadAsStreamAsync(HttpContent content, CancellationToken cancellationToken)
    {
#if NET472
        // NET472: HttpContent.ReadAsStreamAsync does not accept a CancellationToken.
        // Cancellation is only checked eagerly before the read begins.
        cancellationToken.ThrowIfCancellationRequested();
        return content.ReadAsStreamAsync();
#else
        return content.ReadAsStreamAsync(cancellationToken);
#endif
    }
}
