#nullable enable
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace PowerForge.Generated.Dynamic;

/// <summary>The state of a service.</summary>
public enum ServiceControllerStatus { Stopped = 1, StartPending, StopPending, Running, ContinuePending, PausePending, Paused }

/// <summary>When a service starts, as .NET names it.</summary>
public enum ServiceStartMode { Boot, System, Automatic, Manual, Disabled }

/// <summary>When a service starts, as PowerShell names it.</summary>
public enum ServiceStartupType { InvalidValue = -1, Automatic = 2, Manual, Disabled, AutomaticDelayedStart = 10 }

/// <summary>What kind of program a service is.</summary>
[Flags]
public enum ServiceType { KernelDriver = 1, FileSystemDriver = 2, Adapter = 4, RecognizerDriver = 8, Win32OwnProcess = 16, Win32ShareProcess = 32, InteractiveProcess = 256 }

/// <summary>A service did not reach a state in time.</summary>
internal sealed class ServiceTimeoutException(string message) : SystemException(message);

/// <summary>One service of Windows, with the members that PowerShell shows.</summary>
internal sealed class ServiceController(string name) : IRow, IDisposable
{
    private Native.Status? _state;
    private (string User, string Path, int Start, string Label, string[] Needs)? _config;
    private bool? _delayed;
    private readonly string? _name;
    private string? _label;

    private ServiceController(string name, string label, Native.Status state) : this(name) => (_name, _label, _state) = (name, label, state);

    public string? UserName => Known?.User;
    public string? Description => Details(1, static data => Marshal.PtrToStringUni(Marshal.ReadIntPtr(data)));
    public bool? DelayedAutoStart => Known is null ? null : _delayed ??= Details(3, static data => (object)(Marshal.ReadInt32(data) != 0)) is true;
    public string? BinaryPathName => Known?.Path;
    public ServiceStartupType StartupType => Known is not { } config ? ServiceStartupType.InvalidValue : config.Start switch { 2 => DelayedAutoStart == true ? ServiceStartupType.AutomaticDelayedStart : ServiceStartupType.Automatic, 3 => ServiceStartupType.Manual, 4 => ServiceStartupType.Disabled, _ => ServiceStartupType.InvalidValue };
    public string Name => ServiceName;
    public ServiceController[] RequiredServices => ServicesDependedOn;
    public bool CanPauseAndContinue => (State.Accepted & 2) != 0;
    public bool CanShutdown => (State.Accepted & 4) != 0;
    public bool CanStop => (State.Accepted & 1) != 0;
    public string DisplayName => _label ??= Config.Label;
    public ServiceController[] DependentServices => Dependents();
    public string MachineName => ".";
    public string ServiceName => _name ?? name;
    public ServiceController[] ServicesDependedOn => Config.Needs.Where(static need => !need.StartsWith('+')).Select(static need => new ServiceController(need)).ToArray();
    public ServiceStartMode StartType => (ServiceStartMode)Config.Start;
    public object? ServiceHandle => null;
    public ServiceControllerStatus Status => (ServiceControllerStatus)State.Current;
    public ServiceType ServiceType => (ServiceType)State.Kind;
    public object? Site => null;
    public object? Container => null;

    string? IRow.Header => "Status   Name               DisplayName";
    string IRow.Row() => $"{Fit(Status.ToString(), 8),-8} {Fit(ServiceName, 18),-18} {Fit(DisplayName, 38)}";
    string[]? IRow.Listed => new[] { "Name", "DisplayName", "Status", "DependentServices", "ServicesDependedOn", "CanPauseAndContinue", "CanShutdown", "CanStop", "ServiceType" };
    private static string Fit(string text, int size) => text.Length > size ? text[..(size - 1)] + "…" : text;

    internal string Full => $"{DisplayName} ({ServiceName})";

    private Native.Status State => _state ??= Native.With(name, 0x4, static service => Native.QueryServiceStatus(service, out var state) ? state : throw new Win32Exception());

    private (string User, string Path, int Start, string Label, string[] Needs) Config => _config ??= Native.With(name, 0x1, static service => Native.Read((buffer, size) => (Native.QueryServiceConfig(service, buffer, size, out var needed), needed), static data =>
    {
        var config = Marshal.PtrToStructure<Native.Configuration>(data);
        return (Text(config.User), Text(config.Path), config.Start, Text(config.Label), Names(config.Needs));
    }));

