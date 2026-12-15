using System.Runtime.InteropServices;
using PowerForge;
using Xunit;

namespace PowerForge.Tests;

public sealed partial class PowerShellCompilationArtifactHardeningTests
{
    [Theory]
    [Trait("Category", "PowerShellCompilerGate")]
    [MemberData(nameof(PowerShellCompilationArtifactBuilderTests.StatementErrorHosts), MemberType = typeof(PowerShellCompilationArtifactBuilderTests))]
    public void BinaryProcessRecord_EmitsEachBoundRecord(string framework, string host)
    {
        using var fixture = ArtifactFixture.Create("""
            function Get-Label {
                [CmdletBinding()]
                param([Parameter(ValueFromPipeline, Mandatory)][int]$Number, [string]$Prefix = 'item')
                process { "$Prefix-$Number" }
            }
            Export-ModuleMember -Function Get-Label
            """, ".psm1");
        var result = new PowerShellCompilationArtifactBuilder().Build(new PowerShellCompilationBuildSpec(
            fixture.ScriptPath, fixture.OutputPath, "PowerForge.ProcessLabel",
            PowerShellCompilationArtifactKind.BinaryModule, PowerShellCompilationMode.Strict,
            allowUnreviewedDependencyResolution: true) { TargetFramework = framework });
        Assert.True(result.Succeeded, result.Error + result.BuildOutput);
        Assert.False(result.Manifest!.UsesPowerShellRuntimeFallback);
        foreach (var path in new[] { fixture.ScriptPath, result.ArtifactPath! })
        {
            var run = Run(host, "-NoProfile", "-NonInteractive", "-Command", $$"""
                $ErrorActionPreference = 'Stop'
                Import-Module '{{path.Replace("'", "''")}}'
                @(3,1,3 | Get-Label; Get-Label -Number 7 -Prefix 'n'; @() | Get-Label) -join '|'
                """);
            Assert.True(run.ExitCode == 0, run.StandardError);
            Assert.Equal("item-3|item-1|item-3|n-7", run.StandardOutput.Trim());
        }
    }

    [Theory]
    [Trait("Category", "PowerShellCompilerGate")]
    [MemberData(nameof(PowerShellCompilationArtifactBuilderTests.StatementErrorHosts), MemberType = typeof(PowerShellCompilationArtifactBuilderTests))]
    public void BinaryProcessRecord_PreservesLocalsOnlyWithinOneInvocation(string framework, string host)
    {
        using var fixture = ArtifactFixture.Create(". $PSScriptRoot/Decode.ps1", ".psm1");
        File.WriteAllText(Path.Combine(fixture.RootPath, "Decode.ps1"), """
            function ConvertFrom-Text {
                [CmdletBinding()]
                param([Parameter(ValueFromPipeline, Mandatory)][string]$Text)
                process {
                    $bytes = [Convert]::FromBase64String($Text)
                    [System.Text.Encoding]::UTF8.GetString($bytes)
                }
            }
            """);
        var (source, artifact) = BuildRecordModule(fixture, framework, "ConvertFrom-Text");
        foreach (var path in new[] { source, artifact })
        {
            VerifyRecordInvocation(path, host);
        }
    }

    private static (string Source, string Artifact) BuildRecordModule(ArtifactFixture fixture, string framework, string function)
    {
        var source = Path.ChangeExtension(fixture.ScriptPath, ".psd1");
        File.WriteAllText(source, $$"""
            @{ RootModule = '{{Path.GetFileName(fixture.ScriptPath)}}'; ModuleVersion = '1.0.0'; FunctionsToExport = '{{function}}' }
            """);
        var compiler = new PowerShellCompiler();
        var request = new PowerShellCompilationRequest(source)
        {
            Mode = PowerShellCompilationMode.Strict, OutputDirectory = fixture.OutputPath, TargetFramework = framework
        };
        var check = compiler.Check(request);
        Assert.True(check.CanProceed, string.Join(Environment.NewLine, check.Diagnostics.Select(item => item.Message)));
        var result = compiler.BuildReviewed(compiler.Prepare(request), check.ProposedReview!);
        Assert.True(result.Succeeded, result.Error + result.BuildOutput);
        Assert.False(result.Manifest!.UsesPowerShellRuntimeFallback);
        return (source, result.ArtifactPath!);
    }

