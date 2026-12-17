using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace WinMacro
{
    class MainForm : Form
    {
        const int HK_REC = 1, HK_PLAY = 2, HK_STOP = 3;
        const uint VK_F8 = 0x77, VK_F9 = 0x78, VK_F10 = 0x79;

        const string StWaiting = "Várakozik", StRunning = "Fut", StDone = "Kész", StAborted = "Megszakítva", StError = "Hiba";

        readonly Recorder rec = new Recorder();
        readonly Player player = new Player();
        List<MacroEvent> current = new List<MacroEvent>();
        string currentName = "(nincs)"; // for the log: file name or "új felvétel"

        Button btnRec, btnPlay, btnStop, btnOpen, btnSave;
        NumericUpDown numSpeed, numRepeat, numDelay;
        CheckBox chkRelative, chkLoop;
        Label lblStatus, lblSched;
        DataGridView grid;
        Button btnAdd, btnRemove, btnLoadList, btnSaveList, btnSched;
        readonly Timer timer = new Timer { Interval = 250 };

        bool recPending;     // countdown before recording starts
        DateTime recAt;
        bool schedRunning, closing;
        int schedRound, schedRoundsDone;
        DateTime schedFirstStart;
        DateTime playStart, recStarted;
        double playTotalMs; // < 0: endless (repeat 0)
        DateTime schedStart;
        DataGridViewRow runningRow, blockedRow;
        float dpi = 1f;
        int S(int px) => (int)Math.Round(px * dpi);

        public MainForm()
        {
            Text = "WinMacro – makró felvevő";
            ClientSize = new Size(840, 460);
            Font = new Font("Segoe UI", 9f);
            using (var g = CreateGraphics()) dpi = g.DpiX / 96f; // the process is DPI-aware: fixed pixel sizes must scale
            MinimumSize = new Size(S(600), S(360));
            BuildUi();
            LoadSettings();

            rec.IgnoreKeys.Add((int)VK_F8);
            rec.IgnoreKeys.Add((int)VK_F9);
            rec.IgnoreKeys.Add((int)VK_F10);

            timer.Tick += (s, e) =>
            {
                if (recPending)
                {
                    double left = (recAt - DateTime.Now).TotalSeconds;
                    if (left <= 0) { recPending = false; StartRecording(); UpdateUi(); }
                    else lblStatus.Text = $"Felvétel indul {Math.Ceiling(left)} mp múlva… (F8 = mégse)";
                }
                if (rec.Active) lblStatus.Text = RecText();
                else if (player.Busy) lblStatus.Text = PlayText();
                UpdateTitle();
                ScheduleTick();
            };
            timer.Start();
            Microsoft.Win32.SystemEvents.PowerModeChanged += OnPowerModeChanged;
            UpdateUi();
        }

        // Sleep / wake in the log: a sleeping PC runs no scheduled macro.
        void OnPowerModeChanged(object sender, Microsoft.Win32.PowerModeChangedEventArgs e)
        {
            string what = e.Mode == Microsoft.Win32.PowerModes.Suspend ? "alvó állapotba lép"
                : e.Mode == Microsoft.Win32.PowerModes.Resume ? "felébredt" : null;
            if (what == null) return;
            string state = schedRunning ? $"ütemezés fut ({schedRound}. kör)" : "nincs ütemezés";
            if (player.Busy) state += ", lejátszás közben";
            if (rec.Active) state += ", felvétel közben";
            Log($"rendszer: a gép {what} – {state}");
        }

        // ---------- UI ----------

        void BuildUi()
        {
            var top = new FlowLayoutPanel { Dock = DockStyle.Top, Height = S(40), Padding = new Padding(6), WrapContents = false };
            btnRec = Btn("● Felvétel (F8)", (s, e) => ToggleRecord(true));
            btnPlay = Btn("▶ Lejátszás (F9)", (s, e) => PlayCurrent());
            btnStop = Btn("■ Stop (F10)", (s, e) => StopAll());
            btnOpen = Btn("Makró megnyitása…", (s, e) => OpenMacro());
            btnSave = Btn("Makró mentése…", (s, e) => SaveMacro());
            var btnExit = Btn("Kilépés", (s, e) => Close());
            top.Controls.AddRange(new Control[] { btnRec, btnPlay, btnStop, btnOpen, btnSave, btnExit });

            var opts = new FlowLayoutPanel { Dock = DockStyle.Top, Height = S(34), Padding = new Padding(6, 2, 6, 2), WrapContents = false };
            numSpeed = new NumericUpDown { Minimum = 0.1m, Maximum = 20m, DecimalPlaces = 1, Increment = 0.5m, Value = 1m, Width = 60 };
            numSpeed.ValueChanged += (s, e) => { UpdateListInfo(); UpdateUi(); };
            numRepeat = new NumericUpDown { Minimum = 0, Maximum = 100000, Value = 1, Width = 70 };
            numRepeat.ValueChanged += (s, e) => UpdateUi();
            chkRelative = new CheckBox { Text = "Relatív egér (3D játék / kamera)", AutoSize = true, Margin = new Padding(12, 5, 0, 0) };
            opts.Controls.Add(Lbl("Sebesség ×"));
            opts.Controls.Add(numSpeed);
            opts.Controls.Add(Lbl("Ismétlés (0 = végtelen)"));
            opts.Controls.Add(numRepeat);
            numDelay = new NumericUpDown { Minimum = 0, Maximum = 600, Value = 0, Width = 55 };
            opts.Controls.Add(Lbl("Felvétel késleltetés (mp)"));
            opts.Controls.Add(numDelay);
            opts.Controls.Add(chkRelative);

            lblStatus = new Label { Dock = DockStyle.Top, Height = S(24), Padding = new Padding(8, 4, 0, 0), ForeColor = Color.DarkBlue };

            var box = new GroupBox { Text = "Időzítés (az indítástól számítva, pl. 1:00 = 1 óra, 1:05:30)", Dock = DockStyle.Fill, Padding = new Padding(6) };
            grid = new DataGridView
            {
                Dock = DockStyle.Fill,
                AllowUserToAddRows = false,
                AllowUserToResizeRows = false,
                RowHeadersVisible = false,
                SelectionMode = DataGridViewSelectionMode.FullRowSelect,
                AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
                BackgroundColor = SystemColors.Window,
                ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.AutoSize, // header fits its text at any DPI
            };
            grid.RowTemplate.Height = S(22);
            grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Offset", HeaderText = "Mikor (ó:pp[:mm])", FillWeight = 22 });
            grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Name", HeaderText = "Makró", ReadOnly = true, FillWeight = 38 });
            grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Repeat", HeaderText = "Ismétlés", FillWeight = 12 });
            grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "At", HeaderText = "Indul", ReadOnly = true, FillWeight = 14 });
            grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "State", HeaderText = "Állapot", ReadOnly = true, FillWeight = 16 });
            grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Path", Visible = false });
            grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Len", HeaderText = "Hossz", ReadOnly = true, FillWeight = 14 });
            grid.Columns["Len"].DisplayIndex = 3;
            grid.CellEndEdit += (s, e) => UpdateListInfo();

            var bottom = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = S(40), Padding = new Padding(0, 6, 0, 0), WrapContents = false };
            btnAdd = Btn("Hozzáadás…", (s, e) => AddItems());
            btnRemove = Btn("Törlés", (s, e) => RemoveItems());
            btnLoadList = Btn("Lista betöltése…", (s, e) => LoadList());
            btnSaveList = Btn("Lista mentése…", (s, e) => SaveList());
            btnSched = Btn("⏱ Ütemezés indítása", (s, e) => ToggleSchedule());
            btnSched.Width = 170;
            chkLoop = new CheckBox { Text = "A lista végén elölről", AutoSize = true, Margin = new Padding(10, 7, 0, 0) };
            bottom.Controls.AddRange(new Control[] { btnAdd, btnRemove, btnLoadList, btnSaveList, btnSched, chkLoop });

            lblSched = new Label { Dock = DockStyle.Bottom, Height = S(40), Padding = new Padding(2, 4, 0, 0), ForeColor = Color.DarkGreen };

            box.Controls.Add(grid);
            box.Controls.Add(lblSched);
            box.Controls.Add(bottom);

            Controls.Add(box);
            Controls.Add(lblStatus);
            Controls.Add(opts);
            Controls.Add(top);
        }

        static Button Btn(string text, EventHandler click)
        {
            var b = new Button { Text = text, AutoSize = true, Height = 28 };
            b.Click += click;
            return b;
        }

        static Label Lbl(string text) => new Label { Text = text, AutoSize = true, Margin = new Padding(8, 6, 2, 0) };

        // Window size and list column widths, kept next to the exe (position is not saved).
        static string SettingsPath => Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "winmacro-settings.txt");

        void SaveSettings()
        {
            try
            {
                var size = WindowState == FormWindowState.Normal ? Size : RestoreBounds.Size;
                var lines = new List<string> { $"width={size.Width}", $"height={size.Height}" };
                foreach (DataGridViewColumn c in grid.Columns)
                    if (c.Visible) lines.Add($"col.{c.Name}={c.FillWeight.ToString(System.Globalization.CultureInfo.InvariantCulture)}");
                File.WriteAllLines(SettingsPath, lines);
            }
            catch { }
        }

        void LoadSettings()
        {
            try
            {
                if (!File.Exists(SettingsPath)) return;
                int w = Width, h = Height;
                foreach (var line in File.ReadAllLines(SettingsPath))
                {
                    var p = line.Split(new[] { '=' }, 2);
                    if (p.Length != 2) continue;
                    if (p[0] == "width") int.TryParse(p[1], out w);
                    else if (p[0] == "height") int.TryParse(p[1], out h);
                    else if (p[0].StartsWith("col.") && grid.Columns.Contains(p[0].Substring(4))
                        && float.TryParse(p[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float fw) && fw > 0)
                        grid.Columns[p[0].Substring(4)].FillWeight = fw;
                }
                var area = Screen.PrimaryScreen.WorkingArea;
                Size = new Size(Math.Max(MinimumSize.Width, Math.Min(w, area.Width)),
                                Math.Max(MinimumSize.Height, Math.Min(h, area.Height)));
            }
            catch { }
        }

        static void Log(string line)
        {
            try
            {
                File.AppendAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "winmacro-diag.log"),
                    $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {line}{Environment.NewLine}");
            }
            catch { }
        }

        // Get the window out of the way (taskbar) while recording/playing, bring it back when done.
        void HideToTaskbar() { if (WindowState != FormWindowState.Minimized) WindowState = FormWindowState.Minimized; }
        void ShowFromTaskbar()
        {
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            Activate();
        }

        void StartRecording()
        {
            rec.Start(Handle);
            recStarted = DateTime.Now;
            Beep(true);
        }

        // Audible start/stop signal, so the state is known while the window is minimized during a game.
        // Played on a worker thread: Console.Beep blocks, and the UI thread runs the input hooks.
        static void Beep(bool start)
        {
            System.Threading.ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    if (start) { Console.Beep(880, 120); Console.Beep(1320, 160); }
                    else { Console.Beep(1320, 120); Console.Beep(660, 200); }
                }
                catch { }
            });
        }

        // State in the window title, so it shows on the taskbar too.
        void UpdateTitle()
        {
            string t = "WinMacro – makró felvevő";
            if (recPending) t = $"Felvétel indul {Math.Ceiling((recAt - DateTime.Now).TotalSeconds)}… – WinMacro";
            else if (rec.Active) t = $"● FELVÉTEL ({rec.Events.Count}) – WinMacro";
            else if (player.Busy) t = playTotalMs < 0 ? "▶ Lejátszás – WinMacro"
                : $"▶ {FormatSpan(PlayLeft())} hátra – WinMacro";
            else if (schedRunning) t = $"⏱ {schedRound}. kör (kész: {schedRoundsDone}) – WinMacro";
            if (Text != t) Text = t;
        }

        void UpdateUi()
        {
            bool idle = !rec.Active && !player.Busy;
            btnRec.Text = rec.Active ? "■ Felvétel vége (F8)" : recPending ? "✕ Mégse (F8)" : "● Felvétel (F8)";
            btnRec.Enabled = !player.Busy;
            btnPlay.Enabled = idle && !recPending && current.Count > 0;
            btnOpen.Enabled = idle;
            btnSave.Enabled = idle && current.Count > 0;

            btnAdd.Enabled = btnRemove.Enabled = btnLoadList.Enabled = btnSaveList.Enabled = !schedRunning;
            grid.ReadOnly = schedRunning;
            btnSched.Text = schedRunning ? "■ Ütemezés leállítása" : "⏱ Ütemezés indítása";

            if (recPending) lblStatus.Text = $"Felvétel indul {Math.Ceiling((recAt - DateTime.Now).TotalSeconds)} mp múlva… (F8 = mégse)";
            else if (rec.Active) lblStatus.Text = RecText();
            else if (player.Busy) lblStatus.Text = PlayText();
            else lblStatus.Text = current.Count > 0
                ? $"Kész. Betöltött makró: {current.Count} esemény, hossza {FormatSpan(TimeSpan.FromMilliseconds(current[current.Count - 1].T))}" +
                  $" – lejátszás kb. {PlayLengthText((int)numRepeat.Value)}"
                : "Kész. Nyomd meg az F8-at a felvételhez.";
            UpdateTitle();
        }

        // ---------- Hotkeys / raw input ----------

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            // MOD_NOREPEAT: holding the key down must not toggle recording twice.
            bool ok = Native.RegisterHotKey(Handle, HK_REC, Native.MOD_NOREPEAT, VK_F8)
                    & Native.RegisterHotKey(Handle, HK_PLAY, Native.MOD_NOREPEAT, VK_F9)
                    & Native.RegisterHotKey(Handle, HK_STOP, Native.MOD_NOREPEAT, VK_F10);
            if (!ok)
                MessageBox.Show("Valamelyik gyorsbillentyű (F8/F9/F10) foglalt egy másik programnál.", Text,
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == Native.WM_HOTKEY)
            {
                switch (m.WParam.ToInt32())
                {
                    case HK_REC: ToggleRecord(false); break;
                    case HK_PLAY: if (!rec.Active) PlayCurrent(); break;
                    case HK_STOP: StopAll(); ShowFromTaskbar(); break; // like F8: window comes back
                }
                return;
            }
            if (m.Msg == Native.WM_INPUT) rec.OnRawInput(m.LParam);
            base.WndProc(ref m);
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            closing = true;
            SaveSettings();
            if (schedRunning) Log($"program bezárul ütemezés közben (ok: {e.CloseReason})");
            Microsoft.Win32.SystemEvents.PowerModeChanged -= OnPowerModeChanged;
            StopAll();
            Native.UnregisterHotKey(Handle, HK_REC);
            Native.UnregisterHotKey(Handle, HK_PLAY);
            Native.UnregisterHotKey(Handle, HK_STOP);
            base.OnFormClosing(e);
        }

        // ---------- Record / play ----------

        void ToggleRecord(bool viaButton)
        {
            if (player.Busy) return;
            if (recPending)
            {
                recPending = false; // F8 / button during countdown cancels
                ShowFromTaskbar();
            }
            else if (!rec.Active)
            {
                HideToTaskbar();
                int delay = (int)numDelay.Value;
                if (delay > 0) { recPending = true; recAt = DateTime.Now.AddSeconds(delay); }
                else StartRecording();
            }
            else
            {
                rec.Stop();
                Beep(false);
                var ev = rec.Events;
                if (viaButton)
                {
                    // Drop the click on the "stop" button itself.
                    int i = ev.FindLastIndex(x => x.Type == EvType.Down && x.C == 0);
                    if (i >= 0) ev.RemoveRange(i, ev.Count - i);
                }
                current = ev;
                currentName = "új felvétel";
                Log($"stop({(viaButton ? "gomb" : "F8")}) {rec.Diagnostics()}");
                ShowFromTaskbar();
            }
            UpdateUi();
        }

        void PlayCurrent()
        {
            if (rec.Active || recPending || player.Busy || current.Count == 0) return;
            int rep = (int)numRepeat.Value;
            string name = currentName;
            if (StartPlayback(current, rep, ok =>
                {
                    Log($"kézi lejátszás: {name} {(ok ? "kész" : "megszakítva")}");
                    ShowFromTaskbar();
                }))
                Log($"kézi lejátszás: {name} indul ({current.Count} esemény, ismétlés {(rep == 0 ? "végtelen" : rep.ToString())}, sebesség {numSpeed.Value}x)");
        }

        string RecText() => $"Felvétel folyamatban… {FormatSpan(DateTime.Now - recStarted)}, {rec.Events.Count} esemény (F8 = vége)";

        // Current macro played 'repeat' times at the set speed ("végtelen" for 0).
        string PlayLengthText(int repeat) => repeat == 0 ? "végtelen (ismétlés 0)"
            : FormatSpan(TimeSpan.FromMilliseconds(current[current.Count - 1].T * (double)repeat / (double)numSpeed.Value));

        TimeSpan PlayLeft()
        {
            var left = TimeSpan.FromMilliseconds(playTotalMs) - (DateTime.Now - playStart);
            return left > TimeSpan.Zero ? left : TimeSpan.Zero;
        }

        string PlayText() => playTotalMs < 0
            ? $"Lejátszás… {FormatSpan(DateTime.Now - playStart)} telt el, végtelen ismétlés (F10 = stop)"
            : $"Lejátszás… {FormatSpan(DateTime.Now - playStart)} / {FormatSpan(TimeSpan.FromMilliseconds(playTotalMs))}, hátra {FormatSpan(PlayLeft())} (F10 = stop)";

        bool StartPlayback(List<MacroEvent> events, int repeat, Action<bool> after)
        {
            playStart = DateTime.Now;
            playTotalMs = repeat == 0 || events.Count == 0 ? -1 : events[events.Count - 1].T * (double)repeat / (double)numSpeed.Value;
            bool started = player.Play(events, (double)numSpeed.Value, repeat, chkRelative.Checked, ok =>
                BeginInvoke((Action)(() => { after?.Invoke(ok); UpdateUi(); })));
            if (started) { HideToTaskbar(); UpdateUi(); }
            return started;
        }

        void StopAll()
        {
            bool wasPending = recPending;
            recPending = false;
            if (rec.Active) ToggleRecord(false);
            else if (wasPending) ShowFromTaskbar();
            player.Stop();
            if (schedRunning) StopSchedule("Ütemezés leállítva (F10 / Stop).");
            UpdateUi();
        }

        void OpenMacro()
        {
            using (var d = new OpenFileDialog { Filter = "WinMacro makró (*.wmr)|*.wmr|Minden fájl|*.*" })
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                try { current = MacroFile.Load(d.FileName); currentName = Path.GetFileNameWithoutExtension(d.FileName); }
                catch (Exception ex) { MessageBox.Show(ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error); }
            }
            UpdateUi();
        }

        void SaveMacro()
        {
            using (var d = new SaveFileDialog { Filter = "WinMacro makró (*.wmr)|*.wmr", DefaultExt = "wmr" })
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                try { MacroFile.Save(d.FileName, current); }
                catch (Exception ex) { MessageBox.Show(ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error); }
            }
        }

        // ---------- Schedule list ----------

        static bool TryParseOffset(string s, out TimeSpan ts)
        {
            ts = TimeSpan.Zero;
            var p = (s ?? "").Trim().Split(':');
            if (p.Length < 2 || p.Length > 3) return false;
            int h, m, sec = 0;
            if (!int.TryParse(p[0], out h) || !int.TryParse(p[1], out m)) return false;
            if (p.Length == 3 && !int.TryParse(p[2], out sec)) return false;
            if (h < 0 || m < 0 || m > 59 || sec < 0 || sec > 59) return false;
            ts = new TimeSpan(h, m, sec);
            return true;
        }

        static string FormatSpan(TimeSpan t) => $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}";

        void AddRow(string offset, string path, int repeat)
        {
            int i = grid.Rows.Add(offset, Path.GetFileNameWithoutExtension(path), repeat, "", "", path, "");
            grid.Rows[i].Cells["Name"].ToolTipText = path;
            try
            {
                var ev = MacroFile.Load(path);
                grid.Rows[i].Cells["Len"].Tag = ev.Count > 0 ? (double)ev[ev.Count - 1].T : 0.0;
            }
            catch { grid.Rows[i].Cells["Len"].Tag = null; } // shown as "?"
            UpdateListInfo();
        }

        // One row's run time: macro length x repeat / speed. Null when unknown.
        TimeSpan? RowLength(DataGridViewRow r)
        {
            if (!(r.Cells["Len"].Tag is double ms)) return null;
            int.TryParse(Convert.ToString(r.Cells["Repeat"].Value), out int rep);
            return TimeSpan.FromMilliseconds(ms * Math.Max(rep, 1) / (double)numSpeed.Value);
        }

        // Whole list: rows run one after another in offset order; a row starts at its offset,
        // or when the previous one finished if that is later.
        TimeSpan ListLength()
        {
            var t = TimeSpan.Zero;
            foreach (var r in grid.Rows.Cast<DataGridViewRow>().OrderBy(RowOffset))
            {
                var start = RowOffset(r) > t ? RowOffset(r) : t;
                t = start + (RowLength(r) ?? TimeSpan.Zero);
            }
            return t;
        }

        string ListInfo() => grid.Rows.Count == 0 ? "" :
            $"Lista teljes ideje: kb. {FormatSpan(ListLength())} ({grid.Rows.Count} makró)";

        void UpdateListInfo()
        {
            foreach (DataGridViewRow r in grid.Rows)
            {
                var len = RowLength(r);
                r.Cells["Len"].Value = len.HasValue ? FormatSpan(len.Value) : "?";
            }
            if (!schedRunning) lblSched.Text = ListInfo();
        }

        void AddItems()
        {
            using (var d = new OpenFileDialog { Filter = "WinMacro makró (*.wmr)|*.wmr", Multiselect = true })
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                foreach (var f in d.FileNames)
                {
                    // Default: 5 minutes after the last entry (first one: 1 minute).
                    TimeSpan next = TimeSpan.FromMinutes(1);
                    if (grid.Rows.Count > 0 && TryParseOffset(grid.Rows[grid.Rows.Count - 1].Cells["Offset"].Value as string, out var last))
                        next = last + TimeSpan.FromMinutes(5);
                    AddRow(FormatSpan(next), f, 1);
                }
            }
        }

        void RemoveItems()
        {
            foreach (DataGridViewRow r in grid.SelectedRows) grid.Rows.Remove(r);
            UpdateListInfo();
        }

        void SaveList()
        {
            if (grid.Rows.Count == 0)
            {
                MessageBox.Show("Az időzítési lista üres, nincs mit menteni.\n\n" +
                    "A felvételt a „Makró mentése…” gombbal mentheted el (.wmr), " +
                    "utána a „Hozzáadás…” gombbal teheted fel a listára.", Text);
                return;
            }
            using (var d = new SaveFileDialog { Filter = "WinMacro lista (*.wml)|*.wml", DefaultExt = "wml" })
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                var lines = grid.Rows.Cast<DataGridViewRow>().Select(r =>
                    $"{r.Cells["Offset"].Value}\t{r.Cells["Repeat"].Value}\t{r.Cells["Path"].Value}");
                // First line keeps the "start over at the end" setting; older versions skip it.
                File.WriteAllLines(d.FileName, new[] { "#loop=" + (chkLoop.Checked ? "1" : "0") }.Concat(lines));
            }
        }

        void LoadList()
        {
            using (var d = new OpenFileDialog { Filter = "WinMacro lista (*.wml)|*.wml" })
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                grid.Rows.Clear();
                var items = new List<string[]>();
                foreach (var line in File.ReadAllLines(d.FileName))
                {
                    if (line.StartsWith("#loop=")) { chkLoop.Checked = line == "#loop=1"; continue; }
                    var p = line.Split('\t');
                    if (p.Length == 3) items.Add(p);
                }
                // Show rows in time order (stable: equal times keep file order; bad times go last).
                foreach (var p in items.OrderBy(p => TryParseOffset(p[0], out var t) ? t : TimeSpan.MaxValue))
                {
                    int.TryParse(p[1], out int rep);
                    AddRow(p[0], p[2], rep);
                }
                if (grid.Rows.Count == 0)
                    MessageBox.Show("Ebben a listafájlban nincs egy makró sem.\n\n" +
                        "Egy felvételt a „Makró megnyitása…” gombbal tölthetsz be (.wmr).", Text);
            }
        }

        void ToggleSchedule()
        {
            if (schedRunning) { StopSchedule("Ütemezés leállítva."); return; }
            grid.EndEdit();
            if (grid.Rows.Count == 0) { MessageBox.Show("Az időzítési lista üres.", Text); return; }
            foreach (DataGridViewRow r in grid.Rows)
            {
                if (!TryParseOffset(r.Cells["Offset"].Value as string, out _))
                {
                    MessageBox.Show($"Hibás időpont a(z) {r.Index + 1}. sorban: „{r.Cells["Offset"].Value}”.\nFormátum: ó:pp vagy ó:pp:mm (pl. 1:05).", Text);
                    return;
                }
                if (!int.TryParse(Convert.ToString(r.Cells["Repeat"].Value), out int rep) || rep < 1)
                {
                    MessageBox.Show($"Az ismétlés a(z) {r.Index + 1}. sorban legalább 1 legyen.", Text);
                    return;
                }
            }

            schedRound = 1;
            schedRoundsDone = 0;
            schedFirstStart = DateTime.Now;
            StartRound();
            schedRunning = true;
            // Keep the PC and screen awake while waiting for scheduled runs.
            Native.SetThreadExecutionState(Native.ES_CONTINUOUS | Native.ES_SYSTEM_REQUIRED | Native.ES_DISPLAY_REQUIRED);
            UpdateUi();
            ScheduleTick();
        }

        // (Re)start the list: offsets count from now, every row waits again.
        void StartRound()
        {
            schedStart = DateTime.Now;
            blockedRow = null;
            foreach (DataGridViewRow r in grid.Rows)
            {
                TryParseOffset(r.Cells["Offset"].Value as string, out var off);
                r.Cells["At"].Value = (schedStart + off).ToString("HH:mm:ss");
                r.Cells["State"].Value = StWaiting;
                r.Cells["State"].ToolTipText = "";
            }
            Log($"ütemezés indul: {schedRound}. kör, {grid.Rows.Count} sor{(chkLoop.Checked ? ", a végén elölről" : "")}, kör vége kb. {schedStart + ListLength():HH:mm:ss}");
            foreach (DataGridViewRow r in grid.Rows)
                Log($"  {r.Index + 1}. {r.Cells["Offset"].Value} → {r.Cells["At"].Value}, ismétlés {r.Cells["Repeat"].Value}, {r.Cells["Path"].Value}");
        }

        // Start time and round count, shown while the schedule runs.
        string RoundInfo() =>
            $"Indítva {schedFirstStart:HH:mm:ss} · {schedRound}. kör (eddig {schedRoundsDone} kör lefutott){Environment.NewLine}";

        void StopSchedule(string message)
        {
            schedRunning = false;
            message += $" Indítva {schedFirstStart:HH:mm:ss}, lefutott {schedRoundsDone} kör.";
            Log($"ütemezés vége: {message}");
            if (runningRow != null) player.Stop();
            Native.SetThreadExecutionState(Native.ES_CONTINUOUS);
            // During a schedule the window stays on the taskbar; it comes back when the schedule ends or is stopped.
            if (!closing) ShowFromTaskbar();
            lblSched.Text = grid.Rows.Count > 0 ? $"{message}   {ListInfo()}" : message;
            UpdateUi();
        }

        TimeSpan RowOffset(DataGridViewRow r)
        {
            TryParseOffset(r.Cells["Offset"].Value as string, out var off);
            return off;
        }

        void ScheduleTick()
        {
            if (!schedRunning) return;
            var waiting = grid.Rows.Cast<DataGridViewRow>()
                .Where(r => (string)r.Cells["State"].Value == StWaiting)
                .OrderBy(RowOffset).ToList();
            var now = DateTime.Now;

            if (runningRow == null && !player.Busy && !rec.Active && waiting.Count > 0 && schedStart + RowOffset(waiting[0]) <= now)
            {
                var row = waiting[0];
                waiting.RemoveAt(0);
                List<MacroEvent> events;
                string rowName = Convert.ToString(row.Cells["Name"].Value);
                try { events = MacroFile.Load((string)row.Cells["Path"].Value); }
                catch (Exception ex)
                {
                    row.Cells["State"].Value = StError;
                    row.Cells["State"].ToolTipText = ex.Message;
                    Log($"ütemezés: {row.Index + 1}. {rowName} HIBA: {ex.Message}");
                    events = null;
                }
                if (events != null && events.Count > 0)
                {
                    runningRow = row;
                    row.Cells["State"].Value = StRunning;
                    int rep = int.Parse(Convert.ToString(row.Cells["Repeat"].Value));
                    Log($"ütemezés: {row.Index + 1}. {rowName} indul (terv {row.Cells["At"].Value}, {events.Count} esemény, ismétlés {rep})");
                    StartPlayback(events, rep, ok =>
                    {
                        if (runningRow != null)
                        {
                            runningRow.Cells["State"].Value = ok ? StDone : StAborted;
                            Log($"ütemezés: {runningRow.Index + 1}. {runningRow.Cells["Name"].Value} {(ok ? "kész" : "megszakítva")}");
                        }
                        runningRow = null;
                        ScheduleTick();
                    });
                }
                else if (events != null)
                {
                    row.Cells["State"].Value = StError;
                    Log($"ütemezés: {row.Index + 1}. {rowName} HIBA: üres makrófájl");
                }
            }
            else if (runningRow == null && waiting.Count > 0 && schedStart + RowOffset(waiting[0]) <= now && blockedRow != waiting[0])
            {
                // Due, but something else holds the input: log once per row.
                blockedRow = waiting[0];
                Log($"ütemezés: {waiting[0].Index + 1}. {waiting[0].Cells["Name"].Value} esedékes, de vár ({(rec.Active ? "felvétel fut" : "kézi lejátszás fut")})");
            }

            if (waiting.Count == 0)
            {
                if (runningRow == null)
                {
                    bool anyDone = grid.Rows.Cast<DataGridViewRow>().Any(r => (string)r.Cells["State"].Value == StDone);
                    if (anyDone) schedRoundsDone++;
                    if (chkLoop.Checked && anyDone) { schedRound++; StartRound(); ScheduleTick(); }
                    else StopSchedule(chkLoop.Checked
                        ? "Ütemezés leállt: ebben a körben egy makró sem futott le hibátlanul."
                        : "Ütemezés kész: minden makró lefutott.");
                }
                else lblSched.Text = RoundInfo() + $"Fut: {runningRow.Cells["Name"].Value} – ez az utolsó.";
                return;
            }

            var next = waiting[0];
            var left = schedStart + RowOffset(next) - now;
            string name = Convert.ToString(next.Cells["Name"].Value);
            string roundEnd = $"   (kör vége kb. {schedStart + ListLength():HH:mm:ss})";
            lblSched.Text = RoundInfo() + (left > TimeSpan.Zero
                ? $"Következő: {name} – {FormatSpan(left)} múlva ({next.Cells["At"].Value})"
                : $"Következő: {name} – esedékes, várja, hogy az előző befejeződjön.") + roundEnd;
        }
    }
}
