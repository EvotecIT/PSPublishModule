using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using PowerForge.Generators.Fluent;
using PowerForge.Generators.Vocabulary;
using Xunit;

namespace PowerForge.Generators.Tests;

/// <summary>
/// Generated code compiles for a library targeting netstandard2.0: only the netstandard2.0 reference assembly is
/// referenced, so an API that exists only in newer runtimes fails here even when the rest of the suite passes.
/// </summary>
public sealed class FluentGeneratorNetStandardTests {
    [Theory]
    [InlineData(LanguageVersion.Latest)]
    [InlineData(LanguageVersion.CSharp7_3)]
    public void EveryGeneratedShapeCompilesAgainstNetStandard20(LanguageVersion version) {
        const string library = """
            using System;
            using System.Collections.Generic;
            using System.Linq;
            using PowerForge.Fluent;

            namespace Sample {
                public enum Border { None, Thin }

                [Fluent]
                public class Comment {
                    public bool Resolved { get; private set; }
                    public string Zones { get; private set; } = "";
                    public bool? Read { get; set; }
                    public bool IsDraft { get; set; }
                    public string Title { get; set; } = "";
                    public Action<string> Progress { get; set; } = _ => { };
                    [Fluent("FormatLabels")]
                    public Func<int, string> LabelFormatter { get; set; } = value => value.ToString();
                    public ICollection<string> Tags { get; } = new List<string>();
                    public IList<string> Snapshot => _kept.ToList();
                    private readonly List<string> _kept = new List<string>();
                    [FluentInline]
                    public Layout Layout { get; } = new Layout();
                    public Layout Copied => _copied.Clone();
                    private readonly Layout _copied = new Layout();
                    public Shape Shape { get; } = new Box();
                    public Options Options { get; set; } = new Options();
                    [FluentPreset("Wide", 200)]
                    public int Width { get; set; }

                    [FluentMutator]
                    internal void SetResolved(bool resolved) { Resolved = resolved; }

                    [FluentMutator]
                    internal Comment SetZones(string left, string center = null, Border border = Border.Thin, decimal? scale = null) {
                        Zones = left + "|" + center + "|" + border + "|" + scale;
                        return this;
                    }
                }

                public sealed class Reply : Comment {
                }

                public sealed class Layout {
                    public int Columns { get; set; }
                    internal Layout Clone() => new Layout { Columns = Columns };
                }

                [Fluent(Copy = "Clone")]
                public sealed class Options {
                    public int Size { get; set; }
                    internal Options Clone() => new Options { Size = Size };
                }

                [Fluent]
                public abstract class Shape {
                    public string Name { get; set; } = "";
                }

                public sealed class Box : Shape {
                }

                [Fluent]
                public readonly struct Cell {
                    private readonly List<string> _log;
                    public Cell(List<string> log) { _log = log; }
                    public IReadOnlyList<string> Log => _log;
                    [FluentMutator] public Cell SetBold(bool bold = true) { _log.Add("bold:" + bold); return this; }
                    [FluentMutator] public void SetBorder(Border border, string color = null) { _log.Add("border:" + border + color); }
                }

                public static class Extraction {
                    [Fluent]
                    public sealed class ExtractOptions {
                        public bool IncludeHidden { get; set; }
                    }
                }

                public static class Usage {
                    public static object[] Run() {
                        Reply reply = new Reply().Resolved().Zones("l", "c").Read().Draft().Title("t").Configure(r => r.Progress = _ => { })
                            .FormatLabels(value => "#" + value).Tag("a").Columns(3).Shape(s => s.Name("box")).Options(o => o.Size(4)).Wide();
                        Cell cell = new Cell(new List<string>()).Bold().Border(Border.Thin, "red").Bold(false);
                        Extraction.ExtractOptions extract = new Extraction.ExtractOptions().IncludeHidden();
                        return new object[] { reply.Resolved, reply.Zones, reply.Read, reply.IsDraft, reply.LabelFormatter(1), reply.Tags.Count, reply.Layout.Columns,
                            reply.Shape.Name, reply.Options.Size, reply.Width, string.Join(";", cell.Log), extract.IncludeHidden };
                    }
                }
            }
            """;

        (Compilation compilation, ImmutableArray<Diagnostic> diagnostics) = TestCompiler.RunNetStandard20(library, version,
            new Dictionary<string, string> { ["PowerForgeVocabulary"] = "ThemeMode;Tone;Icon", ["RootNamespace"] = "Sample" }, new FluentGenerator(), new VocabularyGenerator());

        // The getters that hand out a copy are reported, not configured.
        Assert.Equal(new[] { "PFF015", "PFF015" }, diagnostics.Select(diagnostic => diagnostic.Id));
        SyntaxTree sample = compilation.SyntaxTrees.First();
        Assert.Empty(compilation.GetDiagnostics().Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error
            || (diagnostic.Severity == DiagnosticSeverity.Warning && diagnostic.Location.SourceTree != sample)));
        Assert.Equal("netstandard", Assert.Single(compilation.ReferencedAssemblyNames).Name);

        object[] result = (object[])TestCompiler.Load(compilation).GetType("Sample.Usage")!.GetMethod("Run")!.Invoke(null, null)!;
        Assert.Equal(new object[] { true, "l|c|Thin|", true, true, "#1", 1, 3, "box", 4, 200, "bold:True;border:Thinred;bold:False", true }, result);
    }
}
