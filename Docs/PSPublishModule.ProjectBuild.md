# Project Build (Repository Pipeline)

This document describes the JSON configuration consumed by `Invoke-ProjectBuild` and the behavior it drives.
For the unified repo-level entrypoint that combines package and downloadable tool releases in one file,
see `Build/release.json` and `powerforge release`.
For module-plus-NuGet repository releases such as PSParseHTML, where one run should publish packages,
the PowerShell module, and one GitHub asset set, see
[Unified Module And Project Releases](PSPublishModule.UnifiedModuleProjectRelease.md).
For a PowerShell-first authoring layer proposal that keeps the same engine but avoids raw CLI argument shaping,
see `Docs/PSPublishModule.ProjectBuild.DslProposal.md`.

PowerShell-authored project release objects
- A first PowerShell-first slice is now available through:
  - `New-ConfigurationProjectRelease`
  - `New-ConfigurationProjectTarget`
  - `New-ConfigurationProjectSigning`
  - `New-ConfigurationProjectWorkspace`
  - `New-ConfigurationProjectOutput`
  - `New-ConfigurationProjectInstaller`
  - `New-ConfigurationProject`
  - `New-ProjectReleaseConfig`
  - `Export-ConfigurationProject`
  - `Import-ConfigurationProject`
  - `Invoke-ProjectRelease`
  - `Invoke-PowerForgeRelease -Project <ConfigurationProject>`
- This stays on the same unified release engine used by `powerforge release` and `Invoke-PowerForgeRelease -ConfigPath ...`.
- Relative target and installer paths are resolved from `ConfigurationProject.ProjectRoot` when provided.
- `New-ConfigurationProjectRelease` can now also carry default release intent such as:
  - `-PublishToolGitHub`
  - `-SkipRestore`
  - `-SkipBuild`
  - `-BuildDuringPublish`
  - `-ToolOutput <Tool|Portable|Installer|Store>`
  - `-SkipToolOutput <...>`
- By default, PowerForge runs a separate build and publishes with `--no-build`. Use
  `-BuildDuringPublish` for runtime matrices where each authoritative `dotnet publish` invocation
  should perform its own build. This removes the separate prebuild step; it does not skip compilation
  or replace MSBuild evaluation. `-SkipBuild` remains the explicit choice for consuming existing outputs.
- Project objects can now round-trip through JSON:
  - `Export-ConfigurationProject -Project $project -OutputPath '.\Build\project.release.json'`
  - `Import-ConfigurationProject -Path '.\Build\project.release.json'`
- Starter JSON can now be scaffolded directly:
  - `New-ProjectReleaseConfig -ProjectRoot '.' -PassThru`
  - `New-ProjectReleaseConfig -Project '.\src\App\App.csproj' -Portable -Force`
- In the current first slice, tool/app targets should still declare an explicit runtime for DotNetPublish-backed plan/build flows.

Example:

```powershell
Import-Module PSPublishModule -Force

$release = New-ConfigurationProjectRelease -Configuration Release
$signing = New-ConfigurationProjectSigning -Mode OnDemand
$output = New-ConfigurationProjectOutput -StageRoot '.\Artifacts\DslSmoke'
$target = New-ConfigurationProjectTarget `
    -Name 'PowerForgeCli' `
    -ProjectPath '.\PowerForge.Cli\PowerForge.Cli.csproj' `
    -Runtime 'win-x64' `
    -Framework 'net10.0' `
    -Style PortableCompat `
    -OutputType Tool, Portable

$project = New-ConfigurationProject `
    -Name 'PSPublishModule' `
    -ProjectRoot (Get-Location).Path `
    -Release $release `
    -Signing $signing `
    -Output $output `
    -Target $target

Invoke-ProjectRelease -Project $project -Plan
```

For module help/docs generation workflow (`Invoke-ModuleBuild`, `New-ConfigurationDocumentation`, `about_*` topics),
see `Docs/PSPublishModule.ModuleDocumentation.md`.
For project-specific actions that run at stable module pipeline stages, see
`Docs/PSPublishModule.ModuleLifecycleActions.md`.

Schema
- Location: `Schemas/project.build.schema.json`

Actions and console behavior
- When the configuration and command omit all action flags, the command builds packages. Version updates, NuGet publication, and GitHub publication require explicit flags in the configuration or command.
- If any action flag is supplied, omitted actions remain disabled. Use `-UpdateVersions -Build -PublishNuget -PublishGitHub` when the complete release workflow is intended.
- Inline and referenced module package lanes use the same action defaults. Publishing does not implicitly enable source version updates; request `UpdateVersions=true` when those edits are intended. A Build gate disables package signing unless it is a release checkpoint.
- `-Plan` evaluates the requested workflow without building or publishing. Package identity, packability, and current version come from Release MSBuild evaluation, including imports and conditions.
- Build and plan runs leave publication credentials unresolved. Credentials needed to read private version feeds remain available.
- `-NoInteractive` disables the live progress view. `-Quiet` suppresses progress and informational output while preserving result objects and errors.
- Failed builds write PowerShell errors in every console mode. Use `-ErrorAction Stop` to stop post-build scripts, or `-ExitCode` to set the PowerShell host exit status to 0 or 1.
- `-ExitCode` returns the result without writing a PowerShell error, including configuration and preparation failures, and allows subsequent statements to run. Use it when the caller handles the returned result and process status; use `-ErrorAction Stop` when failure must interrupt the script.