    /// <summary>What Windows does not let this user see is empty.</summary>
    private (string User, string Path, int Start, string Label, string[] Needs)? Known
    {
        get { try { return Config; } catch (InvalidOperationException) { return null; } }
    }

    private static string Text(IntPtr text) => Marshal.PtrToStringUni(text) ?? "";

    /// <summary>A list of names that ends with an empty one.</summary>
    private static string[] Names(IntPtr start)
    {
        var result = new List<string>();
        for (var at = start; at != IntPtr.Zero && Text(at) is { Length: > 0 } text; at += (text.Length + 1) * 2) result.Add(text);
        return result.ToArray();
    }

    private T? Details<T>(int kind, Func<IntPtr, T?> read) where T : class
    {
        try { return Native.With(name, 0x1, service => Native.Read((buffer, size) => (Native.QueryServiceConfig2(service, kind, buffer, size, out var needed), needed), read)); }
        catch (Exception error) when (error is InvalidOperationException or Win32Exception) { return null; }
    }

    private static ServiceController[] Rows(IntPtr data, int count, int extra)
    {
        var size = Marshal.SizeOf<Native.Status>() + 2 * IntPtr.Size + extra;
        size = (size + IntPtr.Size - 1) / IntPtr.Size * IntPtr.Size;
        return Enumerable.Range(0, count).Select(index => data + index * size).Select(static row => new ServiceController(Text(Marshal.ReadIntPtr(row)), Text(Marshal.ReadIntPtr(row, IntPtr.Size)), Marshal.PtrToStructure<Native.Status>(row + 2 * IntPtr.Size))).ToArray();
    }

    internal ServiceController[] Dependents() => Native.With(name, 0x8, static service =>
    {
        var count = 0;
        return Native.Read((buffer, size) => (Native.EnumDependentServices(service, 3, buffer, size, out var needed, out count), needed), data => Rows(data, count, 0));
    });

    public static ServiceController[] GetServices()
    {
        using var manager = Native.Manager(0x4);
        var count = 0;
        return Native.Read((buffer, size) =>
        {
            var next = 0;
            return (Native.EnumServicesStatusEx(manager, 0, 16 | 32, 3, buffer, size, out var needed, out count, ref next, null), size + needed);
        }, data => Rows(data, count, 8));
    }

    public void Refresh() => (_state, _config, _delayed, _label) = (null, null, null, null);
    public void Close() => Refresh();
    public void Dispose() => Refresh();
    public void Start() => Start(System.Array.Empty<string>());
    public void Start(string[] arguments) => Native.With(name, 0x10, service => Native.StartService(service, arguments.Length, arguments) ? true : throw new InvalidOperationException($"Cannot start service '{name}' on computer '.'.", new Win32Exception()));
    public void Pause() => Control(0x40, 2, "Cannot pause '{0}' service on computer '.'.");
    public void Continue() => Control(0x40, 3, "Cannot resume '{0}' service on computer '.'.");
    public void ExecuteCommand(int command) => Control(0x100, command, "Cannot control '{0}' service on computer '.'.");

