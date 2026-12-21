namespace PowerForge;

public sealed partial class DotNetNuGetClient
{
    // The configuration root and the publisher's account are trusted. Restrict
    // private copies independently of the source permissions and hash cache.
    private sealed class StagedPair(string package, Action verify)
    {
        internal string Package => package;
        internal string Symbols => Path.ChangeExtension(package, ".snupkg")!;

        internal void Verify()
        {
            verify();
#if NET8_0_OR_GREATER
            if (!OperatingSystem.IsWindows() &&
                (File.GetUnixFileMode(Path.GetDirectoryName(package)!) != DirectoryRead ||
                 File.GetUnixFileMode(package) != UnixFileMode.UserRead ||
                 File.GetUnixFileMode(Symbols) != UnixFileMode.UserRead))
                throw new InvalidOperationException("Staged NuGet package permissions changed before upload.");
#endif
        }

#if NET8_0_OR_GREATER
        private const UnixFileMode DirectoryRead = UnixFileMode.UserRead | UnixFileMode.UserExecute;
#endif

        internal static void CreateDirectory(string directory)
        {
#if NET8_0_OR_GREATER
            if (!OperatingSystem.IsWindows())
            {
                Directory.CreateDirectory(directory, DirectoryRead | UnixFileMode.UserWrite);
                return;
            }
#else
            if (!RuntimePlatform.IsWindows) throw new PlatformNotSupportedException("Private NuGet staging requires Windows or modern .NET.");
#endif
            Directory.CreateDirectory(directory);
        }

        internal static void Seal(string directory, string primary, string symbols)
        {
#if NET8_0_OR_GREATER
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(primary, UnixFileMode.UserRead);
                File.SetUnixFileMode(symbols, UnixFileMode.UserRead);
                File.SetUnixFileMode(directory, DirectoryRead);
            }
#endif
        }

        internal static void AllowCleanup(string directory)
        {
#if NET8_0_OR_GREATER
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(directory, DirectoryRead | UnixFileMode.UserWrite);
#endif
        }
    }
}
