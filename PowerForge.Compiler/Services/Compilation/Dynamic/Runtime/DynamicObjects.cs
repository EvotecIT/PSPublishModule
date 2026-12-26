#nullable enable
using System.Collections;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Xml;

namespace PowerForge.Generated.Dynamic;

/// <summary>Reads the attributes and child elements of an XML element as properties.</summary>
internal static class XmlNodes
{
    private static List<XmlNode> Find(XmlNode node, string name)
        => (node.Attributes?.Cast<XmlNode>() ?? Enumerable.Empty<XmlNode>()).Concat(node.ChildNodes.Cast<XmlNode>()).Where(item => item.LocalName.Equals(name, StringComparison.OrdinalIgnoreCase)).ToList();

    internal static IEnumerable<string> Names(XmlNode node)
        => (node.Attributes?.Cast<XmlNode>() ?? Enumerable.Empty<XmlNode>()).Concat(node.ChildNodes.Cast<XmlNode>()).Select(static item => item.LocalName).Distinct(StringComparer.OrdinalIgnoreCase);

    internal static bool Get(XmlNode node, string name, out object? value)
    {
        var found = Find(node, name);
        value = found.Count switch { 0 => null, 1 => Simple(found[0]), _ => found.Select(Simple).ToArray() };
        return found.Count > 0;
    }

    /// <summary>An element that only holds text is that text.</summary>
    private static object? Simple(XmlNode node) => node switch
    {
        XmlText or XmlCharacterData or XmlAttribute or XmlDeclaration or XmlProcessingInstruction => node.Value,
        { Attributes.Count: > 0 } => node,
        { HasChildNodes: false } => node.InnerText,
        { ChildNodes.Count: 1, FirstChild: XmlText } => node.InnerText,
        _ => node
    };

    /// <summary>False when nothing in the element has this name.</summary>
    internal static bool Set(XmlNode node, string name, object? value)
    {
        var found = Find(node, name);
        if (found.Count == 0)
        {
            if (node.GetType().GetProperties().Any(property => property.Name.Equals(name, StringComparison.OrdinalIgnoreCase))) return false;
            throw new RuntimeException($"Exception setting \"{name}\": \"The property '{name}' cannot be found on this object. Verify that the property exists and can be set.\"");
        }
        if (found.Count > 1 || found[0] is XmlElement && Simple(found[0]) is not string) throw new RuntimeException($"Cannot set \"{name}\" because only strings can be used as values to set XmlNode properties.");
        var text = Ps.Str(value);
        if (found[0] is XmlElement element) element.InnerText = text; else found[0].Value = text;
        return true;
    }

    /// <summary>[xml] of text. It can use short entities of its own. References to files and addresses in it are not followed.</summary>
    internal static XmlDocument Parse(string text)
    {
        var settings = new XmlReaderSettings { IgnoreWhitespace = true, DtdProcessing = DtdProcessing.Parse, CheckCharacters = false, XmlResolver = null, MaxCharactersFromEntities = 1024 };
        using var reader = XmlReader.Create(new StringReader(text), settings);
        var result = new XmlDocument();
        try { result.Load(reader); }
        catch (XmlException error) { throw new FormatException(error.Message, error); }
        return result;
    }
}

