using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xunit;

namespace PowerForge.Tests;

public sealed class DotNetPublishPipelineRunnerServicePackageTests
{
    [Fact]
    public void Plan_PreservesServicePackageOptions()
    {
        var root = CreateTempRoot();
        try
        {
            var csproj = CreateProject(root, "Svc/Svc.csproj");
            var spec = new DotNetPublishSpec
            {
                DotNet = new DotNetPublishDotNetOptions
                {
                    ProjectRoot = root,
                    Restore = false,
                    Build = false,
                    Runtimes = new[] { "win-x64" }
                },
                Targets = new[]
                {
                    new DotNetPublishTarget
                    {
                        Name = "svc",
                        ProjectPath = csproj,
                        Publish = new DotNetPublishPublishOptions
                        {
                            Framework = "net10.0",
                            Runtimes = new[] { "win-x64" },
                            UseStaging = false,
                            Service = new DotNetPublishServicePackageOptions
                            {
                                ServiceName = "PowerForge.Svc",
                                DisplayName = "PowerForge Service",
                                Description = "Service package test",
                                GenerateInstallScript = true,
                                GenerateUninstallScript = false,
                                GenerateRunOnceScript = true,
                                Lifecycle = new DotNetPublishServiceLifecycleOptions
                                {
                                    Enabled = true,
                                    HealthChecks = new[]
                                    {
                                        new DotNetPublishServiceHealthCheck
                                        {
                                            Id = "runtime",
                                            Uri = "http://127.0.0.1:58433/runtime",
                                            JsonPath = "service.name",
                                            ExpectedValue = "PowerForge.Svc",
                                            TimeoutSeconds = 5,
                                            PollIntervalMilliseconds = 250,
                                            OnFailure = DotNetPublishPolicyMode.Warn
                                        }
                                    }
                                },
                                Recovery = new DotNetPublishServiceRecoveryOptions
                                {
                                    Enabled = true,
                                    ResetPeriodSeconds = 120,
                                    RestartDelaySeconds = 10
                                },
                                FileCleanup = new DotNetPublishServiceFileCleanupOptions
                                {
                                    BackupPath = @"..\Backup",
                                    ProtectedPaths = new[] { "appsettings.json", " Logs " },
                                    LegacyFiles = new[] { "*.xml", "Email" }
                                },
                                DelayedAutoStart = true,
                                Deployment = new DotNetPublishServiceDeploymentOptions
                                {
                                    InstallPath = @"%ProgramFiles%\Contoso",
                                    ProtectedFolder = new DotNetPublishServiceProtectedFolderOptions
                                    {
                                        ReadAccess = new[] { "S-1-5-32-573" },
                                        WritablePaths = new[] { " Logs " },
                                        WritablePathsCommand = new[] { "paths", "--all" }
                                    }
                                }
                            }
                        }
                    }
                }
            };

            var plan = new DotNetPublishPipelineRunner(new NullLogger()).Plan(spec, null);
            var service = Assert.Single(plan.Targets).Publish.Service;
            Assert.NotNull(service);
            Assert.Equal("PowerForge.Svc", service!.ServiceName);
            Assert.Equal("PowerForge Service", service.DisplayName);
            Assert.True(service.GenerateInstallScript);
            Assert.False(service.GenerateUninstallScript);
            Assert.True(service.GenerateRunOnceScript);
            Assert.NotNull(service.Lifecycle);
            var healthCheck = Assert.Single(service.Lifecycle!.HealthChecks);
            Assert.Equal("runtime", healthCheck.Id);
            Assert.Equal("http://127.0.0.1:58433/runtime", healthCheck.Uri);
            Assert.Equal("service.name", healthCheck.JsonPath);
            Assert.Equal("PowerForge.Svc", healthCheck.ExpectedValue);
            Assert.Equal(5, healthCheck.TimeoutSeconds);
            Assert.Equal(250, healthCheck.PollIntervalMilliseconds);
            Assert.Equal(DotNetPublishPolicyMode.Warn, healthCheck.OnFailure);
            Assert.NotNull(service.Recovery);
            Assert.True(service.Recovery!.Enabled);
            Assert.Equal(120, service.Recovery.ResetPeriodSeconds);
            Assert.NotNull(service.FileCleanup);
            Assert.True(service.FileCleanup!.Enabled);
            Assert.Equal(@"..\Backup", service.FileCleanup.BackupPath);
            Assert.Equal(new[] { "appsettings.json", "Logs" }, service.FileCleanup.ProtectedPaths);
            Assert.Equal(new[] { "*.xml", "Email" }, service.FileCleanup.LegacyFiles);
            Assert.True(service.DelayedAutoStart);
            Assert.Equal(@"%ProgramFiles%\Contoso", service.Deployment!.InstallPath);
            Assert.Equal(new[] { "S-1-5-32-573" }, service.Deployment.ProtectedFolder!.ReadAccess);
            Assert.Equal(new[] { "Logs" }, service.Deployment.ProtectedFolder.WritablePaths);
            Assert.Equal(new[] { "paths", "--all" }, service.Deployment.ProtectedFolder.WritablePathsCommand);
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public void TryCreateServicePackage_MetadataNamesTheScriptsWithoutTheFolderOfTheBuild()
    {
        var root = CreateTempRoot();
        try
        {
            File.WriteAllText(Path.Combine(root, "Svc.exe"), "dummy");
            var options = new DotNetPublishServicePackageOptions
            {
                ServiceName = "Svc",
                ExecutablePath = "Svc.exe",
                GenerateInstallScript = false,
                Deployment = new DotNetPublishServiceDeploymentOptions()
            };

            var result = new DotNetPublishPipelineRunner(new NullLogger()).ServicePackager.TryCreateServicePackage(root, "svc", "win-x64", options);

            using var metadata = System.Text.Json.JsonDocument.Parse(File.ReadAllText(result.MetadataPath));
            string? Value(string name) => metadata.RootElement.GetProperty(name).GetString();
            Assert.Equal("Install-Service.ps1", Value("InstallScriptPath"));
            Assert.Equal("Uninstall-Service.ps1", Value("UninstallScriptPath"));
            Assert.Equal("Deploy-Service.ps1", Value("DeployScriptPath"));
            Assert.Equal("ServicePackage.json", Value("MetadataPath"));
            Assert.Equal(Path.Combine(root, "Deploy-Service.ps1"), result.DeployScriptPath);
            Assert.Contains("Deploy-Service.ps1", result.Files);
            Assert.Equal(@"%ProgramFiles%\Svc", metadata.RootElement.GetProperty("Deployment").GetProperty("InstallPath").GetString());

            options.Deployment.ProtectedFolder = new DotNetPublishServiceProtectedFolderOptions { WritablePaths = new[] { @"..\Other" } };
            Assert.Throws<InvalidOperationException>(() => new DotNetPublishPipelineRunner(new NullLogger()).ServicePackager.TryCreateServicePackage(root, "svc", "win-x64", options));
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public void TryCreateServicePackage_GeneratesScriptsAndMetadata()
    {
        var root = CreateTempRoot();
        try
        {
            var outputDir = Directory.CreateDirectory(Path.Combine(root, "out")).FullName;
            File.WriteAllText(Path.Combine(outputDir, "Svc.exe"), "dummy");

            var options = new DotNetPublishServicePackageOptions
            {
                ServiceName = "PowerForge.Svc",
                DisplayName = "PowerForge Service",
                Description = "Generated service package",
                GenerateInstallScript = true,
                GenerateUninstallScript = true,
                GenerateRunOnceScript = true,
                Recovery = new DotNetPublishServiceRecoveryOptions
                {
                    Enabled = true,
                    ResetPeriodSeconds = 900,
                    RestartDelaySeconds = 30,
                    RestartDelaySequenceSeconds = [30, 60, 90]
                }
            };

            var runner = new DotNetPublishPipelineRunner(new NullLogger());
            var result = runner.ServicePackager.TryCreateServicePackage(outputDir, "svc", "win-x64", options);
            Assert.NotNull(result);
            Assert.Equal("PowerForge.Svc", result!.ServiceName);
            Assert.True(File.Exists(result.InstallScriptPath));
            Assert.True(File.Exists(result.UninstallScriptPath));
            Assert.True(File.Exists(result.RunOnceScriptPath));
            Assert.True(File.Exists(result.MetadataPath));

            var installContent = File.ReadAllText(result.InstallScriptPath!);
            Assert.Contains("PowerForge.Svc", installContent, StringComparison.Ordinal);
            Assert.Contains("Svc.exe", installContent, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("[string]$ServiceName", installContent, StringComparison.Ordinal);
            Assert.Contains("[string]$ConfigPath", installContent, StringComparison.Ordinal);
            Assert.Contains("[string]$Account", installContent, StringComparison.Ordinal);
            Assert.Contains("[switch]$PreserveExistingServiceBinPath", installContent, StringComparison.Ordinal);
            Assert.Contains("Set-CommandLineOption", installContent, StringComparison.Ordinal);
            Assert.Contains("$preservedBinaryPathName", installContent, StringComparison.Ordinal);
            Assert.Contains("[string]$BackupPath", installContent, StringComparison.Ordinal);
            Assert.Contains("Get-Content -LiteralPath $BackupPath", installContent, StringComparison.Ordinal);
            Assert.Contains("command line backup is required", installContent, StringComparison.Ordinal);
            Assert.Contains("Get-CimInstance -ClassName Win32_Service", installContent, StringComparison.Ordinal);
            Assert.Contains("Invoke-CimMethod -InputObject $service -MethodName Change", installContent, StringComparison.Ordinal);
            Assert.DoesNotContain("sc.exe delete", installContent, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("Invoke-ServiceRecoveryCommand", installContent, StringComparison.Ordinal);
            Assert.Contains("@('failure', $ServiceName, 'reset=', [string]$recoveryResetPeriodSeconds, 'actions=', $recoveryActions)", installContent, StringComparison.Ordinal);
            Assert.Contains("$recoveryEnabled = $true", installContent, StringComparison.Ordinal);
            Assert.Contains("$recoveryConfigured = $true", installContent, StringComparison.Ordinal);
            Assert.Contains("$recoveryResetPeriodSeconds = 900", installContent, StringComparison.Ordinal);
            Assert.Contains("$recoveryRestartDelayMilliseconds = @(30000, 60000, 90000)", installContent, StringComparison.Ordinal);
            Assert.Contains("$recoveryApplyToNonCrashFailures = $true", installContent, StringComparison.Ordinal);
            Assert.Contains("'Skip' { }", installContent, StringComparison.Ordinal);
            Assert.Contains("'actions=', $recoveryActions", installContent, StringComparison.Ordinal);
            Assert.Contains("--config", installContent, StringComparison.Ordinal);
            Assert.DoesNotContain("{{", installContent, StringComparison.Ordinal);

            var uninstallContent = File.ReadAllText(result.UninstallScriptPath!);
            Assert.Contains("[string]$ServiceName", uninstallContent, StringComparison.Ordinal);
            Assert.Contains("PowerForge.Svc", uninstallContent, StringComparison.Ordinal);
            Assert.DoesNotContain("{{", uninstallContent, StringComparison.Ordinal);

            var metadata = File.ReadAllText(result.MetadataPath);
            Assert.Contains("\"ServiceName\": \"PowerForge.Svc\"", metadata, StringComparison.Ordinal);
            Assert.Contains("\"InstallScriptPath\":", metadata, StringComparison.Ordinal);
            Assert.Contains("\"Recovery\":", metadata, StringComparison.Ordinal);
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public void TryCreateServicePackage_RecordsShippedFilesAndCleanupSettingsForTheInstaller()
    {
        var root = CreateTempRoot();
        try
        {
            var outputDir = Directory.CreateDirectory(Path.Combine(root, "out")).FullName;
            File.WriteAllText(Path.Combine(outputDir, "Svc.exe"), "dummy");
            Directory.CreateDirectory(Path.Combine(outputDir, "Templates", "Email"));
            File.WriteAllText(Path.Combine(outputDir, "Templates", "Email", "Mail.html"), "<p/>");

            var result = new DotNetPublishPipelineRunner(new NullLogger()).ServicePackager.TryCreateServicePackage(
                outputDir,
                "svc",
                "win-x64",
                new DotNetPublishServicePackageOptions
                {
                    ServiceName = "Svc",
                    FileCleanup = new DotNetPublishServiceFileCleanupOptions { LegacyFiles = new[] { "sni.dll" } }
                });

            using var metadata = System.Text.Json.JsonDocument.Parse(File.ReadAllText(result.MetadataPath));
            Assert.Equal(
                new[] { "Install-Service.ps1", "ServicePackage.json", "Svc.exe", @"Templates\Email\Mail.html", "Uninstall-Service.ps1" },
                metadata.RootElement.GetProperty("Files").EnumerateArray().Select(file => file.GetString()));
            var cleanup = metadata.RootElement.GetProperty("FileCleanup");
            Assert.True(cleanup.GetProperty("Enabled").GetBoolean());
            Assert.Equal(@"..\Backup", cleanup.GetProperty("BackupPath").GetString());
            Assert.Equal("sni.dll", Assert.Single(cleanup.GetProperty("LegacyFiles").EnumerateArray()).GetString());
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    public void TryCreateServicePackage_DistinguishesAbsentRecoveryFromExplicitDisable(
        bool declareRecovery,
        bool enabled)
    {
        var root = CreateTempRoot();
        try
        {
            var outputDir = Directory.CreateDirectory(Path.Combine(root, "out")).FullName;
            File.WriteAllText(Path.Combine(outputDir, "Svc.exe"), "dummy");
            var options = new DotNetPublishServicePackageOptions
            {
                ServiceName = "PowerForge.Svc",
                ExecutablePath = "Svc.exe",
                GenerateInstallScript = true,
                Recovery = declareRecovery
                    ? new DotNetPublishServiceRecoveryOptions { Enabled = enabled, OnFailure = DotNetPublishPolicyMode.Skip }
                    : null
            };

            var runner = new DotNetPublishPipelineRunner(new NullLogger());
            var result = runner.ServicePackager.TryCreateServicePackage(outputDir, "svc", "win-x64", options);
            string installContent = File.ReadAllText(result!.InstallScriptPath!);

            Assert.Contains($"$recoveryConfigured = {(declareRecovery ? "$true" : "$false")}", installContent, StringComparison.Ordinal);
            Assert.Contains("-Arguments @('failure', $ServiceName, 'reset=', [string]$recoveryResetPeriodSeconds, 'actions=', $recoveryActions)", installContent, StringComparison.Ordinal);
            Assert.Contains("$recoveryEnabled -and $recoveryApplyToNonCrashFailures", installContent, StringComparison.Ordinal);
            Assert.Contains("$recoveryActions = if ($recoveryEnabled)", installContent, StringComparison.Ordinal);
            Assert.Contains("'\"\"'", installContent, StringComparison.Ordinal);
            if (declareRecovery)
            {
                Assert.Contains("$recoveryEnabled = $false", installContent, StringComparison.Ordinal);
                Assert.Contains("$recoveryFailureMode = 'Skip'", installContent, StringComparison.Ordinal);
            }
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public void TryCreateServicePackage_ThrowsWhenExecutableEscapesOutputDirectory()
    {
        var root = CreateTempRoot();
        try
        {
            var outputDir = Directory.CreateDirectory(Path.Combine(root, "out")).FullName;
            var outsideDir = Directory.CreateDirectory(Path.Combine(root, "outside")).FullName;
            var outsideExe = Path.Combine(outsideDir, "Svc.exe");
            File.WriteAllText(outsideExe, "dummy");

            var options = new DotNetPublishServicePackageOptions
            {
                ServiceName = "PowerForge.Svc",
                ExecutablePath = outsideExe,
                GenerateInstallScript = true,
                GenerateUninstallScript = false
            };

            var runner = new DotNetPublishPipelineRunner(new NullLogger());
            var ex = Assert.Throws<InvalidOperationException>(() => runner.ServicePackager.TryCreateServicePackage(outputDir, "svc", "win-x64", options));
            Assert.Contains("outside", ex.Message, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public void Plan_AddsServiceLifecycleStep_WhenEnabled()
    {
        var root = CreateTempRoot();
        try
        {
            var csproj = CreateProject(root, "Svc/Svc.csproj");
            var spec = new DotNetPublishSpec
            {
                DotNet = new DotNetPublishDotNetOptions
                {
                    ProjectRoot = root,
                    Restore = false,
                    Build = false,
                    Runtimes = new[] { "win-x64" }
                },
                Targets = new[]
                {
                    new DotNetPublishTarget
                    {
                        Name = "svc",
                        ProjectPath = csproj,
                        Publish = new DotNetPublishPublishOptions
                        {
                            Framework = "net10.0",
                            Runtimes = new[] { "win-x64" },
                            UseStaging = false,
                            Service = new DotNetPublishServicePackageOptions
                            {
                                ServiceName = "PowerForge.Svc",
                                Lifecycle = new DotNetPublishServiceLifecycleOptions
                                {
                                    Enabled = true,
                                    WhatIf = true
                                }
                            }
                        }
                    }
                }
            };

            var plan = new DotNetPublishPipelineRunner(new NullLogger()).Plan(spec, null);
            var kinds = plan.Steps.Select(s => s.Kind).ToArray();
            Assert.Contains(DotNetPublishStepKind.Publish, kinds);
            Assert.Contains(DotNetPublishStepKind.ServiceLifecycle, kinds);

            var publishIndex = Array.FindIndex(kinds, k => k == DotNetPublishStepKind.Publish);
            var lifecycleIndex = Array.FindIndex(kinds, k => k == DotNetPublishStepKind.ServiceLifecycle);
            Assert.True(publishIndex >= 0);
            Assert.True(lifecycleIndex > publishIndex);
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public void Plan_DoesNotAddServiceLifecycleStep_WhenInlineRebuildMode()
    {
        var root = CreateTempRoot();
        try
        {
            var csproj = CreateProject(root, "Svc/Svc.csproj");
            var spec = new DotNetPublishSpec
            {
                DotNet = new DotNetPublishDotNetOptions
                {
                    ProjectRoot = root,
                    Restore = false,
                    Build = false,
                    Runtimes = new[] { "win-x64" }
                },
                Targets = new[]
                {
                    new DotNetPublishTarget
                    {
                        Name = "svc",
                        ProjectPath = csproj,
                        Publish = new DotNetPublishPublishOptions
                        {
                            Framework = "net10.0",
                            Runtimes = new[] { "win-x64" },
                            UseStaging = false,
                            Service = new DotNetPublishServicePackageOptions
                            {
                                ServiceName = "PowerForge.Svc",
                                Lifecycle = new DotNetPublishServiceLifecycleOptions
                                {
                                    Enabled = true,
                                    Mode = DotNetPublishServiceLifecycleMode.InlineRebuild,
                                    WhatIf = true
                                }
                            }
                        }
                    }
                }
            };

            var plan = new DotNetPublishPipelineRunner(new NullLogger()).Plan(spec, null);
            Assert.DoesNotContain(plan.Steps, s => s.Kind == DotNetPublishStepKind.ServiceLifecycle);
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public void ExecuteServiceLifecycle_WhatIf_DoesNotThrow()
    {
        var root = CreateTempRoot();
        try
        {
            var outputDir = Directory.CreateDirectory(Path.Combine(root, "out")).FullName;
            var exePath = Path.Combine(outputDir, "Svc.exe");
            File.WriteAllText(exePath, "dummy");

            var package = new DotNetPublishServicePackageResult
            {
                ServiceName = "PowerForge.Svc",
                DisplayName = "PowerForge Service",
                Description = "Service lifecycle whatif test",
                ExecutablePath = "Svc.exe",
                MetadataPath = Path.Combine(outputDir, "ServicePackage.json")
            };

            var lifecycle = new DotNetPublishServiceLifecycleOptions
            {
                Enabled = true,
                WhatIf = true
            };

            var runner = new DotNetPublishPipelineRunner(new NullLogger());
            runner.ServicePackager.ExecuteServiceLifecycle(outputDir, package, lifecycle);
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public void ServiceHealthCheckContent_PassesWhenJsonPathMatchesExpectedValue()
    {
        var check = new DotNetPublishServiceHealthCheck
        {
            Id = "runtime",
            Uri = "http://127.0.0.1:58433/runtime",
            JsonPath = "service.status",
            ExpectedValue = "Ready"
        };

        var passed = DotNetServicePackager.TryEvaluateServiceHealthCheckContent(check, """{ "service": { "status": "Ready" } }""", out var failure);

        Assert.True(passed, failure);
        Assert.Null(failure);
    }

    [Fact]
    public void ServiceHealthCheckContent_FailsWhenJsonPathDoesNotMatchExpectedValue()
    {
        var check = new DotNetPublishServiceHealthCheck
        {
            Id = "runtime",
            Uri = "http://127.0.0.1:58433/runtime",
            JsonPath = "service.status",
            ExpectedValue = "Ready"
        };

        var passed = DotNetServicePackager.TryEvaluateServiceHealthCheckContent(check, """{ "service": { "status": "NeedsAuthentication" } }""", out var failure);

        Assert.False(passed);
        Assert.Contains("expected 'Ready'", failure, StringComparison.Ordinal);
    }

    [Fact]
    public void ExecuteServiceLifecycleInlineBeforePublish_WhatIf_DoesNotThrow()
    {
        var root = CreateTempRoot();
        try
        {
            var outputDir = Directory.CreateDirectory(Path.Combine(root, "out")).FullName;
            var service = new DotNetPublishServicePackageOptions
            {
                ServiceName = "PowerForge.Svc",
                Lifecycle = new DotNetPublishServiceLifecycleOptions
                {
                    Enabled = true,
                    Mode = DotNetPublishServiceLifecycleMode.InlineRebuild,
                    WhatIf = true
                }
            };

            var runner = new DotNetPublishPipelineRunner(new NullLogger());
            runner.ServicePackager.ExecuteServiceLifecycleInlineBeforePublish(outputDir, "svc", service, service.Lifecycle!);
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public void ExecuteServiceLifecycleInlineAfterPublish_WhatIf_DoesNotThrow()
    {
        var root = CreateTempRoot();
        try
        {
            var outputDir = Directory.CreateDirectory(Path.Combine(root, "out")).FullName;
            File.WriteAllText(Path.Combine(outputDir, "Svc.exe"), "dummy");

            var package = new DotNetPublishServicePackageResult
            {
                ServiceName = "PowerForge.Svc",
                DisplayName = "PowerForge Service",
                Description = "Service lifecycle inline-post whatif test",
                ExecutablePath = "Svc.exe",
                MetadataPath = Path.Combine(outputDir, "ServicePackage.json")
            };
            var lifecycle = new DotNetPublishServiceLifecycleOptions
            {
                Enabled = true,
                Mode = DotNetPublishServiceLifecycleMode.InlineRebuild,
                WhatIf = true
            };

            var runner = new DotNetPublishPipelineRunner(new NullLogger());
            runner.ServicePackager.ExecuteServiceLifecycleInlineAfterPublish(outputDir, package, lifecycle);
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public void TryCreateServicePackage_ConfigBootstrap_CopiesWhenMissing()
    {
        var root = CreateTempRoot();
        try
        {
            var outputDir = Directory.CreateDirectory(Path.Combine(root, "out")).FullName;
            File.WriteAllText(Path.Combine(outputDir, "Svc.exe"), "dummy");
            File.WriteAllText(Path.Combine(outputDir, "appsettings.example.json"), "{ \"mode\": \"example\" }");

            var options = new DotNetPublishServicePackageOptions
            {
                ServiceName = "PowerForge.Svc",
                ConfigBootstrap = new[]
                {
                    new DotNetPublishConfigBootstrapRule
                    {
                        SourcePath = "appsettings.example.json",
                        DestinationPath = "appsettings.json"
                    }
                }
            };

            var runner = new DotNetPublishPipelineRunner(new NullLogger());
            var result = runner.ServicePackager.TryCreateServicePackage(outputDir, "svc", "win-x64", options);
            Assert.NotNull(result);

            var destination = Path.Combine(outputDir, "appsettings.json");
            Assert.True(File.Exists(destination));
            Assert.Equal("{ \"mode\": \"example\" }", File.ReadAllText(destination));
            Assert.Contains("appsettings.json", result!.ConfigBootstrapFiles, StringComparer.OrdinalIgnoreCase);
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public void TryCreateServicePackage_ConfigBootstrap_DoesNotOverwriteByDefault()
    {
        var root = CreateTempRoot();
        try
        {
            var outputDir = Directory.CreateDirectory(Path.Combine(root, "out")).FullName;
            File.WriteAllText(Path.Combine(outputDir, "Svc.exe"), "dummy");
            File.WriteAllText(Path.Combine(outputDir, "appsettings.example.json"), "{ \"mode\": \"example\" }");
            File.WriteAllText(Path.Combine(outputDir, "appsettings.json"), "{ \"mode\": \"existing\" }");

            var options = new DotNetPublishServicePackageOptions
            {
                ServiceName = "PowerForge.Svc",
                ConfigBootstrap = new[]
                {
                    new DotNetPublishConfigBootstrapRule
                    {
                        SourcePath = "appsettings.example.json",
                        DestinationPath = "appsettings.json"
                    }
                }
            };

            var runner = new DotNetPublishPipelineRunner(new NullLogger());
            var result = runner.ServicePackager.TryCreateServicePackage(outputDir, "svc", "win-x64", options);
            Assert.NotNull(result);

            Assert.Equal("{ \"mode\": \"existing\" }", File.ReadAllText(Path.Combine(outputDir, "appsettings.json")));
            Assert.Empty(result!.ConfigBootstrapFiles);
            Assert.Equal(new[] { "appsettings.json" }, result.ConfigBootstrapRetainedFiles);
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public void TryCreateServicePackage_ConfigBootstrap_MissingSourceFails_WhenPolicyFail()
    {
        var root = CreateTempRoot();
        try
        {
            var outputDir = Directory.CreateDirectory(Path.Combine(root, "out")).FullName;
            File.WriteAllText(Path.Combine(outputDir, "Svc.exe"), "dummy");

            var options = new DotNetPublishServicePackageOptions
            {
                ServiceName = "PowerForge.Svc",
                ConfigBootstrap = new[]
                {
                    new DotNetPublishConfigBootstrapRule
                    {
                        SourcePath = "missing.example.json",
                        DestinationPath = "appsettings.json",
                        OnMissingSource = DotNetPublishPolicyMode.Fail
                    }
                }
            };

            var runner = new DotNetPublishPipelineRunner(new NullLogger());
            var ex = Assert.Throws<InvalidOperationException>(() => runner.ServicePackager.TryCreateServicePackage(outputDir, "svc", "win-x64", options));
            Assert.Contains("source file not found", ex.Message, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public void RenderServiceTemplate_ThrowsWhenTokenMissing()
    {
        var ex = Assert.Throws<InvalidOperationException>(() =>
            DotNetServicePackager.RenderServiceTemplate(
                "Test.ps1",
                "Name={{ServiceName}} Missing={{UnknownToken}}",
                new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    ["ServiceName"] = "svc"
                }));

        Assert.Contains("missing token", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    private static string CreateProject(string root, string relativePath)
    {
        var fullPath = Path.Combine(root, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        File.WriteAllText(fullPath, "<Project Sdk=\"Microsoft.NET.Sdk\"></Project>");
        return fullPath;
    }

    private static string CreateTempRoot()
    {
        var root = Path.Combine(Path.GetTempPath(), "PowerForge.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        return root;
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch
        {
            // best effort
        }
    }
}
