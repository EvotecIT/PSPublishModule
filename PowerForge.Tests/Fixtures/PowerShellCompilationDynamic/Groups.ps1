# What Group-Object says about its groups
function Show($Label, $Groups) { foreach ($g in @($Groups)) { "$Label $($g.Count) <$($g.Name)> $(@($g.Values).Count) $(($g.Values | ForEach-Object { if ($null -eq $_) { 'null' } else { "$($_.GetType().Name):$_" } }) -join ',')" } }
'q' | Group-Object | Format-Table -HideTableHeaders; 1, 1 | Group-Object -NoElement | Format-Table; 1..9 | Group-Object { 1 }
Show one (1, 1, 2 | Group-Object); (1, 1 | Group-Object).Values[0] + 1; Show none (1, 1 | Group-Object -NoElement); Show text ('a', 'A', 'b' | Group-Object)
$rows = [pscustomobject]@{ A = 1; B = 'x'; D = [datetime]'2024-01-02' }, [pscustomobject]@{ A = 1; B = 'y'; D = [datetime]'2024-01-02' }, [pscustomobject]@{ A = 1; B = 'x'; D = $null }
Show property ($rows | Group-Object A); Show two ($rows | Group-Object A, B); Show date ($rows | Group-Object D); $rows = $rows | Select-Object A, B; Show script ($rows | Group-Object { $_.A + 1 }); Show missing ($rows | Group-Object Nope); Show length ('aa', 'b', 'cc' | Group-Object Length)
Show list ([pscustomobject]@{ T = 1, 2 }, [pscustomobject]@{ T = 1, 2 } | Group-Object T); Show null ($null, $null, 1 | Group-Object); Show bool ($true, $false, $true | Group-Object); Show enum ([DayOfWeek]1, [DayOfWeek]1 | Group-Object)
$g = @($rows | Group-Object A, B)[0]; $g.Values[1]; $g.Values.Count; $g.Values -join '+'; ($rows | Group-Object A | Select-Object -ExpandProperty Values); $rows | Group-Object A, B | ForEach-Object { $_.Values[0] }; ($rows | Group-Object A | Select-Object Name, Values | ConvertTo-Json -Compress)
$rows | Group-Object A, B; $rows | Group-Object A -NoElement; $g | Select-Object * -ExcludeProperty Group | Format-List
($rows | Group-Object A -NoElement | ConvertTo-Json -Compress)
$rows | Group-Object A, B -NoElement | Format-Table; 1, 2, 1 | Group-Object | Select-Object Count, Name; ($rows | Group-Object A).PSObject.Properties.Name -join ','
1.5, 1.5 | Group-Object | ForEach-Object Name; 1.5, 'x' | Group-Object | ForEach-Object Name; [pscustomobject]@{ A = 1.5; B = [datetime]'2024-01-02' } | Group-Object A, B | ForEach-Object Name
[pscustomobject]@{ T = 1, 2 }, [pscustomobject]@{ T = 1, 3 }, [pscustomobject]@{ T = 1, 2 }, [pscustomobject]@{ T = 'a', 'b' }, [pscustomobject]@{ T = 'A', 'b' } | Group-Object T | ForEach-Object { "$($_.Count) $($_.Name)" }
@{ K = 1 }, @{ K = 1 } | Group-Object | ForEach-Object { "$($_.Count) $($_.Name)" }
1, 2, 1 | Group-Object | Out-String -Width 200
'a name that is far longer than twenty-five characters', 'b' | Group-Object
'a name that is far longer than twenty-five characters', 'b' | Group-Object -NoElement
$rows | Group-Object B | Sort-Object Count | Format-Table -AutoSize
'a name that is far longer than twenty-five characters', 'b' | Group-Object | Format-Table -AutoSize
