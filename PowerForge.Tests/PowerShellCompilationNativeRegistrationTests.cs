using PowerForge;

namespace PowerForge.Tests;

public sealed partial class PowerShellCompilationArtifactBuilderTests
{
    private const string ForeignRegionHostSetup = """
        $ErrorActionPreference = 'Stop'
        $foreign = Add-Type -TypeDefinition @'
        namespace PowerForge.Generated.Runtime {
            public static class PowerShellHybridRegionHost {
                public static bool TryInstallDeclaredFunction(params object[] args) { return false; }
            }
        }
        '@ -PassThru
        $name = 'PowerForge.Generated.Runtime.PowerShellHybridRegionHost'
        $accelerators = [psobject].Assembly.GetType('System.Management.Automation.TypeAccelerators')
        $accelerators.GetMethod('Add').Invoke($null, [object[]]@($name, $foreign.PSObject.BaseObject))
        if (($name -as [type]) -ne $foreign) {
            throw 'The foreign registration helper did not resolve before import.'
        }
        """;

    [Theory]
    [Trait("Category", "PowerShellCompilerGate")]
    [MemberData(nameof(StatementErrorHosts))]
    public void NativeRegistration_PreservesDeclarationPreferencesAliasesAndStatus(string framework, string host)
    {
        using var fixture = ArtifactFixture.Create("""
            using namespace System.Text
            # This comment occurs once in the authored module.
            $ConfirmPreference = 'Low'
            $WhatIfPreference = $env:REGION_REGISTRATION_MODE -eq 'WhatIf'
            $PSDefaultParameterValues = @{}
            if ($env:REGION_REGISTRATION_MODE -eq 'Defaults') {
                $PSDefaultParameterValues['Set-Item:WhatIf'] = $true
                $PSDefaultParameterValues['Set-Alias:WhatIf'] = $true
            }
            if ($env:REGION_REGISTRATION_MODE -eq 'PassThru') {
                $PSDefaultParameterValues['Set-Item:PassThru'] = $true
                $PSDefaultParameterValues['Set-Alias:PassThru'] = $true
            }
            Write-Error 'before guarded declaration' -ErrorAction SilentlyContinue
            function Get-GuardedRegistration {
                [Alias('GuardedRegistration')]
                param([bool] $Enabled)
                $number = 1
                if ($Enabled) { $number = 2 }
                data RegistrationBarrier { 'retained' }
                & { [int](([StringBuilder]::new().Append($number)).ToString()) }
            }
            $script:GuardedDeclarationStatus = $?
            function Get-SecondGuardedRegistration {
                param([bool] $Enabled)
                $number = 3
                if ($Enabled) { $number = 5 }
                data SecondRegistrationBarrier { 'retained' }
                & { [int](([StringBuilder]::new().Append($number)).ToString()) }
            }
            Write-Error 'before native declaration' -ErrorAction SilentlyContinue
            function Get-NativeRegistration {
                [Alias('NativeRegistration')]
                [CmdletBinding()]
                param([ValidateRange(0, 10)][int] $Number)
                return $Number | Select-Object -First 1
            }
            $script:NativeDeclarationStatus = $?
            function <# preserve the name token #> Get-Escaped` Native([ValidateRange(0, 10)][int] $Number) { return $Number }
            function Get-RegistrationStatus { & { $script:GuardedDeclarationStatus; $script:NativeDeclarationStatus } }
            Export-ModuleMember -Function Get-GuardedRegistration, Get-SecondGuardedRegistration, Get-NativeRegistration, Get-RegistrationStatus, 'Get-Escaped Native' -Alias GuardedRegistration, NativeRegistration
            """, ".psm1");
        var plan = new PowerShellTypedCompilationTranspiler().TranspileForBinaryModule(
            new[] { fixture.ScriptPath }, "Generated.Registration", "Methods", framework, PowerShellCompilationCapabilities.HybridModule);
        foreach (var name in new[] { "Get-GuardedRegistration", "Get-SecondGuardedRegistration" })
            Assert.True(Assert.Single(plan.PromotedRegions, region => region.SourceName == name).RequiresLocalOwnershipGuard);
        Assert.NotNull(Assert.Single(plan.Methods, method => method.SourceName == "Get-NativeRegistration").NativeFunctionBinding);
        Assert.NotNull(Assert.Single(plan.Methods, method => method.SourceName == "Get-Escaped Native").NativeFunctionBinding);
        var result = new PowerShellCompilationArtifactBuilder().Build(new PowerShellCompilationBuildSpec(
            fixture.ScriptPath, fixture.OutputPath, "Generated.NativeRegistration", PowerShellCompilationArtifactKind.BinaryModule,
            PowerShellCompilationMode.Hybrid, allowUnreviewedDependencyResolution: true) { TargetFramework = framework });
        Assert.True(result.Succeeded, result.Error + Environment.NewLine + result.BuildOutput);
        var deliveredScript = File.ReadAllText(Path.ChangeExtension(result.ArtifactPath!, ".psm1"));
        Assert.Equal(2, deliveredScript.Split("# This comment occurs once in the authored module.", StringSplitOptions.None).Length);
        using var companion = ArtifactFixture.Create("""
            function Get-CompanionGuarded {
                param([bool] $Enabled)
                $number = 8
                if ($Enabled) { $number = 11 }
                data CompanionBarrier { 'retained' }
                & { [int](([System.Text.StringBuilder]::new().Append($number)).ToString()) }
            }
            function Get-CompanionNative { param([int] $Number) $Number | Select-Object -First 1 }
            Export-ModuleMember -Function Get-CompanionGuarded, Get-CompanionNative
            """, ".psm1");
        var companionBuild = new PowerShellCompilationArtifactBuilder().Build(new PowerShellCompilationBuildSpec(
            companion.ScriptPath, companion.OutputPath, "Generated.CompanionRegistration", PowerShellCompilationArtifactKind.BinaryModule,
            PowerShellCompilationMode.Hybrid, allowUnreviewedDependencyResolution: true) { TargetFramework = framework });
        Assert.True(companionBuild.Succeeded, companionBuild.Error + Environment.NewLine + companionBuild.BuildOutput);
        const string probe = """
            $ErrorActionPreference = 'Stop'
            Import-Module $companionPath -Force
            if (11 -ne (Get-CompanionGuarded $true)) { throw 'The first module did not execute.' }
            $null = 'PowerForge.Generated.Runtime.PowerShellHybridRegionHost' -as [type]
            $observed = @(foreach ($mode in 'WhatIf', 'Defaults', 'PassThru') {
                $env:REGION_REGISTRATION_MODE = $mode
                $Error.Clear()
                $imported = @(Import-Module $modulePath -PassThru -Force)
                $guardedExtents = @(foreach ($name in 'Get-GuardedRegistration', 'Get-SecondGuardedRegistration') {
                    $extent = (Get-Command $name).ScriptBlock.Ast.Extent
                    $extent.StartOffset; $extent.EndOffset; $extent.StartLineNumber
                })
                [pscustomobject]@{
                    Mode = $mode
                    ImportCount = $imported.Count
                    Values = @(Get-GuardedRegistration $true; GuardedRegistration $false; Get-SecondGuardedRegistration $true; Get-NativeRegistration 7; NativeRegistration 8; & 'Get-Escaped Native' 9)
                    Status = @(Get-RegistrationStatus)
                    GuardedExtents = $guardedExtents
                    Errors = @($Error | ForEach-Object { $_.FullyQualifiedErrorId.Replace(',' + [IO.Path]::GetFileName($modulePath), ',<module>') })
                    Aliases = @((Get-Alias GuardedRegistration).Definition; (Get-Alias NativeRegistration).Definition)
                }
            })
            ConvertTo-Json -InputObject $observed -Depth 6 -Compress
            """;
        var original = RunStatementErrorProbe(host, "$companionPath='" + EscapeStatementErrorPath(companion.ScriptPath) +
            "'; $modulePath='" + EscapeStatementErrorPath(fixture.ScriptPath) + "'; " + probe, fixture.RootPath, "original-native-registration");
        var artifactProbe = "$companionPath='" + EscapeStatementErrorPath(companionBuild.ArtifactPath!) +
            "'; $modulePath='" + EscapeStatementErrorPath(result.ArtifactPath!) + "'; " + probe;
        var compiled = RunStatementErrorProbe(host, artifactProbe, fixture.RootPath, "compiled-native-registration");
        Assert.True(original.ExitCode == 0, original.StandardOutput + original.StandardError);
        Assert.True(compiled.ExitCode == 0, compiled.StandardOutput + compiled.StandardError);
        Assert.True(string.IsNullOrWhiteSpace(original.StandardError), original.StandardError);
        Assert.True(string.IsNullOrWhiteSpace(compiled.StandardError), compiled.StandardError);
        var observed = System.Text.Json.Nodes.JsonNode.Parse(original.StandardOutput)!.AsArray();
        Assert.Equal(3, observed.Count);
        Assert.All(observed, observation =>
        {
            Assert.Equal(1, observation!["ImportCount"]!.GetValue<int>());
            Assert.Equal(new[] { 2, 1, 5, 7, 8, 9 }, observation["Values"]!.AsArray().Select(value => value!.GetValue<int>()));
            Assert.Equal(new[] { false, false }, observation["Status"]!.AsArray().Select(value => value!.GetValue<bool>()));
        });
        Assert.True(original.StandardOutput == compiled.StandardOutput, "Original: " + original.StandardOutput + " Artifact: " + compiled.StandardOutput);

        var shadowed = RunStatementErrorProbe(host, ForeignRegionHostSetup + "\n" + artifactProbe, fixture.RootPath, "shadowed-native-registration");
        Assert.True(shadowed.ExitCode == 0, shadowed.StandardOutput + shadowed.StandardError);
        Assert.True(string.IsNullOrWhiteSpace(shadowed.StandardError), shadowed.StandardError);
        Assert.True(original.StandardOutput == shadowed.StandardOutput,
            "Original: " + original.StandardOutput + " Artifact with a foreign registration helper: " + shadowed.StandardOutput);
    }

