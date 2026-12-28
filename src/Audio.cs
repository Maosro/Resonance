using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace Resonance
{
    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] class MMDeviceEnumerator { }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDeviceEnumerator
    {
        void EnumAudioEndpoints(int flow, int state, out IntPtr devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out IMMDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDevice
    {
        void Activate(ref Guid iid, int ctx, IntPtr p, [MarshalAs(UnmanagedType.IUnknown)] out object o);
        void OpenPropertyStore(int access, out IntPtr store);
        void GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
    }

    [ComImport, Guid("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioClient
    {
        void Initialize(int share, uint flags, long buffer, long period, IntPtr fmt, IntPtr session);
        void GetBufferSize(out uint n);
        void GetStreamLatency(out long l);
        void GetCurrentPadding(out uint n);
        [PreserveSig] int IsFormatSupported(int share, IntPtr fmt, out IntPtr closest);
        void GetMixFormat(out IntPtr fmt);
        void GetDevicePeriod(out long d, out long m);
        void Start();
        void Stop();
        void Reset();
        void SetEventHandle(IntPtr h);
        void GetService(ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object o);
    }

    [ComImport, Guid("C8ADBD64-E71E-48A0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioCaptureClient
    {
        void GetBuffer(out IntPtr data, out uint frames, out uint flags, out ulong devPos, out ulong qpc);
        void ReleaseBuffer(uint frames);
        void GetNextPacketSize(out uint frames);
    }

    /// <summary>
    /// Listens to whatever the PC is playing (WASAPI loopback on the default output) and turns it into
    /// a 128-band spectrum, a waveform and a few easy values for shaders. Nothing is recorded or saved here; see Listen.cs for songs without lyrics.
    /// </summary>
    class Audio
    {
        public const int Bands = 128, WaveLen = 512, N = 4096;
        readonly float[] ring = new float[N];
        int head;
        readonly object gate = new object();
        volatile int rate = 48000;
        volatile bool stop;
        int lastPacket = Environment.TickCount - 10000;

        public readonly float[] Spec = new float[Bands], Wave = new float[WaveLen];
        public float Bass, Mid, Treble, Level, Beat;
        public float RawPeak;
        public string Status = "starting";
        public bool Demo;

        readonly float[] re = new float[N], im = new float[N], win = new float[N], mag = new float[N / 2], tmp = new float[Bands], bandPeak = new float[Bands];
        readonly float[] groupPeak = { 0.2f, 0.2f, 0.2f, 0.2f };
        float peak = 0.0005f, wavePeak = 0.01f, bassAvg, prevBass, sinceBeat;

        public Audio()
        {
            for (int i = 0; i < N; i++) win[i] = 0.5f - 0.5f * (float)Math.Cos(2 * Math.PI * i / (N - 1));
        }

        public void Start()
        {
            var t = new Thread(Loop) { IsBackground = true, Name = "audio", Priority = ThreadPriority.AboveNormal };
            t.SetApartmentState(ApartmentState.MTA);
            t.Start();
        }
        public void Stop() { stop = true; }

        void Loop()
        {
            while (!stop)
            {
                try { Capture(); }
                catch (Exception e) { Status = "waiting for an audio device (" + e.Message + ")"; }
                if (!stop) Thread.Sleep(1000);
            }
        }

        // Runs until the default output changes or disappears, then Loop() starts it again on the new one.
        void Capture()
        {
            var en = (IMMDeviceEnumerator)new MMDeviceEnumerator();
            IMMDevice dev;
            Marshal.ThrowExceptionForHR(en.GetDefaultAudioEndpoint(0, 1, out dev));
            string id; dev.GetId(out id);
            Guid g = typeof(IAudioClient).GUID; object o;
            dev.Activate(ref g, 23, IntPtr.Zero, out o);
            var client = (IAudioClient)o;
            IntPtr fmt; client.GetMixFormat(out fmt);
            int tag = (ushort)Marshal.ReadInt16(fmt, 0), ch = Marshal.ReadInt16(fmt, 2), sr = Marshal.ReadInt32(fmt, 4);
            int align = Marshal.ReadInt16(fmt, 12), bits = Marshal.ReadInt16(fmt, 14);
            bool isFloat = tag == 3 || (tag == 0xFFFE && Marshal.ReadInt32(fmt, 24) == 3);
            try { client.Initialize(0, 0x20000, 2000000, 0, fmt, IntPtr.Zero); }
            finally { Marshal.FreeCoTaskMem(fmt); }
            g = typeof(IAudioCaptureClient).GUID;
            client.GetService(ref g, out o);
            var cap = (IAudioCaptureClient)o;
            client.Start();
            rate = sr;
            Status = "listening (" + sr + " Hz, " + ch + " channels)";
            try
            {
                int checkAt = Environment.TickCount;
                while (!stop)
                {
                    uint n; cap.GetNextPacketSize(out n);
                    while (n > 0)
                    {
                        IntPtr p; uint frames, flags; ulong a, b;
                        cap.GetBuffer(out p, out frames, out flags, out a, out b);
                        Push(p, (int)frames, ch, align, bits, isFloat, (flags & 2) != 0);
                        cap.ReleaseBuffer(frames);
                        cap.GetNextPacketSize(out n);
                    }
                    Thread.Sleep(5);
                    if (Environment.TickCount - checkAt > 1500)
                    {
                        checkAt = Environment.TickCount;
                        IMMDevice d2; string id2;
                        if (en.GetDefaultAudioEndpoint(0, 1, out d2) != 0) return;
                        d2.GetId(out id2);
                        Marshal.ReleaseComObject(d2);
                        if (id2 != id) return;
                    }
                }
            }
            finally
            {
                try { client.Stop(); } catch { }
                Marshal.ReleaseComObject(cap); Marshal.ReleaseComObject(client);
                Marshal.ReleaseComObject(dev); Marshal.ReleaseComObject(en);
            }
        }

        unsafe void Push(IntPtr p, int frames, int ch, int align, int bits, bool isFloat, bool silent)
        {
            byte* b = (byte*)p;
            int use = Math.Min(ch, 2);
            lock (gate)
            {
                for (int f = 0; f < frames; f++, b += align)
                {
                    float s = 0;
                    if (!silent)
                    {
                        for (int c = 0; c < use; c++)
                        {
                            if (isFloat) s += ((float*)b)[c];
                            else if (bits == 16) s += ((short*)b)[c] / 32768f;
                            else if (bits == 32) s += ((int*)b)[c] / 2147483648f;
                            else if (bits == 24) s += ((b[c * 3] << 8 | b[c * 3 + 1] << 16 | b[c * 3 + 2] << 24) >> 8) / 8388608f;
                        }
                        s /= use;
                    }
                    ring[head] = s;
                    head = (head + 1) & (N - 1);
                }
                lastPacket = Environment.TickCount;
            }
        }

        // Scales a group so its recent loudest moment is about 1, while silence stays 0.
        float Group(int i, float v, float dt, float sensitivity)
        {
            groupPeak[i] = Math.Max(Math.Max(v, groupPeak[i] * (float)Math.Exp(-dt * 0.15)), 0.12f);
            return v / groupPeak[i] * Math.Min(1.2f, sensitivity);
        }

        int relearn = Environment.TickCount - 100000;
        public void Relearn() { relearn = Environment.TickCount; }

        double demoT;
        /// <summary>Call once per frame from the render thread.</summary>
        public void Update(float dt, float sensitivity)
        {
            if (Demo) FillDemo(dt);
            float pk = 0;
            lock (gate)
            {
                // Windows sends nothing at all while the PC is silent, so treat a gap as silence.
                bool quiet = !Demo && Environment.TickCount - lastPacket > 120;
                for (int i = 0; i < N; i++)
                {
                    float s = quiet ? 0 : ring[(head + i) & (N - 1)];
                    re[i] = s;
                    if (i >= N - 1024) pk = Math.Max(pk, Math.Abs(s));
                }
            }
            RawPeak = pk;

            // Waveform, aligned to a rising zero crossing so it does not jitter.
            int start = N - WaveLen * 3;
            for (int i = start; i < start + WaveLen; i++) if (re[i] <= 0 && re[i + 1] > 0) { start = i; break; }
            wavePeak = Math.Max(Math.Max(pk, wavePeak * (float)Math.Exp(-dt * 0.4)), 0.0003f);
            for (int i = 0; i < WaveLen; i++) Wave[i] = re[start + i * 2] / wavePeak * Math.Min(1.5f, sensitivity);

            for (int i = 0; i < N; i++) { re[i] *= win[i]; im[i] = 0; }
            Fft(re, im);
            for (int i = 0; i < N / 2; i++) mag[i] = (float)Math.Sqrt(re[i] * re[i] + im[i] * im[i]) / (N / 4);

            // Right after the volume is changed, get used to the new loudness quickly
            float ease = Environment.TickCount - relearn < 1500 ? 4f : 0.25f;
            float binHz = rate / (float)N, max = 0;
            for (int b = 0; b < Bands; b++)
            {
                float f0 = 35f * (float)Math.Pow(400, b / (float)Bands), f1 = 35f * (float)Math.Pow(400, (b + 1) / (float)Bands);
                float x0 = f0 / binHz, x1 = f1 / binHz, m;
                if (x1 - x0 < 1.5f) // low bands are narrower than one bin: interpolate
                {
                    float x = (x0 + x1) / 2; int i = (int)x;
                    m = mag[i] + (mag[i + 1] - mag[i]) * (x - i);
                }
                else
                {
                    m = 0;
                    for (int i = (int)x0; i <= (int)x1 && i < N / 2; i++) m = Math.Max(m, mag[i]);
                }
                tmp[b] = m * (float)Math.Pow(f0 / 100f, 0.45); // highs carry less energy, lift them
                max = Math.Max(max, tmp[b]);
            }
            // Automatic gain: quiet and loud songs both fill the screen.
            peak = Math.Max(Math.Max(max, peak * (float)Math.Exp(-dt * ease)), 0.00002f);

            float up = 1 - (float)Math.Exp(-dt * 38), down = 1 - (float)Math.Exp(-dt * 7);
            float bass = 0, mid = 0, tre = 0, all = 0;
            for (int b = 0; b < Bands; b++)
            {
                float s = (tmp[Math.Max(0, b - 1)] + 2 * tmp[b] + tmp[Math.Min(Bands - 1, b + 1)]) / 4;
                bandPeak[b] = Math.Max(s, bandPeak[b] * (float)Math.Exp(-dt * ease * 0.8f));
                // Half against the whole song, half against this band's own recent peak, so quiet ranges still move.
                float rel = s / (0.45f * peak + 0.55f * Math.Max(bandPeak[b], peak * 0.06f));
                float v = Math.Min(1.2f, (float)Math.Pow(rel, 0.8) * sensitivity);
                Spec[b] += (v - Spec[b]) * (v > Spec[b] ? up : down);
                if (b < 34) bass += v / 34; else if (b < 86) mid += v / 52; else tre += v / 42;
                all += v / Bands;
            }
            bass = Group(0, bass, dt, sensitivity); mid = Group(1, mid, dt, sensitivity);
            tre = Group(2, tre, dt, sensitivity); all = Group(3, all, dt, sensitivity);
            Bass += (bass - Bass) * (bass > Bass ? up : down);
            Mid += (mid - Mid) * (mid > Mid ? up : down);
            Treble += (tre - Treble) * (tre > Treble ? up : down);
            Level += (all - Level) * (all > Level ? up : down);

            sinceBeat += dt;
            Beat *= (float)Math.Exp(-dt * 5.5);
            if (bass > bassAvg * 1.25f + 0.04f && bass > prevBass && sinceBeat > 0.22f) { Beat = 1; sinceBeat = 0; }
            bassAvg += (bass - bassAvg) * (1 - (float)Math.Exp(-dt * 2.5));
            prevBass = bass;
        }

        // A synthetic 120 bpm groove, used only by --shots so scenes can be checked without playing sound.
        void FillDemo(float dt)
        {
            int n = (int)(dt * rate);
            var rnd = new Random((int)(demoT * 1000));
            for (int i = 0; i < n; i++)
            {
                demoT += 1.0 / rate;
                double b = demoT * 2 % 1, h = demoT * 4 % 1, s = 0;
                s += Math.Sin(2 * Math.PI * (55 * b + 9 * (1 - Math.Exp(-b * 18)))) * Math.Exp(-b * 6) * 0.8;
                double root = 110 * Math.Pow(2, ((int)(demoT / 2) % 4) * 3 / 12.0);
                for (int k = 1; k < 14; k++) s += Math.Sin(2 * Math.PI * root * k * demoT + k) * 0.13 / Math.Sqrt(k) * (0.6 + 0.4 * Math.Sin(demoT * k * 0.7));
                s += (rnd.NextDouble() - 0.5) * Math.Exp(-h * 16) * 0.35;
                ring[head] = (float)s * 0.5f;
                head = (head + 1) & (N - 1);
            }
        }

        static void Fft(float[] re, float[] im)
        {
            int n = re.Length;
            for (int i = 1, j = 0; i < n; i++)
            {
                int bit = n >> 1;
                for (; (j & bit) != 0; bit >>= 1) j ^= bit;
                j ^= bit;
                if (i < j) { float t = re[i]; re[i] = re[j]; re[j] = t; t = im[i]; im[i] = im[j]; im[j] = t; }
            }
            for (int len = 2; len <= n; len <<= 1)
            {
                double ang = -2 * Math.PI / len;
                float wr = (float)Math.Cos(ang), wi = (float)Math.Sin(ang);
                for (int i = 0; i < n; i += len)
                {
                    float cr = 1, ci = 0;
                    for (int k = 0; k < len / 2; k++)
                    {
                        int a = i + k, b = a + len / 2;
                        float xr = re[b] * cr - im[b] * ci, xi = re[b] * ci + im[b] * cr;
                        re[b] = re[a] - xr; im[b] = im[a] - xi; re[a] += xr; im[a] += xi;
                        float nr = cr * wr - ci * wi; ci = cr * wi + ci * wr; cr = nr;
                    }
                }
            }
        }
    }
}
