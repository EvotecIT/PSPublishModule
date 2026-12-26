using System.Text.Json;
using YamlDotNet.Serialization;

namespace PowerForge.Tests;

public sealed partial class AppleReleaseWorkflowTests
{
    [Theory]
    [InlineData("", "[]")]
    [InlineData(
        "failure",
        "[{\"severity\":\"error\",\"category\":\"transient\",\"code\":\"APPLE_TRANSIENT\",\"retryable\":true}]")]
    public void MonitorIncidentStepLeavesExistingIncidentUntouchedWithoutActionableAppleFailure(
        string doctorOutcome,
        string diagnostics)
    {
        if (!CommandExists("pwsh")) return;

        using var result = RunMonitorIncidentStep(
            doctorOutcome,
            diagnostics,
            "[[{\"number\":42,\"title\":\"Apple release monitor detected a failure\",\"body\":\"<!-- powerforge-apple-monitor-incident:v1 -->\"}]]");

        result.Process.EnsureSuccess();
        Assert.Contains("healthy=false", File.ReadAllText(result.OutputPath), StringComparison.Ordinal);
        Assert.DoesNotContain("issue\t", File.ReadAllText(result.GhLogPath), StringComparison.Ordinal);
    }

    [Fact]
    public void RateLimitFailureClassifiesAsRetryableAndLeavesExistingIncidentUntouched()
    {
        if (!CommandExists("pwsh")) return;

        var diagnostic = Assert.Single(AppleReleaseFailureClassifier.Classify(
            "App Store Connect error RATE_LIMIT_EXCEEDED"));
        Assert.Equal("APPLE_TRANSIENT", diagnostic.Code);
        Assert.True(diagnostic.Retryable);
        var diagnostics = JsonSerializer.Serialize(
            new[] { diagnostic },
            new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });

        using var result = RunMonitorIncidentStep(
            "failure",
            diagnostics,
            "[[{\"number\":42,\"title\":\"Apple release monitor detected a failure\",\"body\":\"<!-- powerforge-apple-monitor-incident:v1 -->\"}]]");

