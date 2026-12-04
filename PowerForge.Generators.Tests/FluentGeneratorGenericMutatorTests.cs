using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using PowerForge.Generators.Fluent;
using Xunit;

namespace PowerForge.Generators.Tests;

/// <summary>
/// Generic [FluentMutator] methods: the generated method declares the same type parameters with the same constraints after the
/// receiver's, and passes them on to the method. Compiled with the generator, then run.
/// </summary>
public sealed class FluentGeneratorGenericMutatorTests {
    [Fact]
    public void GenericMutatorsKeepTheirTypeParametersAndConstraints() {
        const string library = """
            using System;
            using PowerForge.Fluent;

            namespace Sample {
                public abstract class Section { public abstract string Name { get; } }
                public sealed class Geometry : Section { public override string Name => "geometry"; }
                public interface ITagged { string Tag { get; } }
                public struct Point : ITagged { public int X; public string Tag => "point:" + X; }
                public sealed class Label : ITagged { public string Tag => "label"; }

                [Fluent]
                public class Shape {
                    public string Log = "";

                    /// <summary>Replaces a ShapeSheet section.</summary>
                    /// <typeparam name="T">The section type.</typeparam>
                    [FluentMutator]
                    public void SetShapeSheetSection<T>(T section) where T : class { Log += "section:" + section + ";"; }

                    [FluentMutator]
                    internal void SetGeometry<TSection>(TSection section) where TSection : Section, new() { Log += section.Name + ";"; }

                    [FluentMutator]
                    internal void SetTag<T>(T tagged) where T : struct, ITagged { Log += tagged.Tag + ";"; }

                    [FluentMutator]
                    internal void SetKey<TKey>(TKey key) where TKey : notnull { Log += "key:" + key + ";"; }

                    [FluentMutator]
                    internal void SetRaw<T>(T value) where T : unmanaged { Log += "raw:" + value + ";"; }

                    [FluentMutator]
                    internal void SetItems<T>(params T[] items) where T : ITagged { foreach (T item in items) { Log += item.Tag + ";"; } }
                }

                public sealed class Connector : Shape { public int Weight { get; set; } }

                public static class Usage {
                    public static object[] Run() {
                        Connector connector = new Connector().ShapeSheetSection("fill").Geometry(new Geometry()).Tag(new Point { X = 2 })
                            .Key(7).Raw(15L).Items(new Label(), new Label()).Weight(3);
                        return new object[] { connector.Log, connector.Weight };
                    }
                }
            }
            """;

        (Compilation compilation, ImmutableArray<Diagnostic> diagnostics) = Run(library);
        Assert.Empty(diagnostics);

        // The derived Connector comes back from every call, so Weight(3) still chains.
        Assert.Equal(new object[] { "section:fill;geometry;point:2;key:7;raw:15;label;label;", 3 }, Execute(compilation));
        string generated = Generated(compilation, "ShapeFluent");
        Assert.Contains("public static TSelf ShapeSheetSection<TSelf, T>(this TSelf shape, T section) where TSelf : global::Sample.Shape where T : class {", generated);
        Assert.Contains("shape.SetShapeSheetSection<T>(section);", generated);
        Assert.Contains("/// <typeparam name=\"T\">The section type.</typeparam>", generated);
        Assert.Contains("where TSection : global::Sample.Section, new()", generated);
        Assert.Contains("where T : struct, global::Sample.ITagged", generated);
        Assert.Contains("where TKey : notnull", generated);
        Assert.Contains("where T : unmanaged", generated);
    }

