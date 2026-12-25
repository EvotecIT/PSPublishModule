using System.Management.Automation.Language;
using System.Security;
using System.Text;
using System.Text.RegularExpressions;

namespace PowerForge;

/// <summary>How the program looks and starts: its icon, version information, console and administrator rights.</summary>
internal static class PowerShellDynamicProgram
{
    private static readonly Regex Information = new(@"<#PSScriptInfo(.*?)#>", RegexOptions.Singleline | RegexOptions.IgnoreCase);
    private static readonly Regex VersionText = new(@"^\d{1,5}(\.\d{1,5}){1,3}(-[0-9A-Za-z.-]+)?$");

    /// <summary>Writes the icon and the manifest, and returns the project properties that go with them.</summary>
    internal static string Properties(PowerShellDynamicBuildOptions options, string workspace, string name)
    {
        var text = PowerShellDynamicCompiler.ReadScript(options.SourcePath);
        // The help is only recognized when it is the first comment.
        var help = Parser.ParseInput(Information.Replace(text, ""), options.SourcePath, out _, out _);
        var about = Information.Match(text).Groups[1].Value;
        string? About(string field) => Regex.Match(about, @"^\s*\." + field + @"[ \t]+(\S.*?)\s*$", RegexOptions.Multiline | RegexOptions.IgnoreCase) is { Success: true } found ? found.Groups[1].Value : null;
        if (options.Version is not null && !IsVersion(options.Version)) throw new InvalidOperationException($"'{options.Version}' is not a version such as 1.2.3.");

        var result = new StringBuilder();
        void Set(string property, string? value) { if (value is not null) result.Append("<").Append(property).Append('>').Append(SecurityElement.Escape(Literal(value))).Append("</").Append(property).Append('>'); }
        Set("OutputType", options.NoConsole ? "WinExe" : "Exe");
        // Windows shows the title as the name of the program, for example in the Task Manager.
        Set("AssemblyTitle", name);
        Set("Product", name);
        Set("Description", Line(help.GetHelpContent()?.Synopsis));
        Set("Version", options.Version ?? (About("VERSION") is { } version && IsVersion(version) ? version : null));
        Set("Company", About("COMPANYNAME") ?? About("AUTHOR") ?? name);
        Set("Copyright", About("COPYRIGHT"));
        Set("IncludeSourceRevisionInInformationalVersion", "false");
        if (options.NoConsole) result.Append("<DefineConstants>$(DefineConstants);WINDOWLESS</DefineConstants>");
        if (options.Icon is not null)
        {
            File.WriteAllBytes(Path.Combine(workspace, "Program.ico"), Icon(options.Icon));
            Set("ApplicationIcon", "Program.ico");
        }
        File.WriteAllText(Path.Combine(workspace, "Program.manifest"), Manifest(options.Administrator || NeedsAdministrator(help)));
        Set("ApplicationManifest", "Program.manifest");
        return result.ToString();
    }

    /// <summary>Whether the script itself refuses to run without administrator rights.</summary>
    internal static bool NeedsAdministrator(ScriptBlockAst script) => script.ScriptRequirements?.IsElevationRequired == true;

    private static bool IsVersion(string version) => VersionText.IsMatch(version) && version.Split('-')[0].Split('.').All(static part => int.Parse(part) < 65535);

    private static string? Line(string? text) => text?.Trim() is { Length: > 0 } full ? Regex.Replace(full, @"\s+", " ") : null;

    /// <summary>Keeps MSBuild from reading a value as an expression or a list.</summary>
    private static string Literal(string value) => value.Replace("%", "%25").Replace("$", "%24").Replace("@", "%40").Replace(";", "%3B");

    /// <summary>
    /// Reads an icon file, or makes one from a PNG picture. Windows icons can hold a PNG picture of up to 256 pixels as it is.
    /// </summary>
    private static byte[] Icon(string path)
    {
        var picture = File.ReadAllBytes(path);
        if (picture.Length > 6 && picture[0] == 0 && picture[1] == 0 && picture[2] == 1 && picture[3] == 0) return picture;
        int Size(int at) => picture[at] << 24 | picture[at + 1] << 16 | picture[at + 2] << 8 | picture[at + 3];
        if (picture.Length < 24 || !picture.AsSpan(0, 8).SequenceEqual(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }) || Size(16) != Size(20) || Size(16) is < 16 or > 256)
            throw new InvalidOperationException($"The icon '{path}' must be an .ico file, or a square .png picture of 16 to 256 pixels.");
        using var result = new MemoryStream();
        using var writer = new BinaryWriter(result);
        writer.Write(new byte[] { 0, 0, 1, 0, 1, 0, (byte)Size(16), (byte)Size(16), 0, 0, 1, 0, 32, 0 });
        writer.Write(picture.Length);
        writer.Write(22);
        writer.Write(picture);
        return result.ToArray();
    }

    /// <summary>What powershell.exe and pwsh.exe declare. Without it, Windows PowerShell sees Windows as version 6.2.</summary>
    private static string Manifest(bool administrator) => $$"""
        <?xml version="1.0" encoding="utf-8" standalone="yes"?>
        <assembly xmlns="urn:schemas-microsoft-com:asm.v1" manifestVersion="1.0">
          <trustInfo xmlns="urn:schemas-microsoft-com:asm.v3">
            <security>
              <requestedPrivileges>
                <requestedExecutionLevel level="{{(administrator ? "requireAdministrator" : "asInvoker")}}" uiAccess="false" />
              </requestedPrivileges>
            </security>
          </trustInfo>
          <compatibility xmlns="urn:schemas-microsoft-com:compatibility.v1">
            <application>
              <supportedOS Id="{35138b9a-5d96-4fbd-8e2d-a2440225f93a}" />
              <supportedOS Id="{4a2f28e3-53b9-4441-ba9c-d69d4a4a6e38}" />
              <supportedOS Id="{1f676c76-80e1-4239-95bb-83d0f6d0da78}" />
              <supportedOS Id="{8e0f7a12-bfb3-4fe8-b9a5-48fd50a15a9a}" />
            </application>
          </compatibility>
          <application xmlns="urn:schemas-microsoft-com:asm.v3">
            <windowsSettings>
              <longPathAware xmlns="http://schemas.microsoft.com/SMI/2016/WindowsSettings">true</longPathAware>
            </windowsSettings>
          </application>
        </assembly>
        """;
}
