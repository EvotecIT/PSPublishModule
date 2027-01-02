# Apple App Release Helpers

PowerForge owns the repeatable Apple release path for native Apple projects:

1. create an `.xcarchive` with `xcodebuild archive`
2. upload that archive to App Store Connect with `xcodebuild -exportArchive`
3. wait for the exact build and report upload/processing failures with stable diagnostic codes
4. prepare metadata, app information, screenshots, TestFlight, review, and public release through explicit actions
5. notarize and assess Developer ID macOS artifacts when the product ships outside the Mac App Store

The helpers live in shared `PowerForge` services first and are exposed through thin
PowerShell cmdlets, so the same release logic can be reused by scripts, tests, CLI,
and future project release pipelines.

Mac Catalyst archives separate uninstalled package outputs by effective platform.
An embedded native macOS helper can therefore share static Swift package products with
the Catalyst app without colliding intermediate object files.

## Native .NET Mac App Store archives

An Apple target can set `DotNetPublishInstallerId` and point `ProjectPath` at a
PowerForge dotnet-publish JSON config, or its unified release wrapper. This selects
one `MacApp` installer with `AppStore=true`, one target, runtime and framework.
The bundle, team, marketing version and build must match the Apple target.

The shared packager requires a self-contained single-file payload with native
libraries left outside the executable, sandbox entitlements, an Apple distribution
application identity, and a Mac installer distribution identity. It signs nested
Mach-O code before the app, creates a `.pkg` with `productbuild`, and verifies the
expanded installer payload. Non-code content moves to `Contents/Resources`;
applications must resolve bundle resources there. Optional provisioning profiles
must match the team/bundle, remain unexpired, and permit Store distribution.

`apple-release Archive --config powerforge.release.json --plan` previews the lane;
omit `--plan` to package and create the local `.xcarchive`. Local .NET archives do
not need Xcode provisioning updates. Export/upload still use the Apple export
service and require distribution-signed qualification. This backend uses explicit
versions, not Xcode project generation, automatic version mutation, or the Swift
exact-package snapshot mode.

`ThirdPartyNoticesManifestPath` and `DependenciesPath` optionally generate notices
from the published `.deps.json`. The reviewed manifest declares exact package
versions and hashed license texts. Unknown versions or changed texts fail
packaging. The output includes full notices and a runtime package inventory in
`Contents/Resources/Licenses`.

## Local Deployment

Use the config-driven CLI for the everyday developer loop. It reads the same targets,
schemes, bundle identifiers, project paths, and Mac Catalyst variants as the release
flow and defaults to Debug. Each source-bound build uses fresh DerivedData;
successful deployments retain the app under a stable per-repo/platform/scheme
result root. This path does not reuse Xcode intermediate build products.

```text
powerforge apple-deploy --platform iOS --profile Plus
powerforge apple-deploy --platform iOS --profile Free
powerforge apple-deploy --platform macOS --profile Plus
```

Consumer repositories that require a source-bound local deployment can route
`apple-deploy` through `scripts/Invoke-PinnedPowerForge.ps1`. The helper builds
the CLI from one reviewed PSPublishModule commit and accepts any clean consumer
branch for local deployment; publication commands continue to require a clean
consumer `main` equal to `origin/main`.

The top-level `scripts/` directory holds the pinned Apple runner entry points
used by the TestFlight worker and the private screenshot workflow. A calling
repository can select and validate a reviewed PowerForge commit before starting
its CLI. Keep those entry paths compatible when changing the runner. Put
reusable trust checks, recovery decisions, and receipt validation in the
PowerForge Apple engine so every host applies the same rules.

The iOS/iPadOS/watchOS device path runs `xcodebuild build`, installs with
`xcrun devicectl`, and launches the selected profile. The macOS path builds the
native or Mac Catalyst product, atomically replaces the app in `/Applications`,
and launches the installed copy. Use `--plan` for a no-build selection check,
`--no-launch` to install only, or `--install-root ~/Applications` when a per-user
location is preferred.

Set a target's optional `ProductName` when its built `.app` name differs from its
scheme; PowerForge also discovers the sole app product when that is unambiguous.
Concurrent runs for the same build cache or install destination fail fast instead
of corrupting DerivedData. If a locked device accepts installation but rejects
launch, the receipt keeps `installSucceeded: true`, sets `deviceLocked: true`, and
returns failure because the selected profile was not applied to a running app.
Physical-device deployment requires `--device`, `--device-id`, or
`LocalDeployment.DefaultDevice`, including when planning. A name or model selector
is resolved once; build, installation, and launch keep the same device identifier.
Standalone `New-AppleAppBuild` still accepts a generic platform destination.

Console output includes installation warnings and the failed process's stdout
and stderr excerpts, with credential redaction. JSON receipts include `stages`
with each executed stage's duration in seconds, exit code, success, timeout, and
startup-failure status. Stages that were not executed are omitted.
`totalDurationSeconds` also includes source inspection, mirroring, package
preparation, and product verification, so build time can be compared with the
complete deployment time.

Declare app-specific launch profiles once in `powerforge.release.json`:

```json
{
  "AppleApps": {
    "LocalDeployment": {
      "DefaultPlatform": "iOS",
      "DefaultDevice": "EvoPhone",
      "Configuration": "Debug",
      "InstallRoot": "/Applications",
      "DefaultProfile": "Plus",
      "Profiles": [
        {
          "Name": "Free",
          "Environment": { "MYAPP_ENABLE_SANDBOX_PURCHASES": "1" }
        },
        {
          "Name": "Plus",
          "Environment": { "MYAPP_ENABLE_SANDBOX_PURCHASES": "0" }
        }
      ]
    }
  }
}
```

Free/Plus should normally be two launch profiles over one app binary, not separate
build products. Embedded companions such as Watch apps inherit the containing app's
product and entitlement contract. Store/TestFlight behavior remains the signed
release path below.

For lower-level device scripts, the PowerShell cmdlets wrap `xcodebuild build` and
`xcrun devicectl` with structured arguments and typed results:

```powershell
Get-AppleDevice

Publish-AppleAppToDevice `
    -ProjectPath '.\Tactra.xcodeproj' `
    -Scheme 'Tactra' `
    -Configuration Debug `
    -Device 'EvoPhone' `
    -BundleIdentifier 'com.evotecit.tactra' `
    -UseBuildMirror `
    -Launch
```

`Publish-AppleAppToDevice` runs the full local loop:

1. optionally mirrors the project root to a local temp folder with `rsync`
2. builds the app with `xcodebuild build`
3. installs the generated `.app` bundle with `xcrun devicectl device install app`
4. optionally launches the bundle with `xcrun devicectl device process launch`

The mirror step is useful for workspaces stored in cloud/file-provider locations where
plain `xcodebuild` can stall. Use `-UseBuildMirror` for that path, or set
`-BuildMirrorPath` when you want a deterministic mirror directory.

The individual stages are also available when scripts need finer control:

```powershell
$build = New-AppleAppBuild `
    -ProjectPath '.\Tactra.xcodeproj' `
    -Scheme 'Tactra' `
    -Device 'EvoPhone' `
    -UseBuildMirror

$install = Install-AppleApp -AppPath $build.AppPath -Device 'EvoPhone'

$bundleId = $install.BundleIdentifier
if (-not $bundleId) { $bundleId = 'com.evotecit.tactra' }

Start-AppleApp `
    -BundleIdentifier $bundleId `
    -Device 'EvoPhone'
```

Set `AppleApps.LocalDeployment.OptimizeSwift` to `true` to build local device apps with
Swift `-O` optimization while retaining the selected configuration, including
Debug compilation conditions. The option defaults to `false` and is recorded in
the deployment plan and result. It applies to Swift package targets as well as
the app through an explicit Xcode build setting.
The `New-AppleAppBuild` and `Publish-AppleAppToDevice` cmdlets expose the same
behavior through `-OptimizeSwift`.

Local Apple builds use the selected working tree, including uncommitted and
untracked source. Build and deployment results record `SourceDirty` alongside
the Git revision; a dirty build is not identified completely by that revision.
Changes made while a build is running are still detected. Clean Git source and
tracked build-graph verification are available through the explicit
`AppleApps.LocalDeployment.UseControlledSourceProvenance` option, which defaults
to `false`.
The `New-AppleAppBuild` and `Publish-AppleAppToDevice` cmdlets expose the same
opt-in through `-UseControlledSourceProvenance`; omitting it keeps normal working-tree builds.

### Development workflow roadmap

The remaining development work belongs in the shared PowerForge engine:

- [ ] Reuse development DerivedData with an exclusive lease and invalidation
  for project, scheme, configuration, destination, Xcode, and package-lock changes.
  Measure a cold build, an unchanged build, and a one-file edit before selecting
  a default. Preserve the fresh-tree contract for exact-source builds.
- [ ] Acquire the pinned operator from canonical physical paths and reuse a
  verified tool build keyed by commit, SDK, and runtime. Separate development
  acquisition from release authentication, and validate warm-run startup cost.
- [ ] Route .NET macOS local deployment through the declared publish installer
  and the existing atomic Mac installation service. Keep signed development
  MacApp packaging in the .NET publish engine.
- [ ] Bound retained deployment products and provide full redacted build logs
  or Xcode result bundles. Cleanup must operate only on owned output while no
  build or installation is using it.
- [ ] Compare the existing per-project and MSBuild library strategies on a
  representative multi-project repository, including restore, build, pack,
  signed artifacts, and unchanged rebuilds before changing consumer defaults.

## Binary Upload Flow

```powershell
Import-Module PSPublishModule -Force

$archive = New-AppleAppArchive `
    -ProjectPath '.\Tactra.xcodeproj' `
    -Scheme 'Tactra' `
    -Configuration Release `
    -Platform iOS `
    -ArchiveRoot "$env:TEMP\tactra-archives"

Publish-AppleAppArchive `
    -ArchivePath $archive.ArchivePath `
    -TeamId '8ZPGZ79T7J' `
    -ExportPath "$env:TEMP\tactra-testflight-upload"
