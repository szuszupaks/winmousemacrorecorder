using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

namespace WinMacro
{
    // Move: A=x B=y | Delta: A=dx B=dy (raw mouse) | Down/Up: A=x B=y C=button (0 L,1 R,2 M,3 X1,4 X2)
    // Wheel/HWheel: A=x B=y C=delta | KeyDown/KeyUp: A=vk B=scancode C=extended(0/1)
    enum EvType { Move = 0, Delta = 1, Down = 2, Up = 3, Wheel = 4, KeyDown = 5, KeyUp = 6, HWheel = 7 }

    class MacroEvent
    {
        public long T; // ms from recording start
        public EvType Type;
        public int A, B, C;
    }

    static class MacroFile
    {
        const string Header = "WINMACRO 1";

        public static void Save(string path, List<MacroEvent> events)
        {
            using (var w = new StreamWriter(path))
            {
                w.WriteLine(Header);
                foreach (var e in events)
                    w.WriteLine(string.Join(" ", e.T, (int)e.Type, e.A, e.B, e.C));
            }
        }

        public static List<MacroEvent> Load(string path)
        {
            var list = new List<MacroEvent>();
            using (var r = new StreamReader(path))
            {
                if (r.ReadLine() != Header) throw new InvalidDataException("Nem WinMacro fájl: " + path);
                string line;
                while ((line = r.ReadLine()) != null)
                {
                    var p = line.Split(' ');
                    if (p.Length != 5) continue;
                    list.Add(new MacroEvent
                    {
                        T = long.Parse(p[0], CultureInfo.InvariantCulture),
                        Type = (EvType)int.Parse(p[1], CultureInfo.InvariantCulture),
                        A = int.Parse(p[2], CultureInfo.InvariantCulture),
                        B = int.Parse(p[3], CultureInfo.InvariantCulture),
                        C = int.Parse(p[4], CultureInfo.InvariantCulture),
                    });
                }
            }
            return list;
        }
    }

    // Records global mouse/keyboard via low-level hooks (absolute) and Raw Input (relative mouse deltas).
    // Must be started/stopped on the UI thread; WM_INPUT must be forwarded to OnRawInput.
    class Recorder
    {
        public List<MacroEvent> Events = new List<MacroEvent>();
        public bool Active { get; private set; }
        public HashSet<int> IgnoreKeys = new HashSet<int>();

        // Diagnostics: what Windows actually delivered during the last recording.
        public int KbCalls, KbInjected, MsCalls, MsInjected, RawCalls, KbHookError, MsHookError;
        public string Diagnostics() =>
            $"kbHook={(kbHookOk ? "ok" : "FAIL err " + KbHookError)} msHook={(msHookOk ? "ok" : "FAIL err " + MsHookError)} " +
            $"kb={KbCalls} (inj {KbInjected}) mouse={MsCalls} (inj {MsInjected}) raw={RawCalls} events={Events.Count}";
        bool kbHookOk, msHookOk;

        Stopwatch sw;
        IntPtr kbHook, msHook;
        readonly Native.HookProc kbProc, msProc; // kept alive against GC
        IntPtr rawBuf = Marshal.AllocHGlobal(256);
        readonly uint headerSize = (uint)Marshal.SizeOf(typeof(Native.RAWINPUTHEADER));

        public Recorder()
        {
            kbProc = KeyboardProc;
            msProc = MouseProc;
        }

        public void Start(IntPtr hwnd)
        {
            Events = new List<MacroEvent>();
            sw = Stopwatch.StartNew();
            IntPtr mod = Native.GetModuleHandle(null);
            KbCalls = KbInjected = MsCalls = MsInjected = RawCalls = 0;
            kbHook = Native.SetWindowsHookEx(Native.WH_KEYBOARD_LL, kbProc, mod, 0);
            KbHookError = kbHook == IntPtr.Zero ? Marshal.GetLastWin32Error() : 0;
            msHook = Native.SetWindowsHookEx(Native.WH_MOUSE_LL, msProc, mod, 0);
            MsHookError = msHook == IntPtr.Zero ? Marshal.GetLastWin32Error() : 0;
            kbHookOk = kbHook != IntPtr.Zero; msHookOk = msHook != IntPtr.Zero;
            RegisterRaw(Native.RIDEV_INPUTSINK, hwnd);
            Active = true;
        }