internal sealed partial class CommandStage
{
    private void SelectXml(object? value)
    {
        var sources = new List<(XmlNode Node, string Path)>();
        if (Has("Content")) foreach (var text in Ps.Items(this["Content"])) sources.Add((XmlNodes.Parse(Ps.Str(text)), "InputStream"));
        else if (Has("Path") || Has("LiteralPath")) foreach (var (path, literal) in Paths(this["Path"])) Read(path, literal);
        else foreach (var item in Ps.Items(value))
        {
            var label = item is PSCustomObject custom ? new[] { "Path", "LiteralPath", "PSPath" }.FirstOrDefault(custom.Has) : null;
            if (item is FileSystemInfo known) Read(known.FullName, true);
            else if (label is not null) foreach (var path in Ps.Items(((PSCustomObject)item!)[label])) Read(Ps.Str(path), label != "Path");
            else sources.Add((item as XmlNode ?? (XmlNode)Ps.Convert(item, typeof(XmlDocument)), "InputStream"));
        }
        var pattern = Ps.Str(this["XPath"]);
        void Read(string path, bool literal)
        {
            foreach (var file in Find(path, literal, true))
            {
                // Select-Xml reads a file as text, so what the file says about its encoding does not count.
                // A file that cannot be read does not keep the others from being searched.
                try { sources.Add((XmlNodes.Parse(File.ReadAllText(file.FullName)), file.FullName)); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or FormatException or XmlException) { Fail($"The file '{file.FullName}' cannot be read: {error.Message}", error); }
            }
        }
        foreach (var (node, path) in sources)
        {
            var names = new XmlNamespaceManager((node as XmlDocument ?? node.OwnerDocument!).NameTable);
            if (this["Namespace"] is IDictionary given) foreach (DictionaryEntry item in given) names.AddNamespace(Ps.Str(item.Key), Ps.Str(item.Value));
            foreach (XmlNode found in node.SelectNodes(pattern, names)!) Next.Write(Ps.Object("Node", found, "Path", path, "Pattern", pattern));
        }
    }
}

/// <summary>Members of COM objects, which .NET can only reach by name.</summary>
internal static class Com
{
    internal static bool Is(object target) => target is MarshalByRefObject && Marshal.IsComObject(target);

    internal static object New(string name)
    {
        if (!OperatingSystem.IsWindows()) throw new RuntimeException("COM objects are only available on Windows.");
        try { return Activator.CreateInstance(Type.GetTypeFromProgID(name) ?? Type.GetTypeFromCLSID(Guid.Empty)!)!; }
        catch (COMException error) { throw new RuntimeException(error.Message, error); }
    }

    private static bool IsUnknown(Exception error) => error is MissingMemberException or COMException { HResult: unchecked((int)0x80020006) or unchecked((int)0x80020003) };

    internal static object? Get(object target, string name)
    {
        try { return target.GetType().InvokeMember(name, BindingFlags.GetProperty, null, target, null); }
        catch (Exception error) when (IsUnknown(error) || error is TargetInvocationException { InnerException: { } inner } && IsUnknown(inner)) { return null; }
        catch (TargetInvocationException error) when (error.InnerException is not null) { throw new RuntimeException(error.InnerException.Message, error.InnerException); }
    }

    /// <summary>COM objects do not say what they have, other than by trying.</summary>
    internal static bool Has(object target, string name)
    {
        try { target.GetType().InvokeMember(name, BindingFlags.GetProperty, null, target, null); return true; }
        catch (Exception error) when (IsUnknown(error) || error is TargetInvocationException { InnerException: { } inner } && IsUnknown(inner)) { return false; }
        catch (TargetInvocationException) { return true; }
    }

    internal static void Set(object target, string name, object? value)
    {
        try { target.GetType().InvokeMember(name, BindingFlags.SetProperty, null, target, new[] { value }); }
        catch (Exception error) when (IsUnknown(error) || error is TargetInvocationException { InnerException: { } inner } && IsUnknown(inner)) { throw new RuntimeException($"The property '{name}' cannot be found on this object. Verify that the property exists and can be set."); }
        catch (TargetInvocationException error) when (error.InnerException is not null) { throw new RuntimeException($"Exception setting \"{name}\": \"{error.InnerException.Message}\"", error.InnerException); }
    }

    /// <summary>A property with arguments, such as Item, is called like a method.</summary>
    internal static object? Call(object target, string name, object?[] arguments)
    {
        var values = arguments.Select(static item => item is PsReference reference ? reference.Value : item is null ? Type.Missing : item).ToArray();
        var direct = new ParameterModifier(Math.Max(1, values.Length));
        for (var index = 0; index < arguments.Length; index++) direct[index] = arguments[index] is PsReference;
        try
        {
            var result = target.GetType().InvokeMember(name, BindingFlags.InvokeMethod | BindingFlags.GetProperty, null, target, values, values.Length == 0 ? null : new[] { direct }, null, null);
            for (var index = 0; index < arguments.Length; index++) if (arguments[index] is PsReference reference) reference.Value = values[index];
            return result ?? PsNothing.Value;
        }
        catch (Exception error) when (IsUnknown(error) || error is TargetInvocationException { InnerException: { } inner } && IsUnknown(inner)) { throw new RuntimeException($"Method invocation failed because [System.__ComObject] does not contain a method named '{name}'."); }
        catch (TargetInvocationException error) when (error.InnerException is not null) { throw new RuntimeException(error.InnerException.Message, error.InnerException); }
        catch (COMException error) { throw new RuntimeException(error.Message, error); }
    }

