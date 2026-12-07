namespace PowerForge;

/// <summary>Observed semantic and performance results for one installed artifact and unchanged reference workload.</summary>
public sealed class PowerShellCompilationWorkloadProfile
{
    /// <summary>Workload profile schema version.</summary>
    public int SchemaVersion { get; set; } = 1;

    /// <summary>Stable identifier of the tested entry path and inputs.</summary>
    public string Workload { get; set; } = string.Empty;

    /// <summary>Runtime identifier on which the observations were made.</summary>
    public string RuntimeIdentifier { get; set; } = string.Empty;

    /// <summary>Canonical hash of the selected compiler target contract.</summary>
    public string TargetContractSha256 { get; set; } = string.Empty;

    /// <summary>Artifact-set hash from the successful project test receipt.</summary>
    public string ArtifactSetSha256 { get; set; } = string.Empty;

    /// <summary>Evidence hash from the successful project test receipt.</summary>
    public string TestEvidenceSha256 { get; set; } = string.Empty;

    /// <summary>Exact reference host versions used to compare the artifact with unchanged PowerShell source.</summary>
    public string[] ReferenceHostVersions { get; set; } = Array.Empty<string>();

    /// <summary>Number of declared source cases that matched the installed program.</summary>
    public int MatchedCases { get; set; }

    /// <summary>Number of declared source cases with different observations.</summary>
    public int DifferentCases { get; set; }

    /// <summary>Number of declared source cases skipped.</summary>
    public int SkippedCases { get; set; }

    /// <summary>Number of matched cases observed entering an emitted CLR method.</summary>
    public int EmittedCases { get; set; }

    /// <summary>Number of matched cases also executed without an installed PowerShell or .NET runtime.</summary>
    public int RuntimeFreeCases { get; set; }

    /// <summary>Independent timing comparisons against the verified workload, including their recorded budgets.</summary>
    public PowerShellCompilationWorkloadTiming[] Timing { get; set; } = Array.Empty<PowerShellCompilationWorkloadTiming>();
}

/// <summary>Measured throughput, startup and allocation outcomes for one controlled comparison.</summary>
public sealed class PowerShellCompilationWorkloadTiming
{
    /// <summary>Lower confidence bound of the artifact-to-source warm throughput ratio.</summary>
    public double? WarmThroughputLowerBound { get; set; }

    /// <summary>95th percentile of the artifact's first import or startup time in milliseconds.</summary>
    public double? FirstStartP95Milliseconds { get; set; }

    /// <summary>Declared first import or startup budget in milliseconds.</summary>
    public double? FirstStartBudgetMilliseconds { get; set; }

    /// <summary>Measured median artifact-to-source warm allocation ratio.</summary>
    public double? WarmAllocationRatio { get; set; }
}
