using System;
using System.Drawing;
using System.Windows.Forms;
using Microsoft.Win32;

namespace Resonance
{
    /// <summary>A picture of the icons, see-through around them, that the wallpaper draws while they fade.</summary>
    class IconLayer
    {
        public class Shot { public int X, Y, W, H; public int[] Pixels; } // position on the desktop; premultiplied BGRA
        public volatile Shot Picture;
        public volatile float Alpha;
        public volatile int Frames; // counts drawn frames, so the real icons are only hidden once the picture is up
    }

    /// <summary>
    /// Shows the desktop icons only while the mouse is at the left of the main monitor. Windows turns the whole
    /// icon window black when it is made see-through itself, so the wallpaper fades a picture of the icons instead.
    /// </summary>
    class Icons
    {
        enum At { Shown, Fading, Hidden, Finishing }
        readonly Settings cfg; readonly IconLayer layer;
        readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer { Interval = 15 };
        int last = Environment.TickCount, stateAt;
        At state = At.Shown;
        float shown = 1;
        bool want = true;
        int count = -1, turn; // icons at the last picture; where the mouse last turned round between the two lines
        const float FadeIn = 0.33f, FadeOut = 0.30f; // seconds; fading out is quickest at first
        Point restAt; int restSince; volatile bool taking, fresh;

        void TakeSoon()
        {
            taking = true;
            System.Threading.ThreadPool.QueueUserWorkItem(o =>
            {
                try { var l = List(); var s = l == IntPtr.Zero ? null : Take(l); if (s != null && Win.IsWindowVisible(l))
                    {
                        // Just after a start Windows may not have drawn the icons yet. Fading an empty picture looks like no fade at all.
                        if (Empty(s) && Win.IconCount(l) > 0) { if (!saidEmpty) Log.Write("Icons: not drawn yet, trying again"); saidEmpty = true; }
                        else { layer.Picture = s; Measure(); fresh = true; }
                    } }
                catch (Exception e) { Log.Write("Icons: " + e.Message); }
                takenAt = Environment.TickCount; taking = false;
            });
        }

        bool saidEmpty;

        // Windows shows blank paper until it has loaded an icon. So after a start, a new icon or a change of logos,
        // the picture is taken again a few times, in case it caught some of those.
        static readonly int[] Again = { 2000, 8000, 20000 }; // ms after the picture before
        int checks;
        void Recheck() { if (checks > 0) Log.Write("Icons: changed in Windows, taking the picture again"); checks = 0; takenAt = Environment.TickCount; }

        /// <summary>Hears from Windows that icons have changed.</summary>
        class Ear : NativeWindow
        {
            readonly Action heard;
            public Ear(Action a)
            {
                heard = a;
                CreateHandle(new CreateParams { Parent = (IntPtr)(-3) }); // never on screen
                var all = new Win.NotifyEntry { Recursive = true };
                Win.SHChangeNotifyRegister(Handle, 2, 0x08000000 | 0x8000, 0x8001, 1, ref all); // file types changed, a logo changed
            }
            protected override void WndProc(ref Message m) { if (m.Msg == 0x8001) heard(); else base.WndProc(ref m); }
        }
        readonly Ear ear;

        static bool Empty(IconLayer.Shot s)
        {
            int n = 0;
            for (int i = 0; i < s.Pixels.Length; i += 7) if ((s.Pixels[i] >> 24 & 255) > 40 && ++n > 40) return false;
            return true;
        }

        volatile int iconsEnd; // right edge of the icons on the left, in pixels from the edge of the main monitor
        bool goingIn; int lastZone = 2;
        int takenAt;

        public Icons(Settings c, IconLayer l)
        {
            cfg = c; layer = l;
            ShowNow(); // in case an earlier run was ended while they were hidden
            ear = new Ear(Recheck);
            timer.Tick += (o, e) => Tick();
            timer.Start();
        }

        static IntPtr List()
        {
            IntPtr icons = Win.FindWindowEx(Win.FindWindow("Progman", null), IntPtr.Zero, "SHELLDLL_DefView", null);
            if (icons == IntPtr.Zero)
                Win.EnumWindows((h, l) => { var d = Win.FindWindowEx(h, IntPtr.Zero, "SHELLDLL_DefView", null); if (d != IntPtr.Zero) icons = d; return d == IntPtr.Zero; }, IntPtr.Zero);
            return icons == IntPtr.Zero ? IntPtr.Zero : Win.FindWindowEx(icons, IntPtr.Zero, "SysListView32", null);
        }

