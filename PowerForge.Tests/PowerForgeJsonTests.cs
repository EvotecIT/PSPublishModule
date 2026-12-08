using System.Text.Json;
using System.Text.Json.Serialization;

namespace PowerForge.Tests;

public sealed class PowerForgeJsonTests
{
    public enum SampleKind { First, SecondValue }

    public sealed class Sample
    {
        public string? Name { get; set; } = "Report <1> & 'quoted'";
        public string? Missing { get; set; }
        public SampleKind Kind { get; set; } = SampleKind.SecondValue;
        public int Count { get; set; } = 3;
        public string[] Tags { get; set; } = ["a", "b"];
    }

    public static TheoryData<string> PresetNames => new() { "Report", "ReportCamel", "WebApi", "WebApiIndented", "ConfigRead", "ConfigWrite" };

    [Theory]
    [MemberData(nameof(PresetNames))]
    public void Presets_WriteTheSameJsonAsTheHandBuiltOptionsTheyReplace(string presetName)
    {
        var (preset, handBuilt) = Resolve(presetName);

        Assert.Equal(JsonSerializer.Serialize(new Sample(), handBuilt), JsonSerializer.Serialize(new Sample(), preset));
    }

    [Theory]
    [MemberData(nameof(PresetNames))]
    public void Presets_CannotBeChangedByCallers(string presetName)
    {
        var (preset, _) = Resolve(presetName);

        Assert.True(preset.IsReadOnly);
        Assert.Throws<InvalidOperationException>(() => preset.WriteIndented = !preset.WriteIndented);
        Assert.Throws<InvalidOperationException>(() => preset.Converters.Add(new JsonStringEnumConverter()));
    }

    [Fact]
    public void ConfigRead_AcceptsCommentsTrailingCommasEnumNamesAndAnyNameCasing()
    {
        const string json = """
            {
              // comment
              "name": "x",
              "KIND": "SecondValue",
            }
            """;

        var sample = JsonSerializer.Deserialize<Sample>(json, PowerForgeJson.ConfigRead)!;

        Assert.Equal("x", sample.Name);
        Assert.Equal(SampleKind.SecondValue, sample.Kind);
    }

    [Fact]
    public void WebApi_ReadsNumbersFromStrings()
    {
        var sample = JsonSerializer.Deserialize<Sample>("""{"count":"7"}""", PowerForgeJson.WebApi)!;

        Assert.Equal(7, sample.Count);
    }

    [Fact]
    public void Create_ReturnsAReadOnlyCopyAndLeavesThePresetAlone()
    {
        var options = PowerForgeJson.Create(PowerForgeJson.Report, o => o.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull);

        Assert.True(options.IsReadOnly);
        Assert.DoesNotContain("Missing", JsonSerializer.Serialize(new Sample(), options));
        Assert.Contains("Missing", JsonSerializer.Serialize(new Sample(), PowerForgeJson.Report));
    }

    private static (JsonSerializerOptions Preset, JsonSerializerOptions HandBuilt) Resolve(string name) => name switch
    {
        "Report" => (PowerForgeJson.Report, new JsonSerializerOptions { WriteIndented = true }),
        "ReportCamel" => (PowerForgeJson.ReportCamel, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true }),
        "WebApi" => (PowerForgeJson.WebApi, new JsonSerializerOptions(JsonSerializerDefaults.Web)),
        "WebApiIndented" => (PowerForgeJson.WebApiIndented, new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true }),
        "ConfigRead" => (PowerForgeJson.ConfigRead, new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
            Converters = { new JsonStringEnumConverter() },
        }),
        "ConfigWrite" => (PowerForgeJson.ConfigWrite, new JsonSerializerOptions
        {
            WriteIndented = true,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            Converters = { new JsonStringEnumConverter() },
        }),
        _ => throw new ArgumentOutOfRangeException(nameof(name)),
    };
}
