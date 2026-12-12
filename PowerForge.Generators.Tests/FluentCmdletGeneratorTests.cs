using System.Collections.Immutable;
using System.Collections.ObjectModel;
using System.Management.Automation;
using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using PowerForge.Generators.Cmdlets;
using PowerForge.Generators.Fluent;
using PowerForge.Generators.Vocabulary;
using Xunit;

namespace PowerForge.Generators.Tests;

/// <summary>
/// Compiles a module with a [FluentCmdlet] cmdlet, imports it into a PowerShell runspace and calls it as a script would.
/// </summary>
public sealed class FluentCmdletGeneratorTests {
    private const string Module = """
        using System.Collections.Generic;
        using System.Management.Automation;
        using PowerForge.Fluent;

        namespace Sample {
            public sealed class Chart {
                /// <summary>The chart title.</summary>
                public string? Title { get; set; }
                public bool IsVisible { get; set; }
                public bool? IsPinned { get; set; }
                public int Width { get; set; }
                public Legend Legend { get; set; } = new();
                public List<string> Tags { get; } = new();
                public string Id { get; set; } = "";
                public Tone Tone { get; set; }
                public string? Secret { get; set; }
            }

            public sealed class Legend {
                public string? Position { get; set; }
                public Font? Font { get; set; }
            }

            public sealed class Font {
                public int Size { get; set; }
            }

            [FluentCmdlet(typeof(Chart), Exclude = new[] { "Secret" })]
            [Cmdlet(VerbsCommon.New, "SampleChart")]
            public sealed partial class NewSampleChartCommand : PSCmdlet {
                // Declared here, so the generated parameters step aside; ApplyParameters still copies them.
                [Parameter(Mandatory = true, Position = 0)]
                public string Id { get; set; } = "";

                [Parameter]
                [ValidateRange(1, 500)]
                public int Width { get; set; }

                protected override void ProcessRecord() {
                    Chart chart = new Chart { Id = Id };
                    ApplyParameters(chart);
                    WriteObject(chart);
                }
            }
        }
        """;

    [Fact]
    public void ScriptsSetSwitchesHashtablesAndArraysAndOnlyBoundParametersApply() {
        Assembly module = Compile(Module);
        using PowerShell powerShell = PowerShell.Create();
        powerShell.AddCommand("Import-Module").AddParameter("Assembly", module).Invoke();
        powerShell.Commands.Clear();
        powerShell.AddScript("New-SampleChart 'orders' -Title 'Orders' -Visible -IsPinned -Legend @{ Position = 'Bottom'; Font = @{ Size = '12' } } -Tags a, b -Tone Warning -Width 300");

        dynamic chart = powerShell.Invoke().Single().BaseObject;

        Assert.Empty(powerShell.Streams.Error);
        Assert.Equal("orders", (string)chart.Id);
        Assert.Equal("Orders", (string)chart.Title);
        Assert.True((bool)chart.IsVisible);
        // A bool? keeps its property name as the parameter name; only fluent methods drop the Is.
        Assert.True((bool?)chart.IsPinned);
        Assert.Equal(300, (int)chart.Width);
        Assert.Equal("Bottom", (string)chart.Legend.Position);
        Assert.Equal(12, (int)chart.Legend.Font.Size);
        Assert.Equal(new[] { "a", "b" }, ((IEnumerable<string>)chart.Tags).ToArray());
        Assert.Equal("warning", chart.Tone.ToString());
    }

    [Fact]
    public void DeclaredParametersKeepTheirValidationAndExcludedPropertiesAreNotParameters() {
        Assembly module = Compile(Module);
        using PowerShell powerShell = PowerShell.Create();
        powerShell.AddCommand("Import-Module").AddParameter("Assembly", module).Invoke();
        powerShell.Commands.Clear();
        powerShell.AddScript("(Get-Command New-SampleChart).Parameters.ContainsKey('Secret'); New-SampleChart 'orders' -Width 0");

        Collection<PSObject> output = powerShell.Invoke();

        Assert.False((bool)output[0].BaseObject);
        ErrorRecord error = Assert.Single(powerShell.Streams.Error);
        Assert.Equal("ParameterArgumentValidationError,Sample.NewSampleChartCommand", error.FullyQualifiedErrorId);
    }

