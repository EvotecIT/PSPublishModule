# PowerForge.DotNet

.NET publishing for the PowerForge packages. It sits on top of `PowerForge` and is used by `PowerForge.Apple`, `PowerForge.Release` and the hosts (the `powerforge` CLI, PSPublishModule, PowerForge Studio):

- The `dotnet publish` pipeline: configuration, plans, the pipeline runner, publish layouts, build and package provenance, release artifacts and their verification, signing profiles and third-party notices.
- .NET repository releases: preparation, pack strategy, NuGet sources and publication destinations, summaries and display models, and release builds with assembly signing.
- NuGet: the `dotnet nuget` client for push and sign, package publishing, version resolution, trusted publishing, certificate export and the release manifest verifier.
- Installers: WiX/MSI installer definitions, their compiler and source emitters, and MSI package metadata.
- Microsoft Store submissions, winget manifests and submissions, and bundle post-processing.
- Bound project versions and package feed settings for project builds.

The package targets `net472`, `net8.0` and `net10.0`.