```

`New-AppleAppArchive` derives the generic destination from `-Platform` unless
`-Destination` is supplied. `iPadOS` intentionally maps to `generic/platform=iOS`
because Xcode archives universal iOS/iPadOS apps through the iOS destination.
For a Catalyst archive, use `-Platform macOS -ArchiveVariant MacCatalyst`;
PowerForge emits `generic/platform=macOS,variant=Mac Catalyst` while preserving
the macOS App Store Connect platform.

`Publish-AppleAppArchive` writes a temporary export options plist and passes it to
`xcodebuild -exportArchive` using:

- `destination = upload`
- `method = app-store-connect`
- `signingStyle = automatic`
- `uploadSymbols = true`
- `generateAppStoreInformation = true`

For Xcode archives, unified releases validate the planned bundle, marketing
version and build before export when `ManageAppVersionAndBuildNumber` is `false`
(the default). Setting it to `true` delegates version-number management to Xcode;
bundle identity and configured privacy purpose strings remain validated. Use
`false` for a release bound to an approved version and build number.

### Final signed archive checks

Unified Apple release uploads and rehearsals verify the primary app and embedded
apps/extensions with `codesign --verify --deep --strict` before export. When a team
is configured, every app/extension signature must name that team.
`RequiredEmbeddedBundleIds` is checked against the final archived bundle graph;
`RequiredEntitlementKeys` requires keys in the primary app's signed entitlements.
The existing bundle/version/privacy checks and protected archive hashes still apply.

For standalone uploads, use `Publish-AppleAppArchive -RequireArchiveAttestation`.
`-RequiredEmbeddedBundleId` and `-RequiredEntitlementKey` also enable these checks.
`-BundleId`, `-MarketingVersion` and `-BuildNumber` select and validate the primary
app. Signature inspection does not sign or repair an invalid archive.

## Preflight Checks

Use the existing read-only App Store Connect cmdlets before or after upload:

```powershell
Get-AppStoreConnectApp -IssuerId $issuerId -KeyId $keyId -PrivateKeyPath $keyPath -AppId $appId
Get-AppStoreConnectVersion -IssuerId $issuerId -KeyId $keyId -PrivateKeyPath $keyPath -AppId $appId
Get-AppStoreConnectBuild -IssuerId $issuerId -KeyId $keyId -PrivateKeyPath $keyPath -AppId $appId
Test-AppleAppReleaseDrift -IssuerId $issuerId -KeyId $keyId -PrivateKeyPath $keyPath -Path '.\Tactra.xcodeproj' -AppId $appId -Platform iOS
Set-AppStoreConnectVersionBuild -IssuerId $issuerId -KeyId $keyId -PrivateKeyPath $keyPath -AppId $appId -VersionString '1.0.1' -BuildNumber '5' -Platform iOS
```

## Unified Release Flow

Apple targets live in the same `powerforge.release.json` used for the rest of a
PowerForge release. Keep action flags disabled in the committed file and select one
named action per run. This prevents a status check or metadata update from accidentally
submitting a version.

```json
{
  "$schema": "./Schemas/powerforge.release.schema.json",
  "SchemaVersion": 1,
  "AppleApps": {
    "ProjectRoot": ".",
    "Configuration": "Release",
    "ArchiveRoot": "Artifacts/Apple/Archives",
    "ExportRoot": "Artifacts/Apple/Exports",
    "TeamId": "8ZPGZ79T7J",
    "Archive": false,
    "Upload": false,
    "PrepareDistribution": false,
    "SyncMetadata": false,
    "SyncAppInfo": false,
    "SyncScreenshots": false,
    "ReplaceScreenshots": true,
    "CheckReleaseReadiness": false,
    "DistributeTestFlight": false,
    "SubmitTestFlightBetaReview": false,
    "SubmitForReview": false,
    "ReleaseApprovedVersion": false,
    "Automation": {
      "WriteReceipt": true,
      "ReceiptPath": "build/powerforge/apple/release-receipt.json",
      "ReceiptHistoryPath": "build/powerforge/apple/receipts",
      "PlanReceiptPath": "build/powerforge/apple/release-plan.json",
      "LockPath": "build/powerforge/apple/release.lock",
      "VersionSourcePath": "project.yml",
      "MarketingVersionPattern": "1.X",
      "Resume": true,
      "WaitForProcessing": true,
      "ProcessingTimeoutSeconds": 1800,
      "PollIntervalSeconds": 20,
      "MinimumFreeSpaceGB": 20,
      "CleanupBeforeArchive": true,
      "CleanupAfterProcessing": true,
      "ArtifactRetentionDays": 7
    },
    "AppInfoConfigPath": "build/appstore-metadata/app-info.json",
    "GovernanceConfigPath": "build/appstore-governance.json",
    "CheckGovernance": true,
    "ScreenshotConfigPaths": [
      "build/appstore-screenshots/ios.json",
      "build/appstore-screenshots/macos.json"
    ],
    "AppStoreConnectApiKeyPath": ".appstoreconnect/private_keys/AuthKey_ABC123DEFG.p8",
    "AppStoreConnectApiKeyId": "ABC123DEFG",
    "AppStoreConnectApiIssuerId": "00000000-0000-0000-0000-000000000000",
    "Apps": [
      {
        "Name": "Example iOS and iPadOS",
        "BundleId": "com.example.product",
        "AppStoreConnectAppId": "1234567890",
        "Platform": "iOS",
        "ProjectPath": "Product.xcodeproj",
        "Scheme": "Product"
      },
      {
        "Name": "Example Mac Catalyst",
        "BundleId": "com.example.product",
        "AppStoreConnectAppId": "1234567890",
        "Platform": "macOS",
        "ArchiveVariant": "MacCatalyst",
        "ProjectPath": "Product.xcodeproj",
        "Scheme": "Product"
      }
    ]
  }
}
```

Start with a remote-read-only status receipt:

```text
powerforge apple-release Status --config powerforge.release.json --summary --output json
```

For an existing App Store version that differs from the current beta source,
use `Status --apple-version 2.2` or `Doctor --apple-version 2.2`. These read-only
actions inspect the exact requested version and its selected build; they do not
allocate a version or borrow the current beta's build number. Observation takes
an exact numeric version rather than an `X` pattern.

Every mutating Apple target requires an explicit `BundleId`, including a direct
notarized app or an App Store app with an explicit `AppStoreConnectAppId`. The
bundle identifier provides the shared app lease across local checkouts; mutation
fails before execution when that identity is missing.

Use the same entry point for each transition:

| Action | Result |
| --- | --- |
| `Status` | Reads the exact configured version/build and recommends the next action; it may generate an explicitly configured missing Xcode project locally. |
| `Doctor` | Reads release state plus local topology, embedded-product evidence, metadata ownership, App Review details, age rating, pricing, availability, accessibility, encryption, monetization, webhook coverage, and TestFlight feedback. It does not mutate Apple state. |
| `Version` | Updates the configured XcodeGen specification or shared Xcode configuration and chooses one build number above both local state and every configured App Store Connect platform. |
| `Archive` | Creates signed archives without uploading. |
| `Rehearse` | Creates signed archives and completes the local Xcode export for each selected target without uploading, querying App Store Connect, or submitting notarization. |
| `Upload` | Archives, uploads, waits for processing, and resumes an exact remote build only when an immutable receipt binds it to the same source commit and archive SHA-256. |
| `UploadExisting` | Uploads existing archives and uses the same provenance-bound resume and wait behavior. |
| `Prepare` | Creates/updates versions, metadata, app information, build selection, and readiness. |
| `Screenshots` | Validates and syncs configured screenshot sets as a separate, deliberate transition. |
| `TestFlight` | Assigns the processed build to configured groups and testers. |
| `Advance` | Resumes versioning, archive, upload, preparation, metadata, readiness, configured TestFlight distribution, and screenshots only when `SyncScreenshots` is explicitly enabled; then stops before any review or public-release action. |
| `Ship` | Runs one resumable intent across versioning, upload, explicit internal or external TestFlight, preparation, and App Review for explicitly selected targets. It reuses remote screenshots by default and stops at a reviewed source-version checkpoint when needed. |
| `SubmitTestFlightReview` | Submits external TestFlight distribution for Beta App Review. |
| `SubmitAppReview` | Submits a ready App Store version for App Review. |
| `Release` | Publishes a version waiting for developer release. |
| `Cleanup` | Removes stale files only from configured archive/export roots. |

`TestFlight` and `SubmitTestFlightReview` plans bind the exact remote build and
always require a known non-expired build. The processing override permits
unprocessed builds without bypassing expiration checks. They
work before a public App Store version is prepared, as do beta-only `Configured`
plans with archive and upload disabled. `SubmitAppReview` and `Release` require the
intended build to be selected on that public version.

The pinned local operator permits `Status`, `TestFlight`, and
`SubmitTestFlightReview` from a clean `main` checkout at an ancestor of freshly
fetched `origin/main`. This lets an uploaded beta finish review after another PR
merges. Behind-main recovery requires an explicit `--apple-source-commit` with
the full commit ID matching the checkout. The exact source is retained in plans
and forwarded unchanged;
build validity, expiration, receipt authentication and confirmation gates still
apply. New archives, uploads, Ship and public App Review/release still require
current main.

Mac App Store extension identifiers use the containing app's bundle ID followed
by one suffix, for example `com.example.media.macwidgets`. PowerForge rejects
an extra segment such as `com.example.media.mac.widgets` before archive/upload,
including when only the containing Mac target is selected. Nested extensions
are checked against their immediate containing app within that selected root;
both targets must declare their bundle IDs. These checks apply to archive and
upload operations. Reading status, cleaning artifacts, or distributing an
existing build does not require repairing the local archive configuration.

New App Store versions use `MANUAL` release policy, so App Review approval waits
for the separate `Release` action. Existing versions retain their configured policy.
For .NET callers, `AppStoreConnectVersionInfo.ReleaseType` exposes the server value,
including unknown future values. `AppStoreConnectClient.SetVersionManualReleaseAsync(versionId)`
sets one existing version to Manual and confirms its identity and policy in the response;
it does not submit the version for review or publish it.

Plan a mutating action before running it:

```text
powerforge apple-release Upload --config powerforge.release.json --plan
powerforge apple-release Upload --config powerforge.release.json --summary --output json
```

Use `Rehearse` before a release when signing, package resolution, archive integrity,
and export need production-shaped proof without App Store upload or notarization submission:

```text
powerforge apple-release Rehearse --config powerforge.release.json --plan --summary --output json
powerforge apple-release Rehearse --config powerforge.release.json --summary --output json
```

The rehearsal receipt records each local export artifact and SHA-256 with
`uploadPerformed: false`. `rehearsalArtifactSha256Kind: file-content` identifies
IPA, PKG, DMG, and other file hashes that can be verified with tools such as
`shasum -a 256`; an exported `.app` directory uses the domain-separated
`filesystem-identity-v2` tree contract instead. App Store targets use an App Store export, while direct
macOS targets use their configured Developer ID export method but stop before
notarization submission.

`Rehearse` is not an offline action. When `AllowProvisioningUpdates` is enabled,
Xcode may contact Apple Developer signing services and update provisioning state.
It does not query App Store Connect release state, upload a build, submit for
notarization, or change App Store/TestFlight distribution state.

For a routine release, use the same X-pattern semantics as the rest of
PSPublishModule. For example, configure `MarketingVersionPattern: 1.X` and let
PowerForge choose both the compatible
marketing version and the next remote-safe build number:

```text
powerforge apple-release Version --config powerforge.release.json --plan
powerforge apple-release Version --config powerforge.release.json --confirm-apple-action --summary --output json
powerforge apple-release Advance --config powerforge.release.json --plan
powerforge apple-release Advance --config powerforge.release.json --confirm-apple-action --summary --output json
```

Pattern resolution keeps the highest compatible train that exists only in the
local source, TestFlight, or an editable App Store draft. This lets repeated beta
uploads stay on `1.6` while only the build number advances. Once that train is
in a non-editable App Store state, the next `Version` action advances `1.X` to
`1.7`. Unknown or incompatible remote version strings fail closed instead of
selecting a potentially colliding train. Missing or unknown remote platform and
build identities fail the same way for both patterned and exact version requests.

`Version` always evaluates the complete configured Apple target set and rejects
`--target`. The checked-in version source and build identity are shared, so a
platform-scoped version mutation could otherwise miss a collision on another
configured platform.

Use `--apple-version X.0.0` to advance from a `1.x` line to `2.0.0`, or an exact
version such as `--apple-version 2.0.0` for a one-off override. Patterns use one
`X` placeholder, exactly as PSPublishModule does; a pattern such as `X.X.X` is
therefore invalid. Apple marketing versions are limited to pattern results with
two or three numeric parts. The explicit CLI value takes precedence over the
configured pattern.

`Advance` is intentionally safe to resume. It acquires the configured operation lock,
uses a separate plan receipt, checks the exact version/build remotely, and stops before
`SubmitTestFlightReview`, `SubmitAppReview`, or `Release`.
Screenshot replacement is opt-in during `Advance`. Keep `SyncScreenshots=false` when the
protected `powerforge-apple-screenshots.yml` lane owns capture, approval, and immediate sync.

A checked-in Xcode project can keep its common release identity in a shared
`.xcconfig` instead of using XcodeGen. Set `Automation.VersionSourcePath` to
that file, define one `MARKETING_VERSION` and one `CURRENT_PROJECT_VERSION`, and
reference it from every shipping target's project configuration. Leave per-target
version overrides unset. `Version` updates the common file without regenerating
or rewriting the Xcode project; Status, Doctor, archive, and delivery use the
same values.

### Ship an Apple release with one intent

Use `Ship` for the normal end-to-end path. Declare where each configured target
should go; PowerForge owns the required sequence and binds the complete intent to
one reviewable plan hash. A target may appear in both sets when it should be sent
to internal TestFlight and App Review.

```text
# iOS App Review plus internal TestFlight; Mac internal TestFlight only
powerforge apple-release Ship --config powerforge.release.json --apple-version 1.X --apple-source-commit <exact-commit> \
  --apple-testflight-target "CasaRay iOS,CasaRay Mac" \
  --apple-app-store-target "CasaRay iOS" --plan --summary --output json