    [Fact]
    public void UnknownHashtableKeysAreRejectedWithTheValidKeys() {
        Assembly module = Compile(Module);
        using PowerShell powerShell = PowerShell.Create();
        powerShell.AddCommand("Import-Module").AddParameter("Assembly", module).Invoke();
        powerShell.Commands.Clear();
        powerShell.AddScript("New-SampleChart 'orders' -Legend @{ Placement = 'Bottom' }");

        powerShell.Invoke();

        ErrorRecord error = Assert.Single(powerShell.Streams.Error);
        Assert.Contains("-Legend has no key 'Placement'. Valid keys: Position, Font.", error.Exception.Message);
    }

    [Fact]
    public void NonPartialCmdletsReservedNamesAndUnknownListedPropertiesAreBuildErrors() {
        const string module = """
            using System.Management.Automation;
            using PowerForge.Fluent;

            namespace Sample {
                public sealed class Settings {
                    public bool Verbose { get; set; }
                }

                [FluentCmdlet(typeof(Settings))]
                [Cmdlet(VerbsCommon.Get, "Whole")]
                public sealed class GetWholeCommand : PSCmdlet {
                }

                [FluentCmdlet(typeof(Settings), Include = new[] { "Verbose", "Missing" })]
                [Cmdlet(VerbsCommon.Get, "Settings")]
                public sealed partial class GetSettingsCommand : PSCmdlet {
                }
            }
            """;

        (_, ImmutableArray<Diagnostic> diagnostics) = Run(module);

        Assert.Equal(new[] { "PFF006", "PFF007", "PFF009" }, diagnostics.Select(d => d.Id).OrderBy(id => id, StringComparer.Ordinal));
    }

    [Fact]
    public void MembersThatShareAParameterOrKeyAreBuildErrors() {
        const string module = """
            using System.Management.Automation;
            using PowerForge.Fluent;

            namespace Sample {
                public sealed class Panel {
                    public bool IsOpen { get; set; }
                    public bool Open { get; set; }
                }

                public sealed class Dashboard {
                    public bool IsVisible { get; set; }
                    public bool Visible { get; set; }
                    public Panel Panel { get; set; } = new();
                }

                [FluentCmdlet(typeof(Dashboard))]
                [Cmdlet(VerbsCommon.New, "Dashboard")]
                public sealed partial class NewDashboardCommand : PSCmdlet {
                }
            }
            """;

        (_, ImmutableArray<Diagnostic> diagnostics) = Run(module);

        Assert.Equal(new[] { "PFF003", "PFF003" }, diagnostics.Select(d => d.Id));
    }

    [Fact]
    public void SettingsWithLookalikeNamesOrRequiredMembersCompile() {
        const string module = """
            using System.Management.Automation;
            using PowerForge.Fluent;

            namespace A.B { public sealed class C { public int Size { get; set; } } }
            namespace A { public sealed class BC { public int Size { get; set; } } }

            namespace Sample {
                public sealed class Border {
                    public required string Style { get; set; }
                }

                public sealed class Card {
                    public A.B.C First { get; set; } = new();
                    public A.BC Second { get; set; } = new();
                    public Border Border { get; set; } = new() { Style = "solid" };
                }

                [FluentCmdlet(typeof(Card))]
                [Cmdlet(VerbsCommon.New, "Card")]
                public sealed partial class NewCardCommand : PSCmdlet {
                }
            }
            """;

        Compile(module);
    }

    private const string Planner = """
        using System.Collections.Generic;
        using System.Management.Automation;
        using PowerForge.Fluent;

        namespace Sample {
            public sealed class Grid {
                public Calendar? Calendar { get; set; }
            }

            public sealed class Calendar {
                public Calendar(string start) { Start = start; }
                public Calendar(string id, IReadOnlyList<string> events, int days = 7) { Start = id + ":" + string.Join("+", events) + ":" + days; }

                public string Start { get; }
                public string? End { get; set; }
                public Span? Span { get; set; }
                public List<Lane> Lanes { get; } = new();
                public Lane[]? Columns { get; set; }
                public IReadOnlyList<Lane>? Rows { get; set; }
                public Legend? Legend { get; set; }
                public Footer? Footer { get; set; }
                public Key? Key { get; set; }
            }

            public sealed class Legend {
                public Legend(List<Lane> entries) { Entries = entries; }
                public List<Lane> Entries { get; }
            }

            public sealed class Key {
                public Key(HashSet<Lane> entries) { Entries = entries; }
                public HashSet<Lane> Entries { get; }
            }

            public sealed class Footer {
                public Footer(string title, Lane[]? entries = null) { Entries = entries; }
                public Lane[]? Entries { get; }
            }

            // Nothing to set after construction.
            public sealed class Span {
                public Span(int count, Unit unit) { Count = count; Unit = unit; }
                public int Count { get; }
                public Unit Unit { get; }
            }

            public enum Unit { Day, Week }

            public sealed class Lane {
                public Lane(string label) { Label = label; }
                public string Label { get; }
                public int Limit { get; set; }
                public List<Lane> Parts { get; } = new List<Lane>();
                public static object Set() => new HashSet<Lane> { new Lane("A") };
                public static object List() => new List<Lane> { new Lane("A") };
                public static object Array() => new[] { new Lane("A") };
            }

            [FluentCmdlet(typeof(Grid))]
            [Cmdlet(VerbsCommon.New, "Grid")]
            public sealed partial class NewGridCommand : PSCmdlet {
                protected override void ProcessRecord() {
                    Grid grid = new Grid();
                    ApplyParameters(grid);
                    WriteObject(grid);
                }
            }
        }
        """;

