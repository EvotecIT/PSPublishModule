using System.Collections.Immutable;
using System.Management.Automation;
using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using PowerForge.Generators.Cmdlets;
using PowerForge.Generators.Fluent;
using Xunit;

namespace PowerForge.Generators.Tests;

/// <summary>
/// Cmdlets whose parameters come from a constructor or a static factory method, settings passed as objects, and models
/// from a referenced assembly.
/// </summary>
public sealed class FluentCmdletFactoryTests {
    private const string Module = """
        using System.Collections.Generic;
        using System.Management.Automation;
        using PowerForge.Fluent;

        namespace Sample {
            public sealed class Card {
                /// <summary>Creates a card.</summary>
                /// <param name="title">The card title.</param>
                /// <param name="width">Columns the card spans.</param>
                /// <param name="tags">Labels shown under the title.</param>
                public Card(string title, int width = 3, IEnumerable<string>? tags = null) {
                    Title = title;
                    Width = width;
                    Tags = new List<string>(tags ?? new string[0]);
                }

                public Card() : this("Untitled") { }

                public string Title { get; set; }
                public int Width { get; set; }
                public List<string> Tags { get; }
                public string? Note { get; set; }
                public Border Border { get; set; } = new();
            }

            public sealed class Border {
                public string? Style { get; set; }
            }

            public sealed class Banner {
                public Banner() { }

                /// <summary>Creates a banner.</summary>
                /// <param name="title">The banner title.</param>
                /// <param name="level">The heading level.</param>
                public Banner(string title, int level) {
                    Title = "[" + title + "]";
                    Level = level;
                }

                public string? Title { get; set; }
                public int Level { get; set; } = 1;
                public bool Wide { get; set; }
            }

            public static class Payloads {
                /// <summary>A Wi-Fi joining payload.</summary>
                /// <param name="ssid">The network name.</param>
                /// <param name="password">The network password.</param>
                /// <param name="hidden">Whether the network is hidden.</param>
                public static string Wifi(string ssid, string password = "", bool hidden = false) => "WIFI:" + ssid + ":" + password + ":" + hidden;

                public static string Wifi(string ssid) => Wifi(ssid, "", false);
            }

            public abstract class ModelCommand<T> : PSCmdlet {
                protected abstract T NewModel();

                protected override void EndProcessing() => WriteObject(NewModel());
            }

            [FluentCmdlet(typeof(Card), Constructor = true)]
            [Cmdlet(VerbsCommon.New, "Card")]
            public sealed partial class NewCardCommand : ModelCommand<Card> {
            }

            [FluentCmdlet(typeof(Banner), Constructor = true)]
            [Cmdlet(VerbsCommon.New, "Banner")]
            public sealed partial class NewBannerCommand : ModelCommand<Banner> {
            }

            [FluentCmdlet(typeof(Payloads), Method = nameof(Payloads.Wifi))]
            [Cmdlet(VerbsCommon.New, "Wifi")]
            public sealed partial class NewWifiCommand : ModelCommand<object> {
            }

            [FluentCmdlet(typeof(Card), Constructor = true)]
            [Cmdlet(VerbsCommon.Get, "Card")]
            public sealed partial class GetCardCommand : PSCmdlet {
                protected override void EndProcessing() => WriteObject(NewModel());
            }
        }
        """;

    [Fact]
    public void ConstructorParametersArePositionalAndOptionalOnesKeepTheirDefaults() {
        using PowerShell powerShell = Import(Compile(Module));
        powerShell.AddScript("New-Card 'Orders' -Note 'Monthly' -Border @{ Style = 'dashed' }; New-Card 'Stock' 6 -Tags a, b; Get-Card 'Plain'");

        PSObject[] cards = powerShell.Invoke().ToArray();

        Assert.Empty(powerShell.Streams.Error);
        dynamic orders = cards[0].BaseObject;
        Assert.Equal("Orders", (string)orders.Title);
        Assert.Equal(3, (int)orders.Width);
        Assert.Equal("Monthly", (string)orders.Note);
        Assert.Equal("dashed", (string)orders.Border.Style);
        dynamic stock = cards[1].BaseObject;
        Assert.Equal(6, (int)stock.Width);
        Assert.Equal(new[] { "a", "b" }, ((IEnumerable<string>)stock.Tags).ToArray());
        Assert.Equal("Plain", (string)((dynamic)cards[2].BaseObject).Title);
    }

