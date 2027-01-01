# Unified Module And Project Releases

Use this workflow when one repository publishes a PowerShell module and one or more NuGet packages from the same build:

- the PowerShell module through `Build/Build-Module.ps1`
- one or more NuGet packages through the project build pipeline
- PowerShell Gallery publishing
- NuGet publishing
- a single GitHub release containing the module, NuGet packages, checksums, and manifest

The important design point is that this is one PowerForge release runtime, not `Build-Module.ps1`
manually calling `Build-Project.ps1`.

In this document, "one package" means one coordinated release transaction and one staged GitHub asset set.
NuGet and PowerShell Gallery still receive their native package formats because those ecosystems have different
contracts.

## When To Use It

Repositories such as PSParseHTML commonly have two cleanly separated entrypoints:

- `Build/Build-Module.ps1` declares module manifest, merge, binary module build, signing, and module artifacts through the existing `Build-Module` / `New-Configuration*` DSL.
- `Build/Build-Project.ps1` is a thin wrapper over `Invoke-ProjectBuild -ConfigPath Build/project.build.json`.
- `Build/project.build.json` owns the HtmlTinkerX NuGet package release settings, NuGet.org publishing, and GitHub project-release settings.

Keep that ownership split. The coordinated module pipeline provides one release-day entrypoint:

> Build everything for this version, publish packages to NuGet, publish the module to PSGallery, and upload the final release set to GitHub.

## Public Surface

The existing `Build-Module {}` / `New-Configuration*` authoring model can declare package builds, release staging,
version coordination, and publishing intent in the same settings block.

PSPublishModule itself uses the canonical JSON-first entry point:

```powershell
.\Build\Build-Project.ps1
```

The complete repository release uses the same entry point:

```powershell
.\Build\Build-Project.ps1 -Publish
```

For compatibility, an unscoped `-RunMode Publish` request is normalized to the same complete release. It publishes
the coordinated PowerForge package train to NuGet, publishes PSPublishModule to PowerShell Gallery, and creates the
unified GitHub release only after those prerequisite lanes succeed. Use the explicit lane selectors for an
intentional partial operation: `-ModuleOnly -RunMode Publish`, `-PackagesOnly -PublishNuget`, or
`-ToolsOnly -PublishToolGitHub`. Full publication rejects those lane selectors and the lane-specific GitHub
publication switches so a partial public release cannot become visible before the coordinated registries succeed.

For a standalone tools configuration, `-ToolsOnly -PublishToolGitHub` creates one draft
across runtimes when root `GitHub.IsDraft` is true, `GitHub.VersionSource` is `Assets`
and `Tools.GitHub` has no overrides. Leave out module, package and Apple sections.
Set the root owner, repository and tag template. Use `Commitish: "HEAD"` to bind a
.NET build to its verified checkout. Supply one token source in the configuration
or pass `-GitHubTokenFilePath` to the PowerShell command. Missing credentials fail
before the build. The draft includes final payloads, detached evidence and the
release manifest and checksums when configured. Intermediate reports and build
configurations stay local.

For scripts that edit notes after publication, keep the original Markdown and
write `[PowerForge.GitHubReleaseNotes]::Prepare($markdown, $changelogUrl)` to
a separate file for `gh release edit --notes-file`. Bodies over 125,000 characters
include a digest of the complete text and a link to the supplied HTTPS changelog.
PowerForge applies the same size limit to supplied notes on creation and disables
automatic additions when it shortens the body.

`Build/Build-Project.ps1` loads `Build/release.json`, which coordinates the module recipe in `powerforge.json`
with packages, tools, signing, and the unified GitHub release. External module repositories can continue using
the `Build-Module {}` DSL; both entry-point styles run the same shared module and release engines.

The standalone PowerForge and PowerForgeWeb Windows executables use `Tools.Targets[].Sign` in
`Build/release.json`. The tool lane signs the renamed executable before copying it to the final output
and creating its ZIP, and checks that the executable has a valid signature from the configured publisher.
Missing SignTool, signing failures and invalid publisher signatures stop the release. Linux and macOS
outputs retain their normal unsigned payloads and command aliases. Use `-EnableSigning $false`
for unsigned package/tool validation and `-ModuleNoSign` for an unsigned module build; those artifacts
do not qualify for a signed public release.
Explicit signing identity, tool and policy overrides use the same precedence as the DotNet publish
lane. Named signing profiles require `Tools.DotNetPublish` or `Tools.DotNetPublishConfigPath`.

Repositories that also ship native CLI archives can keep those targets in the broader
`Invoke-PowerForgeRelease` configuration. Their publish wrapper should select the module `Publish` gate and the
tool GitHub publisher in the same engine invocation. The module pipeline still owns NuGet, PowerShell Gallery,
and the coordinated module GitHub asset set; the tool lane owns runtime-specific Windows, Linux, and macOS
archives. This is one operator command with one release owner, even when independent product version lines require
separate GitHub tags.

### Public release preparation

Run `Build/Invoke-PowerForgePublicRelease.ps1 -Operation PrepareMetadata` with the
selected `-Version` and current `-ExpectedCommit` to update project versions, the
module manifest, and the generated README Help Version. It uses separate metadata
output paths and disables signing, installation, and publication. Existing signed
staging remains available for recovery.

Commit the resulting version metadata before running `Publish` against that new
commit. The public publish run builds and signs the release once, verifies the
staged module and NuGet DLLs, then publishes the validated payload.
`Prepare` is available for a standalone signed preview.

Published NuGet payload read-back allows two hours per package for indexing by default.
Set `GitHub.NuGetIndexingTimeoutSeconds` in the release JSON to choose a budget from 1 to 86400 seconds.
Retries wait 5, 10, 20 and then 30 seconds, honoring longer server delays.
A cancelled or expired read stops the release. Keep the staged files for recovery.

Fresh GitHub releases with at least four assets upload up to four files at a time,
starting with the largest. Existing releases and replacements stay sequential.
A guarded stable release pinned to an exact commit can stage independent tool
archives in a new draft while registry verification runs. Package files, module
archives and release metadata wait for verified registry bytes. Before publication,
PowerForge checks the source, local hashes, draft identity, tag and complete remote
inventory including asset IDs and SHA-256 digests. PowerForge retries transient
verification reads. It sends a single promotion request with `If-Match` when the
server supplies a strong ETag, then verifies published metadata and assets.
Keep other writers off the release during publication. The server may not
enforce conditional writes, and asset edits can race with promotion.
If interrupted, inspect the reported release ID and publication state before
retrying. PowerForge never automatically adopts that draft.

