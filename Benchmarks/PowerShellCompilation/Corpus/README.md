# Generic compiler corpus

The [external compatibility matrix](Compatibility.md) checks 100 unmodified scripts and 50 modules
in Strict and Hybrid. It records compiler eligibility, typed units, and a separate set of
opt-in comparisons between source and generated artifacts.

The [coverage report](../../../Docs/PowerForge.PowerShellCompilation.Coverage.md) records the current public and external results and the commands used to refresh them. `Invoke-PublicCorpus.ps1 -RefreshBaseline` records measured module counts only after the complete module packet succeeds; partial selections cannot refresh it, and Strict timing budgets stay unchanged.

This checked-in corpus is the portable, product-neutral acceptance surface for PowerForge PowerShell compilation. It does not encode module names, command names, paths, or special cases from an external repository.

- `HybridModule` exercises parameter metadata and literal defaults, typed operators, direct self-recursion, safe runtime-state intrinsics, command-result capture, read-only environment access, known object shapes, and mutable list flows. Its current net10 baseline emits all 8 functions without fallback.
- `StrictProgram` is a multi-file script graph that must build as a PowerShell-free typed executable.
- `StrictCollections` and `StrictSwitch` add collection mutation and exhaustive control-flow programs without input-specific compiler configuration.
- `census-baseline.net10.json` records post-emission module coverage, a source fingerprint, and the required final-ledger identity/disposition of every authored function. Its relative product path remains comparable from another checkout root.
- `public-corpus.net10.json` fixes ten unrelated public module packages by URL, version, license, content hash, scenario family, entrypoint, and clean-target probe. Package contents remain external.
- `public-corpus-baseline.net10.json` records the bounded Windows Hybrid and Windows/Linux Strict outcomes, including separate floors for complete emitted CLR units and promoted regions inside retained functions. Its percentages are packet measurements, never estimates of PowerShell-language coverage.
- `external-assessment.net10.json` is a separate, replaceable frontier packet. It pins repository archives, gallery packages, and standalone files by immutable revision and SHA-256, but it does not turn their names or behavior into compiler configuration.
- `external-assessment-baseline.net10.json` records post-emission census results for the pinned frontier. Baseline schema 2 binds every authored function by its final-ledger unit identity and rejects loss of semantic eligibility or complete-function emission; loss of a promoted typed region unless that same function is now emitted completely; newly gained runtime routing; shaping fallback for a previously eligible function; incomplete/duplicate identities; source drift; parser regressions; and aggregate fallback growth. A newly supported function may advance from runtime fallback to an explicitly attributed shaping fallback, but it cannot replace a previously emitted function with a region while aggregate counts remain unchanged. Both packet runners report promoted and retained terminal-region decisions plus analysis-only typed opportunities from the canonical census, including portable evidence and separate cross-workload frontiers. Candidate, opportunity, promoted-region, and emitted-unit/function measurements remain distinct, and low coverage is not treated as successful compilation or execution.
- `m29-portfolio-ledger.net10-net472.json` pins the M29 five-module, two-target per-function dispositions, source provenance, loader closure, license disposition, and co-blocker pairs. Its 30 named execution credits refer to the bounded offline original/generated probes in the assessment; other emitted methods and promoted regions are analysis results only. The external Fibonacci application has a separate functional entry with its generated-host and performance limits.
- `Corpus.Runner.Common.ps1` owns exact-hash HTTPS acquisition, offline cache verification, contained archive extraction, expansion limits, owned child-process execution, portable candidate/opportunity projection, and evidence-only aggregation for both packets.

- `independent-readiness.net10.json` pins 12 further Gallery modules, three
  Gallery scripts, and five scripts from a single public Git revision. Run it
  with `Invoke-ExternalAssessment.ps1 -PacketPath <packet> -BaselinePath <baseline> -EvidencePath <report> -RefreshBaseline`.
  Use an unused baseline path for this packet. The report records failed inputs
  even when the run exits with an error and leaves the baseline untouched.
  The initial 2026-11-20 census completed 15/20 inputs and emitted 150/192
  units across those 15. Five module inputs report admission failures. The
  packet preserves those inputs so the failures remain visible. Census results
  measure emission. Run a separate original/generated comparison to establish
  behavior for a particular workflow. The runner refreshes baselines only
  when every input completes.

Run the portable coverage gate from the repository root:

```powershell
powerforge powershell census `
    .\Benchmarks\PowerShellCompilation\Corpus\HybridModule\Generic.Compiler.Corpus.psd1 `
    --framework net10.0 `
    --baseline .\Benchmarks\PowerShellCompilation\Corpus\census-baseline.net10.json
```

Identity-less legacy census baselines with authored functions intentionally fail closed. Regenerate them with `--write-baseline`, then review the source fingerprint, coverage, and every per-function disposition before accepting the replacement.

The wider external-repository census remains useful scale evidence, but every external root is optional and replaceable. Compiler eligibility is based only on generic syntax, type, binding, host-capability, and artifact contracts.

Run the fixed public packet after building the CLI:

```powershell
./Benchmarks/PowerShellCompilation/Corpus/Invoke-PublicCorpus.ps1
```

The runner downloads only the exact declared package URLs, verifies SHA-256 before extraction, rejects escaping paths, portable case collisions, and links, and enforces entry-count, per-entry, total-expansion, and compression-ratio limits. It runs the canonical Hybrid census, writes one reviewed dependency lock per input, builds without the compiler build cache, and probes each generated module in a clean child PowerShell process. Census and the delivered artifact ledger must report the same promoted-region count. Evidence contains portable candidate and analysis-only opportunity records plus separate cross-workload frontiers; it contains no absolute source paths and does not reinterpret compiler eligibility. Opportunity records must carry an exclusively typed lowered graph and the compiler's `analysisOnly` marker or the runner rejects them. The census is an explicit assessment pass and can materially increase packet duration for large generated modules; normal `Build-Module` does not run this duplicate analysis. The runner also enforces the checked-in packet identity, clean-import totals, post-emission dispositions, complete Strict-program results, and the selected target-host baseline. The multi-file Strict application additionally consumes a delivered resource, exercises an exact success-stream contract and a bounded controlled-failure contract, excludes one warmup per surface, and records six alternating fresh-process samples. Its per-RID baseline enforces dependency/resource identity, stream hashes and exit behavior, the sampling policy, and conservative performance budgets. Filtered or skipped lanes remain identity checks and cannot rewrite or satisfy the corresponding full baseline. Use `-Offline` after the first acquisition to prove that the packet no longer depends on a package feed. Strict programs are executed directly for the selected RID; run them on the actual target host rather than treating cross-publish as execution proof.

Run the external frontier assessment after building the CLI:

```powershell
./Benchmarks/PowerShellCompilation/Corpus/Invoke-ExternalAssessment.ps1
```

The assessment runner accepts any packet that follows the checked-in schema. It supports exact-hash HTTPS files and ZIP archives, validates archive containment and portable path collisions, and bounds entry count, per-entry bytes, total expansion, and compression ratio. By default it performs acquisition and post-emission census without executing the source; that mode can rerun from its verified cache with `-Offline`. Use `-RefreshBaseline` only when intentionally changing the pinned packet or accepting a reviewed compiler-coverage change.

A refresh records only the current run. `-RefreshBaseline` without `-ExecuteWorkloads` replaces the baseline's execution section with census-only results, including zero attempted or passed workloads. Use both switches when recording complete execution evidence. Failed execution refreshes leave the baseline unchanged and write the requested assessment report with each attempt's outcome.

Add `-ExecuteWorkloads` to execute the packet's reviewed complete-workload contracts through the existing project qualification lane:

```powershell
./Benchmarks/PowerShellCompilation/Corpus/Invoke-ExternalAssessment.ps1 -ExecuteWorkloads
```

This mode reports passed, attempted, and unattempted workloads separately. A
complete-workload contract declares every authored function in the final
artifact ledger, requires a complete CLR method for each, and observes each
function on the original, built, and installed surfaces. Same-name declarations
require an authored unit ID or start line in both the contract and the
observation. Artifact observers run with the compiler input withdrawn.
Complete-workload observers receive their declared function inventory in
`owned-functions.json` in the scenario directory.

The GitHub helper library executes all ten functions across ten scenarios
with a scoped loopback HTTP response and fixed configuration and time. The
PowerShell and Scoop installer contracts exercise four and twenty-four owned
functions respectively, each across three scenarios. They use native module
adapters, verified ZIP payloads over loopback HTTP, actual extraction and
process behavior, and process-local registry replacements with owned paths.
The PowerShell contract executes the installed portable host. The Scoop
contract verifies repositories, shims, configuration, locked-file handling
and failure behavior. Each installer acceptance invocation uses a separate
scratch directory. Scoop declares a five-minute acceptance deadline. GetBIOS
and Autopilot add ten scenarios with scoped
firmware, device, remoting and registration fixtures.

Locksmith2 adds five scenarios on pinned PowerShell 7.6.11 for Windows. Set
`POWERFORGE_PWSH76_PATH` to the pinned executable and
`POWERFORGE_EXTERNAL_AD_AUDIT_TARGET` to the DNS name of an approved AD and
AD CS lab to opt in. Use a lab-scoped identity with read-only access. The audit
passes that forest
explicitly and bypasses environment repair and Gallery version checks. The four
local scenarios use disposable state. The observers verify all 100 owned
functions through active PowerShell source or CLR method frames and direct
value and state checks.

Classic Locksmith adds three offline scenarios on pinned PowerShell 7.6.11 for
Windows. Install the Windows ActiveDirectory module so PowerShell can bind its
actual object types. The scenarios use in-memory records and fixture directory
responses. They cover the public read-only audit, incomplete input, local
utilities and proposal text, and observe all 44 owned functions across the
original, built and installed modules. On Windows clients the fixture supplies
an empty ServerManager module for the declared import.

With the lab configured, the pinned packet passes seven complete workloads
across 34 scenarios. The census emits 183/196 units and 183/183 functions.
Without the lab target, the assessment reports Locksmith2 as unattempted.
Explicitly selecting Locksmith2 for execution requires that target.
`-ExecuteWorkloads -RefreshBaseline` records these results alongside the census, requires at
least one attempted workload, and rejects failed attempts. This mode requires
online project restore. Run it without `-Offline`.

Run the external command and artifact checks only when local execution of the reviewed third-party packet is acceptable:

```powershell
./Benchmarks/PowerShellCompilation/Corpus/Invoke-ExternalQualification.ps1 -AllowExternalExecution
```

Command checks build a Hybrid artifact, verify that the packet's named unit was emitted as CLR, load the original and generated surfaces in separate clean child processes, and compare the selected command invocation. The reviewed metadata can select manifest import, direct root-module import, safe dot-sourcing, or the generated typed assembly independently; these are test choices and never compiler eligibility inputs. A passing command check proves only the selected command. Complete artifact checks use the lifecycle and inventory rules below; a complete-workload result additionally requires `completeFunctionInventory: true` and execution observations for every owned function.

Archive-backed workflows acquire and verify their pinned inputs when `-SourceRoot` is omitted. A supplied root is used directly and still checked against every source-input hash. Payload bytes can be cached across workloads, but each workload's extracted source stays separate until its execution finishes. Assessment and execution use the same parsed packet identity; execution rejects a changed packet before running its scenarios.

Packets with `HybridModuleWorkflow` or `HybridScriptApplication` qualification use fresh disposable project roots and the full Analyze/Lock/Restore/Build/Test/Pack/Install lifecycle. These whole-workflow lanes reject `-Offline` before CLI bootstrap, source execution or acquisition; a cached source archive cannot supply a fresh project's authenticated package environment. Run whole-workflow qualification without `-Offline` to acquire and verify that environment. For disconnected use of an existing retained project, complete a normal `powerforge powershell project restore <project>` first, then use `powerforge powershell project restore <project> --offline` to authenticate the saved environment and exact closure locks. Discovery and assessment retain their verified-cache `-Offline` behavior. In command-only qualification, `-Offline` controls source-payload acquisition; it does not promise a disconnected artifact build.

An executable contract can declare `runtimeIdentifier` and `singleFile: false`
when its reviewed observer must load the delivered framework-dependent assembly.
Required owned bodies may include the `<script>` root; the complete function
inventory still compares only function units, including a genuinely empty
function set. Root ownership must independently pass the same complete-emission
and absence-of-retained-source checks. `requiredCompiledNestedFunctions` binds
exact authored extents to generated members and verifies their IL bodies through
authenticated PE metadata without loading the assembly.

The `Workflows/HardwareApplications` observers qualify GetBIOS through its public
module command and Autopilot through its delivered public native-entry factory.
They use pinned external source bytes, controlled WMI/CIM/remoting boundaries,
actual report/CSV files, and original/built/installed parity. Autopilot console
execution covers startup/help. Their receipts state the excluded live-device and
Graph operations. These are application contracts; workload names do not enter
compiler eligibility.

A module workflow may declare a content-pinned `moduleTest` acceptance script.
Such projects require schema 2 so an older reader rejects the required contract.
The script receives the actual built or installed path as `ArtifactPath`, with
literal named string `parameters` and an optional contained `workingDirectory`.
The child host starts with its own built-in module path. The workflow captures
and verifies script bytes before dispatch through the native binder, preserving
the original script path variables. Schema-2 test evidence authenticates the
acceptance-script hash as well as the project, target and artifact set. Default
bare-import tests retain schema 1. Installer acceptance explicitly selects the
pinned 7.6.11 observer through `POWERFORGE_PWSH76_PATH`.
The Scoop fixture requires an ASCII workspace because the unchanged installer
writes ASCII configuration. Its command environment excludes Git and pre-existing
Scoop, and every observed installation requires exactly one successful request
for each pinned repository ZIP. Loopback requests bypass inherited proxies.

## Artifact-aware discovery and the bounded compiler gate

The separate `compiler-discovery.net10.json` packet pins seven repository snapshots, archive hashes, license status, source selection, artifact kind, mode, and semantic profile. `Invoke-CompilerDiscovery.ps1` assesses each selected input independently in bounded process batches and records successful products plus source-closure failures, including inputs for which no product can be assessed. PSScriptTools exercises the dynamic dot-source boundary: its Hybrid module census sees the loader, while Strict reports the unresolved source closure. The runner never imports or executes external source and does not rewrite either acceptance baseline.

```powershell
./Benchmarks/PowerShellCompilation/Corpus/Invoke-CompilerDiscovery.ps1 `
    -WorkspacePath ./assessment/discovery

powerforge powershell census ./Main.ps1 --kind exe --mode Strict `
    --framework net10.0 --semantic-profile PowerForge.Oracle.PowerShell/7.6 --output json

