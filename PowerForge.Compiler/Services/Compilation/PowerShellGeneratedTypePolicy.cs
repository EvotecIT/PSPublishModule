using System.Collections.Concurrent;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;

namespace PowerForge;

/// <summary>
/// Limits typed compilation to CLR types supplied by the generated project's target framework.
/// </summary>
internal static class PowerShellGeneratedTypePolicy
{
    private static readonly string[] Net472ImplicitReferenceAssemblies =
    {
        "mscorlib.dll",
        "System.Core.dll",
        "System.Data.dll",
        "System.dll",
        "System.Drawing.dll",
        "System.IO.Compression.FileSystem.dll",
        "System.Numerics.dll",
        "System.Runtime.Serialization.dll",
        "System.Xml.dll",
        "System.Xml.Linq.dll"
    };
    private static readonly ConcurrentDictionary<string, Lazy<HashSet<string>>> TargetTypes = new(StringComparer.OrdinalIgnoreCase);

    internal static bool IsSupported(Type type, string? targetFramework = null)
    {
        if (type.IsArray)
            return type.GetArrayRank() == 1 && PowerShellGeneratedElementTypePolicy.IsRepresentable(type.GetElementType()!, targetFramework) &&
                   IsSupported(type.GetElementType()!, targetFramework);
        if (type.IsGenericType)
        {
            var definition = type.GetGenericTypeDefinition();
            if (!IsSupportedContainerDefinition(definition, targetFramework)) return false;
            return type.GetGenericArguments().All(argument => PowerShellGeneratedElementTypePolicy.IsRepresentable(argument, targetFramework) &&
                   IsSupported(argument, targetFramework)) &&
                   !type.ContainsGenericParameters;
        }
        if (type.IsByRef || type.IsPointer)
            return false;
        return IsSupportedNonGeneric(type, targetFramework);
    }

    /// <summary>Shares the target-qualified container boundary without admitting its element types.</summary>
    internal static bool IsSupportedContainerDefinition(Type definition, string? targetFramework)
        => (definition == typeof(Dictionary<,>) || definition == typeof(List<>) ||
            definition == typeof(HashSet<>) || definition == typeof(Queue<>) || definition == typeof(Nullable<>)) &&
           IsSupportedNonGeneric(definition, targetFramework);

    internal static bool IsSupportedDelegateSignature(Type type, string? targetFramework = null)
    {
        if (!typeof(MulticastDelegate).IsAssignableFrom(type) ||
            type == typeof(MulticastDelegate) ||
            type == typeof(Delegate) ||
            type.ContainsGenericParameters ||
            !IsSupportedSignatureType(type, targetFramework))
            return false;

        var invoke = type.GetMethod("Invoke", BindingFlags.Public | BindingFlags.Instance);
        return invoke is not null &&
               IsSupportedSignatureType(invoke.ReturnType, targetFramework) &&
               invoke.GetParameters().All(parameter =>
                   !parameter.IsOut &&
                   !parameter.ParameterType.IsByRef &&
                   IsSupportedSignatureType(parameter.ParameterType, targetFramework));
    }

    private static bool IsSupportedSignatureType(Type type, string? targetFramework)
    {
        if (type.IsByRef || type.IsPointer || type.ContainsGenericParameters)
            return false;
        if (type.IsArray)
            return type.GetArrayRank() == 1 && IsSupportedSignatureType(type.GetElementType()!, targetFramework);
        if (!type.IsConstructedGenericType)
            return IsSupportedNonGeneric(type, targetFramework);
        return IsSupportedNonGeneric(type.GetGenericTypeDefinition(), targetFramework) &&
               type.GetGenericArguments().All(argument => IsSupportedSignatureType(argument, targetFramework));
    }