Compatibility: configurations that previously omitted every action flag must explicitly enable publication and version updates. Standard module formatting also requires `UpdateProjectRoot=true` to format original sources; otherwise it operates on staging output.

Unified release entrypoint
- Schema: `Schemas/powerforge.release.schema.json`
- Scaffolder: `New-PowerForgeReleaseConfig -ProjectRoot . -PassThru`
- PowerShell cmdlet: `Invoke-PowerForgeRelease -ConfigPath .\Build\release.json`
- Wrapper: `Build/Build-Project.ps1`
- Preview tool wrapper: `Build/Build-ToolsPreview.ps1`
- CLI: `powerforge release --config .\Build\release.json`
- Packages continue to use `project.build.json` / `Invoke-ProjectBuild`.
- Tools/apps can now use either legacy `Tools.Targets` or the richer `Tools.DotNetPublish` / `Tools.DotNetPublishConfigPath`
  path backed by `Schemas/powerforge.dotnetpublish.schema.json`.
- This repo now also includes a focused preview-binary config in `Build/release.tools-preview.json`.
  Use it when you want to publish `PowerForge` / `PowerForgeWeb` executables without also touching module/package release flow.
  The preview config intentionally:
  - limits release scope to tools only
  - stages into `Artifacts/Preview`
  - marks GitHub releases as prerelease
  - uses stable `-preview` tags per tool/version so reruns can reuse the same release and resume missing asset uploads
  - keeps the existing local `TokenFilePath` pattern from `Build/release.json`; replace that path if you run the preview flow from another machine or CI environment
- Module release can now be declared directly in `release.json` through the top-level `Module` section.
  In this repo that section points to the module pipeline in `powerforge.json` and stages the declared artefact folders.
- Repositories that need one version across NuGet packages, a PowerShell module, and executable outputs can set
  `Module.SynchronizeVersionWithPackages: true` and identify `Module.VersionPrimaryProject`.
  Keep `Module.IncludesPackages: false` so the package lane has one owner. The package plan receives the module's
  next version as a floor, resolves the configured primary package project, and then passes that shared version to
  the module and executable lanes. During a real release this first pass is plan-only; NuGet execution is deferred
  until the module and executable builds succeed. Use `Packages.AlignPackageVersions: true` when all package projects
  must share the version.
- Interactive PowerShell and CLI runs render the same phase plan, live elapsed time, and final release summary.
  Redirected, verbose, quiet, no-color, and JSON runs keep line-oriented or structured output for CI and agents.
- `Build/Build-Project.ps1` is the single PSPublishModule self-build entry point. It builds and imports the local
  cmdlet assembly, then forwards the release request to the shared engine.
- Common module overrides remain available on the entry point:
  - `-ModuleVersion <version>`
  - `-ModulePreReleaseTag <tag>`
  - `-ModuleNoSign`
  - `-ModuleSignModule`
- Standalone tool publication has an explicit version boundary. Use
  `Build/Build-PowerForge.ps1 -Version <x.y.z> -Plan` first, then add
  `-PublishGitHub` for the confirmed run. The wrapper selects `ToolsOnly`, so it
  cannot accidentally occupy a module/package release tag or invoke an Apple lane.
- Unified release can also declare a reusable workspace preflight via `WorkspaceValidation`
  backed by `workspace.validation.json` and `powerforge workspace validate`.
- Common release-time overrides:
  - `--configuration Debug|Release`
  - `--tools-only --release-version <x.y.z>` for an exact standalone tool release
  - `--module-no-dotnet-build`, `--module-version`, `--module-prerelease-tag`, `--module-no-sign`, `--module-sign`
  - `--skip-workspace-validation`, `--workspace-config`, `--workspace-profile`
  - `--workspace-enable-feature`, `--workspace-disable-feature`, `--workspace-external-root <name=path>`
  - `--target`, `--rid`, `--framework`, `--style`
  - `--tool-output <Tool|Portable|Installer|Store>` and `--skip-tool-output <...>` when the unified release should keep the high-level release intent simple while PowerForge decides which internal DotNetPublish steps still need to run
  - `--skip-restore` and `--skip-build` for DotNetPublish-backed tool/app flows
  - `--output-root <path>` to remap DotNetPublish tool/app artefacts, manifests, bundle outputs, and installer staging under a different root
  - `--stage-root <path>` to copy unified release assets into a categorized release folder (`modules`, `nuget`, `portable`, `installer`, `tools`, `metadata`) and write `release-manifest.json` / `SHA256SUMS.txt` there by default
  - `Outputs.Staging` in `release.json` for default folder names when you want the same categorized layout without repeating CLI switches
  - `Outputs.Staging.*Path` values may point multiple categories at the same folder when you want a flat `UploadReady` layout such as `NuGet` + `GitHub`
  - `Outputs.Staging.*NameTemplate` values let the staged copies use release-facing names instead of raw internal build names
