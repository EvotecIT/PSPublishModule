using System.Reflection;
using Microsoft.CodeAnalysis.CSharp;
using PowerForge.Generators.Fluent;
using Xunit;

namespace PowerForge.Generators.Tests;

public sealed class FluentGeneratorPropertyDefaultsTests {
    [Fact]
    public void NullableBooleanPropertiesCanRequireAValueWhileBooleanSwitchesStayOptional() {
        const string library = """
            using PowerForge.Fluent;

            namespace Sample {
                [Fluent]
                public sealed class Viewer {
                    public bool? IsCentered { get; set; }
                    public bool IsVisible { get; set; }
                }

                public static class Usage {
                    public static object?[] Run() => new object?[] {
                        new Viewer().Visible().IsVisible,
                        new Viewer().Centered(true).IsCentered,
                        new Viewer().Centered(false).IsCentered,
                        new Viewer().Centered(true).Centered(null).IsCentered
                    };
                }
            }
            """;

        var (compilation, diagnostics) = TestCompiler.Run(library, LanguageVersion.Latest,
            new Dictionary<string, string> { ["PowerForgeFluentNullableBooleanPropertyDefaults"] = "false" }, new FluentGenerator());
        Assert.Empty(diagnostics);
        Assembly assembly = TestCompiler.Load(compilation);
        MethodInfo setter = assembly.GetType("Sample.ViewerFluent")!.GetMethod("Centered")!;
        Assert.False(setter.GetParameters()[1].HasDefaultValue);
        Assert.Equal(new object?[] { true, true, false, null },
            (object?[])assembly.GetType("Sample.Usage")!.GetMethod("Run")!.Invoke(null, null)!);
    }
}
