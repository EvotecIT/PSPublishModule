# PowerShell compiler: observed support gaps

For measurements from both fixed external packets, see the [coverage report](PowerForge.PowerShellCompilation.Coverage.md). The historical results below describe earlier compiler revisions.

Retained Hybrid executables can invoke a bundled `.ps1` in a child scope with
`&`. The file body can use a literal `$PSScriptRoot` path or a supported
`Join-Path` expression with a literal child name. The executable verifies the
selected staged file at the call. The dependency lock includes the child
script's supported literal dependency declarations and resources. The native
PowerShell host binds the child's parameters and runs its body. Caller
functions can compile and remain available from their authored declaration.

Computed command targets outside the guarded path forms, calls from a nested
function or script block, and using the same file as both a caller-scope
compilation input and a child-scope entry remain outside this contract.
The caller can use its authored PowerShell host for those paths.

An eligible single-file Hybrid module can compile startup assignments, branches,
data statements and function declarations in the importing scope. PowerShell
binds import arguments and initializes module-scoped classes and enums.
Compiled functions can construct those types and use their identity in typed
storage and `[OutputType]` metadata.
PowerShell runs authored class methods. Function-local data classes support
constant initializers, selected scalar types, one-dimensional arrays and literal
`ValidateSet` validation. Methods and inheritance in function-local classes, and
references from a separate script block to a function-local class, still use
hosted source.

Strict `net10.0` executables lower supported pipelines to typed CLR loops
inside ordinary statements and supported control-flow blocks. A pipeline can
emit directly, supply an explicit `return`, or populate an explicitly typed
array. Bounded filters, scalar maps and terminal `Select-Object -First` share
the same record order and stopping rules. Null reference arrays contribute
one null record to a filter or map. The take stage skips null records. An
empty array contributes no records. A map can increment an enclosing Int32
local with a proven finite bound. The recursive filesystem form also
supports constrained Int32 counters with a surrounding catch for overflow.

Pure filters can also feed a terminal local advanced function through the
existing typed collection binding. The admitted function initializes one
Int32 accumulator in `begin`, updates it with range-proven addition,
subtraction or multiplication in `process`, and emits it once in `end`.
Strict rejects possibly overflowing reducers. A typed array can also feed a
local advanced function that emits homogeneous scalar records from its
lifecycle. A terminal `Select-Object -First` can stop that producer before
it resumes after its final selected record. On the PowerShell 7 profile the
admitted `clean` clause runs once and discards its success output. Fallible
cleanup requires an exhaustive local catch. A Strict executable can pipe a
typed array through two local advanced functions in a statement or
explicit return. The first stage's stable scalar output type must match
the second stage's exact by-value parameter type. The stages deliver records
synchronously and clean up in source order. Composed result capture, longer
chains, and general command binding still require the PowerShell host.

Property expansion covers known scalar members such as string length,
TimeSpan ticks and filesystem names. Terminal filesystem projection supports
ordered string fields from the known file record. The bounded filesystem and
explicit-header CSV contracts preserve supported local input paths, scalar
interpolation and selected error paths. General provider paths, open CSV row
usage, calculated properties, parallel stages and full interactive progress
display still require PowerShell. Detached console output uses UTF-8. A pinned
Windows PowerShell console can replace an authored Unicode glyph under a
different output code page.

