using System.Diagnostics;
using System.Management.Automation.Language;

namespace PowerForge.Tests;

[Trait("Category", "PowerShellCompilation")]
public sealed class PowerShellCompilationAutomatedReviewRegressionTests
{
    [Fact]
    public void Build_StrictExecutableBindsExplicitEmptyCollection()
    {
        using var fixture = Fixture.Create(
            "param([Parameter(Mandatory)][AllowEmptyCollection()][string[]] $Values); return $Values.Length");
        var result = BuildExecutable(fixture, "PowerForge.EmptyCollection");

        Assert.True(result.Succeeded, result.Error + Environment.NewLine + result.BuildOutput);
        var empty = Run(result.ArtifactPath!, "--Values");
        var populated = Run(result.ArtifactPath!, "--Values", "one", "--Values", "two");
        var omitted = Run(result.ArtifactPath!);

        Assert.Equal((0, "0", string.Empty), Normalize(empty));
        Assert.Equal((0, "2", string.Empty), Normalize(populated));
        Assert.NotEqual(0, omitted.ExitCode);
        Assert.Contains("Required parameter", omitted.StandardError, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Build_StrictExecutableRejectsExplicitEmptyCollectionWhenNotNullOrEmptyIsRequired()
    {
        using var fixture = Fixture.Create(
            "param([Parameter(Mandatory)][AllowEmptyCollection()][ValidateNotNullOrEmpty()][string[]] $Values); return $Values.Length");
        var result = BuildExecutable(fixture, "PowerForge.ValidatedEmptyCollection");

        Assert.True(result.Succeeded, result.Error + Environment.NewLine + result.BuildOutput);
        var empty = Run(result.ArtifactPath!, "--Values");
        var populated = Run(result.ArtifactPath!, "--Values", "one");

        Assert.NotEqual(0, empty.ExitCode);
        Assert.Contains("does not allow null or empty values", empty.StandardError, StringComparison.OrdinalIgnoreCase);
        Assert.Equal((0, "1", string.Empty), Normalize(populated));
    }

    [Fact]
    public void Analyze_StrictExecutableRejectsBinaryOnlyParameterMetadata()
    {
        using var fixture = Fixture.Create(
            "[CmdletBinding()] param([Parameter(HelpMessage='Pattern')][SupportsWildcards()][string] $Name); return $Name");
        var executable = new PowerShellCompilationAnalyzer().Analyze(new PowerShellCompilationSpec(
            fixture.ScriptPath,
            PowerShellCompilationMode.Strict,
            targetFramework: "net10.0",
            capabilities: PowerShellCompilationCapabilities.TypedExecutable));
        var binary = new PowerShellCompilationAnalyzer().Analyze(new PowerShellCompilationSpec(
            fixture.ScriptPath,
            PowerShellCompilationMode.Strict,
            targetFramework: "net10.0",
            capabilities: PowerShellCompilationCapabilities.BinaryModule));

        Assert.False(Assert.Single(Assert.Single(executable.Files).Units).IsCompilable);
        Assert.True(Assert.Single(Assert.Single(binary.Files).Units).IsCompilable);
    }

    [Fact]
    public void Analyze_JaggedArrayIsNotAProcessArgument()
    {
        using var fixture = Fixture.Create("param([int[][]] $Values); return $Values.Length");
        var plan = new PowerShellCompilationAnalyzer().Analyze(new PowerShellCompilationSpec(
            fixture.ScriptPath,
            PowerShellCompilationMode.Strict,
            targetFramework: "net10.0",
            capabilities: PowerShellCompilationCapabilities.TypedExecutable));
        var parameter = Assert.Single(Assert.Single(Assert.Single(plan.Files).Units).Parameters);

        Assert.False(parameter.TypeCapabilities.HasFlag(PowerShellCompilationParameterTypeCapability.ProcessArgument));
        Assert.False(Assert.Single(Assert.Single(plan.Files).Units).IsCompilable);
    }

    [Fact]
    public void Build_StrictExecutableDoesNotValidateOmittedLiteralDefault()
    {
        using var fixture = Fixture.Create("param([ValidateRange(1,5)][int] $Value = 7); return $Value");
        var result = BuildExecutable(fixture, "PowerForge.InvalidDefault");

        Assert.True(result.Succeeded, result.Error + Environment.NewLine + result.BuildOutput);
        var omitted = Run(result.ArtifactPath!);
        Assert.Equal(0, omitted.ExitCode);
        Assert.Equal("7", omitted.StandardOutput.Trim());
        Assert.True(string.IsNullOrWhiteSpace(omitted.StandardError), omitted.StandardError);
    }

    [Fact]
    public void Build_BinaryModulePreservesAuthoredOutputType()
    {
        using var fixture = Fixture.Create(
            "function Get-DeclaredValue { [OutputType([string[]])] param() return 'Ada' }; Export-ModuleMember -Function Get-DeclaredValue",
            ".psm1");
        var typed = new PowerShellTypedCompilationTranspiler().TranspileForBinaryModule(
            new[] { fixture.ScriptPath }, "PowerForge.DeclaredOutput", "CompiledPowerShell", "net10.0");
        Assert.True(typed.Methods.Length == 1, string.Join(Environment.NewLine, typed.Diagnostics.Select(static diagnostic => diagnostic.Message)));
        var method = typed.Methods[0];
        Assert.Equal(typeof(string[]).FullName, method.DeclaredOutputType);
        Assert.True(method.DeclaredOutputTypeIsSemanticContract);

        var result = new PowerShellCompilationArtifactBuilder().Build(new PowerShellCompilationBuildSpec(
            fixture.ScriptPath,
            fixture.OutputPath,
            "PowerForge.DeclaredOutput",
            PowerShellCompilationArtifactKind.BinaryModule,
            PowerShellCompilationMode.Strict, allowUnreviewedDependencyResolution: true));
        Assert.True(result.Succeeded, result.Error + Environment.NewLine + result.BuildOutput);
        var path = result.ArtifactPath!.Replace("'", "''", StringComparison.Ordinal);
        var run = Run("pwsh", "-NoProfile", "-NonInteractive", "-Command",
            $"Import-Module -Name '{path}' -Force; (Get-Command Get-DeclaredValue).OutputType[0].Type.FullName");
        Assert.Equal((0, typeof(string[]).FullName, string.Empty), Normalize(run));
    }

    [Theory]
    [InlineData("net10.0", "pwsh")]
    [InlineData("net472", "powershell")]
    public void Build_BinaryModulePreservesResolvedAdvisoryOutputTypeNameWithoutAClrSignatureReference(
        string targetFramework,
        string host)
    {
        const string advisoryTypeName = "System.Management.Automation.PSDriveInfo";
        using var fixture = Fixture.Create(
            $"function Get-DeclaredValue {{ [OutputType([{advisoryTypeName}])] param() return 'Ada' }}; Export-ModuleMember -Function Get-DeclaredValue",
            ".psm1");
        var typed = new PowerShellTypedCompilationTranspiler().TranspileForBinaryModule(
            new[] { fixture.ScriptPath }, "PowerForge.AdvisoryOutput", "CompiledPowerShell", targetFramework);

        Assert.True(
            typed.Methods.Length == 1,
            string.Join(Environment.NewLine, typed.Diagnostics.Select(static diagnostic => diagnostic.Message)));
        var method = typed.Methods[0];
        Assert.Equal(advisoryTypeName, method.DeclaredOutputType);
        Assert.False(method.DeclaredOutputTypeIsSemanticContract);
        var spec = new PowerShellCompilationBuildSpec(
            fixture.ScriptPath,
            fixture.OutputPath,
            "PowerForge.AdvisoryOutput",
            PowerShellCompilationArtifactKind.BinaryModule,
            PowerShellCompilationMode.Strict,
            allowUnreviewedDependencyResolution: true)
        {
            TargetFramework = targetFramework
        };
        var result = new PowerShellCompilationArtifactBuilder().Build(spec);

        Assert.True(result.Succeeded, result.Error + Environment.NewLine + result.BuildOutput);
        var path = result.ArtifactPath!.Replace("'", "''", StringComparison.Ordinal);
        var run = Run(host, "-NoProfile", "-NonInteractive", "-Command",
            $"Import-Module -Name '{path}' -Force; " +
            "$command = Get-Command Get-DeclaredValue; " +
            "[Console]::Write(\"$($command.OutputType[0].Name)|$($command.OutputType[0].Type.FullName)|$(Get-DeclaredValue)\")");

        Assert.Equal((0, $"{advisoryTypeName}|{advisoryTypeName}|Ada", string.Empty), Normalize(run));
    }

    [Theory]
    [InlineData("net10.0", "pwsh")]
    [InlineData("net472", "powershell")]
    public void Build_BinaryModulePreservesUnresolvedStringOutputTypeAsAdvisoryMetadata(
        string targetFramework,
        string host)
    {
        using var fixture = Fixture.Create(
            "function Get-DeclaredValue { [OutputType('PSScriptTools.Widget')] param() return 41 }; Export-ModuleMember -Function Get-DeclaredValue",
            ".psm1");
        var typed = new PowerShellTypedCompilationTranspiler().TranspileForBinaryModule(
            new[] { fixture.ScriptPath }, "PowerForge.StringOutput", "CompiledPowerShell", targetFramework);

        var method = Assert.Single(typed.Methods);
        Assert.Equal("PSScriptTools.Widget", method.DeclaredOutputType);
        Assert.False(method.DeclaredOutputTypeIsSemanticContract);
        var result = new PowerShellCompilationArtifactBuilder().Build(new PowerShellCompilationBuildSpec(
            fixture.ScriptPath,
            fixture.OutputPath,
            "PowerForge.StringOutput",
            PowerShellCompilationArtifactKind.BinaryModule,
            PowerShellCompilationMode.Strict,
            allowUnreviewedDependencyResolution: true)
        {
            TargetFramework = targetFramework
        });

        Assert.True(result.Succeeded, result.Error + Environment.NewLine + result.BuildOutput);
        const string observation = "$command = Get-Command Get-DeclaredValue; " +
                                   "[Console]::Write(\"$($command.OutputType[0].Name)|$($command.OutputType[0].Type.FullName)|$((Get-DeclaredValue).GetType().FullName)|$(Get-DeclaredValue)\")";
        var originalPath = fixture.ScriptPath.Replace("'", "''", StringComparison.Ordinal);
        var generatedPath = result.ArtifactPath!.Replace("'", "''", StringComparison.Ordinal);
        var original = Run(host, "-NoProfile", "-NonInteractive", "-Command",
            $"Import-Module -Name '{originalPath}' -Force; " + observation);
        var generated = Run(host, "-NoProfile", "-NonInteractive", "-Command",
            $"Import-Module -Name '{generatedPath}' -Force; " + observation);
        Assert.Equal((0, "PSScriptTools.Widget||System.Int32|41", string.Empty), Normalize(original));
        Assert.Equal(Normalize(original), Normalize(generated));
    }

    [Theory]
    [Trait("Category", "PowerShellCompilerGate")]
    [InlineData("net10.0", "pwsh")]
    [InlineData("net472", "powershell")]
    public void Build_BinaryModulePreservesSelectedParameterSetAndPipelineDefault(string targetFramework, string host)
    {
        using var fixture = Fixture.Create("""
            function Get-Scale {
                [CmdletBinding()]
                param(
                    [Parameter(ParameterSetName='Large')]
                    [Parameter(ParameterSetName='Small')]
                    [Parameter(Mandatory, Position=0, ValueFromPipeline, ValueFromPipelineByPropertyName)]
                    [int]$Size,
                    [Parameter(Mandatory,ParameterSetName='Large')][switch]$Large,
                    [Parameter(Mandatory,ParameterSetName='Small')][switch]$Small
                )
                switch ($PSCmdlet.ParameterSetName) {
                    'Large' { $factor = 1TB }
                    default { $factor = 1KB }
                }
                $factor
                $Size
            }
            Export-ModuleMember -Function Get-Scale
            """, ".psm1");
        var result = new PowerShellCompilationArtifactBuilder().Build(new PowerShellCompilationBuildSpec(
            fixture.ScriptPath, fixture.OutputPath, "PowerForge.SelectedSet",
            PowerShellCompilationArtifactKind.BinaryModule, PowerShellCompilationMode.Strict,
            allowUnreviewedDependencyResolution: true) { TargetFramework = targetFramework });
        Assert.True(result.Succeeded, result.Error + Environment.NewLine + result.BuildOutput);
        const string observation = "$ErrorActionPreference='Stop'; [Console]::Write((@(Get-Scale 7 -Large; 8,9 | Get-Scale -Small) -join '|'))";
        var original = Run(host, "-NoProfile", "-NonInteractive", "-Command",
            $"Import-Module -Name '{fixture.ScriptPath.Replace("'", "''", StringComparison.Ordinal)}' -Force; " + observation);
        var generated = Run(host, "-NoProfile", "-NonInteractive", "-Command",
            $"Import-Module -Name '{result.ArtifactPath!.Replace("'", "''", StringComparison.Ordinal)}' -Force; " + observation);
        Assert.Equal((0, "1099511627776|7|1024|9", string.Empty), Normalize(original));
        Assert.Equal(Normalize(original), Normalize(generated));
    }

    [Theory]
    [InlineData("net10.0", "pwsh")]
    [InlineData("net472", "powershell")]
    public void Build_BinaryModulePreservesOutputTypeListsAndParameterSets(string targetFramework, string host)
    {
        using var fixture = Fixture.Create("""
            function Get-Multiple {
                [OutputType('None', 'System.String')]
                param()
                'value'
            }
            function Get-BySet {
                [CmdletBinding()]
                [OutputType('First.Record', ParameterSetName='First')]
                [OutputType('Second.Record', ParameterSetName='Second')]
                param(
                    [Parameter(ParameterSetName='First')][switch]$First,
                    [Parameter(ParameterSetName='Second')][switch]$Second
                )
                'value'
            }
            Export-ModuleMember -Function Get-Multiple, Get-BySet
            """, ".psm1");
        var result = new PowerShellCompilationArtifactBuilder().Build(new PowerShellCompilationBuildSpec(
            fixture.ScriptPath, fixture.OutputPath, "PowerForge.OutputTypeLists",
            PowerShellCompilationArtifactKind.BinaryModule, PowerShellCompilationMode.Strict,
            allowUnreviewedDependencyResolution: true) { TargetFramework = targetFramework });

        Assert.True(result.Succeeded, result.Error + Environment.NewLine + result.BuildOutput);
        const string observation = "$multiple=Get-Command Get-Multiple; $sets=Get-Command Get-BySet; " +
                                   "[Console]::Write((@($multiple.OutputType.Name) -join ',') + '|' + " +
                                   "(@($sets.OutputType.Name) -join ',') + '|' + (Get-Multiple) + '|' + (Get-BySet -First))";
        var original = Run(host, "-NoProfile", "-NonInteractive", "-Command",
            $"Import-Module -Name '{fixture.ScriptPath.Replace("'", "''", StringComparison.Ordinal)}' -Force; " + observation);
        var generated = Run(host, "-NoProfile", "-NonInteractive", "-Command",
            $"Import-Module -Name '{result.ArtifactPath!.Replace("'", "''", StringComparison.Ordinal)}' -Force; " + observation);
        Assert.Equal((0, "None,System.String|First.Record,Second.Record|value|value", string.Empty), Normalize(original));
        Assert.Equal(Normalize(original), Normalize(generated));

        var setMetadata = Run(host, "-NoProfile", "-NonInteractive", "-Command",
            $"Import-Module -Name '{result.ArtifactPath!.Replace("'", "''", StringComparison.Ordinal)}' -Force; " +
            "$attrs=(Get-Command Get-BySet).ImplementingType.GetCustomAttributes([System.Management.Automation.OutputTypeAttribute],$false); " +
            "[Console]::Write((@($attrs | ForEach-Object { $_.ParameterSetName }) -join ','))");
        Assert.Equal((0, "First,Second", string.Empty), Normalize(setMetadata));
    }

    [Theory]
    [InlineData("[OutputType(' ')]")]
    public void Transpile_DoesNotAdmitOtherOutputTypeStringShapesWithoutTheirMetadataContract(
        string attribute)
    {
        using var fixture = Fixture.Create(
            $"function Get-DeclaredValue {{ {attribute} param() return 41 }}; Export-ModuleMember -Function Get-DeclaredValue",
            ".psm1");
        var typed = new PowerShellTypedCompilationTranspiler().TranspileForBinaryModule(
            new[] { fixture.ScriptPath }, "PowerForge.UnrepresentedOutput", "CompiledPowerShell", "net10.0");

        Assert.DoesNotContain(typed.Methods, static method => method.SourceName == "Get-DeclaredValue");
        Assert.Contains(typed.Diagnostics, static diagnostic => diagnostic.FeatureId == PowerShellCompilationFeatureIds.ParameterMetadata);
    }

    [Fact]
    public void Resolve_StringOutputTypeRequiresAdvisoryMetadataCapability()
    {
        var ast = Parser.ParseInput("function Get-Value { [OutputType('Widget')] param() return 41 }", out _, out _);
        var function = Assert.Single(ast.FindAll(static node => node is FunctionDefinitionAst, searchNestedScriptBlocks: false)
            .OfType<FunctionDefinitionAst>());

        foreach (var capabilities in new[]
                 {
                     PowerShellCompilationCapabilities.TypedLibrary,
                     PowerShellCompilationCapabilities.TypedExecutable
                 })
            Assert.False(PowerShellOutputTypeSemanticPolicy.TryResolve(
                function.Body, "net10.0", capabilities, out _, out _, out _));
        Assert.True(PowerShellOutputTypeSemanticPolicy.TryResolve(
            function.Body, "net10.0", PowerShellCompilationCapabilities.BinaryModule,
            out var contract, out _, out _));
        Assert.Null(contract.SemanticType);
        Assert.Equal("Widget", contract.MetadataTypeName);
    }

    [Theory]
    [InlineData("[OutputType('First', 'Second')]")]
    [InlineData("[OutputType('First', ParameterSetName='One')] [OutputType('Second', ParameterSetName='Two')]")]
    [InlineData("[OutputType([string], [datetime])]")]
    public void Resolve_OutputTypeCollectionsRequireAdvisoryMetadataCapability(string attributes)
    {
        var source = $"function Get-Value {{ {attributes} param() return 41 }}";
        var ast = Parser.ParseInput(source, out _, out _);
        var function = Assert.Single(ast.FindAll(static node => node is FunctionDefinitionAst, searchNestedScriptBlocks: false)
            .OfType<FunctionDefinitionAst>());

        foreach (var capabilities in new[]
                 {
                     PowerShellCompilationCapabilities.TypedLibrary,
                     PowerShellCompilationCapabilities.TypedExecutable
                 })
            Assert.False(PowerShellOutputTypeSemanticPolicy.TryResolve(
                function.Body, "net10.0", capabilities, out _, out _, out _));
        Assert.True(PowerShellOutputTypeSemanticPolicy.TryResolve(
            function.Body, "net10.0", PowerShellCompilationCapabilities.BinaryModule,
            out var contract, out _, out _));
        Assert.Null(contract.SemanticType);

        using var fixture = Fixture.Create(source, ".psm1");
        var strict = new PowerShellCompilationAnalyzer().Analyze(new PowerShellCompilationSpec(
            fixture.ScriptPath, PowerShellCompilationMode.Strict, targetFramework: "net10.0",
            capabilities: PowerShellCompilationCapabilities.TypedLibrary));
        Assert.False(Assert.Single(Assert.Single(strict.Files).Units).IsCompilable);
    }

    [Fact]
    public void Build_Net472BinaryModulePreservesPortableGenericSemanticOutputType()
    {
        using var fixture = Fixture.Create(
            "function Get-DeclaredValue { [OutputType([System.Collections.Generic.List[string]])] param() return 'Ada' }; Export-ModuleMember -Function Get-DeclaredValue",
            ".psm1");
        var spec = new PowerShellCompilationBuildSpec(
            fixture.ScriptPath,
            fixture.OutputPath,
            "PowerForge.GenericOutput",
            PowerShellCompilationArtifactKind.BinaryModule,
            PowerShellCompilationMode.Strict,
            allowUnreviewedDependencyResolution: true)
        {
            TargetFramework = "net472"
        };
        var result = new PowerShellCompilationArtifactBuilder().Build(spec);

        Assert.True(result.Succeeded, result.Error + Environment.NewLine + result.BuildOutput);
        var path = result.ArtifactPath!.Replace("'", "''", StringComparison.Ordinal);
        var run = Run("powershell", "-NoProfile", "-NonInteractive", "-Command",
            $"Import-Module -Name '{path}' -Force; " +
            "$type = (Get-Command Get-DeclaredValue).OutputType[0].Type; " +
            "[Console]::Write(\"$($type.GetGenericTypeDefinition().FullName)|$($type.GenericTypeArguments[0].FullName)\")");

        Assert.Equal((0, "System.Collections.Generic.List`1|System.String", string.Empty), Normalize(run));
    }

    [Fact]
    public void Analyze_AdvisoryOutputTypeNameRequiresGeneratedCommandHost()
    {
        using var fixture = Fixture.Create(
            "function Get-DeclaredValue { [OutputType([System.Management.Automation.ErrorRecord])] param() return 'Ada' }",
            ".psm1");
        var binary = new PowerShellCompilationAnalyzer().Analyze(new PowerShellCompilationSpec(
            fixture.ScriptPath,
            PowerShellCompilationMode.Strict,
            targetFramework: "net10.0",
            capabilities: PowerShellCompilationCapabilities.BinaryModule));
        var executable = new PowerShellCompilationAnalyzer().Analyze(new PowerShellCompilationSpec(
            fixture.ScriptPath,
            PowerShellCompilationMode.Strict,
            targetFramework: "net10.0",
            capabilities: PowerShellCompilationCapabilities.TypedExecutable));

        var binaryUnit = Assert.Single(Assert.Single(binary.Files).Units);
        Assert.True(
            binaryUnit.IsCompilable,
            string.Join(Environment.NewLine, binaryUnit.Diagnostics.Select(static diagnostic => diagnostic.Message)));
        Assert.False(Assert.Single(Assert.Single(executable.Files).Units).IsCompilable);
    }

    [Theory]
    [InlineData("[Console]::OutputEncoding = [Text.Encoding]::GetEncoding(65001)", "0|")]
    [InlineData("return 7", "1|7")]
    public void Build_BinaryModulePreservesAdvisoryVoidOutputType(string body, string expected)
    {
        using var fixture = Fixture.Create(
            $"function Invoke-DeclaredVoid {{ [OutputType([void])] param() {body} }}; Export-ModuleMember -Function Invoke-DeclaredVoid",
            ".psm1");
        var typed = new PowerShellTypedCompilationTranspiler().TranspileForBinaryModule(
            new[] { fixture.ScriptPath }, "PowerForge.DeclaredVoidOutput", "CompiledPowerShell", "net10.0");
        var method = Assert.Single(typed.Methods);
        Assert.Equal(typeof(void).FullName, method.DeclaredOutputType);
        var result = new PowerShellCompilationArtifactBuilder().Build(new PowerShellCompilationBuildSpec(
            fixture.ScriptPath,
            fixture.OutputPath,
            "PowerForge.DeclaredVoidOutput",
            PowerShellCompilationArtifactKind.BinaryModule,
            PowerShellCompilationMode.Strict, allowUnreviewedDependencyResolution: true));

        Assert.True(result.Succeeded, result.Error + Environment.NewLine + result.BuildOutput);
        var path = result.ArtifactPath!.Replace("'", "''", StringComparison.Ordinal);
        var run = Run("pwsh", "-NoProfile", "-NonInteractive", "-Command",
            $"Import-Module -Name '{path}' -Force; " +
            "$command = Get-Command Invoke-DeclaredVoid; " +
            "$values = @(Invoke-DeclaredVoid); " +
            "$text = @($command.OutputType[0].Type.FullName; [string] $values.Count; $values -join ',') -join '|'; " +
            "[Console]::Write($text)");

        Assert.Equal((0, "System.Void|" + expected, string.Empty), Normalize(run));
    }

    [Fact]
    public void Build_LocalCallerInfersOutputBehindAdvisoryVoidMetadata()
    {
        using var fixture = Fixture.Create(
            "function Get-DeclaredVoid { [OutputType([void])] param() return 7 }; " +
            "function Get-ConsumedValue { [int] $Value = Get-DeclaredVoid; return $Value }; " +
            "Export-ModuleMember -Function Get-DeclaredVoid, Get-ConsumedValue",
            ".psm1");
        var result = new PowerShellCompilationArtifactBuilder().Build(new PowerShellCompilationBuildSpec(
            fixture.ScriptPath,
            fixture.OutputPath,
            "PowerForge.DeclaredVoidLocalCall",
            PowerShellCompilationArtifactKind.BinaryModule,
            PowerShellCompilationMode.Strict,
            allowUnreviewedDependencyResolution: true));

        Assert.True(result.Succeeded, result.Error + Environment.NewLine + result.BuildOutput);
        var path = result.ArtifactPath!.Replace("'", "''", StringComparison.Ordinal);
        var run = Run("pwsh", "-NoProfile", "-NonInteractive", "-Command",
            $"Import-Module -Name '{path}' -Force; " +
            "$metadata = (Get-Command Get-DeclaredVoid).OutputType[0].Type.FullName; " +
            "[Console]::Write(\"$metadata|$(Get-ConsumedValue)\")");

        Assert.Equal((0, "System.Void|7", string.Empty), Normalize(run));
    }

    [Fact]
    public void Build_BinaryModuleAvoidsAuthoredTemporaryIdentifierCollisions()
    {
        using var fixture = Fixture.Create(
            "function Test-GeneratedName { param([string] $__pf_wildcard_left_0, [string] $Text) " +
            "return $Text -like $__pf_wildcard_left_0 }; Export-ModuleMember -Function Test-GeneratedName",
            ".psm1");
        var result = new PowerShellCompilationArtifactBuilder().Build(new PowerShellCompilationBuildSpec(
            fixture.ScriptPath,
            fixture.OutputPath,
            "PowerForge.TemporaryIdentifiers",
            PowerShellCompilationArtifactKind.BinaryModule,
            PowerShellCompilationMode.Strict, allowUnreviewedDependencyResolution: true));

        Assert.True(result.Succeeded, result.Error + Environment.NewLine + result.BuildOutput);
        var path = result.ArtifactPath!.Replace("'", "''", StringComparison.Ordinal);
        var run = Run("pwsh", "-NoProfile", "-NonInteractive", "-Command",
            $"Import-Module -Name '{path}' -Force; Test-GeneratedName -__pf_wildcard_left_0 'A*' -Text 'Ada'");
        Assert.Equal((0, "True", string.Empty), Normalize(run));
    }

    [Fact]
    public void Analyze_SwitchHostTypesStayBinaryModuleOnly()
    {
        using var fixture = Fixture.Create(
            "function Test-SwitchTypes { param([switch[]] $Apples) return [switch] $true }",
            ".psm1");
        var binary = new PowerShellCompilationAnalyzer().Analyze(new PowerShellCompilationSpec(
            fixture.ScriptPath,
            PowerShellCompilationMode.Strict,
            targetFramework: "net10.0",
            capabilities: PowerShellCompilationCapabilities.BinaryModule));
        var executable = new PowerShellCompilationAnalyzer().Analyze(new PowerShellCompilationSpec(
            fixture.ScriptPath,
            PowerShellCompilationMode.Strict,
            targetFramework: "net10.0",
            capabilities: PowerShellCompilationCapabilities.TypedExecutable));
        var artifact = new PowerShellCompilationArtifactBuilder().Build(new PowerShellCompilationBuildSpec(
            fixture.ScriptPath,
            fixture.OutputPath,
            "PowerForge.SwitchHostTypes",
            PowerShellCompilationArtifactKind.BinaryModule,
            PowerShellCompilationMode.Strict, allowUnreviewedDependencyResolution: true));

        var binaryUnit = Assert.Single(Assert.Single(binary.Files).Units);
        Assert.True(binaryUnit.IsCompilable, string.Join(Environment.NewLine, binaryUnit.Diagnostics.Select(static diagnostic => diagnostic.Message)));
        Assert.False(Assert.Single(Assert.Single(executable.Files).Units).IsCompilable);
        Assert.True(artifact.Succeeded, artifact.Error + Environment.NewLine + artifact.BuildOutput);
    }

    [Fact]
    public void PublicModelConstructorRetainsNamedOptionalArguments()
    {
        var method = new PowerShellCompiledMethod(
            "Get-Compatible",
            "Get_Compatible",
            typeof(string).FullName!,
            Array.Empty<PowerShellCompilationParameter>(),
            1,
            sourcePath: null,
            requiresPowerShellStreams: false,
            commandBinding: null,
            requiresPowerShellRuntimeState: true);

        Assert.True(method.RequiresPowerShellRuntimeState);
    }

    [Fact]
    public void Analyze_RejectsUnresolvableOutputType()
    {
        using var fixture = Fixture.Create("function Get-Value { [OutputType([Missing.Type])] param() return 1 }", ".psm1");
        var plan = new PowerShellCompilationAnalyzer().Analyze(new PowerShellCompilationSpec(
            fixture.ScriptPath,
            PowerShellCompilationMode.Strict,
            targetFramework: "net10.0",
            capabilities: PowerShellCompilationCapabilities.BinaryModule));

        Assert.False(Assert.Single(Assert.Single(plan.Files).Units).IsCompilable);
    }

    [Fact]
    public void PublicModelConstructorsRetainPriorSignatures()
    {
        AssertConstructor<PowerShellCompilationParameter>(
            typeof(string), typeof(string), typeof(bool), typeof(bool), typeof(bool), typeof(string[]),
            typeof(bool), typeof(PowerShellCompilationValidation[]));
        AssertConstructor<PowerShellCompilationParameter>(
            typeof(string), typeof(string), typeof(bool), typeof(bool), typeof(bool), typeof(string[]),
            typeof(bool), typeof(PowerShellCompilationValidation[]), typeof(PowerShellCompilationParameterTypeCapability),
            typeof(PowerShellCompilationParameterBinding[]), typeof(bool), typeof(bool), typeof(bool));
        AssertConstructor<PowerShellCompilationParameter>(
            typeof(string), typeof(string), typeof(bool), typeof(bool), typeof(bool), typeof(string[]),
            typeof(bool), typeof(PowerShellCompilationValidation[]), typeof(PowerShellCompilationParameterTypeCapability),
            typeof(PowerShellCompilationParameterBinding[]), typeof(bool), typeof(bool), typeof(bool),
            typeof(PowerShellCompilationLiteral));
        AssertConstructor<PowerShellCompiledMethod>(
            typeof(string), typeof(string), typeof(string), typeof(PowerShellCompilationParameter[]), typeof(int),
            typeof(string), typeof(bool), typeof(bool), typeof(string[]), typeof(bool), typeof(bool));
        AssertConstructor<PowerShellCompiledMethod>(
            typeof(string), typeof(string), typeof(string), typeof(PowerShellCompilationParameter[]), typeof(int),
            typeof(string), typeof(bool), typeof(bool), typeof(string[]), typeof(bool), typeof(bool),
            typeof(PowerShellCompilationCommandBinding), typeof(bool));
        AssertConstructor<PowerShellCompilationCensusProduct>(
            typeof(string), typeof(string), typeof(int), typeof(int), typeof(int), typeof(int), typeof(int), typeof(double),
            typeof(PowerShellCompilationCensusBlocker[]), typeof(PowerShellCompilationFeatureImpact[]),
            typeof(PowerShellCompilationDependencySummary[]), typeof(PowerShellCompilationResourceSummary));
        AssertConstructor<PowerShellCompilationCensusProduct>(
            typeof(string), typeof(string), typeof(int), typeof(int), typeof(int), typeof(int), typeof(int), typeof(double),
            typeof(PowerShellCompilationCensusBlocker[]), typeof(PowerShellCompilationFeatureImpact[]),
            typeof(PowerShellCompilationDependencySummary[]), typeof(PowerShellCompilationResourceSummary),
            typeof(PowerShellCompilationCoverageBreakdown), typeof(string), typeof(PowerShellCompilationFeatureImpact[]));
        AssertConstructor<PowerShellCompilationCensusResult>(
            typeof(string), typeof(PowerShellCompilationCensusProduct[]), typeof(PowerShellCompilationCensusRegression[]),
            typeof(PowerShellCompilationFeatureImpact[]), typeof(PowerShellCompilationFeaturePair[]));
        AssertConstructor<PowerShellCompilationCensusResult>(
            typeof(string), typeof(PowerShellCompilationCensusProduct[]), typeof(PowerShellCompilationCensusRegression[]),
            typeof(PowerShellCompilationFeatureImpact[]), typeof(PowerShellCompilationFeaturePair[]),
            typeof(PowerShellCompilationCensusSourceDrift[]), typeof(PowerShellCompilationFeatureImpact[]),
            typeof(PowerShellCompilationFeaturePair[]));
    }

    private static void AssertConstructor<T>(params Type[] parameterTypes)
        => Assert.NotNull(typeof(T).GetConstructor(parameterTypes));

    private static PowerShellCompilationBuildResult BuildExecutable(Fixture fixture, string name)
        => new PowerShellCompilationArtifactBuilder().Build(new PowerShellCompilationBuildSpec(
            fixture.ScriptPath,
            fixture.OutputPath,
            name,
            PowerShellCompilationArtifactKind.Executable,
            PowerShellCompilationMode.Strict, allowUnreviewedDependencyResolution: true)
        {
            SingleFile = false,
            EmitSource = true
        });

    private static (int ExitCode, string StandardOutput, string StandardError) Run(string fileName, params string[] arguments)
    {
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = fileName,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            }
        };
        foreach (var argument in arguments) process.StartInfo.ArgumentList.Add(argument);
        process.Start();
        var stdout = process.StandardOutput.ReadToEnd();
        var stderr = process.StandardError.ReadToEnd();
        Assert.True(process.WaitForExit(120_000), $"Process '{fileName}' timed out.");
        return (process.ExitCode, stdout, stderr);
    }

    private static (int ExitCode, string StandardOutput, string StandardError) Normalize(
        (int ExitCode, string StandardOutput, string StandardError) result)
        => (result.ExitCode, result.StandardOutput.Trim(), result.StandardError.Trim());

    private sealed class Fixture : IDisposable
    {
        private Fixture(string rootPath, string scriptPath)
        {
            RootPath = rootPath;
            ScriptPath = scriptPath;
            OutputPath = Path.Combine(rootPath, "output");
        }

        internal string RootPath { get; }
        internal string ScriptPath { get; }
        internal string OutputPath { get; }

        internal static Fixture Create(string source, string extension = ".ps1")
        {
            var root = Path.Combine(Path.GetTempPath(), "PowerForgeAutomatedReview-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            var sourcePath = Path.Combine(root, "Source" + extension);
            File.WriteAllText(sourcePath, source);
            return new Fixture(root, sourcePath);
        }

        public void Dispose()
        {
            try { Directory.Delete(RootPath, recursive: true); } catch { }
            var siblingArtifacts = Path.Combine(Directory.GetParent(RootPath)?.FullName ?? RootPath, "artifacts", new DirectoryInfo(RootPath).Name);
            try { Directory.Delete(siblingArtifacts, recursive: true); } catch { }
        }
    }
}
