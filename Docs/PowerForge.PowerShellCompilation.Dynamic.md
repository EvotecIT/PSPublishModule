# Dynamic script compilation (prototype)

The Strict compiler needs to prove the type of every value. Most scripts don't give it enough to do that. This prototype
takes the other route: values stay objects, and a small runtime decides what `+`, `-eq` or `.Name` means while the script
runs. The result is an executable that doesn't contain or start PowerShell. A script that needs more than the runtime has
gets PowerShell packaged with it, see [below](#scripts-that-need-powershell).

```powershell
powerforge powershell dynamic .\report.ps1 --out .\dist            # small executable, needs the .NET 10 runtime
powerforge powershell dynamic .\report.ps1 --out .\dist --native   # one native file, needs nothing installed
powerforge powershell dynamic .\report.ps1 --check                 # only list what stops the script from compiling
powerforge powershell dynamic .\report.ps1 --output json           # the result for another program to read
```

Building needs the .NET 10 SDK, and `--native` also needs the platform's C++ build tools. Script parameters work as in
PowerShell: `report.exe -Name Ada -Count 2`.

## The finished program

```powershell
powerforge powershell dynamic .\tool.ps1 --out .\dist --icon .\tool.png --version 1.2.0 --no-console --include templates,settings.json
```

- `--icon` takes an `.ico` file, or a square `.png` picture of 16 to 256 pixels.
- `--version` sets the version. Without it, the version comes from the script's `PSScriptInfo` comment, as do the company, author
  and copyright. The synopsis of the script's help becomes the description.
- `--no-console` starts without a console window, for scripts that show their own windows or run in the background. Output can
  still be redirected. Questions such as `Read-Host` are errors, and a script that fails shows its errors in a message box.
- `--admin` makes Windows ask for administrator rights when the program starts. A script with `#Requires -RunAsAdministrator`
  always gets this. Windows then opens a new console window unless the program is started from an elevated one.
- `--include` packages files and folders that the script reads, or programs it runs. The scripts must name them through a path
  that starts at `$PSScriptRoot`, such as `"$PSScriptRoot/templates/$name.html"`. A file with the same name beside the program is
  used instead of the packaged one, so settings can be changed later. Changes to the packaged copy may or may not last, so save
  data somewhere else. The program runs in PowerShell, as with `--with-powershell`.

`--icon`, `--no-console` and `--admin` are only for Windows.

## What works

- Functions, parameters with validation and parameter sets, pipeline input, splatting, dynamic scopes and script blocks.
- Classes and enums, with inheritance, interfaces, static members, hidden members, operators and validated properties.
- Hashtables, `[pscustomobject]`, arrays, strings, .NET types and methods, and PowerShell's conversions and operators.
- `try`/`catch`/`finally`, `$ErrorActionPreference`, `$Error`, `trap`, and continuing with the next statement after an error.
- `$?`, and chains such as `a && b || c`.
- Error records with an ID, a category and a target, also from `$PSCmdlet.WriteError()` and `Write-Error`.
- `return`, `break` and `continue` inside a statement used as a value, such as `$x = if ($y) { return 1 }`.
- The common parameters on every command and advanced function: `-ErrorVariable`, `-WarningVariable`, `-InformationVariable`,
  `-OutVariable`, `-PipelineVariable`, `-ErrorAction`, `-WarningAction`, `-InformationAction`, `-Verbose` and `-Debug`.
- `$PSDefaultParameterValues` that the script sets, `[ref]`, `data` sections and `switch -File`.
- `$ExecutionContext.SessionState` for paths, variables and `LanguageMode`.
- Loop labels, and `break` or `continue` that reach the loop of whoever called the code.
- `$PSVersionTable`, which names the PowerShell the program behaves like, and `$Host` with `UI.RawUI`.
- `Where-Object`, `ForEach-Object`, `Select-Object`, `Sort-Object`, `Group-Object`, `Measure-Object`, the `Write-*` commands,
  `Test-Path`, `Join-Path`, `Split-Path`, `Get-Date`, `New-Object`, `Add-Member`, `Start-Sleep`, `New-TimeSpan`, `New-Guid`,
  `Get-Random`, `Get-Unique`, `Tee-Object`, `Compare-Object`, `Read-Host`, `Out-Host`, `Write-Progress`, which shows nothing,
  `Join-String`, `ConvertFrom-StringData`, `Get-TimeZone`, `New-TemporaryFile`, and `Get-HotFix` on Windows, but not with `--native`.
- `Add-Member` on custom objects, with script properties, script methods and alias properties.
- `Import-PowerShellDataFile` for files with plain values, lists and tables. One with expressions, or with
  thousands of levels of nesting, is an error.
- `Get-Command` with a name, `Invoke-Command` on this computer, `Measure-Command`, and `Get-Variable`, `Set-Variable`,
  `New-Variable`, `Clear-Variable` and `Remove-Variable`.
- Processes: `Get-Process`, `Start-Process`, `Stop-Process`, `Wait-Process`.
- CSV: `ConvertFrom-Csv`, `ConvertTo-Csv`, `Import-Csv`, `Export-Csv`.
- XML: `[xml]`, with elements and attributes as properties, and `Select-Xml`. HTML: `ConvertTo-Html`.
- JSON: `ConvertFrom-Json` and `ConvertTo-Json`, with PowerShell's date, number and depth rules.
- Files and folders: `Get-Content`, `Set-Content`, `Add-Content`, `Out-File`, `Get-ChildItem`, `Get-Item`, `New-Item`,
  `Copy-Item`, `Move-Item`, `Rename-Item`, `Remove-Item`, `Resolve-Path`, `Convert-Path`, `Get-Location`,
  `Set-Location`, `Push-Location`, `Pop-Location`, `Get-FileHash`, `Select-String`, `Clear-Content`, `Invoke-Item`,
  `Compress-Archive`, `Expand-Archive`, `Get-PSDrive` with a name or `-PSProvider FileSystem`.
- Web requests: `Invoke-WebRequest` and `Invoke-RestMethod`, with sessions, credentials, tokens and retries, and
  `Test-Connection -Quiet`.
- Passwords: `Get-Credential`, which asks in the console, `[pscredential]`, `Read-Host -AsSecureString`,
  `ConvertTo-SecureString` and `ConvertFrom-SecureString`. The text is the same as PowerShell's: encrypted on
  Windows or with `-Key`, but only encoded on other systems without one, so anyone who has it can read the secret.
- The registry on Windows, through `HKCU:`, `HKLM:` and `Registry::` paths: `Get-ItemProperty`, `Get-ItemPropertyValue`,
  `Set-ItemProperty`, `New-ItemProperty`, `Remove-ItemProperty`, `Rename-ItemProperty`, and the commands for files that also
  work on keys.
- WMI on Windows: `Get-CimInstance`, `Get-CimAssociatedInstance` and `Invoke-CimMethod`, with queries, filters and namespaces, on this
  computer and not with `--native`. The usual classes are displayed as in PowerShell.
- Services on Windows: `Get-Service`, `Start-Service`, `Stop-Service`, `Restart-Service`, `Suspend-Service`, `Resume-Service`,
  `Set-Service`, `New-Service` and `Remove-Service`.
- `Add-Type` with C# code that is part of the script, which becomes part of the program, and `Add-Type -AssemblyName` for the
  libraries that are part of .NET.
- `New-Object -ComObject` on Windows, but not with `--native`.
- Programs such as `git` and `dotnet`, or any path to one, with `$LASTEXITCODE`, and pipeline input.
- Redirection of every stream to files, to `$null` and into the pipeline: `>`, `>>`, `2>`, `*>`, `3>&1`.
- Other script files that the script runs or dot-sources, see below.
- `[CmdletBinding()]`, `$PSCmdlet`, `$MyInvocation`, and `-WhatIf`, `-Confirm` and `-Verbose` on functions and the script.
- `Set-StrictMode` from version 2, `Clear-Host`, and `Write-Color` from PSWriteColor.
- Script modules, see below.
- `Format-Table`, `Format-List` and `Out-String`, the usual aliases of all these commands, and `Set-Alias` for your own.

`DynamicCommandTable.cs` lists the commands with their parameters. Custom objects, hashtables, files and paths are
displayed as PowerShell displays them.

## Script files

Script files that the script runs with `&` or dot-sources are compiled into the executable. The compiler must know which files
they are: a path built from `$PSScriptRoot`, a relative path, or a loop over `Get-ChildItem $PSScriptRoot/parts -Filter *.ps1`.
They keep their own `$PSScriptRoot`, parameters and `exit`. A file that only exists where the program runs needs PowerShell.

## Modules

`Import-Module` compiles a script module into the executable, so the module isn't needed where the program runs. The
compiler must know which module it is: a name, or a path built from `$PSScriptRoot`. A name is looked up in
`PSModulePath` on the machine that compiles, a relative path in the script's folder and then the folders above it. The
output lists each module with its version.

- Only functions the script can reach are compiled. What the others need doesn't matter.
- Modules keep their own `$script:` variables, private functions, exports and aliases. Loaders that dot-source the files
  of `Public` and `Private` folders are followed, and so are exports that are listed in a variable.
- Classes and enums of a module are available after `using module`.
- Tab completion declarations are ignored.
- Binary modules, nested modules, type and format files and exported variables need PowerShell.
- Module code that reads files through `$PSScriptRoot` stops the script.
- A function that is only called through a name in a variable isn't compiled. Calling it is an error that says so.

## Scripts that need PowerShell

When a script can't be compiled, for example because it imports a binary module or uses Windows Forms, the executable
runs the script in PowerShell instead. The output says so and gives the reasons. There are two kinds:

- **PowerShell 7** is packaged with the script. Nothing but .NET 10 needs to be installed, and with `--self-contained` not even that.
- **Windows PowerShell 5.1** is part of Windows, so the executable only holds the script and its modules, and starts at about
  12 KB. It is chosen when a script uses something PowerShell 7 doesn't have: `Get-WmiObject`, `Get-EventLog`, snap-ins,
  workflows, `Out-GridView` or `#Requires -PSEdition Desktop`. If the script also needs something only PowerShell 7 has, it
  stays with PowerShell 7, and the output names what fails.

```powershell
powerforge powershell dynamic .\excel.ps1 --out .\dist                        # packages PowerShell if the script needs it
powerforge powershell dynamic .\report.ps1 --out .\dist --with-powershell     # always packages PowerShell
powerforge powershell dynamic .\report.ps1 --out .\dist --windows-powershell  # always uses Windows PowerShell 5.1
powerforge powershell dynamic .\report.ps1 --out .\dist --without-powershell  # never does, and lists what stops the script
```

The script runs as a file in PowerShell's own console host, so output, errors, parameters, `#Requires` and exit codes are
PowerShell's. The modules don't need to be installed where it runs.

`powershell dynamic` doesn't use the dependency lock of `powershell build`. It packages the modules that it finds on the machine that
builds, and lists each one with its version. Compare that list, also available with `--output json`, with what you expect before
you release a program.

What the script uses is found and included:

- **Modules** named in `Import-Module`, `using module` or `#Requires -Modules`, the modules they require, and the modules of commands that
  the script uses without importing them. The functions that the script calls in a script module are followed too, so what they
  need is included, and a command that only Windows PowerShell has selects Windows PowerShell. Whole module folders are included, except hidden files and the Windows PowerShell
  libraries of modules that have both, or the PowerShell 7 ones for Windows PowerShell.
- **A single `.psm1` file**, wherever it is, with the script files it loads.
- **Script files** that the script runs or dot-sources through a name or a path built from `$PSScriptRoot`, and the files
  those use. Loops over `Get-ChildItem $PSScriptRoot/Private/*.ps1` are followed.
- **A module from a source checkout** is replaced by the installed module with the same name and GUID, because a checkout
  holds much more than the module. The output names both versions. Without an installed one, or when one of them has no GUID, the
  script is refused.
- **A module whose name is only known at run time** must be named: `--module PSWriteHTML,PSWriteOffice`. The script must then
  import it by name, not by path.

What to know about the result:

- With PowerShell 7, the file is about 60 MB plus the modules. A script that uses WPF or Windows Forms also needs the .NET
  desktop runtime. The first start extracts the file to the user's temporary folder, or to `DOTNET_BUNDLE_EXTRACT_BASE_DIR`.
  Later starts take about as long as `pwsh -NoProfile -File`.
- With Windows PowerShell, scripts and modules are extracted to the same place, in a folder that only the user, administrators
  and the system can change. A program that runs as administrator uses a folder under `%SystemRoot%\Temp` that only administrators
  and the system can change.
- With PowerShell 7, .NET itself extracts the files. For a program that runs as administrator, set `DOTNET_BUNDLE_EXTRACT_BASE_DIR` to a
  folder that other users and programs without those rights can't change.
- The program starts PowerShell with the execution policy `Bypass`, unless a group policy sets another one. A script that has to be changed
  to find its files loses its signature, which matters where the policy is `AllSigned`.
- The scripts are stored as text, so anyone with the file can read them.
- Error messages name the extracted script. `$PSScriptRoot` is the folder of the executable, and in another
  script file the folder it had relative to the script. Data files are only included with `--include`. The output lists the
  ones it recognizes, which must otherwise be beside the executable.
- Modules that belong to Windows, modules and commands that this machine doesn't have, and modules or scripts whose place is only
  known at run time aren't included. The output names them. They must exist where the program runs.
- `Start-Job` works, but in PowerShell 7 not with `--self-contained`.
- `using assembly` with a path isn't supported, and `--native` can't contain PowerShell.

## What stops a script

Without PowerShell, the compiler rejects anything it can't reproduce, with a line number: other commands, script
files it can't find, Windows Forms and WPF, WMI and services of other computers, changes to WMI objects with
`Set-CimInstance`, `return` inside a `trap`, and types that belong to PowerShell. A program that isn't in the
compiler's list needs its extension or path, because an unknown name could be a module's command. A list with variables as a program's argument, such as `git log $a,$b`,
must be in double quotes: PowerShell 7 passes the text `$a,$b` itself, which no script means.

`$PSCmdlet.ShouldProcess()` prints its preview under `-WhatIf`. A change that would ask for confirmation stops the script,
because a compiled script doesn't ask; `-Confirm:$false` lets it go ahead.

Commands that change files, the registry, processes and services show under `-WhatIf` what they would do, also when it comes from
a calling function, and a `-Verbose` on the command itself tells what they did. As in PowerShell, `Invoke-WebRequest` and
`Invoke-RestMethod` have no preview and still write the file of `-OutFile`. `Compress-Archive`, `Expand-Archive` and `Invoke-CimMethod` have no
preview and stop the script instead. So do `-Confirm`, and removing a folder with content without `-Recurse`. Nothing is
changed then. Removing a folder also removes the links in it, but never what they point to.

Some cases only show up while the script runs, and raise an error: converting other .NET objects to JSON, displaying
.NET objects that have no simple text form, and in a native build, reading a member of a type the script doesn't
name.

## Known differences

- `Set-Location` also changes the folder that .NET methods use for relative paths. In PowerShell they keep the first one.
- `Get-Command` only knows the functions of the script, the commands in the compiler's list and programs. Their parameters and
  their text are not available.
- Different kinds of objects that follow each other without a `Format-Table` or `Format-List`, such as a process after a
  file hash, can raise an error instead of the long list that PowerShell shows.
- `Start-Process` without `-NoNewWindow` opens documents and addresses as PowerShell does, but cannot redirect the output.
- C# types of `Add-Type` exist from the start, not only after the command. Their code can only use the libraries of .NET, and a
  mistake in it stops the build.
- `-ErrorVariable` holds the error records only. PowerShell sometimes adds the exception of a stopped command as another item.
- For a function, `-ErrorVariable` also holds the errors about pipeline input that fits no parameter. PowerShell only shows them.
- Apart from changes to files, the registry, processes and services, commands write no messages of their own under `-Verbose`.
- `[Credential()]` on a parameter doesn't turn a user name into a question for the password.
- The headers and body of `Invoke-WebRequest` are the same, but its result has another type name.
- A password or token that a web session saved over HTTPS isn't sent over HTTP without `-AllowUnencryptedAuthentication`. PowerShell sends it.
- `Expand-Archive` doesn't write through a link in the target folder.
- Error messages are one line, without the source excerpt PowerShell adds.
- `$PSCommandPath` and the script's own `$MyInvocation.MyCommand` name the executable, not the `.ps1` file.
- As in PowerShell, the first result written 300 ms or more after a table started shows the table and fixes its column widths.
  A compiled script runs faster, so more rows can count for the widths. `Format-Table` still waits for all of its input.
- The text after "Conversion from JSON failed with error:" comes from the .NET parser and differs.
- The category and ID of an error that a command reports are approximate: the kind of a missing file, command or access is right, others can be
  `NotSpecified`.
- File errors, attributes and listings follow PowerShell on Windows. Other systems haven't been compared.

## How it fits together

`PowerShellDynamicCompiler` turns the syntax tree into C#. The files in `Dynamic/Runtime` are embedded as source and
compiled into each executable. `PowerShellDynamicCompilationTests` runs the scripts in
`Fixtures/PowerShellCompilationDynamic` both ways and compares the output.
