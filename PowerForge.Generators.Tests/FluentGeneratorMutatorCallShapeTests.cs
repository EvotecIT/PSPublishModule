using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using PowerForge.Generators.Fluent;
using Xunit;

namespace PowerForge.Generators.Tests;

/// <summary>Which generated method answers a call when a mutator, its overloads, a base's methods and a property method overlap.</summary>
public sealed class FluentGeneratorMutatorCallShapeTests {
    [Fact]
    public void AMutatorWithOptionalTrailingParametersKeepsTheOneArgumentCallFromThePropertyMethod() {
        const string library = """
            using PowerForge.Fluent;

            namespace Sample {
                public enum Unit { Twips, Percent }

                [Fluent]
                public sealed class Cell {
                    public int? Width { get; set; }
                    public Unit? WidthUnit { get; set; }

                    [FluentMutator]
                    internal void SetWidth(int? width, Unit? unit = null) { Width = width; WidthUnit = unit; }
                }

                public static class Usage {
                    public static object[] Run() {
                        Cell cell = new Cell().Width(50, Unit.Percent).Width(2400);
                        return new object[] { cell.Width!, cell.WidthUnit ?? (object)"none" };
                    }
                }
            }
            """;

        (Compilation compilation, ImmutableArray<Diagnostic> diagnostics) = Run(library);
        Assert.Empty(diagnostics);

        // Width(2400) goes through SetWidth, which clears the unit; a property method Width(int?) would keep Percent.
        Assert.Equal(new object[] { 2400, "none" }, Execute(compilation));
    }

    [Fact]
    public void ABoolOverloadAmongOtherValueTypesGetsNoArgumentlessForm() {
        const string library = """
            using PowerForge.Fluent;

            namespace Sample {
                [Fluent]
                public sealed class Scalar {
                    public string Text { get; private set; } = "";

                    [FluentMutator]
                    internal void SetValue(string value) { Text = value; }

                    [FluentMutator]
                    internal void SetValue(bool value) { Text = value ? "yes" : "no"; }

                    [FluentMutator]
                    internal void SetEnabled(bool enabled) { Text = enabled ? "on" : "off"; }

                    [FluentMutator]
                    internal void SetUnderline(bool underline) { Text = underline ? "single" : "none"; }

                    [FluentMutator]
                    internal void SetUnderline(Line line) { Text = line.ToString(); }
                }

                public enum Line { Single, Double }

                public static class Usage {
                    public static object[] Run() => new object[] {
                        new Scalar().Value(false).Text, new Scalar().Value("a").Text, new Scalar().Enabled().Text,
                        new Scalar().Underline().Text, new Scalar().Underline(Line.Double).Text };
                }
            }
            """;

        (Compilation compilation, ImmutableArray<Diagnostic> diagnostics) = Run(library);
        Assert.Empty(diagnostics);

        // Value() among Value(string) would read as "set it to true"; a bool-only verb, or one beside an enum, keeps its switch form.
        System.Reflection.MethodInfo[] value = TestCompiler.Load(compilation).GetType("Sample.ScalarFluent")!.GetMethods().Where(m => m.Name == "Value").ToArray();
        Assert.All(value, m => Assert.False(m.GetParameters()[1].IsOptional));
        Assert.Equal(new object[] { "no", "a", "on", "single", "Double" }, Execute(compilation));
    }

