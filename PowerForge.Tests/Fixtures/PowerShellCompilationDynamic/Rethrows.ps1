# What a bare throw throws again
try { try { throw 'original' } catch { $_ = 'changed'; throw } } catch { "1 $($_.Exception.Message)" }
try { try { throw 'original' } catch { try { throw 'inner' } catch { }; throw } } catch { "2 $($_.Exception.Message)" }
try { try { throw 'original' } catch { try { throw 'inner' } catch { throw } } } catch { "3 $($_.Exception.Message)" }
function Again { throw }
try { try { throw 'original' } catch { Again } } catch { "4 $($_.Exception.Message)" }
try { try { throw 'original' } catch { & { throw } } } catch { "5 $($_.Exception.Message)" }
try { try { throw 'original' } catch { 1 | ForEach-Object { throw } } } catch { "6 $($_.Exception.Message)" }
try { throw } catch { "7 $($_.Exception.Message)" }
try { try { [int]::Parse('x') } catch [FormatException] { $_ = 1; throw } } catch [FormatException] { "8 $($_.Exception.GetType().Name)" }
try { foreach ($i in 1..2) { try { throw "loop $i" } catch { if ($i -eq 2) { $_ = 'x'; throw } } } } catch { "9 $($_.Exception.Message)" }
try { try { throw 'original' } catch { try { 'x' } finally { $_ = 'y' }; throw } } catch { "10 $($_.Exception.Message)" }
try { try { throw 'done' } catch { }; throw } catch { "11 $($_.Exception.Message)" }
try { try { throw 'original' } catch { $_ = $null; throw } } catch { "12 $($_.Exception.Message)" }
try { try { throw 'original' } catch { switch (1) { 1 { throw } } } } catch { "13 $($_.Exception.Message)" }
function Inside { try { throw 'mine' } catch { $_ = 'other'; throw } }
try { Inside } catch { "14 $($_.Exception.Message)" }
try { try { throw 'original' } catch { . { throw } } } catch { "15 $($_.Exception.Message)" }
& { trap { "16 $($_.Exception.Message)"; continue }; throw 'trapped'; '17 after' }
try { & { trap { $_ = 'changed'; throw }; throw 'trapped' } } catch { "18 $($_.Exception.Message)" }
try { & { trap { throw }; [int]::Parse('x') } } catch { "19 $($_.Exception.GetType().Name)" }
$later = $null; try { throw 'original' } catch { $later = { throw } }
try { & $later } catch { "20 $($_.Exception.Message)" }
try { throw 'outer' } catch { try { & $later } catch { "21 $($_.Exception.Message)" } }
