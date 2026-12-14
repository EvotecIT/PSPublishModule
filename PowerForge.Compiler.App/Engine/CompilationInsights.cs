namespace PowerForge.Compiler.App.Engine;

/// <summary>One decision in the compiler's final plan, including hosted work inside generated methods.</summary>
public sealed record UnitDecision(string Name, string Location, string Route, string Details, int Crossings)
{
    internal static UnitDecision From(string file, PowerShellCompilationUnitExplanation unit)
    {
        var route = unit switch
        {
            { Omitted: true } => "Omitted",
            { Rejected: true } or { Decision: PowerShellCompilationDecisionKind.Rejected } => "Blocked",
            { Emitted: true, Decision: PowerShellCompilationDecisionKind.RuntimeFallback } or
            { Emitted: true, BoundaryCrossings: > 0 } or { Emitted: true, UsesNativeFunctionBinding: true }
                or { Emitted: true, RuntimeCommandRegions: > 0 } => ".NET with PowerShell",
            { Emitted: true } => ".NET",
            { PromotedTypedRegions: > 0 } => "PowerShell with .NET helpers",
            { RetainedHostedSource: true } or { Decision: PowerShellCompilationDecisionKind.RuntimeFallback } => "PowerShell",
            _ => "Eligible for .NET"
        };
        var details = new List<string>();
        if (unit.BoundaryCrossings > 0) details.Add($"PowerShell crossings: {unit.BoundaryCrossings}");
        if (unit.UsesNativeFunctionBinding) details.Add("PowerShell parameter binding");
        if (unit.RuntimeCommandRegions > 0) details.Add($"Hosted command regions: {unit.RuntimeCommandRegions}");
        if (unit.ModuleStateReadBoundaryCrossings + unit.ModuleStateWriteBoundaryCrossings > 0)
            details.Add($"Module state: {unit.ModuleStateReadBoundaryCrossings} reads, {unit.ModuleStateWriteBoundaryCrossings} writes");
        if (unit.PromotedTypedRegions > 0) details.Add($"Compiled regions: {unit.PromotedTypedRegions}");
        if (unit.Causes.FirstOrDefault() is { } cause)
            details.Add(CompilerMessages.Describe(cause.Message));
        return new UnitDecision(unit.Kind == PowerShellCompilationUnitKind.Script ? "Script body" : unit.Name,
            unit.StartLine > 0 ? $"{file}:{unit.StartLine}" : file, route, string.Join(" · ", details), unit.BoundaryCrossings);
    }
}

internal sealed record CompilationInsights(IReadOnlyList<UnitDecision> Units, string Advice)
{
    internal static CompilationInsights Empty { get; } = new(Array.Empty<UnitDecision>(), string.Empty);

    internal static CompilationInsights From(PowerShellCompilationCheckResult check)
    {
        if (check.Explanation is not { } explanation) return Empty;
        var units = explanation.Files.SelectMany(file => file.Units.Select(unit => UnitDecision.From(file.RelativePath, unit)))
            .OrderByDescending(static unit => unit.Crossings).ToArray();
        var advice = check.Recommendation switch
        {
            { Action: "ResolveDiagnostics" } => "Resolve the blockers in Problems before measuring performance.",
            { Action: "KeepHosted" } => "Hybrid found no eligible units. Compare with the original PowerShell workload.",
            { Action: "CoarsenBoundaryOrKeepHosted", BoundaryProfile: { } profile } =>
                $"Measured crossing overhead for {profile.Workload}: {profile.EstimatedOverheadRatio:P0}. Try batching calls or keeping them in PowerShell.",
            { Action: "MeasureStrictManaged" } when units.All(static unit => unit.Crossings == 0) =>
                "Compare Hybrid with an eligible Strict build using the same workload.",
            { Action: "ValidateExperimentalTarget" } => "Measure startup and execution on the intended target before using this preview.",
            _ when units.FirstOrDefault() is { Crossings: > 0 } => "Profile frequently called functions that switch between .NET and PowerShell.",
            _ => "Compare startup and execution with the original workload."
        };
        return new CompilationInsights(units, check.Recommendation?.BoundaryProfile is null
            ? $"Static analysis only. {advice}" : advice);
    }
}

internal static class CompilerMessages
{
    internal static string Describe(string message) => message switch
    {
        "Expression 'PipelineAst' is not yet represented by the bound pipeline." =>
            "This mode cannot compile one or more pipeline stages. Check the commands and the type of the input collection.",
        "Strict streaming pipeline lowering requires a one-dimensional, statically typed stable-scalar array." =>
            "Strict needs a one-dimensional array with a known scalar element type. Check whether an explicit type such as [int[]] preserves your script’s behavior.",
        "The semantic pipeline did not produce a lowered compilation contract." =>
            "The compiler could not generate code for this unit. Check its other reported problems first.",
        _ when message.StartsWith("Dot-source expression at ", StringComparison.Ordinal) &&
            message.EndsWith("for portable staging.", StringComparison.Ordinal) =>
            "The compiler cannot determine what this dot-source loads. For a file, use a literal path relative to $PSScriptRoot.",
        _ when message.StartsWith("Command invocation '", StringComparison.Ordinal) &&
            message.EndsWith(" binding context.", StringComparison.Ordinal) &&
            message.IndexOf(" is owned by semantic provider ", StringComparison.Ordinal) is var separator && separator > 0 =>
            $"{message[..separator]} needs PowerShell support in this expression.",
        _ => message.Replace("'-questionquestionequals'", "'??='", StringComparison.OrdinalIgnoreCase)
            .Replace("'-questionquestion'", "'??'", StringComparison.OrdinalIgnoreCase)
            .Replace("has no typed semantic binder for this target.", "cannot be compiled for this target.", StringComparison.Ordinal)
    };
}
