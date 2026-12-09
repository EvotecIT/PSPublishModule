# PowerForge.Integrations

GitHub and Home Assistant integrations shared by the PowerForge hosts:

- GitHub housekeeping: workflow artifact cleanup, Actions cache cleanup, runner housekeeping specs and the housekeeping report.
- GitHub repository content: sponsor collection from the GraphQL API, sponsor recognition tiers and overrides, and Markdown rendering of the sponsors document.
- GitHub release assets: uploading assets to an existing release through the core `GitHubReleasePublisher`.
- Home Assistant releases: version policy, repository inspection, release branches and pull requests, and publishing integration and HACS plugin releases.

GitHub release publishing itself, release version probing and VirusTotal Monitor publishing stay in `PowerForge` for now, and the unified release service in `PowerForge.Release` uses them from there.

The package targets `net472`, `net8.0` and `net10.0`.
