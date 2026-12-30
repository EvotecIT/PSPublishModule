#nullable enable
using System.Collections;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;

namespace PowerForge.Generated.Dynamic;

/// <summary>The properties and the layout that PowerShell gives a process.</summary>
internal static class Processes
{
    internal const string Header = " NPM(K)    PM(M)      WS(M)     CPU(s)      Id  SI ProcessName";

    /// <summary>The properties that PowerShell adds.</summary>
    internal static readonly string[] Names = { "Name", "SI", "Handles", "VM", "WS", "PM", "NPM", "CPU", "Path", "Company", "FileVersion", "ProductVersion", "Description", "Product" };

    internal static bool Member(Process process, string name, out object? value)
    {
        FileVersionInfo? Version() => process.MainModule?.FileVersionInfo;
        Func<object?>? read = name.ToLowerInvariant() switch
        {
            "name" => () => process.ProcessName, "si" => () => process.SessionId, "handles" => () => process.HandleCount,
            "vm" => () => process.VirtualMemorySize64, "ws" => () => process.WorkingSet64, "pm" => () => process.PagedMemorySize64, "npm" => () => process.NonpagedSystemMemorySize64,
            "cpu" => () => process.TotalProcessorTime.TotalSeconds, "path" => () => process.MainModule?.FileName,
            "company" => () => Version()?.CompanyName, "fileversion" => () => Version()?.FileVersion, "productversion" => () => Version()?.ProductVersion, "description" => () => Version()?.FileDescription, "product" => () => Version()?.ProductName,
            "commandline" or "parent" => throw RuntimeException.Unsupported($"The property '{name}' of a process is not supported in a compiled script."),
            _ => null
        };
        value = null;
        if (read is null) return false;
        // What another user's process does not reveal, and what one that has ended no longer has, is empty.
        try { value = read(); }
        catch (Exception error) when (error is InvalidOperationException or Win32Exception or NotSupportedException) { }
        return true;
    }

    internal static string Row(Process process)
    {
        double Get(string name) => Member(process, name, out var value) && value is not null ? (double)Ps.Convert(value, typeof(double)) : 0;
        var culture = CultureInfo.CurrentCulture;
        return $"{(long)(Get("npm") / 1024),7} {(Get("pm") / 1048576).ToString("N2", culture),8} {(Get("ws") / 1048576).ToString("N2", culture),10} {Get("cpu").ToString("N2", culture),10} {process.Id,7} {Get("si"),3} {process.ProcessName}";
    }

    /// <summary>Waits for a process and everything it started, as Start-Process -Wait does. An installer often leaves the work to another process.</summary>
    internal static void WaitForAll(Process process, Action start)
    {
        if (!OperatingSystem.IsWindows()) { start(); process.WaitForExit(); return; }
        var job = CreateJobObject(IntPtr.Zero, IntPtr.Zero);
        try
        {
            start();
            var joined = false;
            // A process that already ended, or that runs as administrator, cannot join. Then only the process itself counts.
            try { joined = job != IntPtr.Zero && AssignProcessToJobObject(job, process.Handle); }
            catch (Exception error) when (error is InvalidOperationException or Win32Exception) { }
            process.WaitForExit();
            while (joined && QueryInformationJobObject(job, 1, out var counts, Marshal.SizeOf<Accounting>(), IntPtr.Zero) && counts.Active > 0) System.Threading.Thread.Sleep(50);
        }
        finally { if (job != IntPtr.Zero) CloseHandle(job); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Accounting { public long User, Kernel, PeriodUser, PeriodKernel; public uint Faults, Total, Active, Terminated; }

    [DllImport("kernel32.dll", EntryPoint = "CreateJobObjectW")] private static extern IntPtr CreateJobObject(IntPtr security, IntPtr name);
    [DllImport("kernel32.dll")] private static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);
    [DllImport("kernel32.dll")] private static extern bool QueryInformationJobObject(IntPtr job, int kind, out Accounting result, int size, IntPtr returned);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
}

internal sealed partial class CommandStage
{
    /// <summary>The processes that a command names, by identifier, by name or as objects.</summary>
    private List<Process> Chosen(object? value)
    {
        OneSelection();
        var found = new List<Process>();
        if (HasInput && value is not null && (Has("Id") || Has("Name"))) { Fail(Unbound); return found; }
        if (value is not null)
            foreach (var item in Ps.Items(value))
            {
                // Any object with an identifier or a name will do, but not with both.
                var named = item is null or string ? null : new[] { "Name", "ProcessName" }.FirstOrDefault(known => Members.Has(item, known));
                if (item is Process process) found.Add(process);
                else if (item is null or string || Members.Has(item, "Id") == named is not null) Fail(Unbound);
                else if (named is null) ById(Members.Get(item, "Id")); else ByName(Members.Get(item, named));
            }
        if (Has("Id")) foreach (var id in Ps.Items(this["Id"])) ById(id);
        if (Has("Name")) foreach (var item in Ps.Items(this["Name"])) ByName(item);
        return found.DistinctBy(static process => process.Id).OrderBy(static process => process.ProcessName, StringComparer.CurrentCultureIgnoreCase).ThenBy(static process => process.Id).ToList();

        void ById(object? id)
        {
            var number = (int)Ps.Convert(id, typeof(int));
            try { found.Add(Process.GetProcessById(number)); }
            catch (ArgumentException) { Fail(new ProcessCommandException($"Cannot find a process with the process identifier {number}.")); }
        }

        void ByName(object? item)
        {
            var text = Ps.Str(item);
            var pattern = Ps.Wildcard(text);
            var matches = Process.GetProcesses().Where(process => pattern.IsMatch(process.ProcessName)).ToList();
            if (matches.Count == 0 && !IsPattern(text)) Fail(new ProcessCommandException($"Cannot find a process with the name \"{text}\". Verify the process name and call the cmdlet again."));
            found.AddRange(matches);
        }
    }

