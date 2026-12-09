using System.Text.Json;
using System.Text.Json.Nodes;

namespace PowerForge.Tests;

public sealed class GuardedPublicReleaseTests
{
    [Theory]
    [InlineData(true, false, false, true)]
    [InlineData(false, true, false, true)]
    [InlineData(true, true, true, true)]
    [InlineData(true, true, false, false)]
    public void RecoveryRejectsPartialDraftAndForeignReleaseIdentity(bool release, bool tag, bool draft, bool sameCommit)
    {
        var revision = new string('a', 40);
        Assert.Throws<InvalidOperationException>(() => GitHubReleasePublisher.ResolveGuardedRecovery(
            "v1.2.3", revision, tag ? sameCommit ? revision : new string('b', 40) : null,
            release ? 123 : null, release ? "v1.2.3" : null, draft, false,
            release ? "2026-01-01T00:00:00Z" : null));
    }

    [Fact]
    public void RecoveryAllowsAnEmptyTargetOrItsOwnPublishedStableRelease()
    {
        var revision = new string('a', 40);
        var fresh = GitHubReleasePublisher.ResolveGuardedRecovery("v1.2.3", revision, null, null, null, false, false, null);
        var published = GitHubReleasePublisher.ResolveGuardedRecovery(
            "v1.2.3", revision, revision, 123, "v1.2.3", false, false, "2026-01-01T00:00:00Z");
        Assert.False(fresh.ReuseEnabled);
        Assert.True(published.ReuseEnabled);
        Assert.Equal(123, published.ReleaseId);
    }

    [Theory]
    [InlineData(true, null, false, "sample.core", "Sample.Cli", "Sample.Cli.linux-x64")]
    [InlineData(true, false, false, "sample.core", "Sample.Cli", "Sample.Cli.linux-x64")]
    [InlineData(false, null, false, "sample.core")]
    [InlineData(false, false, false, "sample.core", "Other.Cli")]
    [InlineData(false, true, false, "sample.core", "Sample.Cli")]
    [InlineData(false, null, true, "sample.core", "Sample.Cli", "Sample.Cli.linux-x64")]
    public void RecoverySkipsNuGetUploadsOnlyWhenTheExactPackageSetIsCompleteAndNoSymbolsAreRequested(
        bool skipUploads, bool? build, bool includeSymbols, params string[] published)
    {
        var packages = new ProjectBuildConfiguration { Build = build, IncludeSymbols = includeSymbols };
        var request = new PowerForgeReleaseRequest { PublishNuget = true };
        var recovery = new GuardedReleaseRecovery { PublishedPackages = published };

        var logger = new NullLogger();
        new GuardedReleaseExecutor(new PowerForgeReleaseService(logger), logger,
            (_, _, _) => throw new NotSupportedException()).ApplyGuardedNuGetReadback(
            packages, request, recovery, ["Sample.Core", "Sample.Cli", "Sample.Cli.linux-x64"]);

        Assert.Equal(!skipUploads, request.PublishNuget);
        Assert.Equal(skipUploads ? true : build, packages.Build);
        var preparation = new ProjectBuildPreparationService().Prepare(packages, Directory.GetCurrentDirectory(),
            planPath: null, new ProjectBuildRequestedActions
            {
                PlanOnly = true,
                PublishNuget = request.PublishNuget,
                PublishGitHub = false
            });
        Assert.True(preparation.Spec.Pack);
    }

    [Fact]
    public void PlanPinsVersionsFromACommittedConsumerConfigurationAndWritesAuthorization()
    {
        using var fixture = new Fixture();
        var result = fixture.Execute();

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(fixture.Revision, result.Commit);
        var effective = PowerForgeReleaseService.LoadConfiguration(result.EffectiveConfigPath!);
        Assert.Equal("1.2.3", effective.Module!.ModuleVersion);
        Assert.Equal("1.2.3", effective.Packages!.VersionTracks!["Current"].ExpectedVersion);
        Assert.Equal(fixture.Revision, effective.GitHub!.Commitish);
        using var receipt = JsonDocument.Parse(File.ReadAllText(result.ReceiptPath!));
        Assert.True(receipt.RootElement.GetProperty("Success").GetBoolean());
        Assert.Equal(fixture.Revision, receipt.RootElement.GetProperty("ReleaseAuthorization").GetProperty("ReleaseCommit").GetString());
        Assert.Empty(fixture.Git("status", "--porcelain"));
    }