    public void Stop()
    {
        // Those that need this service end first.
        foreach (var dependent in Dependents().Where(static item => item.Status != ServiceControllerStatus.Stopped)) { dependent.Stop(); dependent.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(30)); }
        Control(0x20, 1, "Cannot stop '{0}' service on computer '.'.");
    }

    private void Control(int access, int command, string message) => Native.With(name, access, service => Native.ControlService(service, command, out _) ? true : throw new InvalidOperationException(string.Format(message, name), new Win32Exception()));

    public void WaitForStatus(ServiceControllerStatus wanted) => WaitForStatus(wanted, TimeSpan.MaxValue);
    public void WaitForStatus(ServiceControllerStatus wanted, TimeSpan limit)
    {
        var clock = Stopwatch.StartNew();
        for (Refresh(); Status != wanted; Refresh())
        {
            if (clock.Elapsed >= limit) throw new ServiceTimeoutException($"The operation requested for service '{name}' has not been completed within the specified time interval.");
            Thread.Sleep(250);
        }
    }

    public override string ToString() => "System.ServiceProcess.ServiceController";

    /// <summary>The functions of Windows behind all this.</summary>
    internal static class Native
    {
        [StructLayout(LayoutKind.Sequential)] internal struct Status { public int Kind, Current, Accepted, Exit, OwnExit, Check, Wait; }
        [StructLayout(LayoutKind.Sequential)] internal struct Configuration { public int Kind, Start, Severity; public IntPtr Path, Group; public int Tag; public IntPtr Needs, User, Label; }

        internal sealed class Handle : SafeHandle
        {
            public Handle() : base(IntPtr.Zero, true) { }
            public override bool IsInvalid => handle == IntPtr.Zero;
            protected override bool ReleaseHandle() => CloseServiceHandle(handle);
        }

        internal static Handle Manager(int access) => OpenSCManager(null, null, access) is { IsInvalid: false } manager ? manager : throw new InvalidOperationException("Cannot open Service Control Manager on computer '.'. This operation might require other privileges.", new Win32Exception());

        internal static T With<T>(string name, int access, Func<Handle, T> use)
        {
            using var manager = Manager(1);
            using var service = OpenService(manager, name, access);
            return service.IsInvalid ? throw new InvalidOperationException($"Cannot open '{name}' service on computer '.'.", new Win32Exception()) : use(service);
        }

        /// <summary>Asks for a result of unknown size: first how long it is, then the result itself.</summary>
        internal static T Read<T>(Func<IntPtr, int, (bool Done, int Needed)> ask, Func<IntPtr, T> read)
        {
            var size = 0;
            while (true)
            {
                var buffer = Marshal.AllocHGlobal(size + 16);
                try
                {
                    // An empty result must not look like what the memory held before.
                    for (var index = 0; index < 16; index++) Marshal.WriteByte(buffer, index, 0);
                    var (done, needed) = ask(size == 0 ? IntPtr.Zero : buffer, size);
                    if (done) return read(buffer);
                    if (Marshal.GetLastPInvokeError() is not (122 or 234) || needed <= size) throw new Win32Exception();
                    size = needed;
                }
                finally { Marshal.FreeHGlobal(buffer); }
            }
        }

        [DllImport("advapi32.dll", EntryPoint = "OpenSCManagerW", CharSet = CharSet.Unicode, SetLastError = true)] private static extern Handle OpenSCManager(string? machine, string? database, int access);
        [DllImport("advapi32.dll", EntryPoint = "OpenServiceW", CharSet = CharSet.Unicode, SetLastError = true)] private static extern Handle OpenService(Handle manager, string name, int access);
        [DllImport("advapi32.dll")] private static extern bool CloseServiceHandle(IntPtr handle);
        [DllImport("advapi32.dll", SetLastError = true)] internal static extern bool QueryServiceStatus(Handle service, out Status status);
        [DllImport("advapi32.dll", EntryPoint = "QueryServiceConfigW", SetLastError = true)] internal static extern bool QueryServiceConfig(Handle service, IntPtr buffer, int size, out int needed);
        [DllImport("advapi32.dll", EntryPoint = "QueryServiceConfig2W", SetLastError = true)] internal static extern bool QueryServiceConfig2(Handle service, int kind, IntPtr buffer, int size, out int needed);
        [DllImport("advapi32.dll", EntryPoint = "EnumDependentServicesW", SetLastError = true)] internal static extern bool EnumDependentServices(Handle service, int state, IntPtr buffer, int size, out int needed, out int count);
        [DllImport("advapi32.dll", EntryPoint = "EnumServicesStatusExW", CharSet = CharSet.Unicode, SetLastError = true)] internal static extern bool EnumServicesStatusEx(Handle manager, int level, int kind, int state, IntPtr buffer, int size, out int needed, out int count, ref int next, string? group);
        [DllImport("advapi32.dll", EntryPoint = "StartServiceW", CharSet = CharSet.Unicode, SetLastError = true)] internal static extern bool StartService(Handle service, int count, string[] arguments);
        [DllImport("advapi32.dll", SetLastError = true)] internal static extern bool ControlService(Handle service, int command, out Status status);
        [DllImport("advapi32.dll", EntryPoint = "ChangeServiceConfigW", CharSet = CharSet.Unicode, SetLastError = true)] internal static extern bool ChangeServiceConfig(Handle service, int kind, int start, int severity, string? path, string? group, IntPtr tag, string? needs, string? user, string? password, string? label);
        [DllImport("advapi32.dll", EntryPoint = "ChangeServiceConfig2W", CharSet = CharSet.Unicode, SetLastError = true)] internal static extern bool ChangeDescription(Handle service, int kind, ref string text);
        [DllImport("advapi32.dll", EntryPoint = "ChangeServiceConfig2W", SetLastError = true)] internal static extern bool ChangeDelay(Handle service, int kind, ref int delayed);
        [DllImport("advapi32.dll", EntryPoint = "CreateServiceW", CharSet = CharSet.Unicode, SetLastError = true)] internal static extern Handle CreateService(Handle manager, string name, string? label, int access, int kind, int start, int severity, string path, string? group, IntPtr tag, string? needs, string? user, string? password);
        [DllImport("advapi32.dll", SetLastError = true)] internal static extern bool DeleteService(Handle service);
    }
}

