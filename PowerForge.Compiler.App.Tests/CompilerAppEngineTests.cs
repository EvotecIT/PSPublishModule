using PowerForge;
using PowerForge.Compiler.App.Engine;
using PowerForge.Compiler.App.ViewModels;

namespace PowerForge.Compiler.App.Tests;

public sealed class CompilerAppEngineTests : IDisposable
{
    private readonly string _root = Path.Combine(AppContext.BaseDirectory, "pf-compiler-app-" + Guid.NewGuid().ToString("N"));

    public CompilerAppEngineTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public async Task CheckReportsAMissingPathAsAProblemInsteadOfThrowing()
    {
        var missing = Path.Combine(_root, "missing.ps1");

        var result = await new CompilerAppEngine().CheckAsync(missing, FileRules.Default, CancellationToken.None);

        Assert.Empty(result.Modes);
        Assert.Null(result.Recommended);
        var problem = Assert.Single(result.InputDiagnostics);
        Assert.Equal(CompileSeverity.Error, problem.Severity);
        Assert.Contains("does not exist", problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CheckReportsAnIncompatiblePowerShellRequirementInPackageMode()
    {
        var script = Write("Report.ps1", "#requires -Version 99.0\nGet-ChildItem -Path $PSScriptRoot | Select-Object Name\n");

        var result = await new CompilerAppEngine().CheckAsync(script, FileRules.Default, CancellationToken.None);

        Assert.Equal(PowerShellCompilationArtifactKind.Executable, result.Kind);
        var package = Assert.Single(result.Modes, static mode => mode.Mode == PowerShellCompilationMode.Package);
        Assert.Equal(CompileOutcome.Blocked, package.Outcome);
        var requires = Assert.Single(package.Diagnostics, static diagnostic => diagnostic.Severity == CompileSeverity.Error);
        Assert.Equal(1, requires.Line);
        Assert.Equal(script, requires.FilePath, ignoreCase: true);
        Assert.Contains("#requires", requires.Message, StringComparison.Ordinal);

    }

    [Fact]
    public async Task ReviewedSelectionBuildsAndRejectsChangedSource()
    {
        var script = Write("Reviewed.ps1", "return 21");
        var engine = new CompilerAppEngine();
        var target = new CompileTarget("local", PowerShellCompilationMode.Strict, "net10.0",
            ExpectedHostRid,
            PowerShellCompilationDeploymentModel.FrameworkDependent, "Supported", true);
        var output = Path.Combine(_root, "output");
        var request = new CompileRequest(script, PowerShellCompilationMode.Strict, target, output);
        var check = await engine.ReviewAsync(request, CancellationToken.None);
        Assert.NotNull(check.Review);

        var first = await engine.CompileAsync(request, check.Review, progress: null, CancellationToken.None);
        Assert.True(first.Succeeded, string.Join(Environment.NewLine, first.Diagnostics.Select(static item => item.Message)));
        var delivered = File.ReadAllBytes(first.ArtifactPath!);
        File.WriteAllText(script, "return 22");

        var second = await engine.CompileAsync(request, check.Review, progress: null, CancellationToken.None);
        Assert.False(second.Succeeded);
        Assert.Contains(second.Diagnostics, static diagnostic =>
            diagnostic.Message.Contains("review", StringComparison.OrdinalIgnoreCase) ||
            diagnostic.Message.Contains("lock", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(delivered, File.ReadAllBytes(first.ArtifactPath!));
    }

    [Fact]
    public async Task SavedReviewEnablesConfirmationOnlyForTheMatchingDesktopSelection()
    {
        var script = Write("Handoff.ps1", "return 21");
        var engine = new CompilerAppEngine();
        var model = new MainWindowViewModel(engine);
        await model.SetInputAsync(script);
        model.OutputDirectory = Path.Combine(_root, "handoff-output");
        model.SelectedMode = Assert.Single(model.Modes, mode => mode.Mode == PowerShellCompilationMode.Strict);
        var target = Assert.IsType<CompileTarget>(model.SelectedTarget);
        Assert.Equal(ExpectedHostRid, target.RuntimeIdentifier);
        Assert.Equal(PowerShellCompilationDeploymentModel.FrameworkDependent, target.Deployment);
        var selection = new CompileRequest(script, target.Mode, target, model.OutputDirectory);
        var sourceCheck = await engine.ReviewAsync(selection, CancellationToken.None);
        Assert.True(sourceCheck.Review is not null, string.Join(Environment.NewLine,
            sourceCheck.Diagnostics.Select(static item => item.Message)));
        var review = sourceCheck.Review!;
        var reviewPath = Path.Combine(_root, "incoming.review.json");
        PowerShellCompilationReviewFile.Write(reviewPath, review, sourceCheck.ModuleSourceDirectory);

        await model.OpenReviewAsync(reviewPath);

        Assert.True(model.HasReview, model.StatusText);
        Assert.Equal("Confirm and compile", model.CompileButtonText);
        Assert.False(Directory.Exists(model.OutputDirectory));
        var exportedPath = Path.Combine(_root, "outgoing.review.json");
        model.SaveReview(exportedPath);
        Assert.Equal(File.ReadAllBytes(reviewPath), File.ReadAllBytes(exportedPath));

        File.WriteAllText(script, "return 22");
        await model.OpenReviewAsync(reviewPath);
        Assert.False(model.HasReview);
        Assert.Contains(model.Diagnostics, item => item.Diagnostic.Message.Contains("dependencies differ", StringComparison.OrdinalIgnoreCase));
        Assert.False(Directory.Exists(model.OutputDirectory));

        File.WriteAllText(script, "return 21");
        var malformed = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(reviewPath))!;
        malformed["dependencyLock"]!["cycles"] = null;
        var malformedPath = Write("malformed.review.json", malformed.ToJsonString());
        await model.OpenReviewAsync(malformedPath);
        Assert.False(model.HasReview);
        Assert.Contains(model.Diagnostics, item => item.Diagnostic.Message.Contains("invalid graph structure", StringComparison.OrdinalIgnoreCase));
        Assert.False(Directory.Exists(model.OutputDirectory));
    }

    [Fact]
    public async Task PackageReviewPreservesPortableOutputAndShowsTheLockedPowerShellSdk()
    {
        var script = Write("Portable.ps1", "Write-Output 'daily report'");
        var engine = new CompilerAppEngine();
        var targets = engine.GetTargets(PowerShellCompilationMode.Package, PowerShellCompilationArtifactKind.Executable);
        var target = Assert.Single(targets, static target => string.IsNullOrEmpty(target.RuntimeIdentifier));
        Assert.Contains(targets, target => target.RuntimeIdentifier == ExpectedHostRid &&
            target.Deployment == PowerShellCompilationDeploymentModel.SelfContained);
        var check = await engine.ReviewAsync(new CompileRequest(script, target.Mode, target, null), CancellationToken.None);

        Assert.NotNull(check.Review?.Target);
        Assert.Empty(check.Review.Target.RuntimeIdentifier);
        Assert.False(check.Review.Target.SingleFile);
        var sdk = Assert.Single(check.Dependencies, static dependency => dependency.Name == "Microsoft.PowerShell.SDK");
        Assert.Contains("Version 7.6.11", sdk.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ReviewShowsBothTheMinimumAndResolvedModuleVersion()
    {
        Write("Parent.psm1", "function Get-Count { return 21 }");
        var parent = Write("Parent.psd1", """
            @{
                RootModule = 'Parent.psm1'
                ModuleVersion = '1.0.0'
                FunctionsToExport = @('Get-Count')
                RequiredModules = @(@{ ModuleName = 'Reports'; ModuleVersion = '2.0.0' })
            }
            """);
        Write("Reports.psm1", "function Get-Report { return 'ready' }");
        Write("Reports.psd1", "@{ RootModule = 'Reports.psm1'; ModuleVersion = '2.3.0' }");

        var engine = new CompilerAppEngine();
        var target = engine.GetTargets(PowerShellCompilationMode.Hybrid, PowerShellCompilationArtifactKind.BinaryModule)
            .Single(static item => item.TargetFramework == "net10.0");
        var check = await engine.ReviewAsync(new CompileRequest(parent, target.Mode, target, null), CancellationToken.None);

        Assert.NotNull(check.Review);
        var requirement = Assert.Single(check.Dependencies, static dependency => dependency.Name == "Reports" &&
            dependency.Detail.Contains("Minimum version 2.0.0", StringComparison.Ordinal));
        Assert.Contains("Version 2.3.0", requirement.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CheckCountsTypedFunctionAndOnlyAQualifiedHybridEntry()
    {
        var script = Write("Add.ps1", "function Add-Numbers {\n    param([int] $A, [int] $B)\n    return $A + $B\n}\nAdd-Numbers -A 2 -B 3\n");

        var result = await new CompilerAppEngine().CheckAsync(script, FileRules.Default, CancellationToken.None);

        var hybrid = Assert.Single(result.Modes, static mode => mode.Mode == PowerShellCompilationMode.Hybrid);
        Assert.Equal(CompileOutcome.Mixed, hybrid.Outcome);
        // The Hybrid native entry ABI is qualified only for Windows x64.
        Assert.Equal(OperatingSystem.IsWindows() && System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture == System.Runtime.InteropServices.Architecture.X64 ? 2 : 1,
            hybrid.TypedUnits);
        Assert.All(result.Modes, static mode => Assert.DoesNotContain(mode.Dependencies, static dependency => dependency.Name == "Add.ps1"));
    }

    [Fact]
    public async Task DynamicModuleNeedsExplicitFileSelectionBeforeItCanBeReviewed()
    {
        Write("Dynamic.psm1", "foreach ($file in $script:Helpers) { . $file.FullName }");
        var manifest = Write("Dynamic.psd1", "@{ RootModule = 'Dynamic.psm1'; ModuleVersion = '1.0.0' }");
        var model = new MainWindowViewModel(new CompilerAppEngine());
        await model.SetInputAsync(manifest);

        Assert.True(model.CanUseWholeFolder);
        Assert.True(model.FilesLoadedOnly);
        Assert.False(model.CanCompile);
        Assert.False(model.HasReview);
        Assert.Equal(PowerShellCompilationMode.Hybrid, model.SelectedMode?.Mode);
        Assert.Contains(model.Diagnostics, static item => item.IsError);

        model.OpenDetails();
        model.NewExclude = "images/**";
        model.AddExclude();
        Assert.False(model.CanUseWholeFolder);
        model.ExcludePatterns.Clear();
        Assert.True(model.CanUseWholeFolder);
        model.FilesWholeFolder = true;
        await model.CloseDetailsAsync();
        Assert.False(model.CanUseWholeFolder);
        Assert.True(model.CanCompile);
        Assert.False(model.HasReview);
        Assert.True(model.FilesWholeFolder);
    }

    [Fact]
    public async Task StrictModuleExplainsHostRequirementAndSearchesPlannedFunctions()
    {
        var module = Write("Greetings.psm1", """
            function Get-Greeting { param([string] $Name) "Hi $Name" }
            function Get-Count { return 12 }
            Export-ModuleMember -Function Get-Greeting, Get-Count
            """);
        var model = new MainWindowViewModel(new CompilerAppEngine());
        await model.SetInputAsync(module);

        model.SelectedMode = Assert.Single(model.Modes, static mode => mode.Mode == PowerShellCompilationMode.Strict);
        Assert.True(model.CanCompile, string.Join(" ", model.Diagnostics.Select(static item => item.Message)));
        Assert.Contains("PowerShell hosts", model.SelectedVerdict, StringComparison.Ordinal);
        Assert.Contains("Import the binary module in PowerShell", MainWindowViewModel.DescribeOutcome(CompileOutcome.Native, 2, 0,
            PowerShellCompilationArtifactKind.BinaryModule), StringComparison.Ordinal);
        Assert.Contains("Static analysis", model.Advice, StringComparison.Ordinal);
        model.UnitFilter = "get-GREET ";
        var unit = Assert.Single(model.MatchingUnits);
        Assert.Equal("Get-Greeting", unit.Name);
        Assert.Contains("Greetings.psm1:1", unit.Location, StringComparison.OrdinalIgnoreCase);
        model.UnitFilter = string.Empty;
        Assert.Contains(model.MatchingUnits, static item => item.Name == "Get-Count");
    }

    [Fact]
    public async Task HybridCountsAnEmittedFunctionWithPowerShellBindingOnlyOnce()
    {
        var script = Write("Report.psm1", """
            function Get-Message {
                [CmdletBinding()]
                param([Parameter(ValueFromPipeline = $true)][string]$Name)
                process { return $Name }
            }
            Export-ModuleMember -Function Get-Message
            """);
        var model = new MainWindowViewModel(new CompilerAppEngine());
        await model.SetInputAsync(script);
        var hybrid = Assert.Single(model.Modes, static mode => mode.Mode == PowerShellCompilationMode.Hybrid);

        Assert.Equal(1, hybrid.Check.TypedUnits);
        Assert.Equal(1, hybrid.Check.RuntimeUnits);
        Assert.StartsWith("1 of 1", hybrid.OutcomeText, StringComparison.Ordinal);
        model.SelectedMode = hybrid;
        Assert.Contains("PowerShell", Assert.Single(model.MatchingUnits).Route, StringComparison.Ordinal);
    }

    [Fact]
    public void GeneratedMethodsStillReportHostedCallsAndParameterBinding()
    {
        var function = new PowerShellCompilationUnitExplanation
        {
            Name = "Get-Message",
            Kind = PowerShellCompilationUnitKind.Function,
            Decision = PowerShellCompilationDecisionKind.Typed,
            Emitted = true,
            RuntimeCommandRegions = 2,
            BoundaryCrossings = 2,
            UsesNativeFunctionBinding = true
        };

        var decision = UnitDecision.From("Report.psm1", function);

        Assert.Contains("PowerShell", decision.Route, StringComparison.Ordinal);
        Assert.Contains(".NET", decision.Route, StringComparison.Ordinal);
        Assert.Contains("parameter binding", decision.Details, StringComparison.Ordinal);
        Assert.Contains("command regions: 2", decision.Details, StringComparison.Ordinal);
    }

    [Fact]
    public void RepeatedDiagnosticsKeepTheirLocationsAndIndependentCauses()
    {
        var first = new CompileDiagnostic(CompileSeverity.Error, "UnsupportedOperator", "operator.questionquestion",
            "Operator '-questionquestion' has no typed semantic binder for this target.", "A.ps1", 3, 5);
        var groups = DiagnosticItemViewModel.Group(new[]
        {
            first, first with { FilePath = "B.ps1", Line = 15 }, first with { Message = "Different problem." }
        }).ToArray();

        Assert.Equal(2, groups.Length);
        Assert.Contains("'??'", groups[0].Message, StringComparison.Ordinal);
        Assert.Contains(first.Message, groups[0].Details, StringComparison.Ordinal);
        Assert.Contains("A.ps1 (3,5)", groups[0].Details, StringComparison.Ordinal);
        Assert.Contains("B.ps1 (15,5)", groups[0].Details, StringComparison.Ordinal);
        Assert.Equal("Different problem.", groups[1].Message);
    }

    private static string ExpectedHostRid =>
        (OperatingSystem.IsWindows() ? "win" : OperatingSystem.IsMacOS() ? "osx" : "linux") + "-" +
        System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant();

    [Fact]
    public void RecommendationPrefersNativeThenMixedThenPackaged()
    {
        static ModeCheck Mode(PowerShellCompilationMode mode, CompileOutcome outcome) =>
            new(mode, outcome, 0, 0, 0, Array.Empty<CompileDiagnostic>(), Array.Empty<CompileDependency>());

        Assert.Equal(PowerShellCompilationMode.Strict, CompilerAppEngine.Recommend(new[]
        {
            Mode(PowerShellCompilationMode.Package, CompileOutcome.Packaged),
            Mode(PowerShellCompilationMode.Hybrid, CompileOutcome.Mixed),
            Mode(PowerShellCompilationMode.Strict, CompileOutcome.Native)
        }));
        Assert.Equal(PowerShellCompilationMode.Hybrid, CompilerAppEngine.Recommend(new[]
        {
            Mode(PowerShellCompilationMode.Package, CompileOutcome.Packaged),
            Mode(PowerShellCompilationMode.Hybrid, CompileOutcome.Mixed),
            Mode(PowerShellCompilationMode.Strict, CompileOutcome.Blocked)
        }));
        Assert.Null(CompilerAppEngine.Recommend(new[]
        {
            Mode(PowerShellCompilationMode.Package, CompileOutcome.Blocked),
            Mode(PowerShellCompilationMode.Hybrid, CompileOutcome.Blocked),
            Mode(PowerShellCompilationMode.Strict, CompileOutcome.Blocked)
        }));
    }

    [Fact]
    public void AFailedBuildWithoutSourceLocationsStillReportsWhy()
    {
        var failed = new PowerShellCompilationBuildResult { Succeeded = false, Error = "dotnet publish failed." };

        var result = CompilerAppEngine.MapBuildResult(failed, PowerShellCompilationMode.Hybrid, TimeSpan.FromSeconds(1));

        Assert.False(result.Succeeded);
        Assert.Equal(CompileOutcome.Blocked, result.Summary);
        var problem = Assert.Single(result.Diagnostics);
        Assert.Equal(CompileSeverity.Error, problem.Severity);
        Assert.Equal("dotnet publish failed.", problem.Message);
    }

    private string Write(string name, string content)
    {
        var path = Path.Combine(_root, name);
        File.WriteAllText(path, content);
        return path;
    }
}