    private static void VerifyRecordInvocation(string path, string host)
    {
        var run = Run(host, "-NoProfile", "-NonInteractive", "-Command", $$"""
            $module = Import-Module '{{path.Replace("'", "''")}}' -ErrorAction Stop -PassThru
            $Error.Clear()
            @(
                & $module {
                    $Text = 'outside'
                    $trace = [Collections.Generic.List[string]]::new()
                    $items = foreach ($encoded in 'YQ==','Yg==','Yw==') {
                        $item = [pscustomobject]@{Trace=$trace; Encoded=$encoded}
                        $item | Add-Member ScriptMethod ToString {
                            $priorBytes = Get-Variable bytes -Scope 1 -ValueOnly -EA Ignore
                            $this.Trace.Add('prior=' + $Text + ':' + (Get-Variable Marker -Scope 1 -ValueOnly -EA Ignore) + ':' + ($priorBytes -join ','))
                            Set-Variable Marker -Scope 1 -Value $this.Encoded
                            $this.Encoded
                        } -Force
                        $item
                    }
                    @('ZA==') + $items | ConvertFrom-Text
                    $trace
                    $trace.Clear()
                    $items = foreach ($encoded in 'YQ==','!','!') {
                        $item = [pscustomobject]@{Trace=$trace; Encoded=$encoded}
                        $item | Add-Member ScriptMethod ToString {
                            $this.Trace.Add([string](Get-Variable ErrorActionPreference -Scope 1 -ValueOnly))
                            if ($this.Encoded -eq '!') {
                                Set-Variable ErrorActionPreference -Scope 1 -Value ([System.Management.Automation.ActionPreference]::Continue)
                                Set-Variable bytes -Scope 1 -Value ([object[]]@(65))
                            } else {
                                Set-Variable bytes -Scope 1 -Value ([object[]]@('invalid'))
                            }
                            $this.Encoded
                        } -Force
                        $item
                    }
                    $items | ConvertFrom-Text -EA Stop 2>$null
                    $trace
                }
                $Error.Clear()
                'YWJj','!','ZGVm' | ConvertFrom-Text -EA SilentlyContinue
                $Error.Count
                $Error.Clear()
                $global:bytes = [byte[]]@(65)
                '!' | ConvertFrom-Text -EA SilentlyContinue
                $Error.Count
                & $module {
                    $item = [pscustomobject]@{}
                    $item | Add-Member ScriptMethod ToString {
                        Remove-Variable bytes -Scope 1 -EA Ignore
                        '!'
                    } -Force
                    'Yg==',$item | ConvertFrom-Text -EA SilentlyContinue
                    $item | Add-Member ScriptMethod ToString {
                        Set-Variable bytes -Scope 1 -Value ([object[]]@('invalid'))
                        '!'
                    } -Force
                    $global:Error.Clear()
                    $item | ConvertFrom-Text -EA SilentlyContinue
                    $global:Error[0].FullyQualifiedErrorId
                    $item | Add-Member ScriptMethod ToString {
                        Set-Variable bytes -Scope 1 -Value ([byte[]]@(65))
                        '!'
                    } -Force
                    $global:Error.Clear()
                    ConvertFrom-Text -Text $item -EA SilentlyContinue
                    $global:Error.Count
                }
                try { '!' | ConvertFrom-Text -EA Stop } catch { 'caught' }
            ) -join '|'
            """);
        Assert.True(run.ExitCode == 0, run.StandardError);
        Assert.Equal("d|a|b|c|prior=::100|prior=:YQ==:97|prior=:Yg==:98|a|A|A|Stop|Stop|Continue|abc|abc|def|1|2|b|b|MethodArgumentConversionInvalidCastArgument|A|1|caught", run.StandardOutput.Trim());
    }

    [Theory]
    [Trait("Category", "PowerShellCompilerGate")]
    [MemberData(nameof(PowerShellCompilationArtifactBuilderTests.StatementErrorHosts), MemberType = typeof(PowerShellCompilationArtifactBuilderTests))]
    public void BinaryProcessRecord_EnumeratesRetainedScalarsAndEvaluatesArgumentsBeforeConversion(string framework, string host)
    {
        using var fixture = ArtifactFixture.Create("""
            function ConvertFrom-Label {
                [CmdletBinding()]
                param([Parameter(ValueFromPipeline, Mandatory)][string]$Text)
                process {
                    $value = [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($Text))
                    $value
                    $bytes = [Convert]::FromBase64String($Text)
                    [Text.Encoding]::UTF8.GetString($bytes, [int]::Parse('bad'), 1)
                }
            }
            """, ".psm1");
        var (source, artifact) = BuildRecordModule(fixture, framework, "ConvertFrom-Label");
        foreach (var path in new[] { source, artifact })
        {
            var run = Run(host, "-NoProfile", "-NonInteractive", "-Command", $$"""
                $module = Import-Module '{{path.Replace("'", "''")}}' -ErrorAction Stop -PassThru
                & $module {
                    $item = [pscustomobject]@{}
                    $item | Add-Member ScriptMethod ToString {
                        Set-Variable value -Scope 1 -Value ([object[]]@(65,'raw'))
                        Set-Variable bytes -Scope 1 -Value ([object[]]@('invalid'))
                        '!'
                    } -Force
                    ('YQ==',$item | ConvertFrom-Label -EA SilentlyContinue |
                        ForEach-Object { $_.GetType().Name + '=' + $_ }) -join '|'
                    $global:Error[0].FullyQualifiedErrorId
                }
                """);
            Assert.True(run.ExitCode == 0, run.StandardError);
            Assert.Equal("String=a|Int32=65|String=raw\nFormatException", run.StandardOutput.Trim().Replace("\r", ""));
        }
    }

