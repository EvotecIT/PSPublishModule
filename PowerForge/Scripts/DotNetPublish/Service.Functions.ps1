function Get-CommandLineTokens {
    param([string]$CommandLine)

    # Keep original spans; option-like text inside a quoted value is never an option.
    # A quote changes the Windows argument boundary only after an even number of backslashes.
    $tokenStart = -1
    $quoted = $false
    $backslashes = 0
    for ($index = 0; $index -le $CommandLine.Length; $index++) {
        if ($index -eq $CommandLine.Length -or ([char]::IsWhiteSpace($CommandLine[$index]) -and -not $quoted)) {
            if ($tokenStart -ge 0) {
                $text = $CommandLine.Substring($tokenStart, $index - $tokenStart)
                $equals = $text.IndexOf('=')
                $optionName = if ($equals -ge 0) { $text.Substring(0, $equals) } else { $text }
                # Classify only fixed option names, including whole-token quotes. Values stay raw.
                # Escaped literal quotes leave a backslash and cannot match these ASCII names.
                [pscustomobject]@{ Index = $tokenStart; Length = $index - $tokenStart; OptionName = $optionName.Replace('"', ''); HasEquals = $equals -ge 0 }
                $tokenStart = -1
            }
            $backslashes = 0
            continue
        }
        if ($tokenStart -lt 0) { $tokenStart = $index }
        $character = $CommandLine[$index]
        if ($character -eq '"' -and $backslashes % 2 -eq 0) { $quoted = -not $quoted }
        if ($character -eq '\') { $backslashes++ } else { $backslashes = 0 }
    }
    if ($quoted) { throw 'The service command line contains an unterminated quoted argument.' }
}

function Get-ConfigOption([string]$CommandLine) {
    # The path in --config or --config-path, without quotes.
    $tokens = @(Get-CommandLineTokens -CommandLine $CommandLine)
    for ($index = 0; $index -lt $tokens.Count; $index++) {
        $token = $tokens[$index]
        if ($token.OptionName -notin '--config', '--config-path') { continue }
        $text = $CommandLine.Substring($token.Index, $token.Length)
        if ($token.HasEquals) { return $text.Substring($text.IndexOf('=') + 1).Trim('"') }
        if ($index + 1 -lt $tokens.Count) { return $CommandLine.Substring($tokens[$index + 1].Index, $tokens[$index + 1].Length).Trim('"') }
    }
}

function Test-PasswordlessAccount {
    param([string]$Name)

    # Built-in accounts, managed service accounts and the virtual account of a service (NT SERVICE\<name>).
    return $Name -in @('LocalSystem', 'NT AUTHORITY\SYSTEM', 'LocalService', 'NT AUTHORITY\LocalService', 'NetworkService', 'NT AUTHORITY\NetworkService') -or
        $Name -like 'NT SERVICE\*' -or $Name.EndsWith('$')
}

function Get-BackupFolder([string]$Root, [string]$BackupPath) {
    # A new dated folder for the files that a version no longer ships.
    if ([string]::IsNullOrWhiteSpace($BackupPath)) { $BackupPath = '..\Backup' }
    $name = '{0}-{1}' -f (Split-Path -Leaf $Root), (Get-Date -Format 'yyyyMMdd-HHmmss')
    $folder = $first = [IO.Path]::GetFullPath([IO.Path]::Combine($Root, $BackupPath, $name))
    for ($suffix = 1; Test-Path -LiteralPath $folder; $suffix++) { $folder = "$first-$suffix" }
    $folder
}