    private static bool IsSupportedNonGeneric(Type type, string? targetFramework)
    {
        var location = type.Assembly.Location;
        if (string.IsNullOrWhiteSpace(location))
            return type.Assembly == typeof(object).Assembly;
        var runtimeDirectory = Path.GetFullPath(RuntimeEnvironment.GetRuntimeDirectory())
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!PowerShellCompilationPathSafety.PathStartsWith(
                Path.GetFullPath(location),
                runtimeDirectory) && !IsFrameworkRuntimeAssembly(type.Assembly, location))
            return false;
        if (string.IsNullOrWhiteSpace(targetFramework))
            return true;

        var fullName = type.FullName;
        return !string.IsNullOrWhiteSpace(fullName) && GetTargetTypes(targetFramework!).Contains(fullName!);
    }

    private static bool IsFrameworkRuntimeAssembly(Assembly assembly, string location)
    {
#if NETFRAMEWORK
        // Desktop hosts load framework assemblies from the GAC as well as Framework64.
        // Match an implicit approved reference identity rather than trusting arbitrary GAC types.
        if (!assembly.GlobalAssemblyCache ||
            !PowerShellCompilationPathSafety.PathStartsWith(Path.GetFullPath(location),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                    "Microsoft.NET", "assembly") + Path.DirectorySeparatorChar) ||
            !Net472ImplicitReferenceAssemblies.Contains(Path.GetFileName(location), StringComparer.OrdinalIgnoreCase))
            return false;
        var referenceRoot = ResolveNet472ReferenceDirectory();
        if (referenceRoot is null) return false;
        var referencePath = Path.Combine(referenceRoot, Path.GetFileName(location));
        if (!File.Exists(referencePath)) return false;
        var expected = AssemblyName.GetAssemblyName(referencePath);
        var actual = assembly.GetName();
        var expectedToken = expected.GetPublicKeyToken();
        return string.Equals(actual.Name, expected.Name, StringComparison.OrdinalIgnoreCase) &&
               actual.Version == expected.Version && expectedToken is { Length: > 0 } &&
               expectedToken.SequenceEqual(actual.GetPublicKeyToken() ?? Array.Empty<byte>());
#else
        return false;
