using System.Text;
using System.Text.Json;
using PowerForge.Web;
using PowerForge.Web.Cli;

namespace PowerForge.Tests;

public sealed class WebLlmsPublicationCatalogTests
{
    [Fact]
    public void VerifiedCatalog_MultiPackageMarkdownPassesFinalArtifactAudit()
    {
        using var fixture = new PublicationFixture();
        var firstProject = fixture.WriteProject("Published.First");
        var secondProject = fixture.WriteProject("Published.Second");
        var catalog = fixture.WriteCatalog("Evotec", ["Published.First", "Published.Second"]);

        var result = WebLlmsGenerator.Generate(new WebLlmsOptions
        {
            SiteRoot = fixture.Root,
            PackageFiles = [firstProject, secondProject],
            InstallCommandPolicy = WebLlmsInstallCommandPolicy.VerifiedCatalog,
            PublicationCatalogPath = catalog,
            NuGetOwner = "Evotec"
        });

        Assert.Equal(2, result.InstallCommandCount);
        var llmsText = File.ReadAllText(result.LlmsTxtPath);
        Assert.Contains("`dotnet add package Published.First --version 1.2.3` — source version `1.2.3`", llmsText, StringComparison.Ordinal);

        using var scanner = new WebAgentContentSecurityScanner();
        var scan = scanner.Scan(new WebAgentContentSecurityOptions
        {
            SiteRoot = fixture.Root,
            Files = ["llms.txt", "llms-full.txt", "llms.json"],
            PublicationCatalogPath = catalog,
            NuGetOwner = "Evotec",
            RequireOwnerVerification = ["nuget:*"]
        });
        Assert.True(scan.Success, string.Join(" | ", scan.Findings.Select(static finding => finding.Message)));
        Assert.Equal(2, scan.VerifiedPackageCount);
    }

