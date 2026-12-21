using System.Collections.Immutable;
using System.Reflection;
using System.Runtime.InteropServices;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using PowerForge.Generators.Fluent;
using Xunit;

namespace PowerForge.Generators.Tests;

/// <summary>
/// [FluentScope] types: scopes forward the generated fluent methods of their model and carry keywords that add and
/// configure children through the children's scopes.
/// </summary>
public sealed class FluentScopeGeneratorTests {
    // Written for C# 7.3 too, so the same library checks the netstandard2.0 and C# 7.3 output.
    private const string Library = """
        using System;
        using System.Collections.Generic;
        using System.Runtime.InteropServices;
        using PowerForge.Fluent;

        namespace Sample {
            /// <summary>A document.</summary>
            [Fluent, FluentScope]
            public sealed class Document {
                private readonly List<Section> _sections = new List<Section>();

                /// <summary>The title.</summary>
                public string Title { get; set; } = "";

                /// <summary>Page settings.</summary>
                public Settings Settings { get; } = new Settings();

                /// <summary>The page header.</summary>
                [FluentScope("Head")]
                public Header Header { get; } = new Header();

                /// <summary>The sections, in order.</summary>
                public IReadOnlyList<Section> Sections => _sections;

                /// <summary>Adds a section.</summary>
                /// <param name="name">The section name.</param>
                [FluentScope]
                public Section AddSection(string name = "main") {
                    Section section = new Section { Name = name };
                    _sections.Add(section);
                    return section;
                }

                /// <summary>The footer, created on first use.</summary>
                [FluentScope("Footer")]
                public Header GetFooter() => _footer ?? (_footer = new Header());

                private Header _footer;
            }

            /// <summary>Page settings.</summary>
            public sealed class Settings {
                /// <summary>The margin.</summary>
                public int Margin { get; set; }
            }

            /// <summary>A header.</summary>
            [Fluent, FluentScope]
            public sealed class Header {
                /// <summary>The header text.</summary>
                public string Text { get; set; } = "";
            }

            /// <summary>Any block.</summary>
            [Fluent, FluentScope]
            public class Block {
                /// <summary>The block name.</summary>
                public string Name { get; set; } = "";
                internal int Top { get; private set; }
                internal int Bottom { get; private set; }
                internal string Tagged { get; private set; } = "";
                internal object Payload { get; private set; }
                internal bool LegacyMissing { get; private set; }

                /// <summary>Sets the margins.</summary>
                /// <param name="top">The top margin.</param>
                /// <param name="bottom">The bottom margin.</param>
                [FluentMutator]
                internal void SetMargin(int top, int bottom = 7) { Top = top; Bottom = bottom; }

                [FluentMutator]
                internal void SetTags(params string[] tags) { Tagged = string.Join(",", tags); }

                [FluentMutator]
                internal void SetData<T>(T value) where T : class { Payload = value; }

                [FluentMutator]
                internal void SetLegacy([Optional] object missing) { LegacyMissing = missing == Type.Missing; }
            }

            /// <summary>A section.</summary>
            [FluentScope]
            public class Section : Block {
                internal readonly List<object> Children = new List<object>();

                /// <summary>Adds a paragraph.</summary>
                /// <param name="text">The text.</param>
                [FluentScope]
                public Paragraph AddParagraph(string text = "") {
                    Paragraph paragraph = new Paragraph { Text = text };
                    Children.Add(paragraph);
                    return paragraph;
                }

                /// <summary>Adds the same paragraph several times.</summary>
                [FluentScope]
                public Paragraph AddParagraph(int count, string text) {
                    Paragraph last = null;
                    for (int index = 0; index < count; index++) { last = AddParagraph(text); }
                    return last;
                }

                [FluentScope]
                public Row AddRow(params string[] cells) {
                    Row row = new Row();
                    row.Cells.AddRange(cells);
                    Children.Add(row);
                    return row;
                }

                [FluentScope]
                public Chart AddChart(string title, Action<Chart> configure) {
                    Chart chart = new Chart { Name = title };
                    configure(chart);
                    Children.Add(chart);
                    return chart;
                }

                /// <summary>Adds one paragraph per item.</summary>
                /// <param name="items">The items.</param>
                /// <typeparam name="T">The item type.</typeparam>
                [FluentScope("Lines")]
                public Paragraph AddLines<T>(IEnumerable<T> items) where T : class {
                    return AddParagraph(string.Join("|", items));
                }

                [FluentScope(Builder = typeof(TableBuilder))]
                public Table AddTable(int columns) {
                    Table table = new Table(columns);
                    Children.Add(table);
                    return table;
                }
            }

            /// <summary>A paragraph.</summary>
            [FluentScope]
            public sealed class Paragraph : Block {
                internal readonly List<string> Log = new List<string>();

                /// <summary>The text.</summary>
                public string Text { get; set; } = "";

                /// <summary>Whether the text is bold.</summary>
                public bool IsBold { get; set; }

                /// <summary>Appends text.</summary>
                /// <param name="text">The text.</param>
                [FluentScope]
                public TextRun AddText(string text) {
                    Text += text;
                    return new TextRun(Log);
                }
            }

            /// <summary>A run of text, written through to its paragraph.</summary>
            [Fluent, FluentScope]
            public readonly struct TextRun {
                private readonly List<string> _log;
                internal TextRun(List<string> log) { _log = log; }

                /// <summary>Makes the run bold.</summary>
                /// <param name="bold">Whether it is bold.</param>
                [FluentMutator]
                public void SetBold(bool bold = true) { _log.Add("bold:" + bold); }
            }

            /// <summary>A row.</summary>
            public sealed class Row : Block {
                internal readonly List<string> Cells = new List<string>();
            }

            /// <summary>A chart.</summary>
            public sealed class Chart : Block {
                /// <summary>The chart kind.</summary>
                public string Kind { get; set; } = "";
            }

            /// <summary>A table.</summary>
            public sealed class Table {
                internal Table(int columns) { Columns = columns; }
                internal int Columns { get; }
                internal readonly List<string> Cells = new List<string>();
            }

            /// <summary>Collects table cells before the table exists.</summary>
            public sealed class TableBuilder {
                private readonly List<string> _cells = new List<string>();
                internal TableBuilder() { }

                /// <summary>Adds a cell.</summary>
                /// <param name="text">The cell text.</param>
                /// <returns>The same builder.</returns>
                public TableBuilder Cell(string text) { _cells.Add(text); return this; }

                internal Table Build(Section parent) {
                    Table table = parent.AddTable(_cells.Count);
                    table.Cells.AddRange(_cells);
                    return table;
                }
            }

            public static class Usage {
                public static object[] Run() {
                    Document document = new Document();
                    new DocumentScope(document)
                        .Title("Report")
                        .Settings(settings => settings.Margin = 4)
                        .Head(header => header.Text("Top"))
                        .Footer(footer => footer.Text("Bottom"))
                        .Section("intro", section => section
                            .Name("Intro")
                            .Margin(2)
                            .Tags("a", "b")
                            .Data("payload")
                            .Legacy()
                            .Paragraph("Hello", paragraph => paragraph.Bold().Text(" world", run => run.Bold().Bold(false)))
                            .Paragraph(2, "twice")
                            .Row("c1", "c2")
                            .Row(new[] { "c3" }, row => row.Name("row"))
                            .Chart("Sales", chart => chart.Kind = "bar")
                            .Table(table => table.Cell("A").Cell("B"))
                            .Lines(new[] { "x", "y" }, lines => lines.Bold()))
                        .Section();
                    Section intro = document.Sections[0];
                    Paragraph first = (Paragraph)intro.Children[0];
                    Row second = (Row)intro.Children[4];
                    Chart charted = (Chart)intro.Children[5];
                    Table built = (Table)intro.Children[6];
                    return new object[] {
                        document.Title, document.Settings.Margin, document.Header.Text, document.GetFooter().Text, document.Sections.Count,
                        document.Sections[1].Name, intro.Name, intro.Top, intro.Bottom, intro.Tagged, intro.Payload, intro.LegacyMissing,
                        intro.Children.Count, first.Text, first.IsBold, string.Join(";", first.Log), ((Paragraph)intro.Children[2]).Text,
                        string.Join(",", ((Row)intro.Children[3]).Cells), second.Name, string.Join(",", second.Cells), charted.Name, charted.Kind,
                        built.Columns, string.Join(",", built.Cells), ((Paragraph)intro.Children[7]).Text, ((Paragraph)intro.Children[7]).IsBold
                    };
                }
            }
        }
        """;

