using PowerForge;

namespace PowerForge.Tests;

public sealed partial class PowerShellCompilationArtifactBuilderTests
{
    /// <summary>
    /// These functions mix values and types in ways typed code cannot prove, so Hybrid binds them
    /// to PowerShell's own rules. They must behave exactly like the source.
    /// </summary>
    [Theory]
    [Trait("Category", "PowerShellCompilerGate")]
    [MemberData(nameof(StatementErrorHosts))]
    public void NativeBinding_MatchesPowerShellForValuesOfUnprovenOrigin(string framework, string host)
    {
        const string source = """
            function Read-Closed {[CmdletBinding()]param([switch]$Flag) $type=[int];try{if($Flag){$text="one:$type"}else{$text="two:$type"};[Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($text))}catch{$_.FullyQualifiedErrorId}}
            function Read-Mixed {[CmdletBinding()]param([switch]$Flag) $type=[int];try{if($Flag){$text=$type}else{$text="$type"};[object]::ReferenceEquals($text,$null)}catch{$_.FullyQualifiedErrorId}}
            function Read-Parameter {[CmdletBinding()]param($text,[switch]$Flag) $type=[int];try{if($Flag){$text="$type"};[object]::ReferenceEquals($text,$null)}catch{$_.FullyQualifiedErrorId}}
            function Read-Scoped {[CmdletBinding()]param() $type=[int];try{$script:text="$type";[object]::ReferenceEquals($script:text,$null)}catch{$_.FullyQualifiedErrorId}}
            function Read-Transformed {[CmdletBinding()]param() $type=[int];try{$text="$type";$transformed=$text.GetType();[Activator]::CreateInstance($transformed)}catch{$_.FullyQualifiedErrorId}}
            function Read-TypedCatch {[CmdletBinding()]param() $type=[int];$text="$type";try{[Convert]::ToBase64String(@($type))}catch [InvalidCastException]{$_.FullyQualifiedErrorId}}
            function Read-EncodingVariable {[CmdletBinding()]param() $type=[int];$text="$type";$encoder=[Text.Encoding]::Unicode;try{$encoder.GetBytes($text)}catch{$_.FullyQualifiedErrorId}}
            function Read-Iterator {[CmdletBinding()]param() $type=[int];$text="$type";foreach($text in @($type)){try{[object]::ReferenceEquals($text,$null)}catch{$_.FullyQualifiedErrorId}}}
            function Read-LocalAlias {[CmdletBinding()]param() $type=[int];$text="$type";$local:text=$type;try{[object]::ReferenceEquals($text,$null)}catch{$_.FullyQualifiedErrorId}}
            function Read-RefCell {[CmdletBinding()]param() $type=[int];$text="$type";$cell=[ref]$text;$cell.Value=$type;try{[object]::ReferenceEquals($text,$null)}catch{$_.FullyQualifiedErrorId}}
            function Read-LaterWrite {[CmdletBinding()]param() $type=[int];$text="$type";foreach($item in 1,2){try{[Activator]::CreateInstance($text)}catch{$_.FullyQualifiedErrorId};$text=[int]}}
            function Test-StaticValue { [CmdletBinding()]param([ValidateRange(1,9)][int]$Seed=1) try { [object]::ReferenceEquals([Text.Encoding]::UTF8,[Text.Encoding]::UTF8) } catch { $_.FullyQualifiedErrorId } }
            function Test-StaticTypeTransform { [CmdletBinding()]param([ValidateRange(1,9)][int]$Seed=1) try { [object]::ReferenceEquals([Text.Encoding]::UTF8.GetType(),$null) } catch { $_.FullyQualifiedErrorId } }
            function Test-StaticScalarGetter { [CmdletBinding()]param([ValidateRange(1,9)][int]$Seed=1) try { [Math]::Abs([Console]::WindowWidth) } catch { $_.FullyQualifiedErrorId } }
            function Test-StaticTypeArray { [CmdletBinding()]param([ValidateRange(1,9)][int]$Seed=1) try { [object]::ReferenceEquals([Type]::EmptyTypes,$null) } catch { $_.FullyQualifiedErrorId } }
            function Test-ReferenceTyped {[CmdletBinding()]param([string]$Content) $reader=[Xml.XmlReader]::Create([IO.StringReader]::new($Content));$document=[Xml.XmlDocument]::new();try{$document.Load($reader)}catch [Xml.XmlException]{$_.FullyQualifiedErrorId}}
            function Test-ReferenceBranch {[CmdletBinding()]param([switch]$Flag) $value=[Uri]::new('https://example.invalid/');if($Flag){$value=[Uri]};try{[Uri]::new($value,'child')}catch{$_.FullyQualifiedErrorId}}
            function Test-ReferenceReference {[CmdletBinding()]param() $type=[Uri];$value="$type";$cell=[ref]$value;$cell.Value=$type;try{[Uri]::new([Uri]'https://example.invalid/',$value)}catch{$_.FullyQualifiedErrorId}}
            function Test-ReferenceUnknown {[CmdletBinding()]param([string]$Base) $value=[Activator]::CreateInstance([object]);try{[Uri]::new([Uri]$Base,$value)}catch{$_.FullyQualifiedErrorId}}
            function Test-ReferenceTransformed {[CmdletBinding()]param([string]$Content) $value=[Xml.XmlReader]::Create([IO.StringReader]::new($Content)).GetType();try{[Uri]::new([Uri]'https://example.invalid/',$value)}catch{$_.FullyQualifiedErrorId}}
            function Read-StatementArgument {[CmdletBinding()]param([switch]$Bad) $type=[int];try{[Convert]::ToBase64String($(if($Bad){@($type)}else{@(1,2)}))}catch{$_.FullyQualifiedErrorId}}
            function Read-TypeCollection {
             param()
             $items=[Collections.Generic.List[object]]::new()
             try { $items.Add([Collections.Generic.List[object]]::new(@([IO.FileInfo]))) } catch { $_.FullyQualifiedErrorId }
             $items.Count; $items[0].Count; "$($items[0][0])"
            }
            function Get-HashtableParameter { param([hashtable] $Table) $Table }
            function Get-Literal {[CmdletBinding()]param($Items);[pscustomobject]@{Result=[enum]::GetValues([DayOfWeek]) | ForEach-Object {$_}}}
            function Get-LiteralItems {[CmdletBinding()]param($Items);[pscustomobject]@{Result=$Items | ForEach-Object {$_}}}
            function Read-Containers { [CmdletBinding()]param([System.Collections.Generic.List[System.Management.Automation.Runspaces.Runspace]]$Value);return $Value }
            function Get-RegionalValue { param([int] $Value)
                if ($Value -gt 0) { $Saved = 'positive'; Write-Verbose 'hosted' } else { $Saved = 'other'; Write-Verbose 'hosted' }
             return "$Saved" }
            function Get-RegionalStatus { [CmdletBinding()] param([object] $Status, [bool] $Warn); Write-Verbose "Status: $Status"; if ($Warn) { Write-Verbose "suffix" }; return $true }
            function Write-Target0 { param([ValidateRange(1,9)][int]$Seed=1,$Receiver,$Key,$Value) $Receiver["$(Get-Date -Date 2020-01-02 -Format yyyy)"]=$Value }
            function Write-Target1 { param([ValidateRange(1,9)][int]$Seed=1,$Receiver,$Key,$Value) $Receiver["$($script:Key[0])"]=$Value }
            function Write-Target2 { param([ValidateRange(1,9)][int]$Seed=1,$Receiver,$Key,$Value) $Receiver["$($Key[0])"]=$Value }
            function Write-Target3 { param([ValidateRange(1,9)][int]$Seed=1,$Receiver,$Key,$Value) $Receiver["$($Key[0][1])"]=$Value }
            function Write-Target4 { param([ValidateRange(1,9)][int]$Seed=1,$Receiver,$Key,$Value) $Receiver["$($Key[0]) $($Key[1])"]=$Value }
            $script:Key = 'scoped', 'other'
            """;
        const string probe = """
            function Show([string]$Label,[scriptblock]$Action) {
                $Error.Clear()
                $records=@(try { & $Action 4>&1 } catch { 'thrown ' + $_.FullyQualifiedErrorId })
                $Label + ' => ' + (@($records | ForEach-Object { if($null -eq $_) { '<null>' } else { $_.GetType().Name + ':' + $_ } }) -join '|') + ' errors=' + $Error.Count
            }
            foreach($name in 'Read-Closed','Read-Mixed','Read-Parameter') { Show $name { & $name }; Show "$name flag" { & $name -Flag } }
            foreach($name in 'Read-Scoped','Read-Transformed','Read-TypedCatch','Read-EncodingVariable','Read-Iterator','Read-LocalAlias','Read-RefCell','Read-LaterWrite',
                'Read-StatementArgument','Read-TypeCollection','Test-StaticValue','Test-StaticTypeTransform','Test-StaticScalarGetter','Test-StaticTypeArray','Test-ReferenceReference','Get-HashtableParameter') { Show $name { & $name } }
            Show 'bad argument' { Read-StatementArgument -Bad }
            foreach($content in '<a><b/></a>','<broken') { Show 'typed' { Test-ReferenceTyped $content }; Show 'transformed' { Test-ReferenceTransformed $content } }
            Show 'branch' { Test-ReferenceBranch }; Show 'branch flag' { Test-ReferenceBranch -Flag }
            Show 'unknown' { Test-ReferenceUnknown 'https://example.invalid/' }
            $table=@{one=1}; [object]::ReferenceEquals($table,(Get-HashtableParameter $table)); Show 'not a table' { Get-HashtableParameter 5 }
            Show 'enum' { (Get-Literal).Result }
            foreach($items in $null,1,(1,2)) { Show 'items' { (Get-LiteralItems $items).Result } }
            $runspace=[runspacefactory]::CreateRunspace()
            try {
                $spaces=[Collections.Generic.List[Management.Automation.Runspaces.Runspace]]::new(); $spaces.Add($runspace)
                [object]::ReferenceEquals($runspace,(Read-Containers $spaces)); Show 'not a runspace' { Read-Containers 'x' }
            } finally { $runspace.Dispose() }
            foreach($value in 0,1) { Show 'regional' { $VerbosePreference='Continue'; Get-RegionalValue $value } }
            Show 'status' { Get-RegionalStatus 'ok' $true -Verbose }
            foreach($index in 0..4) {
                $receiver=@{}
                Show "target $index" { & "Write-Target$index" -Receiver $receiver -Key @(('k0','k1'),'k2') -Value 7 }
                @($receiver.Keys) + @($receiver.Values) -join ','
                Show "null target $index" { & "Write-Target$index" -Receiver $null -Key @('a') -Value 7 }
            }
            """;
        using var fixture = ArtifactFixture.Create(source, ".psm1");
        var result = new PowerShellCompilationArtifactBuilder().Build(new PowerShellCompilationBuildSpec(
            fixture.ScriptPath, fixture.OutputPath, "Generated.UnprovenOrigins", PowerShellCompilationArtifactKind.BinaryModule,
            PowerShellCompilationMode.Hybrid, allowUnreviewedDependencyResolution: true) { TargetFramework = framework });
        Assert.True(result.Succeeded, result.Error + Environment.NewLine + result.BuildOutput);
        Assert.Equal(new[] { "Read-LaterWrite", "Read-Transformed", "Read-TypedCatch", "Test-ReferenceTyped" },
            result.Manifest!.UnitDispositionLedger!.Entries.Where(static entry => entry.Kind != PowerShellCompilationUnitKind.Script && !entry.EmittedClrMethod)
                .Select(static entry => entry.Name).OrderBy(static name => name, StringComparer.Ordinal).ToArray());

        var original = RunModuleProof(fixture.ScriptPath, probe, host);
        Assert.Contains("Read-Closed => String:", original, StringComparison.Ordinal);
        Assert.DoesNotContain("CommandNotFoundException", original, StringComparison.Ordinal);
        Assert.Contains("Read-StatementArgument => String:AQI=", original, StringComparison.Ordinal);
        Assert.Contains("bad argument => String:MethodCountCouldNotFindBest", original, StringComparison.Ordinal);
        Assert.Contains("scoped,7", original, StringComparison.Ordinal);
        Assert.Equal(original, RunModuleProof(result.ArtifactPath!, probe, host));
    }
}
