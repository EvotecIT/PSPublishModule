using System.Text.Json;
using System.Text.Json.Serialization;

namespace PowerForge;

/// <summary>Reads and writes the dependency review exchanged between compiler hosts.</summary>
public static class PowerShellCompilationReviewFile
{
    /// <summary>Reads a review file for a later build against the selected source and target.</summary>
    public static PowerShellCompilationReview Read(string path)
    {
        return JsonSerializer.Deserialize(File.ReadAllText(path), PowerShellCompilationReviewJsonContext.Default.PowerShellCompilationReview)
               ?? throw new InvalidDataException("The dependency review was empty.");
    }

    /// <summary>Verifies a saved review against a newly checked selection without building.</summary>
    public static void EnsureMatches(PowerShellCompilationReview saved, PowerShellCompilationReview current)
    {
        if (saved is null) throw new ArgumentNullException(nameof(saved));
        if (current is null) throw new ArgumentNullException(nameof(current));
        if (!saved.IsSupported || saved.Target is null || saved.DependencyLock is null ||
            !current.IsSupported || current.Target is null || current.DependencyLock is null)
            throw new InvalidDataException("The dependency review must contain a supported target and dependency lock.");

        if (!PowerShellFunctionRequirements.Normalize(saved.RequiredTypedFunctions).SequenceEqual(
                PowerShellFunctionRequirements.Normalize(current.RequiredTypedFunctions), StringComparer.OrdinalIgnoreCase))
            throw new InvalidOperationException("The required typed functions differ from the saved review. Review the current selection before building.");

        var savedTarget = PowerShellCompilationTargetContractService.Normalize(saved.Target.Copy());
        var currentTarget = PowerShellCompilationTargetContractService.Normalize(current.Target.Copy());
        if (!string.Equals(savedTarget.ContractSha256, currentTarget.ContractSha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The saved review is for a different target. Select the reviewed target or create a new review.");
        PowerShellCompilationDependencyLockHasher.EnsureValid(saved.DependencyLock, nameof(saved));
        if (!string.Equals(saved.DependencyLock.LockSha256, current.DependencyLock.LockSha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The dependencies differ from the saved review. Review the current dependencies before building.");
    }

    /// <summary>Creates a review file without overwriting an existing file or changing module inputs.</summary>
    public static void Write(string path, PowerShellCompilationReview review, string? moduleSourceDirectory)
    {
        if (review is null) throw new ArgumentNullException(nameof(review));
        var fullPath = Path.GetFullPath(path);
        if (moduleSourceDirectory is not null)
        {
#if NET472
            const string linkError = "Save the review through a path without symbolic links or junctions.";
            PowerShellCompilationPathSafety.EnsureNoLinksInExistingAncestors(moduleSourceDirectory, linkError);
            PowerShellCompilationPathSafety.EnsureNoLinksInExistingAncestors(fullPath, linkError);
#endif
            var sourceDirectory = ComparableDirectory(PathLinks.ResolvePhysicalPath(moduleSourceDirectory))
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var physicalDirectory = PathLinks.ResolvePhysicalPath(Path.GetDirectoryName(fullPath)!);
            fullPath = Path.Combine(physicalDirectory, Path.GetFileName(fullPath));
            var comparableDirectory = ComparableDirectory(physicalDirectory);
            if (PowerShellCompilationPathSafety.PathEquals(comparableDirectory, sourceDirectory) ||
                PowerShellCompilationPathSafety.PathStartsWith(comparableDirectory, sourceDirectory + Path.DirectorySeparatorChar))
                throw new ArgumentException("Save the review outside the module source directory so it does not change the reviewed dependency inventory.", nameof(path));
        }

        var content = JsonSerializer.SerializeToUtf8Bytes(review, PowerShellCompilationReviewJsonContext.Default.PowerShellCompilationReview);
        PowerShellCompilationPathSafety.WriteNewFile(fullPath, content);
    }

    private static string ComparableDirectory(string path)
    {
        if (!RuntimePlatform.IsWindows) return path;
        // Win32 device and extended DOS/UNC paths can name the same directory.
        if (path.StartsWith(@"\\.\", StringComparison.Ordinal))
            path = @"\\?\" + path.Substring(4);
        return WindowsNativePath.GetLongPath(path);
    }
}

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    PropertyNameCaseInsensitive = true,
    ReadCommentHandling = JsonCommentHandling.Skip,
    AllowTrailingCommas = true,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    UseStringEnumConverter = true)]
[JsonSerializable(typeof(PowerShellCompilationReview))]
internal partial class PowerShellCompilationReviewJsonContext : JsonSerializerContext
{
}
