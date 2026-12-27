#nullable enable
namespace PowerForge.Generated.Dynamic;

/// <summary>
/// The commands a compiled script can run without PowerShell. The compiler rejects any other command, and the runtime
/// binds arguments from the same text. Each entry lists parameters: / alias, @n position, ! switch, | pipeline input, + mandatory and = never null or empty, * takes the remaining arguments.
/// </summary>
internal static class DynamicCommandTable
{
    internal static readonly System.Collections.Generic.Dictionary<string, string> Commands = Here(new(System.StringComparer.OrdinalIgnoreCase)
    {
        ["Where-Object"] = "FilterScript@0 InputObject|",
        ["ForEach-Object"] = "Process@0* Begin End InputObject|",
        ["Select-Object"] = "Property@0 ExpandProperty ExcludeProperty First Last Skip SkipLast Index Unique! InputObject|",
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
        ["Write-Error"] = "Message@0| Exception ErrorId Category TargetObject ErrorRecord",
        ["Get-Date"] = "Date/LastWriteTime@0| Format UFormat Year Month Day Hour Minute Second Millisecond AsUTC! UnixTimeSeconds/UnixTime",
        ["Join-Path"] = "Path@0|+ ChildPath@1 AdditionalChildPath@2*",
        ["Split-Path"] = "Path@0|+ Parent! Leaf! LeafBase! Extension!",
        ["Test-Path"] = "Path@0| LiteralPath PathType/Type",
        ["Get-Content"] = "Path@0|+ LiteralPath+ Raw! Encoding AsByteStream! TotalCount/First/Head Tail/Last",
        ["Set-Content"] = "Path@0+ Value@1| AsByteStream! LiteralPath+ Encoding NoNewline! Force! PassThru! WhatIf! Confirm!",
        ["Add-Content"] = "Path@0+ Value@1| AsByteStream! LiteralPath+ Encoding NoNewline! Force! PassThru! WhatIf! Confirm!",
        ["Out-File"] = "FilePath@0+ Encoding@1 InputObject| LiteralPath+ Append! NoClobber! NoNewline! Force! Width WhatIf! Confirm!",
        ["New-Item"] = "Path@0+ Name ItemType/Type Value| Force! WhatIf! Confirm!",
        ["Get-Item"] = "Path@0|+ LiteralPath+ Force!",
        ["Get-ChildItem"] = "Path@0| Filter@1 LiteralPath+ Include Exclude Recurse! Depth File! Directory! Name! Force!",
        ["Remove-Item"] = "Path@0|+ LiteralPath+ Recurse! Force! WhatIf! Confirm!",
        ["Copy-Item"] = "Path@0|+ Destination@1 LiteralPath+ Recurse! Force! PassThru! WhatIf! Confirm!",
        ["Move-Item"] = "Path@0|+ Destination@1 LiteralPath+ Force! PassThru! WhatIf! Confirm!",
        ["Rename-Item"] = "Path@0|+ NewName@1+ LiteralPath+ Force! PassThru! WhatIf! Confirm!",
        ["Resolve-Path"] = "Path@0|+ LiteralPath+ Relative!",
        ["Convert-Path"] = "Path@0|+ LiteralPath+",
        ["Get-Location"] = "",
        ["Set-Location"] = "Path@0| LiteralPath+ PassThru!",
        ["Push-Location"] = "Path@0| LiteralPath PassThru!",
        ["Pop-Location"] = "PassThru!",
        ["Get-FileHash"] = "Path@0|+ Algorithm@1 LiteralPath+ InputStream",
        ["Select-String"] = "Pattern@0 Path@1+ InputObject| LiteralPath+ SimpleMatch! CaseSensitive! AllMatches! NotMatch! List! Quiet! Raw! Encoding",
        ["Compare-Object"] = "ReferenceObject@0 DifferenceObject@1| Property IncludeEqual! ExcludeDifferent! CaseSensitive! SyncWindow",
        ["ConvertTo-Csv"] = "InputObject@0| Delimiter@1 NoTypeInformation/NTI! UseCulture! UseQuotes/UQ NoHeader!",
        ["ConvertFrom-Csv"] = "InputObject@0| Delimiter@1 Header UseCulture!",
        ["Export-Csv"] = "InputObject| Path@0= Delimiter@1 LiteralPath= NoTypeInformation/NTI! Append! Force! NoClobber! Encoding UseCulture! UseQuotes/UQ NoHeader! WhatIf! Confirm!",
        ["Import-Csv"] = "Path@0|= Delimiter@1 LiteralPath= Header Encoding UseCulture!",
        ["Get-Command"] = "Name@0|= CommandType/Type",
        ["Invoke-Command"] = "ScriptBlock@0 ArgumentList/Args",
        ["Measure-Command"] = "Expression@0",
        ["Get-Process"] = "Name/ProcessName@0= Id/PID+ InputObject|+",
        ["Start-Process"] = "FilePath/PSPath/Path@0= ArgumentList/Args@1 WorkingDirectory NoNewWindow/nnw! PassThru! Wait! WindowStyle Verb WhatIf! Confirm!",
        ["Stop-Process"] = "Id@0+ Name/ProcessName+ InputObject|+ Force! PassThru! WhatIf! Confirm!",
        ["Wait-Process"] = "Name/ProcessName@0+ Id/PID= InputObject|+ Timeout/TimeoutSec@1",
        ["Get-Variable"] = "Name@0|= ValueOnly! Scope",
        ["Set-Variable"] = "Name@0+ Value@1| Scope Force! PassThru!",
        ["New-Variable"] = "Name@0+ Value@1| Scope Force! PassThru!",
        ["Clear-Variable"] = "Name@0+ Scope Force! PassThru!",
        ["Remove-Variable"] = "Name@0|+ Scope Force!",
        ["New-TimeSpan"] = "Start/LastWriteTime@0 End@1 Days Hours Minutes Seconds Milliseconds",
        ["Get-Random"] = "Maximum@0 Minimum Count InputObject| Shuffle!",
        ["New-Guid"] = "Empty!",
        ["Read-Host"] = "Prompt@0 AsSecureString! MaskInput!",
        ["Out-Host"] = "InputObject| Paging!",
        ["Out-Default"] = "InputObject|",
        ["Write-Progress"] = "Activity@0 Status@1 Id@2 PercentComplete SecondsRemaining CurrentOperation ParentId Completed! SourceId",
        ["ConvertFrom-Json"] = "InputObject@0| AsHashtable! Depth NoEnumerate!",
        ["ConvertTo-Json"] = "InputObject@0| Depth Compress! EnumsAsStrings! AsArray! EscapeHandling",
        ["Format-Table"] = "Property@0 InputObject| AutoSize! Wrap! HideTableHeaders! GroupBy",
        ["Format-List"] = "Property@0 InputObject|",
        ["Clear-Host"] = "",
        ["Set-StrictMode"] = "Version@0 Off!",
        // Not part of PowerShell, but so common in our scripts that it would otherwise stop them.
        ["Write-Color"] = "Text/T@0 Color/C/ForegroundColor/FGC@1 BackGroundColor/B/BGC@2 StartTab/Indent@3 LinesBefore@4 LinesAfter@5 StartSpaces@6 LogFile/L@7 DateTimeFormat/DateFormat/TimeFormat@8 LogTime/LogTimeStamp@9 LogRetry@10 Encoding@11 ShowTime! NoNewLine! HorizontalCenter! NoConsoleOutput/HideConsole!",
        ["Start-Sleep"] = "Seconds@0| Milliseconds",
        ["New-Object"] = "TypeName@0 ArgumentList/Args@1 Property",
        ["Invoke-WebRequest"] = "Uri@0 Body| Method CustomMethod/CM ContentType Headers OutFile InFile PassThru! TimeoutSec/ConnectionTimeoutSeconds UseBasicParsing! UserAgent Credential Authentication Token AllowUnencryptedAuthentication! SkipHttpErrorCheck! SkipCertificateCheck! WebSession SessionVariable/SV MaximumRedirection MaximumRetryCount RetryIntervalSec Proxy ProxyCredential ProxyUseDefaultCredentials! NoProxy! UseDefaultCredentials! DisableKeepAlive!",
        ["Invoke-RestMethod"] = "Uri@0 Body| Method CustomMethod/CM ContentType Headers OutFile InFile PassThru! TimeoutSec/ConnectionTimeoutSeconds UseBasicParsing! UserAgent Credential Authentication Token AllowUnencryptedAuthentication! SkipHttpErrorCheck! SkipCertificateCheck! WebSession SessionVariable/SV MaximumRedirection MaximumRetryCount RetryIntervalSec Proxy ProxyCredential ProxyUseDefaultCredentials! NoProxy! UseDefaultCredentials! DisableKeepAlive! StatusCodeVariable ResponseHeadersVariable/RHV",
        ["Test-Connection"] = "TargetName/ComputerName@0|= Count Quiet! TimeoutSeconds TcpPort",
        ["Select-Xml"] = "XPath@0 Path@1= Xml/Node| Content LiteralPath= Namespace",
        ["ConvertTo-SecureString"] = "String@0| SecureKey@1 AsPlainText! Force! Key",
        ["ConvertFrom-SecureString"] = "SecureString@0| SecureKey@1 AsPlainText! Key",
        ["Get-Credential"] = "Credential@0 UserName Message Title",
        ["Get-ItemProperty"] = "Path@0|+ Name@1 LiteralPath+",
        ["Get-ItemPropertyValue"] = "Path@0|= Name@1+ LiteralPath+",
        ["Set-ItemProperty"] = "Path@0|+ Name@1+ Value@2 Type/PropertyType LiteralPath+ Force! PassThru! WhatIf! Confirm!",
        ["New-ItemProperty"] = "Path@0|+ Name@1+ Value PropertyType/Type LiteralPath+ Force! WhatIf! Confirm!",
        ["Remove-ItemProperty"] = "Path@0|+ Name@1+ LiteralPath+ Force! WhatIf! Confirm!",
        ["Rename-ItemProperty"] = "Path@0|+ Name@1+ NewName@2+ LiteralPath+ Force! WhatIf! Confirm!",
        ["Clear-Content"] = "Path@0|+ LiteralPath+ Force! WhatIf! Confirm!",
        ["ConvertTo-Html"] = "Property@0 Head@1 Title@2 Body@3 InputObject| CssUri As PreContent PostContent Fragment!",
        ["Tee-Object"] = "FilePath@0+ InputObject| Variable LiteralPath+ Append! Encoding",
        ["Get-Unique"] = "InputObject| AsString! CaseInsensitive!",
        ["Compress-Archive"] = "Path@0|= DestinationPath@1= LiteralPath= CompressionLevel Update! Force! PassThru! WhatIf! Confirm!",
        ["Expand-Archive"] = "Path@0|= DestinationPath@1= LiteralPath= Force! PassThru! WhatIf! Confirm!",
        ["Invoke-Item"] = "Path@0|+ LiteralPath+ WhatIf! Confirm!",
        ["Get-PSDrive"] = "Name@0|= PSProvider",
        ["Get-Culture"] = "",
        ["Get-UICulture"] = "",
        ["Get-Host"] = "",
        ["Add-Member"] = "MemberType/Type@0 Name@1 Value@2 SecondValue@3 NotePropertyName NotePropertyValue NotePropertyMembers PassThru! Force! InputObject|",
        ["Get-CimInstance"] = "ClassName@0+ InputObject/CimInstance|+ Namespace Filter Property/SelectProperties Query+",
        ["Get-CimAssociatedInstance"] = "InputObject/CimInstance@0|+ Association@1 ResultClassName Namespace",
        ["Invoke-CimMethod"] = "ClassName/Class@0+ Arguments@1 MethodName/Name@2+ InputObject/CimInstance|+ Namespace Query+ WhatIf! Confirm!",
        ["Get-Service"] = "Name/ServiceName@0|= DisplayName+ InputObject= DependentServices/DS! RequiredServices/SDO/ServicesDependedOn! Include= Exclude=",
        ["Start-Service"] = "Name/ServiceName@0|+ DisplayName+ InputObject= PassThru! Include= Exclude= WhatIf! Confirm!",
        ["Stop-Service"] = "Name/ServiceName@0|+ DisplayName+ InputObject= Force! NoWait! PassThru! Include= Exclude= WhatIf! Confirm!",
        ["Restart-Service"] = "Name/ServiceName@0|+ DisplayName+ InputObject= Force! PassThru! Include= Exclude= WhatIf! Confirm!",
        ["Suspend-Service"] = "Name/ServiceName@0|+ DisplayName+ InputObject= PassThru! Include= Exclude= WhatIf! Confirm!",
        ["Resume-Service"] = "Name/ServiceName@0|+ DisplayName+ InputObject= PassThru! Include= Exclude= WhatIf! Confirm!",
        ["Set-Service"] = "Name/ServiceName/SN@0|+ InputObject+ DisplayName/DN= Description StartupType/StartMode/SM/ST/StartType Status Force! PassThru! WhatIf! Confirm!",
        ["New-Service"] = "Name/ServiceName@0+ BinaryPathName/Path@1 DisplayName= Description StartupType DependsOn WhatIf! Confirm!",
        ["Import-PowerShellDataFile"] = "Path@0= LiteralPath/PSPath/LP= SkipLimitCheck!",
        ["ConvertFrom-StringData"] = "StringData@0|+ Delimiter@1",
        ["Join-String"] = "Property@0 Separator@1 InputObject| OutputPrefix/op OutputSuffix/os SingleQuote! DoubleQuote! FormatString",
        ["Get-TimeZone"] = "Name@0| Id ListAvailable!",
        ["New-TemporaryFile"] = "WhatIf! Confirm!",
        ["Get-HotFix"] = "Id/HFID@0 Description",
        ["Remove-Service"] = "Name/ServiceName/SN@0|+ InputObject WhatIf! Confirm!",
    });

