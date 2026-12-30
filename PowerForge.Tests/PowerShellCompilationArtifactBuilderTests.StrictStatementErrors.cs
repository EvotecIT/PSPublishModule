using PowerForge;
using Xunit;

namespace PowerForge.Tests;

public sealed partial class PowerShellCompilationArtifactBuilderTests
{
    // The expected output was observed in Windows PowerShell 5.1 and PowerShell 7.6.
    private const string ResumeScript = """
        function Get-Number([string] $Text) { [int] $value = 1; $value = [int]::Parse($Text); return $value }
        function Get-Nothing { [OutputType([int])] param() return [int]::Parse('x') }
        [int] $kept = 5
        $kept = [int]::Parse('x'); "kept $kept"
        [int] $zero = 0
        $kept = 10 % $zero; "remainder $kept"
        [int] $large = 2147483647
        $large = $large + 1; "overflow $large"
        if ([int]::Parse('x') -gt 1) { 'then' } else { 'else' }
        [string[]] $texts = '7', 'x', '9'
        foreach ($text in $texts) { $parsed = [int]::Parse($text); "loop $parsed" }
        [int] $result = Get-Number 'x'
        "function $result"
        $result = Get-Nothing
        "nothing $result"
        "text [$([int]::Parse('x'))]"
        $content = [System.IO.File]::ReadAllText('missing-file-for-statement-errors')
        "unassigned [$content]"
        'done'
        """;

    private const string HandlerScript = """
        function Set-Number { [int] $value = 1; $value = [int]::Parse('x'); 'not reached' }
        [int] $number = 0
        try { Set-Number } catch { 'caught' }
        try { 'body'; $number = [int]::Parse('x'); 'not reached' } finally { 'finally' }
        try { $number = [int]::Parse('x') } catch [System.IO.IOException] { 'not reached' }
        try { $number = [int]::Parse('x') } catch { 'handler'; $number = [int]::Parse('x'); 'not reached' } finally { $number = [int]::Parse('x'); 'cleanup' }
        try { try { 'inner' } finally { $number = [int]::Parse('x'); 'not reached' } } catch { 'outer' }
        'done'
        """;

    private const string ValueFlowScript = """
        $first = [int]::Parse('1')
        $first = [int]::Parse('x')
        "first $first"
        [int]::Parse('x').ToString()
        'receiver'
        [int] $count = 0
        [string[]] $texts = '1', 'x', '3'
        foreach ($text in $texts) { if ($text -eq '3') { break }; $count = [int]::Parse($text) }
        "count $count"
        """;

    private const string MissingRecordScript = """
        function Get-Nothing { [OutputType([int])] param() return [int]::Parse('x') }
        function Send-Record { [CmdletBinding()] [OutputType([int])] param([Parameter(ValueFromPipeline)][int] $Record) process { } end { Get-Nothing } }
        function Receive-Record { [CmdletBinding()] [OutputType([int])] param([Parameter(ValueFromPipeline)][int] $Record) process { $Record } }
        [int[]] $records = 1, 2
        $records | Send-Record | Receive-Record
        'done'
        """;

    [Theory]
    [InlineData(ValueFlowScript, "first 1\nreceiver\ncount 1", 0, 3)]
    [InlineData(MissingRecordScript, "done", 0, 1)]
    [InlineData("try { [int] $n = 0; $n = [int]::Parse('x'); 'not reached' } finally { 'finally' }", "finally", 0, 1)]
    [InlineData("function Stop-Now { [System.Exception] $failure = $null; throw $failure }; 'before'; Stop-Now; 'after'", "before", 1, 1)]
    [InlineData(ResumeScript, "kept 5\nremainder 5\noverflow 2147483647\nloop 7\nloop 7\nloop 9\nfunction 1\nnothing 0\ntext []\nunassigned []\ndone", 0, 9)]
    [InlineData(HandlerScript, "caught\nbody\nfinally\nhandler\ncleanup\ninner\nouter\ndone", 0, 4)]
    [InlineData("'before'; throw [System.InvalidOperationException]::new('stop'); 'after'", "before", 1, 1)]
    [InlineData("[int] $n = 0; try { $n = [int]::Parse('x') } catch { 'caught'; throw }; 'after'", "caught", 1, 1)]
    public void StrictExecutableResumesAfterFailedStatements(string source, string expected, int exitCode, int errors)
    {
        var actual = RunStrictStatementErrors(source);

        Assert.Equal((exitCode, expected), (actual.ExitCode, actual.StandardOutput.Replace("\r\n", "\n").TrimEnd()));
        Assert.Equal(errors, actual.StandardError.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length);
    }

    [Theory]
    [InlineData("$number = [int]::Parse('x'); \"value [$number]\"")]
    [InlineData("param([switch] $Assign) $number = [int]::Parse('x'); do { if (-not $Assign) { break }; $number = 5 } while ($false); \"value [$number]\"")]
    [InlineData("param([switch] $Assign) $number = [int]::Parse('x'); [int[]] $items = 1, 2; foreach ($item in $items) { if (-not $Assign) { continue }; $number = $item }; \"value [$number]\"")]
    [InlineData("function Get-Nothing { [OutputType([int])] param() return [int]::Parse('x') }; $number = 0; while ($number -eq 0) { $number = Get-Nothing }; 'not reached'")]
    [InlineData("function Get-Value { [OutputType([int])] param() $number = [int]::Parse('x'); try { return 1 } finally { $copy = $number + 1 } }; $result = Get-Value; 'not reached'")]
    public void StrictExecutableStopsWhenAnUnassignedValueCannotBeRepresented(string source)
    {
        // PowerShell reads null here. A compiled integer would read 0, so the script stops instead.
        var actual = RunStrictStatementErrors(source);

        Assert.Equal((1, string.Empty), (actual.ExitCode, actual.StandardOutput));
        Assert.NotEmpty(actual.StandardError);
    }

    private static (int ExitCode, string StandardOutput, string StandardError) RunStrictStatementErrors(string source)
    {
        using var fixture = ArtifactFixture.Create(source);
        var result = new PowerShellCompilationArtifactBuilder().Build(new PowerShellCompilationBuildSpec(
            fixture.ScriptPath, fixture.OutputPath, "PowerForge.StatementErrors",
            PowerShellCompilationArtifactKind.Executable, PowerShellCompilationMode.Strict,
            allowUnreviewedDependencyResolution: true));
        Assert.True(result.Succeeded, result.Error + result.BuildOutput);
        Assert.False(result.Manifest!.RequiresPowerShellRuntime);
        var actual = RunProcess(result.ArtifactPath!);
        return (actual.ExitCode, actual.StandardOutput, actual.StandardError);
    }
}
