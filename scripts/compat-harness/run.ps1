param([int]$Version = 2, [string]$Dir = $PSScriptRoot, [string]$Filter = '', [string]$Cases = 'cases.jsonl', [string]$Tag = '', [string]$Names = 'names.jsonl')
$ErrorActionPreference = 'Stop'
$inv = [System.Globalization.CultureInfo]::InvariantCulture
$out = Join-Path $Dir "results$Tag-v$Version.jsonl"
if (Test-Path $out) { Remove-Item $out }
function Emit($o) { [IO.File]::AppendAllText($out, ($o | ConvertTo-Json -Compress -Depth 6) + "`n") }

function U($x) {
  if ($null -eq $x) { return '' }
  if ($x -is [System.Management.Automation.PSObject]) { $x = $x.psobject.BaseObject }
  if ($x -is [decimal] -or $x -is [long] -or $x -is [int]) { return [double]$x }
  if ($x -is [string] -or $x -is [bool] -or $x -is [double]) { return $x }
  return [string]$x
}
function Tag($v) {
  if ($null -eq $v) { return 'z:' }
  if ($v -is [int]) { return 'e:' + ($v -band 0xFFFF) }
  if ($v -is [double]) { return 'n:' + $v.ToString('R', $inv) }
  if ($v -is [bool]) { return 'b:' + $v }
  if ($v -is [string]) { return 's:' + $v }
  if ($v -is [array]) {
    $r = $v.GetLength(0); $c = 1; if ($v.Rank -gt 1) { $c = $v.GetLength(1) }
    $items = @(); foreach ($x in $v) { $items += (Tag $x) }
    return "a:${r}x${c}[" + ($items -join '|') + ']'
  }
  return 'o:' + $v.GetType().FullName
}

