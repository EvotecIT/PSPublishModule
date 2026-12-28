using OfficeIMO.Yaml;

namespace PowerForge.Tests;

public sealed class LinuxRunnerRootCapacityWorkflowTests
{
    private static readonly KeyValuePair<string, string>[] ExpectedRunners =
    {
        new("github-runner-linux", "[\"self-hosted\",\"linux\",\"runner-github-runner-linux\"]"),
        new("github-runner-linux-01", "[\"self-hosted\",\"linux\",\"runner-github-runner-linux-01\"]"),
        new("github-runner-linux-02", "[\"self-hosted\",\"linux\",\"runner-github-runner-linux-02\"]"),
        new("github-runner-linux-03", "[\"self-hosted\",\"linux\",\"runner-github-runner-linux-03\"]"),
        new("github-runner-linux-04", "[\"self-hosted\",\"linux\",\"runner-github-runner-linux-04\"]"),
        new("github-runner-linux-05", "[\"self-hosted\",\"linux\",\"runner-github-runner-linux-05\"]")
    };

    [Fact]
    public void WorkflowIsManualOnlyAndRequiresFleetValidationBeforeApply()
    {
        var workflow = ReadWorkflow();
        var triggers = workflow["on"].AsMapping();
        var jobs = workflow["jobs"].AsMapping();

        Assert.Equal(new[] { "workflow_dispatch" }, triggers.Select(entry => entry.Key.AsString()));
        Assert.Equal(new[] { "validate-root", "expand-root" }, jobs.Select(entry => entry.Key.AsString()));

        var validationJob = jobs["validate-root"].AsMapping();
        var applyJob = jobs["expand-root"].AsMapping();
        Assert.Equal(ExpectedRunners, ReadMatrixRunners(validationJob));
        Assert.Equal(ExpectedRunners, ReadMatrixRunners(applyJob));
        Assert.Equal("validate-root", applyJob["needs"].AsString());
        Assert.Equal("${{ inputs.apply == 'true' && needs.validate-root.result == 'success' }}", applyJob["if"].AsString());
        Assert.Equal("${{ fromJSON(matrix.runner.labels) }}", validationJob["runs-on"].AsString());
        Assert.Equal("${{ fromJSON(matrix.runner.labels) }}", applyJob["runs-on"].AsString());

        AssertPinnedCheckout(validationJob);
        AssertPinnedCheckout(applyJob);
        AssertCapacityStep(validationJob, "Validate root expansion plan", "false", expectedConfirmation: null);
        AssertCapacityStep(applyJob, "Expand root volume", "true", "${{ inputs.confirmation }}");
    }

    [Fact]
    public void ExpansionScriptFailsClosedAndHasAConvergentExt4RecoveryPath()
    {
        var repoRoot = FindRepositoryRoot();
        var scriptPath = Path.Combine(repoRoot, ".github", "scripts", "expand-linux-runner-root.sh");
        var script = File.ReadAllText(scriptPath);

        Assert.Contains("[[ \"$EUID\" -eq 0 ]]", script, StringComparison.Ordinal);
        Assert.Contains("RUNNER_NAME\" == \"$expected_runner_name", script, StringComparison.Ordinal);
        Assert.Contains("pgrep -xc Runner.Worker", script, StringComparison.Ordinal);
        Assert.Contains("flock -n 9", script, StringComparison.Ordinal);
        Assert.Contains("root_source=\"$(trim \"$(findmnt -n -o SOURCE /)\")\"", script, StringComparison.Ordinal);
        Assert.Contains("root_filesystem=\"$(trim \"$(findmnt -n -o FSTYPE /)\")\"", script, StringComparison.Ordinal);
        Assert.Contains("root_major_minor=\"$(trim \"$(findmnt -n -o MAJ:MIN /)\")\"", script, StringComparison.Ordinal);
        Assert.Contains("Expected the verified ext4 root filesystem", script, StringComparison.Ordinal);
        Assert.Contains("Expected exactly one LVM logical volume", script, StringComparison.Ordinal);
        Assert.Contains("must contain exactly one physical volume", script, StringComparison.Ordinal);
        Assert.Contains("EXPECTED_PV:-/dev/sda3", script, StringComparison.Ordinal);
        Assert.Contains("EXPECTED_DISK_BYTES:-136365211648", script, StringComparison.Ordinal);
        Assert.Contains("EXPECTED_PARTITION_BYTES:-133088411648", script, StringComparison.Ordinal);
        Assert.Contains("EXPECTED_INITIAL_LV_BYTES:-66542632960", script, StringComparison.Ordinal);
        Assert.Contains("EXPECTED_INITIAL_FS_BYTES:-65174941696", script, StringComparison.Ordinal);
        Assert.Contains("state=\"filesystem-recovery\"", script, StringComparison.Ordinal);
        Assert.Contains("state=\"filesystem-expanded\"", script, StringComparison.Ordinal);
        Assert.Contains("lvextend --extents '+100%FREE'", script, StringComparison.Ordinal);
        Assert.DoesNotContain("lvextend --resizefs", script, StringComparison.Ordinal);
        Assert.Contains("resize2fs \"$lv_path\"", script, StringComparison.Ordinal);
        Assert.Contains("minimum_expanded_fs_bytes", script, StringComparison.Ordinal);
    }

