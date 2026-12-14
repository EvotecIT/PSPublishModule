# PowerForge.DotNet

.NET publishing for the PowerForge packages. It sits on top of `PowerForge` and is used by `PowerForge.Apple`, `PowerForge.Release` and the hosts (the `powerforge` CLI, PSPublishModule, PowerForge Studio):

- The `dotnet publish` pipeline: configuration, plans, the pipeline runner, publish layouts, build and package provenance, release artifacts and their verification, signing profiles and third-party notices.
- .NET repository releases: preparation, pack strategy, NuGet sources and publication destinations, summaries and display models, and release builds with assembly signing.
- NuGet: the `dotnet nuget` client for push and sign, package publishing, version resolution, trusted publishing, certificate export and the release manifest verifier.
- Installers: WiX/MSI installer definitions, their compiler and source emitters, and MSI package metadata.
- Microsoft Store submissions, winget manifests and submissions, and bundle post-processing.
- Bound project versions and package feed settings for project builds.

## MSI upgrade summary

Set `Authoring.UpgradeSummary` to a short explanation of what your installer preserves. On a detected major upgrade, the WiX wizard shows this text between the license agreement and the ready page. Back returns to the summary. First installations keep the folder selection and custom dialogs. Maintenance keeps its normal flow.

Use this option only when the package resolves the existing installation folder without user input and can upgrade without answers to the setup questions. It changes navigation only. Condition first-install actions on `NOT Installed AND NOT WIX_UPGRADE_DETECTED` and preserve existing settings in the installer itself.

The package targets `net472`, `net8.0` and `net10.0`.
