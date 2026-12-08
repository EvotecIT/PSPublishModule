namespace PowerForge;

/// <summary>Explicit operating-system native ABI imports trusted for reviewed .NET runtime-pack callers.</summary>
internal static class PowerShellTargetNativeAbiCatalog
{
    private static readonly HashSet<string> WindowsLibraries = new(StringComparer.OrdinalIgnoreCase)
    {
        "advapi32.dll", "bcrypt.dll", "crypt32.dll", "dbghelp.dll",
        "httpapi.dll", "iphlpapi.dll", "kernel32.dll", "mi.dll", "mimofcodec.dll", "msvcrt.dll", "mswsock.dll", "ncrypt.dll", "netapi32.dll", "normaliz.dll", "ntdll.dll", "ole32.dll",
        "oleaut32.dll", "powrprof.dll", "psapi.dll", "rpcrt4.dll", "secur32.dll", "shell32.dll", "shlwapi.dll", "sspicli.dll",
        "ucrtbase.dll", "user32.dll", "userenv.dll", "version.dll", "websocket.dll", "winhttp.dll", "winmm.dll", "wldap32.dll", "ws2_32.dll", "xolehlp.dll",
        // Microsoft.VisualBasic.Core uses these extensionless Windows loader names.
        "kernel32", "oleaut32", "user32"
    };

    private static readonly HashSet<string> LinuxLibraries = new(StringComparer.Ordinal)
    {
        "ld-linux-x86-64.so.2", "libc.so.6", "libdl.so.2", "libgcc_s.so.1",
        "libm.so.6", "libpthread.so.0", "librt.so.1", "libstdc++.so.6"
    };

    private static readonly HashSet<string> LinuxManagedAliases = new(StringComparer.Ordinal)
    {
        "libc", "libc.so", "libdl", "libm", "libpthread", "librt"
    };

    private static readonly HashSet<string> MacLibraries = new(StringComparer.Ordinal)
    {
        "/usr/lib/libSystem.B.dylib", "libSystem.B.dylib", "libc", "libobjc.A.dylib",
        // Exact system paths declared by the macOS .NET runtime pack.
        "libSystem.dylib", "/usr/lib/libproc.dylib", "/usr/lib/libobjc.dylib",
        // The macOS NativeAOT linker records these OS-provided libraries by install name.
        "/usr/lib/libobjc.A.dylib", "/usr/lib/libicucore.A.dylib",
        "/usr/lib/swift/libswiftCore.dylib", "/usr/lib/swift/libswiftFoundation.dylib"
    };

    internal static bool Contains(string runtimeIdentifier, string import)
    {
        if (string.IsNullOrWhiteSpace(runtimeIdentifier) || string.IsNullOrWhiteSpace(import)) return false;
        if (runtimeIdentifier.StartsWith("win-", StringComparison.OrdinalIgnoreCase))
            return WindowsLibraries.Contains(import) ||
                   import.StartsWith("api-ms-win-", StringComparison.OrdinalIgnoreCase) ||
                   import.StartsWith("ext-ms-win-", StringComparison.OrdinalIgnoreCase);
        if (runtimeIdentifier.StartsWith("linux-", StringComparison.OrdinalIgnoreCase))
            return LinuxLibraries.Contains(import) || LinuxManagedAliases.Contains(import);
        if (runtimeIdentifier.StartsWith("osx-", StringComparison.OrdinalIgnoreCase))
            return MacLibraries.Contains(import) || import.StartsWith("/System/Library/Frameworks/", StringComparison.Ordinal);
        return false;
    }

    /// <summary>ELF DT_NEEDED imports must name a loadable target SONAME, without managed runtime aliases.</summary>
    internal static bool ContainsNativeImport(string runtimeIdentifier, string import)
    {
        if (string.IsNullOrWhiteSpace(runtimeIdentifier) || string.IsNullOrWhiteSpace(import)) return false;
        if (runtimeIdentifier.StartsWith("linux-", StringComparison.OrdinalIgnoreCase))
            return LinuxLibraries.Contains(import);
        return Contains(runtimeIdentifier, import);
    }
}