    [Fact]
    public void ScopesForwardVerbsAndKeywordsAddAndConfigureChildren() {
        (Compilation compilation, ImmutableArray<Diagnostic> diagnostics) = TestCompiler.Run(Library, LanguageVersion.Latest, null, new FluentGenerator());

        // AddText's keyword takes Text(string) from the forwarded Paragraph.Text verb.
        Diagnostic replaced = Assert.Single(diagnostics);
        Assert.Equal("PFF023", replaced.Id);
        Assert.Equal(DiagnosticSeverity.Info, replaced.Severity);
        AssertCompilesCleanly(compilation);

        object[] result = (object[])TestCompiler.Load(compilation).GetType("Sample.Usage")!.GetMethod("Run")!.Invoke(null, null)!;
        Assert.Equal(new object[] {
            "Report", 4, "Top", "Bottom", 2,
            "main", "Intro", 2, 7, "a,b", "payload", true,
            8, "Hello world", true, "bold:True;bold:False", "twice",
            "c1,c2", "row", "c3", "Sales", "bar",
            2, "A,B", "x|y", true
        }, result);
    }

    [Fact]
    public void ForwardedVerbsKeepDefaultsOptionalParamsAndGenericParameters() {
        (Compilation compilation, _) = TestCompiler.Run(Library, LanguageVersion.Latest, null, new FluentGenerator());
        Assembly assembly = TestCompiler.Load(compilation);
        Type section = assembly.GetType("Sample.SectionScope")!;
        Type block = assembly.GetType("Sample.Block")!;

        // A derived model gets its own scope, with the base's generic verbs bound to the model type.
        Assert.True(section.IsSealed);
        Assert.Equal(assembly.GetType("Sample.Section"), section.GetProperty("Model")!.PropertyType);
        Assert.Empty(section.GetConstructors());
        ParameterInfo bottom = section.GetMethod("Margin")!.GetParameters()[1];
        Assert.Equal(7, bottom.DefaultValue);
        Assert.True(section.GetMethods().Single(m => m.Name == "Tags" && m.GetParameters().Length == 1).GetParameters()[0].IsDefined(typeof(ParamArrayAttribute)));
        Assert.True(section.GetMethod("Legacy")!.GetParameters()[0].IsDefined(typeof(OptionalAttribute)));
        MethodInfo data = section.GetMethod("Data")!;
        Assert.True(data.IsGenericMethodDefinition);
        Assert.Equal(GenericParameterAttributes.ReferenceTypeConstraint, data.GetGenericArguments()[0].GenericParameterAttributes & GenericParameterAttributes.SpecialConstraintMask);
        Assert.All(section.GetMethods().Where(m => m.DeclaringType == section && m.IsPublic && !m.IsSpecialName), m => Assert.Equal(section, m.ReturnType));

        // Keywords: one per marked overload, a params overload plus one taking the callback, and a kept callback as is.
        Type paragraphScope = assembly.GetType("Sample.ParagraphScope")!;
        Assert.Equal(new[] { "System.Int32,System.String,System.Action`1[Sample.ParagraphScope]", "System.String,System.Action`1[Sample.ParagraphScope]" },
            Signatures(section, "Paragraph"));
        Assert.Equal(new[] { "System.String[]", "System.String[],System.Action`1[Sample.BlockScope]" }, Signatures(section, "Row"));
        Assert.Equal(new[] { "System.String,System.Action`1[Sample.Chart]" }, Signatures(section, "Chart"));
        Assert.Equal(new[] { "System.Action`1[Sample.TableBuilder]" }, Signatures(section, "Table"));
        MethodInfo lines = section.GetMethod("Lines")!;
        Assert.True(lines.IsGenericMethodDefinition);
        Assert.Equal(GenericParameterAttributes.ReferenceTypeConstraint, lines.GetGenericArguments()[0].GenericParameterAttributes & GenericParameterAttributes.SpecialConstraintMask);
        Assert.Equal(string.Empty, section.GetMethods().Single(m => m.Name == "Paragraph" && m.GetParameters().Length == 2 && m.GetParameters()[0].ParameterType == typeof(string)).GetParameters()[0].DefaultValue);

        // The keyword replaced the verb with the same call; settings lambdas still hand out the settings model.
        Assert.Equal(new[] { "System.String,System.Action`1[Sample.TextRunScope]" }, Signatures(paragraphScope, "Text"));
        Assert.Equal(new[] { "System.Action`1[Sample.Settings]" }, Signatures(assembly.GetType("Sample.DocumentScope")!, "Settings"));
        Assert.Equal(new[] { "System.Action`1[Sample.HeaderScope]" }, Signatures(assembly.GetType("Sample.DocumentScope")!, "Head"));

        // A struct handle is kept by value.
        Type run = assembly.GetType("Sample.TextRunScope")!;
        Assert.Equal(assembly.GetType("Sample.TextRun"), run.GetProperty("Model")!.PropertyType);
        Assert.Equal(true, run.GetMethod("Bold")!.GetParameters()[0].DefaultValue);
        Assert.NotNull(block);
    }

