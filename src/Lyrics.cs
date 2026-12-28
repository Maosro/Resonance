using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;

namespace Resonance
{
    static class Web
    {
        static Web() { ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12 | (SecurityProtocolType)12288; }

        /// <summary>Returns the body, or null on 204/404. Other failures throw WebException.</summary>
        public static byte[] Get(string url, string bearer = null)
        {
            var r = (HttpWebRequest)WebRequest.Create(url);
            r.UserAgent = "ResonanceWallpaper/1.0"; r.Timeout = 12000; r.ReadWriteTimeout = 12000;
            if (bearer != null) r.Headers["Authorization"] = "Bearer " + bearer;
            try
            {
                using (var a = (HttpWebResponse)r.GetResponse())
                using (var s = a.GetResponseStream())
                using (var m = new MemoryStream())
                {
                    if (a.StatusCode == HttpStatusCode.NoContent) return null;
                    s.CopyTo(m);
                    return m.ToArray();
                }
            }
            catch (WebException e)
            {
                var a = e.Response as HttpWebResponse;
                if (a != null && a.StatusCode == HttpStatusCode.NotFound) { a.Close(); return null; }
                throw;
            }
        }
        public static object Json(byte[] b)
        {
            return b == null ? null : new JavaScriptSerializer { MaxJsonLength = 20000000 }.DeserializeObject(Encoding.UTF8.GetString(b));
        }
        public static object At(object o, string key)
        {
            var d = o as Dictionary<string, object>; object v;
            return d != null && d.TryGetValue(key, out v) ? v : null;
        }
        public static string Q(string s) { return Uri.EscapeDataString(s ?? ""); }
    }

    static class Fonts
    {
        // name in the menu, big words, little words, thin words; only sets whose main font is installed are offered
        static readonly string[][] All =
        {
            new[] { "Panton", "Panton Black Caps", "Panton Black Caps", "Bahnschrift Light" },
            new[] { "Bubbly", "Hey Comic", "Segoe Print", "Ink Free" }, new[] { "Handwritten", "Segoe Print", "Ink Free", "Ink Free" },
            new[] { "Comic", "Comic Sans MS", "Segoe Print", "Ink Free" }, new[] { "Poster", "Impact", "Segoe Script", "Bahnschrift Light" },
            new[] { "Chunky", "Montserrat Black", "Segoe Print", "Segoe UI Light" }, new[] { "Clean", "Segoe UI Black", "Segoe UI Semibold", "Segoe UI Light" }
        };
        static readonly HashSet<string> have = Installed();
        static HashSet<string> Installed() { using (var c = new System.Drawing.Text.InstalledFontCollection()) return new HashSet<string>(c.Families.Select(f => f.Name)); }
        public static string[] Names { get { return All.Where(s => have.Contains(s[1])).Select(s => s[0]).ToArray(); } }
        public static string[] Set(string name) { return All.FirstOrDefault(s => s[0] == name && have.Contains(s[1])) ?? All.FirstOrDefault(s => have.Contains(s[1])) ?? All.Last(); }
        public static FontFamily Family(string n) { return have.Contains(n) ? new FontFamily(n) : new FontFamily("Segoe UI"); }
        public static FontStyle Style(FontFamily f) { return f.Name != "Segoe Print" && f.IsStyleAvailable(FontStyle.Regular) ? FontStyle.Regular : FontStyle.Bold; }
        public static Font Title(string name, float px) { var f = Family(Set(name)[1]); return new Font(f, px, Style(f), GraphicsUnit.Pixel); }
    }

    /// <summary>One lyric line laid out as a picture. Alpha is the lettering, red says when each word appears.</summary>
    class LyricCard { public Bitmap Image; public float Reveal; }
    class Line { public double T, End; public string Text; public List<KeyValuePair<double, string>> Words; public double Heard; } // Words only when each one is timed; Heard: the share of them recognised by listening

    /// <summary>Finds timed lyrics for the current song (lrclib.net) and draws each line as big mixed-size lettering.</summary>
    class Lyrics
    {
        public const int W = 1700, H = 760;
        readonly NowPlaying np; readonly Settings cfg;
        volatile bool stop;
        readonly object gate = new object();
        List<Line> lines; Track track;
        readonly Dictionary<int, LyricCard> cards = new Dictionary<int, LyricCard>();
        public LyricCard Fixed; // used by --shots
        public string Status = "";

        public Lyrics(NowPlaying n, Settings c) { np = n; cfg = c; }
        public void Start() { new Thread(Loop) { IsBackground = true, Name = "lyrics" }.Start(); }
        public void Stop() { stop = true; }

        // Players report what they have sent to the speakers; it is heard a moment later, more so on wireless headsets.
        double Heard { get { return np.Position - cfg.LyricDelay; } }