    [Fact]
    public void GenericMutatorsWithSeveralTypeParametersWorkOnSealedAndGenericReceivers() {
        const string library = """
            using System.Collections.Generic;
            using PowerForge.Fluent;

            namespace Sample {
                [Fluent]
                public sealed class Table {
                    public Dictionary<string, string> Cells { get; } = new Dictionary<string, string>();

                    [FluentMutator]
                    internal void SetCell<TKey, TValue>(TKey key, TValue value, string format = "{0}")
                        where TKey : notnull where TValue : struct, System.IComparable<TValue> {
                        Cells[key.ToString()!] = string.Format(format, value);
                    }

                    [FluentMutator("Map")]
                    internal void Apply<TSource, TTarget>(TSource source, List<TTarget> targets) where TTarget : TSource {
                        Cells["map"] = source + ">" + targets.Count;
                    }
                }

                [Fluent]
                public sealed class Holder<TItem> where TItem : class {
                    public string Log = "";

                    [FluentMutator]
                    internal void SetPair<T>(TItem item, T extra) where T : struct { Log += item + "+" + extra + ";"; }
                }

                public static class Usage {
                    public static object[] Run() {
                        Table table = new Table().Cell("a", 1).Cell(2, 35L, "<{0}>").Map((object)"x", new List<string> { "y", "z" });
                        Holder<string> holder = new Holder<string>().Pair("one", 1).Pair("two", true);
                        return new object[] { table.Cells["a"], table.Cells["2"], table.Cells["map"], holder.Log };
                    }
                }
            }
            """;

        (Compilation compilation, ImmutableArray<Diagnostic> diagnostics) = Run(library);
        Assert.Empty(diagnostics);

        Assert.Equal(new object[] { "1", "<35>", "x>2", "one+1;two+True;" }, Execute(compilation));
        Assert.Contains("public static global::Sample.Table Cell<TKey, TValue>(this global::Sample.Table table, TKey key, TValue value, string format = \"{0}\") where TKey : notnull where TValue : struct, global::System.IComparable<TValue> {",
            Generated(compilation, "TableFluent"));
        Assert.Contains("Pair<TItem, T>(this global::Sample.Holder<TItem> holder, TItem item, T extra) where TItem : class where T : struct {",
            Generated(compilation, "HolderFluent"));
    }

    [Fact]
    public void GenericMutatorsComeThroughInlinedAndNestedSettingsTypes() {
        const string library = """
            using PowerForge.Fluent;

            namespace Sample {
                public sealed class Cells {
                    public string Log = "";
                    public int Size { get; set; }

                    [FluentMutator]
                    internal void SetFormula<T>(T value) where T : System.IFormattable { Log += value.ToString(null, System.Globalization.CultureInfo.InvariantCulture) + ";"; }
                }

                [Fluent]
                public sealed class Sheet {
                    [FluentInline]
                    public Cells Cells { get; } = new Cells();
                }

                public class Diagram {
                    [Fluent]
                    public sealed class Page {
                        public string Log = "";
                        public Cells Cells { get; } = new Cells();

                        [FluentMutator]
                        internal void SetSection<TSection>(TSection section) where TSection : class, new() { Log += section.GetType().Name + ";"; }
                    }
                }

                public sealed class Layer { }

                public static class Usage {
                    public static object[] Run() {
                        Sheet sheet = new Sheet().Formula(1.25).Size(4).Cells(c => c.Formula(2));
                        Diagram.Page page = new Diagram.Page().Section(new Layer()).Cells(c => c.Formula(3m));
                        return new object[] { sheet.Cells.Log, sheet.Cells.Size, page.Log, page.Cells.Log };
                    }
                }
            }
            """;

        (Compilation compilation, ImmutableArray<Diagnostic> diagnostics) = Run(library);
        Assert.Empty(diagnostics);

        Assert.Equal(new object[] { "1.25;2;", 4, "Layer;", "3;" }, Execute(compilation));
        Assert.Contains("sheet.Cells.SetFormula<T>(value);", Generated(compilation, "SheetFluent"));
    }

    [Fact]
    public void GenericMutatorsInferTypeParametersThroughANestedTypesOwner() {
        const string library = """
            using PowerForge.Fluent;

            namespace Sample {
                public class Outer<T> {
                    public sealed class Inner { public string Name = "inner"; }
                }

                [Fluent]
                public sealed class Model {
                    public string Log = "";

                    [FluentMutator]
                    internal void SetValue<T>(Outer<T>.Inner value) { Log += value.Name + ":" + typeof(T).Name + ";"; }
                }

                public static class Usage {
                    public static object[] Run() => new object[] { new Model().Value(new Outer<int>.Inner()).Log };
                }
            }
            """;

        (Compilation compilation, ImmutableArray<Diagnostic> diagnostics) = Run(library);
        Assert.Empty(diagnostics);
        Assert.Equal(new object[] { "inner:Int32;" }, Execute(compilation));
    }

