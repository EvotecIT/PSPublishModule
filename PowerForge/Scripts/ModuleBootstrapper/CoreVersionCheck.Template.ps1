# Stop before any assembly loads on a PowerShell 7 release older than the .NET runtime the module was built for.
if ($PSEdition -eq 'Core') {
    $PowerForgePowerShellVersion = $PSVersionTable.PSVersion
    if ([version]('{0}.{1}.{2}' -f $PowerForgePowerShellVersion.Major, $PowerForgePowerShellVersion.Minor, $PowerForgePowerShellVersion.Patch) -lt [version]'{{MinimumVersion}}') {
        throw ('{0} needs PowerShell {1} or later on PowerShell 7; this is {2}.{{DesktopNote}}' -f '{{ModuleName}}', '{{MinimumVersionLabel}}', $PowerForgePowerShellVersion)
    }
    # Remove-Variable would load the whole Utility module only for this.
    $ExecutionContext.SessionState.PSVariable.Remove('PowerForgePowerShellVersion')
}