    /// <summary>PowerShell has these commands only on Windows.</summary>
    private static System.Collections.Generic.Dictionary<string, string> Here(System.Collections.Generic.Dictionary<string, string> all)
    {
        if (System.IO.Path.DirectorySeparatorChar != '\\') foreach (var name in new System.Collections.Generic.List<string>(all.Keys)) if (name.EndsWith("-Service") || name.Contains("-Cim") || name == "Get-HotFix") all.Remove(name);
        return all;
    }

    /// <summary>The module of PowerShell that a command comes from.</summary>
    internal static string ModuleOf(string name) => name switch
    {
        "Where-Object" or "ForEach-Object" or "Out-Null" or "Out-Host" or "Out-Default" or "Get-Command" or "Invoke-Command" or "Set-StrictMode" => "Microsoft.PowerShell.Core",
        "Compress-Archive" or "Expand-Archive" => "Microsoft.PowerShell.Archive",
        "ConvertTo-SecureString" or "ConvertFrom-SecureString" or "Get-Credential" => "Microsoft.PowerShell.Security",
        _ when name.Contains("-Cim") => "CimCmdlets",
        _ when name.EndsWith("-Service") || name.EndsWith("-Item") || name.EndsWith("-ItemProperty") || name.EndsWith("-ItemPropertyValue") || name.EndsWith("-Location") || name.EndsWith("-Process") || name.EndsWith("-Path") || name is "Get-ChildItem" or "Get-HotFix" or "Get-TimeZone" or "Clear-Content" or "Test-Connection" or "Get-PSDrive" or "Get-Content" or "Set-Content" or "Add-Content" => "Microsoft.PowerShell.Management",
        _ => "Microsoft.PowerShell.Utility"
    };