$build = (Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Office\ClickToRun\Configuration').VersionToReport
$xl = New-Object -ComObject Excel.Application
$xl.Visible = $false
$xl.DisplayAlerts = $false
$wb = $xl.Workbooks.Add()
$wb.CompatibilityVersion = $Version
Emit @{ kind = 'meta'; build = $build; requested = $Version; compat = $wb.CompatibilityVersion; accuracy = $wb.AccuracyVersion; calcver = $wb.CalculationVersion }
if ($wb.CompatibilityVersion -ne $Version) { $wb.Close($false); $xl.Quit(); throw "Asked for compatibility version $Version but the workbook reports $($wb.CompatibilityVersion)" }

# Inject names with a retry loop (dependency order), as the C# harness does.
$pending = New-Object System.Collections.ArrayList
foreach ($l in Get-Content (Join-Path $Dir $Names) -Encoding UTF8) { if ($l) { [void]$pending.Add(($l | ConvertFrom-Json)) } }
$injected = 0
while ($pending.Count -gt 0) {
  $done = @(); $lastErr = @{}
  foreach ($n in $pending) {
    try { [void]$wb.Names.Add($n.name, $n.formula); $done += $n; $injected++ } catch { $lastErr[$n.name] = $_.Exception.Message }
  }
  if ($done.Count -eq 0) {
    foreach ($n in $pending) { Emit @{ kind = 'inject-fail'; name = $n.name; err = $lastErr[$n.name] } }
    break
  }
  foreach ($d in $done) { $pending.Remove($d) }
}
Emit @{ kind = 'injected'; count = $injected }

function ReadCell($cell) {
  $res = @{}
  $res.formula2 = $cell.Formula2
  $res.spill = [bool]$cell.HasSpill
  if ($cell.HasSpill) {
    $sr = $cell.SpillingToRange
    $res.rows = $sr.Rows.Count; $res.cols = $sr.Columns.Count
    $vals = $sr.Value2
    $grid = @()
    for ($r = 1; $r -le $res.rows; $r++) { $row = @(); for ($c = 1; $c -le $res.cols; $c++) { $tg = Tag $vals[$r, $c]; if ($tg -eq 'z:') { $tx = $sr.Cells.Item($r, $c).Text; if ($tx) { $tg = 'nest:' + $tx } }; $row += $tg }; $grid += , $row }
    $res.cells = $grid
  } else {
    $res.rows = 1; $res.cols = 1
    $tg = Tag $cell.Value2; if ($tg -eq 'z:' -and $cell.Text) { $tg = 'nest:' + $cell.Text }; $res.cells = @(, @($tg))
  }
  $res.text = $cell.Text
  return $res
}

$probes = @(
  '=BYROW({"a,b";"c,d"},LAMBDA(r,TEXTSPLIT(r,",")))',
  '=SCAN(0,{1;2;3},LAMBDA(a,v,HSTACK(a+v,v)))',
  '=REDUCE(0,{1;2},LAMBDA(a,v,VSTACK(a,v)))'
)
$i = 0
foreach ($p in $probes) {
  $ws = $wb.Worksheets.Add(); $cell = $ws.Range('A1')
  try { $cell.Formula2 = $p; $xl.Calculate(); $r = ReadCell $cell; $r.kind = 'probe'; $r.id = "probe#$i"; $r.formula = $p; Emit $r }
  catch { Emit @{ kind = 'probe'; id = "probe#$i"; formula = $p; err = $_.Exception.Message } }
  $ws.Delete(); $i++
}

$sw = [Diagnostics.Stopwatch]::StartNew()
foreach ($l in Get-Content (Join-Path $Dir $Cases) -Encoding UTF8) {
  if (-not $l) { continue }
  $t = $l | ConvertFrom-Json
  if ($Filter -and $t.file -notlike "*$Filter*") { continue }
  $ws = $wb.Worksheets.Add()
  $r = @{ kind = 'case'; id = $t.id }
  try {
    if ($t.setup) {
      foreach ($sc in @($t.setup.cells)) {
        if ($null -eq $sc) { continue }
        $rg = $ws.Range([string]$sc.address)
        $v = $sc.values
        $r0 = $rg.Row; $c0 = $rg.Column
        if ($v -is [array]) { $grid = @(); foreach ($rw in $v) { $grid += , @($rw) } } else { $grid = @(, @($v)) }
        for ($a = 0; $a -lt $grid.Count; $a++) {
          $rowv = $grid[$a]
          for ($b = 0; $b -lt $rowv.Count; $b++) {
            $x = U $rowv[$b]
            $one = $ws.Cells.Item($r0 + $a, $c0 + $b)
            try {
              if ($x -is [string] -and $x.StartsWith('=')) { $one.Formula2 = [string]$x }
              elseif ($x -is [string]) { $one.Value2 = [string]$x }
              elseif ($x -is [bool]) { $one.Value2 = [bool]$x }
              else { $one.Value2 = [double]$x }
            } catch { throw ("setup " + $one.Address(0,0) + " <- [" + $x + "] " + $_.Exception.Message) }
          }
        }
      }
      foreach ($sn in @($t.setup.names)) {
        if ($null -eq $sn) { continue }
        $q = "'" + $ws.Name + "'"
        $rt = ([string]$sn.refers_to).Replace('{sheet}', $q)
        if (-not $rt.StartsWith('=')) { $rt = '=' + $q + '!' + $rt }
        [void]$ws.Names.Add([string]$sn.name, [string]$rt)
      }
    }
    $cell = $ws.Range('A1')
    $t0 = $sw.ElapsedMilliseconds
    $cell.Formula2 = [string]$t.formula
    $xl.Calculate()
    $r.ms = $sw.ElapsedMilliseconds - $t0
    $rc = ReadCell $cell
    foreach ($k in $rc.Keys) { $r[$k] = $rc[$k] }
  } catch { $r.err = $_.Exception.Message + ' @' + $_.InvocationInfo.ScriptLineNumber + ' ' + $_.InvocationInfo.Line.Trim() }
  Emit $r
  try { $ws.Delete() } catch {}
}
Emit @{ kind = 'done'; ms = $sw.ElapsedMilliseconds }
$wb.Close($false)
$xl.Quit()
[void][Runtime.InteropServices.Marshal]::ReleaseComObject($xl)
