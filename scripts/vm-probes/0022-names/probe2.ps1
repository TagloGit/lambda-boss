. \\Mac\serve\lb536b\lib.ps1
$ErrorActionPreference='Continue'
if(Get-Process excel -ErrorAction SilentlyContinue){ Get-Process excel | Stop-Process -Force; Start-Sleep 2 }
$x=New-Object -ComObject Excel.Application
$x.Visible=$true; $x.WindowState=-4137
$wb=$x.Workbooks.Add(); $ws=$wb.Worksheets.Item(1); $ws.Name='Case'
$ws2=$wb.Worksheets.Add([Type]::Missing,$ws); $ws2.Name='Other'; $ws.Activate()
$ws.Range('A1').Formula2='=SEQUENCE(10)'
Start-Sleep 1; Focus-Excel; Start-Sleep -Milliseconds 500

"== Q1 Name Box define: is it on the undo stack, and does the earlier edit survive under it?"
$ws.Range('C1').Select(); Focus-Excel; SK '7'; SKR '{ENTER}' 500
$ws.Range('A1:A10').Select(); Focus-Excel
NameBox 'spill'
"spill RefersTo: $(Try- { $wb.Names.Item('spill').RefersTo })"
Focus-Excel; SKR '^z' 600
"after 1st Ctrl+Z: spill=$(Try- { $wb.Names.Item('spill').RefersTo })  C1='$($ws.Range('C1').Formula2)'"
Focus-Excel; SKR '^z' 600
"after 2nd Ctrl+Z: C1='$($ws.Range('C1').Formula2)' (empty = edit under the define was still undoable)"

"== Q2 Name Box on the spill anchor alone"
$ws.Range('A1').Select(); Focus-Excel; NameBox 'anchor'
"anchor RefersTo: $(Try- { $wb.Names.Item('anchor').RefersTo })"

"== Q3 COM RefersTo rewrite, after a Name Box define and an edit"
$ws.Range('A1:A10').Select(); Focus-Excel; NameBox 'spill'
$ws.Range('C2').Select(); Focus-Excel; SK '4'; SKR '{ENTER}' 500
$wb.Names.Item('spill').RefersTo='=Case!$A$1#'
"spill after rewrite: $($wb.Names.Item('spill').RefersTo)  RefersToRange rows=$(Try- { $wb.Names.Item('spill').RefersToRange.Rows.Count })"
Focus-Excel; SKR '^z' 600
"after Ctrl+Z: C2='$($ws.Range('C2').Formula2)' spill=$($wb.Names.Item('spill').RefersTo) (4 + # = rewrite cleared undo)"

"== Q4 chart series follows a rename"
$null=$wb.Names.Add('pts','=Case!$A$1#')
$co=$ws.ChartObjects().Add(300,200,200,120); $s=$co.Chart.SeriesCollection().NewSeries()
$s.Values="='$($wb.Name)'!pts"
"before: $(Try- { $s.Formula })"
$wb.Names.Item('pts').Name='points'
"after: $(Try- { $co.Chart.SeriesCollection(1).Formula })"

"== Q5 rename to a cell-like name, a function name, an existing name"
$null=$wb.Names.Add('foo','=1')
$null=$wb.Names.Add('bar','=2')
$n=$wb.Names.Item('foo')
"  foo -> mp2: $(Try- { $n.Name='mp2'; 'no error' })  now '$($n.Name)'"
"  foo -> bar: $(Try- { $n.Name='bar'; 'no error' })  now '$($n.Name)'"
"  foo -> XLOOKUP: $(Try- { $n.Name='XLOOKUP'; 'no error' })  now '$($n.Name)'"
"  names: $(@($wb.Names | ? { $_.Name -notlike '_xl*' } | % { $_.Name }) -join ', ')"

"== Q6 sheet-scoped rename"
$null=$ws2.Names.Add('loc','=Other!$B$1:$B$3')
$null=$wb.Names.Add('loc','=Case!$A$1:$A$2')
$ws2.Range('A2').Formula2='=ROWS(loc)'; $ws.Range('H7').Formula2='=ROWS(loc)'; $ws.Range('H8').Formula2='=ROWS(Other!loc)'
$n=$ws2.Names.Item('loc')
"  sheet name object: '$($n.Name)' parent '$($n.Parent.Name)'"
"  set 'loc2': $(Try- { $n.Name='loc2'; 'no error' })  now '$($n.Name)'"
"  names: $(@($wb.Names | ? { $_.Name -notlike '_xl*' } | % { $_.Name }) -join ', ')"
"  Other!A2 $($ws2.Range('A2').Formula2)  Case!H7 $($ws.Range('H7').Formula2)  Case!H8 $($ws.Range('H8').Formula2)"

"== Q7 LET capture the other way, and Name.Name on a LAMBDA referenced in a LET"
$null=$wb.Names.Add('dbl','=LAMBDA(v, v*2)')
$ws.Range('H9').Formula2='=LET(twice,5,dbl(twice))'
$wb.Names.Item('dbl').Name='twice'
"  H9 $($ws.Range('H9').Formula2) = $($ws.Range('H9').Text)"

"== Q8 Names.Add on a protected structure, then defining over an existing name"
$null=$wb.Names.Add('over','=Case!$A$1:$A$3')
$null=$wb.Names.Add('over','=Case!$A$1#')
"  over: $($wb.Names.Item('over').RefersTo)"
"== done"
$wb.Saved=$true; $x.DisplayAlerts=$false; $x.Quit()
[Runtime.InteropServices.Marshal]::ReleaseComObject($x) | Out-Null
Start-Sleep 2
if(Get-Process excel -ErrorAction SilentlyContinue){ Get-Process excel | Stop-Process -Force }
