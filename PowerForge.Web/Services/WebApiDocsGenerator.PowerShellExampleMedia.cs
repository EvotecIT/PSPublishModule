using System.Text.Json;

namespace PowerForge.Web;

/// <summary>Generates API documentation artifacts from XML docs.</summary>
public static partial class WebApiDocsGenerator
{
    private const string PowerShellExampleMediaFileName = "examples.media.json";
    private const long RecommendedPowerShellDemoMaxBytes = 16 * 1024 * 1024;
    private static readonly string[] AnimatedImageExtensions = [".gif", ".svg", ".apng"];
    private static readonly JsonSerializerOptions PowerShellExampleMediaJsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    private sealed class PowerShellExampleMediaFile
    {
        public List<PowerShellExampleMediaItem>? Media { get; set; }
    }

    private sealed class PowerShellExampleMediaItem
    {
        public string? Command { get; set; }
        /// <summary>Example number (from 1) or title. Without it the media follows the command's last example.</summary>
        public JsonElement Example { get; set; }
        public string? Type { get; set; }
        public string? Src { get; set; }
        /// <summary>The same picture for a dark page.</summary>
        public string? SrcDark { get; set; }
        public string? Poster { get; set; }
        public string? Title { get; set; }
        public string? Alt { get; set; }
        public string? Caption { get; set; }
    }

    /// <summary>
    /// Adds the screenshots, recordings and sample reports that a module lists in <c>examples.media.json</c>
    /// beside its examples. Help stays the only source of example code; the file only points at examples.
    /// </summary>
    private static void AppendPowerShellExampleMedia(
        ApiDocModel apiDoc,
        string inputHelpPath,
        string resolvedHelpPath,
        string? manifestPath,
        WebApiDocsOptions options,
        List<string> warnings)
    {
        var commands = apiDoc.Types.Values
            .Where(IsPowerShellCommandType)
            .ToDictionary(static type => type.Name, StringComparer.OrdinalIgnoreCase);
        // Built module copies carry the same file, so an entry counts once. A copy without its media
        // does not use the entry up, and its problem is reported only when no copy works.
        var published = new HashSet<string>(StringComparer.Ordinal);
        var problems = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var placements = new List<(ApiTypeModel Type, int Index, ApiExampleModel Example)>();
        foreach (var file in ResolvePowerShellExampleMediaFiles(inputHelpPath, resolvedHelpPath, manifestPath, options.PowerShellExamplesPath))
        {
            var items = ReadPowerShellExampleMediaFile(file, warnings);
            for (var index = 0; index < items.Count; index++)
            {
                var item = items[index];
                var where = $"API docs PowerShell coverage: {PowerShellExampleMediaFileName} entry {index + 1}";
                // File names can differ only by case, command names cannot.
                var key = string.Join("|", item.Command?.Trim().ToUpperInvariant(), item.Example.ValueKind, item.Example.ToString(), item.Type, item.Src);
                if (published.Contains(key))
                    continue;
                var entryWarnings = new List<string>();
                if (string.IsNullOrWhiteSpace(item.Command) || !commands.TryGetValue(item.Command.Trim(), out var type))
                {
                    problems.TryAdd(key, [$"{where} names the command '{item.Command}', which the help does not contain."]);
                    continue;
                }
                if (!TryFindPowerShellExampleEnd(type, item.Example, out var position))
                {
                    problems.TryAdd(key, [$"{where} points at example '{item.Example}', which {type.Name} does not have."]);
                    continue;
                }

                var media = BuildPowerShellExampleMedia(item, file, options, where, entryWarnings);
                if (media?.Type == "output")
                    position = FindPowerShellExampleOutputPosition(type, position);
                if (media is null)
                {
                    problems.TryAdd(key, entryWarnings);
                    continue;
                }
                published.Add(key);
                problems.Remove(key);
                warnings.AddRange(entryWarnings);
                placements.Add((type, position, new ApiExampleModel
                {
                    Kind = "media",
                    Origin = position > 0 ? type.Examples[position - 1].Origin : null,
                    Media = media
                }));
            }
        }

        warnings.AddRange(problems.Values.SelectMany(static entry => entry));

        // Insert from the end so earlier positions stay valid and entries keep the order of the file.
        foreach (var group in placements.GroupBy(static placement => placement.Type))
        {
            foreach (var position in group.GroupBy(static placement => placement.Index).OrderByDescending(static entries => entries.Key))
                group.Key.Examples.InsertRange(position.Key, position.Select(static placement => placement.Example));
        }
    }

