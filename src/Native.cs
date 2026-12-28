using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;

namespace Resonance
{
    [StructLayout(LayoutKind.Sequential)]
    struct RECT { public int L, T, R, B; }

    [StructLayout(LayoutKind.Sequential)]
    struct PIXELFORMATDESCRIPTOR
    {
        public ushort nSize, nVersion;
        public uint dwFlags;
        public byte iPixelType, cColorBits, r1, r2, g1, g2, b1, b2, cAlphaBits, a2, cAccumBits, x1, x2, x3, x4,
                    cDepthBits, cStencilBits, cAuxBuffers, iLayerType, bReserved;
        public uint dwLayerMask, dwVisibleMask, dwDamageMask;
    }

    static class Win
    {
        public delegate bool EnumProc(IntPtr h, IntPtr l);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindow(string c, string t);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindowEx(IntPtr p, IntPtr after, string c, string t);
        [DllImport("user32.dll")] public static extern IntPtr SendMessageTimeout(IntPtr h, uint m, IntPtr w, IntPtr l, uint f, uint ms, out IntPtr r);
        [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc p, IntPtr l);
        [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int hh, uint f);
        [DllImport("user32.dll")] public static extern bool SetLayeredWindowAttributes(IntPtr h, uint key, byte a, uint f);
        [DllImport("user32.dll")] public static extern int MapWindowPoints(IntPtr from, IntPtr to, ref RECT r, uint n);
        [DllImport("user32.dll")] public static extern bool ShowWindowAsync(IntPtr h, int cmd);
        [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h, uint m, IntPtr w, IntPtr l);
        [StructLayout(LayoutKind.Sequential)] public struct NotifyEntry { public IntPtr Folder; public bool Recursive; } // no folder: everywhere
        [DllImport("shell32.dll")] public static extern uint SHChangeNotifyRegister(IntPtr h, int sources, int events, uint msg, int n, ref NotifyEntry e);
        [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr h, IntPtr dc, uint f);
        [DllImport("gdi32.dll")] public static extern IntPtr CreateCompatibleDC(IntPtr dc);
        [DllImport("gdi32.dll")] public static extern IntPtr CreateDIBSection(IntPtr dc, int[] info, uint use, out IntPtr bits, IntPtr sec, uint off);
        [DllImport("gdi32.dll")] public static extern IntPtr SelectObject(IntPtr dc, IntPtr o);
        [DllImport("gdi32.dll")] public static extern bool DeleteObject(IntPtr o);
        [DllImport("gdi32.dll")] public static extern bool DeleteDC(IntPtr dc);
        [DllImport("gdi32.dll")] public static extern bool GdiFlush();
        [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
        [DllImport("user32.dll")] public static extern bool RegisterHotKey(IntPtr h, int id, uint mods, uint key);
        [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr h);
        [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr h);
        [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
        [DllImport("user32.dll")] public static extern int SetWindowLong(IntPtr h, int i, int v);
        [DllImport("user32.dll")] public static extern int GetWindowLong(IntPtr h, int i);
        [DllImport("user32.dll")] public static extern bool GetCursorPos(out Point p);
        [DllImport("user32.dll")] public static extern short GetAsyncKeyState(int k);
        [DllImport("user32.dll")] public static extern IntPtr WindowFromPoint(Point p);
        [DllImport("user32.dll")] public static extern IntPtr GetAncestor(IntPtr h, uint f);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetClassName(IntPtr h, StringBuilder s, int n);
        [DllImport("user32.dll")] public static extern IntPtr GetDC(IntPtr h);
        [DllImport("user32.dll")] public static extern bool RedrawWindow(IntPtr h, IntPtr r, IntPtr rgn, uint f);
        [DllImport("dwmapi.dll")] public static extern int DwmGetWindowAttribute(IntPtr h, int a, out int v, int n);
        [DllImport("winmm.dll")] public static extern uint timeBeginPeriod(uint ms);
        [DllImport("gdi32.dll")] public static extern int ChoosePixelFormat(IntPtr dc, ref PIXELFORMATDESCRIPTOR p);
        [DllImport("gdi32.dll")] public static extern bool SetPixelFormat(IntPtr dc, int f, ref PIXELFORMATDESCRIPTOR p);

        /// <summary>How many desktop icons there are, or -1 when Explorer is too busy to say.</summary>
        public static int IconCount(IntPtr list)
        {
            IntPtr n;
            return SendMessageTimeout(list, 0x1004, IntPtr.Zero, IntPtr.Zero, 2, 20, out n) == IntPtr.Zero ? -1 : (int)n;
        }

        public static string ClassOf(IntPtr h)
        {
            var sb = new StringBuilder(128);
            GetClassName(h, sb, 128);
            return sb.ToString();
        }

        /// <summary>
        /// Finds where a wallpaper window belongs. Newer Windows 11 builds keep the icons (SHELLDLL_DefView)
        /// and the wallpaper (WorkerW) as children of Progman; older ones use a separate top-level WorkerW.
        /// </summary>
        public static bool FindDesktop(out IntPtr parent, out IntPtr insertAfter)
        {
            parent = insertAfter = IntPtr.Zero;
            IntPtr progman = FindWindow("Progman", null), r;
            if (progman == IntPtr.Zero) return false;
            SendMessageTimeout(progman, 0x052C, (IntPtr)0xD, (IntPtr)1, 0, 1000, out r);

            IntPtr icons = FindWindowEx(progman, IntPtr.Zero, "SHELLDLL_DefView", null);
            IntPtr innerWorker = FindWindowEx(progman, IntPtr.Zero, "WorkerW", null);
            if (icons != IntPtr.Zero && innerWorker != IntPtr.Zero)
            {
                parent = progman; insertAfter = icons;
                return true;
            }
            IntPtr found = IntPtr.Zero;
            EnumWindows((h, l) =>
            {
                if (FindWindowEx(h, IntPtr.Zero, "SHELLDLL_DefView", null) != IntPtr.Zero)
                {
                    IntPtr w = FindWindowEx(IntPtr.Zero, h, "WorkerW", null);
                    if (w != IntPtr.Zero) found = w;
                }
                return true;
            }, IntPtr.Zero);
            parent = found != IntPtr.Zero ? found : progman;
            insertAfter = found != IntPtr.Zero ? IntPtr.Zero : icons;
            return true;
        }

        public static bool CursorOverDesktop(Point p)
        {
            string c = ClassOf(GetAncestor(WindowFromPoint(p), 2));
            return c == "Progman" || c == "WorkerW";
        }

        /// <summary>
        /// True for each screen where no part of the desktop can be seen. Asks Windows what is on top at a grid of
        /// points, so invisible overlays (game recorders, chat apps) do not count and several windows together do.
        /// </summary>
        public static bool[] CoveredScreens(Rectangle[] areas)
        {
            var res = new bool[areas.Length];
            for (int i = 0; i < areas.Length; i++)
            {
                res[i] = true;
                for (int y = 0; y < 7 && res[i]; y++)
                    for (int x = 0; x < 11 && res[i]; x++)
                        if (CursorOverDesktop(new Point(areas[i].Left + 6 + (areas[i].Width - 12) * x / 10, areas[i].Top + 6 + (areas[i].Height - 12) * y / 6)))
                            res[i] = false;
            }
            return res;
        }
    }

    static class GL
    {
        const string D = "opengl32.dll";
        [DllImport(D)] public static extern IntPtr wglCreateContext(IntPtr dc);
        [DllImport(D)] public static extern bool wglMakeCurrent(IntPtr dc, IntPtr rc);
        [DllImport(D)] public static extern bool wglDeleteContext(IntPtr rc);
        [DllImport(D)] static extern IntPtr wglGetProcAddress(string n);
        [DllImport(D)] public static extern void glViewport(int x, int y, int w, int h);
        [DllImport(D)] public static extern void glRects(short a, short b, short c, short d);
        [DllImport(D)] public static extern void glClearColor(float r, float g, float b, float a);
        [DllImport(D)] public static extern void glClear(uint m);
        [DllImport(D)] public static extern void glGenTextures(int n, out uint t);
        [DllImport(D)] public static extern void glDeleteTextures(int n, ref uint t);
        [DllImport(D)] public static extern void glBindTexture(uint t, uint id);
        [DllImport(D)] public static extern void glTexParameteri(uint t, uint p, int v);
        [DllImport(D)] public static extern void glPixelStorei(uint p, int v);
        [DllImport(D)] public static extern void glTexImage2D(uint t, int l, int i, int w, int h, int b, uint f, uint ty, IntPtr d);
        [DllImport(D)] public static extern void glTexImage2D(uint t, int l, int i, int w, int h, int b, uint f, uint ty, float[] d);
        [DllImport(D)] public static extern void glReadPixels(int x, int y, int w, int h, uint f, uint ty, IntPtr d);
        [DllImport(D)] public static extern void glFinish();
        [DllImport(D)] public static extern void glEnable(uint c);
        [DllImport(D)] public static extern void glDisable(uint c);
        [DllImport(D)] public static extern void glBlendFunc(uint s, uint d);
        [DllImport(D)] public static extern uint glGetError();
        [DllImport(D)] static extern IntPtr glGetString(uint n);

        public delegate uint DCreate(uint t); public delegate uint DCreateP();
        public delegate void DSource(uint s, int n, string[] src, int[] len);
        public delegate void DU(uint s); public delegate void DUU(uint a, uint b);
        public delegate void DGetiv(uint s, uint p, out int v);
        public delegate void DLog(uint s, int max, out int len, StringBuilder sb);
        public delegate int DLoc(uint p, string n);
        public delegate void D1i(int l, int v); public delegate void D1f(int l, float a);
        public delegate void D2f(int l, float a, float b); public delegate void D3f(int l, float a, float b, float c);
        public delegate void D4fv(int l, int n, float[] v);
        public delegate void DGen(int n, out uint id); public delegate void DDel(int n, ref uint id);
        public delegate void DFbTex(uint t, uint a, uint tt, uint tex, int lvl);
        public delegate void DDrawBufs(int n, uint[] b); public delegate uint DStatus(uint t);
        public delegate void DBlit(int a, int b, int c, int d, int e, int f, int g, int h, uint mask, uint filter);
        public delegate IntPtr DDxOpen(IntPtr dev); public delegate bool DDxClose(IntPtr dev);
        public delegate IntPtr DDxReg(IntPtr dev, IntPtr obj, uint name, uint type, uint access);
        public delegate bool DDxUnreg(IntPtr dev, IntPtr obj); public delegate bool DDxLock(IntPtr dev, int n, ref IntPtr obj);
        public static DStatus CheckFramebufferStatus; public static DBlit BlitFramebuffer;
        public static DDxOpen DXOpenDevice; public static DDxClose DXCloseDevice; public static DDxReg DXRegisterObject;
        public static DDxUnreg DXUnregisterObject; public static DDxLock DXLockObjects, DXUnlockObjects;

        public static void LoadInterop()
        {
            DXOpenDevice = Load<DDxOpen>("wglDXOpenDeviceNV"); DXCloseDevice = Load<DDxClose>("wglDXCloseDeviceNV");
            DXRegisterObject = Load<DDxReg>("wglDXRegisterObjectNV"); DXUnregisterObject = Load<DDxUnreg>("wglDXUnregisterObjectNV");
            DXLockObjects = Load<DDxLock>("wglDXLockObjectsNV"); DXUnlockObjects = Load<DDxLock>("wglDXUnlockObjectsNV");
        }

        public static DCreate CreateShader; public static DCreateP CreateProgram; public static DSource ShaderSource;
        public static DU CompileShader, LinkProgram, UseProgram, ActiveTexture, DeleteProgram, DeleteShader;
        public static DUU AttachShader, BindFramebuffer;
        public static DGetiv GetShaderiv, GetProgramiv; public static DLog GetShaderInfoLog, GetProgramInfoLog;
        public static DLoc GetUniformLocation; public static D1i Uniform1i; public static D1f Uniform1f;
        public static D2f Uniform2f; public static D3f Uniform3f; public static D4fv Uniform4fv;
        public static DGen GenFramebuffers; public static DDel DeleteFramebuffers;
        public static DFbTex FramebufferTexture2D; public static DDrawBufs DrawBuffers;

        static T Load<T>(string n) where T : class
        {
            IntPtr p = wglGetProcAddress(n);
            if (p == IntPtr.Zero) throw new Exception("Your graphics driver is missing " + n);
            return (T)(object)Marshal.GetDelegateForFunctionPointer(p, typeof(T));
        }

        public static IntPtr Init(IntPtr dc)
        {
            var pfd = new PIXELFORMATDESCRIPTOR();
            pfd.nSize = (ushort)Marshal.SizeOf(typeof(PIXELFORMATDESCRIPTOR)); pfd.nVersion = 1;
            pfd.dwFlags = 0x4 | 0x20 | 0x1; pfd.cColorBits = 32; // window, OpenGL, double buffered
            int f = Win.ChoosePixelFormat(dc, ref pfd);
            if (f == 0 || !Win.SetPixelFormat(dc, f, ref pfd)) throw new Exception("Could not set the pixel format");
            IntPtr rc = wglCreateContext(dc);
            if (rc == IntPtr.Zero || !wglMakeCurrent(dc, rc)) throw new Exception("Could not start OpenGL");

            CreateShader = Load<DCreate>("glCreateShader"); CreateProgram = Load<DCreateP>("glCreateProgram");
            ShaderSource = Load<DSource>("glShaderSource"); CompileShader = Load<DU>("glCompileShader");
            LinkProgram = Load<DU>("glLinkProgram"); UseProgram = Load<DU>("glUseProgram");
            ActiveTexture = Load<DU>("glActiveTexture"); DeleteProgram = Load<DU>("glDeleteProgram"); DeleteShader = Load<DU>("glDeleteShader");
            AttachShader = Load<DUU>("glAttachShader"); BindFramebuffer = Load<DUU>("glBindFramebuffer");
            GetShaderiv = Load<DGetiv>("glGetShaderiv"); GetProgramiv = Load<DGetiv>("glGetProgramiv");
            GetShaderInfoLog = Load<DLog>("glGetShaderInfoLog"); GetProgramInfoLog = Load<DLog>("glGetProgramInfoLog");
            GetUniformLocation = Load<DLoc>("glGetUniformLocation"); Uniform1i = Load<D1i>("glUniform1i");
            Uniform1f = Load<D1f>("glUniform1f"); Uniform2f = Load<D2f>("glUniform2f"); Uniform3f = Load<D3f>("glUniform3f");
            Uniform4fv = Load<D4fv>("glUniform4fv"); GenFramebuffers = Load<DGen>("glGenFramebuffers");
            DeleteFramebuffers = Load<DDel>("glDeleteFramebuffers");
            FramebufferTexture2D = Load<DFbTex>("glFramebufferTexture2D"); DrawBuffers = Load<DDrawBufs>("glDrawBuffers");
            CheckFramebufferStatus = Load<DStatus>("glCheckFramebufferStatus"); BlitFramebuffer = Load<DBlit>("glBlitFramebuffer");
            return rc;
        }

        public static string Renderer { get { return Marshal.PtrToStringAnsi(glGetString(0x1F01)); } }

        public static uint Texture(bool repeat)
        {
            uint t; glGenTextures(1, out t);
            glBindTexture(0x0DE1, t);
            glTexParameteri(0x0DE1, 0x2801, 0x2601); glTexParameteri(0x0DE1, 0x2800, 0x2601); // linear
            int wrap = repeat ? 0x2901 : 0x812F;
            glTexParameteri(0x0DE1, 0x2802, wrap); glTexParameteri(0x0DE1, 0x2803, wrap);
            return t;
        }

        static uint Compile(uint type, string src, string name)
        {
            uint s = CreateShader(type);
            ShaderSource(s, 1, new[] { src }, null);
            CompileShader(s);
            int ok; GetShaderiv(s, 0x8B81, out ok);
            if (ok == 0)
            {
                var sb = new StringBuilder(8192); int n;
                GetShaderInfoLog(s, 8192, out n, sb);
                DeleteShader(s);
                throw new Exception(name + ": " + sb);
            }
            return s;
        }

        public static uint Program(string frag, string name)
        {
            uint vs = Compile(0x8B31, "#version 330 compatibility\nvoid main(){ gl_Position = gl_Vertex; }", "vertex");
            uint fs = Compile(0x8B30, frag, name);
            uint p = CreateProgram();
            AttachShader(p, vs); AttachShader(p, fs); LinkProgram(p);
            DeleteShader(vs); DeleteShader(fs);
            int ok; GetProgramiv(p, 0x8B82, out ok);
            if (ok == 0)
            {
                var sb = new StringBuilder(8192); int n;
                GetProgramInfoLog(p, 8192, out n, sb);
                DeleteProgram(p);
                throw new Exception(name + " (link): " + sb);
            }
            return p;
        }
    }
}
