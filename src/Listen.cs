using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Management;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace Resonance
{
    [ComImport, Guid("94ea2b94-e9cc-49e0-c0ff-ee64ca8f5b90"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAgileObject { }

    [ComImport, Guid("72A22D78-CDE4-431D-B8CC-843A71199B6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IActivateOperation { void GetActivateResult(out int hr, [MarshalAs(UnmanagedType.IUnknown)] out object o); }

    [ComImport, Guid("41D949AB-9862-444A-80F6-C261334DA5EB"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IActivateHandler { void ActivateCompleted(IActivateOperation op); }

    /// <summary>The sound of one program (and the programs it started), as 16 kHz mono. Nothing else on the PC is heard.</summary>
    class ProgramSound : IDisposable
    {
        [DllImport("Mmdevapi.dll", ExactSpelling = true, PreserveSig = false)]
        static extern void ActivateAudioInterfaceAsync([MarshalAs(UnmanagedType.LPWStr)] string path, [In, MarshalAs(UnmanagedType.LPStruct)] Guid iid, IntPtr args, IActivateHandler done, out IActivateOperation op);

        class Handler : IActivateHandler, IAgileObject
        {
            public readonly ManualResetEvent Done = new ManualResetEvent(false);
            public void ActivateCompleted(IActivateOperation op) { Done.Set(); }
        }

        public const int Rate = 16000;
        readonly IAudioClient client; readonly IAudioCaptureClient cap;

        public ProgramSound(int pid)
        {
            IntPtr mem = Marshal.AllocHGlobal(64);
            try
            {
                for (int i = 0; i < 64; i += 4) Marshal.WriteInt32(mem, i, 0);
                IntPtr blob = mem + 32;
                Marshal.WriteInt32(blob, 0, 1); Marshal.WriteInt32(blob, 4, pid); // process loopback, with everything it started
                Marshal.WriteInt16(mem, 0, 65); Marshal.WriteInt32(mem, 8, 12); Marshal.WriteIntPtr(mem, 16, blob);
                var h = new Handler(); IActivateOperation op;
                ActivateAudioInterfaceAsync("VAD\\Process_Loopback", typeof(IAudioClient).GUID, mem, h, out op);
                if (!h.Done.WaitOne(5000)) throw new TimeoutException("Windows did not open the player's sound");
                int hr; object o; op.GetActivateResult(out hr, out o);
                Marshal.ThrowExceptionForHR(hr);
                client = (IAudioClient)o;

                for (int i = 0; i < 20; i += 4) Marshal.WriteInt32(mem, i, 0);
                Marshal.WriteInt16(mem, 0, 1); Marshal.WriteInt16(mem, 2, 1); Marshal.WriteInt32(mem, 4, Rate);
                Marshal.WriteInt32(mem, 8, Rate * 2); Marshal.WriteInt16(mem, 12, 2); Marshal.WriteInt16(mem, 14, 16);
                client.Initialize(0, 0x20000 | 0x80000000 | 0x08000000, 5000000, 0, mem, IntPtr.Zero);
                Guid g = typeof(IAudioCaptureClient).GUID;
                client.GetService(ref g, out o);
                cap = (IAudioCaptureClient)o;
                client.Start();
            }
            finally { Marshal.FreeHGlobal(mem); }
        }

        /// <summary>The next piece of sound, or null when there is none yet.</summary>
        public short[] Read()
        {
            uint n; cap.GetNextPacketSize(out n);
            if (n == 0) return null;
            IntPtr p; uint frames, flags; ulong a, b;
            cap.GetBuffer(out p, out frames, out flags, out a, out b);
            var s = new short[frames];
            if ((flags & 2) == 0) Marshal.Copy(p, s, 0, (int)frames);
            cap.ReleaseBuffer(frames);
            return s;
        }

        public void Dispose()
        {
            try { client.Stop(); } catch { }
            Marshal.ReleaseComObject(cap); Marshal.ReleaseComObject(client);
        }

        /// <summary>The Spotify program that started the others, or 0.</summary>
        public static int Spotify()
        {
            var parents = new Dictionary<int, int>();
            using (var q = new ManagementObjectSearcher("SELECT ProcessId, ParentProcessId FROM Win32_Process WHERE Name = 'Spotify.exe'"))
            using (var all = q.Get())
                foreach (ManagementBaseObject o in all) using (o) parents[Convert.ToInt32(o["ProcessId"])] = Convert.ToInt32(o["ParentProcessId"]);
            return parents.Where(p => !parents.ContainsKey(p.Value)).Select(p => p.Key).FirstOrDefault();
        }
    }

    /// <summary>One song's sound, kept by its place in the song, so pausing and jumping do no harm.</summary>
    class Take
    {
        const int R = ProgramSound.Rate, Cell = R / 10, Longest = 12 * 60;
        public Track Song; public double Reported; // the length the player gives, short by any crossfade
        public short[] Pcm = new short[R * 60]; readonly bool[] have = new bool[Longest * 10];
        long at = -1; readonly List<int> offs = new List<int>();
        public double TailUntil;

        public double Length { get { return Math.Min(Longest, Song.Exact ? Song.Duration : Reported); } }
        public double At { get { return at / (double)R; } }
        public bool Resumed;
        bool begun, odd; int began, oddAt;
        /// <summary>To be called when this song starts playing, or plays again.</summary>
        public void Begin() { begun = odd = false; at = -1; }

        /// <summary>
        /// Adds sound at the place the player gives. Around a song change the player gives the length and place of one song
        /// with the title of the other for a moment; then the sound simply continues where it was.
        /// </summary>
        public bool Follow(short[] s, double position, double length, int ms)
        {
            if (!begun) { begun = true; began = ms; }
            if (ms - began < 800 || length <= 0) return false;
            if (Reported <= 0) Reported = length;
            if (Math.Abs(length - Reported) < 0.5) { odd = false; return Add(s, position); }
            if (!odd) { odd = true; oddAt = ms; }
            if (ms - oddAt > 2500) { odd = false; Reported = length; Break(); return Add(s, position); }
            Add(s, -1);
            return false;
        }
        /// <summary>The sound was interrupted: take the place from the player again.</summary>
        public void Break() { at = -1; }

        /// <summary>Returns true when a fully heard song has started over.</summary>
        public bool Add(short[] s, double position)
        {
            if (position >= 0)
            {
                long want = (long)(position * R) - s.Length;
                if (at < 0 || Math.Abs(want - at) > R / 2)
                {
                    if (at >= 0 && want < at - 30 * R && Enough) return true;
                    at = Math.Max(0, want);
                }
                else offs.Add((int)(want - at));
            }
            if (at < 0 || at + s.Length > (long)Longest * R) return false;
            while (at + s.Length > Pcm.Length) Array.Resize(ref Pcm, Pcm.Length + R * 60);
            Array.Copy(s, 0, Pcm, at, s.Length);
            for (long c = at / Cell; c <= (at + s.Length - 1) / Cell && c < have.Length; c++) have[c] = true;
            at += s.Length;
            return false;
        }

        // Up to where the crossfade begins at least; the rest is a bonus
        public bool Enough
        {
            get
            {
                int n = (int)(Math.Min(Reported, Longest) * 10);
                return n >= 300 && have.Take(n).Count(x => x) >= n * 0.94;
            }
        }
        public bool Full { get { int n = (int)(Math.Min(Reported, Longest) * 10); return n >= 300 && have.Take(n).Count(x => x) >= n * 0.99; } }
        /// <summary>How far the player's own position was from the place given to the sound, in seconds.</summary>
        public double Off { get { if (offs.Count == 0) return 0; var o = offs.OrderBy(x => x).ToList(); return o[o.Count / 2] / (double)R; } }

        public static void Header(BinaryWriter w, int n)
        {
            w.Write(Encoding.ASCII.GetBytes("RIFF")); w.Write(36 + n * 2); w.Write(Encoding.ASCII.GetBytes("WAVEfmt ")); w.Write(16);
            w.Write((short)1); w.Write((short)1); w.Write(R); w.Write(R * 2); w.Write((short)2); w.Write((short)16);
            w.Write(Encoding.ASCII.GetBytes("data")); w.Write(n * 2);
        }

        /// <summary>Writes the song at an even loudness. False when it was silent.</summary>
        public bool Write(string path)
        {
            int n = (int)Math.Min(Pcm.Length, Length * R), top = 0;
            for (int i = 0; i < n; i++) top = Math.Max(top, Math.Abs((int)Pcm[i]));
            if (top < 60) return false;
            double k = 29000.0 / top;
            using (var w = new BinaryWriter(File.Create(path)))
            {
                Header(w, n);
                for (int i = 0; i < n; i++) w.Write((short)(Pcm[i] * k));
            }
            return true;
        }
    }

    /// <summary>Whether a game is open, also when it is not in front. Windows keeps its own list of the games on this PC.</summary>
    static class Games
    {
        [DllImport("shell32.dll")] static extern int SHQueryUserNotificationState(out int state);
        static HashSet<string> names; static int readAt;

        static HashSet<string> Names()
        {
            if (names != null && Environment.TickCount - readAt < 60000) return names;
            var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using (var all = Registry.CurrentUser.OpenSubKey(@"System\GameConfigStore\Children"))
                if (all != null) foreach (var n in all.GetSubKeyNames()) using (var k = all.OpenSubKey(n))
                {
                    var path = k == null ? null : k.GetValue("MatchedExeFullPath") as string;
                    if (!string.IsNullOrEmpty(path)) found.Add(Path.GetFileNameWithoutExtension(path));
                }
            found.Remove("Resonance"); // Windows takes this program for a game too
            readAt = Environment.TickCount;
            return names = found;
        }

        public static bool Open
        {
            get
            {
                int state; if (SHQueryUserNotificationState(out state) == 0 && state == 3) return true; // something has the whole screen to itself
                bool open = false;
                foreach (var p in Process.GetProcesses()) using (p)
                    try { if (!open && Names().Contains(p.ProcessName) && p.MainWindowHandle != IntPtr.Zero) open = true; } catch { }
                return open;
            }
        }
    }

    /// <summary>
    /// For songs without timed lyrics, or with weak timing: hears the song once, works out when every word is sung with a speech model on this PC,
    /// and keeps the result in the lyrics folder. The sound is deleted afterwards and never leaves the PC.
    /// </summary>
    class Listener
    {
        static readonly string Speech = Path.Combine(Settings.Dir, "speech"), Exe = Path.Combine(Speech, @"program\Release\whisper-cli.exe"),
            Model = Path.Combine(Speech, "ggml-large-v3-turbo-q5_0.bin"), Work = Path.Combine(Speech, "work"), Waiting = Path.Combine(Speech, "waiting");
        const int Most = 30; // songs that wait for a game to end, about 8 MB each
        public static bool Installed { get { return File.Exists(Exe) && File.Exists(Model); } }

        readonly NowPlaying np; readonly Settings cfg; readonly Lyrics lyrics;
        volatile bool stop; volatile Process running;
        readonly Queue<Action> jobs = new Queue<Action>();
        readonly List<Take> partly = new List<Take>(); // the last few songs heard only in part, to be completed when they play again
        readonly HashSet<string> tried = new HashSet<string>(); // used on the hearing thread only

        public Listener(NowPlaying n, Settings c, Lyrics l) { np = n; cfg = c; lyrics = l; }
        public void Start()
        {
            if (!Installed) return;
            Clean(Work); Clean(Waiting);
            var t = new Thread(Hear) { IsBackground = true, Name = "listener" }; t.SetApartmentState(ApartmentState.MTA); t.Start();
            new Thread(Jobs) { IsBackground = true, Name = "lyric timing", Priority = ThreadPriority.BelowNormal }.Start();
            new Thread(Watch) { IsBackground = true, Name = "games" }.Start();
        }
        public void Stop() { stop = true; var p = running; try { if (p != null && !p.HasExited) { p.Kill(); p.WaitForExit(2000); } } catch { } Clean(Work); Clean(Waiting); }
        static void Clean(string folder) { try { if (Directory.Exists(folder)) foreach (var f in Directory.GetFiles(folder)) File.Delete(f); } catch { } }

        // Timing a song takes a third of the processor for a while, so it waits until no game has been open for half a minute.
        const int Rest = 30000;
        volatile bool cut; // the song being timed was stopped for a game
        int gameAt; bool gamed;
        bool Gaming() { if (Games.Open) { gameAt = Environment.TickCount; gamed = true; } return gamed && Environment.TickCount - gameAt < Rest; }

        void Jobs()
        {
            bool told = false;
            while (!stop)
            {
                Action a = null; lock (jobs) if (jobs.Count > 0) a = jobs.Peek();
                if (a == null) { Thread.Sleep(300); continue; }
                if (Gaming()) { if (!told) Log.Write("Listening: a game is open, songs are timed after it"); told = true; Thread.Sleep(2000); continue; }
                if (told) Log.Write("Listening: no game is open any more, " + jobs.Count + " to time"); told = false;
                cut = false;
                try { a(); } catch (Exception e) { if (!stop && !cut) Log.Write("Listening: " + e.Message); }
                if (cut) continue; // it stays first in line
                lock (jobs) jobs.Dequeue();
            }
        }

        void Watch()
        {
            while (!stop)
            {
                Thread.Sleep(2000);
                var p = running; if (p == null || cut || !Games.Open) continue;
                try { cut = true; p.Kill(); } catch { cut = false; } // it had just finished
            }
        }

        void Hear()
        {
            ProgramSound sound = null; Take now = null; var tails = new List<Take>(); int retry = Environment.TickCount, seen = retry, look = retry;
            while (!stop)
            {
                Thread.Sleep(10);
                var t = np.Playing; List<string> plain;
                if (t != null) seen = Environment.TickCount;
                bool gone = Environment.TickCount - seen > 3000; // Windows sometimes says for a moment that nothing is playing
                if (now != null && t != null && t.Key != now.Song.Key)
                {
                    // With a crossfade the end of the last song is still heard under the start of this one
                    double more = now.Length - now.At;
                    if (more > 1 && more < 14 && now.At > now.Reported - 3) { now.TailUntil = now.Length; tails.Add(now); } else Finish(now);
                    now = null;
                }
                bool want = cfg.Listen && !cfg.Off && cfg.LyricsOn >= 0 && t != null && t.FromSpotify && !tried.Contains(t.Key)
                    && !(lyrics.Settled == t.Key && !lyrics.Lacks(t.Key, out plain)); // until it is known, listen just in case
                if (t == null) { if (gone && now != null) now.Break(); }
                else if (!want) now = null;
                else
                {
                    if (now == null)
                    {
                        now = partly.FirstOrDefault(p => p.Song.Key == t.Key) ?? new Take();
                        now.Resumed = partly.Remove(now); now.Begin();
                    }
                    now.Song = t;
                }
                if (now != null && now.Resumed && Environment.TickCount - look > 1000) { look = Environment.TickCount; if (now.Full) { Finish(now); now = null; } }
                if ((now == null || gone) && tails.Count == 0) { if (sound != null) { sound.Dispose(); sound = null; } continue; }
                try
                {
                    if (sound == null)
                    {
                        if (Environment.TickCount - retry < 0) continue;
                        retry = Environment.TickCount + 5000;
                        int pid = ProgramSound.Spotify(); if (pid == 0) continue;
                        sound = new ProgramSound(pid);
                    }
                    for (short[] s; (s = sound.Read()) != null; )
                    {
                        foreach (var x in tails.ToArray()) { x.Add(s, -1); if (x.At >= x.TailUntil) { tails.Remove(x); Finish(x); } }
                        if (now == null || gone) continue;
                        if (!np.Running) now.Break();
                        else if (now.Follow(s, np.Position, np.Length, Environment.TickCount)) { Finish(now); now = null; }
                    }
                }
                catch (Exception e)
                {
                    Log.Write("Listening: " + e.Message); retry = Environment.TickCount + 5000;
                    if (sound != null) { sound.Dispose(); sound = null; }
                    foreach (var x in tails) Finish(x); tails.Clear();
                }
            }
            if (sound != null) sound.Dispose();
        }

        void Finish(Take k)
        {
            string key = k.Song.Key; List<string> plain;
            if (tried.Contains(key) || !lyrics.Lacks(key, out plain)) return; // has lyrics, or was skipped before that was known
            if (!k.Enough)
            {
                Log.Write("Listening: only part of the song was heard, the rest is still needed");
                k.Break(); partly.Add(k); if (partly.Count > 3) partly.RemoveAt(0);
                return;
            }
            lock (jobs) if (jobs.Count >= Most) { Log.Write("Listening: enough songs are waiting, this one is for another time"); return; }
            tried.Add(key);
            // Kept on disk, not in memory: with a game open it may have to wait for hours
            Directory.CreateDirectory(Waiting);
            string kept = Path.Combine(Waiting, Guid.NewGuid().ToString("N") + ".wav");
            if (!k.Write(kept)) { Log.Write("Listening: the player was silent"); return; }
            k.Pcm = null;
            var guide = lyrics.Guide(key);
            lock (jobs) jobs.Enqueue(() =>
            {
                Directory.CreateDirectory(Work);
                string wav = Path.Combine(Work, "song.wav");
                try
                {
                    File.Copy(kept, wav, true);
                    string keep = Path.Combine(Speech, "keep.txt"); // only when the user asked for it: keeps the sound of one song, to work on its timing
                    if (File.Exists(keep) && File.ReadAllText(keep).Trim() == k.Song.Title) { File.Copy(wav, Path.Combine(Speech, "kept.wav"), true); File.Delete(keep); }
                    int began = Environment.TickCount;
                    var heard = Transcribe(wav, p => running = p);
                    if (stop) return;
                    int first = heard.Count; heard = Refill(wav, heard, p => running = p);
                    if (stop) return;
                    if (heard.Count > first) Log.Write("Listening: " + (heard.Count - first) + " more words found by listening again to parts that were missed");
                    double match = 0, guessed = 0;
                    List<double> places = null; var order = plain != null ? Reorder(plain, heard, guide, out places) : null;
                    if (order != null)
                    {
                        Log.Write("Listening: this recording has its parts in another order than the site, " + order.Count + " lines instead of " + plain.Count);
                        plain = order; guide = null; // the site's times are of no use then
                    }
                    var lines = plain != null ? Align(plain, heard, k.Length, out match, out guessed, guide != null ? 0.2 : 0.4) : Written(heard);
                    if (order != null && lines != null)
                    {
                        Place(lines, places); guessed = 0;
                        try { int more = Lend(lines, heard, Lyrics.Versions(k.Song)); if (more > 0) Log.Write("Listening: " + more + " lines that were missing taken from copies for other versions of the song"); }
                        catch (Exception e) { Log.Write("Listening: other versions could not be looked up, " + e.Message); }
                    }
                    Log.Write(string.Format(CultureInfo.InvariantCulture, "Listening: {0} words heard in {1:0} s of work, {2}", heard.Count, (Environment.TickCount - began) / 1000.0,
                        lines == null ? "not clear enough to use" + (plain != null ? " (" + match.ToString("P0") + " matched)" : "") : lines.Count + " lines timed" + (plain != null ? ", " + match.ToString("P0") + " of the words matched" : " from hearing alone")));
                    if (lines != null) foreach (var l in lines) Shift(l, k.Off);
                    if (lines != null && guide != null)
                    {
                        double by; int clear, agree; bool good = Against(guide, lines, k.Length, out by, out clear, out agree);
                        // Heard this well, it is the site that is wrong, not the listening
                        bool alone = !good && Trusted(match, clear, lines.Count);
                        Log.Write(string.Format(CultureInfo.InvariantCulture, "Listening: {0} of {1} lines heard clearly, {2} of them agree that the site is {3:0.00} s {4}{5}", clear, lines.Count, agree, Math.Abs(by), by < 0 ? "late" : "early", good ? "" : alone ? "; the site is wrong for this song, only what was heard is used" : "; not enough, the site's timing is kept"));
                        if (good) guessed = 0; else if (!alone) lines = null;
                    }
                    if (lines == null) { Lyrics.Unclear(k.Song); return; }
                    if (guessed > 8) Log.Write(string.Format(CultureInfo.InvariantCulture, "Listening: {0:0} s in a row had to be guessed, will try again another time", guessed));
                    if (!Lyrics.Save(k.Song, lines, match, guessed > 8)) Log.Write("Listening: the earlier timing was better and is kept");
                    lyrics.Look(key);
                }
                finally { running = null; Clean(Work); if (!cut) try { File.Delete(kept); } catch { } }
            });
        }
        /// <summary>
        /// Puts the lines that were heard clearly together with the site's times. The clear ones show how far the site is off;
        /// the others, and any matched to the wrong repeat, get the site's time moved by that much. False when too few agree.
        /// </summary>
        public static bool Against(List<Line> guide, List<Line> lines, double length, out double by, out int clear, out int agree)
        {
            by = 0; clear = agree = 0;
            if (guide.Count != lines.Count) return false;
            var sure = Enumerable.Range(0, lines.Count).Where(i => lines[i].Heard >= 0.6).ToList(); clear = sure.Count;
            if (clear < 5) return false;
            var off = lines.Select((l, i) => l.T - guide[i].T).ToList();
            double mid = 0; int most = -1;
            foreach (int i in sure) { int n = sure.Count(j => Math.Abs(off[j] - off[i]) < 0.5); if (n > most) { most = n; mid = off[i]; } } // the shift most lines share
            mid = sure.Select(i => off[i]).Where(o => Math.Abs(o - mid) < 0.5).OrderBy(o => o).ElementAt(most / 2);
            agree = most; by = mid;
            if (Math.Abs(mid) > 4 || agree < 5 || agree < clear * 0.5) return false;
            // How fast this song is sung, from the lines that were heard
            var paces = sure.Where(i => lines[i].Words.Count >= 3 && Math.Abs(off[i] - mid) < 1.2).Select(i => { var w = lines[i].Words; return (w.Last().Key - w[0].Key) / w.Take(w.Count - 1).Sum(x => x.Value.Length + 1.5); }).OrderBy(x => x).ToList();
            double usual = paces.Count >= 5 ? Math.Max(0.035, Math.Min(0.1, paces[paces.Count / 2])) : Lyrics.Pace(guide);
            for (int i = 0; i < lines.Count; i++)
            {
                if (lines[i].Heard >= 0.6 && Math.Abs(off[i] - mid) < 1.2) continue;
                double at = Math.Max(0, guide[i].T + mid), next = i + 1 < lines.Count ? guide[i + 1].T + mid : length;
                if (guide[i].Words != null && guide[i].Words.Count > 0) lines[i].Words = guide[i].Words.Select(w => new KeyValuePair<double, string>(Math.Max(0, w.Key + mid), w.Value)).ToList();
                else
                {
                    // Nothing better is known about the words than their length
                    double all = lines[i].Words.Sum(w => w.Value.Length + 1.5), pace = Math.Min(usual, Math.Max(0.4, next - at) * 0.9 / all), done = 0;
                    lines[i].Words = lines[i].Words.Select(w => { double x = at + done * pace; done += w.Value.Length + 1.5; return new KeyValuePair<double, string>(x, w.Value); }).ToList();
                }
                lines[i].T = at; lines[i].End = lines[i].Words.Last().Key + 0.5;
            }
            for (int i = 1; i < lines.Count; i++) if (lines[i].T < lines[i - 1].T + 0.05) Shift(lines[i], lines[i - 1].T + 0.05 - lines[i].T);
            return true;
        }

        public static bool Trusted(double match, int clear, int lines) { return match >= 0.65 && clear >= lines * 0.6; }

        static void Shift(Line l, double by)
        {
            l.T = Math.Max(0, l.T + by); if (l.End > 0) l.End += by;
            if (l.Words != null) l.Words = l.Words.Select(w => new KeyValuePair<double, string>(Math.Max(0, w.Key + by), w.Value)).ToList();
        }

        public class Heard { public string S; public double T, End, Sure; public int Part; }

        public static List<Heard> Transcribe(string wav, Action<Process> began, string more = "")
        {
            string to = Path.Combine(Path.GetDirectoryName(wav), Path.GetFileNameWithoutExtension(wav));
            var i = new ProcessStartInfo(Exe, string.Format("-m \"{0}\" -f \"{1}\" -of \"{2}\" -ojf -l auto -t {3} -mc 0 -nfa -dtw large.v3.turbo -np " + more, Model, wav, to, Math.Max(2, Math.Min(6, Environment.ProcessorCount / 2))))
            { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true };
            using (var p = Process.Start(i))
            {
                if (began != null) began(p);
                try { p.PriorityClass = ProcessPriorityClass.BelowNormal; } catch { }
                var err = new StringBuilder();
                p.ErrorDataReceived += (o, e) => { if (e.Data != null) err.AppendLine(e.Data); }; p.OutputDataReceived += (o, e) => { };
                p.BeginErrorReadLine(); p.BeginOutputReadLine();
                p.WaitForExit();
                if (p.ExitCode != 0) { var s = err.ToString().Trim(); throw new Exception("the speech program stopped (" + p.ExitCode + ") " + s.Substring(Math.Max(0, s.Length - 300))); }
            }
            return Read(File.ReadAllText(to + ".json", Encoding.UTF8));
        }

        // The model sometimes skips half a minute of singing. Stretches where it heard nothing are cut out and tried on their own.
        public static List<Heard> Refill(string wav, List<Heard> heard, Action<Process> began)
        {
            const int R = ProgramSound.Rate;
            var b = File.ReadAllBytes(wav); int at = 12;
            while (at + 8 < b.Length && Encoding.ASCII.GetString(b, at, 4) != "data") at += 8 + BitConverter.ToInt32(b, at + 4);
            at += 8; int n = (b.Length - at) / 2; if (n < R) return heard;
            Func<double, double, double> loud = (x, y) => { double s = 0; int c = 0; for (int i = (int)(x * R); i < (int)(y * R) && i < n; i += 7) { double v = BitConverter.ToInt16(b, at + i * 2); s += v * v; c++; } return c == 0 ? 0 : Math.Sqrt(s / c); };
            double total = n / (double)R, usual = loud(0, total);
            var marks = new[] { -0.4 }.Concat(heard.Select(h => h.T)).Concat(new[] { total }).ToList();
            var gaps = Enumerable.Range(1, marks.Count - 1).Select(i => new { From = marks[i - 1] + 0.4, To = marks[i] - 0.1 })
                .Where(g => g.To - g.From > 7 && loud(g.From, g.To) > usual * 0.3).OrderByDescending(g => g.To - g.From).Take(5).ToList();
            var res = new List<Heard>(heard); int part = 100000;
            string cut = Path.Combine(Path.GetDirectoryName(wav), "part.wav");
            foreach (var g in gaps)
            {
                int from = (int)(Math.Max(0, g.From - 0.5) * R), len = (int)(Math.Min(total, g.To + 0.5) * R) - from;
                using (var w = new BinaryWriter(File.Create(cut))) { Take.Header(w, len); w.Write(b, at + from * 2, len * 2); }
                part += 10000;
                foreach (var h in Transcribe(cut, began, "-nth 0.95 -lpt -3"))
                {
                    h.T += from / (double)R; h.End += from / (double)R; h.Part += part;
                    if (h.T > g.From - 0.1 && h.T < g.To && h.Sure > 0.3) res.Add(h);
                }
            }
            return res.OrderBy(h => h.T).ToList();
        }

        static double Num(object o) { return Convert.ToDouble(o, CultureInfo.InvariantCulture); }

        // Joins the model's word pieces into words
        static List<Heard> Read(string json)
        {
            var res = new List<Heard>(); int part = 0;
            var root = new JavaScriptSerializer { MaxJsonLength = 100000000, RecursionLimit = 100 }.DeserializeObject(json);
            foreach (var seg in (object[])Web.At(root, "transcription"))
            {
                part++;
                Heard w = null; int pieces = 0; var mine = new List<Heard>();
                foreach (var tok in (object[])Web.At(seg, "tokens"))
                {
                    string s = Web.At(tok, "text") as string;
                    if (string.IsNullOrEmpty(s) || s.StartsWith("[_")) continue;
                    var span = Web.At(tok, "offsets"); double from = Num(Web.At(span, "from")) / 1000, end = Num(Web.At(span, "to")) / 1000, p = Num(Web.At(tok, "p"));
                    object d = Web.At(tok, "t_dtw"); double at = d != null && Num(d) >= 0 ? Math.Max(0, Num(d) / 100 - 0.25) : from; // these run a quarter second late, measured with a known voice
                    if (w == null || s[0] == ' ') { w = new Heard { S = "", T = at, Part = part }; pieces = 0; mine.Add(w); }
                    w.S += s.Trim(); w.End = Math.Max(end, at); w.Sure = (w.Sure * pieces + p) / (pieces + 1); pieces++;
                }
                // Letters that span several pieces come out broken; the whole sentence is still right
                string text = (Web.At(seg, "text") as string ?? "").Trim();
                if (mine.Count > 0 && mine.Any(x => x.S.IndexOf('\uFFFD') >= 0))
                {
                    var parts = text.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries); double a = mine[0].T, b = mine.Last().End, sure = mine.Average(x => x.Sure);
                    mine = parts.Select((x, n) => new Heard { S = x, T = a + (b - a) * n / parts.Length, End = a + (b - a) * (n + 1) / parts.Length, Sure = sure, Part = part }).ToList();
                }
                res.AddRange(mine.Where(x => x.S.Any(char.IsLetterOrDigit) && !Regex.IsMatch(text, @"^[\[\(\*♪].*[\]\)\*♪]$")));
            }
            for (int i = 1; i < res.Count; i++) if (res[i].T < res[i - 1].T) res[i].T = res[i - 1].T;
            return res;
        }

        static string Bare(string s) { return new string(s.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray()); }

        static double Alike(string a, string b)
        {
            if (a == b) return a.Length > 0 ? 1 : 0;
            int m = a.Length, n = b.Length; if (m == 0 || n == 0) return 0;
            var row = Enumerable.Range(0, n + 1).ToArray();
            for (int i = 1; i <= m; i++)
            {
                int diag = row[0]; row[0] = i;
                for (int j = 1; j <= n; j++) { int up = row[j]; row[j] = Math.Min(Math.Min(up, row[j - 1]) + 1, diag + (a[i - 1] == b[j - 1] ? 0 : 1)); diag = up; }
            }
            return 1 - row[n] / (double)Math.Max(m, n);
        }

        /// <summary>Gives known words the times at which they were heard. Null when too few of them were recognised.</summary>
        public static List<Line> Align(List<string> text, List<Heard> heard, double length, out double matched, out double guessed, double least = 0.4)
        {
            guessed = 0;
            var words = new List<string>(); var line = new List<int>();
            for (int i = 0; i < text.Count; i++) foreach (var w in text[i].Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries)) { words.Add(w); line.Add(i); }
            var a = words.Select(Bare).ToArray(); var b = heard.Select(h => Bare(h.S)).ToArray();
            int m = a.Length, n = b.Length; matched = 0;
            if (m == 0 || n == 0) return null;

            // The best way to lay the two rows of words side by side
            var best = new float[m + 1, n + 1]; var step = new byte[m + 1, n + 1];
            for (int i = 1; i <= m; i++) { best[i, 0] = best[i - 1, 0] - 0.4f; step[i, 0] = 1; }
            for (int j = 1; j <= n; j++) { best[0, j] = best[0, j - 1] - 0.4f; step[0, j] = 2; }
            for (int i = 1; i <= m; i++)
                for (int j = 1; j <= n; j++)
                {
                    double like = Alike(a[i - 1], b[j - 1]);
                    float s0 = best[i - 1, j - 1] + (like >= 0.6 ? (float)(like * 2 - 0.4) : -0.7f), s1 = best[i - 1, j] - 0.4f, s2 = best[i, j - 1] - 0.4f;
                    if (s0 >= s1 && s0 >= s2) { best[i, j] = s0; step[i, j] = 0; } else if (s1 >= s2) { best[i, j] = s1; step[i, j] = 1; } else { best[i, j] = s2; step[i, j] = 2; }
                }
            var t = Enumerable.Repeat(-1.0, m).ToArray();
            for (int i = m, j = n; i > 0 || j > 0; )
            {
                if (step[i, j] == 0) { i--; j--; if (Alike(a[i], b[j]) >= 0.6) t[i] = heard[j].T; }
                else if (step[i, j] == 1) i--; else j--;
            }
            Func<int, double> size = i => Math.Max(1, a[i].Length) + 1.5;
            // Repeated lines can be matched to the wrong repeat, which leaves far too little time for the words between.
            // Then the smaller group of matches beside that squeeze is the wrong one.
            for (bool again = true; again; )
            {
                again = false;
                var on = Enumerable.Range(0, m).Where(i => t[i] >= 0).ToList();
                for (int q = 1; q < on.Count; q++)
                {
                    int i = on[q - 1], j = on[q]; double need = 0; for (int k = i; k < j; k++) need += size(k);
                    if (j - i < 6 || (t[j] - t[i]) / need > 0.042) continue;
                    int lo = q - 1, hi = q; while (lo > 0 && on[lo] - on[lo - 1] <= 4) lo--; while (hi + 1 < on.Count && on[hi + 1] - on[hi] <= 4) hi++;
                    if (q - lo <= hi - q + 1) for (int k = lo; k < q; k++) t[on[k]] = -1; else for (int k = q; k <= hi; k++) t[on[k]] = -1;
                    again = true; break;
                }
            }
            // A word far away from the rest of its line was matched to something else; nobody rests that long inside a line
            for (int i = 0; i < m; )
            {
                int e = i; while (e < m && line[e] == line[i]) e++;
                var on = Enumerable.Range(i, e - i).Where(k => t[k] >= 0).ToList();
                for (int q = 1; q < on.Count; q++)
                    if (t[on[q]] - t[on[q - 1]] > 7) { if (q <= on.Count - q) foreach (int k in on.Take(q)) t[k] = -1; else foreach (int k in on.Skip(q)) t[k] = -1; break; }
                i = e;
            }
            matched = t.Count(x => x >= 0) / (double)m;
            if (matched < least) return null;
            var known = t.Select(x => x >= 0).ToArray();

            // Words that were not recognised go between their neighbours, at a singing pace
            for (int i = 0; i < m; i++)
            {
                if (t[i] >= 0) continue;
                int e = i; while (e < m && t[e] < 0) e++;
                double from = i > 0 ? t[i - 1] : 0, to = e < m ? t[e] : Math.Max(from, Math.Min(length, from + 60));
                if (e - i >= 8) guessed = Math.Max(guessed, to - from);
                double before = i > 0 ? size(i - 1) : 0, all = before; for (int k = i; k < e; k++) all += size(k);
                double wide = (to - from) / all, pace = Math.Min(wide, 0.085), done = before;
                for (int k = i; k < e; k++)
                {
                    bool early = i > 0 && line[k] == line[i - 1], late = e < m && (line[k] == line[e] || i == 0);
                    t[k] = early || e == m ? from + done * pace : late ? to - (all - done) * pace : from + done * wide;
                    done += size(k);
                }
                i = e - 1;
            }
            for (int i = 1; i < m; i++) t[i] = Math.Max(t[i], t[i - 1]);

            var res = new List<Line>();
            for (int i = 0; i < m; )
            {
                int e = i; while (e < m && line[e] == line[i]) e++;
                var ws = Enumerable.Range(i, e - i).Select(k => new KeyValuePair<double, string>(t[k], words[k])).ToList();
                res.Add(new Line { T = ws[0].Key, End = ws.Last().Key + 0.5, Text = text[line[i]], Words = ws, Heard = Enumerable.Range(i, e - i).Count(k => known[k]) / (double)(e - i) });
                i = e;
            }
            for (int i = 1; i < res.Count; i++) res[i].T = Math.Max(res[i].T, res[i - 1].T + 0.05);
            return res;
        }

        // How well two rows of words fit, and how many of them are the same
        static float Fit(string[] a, string[] b, int from, int n, out int same, bool[] which = null)
        {
            var best = new float[a.Length + 1, n + 1]; var hits = new int[a.Length + 1, n + 1];
            for (int i = 0; i <= a.Length; i++)
                for (int j = 0; j <= n; j++)
                {
                    if (i == 0 || j == 0) { best[i, j] = -0.4f * (i + j); continue; }
                    double like = Alike(a[i - 1], b[from + j - 1]); bool ok = like >= 0.6;
                    float s0 = best[i - 1, j - 1] + (ok ? (float)(like * 2 - 0.4) : -0.7f), s1 = best[i - 1, j] - 0.4f, s2 = best[i, j - 1] - 0.4f;
                    if (s0 >= s1 && s0 >= s2) { best[i, j] = s0; hits[i, j] = hits[i - 1, j - 1] + (ok ? 1 : 0); }
                    else if (s1 >= s2) { best[i, j] = s1; hits[i, j] = hits[i - 1, j]; } else { best[i, j] = s2; hits[i, j] = hits[i, j - 1]; }
                }
            same = hits[a.Length, n];
            for (int i = a.Length, j = n; which != null && i > 0 && j > 0; )
            {
                if (hits[i, j] == hits[i - 1, j] && best[i, j] == best[i - 1, j] - 0.4f) i--;
                else if (hits[i, j] == hits[i, j - 1] && best[i, j] == best[i, j - 1] - 0.4f) j--;
                else { which[i - 1] = hits[i, j] > hits[i - 1, j - 1]; i--; j--; }
            }
            return best[a.Length, n];
        }

        /// <summary>
        /// Radio edits and remixes can have verses and choruses in another order than the words on the site, or leave some out.
        /// Finds the row of lines that explains best what was heard. Null when the given order is right, or when it is not clear.
        /// </summary>
        public static List<string> Reorder(List<string> text, List<Heard> heard, List<Line> guide, out List<double> at)
        {
            at = null; if (guide != null && guide.Count != text.Count) guide = null;
            var b = heard.Select(h => Bare(h.S)).ToArray(); int n = b.Length, m = text.Count;
            if (n < 30 || m < 6) return null;
            var a = text.Select(l => l.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries).Select(Bare).Where(w => w != "").ToArray()).ToArray();
            // best[j]: the first j heard words are explained; by line, so that lines following each other count a little more
            var best = new float[n + 1]; var last = new int[n + 1]; var ends = new float[n + 1, m]; var from = new int[n + 1, m]; var before = new int[n + 1, m]; var hits = new int[n + 1, m];
            var known = new Dictionary<string, KeyValuePair<float, int>>();
            for (int j = 0; j <= n; j++) for (int l = 0; l < m; l++) ends[j, l] = -1e9f;
            last[0] = -1;
            for (int j = 1; j <= n; j++)
            {
                best[j] = best[j - 1] - 0.3f; last[j] = -1; // a heard word that belongs to no line
                for (int l = 0; l < m; l++)
                {
                    int w = a[l].Length; if (w == 0) continue;
                    for (int size = Math.Max(1, w - 2 - w / 4); size <= w + 2 && size <= j; size++)
                    {
                        int k = j - size; if (heard[j - 1].T - heard[k].T > 14) break;
                        string id = k + " " + size + " " + string.Join(" ", a[l]); KeyValuePair<float, int> fit;
                        if (!known.TryGetValue(id, out fit)) { int same; float f = Fit(a[l], b, k, size, out same); known[id] = fit = new KeyValuePair<float, int>(f, same); }
                        if (fit.Value < Math.Max(w < 3 ? w : 2, w * 0.6)) continue;
                        float s = best[k] - 0.6f; int prev = last[k];
                        if (l > 0 && ends[k, l - 1] > s - 0.5f + 0.6f) { s = ends[k, l - 1] - 0.1f; prev = l - 1; }
                        s += fit.Key;
                        if (s > ends[j, l]) { ends[j, l] = s; from[j, l] = k; before[j, l] = prev; hits[j, l] = fit.Value; }
                    }
                    if (ends[j, l] > best[j]) { best[j] = ends[j, l]; last[j] = l; }
                }
            }
            var row = new List<int>(); var when = new List<double>(); var until = new List<double>(); int explained = 0;
            for (int j = n, l = last[n]; j > 0; )
            {
                if (l < 0) { j--; l = last[j]; continue; }
                row.Insert(0, l); when.Insert(0, heard[from[j, l]].T); until.Insert(0, heard[j - 1].T); explained += hits[j, l];
                int k = from[j, l], p = before[j, l]; j = k; l = p;
            }
            // The same count for the given order: only words in lines of which most was heard
            int inOrder, first0 = 0, silent = 0, unsung = 0; var found = new bool[a.Sum(x => x.Length)]; Fit(a.SelectMany(x => x).ToArray(), b, 0, n, out inOrder, found); inOrder = 0;
            foreach (var x in a) { int c = found.Skip(first0).Take(x.Length).Count(y => y); if (c >= Math.Max(x.Length < 3 ? x.Length : 2, x.Length * 0.6)) inOrder += c; first0 += x.Length; silent = c <= x.Length * 0.2 ? silent + 1 : 0; unsung = Math.Max(unsung, silent); }
            // Words that were missed also shift the count a little. So either a whole part of the site's words is not sung
            // where it should be, or the other order explains far more.
            bool other = explained >= inOrder + n * 0.15 || (unsung >= 3 && explained >= inOrder + Math.Max(5, n * 0.025));
            if (row.Count < 5 || explained < n * 0.7 || !other) return null;
            // Where the site is right about a line, it is also believed about the lines just before it that were not made out.
            var res = new List<string>(); at = new List<double>();
            for (int i = 0; i < row.Count; i++)
            {
                if (guide != null)
                {
                    int same = Enumerable.Range(0, m).Where(x => text[x] == text[row[i]]).OrderBy(x => Math.Abs(guide[x].T - when[i])).First();
                    double by = when[i] - guide[same].T, free = i > 0 ? until[i - 1] + 0.5 : 0; int first = same;
                    while (Math.Abs(by) < 1.5 && first > 0 && same - first < 4 && guide[first - 1].T + by > free && !row.Skip(Math.Max(0, i - 4)).Take(Math.Min(4, i)).Any(x => text[x] == text[first - 1])) first--;
                    for (int x = first; x < same; x++) { res.Add(text[x]); at.Add(guide[x].T + by); }
                }
                res.Add(text[row[i]]); at.Add(-1);
            }
            return res;
        }

        /// <summary>
        /// Fills stretches where something was sung but no line is known, from copies made for other versions of the song.
        /// A copy counts only when it has the lines around the gap at the same distances from each other.
        /// </summary>
        public static int Lend(List<Line> lines, List<Heard> heard, List<List<Line>> copies)
        {
            int added = 0;
            Func<string, string, bool> like = (x, y) => Alike(Bare(x), Bare(y)) >= 0.6;
            for (int i = 1; i < lines.Count; i++)
            {
                double free = lines[i - 1].Words.Last().Key + 1, next = lines[i].T;
                if (next - free < 7 || heard.Count(h => h.T > free && h.T < next - 0.5) < 5) continue;
                List<Line> best = null; int most = 0;
                foreach (var c in copies)
                    foreach (var x in c.Where(y => like(y.Text, lines[i].Text)))
                    {
                        double by = next - x.T;
                        int fits = lines.Count(l => Math.Abs(l.T - next) < 30 && c.Any(y => Math.Abs(y.T + by - l.T) < 0.5 && like(y.Text, l.Text)));
                        var got = c.Where(y => y.T + by > free && y.T + by < next - 1 && heard.Any(h => Math.Abs(h.T - y.T - by) < 0.6)).Select(y => new Line { T = y.T + by, Text = y.Text }).ToList();
                        if (fits < 4 || got.Count == 0 || fits + got.Count <= most) continue;
                        most = fits + got.Count; best = got;
                    }
                if (best == null) continue;
                foreach (var l in best) l.Words = l.Text.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries).Select(w => new KeyValuePair<double, string>(l.T, w)).ToList();
                var at = lines.Select(l => -1.0).ToList(); at.InsertRange(i, best.Select(l => l.T)); lines.InsertRange(i, best);
                Place(lines, at); added += best.Count; i += best.Count;
            }
            return added;
        }

        /// <summary>Puts the lines that were not made out where the site has them.</summary>
        public static void Place(List<Line> lines, List<double> at)
        {
            var paces = lines.Where(l => l.Heard >= 0.6 && l.Words.Count >= 3).Select(l => (l.Words.Last().Key - l.Words[0].Key) / l.Words.Take(l.Words.Count - 1).Sum(x => x.Value.Length + 1.5)).OrderBy(x => x).ToList();
            double usual = paces.Count < 5 ? 0.07 : Math.Max(0.035, Math.Min(0.1, paces[paces.Count / 2]));
            for (int i = 0; i < lines.Count && i < at.Count; i++)
            {
                if (at[i] < 0 || lines[i].Heard >= 0.6) continue;
                double next = i + 1 < lines.Count ? (at[i + 1] >= 0 && lines[i + 1].Heard < 0.6 ? at[i + 1] : lines[i + 1].T) : at[i] + 5, done = 0;
                double pace = Math.Min(usual, Math.Max(0.4, next - at[i]) * 0.9 / lines[i].Words.Sum(w => w.Value.Length + 1.5));
                lines[i].Words = lines[i].Words.Select(w => { double x = at[i] + done * pace; done += w.Value.Length + 1.5; return new KeyValuePair<double, string>(x, w.Value); }).ToList();
                lines[i].T = at[i]; lines[i].End = lines[i].Words.Last().Key + 0.5;
            }
        }

        /// <summary>Lines made only from what was heard. Null when it was mostly guesswork.</summary>
        public static List<Line> Written(List<Heard> heard)
        {
            var res = new List<Line>(); string last = null; int same = 0;
            foreach (var part in heard.GroupBy(h => h.Part))
            {
                var w = part.ToList(); string text = string.Join(" ", w.Select(x => x.S)), bare = Bare(text);
                same = bare == last ? same + 1 : 0; last = bare;
                // Over music without singing the model tends to invent or repeat sentences
                if (w.Average(x => x.Sure) < 0.5 || same > 5 || Regex.IsMatch(text, @"thank(s| you) for watching|subscribe|subtitles by|amara\.org", RegexOptions.IgnoreCase)) continue;
                while (w.Count > 0)
                {
                    int cut = w.Count;
                    if (w.Count > 10) cut = Enumerable.Range(4, Math.Min(6, w.Count - 7)).OrderByDescending(i => w[i].T - w[i - 1].T + (",.?!;".IndexOf(w[i - 1].S.Last()) >= 0 ? 0.6 : 0)).First();
                    var l = w.Take(cut).ToList(); w = w.Skip(cut).ToList();
                    res.Add(new Line { T = l[0].T, End = l.Last().T + 0.5, Text = string.Join(" ", l.Select(x => x.S)), Words = l.Select(x => new KeyValuePair<double, string>(x.T, x.S)).ToList() });
                }
            }
            return res.Count < 4 || res.Sum(l => l.Words.Count) < 20 ? null : res;
        }

        // --listen-test <folder>: records the Spotify song that is playing now, to its end. --align-test <wav> <title> <artist> <seconds>
        // compares the times found by listening with the ones on lrclib.net. Only numbers are logged.
        public static void Record(string folder)
        {
            var n = new NowPlaying(); n.Start();
            for (int i = 0; i < 50 && n.Playing == null; i++) Thread.Sleep(100);
            var t = n.Playing; if (t == null) { Log.Write("listen test: nothing playing"); return; }
            var k = new Take { Song = t };
            Exception bad = null;
            var th = new Thread(() =>
            {
                try
                {
                    using (var s = new ProgramSound(ProgramSound.Spotify()))
                        while (n.Playing != null && n.Playing.Key == t.Key)
                        {
                            Thread.Sleep(10); if (n.Length > 0) k.Reported = n.Length;
                            for (short[] x; (x = s.Read()) != null; ) if (n.Running) k.Add(x, n.Position);
                        }
                }
                catch (Exception e) { bad = e; }
            });
            th.SetApartmentState(ApartmentState.MTA); th.Start(); th.Join();
            if (bad != null) { Log.Write("listen test: " + bad); return; }
            Directory.CreateDirectory(folder);
            bool ok = k.Write(Path.Combine(folder, "test.wav"));
            File.WriteAllLines(Path.Combine(folder, "test.txt"), new[] { t.Title, t.Artist, k.Length.ToString(CultureInfo.InvariantCulture), k.Off.ToString(CultureInfo.InvariantCulture) });
            Log.Write(string.Format(CultureInfo.InvariantCulture, "listen test: sound {0}, enough {1}, off {2:0.000}, reached {3:0.0} of {4:0.0}", ok, k.Enough, k.Off, k.At, k.Reported));
        }

        public static void Compare(string wav, string title, string artist, double seconds)
        {
            var inv = CultureInfo.InvariantCulture; List<string> plain; bool none, weak;
            var real = Lyrics.Find(new Track { Title = title, Artist = artist, Duration = seconds }, out plain, out none, out weak);
            int began = Environment.TickCount;
            string json = Path.ChangeExtension(wav, ".json");
            var heard = File.Exists(json) ? Read(File.ReadAllText(json, Encoding.UTF8)) : Transcribe(wav, null);
            Log.Write(string.Format(inv, "align test: {0} words heard, {1:0} s of work", heard.Count, (Environment.TickCount - began) / 1000.0));
            var alone = Written(heard); Log.Write("align test: from hearing alone " + (alone == null ? "nothing usable" : alone.Count + " lines"));
            if (real == null && plain == null) return;
            var lines = real != null ? real.Where(l => l.Text != "").ToList() : null;
            double match, guessed; var got = Align(lines != null ? lines.Select(l => l.Text).ToList() : plain, heard, seconds, out match, out guessed);
            Log.Write("align test: matched " + match.ToString("P0", inv) + (got == null ? ", rejected" : ", lines " + got.Count));
            if (got == null || lines == null) return;
            var d = got.Select((g, i) => g.T - lines[i].T).ToList(); var o = d.OrderBy(x => x).ToList(); double mid = o[o.Count / 2];
            Log.Write(string.Format(inv, "align test: middle offset {0:0.00} s; of the lines {1:P0} within 0.3 s of that, {2:P0} within 0.6, {3:P0} within 1.5", mid,
                d.Count(x => Math.Abs(x - mid) < 0.3) / (double)d.Count, d.Count(x => Math.Abs(x - mid) < 0.6) / (double)d.Count, d.Count(x => Math.Abs(x - mid) < 1.5) / (double)d.Count));
            Log.Write("align test: worst " + string.Join(" ", d.Select((x, i) => new { x, i }).OrderByDescending(x => Math.Abs(x.x - mid)).Take(8).Select(x => "line " + x.i + ": " + (x.x - mid).ToString("0.0", inv))));
        }
    }
}
