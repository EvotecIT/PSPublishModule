using System.Text.Json;
using Xunit;

namespace PowerForge.Tests;

internal static class PowerShellCompilationSourceMapAssert
{
    /// <summary>
    /// Verifies every mapped method names its own declaration and every mapped statement
    /// directly follows the #line directive for its authored line.
    /// </summary>
    internal static void PointsToEmittedCode(string generatedSourcePath, JsonDocument map)
    {
        foreach (var method in map.RootElement.GetProperty("methods").EnumerateArray())
        {
            var lines = File.ReadAllLines(Path.Combine(generatedSourcePath, method.GetProperty("generatedFile").GetString()!));
            var methodLine = method.GetProperty("generatedMethodLine").GetInt32();
            Assert.Contains(" " + method.GetProperty("generatedMethod").GetString() + "(", lines[methodLine - 1], StringComparison.Ordinal);
            foreach (var statement in method.GetProperty("statements").EnumerateArray())
            {
                var generatedLine = statement.GetProperty("generatedRange").GetProperty("startLine").GetInt32();
                var sourceLine = statement.GetProperty("sourceRange").GetProperty("startLine").GetInt32();
                Assert.True(generatedLine > methodLine);
                Assert.StartsWith($"#line {sourceLine} ", lines[generatedLine - 2].TrimStart(), StringComparison.Ordinal);
            }
        }
    }
}
