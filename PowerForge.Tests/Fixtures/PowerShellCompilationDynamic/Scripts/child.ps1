param([int]$Number, [Parameter(ValueFromPipeline)]$In)
begin { "begin $Number $outer" }
process { "in $In" }
end { $script:own = 'child'; $outer = 'changed'; Show-Own; Get-Helped; if ($Number -eq 9) { throw 'nine' }; exit $Number; 'never' }
