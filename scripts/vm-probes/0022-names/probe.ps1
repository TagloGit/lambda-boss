. \\Mac\serve\lb536b\lib.ps1
$ErrorActionPreference='Continue'
"build: $((Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Office\ClickToRun\Configuration').VersionToReport)"
if(Get-Process excel -ErrorAction SilentlyContinue){ "Excel already running: stopping it (lock held)"; Get-Process excel | Stop-Process -Force; Start-Sleep 2 }
# Started by automation: no add-ins load, so every key below meets native Excel only.
$x=New-Object -ComObject Excel.Application
$x.Visible=$true; $x.WindowState=-4137
$wb=$x.Workbooks.Add(); $ws=$wb.Worksheets.Item(1); $ws.Name='Case'
$ws2=$wb.Worksheets.Add([Type]::Missing,$ws); $ws2.Name='Other'; $ws.Activate()
"addins loaded: $(@($x.AddIns2 | ? { $_.IsOpen } | % { $_.Name }) -join ', ')"
$ws.Range('A1').Formula2='=SEQUENCE(10)'
$ws.Range('E1').Value2='Down'; $ws.Range('F1').Value2='Yds'
for($i=2;$i -le 6;$i++){ $ws.Cells.Item($i,5).Value2=$i; $ws.Cells.Item($i,6).Value2=$i*10 }
$lo=$ws.ListObjects.Add(1,$ws.Range('E1:F6'),$null,1); $lo.Name='j'
Start-Sleep 1; Focus-Excel; Start-Sleep -Milliseconds 500
"fg: $(FgTitle)"

"== U0 control: does a COM Select clear undo?"
$ws.Range('C1').Select(); Focus-Excel; SK '5'; SKR '{ENTER}' 500
"C1 after typing: '$($ws.Range('C1').Formula2)'"
$ws.Range('A1:A10').Select(); Focus-Excel
SKR '^z' 600
"C1 after COM select + Ctrl+Z: '$($ws.Range('C1').Formula2)' (empty = COM select keeps undo)"

"== P1 Name Box on a selected spill (A1:A10)"
$ws.Range('C1').Select(); Focus-Excel; SK '7'; SKR '{ENTER}' 500
$ws.Range('A1:A10').Select(); Focus-Excel
NameBox 'sp'
Shot 'p1-namebox-spill'
"sp RefersTo: $(Try- { $wb.Names.Item('sp').RefersTo })  count=$($wb.Names.Count)"
"selection after define: $($x.Selection.Address())"
"== P2 does a Name Box define clear Excel's undo? (C1=7 typed before the define)"
Focus-Excel; SKR '^z' 600
"C1 after Ctrl+Z: '$($ws.Range('C1').Formula2)' (empty = undo survived the Name Box define; 7 = cleared or the undo hit the name)"
"sp still defined: $(Try- { $wb.Names.Item('sp').RefersTo })"
Shot 'p2-after-undo'

"== P3 Name Box on the spill anchor alone, and on a Table column body"
$ws.Range('A1').Select(); Focus-Excel; NameBox 'sp1'
"sp1 RefersTo: $(Try- { $wb.Names.Item('sp1').RefersTo })"
$ws.Range('E2:E6').Select(); Focus-Excel; NameBox 'downs'
"downs RefersTo: $(Try- { $wb.Names.Item('downs').RefersTo })"
$ws.Range('E1:E6').Select(); Focus-Excel; NameBox 'downsAll'
"downsAll RefersTo: $(Try- { $wb.Names.Item('downsAll').RefersTo })"

"== P4 does a COM Names.Add clear undo?"
$ws.Range('C3').Select(); Focus-Excel; SK '9'; SKR '{ENTER}' 500
$null=$wb.Names.Add('cm','=Case!$A$1#')
Focus-Excel; SKR '^z' 600
"C3 after COM Names.Add + Ctrl+Z: '$($ws.Range('C3').Formula2)' (9 = COM write cleared undo)"
"== P4b does a COM RefersTo write clear undo?"
$ws.Range('C4').Select(); Focus-Excel; SK '4'; SKR '{ENTER}' 500
$wb.Names.Item('sp').RefersTo='=Case!$A$1#'
Focus-Excel; SKR '^z' 600
"C4 after COM RefersTo write + Ctrl+Z: '$($ws.Range('C4').Formula2)'  sp now $($wb.Names.Item('sp').RefersTo)"

