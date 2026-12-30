using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.Linq;
using System.Threading;

namespace Resonance
{
    class Scene
    {
        public string Name;
        public uint Prog, Sim;
        public DateTime Stamp;
        readonly Dictionary<string, int> locs = new Dictionary<string, int>();
        public int Loc(uint p, string n)
        {
            string k = p + n; int l;
            if (!locs.TryGetValue(k, out l)) locs[k] = l = GL.GetUniformLocation(p, n);
            return l;
        }
        public void Clear() { locs.Clear(); }
    }

    /// <summary>One monitor.</summary>
    class View
    {
        public IntPtr Hwnd;
        public Presenter Out;
        public Rectangle Bounds, WorkArea;
        public int Index;
        public bool Covered;
        public string Scene;
        public float Fade;
        public uint[] SimTex, SimFbo; // two swapping sets of two textures, for scenes with a .sim.glsl
        public int SimW, SimH, Cur;
        public uint LowTex, LowFbo; public int LowW, LowH; // the half-size picture of light mode
        public float MouseX, MouseY, VelX, VelY, MouseOn;
        public readonly float[] Pressed = new float[3]; // light left on a button after a click
        public float Aspect { get { return Bounds.Width / (float)Bounds.Height; } }
        public float Floor { get { return -0.5f + (Bounds.Bottom - WorkArea.Bottom) / (float)Bounds.Height; } } // top of the taskbar
        public const float ButtonGap = 0.078f;
        public float ButtonX { get { return -Aspect / 2 + 0.062f; } }
        public float ButtonY { get { return Floor + 0.058f; } }
        // The progress ring around the queue circle; the same numbers are used in overlay.glsl
        public float Drag = -1, Knob; // place being dragged to, or -1; how lit the handle is
        public float RingAngle(float x, float y, out float off)
        {
            float dx = x - (Aspect / 2 - 0.186f), dy = y - (Floor + 0.186f);
            off = Math.Abs((float)Math.Sqrt(dx * dx + dy * dy) - 0.165f);
            float a = (float)(Math.Atan2(dx, dy) / (2 * Math.PI));
            return a < 0 ? a + 1 : a;
        }
        public readonly float[] RowLit = new float[6];
        /// <summary>Which queue row is under the mouse, or -1. The places match queue() in overlay.glsl.</summary>
        public int RowAt(float x, float y, int count)
        {
            int best = -1; float near = 1;
            for (int n = 0; n < count && n < 6; n++)
            {
                float s = 0.94f + (0.62f - 0.94f) * n / 5f, ry = 0.186f - 0.0745f * n + 0.0020f * n * n, tilt = 0.36f - 0.105f * n;
                float dx = x - (Aspect / 2 - 0.186f - (float)Math.Sqrt(Math.Max(0.0462f - ry * ry, 0))), dy = y - (Floor + 0.186f + ry);
                float along = -dx * (float)Math.Cos(tilt) + dy * (float)Math.Sin(tilt), across = Math.Abs(dx * (float)Math.Sin(tilt) + dy * (float)Math.Cos(tilt));
                if (along < 0 || along > 530f / 1440 * s || across > 50f / 1440 * s || across > near) continue;
                near = across; best = n;
            }
            return best;
        }
        // The volume slider, to the right of the buttons
        public float VolLit; public bool VolDrag;
        public const float VolLength = 0.170f;
        public float SpeakerX { get { return ButtonX + ButtonGap * 2 + 0.125f; } }
        public float VolX { get { return SpeakerX + 0.041f; } }
        public float VolAway(float x, float y) // distance to the slider and speaker
        {
            float dx = x - Math.Max(SpeakerX, Math.Min(VolX + VolLength, x)), dy = y - ButtonY;
            return (float)Math.Sqrt(dx * dx + dy * dy);
        }
        public int ButtonAt(float x, float y)
        {
            for (int i = 0; i < 3; i++) { float dx = x - ButtonX - i * ButtonGap, dy = y - ButtonY; if (dx * dx + dy * dy < 0.036f * 0.036f) return i; }
            return -1;
        }
        public readonly float[] Clicks = new float[24];
        public int NextClick;
        public View() { for (int i = 0; i < 6; i++) Clicks[i * 4 + 2] = 1000; }
        public void Click(float x, float y)
        {
            int i = NextClick++ % 6;
            Clicks[i * 4] = x; Clicks[i * 4 + 1] = y; Clicks[i * 4 + 2] = 0; Clicks[i * 4 + 3] = 1;
        }
    }

