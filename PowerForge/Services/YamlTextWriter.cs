using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace PowerForge;

internal sealed class YamlTextWriter
{
    private static readonly HashSet<string> ReservedScalars = new(StringComparer.OrdinalIgnoreCase)
    {
        "true",
        "false",
        "yes",
        "no",
        "on",
        "off",
        "y",
        "n",
        "null",
        "~",
        "---",
        "..."
    };

    // These start or end something in YAML at some position. Quoting them everywhere keeps the rule simple.
    private static readonly char[] Indicators =
        { ' ', ':', '#', '{', '}', '[', ']', ',', '&', '*', '?', '|', '<', '>', '=', '!', '%', '@', '\\', '"' };

    // Numbers and dates of YAML 1.1 and 1.2. Times contain a colon, which is quoted anyway.
    private static readonly Regex NumberOrDate = new(
        @"^([-+]?([0-9][0-9_]*(\.[0-9_]*)?(e[-+]?[0-9]+)?|\.[0-9][0-9_]*(e[-+]?[0-9]+)?|0x[0-9a-f_]+|0o[0-7_]+|0b[01_]+|\.inf|\.nan)|[0-9]{4}-[0-9]{1,2}-[0-9]{1,2})$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private readonly StringBuilder _builder;
    private int _indent;

    public YamlTextWriter(int capacity = 0)
    {
        _builder = capacity > 0 ? new StringBuilder(capacity) : new StringBuilder();
    }

    public YamlTextWriter(StringBuilder builder)
    {
        _builder = builder ?? throw new ArgumentNullException(nameof(builder));
    }

    public IDisposable Indent()
    {
        _indent += 2;
        return new IndentScope(this);
    }

    public void WriteScalar(string key, string value)
    {
        if (string.IsNullOrWhiteSpace(key))
            throw new ArgumentException("YAML key is required.", nameof(key));

        AppendIndent();
        _builder.Append(key);
        _builder.Append(": ");
        _builder.AppendLine(EscapeScalar(value));
    }

    public void WriteOptionalScalar(string key, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value))
            WriteScalar(key, value!);
    }

    public void WriteSequence(string key, IReadOnlyList<string>? values)
    {
        if (values is null)
            return;

        var items = values.Where(static value => !string.IsNullOrWhiteSpace(value)).ToArray();
        if (items.Length == 0)
            return;

        WriteKey(key);
        foreach (var item in items)
            WriteSequenceItem(item);
    }

    /// <summary>Writes text of one or several lines. Unlike a scalar, it keeps its line breaks.</summary>
    public void WriteOptionalText(string key, string? value)
    {
        var text = (value ?? string.Empty).Replace("\r\n", "\n").Replace('\r', '\n').Trim();
        if (text.IndexOf('\n') < 0)
        {
            WriteOptionalScalar(key, text);
            return;
        }

        AppendIndent();
        _builder.Append(key);
        _builder.Append(": ");
        _builder.AppendLine(Quote(text));
    }

    public void WriteKey(string key)
    {
        if (string.IsNullOrWhiteSpace(key))
            throw new ArgumentException("YAML key is required.", nameof(key));

        AppendIndent();
        _builder.Append(key);
        _builder.AppendLine(":");
    }

    public void WriteSequenceItem(string value)
    {
        AppendIndent();
        _builder.Append("- ");
        _builder.AppendLine(EscapeScalar(value));
    }

    public void WriteSequenceItem(string key, string value)
    {
        if (string.IsNullOrWhiteSpace(key))
            throw new ArgumentException("YAML key is required.", nameof(key));

        AppendIndent();
        _builder.Append("- ");
        _builder.Append(key);
        _builder.Append(": ");
        _builder.AppendLine(EscapeScalar(value));
    }

    public override string ToString() => _builder.ToString();

    internal static string EscapeScalar(string value)
    {
        var normalized = (value ?? string.Empty).Replace("\r", string.Empty).Replace("\n", " ").Trim();
        if (normalized.Length == 0)
            return "\"\"";

        return CanBePlain(normalized) ? normalized : Quote(normalized);
    }

    /// <summary>Whether a reader gets the same text back when the value is written without quotes.</summary>
    private static bool CanBePlain(string value)
        => value != "-"
            && value[0] is not ('\'' or '`')
            && value.IndexOfAny(Indicators) < 0
            && !value.Any(NeedsEscape)
            && !ReservedScalars.Contains(value)
            && !NumberOrDate.IsMatch(value);

    private static string Quote(string value)
    {
        var quoted = new StringBuilder(value.Length + 2).Append('"');
        foreach (var character in value)
        {
            if (character is '\\' or '"')
                quoted.Append('\\').Append(character);
            else if (character == '\n')
                quoted.Append("\\n");
            else if (character == '\t')
                quoted.Append("\\t");
            else if (NeedsEscape(character))
                quoted.Append("\\u").Append(((int)character).ToString("X4"));
            else
                quoted.Append(character);
        }

        return quoted.Append('"').ToString();
    }

    // Control characters, line separators and characters that YAML does not allow in a file.
    private static bool NeedsEscape(char character)
        => char.IsControl(character) || character is '\u2028' or '\u2029' or '\uFEFF' or '\uFFFE' or '\uFFFF';

    private void AppendIndent()
    {
        if (_indent > 0)
            _builder.Append(' ', _indent);
    }

    private sealed class IndentScope : IDisposable
    {
        private readonly YamlTextWriter _writer;
        private bool _disposed;

        public IndentScope(YamlTextWriter writer)
        {
            _writer = writer;
        }

        public void Dispose()
        {
            if (_disposed)
                return;

            _writer._indent = Math.Max(0, _writer._indent - 2);
            _disposed = true;
        }
    }
}
