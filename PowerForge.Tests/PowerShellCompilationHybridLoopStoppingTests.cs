using PowerForge;

namespace PowerForge.Tests;

public sealed partial class PowerShellCompilationArtifactBuilderTests
{
    [Theory]
    [Trait("Category", "PowerShellCompilerGate")]
    [MemberData(nameof(StatementErrorHosts))]
    public void HybridLoops_ObserveNativeStoppingAndAllowLaterInvocation(string framework, string host)
    {
        const string source = """
            function Invoke-HybridLoop([double]$Limit) {
                $value=0.0
                while($value -lt $Limit) { $value += 1.0 }
                return $value
            }
            """;
        using var fixture = ArtifactFixture.Create(source, ".psm1");
        var result = new PowerShellCompilationArtifactBuilder().Build(new PowerShellCompilationBuildSpec(
            fixture.ScriptPath, fixture.OutputPath, "Generated.HybridLoopStops", PowerShellCompilationArtifactKind.BinaryModule,
            PowerShellCompilationMode.Hybrid, allowUnreviewedDependencyResolution: true) { TargetFramework = framework });
        Assert.True(result.Succeeded, result.Error + Environment.NewLine + result.BuildOutput);
        Assert.True(Assert.Single(result.Manifest!.UnitDispositionLedger!.Entries, static entry => entry.Name == "Invoke-HybridLoop").EmittedClrMethod);
        const string probe = """
            $started=[Threading.ManualResetEvent]::new($false)
            $observed=[Collections.Generic.List[object]]::new()
            $ps=[powershell]::Create()
            try {
                [void]$ps.AddCommand('Import-Module').AddParameter('Name',$modulePath)
                [void]$ps.Invoke(); $ps.Commands.Clear()
                $script={ param($started,$observed)
                    try {
                        $observed.Add('entered'); [void]$started.Set()
                        Invoke-HybridLoop ([double]::MaxValue)
                        $observed.Add('returned')
                    } catch { $observed.Add('caught') }
                    finally { $observed.Add('finally') }
                }
                [void]$ps.AddScript($script.ToString()).AddArgument($started).AddArgument($observed)
                $running=$ps.BeginInvoke()
                if(-not $started.WaitOne(5000)) { throw "No loop entry: $($ps.Streams.Error)" }
                # The loop never ends by itself, so it is running when the stop arrives.
                [Threading.Thread]::Sleep(300)
                if($running.IsCompleted) { throw "The loop ended early: $($ps.Streams.Error)" }
                $stop=$ps.BeginStop($null,$null)
                if(-not $stop.AsyncWaitHandle.WaitOne(5000)) { throw 'The generated loop ignored native stopping.' }
                $ps.EndStop($stop)
                try { [void]$ps.EndInvoke($running) } catch [Management.Automation.PipelineStoppedException] {}
                [string]$ps.InvocationStateInfo.State
                $observed.ToArray()
                $ps.Commands.Clear()
                [void]$ps.AddScript('Invoke-HybridLoop 4.0')
                $later=@($ps.Invoke())
                'later='+$later.Count+'/'+$later[0]+'/'+$ps.Streams.Error.Count
            } finally {
                $ps.Dispose(); $started.Dispose()
            }
            """;
        var original = RunStatementErrorProbe(host, "$modulePath='" + EscapeStatementErrorPath(fixture.ScriptPath) + "'; " + probe,
            fixture.RootPath, "original-hybrid-loop-stop");
        var compiled = RunStatementErrorProbe(host, "$modulePath='" + EscapeStatementErrorPath(result.ArtifactPath!) + "'; " + probe,
            fixture.RootPath, "compiled-hybrid-loop-stop");
        Assert.True(original.ExitCode == 0, original.StandardOutput + original.StandardError);
        Assert.True(compiled.ExitCode == 0, compiled.StandardOutput + compiled.StandardError);
        Assert.True(string.IsNullOrWhiteSpace(original.StandardError), original.StandardError);
        Assert.True(string.IsNullOrWhiteSpace(compiled.StandardError), compiled.StandardError);
        Assert.Contains("Stopped", original.StandardOutput, StringComparison.Ordinal);
        Assert.Contains("later=1/4/0", original.StandardOutput, StringComparison.Ordinal);
        Assert.DoesNotContain("caught", original.StandardOutput, StringComparison.Ordinal);
        Assert.Equal(original.StandardOutput, compiled.StandardOutput);
    }
}
