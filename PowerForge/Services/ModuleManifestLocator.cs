using System;
using System.IO;
using System.Linq;

namespace PowerForge;

/// <summary>
/// Finds the manifest of an installed or unpacked module when its folder also holds other <c>.psd1</c> files.
/// </summary>
internal static class ModuleManifestLocator
{
    /// <summary>
    /// Returns the module manifest in <paramref name="moduleBase"/>, or <c>null</c> when the folder has no <c>.psd1</c> file.
    /// </summary>
    /// <param name="moduleBase">Module folder, with or without a version folder at the end.</param>
    /// <param name="moduleName">Module name when the caller already knows it.</param>
    internal static string? Find(string moduleBase, string? moduleName = null)
    {
        var candidates = Directory.GetFiles(moduleBase, "*.psd1", SearchOption.TopDirectoryOnly)
            .OrderBy(static path => path, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (candidates.Length < 2)
            return candidates.FirstOrDefault();

        var folder = new DirectoryInfo(moduleBase);
        // Installed modules usually sit in <Name>\<Version>, where the parent folder carries the name.
        var folderName = Version.TryParse(folder.Name.Split('-')[0], out _) ? folder.Parent?.Name : folder.Name;
        var names = new[] { moduleName, folderName };
        foreach (var name in names.Where(static name => !string.IsNullOrWhiteSpace(name)))
        {
            var named = candidates.FirstOrDefault(path =>
                string.Equals(Path.GetFileNameWithoutExtension(path), name, StringComparison.OrdinalIgnoreCase));
            if (named != null)
                return named;
        }

        // A source folder can have any name; the manifest then shares its name with the script module.
        return candidates.FirstOrDefault(static path => File.Exists(Path.ChangeExtension(path, ".psm1")))
               ?? candidates[0];
    }
}