    [Fact]
    public void ASealedTypeReusesTheMethodsOfAnAbstractBaseInItsNamespace() {
        const string library = """
            using PowerForge.Fluent;

            namespace Sample {
                [Fluent]
                public abstract class Shape {
                    public string? Fill { get; set; }
                }

                public sealed class Box : Shape {
                    public int Depth { get; set; }
                }

                public static class Usage {
                    public static object[] Run() {
                        Box box = new Box().Fill("red").Depth(2);
                        Sample.Remote.Ring ring = Sample.Remote.RingFluent.Fill(new Sample.Remote.Ring(), "blue");
                        return new object[] { box.Fill!, box.Depth, ring.Fill! };
                    }
                }
            }

            namespace Sample.Remote {
                public sealed class Ring : Sample.Shape {
                    public int Radius { get; set; }
                }
            }
            """;

        (Compilation compilation, ImmutableArray<Diagnostic> diagnostics) = Run(library);
        Assert.Empty(diagnostics);

        // Box's callers see ShapeFluent.Fill<TSelf> through the same namespace, so a copy would only repeat it. Ring's callers
        // may import only Sample.Remote, so Ring keeps its own Fill.
        System.Reflection.Assembly assembly = TestCompiler.Load(compilation);
        Assert.DoesNotContain(assembly.GetType("Sample.BoxFluent")!.GetMethods(), m => m.Name == "Fill");
        Assert.Contains(assembly.GetType("Sample.Remote.RingFluent")!.GetMethods(), m => m.Name == "Fill");
        Assert.Equal(new object[] { "red", 2, "blue" }, Execute(compilation));
    }

    [Fact]
    public void ATiedOrGenericShortenedMutatorCallLeavesTheOneArgumentCallToThePropertyMethod() {
        const string library = """
            using PowerForge.Fluent;

            namespace Sample {
                public enum Unit { Twips, Percent }

                [Fluent]
                public sealed class Cell {
                    public int Width { get; set; }
                    public string Via { get; private set; } = "property";

                    [FluentMutator]
                    internal void SetWidth(int width, Unit? unit = null) { Width = width; Via = "unit"; }

                    [FluentMutator]
                    internal void SetWidth(int width, string? label = null) { Width = width; Via = "label"; }
                }

                [Fluent]
                public sealed class Row {
                    public int Height { get; set; }
                    public object? Tag { get; private set; }

                    [FluentMutator]
                    internal void SetHeight<T>(int height, T? tag = null) where T : class { Height = height; Tag = tag; }
                }

                public static class Usage {
                    public static object[] Run() {
                        Cell cell = new Cell().Width(2400);
                        Row row = new Row().Height(10);
                        return new object[] { cell.Width, cell.Via, new Cell().Width(5, Unit.Percent).Via, row.Height, new Row().Height(3, "a").Tag! };
                    }
                }
            }
            """;

        (Compilation compilation, ImmutableArray<Diagnostic> diagnostics) = Run(library);
        Assert.Empty(diagnostics);

        // Width(2400) would tie between the two mutators, and Height(10) can't infer T, so both keep the property method.
        Assert.Equal(new object[] { 2400, "property", "unit", 10, "a" }, Execute(compilation));
    }

    [Fact]
    public void ABoolMutatorWithOptionalTrailingParametersKeepsTheArgumentlessSwitch() {
        const string library = """
            using PowerForge.Fluent;

            namespace Sample {
                [Fluent]
                public sealed class Item {
                    public bool Enabled { get; set; }
                    public string Reason { get; private set; } = "";

                    [FluentMutator]
                    internal void SetEnabled(bool enabled, string? reason = null) { Enabled = enabled; Reason = reason ?? "mutator"; }
                }

                public static class Usage {
                    public static object[] Run() {
                        Item on = new Item().Enabled();
                        Item off = new Item().Enabled().Enabled(false);
                        return new object[] { on.Enabled, on.Reason, off.Enabled, off.Reason, new Item().Enabled(true, "why").Reason };
                    }
                }
            }
            """;

        (Compilation compilation, ImmutableArray<Diagnostic> diagnostics) = Run(library);
        Assert.Empty(diagnostics);

        // Enabled() and Enabled(false) both go through SetEnabled, which records the reason the property method would skip.
        Assert.Equal(new object[] { true, "mutator", false, "mutator", "why" }, Execute(compilation));
    }