powerforge apple-release Ship --config powerforge.release.json --apple-version 1.X --apple-source-commit <exact-commit> \
  --apple-testflight-target "CasaRay iOS,CasaRay Mac" \
  --apple-app-store-target "CasaRay iOS" \
  --apple-expected-plan-sha256 <reviewed-plan-sha256> \
  --confirm-apple-action --summary --output json
```

With receipt writing and processing waits enabled, a multi-platform Ship
through App Store Connect starts the next archive while Apple processes the
previous upload. Xcode still archives and signs one target at a time. PowerForge
saves upload checkpoints and waits for every selected build to be valid before
starting distribution or review. This also applies when a retry reuses one
verified upload and archives the other platform. A failed second archive can
leave the first upload on Apple. Keep the receipt and follow the recovery
instructions before retrying.

App Store archive validation checks compiled App Intent description keys for
the word `Siri` (Apple error 90626), including embedded extensions. It ignores
ordinary interface text and shortcut phrases. This check recognizes Xcode's
JSON action metadata and cannot verify separate translations or other encodings.

The same command supports iOS-only, Mac-only, or both platforms in TestFlight.
Supply the exact checked-in version and add `--apple-adopt-existing-build` on
both calls when the intended builds are already valid on Apple. Ship checks for
each exact build during planning without reserving a new build number. The
App Review step reuses an existing submission only after verifying its version
and selected build.

For an explicitly selected `External` TestFlight target, add
`--apple-submit-beta-review` on both calls to submit that build to Beta App
Review. Run one Ship plan per app configuration so another app can proceed when
one app is waiting for processing.

PowerForge never adds groups or testers that are not already configured. A worker
defaults to an internal group; an operator may explicitly enroll an existing
external group with `BetaGroupIsInternal: false`. Each selected target must declare
the matching `TestFlightPolicy: Internal` or `External`. The worker rejects App
Store review. Its enrollment controls whether it may submit Beta App Review.
Export compliance still follows the operator workflow. Public App Store
distribution remains a separate release decision.

Internal tester identities are resolved within the target app using app and email
filters. External enrollment retains the global email lookup. When `CreateMissingTesters`
is enabled, an internal group can register an app-specific tester record only for
an existing App Store Connect user with an eligible role and access to that app.
Distribution does not create team accounts or grant roles or app permissions.

Add `IPHONE_DUO_PROFILE` to an iOS screenshot mapping to verify Duo placements
during readiness checks. For replacement, supply the approved ordered PNGs
using the normal `Screenshots` evidence path. PowerForge validates the current
Apple specifications, reuses matching library images, and verifies the exact
placement order after sync. Set `retainRemoteWhenCaptureMissing` on an
independently captured group to keep its placements when refreshing other
screenshots. Release readiness still checks the retained group. Store the
reviewed PNGs and hash manifest together outside the checkout so they survive
simulator and checkout cleanup.

Remote App Store screenshots are reused by default. Add
`--apple-sync-screenshots` only when reviewed local screenshot inputs should replace
the remote sets.

When the selected marketing version/build is not yet present in the checked-in
version source, the first plan has `shipPhase: VersionCheckpoint`. Confirming it
changes only the version source and regenerates configured Xcode projects; it does
not archive, upload, or mutate App Store Connect. Review and merge that source change,
then rerun the identical intent from the exact merged commit. The new plan has
`shipPhase: Release` and can be confirmed to resume the remaining steps.
If that confirmed run is interrupted after an upload, rerun the exact confirmed
command with the same plan hash. PowerForge uses its exact-source, route, and upload
attestations to skip completed uploads; it never silently adopts an unrelated build.

The compiled PowerShell surface exposes the same intent through
`Invoke-PowerForgeRelease -AppleAction Ship`,
`-AppleShipTestFlightTarget`, `-AppleShipAppStoreTarget`, and the opt-in
`-AppleShipSyncScreenshots` switch.

### Continue a saved Ship run

With receipts and resume enabled, a Ship release plan stores its target names,
marketing version, routes, processing settings and adoption choice. I keep the
source SHA and the reviewed plan SHA separately. The plan hash is the run ID.
A version checkpoint still needs its own source change and a fresh release plan.

```bash
powerforge apple-release runs --config powerforge.release.json \
  --apple-source-commit "$source" --output json

powerforge apple-release Ship --config powerforge.release.json \
  --apple-source-commit "$source" --apple-continue \
  --apple-expected-plan-sha256 "$approved" --confirm-apple-action --brief --output json
```

`runs` reads local history for the checked-out commit without contacting Apple.
It lists the last phase, checkpoint, targets, completion flag and receipt path
for each started run. It cannot tell whether an Apple request completed after
a crash. A confirmed continuation restores the reviewed settings from journal
history, falling back to the saved plan before the first attempt. It rebuilds
the plan and compares the hash under the release lock. Keep the same pinned
tool and checkout. Review a new plan if inputs change. Do not supply new target
or wait options on a continuation.

A scheduler can invoke the same confirmed continuation after a bounded wait
or a process restart. It must retain the approved hash separately and stop on
failed validation, ambiguous writes or a closed mutation gate. No credential,
approval or background job is stored by these commands. Older Ship receipts
remain evidence, but plans from before saved runs need a fresh review.

Keep each checkout’s receipt chain together. Combining independent histories
in one directory makes verification fail. Preserve the originals and return
to the checkout with the complete chain for the approved run. For a new release,
start from a clean checkout and review a new plan.

### Replace one pending App Review submission

First upload the replacement through TestFlight and verify its source, platform,
version and build. Use a separate Ship plan with one App Store target, existing
build adoption, processing waits, remote screenshots and full readiness checks.
The selector identifies the **old** version, build and submission. The new
version and build come from the checked-in source.

```bash
powerforge apple-release Ship --config powerforge.release.json \
  --apple-source-commit "$source" --apple-version 2.6 \
  --apple-app-store-target "CasaRay iOS" --apple-adopt-existing-build \
  --apple-replace-review "2.5:37:$oldSubmissionId" --plan --brief --output json

