. \\Mac\serve\lb536b\lib.ps1
$ErrorActionPreference='Continue'
if(Get-Process excel -ErrorAction SilentlyContinue){ Get-Process excel | Stop-Process -Force; Start-Sleep 2 }
$x=New-Object -ComObject Excel.Application
$x.Visible=$true; $x.WindowState=-4137
$wb=$x.Workbooks.Add(); $ws=$wb.Worksheets.Item(1); $ws.Name='Case'
$ws2=$wb.Worksheets.Add([Type]::Missing,$ws); $ws2.Name='Other'; $ws.Activate()
$ws.Range('A1').Formula2='=SEQUENCE(10)'
Start-Sleep 1; Focus-Excel; Start-Sleep -Milliseconds 500
function UndoList { try { $c=$x.CommandBars.FindControl(1,128); $n=$c.ListCount; $l=@(); for($i=1;$i -le $n;$i++){ $l+=$c.List($i) }; "[$n] " + ($l -join ' | ') } catch { "undo list unreadable: $($_.Exception.Message)" } }
function Names { @($wb.Names | ? { $_.Name -notlike '_xl*' } | % { "$($_.Name)=$($_.RefersTo)" }) -join '; ' }
function State([string]$t){ Start-Sleep -Milliseconds 400; "  [$t] undo: $(UndoList)"; "     names: $(Names)  C1='$($ws.Range('C1').Formula2)' C2='$($ws.Range('C2').Formula2)'" }

"== R1 stack after: type C1, Name Box define, type C2, COM RefersTo rewrite, COM Names.Add"
State 'start'
$ws.Range('C1').Select(); Focus-Excel; SK '7'; SKR '{ENTER}' 600; State 'typed C1'
$ws.Range('A1:A10').Select(); Focus-Excel; NameBox 'spill' | Out-Null; State 'Name Box define'
$ws.Range('C2').Select(); Focus-Excel; SK '4'; SKR '{ENTER}' 600; State 'typed C2'
$wb.Names.Item('spill').RefersTo='=Case!$A$1#'; State 'COM RefersTo rewrite'
$null=$wb.Names.Add('cm','=Case!$A$1#'); State 'COM Names.Add'
$wb.Names.Item('cm').Name='cm2'; State 'COM rename'
Focus-Excel; SKR '^z' 800; State 'Ctrl+Z 1'
Focus-Excel; SKR '^z' 800; State 'Ctrl+Z 2'
Focus-Excel; SKR '^z' 800; State 'Ctrl+Z 3'
Focus-Excel; SKR '^z' 800; State 'Ctrl+Z 4'

"== R2 sheet-scoped rename forms"
$null=$ws2.Names.Add('loc','=Other!$B$1:$B$3')
$ws2.Range('A2').Formula2='=ROWS(loc)'
$n=$ws2.Names.Item('loc')
"  set 'Other!loc2': $(Try- { $n.Name='Other!loc2'; 'no error' })  now '$($n.Name)'  A2 $($ws2.Range('A2').Formula2)"

"== R3 chart series after rename"
$null=$wb.Names.Add('pts','=Case!$A$1#')
$co=$ws.ChartObjects().Add(300,200,200,120); $ch=$co.Chart; $s=$ch.SeriesCollection().NewSeries()
$s.Values="='$($wb.Name)'!pts"
"  before: $(Try- { $ch.SeriesCollection(1).Formula })"
$wb.Names.Item('pts').Name='points'
Start-Sleep 1
"  after: '$(Try- { $ch.SeriesCollection(1).Formula })'  count=$($ch.SeriesCollection().Count)  vals=$(Try- { @($ch.SeriesCollection(1).Values).Count })"
"== done"
$wb.Saved=$true; $x.DisplayAlerts=$false; $x.Quit()
[Runtime.InteropServices.Marshal]::ReleaseComObject($x) | Out-Null
Start-Sleep 2
if(Get-Process excel -ErrorAction SilentlyContinue){ Get-Process excel | Stop-Process -Force }
