#nullable enable
using System.Collections;
using System.Collections.Specialized;
using System.Globalization;
using System.Text;

namespace PowerForge.Generated.Dynamic;

/// <summary>An object with named properties, in the order they were added.</summary>
internal sealed class PSCustomObject
{
    private readonly OrderedDictionary _values = new(StringComparer.OrdinalIgnoreCase);
    internal IEnumerable<string> Names => _values.Keys.Cast<string>();
    internal int Count => _values.Count;
    internal bool Has(string name) => _values.Contains(Known(name));
    internal object? this[string name]
    {
        get => _values[Known(name)] is var value && value is Computed computed ? computed.Get(this) : value;
        set { if (_values[name] is Computed computed) computed.Set(this, name, value); else _values[name] = value; }
    }

    /// <summary>The script methods that Add-Member gave this object.</summary>
    private Dictionary<string, PsScriptBlock>? _methods;
    internal PsScriptBlock? Method(string name) => _methods?.GetValueOrDefault(name);
    
    /// <summary>Follows aliases to the property they stand for. Null when they only lead to each other.</summary>
    private string? Target(string name)
    {
        for (var passed = new HashSet<string>(StringComparer.OrdinalIgnoreCase); passed.Add(name);)
            if (_values[Known(name)] is Computed { Alias: { } next }) name = next; else return name;
        return null;
    }

    internal bool Settable(string name) => Target(name) is not { } target || _values[Known(target)] is not Computed computed || computed.IsSettable;
    internal string Kind(string name) => _values[Known(name)] is Computed computed ? computed.Alias is null ? "ScriptProperty" : "AliasProperty" : "NoteProperty";

    /// <summary>Adds a script method in place of whatever had its name.</summary>
    internal void Add(string name, PsScriptBlock method) { _values.Remove(name); (_methods ??= new(StringComparer.OrdinalIgnoreCase))[name] = method; }

    /// <summary>Adds a property in place of whatever had its name.</summary>
    internal void Note(string name, object? value) { _methods?.Remove(name); _values[name] = value; }

    /// <summary>A property whose value is worked out when it is read.</summary>
    internal sealed class Computed(string? alias, PsScriptBlock? getter, PsScriptBlock? setter)
    {
        internal string? Alias => alias;
        internal bool IsSettable => setter is not null;

        internal object? Get(PSCustomObject owner)
        {
            if (alias is not null) return owner.Target(alias) is { } target ? Members.Get(owner, target) : null;
            // An error in the block leaves the property empty.
            try { return getter?.On(owner); }
            catch (RuntimeException error) when (!error.IsUnsupported) { return null; }
        }

        internal void Set(PSCustomObject owner, string name, object? value)
        {
            if (alias is not null) Members.Set(owner, owner.Target(alias) ?? throw new RuntimeException($"The alias with name \"{name}\" contains a cycle."), value);
            else (setter ?? throw new RuntimeException($"Set accessor for property \"{name}\" is unavailable.")).On(owner, value);
        }
    }
    /// <summary>The name of an entry is also its key.</summary>
    private string Known(string name) => Entry && name.Equals("Key", StringComparison.OrdinalIgnoreCase) ? "Name" : name;
    internal void Remove(string name) => _values.Remove(name);

    /// <summary>This object stands for one entry of a dictionary being displayed.</summary>
    internal bool Entry { get; private init; }
    /// <summary>A dictionary as it is displayed. Generic ones have pairs with a key instead of entries with a name.</summary>
    internal static IEnumerable<object> Entries(IDictionary table)
    {
        var plain = table is Hashtable or OrderedDictionary;
        foreach (DictionaryEntry entry in table)
            yield return plain ? new PSCustomObject { Entry = true, ["Name"] = entry.Key, ["Value"] = entry.Value } : new PSCustomObject { ["Key"] = entry.Key, ["Value"] = entry.Value };
    }

