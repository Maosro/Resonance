using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace Resonance
{
    class Song { public double Seconds; public string Title, Artist, Image; public Bitmap Thumb; }

    /// <summary>
    /// Reads the upcoming songs through Spotify's official API, after the user signs in on Spotify's own page (PKCE).
    /// It may only read what is playing. The sign-in is kept in spotify.dat, encrypted for this Windows account.
    /// </summary>
    class Spotify
    {
        public const string Redirect = "http://127.0.0.1:8973/callback";
        const string Scope = "user-read-playback-state";
        string accounts = "https://accounts.spotify.com", api = "https://api.spotify.com/v1";
        static string FilePath { get { return Path.Combine(Settings.Dir, "spotify.dat"); } }
        readonly object gate = new object();
        string client, refresh, access; DateTime expires;
        bool testing;
        public string Error;
        public DateTime WaitUntil;
        public bool Connected { get { return refresh != null; } }

        public Spotify()
        {
            try
            {
                if (!File.Exists(FilePath)) return;
                var p = Encoding.UTF8.GetString(ProtectedData.Unprotect(File.ReadAllBytes(FilePath), null, DataProtectionScope.CurrentUser)).Split('\n');
                client = p[0]; refresh = p[1];
            }
            catch (Exception e) { Log.Write("Spotify sign-in could not be read: " + e.Message); }
        }
        public Spotify(string testServer) { accounts = testServer; api = testServer + "/v1"; testing = true; } // --queue-test only

        void Save()
        {
            if (!testing) File.WriteAllBytes(FilePath, ProtectedData.Protect(Encoding.UTF8.GetBytes(client + "\n" + refresh), null, DataProtectionScope.CurrentUser));
        }
        public void Disconnect() { lock (gate) { refresh = access = null; try { File.Delete(FilePath); } catch { } } }

        static string B64(byte[] b) { return Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_'); }

        /// <summary>Opens Spotify's sign-in page and waits up to three minutes for the answer. Call off the UI thread.</summary>
        public void Connect(string clientId, Action<string> open)
        {
            var rnd = new byte[48]; using (var r = RandomNumberGenerator.Create()) r.GetBytes(rnd);
            string verifier = B64(rnd), challenge, state;
            using (var sha = SHA256.Create()) challenge = B64(sha.ComputeHash(Encoding.ASCII.GetBytes(verifier)));
            using (var r = RandomNumberGenerator.Create()) r.GetBytes(rnd);
            state = B64(rnd);
            var listen = new TcpListener(IPAddress.Loopback, 8973);
            listen.Start();
            try
            {
                open(accounts + "/authorize?response_type=code&client_id=" + Web.Q(clientId) + "&scope=" + Web.Q(Scope) + "&redirect_uri=" + Web.Q(Redirect)
                    + "&code_challenge_method=S256&code_challenge=" + challenge + "&state=" + state);
                var until = DateTime.UtcNow.AddMinutes(3);
                while (true)
                {
                    while (!listen.Pending()) { if (DateTime.UtcNow > until) throw new Exception("No answer from Spotify after three minutes."); Thread.Sleep(100); }
                    using (var c = listen.AcceptTcpClient())
                    {
                        c.ReceiveTimeout = 5000;
                        var st = c.GetStream();
                        string line; try { line = new StreamReader(st).ReadLine() ?? ""; } catch (IOException) { continue; }
                        var q = new Dictionary<string, string>();
                        int a = line.IndexOf('?'), b = line.LastIndexOf(' ');
                        if (line.StartsWith("GET /callback?") && b > a)
                            foreach (var kv in line.Substring(a + 1, b - a - 1).Split('&')) { int e = kv.IndexOf('='); if (e > 0) q[kv.Substring(0, e)] = Uri.UnescapeDataString(kv.Substring(e + 1)); }
                        string got; bool ours = q.TryGetValue("state", out got) && got == state;
                        bool ok = ours && q.ContainsKey("code");
                        var body = Encoding.UTF8.GetBytes("<!doctype html><meta charset=utf-8><title>Resonance</title><body style='font:20px Segoe UI;background:#111;color:#eee;text-align:center;padding-top:20vh'>"
                            + (ok ? "Spotify is connected. You can close this tab." : "Spotify was not connected. You can close this tab."));
                        var head = Encoding.ASCII.GetBytes("HTTP/1.1 " + (ours ? "200 OK" : "400 Bad Request") + "\r\nContent-Type: text/html\r\nContent-Length: " + body.Length + "\r\nConnection: close\r\n\r\n");
                        try { st.Write(head, 0, head.Length); st.Write(body, 0, body.Length); } catch (IOException) { }
                        if (!ours) continue; // something else knocked on the port
                        if (!ok) throw new Exception("Spotify said: " + (q.ContainsKey("error") ? q["error"] : "no"));
                        lock (gate)
                        {
                            client = clientId;
                            Token("grant_type=authorization_code&code=" + Web.Q(q["code"]) + "&redirect_uri=" + Web.Q(Redirect) + "&code_verifier=" + verifier);
                        }
                        WaitUntil = DateTime.MinValue; Error = null;
                        return;
                    }
                }
            }
            finally { listen.Stop(); }
        }

        void Token(string form)
        {
            var r = (HttpWebRequest)WebRequest.Create(accounts + "/api/token");
            r.Method = "POST"; r.ContentType = "application/x-www-form-urlencoded"; r.UserAgent = "ResonanceWallpaper/1.0"; r.Timeout = 12000;
            var b = Encoding.ASCII.GetBytes(form + "&client_id=" + Web.Q(client));
            using (var s = r.GetRequestStream()) s.Write(b, 0, b.Length);
            using (var a = r.GetResponse()) using (var s = a.GetResponseStream()) using (var m = new MemoryStream())
            {
                s.CopyTo(m);
                var j = Web.Json(m.ToArray());
                access = (string)Web.At(j, "access_token");
                expires = DateTime.UtcNow.AddSeconds(Convert.ToInt32(Web.At(j, "expires_in")) - 60);
                refresh = Web.At(j, "refresh_token") as string ?? refresh;
                Save();
            }
        }

        /// <summary>Current song first, then what is next. Null when it is not available right now.</summary>
        public List<Song> Queue()
        {
            if (DateTime.UtcNow < WaitUntil) return null;
            try
            {
                lock (gate)
                {
                    if (refresh == null) return null;
                    if (access == null || DateTime.UtcNow > expires) Token("grant_type=refresh_token&refresh_token=" + Web.Q(refresh));
                    var j = Web.Json(Web.Get(api + "/me/player/queue", access));
                    if (j == null || Web.At(j, "currently_playing") == null) return null;
                    var l = new List<Song> { Read(Web.At(j, "currently_playing")) };
                    foreach (var o in Web.At(j, "queue") as object[] ?? new object[0]) if (l.Count < QueueWheel.Rows) l.Add(Read(o));
                    Error = null;
                    return l;
                }
            }
            catch (WebException e)
            {
                var a = e.Response as HttpWebResponse; int code = a == null ? 0 : (int)a.StatusCode, wait = 30;
                if (code == 429) int.TryParse(a.Headers["Retry-After"], out wait);
                if (code == 401) access = null;
                if (code == 400) { refresh = null; Error = "Spotify needs you to connect again"; } // the sign-in was revoked
                else Error = code == 403 ? "Spotify refused: the app owner needs Premium" : "Spotify did not answer (" + (code == 0 ? e.Message : code.ToString()) + ")";
                WaitUntil = DateTime.UtcNow.AddSeconds(Math.Max(5, wait));
                Log.Write(Error);
                return null;
            }
        }

        static Song Read(object o)
        {
            var artists = Web.At(o, "artists") as object[]; // podcasts have a show instead
            var album = Web.At(o, "album") ?? Web.At(o, "show");
            var images = Web.At(album, "images") as object[] ?? Web.At(o, "images") as object[] ?? new object[0];
            var img = images.OrderBy(i => Math.Abs(Convert.ToInt32(Web.At(i, "width") ?? 0) - 300)).FirstOrDefault();
            return new Song
            {
                Seconds = Convert.ToDouble(Web.At(o, "duration_ms") ?? 0) / 1000,
                Title = Web.At(o, "name") as string ?? "", Image = Web.At(img, "url") as string,
                Artist = artists != null ? string.Join(", ", artists.Select(a => Web.At(a, "name") as string)) : Web.At(album, "name") as string ?? ""
            };
        }

        /// <summary>The window that walks through connecting.</summary>
        public void ShowDialog()
        {
            using (var f = new Form { Text = "Show your Spotify queue", ClientSize = new Size(560, 372), FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false,
                StartPosition = FormStartPosition.CenterScreen, Font = new Font("Segoe UI", 10), AutoScaleMode = AutoScaleMode.Dpi, TopMost = true })
            {
                var text = new Label { Location = new Point(20, 16), Size = new Size(520, 176), Text =
                    "Spotify only shares your queue with apps you register yourself. It is free, and your account needs Premium.\n\n" +
                    "1.  Open the Spotify dashboard, sign in and choose Create app.\n" +
                    "2.  Give it any name. Paste the redirect address below and press Add.\n" +
                    "3.  Save, then copy the app's Client ID into the box.\n" +
                    "4.  Press Connect and agree on Spotify's page." };
                var dash = new Button { Text = "Open dashboard", Location = new Point(20, 196), Size = new Size(160, 34) };
                var l1 = new Label { Text = "Redirect address", Location = new Point(20, 246), Size = new Size(130, 26) };
                var uri = new TextBox { Text = Redirect, ReadOnly = true, Location = new Point(156, 243), Width = 300 };
                var copy = new Button { Text = "Copy", Location = new Point(464, 241), Size = new Size(76, 30) };
                var l2 = new Label { Text = "Client ID", Location = new Point(20, 284), Size = new Size(130, 26) };
                var id = new TextBox { Text = client ?? "", Location = new Point(156, 281), Width = 384 };
                var state = new Label { Location = new Point(20, 326), Size = new Size(390, 40), AutoEllipsis = true };
                var go = new Button { Text = "Connect", Location = new Point(424, 322), Size = new Size(116, 36) };
                Action<string> web = u => Process.Start(new ProcessStartInfo(u) { UseShellExecute = true });
                dash.Click += (o, e) => web("https://developer.spotify.com/dashboard");
                copy.Click += (o, e) => { Clipboard.SetText(Redirect); copy.Text = "Copied"; };
                go.Click += (o, e) =>
                {
                    string cid = id.Text.Trim();
                    if (cid.Length != 32 || !cid.All(Uri.IsHexDigit)) { state.Text = "The Client ID is 32 letters and numbers."; return; }
                    go.Enabled = false; state.Text = "Waiting for you to agree in the browser…";
                    new Thread(() =>
                    {
                        string err = null;
                        try { Connect(cid, web); } catch (Exception x) { err = x.Message; }
                        try { f.BeginInvoke((Action)(() => { if (err == null) f.Close(); else { state.Text = err; go.Enabled = true; } })); } catch (InvalidOperationException) { }
                    }) { IsBackground = true }.Start();
                };
                f.Controls.AddRange(new Control[] { text, dash, l1, uri, copy, l2, id, state, go });
                f.ShowDialog();
            }
        }
    }

    /// <summary>The rows beside the queue circle, as one tall picture. A new object each time something changes.</summary>
    class QueueView { public Bitmap Image; public int Count; public string Top; public bool Upcoming; public string[] Titles; }

    class QueueWheel
    {
        public const float TextWidth = 425;
        public const int Rows = 6, W = 820, RowH = 120;
        readonly NowPlaying np; readonly Settings cfg; public readonly Spotify Spotify;
        volatile bool stop;
        public volatile QueueView Current;
        readonly List<Song> earlier = new List<Song>();
        readonly Dictionary<string, Bitmap> thumbs = new Dictionary<string, Bitmap>();

        public QueueWheel(NowPlaying n, Settings c, Spotify s) { np = n; cfg = c; Spotify = s; }
        public void Start() { new Thread(Loop) { IsBackground = true, Name = "queue" }.Start(); }
        public void Stop() { stop = true; }

        void Loop()
        {
            string shown = null; Track last = null; List<Song> next = null; var askAt = DateTime.MinValue; int again = 0;
            while (!stop)
            {
                Thread.Sleep(250);
                try
                {
                    var t = np.Current;
                    if (t == null) continue;
                    if (last == null || last.Key != t.Key)
                    {
                        if (last != null) { earlier.RemoveAll(s => s.Title == last.Title && s.Artist == last.Artist); earlier.Insert(0, new Song { Title = last.Title, Artist = last.Artist, Thumb = last.Cover }); }
                        if (earlier.Count > 12) earlier.RemoveAt(12);
                        askAt = DateTime.UtcNow.AddMilliseconds(600); again = 0;
                        // Move the list up at once; the real answer follows a moment later.
                        if (next != null) next = next.Count > 1 && next[1].Title == t.Title ? next.Skip(1).ToList() : null;
                    }
                    last = t;
                    if (cfg.QueueOn < 0 && cfg.LyricsOn < 0) continue;
                    if (!Spotify.Connected || !t.FromSpotify) next = null;
                    else if (DateTime.UtcNow > askAt)
                    {
                        askAt = DateTime.UtcNow.AddSeconds(12);
                        var q = Spotify.Queue();
                        if (q != null && q[0].Title == t.Title && q[0].Seconds > 0 && !t.Exact)
                        {
                            // With crossfade on, the player reports songs shorter than they are, which spoils the lyrics search.
                            if (Math.Abs(q[0].Seconds - t.Duration) > 1) Log.Write(string.Format("Length: {0:0.0} s, the player said {1:0.0} s", q[0].Seconds, t.Duration));
                            t.Duration = q[0].Seconds; t.Exact = true;
                        }
                        if (q != null && q[0].Title == t.Title) { foreach (var s in q.Skip(1)) s.Thumb = Thumb(s.Image); next = q; }
                        else if (q != null && again++ < 4) askAt = DateTime.UtcNow.AddSeconds(1.5); // Spotify is still a song behind
                    }
                    var rows = new List<Song> { new Song { Title = t.Title, Artist = t.Artist, Thumb = t.Cover } };
                    bool upcoming = next != null && next.Count > 1;
                    rows.AddRange((upcoming ? next.Skip(1) : earlier.Where(s => s.Title != t.Title)).Take(Rows - 1));
                    string key = cfg.Lettering + upcoming + string.Join("|", rows.Select(r => r.Title + r.Artist + (r.Thumb != null)));
                    if (key == shown) continue;
                    shown = key;
                    Current = Draw(rows, upcoming, cfg.Lettering);
                }
                catch (Exception e) { Log.Write("Queue: " + e.Message); Thread.Sleep(3000); }
            }
        }

        Bitmap Thumb(string url)
        {
            if (url == null || !url.StartsWith("https://")) return null;
            Bitmap b;
            if (thumbs.TryGetValue(url, out b)) return b;
            try
            {
                using (var m = new MemoryStream(Web.Get(url))) using (var i = Image.FromStream(m)) b = NowPlaying.Square(i, 160);
                if (thumbs.Count > 60) thumbs.Clear();
                return thumbs[url] = b;
            }
            catch (Exception) { return null; }
        }

        public static QueueView Draw(List<Song> rows, bool upcoming, string lettering)
        {
            var img = new Bitmap(W, RowH * Rows, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(img))
            using (var title = Fonts.Title(lettering, 34))
            using (var small = new Font("Segoe UI", 24, FontStyle.Regular, GraphicsUnit.Pixel))
            using (var tag = new Font("Segoe UI", 18, FontStyle.Bold, GraphicsUnit.Pixel))
            using (var dim = new SolidBrush(Color.FromArgb(190, 255, 255, 255)))
            using (var amber = new SolidBrush(Color.FromArgb(255, 190, 70)))
            using (var sf = new StringFormat(StringFormatFlags.NoWrap) { Alignment = StringAlignment.Far, Trimming = StringTrimming.EllipsisCharacter })
            {
                g.SmoothingMode = SmoothingMode.AntiAlias; g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                for (int i = 0; i < rows.Count && i < Rows; i++)
                {
                    float y = i * RowH;
                    string label = i == 0 ? "NOW PLAYING" : i == 1 ? (upcoming ? "UP NEXT" : "EARLIER") : null;
                    const float tx = W - 92; // cover on the right, next to the circle; text runs away from it
                    using (var p = Round(tx, y + 18, 84, 14))
                    {
                        if (rows[i].Thumb != null) { g.SetClip(p); lock (rows[i].Thumb) g.DrawImage(rows[i].Thumb, tx, y + 18, 84, 84); g.ResetClip(); }
                        else using (var br = new SolidBrush(Color.FromArgb(50, 255, 255, 255))) g.FillPath(br, p);
                    }
                    float ty = label != null ? y + 28 : y + 18;
                    if (label != null) g.DrawString(label, tag, i == 0 ? amber : dim, new RectangleF(0, y + 5, tx - 14, 26), sf);
                    // Names stay within TextWidth so they never reach the lyrics: smaller letters first, then two lines
                    float wide = g.MeasureString(rows[i].Title, title, 9999, sf).Width, px = Math.Min(34, 34 * TextWidth / wide), under = 45;
                    if (px >= 26)
                        using (var fit = Fonts.Title(lettering, px)) g.DrawString(rows[i].Title, fit, Brushes.White, new RectangleF(tx - 12 - TextWidth, ty + (34 - px) * 0.7f, TextWidth, 48), sf);
                    else
                    {
                        under = 54;
                        using (var fit = Fonts.Title(lettering, 24))
                        using (var two = new StringFormat(StringFormatFlags.LineLimit) { Alignment = StringAlignment.Far, Trimming = StringTrimming.EllipsisWord })
                            g.DrawString(rows[i].Title, fit, Brushes.White, new RectangleF(tx - 12 - TextWidth, ty, TextWidth, fit.GetHeight(g) * 2 + 2), two);
                    }
                    g.DrawString(rows[i].Artist, small, dim, new RectangleF(tx - 13 - TextWidth, ty + under, TextWidth, 34), sf);
                }
            }
            return new QueueView { Image = img, Upcoming = upcoming, Titles = rows.Select(r => r.Title).ToArray(), Count = Math.Min(Rows, rows.Count), Top = rows[0].Title + "\n" + rows[0].Artist };
        }

        static GraphicsPath Round(float x, float y, float s, float r)
        {
            var p = new GraphicsPath();
            p.AddArc(x, y, r * 2, r * 2, 180, 90); p.AddArc(x + s - r * 2, y, r * 2, r * 2, 270, 90);
            p.AddArc(x + s - r * 2, y + s - r * 2, r * 2, r * 2, 0, 90); p.AddArc(x, y + s - r * 2, r * 2, r * 2, 90, 90);
            p.CloseFigure();
            return p;
        }
    }
}
