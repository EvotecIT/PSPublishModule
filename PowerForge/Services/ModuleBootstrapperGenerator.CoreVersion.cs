using System;
using System.Collections.Generic;
using System.Linq;

namespace PowerForge;

internal static partial class ModuleBootstrapperGenerator
{
    /// <summary>
    /// Resolves the lowest PowerShell 7 release the module's binaries can run on.
    /// </summary>
    /// <remarks>
    /// A configured value wins. Otherwise the lowest shipped Core target framework decides, because the bootstrapper
    /// picks the highest payload the running .NET supports: a module built for net8.0 and net10.0 still loads on 7.4.
    /// A netstandard payload runs on every PowerShell 7 release, so it needs no check.
    /// </remarks>
    /// <param name="targetFrameworks">Target frameworks the module is built for.</param>
    /// <param name="configuredMinimum">Minimum from the build configuration, such as "7.4".</param>
    /// <returns>The minimum version, or null when no check is needed.</returns>
    internal static Version? ResolveMinimumCorePowerShellVersion(IReadOnlyList<string>? targetFrameworks, string? configuredMinimum)
    {
        if (!string.IsNullOrWhiteSpace(configuredMinimum))
        {
            if (!Version.TryParse(configuredMinimum!.Trim(), out var configured) || configured.Major < 6)
                throw new InvalidOperationException(
                    $"MinimumCorePowerShellVersion '{configuredMinimum}' is not a PowerShell 7 version. Use a value such as '7.4' or '7.6'.");
            return configured;
        }

        var frameworks = (targetFrameworks ?? Array.Empty<string>())
            .Where(static framework => !string.IsNullOrWhiteSpace(framework))
            .Select(static framework => framework.Trim())
            .ToArray();
        if (frameworks.Any(static framework => framework.StartsWith("netstandard", StringComparison.OrdinalIgnoreCase)))
            return null;

        Version? lowestRuntime = null;
        foreach (var framework in frameworks)
        {
            if (!ModuleBinaryPayloadLayout.IsCoreFramework(framework) ||
                !ModuleBinaryPayloadLayout.TryParseModernFrameworkVersion(framework, out var runtime))
                continue;
            if (lowestRuntime is null || runtime < lowestRuntime)
                lowestRuntime = runtime;
        }

        return lowestRuntime is null ? null : MapRuntimeToPowerShell(lowestRuntime);
    }

    /// <summary>
    /// Maps a .NET runtime to the first PowerShell 7 release built on it: .NET 5 is 7.1, .NET 6 is 7.2 and so on
    /// up to .NET 10 for 7.6. .NET Core 3.1 (7.0) and older need no check.
    /// </summary>
    private static Version? MapRuntimeToPowerShell(Version runtime)
        => runtime.Major >= 5 ? new Version(7, runtime.Major - 4) : null;

    private static string BuildCoreVersionCheckBlock(string moduleName, Version? minimum, bool supportsWindowsPowerShell)
    {
        if (minimum is null)
            return string.Empty;

        var normalized = new Version(minimum.Major, minimum.Minor, Math.Max(minimum.Build, 0));
        return RenderModuleBootstrapperTemplate(
            "CoreVersionCheck",
            "Scripts/ModuleBootstrapper/CoreVersionCheck.Template.ps1",
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["ModuleName"] = EscapePsSingleQuoted(moduleName),
                ["MinimumVersion"] = normalized.ToString(3),
                ["MinimumVersionLabel"] = minimum.Build > 0 ? normalized.ToString(3) : normalized.ToString(2),
                ["DesktopNote"] = supportsWindowsPowerShell ? " Windows PowerShell 5.1 is also supported." : string.Empty
            }).TrimEnd();
    }

    private static bool SupportsWindowsPowerShell(IReadOnlyList<string>? targetFrameworks)
        => (targetFrameworks ?? Array.Empty<string>())
            .Where(static framework => !string.IsNullOrWhiteSpace(framework))
            .Any(static framework => !ModuleBinaryPayloadLayout.IsCoreFramework(framework) ||
                                     framework.Trim().StartsWith("netstandard", StringComparison.OrdinalIgnoreCase));
}
