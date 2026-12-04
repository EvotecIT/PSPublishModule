using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;

namespace PowerForge;

/// <summary>
/// Keeps a module project's development reference to the PowerForge.ModuleLoader package in step with the
/// PowerForge release that generated its source bootstrapper, so a plain <c>dotnet build</c> puts the matching
/// loader in the project's <c>bin</c> folder and the source PSM1 imports on a fresh checkout or a CI runner.
/// </summary>
internal static class ModuleLoaderPackageReference
{
    internal const string PackageId = "PowerForge.ModuleLoader";

    private static readonly Regex Reference = new(
        "<PackageReference\\b[^>]*\\bInclude\\s*=\\s*(?<quote>[\"'])" + Regex.Escape(PackageId) + "\\k<quote>[^>]*>",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex Comment = new("<!--.*?-->", RegexOptions.Singleline | RegexOptions.CultureInvariant);

    private static readonly Regex VersionAttribute = new(
        "\\bVersion\\s*=\\s*(?<quote>[\"'])(?<version>(?:(?!\\k<quote>).)*)\\k<quote>",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>The package version that carries the loader this PowerForge build embeds.</summary>
    internal static string CurrentVersion
    {
        get
        {
            var informational = typeof(ModuleLoaderPackageReference).Assembly
                .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
            if (!string.IsNullOrWhiteSpace(informational))
            {
                var plus = informational!.IndexOf('+');
                return plus < 0 ? informational : informational.Substring(0, plus);
            }

            var version = typeof(ModuleLoaderPackageReference).Assembly.GetName().Version ?? new Version(0, 0, 0);
            return version.ToString(3);
        }
    }

    /// <summary>
    /// Adds the reference, or updates a literal version, and returns a message describing what happened.
    /// A version set through a property or central package management is left to the project.
    /// </summary>
    internal static string Ensure(string csprojPath, string version)
    {
        var bytes = File.ReadAllBytes(csprojPath);
        var hasBom = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;
        var content = new UTF8Encoding(false).GetString(bytes, hasBom ? 3 : 0, bytes.Length - (hasBom ? 3 : 0));

        var updated = Apply(content, version, UsesCentralPackageVersions(csprojPath), out var message);
        if (!string.Equals(updated, content, StringComparison.Ordinal))
        {
            var encoded = new UTF8Encoding(hasBom).GetPreamble().Concat(new UTF8Encoding(false).GetBytes(updated)).ToArray();
            File.WriteAllBytes(csprojPath, encoded);
        }

        return message.Replace("{project}", csprojPath);
    }

    internal static string Apply(string content, string version, bool centralPackageVersions, out string message)
    {
        // Match against the project with XML comments blanked out, so a commented-out reference is never edited.
        // Blanking keeps every index, so positions found here apply to the original text.
        var active = Comment.Replace(content, comment => new string(' ', comment.Length));
        var existing = Reference.Match(active);
        if (existing.Success)
        {
            var versionMatch = VersionAttribute.Match(content.Substring(existing.Index, existing.Length));
            if (!versionMatch.Success)
            {
                message = $"{PackageId} is referenced by {{project}} without an inline version; keep it at {version} to match the source bootstrapper.";
                return content;
            }

            var current = versionMatch.Groups["version"].Value;
            if (current.IndexOf('$') >= 0)
            {
                message = $"{PackageId} version in {{project}} comes from '{current}'; keep it at {version} to match the source bootstrapper.";
                return content;
            }

            if (string.Equals(current, version, StringComparison.OrdinalIgnoreCase))
            {
                message = $"{PackageId} {version} is already referenced by {{project}}.";
                return content;
            }

            var group = versionMatch.Groups["version"];
            var start = existing.Index + group.Index;
            message = $"Updated {PackageId} in {{project}} from {current} to {version}.";
            return content.Substring(0, start) + version + content.Substring(start + group.Length);
        }

        if (centralPackageVersions)
        {
            message = $"Add <PackageReference Include=\"{PackageId}\" PrivateAssets=\"all\" /> to {{project}} and <PackageVersion Include=\"{PackageId}\" Version=\"{version}\" /> to Directory.Packages.props, so dotnet build puts the module loader in bin.";
            return content;
        }

        var close = active.LastIndexOf("</Project>", StringComparison.OrdinalIgnoreCase);
        if (close < 0)
        {
            message = $"Could not add {PackageId} to {{project}}: the project has no closing </Project> element.";
            return content;
        }

        var newline = content.Contains("\r\n") ? "\r\n" : "\n";
        var block =
            "  <ItemGroup>" + newline +
            "    <!-- Puts the PowerForge module loader in bin, so the source module imports after dotnet build. -->" + newline +
            $"    <PackageReference Include=\"{PackageId}\" Version=\"{version}\" PrivateAssets=\"all\" />" + newline +
            "  </ItemGroup>" + newline;
        var prefix = content.Substring(0, close);
        if (!prefix.EndsWith("\n", StringComparison.Ordinal)) prefix += newline;
        message = $"Added {PackageId} {version} to {{project}}.";
        return prefix + block + content.Substring(close);
    }

    private static bool UsesCentralPackageVersions(string csprojPath)
    {
        // Central management can be switched on in the project, Directory.Build.props, Directory.Packages.props or a
        // file any of them imports. Rather than evaluate MSBuild, treat a project with a Directory.Packages.props above
        // it, or the setting in the project itself, as centrally managed: leaving the reference to its owner only costs
        // a log line, while a versioned reference breaks a centrally managed restore (NU1008).
        if (Regex.IsMatch(Comment.Replace(File.ReadAllText(csprojPath), string.Empty),
                @"<ManagePackageVersionsCentrally\b[^>]*>\s*true\s*<", RegexOptions.IgnoreCase))
            return true;

        for (var directory = Path.GetDirectoryName(Path.GetFullPath(csprojPath)); directory is not null; directory = Path.GetDirectoryName(directory))
        {
            if (File.Exists(Path.Combine(directory, "Directory.Packages.props")))
                return true;
        }

        return false;
    }
}