        /// <summary>The card to show now, seconds since it started, and seconds until the next one.</summary>
        public LyricCard Now(out float since, out float left)
        {
            since = left = 5;
            if (Fixed != null) { since = 0.9f; return Fixed; }
            lock (gate)
            {
                if (lines == null || track != np.Playing) return null;
                double pos = Heard;
                int i = Index(pos);
                LyricCard c;
                if (i < 0 || !cards.TryGetValue(i, out c)) return null;
                since = (float)(pos - lines[i].T);
                left = i + 1 < lines.Count ? (float)(lines[i + 1].T - pos) : 6 - since;
                double stay = lines[i].End > lines[i].T ? Math.Max(4, lines[i].End - lines[i].T + 1.5) : 7;
                if (left > stay - since) left = (float)stay - since; // do not leave a line up through a long solo
                return left <= 0 ? null : c;
            }
        }
        int Index(double pos)
        {
            int i = -1;
            while (i + 1 < lines.Count && lines[i + 1].T <= pos) i++;
            return i;
        }

        // For the listener: songs looked up without finding timed lyrics, with their untimed words if there are any
        readonly Dictionary<string, List<string>> missing = new Dictionary<string, List<string>>();
        public volatile string Settled; // the song that was looked up last
        volatile string again;
        readonly Dictionary<string, List<Line>> guides = new Dictionary<string, List<Line>>();
        /// <summary>The site's weak timing of a song that is still to be listened to, or null.</summary>
        public List<Line> Guide(string key) { List<Line> l; lock (missing) return guides.TryGetValue(key, out l) ? l : null; }
        public bool Lacks(string key, out List<string> plain) { lock (missing) return missing.TryGetValue(key, out plain); }
        /// <summary>Looks a song up again, because its lyrics have just been timed.</summary>
        public void Look(string key) { lock (missing) { missing.Remove(key); guides.Remove(key); } again = key; }
        /// <summary>Notes that listening gave nothing usable, so that it is not tried for ever.</summary>
        public static void Unclear(Track t)
        {
            string f = SavedAs(t); double had; int tries;
            if (Rough(f, out had, out tries)) File.WriteAllLines(f, File.ReadAllLines(f).Select(r => r.StartsWith("[re:rough") ? Mark(had, tries + 1) : r), new UTF8Encoding(false));
            else if (!File.Exists(f)) { Directory.CreateDirectory(Path.GetDirectoryName(f)); File.WriteAllLines(f, new[] { "[by:Resonance, listened but not clear enough]", Mark(0, 1) }, new UTF8Encoding(false)); }
        }

        static string SavedAs(Track t)
        {
            string n = Regex.Replace(t.Artist + " - " + t.Title, @"[\\/:*?""<>|\x00-\x1f]", "_");
            return Path.Combine(Settings.Dir, "lyrics", (n.Length > 150 ? n.Substring(0, 150) : n).Trim(' ', '.') + ".lrc");
        }
        static string Clock(double t) { double c = Math.Floor(t * 100 + 0.001); return string.Format(CultureInfo.InvariantCulture, "{0:00}:{1:00.00}", Math.Floor(c / 6000), c % 6000 / 100); }

        /// <summary>Keeps lines as [01:02.50] &lt;01:02.50&gt; word &lt;01:02.90&gt; word, a common format that can be edited by hand.</summary>
        public static bool Save(Track t, List<Line> l, double matched, bool rough)
        {
            string f = SavedAs(t); double had; int tries; bool was = Rough(f, out had, out tries);
            // When an earlier timing exists this was another try; it only counts if more words were recognised
            if (was && matched <= had)
            {
                File.WriteAllLines(f, File.ReadAllLines(f).Select(r => r.StartsWith("[re:rough") ? Mark(had, tries + 1) : r), new UTF8Encoding(false));
                return false;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(f));
            File.WriteAllLines(f, new[] { "[by:Resonance, timed by listening]", rough ? Mark(matched, tries + 1) : "[re:done]" }.Concat(l.Select(x => "[" + Clock(x.T) + "] " + string.Join(" ", x.Words.Select(w => "<" + Clock(w.Key) + "> " + w.Value)))), new UTF8Encoding(false));
            return true;
        }
        // Part of a rough timing was guessed, so the song is listened to again, three times at most
        static string Mark(double matched, int tries) { return string.Format(CultureInfo.InvariantCulture, "[re:rough, {0:0}% of the words heard, tries: {1}]", matched * 100, tries); }
        static bool Rough(string file, out double matched, out int tries)
        {
            matched = 0; tries = 0;
            if (!File.Exists(file)) return false;
            var m = Regex.Match(File.ReadAllText(file), @"\[re:rough, (\d+)% of the words heard, tries: (\d+)\]");
            if (!m.Success) return false;
            matched = int.Parse(m.Groups[1].Value) / 100.0; tries = int.Parse(m.Groups[2].Value);
            return true;
        }

