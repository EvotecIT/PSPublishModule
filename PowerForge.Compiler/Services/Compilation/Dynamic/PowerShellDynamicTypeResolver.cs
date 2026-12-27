using System.Management.Automation.Language;

namespace PowerForge;

/// <summary>Resolves the .NET types a dynamic script names. Types that only PowerShell provides do not resolve.</summary>
internal sealed class PowerShellDynamicTypeResolver
{
    private const string Runtime = "global::PowerForge.Generated.Dynamic.";

    private static readonly Dictionary<string, string> Accelerators = new(StringComparer.OrdinalIgnoreCase)
    {
        ["int"] = "System.Int32", ["long"] = "System.Int64", ["short"] = "System.Int16", ["uint"] = "System.UInt32", ["ulong"] = "System.UInt64",
        ["ushort"] = "System.UInt16", ["byte"] = "System.Byte", ["sbyte"] = "System.SByte", ["float"] = "System.Single", ["single"] = "System.Single",
        ["double"] = "System.Double", ["decimal"] = "System.Decimal", ["bool"] = "System.Boolean", ["char"] = "System.Char", ["string"] = "System.String",
        ["object"] = "System.Object", ["void"] = "System.Void", ["switch"] = "System.Boolean", ["hashtable"] = "System.Collections.Hashtable",
        ["regex"] = "System.Text.RegularExpressions.Regex", ["datetime"] = "System.DateTime", ["timespan"] = "System.TimeSpan", ["guid"] = "System.Guid",
        ["uri"] = "System.Uri", ["version"] = "System.Version", ["math"] = "System.Math", ["type"] = "System.Type", ["bigint"] = "System.Numerics.BigInteger",
        ["ipaddress"] = "System.Net.IPAddress", ["cultureinfo"] = "System.Globalization.CultureInfo", ["mailaddress"] = "System.Net.Mail.MailAddress", ["array"] = "System.Array",
        ["securestring"] = "System.Security.SecureString", ["xml"] = "System.Xml.XmlDocument", ["System.Management.Automation.SwitchParameter"] = "System.Boolean"
    };

    private static readonly HashSet<string> CustomObjects = new(StringComparer.OrdinalIgnoreCase)
        { "pscustomobject", "psobject", "System.Management.Automation.PSObject", "System.Management.Automation.PSCustomObject" };

    /// <summary>The types of WMI and of services, which other systems don't have.</summary>
    private static (string, string)[] Windows => Path.DirectorySeparatorChar != '\\' ? Array.Empty<(string, string)>() : new[] { ("ciminstance", "CimInstance"), ("Microsoft.Management.Infrastructure.CimInstance", "CimInstance"), ("Microsoft.Management.Infrastructure.CimException", "CimException"), ("Microsoft.PowerShell.Commands.ServiceCommandException", "ServiceCommandException"), ("Microsoft.PowerShell.Commands.ServiceStartupType", "ServiceStartupType") }
        .Concat(new[] { "ServiceController", "ServiceControllerStatus", "ServiceStartMode", "ServiceType" }.SelectMany(static name => new[] { ("System.ServiceProcess." + name, name), ("ServiceProcess." + name, name) }))
        .Concat(new[] { ("System.ServiceProcess.TimeoutException", "ServiceTimeoutException"), ("ServiceProcess.TimeoutException", "ServiceTimeoutException") }).ToArray();

    /// <summary>PowerShell's own types that the runtime has a version of.</summary>
    private static readonly Dictionary<string, string> RuntimeTypes = new[]
        { ("ErrorRecord", "PsErrorRecord"), ("WarningRecord", "PsWarningRecord"), ("VerboseRecord", "PsVerboseRecord"), ("DebugRecord", "PsDebugRecord"), ("InformationRecord", "PsInformationRecord"), ("RuntimeException", "RuntimeException"), ("PSCredential", "PSCredential"), ("ErrorCategory", "ErrorCategory"), ("ErrorDetails", "PsErrorDetails"), ("ItemNotFoundException", "ItemNotFoundException"), ("CommandNotFoundException", "CommandNotFoundException"), ("ErrorCategoryInfo", "PsErrorCategoryInfo"), ("PSReference", "PsReference"), ("ActionPreference", "ActionPreference"), ("Language.NullString", "NullString") }
        .Select(static item => ("System.Management.Automation." + item.Item1, item.Item2))
        .Concat(new[] { ("pscredential", "PSCredential"), ("ref", "PsReference"), ("NullString", "NullString"), ("Microsoft.PowerShell.Commands.WebRequestSession", "WebRequestSession"), ("Microsoft.PowerShell.Commands.WebRequestMethod", "WebRequestMethod"), ("Microsoft.PowerShell.Commands.ProcessCommandException", "ProcessCommandException"), ("Microsoft.PowerShell.Commands.WriteErrorException", "WriteErrorException"), ("Microsoft.PowerShell.Commands.HttpResponseException", "HttpResponseException"), ("System.Management.Automation.Host.Size", "PsSize"), ("System.Management.Automation.Host.Coordinates", "PsPoint") })
        .Concat(Windows)
        .ToDictionary(static item => item.Item1, static item => item.Item2, StringComparer.OrdinalIgnoreCase);

