using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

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
        [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] public static extern IntPtr GetAncestor(IntPtr h, uint flag);
        [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
        [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
        [DllImport("user32.dll", SetLastError = true)] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int ht, uint flags);
        [DllImport("user32.dll", EntryPoint = "GetWindowLong")] static extern int GetWindowLong32(IntPtr h, int i);
        [DllImport("user32.dll", EntryPoint = "GetClassLongPtr")] static extern IntPtr GetClassLongPtr64(IntPtr h, int i);
        [DllImport("user32.dll", EntryPoint = "GetClassLong")] static extern uint GetClassLong32(IntPtr h, int i);
        [DllImport("user32.dll")] static extern IntPtr SendMessageTimeout(IntPtr h, uint m, IntPtr w, IntPtr l, uint flags, uint ms, out IntPtr res);
        [DllImport("user32.dll", SetLastError = true)] public static extern bool RegisterHotKey(IntPtr h, int id, uint mod, uint vk);
        [DllImport("user32.dll")] public static extern bool UnregisterHotKey(IntPtr h, int id);
        [DllImport("user32.dll")] public static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr mod, WinEventProc p, uint pid, uint tid, uint flags);
        [DllImport("user32.dll")] public static extern bool UnhookWinEvent(IntPtr h);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern uint RegisterWindowMessage(string s);
        [DllImport("user32.dll")] static extern bool SetProcessDpiAwarenessContext(IntPtr c);
        [DllImport("user32.dll")] static extern bool SetProcessDPIAware();
        [DllImport("shcore.dll")] static extern int GetDpiForMonitor(IntPtr mon, int type, out uint x, out uint y);
        [DllImport("shell32.dll")] public static extern IntPtr SHAppBarMessage(uint msg, ref APPBARDATA d);
        [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h, int a, out RECT r, int n);
        [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h, int a, out int v, int n);
        [DllImport("kernel32.dll")] static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool QueryFullProcessImageName(IntPtr h, uint flags, StringBuilder s, ref int n);

        public const int SW_HIDE = 0, SW_SHOWNOACTIVATE = 4, SW_MINIMIZE = 6, SW_SHOWMINNOACTIVE = 7, SW_SHOWNA = 8, SW_RESTORE = 9;
        public const uint SWP_NOSIZE = 1, SWP_NOMOVE = 2, SWP_NOZORDER = 4, SWP_NOACTIVATE = 0x10;
        public static readonly IntPtr TOPMOST = new IntPtr(-1), NOTOPMOST = new IntPtr(-2);

        const int GWL_STYLE = -16, GWL_EXSTYLE = -20;
        const int WS_MINIMIZEBOX = 0x20000, WS_THICKFRAME = 0x40000, WS_CAPTION = 0xC00000;
        const int WS_EX_TOPMOST = 8, WS_EX_TOOLWINDOW = 0x80, WS_EX_NOACTIVATE = 0x08000000;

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
        public static bool IsOverlay(IntPtr h)
        {
            if (!IsNoActivateTool(h)) return false;
            Rectangle r = OuterRect(h);
            foreach (MonitorData m in Monitors()) if (r.Contains(m.Bounds)) return true;
            return false;
        }

        public static bool IsToolWindow(IntPtr h) { return (Ex(h) & WS_EX_TOOLWINDOW) != 0; }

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