    [Fact]
    public void VerifiedCatalog_AcceptsUtf8BomFromExistingCatalogs()
    {
        using var fixture = new PublicationFixture();
        var project = fixture.WriteProject("Published.Package");
        var catalog = fixture.WriteCatalog("Evotec", ["Published.Package"]);
        File.WriteAllText(catalog, File.ReadAllText(catalog), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

        var result = WebLlmsGenerator.Generate(new WebLlmsOptions
        {
            SiteRoot = fixture.Root,
            ProjectFile = project,
            InstallCommandPolicy = WebLlmsInstallCommandPolicy.VerifiedCatalog,
            PublicationCatalogPath = catalog,
            NuGetOwner = "Evotec"
        });

        Assert.Equal(1, result.InstallCommandCount);
    }

    [Fact]
    public void VerifiedCatalog_EmitsNuGetCommandForPackageOwnedByExpectedProfile()
    {
        using var fixture = new PublicationFixture();
        var project = fixture.WriteProject("Published.Package");
        var catalog = fixture.WriteCatalog("Evotec", ["Published.Package"]);

        var result = WebLlmsGenerator.Generate(new WebLlmsOptions
        {
            SiteRoot = fixture.Root,
            ProjectFile = project,
            InstallCommandPolicy = WebLlmsInstallCommandPolicy.VerifiedCatalog,
            PublicationCatalogPath = catalog,
            NuGetOwner = "Evotec",
            PublicationCatalogMaxAgeHours = 24
        });

        Assert.Equal(1, result.InstallCommandCount);
        Assert.Contains("dotnet add package Published.Package --version 1.2.3", File.ReadAllText(result.LlmsTxtPath), StringComparison.Ordinal);

        using var scanner = new WebAgentContentSecurityScanner();
        var scan = scanner.Scan(new WebAgentContentSecurityOptions
        {
            SiteRoot = fixture.Root,
            Files = new[] { "llms.txt", "llms-full.txt", "llms.json" },
            PublicationCatalogPath = catalog,
            NuGetOwner = "Evotec",
            RequireOwnerVerification = new[] { "nuget:*" }
        });
        Assert.True(scan.Success, string.Join(" | ", scan.Findings.Select(static finding => finding.Message)));
    }

    [Fact]
    public void VerifiedCatalog_OmitsNuGetCommandWhenPackageIsNotPublishedByExpectedProfile()
    {
        using var fixture = new PublicationFixture();
        var project = fixture.WriteProject("Future.Package");
        var catalog = fixture.WriteCatalog("Evotec", ["Different.Package"]);

        var result = WebLlmsGenerator.Generate(new WebLlmsOptions
        {
            SiteRoot = fixture.Root,
            ProjectFile = project,
            InstallCommandPolicy = WebLlmsInstallCommandPolicy.VerifiedCatalog,
            PublicationCatalogPath = catalog,
            NuGetOwner = "Evotec"
        });

        Assert.Equal(0, result.InstallCommandCount);
        var llmsTxt = File.ReadAllText(result.LlmsTxtPath);
        var llmsJson = File.ReadAllText(result.LlmsJsonPath);
        var llmsFull = File.ReadAllText(result.LlmsFullPath);
        Assert.Contains("- Package: Future.Package", llmsTxt, StringComparison.Ordinal);
        Assert.DoesNotContain("## Install", llmsTxt, StringComparison.Ordinal);
        Assert.DoesNotContain("\"install\"", llmsJson, StringComparison.Ordinal);
        Assert.DoesNotContain("## Installation", llmsFull, StringComparison.Ordinal);
    }

    [Fact]
    public void VerifiedCatalog_RejectsCatalogFromUnexpectedOwner()
    {
        using var fixture = new PublicationFixture();
        var project = fixture.WriteProject("Published.Package");
        var catalog = fixture.WriteCatalog("SomeoneElse", ["Published.Package"]);

        var exception = Assert.Throws<InvalidDataException>(() => WebLlmsGenerator.Generate(new WebLlmsOptions
        {
            SiteRoot = fixture.Root,
            ProjectFile = project,
            InstallCommandPolicy = WebLlmsInstallCommandPolicy.VerifiedCatalog,
            PublicationCatalogPath = catalog,
            NuGetOwner = "Evotec"
        }));

        Assert.Contains("does not match expected owner 'Evotec'", exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("1.2.2")]
    [InlineData("1.2.4")]
    public void VerifiedCatalog_ReportsSourceAndCatalogVersionMismatch(string catalogVersion)
    {
        using var fixture = new PublicationFixture();
        var project = fixture.WriteProject("Future.Package");
        var catalog = fixture.WriteCatalog("Evotec", ["Future.Package"], packageVersion: catalogVersion);

        var result = WebLlmsGenerator.Generate(new WebLlmsOptions
        {
            SiteRoot = fixture.Root,
            ProjectFile = project,
            InstallCommandPolicy = WebLlmsInstallCommandPolicy.VerifiedCatalog,
            PublicationCatalogPath = catalog,
            NuGetOwner = "Evotec"
        });

        Assert.Equal(0, result.InstallCommandCount);
        Assert.DoesNotContain("## Install", File.ReadAllText(result.LlmsTxtPath), StringComparison.Ordinal);
        var warning = Assert.Single(result.Warnings);
        Assert.Contains("nuget:Future.Package", warning);
        Assert.Contains("source version '1.2.3'", warning);
        Assert.Contains("catalog version '" + catalogVersion + "'", warning);
    }

    [Fact]
    public void VerifiedCatalog_OmitsCommandWhenTheSourceVersionIsUnknown()
    {
        using var fixture = new PublicationFixture();
        var project = fixture.WriteFile(
            "Unknown.csproj",
            "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><PackageId>Unknown.Package</PackageId></PropertyGroup></Project>");
        var catalog = fixture.WriteCatalog("Evotec", ["Unknown.Package"]);

        var result = WebLlmsGenerator.Generate(new WebLlmsOptions
        {
            SiteRoot = fixture.Root,
            ProjectFile = project,
            InstallCommandPolicy = WebLlmsInstallCommandPolicy.VerifiedCatalog,
            PublicationCatalogPath = catalog,
            NuGetOwner = "Evotec"
        });

        Assert.Equal("unknown", result.Version);
        Assert.Equal(0, result.InstallCommandCount);
        Assert.DoesNotContain("## Install", File.ReadAllText(result.LlmsTxtPath), StringComparison.Ordinal);
    }

    [Fact]
    public void VerifiedCatalog_RejectsStalePublicationProof()
    {
        using var fixture = new PublicationFixture();
        var project = fixture.WriteProject("Published.Package");
        var catalog = fixture.WriteCatalog("Evotec", ["Published.Package"], DateTimeOffset.UtcNow.AddDays(-3));

        var exception = Assert.Throws<InvalidDataException>(() => WebLlmsGenerator.Generate(new WebLlmsOptions
        {
            SiteRoot = fixture.Root,
            ProjectFile = project,
            InstallCommandPolicy = WebLlmsInstallCommandPolicy.VerifiedCatalog,
            PublicationCatalogPath = catalog,
            NuGetOwner = "Evotec",
            PublicationCatalogMaxAgeHours = 24
        }));

        Assert.Contains("outside the accepted 24-hour age window", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void VerifiedCatalog_RejectsPreservedNuGetRegistryData()
    {
        using var fixture = new PublicationFixture();
        var project = fixture.WriteProject("Published.Package");
        var catalog = fixture.WriteCatalog(
            "Evotec",
            ["Published.Package"],
            warnings: ["Preserved existing NuGet stats after upstream fetch warnings returned empty data."]);

        var exception = Assert.Throws<InvalidDataException>(() => WebLlmsGenerator.Generate(new WebLlmsOptions
        {
            SiteRoot = fixture.Root,
            ProjectFile = project,
            InstallCommandPolicy = WebLlmsInstallCommandPolicy.VerifiedCatalog,
            PublicationCatalogPath = catalog,
            NuGetOwner = "Evotec"
        }));

        Assert.Contains("preserved stale NuGet data", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void VerifiedCatalog_RejectsPreservedPowerShellGalleryRegistryData()
    {
        using var fixture = new PublicationFixture();
        var module = fixture.WriteModule("PublishedModule");
        var catalog = fixture.WriteCatalog(
            "Evotec",
            [],
            powerShellGalleryOwner: "Przemyslaw.Klys",
            powerShellModules: ["PublishedModule"],
            warnings: ["Preserved existing PowerShell Gallery stats after upstream fetch warnings returned empty data."]);

        var exception = Assert.Throws<InvalidDataException>(() => WebLlmsGenerator.Generate(new WebLlmsOptions
        {
            SiteRoot = fixture.Root,
            ProjectFile = module,
            InstallCommandPolicy = WebLlmsInstallCommandPolicy.VerifiedCatalog,
            PublicationCatalogPath = catalog,
            PowerShellGalleryOwner = "Przemyslaw.Klys"
        }));

        Assert.Contains("preserved stale PowerShell Gallery data", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void VerifiedCatalog_RejectsNegativeMaximumCatalogAge()
    {
        using var fixture = new PublicationFixture();

        var exception = Assert.Throws<ArgumentOutOfRangeException>(() => WebLlmsGenerator.Generate(new WebLlmsOptions
        {
            SiteRoot = fixture.Root,
            InstallCommandPolicy = WebLlmsInstallCommandPolicy.VerifiedCatalog,
            PublicationCatalogMaxAgeHours = -1
        }));

        Assert.Equal("PublicationCatalogMaxAgeHours", exception.ParamName);
    }

    [Fact]
    public void VerifiedCatalog_UsesPowerShellGalleryOwnerForModuleCommands()
    {
        using var fixture = new PublicationFixture();
        var module = fixture.WriteModule("PublishedModule");
        var catalog = fixture.WriteCatalog(
            "Evotec",
            [],
            powerShellGalleryOwner: "Przemyslaw.Klys",
            powerShellModules: ["PublishedModule"]);

        var result = WebLlmsGenerator.Generate(new WebLlmsOptions
        {
            SiteRoot = fixture.Root,
            ProjectFile = module,
            InstallCommandPolicy = WebLlmsInstallCommandPolicy.VerifiedCatalog,
            PublicationCatalogPath = catalog,
            PowerShellGalleryOwner = "Przemyslaw.Klys"
        });

        Assert.Equal(1, result.InstallCommandCount);
        Assert.Contains("Install-Module PublishedModule -RequiredVersion 1.2.3", File.ReadAllText(result.LlmsTxtPath), StringComparison.Ordinal);

        using var scanner = new WebAgentContentSecurityScanner();
        var scan = scanner.Scan(new WebAgentContentSecurityOptions
        {
            SiteRoot = fixture.Root,
            Files = ["llms.txt", "llms-full.txt", "llms.json"],
            PublicationCatalogPath = catalog,
            PowerShellGalleryOwner = "Przemyslaw.Klys",
            RequireOwnerVerification = ["powershellgallery:*"]
        });
        Assert.True(scan.Success, string.Join(" | ", scan.Findings.Select(static finding => finding.Message)));
    }

    [Theory]
    [InlineData("Published.Package", false)]
    [InlineData("PublishedModule", true)]
    public void VerifiedCatalog_OmitsCommandsWhoseVersionsCannotPassTheFinalArtifactAudit(
        string packageId,
        bool isPowerShellModule)
    {
        using var fixture = new PublicationFixture();
        var projectFile = isPowerShellModule
            ? fixture.WriteFile(packageId + ".psd1", $"@{{ RootModule = '{packageId}.psm1'; ModuleVersion = '1.2' }}")
            : fixture.WriteFile(packageId + ".csproj",
                $"<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><PackageId>{packageId}</PackageId><Version>1.2</Version></PropertyGroup></Project>");
        var catalog = fixture.WriteCatalog(
            "Evotec",
            isPowerShellModule ? [] : [packageId],
            powerShellGalleryOwner: isPowerShellModule ? "Przemyslaw.Klys" : null,
            powerShellModules: isPowerShellModule ? [packageId] : null,
            packageVersion: "1.2");

        var result = WebLlmsGenerator.Generate(new WebLlmsOptions
        {
            SiteRoot = fixture.Root,
            ProjectFile = projectFile,
            InstallCommandPolicy = WebLlmsInstallCommandPolicy.VerifiedCatalog,
            PublicationCatalogPath = catalog,
            NuGetOwner = "Evotec",
            PowerShellGalleryOwner = "Przemyslaw.Klys"
        });

        Assert.Equal(0, result.InstallCommandCount);
        Assert.Contains("not an exact", Assert.Single(result.Warnings));
        Assert.DoesNotContain("## Install", File.ReadAllText(result.LlmsTxtPath), StringComparison.Ordinal);
        Assert.DoesNotContain("## Installation", File.ReadAllText(result.LlmsFullPath), StringComparison.Ordinal);
        Assert.DoesNotContain("\"install\"", File.ReadAllText(result.LlmsJsonPath), StringComparison.Ordinal);
    }

    [Fact]
    public void VerifiedCatalog_AddsAllowPrereleaseForPowerShellModulePrerelease()
    {
        using var fixture = new PublicationFixture();
        var module = fixture.WriteFile(
            "PreviewModule.psd1",
            "@{ RootModule = 'PreviewModule.psm1'; ModuleVersion = '1.2.3'; PrivateData = @{ PSData = @{ Prerelease = 'beta1' } } }");
        var catalog = fixture.WriteCatalog(
            "Evotec",
            [],
            powerShellGalleryOwner: "Przemyslaw.Klys",
            powerShellModules: ["PreviewModule"],
            packageVersion: "1.2.3-beta1");

        var result = WebLlmsGenerator.Generate(new WebLlmsOptions
        {
            SiteRoot = fixture.Root,
            ProjectFile = module,
            InstallCommandPolicy = WebLlmsInstallCommandPolicy.VerifiedCatalog,
            PublicationCatalogPath = catalog,
            PowerShellGalleryOwner = "Przemyslaw.Klys"
        });

        Assert.Equal(1, result.InstallCommandCount);
        var expected = "Install-Module PreviewModule -RequiredVersion 1.2.3-beta1 -AllowPrerelease";
        Assert.Contains(expected, File.ReadAllText(result.LlmsTxtPath), StringComparison.Ordinal);
        Assert.Contains(expected, File.ReadAllText(result.LlmsJsonPath), StringComparison.Ordinal);
    }

    [Fact]
    public void VerifiedCatalog_PreservesNuGetAndPowerShellPackagesWithTheSameIdentifier()
    {
        using var fixture = new PublicationFixture();
        var project = fixture.WriteProject("Shared.Package");
        var module = fixture.WriteModule("Shared.Package");
        var catalog = fixture.WriteCatalog(
            "Evotec",
            ["Shared.Package"],
            powerShellGalleryOwner: "Przemyslaw.Klys",
            powerShellModules: ["Shared.Package"]);

        var result = WebLlmsGenerator.Generate(new WebLlmsOptions
        {
            SiteRoot = fixture.Root,
            PackageFiles = [project, module],
            InstallCommandPolicy = WebLlmsInstallCommandPolicy.VerifiedCatalog,
            PublicationCatalogPath = catalog,
            NuGetOwner = "Evotec",
            PowerShellGalleryOwner = "Przemyslaw.Klys"
        });

        Assert.Equal(2, result.PackageCount);
        Assert.Equal(2, result.InstallCommandCount);
        var llmsTxt = File.ReadAllText(result.LlmsTxtPath);
        var llmsJson = File.ReadAllText(result.LlmsJsonPath);
        Assert.Contains("dotnet add package Shared.Package --version 1.2.3", llmsTxt, StringComparison.Ordinal);
        Assert.Contains("Install-Module Shared.Package -RequiredVersion 1.2.3", llmsTxt, StringComparison.Ordinal);
        Assert.Contains("\"source\": \"nuget\"", llmsJson, StringComparison.Ordinal);
        Assert.Contains("\"source\": \"powerShellGallery\"", llmsJson, StringComparison.Ordinal);
    }

    [Fact]
    public void VerifiedCatalog_OmitsInstallSectionsWhenNoPackageInAMultiChannelSuiteIsCurrent()
    {
        using var fixture = new PublicationFixture();
        var project = fixture.WriteProject("Shared.Package");
        var module = fixture.WriteModule("Shared.Package");
        var catalog = fixture.WriteCatalog(
            "Evotec",
            ["Shared.Package"],
            powerShellGalleryOwner: "Przemyslaw.Klys",
            powerShellModules: ["Shared.Package"],
            packageVersion: "1.2.2");

        var result = WebLlmsGenerator.Generate(new WebLlmsOptions
        {
            SiteRoot = fixture.Root,
            PackageFiles = [project, module],
            InstallCommandPolicy = WebLlmsInstallCommandPolicy.VerifiedCatalog,
            PublicationCatalogPath = catalog,
            NuGetOwner = "Evotec",
            PowerShellGalleryOwner = "Przemyslaw.Klys"
        });

        Assert.Equal(2, result.PackageCount);
        Assert.Contains(result.Warnings, warning => warning.Contains("nuget:Shared.Package", StringComparison.Ordinal));
        Assert.Contains(result.Warnings, warning => warning.Contains("powershellgallery:Shared.Package", StringComparison.Ordinal));
        Assert.Equal(0, result.InstallCommandCount);
        Assert.DoesNotContain("## Install", File.ReadAllText(result.LlmsTxtPath), StringComparison.Ordinal);
        Assert.DoesNotContain("## Installation", File.ReadAllText(result.LlmsFullPath), StringComparison.Ordinal);
        Assert.DoesNotContain("\"install\"", File.ReadAllText(result.LlmsJsonPath), StringComparison.Ordinal);
    }

    [Fact]
    public void VerifiedCatalog_ReportsMissingModuleOwnerEvenWhenVersionsMatch()
    {
        using var fixture = new PublicationFixture();
        var module = fixture.WriteModule("PublishedModule");
        var catalog = fixture.WriteCatalog("Evotec", [], powerShellGalleryOwner: "Przemyslaw.Klys", powerShellModules: ["PublishedModule"]);
        var payload = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(catalog))!;
        payload["powerShellGallery"]!["modules"]![0]!["owners"] = "Other.Publisher";
        File.WriteAllText(catalog, payload.ToJsonString());
        var result = WebLlmsGenerator.Generate(new WebLlmsOptions
        {
            SiteRoot = fixture.Root, ProjectFile = module,
            InstallCommandPolicy = WebLlmsInstallCommandPolicy.VerifiedCatalog,
            PublicationCatalogPath = catalog, PowerShellGalleryOwner = "Przemyslaw.Klys"
        });
        Assert.Equal(0, result.InstallCommandCount);
        var warning = Assert.Single(result.Warnings);
        Assert.Contains("powershellgallery:PublishedModule", warning);
        Assert.Contains("does not list expected owner 'Przemyslaw.Klys'", warning);
        Assert.DoesNotContain("Supply an exact source version", warning);
    }

    [Fact]
    public void NonePolicy_OmitsDeclaredInstallationCommandsWithoutARegistryCatalog()
    {
        using var fixture = new PublicationFixture();
        var project = fixture.WriteProject("Internal.Package");

        var result = WebLlmsGenerator.Generate(new WebLlmsOptions
        {
            SiteRoot = fixture.Root,
            ProjectFile = project,
            InstallCommandPolicy = WebLlmsInstallCommandPolicy.None
        });

        Assert.Equal(0, result.InstallCommandCount);
        Assert.DoesNotContain("## Install", File.ReadAllText(result.LlmsTxtPath), StringComparison.Ordinal);
    }

    [Fact]
    public void NonePolicy_DoesNotRequireConditionalToolMetadata()
    {
        using var fixture = new PublicationFixture();
        var project = fixture.WriteFile(
            "ConditionalTool.csproj",
            "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><PackageId>Conditional.Tool</PackageId><Version>1.2.3</Version><PackAsTool Condition=\"'$(Configuration)' == 'Release'\">true</PackAsTool></PropertyGroup></Project>");
        var quickstart = fixture.WriteFile("quickstart.txt", "Conditional.Tool --help");

        var result = WebLlmsGenerator.Generate(new WebLlmsOptions
        {
            SiteRoot = fixture.Root,
            ProjectFile = project,
            QuickstartPath = quickstart,
            InstallCommandPolicy = WebLlmsInstallCommandPolicy.None
        });

        Assert.Equal(0, result.InstallCommandCount);
        Assert.DoesNotContain("## Install", File.ReadAllText(result.LlmsTxtPath), StringComparison.Ordinal);
    }

    [Fact]
    public void NonePolicy_DoesNotRequireConditionalToolMetadataFromPackageFiles()
    {
        using var fixture = new PublicationFixture();
        var project = fixture.WriteFile(
            "ConditionalTool.csproj",
            "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><PackageId>Conditional.Tool</PackageId><Version>1.2.3</Version><PackAsTool Condition=\"'$(Configuration)' == 'Release'\">true</PackAsTool></PropertyGroup></Project>");

        var result = WebLlmsGenerator.Generate(new WebLlmsOptions
        {
            SiteRoot = fixture.Root,
            PackageFiles = [project],
            InstallCommandPolicy = WebLlmsInstallCommandPolicy.None
        });

        Assert.Equal(0, result.InstallCommandCount);
        Assert.DoesNotContain("## Install", File.ReadAllText(result.LlmsTxtPath), StringComparison.Ordinal);
    }

    [Fact]
    public void PackageMetadata_ResolvesImportsUsingStandardProjectDirectoryProperty()
    {
        using var fixture = new PublicationFixture();
        fixture.WriteFile(
            "package.props",
            "<Project><PropertyGroup><PackageId>Imported.Package</PackageId><Version>1.2.3</Version></PropertyGroup></Project>");
        var project = fixture.WriteFile(
            "Imported.csproj",
            "<Project Sdk=\"Microsoft.NET.Sdk\"><Import Project=\"$(MSBuildProjectDirectory)/package.props\" /></Project>");

        var result = WebLlmsGenerator.Generate(new WebLlmsOptions
        {
            SiteRoot = fixture.Root,
            ProjectFile = project
        });

        Assert.Equal("Imported.Package", result.PackageId);
        Assert.Equal("1.2.3", result.Version);
    }

    [Fact]
    public void PackageMetadata_ResolvesDirectoryBuildTargetsPathUsingStandardProjectDirectoryProperty()
    {
        using var fixture = new PublicationFixture();
        fixture.WriteFile(
            "package.targets",
            "<Project><PropertyGroup><PackageId>Targeted.Package</PackageId><Version>1.2.3</Version></PropertyGroup></Project>");
        var project = fixture.WriteFile(
            "Targeted.csproj",
            "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><DirectoryBuildTargetsPath>$(MSBuildProjectDirectory)/package.targets</DirectoryBuildTargetsPath></PropertyGroup></Project>");

        var result = WebLlmsGenerator.Generate(new WebLlmsOptions
        {
            SiteRoot = fixture.Root,
            ProjectFile = project
        });

        Assert.Equal("Targeted.Package", result.PackageId);
        Assert.Equal("1.2.3", result.Version);
    }

    [Fact]
    public void PackageMetadata_ResolvesProvableProjectNameConditions()
    {
        using var fixture = new PublicationFixture();
        fixture.WriteFile(
            "Directory.Build.props",
            "<Project><PropertyGroup Condition=\"'$(MSBuildProjectName)' == 'Different'\"><PackageId>Wrong.Package</PackageId></PropertyGroup><PropertyGroup Condition=\"'$(MSBuildProjectName)' == 'Conditional'\"><PackageId>Conditional.Package</PackageId></PropertyGroup></Project>");
        var project = fixture.WriteFile(
            "Conditional.csproj",
            "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><Version>1.2.3</Version></PropertyGroup></Project>");

        var result = WebLlmsGenerator.Generate(new WebLlmsOptions
        {
            SiteRoot = fixture.Root,
            ProjectFile = project
        });

        Assert.Equal("Conditional.Package", result.PackageId);
        Assert.Equal("1.2.3", result.Version);
    }

    [Theory]
    [InlineData("Suite", "2.5.0")]
    [InlineData("Suite.Reporting", "2.5.0")]
    [InlineData("Suite.Tests", "unknown")]
    [InlineData("Other", "unknown")]
    public void PackageMetadata_ResolvesSharedVersionForProjectsSelectedByName(string projectName, string expectedVersion)
    {
        using var fixture = new PublicationFixture();
        fixture.WriteFile(
            "Directory.Build.props",
            """
            <Project>
              <PropertyGroup>
                <SuiteVersion>2.5.0</SuiteVersion>
                <IsSuiteProject Condition="'$(IsSuiteProject)' == '' and ('$(MSBuildProjectName)' == 'Suite' or $(MSBuildProjectName.StartsWith('Suite.')))">true</IsSuiteProject>
                <IsSuiteProject Condition="'$(IsSuiteProject)' == 'true' and ($(MSBuildProjectName.EndsWith('.Tests')) or '$(MSBuildProjectName)' == 'Suite.Examples')">false</IsSuiteProject>
                <VersionPrefix Condition="'$(IsSuiteProject)' == 'true'">$(SuiteVersion)</VersionPrefix>
              </PropertyGroup>
            </Project>
            """);
        var project = fixture.WriteFile(projectName + ".csproj", "<Project Sdk=\"Microsoft.NET.Sdk\" />");

        var result = WebLlmsGenerator.Generate(new WebLlmsOptions
        {
            SiteRoot = fixture.Root,
            ProjectFile = project
        });

        Assert.Equal(projectName, result.PackageId);
        Assert.Equal(expectedVersion, result.Version);
    }

    [Theory]
    [InlineData("Directory.Build.props", "Configuration", "")]
    [InlineData("Directory.Build.props", "Edition", "<Import Project=\"$(ToolsPath)/tools.props\" />")]
    [InlineData("Directory.Build.props", "TargetFramework", "")]
    [InlineData("Directory.Build.props", "UsingMicrosoftNETSdk", "")]
    [InlineData("Directory.Build.targets", "Edition", "")]
    public void PackageMetadata_RejectsVersionThatDependsOnADefaultAnotherSourceCanSet(
        string fileName,
        string propertyName,
        string import)
    {
        using var fixture = new PublicationFixture();
        fixture.WriteFile(
            fileName,
            $"<Project>{import}<PropertyGroup><{propertyName} Condition=\"'$({propertyName})' == ''\">Debug</{propertyName}><Version Condition=\"'$({propertyName})' == 'Debug'\">1.2.3</Version></PropertyGroup></Project>");
        var project = fixture.WriteFile("Defaulted.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\" />");

        var exception = Assert.Throws<InvalidDataException>(() => WebLlmsGenerator.Generate(new WebLlmsOptions
        {
            SiteRoot = fixture.Root,
            ProjectFile = project
        }));

        Assert.Contains("Cannot resolve MSBuild property", exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("<Configuration>Debug</Configuration><First>$(Configuration)</First>")]
    [InlineData("<First>$(TargetFramework)</First>")]
    [InlineData("<First>$(Late)</First><Late>Debug</Late>")]
    [InlineData("<First Condition=\"'$(Configuration)' == 'Debug'\">Debug</First>")]
    public void PackageMetadata_RejectsVersionThatDependsOnACopyOfAnUnknownProperty(string assignments)
    {
        var exception = RejectVersion(
            "Directory.Build.props",
            $"<PropertyGroup>{assignments}<Second>$(First)</Second><First>Debug</First><Version Condition=\"'$(Second)' == 'Debug'\">1.2.3</Version></PropertyGroup>");

        Assert.Contains("Cannot resolve MSBuild property 'Version'", exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("<Import Project=\"$(ToolsPath)/tools.props\" />")]
    [InlineData("<Import Project=\"nested.props\" Condition=\"'$(ToolsPath)' != ''\" />")]
    public void PackageMetadata_RejectsVersionThatDependsOnAValueAnUnreadImportCanReplace(string import)
    {
        var exception = RejectVersion(
            "Directory.Build.targets",
            $"<PropertyGroup><Flavor>Debug</Flavor></PropertyGroup>{import}<PropertyGroup><PackageId>Sample</PackageId><PackageVersion Condition=\"'$(Flavor)' == 'Debug'\">1.2.3</PackageVersion></PropertyGroup>");

        Assert.Contains("Cannot resolve MSBuild property 'PackageVersion'", exception.Message, StringComparison.Ordinal);
    }

    private static InvalidDataException RejectVersion(string fileName, string content)
    {
        using var fixture = new PublicationFixture();
        fixture.WriteFile(fileName, $"<Project>{content}</Project>");
        fixture.WriteFile("nested.props", "<Project><Import Project=\"$(ToolsPath)/tools.props\" /></Project>");
        var project = fixture.WriteFile("Copied.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\" />");
        return Assert.Throws<InvalidDataException>(() => WebLlmsGenerator.Generate(new WebLlmsOptions
        {
            SiteRoot = fixture.Root,
            ProjectFile = project
        }));
    }

    [Fact]
    public void PackageMetadata_RejectsVersionThatDependsOnADefaultTheEnvironmentOverrides()
    {
        using var fixture = new PublicationFixture();
        var name = "PF_LLMS_" + Guid.NewGuid().ToString("N");
        fixture.WriteFile(
            "Directory.Build.props",
            $"<Project><PropertyGroup><{name} Condition=\"'$({name})' == ''\">Debug</{name}><Version Condition=\"'$({name})' == 'Debug'\">1.2.3</Version></PropertyGroup></Project>");
        var project = fixture.WriteFile("Defaulted.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\" />");
        var options = new WebLlmsOptions { SiteRoot = fixture.Root, ProjectFile = project };

        Assert.Equal("1.2.3", WebLlmsGenerator.Generate(options).Version);
        Environment.SetEnvironmentVariable(name.ToLowerInvariant(), "Release");
        try
        {
            var exception = Assert.Throws<InvalidDataException>(() => WebLlmsGenerator.Generate(options));
            Assert.Contains("Cannot resolve MSBuild property 'Version'", exception.Message, StringComparison.Ordinal);
        }
        finally
        {
            Environment.SetEnvironmentVariable(name.ToLowerInvariant(), null);
        }
    }

    [Theory]
    [InlineData("<Configuration>Debug</Configuration>", "'$(Configuration)' == 'Debug' and true")]
    [InlineData("<Flavor>Suite%2ECore</Flavor>", "$(Flavor.Contains('.'))")]
    public void PackageMetadata_RejectsVersionWhoseConditionMsBuildReadsDifferently(string assignment, string condition)
    {
        using var fixture = new PublicationFixture();
        var project = fixture.WriteFile(
            "Selected.csproj",
            $"<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup>{assignment}<Version>1.2.3</Version><Version Condition=\"{condition}\">9.9.9</Version></PropertyGroup></Project>");

        var exception = Assert.Throws<InvalidDataException>(() => WebLlmsGenerator.Generate(
            new WebLlmsOptions { SiteRoot = fixture.Root, ProjectFile = project }));

        Assert.Contains("Cannot resolve MSBuild property 'Version'", exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("@(Flavor)")]
    [InlineData("%(Flavor.Identity)")]
    public void PackageMetadata_RejectsUnresolvedItemExpressionsInConditions(string expression)
    {
        using var fixture = new PublicationFixture();
        var project = fixture.WriteFile(
            "Conditional.csproj",
            $"<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><Version>1.2.3</Version><PackageId Condition=\"'{expression}' != ''\">Conditional.Package</PackageId></PropertyGroup></Project>");

        var exception = Assert.Throws<InvalidDataException>(() => WebLlmsGenerator.Generate(new WebLlmsOptions
        {
            SiteRoot = fixture.Root,
            ProjectFile = project
        }));

        Assert.Contains("Cannot resolve MSBuild property 'PackageId'", exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("not-a-number")]
    [InlineData("999999999999999999999999")]
    [InlineData("-1")]
    public void Cli_RejectsMalformedPublicationCatalogAge(string value)
    {
        using var fixture = new PublicationFixture();

        var exitCode = WebCliCommandHandlers.HandleSubCommand(
            "llms",
            ["--site-root", fixture.Root, "--publication-catalog-max-age-hours", value],
            outputJson: false,
            new WebConsoleLogger(),
            outputSchemaVersion: 1);

        Assert.Equal(2, exitCode);
    }

    [Fact]
    public async Task Cli_ReportsEveryOmissionWithoutJsonOutput()
    {
        using var fixture = new PublicationFixture();
        var first = fixture.WriteProject("First.Package");
        var second = fixture.WriteProject("Second.Package");
        var catalog = fixture.WriteCatalog("Evotec", ["First.Package", "Second.Package"], packageVersion: "1.2.2");
        var start = new System.Diagnostics.ProcessStartInfo("dotnet")
        {
            RedirectStandardOutput = true, RedirectStandardError = true,
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = fixture.Root
        };
        foreach (var argument in new[] { typeof(WebPipelineRunner).Assembly.Location, "llms", "--site-root", fixture.Root,
                     "--package-files", first + "," + second, "--install-policy", "VerifiedCatalog",
                     "--publication-catalog", catalog, "--nuget-owner", "Evotec" })
            start.ArgumentList.Add(argument);
        using var process = System.Diagnostics.Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        try { await process.WaitForExitAsync(timeout.Token); }
        catch (OperationCanceledException) { process.Kill(entireProcessTree: true); throw; }
        Assert.True(process.ExitCode == 0, await error);
        var text = await output;
        Assert.Contains("nuget:First.Package", text);
        Assert.Contains("nuget:Second.Package", text);
        Assert.Contains("Source and catalog versions differ", text);
    }

    private sealed class PublicationFixture : IDisposable
    {
        public PublicationFixture()
        {
            Root = Path.Combine(Path.GetTempPath(), "pf-web-llms-publication-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Root);
        }

        public string Root { get; }

        public string WriteProject(string packageId)
        {
            var path = Path.Combine(Root, packageId + ".csproj");
            File.WriteAllText(
                path,
                $"<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><PackageId>{packageId}</PackageId><Version>1.2.3</Version></PropertyGroup></Project>");
            return path;
        }

        public string WriteModule(string moduleName)
        {
            var path = Path.Combine(Root, moduleName + ".psd1");
            File.WriteAllText(path, $"@{{ RootModule = '{moduleName}.psm1'; ModuleVersion = '1.2.3' }}");
            return path;
        }

        public string WriteCatalog(
            string nugetOwner,
            string[] nugetPackages,
            DateTimeOffset? generatedAt = null,
            string? powerShellGalleryOwner = null,
            string[]? powerShellModules = null,
            string packageVersion = "1.2.3",
            string[]? warnings = null)
        {
            var path = Path.Combine(Root, "publication-catalog.json");
            var payload = new
            {
                generatedAtUtc = (generatedAt ?? DateTimeOffset.UtcNow).ToString("O"),
                warnings = warnings ?? [],
                nuget = new
                {
                    owner = nugetOwner,
                    packages = nugetPackages.Select(id => new { id, version = packageVersion }).ToArray()
                },
                powerShellGallery = powerShellGalleryOwner is null
                    ? null
                    : new
                    {
                        owner = powerShellGalleryOwner,
                        modules = (powerShellModules ?? []).Select(id => new
                        {
                            id,
                            version = packageVersion,
                            owners = powerShellGalleryOwner
                        }).ToArray()
                    }
            };
            File.WriteAllText(path, JsonSerializer.Serialize(payload));
            return path;
        }

        public string WriteFile(string fileName, string content)
        {
            var path = Path.Combine(Root, fileName);
            File.WriteAllText(path, content);
            return path;
        }

        public void Dispose()
        {
            try
            {
                Directory.Delete(Root, recursive: true);
            }
            catch
            {
                // Best-effort test cleanup.
            }
        }
    }
}
