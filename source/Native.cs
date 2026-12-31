using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace WindowDock
{
    [StructLayout(LayoutKind.Sequential)]
    public struct RECT
    {
        public int Left, Top, Right, Bottom;
        public Rectangle ToRectangle() { return Rectangle.FromLTRB(Left, Top, Right, Bottom); }
    }

    public static class Native
    {
        public delegate bool EnumProc(IntPtr h, IntPtr l);
        public delegate bool MonitorProc(IntPtr mon, IntPtr dc, ref RECT r, IntPtr l);
        public delegate void WinEventProc(IntPtr hook, uint ev, IntPtr h, int idObject, int idChild, uint thread, uint time);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct MONITORINFOEX
        {
            public int cbSize;
            public RECT rcMonitor;
            public RECT rcWork;
            public uint dwFlags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string szDevice;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct APPBARDATA
        {
            public int cbSize;
            public IntPtr hWnd;
            public uint uCallbackMessage;
            public uint uEdge;
            public RECT rc;
            public IntPtr lParam;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct THREAD_INFO
        {
            public int cbSize, flags;
            public IntPtr active, focus, capture, menuOwner, moveSize, caret;
            public RECT rcCaret;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct THUMBNAIL
        {
            public int dwFlags;
            public RECT rcDestination, rcSource;
            public byte opacity;
            [MarshalAs(UnmanagedType.Bool)] public bool fVisible;
            [MarshalAs(UnmanagedType.Bool)] public bool fSourceClientAreaOnly;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct PROCESSENTRY32
        {
            public int dwSize;
            public uint cntUsage, th32ProcessID;
            public IntPtr th32DefaultHeapID;
            public uint th32ModuleID, cntThreads, th32ParentProcessID;
            public int pcPriClassBase;
            public uint dwFlags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szExeFile;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct CONSOLE_INFO
        {
            public short Width, Height, CursorX, CursorY;
            public ushort Attributes;
            public short Left, Top, Right, Bottom, MaxWidth, MaxHeight;
        }

        [ComImport, Guid("56FDF342-FD6D-11d0-958A-006097C9A090"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface ITaskbarList
        {
            void HrInit();
            void AddTab(IntPtr h);
            void DeleteTab(IntPtr h);
        }

        [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc p, IntPtr l);
        [DllImport("user32.dll")] public static extern bool EnumDisplayMonitors(IntPtr dc, IntPtr clip, MonitorProc p, IntPtr l);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern bool GetMonitorInfo(IntPtr mon, ref MONITORINFOEX mi);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder s, int n);
        [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr h);
        [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr h);
        [DllImport("user32.dll")] public static extern bool IsZoomed(IntPtr h);
        [DllImport("user32.dll")] public static extern bool IsHungAppWindow(IntPtr h);
        [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int cmd);
        [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
        [DllImport("user32.dll")] public static extern bool AllowSetForegroundWindow(int pid);
        [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] public static extern IntPtr GetAncestor(IntPtr h, uint flag);
        [DllImport("user32.dll")] public static extern IntPtr GetWindow(IntPtr h, uint cmd);
        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] static extern IntPtr SetWindowLongPtr(IntPtr h, int index, IntPtr value);
        [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
        [DllImport("user32.dll")] static extern bool GetClientRect(IntPtr h, out RECT r);
        [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
        [DllImport("user32.dll")] static extern bool GetGUIThreadInfo(uint thread, ref THREAD_INFO info);
        [DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);
        [DllImport("user32.dll", SetLastError = true)] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int ht, uint flags);
        [DllImport("user32.dll", EntryPoint = "GetWindowLong")] static extern int GetWindowLong32(IntPtr h, int i);
        [DllImport("user32.dll", EntryPoint = "GetClassLongPtr")] static extern IntPtr GetClassLongPtr64(IntPtr h, int i);
        [DllImport("user32.dll", EntryPoint = "GetClassLong")] static extern uint GetClassLong32(IntPtr h, int i);
        [DllImport("user32.dll")] static extern IntPtr SendMessageTimeout(IntPtr h, uint m, IntPtr w, IntPtr l, uint flags, uint ms, out IntPtr res);
        [DllImport("user32.dll", SetLastError = true)] public static extern bool RegisterHotKey(IntPtr h, int id, uint mod, uint vk);
        [DllImport("user32.dll")] public static extern bool UnregisterHotKey(IntPtr h, int id);
        [DllImport("user32.dll")] public static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr mod, WinEventProc p, uint pid, uint tid, uint flags);
        [DllImport("user32.dll")] public static extern bool UnhookWinEvent(IntPtr h);
        [DllImport("user32.dll")] public static extern bool RegisterShellHookWindow(IntPtr h);
        [DllImport("user32.dll")] public static extern bool DeregisterShellHookWindow(IntPtr h);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern uint RegisterWindowMessage(string s);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindow(string cls, string title);
        [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h, uint m, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] static extern bool SetProcessDpiAwarenessContext(IntPtr c);
        [DllImport("user32.dll")] static extern bool SetProcessDPIAware();
        [DllImport("shcore.dll")] static extern int GetDpiForMonitor(IntPtr mon, int type, out uint x, out uint y);
        [DllImport("shell32.dll")] public static extern IntPtr SHAppBarMessage(uint msg, ref APPBARDATA d);
        [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h, int a, out RECT r, int n);
        [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h, int a, out int v, int n);
        [DllImport("dwmapi.dll")] static extern int DwmRegisterThumbnail(IntPtr on, IntPtr of, out IntPtr thumb);
        [DllImport("dwmapi.dll")] static extern int DwmUnregisterThumbnail(IntPtr thumb);
        [DllImport("dwmapi.dll")] static extern int DwmQueryThumbnailSourceSize(IntPtr thumb, out Size size);
        [DllImport("dwmapi.dll")] static extern int DwmUpdateThumbnailProperties(IntPtr thumb, ref THUMBNAIL p);
        [DllImport("kernel32.dll")] static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool QueryFullProcessImageName(IntPtr h, uint flags, StringBuilder s, ref int n);
        [DllImport("kernel32.dll")] static extern bool GetProcessTimes(IntPtr h, out long created, out long exited, out long kernel, out long user);
        [DllImport("ntdll.dll")] static extern int NtQueryInformationProcess(IntPtr h, int what, IntPtr to, int size, out int needed);
        [DllImport("kernel32.dll")] static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint pid);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "Process32FirstW")] static extern bool Process32First(IntPtr snap, ref PROCESSENTRY32 e);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "Process32NextW")] static extern bool Process32Next(IntPtr snap, ref PROCESSENTRY32 e);
        [DllImport("kernel32.dll")] static extern bool FreeConsole();
        [DllImport("kernel32.dll")] static extern bool AttachConsole(uint pid);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "CreateFileW")] static extern IntPtr CreateFile(string name, uint access, uint share, IntPtr security, uint how, uint flags, IntPtr template);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetConsoleTitleW")] static extern uint GetConsoleTitle(StringBuilder s, uint n);
        [DllImport("kernel32.dll")] static extern bool GetConsoleScreenBufferInfo(IntPtr h, out CONSOLE_INFO info);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "ReadConsoleOutputCharacterW")] static extern bool ReadConsoleOutputCharacter(IntPtr h, [Out] char[] to, uint n, uint at, out uint read);

        public const int SW_HIDE = 0, SW_SHOWNOACTIVATE = 4, SW_SHOW = 5, SW_MINIMIZE = 6, SW_SHOWMINNOACTIVE = 7, SW_SHOWNA = 8, SW_RESTORE = 9;
        public const uint SWP_NOSIZE = 1, SWP_NOMOVE = 2, SWP_NOZORDER = 4, SWP_NOACTIVATE = 0x10, SWP_SHOWWINDOW = 0x40, SWP_NOOWNERZORDER = 0x200;
        public static readonly IntPtr TOPMOST = new IntPtr(-1), NOTOPMOST = new IntPtr(-2);

        const int GWL_STYLE = -16, GWL_EXSTYLE = -20;
        const int WS_MINIMIZEBOX = 0x20000, WS_THICKFRAME = 0x40000, WS_CAPTION = 0xC00000;
        const int WS_EX_TOPMOST = 8, WS_EX_TOOLWINDOW = 0x80, WS_EX_APPWINDOW = 0x40000, WS_EX_NOACTIVATE = 0x08000000;

        public static string Title(IntPtr h) { var s = new StringBuilder(512); GetWindowText(h, s, s.Capacity); return s.ToString(); }
        public static string Class(IntPtr h) { var s = new StringBuilder(256); GetClassName(h, s, s.Capacity); return s.ToString(); }
        static int Ex(IntPtr h) { return GetWindowLong32(h, GWL_EXSTYLE); }
        static int Style(IntPtr h) { return GetWindowLong32(h, GWL_STYLE); }
        public static bool Resizable(IntPtr h) { return (Style(h) & WS_THICKFRAME) != 0; }
        // A bare popup that draws its own edges. It can be resized by us, though not by the user.
        public static bool Frameless(IntPtr h) { return (Style(h) & (WS_CAPTION | WS_THICKFRAME)) == 0; }
        public static bool TopMost(IntPtr h) { return (Ex(h) & WS_EX_TOPMOST) != 0; }

        // A window without a minimise box or a taskbar button would shrink to a
        // stray stub if minimised, so those are hidden outright instead.
        public static bool CanMinimize(IntPtr h)
        {
            return (Style(h) & WS_MINIMIZEBOX) != 0 && (Ex(h) & WS_EX_TOOLWINDOW) == 0;
        }

        // Small app popups can look the same as system overlays, except that
        // overlays cover a whole screen.
        public static bool IsOverlay(IntPtr h, IEnumerable<Rectangle> screens)
        {
            if (!IsNoActivateTool(h)) return false;
            Rectangle r = OuterRect(h);
            foreach (Rectangle s in screens) if (r.Contains(s)) return true;
            return false;
        }

        // The window of a video or game that fills this screen, if that is what the user sees there. One stays in view
        // while the user works on another screen, and when something small shows on top of it.
        public static IntPtr FullScreen(Rectangle screen, uint own)
        {
            IntPtr front = GetAncestor(GetForegroundWindow(), 2), found = IntPtr.Zero;
            if (front != IntPtr.Zero && IsWindowVisible(front) && !IsIconic(front) && Pid(front) != own && !IsShell(front))
            {
                if (Fills(front, screen)) return front;
                if (!Extra(front) && On(front, screen)) return IntPtr.Zero;
            }
            EnumWindows(delegate(IntPtr h, IntPtr l)
            {
                if (!IsWindowVisible(h) || IsIconic(h) || Extra(h) || Pid(h) == own || Cloaked(h) || IsShell(h) || !On(h, screen)) return true;
                if (Fills(h, screen)) found = h;
                return false;   // the first one is what the user sees
            }, IntPtr.Zero);
            return found;
        }

        // What floats over other windows, such as a popup or an overlay.
        static bool Extra(IntPtr h) { return (Ex(h) & (WS_EX_TOPMOST | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | 0x20)) != 0; }

        static bool IsShell(IntPtr h)
        {
            string c = Class(h);
            return c == "Progman" || c == "WorkerW" || c.StartsWith("Shell_") || c == "Windows.UI.Core.CoreWindow" || c == "XamlExplorerHostIslandWindow";
        }

        // A maximised window has a caption, and can stick out a little.
        public static bool Fills(IntPtr h, Rectangle screen)
        {
            return OuterRect(h).Contains(screen) && !(IsZoomed(h) && (Style(h) & WS_CAPTION) == WS_CAPTION);
        }

        // Not one on the next screen whose edge sticks out.
        static bool On(IntPtr h, Rectangle screen)
        {
            Rectangle r = Rectangle.Intersect(OuterRect(h), screen);
            return r.Width > 20 && r.Height > 20;
        }

        public static bool IsToolWindow(IntPtr h) { return (Ex(h) & WS_EX_TOOLWINDOW) != 0; }

        // Whether Windows gives this window a button on its taskbar.
        public static bool HasTab(IntPtr h)
        {
            int e = Ex(h);
            return (e & WS_EX_APPWINDOW) != 0 || (e & (WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE)) == 0 && (GetWindow(h, 4) == IntPtr.Zero || HasOwner(h));
        }

        static ITaskbarList taskbar;

        // A hidden window for another one to belong to. Windows gives those no button, but leaves them
        // in Alt+Tab. Two windows that belong together share their input, and wait for each other when
        // one hangs. So each has an owner to itself, on a thread that does nothing else.
        class Owner
        {
            public IntPtr Handle;
            Form form;

            public Owner()
            {
                var ready = new ManualResetEvent(false);
                var t = new Thread(delegate()
                {
                    try { form = new Form(); Handle = form.Handle; }
                    finally { ready.Set(); }
                    Application.Run();
                }) { IsBackground = true };
                t.SetApartmentState(ApartmentState.STA);
                t.Start();
                ready.WaitOne();
            }

            public void End() { form.BeginInvoke(new Action(delegate { form.Dispose(); Application.ExitThread(); })); }
        }

        static readonly Dictionary<IntPtr, Owner> owners = new Dictionary<IntPtr, Owner>();

        public static bool HasOwner(IntPtr h) { Owner o; return owners.TryGetValue(h, out o) && GetWindow(h, 4) == o.Handle; }

        // Takes the button away without touching Alt+Tab. A window that asks for a button of its own
        // accord gets it back when it is shown again, and loses it when it is given its owner anew.
        // False if that can't be done, as for a window of an administrator, or one that has an owner.
        public static bool GiveOwner(IntPtr h)
        {
            Owner o;
            bool has = HasOwner(h);
            if (has && (Ex(h) & WS_EX_APPWINDOW) == 0) return true;
            if (!has && GetWindow(h, 4) != IntPtr.Zero) return false;
            if (!owners.TryGetValue(h, out o)) owners[h] = o = new Owner();
            if (has) SetWindowLongPtr(h, -8, IntPtr.Zero);
            SetWindowPos(o.Handle, new IntPtr(1), 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);   // at the back, where it is in no one's way
            SetWindowLongPtr(h, -8, o.Handle);
            if (HasOwner(h)) return true;
            TakeOwner(h);
            return false;
        }

        public static void TakeOwner(IntPtr h)
        {
            Owner o;
            if (!owners.TryGetValue(h, out o)) return;
            if (HasOwner(h)) SetWindowLongPtr(h, -8, IntPtr.Zero);
            if (HasOwner(h)) return;   // a window goes when its owner does
            owners.Remove(h);
            o.End();
        }

        // Minimised, a window with an owner is left as a small title bar above the taskbar. This puts
        // it where Windows keeps the other ones.
        public static void Tuck(IntPtr h)
        {
            if (HasOwner(h) && IsIconic(h) && OuterRect(h).Left > -20000) SetWindowPos(h, IntPtr.Zero, -32000, -32000, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_NOOWNERZORDER);
        }

        // Adds or removes that button. Without one the window isn't in Alt+Tab either.
        public static void SetTab(IntPtr h, bool on)
        {
            try
            {
                if (taskbar == null)
                {
                    taskbar = (ITaskbarList)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("56FDF344-FD6D-11d0-958A-006097C9A090")));
                    taskbar.HrInit();
                }
                if (on) taskbar.AddTab(h); else taskbar.DeleteTab(h);
            }
            catch (Exception) { taskbar = null; }   // no taskbar just now, as when Explorer restarts
        }

        public static void ForgetTaskbar() { taskbar = null; }

        static bool IsNoActivateTool(IntPtr h)
        {
            int e = Ex(h);
            return (e & WS_EX_TOOLWINDOW) != 0 && (e & WS_EX_NOACTIVATE) != 0;
        }

        // Windows does not let a normal program move the windows of one running as
        // administrator. This asks for a change that does nothing, to see if it is refused.
        public static bool Locked(IntPtr h)
        {
            return !SetWindowPos(h, IntPtr.Zero, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE)
                && Marshal.GetLastWin32Error() == 5;
        }

        public static bool Cloaked(IntPtr h)
        {
            int v;
            try { return DwmGetWindowAttribute(h, 14, out v, 4) == 0 && v != 0; }
            catch (Exception) { return false; }
        }

        public static uint Pid(IntPtr h) { uint p; GetWindowThreadProcessId(h, out p); return p; }

        // Whether the first of two windows is in front of the other one.
        public static bool IsAbove(IntPtr h, IntPtr other)
        {
            for (int n = 0; h != IntPtr.Zero && n < 10000; n++, h = GetWindow(h, 2)) if (h == other) return n > 0;
            return false;
        }

        public static bool MouseDown() { return GetAsyncKeyState(1) < 0 || GetAsyncKeyState(2) < 0; }

        // Whether the user is moving this window or changing its size, with the mouse or the keys.
        public static bool Dragged(IntPtr h)
        {
            if (!IsWindow(h)) return false;
            if (MouseDown()) return true;
            uint pid;
            var info = new THREAD_INFO();
            info.cbSize = Marshal.SizeOf(typeof(THREAD_INFO));
            return GetGUIThreadInfo(GetWindowThreadProcessId(h, out pid), ref info) && (info.flags & 2) != 0;
        }

        public static Rectangle OuterRect(IntPtr h) { RECT r; GetWindowRect(h, out r); return r.ToRectangle(); }

        // What the eye sees, without the invisible resize borders of Windows 10 and 11.
        public static Rectangle FrameRect(IntPtr h)
        {
            RECT r;
            try
            {
                if (DwmGetWindowAttribute(h, 9, out r, Marshal.SizeOf(typeof(RECT))) == 0 && r.Right > r.Left) return r.ToRectangle();
            }
            catch (Exception) { }
            return OuterRect(h);
        }

        public static string ProcessPath(uint pid)
        {
            IntPtr p = OpenProcess(0x1000, false, pid);
            if (p == IntPtr.Zero) return "";
            try
            {
                var s = new StringBuilder(1024);
                int n = s.Capacity;
                return QueryFullProcessImageName(p, 0, s, ref n) ? s.ToString() : "";
            }
            finally { CloseHandle(p); }
        }

        // What a process was started with, or "" if Windows won't tell. It can hold passwords, so don't keep it.
        public static string CommandLine(uint pid)
        {
            const int CommandLineInformation = 60;
            IntPtr p = OpenProcess(0x1000, false, pid), to = IntPtr.Zero;
            if (p == IntPtr.Zero) return "";
            try
            {
                int size;
                NtQueryInformationProcess(p, CommandLineInformation, IntPtr.Zero, 0, out size);
                if (size <= 0) return "";
                to = Marshal.AllocHGlobal(size);
                if (NtQueryInformationProcess(p, CommandLineInformation, to, size, out size) != 0) return "";
                // The length in bytes, then where the text is, just behind.
                return Marshal.PtrToStringUni(Marshal.ReadIntPtr(to, IntPtr.Size), (ushort)Marshal.ReadInt16(to) / 2);
            }
            finally
            {
                Marshal.FreeHGlobal(to);
                CloseHandle(p);
            }
        }

        // When a process started, to tell a child from a stranger whose dead parent had the same number.
        public static long Started(uint pid)
        {
            IntPtr p = OpenProcess(0x1000, false, pid);
            if (p == IntPtr.Zero) return 0;
            long created, other;
            try { return GetProcessTimes(p, out created, out other, out other, out other) ? created : 0; }
            finally { CloseHandle(p); }
        }

        public class ProcessData { public uint Pid, Parent; public string Name; }

        public static List<ProcessData> Processes()
        {
            var list = new List<ProcessData>();
            IntPtr snap = CreateToolhelp32Snapshot(2, 0);
            if (snap == new IntPtr(-1)) return list;
            try
            {
                var e = new PROCESSENTRY32();
                e.dwSize = Marshal.SizeOf(typeof(PROCESSENTRY32));
                for (bool more = Process32First(snap, ref e); more; more = Process32Next(snap, ref e))
                    list.Add(new ProcessData { Pid = e.th32ProcessID, Parent = e.th32ParentProcessID, Name = e.szExeFile });
            }
            finally { CloseHandle(snap); }
            return list;
        }

        // The shells in each open terminal window. Every tab has an invisible window
        // that belongs to its shell and is owned by the window the tab is in.
        public static Dictionary<IntPtr, List<uint>> TerminalTabs()
        {
            var tabs = new Dictionary<IntPtr, List<uint>>();
            EnumWindows(delegate(IntPtr h, IntPtr l)
            {
                IntPtr owner = Class(h) == "PseudoConsoleWindow" ? GetWindow(h, 4) : IntPtr.Zero;
                if (owner == IntPtr.Zero) return true;
                if (!tabs.ContainsKey(owner)) tabs[owner] = new List<uint>();
                tabs[owner].Add(Pid(h));
                return true;
            }, IntPtr.Zero);
            return tabs;
        }

        // The title of a console and the lines now in its window. It joins that
        // console for a moment, so only the short-lived reader process may call this.
        public static List<string> ReadConsole(uint pid)
        {
            FreeConsole();
            if (!AttachConsole(pid)) return null;
            IntPtr h = CreateFile("CONOUT$", 0xC0000000, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
            try
            {
                CONSOLE_INFO c;
                if (h == new IntPtr(-1) || !GetConsoleScreenBufferInfo(h, out c)) return null;
                var title = new StringBuilder(1024);
                GetConsoleTitle(title, (uint)title.Capacity);
                var lines = new List<string> { title.ToString() };
                for (int y = c.Top; y <= c.Bottom; y++)
                {
                    var row = new char[c.Width];
                    uint n;
                    ReadConsoleOutputCharacter(h, row, (uint)row.Length, (uint)y << 16, out n);
                    lines.Add(new string(row, 0, (int)n).Replace('\0', ' ').TrimEnd());
                }
                return lines;
            }
            finally
            {
                if (h != new IntPtr(-1)) CloseHandle(h);
                FreeConsole();
            }
        }

        // A live picture of one window, drawn by Windows on another. For a window
        // that is minimised or hidden it shows what was last in it.
        public static IntPtr StartPicture(IntPtr on, IntPtr of)
        {
            IntPtr t;
            try { return DwmRegisterThumbnail(on, of, out t) == 0 ? t : IntPtr.Zero; }
            catch (Exception) { return IntPtr.Zero; }
        }

        public static Size PictureSize(IntPtr t)
        {
            Size size;
            return t != IntPtr.Zero && DwmQueryThumbnailSourceSize(t, out size) == 0 ? size : Size.Empty;
        }

        // part is what to show of the inside of the window, in its own pixels; nothing for all of it.
        public static void PlacePicture(IntPtr t, Rectangle r, Rectangle? part = null)
        {
            var p = new THUMBNAIL { dwFlags = 1 | 4 | 8, opacity = 255, fVisible = true };
            if (part != null)
            {
                p.dwFlags |= 2 | 16;
                p.fSourceClientAreaOnly = true;
                p.rcSource = new RECT { Left = part.Value.Left, Top = part.Value.Top, Right = part.Value.Right, Bottom = part.Value.Bottom };
            }
            p.rcDestination = new RECT { Left = r.Left, Top = r.Top, Right = r.Right, Bottom = r.Bottom };
            DwmUpdateThumbnailProperties(t, ref p);
        }

        public static Size InsideOf(IntPtr h) { RECT r; return GetClientRect(h, out r) ? new Size(r.Right, r.Bottom) : Size.Empty; }

        public static void StopPicture(IntPtr t) { if (t != IntPtr.Zero) DwmUnregisterThumbnail(t); }

        static readonly Dictionary<string, string> products = new Dictionary<string, string>();

        // What a program says it belongs to, as in the details of its file.
        public static string Product(string exe)
        {
            string name;
            if (products.TryGetValue(exe ?? "", out name)) return name;
            try { name = System.Diagnostics.FileVersionInfo.GetVersionInfo(exe).ProductName; }
            catch (Exception) { }   // not there, or not for us to read
            return products[exe ?? ""] = (name ?? "").Trim();
        }

        public static Bitmap WindowIcon(IntPtr h, string exe)
        {
            IntPtr icon = IntPtr.Zero;
            if (h != IntPtr.Zero && IsWindow(h))
            {
                foreach (int kind in new[] { 1, 2, 0 })
                {
                    SendMessageTimeout(h, 0x7F, new IntPtr(kind), IntPtr.Zero, 2, 150, out icon);
                    if (icon != IntPtr.Zero) break;
                }
                if (icon == IntPtr.Zero) icon = IntPtr.Size == 8 ? GetClassLongPtr64(h, -14) : new IntPtr((int)GetClassLong32(h, -14));
            }
            try
            {
                if (icon != IntPtr.Zero) using (Icon i = Icon.FromHandle(icon)) return i.ToBitmap();
                if (!string.IsNullOrEmpty(exe) && File.Exists(exe)) using (Icon i = Icon.ExtractAssociatedIcon(exe)) return i.ToBitmap();
            }
            catch (Exception) { }
            return null;
        }

        // The same but for some smoothing.
        public static bool SamePicture(Bitmap a, Bitmap b)
        {
            if (a == null || b == null || a.Size != b.Size) return false;
            long off = 0;
            for (int y = 0; y < a.Height; y++)
                for (int x = 0; x < a.Width; x++)
                {
                    Color c = a.GetPixel(x, y), d = b.GetPixel(x, y);
                    off += Math.Abs(c.A - d.A) + Math.Abs(c.R * c.A - d.R * d.A) / 255 + Math.Abs(c.G * c.A - d.G * d.A) / 255 + Math.Abs(c.B * c.A - d.B * d.A) / 255;
                }
            return off <= 8L * a.Width * a.Height;
        }

        public static void MakeDpiAware()
        {
            try { if (SetProcessDpiAwarenessContext(new IntPtr(-4))) return; } catch (EntryPointNotFoundException) { }
            try { SetProcessDPIAware(); } catch (EntryPointNotFoundException) { }
        }

        public static float Scale(IntPtr monitor)
        {
            uint x, y;
            try { if (GetDpiForMonitor(monitor, 0, out x, out y) == 0 && x > 0) return x / 96f; }
            catch (Exception) { }
            return 1f;
        }

        public class MonitorData { public IntPtr Handle; public string Device; public Rectangle Bounds, Work; }

        public static List<MonitorData> Monitors()
        {
            var list = new List<MonitorData>();
            EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, delegate(IntPtr m, IntPtr dc, ref RECT r, IntPtr l)
            {
                var mi = new MONITORINFOEX();
                mi.cbSize = Marshal.SizeOf(typeof(MONITORINFOEX));
                if (GetMonitorInfo(m, ref mi))
                    list.Add(new MonitorData { Handle = m, Device = mi.szDevice, Bounds = mi.rcMonitor.ToRectangle(), Work = mi.rcWork.ToRectangle() });
                return true;
            }, IntPtr.Zero);
            return list;
        }
    }
}