    [Fact]
    public void RequiredConstructorParametersAreMandatoryAndCarryTheirDocumentation() {
        (Compilation compilation, ImmutableArray<Diagnostic> diagnostics) = Run(Module);
        Assert.Empty(diagnostics);
        string generated = string.Concat(compilation.SyntaxTrees.Where(tree => tree.FilePath.Contains("NewCardCommand")).Select(tree => tree.ToString()));
        using PowerShell powerShell = Import(TestCompiler.Load(compilation));
        powerShell.AddScript("""
            $parameters = (Get-Command New-Card).Parameters
            foreach ($name in 'Title', 'Width', 'Tags') {
                $attribute = $parameters[$name].Attributes | Where-Object { $_ -is [System.Management.Automation.ParameterAttribute] }
                '{0}:{1}:{2}' -f $name, $attribute.Position, $attribute.Mandatory
            }
            """);

        string[] shape = powerShell.Invoke().Select(item => item.ToString()).ToArray();

        Assert.Equal(new[] { "Title:0:True", "Width:1:False", "Tags:2:False" }, shape);
        Assert.Contains("/// <summary>The card title.</summary>", generated);
        Assert.Contains("/// <summary>Columns the card spans.</summary>", generated);
    }

    [Fact]
    public void ConstructorArgumentsAreOptionalWhenAParameterlessConstructorAndTheirPropertiesCanStandIn() {
        using PowerShell powerShell = Import(Compile(Module));
        powerShell.AddScript("""
            New-Banner 'Outage' 2
            New-Banner -Level 3 -Wide
            New-Banner -Title 'Notice'
            ((Get-Command New-Banner).Parameters['Title'].Attributes | Where-Object { $_ -is [System.Management.Automation.ParameterAttribute] }).Mandatory
            """);

        PSObject[] output = powerShell.Invoke().ToArray();

        Assert.Empty(powerShell.Streams.Error);
        dynamic both = output[0].BaseObject, level = output[1].BaseObject, title = output[2].BaseObject;
        Assert.Equal("[Outage]", (string)both.Title);
        Assert.Equal(2, (int)both.Level);
        Assert.Null((string?)level.Title);
        Assert.Equal(3, (int)level.Level);
        Assert.True((bool)level.Wide);
        Assert.Equal("Notice", (string)title.Title);
        Assert.Equal(1, (int)title.Level);
        Assert.False((bool)output[3].BaseObject);
    }

    [Fact]
    public void StaticMethodParametersBecomeTheCmdletAndItReturnsTheResult() {
        using PowerShell powerShell = Import(Compile(Module));
        powerShell.AddScript("New-Wifi Guests -Password secret -Hidden; New-Wifi Office; (Get-Command New-Wifi).Parameters.ContainsKey('Title')");

        PSObject[] output = powerShell.Invoke().ToArray();

        Assert.Empty(powerShell.Streams.Error);
        Assert.Equal("WIFI:Guests:secret:True", output[0].ToString());
        Assert.Equal("WIFI:Office::False", output[1].ToString());
        Assert.False((bool)output[2].BaseObject);
    }

    [Fact]
    public void SettingsParametersTakeTheObjectOrAHashtable() {
        using PowerShell powerShell = Import(Compile(Module));
        powerShell.AddScript("$border = [Sample.Border]::new(); $border.Style = 'dotted'; (New-Card 'A' -Border $border).Border; New-Card 'B' -Border 'thin'");

        PSObject[] output = powerShell.Invoke().ToArray();

        Assert.Equal("dotted", (string)((dynamic)output[0].BaseObject).Style);
        ErrorRecord error = Assert.Single(powerShell.Streams.Error);
        Assert.Contains("-Border takes a Border or a hashtable of its properties.", error.Exception.Message);
    }

    [Fact]
    public void AReservedNameIsTakenByTheDeclaredParameterWithThatAlias() {
        const string module = """
            using System.Collections.Generic;
            using System.Management.Automation;
            using PowerForge.Fluent;

            namespace Sample {
                public sealed class Calendar {
                    public Calendar(string id, IEnumerable<string> events) { Id = id; Items = new List<string>(events); }
                    public string Id { get; }
                    public List<string> Items { get; }
                }

                public abstract class ModelCommand<T> : PSCmdlet {
                    protected abstract T NewModel();
                    protected override void EndProcessing() => WriteObject(NewModel());
                }

                [FluentCmdlet(typeof(Calendar), Constructor = true)]
                [Cmdlet(VerbsCommon.New, "Calendar")]
                public sealed partial class NewCalendarCommand : ModelCommand<Calendar> {
                    [Parameter(Position = 1)]
                    [Alias("Events")]
                    public string[] Event { get; set; } = new string[0];
                }
            }
            """;
        using PowerShell powerShell = Import(Compile(module));
        powerShell.AddScript("New-Calendar team -Events standup, review");

        dynamic calendar = powerShell.Invoke().Single().BaseObject;

        Assert.Empty(powerShell.Streams.Error);
        Assert.Equal(new[] { "standup", "review" }, ((IEnumerable<string>)calendar.Items).ToArray());
    }