On Windows, identical unsigned DLLs and executables can reuse a timestamped
signature across package and module builds when the signing policy matches.
For a Release build that already maps the repository to `/_/` and isolated
intermediates to `/_/obj/`, the module publisher maps generated source paths to
the SDK package layout. This keeps embedded debug information consistent without
sharing build directories. Different bytes always require separate signatures.

The module still selects its own targets. The package signer checks the protected
receipt and verifies the signature on the copy and the installed destination.
Automatic receipts expire with the temporary release directory. An explicitly
configured checkpoint remains available across runs.

### Measure NuGet uploads

Remote package publication defaults to four slots. Set `PublishParallelism` to
a value from 1 to 32 to change the limit. The scheduler starts larger eligible
packages first and refills a slot as soon as a package finishes. A dependent
waits for all selected prerequisites, including runtime packages for a tool.
Local feeds and mutable credential contexts can require serial execution.

A closed group of ready uploads can share one release validation. Each file
is checked against the bytes used to plan dependencies. A separate symbol
send or retry needs fresh approval. When fail-fast stops admission, active
uploads drain and completed outcomes remain available for recovery.

Inspect `NuGetPublication` on the project release result. `PeakUploads` counts
overlapping transport calls, including CLI startup. A server may receive fewer
simultaneous requests. `IdleReadySlots` sums slot time while work was ready.
Package timings separate dependency, queue, admission and transport time.
These intervals can overlap. Registry verification is reported separately
when enabled. Use the same package set and feed to compare runs.

### Run a guarded release with the installed command

The installed `Invoke-PowerForgeRelease` cmdlet can plan, prepare, and publish
from an exact source commit. The guarded mode supports coordinated public
PowerShell Gallery, NuGet.org, and GitHub.com releases. Signed `Prepare` and
`Publish` use the Windows certificate store. `Plan` and `PrepareMetadata` need
no signing certificate.

For guarded PSGallery publication, use the built-in managed publisher or a
PSResourceGet registration whose endpoint matches the public Gallery. The
guard checks the endpoint before publication and binds the GitHub tag resolved
during preflight. If writing the receipt fails, the command reports that
separately from the release outcome.

If a managed public Gallery upload ends without confirmation, PowerForge checks
the exact version on Gallery's CDN and compares the published package to the
bytes it sent. A verified match completes publication. If the CDN still returns
404 after a short indexing wait, PowerForge retries once with the same bytes
when retries are enabled. A different package or an inconclusive readback stops
the upload and reports the reason.

In your release JSON, set `Module.RepositoryRoot` and `Packages.RootPath` relative
to the release JSON directory. Set `Module.ConfigPath` and `Module.ManifestPath`
relative to the module repository root. Set each version track's `AnchorProject`
and `Projects` to project names, without the `.csproj` extension. Commit the
release JSON, module configuration, manifest, and projects in the release
checkout. PowerForge resolves package selection through its project build planner
and verifies that the build uses those same tracked projects.

The engine writes `PowerForge.ReleaseProvenance.json` and
`PowerForge.ReleaseProvenance.psd1` beside the configured module manifest during
`Publish`. Include both files in the module's distribution. The engine removes
the generated source copies after the run.

```powershell
$source = 'D:\Source\ContosoToolkit'
$version = '1.2.3'
$sourceCommit = (git -C $source rev-parse HEAD).Trim()

$release = @{
    SourceRepositoryRoot = $source
    ExpectedSourceRevision = $sourceCommit
    ReleaseVersion = $version
    ConfigPath = Join-Path $source 'release/release.json'
    ReceiptPath = Join-Path ([IO.Path]::GetTempPath()) "ContosoToolkit-$version.json"
}
Invoke-PowerForgeRelease -GuardedOperation PrepareMetadata @release
```

Commit the metadata in the consumer repository before publication. Update
`ExpectedSourceRevision` to that commit and pass
`-PublishConfirmation 'publish:<version>:<source-commit>'` with
`-GuardedOperation Publish`.

Use `Build/Invoke-PowerForgePublicRelease.ps1` when you need to build the tool from
a pinned Git checkout, including recovery with a newer tool commit. The source
launcher bootstraps the same cmdlet under the process temp directory and removes
its snapshot when it exits. With a separate `-ReleaseSourceRoot`, supply
`-ExpectedToolCommit` and the confirmation
`publish:<version>:<source-commit>:tool:<tool-commit>`. The receipt records the
source and tool commits separately.

Local changes don't stop a guarded release. When the release checkout has
uncommitted or untracked files, the run lists them in a warning (the first 20
paths and a count of the rest), records `SourceDirty` and `SourceDirtyPaths` in
the receipt, and the generated `PowerForge.ReleaseProvenance` files state that
the source was not clean. Local changes in a separate tool checkout only produce
a warning, because the launcher builds the tool from `-ExpectedToolCommit`.
The release still stops when HEAD isn't the expected commit, Git replacement
refs are active, Git can't report the checkout state, or a file changes while
the release is running. The module and DotNet publish configurations must also
match the expected commit, because the publish confirmation authorizes that
commit's configuration.

### Public release credentials

This repository's `Build/Invoke-PowerForgePublicRelease.ps1` keeps its configured
credential files by default. Add `-GitHubTokenEnvironmentVariable` to use an
existing process credential for the unified GitHub release, project GitHub lane
and tool GitHub lane. This changes credential transport; repository destinations,
release versions, signing settings and source checks stay in their normal configuration.
The effective configuration records the variable name, never its value. An absent
or blank variable fails before signing or publication.

For example, when GitHub CLI is already authenticated for the intended account:

```powershell
$releaseVersion = '3.0.180' # Use the version selected for this release.
$revision = (git rev-parse HEAD).Trim()
$env:POWERFORGE_RELEASE_GITHUB_TOKEN = gh auth token
try {
    .\Build\Invoke-PowerForgePublicRelease.ps1 -Operation Plan `
        -Version $releaseVersion -ExpectedCommit $revision `
        -GitHubTokenEnvironmentVariable POWERFORGE_RELEASE_GITHUB_TOKEN
} finally {
    Remove-Item Env:\POWERFORGE_RELEASE_GITHUB_TOKEN -ErrorAction SilentlyContinue
}
```

