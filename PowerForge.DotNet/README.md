# PowerForge.DotNet

.NET publishing for the PowerForge packages. It sits on top of `PowerForge` and is used by `PowerForge.Apple`, `PowerForge.Release` and the hosts (the `powerforge` CLI, PSPublishModule, PowerForge Studio):

- The `dotnet publish` pipeline: configuration, plans, the pipeline runner, publish layouts, build and package provenance, release artifacts and their verification, signing profiles and third-party notices.
- .NET repository releases: preparation, pack strategy, NuGet sources and publication destinations, summaries and display models, and release builds with assembly signing.
- NuGet: the `dotnet nuget` client for push and sign, package publishing, version resolution, trusted publishing, certificate export and the release manifest verifier.
- Installers: WiX/MSI installer definitions, their compiler and source emitters, and MSI package metadata.
- Microsoft Store submissions, winget manifests and submissions, and bundle post-processing.
- Bound project versions and package feed settings for project builds.

## MSI upgrade summary

Set `Authoring.UpgradeSummary` to a short explanation of what your installer preserves. On a detected major upgrade, the WiX wizard shows this text between the license agreement and the ready page. Back returns to the summary. First installations keep the folder selection and custom dialogs. Maintenance keeps its normal flow.

The upgrade summary requires the installer to remember the install folder (the default, see below). It changes navigation only. Condition first-install actions on `NOT Installed AND NOT WIX_UPGRADE_DETECTED` and preserve existing settings in the installer itself.

## Remembered install folder and settings

Generated installers record the chosen install folder under `HKLM\Software\{Manufacturer}\{Product name}` (`HKCU` for per-user packages) as `InstallFolder`, and upgrades and repairs reuse it. A folder given on the command line still wins, so an upgrade can move the application:

```powershell
msiexec /i Product.msi INSTALLFOLDER="E:\Apps\Product"
```

Set `Authoring.SettingsRegistryKey` to keep an existing key, or `Authoring.RememberInstallFolder` to `false` to opt out. An install-folder input with its own `RegistrySearch` keeps the older hand-written pattern; remove that input and its `InstallFolder` registry component to switch.

Set `Remember` on other inputs, such as a data folder or port, to store them the same way. The order is command line, then the remembered value, then `DefaultValue`. Passwords, license keys, hidden inputs and checkboxes can't be remembered.

## Executable actions

`Authoring.ExecutableActions` with `Return` set to `check` or `ignore` run through WiX `WixQuietExec`: no console window opens and the program's output is written to the MSI log. `asyncWait` and `asyncNoWait` actions still start the executable directly.

The package targets `net472`, `net8.0` and `net10.0`.
