using System.Management.Automation;
using System.Management.Automation.Language;

namespace PowerForge;

/// <summary>
/// Rewrites a sibling module manifest around generated binary and hybrid module artifacts.
/// </summary>
internal static class PowerShellCompiledModuleManifest
{
    internal static string? ReadRootModule(string path)
    {
        var root = ModuleManifestValueReader.ReadTopLevelLiteralStringOrThrow(path, "RootModule");
        var legacy = ModuleManifestValueReader.ReadTopLevelLiteralStringOrThrow(path, "ModuleToProcess");
        if (root is not null && legacy is not null)
            throw new InvalidOperationException($"Module manifest '{path}' cannot declare both RootModule and ModuleToProcess.");
        return root ?? legacy;
    }

    internal static void EnsureManifestOwnsSource(string sourcePath, string manifestPath)
    {
        var source = Path.GetFullPath(sourcePath);
        var manifest = Path.GetFullPath(manifestPath);
        var moduleRoot = Path.GetDirectoryName(manifest) ?? Directory.GetCurrentDirectory();
        var rootModule = ReadRootModule(manifest);
        string expectedSource;
        if (!string.IsNullOrWhiteSpace(rootModule))
        {
            expectedSource = ResolveContainedPath(moduleRoot, rootModule!);
        }
        else
        {
            var modules = Directory.EnumerateFiles(moduleRoot, "*", SearchOption.TopDirectoryOnly)
                .Where(static path => Path.GetExtension(path).Equals(".psm1", StringComparison.OrdinalIgnoreCase))
                .OrderBy(static path => path, StringComparer.OrdinalIgnoreCase)
                .ToArray();
            var preferredName = Path.GetFileNameWithoutExtension(manifest);
            expectedSource = modules.FirstOrDefault(path =>
                    Path.GetFileNameWithoutExtension(path).Equals(preferredName, StringComparison.OrdinalIgnoreCase))
                ?? (modules.Length == 1
                    ? modules[0]
                    : throw new InvalidOperationException($"Module manifest '{manifest}' has no literal RootModule and no unambiguous top-level .psm1 entrypoint."));
        }

        if (!PowerShellCompilationPathSafety.PathEquals(expectedSource, source))
        {
            throw new InvalidOperationException(
                $"Module manifest '{manifest}' does not own selected compilation source '{source}'; its RootModule resolves to '{expectedSource}'.");
        }
    }

    internal static string[] GetProtectedSourceFiles(string sourcePath, bool includeHybridDependencies, string? moduleManifestPath = null,
        PowerShellSourceSnapshot? snapshot = null)
    {
        var protectedFiles = new List<string> { Path.GetFullPath(sourcePath) };
        var sourceManifest = ResolveSourceManifest(sourcePath, moduleManifestPath);
        if (File.Exists(sourceManifest))
        {
            protectedFiles.Add(Path.GetFullPath(sourceManifest));
            protectedFiles.AddRange(ReadReferencedFileClosure(sourceManifest)
                .Select(static reference => reference.SourcePath)
                .Where(File.Exists));
        }
        if (includeHybridDependencies)
        {
            var sourceRoot = Path.GetDirectoryName(Path.GetFullPath(sourcePath)) ?? Directory.GetCurrentDirectory();
            var conventionalSources = PowerShellConventionalModuleSourceDiscovery.Analyze(sourcePath, snapshot: snapshot).SourcePaths;
            var runtimeHooks = GetContainedRuntimeScriptFiles(sourcePath, sourceManifest)
                .Select(reference => Path.GetFullPath(Path.Combine(sourceRoot, NormalizeManifestRelativePath(reference))));
            protectedFiles.AddRange(PowerShellHybridDependencyResolver.DiscoverModuleScopeDependencies(
                sourcePath, null, null, PowerShellModuleRuntimeAlternatives.Stage, snapshot));
            protectedFiles.AddRange(runtimeHooks.Concat(conventionalSources)
                .Distinct(PowerShellCompilationPathSafety.PathComparer)
                .SelectMany(path => PowerShellHybridDependencyResolver.DiscoverModuleScopeDependencies(path, null, null, snapshot: snapshot)));
        }
        return protectedFiles.Distinct(PowerShellCompilationPathSafety.PathComparer).ToArray();
    }