        public void Stop()
        {
            if (!Active) return;
            Active = false;
            if (kbHook != IntPtr.Zero) Native.UnhookWindowsHookEx(kbHook);
            if (msHook != IntPtr.Zero) Native.UnhookWindowsHookEx(msHook);
            kbHook = msHook = IntPtr.Zero;
            RegisterRaw(Native.RIDEV_REMOVE, IntPtr.Zero);
        }

        void RegisterRaw(uint flags, IntPtr hwnd)
        {
            var dev = new[] { new Native.RAWINPUTDEVICE { usUsagePage = 1, usUsage = 2, dwFlags = flags, hwndTarget = hwnd } };
            Native.RegisterRawInputDevices(dev, 1, (uint)Marshal.SizeOf(typeof(Native.RAWINPUTDEVICE)));
        }

        void Add(EvType t, int a, int b, int c)
        {
            Events.Add(new MacroEvent { T = sw.ElapsedMilliseconds, Type = t, A = a, B = b, C = c });
        }

        public void OnRawInput(IntPtr lParam)
        {
            if (!Active) return;
            RawCalls++;
            uint size = 256;
            if (Native.GetRawInputData(lParam, Native.RID_INPUT, rawBuf, ref size, headerSize) == uint.MaxValue) return;
            if (Marshal.ReadInt32(rawBuf, 0) != 0) return; // RIM_TYPEMOUSE = 0
            int m = (int)headerSize;
            ushort usFlags = (ushort)Marshal.ReadInt16(rawBuf, m);
            if ((usFlags & 1) != 0) return; // MOUSE_MOVE_ABSOLUTE (tablet/RDP) - not a delta
            int dx = Marshal.ReadInt32(rawBuf, m + 12);
            int dy = Marshal.ReadInt32(rawBuf, m + 16);
            if (dx != 0 || dy != 0) Add(EvType.Delta, dx, dy, 0);
        }

        IntPtr KeyboardProc(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0 && Active)
            {
                var s = Marshal.PtrToStructure<Native.KBDLLHOOKSTRUCT>(lParam);
                KbCalls++; if ((s.flags & 0x10) != 0) KbInjected++;
                // Injected input is recorded too: remote control (RustDesk, Chrome Remote Desktop) delivers
                // all input as injected. Own playback never runs while recording, so nothing to filter.
                if (!IgnoreKeys.Contains((int)s.vkCode))
                {
                    int msg = (int)wParam;
                    int ext = (int)(s.flags & 1);
                    if (msg == 0x100 || msg == 0x104) Add(EvType.KeyDown, (int)s.vkCode, (int)s.scanCode, ext);
                    else if (msg == 0x101 || msg == 0x105) Add(EvType.KeyUp, (int)s.vkCode, (int)s.scanCode, ext);
                }
            }
            return Native.CallNextHookEx(kbHook, nCode, wParam, lParam);
        }