    internal static void SetItem(object target, object? index, object? value)
    {
        try { target.GetType().InvokeMember("Item", BindingFlags.SetProperty, null, target, (index is IList many ? Ps.Array(many) : new[] { index }).Append(value).ToArray()); }
        catch (TargetInvocationException error) when (error.InnerException is not null) { throw new RuntimeException(error.InnerException.Message, error.InnerException); }
    }
}

/// <summary>$Host, as far as a program without PowerShell has one.</summary>
internal sealed class PsHost
{
    internal static readonly PsHost Current = new();

    /// <summary>The size that PowerShell uses when the output does not go to a window. On Windows that is still the size of the console, when there is one.</summary>
    internal static (PsSize Buffer, PsSize Window) Unseen => !OperatingSystem.IsWindows() ? (new(80, 24), new(80, 24)) : ConsoleSize.Read() ?? (new(120, 30), new(120, 30));
    private static Hashtable? _versions;
    public string Name => "ConsoleHost";
    public Version Version { get; private set; } = new(7, 6);
    public System.Globalization.CultureInfo CurrentCulture => System.Globalization.CultureInfo.CurrentCulture;
    public System.Globalization.CultureInfo CurrentUICulture => System.Globalization.CultureInfo.CurrentUICulture;
    public PsHostUI UI { get; } = new();
    public void SetShouldExit(int code) => throw new PsExit(code);

    /// <summary>$PSVersionTable. It names the PowerShell whose behavior the program follows.</summary>
    internal static Hashtable Versions(string version)
    {
        if (_versions is not null) return _versions;
        Current.Version = System.Version.Parse(version);
        return _versions = new Hashtable(StringComparer.OrdinalIgnoreCase)
        {
            ["PSVersion"] = Current.Version, ["PSEdition"] = "Core", ["GitCommitId"] = version, ["OS"] = RuntimeInformation.OSDescription, ["Platform"] = Environment.OSVersion.Platform.ToString(),
            ["PSCompatibleVersions"] = new[] { "1.0", "2.0", "3.0", "4.0", "5.0", "5.1", "6.0", "7.0" }.Select(System.Version.Parse).ToArray(),
            ["PSRemotingProtocolVersion"] = new Version(2, 4), ["SerializationVersion"] = new Version(1, 1, 0, 1), ["WSManStackVersion"] = new Version(3, 0)
        };
    }
}

internal sealed class PsHostUI
{
    public PsHostRawUI RawUI { get; } = new();
    public void Write(string text) => Console.Out.Write(text);
    public void Write(ConsoleColor foreground, ConsoleColor background, string text) => Colored(foreground, background, () => Console.Out.Write(text));
    public void WriteLine() => Console.Out.WriteLine();
    public void WriteLine(string text) => Console.Out.WriteLine(text);
    public void WriteLine(ConsoleColor foreground, ConsoleColor background, string text) => Colored(foreground, background, () => Console.Out.WriteLine(text));
    public void WriteErrorLine(string text) => Console.Error.WriteLine(text);
    public void WriteWarningLine(string text) => Console.Out.WriteLine("WARNING: " + text);
    public void WriteVerboseLine(string text) => Console.Out.WriteLine("VERBOSE: " + text);
    public void WriteDebugLine(string text) => Console.Out.WriteLine("DEBUG: " + text);
    public string ReadLine() => Console.In.ReadLine() ?? "";
    public System.Security.SecureString ReadLineAsSecureString() => Secrets.Read();

