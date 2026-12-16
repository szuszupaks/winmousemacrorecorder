$log = "$env:USERPROFILE\WinMacro\mintest.log"; "" | Out-File -Encoding utf8 $log
function L($m) { ("{0:HH:mm:ss.f} {1}" -f (Get-Date), $m) | Out-File -Append -Encoding utf8 $log }
trap { L ("ERROR: " + $_); continue }
Add-Type @"
using System; using System.Collections.Generic; using System.Runtime.InteropServices; using System.Text;
public static class U {
  delegate bool EnumProc(IntPtr h, IntPtr l);
  [DllImport("user32.dll")] static extern bool EnumChildWindows(IntPtr p, EnumProc f, IntPtr l);
  [DllImport("user32.dll", CharSet=CharSet.Unicode)] static extern IntPtr SendMessage(IntPtr h, int m, IntPtr w, StringBuilder l);
  [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr h, int m, IntPtr w, IntPtr l);
  public static List<IntPtr> Children(IntPtr p) { var r = new List<IntPtr>(); EnumChildWindows(p, (h, l) => { r.Add(h); return true; }, IntPtr.Zero); return r; }
  public static string Text(IntPtr h) { var sb = new StringBuilder(512); SendMessage(h, 0x000D, (IntPtr)512, sb); return sb.ToString(); }
  public static void Click(IntPtr h) { SendMessage(h, 0x00F5, IntPtr.Zero, IntPtr.Zero); }
  [DllImport("user32.dll")] static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
  public static void Key(byte vk, bool up) { keybd_event(vk, 0, up ? 2u : 0u, UIntPtr.Zero); }
  [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr h);
  [DllImport("user32.dll")] static extern void mouse_event(uint f, int dx, int dy, uint d, UIntPtr e);
  public static void Move(int dx, int dy) { mouse_event(1, dx, dy, 0, UIntPtr.Zero); }
  [DllImport("user32.dll", CharSet=CharSet.Unicode)] static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
  public static string Title(IntPtr h) { var sb = new StringBuilder(256); GetWindowText(h, sb, 256); return sb.ToString(); }
}
"@

$p = Start-Process "$env:USERPROFILE\WinMacro\WinMacro.exe" -PassThru
for ($i=0; $i -lt 20 -and $p.MainWindowHandle -eq 0; $i++) { Start-Sleep -Milliseconds 300; $p.Refresh() }
$main = $p.MainWindowHandle
function S($w) { L ("{0}: iconic={1} title='{2}'" -f $w, [U]::IsIconic($main), [U]::Title($main)) }
Start-Sleep 1; S "start"
function F8 { [U]::Key(0x77,$false); [U]::Key(0x77,$true) }
F8; Start-Sleep -Milliseconds 800; S "F8 (felvetel)"
for ($k=0; $k -lt 20; $k++) { [U]::Move(5,0); Start-Sleep -Milliseconds 50 }
for ($k=0; $k -lt 20; $k++) { [U]::Move(-5,0); Start-Sleep -Milliseconds 50 }
Start-Sleep -Milliseconds 300; S "mozgas utan"
F8; Start-Sleep -Milliseconds 800; S "F8 (vege)"
[U]::Key(0x78,$false); [U]::Key(0x78,$true); Start-Sleep -Milliseconds 500; S "F9 (lejatszas)"
Start-Sleep 4; S "lejatszas utan"
$p.CloseMainWindow() | Out-Null; Start-Sleep 1; if (!$p.HasExited) { $p.Kill() }
"done" > "$env:USERPROFILE\WinMacro\min.flag"
