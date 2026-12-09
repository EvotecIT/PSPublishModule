# PowerForge.Release

The release layer of the PowerForge packages. It sits on top of `PowerForge`, `PowerForge.DotNet`, `PowerForge.Integrations` and `PowerForge.Apple` and is used only by hosts (the `powerforge` CLI, PSPublishModule, PowerForge Studio):

- The unified release service: one `release.json` driving module, package, tool, Apple and catalog outputs, guarded releases, recovery, signing, VirusTotal, winget and Scoop publication, and release receipts.
- Project build and publish workflows: build plans, the host and command services, GitHub publishing and the publish checkpoint.
- Tool releases, plugin catalog packaging and the project configuration DSL with its scaffolding.
- Release validation, release artifact verification, catalog updates and the Apple TestFlight worker.
- `ModulePipelineResult`, the module build result, because it carries project build results.

The package targets `net472`, `net8.0` and `net10.0`.
