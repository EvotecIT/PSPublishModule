using System.Runtime.CompilerServices;
using ConsoleMonster;
using ConsoleMonster.Capabilities;
using ConsoleMonster.Testing;
using PSPublishModule;

namespace PowerForge.Tests;

// Golden output, refreshed with CONSOLEMONSTER_UPDATE_GOLDEN=1 after an intended change.
public sealed class ModuleDocumentationConsoleTests
{
    [Fact]
    public void ModuleDocumentation_AppliesDefaultLanguageAndSystemJsonPreference()
    {
        const string markdown = """
            # Contoso.Tools

            Install with **PowerShellGet** and see [the docs](https://contoso.test/docs).

            ```
            Install-Module -Name Contoso.Tools -Scope CurrentUser # quick start
            ```

            ```json
            {"name":"Contoso.Tools","tags":["build","release"]}
            ```

            | Setting | Default |
            |---------|---------|
            | Scope   | `CurrentUser` |
            """;

        var text = Render(GlyphTier.Full, () => new Renderer(JsonRendererPreference.System, "powershell").ShowContent("README.md", markdown, raw: false));

        GoldenFile.Match(GoldenPath("ModuleDocumentation.txt"), text);
    }

    private static string Render(GlyphTier glyphs, Action write)
    {
        var target = TestTerminal.Target(width: 80, glyphs: glyphs);
        using (Terminal.Use(target))
            write();
        return target.Text;
    }

    private static string GoldenPath(string name, [CallerFilePath] string sourceFile = "")
        => Path.Combine(Path.GetDirectoryName(sourceFile)!, "Golden", "ConsoleMonster", name);
}