        // Respect "Show desktop icons" being switched off in Windows itself.
        static bool OffInWindows()
        {
            object v = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced", "HideIcons", 0);
            return v is int && (int)v == 1;
        }

        void Tick()
        {
            float dt = Math.Min(0.1f, (Environment.TickCount - last) / 1000f); last = Environment.TickCount;
            Point p;
            if (!cfg.HideIcons) want = true;
            else if (Win.GetCursorPos(out p))
            {
                bool held = (Win.GetAsyncKeyState(1) & 0x8000) != 0 || (Win.GetAsyncKeyState(2) & 0x8000) != 0;
                var b = Screen.PrimaryScreen.Bounds;
                if (held) { if (p.X < b.X + b.Width / 4 && b.Contains(p) && Win.CursorOverDesktop(p)) fresh = false; } // the icons may be about to change // never change in the middle of a drag
                else
                {
                    // Two lines: coming from the right, the icons appear at a quarter of the screen;
                    // going right, they leave just past the last icon. In between, it depends on where the mouse came from.
                    int leave = Leave(b);
                    int zone = !b.Contains(p) || p.X >= b.X + Math.Max(b.Width / 4, leave + 40) ? 2 : p.X >= b.X + leave ? 1 : 0;
                    if (zone != 1) want = zone == 0;
                    else if (lastZone != 1) { want = lastZone == 2; turn = p.X; }
                    // Turning round between the lines counts too, after a short distance
                    else if (want) { turn = Math.Min(turn, p.X); if (p.X > turn + 40) { want = false; turn = p.X; } }
                    else { turn = Math.Max(turn, p.X); if (p.X < turn - 40) { want = true; turn = p.X; } }
                    lastZone = zone;
                }
            }
            IntPtr l;
            switch (state)
            {
                case At.Shown:
                    if (!cfg.HideIcons || OffInWindows()) return;
                    if (layer.Picture == null) // the first picture comes before anything is hidden
                    {
                        if (!taking && Environment.TickCount - takenAt > 500) { count = Win.IconCount(List()); TakeSoon(); }
                        return;
                    }
                    if (want)
                    {
                        // Taking the picture holds Explorer up for a moment, so only do it while the mouse rests.
                        Point m; Win.GetCursorPos(out m);
                        if (m != restAt) { restAt = m; restSince = Environment.TickCount; }
                        // Only when something may have changed, never just because time has passed: Windows cannot hide the icons
                        // while it is being taken, so a needless one shows up as a delay when leaving.
                        int n = Win.IconCount(List());
                        bool added = n >= 0 && n != count, again = checks < Again.Length && Environment.TickCount - takenAt > Again[checks];
                        bool due = !fresh || added || again;
                        // Keep the picture ready underneath as the mouse nears the edge, so nothing blinks when the real icons go.
                        layer.Alpha = fresh && m.X > Screen.PrimaryScreen.Bounds.X + Leave(Screen.PrimaryScreen.Bounds) / 4 ? 1 : 0;
                        if (due && !taking && Environment.TickCount - restSince > 600) { count = n; if (added) checks = 0; else if (again) checks++; TakeSoon(); }
                        return;
                    }
                    l = List();
                    if (l == IntPtr.Zero) return;
                    // The real icons go at once; the picture that was waiting under them fades.
                    layer.Alpha = shown = 1; goingIn = false;
                    Win.ShowWindowAsync(l, 0);
                    Go(At.Fading);
                    break;
                case At.Fading:
                    if (want != goingIn)
                    {
                        // The two directions follow different curves: carry on from the same visibility
                        double a = layer.Alpha;
                        shown = (float)(want ? 0.5 - Math.Sin(Math.Asin(1 - 2 * a) / 3) : Math.Sqrt(a));
                        goingIn = want;
                    }
                    shown = want ? Math.Min(1, shown + dt / FadeIn) : Math.Max(0, shown - dt / FadeOut);
                    layer.Alpha = want ? shown * shown * (3 - 2 * shown) : shown * shown;
                    if (shown == 0) Go(At.Hidden);
                    else if (shown == 1 && want) { Win.ShowWindowAsync(List(), 8); Go(At.Finishing); }
                    break;
                case At.Hidden:
                    if (want) Go(At.Fading);
                    break;
                case At.Finishing: // the real icons are back on top: take the picture away
                    if (!want) // leaving again already: do not wait for the hand-over
                    {
                        layer.Alpha = shown = 1; goingIn = false;
                        Win.ShowWindowAsync(List(), 0);
                        Go(At.Fading);
                        return;
                    }
                    if (Environment.TickCount - stateAt < 450) return; // Explorer needs a moment to paint them
                    layer.Alpha = 0;
                    Go(At.Shown);
                    break;
            }
        }
        int Leave(Rectangle b) { return iconsEnd > 0 ? iconsEnd + 8 : b.Width / 8; }