    [Fact]
    public void PlanFromACheckoutWithLocalChangesWarnsAndRecordsThemInTheReceipt()
    {
        using var fixture = new Fixture();
        File.WriteAllText(Path.Combine(fixture.Source.FullName, "notes.txt"), "local notes");
        var logger = new BufferedLogger();

        var result = fixture.Execute(new PowerForgeReleaseService(logger));

        Assert.True(result.Success, result.ErrorMessage);
        Assert.True(result.SourceDirty);
        Assert.Equal(new[] { "notes.txt" }, result.SourceDirtyPaths);
        Assert.Contains(logger.Entries, entry => entry.Level == "warn" && entry.Message.Contains("notes.txt", StringComparison.Ordinal));
        using var receipt = JsonDocument.Parse(File.ReadAllText(result.ReceiptPath!));
        Assert.True(receipt.RootElement.GetProperty("SourceDirty").GetBoolean());
        Assert.Equal("notes.txt", Assert.Single(receipt.RootElement.GetProperty("SourceDirtyPaths").EnumerateArray()).GetString());
    }

    [Theory]
    [InlineData("<VersionPrefix>1.2.3</VersionPrefix>", true)]
    [InlineData("<PackageVersion>1.2.3</PackageVersion>", true)]
    [InlineData("<VersionPrefix>1.2.3</VersionPrefix><PackageVersion>1.2.3</PackageVersion>", true)]
    [InlineData("<VersionPrefix>1.2.3</VersionPrefix><PackageVersion>1.2.2</PackageVersion>", false)]
    [InlineData("", false)]
    public void PlanChecksCommittedPackageVersionBeforeBuild(string versions, bool valid)
    {
        using var fixture = new Fixture();
        var path = Path.Combine(fixture.Source.FullName, "packages", "nested", "Fixture.Package.csproj");
        File.WriteAllText(path, File.ReadAllText(path).Replace("<VersionPrefix>1.2.3</VersionPrefix>", versions) + "\n");
        fixture.Git("add", "--", ".");
        fixture.Commit();
        fixture.Request.ExpectedSourceRevision = fixture.Git("rev-parse", "HEAD");

        var result = fixture.Execute();
        Assert.Equal(valid, result.Success);
        if (!valid)
            Assert.Contains("committed project version", result.ErrorMessage);
    }

    [Theory]
    [InlineData(PowerForgeGuardedReleaseOperation.Prepare)]
    [InlineData(PowerForgeGuardedReleaseOperation.Publish)]
    public void PrepareAndPublishRejectConflictingVersionsBeforeSigning(PowerForgeGuardedReleaseOperation operation)
    {
        using var fixture = new Fixture();
        var path = Path.Combine(fixture.Source.FullName, "packages", "nested", "Fixture.Package.csproj");
        File.WriteAllText(path, File.ReadAllText(path).Replace("<VersionPrefix>1.2.3</VersionPrefix>",
            "<VersionPrefix>1.2.3</VersionPrefix><PackageVersion>1.2.2</PackageVersion>"));
        fixture.Git("add", "--", ".");
        fixture.Commit();
        fixture.Request.ExpectedSourceRevision = fixture.Git("rev-parse", "HEAD");
        fixture.Request.Operation = operation;
        fixture.Request.PublicationConfirmation = $"publish:1.2.3:{fixture.Request.ExpectedSourceRevision}";

        var result = fixture.Execute();
        Assert.False(result.Success);
        Assert.Contains("committed project version", result.ErrorMessage);
        using var receipt = JsonDocument.Parse(File.ReadAllText(result.ReceiptPath!));
        Assert.Equal("Preflight", receipt.RootElement.GetProperty("Stage").GetString());
    }

