# Properties added to an expanded one, and wildcards in the names of properties
'-- expand with properties'
function Show($Item) { $names = @($Item.PSObject.Properties | Where-Object MemberType -eq NoteProperty | ForEach-Object Name); "$($Item.GetType().Name) $(($names | ForEach-Object { "$_=$($Item.$_)" }) -join ';')" }
$row = [pscustomobject]@{ Name = 'Ada'; Id = 7; Detail = [pscustomobject]@{ Age = 42 }; Tags = 'x', 'y'; Nums = 1, 2; None = $null; Table = @{ k = 1 }; Many = [pscustomobject]@{ V = 1 }, [pscustomobject]@{ V = 2 } }
$row | Select-Object -Property Name -ExpandProperty Detail | ForEach-Object { Show $_ }; Show $row.Detail
$row | Select-Object -Property Name, Id -ExpandProperty Many | ForEach-Object { Show $_ }
$row | Select-Object @{ n = 'Up'; e = { $_.Name.ToUpper() } } -ExpandProperty Many | ForEach-Object { Show $_ }
@($row | Select-Object Name -ExpandProperty None).Count; @($row | Select-Object -ExpandProperty None).Count; $row, $row | Select-Object -ExpandProperty Tags -Unique; $row, $row | Select-Object -ExpandProperty Tags -Last 1; $row | Select-Object -ExcludeProperty Name -ExpandProperty Tags
try { $row | Select-Object Age -ExpandProperty Detail -ErrorAction Stop | ForEach-Object { Show $_ } } catch { "E1 $_" }
$fresh = [pscustomobject]@{ Name = 'B'; Detail = [pscustomobject]@{ Name = 'inner'; Age = 1 } }; try { $fresh | Select-Object Name -ExpandProperty Detail -ErrorAction Stop | ForEach-Object { Show $_ } } catch { "E2 $_" }; $fresh | Select-Object Name -ExpandProperty Detail -ErrorAction SilentlyContinue | ForEach-Object { Show $_ }
$fresh | Select-Object * -ExpandProperty Detail -ErrorAction SilentlyContinue | ForEach-Object { Show $_ }; $fresh | Select-Object * -ExcludeProperty Name -ExpandProperty Detail -ErrorAction SilentlyContinue | ForEach-Object { Show $_ }
$all = 1..3 | ForEach-Object { [pscustomobject]@{ G = "g$_"; Items = @([pscustomobject]@{ I = $_ }, [pscustomobject]@{ I = $_ * 10 }) } }; $all | Select-Object G -ExpandProperty Items -First 2 | ForEach-Object { Show $_ }
$all | Select-Object Nope -ExpandProperty Items -First 1 | ForEach-Object { Show $_ }; try { $row | Select-Object Name -ExpandProperty Nope -ErrorAction Stop } catch { "E3 $_" }
$h = [pscustomobject]@{ A = 1; D = [pscustomobject]@{ Q = 1 } }; $null = $h | Select-Object A -ExpandProperty D; Show $h.D
'-- brackets'
$o = [pscustomobject]@{ A = 1; B = 2; CC = 3; 'x[1]' = 4 }
$o | Select-Object -Property '[AB]' | ForEach-Object { Show $_ }; $o | Select-Object '[!A]' | ForEach-Object { Show $_ }; $o | Select-Object '[A-C]*' | ForEach-Object { Show $_ }; $o | Select-Object 'x`[1`]' | ForEach-Object { Show $_ }; $o | Select-Object '[Z]' | ForEach-Object { Show $_ }; $o | Select-Object 'Z*' | ForEach-Object { Show $_ }
$o | Select-Object * -ExcludeProperty '[AB]' | ForEach-Object { Show $_ }; try { $o | Select-Object -ExpandProperty '[A]' -ErrorAction Stop } catch { "E4 $_" }; try { $o | Select-Object -ExpandProperty '[AB]' -ErrorAction Stop } catch { "E5 $_" }; try { $o | Select-Object -ExpandProperty 'C*' -ErrorAction Stop } catch { "E6 $_" }
$o | Format-List '[AB]'; $o | Format-Table '[AB]', C*; $o, $o | Sort-Object '[A]' | ForEach-Object A; $o | Select-Object 'x[1]' | ForEach-Object { Show $_ }; $o | Select-Object '?' | ForEach-Object { Show $_ }; $o | Select-Object 'A', '[AB]' -ErrorAction SilentlyContinue | ForEach-Object { Show $_ }
$f = [pscustomobject]@{ Name = 'B'; Id = 3; Detail = [pscustomobject]@{ Age = 1 }; L = 1, $null, 2; E = @() }
$f | Select-Object -ExcludeProperty Name -ExpandProperty Detail | ForEach-Object { ($_.PSObject.Properties | ForEach-Object Name) -join ',' }
@($f | Select-Object -ExpandProperty L).Count; @($f | Select-Object -ExpandProperty E).Count; @($f, $f | Select-Object -ExpandProperty L -Unique).Count
($o | Measure-Object '[C]*' -Sum).Sum