#endif
    }

    private static HashSet<string> GetTargetTypes(string targetFramework)
        => TargetTypes.GetOrAdd(
            targetFramework,
            static framework => new Lazy<HashSet<string>>(
                () => ReadTargetTypes(framework),
                LazyThreadSafetyMode.ExecutionAndPublication)).Value;

    private static HashSet<string> ReadTargetTypes(string targetFramework)
    {
        var types = new HashSet<string>(StringComparer.Ordinal);
        foreach (var path in GetReferenceAssemblyPaths(targetFramework))
        {
            try
            {
                using var stream = File.OpenRead(path);
                using var pe = new PEReader(stream);
                if (!pe.HasMetadata)
                    continue;
                var reader = pe.GetMetadataReader();
                foreach (var handle in reader.TypeDefinitions)
                {
                    var name = GetTypeDefinitionName(reader, handle);
                    if (!string.IsNullOrWhiteSpace(name) && !name.EndsWith(".<Module>", StringComparison.Ordinal))
                        types.Add(name);
                }
                foreach (var handle in reader.ExportedTypes)
                {
                    var name = GetExportedTypeName(reader, handle);
                    if (!string.IsNullOrWhiteSpace(name))
                        types.Add(name);
                }
            }
            catch (BadImageFormatException)
            {
                // Native or otherwise non-managed reference assets cannot contribute CLR types.
            }
        }
        return types;
    }

    internal static bool TryResolveEnumMember(
        Type enumType,
        string memberName,
        string? targetFramework,
        out object? value)
    {
        value = null;
        if (!enumType.IsEnum || string.IsNullOrWhiteSpace(memberName))
            return false;
        if (string.IsNullOrWhiteSpace(targetFramework))
        {
            var hostMatches = Enum.GetNames(enumType)
                .Where(name => name.Equals(memberName, StringComparison.OrdinalIgnoreCase))
                .Take(2)
                .ToArray();
            if (hostMatches.Length != 1)
                return false;
            value = Enum.Parse(enumType, hostMatches[0], ignoreCase: false);
            return true;
        }

        var fullName = enumType.FullName;
        if (string.IsNullOrWhiteSpace(fullName))
            return false;
        var matches = new List<object>();
        foreach (var path in GetReferenceAssemblyPaths(targetFramework!))
        {
            try
            {
                using var stream = File.OpenRead(path);
                using var pe = new PEReader(stream);
                if (!pe.HasMetadata)
                    continue;
                var reader = pe.GetMetadataReader();
                foreach (var handle in reader.TypeDefinitions)
                {
                    if (!GetTypeDefinitionName(reader, handle).Equals(fullName, StringComparison.Ordinal))
                        continue;
                    var definition = reader.GetTypeDefinition(handle);
                    var memberHandles = definition.GetFields()
                        .Where(fieldHandle =>
                        {
                            var field = reader.GetFieldDefinition(fieldHandle);
                            var attributes = field.Attributes;
                            return (attributes & (FieldAttributes.Public | FieldAttributes.Static | FieldAttributes.Literal)) ==
                                   (FieldAttributes.Public | FieldAttributes.Static | FieldAttributes.Literal) &&
                                   reader.GetString(field.Name).Equals(memberName, StringComparison.OrdinalIgnoreCase);
                        })
                        .Take(2)
                        .ToArray();
                    if (memberHandles.Length != 1 ||
                        !TryReadEnumConstant(reader, memberHandles[0], Enum.GetUnderlyingType(enumType), out var resolved))
                        return false;
                    matches.Add(resolved!);
                }
            }
            catch (BadImageFormatException)
            {
                // Native or otherwise non-managed reference assets cannot contribute enum members.
            }
        }
        if (matches.Count != 1)
            return false;
        value = Enum.ToObject(enumType, matches[0]);
        return true;
    }

    private static bool TryReadEnumConstant(
        MetadataReader reader,
        FieldDefinitionHandle fieldHandle,
        Type expectedUnderlyingType,
        out object? value)
    {
        value = null;
        var constantHandle = reader.GetFieldDefinition(fieldHandle).GetDefaultValue();
        if (constantHandle.IsNil)
            return false;
        var constant = reader.GetConstant(constantHandle);
        var blob = reader.GetBlobReader(constant.Value);
        value = constant.TypeCode switch
        {
            ConstantTypeCode.SByte => unchecked((sbyte)blob.ReadByte()),
            ConstantTypeCode.Byte => blob.ReadByte(),
            ConstantTypeCode.Int16 => blob.ReadInt16(),
            ConstantTypeCode.UInt16 => blob.ReadUInt16(),
            ConstantTypeCode.Int32 => blob.ReadInt32(),
            ConstantTypeCode.UInt32 => blob.ReadUInt32(),
            ConstantTypeCode.Int64 => blob.ReadInt64(),
            ConstantTypeCode.UInt64 => blob.ReadUInt64(),
            _ => null
        };
        return value is not null && value.GetType() == expectedUnderlyingType;
    }

    internal static string[] GetReferenceAssemblyPaths(string targetFramework)
    {
        var referenceDirectory = ResolveReferenceDirectory(targetFramework)
            ?? throw MissingReferencePack(targetFramework);
        return (targetFramework.Equals("net472", StringComparison.OrdinalIgnoreCase)
                ? Net472ImplicitReferenceAssemblies.Select(name => Path.Combine(referenceDirectory, name)).Where(File.Exists)
                : Directory.EnumerateFiles(referenceDirectory, "*.dll", SearchOption.TopDirectoryOnly))
            .OrderBy(static path => path, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    internal static string[] GetTargetRuntimeAssemblyPaths(string targetFramework)
    {
        var referenceDirectory = ResolveReferenceDirectory(targetFramework)
            ?? throw MissingReferencePack(targetFramework);
        return Directory.EnumerateFiles(
                referenceDirectory,
                "*.dll",
                targetFramework.Equals("net472", StringComparison.OrdinalIgnoreCase)
                    ? SearchOption.AllDirectories
                    : SearchOption.TopDirectoryOnly)
            .OrderBy(static path => path, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    internal static PowerShellCompilationPrerequisiteException MissingReferencePack(string targetFramework)
        => new("referencePack", $"Reference assemblies for target framework '{targetFramework}' could not be located.",
            targetFramework.Equals("net472", StringComparison.OrdinalIgnoreCase)
                ? "Restore Microsoft.NETFramework.ReferenceAssemblies for net472 or install the .NET Framework 4.7.2 targeting pack on Windows."
                : "Install the .NET 10 SDK for this machine. A runtime-only installation does not include reference assemblies.");

    private static string? ResolveReferenceDirectory(string targetFramework)
    {
        if (targetFramework.Equals("net472", StringComparison.OrdinalIgnoreCase))
            return ResolveNet472ReferenceDirectory();
        if (!PowerShellCompilationTargetFrameworkPolicy.IsModern(targetFramework))
            return null;

        var dotnetRoot = ResolveDotNetRoot();
        if (dotnetRoot is null)
            return null;
        var packRoot = Path.Combine(dotnetRoot, "packs", "Microsoft.NETCore.App.Ref");
        if (!Directory.Exists(packRoot))
            return null;
        var targetVersion = targetFramework.Substring(3);
        var targetMajor = Version.Parse(targetVersion).Major;
        return Directory.EnumerateDirectories(packRoot)
            .Select(path => new { Path = path, Version = ParseVersion(Path.GetFileName(path)) })
            .Where(item => item.Version is not null && item.Version.Major == targetMajor)
            .OrderByDescending(item => item.Version)
            .Select(item => Path.Combine(item.Path, "ref", targetFramework))
            .FirstOrDefault(Directory.Exists);
    }

    private static string? ResolveNet472ReferenceDirectory()
    {
        var packageRoot = Environment.GetEnvironmentVariable("NUGET_PACKAGES");
        if (string.IsNullOrWhiteSpace(packageRoot))
            packageRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".nuget", "packages");
        var root = Path.Combine(packageRoot!, "microsoft.netframework.referenceassemblies.net472");
        if (Directory.Exists(root))
        {
            var fromPackage = Directory.EnumerateDirectories(root)
                .Select(path => new { Path = path, Version = ParseVersion(Path.GetFileName(path)) })
                .Where(item => item.Version is not null)
                .OrderByDescending(item => item.Version)
                .Select(item => Path.Combine(item.Path, "build", ".NETFramework", "v4.7.2"))
                .FirstOrDefault(Directory.Exists);
            if (fromPackage is not null)
                return fromPackage;
        }

        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            var programFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
            var installed = Path.Combine(programFilesX86, "Reference Assemblies", "Microsoft", "Framework", ".NETFramework", "v4.7.2");
            if (Directory.Exists(installed))
                return installed;
        }
        return null;
    }

    private static string? ResolveDotNetRoot()
    {
        var host = PowerShellCompilationSdkProcessEnvironment.FindDotNetHost();
        return host is null ? null : ResolveDotNetRoot(null, new[] { Path.GetDirectoryName(host)! });
    }

    internal static string? ResolveDotNetRoot(
        string? configured,
        IEnumerable<string> pathDirectories,
        Func<string, string?>? sdkListProbe = null)
    {
        var configuredRoot = NormalizeDotNetRoot(configured);
        if (configuredRoot is not null)
            return configuredRoot;
        var executable = RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? "dotnet.exe" : "dotnet";
        foreach (var directory in pathDirectories)
        {
            try
            {
                var candidate = Path.Combine(directory.Trim().Trim('"'), executable);
                if (!File.Exists(candidate))
                    continue;
                var directRoot = NormalizeDotNetRoot(Path.GetDirectoryName(Path.GetFullPath(candidate)));
                if (directRoot is not null)
                    return directRoot;
#if NET8_0_OR_GREATER
                var target = new FileInfo(candidate).ResolveLinkTarget(returnFinalTarget: true);
                var linkedRoot = NormalizeDotNetRoot(target is null ? null : Path.GetDirectoryName(target.FullName));
                if (linkedRoot is not null)
                    return linkedRoot;
#endif
                var probedRoot = ResolveDotNetRootFromSdkList((sdkListProbe ?? ProbeDotNetSdkList)(candidate));
                if (probedRoot is not null)
                    return probedRoot;
            }
            catch
            {
                // Ignore malformed PATH entries and continue to the next candidate.
            }
        }
        return null;
    }

    private static string? ProbeDotNetSdkList(string executable)
    {
        var result = new ProcessRunner().RunAsync(new ProcessRunRequest(
                executable,
                Environment.CurrentDirectory,
                new[] { "--list-sdks" },
                TimeSpan.FromSeconds(10)))
            .GetAwaiter()
            .GetResult();
        return result.Succeeded ? result.StdOut : null;
    }

    private static string? ResolveDotNetRootFromSdkList(string? output)
    {
        if (string.IsNullOrWhiteSpace(output))
            return null;
        foreach (var line in Enumerable.Reverse(output!.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)))
        {
            var closeBracket = line.LastIndexOf(']');
            var openBracket = closeBracket > 0 ? line.LastIndexOf('[', closeBracket) : -1;
            if (openBracket < 0 || closeBracket <= openBracket + 1)
                continue;
            var sdkDirectory = line.Substring(openBracket + 1, closeBracket - openBracket - 1).Trim();
            var root = NormalizeDotNetRoot(Path.GetFullPath(Path.Combine(sdkDirectory, "..")));
            if (root is not null)
                return root;
        }
        return null;
    }

    private static string? NormalizeDotNetRoot(string? candidate)
    {
        if (string.IsNullOrWhiteSpace(candidate))
            return null;
        var root = Path.GetFullPath(candidate);
        return Directory.Exists(Path.Combine(root, "packs", "Microsoft.NETCore.App.Ref")) ? root : null;
    }

    private static Version? ParseVersion(string value)
        => Version.TryParse(value.Split('-')[0], out var version) ? version : null;

    internal static string GetTypeDefinitionName(MetadataReader reader, TypeDefinitionHandle handle)
    {
        var definition = reader.GetTypeDefinition(handle);
        var name = reader.GetString(definition.Name);
        var declaring = definition.GetDeclaringType();
        if (!declaring.IsNil)
            return GetTypeDefinitionName(reader, declaring) + "+" + name;
        var @namespace = reader.GetString(definition.Namespace);
        return string.IsNullOrEmpty(@namespace) ? name : @namespace + "." + name;
    }

    internal static string GetExportedTypeName(MetadataReader reader, ExportedTypeHandle handle)
    {
        var exported = reader.GetExportedType(handle);
        var name = reader.GetString(exported.Name);
        if (exported.Implementation.Kind == HandleKind.ExportedType)
            return GetExportedTypeName(reader, (ExportedTypeHandle)exported.Implementation) + "+" + name;
        var @namespace = reader.GetString(exported.Namespace);
        return string.IsNullOrEmpty(@namespace) ? name : @namespace + "." + name;
    }

    internal static string GetTypeReferenceName(MetadataReader reader, TypeReferenceHandle handle)
    {
        var reference = reader.GetTypeReference(handle);
        var name = reader.GetString(reference.Name);
        if (reference.ResolutionScope.Kind == HandleKind.TypeReference)
            return GetTypeReferenceName(reader, (TypeReferenceHandle)reference.ResolutionScope) + "+" + name;
        var @namespace = reader.GetString(reference.Namespace);
        return string.IsNullOrEmpty(@namespace) ? name : @namespace + "." + name;
    }
}
