# PowerForge.Web Pipeline & Publish Specs (Draft)

This guide documents the JSON formats used by `powerforge-web pipeline` and
`powerforge-web publish`, with examples and field meanings.

Image processing uses Magick.NET 15. On macOS, image optimization and APNG
visual-story validation require Apple silicon (Arm64); Intel macOS is not
supported by the native image library. Windows and Linux retain their supported
native runtimes. The managed web engine continues to target .NET 8 and .NET 10.

## Pipeline spec (`powerforge-web pipeline`)

Pipeline specs execute a list of steps in order. Paths are resolved relative to
the pipeline JSON file location.

Keep build and publish output separate from source directories, for example
`out: "./_site"`. Website generation and .NET publish reject output paths that
would overwrite their configuration, content, assets, or project sources before
cleanup begins. A linked output root is also rejected.
For .NET publish, `clean: true` also refuses folders containing C#, F#, Visual
Basic, Razor, XAML or resource source, or project files. If source files are intentional publish artifacts,
omit `clean` or use a fresh output folder.

With `--output json`, stdout contains the JSON result and progress logs go to
stderr, so callers can parse stdout directly.

Ecosystem stats and project catalog telemetry keep package metadata links within
the configured organization's public GitHub repository inventory. NuGet and
PowerShell Gallery project URLs for repositories absent from that inventory are
omitted, including links retained in fallback snapshots or earlier catalog
metrics. External websites and other organizations' links remain unchanged.
Package-only stats without a GitHub organization preserve their project URLs.
When GitHub fails, the pipeline uses an applicable retained public inventory
before filtering fresh package links. A configured organization still applies
when the retained snapshot has no GitHub inventory. Withheld NuGet project links
retain SHA-256 `projectRepositoryKey` and `projectRepositoryNameKey` matching keys,
so repository and alias matching, package-family counts, and download totals
survive publication and later catalog refreshes without emitting repository names.
These deterministic keys support matching; they do not encrypt source identities.
Retained GitHub data from another organization is not used for the current one.
An empty or capped public inventory can omit otherwise public repository links;
set `maxItems` high enough to include the organization's repository inventory.

Schema:
- `Schemas/powerforge.web.pipelinespec.schema.json`

Minimal pipeline:
```json
{
  "$schema": "./Schemas/powerforge.web.pipelinespec.schema.json",
  "steps": [
    {
      "task": "build",
      "config": "./site.json",
      "out": "./Artifacts/site"
    }
  ]
}
```

### Pipeline inheritance (`extends`)

Pipeline configs can inherit from one or more base files:

- `extends` (or `Extends`) accepts a string or array of strings.
- Base configs are loaded in order.
- Object values merge recursively.
- `steps` arrays are appended (`base` steps first, then child steps).

Example:
```json
{
  "$schema": "./Schemas/powerforge.web.pipelinespec.schema.json",
  "extends": "./config/presets/pipeline.web-quality.json"
}
```

With local additions:
```json
{
  "$schema": "./Schemas/powerforge.web.pipelinespec.schema.json",
  "extends": "./config/presets/pipeline.web-quality.json",
  "steps": [
    { "task": "indexnow", "modes": ["ci"], "baseUrl": "https://example.com", "siteRoot": "./_site", "sitemap": "./_site/sitemap.xml" }
  ]
}
```

Notes:
- Inheritance loops are detected and fail fast.
- Relative paths inside merged steps resolve from the root pipeline file you execute.

### CLI flags

