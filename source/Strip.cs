using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: AssemblyTitle("Window Dock")]
[assembly: AssemblyProduct("Window Dock")]
[assembly: AssemblyVersion("1.0.0.0")]
[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8")]

namespace WindowDock
{
    static class Program
    {
        public static readonly bool IsAdmin = new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);

        // After a restart as administrator, waits for the previous copy to finish.
        static bool Acquire(Mutex one)
        {
            try { return one.WaitOne(10000); }
            catch (AbandonedMutexException) { return true; }
        }

        [STAThread]
        static void Main(string[] args)
        {
            bool first;
            using (var one = new Mutex(true, "WindowDock.SingleInstance", out first))
            {
                if (!first && !(args.Contains("--wait") && Acquire(one))) return;
                Native.MakeDpiAware();
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "WindowDock");
                Application.ThreadException += (o, e) => File.AppendAllText(Path.Combine(dir, "errors.log"), DateTime.Now + " " + e.Exception + Environment.NewLine);
                Application.Run(new Strip(new Dock(dir)));
            }
        }
    }

    // The slim bar at the edge of the screen: one button per docked window.
    class Strip : Form
    {
        class Hit { public Rectangle Bounds; public Item Item; public bool IsTop; public Action Click; public string Tip; }

        class Gap { public int At; public Slot Slot; public Item Before; }

        static readonly Color Back = Color.FromArgb(28, 30, 34), Text1 = Color.FromArgb(230, 232, 236),
            Text2 = Color.FromArgb(150, 155, 164), Hover = Color.FromArgb(52, 56, 64), Accent = Color.FromArgb(86, 156, 255);

        const int WM_HOTKEY = 0x312, WM_DISPLAYCHANGE = 0x7E, WM_MOUSEACTIVATE = 0x21, APPBAR = 0x401;
        const uint CTRL_ALT = 0x4003;   // plus no-repeat
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

        readonly Dock dock;
        readonly List<Hit> hits = new List<Hit>();
        readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer { Interval = 1000 };
        readonly System.Windows.Forms.Timer follow = new System.Windows.Forms.Timer { Interval = 60 };   // shows where a window dragged over the bar would go
        readonly ToolTip tip = new ToolTip { InitialDelay = 350, ShowAlways = true };
        readonly NotifyIcon tray = new NotifyIcon { Text = "Window Dock", Visible = true };
        readonly Native.WinEventProc moveHook, openHook;   // held here so they are not garbage collected
        IntPtr foreground, restored;
        readonly uint taskbarCreated = Native.RegisterWindowMessage("TaskbarCreated");
        static readonly Slot[] Order = { Slot.Left, Slot.Right, Slot.Side, Slot.Top };
        IntPtr hook;
        Hit hot;
        readonly List<Gap> gaps = new List<Gap>();
        Item pressed;      // the button held down, and whether it is being dragged
        Point pressedAt;
        bool moving;
        Gap landing;
        float scale = 1;
        bool barred, placing;

        public Strip(Dock d)
        {
            dock = d;
            FormBorderStyle = FormBorderStyle.None;
            AutoScaleMode = AutoScaleMode.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            TopMost = true;
            DoubleBuffered = true;
            BackColor = Back;
            Text = "Window Dock";
            Icon = MakeIcon();
            tray.Icon = Icon;
            tray.MouseUp += delegate { ShowMenu(MainMenu(), Cursor.Position); };
            moveHook = OnMoveSize;
            openHook = OnOpened;
            dock.Changed += Invalidate;
            dock.Arranged += delegate { if (!dock.BarBounds.IsEmpty) DropBar(); };
            dock.Notice += s => tray.ShowBalloonTip(4000, "Window Dock", s, ToolTipIcon.Info);
            timer.Tick += delegate { dock.Refresh(); };
            follow.Tick += delegate
            {
                Gap on = Bounds.Contains(Cursor.Position) ? GapAt(PointToClient(Cursor.Position)) : null;
                if ((on == null) != (landing == null) || on != null && on.At != landing.At) { landing = on; Invalidate(); }
            };
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override CreateParams CreateParams
        {
            get { CreateParams p = base.CreateParams; p.ExStyle |= 0x80 | 0x08000000; return p; }   // tool window, never takes focus
        }

        int S(int v) { return (int)Math.Round(v * scale); }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            PlaceBar();
            RegisterKeys();
            hook = Native.SetWinEventHook(0x0A, 0x0B, IntPtr.Zero, moveHook, 0, 0, 2);
            foreground = Native.SetWinEventHook(0x03, 0x03, IntPtr.Zero, openHook, 0, 0, 2);
            restored = Native.SetWinEventHook(0x17, 0x17, IntPtr.Zero, openHook, 0, 0, 2);
            dock.Refresh();
            timer.Start();
            if (dock.Settings.Items.Count == 0) BeginInvoke(new Action(Choose));
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            timer.Stop();
            Native.UnhookWinEvent(hook);
            Native.UnhookWinEvent(foreground);
            Native.UnhookWinEvent(restored);
            for (int i = 1; i <= 18; i++) Native.UnregisterHotKey(Handle, i);
            dock.Release();
            Unbar();
            tray.Visible = false;
            base.OnFormClosing(e);
        }

        // ---- reserving the edge of the screen, as the taskbar does ----

        Native.APPBARDATA Bar()
        {
            return new Native.APPBARDATA { cbSize = Marshal.SizeOf(typeof(Native.APPBARDATA)), hWnd = Handle, uCallbackMessage = APPBAR };
        }

        void Unbar()
        {
            Native.APPBARDATA d = Bar();
            if (barred) Native.SHAppBarMessage(1, ref d);
            barred = false;
        }

        void DropBar()
        {
            Rectangle r = dock.BarBounds;
            int down = r.IsEmpty ? 0 : Math.Max(0, dock.Monitor.Work.Top + dock.BarDrop - r.Top);
            if (dock.BarDrop == 0) down = 0;
            Bounds = new Rectangle(r.Left, r.Top + down, r.Width, r.Height - down);
        }

        void PlaceBar()
        {
            if (placing) return;
            placing = true;
            try
            {
                Native.MonitorData mon = dock.Monitor;
                scale = Native.Scale(mon.Handle);
                bool top = dock.Settings.BarOnTop, left = dock.Settings.DockOnLeft;
                int w = S(top ? 60 : 68);
                Native.APPBARDATA d = Bar();
                if (!barred) barred = Native.SHAppBarMessage(0, ref d) != IntPtr.Zero;
                d.uEdge = top ? 1u : left ? 0u : 2u;
                if (top) d.rc = new RECT { Left = mon.Bounds.Left, Top = mon.Bounds.Top, Right = mon.Bounds.Right, Bottom = mon.Bounds.Top + w };
                else d.rc = new RECT { Left = left ? mon.Bounds.Left : mon.Bounds.Right - w, Top = mon.Bounds.Top, Right = left ? mon.Bounds.Left + w : mon.Bounds.Right, Bottom = mon.Bounds.Bottom };
                if (barred)
                {
                    Native.SHAppBarMessage(2, ref d);
                    if (top) d.rc.Bottom = d.rc.Top + w;
                    else if (left) d.rc.Right = d.rc.Left + w; else d.rc.Left = d.rc.Right - w;
                    Native.SHAppBarMessage(3, ref d);
                }
                dock.BarBounds = d.rc.ToRectangle();
                dock.Settings.BarWidth = top ? 0 : dock.BarBounds.Width;
                DropBar();
            }
            finally { placing = false; }
            Invalidate();
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_MOUSEACTIVATE) { m.Result = new IntPtr(3); return; }
            if (m.Msg == WM_HOTKEY) { OnKey(m.WParam.ToInt32()); return; }
            if (m.Msg == APPBAR && IsHandleCreated)
            {
                int what = m.WParam.ToInt32();
                if (what == 1) Later(PlaceBar);
                if (what == 2)
                {
                    // Step out of the way of full-screen video and games.
                    if (m.LParam != IntPtr.Zero) { TopMost = false; SendToBack(); } else TopMost = true;
                }
                return;
            }
            base.WndProc(ref m);
            if (m.Msg == WM_DISPLAYCHANGE) Later(delegate { PlaceBar(); dock.Arrange(); });
            if (m.Msg == (int)taskbarCreated && taskbarCreated != 0) { barred = false; Later(PlaceBar); }
        }

        void Later(Action a) { if (IsHandleCreated && !IsDisposed) BeginInvoke(a); }

        // ---- keyboard and mouse ----

        void RegisterKeys()
        {
            var failed = new List<string>();
            for (int i = 1; i <= 9; i++) if (!Native.RegisterHotKey(Handle, i, CTRL_ALT, (uint)('0' + i))) failed.Add(i.ToString());
            if (!Native.RegisterHotKey(Handle, 10, CTRL_ALT, 'D')) failed.Add("D");
            if (!Native.RegisterHotKey(Handle, 11, CTRL_ALT, 0x25)) failed.Add("Left");
            if (!Native.RegisterHotKey(Handle, 12, CTRL_ALT, 0x27)) failed.Add("Right");
            if (!Native.RegisterHotKey(Handle, 13, CTRL_ALT, 0x28)) failed.Add("Down");
            if (!Native.RegisterHotKey(Handle, 14, CTRL_ALT, 'B')) failed.Add("B");
            if (!Native.RegisterHotKey(Handle, 15, CTRL_ALT, 0x26)) failed.Add("Up");
            if (!Native.RegisterHotKey(Handle, 16, CTRL_ALT, 'T')) failed.Add("T");
            if (!Native.RegisterHotKey(Handle, 17, CTRL_ALT, 0xC0)) failed.Add("`");
            if (!Native.RegisterHotKey(Handle, 18, CTRL_ALT, 'F')) failed.Add("F");
            if (failed.Count > 0) tray.ShowBalloonTip(5000, "Window Dock", "Another program already uses Ctrl+Alt with: " + string.Join(", ", failed) + ". The dock's buttons still work.", ToolTipIcon.Warning);
        }

        void OnKey(int id)
        {
            if (id <= 9)
            {
                Item i = dock.In(Slot.Side).Concat(dock.In(Slot.Top)).Skip(id - 1).FirstOrDefault();
                if (i != null) dock.Toggle(i, false);
            }
            else if (id == 10) dock.TogglePanel(Slot.Side);
            else if (id == 16) dock.TogglePanel(Slot.Top);
            else if (id == 18) dock.FullActive();
            else if (id == 17) dock.Flick();
            else if (id == 14) dock.FavourActive();
            else dock.SendActive(id == 11 ? Slot.Left : id == 12 ? Slot.Right : id == 15 ? Slot.Top : Slot.Side);
        }

        // Something came to the front, or back from being minimised.
        void OnOpened(IntPtr hk, uint ev, IntPtr h, int obj, int child, uint thread, uint time)
        {
            if (obj == 0 && h != IntPtr.Zero && h != Handle) Later(delegate { dock.Opened(h); });
        }

        void OnMoveSize(IntPtr hk, uint ev, IntPtr h, int obj, int child, uint thread, uint time)
        {
            if (obj != 0 || h == Handle) return;
            if (ev == 0x0A) { dock.DragStarted(h); Later(follow.Start); }
            else
            {
                Point p = Cursor.Position;
                bool shift = (ModifierKeys & Keys.Shift) != 0;
                Later(delegate
                {
                    follow.Stop();
                    landing = null;
                    Gap on = Bounds.Contains(p) ? GapAt(PointToClient(p)) : null;
                    dock.DragEnded(h, p, shift, on == null ? (Slot?)null : on.Slot, on == null ? null : on.Before);
                    Invalidate();
                });
            }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            Hit h = hits.FirstOrDefault(x => x.Bounds.Contains(e.Location));
            pressed = e.Button == MouseButtons.Left && h != null ? h.Item : null;
            pressedAt = e.Location;
        }

        // Where a dragged button would land: the gap between buttons nearest the mouse.
        Gap GapAt(Point p)
        {
            bool top = dock.Settings.BarOnTop;
            return gaps.OrderBy(x => Math.Abs(x.At - (top ? p.X : p.Y))).FirstOrDefault();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (pressed != null && (moving || Math.Abs(e.X - pressedAt.X) + Math.Abs(e.Y - pressedAt.Y) > S(8)))
            {
                moving = true;
                landing = GapAt(e.Location);
                Cursor = Cursors.SizeAll;
                Invalidate();
                return;
            }
            Hit h = hits.FirstOrDefault(x => x.Bounds.Contains(e.Location));
            if ((h == null) != (hot == null) || h != null && h.Bounds != hot.Bounds)
            {
                tip.SetToolTip(this, h == null ? "" : h.Tip);
                hot = h;
                Invalidate();
            }
        }

        protected override void OnMouseLeave(EventArgs e) { hot = null; Invalidate(); }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            Item dragged = moving ? pressed : null;
            Gap to = landing;
            pressed = null;
            landing = null;
            moving = false;
            Cursor = Cursors.Default;
            if (dragged != null)
            {
                if (to != null) dock.Reorder(dragged, to.Slot, to.Before);
                Invalidate();
                return;
            }
            Hit h = hits.FirstOrDefault(x => x.Bounds.Contains(e.Location));
            if (e.Button == MouseButtons.Right) ShowMenu(h != null && h.Item != null ? ItemMenu(h.Item) : h != null && h.IsTop ? TopMenu() : MainMenu(), PointToScreen(e.Location));
            else if (e.Button == MouseButtons.Left && h != null)
            {
                tip.SetToolTip(this, "");   // it described the state before this click
                hot = null;
                if (h.Item != null) dock.Toggle(h.Item, (ModifierKeys & Keys.Control) != 0);
                else h.Click();
            }
        }

        // ---- menus ----

        void ShowMenu(ContextMenuStrip m, Point at)
        {
            Native.SetForegroundWindow(Handle);   // so the menu closes when you click elsewhere
            m.Closed += delegate { Later(m.Dispose); };
            m.Show(at);
        }

        static ToolStripMenuItem Entry(string text, Action act, bool on)
        {
            var i = new ToolStripMenuItem(text.Replace("&", "&&")) { Checked = on };
            i.Click += delegate { act(); };
            return i;
        }

        ContextMenuStrip ItemMenu(Item i)
        {
            var m = new ContextMenuStrip();
            m.Items.Add(Entry(!i.Running ? "Open" : i.Visible ? "Hide" : "Show", () => dock.Toggle(i, false), false));
            if (WindowDock.Layout.IsPanel(i.Slot) && i.Running) m.Items.Add(Entry("Show only this one (Ctrl+click)", () => dock.Toggle(i, true), false));
            if (dock.HasCompany(i))
            {
                m.Items.Add(Entry("Bigger", () => dock.Grow(i, true), false));
                m.Items.Add(Entry("Smaller", () => dock.Grow(i, false), false));
            }
            m.Items.Add(new ToolStripSeparator());
            foreach (Slot s in Order)
            {
                Slot to = s;
                m.Items.Add(Entry("Put in " + s + " slot", () => dock.MoveTo(i, to), i.Slot == s));
            }
            if (!WindowDock.Layout.IsPanel(i.Slot) && i.Visible) m.Items.Add(Entry("Fill the screen", () => dock.ToggleFull(i.Slot), dock.IsFull(i.Slot)));
            m.Items.Add(Entry("Move up", () => dock.MoveUp(i), false));
            m.Items.Add(new ToolStripSeparator());
            m.Items.Add(Entry("Rename...", () => Rename(i), false));
            m.Items.Add(Entry("Recognise by app only (title changes)", delegate { i.AnyTitle = !i.AnyTitle; dock.Save(); }, i.AnyTitle));
            m.Items.Add(Entry("Remove from dock", () => dock.Remove(i), false));
            return m;
        }

        ToolStripItem[] TopChoices()
        {
            Settings s = dock.Settings;
            return new ToolStripItem[]
            {
                Entry("Left and Right", () => Change(() => s.TopOver = TopSpan.Both), s.TopOver == TopSpan.Both),
                Entry("Left only", () => Change(() => s.TopOver = TopSpan.Left), s.TopOver == TopSpan.Left),
                Entry("Right only", () => Change(() => s.TopOver = TopSpan.Right), s.TopOver == TopSpan.Right)
            };
        }

        ToolStripItem[] ReachChoices()
        {
            Settings s = dock.Settings;
            return new ToolStripItem[]
            {
                Entry("Stop at the side panel", () => Change(() => s.TopReach = TopReach.Beside), s.TopReach == TopReach.Beside),
                Entry("Over the side panel", () => Change(() => s.TopReach = TopReach.OverSide), s.TopReach == TopReach.OverSide),
                Entry("Over the side panel and this bar", () => Change(() => s.TopReach = TopReach.OverBar), s.TopReach == TopReach.OverBar)
            };
        }

        ContextMenuStrip TopMenu()
        {
            var m = new ContextMenuStrip();
            m.Items.Add(new ToolStripMenuItem("Put the top panel above") { Enabled = false });
            m.Items.AddRange(TopChoices());
            m.Items.Add(new ToolStripSeparator());
            m.Items.Add(new ToolStripMenuItem("How far it reaches") { Enabled = false });
            m.Items.AddRange(ReachChoices());
            return m;
        }

        // Open windows first, each with the slot a click would put it in, then the
        // apps that were in the dock before and are not open now.
        ContextMenuStrip AddMenu()
        {
            var m = new ContextMenuStrip();
            List<WindowInfo> open = dock.Undocked();
            m.Items.Add(new ToolStripMenuItem(open.Count > 0 ? "Click a window to dock it" : "Every open window is in the dock") { Enabled = false });
            foreach (WindowInfo each in open)
            {
                WindowInfo w = each;
                if (w.Locked)
                {
                    m.Items.Add(new ToolStripMenuItem(Short(w.Title)) { Enabled = false, ShortcutKeyDisplayString = "administrator" });
                    continue;
                }
                Slot best = dock.Suggest(w);
                Action<Slot> add = s => { if (Native.IsWindow(w.Hwnd)) dock.Add(w, s); Invalidate(); };
                ToolStripMenuItem row = Entry(Short(w.Title) + "  (" + best + ")", delegate { m.Close(); add(best); }, false);
                row.Image = Native.WindowIcon(w.Hwnd, w.Exe);
                foreach (Slot each2 in Order)
                {
                    Slot s = each2;
                    row.DropDownItems.Add(Entry(s.ToString(), () => add(s), s == best));
                }
                m.Items.Add(row);
            }
            List<Item> past = dock.Closed(open);
            if (past.Count > 0)
            {
                m.Items.Add(new ToolStripSeparator());
                m.Items.Add(new ToolStripMenuItem("In the dock before") { Enabled = false });
            }
            foreach (Item each in past)
            {
                Item i = each;
                ToolStripMenuItem row = Entry(Short(i.Name) + "  (" + i.Slot + ")", delegate { m.Close(); dock.BringBack(i); }, false);
                row.Image = i.Icon ?? Native.WindowIcon(IntPtr.Zero, i.Exe);
                row.DropDownItems.Add(Entry("Bring back", () => dock.BringBack(i), false));
                row.DropDownItems.Add(Entry("Forget", () => dock.Forget(i), false));
                m.Items.Add(row);
            }
            m.Items.Add(new ToolStripSeparator());
            m.Items.Add(Entry("Add several at once...", Choose, false));
            return m;
        }

        static string Short(string s) { return s.Length <= 48 ? s : s.Substring(0, 47).TrimEnd() + "\u2026"; }

        ContextMenuStrip MainMenu()
        {
            Settings s = dock.Settings;
            var m = new ContextMenuStrip();
            m.Items.Add(Entry("Add several windows...", Choose, false));
            m.Items.Add(Entry("Tidy up now", delegate { dock.Refresh(); dock.Arrange(); }, false));
            m.Items.Add(new ToolStripSeparator());
            m.Items.Add(Entry("Side panel pushes the browsers over", () => Change(() => s.SideFloats = false), !s.SideFloats));
            m.Items.Add(Entry("Side panel floats on top", () => Change(() => s.SideFloats = true), s.SideFloats));
            var width = new ToolStripMenuItem("Side panel width");
            foreach (int p in new[] { 15, 20, 25, 30, 35 })
            {
                int pc = p;
                width.DropDownItems.Add(Entry(p + "%", () => Change(() => s.SideFraction = pc / 100.0), Math.Abs(s.SideFraction - p / 100.0) < 0.005));
            }
            m.Items.Add(width);
            var height = new ToolStripMenuItem("Top panel height");
            foreach (int p in new[] { 10, 15, 20, 30, 40, 50 })
            {
                int pc = p;
                height.DropDownItems.Add(Entry(p + "%", () => Change(() => s.TopFraction = pc / 100.0), Math.Abs(s.TopFraction - p / 100.0) < 0.005));
            }
            m.Items.Add(height);
            var over = new ToolStripMenuItem("Top panel sits above");
            over.DropDownItems.AddRange(TopChoices());
            m.Items.Add(over);
            var reach = new ToolStripMenuItem("Top panel reaches");
            reach.DropDownItems.AddRange(ReachChoices());
            m.Items.Add(reach);
            var split = new ToolStripMenuItem("Bigger panel gets");
            foreach (int p in new[] { 60, 65, 70, 75, 80 })
            {
                int pc = p;
                split.DropDownItems.Add(Entry(p + "%", () => SetBigShare(pc / 100.0), Math.Abs(s.BigShare - p / 100.0) < 0.005));
            }
            m.Items.Add(split);
            var edge = new ToolStripMenuItem("Put this bar on the");
            edge.DropDownItems.Add(Entry("Right edge", () => Change(delegate { s.BarOnTop = false; s.DockOnLeft = false; }), !s.BarOnTop && !s.DockOnLeft));
            edge.DropDownItems.Add(Entry("Left edge", () => Change(delegate { s.BarOnTop = false; s.DockOnLeft = true; }), !s.BarOnTop && s.DockOnLeft));
            edge.DropDownItems.Add(Entry("Top edge", () => Change(() => s.BarOnTop = true), s.BarOnTop));
            m.Items.Add(edge);
            List<Native.MonitorData> mons = Native.Monitors();
            if (mons.Count > 1)
            {
                var screens = new ToolStripMenuItem("Screen");
                string current = dock.Monitor.Device;
                foreach (Native.MonitorData x in mons)
                {
                    string dev = x.Device;
                    screens.DropDownItems.Add(Entry(x.Bounds.Width + " x " + x.Bounds.Height + "  " + dev.Replace(@"\\.\", ""), () => Change(() => s.Monitor = dev), dev == current));
                }
                m.Items.Add(screens);
            }
            m.Items.Add(new ToolStripSeparator());
            m.Items.Add(Entry("Start with Windows", ToggleStartup, StartsWithWindows()));
            if (!Program.IsAdmin) m.Items.Add(Entry("Restart as administrator", RestartAsAdmin, false));
            m.Items.Add(Entry("Keyboard shortcuts...", Help, false));
            m.Items.Add(Entry("Quit", Close, false));
            return m;
        }

        void SetBigShare(double share)
        {
            dock.Settings.BigShare = share;
            dock.Save();
            if (dock.Favours(Slot.Left)) dock.Favour(Slot.Left);
            else if (dock.Favours(Slot.Right)) dock.Favour(Slot.Right);
        }

        void Change(Action a)
        {
            a();
            dock.ForgetLimits();
            dock.Save();
            PlaceBar();
            dock.Arrange();
            foreach (Item i in dock.In(Slot.Side).Where(i => i.Visible && !i.Floating).ToArray()) dock.Show(i, true);
            Invalidate();
        }

        static bool StartsWithWindows()
        {
            using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RunKey)) return k != null && k.GetValue("WindowDock") != null;
        }

        static void ToggleStartup()
        {
            bool on = StartsWithWindows();
            using (RegistryKey k = Registry.CurrentUser.CreateSubKey(RunKey))
                if (on) k.DeleteValue("WindowDock", false); else k.SetValue("WindowDock", "\"" + Application.ExecutablePath + "\"");
        }

        // Needed only to dock windows such as Task Manager. Windows asks the user first.
        void RestartAsAdmin()
        {
            try { Process.Start(new ProcessStartInfo(Application.ExecutablePath, "--wait") { Verb = "runas", UseShellExecute = true }); }
            catch (System.ComponentModel.Win32Exception) { return; }   // they said no
            Close();
        }

        void Help()
        {
            MessageBox.Show(
                "Ctrl+Alt+B\tmake the browser you are using bigger, or even again\n" +
                "Ctrl+Alt+`\tflick between windows sharing a slot (key above Tab)\n" +
                "Ctrl+Alt+F\tfill the screen with the browser you are using, or go back\n" +
                "Ctrl+Alt+D\tshow or hide the side panel\n" +
                "Ctrl+Alt+T\tshow or hide the top panel\n" +
                "Ctrl+Alt+1 to 9\tshow or hide that side or top app\n" +
                "Ctrl+Alt+Left\tput the active window in the Left slot\n" +
                "Ctrl+Alt+Right\tput the active window in the Right slot\n" +
                "Ctrl+Alt+Up\tput the active window in the Top slot\n" +
                "Ctrl+Alt+Down\tput the active window in the Side slot\n\n" +
                "Click a button to show or hide it. Side and Top can show several at\nonce; Ctrl+click shows only that one. Right-click for more.\nDrag a button to change the order or move it to another slot.\n\n" +
                "Hold Shift while you drop a window to dock it where you drop it.\nDrag the edge of a docked window to change the sizes.", "Window Dock");
        }

        void Rename(Item i)
        {
            using (Form f = Dialog("Rename", 320, 110))
            {
                var box = new TextBox { Text = i.Name, Left = S(12), Top = S(14), Width = S(296) };
                var ok = new Button { Text = "OK", DialogResult = DialogResult.OK, Left = S(228), Top = S(56), Width = S(80), Height = S(30) };
                f.Controls.Add(box);
                f.Controls.Add(ok);
                f.AcceptButton = ok;
                if (f.ShowDialog() != DialogResult.OK || box.Text.Trim().Length == 0) return;
                i.Name = box.Text.Trim();
                dock.Save();
                Invalidate();
            }
        }

        Form Dialog(string title, int w, int h)
        {
            return new Form
            {
                Text = title, ClientSize = new Size(S(w), S(h)), Icon = Icon, TopMost = true, AutoScaleMode = AutoScaleMode.None,
                Font = new Font("Segoe UI", S(13), GraphicsUnit.Pixel), FormBorderStyle = FormBorderStyle.FixedDialog,
                MaximizeBox = false, MinimizeBox = false, StartPosition = FormStartPosition.CenterScreen
            };
        }

        // Lists the open windows with a slot to pick for each.
        void Choose()
        {
            List<WindowInfo> open = dock.OpenWindows().Where(w => dock.Settings.Items.All(i => i.Hwnd != w.Hwnd))
                .OrderBy(w => Matching.IsBrowserWindow(w.Exe, w.Title) ? 0 : 1).ThenBy(w => Native.FrameRect(w.Hwnd).Left).ToList();
            using (Form f = Dialog("Add windows to the dock", 660, 440))
            {
                var note = new Label { Text = open.Any(w => w.Locked) ? "Pick a slot for each window. Administrator ones need \u2261 > Restart as administrator first." : "Pick a slot for each window you want docked. Leave the rest as they are.", Left = S(12), Top = S(12), Width = S(636), Height = S(24) };
                var grid = new DataGridView
                {
                    Left = S(12), Top = S(40), Width = S(636), Height = S(344), AllowUserToAddRows = false, AllowUserToDeleteRows = false,
                    AllowUserToResizeRows = false, RowHeadersVisible = false, BackgroundColor = SystemColors.Window, EditMode = DataGridViewEditMode.EditOnEnter,
                    ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing, ColumnHeadersHeight = S(28)
                };
                grid.RowTemplate.Height = S(28);
                grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Window", Width = S(390), ReadOnly = true });
                grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "App", Width = S(110), ReadOnly = true });
                var pick = new DataGridViewComboBoxColumn { HeaderText = "Slot", Width = S(110), FlatStyle = FlatStyle.Flat };
                pick.Items.AddRange("-", "Left", "Right", "Side", "Top");
                grid.Columns.Add(pick);
                bool left = dock.In(Slot.Left).Any(), right = dock.In(Slot.Right).Any();
                foreach (WindowInfo w in open)
                {
                    string slot = "-";
                    if (!w.Locked && Matching.IsBrowserWindow(w.Exe, w.Title))
                    {
                        if (!left) { slot = "Left"; left = true; }
                        else if (!right) { slot = "Right"; right = true; }
                    }
                    int row = grid.Rows.Add(w.Title, w.Locked ? "administrator" : Matching.ExeName(w.Exe), slot);
                    grid.Rows[row].Cells[2].ReadOnly = w.Locked;
                }
                var ok = new Button { Text = "Dock them", DialogResult = DialogResult.OK, Left = S(448), Top = S(396), Width = S(110), Height = S(32) };
                var no = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Left = S(566), Top = S(396), Width = S(82), Height = S(32) };
                f.Controls.AddRange(new Control[] { note, grid, ok, no });
                f.CancelButton = no;
                if (f.ShowDialog() != DialogResult.OK) return;
                grid.EndEdit();
                for (int r = 0; r < open.Count; r++)
                {
                    string v = Convert.ToString(grid.Rows[r].Cells[2].Value);
                    if (v != "-" && v != "" && Native.IsWindow(open[r].Hwnd)) dock.Add(open[r], (Slot)Enum.Parse(typeof(Slot), v));
                }
                Invalidate();
            }
        }

        // ---- drawing ----

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            hits.Clear();
            gaps.Clear();
            bool top = dock.Settings.BarOnTop;
            int p = S(8);   // how far along the bar we are
            // A box on the bar: its length along the bar and its size across it.
            Func<int, int, Rectangle> box = (len, across) => top
                ? new Rectangle(p, (Height - S(across)) / 2, S(len), S(across))
                : new Rectangle((Width - S(across)) / 2, p, S(across), S(len));
            using (var small = new Font("Segoe UI", S(10), GraphicsUnit.Pixel))
            using (var sign = new Font("Segoe UI", S(20), GraphicsUnit.Pixel))
            {
                Rectangle sw = top ? box(60, 26) : box(26, 60);
                DrawSwitch(g, new Rectangle(sw.Left, sw.Top, S(20), S(26)), Slot.Left, "Left panel bigger");
                DrawSwitch(g, new Rectangle(sw.Left + S(20), sw.Top, S(20), S(26)), null, "Left and Right even");
                DrawSwitch(g, new Rectangle(sw.Left + S(40), sw.Top, S(20), S(26)), Slot.Right, "Right panel bigger");
                p += S(top ? 70 : 34);

                int n = 0;
                foreach (Slot s in Order)
                {
                    Slot slot = s;
                    bool panel = WindowDock.Layout.IsPanel(s);
                    Rectangle head = top ? box(62, 26) : box(18, 62);
                    Glow(g, head);
                    if (!panel) hits.Add(new Hit { Bounds = head, Click = () => dock.ToggleFull(slot), Tip = dock.IsFull(s) ? "Put everything back (Ctrl+Alt+F)" : "Fill the screen with the " + s.ToString().ToLower() + " app (Ctrl+Alt+F)" });
                    else
                    {
                        hits.Add(new Hit { Bounds = head, IsTop = s == Slot.Top, Click = () => dock.TogglePanel(slot), Tip = "Turn " + (dock.IsOpen(s) ? "off" : "on") + " the " + s.ToString().ToLower() + " panel (Ctrl+Alt+" + (s == Slot.Side ? "D)" : "T). Right-click to put it above Left or Right only.") });
                    }
                    var mark = new Rectangle(head.Right - S(25), head.Top + (head.Height - S(12)) / 2, S(22), S(12));
                    if (panel) DrawOnOff(g, mark, dock.IsOpen(s)); else DrawFull(g, mark, dock.IsFull(s));
                    Write(g, s.ToString().ToUpper(), small, panel && dock.IsOpen(s) ? Text1 : Text2, new Rectangle(head.Left, head.Top, head.Width - S(25), head.Height));
                    p += S(top ? 64 : 20);
                    foreach (Item i in dock.In(s))
                    {
                        if (panel) n++;
                        gaps.Add(new Gap { At = p, Slot = s, Before = i });
                        DrawItem(g, i, small, top ? box(60, 54) : box(54, 60), panel ? n : 0);
                        p += S(top ? 62 : 56);
                    }
                    gaps.Add(new Gap { At = p, Slot = s });
                    p += S(5);
                    using (var pen = new Pen(Hover))
                        if (top) g.DrawLine(pen, p, S(10), p, Height - S(10)); else g.DrawLine(pen, S(10), p, Width - S(10), p);
                    p += S(6);
                }
                DrawButton(g, box(36, 48), "+", sign, "Add a window. You can also drag a window onto the bar.", () => ShowMenu(AddMenu(), Cursor.Position));
                p += S(38);
                DrawButton(g, box(36, 48), "\u2261", sign, "Settings", () => ShowMenu(MainMenu(), Cursor.Position));
                if (landing != null)
                    using (var pen = new Pen(Accent, S(3)))
                        if (top) g.DrawLine(pen, landing.At, S(4), landing.At, Height - S(4)); else g.DrawLine(pen, S(4), landing.At, Width - S(4), landing.At);
            }
        }

        static void Write(Graphics g, string s, Font f, Color c, Rectangle r)
        {
            TextRenderer.DrawText(g, s, f, r, c, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
        }

        bool Glow(Graphics g, Rectangle r)
        {
            if (hot == null || hot.Bounds != r) return false;
            using (var b = new SolidBrush(Hover)) g.FillRectangle(b, r);
            return true;
        }

        void DrawButton(Graphics g, Rectangle r, string text, Font f, string tipText, Action click)
        {
            Glow(g, r);
            Write(g, text, f, Text1, r);
            hits.Add(new Hit { Bounds = r, Click = click, Tip = tipText });
        }

        // Four corners, like the full-screen button of a video.
        void DrawFull(Graphics g, Rectangle r, bool on)
        {
            r.Inflate(-S(3), -1);
            int a = S(4);
            using (var pen = new Pen(on ? Accent : Text2, S(2)))
                foreach (int sx in new[] { 0, 1 })
                    foreach (int sy in new[] { 0, 1 })
                    {
                        int x = sx == 0 ? r.Left : r.Right, y = sy == 0 ? r.Top : r.Bottom;
                        g.DrawLines(pen, new[] { new Point(x + (sx == 0 ? a : -a), y), new Point(x, y), new Point(x, y + (sy == 0 ? a : -a)) });
                    }
        }

        static void DrawOnOff(Graphics g, Rectangle r, bool on)
        {
            int d = r.Height;
            using (var path = new GraphicsPath())
            using (var track = new SolidBrush(on ? Accent : Color.FromArgb(80, 85, 95)))
            using (var knob = new SolidBrush(Text1))
            {
                path.AddArc(r.Left, r.Top, d, d, 90, 180);
                path.AddArc(r.Right - d, r.Top, d, d, 270, 180);
                path.CloseFigure();
                g.FillPath(track, path);
                g.FillEllipse(knob, (on ? r.Right - d : r.Left) + 2, r.Top + 2, d - 4, d - 4);
            }
        }

        // One position of the size switch: a small picture of the two panels.
        void DrawSwitch(Graphics g, Rectangle r, Slot? slot, string tipText)
        {
            Glow(g, r);
            bool on = dock.Favours(slot);
            int w = S(15), h = S(11), x = r.Left + (r.Width - w) / 2, y = r.Top + (r.Height - h) / 2;
            int cut = slot == null ? w / 2 : slot == Slot.Left ? w * 2 / 3 : w / 3;
            using (var b = new SolidBrush(on ? Accent : Text2))
            {
                g.FillRectangle(b, x, y, cut - S(1), h);
                g.FillRectangle(b, x + cut, y, w - cut, h);
            }
            hits.Add(new Hit { Bounds = r, Click = () => dock.Favour(slot), Tip = tipText + " (Ctrl+Alt+B for the one in use)" });
        }

        void DrawItem(Graphics g, Item i, Font f, Rectangle r, int number)
        {
            Glow(g, r);
            if (i.Visible) using (var b = new SolidBrush(Accent)) g.FillRectangle(b, r.Left, r.Top + S(8), S(3), r.Height - S(16));
            var at = new Rectangle(r.Left + (r.Width - S(28)) / 2, r.Top + S(5), S(28), S(28));
            float opacity = !i.Running ? 0.25f : i.Visible ? 1f : 0.6f;
            if (i.Icon != null)
                using (var a = new System.Drawing.Imaging.ImageAttributes())
                {
                    a.SetColorMatrix(new System.Drawing.Imaging.ColorMatrix { Matrix33 = opacity });
                    g.DrawImage(i.Icon, at, 0, 0, i.Icon.Width, i.Icon.Height, GraphicsUnit.Pixel, a);
                }
            else using (var b = new SolidBrush(Color.FromArgb((int)(255 * opacity), Accent))) g.FillEllipse(b, at);
            Write(g, i.Name, f, i.Visible ? Text1 : Text2, new Rectangle(r.Left + S(3), r.Top + S(35), r.Width - S(4), S(16)));
            string state = !i.Running ? "not open" : i.Visible ? "showing, click to hide" : "hidden, click to show";
            hits.Add(new Hit { Bounds = r, Item = i, Tip = i.Name + ": " + state + (number > 0 && number < 10 ? " (Ctrl+Alt+" + number + ")" : "") });
        }

        static Icon MakeIcon()
        {
            using (var b = new Bitmap(32, 32))
            {
                using (Graphics g = Graphics.FromImage(b))
                using (var a = new SolidBrush(Accent))
                using (var c = new SolidBrush(Color.FromArgb(120, 130, 145)))
                {
                    g.FillRectangle(c, 2, 5, 10, 22);
                    g.FillRectangle(c, 13, 5, 10, 22);
                    g.FillRectangle(a, 24, 5, 6, 22);
                }
                return Icon.FromHandle(b.GetHicon());
            }
        }
    }
}
