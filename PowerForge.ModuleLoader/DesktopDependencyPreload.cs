#if NETFRAMEWORK
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;

namespace PowerForge.ModuleLoader.V4;

/// <summary>Loads the generated Windows PowerShell payload in its build-time dependency order.</summary>
public static class DesktopDependencyPreload
{
    /// <summary>Preloads dependencies and leaves missing export assemblies for the individual module imports to report.</summary>
    public static void Load(string moduleRoot, string[]? libraries, string[]? exportLibraries)
    {
        if (libraries is not { Length: > 0 })
            return;

        var exports = new HashSet<string>(exportLibraries ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase);
        foreach (var library in libraries)
        {
            var path = Path.Combine(moduleRoot, library);
            if (exports.Contains(library) && !File.Exists(path))
                continue;

            Assembly.LoadFrom(path);
        }
    }
}
#endif
