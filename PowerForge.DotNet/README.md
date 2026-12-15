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

Set `Authoring.SettingsRegistryKey` to keep an existing key, or `Authoring.RememberInstallFolder` to `false` to opt out. A remembered install folder needs an uppercase `InstallDirectoryId` (the default `INSTALLFOLDER` is fine), because a mixed-case ID is a private property that an elevated install never receives from the dialogs. An install-folder input with its own `RegistrySearch` keeps the older hand-written pattern; remove that input and its `InstallFolder` registry component to switch.

Set `Remember` on other inputs, such as a data folder or port, to store them the same way. The order is command line, then the remembered value, then `DefaultValue`. Passwords, license keys, hidden inputs and checkboxes can't be remembered. A remembered input with a `DefaultValue` must be `Required`: a cleared value is stored as empty, which reads back as "nothing remembered", so the default would return. Windows Installer stores a registry value that starts with `#` as a number, so a remembered value shouldn't start with `#`; the validator rejects such a default.

## Executable actions

`Authoring.ExecutableActions` choose how Windows Installer starts the program with `Host`:

- `Direct` (default) starts the executable itself. It has no time limit and its output isn't logged. Elevated actions run in the installer service session, so no window reaches the user; an impersonated console program can show one.
- `Quiet` runs it through WiX `WixQuietExec`: no console window, and the command line and output go to the MSI log. It requires `HideTarget: false`, because the log shows the full command line.
- `Silent` runs it through `WixSilentExec`: no console window and nothing logged, for actions that pass secrets.

`Quiet` and `Silent` need `Return: check` or `ignore`. WiX reads the output until it closes, then gives the executable 60 seconds to exit (it can't pass a longer timeout to a deferred action) and fails the action if it is still running. A child process that keeps the output open makes the install wait for it. Use `Direct` for long-running steps such as data migrations, and for steps that start background processes.

## MSI Windows services

A `Service` component can describe a production service without hand-written WiX or `sc.exe` scripts:

- `Recovery` restarts the service after a failure. `RestartDelaySequenceSeconds` (or `RestartDelaySeconds` three times), `ResetPeriodSeconds` and `ApplyToNonCrashFailures` have the same meaning as in the service lifecycle options. The installer applies them with `sc.exe failure` and `sc.exe failureflag` once the service is registered, because the Windows Installer service configuration tables are documented as unreliable.
- `Dependencies` lists services, or load-order groups with `Group: true`, that must start first.
- `StartPropertyName` names a public property that takes `auto`, `demand` or `disabled`. With `PreserveExistingStartType`, an upgrade keeps the start type of the installed service. With `PreserveExistingAccount` and `AccountPropertyName`, it keeps the service account. The order is: a value on the command line, then the existing service's value, then `Start` or `Account`. A service set to `disabled` is not started on install. A preserved user account needs its password again, since Windows keeps no readable copy, and the installer stops with a message when it is missing. Built-in, virtual (`NT SERVICE\...`) and group managed service accounts (`DOMAIN\name$`) need no password. Inputs used for these properties must be `Secure` and have no `DefaultValue`.
- `FirewallExceptions` opens an inbound port for the service executable. A rule that accepts any address on the `Public` or `All` profile is rejected, including `RemoteAddresses` such as `*`, `Any` or `0.0.0.0/0`. Use the `Domain` or `Private` profile, `Scope: LocalSubnet`, or specific `RemoteAddresses` instead.

Other components that services often need:

- A `Folder` component below `CommonAppDataFolder` can grant a service account `Modify` or `ReadExecute` through `Permissions`, so the data folder needs no manual `icacls`. Folders elsewhere, such as the install folder, are rejected. This keeps a service account from changing program files.
- `UrlShortcut` creates a `.url` shortcut, for example `http://127.0.0.1:9837` in the Start menu, that opens a local admin console in the browser.
- `EnvironmentVariable` sets a machine environment variable from a `Value` or from the `ValueProperty` of a declared `Secure` input. Password and license-key inputs must be `Hidden`. A value from an input is written with `reg.exe` through WixSilentExec, which logs neither the command nor its output, because the Environment table logs values even for hidden properties; the value cannot contain double quotes or end with a backslash. By default an upgrade without the property on the command line keeps the current value; with `PreserveExistingValue: false` it removes the variable. A rolled-back install, upgrade or uninstall deletes a variable it created and puts back a previous plain string value; an expandable string, or a value that starts with `#`, contains a quote or ends with a backslash, is not put back. The installer broadcasts the environment change after install and uninstall, so programs started afterwards from Explorer see the new value. The final uninstall removes only the variables the installed version declares: keep a variable's component, with the same `Name`, in later versions so an uninstall still removes it. A service running as LocalSystem may see a new or changed machine variable only after a restart of Windows.

The log-on-as-a-service right is not granted. Grant it through Group Policy for accounts that need it.

The package targets `net472`, `net8.0` and `net10.0`.