    [Fact]
    public void HashtablesCreateSettingsWhoseConstructorsTakeArguments() {
        using PowerShell powerShell = Script(Planner, """
            New-Grid -Calendar @{ start = 'Starts'; End = 'Ends'; Span = @{ Count = '9'; Unit = 'week' }; Lanes = @{ Label = 'To do' }, @{ Label = 'Doing'; Limit = 3; Parts = @{ Label = 'Review' } } }
            New-Grid -Calendar @{ Id = 'team'; Events = 'a', 'b' }
            """);

        Collection<PSObject> grids = powerShell.Invoke();

        Assert.Empty(powerShell.Streams.Error);
        dynamic calendar = ((dynamic)grids[0].BaseObject).Calendar;
        Assert.Equal("Starts", (string)calendar.Start);
        Assert.Equal("Ends", (string)calendar.End);
        Assert.Equal(9, (int)calendar.Span.Count);
        Assert.Equal("Week", calendar.Span.Unit.ToString());
        Assert.Equal("To do:0,Doing:3", string.Join(",", ((IEnumerable<object>)calendar.Lanes).Select(lane => ((dynamic)lane).Label + ":" + ((dynamic)lane).Limit)));
        Assert.Equal("Review", (string)calendar.Lanes[1].Parts[0].Label);
        Assert.Equal("team:a+b:7", (string)((dynamic)grids[1].BaseObject).Calendar.Start);
    }

    [Theory]
    [InlineData("Columns = @{ Label = 'A' }, $b", "A,B")]
    [InlineData("Columns = @()", "")]
    [InlineData("Columns = $null", null)]
    [InlineData("Rows = @{ Label = 'A' }, @{ Label = 'B' }", "A,B")]
    [InlineData("Legend = @{ Entries = @{ Label = 'A' }, $b }", "A,B")]
    [InlineData("Legend = @{ Entries = @() }", "")]
    [InlineData("Footer = @{ Title = 'T'; Entries = @{ Label = 'A' }, $b }", "A,B")]
    [InlineData("Footer = @{ Title = 'T'; Entries = @() }", "")]
    [InlineData("Footer = @{ Title = 'T'; Entries = $null }", null)]
    public void HashtablesCreateTheItemsOfEveryKindOfCollection(string setting, string? labels) {
        using PowerShell powerShell = Script(Planner, "$b = (New-Grid -Calendar @{ Start = 'Starts'; Lanes = @{ Label = 'B' } }).Calendar.Lanes[0]; New-Grid -Calendar @{ Start = 'Starts'; " + setting + " }");

        Collection<PSObject> grids = powerShell.Invoke();

        Assert.Empty(powerShell.Streams.Error);
        dynamic calendar = ((dynamic)Assert.Single(grids).BaseObject).Calendar;
        IEnumerable<object>? lanes = (IEnumerable<object>?)calendar.Columns ?? (IEnumerable<object>?)calendar.Rows ?? (IEnumerable<object>?)calendar.Legend?.Entries ?? (IEnumerable<object>?)calendar.Footer?.Entries;
        Assert.Equal(labels, lanes == null ? null : string.Join(",", lanes.Select(lane => (string)((dynamic)lane).Label)));
    }