    internal static string[] GetRuntimeScriptHooks(string sourcePath, string? moduleManifestPath = null)
    {
        var sourceManifest = ResolveSourceManifest(sourcePath, moduleManifestPath);
        if (!File.Exists(sourceManifest))
            return Array.Empty<string>();
        return ExcludeSelectedSource(CollectRuntimeScriptFiles(sourceManifest), sourcePath, sourceManifest);
    }

    internal static string[] GetContainedRuntimeScriptFiles(string sourcePath, string? moduleManifestPath = null)
    {
        var sourceManifest = ResolveSourceManifest(sourcePath, moduleManifestPath);
        if (!File.Exists(sourceManifest))
            return Array.Empty<string>();

        return ExcludeSelectedSource(CollectRuntimeScriptFiles(sourceManifest), sourcePath, sourceManifest);
    }

    private static string[] ExcludeSelectedSource(IEnumerable<string> references, string sourcePath, string manifestPath)
    {
        var root = Path.GetDirectoryName(Path.GetFullPath(manifestPath)) ?? Directory.GetCurrentDirectory();
        var selected = Path.GetFullPath(sourcePath);
        return references.Where(reference =>
                !PowerShellCompilationPathSafety.PathEquals(
                    Path.GetFullPath(Path.Combine(root, NormalizeManifestRelativePath(reference))),
                    selected))
            .ToArray();
    }

