// Game controllers. Xbox-style controllers (and most PC gamepads) are read through Windows' XInput; PlayStation
// (DualShock 4, DualSense) and Nintendo Switch Pro controllers, which XInput can't see, through the older winmm
// joystick API. Buttons and sticks become the same actions as the keyboard and phone remote, by position: the
// bottom face button is OK on Xbox and PlayStation, A (right) on Nintendo.

using System;
using System.Runtime.InteropServices;

namespace Theater
{
    class Gamepad
    {
        // ---------- XInput ----------

        [StructLayout(LayoutKind.Sequential)]
        struct XInputGamepad
        {
            public ushort Buttons;
            public byte LeftTrigger, RightTrigger;
            public short ThumbLX, ThumbLY, ThumbRX, ThumbRY;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct XInputState
        {
            public uint PacketNumber;
            public XInputGamepad Pad;
        }

        [DllImport("xinput1_4.dll", EntryPoint = "XInputGetState")] static extern int GetState14(int user, out XInputState state);
        [DllImport("xinput9_1_0.dll", EntryPoint = "XInputGetState")] static extern int GetState91(int user, out XInputState state);

        const ushort DPadUp = 0x0001, DPadDown = 0x0002, DPadLeft = 0x0004, DPadRight = 0x0008, Start = 0x0010, BackBtn = 0x0020, RS = 0x0080,
            LB = 0x0100, RB = 0x0200, A = 0x1000, B = 0x2000, X = 0x4000, Y = 0x8000;

        // ---------- winmm (PlayStation / Nintendo / other HID gamepads) ----------

        [StructLayout(LayoutKind.Sequential)]
        struct JoyInfoEx
        {
            public int dwSize, dwFlags;
            public int dwXpos, dwYpos, dwZpos, dwRpos, dwUpos, dwVpos;
            public int dwButtons, dwButtonNumber, dwPOV, dwReserved1, dwReserved2;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct JoyCaps
        {
            public ushort wMid, wPid;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string szPname;
            public int wXmin, wXmax, wYmin, wYmax, wZmin, wZmax, wNumButtons, wPeriodMin, wPeriodMax;
            public int wRmin, wRmax, wUmin, wUmax, wVmin, wVmax, wCaps, wMaxAxes, wNumAxes, wMaxButtons;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string szRegKey;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szOEMVxD;
        }

        [DllImport("winmm.dll")] static extern int joyGetPosEx(int id, ref JoyInfoEx info);
        [DllImport("winmm.dll", CharSet = CharSet.Unicode, EntryPoint = "joyGetDevCapsW")] static extern int joyGetDevCaps(IntPtr id, ref JoyCaps caps, int size);
        [DllImport("winmm.dll")] static extern int joyConfigChanged(int flags);

        const int JoyReturnAll = 0xFF, JoyReturnPovCts = 0x200;
        const ushort VidMicrosoft = 0x045E, VidSony = 0x054C, VidNintendo = 0x057E;
        const int MaxJoy = 8;

        class Joy { public bool On; public string Style = "generic", Name = ""; public ushort Vid; }

        // ---------- state ----------

        readonly Action<Act> send;
        bool useOld, xinputMissing, winmmMissing;
        readonly bool[] xConnected = new bool[4];
        readonly Joy[] joys = new Joy[MaxJoy];
        DateTime nextScan = DateTime.MinValue;
        bool scanned;
        ushort lastButtons;
        bool lastLT, lastRT;
        Act heldDir = Act.None;
        DateTime nextRepeat;

        /// <summary>How the controller in use labels its buttons: "xbox", "ps", "nintendo" or "generic".</summary>
        public string Style = "xbox";
        public bool AnyConnected { get; private set; }
        public string ConnectedName { get; private set; }
        /// <summary>A controller was plugged in (true) or the last one unplugged (false); the second value is true for
        /// the very first check after the app opens.</summary>
        public Action<bool, bool> ConnectionChanged;

        public Gamepad(Action<Act> send)
        {
            this.send = send;
            for (int i = 0; i < MaxJoy; i++) joys[i] = new Joy();
            ConnectedName = "";
        }

        bool ReadX(int user, out XInputState s)
        {
            s = new XInputState();
            if (xinputMissing) return false;
            try { return (useOld ? GetState91(user, out s) : GetState14(user, out s)) == 0; }
            catch (DllNotFoundException)
            {
                if (!useOld) { useOld = true; return ReadX(user, out s); }
                xinputMissing = true;
                return false;
            }
            catch (EntryPointNotFoundException) { xinputMissing = true; return false; }
        }