# Inspect the previous version, selected build, submission, sole item and new build ID.
powerforge apple-release Ship --config powerforge.release.json \
  --apple-source-commit "$source" --apple-continue \
  --apple-expected-plan-sha256 "$approved" --confirm-apple-action \
  --confirm-apple-replacement --brief --output json
```

Cancellation removes the old submission from review. Apple can still refuse
the new submission. PowerForge accepts only a pending single-item submission
and a distinct, unexpired `VALID` replacement. It rechecks both before
cancellation, waits for `DEVELOPER_REJECTED`, and updates the same version
resource if the version number changes. It verifies the approved IDs through
selection and checks the sole review item before submission. Ship does not
invoke the separate `Release` action. The existing version keeps its release
policy, so Apple may release it automatically after approval. Check that policy
before confirming replacement.

On interruption, keep the history directory and repeat the confirmed continuation
with the same hash and both confirmations. Cancellation and rename checkpoints
trigger readback instead of another PATCH. If Apple already has a
`READY_FOR_REVIEW` draft, continuation requires a prior preparation checkpoint,
the exact selected build and a single verified review item. It skips distribution
preparation and rechecks the draft before submission.
If Apple never confirms a write, inspect
the exact version and review submission before taking further action. A submission
that was attempted but cannot be verified also stops for reconciliation.

### Cache the pinned CLI on the signing Mac

The local pinned launcher can reuse a previously built CLI across application
checkouts. Prime it on a trusted invocation, for example a read-only local run
history query. Keep the digest printed on standard error in the operator's
trusted settings, separate from the archive. Run the example from the PowerForge
checkout with the full pinned commit, the clean consumer checkout path and its
GitHub repository name in `owner/repository` form.

```bash
POWERFORGE_PINNED_CLI_CACHE=prime pwsh -NoProfile -File scripts/Invoke-PinnedPowerForge.ps1 \
  -ExpectedCommit "$powerforgeCommit" -ConsumerRoot "$consumerRoot" \
  -ExpectedConsumerRepository "$consumerRepository" \
  apple-release runs --config powerforge.release.json --output json

export POWERFORGE_PINNED_CLI_CACHE="$trustedDigest"
```

The cache holds only CLI output under `~/.powerforge-pinned-cli`. Each warm
invocation checks a private copy against the supplied SHA-256, verifies the
PowerForge commit, SDK, runtime identifier, configuration and dotnet host hash,
then runs from a fresh extraction. Consumer checks and evidence validation
still run. A missing, changed or mismatched entry stops the command. Prime a
new entry after changing pins or SDKs. Clear the variable to use a clean build.
Remove unused digest-named ZIP files when no operator is using them.

### Receipts and recovery

Each executed Apple action writes an atomic latest receipt and one immutable attempt
receipt under `ReceiptHistoryPath`. The history is append-only: a later `Status` or
`Doctor` run does not erase the upload or notarization evidence needed by a retry.
Receipts contain a canonical hash and previous-receipt hash; PowerForge rejects changed,
missing, forked, linked, or otherwise incomplete history before it trusts that evidence.
Canonical hashes are derived from the JSON properties actually stored, so adding an
optional receipt field in a later PowerForge version does not invalidate old evidence.
The first schema-v4 write also preserves a schema-v3 latest receipt in history before
replacing it.

Archive and export failures retain bounded, credential-redacted Xcode errors in the
receipt. This includes provisioning and compiler errors written to stdout, so an
operator can diagnose a failed build without rerunning it just to recover the error.

Mutating actions validate the complete journal and append a `Started` checkpoint before
their first side effect. An upload appends `UploadCompleted` when the external tool
succeeds, preserving the delivery fact before private-input validation. It appends
`UploadAttested` only after those integrity guards pass. Direct notarization appends
`NotarizationAttested` after the external tool succeeds. These checkpoints precede
processing polls, stapling, readiness checks, or cleanup. A final `Completed` receipt
records the reconciled outcome.

`UploadCompleted` alone cannot qualify a remote build for recovery or distribution.
An integrity failure appends `UploadIntegrityFailed` and retains the private snapshot
with bounded entry diagnostics; the receipt records `UploadIntegrityEvidencePath` and
its hash when diagnostic capture succeeds. Inspect the retained input and remote state
before deciding how to recover. Changing export settings, disabling resume, or requesting
deliberate adoption cannot bypass a known rejection for the same source and build.

For App Store uploads, the original attempt records the exact source commit, archive
path, archive SHA-256, build id or build-upload id, and attestation attempt id. A matching
version/build in App Store Connect is not enough by itself. If no retained attempt proves
that PowerForge uploaded that binary from the current source, the action stops instead
of silently treating an unrelated binary as the current release.

The pinned local entrypoint admits its unchanged receipt-bound archives and inactive,
empty journal locks through `apple-release evidence`. This read-only inspection keeps
the source-cleanliness gate usable after a completed action; it grants no CI qualification,
upload attestation, or release authority. Archive links must resolve inside their owning
archive, and other ignored output remains subject to the normal cleanliness checks.

Receipt hashes detect corruption and preserve continuity, but receipt files owned by the
same local account are not treated as operator authority. Resuming an upload or accepted
notarization in a later process therefore requires explicit adoption and confirmation,
even when the matching receipt is present. This prevents a writable local journal from
silently authorizing a remote release mutation.

Run real publication through `scripts/Invoke-PinnedPowerForge.ps1`; it supplies the exact
consumer commit automatically. Direct CLI callers should pass the same full 40-character
SHA-1 or 64-character SHA-256 Git object ID with `--apple-source-commit`. If an older binary
must be recovered and independent evidence has already established its identity, adoption
is available as an explicit exception:

```text
powerforge apple-release Upload --config powerforge.release.json --apple-source-commit <exact-commit> --apple-adopt-existing-build --plan --summary --output json
powerforge apple-release Upload --config powerforge.release.json --apple-source-commit <exact-commit> --apple-adopt-existing-build --confirm-apple-action --summary --output json
```

Adoption records the deliberate recovery decision. When no matching upload attestation
exists, it also emits `APPLE_BUILD_ADOPTED_WITHOUT_UPLOAD_ATTESTATION`; when attestation
does exist, it is retained as continuity evidence rather than being promoted to authority.
Prefer a new build number and a fresh upload whenever that is possible.

`CleanupAfterProcessing` removes only artifacts older than `ArtifactRetentionDays` after
the remote build is valid. It deliberately retains the current archive and export so a
successful upload does not immediately destroy its local evidence.

## Commercial and compliance governance

Use one checked-in governance file per App Store Connect app. The file declares only
facts that a product owner has reviewed; PowerForge never derives prices, countries,
encryption answers, or accessibility claims from source code. The bundled schema gives
editors completion and catches misspelled fields before a release:

```json
{
  "$schema": "../../Schemas/appstore-connect-governance.schema.json",
  "schemaVersion": 1,
  "appId": "1234567890",
  "pricing": {
    "baseTerritoryId": "USA",
    "prices": [
      {
        "territoryId": "USA",
        "appPricePointId": "eyJzIjoi...",
        "startDate": "2026-08-01"
      }
    ]
  },
  "availability": {
    "availableInNewTerritories": false,
    "territories": [
      { "territoryId": "USA", "available": true },
      { "territoryId": "POL", "available": true }
    ]
  },
  "accessibility": [
    {
      "deviceFamily": "IPHONE",
      "supportsVoiceover": true,
      "supportsLargerText": true,
      "publish": true
    }
  ],
  "encryptionDeclarations": [
    {
      "appDescription": "Human-reviewed description of the app and its cryptography",
      "containsProprietaryCryptography": false,
      "containsThirdPartyCryptography": true,
      "availableOnFrenchStore": true
    }
  ],
  "subscriptionGroups": [
    {
      "referenceName": "Pro",
      "localizations": [
        { "locale": "en-US", "name": "Pro" }
      ],
      "subscriptions": [
        {
          "productId": "com.example.product.pro.monthly",
          "name": "Pro Monthly",
          "subscriptionPeriod": "ONE_MONTH",
          "groupLevel": 1,
          "localizations": [
            { "locale": "en-US", "name": "Pro Monthly", "description": "Monthly Pro access" }
          ],
          "prices": [
            {
              "territoryId": "USA",
              "subscriptionPricePointId": "eyJzIjoi...",
              "planType": "MONTHLY"
            }
          ],
          "introductoryOffers": [
            {
              "duration": "TWO_WEEKS",
              "offerMode": "FREE_TRIAL",
              "numberOfPeriods": 1,
              "territoriesFromPlanType": "MONTHLY"
            }
          ],
          "availabilities": [
            {
              "planType": "MONTHLY",
              "availableInNewTerritories": false,
              "territoryIds": [ "USA", "POL" ]
            }
          ]
        }
      ]
    }
  ]
}
```

Accessibility publication is always a distinct reviewed change, including when the
same apply operation creates or updates the declaration facts. A publish-enabled
request cannot make reviewed facts public without that publication effect appearing
in the plan and receipt.

Validate locally, read Apple and write a drift receipt, then apply only after review:

```text
powerforge apple-governance snapshot --app-id 1234567890 --out build/appstore-governance.json --release-config powerforge.release.json
powerforge apple-governance territories --release-config powerforge.release.json --output json
powerforge apple-governance validate --config build/appstore-governance.json
powerforge apple-governance plan --config build/appstore-governance.json --release-config powerforge.release.json --receipt build/governance-plan.json --fail-on-drift --summary --output json
powerforge apple-governance apply --config build/appstore-governance.json --release-config powerforge.release.json --reviewed-plan build/governance-plan.json --confirm --summary --output json
```

`snapshot` bootstraps a declaration from existing Apple state and refuses to overwrite
reviewed configuration unless `--force` is supplied. Review it before committing.
`validate` needs no credentials. `plan` is read-only. `apply` requires `--confirm`
and the exact reviewed Plan receipt through `--reviewed-plan`. Before every mutation,
it regenerates the plan and stops if the remaining work no longer matches that receipt.
If a parent change exposes new child drift, those changes require a new reviewed Plan.
Apply converges one dependency-aware change at a time, replans after every Apple mutation,
and writes a compact receipt by default under `.powerforge/apple/`. It creates and
updates declared resources but never performs implicit deletions. A safety limit
prevents an unexpectedly large change set from running indefinitely.

`territories` reads Apple's current territory catalog, following all response
pages. Its JSON result contains `territoryIds` and `count`. Use those observed IDs
when preparing an explicitly approved worldwide availability declaration;
listing territories does not change an app's availability.

Use `--summary` for automation and agent-facing output. It reports counts, grouped
resource types, at most ten representative changes or findings, and the full receipt
path; the complete machine-readable plan remains in that receipt for deliberate review.

Introductory offers may declare explicit `territoryIds`, or use
`territoriesFromPlanType` to reuse the same reviewed `MONTHLY` or `UPFRONT` plan
availability without repeating a large storefront list. The protected workflow allows
500 confirmed mutations by default so a first global trial rollout can converge in one
reviewed run; lower `maximum_changes` when a narrower safety boundary is appropriate.

The equivalent PowerShell surface is:

```powershell
Test-AppStoreConnectGovernanceConfig '.\build\appstore-governance.json'