- `Winget` in `release.json` when you want PowerForge to emit portable/signed release manifests from the same staged assets
  - set `Winget.Submit: true` (or pass `--submit-winget`) to submit the generated manifests with `wingetcreate` after the release assets are available
- `VirusTotal` in `release.json` when a project explicitly opts into registering selected final packages with VirusTotal Monitor
  - choose an explicit `ArtifactKinds` allowlist and exactly one API-key source; source archives and arbitrary repository files are never eligible
  - see [VirusTotal Monitor release publishing](PSPublishModule.VirusTotalMonitor.md) for the full contract
- top-level `GitHub` in `release.json` when you want the unified staged release itself uploaded as one repo release instead of using package-host or per-target tool release publishing
  - `--keep-symbols` for symbol-preserving tool/app outputs
  - `--skip-release-checksums` when you want the staged release folder but do not want a top-level `SHA256SUMS.txt`
  - `--sign`, `--sign-profile`, and raw overrides such as `--sign-thumbprint`, `--sign-subject-name`, `--sign-timestamp-url`, `--sign-tool-path`
  - `--sign-on-missing-tool` and `--sign-on-failure` (`Warn|Fail|Skip`) for shared signing policy control
  - `--package-sign-thumbprint`, `--package-sign-store`, and `--package-sign-timestamp-url` for package-signing overrides without editing `release.json`
  - signing now emits a heuristic interaction hint when PowerForge can infer the certificate provider:
    likely hardware-token/smart-card vs likely local software-backed certificate

Starter flow
- Generate a unified release config from existing repo configs:

```powershell
New-PowerForgeReleaseConfig -ProjectRoot . -PassThru
```

- The generated `release.json` now includes:
  - a native `Module` section pointing at either a module `ConfigPath` or a legacy `ScriptPath`
  - default module artefact roots for `Packed`, `PackedWithModules`, and `Unpacked`
  - the existing package/tool sections when matching source configs are present
- The `Module` section can optionally carry module-specific defaults too:
  - `NoDotnetBuild`
  - `ModuleVersion`
  - `PreReleaseTag`
  - `NoSign`
  - `SignModule`

- Plan a release with the generated config:

```powershell
Invoke-PowerForgeRelease -ConfigPath .\Build\release.json -Plan
```

Example staging layout for release uploads:

```json
"Outputs": {
  "Staging": {
    "RootPath": "Artifacts/UploadReady",
    "PackagesPath": "NuGet",
    "PortablePath": "GitHub",
    "InstallerPath": "GitHub",
    "PackagesNameTemplate": "{PackageId}.{Version}{Extension}",
    "PortableNameTemplate": "{Target}-{Version}-{Runtime}-portable{Extension}",
    "InstallerNameTemplate": "{Target}-{Version}-{Runtime}-installer{Extension}"
  }
}
```

- checksums written for staged releases now follow the staged filenames/paths, not the raw internal build outputs

Example Winget generation from staged assets:

```json
"Winget": {
  "Enabled": true,
  "OutputPath": "Artifacts/UploadReady/Winget",
  "InstallerUrlTemplate": "https://github.com/ExampleOrg/ExampleApp/releases/download/v{PackageVersion}/{FileName}",
  "Submit": true,
  "Submission": {
    "Mode": "Manifest",
    "TokenEnvName": "WINGET_CREATE_GITHUB_TOKEN",
    "PullRequestTitle": "Submit {PackageIdentifier} {PackageVersion}",
    "NoOpen": true
  },
  "Packages": [
    {
      "PackageIdentifier": "ExampleOrg.ExampleApp.Tray",
      "PackageVersion": "1.0.0",
      "Publisher": "ExampleOrg",
      "PackageName": "ExampleApp Tray",
      "License": "MIT",
      "ShortDescription": "Windows tray app for ExampleApp.",
      "PrivacyUrl": "https://example.org/privacy",
      "ReleaseNotesUrl": "https://github.com/ExampleOrg/ExampleApp/releases/tag/v{PackageVersion}",
      "Installers": [
        {
          "Category": "Portable",
          "Target": "ExampleApp.Tray",
          "Runtime": "win-x64",
          "InstallerType": "zip",
          "NestedInstallerType": "portable",
          "RelativeFilePath": "ExampleApp.Tray.exe"
        }
      ]
    }
  ]
}
```