    [Theory]
    [Trait("Category", "PowerShellCompilerGate")]
    [MemberData(nameof(NativeRegistrationFailureHosts))]
    public void NativeRegistration_PreservesReadOnlyDeclarationFailures(string framework, string host, bool wholeFunction)
    {
        const string guardedReturn = "& { [int](([StringBuilder]::new().Append($number)).ToString()) }";
        const string source = """
            using namespace System.Text
            $ErrorActionPreference = $env:REGION_REGISTRATION_ACTION
            $option = if ($env:REGION_REGISTRATION_MODE -like 'Constant*') { 'Constant' } else { 'ReadOnly' }
            if ($env:REGION_REGISTRATION_MODE -like '*Function') {
                Set-Item -LiteralPath Function:\script:Get-ProtectedRegistration -Value { 99 } -Options $option
            } else {
                Set-Alias -Name ProtectedRegistration -Value Get-Date -Scope Script -Option $option
            }
            $Error.Clear()
            function Get-ProtectedRegistration {
                [Alias('ProtectedRegistration')]
                param([bool] $Enabled)
                $number = 1
                if ($Enabled) { $number = 2 }
                data RegistrationBarrier { 'retained' }
                GUARDED_RETURN
            }
            $script:DeclarationStatus = $?
            $script:DeclarationErrors = @($Error | ForEach-Object {
                [pscustomobject]@{ Id = $_.FullyQualifiedErrorId; Type = $_.Exception.GetType().FullName; Category = $_.CategoryInfo.Category.ToString() }
            })
            Export-ModuleMember -Function Get-ProtectedRegistration -Alias *
            """;
        using var fixture = ArtifactFixture.Create(wholeFunction
            ? source.Replace("param([bool] $Enabled)", "param([ValidateRange(0, 1)][bool] $Enabled)")
                .Replace("data RegistrationBarrier { 'retained' }", string.Empty).Replace("GUARDED_RETURN", "return $number")
            : source.Replace("GUARDED_RETURN", guardedReturn), ".psm1");
        var result = new PowerShellCompilationArtifactBuilder().Build(new PowerShellCompilationBuildSpec(
            fixture.ScriptPath, fixture.OutputPath, "Generated.NativeRegistrationFailures", PowerShellCompilationArtifactKind.BinaryModule,
            PowerShellCompilationMode.Hybrid, allowUnreviewedDependencyResolution: true) { TargetFramework = framework });
        Assert.True(result.Succeeded, result.Error + Environment.NewLine + result.BuildOutput);
        if (wholeFunction) Assert.Equal(1, result.Manifest!.CompiledMethods);
        else Assert.True(result.Manifest!.PromotedTypedRegions > 0);
        const string probe = """
            $observed = @(foreach ($mode in 'Function', 'Alias', 'ConstantFunction', 'ConstantAlias') {
                foreach ($action in 'Continue', 'SilentlyContinue', 'Ignore', 'Stop') {
                    & {
                        param($mode, $action)
                        # A constant export must expire with its caller scope before the next import.
                        $env:REGION_REGISTRATION_MODE = $mode
                        $env:REGION_REGISTRATION_ACTION = $action
                        $module = $null
                        $caught = $null
                        $Error.Clear()
                        if ($action -eq 'Stop') {
                            try { $module = Import-Module $modulePath -PassThru -Force -Scope Local 2>$null }
                            catch { $caught = $_.Exception.GetType().FullName }
                        } else {
                            $module = Import-Module $modulePath -PassThru -Force -Scope Local 2>$null
                        }
                        $errors = @($Error | ForEach-Object {
                            [pscustomobject]@{ Id = $_.FullyQualifiedErrorId; Type = $_.Exception.GetType().FullName; Category = $_.CategoryInfo.Category.ToString() }
                        })
                        $state = if ($module) { & $module {
                            [pscustomobject]@{
                                Status = $script:DeclarationStatus
                                Errors = $script:DeclarationErrors
                                Value = @(Get-ProtectedRegistration $true)
                                Alias = $(if (Test-Path Alias:\ProtectedRegistration) { (Get-Alias ProtectedRegistration).Definition })
                            }
                        } }
                        [pscustomobject]@{ Mode = $mode; Action = $action; Caught = $caught; Errors = $errors; State = $state }
                    } $mode $action
                }
            })
            ConvertTo-Json -InputObject $observed -Depth 6 -Compress
            """;
        var original = RunStatementErrorProbe(host, "$modulePath='" + EscapeStatementErrorPath(fixture.ScriptPath) + "'; " + probe,
            fixture.RootPath, "original-registration-failures");
        var compiled = RunStatementErrorProbe(host, "$modulePath='" + EscapeStatementErrorPath(result.ArtifactPath!) + "'; " + probe,
            fixture.RootPath, "compiled-registration-failures");
        Assert.True(original.ExitCode == 0, original.StandardOutput + original.StandardError);
        Assert.True(compiled.ExitCode == 0, compiled.StandardOutput + compiled.StandardError);
        Assert.True(string.IsNullOrWhiteSpace(original.StandardError), original.StandardError);
        Assert.True(string.IsNullOrWhiteSpace(compiled.StandardError), compiled.StandardError);
        var observed = System.Text.Json.Nodes.JsonNode.Parse(original.StandardOutput)!.AsArray();
        Assert.Equal(16, observed.Count);
        Assert.True(original.StandardOutput == compiled.StandardOutput, "Original: " + original.StandardOutput + " Artifact: " + compiled.StandardOutput);
        Assert.Equal(99, observed[0]!["State"]!["Value"]![0]!.GetValue<int>());
        Assert.Equal(2, observed[4]!["State"]!["Value"]![0]!.GetValue<int>());
        Assert.Equal("FunctionNotWritable", observed[0]!["Errors"]![0]!["Id"]!.GetValue<string>());
        Assert.Equal("AliasNotWritable", observed[4]!["Errors"]![0]!["Id"]!.GetValue<string>());
        Assert.Equal(99, observed[8]!["State"]!["Value"]![0]!.GetValue<int>());
        Assert.True(observed[12]?["State"]?["Value"]?[0]?.GetValue<int>() == 2, original.StandardOutput);
        Assert.All(new[] { observed[0], observed[4], observed[8], observed[12] }, observation =>
        {
            Assert.False(observation!["State"]!["Status"]!.GetValue<bool>());
            Assert.Single(observation["Errors"]!.AsArray());
        });
    }