The installed NativeAOT application comparisons pass for three declared
workloads on Windows x64 and Linux x64. The same six Linux cases pass on
an isolated filesystem without either runtime. Clean Windows execution for
these applications remains open. The observations cover the published
inputs, resources and failure cases. [Installed application coverage](PowerForge.PowerShellCompilation.Coverage.md#installed-strict-nativeaot-applications).

The fixed Gallery packet emits **753/753 complete units (100%)**, up from
114/753 (15.14%) and the preceding 720/753 (95.62%). Pester emits 491/491 and
PSFramework emits 176/176. All ten Hybrid artifacts build, import, and pass
their invocation probes. The packet retains zero source units.

Native-bound Hybrid functions can use public, non-nested types from authenticated
delivered managed DLLs, including supported closed generic types, one-dimensional
arrays and closed containers. Actual loading, conversion, attributes and type
identity remain with PowerShell. Same-assembly-identity compatibility variants
can share a type name within a non-conflicting dependency graph; distinct assembly owners remain ambiguous. Assemblies
with native imports, accelerators outside the authenticated literal maps, nested/open generic types and
unsupported constrained accesses keep their existing guards. Borrowed `Ast` and
`FunctionDefinitionAst` parameters and `CompletionResultType` use native binding.
Caller-directed `break` and `continue` also use PowerShell flow control. A
qualified literal or computed label can select a matching loop in the caller.
Admitted function `exit` statements use the active SDK's exit conversion and
script termination. Switch predicates that transfer outside their own body stay
hosted. None of these forms adds general dependency-type or caller-transfer
support to Strict.

Literal type aliases can now be identified from authenticated delivered
registration scripts whose native `TypeAccelerators.Add` helper consumes a
literal type map. Their targets must already belong to the qualified dependency
metadata. Compilation reads those scripts without executing them or loading the
DLL. The native parameter binder resolves the alias at invocation time; removing
an alias before the first call still fails, and restoring it permits recovery.
Returned script-block literals and array/dictionary-held literals in module
functions can use the compiled callback owner when every child body qualifies.
Executable roots and functions that require a defining module remain hosted. Borrowed session,
variable, cmdlet, dynamic-parameter, syntax-tree and parameter-metadata objects
retain SDK identity. Local callers of native functions also use native binding.
These are reusable syntax and type rules, with no module-name eligibility tests.
Nested function declarations can defer parameter and typed local resolution
until invocation. Qualified casts can use the runtime type in overload
selection, including when the surrounding `catch` observes the error. Literal
module `Add-Type` loads and locked, directly dot-sourced class files can supply
these runtime identities. Arbitrary type registration and deferred alias binding
combined with `clean` or function-local type declarations still use hosted source.

Hybrid binary modules can retain a top-level `switch` whose branches, including
the default, produce literal relative `.ps1` paths. The result feeds a direct
`. (Join-Path $PSScriptRoot $choice)` load. Every alternative must exist within
the module and belong to the dependency closure. The generated module checks
the selected path before loading it. PowerShell parses the selected file in
the importing scope, allowing alternatives to declare the same class and
use types declared by the root module. Strict and executable builds require
their own supported source closure.

Hybrid module functions can split direct arrays across local assignment targets
and preserve single array records from a captured command or statement. The
host owns the assignment order, typed storage conversions and wildcard switch
matching. Multiple assignment discards pending records if its right-hand side
exits before assignment. Supported inline SDK and delivered generic parameters retain their
native types, and two ordinary same-name declarations in one source file take
effect at their authored positions. Functions in separately loaded source files
enter command lookup when their declarations run. Ambiguous names and unsupported
declaration metadata can still require retained source.

Native Hybrid binding can also borrow public types from a Windows system module
declared in `RequiredModules`. The compiler reads and locks metadata from the
system module directory or a DLL resolved from its explicit declaration in the
GAC, after checking the host and image architectures. Windows owns the DLL and
its dependencies. PowerShell imports the module through the authored manifest
and binds its runtime objects.
Static access and supported assignment can follow an earlier admitted literal
`Add-Type` invocation in the same execution block. Type loads outside the
documented forms and unsupported function-local class shapes retain hosted source.

Advanced native executable roots support `begin`/`process`/`end` on the explicit
`net10.0` Windows x64 target. Both host profiles prove the underlying lifecycle
semantics; this does not establish Windows PowerShell executable packaging.
Generated module manifests also preserve the legacy `ModuleToProcess` key
without adding a contradictory `RootModule` entry.

The seven-workload packet emits 183/196 units and 183/183 functions. All seven
workloads pass across 34 scenarios. The GitHub helper library, PowerShell
installer, Scoop installer, GetBIOS, Autopilot, Locksmith2, and Classic
Locksmith pass on original, built and installed surfaces with compiler input
withdrawn for artifact observation. The installers use native module
adapters, verified payloads over loopback HTTP, actual extraction/process behavior
and process-local registry replacements. The PowerShell and CMD shims execute
offline help; the Unix shim is only created and target-checked. GetBIOS requires
all four compiled nested vendor helpers and actual report files, with controlled
WMI, Dell, remoting, privilege and UI boundaries. Autopilot requires its complete
advanced script root in the explicit Windows x64 artifact and executes the
delivered public native-entry factory with controlled CIM sessions and actual
CSV files. Console execution covers startup/help. Its default census remains
0/1 without an explicit runtime target; application qualification is separate.
Locksmith2 emits and exercises all 100 owned functions on PowerShell 7.6.6.
Its five scenarios use read-only Auditing in an approved lab and local
fixtures for console, environment, reports, issues and searcher behavior.
Classic Locksmith emits and observes all 44 owned functions across three
scenarios with in-memory ActiveDirectory objects and controlled directory
responses. The public read-only audit, incomplete-input behavior, and local
record and proposal checks match across the same three surfaces. Live hardware,
Graph and GitHub services, live classic Locksmith execution, directory or CA
changes, exhaustive branches, MSI/global installation and direct installer
executable packaging remain outside the qualified scenarios.

Historical inventory: 2026-10-11. This section preserves the October 3 retained-function snapshot and earlier M29/M29a discovery and qualification checkpoints. The compiler continuation is integrated in main; the five-module historical census has not been rerun; the external and public packets use the dated report above. The [next milestones](PowerForge.PowerShellCompilation.NextMilestones.md#current-continuation-october-11-audit) own current work and exit gates; the [assessment](PowerForge.PowerShellCompilation.Assessment.md) owns execution evidence.

The October 3 same-input five-module census records **545/565 complete functions on `net10.0`** and **542/565 on `net472`**, with no lost complete methods or regions from still-retained functions. The [two-target qualification ledger](../Benchmarks/PowerShellCompilation/Corpus/m29a-qualified-portfolio.net10-net472.json) binds the result to compiler base `7cc6b9fd55625f0671787f4b311f932d1de0b72a` and records all stable function IDs, pinned source identities, report hashes, and regression comparisons. Both targets retain six promoted regions. These are source-analysis results; execution evidence belongs to the named workflows in the assessment.

| Pinned module | Complete methods, net10.0 | Complete methods, net472 | Retained, net10.0 |
| --- | ---: | ---: | ---: |
| PSSharedGoods | 273/282 | 272/282 | 9 |
| PowerInfoblox | 65/66 | 65/66 | 1 |
| PSScriptTools | 101/109 | 99/109 | 8 |
| platyPS | 40/40 | 40/40 | 0 |
| CleanupMonster | 66/68 | 66/68 | 2 |

The three additional legacy-target residuals have explicit causes: `Join-UriQuery` needs `System.Web.HttpUtility` outside the generated reference set; `Get-FolderSizeInfo` and `Test-EmptyFolder` need `System.IO.EnumerationOptions`, which is unavailable on `net472`. The [retained-function ledger](../Benchmarks/PowerShellCompilation/Corpus/m29a-retained-functions.net10.json) names the twenty modern-target residuals and preserves their hosted-boundary or future-work dispositions. The October 3 unchanged seven-workload census records 130/183 functions and 130/196 total units, with five promoted regions and no regression against its recorded checkpoint. Neither census grants execution or live administration coverage.

The native launcher argument defect from the October 11 audit is fixed in the current source. Ordered AST invocation preserves repeated unknown names and remaining-argument order; `Build_HybridNativeScriptRootPreservesOrderedUnboundArguments` exercises an emitted artifact against PowerShell. The same audit also corrected same-line unit identities and platform-specific test reporting. See the [assessment](PowerForge.PowerShellCompilation.Assessment.md#october-11-admitted-contract-audit) for those historical results.

### Frozen M29 discovery baseline

The five unchanged M29 module packets contain 565 source functions. The final same-input Hybrid census emitted 341 complete functions on `net10.0` and 340 on `net472`; 224 and 225 respectively remained hosted. The [per-function ledger](../Benchmarks/PowerShellCompilation/Corpus/m29-portfolio-ledger.net10-net472.json) records exactly which ones. An emitted method may itself call PowerShell. A retained function may contain a promoted typed region. Neither count is a percentage of the PowerShell language.

| Pinned module | Complete methods, net10.0 | Complete methods, net472 | Retained, net10.0 |
| --- | ---: | ---: | ---: |
| PSSharedGoods | 205/282 | 204/282 | 77 |
| PowerInfoblox | 49/66 | 49/66 | 17 |
| PSScriptTools | 22/109 | 22/109 | 87 |
| platyPS | 22/40 | 22/40 | 18 |
| CleanupMonster | 43/68 | 43/68 | 25 |

The final-source five-packet, two-target census summary has SHA-256 `250abe61cdc546b8f8ac91258e243249fe761abff7ec6ba16db9bfd8900e9982`. Its `net10.0` feature-impact counts below are **affected source units**, not distinct functions unlocked by one fix; categories overlap, and a diagnostic can also occur inside an emitted Hybrid method. The reported “sole” count is only a visible single-feature explanation, not proof that emission and execution would follow if that feature were relaxed.

| Reported gap family | Affected units / visible sole, net10.0 | Concrete observed form |
| --- | ---: | --- |
| Broad `syntax.unsupported` | 99 / 83 | An umbrella for different control-flow, collection, member, and capture rules; it is not one implementation task. |
| Parameter metadata | 66 / 60 | Mostly `[OutputType(...)]` whose CLR type cannot be resolved to the current single-type metadata contract; 64 units are in PSScriptTools. |
| Parameter types | 21 / 10 | Target-unavailable or unresolved authored types, including platyPS `PSSession` and external AD types. |
| Nested function definitions | 19 / 6 | Functions declared inside a function or statement body need closure, scope, and lifetime behavior. |
| Method-invocation expressions | 12 / 12 | Eleven reported diagnostics are calls inside observed `catch` boundaries; argument effects and caught-error identity are not yet preserved there. |
| `Register-ArgumentCompleter` | 9 / 5 | PSScriptTools registration has a PowerShell host/session effect and no admitted typed equivalent. |
| `begin`/`process` lifecycle | 9 / 0 | Advanced function lifecycle and its missing lowering contract occur together. |
| File-scoped class/enum declarations | 8 / 3 | The three ResolveType-dependent reflection functions now compile and match unchanged originals on both Windows hosts. Their bounded argument-attribute class stays hosted with native lazy metadata and import/cache ownership. Horizontal-rule enum parameters now qualify through native binding while their enum declarations stay hosted. DirectoryStat now qualifies implicit construction and mutation with its simple data-class declaration retained in PowerShell; arbitrary authored types are not admitted. The separate pinned powershell-yaml packet now emits 14/14 complete methods on both Windows targets through qualified literal enum values/defaults and invocation-owned references for unoptimized local storage. Forty original/generated parsing, scalar conversion, serialization, option/error and owned-file cases match per host; copied managed dependencies have their expected identities and hashes. This adds a real third-party workflow; it does not make the module runtime-free. |
| Typed nested script blocks | 6 / 3 | A delegate or explicit hosted boundary is needed for the observed captures. |
| Parameter defaults | 5 / 0 | Runtime-evaluated defaults, including platyPS `$Encoding`, are outside the current typed parameter contract; PSScriptTools also reports `ValidateScript` metadata separately. |
| Unqualified `Write-Verbose` | 6 / 0 | The host can resolve a different command than the built-in provider; this often co-occurs with other blockers. |
| Runtime scope | 5 / 0 | `$PSBoundParameters` and `$PSCmdlet` uses require their PowerShell invocation context. |
| Unqualified `ForEach-Object` | 4 / 0 | Some PSScriptTools/platyPS pipelines retain runtime command resolution. The special bounded PSScriptTools file loader is already recognized for source discovery; that does not compile every `ForEach-Object` invocation. |

The broad syntax group contains these **specific observed gaps**. Counts here are diagnostic occurrences in the five `net10.0` census packets, so they are useful for finding examples but must not be added to the affected-unit table:

| Authored form or effect | Observed occurrences | Current boundary |
| --- | ---: | --- |
| Capturing statement output into a typed variable or return | 14 plus 3 enclosing-return diagnostics | Requires a qualified success-stream host and a safe target/return transfer; `Get-ObjectPropertiesAdvanced` is one retained PSSharedGoods example. |
| Dictionary or `[pscustomobject]` values assembled from statements or conditionals | 11 dictionary and 3 note-property diagnostics | This frozen count predates bounded native-hosted conditional and single-command values. Broader statement values remain unqualified; `Convert-FolderEncoding` is one PSSharedGoods example. |
| Member invocation within `catch` | 11 | Error identity and argument side effects must survive the boundary; `Get-LocalComputerSid` is one retained PSSharedGoods example, not an approved execution probe. |
| Nested definitions | 39 combined syntax diagnostics | A single authored definition can produce multiple diagnostics; `ConvertTo-JsonLiteral` is one PSSharedGoods example. |
| `begin`/`process` blocks | 9 diagnostics for each block | Pipeline lifecycle, stream behavior, stop, and cleanup remain jointly hosted. |
| Object-valued `switch` and observed `$_`/`$switch` state | 7 object-type and 8 automatic-variable diagnostics | Scalar switch lowering does not cover these runtime-dependent shapes; `Convert-Size` is one retained example. |
| Indexed mutation through an unsupported receiver | 5 target and 5 direct-return diagnostics | The current typed rule handles narrower arrays, lists, and dictionaries; `Get-ComputerPorts` is one retained example. |
| Subexpressions and nested script blocks | 10 diagnostics for each | Several PSScriptTools forms need explicit statement-output and closure rules. |
| Range operator `..` in the observed expression shape | 6 | PSScriptTools reached an unbound `DotDot` binary operator; other range shapes must be checked independently. |
| Labeled `break`/`continue` | 4 labeled-break diagnostics plus labeled-continue cases | CleanupMonster control transfer is not represented by the current typed loops. |
| Bare `throw` outside a supported catch and `throw` of a string | 3 PSSharedGoods throw-statement diagnostics plus PowerInfoblox examples | `New-PSRegistry` is one retained example. Preserve PowerShell error construction and continuation rather than treating bare `throw` as an ordinary CLR rethrow. |

The next syntax work is ranked by *reachable functions*, not diagnostic count. The M29 build ledgers show the following sole visible `syntax.unsupported` candidates; these are leads for qualification, not promised method gains:

| Family | Observed functions | Useful offline path | Qualification boundary |
| --- | --- | --- | --- |
| Object-valued `switch` | Five PSSharedGoods and four PowerInfoblox retained functions at the frozen baseline | `Convert-Size`, `Get-InfobloxDNSRecordValueField`, and three runtime-valued conversion workflows are offline probes | Direct string-parameter, bounded command-result, and invocation-owned runtime-value forms are qualified separately. Regex/wildcard/file forms, effectful labels, and broader command-pipeline capture remain hosted. |
| Captured statement output | Five PSSharedGoods and three PowerInfoblox retained functions at the frozen baseline | `ConvertFrom-ScriptBlock` inspects an AST without invoking the passed script block | Direct `[Array] = foreach` now has bounded Hybrid proof. Other target types, enclosing returns, AD, logging-file mutation, and WAPI calls need separate semantics or safe offline boundaries. |
| Range `..` | Six diagnostics, all in PSScriptTools `Show-ANSISequence` | No complete offline workflow unlocked by range alone | That function also has lifecycle, nested-definition, command, and runtime-scope blockers; range is deferred until a representative reachable use appears. |

The first bounded `switch` slice recovered a direct, top-level exact switch over the same authored `[string]` parameter in a Hybrid native function. Its scalar type guarantee rejects preceding commands, member calls, and rebinding. On unchanged PSSharedGoods, `Convert-Size` and the deprecated `Set-EmailBodyReplacement` gained complete methods on both targets; only `Convert-Size` was executed offline. The later runtime-valued slice qualifies `Convert-ExchangeSize` through host-owned variable lookup and enumeration, preserving a parameter removed and recreated as an array by a preceding `Select-String` callback. It does not relax the scalar guarantee. The PowerInfoblox command-result condition uses a separate success-record capture contract.

A second bounded Hybrid slice collects success records from direct `[Array] $target = foreach (...) { ... }` assignments through the existing native output collector. Unchanged PSSharedGoods `ConvertFrom-ScriptBlock` gained a complete method on both targets and matched four offline original/generated cases on PowerShell 7 and 5.1. A later bounded slice admits direct literal member assignment from conditional statement output, such as `$Data.Properties = if (...) { ... }`. The unchanged PSSharedGoods `Get-ObjectPropertiesAdvanced` gained a complete method and matched offline original/generated cases on both hosts, with its hosted command regions still explicit. Its method replaces a former partial region. The current affected-packet count is **209/282** (`net10.0`) and **208/282** (`net472`); same-input CleanupMonster remains **43/68** on each, with no lost retained-function regions. These figures update only those packets, not the frozen five-module baseline table above. Other typed captures, return transfers, and command-result success streams still need their own contracts. The [assessment](PowerForge.PowerShellCompilation.Assessment.md#milestone-29a-sixth-slice--direct-member-conditional-output-capture) records exact evidence and limits.

The PowerInfoblox local-command switch is a separate success-stream case. Its earlier read-only two-function packet emitted the helper but retained `Get-InfobloxDNSRecordValueField` (**1/2** complete methods), and original-only probes established zero/many/error behavior under module-session helper rebinding. The bounded Hybrid native rule now captures the authored condition command's success records before executing any clause, then compares each record against literal string labels in source order. The helper remains resolved and invoked by the PowerShell host. On the same unchanged two-function source, both methods now emit and original/generated offline probes match 13 normal and shadowed-helper cases on PowerShell 7 and Windows PowerShell 5.1, including zero, two, mixed-case, and partial-output-then-throw behavior. A same-input full PowerInfoblox `net10.0` explanation rose **51/66 → 52/66** complete methods without losing a previously emitted method or a region of a still-retained function. Strict rejects the source. Broader switches with observed automatic variables, nonliteral labels, or command-bearing clause bodies stay hosted; no full-module generated execution or fresh full-portfolio claim follows from this slice. See the [assessment](PowerForge.PowerShellCompilation.Assessment.md#milestone-29a-eighth-slice--native-command-result-switch-iteration) for exact evidence.

The next bounded clause-output form is a literal string split on a literal comma, as in unchanged PowerInfoblox `Get-InfobloxDNSRecordPreferredField`. It uses the existing PowerShell-owned split operation and success-output writer; the command condition remains hosted. The three-function mini module now emits all three methods on both targets, and 14 offline original/generated cases match on PowerShell 7 and 5.1, including field order and cardinality. The full PowerInfoblox packet reaches **53/66** complete methods on each target, with no previously emitted method or still-retained region lost. The `net10.0` comparison is **52 → 53** for this slice; `net472` compares with an older **51/66** checkpoint and includes both qualified command-result switch functions. See the [assessment](PowerForge.PowerShellCompilation.Assessment.md#milestone-29a-ninth-slice--literal-comma-split-switch-output). Arbitrary split patterns and effectful clause bodies remain outside this admission.

### Recorded PSSharedGoods triage before hosted literal values

A same-input Hybrid `net10.0` explanation at branch head `158fe3438` reported **209 complete methods and 73 retained functions** among 282 authored functions (JSON SHA-256 `2aa53f6f2769f4e5622ea43a5e948150018e301237980902b9271be480389044`). Of the retained functions, 52 had one reported cause. This predates the hosted literal-value, captured-return, direct-range, and native indexed-value slices; the pre-interpolation affected PSSharedGoods packet emitted **220/282** on `net10.0` and **219/282** on `net472`. These older blocker counts have not been recomputed. A sole diagnostic is not a promise that changing that rule alone produces equivalent generated execution: authored state, command effects, and packaging still need artifact proof. The following were distinct retained functions in that earlier packet, unlike the frozen five-packet diagnostic totals above.

| Sole reported blocker at the earlier checkpoint | Retained functions then | Next proof or reason to keep hosted |
| --- | ---: | --- |
| Indexed value use outside the direct-return contract | 4, including the three country-conversion functions | Those three country functions now emit through Hybrid native binding and match offline original/generated cache, map, and repeated-call behavior on both Windows hosts. Other indexed shapes still need separate proof. |
| Native method invocation inside `catch` | 4, including `Get-PSSubRegistry` and `Test-ComputerPort` | Preserve caught-error identity and argument side effects; registry and network operations are not offline execution probes. |
| Indexed mutation with a receiver outside the current typed set | 3, including `ConvertTo-FlatObject` | Bounded variable/property interpolation now uses the invocation-owned assignment operation. `ConvertTo-FlatObject` emits and matches unchanged-source recursive offline flattening on both Windows hosts. `Get-ComputerPorts` also emits but remains unexecuted; other machine/file-facing examples and computed effectful keys need separate proof. |
| `-is`/`-isnot` against a type not statically resolved on the target | 3, including `Convert-Office365License` | Resolve the authored type in the selected artifact; do not substitute a different CLR type or execute tenant-dependent paths. |
| Captured output into a still-unqualified target | 3, two AD functions and `Set-LoggingCapabilities` | Keep provider/file effects hosted until a safe target and offline effect boundary exist. |
| Return inside captured statement output | 2, `Convert-BinaryToIP` and `Convert-UAC` | Both now emit and match bounded original/generated offline execution on both Windows hosts. `Convert-BinaryToIP` also required direct native `foreach` range admission; its warning commands remain hosted. |
| Switch observing `$_`, `$PSItem`, or `$switch` | 2 earlier diagnostics, `Resolve-Encoding` and `Convert-Color` | The ownership diagnostic correction alone gained no methods. Both functions now emit and execute through the separately qualified runtime-valued exact-switch owner. Broader matching, deferred blocks, and command-condition forms still need their own contracts. |

The qualified Hybrid return transfer lets a direct statement-output assignment release earlier success records and the returned value while exiting the enclosing function. An `@(...)` capture instead discards its pending records on that transfer. Both still run authored `finally` blocks. The unchanged `Convert-UAC` function proves the direct form in an offline mini module on PowerShell 7 and Windows PowerShell 5.1; the captured command pipeline inside it remains PowerShell-hosted. Direct native `foreach` can now consume the existing host-owned range result through the host enumeration binder. Unchanged `Convert-BinaryToIP`, which combines that range with `@(...)` capture, gained a complete method and matched seven offline original/generated cases on each Windows host. Its two `Write-Warning` sites remain hosted, Strict rejects it, and this does not establish arbitrary range sizes, other platforms, or full-module generated import. The [assessment](PowerForge.PowerShellCompilation.Assessment.md#milestone-29a-eleventh-slice--native-range-in-direct-foreach) records the evidence and limits. Native indexed-value binding subsequently qualified five in-memory PSSharedGoods functions, including the three country conversions; their script caches and PowerShell invocation remain host-owned.

### October 3 pinned portfolio and ordinary script forms

The October 3 same-input Hybrid census covers **565 stable function IDs on each target** and emits **545 complete methods on net10.0** and **542 on net472**, with twenty and twenty-three retained functions respectively. The table below separates method emission from executed workflows. The [two-target qualification ledger](../Benchmarks/PowerShellCompilation/Corpus/m29a-qualified-portfolio.net10-net472.json) records every disposition and both no-loss comparisons; the [retained-function snapshot](../Benchmarks/PowerShellCompilation/Corpus/m29a-retained-functions.net10.json) preserves named causes and boundaries. The guarded disk-type change is included in this complete census. Unchanged Set-DnsServerIpAddress, Remove-Runspace, New-Runspace, Start-Runspace and Stop-Runspace retain their bounded both-host offline proofs, with caller-owned disposal and provider effects stated in the [assessment](PowerForge.PowerShellCompilation.Assessment.md). Invoke-CommandCustom and the explicitly identified emission-only gains remain unexecuted. Hybrid methods can delegate operations to PowerShell; these counts establish neither runtime-free translation nor execution of every emitted function.

Object and dictionary literal values now accept a direct local call-operator invocation such as `Result = & $callback @arguments`. The existing native command-capture owner preserves argument evaluation, zero/one/many success records, child scope, shared object identity, failures and property order. This form remains PowerShell-host-backed; it does not turn dynamic command resolution into a CLR intrinsic. Unchanged CleanupMonster Get-InitialCloudDevices and five pure helpers match original/generated offline inventory projection on both hosts, including safety and duplicate-name rules. Only provider retrieval, logging and the clock are replaced at the test boundary; no tenant or administrative action runs. Strict and existing command/dependency contracts remain intact.

Closed List, Dictionary, HashSet and Nullable containers now recursively propagate the existing qualified SDK element contracts and host requirement. This supports parameters, constructors and nested containers through the existing native binder; it does not admit arbitrary SDK or dependency types. Both-host original/generated proof covers binding conversion, collection/object identity, failure/finally effects, closures and unchanged offline Request-ADSIDHistory selection. Remove-ADSIDHistory and Invoke-ADSIDHistoryCleanup gain emission only. Static element types are checked against the actual target: PSSerializer is a normal class in the pinned PS5 reference but static in PS7. Unrepresentable C# generic signatures remain hosted; valid object-valued runtime-name array conversions still emit. At that checkpoint, PSSharedGoods Remove-ChildItems and Remove-FileItem lost a collection co-blocker but stayed hosted for reference/catch contracts. The later Type-factory slice qualifies Remove-FileItem on owned DotNetDelete paths; the later native-reference-parameter slice also qualifies Remove-ChildItems through owned SkipTopFolder paths. No AD query or mutation was executed.

Native assignment and increment targets now admit bounded arithmetic, parentheses and single-expression subexpressions over the existing qualified key grammar. Commands, method calls, statement bodies, traps and redirections inside keys remain hosted; untyped targets remain Hybrid-only. Both Windows hosts preserve key/RHS order, key types, mutation results, error metadata/positions and finally traces. Unchanged Format-TransposeTable matches direct and pipeline output for object and ordered-dictionary inputs, legacy modes and sorting. Get-ComputerNetwork gains emission only; no CIM/network execution is claimed. A reproduced RHS-position defect was corrected by distinguishing simple-assignment failures before the key from compound-assignment failures after the key; the independent targeted confirmation found no remaining actionable issue.

Bare `throw` outside a catch now binds as a native null-valued throw. The parser marks this form as non-rethrow; bare throw inside a catch retains the existing handled-exception path. Both Windows hosts preserve ScriptHalted, source position, continuation/preferences and finally traces, including a helper invoked from a caller catch. Three unchanged registry wrappers match offline invalid-hive Stop/Continue behavior and unregister traces with throwing mutation stand-ins and zero mutation calls. No registry mutation or general registry workflow is qualified; runtime-free bare non-rethrow remains closed.

Hybrid `-is` / `-isnot` now accepts runtime targets and lazily resolved authored type names through the active native invocation. Both operands retain left-before-right evaluation, and type resolution occurs only on the reached branch. Missing names and invalid targets preserve positioned PowerShell errors; Strict/runtime-free targets retain their static-type requirement. The unchanged file reader and offline license string mapper match originals on both Windows hosts. The reader's authored BOM-classification quirks are preserved. The subsequent closed-value receiver slice resolves `Convert-FileEncodingSingle`'s observed-catch co-blocker: Type literals used only in Boolean predicates and closed array-returning CLR receivers do not become Type arguments. The unchanged converter now emits and matches conversion, backups/collisions, skips, WhatIf, lossy rollback/override and missing-file catches on both Windows hosts. Type/object arrays, casts, indexing, unknown wrappers and GetType transformations keep their guards.

Hybrid dictionary literals can now preserve computed and non-string key identity through native insertion, with key-before-value evaluation and positioned null/duplicate errors. Ordered-map enumeration, mixed-key lookup and unchanged normalization have both-host proof. Request Disable/Move qualification is confined to ReportOnly with throwing administration stand-ins; actual AD mutation remains unqualified. The runtime-free String-key route is unchanged. Multiline/formatted error parity, the older net8.0 host and other platforms were not qualified by this slice.

Literal labeled `break`/`continue` now resolve case-insensitively to the nearest matching enclosing loop within the same authored body. Compiler-owned destinations preserve loop advancement, finally cleanup and native foreach state restoration. A nearer matching switch, dynamic or missing labels, callback boundary escape and captured-output crossing remain hosted; Strict/runtime-free admission is unchanged. The unchanged selector has 60 offline selection cases per host; optional provider, date/pending-list/cache integration and administration effects remain unqualified. Labeled transfers originating in authored catch or switch clauses were inspected but not directly executed by this wave.

The later historical table still describes the earlier 380/565 checkpoint. Its sole-cause counts are not current residual counts.

Literal script blocks passed directly to a method now use the same compiled callback factory as assigned blocks. The method remains PowerShell-bound; fully eligible callback bodies become private CLR methods. Dynamic free-variable reads, `$_` for collection methods, `$args` for delegate conversion, creation timing, and child closure eligibility retain their existing owners. Unsupported child bodies or lowering failures retain the surrounding function. Metadata blocks and blocks inside hosted command pipelines do not enter this value route. The drop in scriptblock.typed diagnostics is not a claim that every block works: some residual child/owner failures now appear in other diagnostic families. Ordinary nested named definitions now use private compiled callbacks and statement-time native registration. Filters preserve their process clauses, and function-header parameters use the canonical parameter view with their original metadata. Unsupported child bodies, workflows, and dynamic parameters remain hosted; Strict does not admit these native declarations.

The module rows above use the current retained-function inventory. Earlier numbered values in the narrative are historical checkpoints. The string-to-numeric static call in unchanged `Convert-ToDateTime` retains its original/generated offline proof on both hosts; it remains PowerShell-runtime-backed, and other static overload families remain unqualified.

Literal script-block clauses in an unlabeled exact switch now use fully compiled private callback methods with native predicate invocation, local scope, captured-record Boolean conversion, current-item state, and module-owned constant identity. Unchanged CleanupMonster compliance selection is qualified offline on both Windows hosts. Unsupported child bodies, escaping predicate `break`/`continue`, command-result predicates, regex/wildcard/file/labeled forms, and runtime-free Strict remain outside this extension. This is Hybrid compilation with PowerShell runtime semantics, not a dependency-free C# switch.

Assigned native `@(try { ... } catch { ... } finally { ... })` now uses the existing output collector and assignment owner. Both-host proof covers handled records, explicit null, escaping errors retaining previous storage, typed conversion failure, return through finally, and repeated calls. Escaping break/continue remain hosted; runtime-free Strict remains rejected. The unchanged SQL metadata workflow normalizes its query arguments and error text under a rebound offline provider; this does not qualify a live database, arbitrary nested capture bodies, or SQL query safety.

Hybrid native typed `@(...)` capture uses the existing collector and authored assignment owner, including element conversion. The previously observed exception-type difference was caused by the catch bridge always using the general typed-handler matcher. It now preserves the native single-untyped-catch wrapper and uses the general matcher only for typed/mixed handlers. The temporary literal-only `PSB2940` guard has been removed after both-host original/generated proof of conversion failures, callbacks, previous storage, typed/mixed catches, source positions, and finally behavior. Persistent local/parameter constraints and equivalent `local:` spellings are covered. This is not runtime-free Strict support. Guarded-vector fallback remains available for co-blockers, and capture-exiting loop transfers still fail closed. Provider operations and arbitrary nested bodies are not qualified by these probes. The [catch-identity comparison](../Benchmarks/PowerShellCompilation/Corpus/m29a-catch-identity-comparison.net10.json) proves all five explanations are byte-identical to the accepted 425/565 ledger, so this correction adds behavior proof without claiming more pinned methods.

Direct catch-owned reads of unqualified `$_` and `$PSItem` now select the existing native invocation owner in Hybrid mode. The simple CLR parse/catch observer no longer requires pipeline parameter metadata to compile. Both-host probes preserve nested error restoration, alias identity, rethrow, finally, and previous automatic state, and an unchanged offline `Convert-IPToBinary` workflow preserves warnings and its authored catch under a rebound helper. Deferred blocks and inner switches do not qualify through the enclosing catch; the whole-function binder still enforces its other contracts. Runtime-free Strict remains closed. The [catch-state comparison](../Benchmarks/PowerShellCompilation/Corpus/m29a-catch-state-comparison.net10.json) preserves all five module dispositions at 425/565; no additional pinned emitted function is claimed.

Resolved constructor receivers now remain distinct from authored Type values in observed-catch arguments. A whole `::new(...)` expression recursively checks its arguments instead of treating the constructor's type receiver as the resulting value. Transformed or collected Type arguments retain their guards. The new report and folder workflows exposed a second correctness gap: the authored `[pscustomobject]` alias consumes `PSTypeName` as type-name metadata, not a note property. These literals now select the existing native custom-object converter after ordered value evaluation; ordinary custom-object literals retain their prior path. String, empty, null, numeric, and array metadata agree with original execution on both hosts. Runtime-free Strict and explicit PSObject-cast semantics are not broadened by this metadata path.

The literal-enum and indexed-conditional slice recorded **228/282** PSSharedGoods methods, up from **225/282**; that checkpoint reached 230/282 after access increments. `Get-PSSubRegistry` and `Get-PSSubRegistryComplete` have unchanged-source original/generated execution proof on both Windows hosts. A later fixture-only wave qualifies `Set-LoggingCapabilities` without a log path: caller-map and module-default mutation, empty cleanup, switch presence, identity, and repeated invocation match on both hosts; filesystem creation/rotation remains unqualified. The earlier three runtime-switch gains remain qualified. No previously emitted method or region of a still-hosted function was lost. The last full `net472` packet remains the earlier **219/282** observation; both-host builds and execution do not refresh that full packet. Earlier packet counts in the triage narrative remain historical checkpoints.

Literal static enum-field arguments and their simple aliases now use the existing native invocation owner without being mistaken for authored `System.Type` values. Enum transformations such as `.GetType()` retain the type-argument guard. Simple indexed assignment from `if` output uses the existing native capture/assignment owners; complex index effects and runtime-free Strict capture remain unqualified. The registry probe covers local authored reads and caught conversion errors, not remote registry administration. `Get-FolderEncoding` is now qualified: its generic pipeline diagnoses actually referred to member/index increments. The native compiler owns those increments, including nested indexed storage; method/command-bearing mutation targets and runtime-free Strict access mutation remain outside admission.

The new switch owner preserves runtime cardinality and PowerShell item conversion instead of inferring scalar input from a member name. The encoding workflow matches zero/many results from an isolated `ToUpperInvariant` type-data override; the size workflow matches a parameter removed and recreated as an array by a shadowed command. Synthetic artifact probes cover item mutation, case sensitivity, repeated stringification, direct and callback `break`/`continue`, `return`, and normal state restoration. An independently found compound-pipeline array-record mismatch was reproduced on both hosts and corrected by keeping that condition hosted. Strict, regex/wildcard/file forms, effectful labels, and labeled runtime switches remain outside the new admission. See the [assessment](PowerForge.PowerShellCompilation.Assessment.md#milestone-29a--invocation-owned-runtime-valued-exact-switches).

Direct returned `[string]$script:Value` `.Length` and `[string[]]$script:Values` indexing now have a narrow Hybrid native-invocation route, proven on both Windows PowerShell hosts in a seven-function fixture. The conversion can run a PowerShell callback, so it is not a runtime-free string operation. Derived values and effectful indices remain outside this new selection. No direct matching cast was found in the tracked PSSharedGoods or CleanupMonster full-module packets, and the external three-packet census has not been refreshed for this slice; the five-module method totals above are unchanged claims, not a new census result. Four older negative fixture assertions were separately reconciled against original/generated native-bound execution, including caller command resolution; they were stale typed-only expectations, not four compiler gains.

| Authored form and examples | Retained / sole reported | Result, effects, and current disposition |
| --- | ---: | --- |
| Scalar `switch` whose condition binds as `Object` | 6 / 6 at the recorded baseline | These are distinct shapes. The two PowerInfoblox command-result forms use a success-record collector. `Convert-ExchangeSize` and PSScriptTools `Format-Value`/`Format-String` now emit through the runtime-value owner and match offline both-host execution, including nested switches and multiple pipeline records. CleanupMonster's member-call shape needs its own safe workflow proof. |
| `switch` with observed `$_`, `$PSItem`, or `$switch` (`ConvertTo-InfobloxDNSRecordCreateBody`, `New-ANSIBar` at the recorded baseline) | 11 / 8 | Reads inside the switch need runtime-owned item and iterator state. The observer distinguishes unrelated function reads. `New-ANSIBar` now emits and matches standard/custom characters, gradient modes, spacing, aliases, and verbose output on both hosts. Other shapes remain separately qualified or hosted; these residual diagnostic counts have not been recomputed. |
| Conditional/statement values in dictionaries or `[pscustomobject]` note properties (`Get-FolderEncoding`, `Get-PSProfile`) | 11 / 6 dictionary; 7 / 5 note-property at the recorded baseline | One ordinary named command can now supply a literal value through a hosted Hybrid capture with PowerShell's zero/one/many collapse. This does not translate the command to CLR, admit multistage pipelines, or qualify arbitrary statement values; current residual counts require a fresh breakdown. |
| Statement-output assignment or return (`Add-InfobloxNetwork`, `Convert-BinaryToIP`) | 7 / 3 target; 3 / 2 enclosing return | These are frozen baseline counts. Direct Hybrid captured-return transfer and direct native range iteration now promote `Convert-UAC` and `Convert-BinaryToIP`; other targets remain separately qualified or hosted. |
| Nested script blocks and nested function definitions (`Set-PSAnsiFileMap`, `New-ExternalHelp`) | 20 / 9 blocks; 22 / 4 definitions | These are frozen diagnostic counts, not the current retained total. `New-ExternalHelp` now has a native-bound Hybrid lifecycle with hosted script-block/command behavior and direct execution proof. Broader closure, invocation scope, automatic variables, lifetime and host command identity need separate contracts; Strict has no blanket admission. |
| Unavailable or unresolved authored parameter/CLR types (`New-MarkdownHelp`, `Convert-HashtableString`) | 27 / 14 parameter types | Generated signatures must preserve authored type identity and package availability. External MAML/PowerShell/AD/WPF dependencies remain hosted or fail closed until target-specific proof. |
| Member invocation inside `catch` (`Get-PSSubRegistry`, `Test-EmptyFolder`) | 13 / 12 at the recorded baseline | This is not a blanket current catch restriction. The native guard concerns authored Type-valued arguments under observed catches; direct type/closed alias catch-all shapes have bounded proof. Remaining transformed/effectful type arguments and typed-catch variants need their own contracts. Registry, file, and network effects require scoped execution evidence. |
| `begin`/`process` lifecycle (`Merge-MarkdownHelp`) | 12 / 0 | Pipeline cardinality, streams, stop, and cleanup co-occur with other blockers. This is a hosted lifecycle, not twelve ready method gains. |

Three small standalone sources established the original `net10.0` distinction: `Get-Date -Format yyyy` had one typed Strict executable unit and original/generated Windows x64 execution proof; dynamic-format date and `ForEach-Object` script-block roots were hosted in Hybrid and rejected in Strict. The private Hybrid root path now emits a sequence of direct dynamic-format date and `ConvertTo-Json` commands with hosted command regions, with original/generated execution proof on `net10.0`/Windows x64. Only the first command can consume a prebound string parameter; later ones use literals. A later bounded native-root route emits an ordinary terminal `ForEach-Object` process pipeline while keeping its command and script block PowerShell-owned; other forms remain hosted. A direct dynamic-format `Get-Date` can emit inside both qualified advanced and basic Hybrid functions through their native command host; their authored binding contracts remain distinct. Other eligible Hybrid roots still report `artifact.executable-script-root` when retained. Earlier explanation hashes in the [assessment](PowerForge.PowerShellCompilation.Assessment.md#milestone-29a-current-portfolio-explanations) are historical snapshots. The [Hybrid entry contract](PowerForge.PowerShellCompilation.HybridEntryContract.md) records the admitted boundary and remaining proof requirements.

The earlier PSScriptTools observer correction kept **59/109** methods and corrected causes without new execution. The runtime-valued switch owner now raises the same pinned `net10.0` packet to **63/109**: `New-CustomFileName`, `New-ANSIBar`, `Format-Value`, and `Format-String` all gain complete methods and match original/generated offline execution on PowerShell 7 and 5.1. The packet retains all 121 unit IDs and loses no prior method or region. `New-PSFormatXML`, `Write-ANSIProgress`, and `Get-LastModifiedFile` remain separately blocked. The filename workflow preserves hosted command resolution through a fixed session clock; formatting probes exercise nested switches, multiple pipeline records, aliases, value types, and verbose streams. This is mini-module execution, not a full generated PSScriptTools import or a new full `net472`/five-module census. See the [assessment](PowerForge.PowerShellCompilation.Assessment.md#milestone-29a--cross-module-runtime-switch-qualification).

**Ordinary command shapes also need attention.** The [module quickstart](PowerForge.PowerShellCompilation.ModuleConsumers.md) uses `Get-Date -Format yyyy`. A fresh one-function Hybrid build on both Windows hosts emits its complete CLR method with one hosted command region; the original and generated imports return the current integer year, and both honor a session function shadowing `Get-Date`. The earlier description of the whole function as retained was too broad. The new bounded intrinsic binds a literal `-Format` to a runtime-free string result only when command identity is safe: a canonical module-qualified call, or an unqualified call in a host-free Strict target without a local shadow. Dynamic formats, PowerShell's named `FileDate*` formats, other parameters, and an unqualified Hybrid call keep runtime resolution. The no-argument `Get-Date` rule remains. PSScriptTools also reports unqualified `Write-Debug`, `Write-Host`, `Write-Warning`, `New-Object`, and `ForEach-Object`; PSSharedGoods reports `Write-Host` and `Select-Object`; `Out-String` is hosted in PSScriptTools. These are observed invocation forms, not claims that every use of each named cmdlet is unsupported.

| Representative source shape | Result or effect to preserve | Current qualified route and remaining gap |
| --- | --- | --- |
| `Get-Date` with no arguments | One local `DateTime` value | Direct runtime-state binding with safe command identity; an unqualified Hybrid call remains session-resolved. |
| `Get-Date -Format yyyy` or a literal .NET pattern | One culture-formatted String | Direct binding with safe identity in this M29a slice; unqualified Hybrid invocation stays a hosted command inside an emitted method when the surrounding function is admissible. Named `FileDate*`, variable formats, and other parameter sets remain outside the rule. |
| Hybrid executable top-level statement | Script parameter binding, command lookup, success/error streams, and exit behavior | The scalar private-root route admits a sequence of direct `Get-Date` or `ConvertTo-Json` calls with hosted command sites; only the first may read a prebound string parameter. A separate source-locked native-root route admits bounded typed statements, ordinary top-level function declarations and their direct calls, qualified direct stream commands, and bounded `ForEach-Object`, `Where-Object`, `Select-Object`, `Group-Object`, and `Sort-Object` pipeline stages on explicit Windows x64/net10 targets. The commands and complete pipelines remain PowerShell-owned regions inside a compiled root. Unchanged external Fibonacci, FizzBuzz, 100-doors, Two-sum, and Longest-string scripts have original/generated execution proof on that target; recursive Fibonacci host crossings are slow. A synthetic compiled root also matches empty and scalar early `return` through `finally`; no unchanged application establishes that return shape yet. Nested `exit`, dependency declarations, other commands, caller context and broader lifecycle shapes retain hosted fallback pending separate proof. |
| PSScriptTools `[OutputType('Name')]`, multiple types, or `ParameterSetName` | Advisory `Get-Command` output metadata, not a value guarantee | Non-whitespace literal string names and resolvable CLR type lists now propagate in source order, including repeated attributes with one literal `ParameterSetName` each, on advisory-metadata-capable Hybrid binary modules. They do not become return-type guarantees. Dynamic, mixed, unresolved CLR type expressions and whitespace-only names remain hosted; runtime-free Strict targets reject advisory-only collections. The 66/60 diagnostic baseline above predates these bounded implementations. |
| Unqualified stream commands | Stream records, preferences, command lookup, error behavior | Direct warning, verbose, debug, information and error sites in the bounded Windows x64/net10 Hybrid native script root now run as PowerShell command regions in the active invocation. Focused artifacts match warning/success order, explicit verbose/debug/information action output, nonterminating error continuation and `-ErrorAction Stop`; a same-source `Write-Warning` shadow resolves to the authored function. Other parameter, preference, imported-shadow, redirection, record-identity and command shapes still need their own proof. This does not change the frozen `Write-Verbose` diagnostic count above or named-module coverage. |
| `ForEach-Object`, `Where-Object`, `Select-Object`, `Group-Object` or `Sort-Object` with script-block or pipeline input | Pipeline order/cardinality, `$_`, script-block scope, downstream streams | Terminal direct `ForEach-Object`/`Where-Object`, their qualified filter/map composition, a direct `Where-Object` property comparison before terminal `Select-Object`, and bounded group/sort/select utility stages can run as complete PowerShell-owned regions inside an emitted Hybrid Windows x64/net10 executable root. Unchanged external FizzBuzz, 100-doors, Two-sum and Longest-string scripts match original/generated output; focused artifacts cover cardinality, multiple groups, calculated projection and state. This does not translate these cmdlets or script blocks to CLR. A mutating `Where-Object` filter before `Select-Object -First 1` has focused stopping proof. Alternate parameters, splats, mutating calculated expressions, nonlocal transfers, broader stage layouts, same-source shadows, other effectful upstream producers, Strict and other hosts remain unqualified or hosted. |
| Statement output captured into an assignment or return | PowerShell success-stream enumeration and no-output distinction | Direct `[Array] = foreach` and direct literal member `= if` are qualified in Hybrid on both Windows hosts. The 14 syntax diagnostics and three enclosing returns are the frozen baseline, not a fresh residual count; other targets and returns remain outside the proven contract. |

The admitted Windows x64/net10 executable `Where-Object { ... } | Select-Object -First 1` shape now has focused stopping proof with an upstream filter that mutates script state: original and generated roots select the same record and leave the same mutation trace. The complete pipeline still runs in PowerShell. Other effectful producers, cleanup and error paths, additional hosts, and runtime-free projection remain open; this proof changes none of the five pinned module counts.

The separate pinned PowerShellForGitHub helper assessment now emits **10/10** functions, up from **9/10** on the same source, after exact SDK `InvocationInfo` was qualified for Hybrid native binding. The unchanged `Write-InvocationLog` function executes against an in-memory log provider on both Windows hosts with matching explicit/default invocation metadata, redaction, exclusion and binding failure. Strict and Hybrid without native host binding still reject it. This is borrowed PowerShell invocation data, not a runtime-free CLR replacement or proof of the full GitHub client. The [comparison](../Benchmarks/PowerShellCompilation/Corpus/m29a-invocation-metadata-comparison.json) records source and validation hashes. The fixed five-module **544/565** count is unchanged; none of those packets declares an `InvocationInfo` parameter.

The pinned Scoop installer is now **23/24 complete emitted functions** in a read-only same-source assessment, with zero regression against its older baseline. Four unchanged helpers match original/generated offline execution on PowerShell 7 and Windows PowerShell 5.1 for entry selection, command discovery, information output/color restoration, and verbose diagnostics. The installer itself was not run. `Exit-Install` stays hosted because its `break` and `exit` branches transfer control to different caller/process boundaries; admitting it as a normal CLR method would need a qualified entry/lifetime contract. The [Scoop comparison](../Benchmarks/PowerShellCompilation/Corpus/m29a-scoop-safe-helpers.json) records evidence and limits. This separate third-party packet does not change the fixed five-module **544/565** count or establish a runtime-free installer.

The separate inspect-only external assessment reports **Locksmith 13/44** and **Locksmith2 21/100** complete emitted functions on `net10.0`, with no complete workload execution. Locksmith's unresolved authored AD parameter types must not be admitted by pretending they are CLR types in the generated artifact. Locksmith2 prominently hits unresolved `[OutputType]`, member calls in `catch`, and unavailable `ErrorRecord` reference shapes. `Test-IsADAdmin` and `Test-IssueExists` have documented hosted dispositions in the [assessment](PowerForge.PowerShellCompilation.Assessment.md); they are not safe targets for an AD execution probe. Provider calls such as `Get-AD*`, network requests, prompts, and installer operations remain explicit host/effect boundaries until separately qualified. The external assessment evidence SHA-256 is `5e409b06e136b463caa5dd1c44b47ca852cd2deee579653529e61d0a091ab682`.

Unchanged PSSharedGoods `Convert-ExchangeItems` emits on both Windows targets through a hosted-module `Object` return for known scalar string/value-type branches. Eight original/generated calls match per host, and a separate fixture reaches both branch types. That slice's packet counts were **220/282** on `net10.0` and **219/282** on `net472`; they are historical checkpoints. Runtime-free Strict libraries still reject this heterogeneous return. Its attempted scalar admission of `Convert-ExchangeSize` was withdrawn after a rebinding mismatch; the later runtime-valued contract above now preserves that behavior and qualifies the function.

For the next implementation selection, split each retained function's co-blockers and identify a safe unchanged-source workflow. The formatted-date quickstart, bounded `[OutputType]` forms, direct string-parameter `switch`, direct `[Array] = foreach` capture, and direct member conditional capture have qualified slices above; their unqualified variants remain explicit. The largest frozen diagnostic group was parameter metadata, but its 66 affected units were **not** 66 ready-to-compile functions. A support claim should name the exact form, mode, host, command-resolution assumption, and remaining PowerShell boundary, then show original/generated behavior and same-input no-loss results. The [M29a checklist](PowerForge.PowerShellCompilation.NextMilestones.md#milestone-29a--make-ordinary-powershell-forms-useful) defines that proof without requiring the broad artifact matrix on every edit.

Literal casts of compiled script-block values to supported closed delegate signatures now reuse the same callback owner. Both-host artifact proof covers Action, Predicate and Func arguments, dynamic scope, return conversion, multiple records, discarded Action output, escaped callbacks, and failure/finally behavior. Generic runtime type names now use PowerShell's parsed type-name shape before native resolution. Strict retains its existing bounded Boolean conversion contract. This removes a callback co-blocker from ConvertTo-WPFGrid, Test-ExpressionForm and Trace-Message, but all three remain hosted because independent control-flow or WPF/runspace types are unresolved. The unchanged offline Trace message-append fixture qualifies fallback only. At the delegate-cast checkpoint, counts stayed 453/565 with 112 retained; that slice claimed no complete function gain. Array-shaped runtime names, failed nested type source positions, session type changes, UI/STA scheduling and full-module execution are not newly qualified.

Static method receiver syntax no longer taints a closed scalar/value result as an authored Type argument. The proof follows the exact analyzed value boundary, transparent parentheses and closed method chains; literal string concatenation and the native interpolation String result retain their qualified owners. Unknown wrappers, indexing/collections/raw subexpressions, casts, object/Type returns and unresolved members remain conservative. Both-host artifacts qualify unchanged CleanupMonster Merge-ADComputerHTMLReportData on owned files, including Unicode, streaming-sized input, missing-data errors and destination preservation. Its authored Windows missing-data path leaves a temporary file because cleanup precedes writer disposal; generated behavior matches that limit. Rename-Hashtable gains a method but was not executed in this slice. The current portfolio is 455/565 with 110 retained and no method or retained-region loss.


Literal static calls with a single applicable, nongeneric fixed-arity all-string overload now select invocation-owned conversion when their arguments are direct declared object/untyped parameters or literal strings. PowerShell still owns conversion and method invocation. Unchanged `Get-WinADOrganizationalUnitFromDN` emits and matches eight offline DN cases on both hosts; a separate probe covers real CLR `ToString` effects/failure, invalid patterns and finally. Overloaded, optional/params, computed and broader argument forms gain no admission from this selector. Runtime-free Strict stays closed. No AD operation is involved in the DN string helper. Counts rise 482 → 483/565 with no method or retained-region loss.


Exact SDK `PSMemberTypes` and `CommandInfo` identities now join the qualified host-data policy. They require a PowerShell reference and active native invocation; runtime-free Strict, unavailable authored types, and unrelated SDK/runspace/provider types remain closed. Unchanged PSScriptTools member inspection compares 36 cases per host, including the authored 5.1 scalar Where errors. Unchanged external platyPS help-name logic compares ten cases per host with real warning records and loose basic-function arguments. Command metadata and container identity have separate synthetic proof for `CommandInfo[]` and `List<PSMemberTypes>`; other recursively admitted container forms have no separate execution claim. No full module, provider or administration operation executes. Counts rise 483 → 485/565 with no method or retained-region loss.

Distinct trailing direct-local CLR output references now preserve both Parser.ParseInput outputs through the existing native invocation owner. Exact Parser and HashtableAst SDK identities remain host-dependent; Strict stays closed. Unchanged Convert-HashtableString matches 14 direct/repeated-pipeline observations per Windows host, including syntax errors and SafeGetValue rejection of command expressions without executing them. Ten synthetic observations per host cover replacement, typed-reference failure, CLR stringification callbacks/failure, error positions and finally. Convert-CommandToHashtable remains hosted because New-Variable-created slots need a separate storage contract. Method-body exceptions after output writes and partial constrained-writeback failure remain unqualified. Coverage rises 485 → 486/565 with no method or retained-region loss.

Simple assigned switches now use the existing native success-output collector after ordinary switch binding. Unchanged recursive dictionary copying matches six cases per Windows host with container types, input preservation and root/nested identity separation. Eight synthetic cases per host cover cardinality, break/continue/return, terminating failure, source positions, state restoration and finally. Unchanged external Infoblox DNS selection matches 41 offline observations per host through in-memory query/schema/selection providers; real WAPI and the actual selection helper are not qualified. Runtime-free Strict and capture-exiting labels remain closed. The two remaining retained syntax.switchstatement cases now emit and execute, bringing coverage 486 → 488/565 without losses; this does not qualify every switch form.

Literal static member reads through variable receivers now reuse native member semantics in Hybrid functions. Unchanged PSSharedGoods rights mapping matches 18 original/generated cases per Windows host; runtime Type identity, rebinding, missing/null/non-Type receivers, observed error positions and finally have 16 synthetic cases per host. Runtime-free Strict and authored type availability remain closed. The calculation never changes ACLs. Undefined/scoped receivers and effectful static getters have no new dedicated proof. Coverage rises 488 → 489/565 without method or retained-region loss; 76 functions remain retained.

Ordinary qualified hosted pipelines can now provide object/dictionary literal values through the existing native whole-pipeline capture owner. The surrounding literal construction compiles; commands such as ForEach-Object remain PowerShell operations. Unchanged Get-WhoIs matches 12 offline cases per Windows host with in-memory REST and clock providers; 16 synthetic cases preserve cardinality/types, local mutation, property order, error positions and finally. Typed invocation continuations, explicit suppression, background/redirection and Strict retain existing ownership. Real HTTP/ARIN, full module execution and broader stream/command variants remain unqualified. Coverage rises 489 → 490/565 without losses; 75 functions remain retained.

Direct declared object-parameter interpolation and literal equality/inequality now use the existing Hybrid native invocation owner. Unchanged Add-ToHashTable and Set-EmailBodyPreparedTable match 56 offline cases per Windows host; callback/equality/failure probes add 14 cases. Native interpolation uses the host string binder, preserving wrapped scalar behavior, culture, OFS and error continuation. Concatenation retains its separate conversion contract. Strict and broader transformed/scoped reads remain closed. Coverage rises 490 → 492/565 with no losses; 73 functions remain retained. No email or external operation runs.

Resolved static member values now have a bounded Hybrid argument proof: inert scalar/vector fields preserve CLR facts; closed non-Type class-valued reads use the existing native SDK owner. Encoding/culture/thread values and owned-file/error cases match both Windows hosts. Scalar property arguments, Type-producing transformations and unknown result shapes remain guarded. Coverage stays 492/565 with no losses. CleanupMonster inventory child exit and Test-ComputerPort instance reference invocation are newly exposed co-blockers, not accepted workflow gains; neither AD nor network execution is claimed. Deliberately failing or side-effecting getters have no new dedicated proof.


Direct try assignment now reuses Hybrid native success-output capture: `$value = try { ... } catch { ... } finally { ... }`, including qualified dictionary destinations. Unchanged GpoZaurr Boolean/XML projection emits one complete method and matches 16 offline cases per Windows host. Record cardinality, rollback, catch/finally, typed conversion and return have focused differential proof; Strict remains closed. At that checkpoint, try-valued literal entries and nested captures were unqualified; the later literal-value slice below qualifies their bounded forms. Enclosing-loop transfers, unavailable authored catch types and return-from-catch execution remain open. Five-packet coverage stays 492/565 without losses; GpoZaurr is additional executed coverage rather than a gain in those packets. Get-WinADForestDetails remains hosted with its retained region, now exposing the loop-transfer co-blocker. No AD/GPO operation runs. See the assessment's direct try assignment section for exact evidence and limits.


The literal-value slice now qualifies those two pinned offline leads: GpoZaurr ConvertTo-XMLSystemServices and ConvertTo-XMLPrinterInternal emit complete native-bound methods on net10.0/net472 and match 24 original/generated observations per Windows host. Shared statement-value IR and the existing collector preserve Boolean/date fallback, record cardinality, construction order, caught errors/finally, nested literal/array capture and source maps. No new complete function is added to the five existing packets: their inventory stays 492/565 with zero losses. Strict, explicit return/trap, escaping loop transfers, unavailable catch types and direct void conversion remain guarded. See the assessment's literal try capture section for exact evidence and limits.

The Management-owned enum conversion slice now qualifies Get-ComputerSystem and Get-ComputerOperatingSystem through active-host resolution and conversion. Both emit complete native-bound methods and match 36 offline original/generated observations per Windows host. Missing/loaded dependency behavior, operand order, error positions and success/failing callbacks have focused proof. The generated DLL bootstrap no longer auto-loads Management via Join-Path. Other unknown types and Strict stay closed. Five-packet coverage rises 492 to 494/565 without losses; full census remains net10.0 only, with focused artifacts on both Windows hosts.


Explicit throw operands that do not statically establish a CLR exception now select the existing Hybrid native invocation owner, without requiring unrelated parameter-validation attributes. Ordinary basic and advanced literal throws preserve metadata, partial output, terminating error identity and source position on both Windows hosts; arbitrary values retain callback/finally proof. Unchanged PowerInfoblox search and DNS-view functions have offline provider proof on both hosts. Strict remains closed for non-CLR throws. See the [throw comparison](../Benchmarks/PowerShellCompilation/Corpus/m29a-native-throw-comparison.net10.json).


Native reference calls now acquire actual optimized and unoptimized local cells, carrying optimized-slot metadata through bound IR and lowering. Mixed storage and instance methods use the existing native overload binder, with receiver-before-argument evaluation, native constraints and the last authored argument sequence point. Callback-retained references preserve mutation during and after invocation; module-owned AllScope storage matches on both Windows hosts. The obsolete synthetic writeback path is removed. Distinct trailing locals, scoped/member/alias restrictions and literal-static overload admission retain their guards. Unchanged Initialize-ModulePortable has both-host owned-file import and failure proof; no downloads or external modules are installed. Test-ComputerPort remains emission-only. See the [instance-reference comparison](../Benchmarks/PowerShellCompilation/Corpus/m29a-instance-reference-comparison.net10.json).

Simple Hybrid native captured assignments now preserve transfers to resolved enclosing local loops. Both-host proof covers collapsed/array/nested output, literal labels originating in a switch, member destinations, unchanged storage on transfer, errors and finally cancellation. This supersedes the earlier blanket capture-transfer boundary above; compound assignment, missing/dynamic labels, nearest-switch escape, callbacks and Strict retain their guards. The unchanged Get-WinADForestDetails catch body is qualified in an offline driver, but the full function remains hosted for its unavailable AD exception type. Get-ADServiceAccountsToProcess's authored `continue 2` remains an unresolved label boundary, not an invitation to treat it as nesting depth. The captured-loop checkpoint stayed **505/565**, with **60 retained**, zero method/region losses and zero new complete pinned functions from this slice. See the [captured-loop comparison](../Benchmarks/PowerShellCompilation/Corpus/m29a-captured-loops-comparison.net10.json) for evidence and limits.

Method-led Hybrid pipelines now select the same native whole-pipeline owner as other ordinary pipelines. Unchanged Get-ObjectEnumValues emits a complete native-bound method on both hosts and retains offline map/identity/error/stop/cancellation/reimport proof. The authored method producer and ForEach-Object stage still execute through PowerShell; this closes the surrounding function's ownership gap without claiming runtime-free pipeline translation. A returned-pipeline error defect exposed during qualification is corrected: binding and analysis preserve one native error owner through the implicit success-output rewrite, avoiding duplicate ErrorVariable entries. Scalarized captures retain their error boundary. The seven-function qualification packet matches 113 original/generated observations per host; Strict rejects all seven. This checkpoint reached **506/565**, with **59 retained** and zero method/region losses. See the [method-pipeline comparison](../Benchmarks/PowerShellCompilation/Corpus/m29a-method-pipelines-comparison.net10.json).

Exact host-provided WebRequestSession constructor receivers now use the existing native invocation owner. Unchanged New-WebSession emits a complete method and matches 23 offline original/generated cookie/session observations per Windows host. Bare type literals, type arguments and unknown constructors keep their separate boundaries. Fresh parser-owned runtime type names correct a reproduced first-use lookup failure without importing a module or sharing a resolved type cache. The current five-packet inventory reaches **507/565**, with **58 retained**, no lost complete methods and no lost regions of still-retained functions. Construction and cookie operations remain PowerShell-host backed; no HTTP request runs. See the [host-session comparison](../Benchmarks/PowerShellCompilation/Corpus/m29a-web-session-comparison.net10.json).

Resolved scalar-argument static methods returning System.Type now qualify as the sole argument of a native invocation observed by untyped catch-all handlers. Existing native dispatch preserves factory/construction errors, CLR stringification, argument order, assignment and finally. Unknown transformations, casts, delegate-bearing factory overloads, typed catches and Strict retain their guards. The unchanged Remove-FileItem workflow emits one complete method and matches seven owned-file/directory cases per host using explicit DotNetDelete, plus WhatIf/missing/failure behavior; its COM branch is unexecuted. The [Type-factory comparison](../Benchmarks/PowerShellCompilation/Corpus/m29a-type-factory-comparison.net10.json) records the 508/565 checkpoint and links the complete baseline ledger.

Exact SDK `[ref]` parameters, one-dimensional reference arrays and qualified List containers now use the native function binder. Reference-valued `[ref]$local` expressions acquire the actual variable cell, preserving forwarding, constraints and retention after return. Both host-type support and native binding are required; scoped storage and Strict stay closed. The unchanged child-removal helper matches seven owned filesystem cases per Windows host, including failure, WhatIf and zero retries. The final focused checks pass 18/18; the comparison records the detached-cell defect found during qualification and the corrected probe assumptions.

Resolved writable static enum properties now use the existing Hybrid native assignment owner, with target-member availability checked by the canonical reference policy. This preserves enum flags, conversion, compound operations, setter failures and finally rather than requiring the RHS to have an identical static CLR type. Both-host proof covers unchanged offline Infoblox connection setup. Strict uses its existing conservative CLR assignment contract; unavailable/readonly storage, enum fields and other static member families keep their boundaries.

Exact SDK PowerShell, RunspacePool and RunspaceFactory identities now use native invocation and binding on Hybrid targets. Existing array/container classification propagates both host-type and native-binding requirements. Borrowed pipelines preserve caller identity/reuse; the three unchanged pool functions have offline both-host output, stream, failure and driver-owned cleanup proof. This does not add an implicit disposal policy: Invoke-CommandCustom lacks authored disposal and remains emission-only; Stop-Runspace has failure cleanup limits. Runspace, PSSession, general cancellation/remoting and Strict remain outside this slice.

Exact SDK Runspace identities now use the existing native host binder with caller-owned lifetimes. Unchanged Remove-Runspace compiles and preserves task-created local runspace cleanup, WhatIf and busy refusal, pipeline binding, ID lookup and error positions on both Windows hosts. A separate caller-reference probe preserves identity and continued use after refusal. The function's authored state comparison and possible concurrent state changes are not repaired. Array/List resource signatures have semantic admission only; PSSession, runtime-free Strict, general cancellation and remoting retain their separate boundaries.

Ordinary single named-command values in if/elseif and loop conditions now select the existing native invocation owner. The active host still resolves and runs the command; compiled control flow uses captured success records and native truthiness, while foreach uses the existing native collection owner. Both-host probes cover zero/one/many output, rebinding, errors, repeated if/while/do-while/do-until/for evaluation, foreach cardinality and finally. Strict remains closed; compound/parenthesized/dynamic condition shapes, external executables and alias-specific behavior are not newly qualified. Existing hosted command-region routes can still compile without native binding and are not removed by this change.

### Caller-scoped control transfers: qualified hosted boundary

Four retained functions have safe original/generated rejection-path proof on both Windows hosts: Format-Stream, Test-ModuleAvailability, New-PSDriveHere and Invoke-ADComputerInventoryChildProcess. An unscoped `break` can leave the function and break its caller's loop; without a caller target it can stop the surrounding script. `exit` selects script/host termination, bypasses ordinary catch handlers and preserves finally. Replacing either with C# return or a catchable exception would change the authored contract.

The Hybrid artifacts preserve all four complete functions as hosted source. Twenty-eight bounded child observations match original/generated traces and exit codes across both hosts. A synthetic compiled marker checks mixed artifact delivery and adds no workload coverage. The portfolio stays 519/565 emitted, 46 retained. ConvertTo-WPFGrid and Out-More share the source-level transfer boundary but remain inspection-only; their GUI/paging workflows are unqualified. The [boundary record](../Benchmarks/PowerShellCompilation/Corpus/m29a-control-transfer-boundaries.net10-net472.json) separates these statuses and records exact provenance.

Keep these functions hosted until a reusable caller/control-flow ABI can propagate a non-error transfer through native invocation, identify the correct dynamic caller target, preserve catch/finally/stop behavior, and reconcile module and packaged script exit semantics. The compiler must preserve authored behavior; correcting a function author's intended early return is a separate source change.

### SDK command metadata and proxy generation

Unchanged PSScriptTools Copy-Command now emits a complete native-bound method. Seven original/generated observations on each Windows host compare generated source and execute local proxy functions, preserving defaults, aliases, pipeline records, errors, command rebinding and missing-command warnings. An additional probe preserves caller-owned CommandMetadata identity. Exact SDK CommandMetadata and ProxyCommand admission uses the existing host binder; runtime-free targets and PSSession remain guarded.

The same-input net10.0 inventory reaches 520/565 emitted and 45 retained, with no method or retained-region losses. Forward help and ConsoleHost are qualified; dynamic parameters, alternate help generation, editor integration and the private helpers remain unexecuted. The [comparison](../Benchmarks/PowerShellCompilation/Corpus/m29a-command-proxy-comparison.net10.json) records provenance, evidence and limits.

## Bounded native method argument conversion

Unchanged CleanupMonster Invoke-ADComputerInventoryAttempt now compiles through bounded native argument conversion inside catch-all handlers. Framework encoding/base64 calls, scalar/vector static overloads and the exact borrowed file-handle case retain PowerShell SDK conversion and dispatch. Overloads accepting object, Type, delegate or reference-cell parameters, and other unsupported parameter families, stay guarded. Typed catches and arbitrary caller-owned encoding receivers are outside this qualification.

The wrapper has offline original/generated proof for empty/data success, error files, stderr, absent markers, process-start failure and initialization/connection/query timeouts. Providers write only owned files and return in-memory process objects; no child process, AD or cloud operation runs. Conversion probes additionally compare side effects, conversion failures, error identity, coordinates and finally behavior on both Windows hosts. This adds one executed complete workload method, bringing the same-input net10.0 inventory to 521/565, 44 retained.

An assignment-only string-origin shortcut was rejected after review and reproduction showed that foreach, local aliases and reference cells could replace the value. The final rule preserves the original conservative provenance scan. The initial conversion slice also retained conditional method arguments after a caught source-column mismatch; the correction below closes that specific boundary. At that checkpoint, switch, try and loop argument trees remained outside the conversion exemptions. Strict remains fail-closed; none of these SDK-owned operations is runtime-free translation.

## Conditional argument error locations

Conditional collectors now preserve the source position of their selected output statement, including single variable and array expressions. Explicit hosted command statements hand their final SDK position to the shared error owner before restoring the native context. Expression captures retain their surrounding boundary, so indexing a parenthesized command result still reports the authored index expression when its result is null.

Original/generated probes compare caught error ID, exception type, message, line and column, side effects and finally behavior on both Windows hosts. They include empty/multiple/nested outputs, command branches with nested arguments, authored Type conversion errors and multi-argument method calls. Conditional array cardinality, partial-output errors, cleanup and reference-cell behavior have adjacent qualification. This is a correctness fix with zero additional emitted workload functions; the five-module portfolio remains 521/565, 44 retained.

Direct function-local enums and their same-function authored `-as` conversions now qualify through native SDK declaration and invocation-scope ownership. Unchanged PSSharedGoods Get-TimeSettings matches eight offline two-computer workflows per Windows host, with in-memory registry providers and separately compared warning records. Synthetic probes additionally preserve local visibility, repeated Type identity, independent-module isolation and forced reimport. This adds one executed complete workload method, bringing the current census to 522/565, 43 retained. Existing authored class/enum callback contracts remain intact. Conditional/nested/lifecycle declarations, mixed metadata, broader local enum consumers and runtime-free targets remain guarded; no registry, network or administrative operation is executed.

Closed native `$()` switch/try/loop collectors now qualify in caught scalar/vector method arguments through the shared statement-value/output/error owner. Both Windows hosts match 114 observations, including exact caught coordinates, cardinality, local break/continue, catch/finally output, command preferences/ErrorVariable and downstream stop. Value-use analysis preserves output-free for iterators without exempting nested consumed operands. Native switch enumeration advances the input position on every step. Explicit returns/traps, labeled or escaping transfers, unsupported switch forms and runtime-free targets retain their guards. This adds no complete pinned workload function; the current no-loss portfolio stays 522/565, 43 retained. Raw CLR enumerator failures, callback escape and general cancellation are not new qualification claims.


## Local reads in hosted pipelines

When the SDK selects an optimized local read at the input of a hosted pipeline,
the emitted function preserves that read through a pipeline statement, a
parenthesized capture, and a returned pipeline. The pinned PowerShell 7.6.6
and Windows PowerShell 5.1 probes see one read-breakpoint event when armed
before function entry and zero when armed inside the optimized invocation,
matching the source in all three forms. Command and pipeline execution still
uses the active PowerShell runtime.

## Basic functions with ordinary named commands

Strict binary modules can now emit basic functions that only need success
output, local statement error handling or loop cancellation. A valid bound
`-ErrorAction` controls advanced functions. Basic functions keep the inherited
preference for local statement errors.

The exported command is a binary cmdlet. PowerShell validates common parameters
before invoking it. For example, a basic source function may ignore
`-ErrorAction notAPreference`, but a binary cmdlet rejects that value during
binding. Callers that rely on loose common parameter arguments need a native
function surface. This restriction also applies to previously supported basic
functions exported as binary cmdlets.

The shared selector now chooses native Hybrid function binding when a basic function contains an ordinary single named-command pipeline. This preserves loose common-parameter-looking arguments and module command lookup while allowing the surrounding function to emit. The SDK still executes the command. Unchanged Set-TimeSynchronization matches offline configuration, provider failures and metadata on both Windows hosts; refusing global and in-memory module providers prevent real registry/service changes. Synthetic mixed and transitive command workflows retain the same public binding behavior.

The basic command-host checkpoint reached **523/565 emitted, 42 retained**, with no losses. Strict keeps the unqualified basic surface closed. Dynamic invocation, unsupported lifecycle/type/storage shapes and runtime-free command adapters retain their separate gates. See the [comparison](../Benchmarks/PowerShellCompilation/Corpus/m29a-basic-command-host-comparison.net10.json) and assessment for exact evidence and qualification limits.

## Native command values in finally

Immediate command truthiness and simple ordinary-local command assignments now qualify through the existing invocation owner. Both Windows hosts preserve warning/error preferences and captures, typed assignment conversion, error identity and source positions, continuation and cleanup after downstream stop. Member/index, other scoped, compound, automatic-variable and action-preference targets remain guarded. The unchanged New-HTMLProcessedComputers workflow has offline report staging/cleanup proof; Invoke-ADComputersCleanup gains emission only. The finally command-value checkpoint is **525/565 emitted, 40 retained**, with no method or retained-region losses. Hybrid still uses the PowerShell SDK; actual HTML rendering, filesystem effects, launch and administration are unqualified. See the [comparison](../Benchmarks/PowerShellCompilation/Corpus/m29a-finally-command-values-comparison.net10.json) for exact evidence.

## Caller-owned PSSession data

Exact SDK PSSession parameters, arrays and supported containers now use the existing native binder. Both host-type and native-function capabilities are required; runtime-free targets remain closed. Both Windows hosts preserve identity, name mutation, invalid binding, metadata, pipeline output and caller lifetime. Unchanged Copy-PSFunction matches 18 offline wrapper cases per host, and platyPS GetCommands matches 24 local-discovery/offline forwarding cases per host. All sessions stay unopened; no remote body executes. Four other platyPS gains are emission-only. The session-data checkpoint is **531/565 emitted, 34 retained**, with no method or retained-region losses. The [comparison](../Benchmarks/PowerShellCompilation/Corpus/m29a-session-data-comparison.net10.json) records exact evidence and source provenance.


## SDK coordinate data and progress records

Exact SDK Coordinates values now qualify through native binding, including arrays and supported containers. Both Windows hosts preserve scalar value copies, caller-owned typed-array and list behavior, nullable binding, metadata and invalid input. Strict and Hybrid without host/native capabilities remain closed. Unchanged Write-ANSIProgress matches 11 observations per host: authored ANSI character codes, pipeline and host-information records, validation, actual cursor-error identity/position, preferences and downstream stop. Successful cursor movement, physical rendering, Windows Terminal adjustment, ISE and default RawUI acquisition remain unqualified. The current census is **532/565 emitted, 33 retained**, with no losses. The [comparison](../Benchmarks/PowerShellCompilation/Corpus/m29a-coordinate-data-comparison.net10.json) records the source pin, per-function delta, validation and limits.


## Justified hosted caller-stack transfers

Two retained functions now have explicit both-host boundary evidence. Unchanged CleanupMonster Get-ADServiceAccountsToProcess uses `continue 2` when an account matches an exclusion. PowerShell interprets that operand as a label, not a loop-depth count. With no matching label, the observed call ends its caller script, even when called inside an ordinary loop; caller finally still executes. The no-exclusion case returns both accounts and continues normally. This is a source-level behavior to consider separately if the intended operation is to skip one account; the compiler must not silently reinterpret it.

Unchanged PSScriptTools New-PSDriveHere's invalid-folder-name `break` ends a plain caller script or breaks an enclosing caller loop. A function-local CLR return would preserve neither effect. Both Hybrid artifacts retain the authored functions and match originals on both Windows hosts; zero complete methods are counted. Strict rejects both functions on both targets. The [boundary evidence](../Benchmarks/PowerShellCompilation/Corpus/m29a-external-transfer-boundaries.json) and portable [driver](../Benchmarks/PowerShellCompilation/Corpus/ExternalWorkflows/ControlFlow/README.md) record source hashes, cases and limits. These two inventory entries are marked JustifiedHosted. Portfolio counts stay 532/565 emitted, 33 retained; other caller-transfer shapes remain unqualified.


## Justified hosted function exits

The remaining observed ExitStatementAst functions now have explicit both-host boundary evidence. Unchanged PSSharedGoods Test-ModuleAvailability's missing-module branch ends the caller script with code 0 in the controlled probe. Unchanged CleanupMonster Invoke-ADComputerInventoryChildProcess ends it with code 1 after configuration, readiness or query failures. Caller finally executes, but later statements do not. Success paths continue normally and the inventory body produces matching owned CSV/status files. Four Hybrid artifacts retain these bodies with zero complete methods. Strict rejects Inventory on both targets; Availability instead emits one method whose entire if statement stays in a PowerShell command region. Four additional Strict case/host comparisons preserve available/missing behavior. This is SDK-hosted statement execution, not runtime-free exit lowering. The [exit evidence](../Benchmarks/PowerShellCompilation/Corpus/m29a-exit-boundaries.json) records 14 original/generated case/host comparisons and a portable [driver](../Benchmarks/PowerShellCompilation/Corpus/ExternalWorkflows/Exit/README.md). These two entries are JustifiedHosted. CLR return or ordinary exception instrumentation must not substitute for a host-exit contract. General compiled function exits remain unsupported; this disposition adds no emitted coverage, and counts stay 532/565 with 33 retained.


Dynamic parameter declarations now qualify on Hybrid native host surfaces without
translating SDK discovery into CLR code. The unchanged discovery block is a
separate metadata field; exact generated executable-clause stubs still protect
shared declaration storage. No import-time discovery is introduced. Ordinary
invocation, argument-dependent command lookup, aliases/validation, discovery
failure, shared lifecycle locals, caller-variable reads, pipeline processing and
force reimport have focused proof. Clean plus dynamic discovery, legacy
parameter-only APIs and Strict retain their guards. Copy-HelpExample and Show-Tree
provide unchanged-source offline proof on both Windows hosts; a synthetic hosted
net10 executable exercises the same registration contract. Full module execution,
interactive providers, discovery inner source coordinates, non-Windows behavior
and runtime-free dynamic parameters remain unqualified.


## Borrowed Windows event-record data

Exact EventLogRecord inputs now qualify through the existing Hybrid native binder,
including scalar, array and supported containers. The host-type and native-function
capabilities remain required recursively; Strict stays closed. Unchanged pinned
PSScriptTools Convert-EventLogRecord emits a complete method on both Windows targets.
Twelve conversion and eight borrowed-identity observations match per host, using
the same two actual System log records for original and generated calls. The proof
preserves values, verbose records, binding errors, downstream stop, source positions
and partial output before a disposed-record failure. Caller-owned handles stay
caller-owned. No event-log writes, export, network or administrative operation runs.

The same-input portfolio reaches **535/565 emitted, 30 retained**, with all 584 unit
identities, retained regions and four justified hosted boundaries preserved. This
is one new executed workload function; four synthetic helpers add no workload count.
The [comparison](../Benchmarks/PowerShellCompilation/Corpus/m29a-event-record-comparison.net10.json)
contains hashes and safe projections rather than raw event payloads. EventRecord
base types, construction, general providers, CIM and non-Windows runtime behavior
remain unqualified.


## Hosted formatting and paging transfers

Unchanged Format-Stream and Out-More now have explicit both-host caller-transfer
qualification. Empty Format-Stream input ends a plain caller script or breaks an
enclosing loop. Out-More preserves the first page before a later process invocation
reaches its quit break; quitting on the last input returns normally. Caller finally
runs and ordinary catch is bypassed on transfer. Nonempty formatting and
More/All/Next/invalid-response paging cases resume normally.

Twenty-six original/generated case/host comparisons match under in-memory table
and queued input/host providers. No keyboard or screen mutation runs. Four Hybrid
artifacts retain the functions with zero complete-method gains, and four Strict
explanations fail closed. The portfolio stays **535/565 emitted, 30 retained**;
six retained entries are JustifiedHosted and 24 remain unresolved. The
[paging boundary evidence](../Benchmarks/PowerShellCompilation/Corpus/m29a-paging-transfer-boundaries.json)
records exact source pins, dispositions, outputs and caller continuation. Physical
rendering, multiline/help recursion, ClearScreen, transpose, arbitrary caller stacks
and non-Windows behavior remain unqualified. General native caller-transfer design
is still a separate capability, rather than a function-local return substitution.


## Declared managed dependency types

The unchanged platyPS packet now emits **38/40** complete methods, up from
32/40. The compiler reads public nongeneric top-level type identities from the
root manifest's contained, delivered `RequiredAssemblies` only after verifying
locked assembly bytes. Analysis, artifact generation, final explain and collision
rerouting use that same catalog. It never loads dependency code during analysis
or adds a generated CLR reference. Native parameter binding, static access and
plain casts resolve authored types through the active PowerShell host.

The six gains are `New-MarkdownHelp`, `Get-MarkdownMetadata`, `New-YamlHelp`,
`GetParserMode`, `SetOnlineVersionUrlLink`, and `ConvertMamlModelToMarkdown`.
Twenty-one original/generated observations match on each Windows host, including
real managed parsing/rendering, owned Markdown/YAML files, binding errors and
caller model mutation. A separate synthetic cast probe has 12 matching cases
per host; it does not add portfolio coverage. Dependency-valued casts that
constrain method overloads or index selection remain hosted until their exact
runtime type identity can be represented. Generic/nested dependency types,
`NewModuleLandingPage` and `ConvertPsObjectsToMamlModel` remain unqualified.

The same-input net10 portfolio reaches **541/565 emitted, 24 retained**, with
584 stable identities and no lost method or still-retained region. Six retained
functions have justified hosted boundaries; 18 remain unresolved. Focused owner
contracts and both-host execution support this wave. An adjacent NativeAOT test
failed on missing child-process linker tooling; that mixed run is not counted as
fully green. The [assessment](PowerForge.PowerShellCompilation.Assessment.md#milestone-29a-declared-managed-dependency-types)
and [per-function evidence](../Benchmarks/PowerShellCompilation/Corpus/m29a-managed-dependency-types.net10.json)
record the exact proof and limits. The broader support-gap goal remains open.


## Closed managed containers and advisory model metadata

Closed List, Dictionary, HashSet and one-dimensional array shapes can now use
root-declared managed dependency identities through Hybrid native binding.
OutputType metadata preserves authored names and parameter-set declarations
without establishing a CLR return-type guarantee. Dependency assemblies remain
runtime-owned; no generated foreign CLR reference is inferred.

The unchanged platyPS source now emits **40/40** complete methods. The two new
functions, NewModuleLandingPage and ConvertPsObjectsToMamlModel, match 14
original/generated observations per Windows host using actual command/help
metadata, managed models and owned Markdown files. The six earlier managed-type
workflows still match all 21 observations per host. Synthetic probes separately
preserve typed-container identity, caller-visible mutation, pipeline binding,
invalid values and mixed/repeated output metadata.

The fixed net10 portfolio reaches **543/565 emitted, 22 retained**. All 565
function identities match the preceding ledger, with no emitted-method or
still-retained-region loss; the complete unit count remains 584. Six retained
functions have justified hosted proof and 16 remain unresolved. See the
[container/metadata ledger](../Benchmarks/PowerShellCompilation/Corpus/m29a-managed-container-metadata.net10.json)
for observations, exact hashes, review and validation limits. Runtime proof is
Windows x64 PowerShell 7/net10 and Windows PowerShell 5.1/net472. Full API
execution, foreign runtime-free types and performance remain unqualified.


## SDK management data and command metadata

CimSession, CimClass and Cmdlet now use exact SDK identities in the existing
native host-type policy. Both native binding and host-type capabilities are
required; existing closed containers preserve the same recursive boundary. The
net472 owner and generated projects reference MMI from the existing PowerShell 5
SDK package without copying its reference DLL into artifacts.

The unchanged Find-CimClass function now emits. Twenty original/generated
observations match per Windows host using real client-only class metadata and
caller-owned sessions. Verified in-memory script methods replace TestConnection
and EnumerateClasses before execution, covering matching/exclusion, empty output,
pipeline binding, partial failure and refusal/error paths without a connection.
The same proof includes SDK common-parameter metadata, borrowed identity, an
owned-session factory and a bare CIM type literal. Synthetic helpers add no
pinned function coverage. New-PSDynamicParameterForm loses its Cmdlet metadata
co-blocker but remains hosted for its WPF type.

The fixed net10 portfolio reaches **544/565 emitted, 21 retained**, with no lost
method or still-retained region. Six retained functions have proven hosted
boundaries and 15 remain unresolved. The
[SDK data ledger](../Benchmarks/PowerShellCompilation/Corpus/m29a-management-sdk-data.net10.json)
records exact source, artifact, reference, runtime and review evidence. Strict
rejects these host-only forms. Live CIM, network/AD, GUI, non-Windows execution
and performance remain unqualified.

## Runtime-created legacy certificate policy

PowerInfoblox `Hide-SelfSignedCerts` is now a qualified hosted boundary. PowerShell 7 sets the module configuration flag and returns; Windows PowerShell 5.1 compiles the authored policy type and changes a process-local legacy API absent from modern .NET. The generated Hybrid module preserves both paths, repeated calls and warning/state preservation on an injected Add-Type failure. Fresh child probes send no requests and restore the prior policy in finally. Strict rejects the source on both targets.

This is zero additional compiled coverage: the current matrix remains **544/565 emitted, 21 retained**, now with **seven justified hosted boundaries and 14 unresolved functions**. The [boundary ledger](../Benchmarks/PowerShellCompilation/Corpus/m29a-certificate-policy-boundary.json) records source, artifact and exact runtime evidence. Arbitrary runtime-created C#, P/Invoke, portable TLS behavior and full-module execution remain unqualified.

## Runtime-created Windows disk interop

Unchanged PSSharedGoods Get-ComputerDiskLogical now has a justified Hybrid hosted boundary on both Windows hosts. Its exact authored Add-Type definition loads the QueryDosDevice P/Invoke signature and reads the existing system-drive mapping; an in-memory provider supplies disk records without a CIM session. Twenty original/generated observations match, including repeated type reuse, local/remote/missing/unmapped devices, filtering, borrowed All records, conversion/rounding, empty data and errors. Strict rejects the runtime-defined type.

That earlier [hosted boundary proof](../Benchmarks/PowerShellCompilation/Corpus/m29a-disk-native-boundary.json) did not credit a complete method. The later narrow guard rule now emits `Get-ComputerDiskLogical` as a Hybrid native-bound method on both targets. Its exact, direct, earlier type-absence guard and literal Add-Type command stay authored; the generated method resolves the unqualified static member receiver in the active PowerShell host. Bare type values, assembly-qualified names, mismatched or later guards, other Add-Type forms and Strict remain closed. The unchanged mini module matches original output and errors on both Windows hosts, including actual local QueryDosDevice and a refused type definition. The [current disk comparison](../Benchmarks/PowerShellCompilation/Corpus/m29a-guarded-addtype-disk.json) records eight final-source child runs and the PSSharedGoods-only same-input `net10.0` change **272 → 273/282**, with no lost methods or still-retained regions. The October 3 full two-target census includes this gain and reports 545/565 on net10.0 and 542/565 on net472, with no lost methods or regions from still-retained functions. The synthetic provider is not counted as a workload gain. This is still PowerShell-hosted Add-Type, type lookup and native interop, without runtime-free C# source closure, distributable ABI proof, SMB/network execution or a non-Windows claim.

## Installed AD data dependency boundary

Three unchanged functions now have qualified hosted delivery conditional on installed Windows RSAT: Convert-ADGuidToSchema, Convert-ADSchemaToGuid and ConvertTo-ImmutableID. Real client-side ADEntity/ADAccount values and verified module-local providers exercise schema/right mapping, caches, output types, binding and failures without contacting AD. Thirty-four original/generated observations match across both Windows hosts. Strict rejects the undeclared native host dependency; there are no complete pinned-method gains or individually observed region claims. The current portfolio remains **544/565 emitted, 21 retained**, with **eleven justified hosted and ten unresolved functions**.

The [AD boundary record](../Benchmarks/PowerShellCompilation/Corpus/m29a-ad-data-boundary.json) records the actual RSAT assembly identity/hash and runtime evidence. That assembly contains 22 PInvoke methods and sits outside the pinned module declaration. General admission requires explicit installed-host/platform/native deployment closure, not a whitelist of AD type names. No RSAT binary is redistributed. The original ImmutableID GUID-only path dereferences missing User.ObjectGUID, and a no-parameter call has ambiguous parameter sets; generated delivery preserves both authored defects. Their repair is a separate PSSharedGoods source task.

## WPF platform family: earlier partial proof

The six retained PSScriptTools WPF functions require a shared Windows Desktop/STA/dispatcher/callback/resource contract. The prepared New-WPFMessageBox and Invoke-InputBox fixture builds in reviewed-lock Hybrid net10.0/net472 delivery and matches fourteen original/generated failure observations: platform refusal, injected assembly refusal, actual invalid WPF brush conversion and title validation. The contained information icon is copied with matching bytes; Strict rejects both targets.

At this earlier checkpoint, normal visual and callback execution was **unqualified**. Windows reported a live responding owned message dialog, but supported Computer Use returned no matching window or app; both attempted child processes were stopped and their absence verified. The [partial record](../Benchmarks/PowerShellCompilation/Corpus/m29a-wpf-dialogs-partial.json) preserves those limits and the reusable fixture. All six WPF dispositions remained unresolved. Later bounded GUI proof is recorded at the end of this inventory; assembly names alone remain insufficient for portable C# admission.

## Local AccountManagement provider boundary

Unchanged Get-LocalComputerSid has qualified hosted delivery on both Windows hosts. Eight original/generated observations match for actual local-SAM RID-500 reads, repeated calls and an injected assembly refusal that warns and emits no SID. The independent baseline disposes its own objects; fresh child exit bounds the authored function's existing resource lifetime. No AD/domain query, remote provider, account/password change or network probe is requested. Strict rejects both targets, with no compiled method gain. Coverage remains **544/565 emitted, 21 retained**, now **twelve justified hosted and nine unresolved**.

The [local-SID evidence](../Benchmarks/PowerShellCompilation/Corpus/m29a-local-sid-boundary.json) records only local SID digests and comparisons, never raw machine/account SIDs or names. The real current-machine outputs match AccountDomainSid. A synthetic valid SID demonstrates that authored TrimEnd("-500") can over-trim, and source inspection shows AccountManagement objects are not explicitly disposed. These require PSSharedGoods source fixes separately from compiler admission; the pinned function remains unchanged. General installed-host/native dependency closure, non-Windows execution and full-module qualification remain open.

## Forest exception and provider boundary

Get-WinADForestDetails has qualified hosted delivery conditional on installed Windows RSAT. Thirty original/generated offline observations match across both hosts, including a real ADIdentityNotFoundException selecting replica fallback, partial failure continuation, domain/controller/RODC filters, writable/credential forwarding, extended indexes and cached-input isolation. Every directory/network provider is verified as a module-local function before invocation; no live directory or network operation occurs. Strict rejects the external exception dependency. The function retains one advertised region, with no complete-method or individually observed region gain. Coverage remains **544/565 emitted, 21 retained**, with **thirteen justified hosted and eight unresolved**.

The [forest boundary record](../Benchmarks/PowerShellCompilation/Corpus/m29a-forest-details-boundary.json) preserves exact source/artifact/runtime evidence. Three authored issues are reproduced and tracked for PSSharedGoods: early-return/cached paths leave ProgressPreference changed, Ping-only availability invokes the port probe, and cached domain exclusion leaves a stale NetBIOS index entry. The driver restores its caller preference after recording the effect. No pinned source repair, portable/native-free AD closure, live-provider or full-module claim is made.

## Local SMB native buffer boundary

Unchanged Get-ComputerSMBInfo has qualified hosted local enumeration on both Windows hosts. Twelve original/generated observations match across complete local results, repeated calls, wildcard/exact filtering, empty results and caller assembly refusal. The exact authored C# declaration is bootstrapped directly; all real enumeration uses the local null/empty server and SkipDiskSpace. Native enum identity and output shape match an independently owned buffer baseline. No raw local share names, paths or remarks are recorded. Strict rejects both targets.

The [SMB boundary record](../Benchmarks/PowerShellCompilation/Corpus/m29a-smb-native-boundary.json) records the retained workload and its one advertised, individually unobserved region. The already-emitted public caller executes only its assembly-refusal path. Zero additional complete-method gains: **544/565 emitted, 21 retained, fourteen justified hosted and seven unresolved**. Remaining retained qualification is six WPF functions and Set-PasswordRemotely. General runtime-created C#/native deployment closure remains open; hosted proof does not close native translation.

Source inspection finds a return before buffer-free finally on native errors, including potentially allocated ERROR_MORE_DATA buffers, and a loop over totalentries rather than entriesread. Microsoft's [NetShareEnum contract](https://learn.microsoft.com/en-us/windows/win32/api/lmshare/nf-lmshare-netshareenum) requires freeing partial buffers and treats totalentries as a hint. These need PSSharedGoods source maintenance; no unsafe partial-buffer execution or pinned-source repair was attempted. At that checkpoint, remote SMB, disk-space queries, normal public dispatch, changing-share races, non-Windows execution and performance remained unqualified.

The later [local public-path comparison](../Benchmarks/PowerShellCompilation/Corpus/m29a-smb-public-local.json) qualifies normal `Get-ComputerSMBShareList` dispatch on the verified local machine name. Fresh original/generated children on PowerShell 7/net10 and Windows PowerShell 5.1/net472 match five initial/repeat/filter/empty cases per host against a separate complete native buffer; the public `begin` block loads the authored type. No share names, paths or remarks persist. The public method was already emitted and its private `Get-ComputerSMBInfo` helper remains hosted, so this adds **execution proof, not another complete method**. Strict rejects both targets. Remote SMB, disk-space queries, partial buffers, changing-share races and native dependency closure remain outside this qualification.

## Password native-call hosted boundary

Unchanged Set-PasswordRemotely has qualified hosted delivery around a controlled native-call boundary. Twenty-six original/generated observations match across both Windows hosts: arguments, target alias, success/failure information and colors, thrown calls, assembly refusal, prompt/empty prompt, repetition, binding refusal, actual authored declaration load/reuse and signature reflection. Verified module-local Add-Type returns a distinct owned type with no native imports for positive/error call cases. Actual Add-Type is used only for declaration inspection and a no-target function path that warns before the password-call branch. No native password API is invoked.

The [password boundary evidence](../Benchmarks/PowerShellCompilation/Corpus/m29a-password-native-boundary.json) explicitly leaves live account changes, native return marshaling, automatic domain discovery, plaintext erasure and deployment closure unqualified. The actual Boolean signature loses the detailed NET_API_STATUS contract; the owned failure emits information only, without an ErrorRecord or structured result. End-block reference clearing/GC.Collect is not an erasure guarantee. These are authored source concerns, not compiler repairs.

The current portfolio remains **544/565 emitted, 21 retained**, now with **fifteen justified hosted boundaries and six unresolved WPF functions**. There is no new complete-method or region execution gain. General runtime-created C#/native dependency translation remains an open reusable design boundary; hosted qualification does not imply native-free behavior or live provider certification.

## Reproduced Hybrid entry ABI regression (resolved for the bounded route)

At compiler head 7e05538c9e6029ce8ff9d905687bc81d3ff3b60a, the existing compiled-prebound-entry test fails because explain retains the documented literal date root. The authored-region source test also fails because generated native sequence points retain .powerforge-entry.ps1. Direct semantic inspection finds a native-function context method and System.Object entry parameter storage, while the root planner/emitter require the previous scalar ABI. Rejection at that head was appropriate; the bounded repair below restores a compatible prebound entry without weakening the planner. The [regression record](../Benchmarks/PowerShellCompilation/Corpus/m29a-hybrid-entry-abi-regression.json) preserves reproducer and TRX hashes. That historical run contains no passing root execution or compiler repair. Module coverage remains 544/565 and fifteen justified hosted / six unresolved WPF functions.

## Bounded Hybrid entry ABI repair

The already-bound private Hybrid root again uses the existing scalar entry capability route. Ordinary native-function binding remains enabled for named Hybrid functions and is excluded only for this private entry, which consumes the script's bound frame. Planner guards are unchanged. Authored sequence points no longer expose the synthetic entry document.

An authored parameter default that defined an alias named Invoke-PowerForgeCompiledEntry reproduced a reachable compiler-bridge collision. The bridge now invokes its exact CmdletInfo rather than resolving the compiler's private command name through authored aliases/functions. Authored command lookup still uses its existing host owner.

Generated source-map publication now locates a method in its compiler-owned source file: ordinary methods in CompiledPowerShell.cs, Hybrid roots in CompiledPowerShellEntry.cs, and Strict executable roots/local methods in CompiledPowerShellScript.cs. Duplicate methods within an owner still fail. Targeted review caught the initial Strict filename mistake; the existing multi-file Strict artifact test passed after correction.

The [repair evidence](../Benchmarks/PowerShellCompilation/Corpus/m29a-hybrid-entry-abi-repair.json) records 12/12 focused entry/source artifact checks plus 1/1 Strict multi-file sibling check, clean net472/net8 builds, exact source/lock/artifact/map hashes, and omitted/explicit original/generated launches. Analyze and build use the same explicit Windows x64 net10 target contract; a generic portable analysis lock is not interchangeable with the default single-file win-x64 build. The lock guard is unchanged.

This restores the bounded route, not the complete entry contract. Binding/defaults, command regions and statement errors still use PowerShell. General variable/state/lifecycle roots and runtime-free command replacements remain open. Module counts remain 544/565; fifteen retained functions have justified hosted boundaries and six WPF functions remain unqualified. No aggregate gate or repeated module census was required for these entry/publication owners.

## Richer script entry owner: bounded artifact route

The [native script entry probe](../Benchmarks/PowerShellCompilation/Corpus/m29a-native-script-entry-owner.json) passed on PowerShell 7 and 5.1 for four binding/storage/context cases and validation rejection. Direct CommandInfo pipeline dispatch changed basic script binding; ordinary script dispatch is required. [Canonical lowering](../Benchmarks/PowerShellCompilation/Corpus/m29a-native-script-root-lowering.json) executes emitted C# at authored AST positions. The [runtime policy record](../Benchmarks/PowerShellCompilation/Corpus/m29a-native-script-entry-policy.json) qualifies discovery, decoded source, one authorization and lazy parameter binding. The [artifact route](../Benchmarks/PowerShellCompilation/Corpus/m29a-native-script-artifact.json) selects that owner in Hybrid executable explain/build on an explicit Windows x64/net10 target. A real unchanged MIT-licensed Baklava script executes its typed loop while `Write-Output` stays hosted; 21 original/generated output records match. The later [declaration route](../Benchmarks/PowerShellCompilation/Corpus/m29a-native-script-declarations.json) executes three top-level helpers in a synthetic original/generated artifact, including `Invoke` and two distinct names with a normalized CLR collision. Unsupported sources retain their hosted fallback, Strict remains closed, and named-function counts stay 544/565. The [entry contract](PowerForge.PowerShellCompilation.HybridEntryContract.md#native-script-invocation-owner-qualified-foundation) details remaining dependency, caller, lifecycle, command, target and system-policy boundaries.

The same bounded native-root route now admits ordinary `Write-Host` sites while leaving their command lookup and information output in PowerShell. An unchanged MIT-licensed Quine script executes a compiled string assignment; its format argument stays hosted, and original/generated Windows x64/net10 stdout, stderr and exit code match. A separate emitted CLR `for` loop alternates hosted host/success commands and matches six original/generated records in order. Explain still retains a root with `Write-Host` redirection or an unqualified `Write-Warning`. This [focused record](../Benchmarks/PowerShellCompilation/Corpus/m29a-native-script-writehost.json) does not establish every `Write-Host` parameter, stream preference, command shadow or platform host behavior. Named-function coverage remains 544/565; at that checkpoint, six WPF functions still lacked successful visual/callback proof.

The unchanged external Fibonacci script now supplies a declaration-bearing application proof for the native root. The reviewed-lock Windows x64/net10 artifact emits the root and helper; original/generated launches match all stdout bytes, exit and stderr, while the root `foreach` and declaration registration appear in generated C#. Strict rejects both units. Recursive calls remain PowerShell-hosted and the generated run took 28.605 seconds in one observation, so this is functional coverage without a speed claim. The [application evidence](../Benchmarks/PowerShellCompilation/Corpus/m29a-native-script-declarations-external.json) keeps the source with no identified license external and records exact hashes. This executable proof does not change the named-module census.

## WPF default dialogs: current bounded hosted proof

A contained UI Automation/`PrintWindow` surface now qualifies the **default OK message** and **plain input** paths of the two unchanged PSScriptTools WPF functions on PowerShell 7.6.6 and Windows PowerShell 5.1.26100.9444. Original/generated PNG bytes match within each host and case; the rendered information icon, wrapped text, prompt and buttons were visually inspected. Owned OK callbacks return the same integer `1` or string `compiler-value`, with matching JSON bytes, empty stderr, zero exit and no remaining child. The [visual record](../Benchmarks/PowerShellCompilation/Corpus/m29a-wpf-dialogs-visual.json) carries exact source, artifact, lock, image and result hashes. Both workload functions remain hosted; Strict still rejects WPF types. PowerShell 5.1 displays mojibake for the fixture's BOM-less UTF-8 Omega in both original and generated views, so this is matching host behavior rather than Unicode-rendering qualification.

This promotes two **bounded hosted boundaries**, not two compiled methods or broad GUI support. The portfolio stays **544/565 emitted, 21 retained**, now with **seventeen justified hosted and four unresolved WPF functions**. Cancellation, secure input, alternate/custom buttons, backgrounds/icons, the other four WPF functions, other desktops/platforms and full-module GUI behavior remain unqualified. Assembly names alone cannot authorize portable C# or general WPF translation.

## WPF grid: bounded PowerShell 7 hosted path

The unchanged PSScriptTools `ConvertTo-WPFGrid` now has a normal in-memory `-Scriptblock` and Close-path qualification on Windows PowerShell 7.6.6. A reviewed-lock Hybrid `net10.0` mini module retains the grid function hosted and emits its unchanged `New-RunspaceCleanupJob` helper. Original and generated owned STA windows displayed the same Name/Count columns and Alpha/2, Beta/5 rows. The DataGrid UI Automation subtree matches exactly after excluding variable OS titlebar exposure; the stable rendered grid rectangle matches all 47,250 pixels. Whole screenshots differ because the authored status shows the current time. Both Close callbacks completed the authored background cleanup job with zero errors, empty success output, empty stderr, exit zero and byte-identical result JSON. Strict rejects the fixture. The [visual record](../Benchmarks/PowerShellCompilation/Corpus/m29a-wpf-grid-visual.json) pins source, driver, lock, artifact, image and result hashes.

The observer requested WPF `SoftwareOnly` rendering because default owned-window capture sometimes returned a blank frame even while UI Automation saw the grid. This proves the software-rendered path, not default hardware rendering. Windows PowerShell 5.1 on this machine lacks the authored `Start-ThreadJob` helper dependency and has no normal-path claim. Refresh/timer/profile/initialization, sorting and other data shapes remain unqualified. The portfolio stays **544/565 emitted and 21 retained**, now **eighteen bounded justified hosted and three unresolved WPF functions**. This adds no complete grid method or general WPF translation.

## WPF dynamic-parameter form: bounded Create/Close path

The unchanged PSScriptTools `New-PSDynamicParameterForm` now has a simple Create/Close qualification on PowerShell 7.6.6 and Windows PowerShell 5.1.26100.9444. A contained fixture extracts its unchanged function body and `New-PSDynamicParameter`, supplies a module-local in-memory `Set-Clipboard` command, and installs a process-global throw-only tripwire. It verifies the form's command lookup before opening the UI; no desktop clipboard command is selected. The operator sets `ParameterName=CompilerProbe` and `Condition=$True`, observes the rendered form, invokes Create, confirms that the form remains open, then invokes Close. On each host, original/generated screenshots, UI Automation control lists, 796-character code hashes, callback stdout and result JSON match byte-for-byte; stderr is empty and the owned child exits zero. The reviewed-lock Hybrid artifact retains the form hosted, while the code-generating helper emits; Strict rejects both targets. The [visual record](../Benchmarks/PowerShellCompilation/Corpus/m29a-wpf-dynamic-form-visual.json) pins exact evidence and limits.

This is an offline provider-substituted callback, not proof of real clipboard mutation, other form fields/validation, editor registration, default hardware rendering or general WPF translation. The fixed portfolio stays **544/565 emitted and 21 retained**, now with **nineteen bounded justified hosted and two unresolved WPF functions**: `Test-ExpressionForm` and `Trace-Message`.

## WPF expression form: bounded Run/Quit path

The unchanged PSScriptTools `Test-ExpressionForm` and its pinned XAML now have a static-interval Run/Quit qualification on PowerShell 7.6.6 and Windows PowerShell 5.1.26100.9444. The contained fixture extracts the unchanged function and XAML, uses a module-local in-memory `Test-Expression` provider that accepts only the inert `40+2` script block without invoking it, and installs a process-global throw-only tripwire. The observer verifies command lookup before opening the UI. Original/generated owned windows show the same form and provider result. Each host's before/after screenshots, content-control list and result JSON match byte-for-byte; the callback passes the expected Count, IncludeExpression, arguments and static Interval once, stderr is empty and the child exits zero. The reviewed-lock Hybrid artifacts retain the form hosted, while Strict rejects both targets. The [visual record](../Benchmarks/PowerShellCompilation/Corpus/m29a-wpf-expression-form-visual.json) pins exact evidence and limits.

This is an offline provider-substituted callback, not proof of actual expression execution, random intervals, argument parsing, invalid input, repeated Run, default hardware rendering or general WPF translation. The fixed portfolio stays **544/565 emitted and 21 retained**, now with **twenty bounded justified hosted and one unresolved WPF function**, `Trace-Message`. No complete expression-form method is credited.

## Trace window: bounded Init/message/Quit with authored error

The unchanged PSScriptTools `Trace-Message` now has a visible fixed-metadata Init, one message and Quit qualification on PowerShell 7.6.6 and Windows PowerShell 5.1.26100.9444. The real WPF window and separate STA runspace execute while module-local fixed clock and in-memory CIM providers avoid machine-query variance. The authored cleanup-job call is captured for explicit caller-owned `EndInvoke` and disposal. Original/generated owned text, rendered screenshot, content controls and result JSON match byte-for-byte per host; the child closes with exit zero and empty stdout/stderr. The [visual record](../Benchmarks/PowerShellCompilation/Corpus/m29a-trace-window-visual.json) pins hashes without tracking screenshots containing local account and machine labels.

The final observer also requires the **one authored background-runspace error**: Quit removes `traceSynchHash`, then the source tries `$traceSynchHash.Error = $Error` after `ShowDialog` returns and raises `PropertyNotFound`. This is an upstream source defect preserved by the generated hosted path. Save/export, real CIM, natural clock, repeated messages, timeout/error branches and general WPF translation remain unqualified. The fixed portfolio stays **544/565 emitted and 21 retained**. All 21 retained entries now have a bounded justified hosted disposition, with no complete Trace method or runtime-free WPF claim. Broader compiler and source-maintenance gaps remain open.

## Seven-workload residuals and authored classes

An earlier pinned external assessment analyzes **128/183** complete functions across seven workloads with zero disposition regressions; it does not execute those workloads. At that checkpoint, Locksmith2 rises **38/100 → 75/100**, while Locksmith stays **16/44**, GetBIOS **0/1**, the PowerShell installer script **4/4**, Scoop **23/24**, the GitHub helper packet **10/10**, and the Autopilot script has no named functions. The [per-function comparison](../Benchmarks/PowerShellCompilation/Corpus/m29a-authored-class-comparison.json) separates these third-party packets from the then-fixed five-module **544/565** portfolio. All 100 Locksmith2 function identities match the prior pinned source, with 37 gained and zero lost complete methods. The consolidated October 3 counts at the start of this document supersede these totals while preserving their individual execution limits.

The bounded authored-class owner now recognizes unique top-level classes from contained, hash-locked root-manifest `ScriptsToProcess` files for native PowerShell-host-backed Hybrid binding. A generated class-array parameter and `OutputType` preserve type identity across forced imports on both supported Windows hosts. **33/37** newly emitted Locksmith2 methods now have direct offline original/generated proof: eight class/data methods in the [first record](../Benchmarks/PowerShellCompilation/Corpus/m29a-locksmith2-offline-data-workflows.json), four template projections in the [projection record](../Benchmarks/PowerShellCompilation/Corpus/m29a-locksmith2-four-template-projections.json), four store/owner/risk methods in the [state record](../Benchmarks/PowerShellCompilation/Corpus/m29a-locksmith2-offline-state-and-risk.json), one [loopback HTTP setter](../Benchmarks/PowerShellCompilation/Corpus/m29a-locksmith2-loopback-endpoint.json), two [CA flag setters](../Benchmarks/PowerShellCompilation/Corpus/m29a-locksmith2-offline-ca-flags.json), one [cached group expander](../Benchmarks/PowerShellCompilation/Corpus/m29a-locksmith2-offline-group-expansion.json), four [CA provider setters](../Benchmarks/PowerShellCompilation/Corpus/m29a-locksmith2-offline-ca-provider-batch.json), four [CA-role classifiers](../Benchmarks/PowerShellCompilation/Corpus/m29a-locksmith2-offline-ca-role-classification.json), two [computer/owner setters](../Benchmarks/PowerShellCompilation/Corpus/m29a-locksmith2-offline-computer-and-owner.json), and three [offline public scanner paths](../Benchmarks/PowerShellCompilation/Corpus/m29a-locksmith2-offline-public-scanners.json). Four ACL setters have host-limited positive proof on Windows PowerShell 5.1. The offline workflows keep authored decision logic but substitute or guard external effects. `LS2AdcsObject` observers bypass its AD-backed constructor; complete module execution, live directory/CA security, HTTPS authentication, constructor parity and runtime-free translation remain unqualified. Strict rejects all authored-class fixtures. GetBIOS's early `break` and Scoop's remaining `break`/`exit` function stay hosted until caller/process transfer and cleanup semantics are proven; hardware, admin and installer paths are not used as compiler tests.

An isolated in-memory `ActiveDirectorySecurity` with one access rule exposed `.Access` on Windows PowerShell 5.1 but not on PowerShell 7; `GetAccessRules` returned the rule on both hosts. The unchanged Locksmith2 ACL setters read `.ObjectSecurity.Access` directly. This is a source/host prerequisite to investigate before claiming positive PowerShell 7 ACL behavior, not a compiler emission loss or evidence that every real `DirectoryEntry.ObjectSecurity` has the same shape. The [computer/owner record](../Benchmarks/PowerShellCompilation/Corpus/m29a-locksmith2-offline-computer-and-owner.json) pins the probe. No fixture-injected `.Access` member is counted as ordinary source coverage.

The four unchanged editor/enrollee setters have [host-limited ACL evidence](../Benchmarks/PowerShellCompilation/Corpus/m29a-locksmith2-host-limited-acl.json). On Windows PowerShell 5.1/net472, original and generated modules classify four real in-memory ACEs identically: Everyone is dangerous, Administrators and a deny ACE are excluded, and a custom low-privilege group expands to its cached member. On PowerShell 7/net10, both versions see zero rules through `.Access` and return empty classifications although `GetAccessRules` sees four. All four setters emit native-bound Hybrid methods. The ACE predicate helpers were hosted at that checkpoint; they are now separately admitted and executed as described below. Strict rejects the fixture. This closes the compiler parity question for these setter inputs, but leaves positive PowerShell 7 ACL/source-host behavior open.

The shared parameter policy now admits the exact borrowed `System.DirectoryServices.ActiveDirectoryAccessRule` type and its supported array form for native-bound Hybrid methods. In a fresh same-input **Locksmith2-only** `net10.0` assessment, complete emitted functions rise **75/100 → 77/100**, with two promoted regions unchanged and zero disposition regressions. The two newly admitted unchanged ACE predicates match their original output on PowerShell 7/net10 and Windows PowerShell 5.1/net472 for real in-memory allow/deny ACEs, pipeline and array binding, output cardinality, names and ACE reference identity; see the [borrowed ACE record](../Benchmarks/PowerShellCompilation/Corpus/m29a-locksmith2-borrowed-ace-methods.json). This gain is separate from the earlier 37 authored-class additions and leaves their **33/37** both-host proof count unchanged. The seven-workload **128/183** total above is an older full assessment, not a refreshed portfolio total. Other directory types, live AD/CA operations, runtime-free translation and positive PowerShell 7 `.Access` setter behavior remain unqualified; Strict rejects both ACE helpers.

All three formerly analysis-only public scanners now have [selected offline entry-path proof](../Benchmarks/PowerShellCompilation/Corpus/m29a-locksmith2-offline-public-scanners.json) on both Windows hosts. Native-bound Hybrid methods produce matching `LS2Issue` outputs for CA ESC8 endpoint findings, object ESC5o nonstandard ownership and template SchemaV1 hygiene, while safe objects are excluded. The owned `Initialize-LS2Scan` boundary prevents directory enumeration; no remediation is run. Repeating ESC8 appends duplicate stored issues because the authored scanner stores `ESC8:<URL>` and its helper checks plain `ESC8`; original and generated agree. Other techniques, real AD-backed initialization and full-module use are not qualified. Both scanner fixtures fail closed in Strict.