- `InstallerUrlTemplate` tokens are URL-encoded automatically
- `{FileName}` resolves to the staged filename after any `*NameTemplate` rewrite, not the raw internal artifact filename
- when `--stage-root` (or `Outputs.Staging.RootPath`) is active, a relative `Winget.OutputPath` is resolved under that active staged release root so per-run `UploadReady\<release-id>\Winget` layouts work without hard-coded absolute paths
- `PublisherSupportUrl`, `PrivacyUrl`, `Description`, `ReleaseNotesUrl`, `Commands` and an installer's `PortableCommandAlias` are optional and written as given. winget-pkgs reviewers can ask for a `PrivacyUrl` before they accept a package
- set an installer's `Style` when the same target and runtime is published in several styles, such as `FrameworkDependent` and `PortableCompat`
- set `NestedInstallerType` explicitly for archive-based installers when you want a reusable config that is not implicitly “portable zip only”
- PowerForge writes a version, installer, and default-locale YAML file together under `Winget/<PackageIdentifier>/<PackageVersion>/`. The three files are included in staged release assets and use the same package identifier and version.
- `Winget.Submission.Mode: "Manifest"` submits that directory via `wingetcreate submit <manifest-directory>`, while `"Update"` calls `wingetcreate update <PackageIdentifier> --urls ... --version ... --submit` for existing Winget packages
- `Winget.Submission.TokenEnvName` defaults to `WINGET_CREATE_GITHUB_TOKEN`; `TokenFilePath` is also supported, and inline `Token` exists only for temporary/manual use because command-line token arguments can be logged by external tooling
- `Winget.Submission.NoOpen` defaults to `true` so CI runs do not try to open a browser; pass `--winget-open-browser` for interactive desktop runs
- command-line overrides include `--submit-winget`, `--skip-winget-submit`, `--winget-submit-mode Manifest|Update`, `--winget-tool-path`, `--winget-token-env`, `--winget-token-file`, `--winget-pr-title`, `--winget-replace [version]`, `--winget-open-browser`, and `--winget-allow-interactive-auth`

Example unified GitHub release publishing from staged assets:

```json
"GitHub": {
  "Publish": true,
  "TagTemplate": "v{Version}",
  "ReleaseNameTemplate": "{Repository} {Version}",
  "ReuseExistingRelease": false,
  "ReplaceExistingAssets": false
}
```

- use `--publish-project-github` (or set `GitHub.Publish: true`) to upload the unified staged release as one repo release
- when top-level `GitHub` is active, package-host GitHub publishing is suppressed and the staged release assets are uploaded instead
- uploaded assets include staged `NuGet`, `Portable`, `Installer`, `Tool`, metadata files, top-level `release-manifest.json` / `SHA256SUMS.txt`, and any generated Winget manifests
- publish-mode auto-version patterns reserve a version that is free in the module/package repository and in the configured GitHub tag/release namespace; build and plan modes stay offline
- normal unified releases do not silently reuse an occupied GitHub tag; set `ReuseExistingRelease: true` only for a deliberate recovery run, and combine it with `ReplaceExistingAssets: true` only when same-named assets should be replaced
- interactive PowerForge hosts show the active asset, transferred bytes, total bytes, and final created/reused/uploaded/skipped/replaced counts

- Plan or build preview executables only:

```powershell
.\Build\Build-ToolsPreview.ps1 -Plan
.\Build\Build-ToolsPreview.ps1 -Runtime win-x64
.\Build\Build-ToolsPreview.ps1 -Runtime win-x64,linux-x64
```

- Publish preview executable releases to GitHub:

```powershell
.\Build\Build-ToolsPreview.ps1 -PublishGitHub
```

- Preview publish reruns are intentionally idempotent for the same tool version:
  - tags use the `-preview` suffix instead of a timestamp
  - GitHub release publish reuses the existing tag/release and skips assets that were already uploaded
  - `Build-ToolsPreview.ps1 -PublishGitHub` enables verbose output automatically so long multi-runtime uploads are visible

Overview
- The build pipeline discovers .NET projects, resolves versions, optionally updates csproj files,
  packs and signs NuGet packages, and can publish to NuGet and GitHub.
- A plan-only run can be produced with `PlanOnly` or `-Plan`, which writes the plan JSON without changing files.
- `Invoke-ProjectBuild` now treats publish checks from the plan pass as blocking preflight.
  NuGet and GitHub prechecks are evaluated before any real publish starts.