    [Theory]
    [InlineData(LanguageVersion.Latest)]
    [InlineData(LanguageVersion.CSharp7_3)]
    public void ScopesCompileAgainstNetStandard20(LanguageVersion version) {
        (Compilation compilation, ImmutableArray<Diagnostic> diagnostics) = TestCompiler.RunNetStandard20(Library, version, null, new FluentGenerator());

        Assert.Equal("PFF023", Assert.Single(diagnostics).Id);
        AssertCompilesCleanly(compilation);
        Assert.Equal("netstandard", Assert.Single(compilation.ReferencedAssemblyNames).Name);
        object[] result = (object[])TestCompiler.Load(compilation).GetType("Sample.Usage")!.GetMethod("Run")!.Invoke(null, null)!;
        Assert.Equal("Hello world", result[13]);
    }

    [Fact]
    public void HandwrittenPartialScopeMembersReplaceGeneratedOnes() {
        const string library = """
            using System;
            using PowerForge.Fluent;

            namespace Sample {
                [Fluent, FluentScope]
                public sealed class Note {
                    public string Text { get; set; } = "";
                    public int Size { get; set; }
                    internal object Payload { get; private set; }

                    [FluentMutator]
                    internal void SetData<T>(T value) where T : class { Payload = value; }

                    [FluentScope] public Line Line { get; } = new Line();
                    [FluentScope] public Line AddTag(string value) { Text += "#" + value; return Line; }
                    public string Label { get; set; } = "";
                    [FluentScope] public Line AddLabel(string value) { Label = "added:" + value; return Line; }
                }

                [Fluent, FluentScope]
                public sealed class Line { public int Width { get; set; } }

                public sealed partial class NoteScope {
                    public NoteScope Line(Action<LineScope> configure) { configure(new LineScope(Model.Line).Width(7)); return this; }
                    public NoteScope Label(string value, Action<LineScope> configure) { Model.AddLabel(value); configure(new LineScope(Model.Line)); return this; }
                    public NoteScope Tag(string value, bool upper = true) { Model.Text += "#" + (upper ? value.ToUpperInvariant() : value); return this; }
                    internal NoteScope(Note model) { Model = model; Created = true; }
                    internal bool Created { get; }
                    public NoteScope Text(string value) { Model.Text = value.ToUpperInvariant(); return this; }
                    public NoteScope Shout(string value) => Text(value + "!");
                    public NoteScope Data<U>(U value) where U : class { Model.SetData("custom:" + value); return this; }
                    public NoteScope Size(ref int value) { value++; return this; }
                }

                public static class Usage {
                    public static object[] Run() {
                        Note note = new Note();
                        int doubled = 1;
                        NoteScope scope = new NoteScope(note).Shout("hi").Size(3).Size(ref doubled).Data("x").Line(line => { }).Tag("t").Tag("u", false).Label("plain");
                        return new object[] { note.Text, note.Size, doubled, note.Payload, scope.Created, note.Line.Width, note.Label };
                    }
                }
            }
            """;

        (Compilation compilation, ImmutableArray<Diagnostic> diagnostics) = TestCompiler.Run(library, LanguageVersion.Latest, null, new FluentGenerator());

        Assert.Equal("PFF023", Assert.Single(diagnostics).Id);
        AssertCompilesCleanly(compilation);
        object[] result = (object[])TestCompiler.Load(compilation).GetType("Sample.Usage")!.GetMethod("Run")!.Invoke(null, null)!;
        Assert.Equal(new object[] { "HI!#t#u", 3, 2, "custom:x", true, 7, "plain" }, result);
    }

