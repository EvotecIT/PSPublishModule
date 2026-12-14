namespace PowerForge;

/// <summary>Evaluates requested functions against final artifact decisions, including shaping fallbacks.</summary>
internal static class PowerShellFunctionRequirements
{
    internal static string[] Normalize(string[] names)
    {
        if (names is null || names.Any(string.IsNullOrWhiteSpace))
            throw new ArgumentException("Required typed functions must have non-empty names.", nameof(names));
        return names.Select(static name => name.Trim()).Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(static name => name, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    internal static string[] FindProblems(string[] names, PowerShellCompilationUnitDispositionLedger ledger)
    {
        var required = Normalize(names);
        if (required.Length == 0) return Array.Empty<string>();
        var functions = ledger.Entries.Where(static entry => entry.Kind == PowerShellCompilationUnitKind.Function)
            .ToLookup(static entry => entry.Name, StringComparer.OrdinalIgnoreCase);
        var problems = new List<string>();
        foreach (var name in required)
        {
            var entries = functions[name].Take(2).ToArray();
            if (entries.Length == 0)
                problems.Add($"Required typed function '{name}' was not found.");
            else if (entries.Length > 1)
                problems.Add($"Required typed function '{name}' has multiple declarations.");
            else
            {
                var unit = entries[0];
                if (!unit.EmittedClrMethod || unit.RuntimeRouted || unit.ShapingFallback || unit.Rejected || unit.Omitted)
                    problems.Add($"Required typed function '{name}' needs a complete CLR body without hosted routing ({unit.RelativePath}, line {unit.StartLine}).");
            }
        }
        return problems.ToArray();
    }
}
