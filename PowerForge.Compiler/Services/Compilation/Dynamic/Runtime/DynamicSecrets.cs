#nullable enable
using System.Collections;
using System.Globalization;
using System.Net;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.Cryptography;
using System.Text;

namespace PowerForge.Generated.Dynamic;

/// <summary>A user name with a password, as Get-Credential returns it.</summary>
internal sealed class PSCredential : IRow
{
    private PSCredential() => Password = null!;

    public PSCredential(string userName, SecureString password)
    {
        if (string.IsNullOrEmpty(userName)) throw new ArgumentException("Cannot process argument because the value of argument \"userName\" is not valid. Change the value of the \"userName\" argument and run the operation again.");
        (UserName, Password) = (userName, password ?? throw new ArgumentNullException(nameof(password)));
    }

    public static PSCredential Empty { get; } = new();
    public string? UserName { get; }
    public SecureString Password { get; }

    public NetworkCredential? GetNetworkCredential()
    {
        if (UserName is null) return null;
        var slash = UserName.IndexOf('\\');
        return slash < 0 ? new(UserName, Password) : new(UserName[(slash + 1)..], Password, UserName[..slash]);
    }

    public override string ToString() => "System.Management.Automation.PSCredential";
    string? IRow.Header => $"{"UserName".PadRight(Math.Max(8, UserName?.Length ?? 0))} {"Password",28}";
    string IRow.Row() => $"{(UserName ?? "").PadRight(8)} {"System.Security.SecureString",28}";
}

internal static class Secrets
{
    private const string Header = "76492d1116743f0423413b16050a5345";

    internal static SecureString Protect(string text)
    {
        var result = new SecureString();
        foreach (var letter in text) result.AppendChar(letter);
        result.MakeReadOnly();
        return result;
    }

    internal static string Reveal(SecureString text)
    {
        var copy = Marshal.SecureStringToGlobalAllocUnicode(text);
        try { return Marshal.PtrToStringUni(copy, text.Length); }
        finally { Marshal.ZeroFreeGlobalAllocUnicode(copy); }
    }

    /// <summary>Reads a password without showing it.</summary>
    internal static SecureString Read()
    {
        var result = new SecureString();
        if (Console.IsInputRedirected) { result = Protect(Console.In.ReadLine() ?? ""); return result; }
        while (Console.ReadKey(intercept: true) is { Key: not ConsoleKey.Enter } key)
        {
            if (key.Key == ConsoleKey.Backspace) { if (result.Length > 0) { result.RemoveAt(result.Length - 1); Console.Out.Write("\b \b"); } }
            else if (key.KeyChar != 0) { result.AppendChar(key.KeyChar); Console.Out.Write('*'); }
        }
        Console.Out.WriteLine();
        result.MakeReadOnly();
        return result;
    }

    /// <summary>The text form of a password: bound to the user of this computer, or encrypted with a key.</summary>
    internal static string Encrypt(SecureString text, byte[]? key)
    {
        var plain = Encoding.Unicode.GetBytes(Reveal(text));
        try
        {
            if (key is null) return Convert.ToHexString(OperatingSystem.IsWindows() ? Local(plain, protect: true) : plain).ToLowerInvariant();
            using var cipher = Aes.Create();
            cipher.Key = key;
            var content = Convert.ToHexString(cipher.EncryptCbc(plain, cipher.IV)).ToLowerInvariant();
            return Header + Convert.ToBase64String(Encoding.Unicode.GetBytes($"2|{Convert.ToBase64String(cipher.IV)}|{content}"));
        }
        finally { CryptographicOperations.ZeroMemory(plain); }
    }

