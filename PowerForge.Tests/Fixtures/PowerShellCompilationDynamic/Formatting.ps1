# Format-Table, Format-List, Out-String and the default tables and lists.
$a = @([pscustomobject]@{ Name = 'one'; Val = 1; Ok = $true }, [pscustomobject]@{ Name = 'two two'; Val = 22; Ok = $false })
$a | Format-Table; $a | Format-Table -AutoSize; $a | Format-Table name, Val; $a | Format-Table Name, @{ n = 'Dbl'; e = { $_.Val * 2 } }, @{ Label = 'F'; Expression = { $_.Val / 3 }; FormatString = 'F3' }, @{ n = 'R'; e = 'Name'; Align = 'Right' }
$a | Format-Table -HideTableHeaders; 'text'; $a; 'inside'; [pscustomobject]@{ A = 1; B = 2; C = 3; D = 4; E = 5; F = 'x' } | Format-Table; [pscustomobject]@{ A = 1; B = 2; C = 3; D = 4; E = 5; F = 6; G = 7; H = 8; I = 9; J = 10; K = 11; L = 12 } | Format-Table
$a | Format-Table | Out-String; ($a | Out-String).Trim(); 'z' | Out-String; $a | Format-Table Name, Nope; $a | Format-Table *; @{ k = 1 } | Format-Table; $a | Format-Table -GroupBy Ok; 1, 2 | Format-Table
$a | Format-List; $a | Format-List Name; $a | Format-List *; [ordered]@{ k = 1; z = 2 } | Format-List; 'x' | Format-List; $t = $a | Format-Table; $t
[pscustomobject]@{ T = ('word ' * 40).Trim(); N = 1 } | Format-Table -Wrap; ([pscustomobject]@{ T = ('x' * 200); N = 1 } | Format-Table | Out-String).Replace([string][char]0x2026, '...'); [pscustomobject]@{ N = $null; D = 1.5; L = @(1, 2) } | Format-Table; @() | Format-Table; $null | Format-Table
[pscustomobject]@{ B = $true; D = [datetime]'2026-01-02'; C = [char]'x' }, [pscustomobject]@{ B = $false; D = 1; C = 'yy' } | Format-Table; [pscustomobject]@{ E = [DayOfWeek]::Monday; T = 'zzzzzzzz'; M = 1234567.891; F = [float]1.25 }, [pscustomobject]@{ E = 1; T = ''; M = [decimal]1.5; F = 2 } | Format-Table
[pscustomobject]@{ N = 1; T = ('word1 longerword ' * 20).Trim(); Z = 'end' } | Format-Table -Wrap; [pscustomobject]@{ N = 1; T = "a`nb" } | Format-Table -Wrap; [pscustomobject]@{ N = 1; T = "a`nb" } | Format-List; [pscustomobject]@{ G = [guid]::Empty; S = [timespan]::FromHours(1); A = @(); L = @(1.5, 'x') } | Format-Table; [pscustomobject]@{ Text = ('abcde ' * 30) } | Format-List; [pscustomobject]@{ D = 1.256; X = @{ a = 1.5 } } | Format-List
[pscustomobject]@{ a = 1.256; Flag = $true; When = [datetime]'2026-01-02' }; [pscustomobject]@{ a = 2; Flag = $false; When = $null }
$n = 0; [pscustomobject]@{N=1} | Format-Table @{Name='X';Expression={$script:n++;$script:n}} | Out-String
# Some languages keep words together when a long text continues on the next line.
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