        IntPtr MouseProc(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0 && Active)
            {
                var s = Marshal.PtrToStructure<Native.MSLLHOOKSTRUCT>(lParam);
                MsCalls++; if ((s.flags & 1) != 0) MsInjected++;
                {
                    int hi = (short)(s.mouseData >> 16);
                    switch ((int)wParam)
                    {
                        case 0x200: Add(EvType.Move, s.x, s.y, 0); break;
                        case 0x201: Add(EvType.Down, s.x, s.y, 0); break;
                        case 0x202: Add(EvType.Up, s.x, s.y, 0); break;
                        case 0x204: Add(EvType.Down, s.x, s.y, 1); break;
                        case 0x205: Add(EvType.Up, s.x, s.y, 1); break;
                        case 0x207: Add(EvType.Down, s.x, s.y, 2); break;
                        case 0x208: Add(EvType.Up, s.x, s.y, 2); break;
                        case 0x20B: Add(EvType.Down, s.x, s.y, hi == 1 ? 3 : 4); break;
                        case 0x20C: Add(EvType.Up, s.x, s.y, hi == 1 ? 3 : 4); break;
                        case 0x20A: Add(EvType.Wheel, s.x, s.y, hi); break;
                        case 0x20E: Add(EvType.HWheel, s.x, s.y, hi); break;
                    }
                }
            }
            return Native.CallNextHookEx(msHook, nCode, wParam, lParam);
        }
    }

    // Replays events with SendInput on a background thread.
    class Player
    {
        volatile bool stopRequested;
        volatile bool busy;
        public bool Busy => busy;

        bool relative;
        readonly Dictionary<long, MacroEvent> heldKeys = new Dictionary<long, MacroEvent>();
        readonly HashSet<int> heldButtons = new HashSet<int>();
        static readonly int InputSize = Marshal.SizeOf(typeof(Native.INPUT));

        /// <param name="repeat">0 = végtelen</param>
        /// <param name="done">called on the player thread; true if it finished without Stop()</param>
        public bool Play(List<MacroEvent> events, double speed, int repeat, bool relativeMouse, Action<bool> done)
        {
            if (busy || events == null || events.Count == 0) return false;
            busy = true;
            stopRequested = false;
            relative = relativeMouse;
            var th = new Thread(() => Run(events, speed, repeat, done)) { IsBackground = true, Priority = ThreadPriority.AboveNormal };
            th.Start();
            return true;
        }

        public void Stop() { stopRequested = true; }

        void Run(List<MacroEvent> events, double speed, int repeat, Action<bool> done)
        {
            Native.timeBeginPeriod(1);
            bool completed = false;
            try
            {
                var sw = new Stopwatch();
                for (int r = 0; repeat == 0 || r < repeat; r++)
                {
                    sw.Restart();
                    foreach (var e in events)
                    {
                        if (!WaitUntil(sw, e.T / speed)) return;
                        Send(e);
                    }
                    if (stopRequested) return;
                }
                completed = true;
            }
            finally
            {
                ReleaseAll();
                Native.timeEndPeriod(1);
                busy = false;
                done?.Invoke(completed);
            }
        }

        bool WaitUntil(Stopwatch sw, double targetMs)
        {
            while (true)
            {
                if (stopRequested) return false;
                double remaining = targetMs - sw.Elapsed.TotalMilliseconds;
                if (remaining <= 0) return true;
                if (remaining > 15) Thread.Sleep(10);
                else if (remaining > 2) Thread.Sleep(1);
                else Thread.SpinWait(100);
            }
        }

        void Send(MacroEvent e)
        {
            switch (e.Type)
            {
                case EvType.Move:
                    if (!relative) Mouse(Native.MOUSEEVENTF_MOVE | AbsFlags, e.A, e.B, 0, true);
                    break;
                case EvType.Delta:
                    if (relative) Mouse(Native.MOUSEEVENTF_MOVE, e.A, e.B, 0, false);
                    break;
                case EvType.Down:
                case EvType.Up:
                    {
                        bool down = e.Type == EvType.Down;
                        uint flags = ButtonFlag(e.C, down);
                        uint data = e.C == 3 ? 1u : e.C == 4 ? 2u : 0u;
                        if (relative) Mouse(flags, 0, 0, data, false);
                        else Mouse(flags | Native.MOUSEEVENTF_MOVE | AbsFlags, e.A, e.B, data, true);
                        if (down) heldButtons.Add(e.C); else heldButtons.Remove(e.C);
                        break;
                    }
                case EvType.Wheel:
                case EvType.HWheel:
                    {
                        uint flags = e.Type == EvType.Wheel ? Native.MOUSEEVENTF_WHEEL : Native.MOUSEEVENTF_HWHEEL;
                        if (relative) Mouse(flags, 0, 0, unchecked((uint)e.C), false);
                        else Mouse(flags | Native.MOUSEEVENTF_MOVE | AbsFlags, e.A, e.B, unchecked((uint)e.C), true);
                        break;
                    }
                case EvType.KeyDown:
                case EvType.KeyUp:
                    {
                        bool down = e.Type == EvType.KeyDown;
                        Key(e, down);
                        long id = ((long)e.A << 32) | ((long)e.B << 1) | (long)e.C;
                        if (down) heldKeys[id] = e; else heldKeys.Remove(id);
                        break;
                    }
            }
        }

        const uint AbsFlags = Native.MOUSEEVENTF_ABSOLUTE | Native.MOUSEEVENTF_VIRTUALDESK;

        static uint ButtonFlag(int button, bool down)
        {
            switch (button)
            {
                case 0: return down ? Native.MOUSEEVENTF_LEFTDOWN : Native.MOUSEEVENTF_LEFTUP;
                case 1: return down ? Native.MOUSEEVENTF_RIGHTDOWN : Native.MOUSEEVENTF_RIGHTUP;
                case 2: return down ? Native.MOUSEEVENTF_MIDDLEDOWN : Native.MOUSEEVENTF_MIDDLEUP;
                default: return down ? Native.MOUSEEVENTF_XDOWN : Native.MOUSEEVENTF_XUP;
            }
        }

        static void Mouse(uint flags, int x, int y, uint data, bool absolute)
        {
            if (absolute)
            {
                int vx = Native.GetSystemMetrics(Native.SM_XVIRTUALSCREEN);
                int vy = Native.GetSystemMetrics(Native.SM_YVIRTUALSCREEN);
                int vw = Math.Max(2, Native.GetSystemMetrics(Native.SM_CXVIRTUALSCREEN));
                int vh = Math.Max(2, Native.GetSystemMetrics(Native.SM_CYVIRTUALSCREEN));
                x = (int)Math.Round((x - vx) * 65535.0 / (vw - 1));
                y = (int)Math.Round((y - vy) * 65535.0 / (vh - 1));
            }
            var input = new Native.INPUT { type = Native.INPUT_MOUSE };
            input.u.mi = new Native.MOUSEINPUT { dx = x, dy = y, mouseData = data, dwFlags = flags };
            Native.SendInput(1, new[] { input }, InputSize);
        }

        static void Key(MacroEvent e, bool down)
        {
            var ki = new Native.KEYBDINPUT();
            uint flags = (e.C != 0 ? Native.KEYEVENTF_EXTENDEDKEY : 0) | (down ? 0 : Native.KEYEVENTF_KEYUP);
            if (e.B != 0)
            {
                // Scan codes are what DirectInput/raw-input games read.
                ki.wScan = (ushort)e.B;
                flags |= Native.KEYEVENTF_SCANCODE;
            }
            else ki.wVk = (ushort)e.A;
            ki.dwFlags = flags;
            var input = new Native.INPUT { type = Native.INPUT_KEYBOARD };
            input.u.ki = ki;
            Native.SendInput(1, new[] { input }, InputSize);
        }

        // Never leave a key or button stuck down in the game after stop.
        void ReleaseAll()
        {
            foreach (var e in heldKeys.Values) Key(e, false);
            heldKeys.Clear();
            foreach (int b in heldButtons) Mouse(ButtonFlag(b, false), 0, 0, b == 3 ? 1u : b == 4 ? 2u : 0u, false);
            heldButtons.Clear();
        }
    }
}
