namespace PowerForge;

/// <summary>
/// Publishes the exact generated source inputs needed to inspect and independently rebuild a compilation artifact.
/// </summary>
internal static class PowerShellGeneratedSourcePublisher
{
    internal static string CopyProject(
        string workspace,
        string projectPath,
        string artifactName,
        string artifactStagingDirectory,
        PowerShellCompilationBuildSpec spec,
        IReadOnlyCollection<PowerShellCompiledMethod>? methods)
    {
        var sourceDirectory = Path.Combine(artifactStagingDirectory, artifactName + ".generated");
        Directory.CreateDirectory(sourceDirectory);

        var files = Directory.EnumerateFiles(workspace, "*", SearchOption.TopDirectoryOnly)
            .Where(path => Path.GetExtension(path).Equals(".cs", StringComparison.OrdinalIgnoreCase) ||
                           Path.GetExtension(path).Equals(".ps1", StringComparison.OrdinalIgnoreCase) ||
                           Path.GetFileName(path).Equals("PowerForge.TargetContract.json", StringComparison.OrdinalIgnoreCase) ||
                           Path.GetFileName(path).Equals("global.json", StringComparison.OrdinalIgnoreCase) ||
                           !string.IsNullOrWhiteSpace(spec.NuGetLockFilePath) &&
                               Path.GetFileName(path).Equals("packages.lock.json", StringComparison.OrdinalIgnoreCase) ||
                           PowerShellCompilationPathSafety.PathEquals(path, projectPath))
            .OrderBy(static path => Path.GetFileName(path), StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (!files.Contains(projectPath, PowerShellCompilationPathSafety.PathComparer))
            throw new InvalidOperationException("Generated source publication could not locate the generated project file.");
        if (!files.Any(path => Path.GetExtension(path).Equals(".cs", StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("Generated source publication could not locate generated C# source.");
        var lockedRestore = !string.IsNullOrWhiteSpace(spec.NuGetLockFilePath);
        if (lockedRestore && !File.Exists(Path.Combine(workspace, "packages.lock.json")))
            throw new InvalidOperationException("Generated source publication requires the exact NuGet lock used by the artifact build.");

        foreach (var file in files)
            File.Copy(file, Path.Combine(sourceDirectory, Path.GetFileName(file)), overwrite: false);
        CopyMappedSources(sourceDirectory, spec);
        var embeddedDependencies = Path.Combine(workspace, "EmbeddedDependencies");
        if (Directory.Exists(embeddedDependencies))
        {
            var targetDependencies = Path.Combine(sourceDirectory, "EmbeddedDependencies");
            Directory.CreateDirectory(targetDependencies);
            foreach (var dependency in Directory.EnumerateFiles(embeddedDependencies, "*", SearchOption.TopDirectoryOnly))
                File.Copy(dependency, Path.Combine(targetDependencies, Path.GetFileName(dependency)), overwrite: false);
        }
        CopyGeneratedDirectory(workspace, sourceDirectory, "provider-runtime");
        CopyGeneratedDirectory(workspace, sourceDirectory, "provider-native-runtime");
        PowerShellCompilationBuildIsolation.Write(sourceDirectory, requireSdkSelection: true, spec.OfflineRestore, lockedRestore);
        WriteSourceMap(sourceDirectory, spec, methods);
        return sourceDirectory;
    }

    private static void CopyGeneratedDirectory(string workspace, string sourceDirectory, string name)
    {
        var source = Path.Combine(workspace, name);
        if (!Directory.Exists(source)) return;
        var target = Path.Combine(sourceDirectory, name);
        Directory.CreateDirectory(target);
        foreach (var path in Directory.EnumerateFiles(source, "*", SearchOption.TopDirectoryOnly)
                     .OrderBy(static path => path, StringComparer.OrdinalIgnoreCase))
            File.Copy(path, Path.Combine(target, Path.GetFileName(path)), overwrite: false);
    }

    private static void CopyMappedSources(string sourceDirectory, PowerShellCompilationBuildSpec spec)
    {
        var sourceRoot = PowerShellCompilationArtifactBuilder.GetSourceRoot(spec);
        foreach (var sourcePath in new[] { spec.SourcePath }
                     .Concat(spec.CompilationSourcePaths ?? Array.Empty<string>())
                     .Select(Path.GetFullPath)
                     .Distinct(PowerShellCompilationPathSafety.PathComparer))
        {
            var documentId = PowerShellSourceParser.CreateDocumentId(sourcePath, sourceRoot);
            File.Copy(sourcePath, Path.Combine(sourceDirectory, documentId), overwrite: false);
        }
        if (spec.Kind == PowerShellCompilationArtifactKind.Executable &&
            spec.Mode == PowerShellCompilationMode.Strict)
        {
            var entryDocumentId = PowerShellSourceParser.CreateDocumentId(
                Path.GetFullPath(spec.SourcePath) + ".powerforge-entry.ps1",
                sourceRoot);
            File.Copy(spec.SourcePath, Path.Combine(sourceDirectory, entryDocumentId), overwrite: false);
        }
    }

    private static void WriteSourceMap(
        string sourceDirectory,
        PowerShellCompilationBuildSpec spec,
        IReadOnlyCollection<PowerShellCompiledMethod>? methods)
    {
        var sourceRoot = PowerShellCompilationArtifactBuilder.GetSourceRoot(spec);
        var sourcePaths = new[] { spec.SourcePath }
            .Concat(spec.CompilationSourcePaths ?? Array.Empty<string>())
            .Select(Path.GetFullPath)
            .Distinct(System.Runtime.InteropServices.RuntimeInformation.IsOSPlatform(System.Runtime.InteropServices.OSPlatform.Windows)
                ? StringComparer.OrdinalIgnoreCase
                : StringComparer.Ordinal)
            .ToArray();
        var mappedMethods = (methods ?? Array.Empty<PowerShellCompiledMethod>()).Select(method =>
        {
            var generated = FindGeneratedLocation(sourceDirectory, spec, method);
            return new
            {
                powershellName = method.SourceName,
                generatedMethod = method.GeneratedName,
                sourceFile = ToPortableRelativePath(
                    sourceRoot,
                    string.IsNullOrWhiteSpace(method.SourcePath) ? spec.SourcePath : method.SourcePath),
                sourceLine = method.SourceLine,
                sourceRange = new
                {
                    startLine = method.SourceLine,
                    startColumn = method.SourceColumn,
                    endLine = method.SourceEndLine,
                    endColumn = method.SourceEndColumn
                },
                generatedFile = generated.FileName,
                generatedMethodLine = generated.Line,
                statements = method.SourceMap
                    .OrderBy(static entry => entry.SourceStartLine)
                    .ThenBy(static entry => entry.SourceStartColumn)
                    .ThenBy(static entry => entry.GeneratedStartLine)
                    .Select(entry => new
                    {
                        sourceRange = new
                        {
                            startLine = entry.SourceStartLine,
                            startColumn = entry.SourceStartColumn,
                            endLine = entry.SourceEndLine,
                            endColumn = entry.SourceEndColumn
                        },
                        generatedRange = new
                        {
                            startLine = generated.SourceLine + entry.GeneratedStartLine - 1,
                            startColumn = entry.GeneratedStartColumn,
                            endLine = generated.SourceLine + entry.GeneratedEndLine - 1,
                            endColumn = entry.GeneratedEndColumn
                        }
                    }).ToArray(),
                returnType = method.ReturnType
            };
        }).ToArray();
        var map = new
        {
            schemaVersion = 2,
            rootSource = ToPortableRelativePath(sourceRoot, spec.SourcePath),
            sourceFiles = sourcePaths.Select(path => ToPortableRelativePath(sourceRoot, path)).ToArray(),
            methods = mappedMethods
        };
        File.WriteAllText(
            Path.Combine(sourceDirectory, "source-map.json"),
            System.Text.Json.JsonSerializer.Serialize(map, PowerForgeJson.Report),
            new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }

    private static string ToPortableRelativePath(string root, string path)
        => PathNormalization.GetRelativePath(root, Path.GetFullPath(path)).Replace('\\', '/');

    private static GeneratedMethodLocation FindGeneratedMethod(string sourceDirectory, string generatedFile, PowerShellCompiledMethod method)
    {
        var path = Path.Combine(sourceDirectory, generatedFile);
        if (!File.Exists(path))
            throw new InvalidOperationException($"Generated method source '{generatedFile}' was not found while publishing source maps.");
        if (method.GeneratedSource.Length == 0)
            throw new InvalidOperationException($"Generated method '{method.GeneratedName}' has no emitted source for source-map publication.");

        // A name does not identify a method: host helpers and pipeline-stage overloads
        // can reuse it in the same file. The complete emitted text does.
        var source = File.ReadAllText(path);
        var start = source.IndexOf(method.GeneratedSource, StringComparison.Ordinal);
        if (start < 0)
            throw new InvalidOperationException($"Generated method '{method.GeneratedName}' was not found while publishing source maps.");
        if (source.IndexOf(method.GeneratedSource, start + 1, StringComparison.Ordinal) >= 0)
            throw new InvalidOperationException($"Generated method '{method.GeneratedName}' was found more than once while publishing source maps.");

        // The authored body is the first declaration. Its documentation precedes it,
        // and any forwarding overload follows it.
        var pattern = @"^\s*(?:public|private|internal)\s+(?:static\s+)?[^=;""{}]+\s" +
                      System.Text.RegularExpressions.Regex.Escape(method.GeneratedName) + @"\s*\(";
        var declaration = Array.FindIndex(method.GeneratedSource.Split('\n'), line =>
            System.Text.RegularExpressions.Regex.IsMatch(line, pattern, System.Text.RegularExpressions.RegexOptions.CultureInvariant));
        if (declaration < 0)
            throw new InvalidOperationException($"Generated method '{method.GeneratedName}' has no declaration in its emitted source.");
        var sourceLine = source.Take(start).Count(static character => character == '\n') + 1;
        return new GeneratedMethodLocation(generatedFile, sourceLine + declaration, sourceLine);
    }

    private static GeneratedMethodLocation FindGeneratedLocation(string sourceDirectory, PowerShellCompilationBuildSpec spec, PowerShellCompiledMethod method)
    {
        if (method.Lifecycle?.Execution != PowerShellCompilationLifecycleExecution.HostedSteppablePipeline)
        {
            // Authored methods belong to the compiler's method source, not its host helpers.
            // Hybrid executable roots have a separate private owner; Strict roots share
            // CompiledPowerShellScript.cs with their reachable local methods.
            var generatedFile = spec.Kind == PowerShellCompilationArtifactKind.Executable &&
                                spec.Mode == PowerShellCompilationMode.Strict
                ? "CompiledPowerShellScript.cs"
                : spec.Kind == PowerShellCompilationArtifactKind.Executable && method.SourceName == "<script>"
                    ? "CompiledPowerShellEntry.cs"
                    : "CompiledPowerShell.cs";
            return FindGeneratedMethod(sourceDirectory, generatedFile, method);
        }
        var separator = method.SourceName.IndexOf('-');
        if (separator < 1 || separator == method.SourceName.Length - 1)
            throw new InvalidOperationException($"Hosted lifecycle command '{method.SourceName}' does not have a Verb-Noun identity for source-map publication.");
        var className = PowerShellCSharpSymbolRenderer.Identifier(
            method.SourceName.Substring(0, separator) + method.SourceName.Substring(separator + 1) + "Command");
        var pattern = @"^\s*public\s+sealed\s+class\s+" +
                      System.Text.RegularExpressions.Regex.Escape(className) + @"\s*:\s*PSCmdlet";
        foreach (var path in Directory.EnumerateFiles(sourceDirectory, "*.cs", SearchOption.TopDirectoryOnly)
                     .OrderBy(static path => path, StringComparer.OrdinalIgnoreCase))
        {
            var lines = File.ReadAllLines(path);
            for (var index = 0; index < lines.Length; index++)
            {
                if (System.Text.RegularExpressions.Regex.IsMatch(lines[index], pattern, System.Text.RegularExpressions.RegexOptions.CultureInvariant))
                    return new GeneratedMethodLocation(Path.GetFileName(path), index + 1, index + 1);
            }
        }
        throw new InvalidOperationException($"Generated lifecycle cmdlet class '{className}' was not found while publishing source maps.");
    }

    private sealed class GeneratedMethodLocation
    {
        internal GeneratedMethodLocation(string fileName, int line, int sourceLine)
        {
            FileName = fileName;
            Line = line;
            SourceLine = sourceLine;
        }

        internal string FileName { get; }
        /// <summary>Line of the method declaration.</summary>
        internal int Line { get; }
        /// <summary>First line of the emitted source, including documentation; statement positions are relative to it.</summary>
        internal int SourceLine { get; }
    }
}
