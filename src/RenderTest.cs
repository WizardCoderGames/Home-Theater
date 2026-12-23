// Automated check: `Theater.exe --render <dir>` draws the menus to PNG files without opening a window, at several
// window sizes and with keyboard and controller hints, so cut-off text can be spotted. Use with THEATER_DATA_DIR
// pointing at a test copy of the data folder.

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace Theater
{
    partial class TheaterForm
    {
        public static void RenderTest(string dir)
        {
            Directory.CreateDirectory(dir);
            var f = new TheaterForm();
            f.testMode = true;
            f.splashStart = DateTime.MinValue;
            var cached = LibraryCache.Load(f.Cfg.Roots);
            if (cached != null) { f.Lib = cached; foreach (var sc in f.stack) sc.Refresh(); }
            Ui.Smooth = false;
            var log = new List<string>();
            log.Add("library items: " + f.Lib.Items.Count);
            try
            {
                string events = "";
                f.pad.ConnectionChanged = (on, first) => events += (on ? "connected" : "disconnected") + (first ? "(startup) " : " ");
                var sw = System.Diagnostics.Stopwatch.StartNew();
                f.pad.ScanNow();
                long scanMs = sw.ElapsedMilliseconds;
                sw.Restart();
                for (int i = 0; i < 30; i++) f.pad.Poll(false);
                log.Add("controllers: " + (f.pad.AnyConnected ? f.pad.ConnectedName + " (" + f.pad.Style + ")" : "none") + "  events: " + events
                    + "  first scan " + scanMs + " ms, 30 polls " + sw.ElapsedMilliseconds + " ms");
            }
            catch (Exception ex) { log.Add("controller check failed: " + ex); }

            Action<string> shot = name =>
            {
                foreach (var size in new[] { new Size(1920, 1080), new Size(1280, 720), new Size(1280, 1024) })
                    foreach (string mode in new[] { "", "xbox", "ps" })
                    {
                        bool pad = mode != "";
                        if (size.Width != 1920 && pad) continue;
                        if (pad) f.pad.Style = mode;
                        f.UsingController = pad;
                        f.barKey = null;
                        f.ClientSize = size;
                        for (int i = 0; i < 60 && f.Current.Animate(); i++) { }
                        using (var bmp = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppArgb))
                        {
                            using (var g = Graphics.FromImage(bmp))
                                f.OnPaint(new PaintEventArgs(g, new Rectangle(Point.Empty, size)));
                            string file = Path.Combine(dir, name + "_" + size.Width + "x" + size.Height + (pad ? "_" + mode : "") + ".png");
                            bmp.Save(file, ImageFormat.Png);
                        }
                    }
                log.Add(name + ": " + f.Current.Name + (f.dialog != null ? " / dialog " + f.dialog.Title : ""));
            };

            try
            {
                shot("01_home");
                f.Route(Act.Down); f.Route(Act.Down); shot("02_home_row2");
                f.Route(Act.Up); f.Route(Act.Up); f.Route(Act.Up); f.Route(Act.Up); shot("03_home_top");
                f.GoHome();
                f.Push(new GridScreen(f, "All Movies", f.Lib.Items)); shot("04_all_movies");
                for (int i = 0; i < 6; i++) f.Route(Act.Down);
                shot("05_all_movies_down");
                f.GoHome();
                f.Push(new GridScreen(f, "Genres", f.GenreItems())); shot("06_genres");
                f.GoHome();
                if (f.Lib.Items.Count > 0)
                {
                    var it = f.Lib.Items.Find(m => m.Kind == Kind.Movie) ?? f.Lib.Items[0];
                    f.ItemMenu(it); shot("07_item_menu");
                    f.dialog = null;
                    f.EditGenres(it, 0); shot("08_genres_dialog");
                    f.dialog.Sel = f.dialog.Options.Length - 1; shot("09_genres_dialog_end");
                    f.dialog = null;
                }
                f.Push(new SettingsScreen(f)); shot("10_settings");
                for (int i = 0; i < 12; i++) f.Route(Act.Down);
                shot("11_settings_down");
                for (int i = 0; i < 30; i++) f.Route(Act.Down);
                shot("12_settings_end");
                f.GoHome();
                f.Push(new InfoScreen(f));
                for (int i = 0; i < 60 && (f.Stats.CpuName == "" || f.Stats.DriveList.Count == 0 || f.Stats.Gpus.Count == 0); i++) { Application.DoEvents(); System.Threading.Thread.Sleep(200); }
                for (int i = 0; i < 25; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(200); }
                shot("13_info");
                f.GoHome();
                f.Push(new WifiScreen(f)); shot("14_wifi");
                f.GoHome();
                f.AskExit(); shot("15_exit");
                f.dialog = null;
                f.Notify("\uE7F8", "USB drive plugged in", "SanDisk Ultra (E:) \u00B7 12 videos added to your library", 60);
                f.Notify("\uE896", "An update is ready to install", "Version 1.8.0 installs when the movie ends", 60);
                f.ShowToast("Animations turned off to keep things snappy on this PC", 60);
                shot("16_notes");
                System.Threading.Thread.Sleep(500);
                shot("16_notes_settled");
                f.notes.Clear(); f.toast = null;
                var movies = f.Lib.Flatten().Where(m => m.Kind == Kind.Movie).Take(3).ToList();
                foreach (var m in movies) if (!f.Saved.Has(m)) f.Saved.Toggle(m);
                f.notes.Clear();
                f.RefreshHome();
                f.GoHome();
                f.Route(Act.Down); f.Route(Act.Down);
                shot("17_my_list");
                f.GoHome();
                f.Route(Act.Up); f.Route(Act.Up); f.Route(Act.Up); f.Route(Act.Up);
                for (int i = 0; i < 3; i++) f.Route(Act.Right);
                shot("18_surprise_pill");
                f.SurpriseMe(); shot("19_surprise_dialog");
                f.dialog = null;
                if (movies.Count > 0) { f.ItemMenu(movies[0]); shot("20_item_menu_mylist"); f.dialog = null; }
                f.saverOn = true; shot("21_screensaver"); f.saverOn = false;
                f.Push(new SettingsScreen(f));
                for (int i = 0; i < 12; i++) f.Route(Act.Down);
                shot("22_settings_screensaver");
                f.GoHome();
                foreach (var st in new[] { 0.3, 0.9, 1.8, 2.5 }) { f.splashTestT = st; shot("25_splash_" + st.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture).Replace(".", "_")); }
                f.splashTestT = -1;
                log.Add("game room exe: " + (GameRoomExe() ?? "none"));
                f.GoHome(); f.Route(Act.Up); f.Route(Act.Up); f.Route(Act.Up); f.Route(Act.Up);
                for (int i = 0; i < 4; i++) f.Route(Act.Right);
                shot("26_gameroom_pill");
                f.SwitchToGameRoom(); log.Add("switch (test): " + (f.toast ?? "no toast")); f.toast = null;
                f.AskExit(); shot("27_exit_menu"); f.dialog = null;
                f.GoHome();
                log.Add("phone link: " + f.PhoneLinkUrl);
                f.TogglePhoneCode(); log.Add("R3 on menus: " + (f.dialog != null ? f.dialog.Title : "toast")); f.dialog = null; f.toast = null;
                f.Push(new SettingsScreen(f)); for (int i = 0; i < 30; i++) f.Route(Act.Down); shot("24_settings_phone"); f.GoHome();
                f.GoHome();
            }
            catch (Exception ex) { log.Add("ERROR " + ex); }
            File.WriteAllLines(Path.Combine(dir, "render.txt"), log.ToArray());
            try { f.server = null; f.Dispose(); } catch { }
            Environment.Exit(0);
        }

        bool testMode;
    }
}
