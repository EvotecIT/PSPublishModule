namespace PowerForge.Tests;

public sealed partial class AppleReleaseWorkflowTests
{
    [Fact]
    public void PrivateCaptureSchedulesNativeWorkOnlyAfterHostedQualification()
    {
        var root = FindRepoRoot();
        var workflow = WorkflowYaml.Read(Read(root, ".github", "workflows", "powerforge-apple-private-screenshot-capture.yml"));
        var inputs = workflow.Select("on.workflow_call.inputs")!.AsMapping();
        foreach (var name in new[] { "source_repository", "source_branch", "qualification_workflow", "required_checks_json", "runner_group" })
            Assert.Equal("true", inputs[name].AsMapping()["required"].AsString());
        Assert.False(inputs.ContainsKey("simulator_tool_ref"));
        var jobs = workflow["jobs"].AsMapping();
        var qualify = jobs["qualify"].AsMapping();
        var capture = jobs["capture"].AsMapping();
        Assert.Equal("ubuntu-latest", qualify["runs-on"].AsString());
        Assert.False(qualify.ContainsKey("if"));
        Assert.Equal("qualify", capture["needs"].AsString());
        Assert.Equal("${{ !cancelled() && needs.qualify.result == 'success' }}", capture["if"].AsString());
        Assert.Contains("inputs.runner_group", capture["runs-on"].AsString(), StringComparison.Ordinal);
        var policySteps = WorkflowYaml.Steps(qualify);
        Assert.Equal("${{ toJSON(job) }}", policySteps[0]["env"].AsMapping()["JOB_WORKFLOW"].AsString());
        Assert.Equal("${{ steps.policy.outputs.owner_commit }}", policySteps[1]["with"].AsMapping()["ref"].AsString());
        var captureSteps = WorkflowYaml.Steps(capture);
        Assert.Equal("${{ needs.qualify.outputs.owner_commit }}", captureSteps[0]["with"].AsMapping()["ref"].AsString());
        Assert.Equal("./capture-owner/.github/actions/apple-screenshot-capture", captureSteps[1]["uses"].AsString());
        Assert.Equal("${{ needs.qualify.outputs.owner_commit }}", captureSteps[1]["with"].AsMapping()["simulator_tool_ref"].AsString());

        var legacy = WorkflowYaml.Read(Read(root, ".github", "workflows", "powerforge-apple-screenshot-capture.yml"));
        var legacyInputs = legacy.Select("on.workflow_call.inputs")!.AsMapping();
        Assert.False(legacyInputs.ContainsKey("runner_group"));
        Assert.False(legacyInputs.ContainsKey("source_repository"));
        var legacyCapture = legacy["jobs"].AsMapping()["capture"];
        var legacySteps = WorkflowYaml.Steps(legacyCapture);
        Assert.Equal(captureSteps[1]["uses"].AsString(), legacySteps[2]["uses"].AsString());
        Assert.False(legacySteps[2]["with"].AsMapping().ContainsKey("source_repository"));
    }

    [Fact]
    public void PrivateCaptureAuthenticatesWorkflowIdentityBeforeLoadingOwnerCode()
    {
        var root = FindRepoRoot();
        var workflow = WorkflowYaml.Read(Read(root, ".github", "workflows", "powerforge-apple-private-screenshot-capture.yml"));
        var qualify = workflow["jobs"].AsMapping()["qualify"];
        var first = WorkflowYaml.Steps(qualify)[0];
        var fixture = Path.Combine(Path.GetTempPath(), $"powerforge-capture-identity-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(fixture);
            var gate = Path.Combine(fixture, "gate.ps1");
            File.WriteAllText(gate, "$ErrorActionPreference = 'Stop'\n" + first["run"].AsString());
            var runner = Path.Combine(fixture, "exercise.ps1");
            File.WriteAllText(runner, """
                param($Gate, $Fixture)
                $ErrorActionPreference = 'Stop'
                $env:GITHUB_OUTPUT = Join-Path $Fixture 'output.txt'
                $env:SOURCE_REPOSITORY = 'Synthetic/PublicApp'; $env:RUNNER_GROUP = 'private-capture'
                $env:RUNNER_LABELS = '["private-capture"]'
                $identity = @{ workflow_repository = 'EvotecIT/PSPublishModule'; workflow_file_path = '.github/workflows/powerforge-apple-private-screenshot-capture.yml'; workflow_sha = 'a' * 40 }
                $env:JOB_WORKFLOW = $identity | ConvertTo-Json -Compress
                & $Gate
                if ((Get-Content $env:GITHUB_OUTPUT -Raw).Trim() -cne ('owner_commit=' + ('a' * 40))) { throw 'Wrong executing owner identity.' }
                foreach ($mutate in @(
                    { $env:SOURCE_REPOSITORY = '' },
                    { $identity.workflow_repository = 'Other/Owner' },
                    { $identity.workflow_file_path = '.github/workflows/powerforge-apple-screenshot-capture.yml' },
                    { $identity.workflow_sha = 'unmerged-input-ref' },
                    { $identity.Remove('workflow_sha') },
                    { $env:RUNNER_GROUP = 'Default' }
                )) {
                    $identity.workflow_repository = 'EvotecIT/PSPublishModule'
                    $identity.workflow_file_path = '.github/workflows/powerforge-apple-private-screenshot-capture.yml'
                    $identity.workflow_sha = 'a' * 40
                    $env:SOURCE_REPOSITORY = 'Synthetic/PublicApp'; $env:RUNNER_GROUP = 'private-capture'
                    & $mutate
                    $env:JOB_WORKFLOW = $identity | ConvertTo-Json -Compress
                    $rejected = $false
                    try { & $Gate } catch { $rejected = $true }
                    if (-not $rejected) { throw 'Unsafe identity or legacy skip route reached checkout.' }
                }
                'PRIVATE_CAPTURE_IDENTITY_PASS'
                """);
            var result = Run("pwsh", fixture, "-NoLogo", "-NoProfile", "-File", runner, gate, fixture);
            result.EnsureSuccess();
            Assert.Contains("PRIVATE_CAPTURE_IDENTITY_PASS", result.StandardOutput, StringComparison.Ordinal);
        }
        finally { DeletePinnedEvidenceDirectory(fixture); }
    }

    private static string ReadCaptureImplementation(string root) =>
        Read(root, ".github", "workflows", "powerforge-apple-screenshot-capture.yml") +
        Read(root, ".github", "actions", "apple-screenshot-capture", "action.yml");

    [Fact]
    public void PrivateCaptureRejectsUnqualifiedSourceAndUnenrolledControllers()
    {
        var root = FindRepoRoot();
        var fixture = Path.Combine(Path.GetTempPath(), $"powerforge-private-capture-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(fixture);
            var result = Run("pwsh", fixture, "-NoLogo", "-NoProfile", "-File",
                Path.Combine(root, "PowerForge.Tests", "Fixtures", "AppleCapture", "PrivateCapture.ps1"),
                "-Root", root, "-Fixture", fixture);
            result.EnsureSuccess();
            Assert.Contains("PRIVATE_CAPTURE_PASS", result.StandardOutput, StringComparison.Ordinal);
        }
        finally { DeletePinnedEvidenceDirectory(fixture); }
    }
}