To build, serve and watch a whole site locally, use `powerforge-web website-build`; see
[Local builds](PowerForge.Web.WebsiteStarter.md#local-builds-websitebuildps1).

`powerforge-web pipeline` supports a few command-line flags to speed up local iteration:

- `--fast`: applies safe performance-focused overrides (for example, scopes optimize/audit when possible and disables expensive rendered checks).
- `--dev`: implies `--fast`, sets pipeline mode to `dev`, and skips `optimize` + `audit` unless you explicitly include them via `--only`.
- `--mode <name>`: sets a pipeline mode label used for step filtering (see "Step modes" below).
- `--only <task[,task...]>`: run only the specified tasks.
- `--skip <task[,task...]>`: skip the specified tasks.
- `--watch`: rerun the pipeline when files change (watches the pipeline folder, ignores output folders). An incomplete configuration save reports an error and keeps watching; the next valid edit rebuilds. Output ignore paths refresh when the pipeline changes.

### Security model

Pipeline specs are treated as trusted build code.

- Only run `pipeline.json` files from repositories/branches you trust.
- Steps such as `hook`, `exec`, `html-transform`, and `data-transform` execute external commands and can run arbitrary code on the build agent.
- Never store long-lived secrets directly in pipeline JSON; prefer environment-variable indirection (`tokenEnv`) and CI secret stores.
- `git-sync` emits `[PFWEB.GITSYNC.SECURITY]` when an inline `token` is detected to help prevent accidental secret commits.

### Step modes

Pipelines can gate individual steps by mode to keep local iteration fast while keeping CI exhaustive.

Behavior:
- If `--mode` is not specified, the effective mode is `default`.
- If a step does not specify any mode constraints, it runs in all modes.
- `mode`/`modes` restrict when a step runs.
- `skipModes` disables a step for selected modes.

Step fields:
- `mode`: single mode name (string).
- `modes` (or `onlyModes`): allowed modes (array of strings).
- `skipModes`: disallowed modes (array of strings).

Example: skip heavy steps in `dev`, keep them in `ci`/`default`.
```json
{
  "steps": [
    { "task": "build", "config": "./site.json", "out": "./_site" },
    { "task": "verify", "config": "./site.json" },
    { "task": "optimize", "siteRoot": "./_site", "skipModes": ["dev"] },
    { "task": "audit", "siteRoot": "./_site", "skipModes": ["dev"] }
  ]
}
```

### Parallel steps (`maxParallelism`)

Set `maxParallelism` at the pipeline root to let independent steps overlap.
Pipelines that omit it, or set it to 1, run strictly in order as before.

```json
{
  "maxParallelism": 4,
  "steps": [ ... ]
}
```

Behaviour:
- Only parallel-safe task types overlap. Today that is `apidocs`. Consecutive
  `apidocs` steps form a group. Every other step is a barrier that starts after
  all earlier steps finish and before any later step starts.
- Inside a group, a step starts only after its `dependsOn` steps finish.
- A step stays out of a group, and batch inputs run one by one, when outputs
  (`out` plus explicit `coverageReport`, `xrefMap` and validation report
  paths) overlap after resolving links and ignoring case, when two runs share
  a `baseUrl`, when one run reads files under another's output without
  `dependsOn`, when `out` is missing, or when the step executes PowerShell
  examples.
- `apidocs` batch `inputs` run concurrently within their step, with up to
  `maxParallelism` inputs at once. A group can therefore run more than
  `maxParallelism` generators at the same time.
- Each overlapping step's console output is buffered and printed as one block
  in pipeline order, so logs and results keep the sequential order. Native
  libraries that write straight to the process output are not buffered.
- After a failure no new steps or batch inputs start. Work already running
  finishes and is reported.

### Splitting API docs across machines

A pipeline whose `apidocs` steps are consecutive can spread them over several
machines. The shared website workflows expose this as `apidocs_shards` (1-8,
default 1). With a value above 1, `website-run` and `apidocs_shards - 1`
extra `website-apidocs-shard` jobs start together on the same runner labels.

```text
powerforge-web pipeline --config pipeline.json --mode ci --split-phase prepare --apidocs-shard 2/4 --split-archive shard.tar
powerforge-web pipeline --config pipeline.json --mode ci --split-phase finish --split-archives ./shards
```

- `prepare` runs every step before the apidocs block, then this shard's share
  of the block, and writes an archive with the files that share added, changed
  or deleted (including files outside `out`, such as social cards).
- Shares are whole steps, or single batch `inputs` when they are independent.
  They are assigned round-robin in pipeline order so every machine computes
  the same plan. Shards receive similar numbers of shares, though their run
  times can differ when some shares take longer than others.
- `finish` runs in the workspace that ran a `prepare`. It checks that the
  archives come from one shard each, from the same commit and engine, cover
  every apidocs run once, match their recorded hashes and agree on shared
  files. It applies them and runs the steps after the block. Its profile keeps
  the prepare results, so it covers the whole pipeline.
- A step after the block can set `"splitPhase": "prepare"` to run at the end
  of shard 1's `prepare` (after its archive is written), while the other
  shards are still generating API docs. It may depend only on steps before the
  block or on other `splitPhase` steps, and it must not need anything a later
  step without `dependsOn` would produce. Shard 1 then leaves a receipt listing the
  steps it ran, and `finish` in that workspace skips those. Without a matching
  receipt (another workspace, commit, engine or step definition, or a step
  shard 1 skipped) `finish` runs them. If those steps changed a file that an
  archive also writes, `finish` fails instead of overwriting their result.
  Runs that are not split ignore the setting.
- A split run fails when another step sits between `apidocs` steps, when an
  `apidocs` step depends on another one, when generator runs share outputs or
  routes or read each other's files, or when a step executes PowerShell
  examples. Fast and watch modes are not supported.
- Every shard repeats the steps before the block, so the split pays off when
  the apidocs block is long compared with those steps. All jobs must be able to
  run at the same time, because `website-run` waits for the shard jobs. Shard
  jobs check out the repository without persisted credentials, and the option
  is not available for post-deployment verification runs.

### Supported steps

#### build
Builds markdown + theme into static HTML.
```json
{ "task": "build", "config": "./site.json", "out": "./Artifacts/site", "clean": true }
```
Notes:
- `clean: true` clears the output directory before building (avoids stale files).
- Cached builds fingerprint content, theme, data, static assets, and inherited configuration by bytes. Collection wildcards use the builder's file resolution, and include dependencies are tracked within their allowed roots. Restored timestamps and equal file sizes do not hide changes. Markdown cache keys also include content, renderer identity, source path, and render options, including when the configured cache mode uses modification time. Builds that synchronize remote sources execute instead of using a local cache hit.
- `language: "pl"` builds a single language slice.
- `languages: ["en","fr","de","es"]` builds a selected multi-language subset into one artifact.
- `languageAsRoot: true` only applies to single-language domain-style builds (for example `example.pl` as Polish at `/`).
- `socialCardsRequired: true` fails when an eligible generated social card cannot
  be rendered, rather than deploying a default-image fallback. Install ImageMagick
  (`magick` or `convert`) on Linux runners that generate PNG cards. This setting
  can also be declared as `Social.SocialCardsRequired` in the site configuration.

#### nav-export
Exports a deterministic `site-nav.json` payload (including `surfaces` + `profiles`) from `site.json` + discovered content, without building HTML output.
```json
{ "task": "nav-export", "config": "./site.json", "out": "./static/data/site-nav.json", "overwrite": false }
```
Notes:
- If `out` is omitted, the default output is `static/<dataRoot>/site-nav.json` under the site root (absolute `dataRoot` values fall back to `static/data/site-nav.json`).
- Export contract is versioned and stable for downstream tools:
  - `schemaVersion: 2`
  - `format: "powerforge.site-nav"`
  - canonical surface keys (`main`, `docs`, `apidocs`, `products`) plus `surfaceAliases` (for example `api -> apidocs`)
- Safe overwrite behavior:
  - By default, `nav-export` will only overwrite an existing file when it is marked `"generated": true`.
  - Set `overwrite: true` to force overwrite of a user-managed file.

Force overwrite example:
```json
{ "task": "nav-export", "config": "./site.json", "out": "./static/data/site-nav.json", "overwrite": true }
```

#### verify
Validates content + routing consistency from the site config.
```json
{
  "task": "verify",
  "config": "./site.json",
  "failOnWarnings": true,
  "failOnNavLint": true,
  "failOnThemeContract": true,
  "baseline": "./.powerforge/verify-baseline.json",
  "failOnNewWarnings": true
}
```
Notes:
- Emits warnings for missing titles, duplicate routes, missing assets, and TOC coverage.
- By default fails only when errors are found.
- `failOnWarnings`, `failOnNavLint`, and `failOnThemeContract` can enforce stricter quality gates.
- `suppressWarnings` (array of strings) filters warnings before printing and before policy evaluation (use codes like `PFWEB.NAV.LINT` or `re:...`).
- Warning code catalog: `Docs/PowerForge.Web.WarningCodes.md`.
- Release/download checks emitted by verify include:
  - `PFWEB.RELEASE.NO_MATCH` (referenced product has no release assets / release-hub data missing)
  - `PFWEB.RELEASE.PRODUCT_MISSING` (asset product exists but products catalog entry is missing)
  - `PFWEB.RELEASE.ASSET_COLLISION` (duplicate asset entries in release-hub data)
- Baselines:
  - `baseline`: path to a baseline file (must resolve under the site root)
  - `baselineGenerate`: write a baseline from current warnings
  - `baselineUpdate`: merge current warnings into an existing baseline
  - `failOnNewWarnings`: fail only when warnings not present in baseline are produced (recommended for CI)
- Failure previews (pipeline output):
  - `warningPreviewCount`: number of warnings included in the thrown failure summary
  - `errorPreviewCount`: number of errors included in the thrown failure summary

#### docs-sync

Check source-backed Markdown code blocks without building a website:

```json
{
  "task": "docs-sync",
  "config": "../Build/docs-sync.json"
}
```

The task fails when selected blocks are stale. Set `apply: true` only for an
explicit refresh operation. Source files are checked on every run, including
cached pipelines. See [source-backed Markdown examples](PowerForge.DocsSync.md)
for marker syntax, configuration paths, and the standalone `powerforge docs sync`
command.

#### markdown-fix
Normalizes markdown hygiene issues in content folders (dry-run by default).
```json
{
  "task": "markdown-fix",
  "config": "./site.json",
  "include": "blog/**/*.md",
  "exclude": "**/archive/**",
  "apply": false,
  "failOnChanges": true,
  "reportPath": "./_reports/markdown-fix.json",
  "summaryPath": "./_reports/markdown-fix.md"
}
```
Notes:
- Fixes run against markdown files (`*.md`) under `root`/`path`/`siteRoot`, or from `config` (content root).
- `apply: false` is a dry-run (CI-friendly); `apply: true` writes changes.
- `failOnChanges: true` fails the step when dry-run detects files that need fixes.
- Reports:
  - `reportPath`: writes structured JSON output
  - `summaryPath`: writes markdown summary with totals and per-file breakdown
- Current normalizations include:
  - multiline media tag normalization outside code fences (`img`, `iframe`, `video`, `audio`, `source`, `picture`)
  - simple HTML-to-markdown replacements (`h1..h6`, `strong/b`, `em/i`, `p`, `br`)

#### doctor
Runs build/verify/audit as one health-check step.
```json
{
  "task": "doctor",
  "config": "./site.json",
  "out": "./Artifacts/site",
  "build": true,
  "verify": true,
  "audit": true,
  "failOnWarnings": true,
  "failOnNavLint": true,
  "failOnThemeContract": true,
  "summary": true,
  "sarif": true
}
```
Notes:
- Supports the same strict verify flags as `verify`.
- Supports `suppressWarnings` to filter verify warnings before policy evaluation.
- Supports `suppressIssues` to filter audit issues before counts/gates and before writing summary/SARIF.
- Supports verify baselines (prefix `verify*` to avoid confusion with audit baselines):
  - `verifyBaseline`: path to a verify baseline file
  - `verifyBaselineGenerate` / `verifyBaselineUpdate`
  - `verifyFailOnNewWarnings`: fail only when verify emits new warnings vs baseline
- Supports audit controls (`requiredRoutes`, `navRequiredLinks`, `checkHeadingOrder`, `checkSeoMeta`, `checkLinkPurpose`, etc.).

#### apidocs
Generates API reference output from XML docs (optionally enriched by assembly).
```json
{
  "task": "apidocs",
  "config": "./site.json",
  "xml": "./Artifacts/generated/MyLib.xml",
  "assembly": "./Artifacts/generated/MyLib.dll",
  "out": "./Artifacts/site/api",
  "title": "API Reference",
  "baseUrl": "/api",
  "format": "json",
  "includeNamespace": "MyLib",
  "excludeType": "MyLib.InternalHelper,MyLib.Internal*"
}
```
Notes:
- `format`: `json`, `html`, `hybrid`, or `both` (json + html)
- `title`: used for both `<title>` and the visible API overview `<h1>` (important for multi-API sites)
- `inputs` (alias: `entries`) can run multiple API docs inputs in one step. Parent settings act as defaults.
- HTML mode can include `headerHtml` + `footerHtml` fragments
- Critical CSS (optional):
  - `injectCriticalCss: true` inlines `assetRegistry.criticalCss` from `site.json` into API pages (requires `config`)
  - `criticalCssPath` (or `criticalCss`) inlines a single CSS file into API pages
- `config` (recommended) enables best-practice defaults.
  - If `config` is omitted, the pipeline will use `./site.json` when it exists at the pipeline root.
  - if `nav` is not set, it prefers `static/<dataRoot>/site-nav.json` (when present), otherwise falls back to `config`
  - if `headerHtml`/`footerHtml` are not set, the engine will try to use `themes/<defaultTheme>/partials/api-header.html` + `api-footer.html` (when present), otherwise falls back to `header.html` + `footer.html`
- `template`: `simple` (default) or `docs` (sidebar layout)
- `type`: `CSharp` (default) or `PowerShell` (uses PowerShell help XML)
- `legacyAliasMode` (`legacy-alias-mode`) controls docs-template flat aliases (`/api/<slug>.html`):
  - `noindex` (default): keep compatibility alias pages, mark them `noindex,follow`
  - `redirect`: emit lightweight alias redirect pages to canonical `/api/<slug>/`
  - `omit`: do not emit flat alias pages
- `generateGitFreshness` (`generate-git-freshness`) opt-in enables git-aware API freshness metadata/badges
  - `gitFreshnessNewDays` / `git-freshness-new-days`: max age for `new` badges (default `14`)
  - `gitFreshnessUpdatedDays` / `git-freshness-updated-days`: max age for `updated` badges (default `90`)
  - best-effort only: if git metadata is unavailable, generation continues without freshness fields
- `templateRoot` lets you override built-in templates/assets by placing files like
  `index.html`, `type.html`, `docs-index.html`, `docs-type.html`, `docs.js`, `docs-content.js`,
  `search.js`, or `fallback.css` in that folder
- `templateIndex`, `templateType`, `templateDocsIndex`, `templateDocsType` let you
  override a single template file without a template root
  - `docsScript` / `searchScript` let you override the embedded JS files
  - `docsHome` / `docsHomeUrl` override the "Back to Docs" link in the sidebar (default `/docs/`)
  - `sidebar` (`left` or `right`) controls the docs sidebar position (`template: docs`)
  - `bodyClass` sets the `<body>` class on API docs pages (default `pf-api-docs`)
  - social preview controls:
    - `socialImage` / `socialTwitterCard` set default OG/Twitter image and card type
    - `socialImageWidth` / `socialImageHeight` set OG image dimensions for static social images
    - `socialTwitterSite` / `socialTwitterCreator` set Twitter account handles for cards
    - `socialAutoGenerate: true` enables per-page API social card PNG generation
    - `socialCardPath` sets output URL prefix (default `/assets/social/generated/api`)
    - `socialCardWidth` / `socialCardHeight` control generated card dimensions (default `1200x630`)
    - `socialCardTheme` selects a named theme from the config's `Social.GeneratedCardThemes`, including its tokens, logo, and font files
    - `socialCardTitle: "name"` uses the type or command name without a namespace or SEO suffix; `"seo"` preserves the full SEO title
    - `socialCardsRequired: true` fails if a requested API card cannot be rendered; the site's `Social.SocialCardsRequired` also applies
    - a theme with `Variant: "code-led"` shows the type declaration or first command syntax line in the image column, using `socialCard.fontMono`
    - `socialCard.codeFontSize` and `socialCard.codeMaxLines` tune that code excerpt (25 px and six lines by default at `1200x630`)
  - `sourceRoot` / `sourceUrl` enable source links in the API docs (requires PDB)
  - `sourcePathPrefix` prepends a stable prefix to resolved source paths before URL token expansion (useful for mixed-repo or nested-source layouts)
- `includeUndocumented` (default `true`) adds public types/members missing from XML docs
- `nav`: path to `site.json` or `site-nav.json` to inject navigation tokens into header/footer
- `navSurface`:
  - optional explicit surface name from `site-nav.json.surfaces` (for example `apidocs`, `docs`, `main`)
  - when set, API docs navigation tokens are sourced from that surface
- `navContextPath` / `navContextCollection` / `navContextLayout` / `navContextProject`:
  - optional context used to select `Navigation.Profiles` when injecting nav tokens
  - default behavior: profile selection uses the site root (`/`) unless you set `navContextPath` explicitly
  - if you want API pages to use an `/api/` profile override, set `navContextPath: "/api/"` on the apidocs step
- `failOnWarnings`: fail the pipeline step when API docs emits warnings
  - default: `true` in CI (when `CI=true`) unless running `mode: dev` / `--fast`
- `suppressWarnings`: array of warning suppressions (same matching rules as `verify`)
  - useful codes: `[PFWEB.APIDOCS.CSS.CONTRACT]`, `[PFWEB.APIDOCS.NAV.FALLBACK]`, `[PFWEB.APIDOCS.INPUT.*]`, `[PFWEB.APIDOCS.SOURCE]`, `[PFWEB.APIDOCS.XREF]`, `[PFWEB.APIDOCS.DISPLAY]`, `[PFWEB.APIDOCS.MEMBER.SIGNATURES]`
- Full warning code catalog: `Docs/PowerForge.Web.WarningCodes.md`.
- If `nav` is provided but your custom `headerHtml`/`footerHtml` fragments do not contain `{{NAV_LINKS}}` / `{{NAV_ACTIONS}}`, the generator emits `[PFWEB.APIDOCS.NAV]` warnings.
- Source-link diagnostics emit `[PFWEB.APIDOCS.SOURCE]` warnings for mapping issues (for example unmatched `sourceUrlMappings.pathPrefix` or likely duplicated GitHub path prefixes causing 404 source/edit links).
- Preflight also warns when `sourceRoot` appears to be one level above the targeted GitHub repo and `sourceUrl` does not use `{root}`. This usually means links will render as `<Repo>/<Repo>/...` and 404.
- Source URL templates are validated preflight:
  - require at least one path token (`{path}`, `{pathNoRoot}`, `{pathNoPrefix}`)
  - warn on unsupported tokens (supported: `{path}`, `{line}`, `{root}`, `{pathNoRoot}`, `{pathNoPrefix}`)
- Additional `apidocs` preflight checks emit warning codes before generation starts:
  - `[PFWEB.APIDOCS.SOURCE]` for source-link config issues (for example `sourceUrlMappings` configured without `sourceRoot`/`sourceUrl`, missing `sourceRoot` directory, duplicate mapping prefixes, or `sourceRoot` aimed above the repo root)
  - `[PFWEB.APIDOCS.NAV]` for nav config issues (for example `navSurface` configured without `nav`)
  - `[PFWEB.APIDOCS.POWERSHELL]` for missing PowerShell examples paths when `psExamplesPath` is set
- `warningPreviewCount`: how many warnings to print to console (default `2` in dev, `5` otherwise)
- `includeNamespace` / `excludeNamespace` are comma-separated namespace prefixes (pipeline only)
- `includeType` / `excludeType` accept comma-separated full type names (supports `*` suffix for prefix match)
- `quickStartTypes` (aliases: `quickstartTypes`, `quick-start-types`) accepts comma-separated simple type names for the "Quick Start" and "Main API" sections
- `displayNameMode` (alias: `display-name-mode`) controls generated type labels:
  - `short` keeps short names only
  - `namespace-suffix` (default) disambiguates duplicate short names
  - `full` uses full type names in docs and JSON search/index artifacts
- API coverage reports and gates:
  - `coverageReport`: write coverage JSON (default: `coverage.json` under apidocs output)
  - `generateCoverageReport`: enable/disable coverage report generation (default: `true`)
  - `xrefMap`: write API xref map JSON (default: `xrefmap.json` under apidocs output)
  - `generateXrefMap`: enable/disable xref map generation (default: `true`)
  - `generateMemberXrefs`: include member/parameter xref entries in the map (default: `true`)
  - `memberXrefKinds`: optional member-kind filter (`constructors,methods,properties,fields,events,extensions,parameters`)
  - `memberXrefMaxPerType`: optional cap for member xref entries per type/command (`0` = unlimited)
  - coverage thresholds (0-100): `minTypeSummaryPercent`, `minTypeRemarksPercent`, `minTypeCodeExamplesPercent`, `minMemberSummaryPercent`, `minMemberCodeExamplesPercent`, `minPowerShellSummaryPercent`, `minPowerShellRemarksPercent`, `minPowerShellCodeExamplesPercent`, `minPowerShellAuthoredHelpCodeExamplesPercent`, `minPowerShellImportedScriptCodeExamplesPercent`, `minPowerShellImportedScriptPlaybackMediaPercent`, `minPowerShellImportedScriptPlaybackMediaWithPosterPercent`, `minPowerShellParameterSummaryPercent`
  - source coverage thresholds (0-100): `minTypeSourcePathPercent`, `minTypeSourceUrlPercent`, `minMemberSourcePathPercent`, `minMemberSourceUrlPercent`, `minPowerShellSourcePathPercent`, `minPowerShellSourceUrlPercent`
  - PowerShell example quality thresholds: `maxPowerShellGeneratedFallbackOnlyExamplePercent` (0-100), `maxPowerShellGeneratedFallbackOnlyExampleCount` (>=0), `maxPowerShellImportedScriptPlaybackMediaWithoutPosterCount` (>=0), `maxPowerShellImportedScriptPlaybackMediaUnsupportedSidecarCount` (>=0), `maxPowerShellImportedScriptPlaybackMediaOversizedAssetCount` (>=0), `maxPowerShellImportedScriptPlaybackMediaStaleAssetCount` (>=0)
  - source quality max-count thresholds (>=0): `maxTypeSourceInvalidUrlCount`, `maxMemberSourceInvalidUrlCount`, `maxPowerShellSourceInvalidUrlCount`, `maxTypeSourceUnresolvedTemplateCount`, `maxMemberSourceUnresolvedTemplateCount`, `maxPowerShellSourceUnresolvedTemplateCount`, `maxTypeSourceRepoMismatchHints`, `maxMemberSourceRepoMismatchHints`, `maxPowerShellSourceRepoMismatchHints`
  - `failOnCoverage`: fail step when thresholds are below minimums (default: `true` when any threshold is configured)
  - `coveragePreviewCount`: max failed coverage metrics shown in logs
  - PowerShell-only example inputs: `psExamplesPath`, `generatePowerShellFallbackExamples`, `powerShellFallbackExampleLimit`
  - optional PowerShell example validation:
    - `validatePowerShellExamples`: enable parser-based validation for imported example scripts
    - `powerShellExampleValidationReport`: custom report path (default: `powershell-example-validation.json` under apidocs output)
    - `powerShellExampleValidationTimeoutSeconds`: parser timeout (default: `60`)
    - `failOnPowerShellExampleValidation`: fail the step when validation cannot run cleanly or when imported scripts contain syntax errors
  - optional matched example execution:
    - `executePowerShellExamples`: run matched PowerShell example scripts after syntax validation
    - `powerShellExampleExecutionTimeoutSeconds`: per-example execution timeout (default: `60`)
    - `failOnPowerShellExampleExecution`: fail the step when matched examples fail execution or execution cannot complete cleanly
    - execution implicitly enables `validatePowerShellExamples`
    - report writing emits per-example transcript artifacts beside `powershell-example-validation.json`
    - validation JSON keeps paths normalized when possible and includes captured stdout/stderr/skip reasons for each executed script
    - successful imported examples can reuse those transcript artifacts as terminal-style example media links in generated API docs
    - curated `.cast` / `.asciinema` sidecars beside imported `.ps1` examples are also staged automatically, with matching image sidecars used as poster art when present
    - asset-health warnings flag unsupported same-name sidecars, oversized playback assets, and stale captures/posters that are older than the current example script
    - coverage reports can distinguish imported playback media from plain imported code examples, including whether poster art is present for every playback embed
    - coverage can also track playback-sidecar health issues directly, so CI can fail on stale, oversized, or unsupported playback assets without depending on generic warning handling
    - when imported terminal media exists, step summaries also include `ps-example-media: powershell-example-media-manifest.json` so CI logs expose the emitted media-manifest artifact directly
  - validation also emits `[PFWEB.APIDOCS.POWERSHELL]` warnings when an imported example script fails syntax validation, does not reference any documented command from the selected help input, or fails execution after matching

Multi-library batch example:
```json
{
  "task": "apidocs",
  "config": "./site.json",
  "format": "both",
  "template": "docs",
  "css": "/css/app.css,/css/api.css",
  "inputs": [
    {
      "id": "core-csharp",
      "type": "CSharp",
      "xml": "./Artifacts/core/Core.xml",
      "assembly": "./Artifacts/core/Core.dll",
      "out": "./_site/api/core",
      "title": "Core API",
      "baseUrl": "/api/core"
    },
    {
      "id": "module-powershell",
      "type": "PowerShell",
      "helpPath": "./Module/en-US/Module-help.xml",
      "out": "./_site/api/powershell",
      "title": "PowerShell Cmdlets",
      "baseUrl": "/api/powershell"
    }
  ]
}
```

##### Template overrides
You can fully control the API docs layout by providing a template root or per-file overrides.
Starter templates live in:
- `Assets/ApiDocs/Templates/default` (matches the embedded defaults)
- `Assets/ApiDocs/Templates/sidebar-right` (example that moves the sidebar)
For CSS hooks and JS expectations, see `Docs/PowerForge.Web.ApiDocs.md`.

Recommended usage:
```json
{
  "task": "apidocs",
  "type": "CSharp",
  "xml": "./Artifacts/MyLib.xml",
  "assembly": "./Artifacts/MyLib.dll",
  "out": "./Artifacts/site/api",
  "format": "both",
  "template": "docs",
  "templateRoot": "./Assets/ApiDocs/Templates/default",
  "css": "/css/api-docs.css",
  "headerHtml": "./themes/nova/partials/api-header.html",
  "footerHtml": "./themes/nova/partials/api-footer.html",
  "nav": "./site.json"
}
```

PowerShell help usage:
```json
{
  "task": "apidocs",
  "type": "PowerShell",
  "help": "./Module/en-US/MyModule-help.xml",
  "out": "./Artifacts/site/api",
  "format": "both",
  "template": "docs",
  "css": "/css/api-docs.css"
}
```
Notes:
- If `help` points to a folder, the first `*-help.xml` file is used.
- For deterministic output, point to a specific help XML file.

##### Template tokens
Common tokens (all templates):
- `{{CSS}}` – stylesheet link or inline fallback CSS
- `{{CRITICAL_CSS}}` – optional critical CSS HTML injected into `<head>` (typically `<style>...</style>`)
- `{{HEADER}}` / `{{FOOTER}}` – injected header/footer fragments (optional)

Simple templates:
- `index.html`: `{{TITLE}}`, `{{TYPE_COUNT}}`, `{{TYPE_LINKS}}`, `{{SEARCH_SCRIPT}}`
- `type.html`: `{{TYPE_TITLE}}`, `{{TYPE_FULLNAME}}`, `{{TYPE_SUMMARY}}`, `{{TYPE_REMARKS}}`, `{{MEMBERS}}`

Docs templates (`template: docs`):
  - `docs-index.html`: `{{TITLE}}`, `{{SIDEBAR}}`, `{{SIDEBAR_CLASS}}`, `{{MAIN}}`, `{{DOCS_SCRIPT}}`, `{{SECTION_LABEL}}`
  - `docs-type.html`: `{{TITLE}}`, `{{SIDEBAR}}`, `{{SIDEBAR_CLASS}}`, `{{MAIN}}`, `{{DOCS_SCRIPT}}`, `{{SECTION_LABEL}}`

Header/footer fragments can use nav tokens when `nav` is provided:
- `{{SITE_NAME}}`, `{{BRAND_NAME}}`, `{{BRAND_URL}}`, `{{BRAND_ICON}}`
- `{{NAV_LINKS}}`, `{{NAV_ACTIONS}}`
- `{{FOOTER_PRODUCT}}`, `{{FOOTER_RESOURCES}}`, `{{FOOTER_COMPANY}}` for the legacy three-column footer contract
- every exported footer menu also receives deterministic tokens derived from its menu name: uppercase letters and digits with other characters normalized to `_` (for example, `footer-products` becomes `{{FOOTER_PRODUCTS}}` and `{{FOOTER_PRODUCTS_LIST_ITEMS}}`)
- use the base named token when a fragment needs bare links; use its `_LIST_ITEMS` form inside a semantic `<ul>` or `<ol>` so generated API footers can share the exact markup and spacing of the main site footer
- configured empty footer menus still resolve both named tokens to an empty string, so temporary navigation changes cannot leak unresolved placeholders
- menu names must remain distinct after normalization; collisions emit a generator warning and therefore fail pipelines that enable `failOnWarnings`
- a footer placeholder supplied explicitly through `templateTokens` is treated as caller-owned and does not require a navigation file
- `{{YEAR}}`

Project.json example (metadata you can reuse across repos):
```json
{
  "ApiDocs": {
    "Type": "CSharp",
    "AssemblyPath": "artifacts/MyLib.dll",
    "XmlDocPath": "artifacts/MyLib.xml",
    "OutputPath": "api"
  }
}
```
Notes:
- `ApiDocs` in `project.json` is **metadata**; today you still add the `apidocs` pipeline step.
- See `Samples/PowerForge.Web.Sample/projects/ApiDocsDemo/project.json` for a full example.

#### xref-merge
Merges multiple xref maps into one shared map (useful when combining C# API docs, PowerShell API docs, and site pages).
```json
{
  "task": "xref-merge",
  "out": "./Artifacts/site/data/xrefmap.json",
  "mapFiles": [
    "./Artifacts/site/api/xrefmap.json",
    "./Artifacts/site/powershell/xrefmap.json",
    "./xref/site-xref-overrides.json"
  ],
  "preferLast": true,
  "maxReferences": 80000,
  "maxDuplicates": 200,
  "maxReferenceGrowthCount": 15000,
  "maxReferenceGrowthPercent": 35
}
```
Notes:
- Inputs can be files or directories.
- Directory inputs are scanned using `pattern` (default `*.json`) and `recursive` (default `true`).
- Duplicate UIDs:
  - merged by UID
  - aliases are unioned
  - `preferLast:true` lets later files override `href`/`name`
  - `failOnDuplicates:true` fails immediately when duplicates are detected
- Growth guardrails:
  - `maxReferences` warns when merged reference count exceeds the configured threshold (`0` disables)
  - `maxDuplicates` warns when duplicate UID count exceeds the configured threshold (`0` disables)
  - `maxReferenceGrowthCount` warns when merged reference growth exceeds an absolute delta versus previous output (`0` disables)
  - `maxReferenceGrowthPercent` warns when merged reference growth exceeds a percent delta versus previous output (`0` disables)
- Warning policy:
  - `failOnWarnings` defaults to `true` in CI and `false` in dev (same behavior as `apidocs`)
  - `warningPreviewCount` controls how many warnings are shown in logs

#### changelog
Generates a `data/changelog.json` file from a local `CHANGELOG.md` or GitHub releases.
```json
{
  "task": "changelog",
  "source": "auto",
  "changelog": "./CHANGELOG.md",
  "repo": "ExampleOrg/ExampleDocs",
  "out": "./Artifacts/site/data/changelog.json"
}
```
Notes:
- `source`: `auto` (default), `file`, or `github`
- Use `repo` (`owner/name`) or `repoUrl` for GitHub releases.
- Use `max` to limit number of releases.
- The generator emits `body_md`; the build converts it to `body` HTML automatically.

Usage scenarios:

Local changelog only:
```json
{
  "task": "changelog",
  "source": "file",
  "changelog": "./CHANGELOG.md",
  "out": "./Artifacts/site/data/changelog.json"
}
```

GitHub releases only:
```json
{
  "task": "changelog",
  "source": "github",
  "repo": "ExampleOrg/ExampleDocs",
  "token": "%GITHUB_TOKEN%",
  "max": 20,
  "out": "./Artifacts/site/data/changelog.json"
}
```

Template usage (Scriban):
```scriban
{{ for item in data.changelog.items }}
<article class="release">
  <h2>{{ item.title }}</h2>
  {{ if item.publishedAt }}<div class="release-date">{{ item.publishedAt }}</div>{{ end }}
  <div class="release-body">{{ item.body }}</div>
</article>
{{ end }}
```

#### release-hub
Generates a normalized `data/release-hub.json` document for changelog + downloads UI.
```json
{
  "task": "release-hub",
  "source": "github",
  "repo": "ExampleOrg/ExampleProduct",
  "tokenEnv": "GITHUB_TOKEN",
  "maxReleases": 200,
  "pageSize": 100,
  "maxPages": 3,
  "assetRules": [
    { "product": "example.desktop", "match": ["*Desktop*.zip"], "kind": "zip" },
    { "product": "example.cli", "match": ["*Cli*.zip"], "kind": "zip" }
  ],
  "out": "./data/release-hub.json"
}
```
Notes:
- `source`: `auto` (default), `file`, or `github`.
- `releasesPath` accepts local JSON (GitHub API array shape or release-hub shape) for deterministic/offline builds.
- `changelogPath` can be used as a markdown fallback when `source:file`.
- `tokenEnv` is preferred over inline `token` in CI.
- `retainLatestStableTagPrefixes` keeps the newest published stable release for each tag prefix even when it falls outside `maxReleases`. `retainAllStableTagPrefixes` keeps every published stable release for each prefix, including older versions needed for complete download history.
- `maxReleases` limits the normal timeline. The global latest stable and prerelease entries, plus configured retained product releases, can appear beyond that limit so the latest markers still identify releases present in the hub.
- With either retention option, GitHub pagination must reach the end of the release list. Set `maxPages` high enough to cover the history; a full final page gets one extra request to verify whether more releases exist. An incomplete scan fails. A previous same-repository hub may be preserved for latest-only retention when it contains each requested prefix; retain-all requires a complete fresh scan.
- `assetRules` classify multi-asset releases into product/channel/platform/kind buckets.
- Output is page-agnostic and can be rendered on home/docs/changelog/downloads pages from `data.release_hub`.

#### version-hub
Generates version-switcher metadata for multi-version docs sites.
```json
{
  "task": "version-hub",
  "title": "ExampleDocs Versions",
  "discoverRoot": "./versions",
  "discoverPattern": "v*",
  "basePath": "/docs/",
  "setLatestFromNewest": true,
  "out": "./data/version-hub.json"
}
```

Notes:
- Use explicit `versions`/`entries` arrays when you want full control over labels/channels/flags.
- Use `discoverRoot` to auto-discover folder-based versions (for example `v1.0`, `v2.0`, `v3.0-preview1`).
- Output includes:
  - `latestPath` and `ltsPath` for theme switchers/canonical helpers
  - ordered `versions` list with `latest`, `lts`, `deprecated`, and optional `aliases`
- Best practice: run this before `build` so templates can consume `data/version-hub.json`.
- To wire it into `site.json` versioning without duplicating entries, set `Versioning.HubPath` to the generated file and leave `Versioning.Versions` empty.

#### package-hub
Generates a unified package/module metadata JSON file from `.csproj` and `.psd1` inputs.
```json
{
  "task": "package-hub",
  "title": "Example Package Hub",
  "projectFiles": [
    "../src/Example.Core/Example.Core.csproj",
    "../src/Example.Cli/Example.Cli.csproj"
  ],
  "moduleFiles": [
    "../Module/Example.psd1"
  ],
  "out": "./data/package-hub.json"
}
```
Notes:
- Supports `project` / `projects` / `projectFiles` (`project-files`) for `.csproj` inputs.
- Supports `module` / `modules` / `moduleFiles` (`module-files`) for `.psd1` inputs.
- Output includes:
  - libraries: package id/version, target frameworks, and package references
  - modules: module version, PowerShell compatibility, exported commands, required modules
  - warnings: missing files or parse issues
- PowerShell `RequiredModules` supports both string entries and hashtable entries (`ModuleName` + version keys).
- Best used before `build` so templates can consume `data/package-hub.json`.

#### private-gallery-index
Generates private PowerShell gallery data from an Azure Artifacts feed.
```json
{
  "task": "private-gallery-index",
  "provider": "azure-artifacts",
  "organization": "evotecpl",
  "project": "PowerShellGallery",
  "feed": "PowerShellGalleryFeed",
  "repositoryName": "EvotecPowerShellGallery",
  "includeAllVersions": true,
  "includePackageContent": true,
  "includeMetrics": false,
  "maxDocumentContentBytes": 262144,
  "tokenEnv": "AZURE_DEVOPS_TOKEN",
  "auth": "bearer",
  "out": "./data/private-gallery",
  "projectCatalog": "./data/projects/catalog.json",
  "projectCatalogRoutePrefix": "/projects"
}
```

Notes:
- This is an engine/data task only; it does not generate a website UI.
- `provider` currently supports `azure-artifacts`.
- `auth` supports `bearer`, `basic`/`pat`, and `none`.
- `tokenEnv` is preferred over inline `token`.
- Output includes:
  - `feed.json`
  - `modules/<module>.json`
  - `modules/<module>/<version>.json`
  - `search.json`
- When `projectCatalog` / `projectCatalogPath` is set, the task also creates
  or merges standard `project-catalog` entries from the private feed packages.
  This is the preferred reusable path for portal sites: Azure Artifacts provides
  package/version/install facts, while the existing project catalog, docs sync,
  API docs, changelog, and downloads surfaces render the website.
- `projectCatalogRoutePrefix` defaults to `/projects`; use `/modules` only when
  the site intentionally exposes module-first routes.
- Azure Artifacts is used for feed/package/version inventory.
- When `includePackageContent` is true, the task downloads selected `.nupkg`
  files through the feed's NuGet V3 endpoint and inspects static package
  content without importing or executing modules.
- Static inspection can discover `.psd1`, README, docs, examples, external help
  XML, dependencies, tags, and exported/documented commands.
- Markdown/text package documentation content is retained in the generated JSON
  up to `maxDocumentContentBytes` per document so `portal-docs-index` can render
  bundled README/docs/changelog/license files as website pages without importing
  or executing the module.
- `includeMetrics` queries Azure Artifacts package and version metrics. Microsoft
  documents those endpoints with a stronger packaging scope than basic read, so
  metric failures are reported as warnings and do not block inventory/content
  indexing.
- Best used before `build` so templates and search data can consume
  `data/private-gallery/feed.json`.

#### portal-docs-index
Generates company portal documentation data from website-local content, private
gallery package metadata, and repository-backed docs.
```json
{
  "task": "portal-docs-index",
  "sources": "./portal.sources.json",
  "privateGallery": "./data/private-gallery/feed.json",
  "includeContent": true,
  "tokenEnv": "GITHUB_TOKEN",
  "out": "./data/portal"
}
```

Example `portal.sources.json`:
```json
{
  "schemaVersion": 1,
  "format": "powerforge.portal.sources",
  "defaults": {
    "branch": "main",
    "include": [ "README.md", "CHANGELOG.md", "Docs/**/*.md", "docs/**/*.md" ],
    "exclude": [ "**/bin/**", "**/obj/**", "**/_site/**", "**/.git/**" ]
  },
  "sources": [
    {
      "id": "portal-local",
      "kind": "local",
      "path": "./content",
      "include": [ "docs/**/*.md", "maintainers/**/*.md", "sop/**/*.md" ],
      "placement": { "surface": "knowledge-base", "navigationGroup": "Documentation" }
    },
    {
      "id": "pspublishmodule",
      "kind": "module",
      "module": "PSPublishModule",
      "owner": "EvotecIT",
      "repo": "PSPublishModule",
      "include": [ "README.md", "CHANGELOG.md", "Docs/PSPublishModule.PrivateGalleries.md" ],
      "relationshipDefaults": { "module": "PSPublishModule", "tags": [ "PowerForge", "PrivateGallery" ] }
    },
    {
      "id": "internal-azdo-repository",
      "kind": "azure-devops",
      "organization": "evotecpl",
      "project": "PowerShellGallery",
      "repository": "InternalModule",
      "branch": "main",
      "authentication": "pat",
      "include": [ "README.md", "Docs/**/*.md" ],
      "placement": { "surface": "module", "module": "InternalModule", "navigationGroup": "Repository docs" },
      "relationshipDefaults": { "module": "InternalModule", "tags": [ "AzureDevOps" ] }
    }
  ]
}
```

Notes:
- This is an engine/data task only; themes decide how to render the portal UI.
- Output includes `docs.json` and `search.json`.
- `local` sources read markdown/text files from the website repository.
- `package` sources project document assets discovered by `private-gallery-index`
  from inspected `.nupkg` content; no module code is imported or executed.
- `module` sources are a reusable shortcut for company/private gallery sites.
  They expand to a package-backed source plus a repository-backed source when
  repository details are present. This lets a team declare one module once and
  get bundled package docs and related repo docs under the same module page.
  Use `includePackageDocs:false` or `includeRepositoryDocs:false` to disable
  either side.
- `github` sources enumerate repository files through the GitHub tree API and
  fetch raw content when `includeContent` is true. Use `tokenEnv` for private
  repositories or higher API limits.
- `azure-devops` sources enumerate repository files through Azure DevOps Git
  Items and fetch item content when `includeContent` is true. Use `auth:
  "bearer"`/default for job access tokens or `authentication: "pat"` for PAT
  style basic-token requests.
- Best used after `private-gallery-index` and before `build`, so templates and
  client-side search can consume `data/portal/docs.json` and
  `data/portal/search.json`.

#### portal-module-pages
Generates static Markdown pages for each private gallery module by composing
`private-gallery-index` feed data with `portal-docs-index` documentation data.
```json
{
  "task": "portal-module-pages",
  "privateGallery": "./data/private-gallery/feed.json",
  "portalDocs": "./data/portal/docs.json",
  "profileName": "EvotecPowerShellGallery",
  "repositoryName": "PowerShellGalleryFeed",
  "indexLayout": "module-catalog",
  "moduleLayout": "module-detail",
  "documentLayout": "module-document",
  "out": "./content/generated/modules"
}
```

Notes:
- Output is content, not rendered HTML. Add a site collection that points at the
  generated folder, for example `Input: "content/generated/modules"` and
  `Output: "/modules"`, then run `build`.
- Each module gets an `index.md` page with install/update commands, module
  facts, commands, package document assets, related portal/repository docs,
  dependencies, and versions.
- Use `layout` as the fallback layout for every generated page, or use
  `indexLayout`, `moduleLayout`, and `documentLayout` when a theme has native
  catalog/detail/document surfaces. Generated front matter also includes
  `meta.pageKind` plus page-specific counts so layouts do not need to infer the
  surface from the URL.
- Portal docs with embedded content get generated module-related pages under
  `<module>-<doc>/`, so repository-maintained README/changelog/how-to files can
  be displayed without copying them into the website repository.
- The task does not contact the feed or repositories. It consumes the JSON
  outputs from the earlier tasks, which keeps page generation deterministic and
  reusable in CI.

#### llms
Generates `llms.txt`, `llms.json`, and `llms-full.txt`.
```json
{
  "task": "llms",
  "siteRoot": "./Artifacts/site",
  "contentKind": "Package",
  "project": "./src/MyLib/MyLib.csproj",
  "apiIndex": "./Artifacts/site/api/index.json",
  "apiBase": "/api",
  "name": "MyLib",
  "packageId": "MyLib",
  "version": "1.2.3",
  "apiLevel": "Summary",
  "apiMaxTypes": 200,
  "apiMaxMembers": 1500
}
```
Notes:
- `contentKind`: `Package` (default) for installable packages/modules/tools, or `Site` for portals that must not emit package, version, or installation metadata
- `installPolicy`: `Declared` uses declared package identities; `None` omits installation commands; `VerifiedCatalog` requires `publicationCatalog`, plus `nugetOwner` for .NET packages/tools and `powerShellGalleryOwner` for modules. `packageFiles` supplies each suite package's identity and exact source version; it does not establish publication.
- Package metadata comes from the project, `Directory.Build.props`, `Directory.Build.targets` and their unconditional imports without running MSBuild. Conditions may use `and`, `or`, `!`, parentheses, string comparisons and `StartsWith`, `EndsWith` or `Contains` on a known property. When an identity or version still depends on something outside those files, such as `$(Configuration)`, the step fails and names the property.
- `VerifiedCatalog` emits a command only when its source version exactly matches current owner-scoped publication evidence. The ecosystem catalog records one observed version per package, not its complete version history. A newer catalog version therefore also suppresses a command for an older source version. Supply release-aligned manifests and regenerate a fresh catalog; do not replace a source version with the latest registry version just to obtain a command.
- `publicationCatalogMaxAgeHours` bounds catalog freshness when set to a positive value. Its default of zero disables the age check, so stale catalogs can pass unless a positive limit is supplied. Missing, invalid or wrong-owner catalogs fail generation. Individual packages with missing publication evidence, invalid versions, version mismatches or missing module owners are omitted and reported in `WebLlmsResult.Warnings`; the pipeline summary shows the emitted/total command count and every omission reason, including its registry. If every package is omitted, there is no `## Install` section. Inspect the warning before changing configuration.
- `Site` content can still include an explicitly configured `quickstart`; package content omits the quickstart section when no meaningful snippet is available
- API resource metadata is emitted only for an index that exists and contains valid JSON; a configured missing or invalid index fails the step
- use `apiIndexes` for multiple catalogs under the generated site root, where their published routes can be derived without guessing
- configured project and quickstart files must exist; an empty quickstart or package identity that cannot be resolved from ordered project, `Directory.Build.props`, `Directory.Build.targets`, and explicit import metadata fails the step
- the pipeline cache fingerprints those implicit MSBuild metadata inputs, including resolved imported files
- when `Site` has no explicit `name`, the generator reads the site title or first heading from `index.html` instead of using the output directory name
- `apiLevel`: `None` (default), `Summary`, or `Full`
- `apiMaxTypes` / `apiMaxMembers` cap the size of API detail sections in `llms-full.txt`

#### compat-matrix
Generates compatibility matrix data for C# libraries and PowerShell modules.
```json
{
  "task": "compat-matrix",
  "title": "Example Compatibility",
  "csprojFiles": ["./src/Example/Example.csproj"],
  "psd1Files": ["./Module/Example.psd1"],
  "entries": [
    {
      "type": "nuget",
      "id": "Example.Extensions",
      "version": "1.2.0-preview.1",
      "targetFrameworks": ["net10.0"],
      "status": "preview"
    }
  ],
  "out": "./data/compat-matrix.json",
  "markdownOut": "./content/docs/compatibility.md"
}
```
Notes:
- `csproj` / `csprojFiles` discover package id, version, TFMs, and package dependencies from project files.
- `psd1` / `psd1Files` discover module version, PowerShell version/editions, and required modules.
- explicit `entries` are merged with discovered rows (explicit values win when duplicated by type+id).
- Use `includeDependencies:false` to omit dependency columns from generated outputs.

#### sitemap
Generates `sitemap.xml` and (optionally) JSON/HTML outputs, `sitemap-news.xml`, and a sitemap index.
```json
{
  "task": "sitemap",
  "siteRoot": "./Artifacts/site",
  "baseUrl": "https://example.com",
  "includeLanguageAlternates": true,
  "entriesJson": "./data/sitemap.entries.json",
  "newsOut": "./Artifacts/site/sitemap-news.xml",
  "newsPaths": ["/news/**", "/blog/**"],
  "newsMetadata": {
    "publicationName": "Example Product",
    "publicationLanguage": "en"
  },
  "imageOut": "./Artifacts/site/sitemap-images.xml",
  "imagePaths": ["/blog/**", "/news/**", "/docs/**"],
  "videoOut": "./Artifacts/site/sitemap-videos.xml",
  "videoPaths": ["/showcase/**", "/news/**"],
  "sitemapIndex": "./Artifacts/site/sitemap-index.xml",
  "extraPaths": ["/robots.txt"],
  "json": true,
  "jsonOut": "./Artifacts/site/sitemap/index.json",
  "generateBrowserStylesheet": false,
  "html": true,
  "htmlTemplate": "./themes/nova/templates/sitemap.html",
  "htmlTitle": "Sitemap",
  "htmlCss": "/themes/nova/assets/app.css",
  "entries": [
    { "path": "/docs/", "changefreq": "weekly", "priority": "0.8" }
  ]
}
```
Notes:
- By default, HTML discovery excludes utility pages (`*.scripts.html`, `*.head.html`, `api-fragments/**`) and pages with robots `noindex`.
- `siteRoot` and `baseUrl` can be inferred from `config` (`site.json`) plus a prior `build` step output, so you can avoid duplicating values.
- `entries` only override metadata (priority/changefreq/lastmod) for specific paths.
- `entriesJson` can load entries from a file (`[{...}]` or `{ "entries":[...] }`) so sitemap HTML can be driven from JSON content.
- `newsOut` / `newsPaths` generate a Google News sitemap from matching routes. Defaults cover root `news/**` and localized `**/news/**` routes. Only articles published within the past two days are included. Set `publicationDate` (or `datePublished`) on explicit entries; builder metadata and rendered publication metadata also supply this value. Modification time and rebuild time do not substitute for publication time. Older and undated articles remain eligible for the regular sitemap.
- `newsMetadata` sets publication metadata for the news sitemap (`publicationName`, `publicationLanguage`, `genres`, `access`, `keywords`).
- `imageOut` / `imagePaths` generate an image sitemap from matching routes that contain discovered image URLs.
- `videoOut` / `videoPaths` generate a video sitemap from matching routes that contain discovered video URLs.
- `sitemapIndex` emits a sitemap index file that references generated XML sitemap outputs.
- Regular, image, and video maps split at 50,000 URLs or 50 MiB of uncompressed XML. News maps split at 1,000 recent articles. The original output path becomes an index when partitioning is needed, and numbered `.part-0001.xml` files hold the URLs. Publish all generated parts together with the index. The .NET result exposes these paths through `XmlOutputPaths`; a combined index references leaves directly. Regeneration retires obsolete parts marked as generated by PowerForge.
- Sitemap filtering applies after merging HTML, builder metadata, explicit entries, and API maps. Error pages and excluded or noindex routes stay excluded. A rendered canonical link takes precedence over supplied `canonical` metadata and resolves against the document URL and any HTML base URL; a route pointing to a different canonical URL is omitted.
- News generation reevaluates the publication window on each run. Other cached sitemap steps verify all generated index leaves, including detecting missing parts.
- image/video URL discovery is automatic for rendered HTML (`<img src>`, `<video src>`, `<source src>`, `<iframe src>`), and can also be provided via `entries[].images` / `entries[].videos`.
- `json`/`jsonOut` emit a machine-readable sitemap payload with resolved URLs and metadata.
- `generateBrowserStylesheet` controls whether XML sitemap files include an `xml-stylesheet` processing instruction and write `/sitemap.css` for browser-friendly viewing. It defaults to `true`; set it to `false` when you want raw XML browser rendering.
- `browserStylesheetHref` overrides the default `/sitemap.css` href when browser styling is enabled.
- Set `includeHtmlFiles: false` for a strict/manual sitemap.
- Set `includeNoIndexHtml: true` to include noindex pages anyway.
- Set `noDefaultExclude: true` to include utility pages (or pass `excludePatterns` for custom exclusions).
- `includeNoIndexPages` defaults to `false`; enable it to include explicit noindex entries from sitemap metadata payloads.
- `includeLanguageAlternates` (default `true`) emits `xhtml:link` alternates (`hreflang` and `x-default`) when `_powerforge/site-spec.json` contains an enabled `Localization` config.
- When `htmlCss` is omitted, PowerForge tries to auto-detect site/theme CSS so the HTML sitemap inherits theme styling.

#### optimize
Applies critical CSS, minifies HTML/CSS/JS, optimizes images, and can hash assets + generate cache headers.
```json
{
  "task": "optimize",
  "siteRoot": "./Artifacts/site",
  "config": "./site.json",
  "criticalCss": "./themes/example/critical.css",
  "cssPattern": "(app|api-docs)\\.css",
  "minifyHtml": true,
  "minifyCss": true,
  "minifyJs": true,
  "optimizeImages": true,
  "imageExtensions": [".png", ".jpg", ".jpeg", ".webp"],
  "imageQuality": 82,
  "imageMetadataPolicy": "preserve",
  "imageGenerateWebp": true,
  "imagePreferNextGen": true,
  "imageWidths": [480, 960, 1440],
  "imageEnhanceTags": true,
  "imageMaxTotalBytes": 50000000,
  "imageFailOnBudget": true,
  "hashAssets": true,
  "hashExtensions": [".css", ".js"],
  "hashExclude": ["**/nohash/**"],
  "cacheHeaders": true
}
```
Notes:
- `minifyHtml`, `minifyCss`, and `minifyJs` default to `false`; the `optimize` task does not minify by name alone, so CI/deploy pipelines should set them explicitly.
- `config` loads `AssetPolicy` from `site.json` (rewrites, hashing defaults, cache headers).
- `hashAssets` fingerprints final asset bytes after minification and reference
  stabilization, then rewrites root-relative and document-relative references in
  HTML and CSS (including the effective HTML `<base href>`). Cyclic references
  between fingerprinted assets fail closed instead of emitting immutable URLs
  whose names do not match their bytes. Documents with an invalid or cross-origin
  `<base href>` also fail before assets move because their local references cannot
  be rewritten safely. PowerForge keeps its canonical WebMCP
  runtime route and bytes stable so readiness verification can compare the
  deployed asset with the owning engine runtime.
- `cacheHeaders` writes `_headers` with cache-control rules (Netlify/Cloudflare Pages compatible).
- `imageGenerateWebp` / `imageGenerateAvif` can create next-gen variants when they are smaller than source output.
- `imageMetadataPolicy` controls the original file. `preserve` (default) leaves it byte-for-byte unchanged, including rights, color profiles, and Content Credentials. `stripAll` always rewrites the original after removing encoder-supported metadata, even when the rewritten file is larger.
- Generated WebP, AVIF, and responsive files are derivatives. They do not inherit a valid C2PA signature from the source; sign them separately when their provenance must remain verifiable.
- The older `imageStripMetadata: true` setting still maps to `stripAll`. Prefer the named policy in new configuration.
- `imagePreferNextGen` rewrites `<img src>` to next-gen output when available.
- `imageWidths` generates responsive variants and `srcset` entries.
- `imageEnhanceTags` injects `loading=\"lazy\"`, `decoding=\"async\"`, and intrinsic `width`/`height` (when known) on rewritten image tags.
- Markdown rendering also injects default `loading=\"lazy\"` and `decoding=\"async\"` on `<img>` tags when missing, so markdown image syntax (`![](...)`) gets sane defaults even before optimize runs. Control this via `site.json -> Markdown` (`AutoImageHints`, `DefaultImageLoading`, `DefaultImageDecoding`).
- `imageMaxBytesPerFile` / `imageMaxTotalBytes` define budgets; `imageFailOnBudget` fails the step if budgets are exceeded.
- `scopeFromBuildUpdated`: when enabled, and `htmlInclude` is not set, limits HTML processing to the HTML files updated by the most recent `build` step (when `siteRoot` matches build `out`). In `powerforge-web pipeline --fast` this is enabled by default; set to `false` to force full-site optimize even in fast mode.

#### dotnet-build project sets

Use `projects` instead of `project` to build several projects with the same
configuration and target framework in one SDK solution graph:

```json
{
  "task": "dotnet-build",
  "projects": ["../Library/Library.csproj", "../Adapter/Adapter.csproj"],
  "configuration": "Release",
  "framework": "net10.0"
}
```

This route requires an SDK that supports `.slnx` solutions (.NET SDK 9.0.200 or later).
Shared references build once, and outputs remain beside each project. Separate
steps handle different target frameworks. `skipIfProjectMissing` omits missing
optional projects. Project sets cannot set `runtime` at solution scope; use
separate `project` build steps or configure the runtime in each project.
Build and publish steps always invoke MSBuild; its dependency
graph determines which work can be skipped rather than the pipeline cache.

#### audit

Optional `config` reads the site's opt-in `OwnedLinks` policy without building.
See [owned-domain link audit](PowerForge.Web.ContentSpec.md#owned-domain-link-audit)
for sitemap resolution, HTTP fallback, severity, unknown results, and limits.
Configured audits bypass pipeline result caching. `doctor` uses the same policy
from its required site configuration.
Runs static (and optional rendered) checks against generated HTML.
```json
{
  "task": "audit",
  "siteRoot": "./Artifacts/site",
  "checkLinks": true,
  "checkAssets": true,
  "checkNav": true,
  "rendered": true,
  "renderedMaxPages": 10,
  "renderedInclude": "index.html,docs/**,benchmarks/**",
  "renderedExclude": "api/**,docs/api/**",
  "checkAgentContentSecurity": true,
  "agentContentFiles": ["llms.txt", "llms-full.txt", "llms.json"],
  "agentPublicationCatalog": "./data/ecosystem/stats.json",
  "agentPublicationCatalogMaxAgeHours": 48,
  "agentNuGetOwner": "ExampleOwner",
  "agentPowerShellGalleryOwner": "ExampleOwner",
  "summary": true
}
```
Notes:
- Static checks run by default; set `rendered: true` to enable Playwright checks.
- `renderedInclude` / `renderedExclude` are comma-separated glob patterns (paths are relative to `siteRoot`).
- `summary: true` writes `audit-summary.json` under `siteRoot` unless `summaryPath` is provided.
- `maxTotalFiles` can be used as a guardrail to keep site outputs from silently ballooning (for example, too many generated assets).
  - Use `budgetExclude` (comma-separated globs) to exclude folders like `api/**` from the file-count budget without excluding them from the HTML audit scope.
- `suppressIssues` (array of strings) filters audit issues before counts/gates and before printing/writing artifacts (use codes like `PFAUDIT.BUDGET` or `re:...`).
- Use `failOnIssueCodes` (comma-separated) for targeted hard gates on specific findings without failing an entire category (for example `media-img-dimensions,heading-order,head-render-blocking`).
- Use `noDefaultIgnoreNav` to disable the built-in API docs nav ignore list.
- Use `ignoreMedia` (comma-separated globs) to relax media checks for selected paths.
- Use `noDefaultIgnoreMedia` to disable the built-in API docs media-ignore list (`api/**`, `docs/api/**`, `api-docs/**`).
- Use `mediaProfiles` (`.json`) for path-scoped media policy overrides (for example allowing standard YouTube host on selected sections or tightening eager-image limits).
- Match precedence for `mediaProfiles`: longest `match` pattern wins.
- Use `navRequired: false` (or `navOptional: true`) if some pages intentionally omit a nav element.
- Use `navIgnorePrefixes` to skip nav checks for path prefixes (comma-separated, e.g. `api/,docs/api/`).
- `checkMediaEmbeds` (alias `checkMedia`) validates media/embed hygiene for page speed and UX:
  - iframe checks: `loading="lazy"`, `title`, external `referrerpolicy`, YouTube nocookie host hint
  - image checks: loading/decoding hints, intrinsic size/aspect-ratio hints, `srcset` + `sizes` pairing
  - rendered-content check: flags escaped media HTML tags (hint `media-escaped-html-tag`) when `<img>/<iframe>/...` appears as literal text outside code blocks
- `checkSeoMeta` validates canonical/OpenGraph/Twitter metadata consistency:
  - duplicate canonical, OG, and Twitter tags
  - absolute URL checks for canonical, `og:url`, `og:image`, `twitter:url`, `twitter:image`
  - missing `og:image` detection
  - skipped for pages marked with robots `noindex`
- Use `noDefaultExclude` to include partial HTML files like `*.scripts.html`.
- `renderedBaseUrl` lets you run rendered checks against a running server (otherwise a local server is started).
- `renderedServe`, `renderedHost`, `renderedPort` control the temporary local server used for rendered checks.
- `renderedCheckLayout` checks horizontal clipping of visible elements matching `renderedLayoutSelectors` (default `main`). `renderedViewports` accepts up to eight `{ "width": 390, "height": 844 }` objects; defaults are 1280x800 and 390x844. Findings use `rendered-horizontal-overflow` in the `rendered-layout` category. Include representative API pages explicitly when they should be covered.
- `renderedEnsureInstalled` auto-installs Playwright browsers before rendered checks (defaults to `true` in CLI/pipeline when `rendered` is enabled).
- `scopeFromBuildUpdated`: when enabled, and `include` is not set, limits the audit to the HTML files updated by the most recent `build` step (when `siteRoot` matches build `out`). In `powerforge-web pipeline --fast` this is enabled by default; set to `false` to force full-site audit even in fast mode.
- `checkAgentContentSecurity` scans the final machine-facing artifacts rather than source templates. It detects invisible Unicode controls, high-confidence agent instruction overrides, remote-script execution patterns, and package installation commands.
- `agentContentFiles` defaults to `llms.txt`, `llms-full.txt`, and `llms.json`. Every configured file must exist, remain within `siteRoot`, be valid UTF-8, and stay below `agentMaxArtifactBytes`.
- `agentPublicationCatalog` supplies owner-scoped NuGet and PowerShell Gallery evidence. When `agentNuGetOwner` or `agentPowerShellGalleryOwner` is set, all extracted packages from that ecosystem require a three-part exact version and an owner/catalog match by default; PowerShell Gallery modules must also carry matching per-module `Owners` evidence rather than author metadata alone.
- `agentRequireOwnerVerification` accepts `ecosystem:pattern` selectors. `agentRegistryVerifiedPackages` accepts exact or wildcard third-party exceptions that may use public-registry verification instead of owner verification.
- `agentVerifyPackages` defaults to `true`. Supported public registries are NuGet, PowerShell Gallery, npm, PyPI, crates.io, RubyGems, and Packagist. Constraints and tags verify package existence; exact pins verify the requested version.
- Node `install`, `add`, and `update` commands must be isolated from a project dependency graph. Global npm/pnpm/Bun installs are supported; npm lockfile-only resolution is supported when both `--ignore-scripts` and `--package-lock-only` are present. Other local Node installs fail closed because an existing manifest can add dependencies and lifecycle scripts that are not visible on the command line.
- `agentVerifyExternalHosts` is optional and defaults to `false`. When enabled, `agentTrustedDomains` excludes owned or intentional dependencies from resolution and selected dangling-service checks.
- Network work is fail-closed and bounded: `agentMaxPackageReferences` defaults to 100, and `agentMaxExternalHosts` limits both unique hostnames and unique origins (scheme, host, and port) to 100 by default. `agentMaxRegistryResponseBytes` defaults to 2 MiB of decompressed content, and `agentMaxNetworkDurationSeconds` defaults to 120 seconds for the complete scan. Security-enabled audit steps are intentionally not served from pipeline cache because catalog freshness and registry/DNS evidence must be reevaluated.
- Scanner findings use audit category `agent-content`, flow into baseline/SARIF output, and never cause PowerForge to install a package or execute a discovered command.
CLI note:
- Use `--rendered-no-install` to skip auto-install (for CI environments with preinstalled browsers).

Recommended `mediaProfiles` file (copy/paste starter):
```json
[
  {
    "match": "api/**",
    "ignore": true
  },
  {
    "match": "docs/**",
    "requireIframeLazy": true,
    "requireIframeTitle": true,
    "requireIframeReferrerPolicy": true,
    "requireImageLoadingHint": true,
    "requireImageDecodingHint": true,
    "requireImageDimensions": true,
    "requireImageSrcSetSizes": true,
    "maxEagerImages": 1
  },
  {
    "match": "showcase/**",
    "allowYoutubeStandardHost": true,
    "requireImageLoadingHint": true,
    "requireImageDecodingHint": true,
    "requireImageDimensions": true,
    "requireImageSrcSetSizes": true,
    "maxEagerImages": 3
  }
]
```

Reference this file from your pipeline step:
```json
{
  "task": "audit",
  "siteRoot": "./_site",
  "mediaProfiles": "./config/media-profiles.json"
}
```

`doctor` supports the same option:
```json
{
  "task": "doctor",
  "config": "./site.json",
  "mediaProfiles": "./config/media-profiles.json"
}
```

Sample file in this repo:
- `Samples/PowerForge.Web.Sample/config/media-profiles.json`

#### seo-doctor
Runs editorial + technical SEO heuristics over generated HTML.
```json
{
  "task": "seo-doctor",
  "siteRoot": "./_site",
  "referenceSiteRoots": ["../LocalizedSite/_site"],
  "checkTitleLength": true,
  "checkDescriptionLength": true,
  "checkH1": true,
  "checkImageAlt": true,
  "checkEmptyImageAlt": false,
  "checkSourceMarkdownImageAlt": false,
  "contentRoot": "./content",
  "checkDuplicateTitles": true,
  "checkOrphanPages": true,
  "checkFocusKeyphrase": false,
  "checkContentLeaks": true,
  "baseline": "./.powerforge/seo-baseline.json",
  "baselineGenerate": true,
  "reportPath": "./_reports/seo-doctor.json",
  "summaryPath": "./_reports/seo-doctor.md",
  "backlogSummaryPath": "./_reports/seo-backlog-summary.json",
  "pageMetricsPath": "./_reports/seo-page-metrics.csv",
  "issuesCsvPath": "./_reports/seo-issues.csv",
  "sourceMarkdownPath": "./_reports/seo-source-empty-alt.csv"
}
```
Notes:
- SEO doctor checks include:
  - title/meta-description length heuristics
  - missing/multiple visible `h1`
  - images missing `alt` attribute
  - optional explicit empty `alt=""` review issues
  - optional source Markdown `![](...)` empty-alt backlog scan
  - duplicate title intent across pages
  - orphan page candidates (zero inbound links from scanned pages)
  - optional focus-keyphrase checks via page meta tags
  - canonical checks (duplicate/absolute URL + optional required canonical)
  - canonical alias hygiene (`*.html` pages that duplicate `/<slug>/index.html` must include `robots noindex`)
  - hreflang checks (duplicate/invalid/absolute URL + optional required `x-default`)
  - optional cross-site canonical / hreflang target validation via `referenceSiteRoots`
  - JSON-LD checks (invalid payload shape/JSON + missing `@context` or `@type`)
  - rendered content leak checks for visible front matter, raw HTML dumps, or obvious Markdown syntax
- `includeNoIndexPages` defaults to `false`, so `robots noindex` pages are skipped by default.
- `checkContentLeaks` defaults to `true` and should stay enabled in CI to catch broken localized pages before deploy.
- `applyGeneratedApiReferenceSeoProfile` defaults to `true`. Generated PowerForge API reference pages keep structural SEO checks, but generic editorial title/description length and required missing-hreflang warnings are relaxed because API symbol pages follow reference-page semantics.
- Requirement flags are opt-in (default `false`): `requireCanonical`, `requireHreflang`, `requireHreflangXDefault`, `requireStructuredData`.
- Baselines follow the same CI pattern as audit:
  - `baselineGenerate` / `baselineUpdate`
  - `failOnNewIssues` (alias `failOnNew`)
  - `failOnWarnings`, `maxErrors`, `maxWarnings`
- `reportPath` writes full JSON; `summaryPath` writes markdown summary.
- Backlog artifact paths are optional: `backlogSummaryPath`, `pageMetricsPath`, `issuesCsvPath`, and `sourceMarkdownPath` emit site-maintenance reports without a site-local PowerShell scanner.
- `scopeFromBuildUpdated` supports incremental runs in `--fast` mode when a preceding build step updated HTML files.

#### dotnet-build
Runs `dotnet build`.
```json
{
  "task": "dotnet-build",
  "project": "./src/MySite/MySite.csproj",
  "configuration": "Release",
  "framework": "net9.0",
  "noRestore": true,
  "skipIfProjectMissing": true
}
```

#### dotnet-publish
Runs `dotnet publish` and (optionally) applies Blazor fixes.
```json
{
  "task": "dotnet-publish",
  "project": "./src/MySite/MySite.csproj",
  "out": "./Artifacts/publish",
  "configuration": "Release",
  "framework": "net9.0",
  "selfContained": false,
  "noBuild": true,
  "noRestore": true,
  "baseHref": "/",
  "defineConstants": "DOCS_BUILD",
  "blazorFixes": true,
  "skipIfProjectMissing": true
}
```

Notes:
- Blazor publish fixes are enabled by default.
  - Local stylesheet links in the published `index.html` reference copies named by their content hash. A changed scoped CSS entry point requests a fresh copy and imports the current component bundle after an upgrade. Stable Blazor bootstrap references use the same scheme.
  - Existing query parameters and fragments are preserved. Remote, root-relative and missing stylesheet links are left unchanged; stylesheet and SDK JavaScript bytes are preserved.
  - Compressed representations, SDK endpoint response metadata and service-worker asset hashes/request keys are synchronized with the final output. The service-worker cache version changes with its final assets.
  - Disable via `blazorFixes: false` (alias: `blazor-fixes: false`) or `noBlazorFixes: true` (alias: `no-blazor-fixes: true`).
- If you specify both `blazorFixes` and `noBlazorFixes`, they must be logically consistent; conflicting values fail the step.
- `defineConstants` maps to `-p:DefineConstants=...` for multi-variant Blazor publishes.
- `skipIfProjectMissing` (`skipIfMissingProject`, `skip-if-project-missing`) makes the step succeed with a skip message when the project path is absent (useful for worktree-only/partial checkouts).

#### hook
Runs a named hook command with deterministic pipeline context and optional output capture.
```json
{
  "task": "hook",
  "event": "pre-build",
  "command": "dotnet",
  "args": "--version",
  "contextPath": "./_reports/hooks/pre-build.json",
  "stdoutPath": "./_reports/hooks/pre-build.stdout.log",
  "stderrPath": "./_reports/hooks/pre-build.stderr.log",
  "env": {
    "PF_HOOK_PROFILE": "docs"
  }
}
```

Notes:
- `event` (aliases: `hook`, `name`) and `command` (aliases: `cmd`, `file`) are required.
- Security: `hook` runs external processes from pipeline config. Treat hook-enabled pipeline files as trusted code only.
- Arguments work the same as `exec` (`args`/`arguments` or `argsList`/`argumentsList`).
- `contextPath` writes a JSON payload with hook metadata (`event`, `mode`, step label/id, directories, UTC timestamp).
- Built-in environment variables are injected automatically:
  - `POWERFORGE_HOOK_EVENT`
  - `POWERFORGE_HOOK_LABEL`
  - `POWERFORGE_HOOK_MODE`
  - `POWERFORGE_HOOK_WORKDIR`
  - `POWERFORGE_HOOK_BASEDIR`
  - `POWERFORGE_HOOK_CONTEXT` (when `contextPath` is set)
- `env` (`environment`) adds or overrides environment variables for the hook process.
- `stdoutPath` / `stderrPath` persist captured process streams for CI diagnostics.
- `allowFailure` (`continueOnError`) keeps the pipeline green when the hook exits non-zero.
- `hook` steps are intentionally not cacheable (external side effects/plugins).

#### html-transform
Runs an external transform command for each HTML file under `siteRoot` with include/exclude filtering.
```json
{
  "task": "html-transform",
  "siteRoot": "./_site",
  "include": ["docs/**", "index.html"],
  "exclude": ["docs/drafts/**"],
  "command": "my-transform",
  "argsList": ["--input", "{file}", "--mode", "docs"],
  "writeMode": "inplace",
  "reportPath": "./_reports/html-transform.json"
}
```

Filter-style mode (command writes transformed HTML to stdout):
```json
{
  "task": "html-transform",
  "siteRoot": "./_site",
  "command": "my-html-filter",
  "args": "--file {file}",
  "writeMode": "stdout",
  "requireOutput": true
}
```

Notes:
- `siteRoot` (`site-root`) and `command` (`cmd`, `file`) are required.
- `include` / `exclude` support array or comma-separated string globs relative to `siteRoot`.
- `extensions` defaults to `.html,.htm`.
- `writeMode`:
  - `inplace` (default): command updates files directly.
  - `stdout`: engine replaces file content with captured stdout.
- Token expansion in `args` / `argsList` / `env` values:
  - `{file}` absolute file path
  - `{relative}` relative path from `siteRoot`
  - `{siteRoot}` absolute site root
  - `{index}` zero-based file index
- Built-in per-file environment variables:
  - `POWERFORGE_TRANSFORM_FILE`
  - `POWERFORGE_TRANSFORM_RELATIVE`
  - `POWERFORGE_TRANSFORM_SITE_ROOT`
  - `POWERFORGE_TRANSFORM_INDEX`
- `stdin: true` pipes original file content to process stdin.
- `allowFailure` (`continueOnError`) continues processing and reports allowed failures.
- `reportPath` emits JSON with processed/changed/failed counts and per-file outcomes.
- `html-transform` steps are intentionally not cacheable (external side effects/plugins).

#### data-transform
Runs a single data transform command with explicit input/output paths.
```json
{
  "task": "data-transform",
  "input": "./_temp/data/source.json",
  "out": "./_temp/data/transformed.json",
  "command": "my-data-filter",
  "argsList": ["--input", "{input}", "--output", "{output}"],
  "inputMode": "file",
  "writeMode": "passthrough",
  "reportPath": "./_reports/data-transform.json"
}
```

Filter-style mode (input through stdin, transformed data from stdout):
```json
{
  "task": "data-transform",
  "input": "./_temp/data/source.json",
  "out": "./_temp/data/transformed.json",
  "command": "my-json-filter",
  "args": "--pretty",
  "inputMode": "stdin",
  "writeMode": "stdout"
}
```

Notes:
- Required:
  - input: `input` (`inputPath`, `source`, etc.)
  - output: `out` (`output`, `outputPath`, `destination`, etc.)
  - command: `command` (`cmd`, `file`)
- `inputMode` (`input-mode`, `transformMode`, `transform-mode`):
  - `stdin` (default): input file content is piped to process stdin.
  - `file`: process reads input path directly.
- `writeMode`:
  - `stdout` (default): process stdout becomes output file content.
  - `passthrough`: process is expected to write output file itself.
- Token expansion in args/env values:
  - `{input}`
  - `{output}`
  - `{baseDir}`
- Built-in environment variables:
  - `POWERFORGE_DATA_INPUT`
  - `POWERFORGE_DATA_OUTPUT`
  - `POWERFORGE_DATA_BASEDIR`
  - `POWERFORGE_DATA_MODE`
  - `POWERFORGE_DATA_WRITE_MODE`
- `allowFailure` (`continueOnError`) keeps pipeline green on non-zero exit and reports as allowed failure.
- `reportPath` writes a JSON result summary (exit code, changed flag, mode/writeMode, timestamp).
- `data-transform` steps are intentionally not cacheable (external side effects/plugins).

#### model-transform
Runs built-in typed JSON model operations without external tools.
```json
{
  "task": "model-transform",
  "input": "./_temp/data/source.json",
  "out": "./_temp/data/transformed.json",
  "operations": [
    { "op": "set", "path": "site.name", "value": "PowerForge" },
    { "op": "replace", "path": "site.name", "value": "PowerForge.Web" },
    { "op": "insert", "path": "items", "index": 0, "value": { "id": 0 } },
    { "op": "copy", "from": "site.name", "path": "site.displayName" },
    { "op": "move", "from": "legacy.items", "path": "items" },
    { "op": "append", "path": "items", "value": { "id": 3 } },
    { "op": "merge", "path": "site", "value": { "environment": "ci" } },
    { "op": "remove", "path": "draft" }
  ],
  "strict": true,
  "pretty": true,
  "reportPath": "./_reports/model-transform.json"
}
```

Notes:
- Required:
  - input: `input` (`inputPath`, `source`, etc.)
  - output: `out` (`output`, `outputPath`, `destination`, etc.)
  - operations: `operations` (`ops`, `transforms`)
- Supported operations:
  - `set`: set/replace value at path
  - `replace`: replace value at existing path (fails when target is missing)
  - `insert`: insert value into array at `index`
  - `remove`: remove property/array item at path
  - `append`: append value to array at path
  - `merge`: shallow-merge object properties at path
  - `copy`: copy value from `from` path to `path`
  - `move`: move value from `from` path to `path`
- Path syntax:
  - dot notation: `site.name`
  - array index: `items[0]`
  - wildcard selector: `items[*].title` (and `*` for object keys)
  - recursive selector: `**.enabled` (matches property at any depth)
  - quoted property keys: `meta['x.y']`, `meta[\"z[0]\"]` (for keys containing dots/brackets/spaces)
  - root: `$`
- Wildcard transfer behavior (`copy`/`move`):
  - wildcard source + wildcard target: values are paired in deterministic order
  - single source + wildcard target: source value is applied to all targets
  - wildcard source + single target: requires exactly one source match
- Optional target guards (per operation):
  - `minTargets` / `maxTargets` / `exactTargets` enforce matched target count
  - `exactTargets` cannot be combined with `minTargets`/`maxTargets`
- Optional conditional guard (per operation):
  - `when` (`where`) object can filter targets before applying operation
  - supported keys: `exists` (`present`), `type` (`kind`), `equals` (`eq`), `notEquals` (`not-equals`, `neq`)
  - supports path-based operations (`set`, `replace`, `insert`, `remove`, `append`, `merge`) and destination filtering for `copy`/`move`
  - for wildcard `copy`/`move` source-to-destination pairing, filtered destination count must still match source wildcard count
  - for `copy`/`move`, source filtering is also supported via `fromWhen`/`sourceWhen` (same condition keys)
- Operation aliases:
  - op: `op` or `type`
  - path: `path` or `target`
  - insert index: `index` or `at`
  - source path (copy/move): `from` or `source`
  - target guards: `minTargets`/`min-targets`, `maxTargets`/`max-targets`, `exactTargets`/`exact-targets`
  - condition object: `when` or `where`
  - source condition object (copy/move): `fromWhen`, `sourceWhen`, `fromWhere`, `sourceWhere` (plus kebab-case aliases)
  - value: `value` / `with` / `item` (depending on operation)
- `strict` defaults to `true`:
  - when `true`, invalid paths/types fail the step
  - when `false`, operation-level errors are recorded in report and execution continues
- `pretty` defaults to `true`; `validateJson` defaults to `true`.
- `reportPath` writes operation outcomes and summary counts (including `TargetsApplied` per operation).

#### exec
Runs an external command from the pipeline (extensibility hook for custom generators/tools).
```json
{
  "task": "exec",
  "command": "dotnet",
  "args": "--version",
  "workingDirectory": ".",
  "timeoutSeconds": 120
}
```

Notes:
- `command` (aliases: `cmd`, `file`) is required.
- Security: `exec` runs arbitrary external commands from pipeline config. Use only with trusted pipeline files.
- Pass arguments with `args`/`arguments` or `argsList`/`argumentsList`.
- `allowFailure` (`continueOnError`) keeps the pipeline green when the command exits non-zero.
- `exec` steps are intentionally not cacheable (they can have external side effects).

#### visual-story

Runs an optional trusted producer and stages a validated, self-contained visual-story bundle for websites, API docs, blog posts, and downloadable demos.

```json
{
  "task": "visual-story",
  "command": "pwsh",
  "argsList": ["-NoProfile", "-File", "./Examples/Build-ChartStory.ps1"],
  "manifest": "./.generated/chart-story/story.json",
  "out": "./static/stories/chart-five-lines",
  "maximumArtifactBytes": 26214400,
  "maximumTotalArtifactBytes": 104857600
}
```

The producer is optional: omit `command` to stage an already resolved bundle. Producer execution is a trusted build-time action only; shortcode and page rendering never execute showcased code. The manifest and output must remain inside the pipeline root. A bundle may contain at most 64 artifacts. Artifact paths must be bundle-relative without parent traversal; artifacts must use supported SVG/GIF/APNG/PNG/HTML/text formats, stay within both the per-artifact and aggregate byte limits, and include exactly one `completed` PNG. That file must use a `.png` extension, decode as PNG, and stay within the 100-megapixel safety limit. The completed artifact is the enforceable fallback that proves the story's promised outcome for reduced-motion, print, static, and constrained hosts. Producer failures cannot be ignored.

Use the staged story in any Markdown collection:

```text
{{< story manifest="static/stories/chart-five-lines/visual-story.json"
    base="/stories/chart-five-lines"
    transcript="collapsible" >}}
```

The shortcode renders script-free animated media, a reduced-motion completed PNG, accessible alt/caption text, an optional transcript disclosure, and direct downloads including GIF for Discord.

#### git-sync
Syncs a local working folder from a Git repository (public/private via token env), so pipeline inputs do not need to be pre-cloned.
```json
{
  "task": "git-sync",
  "repo": "ExampleOrg/ExampleDocs",
  "repoBaseUrl": "https://github.com",
  "authType": "ssh",
  "destination": "./_temp/src/ExampleDocs",
  "ref": "master",
  "tokenEnv": "GITHUB_TOKEN",
  "retry": 2,
  "retryDelayMs": 750,
  "lockMode": "update",
  "lockPath": "./.powerforge/git-sync-lock.json",
  "writeManifest": true,
  "manifestPath": "./_reports/git-sync.json",
  "clean": true,
  "depth": 1
}
```

Batch mode:
```json
{
  "task": "git-sync",
  "tokenEnv": "GITHUB_TOKEN",
  "repos": [
    {
      "repo": "ExampleOrg/ExampleDocs",
      "destination": "./_temp/src/ExampleDocs",
      "ref": "main"
    },
    {
      "repo": "ExampleOrg/ExampleApi",
      "destination": "./_temp/src/ExampleApi",
      "ref": "main",
      "submodules": true
    }
  ]
}
```

Notes:
- `repo` supports URL/path or `owner/name` shorthand (auto-expands to `https://github.com/<owner>/<name>.git`).
- `repoBaseUrl` (`repositoryBaseUrl`, `repoHost`) overrides shorthand expansion base (for example GitHub Enterprise, internal mirrors, or local filesystem mirrors), including nested paths like `group/subgroup/repo`.
- `destination` is required in single-repo mode.
- `repos`/`repositories` enables batch sync in one step (each item must define its own repo + destination).
- Optional `ref` can be a branch/tag/commit.
- `authType` supports `auto` (default), `token`, `ssh`, or `none`.
- For private repositories, set `tokenEnv` (defaults to `GITHUB_TOKEN`) in CI secrets.
- Inline `token` values are supported for compatibility but discouraged; pipeline runtime emits `[PFWEB.GITSYNC.SECURITY]` when detected.
- `authType: token` enforces credential presence and fails fast if `token`/`tokenEnv` is missing.
- `authType: ssh` disables HTTP auth headers and resolves shorthand repos to SSH-style remotes (for example `git@host:group/repo.git`).
- `retry` + `retryDelayMs` control retry attempts for transient git command failures.
- `lockMode`:
  - `off` (default): no lock file behavior.
  - `update`: writes/refreshes commit lock entries.
  - `verify`: requires lock file entries and fails when resolved commits differ from locked commits.
- `lockPath` (`lock`) sets the lock file path. Defaults to `.powerforge/git-sync-lock.json` when `lockMode` is `verify`/`update`.
- `sparseCheckout` (array) or `sparsePaths` (comma-separated) can reduce checkout size.
- `submodules: true` initializes submodules; add `submodulesRecursive` and `submoduleDepth` for large mono-repo trees.
- `writeManifest` + `manifestPath` can emit a JSON file with resolved refs and destinations for downstream automation.
- `git-sync` steps are intentionally not cacheable (remote state can change without pipeline spec changes).

#### sources-sync
Synchronizes `SiteSpec.Sources` from `site.json` using the same implementation as `git-sync`.
This is a convenience wrapper that lets you declare repos once (in `site.json`) and reuse them in both local builds and CI.

```json
{ "task": "sources-sync", "config": "./site.json", "lockMode": "update", "writeManifest": true }
```

Notes:
- Reads `Sources` from `site.json` and maps each entry to a `git-sync` repo item.
- Lock/manifest settings are passed through to the underlying `git-sync` implementation (`lockMode`, `lockPath`, `writeManifest`, `manifestPath`).
- Optional `projects` / `sourceSlugs` filters the `Sources` list by slug for project-scoped source hydration. Filters are allowed with `lockMode: verify` or `off`; filtered `lockMode: update` is rejected so a partial lock update cannot drop unrelated source entries.
- Recommended workflow:
  - In CI: use `lockMode: verify` with a committed lock file.
  - In dev: use `lockMode: update` to refresh locks when you intentionally bump refs.

#### links-generate-legacy-amp
Generates legacy WordPress AMP continuity redirects as a CSV consumed by link validation/export and Apache redirect generation.

```json
{
  "task": "links-generate-legacy-amp",
  "sourceCsvPath": "./data/redirects/legacy-wordpress-generated.csv",
  "outputCsvPath": "./data/redirects/legacy-amp-generated.csv",
  "languageHosts": {
    "en": "example.com",
    "pl": "example.pl"
  },
  "summaryPath": "./Build/generate-legacy-amp-redirects-last-run.json"
}
```

Notes:
- This preserves WordPress-era `/<slug>/amp/` URLs after static migration.
- Query-style legacy URLs and rows already ending in `/amp/` are skipped.
- `languageHosts` maps language codes to the host used for relative CSV rows. The map must include the `defaultLanguage` host (`en` by default).
- `defaultEnglishHost` and `defaultPolishHost` remain supported as compatibility aliases for older pipelines, but reusable pipelines should prefer `languageHosts`.
- Relative targets can be host-rooted for split-domain deployments. For example, a Polish target beginning with `/pl/` is rooted at the host supplied for `pl`.
- Apache redirect export fails fast when a generated target contains characters that must be URL-encoded before use in a `RewriteRule` substitution. URL-encode non-ASCII characters, spaces, and other unsafe target characters before exporting Apache rules.

#### links-compare-sitemaps
Compares one or more legacy sitemaps with a newly generated sitemap and emits reusable redirect/review artifacts for static-site migrations.

```json
{
  "task": "links-compare-sitemaps",
  "legacySitemaps": ["./data/migration/legacy-sitemap.xml"],
  "newSitemap": "./_site/sitemap.xml",
  "newSiteRoot": "./_site",
  "out": "./Build/link-reports/sitemap-migration.json",
  "redirectCsv": "./data/redirects/legacy-wordpress-generated.csv",
  "reviewCsv": "./Build/link-reports/sitemap-migration-review.csv",
  "includeSyntheticAmpRedirects": true
}
```

Notes:
- The task uses the native `WebSitemapMigrationAnalyzer`, so migration heuristics are available to the CLI, pipeline, and tests rather than only a project-local `.ps1`.
- `legacySitemaps`/`newSitemap` accept local files or HTTP(S) URLs; XML is loaded with DTD processing disabled.
- Remote sitemap fetches use `timeoutSeconds`, `maxSitemapDepth` (default `8`, valid range `0`-`64`), a bounded redirect count, and a response-size cap.
- Redirect CSV columns are `legacy_url,target_url,status,match_kind,notes`, matching the link-service import/export workflow.
- Review CSV rows are for missing or ambiguous legacy URLs that should not be promoted automatically.

#### project-catalog
Normalizes and validates `data/projects/catalog.json`, merges project manifests from tracked source repositories, and generates project pages. It can also generate separate product pages.

```json
{
  "task": "project-catalog",
  "catalog": "./data/projects/catalog.json",
  "sourcesRoot": "./projects-sources",
  "contentRoot": "./content/projects",
  "productContentRoot": "./content/products",
  "productRoute": "/products/",
  "publishPath": "./static/data/projects/catalog.json",
  "validate": true,
  "failOnWarnings": true
}
```

Projects and products have different jobs:

- A **project page** (`/projects/<slug>/`) is the technical hub. It links to the source, docs, API, examples, and changelog.
- A **product page** (`/products/<slug>/`) presents the product to customers: what it is, where to get it, and screenshots. It links back to the project page.

Notes:

- Without `productContentRoot`, product entries (`kind: "product"`) keep their product presentation on the project page, as before.
- A validation-only step that rewrites the catalog (`generatePages: false`) should set `productRoute` to the same value as the main step. Otherwise it clears `product.path` before a later build reads the catalog. When `generatePages` is true, `productRoute` has no effect without `productContentRoot`.
- With `productContentRoot`, every product gets `<productContentRoot>/<slug>.md` with `meta.product_page: true` and the full `meta.product_presentation` front matter.
  - The normalized catalog stores the route in `product.path`. It defaults to `<productRoute><slug>/`, and an explicit `product.path` overrides it.
  - It also stores `product.projectPath`: the project page route, or nothing when the product has only a product page. Themes use it to choose where a product card links. The catalog recomputes it on every run, so don't set it by hand.
  - The project page keeps the project layout, drops the product presentation, and gains `meta.project_product_path`.
  - `/products/...` and `/apps/...` aliases move to the product page. All other aliases stay on the project page.
  - Generated product pages whose product was removed are deleted. Hand-written files (not marked `meta.generated_by`) are never overwritten unless `forceOverwriteExisting` is set.
- **Private products.** A product has a project page when it has a public repository (`githubRepo` or `links.source`) or a docs, API, or examples surface. Set `product.projectPage` to override this. A product without a project page (for example a closed-source app) gets no `/projects/<slug>/` page and no section pages. Its old project route becomes an alias of the product page, so existing links redirect there.
- **Distribution channels.** `product.channels` lists where people can get the product. Themes render these as store badges and install commands.

  ```json
  "channels": [
    { "kind": "microsoftStore", "url": "https://apps.microsoft.com/detail/...", "platforms": ["Windows"] },
    { "kind": "winget", "status": "coming-soon", "command": "winget install Vendor.App" },
    { "kind": "macAppStore", "status": "coming-soon" }
  ]
  ```

  - Known kinds:
    - stores: `microsoftStore`, `appStore`, `macAppStore`, `googlePlay`
    - package managers: `winget`, `homebrew`, `chocolatey`, `scoop`, `nuget`, `powershellGallery`, `npm`, `docker`
    - other: `githubReleases`, `download`, `web`

    Kind names are not case-sensitive.
  - `status` is `available` (the default), `beta`, or `coming-soon`.
  - `label` defaults to the store's display name.
  - A channel needs a `url` or a `command` unless it is `coming-soon`. A URL must be HTTPS or root-relative.
  - `meta.software.download_url` (used in `SoftwareApplication` structured data) comes from the first available store or download channel, falling back to `links.appStore` and `links.downloads`.
- **Clearing links from a manifest.** Manifest links merge into the catalog. To remove a link the project no longer has, set it to `null` or `""` in `project-manifest.json`. For example, `"website": null` removes `links.website` and clears `externalUrl`. Without this, an old URL would stay in the catalog forever.

#### project-docs-sync
Synchronizes project documentation, curated public examples, and optionally API artifacts from source repositories listed in your project catalog.

```json
{
  "task": "project-docs-sync",
  "catalog": "./data/projects/catalog.json",
  "projects": ["project-a", "project-b"],
  "sourcesRoot": "./projects-sources",
  "contentRoot": "./content/docs",
  "sourceDocsPaths": ["Website/content/docs", "Docs"],
  "syncApi": true,
  "apiRoot": "./data/apidocs",
  "sourceApiPaths": ["Website/data/apidocs", "data/apidocs"],
  "syncExamples": true,
  "examplesRoot": "./content/project-examples",
  "examplesSectionFolder": "examples",
  "cleanExamplesTarget": true,
  "sourceExamplesPaths": ["Website/content/examples", "content/examples"],
  "generateToc": true,
  "summaryPath": "./Build/sync-project-docs-last-run.json"
}
```

Notes:
- Uses `catalog.projects[].surfaces` to decide what to sync:
  - docs: `surfaces.docs`
  - api: `surfaces.apiDotNet` or `surfaces.apiPowerShell` (when `syncApi: true`)
  - examples: `surfaces.examples` (when `syncExamples: true`)
- Optional `projects` / `projectSlugs` limits the sync to specific catalog slugs, which is useful for project-only refresh jobs.
- Optional `linkMappings` adapts Markdown navigation URLs when imported guides live at different routes on the consuming site. Configure mappings per project; each source and target prefix must start and end with `/`. The longest matching prefix wins, and query strings and fragments keep their meaning. Markdown links, navigation targets wrapping images, and used reference definitions are mapped in docs and curated `.md` or `.markdown` examples; code samples, external URLs and other projects remain unchanged. Image-only destinations are preserved; a reference definition shared by a link and an image follows the link mapping. Destinations with encoded prefixes are safely re-escaped after mapping. For example:

  ```json
  "linkMappings": {
    "pswriteoffice": {
      "/docs/pswriteoffice/": "/projects/pswriteoffice/docs/",
      "/api/powershell/": "/projects/pswriteoffice/api/"
    }
  }
  ```

- Supports path candidates:
  - docs: `sourceDocsPaths` (array) or `sourceDocsPath` (string)
  - api: `sourceApiPaths` (array) or `sourceApiPath` (string)
  - examples: `sourceExamplesPaths` (array) or `sourceExamplesPath` (string)
- Path candidates are checked in order for each project (`<sourcesRoot>/<slug>/<candidate>`).
- Public project examples default to curated folders (`Website/content/examples`, then `content/examples`). Raw repo `Examples/` folders are not a default public examples source; include `"Examples"` in `sourceExamplesPaths` only when that repo is tidy and explicitly approved for public ingestion.
- `cleanTarget` clears docs target folder before copy.
- `cleanApiTarget` clears API target folder before copy (defaults to `cleanTarget`).
- `cleanExamplesTarget` clears each project examples target before copy (defaults to `cleanTarget`). Use it for generated curated-example surfaces so removed examples do not remain in `content/project-examples`.
- `failOnMissingSource`, `failOnMissingApiSource`, and `failOnMissingExamplesSource` allow strict CI enforcement.
- Writes machine-readable summary JSON with synced/skipped counts and missing source paths.

#### docs-import
Publishes selected guides of a repository as a documentation set with its own grouped menu. Use it when a library keeps
its guides in its repository and the site should show the user guides, in a chosen order, without copying them into the
site's repository. `project-docs-sync` copies whole folders for every project of a catalog; `docs-import` publishes a list.

```json
[
  { "task": "sources-sync", "id": "fetch-docs", "config": "./site.json" },
  { "task": "docs-import", "id": "import-docs", "dependsOn": "fetch-docs", "config": "./site.json", "manifests": "./libraries/*/docs.json" }
]
```

The repository, its ref and the local folder come from `Sources` in `site.json`. Pin `Ref` to a release tag so the guides
describe the released version:

```json
"Sources": [
  { "Slug": "exampleproduct", "Repo": "ExampleOrg/ExampleProduct", "Ref": "v2.1.0", "Destination": "./_temp/docs/exampleproduct", "Depth": 1 }
]
```

The manifest names the guides:

```json
{
  "id": "exampleproduct",
  "source": "exampleproduct",
  "folder": "Docs",
  "title": "ExampleProduct documentation",
  "description": "Guides for ExampleProduct.",
  "exclude": ["Roadmap.md"],
  "links": { "Module/Docs/*.md": "/api/powershell/exampleproduct/{name}/" },
  "groups": [
    {
      "title": "Start here",
      "pages": [
        { "file": "First-Run.md" },
        { "file": "Feature-Guide.md", "menuTitle": "All features", "split": true }
      ]
    }
  ]
}
```

Notes:
- Each guide becomes `<contentRoot>/<id>/<slug>.md`. The first heading becomes the page title, and the first sentence the description, unless the manifest sets `title` or `description`. `slug` defaults to the file name.
- `split: true` publishes each second-level section on its own page under the guide, with its headings moved up one level, and keeps a first page that lists the sections. Links to a section's heading lead to its new page.
- Relative links between published guides become site addresses, and heading anchors become the anchors the site renders. Links to anything else in the repository go to its web address at the same ref. `links` maps files that have another page on the site.
- Images are copied to `<assetsRoot>/<id>` and their addresses rewritten. Code samples and links in them stay as written.
- `<menuRoot>/<id>.json` receives the grouped menu for theme templates (`data.docs-sets` in the example defaults). Pages carry `meta.docs_set`, `meta.source_url` and, for generated lists, `meta.docs_list`. They are hidden from the collection's automatic menu, except the set's first page.
- The content and asset folders belong to the task and are replaced on every run, with everything in them. It refuses a folder that has files and that no earlier run created. Add them and the menu file to `.gitignore`.
- Every page gives the search index its headings, commands and names, then its other words, each once. A very long page is cut at the index limit; `split` keeps all of it findable.
- A listed guide that is missing fails the step. A guide that is neither listed nor in `exclude`, or a link to a heading that doesn't exist, is reported in the step's message.

#### overlay
Copies a static overlay directory into another (useful for Blazor outputs).
```json
{
  "task": "overlay",
  "source": "./Artifacts/playground/wwwroot",
  "destination": "./Artifacts/site/playground",
  "clean": true,
  "include": "**/*",
  "exclude": "**/*.map"
}
```

Notes:
- `include` and `exclude` are comma-separated patterns in pipeline JSON.
- Example: `"include": "**/*.html,**/*.css"`
- `clean: true` deletes the destination folder before copying (avoids stale files).

#### route-fallbacks
Materializes route-specific HTML fallback files from a stable template and JSON manifest. This is useful for SPA/Blazor route shells that need unique canonical/title/description metadata per output path without custom post-build scripts.
```json
{
  "task": "route-fallbacks",
  "siteRoot": "./_site",
  "template": "../App/wwwroot/index.html",
  "items": "./data/tool-route-meta.json",
  "destinationTemplate": "tools/{slug}/index.html",
  "rootOutput": "tools/index.html",
  "rootValues": {
    "__DD_PAGE_TITLE__": "Domain Detective Browser Tools",
    "__DD_META_DESCRIPTION__": "Browse DomainDetective browser tools.",
    "__DD_CANONICAL_URL__": "https://domaindetective.dev/tools/",
    "__DD_OG_TITLE__": "Domain Detective Browser Tools",
    "__DD_OG_DESCRIPTION__": "Browse DomainDetective browser tools.",
    "__DD_LOADING_TITLE__": "Preparing browser tools",
    "__DD_LOADING_TEXT__": "Loading the shared navigation, theme, and DNS analysis toolkit."
  },
  "replacements": {
    "__DD_PAGE_TITLE__": "{name} | Domain Detective Tools",
    "__DD_META_DESCRIPTION__": "{description}",
    "__DD_CANONICAL_URL__": "https://domaindetective.dev/tools/{slug}/",
    "__DD_OG_TITLE__": "{name} | Domain Detective Tools",
    "__DD_OG_DESCRIPTION__": "{description}",
    "__DD_LOADING_TITLE__": "Preparing {name}",
    "__DD_LOADING_TEXT__": "Loading the {name} workspace."
  },
  "reportPath": "./_reports/route-fallbacks.json"
}
```

Notes:
- Task aliases: `routefallbacks`, `templated-routes`.
- Required inputs: `siteRoot`, `template`, `items`, `destinationTemplate`, and at least one per-route replacement token map.
- `items` may be either a JSON array or an object containing an array under `items`, `routes`, or `entries`.
- Use `itemsProperty` (`items-property`, `itemsKey`, `items-key`) when the array lives under a different property name.
- Replacement values can reference item properties with `{property}` placeholders.
- `rootOutput` is optional; when set, the engine writes one root fallback file using `rootValues` and the same template.
- `htmlEncode` defaults to `true` so route values are HTML-encoded before token replacement.
- Output paths are resolved under `siteRoot`; attempts to escape that root fail the step.
- The template must already contain every replacement token used by either `replacements` or `rootValues`.

#### hosting
Keeps only selected host redirect artifacts in the built site output (useful when one deployment target should not ship other host configs).
```json
{
  "task": "hosting",
  "siteRoot": "./_site",
  "targets": "apache,iis",
  "removeUnselected": true
}
```

Notes:
- Supported targets: `netlify`, `azure`, `vercel`, `apache`/`apache2`, `nginx`, `iis` (or `all`), plus the explicit `github-pages` target. `all` and the default retain the six server artifact targets.
- Reads/writes host artifact files under `siteRoot`:
  - `netlify` -> `_redirects`
  - `azure` -> `staticwebapp.config.json`
  - `vercel` -> `vercel.json`
  - `apache` -> `.htaccess`
  - `nginx` -> `nginx.redirects.conf`
  - `iis` -> `web.config`
- `removeUnselected` defaults to `true`.
- `strict: true` fails if selected target artifacts are missing.
- `site-root` is supported as an alias for `siteRoot`.

For GitHub Pages, run `hosting` **after API docs and all other page generators**:
```json
{ "task": "hosting", "siteRoot": "./_site", "target": "github-pages" }
```
This reads the build's `_powerforge/redirects.json` and writes HTML redirect pages for
exact `Redirects` from `site.json`, including moved API routes. The pages contain a
canonical link, immediate refresh, JavaScript navigation and a visible fallback link.
GitHub Pages serves these files with HTTP 200; they are not HTTP 301 responses.
JavaScript navigation preserves query strings when `PreserveQuery` is true and retains
the incoming fragment unless the destination supplies one. Refresh and the fallback
link use the configured destination without the incoming query or fragment.

Only root-relative ASCII HTML page source paths, exact matches and redirect statuses
301/302/307/308 are supported. Regex, wildcard and query-specific rules need a server
redirect target. Internal destinations must already exist; HTTPS destinations may be
external. All rules are validated before files are written. Existing content is never
replaced, except an identical generated redirect on a repeat run. Symlinked metadata,
source and destination paths are rejected. `dryRun` validates without writing.
Trailing-slash routes identify directories, including dotted versions such as
`/docs/v1.0/`, and map to their `index.html`. Explicit `.html` routes without a
trailing slash remain files.
Paths that require an existing or planned file to also act as a parent directory
are rejected before writing.
The static auditor recognizes generated static/API redirect pages and excludes only
their navigation checks. Canonical pages still require navigation; redirect link,
asset and other audit checks remain enabled according to the audit configuration.
Case-distinct source URLs require a case-sensitive output directory. The existing
filesystem helpers check each route directory, including Windows per-directory flags
and Linux builds on case-insensitive mounted volumes. Ambiguous case aliases are
rejected when directory semantics cannot be established without writing probe files.
For incremental builds, an identical export may be repeated without rewriting matching
files. Status-only changes do not alter the HTML. A clean site build is needed when
changes would overwrite existing redirect HTML or leave stale generated redirects.
The exporter also rejects destinations that are generated redirects. It never prunes site
content. Use the build step's `clean: true` before all page and API generators.
Interrupted writes leave reserved `.redirect-*.tmp` files; the exporter stops before
writing until a clean build removes them. Use a separate `siteRoot` for each concurrent
pipeline. If another process creates a destination after validation, export fails
without replacing that file.

#### cloudflare
Purges Cloudflare cache or verifies `cf-cache-status` on selected URLs.

```json
{
  "task": "cloudflare",
  "operation": "purge",
  "zoneId": "YOUR_ZONE_ID",
  "tokenEnv": "CLOUDFLARE_API_TOKEN",
  "baseUrl": "https://example.com",
  "paths": "/,/docs/,/api/,/blog/"
}
```

Verify mode (good for post-deploy smoke checks):

```json
{
  "task": "cloudflare",
  "operation": "verify",
  "baseUrl": "https://example.com",
  "paths": "/,/docs/,/api/,/blog/",
  "allowStatuses": "HIT,REVALIDATED,EXPIRED,STALE",
  "warmupRequests": 1,
  "timeoutMs": 15000,
  "reportPath": "./_reports/cloudflare-cache.json",
  "summaryPath": "./_reports/cloudflare-cache.md"
}
```

Site-profile mode (auto route discovery from `site.json`):

```json
{
  "task": "cloudflare",
  "operation": "verify",
  "siteConfig": "./site.json"
}
```

Notes:
- `operation` (`action`) supports `purge` (default) and `verify`.
- `purge` requires `zoneId` (`zone-id`) plus `token` or `tokenEnv` (defaults to `CLOUDFLARE_API_TOKEN`).
- `verify` does not require zone/token and fails the step when a URL returns a non-allowed cache status.
- `paths` are combined with `baseUrl`; `urls` accepts full URLs directly.
- `reportPath`/`summaryPath` (verify mode) write JSON + Markdown artifacts for CI diagnostics.
- When `siteConfig` is provided and no explicit `paths`/`urls` are passed:
  - `verify` uses route-derived verify paths.
  - `purge` uses verify paths plus purge-only artifacts (`/404.html`, `llms` files).
- `cloudflare` steps are intentionally not cacheable (external side effects).

#### engine-lock
Reads/verifies/updates `.powerforge/engine-lock.json` from pipeline runs.

Verify drift (default operation):
```json
{
  "task": "engine-lock",
  "path": "./.powerforge/engine-lock.json",
  "expectedRepository": "EvotecIT/PSPublishModule",
  "expectedRef": "ab58992450def6b736a2ea87e6a492400250959f",
  "failOnDrift": true,
  "requireImmutableRef": true
}
```

Update pin:
```json
{
  "task": "engine-lock",
  "operation": "update",
  "path": "./.powerforge/engine-lock.json",
  "repository": "EvotecIT/PSPublishModule",
  "ref": "0123456789abcdef0123456789abcdef01234567",
  "channel": "candidate",
  "reportPath": "./_reports/engine-lock.json",
  "summaryPath": "./_reports/engine-lock.md"
}
```

Notes:
- Task aliases: `engine-lock` and `enginelock`.
- Operations:
  - `verify` (default): fail on drift unless `failOnDrift:false`
  - `show`: read and report current lock
  - `update`: write/refresh lock file values
- `useEnv:true` can pull expected values from env (`POWERFORGE_REPOSITORY`, `POWERFORGE_REF`, `POWERFORGE_CHANNEL`) or custom env names via `repositoryEnv`/`refEnv`/`channelEnv`.
- `requireImmutableRef:true` (aliases: `require-immutable-ref`, `requireSha`, `require-sha`) enforces commit SHA refs (40/64 hex), recommended for CI.
- `continueOnError:true` keeps pipeline green if this step fails (useful for canary diagnostics).
- JSON/summary artifacts include `immutableRef` so CI logs can quickly spot branch/tag pins.
- `engine-lock` steps are intentionally not cacheable.

#### github-artifacts-prune
Prunes GitHub Actions artifacts to control repository storage quota.  
Safe by default: `dryRun` is `true` unless you set `apply:true`.

```json
{
  "task": "github-artifacts-prune",
  "repo": "ExampleOrg/ExampleDocs",
  "tokenEnv": "GITHUB_TOKEN",
  "name": "test-results*,coverage*,github-pages",
  "keep": 5,
  "maxAgeDays": 7,
  "maxDelete": 200,
  "dryRun": true,
  "reportPath": "./_reports/github-artifacts.json",
  "summaryPath": "./_reports/github-artifacts.md"
}
```

Apply mode:
```json
{
  "task": "github-artifacts-prune",
  "repo": "ExampleOrg/ExampleDocs",
  "tokenEnv": "GITHUB_TOKEN",
  "name": "test-results*,coverage*,github-pages",
  "keep": 5,
  "maxAgeDays": 7,
  "maxDelete": 200,
  "apply": true,
  "failOnDeleteError": true
}
```

Notes:
- Task aliases: `github-artifacts-prune` and `github-artifacts`.
- Repo/token resolution:
  - `repo`/`repository`, fallback env `repoEnv` (default `GITHUB_REPOSITORY`).
  - `token`, fallback env `tokenEnv` (default `GITHUB_TOKEN`).
- Optional mode:
  - `optional:true` skips green when required repo/token values are missing.
  - `optionalToken:true` / `skipIfMissingToken:true` skips green only for missing token.
  - `optionalRepository:true` / `skipIfMissingRepository:true` skips green only for missing repository.
- Pattern options:
  - include: `name`/`names`/`include`/`includes`
  - exclude: `exclude`/`excludes`/`excludeNames`
- Safety defaults:
  - `dryRun:true`, `keep:5`, `maxAgeDays:7`, `maxDelete:200`
- If concurrent uploads or removals shift the paginated inventory, cleanup discards the partial listing and starts again, up to three attempts. Deletions begin only after every page and selected name has been validated. Persistent instability, malformed artifact data, and listing API failures stop the run before deletion.
- Use `apiBaseUrl` for GitHub Enterprise API endpoints or local integration testing.
- `continueOnError:true` keeps pipeline green if API errors or delete failures occur.
- `reportPath`/`summaryPath` write JSON + Markdown outputs for CI diagnostics.
- `github-artifacts-prune` steps are intentionally not cacheable (external side effects).

#### indexnow
Submits changed or selected canonical URLs to IndexNow-compatible endpoints.
```json
{
  "task": "indexnow",
  "baseUrl": "https://docs.example.com",
  "siteRoot": "./_site",
  "scopeFromBuildUpdated": true,
  "keyLocation": "https://docs.example.com/your-indexnow-key.txt",
  "batchSize": 500,
  "retryCount": 2,
  "retryDelayMs": 750,
  "reportPath": "./_reports/indexnow.json",
  "summaryPath": "./_reports/indexnow.md"
}
```

Explicit URL/path mode:
```json
{
  "task": "indexnow",
  "baseUrl": "https://api.example.com",
  "paths": "/,/docs/,/api/,/blog/",
  "sitemap": "./_site/sitemap.xml",
  "dryRun": true
}
```

For a site that generates its sitemap at runtime, save a copy of that sitemap before the pipeline runs and keep the checkpoint outside disposable release directories:

```json
{
  "task": "indexnow",
  "baseUrl": "https://docs.example.com/",
  "sitemap": "./sitemap.xml",
  "sitemapStatePath": "/var/lib/example/indexnow-sitemap.json",
  "keyPath": "/etc/example/indexnow.key",
  "keyLocation": "https://docs.example.com/indexnow.txt",
  "maxUrls": 10000
}
```

The first successful run submits every sitemap URL. Later runs submit new URLs and URLs whose `<lastmod>` value changed; entries without `<lastmod>` are submitted when first seen, not on every run. Changing the configured endpoint set submits the current URLs to that set even when their `<lastmod>` values are unchanged. The checkpoint is replaced only after every selected request succeeds. A failed request, dry run, malformed or empty sitemap, checkpoint over 32 MiB, or URL count over `maxUrls` leaves the previous checkpoint intact; checkpoint size is checked before any network submission. With `continueOnError`, the step and its reports retain their existing behavior, but the checkpoint stays put for a later retry. A no-change run updates configured reports with zero submitted URLs. Removed sitemap entries are not submitted as deletion notices. Use a durable, single-writer state path and publish the matching key file at `keyLocation`. Before any pipeline step executes, the pipeline checks every enabled IndexNow step together and rejects state or report paths that overlap the pipeline configuration (including inherited files), sitemap, URL file, explicit or discovered verification key, another IndexNow output, or enabled pipeline profile/cache output. Case-only aliases use the case rules of the directory where the spelling differs; existing symbolic links are resolved. Output files are replaced atomically so a hard-linked output cannot overwrite its input. After a successful submission, report and checkpoint writes are attempted independently: a failed report still fails the step, but a successfully saved checkpoint prevents duplicate submission on the next run; a failed checkpoint retains the submission report for diagnosis and retries later. This option requires an HTTPS `baseUrl` and a sitemap for that same host; it does not fetch the sitemap or key file for you.

Notes:
- URL sources can be combined:
  - `urls` / `url` (absolute URLs)
  - `paths` / `path` (combined with `baseUrl`)
  - `urlFile` (newline-separated URLs/paths)
  - `sitemap` (`<loc>` entries from sitemap XML)
  - `scopeFromBuildUpdated` (`--fast` defaults this behavior on) when a preceding `build` step updated HTML files.
- Local sitemap indexes resolve their leaves under `siteRoot` (or the input file's directory) using `baseUrl`. Reads are limited to five levels, 1,000 files, and 50 MiB per file. Cross-host locations, traversal, and linked child paths are rejected. Only page locations are submitted; image and video locations remain metadata. State and report output protection includes every discovered leaf, and missing leaves fail the submission.
- Auth/key options:
  - `key` (inline), `keyPath` (file), or `keyEnv` (defaults to `INDEXNOW_KEY`) can override discovery when needed.
  - When no explicit key is provided, the runner discovers the public verification file from `siteRoot/indexnow.txt`, `./indexnow.txt`, or `./static/indexnow.txt` and submits `indexnow.txt` as the public key location. If `keyLocation` names another safe relative path, matching files under `siteRoot`, the pipeline root, or `static` are considered instead.
  - `optionalKey:true` (aliases: `optional-key`, `skipIfMissingKey`) turns a missing explicit/discovered key into a non-failing skip.
  - `keyLocation` can be explicit, otherwise defaults to `https://<host>/<key>.txt`.
- Endpoint options:
  - default endpoint is `https://api.indexnow.org/indexnow`
  - override via `endpoint`/`endpoints` (aliases: `engine`/`engines`).
- Reliability controls:
  - `batchSize`, `retryCount`/`retryDelayMs`, `timeoutSeconds`.
  - `continueOnError:true` keeps the step green even when some requests fail.
- Safety controls:
  - `failOnEmpty:true` fails when no URLs are collected.
  - `maxUrls` + `truncateToMaxUrls` keep submissions bounded.
- `indexnow` steps are intentionally not cacheable (external side effects).

## Publish spec (`powerforge-web publish`)

Publish specs wrap a typical build + publish flow into a single config.
Paths are resolved relative to the publish JSON file location.

Schema:
- `Schemas/powerforge.web.publishspec.schema.json`

Minimal publish:
```json
{
  "$schema": "./Schemas/powerforge.web.publishspec.schema.json",
  "SchemaVersion": 1,
  "Build": {
    "Config": "./site.json",
    "Out": "./Artifacts/site",
    "Clean": true
  },
  "Publish": {
    "Project": "./src/MySite/MySite.csproj",
    "Out": "./Artifacts/publish",
    "Configuration": "Release"
  }
}
```

Full publish with overlay + optimize:
```json
{
  "$schema": "./Schemas/powerforge.web.publishspec.schema.json",
  "SchemaVersion": 1,
  "Build": {
    "Config": "./site.json",
    "Out": "./Artifacts/site"
  },
  "Overlay": {
    "Source": "./Artifacts/site",
    "Destination": "./src/MySite/wwwroot",
    "Include": ["**/*"],
    "Exclude": ["**/*.map"]
  },
  "Publish": {
    "Project": "./src/MySite/MySite.csproj",
    "Out": "./Artifacts/publish",
    "Configuration": "Release",
    "Framework": "net9.0",
    "DefineConstants": "TRACE;DOCS_BUILD",
    "BaseHref": "/",
    "ApplyBlazorFixes": true
  },
  "Optimize": {
    "SiteRoot": "./Artifacts/site",
    "CriticalCss": "./themes/nova/critical.css",
    "MinifyHtml": true,
    "MinifyCss": true,
    "MinifyJs": true
  }
}
```

### Publish vs pipeline

- **Pipeline** is granular (step-by-step) and better for complex flows.
- **Publish** is a shortcut for the common build + overlay + dotnet publish + optimize flow.

If you need API docs, multiple overlays, or per-project outputs, use pipeline.

## Common pitfalls (and how to avoid them)

- **Generated output in source**: keep API docs in `Artifacts/` and overlay into output.
- **Wrong base URL**: set `BaseUrl` in `site.json` and either pass `baseUrl` in sitemap step or use `config` so the step can resolve it.
- **Paths resolve wrong**: remember specs resolve relative to their own JSON file.
