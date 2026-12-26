#nullable enable
using System.Collections;
using System.Globalization;

namespace PowerForge.Generated.Dynamic;

internal sealed partial class CommandStage
{
    /// <summary>Runs a command that handles one input at a time.</summary>
    private void Single(object? value)
    {
        switch (name)
        {
            case "Write-Output":
                if (!Has("InputObject") && !HasInput) return;
                if (On("NoEnumerate")) Next.Write(value); else Next.WriteAll(value);
                return;
            case "Write-Host": Host(value); return;
            case "Write-Warning": Stream("WarningPreference", "Continue", RedirectStage.Warnings, value); return;
            case "Write-Verbose": Stream("VerbosePreference", "SilentlyContinue", RedirectStage.Verbose, value); return;
            case "Write-Debug": Stream("DebugPreference", "SilentlyContinue", RedirectStage.Debug, value); return;
            case "Write-Information": Stream("InformationPreference", "SilentlyContinue", RedirectStage.Information, value); return;
            case "Write-Error": WriteError(value); return;
            case "Get-Date": Date(value); return;
            case "Join-Path": Join(value); return;
            case "Split-Path": foreach (var item in Ps.Items(value)) Split(Ps.Str(item)); return;
            case "Test-Path": Test(Has("LiteralPath") ? this["LiteralPath"] : value); return;
            case "Get-Content": Content(value); return;
            case "New-Item": NewItem(value); return;
            case "Get-Item": GetItem(value); return;
            case "Get-ChildItem": GetChildren(value); return;
            case "Remove-Item": RemoveItems(value); return;
            case "Copy-Item": Transfer(value, move: false); return;
            case "Move-Item": Transfer(value, move: true); return;
            case "Rename-Item": RenameItem(value); return;
            case "Resolve-Path": ResolvePaths(value, text: false); return;
            case "Convert-Path": ResolvePaths(value, text: true); return;
            case "Get-Location": Next.Write(new PsPathInfo(Environment.CurrentDirectory)); return;
            case "Set-Location": SetLocation(value); return;
            case "Push-Location": PushLocation(value); return;
            case "Pop-Location": PopLocation(); return;
            case "Get-FileHash": HashFiles(value); return;
            case "Select-String": Search(value); return;
            case "ConvertFrom-Csv": FromCsv(value); return;
            case "Import-Csv": ImportCsv(value); return;
            case "Get-Command": FindCommands(value); return;
            case "Invoke-Command": InvokeCommand(); return;
            case "Measure-Command": Measured(); return;
            case "Get-Process": GetProcesses(value); return;
            case "Start-Process": StartProcess(); return;
            case "Stop-Process": StopProcesses(value); return;
            case "Wait-Process": _items.AddRange(Chosen(value)); return;
            case "Get-Variable": GetVariables(value); return;
            case "Clear-Variable" or "Remove-Variable": RemoveVariables(value, name == "Clear-Variable"); return;
            case "New-TimeSpan": Span(); return;
            case "New-Guid": Next.Write(On("Empty") ? Guid.Empty : Guid.NewGuid()); return;
            case "Read-Host": ReadHost(); return;
            case "Out-Host" or "Out-Default": ToHost(value); return;
            // Progress only matters while someone looks at PowerShell's own window.
            case "Write-Progress": return;
            case "Start-Sleep": System.Threading.Thread.Sleep(Has("Milliseconds") ? Number("Milliseconds") : (int)((double)Ps.Convert(value ?? this["Seconds"], typeof(double)) * 1000)); return;
            case "New-Object": Create(); return;
            case "Clear-Host": if (!Console.IsOutputRedirected) Console.Clear(); return;
            case "Set-StrictMode": StrictMode(); return;
            case "Write-Color": WriteColor(this["Text"]); return;
            case "Invoke-WebRequest" or "Invoke-RestMethod": Request(value, name == "Invoke-RestMethod"); return;
            case "Test-Connection": Ping(value); return;
            case "Select-Xml": SelectXml(value); return;
            case "ConvertTo-SecureString": ToSecure(value); return;
            case "ConvertFrom-SecureString": FromSecure(value); return;
            case "Get-Credential": AskCredential(); return;
            case "Get-ItemProperty": GetProperty(value); return;
            case "Get-ItemPropertyValue": GetPropertyValue(value); return;
            case "Set-ItemProperty" or "New-ItemProperty": SetProperty(value, name == "New-ItemProperty"); return;
            case "Remove-ItemProperty": RemoveProperty(value); return;
            case "Rename-ItemProperty": RenameProperty(value); return;
            case "Clear-Content": ClearContent(value); return;
            case "Expand-Archive": Unpack(value); return;
            case "Invoke-Item": OpenItems(value); return;
            case "Get-PSDrive": Drives(value); return;
            case "Get-Culture": Next.Write(CultureInfo.CurrentCulture); return;
            case "Get-UICulture": Next.Write(CultureInfo.CurrentUICulture); return;
            case "Get-Host": Next.Write(PsHost.Current); return;
            case "Add-Member": Member(value); return;
            case "Get-CimInstance": GetInstances(value); return;
            case "Get-CimAssociatedInstance": GetAssociated(value); return;
            case "Invoke-CimMethod": InvokeMethod(value); return;
            case "Get-Service": GetServices(value); return;
            case "Start-Service" or "Stop-Service" or "Restart-Service" or "Suspend-Service" or "Resume-Service": ControlServices(value); return;
            case "Set-Service": SetServices(value); return;
            case "New-Service": NewService(); return;
            case "Remove-Service": RemoveServices(value); return;
            case "Import-PowerShellDataFile": ImportData(); return;
            case "ConvertFrom-StringData": FromStringData(value); return;
            case "Get-TimeZone": TimeZones(value); return;
            case "New-TemporaryFile": NoQuestion(); if (Goes("Create Temporary File", Path.GetTempPath())) Next.Write(new FileInfo(Path.GetTempFileName())); return;
            case "Get-HotFix": Managed(() => Updates()); return;
            default: throw RuntimeException.Unsupported($"The command '{name}' is not supported.");
        }
    }