        static List<Line> Saved(Track t)
        {
            string f = SavedAs(t);
            if (!File.Exists(f)) return null;
            var res = new List<Line>();
            foreach (var raw in File.ReadAllLines(f))
            {
                var one = Parse(raw); // a line with one time; words may each have their own in < >
                if (one == null) continue;
                var words = Regex.Matches(raw, @"<(\d+):(\d+(?:\.\d+)?)>\s*([^<]*)").Cast<Match>().Where(m => m.Groups[3].Value.Trim() != "").Select(m => new KeyValuePair<double, string>(
                    int.Parse(m.Groups[1].Value) * 60 + double.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture), m.Groups[3].Value.Trim())).ToList();
                foreach (var x in one)
                {
                    x.Text = Regex.Replace(x.Text, " {2,}", " ");
                    if (one.Count == 1 && words.Count > 0) { x.Words = words; x.End = words.Last().Key + 0.5; }
                    res.Add(x);
                }
            }
            return res.Count == 0 ? null : res.OrderBy(x => x.T).ToList();
        }

        void Loop()
        {
            string key = null, font = cfg.Lettering; int tries = 0; int retryAt = 0, since = 0, looked = 0; DateTime saved = DateTime.MinValue; double length = 0; Track seen = null;
            while (!stop)
            {
                Thread.Sleep(60);
                if (cfg.LyricsOn < 0) continue;
                var t = np.Playing;
                if (t == null) continue;
                if (seen == null || seen.Key != t.Key) { since = Environment.TickCount; lock (gate) { lines = null; track = null; cards.Clear(); } }
                seen = t;
                if (Environment.TickCount - since < 900) continue; // let the player settle on the new song's length
                // A song played again keeps its lyrics, so notice when its file in the lyrics folder was changed
                if (t.Key == key && Environment.TickCount - looked > 1000)
                {
                    looked = Environment.TickCount;
                    if (File.GetLastWriteTimeUtc(SavedAs(t)) != saved) { Log.Write("Lyrics: the file of this song was changed, reading it again"); again = key; }
                }
                if (again != null) { if (again == t.Key) key = null; again = null; }
                if (t.Key == key && tries == 0 && Math.Abs(t.Duration - length) > 2) key = null;
                if (t.Key != key || (tries > 0 && tries < 4 && Environment.TickCount - retryAt > 0))
                {
                    if (t.Key != key) tries = 0;
                    key = t.Key; length = t.Duration; saved = File.GetLastWriteTimeUtc(SavedAs(t)); looked = Environment.TickCount;
                    lock (gate) { lines = null; track = null; cards.Clear(); }
                    try
                    {
                        List<string> plain = null; bool instrumental = false, own = false, weak = false, asked = true; List<Line> found;
                        try { found = Find(t, out plain, out instrumental, out weak); } catch { found = Saved(t); own = true; asked = false; if (found == null) throw; }
                        List<Line> site = weak ? found.Where(x => x.Text != "").ToList() : null;
                        if (found == null || weak) { var mine = Saved(t); if (mine != null) { found = mine; own = true; } }
                        double had; int tried; string file = SavedAs(t); bool rough = Rough(file, out had, out tried);
                        bool listen = asked && !instrumental && (found == null || weak || own) && (rough ? tried < (weak ? 2 : 3) : !File.Exists(file));
                        lock (missing)
                        {
                            missing.Remove(t.Key); guides.Remove(t.Key);
                            if (listen) { missing[t.Key] = weak ? site.Select(x => x.Text).ToList() : plain; if (weak) guides[t.Key] = site; }
                        }
                        Settled = t.Key;
                        Status = found == null ? (instrumental ? "no singing in this song" : plain != null ? "words found, but not timed yet" : "none found for this song") : own ? "timed by listening" : found.Any(x => x.Words != null) ? "timed word by word" : "timed line by line";
                        lock (gate) { lines = found; track = t; }
                        Log.Write("Lyrics: " + (found == null ? Status : found.Count + " lines, " + Status));
                        tries = 0;
                    }
                    catch (Exception e)
                    {
                        Status = "could not reach lrclib.net";
                        Log.Write("Lyrics: " + e.Message);
                        tries++; retryAt = Environment.TickCount + 15000 * tries;
                    }
                }
                List<Line> l; lock (gate) { if (track != t && lines != null && track.Key == t.Key) track = t; l = lines; }
                if (l == null) continue;
                int at = Index(Heard);
                if (font != cfg.Lettering) { font = cfg.Lettering; lock (gate) cards.Clear(); }
                for (int i = Math.Max(0, at); i <= at + 2 && i < l.Count; i++)
                {
                    bool have; lock (gate) have = cards.ContainsKey(i);
                    if (have) continue;
                    double len = i + 1 < l.Count ? l[i + 1].T - l[i].T : 4, room = len;
                    if (l[i].End > l[i].T) len = Math.Min(len, l[i].End - l[i].T);
                    var c = l[i].Text == "" ? null : Draw(l[i].Text, len, i, font, l[i].Words == null ? null : l[i].Words.Select(w => new KeyValuePair<double, string>(w.Key - l[i].T, w.Value)).ToList(), room, Pace(l));
                    lock (gate) if (lines == l) cards[i] = c;
                }
                lock (gate) foreach (int old in cards.Keys.Where(k => k < at - 1 || k > at + 3).ToArray()) cards.Remove(old);
            }
        }