An existing CI environment variable can be used directly; GitHub CLI is optional
and the release entrypoint does not invoke it. Keep token values out of command
arguments, transcript output and configuration files. The selected credential must
already have the permissions needed by the release. In particular, GitHub can
return `404` when the target commit changes workflow files relative to the default
branch and the token lacks workflow permission; see the
[GitHub release API requirements](https://docs.github.com/en/rest/releases/releases#create-a-release).
Environment transport does not grant permissions or alter a saved credential.

## Recommended Build-Module Shape

The Build-Module-first workflow supports both JSON-backed and PowerShell-authored package configuration.

### JSON-backed package configuration

This is the lowest-risk bridge for existing repositories. It preserves every option already supported by
`project.build.json` and keeps CI/schema-driven configuration stable.

```powershell
Build-Module -ModuleName 'PSParseHTML' {
    New-ConfigurationManifest @Manifest
    New-ConfigurationBuild @ModuleBuild
    New-ConfigurationArtefact @PackedModule

    New-ConfigurationProjectBuild `
        -Name 'HtmlTinkerX' `
        -ConfigPath '.\Build\project.build.json' `
        -BuildBeforeModule `
        -UseAsReleaseVersionSource `
        -ProvideLocalNuGetFeed `
        -PublishNuget

    New-ConfigurationRelease `
        -StageRoot '.\Artefacts\UploadReady' `
        -VersionSource ProjectBuild `
        -PrimaryProject 'HtmlTinkerX' `
        -SynchronizeModuleVersion `
        -PublishOrder NuGet, PowerShellGallery, GitHub

    New-ConfigurationPublish -Type PowerShellGallery -FilePath 'C:\Support\Important\PowerShellGalleryAPI.txt' -Enabled
    New-ConfigurationPublish -Type GitHub `
        -FilePath 'C:\Support\Important\GithubAPI.txt' `
        -UserName 'EvotecIT' `
        -RepositoryName 'PSParseHTML' `
        -OverwriteTagName 'PSParseHTML-v<ResolvedReleaseVersion>' `
        -GenerateReleaseNotes `
        -Enabled
} -ExitCode
```

NuGet package publishing stays in `New-ConfigurationProjectBuild` / `New-ConfigurationPackageBuild` because
that is package-lane behavior. PowerShell Gallery and top-level GitHub publishing stay with module/release
publish configuration.

For direct `Build-Module` GitHub publishing, an X-pattern version also skips occupied GitHub tags/releases during
publish planning. The publish row switches to determinate byte progress and shows the active asset. Existing releases
are not reused by default. Use `-ReuseExistingRelease` only for a deliberate recovery run, and add
`-ReplaceExistingAssets` only when that recovery should replace same-name assets. Protected recovery should also
bind the exact existing release, authorize the complete asset-name set, and verify the server-assigned identity of
every uploaded asset before reporting success.

When `SynchronizeModuleVersion` is disabled for fixed versions, the module phase can complete the exact GitHub
release created by the package phase in the same invocation. Automatic reuse requires a successful result with
explicit creation evidence, matching owner, repository, tag and numeric release ID, and retains source-commit
verification. Reused or legacy results do not grant that permission, and the in-memory identity does not carry
into a new run. Persistent checkpoint recovery keeps its existing exact-ID binding. Missing, invalid or conflicting
matching IDs cannot enable automatic reuse, and unrelated pre-existing tags keep the default collision behavior.

### PowerShell-authored package configuration

For modules where you want the whole release in PowerShell, declare the package config inline. It maps to
`ProjectBuildConfiguration`, exports to JSON, and runs through the same engine.

```powershell
Build-Module -ModuleName 'PSParseHTML' {
    New-ConfigurationManifest @Manifest
    New-ConfigurationBuild @ModuleBuild
    New-ConfigurationArtefact @PackedModule

    New-ConfigurationPackageBuild `
        -Name 'HtmlTinkerX' `
        -RootPath '.\Sources' `
        -ExpectedVersionMap @{ HtmlTinkerX = '2.0.X' } `
        -ExpectedVersionMapAsInclude `
        -Configuration Release `
        -StagingPath '.\Artefacts\ProjectBuild' `
        -CleanStaging `
        -CreateReleaseZip `
        -CertificateThumbprint 'YOUR_CERTIFICATE_THUMBPRINT' `
        -CertificateStore CurrentUser `
        -PublishNuget `
        -PublishSource 'https://api.nuget.org/v3/index.json' `
        -PublishApiKeyFilePath 'C:\Support\Important\NugetOrgEvotec.txt' `
        -BuildBeforeModule `
        -ProvideLocalNuGetFeed `
        -UseAsReleaseVersionSource

    New-ConfigurationRelease `
        -StageRoot '.\Artefacts\UploadReady' `
        -VersionSource PackageBuild `
        -PrimaryProject 'HtmlTinkerX' `
        -SynchronizeModuleVersion `
        -PublishOrder NuGet, PowerShellGallery, GitHub

    New-ConfigurationPublish `
        -Type PowerShellGallery `
        -FilePath 'C:\Support\Important\PowerShellGalleryAPI.txt' `
        -Enabled

    New-ConfigurationPublish `
        -Type GitHub `
        -UserName 'EvotecIT' `
        -RepositoryName 'PSParseHTML' `
        -FilePath 'C:\Support\Important\GithubAPI.txt' `
        -OverwriteTagName 'PSParseHTML-v<ResolvedReleaseVersion>' `
        -GenerateReleaseNotes `
        -Enabled
} -ExitCode
```

The direct PowerShell route covers the project-build schema with first-class parameters and the `-Options`
hashtable for additional fields.

## How Version Coordination Works

`New-ConfigurationRelease` automatically coordinates the module with `-PrimaryProject` when `ProjectBuild` or
`PackageBuild` is selected as the version source. `-SynchronizeModuleVersion` remains available as an explicit
declaration for readability. This does not, by itself, assign one version to every NuGet package in the repository;
use `AlignPackageVersions` or a shared version track for that package group.

For an initial coordinated publish, duplicate NuGet versions are release conflicts rather than successful skips.
Duplicate tolerance is enabled only when resuming a checkpoint that proves the same NuGet lane was already
attempted, so an occupied package version cannot silently lead to an older PSGallery or GitHub release.

PowerForge makes the version decision in this order:

1. Resolve the next available module version from the module X-pattern and module history.
2. Use that version as a floor for `-PrimaryProject` in the one package lane marked `-UseAsReleaseVersionSource`.
3. Resolve the primary project's normal candidate from its X-pattern and NuGet history.
4. Select the higher numeric version. At the same numeric version, a stable X-pattern candidate does not erase a
   configured module prerelease; explicit prerelease versions retain normal semantic-version ordering.
5. If `AlignPackageVersions` is enabled, apply the final version to every project in the primary project's matching
   ordinary X-pattern group or named `VersionTrack` alignment group.
6. Synchronize the module manifest, artifacts, staging metadata, and publish operations to the final primary-project
   version.

### What AlignPackageVersions changes

`AlignPackageVersions` defaults to `false`. Omitting it from `project.build.json` has the same behavior as setting it
to `false`: the module and `PrimaryProject` coordinate, while other packages follow their normal project-build version
policy. Ordinary X-pattern entries resolve independently; named `VersionTracks` already coordinate their members.

| Module synchronization | Package alignment | Result |
| --- | --- | --- |
| Disabled | Disabled | The module uses module history. Ordinary package X-patterns resolve independently; each `VersionTrack` applies its configured exact version or anchor-derived X-pattern version to all members. |
| Disabled | Enabled | The module still uses module history. Ordinary packages with the same X-pattern align; every named X-pattern `VersionTrack` remains a separate alignment group, while exact-version tracks remain exact. |
| Enabled | Disabled | The module matches `PrimaryProject`. Other ordinary package X-patterns resolve independently; `VersionTracks` continue coordinating their own members. |
| Enabled | Enabled | The module matches `PrimaryProject`. The primary project's ordinary X-pattern group or named X-pattern `VersionTrack` receives the coordinated floor; exact-version tracks remain exact and must be compatible with that floor. Other groups remain independent. |

For ordinary `ExpectedVersion` and `ExpectedVersionMap` entries, `AlignPackageVersions` groups projects by their
configured X-pattern. All ordinary projects configured with `2.1.X` form one group, while ordinary projects configured
with `1.4.X` form another. Each group is stepped from the highest NuGet version found for a package in that group.
The module floor is applied only to the group containing `PrimaryProject`.

`VersionTracks` are explicit release trains and define their own boundaries:

- With alignment disabled, each track applies one version to all members: either its configured exact version or an
  X-pattern version resolved from its configured anchor.
- With alignment enabled, each X-pattern track becomes its own alignment group. Two named X-pattern tracks using the
  same pattern do not merge with each other or with ordinary projects using that pattern.
- An exact-version track never becomes an alignment group. Its configured exact version is still applied to all members.
- When `PrimaryProject` belongs to an aligned track, the module floor applies to the whole track.
- When alignment is disabled, an anchor-derived track version below the module floor is rejected instead of splitting
  the track by raising only the primary project.
- When `PrimaryProject` belongs to an exact-version track, an exact version below the module floor is rejected; a
  compatible exact version remains exact and is shared by the module and every track member.

Ordinary exact versions outside `VersionTracks` do not participate in X-pattern alignment. Such an exact version remains
exact unless it belongs to the primary project and is below the coordinated module floor, in which case validation fails
before project files change.

### Example: alignment disabled

Assume this illustrative package configuration:

```json
{
  "ExpectedVersionMap": {
    "Mailozaurr": "2.1.X",
    "Mailozaurr.Application": "2.1.X",
    "Mailozaurr.Cli": "2.1.X"
  },
  "ExpectedVersionMapAsInclude": true,
  "AlignPackageVersions": false
}
```

and these histories:

| Deliverable | Current published version | Normal next candidate |
| --- | ---: | ---: |
| Mailozaurr module | `2.1.6` | module floor `2.1.7` |
| Mailozaurr package | `2.0.12` | `2.1.0` |
| Mailozaurr.Application | `2.1.5` | `2.1.6` |
| Mailozaurr.Cli | not published | `2.1.0` |

The resolved release is:

| Deliverable | Resolved version | Reason |
| --- | ---: | --- |
| Mailozaurr module | `2.1.7` | Synchronized to the primary project |
| Mailozaurr package | `2.1.7` | Raised from `2.1.0` to the module floor |
| Mailozaurr.Application | `2.1.6` | Keeps its independent NuGet candidate |
| Mailozaurr.Cli | `2.1.0` | Keeps its independent NuGet candidate |

This is the correct choice when companion packages have independent release histories. The combined GitHub release may
contain packages with different versions; only the module and primary package are guaranteed to match. If the repository
uses `VersionTracks`, members of each track still share their anchor-derived version even though alignment is disabled.

### Example: alignment enabled

Using the same histories, change the JSON setting to:

```json
{
  "ExpectedVersionMap": {
    "Mailozaurr": "2.1.X",
    "Mailozaurr.Application": "2.1.X",
    "Mailozaurr.Cli": "2.1.X"
  },
  "ExpectedVersionMapAsInclude": true,
  "AlignPackageVersions": true
}
```

The three packages share `2.1.X`, so they form one aligned group. Their NuGet-derived group candidate is `2.1.6`,
while the module floor is `2.1.7`. The module floor wins and the complete release uses:

| Deliverable | Resolved version |
| --- | ---: |
| Mailozaurr module | `2.1.7` |
| Mailozaurr package | `2.1.7` |
| Mailozaurr.Application | `2.1.7` |
| Mailozaurr.Cli | `2.1.7` |

Use alignment when those packages are one release train and should always carry the same version.

### Example: NuGet history is ahead

If the module floor is `2.1.7` but a package in the aligned `2.1.X` group is already published as `2.1.9`, the group
candidate becomes `2.1.10`. That higher numeric candidate wins:

| Deliverable | Resolved version |
| --- | ---: |
| Module | `2.1.10` |
| Primary package | `2.1.10` |
| Other packages in the `2.1.X` group | `2.1.10` |

Synchronization therefore protects both histories: module history prevents the package release from moving backward,
and NuGet history can move the module release forward.

### Example: different version groups

Consider this configuration:

```json
{
  "ExpectedVersionMap": {
    "Suite.Core": "2.1.X",
    "Suite.Rendering": "2.1.X",
    "Suite.LegacyBridge": "1.4.X",
    "Suite.Protocol": "3.0.5"
  },
  "ExpectedVersionMapAsInclude": true,
  "AlignPackageVersions": true
}
```

If `Suite.Core` is `PrimaryProject`, the module floor applies to the `2.1.X` group containing `Suite.Core` and
`Suite.Rendering`. `Suite.LegacyBridge` aligns only within the separate `1.4.X` group, and the exact
`Suite.Protocol` version remains `3.0.5`. Enabling alignment does not force these four packages onto one universal
version.

### Prerelease example

Suppose the configured module prerelease produces a floor of `2.1.7-beta.2`, while the package X-pattern produces the
stable numeric candidate `2.1.7`. PowerForge keeps `2.1.7-beta.2`; the generated stable X-pattern candidate cannot
silently turn a prerelease run into a stable release.

Explicit versions retain normal semantic-version ordering. For example:

```text
2.1.7-beta.1 < 2.1.7-beta.2 < 2.1.7-rc.1 < 2.1.7
```

A genuinely higher numeric candidate such as `2.1.8` still wins and becomes the final module/package version.

### Invalid configurations

PowerForge rejects coordinated versioning before changing project files when:

- `PrimaryProject` is missing or does not match a packable project name or package ID.
- More than one active lane is marked `UseAsReleaseVersionSource`.
- The selected lane runs after the module.
- The module and primary package use incompatible version lines, such as module `2.1.X` and package `2.0.X`.
- The primary package uses an exact version below the module floor.
- Version updates are disabled for the selected package lane.

`BuildBeforeModule` is enough to express dependency order for a single package lane. Use `Release.BuildOrder` only when
several lanes need an explicit order.

### Choosing whether to align

Enable `AlignPackageVersions` when:

- the packages are released and supported as one versioned product;
- the module consumes those packages as one coordinated dependency set;
- users expect every package asset in the release to carry the same version.

Leave it disabled when:

- companion packages have independent compatibility or release policies;
- a repository intentionally contains several product/version lines;
- only the module and `PrimaryProject` need to match.

## One GitHub Release

Choose one GitHub publisher. The normal unified shape is:

- package lane: `-PublishNuget`
- module publish segment: `-Type GitHub`
- release order: `NuGet`, `PowerShellGallery`, `GitHub`

The module GitHub operation uploads the staged module and package assets together. Do not also set `-PublishGitHub`
on `New-ConfigurationProjectBuild` or `New-ConfigurationPackageBuild` unless two separate GitHub operations are
intentional.

## JSON Or Direct PowerShell

Both forms use the same model.

JSON remains the canonical interchange format for CI, schema validation, generated configs, and exact
round-tripping:

```powershell
Build-Module -ModuleName 'PSParseHTML' {
    New-ConfigurationProjectBuild -ConfigPath '.\Build\project.build.json' -BuildBeforeModule
}
```

PowerShell is the maintainer authoring experience for module repositories:

```powershell
Build-Module -ModuleName 'PSParseHTML' {
    New-ConfigurationPackageBuild -RootPath '.\Sources' -ExpectedVersionMap @{ HtmlTinkerX = '2.0.X' }
}
```

The same model supports:

- `Invoke-ModuleBuild -JsonOnly -JsonPath .\Artefacts\powerforge.release.json`
- import/export of the package/release section
- generated `Build/release.json` for CI if the repo wants checked-in JSON
- pure `Build-Module.ps1` for repos that prefer PowerShell DSL only

## Validate The Complete Staged Release

Use the top-level `Validation.AfterStaging` action when a repository needs to prove that its module, NuGet packages,
CLI archives, manifest, and checksums work together before any registry or GitHub publication. This action belongs in
`powerforge.release.json`, not in a module `BeforePublish` hook, because only the release engine sees the complete asset
set.

```json
{
  "Outputs": {
    "Staging": {
      "RootPath": "../Artefacts/UploadReady/Release"
    }
  },
  "Validation": {
    "AfterStaging": [
      {
        "Name": "Validate release artifacts",
        "FilePath": "Test-ReleaseReady.ps1",
        "WorkingDirectory": "..",
        "TimeoutSeconds": 1800
      }
    ]
  }
}
```

PowerForge passes a JSON context file through `POWERFORGE_CONTEXT`. The context includes the resolved version,
module staging path, release manifest and checksums paths, staging root, and the final staged asset paths. Convenience
environment variables expose the same primary values, including `POWERFORGE_RELEASE_VERSION`,
`POWERFORGE_RELEASE_MANIFEST`, and `POWERFORGE_MODULE_STAGING_PATH`.

The action runs in both Build and Publish modes. Build mode creates and validates the release without publishing it.
Set `PublishOnly` on an action that requires signed publication artifacts. The action runs only when a selected
module, package, or tool lane will publish.
Explicit `SignAssemblies` and `SignPackages` requests apply to local Build mode without requiring a release
checkpoint. A certificate alone keeps the ordinary Build defaults unsigned. Documentation mode skips package builds,
including their signing and publication steps, even when the package configuration requests them.
Publish mode continues only after every enabled action succeeds, and publishes the exact validated package and module
checkpoints without rebuilding them. A missing script, invalid timeout, non-zero exit code, cancellation, or timeout
fails the release before NuGet, PowerShell Gallery, or GitHub is changed.

## Naming

Use "release" only for the coordinated top-level artifact set, usually the thing that gets a GitHub tag,
manifest, checksums, and user-facing release notes.

For .NET/NuGet work, prefer package-oriented names:

- `New-ConfigurationProjectBuild` for the JSON-backed bridge to the existing project build engine.
- `New-ConfigurationPackageBuild` for inline package discovery, versioning, pack, sign, and package-publish defaults.
- `New-ConfigurationPackageVersionTrack` if the inline DSL needs a focused helper for `VersionTracks`.
- `New-ConfigurationPublish` or `New-ConfigurationReleasePublish` for destinations such as NuGet, PowerShell Gallery, and GitHub.
- `New-ConfigurationRelease` only for cross-output coordination: staged root, manifest, checksums, tag template, shared version source, build order, and publish order.

That avoids describing `.nupkg` output as a "release" before it actually participates in the repo-level release.

## Release Protection

Source-state and provenance checks are opt-in. Signing a module or publishing it to GitHub does not enable them.
When no `ReleaseProtection` segment is configured, the module pipeline does not require a clean checkout, does not
compare release inputs with the planned source snapshot, and does not add PowerForge provenance files to packed
modules. Reserved provenance files left by an earlier protected run are removed from package staging while the
feature is disabled.

Choose only the protection the release needs:

```powershell
# Check only when the plan is created.
New-ConfigurationReleaseProtection -RequireCleanSource

# Keep the release inputs clean and unchanged through packaging and publication.
New-ConfigurationReleaseProtection -RequireSourceUnchanged

# Add signed provenance to eligible signed GitHub module artefacts.
New-ConfigurationReleaseProtection -GenerateProvenance
```

`RequireSourceUnchanged` implies `RequireCleanSource`. `GenerateProvenance` implies both source checks and also
requires module signing, at least one artefact, and a GitHub release destination. Manifest, Documentation, and
Build gate runs leave provenance generation and its implied checks inactive; an explicitly selected clean or
unchanged-source check still applies in those modes.

Builds with unchanged-source protection and the coordinated release's deferred module checkpoint preserve the
source development bootstrapper. The current loader is generated in package staging instead. This keeps a
committed development loader from being rewritten, removed, or replaced by the release build itself while the
source-integrity checks remain enabled. Ordinary unprotected builds retain their source-loader refresh behaviour.

The equivalent JSON segment is:

```json
{
  "Type": "ReleaseProtection",
  "Configuration": {
    "RequireCleanSource": false,
    "RequireSourceUnchanged": false,
    "GenerateProvenance": true
  }
}
```

## Verify the published release

Add `-VerifyPublished` to your existing `New-ConfigurationRelease` line to check a coordinated module release after publishing.
Verification is off by default.

```powershell
New-ConfigurationRelease -VersionSource ProjectBuild -PrimaryProject 'Contoso.Core' -VerifyPublished
```

For a module pipeline JSON configuration, set `"VerifyPublished": true` in the `Release` segment's `Configuration`.
PowerForge checks the exact packages on NuGet.org, the exact module package on the PowerShell Gallery, and the
expected assets on public GitHub releases. It checks destinations in parallel and waits for registry indexing
for up to two hours. Use `-VerificationTimeoutSeconds` or the matching JSON setting to choose a budget from 1 to 86400 seconds.
New NuGet.org checks record indexing, download and content verification separately. PowerForge compares
the package identity and NuGet content hash with the local upload, allowing repository countersigning.
Older reports without a hash retain their availability check. The report saves progress as results arrive.
Retrying it skips completed targets and respects server retry delays.
Build, documentation, and plan runs skip this check.

The report is written under your release stage root, in `metadata/published-release-<module>-<version>.json`.
If that root is inside temporary module staging, PowerForge uses the project's default `Artefacts/UploadReady` root so the report survives cleanup.
It distinguishes verified, pending, failed, and unsupported destinations. An incomplete read-back is reported
separately from the upload result. Use the report path printed by the publisher to retry the unfinished checks.
Destinations need an exact recorded public endpoint. NuGet source names without a recorded endpoint, private
feeds, and earlier publications without destination evidence are marked skipped.

```powershell
powerforge release verify-published --report ./Artefacts/UploadReady/metadata/published-release-Contoso-1.2.3.json
```

The retry only reads the registry endpoints and updates the report. It exits with code 0 when every target
is verified and 1 when any target still needs attention. Use [release artifact validation](PSPublishModule.ReleaseValidation.md)
for signature checks and product-specific smoke tests.

## Saving Version Changes To Git

A release writes the new version into tracked files: the module manifest, project files, and other version
metadata. `CommitVersionChanges` saves those changes to Git once every publish step has succeeded, so the
repository shows the version that shipped. It is off by default and takes one line to turn on:

```powershell
New-ConfigurationRelease -VersionSource ProjectBuild -PrimaryProject 'Contoso.Core' -CommitVersionChanges Push
```

In `release.json` or `project.build.json`, add `"CommitVersionChanges": "Push"` at the top level.

- `Off`: leave the version changes uncommitted.
- `Commit`: commit them on the current branch with the message `Release <name> <version>`.
- `Push`: commit them and push that commit to the branch's configured upstream. It never forces, rebases, pulls,
  or pushes tags. A branch without an upstream keeps the commit local and says how to set one.

Only files whose changes are limited to the version numbers this release wrote are committed, and the commit holds
exactly the content that was checked, using your Git identity and signing settings (commit hooks do not run). Generated build output,
other uncommitted or untracked work, and anything already staged are left as they were. Version edits you made
yourself before the release are never committed, and a version file that already held your own edits is skipped
with a warning.

This step never fails or blocks a release, and a warning preference such as `-WarningAction Stop` does not turn its
warning into a failure. A failed publish, a moved `HEAD`, a detached checkout, a rejected push (protected branch or
a newer remote commit), no network, or Git not being available each becomes a single warning that says what was
left and, where there is one, the command that finishes it. The Git commands run as part of the release, so a slow
push adds its time. When a release stops before committing, it records the files it stamped; the next successful
run of the same release commits them once, and running it again finds nothing to commit. A two-phase release (build
now, publish later) records its stamps in the build phase and commits them after publishing. Plans, validation runs, and runs whose
selected lanes publish nothing never commit. When a release runs another release host (for example
`release.json` building a module or project packages), only the outermost one commits, and a release whose lanes
stamp more than one checkout leaves the commits to you.

## Non-Goals

- Do not make `Build-Module.ps1` responsible for NuGet package publishing mechanics.
- Do not make `Build-Project.ps1` know module artifact layout or PSGallery publishing.
- Do not duplicate signing, GitHub release, tag conflict, checksums, or staging logic in consumer repos.
- Do not require publishing intermediate NuGet packages before the module can build.

## Recommended Engine Model

Keep three layers:

1. Module lane
   - Existing `Invoke-ModuleBuild` / `Build-Module` DSL stays the source for module build details.
   - Module publish settings can stay as `New-ConfigurationPublish -Type PowerShellGallery` for direct module builds.
   - Unified release may override whether the module is built, signed, published, or only staged.

2. Package lane
   - Existing `Invoke-ProjectBuild` / `project.build.json` remains the source for NuGet package discovery, versioning, packing, signing, and NuGet.org publishing.
   - In unified mode, disable package GitHub publishing when top-level GitHub publishing is active, so assets are uploaded once.

3. Release lane
   - `New-ConfigurationRelease` owns the module-pipeline coordination slice: staged root and the single top-level GitHub asset set.
   - The broader `Invoke-PowerForgeRelease` engine remains the long-term owner for checksums, release manifests, and richer graph planning.
   - `BuildBeforeModule` and optional `Release.BuildOrder` declare phase order instead of relying on script call order.

## Release Phases

The release runtime executes these phases:

1. Load and validate every section.
2. Resolve one release version from `VersionTracks`, `ExpectedVersionMap`, explicit module version, or a declared primary package. Publish-mode auto-versioning also skips occupied unified GitHub tags/releases.
3. Plan packages and module before doing any destructive or publishing work.
4. If the module needs packages from this same release, build packages to a local staging feed first.
5. Build the module against either project references or the staged local package feed.
6. Stage all module, package, tool, installer, and other selected assets into one upload-ready folder.
7. Write `release-manifest.json` and `SHA256SUMS.txt` for that staged set.
8. Run every enabled `Validation.AfterStaging` action against the complete staged release.
9. Publish the validated NuGet package files.
10. Publish the checkpointed module to PSGallery or the configured private gallery without rebuilding it.
11. Publish one GitHub release from the staged asset list, with visible per-asset byte progress and an explicit created-versus-recovery result.

This keeps publication fail-fast while avoiding a half-published release where NuGet is updated before the
module can even be built.

## Build-Module Runtime Behavior

`Build-Module {}` keeps its current module-only behavior when no project/release segments are present.
When `New-ConfigurationProjectBuild`, `New-ConfigurationPackageBuild`, or `New-ConfigurationRelease` is
present, `Invoke-ModuleBuild` now keeps those segments in the module pipeline plan:

1. collect normal module segments into the existing module pipeline spec
2. collect project/release segments into package/release plan sections
3. export those segments with the module JSON plan when `-JsonOnly` is used
4. execute `BuildBeforeModule` package lanes before module staging
5. inject package output folders as additional NuGet restore sources when `ProvideLocalNuGetFeed` is enabled
6. stage module and package file assets when `Release.StageRoot` is configured
7. publish one top-level GitHub release from the staged asset list when a GitHub `Publish` segment is enabled

That means consumer repos can stay with one script and one DSL block, while PowerForge still keeps one reusable
implementation for package build, module build, and GitHub publishing.

For a package-only publication through the module pipeline, pass
`-IncludeModulePublishing:$false` to `Build-Module` / `Invoke-ModuleBuild`. This removes
module repository and module GitHub publish segments before the `Publish` gate can enable
them. Project and package publishers, including NuGet, keep their configured behavior;
select their destinations in the project/package configuration. The switch works with
`-Settings`, legacy `-Configuration`, and JSON `-ConfigPath` input, and defaults to `$true`.
Use `-JsonOnly -JsonPath ...` with the same selection to inspect the retained segments
without building, signing, or publishing.

## Runtime Contract

- `New-ConfigurationProjectBuild` references existing `project.build.json` files from `Build-Module {}`.
- `New-ConfigurationPackageBuild` declares inline package build settings with first-class parameters for the
  current project-build options and `-Options` for additional fields.
- `New-ConfigurationRelease` declares repo-level coordination settings such as stage root, version source,
  primary project, build order, and publish order.
- `ModulePipelineSpec` JSON serialization and deserialization preserve these segments.
- `ModuleBuildPreparationService` resolves and exports package/release paths relative to the module project
  root while leaving secret-file paths untouched.
- `ModulePipelinePlan` keeps enabled package/release segments explicitly instead of silently dropping them.
- `ModulePipelineRunner` runs enabled `ProjectBuild` and `PackageBuild` lanes with `BuildBeforeModule` before
  module staging/build starts, and exposes the resulting `ProjectBuildHostExecutionResult` values in
  `ModulePipelineResult.ProjectBuildResults`.
- Inline `PackageBuild` settings map back into the existing shared `ProjectBuildConfiguration` and execute
  through `ProjectBuildHostService`; cmdlets remain thin DSL emitters.
- `ProvideLocalNuGetFeed` now requires built `.nupkg` outputs and appends their directories to
  `ModuleBuildSpec.NuGetRestoreSources`.
- Module binary publish uses `RestoreAdditionalProjectSources` so release-local packages are added without
  discarding normal project or NuGet.config sources.
- A `Release` segment plus an enabled GitHub `Publish` segment stages module artifacts and `.nupkg` outputs
  under `StageRoot` (`modules` and `nuget`) and publishes one GitHub release from that combined asset list.
- Release staging writes `metadata/release-manifest.json` and `metadata/SHA256SUMS.txt` and includes them in
  the top-level GitHub asset list.
- `ModulePipelineResult.ReleaseCoordinationResult` reports the staged module/package assets and GitHub result.
- `Release.VersionSource`, `PrimaryProject`, lane-level `UseAsReleaseVersionSource`, and
  `SynchronizeModuleVersion` produce one module/package version decision.
- Publish runs preflight the synchronized module version before the first remote package publish.
- A credential-free checkpoint records the source commit, exact versions and completed destinations.
  Run the same Publish command again after a partial release. PowerForge retains the resolved version, skips
  completed operations and reports which destinations are still pending. Duplicate NuGet pushes on recovery
  count as success, including when a push finished just before the process stopped.
- A different source commit or pinned release version starts a fresh release and archives the prior checkpoint.
  To restart deliberately, set `New-ConfigurationRelease -RestartRelease` (alias `-Fresh`) or
  `"RestartRelease": true` in the Release segment. `ResumeIncompleteRelease` remains available to preserve a
  checkpoint across an identity change. Source, operation and payload checks still apply.

To validate a candidate before publishing, run the synchronized publish configuration with
`New-ConfigurationRelease -PrepareOnly` (or `"PrepareOnly": true` in its JSON configuration).
Use the intended signing settings from the start. Preparation builds the packages and stages the
release assets without publishing or installing. Test those assets and keep the workspace and cache intact.
Keep the source files unchanged, including the build script and JSON. For PowerShell, pass switches
from script parameters at invocation time. Use `-PrepareOnly` for preparation and
`-ResumeIncompleteRelease -ReusePreparedPackages` for publication. To discard an unsubmitted candidate,
use `-PrepareOnly -RestartRelease` to archive its checkpoint and prepare again.

For JSON, use PowerForge 3.0.213 or later and leave `"PrepareOnly": true` in the Release configuration
for all steps. **Older CLIs can ignore this setting and publish immediately.** Check the executable
before the first run and use the same binary through publication.

```powershell
$cli = (Get-Command powerforge -CommandType Application -ErrorAction Stop).Source
$helpText = & $cli --help | Out-String
if ($LASTEXITCODE -ne 0 -or $helpText -notmatch '--resume-prepared') {
    throw 'This PowerForge CLI does not support prepared releases.'
}
& $cli pipeline --config Pipeline.json
```

After successful validation, add `--resume-prepared` to the final command to publish the tested candidate.
Use `--restart-preparation` instead to archive an interrupted or unsubmitted preparation and start again.
Both switches act in memory. Changing the file itself invalidates the source fingerprint.
PowerForge checks the source, engine, SDK, resolved dependency files, signing policy and cached payload.
A changed candidate requires fresh preparation. An unsigned build cannot satisfy a signed release.
Preparation requires a fresh synchronized publish plan and excludes controlled provenance workflows.

Runtime staging uses up to two concurrent no-build publish calls by default on hosts with at least
four logical processors. Shared or uncertain output paths stay sequential. Set
`ToolPublishParallelism` to 1 to serialize staging.

For a partial publication with a complete payload cache, add `ReusePreparedPackages` alongside
`ResumeIncompleteRelease` to retain the
prepared NuGet packages, symbols and project release ZIPs
without another build, pack or signing pass. This also accepts existing schema-5 checkpoints.
The cache contents, package identities, versions and source snapshot are checked before publication.
Every packable cached project needs a primary package, and its lane needs `OutputPath` or `StagingPath`.
Payload-free, non-packable projects retain their identities through a read-only project plan.
Module preparation and destination checks run normally. Missing or corrupt payloads fail recovery
and preserve the checkpoint. Controlled provenance rebuilding uses the normal release path.

### Integrity checks during package publication

PowerForge checks the release inventory and private package copies before guarded uploads and retries.
On a fixed local NTFS volume it can reuse a SHA-256 digest while an open read handle blocks writes and
deletion. Each pass checks the current file identity and change token. A changed identity stops publication.
Other filesystems, redirected directories and files beyond the limit of 1,024 held handles per input set
get a fresh hash. Handles close when publication ends, including on failure or cancellation.
A resumed run validates the files again. Source and credential checks still run for each guarded attempt.

### Gallery retries and release logs

The public Gallery can return HTTP 413 intermittently. The managed publisher checks the exact version and package hash, and uploads the same bytes again only after repeated 404 responses. It makes up to five further attempts, after 30 seconds, 90 seconds, 3, 5 and 10 minutes, and fails when the Gallery still has no such version.

PowerForge retries transient upload errors (including HTTP 413) from `Publish-PSResource` and
`Publish-Module` on the public PowerShell Gallery. It makes up to three attempts
with 30-second and 90-second waits. PowerForge checks the exact version before
uploading and before each retry. A
version that becomes visible after the attempt started can finish the Gallery
step without another push. An inconclusive read stops the retry so the next
Publish can verify the exact version. Authentication, validation, and version
conflicts fail immediately.

A coordinated checkpoint keeps the destination, observed attempt count, UTC time,
and redacted error from the last failed attempt for each operation. A retry shows
the previous error for pending destinations. The plain-text run log alongside the
checkpoint in `.git/powerforge/coordinated-release` is appended across runs and stays
available after a release completes. It records release status and publish failures.

## Promote the changelog during publication

Add a changelog to the existing synchronized release declaration:

```powershell
$changelog = New-ConfigurationChangelog -Path CHANGELOG.MD -RequireEntries
New-ConfigurationRelease -VersionSource ProjectBuild -PrimaryProject 'Contoso.Core' -Changelog $changelog
```

The path is relative to the Git checkout root, including when the module lives in a subdirectory.
The defaults are `### Unreleased` and `### {Version} - {Date}`, with the date in UTC.
Use `-UnreleasedHeading` and `-SectionFormat` for another heading level or format. PowerForge
recognizes Markdown list and table entries, and preserves their surrounding Markdown when
moving the section. With `-RequireEntries`, an empty Unreleased section stops the release
before uploads unless a populated section already exists for the exact version. If both
sections contain entries, merge them into the version section before retrying.

In a module pipeline JSON file, put the same object under the Release segment's
`Configuration.Changelog`. Alternatively, add the following property to the referenced
`project.build.json`:

```json
{
  "Changelog": {
    "Path": "CHANGELOG.MD",
    "UnreleasedHeading": "### Unreleased",
    "SectionFormat": "### {Version} - {Date}",
    "RequireEntries": true
  }
}
```

Use one declaration per coordinated release. The project JSON form also works for a
standalone `Invoke-ProjectBuild` publication. A standalone build promotes the changelog
after its own configured destinations succeed. Coordinated checkpoint recovery applies to
the synchronized module release. The outer release manifest used by `Invoke-ProjectRelease`
has a separate staged publication flow. Declare the changelog in the synchronized module
pipeline or in a standalone `project.build.json`.

PowerForge supplies the prepared section to GitHub when it creates a release. It moves the
section locally only after all configured publishers succeed. Until then, the changelog stays
unchanged. If publication stops while the local file is being finalized, running Publish
again recognizes an already-written section and completes the checkpoint without pushing
the packages again. The release tag still points to the source commit used for the built
artifacts. Commit the promoted changelog with your normal repository workflow afterward.

To migrate from a repository changelog script, remove the pre-publish `-Check` call and the
post-build call that moves Unreleased based on `$?`. Add either declaration above to the same
build entry point and keep the existing version source and publish destinations. For a live
release that started under the old configuration, finish that release before enabling the
built-in changelog for the next release.

## Validation Contract

Use run modes through the same JSON-first wrapper in CI and at release time:

- `Manifest`: refresh module metadata without package builds or publishing.
- `Build`: resolve coordinated versions, build packages, feed them to the module build, and stage artifacts without publishing.
- `Publish`: rebuild or reuse the exact coordinated package state and publish in `Release.PublishOrder`.

For PSPublishModule's self-build, the practical sequence is:

```powershell
.\Build\Build-Project.ps1 -RunMode Manifest -ModuleOnly
.\Build\Build-Project.ps1 -RunMode Build
.\Build\Build-Project.ps1 -Publish
```

`Build-Project.ps1` is also the canonical interactive publish entrypoint for this repository.
It publishes the versions and content in the current working tree; it does not require a clean
checkout, a committed version bump, or an exact Git commit. Changing the script's default
`RunMode` from `Build` to `Publish` is equivalent to passing `-Publish` and is supported for the
maintainer's F5 workflow.

The release still signs configured outputs, validates the module, signs NuGet packages, writes
archive and executable SHA-256 values to the standalone tool manifest, and publishes the unified
GitHub release last. For this entrypoint, Git commit metadata is optional and is not a publication gate.

Release plans are written under the ignored repository-level `Artefacts` directory so
machine-specific absolute paths do not create tracked release churn.

The Build gate should report the same resolved version for the primary package and module, list the local NuGet
source added for the module build, and show the combined module/package assets under `Release.StageRoot`.

## Recommendation

Make `Build-Module {}` the primary authoring surface for module repositories, and let it declare project
packages, release staging, and publish targets through proper `New-Configuration*` segments.

The important boundary is internal: those segments should translate into the shared unified release model
instead of making module build reimplement NuGet, PSGallery, and GitHub release mechanics.

That gives PSParseHTML the one-button release you want while keeping:

- module build rules in the module DSL
- NuGet package rules in project build
- shared release/version/publish behavior in PowerForge
- GitHub release upload as one final staged asset transaction