    internal static readonly System.Collections.Generic.Dictionary<string, string> Aliases = Known();

    /// <summary>On other systems than Windows, PowerShell leaves these names to the system's own programs.</summary>
    private static System.Collections.Generic.Dictionary<string, string> Known()
    {
        var result = Everywhere;
        if (System.IO.Path.DirectorySeparatorChar != '\\') foreach (var name in "ac cat clear compare cp diff kill ls mv ps rm rmdir sc sleep sort start tee write gsv sasv spsv gcim icim gcai".Split(' ')) result.Remove(name);
        return result;
    }

    private static System.Collections.Generic.Dictionary<string, string> Everywhere => new(System.StringComparer.OrdinalIgnoreCase)
    {
        ["?"] = "Where-Object", ["where"] = "Where-Object", ["%"] = "ForEach-Object", ["foreach"] = "ForEach-Object",
        ["select"] = "Select-Object", ["sort"] = "Sort-Object", ["group"] = "Group-Object", ["measure"] = "Measure-Object",
        ["echo"] = "Write-Output", ["write"] = "Write-Output", ["gc"] = "Get-Content", ["cat"] = "Get-Content", ["type"] = "Get-Content", ["sleep"] = "Start-Sleep",
        ["iwr"] = "Invoke-WebRequest", ["irm"] = "Invoke-RestMethod", ["gp"] = "Get-ItemProperty", ["gpv"] = "Get-ItemPropertyValue", ["sp"] = "Set-ItemProperty", ["rp"] = "Remove-ItemProperty", ["rnp"] = "Rename-ItemProperty",
        ["gdr"] = "Get-PSDrive", ["tee"] = "Tee-Object", ["gu"] = "Get-Unique", ["ii"] = "Invoke-Item", ["clc"] = "Clear-Content", ["sc"] = "Set-Content", ["ac"] = "Add-Content",
        ["cls"] = "Clear-Host", ["clear"] = "Clear-Host", ["Write-Colour"] = "Write-Color",
        ["ls"] = "Get-ChildItem", ["dir"] = "Get-ChildItem", ["gci"] = "Get-ChildItem", ["gi"] = "Get-Item", ["ni"] = "New-Item",
        ["ft"] = "Format-Table", ["fl"] = "Format-List", ["rvpa"] = "Resolve-Path", ["pwd"] = "Get-Location", ["gl"] = "Get-Location",
        ["cd"] = "Set-Location", ["chdir"] = "Set-Location", ["sl"] = "Set-Location", ["pushd"] = "Push-Location", ["popd"] = "Pop-Location", ["sls"] = "Select-String",
        ["compare"] = "Compare-Object", ["diff"] = "Compare-Object", ["epcsv"] = "Export-Csv", ["ipcsv"] = "Import-Csv", ["gcm"] = "Get-Command", ["icm"] = "Invoke-Command", ["oh"] = "Out-Host",
        ["gsv"] = "Get-Service", ["sasv"] = "Start-Service", ["spsv"] = "Stop-Service", ["gcim"] = "Get-CimInstance", ["icim"] = "Invoke-CimMethod", ["gcai"] = "Get-CimAssociatedInstance",
        ["gps"] = "Get-Process", ["ps"] = "Get-Process", ["saps"] = "Start-Process", ["start"] = "Start-Process", ["kill"] = "Stop-Process", ["spps"] = "Stop-Process",
        ["gv"] = "Get-Variable", ["set"] = "Set-Variable", ["sv"] = "Set-Variable", ["nv"] = "New-Variable", ["clv"] = "Clear-Variable", ["rv"] = "Remove-Variable",
        ["del"] = "Remove-Item", ["erase"] = "Remove-Item", ["rd"] = "Remove-Item", ["ri"] = "Remove-Item", ["rm"] = "Remove-Item", ["rmdir"] = "Remove-Item",
        ["copy"] = "Copy-Item", ["cp"] = "Copy-Item", ["cpi"] = "Copy-Item", ["move"] = "Move-Item", ["mv"] = "Move-Item", ["mi"] = "Move-Item", ["ren"] = "Rename-Item", ["rni"] = "Rename-Item",
    };
}