        /// <summary>Timed lyrics, or null; then plain has the untimed words when the site has those.</summary>
        /// Weak means the timing rests on a single copy, or on times for whole lines only.
        public static List<Line> Find(Track t, out List<string> plain, out bool instrumental, out bool weak)
        {
            plain = null; instrumental = weak = false;
            string title = Regex.Replace(t.Title, @"\s*[\(\[](feat|ft|with)\.? [^\)\]]*[\)\]]", "", RegexOptions.IgnoreCase);
            string first = t.Artist.Split(',', ';')[0].Trim();
            var found = new List<object>();
            var all = Web.Json(Web.Get("https://lrclib.net/api/search?track_name=" + Web.Q(title) + "&artist_name=" + Web.Q(first))) as object[];
            if (all != null) found.AddRange(all);
            all = Web.Json(Web.Get("https://lrclib.net/api/search?q=" + Web.Q(title + " " + first))) as object[];
            if (all != null) found.AddRange(all);
            if (t.Duration >= 1 && t.Duration <= 3600)
                found.Add(Web.Json(Web.Get("https://lrclib.net/api/get?track_name=" + Web.Q(title) + "&artist_name=" + Web.Q(t.Artist)
                    + (t.Album != "" ? "&album_name=" + Web.Q(t.Album) : "") + "&duration=" + (int)Math.Round(t.Duration))));

            // There are often many copies, and some are timed badly or to another recording.
            // Keep the ones as long as this song, drop repeats, and trust the one the others agree with most.
            var copies = Fitting(found, t.Duration, 3);
            if (copies.Count == 0)
            {
                // The site may write the artist differently, such as WHOiAM for who.i.am: search by title and compare only letters and digits
                var artists = t.Artist.Split(',', ';', '&').Select(Plain).Where(x => x.Length > 1).ToList();
                all = Web.Json(Web.Get("https://lrclib.net/api/search?q=" + Web.Q(title))) as object[];
                if (all != null) found.AddRange(all.Where(o =>
                {
                    string by = Plain(Web.At(o, "artistName") as string ?? ""), name = Plain(Web.At(o, "trackName") as string ?? "");
                    return name == Plain(title) && artists.Any(x => by == x || (x.Length > 4 && by.Contains(x)));
                }));
                copies = Fitting(found, t.Duration, 3);
            }
            // Without Spotify's own answer the length can be short by the crossfade, 12 seconds at most.
            if (!t.Exact && !copies.Values.Any(l => Timed(l) > 0.6)) { var more = Fitting(found, t.Duration, 13); if (more.Count > copies.Count) copies = more; }
            if (copies.Count == 0)
            {
                var near = found.Where(o => { object d = Web.At(o, "duration"); if (d == null) return false; double off = Convert.ToDouble(d, CultureInfo.InvariantCulture) - t.Duration; return t.Duration <= 0 || (off >= -3 && off <= (t.Exact ? 3 : 13)); }).ToList();
                // Headings such as [Chorus] are not sung
                plain = near.Select(o => ((Web.At(o, "plainLyrics") as string) ?? "").Split('\n').Select(x => Regex.Replace(x, @"\[[^\]]*\]", "").Trim().Trim('♪', ' ')).Where(x => x.Any(char.IsLetterOrDigit)).ToList())
                    .Where(x => x.Count > 1).OrderByDescending(x => x.Sum(y => y.Length)).FirstOrDefault();
                instrumental = plain == null && near.Any(o => Equals(Web.At(o, "instrumental"), true));
                return null;
            }
            var pick = Pick(copies.Values.ToList());
            double doubt = Doubt(pick, copies.Values);
            weak = copies.Count == 1 || Timed(pick) <= 0.6 || Crammed(pick) >= 0.1 || doubt > 0.25;
            if (doubt > 0.25) Log.Write(string.Format(CultureInfo.InvariantCulture, "Lyrics: the copies are {0:0.00} s apart, so this song is timed by listening", doubt));
            return pick;
        }

        /// <summary>Every timed copy of a song, also those for longer or shorter versions of it.</summary>
        public static List<List<Line>> Versions(Track t)
        {
            var all = Web.Json(Web.Get("https://lrclib.net/api/search?q=" + Web.Q(t.Title + " " + t.Artist.Split(',', ';')[0].Trim()))) as object[];
            return all == null ? new List<List<Line>>() : all.Select(o => Parse(Web.At(o, "syncedLyrics") as string)).Where(l => l != null).Select(l => l.Where(x => x.Text != "").ToList()).Where(l => l.Count > 4).ToList();
        }

        static Dictionary<string, List<Line>> Fitting(List<object> found, double seconds, double longer)
        {
            var copies = new Dictionary<string, List<Line>>();
            foreach (var o in found)
            {
                object d = Web.At(o, "duration");
                if (d == null) continue;
                double off = Convert.ToDouble(d, CultureInfo.InvariantCulture) - seconds;
                if (seconds > 0 && (off < -3 || off > longer)) continue;
                var l = Best(o);
                if (l == null || l.Count(x => x.Text != "") < 2) continue;
                // Singing after the end of the song: the timing was made for a longer version
                double ends = Convert.ToDouble(d, CultureInfo.InvariantCulture);
                if (ends > 30 && l.Last(x => x.Text != "").T > ends + 3) continue;
                string id = string.Join(",", l.Take(8).Select(x => Math.Round(x.T, 1).ToString(CultureInfo.InvariantCulture)));
                List<Line> had;
                if (!copies.TryGetValue(id, out had) || (Timed(l) > Timed(had))) copies[id] = l;
            }
            return copies;
        }

