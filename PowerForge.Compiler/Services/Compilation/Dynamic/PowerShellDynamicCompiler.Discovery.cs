using System.Collections;
using System.Management.Automation;
using System.Management.Automation.Language;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text.RegularExpressions;

namespace PowerForge;

/// <summary>Finds the modules of commands that a script uses without importing them. PowerShell loads those by itself.</summary>
internal sealed partial class PowerShellDynamicCompiler
{
    private readonly Dictionary<string, (CommandAst Command, Unit Unit)> _called = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _defined = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>What replaces commands that PowerShell 7 no longer has.</summary>
    private static readonly Dictionary<string, string> Removed = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Get-WmiObject"] = "Get-CimInstance", ["gwmi"] = "Get-CimInstance", ["Set-WmiInstance"] = "Set-CimInstance", ["swmi"] = "Set-CimInstance", ["Invoke-WmiMethod"] = "Invoke-CimMethod", ["iwmi"] = "Invoke-CimMethod",
        ["Remove-WmiObject"] = "Remove-CimInstance", ["rwmi"] = "Remove-CimInstance", ["Register-WmiEvent"] = "Register-CimIndicationEvent", ["Get-EventLog"] = "Get-WinEvent"
    };

    /// <summary>Commands that open a window with a library that only an installed PowerShell has.</summary>
    private static readonly HashSet<string> Graphical = new(StringComparer.OrdinalIgnoreCase) { "Out-GridView", "ogv", "Show-Command", "shcm" };

    /// <summary>A module that is found can call commands of further modules.</summary>
    private void FindCommands()
    {
        var known = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        FollowModules();
        do FindCommands(known); while (FollowModules());
    }

    private void FindCommands(HashSet<string> known)
    {
        var open = new Dictionary<string, (CommandAst Command, Unit Unit)>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, use) in _called.ToArray())
        {
            if (!known.Add(name) || _defined.Contains(name)) continue;
            // Short names such as sc and curl can also be programs.
            var old = PowerShellPackagedCommands.OnlyInWindowsPowerShell.Contains(name) && (name.Contains('-') || Removed.ContainsKey(name));
            if (!_windows && (old || Graphical.Contains(name)))
            {
                _legacy.Add(name);
                _notes.Add(name + " " + (Graphical.Contains(name) ? "needs a library that only an installed PowerShell has" : "exists only in Windows PowerShell") + ", so it fails in the packaged PowerShell 7." + (Removed.TryGetValue(name, out var instead) ? $" Use {instead} instead." : ""));
                continue;
            }
            if (_windows && PowerShellPackagedCommands.NotInWindowsPowerShell.Contains(name)) { _unavailable.Add(name); continue; }
            if (old || PowerShellPackagedCommands.Names.Contains(name)) continue;
            var parts = name.Split('\\');
            if (parts.Length == 2 && Regex.IsMatch(name, @"^[\w.]+\\[\w-]+$")) { if (FindModule(parts[0], ".") is not null) Use(parts[0], use); }
            else if (Regex.IsMatch(name, @"^\w[\w-]*$")) open[name] = use;
        }
        if (open.Count == 0) return;
        foreach (var module in _hosted.Values.ToArray())
            if (new[] { ".psd1", ".psm1" }.Select(ending => Path.Combine(module.Folder, module.Name + ending)).FirstOrDefault(File.Exists) is { } file) Take(file, false);

        // Folders are searched in PowerShell's order, and the first module that has a command provides it.
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var place in ModulePlaces().Where(Directory.Exists))
            foreach (var folder in Directory.EnumerateDirectories(place).OrderBy(static item => item, StringComparer.OrdinalIgnoreCase))
            {
                if (open.Count == 0) return;
                if (seen.Add(Path.GetFileName(folder)) && FindModule(Path.GetFileName(folder), ".") is { } file) Take(file, true);
            }
        // Other names are usually programs, which must be installed where the script runs in any case.
        foreach (var name in open.Keys.Where(name => Regex.IsMatch(name, @"^[a-z]+-[a-z]\w*$", RegexOptions.IgnoreCase) && !_moduleCode.Values.Any(code => code.ContainsKey(name))))
            if (!_inModules.TryGetValue(name, out var caller)) _missing.Add(name);
            else if (!_optional.Contains(name)) _notes.Add($"The module {caller} calls {name}, which was not found, so it isn't included. It must be available where the program runs.");

        void Take(string file, bool add)
        {
            foreach (var name in Provides(file, open.Keys))
            {
                if (add && _inModules.TryGetValue(name, out var caller)) Quietly(caller, () => Use(Path.GetFileNameWithoutExtension(file), open[name]));
                else if (add) Use(Path.GetFileNameWithoutExtension(file), open[name]);
                open.Remove(name);
            }
        }
        void Use(string module, (CommandAst Command, Unit Unit) use)
        {
            _unit = use.Unit;
            HostModule(module, ".", use.Command, static _ => true);
            _unit = _script;
        }
    }

    /// <summary>The commands among the names that a module exports.</summary>
    private static string[] Provides(string file, IEnumerable<string> names)
    {
        string text;
        try { text = File.ReadAllText(file); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return System.Array.Empty<string>(); }
        var manifest = file.EndsWith(".psd1", StringComparison.OrdinalIgnoreCase);
        if (!manifest) return file.EndsWith(".psm1", StringComparison.OrdinalIgnoreCase) ? names.Where(name => Declares(text, name)).ToArray() : System.Array.Empty<string>();
        // Reading a manifest takes far longer than searching it.
        var keys = new[] { "FunctionsToExport", "CmdletsToExport", "AliasesToExport" };
        // A manifest without one of these lines exports everything of that kind.
        var all = text.IndexOf('*') >= 0 || keys.Any(key => text.IndexOf(key, StringComparison.OrdinalIgnoreCase) < 0);
        var possible = names.Where(name => all || text.Contains(name, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (possible.Length == 0 || ReadManifest(file) is not { } table) return System.Array.Empty<string>();
        var exports = keys.SelectMany(key => (!table.ContainsKey(key) ? new[] { "*" } : table[key] is IEnumerable many and not string ? many.Cast<object?>().Select(static item => $"{item}") : new[] { $"{table[key]}" }).Select(item => (Key: key, Name: item))).Where(static item => item.Name.Length > 0).ToArray();
        var found = new Lazy<(List<string> Parts, string Code, string Files)>(() => Parts(file, table));
        string Code() => found.Value.Code;
        string Files() => found.Value.Files;
        (string Kind, string Texts)[]? libraries = null;
        // Code often puts the path of a library together, for example for each .NET version, so any library of the module counts when it imports one.
        (string Kind, string Texts)[] Libraries() => libraries ??= found.Value.Parts.Where(static path => path.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
            .Concat((Imports(Code()) || Imports(Files())) ? ModuleFiles(Path.GetDirectoryName(file)!, "*.dll") : System.Array.Empty<string>()).Distinct(StringComparer.OrdinalIgnoreCase).SelectMany(static path => Read(path, CommandAttributes) ?? System.Array.Empty<(string, string)>()).ToArray();
        bool Has(string kind, string name) => kind switch
        {
            "FunctionsToExport" => Declares(Code(), name) || Declares(Files(), name),
            "AliasesToExport" => DeclaresAlias(Code(), name) || name.Contains('-') && (DeclaresAlias(Files(), name) || Holds(Libraries(), "AliasAttribute", name)),
            _ => name.Split(new[] { '-' }, 2) is { Length: 2 } parts && Holds(Libraries(), "CmdletAttribute", parts)
        };
        // A short alias in a file or library of the module often has the name of a program, which PowerShell prefers.
        // What a wildcard for everything stands for shows in the code, for each kind of command on its own.
        return possible.Where(name => exports.Any(export => !export.Name.Contains('*') ? export.Name.Equals(name, StringComparison.OrdinalIgnoreCase)
            : new WildcardPattern(export.Name, WildcardOptions.IgnoreCase).IsMatch(name) && (export.Name is not ("*" or "*-*") || Has(export.Key, name)))).ToArray();
    }

    /// <summary>The root module and the nested modules of a manifest, with those of the manifests among them and the modules that their code imports. The files are the script files that this code loads.</summary>
    private static (List<string> Parts, string Code, string Files) Parts(string file, Hashtable manifest)
    {
        var parts = new List<string>();
        var folder = Path.GetDirectoryName(file)!;
        var modules = new Lazy<string[]>(() => ModuleFiles(folder, "*.psd1").Concat(ModuleFiles(folder, "*.psm1")).ToArray());
        void Follow(string code)
        {
            if (!Imports(code)) return;
            foreach (var module in modules.Value.Where(module => Regex.IsMatch(code, @"(?<![\w-])" + Regex.Escape(Path.GetFileName(module)) + @"(?![\w-])", RegexOptions.IgnoreCase))) Take(module);
        }
        void Take(string path)
        {
            if (parts.Contains(path, StringComparer.OrdinalIgnoreCase)) return;
            parts.Add(path);
            var ending = Path.GetExtension(path).ToLowerInvariant();
            if (ending == ".psd1" && ReadManifest(path) is { } inner) Add(path, inner);
            if (ending is ".psm1" or ".ps1" && Read(path, File.ReadAllText) is { } code) Follow(code);
        }
        void Add(string from, Hashtable table)
        {
            var nested = table["NestedModules"] is IEnumerable many and not string and not IDictionary ? many.Cast<object?>() : new[] { table["NestedModules"] };
            foreach (var item in nested.Prepend(table["RootModule"] ?? table["ModuleToProcess"]))
            {
                var name = $"{(item is IDictionary named ? named["ModuleName"] : item)}";
                if (name.Length == 0) continue;
                var full = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(from)!, name.Replace('\\', Path.DirectorySeparatorChar)));
                // A name can leave out the ending, or be that of a folder with a module of the same name.
                foreach (var path in new[] { full, Path.Combine(full, Path.GetFileName(full)) }.SelectMany(static place => new[] { "", ".psd1", ".psm1", ".dll" }.Select(ending => place + ending)).Where(File.Exists)) Take(path);
            }
        }
        Add(file, manifest);
        while (true)
        {
            var count = parts.Count;
            var code = ReadCode(parts.Where(static path => Path.GetExtension(path).ToLowerInvariant() is ".psm1" or ".ps1"));
            var files = code.Contains(".ps1", StringComparison.OrdinalIgnoreCase) ? LoadedCode(folder, code) : "";
            // A loaded file can import modules, whose code can load further files.
            Follow(files);
            if (parts.Count == count) return (parts, code, files);
        }
    }

    private static bool Imports(string code) => Regex.IsMatch(code, @"\b(Import-Module|ipmo)\b", RegexOptions.IgnoreCase);

    /// <summary>The files a module can load. Its tests and examples often declare commands that it doesn't have.</summary>
    private static IEnumerable<string> ModuleFiles(string folder, string pattern) => Directory.EnumerateFiles(folder, pattern, new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = 0 })
        .Where(path => !Path.GetRelativePath(folder, path).Split(Path.DirectorySeparatorChar).SkipLast(1).Any(static part => part.ToLowerInvariant() is "test" or "tests" or "example" or "examples"));

    /// <summary>The code of the script files that a module refers to by name or by folder. Its build scripts often declare commands that it doesn't have.</summary>
    private static string LoadedCode(string folder, string code)
    {
        var open = ModuleFiles(folder, "*.ps1").Select(path => (Path: path, Names: Path.GetRelativePath(folder, path).Split(Path.DirectorySeparatorChar))).ToList();
        var every = Regex.IsMatch(code, @"PSScriptRoot[)}'""\s]*[\\/]?\*");
        var loaded = new List<string>();
        var text = code;
        while (true)
        {
            var next = open.Where(file => file.Names.Length == 1 && every || file.Names.Any(name => Regex.IsMatch(text, @"(?<![\w-])" + Regex.Escape(name) + @"(?![\w-])", RegexOptions.IgnoreCase))).ToArray();
            if (next.Length == 0) break;
            open.RemoveAll(next.Contains);
            var read = ReadCode(next.Select(static file => file.Path));
            loaded.Add(read);
            // A loaded file can load others. Its remaining text only names folders by chance.
            text = string.Join("\n", read.Split('\n').Where(static line => line.Contains(".ps1", StringComparison.OrdinalIgnoreCase)));
        }
        // A module can also load all files below its folder, without naming any.
        return loaded.Count > 0 ? string.Join("\n", loaded) : ReadCode(open.Select(static file => file.Path));
    }

    private static string ReadCode(IEnumerable<string> files) => string.Join("\n", files.Select(static path => Read(path, File.ReadAllText)));

    /// <summary>A file that can't be read must not stop the search in others.</summary>
    private static T? Read<T>(string path, Func<string, T> read) where T : class
    {
        try { return read(path); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>The [Cmdlet] and [Alias] attributes of the types in a library. An [Alias] of a parameter is not a command.</summary>
    private static (string Kind, string Texts)[] CommandAttributes(string path)
    {
        try
        {
            using var library = new PEReader(File.OpenRead(path));
            if (!library.HasMetadata) return System.Array.Empty<(string, string)>();
            var reader = library.GetMetadataReader();
            return reader.TypeDefinitions.SelectMany(type => reader.GetTypeDefinition(type).GetCustomAttributes()).Select(reader.GetCustomAttribute)
                .Select(attribute => (Kind: AttributeName(reader, attribute), attribute.Value)).Where(static attribute => attribute.Kind is "CmdletAttribute" or "AliasAttribute")
                .Select(attribute => (attribute.Kind, System.Text.Encoding.Latin1.GetString(reader.GetBlobBytes(attribute.Value)))).ToArray();
        }
        catch (BadImageFormatException) { return System.Array.Empty<(string, string)>(); }
    }

    private static string AttributeName(MetadataReader reader, CustomAttribute attribute) => attribute.Constructor.Kind == HandleKind.MemberReference
        && reader.GetMemberReference((MemberReferenceHandle)attribute.Constructor).Parent is { Kind: HandleKind.TypeReference } type ? reader.GetString(reader.GetTypeReference((TypeReferenceHandle)type).Name) : "";

    /// <summary>An attribute keeps each text after its length, such as the verb and then the noun of a cmdlet. The case of a name in a script can differ.</summary>
    private static bool Holds((string Kind, string Texts)[] attributes, string kind, params string[] texts) => texts.All(static text => text.Length is > 0 and <= 127)
        && string.Concat(texts.Select(static text => (char)text.Length + text)) is var held && attributes.Any(attribute => attribute.Kind == kind && attribute.Texts.Contains(held, StringComparison.OrdinalIgnoreCase));

    /// <summary>An alias is set by a command, or by an attribute of the function. The same attribute on a parameter comes after the word param.</summary>
    private static bool DeclaresAlias(string code, string name) => code.Contains(name, StringComparison.OrdinalIgnoreCase) && Regex.IsMatch(code, @"\b(Set|New)-Alias\s+(-Name\s+)?['""]?" + Regex.Escape(name) +
        @"(?![\w-])|^\s*(function|filter)\s+[^\s({]+\s*\{(?:(?!\bparam\s*\(|\bfunction\s).)*?\[Alias\([^)]*['""]" + Regex.Escape(name) + @"['""]", RegexOptions.IgnoreCase | RegexOptions.Multiline | RegexOptions.Singleline);

    private static bool Declares(string code, string name) => code.Contains(name, StringComparison.OrdinalIgnoreCase) && Regex.IsMatch(code, @"^\s*(function|filter)\s+(global:|script:)?" + Regex.Escape(name) + @"(?![\w-])", RegexOptions.IgnoreCase | RegexOptions.Multiline);
}
