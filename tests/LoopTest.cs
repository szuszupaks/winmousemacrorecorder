using System; using System.IO; using System.Reflection; using System.Windows.Forms;
static class LoopTest {
  [STAThread] static void Main() {
    string dir = AppDomain.CurrentDomain.BaseDirectory;
    string wmr = Path.Combine(dir, "loop.wmr");
    File.WriteAllText(wmr, "WINMACRO 1\n0 1 0 0 0\n100 1 0 0 0\n");  // two zero mouse deltas: harmless
    var asm = Assembly.LoadFrom(Path.Combine(dir, "WinMacro.exe"));
    var form = (Form)Activator.CreateInstance(asm.GetType("WinMacro.MainForm"), true);
    var bf = BindingFlags.NonPublic | BindingFlags.Instance;
    form.Load += (s, e) => {
      var t = form.GetType();
      t.GetMethod("AddRow", bf).Invoke(form, new object[] { "0:00:01", wmr, 1 });
      t.GetMethod("AddRow", bf).Invoke(form, new object[] { "0:00:02", wmr, 1 });
      ((CheckBox)t.GetField("chkLoop", bf).GetValue(form)).Checked = true;
      t.GetMethod("ToggleSchedule", bf).Invoke(form, null);
      var tm = new Timer { Interval = 9000 }; tm.Tick += (a, b) => { tm.Stop(); form.Close(); }; tm.Start();
    };
    Application.Run(form);
    File.WriteAllText(Path.Combine(dir, "loop.flag"), "done");
  }
}
