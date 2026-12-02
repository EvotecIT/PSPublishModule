function Write-PowerForgePublicReleaseProvenance {
    param(
        [string] $ProvenancePath,
        [string] $SignedProvenancePath,
        [psobject] $ReleaseConfig,
        [string] $Version,
        [string] $ExpectedCommit,
        [bool] $SourceDirty
    )

    $moduleName = [string] $ReleaseConfig.Module.ModuleName
    $record = [ordered]@{
        schemaVersion = 1
        moduleName    = $moduleName
        version       = $Version
        repository    = "https://github.com/$($ReleaseConfig.GitHub.Owner)/$($ReleaseConfig.GitHub.Repository)"
        commit        = $ExpectedCommit
        sourceDirty   = $SourceDirty
    }
    $escapedModuleName = $moduleName.Replace("'", "''")
    $attestation = @"
@{
    SchemaVersion = '1'
    ModuleName = '$escapedModuleName'
    Version = '$Version'
    SourceRevision = '$($ExpectedCommit.ToLowerInvariant())'
    SourceDirty = 'false'
}
"@
    $files = @(
        @{ Path = $ProvenancePath; Text = ($record | ConvertTo-Json -Depth 5); Encoding = [Text.UTF8Encoding]::new($true) }
        @{ Path = $SignedProvenancePath; Text = $attestation; Encoding = [Text.UTF8Encoding]::new($false) }
    )
    $created = [Collections.Generic.List[string]]::new()
    try {
        foreach ($file in $files) {
            if (Test-Path -LiteralPath $file.Path) {
                throw "Refusing to overwrite existing module release provenance: $($file.Path)"
            }
            $stream = [IO.File]::Open($file.Path, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write)
            $created.Add($file.Path)
            try {
                $writer = [IO.StreamWriter]::new($stream, $file.Encoding)
                try {
                    $writer.WriteLine($file.Text)
                } finally {
                    $writer.Dispose()
                }
            } finally {
                $stream.Dispose()
            }
        }
    } catch {
        foreach ($path in $created) {
            Remove-Item -LiteralPath $path -Force -ErrorAction SilentlyContinue
        }
        throw
    }
    $created
}