        // Follows the icons from the left edge until a gap wider than an icon, so ones kept at the far right do not count.
        void Measure()
        {
            var s = layer.Picture; var b = Screen.PrimaryScreen.Bounds;
            if (s == null) return;
            int end = 0, was = iconsEnd;
            for (int x = 0; x < b.Width && x - end < 170; x += 3)
            {
                int px = b.X - s.X + x;
                if (px < 0 || px >= s.W) break;
                for (int y = Math.Max(0, b.Y - s.Y); y < Math.Min(s.H, b.Bottom - s.Y); y += 3)
                    if ((s.Pixels[y * s.W + px] >> 24 & 255) > 40) { end = x + 3; break; }
            }
            iconsEnd = end;
            if (Math.Abs(end - was) > 6) Log.Write("Icons reach " + end + " px; they leave at " + Leave(b) + " px");
        }

        void Go(At s) { state = s; stateAt = Environment.TickCount; }

        static IconLayer.Shot Take(IntPtr l)
        {
            RECT r; Win.GetWindowRect(l, out r);
            int w = r.R - r.L, h = r.B - r.T; IntPtr bits;
            if (w <= 0 || h <= 0) return null;
            IntPtr dc = Win.CreateCompatibleDC(IntPtr.Zero);
            IntPtr bm = Win.CreateDIBSection(dc, new[] { 40, w, -h, 1 | 32 << 16, 0, 0, 0, 0, 0, 0 }, 0, out bits, IntPtr.Zero, 0);
            if (bm == IntPtr.Zero) { Win.DeleteDC(dc); return null; }
            IntPtr old = Win.SelectObject(dc, bm);
            var s = new IconLayer.Shot { X = r.L, Y = r.T, W = w, H = h, Pixels = new int[w * h] };
            bool ok = Win.PrintWindow(l, dc, 0);
            Win.GdiFlush();
            System.Runtime.InteropServices.Marshal.Copy(bits, s.Pixels, 0, w * h);
            Win.SelectObject(dc, old); Win.DeleteObject(bm); Win.DeleteDC(dc);
            return ok ? s : null;
        }

        // Back to exactly how Explorer had it
        static void Solid(IntPtr l)
        {
            int ex = Win.GetWindowLong(l, -20);
            if ((ex & 0x80000) == 0) return;
            Win.SetLayeredWindowAttributes(l, 0, 255, 2);
            Win.SetWindowLong(l, -20, ex & ~0x80000);
            Win.RedrawWindow(l, IntPtr.Zero, IntPtr.Zero, 0x1 | 0x4 | 0x80);
        }

        /// <summary>Leaves the icons alone while the wallpaper is off.</summary>
        public void Pause(bool on)
        {
            if (!on) { last = Environment.TickCount; fresh = false; checks = 0; timer.Start(); return; }
            timer.Stop(); ShowNow();
            layer.Alpha = 0; shown = 1; want = true; goingIn = false; Go(At.Shown);
        }

        public void Restore() { timer.Stop(); ShowNow(); }
        public static void ShowNow()
        {
            IntPtr l = List();
            if (l == IntPtr.Zero) return;
            Solid(l);
            if (!OffInWindows()) Win.ShowWindowAsync(l, 8);
        }
    }
}
