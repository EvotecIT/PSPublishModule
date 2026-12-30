namespace PowerForge;

/// <summary>Commands, functions and aliases that come with PowerShell itself, which need no module.</summary>
internal static class PowerShellPackagedCommands
{
    /// <summary>What the packaged PowerShell 7 has.</summary>
    internal static readonly HashSet<string> Names = Read("""
        ? % ac Add-Content Add-History Add-Member Add-Type cat cd cd.. cd\ cd~ chdir clc clear Clear-Content Clear-History Clear-Host Clear-Item Clear-ItemProperty
        Clear-RecycleBin Clear-Variable clhy cli clp cls clv cnsn compare Compare-Object Connect-PSSession Connect-WSMan Convert-Path ConvertFrom-CliXml ConvertFrom-Csv
        ConvertFrom-Json ConvertFrom-Markdown ConvertFrom-SddlString ConvertFrom-SecureString ConvertFrom-StringData ConvertTo-CliXml ConvertTo-Csv ConvertTo-Html ConvertTo-Json
        ConvertTo-SecureString ConvertTo-Xml copy Copy-Item Copy-ItemProperty cp cpi cpp cvpa dbp Debug-Job Debug-Process Debug-Runspace del diff dir Disable-ExperimentalFeature
        Disable-PSBreakpoint Disable-PSRemoting Disable-PSSessionConfiguration Disable-PSTrace Disable-PSWSManCombinedTrace Disable-RunspaceDebug Disable-WSManCredSSP
        Disable-WSManTrace Disconnect-PSSession Disconnect-WSMan dnsn ebp echo Enable-ExperimentalFeature Enable-PSBreakpoint Enable-PSRemoting Enable-PSSessionConfiguration
        Enable-PSTrace Enable-PSWSManCombinedTrace Enable-RunspaceDebug Enable-WSManCredSSP Enable-WSManTrace Enter-PSHostProcess Enter-PSSession epal epcsv erase etsn
        Exit-PSHostProcess Exit-PSSession Export-Alias Export-Clixml Export-Csv Export-FormatData Export-ModuleMember Export-PSSession exsn fc fhx fl foreach ForEach-Object
        Format-Custom Format-Hex Format-List Format-Table Format-Wide ft fw gal gbp gc gcai gcb gci gcim gcls gcm gcms gcs gdr gerr Get-Acl Get-Alias Get-AuthenticodeSignature
        Get-ChildItem Get-CimAssociatedInstance Get-CimClass Get-CimInstance Get-CimSession Get-Clipboard Get-CmsMessage Get-Command Get-ComputerInfo Get-Content Get-Counter
        Get-Credential Get-Culture Get-Date Get-Error Get-Event Get-EventSubscriber Get-ExecutionPolicy Get-ExperimentalFeature Get-FileHash Get-FormatData Get-Help Get-History
        Get-Host Get-HotFix Get-Item Get-ItemProperty Get-ItemPropertyValue Get-Job Get-Location Get-LogProperties Get-MarkdownOption Get-Member Get-Module Get-PfxCertificate
        Get-Process Get-PSBreakpoint Get-PSCallStack Get-PSDrive Get-PSHostProcessInfo Get-PSProvider Get-PSSession Get-PSSessionCapability Get-PSSessionConfiguration
        Get-PSSubsystem Get-Random Get-Runspace Get-RunspaceDebug Get-SecureRandom Get-Service Get-TimeZone Get-TraceSource Get-TypeData Get-UICulture Get-Unique Get-Uptime
        Get-Variable Get-Verb Get-WinEvent Get-WSManCredSSP Get-WSManInstance ghy gi gin gjb gl gm gmo gp gps gpv group Group-Object gsn gsv gtz gu gv h help history icim icm iex
        ihy ii Import-Alias Import-Clixml Import-Csv Import-LocalizedData Import-Module Import-PowerShellDataFile Import-PSSession Invoke-CimMethod Invoke-Command
        Invoke-Expression Invoke-History Invoke-Item Invoke-RestMethod Invoke-WebRequest Invoke-WSManAction ipal ipcsv ipmo irm iwr Join-Path Join-String kill ls man md measure
        Measure-Command Measure-Object mi mkdir mount move Move-Item Move-ItemProperty mp mv nal ncim ncms ncso ndr New-Alias New-CimInstance New-CimSession New-CimSessionOption
        New-Event New-FileCatalog New-Guid New-Item New-ItemProperty New-Module New-ModuleManifest New-Object New-PSDrive New-PSRoleCapabilityFile New-PSSession
        New-PSSessionConfigurationFile New-PSSessionOption New-PSTransportOption New-Service New-TemporaryFile New-TimeSpan New-Variable New-WinEvent New-WSManInstance
        New-WSManSessionOption ni nmo nsn nv ogv oh oss Out-Default Out-File Out-GridView Out-Host Out-Null Out-Printer Out-String Pause Pop-Location popd prompt
        Protect-CmsMessage ps Push-Location pushd pwd r rbp rcie rcim rcjb rcms rcsn rd rdr Read-Host Receive-Job Receive-PSSession Register-ArgumentCompleter
        Register-CimIndicationEvent Register-EngineEvent Register-ObjectEvent Register-PSSessionConfiguration Remove-Alias Remove-CimInstance Remove-CimSession Remove-Event
        Remove-Item Remove-ItemProperty Remove-Job Remove-Module Remove-PSBreakpoint Remove-PSDrive Remove-PSSession Remove-Service Remove-TypeData Remove-Variable
        Remove-WSManInstance ren Rename-Computer Rename-Item Rename-ItemProperty Resolve-Path Restart-Computer Restart-Service Resume-Service ri rjb rm rmdir rmo rni rnp rp rsn
        rv rvpa sajb sal saps sasv Save-Help sbp scb scim select Select-Object Select-String Select-Xml Send-MailMessage set Set-Acl Set-Alias Set-AuthenticodeSignature
        Set-CimInstance Set-Clipboard Set-Content Set-Date Set-ExecutionPolicy Set-Item Set-ItemProperty Set-Location Set-LogProperties Set-MarkdownOption Set-PSBreakpoint
        Set-PSDebug Set-PSSessionConfiguration Set-Service Set-StrictMode Set-TimeZone Set-TraceSource Set-Variable Set-WSManInstance Set-WSManQuickConfig shcm Show-Command
        Show-Markdown si sl sleep sls sort Sort-Object sp spjb Split-Path spps spsv start Start-Job Start-Process Start-Service Start-Sleep Start-Trace Start-Transcript
        Stop-Computer Stop-Job Stop-Process Stop-Service Stop-Trace Stop-Transcript stz Suspend-Service sv TabExpansion2 tee Tee-Object Test-Connection Test-FileCatalog Test-Json
        Test-ModuleManifest Test-Path Test-PSSessionConfigurationFile Test-WSMan Trace-Command type Unblock-File Unprotect-CmsMessage Unregister-Event
        Unregister-PSSessionConfiguration Update-FormatData Update-Help Update-List Update-TypeData Wait-Debugger Wait-Event Wait-Job Wait-Process where Where-Object wjb write
        Write-Debug Write-Error Write-Host Write-Information Write-Output Write-Progress Write-Verbose Write-Warning
        """);

