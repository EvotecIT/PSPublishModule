#nullable enable
namespace PowerForge.Generated.Dynamic;

/// <summary>
/// The commands a compiled script can run without PowerShell. The compiler rejects any other command, and the runtime
/// binds arguments from the same text. Each entry lists parameters: / alias, @n position, ! switch, | pipeline input, + mandatory, * takes the remaining arguments.
/// </summary>
internal static class DynamicCommandTable
{
    internal static readonly System.Collections.Generic.Dictionary<string, string> Commands = new(System.StringComparer.OrdinalIgnoreCase)
    {
        ["Where-Object"] = "FilterScript@0 InputObject|",
        ["ForEach-Object"] = "Process@0 Begin End InputObject|",
        ["Select-Object"] = "Property@0 ExpandProperty ExcludeProperty First Last Skip Unique! InputObject|",
        ["Sort-Object"] = "Property@0 Descending! Unique! InputObject|",
        ["Group-Object"] = "Property@0 NoElement! AsHashTable! AsString! InputObject|",
        ["Measure-Object"] = "Property@0 Sum! Average! Minimum! Maximum! InputObject|",
        ["Write-Output"] = "InputObject|* NoEnumerate!",
        ["Out-Null"] = "InputObject|",
        ["Out-String"] = "InputObject| Width",
        ["Write-Host"] = "Object|* NoNewline! Separator ForegroundColor BackgroundColor",
        ["Write-Warning"] = "Message@0| WarningAction/wa",
        ["Write-Verbose"] = "Message@0| Verbose/vb!",
        ["Write-Debug"] = "Message@0| Debug/db!",
        ["Write-Information"] = "MessageData@0| InformationAction/infa",
        ["Write-Error"] = "Message@0|",
        ["Get-Date"] = "Date@0| Format UFormat",
        ["Join-Path"] = "Path@0| ChildPath@1 AdditionalChildPath@2",
        ["Split-Path"] = "Path@0| Parent! Leaf! LeafBase! Extension!",
        ["Test-Path"] = "Path@0| LiteralPath PathType",
        ["Get-Content"] = "Path@0| LiteralPath Raw! Encoding",
        ["Set-Content"] = "Path@0 Value@1| LiteralPath Encoding NoNewline! Force! PassThru! WhatIf! Confirm!",
        ["Add-Content"] = "Path@0 Value@1| LiteralPath Encoding NoNewline! Force! PassThru! WhatIf! Confirm!",
        ["Out-File"] = "FilePath@0 Encoding@1 InputObject| LiteralPath Append! NoClobber! NoNewline! Force! Width WhatIf! Confirm!",
        ["New-Item"] = "Path@0 Name ItemType Value| Force! WhatIf! Confirm!",
        ["Get-Item"] = "Path@0| LiteralPath Force!",
        ["Get-ChildItem"] = "Path@0| Filter@1 LiteralPath Include Exclude Recurse! Depth File! Directory! Name! Force!",
        ["Remove-Item"] = "Path@0| LiteralPath Recurse! Force! WhatIf! Confirm!",
        ["Copy-Item"] = "Path@0| Destination@1 LiteralPath Recurse! Force! PassThru! WhatIf! Confirm!",
        ["Move-Item"] = "Path@0| Destination@1 LiteralPath Force! PassThru! WhatIf! Confirm!",
        ["Rename-Item"] = "Path@0| NewName@1 LiteralPath Force! PassThru! WhatIf! Confirm!",
        ["Resolve-Path"] = "Path@0| LiteralPath Relative!",
        ["Convert-Path"] = "Path@0| LiteralPath",
        ["Get-Location"] = "",
        ["ConvertFrom-Json"] = "InputObject@0| AsHashtable! Depth NoEnumerate!",
        ["ConvertTo-Json"] = "InputObject@0| Depth Compress! EnumsAsStrings! AsArray! EscapeHandling",
        ["Format-Table"] = "Property@0 InputObject| AutoSize! Wrap! HideTableHeaders! GroupBy",
        ["Format-List"] = "Property@0 InputObject|",
        ["Clear-Host"] = "",
        ["Set-StrictMode"] = "Version@0 Off!",
        // Not part of PowerShell, but so common in our scripts that it would otherwise stop them.
        ["Write-Color"] = "Text/T@0 Color/C/ForegroundColor/FGC@1 BackGroundColor/B/BGC@2 StartTab/Indent@3 LinesBefore@4 LinesAfter@5 StartSpaces@6 LogFile/L@7 DateTimeFormat/DateFormat/TimeFormat@8 LogTime/LogTimeStamp@9 LogRetry@10 Encoding@11 ShowTime! NoNewLine! HorizontalCenter! NoConsoleOutput/HideConsole!",
        ["Start-Sleep"] = "Seconds@0 Milliseconds",
        ["New-Object"] = "TypeName@0 ArgumentList@1 Property",
        ["Add-Member"] = "MemberType NotePropertyName@0 NotePropertyValue@1 Name Value PassThru! Force! InputObject|",
    };

    internal static readonly System.Collections.Generic.Dictionary<string, string> Aliases = new(System.StringComparer.OrdinalIgnoreCase)
    {
        ["?"] = "Where-Object", ["where"] = "Where-Object", ["%"] = "ForEach-Object", ["foreach"] = "ForEach-Object",
        ["select"] = "Select-Object", ["sort"] = "Sort-Object", ["group"] = "Group-Object", ["measure"] = "Measure-Object",
        ["echo"] = "Write-Output", ["write"] = "Write-Output", ["gc"] = "Get-Content", ["cat"] = "Get-Content", ["type"] = "Get-Content", ["sleep"] = "Start-Sleep",
        ["cls"] = "Clear-Host", ["clear"] = "Clear-Host", ["Write-Colour"] = "Write-Color",
        ["ls"] = "Get-ChildItem", ["dir"] = "Get-ChildItem", ["gci"] = "Get-ChildItem", ["gi"] = "Get-Item", ["ni"] = "New-Item",
        ["ft"] = "Format-Table", ["fl"] = "Format-List", ["rvpa"] = "Resolve-Path", ["pwd"] = "Get-Location", ["gl"] = "Get-Location",
        ["del"] = "Remove-Item", ["erase"] = "Remove-Item", ["rd"] = "Remove-Item", ["ri"] = "Remove-Item", ["rm"] = "Remove-Item", ["rmdir"] = "Remove-Item",
        ["copy"] = "Copy-Item", ["cp"] = "Copy-Item", ["cpi"] = "Copy-Item", ["move"] = "Move-Item", ["mv"] = "Move-Item", ["mi"] = "Move-Item", ["ren"] = "Rename-Item", ["rni"] = "Rename-Item",
    };
}