    /// <summary>The table layout, when it does not show every property. Columns are written as in <see cref="ConsoleSink.Columns(string)"/>.</summary>
    internal string? Table { get; init; }

    internal PSCustomObject Copy()
    {
        var copy = new PSCustomObject { Table = Table };
        foreach (DictionaryEntry entry in _values) copy._values[entry.Key] = entry.Value;
        if (_methods is not null) copy._methods = new(_methods, StringComparer.OrdinalIgnoreCase);
        return copy;
    }

    public override string ToString() => Method("ToString") is { } own ? Ps.Str(own.On(this)) : "@{" + string.Join("; ", Names.Select(name => name + "=" + Nested(this[name]))) + "}";

    private static string Nested(object? value) => value is PSCustomObject ? "" : value is not string and IList ? value.GetType().ToString() : Ps.Str(value);
}

/// <summary>The result of a command that wrote nothing. It enumerates to no items, unlike null.</summary>
internal sealed class PsNothing { internal static readonly PsNothing Value = new(); }

/// <summary>A variable passed by reference to a .NET method.</summary>
internal sealed class PsReference(Cell cell)
{
    public object? Value { get => cell.Get(); set => cell.Set(value); }
    internal static PsReference To(Scope scope, object? value) { var cell = new Cell(scope, ""); cell.Set(value); return new(cell); }
}

/// <summary>[NullString]::Value: a null for a string parameter, where PowerShell passes $null as an empty string.</summary>
internal sealed class NullString
{
    private NullString() { }
    public static NullString Value { get; } = new();
    public override string ToString() => "";
}

/// <summary>What $ErrorActionPreference and the other preferences can say.</summary>
internal enum ActionPreference { SilentlyContinue, Stop, Continue, Inquire, Ignore, Suspend, Break }

internal class RuntimeException(string message, Exception? inner = null) : Exception(message, inner)
{
    /// <summary>A throw statement, or an error under ErrorActionPreference Stop, ends the script unless it is caught.</summary>
    internal bool Terminating { get; init; }
    internal object? Thrown { get; init; }
    /// <summary>An -ErrorVariable already has it.</summary>
    internal bool IsKept { get; set; }
    /// <summary>PowerShell can do this and a compiled script can't, so the error must not go unnoticed.</summary>
    internal bool IsUnsupported => _unsupported || InnerException is RuntimeException { IsUnsupported: true };
    internal static RuntimeException Unsupported(string message) => new(message) { _unsupported = true };
    private bool _unsupported;

    /// <summary>The function that $PSCmdlet.ThrowTerminatingError ends. The caller continues with its next statement.</summary>
    internal Scope? Leaves { get; init; }
    internal virtual string ErrorId => "RuntimeException";
}

/// <summary>A path that leads nowhere.</summary>
internal sealed class ItemNotFoundException(string message) : RuntimeException(message);

/// <summary>A command that is neither in the program nor on the computer.</summary>
internal sealed class CommandNotFoundException(string message) : RuntimeException(message);

/// <summary>A process that isn't there.</summary>
internal sealed class ProcessCommandException(string message) : SystemException(message);

/// <summary>What a [ref] variable holds doesn't fit the method.</summary>
internal sealed class ReferenceException(Exception inner) : RuntimeException(inner.Message, inner);

internal sealed class MethodInvocationException(string method, int count, Exception inner)
    : RuntimeException($"Exception calling \"{method}\" with \"{count}\" argument(s): \"{inner.Message}\"", inner);

internal sealed class PsExit(int code) : Exception { internal int Code { get; } = code; }

/// <summary>A return, break or continue on its way out of code that makes a value. The value is not made, and what it had so far becomes output.</summary>
internal abstract class PsLeaving : Exception
{
    internal List<object?> Items { get; } = new();
    internal void Flush(Out output) { foreach (var item in Items) output.Write(item); Items.Clear(); }
}

