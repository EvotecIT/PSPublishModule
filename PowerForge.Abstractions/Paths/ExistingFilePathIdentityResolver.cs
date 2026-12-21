using Microsoft.Win32.SafeHandles;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

namespace PowerForge;

/// <summary>
/// Resolves an existing file to a stable physical identity so aliases are projected and written once.
/// </summary>
internal static class ExistingFilePathIdentityResolver
{
    /// <summary>Inspects a Unix pathname without opening a FIFO/device; callers explicitly opt into following symbolic links.</summary>
    internal static bool IsRegularUnixFile(string path, bool followSymbolicLinks = false)
    {
#if NET8_0_OR_GREATER
        UnixFileStatus status;
        if ((followSymbolicLinks ? SystemNativeStat(path, out status) : SystemNativeLStat(path, out status)) != 0)
            throw new Win32Exception(Marshal.GetLastWin32Error());
        return (status.Mode & 0xF000) == 0x8000;
#else
        throw new PlatformNotSupportedException("Unix file type inspection is unavailable on this runtime.");
#endif
    }

    /// <summary>
    /// Returns an operating-system file identity that is shared by every symbolic-link or hard-link alias.
    /// </summary>
    /// <param name="path">Existing file whose identity should be resolved.</param>
    /// <returns>A volume/device-qualified file identifier suitable for in-process equality checks.</returns>
    internal static string Resolve(string path)
        => ResolveStatus(path).Identity;

    /// <summary>
    /// Returns the physical identity and metadata-change token for an existing file.
    /// </summary>
    internal static ExistingFilePhysicalStatus ResolveStatus(string path)
    {
        var fullPath = System.IO.Path.GetFullPath(path);
        using var stream = new FileStream(
            fullPath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete);

        if (System.IO.Path.DirectorySeparatorChar == '\\')
            return ReadWindowsFileStatus(stream.SafeFileHandle);

#if NET8_0_OR_GREATER
        return ReadUnixFileStatus(stream.SafeFileHandle);
#else
        throw new PlatformNotSupportedException("Physical file identity is not available for this runtime and operating system.");
#endif
    }

    /// <summary>
    /// Returns the physical identity and metadata-change token for an existing
    /// directory without following a later pathname replacement.
    /// </summary>
    internal static ExistingFilePhysicalStatus ResolveDirectoryStatus(string path)
    {
        var fullPath = System.IO.Path.GetFullPath(path);
        SafeFileHandle handle;
        if (System.IO.Path.DirectorySeparatorChar == '\\')
        {
            const uint fileFlagBackupSemantics = 0x02000000;
            handle = CreateFileForDirectory(
                fullPath,
                0,
                FileShare.Read | FileShare.Write | FileShare.Delete,
                IntPtr.Zero,
                FileMode.Open,
                fileFlagBackupSemantics,
                IntPtr.Zero);
        }
        else
        {
#if NET8_0_OR_GREATER
            var descriptor = OpenUnixDirectory(fullPath, 0);
            handle = new SafeFileHandle(new IntPtr(descriptor), ownsHandle: true);
#else
            throw new PlatformNotSupportedException(
                "Physical directory identity is not available for this runtime and operating system.");
#endif
        }

        using (handle)
        {
            if (handle.IsInvalid)
                throw new Win32Exception(Marshal.GetLastWin32Error());
            return System.IO.Path.DirectorySeparatorChar == '\\'
                ? ReadWindowsFileStatus(handle)
#if NET8_0_OR_GREATER
                : ReadUnixFileStatus(handle);
#else
                : throw new PlatformNotSupportedException(
                    "Physical directory identity is not available for this runtime and operating system.");
#endif
        }
    }

    /// <summary>Returns physical status for an already-open file without resolving its pathname again.</summary>
    internal static ExistingFilePhysicalStatus ResolveStatus(SafeFileHandle handle)
    {
        if (handle is null || handle.IsInvalid || handle.IsClosed)
            throw new ArgumentException("An open file handle is required.", nameof(handle));
        if (System.IO.Path.DirectorySeparatorChar == '\\')
            return ReadWindowsFileStatus(handle);
#if NET8_0_OR_GREATER
        return ReadUnixFileStatus(handle);
#else
        throw new PlatformNotSupportedException("Physical file identity is not available for this runtime and operating system.");
#endif
    }