    class Renderer
    {
        const uint TEX = 0x0DE1, FB = 0x8D40, RED = 0x1903, RGBA = 0x1908, FLOAT = 0x1406;
        readonly Settings cfg; readonly Audio audio; readonly NowPlaying np; readonly Lyrics lyrics; readonly QueueWheel queue; readonly List<View> views; readonly IntPtr glWindow;
        readonly Dictionary<string, Scene> scenes = new Dictionary<string, Scene>();
        volatile bool stop;
        Thread thread;
        uint texClock; string clockText;
        uint texSpec, texWave, texCover, texText, texLyric, texRows;
        LyricCard card; float since, left, lyricMix, queueMix, shift, buttonMix, playMix; bool lyricOn; QueueView rows;
        readonly float[] history = new float[Audio.Bands * 128];
        float histT, time, flow, coverMix, textMix;
        Track shown; string font; int textW = 1, textH = 1;
        readonly float[][] col = { new float[3], new float[3], new float[3] };
        bool colReady;
        public Volume Sound; uint texVol; string volText; float volShown, muteMix;
        public IconLayer Icons; IconLayer.Shot shot; uint texIcons, iconProg;
        public volatile bool Lost, Paused; public static bool Debug; public string Gpu; public float Fps; public Exception Failure;

        public Renderer(Settings c, Audio a, NowPlaying n, List<View> v, IntPtr hidden, Lyrics l, QueueWheel q) { lyrics = l; queue = q; glWindow = hidden; cfg = c; audio = a; np = n; views = v; }

        public void Start()
        {
            thread = new Thread(() => { try { Run(); } catch (Exception e) { Failure = e; Log.Write(e.ToString()); } }) { Name = "render" };
            thread.IsBackground = true;
            thread.Start();
        }
        public void Stop() { stop = true; if (thread != null) thread.Join(3000); }

        void Setup()
        {
            texSpec = GL.Texture(false); texWave = GL.Texture(false); texCover = GL.Texture(false); texText = GL.Texture(false);
            texLyric = GL.Texture(false); texRows = GL.Texture(false);
            texIcons = GL.Texture(false); texClock = GL.Texture(false); texVol = GL.Texture(false); iconProg = GL.Program(IconShader, "icons");
            Gpu = GL.Renderer;
            Log.Write("Graphics: " + Gpu);
        }

