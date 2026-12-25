using System.Collections;
using System.Management.Automation;
using System.Management.Automation.Language;
using System.Text.RegularExpressions;

namespace PowerForge;

/// <summary>A module that is copied into the executable.</summary>
internal sealed record PowerShellHostedModule(string Name, string Version, string Folder)
{
    /// <summary>The module can only run in PowerShell.</summary>
    internal bool NeedsPowerShell { get; init; }

    public override string ToString() => $"{Name} {Version} from {Folder}";
}

/// <summary>A script that runs in a PowerShell packaged with it.</summary>
/// <param name="Source">The script, with module paths replaced by names and its own path taken from the executable.</param>
/// <param name="Blockers">What stops the script from being packaged.</param>
/// <param name="Modules">Modules to package, including the ones they require.</param>
/// <param name="External">Modules that belong to Windows and must exist where the program runs.</param>
internal sealed record PowerShellHostedScript(string Source, IReadOnlyList<PowerShellDynamicBlocker> Blockers, IReadOnlyList<PowerShellHostedModule> Modules, IReadOnlyList<string> External)
{
    internal bool Succeeded => Blockers.Count == 0;

    /// <summary>Other script files to package.</summary>
    internal IReadOnlyList<PowerShellHostedFile> Files { get; init; } = System.Array.Empty<PowerShellHostedFile>();

    /// <summary>Choices the user should know about.</summary>
    internal IReadOnlyList<string> Notes { get; init; } = System.Array.Empty<string>();

    /// <summary>Files in its own folder that the script names. The ones it reads must be beside the executable.</summary>
    internal IReadOnlyList<string> Data { get; init; } = System.Array.Empty<string>();

    /// <summary>Files and folders to package for the script to read.</summary>
    internal IReadOnlyList<PowerShellHostedData> Included { get; init; } = System.Array.Empty<PowerShellHostedData>();

    /// <summary>Commands that no module on this machine has.</summary>
    internal IReadOnlyList<string> Missing { get; init; } = System.Array.Empty<string>();

    /// <summary>Background jobs start PowerShell as a second program.</summary>
    internal bool StartsJobs { get; init; }

    /// <summary>The script uses windows, which need the desktop part of .NET.</summary>
    internal bool HasWindows { get; init; }

    /// <summary>The program uses the Windows PowerShell 5.1 that is part of Windows, instead of containing PowerShell 7.</summary>
    internal bool WindowsPowerShell { get; init; }

    /// <summary>What the script uses that PowerShell 7 doesn't have.</summary>
    internal IReadOnlyList<string> Legacy { get; init; } = System.Array.Empty<string>();

    /// <summary>What the script uses that Windows PowerShell doesn't have.</summary>
    internal IReadOnlyList<string> Unavailable { get; init; } = System.Array.Empty<string>();
}

/// <summary>Scripts that need PowerShell, for example for a binary module. The executable carries PowerShell and the modules.</summary>
internal sealed partial class PowerShellDynamicCompiler
{
    /// <summary>Modules that the packaged PowerShell already contains.</summary>
    private static readonly HashSet<string> PackagedModules = new(StringComparer.OrdinalIgnoreCase)
        { "Microsoft.PowerShell.Core", "Microsoft.PowerShell.Management", "Microsoft.PowerShell.Utility", "Microsoft.PowerShell.Security", "Microsoft.PowerShell.Host", "Microsoft.PowerShell.Diagnostics", "Microsoft.WSMan.Management", "CimCmdlets", "PSDiagnostics" };

    /// <summary>Further modules that every Windows PowerShell 5.1 has.</summary>
    private static readonly HashSet<string> WindowsModules = new(StringComparer.OrdinalIgnoreCase)
        { "Microsoft.PowerShell.Archive", "Microsoft.PowerShell.LocalAccounts", "Microsoft.PowerShell.ODataUtils", "PSWorkflow", "PSWorkflowUtility", "PSScheduledJob", "PSDesiredStateConfiguration" };

    private static readonly Regex Desktop = new(@"PresentationFramework|PresentationCore|WindowsBase|System\.Windows\.|System\.Drawing|Windows\.Markup", RegexOptions.IgnoreCase);
    private static readonly Regex SnapIn = new(@"^\s*#requires\s+-pssnapin\s+([\w.]+)", RegexOptions.IgnoreCase | RegexOptions.Multiline);