    private void StrictMode()
    {
        if (On("Off")) { scope.Strict = 0; return; }
        if (!Has("Version")) throw new RuntimeException("Cannot process command because of one or more missing mandatory parameters: Version.");
        var text = Ps.Str(this["Version"]);
        scope.Strict = text.Equals("Latest", StringComparison.OrdinalIgnoreCase) ? 3 : text.Split('.')[0] switch
        {
            "2" => 2, "3" or "4" or "5" or "6" or "7" => 3,
            // Version 1 treats variables inside strings differently.
            _ => throw RuntimeException.Unsupported($"Set-StrictMode -Version {text} is not supported in a compiled script.")
        };
    }

    /// <summary>Write-Color from the PSWriteColor module: one line whose parts have their own colors.</summary>
    private void WriteColor(object? value)
    {
        var text = value is null ? System.Array.Empty<string>() : Ps.Array(value).Select(Ps.Str).ToArray();
        var colors = Has("Color") ? Ps.Array(this["Color"]).Select(Color).ToArray() : new[] { ConsoleColor.White };
        var backgrounds = this["BackGroundColor"] is { } given ? Ps.Array(given).Select(Color).ToArray() : null;
        if (!On("NoConsoleOutput") && scope.Script.Streams[RedirectStage.Information] is { } elsewhere) foreach (var part in text) elsewhere.Write(new PsInformationRecord(part, new PsHostInformationMessage(part, true, null, null)));
        else if (!On("NoConsoleOutput"))
        {
            if (backgrounds is not null && backgrounds.Length != colors.Length) { Fail("Colors, BackGroundColors parameters count doesn't match. Terminated."); return; }
            string Repeat(string part, string parameter) => string.Concat(Enumerable.Repeat(part, Has(parameter) ? Math.Max(0, Number(parameter)) : 0));
            var center = On("HorizontalCenter") && !Console.IsOutputRedirected ? Math.Max(0, Console.BufferWidth / 2 - text.Sum(static part => part.Length) / 2) : 0;
            Console.Out.Write(Repeat("\n", "LinesBefore") + new string(' ', center) + Repeat("\t", "StartTab") + Repeat(" ", "StartSpaces") + (On("ShowTime") ? $"[{Stamp()}] " : ""));
            for (var index = 0; index < text.Length; index++)
            {
                if (!Console.IsOutputRedirected)
                {
                    Console.ForegroundColor = index < colors.Length ? colors[index] : colors[0];
                    if (backgrounds is not null) Console.BackgroundColor = index < backgrounds.Length ? backgrounds[index] : backgrounds[0];
                }
                Console.Out.Write(text[index]);
                if (!Console.IsOutputRedirected) Console.ResetColor();
            }
            Console.Out.Write((On("NoNewLine") ? "" : Environment.NewLine) + Repeat("\n", "LinesAfter"));
        }
        if (text.Length == 0 || Ps.Str(this["LogFile"]) is not { Length: > 0 } log) return;
        var line = (Has("LogTime") && !On("LogTime") ? "" : $"[{Stamp()}] ") + string.Concat(text) + Environment.NewLine;
        var tries = Has("LogRetry") ? Number("LogRetry") : 2;
        for (var attempt = 1; ; attempt++)
        {
            try { Save(Full(log), line, Files.Encoding(Has("Encoding") ? this["Encoding"] : "Unicode"), append: true); return; }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                Stream("WarningPreference", "Continue", RedirectStage.Warnings, $"Write-Color - Couldn't write to log file {error.Message}. {(attempt == tries ? "Tried" : "Retrying...")} ({attempt}/{tries}){(attempt == tries ? ")" : "")}");
                if (attempt >= tries) return;
            }
        }

        static ConsoleColor Color(object? name) => (ConsoleColor)Ps.Convert(name, typeof(ConsoleColor));
        string Stamp() => DateTime.Now.ToString(Has("DateTimeFormat") ? Ps.Str(this["DateTimeFormat"]) : "yyyy-MM-dd HH:mm:ss", CultureInfo.CurrentCulture);
    }

    private void Stream(string preference, string fallback, int stream, object? value)
    {
        // The common parameter of the command wins over the variable.
        var own = preference switch { "WarningPreference" => "WarningAction", "InformationPreference" => "InformationAction", "VerbosePreference" => "Verbose", _ => "Debug" };
        var setting = Ps.Preference(!Has(own) ? scope.Cell(preference).Peek() : own is "Verbose" or "Debug" ? On(own) ? "Continue" : "SilentlyContinue" : this[own]);
        if (setting.Length == 0) setting = fallback;
        if (scope.Script.Watching.Length > 0 && stream is RedirectStage.Warnings or RedirectStage.Information) scope.Script.Keep<PsMessage>(stream, stream == RedirectStage.Warnings ? new PsWarningRecord(Ps.Str(value)) : new PsInformationRecord(Ps.Str(value), value));
        if (setting.Equals("Continue", StringComparison.OrdinalIgnoreCase)) scope.Script.Say(stream, value);
        // A redirection also receives information that is not shown.
        else if (stream == RedirectStage.Information && scope.Script.Streams[stream] is not null && setting.Equals("SilentlyContinue", StringComparison.OrdinalIgnoreCase)) scope.Script.Say(stream, value);
        else if (setting.Equals("Stop", StringComparison.OrdinalIgnoreCase)) throw scope.Script.Stopped(preference, stream, value);
    }

    private void Host(object? value)
    {
        var preference = Ps.Preference(Has("InformationAction") ? this["InformationAction"] : scope.Cell("InformationPreference").Peek());
        if (preference.Equals("Ignore", StringComparison.OrdinalIgnoreCase)) { scope.Script.Keep(RedirectStage.Information, Shown(HostText(value))); return; }
        Show(value);
        if (preference.Equals("Stop", StringComparison.OrdinalIgnoreCase)) throw new RuntimeException($"The running command stopped because the preference variable \"InformationPreference\" or common parameter is set to Stop: {Ps.Str(value)}") { Terminating = scope.Script.TryDepth == 0 };
    }

    private string HostText(object? value) => value is IEnumerable and not string and not IDictionary ? string.Join(Has("Separator") ? Ps.Str(this["Separator"]) : " ", Ps.Items(value).Select(Ps.Str)) : Ps.Str(value);

    private PsInformationRecord Shown(string text) => new(text, new PsHostInformationMessage(text, On("NoNewline"), this["ForegroundColor"], this["BackgroundColor"]));

    private void Show(object? value)
    {
        var text = HostText(value);
        scope.Script.Keep(RedirectStage.Information, Shown(text));
        if (scope.Script.Streams[RedirectStage.Information] is { } elsewhere) { elsewhere.Write(Shown(text)); return; }
        var colors = !Console.IsOutputRedirected && (Has("ForegroundColor") || Has("BackgroundColor"));
        if (colors && Has("ForegroundColor")) Console.ForegroundColor = (ConsoleColor)Ps.Convert(this["ForegroundColor"], typeof(ConsoleColor));
        if (colors && Has("BackgroundColor")) Console.BackgroundColor = (ConsoleColor)Ps.Convert(this["BackgroundColor"], typeof(ConsoleColor));
        try { if (On("NoNewline")) Console.Out.Write(text); else Console.Out.WriteLine(text); }
        finally { if (colors) Console.ResetColor(); }
    }

    private void Date(object? value)
    {
        if (value is null && Has("Date")) throw new RuntimeException("Cannot bind parameter 'Date' to the target. Exception setting \"Date\": \"Cannot convert null to type \"System.DateTime\".\"");
        var date = Has("UnixTimeSeconds") ? DateTimeOffset.FromUnixTimeSeconds((long)Ps.Convert(this["UnixTimeSeconds"], typeof(long))).LocalDateTime : value is null ? DateTime.Now : (DateTime)Ps.Convert(value, typeof(DateTime));
        int Part(string part, int lowest, int highest, int current)
        {
            if (!Has(part)) return current;
            var wanted = Number(part);
            return wanted >= lowest && wanted <= highest ? wanted : throw new RuntimeException($"Cannot validate argument on parameter '{part}'. The {wanted} argument is {(wanted < lowest ? $"less than the minimum allowed range of {lowest}" : $"greater than the maximum allowed range of {highest}")}. Supply an argument that is {(wanted < lowest ? $"greater than or equal to {lowest}" : $"less than or equal to {highest}")} and then try the command again.");
        }
        // Like PowerShell, a day that the month does not have moves into the next one.
        date = date.AddYears(Part("Year", 1, 9999, date.Year) - date.Year);
        date = date.AddMonths(Part("Month", 1, 12, date.Month) - date.Month);
        date = date.AddDays(Part("Day", 1, 31, date.Day) - date.Day);
        date = date.AddHours(Part("Hour", 0, 23, date.Hour) - date.Hour).AddMinutes(Part("Minute", 0, 59, date.Minute) - date.Minute).AddSeconds(Part("Second", 0, 59, date.Second) - date.Second);
        if (Has("Millisecond")) date = date.AddMilliseconds(Part("Millisecond", 0, 999, 0) - date.Millisecond).AddTicks(-(date.Ticks % TimeSpan.TicksPerMillisecond));
        if (On("AsUTC")) date = date.ToUniversalTime();
        if (Has("UFormat")) { Next.Write(UnixFormat(date, Ps.Str(this["UFormat"]))); return; }
        Next.Write(!Has("Format") ? date : Ps.Str(this["Format"]) switch
        {
            var name when name.Equals("FileDateUniversal", StringComparison.OrdinalIgnoreCase) => date.ToUniversalTime().ToString("yyyyMMdd'Z'", CultureInfo.InvariantCulture),
            var name when name.Equals("FileDateTimeUniversal", StringComparison.OrdinalIgnoreCase) => date.ToUniversalTime().ToString("yyyyMMdd'T'HHmmssffff'Z'", CultureInfo.InvariantCulture),
            var name when name.Equals("FileDate", StringComparison.OrdinalIgnoreCase) => date.ToString("yyyyMMdd", CultureInfo.InvariantCulture),
            var name when name.Equals("FileDateTime", StringComparison.OrdinalIgnoreCase) => date.ToString("yyyyMMddTHHmmssffff", CultureInfo.InvariantCulture),
            var format => date.ToString(format, CultureInfo.CurrentCulture)
        });
    }

    private static string UnixFormat(DateTime date, string format)
    {
        var result = new System.Text.StringBuilder();
        for (var index = format.StartsWith('+') ? 1 : 0; index < format.Length; index++)
        {
            if (format[index] != '%' || index + 1 == format.Length) { result.Append(format[index]); continue; }
            var pattern = format[++index] switch
            {
                'Y' => "yyyy", 'y' => "yy", 'm' => "MM", 'd' => "dd", 'H' => "HH", 'I' => "hh", 'M' => "mm", 'S' => "ss", 'A' => "dddd", 'a' => "ddd", 'B' => "MMMM", 'b' or 'h' => "MMM", 'p' => "tt",
                'T' or 'X' => "HH:mm:ss", 'R' => "HH:mm", 'r' => "hh:mm:ss tt", 'D' or 'x' => "MM/dd/yy", 'F' => "yyyy-MM-dd", 'c' => "ddd dd MMM yyyy HH:mm:ss", _ => null
            };
            result.Append(pattern is not null ? date.ToString(pattern, CultureInfo.CurrentCulture) : format[index] switch
            {
                's' => new DateTimeOffset(date).ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture), 'j' => date.DayOfYear.ToString("000", CultureInfo.InvariantCulture),
                'u' => (date.DayOfWeek == 0 ? 7 : (int)date.DayOfWeek).ToString(CultureInfo.InvariantCulture), 'w' => ((int)date.DayOfWeek).ToString(CultureInfo.InvariantCulture),
                'G' => ISOWeek.GetYear(date).ToString("0000", CultureInfo.InvariantCulture), 'g' => (ISOWeek.GetYear(date) % 100).ToString("00", CultureInfo.InvariantCulture),
                'V' => ISOWeek.GetWeekOfYear(date).ToString("00", CultureInfo.InvariantCulture), 'n' => "\n", 't' => "\t", '%' => "%", var other => throw RuntimeException.Unsupported($"Get-Date -UFormat %{other} is not supported in a compiled script.")
            });
        }
        return result.ToString();
    }

    private void Join(object? value)
    {
        foreach (var root in Ps.Items(value))
        {
            var path = Ps.Str(root);
            foreach (var child in Ps.Items(this["ChildPath"]).Concat(Has("AdditionalChildPath") ? Ps.Items(this["AdditionalChildPath"]) : Enumerable.Empty<object?>()))
                path = Native(path).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar + Native(Ps.Str(child)).TrimStart(Path.DirectorySeparatorChar);
            Next.Write(path);
        }
    }

    private static string Native(string path) => path.Replace(Path.DirectorySeparatorChar == '\\' ? '/' : '\\', Path.DirectorySeparatorChar);

    private void Split(string path)
    {
        // Both separators count on every system.
        var leaf = Path.GetFileName(Native(path).TrimEnd(Path.DirectorySeparatorChar));
        if (On("Leaf")) Next.Write(leaf.Length > 0 ? leaf : path);
        else if (On("LeafBase")) Next.Write(Path.GetFileNameWithoutExtension(leaf));
        else if (On("Extension")) Next.Write(Path.GetExtension(leaf));
        else
        {
            var native = Native(path).TrimEnd(Path.DirectorySeparatorChar);
            var root = Path.GetPathRoot(native) ?? "";
            var cut = native.LastIndexOf(Path.DirectorySeparatorChar);
            Next.Write(cut < 0 ? "" : cut < root.Length ? native.Length > root.Length ? root : "" : native[..cut]);
        }
    }

    private void Test(object? value)
    {
        foreach (var item in Ps.Items(value))
        {
            var path = Ps.Str(item);
            if (item is null) { Fail("The provided Path argument was null or an empty collection."); continue; }
            if (path.Length == 0) { Next.Write(Ps.False); continue; }
            if (path.StartsWith("env:", StringComparison.OrdinalIgnoreCase)) { Next.Write(Ps.Box(Environment.GetEnvironmentVariable(path[4..].TrimStart('\\', '/')) is not null)); continue; }
            if (Keys.Is(path))
            {
                Next.Write(Ps.Box(!(Has("PathType") && Ps.Str(this["PathType"]).Equals("Leaf", StringComparison.OrdinalIgnoreCase)) && OperatingSystem.IsWindows() && Keys.Open(path, Has("LiteralPath")).Select(static key => { key.Dispose(); return true; }).Any()));
                continue;
            }
            // A drive that no PowerShell has is just a path that is not there.
            if (path.IndexOf(':') is > 1 and var drive && !path.Contains("::", StringComparison.Ordinal) && !Array.Exists(new[] { "Cert", "WSMan", "Variable", "Function", "Alias", "Temp" }, known => known.Equals(path[..drive], StringComparison.OrdinalIgnoreCase))) { Next.Write(Ps.False); continue; }
            var kind = Has("PathType") ? Ps.Str(this["PathType"]) : "Any";
            var found = Has("LiteralPath") || !IsPattern(path) ? new[] { Full(path) } : Find(path, false, false).Select(static match => match.FullName);
            Next.Write(Ps.Box(found.Any(match => kind.Equals("Leaf", StringComparison.OrdinalIgnoreCase) ? File.Exists(match) : kind.Equals("Container", StringComparison.OrdinalIgnoreCase) ? Directory.Exists(match) : Path.Exists(match))));
        }
    }

    private void Content(object? value)
    {
        var encoding = Files.Encoding(this["Encoding"]);
        foreach (var (path, literal) in Paths(value))
        {
            var found = Find(path, literal, false);
            if (found.Count == 0 && !literal && IsPattern(path)) Fail(string.Format(Filtered, path));
            foreach (var item in found)
            {
                if (item is DirectoryInfo) { Fail($"Unable to get content because it is a directory: '{item.FullName}'. Please use 'Get-ChildItem' instead."); continue; }
                Attempt(() =>
                {
                    if (On("AsByteStream"))
                    {
                        if (On("Raw")) { Next.Write(File.ReadAllBytes(item.FullName)); return; }
                        // Only what is asked for is read, because files can be large.
                        using var file = new FileStream(item.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                        if (Has("Tail") && Number("Tail") < file.Length) file.Seek(-Number("Tail"), SeekOrigin.End);
                        for (var left = Has("TotalCount") ? Number("TotalCount") : long.MaxValue; left > 0 && file.ReadByte() is >= 0 and var part; left--) Next.Write((byte)part);
                        return;
                    }
                    if (On("Raw")) { Next.Write(File.ReadAllText(item.FullName, encoding)); return; }
                    var lines = File.ReadLines(item.FullName, encoding);
                    if (Has("TotalCount") && Number("TotalCount") >= 0) lines = lines.Take(Number("TotalCount"));
                    if (Has("Tail") && Number("Tail") >= 0) lines = lines.TakeLast(Number("Tail"));
                    foreach (var line in lines) Next.Write(line);
                });
            }
        }
    }

    private void Create()
    {
        // The compiler turns every other type name into a constructor call.
        var result = new PSCustomObject();
        if (this["Property"] is IDictionary table) foreach (DictionaryEntry entry in table) result[Ps.Str(entry.Key)] = entry.Value;
        Next.Write(result);
    }

    private void Member(object? target)
    {
        var added = new List<(string Name, object? Value)>();
        var custom = target as PSCustomObject ?? throw RuntimeException.Unsupported("Add-Member supports custom objects in a compiled script.");
        // With a name given as such, the first argument is the value.
        var named = Has("NotePropertyName");
        if (named) Single(this["NotePropertyName"]);
        // The kind may be a list with one item.
        var first = this["MemberType"];
        var listed = !named && first is IList;
        if (listed) first = first is IList { Count: 1 } only && only[0] is string text ? text : throw Listed();
        var kind = named ? "" : Ps.Str(first).ToLowerInvariant();
        // Without a kind, the first two arguments are a name and a value.
        var brief = Has("MemberType") && !Has("Value") && kind is not ("noteproperty" or "scriptproperty" or "scriptmethod" or "aliasproperty");
        if (brief && listed) throw Listed();
        if (!named && !brief) Single(this["Name"]);
        if ((Has("NotePropertyMembers") ? this["NotePropertyMembers"] : named ? null : first) is IDictionary table) foreach (DictionaryEntry entry in table) added.Add((Ps.Str(entry.Key), entry.Value));
        else if (named) added.Add((Ps.Str(this["NotePropertyName"]), Has("NotePropertyValue") ? this["NotePropertyValue"] : this["MemberType"]));
        else if (brief) added.Add((Ps.Str(this["MemberType"]), this[Has("NotePropertyValue") ? "NotePropertyValue" : "Name"]));
        else added.Add((Ps.Str(this["Name"]), kind switch
        {
            "" or "noteproperty" => this["Value"],
            "scriptproperty" => new PSCustomObject.Computed(null, this["Value"] as PsScriptBlock, this["SecondValue"] as PsScriptBlock),
            "scriptmethod" => this["Value"] as PsScriptBlock ?? throw new RuntimeException("The value of a script method must be a script block."),
            "aliasproperty" => new PSCustomObject.Computed(Ps.Str(this["Value"]), null, null),
            _ => throw RuntimeException.Unsupported($"Add-Member -MemberType {Ps.Str(this["MemberType"])} is not supported in a compiled script.")
        }));
        // The name can come from several parameters, and its value may be empty.
        if (added.Any(static item => item.Name.Length == 0)) throw new RuntimeException("Cannot add a member without a name.");
        foreach (var (label, value) in added)
            if ((custom.Has(label) || custom.Method(label) is not null) && !On("Force")) Fail($"Cannot add a member with the name \"{label}\" because a member with that name already exists. To overwrite the member anyway, add the Force parameter to your command.");
            else if (kind == "scriptmethod") custom.Add(label, (PsScriptBlock)value!); else custom.Note(label, value);
        if (On("PassThru")) Next.Write(target);

        // A list is no name, whatever it has.
        static void Single(object? name) { if (name is IList) throw Listed(); }
        static RuntimeException Listed() => new("Cannot convert the name of a member to the type 'System.String'. A name can't be a list.");
    }

    /// <summary>The function or script that runs this command.</summary>
    private string Caller()
    {
        for (var around = scope; around is not null; around = around.Parent) if (around.Invocation is { } invocation) return invocation.MyCommand.Name;
        return "";
    }

    private void WriteError(object? message)
    {
        var given = this["ErrorRecord"] as PsErrorRecord;
        var text = Ps.Str(message);
        var error = given?.Exception ?? this["Exception"] as Exception ?? new WriteErrorException(text);
        var category = Has("Category") ? (ErrorCategory)Ps.Convert(this["Category"], typeof(ErrorCategory))! : ErrorCategory.NotSpecified;
        var record = given ?? new PsErrorRecord(error, Has("ErrorId") ? Ps.Str(this["ErrorId"]) : Ps.TypeName(error.GetType()), category, this["TargetObject"]) { ErrorDetails = Has("Exception") && text.Length > 0 ? new(text) : null }.By("Write-Error", Caller());
        scope.Script.Fail(scope, Has("ErrorAction") ? Ps.Preference(this["ErrorAction"]) : null, record.ToString(), error, record);
    }
}

/// <summary>What Write-Error reports when it only gets a message.</summary>
internal sealed class WriteErrorException(string message) : SystemException(message);
