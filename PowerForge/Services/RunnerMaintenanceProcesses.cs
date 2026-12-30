using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;

namespace PowerForge;

internal delegate Dictionary<int, RunnerMaintenanceProcess> RunnerMaintenanceProcessReader(out bool incomplete);

internal sealed class RunnerMaintenanceProcess
{
    internal int Id { get; set; }
    internal int ParentId { get; set; }
    internal string Name { get; set; } = string.Empty;
    internal string? Executable { get; set; }
    internal string? CommandLine { get; set; }
    internal long StartTicks { get; set; }
}

internal static partial class RunnerMaintenanceProcesses
{
    internal static FileStream OpenRegularFile(string path)
    {
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);
        // Opening a CLR diagnostic FIFO with the ordinary FileStream constructor waits for a writer.
        var descriptor = Open(path, RuntimeInformation.IsOSPlatform(OSPlatform.OSX) ? 4 : 2048);
        if (descriptor < 0) throw new IOException("File cannot be opened without blocking.");
        var handle = new SafeFileHandle(new IntPtr(descriptor), ownsHandle: true);
        FileStream? stream = null;
        try
        {
            stream = new FileStream(handle, FileAccess.Read);
            if (!stream.CanSeek || Flock(descriptor, 6) != 0) throw new IOException("Special or active file retained.");
            return stream;
        }
        catch
        {
            stream?.Dispose();
            handle.Dispose();
            throw;
        }
    }

    internal static Dictionary<int, RunnerMaintenanceProcess> Read()
        => Read(out _);

    internal static Dictionary<int, RunnerMaintenanceProcess> Read(out bool incomplete)
    {
        incomplete = false;
        var entries = RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? ReadWindows() : ReadUnix();
        foreach (var entry in entries.Values.ToArray())
        {
            if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows) && entry.ParentId == Process.GetCurrentProcess().Id && entry.Name == "ps")
            {
                entries.Remove(entry.Id);
                continue;
            }
            try
            {
                using var process = Process.GetProcessById(entry.Id);
                entry.StartTicks = process.StartTime.ToUniversalTime().Ticks;
                entry.Executable = process.MainModule?.FileName;
            }
            catch (ArgumentException) { entries.Remove(entry.Id); incomplete = true; }
            catch (InvalidOperationException) { entries.Remove(entry.Id); incomplete = true; }
            catch (System.ComponentModel.Win32Exception) { /* Unknown live identities remain blockers. */ }
        }
        return entries;
    }

    internal static bool IsWorker(RunnerMaintenanceProcess entry) => entry.Name.Equals("Runner.Worker", StringComparison.OrdinalIgnoreCase);

    internal static bool IsConsoleHost(RunnerMaintenanceProcess process) => RuntimeInformation.IsOSPlatform(OSPlatform.Windows)
        && process.Name.Equals("conhost", StringComparison.OrdinalIgnoreCase)
        && string.Equals(process.Executable, Path.Combine(Environment.SystemDirectory, "conhost.exe"), StringComparison.OrdinalIgnoreCase);

    internal static HashSet<int> Ancestors(Dictionary<int, RunnerMaintenanceProcess> entries, int id)
    {
        var result = new HashSet<int>();
        while (id > 0 && result.Add(id) && entries.TryGetValue(id, out var entry))
        {
            // Windows can retain a dead parent's PID after that PID belongs to a newer worker.
            if (entries.TryGetValue(entry.ParentId, out var parent) && entry.StartTicks > 0
                && parent.StartTicks > entry.StartTicks) break;
            id = entry.ParentId;
        }
        return result;
    }

    /// <summary>Recognizes the reusable servers an SDK keeps running between builds. They wait for work and never start any.</summary>
    internal static bool IsIdleBuildServer(RunnerMaintenanceProcess process)
    {
        if (!new[] { "dotnet", "MSBuild", "VBCSCompiler" }.Contains(process.Name, StringComparer.OrdinalIgnoreCase)) return false;
        try
        {
            var command = process.CommandLine ?? ReadCommandLine(process.Id);
            bool Has(string value) => command.IndexOf(value, StringComparison.OrdinalIgnoreCase) >= 0;
            var node = Has("nodemode:1") && Has("nodereuse:true");
            if (process.Name.Equals("MSBuild", StringComparison.OrdinalIgnoreCase)) return node;
            // Recent SDKs start the compiler server from its own executable instead of dotnet VBCSCompiler.dll.
            if (process.Name.Equals("VBCSCompiler", StringComparison.OrdinalIgnoreCase))
                return Has("pipename") && IsSdkFile(process.Executable, "Roslyn", "bincore", Path.GetFileName(process.Executable) ?? string.Empty);
            foreach (Match match in Regex.Matches(command, "\"(?<path>[^\"]+)\"|(?<path>[^\\s\"]+)", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100)))
            {
                var path = match.Groups["path"].Value;
                if (path.EndsWith("VBCSCompiler.dll", StringComparison.OrdinalIgnoreCase)) return Has("pipename") && IsSdkFile(path, "Roslyn", "bincore", "VBCSCompiler.dll");
                if (path.EndsWith("MSBuild.dll", StringComparison.OrdinalIgnoreCase)) return node && IsSdkFile(path, "MSBuild.dll");
            }
            return false;
        }
        catch { return false; }
    }

    private static bool IsSdkFile(string? path, params string[] relative)
    {
        if (string.IsNullOrEmpty(path) || !Path.IsPathRooted(path) || !File.Exists(path)) return false;
        var comparison = RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var directory = Path.GetFullPath(path);
        foreach (var name in Enumerable.Reverse(relative))
        {
            if (!string.Equals(Path.GetFileName(directory), name, comparison)) return false;
            directory = Path.GetDirectoryName(directory) ?? string.Empty;
        }
        // directory is now <dotnet root>/sdk/<version>.
        var sdk = Path.GetDirectoryName(directory);
        var root = Path.GetDirectoryName(sdk);
        return string.Equals(Path.GetFileName(sdk), "sdk", comparison) && !string.IsNullOrEmpty(root)
            && (File.Exists(Path.Combine(root!, "dotnet.exe")) || File.Exists(Path.Combine(root!, "dotnet")));
    }

    internal static bool IsBuildProcess(RunnerMaintenanceProcess process) =>
        new[] { "dotnet", "MSBuild", "VBCSCompiler", "testhost", "vstest.console", "pwsh", "powershell", "xcodebuild" }
            .Contains(process.Name, StringComparer.OrdinalIgnoreCase);

    internal static string Run(string executable, string directory, params string[] arguments)
        => Run(executable, directory, TimeSpan.FromSeconds(15), arguments);

    internal static string Run(string executable, string directory, TimeSpan timeout, params string[] arguments)
        => Run(executable, directory, timeout, null, arguments);

    internal static string Run(string executable, string directory, TimeSpan timeout,
        IReadOnlyDictionary<string, string?>? environment, params string[] arguments)
    {
        if (timeout <= TimeSpan.Zero) throw new IOException("Maintenance command execution budget reached.");
        var request = new ProcessRunRequest(executable, directory, arguments, timeout, environment);
        var result = new ProcessRunner(ownProcessTree: true).RunAsync(request).GetAwaiter().GetResult();
        if (result.ExitCode != 0 || result.TimedOut || result.StartFailed)
            throw new IOException($"Maintenance command '{executable}' failed with exit code {result.ExitCode}.");
        return result.StdOut;
    }

    private static Dictionary<int, RunnerMaintenanceProcess> ReadUnix()
    {
        var result = new Dictionary<int, RunnerMaintenanceProcess>();
        foreach (var line in Run("ps", "/", "-axo", "pid=,ppid=,comm=").Split('\n'))
        {
            var parts = line.Trim().Split(new[] { ' ', '\t' }, 3, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length != 3 || !int.TryParse(parts[0], out var pid) || !int.TryParse(parts[1], out var parent)) continue;
            result[pid] = new RunnerMaintenanceProcess { Id = pid, ParentId = parent, Name = NormalizeName(parts[2]) };
        }
        return result;
    }

    private static Dictionary<int, RunnerMaintenanceProcess> ReadWindows()
    {
        var result = new Dictionary<int, RunnerMaintenanceProcess>();
        var snapshot = CreateToolhelp32Snapshot(2, 0);
        if (snapshot == new IntPtr(-1)) throw new System.ComponentModel.Win32Exception();
        try
        {
            var entry = new ProcessEntry { Size = (uint)Marshal.SizeOf<ProcessEntry>() };
            if (!Process32First(snapshot, ref entry)) throw new System.ComponentModel.Win32Exception();
            do
            {
                result[(int)entry.Id] = new RunnerMaintenanceProcess { Id = (int)entry.Id, ParentId = (int)entry.ParentId, Name = NormalizeName(entry.Executable) };
            } while (Process32Next(snapshot, ref entry));
        }
        finally { CloseHandle(snapshot); }
        return result;
    }

    private static string NormalizeName(string path)
    {
        var name = Path.GetFileName(path);
        return name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name.Substring(0, name.Length - 4) : name;
    }

    // Linux separates arguments with NUL. Quote the ones with spaces so a path stays in one piece, as in a Windows command line.
    internal static string JoinArguments(string value) => string.Join(" ",
        value.TrimEnd('\0').Split('\0').Select(argument => argument.IndexOf(' ') >= 0 ? "\"" + argument + "\"" : argument));

    private static string ReadCommandLine(int id)
    {
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux)) return JoinArguments(File.ReadAllText($"/proc/{id}/cmdline"));
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) return Run("ps", "/", "-p", id.ToString(), "-o", "command=");
        var process = OpenProcess(0x1000, false, id);
        if (process == IntPtr.Zero) throw new System.ComponentModel.Win32Exception();
        IntPtr buffer = IntPtr.Zero;
        try
        {
            NtQueryInformationProcess(process, 60, IntPtr.Zero, 0, out var length);
            if (length <= 0 || length > 1024 * 1024) throw new IOException("Invalid process command-line length.");
            buffer = Marshal.AllocHGlobal(length);
            if (NtQueryInformationProcess(process, 60, buffer, length, out _) != 0) throw new IOException("Process command line is unavailable.");
            var value = Marshal.PtrToStructure<UnicodeString>(buffer);
            return Marshal.PtrToStringUni(value.Buffer, value.Length / 2) ?? string.Empty;
        }
        finally
        {
            if (buffer != IntPtr.Zero) Marshal.FreeHGlobal(buffer);
            CloseHandle(process);
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ProcessEntry
    {
        public uint Size, Usage, Id;
        public IntPtr Heap;
        public uint Module, Threads, ParentId;
        public int Priority;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string Executable;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct UnicodeString { public ushort Length, MaximumLength; public IntPtr Buffer; }

    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint id);
    [DllImport("kernel32.dll", EntryPoint = "Process32FirstW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)] private static extern bool Process32First(IntPtr snapshot, ref ProcessEntry entry);
    [DllImport("kernel32.dll", EntryPoint = "Process32NextW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)] private static extern bool Process32Next(IntPtr snapshot, ref ProcessEntry entry);
    [DllImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool CloseHandle(IntPtr handle);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, int id);
    [DllImport("ntdll.dll")] private static extern int NtQueryInformationProcess(IntPtr process, int informationClass, IntPtr information, int length, out int returnedLength);
    [DllImport("libc", EntryPoint = "open", SetLastError = true)] private static extern int Open(string path, int flags);
    [DllImport("libc", EntryPoint = "flock", SetLastError = true)] private static extern int Flock(int descriptor, int operation);
}
