namespace PowerForge.Tests;

public sealed partial class PowerShellCompilationSemanticOracleTests
{
    [PinnedSemanticHostFact]
    public void StrictProcessWithoutBeginMatchesBothHosts()
    {
        CompareStrictStreamingCases(
            ("ProcessOnly", """
                function Show-Value {
                    [CmdletBinding()][OutputType([string])]param([Parameter(ValueFromPipeline)][int]$Value)
                    process { "$Value" }
                }
                1,2,3 | Show-Value
                """));
    }
}