    private static YamlMapping ReadWorkflow()
    {
        var repoRoot = FindRepositoryRoot();
        var workflowPath = Path.Combine(repoRoot, ".github", "workflows", "linux-runner-root-capacity.yml");
        return WorkflowYaml.Read(File.ReadAllText(workflowPath));
    }

    private static IReadOnlyList<KeyValuePair<string, string>> ReadMatrixRunners(YamlMapping job)
    {
        var strategy = job["strategy"].AsMapping();
        var matrix = strategy["matrix"].AsMapping();
        var runners = matrix["runner"].AsSequence();
        return runners.Select(value =>
        {
            var runner = value.AsMapping();
            return new KeyValuePair<string, string>(
                runner["name"].AsString(),
                runner["labels"].AsString());
        }).ToArray();
    }

    private static void AssertPinnedCheckout(YamlMapping job)
    {
        var checkout = Assert.Single(WorkflowYaml.Steps(job), step => WorkflowYaml.TextOf(step, "name") == "Check out PSPublishModule");
        Assert.Equal("actions/checkout@3d3c42e5aac5ba805825da76410c181273ba90b1", checkout["uses"].AsString());
    }

    private static void AssertCapacityStep(
        YamlMapping job,
        string stepName,
        string expectedApply,
        string? expectedConfirmation)
    {
        var step = Assert.Single(WorkflowYaml.Steps(job), candidate => WorkflowYaml.TextOf(candidate, "name") == stepName);
        var environment = step["env"].AsMapping();
        Assert.Equal("bash", step["shell"].AsString());
        Assert.Equal("bash ./.github/scripts/expand-linux-runner-root.sh", step["run"].AsString());
        Assert.Equal(expectedApply, environment["APPLY"].AsString());
        Assert.Equal("${{ matrix.runner.name }}", environment["EXPECTED_RUNNER_NAME"].AsString());
        Assert.Equal("/dev/sda3", environment["EXPECTED_PV"].AsString());
        Assert.Equal("136365211648", environment["EXPECTED_DISK_BYTES"].AsString());
        Assert.Equal("133088411648", environment["EXPECTED_PARTITION_BYTES"].AsString());
        Assert.Equal("66542632960", environment["EXPECTED_INITIAL_LV_BYTES"].AsString());
        Assert.Equal("65174941696", environment["EXPECTED_INITIAL_FS_BYTES"].AsString());
        if (expectedConfirmation is null)
            Assert.False(environment.ContainsKey("CONFIRMATION"));
        else
            Assert.Equal(expectedConfirmation, environment["CONFIRMATION"].AsString());
    }

    private static string FindRepositoryRoot()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current is not null)
        {
            if (File.Exists(Path.Combine(current.FullName, "PSPublishModule.sln")) &&
                Directory.Exists(Path.Combine(current.FullName, ".github")))
            {
                return current.FullName;
            }

            current = current.Parent;
        }

        throw new DirectoryNotFoundException("Unable to locate the PSPublishModule repository root.");
    }
}
