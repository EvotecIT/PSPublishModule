namespace PowerForge.Tests;

public sealed partial class AppleReleaseWorkflowTests
{
    [Theory]
    [InlineData("powershell", true)]
    [InlineData("powershell", false)]
    [InlineData("pwsh", true)]
    [InlineData("pwsh", false)]
    public void PublicReleaseBuildRunnerKeepsProgressOutOfReceipt(string shell, bool success)
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            string runnerPath = Path.Combine(
                FindRepoRoot(),
                "Build",
                "Private",
                "Invoke-PowerForgePublicReleaseBuild.ps1");
            string buildScriptPath = Path.Combine(root.FullName, "fixture-build.ps1");
            string requestPath = Path.Combine(root.FullName, "request.clixml");
            string resultPath = Path.Combine(root.FullName, "result.json");
            int exitCode = success ? 0 : 1;
            File.WriteAllText(
                buildScriptPath,
                "[Console]::Out.WriteLine('signing progress')\n" +
                $"[pscustomobject]@{{ Success = ${(success ? "true" : "false")}; Message = 'engine result' }} | ConvertTo-Json\n" +
                $"exit {exitCode}\n");
            var prepare = Run(
                shell,
                root.FullName,
                "-NoProfile",
                "-Command",
                $"@{{}} | Export-Clixml -LiteralPath '{requestPath.Replace("'", "''", StringComparison.Ordinal)}'");
            prepare.EnsureSuccess();

            string command =
                $"$env:POWERFORGE_RELEASE_BUILD_SCRIPT = '{buildScriptPath.Replace("'", "''", StringComparison.Ordinal)}'; " +
                $"$env:POWERFORGE_RELEASE_BUILD_REQUEST = '{requestPath.Replace("'", "''", StringComparison.Ordinal)}'; " +
                $"$env:POWERFORGE_RELEASE_BUILD_RESULT = '{resultPath.Replace("'", "''", StringComparison.Ordinal)}'; " +
                $"& '{runnerPath.Replace("'", "''", StringComparison.Ordinal)}'";
            var result = Run(shell, root.FullName, "-NoProfile", "-Command", command);

            Assert.Equal(exitCode, result.ExitCode);
            Assert.Equal("signing progress", result.StandardOutput.Trim());
            using var receipt = System.Text.Json.JsonDocument.Parse(File.ReadAllText(resultPath));
            Assert.Equal(success, receipt.RootElement.GetProperty("Success").GetBoolean());
            Assert.Equal("engine result", receipt.RootElement.GetProperty("Message").GetString());
        }
        finally
        {
            try { root.Delete(recursive: true); } catch { }
        }
    }

    [Fact]
    public void PublicModuleReleaseHasNoGitHubWorkflowAndRetainsGuardedLocalScript()
    {
        var root = FindRepoRoot();
        var script = Read(root, "Build", "Invoke-PowerForgePublicRelease.ps1");
        var buildProject = Read(root, "Build", "Build-Project.ps1");
        var sourceState = Read(root, "Build", "Private", "Get-PowerForgeReleaseSourceState.ps1");
        var evidenceWorkspace = Read(root, "Build", "Private", "New-PowerForgeReleaseEvidenceWorkspace.ps1");
        var commitishAuthorization = Read(root, "Build", "Private", "Set-PowerForgeAuthorizedReleaseCommitish.ps1");
        var releaseConfig = Read(root, "Build", "release.json");
        var moduleConfig = Read(root, "powerforge.json");
        var releaseSchema = Read(root, "Schemas", "powerforge.release.schema.json");

        Assert.False(File.Exists(Path.Combine(root, ".github", "workflows", "pspublishmodule-public-release.yml")));
        Assert.True(File.Exists(Path.Combine(root, "Build", "Invoke-PowerForgePublicRelease.ps1")));
        var workflowDirectory = Path.Combine(root, ".github", "workflows");
        var workflowFiles = Directory.EnumerateFiles(workflowDirectory, "*.yml")
            .Concat(Directory.EnumerateFiles(workflowDirectory, "*.yaml"));
        Assert.All(workflowFiles, workflowPath =>
        {
            var workflow = File.ReadAllText(workflowPath);
            Assert.DoesNotContain(
                "Invoke-PowerForgePublicRelease.ps1",
                workflow,
                StringComparison.OrdinalIgnoreCase);
            if (workflow.Contains("Build-Project.ps1", StringComparison.OrdinalIgnoreCase))
            {
                Assert.False(System.Text.RegularExpressions.Regex.IsMatch(
                    workflow,
                    @"(?<![\w-])-(?:Publish(?:Nuget|ProjectGitHub|ToolGitHub)?)(?=\s|:|$)",
                    System.Text.RegularExpressions.RegexOptions.IgnoreCase));
                Assert.False(System.Text.RegularExpressions.Regex.IsMatch(
                    workflow,
                    @"-RunMode\s+['\""]?Publish\b",
                    System.Text.RegularExpressions.RegexOptions.IgnoreCase));
            }
        });
        Assert.Contains("\"publish:$Version`:$ExpectedCommit\"", script, StringComparison.Ordinal);
        Assert.Contains("ReleaseSourceRoot", script, StringComparison.Ordinal);
        Assert.Contains("ExpectedToolCommit", script, StringComparison.Ordinal);
        Assert.Contains("publish:$Version`:$ExpectedCommit`:tool:$ExpectedToolCommit", script, StringComparison.Ordinal);
        Assert.Contains("The PowerForge tool checkout must start clean", script, StringComparison.Ordinal);
        Assert.Contains("[StringComparison]::Ordinal)", script, StringComparison.Ordinal);
        Assert.Contains("New-PowerForgeReleaseToolSnapshot", script, StringComparison.Ordinal);
        Assert.Contains("Remove-PowerForgeReleaseToolSnapshot", script, StringComparison.Ordinal);
        Assert.Contains("Invoke-PowerForgeReleaseBuildProcess", script, StringComparison.Ordinal);
        Assert.Contains("dotnet restore $snapshotModuleProject --disable-parallel", script, StringComparison.Ordinal);
        Assert.Contains("DOTNET_CLI_USE_MSBUILD_SERVER", script, StringComparison.Ordinal);
        Assert.Contains("Set-PowerForgePublicReleaseAuthorizationReceipt", script, StringComparison.Ordinal);
        Assert.Contains("$preserveSuccessfulReceipt", script, StringComparison.Ordinal);
        Assert.Contains("SuccessfulReleaseReceiptPath", script, StringComparison.Ordinal);
        Assert.Contains("-or -not $certificate.HasPrivateKey", script, StringComparison.Ordinal);
        Assert.Contains("$certificate.NotAfter -le [DateTime]::UtcNow.AddDays(7)", script, StringComparison.Ordinal);
        Assert.Contains("The release checkout must start clean", script, StringComparison.Ordinal);
        Assert.Contains("status --porcelain=v1 --untracked-files=no", sourceState, StringComparison.Ordinal);
        Assert.Contains("ls-files --others --exclude-standard", sourceState, StringComparison.Ordinal);
        Assert.Contains("[IO.Path]::GetTempPath()", script, StringComparison.Ordinal);
        Assert.Contains("Assert-PowerForgeCommittedReleaseVersion", script, StringComparison.Ordinal);
        Assert.Contains("Set-PowerForgeAuthorizedReleaseVersion", script, StringComparison.Ordinal);
        Assert.Contains("-DisableVersionUpdates:($Operation -eq 'Publish')", script, StringComparison.Ordinal);
        Assert.Contains("Enable-PowerForgeVerifiedGitHubReleaseRecovery", script, StringComparison.Ordinal);
        Assert.Contains("Get-PowerForgeReleasePackageIds", script, StringComparison.Ordinal);
        Assert.Contains("PowerForge.ReleaseProvenance.json", script, StringComparison.Ordinal);
        Assert.Contains("PowerForge.ReleaseProvenance.psd1", script, StringComparison.Ordinal);
        Assert.Contains("moduleName    = [string] $releaseConfig.Module.ModuleName", script, StringComparison.Ordinal);
        Assert.Contains("commit        = $ExpectedCommit", script, StringComparison.Ordinal);
        Assert.Contains("sourceDirty   = $sourceDirty", script, StringComparison.Ordinal);
        Assert.Contains("Get-PowerForgeReleaseSourceState", script, StringComparison.Ordinal);
        Assert.Contains("$generatedProvenancePaths = @(if ($Operation -eq 'Publish')", script, StringComparison.Ordinal);
        Assert.Contains("Resolve-PowerForgeEffectiveConfigurationReferences", script, StringComparison.Ordinal);
        Assert.Contains("EffectiveConfigurationPath", script, StringComparison.Ordinal);
        Assert.Contains("$buildParameters.SourceRepositoryRoot = $repositoryRoot", script, StringComparison.Ordinal);
        Assert.Contains("$buildParameters.ExpectedSourceRevision = $ExpectedCommit", script, StringComparison.Ordinal);
        Assert.Contains("$buildParameters.SourceInputPath = [string[]] $explicitInputPaths", script, StringComparison.Ordinal);
        Assert.Contains("ModuleHostPath = Join-Path $toolSnapshotRoot", script, StringComparison.Ordinal);
        Assert.Contains("ModuleSkipInstall = $true", script, StringComparison.Ordinal);
        Assert.Contains("[string] $ModuleHostPath", buildProject, StringComparison.Ordinal);
        Assert.Contains("New-PowerForgeReleaseEvidenceWorkspace", script, StringComparison.Ordinal);
        Assert.Contains("[IO.Path]::GetTempPath()", evidenceWorkspace, StringComparison.Ordinal);
        Assert.Contains("[Guid]::NewGuid().ToString('N')", evidenceWorkspace, StringComparison.Ordinal);
        Assert.Contains("EffectiveConfigSha256", script, StringComparison.Ordinal);
        Assert.DoesNotContain("Remove-Item -LiteralPath $effectiveConfigPath", script, StringComparison.Ordinal);
        Assert.Contains("$moduleProvenanceCreated", script, StringComparison.Ordinal);
        Assert.Contains("$moduleSignedProvenanceCreated", script, StringComparison.Ordinal);
        Assert.Contains("ReceiptPath must stay outside the release checkout", script, StringComparison.Ordinal);
        Assert.Contains("Test-PowerForgeTrackedReleaseReceipt", script, StringComparison.Ordinal);
        Assert.Contains("ReceiptPath must not identify a tracked repository file", script, StringComparison.Ordinal);
        Assert.True(
            script.IndexOf("Get-PowerForgeReleaseSourceState", StringComparison.Ordinal) <
            script.IndexOf("New-Item -ItemType Directory -Path $receiptDirectory", StringComparison.Ordinal),
            "Release receipts must not be created until the checkout is proven clean.");
        Assert.True(
            script.IndexOf("Remove-Item -LiteralPath $ReceiptPath", StringComparison.Ordinal) <
            script.IndexOf("$buildProcess = Invoke-PowerForgeReleaseBuildProcess", StringComparison.Ordinal),
            "A prior untracked receipt must be removed before portable provenance is captured.");
        Assert.DoesNotContain("Status         = 'Running'", script, StringComparison.Ordinal);
        Assert.Contains("\"PowerForge.ReleaseProvenance.json\"", moduleConfig, StringComparison.Ordinal);
        Assert.Contains("\"PowerForge.ReleaseProvenance.psd1\"", moduleConfig, StringComparison.Ordinal);
        Assert.Contains("Set-PowerForgeAuthorizedReleaseCommitish", script, StringComparison.Ordinal);
        Assert.Contains("Add-Member -NotePropertyName Commitish", commitishAuthorization, StringComparison.Ordinal);
        Assert.Contains("Status         = 'Failed'", script, StringComparison.Ordinal);
        Assert.Contains("\"PlanOutputPath\": \"../Artefacts/ProjectBuild/project.build.plan.json\"", releaseConfig, StringComparison.Ordinal);
        Assert.Contains("\"SignDependencyAssemblies\": true", releaseConfig, StringComparison.Ordinal);
        Assert.Contains("\"Commitish\"", releaseSchema, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("powershell", "Plan", "0123456789abcdef0123456789abcdef01234567")]
    [InlineData("powershell", "Prepare", "<absent>")]
    [InlineData("powershell", "PrepareMetadata", "<absent>")]
    [InlineData("powershell", "Publish", "0123456789abcdef0123456789abcdef01234567")]
    [InlineData("pwsh", "Plan", "0123456789abcdef0123456789abcdef01234567")]
    [InlineData("pwsh", "Prepare", "<absent>")]
    [InlineData("pwsh", "PrepareMetadata", "<absent>")]
    [InlineData("pwsh", "Publish", "0123456789abcdef0123456789abcdef01234567")]
    public void PublicModuleReleaseOmitsCommitishOnlyWhilePreparingVersionChanges(
        string shell,
        string operation,
        string expectedCommitish)
    {
        var root = FindRepoRoot();
        var helper = Path.Combine(
            root,
            "Build",
            "Private",
            "Set-PowerForgeAuthorizedReleaseCommitish.ps1");
        const string commit = "0123456789abcdef0123456789abcdef01234567";
        string command = $". '{helper.Replace("'", "''", StringComparison.Ordinal)}'; " +
                         "$config = '{\"GitHub\":{\"Commitish\":\"caller-supplied\"}}' | ConvertFrom-Json; " +
                         $"$config = Set-PowerForgeAuthorizedReleaseCommitish -ReleaseConfig $config -Operation '{operation}' -ExpectedCommit '{commit}'; " +
                         "$property = $config.GitHub.PSObject.Properties['Commitish']; " +
                         "if ($null -eq $property) { '<absent>' } else { [string] $property.Value }";

        var result = Run(shell, root, "-NoProfile", "-Command", command).EnsureSuccess();

        Assert.Equal(expectedCommitish, result.StandardOutput.Trim());
    }

    [Theory]
    [InlineData("powershell")]
    [InlineData("pwsh")]
    public void PublicModuleReleaseSourceStateRejectsTrackedReparseInputs(string shell)
    {
        var repository = Directory.CreateTempSubdirectory();
        var external = Directory.CreateTempSubdirectory();
        try
        {
            Run("git", repository.FullName, "init").EnsureSuccess();
            Run("git", repository.FullName, "config", "user.email", "powerforge-tests@example.invalid").EnsureSuccess();
            Run("git", repository.FullName, "config", "user.name", "PowerForge Tests").EnsureSuccess();
            Run("git", repository.FullName, "config", "core.symlinks", "true").EnsureSuccess();
            string linkedFile = Path.Combine(repository.FullName, "release-link.json");
            string linkedDirectory = Path.Combine(repository.FullName, "linked-config");
            string externalFile = Path.Combine(external.FullName, "release.json");
            string ignoredDirectory = Path.Combine(repository.FullName, "ignored-config");
            Directory.CreateDirectory(ignoredDirectory);
            File.WriteAllText(Path.Combine(repository.FullName, ".gitignore"), "ignored-config/\n");
            File.WriteAllText(externalFile, "approved");
            File.WriteAllText(Path.Combine(ignoredDirectory, "publish.json"), "approved");
            try
            {
                File.CreateSymbolicLink(linkedFile, externalFile);
                Directory.CreateSymbolicLink(linkedDirectory, ignoredDirectory);
            }
            catch (Exception exception) when (exception is UnauthorizedAccessException or PlatformNotSupportedException or IOException)
            {
                return;
            }
            Run("git", repository.FullName, "add", ".").EnsureSuccess();
            Run("git", repository.FullName, "commit", "-m", "tracked linked inputs").EnsureSuccess();
            string index = Run("git", repository.FullName, "ls-files", "-s").EnsureSuccess().StandardOutput;
            if (!index.Contains("120000", StringComparison.Ordinal))
                return;
            File.WriteAllText(externalFile, "mutated outside checkout");
            File.WriteAllText(Path.Combine(ignoredDirectory, "publish.json"), "mutated under an ignored target");
            Assert.True(string.IsNullOrWhiteSpace(
                Run("git", repository.FullName, "status", "--porcelain=v1").EnsureSuccess().StandardOutput));

            string helper = Path.Combine(FindRepoRoot(), "Build", "Private", "Get-PowerForgeReleaseSourceState.ps1");
            string receipt = Path.Combine(repository.FullName, "release-receipts", "release.json");
            string command = $". '{helper.Replace("'", "''", StringComparison.Ordinal)}'; " +
                             $"Get-PowerForgeReleaseSourceState -RepositoryRoot '{repository.FullName.Replace("'", "''", StringComparison.Ordinal)}' -GeneratedProvenancePath @() -ReceiptPath '{receipt.Replace("'", "''", StringComparison.Ordinal)}' -ExplicitInputPath @('{linkedFile.Replace("'", "''", StringComparison.Ordinal)}','{Path.Combine(linkedDirectory, "publish.json").Replace("'", "''", StringComparison.Ordinal)}') | ConvertTo-Json -Compress";

            var result = Run(shell, repository.FullName, "-NoProfile", "-Command", command).EnsureSuccess();

            Assert.Contains("\"SourceDirty\":true", result.StandardOutput, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("release-link.json", result.StandardOutput, StringComparison.Ordinal);
            Assert.Contains("linked-config/publish.json", result.StandardOutput.Replace('\\', '/'), StringComparison.Ordinal);
        }
        finally
        {
            try { repository.Delete(recursive: true); } catch { }
            try { external.Delete(recursive: true); } catch { }
        }
    }

    [Theory]
    [InlineData("powershell")]
    [InlineData("pwsh")]
    public void PublicModuleReleaseSourceStateExcludesOnlyExactGeneratedOutputs(string shell)
    {
        var repository = Directory.CreateTempSubdirectory();
        try
        {
            Run("git", repository.FullName, "init").EnsureSuccess();
            Run("git", repository.FullName, "config", "user.email", "powerforge-tests@example.invalid").EnsureSuccess();
            Run("git", repository.FullName, "config", "user.name", "PowerForge Tests").EnsureSuccess();
            Directory.CreateDirectory(Path.Combine(repository.FullName, "Module"));
            File.WriteAllText(Path.Combine(repository.FullName, "tracked.txt"), "tracked");
            File.WriteAllText(Path.Combine(repository.FullName, ".gitignore"), "ignored-config.json\n");
            Run("git", repository.FullName, "add", "tracked.txt", ".gitignore").EnsureSuccess();
            Run("git", repository.FullName, "commit", "-m", "fixture").EnsureSuccess();

            string provenance = Path.Combine(repository.FullName, "Module", "PowerForge.ReleaseProvenance.json");
            string signedProvenance = Path.Combine(repository.FullName, "Module", "PowerForge.ReleaseProvenance.psd1");
            File.WriteAllText(provenance, "{}");
            File.WriteAllText(signedProvenance, "@{}");
            Directory.CreateDirectory(Path.Combine(repository.FullName, "release-receipts"));
            string receiptPath = Path.Combine(repository.FullName, "release-receipts", "custom-release.json");
            string generatedConfigurationPath = Path.Combine(
                repository.FullName,
                ".release.authorized.1.2.3.aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa.json");
            string helper = Path.Combine(FindRepoRoot(), "Build", "Private", "Get-PowerForgeReleaseSourceState.ps1");
            string command = $". '{helper.Replace("'", "''", StringComparison.Ordinal)}'; " +
                             $"Get-PowerForgeReleaseSourceState -RepositoryRoot '{repository.FullName.Replace("'", "''", StringComparison.Ordinal)}' -GeneratedProvenancePath @('{provenance.Replace("'", "''", StringComparison.Ordinal)}','{signedProvenance.Replace("'", "''", StringComparison.Ordinal)}') -ReceiptPath '{receiptPath.Replace("'", "''", StringComparison.Ordinal)}' -GeneratedConfigurationPath '{generatedConfigurationPath.Replace("'", "''", StringComparison.Ordinal)}' | ConvertTo-Json -Compress";
            var clean = Run(shell, repository.FullName, "-NoProfile", "-Command", command).EnsureSuccess();
            Assert.Contains("\"SourceDirty\":false", clean.StandardOutput, StringComparison.OrdinalIgnoreCase);

            string prepareCommand = $". '{helper.Replace("'", "''", StringComparison.Ordinal)}'; " +
                                    $"Get-PowerForgeReleaseSourceState -RepositoryRoot '{repository.FullName.Replace("'", "''", StringComparison.Ordinal)}' -GeneratedProvenancePath @() -ReceiptPath '{receiptPath.Replace("'", "''", StringComparison.Ordinal)}' -GeneratedConfigurationPath '{generatedConfigurationPath.Replace("'", "''", StringComparison.Ordinal)}' | ConvertTo-Json -Compress";
            var prepareDirty = Run(shell, repository.FullName, "-NoProfile", "-Command", prepareCommand).EnsureSuccess();
            Assert.Contains("\"SourceDirty\":true", prepareDirty.StandardOutput, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("PowerForge.ReleaseProvenance.json", prepareDirty.StandardOutput, StringComparison.Ordinal);
            Assert.Contains("PowerForge.ReleaseProvenance.psd1", prepareDirty.StandardOutput, StringComparison.Ordinal);

            File.WriteAllText(receiptPath, "{}");

            Run("git", repository.FullName, "add", "Module/PowerForge.ReleaseProvenance.json").EnsureSuccess();
            Run("git", repository.FullName, "commit", "-m", "tracked provenance fixture").EnsureSuccess();
            File.WriteAllText(provenance, "{ \"modified\": true }");
            var trackedProvenanceDirty = Run(shell, repository.FullName, "-NoProfile", "-Command", command).EnsureSuccess();
            Assert.Contains("\"SourceDirty\":true", trackedProvenanceDirty.StandardOutput, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("PowerForge.ReleaseProvenance.json", trackedProvenanceDirty.StandardOutput, StringComparison.Ordinal);
            File.WriteAllText(provenance, "{}");
            var receiptDirty = Run(shell, repository.FullName, "-NoProfile", "-Command", command).EnsureSuccess();
            Assert.Contains("\"SourceDirty\":false", receiptDirty.StandardOutput, StringComparison.OrdinalIgnoreCase);

            string siblingReceipt = Path.Combine(repository.FullName, "release-receipts", "other-release.json");
            File.WriteAllText(siblingReceipt, "{}");
            var siblingReceiptDirty = Run(shell, repository.FullName, "-NoProfile", "-Command", command).EnsureSuccess();
            Assert.Contains("\"SourceDirty\":true", siblingReceiptDirty.StandardOutput, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("other-release.json", siblingReceiptDirty.StandardOutput, StringComparison.Ordinal);
            File.Delete(siblingReceipt);

            Run("git", repository.FullName, "add", "release-receipts/custom-release.json").EnsureSuccess();
            Run("git", repository.FullName, "commit", "-m", "tracked receipt fixture").EnsureSuccess();
            File.WriteAllText(receiptPath, "modified tracked receipt");
            var trackedReceiptDirty = Run(shell, repository.FullName, "-NoProfile", "-Command", command).EnsureSuccess();
            Assert.Contains("\"SourceDirty\":true", trackedReceiptDirty.StandardOutput, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("custom-release.json", trackedReceiptDirty.StandardOutput, StringComparison.Ordinal);
            File.WriteAllText(receiptPath, "{}");

            File.WriteAllText(generatedConfigurationPath, "{ \"effective\": true }");
            var generatedConfigClean = Run(shell, repository.FullName, "-NoProfile", "-Command", command).EnsureSuccess();
            Assert.Contains("\"SourceDirty\":false", generatedConfigClean.StandardOutput, StringComparison.OrdinalIgnoreCase);

            string priorGeneratedConfigurationPath = Path.Combine(
                repository.FullName,
                ".release.authorized.9.8.7.bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb.json");
            File.WriteAllText(priorGeneratedConfigurationPath, "{ \"prior\": true }");
            var priorGeneratedConfigClean = Run(shell, repository.FullName, "-NoProfile", "-Command", command).EnsureSuccess();
            Assert.Contains("\"SourceDirty\":false", priorGeneratedConfigClean.StandardOutput, StringComparison.OrdinalIgnoreCase);

            string malformedGeneratedConfigurationPath = Path.Combine(repository.FullName, ".release.authorized.previous.json");
            File.WriteAllText(malformedGeneratedConfigurationPath, "{}");
            var malformedGeneratedConfigDirty = Run(shell, repository.FullName, "-NoProfile", "-Command", command).EnsureSuccess();
            Assert.Contains("\"SourceDirty\":true", malformedGeneratedConfigDirty.StandardOutput, StringComparison.OrdinalIgnoreCase);
            Assert.Contains(".release.authorized.previous.json", malformedGeneratedConfigDirty.StandardOutput, StringComparison.Ordinal);
            File.Delete(malformedGeneratedConfigurationPath);

            string callerConfigPath = Path.Combine(repository.FullName, "caller-config.json");
            File.WriteAllText(callerConfigPath, "{}");
            var callerConfigDirty = Run(shell, repository.FullName, "-NoProfile", "-Command", command).EnsureSuccess();
            Assert.Contains("\"SourceDirty\":true", callerConfigDirty.StandardOutput, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("caller-config.json", callerConfigDirty.StandardOutput, StringComparison.Ordinal);
            File.Delete(callerConfigPath);

            string ignoredConfigPath = Path.Combine(repository.FullName, "ignored-config.json");
            File.WriteAllText(ignoredConfigPath, "{}");
            string ignoredInputCommand = $". '{helper.Replace("'", "''", StringComparison.Ordinal)}'; " +
                                         $"Get-PowerForgeReleaseSourceState -RepositoryRoot '{repository.FullName.Replace("'", "''", StringComparison.Ordinal)}' -GeneratedProvenancePath @('{provenance.Replace("'", "''", StringComparison.Ordinal)}','{signedProvenance.Replace("'", "''", StringComparison.Ordinal)}') -ReceiptPath '{receiptPath.Replace("'", "''", StringComparison.Ordinal)}' -GeneratedConfigurationPath '{generatedConfigurationPath.Replace("'", "''", StringComparison.Ordinal)}' -ExplicitInputPath '{ignoredConfigPath.Replace("'", "''", StringComparison.Ordinal)}' | ConvertTo-Json -Compress";
            var ignoredInputDirty = Run(shell, repository.FullName, "-NoProfile", "-Command", ignoredInputCommand).EnsureSuccess();
            Assert.Contains("\"SourceDirty\":true", ignoredInputDirty.StandardOutput, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("ignored-config.json", ignoredInputDirty.StandardOutput, StringComparison.Ordinal);
            File.Delete(ignoredConfigPath);

            string externalInputPath = Path.Combine(
                Path.GetTempPath(),
                "powerforge-external-input-" + Guid.NewGuid().ToString("N") + ".json");
            File.WriteAllText(externalInputPath, "{}");
            try
            {
                string externalInputCommand = $". '{helper.Replace("'", "''", StringComparison.Ordinal)}'; " +
                                              $"Get-PowerForgeReleaseSourceState -RepositoryRoot '{repository.FullName.Replace("'", "''", StringComparison.Ordinal)}' -GeneratedProvenancePath @('{provenance.Replace("'", "''", StringComparison.Ordinal)}','{signedProvenance.Replace("'", "''", StringComparison.Ordinal)}') -ReceiptPath '{receiptPath.Replace("'", "''", StringComparison.Ordinal)}' -GeneratedConfigurationPath '{generatedConfigurationPath.Replace("'", "''", StringComparison.Ordinal)}' -ExplicitInputPath '{externalInputPath.Replace("'", "''", StringComparison.Ordinal)}' | ConvertTo-Json -Compress";
                var externalInputDirty = Run(shell, repository.FullName, "-NoProfile", "-Command", externalInputCommand).EnsureSuccess();
                Assert.Contains("\"SourceDirty\":true", externalInputDirty.StandardOutput, StringComparison.OrdinalIgnoreCase);
                Assert.Contains(Path.GetFileName(externalInputPath), externalInputDirty.StandardOutput, StringComparison.Ordinal);
            }
            finally
            {
                File.Delete(externalInputPath);
            }

            File.WriteAllText(Path.Combine(repository.FullName, "Module", "untracked-input.ps1"), "'input'");
            var dirty = Run(shell, repository.FullName, "-NoProfile", "-Command", command).EnsureSuccess();
            Assert.Contains("\"SourceDirty\":true", dirty.StandardOutput, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("untracked-input.ps1", dirty.StandardOutput, StringComparison.Ordinal);
        }
        finally
        {
            try { repository.Delete(recursive: true); } catch { }
        }
    }

    [Theory]
    [InlineData("powershell")]
    [InlineData("pwsh")]
    public void PublicModuleReleaseStagesRelativeExternalConfigurationForPortableVerification(string shell)
    {
        var repository = Directory.CreateTempSubdirectory();
        try
        {
            string sourceConfigurationPath = Path.Combine(repository.FullName, "Build", "release.json");
            string sourcePublishPath = Path.Combine(repository.FullName, "Build", "dotnet", "publish.json");
            string evidenceDirectory = Path.Combine(repository.FullName, "evidence");
            Directory.CreateDirectory(Path.GetDirectoryName(sourceConfigurationPath)!);
            Directory.CreateDirectory(Path.GetDirectoryName(sourcePublishPath)!);
            File.WriteAllText(sourcePublishPath, "{\"Targets\":[]}");
            string helper = Path.Combine(
                FindRepoRoot(),
                "Build",
                "Private",
                "Resolve-PowerForgeEffectiveConfigurationReferences.ps1");
            string command = $". '{helper.Replace("'", "''", StringComparison.Ordinal)}'; " +
                             "$config = '{\"Tools\":{\"DotNetPublishConfigPath\":\"dotnet/publish.json\"}}' | ConvertFrom-Json; " +
                             $"$result = Resolve-PowerForgeEffectiveConfigurationReferences -ReleaseConfig $config -SourceConfigurationPath '{sourceConfigurationPath.Replace("'", "''", StringComparison.Ordinal)}' -EvidenceDirectory '{evidenceDirectory.Replace("'", "''", StringComparison.Ordinal)}'; " +
                             "$result.Tools.DotNetPublishConfigPath";

            var result = Run(shell, repository.FullName, "-NoProfile", "-Command", command).EnsureSuccess();

            string stagedFileName = result.StandardOutput.Trim();
            Assert.Matches(@"^\.release\.dotnetpublish\.[0-9a-f]{64}\.json$", stagedFileName);
            Assert.Equal(
                File.ReadAllBytes(sourcePublishPath),
                File.ReadAllBytes(Path.Combine(evidenceDirectory, stagedFileName)));
        }
        finally
        {
            try { repository.Delete(recursive: true); } catch { }
        }
    }

    [Fact]
    public void PublicModuleReleasePinsEffectiveConfigurationToAuthorizedVersion()
    {
        var root = FindRepoRoot();
        var helper = Path.Combine(root, "Build", "Private", "Set-PowerForgeAuthorizedReleaseVersion.ps1");
        var escapedHelper = helper.Replace("'", "''", StringComparison.Ordinal);
        var command = $". '{escapedHelper}'; " +
                      "$config = '{\"Module\":{\"ModuleVersion\":\"3.0.X\"},\"Packages\":{\"UpdateVersions\":true,\"VersionTracks\":{\"Main\":{\"ExpectedVersion\":\"3.0.X\"},\"Tools\":{\"ExpectedVersion\":\"4.0.X\"}}}}' | ConvertFrom-Json; " +
                      "$result = Set-PowerForgeAuthorizedReleaseVersion -ReleaseConfig $config -Version '3.0.81' -DisableVersionUpdates; " +
                      "if ($result.Module.ModuleVersion -ne '3.0.81') { throw 'Module version was not pinned.' }; " +
                      "if (@($result.Packages.VersionTracks.PSObject.Properties | Where-Object { $_.Value.ExpectedVersion -ne '3.0.81' }).Count -ne 0) { throw 'A package track was not pinned.' }; " +
                      "if ($result.Packages.UpdateVersions -ne $false) { throw 'Version mutation remained enabled.' }";

        Run("pwsh", root, "-NoProfile", "-Command", command).EnsureSuccess();
    }

    [Fact]
    public void PublicModuleReleaseEnablesOnlyExactVerifiedGitHubRecovery()
    {
        var root = FindRepoRoot();
        var helper = Path.Combine(root, "Build", "Private", "Enable-PowerForgeVerifiedGitHubReleaseRecovery.ps1");
        var escapedHelper = helper.Replace("'", "''", StringComparison.Ordinal);
        const string commit = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
        var command = $". '{escapedHelper}'; " +
                      "$config = '{\"GitHub\":{\"Publish\":true,\"Owner\":\"EvotecIT\",\"Repository\":\"PSPublishModule\",\"TagTemplate\":\"v{Version}\",\"ReuseExistingRelease\":false,\"ReplaceExistingAssets\":false}}' | ConvertFrom-Json; " +
                      "$repositoryProbe = { [pscustomobject]@{ permissions = [pscustomobject]@{ push = $true; admin = $false } } }; " +
                      "$releaseProbe = { [pscustomobject]@{ id = 42; tag_name = 'v3.0.81'; draft = $false; prerelease = $false; published_at = '2026-07-29T00:00:00Z' } }; " +
                      $"$tagProbe = {{ '{commit}' }}; " +
                      $"$result = Enable-PowerForgeVerifiedGitHubReleaseRecovery -ReleaseConfig $config -Version '3.0.81' -ExpectedCommit '{commit}' -Token 'test' -GetRepository $repositoryProbe -GetReleaseByTag $releaseProbe -GetTagCommit $tagProbe; " +
                      "if (-not $result.ReuseEnabled -or $result.ReleaseId -ne 42) { throw 'Verified recovery was not enabled.' }; " +
                      "if (-not $config.GitHub.ReuseExistingRelease -or -not $config.GitHub.ReplaceExistingAssets -or -not $config.GitHub.RequireExpectedExistingRelease -or $config.GitHub.ExpectedExistingReleaseId -ne 42 -or -not $config.GitHub.RequirePublishedStableRelease -or -not $config.GitHub.RequirePublishedNuGetAssets -or -not $config.GitHub.RequirePublishedModuleAssets -or $config.GitHub.PublishedModuleSource -ne 'https://www.powershellgallery.com/api/v2') { throw 'Effective recovery binding is incomplete.' }; " +
                      "$fresh = '{\"GitHub\":{\"Publish\":true,\"Owner\":\"EvotecIT\",\"Repository\":\"PSPublishModule\",\"TagTemplate\":\"v{Version}\",\"ReuseExistingRelease\":true,\"ReplaceExistingAssets\":true}}' | ConvertFrom-Json; " +
                      "$missingProbe = { $null }; " +
                      "$emptyRegistry = { [pscustomobject]@{ AnyPublished = $false; PublishedPackageIds = @(); ModulePublished = $false } }; " +
                      $"$freshResult = Enable-PowerForgeVerifiedGitHubReleaseRecovery -ReleaseConfig $fresh -Version '3.0.81' -ExpectedCommit '{commit}' -Token 'test' -PackageIds @('PowerForge') -GetRepository $repositoryProbe -GetReleaseByTag $missingProbe -GetTagCommit $missingProbe -GetRegistryState $emptyRegistry; " +
                      "if ($freshResult.ReuseEnabled -or -not $freshResult.RegistryRecovery -or $fresh.GitHub.ReuseExistingRelease -or $fresh.GitHub.ReplaceExistingAssets -or $fresh.GitHub.RequireExpectedExistingRelease -or $null -ne $fresh.GitHub.ExpectedExistingReleaseId -or $fresh.GitHub.RequirePublishedStableRelease -or -not $fresh.GitHub.RequirePublishedNuGetAssets -or -not $fresh.GitHub.RequirePublishedModuleAssets -or $fresh.GitHub.PublishedModuleSource -ne 'https://www.powershellgallery.com/api/v2' -or -not $fresh.GitHub.RecoverPublishedRegistryAssetsBeforeGitHubRelease -or $fresh.GitHub.PublishedModuleAlreadyExists) { throw 'Fresh release did not enable exact post-publication recovery.' }; " +
                      "$partial = '{\"GitHub\":{\"Publish\":true,\"Owner\":\"EvotecIT\",\"Repository\":\"PSPublishModule\",\"TagTemplate\":\"v{Version}\"}}' | ConvertFrom-Json; " +
                      "$partialRegistry = { [pscustomobject]@{ AnyPublished = $true; PublishedPackageIds = @('PowerForge'); ModulePublished = $true; ProvenanceVerified = $true } }; " +
                      $"$partialResult = Enable-PowerForgeVerifiedGitHubReleaseRecovery -ReleaseConfig $partial -Version '3.0.81' -ExpectedCommit '{commit}' -Token 'test' -PackageIds @('PowerForge','PowerForge.Build') -GetRepository $repositoryProbe -GetReleaseByTag $missingProbe -GetTagCommit $missingProbe -GetRegistryState $partialRegistry; " +
                      "if ($partialResult.ReuseEnabled -or -not $partialResult.RegistryRecovery -or $partial.GitHub.ReuseExistingRelease -or $partial.GitHub.ReplaceExistingAssets -or -not $partial.GitHub.RequirePublishedNuGetAssets -or -not $partial.GitHub.RequirePublishedModuleAssets -or -not $partial.GitHub.RecoverPublishedRegistryAssetsBeforeGitHubRelease -or -not $partial.GitHub.PublishedModuleAlreadyExists) { throw 'Partial registry recovery binding is incomplete.' }";

        Run("pwsh", root, "-NoProfile", "-Command", command).EnsureSuccess();

        var mismatch = command.Replace(
            $"-ExpectedCommit '{commit}'",
            "-ExpectedCommit 'bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb'",
            StringComparison.Ordinal);
        var mismatchResult = Run("pwsh", root, "-NoProfile", "-Command", mismatch);
        Assert.NotEqual(0, mismatchResult.ExitCode);

        var foreignRegistry = command.Replace(
            "ProvenanceVerified = $true",
            "ProvenanceVerified = $false",
            StringComparison.Ordinal);
        var foreignRegistryResult = Run("pwsh", root, "-NoProfile", "-Command", foreignRegistry);
        Assert.NotEqual(0, foreignRegistryResult.ExitCode);
    }

    [Fact]
    public void PublicModuleReleaseResolvesEveryConfiguredPackageId()
    {
        var root = FindRepoRoot();
        var helper = Path.Combine(root, "Build", "Private", "Get-PowerForgeReleasePackageIds.ps1");
        var escapedHelper = helper.Replace("'", "''", StringComparison.Ordinal);
        var escapedConfig = Path.Combine(root, "Build", "release.json").Replace("'", "''", StringComparison.Ordinal);
        var escapedRoot = root.Replace("'", "''", StringComparison.Ordinal);
        var command = $". '{escapedHelper}'; " +
                      $"$config = Get-Content -Raw -LiteralPath '{escapedConfig}' | ConvertFrom-Json; " +
                      $"$ids = @(Get-PowerForgeReleasePackageIds -ReleaseConfig $config -RepositoryRoot '{escapedRoot}'); " +
                      "$expected = @('PowerForge','PowerForge.Modules','PowerForge.Versioning','PowerForge.PowerShell','PowerForge.Compiler','PowerForge.PowerShell.ProviderSdk','PowerForge.PowerShell.Provider.Directory','PowerForge.PowerShell.Provider.Directory.Runtime','PowerForge.PowerShell.Provider.Management','PowerForge.PowerShell.Provider.Management.Runtime','PowerForge.Build','PowerForge.Blazor','PowerForge.Web','PowerForge.Web.Build','PowerForge.Web.Protocols','PowerForge.Generators'); " +
                      "if (Compare-Object $expected $ids) { throw \"Resolved package IDs differ: $($ids -join ', ')\" }";

        Run("pwsh", root, "-NoProfile", "-Command", command).EnsureSuccess();
    }

    [Fact]
    public void PublicModuleReleaseRejectsPartiallyCommittedPackageVersions()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            Directory.CreateDirectory(Path.Combine(root.FullName, "Module"));
            Directory.CreateDirectory(Path.Combine(root.FullName, "PowerForge"));
            Directory.CreateDirectory(Path.Combine(root.FullName, "PowerForge.Cli"));
            File.WriteAllText(Path.Combine(root.FullName, "Module", "PSPublishModule.psd1"), "@{ ModuleVersion = '3.0.81' }");
            File.WriteAllText(Path.Combine(root.FullName, "PowerForge", "PowerForge.csproj"),
                "<Project><PropertyGroup><VersionPrefix>3.0.81</VersionPrefix></PropertyGroup></Project>");
            var cliProject = Path.Combine(root.FullName, "PowerForge.Cli", "PowerForge.Cli.csproj");
            File.WriteAllText(cliProject,
                "<Project><PropertyGroup><VersionPrefix>3.0.81</VersionPrefix></PropertyGroup></Project>");

            var helper = Path.Combine(FindRepoRoot(), "Build", "Private", "Assert-PowerForgeCommittedReleaseVersion.ps1");
            var escapedHelper = helper.Replace("'", "''", StringComparison.Ordinal);
            var escapedRoot = root.FullName.Replace("'", "''", StringComparison.Ordinal);
            var command = $". '{escapedHelper}'; " +
                          "$config = '{\"Packages\":{\"VersionTracks\":{\"Train\":{\"AnchorProject\":\"PowerForge\",\"Projects\":[\"PowerForge.Cli\"]}}}}' | ConvertFrom-Json; " +
                          $"Assert-PowerForgeCommittedReleaseVersion -RepositoryRoot '{escapedRoot}' -Version '3.0.81' -ReleaseConfig $config";
            Run("pwsh", root.FullName, "-NoProfile", "-Command", command).EnsureSuccess();

            File.WriteAllText(cliProject,
                "<Project><PropertyGroup><VersionPrefix>3.0.80</VersionPrefix></PropertyGroup></Project>");
            var failure = Run("pwsh", root.FullName, "-NoProfile", "-Command", command);

            Assert.NotEqual(0, failure.ExitCode);
            Assert.Contains("Publish requires committed project version '3.0.81'", failure.StandardError, StringComparison.Ordinal);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public void PublicModuleReleaseWritesReceiptForPreflightFailure()
    {
        var root = FindRepoRoot();
        var repository = Directory.CreateTempSubdirectory();
        var receiptDirectory = Directory.CreateTempSubdirectory();
        try
        {
            string buildDirectory = Path.Combine(repository.FullName, "Build");
            string privateDirectory = Path.Combine(buildDirectory, "Private");
            Directory.CreateDirectory(privateDirectory);
            File.Copy(
                Path.Combine(root, "Build", "Invoke-PowerForgePublicRelease.ps1"),
                Path.Combine(buildDirectory, "Invoke-PowerForgePublicRelease.ps1"));
            File.Copy(
                Path.Combine(root, "Build", "release.json"),
                Path.Combine(buildDirectory, "release.json"));
            File.Copy(
                Path.Combine(root, "Build", "Private", "Get-PowerForgeReleaseSourceState.ps1"),
                Path.Combine(privateDirectory, "Get-PowerForgeReleaseSourceState.ps1"));
            File.Copy(
                Path.Combine(root, "Build", "Private", "Test-PowerForgeTrackedReleaseReceipt.ps1"),
                Path.Combine(privateDirectory, "Test-PowerForgeTrackedReleaseReceipt.ps1"));
            File.Copy(
                Path.Combine(root, "Build", "Private", "New-PowerForgeReleaseEvidenceWorkspace.ps1"),
                Path.Combine(privateDirectory, "New-PowerForgeReleaseEvidenceWorkspace.ps1"));
            Run("git", repository.FullName, "init").EnsureSuccess();
            Run("git", repository.FullName, "config", "user.email", "powerforge-tests@example.invalid").EnsureSuccess();
            Run("git", repository.FullName, "config", "user.name", "PowerForge Tests").EnsureSuccess();
            Run("git", repository.FullName, "add", ".").EnsureSuccess();
            Run("git", repository.FullName, "commit", "-m", "fixture").EnsureSuccess();

            var receiptPath = Path.Combine(receiptDirectory.FullName, "failure.json");
            var result = Run(
                "pwsh",
                repository.FullName,
                "-NoProfile",
                "-File",
                Path.Combine(buildDirectory, "Invoke-PowerForgePublicRelease.ps1"),
                "-Operation",
                "Plan",
                "-Version",
                "3.0.81",
                "-ExpectedCommit",
                new string('0', 40),
                "-ReceiptPath",
                receiptPath);

            Assert.NotEqual(0, result.ExitCode);
            Assert.True(File.Exists(receiptPath));
            var receipt = File.ReadAllText(receiptPath);
            Assert.Contains("\"Status\": \"Failed\"", receipt, StringComparison.Ordinal);
            Assert.Contains("\"Stage\": \"Preflight\"", receipt, StringComparison.Ordinal);
            Assert.Contains("\"Operation\": \"Plan\"", receipt, StringComparison.Ordinal);
        }
        finally
        {
            try { repository.Delete(recursive: true); } catch { }
            try { receiptDirectory.Delete(recursive: true); } catch { }
        }
    }

    [Fact]
    public void PublicModuleReleaseRejectsWrongToolCommitForSeparateReleaseSource()
    {
        var sourceRoot = FindRepoRoot();
        var toolRepository = Directory.CreateTempSubdirectory();
        var releaseRepository = Directory.CreateTempSubdirectory();
        var receiptDirectory = Directory.CreateTempSubdirectory();
        try
        {
            string toolBuildDirectory = Path.Combine(toolRepository.FullName, "Build");
            string toolPrivateDirectory = Path.Combine(toolBuildDirectory, "Private");
            string releaseBuildDirectory = Path.Combine(releaseRepository.FullName, "Build");
            Directory.CreateDirectory(toolPrivateDirectory);
            Directory.CreateDirectory(releaseBuildDirectory);
            string scriptPath = Path.Combine(toolBuildDirectory, "Invoke-PowerForgePublicRelease.ps1");
            string configPath = Path.Combine(releaseBuildDirectory, "release.json");
            File.Copy(Path.Combine(sourceRoot, "Build", "Invoke-PowerForgePublicRelease.ps1"), scriptPath);
            File.Copy(
                Path.Combine(sourceRoot, "Build", "Private", "Get-PowerForgeReleaseSourceState.ps1"),
                Path.Combine(toolPrivateDirectory, "Get-PowerForgeReleaseSourceState.ps1"));
            File.Copy(
                Path.Combine(sourceRoot, "Build", "Private", "Test-PowerForgeTrackedReleaseReceipt.ps1"),
                Path.Combine(toolPrivateDirectory, "Test-PowerForgeTrackedReleaseReceipt.ps1"));
            File.Copy(
                Path.Combine(sourceRoot, "Build", "Private", "New-PowerForgeReleaseEvidenceWorkspace.ps1"),
                Path.Combine(toolPrivateDirectory, "New-PowerForgeReleaseEvidenceWorkspace.ps1"));
            File.WriteAllText(configPath, "{}");

            foreach (var repository in new[] { toolRepository, releaseRepository })
            {
                Run("git", repository.FullName, "init").EnsureSuccess();
                Run("git", repository.FullName, "config", "user.email", "powerforge-tests@example.invalid").EnsureSuccess();
                Run("git", repository.FullName, "config", "user.name", "PowerForge Tests").EnsureSuccess();
                Run("git", repository.FullName, "add", ".").EnsureSuccess();
                Run("git", repository.FullName, "commit", "-m", "fixture").EnsureSuccess();
            }

            string releaseRevision = Run("git", releaseRepository.FullName, "rev-parse", "HEAD")
                .EnsureSuccess().StandardOutput.Trim();
            string receiptPath = Path.Combine(receiptDirectory.FullName, "failure.json");
            var result = Run(
                "pwsh",
                toolRepository.FullName,
                "-NoProfile",
                "-File",
                scriptPath,
                "-Operation",
                "Plan",
                "-Version",
                "3.0.81",
                "-ExpectedCommit",
                releaseRevision,
                "-ReleaseSourceRoot",
                releaseRepository.FullName,
                "-ExpectedToolCommit",
                new string('0', 40),
                "-ConfigPath",
                configPath,
                "-ReceiptPath",
                receiptPath);

            Assert.NotEqual(0, result.ExitCode);
            Assert.Contains("Expected PowerForge tool commit", result.StandardError, StringComparison.OrdinalIgnoreCase);
            Assert.True(File.Exists(receiptPath));
            Assert.True(string.IsNullOrWhiteSpace(
                Run("git", toolRepository.FullName, "status", "--porcelain=v1").EnsureSuccess().StandardOutput));
            Assert.True(string.IsNullOrWhiteSpace(
                Run("git", releaseRepository.FullName, "status", "--porcelain=v1").EnsureSuccess().StandardOutput));
        }
        finally
        {
            try { toolRepository.Delete(recursive: true); } catch { }
            try { releaseRepository.Delete(recursive: true); } catch { }
            try { receiptDirectory.Delete(recursive: true); } catch { }
        }
    }

    [Fact]
    public void PublicModuleReleaseRejectsDirtySeparateToolCheckout()
    {
        var sourceRoot = FindRepoRoot();
        var toolRepository = Directory.CreateTempSubdirectory();
        var releaseRepository = Directory.CreateTempSubdirectory();
        var receiptDirectory = Directory.CreateTempSubdirectory();
        try
        {
            string toolBuildDirectory = Path.Combine(toolRepository.FullName, "Build");
            string toolPrivateDirectory = Path.Combine(toolBuildDirectory, "Private");
            string releaseBuildDirectory = Path.Combine(releaseRepository.FullName, "Build");
            Directory.CreateDirectory(toolPrivateDirectory);
            Directory.CreateDirectory(releaseBuildDirectory);
            string scriptPath = Path.Combine(toolBuildDirectory, "Invoke-PowerForgePublicRelease.ps1");
            string configPath = Path.Combine(releaseBuildDirectory, "release.json");
            File.Copy(Path.Combine(sourceRoot, "Build", "Invoke-PowerForgePublicRelease.ps1"), scriptPath);
            File.Copy(
                Path.Combine(sourceRoot, "Build", "Private", "Get-PowerForgeReleaseSourceState.ps1"),
                Path.Combine(toolPrivateDirectory, "Get-PowerForgeReleaseSourceState.ps1"));
            File.Copy(
                Path.Combine(sourceRoot, "Build", "Private", "Test-PowerForgeTrackedReleaseReceipt.ps1"),
                Path.Combine(toolPrivateDirectory, "Test-PowerForgeTrackedReleaseReceipt.ps1"));
            File.Copy(
                Path.Combine(sourceRoot, "Build", "Private", "New-PowerForgeReleaseEvidenceWorkspace.ps1"),
                Path.Combine(toolPrivateDirectory, "New-PowerForgeReleaseEvidenceWorkspace.ps1"));
            File.WriteAllText(configPath, "{}");

            foreach (var repository in new[] { toolRepository, releaseRepository })
            {
                Run("git", repository.FullName, "init").EnsureSuccess();
                Run("git", repository.FullName, "config", "user.email", "powerforge-tests@example.invalid").EnsureSuccess();
                Run("git", repository.FullName, "config", "user.name", "PowerForge Tests").EnsureSuccess();
                Run("git", repository.FullName, "add", ".").EnsureSuccess();
                Run("git", repository.FullName, "commit", "-m", "fixture").EnsureSuccess();
            }

            string releaseRevision = Run("git", releaseRepository.FullName, "rev-parse", "HEAD")
                .EnsureSuccess().StandardOutput.Trim();
            string toolRevision = Run("git", toolRepository.FullName, "rev-parse", "HEAD")
                .EnsureSuccess().StandardOutput.Trim();
            File.AppendAllText(scriptPath, Environment.NewLine + "# dirty tool input");

            var result = Run(
                "pwsh",
                toolRepository.FullName,
                "-NoProfile",
                "-File",
                scriptPath,
                "-Operation",
                "Plan",
                "-Version",
                "3.0.81",
                "-ExpectedCommit",
                releaseRevision,
                "-ReleaseSourceRoot",
                releaseRepository.FullName,
                "-ExpectedToolCommit",
                toolRevision,
                "-ConfigPath",
                configPath,
                "-ReceiptPath",
                Path.Combine(receiptDirectory.FullName, "failure.json"));

            Assert.NotEqual(0, result.ExitCode);
            Assert.Contains("PowerForge tool checkout must start clean", result.StandardError, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            try { toolRepository.Delete(recursive: true); } catch { }
            try { releaseRepository.Delete(recursive: true); } catch { }
            try { receiptDirectory.Delete(recursive: true); } catch { }
        }
    }

    [Fact]
    public void PublicModuleReleasePreservesLegacyPositionalParameterOrder()
    {
        var sourceRoot = FindRepoRoot();
        var repository = Directory.CreateTempSubdirectory();
        var receiptDirectory = Directory.CreateTempSubdirectory();
        try
        {
            string buildDirectory = Path.Combine(repository.FullName, "Build");
            string privateDirectory = Path.Combine(buildDirectory, "Private");
            Directory.CreateDirectory(privateDirectory);
            string scriptPath = Path.Combine(buildDirectory, "Invoke-PowerForgePublicRelease.ps1");
            string configPath = Path.Combine(buildDirectory, "release.json");
            string receiptPath = Path.Combine(receiptDirectory.FullName, "positional.json");
            File.Copy(Path.Combine(sourceRoot, "Build", "Invoke-PowerForgePublicRelease.ps1"), scriptPath);
            File.Copy(
                Path.Combine(sourceRoot, "Build", "Private", "Get-PowerForgeReleaseSourceState.ps1"),
                Path.Combine(privateDirectory, "Get-PowerForgeReleaseSourceState.ps1"));
            File.Copy(
                Path.Combine(sourceRoot, "Build", "Private", "Test-PowerForgeTrackedReleaseReceipt.ps1"),
                Path.Combine(privateDirectory, "Test-PowerForgeTrackedReleaseReceipt.ps1"));
            File.Copy(
                Path.Combine(sourceRoot, "Build", "Private", "New-PowerForgeReleaseEvidenceWorkspace.ps1"),
                Path.Combine(privateDirectory, "New-PowerForgeReleaseEvidenceWorkspace.ps1"));
            File.WriteAllText(configPath, "{}");
            Run("git", repository.FullName, "init").EnsureSuccess();
            Run("git", repository.FullName, "config", "user.email", "powerforge-tests@example.invalid").EnsureSuccess();
            Run("git", repository.FullName, "config", "user.name", "PowerForge Tests").EnsureSuccess();
            Run("git", repository.FullName, "add", ".").EnsureSuccess();
            Run("git", repository.FullName, "commit", "-m", "fixture").EnsureSuccess();
            string revision = Run("git", repository.FullName, "rev-parse", "HEAD")
                .EnsureSuccess().StandardOutput.Trim();

            var result = Run(
                "pwsh",
                repository.FullName,
                "-NoProfile",
                "-File",
                scriptPath,
                "Plan",
                "3.0.81",
                revision,
                "legacy-confirmation",
                configPath,
                receiptPath);

            Assert.NotEqual(0, result.ExitCode);
            Assert.True(File.Exists(receiptPath));
            Assert.DoesNotContain("ReleaseSourceRoot", result.StandardError, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("ExpectedToolCommit", result.StandardError, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            try { repository.Delete(recursive: true); } catch { }
            try { receiptDirectory.Delete(recursive: true); } catch { }
        }
    }

    [Fact]
    public void PublicReleaseAuthorizationReceiptPersistsSourceAndToolBinding()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            string receiptPath = Path.Combine(root.FullName, "release.json");
            string effectiveConfigPath = Path.Combine(root.FullName, "effective.json");
            File.WriteAllText(receiptPath, "{\"Success\":true,\"ReleaseAssets\":[\"asset.zip\"]}");
            string helperPath = Path.Combine(
                FindRepoRoot(),
                "Build",
                "Private",
                "Set-PowerForgePublicReleaseAuthorizationReceipt.ps1");
            string command = $". '{helperPath.Replace("'", "''", StringComparison.Ordinal)}'; " +
                             $"Set-PowerForgePublicReleaseAuthorizationReceipt -ReceiptPath '{receiptPath.Replace("'", "''", StringComparison.Ordinal)}' " +
                             $"-ReleaseCommit '{new string('a', 40)}' -ToolCommit '{new string('b', 40)}' " +
                             $"-ReleaseSourceRoot '{root.FullName.Replace("'", "''", StringComparison.Ordinal)}' " +
                             $"-EffectiveConfigPath '{effectiveConfigPath.Replace("'", "''", StringComparison.Ordinal)}' " +
                             $"-EffectiveConfigSha256 '{new string('c', 64)}'";

            Run("pwsh", root.FullName, "-NoProfile", "-Command", command).EnsureSuccess();

            using var receipt = System.Text.Json.JsonDocument.Parse(File.ReadAllText(receiptPath));
            var authorization = receipt.RootElement.GetProperty("ReleaseAuthorization");
            Assert.Equal(new string('a', 40), authorization.GetProperty("ReleaseCommit").GetString());
            Assert.Equal(new string('b', 40), authorization.GetProperty("ToolCommit").GetString());
            Assert.Equal(new string('c', 64), authorization.GetProperty("EffectiveConfigSha256").GetString());
            Assert.Equal("asset.zip", receipt.RootElement.GetProperty("ReleaseAssets")[0].GetString());
            Assert.Empty(Directory.GetFiles(root.FullName, "*.tmp"));
            Assert.Empty(Directory.GetFiles(root.FullName, "*.bak"));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public void PublicModuleReleaseRejectsReceiptPathThatCouldOverwriteTrackedInput()
    {
        var sourceRoot = FindRepoRoot();
        var repository = Directory.CreateTempSubdirectory();
        try
        {
            string buildDirectory = Path.Combine(repository.FullName, "Build");
            Directory.CreateDirectory(buildDirectory);
            string scriptPath = Path.Combine(buildDirectory, "Invoke-PowerForgePublicRelease.ps1");
            string trackedInputPath = Path.Combine(buildDirectory, "release.json");
            File.Copy(Path.Combine(sourceRoot, "Build", "Invoke-PowerForgePublicRelease.ps1"), scriptPath);
            File.WriteAllText(trackedInputPath, "tracked-input");
            Run("git", repository.FullName, "init").EnsureSuccess();
            Run("git", repository.FullName, "config", "user.email", "powerforge-tests@example.invalid").EnsureSuccess();
            Run("git", repository.FullName, "config", "user.name", "PowerForge Tests").EnsureSuccess();
            Run("git", repository.FullName, "add", ".").EnsureSuccess();
            Run("git", repository.FullName, "commit", "-m", "fixture").EnsureSuccess();

            var result = Run(
                "pwsh",
                repository.FullName,
                "-NoProfile",
                "-File",
                scriptPath,
                "-Operation",
                "Plan",
                "-Version",
                "3.0.81",
                "-ExpectedCommit",
                new string('0', 40),
                "-ReceiptPath",
                trackedInputPath);

            Assert.NotEqual(0, result.ExitCode);
            Assert.Equal("tracked-input", File.ReadAllText(trackedInputPath));
            Assert.Contains("dedicated release-receipts", result.StandardError, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            try { repository.Delete(recursive: true); } catch { }
        }
    }

    [Theory]
    [InlineData("powershell")]
    [InlineData("pwsh")]
    public void TrackedReleaseReceiptProbeUsesPortableLiteralGitPathspec(string shell)
    {
        var repository = Directory.CreateTempSubdirectory();
        try
        {
            string receiptDirectory = Path.Combine(repository.FullName, "release-receipts");
            Directory.CreateDirectory(receiptDirectory);
            string receiptPath = Path.Combine(receiptDirectory, "release[1].json");
            File.WriteAllText(receiptPath, "tracked-receipt");
            Run("git", repository.FullName, "init").EnsureSuccess();
            Run("git", repository.FullName, "config", "user.email", "powerforge-tests@example.invalid").EnsureSuccess();
            Run("git", repository.FullName, "config", "user.name", "PowerForge Tests").EnsureSuccess();
            Run("git", repository.FullName, "add", ".").EnsureSuccess();
            Run("git", repository.FullName, "commit", "-m", "fixture").EnsureSuccess();
            string helperPath = Path.Combine(
                FindRepoRoot(),
                "Build",
                "Private",
                "Test-PowerForgeTrackedReleaseReceipt.ps1");
            string command = $". '{helperPath.Replace("'", "''", StringComparison.Ordinal)}'; " +
                             $"Test-PowerForgeTrackedReleaseReceipt -RepositoryRoot '{repository.FullName.Replace("'", "''", StringComparison.Ordinal)}' -ReceiptPath '{receiptPath.Replace("'", "''", StringComparison.Ordinal)}'";

            var result = Run(shell, repository.FullName, "-NoProfile", "-Command", command).EnsureSuccess();

            Assert.Equal("True", result.StandardOutput.Trim());
        }
        finally
        {
            try { repository.Delete(recursive: true); } catch { }
        }
    }

    [Theory]
    [InlineData("powershell")]
    [InlineData("pwsh")]
    public void TrackedReleaseReceiptProbeRejectsReparsePointAncestor(string shell)
    {
        var repository = Directory.CreateTempSubdirectory();
        var external = Directory.CreateTempSubdirectory();
        string? linkedDirectory = null;
        try
        {
            string receiptRoot = Path.Combine(repository.FullName, "release-receipts");
            Directory.CreateDirectory(receiptRoot);
            linkedDirectory = Path.Combine(receiptRoot, "linked");
            string receiptPath = Path.Combine(external.FullName, "release.json");
            File.WriteAllText(receiptPath, "preserved-receipt");
            Run("cmd.exe", repository.FullName, "/c", "mklink", "/J", linkedDirectory, external.FullName).EnsureSuccess();

            string helperPath = Path.Combine(
                FindRepoRoot(),
                "Build",
                "Private",
                "Test-PowerForgeTrackedReleaseReceipt.ps1");
            string linkedReceiptPath = Path.Combine(linkedDirectory, "release.json");
            string command = $". '{helperPath.Replace("'", "''", StringComparison.Ordinal)}'; " +
                             $"Test-PowerForgeTrackedReleaseReceipt -RepositoryRoot '{repository.FullName.Replace("'", "''", StringComparison.Ordinal)}' -ReceiptPath '{linkedReceiptPath.Replace("'", "''", StringComparison.Ordinal)}'";

            var result = Run(shell, repository.FullName, "-NoProfile", "-Command", command);

            Assert.NotEqual(0, result.ExitCode);
            Assert.Contains("symbolic link or junction", result.StandardError, StringComparison.OrdinalIgnoreCase);
            Assert.Equal("preserved-receipt", File.ReadAllText(receiptPath));
        }
        finally
        {
            try
            {
                if (linkedDirectory is not null && Directory.Exists(linkedDirectory))
                    Directory.Delete(linkedDirectory);
            }
            catch { }
            try { repository.Delete(recursive: true); } catch { }
            try { external.Delete(recursive: true); } catch { }
        }
    }

    [Theory]
    [InlineData("powershell")]
    [InlineData("pwsh")]
    public void ReleaseEvidenceWorkspaceIsUniquePerInvocation(string shell)
    {
        var repository = Directory.CreateTempSubdirectory();
        try
        {
            string helperPath = Path.Combine(
                FindRepoRoot(),
                "Build",
                "Private",
                "New-PowerForgeReleaseEvidenceWorkspace.ps1");
            string command = $". '{helperPath.Replace("'", "''", StringComparison.Ordinal)}'; " +
                             $"$first = New-PowerForgeReleaseEvidenceWorkspace -RepositoryRoot '{repository.FullName.Replace("'", "''", StringComparison.Ordinal)}'; " +
                             $"$second = New-PowerForgeReleaseEvidenceWorkspace -RepositoryRoot '{repository.FullName.Replace("'", "''", StringComparison.Ordinal)}'; " +
                             "@($first, $second) | ConvertTo-Json -Compress";

            var result = Run(shell, repository.FullName, "-NoProfile", "-Command", command).EnsureSuccess();
            string[] paths = System.Text.Json.JsonSerializer.Deserialize<string[]>(result.StandardOutput.Trim())!;

            Assert.Equal(2, paths.Length);
            Assert.NotEqual(paths[0], paths[1]);
            Assert.Equal(Path.GetDirectoryName(paths[0]), Path.GetDirectoryName(paths[1]));
        }
        finally
        {
            try { repository.Delete(recursive: true); } catch { }
        }
    }

    [Theory]
    [InlineData("Plan")]
    [InlineData("Prepare")]
    [InlineData("Publish")]
    public void PublicModuleReleaseNeverMutatesTrackedReceipt(string operation)
    {
        var sourceRoot = FindRepoRoot();
        var repository = Directory.CreateTempSubdirectory();
        try
        {
            string buildDirectory = Path.Combine(repository.FullName, "Build");
            string privateDirectory = Path.Combine(buildDirectory, "Private");
            string receiptDirectory = Path.Combine(repository.FullName, "release-receipts");
            Directory.CreateDirectory(privateDirectory);
            Directory.CreateDirectory(receiptDirectory);
            string scriptPath = Path.Combine(buildDirectory, "Invoke-PowerForgePublicRelease.ps1");
            string configPath = Path.Combine(buildDirectory, "release.json");
            string receiptPath = Path.Combine(receiptDirectory, "tracked-release.json");
            File.Copy(Path.Combine(sourceRoot, "Build", "Invoke-PowerForgePublicRelease.ps1"), scriptPath);
            File.Copy(
                Path.Combine(sourceRoot, "Build", "Private", "Get-PowerForgeReleaseSourceState.ps1"),
                Path.Combine(privateDirectory, "Get-PowerForgeReleaseSourceState.ps1"));
            File.Copy(
                Path.Combine(sourceRoot, "Build", "Private", "Test-PowerForgeTrackedReleaseReceipt.ps1"),
                Path.Combine(privateDirectory, "Test-PowerForgeTrackedReleaseReceipt.ps1"));
            File.Copy(
                Path.Combine(sourceRoot, "Build", "Private", "New-PowerForgeReleaseEvidenceWorkspace.ps1"),
                Path.Combine(privateDirectory, "New-PowerForgeReleaseEvidenceWorkspace.ps1"));
            File.WriteAllText(configPath, "{}");
            File.WriteAllText(receiptPath, "tracked-receipt");
            Run("git", repository.FullName, "init").EnsureSuccess();
            Run("git", repository.FullName, "config", "user.email", "powerforge-tests@example.invalid").EnsureSuccess();
            Run("git", repository.FullName, "config", "user.name", "PowerForge Tests").EnsureSuccess();
            Run("git", repository.FullName, "add", ".").EnsureSuccess();
            Run("git", repository.FullName, "commit", "-m", "fixture").EnsureSuccess();
            string revision = Run("git", repository.FullName, "rev-parse", "HEAD").EnsureSuccess().StandardOutput.Trim();

            var result = Run(
                "pwsh",
                repository.FullName,
                "-NoProfile",
                "-File",
                scriptPath,
                "-Operation",
                operation,
                "-Version",
                "3.0.81",
                "-ExpectedCommit",
                revision,
                "-ConfigPath",
                configPath,
                "-ReceiptPath",
                receiptPath);

            Assert.NotEqual(0, result.ExitCode);
            Assert.Contains("must not identify a tracked repository file", result.StandardError, StringComparison.OrdinalIgnoreCase);
            Assert.Equal("tracked-receipt", File.ReadAllText(receiptPath));
            Assert.True(string.IsNullOrWhiteSpace(
                Run("git", repository.FullName, "status", "--porcelain=v1").EnsureSuccess().StandardOutput));
        }
        finally
        {
            try { repository.Delete(recursive: true); } catch { }
        }
    }
}