    [Fact]
    public void ScopeOverAFluentBaseFromAnotherAssemblyIsReported() {
        (Compilation reference, ImmutableArray<Diagnostic> referenceDiagnostics) = TestCompiler.Run("""
            using PowerForge.Fluent;

            namespace Shared {
                [Fluent] public class Board { public string Title { get; set; } = ""; }
            }
            """, LanguageVersion.Latest, null, new FluentGenerator());
        Assert.Empty(referenceDiagnostics);
        using MemoryStream image = new MemoryStream();
        Assert.True(reference.Emit(image).Success);

        (_, ImmutableArray<Diagnostic> diagnostics) = TestCompiler.Run("""
            using PowerForge.Fluent;

            namespace Sample {
                [Fluent, FluentScope] public sealed class Panel : Shared.Board { public int Depth { get; set; } }
            }
            """, LanguageVersion.Latest, null, new[] { MetadataReference.CreateFromImage(image.ToArray()) }, new FluentGenerator());

        Diagnostic diagnostic = Assert.Single(diagnostics);
        Assert.Equal("PFF026", diagnostic.Id);
        string message = diagnostic.GetMessage(System.Globalization.CultureInfo.InvariantCulture);
        Assert.Contains("Shared.Board", message);
        Assert.Contains("generated constructor is internal", message);
        Assert.Contains("public constructor or factory", message);
    }

