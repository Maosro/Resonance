using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace Resonance
{
    static class Log
    {
        static readonly object gate = new object();
        public static void Write(string s)
        {
            lock (gate) try { File.AppendAllText(Path.Combine(Settings.Dir, "resonance.log"), DateTime.Now.ToString("HH:mm:ss ") + s + Environment.NewLine); } catch { }
        }
        public static void Reset() { try { File.Delete(Path.Combine(Settings.Dir, "resonance.log")); } catch { } }
    }

    /// <summary>settings.ini next to the program: plain key=value lines.</summary>
    class Settings
    {
        public static readonly string Dir = AppDomain.CurrentDomain.BaseDirectory;
        static string FilePath { get { return Path.Combine(Dir, "settings.ini"); } }
        readonly Dictionary<string, string> kv = new Dictionary<string, string>();
        public volatile string Colors; public volatile int Fps; public volatile float Sensitivity;
        public volatile bool ShowTitle, PauseCovered, HideIcons, Listen, Light;
        public volatile string Lettering; public volatile float LyricDelay; // seconds
        public volatile int QueueOn, LyricsOn, ButtonsOn; // monitor number counted from 0, or -1 for off
        public bool ReadOnly;
        public volatile bool Off; // turned off for now; not saved, so it is always on after a start
        static readonly string[] Defaults = { "halo", "ink", "horizon", "orb" };

        public static readonly string[][] ColorNames =
        {
            new[] { "album", "From the album cover" }, new[] { "tide", "Tide" }, new[] { "ember", "Ember" },
            new[] { "meadow", "Meadow" }, new[] { "ultra", "Ultraviolet" }, new[] { "moon", "Moonlight" }
        };

        public static float[][] Preset(string n)
        {
            switch (n)
            {
                case "ember": return P(0.95f, 0.16f, 0.10f, 1f, 0.45f, 0.10f, 1f, 0.80f, 0.35f);
                case "meadow": return P(0.05f, 0.62f, 0.42f, 0.45f, 0.95f, 0.45f, 0.95f, 0.95f, 0.45f);
                case "ultra": return P(0.36f, 0.16f, 0.98f, 0.92f, 0.22f, 0.86f, 0.30f, 0.80f, 1f);
                case "moon": return P(0.32f, 0.42f, 0.62f, 0.68f, 0.76f, 0.92f, 1f, 0.96f, 0.90f);
                default: return P(0.04f, 0.45f, 0.72f, 0.10f, 0.88f, 0.80f, 1f, 0.52f, 0.36f); // tide
            }
        }
        static float[][] P(params float[] c) { return new[] { new[] { c[0], c[1], c[2] }, new[] { c[3], c[4], c[5] }, new[] { c[6], c[7], c[8] } }; }

        public Settings()
        {
            if (File.Exists(FilePath))
                foreach (var line in File.ReadAllLines(FilePath))
                {
                    int i = line.IndexOf('=');
                    if (i > 0) kv[line.Substring(0, i).Trim()] = line.Substring(i + 1).Trim();
                }
            Colors = Get("colors", "album");
            int f; Fps = int.TryParse(Get("fps", "60"), out f) ? Math.Max(10, Math.Min(240, f)) : 60;
            float s; Sensitivity = float.TryParse(Get("sensitivity", "1"), NumberStyles.Float, CultureInfo.InvariantCulture, out s) ? s : 1;
            int m; QueueOn = int.TryParse(Get("queue", "1"), out m) ? m : 1; LyricsOn = int.TryParse(Get("lyrics", "1"), out m) ? m : 1;
            ButtonsOn = int.TryParse(Get("buttons", "1"), out m) ? m : 1; Lettering = Get("lettering", "Panton");
            float ld; LyricDelay = float.TryParse(Get("lyricdelay", "-0.3"), NumberStyles.Float, CultureInfo.InvariantCulture, out ld) ? ld : -0.3f;
            Light = Get("light", "0") == "1";
            HideIcons = Get("hideicons", "1") == "1"; Listen = Get("listen", "1") == "1";
            ShowTitle = Get("title", "1") == "1"; PauseCovered = Get("pause", "1") == "1";
        }
        public const int LightFps = 30;
        public int Rate { get { return Light ? Math.Min(Fps, LightFps) : Fps; } } // frames a second
        string Get(string k, string d) { string v; return kv.TryGetValue(k, out v) && v != "" ? v : d; }

        public string SceneFor(int i) { lock (kv) return Get("scene" + i, Defaults[i % Defaults.Length]); }
        public void SetScene(int i, string n) { lock (kv) kv["scene" + i] = n; }

        public void Save()
        {
            if (ReadOnly) return;
            lock (kv)
            {
                kv["colors"] = Colors; kv["fps"] = Fps.ToString(); kv["sensitivity"] = Sensitivity.ToString(CultureInfo.InvariantCulture);
                kv["buttons"] = ButtonsOn.ToString(); kv["lettering"] = Lettering; kv["lyricdelay"] = LyricDelay.ToString(CultureInfo.InvariantCulture);
                kv["queue"] = QueueOn.ToString(); kv["lyrics"] = LyricsOn.ToString(); kv["hideicons"] = HideIcons ? "1" : "0"; kv["listen"] = Listen ? "1" : "0";
                kv["light"] = Light ? "1" : "0"; kv["title"] = ShowTitle ? "1" : "0"; kv["pause"] = PauseCovered ? "1" : "0";
                try { File.WriteAllLines(FilePath, kv.Select(p => p.Key + "=" + p.Value)); } catch (Exception e) { Log.Write("Could not save settings: " + e.Message); }
            }
        }

        public static string[] SceneNames()
        {
            return Directory.GetFiles(Path.Combine(Dir, "scenes"), "*.glsl").Select(Path.GetFileNameWithoutExtension)
                .Where(n => n != "common" && n != "overlay" && n != "light" && !n.EndsWith(".sim")).OrderBy(n => n).ToArray();
        }
    }

    /// <summary>A bare window that lives inside the desktop, between the wallpaper and the icons.</summary>
    class HostWindow : NativeWindow
    {
        public Action<int> OnCommand;
        public HostWindow(IntPtr parent, IntPtr after, Rectangle b)
        {
            var cp = new CreateParams();
            cp.Caption = parent == IntPtr.Zero ? ControlName : "Resonance";
            if (parent == IntPtr.Zero) cp.Style = unchecked((int)0x80000000); // hidden popup, for --shots
            else
            {
                var r = new RECT { L = b.Left, T = b.Top, R = b.Right, B = b.Bottom };
                Win.MapWindowPoints(IntPtr.Zero, parent, ref r, 2);
                b = new Rectangle(r.L, r.T, r.R - r.L, r.B - r.T);
                cp.Parent = parent;
                cp.Style = 0x40000000 | 0x04000000;                   // child, clip siblings
                cp.ExStyle = 0x80000 | 0x20 | 0x08000000 | 0x4;       // layered, click-through, never active, no parent notify
            }
            cp.X = b.X; cp.Y = b.Y; cp.Width = b.Width; cp.Height = b.Height;
            CreateHandle(cp);
            if (parent == IntPtr.Zero) return;
            Win.SetLayeredWindowAttributes(Handle, 0, 255, 2);
            Win.SetWindowPos(Handle, after, 0, 0, 0, 0, 0x1 | 0x2 | 0x10 | 0x40); // keep size and place, no activate, show
        }
        public const string ControlName = "Resonance.Control";
        public const int Command = 0x8000 + 77; // from a second copy of the program: 1 opens the menu, 2 quits, 3 turns it off or on
        protected override void WndProc(ref Message m)
        {
            if ((m.Msg == Command || m.Msg == 0x312) && OnCommand != null) { OnCommand(m.Msg == 0x312 ? ((int)m.WParam == 2 ? 3 : 1) : (int)m.WParam); return; }
            if (m.Msg == 0x14) { m.Result = (IntPtr)1; return; }  // no background erase, avoids flicker
            if (m.Msg == 0x84) { m.Result = (IntPtr)(-1); return; } // clicks belong to the desktop
            base.WndProc(ref m);
        }
    }

    class App : ApplicationContext
    {
        readonly Settings cfg = new Settings();
        readonly Audio audio = new Audio();
        readonly NowPlaying np = new NowPlaying();
        readonly List<View> views = new List<View>();
        readonly List<HostWindow> hosts = new List<HostWindow>();
        readonly HostWindow hidden = new HostWindow(IntPtr.Zero, IntPtr.Zero, new Rectangle(0, 0, 16, 16)); // OpenGL needs a window of its own
        readonly Lyrics lyrics; readonly Listener listener; readonly QueueWheel queue; readonly Icons icons;
        readonly IconLayer layer = new IconLayer();
        readonly Volume sound = new Volume();
        readonly Spotify spotify = new Spotify();
        readonly Renderer renderer;
        readonly NotifyIcon tray;
        readonly System.Windows.Forms.Timer watch;
        readonly string layout = Layout();
        bool closing; string shortcut, switchKey;

        static string Layout() { return string.Join("|", Screen.AllScreens.Select(s => s.DeviceName + s.Bounds)); }

        public App()
        {
            IntPtr parent, after;
            for (int i = 0; !Win.FindDesktop(out parent, out after); i++)
            {
                if (i > 60) throw new Exception("The Windows desktop was not found.");
                Thread.Sleep(500); // Explorer may still be starting
            }
            foreach (var s in Screen.AllScreens.OrderByDescending(s => s.Primary).ThenBy(s => s.Bounds.X))
            {
                var h = new HostWindow(parent, after, s.Bounds);
                hosts.Add(h);
                views.Add(new View { Hwnd = h.Handle, Bounds = s.Bounds, WorkArea = s.WorkingArea, Index = views.Count });
            }
            Log.Write("Attached to " + Win.ClassOf(parent) + " on " + views.Count + " monitor(s)");
            lyrics = new Lyrics(np, cfg); listener = new Listener(np, cfg, lyrics); queue = new QueueWheel(np, cfg, spotify);
            sound.Changed = audio.Relearn; sound.Start();
            audio.Start(); np.Start(); lyrics.Start(); listener.Start(); queue.Start();
            renderer = new Renderer(cfg, audio, np, views, hidden.Handle, lyrics, queue) { Icons = layer, Sound = sound };
            renderer.Start();

            icons = new Icons(cfg, layer);
            hidden.OnCommand = c => { if (c == 2) Quit(false); else if (c == 3) Switch(); else PopMenu(); };
            foreach (var k in new[] { Keys.R, Keys.M, Keys.W, Keys.V }) // the first one no other program uses
                if (Win.RegisterHotKey(hidden.Handle, 1, 0x4003, (uint)k)) { shortcut = "Ctrl+Alt+" + k; break; }
            Log.Write("Menu shortcut: " + (shortcut ?? "none free"));
            foreach (var k in new[] { Keys.Q, Keys.O, Keys.X, Keys.E }) // 0x4000: holding it down counts once
                if (Win.RegisterHotKey(hidden.Handle, 2, 0x4003, (uint)k)) { switchKey = "Ctrl+Alt+" + k; break; }
            Log.Write("On/off shortcut: " + (switchKey ?? "none free"));

            tray = new NotifyIcon { Icon = MakeIcon(), Text = "Resonance" + (shortcut != null ? " (" + shortcut + ")" : ""), Visible = true, ContextMenuStrip = new ContextMenuStrip() };
            tray.ContextMenuStrip.Opening += (o, e) => { BuildMenu(); e.Cancel = false; };
            tray.MouseUp += (o, e) =>
            {
                if (e.Button == MouseButtons.Left)
                    typeof(NotifyIcon).GetMethod("ShowContextMenu", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).Invoke(tray, null);
            };
            BuildMenu();

            watch = new System.Windows.Forms.Timer { Interval = 1500 };
            watch.Tick += (o, e) =>
            {
                if (closing) return;
                if (renderer.Failure != null)
                {
                    closing = true;
                    MessageBox.Show("Resonance could not draw: " + renderer.Failure.Message, "Resonance");
                    Quit(false);
                }
                // Explorer restarting destroys our windows; a changed monitor makes them the wrong size.
                else if (hosts.Any(h => h.Handle == IntPtr.Zero || !Win.IsWindow(h.Handle)) || Layout() != layout || renderer.Lost) Quit(true);
            };
            watch.Start();
        }

        /// <summary>Turns the wallpaper off, back to the normal desktop, or on again.</summary>
        void Switch()
        {
            if (closing) return;
            bool off = !cfg.Off;
            cfg.Off = off;
            if (off) { renderer.Paused = true; icons.Pause(true); }
            else { renderer.Paused = false; icons.Pause(false); }
            foreach (var h in hosts) if (h.Handle != IntPtr.Zero && Win.IsWindow(h.Handle)) Win.ShowWindowAsync(h.Handle, off ? 0 : 8);
            if (off) Win.RedrawWindow(Win.FindWindow("Progman", null), IntPtr.Zero, IntPtr.Zero, 0x1 | 0x80 | 0x4);
            tray.Text = "Resonance" + (off ? ", off" : "") + (shortcut != null ? " (" + shortcut + ")" : "");
            Log.Write(off ? "Turned off" : "Turned on");
        }

        void PopMenu()
        {
            if (closing) return;
            BuildMenu();
            Win.SetForegroundWindow(hidden.Handle); // so that clicking elsewhere closes it
            tray.ContextMenuStrip.Show(Cursor.Position);
        }

        ToolStripMenuItem Where(string name, int now, Action<int> set)
        {
            var sub = new ToolStripMenuItem(name);
            sub.DropDownItems.Add(Item("Off", now < 0, () => set(-1)));
            foreach (var v in views) { int i = v.Index; sub.DropDownItems.Add(Item("Monitor " + (i + 1) + (i == 0 ? " (main)" : ""), now == i, () => set(i))); }
            return sub;
        }

        ToolStripMenuItem Item(string text, bool on, Action a)
        {
            var m = new ToolStripMenuItem(text) { Checked = on };
            m.Click += (o, e) => { a(); cfg.Save(); };
            return m;
        }
        static string Nice(string n) { return char.ToUpper(n[0]) + n.Substring(1); }

        void BuildMenu()
        {
            var menu = tray.ContextMenuStrip;
            menu.Items.Clear();
            var t = np.Current;
            string head = t != null ? t.Title + (t.Artist != "" ? "  ·  " + t.Artist : "") : audio.Status == null ? "" : "Audio: " + audio.Status;
            menu.Items.Add(new ToolStripMenuItem(head.Length > 60 ? head.Substring(0, 60) + "…" : head.Replace("&", "&&")) { Enabled = false });
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(new ToolStripMenuItem((cfg.Off ? "Turn on" : "Turn off"), null, (o, e) => Switch()) { ShortcutKeyDisplayString = switchKey });
            menu.Items.Add(new ToolStripSeparator());
            foreach (var v in views)
            {
                int i = v.Index;
                var sub = new ToolStripMenuItem(views.Count == 1 ? "Scene" : "Scene on monitor " + (i + 1) + (i == 0 ? " (main)" : ""));
                foreach (var n in Settings.SceneNames()) { string name = n; sub.DropDownItems.Add(Item(Nice(n), cfg.SceneFor(i) == n, () => cfg.SetScene(i, name))); }
                menu.Items.Add(sub);
            }
            var words = Where("Lyrics" + (cfg.LyricsOn >= 0 && t != null && lyrics.Status != "" ? "  (" + lyrics.Status + ")" : ""), cfg.LyricsOn, i => cfg.LyricsOn = i);
            words.DropDownItems.Add(new ToolStripSeparator());
            var timing = new ToolStripMenuItem("Timing");
            foreach (float d in new[] { -0.6f, -0.45f, -0.3f, -0.15f, 0f, 0.1f, 0.2f, 0.35f, 0.5f, 0.75f, 1f, 1.5f })
            { float val = d; timing.DropDownItems.Add(Item(d == 0 ? "As reported" : Math.Abs(d).ToString("0.##") + " s " + (d < 0 ? "earlier" : "later") + (d == -0.3f ? "  (normal)" : ""), Math.Abs(cfg.LyricDelay - d) < 0.01f, () => cfg.LyricDelay = val)); }
            words.DropDownItems.Add(timing);
            if (Listener.Installed) words.DropDownItems.Add(Item("Listen to songs with missing or weak timing", cfg.Listen, () => cfg.Listen = !cfg.Listen));
            menu.Items.Add(words);
            var letters = new ToolStripMenuItem("Lettering");
            foreach (var n in Fonts.Names) { string name = n; letters.DropDownItems.Add(Item(n, cfg.Lettering == n, () => cfg.Lettering = name)); }
            menu.Items.Add(letters);
            var wheel = Where("Queue circle", cfg.QueueOn, i => cfg.QueueOn = i);
            wheel.DropDownItems.Add(new ToolStripSeparator());
            if (spotify.Error != null) wheel.DropDownItems.Add(new ToolStripMenuItem(spotify.Error) { Enabled = false });
            wheel.DropDownItems.Add(spotify.Connected ? Item("Disconnect Spotify", false, spotify.Disconnect) : Item("Show upcoming songs from Spotify…", false, () => { spotify.ShowDialog(); }));
            menu.Items.Add(wheel);
            menu.Items.Add(Where("Player buttons", cfg.ButtonsOn, i => cfg.ButtonsOn = i));
            var cols = new ToolStripMenuItem("Colours");
            foreach (var c in Settings.ColorNames) { string id = c[0]; cols.DropDownItems.Add(Item(c[1], cfg.Colors == id, () => cfg.Colors = id)); }
            menu.Items.Add(cols);
            var sens = new ToolStripMenuItem("Reaction strength");
            foreach (var x in new[] { new { N = "Gentle", V = 0.65f }, new { N = "Normal", V = 1f }, new { N = "Strong", V = 1.35f } })
            { float val = x.V; sens.DropDownItems.Add(Item(x.N, Math.Abs(cfg.Sensitivity - val) < 0.01f, () => cfg.Sensitivity = val)); }
            menu.Items.Add(sens);
            var fps = new ToolStripMenuItem("Frame rate" + (cfg.Light ? "  (at most " + Settings.LightFps + " in light mode)" : ""));
            foreach (int f in new[] { 30, 60, 90, 144 }) { int val = f; fps.DropDownItems.Add(Item(f + " fps", cfg.Fps == f, () => cfg.Fps = val)); }
            menu.Items.Add(fps);
            menu.Items.Add(Item("Light mode, for weaker PCs", cfg.Light, () => cfg.Light = !cfg.Light));
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(Item("Show song title", cfg.ShowTitle, () => cfg.ShowTitle = !cfg.ShowTitle));
            menu.Items.Add(Item("Hide icons unless the mouse is on the left", cfg.HideIcons, () => cfg.HideIcons = !cfg.HideIcons));
            menu.Items.Add(Item("Pause behind full windows", cfg.PauseCovered, () => cfg.PauseCovered = !cfg.PauseCovered));
            menu.Items.Add(Item("Start with Windows", File.Exists(Shortcut), ToggleStartup));
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(Item("Quit", false, () => Quit(false)));
        }

        static string Shortcut { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Startup), "Resonance.lnk"); } }

        static void ToggleStartup()
        {
            try
            {
                if (File.Exists(Shortcut)) { File.Delete(Shortcut); return; }
                Type t = Type.GetTypeFromProgID("WScript.Shell");
                object shell = Activator.CreateInstance(t);
                var call = System.Reflection.BindingFlags.InvokeMethod; var set = System.Reflection.BindingFlags.SetProperty;
                object link = t.InvokeMember("CreateShortcut", call, null, shell, new object[] { Shortcut });
                link.GetType().InvokeMember("TargetPath", set, null, link, new object[] { Application.ExecutablePath });
                link.GetType().InvokeMember("WorkingDirectory", set, null, link, new object[] { Settings.Dir });
                link.GetType().InvokeMember("Save", call, null, link, null);
            }
            catch (Exception e) { MessageBox.Show("Could not change the startup setting: " + e.Message, "Resonance"); }
        }

        void Quit(bool restart)
        {
            closing = true;
            watch.Stop();
            icons.Restore(); sound.Stop(); lyrics.Stop(); listener.Stop(); queue.Stop();
            renderer.Stop(); audio.Stop(); np.Stop();
            tray.Visible = false;
            foreach (var h in hosts) if (h.Handle != IntPtr.Zero && Win.IsWindow(h.Handle)) h.DestroyHandle();
            Win.RedrawWindow(Win.FindWindow("Progman", null), IntPtr.Zero, IntPtr.Zero, 0x1 | 0x80 | 0x4);
            if (restart) Process.Start(Application.ExecutablePath, "--restart");
            ExitThread();
        }

        static Icon MakeIcon()
        {
            try { var own = Icon.ExtractAssociatedIcon(Application.ExecutablePath); if (own != null) return own; } catch { }
            using (var b = new Bitmap(32, 32))
            using (var g = Graphics.FromImage(b))
            using (var br = new SolidBrush(Color.FromArgb(40, 226, 205)))
            {
                int[] h = { 10, 20, 28, 16, 8 };
                for (int i = 0; i < 5; i++) g.FillRectangle(br, 2 + i * 6, 16 - h[i] / 2, 4, h[i]);
                return Icon.FromHandle(b.GetHicon());
            }
        }
    }

    static class Program
    {
        [STAThread]
        static void Main(string[] args)
        {
            Application.EnableVisualStyles();
            if (args.Length > 1 && args[0] == "--shots") { Shots(args); return; }
            if (args.Length > 1 && args[0] == "--queue-test")
            {
                // Signs in to and reads from a pretend Spotify on this PC. For checking the queue code.
                try
                {
                    if (!new Uri(args[1]).IsLoopback) return;
                    var s = new Spotify(args[1]);
                    s.Connect(new string('a', 32), u => ThreadPool.QueueUserWorkItem(o => Web.Get(u)));
                    for (int i = 0; i < 2; i++) { var q = s.Queue(); Log.Write("queue test: " + (q == null ? "none, " + s.Error : string.Join(" > ", q.Select(x => x.Title + " by " + x.Artist)))); }
                }
                catch (Exception e) { Log.Write("queue test failed: " + e.Message); }
                return;
            }
            if (args.Length > 3 && args[0] == "--lyrics-test") { Lyrics.Test(args[1], args[2], double.Parse(args[3], CultureInfo.InvariantCulture)); return; }
            if (args.Length > 1 && args[0] == "--listen-test") { Listener.Record(args[1]); return; }
            if (args.Length > 4 && args[0] == "--align-test") { try { Listener.Compare(args[1], args[2], args[3], double.Parse(args[4], CultureInfo.InvariantCulture)); } catch (Exception e) { Log.Write("align test: " + e); } return; }
            if (args.Length > 0 && args[0] == "--levels") { Levels(); return; }

            using (var one = new Mutex(false, "Resonance.Wallpaper"))
            {
                bool mine;
                try { mine = one.WaitOne(args.Contains("--restart") ? 10000 : 0); } catch (AbandonedMutexException) { mine = true; }
                if (args.Contains("--quit") || !mine)
                {
                    // A second start opens the running copy's menu.
                    IntPtr h = Win.FindWindow(null, HostWindow.ControlName);
                    if (h != IntPtr.Zero) Win.PostMessage(h, HostWindow.Command, (IntPtr)(args.Contains("--quit") ? 2 : args.Contains("--switch") ? 3 : 1), IntPtr.Zero);
                    if (mine) one.ReleaseMutex();
                    return;
                }
                AppDomain.CurrentDomain.ProcessExit += (o, e) => Icons.ShowNow(); // never leave the icons hidden
                AppDomain.CurrentDomain.UnhandledException += (o, e) => { Log.Write(e.ExceptionObject.ToString()); Icons.ShowNow(); };
                Log.Reset();
                Renderer.Debug = args.Contains("--debug");
                try { Application.Run(new App()); }
                catch (Exception e) { Log.Write(e.ToString()); MessageBox.Show(e.Message, "Resonance"); }
                one.ReleaseMutex();
            }
        }

        // --shots <folder> [scene...]
        static void Shots(string[] args)
        {
            try
            {
                var cfg = new Settings { ReadOnly = true };
                var np = new NowPlaying();
                var cover = new Bitmap(512, 512);
                using (var g = Graphics.FromImage(cover))
                using (var br = new System.Drawing.Drawing2D.LinearGradientBrush(new Rectangle(0, 0, 512, 512), Color.FromArgb(14, 60, 110), Color.FromArgb(255, 120, 80), 60f))
                { g.FillRectangle(br, 0, 0, 512, 512); g.FillEllipse(Brushes.Moccasin, 150, 130, 210, 210); }
                np.Current = new Track { Title = "Demo track", Artist = "Resonance", Cover = cover, Colors = Settings.Preset("tide") };
                // Placeholder words, not from any song
                var ly = new Lyrics(np, cfg) { Fixed = Lyrics.Draw("Thought about bright quiet skies in electric colour (slowly, slowly, slowly)", 3, 4, cfg.Lettering) };
                var qw = new QueueWheel(np, cfg, new Spotify("http://127.0.0.1:1"));
                var songs = new[] { "Apply Yourself... Then Touch a Bag", "Second song", "A much longer song title that has to be cut", "Fourth", "Fifth one", "Last" };
                qw.Current = QueueWheel.Draw(songs.Select((s, i) => new Song { Title = s, Artist = "Artist " + (i + 1), Thumb = cover }).ToList(), true, cfg.Lettering);
                cfg.QueueOn = cfg.LyricsOn = cfg.ButtonsOn = 0;
                var host = new HostWindow(IntPtr.Zero, IntPtr.Zero, new Rectangle(0, 0, 64, 64));
                var v = new List<View> { new View { Hwnd = host.Handle } };
                new Renderer(cfg, new Audio { Demo = true }, np, v, host.Handle, ly, qw) { Sound = new Volume { Known = true, Level = 0.63f } }.Shots(args[1], args.Length > 2 ? args.Skip(2).ToArray() : Settings.SceneNames());
            }
            catch (Exception e) { Log.Write(e.ToString()); }
        }

        // Ten seconds of what the app hears, written to resonance.log. For checking audio.
        static void Levels()
        {
            var a = new Audio(); var n = new NowPlaying();
            a.Start(); n.Start();
            for (int i = 0; i < 600; i++)
            {
                Thread.Sleep(16);
                a.Update(1 / 60f, 1);
                if (i % 30 == 29)
                    Log.Write(string.Format("{0} | peak {1:0.0000} bass {2:0.00} mid {3:0.00} treble {4:0.00} beat {5:0.00} | {6} | error: {7}",
                        a.Status, a.RawPeak, a.Bass, a.Mid, a.Treble, a.Beat,
                        n.Current == null ? "nothing playing" : "track found, cover " + (n.Current.Cover != null), n.Error ?? "none"));
            }
        }
    }
}