    /// <summary>Lists the media files and what they reference, so a cached build notices a new screenshot.</summary>
    internal static IReadOnlyList<string> DiscoverPowerShellExampleMediaInputs(string helpPath, string? explicitManifestPath, string? examplesPath)
    {
        var resolvedHelp = ResolvePowerShellHelpFile(helpPath, new List<string>());
        if (string.IsNullOrWhiteSpace(resolvedHelp))
            return Array.Empty<string>();

        var moduleName = Path.GetFileNameWithoutExtension(resolvedHelp);
        if (moduleName.EndsWith("-help", StringComparison.OrdinalIgnoreCase)) moduleName = moduleName[..^5];
        if (moduleName.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)) moduleName = moduleName[..^4];
        var manifestPath = ResolvePowerShellModuleManifestPath(resolvedHelp, moduleName, explicitManifestPath);
        var inputs = new List<string>();
        foreach (var file in ResolvePowerShellExampleMediaFiles(helpPath, resolvedHelp, manifestPath, examplesPath))
        {
            inputs.Add(file);
            foreach (var item in ReadPowerShellExampleMediaFile(file, new List<string>()))
            {
                inputs.AddRange(new[] { item.Src, item.SrcDark, item.Poster }
                    .Select(source => TryResolvePowerShellMediaPath(source, file))
                    .OfType<string>()
                    .Where(File.Exists));
            }
        }