Export-AppStoreConnectGovernance `
    -AppId '1234567890' -Path '.\build\appstore-governance.json' `
    -IssuerId $issuerId -KeyId $keyId -PrivateKeyPath $keyPath

Get-AppStoreConnectGovernancePlan `
    -ConfigPath '.\build\appstore-governance.json' `
    -IssuerId $issuerId -KeyId $keyId -PrivateKeyPath $keyPath

Sync-AppStoreConnectGovernance `
    -ConfigPath '.\build\appstore-governance.json' `
    -IssuerId $issuerId -KeyId $keyId -PrivateKeyPath $keyPath `
    -Confirm
```

When `GovernanceConfigPath` or `GovernanceConfigPaths` is present, named `Doctor`,
`Prepare`, and `Advance` actions automatically enable `CheckGovernance`. Drift becomes
a stable `APPLE_GOVERNANCE_*` diagnostic in the normal Apple release receipt and blocks
the transition before review. A configured workflow can also set
`CheckGovernance=true` explicitly.

For GitHub-hosted control, call `powerforge-apple-governance.yml` with exact consumer
and PowerForge commit SHAs. `Plan` uses the normal `apple-release` environment and is
read-only. `Apply` always replans first, requires an authorized dispatcher, enters the
separate `apple-release-approval` protected environment, passes the explicit confirmation
flag, and uploads both compact receipts. App Store Connect secrets are declared
individually; the workflow does not inherit the caller's complete secret set.

```yaml
jobs:
  governance:
    uses: EvotecIT/PSPublishModule/.github/workflows/powerforge-apple-governance.yml@<exact-40-character-sha>
    with:
      operation: Plan # change to Apply only after reviewing the plan
      source_ref: ${{ github.sha }}
      powerforge_ref: <exact-40-character-sha>
      config_path: scripts/appstoreconnect-governance.json
      allowed_dispatchers_json: '["authorized-login"]'
```

Apple's API is intentionally asymmetric. PowerForge reports a blocked change when the
published API cannot safely mutate an existing property, such as
`availableInNewTerritories` on an already-created app availability resource. Resolve
that exact item in App Store Connect, then rerun the plan. A blocked receipt is never
reported as successful convergence.

### App Review contact without tracked personal data

App Review contact details belong to an App Store version, but names, phone numbers,
email addresses, and demo credentials do not belong in a repository. The
`apple-review-details` command copies those fields directly from one existing,
complete App Store version to another exact draft version. The checked-in config holds
only app ids, version strings, and platforms:

```json
{
  "schemaVersion": 1,
  "source": {
    "appId": "1234567890",
    "versionString": "1.4.0",
    "platform": "iOS"
  },
  "target": {
    "appId": "0987654321",
    "versionString": "0.1.0",
    "platform": "macOS"
  },
  "createTargetVersion": true
}
```

Run it through `scripts/Invoke-PinnedPowerForge.ps1` on the trusted private Mac so the
App Store Connect key remains in the fixed owner-only `~/.appstoreconnect` profile:

```powershell
./scripts/Invoke-PinnedPowerForge.ps1 `
  -ExpectedCommit '<merged-powerforge-sha>' `
  -ConsumerRoot '<clean-consumer-main>' `
  -ExpectedConsumerRepository 'owner/repository' `
  apple-review-details plan `
  --config scripts/appstoreconnect-review-details.json `
  --receipt build/powerforge/apple/review-details-plan.json

./scripts/Invoke-PinnedPowerForge.ps1 `
  -ExpectedCommit '<merged-powerforge-sha>' `
  -ConsumerRoot '<clean-consumer-main>' `
  -ExpectedConsumerRepository 'owner/repository' `
  apple-review-details apply `
  --config scripts/appstoreconnect-review-details.json `
  --reviewed-plan build/powerforge/apple/review-details-plan.json `
  --receipt build/powerforge/apple/review-details-receipt.json `
  --confirm
```

Plan and apply receipts contain only exact version ids, convergence state, and one-way
bindings. Contact values and demo credentials are never written to configs, output, or
receipts. Apply replans immediately and refuses mutation if either version's observed
details changed after review. Review notes are intentionally not copied because they
are product-specific. When `createTargetVersion` is true, the reviewed apply may first
create that exact draft version if it is still absent. This command prepares a draft version only; it does not submit
Beta App Review, submit App Review, or release the app.

For product-specific review instructions, use the same command's `notes-validate`,
`notes-plan`, and `notes-apply` operations. The configuration identifies one
existing version and contains the complete replacement text:

```json
{
  "schemaVersion": 1,
  "target": { "appId": "1234567890", "versionString": "1.4.0", "platform": "iOS" },
  "notes": "Explain the submitted functionality and how App Review can test it."
}
```

Keep credentials in Apple's existing private review fields. Notes must fit
Apple's 4000-byte UTF-8 limit. Review both the authored text and the plan before
applying it through the pinned local operator:

```text
powerforge apple-review-details notes-plan --config scripts/review-notes.json --receipt build/review-notes-plan.json
powerforge apple-review-details notes-apply --config scripts/review-notes.json --reviewed-plan build/review-notes-plan.json --confirm
```

To clear stale instructions, set `notes` to an explicit empty string and review
the resulting plan. An omitted or null `notes` value is rejected so an incomplete
configuration cannot erase existing instructions.

The plan hashes the existing and replacement notes without exposing their text
or contact details. Apply refuses changed inputs, updates only the notes field,
and verifies exact readback. It preserves review contacts, demo credentials,
attachments, and release state. Updating notes does not reply in Resolution
Center, resubmit a rejected app, or release a version.

## Reusable GitHub workflows

The reusable workflows build the exact 40-character `powerforge_ref` through the
canonical PowerForge release builder, so consumer repositories do not wait for package
publication or reimplement build logic. The composite action also supports a checked-in
tool lock when a repository prefers downloading a published standalone asset:

```json
{
  "$schema": "https://schemas.evotec.xyz/powerforge.tool.schema.json",
  "schemaVersion": 2,
  "repository": "EvotecIT/PSPublishModule",
  "version": "3.0.110",
  "releaseTag": "v3.0.110",
  "commit": "<40-character-release-commit>",
  "assets": {
    "osx-arm64": {
      "name": "PowerForge-3.0.110-net10.0-osx-arm64-SingleContained.zip",
      "sha256": "<64-character release asset digest>",
      "executableSha256": "<64-character executable digest>"
    }
  }
}
```

`releaseTag` and each asset `name` are optional when they follow the standard
`v<version>` and PowerForge archive names. `commit` binds the installed binary's
informational version to the exact public release source. The public PowerForge release
generates this schema-version-2 manifest from the archives it actually built; consumers
should copy that generated manifest instead of calculating checksums by hand. Existing
schema-version-1 locks remain installable. When an older lock does not contain
`executableSha256`, the installer verifies and extracts the release archive on every
invocation before executing it; verified cache reuse requires schema version 2.
Standalone locks support `win-x64`, `win-arm64`, `linux-x64`, `linux-arm64`,
`osx-x64`, and `osx-arm64`. Their release tag must be deterministic; clock-based tag
placeholders are rejected because the manifest and GitHub publication are separate steps.

The reusable workflow boundary mirrors the human approval boundary:

- `powerforge-apple-version-pr.yml` runs `Version`, stages only the configured
  version source, and opens a release-ready pull request. Its optional `version`
  input overrides the configured pattern with an exact version or another
  compatible PSPublishModule X-pattern. Each candidate branch includes the resolved marketing
  version and build number, so another TestFlight build in the same train does
  not collide with an earlier version PR. The workflow never merges the pull
  request.
- `powerforge-apple-advance.yml` runs a plan and confirmed resumable `Advance` from
  an exact merged commit. It stops before every review and public-release action.
  Consumers that need source-only dependencies can pass `source_bootstrap_script`;
  the workflow accepts only a tracked, unchanged, non-symlinked `.ps1` file beneath
  that exact checkout and runs it before both the plan and confirmed transition.
  The shared action then rejects an `AppleApps.ProjectRoot` or app project path outside
  that checkout, so bootstrap output cannot redirect protected release inputs to a
  persistent path on the runner.