        result.Process.EnsureSuccess();
        Assert.Contains("healthy=false", File.ReadAllText(result.OutputPath), StringComparison.Ordinal);
        Assert.DoesNotContain("issue\t", File.ReadAllText(result.GhLogPath), StringComparison.Ordinal);
    }

    [Fact]
    public void MonitorIncidentStepCreatesIssueForNonRetryableAppleFailure()
    {
        if (!CommandExists("pwsh")) return;

        using var result = RunMonitorIncidentStep(
            "failure",
            "[{\"severity\":\"error\",\"category\":\"credential\",\"code\":\"APPLE_TEST_ACTIONABLE\",\"summary\":\"Credentials are invalid.\",\"action\":\"Repair credentials.\",\"retryable\":false}]",
            "[[]]");

        result.Process.EnsureSuccess();
        Assert.Contains("healthy=false", File.ReadAllText(result.OutputPath), StringComparison.Ordinal);
        var ghLog = File.ReadAllText(result.GhLogPath);
        Assert.Contains("issue\tcreate", ghLog, StringComparison.Ordinal);
        Assert.Contains("APPLE_TEST_ACTIONABLE", ghLog, StringComparison.Ordinal);
    }

    [Fact]
    public void ContinuousMonitorTreatsReleaseTimingAttestationsAsDeferred()
    {
        if (!CommandExists("pwsh")) return;

        using var result = RunMonitorIncidentStep(
            "failure",
            "[{\"severity\":\"error\",\"category\":\"review\",\"code\":\"APPLE_REVIEW_DETAILS_MISSING\",\"summary\":\"Review details are incomplete.\",\"action\":\"Complete review details.\",\"retryable\":false}]",
            "[[{\"number\":42,\"state\":\"open\",\"title\":\"Apple release monitor detected a failure\",\"body\":\"<!-- powerforge-apple-monitor-incident:v1 -->\"}]]",
            readinessPolicy: "continuous");

        result.Process.EnsureSuccess();
        Assert.Contains("healthy=true", File.ReadAllText(result.OutputPath), StringComparison.Ordinal);
        Assert.Contains("issue\tclose\t42", File.ReadAllText(result.GhLogPath), StringComparison.Ordinal);
    }

    [Fact]
    public void StrictMonitorCreatesIncidentForReleaseTimingAttestation()
    {
        if (!CommandExists("pwsh")) return;

        using var result = RunMonitorIncidentStep(
            "failure",
            "[{\"severity\":\"error\",\"category\":\"review\",\"code\":\"APPLE_REVIEW_DETAILS_MISSING\",\"summary\":\"Review details are incomplete.\",\"action\":\"Complete review details.\",\"retryable\":false}]",
            "[[]]",
            readinessPolicy: "strict");

        result.Process.EnsureSuccess();
        Assert.Contains("healthy=false", File.ReadAllText(result.OutputPath), StringComparison.Ordinal);
        Assert.Contains("issue\tcreate", File.ReadAllText(result.GhLogPath), StringComparison.Ordinal);
    }

    [Fact]
    public void MonitorReopensAndRefreshesItsStableClosedIncident()
    {
        if (!CommandExists("pwsh")) return;

        using var result = RunMonitorIncidentStep(
            "failure",
            "[{\"severity\":\"error\",\"category\":\"configuration\",\"code\":\"APPLE_TEST_ACTIONABLE\",\"summary\":\"Configuration failed.\",\"action\":\"Repair configuration.\",\"retryable\":false}]",
            "[[{\"number\":42,\"state\":\"closed\",\"title\":\"Apple release monitor detected a failure\",\"body\":\"<!-- powerforge-apple-monitor-incident:v1 --><!-- powerforge-apple-monitor-state:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa -->\"}]]");

        result.Process.EnsureSuccess();
        var ghLog = File.ReadAllText(result.GhLogPath);
        Assert.Contains("issue\treopen\t42", ghLog, StringComparison.Ordinal);
        Assert.Contains("issue\tedit\t42", ghLog, StringComparison.Ordinal);
        Assert.DoesNotContain("issue\tcreate", ghLog, StringComparison.Ordinal);
        Assert.Matches(
            @"Checked: \d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}Z",
            ghLog);
    }

    [Fact]
    public void MonitorDeduplicatesRepeatedTargetDiagnostics()
    {
        if (!CommandExists("pwsh")) return;

        const string diagnostic = "{\"severity\":\"error\",\"category\":\"source-trust\",\"code\":\"APPLE_SOURCE_TRUST\",\"summary\":\"Unbound source input.\",\"action\":\"Bind the input.\",\"retryable\":false}";
        using var result = RunMonitorIncidentStep(
            "failure",
            $"[{diagnostic},{diagnostic},{diagnostic}]",
            "[[]]");

        result.Process.EnsureSuccess();
        var ghLog = File.ReadAllText(result.GhLogPath);
        Assert.Equal(1, ghLog.Split("APPLE_SOURCE_TRUST", StringSplitOptions.None).Length - 1);
    }

    [Fact]
    public void MonitorIncidentStepClosesExistingIncidentOnlyAfterHealthyDoctorRun()
    {
        if (!CommandExists("pwsh")) return;

        using var result = RunMonitorIncidentStep(
            "success",
            "[{\"severity\":\"warning\",\"category\":\"observability\",\"code\":\"APPLE_TEST_WARNING\",\"retryable\":false}]",
            "[[{\"number\":42,\"title\":\"Apple release monitor detected a failure\",\"body\":\"<!-- powerforge-apple-monitor-incident:v1 -->\"}]]");

        result.Process.EnsureSuccess();
        Assert.Contains("healthy=true", File.ReadAllText(result.OutputPath), StringComparison.Ordinal);
        Assert.Contains("issue\tclose\t42", File.ReadAllText(result.GhLogPath), StringComparison.Ordinal);
    }

    [Fact]
    public void MonitorWorkflowRetriesTransientPreflightAndToolBuildFailures()
    {
        var root = FindRepoRoot();
        var workflow = Read(root, ".github", "workflows", "powerforge-apple-monitor.yml");
        var buildAction = Read(root, ".github", "actions", "build-powerforge", "action.yml");

        Assert.Contains("$maximumAttempts = 3", workflow, StringComparison.Ordinal);
        Assert.Contains("HTTP\\s+(?:429|5\\d\\d)", workflow, StringComparison.Ordinal);
        Assert.Contains("Verifying the merged PowerForge monitor source", workflow, StringComparison.Ordinal);
        Assert.Contains("$maximumAttempts = 2", buildAction, StringComparison.Ordinal);
        Assert.Contains("MSBUILDDISABLENODEREUSE: \"1\"", buildAction, StringComparison.Ordinal);
    }

    [Fact]
    public void MonitorPreflightRecoversFromTransientGitHubApiFailure()
    {
        if (!CommandExists("pwsh")) return;

        var root = FindRepoRoot();
        var script = ReadWorkflowStepScript(
            Path.Combine(root, ".github", "workflows", "powerforge-apple-monitor.yml"),
            "Require merged shared monitor source");
        var powerForgeRef = new string('b', 40);
        var command = $$$"""
            $global:GitHubApiCallCount = 0
            function global:gh {
              $global:GitHubApiCallCount++
              if ($global:GitHubApiCallCount -eq 1) {
                $global:LASTEXITCODE = 1
                Write-Output 'gh: Server Error: diff temporarily unavailable due to heavy server load. (HTTP 500)'
                return
              }

              $global:LASTEXITCODE = 0
              if (($args -join ' ') -match '/compare/') {
                Write-Output '{"merge_base_commit":{"sha":"{{{powerForgeRef}}}"}}'
              } else {
                Write-Output '{"default_branch":"main"}'
              }
            }

            {{{script}}}
            Write-Output "github-api-calls=$global:GitHubApiCallCount"
            """;
        var environment = new Dictionary<string, string?>
        {
            ["POWERFORGE_REF"] = powerForgeRef
        };

        var process = RunWithEnvironment("pwsh", root, environment, "-NoProfile", "-Command", command);

        process.EnsureSuccess();
        Assert.Contains("attempt 1 of 3", process.StandardOutput, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("github-api-calls=3", process.StandardOutput, StringComparison.Ordinal);
    }

    [Fact]
    public void SourceBuildActionRetriesFailedChildBuildAndPublishesRecoveredTool()
    {
        if (!CommandExists("pwsh")) return;

        var root = FindRepoRoot();
        var sandbox = Path.Combine(root, ".test-temp", $"powerforge-build-retry-{Guid.NewGuid():N}");
        try
        {
            var cliDirectory = Directory.CreateDirectory(Path.Combine(sandbox, "PowerForge.Cli"));
            File.WriteAllText(Path.Combine(cliDirectory.FullName, "PowerForge.Cli.csproj"), "<Project />");
            var attemptPath = Path.Combine(sandbox, "attempt.txt");
            var argumentsPath = Path.Combine(sandbox, "arguments.txt");
            var outputPath = Path.Combine(sandbox, "github-output.txt");
            var script = ReadCompositeActionStepScript(
                Path.Combine(root, ".github", "actions", "build-powerforge", "action.yml"),
                "Build immutable self-contained PowerForge");
            // The runner's PowerShell can be older than the net10.0 module supports, so the step
            // must build through dotnet alone and never start another PowerShell.
            var command = $$"""
                function global:pwsh { throw 'The build step must not start PowerShell.' }
                function global:dotnet {
                  $attempt = if (Test-Path -LiteralPath $env:ATTEMPT_PATH) {
                    1 + [int] (Get-Content -LiteralPath $env:ATTEMPT_PATH -Raw)
                  } else {
                    1
                  }
                  Set-Content -LiteralPath $env:ATTEMPT_PATH -Value $attempt -NoNewline
                  if ($attempt -eq 1) { $global:LASTEXITCODE = 1; return }

                  Set-Content -LiteralPath $env:ARGUMENTS_PATH -Value ($args -join "`n") -NoNewline
                  $runtime = $args[[Array]::IndexOf($args, '--rid') + 1]
                  $flavor = $args[[Array]::IndexOf($args, '--flavor') + 1]
                  $toolPath = Join-Path $env:SOURCE_ROOT "Artifacts/PowerForge/$runtime/net10.0/$flavor/PowerForge"
                  New-Item -ItemType Directory -Force -Path (Split-Path -Parent $toolPath) | Out-Null
                  Set-Content -LiteralPath $toolPath -Value 'recovered-tool' -NoNewline
                  $global:LASTEXITCODE = 0
                }

                {{script}}
                """;
            var environment = new Dictionary<string, string?>
            {
                ["SOURCE_ROOT"] = sandbox,
                ["TOOL_RUNTIME"] = "osx-arm64",
                ["GITHUB_OUTPUT"] = outputPath,
                ["ATTEMPT_PATH"] = attemptPath,
                ["ARGUMENTS_PATH"] = argumentsPath
            };

            var process = RunWithEnvironment("pwsh", sandbox, environment, "-NoProfile", "-Command", command);

            process.EnsureSuccess();
            Assert.Equal("2", File.ReadAllText(attemptPath));
            var arguments = File.ReadAllText(argumentsPath).Split('\n');
            var separator = Array.IndexOf(arguments, "--");
            Assert.Equal("run", arguments[0]);
            Assert.True(separator > 0, "The PowerForge arguments must follow the dotnet run separator.");
            var toolArguments = arguments[(separator + 1)..];
            Assert.Equal("release", toolArguments[0]);
            Assert.Contains("--tools-only", toolArguments);
            Assert.Equal("PowerForge", toolArguments[Array.IndexOf(toolArguments, "--target") + 1]);
            Assert.Equal(
                Path.Combine(sandbox, "Build", "release.json"),
                Path.GetFullPath(toolArguments[Array.IndexOf(toolArguments, "--config") + 1]));
            Assert.Contains("tool-path=", File.ReadAllText(outputPath), StringComparison.Ordinal);
            Assert.Contains("retrying in 5 seconds", process.StandardOutput, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            if (Directory.Exists(sandbox))
                Directory.Delete(sandbox, recursive: true);
        }
    }

    private static MonitorIncidentStepResult RunMonitorIncidentStep(
        string doctorOutcome,
        string diagnostics,
        string openIssuesJson,
        string readinessPolicy = "continuous")
    {
        var root = FindRepoRoot();
        var sandbox = Path.Combine(root, ".test-temp", $"apple-monitor-incident-{Guid.NewGuid():N}");
        Directory.CreateDirectory(sandbox);
        var outputPath = Path.Combine(sandbox, "github-output.txt");
        var ghLogPath = Path.Combine(sandbox, "gh.log");
        var incidentScript = ReadWorkflowStepScript(
            Path.Combine(root, ".github", "workflows", "powerforge-apple-monitor.yml"),
            "Open or close the proactive Apple incident");
        var command = $$"""
            function global:gh {
              Add-Content -LiteralPath $env:GH_FAKE_LOG -Value ($args -join "`t")
              $global:LASTEXITCODE = 0
              if ($args.Count -gt 0 -and $args[0] -eq 'api') {
                Write-Output $env:GH_FAKE_OPEN_ISSUES
              }
            }

            {{incidentScript}}
            """;
        var environment = new Dictionary<string, string?>
        {
            ["GH_REPO"] = "EvotecIT/Tactra",
            ["ISSUE_TITLE"] = "Apple release monitor detected a failure",
            ["DOCTOR_OUTCOME"] = doctorOutcome,
            ["STRUCTURED_DIAGNOSTICS"] = diagnostics,
            ["RECEIPT_PATH"] = Path.Combine(sandbox, "missing-receipt.json"),
            ["RUN_URL"] = "https://github.com/EvotecIT/Tactra/actions/runs/123",
            ["SOURCE_REF"] = new string('a', 40),
            ["READINESS_POLICY"] = readinessPolicy,
            ["GITHUB_OUTPUT"] = outputPath,
            ["GH_FAKE_LOG"] = ghLogPath,
            ["GH_FAKE_OPEN_ISSUES"] = openIssuesJson
        };
        var process = RunWithEnvironment("pwsh", sandbox, environment, "-NoProfile", "-Command", command);
        return new MonitorIncidentStepResult(process, sandbox, outputPath, ghLogPath);
    }

    private static string ReadWorkflowStepScript(string workflowPath, string stepName)
    {
        var document = new DeserializerBuilder().Build().Deserialize<IDictionary<object, object>>(
            File.ReadAllText(workflowPath));
        var jobs = Assert.IsAssignableFrom<IDictionary<object, object>>(document["jobs"]);
        var doctor = Assert.IsAssignableFrom<IDictionary<object, object>>(jobs["doctor"]);
        var steps = Assert.IsAssignableFrom<IEnumerable<object>>(doctor["steps"]);
        foreach (var stepValue in steps)
        {
            if (stepValue is not IDictionary<object, object> step ||
                !step.TryGetValue("name", out var name) ||
                !string.Equals(name as string, stepName, StringComparison.Ordinal))
            {
                continue;
            }

            return Assert.IsType<string>(step["run"]);
        }

        throw new InvalidOperationException($"Workflow step '{stepName}' was not found in '{workflowPath}'.");
    }

    private static string ReadCompositeActionStepScript(string actionPath, string stepName)
    {
        var document = new DeserializerBuilder().Build().Deserialize<IDictionary<object, object>>(
            File.ReadAllText(actionPath));
        var runs = Assert.IsAssignableFrom<IDictionary<object, object>>(document["runs"]);
        var steps = Assert.IsAssignableFrom<IEnumerable<object>>(runs["steps"]);
        foreach (var stepValue in steps)
        {
            if (stepValue is not IDictionary<object, object> step ||
                !step.TryGetValue("name", out var name) ||
                !string.Equals(name as string, stepName, StringComparison.Ordinal))
            {
                continue;
            }

            return Assert.IsType<string>(step["run"]);
        }

        throw new InvalidOperationException($"Action step '{stepName}' was not found in '{actionPath}'.");
    }

    private sealed record MonitorIncidentStepResult(
        ProcessResult Process,
        string Sandbox,
        string OutputPath,
        string GhLogPath) : IDisposable
    {
        public void Dispose()
        {
            if (Directory.Exists(Sandbox))
                Directory.Delete(Sandbox, recursive: true);
        }
    }
}