    [Fact]
    public void GenericMutatorDocsNameEveryTypeParameterOfTheGeneratedMethod() {
        const string library = """
            using PowerForge.Fluent;

            namespace Sample {
                /// <summary>A shape.</summary>
                [Fluent]
                public class Shape {
                    /// <summary>Sets a section.</summary>
                    /// <typeparam name="T">The section type.</typeparam>
                    /// <param name="section">The section.</param>
                    [FluentMutator]
                    public void SetSection<T>(T section) where T : class { }
                }

                /// <summary>A holder.</summary>
                /// <typeparam name="TItem">The item type.</typeparam>
                [Fluent]
                public sealed class Holder<TItem> {
                    /// <summary>Sets a pair.</summary>
                    /// <typeparam name="T">The extra type.</typeparam>
                    /// <param name="item">The item.</param>
                    /// <param name="extra">The extra value.</param>
                    [FluentMutator]
                    public void SetPair<T>(TItem item, T extra) { }
                }
            }
            """;

        (Compilation compilation, ImmutableArray<Diagnostic> diagnostics) = Run(library);
        Assert.Empty(diagnostics);
        // A project with GenerateDocumentationFile parses with documentation diagnostics on.
        CSharpParseOptions documented = ((CSharpParseOptions)compilation.SyntaxTrees.First().Options).WithDocumentationMode(DocumentationMode.Diagnose);
        Compilation reparsed = compilation.RemoveAllSyntaxTrees()
            .AddSyntaxTrees(compilation.SyntaxTrees.Select(tree => CSharpSyntaxTree.ParseText(tree.ToString(), documented, tree.FilePath)));
        Assert.Empty(reparsed.GetDiagnostics().Where(d => d.Id.StartsWith("CS15", StringComparison.Ordinal) || d.Id.StartsWith("CS17", StringComparison.Ordinal)));
    }

    [Fact]
    public void GenericMutatorsTheGeneratedMethodCannotRepeatAreReported() {
        const string library = """
            using PowerForge.Fluent;

            namespace Sample {
                internal interface IHidden { }
                internal sealed class Hidden { }
                public sealed class Shown { }
                public class Outer<TFirst, TSecond> {
                    public sealed class Inner { }
                }

                [Fluent]
                public class Model {
                    // A call without type arguments can't infer T.
                    [FluentMutator]
                    internal void SetKind<T>(int value) { }

                    // The public generated method can't name an internal constraint.
                    [FluentMutator]
                    internal void SetHidden<T>(T value) where T : IHidden { }

                    // Nor a nested type whose containing type takes an internal type argument.
                    [FluentMutator]
                    internal void SetWrapped<T>(Outer<Hidden, T>.Inner value) { }

                    // A public argument there is fine.
                    [FluentMutator]
                    internal void SetShown<T>(Outer<Shown, T>.Inner value) { }
                }

                // The generated methods of a sealed generic type declare T already.
                [Fluent]
                public sealed class Holder<T> {
                    [FluentMutator]
                    internal void SetValue<T>(T value) { }
                }
            }
            """;

        (_, ImmutableArray<Diagnostic> diagnostics) = Run(library);

        Assert.Equal(new[] { "PFF013", "PFF013", "PFF013", "PFF013" }, diagnostics.Select(d => d.Id));
        Assert.Contains(diagnostics, d => d.GetMessage().Contains("'value' is a 'Sample.Outer<Sample.Hidden, T>.Inner'"));
        Assert.Contains(diagnostics, d => d.GetMessage().Contains("type parameter 'T' isn't used by any parameter"));
        Assert.Contains(diagnostics, d => d.GetMessage().Contains("constrained to 'Sample.IHidden'"));
        Assert.Contains(diagnostics, d => d.GetMessage().Contains("type parameter 'T' is also a type parameter of 'Holder'"));
    }

    private static (Compilation Compilation, ImmutableArray<Diagnostic> Diagnostics) Run(string source) =>
        TestCompiler.Run(source, LanguageVersion.Latest, null, new FluentGenerator());

    private static object[] Execute(Compilation compilation) => (object[])TestCompiler.Load(compilation).GetType("Sample.Usage")!.GetMethod("Run")!.Invoke(null, null)!;

    private static string Generated(Compilation compilation, string fluentClass) =>
        compilation.SyntaxTrees.Select(tree => tree.ToString()).Single(text => text.Contains("static partial class " + fluentClass) || text.Contains("static class " + fluentClass));
}