./Build/Invoke-PowerShellCompilerGate.ps1 `
    -EvidencePath ./assessment/compiler-gate-fast -RuntimeIdentifier win-x64 -Lane Fast

./Build/Invoke-PowerShellCompilerGate.ps1 `
    -EvidencePath ./assessment/compiler-gate-full -RuntimeIdentifier win-x64 -Lane Full
```

Census accepts `--kind exe|dll|library`, `--mode Strict|Hybrid`, and `--semantic-profile`. Omitted kind is inferred per input. Incomplete input assessment retains successful products and `InputFailures` in JSON with a nonzero CLI exit code. Baselines require matching artifact, mode, profile, framework, and recursion contracts. The existing overload remains available to C# callers; use `RunWithOptions` for explicit contracts.

The gate requires the repository .NET 10 SDK/runtime and the selected PowerShell host. `Fast` is the default development and pull-request lane. It selects the semantic/census/fuzz tests, generated module workflows on the available hosts, and the ABI, package, provider, project run/watch, and CLI contract families. Both lanes then run the same six Strict programs (24 authored units), including number-theory and calendar scenarios. `Full` retains the broader artifact matrix for an explicit integration or release qualification; it is not a prerequisite for each edit. The workflow's `compilerFullGate` manual-dispatch input selects that lane on the CI runner. Run `linux-x64` on Linux itself. Windows PowerShell 5.1/`net472` cases are selected only on Windows; host-capability JSON records their unavailability on Linux. The broader Hybrid module and NativeAOT lanes retain their own separately dated evidence.

## Verify independent module workflows

On Windows, build the `net10.0` CLI and set `POWERFORGE_PWSH76_PATH` to the
pinned PowerShell executable from the compiler gate. Run the workflow matrix
with the installed Windows PowerShell 5.1 available on the same machine.

```powershell
./Benchmarks/PowerShellCompilation/Corpus/Invoke-IndependentModuleVerification.ps1
```

The matrix verifies the Gallery package hashes in `independent-readiness.net10.json`,
creates a dependency review for each target, and builds the unchanged module.
Each observation uses the selected host's built-in PowerShell module path.
The runner moves the original source out of its build path before importing and
exercising the artifact. The evidence records the observed exports, results, emitted
methods and host identities for every comparison. The runner exits with an
error if any comparison fails.

Use `-WorkloadId` for a subset or `-Offline -PayloadCachePath <directory>`
to reuse the verified external-assessment payload cache. `-WorkspacePath`
controls where the runner creates temporary files. `-KeepRunArtifacts`
preserves the original sources, reviewed locks and generated artifacts for inspection.

## Measure unfamiliar PowerShell workflows

The [Windows starting baseline](unfamiliar-workflows-baseline.windows.json)
covers the [pinned 30-workload packet](unfamiliar-workflows.net10.json).
It exercises 15 standalone scripts, ten Gallery modules and five multi-file
applications through their declared entry paths. PowerShell 7.6.6 covers the
30 `net10.0` targets. Windows PowerShell 5.1.26100.9818 covers the ten additional
`net472` module targets. Executable artifacts in this packet target `win-x64`.
Each lane runs two declared cases and compares its applicable source, built
and installed observations. The report records output and error hashes, exit
codes, changed and removed files, and the authenticated artifact entry hash.

The starting compiler, `f482dcd8b1fb277e54ec04e5a0570d56b03e757e`, matched
source observations on every declared target for **15 of 30** workflows.
Across the 40 target lanes, 21 matched, five differed and 14 stopped at a
project stage. All 40 produced a recorded outcome. The report lists emitted
bodies for each completed artifact. The parity count measures observed
behavior through the declared entry paths.

The [qualified baseline](unfamiliar-workflows-baseline.qualified.windows.json)
records the same packet on compiler `e213c728f432a3ee0448bce7aa93b9493e622610`.
It matched all declared targets for **24 of 30** workflows. Across the same
40 target lanes, 34 matched, two differed and four stopped during analysis.
Every matching lane recorded both cases through source, build and installation.
Seven gains followed changes in compilation or delivery. Corrected comparisons
for the unchanged DSCParser and PScribo cases account for the other two gains.

| Observed block | Workflows affected | Cases |
| --- | ---: | --- |
| Relative source and resource closure | 4 | Two parent-relative resource selections and two unresolved dot-source expressions |
| Guarded provider path inside a callback | 2 | Nested `Get-Content` and `Get-ChildItem` reads |
| Conventional loader argument binding | 1 | MarkdownPS wraps literal `-Exclude` patterns in an array subexpression |
| Packaged script requirement enforcement | 1 | Build-MainSummaryFromZip loads a helper with `#requires` |
| Packaged executable parameter binding | 1 | Verify-MarkdownLinks uses a mandatory entry parameter |
| Generated module help identity | 1 | PSWriteHTML replaces a delivered help path during build |
| Generated and authored assembly name collision | 1 | PSDocs already ships `PSDocs.dll` |
| Module function export surface | 1 | PSSVG loses functions published by its root module |
| Observed output or file differences | 3 | convert-zip2dir, DSCParser and PScribo |

