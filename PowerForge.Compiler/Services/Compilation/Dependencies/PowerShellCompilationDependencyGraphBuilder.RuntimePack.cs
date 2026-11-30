namespace PowerForge;

internal sealed partial class PowerShellCompilationDependencyGraphBuilder
{
    private void AddRuntimePackNodes(string rootId, string? targetFramework, string? runtimeIdentifier)
    {
        if (string.IsNullOrWhiteSpace(targetFramework) || string.IsNullOrWhiteSpace(runtimeIdentifier))
            throw new InvalidOperationException("A self-contained dependency lock requires an explicit target framework and runtime identifier.");
        var framework = targetFramework!.Trim().ToLowerInvariant();
        var (packageId, version, managedRoot, nativeRoot) = ResolveRuntimePack(
            framework, runtimeIdentifier!, _nuGetPackageRoot, PowerShellCompilationToolchainFingerprint.ResolveRuntimePackVersion(framework));

        foreach (var path in Directory.EnumerateFiles(managedRoot, "*.dll", SearchOption.TopDirectoryOnly)
                     .OrderBy(static path => Path.GetFileName(path), StringComparer.OrdinalIgnoreCase))
        {
            var hash = ComputeFileHash(path);
            var source = $"runtime-pack/{packageId}/{version}/{Path.GetFileName(path)}";
            var id = StableId("runtime-pack-managed", packageId.ToUpperInvariant(), version, Path.GetFileName(path).ToUpperInvariant(), hash);
            var identity = new PowerShellCompilationDependencyIdentity
            {
                Name = Path.GetFileName(path),
                Sha256 = hash,
                Source = source,
                TargetFramework = framework,
                RuntimeIdentifier = runtimeIdentifier!
            };
            ReadManagedIdentity(path, identity);
            identity.Provenance = "DotNetRuntimePack";
            _nodes.Add(id, new PowerShellCompilationDependencyNode
            {
                Id = id,
                Kind = PowerShellCompilationDependencyNodeKind.ManagedLibrary,
                Roles = PowerShellCompilationDependencyGraphRole.Dependency | PowerShellCompilationDependencyGraphRole.Deployment,
                Identity = identity,
                Disposition = PowerShellCompilationDependencyGraphDisposition.PrivateRestored,
                Exists = true,
                Note = "Exact managed asset from the selected .NET runtime pack.",
                Policy = new PowerShellCompilationDependencyPolicy
                {
                    Redistribution = "DotNetRuntimePack",
                    Servicing = "ArtifactOwner"
                }
            });
            _pathNodes[path] = id;
            AddEdge(rootId, id, PowerShellCompilationDependencyEdgeKind.RuntimeAsset, source);
        }

        foreach (var path in Directory.EnumerateFiles(nativeRoot, "*", SearchOption.TopDirectoryOnly)
                     .OrderBy(static path => Path.GetFileName(path), StringComparer.OrdinalIgnoreCase))
        {
            var hash = ComputeFileHash(path);
            var source = $"runtime-pack/{packageId}/{version}/native/{Path.GetFileName(path)}";
            var id = StableId("runtime-pack-native", packageId.ToUpperInvariant(), version, Path.GetFileName(path).ToUpperInvariant(), hash);
            _nodes.Add(id, new PowerShellCompilationDependencyNode
            {
                Id = id,
                Kind = PowerShellCompilationDependencyNodeKind.NativeLibrary,
                Roles = PowerShellCompilationDependencyGraphRole.Dependency | PowerShellCompilationDependencyGraphRole.Deployment,
                Identity = new PowerShellCompilationDependencyIdentity
                {
                    Name = Path.GetFileName(path),
                    Sha256 = hash,
                    Source = source,
                    TargetFramework = framework,
                    RuntimeIdentifier = runtimeIdentifier!,
                    Provenance = "DotNetRuntimePack"
                },
                Disposition = PowerShellCompilationDependencyGraphDisposition.PrivateRestored,
                Exists = true,
                Note = "Exact native asset from the selected .NET runtime pack.",
                Policy = new PowerShellCompilationDependencyPolicy
                {
                    Redistribution = "DotNetRuntimePack",
                    Servicing = "ArtifactOwner"
                }
            });
            _pathNodes[path] = id;
            AddEdge(rootId, id, PowerShellCompilationDependencyEdgeKind.RuntimeAsset, source);
        }
    }

    internal static (string PackageId, string Version, string ManagedRoot, string NativeRoot) ResolveRuntimePack(
        string framework, string runtimeIdentifier, string? packageRoot, string version)
    {
        var packageId = "microsoft.netcore.app.runtime." + runtimeIdentifier.Trim().ToLowerInvariant();
        packageRoot ??= Environment.GetEnvironmentVariable("NUGET_PACKAGES");
        if (string.IsNullOrWhiteSpace(packageRoot))
            packageRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".nuget", "packages");
        var versionRoot = Path.Combine(Path.GetFullPath(packageRoot!), packageId, version);
        var managedRoot = Path.Combine(versionRoot, "runtimes", runtimeIdentifier, "lib", framework);
        var nativeRoot = Path.Combine(versionRoot, "runtimes", runtimeIdentifier, "native");
        if (!Directory.Exists(managedRoot) || !Directory.Exists(nativeRoot))
            throw new PowerShellCompilationPrerequisiteException("runtimePack",
                $"The selected SDK's runtime pack '{packageId}/{version}' is missing or incomplete in '{packageRoot}'.",
                $"Restore a .NET project targeting {framework} with 'dotnet restore --runtime {runtimeIdentifier} -p:SelfContained=true' using the same SDK and NuGet package cache.");
        return (packageId, version, managedRoot, nativeRoot);
    }
}
