// Extras: My List (movies saved for later), "Surprise me" (a random movie you haven't seen), the screensaver
// shown after the menus sit untouched for a while, and what happens when the sleep timer ends a movie.

using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Theater
{
    // Movies and collections saved with "Add to My List", kept in my-list.txt (one file path per line, newest first).
    class MyList
    {
        readonly List<string> keys = new List<string>();
        static string FilePath { get { return Path.Combine(Settings.Dir, "my-list.txt"); } }

        public static string Key(MediaItem it) { return it.Path ?? ("id:" + it.Id); }

        public static MyList Load()
        {
            var l = new MyList();
            try { if (File.Exists(FilePath)) foreach (var s in File.ReadAllLines(FilePath)) if (s.Trim() != "" && !l.keys.Contains(s.Trim(), StringComparer.OrdinalIgnoreCase)) l.keys.Add(s.Trim()); }
            catch { }
            return l;
        }

        void Save() { try { File.WriteAllLines(FilePath, keys.ToArray()); } catch { } }

        public bool Has(MediaItem it) { var k = Key(it); return keys.Any(x => string.Equals(x, k, StringComparison.OrdinalIgnoreCase)); }

        public void Toggle(MediaItem it)
        {
            var k = Key(it);
            int i = keys.FindIndex(x => string.Equals(x, k, StringComparison.OrdinalIgnoreCase));
            if (i >= 0) keys.RemoveAt(i); else keys.Insert(0, k);
            Save();
        }

        // The saved titles that are in the library right now (a USB drive's movies only while it's plugged in).
        public List<MediaItem> Items(Library lib)
        {
            var all = new Dictionary<string, MediaItem>(StringComparer.OrdinalIgnoreCase);
            foreach (var it in lib.Items)
            {
                all[Key(it)] = it;
                if (it.Children != null) foreach (var c in it.Children) all[Key(c)] = c;
            }
            var list = new List<MediaItem>();
            foreach (var k in keys) { MediaItem it; if (all.TryGetValue(k, out it)) list.Add(it); }
            return list;
        }
    }

    partial class TheaterForm
    {
        public MyList Saved = MyList.Load();

        public void ToggleMyList(MediaItem it)
        {
            bool adding = !Saved.Has(it);
            Saved.Toggle(it);
            Notify("\uE728", adding ? "Added to My List" : "Removed from My List", it.FullTitle, 4);
            RefreshHome();
        }

        // ---------- Surprise me ----------

        readonly Random rng = new Random();
        MediaItem lastSurprise;

        // A random movie you haven't finished or started; collections count by their movies.
        public void SurpriseMe()
        {
            // Whole movies only: not TV episodes or the bonus clips some collections hold.
            var pool = Lib.Flatten().Where(i => i.Kind == Kind.Movie && i.Path != null && (i.Parent == null || i.Duration >= 3600)).Where(i =>
            {
                var w = Hist.Get(i.Path);
                return w == null || (!w.Watched && w.Pos <= 30);
            }).ToList();
            if (pool.Count == 0) pool = Lib.Flatten().Where(i => i.Kind == Kind.Movie && i.Path != null).ToList();
            if (pool.Count == 0) { ShowToast("Add some movies first (Settings \u2192 Add a movie folder)", 4); Kick(); return; }
            if (pool.Count > 1 && lastSurprise != null) pool.Remove(lastSurprise);
            var it = pool[rng.Next(pool.Count)];
            lastSurprise = it;
            var sub = new List<string>();
            if (it.Year != "") sub.Add(it.Year);
            if (it.Duration > 0) sub.Add(Ui.Duration(it.Duration));
            if (it.Genres.Count > 0) sub.Add(string.Join(", ", it.Genres));
            ShowDialog(it.FullTitle, "How about this one?" + (sub.Count > 0 ? "   " + string.Join("   \u00B7   ", sub) : ""), new[] { "Play it", "Pick another", "Add to My List", "Cancel" }, i =>
            {
                if (i == 0) Open(it);
                else if (i == 1) SurpriseMe();
                else if (i == 2) { if (!Saved.Has(it)) ToggleMyList(it); }
            });
        }

        // ---------- screensaver ----------

        bool saverOn;

        public string ScreensaverLabel
        {
            get { return Cfg.Screensaver == "off" ? "Off" : "After " + Cfg.Screensaver + " minutes"; }
        }

        // Called by the slow timer: after the menus sit untouched for a while, a dim clock that moves around
        // (so nothing stays lit in one place on a TV) replaces them. Never during a movie or a countdown.
        void CheckScreensaver()
        {
            int minutes;
            if (saverOn || Player.Active || !int.TryParse(Cfg.Screensaver, out minutes) || minutes <= 0) return;
            if (WindowState == FormWindowState.Minimized || (dialog != null && dialog.Expires.HasValue) || Current.WantsText) return;
            var last = new[] { lastInput, lastMouse, lastOtherInput, lastLocalInput, startedAt }.Max();
            if ((DateTime.Now - last).TotalMinutes < minutes) return;
            saverOn = true;
            SetCursorHidden(true);
            Invalidate();
        }

        // Any key, button, mouse move or phone remote press first just wakes the menus up.
        bool WakeFromScreensaver()
        {
            if (SkipSplash()) return true;
            if (!saverOn) return false;
            saverOn = false;
            lastInput = DateTime.Now;
            Kick();
            return true;
        }

        void DrawScreensaver(Graphics g)
        {
            g.Clear(Color.Black);
            // A new spot each minute, picked from the time so it doesn't need a timer of its own.
            var now = DateTime.Now;
            var r = new Random(now.Hour * 60 + now.Minute + now.DayOfYear * 1440);
            float w = 560, h = 190;
            float x = 120 + (float)r.NextDouble() * (1920 - 240 - w), y = 100 + (float)r.NextDouble() * (1080 - 200 - h);
            Ui.Text(g, Ui.Clock(), Ui.F(84, 3), Color.FromArgb(150, 230, 230, 236), new RectangleF(x, y, w, 110), StringAlignment.Center);
            Ui.Text(g, now.ToString("dddd, MMMM d"), Ui.F(24), Color.FromArgb(95, 210, 210, 220), new RectangleF(x, y + 112, w, 36), StringAlignment.Center);
            Ui.Text(g, AppInfo.Name, Ui.F(18), Color.FromArgb(60, 210, 210, 220), new RectangleF(x, y + 150, w, 30), StringAlignment.Center);
        }

        // ---------- Game Room ----------
        // Eric's Game Room is the console-style launcher for games and this app. Switching starts it (or brings it to
        // the front if it's already open), then closes this app. A movie's place is saved as it closes, and Game Room's
        // Eric's Home Theater tile opens it again.

        public static string GameRoomExe()
        {
            try
            {
                string dir = null;
                using (var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall\EricsGameRoom"))
                    if (k != null) dir = k.GetValue("InstallLocation") as string;
                if (string.IsNullOrEmpty(dir)) dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Eric's Game Room");
                string exe = Path.Combine(dir, "EricsGameRoom.exe");
                return File.Exists(exe) ? exe : null;
            }
            catch { return null; }
        }

        public void SwitchToGameRoom()
        {
            string exe = GameRoomExe();
            if (exe == null)
            {
                ShowDialog("Eric's Game Room isn't on this PC",
                    "Install it with EricsGameRoom-Setup.exe, then come back here to switch. Game Room opens your games, and this app from its Eric's Home Theater tile.",
                    new[] { "OK" }, i => { });
                Kick();
                return;
            }
            if (testMode) { ShowToast("Switching to Game Room\u2026", 3); return; }
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe) { WorkingDirectory = Path.GetDirectoryName(exe), UseShellExecute = true });
            }
            catch (Exception ex)
            {
                ShowDialog("Couldn't open Eric's Game Room", ex.Message, new[] { "OK" }, i => { });
                Kick();
                return;
            }
            ShowToast("Switching to Game Room\u2026", 3);
            Kick();
            Update();
            // A moment for Game Room to appear before this window goes away, so the screen doesn't flash the desktop.
            var t = new Timer { Interval = 1200 };
            t.Tick += (s, e) => { t.Stop(); t.Dispose(); Close(); };
            t.Start();
        }

        // ---------- start-up splash ----------
        // A full-screen title card while the app opens: the logo grows in, the name fades up, a thin line fills,
        // then it fades away into the home screen. Any key, button or click skips it.

        const double SplashLength = 2.8, SplashFadeAt = 2.2;
        DateTime splashStart = DateTime.MaxValue;   // MaxValue: waiting for the window to show (drawn as the first frame)
        int splashFrames;
        double splashTestT = -1;   // render test: draw this moment of the splash
        readonly Timer splashTimer = new Timer { Interval = 16 };

        double SplashT { get { return splashTestT >= 0 ? splashTestT : splashStart == DateTime.MaxValue ? 0 : Math.Max(0, (DateTime.Now - splashStart).TotalSeconds); } }
        bool SplashActive { get { return splashTestT >= 0 || (splashStart != DateTime.MinValue && SplashT < SplashLength); } }

        void StartSplash()
        {
            splashStart = DateTime.Now;
            splashTimer.Tick += (s, e) =>
            {
                if (!SplashActive) { splashTimer.Stop(); splashStart = DateTime.MinValue; }
                Invalidate();
            };
            splashTimer.Start();
        }

        // The splash's soft glow, computed pixel by pixel into a cached layer: GDI+'s gradient brush took ~40 ms a
        // frame at 1440p (and stretching a small one up was slower still), which made the splash stutter.
        System.Drawing.Bitmap glowBmp;
        int[] glowPx, glowLut = new int[1025];
        float[] glowCol;
        string glowKey;
        void DrawGlow(Graphics g, int W, int H, float cx, float cy, float rx, float ry, Color center)
        {
            if (W < 8 || H < 8 || rx < 2 || ry < 2) return;
            if (glowBmp == null || glowBmp.Width != W || glowBmp.Height != H)
            {
                if (glowBmp != null) glowBmp.Dispose();
                glowBmp = new System.Drawing.Bitmap(W, H, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
                glowPx = new int[W * H];
                glowCol = new float[W];
                glowKey = null;
            }
            int x0 = Math.Max(0, (int)(cx - rx)), x1 = Math.Min(W, (int)Math.Ceiling(cx + rx));
            int y0 = Math.Max(0, (int)(cy - ry)), y1 = Math.Min(H, (int)Math.Ceiling(cy + ry));
            if (x1 <= x0 || y1 <= y0) return;
            string key = string.Join("|", W, H, cx, cy, rx, ry, center.ToArgb());
            if (key != glowKey)
            {
            glowKey = key;
            // Alpha falls off in a straight line from the middle to the edge, like the gradient brush did.
            for (int i = 0; i <= 1024; i++)
            {
                double a = center.A * (1 - Math.Sqrt(i / 1024.0));
                int ai = (int)Math.Round(a);
                glowLut[i] = (ai << 24) | ((center.R * ai / 255) << 16) | ((center.G * ai / 255) << 8) | (center.B * ai / 255);
            }
            for (int x = x0; x < x1; x++) { float d = (x + 0.5f - cx) / rx; glowCol[x] = d * d; }
            for (int y = y0; y < y1; y++)
            {
                float dy = (y + 0.5f - cy) / ry, qy = dy * dy;
                int row = y * W;
                for (int x = x0; x < x1; x++)
                {
                    float q = qy + glowCol[x];
                    glowPx[row + x] = q < 1 ? glowLut[(int)(q * 1024)] : 0;
                }
            }
            var rect = new Rectangle(0, y0, W, y1 - y0);
            var data = glowBmp.LockBits(rect, System.Drawing.Imaging.ImageLockMode.WriteOnly, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
            try
            {
                for (int y = y0; y < y1; y++)
                    System.Runtime.InteropServices.Marshal.Copy(glowPx, y * W + x0, data.Scan0 + (y - y0) * data.Stride + x0 * 4, x1 - x0);
            }
            finally { glowBmp.UnlockBits(data); }
            }
            var cq = g.CompositingQuality;
            g.CompositingQuality = System.Drawing.Drawing2D.CompositingQuality.HighSpeed;
            g.DrawImage(glowBmp, new Rectangle(x0, y0, x1 - x0, y1 - y0), new Rectangle(x0, y0, x1 - x0, y1 - y0), GraphicsUnit.Pixel);
            g.CompositingQuality = cq;
        }

        bool SkipSplash()
        {
            if (!SplashActive || splashTestT >= 0) return false;
            double t = SplashT;
            // Already fading out: let the press through. Otherwise jump straight to the fade.
            if (t >= SplashFadeAt) return false;
            splashStart = DateTime.Now.AddSeconds(-SplashFadeAt);
            return true;
        }

        static float Ease(double x) { x = Math.Max(0, Math.Min(1, x)); return (float)(1 - Math.Pow(1 - x, 3)); }

        // Drawn over the whole window (not just the 16:9 area), after the home screen underneath.
        void DrawSplash(Graphics g, Size size)
        {
            double t = SplashT;
            float fade = t < SplashFadeAt ? 1 : 1 - Ease((t - SplashFadeAt) / (SplashLength - SplashFadeAt));
            if (fade <= 0) return;
            var state = g.Save();
            g.ResetTransform();
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.None;
            g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.None;
            var full = new RectangleF(0, 0, size.Width, size.Height);
            if (fade >= 1) g.Clear(Ui.Bg);
            else using (var b = new SolidBrush(Color.FromArgb((int)(255 * fade), Ui.Bg))) g.FillRectangle(b, full);
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;

            float s = Math.Min(size.Width / 1920f, size.Height / 1080f);
            if (s <= 0) { g.Restore(state); return; }
            float cx = size.Width / 2f, cy = size.Height / 2f;

            // A soft glow in the theme color behind the logo.
            float glowR = 620 * s * (0.85f + 0.15f * Ease(t / 1.2));
            DrawGlow(g, size.Width, size.Height, cx, cy - 60 * s, glowR, glowR * 0.75f, Color.FromArgb((int)(60 * fade * Ease(t / 0.8)), Ui.Accent));

            g.TranslateTransform(cx, cy);
            g.ScaleTransform(s, s);

            // Logo: the play badge grows in with a slight overshoot.
            float grow = Ease(t / 0.6);
            float pop = grow < 1 ? grow * 1.08f : 1;
            if (t > 0.6 && t < 0.9) pop = 1.08f - 0.08f * Ease((t - 0.6) / 0.3);
            float L = 150 * pop;
            int la = (int)(255 * fade * grow);
            var logo = new RectangleF(-L / 2, -150 - L / 2, L, L);
            Ui.FillRound(g, Color.FromArgb(la, Ui.Accent), logo, L * 0.25f);
            using (var b = new SolidBrush(Color.FromArgb(la, Ui.Bg)))
                g.FillPolygon(b, new[] { new PointF(-L * 0.17f, -150 - L * 0.25f), new PointF(L * 0.25f, -150), new PointF(-L * 0.17f, -150 + L * 0.25f) });

            // Name and tagline fade up.
            float nameIn = Ease((t - 0.35) / 0.6);
            Ui.Text(g, AppInfo.Name, Ui.F(64, 2), Color.FromArgb((int)(255 * fade * nameIn), Ui.Ink),
                new RectangleF(-900, -20 + 24 * (1 - nameIn), 1800, 90), StringAlignment.Center, StringAlignment.Center);
            float tagIn = Ease((t - 0.7) / 0.6);
            Ui.Text(g, "Your movies, on the big screen", Ui.F(26), Color.FromArgb((int)(255 * fade * tagIn), Ui.Dim),
                new RectangleF(-900, 78, 1800, 44), StringAlignment.Center, StringAlignment.Center);

            // Loading line.
            float lineIn = Ease((t - 0.5) / 0.4), fill = Ease((t - 0.6) / 1.5);
            var track = new RectangleF(-160, 190, 320, 6);
            Ui.FillRound(g, Color.FromArgb((int)(50 * fade * lineIn), 255, 255, 255), track, 3);
            if (fill > 0) Ui.FillRound(g, Color.FromArgb((int)(255 * fade * lineIn), Ui.Accent), new RectangleF(track.X, track.Y, track.Width * fill, track.Height), 3);

            g.Restore(state);
        }

        // ---------- sleep timer ----------

        [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

        // The sleep timer stopped the movie: say so, then let the screen go dark (any input wakes it).
        public void SleepTimerDone()
        {
            Notify("\uE708", "Sleep timer", "The movie stopped. Good night!", 30);
            Kick();
            var t = new Timer { Interval = 4000 };
            t.Tick += (s, e) =>
            {
                t.Stop();
                t.Dispose();
                if (Player.Active || testMode) return;
                saverOn = true;
                SetCursorHidden(true);
                Invalidate();
                // Ask the screen to sleep (SC_MONITORPOWER, 2 = off). Moving the mouse or pressing a key turns it back on.
                try { SendMessage(Handle, 0x0112, (IntPtr)0xF170, (IntPtr)2); } catch { }
            };
            t.Start();
        }
    }
}
