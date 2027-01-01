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

        public const string Bar = "Window Dock";   // the title of the bar, by which another copy finds it
        public static readonly uint MakeWay = Native.RegisterWindowMessage("WindowDock.MakeWay");

        // Asks the copy that is running to make way for this one, without showing the windows it had hidden.
        // One message to all windows won't do: Windows leaves out those that belong to another, as the bar does.
        static void AskToMakeWay()
        {
            Native.EnumWindows(delegate(IntPtr h, IntPtr l)
            {
                if (Native.Title(h) == Bar) Native.PostMessage(h, MakeWay, IntPtr.Zero, IntPtr.Zero);
                return true;
            }, IntPtr.Zero);
        }

        // After an update or a restart as administrator, waits for the previous copy to finish.
        static bool Acquire(Mutex one)
        {
            try { return one.WaitOne(10000); }
            catch (AbandonedMutexException) { return true; }
        }

        [STAThread]
        static void Main(string[] args)
        {
            if (args.Length > 1 && args[0] == "--read") { Preview.PrintTerminals(args.Skip(1)); return; }
            bool first;
            using (var one = new Mutex(true, "WindowDock.SingleInstance", out first))
            {
                if (!first && args.Contains("--replace")) AskToMakeWay();
                if (!first && !((args.Contains("--wait") || args.Contains("--replace")) && Acquire(one))) return;
                Native.MakeDpiAware();
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "WindowDock");
                string feeds = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WindowDock", "feeds");
                Faults.Name = Path.Combine(dir, "errors.log");
                Application.ThreadException += (o, e) => Faults.Note(e.Exception);
                AppDomain.CurrentDomain.UnhandledException += (o, e) => Faults.Note(e.ExceptionObject as Exception);
                Application.Run(new Strip(new Dock(dir, feeds)));
            }
        }
    }

    // Windows' messages to all windows leave out those that belong to another, as the bar does. This
    // hidden window belongs to nobody, and passes on what it hears.
    class Ear : NativeWindow
    {
        readonly Action<Message> heard;

        public Ear(Action<Message> heard)
        {
            this.heard = heard;
            CreateHandle(new CreateParams { Caption = "Window Dock ear", Style = unchecked((int)0x80000000), ExStyle = 0x80 });
        }

        protected override void WndProc(ref Message m)
        {
            base.WndProc(ref m);
            heard(m);
        }
    }

    // The slim bar at the edge of the screen: one button per docked window.
    class Strip : Form
    {
        // Something on the bar to click or point at: a button, the head of a slot, or a number from another app.
        class Hit
        {
            public Rectangle Bounds;
            public Item Item;
            public Slot? Head;
            public Switch Switch;
            public string Feed, Number;   // whose number and which one; just the app's name when there is no Number
            public Action Click;
            public string Tip, Key;       // buttons and numbers have a preview instead of a Tip
            public object What { get { return (object)Item ?? Feed; } }
        }

        class Gap { public Rectangle Line; public Slot Slot; public Item Before; }

        public static readonly Color Back = Color.FromArgb(28, 30, 34), Text1 = Color.FromArgb(230, 232, 236),
            Text2 = Color.FromArgb(150, 155, 164), Hover = Color.FromArgb(52, 56, 64), Accent = Color.FromArgb(86, 156, 255),
            Good = Color.FromArgb(84, 200, 120), Slow = Color.FromArgb(240, 180, 60), Alarm = Color.FromArgb(240, 82, 72), Faint = Color.FromArgb(100, 105, 114);

        const int WM_HOTKEY = 0x312, WM_DISPLAYCHANGE = 0x7E, WM_SETTINGCHANGE = 0x1A, WM_MOUSEACTIVATE = 0x21, APPBAR = 0x401;
        const uint CTRL_ALT = 0x4003;   // plus no-repeat
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

        readonly Dock dock;
        readonly List<Hit> hits = new List<Hit>();
        readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer { Interval = 1000 };
        readonly System.Windows.Forms.Timer follow = new System.Windows.Forms.Timer { Interval = 60 };   // shows where a window dragged over the bar would go
        readonly ToolTip tip = new ToolTip { InitialDelay = 350, ShowAlways = true };
        readonly NotifyIcon tray = new NotifyIcon { Text = "Window Dock", Visible = true };
        readonly Native.WinEventProc moveHook, openHook;   // held here so they are not garbage collected
        IntPtr foreground, restored, shown;
        Ear ear;
        readonly uint taskbarCreated = Native.RegisterWindowMessage("TaskbarCreated"), shellHook = Native.RegisterWindowMessage("SHELLHOOK");
        static readonly Slot[] Order = { Slot.Left, Slot.Right, Slot.Side, Slot.Top, Slot.Hold };
        readonly Preview preview = new Preview();
        readonly System.Windows.Forms.Timer hover = new System.Windows.Forms.Timer();   // until a preview opens, then for its text
        bool replaced;     // another copy takes over as soon as this one has closed
        object spent;      // just clicked: no preview of it until the mouse has been elsewhere
        string[] words;    // in the terminal the mouse is on
        int turned;        // how far the wheel has gone towards the next view
        Item reading;      // the terminal whose text is being fetched
        IntPtr hook;
        Hit hot;
        readonly List<Gap> gaps = new List<Gap>();
        Item pressed;      // the button held down, and whether it is being dragged
        Point pressedAt;
        bool down;         // the left button went down on the bar, so letting it go there is a click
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
            Text = Program.Bar;
            Icon = MakeIcon();
            tray.Icon = Icon;
            tray.MouseUp += delegate { ShowMenu(MainMenu(), Cursor.Position); };
            moveHook = OnMoveSize;
            openHook = OnOpened;
            dock.Changed += delegate { Invalidate(); if (preview.Open) ShowPreview(); };
            dock.Arranged += delegate { if (!dock.BarBounds.IsEmpty) DropBar(); };
            dock.CoverChanged += StepAside;
            dock.DragLost += delegate { follow.Stop(); landing = null; };
            dock.Notice += s => tray.ShowBalloonTip(4000, "Window Dock", s, ToolTipIcon.Info);
            timer.Tick += delegate { dock.Refresh(); if (dock.Covered && Native.IsAbove(Handle, dock.Video)) StepAside(); };
            hover.Tick += delegate { hover.Interval = 1000; ShowPreview(); ReadWords(); };
            follow.Tick += delegate
            {
                Gap on = Bounds.Contains(Cursor.Position) ? GapAt(PointToClient(Cursor.Position)) : null;
                if ((on == null) != (landing == null) || on != null && on.Line != landing.Line) { landing = on; Invalidate(); }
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
            shown = Native.SetWinEventHook(0x8002, 0x8002, IntPtr.Zero, openHook, 0, 0, 2);
            Native.RegisterShellHookWindow(Handle);
            ear = new Ear(Heard);
            dock.Refresh();
            timer.Start();
            if (dock.Settings.Trouble != null) tray.ShowBalloonTip(10000, "Window Dock", dock.Settings.Trouble, ToolTipIcon.Warning);
            if (dock.Settings.Items.All(i => i.IsOwn)) BeginInvoke(new Action(Choose));
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            timer.Stop();
            Native.UnhookWinEvent(hook);
            Native.UnhookWinEvent(foreground);
            Native.UnhookWinEvent(restored);
            Native.UnhookWinEvent(shown);
            Native.DeregisterShellHookWindow(Handle);
            if (ear != null) ear.DestroyHandle();
            EndPreview();
            for (int i = 1; i <= 19; i++) Native.UnregisterHotKey(Handle, i);
            dock.Release(replaced);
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
                if (what == 1) Later(delegate { PlaceBar(); dock.Refit(); });   // another bar, or the taskbar, changed
                if (what == 2) Later(dock.LookForVideo);   // something went full screen, or no longer is
                return;
            }
            if (m.Msg == (int)Program.MakeWay && Program.MakeWay != 0) { replaced = true; Later(Close); return; }
            if (m.Msg == (int)shellHook && shellHook != 0)
            {
                if ((m.WParam.ToInt64() & 0xFFFF) == 0x8006) dock.Flashed(m.LParam);   // a window flashes
                return;
            }
            base.WndProc(ref m);
            if (m.Msg == WM_DISPLAYCHANGE) ScreensChanged();
        }

        // Out of the way of full-screen video and games.
        void StepAside()
        {
            if (dock.Covered) EndPreview();
            // Not by TopMost and SendToBack, as those can take the front from the video.
            Native.SetWindowPos(Handle, dock.Covered ? dock.Video : Native.TOPMOST, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
        }

        void ScreensChanged() { Later(delegate { PlaceBar(); dock.Arrange(); }); }

        // What Windows tells all windows.
        void Heard(Message m)
        {
            if (m.Msg == WM_DISPLAYCHANGE) ScreensChanged();
            if (m.Msg == WM_SETTINGCHANGE && m.WParam.ToInt64() == 0x2F) Later(dock.Refit);   // the room that all bars leave
            if (m.Msg == (int)taskbarCreated && taskbarCreated != 0) { barred = false; dock.TaskbarRestarted(); Later(PlaceBar); }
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
            if (!Native.RegisterHotKey(Handle, 19, CTRL_ALT, 'H')) failed.Add("H");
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
            else dock.SendActive(id == 11 ? Slot.Left : id == 12 ? Slot.Right : id == 15 ? Slot.Top : id == 19 ? Slot.Hold : Slot.Side);
        }

        // Something came to the front, or back from being minimised.
        void OnOpened(IntPtr hk, uint ev, IntPtr h, int obj, int child, uint thread, uint time)
        {
            if (obj != 0 || h == IntPtr.Zero || h == Handle) return;
            if (ev != 0x8002) Later(delegate { dock.Opened(h); });
            else if (child == 0 && dock.IsHidden(h)) Later(delegate { dock.HideAgain(h); });   // everything that shows is reported here, menus too
        }

        void OnMoveSize(IntPtr hk, uint ev, IntPtr h, int obj, int child, uint thread, uint time)
        {
            if (obj != 0 || h == Handle) return;
            if (ev == 0x0A) { dock.DragStarted(h, Cursor.Position); Later(follow.Start); }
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
            down = e.Button == MouseButtons.Left;
            pressed = down && h != null ? h.Item : null;
            pressedAt = e.Location;
            spent = h == null ? null : h.What;
            EndPreview();
        }

        // Where a dragged button would land: the gap between buttons nearest the mouse.
        Gap GapAt(Point p)
        {
            return gaps.OrderBy(x => Math.Max(0, Math.Max(x.Line.Left - p.X, p.X - x.Line.Right)) + Math.Max(0, Math.Max(x.Line.Top - p.Y, p.Y - x.Line.Bottom))).FirstOrDefault();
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
                bool open = preview.Open, picture = h != null && h.What != null && dock.Settings.Previews;
                hot = h;
                tip.SetToolTip(this, h == null || picture ? "" : h.Tip ?? TipFor(h));
                words = null;
                Invalidate();
                if (h == null || !Equals(h.What, spent)) spent = null;
                hover.Stop();
                if (!picture || spent != null) { EndPreview(); return; }
                ReadWords();
                if (open) ShowPreview();
                hover.Interval = open ? 1000 : 350;
                hover.Start();
            }
        }

        protected override void OnMouseLeave(EventArgs e) { hot = null; spent = null; EndPreview(); Invalidate(); }

        // ---- previews ----

        void ShowPreview()
        {
            string title, doing;
            var notes = new List<Note>();
            if (hot == null || !Describe(hot, out title, out doing, notes)) { EndPreview(); return; }
            View drawn = hot.Number == null ? null : dock.Feeds.PictureOf(hot.Feed, hot.Number);
            Graph past = hot.Number == null || drawn != null ? null : dock.Feeds.GraphOf(hot.Feed, hot.Number, DateTime.UtcNow, dock.HoursOf(hot.Feed));
            Feed from = ViewsAt(hot);
            View view = from == null ? drawn : dock.ViewOf(from, hot.Item);
            IntPtr of = hot.Item == null ? IntPtr.Zero : hot.Item.Hwnd;
            if (hot.Item != null && hot.Item.Card != null)   // the same as in its window
            {
                Feed sent;
                view = dock.CardOf(hot.Item, out sent);
                of = view == null || sent.Button == null ? IntPtr.Zero : sent.Button.Hwnd;
            }
            int others = from == null ? 0 : from.Views.Count - (hot.Item == null ? 1 : 0);
            preview.Display(title, doing, notes, of, words, RectangleToScreen(hot.Bounds), Bounds, dock.Monitor.Bounds, scale, past, view, dock.Feeds.Folder,
                from == null ? "" : (view == null ? "The whole window" : view.Name) + (from.Late && !(view != null && view.IsTasks) ? ", from " + from.Written.ToLocalTime().ToShortTimeString() : ""), others < 1 ? "" : others == 1 ? "   Scroll for 1 more" : "   Scroll for " + others + " more");
        }

        // The app whose own views can show for this button, or for the name of an app without one.
        Feed ViewsAt(Hit h)
        {
            Feed f = h.Item != null ? (h.Item.Running ? dock.Feeds.All.FirstOrDefault(x => x.Views.Count > 0 && x.IsFrom(h.Item)) : null)
                : h.Feed != null && h.Number == null ? dock.Feeds.All.FirstOrDefault(x => x.Key == h.Feed) : null;
            return f == null || f.Views.Count == 0 ? null : f;
        }

        // Turning the wheel over a button goes through what can show beside it.
        protected override void OnMouseWheel(MouseEventArgs e)
        {
            Feed f = hot == null || !dock.Settings.Previews ? null : ViewsAt(hot);
            turned = f == null || turned * e.Delta < 0 ? 0 : turned;
            if (f == null) return;
            turned += e.Delta;
            if (Math.Abs(turned) < 120) return;   // a touchpad sends many small turns
            dock.NextView(f, hot.Item, turned < 0 ? 1 : -1);
            turned = 0;
            spent = null;
            words = null;
            ShowPreview();
            hover.Interval = 1000;
            hover.Start();
        }

        // What to say about the button or number under the mouse. False when it has just gone.
        bool Describe(Hit h, out string title, out string doing, List<Note> notes)
        {
            title = doing = "";
            Item i = h.Item;
            Feed f = i != null ? i.Teller : dock.Feeds.All.FirstOrDefault(x => x.Key == h.Feed);
            if (i == null && f == null) return false;
            string click = f != null && (f.Button != null || f.Open != "") ? " Click to go to it." : "";
            if (i != null)
            {
                title = i.Label + (h.Key == null ? "" : "   " + h.Key);
                doing = State(i);
            }
            else if (h.Number != null)
            {
                Figure n = f.Numbers.FirstOrDefault(x => x.Label == h.Number);
                if (n == null) return false;
                title = n.Name + "   " + n.Value;
                string opens = dock.NumbersOpen(f);
                if (opens != "") click = " Click for \"" + opens + "\".";
                doing = "From " + f.App + (f.Late ? ", last updated at " + f.Written.ToLocalTime().ToShortTimeString() : "") + "." + click;
                if (n.Detail != "") notes.Add(new Note(n.Detail, false));
                return true;
            }
            else
            {
                title = f.App;
                doing = f.Unseen.Count > 0 ? "Wants your attention." + click : (click + (f.Views.Count > 0 ? " Right-click to keep one of these in the side panel." : " Right-click to choose its numbers.")).Trim();
            }
            if (i != null && i.Tasks && !i.Visible) notes.AddRange(dock.TaskLines().Select(t => new Note(t, false)));
            if (f == null) return true;
            foreach (AppAlert a in f.Unseen.Take(4))
            {
                notes.Add(new Note(a.Title, false));
                if (a.Detail != "") notes.Add(new Note(a.Detail, true));
            }
            if (f.Unseen.Count > 4) notes.Add(new Note("and " + (f.Unseen.Count - 4) + " more", true));
            return true;
        }

        // The same as plain text, for when previews are turned off.
        string TipFor(Hit h)
        {
            string title, doing;
            var notes = new List<Note>();
            return Describe(h, out title, out doing, notes) ? string.Join("\n", new[] { title, doing }.Concat(notes.Select(n => n.Text))) : "";
        }

        void EndPreview()
        {
            hover.Stop();
            words = null;
            preview.Away();
        }

        // The picture of a terminal that is out of sight stands still, but its text can be read.
        void ReadWords()
        {
            Item i = hot == null ? null : hot.Item;
            if (i == null || !i.IsHeldTerminal || i.Visible || i.Shells.Length == 0) { words = null; return; }
            if (reading == i) return;
            reading = i;
            uint[] shells = i.Shells;
            string title = i.Title;
            ThreadPool.QueueUserWorkItem(delegate
            {
                string[] got = null;
                try { got = Preview.ReadTerminal(shells, title); }
                catch (Exception) { }   // it has just closed, say; the picture will do
                Later(delegate
                {
                    if (reading == i) reading = null;
                    if (hot == null || hot.Item != i || i.Visible) return;
                    words = got;
                    if (preview.Open) ShowPreview();
                });
            });
        }

        // What a window is doing, and what a click on its button does.
        static string State(Item i)
        {
            if (i.Ended) return i.News + (i.IsHeldTerminal ? ". Click to clear it." : ". Click to start it again.");
            if (!i.Running) return "Not open. Click to start it.";
            string doing = i.Hung ? "Not responding" : i.News != null ? i.News
                : i.Program == "" ? (i.Slot == Slot.Hold ? "Open" : i.Visible ? "Showing" : "Hidden")
                : i.Busy == null ? "Running " + i.Program : i.Program + (i.Busy == true ? " is working" : " is waiting");
            bool apart = i.Teller != null && i.Teller.IsApart;
            return doing + (i.Alert || i.Teller != null && !apart ? ", wants your attention. Click to go to it."
                : i.Settling ? ". Goes out of sight when you turn to another window."
                : i.Slot == Slot.Hold ? (i.Visible ? ". Click to put it away." : ", out of sight. Click to open it.")
                : i.Visible ? ". Click to hide it." : ". Click to show it.")
                + (apart ? " Right-click to open " + i.Teller.App + "." : "");
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            Item dragged = moving ? pressed : null;
            Gap to = landing;
            bool click = down && e.Button == MouseButtons.Left;
            down = false;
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
            if (e.Button == MouseButtons.Right && h != null && h.Feed != null) ShowNumbersMenu();
            else if (e.Button == MouseButtons.Right) ShowMenu(h != null && h.Item != null ? ItemMenu(h.Item) : h != null && h.Switch != null ? SwitchMenu(h.Switch) : h != null && h.Head == Slot.Top ? TopMenu() : h != null && h.Head == Slot.Hold ? HoldMenu() : MainMenu(), PointToScreen(e.Location));
            else if (click && h != null)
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

        ContextMenuStrip SwitchMenu(Switch s)
        {
            var m = new ContextMenuStrip();
            m.Items.Add(new ToolStripMenuItem((s.Title + ": " + s.State).Replace("&", "&&")) { Enabled = false });
            if (s.On != true) m.Items.Add(Entry("Turn on", () => dock.Turn(s, s.TurnOn), false));
            if (s.On != false) m.Items.Add(Entry("Turn off", () => dock.Turn(s, s.TurnOff), false));
            if (s.More != "") m.Items.Add(Entry(s.More, () => dock.Turn(s, s.MoreWith), false));
            return m;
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
            if (!i.Running) m.Items.Add(Entry(i.Ended && i.IsHeldTerminal ? "Clear" : "Open", () => dock.Toggle(i, false), false));
            else
            {
                bool held = i.Slot == Slot.Hold;
                Feed news = i.Teller != null && i.Teller.IsApart ? i.Teller : null;
                if (news != null) m.Items.Add(Entry("Open " + news.App, () => dock.GoTo(news, "the menu of its button"), false));
                if (news == null ? i.WantsYou : i.Alert) m.Items.Add(Entry("Go to it", () => dock.Toggle(i, false), false));
                if (i.Visible) m.Items.Add(Entry(held ? "Put away" : "Hide", delegate { dock.Hide(i); Invalidate(); }, false));
                else m.Items.Add(Entry(held ? "Open" : "Show", delegate { dock.Show(i, true); Invalidate(); }, false));
            }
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
                m.Items.Add(Entry(s == Slot.Hold ? "Put in Hold, out of sight" : "Put in " + s + " slot", () => dock.MoveTo(i, to), i.Slot == s));
            }
            if (i.Slot != Slot.Hold && !WindowDock.Layout.IsPanel(i.Slot) && i.Visible) m.Items.Add(Entry("Fill the screen", () => dock.ToggleFull(i.Slot), dock.IsFull(i.Slot)));
            m.Items.Add(Entry("Move up", () => dock.MoveUp(i), false));
            m.Items.Add(new ToolStripSeparator());
            Feed from = i.Running ? dock.Feeds.All.FirstOrDefault(f => f.Views.Count > 0 && f.IsFrom(i)) : null;
            if (from != null)
            {
                View now = dock.ViewOf(from, i);
                var views = new ToolStripMenuItem("When you point at it, show");
                views.DropDownItems.Add(Entry("The whole window", () => dock.SetView(from, i, null), now == null));
                foreach (View each in from.Views)
                {
                    View v = each;
                    views.DropDownItems.Add(Entry(v.Name, () => dock.SetView(from, i, v), now == v));
                }
                m.Items.Add(views);
                m.Items.Add(CardChoices(from));
            }
            m.Items.Add(Entry("Rename...", () => Rename(i), false));
            if (!i.IsHeldTerminal && !i.IsOwn) m.Items.Add(Entry("Recognise by app only (title changes)", delegate { i.AnyTitle = !i.AnyTitle; dock.Save(); }, i.AnyTitle));
            if (!i.IsOwn && (!i.Running || Native.HasTab(i.Hwnd))) m.Items.Add(TabChoices("Taskbar and Alt+Tab", i.OffTaskbar, i.AltTab, (off, altTab) => dock.SetOffTaskbar(i, off, altTab)));
            m.Items.Add(Entry("Remove from dock", () => dock.Remove(i), false));
            return m;
        }

        // Where Windows itself lists a window.
        ToolStripItem TabChoices(string text, bool off, bool altTab, Action<bool, bool> set)
        {
            var m = new ToolStripMenuItem(text);
            m.DropDownItems.Add(Entry("In both", () => set(false, false), !off));
            m.DropDownItems.Add(Entry("Alt+Tab only", () => set(true, true), off && altTab));
            m.DropDownItems.Add(Entry("In neither", () => set(true, false), off && !altTab));
            return m;
        }

        // Views of an app that stay open in the side panel.
        ToolStripItem CardChoices(Feed f)
        {
            var m = new ToolStripMenuItem("Keep in the side panel");
            foreach (View each in f.Views)
            {
                View v = each;
                bool on = dock.HasCard(f, v);
                m.DropDownItems.Add(Entry(v.Name, () => dock.SetCard(f, v, !on), on));
            }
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

        ToolStripItem HoldChoice(string text)
        {
            Settings s = dock.Settings;
            return Entry(text, delegate { s.HoldTerminals = !s.HoldTerminals; dock.Save(); }, s.HoldTerminals);
        }

        ContextMenuStrip HoldMenu()
        {
            var m = new ContextMenuStrip();
            int loose = dock.LooseTerminals().Count;
            m.Items.Add(new ToolStripMenuItem("Windows here wait out of sight") { Enabled = false });
            if (dock.IsOpen(Slot.Hold)) m.Items.Add(Entry("Put the open ones away", dock.PutAllAway, false));
            if (loose > 0) m.Items.Add(Entry(loose == 1 ? "Put the open terminal here" : "Put all " + loose + " open terminals here", dock.HoldAllTerminals, false));
            m.Items.Add(HoldChoice("Terminals come here when minimised"));
            return m;
        }

        // Which numbers from other apps are on the bar. Stays open, as there can be several to
        // change, and beside the bar, so you see them come and go.
        void ShowNumbersMenu()
        {
            var m = new ContextMenuStrip();
            foreach (Feed each in dock.Feeds.All.Where(f => f.Numbers.Count + f.Views.Count > 0))
            {
                Feed f = each;
                m.Items.Add(new ToolStripMenuItem("From " + f.App) { Enabled = false });
                foreach (Figure each2 in f.Numbers)
                {
                    Figure n = each2;
                    ToolStripMenuItem row = null;
                    row = Entry(n.Name, delegate { row.Checked = !row.Checked; dock.SetShown(f, n, row.Checked); }, dock.Shows(f, n));
                    m.Items.Add(row);
                }
                if (f.Numbers.Any(n => n.Graph == null)) m.Items.Add(HourChoices(f));
                if (f.Views.Count > 0) m.Items.Add(CardChoices(f));
            }
            if (m.Items.Count == 0) m.Items.Add(new ToolStripMenuItem("No app sends numbers at the moment") { Enabled = false });
            foreach (string file in dock.Feeds.Unreadable) m.Items.Add(new ToolStripMenuItem("Can't make sense of " + file) { Enabled = false });
            m.Closing += (o, e) => e.Cancel = e.CloseReason == ToolStripDropDownCloseReason.ItemClicked;
            Point at = Cursor.Position;
            if (dock.Settings.BarOnTop) at.Y = Bounds.Bottom; else at.X = dock.Settings.DockOnLeft ? Bounds.Right : Bounds.Left - m.PreferredSize.Width;
            ShowMenu(m, at);
        }

        // For the graph beside a number.
        ToolStripItem HourChoices(Feed f)
        {
            var m = new ToolStripMenuItem("Graphs show");
            foreach (int each in new[] { 1, 6, 24 })
            {
                int hours = each;
                ToolStripMenuItem row = null;
                row = Entry(hours == 1 ? "The last hour" : "The last " + hours + " hours", delegate
                {
                    dock.SetHours(f, hours);
                    foreach (ToolStripMenuItem x in m.DropDownItems) x.Checked = x == row;   // the menu stays open
                }, dock.HoursOf(f.Key) == hours);
                m.DropDownItems.Add(row);
            }
            return m;
        }

        // Open windows first, each with the slot a click would put it in, then the
        // apps that were in the dock before and are not open now.
        ContextMenuStrip AddMenu()
        {
            var m = new ContextMenuStrip();
            List<WindowInfo> open = dock.Undocked();
            m.Items.Add(new ToolStripMenuItem(open.Count > 0 ? "Click a window to dock it" : "Every open window is in the dock") { Enabled = false });
            int terminals = open.Count(w => !w.Locked && Matching.IsTerminal(w.Class));
            if (terminals > 1) m.Items.Add(Entry("Put all " + terminals + " terminals in Hold", dock.HoldAllTerminals, false));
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
                ToolStripMenuItem row = Entry(Short(w.Title) + Goes(best), delegate { m.Close(); add(best); }, false);
                row.Image = Native.WindowIcon(w.Hwnd, w.Exe);
                foreach (Slot each2 in Order)
                {
                    Slot s = each2;
                    row.DropDownItems.Add(Entry("Put in " + s, () => add(s), false));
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
                ToolStripMenuItem row = Entry(Short(i.Name) + Goes(i.Slot), delegate { m.Close(); dock.BringBack(i); }, false);
                row.Image = i.Icon;
                row.DropDownItems.Add(Entry("Bring back", () => dock.BringBack(i), false));
                row.DropDownItems.Add(Entry("Forget", () => dock.Forget(i), false));
                m.Items.Add(row);
            }
            m.Items.Add(new ToolStripSeparator());
            m.Items.Add(Entry("Add several at once...", Choose, false));
            return m;
        }

        static string Goes(Slot to) { return "  \u2192  " + to; }

        static string Short(string s) { return s.Length <= 48 ? s : s.Substring(0, 47).TrimEnd() + "\u2026"; }

        ContextMenuStrip MainMenu()
        {
            Settings s = dock.Settings;
            var m = new ContextMenuStrip();
            foreach (var e in dock.Entries()) m.Items.Add(Entry(e.Key, e.Value, false));
            if (m.Items.Count > 0) m.Items.Add(new ToolStripSeparator());
            m.Items.Add(Entry("Add several windows...", Choose, false));
            m.Items.Add(Entry("Tidy up now", delegate { dock.Refresh(); dock.Arrange(); }, false));
            m.Items.Add(new ToolStripSeparator());
            m.Items.Add(TabChoices("Taskbar and Alt+Tab, for all of them", s.OffTaskbar, s.AltTab, dock.SetAllOffTaskbar));
            m.Items.Add(HoldChoice("Terminals go to Hold when minimised"));
            m.Items.Add(Entry("Show apps that aren't open", ToggleClosed, s.ShowClosed));
            m.Items.Add(Entry("Show a preview when you point at a button", delegate { s.Previews = !s.Previews; dock.Save(); }, s.Previews));
            m.Items.Add(Entry("Numbers from other apps...", () => Later(ShowNumbersMenu), false));
            if (dock.AnyTasks) m.Items.Add(Entry("Keep the list of tasks in the side panel", () => dock.SetTasks(!s.KeepTasks), s.KeepTasks));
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
            if (Faults.Last != "") m.Items.Add(Entry("Something went wrong at " + Faults.At.ToShortTimeString() + ": open the list", OpenFaults, false));
            m.Items.Add(Entry("Quit", Close, false));
            return m;
        }

        static void OpenFaults()
        {
            try { Process.Start("notepad.exe", "\"" + Faults.Name + "\""); }
            catch (Exception) { }
        }

        void ToggleClosed()
        {
            dock.Settings.ShowClosed = !dock.Settings.ShowClosed;
            dock.Save();
            Invalidate();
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
            replaced = true;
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
                "Ctrl+Alt+Down\tput the active window in the Side slot\n" +
                "Ctrl+Alt+H\tput the active window in Hold, out of sight\n\n" +
                "Click a button to show or hide it. Side and Top can show several at\nonce; Ctrl+click shows only that one. Right-click for more.\nDrag a button to change the order or move it to another slot.\n\n" +
                "Hold Shift while you drop a window to dock it where you drop it.\nDrag the edge of a docked window to change the sizes.", "Window Dock");
        }

        void Rename(Item i)
        {
            using (Form f = Dialog("Rename", 320, 110))
            {
                var box = new TextBox { Text = i.Label, Left = S(12), Top = S(14), Width = S(296) };
                var ok = new Button { Text = "OK", DialogResult = DialogResult.OK, Left = S(228), Top = S(56), Width = S(80), Height = S(30) };
                f.Controls.Add(box);
                f.Controls.Add(ok);
                f.AcceptButton = ok;
                if (f.ShowDialog() != DialogResult.OK || box.Text.Trim().Length == 0) return;
                i.Name = box.Text.Trim();
                i.Named = true;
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
                pick.Items.Add("-");
                foreach (Slot s in Order) pick.Items.Add(s.ToString());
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

        // Apps that are not open are left out unless the user wants to see them.
        bool Listed(Item i) { return i.Running || i.Ended || dock.Settings.ShowClosed; }

        // How tightly the bar is packed.
        class Pack
        {
            public bool Named, Heads;         // names under the buttons and above the numbers
            public int Space, Button, Row;    // between two slots, for a button without its name, and for a line of text
            public int Abreast = 1;           // buttons side by side
        }

        // From roomy to tight. The first one that fits is used.
        static readonly Pack[] Packs =
        {
            new Pack { Named = true, Heads = true, Space = 11, Button = 38, Row = 18 },
            new Pack { Named = true, Space = 11, Button = 38, Row = 18 },
            new Pack { Heads = true, Space = 11, Button = 38, Row = 18 },
            new Pack { Heads = true, Space = 7, Button = 36, Row = 18 },
            new Pack { Heads = true, Space = 7, Button = 32, Row = 17 },
            new Pack { Heads = true, Space = 9, Button = 36, Row = 18, Abreast = 2 },   // the icons stay about as big
            new Pack { Heads = true, Space = 7, Button = 34, Row = 17, Abreast = 2 },
            new Pack { Heads = true, Space = 7, Button = 30, Row = 16, Abreast = 2 },
            new Pack { Space = 7, Button = 30, Row = 16, Abreast = 2 },
            new Pack { Space = 5, Button = 24, Row = 15, Abreast = 3 }
        };

        // A panel that is switched off takes little room: small buttons, side by side.
        bool Small(Slot s) { return WindowDock.Layout.IsPanel(s) && !dock.IsOpen(s); }

        int Abreast(Slot s, Pack k, bool top) { return Small(s) ? top ? 2 : 3 : k.Abreast; }

        int Length(Slot s, Pack k, bool top) { return Small(s) ? 22 : (k.Named && k.Abreast == 1 ? 56 : k.Button) + (top ? 6 : 0); }

        Pack packed = Packs[0];

        // A roomier one than now must fit with something to spare, so that the buttons don't move to and fro with each line that comes and goes.
        Pack Fit(bool top)
        {
            int now = Array.IndexOf(Packs, packed);
            for (int at = 0; at < Packs.Length; at++)
            {
                Pack k = Packs[at];
                int need = (top ? 78 + 70 + 40 : 42 + 22 + 32) + dock.Switches.Count * (top ? 70 : 22);
                foreach (Slot s in Order)
                {
                    int n = dock.In(s).Count(Listed), abreast = s != Slot.Hold ? Abreast(s, k, top) : top ? 3 : 1;
                    need += (top ? 64 : 20) + k.Space + (n + abreast - 1) / abreast * (s != Slot.Hold ? Length(s, k, top) : top ? 92 : k.Row);
                }
                if (S(need + Room(Sent(top, k.Heads), k, top) + (at < now ? 20 : 0)) <= (top ? Width : Height)) return packed = k;
            }
            return packed = Packs[Packs.Length - 1];
        }

        // What one app has on the bar: a row for each number. A null row is the app's name.
        class Group { public Feed Feed; public List<Figure> Rows; }

        // The name tells whose numbers these are, and carries the red dot for an app that has no button to
        // go to it with. On a bar at the top it is only there for that, as it would take up a number's place.
        List<Group> Sent(bool top, bool heads)
        {
            var groups = new List<Group>();
            foreach (Feed f in dock.Feeds.All)
            {
                List<Figure> rows = f.Numbers.Where(n => dock.Shows(f, n)).ToList();
                if (f.NeedsName || f.Views.Count > 0 && f.Button == null || rows.Count > 0 && heads && !top) rows.Insert(0, null);
                if (rows.Count > 0) groups.Add(new Group { Feed = f, Rows = rows });
            }
            return groups;
        }

        // Rows go three to a column when the bar is on top.
        static int Room(List<Group> groups, Pack k, bool top) { return groups.Sum(x => k.Space - 1 + (top ? (x.Rows.Count + 2) / 3 * 84 : x.Rows.Count * k.Row)); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            hits.Clear();
            gaps.Clear();
            bool top = dock.Settings.BarOnTop;
            Pack k = Fit(top);
            int p = S(8);   // how far along the bar we are
            // A box on the bar: its length along the bar and its size across it.
            Func<int, int, Rectangle> box = (len, across) => top
                ? new Rectangle(p, (Height - S(across)) / 2, S(len), S(across))
                : new Rectangle((Width - S(across)) / 2, p, S(across), S(len));
            // Where a dragged button would land here, right across the bar.
            Func<Rectangle> line = () => top ? new Rectangle(p, S(4), 0, Height - S(8)) : new Rectangle(S(4), p, Width - S(8), 0);
            using (var small = new Font("Segoe UI", S(10), GraphicsUnit.Pixel))
            using (var sign = new Font("Segoe UI", S(20), GraphicsUnit.Pixel))
            {
                // From one end to the other: who gets how much of the screen.
                Rectangle sw = top ? box(66, 26) : box(26, 66);
                for (int at = 0; at < 5; at++)
                {
                    var r = Rectangle.FromLTRB(sw.Left + sw.Width * at / 5, sw.Top, sw.Left + sw.Width * (at + 1) / 5, sw.Bottom);
                    DrawSwitch(g, r, at < 2 ? Slot.Left : at > 2 ? Slot.Right : (Slot?)null, at % 4 == 0);
                }
                p += S(top ? 70 : 34);

                int n = 0, held = 0;
                foreach (Slot s in Order)
                {
                    DrawHead(g, top ? box(62, 26) : box(18, 62), s, small);
                    p += S(top ? 64 : 20);
                    int abreast = Abreast(s, k, top), length = Length(s, k, top), beside = 0;
                    foreach (Item i in dock.In(s))
                    {
                        if (WindowDock.Layout.IsPanel(s)) n++;   // counts the ones left out too, so the shortcuts don't shift
                        if (!Listed(i)) continue;
                        if (s == Slot.Hold)
                        {
                            // Short rows, three to a column when the bar is on top.
                            Rectangle row = top ? new Rectangle(p, S(3) + held % 3 * S(18), S(90), S(18)) : box(k.Row, 62);
                            gaps.Add(new Gap { Line = line(), Slot = s, Before = i });
                            DrawHeld(g, i, small, row);
                            held++;
                            if (!top) p += S(k.Row); else if (held % 3 == 0) p += S(92);
                            continue;
                        }
                        Rectangle r = box(length - 2, top ? 54 : 60);
                        if (abreast > 1)
                        {
                            if (top) r = new Rectangle(r.Left, r.Top + r.Height * beside / abreast, r.Width, r.Height / abreast);
                            else r = new Rectangle(r.Left + r.Width * beside / abreast, r.Top, r.Width / abreast, r.Height);
                        }
                        gaps.Add(new Gap { Line = abreast == 1 ? line() : top ? new Rectangle(r.Left, r.Top, r.Width, 0) : new Rectangle(r.Left, r.Top, 0, r.Height), Slot = s, Before = i });
                        DrawItem(g, i, small, r, WindowDock.Layout.IsPanel(s) ? n : 0, k.Named && abreast == 1);
                        if (++beside == abreast) { p += S(length); beside = 0; }
                    }
                    if (beside > 0) p += S(length);
                    if (s == Slot.Hold && top && held % 3 != 0) p += S(92);
                    gaps.Add(new Gap { Line = line(), Slot = s });
                    p += S(k.Space / 2);
                    using (var pen = new Pen(Hover))
                        if (top) g.DrawLine(pen, p, S(10), p, Height - S(10)); else g.DrawLine(pen, S(10), p, Width - S(10), p);
                    p += S(k.Space - k.Space / 2);
                }
                int closed = dock.Settings.Items.Count(i => !i.Running && !i.Ended);
                if (closed > 0)
                {
                    bool all = dock.Settings.ShowClosed;
                    DrawButton(g, top ? box(66, 26) : box(20, 62), all ? "tuck away" : closed + " not open", small, Text2, all ? "Tuck away the apps that aren't open" : "Show the apps that aren't open", ToggleClosed);
                    p += S(top ? 70 : 22);
                }
                foreach (Switch s in dock.Switches)
                {
                    DrawOutside(g, top ? box(66, 26) : box(20, 62), s, small);
                    p += S(top ? 70 : 22);
                }
                Rectangle two = box(top ? 38 : 30, top ? 52 : 62);   // these share a line
                Rectangle plus = top ? new Rectangle(two.Left, two.Top, two.Width, two.Height / 2) : new Rectangle(two.Left, two.Top, two.Width / 2, two.Height);
                DrawButton(g, plus, "+", sign, Text1, "Add a window. You can also drag a window onto the bar.", () => ShowMenu(AddMenu(), Cursor.Position));
                plus.Offset(top ? 0 : plus.Width, top ? plus.Height : 0);
                DrawButton(g, plus, "\u2261", sign, Text1, "Settings", () => ShowMenu(MainMenu(), Cursor.Position));
                p += S(top ? 40 : 32);
                DrawNumbers(g, Sent(top, k.Heads), k, small, p, top);
                // Rows move when a number comes or goes, so the mouse may be on another one now.
                if (hot != null && hot.Feed != null) hot = hits.FirstOrDefault(h => h.Bounds == hot.Bounds) ?? hot;
                if (landing != null)
                    using (var pen = new Pen(Accent, S(3)))
                        g.DrawLine(pen, landing.Line.Location, new Point(landing.Line.Right, landing.Line.Bottom));
            }
        }

        // What other apps send, at the far end of the bar.
        void DrawNumbers(Graphics g, List<Group> groups, Pack pack, Font small, int from, bool top)
        {
            int p = Math.Max(from, (top ? Width : Height) - S(Room(groups, pack, top)));
            using (var pen = new Pen(Hover))
            using (var big = new Font("Segoe UI", S(11), GraphicsUnit.Pixel))
                foreach (Group group in groups)
                {
                    if (top) g.DrawLine(pen, p, S(10), p, Height - S(10)); else g.DrawLine(pen, S(10), p, Width - S(10), p);
                    p += S(pack.Space / 2);
                    for (int k = 0; k < group.Rows.Count; k++)
                    {
                        Rectangle r = top ? new Rectangle(p + k / 3 * S(84), S(3) + k % 3 * S(18), S(74), S(18)) : new Rectangle((Width - S(66)) / 2, p + k * S(pack.Row), S(66), S(pack.Row));
                        if (r.Right > Width || r.Bottom > Height) break;
                        DrawNumber(g, group.Feed, group.Rows[k], small, big, r);
                    }
                    p += S(pack.Space - 1 - pack.Space / 2) + (top ? (group.Rows.Count + 2) / 3 * S(84) : group.Rows.Count * S(pack.Row));
                }
        }

        void DrawNumber(Graphics g, Feed f, Figure n, Font small, Font big, Rectangle r)
        {
            const TextFormatFlags flags = TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding;
            Glow(g, r);
            hits.Add(new Hit { Bounds = r, Feed = f.Key, Number = n == null ? null : n.Label, Click = () => { if (n == null) dock.GoTo(f, "its name on the bar"); else dock.GoToNumber(f, n); } });
            if (n == null)
            {
                bool alert = f.NeedsName;
                Rectangle room = Rectangle.FromLTRB(r.Left, r.Top, r.Right - (alert ? S(9) : 0), r.Bottom);
                string name = f.App.ToUpper();
                if (TextRenderer.MeasureText(g, name, small, r.Size, flags).Width > room.Width) name = f.App;   // small letters take less room
                TextRenderer.DrawText(g, name, small, room, alert ? Text1 : Text2, flags | TextFormatFlags.HorizontalCenter | TextFormatFlags.EndEllipsis);
                if (alert) DrawAlert(g, new Rectangle(r.Right - S(9), r.Top + (r.Height - S(10)) / 2, S(10), S(10)));
                return;
            }
            r.Inflate(-S(2), 0);
            Func<string, int> wide = t => TextRenderer.MeasureText(g, t, small, r.Size, flags).Width;
            string label = n.Label;
            int left = r.Width - wide(n.Value) - S(2);
            for (int cut = n.Label.Length - 1; cut > 1 && wide(label) > left; cut--) label = n.Label.Substring(0, cut).TrimEnd() + "\u2026";
            if (wide(label) <= left)   // otherwise the value needs all of the room
            {
                TextRenderer.DrawText(g, label, small, r, f.Late ? Faint : Text2, flags);
                r = Rectangle.FromLTRB(r.Left + wide(label) + S(2), r.Top, r.Right, r.Bottom);
            }
            Font fits = TextRenderer.MeasureText(g, n.Value, big, r.Size, flags).Width <= r.Width ? big : small;
            TextRenderer.DrawText(g, n.Value, fits, r, f.Late ? Faint : n.Level == "bad" || n.Level == "down" ? Alarm : n.Level == "warn" ? Slow : n.Level == "up" ? Good : Text1, flags | TextFormatFlags.Right | TextFormatFlags.EndEllipsis);
        }

        // The name of a slot, with a switch for the whole of it.
        void DrawHead(Graphics g, Rectangle r, Slot s, Font f)
        {
            Glow(g, r);
            bool open = dock.IsOpen(s), panel = WindowDock.Layout.IsPanel(s);
            var hit = new Hit { Bounds = r, Head = s };
            var mark = new Rectangle(r.Right - S(25), r.Top + (r.Height - S(12)) / 2, S(22), S(12));
            if (s == Slot.Hold)
            {
                int count = dock.In(s).Count(i => i.Running);
                hit.Click = () => { if (dock.IsOpen(s)) dock.PutAllAway(); else ShowMenu(HoldMenu(), Cursor.Position); };
                hit.Tip = open ? "Put the open ones away" : "Windows that wait out of sight. Ctrl+Alt+H puts the one you are using here.";
                if (count > 0) Write(g, count.ToString(), f, Text2, mark);
            }
            else if (panel)
            {
                hit.Click = () => dock.TogglePanel(s);
                hit.Tip = "Turn " + (open ? "off" : "on") + " the " + s.ToString().ToLower() + " panel (Ctrl+Alt+" + (s == Slot.Side ? "D)" : "T). Right-click to put it above Left or Right only.");
                DrawOnOff(g, mark, open, open ? Accent : Color.FromArgb(80, 85, 95));
            }
            else
            {
                hit.Click = () => dock.ToggleFull(s);
                hit.Tip = dock.IsFull(s) ? "Put everything back (Ctrl+Alt+F)" : "Fill the screen with the " + s.ToString().ToLower() + " app (Ctrl+Alt+F)";
                DrawFull(g, mark, dock.IsFull(s));
            }
            hits.Add(hit);
            Write(g, s.ToString().ToUpper(), f, panel && open ? Text1 : Text2, new Rectangle(r.Left, r.Top, r.Width - S(25), r.Height));
        }

        // A switch of something outside the dock. Off stands out, as it can be a protection.
        void DrawOutside(Graphics g, Rectangle r, Switch s, Font f)
        {
            Glow(g, r);
            var mark = new Rectangle(r.Right - S(25), r.Top + (r.Height - S(12)) / 2, S(22), S(12));
            if (s.On == null) Write(g, "?", f, Text2, mark); else DrawOnOff(g, mark, s.On.Value, s.On.Value ? Accent : Slow);
            Write(g, s.Name, f, s.On == false ? Slow : Text1, new Rectangle(r.Left, r.Top, r.Width - S(25), r.Height));
            hits.Add(new Hit
            {
                Bounds = r, Switch = s, Tip = s.Title + ": " + s.State + ".\n" + (s.On == null ? "Right-click for what it can do." : "Click to turn it " + (s.On.Value ? "off" : "on") + (s.Admin ? ". Windows asks first." : ".") + (s.More == "" ? "" : " Right-click for more.")),
                Click = () =>
                {
                    if (s.On == null) { ShowMenu(SwitchMenu(s), Cursor.Position); return; }
                    Native.SetForegroundWindow(Handle);   // so that Windows' question comes to the front
                    dock.Turn(s, s.On.Value ? s.TurnOff : s.TurnOn);
                }
            });
        }

        static void Write(Graphics g, string s, Font f, Color c, Rectangle r, TextFormatFlags side = TextFormatFlags.HorizontalCenter)
        {
            TextRenderer.DrawText(g, s, f, r, c, side | TextFormatFlags.VerticalCenter | (side == TextFormatFlags.Left ? 0 : TextFormatFlags.EndEllipsis) | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
        }

        bool Glow(Graphics g, Rectangle r)
        {
            if (hot == null || hot.Bounds != r) return false;
            using (var b = new SolidBrush(Hover)) g.FillRectangle(b, r);
            return true;
        }

        void DrawButton(Graphics g, Rectangle r, string text, Font f, Color c, string tipText, Action click)
        {
            Glow(g, r);
            Write(g, text, f, c, r);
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

        static void DrawOnOff(Graphics g, Rectangle r, bool on, Color color)
        {
            int d = r.Height;
            using (var path = new GraphicsPath())
            using (var track = new SolidBrush(color))
            using (var knob = new SolidBrush(Text1))
            {
                path.AddArc(r.Left, r.Top, d, d, 90, 180);
                path.AddArc(r.Right - d, r.Top, d, d, 270, 180);
                path.CloseFigure();
                g.FillPath(track, path);
                g.FillEllipse(knob, (on ? r.Right - d : r.Left) + 2, r.Top + 2, d - 4, d - 4);
            }
        }

        // One position of the size switch: a small picture of the two panels, or of one that fills the screen.
        void DrawSwitch(Graphics g, Rectangle r, Slot? slot, bool fill)
        {
            Glow(g, r);
            bool on = fill ? dock.IsFull(slot.Value) : dock.Settings.Full == null && dock.Favours(slot);
            int w = S(9), h = S(11), gap = S(1), x = r.Left + (r.Width - w) / 2, y = r.Top + (r.Height - h) / 2;
            int left = slot == null ? (w - gap) / 2 : slot == Slot.Left ? S(5) : S(3);
            using (var b = new SolidBrush(on ? Accent : Text2))
            {
                if (fill) g.FillRectangle(b, x, y, w, h);
                else
                {
                    g.FillRectangle(b, x, y, left, h);
                    g.FillRectangle(b, x + left + gap, y, w - left - gap, h);
                }
            }
            string side = slot == null ? null : slot.ToString();
            hits.Add(new Hit
            {
                Bounds = r,
                Click = () => { if (fill) dock.ToggleFull(slot.Value); else dock.Favour(slot); },
                Tip = fill ? (on ? "Put everything back" : side + " fills the screen") + " (Ctrl+Alt+F for the one in use)"
                    : (slot == null ? "Left and Right even" : side + " bigger") + " (Ctrl+Alt+B for the one in use)"
            });
        }

        void DrawItem(Graphics g, Item i, Font f, Rectangle r, int number, bool named)
        {
            Glow(g, r);
            if (i.Visible) using (var b = new SolidBrush(Accent)) g.FillRectangle(b, r.Left, r.Top + S(8), S(3), r.Height - S(16));
            int size = Math.Min(S(28), Math.Min(r.Width < S(28) ? r.Width * 4 / 5 : r.Width - S(2), r.Height - S(4)));
            var at = new Rectangle(r.Left + (r.Width - size) / 2, named ? r.Top + S(5) : r.Top + (r.Height - size) / 2, size, size);
            float opacity = !i.Running ? 0.45f : i.Visible ? 1f : 0.7f;
            if (i.Icon != null)
                using (var a = new System.Drawing.Imaging.ImageAttributes())
                {
                    a.SetColorMatrix(new System.Drawing.Imaging.ColorMatrix { Matrix33 = opacity });
                    g.DrawImage(i.Icon, at, 0, 0, i.Icon.Width, i.Icon.Height, GraphicsUnit.Pixel, a);
                }
            else DrawInitials(g, i.Name, at, opacity);
            if (named) Write(g, i.Name, f, i.Visible ? Text1 : Text2, new Rectangle(r.Left + S(3), r.Top + S(35), r.Width - S(4), S(16)));
            if (i.WantsYou) DrawAlert(g, new Rectangle(at.Right - S(6), at.Top - S(3), S(11), S(11)));
            AddItem(i, r, number);
        }

        static readonly Color[] Tiles =
        {
            Color.FromArgb(62, 120, 196), Color.FromArgb(128, 98, 200), Color.FromArgb(180, 88, 146), Color.FromArgb(36, 140, 134),
            Color.FromArgb(98, 138, 54), Color.FromArgb(170, 114, 34), Color.FromArgb(84, 114, 142), Color.FromArgb(172, 94, 66)
        };

        // For an app without an icon. The same name always gets the same colour.
        void DrawInitials(Graphics g, string name, Rectangle at, float opacity)
        {
            Color c = Tiles[(name ?? "").Sum(x => x) % Tiles.Length];
            int round = Math.Max(2, at.Width / 4);
            using (var path = new GraphicsPath())
            using (var b = new SolidBrush(Color.FromArgb((int)(255 * opacity), c)))
            using (var ink = new SolidBrush(Color.FromArgb((int)(255 * Math.Min(1, opacity + 0.25f)), Color.White)))
            using (var f = new Font("Segoe UI", at.Width * 0.44f, FontStyle.Bold, GraphicsUnit.Pixel))
            using (var middle = new StringFormat(StringFormat.GenericTypographic) { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap | StringFormatFlags.NoClip })
            {
                path.AddArc(at.Left, at.Top, round, round, 180, 90);
                path.AddArc(at.Right - round, at.Top, round, round, 270, 90);
                path.AddArc(at.Right - round, at.Bottom - round, round, round, 0, 90);
                path.AddArc(at.Left, at.Bottom - round, round, round, 90, 90);
                path.CloseFigure();
                g.FillPath(b, path);
                g.DrawString(Matching.Initials(name), f, ink, at, middle);
            }
        }

        void AddItem(Item i, Rectangle r, int number)
        {
            string key = number > 0 && number < 10 ? "Ctrl+Alt+" + number : null;
            hits.Add(new Hit { Bounds = r, Item = i, Key = key });
        }

        static void DrawAlert(Graphics g, Rectangle r)
        {
            using (var edge = new SolidBrush(Back)) g.FillEllipse(edge, r);
            r.Inflate(-r.Width / 6, -r.Width / 6);
            using (var b = new SolidBrush(Alarm)) g.FillEllipse(b, r);
        }

        // A window in Hold: its name, after a mark that is filled while something runs in
        // it, a ring for a terminal where nothing does or that waits, and a cross once it has closed.
        void DrawHeld(Graphics g, Item i, Font f, Rectangle r)
        {
            Glow(g, r);
            if (i.Visible) using (var b = new SolidBrush(Accent)) g.FillRectangle(b, r.Left, r.Top + S(3), S(2), r.Height - S(6));
            var dot = new Rectangle(r.Left + S(5), r.Top + (r.Height - S(7)) / 2, S(7), S(7));
            Color c = i.Ended ? Alarm : !i.Running ? Text2 : i.Hung ? Slow : Good;
            using (var pen = new Pen(c, 1.5f * scale))
            using (var b = new SolidBrush(c))
                if (i.Ended) { g.DrawLine(pen, dot.Left, dot.Top, dot.Right, dot.Bottom); g.DrawLine(pen, dot.Left, dot.Bottom, dot.Right, dot.Top); }
                else if (i.Running && (i.Hung || i.Program != "" && i.Busy != false || !i.IsHeldTerminal)) g.FillEllipse(b, dot);
                else g.DrawEllipse(pen, dot);
            bool alert = i.WantsYou && !i.Ended;
            Write(g, i.Label, f, i.Visible || alert ? Text1 : Text2, Rectangle.FromLTRB(dot.Right + S(2), r.Top, r.Right - (alert ? S(11) : 0), r.Bottom), TextFormatFlags.Left);
            if (alert) DrawAlert(g, new Rectangle(r.Right - S(10), r.Top + (r.Height - S(10)) / 2, S(10), S(10)));
            AddItem(i, r, 0);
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