        static List<Line> Pick(List<List<Line>> lists)
        {
            // Some copies leave out parts, or cram lines together that nobody took the time to place
            if (lists.Any(l => Crammed(l) < 0.1)) lists = lists.Where(l => Crammed(l) < 0.1).ToList();
            Func<List<Line>, double> size = l => l.Sum(x => (double)Plain(x.Text.Replace('(', ' ').Replace(')', ' ')).Length);
            double full = lists.Max(size);
            var ranked = lists.Select(l => new { L = l, Off = (lists.Count == 1 ? 0 : lists.Where(o => o != l).Average(o => (Apart(l, o) + Apart(o, l)) / 2)) + (size(l) < full * 0.8 ? 1.5 * (1 - size(l) / full) : 0), Words = Timed(l) })
                .OrderBy(x => x.Off).ToList();
            // Word timing is worth having unless that copy clearly disagrees with the rest.
            var pick = ranked.FirstOrDefault(x => x.Words > 0.6 && x.Off < ranked[0].Off + 0.25) ?? ranked[0];
            Log.Write(string.Format(CultureInfo.InvariantCulture, "Lyrics: {0} different copies, chose one that differs from the others by {1:0.00} s", lists.Count, pick.Off));
            Agree(pick.L, lists);
            return pick.L;
        }

        static string Plain(string s) { return Regex.Replace(Regex.Replace(s, @"\([^)]*\)", "").ToLowerInvariant(), @"[^\p{L}\p{N}]", ""); }

        // Single copies are off by up to a second here and there. For every line, and every word in it,
        // take the middle of what all copies say, so one person's slip does not show.
        static void Agree(List<Line> pick, List<List<Line>> lists)
        {
            var others = lists.Where(l => l != pick).Select(l => l.Where(x => x.Text != "").ToLookup(x => Plain(x.Text))).ToList();
            var starts = new double[pick.Count]; var words = new List<KeyValuePair<double, string>>[pick.Count];
            int moved = 0;
            for (int i = 0; i < pick.Count; i++)
            {
                var a = pick[i]; string key = Plain(a.Text);
                starts[i] = a.T; words[i] = a.Words;
                if (key == "") continue;
                var same = others.Select(o => o[key].OrderBy(x => Math.Abs(x.T - a.T)).FirstOrDefault()).Where(x => x != null && Math.Abs(x.T - a.T) < 1.5).ToList();
                same.Add(a);
                if (same.Count < 3) continue;
                starts[i] = Middle(same.Select(x => x.T));
                if (Math.Abs(starts[i] - a.T) > 0.1) moved++;
                if (a.Words == null) continue;
                var timed = same.Where(x => x.Words != null && x.Words.Count == a.Words.Count).ToList();
                words[i] = a.Words.Select((w, n) => new KeyValuePair<double, string>(
                    starts[i] + (timed.Count < 3 ? w.Key - a.T : Middle(timed.Select(x => x.Words[n].Key - x.T))), w.Value)).ToList();
            }
            for (int i = 0; i < pick.Count; i++)
            {
                if (i > 0) starts[i] = Math.Max(starts[i], starts[i - 1] + 0.05);
                if (pick[i].End > 0) pick[i].End += starts[i] - pick[i].T;
                pick[i].T = starts[i]; pick[i].Words = words[i];
            }
            Log.Write("Lyrics: " + moved + " of " + pick.Count + " lines corrected by comparing copies");
        }
        static double Middle(IEnumerable<double> v) { var l = v.OrderBy(x => x).ToList(); int n = l.Count; return n % 2 == 1 ? l[n / 2] : (l[n / 2 - 1] + l[n / 2]) / 2; }

        // --lyrics-test: reports what would be chosen, without the words
        public static void Test(string title, string artist, double seconds)
        {
            try
            {
                List<string> plain; bool none, weak; var l = Find(new Track { Title = title, Artist = artist, Duration = seconds }, out plain, out none, out weak);
                Log.Write(title + ": " + (l == null ? "none" : l.Count + " lines, " + Timed(l).ToString("P0") + " timed by word" + (weak ? ", weak" : "") + ", starts " + string.Join(" ", l.Take(5).Select(x => x.T.ToString("0.0")))));
            }
            catch (Exception e) { Log.Write(title + ": " + e.Message); }
        }