    /// <summary>Returns the hard-link count for an already-open regular file.</summary>
    internal static int ResolveHardLinkCount(SafeFileHandle handle)
    {
        if (handle is null || handle.IsInvalid || handle.IsClosed)
            throw new ArgumentException("An open file handle is required.", nameof(handle));
        if (System.IO.Path.DirectorySeparatorChar == '\\')
        {
            if (!GetFileInformationByHandle(handle, out var information))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            return checked((int)information.NumberOfLinks);
        }
        throw new PlatformNotSupportedException(
            "Open-handle hard-link inspection is available only on Windows; use the path batch inspector on Unix.");
    }

    internal readonly struct ExistingFilePhysicalStatus
    {
        internal ExistingFilePhysicalStatus(string identity, string changeToken)
        {
            Identity = identity;
            ChangeToken = changeToken;
        }

        internal string Identity { get; }

        internal string ChangeToken { get; }

        internal string MutationIdentity => $"{Identity}:{ChangeToken}";
    }

    /// <summary>
    /// Returns the number of physical path aliases for each regular file without following repository or archive metadata.
    /// </summary>
    internal static IReadOnlyList<int> ResolveHardLinkCounts(IReadOnlyList<string> paths)
    {
        if (paths.Count == 0)
            return Array.Empty<int>();
        if (System.IO.Path.DirectorySeparatorChar == '\\')
        {
            return paths.Select(path =>
            {
                using var stream = new FileStream(
                    path,
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete);
                if (!GetFileInformationByHandle(stream.SafeFileHandle, out var information))
                    throw new Win32Exception(Marshal.GetLastWin32Error());
                return checked((int)information.NumberOfLinks);
            }).ToArray();
        }

#if NET8_0_OR_GREATER
        const int batchSize = 64;
        var executable = "/usr/bin/stat";
        var counts = new List<int>(paths.Count);
        for (var offset = 0; offset < paths.Count; offset += batchSize)
        {
            var batch = paths.Skip(offset).Take(batchSize).ToArray();
            var arguments = new List<string>
            {
                OperatingSystem.IsMacOS() ? "-f" : "-c",
                OperatingSystem.IsMacOS() ? "%l" : "%h"
            };
            arguments.AddRange(batch);
            var result = new ProcessRunner().RunAsync(new ProcessRunRequest(
                    executable,
                    Directory.GetCurrentDirectory(),
                    arguments,
                    TimeSpan.FromMinutes(1),
                    AppleTrustedExecutionEnvironment.Create(),
                    captureOutput: true,
                    captureError: true,
                    inheritEnvironment: false))
                .GetAwaiter()
                .GetResult();
            if (!result.Succeeded)
                throw new InvalidOperationException($"Failed to inspect private artifact hard-link counts: {result.StdErr}".Trim());
            var batchCounts = result.StdOut
                .Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(value => int.TryParse(value.Trim(), out var count) ? count : -1)
                .ToArray();
            if (batchCounts.Length != batch.Length || batchCounts.Any(static count => count < 0))
                throw new InvalidOperationException("The private artifact hard-link inspection returned an incomplete result.");
            counts.AddRange(batchCounts);
        }
        return counts;
#else
        throw new PlatformNotSupportedException("Hard-link inspection is not available for this runtime and operating system.");
#endif
    }

    /// <summary>
    /// Captures one private regular file's physical identity and rejects any second pathname to the same bytes.
    /// </summary>
    internal static string CapturePrivateFileMutationIdentity(string path, string description)
    {
        var fullPath = System.IO.Path.GetFullPath(path);
        var hardLinkCount = ResolveHardLinkCounts(new[] { fullPath })[0];
        if (hardLinkCount != 1)
        {
            throw new InvalidOperationException(
                $"The {description} has {hardLinkCount} hard links. Private release snapshots require one pathname per regular file.");
        }
        return ResolveStatus(fullPath).MutationIdentity;
    }

