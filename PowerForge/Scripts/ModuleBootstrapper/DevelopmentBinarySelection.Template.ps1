$PowerForgeDevelopmentBinaryLoaded = $false
$PowerForgeDevelopmentPackagedFallback = $true
{{DevelopmentBinaryLoaderBlock}}

if (-not $PowerForgeDevelopmentBinaryLoaded) {
{{PackagedBinaryLoaderBlock}}
}
