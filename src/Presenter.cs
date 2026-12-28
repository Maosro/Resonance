using System;
using System.Runtime.InteropServices;

namespace Resonance
{
    /// <summary>
    /// Puts finished frames on one desktop window. Windows only ever shows the first OpenGL frame in the layered
    /// windows the desktop needs, but it does show DirectX frames, so each frame is shared with a DirectX swap chain
    /// on the graphics card (WGL_NV_DX_interop). If the driver cannot do that, frames are copied through memory.
    /// </summary>
    unsafe class Presenter
    {
        [StructLayout(LayoutKind.Sequential)]
        struct SwapDesc
        {
            public uint W, H, Num, Den, Format, Scan, Scaling, Samples, Quality, Usage, Buffers;
            public IntPtr Window; public int Windowed; public uint Effect, Flags;
        }
        [StructLayout(LayoutKind.Sequential)]
        struct TexDesc { public uint W, H, Mips, Array, Format, Samples, Quality, Usage, Bind, Cpu, Misc; }

        [DllImport("d3d11.dll")]
        static extern int D3D11CreateDeviceAndSwapChain(IntPtr adapter, int type, IntPtr sw, uint flags, IntPtr levels, uint n, uint sdk,
            ref SwapDesc d, out IntPtr swap, out IntPtr dev, out int level, out IntPtr ctx);
        [DllImport("gdi32.dll")]
        static extern int SetDIBitsToDevice(IntPtr dc, int x, int y, uint w, uint h, int sx, int sy, uint start, uint lines, IntPtr bits, int[] info, uint use);

        delegate int DPresent(IntPtr t, uint sync, uint flags);
        delegate int DGetBuffer(IntPtr t, uint i, ref Guid g, out IntPtr o);
        delegate int DCreateTex(IntPtr t, ref TexDesc d, IntPtr init, out IntPtr o);
        delegate void DCopy(IntPtr t, IntPtr dst, IntPtr src);

        static T Method<T>(IntPtr obj, int slot) where T : class
        {
            IntPtr table = Marshal.ReadIntPtr(obj);
            return (T)(object)Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(table, slot * IntPtr.Size), typeof(T));
        }
        static void Check(int hr, string what) { if (hr < 0) throw new Exception(what + " failed (0x" + hr.ToString("X8") + ")"); }

        const uint FB = 0x8D40, READ = 0x8CA8, DRAW = 0x8CA9, TEX = 0x0DE1;
        readonly int w, h;
        readonly uint fbo, tex; // the scene is drawn here
        IntPtr swap, dev, ctx, back, shared, glDev, glObj;
        uint sharedTex, sharedFbo;
        DPresent present; DCopy copy;
        readonly IntPtr dc; IntPtr mem;
        public string Mode;
        public uint Target { get { return fbo; } }

        public Presenter(IntPtr hwnd, int width, int height)
        {
            w = width; h = height;
            tex = GL.Texture(false);
            GL.glTexImage2D(TEX, 0, 0x8058, w, h, 0, 0x1908, 0x1401, IntPtr.Zero);
            GL.GenFramebuffers(1, out fbo); GL.BindFramebuffer(FB, fbo);
            GL.FramebufferTexture2D(FB, 0x8CE0, TEX, tex, 0);
            try { OpenShared(hwnd); Mode = "DirectX sharing"; }
            catch (Exception e)
            {
                CloseShared();
                Mode = "memory copy, slower (" + e.Message + ")";
                dc = Win.GetDC(hwnd); mem = Marshal.AllocHGlobal(w * h * 4);
            }
        }

        void OpenShared(IntPtr hwnd)
        {
            var d = new SwapDesc { W = (uint)w, H = (uint)h, Format = 28, Samples = 1, Usage = 0x20, Buffers = 1, Window = hwnd, Windowed = 1 };
            int level;
            Check(D3D11CreateDeviceAndSwapChain(IntPtr.Zero, 1, IntPtr.Zero, 0, IntPtr.Zero, 0, 7, ref d, out swap, out dev, out level, out ctx), "Starting DirectX");
            present = Method<DPresent>(swap, 8); copy = Method<DCopy>(ctx, 47);
            Guid g = new Guid("6f15aaf2-d208-4e89-9ab4-489535d34f9c"); // ID3D11Texture2D
            Check(Method<DGetBuffer>(swap, 9)(swap, 0, ref g, out back), "Getting the DirectX picture");
            var t = new TexDesc { W = (uint)w, H = (uint)h, Mips = 1, Array = 1, Format = 28, Samples = 1, Bind = 0x28 };
            Check(Method<DCreateTex>(dev, 5)(dev, ref t, IntPtr.Zero, out shared), "Creating a DirectX picture");

            GL.LoadInterop();
            glDev = GL.DXOpenDevice(dev);
            if (glDev == IntPtr.Zero) throw new Exception("OpenGL could not open the DirectX device");
            sharedTex = GL.Texture(false);
            GL.glBindTexture(TEX, 0);
            glObj = GL.DXRegisterObject(glDev, shared, sharedTex, TEX, 2);
            if (glObj == IntPtr.Zero) throw new Exception("OpenGL could not share the picture");
            if (!GL.DXLockObjects(glDev, 1, ref glObj)) throw new Exception("OpenGL could not lock the picture");
            GL.GenFramebuffers(1, out sharedFbo); GL.BindFramebuffer(FB, sharedFbo);
            GL.FramebufferTexture2D(FB, 0x8CE0, TEX, sharedTex, 0);
            uint status = GL.CheckFramebufferStatus(FB);
            GL.DXUnlockObjects(glDev, 1, ref glObj);
            if (status != 0x8CD5) throw new Exception("The shared picture is not usable");
        }

        /// <summary>False when the graphics device was lost (driver update, sleep) and the app should restart.</summary>
        public bool Show()
        {
            if (mem != IntPtr.Zero)
            {
                GL.BindFramebuffer(FB, fbo);
                GL.glReadPixels(0, 0, w, h, 0x80E1, 0x1401, mem);
                SetDIBitsToDevice(dc, 0, 0, (uint)w, (uint)h, 0, 0, 0, (uint)h, mem, new[] { 40, w, h, 1 | 32 << 16, 0, 0, 0, 0, 0, 0 }, 0);
                return true;
            }
            if (!GL.DXLockObjects(glDev, 1, ref glObj)) return false;
            GL.BindFramebuffer(READ, fbo); GL.BindFramebuffer(DRAW, sharedFbo);
            GL.BlitFramebuffer(0, 0, w, h, 0, h, w, 0, 0x4000, 0x2600); // DirectX pictures start at the top
            GL.DXUnlockObjects(glDev, 1, ref glObj);
            copy(ctx, back, shared);
            return present(swap, 0, 0) >= 0;
        }

        void CloseShared()
        {
            if (glObj != IntPtr.Zero) GL.DXUnregisterObject(glDev, glObj);
            if (glDev != IntPtr.Zero) GL.DXCloseDevice(glDev);
            foreach (var p in new[] { shared, back, swap, ctx, dev }) if (p != IntPtr.Zero) Marshal.Release(p);
            glObj = glDev = shared = back = swap = ctx = dev = IntPtr.Zero;
        }
        public void Close() { CloseShared(); if (mem != IntPtr.Zero) { Marshal.FreeHGlobal(mem); mem = IntPtr.Zero; } }
    }
}
