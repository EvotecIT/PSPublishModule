using System;
using System.IO;
using System.Linq;
using Xunit;

namespace PowerForge.Tests;

public sealed partial class ApprovedModuleDependencyPruningTests
{
    [Theory]
    [InlineData("param($PSItem = 'local') $PSItem")]
    [InlineData("$PSItem = 'local'; $_")]
    [InlineData("foreach ($PSItem in 'local') { $_ }")]
    [InlineData("foreach ($local:_ in 'local') { $PSItem }")]
    [InlineData("ForEach-Object -InputObject 'local' -Process { $_ }")]
    [InlineData("ForEach-Object -InputObject $null { if ($null -eq $_) { 'local' } }")]
    [InlineData("process { if ($null -eq $_) { 'local' } }")]
    public void CurrentItemSpellingsShareLocalBindings(string body)
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            WriteModule(root.FullName, "PipelineTools", "$script:_ = 'donor'; function Read-Items { " + body + " }");
            AssertMergedValues(root.FullName, "Read-Items", ["PipelineTools"], "local");
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public void AutomaticPipelineAndCatchValuesSurviveModuleScopeNames()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            WriteModule(root.FullName, "PipelineTools", """
                $script:_ = 'donor'
                $script:input = 'donor'
                function Read-Items {
                    $input
                    'row' | ForEach-Object { $_; $PSItem }
                    try { throw 'example' } catch { $_.Exception.Message }
                    switch ('case') { { $_ -eq 'case' } { $PSItem } }
                    'end' | Where-Object { $_ -eq 'end' }
                }
                """);
            AssertMergedValues(root.FullName, "'piped' | Read-Items", ["PipelineTools"], "piped", "row", "row", "example", "case", "end");
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public void StoredReportCallbacksDoNotRunAtImportOrResetHelperCaches()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            WriteModule(root.FullName, "Reports", """
                $script:Settings = [ordered] @{
                    Execute = { Invoke-Report }
                    Process = { $script:Report['items'] = 99 }
                }
                $script:Reports = [ordered] @{ Summary = $script:Settings }
                $null = $script:Reports.Keys
                $script:Store = [ordered] @{ reads = 0 }
                function Invoke-Report {
                    $script:Report = [ordered] @{items = 2}
                    $script:Store.reads++
                    Read-Record
                    $script:Report.items
                    $script:Store.reads
                }
                function Read-Record {
                    if (!$script:Cache) { $script:Cache = @{} }
                    if (!$script:Cache.ContainsKey('key')) { $script:Cache.key = $script:Store.reads }
                    $script:Cache.key
                    Read-Id
                }
                function Read-Id {
                    if (!$script:Id) { $script:Id = Get-Id }
                    $script:Id
                }
                function Get-Id { "id-$($script:Store.reads)" }
                Export-ModuleMember -Function Invoke-Report
                """);
            AssertMergedValues(root.FullName, "Invoke-Report; Invoke-Report", ["Reports"],
                "1", "id-1", "2", "1", "1", "id-1", "2", "2");
        }
        finally { root.Delete(true); }
    }

    [Theory]
    [InlineData("Read-First")]
    [InlineData("Read-First,Get-Label")]
    [InlineData("Read-First", "function __PF_First_GetZ002DLabel { 'local' }")]
    [InlineData("Read-First", "Set-Alias __PF_First_GetZ002DLabel Get-Date")]
    [InlineData("Read-First", "$null = Get-Command Get-Date -ErrorVariable Get-Label")]
    [InlineData("Read-First", "$null = Get-Command Get-Dat*")]
    [InlineData("Read-First", "Set-Alias Find-Helper Get-Command; $null = Find-Helper Get-Date -ErrorVariable Get-Label")]
    public void TransitiveHelpersKeepEachDonorsOwnImplementation(string exports, string declaration = "")
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            WriteModule(root.FullName, "First", $$"""
                function Read-First {
                    {{declaration}}
                    Get-Label 1
                }
                function Get-Label { param($depth) if ($depth) { Get-Label 0 } else { 'first' } }
                Export-ModuleMember -Function {{exports}}
                """);
            WriteModule(root.FullName, "Second", """
                function Read-Second { Get-Label }
                function Get-Label { 'second' }
                Export-ModuleMember -Function Read-Second
                """);
            AssertMergedValues(root.FullName, "Read-Second; Read-First", ["First", "Second"], "second", "first");
        }
        finally { root.Delete(true); }
    }

    [Theory]
    [InlineData("Get-Label; Set-Alias Get-Label Get-Date; Get-Label", "local alias")]
    [InlineData("if (Get-Command Get-Label -ErrorAction SilentlyContinue) { Get-Label }", "lookup")]
    [InlineData("if (gcm -Name 'Get-Label') { Get-Label }", "lookup")]
    [InlineData("param($name = 'Get-Label') if (Get-Command $name -EA SilentlyContinue) { Get-Label }", "lookup")]
    [InlineData("if (Get-Command -Name Get-Lab*) { Get-Label }", "lookup")]
    [InlineData("$p = @{Name='Get-Label'}; if (Get-Command @p) { Get-Label }", "lookup")]
    [InlineData("if (Get-Command Get-Date,Get-Label) { Get-Label }", "lookup")]
    [InlineData("Set-Alias Find-Helper Get-Command; if (Find-Helper Get-Label -EA SilentlyContinue) { Get-Label }", "lookup")]
    [InlineData("Set-Alias Find-Helper gcm; Set-Alias Find-Again Find-Helper; if (Find-Again Get-La*) { Get-Label }", "lookup")]
    [InlineData("param([switch]$Local) if ($Local) { function Get-Label { 'local' } }; Get-Label", "nested")]
    [InlineData("param([switch]$Local) if ($Local) { function Get-Local { [Alias('Get-Label')]param() 'local' } }; Get-Label", "nested")]
    public void RejectsRenamingWhenTheOriginalNameIsStillNeeded(string body, string reason)
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            WriteModule(root.FullName, "First", $$"""
                function Read-First { {{body}} }
                function Get-Label { 'first' }
                Export-ModuleMember -Function Read-First
                """);
            WriteModule(root.FullName, "Second", """
                function Read-Second { Get-Label }
                function Get-Label { 'second' }
                Export-ModuleMember -Function Read-Second
                """);
            var result = AnalyzeApprovedState(root.FullName, "Read-First; Read-Second", "First", "Second");
            Assert.Contains(result.ApprovedModuleMergeErrors, error => error.Contains(reason) && error.Contains("Get-Label"));
            Assert.Empty(result.Functions);
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public void SeparateLookupHelperDoesNotBlockPrivateNamesInOtherFunctions()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            WriteModule(root.FullName, "First", """
                function Read-First { Get-Label }
                function Get-Label { 'first' }
                function Find-Available { param($Name) (Get-Command $Name).Name }
                Export-ModuleMember -Function Read-First,Find-Available
                """);
            WriteModule(root.FullName, "Second", """
                function Read-Second { Get-Label }
                function Get-Label { 'second' }
                Export-ModuleMember -Function Read-Second
                """);
            AssertMergedValues(root.FullName, "Read-Second; Read-First; Find-Available Get-Date",
                ["First", "Second"], "second", "first", "Get-Date");
            var result = AnalyzeApprovedState(root.FullName,
                "Read-Second; Read-First; Find-Available Get-Label", "First", "Second");
            Assert.Contains(result.ApprovedModuleMergeErrors, error => error.Contains("lookup") && error.Contains("Get-Label"));
            Assert.Empty(result.Functions);
        }
        finally { root.Delete(true); }
    }

    [Theory]
    [InlineData("Find-Available Get-Label", false)]
    [InlineData("Find-Available -Name Get-Lab*", false)]
    [InlineData("Find-Available -Name $unknown", false)]
    [InlineData("Test-Available Get-Label", false)]
    [InlineData("Find-Available Get-Date", true)]
    [InlineData("Find-Available -Name Get-Date", true)]
    public void IndirectLookupGuardsMustKeepTheirTarget(string guard, bool safe)
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            WriteModule(root.FullName, "First", $$"""
                function Read-First { if ({{guard}}) { Get-Label } }
                function Test-Available { param($Name) Find-Available $Name }
                function Find-Available { param($Name) Get-Command $Name -ErrorAction SilentlyContinue }
                function Get-Label { 'first' }
                Export-ModuleMember -Function Read-First
                """);
            WriteModule(root.FullName, "Second", """
                function Read-Second { Get-Label }
                function Get-Label { 'second' }
                Export-ModuleMember -Function Read-Second
                """);
            const string code = "Read-Second; Read-First";
            if (safe)
                AssertMergedValues(root.FullName, code, ["First", "Second"], "second", "first");
            else
            {
                var result = AnalyzeApprovedState(root.FullName, code, "First", "Second");
                Assert.Contains(result.ApprovedModuleMergeErrors, error => error.Contains("lookup") && error.Contains("Get-Label"));
                Assert.Empty(result.Functions);
            }
        }
        finally { root.Delete(true); }
    }

    [Theory]
    [InlineData("-Name Get-Date", true)]
    [InlineData("-Name Get-Dat*", true)]
    [InlineData("-Name get-LA?el", false)]
    [InlineData("-Name Get-Label", false)]
    [InlineData("-Name $unknown", false)]
    [InlineData("-Name Get-Date; Read-First -Name Get-Label", false)]
    public void LookupParameterMustBeUnrelatedAtEveryCallSite(string arguments, bool safe)
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            WriteModule(root.FullName, "First", """
                function Read-First {
                    param([string] $Name, [switch] $Quiet = $false)
                    $found = Get-Command -Name $Name -ErrorAction SilentlyContinue
                    if ($found) { Get-Label }
                }
                function Get-Label { 'first' }
                Export-ModuleMember -Function Read-First
                """);
            WriteModule(root.FullName, "Second", """
                function Read-Second { Get-Label }
                function Get-Label { 'second' }
                Export-ModuleMember -Function Read-Second
                """);
            var code = "Read-Second; Read-First " + arguments;
            if (safe)
                AssertMergedValues(root.FullName, code, ["First", "Second"], "second", "first");
            else
            {
                var result = AnalyzeApprovedState(root.FullName, code, "First", "Second");
                Assert.NotEmpty(result.ApprovedModuleMergeErrors);
                Assert.Empty(result.Functions);
            }
        }
        finally { root.Delete(true); }
    }

    [Theory]
    [InlineData("& { Initialize-Map }")]
    [InlineData("[scriptblock]::Create('$script:Settings.Execute.Invoke()').Invoke()")]
    [InlineData("function Start-Map { $script:Settings.Execute.Invoke() }; ${function:Start-Map}.Invoke()")]
    [InlineData("function Start-Map { & $script:Settings.Execute }; Invoke-Command -ScriptBlock ${function:Start-Map}")]
    [InlineData("function Start-Map { & $script:Settings.Execute }; (Get-Command Start-Map).ScriptBlock.Invoke()")]
    [InlineData("function Start-Map { & $script:Settings.Execute }; Invoke-Command -ScriptBlock (Get-Command Start-Map).ScriptBlock")]
    [InlineData("$null = $ExecutionContext.InvokeCommand.ExpandString('$($script:Settings.Execute.Invoke())')")]
    [InlineData("Invoke-Command -ScriptBlock ($ExecutionContext.InvokeCommand.NewScriptBlock('& $script:Settings.Execute'))")]
    [InlineData("& $script:Settings.Execute")]
    [InlineData("$script:Reports = @{ Summary = $script:Settings }; & $script:Reports.Summary.Execute")]
    [InlineData("function Start-Map { & $script:Settings.Execute }; Start-Map")]
    [InlineData("function Start-Map { & $script:Settings.Execute }; Set-Alias Invoke-Map Start-Map; Invoke-Map")]
    [InlineData("function Start-Map { [Alias('Invoke-Map')]param() $script:Settings.Execute.Invoke() }; Invoke-Map")]
    [InlineData("(Get-Variable Settings -ValueOnly).Execute.Invoke()")]
    [InlineData("${variable:Settings}.Execute.Invoke()")]
    [InlineData("$ExecutionContext.SessionState.PSVariable.GetValue('Settings').Execute.Invoke()")]
    [InlineData("$script:Reports = @{ Summary = $script:Settings }; $script:Reports.Summary.Execute.Invoke()")]
    [InlineData("$script:Table = @{ Keys = { Initialize-Map } }; & $script:Table.Keys")]
    [InlineData("$script:Table = @{ Value = $(Initialize-Map) }")]
    [InlineData("$script:Table = @{ Execute = { $script:Cache.count++ } }; & $script:Table.Execute")]
    public void ExecutedInitializationStillPreventsCopyingAnIncompleteCache(string initialization)
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            WriteModule(root.FullName, "Reports", """
                $script:Cache = @{ count = 0 }
                function Initialize-Map { $script:Cache.count = 10 }
                $script:Settings = @{ Execute = { Initialize-Map } }
                function Read-Cache { $script:Cache.count }
                """ + Environment.NewLine + initialization);
            var result = AnalyzeApprovedState(root.FullName, "Read-Cache", "Reports");
            Assert.NotEmpty(result.ApprovedModuleMergeErrors);
            Assert.Empty(result.Functions);
        }
        finally { root.Delete(true); }
    }

    private static void AssertMergedValues(string root, string consumer, string[] donors, params string[] expected)
    {
        var result = AnalyzeApprovedState(root, consumer, donors);
        Assert.Empty(result.ApprovedModuleMergeErrors);
        using var shell = System.Management.Automation.PowerShell.Create();
        shell.AddScript(string.Join(Environment.NewLine, result.Functions) + Environment.NewLine + consumer);
        var actual = shell.Invoke().Select(value => value.ToString()).ToArray();
        Assert.False(shell.HadErrors, string.Join(Environment.NewLine, shell.Streams.Error));
        Assert.Equal(expected, actual);
    }
}
