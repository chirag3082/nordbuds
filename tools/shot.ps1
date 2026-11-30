param([string]$Out)
Add-Type -AssemblyName System.Drawing
Add-Type @"
using System; using System.Text; using System.Runtime.InteropServices;
public static class W { public delegate bool P(IntPtr h, IntPtr l);
[DllImport("user32.dll")] public static extern bool EnumWindows(P p, IntPtr l);
[DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint p);
[DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
[DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out R r);
[DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr h, IntPtr dc, uint f);
[DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
public struct R { public int L,T,Rt,B; } }
"@
[void][W]::SetProcessDPIAware()
$procId = (Get-Process NordBudsTray).Id
[void][W]::EnumWindows({ param($h,$l) $p=0; [void][W]::GetWindowThreadProcessId($h,[ref]$p)
  if($p -eq $procId -and [W]::IsWindowVisible($h)){ $r=New-Object W+R; [void][W]::GetWindowRect($h,[ref]$r); $w=$r.Rt-$r.L;$t=$r.B-$r.T
    if($w -gt 100 -and $t -gt 60){ $b=New-Object Drawing.Bitmap $w,$t; $g=[Drawing.Graphics]::FromImage($b); $dc=$g.GetHdc(); [void][W]::PrintWindow($h,$dc,2); $g.ReleaseHdc($dc); $b.Save($Out); "saved ${w}x${t} at $($r.L),$($r.T)" } } $true },[IntPtr]::Zero)