/// <summary>What PowerShell throws when a service cannot be found or changed.</summary>
internal sealed class ServiceCommandException(string message, Exception? inner = null) : SystemException(message, inner);

internal sealed partial class CommandStage
{
    private const int SameStart = -1;

    private void Refused(string message, Exception? inner = null) => Fail(message, new ServiceCommandException(message, inner));

    /// <summary>The services that a command names, by name, by the name that people see, or as objects.</summary>
    private List<ServiceController> Services(object? value, string missing = "Cannot find any service with service name '{0}'.")
    {
        if (new[] { "Name", "DisplayName", "InputObject" }.Count(Has) > 1 && name != "Set-Service") throw new RuntimeException("Parameter set cannot be resolved using the specified named parameters. One or more parameters issued cannot be used together or an insufficient number of parameters were provided.");
        IEnumerable<ServiceController> found;
        var given = (Has("InputObject") ? this["InputObject"] : value) is { } some ? Ps.Items(some).ToArray() : System.Array.Empty<object?>();
        if (given.Any(static item => item is ServiceController)) found = given.Select(static item => item as ServiceController ?? throw new RuntimeException(Unbound)).ToArray();
        else
        {
            var all = ServiceController.GetServices();
            var shown = Has("DisplayName") && name != "Set-Service";
            // Objects with a Name can also come through the pipeline.
            var names = shown ? Ps.Items(this["DisplayName"]).Select(Ps.Str).ToArray() : given.Select(static item => item is string text ? text : Members.Has(item, "Name") ? Ps.Str(Members.Get(item, "Name")) : Members.Has(item, "ServiceName") ? Ps.Str(Members.Get(item, "ServiceName")) : Ps.Str(item)).ToArray();
            if (names.Any(static item => item.Length == 0) || Has("Name") && names.Length == 0) throw new RuntimeException("Cannot validate argument on parameter 'Name'. The argument is null or empty. Provide an argument that is not null or empty, and then try the command again.");
            if (names.Length == 0) found = name == "Get-Service" ? all : throw new RuntimeException("Cannot process command because of one or more missing mandatory parameters: Name.");
            else
            {
                var matches = new List<ServiceController>();
                foreach (var text in names)
                {
                    var pattern = Ps.Wildcard(text);
                    var hits = all.Where(item => pattern.IsMatch(shown ? item.DisplayName : item.ServiceName)).ToArray();
                    if (hits.Length == 0 && !IsPattern(text)) Refused(string.Format(shown ? "Cannot find any service with display name '{0}'." : missing, text));
                    matches.AddRange(hits);
                }
                found = matches;
            }
            found = found.DistinctBy(static item => item.ServiceName, StringComparer.OrdinalIgnoreCase).OrderBy(static item => item.ServiceName, StringComparer.CurrentCultureIgnoreCase);
        }
        bool Any(string parameter, ServiceController item) => Ps.Items(this[parameter]).Any(text => Ps.Wildcard(Ps.Str(text)).IsMatch(item.ServiceName));
        return found.Where(item => (!Has("Include") || Any("Include", item)) && !(Has("Exclude") && Any("Exclude", item))).ToList();
    }

    private void GetServices(object? value)
    {
        foreach (var service in Services(value))
        {
            if (!On("DependentServices") && !On("RequiredServices")) { Next.Write(service); continue; }
            try { foreach (var other in On("RequiredServices") ? service.ServicesDependedOn : service.DependentServices) Next.Write(other); }
            catch (InvalidOperationException error) { Fail(error.Message, error); }
        }
    }