- `powerforge-apple-approval.yml` accepts only `SubmitTestFlightReview`,
  `SubmitAppReview`, or `Release`, verifies an optional dispatcher allow-list, and first
  publishes a read-only plan from the non-approval environment. The protected job starts
  only after that plan can be inspected, replans after approval, and executes only when
  the exact source, action, observed Apple state, and App Review readiness evidence still
  produce the reviewed SHA-256. The reviewed hash is also passed into the release engine,
  which recomputes and rejects drift immediately before the first Apple mutation.
- `powerforge-apple-monitor.yml` runs scheduled `Doctor` on a trusted self-hosted macOS
  runner, reads its private `~/.appstoreconnect/env` profile only inside that action
  process, retains the compact receipt, and maintains one marker-owned GitHub incident
  until monitored errors are cleared. The profile and referenced `.p8` file must be
  runner-owned regular files with one link, grant no group, other, or ACL access, and
  must not contain or traverse symbolic links. The monitor accepts only the exact
  default-branch commit that invoked it.
- `powerforge-apple-screenshots.yml` captures from an exact source commit, retains the
  PNG artifact for review, waits at a protected environment, binds the reviewer to
  exact image hashes, and then performs the confirmed screenshot sync.
- `powerforge-apple-screenshot-capture.yml` plus
  `powerforge-apple-screenshot-approve.yml` provide the same exact-byte boundary on
  repositories whose GitHub plan cannot enforce environment reviewers. Capture and
  approval are separate runs; the second run resolves the exact source commit from the
  retained capture artifact, verifies a compact provenance artifact against a successful
  dedicated default-branch capture workflow, rejects an optional mismatched source
  assertion, verifies an allow-listed GitHub actor, and binds both run IDs into the
  manifest before sync.

Apple approval plans and pending screenshot captures expire after seven days.
If the review window has expired, start a new plan or capture and obtain a new
approval before applying it. Screenshot approval uses the original capture
window even when approval is a separate run. The combined screenshot workflow
keeps its compact provenance for 30 days so the pinned recovery helper can
verify completed captures. The approval deadline still applies to pending
captures. Keep the completed release receipts and approved screenshot manifests
for recovery.

Except for the monitor, callers must pass a 40-character commit SHA for
`powerforge_ref`, and all of them need one for release `source_ref`; the workflows
reject branches and tags and verify both checked-out commits. Mutating reusable jobs select protected environments and require explicitly
supplied App Store Connect credentials. The monitor is intentionally different: its
read-only Doctor action uses only the fixed private profile on the self-hosted Mac and
never copies that credential tuple into GitHub secrets, inputs, outputs, artifacts, or
receipts. Runner-local credentials cannot be enabled for Version, Advance, governance,
screenshots, review submission, release, or any other mutating action.
Runner-local mode also rejects any `AppStoreConnectApiKeyPath`,
`AppStoreConnectApiKeyId`, or `AppStoreConnectApiIssuerId` in the tracked release
configuration so repository content cannot override the validated private profile.
Release configs and tool manifests must be tracked, unchanged files beneath the exact
checkout and must not traverse symbolic links or reparse points. Do not add
repository-wide `secrets: inherit`; that would weaken the environment boundary. When
explicit secret content is supplied, the composite action writes the private key to a
permission-restricted temporary file and removes it after every plan or action. Mutating
release workflows, including both screenshot
approve-and-sync variants, share one repository-scoped concurrency group. Monitoring
and screenshot capture have dedicated groups so a long capture cannot cancel a release,
two publication captures cannot overlap, and App Review never observes a partially
replaced screenshot set.

The workflows upload the exact configured plan and actual receipt paths and fail if
a required receipt is absent. Successful logs contain only the short step summary,
while failure logs retain only stable diagnostic codes and actions; private evidence
remains in the receipt artifact. A partially completed
version workflow reuses an identical remote release branch and creates or returns its
open pull request; it refuses to overwrite different remote content.

An iOS/iPadOS app, a companion Watch app, and CarPlay remain one iOS archive lane.
Add another workflow target only for a separately archived store platform, such as
Mac Catalyst or an independently distributed Watch app.

`SubmitTestFlightReview`, `SubmitAppReview`, and `Release` require
`--confirm-apple-action`. `Screenshots` also requires confirmation when
`ReplaceScreenshots=true`. The PowerShell surface uses the same actions:

```powershell
Invoke-PowerForgeRelease `
    -ConfigPath '.\powerforge.release.json' `
    -AppleAction SubmitAppReview `
    -ConfirmAppleAction
```

For a shorter response, run
`powerforge apple-release Status --config powerforge.release.json --brief --output json`.
Use the same output flags for Ship. Plans retain the approval summary.
Executions return target versions, build and review states, diagnostic codes,
next actions and receipt paths under `result`. The pinned launcher sends build
messages and source revisions to standard error. Keep standard output separate
when parsing JSON. Use the full saved receipt for recovery and detailed evidence.
Existing `--summary` callers keep their output format.

The receipt is the handoff between people, CI, and agents. It records the target,
version/build, processing and review states, selected-build state, performed/skipped
steps, bounded cleanup, stable diagnostics, the control-plane inventory, and
policy-aware next actions. `readinessChecked=false` means
the read-only status action did not query metadata or screenshot readiness; run
`Prepare` or `Screenshots` for those checks. The persisted receipt uses its configured
project-relative path and never contains API credentials. A rerun with `Resume=true`
checks the exact remote version/build before rebuilding or uploading.

Metadata and screenshot maps can set `UseReleaseVersion=true` instead of committing a
new App Store version id for every release. PowerForge resolves the editable version
for the current release and refuses to bind the map to a different version.

Projects generated by XcodeGen can set `GenerateProjectIfMissing` on a target. PowerForge
then runs `xcodegen generate` from the directory containing `project.yml` before
resolving the local version/build for any action, including `Status`. This keeps
project-generation logic out of consumer scripts while preserving remote read-only
status behavior.

For screenshot-enabled releases, run `Prepare` once after upload to create the
Distribution draft, run the separately reviewed `Screenshots` action, then run
`Prepare` again as the final readiness gate.

Screenshot configs can require an approval manifest. The manifest binds every upload
file to its SHA-256 digest, PNG dimensions, release version, source commit, locale,
device/runtime, appearance, scenario, approver, and approval time. Any changed or
unapproved image fails before App Store Connect mutation. Product repositories remain
responsible for deterministic UI navigation and capture because only the product knows
its useful screens; PowerForge owns validation, approval integrity, upload, delivery
state, and the receipt.

The reusable screenshot workflow standardizes that product-specific boundary. Its
`capture_script` is repository code pinned by `source_ref`; the shared workflow rejects
path traversal and linked paths, verifies that the script is tracked and unchanged at
the exact commit, requires PNG output, retains it before requesting environment approval,
and never accepts a branch or tag as capture evidence. This lets CasaRay keep its rich
simulator routes while Tactra, EasyControlX, and EmailIMO add small capture scripts with
the same approval and upload contract.

Public applications can use a private controller and isolated capture runner through
the [private capture route](PSPublishModule.ApplePrivateCapture.md). Its hosted
preflight verifies qualified merged application source before scheduling native
capture; retained evidence identifies both the private controller and app source.

After reviewing the captured images, generate the manifest without hand-copying file
hashes or dimensions:

```text
powerforge apple-screenshots manifest \
  --config scripts/appstoreconnect-screenshots-ios.json \
  --capture-provenance build/appstore-screenshots/powerforge-apple-screenshot-provenance.json \
  --expected-repository EvotecIT/MyApp \
  --expected-workflow-ref EvotecIT/MyApp/.github/workflows/apple-screenshots.yml@refs/heads/main \
  --release-config powerforge.release.json \
  --target "Primary iOS App" \
  --approved-by release-owner \
  --allowed-root build/appstore-screenshots \
  --runtime "iOS 26.0" \
  --device "iPhone 17 Pro Max" \
  --theme light \
  --scenario app-store