    private static readonly string[] Assemblies =
    {
        "System.Private.CoreLib", "System.Runtime", "System.Collections", "System.Collections.Concurrent", "System.Collections.Specialized", "System.Collections.NonGeneric",
        "System.Linq", "System.IO.Compression", "System.IO.Compression.ZipFile", "System.IO.FileSystem.DriveInfo", "System.IO.Pipes", "System.Text.RegularExpressions", "System.Text.Json",
        "System.Diagnostics.Process", "System.Diagnostics.FileVersionInfo", "System.Diagnostics.StackTrace", "System.Net.Primitives", "System.Net.Http", "System.Net.NameResolution",
        "System.Net.NetworkInformation", "System.Net.Mail", "System.Net.Sockets", "System.Net.Security", "System.Net.ServicePoint", "System.Net.WebClient", "System.Net.Requests", "System.Web.HttpUtility", "System.Private.Uri",
        "System.Runtime.InteropServices", "System.Runtime.Numerics", "System.Security.Cryptography", "System.Security.Claims", "System.Security.Principal.Windows", "System.Security.AccessControl", "System.Private.Xml", "System.Private.Xml.Linq", "System.Xml.ReaderWriter", "System.Xml.XDocument",
        "System.ComponentModel.Primitives", "System.Data.Common", "System.Drawing.Primitives", "System.ComponentModel.TypeConverter", "System.Console", "Microsoft.Win32.Registry", "Microsoft.Win32.Primitives", "mscorlib", "System", "System.Core", "System.Xml"
    };

    private readonly List<string> _namespaces = new() { "System" };
    private readonly Dictionary<string, Type?> _found = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The types a native build must keep, because the script reaches their members by name.</summary>
    internal HashSet<Type> Named { get; } = new();
    /// <summary>Finds the types that the script defines, which win over those of .NET.</summary>
    internal Func<string, string?>? Own { get; set; }
    internal void Import(string name) => _namespaces.Add(name);

    /// <summary>Returns the C# name of the type, or null when a compiled script cannot use it.</summary>
    internal string? Resolve(ITypeName name)
    {
        if (name is ArrayTypeName array)
        {
            // C# writes the outer array first, PowerShell last.
            var ranks = "";
            ITypeName item = array;
            for (; item is ArrayTypeName part; item = part.ElementType) ranks += "[" + new string(',', part.Rank - 1) + "]";
            return Resolve(item) is { } element ? element + ranks : null;
        }
        if (name is GenericTypeName generic)
        {
            var arguments = generic.GenericArguments.Select(Resolve).ToArray();
            var definition = Find(generic.TypeName.FullName + "`" + arguments.Length);
            if (definition is null || arguments.Any(static argument => argument is null)) return null;
            Named.Add(definition);
            return PowerShellCSharpSymbolRenderer.TypeName(definition).Split('<')[0] + "<" + string.Join(", ", arguments) + ">";
        }
        if (Own?.Invoke(name.FullName) is { } own) return own;
        if (RuntimeTypes.TryGetValue(name.FullName, out var stand)) return Runtime + stand;
        if (CustomObjects.Contains(name.FullName)) return Runtime + "PSCustomObject";
        if (name.FullName.Equals("scriptblock", StringComparison.OrdinalIgnoreCase)) return Runtime + "PsScriptBlock";
        if (Find(name.FullName) is not { } type) return null;
        if (type.IsAbstract && type.IsSealed || type != typeof(void)) Named.Add(type);
        return PowerShellCSharpSymbolRenderer.TypeName(type);
    }

    /// <summary>The .NET type itself, or null when the script defines it or a part of it.</summary>
    internal Type? Find(ITypeName name) => name switch
    {
        ArrayTypeName array => array.Rank == 1 ? Find(array.ElementType)?.MakeArrayType() : Find(array.ElementType)?.MakeArrayType(array.Rank),
        GenericTypeName generic => Find(generic.TypeName.FullName + "`" + generic.GenericArguments.Count) is { } definition && generic.GenericArguments.Select(Find).ToArray() is var arguments && arguments.All(static item => item is not null)
            ? definition.MakeGenericType(arguments!) : null,
        _ => RuntimeTypes.ContainsKey(name.FullName) ? null : Find(name.FullName)
    };

    private Type? Find(string name)
    {
        if (_found.TryGetValue(name, out var known)) return known;
        var names = Accelerators.TryGetValue(name, out var accelerator) ? new[] { accelerator } : new[] { name }.Concat(_namespaces.Select(prefix => prefix + "." + name));
        foreach (var candidate in names)
            foreach (var assembly in Assemblies)
            {
                Type? type;
                try { type = Type.GetType(candidate + ", " + assembly, throwOnError: false, ignoreCase: true); }
                catch (Exception error) when (error is FileLoadException or BadImageFormatException or ArgumentException) { continue; }
                if (type is { IsPublic: true } or { IsNestedPublic: true }) return _found[name] = type;
            }
        return _found[name] = null;
    }
}