        /// <summary>Seconds per letter for words that are not timed themselves: fast songs have less time from line to line.</summary>
        public static double Pace(List<Line> l)
        {
            var r = new List<double>();
            for (int i = 0; i + 1 < l.Count; i++)
            {
                var w = l[i].Text.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries); double room = l[i + 1].T - l[i].T;
                if (w.Length >= 3 && room > 0.3 && room < 8) r.Add(room / w.Sum(x => x.Length + 1.5));
            }
            if (r.Count < 6) return 0.078;
            return Math.Max(0.035, Math.Min(0.09, 1.1 * r.OrderBy(x => x).ElementAt(r.Count / 3))); // fitted to five songs with heard word times
        }

        static double Timed(List<Line> l) { return l.Count(x => x.Words != null) / (double)l.Count; }

        // The share of lines with far less time than it takes to sing them
        static double Crammed(List<Line> l)
        {
            int all = 0, bad = 0;
            for (int i = 0; i + 1 < l.Count; i++)
            {
                int n = Plain(l[i].Text).Length; if (n < 8) continue;
                all++; if (l[i + 1].T - l[i].T < n * 0.028) bad++;
            }
            return all == 0 ? 0 : bad / (double)all;
        }

        // Average distance from each line's start to the nearest one in another copy, at most 3 seconds each.
        static double Apart(List<Line> a, List<Line> b)
        {
            return a.Where(x => x.Text != "").Average(x => Math.Min(3, b.Min(y => Math.Abs(y.T - x.T))));
        }

        // For lines with the same words in both: how much later the first list has them, line by line
        static List<double> Later(List<Line> a, List<Line> b)
        {
            var by = b.Where(x => Plain(x.Text) != "").ToLookup(x => Plain(x.Text)); var res = new List<double>();
            foreach (var x in a)
            {
                var y = by[Plain(x.Text)].OrderBy(z => Math.Abs(z.T - x.T)).FirstOrDefault();
                if (y != null && Math.Abs(y.T - x.T) < 3) res.Add(x.T - y.T);
            }
            return res;
        }

        // The word times of a copy are often made separately and can all be late or early by the same amount:
        // put them where the same copy has its lines.
        static void Settle(List<Line> words, List<Line> rows)
        {
            if (rows == null) return;
            var d = Later(words, rows); if (d.Count < 5) return;
            double by = Middle(d); if (Math.Abs(by) < 0.12) return;
            foreach (var l in words)
            {
                l.T = Math.Max(0, l.T - by); if (l.End > 0) l.End -= by;
                if (l.Words != null) l.Words = l.Words.Select(w => new KeyValuePair<double, string>(Math.Max(0, w.Key - by), w.Value)).ToList();
            }
        }

        // How far the copies are from the chosen timing, in seconds. Above a quarter second nobody can tell which one is right.
        static double Doubt(List<Line> pick, IEnumerable<List<Line>> copies)
        {
            var r = copies.Select(c => Later(c, pick)).Where(d => d.Count >= 5).Select(d => Middle(d.Select(x => Math.Abs(x)))).ToList();
            return r.Count == 0 ? 0 : r.Average();
        }

        static List<Line> Best(object record)
        {
            if (Equals(Web.At(record, "hasWordSync"), true))
                try { var l = ParseWords(Web.At(record, "lyricsfile") as string); if (l != null) { Settle(l, Parse(Web.At(record, "syncedLyrics") as string)); return l; } }
                catch (Exception e) { Log.Write("Word timings could not be read: " + e.Message); }
            return Parse(Web.At(record, "syncedLyrics") as string);
        }

        static string Unquote(string s)
        {
            if (s.Length > 1 && s[0] == '"') return (string)new JavaScriptSerializer().DeserializeObject(s);
            if (s.Length > 1 && s[0] == '\'') return s.Substring(1, s.Length - 2).Replace("''", "'");
            return s;
        }

        // Reads the "lines" part of a Lyricsfile (lrclib.net/lyricsfile): each line has text, start_ms and words with their own start_ms.
        static List<Line> ParseWords(string yaml)
        {
            var res = new List<Line>(); bool inside = false; int level = -1;
            Line line = null; string wt = null; double ws = -1;
            Action word = () => { if (line != null && wt != null && ws >= 0) line.Words.Add(new KeyValuePair<double, string>(ws, wt)); wt = null; ws = -1; };
            foreach (var raw in (yaml ?? "").Split('\n'))
            {
                var m = Regex.Match(raw.TrimEnd('\r'), @"^( *)(- +)?(\w+):(?: +(.*))?$");
                if (!m.Success) continue;
                bool dash = m.Groups[2].Success; string key = m.Groups[3].Value, val = m.Groups[4].Value;
                int indent = m.Groups[1].Length + m.Groups[2].Length;
                if (indent == 0) { if (inside) break; inside = key == "lines"; continue; }
                if (!inside) continue;
                if (level < 0) level = indent;
                if (indent <= level)
                {
                    word();
                    if (dash) { line = new Line { T = -1, Text = "", Words = new List<KeyValuePair<double, string>>() }; res.Add(line); }
                    if (key == "text") line.Text = Unquote(val); else if (key == "start_ms") line.T = double.Parse(val, CultureInfo.InvariantCulture) / 1000;
                    else if (key == "end_ms") line.End = double.Parse(val, CultureInfo.InvariantCulture) / 1000;
                }
                else
                {
                    if (dash) word();
                    if (key == "text") wt = Unquote(val); else if (key == "start_ms") ws = double.Parse(val, CultureInfo.InvariantCulture) / 1000;
                }
            }
            word();
            foreach (var l in res)
            {
                // Pieces of one word are timed separately; join them so a word appears whole.
                var joined = new List<KeyValuePair<double, string>>(); int at = 0; bool fits = l.Words.Count > 0;
                foreach (var w in l.Words)
                {
                    string s = w.Value.Trim(); if (s == "") continue;
                    int i = l.Text.IndexOf(s, at, StringComparison.Ordinal);
                    if (i < 0) { fits = false; break; }
                    if (i == at && joined.Count > 0) joined[joined.Count - 1] = new KeyValuePair<double, string>(joined.Last().Key, joined.Last().Value + s);
                    else joined.Add(new KeyValuePair<double, string>(w.Key, s));
                    at = i + s.Length;
                }
                l.Words = fits && joined.Count > 0 ? joined : null;
            }
            res = res.Where(l => l.T >= 0).OrderBy(l => l.T).ToList();
            return res.Count == 0 ? null : res;
        }

        static List<Line> Parse(string lrc)
        {
            if (string.IsNullOrEmpty(lrc)) return null;
            var l = new List<Line>();
            foreach (var raw in lrc.Split('\n'))
            {
                var ms = Regex.Matches(raw, @"\[(\d+):(\d+(?:\.\d+)?)\]");
                if (ms.Count == 0) continue;
                string text = Regex.Replace(raw, @"\[[^\]]*\]|<\d+:[\d\.]+>", "").Trim().Trim('♪', ' ');
                foreach (Match m in ms)
                    l.Add(new Line { T = int.Parse(m.Groups[1].Value) * 60 + double.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture), Text = text });
            }
            return l.Count == 0 ? null : l.OrderBy(x => x.T).ToList();
        }

        class Word { public bool Back; public string S; public int Kind; public float Size; public GraphicsPath P; public float Start; }

        /// <summary>
        /// Long words are heavy and solid, little words small and thin, and one word is see-through with an outline.
        /// Rows are fitted to different widths so every line gets its own shape.
        /// </summary>
        public static LyricCard Draw(string text, double seconds, int seed, string lettering, List<KeyValuePair<double, string>> timed = null, double room = 60, double pace = 0.078)
        {
            var rnd = new Random(seed * 7919 + text.Length);
            var words = new List<Word>();
            bool tw0 = timed != null;
            if (timed == null) timed = text.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries).Select(w => new KeyValuePair<double, string>(-1, w)).ToList();
            // Words in brackets are backing vocals: they get a row of their own.
            bool inside = false; int main = Regex.Replace(text, @"\([^)]*\)?", "").Count(char.IsLetterOrDigit);
            foreach (var tw in timed)
            {
                string w = tw.Value.ToUpperInvariant();
                if (w.Contains("(")) inside = true;
                bool back = inside && main > 0;
                if (w.Contains(")")) inside = false;

                for (int i = 0; i < w.Length; i += 16) words.Add(new Word { S = w.Substring(i, Math.Min(16, w.Length - i)), Start = (float)tw.Key, Back = back });
            }
            if (words.Count == 0) return null;
            int longest = words.Max(w => w.S.Length);
            foreach (var w in words) w.Kind = w.Back ? 4 : w.S.Length <= 3 && longest > 3 ? 1 : 0;
            var big = words.Where(w => w.Kind == 0).ToList();
            if (big.Count > 1) big[rnd.Next(2) == 0 ? big.Count - 1 : rnd.Next(big.Count)].Kind = 2;
            if (big.Count > 4) big[rnd.Next(big.Count)].Kind = 3;

            // Rows of roughly equal letters, 1 to 4 of them
            var lead = words.Where(w => !w.Back).ToList(); var backing = words.Where(w => w.Back).ToList();
            int letters = lead.Sum(w => w.S.Length + 1), rowCount = Math.Max(1, Math.Min(4, (int)Math.Round(letters / 11.0)));
            var rows = new List<List<Word>> { new List<Word>() };
            int used = 0;
            foreach (var w in lead)
            {
                if (rows.Last().Count > 0 && rows.Count < rowCount && used + (w.S.Length + 1) / 2 > letters * rows.Count / (double)rowCount) rows.Add(new List<Word>());
                rows.Last().Add(w); used += w.S.Length + 1;
            }
            for (int i = 0, n = 99; i < backing.Count; i++)
            {
                n += backing[i].S.Length + 1;
                if (n > 30) { rows.Add(new List<Word>()); n = backing[i].S.Length + 1; }
                rows.Last().Add(backing[i]);
            }

            var set = Fonts.Set(lettering);
            using (var black = Fonts.Family(set[1]))
            using (var semi = Fonts.Family(set[2]))
            using (var light = Fonts.Family(set[3]))
            {
                float y = 0; var gaps = 22f;
                foreach (var row in rows)
                {
                    float x = 0, cap = 0, below = 0;
                    foreach (var w in row) // lay out at 100 px, then scale the row to its target width
                    {
                        w.Size = w.Kind == 1 ? 60 : w.Kind == 3 ? 92 : 100;
                        var f = w.Kind == 1 || w.Kind == 4 ? semi : w.Kind == 3 ? light : black;
                        w.P = new GraphicsPath(FillMode.Winding); // some fonts build letters from overlapping strokes; this keeps the crossings solid
                        var style = Fonts.Style(f);
                        w.P.AddString(w.S, f, (int)style, w.Size, PointF.Empty, StringFormat.GenericTypographic);
                        var b = w.P.GetBounds();
                        float baseline = w.Size * f.GetCellAscent(style) / f.GetEmHeight(style);
                        using (var m = new Matrix()) { m.Translate(x - b.X, -baseline); w.P.Transform(m); }
                        b = w.P.GetBounds();
                        x += b.Width + 26; cap = Math.Max(cap, -b.Top); below = Math.Max(below, b.Bottom); // real letter heights: fonts differ a lot
                    }
                    float width = x - 26, target = (W - 80) * (0.62f + 0.38f * (float)rnd.NextDouble());
                    float k = Math.Min(target / width, (row[0].Back ? 74f : 250f) / cap);
                    float left = (W - width * k) / 2 + ((float)rnd.NextDouble() - 0.5f) * Math.Max(0, W - 60 - width * k) * 0.45f;
                    y += cap * k;
                    using (var m = new Matrix(k, 0, 0, k, left, y)) foreach (var w in row) { w.P.Transform(m); w.Size *= k; }
                    y += below * k + gaps;
                }
                y -= gaps;
                float fit = Math.Min(1, (H - 60) / y);
                using (var m = new Matrix(fit, 0, 0, fit, W * (1 - fit) / 2, (H - y * fit) / 2)) foreach (var w in words) { w.P.Transform(m); w.Size *= fit; }
            }

            // Most backing vocals answer the main words or echo them, and appear when they are sung. Some run underneath instead:
            // one other word over and over, which the timings put after the main words although it is sung over them.
            Func<Word, string> bare = w => new string(w.S.Where(char.IsLetterOrDigit).ToArray());
            var sung = new HashSet<string>(lead.Select(bare)); int echoes = backing.Count(w => sung.Contains(bare(w)));
            bool under = tw0 ? backing.Count >= 3 && echoes == 0 && backing.Select(bare).Distinct().Count() == 1
                : backing.Count > 2 && echoes * 2 < backing.Count;
            var own = under ? lead : words; // the words that keep their own time

            float reveal;
            if (tw0)
            {
                // Every word must have appeared before the next line takes over
                float lastWord = lead.Max(w => w.Start), limit = (float)Math.Max(0.3, room - 0.35);
                // Only the words that would come too late are held back; the others keep their real time.
                if (lastWord > limit) foreach (var w in lead) w.Start = Math.Min(w.Start, limit);
                if (!under) foreach (var w in backing) w.Start = Math.Min(w.Start, limit);
                reveal = Math.Max(0.4f, own.Max(w => w.Start) + 0.2f);
            }
            else
            {
                // Only the line is timed: spread the words over the time it takes to sing, by their length.
                float total = own.Sum(w => w.S.Length + 1.5f), at = 0;
                reveal = (float)Math.Max(0.4, Math.Min(seconds * 0.9, total * pace));
                foreach (var w in own) { w.Start = at / total * reveal; at += w.S.Length + 1.5f; }
            }
            if (under) for (int i = 0; i < backing.Count; i++) backing[i].Start = reveal * 0.85f * i / backing.Count; // alongside the main words
            foreach (var w in words) w.Start = Math.Max(0, Math.Min(1, w.Start / reveal));

            var img = new Bitmap(W, H, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(img))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias; g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                foreach (var w in words)
                {
                    int a = w.Kind == 0 ? 255 : w.Kind == 1 ? 190 : w.Kind == 3 ? 225 : w.Kind == 4 ? 130 : 34;
                    using (var br = new SolidBrush(Color.FromArgb(a, 255, 255, 255))) g.FillPath(br, w.P);
                    if (w.Kind == 2) using (var pen = new Pen(Color.FromArgb(235, 255, 255, 255), Math.Max(2.5f, w.Size * 0.016f)) { LineJoin = LineJoin.Round }) g.DrawPath(pen, w.P);
                }
            }
            Stamp(img, words);
            foreach (var w in words) w.P.Dispose();
            return new LyricCard { Image = img, Reveal = reveal };
        }

        static unsafe void Stamp(Bitmap img, List<Word> words)
        {
            var d = img.LockBits(new Rectangle(0, 0, W, H), ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
            foreach (var w in words)
            {
                var b = Rectangle.Intersect(Rectangle.Inflate(Rectangle.Round(w.P.GetBounds()), 6, 6), new Rectangle(0, 0, W, H));
                byte s = (byte)(w.Start * 255);
                for (int y = b.Top; y < b.Bottom; y++)
                {
                    byte* p = (byte*)d.Scan0 + y * d.Stride + b.Left * 4;
                    for (int x = b.Left; x < b.Right; x++, p += 4) p[2] = s;
                }
            }
            img.UnlockBits(d);
        }
    }
}
