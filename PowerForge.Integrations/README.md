# PowerForge.Integrations

GitHub, Home Assistant and VirusTotal integrations shared by the PowerForge hosts:

- GitHub housekeeping: workflow artifact cleanup, Actions cache cleanup, runner housekeeping specs and the housekeeping report.
- GitHub repository content: sponsor collection from the GraphQL API, sponsor recognition tiers and overrides, and Markdown rendering of the sponsors document.
- GitHub releases: `GitHubReleasePublisher` creates or reuses a release and uploads its assets with recovery and provenance checks, and the release asset workflow uploads to an existing release. `GitHubReleaseVersionAvailabilityService` checks whether a release tag is taken.
- Home Assistant releases: version policy, repository inspection, release branches and pull requests, and publishing integration and HACS plugin releases.
- VirusTotal Monitor: selecting release artifacts and publishing them to VirusTotal Monitor, with receipts.

`PowerForge` defines `IGitHubReleasePublisher`, which `ModulePublisher` uses for GitHub destinations; `GitHubReleasePublisher` implements it.

The package targets `net472`, `net8.0` and `net10.0`.