    [Theory]
    [Trait("Category", "PowerShellCompilerGate")]
    [MemberData(nameof(PowerShellCompilationArtifactBuilderTests.StatementErrorHosts), MemberType = typeof(PowerShellCompilationArtifactBuilderTests))]
    public void BinaryProcessRecord_BareOutputKeepsCallbackValueTypes(string framework, string host)
    {
        using var fixture = ArtifactFixture.Create("""
            function ConvertFrom-Raw {
                [CmdletBinding()]
                param([Parameter(ValueFromPipeline, Mandatory)][string]$Text)
                process {
                    $bytes = [Convert]::FromBase64String($Text)
                    $bytes -is [object[]]
                    $bytes -isnot [byte[]]
                    $bytes
                }
            }
            """, ".psm1");
        var (source, artifact) = BuildRecordModule(fixture, framework, "ConvertFrom-Raw");
        foreach (var path in new[] { source, artifact })
        {
            var run = Run(host, "-NoProfile", "-NonInteractive", "-Command", $$"""
                $module = Import-Module '{{path.Replace("'", "''")}}' -ErrorAction Stop -PassThru
                & $module {
                    $item = [pscustomobject]@{}
                    $item | Add-Member ScriptMethod ToString {
                        Set-Variable bytes -Scope 1 -Value ([object[]]@(65,'raw'))
                        '!'
                    } -Force
                    ('YQ==',$item,'Yg==' | ConvertFrom-Raw -EA SilentlyContinue |
                        ForEach-Object { $_.GetType().Name + '=' + $_ }) -join '|'
                }
                """);
            Assert.True(run.ExitCode == 0, run.StandardError);
            Assert.Equal("Boolean=False|Boolean=False|Byte=97|Boolean=True|Boolean=True|Int32=65|String=raw|Boolean=False|Boolean=False|Byte=98", run.StandardOutput.Trim());
        }
    }

    [Fact]
    [Trait("Category", "PowerShellCompilerGate")]
    public void BinaryProcessRecord_RejectsStaticOverloadChoiceForRetainedVariables()
    {
        using var fixture = ArtifactFixture.Create("""
            function ConvertTo-Flag {
                [CmdletBinding()]
                param([Parameter(ValueFromPipeline, Mandatory)][string]$Text)
                process {
                    $value = [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($Text))
                    [Convert]::ToBoolean($value)
                }
            }
            """, ".psm1");
        var check = new PowerShellCompiler().Check(new PowerShellCompilationRequest(fixture.ScriptPath)
        {
            Mode = PowerShellCompilationMode.Strict, TargetFramework = "net10.0"
        });
        Assert.False(check.CanProceed);
        Assert.Contains(check.Diagnostics, diagnostic => diagnostic.Message.Contains("retained process local", StringComparison.Ordinal));
    }

    [Theory]
    [Trait("Category", "PowerShellCompilerGate")]
    [InlineData("[int[]]$Buffer = 7", "$Buffer[0]; [Array]::Clear($Buffer, 0, 1)")]
    [InlineData("[Threading.SpinWait]$Spinner", "$Spinner.SpinOnce(); $Spinner.Count")]
    public void BinaryProcessRecord_RejectsReinitializingMutableParameters(string parameter, string body)
    {
        using var fixture = ArtifactFixture.Create($$"""
            function Get-Buffer {
                [CmdletBinding()]
                param([Parameter(ValueFromPipeline)][int]$Number, {{parameter}})
                process { {{body}} }
            }
            """, ".psm1");
        var check = new PowerShellCompiler().Check(new PowerShellCompilationRequest(fixture.ScriptPath)
        {
            Mode = PowerShellCompilationMode.Strict, TargetFramework = "net10.0"
        });
        Assert.False(check.CanProceed);
    }

    [Theory]
    [Trait("Category", "PowerShellCompilerGate")]
    [InlineData("$total += $Text; $total")]
    [InlineData("$ErrorActionPreference = [string]::Concat('S', 'top'); [Convert]::FromBase64String($Text)")]
    [InlineData("$VerbosePreference = [string]::Concat('S', 'top'); $Text")]
    [InlineData("$bytes = [Convert]::FromBase64String($Text); $bytes[0]")]
    [InlineData("$input")]
    [InlineData("$x = $Text.Trim(); $x = $Text.Trim(); $x")]
    [InlineData("$Text = $Text.Trim(); $Text")]
    [InlineData("$n = [int]::Parse($Text); $n")]
    public void BinaryProcessRecord_RejectsUnprovenRecordState(string body)
    {
        using var fixture = ArtifactFixture.Create($$"""
            function Get-Record {
                [CmdletBinding()]
                param([Parameter(ValueFromPipeline, Mandatory)][string]$Text)
                process { {{body}} }
            }
            """, ".psm1");
        var check = new PowerShellCompiler().Check(new PowerShellCompilationRequest(fixture.ScriptPath)
        {
            Mode = PowerShellCompilationMode.Strict, TargetFramework = "net10.0"
        });
        Assert.False(check.CanProceed);
    }