/// <summary>A return inside a statement used as a value, such as $x = if ($y) { return 1 }.</summary>
internal sealed class PsReturn(object place, object? value = null) : PsLeaving
{
    /// <summary>The call that ends.</summary>
    internal object Place { get; } = place;
    /// <summary>What a method of a class returns.</summary>
    internal object? Value { get; } = value;
}

/// <summary>A break or continue on its way to a loop in the code that called it. Without such a loop, it ends the script.</summary>
internal sealed class PsFlow(string? label, bool repeats) : PsLeaving
{
    internal bool Repeats { get; } = repeats;
    internal bool HasLabel => label is not null;
    internal bool Reaches(string loop) => label is null || label.Equals(loop, StringComparison.OrdinalIgnoreCase);
}

internal sealed class PsStopPipeline(object owner) : Exception { internal object Owner { get; } = owner; }

/// <summary>What a catch block sees as $_.</summary>
internal sealed class PsErrorRecord(Exception exception, object? target = null)
{
    private readonly string? _id;

    /// <summary>The one that scripts create.</summary>
    public PsErrorRecord(Exception exception, string errorId, ErrorCategory errorCategory, object? targetObject) : this(exception, targetObject)
        => (_id, CategoryInfo) = (errorId, new(errorCategory, exception, targetObject, ""));

    /// <summary>The same error, reported by a command.</summary>
    internal PsErrorRecord By(string command, string? caller = null) => _id is null || CategoryInfo.Activity.Length > 0 ? this
        : new(Exception, _id + "," + (caller ?? command), CategoryInfo.Category, TargetObject) { ErrorDetails = ErrorDetails, CategoryInfo = new(CategoryInfo.Category, Exception, TargetObject, command) };

    public PsErrorCategoryInfo CategoryInfo { get; private init; } = new(Kind(exception, target), exception, target, "");

    /// <summary>The kind of an error that comes without one, as far as its exception tells.</summary>
    private static ErrorCategory Kind(Exception exception, object? target) => exception switch
    {
        FileNotFoundException or DirectoryNotFoundException or ItemNotFoundException or CommandNotFoundException or ProcessCommandException => ErrorCategory.ObjectNotFound,
        UnauthorizedAccessException => ErrorCategory.PermissionDenied,
        _ => target is null ? ErrorCategory.NotSpecified : ErrorCategory.OperationStopped
    };

    public Exception Exception { get; } = exception;
    public object? TargetObject { get; } = target;
    /// <summary>A line that a program wrote to its error output.</summary>
    internal bool Plain { get; init; }
    /// <summary>What to show instead of the message of the exception.</summary>
    public PsErrorDetails? ErrorDetails { get; set; }
    public string FullyQualifiedErrorId => _id ?? (Exception is RuntimeException { Thrown: string text } ? text : Exception.GetType().Name);
    public override string ToString() => ErrorDetails?.Message ?? Exception.Message;
}

internal sealed class PsErrorCategoryInfo(ErrorCategory category, Exception exception, object? target, string activity)
{
    public ErrorCategory Category { get; } = category;
    public string Activity { get; set; } = activity;
    public string Reason { get; set; } = exception.GetType().Name;
    public string TargetName { get; set; } = target is null ? "" : Ps.Str(target);
    public string TargetType { get; set; } = target is null ? "" : target.GetType().Name;
    public string GetMessage() => $"{Category}: ({TargetName}:{TargetType}) [{Activity}], {Reason}";
    public override string ToString() => GetMessage();
}

internal sealed class PsErrorDetails(string message)
{
    public string Message { get; } = message;
    public override string ToString() => Message;
}

internal static partial class Ps
{
    internal static readonly object True = true, False = false;
    private static readonly object[] Small = Enumerable.Range(-128, 1152).Select(static value => (object)value).ToArray();

    internal static object Box(bool value) => value ? True : False;
    internal static object Box(int value) => value is >= -128 and < 1024 ? Small[value + 128] : value;

