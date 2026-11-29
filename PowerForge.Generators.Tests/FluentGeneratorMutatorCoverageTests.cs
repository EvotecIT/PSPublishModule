using Microsoft.CodeAnalysis.CSharp;
using PowerForge.Generators.Fluent;
using Xunit;

namespace PowerForge.Generators.Tests;

public sealed class FluentGeneratorMutatorCoverageTests {
    [Fact]
    public void SealedTypeExposesMutatorsOnlyEmittedByABaseInAnotherNamespace() {
        AssertUsage("""
            using PowerForge.Fluent;

            namespace Shared {
                public abstract class Stage {
                    public int Depth;
                    [FluentMutator] internal void SetDepth(int depth) { Depth = depth; }
                }

                [Fluent] public class Base : Stage { }

                public class Layout {
                    public int Depth;
                    public int Size { get; set; }
                    [FluentMutator] internal void SetDepth(int panel) { Depth = panel; }
                }

                public abstract class BoardStage {
                    [FluentInline] public virtual Layout Layout { get; } = new Layout();
                }

                [Fluent] public class Board : BoardStage { }
            }

            namespace Sample {
                [Fluent] public class Intermediate : Shared.Base { }
                [Fluent] public sealed class Widget : Intermediate { }
                [Fluent] public class BoardIntermediate : Shared.Board { }
                [Fluent] public sealed class Panel : BoardIntermediate {
                    public override AdvancedLayout Layout { get; } = new AdvancedLayout();
                    public int Depth { get; set; }
                }

                public sealed class AdvancedLayout : Shared.Layout {
                    internal new void SetDepth(int panel) { Depth = -panel; }
                }

                public static class Usage {
                    public static object[] Run() {
                        var panel = new Panel().Depth(4);
                        return new object[] { new Widget().Depth(3).Depth, panel.Layout.Depth, panel.Depth };
                    }
                }
            }
            """, 3, 4, 0);
    }

    [Fact]
    public void OptionalGenericExtensionsSuppressDefaultsOnlyForEligibleReceivers() {
        AssertUsage("""
            using PowerForge.Fluent;

            namespace Sample {
                public abstract class Control { }
                public interface ITagged<T> { }

                [Fluent]
                public class Button : Control {
                    public Button(int id) { }
                    public bool? Visible { get; set; }
                    public bool? Enabled { get; set; }
                    public bool? Tagged { get; set; }
                    public string Log = "";
                    [FluentMutator] internal void SetMode(string mode = "generated") { Log += mode; }
                    [FluentMutator] internal void SetDepth(int depth = 3) { Log += depth; }
                }

                public class SpecialButton : Button { public SpecialButton() : base(0) { } }
                public class OtherTag : Button, ITagged<Button> { public OtherTag() : base(0) { } }

                [Fluent]
                public sealed class Switch : Control { public bool? Visible { get; set; } }

                [Fluent]
                public sealed class Model<T> {
                    public bool? Visible { get; set; }
                }

                public static class ControlExtensions {
                    public static T Visible<T>(this T target, string mode = "optional") where T : Control => target;
                    public static T Enabled<T>(this T target, string mode = "optional") where T : Control, new() => target;
                    public static T Tagged<T>(this T target, string mode = "optional") where T : Button, ITagged<T> => target;
                    public static T Mode<T>(this T target, bool mode = true) where T : Control => target;
                    public static T Depth<T>(this T target, string mode = "optional") where T : Button, new() => target;
                    public static Model<T> Visible<T>(this Model<T> target, string mode = "optional") => target;
                }

                public static class Usage {
                    public static object[] Run() {
                        var button = new Button(1).Visible().Enabled().Mode().Mode("explicit").Depth();
                        SpecialButton special = new SpecialButton().Enabled().Depth();
                        return new object[] { button.Visible == null, button.Enabled == true, button.Log,
                            new SpecialButton().Visible().Visible == null, new OtherTag().Tagged().Tagged == true,
                            new Switch().Visible().Visible == true, new Model<int>().Visible().Visible == null,
                            special.Enabled == null, special.Log };
                    }
                }
            }
            """, true, true, "explicit3", true, true, true, true, true, "");
    }

    private static void AssertUsage(string source, params object[] expected) {
        var (compilation, diagnostics) = TestCompiler.Run(source, LanguageVersion.Latest, null, new FluentGenerator());
        Assert.Empty(diagnostics);
        var usage = TestCompiler.Load(compilation).GetType("Sample.Usage")!.GetMethod("Run")!;
        Assert.Equal(expected, (object[])usage.Invoke(null, null)!);
    }
}
