using System; using System.Collections.Generic; using System.Diagnostics; using System.IO;
using System.Runtime.InteropServices; using System.Threading;
namespace WinMacro {
static class Harness {
  [DllImport("user32.dll")] static extern bool GetCursorPos(out POINT p);
  [DllImport("user32.dll")] static extern short GetAsyncKeyState(int vk);
  struct POINT { public int X, Y; }
  static int fails = 0;
  static void Check(string name, bool ok, string info = "") { Console.WriteLine((ok ? "PASS " : "FAIL ") + name + " " + info); if (!ok) fails++; }
  static bool Run(Player pl, List<MacroEvent> ev, double speed, int rep, bool rel, int timeoutMs, out long ms, Action during = null) {
    var done = new ManualResetEvent(false); bool res = false; var sw = Stopwatch.StartNew();
    pl.Play(ev, speed, rep, rel, r => { res = r; done.Set(); });
    if (during != null) during();
    done.WaitOne(timeoutMs); ms = sw.ElapsedMilliseconds; Thread.Sleep(50); return res;
  }
  static int Main() {
    Native.SetProcessDPIAware();
    var ev = new List<MacroEvent> {
      new MacroEvent { T = 0, Type = EvType.Move, A = 200, B = 200 },
      new MacroEvent { T = 300, Type = EvType.Move, A = 400, B = 300 } };
    string p = Path.Combine(Path.GetTempPath(), "wm_test.wmr");
    MacroFile.Save(p, ev); var back = MacroFile.Load(p);
    Check("file roundtrip", back.Count == 2 && back[1].T == 300 && back[1].A == 400 && back[1].B == 300);
    var pl = new Player(); long ms; POINT c;
    bool ok = Run(pl, back, 1.0, 2, false, 5000, out ms);
    GetCursorPos(out c);
    Check("absolute play completes", ok);
    Check("absolute cursor pos", c.X == 400 && c.Y == 300, $"({c.X},{c.Y})");
    Check("timing 2x300ms", ms >= 580 && ms < 800, ms + "ms");
    ok = Run(pl, back, 2.0, 2, false, 5000, out ms);
    Check("speed x2", ok && ms >= 280 && ms < 450, ms + "ms");
    var rel = new List<MacroEvent> { new MacroEvent { T = 0, Type = EvType.Delta, A = 40, B = 0 }, new MacroEvent { T = 50, Type = EvType.Delta, A = 40, B = 0 } };
    ok = Run(pl, rel, 1.0, 1, true, 5000, out ms);
    GetCursorPos(out c);
    Check("relative moves right", ok && c.X > 400 && c.Y == 300, $"({c.X},{c.Y})");
    // Hold Left Shift (vk 0xA0, scan 0x2A) then wait long; Stop must release it.
    var hold = new List<MacroEvent> { new MacroEvent { T = 0, Type = EvType.KeyDown, A = 0xA0, B = 0x2A, C = 0 }, new MacroEvent { T = 60000, Type = EvType.KeyUp, A = 0xA0, B = 0x2A, C = 0 } };
    bool downSeen = false;
    ok = Run(pl, hold, 1.0, 1, false, 5000, out ms, () => { Thread.Sleep(300); downSeen = (GetAsyncKeyState(0x10) & 0x8000) != 0; pl.Stop(); });
    Check("key held during play", downSeen);
    Check("stop reports aborted", !ok && ms < 1500, ms + "ms");
    Check("key released after stop", (GetAsyncKeyState(0x10) & 0x8000) == 0);
    Check("not busy after stop", !pl.Busy);
    Console.WriteLine(fails == 0 ? "ALL PASS" : fails + " FAILED");
    return fails;
  }
}}