    [Theory]
    [InlineData("", "new Shared.BoardScope(new Panel())", false)]
    [InlineData("public BoardScope(Board model) { Model = model; }", "new Shared.BoardScope(new Panel())", true)]
    [InlineData("public static BoardScope Create(Board model) => new BoardScope(model);", "Shared.BoardScope.Create(new Panel())", true)]
    public void BaseScopeConstructionAcrossAssemblies(string member, string expression, bool accessible) {
        (Compilation library, ImmutableArray<Diagnostic> diagnostics) = TestCompiler.Run($$"""
            using PowerForge.Fluent;
            namespace Shared {
                [Fluent, FluentScope] public class Board { public int Width { get; set; } }
                public sealed partial class BoardScope { {{member}} }
            }
            """, LanguageVersion.Latest, null, new FluentGenerator());
        Assert.Empty(diagnostics);
        using MemoryStream image = new MemoryStream();
        Assert.True(library.Emit(image).Success);

        (Compilation consumer, _) = TestCompiler.Run($$"""
            public sealed class Panel : Shared.Board {
                public static Shared.BoardScope Open() => {{expression}};
            }
            """, LanguageVersion.Latest, null, new[] { MetadataReference.CreateFromImage(image.ToArray()) }, new FluentGenerator());
        var errors = consumer.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();
        if (accessible) {
            Assert.Empty(errors);
        } else {
            Assert.Contains(Assert.Single(errors).Id, new[] { "CS0122", "CS1729" });
        }
    }