    private static void Colored(ConsoleColor foreground, ConsoleColor background, Action write)
    {
        if (Console.IsOutputRedirected) { write(); return; }
        (Console.ForegroundColor, Console.BackgroundColor) = (foreground, background);
        try { write(); } finally { Console.ResetColor(); }
    }
}

/// <summary>Reads the size of the console of this program, also when its output goes elsewhere.</summary>
internal static class ConsoleSize
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Info { public short Width, Height, CursorLeft, CursorTop, Attributes, Left, Top, Right, Bottom, MaximumWidth, MaximumHeight; }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "CreateFileW")]
    private static extern Microsoft.Win32.SafeHandles.SafeFileHandle Open(string name, uint access, uint share, IntPtr security, uint mode, uint flags, IntPtr template);

    [DllImport("kernel32.dll")]
    private static extern bool GetConsoleScreenBufferInfo(Microsoft.Win32.SafeHandles.SafeFileHandle console, out Info info);

    internal static (PsSize Buffer, PsSize Window)? Read()
    {
        using var console = Open("CONOUT$", 0xC0000000, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
        return !console.IsInvalid && GetConsoleScreenBufferInfo(console, out var info) && info.Width > 0
            ? (new(info.Width, info.Height), new(info.Right - info.Left + 1, info.Bottom - info.Top + 1)) : null;
    }
}

internal sealed class PsHostRawUI
{
    public string WindowTitle { get => OperatingSystem.IsWindows() && !Console.IsOutputRedirected ? Console.Title : ""; set { if (!Console.IsOutputRedirected) Console.Title = value; } }
    public ConsoleColor ForegroundColor { get => Console.ForegroundColor; set { if (!Console.IsOutputRedirected) Console.ForegroundColor = value; } }
    public ConsoleColor BackgroundColor { get => Console.BackgroundColor; set { if (!Console.IsOutputRedirected) Console.BackgroundColor = value; } }
    public bool KeyAvailable => !Console.IsInputRedirected && Console.KeyAvailable;
    public PsSize WindowSize => Console.IsOutputRedirected ? PsHost.Unseen.Window : new(Console.WindowWidth, Console.WindowHeight);
    public PsSize BufferSize => Console.IsOutputRedirected ? PsHost.Unseen.Buffer : new(Console.BufferWidth, Console.BufferHeight);
    public PsPoint CursorPosition => Console.IsOutputRedirected ? new(0, 0) : new(Console.CursorLeft, Console.CursorTop);
    public void FlushInputBuffer() { while (KeyAvailable) Console.ReadKey(true); }
    public PsKey ReadKey() => ReadKey("IncludeKeyDown");
    public PsKey ReadKey(string options)
    {
        if (Console.IsInputRedirected) throw new RuntimeException("Cannot read a key, because the input of the program is redirected.");
        var key = Console.ReadKey(options.Contains("NoEcho", StringComparison.OrdinalIgnoreCase));
        return new((int)key.Key, key.KeyChar);
    }
}

internal sealed class PsSize(int width, int height) { public int Width => width; public int Height => height; public override string ToString() => $"{width},{height}"; }
internal sealed class PsPoint(int x, int y) { public int X => x; public int Y => y; public override string ToString() => $"{x},{y}"; }
internal sealed class PsKey(int code, char letter) { public int VirtualKeyCode => code; public char Character => letter; public bool KeyDown => true; public override string ToString() => $"{code},{letter},0,True"; }

/// <summary>The -Method of a web request.</summary>
public enum WebRequestMethod { Default, Get, Head, Post, Put, Delete, Trace, Options, Merge, Patch }

/// <summary>The kinds of errors that PowerShell knows.</summary>
public enum ErrorCategory
{
    NotSpecified, OpenError, CloseError, DeviceError, DeadlockDetected, InvalidArgument, InvalidData, InvalidOperation, InvalidResult, InvalidType, MetadataError, NotImplemented, NotInstalled, ObjectNotFound, OperationStopped, OperationTimeout, SyntaxError,
    ParserError, PermissionDenied, ResourceBusy, ResourceExists, ResourceUnavailable, ReadError, WriteError, FromStdErr, SecurityError, ProtocolError, ConnectionError, AuthenticationError, LimitsExceeded, QuotaExceeded, NotEnabled
}