    /// <summary>Captures a private Unix link's own inode, change token and target text without following it.</summary>
    internal static string CapturePrivateSymbolicLinkMutationIdentity(string path, string description)
    {
#if NET8_0_OR_GREATER
        if (OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("Private symbolic-link identity requires Unix lstat.");
        var fullPath = System.IO.Path.GetFullPath(path);
        if (SystemNativeLStat(fullPath, out var before) != 0)
            throw new Win32Exception(Marshal.GetLastWin32Error());
        if ((before.Mode & 0xF000) != 0xA000 || ResolveHardLinkCounts(new[] { fullPath })[0] != 1)
            throw new InvalidOperationException($"The {description} must be one private symbolic link: {fullPath}");
        var target = new FileInfo(fullPath).LinkTarget;
        if (string.IsNullOrEmpty(target))
            throw new InvalidOperationException($"The {description} has no readable symbolic-link target: {fullPath}");
        if (SystemNativeLStat(fullPath, out var after) != 0)
            throw new Win32Exception(Marshal.GetLastWin32Error());
        var identity = FormatUnixFileStatus(before).MutationIdentity;
        if ((after.Mode & 0xF000) != 0xA000 ||
            !identity.Equals(FormatUnixFileStatus(after).MutationIdentity, StringComparison.Ordinal))
            throw new InvalidOperationException($"The {description} changed while its symbolic-link identity was captured: {fullPath}");
        return $"symlink:{identity}:{target.Length}:{target}";
#else
        throw new PlatformNotSupportedException("Private symbolic-link identity requires .NET 8 or newer.");
#endif
    }

    private static ExistingFilePhysicalStatus ReadWindowsFileStatus(SafeFileHandle handle)
    {
        var identity = ReadWindowsFileIdentity(handle);
        if (!GetFileBasicInformationByHandleEx(
                handle,
                WindowsFileInfoByHandleClass.FileBasicInfo,
                out var information,
                checked((uint)Marshal.SizeOf<WindowsFileBasicInfo>())))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        var changeToken = $"{information.ChangeTime:X16}";
        return new ExistingFilePhysicalStatus(identity, changeToken);
    }

    private static string ReadWindowsFileIdentity(SafeFileHandle handle)
    {
        if (GetFileInformationByHandleEx(
                handle,
                WindowsFileInfoByHandleClass.FileIdInfo,
                out var information,
                checked((uint)Marshal.SizeOf<WindowsFileIdInfo>())))
        {
            return FormatWindowsFileIdentity(
                information.VolumeSerialNumber,
                information.FileId.Part0,
                information.FileId.Part1);
        }

        var extendedIdentityError = Marshal.GetLastWin32Error();
        if (!CanUseLegacyWindowsFileIdentity(handle))
            throw new Win32Exception(extendedIdentityError);
        if (!GetFileInformationByHandle(handle, out var legacyInformation))
            throw new Win32Exception(Marshal.GetLastWin32Error());

        return $"windows-legacy:{legacyInformation.VolumeSerialNumber:X8}:" +
               $"{legacyInformation.FileIndexHigh:X8}{legacyInformation.FileIndexLow:X8}";
    }

    /// <summary>
    /// Formats the volume-qualified 128-bit Windows file identifier without discarding ReFS identity bits.
    /// </summary>
    internal static string FormatWindowsFileIdentity(ulong volumeSerialNumber, ulong identifierPart0, ulong identifierPart1)
        => $"windows:{volumeSerialNumber:X16}:{identifierPart0:X16}{identifierPart1:X16}";

    internal static bool IsNtfsVolume(SafeFileHandle handle)
    {
        var name = new StringBuilder(32);
        return GetVolumeInformationByHandle(handle, null, 0, out _, out _, out _, name, (uint)name.Capacity)
            && string.Equals(name.ToString(), "NTFS", StringComparison.OrdinalIgnoreCase);
    }

    private static bool CanUseLegacyWindowsFileIdentity(SafeFileHandle handle)
    {
        try
        {
            var fileSystemName = new StringBuilder(32);
            if (!GetVolumeInformationByHandle(
                    handle,
                    null,
                    0,
                    out _,
                    out _,
                    out _,
                    fileSystemName,
                    checked((uint)fileSystemName.Capacity)))
            {
                return false;
            }

            return IsLegacyWindowsFileIdentitySafe(fileSystemName.ToString(), volumeInformationApiUnavailable: false);
        }
        catch (EntryPointNotFoundException)
        {
            // An unavailable volume-handle API implies an OS old enough to predate ReFS.
            return IsLegacyWindowsFileIdentitySafe(null, volumeInformationApiUnavailable: true);
        }
    }

    /// <summary>
    /// Limits the legacy 64-bit Windows file identifier to systems and filesystems where ReFS collisions cannot occur.
    /// </summary>
    internal static bool IsLegacyWindowsFileIdentitySafe(string? fileSystemName, bool volumeInformationApiUnavailable)
        => volumeInformationApiUnavailable ||
           (!string.IsNullOrWhiteSpace(fileSystemName) &&
            !string.Equals(fileSystemName, "ReFS", StringComparison.OrdinalIgnoreCase));

#if NET8_0_OR_GREATER
    private static ExistingFilePhysicalStatus ReadUnixFileStatus(SafeFileHandle handle)
    {
        if (SystemNativeFStat(handle, out var status) != 0)
            throw new Win32Exception(Marshal.GetLastWin32Error());
        return FormatUnixFileStatus(status);
    }

    private static ExistingFilePhysicalStatus FormatUnixFileStatus(UnixFileStatus status)
    {
        var identity = $"unix:{unchecked((ulong)status.Device):X16}:{unchecked((ulong)status.Inode):X16}";
        var changeToken = $"{status.ChangeTime:X16}:{status.ChangeTimeNanoseconds:X16}";
        return new ExistingFilePhysicalStatus(identity, changeToken);
    }
#endif

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowsFileId128
    {
        internal ulong Part0;
        internal ulong Part1;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowsFileIdInfo
    {
        internal ulong VolumeSerialNumber;
        internal WindowsFileId128 FileId;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowsFileTime
    {
        internal uint LowDateTime;
        internal uint HighDateTime;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowsFileInformation
    {
        internal uint FileAttributes;
        internal WindowsFileTime CreationTime;
        internal WindowsFileTime LastAccessTime;
        internal WindowsFileTime LastWriteTime;
        internal uint VolumeSerialNumber;
        internal uint FileSizeHigh;
        internal uint FileSizeLow;
        internal uint NumberOfLinks;
        internal uint FileIndexHigh;
        internal uint FileIndexLow;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowsFileBasicInfo
    {
        internal long CreationTime;
        internal long LastAccessTime;
        internal long LastWriteTime;
        internal long ChangeTime;
        internal uint FileAttributes;
    }

    private enum WindowsFileInfoByHandleClass
    {
        FileBasicInfo = 0,
        FileIdInfo = 18
    }

#if NET8_0_OR_GREATER
    // System.Native exposes one normalized FileStatus ABI across .NET's supported Unix platforms.
    [StructLayout(LayoutKind.Sequential)]
    private struct UnixFileStatus
    {
        internal int Flags;
        internal int Mode;
        internal uint UserId;
        internal uint GroupId;
        internal long Size;
        internal long AccessTime;
        internal long AccessTimeNanoseconds;
        internal long ModificationTime;
        internal long ModificationTimeNanoseconds;
        internal long ChangeTime;
        internal long ChangeTimeNanoseconds;
        internal long BirthTime;
        internal long BirthTimeNanoseconds;
        internal long Device;
        internal long RawDevice;
        internal long Inode;
        internal uint UserFlags;
        // System.Native FileStatus ends at UserFlags; the remaining bytes are ABI padding.
    }
#endif

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandleEx(
        SafeFileHandle file,
        WindowsFileInfoByHandleClass fileInformationClass,
        out WindowsFileIdInfo information,
        uint bufferSize);

    [DllImport("kernel32.dll", EntryPoint = "GetFileInformationByHandleEx", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileBasicInformationByHandleEx(
        SafeFileHandle file,
        WindowsFileInfoByHandleClass fileInformationClass,
        out WindowsFileBasicInfo information,
        uint bufferSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandle(
        SafeFileHandle file,
        out WindowsFileInformation information);

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileForDirectory(
        string fileName,
        uint desiredAccess,
        FileShare shareMode,
        IntPtr securityAttributes,
        FileMode creationDisposition,
        uint flagsAndAttributes,
        IntPtr templateFile);

#if NET8_0_OR_GREATER
    [DllImport("libc", EntryPoint = "open", SetLastError = true)]
    private static extern int OpenUnixDirectory(string path, int flags);
#endif

    [DllImport("kernel32.dll", EntryPoint = "GetVolumeInformationByHandleW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetVolumeInformationByHandle(
        SafeFileHandle file,
        StringBuilder? volumeName,
        uint volumeNameSize,
        out uint volumeSerialNumber,
        out uint maximumComponentLength,
        out uint fileSystemFlags,
        StringBuilder fileSystemName,
        uint fileSystemNameSize);

#if NET8_0_OR_GREATER
    [DllImport("System.Native", EntryPoint = "SystemNative_FStat", SetLastError = true)]
    private static extern int SystemNativeFStat(
        SafeFileHandle file,
        out UnixFileStatus status);

    [DllImport("System.Native", EntryPoint = "SystemNative_LStat", SetLastError = true)]
    private static extern int SystemNativeLStat(
        [MarshalAs(UnmanagedType.LPUTF8Str)] string path,
        out UnixFileStatus status);

    [DllImport("System.Native", EntryPoint = "SystemNative_Stat", SetLastError = true)]
    private static extern int SystemNativeStat(
        [MarshalAs(UnmanagedType.LPUTF8Str)] string path,
        out UnixFileStatus status);
#endif
}