        void Run()
        {
            Win.timeBeginPeriod(1);
            IntPtr rc = GL.Init(Win.GetDC(glWindow));
            Setup();
            foreach (var v in views) v.Out = new Presenter(v.Hwnd, v.Bounds.Width, v.Bounds.Height);
            Log.Write("Display: " + views[0].Out.Mode);
            var clock = Stopwatch.StartNew();
            double last = 0, next = 0, coverAt = 0, fpsAt = 0; int frames = 0;
            bool wasDown = false;
            var areas = views.Select(v => v.WorkArea).ToArray();
            while (!stop)
            {
                double now = clock.Elapsed.TotalSeconds;
                if (now < next) { Thread.Sleep(Math.Max(1, (int)((next - now) * 1000 - 0.5))); continue; }
                if (Paused) { foreach (var v in views) { v.Drag = -1; v.VolDrag = false; } wasDown = true; last = now; Thread.Sleep(30); continue; }
                next = Math.Max(next + 1.0 / cfg.Rate, now - 0.05);
                float dt = (float)Math.Min(0.1, now - last); last = now;

                if (now > coverAt)
                {
                    coverAt = now + 0.4;
                    var cov = cfg.PauseCovered ? Win.CoveredScreens(areas) : new bool[views.Count];
                    for (int i = 0; i < views.Count; i++) views[i].Covered = cov[i];
                    if (views.All(v => v.Covered)) { Fps = 0; Thread.Sleep(250); continue; }
                    CheckReload();
                }

                Point p; Win.GetCursorPos(out p);
                bool over = Win.CursorOverDesktop(p), down = (Win.GetAsyncKeyState(1) & 0x8000) != 0;
                foreach (var v in views)
                {
                    bool here = over && v.Bounds.Contains(p);
                    float mx = (p.X - v.Bounds.Left - v.Bounds.Width * 0.5f) / v.Bounds.Height;
                    float my = -(p.Y - v.Bounds.Top - v.Bounds.Height * 0.5f) / v.Bounds.Height;
                    MoveMouse(v, mx, my, here, dt);
                    for (int i = 0; i < 3; i++) v.Pressed[i] *= (float)Math.Exp(-dt * 4);
                    bool ring = v.Index == cfg.QueueOn && rows != null && np.Current != null && np.Length > 0; float off, part = v.RingAngle(mx, my, out off);
                    if (v.Drag >= 0)
                    {
                        if (!ring) v.Drag = -1;
                        else if (!down) { np.Seek(v.Drag); v.Drag = -1; }
                        else v.Drag = Math.Abs(part - v.Drag) > 0.5f ? (v.Drag > 0.5f ? 1 : 0) : part; // stop at the ends instead of wrapping round
                    }
                    bool nearRing = ring && here && off < 0.022f;
                    v.Knob += ((nearRing || v.Drag >= 0 ? 1 : 0) - v.Knob) * (1 - (float)Math.Exp(-dt * 12));
                    int row = ring && here && !nearRing && v.Drag < 0 ? v.RowAt(mx, my, rows.Count) : -1;
                    bool canSkip = row > 0 && rows.Upcoming; // the earlier songs cannot be reached by skipping
                    for (int i = 0; i < 6; i++) v.RowLit[i] += ((i == row && (canSkip || i == 0) ? 1 : 0) - v.RowLit[i]) * (1 - (float)Math.Exp(-dt * 14));
                    bool vol = v.Index == cfg.ButtonsOn && Sound != null && Sound.Known, onVol = vol && here && v.VolAway(mx, my) < 0.022f;
                    if (v.VolDrag) { if (down && vol) Sound.Set((mx - v.VolX) / View.VolLength); else v.VolDrag = false; }
                    v.VolLit += ((v.VolDrag ? 1 : vol && here ? Math.Max(0, 1 - Math.Max(0, v.VolAway(mx, my) - 0.022f) / 0.10f) : 0) - v.VolLit) * (1 - (float)Math.Exp(-dt * 12));
                    if (onVol && down && !wasDown)
                    {
                        if (mx < v.VolX - 0.012f) Sound.ToggleMute();
                        else { v.VolDrag = true; Sound.Set((mx - v.VolX) / View.VolLength); }
                    }
                    else if (nearRing && down && !wasDown) v.Drag = part;
                    else if (canSkip && down && !wasDown) np.SkipTo(rows.Titles[row], row);
                    else if (here && down && !wasDown)
                    {
                        int hit = v.Index == cfg.ButtonsOn && np.Current != null ? v.ButtonAt(mx, my) : -1;
                        if (hit >= 0) { np.Press(hit); v.Pressed[hit] = 1; } else v.Click(mx, my);
                    }
                }
                wasDown = down;

                Step(dt);
                foreach (var v in views)
                {
                    if (v.Covered) continue;
                    Draw(v, v.Out.Target, v.Bounds.Width, v.Bounds.Height, dt);
                    DrawIcons(v);
                    if (!v.Out.Show()) { Lost = true; stop = true; }
                }
                if (Icons != null) Icons.Frames++;
                frames++;
                if (now - fpsAt > 2) { Fps = (float)(frames / (now - fpsAt)); frames = 0; fpsAt = now; if (Debug) Log.Write(string.Format("{0:0} fps, paused: {1}, fade {2:0.00}, level {3:0.00}", Fps, string.Join(",", views.Select(v => v.Covered)), views[0].Fade, audio.Level)); }
            }
            foreach (var v in views) v.Out.Close();
            GL.wglMakeCurrent(IntPtr.Zero, IntPtr.Zero);
            GL.wglDeleteContext(rc);
        }

        static void MoveMouse(View v, float mx, float my, bool here, float dt)
        {
            float on = here ? 1 : 0, k = 1 - (float)Math.Exp(-dt * 14);
            if (here && v.MouseOn < 0.02f) { v.MouseX = mx; v.MouseY = my; } // no streak when the cursor enters
            float ox = v.MouseX, oy = v.MouseY;
            if (here) { v.MouseX += (mx - ox) * k; v.MouseY += (my - oy) * k; }
            v.VelX = (v.MouseX - ox) / Math.Max(dt, 0.001f); v.VelY = (v.MouseY - oy) / Math.Max(dt, 0.001f);
            v.MouseOn += (on - v.MouseOn) * (1 - (float)Math.Exp(-dt * 5));
            for (int i = 0; i < 6; i++) v.Clicks[i * 4 + 2] += dt;
        }

