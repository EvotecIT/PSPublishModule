using PowerForge;
using PowerForge.Cli;

internal static partial class Program
{
    private const string PowerShellDynamicUsage = "Usage: powerforge powershell dynamic <script.ps1> [--out <directory>] [--native] [--self-contained] [--with-powershell | --windows-powershell | --without-powershell] [--module <name[,name]>] [--include <path[,path]>] [--icon <file>] [--version <version>] [--no-console] [--admin] [--check] [--workspace <directory>]";

    /// <summary>Prototype: compiles a script whose types are only known while it runs, without PowerShell in the result unless the script needs it.</summary>
    private static int CommandPowerShellDynamic(string[] args, bool outputJson, ILogger logger)
    {
        if (!TryValidatePowerShellArguments(args, new[] { "--out", "--workspace", "--module", "--include", "--icon", "--version" }, new[] { "--native", "--self-contained", "--with-powershell", "--windows-powershell", "--without-powershell", "--no-console", "--admin", "--check" }, out var path, out var problem))
            return WritePowerShellError(outputJson, 2, problem, logger, "powershell.dynamic");
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return WritePowerShellError(outputJson, 2, PowerShellDynamicUsage, logger, "powershell.dynamic");

        bool Has(string option) => args.Contains(option, StringComparer.OrdinalIgnoreCase);
        var native = Has("--native");
        string[] List(string option) => GetOptionValues(args, option).SelectMany(static value => value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)).ToArray();
        var (modules, data, icon) = (List("--module"), List("--include"), TryGetOptionValue(args, "--icon"));
        if (data.Append(icon).FirstOrDefault(static item => item is not null && !File.Exists(item) && !Directory.Exists(item)) is { } absent) return WritePowerShellError(outputJson, 2, $"'{absent}' was not found.", logger, "powershell.dynamic");
        if ((icon is not null || Has("--no-console") || Has("--admin")) && !OperatingSystem.IsWindows()) return WritePowerShellError(outputJson, 2, "--icon, --no-console and --admin are for Windows programs.", logger, "powershell.dynamic");
        var windows = Has("--windows-powershell");
        var withPowerShell = Has("--with-powershell") || windows || modules.Length > 0 || data.Length > 0;
        if (withPowerShell && (native || Has("--without-powershell"))) return WritePowerShellError(outputJson, 2, "--with-powershell, --windows-powershell, --module and --include run the script in PowerShell, so they can't be combined with --native or --without-powershell.", logger, "powershell.dynamic");
        if (windows && (Has("--with-powershell") || !OperatingSystem.IsWindows())) return WritePowerShellError(outputJson, 2, "--windows-powershell needs Windows, and can't be combined with --with-powershell.", logger, "powershell.dynamic");
        var (text, fullPath) = (PowerShellDynamicCompiler.ReadScript(path), Path.GetFullPath(path));
        var compilation = withPowerShell ? null : PowerShellDynamicCompiler.Compile(text, fullPath);
        PowerShellHostedScript? hosted = null;
        if (compilation is not { Succeeded: true })
        {
            var packaged = PowerShellDynamicCompiler.Host(text, fullPath, modules, windows ? true : Has("--with-powershell") ? false : null, data);
            if (compilation is null || !native && !Has("--without-powershell")) hosted = packaged;
            if (compilation is not null && hosted is { Succeeded: true })
            {
                logger.Info(hosted.WindowsPowerShell
                    ? $"The executable will use Windows PowerShell 5.1, which is part of Windows, because PowerShell 7 doesn't have {string.Join(", ", hosted.Legacy)}. It can't be compiled without PowerShell:"
                    : "The executable will contain PowerShell, because the script can't be compiled without it:");
                Report(compilation.Blockers.Take(5), logger.Info);
                if (compilation.Blockers.Count > 5) logger.Info($"and {compilation.Blockers.Count - 5} more. --without-powershell lists them all.");
            }
            else if (hosted is null && packaged.Succeeded) logger.Info("The script can be packaged together with PowerShell. The file is much larger.");
        }
        var blockers = hosted?.Blockers ?? compilation!.Blockers;
        if (blockers.Count > 0) { Report(blockers, logger.Error); return 1; }
        foreach (var module in hosted?.Modules.Select(static item => item.ToString()) ?? compilation!.Modules) logger.Info($"Includes the module {module}");
        foreach (var module in hosted?.External ?? Array.Empty<string>()) logger.Warn($"The module {module} belongs to Windows and isn't included. It must be installed where the program runs.");
        foreach (var file in hosted?.Files ?? Array.Empty<PowerShellHostedFile>()) logger.Info($"Includes the script file {file.Path}");
        foreach (var item in hosted?.Included ?? Array.Empty<PowerShellHostedData>()) logger.Info($"Includes {item.Path}");
        foreach (var note in hosted?.Notes ?? Array.Empty<string>()) logger.Warn(note);
        if (hosted?.Data is { Count: > 0 } beside) logger.Warn("The script names files in its own folder. The ones it reads must be beside the executable, or included with --include: " + string.Join(", ", beside));
        if (hosted?.Missing is { Count: > 0 } missing) logger.Warn("No module on this machine has these commands, so they must be available where the program runs: " + string.Join(", ", missing));
        if (Has("--check")) { logger.Success("The script can be compiled."); return 0; }

        var chosen = TryGetOptionValue(args, "--workspace");
        var workspace = chosen ?? Path.Combine(Path.GetTempPath(), "powerforge-dynamic-" + Guid.NewGuid().ToString("N"));
        var options = new PowerShellDynamicBuildOptions(path, TryGetOptionValue(args, "--out") ?? "dist", native, Has("--self-contained")) { Icon = icon, Version = TryGetOptionValue(args, "--version"), NoConsole = Has("--no-console"), Administrator = Has("--admin") };
        try
        {
            var artifact = (hosted is null ? PowerShellDynamicExecutableBuilder.BuildAsync(compilation!, options, workspace) : PowerShellDynamicExecutableBuilder.BuildAsync(hosted, options, workspace)).GetAwaiter().GetResult();
            logger.Success(artifact);
            return 0;
        }
        catch (InvalidOperationException error) { return WritePowerShellError(outputJson, 1, error.Message, logger, "powershell.dynamic"); }
        finally { if (chosen is null && Directory.Exists(workspace)) Directory.Delete(workspace, recursive: true); }
    }

    private static void Report(IEnumerable<PowerShellDynamicBlocker> blockers, Action<string> write)
    {
        foreach (var blocker in blockers.OrderBy(static item => item.File, StringComparer.OrdinalIgnoreCase).ThenBy(static item => item.Line)) write($"{(blocker.File is null ? "Line" : blocker.File + " line")} {blocker.Line}: {blocker.Message}");
    }
}