        bool ReadJoy(int id, out JoyInfoEx j)
        {
            j = new JoyInfoEx { dwSize = Marshal.SizeOf(typeof(JoyInfoEx)), dwFlags = JoyReturnAll | JoyReturnPovCts };
            if (winmmMissing) return false;
            try { return joyGetPosEx(id, ref j) == 0; }
            catch (Exception) { winmmMissing = true; return false; }
        }

        // Looks for controllers being plugged in or unplugged, every 2 seconds. Asking empty slots takes ~100+ ms,
        // so it runs on a background thread and the result is picked up by the next Poll (on the UI thread).
        class ScanResult { public bool[] X = new bool[4]; public Joy[] Joys = new Joy[MaxJoy]; }
        volatile bool scanBusy;
        volatile ScanResult scanDone;

        ScanResult DoScan(bool[] knownOn, ushort[] knownVid, bool reloadConfig)
        {
            var r = new ScanResult();
            XInputState s;
            for (int i = 0; i < 4; i++) r.X[i] = ReadX(i, out s);
            for (int id = 0; id < MaxJoy; id++) r.Joys[id] = new Joy();
            if (winmmMissing) return r;
            // Asking Windows to reload the joystick list is heavy and disturbs other programs reading controllers
            // (like a game being played), so it only happens when a device was plugged in or removed, or once a minute.
            if (reloadConfig)
                try { joyConfigChanged(0); } catch { winmmMissing = true; return r; }
            for (int id = 0; id < MaxJoy; id++)
            {
                var jj = r.Joys[id];
                JoyInfoEx j;
                bool present = ReadJoy(id, out j);
                if (present)
                {
                    ushort vid = knownVid[id];
                    if (!knownOn[id])
                    {
                        var caps = new JoyCaps();
                        try { if (joyGetDevCaps((IntPtr)id, ref caps, Marshal.SizeOf(typeof(JoyCaps))) != 0) present = false; }
                        catch { present = false; }
                        vid = caps.wMid;
                    }
                    jj.Vid = vid;
                    jj.Style = vid == VidSony ? "ps" : vid == VidNintendo ? "nintendo" : "generic";
                    jj.Name = vid == VidSony ? "PlayStation controller" : vid == VidNintendo ? "Nintendo controller" : "Controller";
                }
                jj.On = present;
            }
            return r;
        }

        volatile bool configDirty = true;
        DateTime nextConfig = DateTime.MinValue;

        /// <summary>The window got WM_DEVICECHANGE: something was plugged in or removed. Look again right away.</summary>
        public void DevicesChanged() { configDirty = true; nextScan = DateTime.MinValue; }

        void StartScan()
        {
            if (scanBusy) return;
            scanBusy = true;
            bool reload = configDirty || DateTime.Now >= nextConfig;
            if (reload) { configDirty = false; nextConfig = DateTime.Now.AddSeconds(60); }
            var on = new bool[MaxJoy];
            var vid = new ushort[MaxJoy];
            for (int i = 0; i < MaxJoy; i++) { on[i] = joys[i].On; vid[i] = joys[i].Vid; }
            System.Threading.ThreadPool.QueueUserWorkItem(_ =>
            {
                try { scanDone = DoScan(on, vid, reload); }
                catch { }
                finally { scanBusy = false; }
            });
        }

        void ApplyScan(ScanResult r)
        {
            int xCount = 0;
            for (int i = 0; i < 4; i++) { xConnected[i] = r.X[i]; if (r.X[i]) xCount++; }
            for (int i = 0; i < MaxJoy; i++) joys[i] = r.Joys[i];

            // Xbox and other XInput pads also show up as winmm joysticks; don't read those twice.
            bool any = xCount > 0;
            string name = xCount > 0 ? "Xbox controller" : "";
            foreach (var jj in joys)
            {
                if (!jj.On || !UseJoy(jj, xCount)) continue;
                if (!any) name = jj.Name;
                any = true;
            }
            bool first = !scanned;
            scanned = true;
            if (any != AnyConnected || first)
            {
                AnyConnected = any;
                ConnectedName = name;
                if (any && xCount == 0) foreach (var jj in joys) if (jj.On && UseJoy(jj, xCount)) { Style = jj.Style; break; }
                if (any && xCount > 0) Style = "xbox";
                if (ConnectionChanged != null && (any || !first)) ConnectionChanged(any, first);
            }
        }