    internal static SecureString Decrypt(string text, byte[]? key)
    {
        byte[] plain;
        if (key is null)
        {
            var data = Convert.FromHexString(text.Trim());
            plain = OperatingSystem.IsWindows() ? Local(data, protect: false) : data;
        }
        else
        {
            if (!text.StartsWith(Header, StringComparison.OrdinalIgnoreCase)) throw new FormatException("Input string was not in a correct format.");
            var parts = Encoding.Unicode.GetString(Convert.FromBase64String(text[Header.Length..])).Split('|');
            if (parts.Length != 3 || parts[0] != "2") throw new FormatException("Input string was not in a correct format.");
            using var cipher = Aes.Create();
            cipher.Key = key;
            plain = cipher.DecryptCbc(Convert.FromHexString(parts[2]), Convert.FromBase64String(parts[1]));
        }
        try { return Protect(Encoding.Unicode.GetString(plain)); }
        finally { CryptographicOperations.ZeroMemory(plain); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Blob { public int Size; public IntPtr Data; }

    [DllImport("crypt32.dll", SetLastError = true)] private static extern bool CryptProtectData(ref Blob input, IntPtr description, IntPtr entropy, IntPtr reserved, IntPtr prompt, int flags, out Blob output);
    [DllImport("crypt32.dll", SetLastError = true)] private static extern bool CryptUnprotectData(ref Blob input, IntPtr description, IntPtr entropy, IntPtr reserved, IntPtr prompt, int flags, out Blob output);
    [DllImport("kernel32.dll")] private static extern IntPtr LocalFree(IntPtr memory);

    /// <summary>Windows encrypts for the current user. A program must never show a window for it.</summary>
    private static byte[] Local(byte[] data, bool protect)
    {
        const int NoWindow = 1;
        var input = new Blob { Size = data.Length, Data = Marshal.AllocHGlobal(Math.Max(1, data.Length)) };
        try
        {
            Marshal.Copy(data, 0, input.Data, data.Length);
            if (!(protect ? CryptProtectData(ref input, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, NoWindow, out var output) : CryptUnprotectData(ref input, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, NoWindow, out output)))
                throw new CryptographicException(Marshal.GetLastPInvokeError());
            var result = new byte[output.Size];
            Marshal.Copy(output.Data, result, 0, output.Size);
            for (var index = 0; index < output.Size; index++) Marshal.WriteByte(output.Data, index, 0);
            LocalFree(output.Data);
            return result;
        }
        finally
        {
            for (var index = 0; index < data.Length; index++) Marshal.WriteByte(input.Data, index, 0);
            Marshal.FreeHGlobal(input.Data);
        }
    }
}

internal sealed partial class CommandStage
{
    /// <summary>A key given as bytes, or as a password of 16, 24 or 32 bytes.</summary>
    private byte[]? Key()
    {
        if (this["SecureKey"] is SecureString secret) return Encoding.Unicode.GetBytes(Secrets.Reveal(secret));
        return Has("Key") ? (byte[])Ps.Convert(this["Key"], typeof(byte[])) : null;
    }

    private void ToSecure(object? value)
    {
        var text = Ps.Str(value);
        if (text.Length == 0) throw new RuntimeException($"Cannot bind argument to parameter 'String' because it is {(value is null ? "null" : "an empty string")}.");
        try { Next.Write(On("AsPlainText") ? Secrets.Protect(text) : Secrets.Decrypt(text, Key())); }
        catch (Exception error) when (error is FormatException or CryptographicException) { throw new RuntimeException(error is FormatException ? $"The input string '{text}' was not in a correct format." : error.Message, error); }
    }

    private void FromSecure(object? value)
    {
        if (value is not SecureString text) throw new RuntimeException("Cannot bind argument to parameter 'SecureString' because it is null.");
        Next.Write(On("AsPlainText") ? Secrets.Reveal(text) : Secrets.Encrypt(text, Key()));
    }

    private void AskCredential()
    {
        if (this["Credential"] is PSCredential ready) { Next.Write(ready); return; }
#if WINDOWLESS
        throw new RuntimeException("This program has no console, so Get-Credential cannot ask anything.");
#else
        var name = Ps.Str(this["UserName"] ?? this["Credential"]);
        Console.Out.WriteLine();
        Console.Out.WriteLine(Has("Title") ? Ps.Str(this["Title"]) : "PowerShell credential request");
        Console.Out.WriteLine(Has("Message") ? Ps.Str(this["Message"]) : "Enter your credentials.");
        if (name.Length == 0)
        {
            Console.Out.Write("User: ");
            name = Console.In.ReadLine() ?? "";
            if (name.Length == 0) throw new RuntimeException("Cannot process command because of one or more missing mandatory parameters: Credential.");
        }
        Console.Out.Write($"Password for user {name}: ");
        Next.Write(new PSCredential(name, Secrets.Read()));
        Console.Out.WriteLine();
#endif
    }
}
