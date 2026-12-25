using System;
using System.IO;
using System.Linq;

/// <summary>Starts the PowerShell 7 that is packaged with the script. .NET has extracted everything by then.</summary>
public static partial class HostedScript
{
    private static string Root => AppContext.BaseDirectory;

    private static string Program => Environment.ProcessPath!;

    private static int Main(string[] args)
#if WINDOWLESS
        => Windowless.Run(() => Start(args));
#else
        => Start(args);
#endif

    private static int Start(string[] args)
    {
        // A packaged script shouldn't report usage to Microsoft unless its user asked for that.
        if (Environment.GetEnvironmentVariable("POWERSHELL_TELEMETRY_OPTOUT") is null) Environment.SetEnvironmentVariable("POWERSHELL_TELEMETRY_OPTOUT", "1");
        if (Path.GetFileNameWithoutExtension(Program) == "pwsh" && Path.GetDirectoryName(Program) == Path.TrimEndingDirectorySeparator(Root))
            return Microsoft.PowerShell.UnmanagedPSEntry.Start(args, args.Length);
        // The pwsh beside the libraries, which only a script with background jobs has, needs to know which runtime to use.
        var settings = Extracted(Name + ".runtimeconfig.json");
        // What the program carries is unpacked without the right to run it.
        if (!OperatingSystem.IsWindows())
            foreach (var program in Resource("Programs.txt").Split('\n', StringSplitOptions.RemoveEmptyEntries).Append("pwsh").Select(Extracted))
                if (File.Exists(program) && File.GetUnixFileMode(program) is var mode && (mode & UnixFileMode.UserExecute) == 0) File.SetUnixFileMode(program, mode | UnixFileMode.UserExecute);
        const string runtime = "{\"runtimeOptions\":{\"tfm\":\"net10.0\",\"framework\":{\"name\":\"Microsoft.NETCore.App\",\"version\":\"10.0.0\"}}}";
        if (File.Exists(Extracted(OperatingSystem.IsWindows() ? "pwsh.exe" : "pwsh")) && !(File.Exists(settings) && File.ReadAllText(settings) == runtime))
        {
            // A start that was interrupted must not leave half a file behind.
            var part = settings + "." + Guid.NewGuid().ToString("N");
            File.WriteAllText(part, runtime);
            File.Move(part, settings, overwrite: true);
        }
        var installed = OperatingSystem.IsWindows()
            ? new[] { Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "PowerShell", "Modules"), Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "PowerShell", "Modules") }
            : new[] { Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "powershell", "Modules"), "/usr/local/share/powershell/Modules" };
        var start = Arguments(args, Extracted("Modules"), installed, (Environment.GetEnvironmentVariable("PSModulePath") ?? "").Split(Path.PathSeparator));
        return Microsoft.PowerShell.UnmanagedPSEntry.Start(start, start.Length);
    }
}