        /// <summary>For tests: scan for controllers now, on this thread.</summary>
        public void ScanNow()
        {
            var on = new bool[MaxJoy];
            var vid = new ushort[MaxJoy];
            for (int i = 0; i < MaxJoy; i++) { on[i] = joys[i].On; vid[i] = joys[i].Vid; }
            ApplyScan(DoScan(on, vid, true));
        }

        static bool UseJoy(Joy j, int xCount)
        {
            if (j.Vid == VidMicrosoft) return false;
            if (j.Vid == VidSony || j.Vid == VidNintendo) return true;
            return xCount == 0;   // an unknown pad might be an XInput one seen twice: only when no XInput pad is there
        }

        // Call ~30 times a second. acceptInput is false while another app is in front: connections are still
        // tracked, but buttons do nothing (and a button held then doesn't fire when the app comes back).
        public void Poll(bool acceptInput)
        {
            var done = scanDone;
            if (done != null) { scanDone = null; ApplyScan(done); }
            if (DateTime.Now >= nextScan)
            {
                StartScan();
                nextScan = DateTime.Now.AddSeconds(acceptInput ? 2 : 6);   // slower while another app is in front
            }

            ushort buttons = 0;
            byte lt = 0, rt = 0;
            short lx = 0, ly = 0;
            bool lost = false;
            for (int i = 0; i < 4; i++)
            {
                if (!xConnected[i]) continue;
                XInputState s;
                if (!ReadX(i, out s)) { xConnected[i] = false; lost = true; continue; }
                if (s.Pad.Buttons != 0 || s.Pad.LeftTrigger > 100 || s.Pad.RightTrigger > 100) Style = "xbox";
                buttons |= s.Pad.Buttons;
                lt = Math.Max(lt, s.Pad.LeftTrigger);
                rt = Math.Max(rt, s.Pad.RightTrigger);
                if (Math.Abs((int)s.Pad.ThumbLX) > Math.Abs((int)lx)) lx = s.Pad.ThumbLX;
                if (Math.Abs((int)s.Pad.ThumbLY) > Math.Abs((int)ly)) ly = s.Pad.ThumbLY;
            }
            int xCount = 0;
            foreach (bool c in xConnected) if (c) xCount++;
            for (int id = 0; id < MaxJoy; id++)
            {
                var jj = joys[id];
                if (!jj.On || !UseJoy(jj, xCount)) continue;
                JoyInfoEx j;
                if (!ReadJoy(id, out j)) { jj.On = false; lost = true; continue; }
                ushort b = JoyButtons(jj.Style, j.dwButtons);
                if (j.dwPOV >= 0 && j.dwPOV < 36000)
                {
                    int pov = j.dwPOV;
                    if (pov >= 31500 || pov <= 4500) b |= DPadUp;
                    if (pov >= 4500 && pov <= 13500) b |= DPadRight;
                    if (pov >= 13500 && pov <= 22500) b |= DPadDown;
                    if (pov >= 22500 && pov <= 31500) b |= DPadLeft;
                }
                bool l2 = (j.dwButtons & (1 << 6)) != 0, r2 = (j.dwButtons & (1 << 7)) != 0;
                if (b != 0 || l2 || r2) Style = jj.Style;
                buttons |= b;
                if (l2) lt = 255;
                if (r2) rt = 255;
                // winmm axes run 0..65535 with the middle at 32767; down is positive.
                short sx = (short)Math.Max(-32768, Math.Min(32767, j.dwXpos - 32767));
                short sy = (short)Math.Max(-32768, Math.Min(32767, 32767 - j.dwYpos));
                if (Math.Abs((int)sx) > Math.Abs((int)lx)) lx = sx;
                if (Math.Abs((int)sy) > Math.Abs((int)ly)) ly = sy;
            }
            if (lost) nextScan = DateTime.MinValue;   // a controller went away: re-check right now

            ushort pressed = (ushort)(buttons & ~lastButtons);
            lastButtons = buttons;
            bool ltDown = lt > 100, rtDown = rt > 100;
            bool ltPressed = ltDown && !lastLT, rtPressed = rtDown && !lastRT;
            lastLT = ltDown;
            lastRT = rtDown;

            const int dead = 16000;
            Act dir = Act.None;
            if ((buttons & DPadUp) != 0 || ly > dead) dir = Act.Up;
            else if ((buttons & DPadDown) != 0 || ly < -dead) dir = Act.Down;
            else if ((buttons & DPadLeft) != 0 || lx < -dead) dir = Act.Left;
            else if ((buttons & DPadRight) != 0 || lx > dead) dir = Act.Right;

            if (!acceptInput) { heldDir = dir; nextRepeat = DateTime.Now.AddMilliseconds(400); return; }

            // Buttons fire once when pressed.
            if ((pressed & A) != 0) send(Act.Ok);
            if ((pressed & B) != 0) send(Act.Back);
            if ((pressed & X) != 0) send(Act.PlayPause);
            if ((pressed & Y) != 0) send(Act.Info);
            if ((pressed & Start) != 0) send(Act.Menu);
            if ((pressed & BackBtn) != 0) send(Act.Home);
            if ((pressed & LB) != 0) send(Act.Rewind);
            if ((pressed & RB) != 0) send(Act.Forward);
            if ((pressed & RS) != 0) send(Act.Phone);   // right stick pressed in: show the phone remote code
            if (ltPressed) send(Act.VolDown);
            if (rtPressed) send(Act.VolUp);

            // D-pad or left stick: move, repeating while held.
            if (dir == Act.None) { heldDir = Act.None; return; }
            if (dir != heldDir)
            {
                heldDir = dir;
                send(dir);
                nextRepeat = DateTime.Now.AddMilliseconds(400);
            }
            else if (DateTime.Now >= nextRepeat)
            {
                send(dir);
                nextRepeat = DateTime.Now.AddMilliseconds(130);
            }
        }

