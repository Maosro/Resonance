using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace Resonance
{
    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioEndpointVolume
    {
        void RegisterControlChangeNotify(IntPtr n);
        void UnregisterControlChangeNotify(IntPtr n);
        void GetChannelCount(out int n);
        void SetMasterVolumeLevel(float db, IntPtr ctx);
        void SetMasterVolumeLevelScalar(float v, IntPtr ctx);
        void GetMasterVolumeLevel(out float db);
        void GetMasterVolumeLevelScalar(out float v);
        void SetChannelVolumeLevel(uint c, float db, IntPtr ctx);
        void SetChannelVolumeLevelScalar(uint c, float v, IntPtr ctx);
        void GetChannelVolumeLevel(uint c, out float db);
        void GetChannelVolumeLevelScalar(uint c, out float v);
        void SetMute([MarshalAs(UnmanagedType.Bool)] bool m, IntPtr ctx);
        void GetMute([MarshalAs(UnmanagedType.Bool)] out bool m);
    }

    /// <summary>The PC's own volume, the same one as the slider by the clock, for whichever output is the default.</summary>
    class Volume
    {
        public volatile float Level; // 0..1
        public volatile bool Muted, Known;
        public Action Changed;
        volatile bool stop, setLevel, setMute;
        int holdUntil;
        readonly AutoResetEvent wake = new AutoResetEvent(false);

        public void Start() { new Thread(Loop) { IsBackground = true, Name = "volume" }.Start(); }
        public void Stop() { stop = true; wake.Set(); }

        public void Set(float v)
        {
            Level = Math.Max(0, Math.Min(1, v));
            if (Muted && Level > 0) { Muted = false; setMute = true; } // moving the slider brings the sound back, as in Windows
            holdUntil = Environment.TickCount + 400; setLevel = true; wake.Set();
        }
        public void ToggleMute() { Muted = !Muted; holdUntil = Environment.TickCount + 400; setMute = true; wake.Set(); }

        void Loop()
        {
            while (!stop)
            {
                IMMDeviceEnumerator en = null; IMMDevice dev = null; object o = null;
                try
                {
                    en = (IMMDeviceEnumerator)new MMDeviceEnumerator();
                    Marshal.ThrowExceptionForHR(en.GetDefaultAudioEndpoint(0, 1, out dev));
                    Guid g = typeof(IAudioEndpointVolume).GUID;
                    dev.Activate(ref g, 23, IntPtr.Zero, out o);
                    var vol = (IAudioEndpointVolume)o;
                    // Look the default output up again every two seconds, in case it was switched
                    for (int until = Environment.TickCount + 2000; !stop && Environment.TickCount - until < 0;)
                    {
                        if (setMute) { setMute = false; vol.SetMute(Muted, IntPtr.Zero); }
                        if (setLevel) { setLevel = false; vol.SetMasterVolumeLevelScalar(Level, IntPtr.Zero); if (Changed != null) Changed(); }
                        if (Environment.TickCount - holdUntil > 0)
                        {
                            float v; bool m;
                            vol.GetMasterVolumeLevelScalar(out v); vol.GetMute(out m);
                            if (Known && Math.Abs(v - Level) > 0.005f && Changed != null) Changed();
                            Level = v; Muted = m; Known = true;
                        }
                        wake.WaitOne(120);
                    }
                }
                catch (Exception e) { if (Known) Log.Write("Volume: " + e.Message); Known = false; Thread.Sleep(1000); }
                finally { foreach (var c in new[] { o, dev, en }) if (c != null) Marshal.ReleaseComObject(c); }
            }
        }
    }
}