    /// <summary>What a preference or a parameter such as -ErrorAction says. Numbers are the short way to write one, as in -ErrorAction 0.</summary>
    internal static string Preference(object? value) => IsNumber(value) && value is not Enum ? ((ActionPreference)(int)Convert(value, typeof(int))).ToString() : Str(value);

    internal static object? N(object? value) => value is PsNothing ? null : value;

    internal static bool Truth(object? value) => value switch
    {
        null or PsNothing => false,
        Enum named => Truth(System.Convert.ChangeType(named, Enum.GetUnderlyingType(named.GetType()), CultureInfo.InvariantCulture)),
        bool flag => flag,
        string text => text.Length != 0,
        int number => number != 0,
        long number => number != 0,
        double number => number != 0,
        char letter => letter != 0,
        IList { Count: 0 } => false,
        // PowerShell only looks at the value of a big number when it is not in a list.
        IList { Count: 1 } list => list[0] is IList nested ? nested.Count != 0 : list[0] is System.Numerics.BigInteger || Truth(list[0]),
        IList => true,
        System.Numerics.BigInteger number => !number.IsZero,
        IConvertible number when IsNumber(number) => number.ToDouble(CultureInfo.InvariantCulture) != 0,
        _ => true
    };

    /// <summary>Text as PowerShell writes it inside a string: independent of the current culture.</summary>
    internal static string Str(object? value) => value switch
    {
        null or PsNothing => string.Empty,
        string text => text,
        bool flag => flag ? "True" : "False",
        PSCustomObject or PsErrorRecord or PsScriptBlock or PsMessage => value.ToString()!,
        Type type => TypeName(type),
        DateTime date => date.ToString(CultureInfo.InvariantCulture),
        IFormattable number => Text(number, CultureInfo.InvariantCulture),
        IDictionary => value.GetType().ToString(),
        System.Xml.XmlNode => value.GetType().ToString(),
        IEnumerable items and not IConvertible => string.Join(" ", items.Cast<object?>().Select(Element)),
        IEnumerator => string.Join(" ", Items(value).Select(Element)),
        _ => value.ToString() ?? string.Empty
    };

    /// <summary>Text as in a string or after a conversion, where PowerShell gives a type its short name.</summary>
    internal static string Worded(object? value) => value is Type type ? Short(type) : Str(value);

    private static readonly Dictionary<Type, string> Names = new()
    {
        [typeof(int)] = "int", [typeof(string)] = "string", [typeof(long)] = "long", [typeof(short)] = "short", [typeof(uint)] = "uint", [typeof(ulong)] = "ulong", [typeof(ushort)] = "ushort", [typeof(byte)] = "byte", [typeof(sbyte)] = "sbyte",
        [typeof(bool)] = "bool", [typeof(char)] = "char", [typeof(double)] = "double", [typeof(float)] = "float", [typeof(decimal)] = "decimal", [typeof(Guid)] = "guid", [typeof(DateTime)] = "datetime", [typeof(TimeSpan)] = "timespan", [typeof(Uri)] = "uri",
        [typeof(Version)] = "version", [typeof(System.Text.RegularExpressions.Regex)] = "regex", [typeof(Hashtable)] = "hashtable", [typeof(System.Collections.Specialized.OrderedDictionary)] = "ordered", [typeof(Array)] = "array", [typeof(System.Xml.XmlDocument)] = "xml",
        [typeof(Type)] = "type", [typeof(System.Net.IPAddress)] = "ipaddress", [typeof(CultureInfo)] = "cultureinfo", [typeof(System.Numerics.BigInteger)] = "bigint", [typeof(System.Net.Mail.MailAddress)] = "mailaddress", [typeof(System.Security.SecureString)] = "securestring",
        [typeof(void)] = "void", [typeof(PsScriptBlock)] = "scriptblock", [typeof(PSCustomObject)] = "psobject", [typeof(PSCredential)] = "pscredential", [typeof(CimInstance)] = "ciminstance"
    };

