using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace PowerForge;

/// <summary>Writes the component list and license texts of the packages built into a published program.</summary>
internal static class DotNetPublishComponents
{
    private static readonly Regex LicenseFileName =
        new("^(licen[cs]e|copying|notice|third-?party-?notices)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    // Reference assemblies and build tools are restored too, but no part of them reaches the output.
    private static readonly string[] PublishedAssetGroups = { "runtime", "native", "runtimeTargets", "resource" };

    private sealed class Package
    {
        internal string Id = string.Empty;
        internal string Version = string.Empty;
        internal string Folder = string.Empty;
        internal string? LicenseExpression;
        internal string? LicenseFile;
        internal string? LicenseUrl;
        internal string? ProjectUrl;
        internal string Copyright = string.Empty;
        internal string? Sha512;
    }

    internal static void Write(
        DotNetPublishComponentOptions options,
        string projectRoot,
        string assetsFile,
        string framework,
        string runtime,
        DotNetPublishStyle style,
        string programName,
        string? programVersion,
        string outputDirectory)
    {
        if (!File.Exists(assetsFile))
            throw new InvalidOperationException($"Publish.Components needs the restore result, which is missing: {assetsFile}");

        using JsonDocument assets = JsonDocument.Parse(File.ReadAllText(assetsFile));
        JsonProperty restored = FindFramework(assets.RootElement, framework, assetsFile);
        JsonElement target = FindTarget(assets.RootElement, framework, restored.Name, runtime, assetsFile);
        Package[] packages = ReadPackages(assets.RootElement, target, restored.Value, runtime, style);
        string[] projects = target.EnumerateObject()
            .Where(item => TypeOf(item.Value) == "project")
            .Select(item => item.Name)
            .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        if (!string.IsNullOrWhiteSpace(options.LicensesPath))
            WriteLicenses(options, projectRoot, packages, ResolveOutputPath(outputDirectory, options.LicensesPath!));
        if (!string.IsNullOrWhiteSpace(options.ComponentListPath))
            WriteComponentList(ResolveOutputPath(outputDirectory, options.ComponentListPath!), packages, projects, programName, programVersion, runtime);
    }

    private static JsonProperty FindFramework(JsonElement assets, string framework, string assetsFile)
    {
        JsonProperty[] frameworks = assets.GetProperty("project").GetProperty("frameworks").EnumerateObject().ToArray();
        // Some SDKs name net10.0-windows with its default platform version, net10.0-windows7.0.
        var withPlatformVersion = new Regex("^" + Regex.Escape(framework) + "[0-9.]+$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        bool hasPlatform = framework.IndexOf('-') >= 0;
        var rules = new Func<JsonProperty, bool>[]
        {
            item => item.Name.Equals(framework, StringComparison.OrdinalIgnoreCase),
            item => item.Value.TryGetProperty("targetAlias", out JsonElement alias) &&
                    string.Equals(alias.GetString(), framework, StringComparison.OrdinalIgnoreCase),
            item => hasPlatform && withPlatformVersion.IsMatch(item.Name),
            _ => frameworks.Length == 1
        };
        foreach (Func<JsonProperty, bool> rule in rules)
        {
            JsonProperty[] matches = frameworks.Where(rule).ToArray();
            if (matches.Length == 1) return matches[0];
        }

        throw new InvalidOperationException($"The restore result has no single framework entry for {framework}: {assetsFile}");
    }

    private static JsonElement FindTarget(JsonElement assets, string framework, string restoredName, string runtime, string assetsFile)
    {
        // The restore names targets by alias (net10.0/win-x64) or by full name (.NETCoreApp,Version=v10.0/win-x64).
        JsonProperty[] candidates = assets.GetProperty("targets").EnumerateObject()
            .Where(item => item.Name.EndsWith("/" + runtime, StringComparison.OrdinalIgnoreCase))
            .ToArray();
        JsonProperty[] exact = candidates
            .Where(item => item.Name.Equals(framework + "/" + runtime, StringComparison.OrdinalIgnoreCase) ||
                           item.Name.Equals(restoredName + "/" + runtime, StringComparison.OrdinalIgnoreCase))
            .ToArray();
        if (exact.Length == 1) return exact[0].Value;
        if (exact.Length == 0 && candidates.Length == 1) return candidates[0].Value;
        throw new InvalidOperationException($"The restore result has no single entry for {framework}/{runtime}: {assetsFile}");
    }

    private static Package[] ReadPackages(
        JsonElement assets,
        JsonElement target,
        JsonElement framework,
        string runtime,
        DotNetPublishStyle style)
    {
        string[] folders = assets.GetProperty("packageFolders").EnumerateObject().Select(item => item.Name).ToArray();
        var paths = new List<string>();
        foreach (JsonProperty item in target.EnumerateObject())
        {
            if (TypeOf(item.Value) == "package" && PublishedAssetGroups.Any(group => HasFiles(item.Value, group)))
                paths.Add(assets.GetProperty("libraries").GetProperty(item.Name).GetProperty("path").GetString()!);
        }

        paths.AddRange(ReadRuntimePacks(target, framework, runtime, style));
        return paths
            .Select(path => ReadPackage(folders, path))
            .OrderBy(package => package.Id, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    /// <summary>Returns the packs that hold the .NET runtime which a self-contained program carries.</summary>
    private static IEnumerable<string> ReadRuntimePacks(JsonElement target, JsonElement framework, string runtime, DotNetPublishStyle style)
    {
        if (style == DotNetPublishStyle.FrameworkDependent) yield break;

        JsonElement[] downloads = framework.TryGetProperty("downloadDependencies", out JsonElement list)
            ? list.EnumerateArray().ToArray()
            : Array.Empty<JsonElement>();
        var references = new List<string>();
        if (framework.TryGetProperty("frameworkReferences", out JsonElement own))
            references.AddRange(own.EnumerateObject().Select(item => item.Name));
        // A referenced project or package can bring its own framework, such as WPF.
        foreach (JsonProperty library in target.EnumerateObject())
        {
            if (library.Value.TryGetProperty("frameworkReferences", out JsonElement brought))
                references.AddRange(brought.EnumerateArray().Select(item => item.GetString()!));
        }

        // WPF and Windows Forms are separate references to the one desktop pack.
        IEnumerable<string> wanted = references
            .Select(name => name.StartsWith("Microsoft.WindowsDesktop.App", StringComparison.OrdinalIgnoreCase)
                ? "Microsoft.WindowsDesktop.App"
                : name)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(name => name + ".Runtime." + runtime);
        if (style is DotNetPublishStyle.AotSpeed or DotNetPublishStyle.AotSize)
        {
            // Only the base runtime has a pack of its own for native programs.
            wanted = wanted
                .Where(name => !name.StartsWith("Microsoft.NETCore.App.", StringComparison.OrdinalIgnoreCase))
                .Prepend("Microsoft.NETCore.App.Runtime.NativeAOT." + runtime);
        }

        foreach (string name in wanted)
        {
            JsonElement[] matches = downloads
                .Where(item => string.Equals(item.GetProperty("name").GetString(), name, StringComparison.OrdinalIgnoreCase))
                .ToArray();
            if (matches.Length != 1)
                throw new InvalidOperationException(
                    $"The restore result does not name the runtime pack {name}. Restore with the same runtime and publish properties.");
            string version = matches[0].GetProperty("version").GetString()!.Trim('[', ']', '(', ')').Split(',')[0].Trim();
            yield return (name + "/" + version).ToLowerInvariant();
        }
    }

    private static Package ReadPackage(IEnumerable<string> folders, string path)
    {
        string? folder = folders.Select(root => Path.Combine(root, path)).FirstOrDefault(Directory.Exists);
        string? nuspec = folder is null ? null : Directory.EnumerateFiles(folder, "*.nuspec").FirstOrDefault();
        if (nuspec is null)
            throw new InvalidOperationException($"The restored package '{path}' is missing from the package folders.");

        XElement metadata = XDocument.Load(nuspec).Root!.Elements().First(element => element.Name.LocalName == "metadata");
        XElement? Field(string name) => metadata.Elements().FirstOrDefault(element => element.Name.LocalName == name);
        string? Text(string name) => Field(name)?.Value.Trim() is { Length: > 0 } value ? value : null;

        string? hashFile = Directory.EnumerateFiles(folder!, "*.nupkg.sha512").FirstOrDefault();
        return new Package
        {
            Id = Text("id")!,
            Version = Text("version")!,
            Folder = folder!,
            LicenseExpression = (string?)Field("license")?.Attribute("type") == "expression" ? Text("license") : null,
            LicenseFile = (string?)Field("license")?.Attribute("type") == "file" ? Text("license") : null,
            LicenseUrl = Text("licenseUrl"),
            ProjectUrl = Text("projectUrl"),
            Copyright = Text("copyright") ?? "Copyright (c) " + Text("authors"),
            Sha512 = hashFile is null
                ? null
                : BitConverter.ToString(Convert.FromBase64String(File.ReadAllText(hashFile).Trim())).Replace("-", string.Empty).ToLowerInvariant()
        };
    }

    private static void WriteLicenses(DotNetPublishComponentOptions options, string projectRoot, Package[] packages, string destination)
    {
        var texts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (KeyValuePair<string, string> text in options.LicenseTexts ?? new Dictionary<string, string>())
            texts[text.Key.Trim()] = DotNetPublishPaths.ResolvePath(projectRoot, text.Value);

        var summary = new StringBuilder("# Packages in this program\n\n");
        foreach (Package package in packages)
        {
            string folder = Directory.CreateDirectory(Path.Combine(destination, package.Id)).FullName;
            string[] files = Directory.EnumerateFiles(package.Folder)
                .Where(file => LicenseFileName.IsMatch(Path.GetFileName(file)))
                .ToArray();
            foreach (string file in files)
                File.Copy(file, Path.Combine(folder, Path.GetFileName(file)), overwrite: true);

            bool hasLicense = files.Any(IsLicenseText);
            if (package.LicenseFile is { } declared && IsInsideOutput(declared))
            {
                string source = ResolveOutputPath(package.Folder, declared);
                if (File.Exists(source))
                {
                    string copy = ResolveOutputPath(folder, declared);
                    Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
                    File.Copy(source, copy, overwrite: true);
                    hasLicense = true;
                }
            }

            if (texts.TryGetValue(package.Id, out string? packageText))
                File.Copy(packageText, Path.Combine(folder, "LICENSE.txt"), overwrite: true);
            else if (!hasLicense)
            {
                if (package.LicenseExpression is null || !texts.TryGetValue(package.LicenseExpression, out string? shared))
                    throw new InvalidOperationException(
                        $"Package '{package.Id}' {package.Version} contains no license text " +
                        $"({package.LicenseExpression ?? package.LicenseUrl ?? "no license named"}). " +
                        "Add the text to Publish.Components.LicenseTexts under the package ID or its license expression.");
                File.WriteAllText(
                    Path.Combine(folder, "LICENSE.txt"),
                    package.Copyright + "\n\n" + File.ReadAllText(shared),
                    new UTF8Encoding(false));
            }

            summary.Append("- ").Append(package.Id).Append(' ').Append(package.Version)
                .Append(" (").Append(package.LicenseExpression ?? "see its license file").Append("), ")
                .Append(package.ProjectUrl ?? "https://www.nuget.org/packages/" + package.Id).Append('\n');
        }

        Directory.CreateDirectory(destination);
        File.WriteAllText(Path.Combine(destination, "PACKAGES.md"), summary.ToString(), new UTF8Encoding(false));
    }

    // A notices file alone names other people's work, not the terms of the package itself.
    private static bool IsLicenseText(string file)
        => Path.GetFileName(file).StartsWith("licen", StringComparison.OrdinalIgnoreCase) ||
           Path.GetFileName(file).StartsWith("copying", StringComparison.OrdinalIgnoreCase);

    private static void WriteComponentList(
        string path,
        Package[] packages,
        string[] projects,
        string programName,
        string? programVersion,
        string runtime)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using FileStream stream = File.Create(path);
        using var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true });
        writer.WriteStartObject();
        writer.WriteString("bomFormat", "CycloneDX");
        writer.WriteString("specVersion", "1.6");
        writer.WriteNumber("version", 1);
        writer.WriteStartObject("metadata");
        writer.WriteStartObject("component");
        writer.WriteString("type", "application");
        writer.WriteString("name", programName);
        if (!string.IsNullOrWhiteSpace(programVersion)) writer.WriteString("version", programVersion);
        writer.WriteStartArray("properties");
        writer.WriteStartObject();
        writer.WriteString("name", "powerforge:runtime");
        writer.WriteString("value", runtime);
        writer.WriteEndObject();
        writer.WriteEndArray();
        writer.WriteEndObject();
        writer.WriteEndObject();

        writer.WriteStartArray("components");
        foreach (string project in projects)
        {
            string[] identity = project.Split('/');
            writer.WriteStartObject();
            writer.WriteString("type", "library");
            writer.WriteString("name", identity[0]);
            if (identity.Length > 1) writer.WriteString("version", identity[1]);
            writer.WriteEndObject();
        }
        foreach (Package package in packages) WritePackage(writer, package);
        writer.WriteEndArray();
        writer.WriteEndObject();
    }

    private static void WritePackage(Utf8JsonWriter writer, Package package)
    {
        writer.WriteStartObject();
        writer.WriteString("type", "library");
        writer.WriteString("name", package.Id);
        writer.WriteString("version", package.Version);
        if (package.Sha512 is not null)
        {
            writer.WriteStartArray("hashes");
            writer.WriteStartObject();
            writer.WriteString("alg", "SHA-512");
            writer.WriteString("content", package.Sha512);
            writer.WriteEndObject();
            writer.WriteEndArray();
        }
        if (package.LicenseExpression is not null)
        {
            writer.WriteStartArray("licenses");
            writer.WriteStartObject();
            writer.WriteString("expression", package.LicenseExpression);
            writer.WriteEndObject();
            writer.WriteEndArray();
        }
        writer.WriteString("purl",
            "pkg:nuget/" + Uri.EscapeDataString(package.Id) + "@" + Uri.EscapeDataString(package.Version));
        writer.WriteEndObject();
    }

    /// <summary>Checks that a relative path stays inside the folder it is resolved against.</summary>
    internal static bool IsInsideOutput(string path)
        => !Path.IsPathRooted(path.Trim()) &&
           !path.Split('/', '\\').Any(part => part.Trim() is ".." or "." or "");

    private static string ResolveOutputPath(string outputDirectory, string path)
        => Path.GetFullPath(Path.Combine(outputDirectory, path.Trim().Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar)));

    private static string? TypeOf(JsonElement library)
        => library.TryGetProperty("type", out JsonElement type) ? type.GetString() : null;

    private static bool HasFiles(JsonElement library, string group)
        => library.TryGetProperty(group, out JsonElement files) &&
           files.EnumerateObject().Any(file => !file.Name.EndsWith("_._", StringComparison.Ordinal));
}
