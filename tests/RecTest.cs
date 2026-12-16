using System; using System.Collections.Generic; using System.Linq; using System.Threading; using System.Windows.Forms;
namespace WinMacro {
static class RecTest {
  [STAThread] static int Main() {
    Native.SetProcessDPIAware();
    var form = new Form(); var h = form.Handle; // window for raw input + message pump thread
    var rec = new Recorder(); rec.Start(h);
    // Injected input, like RustDesk / remote desktop delivers it.
    var ev = new List<MacroEvent> {
      new MacroEvent { T = 0,   Type = EvType.Move, A = 310, B = 320 },
      new MacroEvent { T = 100, Type = EvType.KeyDown, A = 0x7C, B = 0x64, C = 0 },  // F13 (harmless)
      new MacroEvent { T = 150, Type = EvType.KeyUp,   A = 0x7C, B = 0x64, C = 0 } };
    var pl = new Player(); pl.Play(ev, 1.0, 1, false, null);
    var end = DateTime.Now.AddSeconds(3);
    while ((pl.Busy || DateTime.Now < end.AddSeconds(-2.5)) && DateTime.Now < end) { Application.DoEvents(); Thread.Sleep(5); }
    for (int i = 0; i < 20; i++) { Application.DoEvents(); Thread.Sleep(5); }
    rec.Stop();
    var r = rec.Events;
    bool move = r.Any(e => e.Type == EvType.Move && e.A == 310 && e.B == 320);
    bool kd = r.Any(e => e.Type == EvType.KeyDown && e.B == 0x64);
    bool ku = r.Any(e => e.Type == EvType.KeyUp && e.B == 0x64);
    Console.WriteLine((move ? "PASS" : "FAIL") + " recorder sees injected mouse move  (events: " + r.Count + ")");
    Console.WriteLine((kd && ku ? "PASS" : "FAIL") + " recorder sees injected key down/up");
    return move && kd && ku ? 0 : 1;
  }
}}
