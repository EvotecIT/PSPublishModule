# PowerForge.Apple

Apple app release automation for the PowerForge packages. It sits on top of `PowerForge` and `PowerForge.DotNet` and is used by `PowerForge.Release` and the hosts (the `powerforge` CLI, PSPublishModule, PowerForge Studio):

- Xcode archives and exports, including .NET Apple apps, archive and upload evidence, build provenance and derived data roots.
- Notarization, Mac app bundle deployment, device deployment and simulator sessions.
- App Store Connect: the API client and JWT tokens, TestFlight distribution, review submission and withdrawal, version metadata and release, app info metadata, age ratings, signing assets, subscriptions, webhooks and governance.
- Screenshots: sync, approval, inventory, Duo screenshots and release preparation.
- Apple release source trust, source snapshots, receipts, locks, the release doctor and failure classification.

The Xcode project version editor, the Apple release configuration types and the store art lineage model stay in `PowerForge`, because the module pipeline, project version binding and the web engine use them.

The package targets `net472`, `net8.0` and `net10.0`.