Example configuration
For packages that share a version property in `Directory.Build.props`, bind that property to the
coordinated release version. Project `Version` and `PackageVersion` entries that reference the bound
property keep their references. The shared property is updated once, alongside the other version
bindings in the same file transaction. A conflicting resolved version fails before source edits.
This preservation applies to one unconditional property in the nearest automatically imported
`Directory.Build.props`; custom imports, additional SDKs and project-local evaluation-time definitions
retain ordinary project version updates. Properties inside targets are execution-time assignments.
Consuming projects may reference that property from multiple conditional groups. Each reference keeps
its original spelling and whitespace, while literal versions update normally. A binding may initialize
an empty shared property and compose other project metadata updates. A composed version value that
conflicts with the resolved version, or a binding that changes version-property ownership or the
consuming version-element layout, fails the release before any files change. Nested conditional
definitions of a shared property do not satisfy the unconditional-owner requirement. Items and tasks
that share a property's name do not override its ownership. Shared property names follow MSBuild naming
rules. Composition is checked against the actual planned project for literal versions, empty version
elements, prefix/suffix values and projects whose version already matches the release. When no expected
or aligned version is configured, metadata bindings keep the existing project or inherited version.
After changed bindings are applied, evaluated package identities are refreshed even when a preserved
reference leaves the project file unchanged.

```json
"AlignPackageVersions": true,
"VersionBindings": [
  {
    "Path": "Directory.Build.props",
    "Project": "ExampleSuite.Core",
    "Pattern": "(?<=<ProductVersion>)\\d+\\.\\d+\\.\\d+(?=</ProductVersion>)"
  }
]
```

```
{
  "$schema": "https://raw.githubusercontent.com/EvotecIT/PSPublishModule/main/Schemas/project.build.schema.json",
  "RootPath": "..",
  "VersionTracks": {
    "ExampleSuite": {
      "ExpectedVersion": "1.0.X",
      "AnchorProject": "ExampleSuite.Core",
      "Projects": [
        "ExampleSuite.Csv",
        "ExampleSuite.Excel",
        "ExampleSuite.Markdown"
      ]
    }
  },
  "VersionBindings": [
    {
      "Path": ".agents/plugins/example/.mcp.json",
      "Project": "ExampleSuite.Tool",
      "Pattern": "(?<=ExampleSuite\\.Tool@)\\d+\\.\\d+\\.\\d+(?:-[0-9A-Za-z.-]+)?"
    }
  ],
  "ExpectedVersionMapAsInclude": true,
  "ExpectedVersionMapUseWildcards": false,
  "ExcludeProjects": [ "ExampleSuite.Legacy", "ExampleSuite.Experimental" ],
  "Configuration": "Release",
  "StagingPath": "Artefacts/ProjectBuild",
  "CleanStaging": true,
  "PlanOutputPath": "Artefacts/ProjectBuild/project.build.plan.json",
  "UpdateVersions": true,
  "Build": true,
  "PackStrategy": "MSBuild",
  "IncludeSymbols": true,
  "PublishNuget": true,
  "PublishGitHub": true,
  "CreateReleaseZip": true,
  "CertificateThumbprint": "THUMBPRINT",
  "CertificateStore": "CurrentUser",
  "PublishSource": "https://api.nuget.org/v3/index.json",
  "PublishApiKeyFilePath": "C:\\path\\to\\nuget-api-key.txt",
  "SkipDuplicate": true,
  "PublishFailFast": true,
  "GitHubAccessTokenFilePath": "C:\\path\\to\\github-token.txt",
  "GitHubUsername": "ExampleOrg",
  "GitHubRepositoryName": "ExampleSuite",
  "GitHubReleaseMode": "Single",
  "GitHubPrimaryProject": "ExampleSuite.Core",
  "GitHubTagTemplate": "{Repo}-v{Version}",
  "GitHubGenerateReleaseNotes": true
}
```

Discovery and selection
- `IncludeProjects`: only process named projects.
- `ExcludeProjects`: skip named projects even if discovered.
- `ExcludeDirectories`: skip project discovery under these directory names.
- Project discovery automatically stops at nested Git repository/worktree roots (for example review clones or `.claude/worktrees` entries inside the current repo).
- `ExpectedVersionMapAsInclude`: if true, only projects matching the map are included.
- `ExpectedVersionMapUseWildcards`: allows `*` and `?` in map keys.