    [Fact]
    public void AnOverrideThatAddsOrChangesDefaultsKeepsItsOwnShortCall() {
        const string library = """
            using PowerForge.Fluent;

            namespace Sample {
                public enum Unit { Twips, Percent }

                [Fluent]
                public abstract class Shape {
                    public int Measured { get; private set; }
                    public Unit Unit { get; private set; }

                    [FluentMutator]
                    public virtual void SetWidth(int width, Unit unit) { Measured = width; Unit = unit; }

                    [FluentMutator]
                    public virtual void SetHeight(int height, Unit unit = Unit.Twips) { Measured = height; Unit = unit; }

                    protected void Record(int value, Unit unit) { Measured = value; Unit = unit; }
                }

                public class Box : Shape {
                    public int Width { get; set; }
                    public override void SetWidth(int width, Unit unit = Unit.Percent) => Record(width, unit);
                }

                public sealed class Crate : Shape {
                    public int Width { get; set; }
                    public override void SetWidth(int width, Unit unit = Unit.Percent) => Record(width, unit);
                    public override void SetHeight(int height, Unit unit = Unit.Percent) => Record(height, unit);
                }

                public static class Usage {
                    public static object[] Run() {
                        Box box = new Box().Width(2400);
                        Crate crate = new Crate().Width(2400);
                        return new object[] { box.Width, crate.Measured, crate.Unit.ToString(), new Crate().Height(50).Unit.ToString() };
                    }
                }
            }
            """;

        (Compilation compilation, ImmutableArray<Diagnostic> diagnostics) = Run(library);
        Assert.Empty(diagnostics);

        // Box's Width(int) stays: the inherited Width<TSelf> still requires the unit. Crate's own method passes Percent, where
        // the inherited one would require the unit for Width and pass Twips for Height.
        Assert.Equal(new object[] { 2400, 2400, "Percent", "Percent" }, Execute(compilation));
    }

    [Fact]
    public void ASealedTypeKeepsItsOwnMethodForAPropertyItsAbstractBaseGeneratesDifferently() {
        const string library = """
            using PowerForge.Fluent;

            namespace Sample {
                public class Options { public int Size { get; set; } }
                public class WideOptions : Options { public int Extra { get; set; } }

                [Fluent]
                public abstract class Shape {
                    [NoFluent] public virtual int Width { get; set; }
                    public virtual Options Options { get; } = new Options();
                }

                public sealed class Box : Shape {
                    public override int Width { get; set; }
                    public override WideOptions Options { get; } = new WideOptions();
                }

                public static class Usage {
                    public static object[] Run() {
                        Box box = new Box().Width(2400).Options(o => o.Extra = 1);
                        return new object[] { box.Width, box.Options.Extra };
                    }
                }
            }
            """;

        (Compilation compilation, ImmutableArray<Diagnostic> diagnostics) = Run(library);
        Assert.Empty(diagnostics);

        // Shape generates no Width and only Options(Action<Options>), so Box can't reuse them.
        Assert.Equal(new object[] { 2400, 1 }, Execute(compilation));
    }

    [Fact]
    public void AnInheritedInlineMutatorTakesTheOneArgumentCallFromThePropertyMethod() {
        const string library = """
            using PowerForge.Fluent;

            namespace Sample {
                public enum Unit { Twips, Percent }

                public class Layout {
                    public int Width { get; private set; }

                    [FluentMutator]
                    public void SetWidth(int width, Unit unit = Unit.Twips) { Width = width; }
                }

                [Fluent]
                public abstract class Shape {
                    [FluentInline] public Layout Layout { get; } = new Layout();
                }

                public sealed class Box : Shape {
                    public int Width { get; set; }
                }

                public static class Usage {
                    public static object[] Run() {
                        Box box = new Box().Width(2400);
                        return new object[] { box.Layout.Width, box.Width };
                    }
                }
            }
            """;

        (Compilation compilation, ImmutableArray<Diagnostic> diagnostics) = Run(library);
        Assert.Empty(diagnostics);

        // As with a mutator Box declares itself, the inline mutator answers Width(2400) and Box's property method steps aside.
        Assert.Equal(new object[] { 2400, 0 }, Execute(compilation));
    }