    internal static PowerShellStagedModuleFile[]? Create(
        string sourcePath,
        string? moduleManifestPath,
        string moduleDirectory,
        string artifactName,
        string rootModuleFileName,
        string compiledAssemblyFileName,
        PowerShellTypedCompilationResult typed,
        string targetFramework,
        Action<string, string> verifyCopiedInput,
        PowerShellSourceSnapshot snapshot,
        IEnumerable<string>? retainedSourcePaths = null,
        bool strict = false)
    {
        var sourceManifest = ResolveSourceManifest(sourcePath, moduleManifestPath);
        if (!File.Exists(sourceManifest))
            return null;

        var targetManifest = Path.Combine(moduleDirectory, artifactName + ".psd1");
        File.Copy(sourceManifest, targetManifest, overwrite: true);
        verifyCopiedInput(sourceManifest, targetManifest);
        var allFunctions = ReadFunctionNames(typed.SourcePaths, snapshot);
        var compiled = typed.Methods.Where(static method => method.NativeFunctionBinding is null).Select(static method => method.SourceName).ToArray();
        var compiledSet = compiled.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var fallback = allFunctions.Where(name => !compiledSet.Contains(name)).ToArray();
        var explicitExports = PowerShellModuleExportContract.ReadForBuild(snapshot.Get(sourcePath),
            typed.SourcePaths.Select(snapshot.Get).ToArray(), strict);
        var explicitCompiled = explicitExports?.SelectFunctions(compiled) ?? compiled;
        var explicitFallback = explicitExports?.SelectFunctions(fallback) ?? fallback;

        var manifestFunctions = ModuleManifestValueReader.ReadTopLevelLiteralStringOrArrayOrThrow(sourceManifest, "FunctionsToExport");
        var manifestCmdlets = ModuleManifestValueReader.ReadTopLevelLiteralStringOrArrayOrThrow(sourceManifest, "CmdletsToExport");
        var manifestAliases = ModuleManifestValueReader.ReadTopLevelLiteralStringOrArrayOrThrow(sourceManifest, "AliasesToExport");
        var manifestVariables = ModuleManifestValueReader.ReadTopLevelLiteralStringOrArrayOrThrow(sourceManifest, "VariablesToExport");
        var manifestFileList = ModuleManifestValueReader.ReadTopLevelLiteralStringOrArrayOrThrow(sourceManifest, "FileList");
        var typedSourcePaths = typed.SourcePaths.Select(Path.GetFullPath).ToHashSet(PowerShellCompilationPathSafety.PathComparer);
        var selectedCompiled = Select(explicitCompiled, manifestFunctions);
        var explicitCmdlets = explicitExports?.Cmdlets ?? Array.Empty<string>();
        var nestedModules = ModuleManifestValueReader.ReadTopLevelModuleReferencePaths(sourceManifest, "NestedModules").ToArray();
        var hasNestedModules = nestedModules.Length > 0;
        var hasScriptNestedModules = nestedModules.Any(static reference =>
        {
            var extension = Path.GetExtension(reference);
            return extension.Equals(".ps1", StringComparison.OrdinalIgnoreCase) ||
                   extension.Equals(".psm1", StringComparison.OrdinalIgnoreCase) ||
                   extension.Equals(".psd1", StringComparison.OrdinalIgnoreCase);
        });
        var nestedModuleFunctionPatterns = GetNestedModuleFunctionExportPatterns(sourcePath, allFunctions, sourceManifest);
        var selectedFallback = Select(explicitFallback, manifestFunctions)
            .Concat(nestedModuleFunctionPatterns)
            .Concat(GetRetainedRootFunctionExportPatterns(
                rootModuleFileName,
                explicitCompiled.Concat(explicitFallback),
                manifestFunctions))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var preserveWildcardCmdlets = hasNestedModules && manifestCmdlets?.Contains("*", StringComparer.OrdinalIgnoreCase) == true;
        var nestedModuleCmdletPatterns = hasNestedModules
            ? (manifestCmdlets ?? Array.Empty<string>())
                .Where(WildcardPattern.ContainsWildcardCharacters)
                .Concat(SelectPatternsWithoutMatches(explicitCmdlets.Concat(selectedCompiled), manifestCmdlets))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray()
            : Array.Empty<string>();
        var selectedSourceCmdlets = manifestCmdlets?.Contains("*", StringComparer.OrdinalIgnoreCase) == true
            ? explicitCmdlets
            : Select(explicitCmdlets, manifestCmdlets);
        var selectedCmdlets = preserveWildcardCmdlets
            ? new[] { "*" }
            : selectedSourceCmdlets
                .Concat(selectedCompiled)
                .Concat(nestedModuleCmdletPatterns)
                .Concat(rootModuleFileName.EndsWith(".psm1", StringComparison.OrdinalIgnoreCase)
                    ? manifestCmdlets ?? Array.Empty<string>()
                    : Array.Empty<string>())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
        var hasRuntimeControlledExports = explicitExports is { Commands.Length: 0 };
        var hybrid = rootModuleFileName.EndsWith(".psm1", StringComparison.OrdinalIgnoreCase);
        var hasRetainedAlternatives = hybrid &&
            PowerShellHybridDependencyResolver.DiscoverRetainedModuleAlternatives(sourcePath, typed.SourcePaths, snapshot).Length > 0;
        // The root module can publish runtime-created functions that are absent from the compilation inventory.
        var preserveAuthoredFunctionFilter = hybrid && explicitExports?.HasWildcardFunctions == true;
        var preserveAuthoredExports = preserveAuthoredFunctionFilter &&
            !(explicitExports!.HasTerminalAllCommandExport && SelectsAllRootFunctions(manifestFunctions, hasNestedModules));
        var functionExports = preserveAuthoredFunctionFilter || (hasScriptNestedModules && manifestFunctions is null)
            ? null
            : selectedFallback;

        var mutator = new AstModuleManifestMutator();
        var rootKey = ModuleManifestValueReader.ReadTopLevelString(sourceManifest, "ModuleToProcess") is not null
            ? "ModuleToProcess" : "RootModule";
        if (!mutator.TrySetTopLevelString(targetManifest, rootKey, rootModuleFileName) &&
            !string.Equals(
                ReadRootModule(targetManifest),
                rootModuleFileName,
                PowerShellCompilationPathSafety.GetPathComparison(targetManifest)))
            throw new InvalidOperationException($"Module manifest '{sourceManifest}' does not contain a literal RootModule entry that can be updated.");
        ApplyTargetCompatibility(sourceManifest, targetManifest, targetFramework, mutator);
        if (PowerShellStrictAliasModule.IsInitializer(typed))
        {
            // A root DLL initializes in the caller's scope. A nested DLL initializes
            // inside the owning manifest, so Remove-Module also removes its aliases.
            if (!mutator.TrySetTopLevelString(targetManifest, rootKey, string.Empty) ||
                !mutator.TrySetTopLevelStringArray(targetManifest, "NestedModules", new[] { compiledAssemblyFileName }))
                throw new InvalidOperationException("Could not stage the binary alias initializer in its manifest scope.");
        }
        if (!hasRuntimeControlledExports && !hasRetainedAlternatives && !preserveAuthoredExports)
        {
            mutator.TrySetManifestExports(
                targetManifest,
                functionExports,
                selectedCmdlets,
                manifestAliases);
        }
        if (manifestVariables is not null)
            mutator.TrySetTopLevelStringArray(targetManifest, "VariablesToExport", manifestVariables);
        if (manifestFileList is not null)
        {
            var rewrittenFileList = RewriteFileList(
                sourceManifest,
                sourcePath,
                artifactName,
                rootModuleFileName,
                compiledAssemblyFileName,
                typedSourcePaths,
                manifestFileList);
            mutator.TrySetTopLevelStringArray(targetManifest, "FileList", rewrittenFileList);
        }

        var runtimeSources = new HashSet<string>(retainedSourcePaths ?? Array.Empty<string>(), PowerShellCompilationPathSafety.PathComparer);
        var copied = new List<PowerShellStagedModuleFile> { new(targetManifest, isGenerated: true) };
        foreach (var reference in ReadReferencedFileClosure(sourceManifest))
        {
            var sourceFile = reference.SourcePath;
            if (!File.Exists(sourceFile))
            {
                if (reference.Required)
                    throw new FileNotFoundException($"Required module manifest file reference '{reference.RelativePath}' was not found.", sourceFile);
                continue;
            }
            PowerShellCompilationPathSafety.EnsureNoLinks(
                Path.GetDirectoryName(sourceManifest)!,
                sourceFile,
                $"Module manifest file reference '{reference.RelativePath}' traverses a symbolic link or junction, which is not allowed for artifact staging.");
            if (PowerShellCompilationPathSafety.PathEquals(sourceFile, sourcePath) ||
                PowerShellCompilationPathSafety.PathEquals(sourceFile, sourceManifest) ||
                typedSourcePaths.Contains(sourceFile))
                continue;
            var targetFile = ResolveContainedPath(moduleDirectory, reference.RelativePath);
            if (File.Exists(targetFile))
                throw new InvalidOperationException($"Module manifest file reference '{reference.RelativePath}' collides with a generated compilation artifact.");
            Directory.CreateDirectory(Path.GetDirectoryName(targetFile) ?? moduleDirectory);
            File.Copy(sourceFile, targetFile, overwrite: false);
            verifyCopiedInput(sourceFile, targetFile);
            var portableText = hybrid && runtimeSources.Contains(sourceFile) && PowerShellCompilationInputResolver.IsPowerShellSource(sourceFile)
                ? snapshot.GetDeliveryRewrite(sourceFile, PowerShellCompilationTargetContractService.GetDefaultSemanticProfileId(targetFramework), targetFile)
                : null;
            if (portableText is not null)
                File.WriteAllText(targetFile, portableText, new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
            copied.Add(new PowerShellStagedModuleFile(targetFile, isGenerated: portableText is not null));
        }
        return copied.ToArray();
    }

    private static string[] RewriteFileList(
        string sourceManifest,
        string sourcePath,
        string artifactName,
        string rootModuleFileName,
        string compiledAssemblyFileName,
        ISet<string> typedSourcePaths,
        IEnumerable<string> sourceEntries)
    {
        var sourceDirectory = Path.GetDirectoryName(sourceManifest) ?? Directory.GetCurrentDirectory();
        var rewritten = new List<string>();
        foreach (var entry in sourceEntries)
        {
            var resolved = ResolveContainedPath(sourceDirectory, entry);
            if (PowerShellCompilationPathSafety.PathEquals(resolved, sourcePath) || typedSourcePaths.Contains(resolved))
                continue;
            if (PowerShellCompilationPathSafety.PathEquals(resolved, sourceManifest))
            {
                rewritten.Add(artifactName + ".psd1");
                continue;
            }
            rewritten.Add(entry);
        }
        rewritten.Add(rootModuleFileName);
        rewritten.Add(compiledAssemblyFileName);
        return rewritten.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    internal static string[] GetNestedModuleFunctionExportPatterns(
        string sourcePath,
        IEnumerable<string> sourceFunctionNames,
        string? moduleManifestPath = null)
    {
        var sourceManifest = ResolveSourceManifest(sourcePath, moduleManifestPath);
        if (!File.Exists(sourceManifest) ||
            !ModuleManifestValueReader.ReadTopLevelModuleReferencePaths(sourceManifest, "NestedModules").Any())
        {
            return Array.Empty<string>();
        }

        var manifestFunctions = ModuleManifestValueReader.ReadTopLevelLiteralStringOrArrayOrThrow(sourceManifest, "FunctionsToExport");
        if (manifestFunctions?.Contains("*", StringComparer.OrdinalIgnoreCase) == true)
            return new[] { "*" };
        return SelectPatternsWithoutMatches(sourceFunctionNames, manifestFunctions);
    }

    private static string[] GetRetainedRootFunctionExportPatterns(
        string rootModuleFileName,
        IEnumerable<string> staticallyDiscoveredFunctions,
        string[]? manifestFunctions)
    {
        if (!rootModuleFileName.EndsWith(".psm1", StringComparison.OrdinalIgnoreCase) || manifestFunctions is null)
            return Array.Empty<string>();
        if (manifestFunctions.Contains("*", StringComparer.OrdinalIgnoreCase))
            return new[] { "*" };
        return SelectPatternsWithoutMatches(staticallyDiscoveredFunctions, manifestFunctions);
    }

    private static void ApplyTargetCompatibility(
        string sourceManifest,
        string targetManifest,
        string targetFramework,
        AstModuleManifestMutator mutator)
    {
        var (powerShellVersion, edition) = targetFramework.ToLowerInvariant() switch
        {
            PowerShellCompilationTargetFrameworkPolicy.Legacy => ("5.1", "Desktop"),
            PowerShellCompilationTargetFrameworkPolicy.Modern => ("7.6", "Core"),
            _ => throw new ArgumentException($"Unsupported compiled module target framework '{targetFramework}'.", nameof(targetFramework))
        };

        var targetVersion = Version.Parse(powerShellVersion);
        var effectiveVersion = targetVersion;
        var sourceVersionText = ModuleManifestValueReader.ReadTopLevelString(sourceManifest, "PowerShellVersion");
        if (!string.IsNullOrWhiteSpace(sourceVersionText))
        {
            if (!Version.TryParse(sourceVersionText, out var sourceVersion))
                throw new InvalidDataException($"Module manifest PowerShellVersion '{sourceVersionText}' is not a valid version.");
            if (edition.Equals("Desktop", StringComparison.OrdinalIgnoreCase) && sourceVersion > targetVersion)
            {
                throw new InvalidOperationException(
                    $"Module manifest requires PowerShell {sourceVersion}, which is newer than the {powerShellVersion} runtime supported by target framework '{targetFramework}'.");
            }
            if (sourceVersion > effectiveVersion)
                effectiveVersion = sourceVersion;
        }

        var sourceEditions = ModuleManifestValueReader.ReadTopLevelLiteralStringOrArrayOrThrow(sourceManifest, "CompatiblePSEditions");
        if (sourceEditions is { Length: > 0 } && !sourceEditions.Contains(edition, StringComparer.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"Module manifest CompatiblePSEditions does not include '{edition}', which is required by target framework '{targetFramework}'.");
        }

        mutator.TrySetTopLevelString(targetManifest, "PowerShellVersion", effectiveVersion.ToString());
        mutator.TrySetTopLevelStringArray(targetManifest, "CompatiblePSEditions", new[] { edition });
    }

    private static string[] ReadFunctionNames(IEnumerable<string> sourcePaths, PowerShellSourceSnapshot snapshot)
    {
        return sourcePaths.SelectMany(sourcePath =>
            {
                var document = snapshot.Get(sourcePath);
                if (document.Errors.Length > 0)
                    throw new InvalidOperationException($"Module functions in '{sourcePath}' could not be parsed while preserving manifest exports.");
                return document.SyntaxRoot.FindAll(static node => node is FunctionDefinitionAst, searchNestedScriptBlocks: false)
                    .Cast<FunctionDefinitionAst>()
                    .Select(static function => function.Name);
            })
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static string[] Select(IEnumerable<string> names, string[]? patterns)
    {
        if (patterns is null)
            return names.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var matchers = patterns.Select(pattern => new WildcardPattern(pattern, WildcardOptions.IgnoreCase)).ToArray();
        return names.Where(name => matchers.Any(matcher => matcher.IsMatch(name)))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static string[] SelectPatternsWithoutMatches(IEnumerable<string> names, string[]? patterns)
    {
        if (patterns is null)
            return Array.Empty<string>();
        var candidates = names.ToArray();
        return patterns
            .Where(pattern =>
            {
                var matcher = new WildcardPattern(pattern, WildcardOptions.IgnoreCase);
                return !candidates.Any(matcher.IsMatch);
            })
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static IReadOnlyList<ResolvedManifestFileReference> ReadReferencedFileClosure(string manifestPath)
    {
        var rootManifest = Path.GetFullPath(manifestPath);
        var rootDirectory = Path.GetDirectoryName(rootManifest) ?? Directory.GetCurrentDirectory();
        var pending = new Stack<(string ManifestPath, bool IsRoot)>();
        var visitedManifests = new HashSet<string>(PowerShellCompilationPathSafety.PathComparer);
        var references = new Dictionary<string, ResolvedManifestFileReference>(PowerShellCompilationPathSafety.PathComparer);
        pending.Push((rootManifest, true));

        while (pending.Count > 0)
        {
            var current = pending.Pop();
            if (!visitedManifests.Add(current.ManifestPath))
                continue;

            var currentDirectory = Path.GetDirectoryName(current.ManifestPath) ?? rootDirectory;
            foreach (var reference in ReadReferencedFiles(current.ManifestPath, includeRootModule: !current.IsRoot))
            {
                var sourceFile = ResolveContainedPath(rootDirectory, currentDirectory, reference.Path);
                var relativePath = NormalizeManifestRelativePath(PathNormalization.GetRelativePath(rootDirectory, sourceFile));
                if (references.TryGetValue(sourceFile, out var existing))
                {
                    if (reference.Required && !existing.Required)
                        references[sourceFile] = new ResolvedManifestFileReference(sourceFile, relativePath, required: true);
                }
                else
                {
                    references.Add(sourceFile, new ResolvedManifestFileReference(sourceFile, relativePath, reference.Required));
                }

                if (File.Exists(sourceFile) && Path.GetExtension(sourceFile).Equals(".psd1", StringComparison.OrdinalIgnoreCase))
                    pending.Push((sourceFile, false));
            }
        }

        return references.Values
            .OrderBy(static reference => reference.RelativePath, PowerShellCompilationPathSafety.PathComparer)
            .ToArray();
    }

    private static string[] CollectRuntimeScriptFiles(string manifestPath)
    {
        var rootManifest = Path.GetFullPath(manifestPath);
        var rootDirectory = Path.GetDirectoryName(rootManifest) ?? Directory.GetCurrentDirectory();
        var scripts = new HashSet<string>(PowerShellCompilationPathSafety.PathComparer);
        var visited = new HashSet<string>(PowerShellCompilationPathSafety.PathComparer);
        CollectRuntimeScriptFiles(rootManifest, rootDirectory, includeRootModule: false, scripts, visited);
        return scripts.OrderBy(static path => path, PowerShellCompilationPathSafety.PathComparer).ToArray();
    }

    private static void CollectRuntimeScriptFiles(
        string manifestPath,
        string rootDirectory,
        bool includeRootModule,
        ISet<string> scripts,
        ISet<string> visited)
    {
        manifestPath = Path.GetFullPath(manifestPath);
        if (!visited.Add(manifestPath))
            return;

        var manifestDirectory = Path.GetDirectoryName(manifestPath) ?? rootDirectory;
        if (includeRootModule)
        {
            var rootModule = ReadRootModule(manifestPath);
            if (string.IsNullOrWhiteSpace(rootModule))
            {
                scripts.Add(NormalizeManifestRelativePath(PathNormalization.GetRelativePath(rootDirectory, manifestPath)));
            }
            else
            {
                AddRuntimeModuleReference(rootModule!, manifestDirectory, rootDirectory, scripts, visited);
            }
        }

        foreach (var script in ModuleManifestValueReader.ReadTopLevelLiteralStringOrArrayOrThrow(manifestPath, "ScriptsToProcess") ?? Array.Empty<string>())
        {
            if (string.IsNullOrWhiteSpace(script))
                continue;
            var sourceFile = ResolveContainedPath(rootDirectory, manifestDirectory, script);
            scripts.Add(NormalizeManifestRelativePath(PathNormalization.GetRelativePath(rootDirectory, sourceFile)));
        }
        foreach (var nestedModule in ModuleManifestValueReader.ReadTopLevelModuleReferencePaths(manifestPath, "NestedModules"))
            AddRuntimeModuleReference(nestedModule, manifestDirectory, rootDirectory, scripts, visited);
    }

    private static void AddRuntimeModuleReference(
        string reference,
        string manifestDirectory,
        string rootDirectory,
        ISet<string> scripts,
        ISet<string> visited)
    {
        if (string.IsNullOrWhiteSpace(reference))
            return;
        if (!IsContainedModulePath(reference))
            return;
        var extension = Path.GetExtension(reference);
        if (extension.Equals(".dll", StringComparison.OrdinalIgnoreCase))
            return;

        var sourceFile = ResolveContainedPath(rootDirectory, manifestDirectory, reference);
        var relativePath = NormalizeManifestRelativePath(PathNormalization.GetRelativePath(rootDirectory, sourceFile));
        if (extension.Equals(".psd1", StringComparison.OrdinalIgnoreCase) && File.Exists(sourceFile))
        {
            CollectRuntimeScriptFiles(sourceFile, rootDirectory, includeRootModule: true, scripts, visited);
            return;
        }
        scripts.Add(relativePath);
    }

    private static IEnumerable<ManifestFileReference> ReadReferencedFiles(string manifestPath, bool includeRootModule = false)
    {
        if (includeRootModule)
        {
            var rootModule = ReadRootModule(manifestPath);
            if (!string.IsNullOrWhiteSpace(rootModule))
                yield return new ManifestFileReference(rootModule!, required: true);
        }
        foreach (var key in new[] { "FormatsToProcess", "TypesToProcess", "ScriptsToProcess" })
        foreach (var value in ModuleManifestValueReader.ReadTopLevelLiteralStringOrArrayOrThrow(manifestPath, key) ?? Array.Empty<string>())
            yield return new ManifestFileReference(value, required: true);
        foreach (var value in ModuleManifestValueReader.ReadTopLevelLiteralStringOrArrayOrThrow(manifestPath, "RequiredAssemblies") ?? Array.Empty<string>())
            yield return new ManifestFileReference(value, IsContainedModulePath(value));
        foreach (var value in ModuleManifestValueReader.ReadTopLevelLiteralStringOrArrayOrThrow(manifestPath, "FileList") ?? Array.Empty<string>())
            yield return new ManifestFileReference(value, required: false);
        foreach (var value in ModuleManifestValueReader.ReadTopLevelModuleReferencePaths(manifestPath, "NestedModules"))
            yield return new ManifestFileReference(value, IsContainedModulePath(value));
    }

    private static void CollectRuntimeScriptFiles(
        string manifestPath,
        string moduleRoot,
        HashSet<string> scripts,
        HashSet<string> visited)
    {
        manifestPath = Path.GetFullPath(manifestPath);
        if (!visited.Add(manifestPath))
            return;
        var manifestDirectory = Path.GetDirectoryName(manifestPath) ?? moduleRoot;
        var references = (ModuleManifestValueReader.ReadTopLevelLiteralStringOrArrayOrThrow(manifestPath, "ScriptsToProcess") ?? Array.Empty<string>())
            .Concat(ModuleManifestValueReader.ReadTopLevelModuleReferencePaths(manifestPath, "NestedModules"));
        foreach (var reference in references.Where(static value => !string.IsNullOrWhiteSpace(value)))
        {
            var extension = Path.GetExtension(reference);
            if (!extension.Equals(".ps1", StringComparison.OrdinalIgnoreCase) &&
                !extension.Equals(".psm1", StringComparison.OrdinalIgnoreCase) &&
                !extension.Equals(".psd1", StringComparison.OrdinalIgnoreCase))
                continue;
            var referencedPath = ResolveContainedPath(manifestDirectory, reference);
            scripts.Add(PathNormalization.GetRelativePath(moduleRoot, referencedPath));
            if (!extension.Equals(".psd1", StringComparison.OrdinalIgnoreCase) || !File.Exists(referencedPath))
                continue;
            var nestedRoot = ReadRootModule(referencedPath);
            if (!string.IsNullOrWhiteSpace(nestedRoot))
            {
                var nestedRootPath = ResolveContainedPath(Path.GetDirectoryName(referencedPath)!, nestedRoot!);
                if (Path.GetExtension(nestedRootPath).Equals(".psm1", StringComparison.OrdinalIgnoreCase))
                    scripts.Add(PathNormalization.GetRelativePath(moduleRoot, nestedRootPath));
            }
            CollectRuntimeScriptFiles(referencedPath, moduleRoot, scripts, visited);
        }
    }

    private static bool IsContainedModulePath(string value)
    {
        var extension = Path.GetExtension(value);
        return value.IndexOf(Path.DirectorySeparatorChar) >= 0 ||
               value.IndexOf(Path.AltDirectorySeparatorChar) >= 0 ||
               value.IndexOf('\\') >= 0 ||
               value.StartsWith(".", StringComparison.Ordinal) ||
               extension.Equals(".dll", StringComparison.OrdinalIgnoreCase) ||
               extension.Equals(".ps1", StringComparison.OrdinalIgnoreCase) ||
               extension.Equals(".psd1", StringComparison.OrdinalIgnoreCase) ||
               extension.Equals(".psm1", StringComparison.OrdinalIgnoreCase);
    }

    private static string ResolveContainedPath(string root, string relativePath)
    {
        var normalizedPath = NormalizeManifestRelativePath(relativePath);
        if (Path.IsPathRooted(normalizedPath) || LooksLikeWindowsRootedPath(relativePath))
            throw new InvalidOperationException($"Module manifest file reference '{relativePath}' must remain relative to the module root.");
        var fullPath = Path.GetFullPath(Path.Combine(root, normalizedPath));
        if (!PowerShellCompilationPathSafety.IsContained(root, fullPath))
            throw new InvalidOperationException($"Module manifest file reference '{relativePath}' escapes the module root.");
        return fullPath;
    }

    private static string ResolveContainedPath(string root, string baseDirectory, string relativePath)
    {
        var normalizedPath = NormalizeManifestRelativePath(relativePath);
        if (Path.IsPathRooted(normalizedPath) || LooksLikeWindowsRootedPath(relativePath))
            throw new InvalidOperationException($"Module manifest file reference '{relativePath}' must remain relative to the module root.");
        var fullPath = Path.GetFullPath(Path.Combine(baseDirectory, normalizedPath));
        if (!PowerShellCompilationPathSafety.IsContained(root, fullPath))
            throw new InvalidOperationException($"Module manifest file reference '{relativePath}' escapes the module root.");
        return fullPath;
    }

    internal static string NormalizeManifestRelativePath(string path)
        => path.Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar);

    private static bool LooksLikeWindowsRootedPath(string path)
        => path.StartsWith("\\\\", StringComparison.Ordinal) ||
           path.StartsWith("//", StringComparison.Ordinal) ||
           path.Length >= 2 && char.IsLetter(path[0]) && path[1] == ':';

    internal static string ResolveSourceManifest(string sourcePath, string? moduleManifestPath)
        => string.IsNullOrWhiteSpace(moduleManifestPath)
            ? Path.ChangeExtension(sourcePath, ".psd1")
            : Path.GetFullPath(moduleManifestPath!.Trim().Trim('"'));

    internal static bool SelectsAllRootFunctions(string sourcePath, string? moduleManifestPath)
    {
        var manifest = ResolveSourceManifest(sourcePath, moduleManifestPath);
        return !File.Exists(manifest) ||
            SelectsAllRootFunctions(
                ModuleManifestValueReader.ReadTopLevelLiteralStringOrArrayOrThrow(manifest, "FunctionsToExport"),
                ModuleManifestValueReader.ReadTopLevelModuleReferencePaths(manifest, "NestedModules").Any());
    }

    private static bool SelectsAllRootFunctions(string[]? functions, bool hasNestedModules)
        => functions is { Length: 1 } && functions[0] == "*" && !hasNestedModules;

    private sealed class ManifestFileReference
    {
        internal ManifestFileReference(string path, bool required)
        {
            Path = path;
            Required = required;
        }

        internal string Path { get; }
        internal bool Required { get; }
    }

    private sealed class ResolvedManifestFileReference
    {
        internal ResolvedManifestFileReference(string sourcePath, string relativePath, bool required)
        {
            SourcePath = sourcePath;
            RelativePath = relativePath;
            Required = required;
        }

        internal string SourcePath { get; }
        internal string RelativePath { get; }
        internal bool Required { get; }
    }
}
