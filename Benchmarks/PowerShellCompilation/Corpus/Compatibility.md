# External PowerShell compatibility

Each run writes `blockers.json` beside `compatibility.json`. Compare lanes
separately. `affected` counts distinct inputs per feature. `nearest` lists the
diagnostic set of each blocked input with a plan. `combinations` ranks observed
sets of one to three features. `exact` lists inputs with that set, and `covered`
also includes inputs with a subset. A single diagnostic can mask later errors,
so these counts identify candidates for testing and cannot predict acceptance.

`withoutPlan` separates failures before a plan was available, such as unresolved
source paths. `coverage` counts the function decisions in each plan, excluding
script units. The counts overlap. A function can emit typed code and still
route commands through PowerShell. Build and execution checks are still needed
to verify the artifact and runtime behavior.

`module-source-inventory.json` lists top-level function declarations in the
extracted PowerShell sources for all 50 packages, including those without a
plan. It records parse failures, file and line, begin and process blocks, and
direct command names. It includes examples and tests. Nested script blocks and
functions are outside this count. The inventory never imports package code.
Use it to investigate patterns, and use the check lanes for acceptance.

The [packet](compatibility.net10.json) pins three Git archives and 50 Gallery packages by SHA-256.
The script selection covers 60 [Fleschutz utilities](https://github.com/fleschutz/PowerShell),
20 [SamErde examples](https://github.com/SamErde/PowerShell) and
20 [algorithm implementations](https://github.com/dfinke/powershell-algorithms).
Each script is checked as an independent entry point in its original tree. Some files declare
functions only. The module selection includes script modules, modules with binary dependencies,
and four manifests that already load binary modules. The sources stay upstream.

## Windows x64 results

The original measurements used PowerForge.Compiler 3.0.205
on .NET 10. The typed column counts accepted inputs where the planner identified at least
one typed unit. Only a build establishes how many methods reached the final artifact.

| Input | Mode | Resources | Accepted | With typed units |
|---|---|---|---:|---:|
| 100 scripts | Strict | Declared | 8 | 8 |
| 100 scripts | Hybrid | Declared | 92 | 65 |
| 50 modules | Strict | Declared | 1 | 0 |
| 50 modules | Hybrid | Declared | 29 | 25 |
| 50 modules | Hybrid | CompleteModule | 41 | 38 |

PowerShellForGitHub was the sole module accepted in Strict. The planner found zero typed
units there. The most frequent script blockers in Strict were `syntax.unsupported` (33),
`syntax.pipeline` (24), `parameter.type` (22) and `syntax.memberexpression` (15).
Of the nine Hybrid module failures with the full folder, four had binary roots, three
used non-literal exports (PSake, PSMenu and PSSQLite), and two had dependency conflicts.

The [current baseline](compatibility-baseline.win-x64.json) includes the nested script
fix in [#1462](https://github.com/EvotecIT/PSPublishModule/pull/1462).
PowerShellForGitHub 0.17.0 lists 32 scripts by filename in `NestedModules`.
The original check missed them and accepted the empty root in Strict. The updated
compiler blocked that selection, leaving zero of 50 modules accepted in Strict.
With [#1463](https://github.com/EvotecIT/PSPublishModule/pull/1463), the unchanged
`check-ipv4-address.ps1` also passed Strict, bringing the script count to 9 of 100.

### Current Strict results

The [Windows baseline](compatibility-baseline.win-x64.json) records **17 of 100
scripts** and **1 of 50 modules** in Strict. All 18 have typed units.
The `integerPartition` script declares an empty function with an
untyped argument. It exercises binding and provides no algorithm to compare.
Hybrid acceptance and typed coverage stayed unchanged across all three selections.

| Unmodified input | What the compiler can prove | PowerShell 7.6.11 comparison |
|---|---|---|
| `Strings.ps1` | Each index in a composite format refers to a known scalar argument with a compatible specifier. | All 26 output lines matched. |
| `Strings - Split.ps1` | A literal string replaces an inferred array. One-character splits support counts and signed indexes. | All 32 output lines and the exit code matched. |
| `list-empty-dirs.ps1` | The recursive directory pipeline includes hidden entries and checks each directory with a nested child count. | Four selected directories, the summary and the exit code matched on a mixed tree. |
| `list-hidden-files.ps1` | Recursive enumeration selects hidden items and reads their file-system properties. | The same three hidden items and exit code matched on a mixed directory tree. |
| `list-unused-files.ps1` | A recursive pipeline compares each item's last access time with a date cutoff. | The selected file, summary and exit code matched on a tree with one old and one recent file. An out-of-range day count also matched the error text, source line and exit code. |
| `get-sha256.ps1`, `get-sha512.ps1` | A leaf check guards the same path, and the script reads only the digest as text. | Both scripts matched output and exit status for a file, a missing path and a directory. |
| `ThreadJob` 2.1.0 | A literal set of aliases is exported by the module and its manifest. | Two import, job and unload cycles matched the warning, alias identity, job result and cleanup. |

`ThreadJob` is a compatibility wrapper. Its compiled initializer runs in the
owning manifest's scope through a nested DLL and exports an alias to the declared
`Microsoft.PowerShell.ThreadJob` dependency. The job engine remains external.
This route targets .NET 10 binary modules and still requires PowerShell as the
host. It delivers no script module or fallback script. Dynamic alias targets,
conditional exports and wrappers that forward to bundled scripts remain outside
this route.

### Declaration-only script modules

Strict binary modules can replace literal dot-sourcing and simple directory
loaders with compiled declarations. For example, a script module can load
private helpers and explicitly export a public entry point.

```powershell
Get-ChildItem -Path "$PSScriptRoot/Private/*.ps1" | ForEach-Object { . $_.FullName }
Get-ChildItem -Path "$PSScriptRoot/Public/*.ps1" | ForEach-Object { . $_.FullName }
Export-ModuleMember -Function Get-Double
```

An alternative loader captures the file lists as arrays. Strict can infer the
public names when each public file declares its namesake function. The following
loader shares a literal filter and error policy between both directories. Its
catch block rethrows the original import error.

```powershell
$dotSourceParams = @{ Filter = '*.ps1'; ErrorAction = 'Stop' }
$Public = @(Get-ChildItem -Path "$PSScriptRoot/Public" @dotSourceParams)
$Private = @(Get-ChildItem -Path "$PSScriptRoot/Private" @dotSourceParams)
foreach ($import in @($Public + $Private)) {
    try { . $import.FullName } catch { throw }
}
Export-ModuleMember -Function $Public.BaseName
```

The compiler checks the complete file set and rejects duplicate functions,
loader shadowing and executable startup statements in those files. In a separate
probe, a module containing the unchanged `Get-EscapedString` and
`Test-DateStringContainsTimeZone` functions from PowerShellGet and
ComputerManagementDsc matched the original exports, XML escaping and time-zone
checks over two import and removal cycles. The compiled manifest loaded one DLL
in PowerShell with zero runtime-routed units. Neither entire package passed Strict. The corpus still counts only
unmodified packages.

### Earlier execution probes

The PowerShell 7.6.11 probes below built six artifacts. All six Hybrid cases
matched the default host. All four Strict cases matched the UTF-8 reference.
The default Windows code page changed the output in three cases, including the
successful IPv4 check. The invalid address produced the same warning and exit code 1.

| Script | Strict executable bytes | Strict emitted units | Hybrid executable bytes | Hybrid emitted units |
|---|---:|---:|---:|---:|
| check-ipv4-address | 198,194 | 2 | 54,887,475 | 1 |
| count-characters | 197,670 | 1 | 54,715,431 | 0 |

Both Strict builds passed dependency closure verification with zero runtime-routed units.
These sizes measure the primary executable alone on Windows x64.

## Check the original inputs

Run from the repository root in Windows PowerShell 5.1 or PowerShell 7. The comparison
script runs in either host. For checks and probes, hosts older than 7.6 start a
PowerShell 7.6 or later process to use modern .NET process APIs. The checks use
`POWERFORGE_PWSH76_PATH` when configured and otherwise look for `pwsh` on PATH.
The probes use the explicit `-PowerShell76Path` and verify the 7.6 version.
Set `$workspace` to an empty,
disposable directory outside the checkout with enough room for downloads and extracted archives.

```powershell
dotnet build PowerForge.Cli -c Release -f net10.0
$corpus = './Benchmarks/PowerShellCompilation/Corpus'
$options = @{
    CliAssemblyPath = './PowerForge.Cli/bin/Release/net10.0/PowerForge.Cli.dll'
    WorkspacePath = $workspace
}
& "$corpus/Invoke-CompatibilityCorpus.ps1" @options
```

The runner prints the new run directory. Each check invokes `powershell check` in a fresh
process with the PowerShell 7.6 semantic profile and .NET 10. The check never imports the
module or runs the script. Use `-Offline` to require cached, verified payloads. The default
concurrency is two inputs. Change it with `-ThrottleLimit`.

`compatibility.json` reports the number of inputs affected by each error feature. One
input can have several blockers, and repeated instances of one feature count once per
input and selection. Check failures, such as a timeout or an invalid CLI response, fail
the run separately from unsupported inputs. Use the first error and feature list on each
row to investigate individual cases. Keep raw reports local as diagnostics can contain paths.

Pass the report path as `$evidence` to compare with the Windows x64 baseline.

```powershell
& "$corpus/Compare-CompatibilityCorpus.ps1" -EvidencePath $evidence
```

A newly blocked input or the loss of all typed units in a previously typed, accepted
selection fails comparison. Review gains and losses before running with `-RefreshBaseline`.
Use `-BaselinePath` for another platform. Refresh requires all 350 distinct results
for the exact packet. The baseline binds the packet, platform and compiler assembly hash.
The compiler hash identifies the earlier build and can change between runs.

## Check individual functions and additional Gallery packages

The following optional checks use the same `$corpus`, `$workspace` and `$options`
as above. Older hosts use the same PowerShell 7.6 worker as the compatibility
runner. After filling the compatibility cache, start a fresh session for the
first check. It loads the compiler from the CLI directory in process.

```powershell
& "$corpus/Measure-CompatibilityFunctions.ps1" @options -PayloadCachePath "$workspace/payloads"
& "$corpus/Test-StrictGalleryModules.ps1" @options
```

`isolated-functions.json` records each top-level declaration by package,
file and line. The check uses the original function text alone in a temporary
module. It omits the loader, helpers, module state and export rules. Path
categories are hints. Files with parse errors are recorded separately and
example and test paths are excluded from compilation.

* **Typed** means the plan emits the function without hosted regions, retained
  source, native binding or shaping fallback.
* **Hosted** means Strict accepts the declaration with additional host support.
* **Blocked** and **NoPlan** distinguish rejected plans from earlier errors.
  One declaration can have multiple blockers.

These are planning results. Only a check against the original package can
contribute to the 50-module total.

On Windows with PowerShell 7.6.6 the inventory found 3,542 declarations,
including 26 excluded examples and tests. Of the 3,516 checked, 64 were
typed, 77 hosted, 3,342 blocked and 33 returned no plan. Two newly typed
functions, Pester's `Convert-TimeSpan` and PScribo's `Out-HtmlLineBreak`,
also matched their source outputs when built together in a small module.
Both original packages still have other blockers.

The second command verifies three additional Gallery package hashes, checks
their original manifests and builds the corresponding binary modules from
the recorded reviews. It never imports them. Pass `-Offline` to require cached
Gallery payloads. Normal .NET restore requirements still apply.

Separate source and binary execution probes on Windows with PowerShell 7.6.6
and 7.6.11 gave the following results over two import and removal cycles.

| Gallery package | Compiled behavior | Matched observations |
|---|---|---|
| ConvertBase64Strings 0.0.1 | Two process functions loaded from literal dot-sourced files, zero runtime-routed units | Unicode round trips, invalid input between valid records, fresh invocation after failure and stopping errors |
| PowerShell-Core-Compatibility-Alias 0.1.0 | One alias initializer, zero runtime-routed units | Alias ownership, Set-Content writes and removal |
| BandwidthConverter 1.0.0 | One compiled function with a hosted Write-Output region | All four parameter sets, positional arguments, pipeline values and property binding |

All three require a PowerShell host. This additional sample is separate from
the compatibility baseline and was selected to exercise these features.

## Compare built artifacts with the source

Set `$pwsh76` to the PowerShell 7.6 executable. Review the two pinned scripts and two
module packages before enabling external execution.
The IPv4 and character-count scripts come from [unfamiliar workflows](unfamiliar-workflows.net10.json).
PSIni and PSFolderSize use the [independent module observations](Observe-IndependentModuleWorkflow.ps1)
for configuration round trips, missing files and directory totals. The probes fetch the
individual script files by hash so the first run also needs network access.

```powershell
& "$corpus/Invoke-CompatibilityProbes.ps1" @options -PowerShell76Path $pwsh76 -AllowExternalExecution
```

The runner checks each selection,
builds it using the reviewed dependency graph, and withdraws the source while executing
the artifact. It compares process exit codes, empty error streams and exact standard
output. Strict sets its console to UTF-8. For that selection the runner records both
the ordinary `pwsh -File` result and a reference invocation with UTF-8 output.
On Windows a legacy code page can replace the check mark in the character count with
a question mark. See `matchedDefaultHost` for the unadjusted comparison.

`probes.json` records each primary file size, the size of the full output directory
including metadata, emitted and runtime-routed units, and whether the compiler verified
the Strict dependency closure. The recorded elapsed times include process startup and
serve as diagnostics. Use the [performance suite](../README.md) for speed comparisons.
These probes cover the named cases and do not test installation or every exported function.