Versioning
- `ExpectedVersion`: global version or X-pattern (e.g. `1.2.X`). Version updates persist the resolved `PackageVersion` in each selected project, preserving imported defaults and independently versioned project references.
- `ExpectedVersionMap`: per-project overrides (`ProjectName` -> version/X-pattern).
- `VersionTracks`: anchor-driven version trains. Each track resolves one version from an anchor package/project and applies it to every project in the track.
- `VersionTracks.<Name>.AnchorProject`: project whose package identity is used as the default version source for the track.
- `VersionTracks.<Name>.AnchorPackageId`: optional explicit package identity when it differs from the project name.
- `VersionTracks.<Name>.Projects`: sibling projects that should be stamped to the same resolved version. `AnchorProject` is included automatically.
- When `AnchorPackageId` is used, also set `AnchorProject` so the anchor project itself is stamped automatically.
- `VersionBindings`: keeps an explicitly configured repository file synchronized with a resolved project version. Each binding names a repository-relative `Path`, a source `Project`, and a regular-expression `Pattern` that must match exactly once. `Replacement` defaults to `{Version}` and may add surrounding text, but it must contain that token. Bindings are validated in plan mode and are applied only when `UpdateVersions` is enabled. Missing files or project versions, paths outside the repository, symbolic links/junctions, invalid patterns, and zero/multiple matches fail the release. Project and binding updates are prepared together and use rollback-backed replacements so a failed write does not knowingly leave a partial version set.
- `VersionBindings[].SyncAgentPluginCompatibility`: for a canonical agent-plugin `plugin.json` binding, regenerates the existing Codex/Claude files from all planned plugin and MCP updates. The generated files join the same release transaction. Initialize them with `agent-plugin sync` first; see [agent plugin packaging](PowerForge.AgentPlugins.md#match-a-nuget-release-version).
- `AlignPackageVersions`: defaults to false. When true, ordinary projects using the same X-pattern are stepped from the highest current package version found for any project in that group. For example, if one `2.0.X` package is at `2.0.5` and another is new, both plan `2.0.6`. If no package in the group has a published version, the highest evaluated project version supplies the baseline. Unaligned wildcard projects likewise use their evaluated project version when no published version is found. Ordinary exact-version overrides outside a version track remain exact. `VersionTracks` already coordinate their members when alignment is false and remain explicit, separate group boundaries when it is true. This does not assign one universal version to every project. See [Unified Module And Project Releases](PSPublishModule.UnifiedModuleProjectRelease.md) for complete aligned, non-aligned, and version-track behavior.
- In a module pipeline with `Release.SynchronizeModuleVersion`, the next available module version is also a floor for `Release.PrimaryProject`. If that project belongs to an aligned X-pattern group, the whole group is raised to the floor. A higher numeric NuGet-derived package candidate still wins. At the same numeric version, a stable X-pattern candidate does not erase the configured module prerelease; explicit prerelease versions retain normal semantic-version ordering. The module and primary package patterns must describe the same version line.
- When no expected version is provided for a project, the existing csproj version is used.
- When both `VersionTracks` and `ExpectedVersionMap` are present, the explicit map wins for matching projects.
- `UpdateVersions`: when false, csproj files are not updated.
- Version source resolution can use `NugetSource` (v3 index URL or local folder) with optional credentials.

To keep an existing package family and newly added packages on one release version, enable alignment alongside the shared X-pattern:

```json
{
  "ExpectedVersion": "2.0.X",
  "ExpectedVersionMap": {
    "ExampleSuite.Core": "2.0.X",
    "ExampleSuite.Excel": "2.0.X",
    "ExampleSuite.NewPackage": "2.0.X"
  },
  "ExpectedVersionMapAsInclude": true,
  "AlignPackageVersions": true
}
```

- `VersionLookupParallelism` sets the limit for aligned version discovery (1–32, default 4). Each group queries a package ID once and processes results in selection order. The log shows elapsed time and unique lookups.
- `PackageValidationParallelism` limits the projects whose packaged assemblies are checked concurrently after MSBuild batch packing (1–32, default up to 8 depending on available processors). Set it to 1 to serialize the same checks. Every package must still pass before signing or publication proceeds.
- `ToolPublishParallelism` allows 1–8 concurrent `dotnet publish --no-build` operations for a tool with separate runtime output and intermediate directories. The default is 2 with at least four logical processors, otherwise 1. Set it to 1 if custom targets write shared files or memory is limited. Runtime builds, signing and packing remain ordered.
- `GraphRestore` defaults to false. With MSBuild batch packing, set it to true to restore all selected SDK projects through a single NuGet graph. Build runs in a separate evaluation so restored package imports are visible. Leave it off for projects that require custom per-root restore targets.
- `PublishParallelism` controls independent remote NuGet uploads for project and coordinated module releases (1–32, default 4). Set it to 1 for sequential uploads. For parallel uploads or runtime-specific tools, PowerForge reads package dependencies before uploading. It waits for each group of independent uploads, records their results and blocks dependents of failed packages. Fail-fast stops subsequent groups. The parent tool waits for every runtime package to succeed, even with one upload slot. Independent libraries and runtime packages can share the configured slots. Local feeds and batches containing non-tool projects with multiple artifacts upload sequentially and still require runtime packages to succeed before the parent tool. Named feeds with a captured authentication context stay sequential so the publisher checks configuration before every push. Direct project publication with companion symbols stays sequential to report primary and symbol outcomes separately.

If the NuGet.org CLI push reports HTTP 413 for a single package, PowerForge waits five seconds and retries once after checking that its SHA-256 hash is unchanged. This retry excludes combined package and symbol uploads, private sources and timeouts with uncertain outcomes.

During GitHub release recovery, PowerForge reads back each distinct NuGet package ID once per version and feed, retrying transient failures. Up to four downloads run at a time. Waiting for registry indexing frees a slot for another package. PowerForge verifies package identities and ZIP payloads before replacing staged files.
- Both `New-ConfigurationProjectBuild` and `New-ConfigurationPackageBuild` accept these settings. For example, use `New-ConfigurationProjectBuild -ConfigPath './Build/project.build.json' -GraphRestore $true -VersionLookupParallelism 4 -PublishParallelism 3`. These settings leave hardware signing concurrency unchanged.
- `PackStrategy`: optional packing strategy. `PerProject` runs a non-incremental build followed by `dotnet pack --no-build` for each project. `MSBuild` (alias `Batch`) requires `OutputPath` or `StagingPath`, generates a temporary traversal project, and by default restores selected projects sequentially so shared dependencies do not write the same restore outputs concurrently. It then builds selected projects in parallel (`Build` or `Rebuild`, according to the freshness setting) and packs them in parallel without rebuilding. If no package output path is available, it logs a warning and falls back to `PerProject`. Both strategies verify primary managed assemblies under `lib/<tfm>`, `runtimes/<rid>/lib/<tfm>`, and `tools/<tfm>/any` against exact fresh build target directories before package signing or publishing. Native runtime assets and metadata-only packages are not assembly-hash targets. Private feed credentials must already be available to `dotnet`/MSBuild restore. Batch mode stops on the first project failure and treats the whole failed batch as failed, so already-produced packages from that batch are not signed or published. Projects without a resolved version are reported as failed skipped projects.

Staging and outputs
- `StagingPath`: root directory for pipeline outputs (recommended).
  - Packages go to `<StagingPath>\packages` when `OutputPath` is not set.
  - Release zips go to `<StagingPath>\releases` when `ReleaseZipOutputPath` is not set.
- When a project defines `<PackageId>`, project-build uses that package identity for NuGet version lookup,
  planned `.nupkg` names, and release zip names. Otherwise it falls back to the csproj file name.
- `CleanStaging`: if true, deletes the staging directory before a run. It does not clean project `bin`/`obj` directories; package correctness comes from the release rebuild and package-payload provenance check.
- `CreateReleaseZip`: creates one framework-dependent archive containing the files recorded by the current MSBuild output manifest for every active target framework. Unrecorded stale files and separately generated publish/RID trees are excluded while declared content and dependency runtime assets remain included. Use tool targets when you also want self-contained per-platform archives.
- `PlanOutputPath`: optional file path for a JSON plan output.
- `IncludeSymbols`: when true, produces portable `.snupkg` files for every packable project. Plan output includes their expected paths, and build output discovery rejects stale symbol packages just as it does stale primary packages.

NuGet publishing
- `PublishNuget`: enable `dotnet nuget push`.
- Portable `.snupkg` files produced by the same build are published immediately after their primary `.nupkg` and are included in unified staged release assets and manifests.
- `PublishApiKey` / `PublishApiKeyFilePath` / `PublishApiKeyEnvName`: API key sources.
- `PublishFailFast`: stop on first publish/signing error.
- `SkipDuplicate`: pass `--skip-duplicate` to `dotnet nuget push`.

Saving version changes
- `CommitVersionChanges`: `Off` (default), `Commit` or `Push`. After every publish step succeeds, commits the project files whose changes are limited to the new version, and with `Push` pushes the commit to the branch's configured upstream. Other uncommitted work is left alone, and any problem becomes a warning with the command to finish by hand; it never fails the build. See [Unified Module And Project Releases](PSPublishModule.UnifiedModuleProjectRelease.md#saving-version-changes-to-git).

GitHub releases

Repository-backed builds record their Git commit before building and updating version files.
GitHub publishing uses that recorded commit for new tags, including deferred publication,
and refuses to attach assets when an existing tag points to another commit. A later branch
update does not move the release target. This records source context rather than proving a
clean working tree: normal version updates and uncommitted inputs remain supported.
Directories outside Git, and newly initialized repositories without a first commit, have
no commit to bind. Generic upload commands for prebuilt assets retain their explicit target.

A unified release that explicitly sets `ExpectedSourceRevision` preserves the source
development loader throughout its module invocations, including deferred publication and
registry recovery. The build still generates the current loader in staging. Ordinary
builds continue to refresh the source loader according to their development settings.
Deferred publication carries the same preservation context into its second module pass.

With `ExpectedSourceRevision`, local changes that exist when the release starts are reported
as a warning and do not stop it. A file that appears or changes after that point is a
source-integrity failure.

Publication is ordered across destinations, rather than transactional. A source-integrity
failure blocks the next operation; an earlier NuGet or Gallery lane may already have
completed. Check those destinations before retrying, preserve the source of any immutable
published version, and use the supported exact-payload recovery path for missing assets.

Modules that reuse ordinary staging retain existing files and may apply new build settings,
so their source commit is unknown. The run does not infer it from the current checkout.
Authenticated compiled-staging checkpoints and synchronized cached release payloads restore
their recorded commit context; older checkpoints without that context remain unbound.
When `GenerateProvenance` is enabled, publication requires the selected artifact's recorded
commit to agree with its signing provenance. Unknown or conflicting context stops publication.
Rebuild the module, restore a coherent cached payload, or use the checkout matching the recorded
source before generating provenance again.

- `PublishGitHub`: enable GitHub release publishing.
- `GitHubReleaseMode`:
  - `Single`: one release with all project zips attached.
  - `PerProject`: one release per project.
- `GitHubPrimaryProject`: in single mode, chooses the version used in the tag/name.
  If multiple project versions exist and no primary is available, the tag uses the current date.
- `GitHubTagTemplate` and `GitHubReleaseName` support tokens:
  - `{Project}`, `{Version}`, `{PrimaryProject}`, `{PrimaryVersion}`, `{Repo}`, `{Repository}`, `{Date}`, `{UtcDate}`, `{DateTime}`, `{UtcDateTime}`, `{Timestamp}`, `{UtcTimestamp}`
  - `{Date}` and `{UtcDate}` are formatted `yyyy.MM.dd`.
- `GitHubTagConflictPolicy`:
  - `Reuse` (default): idempotent, reuse existing release/tag when it already exists.
    In `Single` mode, project-build now performs a GitHub precheck before any real publish.
    If the computed tag already exists and the planned asset set differs for a mixed-version package group,
    the run stops with an advisory instead of attaching new assets to the old release.
  - `Fail`: fail if tag already exists.
  - `AppendUtcTimestamp`: append `-yyyyMMddHHmmss` UTC suffix to computed tags.
- For mixed-version repositories, prefer one of these patterns:
  - `GitHubReleaseMode: "PerProject"` for one release per package version.
  - `GitHubTagConflictPolicy: "Fail"` or `AppendUtcTimestamp` to avoid silent reuse.
  - `GitHubTagTemplate: "{Repo}-v{UtcTimestamp}"` for unique per-run tags.

Signing
- `CertificateThumbprint`, `CertificateStore`, `TimeStampServer` control package signing.
- Explicit `SignAssemblies=true` or `SignPackages=true` requires a certificate thumbprint. Missing, expired, not-yet-valid, or unsuitable certificates fail the build; signing failures are not converted to successful unsigned output.
- When the signing flags are omitted from project JSON or PowerShell configuration, a configured thumbprint enables signing. Direct .NET callers of `DotNetRepositoryReleaseSpec` explicitly set `SignAssemblies` and `SignPackages`; both default to false.
- DotNetPublish-based unified release also emits a best-effort signing interaction note.
  It can often detect likely hardware-token providers such as SafeNet/eToken versus local software-backed certs,
  but it remains heuristic because final prompt behavior still depends on middleware and machine policy.

Plan mode
- `PlanOnly` (config) or `-Plan` (cmdlet): compute a plan without modifying files or publishing.
- The plan JSON includes resolved versions, packages that would be created, and publish decisions.
- In plan mode, publish preflight does not require package files to already exist on disk.

Public Gallery download diagnostics
- Set `POWERFORGE_PUBLIC_GALLERY_DIAGNOSTICS=1` to append bounded child-process evidence when `Find-PSResource` or `Save-PSResource` fails against the normal public PSGallery registration. The build CI enables this option. Failures and exit codes remain unchanged.
- The evidence includes the actual PowerShell and loaded PSResourceGet versions, repository URI, and allowlisted response headers plus a redacted error-body excerpt when the backend exposes its response. Selected header fields containing credential text are masked completely before truncation, including in native snapshots and separate controls. Explicit credentials, credential references/providers, mixed repositories, and private endpoints disable collection.
- On PowerShell 7, the opt-in also observes native HTTP response-stop events before the backend can discard them. `NativeFailureResponses` retains at most four public endpoint failures with their original allowlisted headers. This capture never reads a response body or retains a query string, authorization/cookie header, or response object; its owned subscriptions are disposed when the operation exits. PowerShell 5.1 retains the existing failure/control diagnostic without this observation.
- When the backend discards the response, the diagnostic says so. For recognized public package and version-query URLs it can issue a bounded unauthenticated GET, labeled `SeparateUnauthenticatedHttpClientAfterFailure`, and one additional GET if that response redirects to a recognized package on `cdn.powershellgallery.com`. Those controls are separate evidence, not a retry of the failed operation or proof that PSResourceGet recovered. Automatic redirects and cookies are disabled; successful package bodies are not downloaded.
