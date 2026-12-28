using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using Windows.Foundation;
using Windows.Media.Control;
using Windows.Storage.Streams;

namespace Resonance
{
    /// <summary>What Windows says is playing (Spotify, a browser tab, VLC...), its cover, and colours taken from the cover.</summary>
    class Track
    {
        public string Title = "", Artist = "", Album = "";
        public double Duration; // seconds, 0 when unknown
        public bool FromSpotify, Exact; // Exact: the length came from Spotify itself, not from what the player reports
        public string Key { get { return Title + "\n" + Artist; } }
        public Bitmap Cover;
        public float[][] Colors; // three RGB colours, null when there is no cover
    }

    class NowPlaying
    {
        public volatile Track Current; // null when no player is open
        public string Error;
        public Track Playing { get { return Current; } }
        volatile bool stop;

        // Players report the position now and then; in between it is counted on from the time of the report.
        class Clock { public double At, Length; public DateTime Stamp; public bool Running; }
        volatile Clock clock = new Clock();
        public double Position
        {
            get { var c = clock; double p = c.At + (c.Running ? (DateTime.UtcNow - c.Stamp).TotalSeconds : 0); return c.Length > 0 ? Math.Min(p, c.Length) : p; }
        }
        volatile bool skipping;

        /// <summary>Skips forward until the wanted song plays, at most this many times. Spotify has no direct jump.</summary>
        public void SkipTo(string title, int most)
        {
            var s = session;
            if (s == null || skipping) return;
            skipping = true;
            ThreadPool.QueueUserWorkItem(o =>
            {
                try
                {
                    string now = Wait(s.TryGetMediaPropertiesAsync()).Title;
                    for (int i = 0; i < most; i++)
                    {
                        string before = now;
                        if (!Wait(s.TrySkipNextAsync())) { Log.Write("The player did not allow skipping"); return; }
                        for (int w = 0; w < 40 && now == before; w++) { Thread.Sleep(50); now = Wait(s.TryGetMediaPropertiesAsync()).Title; }
                        if (now == title) return;
                    }
                    Log.Write("Skipped " + most + " songs without meeting the one that was clicked; the queue had changed");
                }
                catch (Exception e) { Log.Write("Skip: " + e.GetBaseException().Message); }
                finally { skipping = false; }
            });
        }

        public double Length { get { return clock.Length; } }
        DateTime jumped = DateTime.MinValue;

        /// <summary>Moves the song to a place, 0 to 1.</summary>
        public void Seek(double part)
        {
            var s = session; var c = clock;
            if (s == null || c.Length <= 0) return;
            double to = Math.Max(0, Math.Min(c.Length - 1, part * c.Length));
            jumped = DateTime.UtcNow;
            clock = new Clock { At = to, Length = c.Length, Stamp = jumped, Running = c.Running };
            ThreadPool.QueueUserWorkItem(o =>
            {
                try { if (!Wait(s.TryChangePlaybackPositionAsync((long)(to * 1e7)))) { jumped = DateTime.MinValue; Log.Write("The player did not allow moving in the song"); } }
                catch (Exception e) { jumped = DateTime.MinValue; Log.Write("Seek: " + e.GetBaseException().Message); }
            });
        }

        public bool Running { get { return clock.Running; } }
        volatile GlobalSystemMediaTransportControlsSession session;

        /// <summary>0 previous, 1 play or pause, 2 next, for whichever player Windows says is current.</summary>
        public void Press(int button)
        {
            var s = session;
            if (s == null) return;
            ThreadPool.QueueUserWorkItem(o =>
            {
                try { bool ok = Wait(button == 0 ? s.TrySkipPreviousAsync() : button == 1 ? s.TryTogglePlayPauseAsync() : s.TrySkipNextAsync()); if (!ok) Log.Write("The player ignored a button"); }
                catch (Exception e) { Log.Write("Button: " + e.GetBaseException().Message); }
            });
        }

        public float Progress { get { var c = clock; return c.Length > 0 ? (float)Math.Max(0, Math.Min(1, Position / c.Length)) : 0; } }

        public void Start() { new Thread(Loop) { IsBackground = true, Name = "now playing" }.Start(); }
        public void Stop() { stop = true; }