```

`--capture-provenance` derives the marketing version, exact source commit, Xcode,
runtime, device, theme, scenario, and exact PNG byte inventory from the retained
capture artifact. The selected files must match its path, SHA-256, width, and
height inventory exactly. Explicit `--version`, `--source-commit`, or
capture-metadata options may still be supplied for recovery, but they must match
the provenance document exactly.

When the pinned local helper runs `apple-release Screenshots` or a screenshot-enabled
`apple-release Advance`, pass the retained screenshot directory as `--allowed-root`.
The helper consumes this local-only option to bind each approved relative path to one
explicit root; the provenance JSON may remain in its separate downloaded artifact.

The capture workflow therefore requires the exact two- or three-part marketing version;
blank or branch-relative capture evidence cannot be approved. The pinned helper
also requires the retained provenance for every local `Screenshots` action and for
an `Advance` action configured to synchronize screenshots. Before screenshot publication, it
re-downloads that artifact and proves that the approval manifests name the same
run, repository, workflow, source commit, version, and complete path-bound PNG
byte and dimension inventory.

For local publication, invoke the command through the reviewed
`scripts/Invoke-PinnedPowerForge.ps1` helper. It requires the exact merged
PSPublishModule commit and the expected GitHub repository. Screenshot `manifest`,
`manifests`, and `apple-release Screenshots` commands with retained capture provenance
accept a clean consumer `main` at the exact captured commit when it is a verified
ancestor of freshly fetched `origin/main`. The successful default-branch capture run,
retained artifact, source commit, version, and reviewed image bytes must still match;
an explicit source option must match that exact checkout. Other release actions
require consumer `main` equal to freshly fetched `origin/main`.

Use a fresh checkout or worktree. Modified, untracked,
and ignored files are rejected because Xcode projects and build phases can otherwise
consume bytes that are absent from the reviewed commit. The only exceptions are
individual screenshot PNGs and provenance files whose paths and bytes match the
retained capture artifact, plus approval manifests whose identity and complete image
inventory validate against that provenance. An unrelated file beside that evidence
still fails closed. Git replacement refs are
also rejected. Tracked symbolic links must resolve through relative targets entirely
inside the consumer checkout, and Git submodules are rejected because their live
worktree bytes are not contained by the consumer commit. Cleanup alone permits an app project already removed by the completed
release while continuing to validate every remaining tracked release input. The helper
re-downloads the named provenance artifact from the successful source-bound GitHub run and compares its exact bytes before
building the CLI into an isolated temporary artifacts directory. This prevents
an editable local provenance copy, a stale ignored binary, or another checkout
from becoming the publication authority. Capture callers must supply the exact
platform runtime represented by their images; simulator captures must name the
simulator runtime rather than the macOS host. The pinned helper intentionally
rejects `UploadExisting` because an ignored prebuilt archive has no reviewed
source or byte provenance; use `Upload` to build and upload from the bound source.
It restores locked packages into a fresh private NuGet cache, builds from the
pinned PSPublishModule commit's tracked-only archive so ignored or untracked files
cannot enter the executable, uses that archive's `global.json` to select the SDK,
and only then executes the built CLI with the consumer as its working directory.
It launches the CLI with a minimal environment, fixed Apple tool resolution, and
only the validated local credential tuple; inherited .NET hooks, profilers, loader
variables, tool overrides, and other process-injection settings do not cross that
boundary. Apple credentials are suspended before any Git or build command runs.
Tracked `DirectDistribution.KeychainProfile` overrides are rejected so `notarytool`
cannot select credentials outside this boundary. The local credential profile, key, and every key-path directory must be owned by
the operator and grant no group, other, ACL, link, or hard-link access. Targeted
commands validate only screenshot maps matching the selected release targets.
GitHub CLI is required only when a retained capture-provenance artifact is used.

In GitHub Actions, `ApprovedBy` names the protected environment boundary—not the
workflow initiator. `InitiatedBy` records who started the run, while
`ApprovalEvidence` links to GitHub's deployment record where the actual environment
review decision is retained. This avoids incorrectly crediting the initiator as the reviewer.

The command writes `Quality.ApprovalManifestPath` when configured, or a sibling
`*.approval.json` file. It runs the same local image quality gates used by upload,
then binds only the selected files. Approval manifest schema 2 also binds the
review to the exact App Store Connect app id and platform, so identical images
cannot be replayed to another product or store destination.
When a reusable screenshot map intentionally leaves `AppId` blank, `--release-config`
resolves and binds exactly one enabled destination for the map platform; `--target`
disambiguates products with multiple destinations. `--app-id` remains available for
recovery tooling that already resolved the destination explicitly.
Every upload also supplies the expected release source commit and requires it to
match the manifest. Direct `Sync-AppStoreConnectScreenshots` recovery runs must pass
that exact commit through `-SourceCommit` when approval manifests are required.

## Apple target modeling

Configure store targets by archive and App Store Connect platform, not by every device
that can run the product:

- A universal iOS archive covers both iPhone and iPad. Do not add a second iPad target
  merely because the app has iPad screenshots.
- Mac Catalyst is a macOS App Store Connect target with
  `ArchiveVariant=MacCatalyst`.
- A companion Watch app shipped inside the iOS archive stays with that iOS target.
- An independently archived Watch app can use a `watchOS` archive target, but
  PowerForge maps it to Apple's `IOS` App Store Connect platform because Apple does
  not expose a separate `WATCH_OS` store-platform value.
- CarPlay is an iOS capability and entitlement, not a separate App Store platform.
  Its scenes and entitlement checks belong in the iOS build and validation lane.

Model every product in `AppleApps.Apps`, including surfaces that are not independent
uploads. The routing fields prevent a widget, Watch app, helper, or development probe
from becoming an accidental release lane:

| Field | Purpose |
| --- | --- |
| `DistributionRoute` | `AppStore`, `TestFlightOnly`, `DirectNotarized`, `EmbeddedCompanion`, or `DevelopmentOnly`. |
| `ProductRole` | Primary app, companion app, extension, embedded executable, or capability-only surface. |
| `ParentTarget` | Names the archive owner for an embedded or development surface. |
| `RequiredEmbeddedBundleIds` | Fails Doctor when the parent project no longer contains a required companion/helper bundle. |
| `Capabilities` | Open-ended product facts such as `Widgets`, `Watch`, `CarPlay`, `AppIntents`, `LiveActivities`, or `AppleIntelligence`. |
| `TestFlightPolicy` | Disables TestFlight or limits a target to internal/external distribution. `Automatic` preserves legacy distribution behavior, but the protected `SubmitTestFlightReview` mutation requires explicit `External` intent. |

Apple does not permit app-record creation through the App Store Connect API. If
`AppStoreConnectAppId` is omitted, PowerForge looks up the exact bundle identifier and
persists the discovered ID in the receipt. Zero matches becomes an onboarding
diagnostic in `Doctor`; mutating actions stop until the app is created in the App Store
Connect website.

## Direct macOS distribution

Set `DistributionRoute` to `DirectNotarized` for a Developer ID lane. `Upload` and
`Advance` then export with `method=developer-id`, submit the one exported `.app`,
`.dmg`, or signed flat `.pkg` with `notarytool --wait`, staple and validate the accepted
ticket, and run the artifact-appropriate `spctl` Gatekeeper assessment. ZIP is not
accepted as the distribution artifact because Apple cannot staple a ticket directly to
a ZIP; `.app` bundles are zipped internally only for submission. The receipt records the
submission ID, notarization state, stapling result, and Gatekeeper result. If submission
is accepted but stapling or assessment fails, a retry reuses the accepted submission and
reruns only local post-processing. Resume requires that exact target to have failed,
matches version and build, and verifies a deterministic SHA-256 of the original artifact;
a successful sibling or changed artifact is never reused. Authentication can use
`DirectDistribution.KeychainProfile` or the same App Store Connect API key supplied to
the release.

Keep privileged helpers and embedded executables as `EmbeddedCompanion` entries under
the direct parent, then list their bundle identifiers in the parent
`RequiredEmbeddedBundleIds`.

## Proactive monitoring

Run `Doctor` on a schedule as well as before a release. The reusable
`powerforge-apple-monitor.yml` workflow checks out exact 40-character source and
PowerForge commits, builds that exact shared source, and runs Doctor on a trusted
self-hosted macOS runner. The action uses only canonical variables from the runner's
permission-restricted `~/.appstoreconnect/env`; optional `ASC_*` compatibility entries
must be exact references to their canonical values. It requires the `.p8` file to remain inside
that same private directory, validates an unencrypted PKCS#8 PEM shape, and keeps all
values process-local. It accepts only the exact default-branch commit that invoked the
workflow. It builds PowerForge from the commit the workflow is pinned to, so one
version in `uses:` is enough and Dependabot can update it; pass `powerforge_ref` only
to build a different commit. Either one must already be merged into PSPublishModule's
default branch. The run then retains the compact receipt and maintains one stable GitHub
incident. The default `continuous` readiness policy keeps release-timing attestations
(review contact/demo details, age rating, price, and territory availability) in the
retained receipt without making an ordinary scheduled health run fail. Pass
`readiness_policy: strict` for a release-window monitor that should gate on those
declarations too; direct `Doctor`, `Prepare`, and `Advance` release commands remain
strict regardless. Non-retryable monitored errors open or reopen the marker-owned issue,
every failing occurrence refreshes its run, source, and timestamp, and a healthy later
run closes it. The workflow never adopts an unrelated same-title issue and deduplicates
identical cross-target diagnostics before rendering. This catches upload/build
state, review, metadata, screenshot, compliance, observability, and TestFlight feedback
gaps without waiting for an Apple email.

Read-only App Store Connect requests retry bounded `401 NOT_AUTHORIZED`, `429`, and
transient server responses. Each attempt creates a fresh JWT. Persistent authentication
failures still surface as `APPLE_AUTH`; exact-source validation failures surface
separately as `APPLE_SOURCE_TRUST`.

App Store Connect webhooks complement scheduled polling. `AppStoreConnectClient` can
list, create, update, and ping webhooks, while `AppStoreConnectWebhookVerifier`
validates Apple's `x-apple-signature` with fixed-time HMAC-SHA256 comparison before
parsing the event. A receiver should refresh the compact release state for version,
build-upload, Beta App Review, and feedback events; scheduled Doctor remains the
fallback for missed delivery or receiver downtime.

Doctor intentionally reports human attestations instead of guessing them. Age-rating
answers, export-compliance facts, accessibility claims, reviewer credentials, pricing,
territory availability, subscription/IAP policy, and privacy declarations must be
reviewed by the product owner. PowerForge can detect missing or drifting state and stop
publication, but it must not invent legal, commercial, or accessibility claims.

All configured store targets share the marketing version chosen by `Version`.
Pattern resolution inspects every configured platform's App Store versions and
TestFlight builds before it reuses or advances a train. The build-number resolver
also checks every configured remote platform before assigning the next number, so
parallel or repeated beta lanes cannot reuse an uploaded build identity.

## Current Boundary

PowerForge owns archive/upload, direct notarization, bounded build processing waits,
Distribution preparation, metadata and screenshot sync, build selection, TestFlight
distribution, review submission, approved-version release, compact diagnostics, and
local artifact cleanup. Declarative governance adds plan/diff/apply control for app
pricing schedules, territory availability, accessibility declarations, export-
compliance declarations, subscription groups and products, localizations, prices,
introductory offers, and plan availability. Doctor also reads phased release, webhooks, customer reviews, and
beta feedback. Apple still owns processing and review decisions, and a person must
supply and approve every legal, commercial, and accessibility fact before apply.

Keep every mutating action flag disabled in committed consumer configuration. Named
actions override those flags for one run, and the three review/release transitions stay
behind explicit confirmation.

## App Information Metadata

The .NET `AppStoreConnectClient` also exposes exact-resource reads and updates for
app categories, content rights, and age questionnaire answers. Read the current
resource first, review the publisher's facts, then supply only the fields to change.
`UpdateAgeRatingDeclarationAsync` leaves null answers unchanged and does not choose
an age override. It reads and updates the optional `DeveloperAgeRatingInfoUrl` as
an absolute URI. Use `ClearKidsAgeBand()` or `ClearDeveloperAgeRatingInfoUrl()` on
the answer model for an explicit removal; use `ClearAppSecondaryCategoryAsync`
to remove only the optional secondary category. `Doctor` requires a calculated age rating; an empty declaration
record does not establish that the questionnaire is complete.

App-level metadata is separate from version localizations in App Store Connect. Use it
for the localized app name, subtitle, and privacy policy URL:

```json
{
  "appId": "6775426723",
  "locale": "en-US",
  "metadata": {
    "name": "Tactra Remote",
    "subtitle": "Premium Home Assistant remote",
    "privacyPolicyUrl": "https://tactra.dev/privacy/"
  }
}
```

Inspect and sync the editable App Information resource with:

```powershell
Get-AppStoreConnectAppInformation `
    -IssuerId $issuerId -KeyId $keyId -PrivateKeyPath $keyPath `
    -AppId $appId

