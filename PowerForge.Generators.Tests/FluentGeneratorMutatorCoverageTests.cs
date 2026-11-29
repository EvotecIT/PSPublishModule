using System.Reflection;
using Microsoft.CodeAnalysis;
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

                [Fluent] public abstract class AbstractBoard {
                    [FluentInline] public Layout Layout { get; } = new Layout();
                }
            }

            namespace Sample {
                [Fluent] public class Intermediate : Shared.Base { }
                [Fluent] public sealed class Widget : Intermediate { }
                [Fluent] public class BoardIntermediate : Shared.Board { }
                [Fluent] public sealed class PlainPanel : BoardIntermediate { }
                [Fluent] public sealed class Panel : BoardIntermediate {
                    public override AdvancedLayout Layout { get; } = new AdvancedLayout();
                    public int Depth { get; set; }
                }

                public sealed class AdvancedLayout : Shared.Layout {
                    internal new void SetDepth(int panel) { Depth = -panel; }
                }

                [Fluent] public sealed class AbstractPanel : Shared.AbstractBoard { }

                public static class Usage {
                    public static object[] Run() {
                        var panel = new Panel().Depth(4);
                        var abstractPanel = new AbstractPanel().Size(6).Depth(7);
                        var plainPanel = new PlainPanel().Size(8).Depth(9);
                        return new object[] { new Widget().Depth(3).Depth, panel.Layout.Depth, panel.Depth,
                            abstractPanel.Layout.Size, abstractPanel.Layout.Depth, plainPanel.Layout.Size, plainPanel.Layout.Depth };
                    }
                }
            }
            """, 3, 4, 0, 6, 7, 8, 9);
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
                    public bool? Ready { get; set; }
                    public bool? Tagged { get; set; }
                    [FluentInline] public virtual ButtonSettings Settings { get; } = new ButtonSettings();
                    public string Log = "";
                    [FluentMutator] internal void SetMode(string mode = "generated") { Log += mode; }
                    [FluentMutator] internal void SetDepth(int depth = 3) { Log += depth; }
                }

                public class SpecialButton : Button { public SpecialButton() : base(0) { } }
                public class OtherTag : Button, ITagged<Button> { public OtherTag() : base(0) { } }
                public class LimitedButton : Button {
                    public LimitedButton(int id) : base(id) { }
                    public override AdvancedButtonSettings Settings { get; } = new AdvancedButtonSettings();
                }
                public sealed class ConstructibleLeaf : LimitedButton { public ConstructibleLeaf() : base(0) { } }
                public sealed class LimitedLeaf : LimitedButton { public LimitedLeaf(int id) : base(id) { } }
                public class ButtonSettings { public bool? Highlighted { get; set; } }
                public sealed class AdvancedButtonSettings : ButtonSettings {
                    public new string Highlighted { get; set; } = "hidden";
                }

                [Fluent]
                public sealed class Switch : Control { public bool? Visible { get; set; } }

                [Fluent]
                public sealed class Model<T> {
                    public bool? Visible { get; set; }
                }

                public static class ControlExtensions {
                    public static T Visible<T>(this T target, string mode = "optional") where T : Control => target;
                    public static T Enabled<T>(this T target, string mode = "optional") where T : Control, new() => target;
                    public static T Ready<T>(this T target, string mode = "optional") where T : Button, new() => target;
                    public static T Highlighted<T>(this T target, string mode = "optional") where T : Control, new() => target;
                    public static T Tagged<T>(this T target, string mode = "optional") where T : Button, ITagged<T> => target;
                    public static T Mode<T>(this T target, bool mode = true) where T : Control => target;
                    public static T Depth<T>(this T target, string mode = "optional") where T : Button, new() => target;
                    public static Model<T> Visible<T>(this Model<T> target, string mode = "optional") where T : struct => target;
                }

                public static class Usage {
                    public static object[] Run() {
                        var button = new Button(1).Visible().Enabled().Ready().Mode().Mode("explicit").Depth();
                        SpecialButton special = new SpecialButton().Enabled().Ready().Depth().Highlighted();
                        LimitedButton limited = new LimitedButton(1).Enabled().Ready().Depth().Highlighted();
                        ConstructibleLeaf constructibleLeaf = new ConstructibleLeaf().Enabled().Ready().Depth();
                        LimitedLeaf limitedLeaf = new LimitedLeaf(1).Enabled().Ready().Depth();
                        return new object[] { button.Visible == null, button.Enabled == true, button.Ready == true, button.Log,
                            new SpecialButton().Visible().Visible == null, new OtherTag().Tagged().Tagged == true,
                            new Switch().Visible().Visible == true, new Model<int>().Visible().Visible == null,
                            special.Enabled == null, special.Ready == null, special.Log,
                            limited.Enabled == true, limited.Ready == true, limited.Log,
                            special.Settings.Highlighted == null, ((ButtonSettings)limited.Settings).Highlighted == true,
                            limited.Settings.Highlighted,
                            constructibleLeaf.Enabled == null, constructibleLeaf.Ready == null, constructibleLeaf.Log,
                            limitedLeaf.Enabled == true, limitedLeaf.Ready == true, limitedLeaf.Log };
                    }
                }
            }
            """, true, true, true, "explicit3", true, true, true, true, true, true, "", true, true, "3", true, true, "hidden",
            true, true, "", true, true, "3");
    }

    [Fact]
    public void ReferencedSetterDoesNotCountAsAnInheritedInlineMutator() {
        var (reference, referenceDiagnostics) = TestCompiler.Run("""
            using PowerForge.Fluent;

            namespace Shared {
                public sealed class Layout {
                    public int Depth;
                    [FluentMutator] public void SetDepth(int depth) { Depth = depth; }
                }

                public abstract class Stage {
                    [FluentInline] public virtual Layout Layout { get; } = new Layout();
                }

                [Fluent] public class Board : Stage {
                    public override Layout Layout { get; } = new Layout();
                    public int Depth { get; set; }
                }
            }
            """, LanguageVersion.Latest, null, new FluentGenerator());
        Assert.Empty(referenceDiagnostics);
        using var image = new MemoryStream();
        Assert.True(reference.Emit(image).Success);
        byte[] bytes = image.ToArray();
        var (compilation, diagnostics) = TestCompiler.Run("""
            using PowerForge.Fluent;

            namespace Sample {
                [Fluent] public sealed class Panel : Shared.Board {
                    public new int Depth { get; set; }
                }

                public static class Usage {
                    public static object[] Run() {
                        var panel = new Panel().Depth(4);
                        return new object[] { panel.Depth, panel.Layout.Depth };
                    }
                }
            }
            """, LanguageVersion.Latest, null, new[] { MetadataReference.CreateFromImage(bytes) }, new FluentGenerator());
        Assert.Empty(diagnostics);
        Assembly referenced = Assembly.Load(bytes);
        ResolveEventHandler resolve = (_, args) => args.Name == referenced.FullName ? referenced : null;
        AppDomain.CurrentDomain.AssemblyResolve += resolve;
        try {
            AssertUsage(compilation, 4, 0);
        } finally {
            AppDomain.CurrentDomain.AssemblyResolve -= resolve;
        }
    }

    private static void AssertUsage(string source, params object[] expected) {
        var (compilation, diagnostics) = TestCompiler.Run(source, LanguageVersion.Latest, null, new FluentGenerator());
        Assert.Empty(diagnostics);
        AssertUsage(compilation, expected);
    }

    private static void AssertUsage(Compilation compilation, params object[] expected) {
        var usage = TestCompiler.Load(compilation).GetType("Sample.Usage")!.GetMethod("Run")!;
        Assert.Equal(expected, (object[])usage.Invoke(null, null)!);
    }
}
