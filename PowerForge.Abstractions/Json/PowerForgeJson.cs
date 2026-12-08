using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PowerForge;

/// <summary>
/// Shared, read-only <see cref="JsonSerializerOptions"/> presets for the reflection-based serializer. Each preset
/// matches settings that many call sites built by hand, so moving a site onto a preset leaves its JSON unchanged.
/// Use <see cref="Create"/> to add converters or change a setting without touching the shared instance.
/// Code that must stay trimming- and AOT-safe should use a source-generated <c>JsonSerializerContext</c> instead.
/// </summary>
public static class PowerForgeJson
{
    private const string ReflectionMessage = "The presets use the reflection-based JSON serializer.";

    private static JsonSerializerOptions? _report;
    private static JsonSerializerOptions? _reportCamel;
    private static JsonSerializerOptions? _webApi;
    private static JsonSerializerOptions? _webApiIndented;
    private static JsonSerializerOptions? _configRead;
    private static JsonSerializerOptions? _configWrite;

    /// <summary>Indented output with default naming. Nulls are written and enums are numbers.</summary>
    public static JsonSerializerOptions Report
    {
#if NET8_0_OR_GREATER
        [RequiresUnreferencedCode(ReflectionMessage)]
        [RequiresDynamicCode(ReflectionMessage)]
#endif
        get => _report ?? Publish(ref _report, new JsonSerializerOptions { WriteIndented = true });
    }

    /// <summary>Indented output with camelCase property names. Nulls are written and enums are numbers.</summary>
    public static JsonSerializerOptions ReportCamel
    {
#if NET8_0_OR_GREATER
        [RequiresUnreferencedCode(ReflectionMessage)]
        [RequiresDynamicCode(ReflectionMessage)]
#endif
        get => _reportCamel ?? Publish(ref _reportCamel, new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            WriteIndented = true,
        });
    }

    /// <summary>
    /// The <see cref="JsonSerializerDefaults.Web"/> defaults: camelCase names, case-insensitive reads and numbers
    /// accepted from strings. Use it for third-party HTTP APIs.
    /// </summary>
    public static JsonSerializerOptions WebApi
    {
#if NET8_0_OR_GREATER
        [RequiresUnreferencedCode(ReflectionMessage)]
        [RequiresDynamicCode(ReflectionMessage)]
#endif
        get => _webApi ?? Publish(ref _webApi, new JsonSerializerOptions(JsonSerializerDefaults.Web));
    }

    /// <summary>The <see cref="WebApi"/> defaults with indented output.</summary>
    public static JsonSerializerOptions WebApiIndented
    {
#if NET8_0_OR_GREATER
        [RequiresUnreferencedCode(ReflectionMessage)]
        [RequiresDynamicCode(ReflectionMessage)]
#endif
        get => _webApiIndented ?? Publish(ref _webApiIndented, new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            WriteIndented = true,
        });
    }

    /// <summary>
    /// Tolerant configuration reader: case-insensitive names, comments and trailing commas allowed, enums read from
    /// their names.
    /// </summary>
    public static JsonSerializerOptions ConfigRead
    {
#if NET8_0_OR_GREATER
        [RequiresUnreferencedCode(ReflectionMessage)]
        [RequiresDynamicCode(ReflectionMessage)]
#endif
        get => _configRead ?? Publish(ref _configRead, new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
            Converters = { new JsonStringEnumConverter() },
        });
    }

    /// <summary>Indented configuration writer: nulls omitted, enums written as their names.</summary>
    public static JsonSerializerOptions ConfigWrite
    {
#if NET8_0_OR_GREATER
        [RequiresUnreferencedCode(ReflectionMessage)]
        [RequiresDynamicCode(ReflectionMessage)]
#endif
        get => _configWrite ?? Publish(ref _configWrite, new JsonSerializerOptions
        {
            WriteIndented = true,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            Converters = { new JsonStringEnumConverter() },
        });
    }

    /// <summary>Reads JSON documents that may contain comments and trailing commas.</summary>
    public static JsonDocumentOptions DocumentRead { get; } = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    /// <summary>
    /// Returns a read-only copy of <paramref name="preset"/> after applying <paramref name="configure"/>, for sites that
    /// need an extra converter or setting.
    /// </summary>
#if NET8_0_OR_GREATER
    [RequiresUnreferencedCode(ReflectionMessage)]
    [RequiresDynamicCode(ReflectionMessage)]
#endif
    public static JsonSerializerOptions Create(JsonSerializerOptions preset, Action<JsonSerializerOptions> configure)
    {
        if (preset is null)
            throw new ArgumentNullException(nameof(preset));
        if (configure is null)
            throw new ArgumentNullException(nameof(configure));

        var options = new JsonSerializerOptions(preset);
        configure(options);
        return Freeze(options);
    }

#if NET8_0_OR_GREATER
    [RequiresUnreferencedCode(ReflectionMessage)]
    [RequiresDynamicCode(ReflectionMessage)]
#endif
    private static JsonSerializerOptions Publish(ref JsonSerializerOptions? field, JsonSerializerOptions options)
        => Interlocked.CompareExchange(ref field, Freeze(options), null) ?? options;

#if NET8_0_OR_GREATER
    [RequiresUnreferencedCode(ReflectionMessage)]
    [RequiresDynamicCode(ReflectionMessage)]
#endif
    private static JsonSerializerOptions Freeze(JsonSerializerOptions options)
    {
        options.TypeInfoResolver ??= JsonSerializerOptions.Default.TypeInfoResolver;
        options.MakeReadOnly();
        return options;
    }
}