    [Fact]
    public void FactoriesThatCannotBeUsedAreBuildErrors() {
        const string module = """
            using System.Management.Automation;
            using PowerForge.Fluent;

            namespace Sample {
                public static class Payloads {
                    public static void Reset() { }
                }

                public sealed class Card {
                    public Card(string debug) { }
                }

                [FluentCmdlet(typeof(Payloads), Method = "Reset")]
                [Cmdlet(VerbsCommon.New, "Reset")]
                public sealed partial class NewResetCommand : PSCmdlet {
                }

                [FluentCmdlet(typeof(Payloads), Method = "Missing", Constructor = true)]
                [Cmdlet(VerbsCommon.New, "Both")]
                public sealed partial class NewBothCommand : PSCmdlet {
                }

                [FluentCmdlet(typeof(Card), Constructor = true)]
                [Cmdlet(VerbsCommon.New, "Card")]
                public sealed partial class NewCardCommand : PSCmdlet {
                }
            }
            """;

        (_, ImmutableArray<Diagnostic> diagnostics) = Run(module);

        Assert.Equal(new[] { "PFF006", "PFF028", "PFF028" }, diagnostics.Select(d => d.Id).OrderBy(id => id, StringComparer.Ordinal));
    }

    [Fact]
    public void ModelsFromAReferencedAssemblyGetDocumentedParametersAndSettings() {
        Assembly library = Library(withDocumentation: true, out MetadataReference reference);
        (Compilation compilation, ImmutableArray<Diagnostic> diagnostics) = Run(ReferencingModule, reference);
        Assert.Empty(diagnostics);
        string generated = string.Concat(compilation.SyntaxTrees.Select(tree => tree.ToString()));
        Assert.Contains("/// <summary>The grid's caption.</summary>", generated);
        Assert.Contains("/// <summary>Rows per page. Takes a Pager or a hashtable of its properties.</summary>", generated);

        ResolveEventHandler resolve = (_, args) => new AssemblyName(args.Name).Name == library.GetName().Name ? library : null;
        AppDomain.CurrentDomain.AssemblyResolve += resolve;
        try {
            using PowerShell powerShell = Import(TestCompiler.Load(compilation));
            powerShell.AddScript("New-Grid 'Users' -Pager @{ Size = 50 } -Columns Name, Mail");
            dynamic grid = powerShell.Invoke().Single().BaseObject;
            Assert.Empty(powerShell.Streams.Error);
            Assert.Equal("Users", (string)grid.Caption);
            Assert.Equal(50, (int)grid.Pager.Size);
            Assert.Equal(new[] { "Name", "Mail" }, ((IEnumerable<string>)grid.Columns).ToArray());
        } finally {
            AppDomain.CurrentDomain.AssemblyResolve -= resolve;
        }
    }

    [Fact]
    public void ReferencedDocumentationComesFromTheXmlFileTheBuildPasses() {
        Library(withDocumentation: false, out MetadataReference reference, out string assembly, out byte[] xml);

        (Compilation compilation, ImmutableArray<Diagnostic> diagnostics) = TestCompiler.Run(ReferencingModule, LanguageVersion.Latest, null, new[] { reference },
            new[] { new XmlFile("/packages/engine/lib/" + assembly + ".xml", System.Text.Encoding.UTF8.GetString(xml)) }, new FluentGenerator(), new FluentCmdletGenerator());

        Assert.Empty(diagnostics);
        string generated = string.Concat(compilation.SyntaxTrees.Select(tree => tree.ToString()));
        Assert.Contains("/// <summary>The grid's caption.</summary>", generated);
        Assert.Contains("/// <summary>The columns, by field name.</summary>", generated);
    }

    [Fact]
    public void AReferencedModelWithoutItsDocumentationFileIsABuildError() {
        Library(withDocumentation: false, out MetadataReference reference);

        (_, ImmutableArray<Diagnostic> diagnostics) = Run(ReferencingModule, reference);

        Diagnostic missing = Assert.Single(diagnostics);
        Assert.Equal("PFF027", missing.Id);
        Assert.Contains("Engine.Grid", missing.GetMessage(System.Globalization.CultureInfo.InvariantCulture));
    }

