Add-Type -AssemblyName System.Windows.Forms
Add-Type -Namespace W -Name N -MemberDefinition @'
[DllImport("user32.dll")] public static extern bool SetForegroundWindow(System.IntPtr h);
[DllImport("user32.dll")] public static extern System.IntPtr GetForegroundWindow();
[DllImport("user32.dll")] public static extern int GetWindowThreadProcessId(System.IntPtr h,out int pid);
[DllImport("user32.dll")] public static extern bool ShowWindow(System.IntPtr h,int c);
[DllImport("user32.dll",CharSet=CharSet.Unicode)] public static extern int GetWindowText(System.IntPtr h, System.Text.StringBuilder s, int n);
'@
$O='\\Mac\serve\lb536b'
function FgTitle { $sb=New-Object Text.StringBuilder 256; [void][W.N]::GetWindowText([W.N]::GetForegroundWindow(),$sb,256); $sb.ToString() }
function Xl { try { [Runtime.InteropServices.Marshal]::GetActiveObject('Excel.Application') } catch { $null } }
function Focus-Excel { $fp=0; [void][W.N]::GetWindowThreadProcessId([W.N]::GetForegroundWindow(),[ref]$fp); $xp=Get-Process excel -ErrorAction SilentlyContinue; if($xp.Id -contains $fp){return}; $p=$xp | Where-Object MainWindowHandle -ne 0 | Select -First 1; if($p){[void][W.N]::SetForegroundWindow($p.MainWindowHandle)} }
$me=Get-Process -Id $PID; if($me.MainWindowHandle -ne 0){ [void][W.N]::ShowWindow($me.MainWindowHandle,6) }
Get-Process | Where-Object { $_.ProcessName -match 'WindowsTerminal|conhost|powershell' -and $_.MainWindowHandle -ne 0 } | % { [void][W.N]::ShowWindow($_.MainWindowHandle,6) }
Add-Type -TypeDefinition @'
using System; using System.Collections.Generic; using System.Text; using System.Runtime.InteropServices;
public static class WL {
 public delegate bool EP(IntPtr h, IntPtr l);
 [DllImport("user32.dll")] static extern bool EnumWindows(EP cb, IntPtr l);
 [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
 [DllImport("user32.dll")] static extern int GetWindowThreadProcessId(IntPtr h, out int pid);
 [DllImport("user32.dll", CharSet=CharSet.Unicode)] static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
 [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
 public static List<KeyValuePair<IntPtr,string>> Of(int pid){ var r=new List<KeyValuePair<IntPtr,string>>(); EnumWindows((h,l)=>{ int p; GetWindowThreadProcessId(h,out p); if(p==pid && IsWindowVisible(h)){ var sb=new StringBuilder(256); GetWindowText(h,sb,256); r.Add(new KeyValuePair<IntPtr,string>(h,sb.ToString())); } return true; }, IntPtr.Zero); return r; }
}
'@
function XlWins { $p=Get-Process excel -ErrorAction SilentlyContinue | Select -First 1; if($p){ [WL]::Of($p.Id) | % { "$($_.Key) '$($_.Value)'" } } }
function Focus-Title([string]$pat){ $p=Get-Process excel | Select -First 1; $w=[WL]::Of($p.Id) | ? { $_.Value -like $pat } | Select -First 1; if($w){ [void][WL]::SetForegroundWindow($w.Key); return $true } $false }
Add-Type -AssemblyName System.Drawing
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
function Shot([string]$name){ $b=[Windows.Forms.SystemInformation]::VirtualScreen; $bmp=New-Object Drawing.Bitmap $b.Width,$b.Height; $g=[Drawing.Graphics]::FromImage($bmp); $g.CopyFromScreen($b.Left,$b.Top,0,0,$bmp.Size); $bmp.Save("$O\$name.png"); $g.Dispose(); $bmp.Dispose() }
Add-Type -Namespace W -Name M -MemberDefinition @'
[DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
[DllImport("user32.dll")] public static extern void mouse_event(uint f, uint dx, uint dy, uint d, System.UIntPtr e);
[DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
'@
[void][W.M]::SetProcessDPIAware()
function ClickXY([int]$x,[int]$y){ [void][W.M]::SetCursorPos($x,$y); Start-Sleep -Milliseconds 120; [W.M]::mouse_event(2,0,0,0,[UIntPtr]::Zero); Start-Sleep -Milliseconds 60; [W.M]::mouse_event(4,0,0,0,[UIntPtr]::Zero); Start-Sleep -Milliseconds 200 }
function UiWin([string]$name){ $root=[Windows.Automation.AutomationElement]::RootElement; $c=$root.FindAll('Children',[Windows.Automation.Condition]::TrueCondition); foreach($w in $c){ if($w.Current.Name -like $name){ return $w } }; foreach($p in @(Get-Process excel -ErrorAction SilentlyContinue)){ foreach($kv in [WL]::Of($p.Id)){ if($kv.Value -like $name){ try { return [Windows.Automation.AutomationElement]::FromHandle($kv.Key) } catch {} } } }; $null }
function UiTree($el,[int]$max=300){ $all=$el.FindAll('Descendants',[Windows.Automation.Condition]::TrueCondition); $i=0; foreach($e in $all){ if($i++ -ge $max){break}; $c=$e.Current; $r=$c.BoundingRectangle; if($c.Name -or $c.AutomationId){ ('{0} | {1} | {2} | {3}' -f $c.ControlType.ProgrammaticName.Replace('ControlType.',''),$c.Name,$c.AutomationId,$r) } } }
function SK([string]$t,[int]$d=25){ $ws=New-Object -ComObject WScript.Shell; foreach($c in $t.ToCharArray()){ $s="$c"; if('%^+~(){}[]'.Contains($s)){ $s='{'+$s+'}' }; $ws.SendKeys($s); Start-Sleep -Milliseconds $d } }
function SKR([string]$t,[int]$wait=300){ $ws=New-Object -ComObject WScript.Shell; $ws.SendKeys($t); Start-Sleep -Milliseconds $wait }
function UiFind([string]$name,[string]$win='*Excel*'){ $w=UiWin $win; if(-not $w){return $null}; $c=New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::NameProperty,$name); $w.FindFirst('Descendants',$c) }
function ClickEl($el){ $r=$el.Current.BoundingRectangle; ClickXY ([int]($r.X+$r.Width/2)) ([int]($r.Y+$r.Height/2)) }
function Try-([scriptblock]$b){ try { & $b } catch { "ERR: $($_.Exception.Message)" } }
# Name Box define: click the Name Box, type, Enter.
function NameBox([string]$name){ $nb=UiFind 'Name Box'; if(-not $nb){ return "no Name Box element" }; ClickEl $nb; Start-Sleep -Milliseconds 300; SKR '^a' 100; SK $name; SKR '{ENTER}' 600; "namebox typed $name" }