    internal const string Unbound = "The input object cannot be bound to any parameters for the command either because the command does not take pipeline input or the input and its properties do not match any of the parameters that take pipeline input.";

    /// <summary>PowerShell refuses two ways of naming processes in one call, before it touches any of them.</summary>
    private void OneSelection()
    {
        if (new[] { "Id", "Name", "InputObject" }.Count(Has) > 1) throw new RuntimeException("Parameter set cannot be resolved using the specified named parameters. One or more parameters issued cannot be used together or an insufficient number of parameters were provided.");
    }

    private readonly HashSet<int> _processes = new();

    private void GetProcesses(object? value)
    {
        var all = value is null && !Has("Id") && !Has("Name");
        foreach (var process in all ? Process.GetProcesses().OrderBy(static process => process.ProcessName, StringComparer.CurrentCultureIgnoreCase).ThenBy(static process => process.Id).ToList() : Chosen(value))
            if (_processes.Add(process.Id)) Next.Write(process);
    }

    private void StopProcesses(object? value)
    {
        NoQuestion();
        foreach (var process in Chosen(value))
        {
            if (!Goes(name, $"{process.ProcessName} ({process.Id})")) continue;
            try { process.Kill(); }
            catch (Exception error) when (error is Win32Exception or InvalidOperationException)
            {
                // It ended by itself in the meantime.
                if (error is Win32Exception) { Fail($"Cannot stop process \"{process.ProcessName} ({process.Id})\" because of the following error: {error.Message}", error); continue; }
            }
            if (On("PassThru")) Next.Write(process);
        }
    }

    /// <summary>All processes together have one time-out, so the waiting starts when the last one is known.</summary>
    private void WaitProcesses()
    {
        if (!(HasInput && _fromPipeline)) _items.AddRange(Chosen(this["InputObject"]));
        var limit = Has("Timeout") ? Stopwatch.StartNew() : null;
        foreach (var process in _items.OfType<Process>().DistinctBy(static process => process.Id))
        {
            if (process.Id == Environment.ProcessId) { Fail("This command stopped operation because it cannot wait on itself. Specify another process and Run your command again."); continue; }
            if (limit is null) { process.WaitForExit(); continue; }
            var left = Number("Timeout") * 1000L - limit.ElapsedMilliseconds;
            if (!process.WaitForExit((int)Math.Clamp(left, 0, int.MaxValue))) Fail($"This command stopped operation because process \"{process.ProcessName} ({process.Id})\" is not stopped in the specified time-out.");
        }
    }

    private void StartProcess()
    {
        NoQuestion();
        if (!Has("FilePath")) throw new RuntimeException("Cannot process command because of one or more missing mandatory parameters: FilePath.");
        var file = Ps.Str(this["FilePath"]);
        if (Has("ArgumentList")) Checks.NotEmpty("ArgumentList", this["ArgumentList"]);
        var program = NativeStage.All(file).FirstOrDefault();
        var start = new ProcessStartInfo(program ?? file)
        {
            // PowerShell passes the arguments on as they are, without quotes around those with spaces.
            Arguments = Has("ArgumentList") ? string.Join(" ", Ps.Items(this["ArgumentList"]).Select(Ps.Str)) : "",
            WorkingDirectory = Has("WorkingDirectory") ? Full(Ps.Str(this["WorkingDirectory"])) : Environment.CurrentDirectory,
            // The shell opens documents and addresses, and gives a console program a window of its own.
            UseShellExecute = !On("NoNewWindow") && (OperatingSystem.IsWindows() || program is null)
        };
        if (!Directory.Exists(start.WorkingDirectory)) throw new RuntimeException($"This command cannot be run because either the parameter \"WorkingDirectory '{Ps.Str(this["WorkingDirectory"])}'\" has a value that is not valid or cannot be used with this command. Give a valid input and Run your command again.");
        if (On("NoNewWindow") && (Has("WindowStyle") || Has("Verb"))) throw new RuntimeException("Parameters \"-NoNewWindow\" and \"-WindowStyle\" or \"-Verb\" cannot be specified at the same time.");
        if (Has("WindowStyle")) start.WindowStyle = (ProcessWindowStyle)Ps.Convert(this["WindowStyle"], typeof(ProcessWindowStyle));
        if (Has("Verb")) start.Verb = Ps.Str(this["Verb"]);
        if (!Goes(name, $"{program ?? file} {start.Arguments}")) return;
        Console.Out.Flush();
        // Windows can hand a document to a program that already runs. Then there is no process.
        var process = new Process { StartInfo = start };
        var started = false;
        void Start()
        {
            try { started = process.Start(); }
            catch (Exception error) when (error is Win32Exception or InvalidOperationException or FileNotFoundException)
            {
                var reason = error is Win32Exception { NativeErrorCode: var code } && OperatingSystem.IsWindows() && On("NoNewWindow") ? new Win32Exception(code).Message : error.Message;
                throw new RuntimeException(OperatingSystem.IsWindows() ? $"This command cannot be run due to the error: {reason}" : reason, error);
            }
        }
        if (On("Wait") && program is not null) Processes.WaitForAll(process, Start);
        else { Start(); if (On("Wait") && started) process.WaitForExit(); }
        if (On("PassThru") && started) Next.Write(process);
    }
}