    private const string ReferencingModule = """
        using System.Management.Automation;
        using PowerForge.Fluent;

        namespace Sample {
            [FluentCmdlet(typeof(Engine.Grid), Constructor = true)]
            [Cmdlet(VerbsCommon.New, "Grid")]
            public sealed partial class NewGridCommand : PSCmdlet {
                protected override void EndProcessing() => WriteObject(NewModel());
            }
        }
        """;

    // An engine library built on its own, as a package reference is: its models are metadata, its help an XML file.
    private static Assembly Library(bool withDocumentation, out MetadataReference reference) => Library(withDocumentation, out reference, out _, out _);

    private static Assembly Library(bool withDocumentation, out MetadataReference reference, out string assembly, out byte[] xml) {
        const string source = """
            using System.Collections.Generic;

            namespace Engine {
                /// <summary>A data grid.</summary>
                public sealed class Grid {
                    /// <summary>Creates a grid.</summary>
                    /// <param name="caption">The grid's caption.</param>
                    public Grid(string caption) { Caption = caption; }

                    /// <summary>The caption above the grid.</summary>
                    public string Caption { get; set; }

                    /// <summary>Rows per page.</summary>
                    public Pager Pager { get; set; } = new Pager();

                    /// <summary>The columns, by field name.</summary>
                    public IList<string> Columns { get; } = new List<string>();
                }

                /// <summary>Paging settings.</summary>
                public sealed class Pager {
                    /// <summary>Rows on one page.</summary>
                    public int Size { get; set; } = 25;
                }
            }
            """;
        CSharpCompilation compilation = CSharpCompilation.Create("Engine" + Guid.NewGuid().ToString("N"),
            new[] { CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(LanguageVersion.Latest, DocumentationMode.Diagnose)) },
            ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator).Select(path => MetadataReference.CreateFromFile(path)),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using MemoryStream image = new MemoryStream();
        using MemoryStream documentation = new MemoryStream();
        Assert.True(compilation.Emit(image, xmlDocumentationStream: documentation).Success);
        assembly = compilation.AssemblyName!;
        xml = documentation.ToArray();
        reference = MetadataReference.CreateFromImage(image.ToArray(),
            documentation: withDocumentation ? new XmlDocumentation(documentation.ToArray()) : null);
        return Assembly.Load(image.ToArray());
    }

    private sealed class XmlFile : AdditionalText {
        private readonly string _text;

        internal XmlFile(string path, string text) {
            Path = path;
            _text = text;
        }

        public override string Path { get; }

        public override Microsoft.CodeAnalysis.Text.SourceText GetText(CancellationToken cancellationToken = default) =>
            Microsoft.CodeAnalysis.Text.SourceText.From(_text);
    }

    // Reads member documentation from a compiler-written XML file, as the compiler does for a reference with one beside it.
    private sealed class XmlDocumentation : DocumentationProvider {
        private readonly Dictionary<string, string> _members;

        internal XmlDocumentation(byte[] xml) {
            using MemoryStream stream = new MemoryStream(xml);
            _members = System.Xml.Linq.XDocument.Load(stream).Descendants("member")
                .ToDictionary(member => (string)member.Attribute("name")!, member => member.ToString());
        }

        protected override string? GetDocumentationForSymbol(string documentationMemberID, System.Globalization.CultureInfo preferredCulture, CancellationToken cancellationToken = default) =>
            _members.TryGetValue(documentationMemberID, out string? xml) ? xml : null;

        public override bool Equals(object? obj) => ReferenceEquals(this, obj);

        public override int GetHashCode() => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(this);
    }

    private static PowerShell Import(Assembly module) {
        PowerShell powerShell = PowerShell.Create();
        powerShell.AddCommand("Import-Module").AddParameter("Assembly", module).Invoke();
        powerShell.Commands.Clear();
        return powerShell;
    }

    private static Assembly Compile(string source) {
        (Compilation compilation, ImmutableArray<Diagnostic> diagnostics) = Run(source);
        Assert.Empty(diagnostics);
        return TestCompiler.Load(compilation);
    }

    private static (Compilation Compilation, ImmutableArray<Diagnostic> Diagnostics) Run(string source, params MetadataReference[] references) =>
        TestCompiler.Run(source, LanguageVersion.Latest, null, references, new FluentGenerator(), new FluentCmdletGenerator());
}