    private static string Short(Type type) => Names.TryGetValue(type, out var name) ? name
        : type.IsSZArray ? Short(type.GetElementType()!) + "[]"
        : type is { IsGenericType: true, IsGenericTypeDefinition: false, IsNested: false } ? $"{type.Namespace}.{type.Name.Split('`')[0]}[{string.Join(",", type.GetGenericArguments().Select(Short))}]"
        : TypeName(type);

    /// <summary>One item of a list written as text. A list inside a list shows only its type.</summary>
    internal static string Element(object? value) => value is PSCustomObject custom && custom.Method("ToString") is null ? "" : value is System.Xml.XmlNode node ? node.LocalName : value is IEnumerable and not (string or IDictionary or FileSystemInfo or Uri) ? value.GetType().ToString() : Str(value);

    /// <summary>PowerShell writes floating-point numbers with fewer digits than .NET does.</summary>
    internal static string Text(IFormattable value, CultureInfo culture) => value.ToString(value is double ? "G15" : value is float ? "G7" : null, culture);

    /// <summary>The runtime's own types carry the names of the PowerShell types they stand for.</summary>
    internal static string TypeName(Type type) => type.Namespace == "PowerForge.Generated.Dynamic" ? UserTypes.Space(type) + UserTypes.Name(type) : type.ToString().Replace(UserTypes.Namespace + ".", "");

    internal static bool IsNumber(object? value) => value is int or long or double or decimal or float or byte or short or sbyte or ushort or uint or ulong;

    internal static IEnumerable<object?> Items(object? value)
    {
        switch (value)
        {
            case PsNothing: yield break;
            case null: yield return null; yield break;
            case string or IDictionary or PSCustomObject: yield return value; yield break;
            case System.Data.DataTable rows: foreach (System.Data.DataRow row in rows.Rows) yield return row; yield break;
            case object?[] array:
                foreach (var item in array) yield return item;
                yield break;
            case IEnumerator entries and not IEnumerable:
                while (entries.MoveNext()) yield return entries.Current;
                yield break;
            case IEnumerable items and not System.Xml.XmlNode:
                foreach (var item in items) yield return item;
                yield break;
            default: yield return value; yield break;
        }
    }

    /// <summary>switch visits null once. A command that returned nothing gives it no values.</summary>
    internal static IEnumerable<object?> Cases(object? value) => value is null ? new object?[] { null } : Items(value);

    /// <summary>foreach skips null instead of visiting it once.</summary>
    internal static IEnumerable<object?> Loop(object? value) => value is null ? Enumerable.Empty<object?>() : Items(value);

    internal static object?[] Array(object? value) => value is null or PsNothing ? value is null ? new object?[] { null } : System.Array.Empty<object?>()
        : value is object?[] array ? array : Items(value).ToArray();

    internal static object Convert(object? value, Type target)
    {
        // Callers accept null for reference targets.
        if (value is PsNothing) value = null;
        if (target == typeof(object)) return value!;
        if (value is not null && target.IsInstanceOfType(value)) return value;
        if (value is PsScriptBlock block && target == typeof(System.Text.RegularExpressions.MatchEvaluator)) return (System.Text.RegularExpressions.MatchEvaluator)(match => Str(block.Capture(match)));
        if (target == typeof(string)) return value is char[] letters ? string.Join(" ", letters) : Worded(value);
        if (target == typeof(bool)) return value is IDictionary or PSCustomObject ? True : Box(Truth(value));
        var nullable = Nullable.GetUnderlyingType(target);
        if (nullable is not null) return value is null ? null! : Convert(value, nullable);
        try
        {
            return ConvertCore(value, target);
        }
        catch (EnumNameException error) { throw new RuntimeException($"Cannot convert value \"{Str(value)}\" to type \"{TypeName(target)}\"{error.Message}", error); }
        catch (InvalidCastException error) when (error.Message.StartsWith("Cannot convert", StringComparison.Ordinal)) { throw new RuntimeException(error.Message, error); }
        catch (Exception error) when (error is FormatException or OverflowException or InvalidCastException or ArgumentException)
        {
            throw new RuntimeException($"Cannot convert value \"{Str(value)}\" to type \"{TypeName(target)}\". Error: \"{error.Message}\"", error);
        }
    }