    /// <summary>What Windows PowerShell 5.1 has and PowerShell 7 does not.</summary>
    internal static readonly HashSet<string> OnlyInWindowsPowerShell = Read("""
        Add-Computer Add-PSSnapin asnp CFS Checkpoint-Computer Clear-EventLog Complete-Transaction Convert-String ConvertFrom-String curl Disable-ComputerRestore
        Enable-ComputerRestore epsn Export-BinaryMiLog Export-Console Export-Counter Get-ComputerRestorePoint Get-ControlPanelItem Get-EventLog Get-PSSnapin Get-Transaction
        Get-WmiObject gsnp gwmi Import-BinaryMiLog Import-Counter ImportSystemModules Invoke-WmiMethod ipsn ise iwmi Limit-EventLog lp more New-EventLog New-WebServiceProxy npssc
        Register-WmiEvent Remove-Computer Remove-EventLog Remove-PSSnapin Remove-WmiObject Reset-ComputerMachinePassword Restore-Computer Resume-Job rsnp rujb rwmi sc
        Set-WmiInstance Show-ControlPanelItem Show-EventLog Start-Transaction sujb Suspend-Job swmi Test-ComputerSecureChannel trcm Undo-Transaction Use-Transaction wget
        Write-EventLog
        """);

    /// <summary>What PowerShell 7 has and Windows PowerShell 5.1 does not.</summary>
    internal static readonly HashSet<string> NotInWindowsPowerShell = Read("""
        cd~ ConvertFrom-CliXml ConvertFrom-Markdown ConvertTo-CliXml Disable-ExperimentalFeature Enable-ExperimentalFeature gerr Get-Error Get-ExperimentalFeature
        Get-MarkdownOption Get-PSSubsystem Get-SecureRandom Get-Uptime Join-String Remove-Alias Remove-Service Set-MarkdownOption Show-Markdown Test-Json
        """);

    private static HashSet<string> Read(string names) => new(names.Split(new[] { ' ', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries), StringComparer.OrdinalIgnoreCase);
}