    [Theory]
    [Trait("Category", "PowerShellCompilerGate")]
    [MemberData(nameof(StatementErrorHosts))]
    public void NativeRegistration_PreservesBindingsAfterDeclarationReorder(string framework, string host)
    {
        const string first = "function Read-FirstRegistration { [CmdletBinding()]param([ValidateRange(0,10)][int]$Number) return ($Number + 10) }";
        const string second = "function Read-SecondRegistration { [CmdletBinding()]param([ValidateRange(0,10)][int]$Number) return ($Number + 20) }";
        const string exports = "Export-ModuleMember -Function Read-FirstRegistration,Read-SecondRegistration";
        const string artifactName = "Generated.ReorderedRegistration";
        using var original = ArtifactFixture.Create(string.Join(Environment.NewLine, first, second, exports), ".psm1");
        using var reordered = ArtifactFixture.Create(string.Join(Environment.NewLine, second, first, exports), ".psm1");

        string Build(ArtifactFixture fixture, string name)
        {
            var result = new PowerShellCompilationArtifactBuilder().Build(new PowerShellCompilationBuildSpec(
                fixture.ScriptPath, fixture.OutputPath, name, PowerShellCompilationArtifactKind.BinaryModule,
                PowerShellCompilationMode.Hybrid, allowUnreviewedDependencyResolution: true) { TargetFramework = framework });
            Assert.True(result.Succeeded, result.Error + Environment.NewLine + result.BuildOutput);
            var functions = result.Manifest!.UnitDispositionLedger!.Entries.Where(static unit => unit.Kind == PowerShellCompilationUnitKind.Function).ToArray();
            Assert.Equal(2, functions.Length);
            Assert.All(functions, unit => Assert.True(unit.UsesNativeFunctionBinding && unit.EmittedClrMethod, unit.Name));
            return result.ArtifactPath!;
        }

        const string probe = """
            $ErrorActionPreference = 'Stop'
            foreach ($path in $paths) {
                $module = Import-Module -Name $path -Force -PassThru
                Read-FirstRegistration 3
                Read-SecondRegistration 3
                Remove-Module -ModuleInfo $module -Force
            }
            """;
        // Desktop reuses the loaded assembly; Core requires distinct assembly identities in one process.
        var originalPath = Build(original, artifactName);
        var reorderedPath = Build(reordered, framework == "net472" ? artifactName : artifactName + ".Second");
        var paths = "$paths=@('" + EscapeStatementErrorPath(originalPath) + "','" + EscapeStatementErrorPath(reorderedPath) + "'); ";
        var observed = RunStatementErrorProbe(host, paths + probe, original.RootPath, "reordered-native-registration");
        Assert.True(observed.ExitCode == 0, observed.StandardOutput + observed.StandardError);
        Assert.True(string.IsNullOrWhiteSpace(observed.StandardError), observed.StandardError);
        Assert.Equal(new[] { "13", "23", "13", "23" }, observed.StandardOutput.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }

    public static IEnumerable<object[]> NativeRegistrationFailureHosts()
        => StatementErrorHosts().SelectMany(configuration => new[] { false, true }
            .Select(wholeFunction => new[] { configuration[0], configuration[1], (object)wholeFunction }));
}