    [Theory]
    [InlineData("Key.Entries", "Set")]
    [InlineData("Columns", "Array")]
    [InlineData("Rows", "List")]
    [InlineData("Legend.Entries", "List")]
    public void ACollectionThatAlreadyHasTheTypeIsKept(string key, string collection) {
        string setting = key.Contains('.') ? key.Replace(".", " = @{ ") + " = $items }" : key + " = $items";
        using PowerShell powerShell = Script(Planner, "$lane = (New-Grid -Calendar @{ Start = 'S'; Lanes = @{ Label = 'B' } }).Calendar.Lanes[0].GetType(); $items = $lane::" + collection + "()\n"
            + "$grid = New-Grid -Calendar @{ Start = 'S'; " + setting + " }; [object]::ReferenceEquals($items, $grid.Calendar." + key + ")");

        Collection<PSObject> kept = powerShell.Invoke();

        Assert.Empty(powerShell.Streams.Error);
        Assert.True((bool)Assert.Single(kept).BaseObject);
    }

    [Theory]
    [InlineData("@{ End = 'Ends' }", "-Calendar needs Start, or Id and Events.")]
    [InlineData("@{ Start = 'Starts'; Lanes = @{ Label = 'To do' }, @{ Limit = 3 } }", "-Calendar.Lanes[1] needs Label.")]
    [InlineData("@{ Start = 'Starts'; Finish = 'Ends' }", "-Calendar has no key 'Finish'. Valid keys: End, Span, Lanes, Columns, Rows, Legend, Footer, Key.")]
    public void HashtablesThatCannotCreateSettingsNameTheKey(string calendar, string message) {
        using PowerShell powerShell = Script(Planner, "New-Grid -Calendar " + calendar);

        powerShell.Invoke();

        Assert.Equal(message, Assert.Single(powerShell.Streams.Error).Exception.Message);
    }

    [Theory]
    [InlineData("@{ Start = 'S'; End = 'E' }", "S-E")]
    [InlineData("@{ End = 'E' }", "Now-E")]
    public void HashtablesCreateSettingsWhoseConstructorArgumentsAreAllOptional(string calendar, string expected) {
        string module = Planner.Replace("public Calendar(string start) { Start = start; }", "public Calendar(string start = \"Now\") { Start = start; }", StringComparison.Ordinal);
        using PowerShell powerShell = Script(module, "$calendar = (New-Grid -Calendar " + calendar + ").Calendar; $calendar.Start + '-' + $calendar.End");

        Collection<PSObject> result = powerShell.Invoke();

        Assert.Empty(powerShell.Streams.Error);
        Assert.Equal(expected, Assert.Single(result).BaseObject);
    }

    [Fact]
    public void GeneratedMethodsAvoidTheNamesOfCmdletMembersAndParameters() {
        string module = Planner.Replace("public Calendar? Calendar { get; set; }", "public Calendar? Calendar { get; set; }\n            public string? SettingsValue2 { get; set; }", StringComparison.Ordinal)
            .Replace("public sealed partial class NewGridCommand : PSCmdlet {", "public sealed partial class NewGridCommand : PSCmdlet {\n            [Parameter] public string? SettingsValue { get; set; }\n            public string? CreateSampleCalendar { get; set; }", StringComparison.Ordinal);

        Compile(module);
    }

    [Fact]
    public void CmdletsAndParametersMayBeNamedLikeGeneratedCode() {
        string module = Planner.Replace("public sealed partial class NewGridCommand : PSCmdlet {",
            "public sealed partial class CreateSampleCalendar : PSCmdlet {\n            [Parameter, Alias(\"Calendar\")] public System.Collections.Hashtable? current { get; set; }", StringComparison.Ordinal);
        Assert.Contains("class CreateSampleCalendar", module, StringComparison.Ordinal);

        Compile(module);
    }

    private static PowerShell Script(string module, string script) {
        PowerShell powerShell = PowerShell.Create();
        powerShell.AddCommand("Import-Module").AddParameter("Assembly", Compile(module)).Invoke();
        powerShell.Commands.Clear();
        return powerShell.AddScript(script);
    }

    private static Assembly Compile(string source) {
        (Compilation compilation, ImmutableArray<Diagnostic> diagnostics) = Run(source);
        Assert.Empty(diagnostics);
        return TestCompiler.Load(compilation);
    }

    private static (Compilation Compilation, ImmutableArray<Diagnostic> Diagnostics) Run(string source) =>
        TestCompiler.Run(source, LanguageVersion.Latest, new Dictionary<string, string> { ["PowerForgeVocabulary"] = "Tone", ["PowerForgeVocabularyNamespace"] = "Sample" },
            new FluentGenerator(), new FluentCmdletGenerator(), new VocabularyGenerator());
}
