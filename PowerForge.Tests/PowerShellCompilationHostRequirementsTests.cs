using System.Runtime.InteropServices;
using PowerForge;
using Xunit;

namespace PowerForge.Tests;

public sealed partial class PowerShellCompilationArtifactBuilderTests
{
    [Fact]
    public void CompilerHostRequiresTypedFunctionsAtCheckAndBuild()
    {
        using var fixture = ArtifactFixture.Create("function Get-Answer { return 42 }; Get-Answer");
        var compiler = new PowerShellCompiler();
        var request = new PowerShellCompilationRequest(fixture.ScriptPath)
        {
            Mode = PowerShellCompilationMode.Strict,
            OutputDirectory = fixture.OutputPath,
            RequiredTypedFunctions = new[] { "get-answer", "Get-Answer" },
            BoundaryRuntimeProfile = new PowerShellCompilationBoundaryRuntimeProfile
            {
                Workload = "Answer", RuntimeIdentifier = RuntimeInformation.RuntimeIdentifier,
                BoundaryInvocations = 1, BaselineDurationNanoseconds = 50, BoundaryDurationNanoseconds = 100,
                EstimatedOverheadRatio = 0.5
            }
        };
        var check = compiler.Check(request);
        Assert.True(check.CanProceed, string.Join("; ", check.Diagnostics.Select(item => item.Message)));
        Assert.Equal("CoarsenBoundaryOrKeepHosted", check.Recommendation!.Action);
        Assert.Single(check.ProposedReview!.RequiredTypedFunctions);
        Assert.Equal(2, check.ProposedReview.SchemaVersion);
        check.ProposedReview.SchemaVersion = 1;
        Assert.False(compiler.BuildReviewed(compiler.Prepare(request), check.ProposedReview).Succeeded);
        check.ProposedReview.SchemaVersion = 2;
        var mismatched = compiler.Prepare(request);
        mismatched.BoundaryRuntimeProfile!.RuntimeIdentifier = "different-rid";
        var rejected = compiler.BuildReviewed(mismatched, check.ProposedReview);
        Assert.False(rejected.Succeeded);
        Assert.Contains("runtime identifier differs", rejected.Error);
        var spec = compiler.Prepare(request);
        spec.RequiredTypedFunctions = Array.Empty<string>();
        var changed = compiler.BuildReviewed(spec, check.ProposedReview);
        Assert.False(changed.Succeeded);
        Assert.Contains("Required typed functions changed", changed.Error);
        Assert.Empty(Directory.EnumerateFiles(fixture.OutputPath));

        var result = compiler.BuildReviewed(compiler.Prepare(request), check.ProposedReview);
        Assert.True(result.Succeeded, result.Error + result.BuildOutput);
        Assert.Equal("42", RunProcess(result.ArtifactPath!).StandardOutput.Trim());
        Assert.Equal("Answer", result.Manifest!.Boundaries!.RuntimeProfile!.Workload);
    }

    [Fact]
    public void CompilerHostRefusesMissingAndHostedFunctionsWithoutRejectingOtherHybridCode()
    {
        using var fixture = ArtifactFixture.Create(
            "function Get-Answer { return 42 }; function Get-Text { param([string]$Path) Get-Content -LiteralPath $Path -Raw }; " +
            "Export-ModuleMember -Function Get-Answer,Get-Text",
            ".psm1");
        var compiler = new PowerShellCompiler();
        var request = new PowerShellCompilationRequest(fixture.ScriptPath)
        {
            Mode = PowerShellCompilationMode.Hybrid, OutputDirectory = fixture.OutputPath
        };
        request.RequiredTypedFunctions = new[] { "Get-Answer" };
        var accepted = compiler.Check(request);
        Assert.True(accepted.CanProceed);
        var reviewPath = Path.Combine(fixture.OutputPath, "review.json");
        PowerShellCompilationReviewFile.Write(reviewPath, accepted.ProposedReview!, null);
        var saved = PowerShellCompilationReviewFile.Read(reviewPath);
        Assert.Equal("Get-Answer", Assert.Single(saved.RequiredTypedFunctions));
        request.RequiredTypedFunctions = Array.Empty<string>();
        var current = compiler.Check(request);
        Assert.Equal(1, current.ProposedReview!.SchemaVersion);
        Assert.Throws<InvalidOperationException>(() => PowerShellCompilationReviewFile.EnsureMatches(saved, current.ProposedReview!));
        File.Delete(reviewPath);
        request.RequiredTypedFunctions = new[] { "Get-Text", "Get-Missing" };
        var check = compiler.Check(request);
        Assert.False(check.CanProceed);
        var failures = check.Diagnostics.Where(item => item.FeatureId == "powershell.function.required").ToArray();
        Assert.Contains(failures, item => item.Message.Contains("Get-Text"));
        Assert.Contains(failures, item => item.Message.Contains("Get-Missing"));

        var spec = compiler.Prepare(request);
        spec.AllowUnreviewedDependencyResolution = true;
        var result = compiler.Build(spec);
        Assert.False(result.Succeeded);
        Assert.Contains("Get-Text", result.Error);
        Assert.Empty(Directory.EnumerateFiles(fixture.OutputPath));
    }

    [Fact]
    public void CompilerHostRefusesAProfileFromAnotherRuntime()
    {
        using var fixture = ArtifactFixture.Create("return 1");
        var check = new PowerShellCompiler().Check(new PowerShellCompilationRequest(fixture.ScriptPath)
        {
            Mode = PowerShellCompilationMode.Strict,
            RuntimeIdentifier = "win-x64",
            BoundaryRuntimeProfile = new PowerShellCompilationBoundaryRuntimeProfile
            {
                Workload = "Different host", RuntimeIdentifier = "linux-x64", BoundaryInvocations = 2
            }
        });
        Assert.False(check.CanProceed);
        Assert.Contains(check.Diagnostics, item => item.Message.Contains("runtime identifier differs"));
    }

    [Fact]
    public void CompilerAssemblyClosureKeepsCoreAndHostOutOfContracts()
    {
        var contracts = typeof(PowerShellCompilationBuildSpec).Assembly;
        var compiler = typeof(PowerShellCompiler).Assembly;
        Assert.DoesNotContain(contracts.GetReferencedAssemblies(), reference =>
            reference.Name is "PowerForge.Signing" or "System.Management.Automation" or "PowerForge.Compiler");
        var pending = new Stack<System.Reflection.Assembly>(new[] { compiler });
        var visited = new HashSet<string>();
        while (pending.Count > 0)
        {
            foreach (var reference in pending.Pop().GetReferencedAssemblies())
            {
                if (reference.Name is not { } name || !name.StartsWith("PowerForge", StringComparison.Ordinal) ||
                    !visited.Add(name)) continue;
                Assert.DoesNotContain(name, new[] { "PowerForge", "PowerForge.PowerShell", "PowerForge.Release", "PowerForge.Web" });
                pending.Push(System.Reflection.Assembly.Load(reference));
            }
        }
        Assert.Contains(contracts.GetName().Name!, visited);
    }
}
