using PowerForge;
using PowerForge.Cli;

internal static partial class Program
{
    private const string PowerShellDynamicUsage = "Usage: powerforge powershell dynamic <script.ps1> [--out <directory>] [--native] [--self-contained] [--with-powershell | --windows-powershell | --without-powershell] [--module <name[,name]>] [--include <path[,path]>] [--icon <file>] [--version <version>] [--no-console] [--admin] [--check] [--workspace <directory>] [--output json]";

    /// <summary>Prototype: compiles a script whose types are only known while it runs, without PowerShell in the result unless the script needs it.</summary>
    private static int CommandPowerShellDynamic(string[] args, bool outputJson, ILogger logger)
    {
        if (!TryValidatePowerShellArguments(args, new[] { "--out", "--workspace", "--module", "--include", "--icon", "--version", "--output" }, new[] { "--json", "--output-json", "--native", "--self-contained", "--with-powershell", "--windows-powershell", "--without-powershell", "--no-console", "--admin", "--check" }, out var path, out var problem))
            return WritePowerShellError(outputJson, 2, problem, logger, "powershell.dynamic");
        if (!string.IsNullOrWhiteSpace(path) && !File.Exists(path)) return WritePowerShellError(outputJson, 2, $"'{path}' was not found.", logger, "powershell.dynamic");
        if (string.IsNullOrWhiteSpace(path)) return WritePowerShellError(outputJson, 2, PowerShellDynamicUsage, logger, "powershell.dynamic");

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
        // The result is the only thing a program that reads JSON expects.
        var progress = outputJson ? new NullLogger() : logger;
        var chosen = TryGetOptionValue(args, "--workspace");
        var workspace = chosen ?? Path.Combine(Path.GetTempPath(), "powerforge-dynamic-" + Guid.NewGuid().ToString("N"));
        try
        {
            var (text, fullPath) = (PowerShellDynamicCompiler.ReadScript(path), Path.GetFullPath(path));
            var compilation = withPowerShell ? null : PowerShellDynamicCompiler.Compile(text, fullPath);
            PowerShellHostedScript? hosted = null;
            if (compilation is not { Succeeded: true })
            {
                var packaged = PowerShellDynamicCompiler.Host(text, fullPath, modules, windows ? true : Has("--with-powershell") ? false : null, data);
                if (compilation is null || !native && !Has("--without-powershell")) hosted = packaged;
                if (compilation is not null && hosted is { Succeeded: true })
                {
                    progress.Info(hosted.WindowsPowerShell
                        ? $"The executable will use Windows PowerShell 5.1, which is part of Windows, because PowerShell 7 doesn't have {string.Join(", ", hosted.Legacy)}. It can't be compiled without PowerShell:"
                        : "The executable will contain PowerShell, because the script can't be compiled without it:");
                    foreach (var line in Lines(compilation.Blockers.Take(5))) progress.Info(line);
                    if (compilation.Blockers.Count > 5) progress.Info($"and {compilation.Blockers.Count - 5} more. --without-powershell lists them all.");
                }
                else if (hosted is null && packaged.Succeeded) progress.Info("The script can be packaged together with PowerShell. The file is much larger.");
            }
            var blockers = hosted?.Blockers ?? compilation!.Blockers;
            var included = hosted is null ? compilation!.Modules.ToArray() : hosted.Modules.Select(static item => item.ToString()).ToArray();
            var warnings = Warnings(hosted).ToArray();
            string? artifact = null;
            if (blockers.Count == 0)
            {
                foreach (var module in included) progress.Info($"Includes the module {module}");
                foreach (var file in hosted?.Files ?? Array.Empty<PowerShellHostedFile>()) progress.Info($"Includes the script file {file.Path}");
                foreach (var item in hosted?.Included ?? Array.Empty<PowerShellHostedData>()) progress.Info($"Includes {item.Path}");
                foreach (var warning in warnings) progress.Warn(warning);
                if (!Has("--check"))
                {
                    var options = new PowerShellDynamicBuildOptions(path, TryGetOptionValue(args, "--out") ?? "dist", native, Has("--self-contained")) { Icon = icon, Version = TryGetOptionValue(args, "--version"), NoConsole = Has("--no-console"), Administrator = Has("--admin") };
                    artifact = (hosted is null ? PowerShellDynamicExecutableBuilder.BuildAsync(compilation!, options, workspace) : PowerShellDynamicExecutableBuilder.BuildAsync(hosted, options, workspace)).GetAwaiter().GetResult();
                }
            }
            if (outputJson)
            {
                WriteJson(new CliJsonEnvelope
                {
                    SchemaVersion = OutputSchemaVersion, Command = "powershell.dynamic", Success = blockers.Count == 0, ExitCode = blockers.Count == 0 ? 0 : 1,
                    Result = CliJson.SerializeToElement(new PowerShellDynamicCliResult(hosted is null ? "none" : hosted.WindowsPowerShell ? "windows" : "packaged", artifact, included, warnings, Lines(blockers).ToArray()), CliJson.Context.PowerShellDynamicCliResult)
                });
            }
            else if (blockers.Count > 0) foreach (var line in Lines(blockers)) logger.Error(line);
            else logger.Success(artifact ?? "The script can be compiled.");
            return blockers.Count == 0 ? 0 : 1;
        }
        catch (Exception error) when (error is InvalidOperationException or IOException or UnauthorizedAccessException) { return WritePowerShellError(outputJson, 1, error.Message, logger, "powershell.dynamic"); }
        finally
        {
            try { if (chosen is null && Directory.Exists(workspace)) Directory.Delete(workspace, recursive: true); }
            // A virus scanner can still hold a file. That does not change the result.
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { progress.Warn($"The temporary folder '{workspace}' could not be deleted: {error.Message}"); }
        }
    }

    private static IEnumerable<string> Warnings(PowerShellHostedScript? script)
    {
        if (script is null) yield break;
        foreach (var module in script.External) yield return $"The module {module} belongs to Windows and isn't included. It must be installed where the program runs.";
        foreach (var note in script.Notes) yield return note;
        if (script.Data.Count > 0) yield return "The script names files in its own folder. The ones it reads must be beside the executable, or included with --include: " + string.Join(", ", script.Data);
        if (script.Missing.Count > 0) yield return "No module on this machine has these commands, so they must be available where the program runs: " + string.Join(", ", script.Missing);
    }

    private static IEnumerable<string> Lines(IEnumerable<PowerShellDynamicBlocker> blockers)
        => blockers.OrderBy(static item => item.File, StringComparer.OrdinalIgnoreCase).ThenBy(static item => item.Line).Select(static blocker => $"{(blocker.File is null ? "Line" : blocker.File + " line")} {blocker.Line}: {blocker.Message}");
}

/// <summary>The result of <c>powershell dynamic</c> as JSON.</summary>
/// <param name="PowerShell">What runs the script: none, the packaged PowerShell, or the one in Windows.</param>
/// <param name="Artifact">The executable, or null after --check or a problem.</param>
/// <param name="Modules">Modules in the executable.</param>
/// <param name="Warnings">What may be missing where the program runs.</param>
/// <param name="Problems">Why the script can't be compiled.</param>
internal sealed record PowerShellDynamicCliResult(string PowerShell, string? Artifact, string[] Modules, string[] Warnings, string[] Problems);