A second DSCParser measurement on the starting compiler recorded one
unordered hashtable and its typed values with ordinal key ordering.
Both source and generated artifacts matched on the two pinned hosts with
that observation. The starting baseline records the original JSON field
ordering difference.

The PSWriteHTML report observation validates its revision time against the
invocation window and canonicalizes the attribute order of its viewport and
revision metadata. The rest of the report contributes directly to the
comparison hash. The raw byte hash and invocation window remain in each
affected case's `.effect-bytes.json` receipt.

The PScribo observation canonicalizes its contiguous block of distinct
single-class stylesheet rules. It first verifies that each class attribute
contains one class and that the document has one comment-free inline
stylesheet and no script elements. The comparison preserves the contents
of every rule and the rest of the document. The case receipt records the
raw file hash.

Use the built CLI for the revision being assessed and a scratch directory
outside the source tree. The runner verifies packet hashes before executing
any source. It requires explicit opt-in to run the pinned third-party inputs
with the supplied local fixtures. Every install goes to the isolated project
under the scratch directory.

```powershell
$corpus = './Benchmarks/PowerShellCompilation/Corpus'
& "$corpus/Invoke-WorkflowBaseline.ps1" -CliAssemblyPath $cliAssembly -WorkspacePath $scratch -PowerShell76Path $pinnedPwsh -AllowExternalExecution
& "$corpus/Publish-WorkflowBaseline.ps1" -EvidencePath $workflowReport -OutputPath (Join-Path $scratch 'unfamiliar-workflows-baseline.qualified.windows.json')
```

Use the raw report path printed by the runner as `$workflowReport`.
Reuse a verified payload cache with `-PayloadCachePath` and
`-OfflineAcquisition`. To run the two frameworks separately, pass
`-Framework net10.0` and `-Framework net472` in separate invocations, then
supply both raw report paths in `-EvidencePath`. The publication command
verifies all declared lanes, the exact compiler and hosts, and the source
fixture hashes. The starting report records the two targeted fixture replays
for ZIP extraction and local Git history against the same compiler revision.