    [Fact]
    public void KeywordsKeepEveryCallTheModelAndItsVerbsTake() {
        const string library = """
            using System;
            using System.Collections.Generic;
            using PowerForge.Fluent;

            namespace Sample {
                [Fluent, FluentScope]
                public class Parent {
                    internal readonly List<string> Log = new List<string>();

                    public Action<string> OnSave { get; set; }
                    public string Item { get; set; } = "";
                    public string Part { get; set; } = "";
                    public string Tag { get; set; } = "";

                    [FluentMutator] internal void SetItem(string name, Action<int> progress) { Item = name; progress(Log.Count); }
                    [FluentMutator] internal void SetTag(string value, bool upper = true) { Tag = upper ? value.ToUpperInvariant() : value; }
                    [FluentMutator] internal void SetRow(string name, bool enabled = true) { Log.Add("row:" + name); }
                    [FluentScope] public Child AddRow(string name, params int[] cells) { Log.Add("cells:" + name + "/" + cells.Length); return new Child(); }

                    [FluentScope("Item")] public Child AddItem(string name) { Log.Add("item:" + name); return new Child(); }
                    [FluentScope] public Child AddPart(string value) { Log.Add("part:" + value); return new Child(); }
                    [FluentScope] public Child AddPart(string value, int order = 0) { Log.Add("part:" + value + "@" + order); return new Child(); }
                    [FluentScope] public Child AddTag(string value) { Log.Add("tag:" + value); return new Child(); }
                    [FluentScope] public Child AddNote(string text, Action<Child> configure) { Child child = new Child(); configure(child); Log.Add("note:" + child.Name); return child; }
                    [FluentScope] public Child AddEntry<@class>(@class value) where @class : class { Log.Add("entry:" + value); return new Child(); }
                    [FluentScope] public Child AddValue<configure>(configure value) { Log.Add("value:" + value); return new Child(); }
            #nullable enable
                    [FluentScope] public Child? AddMaybe(params string[] names) { Log.Add("maybe:" + names.Length); return names.Length == 0 ? null : new Child(); }
            #nullable restore
                    [FluentScope(Builder = typeof(GridBuilder))] public Grid AddGrid() => new Grid();
                }

                [FluentScope]
                public sealed class Section : Parent { }

                [Fluent, FluentScope]
                public sealed class Child { public string Name { get; set; } = ""; }

                public sealed class Grid { internal string From = ""; }

                public sealed class GridBuilder {
                    internal Grid Build(Parent parent) { parent.Log.Add("grid:parent"); return new Grid(); }
                    internal void Build(Section section) { section.Log.Add("grid:section"); }
                }

                public static class Usage {
                    public static object[] Run() {
                        Section section = new Section();
                        string saved = "";
                        int progress = -1;
                        int named = 0;
                        new SectionScope(section)
                            .Configure(model => model.OnSave = text => saved = text)
                            .Item("a")
                            .Item("b", (Action<int>)(count => progress = count))
                            .Part("p")
                            .Part("q", 2)
                            .Part("r", child => named++)
                            .Tag("t")
                            .Tag("u", false)
                            .Note("n", child => child.Name = "set")
                            .Part("z", 1, child => named++)
                            .Entry("e")
                            .Value(5)
                            .Maybe(new string[0], child => named++)
                            .Grid(grid => { })
                            .Row("r")
                            .Row("s", 1, 2);
                        section.OnSave("done");
                        return new object[] { string.Join(",", section.Log), section.Item, progress, section.Tag, saved, named };
                    }
                }
            }
            """;

        (Compilation compilation, ImmutableArray<Diagnostic> diagnostics) = TestCompiler.Run(library, LanguageVersion.Latest, null, new FluentGenerator());

        Assert.All(diagnostics, diagnostic => Assert.Equal(DiagnosticSeverity.Info, diagnostic.Severity));
        AssertCompilesCleanly(compilation);
        object[] result = (object[])TestCompiler.Load(compilation).GetType("Sample.Usage")!.GetMethod("Run")!.Invoke(null, null)!;
        Assert.Equal(new object[] {
            "item:a,part:p,part:q@2,part:r,tag:t,note:set,part:z@1,entry:e,value:5,maybe:0,grid:parent,row:r,cells:s/2",
            "b", 1, "u", "done", 2
        }, result);
    }