    /// <summary>Import-Module parameters, and whether a value follows them.</summary>
    private static readonly Dictionary<string, bool> ImportParameters = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Name"] = true, ["MinimumVersion"] = true, ["Version"] = true, ["MaximumVersion"] = true, ["RequiredVersion"] = true, ["Prefix"] = true, ["Function"] = true, ["Cmdlet"] = true, ["Variable"] = true, ["Alias"] = true,
        ["ArgumentList"] = true, ["Scope"] = true, ["ErrorAction"] = true, ["EA"] = true, ["WarningAction"] = true, ["WA"] = true, ["InformationAction"] = true, ["ErrorVariable"] = true, ["WarningVariable"] = true,
        ["Force"] = false, ["Global"] = false, ["DisableNameChecking"] = false, ["PassThru"] = false, ["NoClobber"] = false, ["AsCustomObject"] = false, ["Verbose"] = false, ["Debug"] = false, ["SkipEditionCheck"] = false, ["UseWindowsPowerShell"] = false, ["Assembly"] = true, ["ModuleInfo"] = true, ["PSSession"] = true, ["CimSession"] = true
    };

    private readonly Dictionary<string, PowerShellHostedModule> _hosted = new(StringComparer.OrdinalIgnoreCase);
    private readonly SortedSet<string> _notes = new(StringComparer.Ordinal), _data = new(StringComparer.OrdinalIgnoreCase), _missing = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>What PowerShell 7 doesn't have, and what Windows PowerShell doesn't have.</summary>
    private readonly SortedSet<string> _legacy = new(StringComparer.OrdinalIgnoreCase), _unavailable = new(StringComparer.OrdinalIgnoreCase), _absent = new(StringComparer.OrdinalIgnoreCase);
    private bool _chosen, _windows;
    private readonly SortedSet<string> _external = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Works out what a script needs in order to run in a PowerShell packaged with it, or in Windows PowerShell. Unless that is
    /// chosen, only a script that can't work in PowerShell 7 uses Windows PowerShell.
    /// </summary>
    internal static PowerShellHostedScript Host(string text, string path, IReadOnlyList<string>? include = null, bool? windows = null, IReadOnlyList<string>? data = null)
    {
        var result = Host(text, path, include, windows == true, data);
        if (windows is not null || result.Legacy.Count == 0 || !OperatingSystem.IsWindows()) return result;
        var old = Host(text, path, include, true, data);
        return old.Succeeded && old.Unavailable.Count == 0 ? old with { Legacy = result.Legacy } : result;
    }

    private static PowerShellHostedScript Host(string text, string path, IReadOnlyList<string>? include, bool windows, IReadOnlyList<string>? data)
    {
        var syntax = Parser.ParseInput(text, path, out _, out var errors);
        var compiler = new PowerShellDynamicCompiler { _windows = windows };
        compiler._unit = compiler._script = new Unit("", path);
        foreach (var item in data ?? System.Array.Empty<string>()) compiler._included.Add(new(compiler._included.Count, Path.TrimEndingDirectorySeparator(Path.GetFullPath(item))));
        return compiler.HostScript(syntax, text, errors, include ?? System.Array.Empty<string>());
    }

    private PowerShellHostedScript HostScript(ScriptBlockAst syntax, string text, ParseError[] errors, IReadOnlyList<string> include)
    {
        _chosen = include.Count > 0;
        foreach (var name in include) HostModule(name, FolderOf(syntax), syntax, static _ => true);
        Requirements(syntax);
        Locate(syntax);
        var source = HostSource(syntax, text, errors, 0);
        FindCommands();
        foreach (var data in _included.Where(item => !_reached.Contains(item))) _notes.Add($"No script names {data.Path} through a path built from $PSScriptRoot, so none of them will find the included copy.");
        if (_absent.Count > 0) _notes.Add("These modules aren't on this machine in a suitable version, so they aren't included. They must be installed where the program runs: " + string.Join(", ", _absent));
        if (_unavailable.Count > 0) _notes.Add("Windows PowerShell 5.1 doesn't have these commands: " + string.Join(", ", _unavailable));
        return new(source, _blockers, _hosted.Values.OrderBy(static item => item.Name, StringComparer.OrdinalIgnoreCase).ToArray(), _external.ToArray())
        {
            Files = _files.OrderBy(static item => item.Number).ToArray(),
            Notes = _notes.ToArray(),
            Data = _data.ToArray(),
            Included = _included,
            Missing = _missing.ToArray(),
            StartsJobs = _called.Keys.Any(static name => Unqualified(name)?.ToLowerInvariant() is "start-job" or "sajb"),
            HasWindows = OperatingSystem.IsWindows() && _files.Select(static item => item.Source).Append(text).Any(static item => Desktop.IsMatch(item)),
            WindowsPowerShell = _windows,
            Legacy = _legacy.ToArray(),
            Unavailable = _unavailable.ToArray()
        };
    }

    /// <summary>PowerShell checks #Requires when the program runs. What can already be known is reported here.</summary>
    private void Requirements(ScriptBlockAst syntax)
    {
        if (SnapIn.IsMatch(syntax.Extent.Text)) _legacy.Add("#Requires -PSSnapin");
        if (syntax.ScriptRequirements is not { } needs) return;
        var version = _windows ? new Version(5, 1) : Version.Parse(PowerShellCompilationGeneratedPackageCatalog.GetVersion("Microsoft.PowerShell.SDK"));
        if (!_windows && needs.RequiredPSEditions.Contains("Desktop", StringComparer.OrdinalIgnoreCase) && !needs.RequiredPSEditions.Contains("Core", StringComparer.OrdinalIgnoreCase)) _legacy.Add("#Requires -PSEdition Desktop");
        if (needs.RequiredPSVersion > version || needs.RequiredPSEditions.Count > 0 && !needs.RequiredPSEditions.Contains(_windows ? "Desktop" : "Core", StringComparer.OrdinalIgnoreCase))
            Block(syntax, PowerShellDynamicBlockerKind.Syntax, "#Requires", $"The script requires a different PowerShell than {version}.");
        foreach (var module in needs.RequiredModules)
            _ = HostModule(module.Name, ".", syntax, item => Fits(item, module.Version, module.MaximumVersion is { } most ? Version.Parse(most.Replace("*", "65535")) : null, module.RequiredVersion), module.Guid);
    }

    private static bool Fits(Version? found, Version? minimum, Version? maximum, Version? exact)
        => (minimum is null || found >= minimum) && (maximum is null || found <= maximum) && (exact is null || found == exact);

    /// <summary>The script runs from another place, so what $MyInvocation says about it comes from the original path.</summary>
    private static (IScriptExtent, string)? OwnPath(VariableExpressionAst variable, int number)
    {
        // Inside a function or script block, $MyInvocation describes that instead.
        for (var parent = variable.Parent; parent is not null && !variable.VariablePath.IsScript; parent = parent.Parent)
            if (parent is FunctionDefinitionAst or ScriptBlockExpressionAst) return null;
        static string? Read(Ast? node, Ast of) => node is MemberExpressionAst { Static: false, Member: StringConstantExpressionAst member } item && item.Expression == of ? member.Value.ToLowerInvariant() : null;
        var first = variable.Parent;
        var path = "${env:HostedPath" + number + "}";
        return Read(first, variable) switch
        {
            // Started as a program, the script was called by the path of the program.
            "invocationname" when number == 0 => (first.Extent, path),
            "mycommand" when Read(first.Parent, first) is "path" or "definition" or "source" => (first.Parent.Extent, path),
            _ => null
        };
    }

    /// <summary>Packages the modules a command imports. A path becomes a name, because the module moves into the executable.</summary>
    private IEnumerable<(IScriptExtent, string)> HostImport(CommandAst command)
    {
        CommandElementAst? names = null;
        var limits = new Dictionary<string, Version>(StringComparer.OrdinalIgnoreCase);
        for (var index = 1; index < command.CommandElements.Count; index++)
        {
            var element = command.CommandElements[index];
            if (element is VariableExpressionAst { Splatted: true }) { names = null; break; }
            if (element is not CommandParameterAst parameter) { names ??= element; continue; }
            var known = ImportParameters.Keys.Where(item => item.Equals(parameter.ParameterName, StringComparison.OrdinalIgnoreCase)).ToArray() is { Length: 1 } exact ? exact : ImportParameters.Keys.Where(item => item.StartsWith(parameter.ParameterName, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (known.Length != 1) { Block(parameter, PowerShellDynamicBlockerKind.Command, "Import-Module", $"Import-Module has no parameter -{parameter.ParameterName} that can be used in a packaged script."); yield break; }
            // These take something that the script has already loaded, or that is on another computer.
            if (known[0] is "Assembly" or "ModuleInfo" or "PSSession" or "CimSession") yield break;
            var value = parameter.Argument ?? (ImportParameters[known[0]] ? command.CommandElements.ElementAtOrDefault(++index) : null);
            if (known[0].Equals("Name", StringComparison.OrdinalIgnoreCase)) names = value;
            else if (known[0].EndsWith("Version", StringComparison.OrdinalIgnoreCase))
            {
                // PowerShell writes a wildcard maximum such as 3.*.
                if (!Version.TryParse((value is ConstantExpressionAst number ? number.Extent.Text.Trim('\'', '"') : Text(value, FolderOf(command)))?.Replace("*", "65535"), out var version)) { Block(parameter, PowerShellDynamicBlockerKind.Command, "Import-Module", "The version of a module must be known when the script is packaged."); yield break; }
                limits[known[0].Equals("Version", StringComparison.OrdinalIgnoreCase) ? "MinimumVersion" : known[0]] = version;
            }
        }
        Version? Limit(string name) => limits.TryGetValue(name, out var version) ? version : null;
        foreach (var item in names is ArrayLiteralAst list ? list.Elements.Cast<Ast?>() : new Ast?[] { names })
        {
            if (Text(item, FolderOf(command)) is not { Length: > 0 } name) { if (!_chosen) Undecided(command, item); continue; }
            if (ModuleFolder(name, command) is not { } folder) { LeaveToRunTime(command, $"imports {name} from a location"); continue; }
            if (HostModule(name, folder, command, version => Fits(version, Limit("MinimumVersion"), Limit("MaximumVersion"), Limit("RequiredVersion"))) is { } packaged && packaged != name)
                yield return (item!.Extent, packaged.StartsWith("${", StringComparison.Ordinal) ? packaged : "'" + packaged.Replace("'", "''") + "'");
        }
    }

    private void Undecided(CommandAst command, Ast? name)
    {
        if (name is null || IsLocal(name)) Block(command, PowerShellDynamicBlockerKind.Command, "Import-Module", "The module to import must be known when the script is packaged: a name, or a path built from $PSScriptRoot. If the script works it out itself, name the module with --module.");
        else LeaveToRunTime(command, $"imports {name.Extent.Text}");
    }

    /// <summary>Adds a module and the modules it requires, and returns the name to import it by.</summary>
    private string? HostModule(string name, string folder, Ast source, Func<Version?, bool> accepts, Guid? guid = null)
    {
        if (PackagedModules.Contains(name) || _windows && WindowsModules.Contains(name)) return name;
        string? Refuse(string reason) { Block(source, PowerShellDynamicBlockerKind.Command, "Import-Module", $"The module '{name}' {reason}"); return null; }
        // Software such as Exchange brings modules that only exist on its servers. A path near the script is a mistake instead.
        string? Absent()
        {
            if (name.IndexOfAny(new[] { '/', '\\' }) >= 0 && !Path.IsPathRooted(name) || name.StartsWith(Path.GetDirectoryName(_script.Path)!, StringComparison.OrdinalIgnoreCase) || name.Contains("..", StringComparison.Ordinal)) return Refuse("was not found in a suitable version, so it cannot be packaged.");
            _absent.Add(name);
            return name;
        }
        if (FindModule(name, folder, accepts) is not { } file)
            return (Path.GetExtension(name).ToLowerInvariant() is ".psd1" or ".psm1" ? Installed(name, Path.GetFileNameWithoutExtension(name.Replace('\\', '/')), folder, source, accepts) : null) ?? Absent();
        var place = Path.GetDirectoryName(file)!;
        var leaf = Path.GetFileNameWithoutExtension(file);
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        if (windows.Length > 0 && file.StartsWith(windows + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) { _external.Add(leaf); return leaf; }
        // A checkout holds far more than the module, and possibly things that shouldn't be shipped.
        if (Directory.Exists(Path.Combine(place, ".git")) || File.Exists(Path.Combine(place, ".git"))) return Installed(file, leaf, folder, source, accepts) ?? Loose(file, source) ?? Refuse($"is a source checkout ({place}), and no installed module has its name and GUID. Install the module, or import the built one.");
        var named = Path.GetFileName(place).Equals(leaf, StringComparison.OrdinalIgnoreCase) || Path.GetFileName(Path.GetDirectoryName(place) ?? "").Equals(leaf, StringComparison.OrdinalIgnoreCase);
        if (!named) return Loose(file, source) ?? Installed(file, leaf, folder, source, accepts) ?? Refuse($"must be in a folder with its own name, because the whole folder is packaged ({place}).");
        if (_hosted.TryGetValue(leaf, out var known)) return SameFile(known.Folder, place) ? leaf : Refuse($"is imported from two places: {known.Folder} and {place}.");

        var manifest = ReadManifest(file);
        if (manifest is null) return Refuse("has a manifest that cannot be read.");
        // PowerShell checks this when the program starts, so another module with the same name is of no use.
        if (guid is not null && !(Guid.TryParse($"{manifest["GUID"]}", out var own) && own == guid)) return Refuse($"that this machine has is another one than the required {guid} ({place}).");
        if (_windows && (Version.TryParse($"{manifest["PowerShellVersion"]}", out var needs) && needs > new Version(5, 1) || manifest["CompatiblePSEditions"] is { } editions && !(editions is IEnumerable several and not string ? several.Cast<object?>() : new[] { editions }).Any(static item => "Desktop".Equals($"{item}", StringComparison.OrdinalIgnoreCase))))
            return Refuse("doesn't work in Windows PowerShell 5.1.");
        _hosted[leaf] = new(leaf, $"{manifest["ModuleVersion"] ?? "0.0"}", place) { NeedsPowerShell = !file.EndsWith(".psm1", StringComparison.OrdinalIgnoreCase) && (Manifest(file) != true || manifest["CmdletsToExport"] is not (null or "" or "*" or object[] { Length: 0 })) };
        foreach (var item in manifest["RequiredModules"] is IEnumerable many and not string and not IDictionary ? many.Cast<object?>() : new[] { manifest["RequiredModules"] })
        {
            Version? Limit(string key) => item is IDictionary table && Version.TryParse($"{table[key]}".Replace("*", "65535"), out var version) ? version : null;
            var needed = item is IDictionary entry ? $"{entry["ModuleName"]}" : $"{item}";
            if (needed.Length > 0) HostModule(needed, place, source, version => Fits(version, Limit("ModuleVersion"), Limit("MaximumVersion"), Limit("RequiredVersion")), item is IDictionary other && Guid.TryParse($"{other["GUID"]}", out var id) ? id : null);
        }
        return leaf;
    }

    /// <summary>A module that is only a script file can be packaged like one, wherever it is.</summary>
    private string? Loose(string file, Ast source) => file.EndsWith(".psm1", StringComparison.OrdinalIgnoreCase) && source is CommandAst or UsingStatementAst ? HostFile(file, source) : null;

    /// <summary>Takes the installed copy of a module whose own folder can't be packaged, and says so.</summary>
    private string? Installed(string file, string leaf, string folder, Ast source, Func<Version?, bool> accepts)
    {
        if (FindModule(leaf, folder, accepts) is not { } installed || SameFile(installed, file) || File.Exists(Path.Combine(Path.GetDirectoryName(installed)!, ".git")) || Directory.Exists(Path.Combine(Path.GetDirectoryName(installed)!, ".git"))) return null;
        var found = ReadManifest(installed);
        if (!File.Exists(file))
        {
            if (HostModule(leaf, folder, source, accepts) is null) return leaf;
            _notes.Add($"The script imports {file}, which isn't there. The installed {leaf} {found?["ModuleVersion"]} is included instead.");
            return leaf;
        }
        var wanted = ReadManifest(file);
        // The same name can belong to another module.
        if (wanted?["GUID"] is not { } id || found is null || !$"{id}".Equals($"{found["GUID"]}", StringComparison.OrdinalIgnoreCase)) return null;
        if (HostModule(leaf, folder, source, accepts) is not { } name) return leaf;
        _notes.Add($"The script imports {leaf} {wanted["ModuleVersion"]} from {Path.GetDirectoryName(file)}, which isn't a built module. The installed version {found["ModuleVersion"]} is included instead.");
        return name;
    }

    private static Hashtable? ReadManifest(string file)
    {
        if (!file.EndsWith(".psd1", StringComparison.OrdinalIgnoreCase)) return new();
        try { return Parser.ParseFile(file, out _, out _).Find(static node => node is HashtableAst, true)?.SafeGetValue() is Hashtable table ? new Hashtable(table, StringComparer.OrdinalIgnoreCase) : null; }
        catch (Exception error) when (error is InvalidOperationException or IOException) { return null; }
    }
}
