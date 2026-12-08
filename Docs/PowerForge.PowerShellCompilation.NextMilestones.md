# PowerShell compiler: next major milestones

See the [current coverage report](PowerForge.PowerShellCompilation.Coverage.md)
for the Gallery and external workload counts and the scope of each qualification.
The Gallery packet emits 753/753 units and all ten artifact probes pass. The
external packet emits 183/196 units and passes all seven workloads across 34
scenarios, including all 44 Classic Locksmith functions. Strict executables
compile three previously rejected pipeline programs covering filter and map,
upstream stopping, and a pure filter feeding a local advanced lifecycle.
General projection, pipeline value capture, and lifecycle interleaving remain
open. The older milestone records below keep their original inputs and results.

Hybrid preserves command availability across admitted module file loads and
can compile startup in the importing module's scope. Type admission covers
managed types declared by installed Windows modules, selected module-scoped
types, locked directly dot-sourced class files, and literal type loads during
module setup. PowerShell initializes authored types, executes class methods,
and resolves deferred parameter types and custom attributes. Arbitrary type
registration, function-local methods and inheritance, and general Strict
module startup remain open.

Hybrid also supports a root module switch that produces one of a bounded set
of literal script paths. Each file is recorded in the dependency closure.
PowerShell retains selection, loading, and type resolution in module scope.
The PSProfiler comparison and emitted unit count are recorded in the
[coverage report](PowerForge.PowerShellCompilation.Coverage.md#independent-script-and-module-assessment).

At the October 16 checkpoint, the compiler continuation merged through [PR #1009](https://github.com/EvotecIT/PSPublishModule/pull/1009) on October 4 at `3640ba9c20d17671a63716795a89527e68c5f006`. This contract audit began at main `f5398d8da` and incorporated main `04cd3209b` before local Full qualification. The readiness assessment records candidate validation separately from historical qualification.

M24–M28 have completed bounded local implementation gates, including the September 22 audit corrections. M28 covers executable run/watch, Strict library NuGet packaging, grouped project diagnostics, and a module consumer quickstart on both supported Windows PowerShell hosts. **M29 has completed its pinned local coverage gate:** 30 newly emitted and differentially executed module functions across four blocker families, an offline standalone compiled workflow, and zero accepted per-function regressions. The active slice qualifies complete ordinary modules and a complete multi-file application through the canonical artifact lifecycle. M30 has completed its selected public 3.0.169 Linux and Windows target gates; additional physical profiles, clean-image repetition and broad management validation remain partial. M31 precision and performance optimization remain deferred while whole-workflow correctness is qualified. Direct source-debugger qualification remains deferred. A historical local milestone does not establish current-candidate correctness, general PowerShell compatibility, or qualification on an untested host.

The [readiness assessment](PowerForge.PowerShellCompilation.Assessment.md) owns findings and dated validation. The [architecture roadmap](PowerForge.PowerShellCompilation.Roadmap.md) owns design and M0–M23. The [compilation guide](PowerForge.PowerShellCompilation.md) owns commands. This document owns the remaining execution order; earlier per-commit journals are available in Git history.

## Starting point

Keep the canonical parser → binder → bound IR → analysis → lowering → C# backend. Keep semantic and artifact rules in `PowerForge.Compiler` / `PowerForge`, with thin CLI and cmdlet adapters. New syntax must not acquire a separate evaluator in the emitter, census, or wrapper.

Generated compiler artifacts accept `net10.0` and `net472`; executables accept only `net10.0`. Hosted artifact qualification targets PowerShell 7.6 and Windows PowerShell 5.1. This is distinct from the shared `PowerForge.PowerShell` host library, whose project still builds `net472;net8.0;net10.0`. Existing 7.4 observations and the host-library build target do not reopen generated-artifact net8 support. Do not remove a shared-library target without checking its consumers.

The complete October 3 five-module census records **545/565** complete emitted functions on `net10.0` and **542/565** on `net472`. The twenty modern-target residuals have named hosted boundaries; three additional legacy residuals have explicit reference or target prerequisites. The separate seven-workload comparison records **130/183** functions and **130/196** units. The dated records preserve their per-function and retained-region results. See the coverage report above for the latest external rerun. The [support-gap inventory](PowerForge.PowerShellCompilation.SupportGaps.md) records the pinned inputs and execution limits. An emitted Hybrid method may still delegate work to PowerShell.

## Current qualification targets

### Qualify unfamiliar PowerShell workflows

The [30-workload packet](../Benchmarks/PowerShellCompilation/Corpus/unfamiliar-workflows.net10.json)
covers 15 standalone scripts, ten Gallery modules, and five multi-file
applications. The [starting run](../Benchmarks/PowerShellCompilation/Corpus/unfamiliar-workflows-baseline.windows.json)
matched all declared targets for 15 workloads. The
[qualified run](../Benchmarks/PowerShellCompilation/Corpus/unfamiliar-workflows-baseline.qualified.windows.json)
matched all declared targets for 24 complete Hybrid workflows through their
authored entry paths, each exercising emitted code. Preserve the 30 PowerShell
7.6.6 lanes and ten applicable Windows PowerShell 5.1 lanes.

Compare success and failure cases through the normal build and installed
artifact paths. Compare values, streams, errors, exit codes, and file effects
where they are part of the declared case. Preserve executable and module
installation, upgrade, and rollback evidence. Report unsupported cases at
their authored source locations with the prerequisite or delivery mode they
need. Preserve all ten Gallery module probes, 753 emitted Gallery units, the
seven external workloads, and six Strict programs.

### Qualify Hybrid performance and Strict NativeAOT applications

After workflow qualification, fix three unrelated Hybrid workloads and their
startup or import, allocation, and statistical budgets before optimization.
On all three, require at least 90% of source warm throughput and meet the
declared import or startup and allocation budgets. On two, require at least
1.5 times source warm throughput. Compare the same inputs, outputs, and
failure cases with the pinned hosts and record the measured dispatch,
conversion, and record-handling costs.

Budgets are relative to the source workload measured in the same run, which
reduces, but doesn't remove, the effect of machine load and hardware. Each
comparison alternates source and artifact processes on the same CPU group and
host:

- First import or startup: artifact p95 at most 1.10× the source p95 from
  the same pairs.
- Warm allocations: at most 1.10× source.
- Warm throughput: a 95% lower bound of at least 0.90× source.

Each run reports the source p95 next to the derived millisecond budget. The
ratios are fixed before optimizing and change only in a commit that explains
why.

Qualify three complete Strict NativeAOT applications, including a multi-file
application, on Windows x64 and Linux x64. Use realistic inputs, verify
failure cases and repeatable builds, and run the installed artifacts on
clean targets without PowerShell or .NET installed. Use the resulting
functional and performance evidence when recommending Strict, Hybrid,
or Package.

The three installed NativeAOT applications match 12 Windows reference
observations and six Linux reference observations. New uncached projects
reproduce all six executable hashes across the two targets. All six Linux
cases run on an isolated filesystem without installed PowerShell or .NET.
Clean Windows execution remains open. The exact application inputs and
observations are recorded in the [installed application coverage](PowerForge.PowerShellCompilation.Coverage.md#installed-strict-nativeaot-applications).

`project recommend --workload-profile` verifies the selected project and
test receipt before it uses supplied observations. The tested Linux
application profiles select `UseStrictNative`. Their Windows profiles
select `VerifyRuntimeFreeDelivery` pending clean target evidence. The
starting Hybrid benchmarks select `EvaluatePackage` for all three measured
entry paths. The throughput and allocation targets remain open.

## Delivery order

| Priority | Milestone | Current state | Required outcome |
| --- | --- | --- | --- |
| Historical completion | M29 script and module coverage | Pinned local portfolio passed | Preserve the recorded per-function and bounded workflow scope; it does not qualify arbitrary whole modules |
| Local portfolio qualified | M29a complete ordinary workflows | Five local lanes and declared Windows/native functional gates pass; hosted integration and final cleanup remain separate | Preserve the recorded complete inventories, canonical lifecycle, current-candidate gate evidence and explicit Hybrid limits |
| Selected gates complete | M30 distribution and platforms | Public 3.0.169 bytes and selected Linux/Windows Server lifecycle pass | Keep physical RID, disposable clean-image and broad management gates explicit; promote additional profiles only for a consumer need |
| Deferred | M31 precision and performance | Earlier observations remain workload-specific | Resume measured optimization after semantic qualification; retain precision work as pending |

### Current continuation (October 11 audit)

The admitted-contract audit is integrated through [PR #1084](https://github.com/EvotecIT/PSPublishModule/pull/1084), merged at `d856c5468`. Its dated evidence remains in the [assessment](PowerForge.PowerShellCompilation.Assessment.md#october-11-admitted-contract-audit): Windows Full at `a73430b46` passes 1,365 cases and six Strict programs; the frozen Linux Full matrix plus test-only closure at `81c1ae762` reconciles 1,003 passes and 53 explicit Windows prerequisite skips. The original Linux Full invocation exits one; no zero-exit Full rerun is claimed. Later raw Unix-mode and host/RID repairs have separate Fast/Strict and affected Windows proof at `6bd79e69b`. These results retain their original candidates and admit no new source form.

The selected M30 distribution continuation is also complete. [Public v3.0.169](https://github.com/EvotecIT/PSPublishModule/releases/tag/v3.0.169), source `7ff791c1e5737519a4751538f3cdb0b4dfda1430`, follows [PR #1090](https://github.com/EvotecIT/PSPublishModule/pull/1090). Actual public bytes and selected Linux/Windows target upgrade, rollback, trimmed execution and deep-path controls pass. The [October 12 platform ledger](../Benchmarks/PowerShellCompilation/Corpus/m30-platform-distribution-2026-10-12.json) retains the earlier public 3.0.168 failure and source-repair checkpoints; the [current assessment](PowerForge.PowerShellCompilation.Assessment.md#current-public-distribution-and-whole-workflow-state--october-13) records the later public closure. Release and target proof do not qualify the newer whole-workflow source candidate.

### Active continuation — complete ordinary workflows (October 13)

The selected complete-workflow gate passes. The [whole-workflow qualification record](../Benchmarks/PowerShellCompilation/Corpus/m29a-whole-workflow-qualification.json) binds the pinned inputs, compiler graphs, actual methods and Original/Built/Installed observations.

| Workload | Complete owned inventory | Scenarios per surface | Qualified target |
| --- | --- | ---: | --- |
| powershell-yaml 0.4.12 | All 14 functions, both public commands and both aliases | 105 | PowerShell 7.6/net10.0 and Windows PowerShell 5.1/net472 |
| platyPS 0.14.2 | All 42 root bodies, including both conditional declarations; 23 private static nested methods under nine parents; all ten public commands | 77 | PowerShell 7.6/net10.0 and Windows PowerShell 5.1/net472 |
| Sitemap comparison application | Exact corrected two-file closure, script root and all 19 helpers | 10 | PowerShell 7.6/net10.0 on Windows x64 |

Each lane uses canonical Analyze, Lock, Restore, Build, Test, Pack and Install. Built and Installed observations run with the staged compiler input unavailable, use dependencies from the delivered artifact and authenticate the complete installed payload. Required owned methods have nonempty IL; no required owned unit is retained, omitted or rejected.

These are Hybrid workflows. PowerShell still owns module initialization, function metadata and supported command regions. Module packaging does not make those operations Strict or runtime-free. platyPS remoting discovery and optional completion use declared offline transport/provider boundaries. The sitemap application uses an owned loopback fixture and preserves a separate unchanged baseline alongside its authorized AMP-local variable correction.

Source35 passes all five workflow lanes, expanded Windows/native focused contracts, the Windows Full compiler gate, all 26 Net472 smoke cases and shared net472/net8.0 compatibility builds. Same-basename Hybrid and Strict variants in sibling output directories pass fourteen actual lifecycle operations on each platform while preserving each other's artifact state. Native Linux passes the selected Fast gate, six owned Strict programs and nineteen-selector supplement; complete module execution on Linux remains unqualified. Both platforms preserve the qualified source, compiler graph, SDK pin and fixtures. These local gates use RecordOnly timing; performance is not qualified, timing losses remain visible and default CI enforcement is unchanged. [PR #1118](https://github.com/EvotecIT/PSPublishModule/pull/1118) records hosted integration separately from these local functional results.

- [x] Pin complete inventories, public surfaces, real entrypoints, scenarios and licenses.
- [x] Qualify all five current-candidate lanes, required root/nested methods, canonical lifecycle, source withdrawal and installed payload identity.
- [x] Complete current-candidate Windows Full/compatibility, all 26 Net472 smoke cases and fresh native Fast, long-project, owned Strict and supplement proof.

The ledger records historical failures, prior qualification, integration and cleanup separately. Selected scenarios do not establish exhaustive branches or individual invocation of every nested body. Precision work and M31 performance promotion remain pending; no language-wide compatibility or speed claim follows.

## Milestone 24 — Preserve values, collections, and error continuation

**Status: Complete within the qualified value and ownership families.**

**Outcome:** data transformations preserve observable values, CLR types, identity, cardinality, order, error behavior, continued statements, and cleanup.

The completed contract separates expression casts from variable constraints; preserves bounded numeric promotion; models no-value/null/scalar/collection output; and retains PowerShell enumeration and failure behavior where the compiler cannot own it safely. Schema-6 transfer evidence covers exact atomic maps, stable-scalar vectors, read-only exact list-like references, return/fallthrough envelopes, closed scalar/vector alternatives, and one exact fresh-ArrayList local factory. Only fresh one-dimensional stable-scalar vectors receive compiled mutation ownership, ending at live-out transfer.

Hybrid native functions additionally use the active host for computed members, map-key iteration, patterns, conditional value capture, and retained-reference mutation. These capabilities do not become runtime-free merely because the surrounding method is generated C#.

**Evidence:** the conditional-value/error matrices, unchanged TimeSpan and random-name workflows, full-module registry workflow, collection transfer/return tests, and Strict stateful consumer. See the dated assessment for the checkpoint and execution limits.

**Boundaries to preserve:** borrowed compiled reference mutation, arbitrary object/ETS transfer, arbitrary enumerators, multidimensional/open arrays, unproved local ownership, and general local-call collection factories remain retained or rejected. A later qualified Hybrid slice must not silently broaden Strict admission.

**Gate for any expansion:** select three complete previously blocked workflows from at least two families, including one Strict artifact when claiming runtime-free growth. Compare original/generated behavior for the selected workflows and consequential reachable failure paths on each claimed host. Include empty, singleton, nested, null, overflow, malformed input, and acquisition/advance/current/disposal failures where the changed contract can encounter them; existing qualified enumeration owners do not require a new unrelated fault framework for every operator. Track all co-blockers and state which operations still execute in PowerShell.

## Milestone 25 — Compile complete pipelines and advanced functions

**Status: Complete within the qualified command families; stopping fixtures requalified on both hosts.**

**Outcome:** complete commands preserve every record, parameter binding, failure/continuation, downstream stop, cancellation, and cleanup.

The existing native invocation owns PowerShell command resolution, parameter sets, defaults, validation, common parameters, dynamic scope, pipeline stages, and begin/process/end/clean behavior where the host supports it. Shared output/capture owners preserve local-call records, enumeration depth, error destinations, and cleanup ordering. The statement-error bridge preserves admitted CLR invocation errors through the loaded PowerShell host; it is not a runtime-free error implementation.

**Evidence:** complete pipeline and implicit-output matrices, random-name calls, statement-error and output-unwind tests, and both supported hosted artifact lanes. Provider replacements qualify compiler composition without granting live administration or network-operation coverage.

Independent native-bound functions can also compile beside retained
document-scope types, and early module-scope discovery preserves authored native
declaration timing. The [current packet measurements](PowerForge.PowerShellCompilation.Coverage.md)
separate this emitted-method growth from hosted type initialization and dynamic
command execution. The fixed Gallery packet grows **114/753 → 720/753 complete
units (15.14% → 95.62%)**. All ten artifacts pass import and invocation probes.
The preceding result was 682/753. Pester emits 478/491 and PSFramework emits
166/176. Supported closed generics, native assignment and storage, and repeated
same-file declarations account for gains under shared binding and type rules.
The seven-workload assessment emits **160/196 units** and **160/183 functions**.
Six complete workloads pass 31 scenarios on original, built and installed
surfaces. Locksmith2 contributes 100/100 owned functions observed across a
read-only lab audit and four local scenarios on pinned PowerShell 7.6.6.
Locksmith remains at 21/44 emitted functions and still needs full emission
and workload qualification.
The pinned PowerShell 7.6.6 and installed Windows PowerShell 5.1 oracle covers
binding, multi-stage command pipelines, lifecycle, failure/continuation, stop,
reuse, discovery, and retained type identity for the admitted mixed-module form.
The same native owner preserves caller-directed unlabeled break/continue and
function exit conversion, partial output, finally, script termination and host
recovery. Switch predicates that transfer outside their own bodies remain hosted.

**Boundaries to preserve:** terminal success sinks, unsupported basic-function/common-parameter collisions, unproved error-state observers, broader mutable receivers, and unregistered runtime-free adapters retain their own admission decisions. Record an unsupported shape explicitly rather than routing only its success stream.

**Gate for any expansion:** two complete commands in their original module context, including multiple output-producing local calls and a retained provider stage. Compare zero/one/many inputs, ordered success and non-success streams, partial failure, stop, cancellation, cleanup, and subsequent invocation. PowerShell 5.1 cannot be credited for syntax that its parser does not support.

## Milestone 26 — Compile stateful modules and multiple Hybrid regions

**Status: Complete for the bounded M23 state/region contract.**

**Outcome:** several safe regions share one module state owner without creating another PowerShell runtime.

The selector admits a maximal approved candidate from each non-overlapping canonical run and preserves independently safe suffixes when a larger candidate fails policy. It does not promise every arbitrary source span. Canonical graph inputs/outputs must match transfer metadata. The guarded prefix remains the fresh-local owner; additional regions cannot invent ownership. Hybrid state stays in the parent module. Strict stateful libraries use a separate runtime-free instance/lifetime contract.

The November 18 extension also qualifies native-bound type consumers in modules
that deliver authenticated managed dependencies. Public type metadata is read
without loading the dependency into the compiler. The authored initialization
and active PowerShell binder retain actual type identity, conversion, custom
attributes and shared state. Non-conflicting compatibility variants with the same
assembly identity preserve native loader selection; distinct owners of a type
name remain ambiguous. Missing runtime initialization preserves its binding
failure and later recovery from the relocated artifact. Pinned 7.6.6 and Windows
PowerShell 5.1 oracles compare original and generated artifacts for these forms.
This does not qualify arbitrary root-module authored types, unresolved type
accelerators, assemblies with native imports, or runtime-free dependency binding.

**Evidence:** the same-function `Get-ObjectEnumValues` two-region workflow; synthetic four-scalar-plus-factory region composition; full pinned registry and saved-state modules; and a stateful reservation library consumed by ordinary C#. Tests cover two runspaces, nesting/reentrancy, retained mutation, initialization failure, stop/cancellation, reuse, removal/reimport, independent instances, reset, concurrency, and disposal within their selected shapes.

Registry providers are isolated replacements. Saved-state tests use in-memory providers and do not qualify real filesystem persistence, the external dependency manifest, or the public administration entrypoints. The census remained 188/282 functions and 36 promoted regions after general selection because that packet had no third eligible disjoint run.

**Boundaries to preserve:** borrowed mutable transfer, ambient initializer effects, caller-dependent inherited state, dynamic object identity, and general lifecycle/error envelopes remain separate work. Strict state qualification currently uses explicitly typed immutable scalar field declarations with controlled state updates.

**Gate for any expansion:** retain the two unrelated complete Hybrid module workflows and the clean Strict consumer. Add a minimized real workflow for the new ownership/lifetime shape; verify aliasing, failure rollback, streams, stopping, disposal, next invocation, and agreement between explain output and executed regions. Record crossing cost separately from correctness.

## Milestone 27 — Make compiled CLR libraries practical to consume

**Status: Complete for bounded local-feed CLR consumption, including September 22 corrective qualification.**

**Outcome:** PowerShell-authored libraries expose a predictable .NET API and produce packages that ordinary consumers can restore and use safely.

Implemented and previously qualified:

- [x] Static TimeSpan and stateful reservation consumers exercise different data and lifetime contracts.
- [x] Deterministic local-feed packages contain generated library, XML documentation, portable PDBs, source, locks, and provenance; an independent rebuild checks library/PDB/provider bytes.
- [x] Ordinary consumers restore generated packages for `net10.0` and `net472` without source-project references or a PowerShell runtime requirement.
- [x] Registered providers have separate output, failure, cancellation, cleanup, and closure tests.
- [x] Generated API comparison rejects removed/changed methods and module lifetime changes. Static manifests use schema 4; stateful manifests use schema 5.

Corrective closure:

- [x] **R1 / P2:** cancellation-aware snapshot/copy/hash/archive work and a final pre-commit check preserve previous output. Rebuild cleanup precedes publication; later cancellation cannot be reported as though a committed package were rolled back.
- [x] **R2 / P3:** shared NuGet ID validation and canonical `x.y.z` policy reject malformed library, provider, and dependency metadata. Real builders preserve previous output; NuGet and ordinary consumers validate valid packages.
- [x] **R3 / P2 validation:** include all nine ABI cases and six existing provider-consumer/lifecycle/dependency cases in the bounded gate. Require passing results from the necessary M27 families.
- [x] Qualify replacement failure, Windows destination contention, cleanup failure, and cancellation during/after writing. Cleanup errors retain the primary failure and diagnostic details.
- [x] Define the current consumption contract: select identity/version/TFM, restore, and rebuild the consumer. Generated ABI comparison covers API/module lifetime; binary drop-in replacement and replacing loaded assemblies are not promised. M30 qualifies any future broader upgrade contract before promotion.
- [x] Final focused suite passes 55/55 with no failures/skips, including the eight stopping fixtures on both hosts. The net472 Release build has zero warnings/errors; targeted read-only confirmation of the production fixes has no actionable findings.
- [x] Canonical compiler gate passes 1,097/1,097 with zero failures/skips; Strict corpus passes 6/6 with 24 emitted units. Revision, host, artifact, and follow-up fixture evidence is recorded in the assessment.

**Exit gate:** both ordinary consumers exercise success, invalid input, null/empty, defaults, cancellation where supported, and repeated lifetime. Intentional generated API incompatibilities and malformed package identities are rejected. Cancellation/failure cannot damage the prior destination. Runtime/dependency inspection proves the promised runtime-free closure. Signed-input rejection is not signed-package qualification; signing and public-feed upgrade/rollback remain M30.

Native shared-library exports remain deferred until a concrete non-.NET embedding consumer requires their separate ABI.

## Milestone 28 — Deliver a source-first development loop

**Status: Complete for the bounded local development workflows; source debugging is deferred.**

**Outcome:** users develop from PowerShell source without treating generated C# or temporary build paths as the main interface.

The [project CLI](../PowerForge.Cli/Program.Command.PowerShell.Project.cs) exposes `init`, `analyze`, `explain`, `recommend`, `lock`, `restore`, `build`, `run`, `watch`, `test`, `pack`, `install`, and `diagnose` through `PowerShellCompilationProjectWorkflowService`. The [development guide](PowerForge.PowerShellCompilation.Development.md) covers executable run/watch, arguments, cancellation, and reviewed-lock boundaries. Project `pack` produces a qualified ZIP by default; `pack --format nuget` delegates to the existing Strict CLR library NuGet builder. The [library packaging guide](PowerForge.PowerShellCompilation.LibraryPackages.md) covers explicit metadata, qualification, local-feed consumption, and ABI baselines.

- [x] Add executable run to the existing project owner and thin CLI, preserving declared target, argument vectors, inherited stdin/stdout/stderr, exit codes, cancellation, and locks. Run checks inputs and the authenticated artifact inventory at the launch boundary; canceled/failed builds do not execute old output.
- [x] Add executable watch and incremental rebuild using the [existing artifact cache](../PowerForge.Compiler/Services/Compilation/PowerShellCompilationArtifactBuildCache.cs) and content fingerprints. Stop the preceding process tree before rebuilding, debounce rapid edits, recover after invalid source, and verify no-change reuse. Local script/resource bytes may change against a reviewed graph; dependency topology, providers, profiles, and target changes require explicit lock/restore. Development artifacts identify the reviewed baseline without labeling the edited source graph as fully reviewed.
- [x] Integrate the existing library NuGet builder with `project pack --format nuget` and reuse existing ABI-baseline checks. Require one tested Strict library, emitted source, explicit metadata, and the exact isolated restore lock. Preserve qualified ZIP delivery. Ordinary Windows net10.0/net472 consumers and a provider dependency consumer exercise the resulting packages.
- [x] Extend project explain/diagnose with [grouped diagnostics](PowerForge.PowerShellCompilation.ProjectDiagnostics.md) from canonical unit decisions and bound call links. Distinguish semantic, shaping, dependency, target, input, and integrity causes; preserve final rejection/retention and operation exit status. Retain exact available coordinates and mark synthetic call locations unavailable. Provider contracts flow through final explanation shaping. Diagnose still rejects missing or stale artifact evidence.
- [x] Give typed executable and Hybrid module PDBs stable `/_/src/<document-id>` paths with authored-source SHA-256 checksums. Remap Strict top-level sequence points from the compiler's synthetic entry wrapper to authored lines. `project debug-plan` verifies the current build receipt, artifact inventory, PDB, and source hashes before returning the source-file map; it does not itself prove an editor session.
- [x] Complete the [module consumer quickstart](PowerForge.PowerShellCompilation.ModuleConsumers.md) and qualify additional supported-host diagnostics. The same Hybrid sample passes project explain/test/diagnose and direct import on PowerShell 7.6.5/`net10.0` and Windows PowerShell 5.1.26100.9444/`net472`, with typed and retained commands plus manifest export filtering. The [library NuGet quickstart](PowerForge.PowerShellCompilation.LibraryPackages.md) and executable [run/watch quickstart](PowerForge.PowerShellCompilation.Development.md) remain separate. These Windows host checks do not qualify other platforms or source debugging.
- [x] Requalify the exact candidate: the canonical compiler gate passes 1,139/1,139 tests and the Strict corpus passes 6/6 Windows programs. The `net472` PowerForge.PowerShell and `net10.0` CLI Release builds have zero warnings or errors. The assessment records the run identities and limits.

**Exit gate:** the documented executable and module development paths cover init → lock → restore → run or test → edit → rebuild → diagnose → pack as applicable to each artifact. Their qualified cases cover argument quoting, redirected streams, cancellation, offline restore, stale-output prevention, cache invalidation, and diagnostic source-line accuracy. This gate does not claim an interactive source debugger.

An M29 standalone probe exposed a separate Windows long-path robustness gap: project-isolated restore found its packages, but the generated project build could not copy existing assets through 265–294-character package paths. Direct reviewed-lock build of the same source succeeded through a shorter generated path. Diagnose and fix the project-owned restore/build path before expanding the M28 development-loop claim to deep workspace locations; this does not invalidate the previously qualified bounded short-path cases.

## Milestone 29 — Broaden complete script and module coverage

**Status: Complete within the pinned local portfolio; distribution, provider, platform, and speed gates remain separate.**

**Outcome:** remove recurring semantic blockers so real functions in different modules and scripts compile and run with preserved behavior. This is a multi-wave coverage milestone; neither a PSSharedGoods-only count nor a three-workflow demonstration closes it.

- [x] Freeze the September 22 **196/282** PSSharedGoods packet and qualify its eight recent `-as` additions through original/generated module execution on PowerShell 7.6 and Windows PowerShell 5.1. These eight are part of the baseline, not new M29 gains.
- [x] Close the first Hybrid indexed-target wave without losing prior admissions: pinned PowerInfoblox moved **41/66 → 44/66** and PSSharedGoods **196/282 → 199/282** complete emitted functions. At that freeze, one new PowerInfoblox function had both-host original/generated execution; five other new methods were unexecuted. The optional AD-typed function stays hosted and its safe region survives. The corrected candidate passed 1,139/1,139 compiler tests and 6/6 Strict programs. This was the first required blocker family and **1/30** newly executed functions at that checkpoint.
- [x] Qualify the second Hybrid dynamic-format wave on two hosts. Pinned platyPS moved **20/40 → 22/40** complete emitted functions with no lost method; private `GetRange` matched original execution, while the potentially mutating `New-ExternalHelpCab` remains unexecuted. A public platyPS module workflow passed but its tested public command remains hosted. Rebuilt PowerInfoblox artifacts also qualified generated `Get-InfobloxNetwork` and `Invoke-InfobloxQuery` through an offline module workflow. The full gate passed 1,141/1,141 compiler tests and 6/6 Strict programs. Cumulative progress at that checkpoint was **4/30** newly executed functions across two module packets and two blocker families.
- [x] Qualify a pinned second Evotec full-module workflow through offline providers. Generated `Get-ComputerFirewall` and `Get-ComputerTime` matched the original PSSharedGoods module on both hosts across positive, repeated, empty and missing-data cases; `Get-WinADDSAGuid` remains unqualified after a zero-output exploratory probe. Focused tests passed 2/2 and the full gate passed 1,143/1,143 compiler tests plus 6/6 Strict programs. At that checkpoint progress was **6/30** newly executed functions across three module packets and two blocker families; this test-only wave added no language admission.
- [x] Pin a reproducible portfolio with source revision, archive/tree hash, license and redistribution disposition, loader/dependency closure, artifact kind, target framework, semantic profile, and per-function disposition. Include PSSharedGoods, PowerInfoblox, another unrelated Evotec module, at least two independent third-party modules from different scenario families, and one standalone script/application. PowerInfoblox, MIT-licensed PSScriptTools, and platyPS 0.14.2 have pinned, built, and executed packets. The unchanged external Fibonacci standalone application has functional original/generated proof on its claimed host; its repository has no identified license, so its source remains inspect-only and external. At that historical checkpoint, Apache-2.0 powershell-yaml 0.4.12 was pinned for read-only discovery, its top-level enum blocked all **14/14** functions on both targets, and binary-loader closure was outstanding. Current complete-module qualification is recorded in the whole-workflow ledger. The five-module, two-target [portfolio ledger](../Benchmarks/PowerShellCompilation/Corpus/m29-portfolio-ledger.net10-net472.json) now records the exact per-packet license/dependency and per-function dispositions; unknown or unpinned licenses remain explicitly non-redistributable. Existing external assessment packets remain candidates. Never import or execute third-party source during discovery.
- [x] Establish bounded source closure for the pinned PSScriptTools module-scope `Get-ChildItem -Exclude | ForEach-Object { . $_.FullName }` loader. The final two-target census discovers 73 source files and 109 functions, emits 22 complete methods, and retains fail-closed Strict behavior. Reviewed dependency locks and full-module builds on `net10.0`/`net472` support a deterministic public workflow. Eleven compiled native functions matched original execution on PowerShell 7.6 and 5.1, with positive and edge cases. The final canonical gate passed 1,143/1,143 compiler tests and 6/6 Strict programs. The [assessment](PowerForge.PowerShellCompilation.Assessment.md) records the command-resolution assumption, optional resources, exact gate evidence, and unqualified functions.
- [x] Settle the fourth-family native `@(foreach ...)` statement-array wave. Final-source offline original/generated PowerInfoblox and PSSharedGoods full-module probes match on PowerShell 7 and Windows PowerShell 5.1; the corrected five-packet, two-target census loses no previously emitted method. The first full gate failed five tests, including a real stable-vector region regression. After the selector correction, the replacement gate passed **1,145/1,145 compiler tests** and **6/6 Strict programs**. The [assessment](PowerForge.PowerShellCompilation.Assessment.md) records both runs and the exact final evidence.
- [x] Record same-input Hybrid census and canonical per-function blocker explanations for every packet, with complete emitted, retained, region-only, rejected, and input-failure counts. Keep a per-function ledger and classify co-blockers. Check each packet's previous disposition baseline, even when its aggregate count improves. The five Locksmith regression records represented one `Test-IsADAdmin` binary-surface error in the earlier baseline; its unchanged basic function now has a validated hosted disposition and the unsafe admin-check qualification probe is removed. The Scoop `Test-IsAdministrator` accounting correction retains an emitted method with no hosted command regions. The Hybrid-module binder now preserves native prefix regions and independently recovers Locksmith2 `Test-IssueExists`'s detached terminal region while leaving its unresolved authored type and whole function hosted; Hybrid executables remain without typed regions. The fresh read-only seven-workload assessment passes with zero per-unit regressions; it does not execute AD or installer paths. The historical exploratory Locksmith 31/44 versus current 13/44 gap was reproduced on the exact pinned source: 18 earlier native-bound methods had unresolved authored AD parameter types and are correctly retained under the later safety rule. The pinned baseline was 1/44. The final-source ten-census ledger records all 565 source functions on both targets, including complete, retained, region-only, rejected, input-failure, blocker and co-blocker counts; exact per-unit comparison found zero regression against the accepted packets. The canonical census owns those explanatory diagnostics, so a duplicate explain pass is not an additional acceptance gate.
- [x] Qualify recurring blocker families by the portfolio's shared semantic shapes, effects, ownership, and lifetime. The accepted local waves cover **30/30 distinct newly emitted and differentially executed complete functions** across four families: native indexed targets, dynamic format templates, bounded source closure, and native statement-array capture. The packet totals are PowerInfoblox 7, PSSharedGoods 7, platyPS 1, and PSScriptTools 15, so no module supplies more than half. The fixed same-input five-packet, two-target ledger has no lost previously emitted method. Partial regions and unexecuted emitted functions receive no count. The standalone workflow and portfolio records are documented below and in the assessment.
- [x] Prove at least **three complete module workflows**: one in PowerInfoblox, one in another Evotec module, and one in an independent third-party module, plus one standalone script/application workflow. PowerInfoblox's offline query workflow, PSSharedGoods' offline firewall/time workflow, and PSScriptTools' public compiled calls have both-host original/generated full-module evidence. A platyPS public import/metadata workflow also passed, but its tested public command is hosted and the compiled helper was invoked separately. The unchanged offline Fibonacci application now has a reviewed-lock Hybrid executable with one emitted native-bound `Get-Fibonacci` method; its original/generated success output and exit status match on the claimed generated `net10.0`/Windows x64 host. Its recursive calls take roughly 27 seconds in the generated executable versus under a second in the measured original PowerShell 7 run, so this is **functional coverage only**, with a specific M31 performance follow-up. The external source has no identified license and is not redistributed. The [assessment](PowerForge.PowerShellCompilation.Assessment.md) records exact provenance, manifest, runtime, and build limitations. The offline IPv4 candidate separately rejects nested `exit` during reviewed-lock packaging and remains unqualified; preserve the fallthrough/no-output distinction exposed by the Braille candidate. Use unchanged source, ordinary original/generated imports or launches, and deterministic offline providers for network, directory, WMI/CIM, or destructive actions. Compare values and CLR types, order/cardinality, relevant streams, state, errors, continuation, stopping, cleanup, and repeated calls on supported hosts. Do not run an untrusted or mutating administration path merely to increase a count.
- [x] Implement reusable contracts in the canonical parser → binder → bound IR → analysis → lowering → backend owners. Preserve safe Hybrid fallback and fail-closed Strict admission. Claim runtime-free growth only after a separately qualified complete Strict artifact; do not add source-name policy or emitter-side eligibility rules.
- [x] After each wave, rerun the fixed portfolio, focused differential tests, and canonical compiler gate. Show no loss of any previously qualified function or workflow, reconcile explain/diagnose with executed artifacts, and record unresolved co-blockers. Review hard-to-observe semantic changes before closure. The final-source gate passed 1,145/1,145 compiler tests plus 6/6 Strict programs; the [assessment](PowerForge.PowerShellCompilation.Assessment.md) records exact hashes, focused 5/5 proof, the independent review, and the local-only limits.

**Exit gate:** the pinned portfolio has at least 30 new, differentially executed complete functions across at least three module packets and four recurring blocker families, with one third-party module and PowerInfoblox represented; three module workflows and one standalone workflow pass on their claimed supported hosts; and every earlier pinned per-function disposition either remains valid or has a documented, validated correction. The former **226/282 PSSharedGoods** target remains a useful same-input trend, not the sole M29 completion gate. If a selected packet cannot be safely executed, replace it for execution qualification through a reviewed, re-pinned portfolio revision and show both old and new baselines. Keep inspect-only external sources external when their licenses do not permit redistribution. Counts do not imply general PowerShell compatibility, runtime-free execution, or speedup.

## Milestone 29a — Make ordinary PowerShell forms useful

**Status: Partial; complete ordinary workflows are the active slice.** The earlier Windows launcher/diagnostic and Unix packaging corrections are integrated, with their Full and affected-case evidence kept at the recorded candidates. The current portfolio still requires one stable candidate and the remaining whole-artifact qualification. M29 proved bounded real-workload gains, but that does not mean a familiar cmdlet name works in every form. The recorded one-function Hybrid build showed that the module quickstart's `Get-Date -Format yyyy` sits inside an emitted CLR method with a hosted command region. Literal-format binding makes a qualified call, or an unqualified host-free Strict call, runtime-free. In a Hybrid PowerShell host, an unqualified command still respects aliases, functions, imports, and session command precedence; its name alone cannot authorize a direct CLR rewrite.

The November 19 external packet qualifies five of seven complete workloads:
the ten-function GitHub helper library, four-function PowerShell installer and
24-function Scoop installer, GetBIOS and Autopilot. All required owned bodies emit complete CLR methods, with
26 scenarios across Original/Built/Installed and compiler input withdrawn during
artifact observation. The installer adapters preserve native advanced-script or
documented downstream entry binding. Exact payloads use loopback transport;
real extraction, installed PowerShell execution, Windows shim dispatch, file
locks, controlled failure and process-local registry replacements bound the
qualified application paths. GetBIOS adds all four compiled vendor helpers,
report files, remote dispatch and provider-failure handling with owned provider
boundaries. Autopilot executes its delivered public native-entry factory with
owned CIM sessions, pipeline input, CSV append, partner fallback and failure
recovery; console execution covers startup/help. Its explicit `net10.0` Windows
x64 artifact has a complete advanced root even though the default census,
without an explicit runtime contract, remains 0/1. Two workloads have no complete contract. This
does not qualify global installations, MSI branches, Unix shim execution,
arbitrary application entry forms or runtime-free Hybrid behavior.

The next frontier contains 71 retained Gallery units: 31 Pester, 30 PSFramework
and ten in the other modules. Keep module-dependent executable callback owners,
unsupported child bodies, nested alias callbacks, alias functions with local
types or `clean`, and broader type-registration programs guarded until their
native ownership and failure semantics have pinned proof. Locksmith and
Locksmith2 still need complete owned-function and execution-scenario contracts;
their current 18/45 and 79/108 emitted-unit censuses do not qualify AD workloads.

The [observed support-gap inventory](PowerForge.PowerShellCompilation.SupportGaps.md) separates the final pinned module census, concrete blocked forms, and deliberate hosted boundaries. It is the starting evidence for this milestone; its affected-unit totals are not promised unlock counts.

**Outcome:** make common, reachable script forms compile without changing their observable behavior. Track a command by its invocation shape, result type, effects, mode, and resolution context. Distinguish a runtime-free operation from a generated C# method that still invokes PowerShell, and from an entirely retained function. Do not promise a CLR rewrite of arbitrary cmdlets or treat a whole-method emission count as proof that commands inside it are native.

- [x] Build a compact support matrix from parser/binder results and same-input explanations of all five pinned modules. The October 3 [two-target ledger](../Benchmarks/PowerShellCompilation/Corpus/m29a-qualified-portfolio.net10-net472.json) covers all 565 stable function IDs per target: 545 emitted on net10.0, 542 on net472, and zero unaccounted method or retained-region losses. The [inventory](PowerForge.PowerShellCompilation.SupportGaps.md#october-3-pinned-portfolio-and-ordinary-script-forms) separates authored shape, identity, cardinality/effects, Hybrid/Strict disposition, and provider boundaries. Three ordinary standalone forms demonstrate direct Strict admission versus hosted Hybrid shaping and Strict rejection. Census counts do not count newly executed functions.
- [x] Qualify the richer script invocation owner before expanding command admission. Both Windows hosts preserve four binding/live-storage/context cases and a validation rejection through native script callback dispatch; direct PowerShell.AddCommand(CommandInfo) was rejected as a design because it changes basic script binding. This fixture-only foundation adds zero emitted functions. See m29a-native-script-entry-owner.json.
- [x] Connect the native script owner to canonical root lowering with authored AST positions and live native storage. Actual emitted C# passes four original/generated cases plus validation rejection on both hosts. Internal lowering only: 8/8 focused checks, 5/5 existing Hybrid entry checks, 1/1 Strict executable sibling and net472 build passed, with independent read-only review. No new artifact admission or coverage gain. See m29a-native-script-root-lowering.json.
- [x] Qualify the shared native script-entry runtime's source identity, authorization and lazy binding. Native discovery and decoded-source SHA256 precede fresh callback installation; ordinary script invocation authorizes once and rejected invocation performs no attribute/default/body effects. Final 11/11 focused checks include generated roots and basic-function siblings on both Windows hosts; independent read-only review found no actionable issues. Executable admission/launcher and broader system-policy qualification remain open. See m29a-native-script-entry-policy.json.
- [x] Admit the bounded native script root in Hybrid executable explain/build and launch on explicit Windows x64/net10 targets. Exact authored source, native parameter binding/authorization and reviewed payload locks are retained. A synthetic artifact matches defaults, validation, loops, outputs and failures; unchanged MIT-licensed external Baklava emits one root method and matches 21 original/generated offline records with `Write-Output` hosted. Final targeted artifact/adjacent checks and net472 owner build pass. No module-function gain; source/declaration closure, broader commands, caller context, lifecycle, other hosts and system policy remain open. See m29a-native-script-artifact.json.
- [x] Admit ordinary `Write-Host` as a PowerShell-routed command inside that same bounded native-root owner. The unchanged MIT-licensed Quine script emits a compiled root and matches original/generated Windows x64/net10 stdout, stderr and exit code; its format argument stays hosted. A compiled `for` loop interleaves six host/success records in original order. Focused explain checks retain redirected `Write-Host` and `Write-Warning` roots; 11/11 affected checks and final rebuilt artifact probes pass. No direct CLR cmdlet translation or full stream/shadowing claim follows. See m29a-native-script-writehost.json.
- [x] Admit ordinary top-level function declarations inside the bounded native script root through the existing native nested-function owner. The synthetic Windows x64/net10 artifact executes `Invoke`, `Get-A`, and `Get_A` at their authored positions, preserving parameter binding and original/generated output for omitted and explicit arguments. The affected suite passed 23/23, including the separate Strict reserved-name guard; net472 owner build passed. Unsupported nested `exit`, late declarations and function-drive mutation stay hosted. This code slice added no named-module function. See m29a-native-script-declarations.json.
- [x] Qualify an unchanged offline declaration-bearing application on the claimed generated host. The pinned external Fibonacci script's root and helper both emit under explicit Hybrid Windows x64/net10; its reviewed-lock artifact registers the helper and executes a native `foreach`. Original/generated stdout bytes, stderr and exit match. Strict rejects both units. The source remains external because its pinned repository has no identified license; one generated run took 28.605 seconds, so no speed claim follows. See m29a-native-script-declarations-external.json.
- [x] Admit direct `Write-Warning` in the bounded Hybrid native root as a PowerShell command region. Generated Windows x64/net10 artifacts match ordinary PowerShell warning/success output in a compiled loop and preserve an authored same-source `Write-Warning` function shadow. Two focused artifact checks, eleven retained-root rejection cases and the net472 owner build pass. Warning common parameters/preferences, imported command shadows and broader hosts remain open. This adds no named-module function. See the assessment's native script-root warning section.
- [x] Admit the adjacent direct verbose, debug, information and error commands through the same bounded hosted-region owner. A generated Windows x64/net10 executable matches explicit verbose/debug/information action output interleaved with compiled-loop success records. A separate artifact matches nonterminating `Write-Error` continuation and `-ErrorAction Stop` exit/no-later-output. These are hosted commands inside emitted roots, not runtime-free cmdlet translations or named-module gains. Broader preferences, record identity, imported shadows, redirection and target hosts remain open. See the assessment's native script-root stream section.
- [x] Characterize the existing native script-root `return` route before widening it. A reviewed-lock Windows x64/net10 artifact emits a compiled root and matches ordinary `pwsh -File` for empty and scalar early returns through `finally`, plus fallthrough, across four parameter cases. The nested-`exit` rejection sibling still passes. This is synthetic contract proof, not an unchanged application or a general return/exit guarantee; see the assessment's native script-root return section.
- [x] Admit one ordinary terminal `ForEach-Object { ... }` process pipeline through the existing native command-region owner in a Hybrid Windows x64/net10 executable root. The unchanged external FizzBuzz application executes a compiled root assignment followed by the PowerShell-owned process pipeline; original and generated launches match 100 output records and exit. A synthetic artifact preserves zero/one/many records and a pipeline mutation observed by a later compiled statement. The compiler retains other parameter sets, nonlocal transfers, downstream stages and a same-source command shadow. Strict stays closed. This is root composition, not CLR translation of `ForEach-Object` or a named-module gain; see the assessment's native script-root pipeline section.
- [x] Qualify a terminal direct `Where-Object { ... }` stage and the observed `Where-Object { ... } | ForEach-Object { ... }` composition in the same Hybrid native-root owner. The unchanged external 100-doors script emits one root and matches 100 original/generated offline records, including in-memory mutation and output order, on Windows x64/net10. A focused artifact covers terminal-filter zero/many output, filter/map composition and state read after the pipeline. The complete command pipeline remains PowerShell-owned. Scoped/conditional same-source shadows, other parameter sets and stage layouts stay hosted; Strict and other hosts are not claimed. This adds no named-module function; see the assessment's native script-root composition section.
- [x] Qualify a direct property comparison before bounded utility stages and the common `Group-Object`/`Sort-Object`/`Select-Object` projection path in the same Hybrid native-root owner. Unchanged external Two-sum and Longest-string scripts both emit and execute roots with byte-matching original/generated stdout and empty stderr on Windows x64/net10. A focused artifact checks filter cardinality, multiple input groups, calculated projection and output after capture; guarded splats, common-parameter writeback, mutation, nonlocal transfers and same-source shadows remain hosted. A later focused artifact covers stopping for one mutating `Where-Object` filter before `Select-Object -First 1`; other effectful producers still need proof. Complete pipelines stay PowerShell-owned, Strict rejects the isolated pipeline and no named-module method is gained. See the assessment's property-filter/projection section.
- [ ] Expand the [Hybrid executable entry contract](PowerForge.PowerShellCompilation.HybridEntryContract.md) beyond the bounded native and scalar routes. Qualify dependency/source closure, broader command resolution, caller identity, wider success/error/other streams, return forms beyond the bounded early-return case, `exit`, stopping/cleanup and repeated invocation before routing more top-level statements to CLR. Keep unsupported roots hosted, Strict fail closed, and root counts separate from named-function emission. Do not infer support from a hosted Package launch.
- [x] Prove the first private Hybrid root path for one directly invoked, qualified `Get-Date` or `ConvertTo-Json` command with literal or prebound string arguments and no source declarations or transfers. Same-input explain/build now mark that root emitted; ordinary `pwsh -File` and generated `net10.0` launches matched omitted and explicit date formatting, omitted string binding, and the invalid-date exit/no-success result on Windows x64. The compiled root still calls a hosted PowerShell command region. Other commands, arbitrary statement forms, script blocks, richer parameter metadata/types, lifecycle transfers, other streams, dependency declarations, and other generated hosts remain on the open entry-contract item above.
- [x] Extend that scalar private root to an ordered sequence of the same direct qualified commands. A three-command date/JSON/date script emits one root method with three hosted command sites; same-source original/generated `net10.0` launches match omitted and explicit inputs, output order, and invalid-date continuation on Windows x64. Only the first command may read a prebound string parameter: an earlier `-OutVariable` can change it before a later command runs, and the generated frame does not yet transfer that state. A focused explanation keeps that rebinding case hosted. Explain and built disposition agree. At this scalar-route checkpoint, a root containing `Write-Output` remained hosted; the later source-locked native-root route qualifies that command separately. Neither route admits arbitrary multi-statement scripts, variable transfer, pipelines or a runtime-free command.
- [ ] Measure the CleanupMonster explain path before prioritizing another broad census: one earlier same-input `net10.0` explanation took roughly 16 minutes, and the final indexed-map five-packet check took 12m56s for CleanupMonster while other explanations and focused work also used this machine. Neither is a controlled baseline/candidate pair; compare the same source under matched load before attributing a performance regression.
- [x] Distinguish an immediate nested catch's `$_`/`$PSItem` from a switch item. Both-host original/generated artifacts preserve the caught error; post-catch item reads remain hosted. `Resolve-Encoding` now exposes its object-valued condition without a false switch-item diagnosis. This adds no pinned-module coverage count.
- [x] Qualify bounded runtime-valued exact switches through the invocation owner. Unchanged offline `Convert-ExchangeSize`, `Resolve-Encoding`, and `Convert-Color` now emit and match original/generated execution on PowerShell 7 and 5.1. Probes cover parameter removal/recreation, empty and multi-valued adapted member results, null/scalar/collection input, matching order, case sensitivity, per-clause item conversion and mutation, current-item/iterator restoration, and direct/callback transfers. Strict stays closed. Independent review found and reproduced a compound-pipeline array-record defect; the corrected binder keeps unqualified command conditions hosted rather than collapsing their success records. Same-input PSSharedGoods `net10.0` rises 222/282 → 225/282 without lost methods or retained regions. This does not refresh the full `net472` packet or five-module total.
- [x] Qualify the same runtime-value owner in an independent module. Pinned unchanged PSScriptTools `New-CustomFileName`, `New-ANSIBar`, `Format-Value`, and `Format-String` now emit and match original/generated mini-module execution on both Windows hosts, including nested switches and multiple pipeline records. The affected full `net10.0` packet rises 59/109 → 63/109 with all 121 unit IDs and no lost methods or regions. Focused checks passed 4/4 in 28 seconds. This test/fixture wave changes no compiler source, adds no broad lifecycle guarantee, and does not refresh the five-module or full `net472` census. Randomized modes and unexecuted neighboring functions are not qualified by this evidence.
- [ ] Extend switch support only for a reachable workflow beyond that bounded contract. Regex/wildcard/file forms, effectful labels, labeled transfers, broader command-result clauses and compound pipelines need separate matching, success-record capture, state, and transfer proof. Error-path and nested-switch restoration and conversion-error source positions were reviewed statically but are not new artifact execution claims. Keep those limits explicit; use the existing host owner rather than assuming a familiar member returns one string.

**Exit gate:** the support matrix and explain output agree with executed artifacts; the quickstart's formatted-date function executes as an emitted method with any hosted command boundary stated explicitly, and a separately qualified form proves runtime-free formatting if that is claimed; at least two unrelated pinned module workflows and one ordinary standalone script demonstrate the selected common forms on their claimed hosts; and same-input per-function comparison shows no unaccounted loss. If the formatted-date function remains entirely hosted, this milestone stays open with the specific blocker recorded. Remaining common gaps have named semantic or provider blockers and a priority based on real workload impact. This milestone adds no general cmdlet-compatibility or performance claim.

- [x] Prove stopping for the admitted `Where-Object { ... } | Select-Object -First 1` executable shape with a mutating filter. An emitted Windows x64/net10 root and ordinary `pwsh -File` leave the same script-local mutation trace after first-record selection. The full pipeline remains PowerShell-owned. Arbitrary producers, cleanup/error paths, other hosts and runtime-free projection remain open; see the assessment's effectful-filter stopping section.

Two additional pinned third-party packets extend the evidence beyond the five-module portfolio. PowerShellForGitHub's helpers emit 10/10 complete methods after exact SDK `InvocationInfo` native binding; the unchanged logging function matches an offline original on both Windows hosts. Scoop's installer source emits 23/24 methods; four unchanged safe helpers match offline, and `Exit-Install` remains hosted for caller/process transfer semantics. Neither full client nor installer operation was executed. At that earlier checkpoint, the fixed portfolio was 544/565; the October 3 consolidated snapshot above supersedes that total. See the [invocation-metadata](../Benchmarks/PowerShellCompilation/Corpus/m29a-invocation-metadata-comparison.json) and [Scoop](../Benchmarks/PowerShellCompilation/Corpus/m29a-scoop-safe-helpers.json) records.

- [x] Qualify the bounded root-manifest authored-class chain for Hybrid native binding. The catalog reads only contained, copied-adjacent `ScriptsToProcess` class declarations after dependency locking, hashes and parses the same bytes, removes ambiguous names, and leaves Strict closed. Both-host generated modules preserve class-array parameter and `OutputType` identity across forced reimport. One unchanged Locksmith2 `Test-IssueExists` function and `LS2Issue` class execute offline with matching original/generated results on PowerShell 7/net10 and Windows PowerShell 5.1/net472. The same-input Locksmith2 census rises 38/100 to 75/100 with no lost method; at this first checkpoint, 36 of the 37 additions were analysis gains only. See the [per-function comparison](../Benchmarks/PowerShellCompilation/Corpus/m29a-authored-class-comparison.json).
- [x] Expand authored-class execution proof across safe representative consumers. An unchanged-source nine-method Locksmith2 mini module loads all three manifest classes in authored order; eight of the 37 newly emitted functions now match original/generated offline data workflows on both Windows hosts, including two forced imports, output cardinality, warning/return, overrides, flag mutation and filtered records. Strict rejects all nine mini-module units. The [execution record](../Benchmarks/PowerShellCompilation/Corpus/m29a-locksmith2-offline-data-workflows.json) pins the observations. This is class-instance behavior with the AD-backed constructor bypassed, not full module or directory qualification.
- [x] Classify the residual Locksmith2 methods and execute four more safe template projections on both Windows hosts. Direct offline proof is 12/37 new methods; the [projection record](../Benchmarks/PowerShellCompilation/Corpus/m29a-locksmith2-four-template-projections.json) partitions the remaining 25 into four offline-state candidates, eight CA/provider consumers, nine identity/ACL consumers, one group expander and three public scanners. Strict rejects all four additional units.
- [x] Qualify all four offline-state Locksmith2 candidates through in-memory store and authored helper/data closure on both Windows hosts. Direct offline proof is now 16/37 newly emitted methods, with Strict closed. The [state and risk record](../Benchmarks/PowerShellCompilation/Corpus/m29a-locksmith2-offline-state-and-risk.json) pins exact results and limits; no AD-backed constructor, live provider or full-module behavior is implied.
- [x] Qualify one provider-bearing Locksmith2 path without contacting an external host. The unchanged `Set-CAWebEnrollmentEndpoints` emits a compiled method and invokes the retained `Get-WebEnrollmentEndpointStatus` helper against an owned loopback HTTP server on both Windows hosts; the [record](../Benchmarks/PowerShellCompilation/Corpus/m29a-locksmith2-loopback-endpoint.json) pins the exact output and a Windows PowerShell 5.1 `System.Net.Http` loading prerequisite. Direct offline proof is 17/37 new methods; HTTPS authentication and real CA behavior remain open.
- [x] Qualify two PSCertutil-backed Locksmith2 flag setters with owned command stubs. `Set-CAEditFlags` and `Set-CAInterfaceFlags` emit complete Hybrid lifecycle methods and match unchanged originals on both Windows hosts for true/false flags, empty results, provider failure, non-CA filtering, call order and object identity. Strict rejects both units; [evidence](../Benchmarks/PowerShellCompilation/Corpus/m29a-locksmith2-offline-ca-flags.json) records the exact boundary. Direct offline proof is 19/37 new methods, with no real CA or PSCertutil execution.
- [x] Qualify unchanged Locksmith2 cached group expansion through its real authored helper, class constructor and issue cloning on both Windows hosts. The in-memory principal cache exercises default, `-IncludeGroup`, empty, user and missing-principal branches with zero directory calls; [evidence](../Benchmarks/PowerShellCompilation/Corpus/m29a-locksmith2-offline-group-expansion.json) records exact identity, output and Strict limits. Direct offline proof is 20/37 new methods; LDAP cache misses and real directory membership remain open.
- [x] Qualify a four-function CA-provider batch with owned audit, extension, role and principal-resolution commands. Both-host original/generated artifacts agree on positive, weak, empty, filtered and terminating-provider-error paths; [evidence](../Benchmarks/PowerShellCompilation/Corpus/m29a-locksmith2-offline-ca-provider-batch.json) records the exact output and the authored `Set-CADisableExtensionList` catch defect. Strict rejects all four units. Direct offline proof is 24/37 new methods, without a real CA or directory lookup.
- [x] Qualify four CA-role classifiers through the unchanged principal conversion, dangerous/low-privilege classification, principal definitions and cached group expander. The [offline role record](../Benchmarks/PowerShellCompilation/Corpus/m29a-locksmith2-offline-ca-role-classification.json) proves matching original/generated results on PowerShell 7/net10 and Windows PowerShell 5.1/net472, including safe-principal exclusion, cached group-member inclusion, object identity and zero directory calls. All four role methods are native-bound in Hybrid and rejected by Strict. Direct offline proof is 28/37 new methods; live directory and real CA behavior remain open.
- [x] Qualify `Set-CAComputerPrincipal` and `Set-Owner` through owned offline search/resolution boundaries. The [computer and owner record](../Benchmarks/PowerShellCompilation/Corpus/m29a-locksmith2-offline-computer-and-owner.json) proves both-host original/generated equality for found, missing, no-hostname and failing GC search plus raw/SDDL/absent owner cases. Strict rejects both mini modules. Direct offline proof is 30/37 new methods; real AD and NTAccount translation remain open. The same record isolates a PowerShell 7 `ActiveDirectorySecurity.Access` host-member gap that prevents claiming ordinary positive ACL-setter coverage there.
- [x] Qualify the four editor/enrollee setters with real in-memory ACEs on Windows PowerShell 5.1/net472 and compare each host against its own original. The [host-limited record](../Benchmarks/PowerShellCompilation/Corpus/m29a-locksmith2-host-limited-acl.json) proves dangerous and low-privilege classification, deny/safe exclusion and cached group expansion on 5.1; PowerShell 7/net10 matches the pinned source's empty `.Access` result, which is not positive ACL coverage. All four Hybrid setter methods emit; their ACE predicate helpers were hosted at this checkpoint and were qualified later. Strict rejects the fixture. Keep the both-host substantive count at 30/37; these four are separately qualified on 5.1 only.
- [x] Resolve the four inherited census assertion failures against the current compiler contract. Hybrid self and mutual recursion are emitted with runtime-routed calls; same-line attribution retains only the unsupported map function. An obsolete test that compared incompatible recursion modes was removed because the contract suite already enforces fail-closed baseline comparability. The focused census/coverage/contract selection passes 33/33; the historical 41-test selection was not rerun.
- [x] Qualify selected safe, substantive paths of all three public Locksmith2 scanners. The [offline scanner record](../Benchmarks/PowerShellCompilation/Corpus/m29a-locksmith2-offline-public-scanners.json) shows unchanged ESC8, ESC5o and SchemaV1 entry methods emitting native-bound Hybrid lifecycles and producing matching real `LS2Issue` records on both Windows hosts. Repeat-store observations expose an authored ESC8 duplicate-key defect without attributing it to compilation. Both-host substantive proof reaches 33/37 new methods; four ACL setters have positive Windows PowerShell 5.1 proof only. Strict rejects both scanner fixtures.
- [x] Admit the exact borrowed `ActiveDirectoryAccessRule` parameter and array type on target-qualified native Hybrid methods. Both unchanged Locksmith2 ACE predicates now emit and match original/generated offline results on PowerShell 7/net10 and Windows PowerShell 5.1/net472 for five real in-memory ACEs, pipeline and direct array calls. A same-input Locksmith2-only assessment rises 75/100 to 77/100 with zero lost dispositions; the older seven-workload total is not refreshed. Focused 2/2 and existing sibling 2/2 tests, both target builds, Strict rejection and one independent read-only review support the [evidence record](../Benchmarks/PowerShellCompilation/Corpus/m29a-locksmith2-borrowed-ace-methods.json). This is two additional methods outside the earlier 37 authored-class gains; their 33/37 both-host proof count does not change. No broad test gate was needed for this narrow type boundary and its direct artifact proof.
- [ ] Resolve the PowerShell 7 `ActiveDirectorySecurity.Access` source/host prerequisite before claiming positive ACL coverage there; do not add fixture-only members and call the ordinary source qualified. Establish AD-backed constructor, dependency closure, other scanner techniques and collision behavior before any full-module claim. Preserve Strict rejection of runtime-authored classes.
- [ ] Treat the seven-workload [frontier](../Benchmarks/PowerShellCompilation/Corpus/m29a-authored-class-comparison.json) as a priority map, not an unlock forecast. After authored types, choose a specific safe unsupported-syntax or typed-scriptblock family with real offline callers; inspect newly exposed co-blockers before promising coverage. Preserve the existing caller/process `break` and `exit` hosted boundary for Scoop and GetBIOS until transfer, errors and cleanup are qualified without running installer, hardware or admin operations.

### Strict NativeAOT data-processing scripts

Three unchanged scripts now build and run under the Strict NativeAOT target
on Windows x64 and Linux x64. The source survey started with zero admitted
scripts in the selected three. The work admits typed pipeline capture or
return, bounded property projection, recursive file and explicit-header CSV
input, and local advanced-function records with early stopping. The pinned
PowerShell 7 profile also covers `clean`. The [coverage report](PowerForge.PowerShellCompilation.Coverage.md#strict-nativeaot-data-processing-scripts)
records the source pin and observed paths.

Strict executables can compose two local advanced stages with exact typed
binding. The pinned hosts cover synchronous delivery, stage-local state,
early stop, and error propagation. PowerShell 7.6.6 also covers source-order
cleanup of each started stage. Longer chains and typed capture of composed
results remain open.

## Milestone 30 — Qualify distribution, providers, and platforms

**Status: selected public distribution gates complete; broader platform work remains partial.** The coordinated signed [v3.0.169 release](https://github.com/EvotecIT/PSPublishModule/releases/tag/v3.0.169) identifies source `7ff791c1e5737519a4751538f3cdb0b4dfda1430` after [PR #1090](https://github.com/EvotecIT/PSPublishModule/pull/1090). Independent public verification covers all 12 release-set NuGet packages and their GitHub counterparts: 1,168 non-signature entries match. The finalized Gallery module has 81 payload files, 71 valid DLL/script/manifest signatures and the recorded 209 cmdlets/eight aliases. Independently built Gallery and NuGet engine containers differ in whole-file identity while their compared methods, metadata, resources and initialized data agree.

Actual public Linux 3.0.168 → 3.0.169 → 3.0.168 qualification passes the framework-dependent, bundled self-contained and trimmed profiles through 27 canonical operations. Installed executables retain `0755`, return `7`, and reject payload mutation without changing the qualified package. The disposable runtime-absent UbuntuBase control refuses the framework-dependent artifact as expected and executes both selected self-contained artifacts; its image, mount, loop and owned process are removed.

Actual public Windows Server 2025 tool/module/five-package-consumer/native upgrade and rollback also pass. Fresh PowerShell 7.6 and Windows PowerShell 5.1 processes compile and execute; ordinary `net10.0`/`net472` consumers restore and rebuild. Saved compiled installations preserve independent old/new behavior and refuse stale or altered state. The trimmed canonical lifecycle executes without shared runtime lookup. With long paths disabled, the deep Install control refuses the 304-character executable/296-character working directory before creating an installation or altering qualified state. The target is an existing server with isolated task prerequisites, not a disposable clean image; its policy, default runtime state and pre-existing session are preserved, and its task files/processes are removed.

The [public 3.0.168 ledger](../Benchmarks/PowerShellCompilation/Corpus/m30-public-distribution-3.0.168.json), [October 12 platform ledger](../Benchmarks/PowerShellCompilation/Corpus/m30-platform-distribution-2026-10-12.json), signed local-feed 3.0.154 lifecycle and four directly signed Windows profiles retain their earlier package/candidate scopes. Public 3.0.169 closes the selected permission/runtime-package/deep-path delivery continuation; those historical observations are not relabeled as later public proof. Routine Fast and deliberate Full compiler lanes likewise retain their dated qualification identities.

Remaining work:

- [ ] Qualify additional physical RID/deployment profiles for an actual consumer need. Intel macOS, Linux Arm64, Windows Arm64, and unqualified deployment forms retain experimental status. The Apple Silicon Strict framework-dependent and NativeAOT targets have local target-host proof. Public delivery qualification for those Apple Silicon builds remains open.
- [ ] Repeat installation and upgrade/rollback on a disposable clean Windows image before claiming that environment. Existing-server and runtime-absent filesystem controls do not establish clean-image reinstallation.
- [ ] Perform broad management and the disposable management-target reboot/reconnect gate only within its separately authorized lifecycle. Keep parser/metadata inspection distinct from provider execution and live effects.
- [ ] Repeat host-servicing qualification when another PowerShell patch changes the native-function/statement-error bridges; retain actionable refusal or authored fallback for unsupported private APIs.

**Exit gate:** every advertised profile has an obtainable release set, clean install/upgrade/rollback and executed workload evidence. Completed selected profiles do not promote untested physical hosts or deployment forms. Missing optional profiles narrow the matrix.

## Milestone 31 — Accelerate proven workflows

**Status: measured on three qualified Hybrid workflows.** Build `e2a7e7428`
completed 20 alternating source and installed-artifact process pairs per CPU
group on Windows x64 with PowerShell 7.6.6. Each warm process ran three
warmups and ten samples. Each sample repeated both declared cases 20 times.
Import validation compared exported command names. Warm validation compared
both declared cases on every sample. The table gives the range across the
two CPU groups. Sampled workstation CPU load ranged from 8% to 82% during
this run. Higher throughput and lower allocations favor the artifact.

| Installed Hybrid workload | Median warm throughput vs. source | 95% lower bound | Warm allocations vs. source | First import p95 budget |
| --- | ---: | ---: | ---: | --- |
| DSCParser `ConvertTo-DSCObject` | 0.724–0.754× | 0.700–0.736× | 1.459× | Passed on both groups |
| MarkdownPS `New-MDTable` | 0.578–0.608× | 0.548–0.568× | 1.244× | Passed on both groups |
| PSSharedGoods `Convert-CountryCodeToCountry` | 0.457–0.488× | 0.439–0.458× | 1.035× | Exceeded on both groups |

The same DSCParser cases on the starting build `8c7066005` measured
0.147–0.150× warm throughput and 4.208× warm allocations. The three workloads
still fall below the 0.90× lower-bound requirement. DSCParser and MarkdownPS
exceed the 1.10× warm allocation ceiling. PSSharedGoods imports measured
1,687–1,928 ms p95 against budgets of 608–643 ms.

On the same pinned PSSharedGoods source, build `c9a5edec0` delivered a
413,485-byte module script. The earlier generated script was 6,264,077
bytes. Guarded functions now read the authored document already embedded in
the assembly. The installed artifact passed both declared cases. A separate
five-pair comparison of builds `1314bf244` and `b40d6cf4b` on one CPU group
measured median PSSharedGoods first import of 1,763 ms and 1,609 ms,
respectively.

Build `4f6612832` resolves guarded registration and its detached input checks
through the artifact's own runtime. This avoids picking up a same-named helper
from an already loaded module. All three installed workload comparisons passed.
In five alternating pairs on one CPU group during compiler correctness checks,
median PSSharedGoods first import was 1.62 s on `de2fc7e52` and 1.18 s on
`4f6612832`.

The source-relative rerun on `07765903e` completed all 240 processes on
PowerShell 7.6.6, with 20 alternating source and artifact pairs per workload
on each CPU group. The host reported 32–100% processor load across the run.

| Workload | 95% lower warm throughput bound | Warm allocations relative to source | First import budget |
| --- | ---: | ---: | --- |
| DSCParser `ConvertTo-DSCObject` | 0.703–0.747× | 1.404–1.406× | Passed on one group |
| MarkdownPS `New-MDTable` | 0.537–0.595× | 1.130× | Passed on one group |
| PSSharedGoods `Convert-CountryCodeToCountry` | 0.609–0.848× | 1.019–1.020× | Exceeded on both groups |

All three workloads fell below the 0.90× warm-throughput floor. PSSharedGoods
met the allocation budget. Its first import measured 2,044 and 3,028 ms p95
against budgets of 991 and 1,209 ms respectively. Those absolute budgets, and
the earlier 608–643 ms, were supplied per run without a recorded source
baseline. Later runs use the source-relative import budget above. The Hybrid performance
gate remains open.

Warm stack samples on build `07765903e` and PowerShell 7.6.6 locate different
costs in two of the fixed workflows. In DSCParser, converting script blocks
to delegates appeared in 72% of sampled source execution and 66% of sampled
Hybrid execution within the workload bodies. The pinned oracle observes a new CLR
method for each delegate literal, so sharing a delegate would change
behavior. In MarkdownPS, hosted command regions appeared in 48% of sampled
Hybrid execution. Within the same samples, the native stringification and
join calls appeared in 9% and 4%, respectively. These are inclusive
stack samples and can overlap.

Build `70a5b874e` calls the native string operations directly, shares the
captured execution frame with statement error handling, and reads and writes
synthetic iterator slots through the SDK's tuple properties. All three
installed workloads matched the declared source cases. In five alternating
build pairs per workload on one CPU group, MarkdownPS allocated 1.8% less
than `07765903e`. The median warm-throughput ratios against the earlier
build were 1.00× for MarkdownPS and DSCParser and 0.94× for PSSharedGoods.
PSSharedGoods first-import time had a median ratio of 0.47×, with individual
ratios from 0.37× to 1.46×. The source-relative performance gate still
requires a qualifying run.

Build `988cdfcc9` sends records to the existing PowerShell output pipe when
the compiled body uses its invocation's own success sink. Captures and
other sinks still use the pipe adapter. Installed parity held for all
three workloads. Five alternating pairs on one CPU group gave PSSharedGoods
a median warm-throughput ratio of 1.21× relative to `70a5b874e`, with
individual ratios from 0.88× to 1.96×. In a separate five-pair comparison
against source on the same group, median warm-throughput ratios were 0.73×
for PSSharedGoods, 0.67× for MarkdownPS and 0.80× for DSCParser. Median
allocations relative to source were 1.02×, 1.11× and 1.40×, respectively.

Build `c60eded04` preserves the source compiler's optimized local reads at
hosted pipeline inputs. The three installed workflows still match their
declared source cases. Two exploratory comparisons with `988cdfcc9` each
used five alternating process pairs per workload on one CPU group, reversing
the starting build in the second run. Median warm-throughput ratios were
0.97× and 0.99× for PSSharedGoods, 1.01× and 1.04× for MarkdownPS, and
0.94× and 1.02× for DSCParser. These comparisons leave the source-relative
performance gate open.

Build `94549334c` reuses the declaration generated at build time when it
installs Hybrid function callbacks. It compares the complete declaration
loaded by PowerShell before attaching the callbacks. The native SDK still
binds parameters and compiles the declaration. All three installed workflows
matched their declared source cases. Two five-pair comparisons with
`c60eded04` on one CPU group used opposite starting orders. Median
first-import allocations fell 2.5% in both PSSharedGoods runs and 3.8–4.2%
for MarkdownPS. DSCParser was within 0.1%. PSSharedGoods median first-import
times were 0.95× and 0.94× the previous build, with individual ratios from
0.74× to 1.17× across the two runs. MarkdownPS median warm throughput was
1.02× and 0.84× the previous build. The source-relative gate remains open.

Build `48516e8d8` allocates failure tracking only for assignments with
an authored sequence point whose right-hand side runs before the target.
Inspection of the installed MarkdownPS assembly confirms the allocation
moved behind that check. Two five-pair comparisons with `94549334c` on one
CPU group gave median warm allocation reductions of 1.1–1.2% for MarkdownPS
and 0.2% for DSCParser. PSSharedGoods was within 0.5%. Median MarkdownPS
warm throughput was 0.99× and 0.97× the previous build. All three installed
workloads matched their declared source cases.

- [x] Select three unrelated workflows with installed artifact parity, reproducible import probes and timed warm cases. Freeze inputs and budgets before optimizing.
- [ ] Use canonical IR/lowering and the boundary profiler to reduce crossings and allocations. Keep support eligibility independent from a hoped-for speedup.
- [ ] Investigate the qualified Fibonacci standalone workflow's recursive native-call boundary: the generated Hybrid executable returned the correct result in 26.956 seconds, while the measured original PowerShell 7 launch took 0.577 seconds. Preserve identical output/error/exit behavior before optimizing or advertising a speedup.
- [ ] Record fresh-process startup, warm throughput, allocations, peak working set, build/import time, and artifact size with pinned source, toolchain, host, target, run ID, and validated output. Include large-function/many-region compile-time and memory budgets so safe-suffix exploration cannot grow without measurement.
- [ ] Report wins, ties, and regressions against declared budgets. Prefer another execution mode when compilation overhead dominates.
- [ ] Consider another backend only after a measured C#/Roslyn/MSBuild limitation blocks a required outcome and the alternative can consume the same lowered contracts.

**Exit gate:** the three qualified workflows each meet the first-import and
allocation budgets and a 95% lower throughput bound of at least 0.90× their
source on both groups. Two also reach a lower bound of 1.50×. Claims apply to
the measured workflows and targets.

## Deferred developer tooling — authored-source debugging

The compiler emits stable PowerShell source paths and checksums in portable PDBs, and `project debug-plan` authenticates the map. No source breakpoint hit, step, local, stack, or exception behavior has been observed in an editor. Qualify those behaviors across a typed call and a Hybrid hosted boundary before advertising interactive source debugging. This work can resume for a consumer need or a concrete debugging defect; it is not an M29 coverage or M30 release prerequisite.

## How to choose and close the next implementation slice

- [x] Qualify literal enum arguments and simple native indexed `if` capture through existing owners. Two unchanged PSSharedGoods registry readers match original/generated values and caught errors on disposable HKCU keys on PowerShell 7 and 5.1. Preserve transformed Type-value guards, capture rollback/transfers, and Strict rejection. Same-input `net10.0` coverage is 228/282 with no losses; the third gained function, `Set-LoggingCapabilities`, remains emission-only.
- [x] Qualify the gained `Set-LoggingCapabilities` defaults-only workflow with the unchanged `Remove-EmptyValue` dependency: 24 original/generated cases per host, each called twice, preserve caller-map identity, module replacement/mutation, false/zero values, timestamp switch presence, and empty-value removal. No log path is supplied; file creation and rotation remain unqualified.
- [x] Resolve `Get-FolderEncoding`'s generic pipeline diagnoses at their actual owner: native member/index increments, including bounded nested indexed storage. Unchanged analysis with its encoding-reader dependency matches on owned UTF8BOM/Unicode files on both Windows hosts, with exclusions, recursion/depth, summary/options, script methods, and missing-path errors. Prefix/postfix results, null/numeric/string failures, CLR and ScriptProperty callbacks, key evaluation, and standalone suppression have focused proof; Strict stays closed.
- [x] Refresh the full five-packet Hybrid `net10.0` comparison and per-function ledger: 416 → 419/565, all 584 unit IDs and all 565 function IDs stable, no lost emitted methods or retained regions. PSSharedGoods 230, PowerInfoblox 55, PSScriptTools 63, platyPS 22, CleanupMonster 49. Only folder analysis is newly executed in this wave; file conversion and AD statistics are emission-only.
- [x] Qualify `Convert-FolderEncoding` with unchanged dependencies against disposable files on both Windows hosts. Seven cases prove exact bytes/content, backups, WhatIf, extension/preset selection, exclusions, nonrecursive selection, source-mismatch skips, and lossy-target rollback/override; missing-path errors also match. Its authored Converted status can conceal skips/rollback, so status alone is not acceptance evidence. No new compiler admission or emission count is claimed.
- [x] Qualify SDK serialization/error data contracts through the existing host-capable native owner: exact PSSerializer, ErrorRecord, ActionPreferenceStopException, and ErrorCategory types. Three unchanged PSSharedGoods/CleanupMonster workflows match offline on both hosts; runtime-free targets remain closed. Five-packet net10.0 coverage rises 419 → 423/565 with no method/retained-region loss. The AD inventory-query gain is emission-only; classifier execution does not qualify AD operations.
- [x] Qualify typed statement-array capture with exact-type literal records under `foreach`/`if`. Unchanged `Get-ADEncryptionTypes` and `Get-ADTrustAttributes` emit complete Hybrid methods and match original/generated offline output on both hosts. Keep the conservative guarded-vector fallback for co-blockers. Five-packet net10.0 coverage rises 423 → 425/565 with no prior method or retained-region loss; Strict remains closed.
- [x] Resolve the typed-array conversion-error discrepancy at the shared catch owner. The native single-untyped-catch path exposes its positioned RuntimeException wrapper; typed/mixed handlers use native matching. Both-host artifacts now preserve conversion failures, previous storage, callbacks, source positions, and finally behavior for typed captures, including persistent local/parameter constraints and `local:` aliases. Remove the temporary `PSB2940` literal-only guard. The five explanations remain byte-identical at 425/565; this adds behavior qualification, not pinned methods.
- [x] Qualify native selection for direct catch-owned `$_`/`$PSItem` reads through the existing invocation owner. Both-host artifacts prove simple parse/catch, nested restoration, aliases, rethrow, finally, and unchanged offline `Convert-IPToBinary` warnings/catch under a rebound helper. Deferred blocks and inner switches do not inherit the selection trigger; all other binders and Strict boundaries remain active. Five-packet net10.0 dispositions remain 425/565 with no lost method or retained region; no new pinned method is claimed.
- [x] Distinguish resolved constructor results from authored Type arguments under observed catches. Unchanged CleanupMonster report serialization matches both hosts on owned files; unchanged PSScriptTools folder inspection matches PowerShell 7/net10.0. Its net472 EnumerationOptions boundary remains explicit. Repair the exposed PSTypeName metadata defect through the existing ordered custom-object conversion owner, preserving full records instead of narrowing the proof. Five-packet net10.0 coverage rises 425 → 428/565 without method or retained-region loss; Send-Email is the third emission-only gain, with no SMTP execution.
- [x] Qualify assigned native `@(try/catch/finally)` through the existing collector, error bridge, and authored assignment owner. Both-host artifact comparisons preserve records, null, handled errors, rollback, conversion failure, return/finally, and repeated invocation; escaping loop transfers remain hosted and runtime-free Strict remains closed. Unchanged PSSharedGoods SQL metadata projection matches an offline provider; no SQL connection executes. Five-packet net10.0 coverage rises 428 → 429/565 without method or retained-region loss.
- [x] Refresh the residual inventory at this candidate: 136 retained functions, each with source-relative identity, current causes, and promoted regions. Keep overlapping affected-function counts distinct from diagnostic occurrences and predicted gains. The SupportGaps table and tracked inventory now describe current source rather than the earlier 380-method checkpoint.
- [x] Extend the existing compiled script-block value owner to direct method arguments. Both-host artifact proof covers Where/Split, FindIndex delegate conversion, dynamic reads, $_/args, repeated callbacks, throw/finally, child fallback, and runtime-free rejection. Unchanged PSScriptTools recent-file selection and PSSharedGoods SMB projection match originals using owned files and an offline provider. Eleven net10.0 method gains raise coverage 429 → 440/565; nine gains remain emission-only. Refresh the 125-function residual inventory without method/retained-region loss.
- [x] Qualify ordinary nested function declarations through the existing compiled callback owner. Native declaration runs at the authored statement and retains scope, conditional registration, replacement errors, parameter metadata, and repeated calls. Both-host artifacts cover recursion, escaped helpers, begin/process/end, and unchanged CleanupMonster in-memory report merging. Unsupported child bodies and runtime-free declarations stay hosted/rejected; the following slice extends filter and header metadata qualification. The same-input net10.0 portfolio reaches 449/565, with no lost methods or retained regions; eight of the nine gains remain emission-only.
- [x] Extend the same nested-declaration owner to filter process clauses and function-header parameters, preserving the original parameter AST and native filter identity. Both-host proof covers per-record automatic state, return/finally, dynamic defaults, aliases, validation, positional/extra arguments, and the three unchanged PSSharedGoods formatting workflows. Runtime-free lowering, unresolved authored header types, traps, dynamic parameters, and unsupported child bodies retain their guards. The net10.0 portfolio rises 449 → 452/565 with no lost methods or retained regions.
- [x] Qualify literal script-block predicates in unlabeled exact native switches through the existing compiled callback owner. Both-host proof preserves local scope, automatic state, captured-record truth, constant identity, failures, and unchanged offline CleanupMonster device selection. Unsupported children, escaping predicate transfers, command-result predicates, other switch modes, and runtime-free Strict retain their boundaries. Same-input net10.0 coverage rises 452 → 453/565 without lost methods or retained regions.
- [x] Qualify literal closed delegate casts through the existing compiled callback owner and correct generic runtime type-name parsing. Both-host artifact proof covers Action/Predicate/Func, dynamic scope, escaped callbacks, output/conversion, and failure/finally; Strict retains its bounded contract. Three UI functions lose a callback co-blocker but remain hosted for independent types/control flow. Unchanged offline Trace append qualifies fallback only; same-input coverage stays 453/565 with no method or retained-region loss.
- [x] Correct false Type-argument taint from closed static receiver values through an exact value-boundary proof. Both-host unchanged HTML report merging qualifies owned-file streaming, errors and destination preservation; the authored Windows temporary-file limitation remains explicit. Review-exposed parentheses/cast/index/collection/subexpression bypasses were reproduced and fail closed after repair. Same-input net10.0 coverage rises 453 → 455/565 without method or retained-region loss; Rename-Hashtable is the second emission-only gain.
- [x] Qualify literal labels targeting enclosing native loops through shared binding/lowering/C# destinations. Both-host original/generated probes preserve iteration, finally and foreach state; unchanged Get-ADComputersToProcess matches 60 in-memory selection cases per host. Same-input net10.0 coverage rises 455 → 457/565 without losses. Request-ADComputersDelete is emission-only; no administration operation was executed. Dynamic/switch labels, callback escape, captured-output crossings and runtime-free targets remain closed.
- [x] Qualify computed/non-string Hybrid dictionary keys through invocation-owned insertion, preserving key identity, evaluation, positioned errors and ordered enumeration. Unchanged normalization and both report-only request workflows match original/generated execution on both Windows hosts. Six gains across four modules raise net10.0 coverage 457 → 463/565 without losses; three gains remain emission-only. Runtime-free String-key inference is preserved and no administration operation was executed.
- [x] Qualify invocation-owned runtime `-is`/`-isnot` targets and deferred type names. Both-host artifact proof preserves operand order, lazy resolution, caught errors and disposal; unchanged file reading and offline license string mapping raise net10.0 coverage 463 → 465/565 without losses. Static Strict boundaries remain closed.
- [x] Resolve false authored-Type provenance from closed array-returning receivers and Boolean type-test predicates through the existing argument policy. The unchanged converter emits and matches eight direct owned-file cases plus the folder-wrapper proof on both hosts; guards for actual Type values and transformed values remain active. Same-input net10.0 coverage rises 465 → 466/565 with no losses.
- [x] Qualify bare non-rethrow through existing native exception conversion while retaining lexical rethrow semantics. Both-host throw/catch/finally probes and three unchanged registry wrappers' offline invalid-hive branches match originals; mutation stand-ins remain uncalled. Same-input net10.0 coverage rises 466 → 469/565 with no losses; actual registry effects and runtime-free bare non-rethrow remain unqualified.
- [x] Qualify bounded arithmetic/parenthesized/subexpression native index targets and preserve target/RHS failure-position ownership. Both-host original/generated probes and unchanged offline Format-TransposeTable direct/pipeline output pass; Get-ComputerNetwork is emission-only. Same-input net10.0 coverage rises 469 → 471/565 without method or retained-region loss. Commands and statement bodies inside keys remain closed.
- [x] Qualify closed CLR containers containing existing SDK data types through recursive element/host contracts. Both-host binding/identity/error/callback proof and unchanged offline Request-ADSIDHistory execution pass. Target-aware reference metadata fixes the reproduced PS7 static-generic CS0718 failure while retaining PS5 support; valid runtime-name array conversion remains native. Five-packet net10.0 coverage rises 471 → 474/565 without method or retained-region loss; two AD removal/orchestration gains are emission-only.
- [x] Qualify direct local call-operator values in object/dictionary literals through the existing native command-capture owner. Both-host proof preserves cardinality, identity, child scope, property order and failure/finally behavior. Unchanged offline Get-InitialCloudDevices plus five pure helpers qualify nine inventory/safety cases per host. Five-packet net10.0 coverage rises 474 → 475/565 with no method or retained-region loss; Strict and provider/dependency boundaries remain intact.
- [x] Qualify nested member/index assignments rooted at an available literal static CLR type through the existing native assignment owner. Both-host proof preserves receiver/key/RHS order, reads, conversion, storage, failure positions and finally cleanup. Computed members, method receivers, command-valued keys, missing types and runtime-free Strict remain closed.
- [x] Qualify finally statement pipelines that execute in the active native invocation. Both-host proof preserves preferences, error/warning/information capture, early output stop, acknowledged asynchronous stopping and repeat invocation. Direct generated stream sinks and command captures remain guarded. Unchanged Test-WithCulture matches 12 local script-block cases per host; file/remoting paths and the two platyPS gains remain unexecuted. Five-packet net10.0 coverage rises 475 → 478/565 with no method or retained-region loss.
- [x] Qualify indexed statement-output destinations through the existing native assignment and collector owners. Both-host proof covers target evaluation, conversion, cardinality, failures and finally; unchanged forest-controller inventory runs only against offline providers. Same-input net10.0 coverage rises 478 → 482/565 without method or retained-region loss.
- [x] Qualify the three newly emitted PowerInfoblox request builders on both Windows hosts using pinned external source, unchanged pure helpers and offline provider boundaries. Each host matches 78 original/generated observations with 30 requests reaching the stand-in; retain the source externally and preserve exact provenance.
- [x] Recover independently qualified regions after whole-function lowering rejects a bound body. Reuse original statement bindings and canonical region selection/closure; preserve CleanupMonster's exact prior region while its finally-stream co-blocker remains hosted. Plain member loop/array capture now has both-host behavior proof, including the unchanged inventory assignment as an offline excerpt. Same-input coverage stays 482/565 with no method or retained-region loss; no complete cleanup execution is claimed.
- [x] Qualify invocation-owned static string conversion for direct object parameters at a closed fixed-string overload. Unchanged DN extraction matches eight offline cases per Windows host; real CLR stringification effects/failure, invalid patterns and finally match originals. Keep ambiguous/optional/params calls and broader argument shapes outside this selector; Strict remains closed. Five-packet net10.0 coverage rises 482 → 483/565 with no losses.
- [x] Qualify exact SDK PSMemberTypes and CommandInfo identities through the host-data policy. Unchanged member inspection and external help-name logic match both Windows hosts, preserving information, warnings, authored 5.1 failures, command identity and basic-function extra arguments. Runtime-free Strict and unrelated SDK/target types stay closed. Five-packet net10.0 coverage rises 483 → 485/565 with no losses.
- [x] Qualify distinct trailing direct-local CLR output references and exact Parser/HashtableAst host identities. Unchanged safe hashtable parsing and synthetic binding/conversion failures match both Windows hosts, including source positions and prior slots. Scoped/aliased/early/dynamically created reference storage stays hosted; Strict stays closed. Five-packet net10.0 coverage rises 485 → 486/565 with no losses.
- [x] Route simple assigned switches through the existing native collector, matcher and transfer owners. Unchanged recursive dictionary copying and external DNS property/request selection have both-host offline proof; source positions, state, return/failure/finally and Strict/escape boundaries remain intact. Five-packet coverage rises 486 → 488/565 with no losses.
- [x] Qualify literal static member reads through variable receivers with existing invocation-owned semantics. Unchanged offline PSSharedGoods rights mapping plus runtime Type/rebinding/error/finally probes match both Windows hosts; Strict and target checks remain intact. Five-packet coverage rises 488 -> 489/565 with no losses.
- [x] Qualify ordinary hosted pipelines as dictionary/object literal values through existing native success capture. Unchanged offline Get-WhoIs and cardinality/local-mutation/construction/failure probes match both Windows hosts; existing excluded owners and Strict remain intact. Five-packet coverage rises 489 -> 490/565 with no losses.
- [x] Qualify direct object-parameter interpolation and literal comparisons through existing native invocation semantics. Fix the reproduced wrapped-scalar interpolation defect in the shared host binder; unchanged map/body helpers and callback/error compatibility match both Windows hosts. Five-packet coverage rises 490 -> 492/565 without losses; Strict stays closed.
- [x] Qualify resolved static member values in native arguments while preserving existing scalar/vector facts. Encoding/culture/file/error probes match both Windows hosts; correct the discovered scalar-route regression, preserve Strict, and verify zero portfolio losses. No complete-function gain; inventory child exit and instance reference invocation remain hosted.
- [x] Qualify direct try/catch/finally assignment through the existing native collector and assignment owner. Unchanged GpoZaurr Boolean/XML projection emits and matches both Windows hosts; cardinality, rollback, typed destinations and returns have focused proof. Strict and escaping loop/type guards remain closed. Five-packet coverage stays 492/565 without losses; GpoZaurr is additional executed coverage.
- [x] Model authored declarations and every metadata/member consumer in the canonical parsed source closure. Preserve unknown and ambiguous candidates; analysis does not instantiate attributes or execute class bodies.
- [x] Qualify the bounded hosted argument-attribute declaration path. Unchanged PSScriptTools Get-MemberMethod, Get-TypeMember and Get-TypeConstructor emit and match all 11 original observations on each Windows host. ResolveType itself remains hosted; Strict rejects the closure.
- [x] Preserve native lazy parameter metadata and repeated-import scope through an exact compiler-owned declaration owner. Keep the general authored-body API's storage independent. Prove transformation/validation, failed first binding, per-record callbacks, protected predecessor declarations, lifecycle and cancellation; correct and independently confirm the reviewed declaration-error regression.
- [x] Refresh the same-input five-packet net10.0 inventory: 497/565 emitted, 68 retained, zero lost methods or still-retained regions. Keep both-host artifact proof distinct from the full net10.0 emission census.
- [x] Qualify bounded document-scoped enum scalar/vector parameter metadata through native binding, including basic-function defaults and extra arguments. Unchanged Write-PSHorizontalRule emits a complete method and matches 12 original/generated observations plus native enum metadata on both Windows hosts. Its declarations remain hosted; the same-input net10.0 inventory is 498/565 emitted, 67 retained, without method or retained-region loss.
- [x] Qualify DirectoryStat implicit construction and property mutation through the existing native type resolver and constructor/member owners. Keep the simple class and type-data setup hosted. Unchanged Get-DirectoryInfo matches eight disposable-file cases per Windows host; focused artifacts preserve repeated-import and same-name module isolation. Five-packet net10.0 coverage is 499/565, 66 retained, with no lost methods or retained regions. Explicit constructors/methods, inheritance, class parameters/casts and other class-value consumers remain outside this bounded policy.
- [x] Qualify powershell-yaml literal enum values/defaults and observed module-relative bundled-assembly loading from pinned unchanged source. Hybrid emits 13/14 complete methods on both Windows targets; 16 original/generated cases per host preserve nested list types/content, options, errors and owned-file behavior, with matching copied DLL identities/hashes. Correct the reproduced direct command-return record flattening defect in the shared capture/return owner. Focused/compatibility proof, independent read-only review and same-input five-packet no-loss census passed.
- [x] Qualify powershell-yaml scalar conversion through invocation-owned reference cells for unoptimized ordinary local variables and runtime static targets. Preserve native lookup, constraints, errors/source positions, receiver-before-argument evaluation and mutation without synthetic writeback. All 14 YAML functions now emit; 40 original/generated cases match per Windows host. The same owner qualifies PSScriptTools Convert-CommandToHashtable with two parser references and 11 offline cases per host; five-packet coverage is 500/565, 65 retained, without losses.
- [ ] Keep scoped/member/duplicate/non-trailing/instance and mixed-storage reference shapes hosted until a reachable workflow and its semantics are qualified. Broader loader fault/lifetime behavior and unsupported enum expressions, custom underlying types, computed members, static calls and nested consumers remain outside this slice.
- [ ] Qualify additional attribute shapes only from a reachable workflow: explicit constructors/fields, attribute arguments, clean clauses, nested consumers and authored class values remain outside the current declaration policy. Extend module/runspace/name-collision proof as those contracts expand.

The generated non-clean owner now accepts only the exact compiler-owned storage/clause stub, retains its native metadata cache, and prepares native code without initializing parameter attributes during import. Authored function bodies are never routed through that shared-storage owner. The independent authored-body API and existing clean compatibility route remain separate. The [current comparison](../Benchmarks/PowerShellCompilation/Corpus/m29a-hosted-attribute-comparison.net10.json) records qualified reflection output, source identities and explicit limits; compiled classes and runtime-free authored types are not claimed.

Try-valued dictionary and note-property entries are now qualified for the two pinned offline GpoZaurr functions. Both emit complete native-bound methods on the claimed Windows targets and match all 24 original observations per host. Their original-only design baseline remains provenance; the current comparison records generated execution.

- [x] Pin and screen unchanged service/printer projection source and establish both-host original behavior.
- [x] Carry statement values through bound IR, analysis, lowering and source maps without an authored temporary variable or separate CLR local storage.
- [x] Reuse the existing success-record collector and try/error owner; preserve cardinality, construction order, rollback, catch/finally and nested output.
- [x] Prove complete generated artifacts on PowerShell 7/net10.0 and Windows PowerShell 5.1/net472; preserve Strict, transfer/type boundaries and five-packet coverage. Fix the reviewed nested-discard helper propagation and confirm the remediation independently.
- [ ] Qualify remaining statement-value control transfers and conversion contexts only from a reachable workload. Explicit return/trap, escaping loop transfers and unavailable authored catch types remain hosted. Direct void conversion in a literal try is still outside the conversion policy; nested array discard has execution proof.

The Management-owned enum cast family is qualified for unchanged PSSharedGoods Get-ComputerSystem and Get-ComputerOperatingSystem. Both now emit complete native-bound methods on the claimed Windows targets and match 36 offline original/generated observations per host. The original-only baseline remains provenance; the current comparison records executed generated artifacts and the 494/565 census.

- [x] Establish host type identities and unchanged original numeric/named/null/invalid conversion, empty/multiple output, provider errors, property order and All bypass with a module-owned CIM stand-in.
- [x] Qualify the observed names through the canonical conversion policy and existing object-valued native resolver/binder. Other unknown targets stay hosted; no generated Management assembly reference or consumer shim is added.
- [x] Prove target-before-operand evaluation, exact error positions, missing/loaded dependency behavior, success/failing conversion callbacks, finally and repeat calls. Preserve Strict and unknown-type boundaries.
- [x] Build the unchanged four-function closure and compare on both Windows hosts; verify the five-packet inventory has no losses and complete independent read-only review. Correct the bootstrap's incidental Management load and carry the authored type-name extent through IR.

- [ ] Keep `New-ADComputersStatistics` at its explicit AD boundary until an isolated data-boundary or safe lab proof is designed. Other retained pipeline and lifecycle shapes remain open.

1. Fix accepted-code defects first; reproduce the original/generated failure and inspect sibling paths.
2. Choose a complete blocked workflow from immutable source with every co-blocker visible. Do not import or execute external administration code merely to analyze it.
3. Implement the smallest contract in the existing owner. Group by semantic shape, ownership, effects, and lifetime rather than function name or one CLR type at a time.
4. Validate real artifacts on claimed hosts, including negative/failure paths. Report values, types, identity, streams, errors, continuation, cleanup, and actual retained boundaries.
5. For hard-to-observe changes, freeze a candidate for one independent read-only review, then resolve validated findings and run focused confirmation.
6. Record exact evidence and remaining limitations in the assessment. Update only current roadmap state, preserve user-owned work, and clean task-created heavy outputs before handoff.


- [x] Qualify ordinary non-CLR throws through the existing Hybrid invocation owner, independent of validation attributes. Basic/advanced error metadata, arbitrary values and cleanup retain both-host proof. Unchanged PowerInfoblox search/DNS-view functions emit and match 33 offline cases per host; no query network runs. Focused 27/27 plus metadata/lifecycle 8/8, net472 build and independent review passed. Same-input inventory is 502/565 with no losses; Strict non-CLR throws remain closed.
- [ ] Select any further retained-function work from the October 3 consolidated inventory: twenty modern-target residuals and three additional legacy prerequisites. Earlier 21-function boundary observations remain dated evidence. Separate unavailable authored/dependency types and unsafe provider effects from reusable syntax/storage/lifecycle gaps; require a real safe workflow and bounded semantic proof before changing admission. A justified hosted disposition is not complete-path support, an emitted method, or runtime-free execution.


- [x] Unify admitted native references around actual variable cells and qualify instance methods. Optimized/unoptimized/mixed storage, receiver/argument order, errors, native constraints, callback-retained references and module AllScope have both-host proof. Unchanged Initialize-ModulePortable matches ten owned local module-graph cases per host without downloads. Production compatibility 32/32, final retention/AllScope 2/2, net472 build and independent review passed. Same-input inventory reaches 504/565 with no losses; Test-ComputerPort is emission-only and Strict reference admission is unchanged.

- [x] Qualify bounded indexed reads in interpolated native assignment keys. Unchanged Get-FileMetaData matches offline files/version metadata on both Windows hosts with a substituted Shell.Application provider. Simple/compound/postfix key order, failures, RHS replacement and native try-body propagation have differential proof. Focused 42/42, adjacent handler 16/16 and reference 4/4, net472 build and independent review passed. Same-input inventory reaches 505/565 with no losses; Strict and authored AD-type boundaries remain closed.

- [x] Qualify simple native captured assignments with transfers to resolved enclosing local loops. Both-host original/generated proof covers collapsed/array/nested output, member destinations, switch-origin labels, previous storage, errors and finally cancellation. The unchanged Get-WinADForestDetails catch excerpt is qualified offline; the full function still requires its authored AD exception type. Focused 32/32, targeted review-concern 2/2, net472 build and independent review passed. Inventory stays 505/565 without losses; no new complete pinned function is claimed.
- [x] Qualify method-led Hybrid pipelines through the existing native pipeline owner. Unchanged Get-ObjectEnumValues emits a complete method on both hosts and retains identity, errors, stop/cancellation and reimport proof. Correct duplicate ErrorVariable routing for returned pipelines across binding and implicit-output/error rewriting; 113 artifact observations match per host, focused/adjacent checks, net472 build and independent review pass. Inventory reaches 506/565 without losses. The pipeline itself remains PowerShell-owned; Strict and terminal suppression remain closed.
- [x] Qualify exact host-provided session constructor receivers through the existing native owner. Unchanged PowerInfoblox New-WebSession matches 23 offline cookie/session observations per Windows host. Fresh parser-owned type names fix a reproduced first-use lookup failure; repeated cold-host checks, focused type/reference compatibility, net472 build and independent review pass. Inventory reaches 507/565 with no method/region losses. Construction remains host-backed; bare type consumers, unknown types, Strict and HTTP execution are not newly admitted.
- [ ] Continue from concrete retained forms: declaration-created storage, lifecycle/stream cleanup and unavailable authored types need separate reachable workflow design. Keep compound captures, unresolved labels such as authored `continue 2`, callback escape and runtime-free Strict closed until their own contract is justified.
- [x] Qualify scalar-argument static Type factories consumed at untyped catch-all boundaries through the existing native invocation owner. Unchanged Remove-FileItem now compiles and matches seven owned-file/directory observations per Windows host; its COM branch remains unexecuted. Type resolution/construction errors, CLR stringification, argument order, prior storage and finally match. Focused compatibility, final stronger probes, net472 build and independent review pass. Inventory reaches 508/565 without losses; typed catches, delegate-bearing factories, casts, unknown transforms and Strict retain their boundaries.

- [x] Qualify exact SDK reference parameters and reference-valued ordinary locals through the existing native cell owner. Both Windows hosts match caller identity, constrained writes, forwarding, arrays/List containers, retention, errors and seven unchanged PSSharedGoods SkipTopFolder deletion cases. Fix the reproduced detached-cell success-flag defect. Final focused 18/18, net472 build, independent review/confirmation and same-input no-loss census pass. Inventory reaches 509/565, 56 retained; Strict and scoped storage remain closed.

- [x] Qualify resolved writable static enum properties through the existing native assignment owner and canonical target-member availability policy. Both Windows hosts match flags/conversion/compound/setter-failure/finally behavior and 68 unchanged PowerInfoblox connection/disconnect observations against offline schema boundaries. Strict retains its CLR path; unavailable/readonly storage and enum fields stay guarded. Final focused 17/17, net472 build, independent review/confirmation and same-input no-loss census pass. Inventory reaches 510/565, 55 retained; HTTP and certificate bypass remain unexecuted.

- [x] Qualify exact SDK local execution identities through native binding with caller-owned lifetimes. Unchanged PSSharedGoods New/Start/Stop-Runspace and borrowed pipeline reuse match 17 offline observations per Windows host, with bounded waits and driver finally disposal. Final focused 12/12, net472 build, independent review and no-loss census pass; inventory reaches 517/565, 48 retained. Four additional gains remain emission-only. Strict, Runspace/PSSession and general cancellation/remoting remain guarded; authored disposal limitations are documented.

- [x] Complete the local execution-resource family with exact SDK Runspace binding and unchanged PSScriptTools cleanup. Ten offline original/generated observations per Windows host preserve caller identity, close/dispose, WhatIf reuse, busy refusal/child completion, pipeline input and lookup errors. Focused compatibility 14/14 plus final strengthened identity/capability 4/4, net472 build and independent review pass. Same-input inventory reaches 518/565, 47 retained, with no losses. Remoting, array/List runtime identity, reopen-after-removal, general cancellation and concurrent state races remain outside the proof.

- [x] Route ordinary named-command branch/loop values through the existing native invocation owner. Unchanged Set-DnsServerIpAddress matches 14 offline original/generated observations per Windows host without ping/remoting/DNS mutation. Synthetic if/elseif/while/do-while/do-until/for/foreach observations preserve truthiness, collection cardinality, evaluation order, errors and finally. Final focused/adjacent 13/13, net472 build, independent review and same-input no-loss census pass; inventory reaches 519/565, 46 retained. Runtime-free Strict and broader condition forms remain guarded; existing non-native hosted routes remain legitimate.

- [x] Qualify the caller-scoped break/exit hosted boundary rather than weakening local control-flow admission. Four unchanged functions preserve safe rejection paths in original/generated Hybrid delivery; 28 bounded child observations match on both Windows hosts and Strict rejects the closure. Two GUI/paging siblings remain source-inspected only. No new emitted/executed compiled workload function is counted; inventory stays 519/565, 46 retained. See the control-transfer boundary record.
- [ ] Reopen general caller-scoped transfers only with a shared non-error control-flow ABI spanning the authored caller, native invocation and script/host exit owner. Preserve dynamic target selection, ordinary catch bypass, finally, downstream stop and claimed host behavior; do not substitute return or ordinary exception instrumentation.

- [x] Qualify exact SDK command metadata/proxy generation through unchanged PSScriptTools Copy-Command. Seven original/generated observations per Windows host preserve generated source and executed proxy behavior, with caller-owned metadata identity. Focused/adjacent validation, net472 build, independent review and same-input no-loss census passed; inventory reaches 520/565, 45 retained. Dynamic parameters, alternate help and editor hosts remain unexecuted; PSSession and runtime-free targets stay guarded.

- [x] Qualify bounded native scalar/vector arguments in catch-all handlers through unchanged CleanupMonster Invoke-ADComputerInventoryAttempt. Offline child-process/file/serialization providers exercise success, failure and all three timeout phases; real AD and child processes remain unexecuted. Keep conservative Type provenance instead of inferring string identity from assignment-only scans.
- [x] Fix the observed error-location defect in qualified conditional method arguments through the shared collection/error owner. Selected output statements and explicit hosted commands preserve their final SDK position; parenthesized expression captures keep their surrounding boundary. Both-host differential evidence retains error-coordinate assertions. This is a correctness fix, adding no workload functions.
- [x] Qualify bounded native `$()` switch/try/loop collectors in caught scalar/vector method arguments through the shared statement/output/error owner. Both-host 114-observation proof preserves cardinality, exact error positions, local transfers, catch/finally, command preferences/ErrorVariable and downstream stop. Fix for-iterator value-use analysis and switch enumerator sequence points; focused compatibility, net472 build, independent review and same-input no-loss census pass. Inventory remains 522/565, 43 retained, with no new pinned workload function. Explicit return/trap, labeled or escaping transfers, unsupported switch forms and runtime-free targets remain guarded.

- [x] Qualify bounded function-local enum declarations and authored `-as` conversion through unchanged PSSharedGoods Get-TimeSettings. Native SDK declaration/frame ownership preserves local visibility, repeated Type identity, independent-module isolation and reimport. Both-host offline registry/flag/output/warning workflows match; existing authored callbacks retain their broader contract after the reviewed opt-in scope fix. Final-source no-loss census reaches 522/565, 43 retained. Conditional/nested/lifecycle declarations, broader consumers and runtime-free targets remain guarded. See the local-enum comparison and assessment for exact evidence and limits.


- [x] Qualify basic functions containing ordinary named commands through the existing Hybrid native invocation ABI. Unchanged Set-TimeSynchronization has both-host offline configuration/failure/metadata proof with refusing providers; mixed/transitive command composition preserves loose common-parameter-looking tokens. Focused 9/9, adjacent 12/12, net472 build and independent review pass. Same-input census reaches 523/565, 42 retained, with no losses. Strict remains closed for the unqualified basic surface; commands still use the SDK, and no real registry/service mutation is qualified.

- [x] Qualify immediate native command truthiness and simple ordinary-local command assignments in finally through the existing invocation owner. Seven unqualified storage shapes stay hosted. Final focused 11/11, adjacent 6/6, net472 build and one targeted reviewer confirmation pass. New-HTMLProcessedComputers matches 24 unchanged-source offline report staging/cleanup cases per host; HTML rendering and filesystem/launch effects remain unexecuted. Invoke-ADComputersCleanup is emission-only. Same-input census reaches 525/565, 40 retained, with no losses; wider support-gap work remains open.

- [x] Qualify exact SDK PSSession data through native binding with caller-owned lifetimes. Synthetic identity/mutation/array/dictionary/pipeline/binding/metadata proof matches both hosts; Strict, no-native and no-host surfaces remain closed. Copy-PSFunction matches 18 offline wrapper cases per host and platyPS GetCommands matches 24 local-discovery/offline forwarding cases per host using unopened sessions. Four other platyPS gains are emission-only. Focused/adjacent 14/14, pinned workflow 2/2, net472 build and independent review pass; same-input census reaches 531/565, 34 retained, with no losses. Transport/authentication/remote installation remain unqualified.

- [x] Qualify exact SDK Coordinates through the native data owner. Scalar copies, converted and caller-typed arrays, list indexers and nullable binding match both Windows hosts. Unchanged Write-ANSIProgress has 11 matching record/error observations per host; successful cursor movement and visual host rendering remain unqualified. Focused proof, net472 build, independent review and same-input no-loss census pass; inventory reaches 532/565, 33 retained. The broader support-gap goal remains open.

- [x] Resolve two remaining loop-transfer dispositions as justified hosted boundaries: CleanupMonster Get-ADServiceAccountsToProcess's unresolved `continue 2` and PSScriptTools New-PSDriveHere's nonlocal `break`. Ten original/generated hosted case/host comparisons preserve caller continuation and finally on both Windows hosts; four Strict explanations reject and transfer guards pass 4/4. Zero compiled gains; other nonlocal transfer, exit, dynamic-parameter and dependency/type work remains open.

- [x] Resolve the two observed function-exit dispositions as justified hosted boundaries. Unchanged Test-ModuleAvailability and Invoke-ADComputerInventoryChildProcess match 14 case/host comparisons across both Windows hosts, including caller finally, exit codes and real owned inventory files under offline providers. Four Hybrid artifacts emit zero complete methods. Strict rejects Inventory on both targets and retains Availability's whole if statement in one hosted command region; four additional Strict case/host comparisons preserve its exits. The existing nested-exit packaging guard passes. General native exit/catch/trap behavior remains unqualified; no new compiler coverage claimed.


- [x] Qualify Hybrid dynamic-parameter metadata through the native declaration owner. Preserve SDK discovery timing and compile executable clauses; keep capability and clean guards. Unchanged Copy-HelpExample and Show-Tree match six/eight offline cases per Windows host, with module-owned help/grid/clipboard providers and an owned tree. Synthetic module and net10 executable proof cover binding, shared storage, caller-variable lookup and failure behavior. Independent owner review finds no actionable issue; same-input coverage reaches 534/565, 31 retained and 584 stable units with no losses. Runtime-free discovery, interactive effects and inner discovery coordinates remain unqualified.
- [ ] Continue dependency-aware type qualification using the retained per-function ledger. Separate remaining host data (CIM), external MAML/AD/native-helper identities, target-unavailable APIs and WPF/UI providers. Require an available target-backed identity and a safe real workflow before admission; preserve fallback when the dependency cannot be established.
- [x] Resolve Format-Stream and Out-More as justified hosted caller transfers. Twenty-six original/generated case/host comparisons preserve caller continuation, catch bypass, finally and partial output on both Windows hosts. Four Hybrid artifacts retain complete bodies with zero method gains; four Strict explanations fail closed. Module-owned queued input and formatting providers avoid keyboard/screen mutation. Six of the 30 retained entries now have explicit hosted boundary evidence; 24 remain unresolved. General transfer ABI work remains separately open.


- [x] Qualify exact borrowed Windows EventLogRecord inputs through the existing
  Hybrid native binder, preserving recursive host/native capability guards and
  caller-owned handle lifetime. Unchanged Convert-EventLogRecord has twelve real
  read-only original/generated cases per Windows host; eight synthetic cases
  preserve identity, containers and binding. Focused 6/6, net472/net8 owner builds,
  one independent read-only pass and same-input no-loss census pass. The portfolio
  reaches 535/565 emitted, 30 retained. No log writes, network or administration
  runs; EventRecord base types, constructors, CIM and non-Windows runtime remain
  unqualified. The wider support-gap goal remains active.


- [x] Qualify root-declared managed dependency identities through metadata-only
  locked-byte discovery and native host binding. Unchanged platyPS gains six
  methods (32/40 to 38/40); all six execute in real parser/model/file workflows
  with 21 matching observations per Windows host. Review found two cast/constraint
  defects; both are corrected and independently confirmed. Twelve owner checks,
  four focused load-state checks, net472/net8 builds, reviewed-lock artifacts and
  the full same-input no-loss census support acceptance. Portfolio: 541/565
  emitted, 24 retained; six justified hosted boundaries and 18 unresolved.
- [ ] Represent dependency-valued overload/index constraints before translating
  those accesses. Keep them hosted now; do not drop constraints or emit undeclared
  CLR references. Generic MAML containers and unresolved OutputType metadata remain
  separate qualification work. Continue CIM, AD/native-helper and UI/provider
  boundaries only with target availability and a safe real workflow.


- [x] Qualify closed root-declared managed containers and advisory OutputType
  metadata in the shared native type/metadata owners. The final two unchanged
  platyPS functions now emit and execute: 40/40 complete methods, with 14 new
  matching observations per Windows host and all 21 prior observations preserved.
  Synthetic container identity/mutation/binding probes match ten observations per
  host. Focused contracts, explicit unloaded/loaded proof, clean net472/net8
  compiler builds and one independent review support this boundary. The same-input
  portfolio reaches 543/565 with zero method or still-retained-region loss.
  Six of the 22 retained functions have justified hosted proof; 16 remain open.
  Whole API execution and runtime-free dependency types are not implied.

- [x] Execute two formerly emission-only platyPS help methods in a real offline workflow. The exact pinned package's one- and two-document `New-ExternalHelp` inputs generate byte-identical XML from original and compiled Hybrid modules on PowerShell 7/net10 and Windows PowerShell 5.1/net472; `Get-HelpPreview` returns the same two help objects on both hosts. Twelve fresh child runs exit cleanly, Strict rejects the module, and the same-input 40/40 emitted count does not change. The [workflow record](../Benchmarks/PowerShellCompilation/Corpus/m29a-platyps-external-help-workflow.json) pins source, output and artifact hashes. Local builds used unreviewed dependency resolution, so this is execution qualification rather than a deployment or package-closure claim.


- [x] Qualify exact SDK CimSession/CimClass data and Cmdlet metadata through the
  existing native host-type policy, including canonical net472 compile-only SDK
  references for the owner and generated projects. Unchanged Find-CimClass now
  emits and matches twenty offline observations per Windows host; no connection
  or live class enumeration runs. Receiver/type-literal artifacts, caller identity,
  metadata and invalid binding are included. Focused checks, both-target Strict
  rejection, clean net472/net8 builds and independent review support this boundary.
  The same-input portfolio reaches 544/565 with zero method/region loss. The
  dynamic-parameter form retains its WPF boundary. Six of 21 retained functions
  have proven hosted boundaries; 15 remain unresolved.

- [x] Qualify PowerInfoblox Hide-SelfSignedCerts as an explicit hosted runtime-created-type boundary. Unchanged original/generated Hybrid delivery matches real/repeated and injected type-definition failure paths on both Windows hosts. The legacy policy is exercised with inert arguments and restored in finally; modern hosts set only module state. Strict rejects both targets. Zero method gains: 544/565 emitted, 21 retained, seven justified hosted and 14 unresolved. Arbitrary Add-Type/PInvoke translation remains open.

- [x] Qualify unchanged Get-ComputerDiskLogical local Windows native interop as a hosted boundary. Twenty matching original/generated observations across both Windows hosts cover actual system-drive QueryDosDevice, repeated type reuse, offline remote rows, local filtering, All record identity, units/rounding, empty data and failure/binding paths. Strict rejects both targets. At this earlier boundary checkpoint no complete workload gain or individually observed region execution was credited; the five-packet census was 544/565 emitted and 21 retained.
- [x] Admit a later, exact, unqualified static member receiver after an authored direct literal Add-Type guard in Hybrid native binding. The unchanged Get-ComputerDiskLogical function now emits a complete method on both targets; its Add-Type, type lookup and native call stay PowerShell-hosted. Eight final-source child runs match original/generated output and errors across PowerShell 7/net10 and Windows PowerShell 5.1/net472. Focused 2/2, clean net472 build, Strict rejection and independent review/targeted confirmation pass. The PSSharedGoods-only same-input `net10.0` census moves 272 → 273/282 with zero lost methods or still-retained regions. The other four pinned packets and full net472 portfolio were not rescanned, so 544/565 remains the last complete five-packet checkpoint. See the [comparison](../Benchmarks/PowerShellCompilation/Corpus/m29a-guarded-addtype-disk.json).
- [ ] Design reusable runtime-created type source closure before translating the remaining native interop: distinguish module-qualified Add-Type from session shadowing, parse and bind owned C# declarations, preserve guarded/repeated type creation and type identity, order initialization before uses, and qualify target ABI plus native dependency/deployment closure. Unknown/effectful code, unavailable targets and unproved native calls remain hosted in Hybrid and rejected by Strict. Use the disk and SMB source patterns as examples; do not introduce function-specific type exceptions.

- [x] Qualify the three unchanged PSSharedGoods AD-data functions as conditional hosted boundaries with installed RSAT: Convert-ADGuidToSchema, Convert-ADSchemaToGuid and ConvertTo-ImmutableID. Thirty-four original/generated observations across both Windows hosts use real client-side ADEntity/ADAccount types and offline providers; mapping/cache/type/error behavior matches without directory queries or writes. Strict rejects both targets. GUID-only and ambiguous no-parameter defects are authored limitations, not compiler repairs. Zero complete-method or individually observed region gain; 544/565 emitted, 21 retained, eleven justified hosted and ten unresolved.
- [ ] Design target-qualified host-module dependency closure for installed RSAT/DirectoryServices separately from contained pure-managed data dependencies. Record assembly identity/hash, required host module, platform/native imports and deployment assumptions; preserve missing-module/type errors and command resolution. Do not admit a PInvoke-bearing GAC assembly by name or pretend it is redistributable/portable.
- [ ] Track the pinned PSSharedGoods ImmutableID authored defects separately: use the supplied ObjectGUID in the GUID parameter set and choose an explicit no-parameter contract. Fixes belong to PSSharedGoods; preserve the exact pinned corpus until a deliberately qualified source refresh.

- [x] Qualify the default OK message and plain input paths of two unchanged WPF functions as bounded hosted deliveries. Owned UI Automation and `PrintWindow` observe rendered original/generated dialogs on PowerShell 7.6.6 and Windows PowerShell 5.1.26100.9444; four screenshot/result pairs match byte-for-byte, callback values/types match, stderr is empty, and every child closes. This adds no emitted CLR method and no runtime-free WPF claim. The [visual record](../Benchmarks/PowerShellCompilation/Corpus/m29a-wpf-dialogs-visual.json) carries exact hashes and limits.
- [x] Qualify unchanged ConvertTo-WPFGrid's in-memory scriptblock input and Close path as a bounded PowerShell 7 Windows hosted delivery. Original/generated owned windows display identical rows/columns and a pixel-identical stable content rectangle under SoftwareOnly rendering; Close completes the background STA cleanup job without errors. Strict rejects and the grid function stays hosted. Windows PowerShell 5.1 on this host lacks the authored Start-ThreadJob dependency. The [visual record](../Benchmarks/PowerShellCompilation/Corpus/m29a-wpf-grid-visual.json) pins exact evidence and limits.
- [x] Qualify unchanged New-PSDynamicParameterForm's simple Create/Close callback on PowerShell 7 and 5.1 as a bounded hosted delivery. An in-memory module-local Set-Clipboard provider and global escape tripwire prevent desktop clipboard mutation; original/generated owned forms have byte-identical screenshots, generated code hash, control lists, callback stdout and result JSON per host. Strict rejects and the form stays hosted. The [visual record](../Benchmarks/PowerShellCompilation/Corpus/m29a-wpf-dynamic-form-visual.json) pins exact evidence and limits.
- [x] Qualify unchanged Test-ExpressionForm's static-interval Run/Quit callback on PowerShell 7 and 5.1 as a bounded hosted delivery. The unchanged XAML renders before and after Run; an in-memory module-local Test-Expression provider records arguments without invoking submitted code. Original/generated owned screenshots, content controls and result JSON match per host. Strict rejects and the form stays hosted. The [visual record](../Benchmarks/PowerShellCompilation/Corpus/m29a-wpf-expression-form-visual.json) pins exact evidence and limits.
- [x] Qualify unchanged Trace-Message's fixed-metadata Init, one message and Quit on both Windows hosts as a bounded hosted delivery. The authored WPF window and STA runspace execute; offline clock/CIM providers prevent external query variance and caller-owned cleanup disposes the runspace. Original/generated text, screenshot, controls, result and the authored post-Quit PropertyNotFound error match. The [visual record](../Benchmarks/PowerShellCompilation/Corpus/m29a-trace-window-visual.json) pins exact evidence and limits. This does not emit a Trace CLR method.
- [ ] Complete Windows WPF qualification beyond these six bounded deliveries: cancellation, secure input, alternate/custom buttons, backgrounds/icons, grid refresh/timer/profile, real clipboard and other form fields, real expression execution and validation, Trace Save/export and repeated messages, dispatcher/runspace callbacks, relative resources and lifetime across realistic use. Keep assembly identity, STA, target platform and command-host behavior explicit. Do not infer these paths from the bounded observations or translate WPF types by name alone.
- [ ] Repair PSScriptTools Trace Quit source ownership separately: after the callback removes `traceSynchHash`, the post-dialog `$traceSynchHash.Error = $Error` assignment raises PropertyNotFound. Define intended error preservation and runspace lifetime, then fix upstream without silently changing the pinned compiler oracle.

- [x] Qualify unchanged Get-LocalComputerSid as a Windows hosted AccountManagement/local-SAM boundary. Eight original/generated observations match across both hosts, including actual RID-500 reads, repeated calls and assembly refusal warnings. Strict rejects both targets. Local identifiers are stored only as digests; independently owned search resources are disposed and source resource lifetime is bounded by fresh child exits. Zero compiled gains: 544/565 emitted, 21 retained, twelve justified hosted and nine unresolved.
- [ ] Track PSSharedGoods local-SID authored maintenance separately: derive the exact AccountDomainSid instead of TrimEnd("-500") and explicitly dispose AccountManagement/search objects. A synthetic valid SID ending in a zero demonstrates over-trimming; the current machine's observed results match the correct domain SID. Do not repair the pinned corpus silently or attribute this defect to the compiler.

- [x] Qualify unchanged Get-WinADForestDetails installed-RSAT exception/provider hosted boundary. Thirty original/generated observations match across both Windows hosts using a real client-side ADIdentityNotFoundException and verified offline directory/network providers. Typed replica fallback, partial continuation, filtering, writable/credential forwarding, extended indexes and cached caller isolation are covered. Strict rejects both targets. No complete-method or individually observed region gain: 544/565 emitted, 21 retained, thirteen justified hosted and eight unresolved.
- [ ] Track PSSharedGoods forest-details authored defects separately: restore ProgressPreference in finally across early returns and cached paths; use the intended Test match for port probing; read NetBIOSName before removing a cached domain so its NetBIOS index is pruned. All three effects reproduce in original/generated offline probes and remain preserved in the pinned compiler oracle.

- [x] Qualify unchanged Get-ComputerSMBInfo hosted local native enumeration. Twelve original/generated observations match on both Windows hosts with real authored native declarations, complete local results, filtering, repeats and caller assembly refusal. Strict rejects; one region is not individually credited. No new complete-method gain: 544/565 emitted, 21 retained, fourteen justified hosted and seven unresolved.
- [x] Qualify the unchanged public Get-ComputerSMBShareList local path beyond its earlier assembly-refusal-only proof. Fresh child processes on PowerShell 7/net10 and Windows PowerShell 5.1/net472 invoke the exact exported original/generated command with the verified local machine name and SkipDiskSpace. Both match five initial/repeat/filter/empty cases per host against a separately enumerated complete native buffer. The compiled public callbacks run; the private helper remains hosted. Strict rejects both targets, and no new complete method is counted. The [comparison](../Benchmarks/PowerShellCompilation/Corpus/m29a-smb-public-local.json) records hashes and safety limits; remote, disk-space, partial-buffer and deployment behavior remain open.
- [ ] Extend hosted qualification only where a real workflow needs more than the six bounded WPF paths. Set-PasswordRemotely has controlled native-call and real initialization/refusal proof; live account changes remain unqualified and require an explicitly authorized disposable target. Keep runtime-created C#/native dependency translation as a separate open reusable design requirement.
- [ ] Repair PSSharedGoods SMB source ownership separately: free allocated failure/partial buffers in finally, iterate entriesread, and define resume/error semantics before claiming remote/partial-buffer support. Do not weaken compiler guards or change pinned corpus sources to hide authored defects.

- [x] Qualify Set-PasswordRemotely as an explicit hosted native-call boundary. Twenty-six original/generated observations match across both Windows hosts with a distinct owned call type, real Add-Type initialization/refusal, reflected declaration, target aliases, streams, binding and errors. Strict rejects both targets. No live password operation, automatic discovery, plaintext erasure or compiled gain is claimed. At that checkpoint, retained qualification was fifteen justified hosted / six unresolved WPF functions.