        return inputs.Distinct(ApiDocsPathComparer).ToArray();
    }

    private static string[] ResolvePowerShellExampleMediaFiles(
        string inputHelpPath,
        string resolvedHelpPath,
        string? manifestPath,
        string? examplesPath)
    {
        var directories = ResolvePowerShellExampleDirectories(inputHelpPath, resolvedHelpPath, manifestPath).ToList();
        if (!string.IsNullOrWhiteSpace(examplesPath))
        {
            var fullPath = Path.GetFullPath(examplesPath);
            var directory = Directory.Exists(fullPath) ? fullPath : Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrWhiteSpace(directory) && Directory.Exists(directory))
                directories.Add(directory);
        }

        return directories
            .SelectMany(static directory => SafeEnumerateFiles(directory, PowerShellExampleMediaFileName, SearchOption.AllDirectories))
            .Select(Path.GetFullPath)
            .Distinct(ApiDocsPathComparer)
            .OrderBy(static path => path.Count(static ch => ch is '\\' or '/'))
            .ThenBy(static path => path, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static IReadOnlyList<PowerShellExampleMediaItem> ReadPowerShellExampleMediaFile(string file, List<string> warnings)
    {
        try
        {
            var content = JsonSerializer.Deserialize<PowerShellExampleMediaFile>(File.ReadAllText(file), PowerShellExampleMediaJsonOptions);
            return content?.Media?.Where(static item => item is not null).ToArray() ?? Array.Empty<PowerShellExampleMediaItem>();
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            warnings.Add($"API docs PowerShell coverage: {PowerShellExampleMediaFileName} could not be read ({ex.GetType().Name}: {ex.Message})");
            return Array.Empty<PowerShellExampleMediaItem>();
        }
    }

    /// <summary>
    /// Finds where the chosen example ends. Authored examples start at a heading, generated ones at the label
    /// above their code and imported ones at their code.
    /// </summary>
    private static bool TryFindPowerShellExampleEnd(ApiTypeModel type, JsonElement example, out int position)
    {
        position = type.Examples.Count;
        if (example.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)
            return true;

        bool IsKind(int index, string kind) => type.Examples[index].Kind.Equals(kind, StringComparison.OrdinalIgnoreCase);
        var indexes = Enumerable.Range(0, type.Examples.Count).ToArray();
        // Help can title an example without code, and imported or generated ones then follow it.
        var starts = indexes.Where(index => IsKind(index, "heading") ||
            (IsKind(index, "code") && type.Examples[index].Origin == ApiExampleOrigins.ImportedScript) ||
            (IsKind(index, "text") && type.Examples[index].Origin == ApiExampleOrigins.GeneratedFallback)).ToArray();
        if (starts.Length == 0)
            starts = indexes.Where(index => IsKind(index, "code")).ToArray();

        int selected;
        if (example.ValueKind == JsonValueKind.Number)
        {
            if (!example.TryGetInt32(out var number))
                return false;
            selected = number - 1;
        }
        else if (example.ValueKind == JsonValueKind.String)
        {
            var title = NormalizePowerShellExampleTitle(example.GetString());
            selected = Array.FindIndex(starts, start => type.Examples[start].Text.Equals(title, StringComparison.OrdinalIgnoreCase));
        }
        else
        {
            return false;
        }

        if (selected < 0 || selected >= starts.Length)
            return false;
        if (selected + 1 < starts.Length)
            position = starts[selected + 1];
        return true;
    }

    private static ApiExampleMediaModel? BuildPowerShellExampleMedia(
        PowerShellExampleMediaItem item,
        string file,
        WebApiDocsOptions options,
        string where,
        List<string> warnings)
    {
        var source = item.Src?.Trim() ?? string.Empty;
        var extension = GetUrlExtension(source);
        var type = NormalizePowerShellExampleMediaType(item.Type, extension, GetUrlExtension(item.Poster));
        if (type.Length == 0)
        {
            warnings.Add($"{where} has the media type '{item.Type}' for '{source}'. Use image, story, output, video, terminal, report or link.");
            return null;
        }

        if (!string.IsNullOrWhiteSpace(item.SrcDark) && type != "image")
        {
            warnings.Add($"{where} has 'SrcDark' for '{source}', but only images have a dark version.");
            return null;
        }
        if (type == "output")
            return BuildPowerShellExampleOutput(item, file, where, warnings);

        var isPicture = type is "image" or "story";
        if (isPicture && string.IsNullOrWhiteSpace(item.Alt))
        {
            warnings.Add($"{where} needs 'Alt' text that describes '{source}'.");
            return null;
        }
        if (type == "story" && (GetUrlExtension(item.Poster) != ".png" || !AnimatedImageExtensions.Contains(extension)))
        {
            warnings.Add($"{where} is a story, which needs an animated SVG, GIF or APNG and a PNG poster of the finished result.");
            return null;
        }

        var limit = type is "video" or "report" ? RecommendedPowerShellDemoMaxBytes
            : type == "terminal" ? RecommendedPowerShellPlaybackAssetMaxBytes
            : isPicture ? RecommendedPowerShellPlaybackPosterMaxBytes : 0;
        var url = PublishPowerShellExampleMedia(source, file, options, limit, where, warnings, out var assetPath);
        if (url is null)
            return null;
        string? darkPath = null;
        var darkUrl = string.IsNullOrWhiteSpace(item.SrcDark)
            ? null
            : PublishPowerShellExampleMedia(item.SrcDark.Trim(), file, options, limit, where, warnings, out darkPath);
        if (darkUrl is null && !string.IsNullOrWhiteSpace(item.SrcDark))
            return null;
        string? posterPath = null;
        var posterUrl = string.IsNullOrWhiteSpace(item.Poster)
            ? null
            : PublishPowerShellExampleMedia(item.Poster.Trim(), file, options, RecommendedPowerShellPlaybackPosterMaxBytes, where, warnings, out posterPath);
        if (posterUrl is null && !string.IsNullOrWhiteSpace(item.Poster))
            return null;

        // Known dimensions keep the page from jumping while pictures load.
        var picturePath = type == "image" ? assetPath : posterPath;
        var hasSize = WebImageDimensions.TryResolve(Path.GetFileName(picturePath), picturePath, null, out var size);
        var hasDarkSize = WebImageDimensions.TryResolve(Path.GetFileName(darkPath), darkPath, null, out var darkSize);
        return new ApiExampleMediaModel
        {
            Type = type,
            Url = url,
            DarkUrl = darkUrl,
            DarkWidth = hasDarkSize ? darkSize.Width : null,
            DarkHeight = hasDarkSize ? darkSize.Height : null,
            PosterUrl = posterUrl,
            Title = item.Title?.Trim(),
            Alt = item.Alt?.Trim(),
            Caption = item.Caption?.Trim(),
            MimeType = extension switch
            {
                ".mp4" => "video/mp4",
                ".webm" => "video/webm",
                ".cast" or ".asciinema" => "application/x-asciicast",
                ".html" or ".htm" => "text/html",
                _ => null
            },
            Width = hasSize ? size.Width : null,
            Height = hasSize ? size.Height : null,
            SourcePath = file,
            AssetPath = assetPath,
            PosterAssetPath = posterPath
        };
    }

    private static string NormalizePowerShellExampleMediaType(string? type, string extension, string posterExtension)
    {
        if (!string.IsNullOrWhiteSpace(type))
            return type.Trim().ToLowerInvariant() is "report" or "output" ? type.Trim().ToLowerInvariant() : NormalizeExampleMediaTypeCandidate(type);

        return extension switch
        {
            ".gif" or ".svg" or ".apng" when posterExtension == ".png" => "story",
            ".png" or ".jpg" or ".jpeg" or ".webp" or ".avif" or ".gif" or ".svg" or ".apng" => "image",
            ".mp4" or ".webm" => "video",
            ".cast" or ".asciinema" => "terminal",
            ".html" or ".htm" => "report",
            ".txt" => "output",
            _ => string.Empty
        };
    }

    private static string GetUrlExtension(string? url)
        => Path.GetExtension((url ?? string.Empty).Trim().Split('?', '#')[0]).ToLowerInvariant();

    /// <summary>Copies a file from beside the examples into the site, or passes a web address through.</summary>
    private static string? PublishPowerShellExampleMedia(
        string source,
        string file,
        WebApiDocsOptions options,
        long recommendedMaxBytes,
        string where,
        List<string> warnings,
        out string? assetPath)
    {
        assetPath = null;
        if (IsPublishedMediaAddress(source))
            return source;

        var path = TryResolvePowerShellMediaPath(source, file);
        if (path is null)
        {
            warnings.Add($"{where} points at '{source}'. Media files must be inside the folder of {PowerShellExampleMediaFileName} and must not go through a symbolic link.");
            return null;
        }
        if (!File.Exists(path))
        {
            warnings.Add($"{where} points at '{source}', which does not exist.");
            return null;
        }

        assetPath = path;
        WarnOnOversizedPowerShellPlaybackAsset(path, recommendedMaxBytes, "example media", warnings);
        return TryStageApiExampleAsset(options.OutputPath, options.BaseUrl, path, null, warnings);
    }

    private static bool IsPublishedMediaAddress(string source)
        => source.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
           source.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
           source.StartsWith('/');

    private static string? TryResolvePowerShellMediaPath(string? source, string file)
    {
        if (string.IsNullOrWhiteSpace(source) || IsPublishedMediaAddress(source.Trim()))
            return null;

        try
        {
            var root = Path.GetDirectoryName(Path.GetFullPath(file))!;
            var path = Path.GetFullPath(Path.Combine(root, source.Trim().Replace('/', Path.DirectorySeparatorChar)));
            if (PathContainment.IsRelativeEscape(Path.GetRelativePath(root, path)))
                return null;
            // A link inside the folder could still publish a file from outside it.
            FileSystemPathSafety.RejectReparsePoints(path, root, "Example media");
            return path;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
