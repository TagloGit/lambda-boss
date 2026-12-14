. \\Mac\serve\lb536b\lib.ps1
$ErrorActionPreference='Continue'
if(Get-Process excel -ErrorAction SilentlyContinue){ Get-Process excel | Stop-Process -Force; Start-Sleep 2 }
$x=New-Object -ComObject Excel.Application
$x.Visible=$true; $x.WindowState=-4137
$wb=$x.Workbooks.Add(); $ws=$wb.Worksheets.Item(1); $ws.Name='Case'
$ws2=$wb.Worksheets.Add([Type]::Missing,$ws); $ws2.Name='Other'; $ws.Activate()
$ws.Range('A1').Formula2='=SEQUENCE(10)'
Start-Sleep 2
function Fg { for($i=0;$i -lt 10;$i++){ Focus-Excel; Start-Sleep -Milliseconds 200; if((FgTitle) -like '*Excel*'){ return } }; "  !! could not focus Excel (fg '$(FgTitle)')" }
function Typ([string]$cell,[string]$v){ $ws.Range($cell).Select(); Fg; SK $v; SKR '{ENTER}' 700; "  typed $cell -> '$($ws.Range($cell).Formula2)'" }
function Names { @($wb.Names | ? { $_.Name -notlike '_xl*' } | % { "$($_.Name)=$($_.RefersTo)" }) -join '; ' }
function Z([string]$t){ Fg; SKR '^z' 900; "  [$t] names: $(Names)  C1='$($ws.Range('C1').Formula2)' C2='$($ws.Range('C2').Formula2)' C3='$($ws.Range('C3').Formula2)'" }

"== S1 Name Box define then Ctrl+Z twice"
Typ 'C1' '7'
$ws.Range('A1:A10').Select(); Fg; NameBox 'spill' | Out-Null
"  after define: $(Names)"
Z 'Ctrl+Z 1'; Z 'Ctrl+Z 2'

"== S2 COM RefersTo rewrite between edits"
Typ 'C1' '1'
$ws.Range('A1:A10').Select(); Fg; NameBox 'spill' | Out-Null
Typ 'C2' '2'
$wb.Names.Item('spill').RefersTo='=Case!$A$1#'
"  after COM rewrite: $(Names)"
Z 'Ctrl+Z 1'; Z 'Ctrl+Z 2'; Z 'Ctrl+Z 3'

"== S3 COM Names.Add between edits"
Typ 'C3' '3'
$null=$wb.Names.Add('extra','=Case!$A$1#')
"  after COM add: $(Names)"
Z 'Ctrl+Z 1'; Z 'Ctrl+Z 2'

"== S4 COM rename between edits"
Typ 'C3' '9'
$wb.Names.Item('extra').Name='extraTwo'
"  after COM rename: $(Names)"
Z 'Ctrl+Z 1'; Z 'Ctrl+Z 2'

"== S5 sheet-scoped rename (non-cell-like)"
$null=$ws2.Names.Add('loc','=Other!$B$1:$B$3')
$ws2.Range('A2').Formula2='=ROWS(loc)'
$n=$ws2.Names.Item('loc')
"  set 'place': $(Try- { $n.Name='place'; 'no error' })  now '$($n.Name)'  A2 $($ws2.Range('A2').Formula2)"
"== done"
$wb.Saved=$true; $x.DisplayAlerts=$false; $x.Quit()
[Runtime.InteropServices.Marshal]::ReleaseComObject($x) | Out-Null
Start-Sleep 2
if(Get-Process excel -ErrorAction SilentlyContinue){ Get-Process excel | Stop-Process -Force }
