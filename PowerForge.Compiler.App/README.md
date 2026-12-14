# PowerForge Compiler app

A small desktop window over the PowerShell compiler. Drop a script, module file or module folder, see what Package, Hybrid and Strict would produce, and pick a target.

```powershell
dotnet run --project PowerForge.Compiler.App -- ./MyScript.ps1
```

The path argument is optional. Drop a file on the window, use **Open**, or paste a path using **Open path**. Output goes to the `artifacts` folder next to the input unless you choose a different destination.

**Functions** shows how the compiler plans to run each script body and function. Search by name, file or execution route. A .NET method can still call PowerShell or use PowerShell parameter binding. The list puts methods with the most planned crossings first. A loop can run the same call many times. Measure the same workload before comparing speeds. **Review dependencies** updates the list for the selected target.

A Strict executable runs without PowerShell. A Strict binary module contains compiled cmdlets that PowerShell hosts. If the default file selection blocks every mode for a module, the app shows the original diagnostics while checking whether Hybrid can use the whole folder. You can stop this extra check. **Problems** shows the alternative only when it passes. Open **Review file settings**, select the whole folder and check the extra files in **Dependencies** before confirming the build.

## Build a desktop package

Run this on the platform that will archive the app. Use the RID for that machine, for example `osx-arm64`, `win-x64`, or `linux-x64`.

```powershell
./Build/Build-CompilerApp.ps1 -Runtime osx-arm64 -OutputDirectory ./Artefacts/CompilerApp -Archive
```

The package includes the runtime needed to open the app. Compilation needs the .NET SDK and the selected target packs. If the SDK is missing, use **Download the .NET SDK**. If a runtime pack is missing, follow the restore command shown in the diagnostic. Select **Check again** after setup. The macOS archive contains a local `.app` bundle. Distribution outside development still requires the normal macOS signing and notarization process.

Select **Review dependencies** to check the selected mode, target and file rules. The Dependencies tab shows what the build includes and what the target machine needs. **Confirm and compile** builds from that exact review. Changing the selection clears the review, and changed inputs require a fresh review when you build.

Use **Save review** in the Dependencies tab to pass the review to the CLI with
`powerforge powershell build --reviewed-check` or `Build-PowerShellArtifact -ReviewedCheck`.
Use **Open review** to load a file made by `powerforge powershell check --write-review`
or `Test-PowerShellArtifact -WriteReview`. Select the same
source, target and file rules first. The app checks the current dependency
graph against the file before offering **Confirm and compile**. Save module
review files outside the module's source directory.

**Edit details** opens a side panel for the files that go into the output (the script and what it loads, the whole folder, or only the script, plus include and leave-out patterns) and for saved settings. Settings use the compiler's `powerforge.psproject.json` format. Saving adds the selected mode and target and keeps any other saved targets. Opening a settings file restores the source, file rules, mode, target and output folder. Use the CLI project commands for loose source sets, explicit entrypoints, custom artifact or diagnostics settings, provider packages, ABI locks, or required module acceptance scripts.

## How it talks to the engine

The window uses the same `PowerShellCompiler` as the CLI. It calls `Check` for the mode previews and the selected build, `CheckEnvironment` for prerequisites, and `Prepare` and `BuildReviewed` with the confirmed selection. The target picker uses the compiler's support matrix. See the [host API and packaging roadmap](../Docs/PowerForge.PowerShellCompilation.HostApi.md).