    /// <summary>Start-Service, Stop-Service, Restart-Service, Suspend-Service and Resume-Service.</summary>
    private void ControlServices(object? value)
    {
        NoQuestion();
        foreach (var service in Services(value))
        {
            if (!Goes(name, service.Full)) continue;
            var changed = new List<ServiceController> { service };
            var done = name switch
            {
                "Start-Service" => StartIt(service),
                "Stop-Service" => StopIt(service, changed),
                "Suspend-Service" => PauseIt(service, pause: true),
                "Resume-Service" => PauseIt(service, pause: false),
                // Services that had to stop as well start again.
                _ => StopIt(service, changed) && changed.All(StartIt)
            };
            if (done && On("PassThru")) { service.Refresh(); Next.Write(service); }
        }
    }

    private bool StartIt(ServiceController service)
    {
        try { service.Start(); }
        catch (InvalidOperationException error) when (error.InnerException is Win32Exception { NativeErrorCode: 1056 }) { }
        catch (InvalidOperationException error) { Refused($"Service '{service.Full}' cannot be started due to the following error: {error.Message}", error); return false; }
        return Reached(service, ServiceControllerStatus.Running, ServiceControllerStatus.StartPending, "start");
    }

    private bool StopIt(ServiceController service, List<ServiceController> stopped)
    {
        ServiceController[] dependents;
        try { dependents = service.Dependents().Where(static item => item.Status != ServiceControllerStatus.Stopped).ToArray(); }
        catch (InvalidOperationException error) { Refused($"Cannot access dependent services of '{service.Full}'", error); dependents = System.Array.Empty<ServiceController>(); }
        if (dependents.Length > 0 && !On("Force")) { Refused($"Cannot stop service '{service.Full}' because it has dependent services. It can only be stopped if the Force flag is set."); return false; }
        try { service.Stop(); }
        catch (InvalidOperationException error) when (error.InnerException is Win32Exception { NativeErrorCode: 1062 }) { }
        catch (Exception error) when (error is InvalidOperationException or ServiceTimeoutException) { Refused($"Service '{service.Full}' cannot be stopped due to the following error: {error.Message}", error); return false; }
        stopped.AddRange(dependents);
        return On("NoWait") || Reached(service, ServiceControllerStatus.Stopped, ServiceControllerStatus.StopPending, "stop");
    }

    private bool PauseIt(ServiceController service, bool pause)
    {
        var action = pause ? "suspended" : "resumed";
        service.Refresh();
        try { if (pause) service.Pause(); else service.Continue(); }
        catch (InvalidOperationException error)
        {
            Refused($"Service '{service.Full}' cannot be {action} " + (!service.CanPauseAndContinue ? "because the service does not support being suspended or resumed." : error.InnerException is Win32Exception { NativeErrorCode: 1062 } ? "because it is not currently running." : $"due to the following error: {error.Message}"), error);
            return false;
        }
        return Reached(service, pause ? ServiceControllerStatus.Paused : ServiceControllerStatus.Running, pause ? ServiceControllerStatus.PausePending : ServiceControllerStatus.ContinuePending, pause ? "suspend" : "resume");
    }

    /// <summary>Waits as long as the service is on its way, and says so every two seconds.</summary>
    private bool Reached(ServiceController service, ServiceControllerStatus wanted, ServiceControllerStatus underway, string action)
    {
        while (true)
        {
            try { service.WaitForStatus(wanted, TimeSpan.FromSeconds(2)); return true; }
            catch (ServiceTimeoutException)
            {
                service.Refresh();
                if (service.Status == wanted) return true;
                if (service.Status != underway) { Refused($"Failed to {action} service '{service.Full}'."); return false; }
                Stream("WarningPreference", "Continue", RedirectStage.Warnings, $"Waiting for service '{service.Full}' to {action}...");
            }
        }
    }

