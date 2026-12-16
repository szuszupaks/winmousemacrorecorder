using System; using System.IO; using System.Collections; using System.Reflection; using System.Windows.Forms;
static class LenTest {
  [STAThread] static void Main() {
    string dir = AppDomain.CurrentDomain.BaseDirectory, log = Path.Combine(dir, "lentest.log");
    Action<string> L = m => File.AppendAllText(log, DateTime.Now.ToString("HH:mm:ss.f ") + m + Environment.NewLine);
    string w5 = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), @"OneDrive\Dokumentumok\5.wmr"), zero = Path.Combine(dir, "zero.wmr");
    File.WriteAllText(zero, "WINMACRO 1\n0 1 0 0 0\n1500 1 0 0 0\n3000 1 0 0 0\n"); // 3 s of zero mouse deltas: harmless
    var asm = Assembly.LoadFrom(Path.Combine(dir, "WinMacro.exe"));
    var form = (Form)Activator.CreateInstance(asm.GetType("WinMacro.MainForm"), true);
    var bf = BindingFlags.NonPublic | BindingFlags.Instance; var t = form.GetType();
    Func<string, object> F = n => t.GetField(n, bf).GetValue(form);
    form.Load += (s, e) => {
      t.GetMethod("AddRow", bf).Invoke(form, new object[] { "0:00:10", w5, 1 });
      t.GetMethod("AddRow", bf).Invoke(form, new object[] { "0:02:10", w5, 2 });
      t.GetMethod("AddRow", bf).Invoke(form, new object[] { "0:00:20", zero, 1 });
      var grid = (DataGridView)F("grid");
      foreach (DataGridViewRow r in grid.Rows) L("sor: " + r.Cells["Offset"].Value + " " + r.Cells["Name"].Value + " x" + r.Cells["Repeat"].Value + " hossz=" + r.Cells["Len"].Value);
      L("lblSched: " + ((Label)F("lblSched")).Text);
      t.GetField("current", bf).SetValue(form, asm.GetType("WinMacro.MacroFile").GetMethod("Load").Invoke(null, new object[] { zero }));
      t.GetMethod("UpdateUi", bf).Invoke(form, null);
      L("status (kész): " + ((Label)F("lblStatus")).Text);
      t.GetMethod("PlayCurrent", bf).Invoke(form, null);
      var tm = new Timer { Interval = 1300 }; int n = 0;
      tm.Tick += (a, b) => { n++; L("status: " + ((Label)F("lblStatus")).Text + " | cím: " + form.Text); if (n == 3) { tm.Stop(); form.Close(); } };
      tm.Start();
    };
    Application.Run(form);
    File.WriteAllText(Path.Combine(dir, "len.flag"), "done");
  }
}
