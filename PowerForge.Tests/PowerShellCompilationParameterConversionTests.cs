using PowerForge;

namespace PowerForge.Tests;

public sealed partial class PowerShellCompilationArtifactBuilderTests
{
    [Theory]
    [Trait("Category", "PowerShellCompilerGate")]
    [MemberData(nameof(StatementErrorHosts))]
    public void ParameterConversion_RefusesTheSameValuesAsPowerShell(string framework, string host)
    {
        var types = new[]
        {
            "hashtable", "bool", "nullable[bool]", "bool[]", "guid", "uri", "version", "char", "scriptblock", "ipaddress", "xml", "type",
            "DayOfWeek", "DayOfWeek[]", "Collections.IDictionary", "Collections.IList", "IO.FileInfo", "int", "int[]", "string", "object[]"
        };
        var source = string.Join(Environment.NewLine, types.Select(static (type, index) =>
            $"function Read-Basic{index} {{ param([{type}]$Value,[int]$Next) \"next=$Next\"; $Value }}" + Environment.NewLine +
            $"function Read-Advanced{index} {{ [CmdletBinding()]param([{type}]$Value,[int]$Next) \"next=$Next\"; $Value }}")) + Environment.NewLine +
            "function Read-Piped { [CmdletBinding()]param([Parameter(ValueFromPipeline)][bool[]]$Value) process { \"null=$($null -eq $Value) $Value\" } }" + Environment.NewLine +
            "function Read-Switch { param([switch]$Flag,[int]$Next) \"$Flag $Next $($args.Count)\" }";
        var probe = "$last=" + (types.Length - 1) + ";" + """
            $values=[ordered]@{number=5;text='abc';empty='';list=@(1,'b');table=@{a=1};flag=$true;xml='<a/>';null=$null}
            foreach($index in 0..$last) { foreach($name in $values.Keys) { foreach($kind in 'Basic','Advanced') { foreach($named in $false,$true) {
                $command="Read-$kind$index"; $value=$values[$name]
                $result=try { @(if($named) { & $command -Value $value } else { & $command $value }) } catch { $_.FullyQualifiedErrorId }
                "$command $name $named " + (@($result | ForEach-Object { if($null -eq $_) { '<null>' } else { $_.GetType().Name + ':' + $_ } }) -join '|')
            }}}}
            foreach($name in $values.Keys) {
                $value=$values[$name]
                "piped $name " + (@(try { ,$value | Read-Piped -ErrorAction Stop } catch { $_.FullyQualifiedErrorId }) -join '|')
            }
            Read-Switch 7; Read-Switch -Flag 7
            try { Read-Switch 'abc' } catch { $_.FullyQualifiedErrorId }
            """;
        using var fixture = ArtifactFixture.Create(source, ".psm1");
        var result = new PowerShellCompilationArtifactBuilder().Build(new PowerShellCompilationBuildSpec(
            fixture.ScriptPath, fixture.OutputPath, "Generated.ParameterConversion", PowerShellCompilationArtifactKind.BinaryModule,
            PowerShellCompilationMode.Hybrid, allowUnreviewedDependencyResolution: true) { TargetFramework = framework });
        Assert.True(result.Succeeded, result.Error + Environment.NewLine + result.BuildOutput);

        var original = RunModuleProof(fixture.ScriptPath, probe, host);
        Assert.Contains("Read-Basic0 number False String:ParameterArgumentTransformationError,Read-Basic0", original, StringComparison.Ordinal);
        Assert.Contains("piped null null=True", original, StringComparison.Ordinal);
        Assert.Contains("Read-Advanced3 null True String:ParameterArgumentTransformationError,Read-Advanced3", original, StringComparison.Ordinal);
        Assert.Contains("False 7 0", original, StringComparison.Ordinal);
        Assert.Equal(original, RunModuleProof(result.ArtifactPath!, probe, host));
    }
}