    private void SetServices(object? value)
    {
        NoQuestion();
        var (start, delayed) = StartMode();
        foreach (var service in Services(value, "Service '{0}' was not found on computer '.'."))
        {
            if (!Goes(name, service.Full)) continue;
            try
            {
                if (start != SameStart || Has("DisplayName") || Has("Description"))
                    ServiceController.Native.With(service.ServiceName, 2, handle => Configure(handle, start, delayed, Has("DisplayName") ? Ps.Str(this["DisplayName"]) : null));
            }
            catch (Exception error) when (error is InvalidOperationException or Win32Exception)
            {
                Refused($"Service '{service.Full}' cannot be configured due to the following error: {(error as Win32Exception ?? error.InnerException ?? error).Message}", error);
                continue;
            }
            service.Refresh();
            var wanted = Has("Status") ? Ps.Str(this["Status"]).ToLowerInvariant() : "";
            var done = wanted switch
            {
                "" => true,
                "running" => service.Status == ServiceControllerStatus.Paused ? PauseIt(service, pause: false) : StartIt(service),
                "stopped" => StopIt(service, new()),
                "paused" => PauseIt(service, pause: true),
                _ => throw new RuntimeException($"Cannot validate argument on parameter 'Status'. The argument \"{Ps.Str(this["Status"])}\" does not belong to the set \"Paused,Running,Stopped\" specified by the ValidateSet attribute. Supply an argument that is in the set and then try the command again.")
            };
            if (done && On("PassThru")) { service.Refresh(); Next.Write(service); }
        }
    }

    private (int Start, bool? Delayed) StartMode()
    {
        if (!Has("StartupType")) return (SameStart, null);
        var type = (ServiceStartupType)Ps.Convert(this["StartupType"], typeof(ServiceStartupType));
        return type switch { ServiceStartupType.AutomaticDelayedStart => (2, true), ServiceStartupType.InvalidValue => throw new RuntimeException("Cannot validate argument on parameter 'StartupType'."), _ => ((int)type, false) };
    }

    private bool Configure(ServiceController.Native.Handle handle, int start, bool? delayed, string? label)
    {
        if ((start != SameStart || label is not null) && !ServiceController.Native.ChangeServiceConfig(handle, -1, start, -1, null, null, IntPtr.Zero, null, null, null, label)) throw new Win32Exception();
        if (Has("Description")) { var text = Ps.Str(this["Description"]); if (!ServiceController.Native.ChangeDescription(handle, 1, ref text)) throw new Win32Exception(); }
        // Only a service that starts by itself can start late.
        if (delayed is { } late && start == 2) { var flag = late ? 1 : 0; if (!ServiceController.Native.ChangeDelay(handle, 3, ref flag)) throw new Win32Exception(); }
        return true;
    }

    private void NewService()
    {
        NoQuestion();
        foreach (var needed in new[] { "Name", "BinaryPathName" }) if (!Has(needed)) throw new RuntimeException($"Cannot process command because of one or more missing mandatory parameters: {needed}.");
        var own = Ps.Str(this["Name"]);
        var label = Has("DisplayName") ? Ps.Str(this["DisplayName"]) : null;
        var (start, delayed) = Has("StartupType") ? StartMode() : (2, false);
        if (!Goes(name, $"{label} ({own})")) return;
        try
        {
            using var manager = ServiceController.Native.Manager(3);
            var needs = Has("DependsOn") ? string.Join('\0', Ps.Items(this["DependsOn"]).Select(Ps.Str)) + "\0" : null;
            using var service = ServiceController.Native.CreateService(manager, own, label, 0x2 | 0x1, 16, start, 1, Ps.Str(this["BinaryPathName"]), null, IntPtr.Zero, needs, null, null);
            if (service.IsInvalid) throw new Win32Exception();
            Configure(service, SameStart, null, null);
            if (delayed == true) { var flag = 1; if (!ServiceController.Native.ChangeDelay(service, 3, ref flag)) throw new Win32Exception(); }
        }
        catch (Exception error) when (error is InvalidOperationException or Win32Exception)
        {
            Refused($"Service '{label} ({own})' cannot be created due to the following error: {(error as Win32Exception ?? error.InnerException ?? error).Message}", error);
            return;
        }
        Next.Write(new ServiceController(own));
    }

    private void RemoveServices(object? value)
    {
        NoQuestion();
        foreach (var service in Services(value, "Service '{0}' was not found on computer '.'."))
        {
            if (!Goes(name, service.Full)) continue;
            try { ServiceController.Native.With(service.ServiceName, 0x10000, static handle => ServiceController.Native.DeleteService(handle) ? true : throw new Win32Exception()); }
            catch (Exception error) when (error is InvalidOperationException or Win32Exception)
            {
                Refused($"Service '{service.Full}' cannot be removed due to the following error: {(error as Win32Exception ?? error.InnerException ?? error).Message}", error);
            }
        }
    }
}
