using System.Diagnostics;
using PowerForge;
using Xunit;

namespace PowerForge.Tests;

/// <summary>Scripts compiled against the dynamic runtime, compared with PowerShell itself.</summary>
public sealed partial class PowerShellDynamicCompilationTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("powerforge-dynamic-").FullName;
    private string? _input;
    private string? _extract;
    private string _errors = "";

    [Theory]
    [InlineData("Language")]
    [InlineData("Functions")]
    [InlineData("Errors")]
    [InlineData("Objects")]
    [InlineData("Json")]
    [InlineData("Formatting")]
    [InlineData("Files")]
    [InlineData("Strict")]
    [InlineData("Cmdlets")]
    [InlineData("Programs")]
    [InlineData("Modules")]
    [InlineData("Binding")]
    [InlineData("Parameters")]
    [InlineData("Pipelines")]
    [InlineData("Values")]
    [InlineData("Activation")]
    [InlineData("Redirection")]
    [InlineData("Classes")]
    [InlineData("Scripts")]
    [InlineData("System")]
    [InlineData("Tables")]
    [InlineData("Scopes")]
    [InlineData("Flow")]
    [InlineData("Documents")]
    [InlineData("Windows")]
    [InlineData("Management")]
    [InlineData("Status")]
    [InlineData("Assignments")]
    [InlineData("Details")]
    [InlineData("Rules")]
    [InlineData("Selections")]
    [InlineData("Operands")]
    [InlineData("Dictionaries")]
    [InlineData("Arguments")]
    [InlineData("Bounds")]
    [InlineData("Projections")]
    [InlineData("Inputs")]
    [InlineData("Safeguards")]
    [InlineData("Encodings")]
    [InlineData("Masks")]
    [InlineData("Groups")]
    [InlineData("Rethrows")]
    [InlineData("Defaults")]
    [InlineData("Singles")]
    [InlineData("Methods")]
    [InlineData("Invokes")]
    [InlineData("Collected")]
    [InlineData("Exits")]
    [InlineData("Previews")]
    [InlineData("Members")]
    [InlineData("Data")]
    [InlineData("Leaving")]
    [InlineData("Presets")]
    [InlineData("Corners")]
    [InlineData("Targets")]
    [InlineData("Rivals")]
    [InlineData("Creation")]
    [InlineData("Piped")]
    [InlineData("Patterns")]
    [InlineData("Callers")]
    [InlineData("Order")]
    public async Task CompiledScriptWritesWhatPowerShellWrites(string name)
    {
        // These use Windows programs, or file errors and listings that are specific to each system.
        if (name is "Files" or "Programs" or "Redirection" or "Windows" or "Management" && !OperatingSystem.IsWindows()) return;
        await AssertWritesWhatPowerShellWrites(Path.Combine(AppContext.BaseDirectory, "Fixtures", "PowerShellCompilationDynamic", name + ".ps1"));
    }

    /// <summary>Some languages keep words together when a long text continues on the next line.</summary>
    [Fact]
    public Task CompiledScriptWritesWhatPowerShellWritesInEachLanguage() => AssertWritesWhatPowerShellWrites(Write("""
        foreach ($culture in 'en-US', 'pl-PL', 'de-DE') {
            [cultureinfo]::CurrentCulture = $culture
            foreach ($text in 'one two three four, five-six sevenseven', "short`nlines", ('x' * 30 + ' end'), ('soft' + [char]0xAD + 'hyphen and fixed' + [char]0xA0 + 'space'), "`n") {
                foreach ($width in 14, 21, 40) {
                    $row = [pscustomobject]@{ N = 1; Text = $text; Z = 'e' }
                    ($row | Format-Table -Wrap | Out-String -Width $width).Replace(' ', '.').Replace([string][char]0xAD, '~').Replace([string][char]0xA0, '_')
                    ($row | Format-List | Out-String -Width $width).Replace([string][char]0xAD, '~').Replace([string][char]0xA0, '_')
                }
            }
        }
        """));

    /// <summary>Write-Host does not wait, so its place shows when the output before it appeared.</summary>
    [Fact]
    public Task CompiledScriptShowsATableWhileItRuns() => AssertWritesWhatPowerShellWrites(Write("""
        function Step($name) { Write-Host "-- $name"; Start-Sleep -Milliseconds 600 }
        $culture = [cultureinfo]::CurrentCulture
        [cultureinfo]::CurrentCulture = 'de-DE'
        [pscustomobject]@{ Size = 1.5; Name = 'one'; Note = 'x' }
        [cultureinfo]::CurrentCulture = $culture
        Step 'held back'
        [pscustomobject]@{ Size = 12345; Name = 'sets the width'; Note = 'xy' }
        Step 'shown'
        'text between the rows'
        Step 'text'
        Write-Warning 'careful' 3>&1
        [pscustomobject]@{ Size = 123456789; Name = 'too long for its column'; Note = 'longer' }
        [pscustomobject]@{ Name = 2; Other = 3 }
        [pscustomobject]@{ A = 1; B = 2; C = 3; D = 4; E = 5 }
        Step 'rows'
        [pscustomobject]@{ Last = 1 } | Format-Table
        [pscustomobject]@{ Next = 1 }
        Step 'next'
        'the text shows the table'
        [pscustomobject]@{ Last = 1 } | Format-Table
        [pscustomobject]@{ A = 1; B = 'x' }
        Step 'narrow'
        'one character for each column'
        [pscustomobject]@{ A = 23; B = 'yz' }
        Step 'done'
        """));

    [Fact]
    public Task MessagesThatStopACommandAreStillShown() => AssertWritesWhatPowerShellWrites(Write("""
        class Loud { [string] ToString() { Write-Warning 'from the value' -WarningAction Stop; return 'text' } }
        function Advanced { [CmdletBinding()] param() $PSCmdlet.WriteWarning('from the function'); 'not reached' }
        try { Write-Warning 'warning' -WarningAction Stop } catch { "caught: $_" }
        try { Write-Warning 'redirected' -WarningAction Stop 3>&1 } catch { "caught: $_" }
        try { Write-Information 'information' -InformationAction Stop } catch { "caught: $_" }
        try { Advanced -WarningAction Stop } catch { "caught: $_" }
        try { $VerbosePreference = 'Stop'; Write-Verbose 'verbose' } catch { "caught: $_" }
        try { $DebugPreference = 'Stop'; Write-Debug 'debug' } catch { "caught: $_" }
        [pscustomobject]@{ Name = 'one'; Value = [Loud]::new() }
        """));

    [Fact]
    public Task CompiledScriptShowsNothingForAValueWithoutText() => AssertWritesWhatPowerShellWrites(Write("""
        class Silent { [string] ToString() { throw 'no text' } }
        $silent = [Silent]::new()
        @{ key = $silent }
        class Method { [string] ToString() { return 'x'.Substring(5) } }
        class Conversion { [string] ToString() { return [int]'not supported in a compiled script' } }
        class Nothing { [string] ToString() { $nothing = $null; return $nothing.Trim() } }
        [pscustomobject]@{ Name = 'listed'; Value = $silent; Many = @($silent, 2) } | Format-List
        [pscustomobject]@{ Method = [Method]::new(); Conversion = [Conversion]::new(); Nothing = [Nothing]::new(); Id = 1 } | Format-Table
        try { [pscustomobject]@{ Name = 'first'; Value = $silent } } catch { "caught: $_" }
        'text after the first row'
        [pscustomobject]@{ Name = 'second'; Value = 2 }
        class Loud { [string] ToString() { Write-Warning 'from the value'; return 'text' } }
        $file = [IO.Path]::GetTempFileName()
        & { Write-Warning 'from the command'; [pscustomobject]@{ Name = 'first'; Value = [Loud]::new() }; [pscustomobject]@{ Name = 'second'; Value = [Loud]::new() } } *> $file
        Get-Content $file
        Remove-Item $file
        """));

    [Fact]
    public async Task OutputContinuesAfterTheFirstRowOfATableFails()
    {
        // PowerShell can show this one, so there is nothing to compare with.
        var result = Run(await Build(Write("""
            class Unsupported { [string] ToString() { return Get-Date -UFormat '%Q' } }
            class Nested { [string] ToString() { return [timespan]::FromSeconds(1) | Format-Table | Out-String } }
            function Take([string]$Text) { $Text }
            class Argument { [string] ToString() { return Take ([Unsupported]::new()) } }
            class Wildcard { [string] ToString() { return Get-Item '.' | Format-Table -Property * | Out-String } }
            try { [pscustomobject]@{ Name = 'lost'; Value = [Unsupported]::new() } } catch { "caught: $_" }
            try { [pscustomobject]@{ Name = 'lost'; Value = [Nested]::new() } } catch { "caught: $_" }
            try { [pscustomobject]@{ Name = 'lost'; Value = [Argument]::new() } } catch { "caught: $_" }
            try { [pscustomobject]@{ Name = 'lost'; Value = [Wildcard]::new() } } catch { "caught: $_" }
            'text'
            [pscustomobject]@{ Name = 'kept' }
            """)));

        Assert.Equal(0, result.Item1);
        Assert.Matches(@"^(caught: [^\n]*not supported[^\n]*\n){3}caught: Name the properties[^\n]*\ntext\n\nName\n----\nkept$", result.Item2.ReplaceLineEndings("\n").Trim());
    }

    private async Task AssertWritesWhatPowerShellWrites(string script)
    {
        var expected = Run(Environment.GetEnvironmentVariable("POWERFORGE_PWSH76_PATH") ?? "pwsh", "-NoProfile", "-NonInteractive", "-File", script);
        var reported = Errors().Where(static item => !item.Contains("CursorPosition", StringComparison.Ordinal)).ToArray();
        var actual = Run(await Build(script));

        // Comparing the text by itself shows where it differs.
        Assert.Equal(expected.Item2, actual.Item2);
        Assert.Equal(expected.Item1, actual.Item1);
        // PowerShell shows the place as well, and breaks long messages into lines.
        Assert.Collection(Errors(), reported.Select(text => (Action<string>)(error => Assert.Contains(error, text))).ToArray());

        string[] Errors() => System.Text.RegularExpressions.Regex.Split(_errors, @"(?m)^[\w-]+: ").Skip(1).Select(static text => System.Text.RegularExpressions.Regex.Replace(text, @"[\s|]", "")).ToArray();
    }

    [Fact]
    public async Task ScriptParametersBindFromTheCommandLineAndExitSetsTheCode()
    {
        var script = Write("param([Parameter(Mandatory)][string]$Name, [int]$Count = 1, [string]$End = $(if ($Count -gt 1) { '!' } else { '.' }), [switch]$Loud)\n1..$Count | ForEach-Object { \"$Name $_ $Loud$End\" }; exit 7");
        // A chosen working folder can hold the files of an earlier build.
        File.WriteAllText(Path.Combine(Directory.CreateDirectory(Path.Combine(_root, "work")).FullName, "Earlier.cs"), "not C#");
        var program = await Build(script);

        Assert.Equal((7, "-Ada 1 False."), Run(program, "-Name", "-Ada"));
        Assert.Equal((7, "Ada 1 True!\nAda 2 True!"), Run(program, "-Name", "Ada", "--Count=2", "-Loud"));
        // Text stays as it was written, also when it reads like a switch.
        Assert.Equal((7, "true 1 Falsefalse"), Run(program, "--Name=true", "--End=false", "--Loud=false"));
        Assert.Equal((1, ""), Run(program, "-Name", "Ada", "-Unknown", "1"));
    }

    [Fact]
    public async Task ReadHostReadsTheInputOfTheProgram()
    {
        var program = await Build(Write("$name = Read-Host 'Name'; \"Hello $name\"; $null -eq (Read-Host)"));
        _input = "Ada\n";

        Assert.Equal((0, "Ada\nHello Ada\nTrue"), Run(program));
    }

    [Fact]
    public async Task PasswordsAreReadFromTheInputOfTheProgram()
    {
        var program = await Build(Write("$secret = Read-Host 'Password' -AsSecureString; ConvertFrom-SecureString $secret -AsPlainText; (Get-Credential -UserName ann -Message 'Sign in').GetNetworkCredential().Password"));
        _input = "one two\nthree\n";

        var (code, output) = Run(program);

        Assert.Equal(0, code);
        // The prompt appears, and the password only where the script writes it.
        Assert.StartsWith("Password: one two\n", output);
        Assert.EndsWith("Password for user ann: \nthree", output);
    }

    [Fact]
    public async Task WebRequestsReturnWhatPowerShellReturns()
    {
        var busy = false;
        using var server = new System.Net.HttpListener();
        var port = FreePort();
        server.Prefixes.Add($"http://localhost:{port}/");
        server.Start();
        var serving = Task.Run(async () =>
        {
            try { while (true) Answer(await server.GetContextAsync()); }
            catch (Exception error) when (error is System.Net.HttpListenerException or ObjectDisposedException) { }
        });
        var script = Write("""
            param($Address)
            $r = Invoke-WebRequest "$Address/html" -UseBasicParsing
            "$($r.StatusCode) $($r.StatusDescription) $($r.Headers['X-Test']) $($r.Links[0].href) $($r.Content)"
            $j = Invoke-RestMethod "$Address/json"; "$($j.a) $($j.b -join ',') $((Invoke-RestMethod "$Address/xml").r.v)"
            Invoke-RestMethod "$Address/echo" -Method Post -Body @{ a = '1 &' }
            Invoke-RestMethod "$Address/echo" -Body @{ q = 'x y' }
            Invoke-RestMethod "$Address/echo" -Method Put -Body '{"x":1}' -ContentType 'application/json' -Headers @{ Authorization = 'Bearer z' }
            try { Invoke-RestMethod "$Address/missing" } catch { "$_|$($_.Exception.Message)|$([int]$_.Exception.Response.StatusCode)|$($_.ErrorDetails.Message)" }
            (Invoke-WebRequest "$Address/missing" -SkipHttpErrorCheck).StatusCode
            $c = [pscredential]::new('ann', (ConvertTo-SecureString 'pw' -AsPlainText -Force))
            try { Invoke-RestMethod "$Address/echo" -Authentication Basic -Credential $c } catch { "$_" }
            Invoke-RestMethod "$Address/echo" -Authentication Basic -Credential $c -AllowUnencryptedAuthentication
            $file = Join-Path $PSScriptRoot 'got.txt'; Invoke-WebRequest "$Address/json" -OutFile $file; Get-Content $file; Remove-Item $file
            $there = New-Item (Join-Path $PSScriptRoot 'downloads') -ItemType Directory; (Invoke-RestMethod "$Address/json" -OutFile $there -PassThru).a; (Get-ChildItem $there).Name; Remove-Item $there -Recurse
            $null -eq (Invoke-RestMethod "$Address/null")
            Invoke-RestMethod "$Address/cookie" -SessionVariable s; Invoke-RestMethod "$Address/cookie" -WebSession $s
            Invoke-RestMethod "$Address/echo" -Authentication Basic -Credential $c -AllowUnencryptedAuthentication -SessionVariable saved; Invoke-RestMethod "$Address/echo" -WebSession $saved
            Invoke-RestMethod "$Address/echo" -Method Post -Body '{}' -ContentType 'application/json' -Headers @{ 'Content-Type' = 'text/plain' }
            $latin = @{ 'content-type' = 'text/plain; charset=iso-8859-1' }; $word = "caf$([char]0xE9)"
            Invoke-RestMethod "$Address/bytes" -Method Post -Body $word -Headers $latin; Invoke-RestMethod "$Address/bytes" -Method Put -Body $word -Headers $latin
            (Invoke-WebRequest "$Address/bytes" -Method Post -Body @{ a = $word } -Headers $latin).Content; Invoke-RestMethod "$Address/bytes" -Method Post -Body $word
            Invoke-RestMethod "$Address/bytes" -Method Post -Body $word -Headers $latin -ContentType 'text/plain; charset=utf-8'
            Invoke-RestMethod "$Address/bytes" -Headers $latin -SessionVariable kept; Invoke-RestMethod "$Address/bytes" -Method Post -Body $word -WebSession $kept
            Invoke-RestMethod "$Address/bytes" -Method Post -Body $word -WebSession $kept -Headers @{ 'Content-Type' = 'text/plain; charset=utf-16' }
            $watch = [Diagnostics.Stopwatch]::StartNew(); Invoke-RestMethod "$Address/busy" -MaximumRetryCount 1 -RetryIntervalSec 20; $watch.Elapsed.TotalSeconds -lt 15
            """);

        var expected = Run(Environment.GetEnvironmentVariable("POWERFORGE_PWSH76_PATH") ?? "pwsh", "-NoProfile", "-NonInteractive", "-Command", $"$ProgressPreference = 'SilentlyContinue'; & '{script.Replace("'", "''")}' http://localhost:{port}");
        var actual = Run(await Build(script), $"http://localhost:{port}");
        server.Stop();
        await serving;

        Assert.Equal(expected, actual);

        static byte[] Bytes(Stream input)
        {
            using var copy = new MemoryStream();
            input.CopyTo(copy);
            return copy.ToArray();
        }

        static int FreePort()
        {
            using var probe = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
            probe.Start();
            return ((System.Net.IPEndPoint)probe.LocalEndpoint).Port;
        }

        void Answer(System.Net.HttpListenerContext context)
        {
            var (request, response) = (context.Request, context.Response);
            using var reader = new StreamReader(request.InputStream);
            var (status, type, text) = request.Url!.AbsolutePath switch
            {
                "/html" => (200, "text/html; charset=utf-8", "<html><a href=\"next\">N</a></html>"),
                "/json" => (200, "application/json", "{\"a\":1,\"b\":[\"x\",\"y\"]}"),
                "/null" => (200, "application/json", "null"),
                "/xml" => (200, "application/xml", "<r><v>5</v></r>"),
                "/echo" => (200, "text/plain", $"{request.HttpMethod} {request.Url.Query} {request.ContentType} {request.Headers["Authorization"]} {reader.ReadToEnd()}"),
                "/bytes" => (200, "text/plain", request.ContentType + " " + string.Join(' ', Bytes(request.InputStream))),
                "/cookie" => (200, "text/plain", $"cookie {request.Cookies["k"]?.Value}"),
                "/busy" => ((busy = !busy) ? 429 : 200, "text/plain", "ready"),
                _ => (404, "text/plain", "not here")
            };
            (response.StatusCode, response.ContentType) = (status, type);
            response.Headers["X-Test"] = "yes";
            if (status == 429) response.Headers["Retry-After"] = "1";
            if (request.Url.AbsolutePath == "/cookie") response.Headers["Set-Cookie"] = "k=v";
            var bytes = System.Text.Encoding.UTF8.GetBytes(text);
            response.ContentLength64 = bytes.Length;
            response.OutputStream.Write(bytes);
            response.Close();
        }
    }

    [Theory]
    [InlineData("Remove-Item keep/a.txt -Confirm")]
    [InlineData("Remove-Item keep")]
    [InlineData("Compress-Archive keep keep/a.txt -Force -WhatIf")]
    [InlineData("function Clear-It { [CmdletBinding(SupportsShouldProcess)] param() 'gone' > keep/a.txt }; Clear-It -Confirm")]
    [InlineData("function Clear-It { [CmdletBinding(SupportsShouldProcess)] param() Remove-Item keep -Recurse }; Clear-It -Confirm")]
    [InlineData("function Clear-It { [CmdletBinding(SupportsShouldProcess, ConfirmImpact = 'High')] param() if ($PSCmdlet.ShouldProcess('x')) { Remove-Item keep -Recurse } }; Clear-It")]
    [InlineData("Remove-Item linked -Recurse -Force; throw 'links are removed, not followed'")]
    public async Task FileChangeThatCannotBePreviewedOrConfirmedLeavesFilesAlone(string command)
    {
        var folder = Directory.CreateDirectory(Path.Combine(_root, "files")).FullName;
        Directory.CreateDirectory(Path.Combine(folder, "keep"));
        Directory.CreateDirectory(Path.Combine(folder, "linked"));
        var kept = Path.Combine(folder, "keep", "a.txt");
        File.WriteAllText(kept, "original");
        var link = Path.Combine(folder, "linked", "link");
        // A junction needs no special rights on Windows.
        if (OperatingSystem.IsWindows()) Run("cmd", "/c", "mklink", "/J", link, Path.Combine(folder, "keep"));
        else Directory.CreateSymbolicLink(link, Path.Combine(folder, "keep"));
        Assert.True(Directory.Exists(link));

        var program = await Build(Write("param([string]$Folder)\n$ErrorActionPreference = 'Stop'\ntry { " + command.Replace("keep", "\"$Folder/keep\"").Replace("\"/a.txt", "/a.txt\"").Replace("moved", "\"$Folder/moved\"").Replace("-Item linked", "-Item \"$Folder/linked\"") + " } catch { if (\"$_\" -match 'is not supported in a compiled script|has children|does not ask|not followed') { exit 5 }; \"$_\" }"));

        Assert.Equal((5, ""), Run(program, "-Folder", folder));
        Assert.Equal("original", File.ReadAllText(kept));
        Assert.Equal(!command.Contains("linked"), Directory.Exists(link));
        // The recursive cleanup of the test folder can't remove a junction.
        if (Directory.Exists(link)) Directory.Delete(link);
    }

    [Theory]
    [InlineData("Import-Module No.Such.Module", "Import-Module")]
    [InlineData("param($Module)\nImport-Module $Module", "Import-Module")]
    [InlineData("'a' | Where-Object { Get-WinEvent }", "Get-WinEvent")]
    [InlineData("Invoke-SomethingUnknown", "Invoke-SomethingUnknown")]
    [InlineData("somecommand -a", "somecommand")]
    [InlineData("./other.ps1", "./other.ps1")]
    [InlineData("param($Name)\n& \"$PSScriptRoot/$Name.ps1\"", "running another script")]
    [InlineData("class Item { $Value }\nfunction Use { [Item]::new() }\n[Management.Automation.Runspaces.Runspace]", "[Management.Automation.Runspaces.Runspace]")]
    [InlineData("Get-Date | ForEach-Object 'Y*'", "Y*")]
    [InlineData("Get-Date | Where-Object '[Y]ear' -gt 1", "[Y]ear")]
    [InlineData("1 | Select-Object -Wait", "Select-Object -Wait")]
    [InlineData("function sort { 'mine' }; sort", "sort")]
    [InlineData("function Get-It { trap { return 1 } 2 }; Get-It", "return inside trap")]
    [InlineData("[adsi]''", "[adsi]")]
    [InlineData("[System.Management.Automation.Runspaces.Runspace]", "[System.Management.Automation.Runspaces.Runspace]")]
    [InlineData(". ./other.ps1", "dot-sourcing")]
    [InlineData("foreach ($i in 1) { $foreach }", "$foreach")]
    [InlineData("$a = 1; git log $a,2", "list as a program's argument")]
    [InlineData("1 | Where-Object { trap { continue } $_ }", "trap")]
    [InlineData("#Requires -PSEdition Desktop\n1", "#Requires")]
    [InlineData("#Requires -Version 99.0\n1", "#Requires")]
    [InlineData("param($Code)\nAdd-Type -TypeDefinition $Code", "Add-Type")]
    [InlineData("Add-Type 'public class A { public System.Windows.Forms.Form B; }'", "Add-Type")]
    [InlineData("$name = 'x'; foreach ($i in 1) { break $name }", "computed loop label")]
    [InlineData("Get-Command", "Get-Command without a name")]
    [InlineData("Get-PSDrive", "Get-PSDrive without a name")]
    [InlineData("Compare-Object 1 2 -PassThru", "Compare-Object -PassThru")]
    [InlineData("function private:Get-It { 1 }; Get-It", "function private:")]
    [InlineData("class A { $B = 1 }\nclass C : A { $D = $this.B }\n[C]::new()", "initial value that uses $this")]
    [InlineData("$allowed = 'Get-Date'; data -SupportedCommand $allowed { Get-Item . }", "data section with a computed list of commands")]
    public void UnsupportedConstructStopsCompilation(string script, string expected)
    {
        var compilation = PowerShellDynamicCompiler.Compile(script, "script.ps1");

        Assert.Equal(expected, Assert.Single(compilation.Blockers).Name);
    }

    [Theory]
    [InlineData("function Get-Thing { Get-WinEvent }", "Get-Thing", "Get-WinEvent")]
    [InlineData("function Get-Thing { Get-Inner }\nfunction Get-Inner { Get-WinEvent }", "Get-Thing", "Get-WinEvent")]
    [InlineData("function Get-Thing { Get-Content $PSScriptRoot/data.txt }", "Get-Thing", "$PSScriptRoot in a module")]
    [InlineData("function Get-Thing { 1 }\nfunction Get-Other { 2 }\nExport-ModuleMember -Function Get-Other", "Get-Thing", "Get-Thing")]
    [InlineData("function Get-Thing { 1 }\n$shared = 1\nExport-ModuleMember -Function Get-Thing -Variable shared", "Get-Thing", "Import-Module")]
    [InlineData("function Get-Thing { 1 }\n. (Get-Something)", "Get-Thing", "dot-sourcing")]
    [InlineData("function Get-Thing { Get-WinEvent }", "1", null)]
    [InlineData("function Get-Thing { Get-WinEvent }", "Set-Alias Mine Get-Thing; Mine", "Get-WinEvent")]
    [InlineData("Set-Alias Get-Thing Get-Inner; Set-Alias Get-Inner Get-Date", "Get-Thing", null)]
    [InlineData("Set-Alias Get-Thing Get-WinEvent", "Get-Thing", "Get-Thing")]
    [InlineData("function Get-Thing { 1 }\nif ($env:LOAD) { . $PSScriptRoot/script.ps1 }", "Get-Thing", "dot-sourcing")]
    public void OnlyReachableModuleCodeStopsCompilation(string module, string call, string? expected)
    {
        File.WriteAllText(Path.Combine(_root, "Sample.psm1"), module);
        var script = Write("Import-Module $PSScriptRoot/Sample.psm1\n" + call);

        var compilation = PowerShellDynamicCompiler.Compile(File.ReadAllText(script), script);

        Assert.Equal(expected, compilation.Blockers.SingleOrDefault()?.Name);
    }

    [Fact]
    public async Task WriteColorWritesWhatTheModuleWrites()
    {
        var log = Path.Combine(_root, "log.txt");
        var program = await Build(Write("param([string]$Log)\nImport-Module PSWriteColor\nWrite-Color 'a ', 'b' -Color Red, Green -StartSpaces 2 -LinesBefore 1 -LogFile $Log -LogTime $false\nWrite-Color -Text 'c' -C Yellow -NoNewLine\nWrite-Color 'd'"));

        Assert.Equal((0, "  a b\ncd"), Run(program, "-Log", log));
        Assert.Equal("a b" + Environment.NewLine, File.ReadAllText(log, System.Text.Encoding.Unicode));
    }

    [Fact]
    public async Task ScriptWithABinaryModuleRunsInThePowerShellPackagedWithIt()
    {
        var pwsh = Environment.GetEnvironmentVariable("POWERFORGE_PWSH76_PATH") ?? "pwsh";
        var module = Directory.CreateDirectory(Path.Combine(_root, "Modules", "Sample")).FullName;
        const string code = "using System.Management.Automation; [Cmdlet(\"Get\", \"Sample\")] public class GetSample : PSCmdlet { [Parameter(ValueFromPipeline = true)] public int Value { get; set; } protected override void ProcessRecord() { WriteObject(Value * 2); } }";
        Assert.Equal(0, Run(pwsh, "-NoProfile", "-Command", $"Add-Type -TypeDefinition '{code}' -OutputAssembly '{Path.Combine(module, "Sample.dll").Replace("'", "''")}'").ExitCode);
        File.WriteAllText(Path.Combine(module, "Sample.psd1"), "@{ RootModule = 'Sample.dll'; ModuleVersion = '1.2.3'; CmdletsToExport = 'Get-Sample' }");
        var script = Write("""
            param([Parameter(Mandatory)][ValidateSet('ok', 'throw', 'exit', 'inner')][string] $Do, [int] $Count = 1)
            Import-Module "$PSScriptRoot/Modules/Sample/Sample.psd1" -ErrorAction Stop
            $script:seen = 1..$Count | Get-Sample
            function Show { "$script:seen $((Get-Module Sample).Version) $(Split-Path -Leaf $PSCommandPath)" }
            Show
            Split-Path -Leaf $MyInvocation.MyCommand.Path
            [pscustomobject]@{ Name = 'a'; Date = [datetime]'2024-02-03' } | Format-Table
            switch ($Do) { 'throw' { throw 'bad' } 'exit' { exit 9 } 'inner' { & { param([int] $Number) } -Number x } }
            'end'
            """);
        string[][] calls = { new[] { "-Do", "ok", "-Count", "3" }, new[] { "-Do", "throw" }, new[] { "-Do", "exit" }, new[] { "-Do", "inner" }, new[] { "-Do", "none" }, new[] { "-Do", "ok", "-Unknown", "1" } };
        var expected = calls.Select(call => Run(pwsh, new[] { "-NoProfile", "-NonInteractive", "-File", script }.Concat(call).ToArray())).ToArray();

        var text = File.ReadAllText(script);
        Assert.Contains(PowerShellDynamicCompiler.Compile(text, script).Blockers, static blocker => blocker.NeedsPowerShell);
        var hosted = PowerShellDynamicCompiler.Host(text, script);
        Assert.Empty(hosted.Blockers);
        var program = await PowerShellDynamicExecutableBuilder.BuildAsync(hosted, new(script, Path.Combine(_root, "out")), Path.Combine(_root, "work"));
        Directory.Delete(Path.Combine(_root, "Modules"), recursive: true);
        // Keep the extracted files in the test's own folder.
        _extract = Path.Combine(_root, "extracted");

        Assert.Equal(expected, calls.Select(call => Run(program, call)).ToArray());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ScriptFilesThatDifferOnlyInCaseStayApartWhereTheDiskKeepsThemApart(bool packaged)
    {
        var script = Write("& $PSScriptRoot/part.ps1; & $PSScriptRoot/PART.ps1; & $PSScriptRoot/part.ps1");
        var folder = Path.GetDirectoryName(script)!;
        File.WriteAllText(Path.Combine(folder, "part.ps1"), "'lower'");
        var apart = !File.Exists(Path.Combine(folder, "PART.ps1"));
        if (apart) File.WriteAllText(Path.Combine(folder, "PART.ps1"), "'upper'");
        var expected = apart ? new[] { "lower", "upper", "lower" } : new[] { "lower", "lower", "lower" };

        PowerShellDynamicBuildOptions options = new(script, Path.Combine(_root, "out"));
        string program;
        if (packaged)
        {
            var hosted = PowerShellDynamicCompiler.Host(File.ReadAllText(script), script);
            Assert.Equal(apart ? 2 : 1, hosted.Files.Count);
            program = await PowerShellDynamicExecutableBuilder.BuildAsync(hosted, options, Path.Combine(_root, "work"));
        }
        else program = await PowerShellDynamicExecutableBuilder.BuildAsync(PowerShellDynamicCompiler.Compile(File.ReadAllText(script), script), options, Path.Combine(_root, "work"));
        _extract = Path.Combine(_root, "extracted");

        Assert.Equal(expected, Run(program).Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
    }

    [Fact]
    public async Task ScriptFilesRunAsTheyDoBesideTheScript()
    {
        void Add(string name, string text)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(_root, "source", name))!);
            File.WriteAllText(Path.Combine(_root, "source", name), text);
        }
        Add("lib/helpers.ps1", """
            function Get-Place { "$(Split-Path -Leaf $PSScriptRoot) $(Split-Path -Leaf $PSCommandPath)" }
            function Get-Data { Get-Content $PSScriptRoot/../data.txt }
            if ($MyInvocation.InvocationName -ne '.') { 'not dot-sourced' }
            . $PSScriptRoot\nested.ps1
            return
            'not reached'
            """);
        Add("lib/nested.ps1", "$nested = 'nested'");
        Add("lib/child.ps1", "param([string] $Name)\n$script:value = $Name\n\"child $Name $(Split-Path -Leaf $MyInvocation.MyCommand.Path)\"\nexit 3");
        Add("parts/b.ps1", "function Get-B { 'b' }");
        Add("parts/a.ps1", "function Get-A { 'a' }");
        Add("data.txt", "data");
        Add("script.ps1", """
            $script:value = 'main'
            . "$PSScriptRoot/lib/helpers.ps1"
            foreach ($file in Get-ChildItem -Path $PSScriptRoot/parts -Filter *.ps1) { $file.Name; . $file.FullName }
            & (Join-Path $PSScriptRoot 'lib/child.ps1') -Name x
            "$LASTEXITCODE $script:value $nested $(Get-A)$(Get-B)"
            Get-Place
            Get-Data
            (Get-Command Compress-Archive).Source
            if ($false) { Compress-Archive }
            Start-Job { 1 + 1 } | Receive-Job -Wait
            """);
        var script = Path.Combine(_root, "source", "script.ps1");
        var expected = Run(Environment.GetEnvironmentVariable("POWERFORGE_PWSH76_PATH") ?? "pwsh", "-NoProfile", "-File", script);

        var hosted = PowerShellDynamicCompiler.Host(File.ReadAllText(script), script);
        Assert.Empty(hosted.Blockers);
        Assert.Equal(new[] { "data.txt" }, hosted.Data);
        var program = await PowerShellDynamicExecutableBuilder.BuildAsync(hosted, new(script, Path.Combine(_root, "out")), Path.Combine(_root, "work"));
        Directory.Delete(Path.Combine(_root, "source"), recursive: true);
        File.WriteAllText(Path.Combine(_root, "out", "data.txt"), "data");
        _extract = Path.Combine(_root, "extracted");

        Assert.Contains("3 main nested ab", expected.Output);
        Assert.Equal(expected, Run(program));
    }

    [Fact]
    public async Task ScriptThatNeedsWindowsPowerShellUsesTheOneInWindows()
    {
        if (!OperatingSystem.IsWindows()) return;
        Directory.CreateDirectory(Path.Combine(_root, "lib"));
        File.WriteAllText(Path.Combine(_root, "lib", "Loose.psm1"), "$inner = 'loose'\nfunction Get-Loose { \"$inner $(Split-Path -Leaf $PSScriptRoot)\" }\nfunction Get-Inner { }\nExport-ModuleMember -Function Get-Loose");
        var script = Write("""
            param([Parameter(Mandatory)][int] $Count, [switch] $Fail)
            Import-Module $PSScriptRoot/lib/Loose.psm1
            workflow Get-Numbers { param([int[]] $Items) foreach -parallel ($item in $Items) { $item * 2 } }
            Get-Numbers -Items (1..$Count) | Sort-Object
            (Get-WmiObject Win32_OperatingSystem).Name.Length -gt 0
            Get-Loose
            "$($PSVersionTable.PSVersion.Major) $(Split-Path -Leaf $MyInvocation.MyCommand.Path) $(@(Get-Command -Module Loose).Count)"
            if ($Fail) { throw 'bad' }
            exit 7
            """);
        string[][] calls = { new[] { "-Count", "2" }, new[] { "2", "-Fail" }, new[] { "x" } };
        var expected = calls.Select(call => Run("powershell.exe", new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", script }.Concat(call).ToArray())).ToArray();

        var hosted = PowerShellDynamicCompiler.Host(File.ReadAllText(script), script);
        Assert.Empty(hosted.Blockers);
        Assert.Equal(new[] { "Get-WmiObject", "workflow" }, hosted.Legacy);
        var program = await PowerShellDynamicExecutableBuilder.BuildAsync(hosted, new(script, Path.Combine(_root, "out")), Path.Combine(_root, "work"));
        Directory.Delete(Path.Combine(_root, "lib"), recursive: true);
        _extract = Path.Combine(_root, "extracted");

        Assert.Equal((7, "2\n4\nTrue\nloose lib\n5 script.ps1 1"), expected[0]);
        Assert.Equal(expected, calls.Select(call => Run(program, call)).ToArray());
        Assert.InRange(new FileInfo(program).Length, 1, 100_000);
    }

    [Theory]
    [InlineData("Get-CimInstance Win32_Bios", false)]
    [InlineData("Get-WmiObject Win32_Bios", true)]
    [InlineData("1 | Out-GridView", true)]
    [InlineData("#Requires -PSEdition Desktop\n1", true)]
    // Neither PowerShell has everything these use.
    [InlineData("Get-WmiObject Win32_Bios; Test-Json '{}'", false)]
    [InlineData("Get-WmiObject Win32_Bios; $a ?? 1", false)]
    public void WindowsPowerShellIsUsedOnlyWhenNeeded(string text, bool expected)
    {
        var hosted = PowerShellDynamicCompiler.Host(text, Path.Combine(_root, "script.ps1"));

        // Elsewhere there is no other PowerShell to meet the requirement.
        if (text.Contains("Desktop") && !OperatingSystem.IsWindows()) Assert.Equal("#Requires", Assert.Single(hosted.Blockers).Name);
        else Assert.Empty(hosted.Blockers);
        Assert.Equal(expected && OperatingSystem.IsWindows(), hosted.WindowsPowerShell);
        if (text.Contains("Wmi") && !hosted.WindowsPowerShell) Assert.Contains("Use Get-CimInstance instead", Assert.Single(hosted.Notes));
    }

    [Fact]
    public async Task ProgramHasTheDetailsAndFilesItWasGiven()
    {
        if (!OperatingSystem.IsWindows()) return;
        foreach (var (name, content) in new[] { ("settings.json", "packaged"), ("templates/one.txt", "one"), ("templates/sub/two.txt", "two"), ("lib/helper.ps1", "function Get-Template($name) { Get-Content \"$PSScriptRoot/../templates/$name.txt\" }") })
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(_root, name))!);
            File.WriteAllText(Path.Combine(_root, name), content);
        }
        var script = Write("""
            <#PSScriptInfo
            .VERSION 2.5.1-beta
            .AUTHOR Ada
            .COMPANYNAME
            .COPYRIGHT 100% $free; really
            #>
            <#
            .SYNOPSIS
            Shows  files.
            #>
            . $PSScriptRoot/lib/helper.ps1
            $name = 'one'; $folder = Split-Path -Parent $MyInvocation.MyCommand.Path
            Get-Content "$folder\settings.json"
            Get-Content (Join-Path $PSScriptRoot "templates\$name.txt")
            Get-Content $PSScriptRoot/templates/sub/two.txt
            @(Get-ChildItem "$($PSScriptRoot)\templates" -Recurse -File).Count
            Get-Template $name
            [Environment]::OSVersion.Version.Major
            """);
        var expected = Run("powershell.exe", "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", script);
        var icon = Path.Combine(_root, "icon.png");
        File.WriteAllBytes(icon, Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAABAAAAAQCAYAAAAf8/9hAAAAGUlEQVR42mM4IWfznxLMMGrAqAGjBgwXAwDrXiEfKeEgNQAAAABJRU5ErkJggg=="));

        var hosted = PowerShellDynamicCompiler.Host(File.ReadAllText(script), script, windows: true, data: new[] { Path.Combine(_root, "settings.json"), Path.Combine(_root, "templates") });
        Assert.Empty(hosted.Blockers);
        Assert.Empty(hosted.Notes);
        Assert.Empty(hosted.Data);
        var program = await PowerShellDynamicExecutableBuilder.BuildAsync(hosted, new(script, Path.Combine(_root, "out")) { Icon = icon, NoConsole = true }, Path.Combine(_root, "work"));
        Directory.Delete(Path.Combine(_root, "templates"), recursive: true);
        _extract = Path.Combine(_root, "extracted");

        Assert.Equal((0, "packaged\none\ntwo\n2\none\n10"), expected);
        Assert.Equal(expected, Run(program));
        // A file beside the program replaces the packaged one.
        File.WriteAllText(Path.Combine(_root, "out", "settings.json"), "own");
        Assert.StartsWith("own\none\n", Run(program).Output);
        var details = FileVersionInfo.GetVersionInfo(program);
        Assert.Equal(("script", "Ada", "2.5.1-beta", "100% $free; really", "Shows files."), (details.FileDescription, details.CompanyName, details.ProductVersion, details.LegalCopyright, details.Comments));
    }

    [Fact]
    public async Task IncludedScriptFolderIsReadFromThePackage()
    {
        if (!OperatingSystem.IsWindows()) return;
        Directory.CreateDirectory(Path.Combine(_root, "data", "empty"));
        File.WriteAllText(Path.Combine(_root, "data", "a.txt"), "12345");
        var script = Write($"'made' | Out-File -FilePath '{Path.Combine(_root, "made.ps1").Replace("'", "''")}'; Test-Path \"$PSScriptRoot/data/empty\"\n(Get-Item \"$PSScriptRoot/data/a.txt\").Length");

        // The folders of the build are inside the included one.
        var hosted = PowerShellDynamicCompiler.Host(File.ReadAllText(script), script, windows: true, data: new[] { _root });
        Assert.Empty(hosted.Blockers);
        var program = await PowerShellDynamicExecutableBuilder.BuildAsync(hosted, new(script, Path.Combine(_root, "out")), Path.Combine(_root, "work"));
        Directory.Delete(Path.Combine(_root, "data"), recursive: true);
        _extract = Path.Combine(_root, "extracted");

        Assert.Equal((0, "True\n5"), Run(program));
    }

    [Theory]
    [InlineData("1", false, null, "asInvoker")]
    [InlineData("1", true, null, "requireAdministrator")]
    [InlineData("#Requires -RunAsAdministrator\n1", false, null, "requireAdministrator")]
    [InlineData("1", false, "1.x", "'1.x' is not a version")]
    [InlineData("1", false, "1.70000", "'1.70000' is not a version")]
    public void ProgramAsksForAdministratorRightsWhenNeeded(string text, bool administrator, string? version, string expected)
    {
        var script = Write(text);
        string Result()
        {
            try { PowerShellDynamicProgram.Properties(new(script, _root) { Administrator = administrator, Version = version }, _root, "script"); return File.ReadAllText(Path.Combine(_root, "Program.manifest")); }
            catch (InvalidOperationException error) { return error.Message; }
        }

        Assert.Contains(expected, Result());
    }

    [Theory]
    [InlineData("Get-Content \"$PSScriptRoot/data/$name\"", "Get-Content \"${env:HostedData0}/$name\"")]
    [InlineData("Join-Path $PSScriptRoot data\\$name", "Join-Path ${env:HostedData0} \\$name")]
    [InlineData("& \"$PSScriptRoot/data/$name.ps1\"", "& \"${env:HostedData0}/$name.ps1\"")]
    // These give an object that knows more than its path.
    [InlineData("(Get-Item \"$PSScriptRoot/data/a.txt\").Length", "(Get-Item \"${env:HostedData0}/a.txt\").Length")]
    // Only names that start the same.
    [InlineData("Get-Content \"$PSScriptRoot/data$name\"", null)]
    [InlineData("Get-Content \"$PSScriptRoot/data2/$name\"", null)]
    public void PathIntoAnIncludedFolderLeadsToThePackagedCopy(string text, string? expected)
    {
        var folder = Directory.CreateDirectory(Path.Combine(_root, "data")).FullName;

        var hosted = PowerShellDynamicCompiler.Host(text, Path.Combine(_root, "script.ps1"), data: new[] { folder });

        Assert.Empty(hosted.Blockers);
        if (expected is null) Assert.Contains("No script names", Assert.Single(hosted.Notes));
        else Assert.Equal(expected, hosted.Source);
    }

    [Fact]
    public void ModuleOfAUsingStatementIsPackaged()
    {
        File.WriteAllText(Path.Combine(_root, "Shapes.psm1"), "class Shape { [int] $Size }");

        var hosted = PowerShellDynamicCompiler.Host("using module ./Shapes.psm1\n[Shape]::new().Size", Path.Combine(_root, "script.ps1"));

        Assert.Empty(hosted.Blockers);
        Assert.StartsWith("using module 'Shapes'", hosted.Source);
        Assert.Equal(Path.Combine(_root, "Shapes.psm1"), Assert.Single(hosted.Files).Path);
    }

    [Fact]
    public void ModulesWithTheSameNameAreNotMixedUp()
    {
        foreach (var folder in new[] { "a", "b" }) File.WriteAllText(Path.Combine(Directory.CreateDirectory(Path.Combine(_root, folder)).FullName, "Shapes.psm1"), "class Shape { }");

        var hosted = PowerShellDynamicCompiler.Host("using module ./a/Shapes.psm1\nusing module ./b/Shapes.psm1\n1", Path.Combine(_root, "script.ps1"));

        Assert.Contains("two different modules named 'Shapes'", Assert.Single(hosted.Blockers).Message);
    }

    [Theory]
    [InlineData("Get-Old", true)]
    [InlineData("Get-Indirect", true)]
    [InlineData("Get-New", false)]
    // This one looks at the version before it chooses a command.
    [InlineData("Get-Either", false)]
    [InlineData("Get-Early", false)]
    // A later change, a value made from itself, the case of the text and the smaller version numbers all matter.
    [InlineData("Get-Late", true)]
    [InlineData("Get-Cycle", true)]
    [InlineData("Get-Case", true)]
    [InlineData("Get-Patch", true)]
    // Knowing the version alone does not help.
    [InlineData("Get-Version", true)]
    [InlineData("Tools\\Get-Old", true)]
    public void ModuleFunctionsThatAreCalledDecideWhichPowerShellIsUsed(string call, bool expected)
    {
        var folder = Directory.CreateDirectory(Path.Combine(_root, "Tools")).FullName;
        File.WriteAllText(Path.Combine(folder, "Tools.psd1"), "@{ ModuleVersion = '1.0'; RootModule = 'Tools.psm1' }");
        File.WriteAllText(Path.Combine(folder, "Tools.psm1"), "function Get-Old { Get-WmiObject Win32_Bios }\nfunction Get-Indirect { Get-Old }\nfunction Get-New { Get-CimInstance Win32_Bios }\n" +
            "function Get-Either { if ($PSVersionTable.PSVersion.Major -gt 5) { Get-CimInstance Win32_Bios } else { Get-WmiObject Win32_Bios } }\n" +
            "function Get-Early { $core = $PSEdition -eq 'Core'; if ($core) { return }; Get-WmiObject Win32_Bios }\nfunction Get-Version { $version = $PSVersionTable.PSVersion; Get-WmiObject Win32_Bios }\n" +
            "function Get-Late { if ($global:old) { Get-WmiObject Win32_Bios }; $global:old = $PSEdition -eq 'Desktop' }\nfunction Get-Cycle { $old = $old -or ($PSEdition -eq 'Desktop'); if ($old) { Get-WmiObject Win32_Bios } }\n" +
            "function Get-Case { if ($PSEdition -ceq 'core') { return }; Get-WmiObject Win32_Bios }\nfunction Get-Patch { if ($PSVersionTable.PSVersion -ge [version]'7.6.1') { Get-WmiObject Win32_Bios } }");

        var hosted = PowerShellDynamicCompiler.Host("Import-Module $PSScriptRoot/Tools/Tools.psd1\n" + call, Path.Combine(_root, "script.ps1"));

        Assert.Empty(hosted.Blockers);
        Assert.Equal(expected ? new[] { "Get-WmiObject" } : Array.Empty<string>(), hosted.Legacy);
    }

    [Fact]
    public void ModuleIsFoundWhenImportModuleIsQualified()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_root, "Tools")).FullName;
        File.WriteAllText(Path.Combine(folder, "Tools.psd1"), "@{ ModuleVersion = '1.0'; RootModule = 'Tools.psm1' }");
        File.WriteAllText(Path.Combine(folder, "Tools.psm1"), "function Get-Tool { 1 }");
        const string Text = "Microsoft.PowerShell.Core\\Import-Module $PSScriptRoot/Tools/Tools.psd1\nGet-Tool";

        Assert.Equal("Tools", Assert.Single(PowerShellDynamicCompiler.Host(Text, Path.Combine(_root, "script.ps1")).Modules).Name);
        Assert.Empty(PowerShellDynamicCompiler.Compile(Text, Path.Combine(_root, "script.ps1")).Blockers);
    }

    [Fact]
    public void NamesOfSystemProgramsAreAliasesOnlyOnWindows()
    {
        // Get-ChildItem has no parameter -la, but the program of other systems does.
        var compiled = PowerShellDynamicCompiler.Compile("ls -la", Path.Combine(_root, "script.ps1"));

        Assert.Equal(!OperatingSystem.IsWindows(), compiled.Succeeded);
    }

    [Fact]
    public void ModulesThatAPackagedModuleUsesArePackagedToo()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_root, "Tools")).FullName;
        File.WriteAllText(Path.Combine(folder, "Tools.psd1"), "@{ ModuleVersion = '1.0'; RootModule = 'Tools.psm1' }");
        File.WriteAllText(Path.Combine(folder, "Tools.psm1"), "function Save-It { Compress-Archive a b }\nfunction Save-Other { Get-NoSuchThing }");

        var hosted = PowerShellDynamicCompiler.Host("Import-Module $PSScriptRoot/Tools/Tools.psd1\nSave-It", Path.Combine(_root, "script.ps1"));

        Assert.Empty(hosted.Blockers);
        Assert.Equal(new[] { "Microsoft.PowerShell.Archive", "Tools" }, hosted.Modules.Select(static item => item.Name));
        Assert.Empty(hosted.Missing);
        Assert.Empty(hosted.Notes);

        hosted = PowerShellDynamicCompiler.Host("Import-Module $PSScriptRoot/Tools/Tools.psd1\nSave-Other", Path.Combine(_root, "script.ps1"));
        Assert.Contains("Tools calls Get-NoSuchThing", Assert.Single(hosted.Notes));
    }

    [Fact]
    public void ModulesOfCommandsAreFoundWithoutAnImport()
    {
        var hosted = PowerShellDynamicCompiler.Host("function Get-Own { }\nGet-Own; Get-Content a; Compress-Archive a b; Get-NoSuchThing; git status", Path.Combine(_root, "script.ps1"));

        Assert.Empty(hosted.Blockers);
        Assert.Equal("Microsoft.PowerShell.Archive", Assert.Single(hosted.Modules).Name);
        Assert.Equal(new[] { "Get-NoSuchThing" }, hosted.Missing);
    }

    [System.Management.Automation.Cmdlet("Get", "ProvidedByALibrary")]
    [System.Management.Automation.Alias("Get-ProvidedByALibraryAlias")]
    public sealed class ProvidedCommand : System.Management.Automation.PSCmdlet
    {
        [System.Management.Automation.Parameter]
        [System.Management.Automation.Alias("Get-NoSuchThing")]
        public string? Text { get; set; }
    }

    [Fact]
    public void ModuleThatExportsEverythingProvidesOnlyTheCommandsItHas()
    {
        var places = Environment.GetEnvironmentVariable("PSModulePath");
        var folder = Directory.CreateDirectory(Path.Combine(_root, "Modules", "Everything")).FullName;
        File.Copy(typeof(ProvidedCommand).Assembly.Location, Path.Combine(Directory.CreateDirectory(Path.Combine(folder, "lib")).FullName, "Everything.dll"));
        File.WriteAllText(Path.Combine(folder, "Everything.psd1"), "@{ ModuleVersion = '1.0'; RootModule = 'lib\\Everything.dll'; FunctionsToExport = '*-*'; CmdletsToExport = '*-*'; AliasesToExport = '*' }");
        var scripts = Directory.CreateDirectory(Path.Combine(_root, "Modules", "Loader", "Public")).Parent!.FullName;
        File.WriteAllText(Path.Combine(scripts, "Loader.psd1"), "@{ ModuleVersion = '1.0'; RootModule = '.\\Loader.psm1'; NestedModules = @('Nested.psm1', 'Inner\\Inner.psd1'); FunctionsToExport = '*-*' }");
        File.WriteAllText(Path.Combine(scripts, "Loader.psm1"), "Get-ChildItem $PSScriptRoot/Public/*.ps1 | ForEach-Object { . $_.FullName }");
        File.WriteAllText(Path.Combine(scripts, "Nested.psm1"), "function Get-ProvidedByANestedModule { 1 }");
        var inner = Directory.CreateDirectory(Path.Combine(scripts, "Inner")).FullName;
        File.WriteAllText(Path.Combine(inner, "Inner.psd1"), "@{ ModuleVersion = '1.0'; RootModule = 'Inner.psm1'; NestedModules = @('Inner.psd1') }");
        File.WriteAllText(Path.Combine(inner, "Inner.psm1"), "function Get-ProvidedByAnInnerManifest { 1 }");
        File.WriteAllText(Path.Combine(scripts, "Public", "Get-ProvidedByAFile.ps1"), "function Get-ProvidedByAFile { 1 }\nSet-Alias Get-ProvidedByAnAlias Get-ProvidedByAFile\nSet-Alias shortcut Get-ProvidedByAFile");
        File.WriteAllText(Path.Combine(Directory.CreateDirectory(Path.Combine(scripts, "Tests")).FullName, "Loader.Tests.ps1"), "function Get-NoSuchThing { 1 }");
        File.WriteAllText(Path.Combine(Directory.CreateDirectory(Path.Combine(scripts, "Build")).FullName, "Helpers.ps1"), "function Get-NoSuchThing { 1 }");
        File.AppendAllText(Path.Combine(scripts, "Public", "Get-ProvidedByAFile.ps1"), "\n. $PSScriptRoot/../Private/Inner.ps1");
        File.WriteAllText(Path.Combine(Directory.CreateDirectory(Path.Combine(scripts, "Private")).FullName, "Inner.ps1"), "function Get-ProvidedByALoadedFile { 1 }");
        // The code of a module can import its library and further modules.
        var importing = Directory.CreateDirectory(Path.Combine(_root, "Modules", "Importing", "bin")).Parent!.FullName;
        File.WriteAllText(Path.Combine(importing, "Importing.psd1"), "@{ ModuleVersion = '1.0'; RootModule = 'Importing.psm1'; FunctionsToExport = '*-*'; CmdletsToExport = '*-*' }");
        File.WriteAllText(Path.Combine(importing, "Importing.psm1"), "$name = 'Commands'; Import-Module \"$PSScriptRoot/bin/$name.dll\"; . $PSScriptRoot/Load.ps1; function Short { 1 }");
        File.WriteAllText(Path.Combine(importing, "Load.ps1"), "Import-Module $PSScriptRoot/bin/Further.psm1");
        File.WriteAllText(Path.Combine(importing, "bin", "Further.psm1"), "function Get-ProvidedByAnImport { 1 }");
        File.WriteAllText(Path.Combine(importing, "bin", "Unused.psm1"), "function Get-NoSuchThing { 1 }");
        // PowerShell also takes script files, names without an ending, and folders as parts of a module.
        var named = Directory.CreateDirectory(Path.Combine(_root, "Modules", "Named", "Folder")).Parent!.FullName;
        File.WriteAllText(Path.Combine(named, "Named.psd1"), "@{ ModuleVersion = '1.0'; RootModule = 'Named'; NestedModules = @('Helpers.ps1', 'Folder'); FunctionsToExport = '*-*' }");
        File.WriteAllText(Path.Combine(named, "Named.psm1"), "function Get-ProvidedByANamedModule { 1 }");
        File.WriteAllText(Path.Combine(named, "Helpers.ps1"), "function Get-ProvidedByANestedScript { 1 }");
        File.WriteAllText(Path.Combine(named, "Folder", "Folder.psm1"), "function Get-ProvidedByAFolder { 1 }");
        try
        {
            Environment.SetEnvironmentVariable("PSModulePath", Path.Combine(_root, "Modules") + Path.PathSeparator + places);

            var hosted = PowerShellDynamicCompiler.Host("Get-NoSuchThing", Path.Combine(_root, "script.ps1"));
            Assert.Empty(hosted.Modules);
            Assert.Equal(new[] { "Get-NoSuchThing" }, hosted.Missing);

            foreach (var name in new[] { "get-providedbyalibrary", "Get-ProvidedByALibraryAlias" })
            {
                hosted = PowerShellDynamicCompiler.Host(name, Path.Combine(_root, "script.ps1"));
                Assert.Empty(hosted.Missing);
                Assert.Equal("Everything", Assert.Single(hosted.Modules).Name);
            }

            hosted = PowerShellDynamicCompiler.Host("Get-ProvidedByAFile; Get-ProvidedByALoadedFile; Get-ProvidedByANestedModule; Get-ProvidedByAnInnerManifest", Path.Combine(_root, "script.ps1"));
            Assert.Empty(hosted.Missing);
            Assert.Equal("Loader", Assert.Single(hosted.Modules).Name);

            hosted = PowerShellDynamicCompiler.Host("Get-ProvidedByAnAlias", Path.Combine(_root, "script.ps1"));
            Assert.Empty(hosted.Missing);
            Assert.Equal("Loader", Assert.Single(hosted.Modules).Name);

            // The library of the other module moves here, so that only this one has its commands.
            File.Move(Path.Combine(folder, "lib", "Everything.dll"), Path.Combine(importing, "bin", "Commands.dll"));
            hosted = PowerShellDynamicCompiler.Host("Get-ProvidedByALibrary; Get-ProvidedByAnImport", Path.Combine(_root, "script.ps1"));
            Assert.Empty(hosted.Missing);
            Assert.Equal("Importing", Assert.Single(hosted.Modules).Name);

            foreach (var name in new[] { "Get-ProvidedByANamedModule", "Get-ProvidedByANestedScript", "Get-ProvidedByAFolder" })
            {
                hosted = PowerShellDynamicCompiler.Host(name, Path.Combine(_root, "script.ps1"));
                Assert.Empty(hosted.Missing);
                Assert.Equal("Named", Assert.Single(hosted.Modules).Name);
            }

            // A short name is usually a program, and *-* only exports names with a hyphen.
            Assert.Empty(PowerShellDynamicCompiler.Host("shortcut; short", Path.Combine(_root, "script.ps1")).Modules);
        }
        finally { Environment.SetEnvironmentVariable("PSModulePath", places); }
    }

    [Theory]
    [InlineData("param($Module)\nImport-Module $Module", "imports $Module")]
    [InlineData("Import-Module No.Such.Module", "installed where the program runs: No.Such.Module")]
    [InlineData("Import-Module \"$env:TOOLS/Tool.psd1\"", "imports \"$env:TOOLS/Tool.psd1\"")]
    [InlineData("param($Folder)\n& \"$Folder/other.ps1\"", "runs \"$Folder/other.ps1\"")]
    [InlineData("$block = { 1 }\n. $block", null)]
    public void WhatMayFailWhereTheProgramRunsIsReported(string text, string? expected)
    {
        var hosted = PowerShellDynamicCompiler.Host(text, Path.Combine(_root, "script.ps1"));

        Assert.Empty(hosted.Blockers);
        if (expected is null) Assert.Empty(hosted.Notes);
        else Assert.Contains(expected, Assert.Single(hosted.Notes));
    }

    [Theory]
    [InlineData("$root = Split-Path -Parent $MyInvocation.MyCommand.Path\n. (Join-Path $root 'lib.ps1')")]
    [InlineData("$root = if ($PSScriptRoot) { $PSScriptRoot } else { '.' }\n& \"$root/lib.ps1\"")]
    [InlineData("$root = (Get-Item (Split-Path $PSCommandPath)).FullName\n. $root/lib.ps1")]
    [InlineData("Invoke-Command -FilePath $PSScriptRoot/lib.ps1")]
    [InlineData("Invoke-Command -FilePath:\"$PSScriptRoot/lib.ps1\"")]
    [InlineData(".\\lib.ps1 -Name x")]
    public void ScriptFileIsFoundThroughTheUsualPaths(string text)
    {
        File.WriteAllText(Path.Combine(_root, "lib.ps1"), "1");

        var hosted = PowerShellDynamicCompiler.Host(text, Path.Combine(_root, "script.ps1"));

        Assert.Empty(hosted.Blockers);
        Assert.Equal(Path.Combine(_root, "lib.ps1"), Assert.Single(hosted.Files).Path);
        Assert.Contains("${env:HostedFile1}", hosted.Source);
    }

    [Fact]
    public void InstalledModuleReplacesASourceCheckoutOfTheSameModule()
    {
        var installed = PowerShellDynamicCompiler.Host("Import-Module Microsoft.PowerShell.Archive", Path.Combine(_root, "script.ps1")).Modules.Single();
        var manifest = File.ReadAllText(Path.Combine(installed.Folder, "Microsoft.PowerShell.Archive.psd1"));
        Directory.CreateDirectory(Path.Combine(_root, "checkout", ".git"));
        PowerShellHostedScript Host(string text)
        {
            File.WriteAllText(Path.Combine(_root, "checkout", "Microsoft.PowerShell.Archive.psd1"), text);
            return PowerShellDynamicCompiler.Host("Import-Module $PSScriptRoot/checkout/Microsoft.PowerShell.Archive.psd1", Path.Combine(_root, "script.ps1"));
        }

        var same = Host(manifest);
        Assert.Empty(same.Blockers);
        Assert.Equal(installed.Folder, Assert.Single(same.Modules).Folder);
        Assert.Single(same.Notes);
        // Another module can have the same name.
        Assert.Contains("source checkout", Assert.Single(Host("@{ ModuleVersion = '1.0'; GUID = '" + Guid.NewGuid() + "' }").Blockers).Message);
        // Without a GUID nothing says that it is the same one.
        Assert.Contains("source checkout", Assert.Single(Host("@{ ModuleVersion = '1.0' }").Blockers).Message);
    }

    [Fact]
    public void ModuleWithAnotherGuidThanTheRequiredOneIsNotPackaged()
    {
        PowerShellHostedScript Host(string guid) => PowerShellDynamicCompiler.Host("#Requires -Modules @{ ModuleName = 'Microsoft.PowerShell.Archive'; ModuleVersion = '1.0'; GUID = '" + guid + "' }\n1", Path.Combine(_root, "script.ps1"));

        Assert.Empty(Host("eb74e8da-9ae2-482a-a648-e96550fb8733").Blockers);
        Assert.Contains("another one than the required", Assert.Single(Host(Guid.NewGuid().ToString()).Blockers).Message);
    }

    [Theory]
    [InlineData("Import-Module $PSScriptRoot/No/No.psd1", "was not found")]
    [InlineData("param($Module)\nImport-Module \"$PSScriptRoot/$Module\"", "must be known")]
    [InlineData("Import-Module $PSScriptRoot/Checkout/Checkout.psd1", "is a source checkout")]
    [InlineData("Import-Module $PSScriptRoot/Other/Sample.psd1", "folder with its own name")]
    [InlineData("Import-Module $PSScriptRoot/Needs/Needs.psd1 -MinimumVersion $Version", "version of a module must be known")]
    [InlineData(". $PSScriptRoot/other.ps1", "other.ps1' was not found")]
    [InlineData("param($File)\n$path = Join-Path $PSScriptRoot $File\n. $path", "must be known")]
    [InlineData("using assembly ./lib.dll", "using assembly")]
    public void ScriptThatCannotBePackagedIsRejected(string text, string expected)
    {
        foreach (var file in new[] { "Checkout/Checkout.psd1", "Other/Sample.psd1", "Needs/Needs.psd1" })
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(_root, file))!);
            File.WriteAllText(Path.Combine(_root, file), file.StartsWith("Needs", StringComparison.Ordinal) ? "@{ ModuleVersion = '1.0' }" : "@{ ModuleVersion = '1.0' }");
        }
        Directory.CreateDirectory(Path.Combine(_root, "Checkout", ".git"));

        Assert.Contains(expected, Assert.Single(PowerShellDynamicCompiler.Host(text, Path.Combine(_root, "script.ps1")).Blockers).Message);
    }

    [Fact]
    public async Task PasswordSavedOverAnEncryptedConnectionIsNotSentOverAnother()
    {
        // Nothing answers here. The password is refused before a connection is made.
        var (_, output) = Run(await Build(Write("""
            $c = [pscredential]::new('ann', (ConvertTo-SecureString 'pw' -AsPlainText -Force))
            try { Invoke-RestMethod https://localhost:1/ -Authentication Basic -Credential $c -SessionVariable saved } catch { 'no server' }
            try { Invoke-RestMethod http://localhost:1/ -WebSession $saved } catch { "$_" }
            """)));

        Assert.Contains("no server", output);
        Assert.Contains("cannot protect plain text secrets", output);
    }

    [Fact]
    public async Task FileThatCannotBeRunDoesNotHideAProgram()
    {
        if (OperatingSystem.IsWindows()) return;
        var (first, second) = (Directory.CreateDirectory(Path.Combine(_root, "first")).FullName, Directory.CreateDirectory(Path.Combine(_root, "second")).FullName);
        foreach (var folder in new[] { first, second }) File.WriteAllText(Path.Combine(folder, "git"), "#!/bin/sh\necho found\n");
        File.SetUnixFileMode(Path.Combine(first, "git"), UnixFileMode.UserRead);
        File.SetUnixFileMode(Path.Combine(second, "git"), UnixFileMode.UserRead | UnixFileMode.UserExecute);

        var (code, output) = Run(await Build(Write("param($First, $Second)\n$env:PATH = \"${First}:${Second}:$env:PATH\"\ngit\n(Get-Command git).Source")), first, second);

        Assert.Equal((0, $"found\n{second}/git"), (code, output));
    }

    [Fact]
    public async Task NamesThatDifferOnlyInCaseAreDifferentFilesOnLinux()
    {
        if (!OperatingSystem.IsLinux()) return;
        var folder = Directory.CreateDirectory(Path.Combine(_root, "case")).FullName;
        foreach (var name in new[] { "data.zip", "a.txt", "A.txt" }) File.WriteAllText(Path.Combine(folder, name), name);

        Run(await Build(Write("""
            param($Folder)
            Set-Location $Folder
            Compress-Archive ./data.zip ./DATA.zip
            Expand-Archive ./DATA.zip ./out
            try { Rename-Item ./a.txt A.txt -ErrorAction Stop } catch { }
            Rename-Item ./data.zip Data.zip
            """)), folder);

        Assert.Equal("data.zip", File.ReadAllText(Path.Combine(folder, "out", "data.zip")));
        Assert.Equal(("a.txt", "A.txt"), (File.ReadAllText(Path.Combine(folder, "a.txt")), File.ReadAllText(Path.Combine(folder, "A.txt"))));
        Assert.Equal("data.zip", File.ReadAllText(Path.Combine(folder, "Data.zip")));
    }

    [Fact]
    public async Task ArchiveIsNotExtractedThroughALink()
    {
        var (target, elsewhere) = (Directory.CreateDirectory(Path.Combine(_root, "target")).FullName, Directory.CreateDirectory(Path.Combine(_root, "elsewhere")).FullName);
        var link = Path.Combine(target, "link");
        if (OperatingSystem.IsWindows()) Run("cmd", "/c", "mklink", "/J", link, elsewhere); else Directory.CreateSymbolicLink(link, elsewhere);
        Assert.True(Directory.Exists(link));
        using (var archive = System.IO.Compression.ZipFile.Open(Path.Combine(_root, "a.zip"), System.IO.Compression.ZipArchiveMode.Create))
        using (var entry = new StreamWriter(archive.CreateEntry("link/payload.txt").Open())) entry.Write("x");

        Run(await Build(Write("param($Archive, $Target)\nExpand-Archive $Archive $Target -Force")), Path.Combine(_root, "a.zip"), target);

        Assert.Empty(Directory.GetFiles(elsewhere));
        Assert.Contains("through the link", _errors);
        Directory.Delete(link);
    }

    private string Write(string text)
    {
        var path = Path.Combine(_root, "script.ps1");
        File.WriteAllText(path, text);
        return path;
    }

    /// <summary>WMI needs the .NET runtime, and the native program would only say so when it runs.</summary>
    [Theory]
    [InlineData("Get-CimInstance Win32_BIOS", "Get-CimInstance")]
    [InlineData("Get-HotFix", "Get-HotFix")]
    public async Task NativeBuildRefusesCommandsThatUseWmi(string script, string command)
    {
        if (!OperatingSystem.IsWindows()) return;
        var file = Write(script);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => PowerShellDynamicExecutableBuilder.BuildAsync(PowerShellDynamicCompiler.Compile(script, file), new(file, Path.Combine(_root, "out"), NativeAot: true), Path.Combine(_root, "work")));

        Assert.StartsWith(command + " is not available in a native build", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task BreakOutsideALoopReportsOutputThatCannotBeShown()
    {
        var (exitCode, output) = Run(await Build(Write("'before'; $x = if ($true) { [version]'1.2'; break }; 'after'")));

        // A crash would end with another code.
        Assert.Equal(1, exitCode);
        Assert.Equal("before", output.Trim());
    }

    [Fact]
    public async Task DataFileNestedTooDeeplyIsAnErrorTheScriptCanCatch()
    {
        var data = Path.Combine(_root, "deep.psd1");
        File.WriteAllText(data, string.Concat(Enumerable.Repeat("@{a=", 200_000)) + "1" + new string('}', 200_000));
        var (exitCode, output) = Run(await Build(Write($"try {{ $null = Import-PowerShellDataFile '{data}'; 'read' }} catch {{ 'refused' }}")));

        Assert.Equal(0, exitCode);
        Assert.Equal("refused", output.Trim());
    }

    private async Task<string> Build(string script)
    {
        var compilation = PowerShellDynamicCompiler.Compile(File.ReadAllText(script), script);
        Assert.Empty(compilation.Blockers);
        return await PowerShellDynamicExecutableBuilder.BuildAsync(compilation, new(script, Path.Combine(_root, "out")), Path.Combine(_root, "work"));
    }

    private (int ExitCode, string Output) Run(string file, params string[] arguments)
    {
        var start = new ProcessStartInfo(file) { RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = _input is not null };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        start.Environment["NO_COLOR"] = "1";
        // Test scripts write files with fixed names, which another run must not share.
        var temporary = Directory.CreateDirectory(Path.Combine(_root, "temp")).FullName;
        foreach (var name in new[] { "TEMP", "TMP", "TMPDIR" }) start.Environment[name] = temporary;
        if (_extract is not null) start.Environment["DOTNET_BUNDLE_EXTRACT_BASE_DIR"] = _extract;
        using var process = Process.Start(start)!;
        if (_input is not null) { process.StandardInput.Write(_input); process.StandardInput.Close(); }
        var errors = process.StandardError.ReadToEndAsync();
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        _errors = errors.GetAwaiter().GetResult();
        // PowerShell keeps its table header styling when only the output is redirected.
        output = System.Text.RegularExpressions.Regex.Replace(output, "\u001b\\[[0-9;]*m", "");
        return (process.ExitCode, output.ReplaceLineEndings("\n").Trim('\n'));
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);
}