        void Step(float dt)
        {
            audio.Update(dt, cfg.Sensitivity);
            time += dt;
            flow += dt * (0.22f + audio.Level * 1.3f + audio.Beat * 0.5f);

            histT += dt;
            while (histT > 1 / 60f)
            {
                histT -= 1 / 60f;
                Array.Copy(history, 0, history, Audio.Bands, history.Length - Audio.Bands);
                Array.Copy(audio.Spec, history, Audio.Bands);
            }
            GL.ActiveTexture(0x84C0);
            GL.glPixelStorei(0x0CF5, 4);
            GL.glBindTexture(TEX, texSpec);
            GL.glTexImage2D(TEX, 0, 0x822E, Audio.Bands, 128, 0, RED, FLOAT, history);
            GL.glBindTexture(TEX, texWave);
            GL.glTexImage2D(TEX, 0, 0x822E, Audio.WaveLen, 1, 0, RED, FLOAT, audio.Wave);

            var t = np.Current;
            if (t != null && (t != shown || font != cfg.Lettering))
            {
                if (t.Cover != null) { Upload(texCover, t.Cover); if (shown == null || shown.Title != t.Title) coverMix = 0; }
                using (var b = TextBitmap(t, cfg.Lettering)) { Upload(texText, b); textW = b.Width; textH = b.Height; }
                if (shown == null || shown.Title != t.Title) textMix = 0;
                shown = t; font = cfg.Lettering;
            }
            float k = 1 - (float)Math.Exp(-dt * 2.5);
            coverMix += ((t != null && t.Cover != null ? 1 : 0) - coverMix) * k;
            textMix += ((t != null && cfg.ShowTitle ? 1 : 0) - textMix) * k;

            var c2 = lyrics.Now(out since, out left);
            lyricOn = c2 != null;
            if (c2 != null && c2 != card) { Upload(texLyric, c2.Image); card = c2; }
            lyricMix += ((lyricOn ? 1 : 0) - lyricMix) * (1 - (float)Math.Exp(-dt * 6));
            var qv = queue.Current;
            if (qv != null && qv != rows) { if (rows != null && rows.Top != qv.Top) shift = 1; Upload(texRows, qv.Image); rows = qv; }
            shift *= (float)Math.Exp(-dt * 4.5);
            queueMix += ((t != null && rows != null ? 1 : 0) - queueMix) * k;

            buttonMix += ((t != null ? 1 : 0) - buttonMix) * k;
            playMix += ((np.Running ? 1 : 0) - playMix) * (1 - (float)Math.Exp(-dt * 12));

            float[][] want = cfg.Colors == "album" && t != null && t.Colors != null ? t.Colors : Settings.Preset(cfg.Colors);
            for (int i = 0; i < 3; i++) for (int c = 0; c < 3; c++) col[i][c] += (want[i][c] - col[i][c]) * (colReady ? k : 1);
            colReady = true;
        }

