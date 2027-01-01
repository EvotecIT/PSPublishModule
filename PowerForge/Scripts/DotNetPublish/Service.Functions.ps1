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

function Test-PasswordlessAccount {
    param([string]$Name)

    # Built-in accounts, managed service accounts and the virtual account of a service (NT SERVICE\<name>).
    return $Name -in @('LocalSystem', 'NT AUTHORITY\SYSTEM', 'LocalService', 'NT AUTHORITY\LocalService', 'NetworkService', 'NT AUTHORITY\NetworkService') -or
        $Name -like 'NT SERVICE\*' -or $Name.EndsWith('$')
}
