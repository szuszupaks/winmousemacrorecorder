$log = "$env:USERPROFILE\WinMacro\uitest.log"; "" | Out-File -Encoding utf8 $log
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
}
"@
$p = Start-Process "$env:USERPROFILE\WinMacro\WinMacro.exe" -WindowStyle Minimized -PassThru
for ($i=0; $i -lt 20 -and $p.MainWindowHandle -eq 0; $i++) { Start-Sleep -Milliseconds 300; $p.Refresh() }
$main = $p.MainWindowHandle
function Find($re) { foreach ($h in [U]::Children($main)) { $t = [U]::Text($h); if ($t -match $re) { return $h } } }
function Status { [U]::Text((Find '^(Kész|Felvétel indul|Felvétel folyamatban|Lejátszás)')) }
function RecBtn { [U]::Text((Find '\(F8\)$')) }
L ("start: " + (Status) + " | " + (RecBtn))
for ($k=0; $k -lt 4; $k++) { [U]::Key(0x77, $false); Start-Sleep -Milliseconds 40 }
[U]::Key(0x77, $true); Start-Sleep -Milliseconds 700
L ("after held F8 (4 repeats): " + (Status) + " | " + (RecBtn))
[U]::Key(0x79, $false); [U]::Key(0x79, $true); Start-Sleep -Milliseconds 600
L ("after F10: " + (Status) + " | " + (RecBtn))
$p.CloseMainWindow() | Out-Null; Start-Sleep 1; if (!$p.HasExited) { $p.Kill() }
"done" > "$env:USERPROFILE\WinMacro\ui.flag"
