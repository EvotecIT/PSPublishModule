namespace PowerForge.Tests;

public sealed partial class ModulePipelinePowerShellCompilationTests
{
    [PwshNet10Fact]
    public void PowerShellArtifactCmdletsBuildAReviewedSelectionAndRejectChangedSource()
    {
        var root = Path.Combine(PowerShellCompilationWorkspace.TemporaryRoot, "pfc-cmdlet-" + Guid.NewGuid().ToString("N"));
        var sourceRoot = Directory.CreateDirectory(Path.Combine(root, "source")).FullName;
        File.WriteAllText(Path.Combine(sourceRoot, "Proof.ps1"), "function Get-ReviewedValue { return 42 }");
        var script = Path.Combine(root, "review.ps1");
        File.WriteAllText(script, $$"""
            $ErrorActionPreference = 'Stop'
            [Environment]::CurrentDirectory = $PSScriptRoot
            Import-Module -Name '{{EscapePowerShellLiteral(typeof(PSPublishModule.BuildPowerShellArtifactCommand).Assembly.Location)}}'
            $environment = Test-PowerShellArtifact -Environment
            if (!$environment.Succeeded) { throw ($environment.Diagnostics.Message -join ' ') }
            $review = Join-Path $PSScriptRoot 'proof.review.json'
            $selection = @{
                Path = Join-Path $PSScriptRoot 'source/Proof.ps1'
                Kind = 'BinaryModule'
                Mode = 'Strict'
                OutputDirectory = Join-Path $PSScriptRoot 'output'
            }
            try {
                Test-PowerShellArtifact @selection -WriteReview env:POWERFORGE_BAD_REVIEW_PATH | Out-Null
                throw 'The non-filesystem destination was accepted.'
            } catch {
                if ($_.Exception.Message -notlike '*must use the FileSystem provider*') { throw }
            }
            if (Test-Path -LiteralPath (Join-Path $PSScriptRoot 'POWERFORGE_BAD_REVIEW_PATH')) {
                throw 'Writing the review silently changed the filesystem.'
            }
            $check = Test-PowerShellArtifact @selection -WriteReview $review -WhatIf
            if (!$check.CanProceed -or (Test-Path -LiteralPath $review)) { throw 'WhatIf failed to check without writing a review.' }
            $check = Test-PowerShellArtifact @selection -WriteReview $review
            if (!$check.CanProceed -or !(Test-Path -LiteralPath $review)) { throw 'The review was not written.' }
            $build = Build-PowerShellArtifact @selection -ReviewedCheck $review
            Import-Module -Name $build.ArtifactPath
            if ((Get-ReviewedValue) -ne 42) { throw 'The reviewed module returned a different value.' }
            $originalHash = (Get-FileHash -LiteralPath $build.ArtifactPath).Hash
            Set-Content -LiteralPath $selection.Path -Value 'function Get-ReviewedValue { return 43 }'
            try {
                Build-PowerShellArtifact @selection -ReviewedCheck $review | Out-Null
                throw 'Changed source was accepted.'
            } catch {
                if ($_.FullyQualifiedErrorId -notlike 'PowerShellArtifactBuildFailed,*' -or
                    $_.Exception.Message -notlike '*dependency lock drifted*') { throw }
            }
            if ((Get-FileHash -LiteralPath $build.ArtifactPath).Hash -ne $originalHash) { throw 'The previous artifact was overwritten.' }
            """);

        try
        {
            var run = RunPowerShellFile(script);
            Assert.True(run.ExitCode == 0, run.StandardError + Environment.NewLine + run.StandardOutput);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