    [Fact]
    [Trait("Category", "PowerShellCompilerGate")]
    public void Build_BinaryModulePreservesWildcardAndLiteralFileSystemQueries()
    {
        using var fixture = ArtifactFixture.Create("""
            function Test-Pattern { [CmdletBinding()] param([string]$Path) return [bool](Microsoft.PowerShell.Management\Test-Path "FileSystem::$Path" -PathType Leaf -EA Ignore) }
            function Test-Exact { [CmdletBinding()] param([string]$Path) return [bool](Microsoft.PowerShell.Management\Test-Path -LiteralPath "FileSystem::$Path" -EA Ignore) }
            function Test-Directory { [CmdletBinding()] param([string]$Path) return [bool](Microsoft.PowerShell.Management\Test-Path -Path "FileSystem::$Path" -PathType Container -EA Ignore) }
            """, ".psm1");
        var result = new PowerShellCompilationArtifactBuilder().Build(new PowerShellCompilationBuildSpec(
            fixture.ScriptPath, fixture.OutputPath, "PowerForge.PathQueries",
            PowerShellCompilationArtifactKind.BinaryModule, PowerShellCompilationMode.Strict,
            allowUnreviewedDependencyResolution: true) { TargetFramework = "net10.0" });
        Assert.True(result.Succeeded, result.Error + result.BuildOutput);
        File.WriteAllText(Path.Combine(fixture.RootPath, "case1.txt"), "yes");
        var command = $$"""
            $ErrorActionPreference = 'Stop'
            $root = '{{fixture.RootPath.Replace("'", "''")}}'
            $pattern = Join-Path $root 'case[1].txt'
            foreach ($path in '{{fixture.ScriptPath.Replace("'", "''")}}','{{result.ArtifactPath!.Replace("'", "''")}}') {
                $module = Import-Module $path -PassThru
                @((Test-Pattern $pattern),(Test-Exact $pattern),(Test-Directory $root)) -join '|'
                Remove-Module $module
            }
            """;
        var run = Run("pwsh", "-NoProfile", "-NonInteractive", "-Command", command);
        Assert.True(run.ExitCode == 0, run.StandardError);
        Assert.Equal(new[] { "True|False|True", "True|False|True" },
            run.StandardOutput.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries));
    }

    [Fact]
    public void Transpile_BinaryModuleBindsBoundedHostedBooleanCommands()
    {
        using var fixture = ArtifactFixture.Create(
            "function Test-ExistingPath { [CmdletBinding()] param([string] $Path) return [bool](Microsoft.PowerShell.Management\\Test-Path -LiteralPath \"FileSystem::$Path\" -EA Ignore) }; " +
            "function Test-LeafPath { [CmdletBinding()] param([string] $Path) if (Microsoft.PowerShell.Management\\Test-Path -PSPath \"FileSystem::$Path\" -PathType Leaf -ErrorAction Ignore) { return $true }; return $false }; " +
            "function Test-ValidPath { [CmdletBinding()] param() return [bool](Microsoft.PowerShell.Management\\Test-Path -LiteralPath 'FileSystem::proof' -IsValid -ErrorAction Ignore) }",
            ".psm1");

        var typed = new PowerShellTypedCompilationTranspiler().TranspileForBinaryModule(
            new[] { fixture.ScriptPath },
            "PowerForge.HostedBooleanModule",
            "CompiledPowerShell",
            "net10.0");

        Assert.Empty(typed.Diagnostics.Select(static diagnostic => diagnostic.Message));
        Assert.Equal(3, typed.Methods.Length);
        Assert.All(typed.Methods, static method =>
        {
            Assert.True(method.RequiresPowerShellCommandRegions);
            Assert.False(method.RequiresPowerShellStreams);
            Assert.False(method.RequiresPowerShellRuntimeState);
            Assert.Equal(1, method.HostedRegionSiteCount);
            var provider = Assert.Single(method.CommandProviders);
            Assert.Equal("powerforge.command.hosted-boolean.test-path", provider.ProviderId);
            Assert.Equal(PowerShellCompilationCommandFamily.HostedBooleanQuery, provider.Family);
            Assert.False(provider.Adapter.RuntimeFree);
        });
        Assert.Contains("Microsoft.PowerShell.Management\\\\Test-Path", typed.SourceCode, StringComparison.Ordinal);
        Assert.Contains("-LiteralPath $__pfArg0 -PathType $__pfArg1", typed.SourceCode, StringComparison.Ordinal);
        Assert.Contains("-LiteralPath $__pfArg0 -IsValid -ErrorAction $__pfArg1", typed.SourceCode, StringComparison.Ordinal);
        Assert.Contains("LanguagePrimitives.IsTrue(__invokePowerShellCapture", typed.SourceCode, StringComparison.Ordinal);
    }

    [Fact]
    public void Analyze_HostedBooleanCommandsRejectUnboundedShapesAndRuntimeFreeTargets()
    {
        using var fixture = ArtifactFixture.Create(
            "function Test-DynamicPathType { param([string] $Path, [string] $Kind) return [bool](Test-Path -LiteralPath \"FileSystem::$Path\" -PathType $Kind -EA Ignore) }; " +
            "function Test-DynamicPath { param([string] $Path) return [bool](Test-Path -LiteralPath $Path -EA Ignore) }; " +
            "function Test-MultiplePaths { param([string[]] $Path) return [bool](Test-Path -LiteralPath $Path -EA Ignore) }; " +
            "function Test-WildcardPathSet { return [bool](Test-Path -Path 'FileSystem::*' -EA Ignore) }; " +
            "function Test-LocalVariableProviderPath { [string] $Present = 'yes'; return [bool](Test-Path -LiteralPath 'Variable:\\Present' -EA Ignore) }; " +
            "function Test-LocalFunctionProviderPath { return [bool](Test-Path -LiteralPath 'Function:\\Get-Local' -EA Ignore) }; " +
            "function Test-LocalAliasProviderPath { return [bool](Test-Path -LiteralPath 'Alias:\\local' -EA Ignore) }; " +
            "function Test-QualifiedVariableProviderPath { return [bool](Test-Path -LiteralPath 'Microsoft.PowerShell.Core\\Variable::Present' -EA Ignore) }; " +
            "function Test-QualifiedFunctionProviderPath { return [bool](Test-Path -LiteralPath 'Microsoft.PowerShell.Core\\Function::Get-Local' -EA Ignore) }; " +
            "function Test-QualifiedAliasProviderPath { return [bool](Test-Path -LiteralPath 'Microsoft.PowerShell.Core\\Alias::local' -EA Ignore) }; " +
            "function Test-MissingErrorPolicy { return [bool](Test-Path -LiteralPath 'FileSystem::proof') }; " +
            "function Test-CrossProfileAlias { return [bool](Test-Path -LP 'FileSystem::proof' -EA Ignore) }; " +
            "function Test-RedirectedPath { return [bool](Test-Path -LiteralPath 'FileSystem::proof' -EA Ignore 2>$null) }",
            ".psm1");

        var hybrid = new PowerShellCompilationAnalyzer().Analyze(new PowerShellCompilationSpec(
            fixture.ScriptPath,
            PowerShellCompilationMode.Hybrid,
            capabilities: PowerShellCompilationCapability.PowerShellStreams |
                          PowerShellCompilationCapability.PowerShellHostTypes |
                          PowerShellCompilationCapability.BoundParameters));

        Assert.All(Assert.Single(hybrid.Files).Units, static unit =>
            Assert.Contains(unit.Diagnostics, static diagnostic => diagnostic.FeatureId == "command.test-path"));

        using var strictFixture = ArtifactFixture.Create(
            "function Test-ExistingPath { return [bool](Test-Path -LiteralPath 'FileSystem::proof' -EA Ignore) }",
            ".psm1");
        var strict = new PowerShellCompilationAnalyzer().Analyze(new PowerShellCompilationSpec(
            strictFixture.ScriptPath,
            PowerShellCompilationMode.Strict,
            capabilities: PowerShellCompilationCapability.None));

        var strictUnit = Assert.Single(Assert.Single(strict.Files).Units);
        Assert.Contains(strictUnit.Diagnostics, static diagnostic => diagnostic.FeatureId == "command.test-path");
    }

    [Fact]
    public void Transpile_AndStrictLibraryRejectHostedBooleanCommandsBeforeSourceEmission()
    {
        using var fixture = ArtifactFixture.Create(
            "function Test-ExistingPath { return [bool](Test-Path -LiteralPath 'FileSystem::proof' -EA Ignore) }",
            ".psm1");

        var typed = new PowerShellTypedCompilationTranspiler().Transpile(fixture.ScriptPath);

        Assert.Empty(typed.Methods);
        Assert.Contains(typed.Diagnostics, static diagnostic => diagnostic.FeatureId == "command.test-path");
        Assert.DoesNotContain("__invokePowerShellCapture", typed.SourceCode, StringComparison.Ordinal);
        Assert.DoesNotContain("System.Management.Automation", typed.SourceCode, StringComparison.Ordinal);

        var result = new PowerShellCompilationArtifactBuilder().Build(new PowerShellCompilationBuildSpec(
            fixture.ScriptPath,
            fixture.OutputPath,
            "PowerForge.RuntimeFreeHostedBoolean",
            PowerShellCompilationArtifactKind.Library,
            PowerShellCompilationMode.Strict,
            allowUnreviewedDependencyResolution: true));

        Assert.False(result.Succeeded);
        Assert.Null(result.ArtifactPath);
        Assert.True(string.IsNullOrWhiteSpace(result.BuildOutput), result.BuildOutput);
        Assert.Contains("No PowerShell functions were eligible", result.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void Analyze_LocalProviderStatePathsRemainHostedAcrossPinnedWindowsProfiles()
    {
        using var fixture = ArtifactFixture.Create(
            "function Test-LocalProviderState { [CmdletBinding()] param() [string] $Present = 'yes'; " +
            "return [bool](Test-Path -LiteralPath 'Microsoft.PowerShell.Core\\Variable::Present' -EA Ignore) }",
            ".psm1");
        var analysis = new PowerShellCompilationAnalyzer().Analyze(new PowerShellCompilationSpec(
            fixture.ScriptPath,
            PowerShellCompilationMode.Hybrid,
            capabilities: PowerShellCompilationCapabilities.BinaryModule));

        Assert.Contains(Assert.Single(Assert.Single(analysis.Files).Units).Diagnostics,
            static diagnostic => diagnostic.FeatureId == "command.test-path");
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) return;

        const string proof = "& { $Present = 'yes'; function Test-ProviderForms { }; Set-Alias local Test-ProviderForms; " +
                             "@((Test-Path -LiteralPath 'Microsoft.PowerShell.Core\\Variable::Present' -EA Ignore)," +
                             "(Test-Path -LiteralPath 'Microsoft.PowerShell.Core\\Function::Test-ProviderForms' -EA Ignore)," +
                             "(Test-Path -LiteralPath 'Microsoft.PowerShell.Core\\Alias::local' -EA Ignore)) -join '|' }";
        var windowsPowerShell = Run("powershell.exe", "-NoProfile", "-NonInteractive", "-Command", proof);
        var powerShell = Run("pwsh", "-NoProfile", "-NonInteractive", "-Command", proof);
        Assert.Equal((0, "True|True|True"), (windowsPowerShell.ExitCode, windowsPowerShell.StandardOutput.Trim()));
        Assert.Equal((0, "True|True|True"), (powerShell.ExitCode, powerShell.StandardOutput.Trim()));
    }

    [Fact]
    public void Build_BinaryModulePropagatesBoundParameterPresenceFromHostedArguments()
    {
        using var fixture = ArtifactFixture.Create(
            "function Test-BoundPath { [CmdletBinding()] param([string] $Optional) " +
            "return [bool](Microsoft.PowerShell.Management\\Test-Path -LiteralPath ('FileSystem::' + [string]$PSBoundParameters.ContainsKey('Optional')) -EA Ignore) }; " +
            "function Test-NestedBoundPath { [CmdletBinding(SupportsShouldProcess)] param([string] $Optional) " +
            "return [bool](Microsoft.PowerShell.Management\\Test-Path -LiteralPath ('FileSystem::' + [string]$PSCmdlet.ShouldProcess([string]$PSBoundParameters.ContainsKey('Optional'))) -EA Ignore) }; " +
            "function Test-DiscoveredBoundName { [CmdletBinding()] param([string] $Optional) " +
            "return [bool](Microsoft.PowerShell.Core\\Get-Command -Name ([string]$PSBoundParameters.ContainsKey('Optional')) -EA Ignore) }; " +
            "function Test-HostedShouldProcess { [CmdletBinding(SupportsShouldProcess)] param([string] $Optional) " +
            "return $PSCmdlet.ShouldProcess([string][bool](Microsoft.PowerShell.Management\\Test-Path -LiteralPath ('FileSystem::' + [string]$PSBoundParameters.ContainsKey('Optional')) -EA Ignore)) }",
            ".psm1");
        var result = new PowerShellCompilationArtifactBuilder().Build(new PowerShellCompilationBuildSpec(
            fixture.ScriptPath,
            fixture.OutputPath,
            "PowerForge.HostedBooleanBoundParameters",
            PowerShellCompilationArtifactKind.BinaryModule,
            PowerShellCompilationMode.Strict,
            allowUnreviewedDependencyResolution: true)
        {
            TargetFramework = "net10.0",
            EmitSource = true
        });

        Assert.True(result.Succeeded, result.Error + Environment.NewLine + result.BuildOutput);
        Assert.Equal(4, result.Manifest!.CompiledMethods);
        var methods = new PowerShellTypedCompilationTranspiler().TranspileForBinaryModule(
            new[] { fixture.ScriptPath },
            "PowerForge.HostedBooleanBoundParameters",
            "CompiledPowerShell",
            "net10.0").Methods;
        Assert.Equal(4, methods.Length);
        Assert.All(methods, static method => Assert.True(method.RequiresPowerShellBoundParameters));
        Assert.True(Assert.Single(methods, static method => method.SourceName == "Test-NestedBoundPath").RequiresPowerShellRuntimeState);
        var nestedHosted = Assert.Single(methods, static method => method.SourceName == "Test-HostedShouldProcess");
        Assert.True(nestedHosted.RequiresPowerShellRuntimeState);
        Assert.True(nestedHosted.RequiresPowerShellCommandRegions);
        Assert.Equal(1, nestedHosted.HostedRegionSiteCount);
        Assert.Contains(nestedHosted.CommandProviders, static provider => provider.ProviderId == "powerforge.command.hosted-boolean.test-path");
        Assert.Contains("__boundParameters", File.ReadAllText(Path.Combine(result.GeneratedSourcePath!, "CompiledPowerShell.cs")), StringComparison.Ordinal);
    }

    [Fact]
    public void Build_HybridBasicFunctionKeepsTestPathOnPowerShellCommandLookup()
    {
        using var fixture = ArtifactFixture.Create(
            "function Test-BasicPath { return [bool](Test-Path -LiteralPath 'FileSystem::missing' -EA Ignore) }; " +
            "Export-ModuleMember -Function Test-BasicPath",
            ".psm1");
        var result = new PowerShellCompilationArtifactBuilder().Build(new PowerShellCompilationBuildSpec(
            fixture.ScriptPath,
            fixture.OutputPath,
            "PowerForge.HostedBooleanBasicFunction",
            PowerShellCompilationArtifactKind.BinaryModule,
            PowerShellCompilationMode.Hybrid,
            allowUnreviewedDependencyResolution: true));

        Assert.True(result.Succeeded, result.Error + Environment.NewLine + result.BuildOutput);
        Assert.DoesNotContain(
            result.Manifest!.CommandProviders,
            static provider => provider.ProviderId == "powerforge.command.hosted-boolean.test-path");
        var unit = Assert.Single(result.Manifest.UnitDispositionLedger!.Entries, static entry => entry.Name == "Test-BasicPath");
        Assert.Equal(1, unit.RuntimeCommandRegions);
        const string command = "Test-BasicPath; function global:Test-Path { $true }; Test-BasicPath";
        var original = Run("pwsh", "-NoProfile", "-NonInteractive", "-Command",
            $"Import-Module -Name '{fixture.ScriptPath.Replace("'", "''", StringComparison.Ordinal)}' -Force; {command}");
        var compiled = Run("pwsh", "-NoProfile", "-NonInteractive", "-Command",
            $"Import-Module -Name '{result.ArtifactPath!.Replace("'", "''", StringComparison.Ordinal)}' -Force; {command}");

        Assert.Equal((0, "False" + Environment.NewLine + "True", string.Empty), (original.ExitCode, original.StandardOutput.Trim(), original.StandardError.Trim()));
        Assert.Equal((original.ExitCode, original.StandardOutput.Trim(), original.StandardError.Trim()),
            (compiled.ExitCode, compiled.StandardOutput.Trim(), compiled.StandardError.Trim()));
    }

    [Fact]
    public void Analyze_CrossProfileTestPathContractRejectsPowerShellSevenOnlyAlias()
    {
        using var fixture = ArtifactFixture.Create(
            "function Test-Alias { [CmdletBinding()] param() return [bool](Test-Path -LP 'FileSystem::proof' -EA Ignore) }",
            ".psm1");
        var analysis = new PowerShellCompilationAnalyzer().Analyze(new PowerShellCompilationSpec(
            fixture.ScriptPath,
            PowerShellCompilationMode.Hybrid,
            capabilities: PowerShellCompilationCapabilities.BinaryModule));

        Assert.Contains(Assert.Single(Assert.Single(analysis.Files).Units).Diagnostics,
            static diagnostic => diagnostic.FeatureId == "command.test-path");
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) return;

        var windowsPowerShell = Run("powershell.exe", "-NoProfile", "-NonInteractive", "-Command",
            "Microsoft.PowerShell.Management\\Test-Path -LP 'C:\\'");
        var powerShell = Run("pwsh", "-NoProfile", "-NonInteractive", "-Command",
            "Microsoft.PowerShell.Management\\Test-Path -LP 'C:\\'");
        Assert.NotEqual(0, windowsPowerShell.ExitCode);
        Assert.Contains("NamedParameterNotFound", windowsPowerShell.StandardError, StringComparison.OrdinalIgnoreCase);
        Assert.Equal((0, "True"), (powerShell.ExitCode, powerShell.StandardOutput.Trim()));
    }

    [Theory]
    [InlineData("net10.0", "pwsh")]
    [InlineData("net472", "powershell.exe")]
    public void Build_BinaryModulePreservesHostedTestPathSemantics(string targetFramework, string host)
    {
        if (targetFramework == "net472" && !RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) return;
        using var fixture = ArtifactFixture.Create(
            "function Test-ExistingPath { [CmdletBinding()] param([string] $TargetLocation) return [bool](Microsoft.PowerShell.Management\\Test-Path -LiteralPath \"FileSystem::$TargetLocation\" -EA Ignore) }; " +
            "function Test-LeafPath { [CmdletBinding()] param([string] $TargetLocation) return [bool](Microsoft.PowerShell.Management\\Test-Path -LiteralPath \"FileSystem::$TargetLocation\" -PathType Leaf -ErrorAction Ignore) }; " +
            "function Test-ContainerPath { [CmdletBinding()] param([string] $TargetLocation) if (Microsoft.PowerShell.Management\\Test-Path -LiteralPath \"FileSystem::$TargetLocation\" -PathType Container -EA Ignore) { return $true }; return $false }; " +
            "function Test-ValidPath { [CmdletBinding()] param([string] $TargetLocation) return [bool](Microsoft.PowerShell.Management\\Test-Path -LiteralPath \"FileSystem::$TargetLocation\" -IsValid -EA Ignore) }",
            ".psm1");
        var existingFile = Path.Combine(fixture.RootPath, "value.txt");
        File.WriteAllText(existingFile, "value");
        var missingFile = Path.Combine(fixture.RootPath, "missing.txt");
        var wildcardPath = Path.Combine(fixture.RootPath, "*.txt");
        var result = new PowerShellCompilationArtifactBuilder().Build(new PowerShellCompilationBuildSpec(
            fixture.ScriptPath,
            fixture.OutputPath,
            "PowerForge.HostedBooleanModule",
            PowerShellCompilationArtifactKind.BinaryModule,
            PowerShellCompilationMode.Strict,
            allowUnreviewedDependencyResolution: true)
        {
            TargetFramework = targetFramework
        });

        Assert.True(result.Succeeded, result.Error + Environment.NewLine + result.BuildOutput);
        var provider = Assert.Single(result.Manifest!.CommandProviders);
        Assert.Equal("powerforge.command.hosted-boolean.test-path", provider.ProviderId);
        Assert.True(result.Manifest.RequiresPowerShellRuntime);
        var ledger = Assert.IsType<PowerShellCompilationUnitDispositionLedger>(result.Manifest.UnitDispositionLedger);
        Assert.All(ledger.Entries, static entry =>
        {
            Assert.Equal(1, entry.RuntimeCommandRegions);
            Assert.Equal(1, entry.BoundaryCrossings);
        });

        var calls =
            $"@(" +
            $"(Test-ExistingPath '{existingFile.Replace("'", "''", StringComparison.Ordinal)}')," +
            $"(Test-ExistingPath '{missingFile.Replace("'", "''", StringComparison.Ordinal)}' -ErrorVariable pathError)," +
            $"($pathError.Count)," +
            $"(Test-ExistingPath '{wildcardPath.Replace("'", "''", StringComparison.Ordinal)}')," +
            $"(Test-LeafPath '{existingFile.Replace("'", "''", StringComparison.Ordinal)}')," +
            $"(Test-LeafPath '{fixture.RootPath.Replace("'", "''", StringComparison.Ordinal)}')," +
            $"(Test-LeafPath '{wildcardPath.Replace("'", "''", StringComparison.Ordinal)}')," +
            $"(Test-ContainerPath '{fixture.RootPath.Replace("'", "''", StringComparison.Ordinal)}')," +
            $"(Test-ValidPath '{existingFile.Replace("'", "''", StringComparison.Ordinal)}')) -join '|'";
        var original = Run(host, "-NoProfile", "-NonInteractive", "-Command",
            $"Import-Module -Name '{fixture.ScriptPath.Replace("'", "''", StringComparison.Ordinal)}' -Force; {calls}");
        var compiled = Run(host, "-NoProfile", "-NonInteractive", "-Command",
            $"Import-Module -Name '{result.ArtifactPath!.Replace("'", "''", StringComparison.Ordinal)}' -Force; {calls}");

        Assert.Equal(0, original.ExitCode);
        Assert.True(compiled.ExitCode == 0, compiled.StandardError + Environment.NewLine + compiled.StandardOutput);
        Assert.Equal(original.StandardOutput.Trim(), compiled.StandardOutput.Trim());
        Assert.Equal("True|False|0|False|True|False|False|True|True", compiled.StandardOutput.Trim());
        Assert.True(string.IsNullOrWhiteSpace(original.StandardError), original.StandardError);
        Assert.True(string.IsNullOrWhiteSpace(compiled.StandardError), compiled.StandardError);
    }
}