    /// <summary>Finds a type by its name while the program runs. A native program only has the types it was built with.</summary>
    private static Type? Named(string name)
    {
        if (name.EndsWith("[]", StringComparison.Ordinal)) return Named(name.Substring(0, name.Length - 2))?.MakeArrayType();
        if (name.IndexOf('[') > 0) throw RuntimeException.Unsupported($"Finding the type '{name}' by name is not supported in a compiled script.");
        if (name.Equals("object", StringComparison.OrdinalIgnoreCase)) return typeof(object);
        if (Names.FirstOrDefault(item => item.Value.Equals(name, StringComparison.OrdinalIgnoreCase)).Key is { } brief) return brief;
        foreach (var candidate in new[] { name, "System." + name })
        {
            if (Type.GetType(candidate, false, true) is { } found) return found;
            foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies()) if (assembly.GetType(candidate, false, true) is { IsPublic: true } other) return other;
        }
        return null;
    }

    private static object ConvertCore(object? value, Type target)
    {
        if (target == typeof(PSCustomObject)) return ToCustomObject(value);
        if (target == typeof(void)) return PsNothing.Value;
        if (target.IsArray) return ToArray(value, target.GetElementType()!);
        if (target == typeof(Array)) return value is null ? null! : ToArray(value, typeof(object));
        if (value is null) return target.IsValueType && IsNumeric(target) ? ToNumber(0, target) : target == typeof(char) ? '\0'
            : target.IsValueType ? throw new InvalidCastException($"Cannot convert null to type \"{TypeName(target)}\".") : null!;
        if (target.IsEnum && value is IList { Count: 1 } single) return Convert(single[0], target);
        if (target.IsEnum) return ToEnum(value, target);
        if (IsNumeric(target)) return ToNumber(value, target);
        if (target == typeof(char) && value is System.Numerics.BigInteger) throw new InvalidCastException("Object must implement IConvertible.");
        if (target == typeof(char) && value is not System.Array) return value is string { Length: 1 } text ? text[0] : (char)(ushort)ToNumber(value, typeof(ushort));
        var written = value as string ?? (value is IFormattable or char ? Str(value) : null);
        if (target == typeof(DateTime) && value is int or long) return new DateTime(System.Convert.ToInt64(value, CultureInfo.InvariantCulture));
        if (target == typeof(TimeSpan) && value is int or long) return new TimeSpan(System.Convert.ToInt64(value, CultureInfo.InvariantCulture));
        if (target == typeof(System.Xml.XmlDocument) && written is null && value is IEnumerable lines and not System.Xml.XmlNode) written = string.Join("\n", lines.Cast<object?>().Select(Str));
        if (written is not null)
        {
            if (target == typeof(Type)) return Named(written) ?? UserTypes.Find(written) ?? throw new InvalidCastException($"Cannot convert the \"{written}\" value of type \"System.String\" to type \"System.Type\".");
            if (target == typeof(System.Xml.XmlDocument)) return XmlNodes.Parse(written);
            if (target == typeof(DateTime)) return DateTime.Parse(written, CultureInfo.InvariantCulture);
            if (target == typeof(DateTimeOffset)) return DateTimeOffset.Parse(written, CultureInfo.InvariantCulture);
            if (target == typeof(TimeSpan)) return TimeSpan.Parse(written, CultureInfo.InvariantCulture);
            if (target == typeof(Guid)) return Guid.Parse(written);
            if (target == typeof(Version)) return Version.Parse(written);
            if (target == typeof(Uri)) return new Uri(written, UriKind.RelativeOrAbsolute);
            if (target == typeof(System.Text.RegularExpressions.Regex)) return new System.Text.RegularExpressions.Regex(written);
            if (target == typeof(System.Numerics.BigInteger))
            {
                if (value is double or float) return new System.Numerics.BigInteger(System.Convert.ToDouble(value, CultureInfo.InvariantCulture));
                if (value is decimal exact) return new System.Numerics.BigInteger(exact);
                return System.Numerics.BigInteger.TryParse(written, NumberStyles.Integer, CultureInfo.InvariantCulture, out var whole) || value is not string ? whole
                    : Scan(written.Trim()) switch { double real => new System.Numerics.BigInteger(real), decimal part => new System.Numerics.BigInteger(part), _ => System.Numerics.BigInteger.Parse(written, CultureInfo.InvariantCulture) };
            }
        }
        if (value is IDictionary source && typeof(IDictionary).IsAssignableFrom(target) && target == typeof(Hashtable))
        {
            var table = new Hashtable(StringComparer.OrdinalIgnoreCase);
            foreach (DictionaryEntry entry in source) table[entry.Key] = entry.Value;
            return table;
        }
        if (target.IsGenericType && value is IEnumerable and not string and not IDictionary && typeof(IList).IsAssignableFrom(target))
        {
            var list = (IList)Members.New(target);
            var element = target.GetGenericArguments()[0];
            foreach (var item in Items(value)) list.Add(Convert(item, element));
            return list;
        }
        if (target == typeof(Type) && value is string named && UserTypes.Find(named) is { } defined) return defined;
        if (UserTypes.Is(target) && value is IDictionary or PSCustomObject) return UserTypes.Create(target, value);
        if (UserTypes.Is(target) && !Members.Accepts(target, value)) throw Unlike(value, target);
        if (value is not IDictionary && !typeof(IDictionary).IsAssignableFrom(target) && !(value is IConvertible && typeof(IList).IsAssignableFrom(target)) && (value is not System.Array || System.Array.Exists(target.GetConstructors(), item => item.GetParameters() is { Length: 1 } only && only[0].ParameterType.IsInstanceOfType(value)))) return Members.New(target, value);
        throw Unlike(value, target);
    }

    /// <summary>The text after the type in the message about a name or number that an enumeration does not have.</summary>
    private sealed class EnumNameException(string message) : Exception(message);

    private static object ToEnum(object value, Type target)
    {
        var names = Enum.GetNames(target);
        if (value is System.Numerics.BigInteger) throw Unlike(value, target);
        if (value is string text)
        {
            // The beginning of a name is enough when no other name starts the same.
            var full = text.Split(',').Select(static part => part.Trim()).Select(part => names.FirstOrDefault(name => name.Equals(part, StringComparison.OrdinalIgnoreCase))
                ?? (part.Length > 0 && names.Where(name => name.StartsWith(part, StringComparison.OrdinalIgnoreCase)).ToArray() is { Length: 1 } only ? only[0] : part));
            try { value = Enum.Parse(target, string.Join(",", full), ignoreCase: true); }
            catch (ArgumentException) { throw new EnumNameException($". Error: \"Unable to match the identifier name {text} to a valid enumerator name. Specify one of the following enumerator names and try again:{Environment.NewLine}{string.Join(", ", names)}\""); }
        }
        var result = value is Enum && value.GetType() == target ? value : Enum.ToObject(target, ToNumber(value, Enum.GetUnderlyingType(target)));
        if (Enum.IsDefined(target, result) || target.IsDefined(typeof(FlagsAttribute), false) && !decimal.TryParse(result.ToString(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out _)) return result;
        throw new EnumNameException($" due to enumeration values that are not valid. Specify one of the following enumeration values and try again. The possible enumeration values are \"{string.Join(",", names)}\".");
    }

    /// <summary>A list is named by its type, not by what is in it.</summary>
    private static InvalidCastException Unlike(object value, Type target)
        => new($"Cannot convert the \"{(value is IEnumerable and not string ? TypeName(value.GetType()) : Str(value))}\" value of type \"{TypeName(value.GetType())}\" to type \"{TypeName(target)}\".");

    internal static bool IsNumeric(Type type) => type == typeof(int) || type == typeof(long) || type == typeof(double) || type == typeof(decimal) ||
        type == typeof(float) || type == typeof(byte) || type == typeof(short) || type == typeof(sbyte) || type == typeof(ushort) || type == typeof(uint) || type == typeof(ulong);

    private static object ToNumber(object? value, Type target)
    {
        if (value is char letter) value = (int)letter;
        if (value is string text)
        {
            text = text.Trim();
            if (text.Length == 0) value = 0;
            else if (target == typeof(double) && double.TryParse(text, CultureInfo.InvariantCulture, out var real)) return real;
            else if (target == typeof(float) && float.TryParse(text, CultureInfo.InvariantCulture, out var small)) return small;
            else if (target == typeof(decimal) && decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var exact)) return exact;
            else if (long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var whole)) value = whole;
            else if (Scan(text, target == typeof(ulong) || target == typeof(uint)) is { } number) value = number is System.Numerics.BigInteger big ? (decimal)big : number;
            else throw new FormatException($"The input string '{text}' was not in a correct format.");
        }
        // These can be larger than any other number, so each of these checks the range.
        else if (value is System.Numerics.BigInteger large)
            return Type.GetTypeCode(target) switch
            {
                TypeCode.Int32 => Box((int)large), TypeCode.Int64 => (long)large, TypeCode.Double => (double)large, TypeCode.Decimal => (decimal)large, TypeCode.Single => (float)large, TypeCode.Byte => (byte)large,
                TypeCode.Int16 => (short)large, TypeCode.SByte => (sbyte)large, TypeCode.UInt16 => (ushort)large, TypeCode.UInt32 => (uint)large, TypeCode.UInt64 => (object)(ulong)large, _ => throw Unlike(value, target)
            };
        else if (value is not IConvertible) throw Unlike(value!, target);
        return value is int same && target == typeof(int) ? Box(same) : System.Convert.ChangeType(value, target, CultureInfo.InvariantCulture)!;
    }

    private static Array ToArray(object? value, Type element)
    {
        if (value is null) return null!;
        var items = value is string && element == typeof(char) ? ((string)value).Cast<object?>().ToArray() : Array(value);
        var result = element == typeof(object) ? new object?[items.Length] : System.Array.CreateInstance(element, items.Length);
        for (var index = 0; index < items.Length; index++) result.SetValue(Convert(items[index], element), index);
        return result;
    }

    private static object ToCustomObject(object? value)
    {
        if (value is not IDictionary table) return value!;
        var result = new PSCustomObject();
        foreach (DictionaryEntry entry in table) result[Str(entry.Key)] = entry.Value;
        return result;
    }

    internal static object Object(params object?[] pairs)
    {
        var result = new PSCustomObject();
        for (var index = 0; index < pairs.Length; index += 2) result[Str(pairs[index])] = N(pairs[index + 1]);
        return result;
    }

    internal static object Table(params object?[] pairs) => Fill(new Hashtable(StringComparer.OrdinalIgnoreCase), pairs);
    internal static object Ordered(params object?[] pairs) => Fill(new OrderedDictionary(StringComparer.OrdinalIgnoreCase), pairs);

    private static object Fill(IDictionary table, object?[] pairs)
    {
        for (var index = 0; index < pairs.Length; index += 2)
        {
            var key = pairs[index] ?? throw new RuntimeException("A null key is not allowed in a hash literal.");
            if (table.Contains(key)) throw new RuntimeException($"Item has already been added. Key in dictionary: '{key}'  Key being added: '{key}'");
            table.Add(key, N(pairs[index + 1]));
        }
        return table;
    }
}
