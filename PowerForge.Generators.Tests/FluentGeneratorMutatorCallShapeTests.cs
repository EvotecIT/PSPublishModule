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

                    public bool Underline { get; set; }
                    public string Style { get; private set; } = "";

                    [FluentMutator]
                    internal void SetUnderline(bool underline, string? reason = null) { Underline = underline; Style = underline ? "single" : "none"; }

                    [FluentMutator]
                    internal void SetUnderline(Line line) { Underline = true; Style = line.ToString(); }
                }

                public enum Line { Single, Double }

                public static class Usage {
                    public static object[] Run() {
                        Item on = new Item().Enabled();
                        Item off = new Item().Enabled().Enabled(false);
                        return new object[] { on.Enabled, on.Reason, off.Enabled, off.Reason, new Item().Enabled(true, "why").Reason,
                            new Item().Underline().Style, new Item().Underline(false).Style, new Item().Underline(Line.Double).Style };
                    }
                }
            }
            """;

        (Compilation compilation, ImmutableArray<Diagnostic> diagnostics) = Run(library);
        Assert.Empty(diagnostics);

        // Enabled() and Enabled(false) both go through SetEnabled, which records the reason the property method would skip.
        // Beside an enum overload, Underline() is still the switch.
        Assert.Equal(new object[] { true, "mutator", false, "mutator", "why", "single", "none", "Double" }, Execute(compilation));
    }

    [Fact]
    public void ExactlyOneOverloadAnswersTheArgumentlessBoolCall() {
        const string library = """
            using PowerForge.Fluent;

            namespace Sample {
                public enum Mode { Normal, Wavy }

                public class Layout {
                    public string Text { get; private set; } = "";

                    [FluentMutator]
                    public void SetWrap(bool wrap, Mode mode = Mode.Normal) { Text = wrap + "/" + mode; }

                    [FluentMutator]
                    public void SetWrap(bool wrap, bool force = false) { Text = wrap + "/force"; }
                }

                [Fluent]
                public sealed class Item {
                    [FluentInline] public Layout Layout { get; } = new Layout();

                    public string Text { get; private set; } = "";
                    public bool Enabled { get; set; }

                    [FluentMutator]
                    internal void SetUnderline(bool value, Mode mode = Mode.Normal) { Text = "bool " + value + "/" + mode; }

                    [FluentMutator]
                    internal void SetUnderline(Mode mode = Mode.Normal) { Text = "mode " + mode; }

                    [FluentMutator]
                    internal void SetEnabled(bool enabled, Mode mode = Mode.Normal) { Enabled = enabled; Text = "enabled " + mode; }

                    [FluentMutator]
                    internal void SetEnabled(bool enabled, bool force) { Enabled = enabled; Text = "forced"; }
                }

                public static class Usage {
                    public static object[] Run() => new object[] {
                        new Item().Wrap(true, Mode.Wavy).Layout.Text, new Item().Wrap(true, true).Layout.Text,
                        new Item().Underline().Text, new Item().Underline(false).Text, new Item().Underline(Mode.Wavy).Text,
                        new Item().Enabled().Text, new Item().Enabled(false, true).Text };
                }
            }
            """;

        (Compilation compilation, ImmutableArray<Diagnostic> diagnostics) = Run(library);
        Assert.Empty(diagnostics);

        // The two inline Wrap overloads tie on Wrap(), so neither claims it; SetUnderline(Mode) answers Underline() through its
        // default; SetEnabled(bool, bool) needs force, so SetEnabled(bool, Mode) keeps Enabled().
        Assert.Equal(new object[] { "True/Wavy", "True/force", "mode Normal", "bool False/Normal", "mode Wavy", "enabled Normal", "forced" }, Execute(compilation));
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
    public void AGenericMutatorLeavesThePropertyMethodForNullAndArgumentlessCalls() {
        const string library = """
            using PowerForge.Fluent;

            namespace Sample {
                [Fluent]
                public sealed class Cell {
                    public int? Width { get; set; }
                    public bool Enabled { get; set; }
                    public int Unit { get; private set; }

                    [FluentMutator]
                    internal void SetWidth<T>(T value, int unit = 1) { Unit = unit; }

                    [FluentMutator]
                    internal void SetEnabled<T>(T value, int marker = 1) { Unit = marker; }
                }

                public static class Usage {
                    public static object[] Run() {
                        Cell cell = new Cell().Width(5).Width(null).Enabled();
                        return new object[] { cell.Width ?? (object)"none", cell.Enabled, new Cell().Width(5, 2).Unit };
                    }
                }
            }
            """;

        (Compilation compilation, ImmutableArray<Diagnostic> diagnostics) = Run(library);
        Assert.Empty(diagnostics);

        // Width(null) can't infer T and Enabled() has no argument to infer it from, so the property methods stay for them.
        Assert.Equal(new object[] { "none", true, 2 }, Execute(compilation));
    }

    [Fact]
    public void ASealedOverrideOfAnInlinePropertyKeepsItsOwnPreset() {
        const string library = """
            using PowerForge.Fluent;

            namespace Sample {
                public class Layout {
                    public int Width { get; private set; }

                    [FluentMutator]
                    public void SetWidth(int width) { Width = width; }
                }

                public static class Layouts {
                    public static Layout Compact { get { Layout layout = new Layout(); layout.SetWidth(10); return layout; } }
                }

                [Fluent]
                public abstract class Shape {
                    [FluentInline] public virtual Layout Layout { get; set; } = new Layout();
                }

                public sealed class Box : Shape {
                    [FluentPreset("Compact", typeof(Layouts), nameof(Layouts.Compact))]
                    public override Layout Layout { get; set; } = new Layout();
                }

                public static class Usage {
                    public static object[] Run() => new object[] { new Box().Compact().Layout.Width };
                }
            }
            """;

        (Compilation compilation, ImmutableArray<Diagnostic> diagnostics) = Run(library);
        Assert.Empty(diagnostics);

        // Shape generates the inline Width but not Box's Compact().
        Assert.Equal(new object[] { 10 }, Execute(compilation));
    }

    [Fact]
    public void ABaseMutatorFromAReferencedAssemblyInTheSameNamespaceTakesTheOneArgumentCall() {
        const string baseLibrary = """
            using PowerForge.Fluent;

            namespace Sample {
                [Fluent]
                public abstract class Shape {
                    public bool Flagged { get; private set; }

                    [FluentMutator]
                    public void SetWidth(int width, bool flag = true) { Flagged = flag; }
                }
            }
            """;
        (Compilation baseCompilation, ImmutableArray<Diagnostic> baseDiagnostics) = Run(baseLibrary);
        Assert.Empty(baseDiagnostics);
        using MemoryStream image = new MemoryStream();
        Assert.True(baseCompilation.Emit(image).Success);

        const string library = """
            namespace Sample {
                public class Box : Shape {
                    public int Width { get; set; }
                }

                public static class Usage {
                    public static object[] Run() => new object[] { new Box().Width(4).Flagged };
                }
            }
            """;
        (Compilation compilation, ImmutableArray<Diagnostic> diagnostics) = TestCompiler.Run(library, LanguageVersion.Latest, null,
            new[] { MetadataReference.CreateFromImage(image.ToArray()) }, new FluentGenerator());
        Assert.Empty(diagnostics);

        // Sample in the referenced assembly is the namespace Usage is in, so Width(4) goes to the base's mutator.
        System.Reflection.Assembly referenced = System.Reflection.Assembly.Load(image.ToArray());
        ResolveEventHandler resolve = (_, args) => args.Name == referenced.FullName ? referenced : null;
        AppDomain.CurrentDomain.AssemblyResolve += resolve;
        try {
            Assert.Equal(new object[] { true }, Execute(compilation));
        } finally {
            AppDomain.CurrentDomain.AssemblyResolve -= resolve;
        }
    }

    private static (Compilation Compilation, ImmutableArray<Diagnostic> Diagnostics) Run(string source) =>
        TestCompiler.Run(source, LanguageVersion.Latest, null, new FluentGenerator());

    private static object[] Execute(Compilation compilation) => (object[])TestCompiler.Load(compilation).GetType("Sample.Usage")!.GetMethod("Run")!.Invoke(null, null)!;
}