"== P5 rename follows (Name.Name)"
$null=$wb.Names.Add('mp','=Case!$A$1#')
$ws.Range('H1').Formula2='=SUM(mp)'
$ws2.Range('A1').Formula2='=ROWS(mp)'
$null=$wb.Names.Add('mp2','=mp*2')
$null=$wb.Names.Add('fmp','=LAMBDA(x, x+ROWS(mp))')
$ws.Range('H2').Formula2='=fmp(1)'
$ws.Range('H3').Formula2='=LET(y,1,mp+y)'
$ws.Range('H4').Formula2='=ROWS(INDIRECT("mp"))'
$ws.Range('H5').Formula2='=LET(mp,5,mp+1)'
$ws.Range('H6').Formula2='=MAP(mp,LAMBDA(mp,mp*2))'
$fc=$ws.Range('J1:J10').FormatConditions.Add(2,[Type]::Missing,'=J1>MAX(mp)')
$ws.Range('K1').Validation.Add(3,1,1,'=mp')
$co=$ws.ChartObjects().Add(300,200,200,120); $s=$co.Chart.SeriesCollection().NewSeries()
$s.Values="='$($wb.Name)'!mp"
"before: H1=$($ws.Range('H1').Formula2) Other!A1=$($ws2.Range('A1').Formula2) series=$(Try- { $s.Formula })"
$wb.Names.Item('mp').Name='map'
"after mp->map:"
"  H1 $($ws.Range('H1').Formula2) = $($ws.Range('H1').Value2)"
"  Other!A1 $($ws2.Range('A1').Formula2)"
"  mp2 $($wb.Names.Item('mp2').RefersTo)"
"  fmp $($wb.Names.Item('fmp').RefersTo)"
"  H2 $($ws.Range('H2').Formula2) = $($ws.Range('H2').Value2)"
"  H3 $($ws.Range('H3').Formula2)"
"  H4 $($ws.Range('H4').Formula2) = $($ws.Range('H4').Text)"
"  H5 (LET mp shadows) $($ws.Range('H5').Formula2)"
"  H6 (LAMBDA param mp) $($ws.Range('H6').Formula2)"
"  CF $(Try- { $ws.Range('J1:J10').FormatConditions.Item(1).Formula1 })"
"  DV $(Try- { $ws.Range('K1').Validation.Formula1 })"
"  series $(Try- { $s.Formula })"
"== P6 capture: rename map -> y where H3 is =LET(y,1,map+y)"
$r=Try- { $wb.Names.Item('map').Name='y'; 'ok' }
"  rename result: $r"
"  H3 $($ws.Range('H3').Formula2) = $($ws.Range('H3').Value2)"
"  H1 $($ws.Range('H1').Formula2)"
"  names: $(@($wb.Names | % { $_.Name }) -join ', ')"
"== P6b rename to an existing name / function name / cell-like"
"  y -> mp2: $(Try- { $wb.Names.Item('y').Name='mp2'; 'ok' })"
"  y -> SUM: $(Try- { $wb.Names.Item('y').Name='SUM'; 'ok' })"
"  y -> AB12: $(Try- { $wb.Names.Item('y').Name='AB12'; 'ok' })"
"  names: $(@($wb.Names | % { $_.Name }) -join ', ')"

"== P7 sheet-scoped rename"
$null=$ws2.Names.Add('loc','=Other!$B$1:$B$3')
$null=$wb.Names.Add('loc','=Case!$A$1:$A$2')
$ws2.Range('A2').Formula2='=ROWS(loc)'; $ws.Range('H7').Formula2='=ROWS(loc)'
$ws2.Range('A3').Formula2='=ROWS(Case!A1:A3)'
$n=$wb.Names | ? { $_.Name -eq 'Other!loc' } | Select -First 1
"  Other!loc found: $([bool]$n)"
if($n){ $n.Name='loc2' }
"  names: $(@($wb.Names | % { $_.Name }) -join ', ')"
"  Other!A2 $($ws2.Range('A2').Formula2)   Case!H7 $($ws.Range('H7').Formula2)"

"== P8 protected sheet / workbook"
$ws.Protect()
"  protected sheet: Names.Add $(Try- { $null=$wb.Names.Add('pn','=Case!$A$1#'); 'ok' })  rename $(Try- { $wb.Names.Item('pn').Name='pn2'; 'ok' })"
$ws.Unprotect()
$wb.Protect('',$true)
"  protected structure: Names.Add $(Try- { $null=$wb.Names.Add('pw','=Case!$A$1#'); 'ok' })  rename $(Try- { $wb.Names.Item('pn2').Name='pn3'; 'ok' })"
$wb.Unprotect('')

"== P9 keys free in native Excel: Ctrl+Shift+N, Ctrl+Shift+R"
$ws.Range('C10').Value2='keep'; $ws.Range('C10').Select(); Focus-Excel; Start-Sleep -Milliseconds 300
$before=(XlWins) -join ' | '
SKR '^+n' 1200
"  after Ctrl+Shift+N: fg='$(FgTitle)' wins=$((XlWins) -join ' | ') C10='$($ws.Range('C10').Formula2)' sel=$($x.Selection.Address()) books=$($x.Workbooks.Count)"
Shot 'p9-ctrlshiftn'
SKR '{ESC}' 300
SKR '^+r' 1200
"  after Ctrl+Shift+R: fg='$(FgTitle)' wins=$((XlWins) -join ' | ') C10='$($ws.Range('C10').Formula2)' sel=$($x.Selection.Address())"
Shot 'p9-ctrlshiftr'
SKR '{ESC}' 300
"  before: $before"
SKR '^{F3}' 1500
"  after Ctrl+F3: fg='$(FgTitle)'"
Shot 'p9-ctrlf3'
SKR '{ESC}' 500
"  fg after Esc: '$(FgTitle)'"
"== done"
$wb.Saved=$true
$x.DisplayAlerts=$false
$x.Quit()
[Runtime.InteropServices.Marshal]::ReleaseComObject($x) | Out-Null
Start-Sleep 2
if(Get-Process excel -ErrorAction SilentlyContinue){ "excel still running: stopping"; Get-Process excel | Stop-Process -Force }