    [Theory]
    [InlineData(PowerForgeGuardedReleaseOperation.Plan)]
    [InlineData(PowerForgeGuardedReleaseOperation.Prepare)]
    public void PlanAndPrepareRejectNonPublicNugetConfigurationBeforeBuild(PowerForgeGuardedReleaseOperation operation)
    {
        using var fixture = new Fixture();
        var config = JsonNode.Parse(File.ReadAllText(fixture.Request.ConfigPath))!;
        config["Packages"]!["PublishSource"] = "https://example.invalid/v3/index.json";
        File.WriteAllText(fixture.Request.ConfigPath, config.ToJsonString());
        fixture.Git("add", "--", ".");
        fixture.Commit();
        fixture.Request.ExpectedSourceRevision = fixture.Git("rev-parse", "HEAD");
        fixture.Request.Operation = operation;

        var result = fixture.Execute();
        Assert.False(result.Success);
        Assert.Contains("public NuGet.org feed", result.ErrorMessage);
        using var receipt = JsonDocument.Parse(File.ReadAllText(result.ReceiptPath!));
        Assert.Equal("Preflight", receipt.RootElement.GetProperty("Stage").GetString());
    }

    [Theory]
    [InlineData(PowerForgeGuardedReleaseOperation.Plan, "PowerShellGet")]
    [InlineData(PowerForgeGuardedReleaseOperation.Prepare, "Auto")]
    [InlineData(PowerForgeGuardedReleaseOperation.Plan, "99")]
    public void PlanAndPrepareRequireAnExplicitVerifiedGalleryTool(PowerForgeGuardedReleaseOperation operation, string tool)
    {
        using var fixture = new Fixture();
        var path = Path.Combine(fixture.Source.FullName, "recipes", "powershell.json");
        var config = JsonNode.Parse(File.ReadAllText(path))!;
        config["Segments"]![0]!["Configuration"]!["Tool"] = tool == "99" ? JsonValue.Create(99) : JsonValue.Create(tool);
        File.WriteAllText(path, config.ToJsonString());
        fixture.Git("add", "--", ".");
        fixture.Commit();
        fixture.Request.ExpectedSourceRevision = fixture.Git("rev-parse", "HEAD");
        fixture.Request.Operation = operation;

        var result = fixture.Execute();
        Assert.False(result.Success);
        Assert.Contains("requires an explicit ManagedModule or PSResourceGet", result.ErrorMessage);
        using var receipt = JsonDocument.Parse(File.ReadAllText(result.ReceiptPath!));
        Assert.Equal("Preflight", receipt.RootElement.GetProperty("Stage").GetString());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ProcessCredentialIsValidatedAndEvidenceRecordsOnlyItsVariableName(bool configured)
    {
        using var fixture = new Fixture();
        var name = $"POWERFORGE_TEST_GITHUB_{Guid.NewGuid():N}";
        fixture.Request.GitHubTokenEnvironmentVariable = name;
        const string credential = "synthetic-process-credential";
        Environment.SetEnvironmentVariable(name, configured ? credential : null);
        try
        {
            var result = fixture.Execute();
            Assert.Equal(configured, result.Success);
            Assert.DoesNotContain(credential, File.ReadAllText(result.ReceiptPath!), StringComparison.Ordinal);
            if (configured)
            {
                var json = File.ReadAllText(result.EffectiveConfigPath!);
                Assert.DoesNotContain(credential, json, StringComparison.Ordinal);
                Assert.Contains(name, json, StringComparison.Ordinal);
                var config = PowerForgeReleaseService.LoadConfiguration(result.EffectiveConfigPath!);
                Assert.Equal(name, config.GitHub!.TokenEnvName);
                Assert.Null(config.GitHub.TokenFilePath);
                Assert.Equal(name, config.Packages!.GitHubAccessTokenEnvName);
            }
            else
            {
                Assert.Contains("missing or empty", result.ErrorMessage, StringComparison.OrdinalIgnoreCase);
            }
        }
        finally { Environment.SetEnvironmentVariable(name, null); }
    }

    [Fact]
    public void WrongToolRevisionDoesNotStartTheReleaseAndWritesFailureReceipt()
    {
        using var fixture = new Fixture();
        fixture.Request.ExpectedToolRevision = new string('0', 40);
        var result = fixture.Execute();

        Assert.False(result.Success);
        Assert.Contains("Expected PowerForge tool commit", result.ErrorMessage, StringComparison.Ordinal);
        using var receipt = JsonDocument.Parse(File.ReadAllText(result.ReceiptPath!));
        Assert.Equal("Preflight", receipt.RootElement.GetProperty("Stage").GetString());
        Assert.Empty(fixture.Git("status", "--porcelain"));
    }

    [Fact]
    public void WrongRevisionCannotOverwriteExistingReceipt()
    {
        using var fixture = new Fixture();
        const string prior = "previous terminal receipt";
        File.WriteAllText(fixture.Request.ReceiptPath!, prior);
        fixture.Request.ExpectedSourceRevision = new string('0', 40);
        var exception = Assert.Throws<InvalidOperationException>(() =>
            new PowerForgeReleaseService(new NullLogger()).ExecuteGuarded(fixture.Request));

        Assert.Contains("revision", exception.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(prior, File.ReadAllText(fixture.Request.ReceiptPath!));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ReceiptCannotOverwriteASourceInputOrTrackedReceipt(bool dedicatedDirectory)
    {
        using var fixture = new Fixture();
        var path = dedicatedDirectory ? Path.Combine(fixture.Source.CreateSubdirectory("release-receipts").FullName, "tracked.json")
            : fixture.Request.ConfigPath;
        if (dedicatedDirectory)
        {
            File.WriteAllText(path, "tracked receipt fixture");
            fixture.Git("add", "--", "release-receipts/tracked.json");
            fixture.Commit();
            fixture.Request.ExpectedSourceRevision = fixture.Git("rev-parse", "HEAD");
        }
        fixture.Request.ReceiptPath = path;
        var original = File.ReadAllBytes(path);
        var exception = Assert.Throws<InvalidOperationException>(() =>
            new PowerForgeReleaseService(new NullLogger()).ExecuteGuarded(fixture.Request));
        Assert.Contains(dedicatedDirectory ? "tracked repository file" : "dedicated release-receipts", exception.Message, StringComparison.Ordinal);
        Assert.Equal(original, File.ReadAllBytes(path));
    }

    [Fact]
    public void EvidencePathsAreUniqueForIndependentRuns()
    {
        using var fixture = new Fixture();
        fixture.Request.ReceiptPath = null;
        var service = new PowerForgeReleaseService(new NullLogger());
        var first = fixture.Execute(service);
        var second = fixture.Execute(service);
        Assert.True(first.Success, first.ErrorMessage);
        Assert.True(second.Success, second.ErrorMessage);
        Assert.NotEqual(first.EffectiveConfigPath, second.EffectiveConfigPath);
        Assert.NotEqual(first.ReceiptPath, second.ReceiptPath);
        Assert.True(File.Exists(first.EffectiveConfigPath));
        Assert.True(File.Exists(second.EffectiveConfigPath));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DefaultModuleConfigAndManifestUseTheSameSourcePathsAndMustBeTracked(bool ignoreConfig)
    {
        using var fixture = new Fixture();
        var configPath = fixture.Request.ConfigPath;
        var release = JsonNode.Parse(File.ReadAllText(configPath))!;
        release["Module"] = new JsonObject();
        File.WriteAllText(configPath, release.ToJsonString());
        var defaultConfig = Path.Combine(fixture.Source.FullName, "powerforge.json");
        File.WriteAllText(defaultConfig, """
            {"Build":{"Name":"Fixture","SourcePath":"recipes/Payload","Version":"1.2.X"},"Install":{"Enabled":false},"Segments":[{"Type":"GalleryNuget","Configuration":{"Destination":"PowerShellGallery","Tool":"ManagedModule","Enabled":true}}]}
            """);
        if (ignoreConfig)
            File.WriteAllText(Path.Combine(fixture.Source.FullName, ".gitignore"), "powerforge.json\n");
        fixture.Git("add", "--", ".");
        fixture.Commit();
        fixture.Request.ExpectedSourceRevision = fixture.Git("rev-parse", "HEAD");
        if (ignoreConfig)
        {
            var exception = Assert.Throws<InvalidOperationException>(() => fixture.Execute());
            Assert.Contains("does not resolve to a file in revision", exception.Message);
            Assert.Contains("powerforge.json", exception.Message);
            Assert.False(File.Exists(fixture.Request.ReceiptPath));
            return;
        }

        var result = fixture.Execute();
        Assert.True(result.Success, result.ErrorMessage);
        var effective = PowerForgeReleaseService.LoadConfiguration(result.EffectiveConfigPath!);
        Assert.Equal(defaultConfig, effective.Module!.ConfigPath);
        Assert.Equal(Path.Combine(fixture.Source.FullName, "recipes", "Payload", "Fixture.psd1"), effective.Module.ManifestPath);
    }

    [Fact]
    public void PublishRequiresExactConfirmationBeforeSigningOrRegistryAccess()
    {
        using var fixture = new Fixture();
        fixture.Request.Operation = PowerForgeGuardedReleaseOperation.Publish;
        var result = fixture.Execute();

        Assert.False(result.Success);
        Assert.Contains($"publish:1.2.3:{fixture.Revision}", result.ErrorMessage);
    }

    [Fact]
    public void TerminalPackageLaneFailureRetainsItsResultInTheAuthorizedReceipt()
    {
        using var fixture = new Fixture();
        var calls = 0;
        var service = new PowerForgeReleaseService(new NullLogger(),
            (_, _, _) => calls++ == 0 ? new ProjectBuildHostExecutionResult
            {
                Success = true,
                Result = new ProjectBuildResult
                {
                    Release = new DotNetRepositoryReleaseResult
                    {
                        Projects = { new DotNetRepositoryProjectResult
                        {
                            CsprojPath = Path.Combine(fixture.Source.FullName, "packages", "nested", "Fixture.Package.csproj"),
                            PackageId = "Fixture.Package", IsPackable = true
                        } }
                    }
                }
            } : new ProjectBuildHostExecutionResult
            {
                ErrorMessage = "synthetic package lane failure",
                Result = new ProjectBuildResult
                {
                    Release = new DotNetRepositoryReleaseResult { PublishedPackages = { "original-signed.nupkg" } }
                }
            },
            (_, _, _) => throw new InvalidOperationException("The tool lane must not run."),
            _ => throw new InvalidOperationException("The tool lane must not run."),
            _ => throw new InvalidOperationException("The GitHub lane must not run."));
        var result = fixture.Execute(service);
        Assert.False(result.Success);
        using var receipt = JsonDocument.Parse(File.ReadAllText(result.ReceiptPath!));
        Assert.Equal("synthetic package lane failure", receipt.RootElement.GetProperty("ErrorMessage").GetString());
        Assert.Equal("original-signed.nupkg", receipt.RootElement.GetProperty("Packages").GetProperty("Result")
            .GetProperty("Release").GetProperty("PublishedPackages")[0].GetString());
    }

    [Fact]
    public void CancellingAnInCheckoutRunPreservesItsPriorReceipt()
    {
        using var fixture = new Fixture();
        using var cancellation = new CancellationTokenSource();
        fixture.Request.CancellationToken = cancellation.Token;
        fixture.Request.ReceiptPath = Path.Combine(fixture.Source.CreateSubdirectory("release-receipts").FullName, "receipt.json");
        File.WriteAllText(fixture.Request.ReceiptPath, "prior release receipt");
        var service = new PowerForgeReleaseService(new NullLogger(),
            (request, _, _) =>
            {
                cancellation.Cancel();
                request.CancellationToken.ThrowIfCancellationRequested();
                throw new InvalidOperationException("The package request did not receive cancellation.");
            },
            (_, _, _) => throw new InvalidOperationException("The tool lane must not run."),
            _ => throw new InvalidOperationException("The tool lane must not run."),
            _ => throw new InvalidOperationException("The GitHub lane must not run."));

        Assert.ThrowsAny<OperationCanceledException>(() => fixture.Execute(service));
        Assert.Equal("prior release receipt", File.ReadAllText(fixture.Request.ReceiptPath));
    }

    [Fact]
    public void FailedManifestPreparationLeavesProjectVersionsAndConcurrentEditsIntact()
    {
        using var fixture = new Fixture();
        fixture.Request.Operation = PowerForgeGuardedReleaseOperation.PrepareMetadata;
        var project = Path.Combine(fixture.Source.FullName, "packages", "nested", "Fixture.Package.csproj");
        var manifest = Path.Combine(fixture.Source.FullName, "recipes", "Payload", "Fixture.psd1");
        File.WriteAllText(project, File.ReadAllText(project).Replace("1.2.3", "1.2.2"));
        File.WriteAllText(manifest, File.ReadAllText(manifest).Replace("1.2.3", "1.2.2"));
        fixture.Git("add", "--", ".");
        fixture.Commit();
        fixture.Request.ExpectedSourceRevision = fixture.Git("rev-parse", "HEAD");
        var oldProject = File.ReadAllText(project);
        var editedManifest = File.ReadAllText(manifest) + Environment.NewLine + "# Concurrent edit";
        var result = new PowerForgeReleaseService(new NullLogger()).ExecuteGuarded(fixture.Request, preparation =>
        {
            Assert.Equal(oldProject, File.ReadAllText(project));
            Assert.NotEqual(manifest, preparation.PreparedManifestPath);
            File.WriteAllText(manifest, editedManifest);
            throw new InvalidOperationException("synthetic manifest failure");
        });

        Assert.False(result.Success);
        Assert.Equal("synthetic manifest failure", result.ErrorMessage);
        Assert.Equal(oldProject, File.ReadAllText(project));
        Assert.Equal(editedManifest, File.ReadAllText(manifest));
    }

    [Fact]
    public void GuardedModulePlanningRejectsAWorkingConfigGitStatusCannotSee()
    {
        using var fixture = new Fixture();
        const string relativePath = "recipes/powershell.json";
        fixture.Git("update-index", "--assume-unchanged", "--", relativePath);
        File.AppendAllText(Path.Combine(fixture.Source.FullName, relativePath), Environment.NewLine + " ");
        // The extra whitespace changes the captured bytes without invalidating the JSON.
        Assert.Empty(fixture.Git("status", "--porcelain"));

        var result = fixture.Execute();
        Assert.False(result.Success);
        Assert.Contains("Module configuration differs from the authorized release input", result.ErrorMessage);
    }

    [Fact]
    public void SharedToolVerificationAllowsOnlyTheValidatedPriorReceipt()
    {
        using var fixture = new Fixture();
        var directory = fixture.Source.CreateSubdirectory("release-receipts");
        var receipt = Path.Combine(directory.FullName, "receipt.json");
        File.WriteAllText(receipt, "prior");
        Assert.Equal(fixture.Revision, PowerForgeReleaseService.VerifySharedReleaseSourceCommit(
            fixture.Source.FullName, fixture.Revision, guardedReceiptPath: receipt));
        File.WriteAllText(Path.Combine(directory.FullName, "unrelated.json"), "unrelated");
        var logger = new BufferedLogger();
        Assert.Equal(fixture.Revision, PowerForgeReleaseService.VerifySharedReleaseSourceCommit(
            fixture.Source.FullName, fixture.Revision, guardedReceiptPath: receipt, logger: logger));
        var warning = Assert.Single(logger.Entries, entry => entry.Level == "warn").Message;
        Assert.Contains("unrelated.json", warning, StringComparison.Ordinal);
        Assert.DoesNotContain("receipt.json", warning, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void GuardedToolPlansPreserveRawConfigurationBytesWithOrWithoutABom(bool bom)
    {
        using var fixture = new Fixture();
        var directory = Path.GetDirectoryName(fixture.Request.ConfigPath)!;
        var tools = Path.Combine(directory, "publish.json");
        File.WriteAllText(tools, """
            {
              "DotNet": { "ProjectRoot": ".." },
              "Targets": [{
                "Name": "Fixture",
                "ProjectPath": "packages/nested/Fixture.Package.csproj",
                "Publish": { "Framework": "net8.0", "Runtimes": ["win-x64"] }
              }]
            }
            """, new System.Text.UTF8Encoding(bom));
        var config = JsonNode.Parse(File.ReadAllText(fixture.Request.ConfigPath))!;
        config["Tools"] = new JsonObject { ["DotNetPublishConfigPath"] = "publish.json" };
        config["GitHub"]!["Owner"] = "fixture-owner";
        config["GitHub"]!["Repository"] = "fixture-repository";
        File.WriteAllText(fixture.Request.ConfigPath, config.ToJsonString());
        fixture.Git("add", "--", ".");
        fixture.Commit();
        fixture.Request.ExpectedSourceRevision = fixture.Git("rev-parse", "HEAD");

        var result = fixture.Execute();
        Assert.True(result.Success, result.ErrorMessage);
        var staged = Assert.Single(Directory.GetFiles(Path.GetDirectoryName(result.EffectiveConfigPath!)!, ".release.dotnetpublish.*.json"));
        Assert.Equal(File.ReadAllBytes(tools), File.ReadAllBytes(staged));
    }

    private sealed class Fixture : IDisposable
    {
        private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("powerforge-guarded-");
        private readonly List<PowerForgeGuardedReleaseResult> _results = new();
        public DirectoryInfo Source { get; }
        public PowerForgeGuardedReleaseRequest Request { get; }
        public string Revision { get; }

        public Fixture()
        {
            Source = _root.CreateSubdirectory("consumer");
            var build = Source.CreateSubdirectory("release");
            var recipes = Source.CreateSubdirectory("recipes");
            var payload = recipes.CreateSubdirectory("Payload");
            var projects = Source.CreateSubdirectory("packages").CreateSubdirectory("nested");
            File.WriteAllText(Path.Combine(payload.FullName, "Fixture.psd1"), """
                @{
                    RootModule = 'Fixture.psm1'
                    ModuleVersion = '1.2.3'
                    GUID = '36bdcc15-a382-4cca-9fa3-e2f039d34ab5'
                }
                """);
            File.WriteAllText(Path.Combine(payload.FullName, "Fixture.psm1"), "function Get-Fixture { 'fixture' }");
            File.WriteAllText(Path.Combine(recipes.FullName, "powershell.json"), """
                {"Build":{"Name":"Fixture","SourcePath":"Payload","Version":"1.2.X"},"Install":{"Enabled":false},"Segments":[{"Type":"GalleryNuget","Configuration":{"Destination":"PowerShellGallery","Tool":"ManagedModule","Enabled":true}}]}
                """);
            File.WriteAllText(Path.Combine(projects.FullName, "Fixture.Package.csproj"), """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net8.0</TargetFramework>
                    <VersionPrefix>1.2.3</VersionPrefix>
                    <PackageId>Fixture.Package</PackageId>
                  </PropertyGroup>
                </Project>
                """);
            var config = Path.Combine(build.FullName, "release.json");
            File.WriteAllText(config, """
                {
                  "Module": { "RepositoryRoot": "../recipes", "ConfigPath": "powershell.json",
                              "ManifestPath": "Payload/Fixture.psd1", "ModuleName": "Fixture" },
                  "Packages": { "RootPath": "../packages", "ExpectedVersionMapAsInclude": true,
                    "VersionTracks": { "Current": { "AnchorProject": "Fixture.Package", "ExpectedVersion": "1.2.X" } } },
                  "GitHub": { "Publish": true, "Owner": "fixture-owner", "Repository": "fixture-repository", "TokenFilePath": "../synthetic-token.txt" }
                }
                """);
            Git("init", "--quiet");
            Git("config", "core.autocrlf", "false");
            Git("add", "--", ".");
            Commit();
            Revision = Git("rev-parse", "HEAD");
            Request = new PowerForgeGuardedReleaseRequest
            {
                Version = "1.2.3",
                ConfigPath = config,
                ExpectedSourceRevision = Revision,
                ReceiptPath = Path.Combine(_root.FullName, "receipt.json"),
                Operation = PowerForgeGuardedReleaseOperation.Plan
            };
        }

        public void Commit() => Git("-c", "user.name=PowerForge Test", "-c", "user.email=fixture@example.invalid",
            "-c", "commit.gpgsign=false", "commit", "--quiet", "-m", "Fixture");

        public string Git(params string[] args)
        {
            var result = new ProcessRunner().RunAsync(new ProcessRunRequest(
                "git", Source.FullName, args, TimeSpan.FromSeconds(15))).GetAwaiter().GetResult();
            Assert.True(result.ExitCode == 0, result.StdErr);
            return result.StdOut.Trim();
        }

        public PowerForgeGuardedReleaseResult Execute(PowerForgeReleaseService? service = null)
        {
            var result = (service ?? new PowerForgeReleaseService(new NullLogger())).ExecuteGuarded(Request);
            _results.Add(result);
            return result;
        }

        public void Dispose()
        {
            foreach (var result in _results)
            {
                if (result.ReceiptPath is not null && File.Exists(result.ReceiptPath))
                    File.Delete(result.ReceiptPath);
                var evidence = result.EffectiveConfigPath is null ? null : Path.GetDirectoryName(result.EffectiveConfigPath);
                if (evidence is not null && Directory.Exists(evidence))
                    Directory.Delete(evidence, recursive: true);
            }
            foreach (var file in _root.EnumerateFiles("*", SearchOption.AllDirectories))
                file.IsReadOnly = false;
            _root.Delete(recursive: true);
        }
    }
}