Sync-AppStoreConnectAppInfoMetadata `
    -IssuerId $issuerId -KeyId $keyId -PrivateKeyPath $keyPath `
    -ConfigPath '.\appstoreconnect-app-info.json'
```

Apple locks App Information for a version that is already Ready for Distribution. Create the
next editable App Store version first; the sync service selects its editable App
Information resource and refuses to silently update a locked resource. Every App Information
config must declare `appId`, so a config can never be applied to another app by accident.
App Information-only runs do not require a version or build number because these fields belong
to the app-level resource rather than an App Store version. Use one config per app and locale;
the unified release applies every matching locale once per unique app id even when iOS and macOS
targets share that app, and fails when a selected app has no matching config.

## Multiple Listing Languages

Use one version metadata file per app, platform, and locale. `AppleApps.MetadataConfigPaths`
can include several languages for the same platform; preparation applies every matching
file and rejects duplicate locales before remote release work. `UseReleaseVersion: true`
binds each file to the selected marketing version. Explicit version IDs must agree across
all metadata and screenshot mappings for a target.

Set the optional root `copyright` field in a version metadata file to the
publisher's notice, for example `"copyright": "2022 Example"`. This field belongs
to the whole platform version; localized files must agree when they supply it.
A copyright-only file does not create or update a localization; its sync result
has null `Before` and `After` values. Omitting copyright preserves the existing notice. Readiness fails when the remote version
has no copyright notice. Direct .NET callers can use
`AppStoreConnectClient.SetVersionCopyrightAsync` to update only this field.

```json
{
  "AppleApps": {
    "MetadataConfigPaths": [
      "store/en-US/ios.json",
      "store/pl/ios.json",
      "store/en-US/macos.json",
      "store/pl/macos.json"
    ],
    "AppInfoConfigPaths": [
      "store/en-US/app-info.json",
      "store/pl/app-info.json"
    ]
  }
}
```

This fragment belongs alongside the app targets and credentials in the release config.
App Information is shared across platform versions, so list each app/locale only once.
Both sync services create a localization when it is missing. App Information creation
requires a localized `name`; other supplied fields are sent with the create request.
An existing localization is updated using its existing resource ID.

An editable App Information resource can receive a new title or language while the previous
live resource retains its released metadata. Locked resources still in review must already
match, and a locked-only app cannot receive new or changed metadata. Create the next editable
version before preparing those changes.

For .NET callers, `AppStoreConnectReleasePreparationRequest.MetadataSpecs` accepts multiple
locales alongside the existing single `MetadataSpec`. `MetadataResults` returns all results;
`Metadata` retains the first result for single-locale callers. Each sync result reports
`CreatedLocalization`; `Before` is null when there was no prior localization. These operations
prepare metadata only; submission and public release remain separate, explicitly authorized
actions.

### Screenshot locales

`AppleApps.ScreenshotConfigPaths` accepts one mapping per app, platform, and locale. A release can therefore select English and Polish screenshots for the same iOS version. Duplicate locale mappings for the same target are rejected. Screenshot folders and approval manifests remain relative to their own JSON file.

Release preparation validates and snapshots every selected locale before the first remote mutation. For approved replacements, it compares the combined remote inventory before changing metadata or selecting a build, then rechecks each locale before replacing its screenshots. Each locale still needs its reviewed approval manifest and exact capture provenance.

Direct .NET callers can supply `AppStoreConnectReleasePreparationRequest.ScreenshotMappings`, with a `Spec` and `BaseDirectory` for each locale. `ScreenshotSpec` and the request-level `BaseDirectory` remain supported for one locale. `ScreenshotResults` reports every synchronized locale; `Screenshots` retains the first result for existing callers.

Readiness requests accept `ScreenshotSpecs` to check each locale's required display types. Combined readiness passes only when every configured locale passes, and screenshot set results identify their `Locale`. Missing localizations must be created by the version metadata synchronization before their screenshots can be uploaded.

Metadata and screenshot coverage are independent. If `MetadataConfigPaths` lists 19 languages
and `ScreenshotConfigPaths` maps only English screenshots, planning, preparation, and App Review
submission check the metadata for all 19 languages. Screenshots are required only for the mapped
English locale. No duplicate or relabeled screenshot mappings are needed for fallback languages.
Readiness-only operations load the metadata locale configuration without synchronizing its text.
The approved plan hashes every checked remote localization, so changing a secondary language's
metadata invalidates that approval even when its screenshots fall back to English.

Direct .NET callers can set `AppStoreConnectReleaseReadinessRequest.MetadataLocales` independently
of `ScreenshotSpec` or `ScreenshotSpecs`. Metadata locales and screenshot mapping locales are
checked together, with whitespace trimmed and duplicate locale identifiers checked once.
Preparation also includes every locale from its applied `MetadataSpec` and `MetadataSpecs`.
`Localizations` contains all found metadata records; a missing requested locale fails readiness.
Without screenshot mappings, existing `RequiredScreenshotDisplayTypes` requirements still apply
to `Locale` only. Set `RequireScreenshots = false` for a metadata-only check.

## Screenshot Upload Flow

Screenshot upload uses App Store Connect's asset reservation flow:

1. find the App Store version localization
2. find or create a screenshot set for a display type
3. reserve the screenshot asset
4. upload each asset operation returned by Apple
5. commit the screenshot checksum

```powershell
$version = Get-AppStoreConnectVersion `
    -IssuerId $issuerId -KeyId $keyId -PrivateKeyPath $keyPath `
    -AppId $appId -VersionString '1.0.0' -Platform iOS |
    Select-Object -First 1

$localization = Get-AppStoreConnectVersionLocalization `
    -IssuerId $issuerId -KeyId $keyId -PrivateKeyPath $keyPath `
    -VersionId $version.Id -Locale 'en-US' |
    Select-Object -First 1

$set = Get-AppStoreConnectScreenshotSet `
    -IssuerId $issuerId -KeyId $keyId -PrivateKeyPath $keyPath `
    -VersionLocalizationId $localization.Id |
    Where-Object ScreenshotDisplayType -eq 'APP_IPHONE_65' |
    Select-Object -First 1

if (-not $set) {
    $set = New-AppStoreConnectScreenshotSet `
        -IssuerId $issuerId -KeyId $keyId -PrivateKeyPath $keyPath `
        -VersionLocalizationId $localization.Id `
        -ScreenshotDisplayType 'APP_IPHONE_65'
}

Get-ChildItem '.\build\appstore-screenshots\upload\iphone-6-5' -Filter *.png |
    Publish-AppStoreConnectScreenshot `
        -IssuerId $issuerId -KeyId $keyId -PrivateKeyPath $keyPath `
        -ScreenshotSetId $set.Id
```

Use the config-driven sync below for normal releases. The lower-level commands remain
available for recovery of one set or file.

## Config-Driven Screenshot Sync

For repeatable releases, define the folder-to-display-type mapping in JSON:

```json
{
  "appId": "6775426723",
  "versionString": "1.0.0",
  "versionId": null,
  "platform": "iOS",
  "locale": "en-US",
  "screenshotSets": [
    {
      "screenshotDisplayType": "APP_IPHONE_65",
      "path": "upload/iphone-6-5",
      "filter": "*.png"
    },
    {
      "screenshotDisplayType": "APP_IPAD_PRO_129",
      "path": "upload/ipad-13-2048x2732",
      "filter": "*.png"
    },
    {
      "screenshotDisplayType": "APP_IPAD_PRO_3GEN_129",
      "path": "upload/ipad-13-2064x2752",
      "filter": "*.png"
    },
    {
      "screenshotDisplayType": "APP_DESKTOP",
      "path": "upload/macos-16x10",
      "filter": "*.png"
    }
  ]
}
```

Then sync it:

```powershell
Test-AppStoreConnectScreenshotSyncConfig -ConfigPath '.\appstore-screenshots.json' -PassThru

Sync-AppStoreConnectScreenshots `
    -IssuerId $issuerId `
    -KeyId $keyId `
    -PrivateKeyPath $keyPath `
    -ConfigPath '.\appstore-screenshots.json' `
    -ReplaceExisting
```

Relative paths are resolved from the directory containing the JSON file. `-ReplaceExisting`
deletes existing screenshots in each matched screenshot set before uploading the local files.
If the visible App Store Connect version string differs from the build marketing version,
set `versionId` to the App Store version id to bypass version lookup.