    [Fact]
    public void ASealedOverrideKeepsItsOwnPresetsAndCallerInfo() {
        const string library = """
            using System.Runtime.CompilerServices;
            using PowerForge.Fluent;

            namespace Sample {
                [Fluent]
                public abstract class Shape {
                    public virtual int Width { get; set; }
                    public string Origin { get; protected set; } = "";

                    [FluentMutator]
                    public virtual void SetOrigin(string origin = "") { Origin = origin; }
                }

                public sealed class Box : Shape {
                    [FluentPreset("FullWidth", 100)]
                    public override int Width { get; set; }

                    public override void SetOrigin([CallerMemberName] string origin = "") { Origin = origin; }
                }

                public static class Usage {
                    public static object[] Run() {
                        Box box = new Box().FullWidth().Origin();
                        return new object[] { box.Width, box.Origin, new Box().Width(5).Width };
                    }
                }
            }
            """;

        (Compilation compilation, ImmutableArray<Diagnostic> diagnostics) = Run(library);
        Assert.Empty(diagnostics);

        // Shape generates neither FullWidth() nor an Origin() that fills in the caller's name, so Box keeps its own.
        Assert.Equal(new object[] { 100, "Run", 5 }, Execute(compilation));
    }

    [Fact]
    public void ABaseMutatorInAnotherNamespaceLeavesTheOneArgumentCallToTheDerivedPropertyMethod() {
        const string library = """
            using PowerForge.Fluent;

            namespace Sample.Shapes {
                public enum Unit { Twips, Percent }

                public class Layout {
                    public int Width { get; private set; }

                    [FluentMutator]
                    public void SetWidth(int width, Unit unit = Unit.Twips) { Width = width; }
                }

                [Fluent]
                public abstract class Shape {
                    [FluentInline] public Layout Layout { get; } = new Layout();
                    public int Measured { get; private set; }

                    [FluentMutator]
                    public void SetHeight(int height, Unit unit = Unit.Twips) { Measured = height; }
                }
            }

            namespace Sample {
                public class Box : Sample.Shapes.Shape {
                    public int Width { get; set; }
                    public int Height { get; set; }
                }

                public static class Usage {
                    public static object[] Run() {
                        Box box = new Box().Width(4).Height(7);
                        return new object[] { box.Width, box.Height };
                    }
                }
            }
            """;

        (Compilation compilation, ImmutableArray<Diagnostic> diagnostics) = Run(library);
        Assert.Empty(diagnostics);

        // Usage imports only Sample, where the base's Width and Height methods aren't visible, so Box's own stay.
        Assert.Equal(new object[] { 4, 7 }, Execute(compilation));
    }

    [Fact]
    public void AGenericMutatorTakesTheOneArgumentCallForTypesItsParameterAccepts() {
        const string library = """
            using PowerForge.Fluent;

            namespace Sample {
                [Fluent]
                public sealed class Cell {
                    public int Width { get; set; }
                    public int Height { get; set; }
                    public int Unit { get; private set; }

                    [FluentMutator]
                    internal void SetWidth<T>(T value, int unit = 1) { Width = System.Convert.ToInt32((object?)value); Unit = unit; }

                    [FluentMutator]
                    internal void SetHeight<T>(T value, int unit = 1) where T : class { Unit = unit; }
                }

                public static class Usage {
                    public static object[] Run() {
                        Cell width = new Cell().Width(2400);
                        Cell height = new Cell().Height(30);
                        return new object[] { width.Width, width.Unit, height.Height, height.Unit };
                    }
                }
            }
            """;

        (Compilation compilation, ImmutableArray<Diagnostic> diagnostics) = Run(library);
        Assert.Empty(diagnostics);

        // Width(2400) infers T as int and goes through SetWidth; Height<T> needs a reference type, so Height(30) stays the property's.
        Assert.Equal(new object[] { 2400, 1, 30, 0 }, Execute(compilation));
    }

    private static (Compilation Compilation, ImmutableArray<Diagnostic> Diagnostics) Run(string source) =>
        TestCompiler.Run(source, LanguageVersion.Latest, null, new FluentGenerator());

    private static object[] Execute(Compilation compilation) => (object[])TestCompiler.Load(compilation).GetType("Sample.Usage")!.GetMethod("Run")!.Invoke(null, null)!;
}
