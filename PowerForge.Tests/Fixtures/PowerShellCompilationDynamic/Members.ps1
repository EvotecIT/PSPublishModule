# Members that Add-Member gives to an object, and objects in lists and text.
$o = [pscustomobject]@{ First = 'Ada'; Last = 'L'; N = 2 }
$o | Add-Member ScriptProperty Full { "$($this.First) $($this.Last)" }
$o | Add-Member -MemberType ScriptMethod -Name Times -Value { param($By, $Plus = 0) $this.N * $By + $Plus }
$o | Add-Member -MemberType ScriptProperty -Name Half -Value { $this.N / 2 } -SecondValue { $this.N = $args[0] * 2 }
$o | Add-Member AliasProperty Given First
$o | Add-Member -NotePropertyMembers @{ Extra = 'e' }
$o | Add-Member Plain 'p'
$o.Full; $o.Times(5); $o.Times(5, 1); $o.Half; $o.Half = 7; $o.N; $o.Given; $o.Extra; $o.Plain
$o.First = 'Bo'; $o.Full; $o.Given = 'Cy'; $o.First
try { $o.Full = 'x' } catch { "$_" }
$o | Select-Object Full, Half | Format-Table; $o | Format-List; ($o | ConvertTo-Json -Compress); $o
$o.PSObject.Properties.Name -join ','; ($o | Select-Object *).Full; $o | ForEach-Object Times 3; $o | Where-Object Half -gt 1 | ForEach-Object Full
$o.PSObject.Properties['Full'].Value
$many = 1..3 | ForEach-Object { [pscustomobject]@{ V = $_ } | Add-Member ScriptProperty Sq { $this.V * $this.V } -PassThru }
($many | Measure-Object Sq -Sum).Sum; $many.Sq -join ','; $many | Sort-Object Sq -Descending | Select-Object -First 1 -ExpandProperty V; $many | Export-Csv t.csv; Get-Content t.csv; Remove-Item t.csv
$p = [pscustomobject]@{ a = 1 }; $m = [pscustomobject]@{ a = 1 } | Add-Member ScriptMethod ToString { 'mine' } -Force -PassThru
$p, $m -join ','; "$p"; "$m"; "$($p, $m)"; $m -join ','; @($p) -join ','; (@{ a = 1 }, $p) -join ','; [string]($p, 1); [string]::Join(',', @($p, 1)); $p, $null, 1 -join ','
$v = 1.5; $v -join '|'; -join $v; [datetime]'2020-01-02' -join '|'; $l = [Collections.Generic.List[double]]::new(); $l.Add(1.5); $l -join '|'
$c = $o.PSObject.Copy(); $c.First = 'Copy'; "$($c.Full) $($o.Full)"
$bad = [pscustomobject]@{} | Add-Member ScriptProperty Boom { throw 'inside' } -PassThru; "[$($bad.Boom)]"; try { $o.Nope(1) } catch { "$_" }
$o | Add-Member Full 'again' -ErrorVariable e -ErrorAction SilentlyContinue; "$e"; $o | Add-Member Full 'forced' -Force; $o.Full
function New-Thing($Name) { $t = [pscustomobject]@{ Name = $Name }; $t | Add-Member ScriptMethod Hello { "hi $($this.Name) $($args.Count)" }; $t | Add-Member ScriptMethod Twice { $this.Hello(1) + $this.Hello() }; $t }
(New-Thing Z).Twice(); (New-Thing Q).Hello('a', 'b')