    [Theory]
    [InlineData("PFF020", """
        [Fluent, FluentScope] public sealed class Parent { [FluentScope] public Child AddChild() => new Child(); }
        [Fluent] public sealed class Child { public string Name { get; set; } = ""; }
        """)]
    [InlineData("PFF021", """
        [Fluent] public sealed class Parent { [FluentScope] public Child AddChild() => new Child(); }
        [Fluent, FluentScope] public sealed class Child { public string Name { get; set; } = ""; }
        """)]
    [InlineData("PFF022", """
        [Fluent, FluentScope] public sealed class Parent {
            [FluentScope("Item")] public Child AddFirst(string name) => new Child();
            [FluentScope("Item")] public Child AddSecond(string label) => new Child();
        }
        [Fluent, FluentScope] public sealed class Child { public string Name { get; set; } = ""; }
        """)]
    [InlineData("PFF022", """
        [Fluent, FluentScope] public sealed class Parent { public string Model { get; set; } = ""; }
        """)]
    [InlineData("PFF022", """
        [Fluent, FluentScope] public sealed class Parent {
            public bool Item { get; set; }
            [FluentScope] public Child AddItem(bool value) => new Child();
        }
        [Fluent, FluentScope] public sealed class Child { public string Name { get; set; } = ""; }
        """)]
    [InlineData("PFF023", """
        [Fluent, FluentScope] public sealed class Parent {
            public string Child { get; set; } = "";
            [FluentScope] public Child AddChild(string name) => new Child();
        }
        [Fluent, FluentScope] public sealed class Child { public string Name { get; set; } = ""; }
        """)]
    [InlineData("PFF024", """
        [Fluent, FluentScope] public sealed class Parent { [FluentScope(Builder = typeof(ChildBuilder))] public Child AddChild() => new Child(); }
        public sealed class Child { }
        public sealed class ChildBuilder { internal Child Build(string parent) => new Child(); }
        """)]
    [InlineData("PFF024", """
        [Fluent, FluentScope] public sealed class Parent { [FluentScope(Builder = typeof(int[]))] public Child AddChild() => new Child(); }
        [Fluent, FluentScope] public sealed class Child { public string Name { get; set; } = ""; }
        """)]
    [InlineData("PFF024", """
        [Fluent, FluentScope] public sealed class Parent { [FluentScope(Builder = typeof(ChildBuilder))] public Child AddChild() => new Child(); }
        public sealed class Child { }
        public sealed class ChildBuilder { public required string Name { get; set; } internal Child Build(Parent parent) => new Child(); }
        """)]
    [InlineData("PFF025", """
        [Fluent, FluentScope] public sealed class Parent { public string Name { get; set; } = ""; }
        public sealed class ParentScope { }
        """)]
    [InlineData("PFF025", """
        [Fluent, FluentScope("ParentFluent")] public sealed class Parent { public string Name { get; set; } = ""; }
        """)]
    [InlineData("PFF026", """
        [Fluent, FluentScope] public sealed class Parent { public string Name { get; set; } = ""; }
        public sealed partial class ParentScope { private ParentScope(Parent model) { Model = model; } }
        """)]
    [InlineData("PFF026", """
        [Fluent, FluentScope] public ref struct Parent { public string Name { get; set; } }
        """)]
    [InlineData("PFF026", """
        [FluentScope] public sealed class Parent { public string Name { get; set; } = ""; }
        """)]
    public void ScopeProblemsAreReported(string id, string types) {
        string library = "using System;\nusing PowerForge.Fluent;\n\nnamespace Sample {\n" + types + "\n}\n";

        (_, ImmutableArray<Diagnostic> diagnostics) = TestCompiler.Run(library, LanguageVersion.Latest, null, new FluentGenerator());

        Assert.Equal(id, Assert.Single(diagnostics).Id);
    }

    private static string[] Signatures(Type scope, string name) => scope.GetMethods().Where(m => m.Name == name)
        .Select(m => string.Join(",", m.GetParameters().Select(p => p.ParameterType.ToString()))).OrderBy(s => s, StringComparer.Ordinal).ToArray();

    // No errors anywhere, and no warnings in generated code, including documentation warnings.
    private static void AssertCompilesCleanly(Compilation compilation) {
        SyntaxTree sample = compilation.SyntaxTrees.First();
        Compilation documented = compilation;
        foreach (SyntaxTree tree in compilation.SyntaxTrees.Where(tree => tree != sample)) {
            documented = documented.ReplaceSyntaxTree(tree, tree.WithRootAndOptions(tree.GetRoot(), ((CSharpParseOptions)tree.Options).WithDocumentationMode(DocumentationMode.Diagnose)));
        }
        Assert.Empty(documented.GetDiagnostics().Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error
            || (diagnostic.Severity == DiagnosticSeverity.Warning && diagnostic.Location.SourceTree != null && diagnostic.Location.SourceTree.FilePath.EndsWith(".Scope.g.cs", StringComparison.Ordinal))));
        Assert.Empty(compilation.GetDiagnostics().Where(diagnostic => diagnostic.Severity >= DiagnosticSeverity.Warning && diagnostic.Location.SourceTree != sample));
    }
}
