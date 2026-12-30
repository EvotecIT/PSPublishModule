using System.Globalization;

namespace PowerForge.Tests;

public sealed partial class AppleReleaseWorkflowTests
{
    [Theory]
    [InlineData("approval", "approve", "Execute the approved transition")]
    [InlineData("governance", "apply", "Apply only the reviewed Apple governance plan")]
    [InlineData("screenshots", "approve-and-sync", "Sync approved screenshots to App Store Connect")]
    [InlineData("screenshot-approve", "approve-and-sync", "Sync manually approved screenshots to App Store Connect")]
    public void ProtectedAppleMutationRequiresUnexpiredReview(string workflow, string job, string mutation)
    {
        var root = FindRepoRoot();
        var yaml = Read(root, ".github", "workflows", $"powerforge-apple-{workflow}.yml");
        var jobs = WorkflowYaml.Read(yaml)["jobs"].AsMapping();
        var steps = WorkflowYaml.Steps(jobs[job]);
        var mutationIndex = Array.FindIndex(steps, step => WorkflowYaml.TextOf(step, "name") == mutation);
        Assert.True(mutationIndex > 0, $"The protected mutation step was not found in {workflow}.");
        var guard = steps[mutationIndex - 1];
        Assert.Equal("Require fresh review evidence", guard["name"].AsString());
        Assert.False(guard.ContainsKey("if"));
        Assert.False(steps[mutationIndex].ContainsKey("if"));
        var recoveryUploads = steps.Skip(mutationIndex + 1).Where(step =>
            WorkflowYaml.TextOf(step, "uses")?.StartsWith("actions/upload-artifact@", StringComparison.Ordinal) == true);
        Assert.NotEmpty(recoveryUploads);
        Assert.All(recoveryUploads, upload => Assert.Equal(
            "${{ always() && steps.review-freshness.outcome == 'success' }}", upload["if"].AsString()));

        if (workflow == "screenshots")
        {
            var captureSteps = WorkflowYaml.Steps(jobs["capture"]);
            var provenance = Assert.Single(captureSteps, step =>
                WorkflowYaml.TextOf(step, "name") == "Retain compact capture provenance");
            var pendingPngs = Assert.Single(captureSteps, step =>
                WorkflowYaml.TextOf(step, "name") == "Retain captures for protected review");
            Assert.Equal("30", provenance["with"].AsMapping()["retention-days"].AsString());
            Assert.Equal("7", pendingPngs["with"].AsMapping()["retention-days"].AsString());
        }

        if (!CommandExists("pwsh")) return;

        var script = guard["run"].AsString();
        var now = DateTimeOffset.UtcNow;
        var environment = new Dictionary<string, string?>
        {
            ["REVIEW_EXPIRES_AT"] = now.AddHours(1).ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture)
        };
        RunWithEnvironment("pwsh", root, environment, "-NoProfile", "-Command", script).EnsureSuccess();

        foreach (var expiry in new[] { now.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture), null })
        {
            environment["REVIEW_EXPIRES_AT"] = expiry;
            var result = RunWithEnvironment("pwsh", root, environment, "-NoProfile", "-Command", script);
            Assert.NotEqual(0, result.ExitCode);
            Assert.Contains("seven-day", result.StandardError, StringComparison.Ordinal);
        }
    }
}