        static void Upload(uint tex, Bitmap b)
        {
            lock (b) // the queue circle draws from the same cover on another thread
            {
                var d = b.LockBits(new Rectangle(0, 0, b.Width, b.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
                GL.ActiveTexture(0x84C0);
                GL.glBindTexture(TEX, tex);
                GL.glTexImage2D(TEX, 0, (int)RGBA, b.Width, b.Height, 0, 0x80E1, 0x1401, d.Scan0);
                b.UnlockBits(d);
            }
        }

        static string Mmss(double s) { int n = (int)Math.Max(0, s); return n / 60 + ":" + (n % 60).ToString("00"); }

        static Bitmap ClockBitmap(string text, string lettering, StringAlignment side = StringAlignment.Center)
        {
            var b = new Bitmap(360, 64, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(b))
            using (var f = Fonts.Title(lettering, 38))
            using (var sf = new StringFormat(StringFormatFlags.NoWrap) { Alignment = side, LineAlignment = StringAlignment.Center })
            {
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                g.DrawString(text, f, Brushes.White, new RectangleF(0, 0, 360, 64), sf);
            }
            return b;
        }

        static Bitmap TextBitmap(Track t, string lettering)
        {
            var b = new Bitmap(1100, 124, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(b))
            using (var f1 = Fonts.Title(lettering, 38))
            using (var f2 = new Font("Segoe UI", 25, FontStyle.Regular, GraphicsUnit.Pixel))
            using (var sf = new StringFormat(StringFormatFlags.NoWrap) { Alignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter })
            using (var dim = new SolidBrush(Color.FromArgb(175, 255, 255, 255)))
            {
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                g.DrawString(t.Title, f1, Brushes.White, new RectangleF(0, 6, 1100, 58), sf);
                g.DrawString(t.Artist, f2, dim, new RectangleF(0, 66, 1100, 44), sf);
            }
            return b;
        }

        Scene GetScene(string name)
        {
            Scene s;
            if (scenes.TryGetValue(name, out s)) return s;
            s = new Scene { Name = name };
            scenes[name] = s;
            Compile(s);
            return s;
        }

        static string PathOf(string f) { return Path.Combine(Settings.Dir, "scenes", f + ".glsl"); }

        static DateTime StampOf(string name)
        {
            DateTime d = File.GetLastWriteTimeUtc(PathOf("common"));
            foreach (var f in new[] { name, name + ".sim" })
                if (File.Exists(PathOf(f))) { var x = File.GetLastWriteTimeUtc(PathOf(f)); if (x > d) d = x; }
            return d;
        }

        // A scene with a mistake in it keeps its last working version; the reason goes to resonance.log.
        void Compile(Scene s)
        {
            s.Stamp = StampOf(s.Name);
            try
            {
                string common = File.ReadAllText(PathOf("common"));
                uint p = GL.Program(common + "\n#define DISPLAY\n#line 1\n" + File.ReadAllText(PathOf(s.Name)) + "\n" + (s.Name == "overlay" || s.Name == "light" ? "" : Tail), s.Name), sim = 0;
                if (File.Exists(PathOf(s.Name + ".sim"))) sim = GL.Program(common + "\n#line 1\n" + File.ReadAllText(PathOf(s.Name + ".sim")), s.Name + ".sim");
                if (s.Prog != 0) GL.DeleteProgram(s.Prog);
                if (s.Sim != 0) GL.DeleteProgram(s.Sim);
                s.Prog = p; s.Sim = sim; s.Clear();
            }
            catch (Exception e) { Log.Write("Scene error in " + e.Message); }
        }

        const string Tail = "void main(){ vec2 p = (gl_FragCoord.xy - 0.5*uRes)/uRes.y; outA = vec4(finish(scene(p), p), 1.0); }";

        void CheckReload()
        {
            foreach (var s in scenes.Values) if (StampOf(s.Name) != s.Stamp) Compile(s);
        }

        void MakeSim(View v, int w, int h)
        {
            if (v.SimTex != null) foreach (var old in v.SimTex) { uint t = old; GL.glDeleteTextures(1, ref t); }
            bool first = v.SimFbo == null; if (first) v.SimFbo = new uint[2];
            v.SimW = w; v.SimH = h; v.SimTex = new uint[4]; v.Cur = 0;
            for (int i = 0; i < 2; i++)
            {
                if (first) GL.GenFramebuffers(1, out v.SimFbo[i]);
                GL.BindFramebuffer(FB, v.SimFbo[i]);
                for (int j = 0; j < 2; j++)
                {
                    uint t = v.SimTex[i * 2 + j] = GL.Texture(false);
                    GL.glTexImage2D(TEX, 0, 0x881A, w, h, 0, RGBA, FLOAT, IntPtr.Zero); // RGBA16F
                    GL.FramebufferTexture2D(FB, (uint)(0x8CE0 + j), TEX, t, 0);
                }
                GL.DrawBuffers(2, new uint[] { 0x8CE0, 0x8CE1 });
                GL.glClearColor(0, 0, 0, 0); GL.glClear(0x4000);
            }
        }

        void MakeLow(View v, int w, int h)
        {
            if (v.LowFbo == 0) { GL.GenFramebuffers(1, out v.LowFbo); v.LowTex = GL.Texture(false); }
            v.LowW = w; v.LowH = h;
            GL.ActiveTexture(0x84C0); GL.glBindTexture(TEX, v.LowTex);
            GL.glTexImage2D(TEX, 0, 0x8058, w, h, 0, RGBA, 0x1401, IntPtr.Zero);
            GL.BindFramebuffer(FB, v.LowFbo); GL.FramebufferTexture2D(FB, 0x8CE0, TEX, v.LowTex, 0);
        }

        void Uniforms(Scene s, uint p, View v, int w, int h, float dt)
        {
            GL.UseProgram(p);
            GL.Uniform2f(s.Loc(p, "uRes"), w, h);
            GL.Uniform1f(s.Loc(p, "uTime"), time); GL.Uniform1f(s.Loc(p, "uFlow"), flow); GL.Uniform1f(s.Loc(p, "uDt"), dt);
            GL.Uniform1f(s.Loc(p, "uBass"), audio.Bass); GL.Uniform1f(s.Loc(p, "uMid"), audio.Mid);
            GL.Uniform1f(s.Loc(p, "uTreble"), audio.Treble); GL.Uniform1f(s.Loc(p, "uLevel"), audio.Level);
            GL.Uniform1f(s.Loc(p, "uBeat"), audio.Beat); GL.Uniform1f(s.Loc(p, "uFade"), v.Fade);
            GL.Uniform2f(s.Loc(p, "uMouse"), v.MouseX, v.MouseY); GL.Uniform2f(s.Loc(p, "uMouseVel"), v.VelX, v.VelY);
            GL.Uniform1f(s.Loc(p, "uMouseOn"), v.MouseOn);
            GL.Uniform4fv(s.Loc(p, "uClicks"), 6, v.Clicks);
            GL.Uniform3f(s.Loc(p, "uC1"), col[0][0], col[0][1], col[0][2]);
            GL.Uniform3f(s.Loc(p, "uC2"), col[1][0], col[1][1], col[1][2]);
            GL.Uniform3f(s.Loc(p, "uC3"), col[2][0], col[2][1], col[2][2]);
            GL.Uniform1f(s.Loc(p, "uCoverMix"), coverMix); GL.Uniform1f(s.Loc(p, "uTextMix"), v.Index == cfg.QueueOn ? 0 : textMix);
            GL.Uniform2f(s.Loc(p, "uTextSize"), textW, textH);
            Bind(s, p, 0, "uSpec", texSpec); Bind(s, p, 1, "uWave", texWave);
            Bind(s, p, 2, "uCover", texCover); Bind(s, p, 3, "uText", texText);
            if (s.Sim != 0) { Bind(s, p, 4, "uSimA", v.SimTex[v.Cur * 2]); Bind(s, p, 5, "uSimB", v.SimTex[v.Cur * 2 + 1]); }
        }

        static void Bind(Scene s, uint p, uint unit, string name, uint tex)
        {
            GL.ActiveTexture(0x84C0 + unit); GL.glBindTexture(TEX, tex); GL.Uniform1i(s.Loc(p, name), (int)unit);
        }

        void Draw(View v, uint target, int w, int h, float dt)
        {
            string want = cfg.SceneFor(v.Index);
            if (v.Scene == null) v.Scene = want;
            if (v.Scene != want) { v.Fade -= dt * 3; if (v.Fade <= 0) { v.Fade = 0; v.Scene = want; } }
            else v.Fade = Math.Min(1, v.Fade + dt * 1.5f);

            var s = GetScene(v.Scene); var enlarge = cfg.Light ? GetScene("light") : null;
            bool light = enlarge != null && enlarge.Prog != 0;
            if (s.Prog == 0)
            {
                GL.BindFramebuffer(FB, target);
                GL.glClearColor(0, 0, 0, 1); GL.glClear(0x4000);
                return;
            }
            if (s.Sim != 0)
            {
                int high = light ? 360 : 600;
                if (v.SimTex == null || v.SimH != high) MakeSim(v, high * w / h, high);
                Uniforms(s, s.Sim, v, v.SimW, v.SimH, Math.Min(dt, 1 / 30f));
                GL.glViewport(0, 0, v.SimW, v.SimH);
                int Passes = light ? 17 : 27; // move, measure, 24 rounds of pressure (14 are enough for a smaller picture), apply
                for (int i = 0; i < Passes; i++)
                {
                    int nxt = 1 - v.Cur;
                    GL.Uniform1i(s.Loc(s.Sim, "uPass"), i == 0 ? 0 : i == 1 ? 1 : i == Passes - 1 ? 3 : 2);
                    Bind(s, s.Sim, 4, "uSimA", v.SimTex[v.Cur * 2]); Bind(s, s.Sim, 5, "uSimB", v.SimTex[v.Cur * 2 + 1]);
                    GL.BindFramebuffer(FB, v.SimFbo[nxt]);
                    GL.glRects(-1, -1, 1, 1);
                    v.Cur = nxt;
                }
            }
            if (light)
            {
                // The scene at half size, without the title; then enlarged, with it
                int lw = (w + 1) / 2, lh = (h + 1) / 2;
                if (v.LowW != lw || v.LowH != lh) MakeLow(v, lw, lh);
                Uniforms(s, s.Prog, v, lw, lh, dt);
                GL.Uniform1f(s.Loc(s.Prog, "uTextMix"), 0); GL.Uniform1f(s.Loc(s.Prog, "uFade"), 1);
                GL.BindFramebuffer(FB, v.LowFbo);
                GL.glViewport(0, 0, lw, lh);
                GL.glRects(-1, -1, 1, 1);
                s = enlarge;
            }
            Uniforms(s, s.Prog, v, w, h, dt);
            if (light) Bind(s, s.Prog, 4, "uSimA", v.LowTex);
            GL.BindFramebuffer(FB, target);
            GL.glViewport(0, 0, w, h);
            GL.glRects(-1, -1, 1, 1);
            Overlay(v, target, w, h, dt);
        }

        const string IconShader = "#version 330 compatibility\nuniform sampler2D t; uniform vec2 at; uniform float a; out vec4 o;\n" +
            "void main(){ ivec2 q = ivec2(at.x + gl_FragCoord.x, at.y - gl_FragCoord.y); ivec2 s = textureSize(t, 0);" +
            " o = q.x < 0 || q.y < 0 || q.x >= s.x || q.y >= s.y ? vec4(0) : texelFetch(t, q, 0) * a; }";

        // The fading picture of the desktop icons, pixel for pixel where the real ones are
        unsafe void DrawIcons(View v)
        {
            var s = Icons == null ? null : Icons.Picture;
            if (s == null || (s == shot && Icons.Alpha <= 0)) return;
            GL.ActiveTexture(0x84C0);
            GL.glBindTexture(TEX, texIcons);
            if (s != shot)
            {
                fixed (int* p = s.Pixels) GL.glTexImage2D(TEX, 0, (int)RGBA, s.W, s.H, 0, 0x80E1, 0x1401, (IntPtr)p);
                shot = s; // sent to the graphics card ahead of time, so a fade can start at once
            }
            if (Icons.Alpha <= 0) return;
            GL.UseProgram(iconProg);
            GL.Uniform1i(GL.GetUniformLocation(iconProg, "t"), 0);
            GL.Uniform1f(GL.GetUniformLocation(iconProg, "a"), Icons.Alpha);
            GL.Uniform2f(GL.GetUniformLocation(iconProg, "at"), v.Bounds.X - s.X, v.Bounds.Y - s.Y + v.Bounds.Height);
            GL.BindFramebuffer(FB, v.Out.Target);
            GL.glViewport(0, 0, v.Bounds.Width, v.Bounds.Height);
            GL.glEnable(0x0BE2); GL.glBlendFunc(1, 0x0303);
            GL.glRects(-1, -1, 1, 1);
            GL.glDisable(0x0BE2);
        }

        void Overlay(View v, uint target, int w, int h, float dt)
        {
            bool ly = v.Index == cfg.LyricsOn && card != null, qu = v.Index == cfg.QueueOn && rows != null, bt = v.Index == cfg.ButtonsOn && (buttonMix > 0.003f || Sound != null && Sound.Known);
            if (!ly && !qu && !bt) return;
            var s = GetScene("overlay");
            if (s.Prog == 0) return;
            uint p = s.Prog;
            Uniforms(s, p, v, w, h, dt);
            Bind(s, p, 4, "uLyric", texLyric); Bind(s, p, 5, "uRows", texRows);
            GL.Uniform1f(s.Loc(p, "uLyricOn"), ly ? lyricMix : 0); GL.Uniform1f(s.Loc(p, "uWord"), card != null ? since / card.Reveal : 0);
            GL.Uniform1f(s.Loc(p, "uGlowSteps"), cfg.Light ? 8 : 24);
            GL.Uniform1f(s.Loc(p, "uSince"), since); GL.Uniform1f(s.Loc(p, "uLeft"), lyricOn ? left : 0);
            GL.Uniform2f(s.Loc(p, "uLyricAt"), qu ? -0.24f * v.Aspect / 1.778f : 0, qu ? 0.225f : 0.05f);
            GL.Uniform1f(s.Loc(p, "uLyricSize"), qu ? 0.86f : 0.94f);
            for (int i = 0; i < 6; i++) GL.Uniform1f(s.Loc(p, "uRowLit[" + i + "]"), v.RowLit[i]);
            GL.Uniform1f(s.Loc(p, "uReveal"), card != null ? card.Reveal : 1); GL.Uniform1f(s.Loc(p, "uFloor"), v.Floor);
            GL.Uniform1f(s.Loc(p, "uButtonsOn"), bt ? buttonMix : 0); GL.Uniform1f(s.Loc(p, "uPlaying"), playMix);
            GL.Uniform3f(s.Loc(p, "uButtons"), v.ButtonX, v.ButtonY, View.ButtonGap); GL.Uniform3f(s.Loc(p, "uPressed"), v.Pressed[0], v.Pressed[1], v.Pressed[2]);
            GL.Uniform1f(s.Loc(p, "uQueueOn"), qu ? queueMix : 0); GL.Uniform1f(s.Loc(p, "uCount"), rows != null ? rows.Count : 0);
            GL.Uniform1f(s.Loc(p, "uShift"), shift); GL.Uniform1f(s.Loc(p, "uProgress"), v.Drag >= 0 ? v.Drag : np.Progress); GL.Uniform1f(s.Loc(p, "uKnob"), v.Knob);
            if (qu)
            {
                string at = Mmss(v.Drag >= 0 ? v.Drag * np.Length : np.Position) + " / " + Mmss(np.Length);
                if (at != clockText) { using (var b = ClockBitmap(at, cfg.Lettering)) Upload(texClock, b); clockText = at; }
            }
            bool vol = bt && Sound != null && Sound.Known;
            if (vol)
            {
                string pc = Sound.Muted ? "Muted" : Math.Round(Sound.Level * 100) + "%";
                if (pc != volText) { using (var b = ClockBitmap(pc, cfg.Lettering, StringAlignment.Near)) Upload(texVol, b); volText = pc; }
                volShown += (Sound.Level - volShown) * (v.VolDrag ? 1 : 1 - (float)Math.Exp(-dt * 14));
                muteMix += ((Sound.Muted ? 1 : 0) - muteMix) * (1 - (float)Math.Exp(-dt * 14));
            }
            GL.UseProgram(p);
            GL.Uniform1f(s.Loc(p, "uVolOn"), vol ? 1 : 0); GL.Uniform1f(s.Loc(p, "uVol"), volShown); GL.Uniform1f(s.Loc(p, "uMuted"), muteMix);
            GL.Uniform1f(s.Loc(p, "uVolLit"), v.VolLit); GL.Uniform3f(s.Loc(p, "uVolAt"), v.SpeakerX, v.VolX, View.VolLength);
            Bind(s, p, 6, "uClock", texClock); Bind(s, p, 7, "uVolText", texVol);
            GL.BindFramebuffer(FB, target);
            GL.glViewport(0, 0, w, h);
            GL.glEnable(0x0BE2); GL.glBlendFunc(1, 0x0303);
            GL.glRects(-1, -1, 1, 1);
            GL.glDisable(0x0BE2);
        }

        /// <summary>Renders every scene off screen with a synthetic groove, saves pictures and timings. For checking scenes.</summary>
        public void Shots(string dir, string[] names)
        {
            Directory.CreateDirectory(dir);
            GL.Init(Win.GetDC(glWindow)); Setup();
            const int W = 2560, H = 1440;
            uint fbo, tex = GL.Texture(false);
            GL.glTexImage2D(TEX, 0, (int)RGBA, W, H, 0, RGBA, 0x1401, IntPtr.Zero);
            GL.GenFramebuffers(1, out fbo); GL.BindFramebuffer(FB, fbo);
            GL.FramebufferTexture2D(FB, 0x8CE0, TEX, tex, 0);
            var v = views[0];
            v.Bounds = v.WorkArea = new Rectangle(0, 0, W, H);
            foreach (var name in names)
            {
                cfg.SetScene(0, name); v.Scene = name; v.Fade = 1;
                const float dt = 1 / 60f;
                GetScene(name);
                double ms = 0; int beats = 0;
                for (int f = 0; f < 300; f++)
                {
                    double a = f * dt * 1.7;
                    MoveMouse(v, (float)Math.Cos(a) * 0.55f, (float)Math.Sin(a * 1.3) * 0.28f, true, dt);
                    v.RowLit[1] = 1; v.VolLit = f < 260 ? 0 : 1;
                    if (f == 262) v.Click(-0.45f, -0.12f);
                    var sw = Stopwatch.StartNew();
                    Step(dt); Draw(v, fbo, W, H, dt); GL.glFinish();
                    if (f >= 100) ms += sw.Elapsed.TotalMilliseconds / 200;
                    if (f > 200 && audio.Beat > 0.5f && audio.Beat < 0.8f && beats++ == 0) Save(Path.Combine(dir, name + "-beat.png"), W, H);
                    if (f == 239 || f == 299) Save(Path.Combine(dir, name + (f == 239 ? "-1" : "-2") + ".png"), W, H);
                }
                Log.Write(string.Format("{0}: {1:0.00} ms per frame at {2}x{3}, bass {4:0.00} mid {5:0.00} treble {6:0.00}, GL error {7}",
                    name, ms, W, H, audio.Bass, audio.Mid, audio.Treble, GL.glGetError()));
            }
        }

        static void Save(string file, int w, int h)
        {
            using (var b = new Bitmap(w, h, PixelFormat.Format32bppRgb))
            {
                var d = b.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppRgb);
                GL.glReadPixels(0, 0, w, h, 0x80E1, 0x1401, d.Scan0);
                b.UnlockBits(d);
                b.RotateFlip(RotateFlipType.RotateNoneFlipY);
                using (var small = new Bitmap(b, w / 2, h / 2)) small.Save(file, ImageFormat.Png);
            }
        }
    }
}