        void Loop()
        {
            GlobalSystemMediaTransportControlsSessionManager mgr = null;
            string key = null;
            int triesForCover = 0;
            while (!stop)
            {
                try
                {
                    if (mgr == null) mgr = Wait(GlobalSystemMediaTransportControlsSessionManager.RequestAsync());
                    var s = mgr.GetCurrentSession();
                    session = s;
                    var info = s == null ? null : s.GetPlaybackInfo();
                    if (info == null || (info.PlaybackStatus != GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing
                        && info.PlaybackStatus != GlobalSystemMediaTransportControlsSessionPlaybackStatus.Paused))
                    {
                        Current = null; key = null;
                    }
                    else
                    {
                        var p = Wait(s.TryGetMediaPropertiesAsync());
                        var tl = s.GetTimelineProperties();
                        double length = (tl.EndTime - tl.StartTime).TotalSeconds;
                        // Just after a jump the player still reports the old place for a moment
                        if (tl.LastUpdatedTime.UtcDateTime >= jumped || (DateTime.UtcNow - jumped).TotalSeconds > 2) clock = new Clock
                        {
                            At = tl.Position.TotalSeconds, Length = length, Stamp = tl.LastUpdatedTime.UtcDateTime,
                            Running = info.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing && tl.LastUpdatedTime.Year > 2000
                        };
                        string k = p.Title + "\n" + p.Artist;
                        bool isNew = k != key;
                        // Right after a song change the player still reports the last song's length for a moment.
                        if (!isNew && Current != null && length > 0 && !Current.Exact) Current.Duration = length;
                        if (isNew) triesForCover = 0;
                        // Players often publish the title a moment before the cover, so look again a few times.
                        if (isNew || (Current != null && Current.Cover == null && triesForCover < 15))
                        {
                            triesForCover++;
                            var t = new Track { Title = p.Title ?? "", Artist = p.Artist ?? "", Album = p.AlbumTitle ?? "", Duration = length,
                                FromSpotify = (s.SourceAppUserModelId ?? "").IndexOf("spotify", StringComparison.OrdinalIgnoreCase) >= 0 };
                            if (!t.FromSpotify)
                            {
                                WebTitle.Clean(ref t.Title, ref t.Artist);
                                if (isNew && t.Title != (p.Title ?? "").Trim()) Log.Write("Video title read as: " + t.Artist + " - " + t.Title);
                            }
                            if (p.Thumbnail != null)
                            {
                                try
                                {
                                    using (var ras = Wait(p.Thumbnail.OpenReadAsync()))
                                    using (var st = new MemoryStream(ReadAll(ras)))
                                    using (var img = Image.FromStream(st))
                                    {
                                        t.Cover = Square(img, 512);
                                        t.Colors = Palette(t.Cover);
                                    }
                                }
                                catch (Exception e) { Error = "cover: " + e.GetBaseException().Message; }
                            }
                            if (isNew || t.Cover != null) Current = t;
                            key = k;
                        }
                    }
                }
                catch (Exception e) { Error = e.GetBaseException().Message; mgr = null; Current = null; key = null; }
                for (int i = 0; i < 3 && !stop; i++) Thread.Sleep(100);
            }
        }

        static T Wait<T>(IAsyncOperation<T> op)
        {
            for (int i = 0; op.Status == AsyncStatus.Started; i++)
            {
                if (i > 1000) throw new TimeoutException("Windows media info did not answer");
                Thread.Sleep(5);
            }
            return op.GetResults();
        }

        static byte[] ReadAll(IRandomAccessStreamWithContentType s)
        {
            using (var r = new DataReader(s.GetInputStreamAt(0)))
            {
                uint n = Wait(r.LoadAsync((uint)Math.Min(s.Size, 20000000)));
                var b = new byte[n];
                r.ReadBytes(b);
                return b;
            }
        }

        public static Bitmap Square(Image img, int size)
        {
            var b = new Bitmap(size, size, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            int m = Math.Min(img.Width, img.Height);
            using (var g = Graphics.FromImage(b))
            {
                g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                g.DrawImage(img, new Rectangle(0, 0, size, size), new Rectangle((img.Width - m) / 2, (img.Height - m) / 2, m, m), GraphicsUnit.Pixel);
            }
            return b;
        }

        /// <summary>Three vivid colours from a cover: the strongest hues, kept apart from one another.</summary>
        static float[][] Palette(Bitmap cover)
        {
            const int H = 24;
            var w = new double[H]; double total = 0;
            using (var small = new Bitmap(cover, 40, 40))
                for (int y = 0; y < 40; y++)
                    for (int x = 0; x < 40; x++)
                    {
                        Color c = small.GetPixel(x, y);
                        double max = Math.Max(c.R, Math.Max(c.G, c.B)) / 255.0, min = Math.Min(c.R, Math.Min(c.G, c.B)) / 255.0;
                        double sat = max <= 0 ? 0 : (max - min) / max, score = sat * sat * max;
                        w[(int)(c.GetHue() / 360 * H) % H] += score; total += score;
                    }
            if (total < 1600 * 0.02) // a grey cover: pale tinted whites instead of an invented colour
                return new[] { new[] { 0.42f, 0.50f, 0.68f }, new[] { 0.78f, 0.82f, 0.92f }, new[] { 0.98f, 0.92f, 0.86f } };

            var hues = new List<double>();
            foreach (int i in Enumerable.Range(0, H).OrderByDescending(i => w[i]))
            {
                if (w[i] < total * 0.04) break;
                double hue = (i + 0.5) / H;
                if (hues.All(o => Math.Min(Math.Abs(o - hue), 1 - Math.Abs(o - hue)) > 0.09)) hues.Add(hue);
                if (hues.Count == 3) break;
            }
            while (hues.Count < 3) hues.Add((hues[0] + (hues.Count == 1 ? 0.09 : 0.91)) % 1);
            return new[] { Hsv(hues[0], 0.85, 0.95), Hsv(hues[1], 0.75, 1), Hsv(hues[2], 0.6, 1) };
        }

        public static float[] Hsv(double h, double s, double v)
        {
            Func<double, float> f = n => { double k = (n + h * 6) % 6; return (float)(v - v * s * Math.Max(0, Math.Min(Math.Min(k, 4 - k), 1))); };
            return new[] { f(5), f(3), f(1) };
        }
    }
}