        // winmm button numbers -> the Xbox layout used above (by position).
        static ushort JoyButtons(string style, int raw)
        {
            Func<int, bool> on = n => (raw & (1 << (n - 1))) != 0;
            ushort b = 0;
            if (style == "ps")
            {
                // DualShock 4 / DualSense: 1 Square, 2 Cross, 3 Circle, 4 Triangle, 5 L1, 6 R1, 9 Share/Create, 10 Options.
                if (on(2)) b |= A; if (on(3)) b |= B; if (on(1)) b |= X; if (on(4)) b |= Y;
                if (on(5)) b |= LB; if (on(6)) b |= RB; if (on(10)) b |= Start; if (on(9)) b |= BackBtn;
            }
            else if (style == "nintendo")
            {
                // Switch Pro: 1 B, 2 A, 3 Y, 4 X, 5 L, 6 R, 9 Minus, 10 Plus. Nintendo confirms with A (right).
                if (on(2)) b |= A; if (on(1)) b |= B; if (on(3)) b |= X; if (on(4)) b |= Y;
                if (on(5)) b |= LB; if (on(6)) b |= RB; if (on(10)) b |= Start; if (on(9)) b |= BackBtn;
            }
            else
            {
                if (on(1)) b |= A; if (on(2)) b |= B; if (on(3)) b |= X; if (on(4)) b |= Y;
                if (on(5)) b |= LB; if (on(6)) b |= RB; if (on(10)) b |= Start; if (on(9)) b |= BackBtn;
            }
            if (on(12)) b |= RS;   // right stick click (R3 / RS) on most DirectInput pads
            return b;
        }

        // What a button is called on the controller in use, e.g. "A" -> "✕" on PlayStation.
        public static string Label(string style, string xbox)
        {
            if (style == "ps")
                switch (xbox)
                {
                    case "A": return "\u2715"; case "B": return "\u25CB"; case "X": return "\u25A1"; case "Y": return "\u25B3";
                    case "LB": return "L1"; case "RB": return "R1"; case "LT": return "L2"; case "RT": return "R2";
                    case "Start": return "Options"; case "View": return "Share"; case "RS": return "R3";
                }
            if (style == "nintendo")
                switch (xbox)
                {
                    case "B": return "B"; case "A": return "A"; case "X": return "Y"; case "Y": return "X";
                    case "LB": return "L"; case "RB": return "R"; case "LT": return "ZL"; case "RT": return "ZR";
                    case "Start": return "+"; case "View": return "\u2212";
                }
            return xbox;
        }
    }
}