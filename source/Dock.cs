using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Management;
using System.Text.RegularExpressions;

namespace WindowDock
{
    // Finds, places, shows and hides the docked windows.
    public class Dock
    {
        public readonly Settings Settings;
        readonly string settingsPath, hiddenPath;
        readonly uint ownPid = (uint)Process.GetCurrentProcess().Id;
        readonly Dictionary<uint, string> exes = new Dictionary<uint, string>();
        readonly Dictionary<uint, string> profiles = new Dictionary<uint, string>();
        DateTime quietUntil;   // ignore state changes the dock itself just caused
        IntPtr dragging;
        Rectangle dragStart;

        public event Action Changed = delegate { };
        public event Action Arranged = delegate { };
        public event Action<string> Notice = delegate { };

        public Dock(string dir)
        {
            Directory.CreateDirectory(dir);
            settingsPath = Path.Combine(dir, "settings.json");
            hiddenPath = Path.Combine(dir, "hidden.txt");
            Settings = Settings.Load(settingsPath);
            RecoverHidden();
        }

        public void Save() { Settings.Save(settingsPath); }

        // Where the dock's own bar is, kept clear even if Windows has not yet reserved it.
        public Rectangle BarBounds;

        public Native.MonitorData Monitor
        {
            get
            {
                List<Native.MonitorData> all = Native.Monitors();
                Native.MonitorData m = Pick(all);
                if (m.Work.IntersectsWith(BarBounds))
                    m.Work = Settings.BarOnTop
                        ? Rectangle.FromLTRB(m.Work.Left, BarBounds.Bottom, m.Work.Right, m.Work.Bottom)
                        : Settings.DockOnLeft
                        ? Rectangle.FromLTRB(BarBounds.Right, m.Work.Top, m.Work.Right, m.Work.Bottom)
                        : Rectangle.FromLTRB(m.Work.Left, m.Work.Top, BarBounds.Left, m.Work.Bottom);
                return m;
            }
        }

        Native.MonitorData Pick(List<Native.MonitorData> all)
        {
            return all.FirstOrDefault(m => m.Device == Settings.Monitor)
                ?? all.OrderByDescending(m => m.Bounds.Width / (double)m.Bounds.Height).First();
        }

        public IEnumerable<Item> In(Slot s) { return Settings.Items.Where(i => i.Slot == s); }
        IEnumerable<Item> Placed(Slot s) { return In(s).Where(i => i.Visible && !i.Floating); }
        public bool IsOpen(Slot s) { return In(s).Any(i => i.Visible); }

        List<Slot> Shown()
        {
            return Settings.Items.Where(i => i.Visible && !i.Floating).Select(i => i.Slot).Distinct().ToList();
        }

        // ---- finding windows ----

        public List<WindowInfo> OpenWindows()
        {
            var list = new List<WindowInfo>();
            Native.EnumWindows(delegate(IntPtr h, IntPtr l)
            {
                if (!Native.IsWindowVisible(h) || Native.Cloaked(h) || Native.IsOverlay(h)) return true;
                string title = Native.Title(h);
                if (title.Length == 0) return true;
                WindowInfo w = Describe(h, title);
                if (w.Pid == ownPid) return true;
                if (w.Class == "Progman" || w.Class == "WorkerW" || w.Class.StartsWith("Shell_") || w.Class == "Windows.UI.Core.CoreWindow") return true;
                if (!Native.IsIconic(h))
                {
                    Rectangle r = Native.OuterRect(h);
                    if (r.Width < 60 || r.Height < 40) return true;
                }
                if (Matching.KeptOffScreen(w.Class, !Native.IsIconic(h) && Native.IsToolWindow(h), Native.OuterRect(h), Native.Monitors().Select(m => m.Bounds))) return true;
                list.Add(w);
                return true;
            }, IntPtr.Zero);
            var live = new HashSet<uint>(list.Select(w => w.Pid));
            foreach (uint p in exes.Keys.Where(p => !live.Contains(p)).ToArray()) { exes.Remove(p); profiles.Remove(p); }
            return list;
        }

        WindowInfo Describe(IntPtr h, string title)
        {
            uint pid = Native.Pid(h);
            string exe;
            if (!exes.TryGetValue(pid, out exe)) exes[pid] = exe = Native.ProcessPath(pid);
            string profile = "";
            if (Matching.IsBrowser(exe) && !profiles.TryGetValue(pid, out profile)) profiles[pid] = profile = BrowserProfile(pid);
            return new WindowInfo { Hwnd = h, Pid = pid, Title = title, Class = Native.Class(h), Exe = exe, Profile = profile ?? "", Shown = !Native.IsIconic(h), Locked = Native.Locked(h) };
        }

        // Some apps are really an Edge window with a profile folder of
        // their own. That folder tells them apart from normal browsing. Only the
        // folder is kept: the rest of the command line can hold a sign-in token.
        static string BrowserProfile(uint pid)
        {
            try
            {
                using (var q = new ManagementObjectSearcher("SELECT CommandLine FROM Win32_Process WHERE ProcessId=" + pid))
                using (var rows = q.Get())
                    foreach (ManagementBaseObject o in rows)
                    {
                        Match m = Regex.Match(Convert.ToString(o["CommandLine"]), "--user-data-dir=(?:\"([^\"]+)\"|([^\"]+?)(?=\"|\\s--|\\s*$))");
                        if (m.Success) return m.Groups[1].Value + m.Groups[2].Value;
                    }
            }
            catch (Exception) { }
            return "";
        }

        static bool OnScreen(IntPtr h) { return Native.IsWindowVisible(h) && !Native.IsIconic(h); }

        // Runs about once a second: picks up apps that opened or closed, and
        // windows the user minimised or restored without going through the dock.
        public void Refresh()
        {
            if (dragging != IntPtr.Zero) return;
            bool changed = false, relayout = false;
            foreach (Item i in Settings.Items.Where(i => i.Running).ToArray())
            {
                if (!Native.IsWindow(i.Hwnd) || Native.Pid(i.Hwnd) != i.Pid)
                {
                    relayout |= i.Visible;
                    Unbind(i);
                    changed = true;
                    continue;
                }
                if (DateTime.UtcNow < quietUntil) continue;
                bool now = OnScreen(i.Hwnd);
                if (now && i.HiddenByUs && Native.GetForegroundWindow() != i.Hwnd) { HideWindow(i); continue; }   // the app put it back by itself
                if (now && i.Visible) relayout |= Drifted(i);
                if (now == i.Visible) continue;
                changed = true;
                if (now) { Show(i, true); continue; }
                i.Visible = false;
                relayout = true;
            }

            List<Item> waiting = Settings.Items.Where(i => !i.Running || (!i.Visible && !i.HiddenByUs && !Native.IsWindowVisible(i.Hwnd))).ToList();
            if (waiting.Count > 0)
            {
                var taken = new HashSet<IntPtr>(Settings.Items.Where(i => i.Running).Select(i => i.Hwnd));
                foreach (var pair in Matching.Pair(waiting, OpenWindows().Where(w => !w.Locked && !taken.Contains(w.Hwnd)).ToList()))
                {
                    Bind(pair.Key, pair.Value);
                    changed = true;
                    if (pair.Value.Shown) Show(pair.Key, true);
                }
            }
            EndEmptyFull();
            if (relayout) Arrange();
            if (changed) Changed();
        }

        // Some popups manage their own size and place, and move back now
        // and then. When one changes height alone in Top, the slot follows it.
        bool Drifted(Item i)
        {
            if (i.Floating || !Native.Frameless(i.Hwnd) || System.Windows.Forms.Control.MouseButtons != System.Windows.Forms.MouseButtons.None) return false;
            Rectangle now = Native.FrameRect(i.Hwnd);
            if (now == i.PlacedAt) return false;
            if (now.Height != i.PlacedAt.Height)
            {
                i.OwnHeight = now.Height;
                FitTop(i, i.Slot);
                Save();
            }
            return true;
        }

        void Bind(Item i, WindowInfo w)
        {
            i.Hwnd = w.Hwnd;
            i.LeastWidth = i.LeastHeight = 0;
            i.Pid = w.Pid;
            bool updated = i.Exe != w.Exe || i.Window != w.Hwnd.ToInt64();
            i.Exe = w.Exe;
            i.Window = w.Hwnd.ToInt64();
            i.Visible = i.HiddenByUs = i.RaisedByUs = i.Floating = false;
            if (Native.Resizable(w.Hwnd)) i.OwnHeight = 0;
            else if (i.OwnHeight == 0 && w.Shown) i.OwnHeight = Native.FrameRect(w.Hwnd).Height;
            Bitmap icon = Native.WindowIcon(w.Hwnd, w.Exe);
            if (icon != null) i.Icon = icon;
            if (updated) Save();
        }

        static void Unbind(Item i)
        {
            i.Hwnd = IntPtr.Zero;
            i.Visible = i.HiddenByUs = i.RaisedByUs = i.Floating = false;
        }

        // ---- docking ----

        public Item Add(WindowInfo w, Slot slot)
        {
            Item i = Settings.Items.FirstOrDefault(x => x.Hwnd == w.Hwnd);
            if (i == null)
            {
                i = Before(w);
                if (i != null) Settings.Past.Remove(i); else i = Matching.FromWindow(w, slot);
                i.Title = w.Title;
                int same = Settings.Items.Count(x => x.Name == i.Name || x.Name.StartsWith(i.Name + " "));
                if (same > 0) i.Name += " " + (same + 1);
                Settings.Items.Add(i);
                Bind(i, w);
            }
            Slot from = i.Slot;
            FitTop(i, slot);
            i.Slot = slot;
            Show(i, true);
            Reveal(from);
            Save();
            return i;
        }

        // The entry this window had before it was removed from the dock, if any.
        Item Before(WindowInfo w)
        {
            return Matching.Pair(Settings.Past, new List<WindowInfo> { w }).Select(p => p.Key).FirstOrDefault();
        }

        public Slot Suggest(WindowInfo w)
        {
            Rectangle at = w.Shown ? Native.FrameRect(w.Hwnd) : Rectangle.Empty;
            Item before = Before(w);
            Slot slot = Matching.Suggest(w, before, Settings.Items.Concat(Settings.Past), at, Monitor.Work);
            if (before != null || Layout.IsPanel(slot)) return slot;
            Slot other = slot == Slot.Left ? Slot.Right : Slot.Left;
            return In(slot).Any() && !In(other).Any() ? other : slot;   // fill the empty half first
        }

        // Open windows that are not in the dock, by name.
        public List<WindowInfo> Undocked()
        {
            var docked = new HashSet<IntPtr>(Settings.Items.Select(i => i.Hwnd));
            return OpenWindows().Where(w => !docked.Contains(w.Hwnd)).OrderBy(w => w.Title, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        // Removed entries that none of these open windows belong to.
        public List<Item> Closed(List<WindowInfo> open)
        {
            var found = new HashSet<Item>(Matching.Pair(Settings.Past, open).Select(p => p.Key));
            return Settings.Past.Where(i => !found.Contains(i)).ToList();
        }

        // Puts a removed app back on the bar and starts it if possible.
        public void BringBack(Item i)
        {
            Settings.Past.Remove(i);
            Settings.Items.Add(i);
            Save();
            Changed();
            Launch(i);
        }

        public void Forget(Item i) { Settings.Past.Remove(i); Save(); }

        public void SendActive(Slot slot)
        {
            IntPtr h = Native.GetAncestor(Native.GetForegroundWindow(), 2);
            DockWindow(h, slot);
        }

        void DockWindow(IntPtr h, Slot slot)
        {
            WindowInfo w = OpenWindows().FirstOrDefault(x => x.Hwnd == h);
            if (w == null) return;
            if (w.Locked) { ExplainLocked(w.Title); return; }
            Add(w, slot);
            Changed();
        }

        void ExplainLocked(string name)
        {
            Notice(name + " runs as administrator, so Windows won't let the dock move it. To dock it, click \u2261 on the bar and choose \"Restart as administrator\".");
        }

        public void MoveTo(Item i, Slot slot)
        {
            Slot from = i.Slot;
            FitTop(i, slot);
            i.Slot = slot;
            if (i.Visible) { Show(i, true); Reveal(from); }
            Arrange();
            Save();
            Changed();
        }

        // The first window put in Top sets its height, so a small popup gets a small strip.
        void FitTop(Item i, Slot slot)
        {
            if (slot != Slot.Top || !i.Running || Native.IsIconic(i.Hwnd) || Native.IsZoomed(i.Hwnd) || In(Slot.Top).Any(o => o != i)) return;
            Settings.TopFraction = Layout.Clamp((i.OwnHeight > 0 ? i.OwnHeight : Native.FrameRect(i.Hwnd).Height) / (double)Monitor.Work.Height, Layout.TopMin, 0.3);
        }

        // When the shown window has moved out of Left or Right, bring up one waiting behind it.
        void Reveal(Slot slot)
        {
            if (Layout.IsPanel(slot) || IsOpen(slot)) return;
            Item next = In(slot).FirstOrDefault(i => i.Running);
            if (next != null) Show(next, false);
        }

        // Dragging a shown window between Left and Right trades places with the one there.
        void DropIn(Item i, Slot slot)
        {
            if (i.Slot != slot && i.Visible && !i.Floating && !Layout.IsPanel(i.Slot) && !Layout.IsPanel(slot))
                foreach (Item other in Placed(slot).ToArray()) other.Slot = i.Slot;
            i.Slot = slot;
        }

        public void MoveUp(Item i)
        {
            List<Item> group = In(i.Slot).ToList();
            int at = group.IndexOf(i);
            if (at < 1) return;
            int a = Settings.Items.IndexOf(group[at - 1]), b = Settings.Items.IndexOf(i);
            Settings.Items[a] = i;
            Settings.Items[b] = group[at - 1];
            Arrange();
            Save();
            Changed();
        }

        public void Remove(Item i)
        {
            if (i.Running)
            {
                Lower(i);
                if (i.HiddenByUs) Native.ShowWindow(i.Hwnd, Native.SW_SHOWNOACTIVATE);
            }
            Settings.Items.Remove(i);
            Unbind(i);
            Settings.Remember(i);
            SaveHidden();
            Arrange();
            Save();
            Changed();
        }

        // ---- showing and hiding ----

        // Left and Right show one window at a time. In a panel each window is on or
        // off by itself, unless the user asks for only this one.
        public void Toggle(Item i, bool only)
        {
            if (!i.Running) { Launch(i); return; }
            if (i.Visible && !i.Floating && !(only && Placed(i.Slot).Count() > 1)) Hide(i); else Show(i, !only);
            Changed();
        }

        // Puts a window in its slot. Unless it goes alongside, whatever was
        // there is hidden, so a slot shows one thing at a time.
        public void Show(Item i, bool alongside)
        {
            if (!Reachable(i)) return;
            Quiet();
            // They count as gone from here on, but stay up until this window covers them.
            Item[] leaving = alongside && Layout.IsPanel(i.Slot) ? new Item[0]
                : In(i.Slot).Where(o => o != i && o.Visible && !o.Floating && Reachable(o)).ToArray();
            foreach (Item o in leaving) o.Visible = false;
            if (Settings.Full != null && !Layout.IsPanel(i.Slot) && i.Slot != Settings.Full)
            {
                aside.RemoveAll(o => o.Slot == i.Slot);   // this one takes the place of what was there
                PutBack();
            }
            i.Floating = false;
            i.Visible = true;
            if (Native.IsZoomed(i.Hwnd)) Native.ShowWindow(i.Hwnd, Native.SW_RESTORE);
            else if (!OnScreen(i.Hwnd)) Native.ShowWindow(i.Hwnd, Native.SW_SHOWNOACTIVATE);
            i.HiddenByUs = false;
            SaveHidden();
            Arrange();
            Raise(i);
            foreach (Item o in leaving) HideWindow(o);
        }

        // The user opened a window without the dock, from the taskbar or with Alt+Tab.
        // Acting on it at once makes the swap look like one step.
        public void Opened(IntPtr h)
        {
            if (dragging != IntPtr.Zero) return;
            Item i = Settings.Items.FirstOrDefault(x => x.Running && x.Hwnd == h);
            if (i == null || i.Visible || !OnScreen(h)) return;
            if (i.HiddenByUs && Native.GetForegroundWindow() != h) return;   // it only showed itself
            Show(i, true);
            Changed();
        }

        public void Hide(Item i)
        {
            HideWindow(i);
            EndEmptyFull();
            Arrange();
        }

        void HideWindow(Item i)
        {
            if (!Reachable(i)) return;
            Quiet();
            Lower(i);
            i.Visible = false;
            if (Native.CanMinimize(i.Hwnd))
            {
                // Plain minimising also brings some other window forward, which must
                // not happen when the user is already in another one.
                bool inUse = Native.GetForegroundWindow() == i.Hwnd;
                Native.ShowWindow(i.Hwnd, inUse ? Native.SW_MINIMIZE : Native.SW_SHOWMINNOACTIVE);
                return;
            }
            i.HiddenByUs = true;
            SaveHidden();   // written first, so a crash cannot lose the window
            Native.ShowWindow(i.Hwnd, Native.SW_HIDE);
        }

        // Gives Left or Right more room; null makes them even.
        public void Favour(Slot? slot)
        {
            Settings.Split = slot == Slot.Left ? Settings.BigShare : slot == Slot.Right ? 1 - Settings.BigShare : 0.5;
            Save();
            Arrange();
            Changed();
        }

        public bool Favours(Slot? slot)
        {
            double d = Settings.Split - 0.5;
            return slot == null ? Math.Abs(d) < 0.01 : slot == Slot.Left ? d >= 0.01 : d <= -0.01;
        }

        Item Active()
        {
            IntPtr h = Native.GetAncestor(Native.GetForegroundWindow(), 2);
            return Settings.Items.FirstOrDefault(x => x.Running && x.Hwnd == h);
        }

        // Swaps the window in use for the next one that shares its slot.
        public void Flick()
        {
            Item now = Active() ?? In(Slot.Left).FirstOrDefault(i => i.Visible);
            if (now == null) return;
            List<Item> open = In(now.Slot).Where(i => i.Running).ToList();
            if (open.Count < 2) { Notice("Only one window is open in the " + now.Slot + " slot."); return; }
            Item next = open[(open.IndexOf(now) + 1) % open.Count];
            Show(next, false);
            Native.SetForegroundWindow(next.Hwnd);
            Changed();
        }

        // More room for the window in use; again to go back to even.
        public void FavourActive()
        {
            Item i = Active();
            Slot slot = i != null && !Layout.IsPanel(i.Slot) ? i.Slot : Slot.Left;
            Favour(Favours(slot) ? (Slot?)null : slot);
        }

        public void TogglePanel(Slot slot)
        {
            List<Item> panel = In(slot).ToList();
            if (IsOpen(slot))
            {
                foreach (Item i in panel) i.WasShown = i.Visible;
                foreach (Item i in panel.Where(i => i.Visible)) HideWindow(i);
                Arrange();
            }
            else
            {
                List<Item> back = panel.Where(i => i.Running && i.WasShown).ToList();
                if (back.Count == 0) back = panel.Where(i => i.Running).Take(1).ToList();
                if (back.Count == 0) Notice("Nothing in the " + slot + " slot is open yet.");
                foreach (Item i in back) Show(i, true);
            }
            Changed();
        }

        // ---- giving one window the whole screen ----

        List<Item> aside = new List<Item>();   // what was hidden to make room, to put back after

        public bool IsFull(Slot slot) { return Settings.Full == slot; }

        public void FullActive()
        {
            Item i = Active();
            ToggleFull(i != null && !Layout.IsPanel(i.Slot) ? i.Slot : Settings.Full ?? Slot.Left);
        }

        public void ToggleFull(Slot slot)
        {
            bool ending = Settings.Full == slot;
            PutBack();
            if (!ending)
            {
                Item main = In(slot).FirstOrDefault(i => i.Visible) ?? In(slot).FirstOrDefault(i => i.Running);
                if (main == null) Notice("Nothing in the " + slot + " slot is open yet.");
                else
                {
                    aside = Settings.Items.Where(i => i != main && i.Visible && !i.Floating).ToList();
                    foreach (Item i in aside) HideWindow(i);
                    Settings.Full = slot;
                    Show(main, false);
                }
            }
            Changed();
        }

        // The window that filled the screen was hidden or closed.
        void EndEmptyFull()
        {
            if (Settings.Full != null && !Placed(Settings.Full.Value).Any()) PutBack();
        }

        void PutBack()
        {
            Settings.Full = null;
            foreach (Item i in aside.Where(i => i.Running && !i.Visible)) Show(i, true);
            aside.Clear();
        }

        void Launch(Item i)
        {
            if (OpenWindows().Any(w => w.Locked && Matching.SamePath(w.Exe, i.Exe))) { ExplainLocked(i.Name); return; }
            string[] runtimes = { "python", "pythonw", "node", "java", "javaw", "electron", "applicationframehost" };
            bool standalone = File.Exists(i.Exe) && !runtimes.Contains(Matching.ExeName(i.Exe).ToLowerInvariant())
                && (!Matching.IsBrowser(i.Exe) || Matching.IsBrowserWindow(i.Exe, i.Title));
            if (!standalone) { Notice(i.Name + " isn't open. Start it as usual and it will go to its slot."); return; }
            try
            {
                // Through Explorer, so apps don't inherit administrator rights from the dock.
                if (Program.IsAdmin) Process.Start("explorer.exe", "\"" + i.Exe + "\"");
                else Process.Start(new ProcessStartInfo(i.Exe) { WorkingDirectory = Path.GetDirectoryName(i.Exe), UseShellExecute = true });
            }
            catch (Exception e) { Notice("Could not start " + i.Name + ": " + e.Message); }
        }

        bool Reachable(Item i) { return i.Running && Native.IsWindow(i.Hwnd) && !Native.IsHungAppWindow(i.Hwnd); }
        void Quiet() { quietUntil = DateTime.UtcNow.AddMilliseconds(900); }

        // Bring forward without taking the keyboard away from what the user is typing in.
        void Raise(Item i)
        {
            const uint flags = Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE;
            bool own = Native.TopMost(i.Hwnd) && !i.RaisedByUs;
            if (own) return;
            bool floats = i.Slot == Slot.Side && Settings.SideFloats;
            if (!floats && !i.RaisedByUs && Native.GetForegroundWindow() == i.Hwnd) return;   // already in front
            Native.SetWindowPos(i.Hwnd, Native.TOPMOST, 0, 0, 0, 0, flags);
            i.RaisedByUs = floats;
            if (!i.RaisedByUs) Native.SetWindowPos(i.Hwnd, Native.NOTOPMOST, 0, 0, 0, 0, flags);
        }

        static void Lower(Item i)
        {
            if (!i.RaisedByUs) return;
            i.RaisedByUs = false;
            Native.SetWindowPos(i.Hwnd, Native.NOTOPMOST, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
        }

        // ---- placing ----

        public void Arrange()
        {
            Quiet();
            Native.MonitorData mon = Monitor;
            int before = Limits();
            PlaceAll(mon);
            // Some windows will not go as small as their part of
            // the side panel. Rather than let them cover a neighbour, make room and place again.
            if (Limits() != before) PlaceAll(mon);
            Arranged();
        }

        // How far down the bar must start to leave room for a Top slot that runs over it.
        public int BarDrop
        {
            get { return Layout.TopCoversBar(Settings) && Placed(Slot.Top).Any() ? Layout.TopHeight(Monitor.Work, Settings) : 0; }
        }

        int Limits() { return Placed(Slot.Side).Sum(i => i.LeastWidth + i.LeastHeight); }

        // Forgets those sizes, so a new size chosen by the user is tried afresh.
        public void ForgetLimits() { foreach (Item i in Settings.Items) i.LeastWidth = i.LeastHeight = 0; }

        void PlaceAll(Native.MonitorData mon)
        {
            Settings.SideLeast = Placed(Slot.Side).Select(i => i.LeastWidth).DefaultIfEmpty().Max();
            List<Slot> shown = Shown();
            foreach (Slot slot in shown)
            {
                List<Item> here = Placed(slot).ToList();
                Rectangle all = Layout.SlotRect(mon.Work, Settings, slot, shown);
                IList<double> shares = here.Select(i => i.Share).ToList();
                Rectangle[] rects = slot == Slot.Side
                    ? Layout.Stack(all, shares, here.Select(i => i.LeastHeight).ToList(), here.Select(i => i.OwnHeight).ToList())
                    : Layout.Share(all, shares, true);
                for (int k = 0; k < here.Count; k++)
                {
                    if (slot != Slot.Side || !Settings.SideFloats) Lower(here[k]);
                    Place(here[k], rects[k], mon);
                }
            }
        }

        void Place(Item i, Rectangle to, Native.MonitorData mon)
        {
            IntPtr h = i.Hwnd;
            if (!Reachable(i) || !OnScreen(h)) return;
            if (!Native.IsZoomed(h) && Native.OuterRect(h) == mon.Bounds) return;   // full-screen video or game
            if (Native.IsZoomed(h)) Native.ShowWindow(h, Native.SW_RESTORE);

            bool resizable = Native.Resizable(h) || Native.Frameless(h);
            // Twice, because crossing to a screen with other scaling changes the borders.
            for (int pass = 0; pass < 2; pass++)
            {
                Rectangle outer = Native.OuterRect(h), frame = Native.FrameRect(h);
                int w = resizable ? to.Width + outer.Width - frame.Width : outer.Width;
                int t = resizable ? to.Height + outer.Height - frame.Height : outer.Height;
                int x = to.Left - (frame.Left - outer.Left), y = to.Top - (frame.Top - outer.Top);
                if (outer == new Rectangle(x, y, w, t)) break;   // already there
                Native.SetWindowPos(h, IntPtr.Zero, x, y, w, t, Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
            }

            // Fixed-size windows, and those that refuse to go this narrow, stay on the screen.
            Rectangle got = Native.FrameRect(h);
            if (got.Width > to.Width + 2) i.LeastWidth = got.Width;
            if (got.Height > to.Height + 2) i.LeastHeight = got.Height;
            int dx = 0;
            if (i.Slot == Slot.Side && !Settings.DockOnLeft) dx = to.Right - got.Right;
            else if (got.Right > Math.Max(mon.Work.Right, to.Right)) dx = Math.Max(mon.Work.Right, to.Right) - got.Right;
            if (dx != 0)
            {
                Rectangle o = Native.OuterRect(h);
                Native.SetWindowPos(h, IntPtr.Zero, o.Left + dx, o.Top, 0, 0, Native.SWP_NOSIZE | Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
            }
            i.PlacedAt = Native.FrameRect(h);
        }

        // ---- dragging with the mouse ----

        public void DragStarted(IntPtr h) { dragging = h; dragStart = Native.FrameRect(h); }

        // When the window was dropped on the bar, onBar is the slot there and before the button it goes in front of.
        public void DragEnded(IntPtr h, Point cursor, bool shift, Slot? onBar, Item before)
        {
            bool known = dragging == h;
            dragging = IntPtr.Zero;
            if (!known || !Native.IsWindow(h)) return;
            Native.MonitorData mon = Monitor;
            Item i = Settings.Items.FirstOrDefault(x => x.Hwnd == h);
            if (onBar != null && (i == null || Native.FrameRect(h).Size == dragStart.Size))
            {
                if (i == null) DockWindow(h, onBar.Value);
                i = Settings.Items.FirstOrDefault(x => x.Hwnd == h);
                if (i == null) return;
                Slot from = i.Slot;
                Reorder(i, onBar.Value, before);
                Show(i, true);
                Reveal(from);
                Changed();
                return;
            }
            if (i == null)
            {
                if (shift && mon.Work.Contains(cursor)) DockWindow(h, Layout.SlotAt(mon.Work, Settings, Shown(), cursor));
                return;
            }
            Rectangle now = Native.FrameRect(h);
            if (now == dragStart || Native.IsZoomed(h) || i.Floating && !mon.Work.Contains(cursor)) return;
            if (now.Width != dragStart.Width || now.Height != dragStart.Height)
            {
                List<Slot> shown = Shown();
                bool leftEdge = Math.Abs(now.Left - dragStart.Left) > Math.Abs(now.Right - dragStart.Right);
                bool topEdge = Math.Abs(now.Top - dragStart.Top) > Math.Abs(now.Bottom - dragStart.Bottom);
                if (!i.Floating)
                {
                    bool across = i.Slot == Slot.Top;
                    int more = across
                        ? (leftEdge ? dragStart.Left - now.Left : now.Right - dragStart.Right)
                        : (topEdge ? dragStart.Top - now.Top : now.Bottom - dragStart.Bottom);
                    bool line = Layout.IsPanel(i.Slot) && MoveLine(i, across ? leftEdge : topEdge, more);
                    if (!(line && across) && now.Width != dragStart.Width) Layout.DragEdge(mon.Work, Settings, shown, leftEdge ? dragStart.Left : dragStart.Right, leftEdge ? now.Left : now.Right, 60);
                    if (!(line && !across) && now.Height != dragStart.Height) Layout.DragEdgeDown(mon.Work, Settings, shown, topEdge ? dragStart.Top : dragStart.Bottom, topEdge ? now.Top : now.Bottom, 60);
                    ForgetLimits();
                    Save();
                }
                Arrange();
            }
            else if (!mon.Bounds.Contains(cursor))
            {
                Lower(i);
                i.Floating = true;
                Arrange();
            }
            else
            {
                Slot from = i.Slot;
                DropIn(i, Layout.SlotAt(mon.Work, Settings, Shown(), cursor));
                Show(i, true);
                Reveal(from);
                Save();
            }
            Changed();
        }

        // The edge between two windows in one panel was dragged. Gives i that many more
        // pixels, taken from its neighbour. False if there is no neighbour on that side.
        bool MoveLine(Item i, bool before, int pixels)
        {
            List<Item> here = Placed(i.Slot).Where(Stretches).ToList();
            int n = here.IndexOf(i), other = before ? n - 1 : n + 1;
            if (pixels == 0 || n < 0 || other < 0 || other >= here.Count) return false;
            Rectangle panel = Layout.SlotRect(Monitor.Work, Settings, i.Slot, Shown());
            double size = i.Slot == Slot.Top ? panel.Width : panel.Height - Placed(Slot.Side).Sum(x => x.OwnHeight);
            double by = pixels / size * here.Sum(x => x.Share);
            Layout.MoveLine(here, Math.Min(n, other), before ? -by : by);
            return true;
        }

        // In the side panel, a popup with its own height is not stretched to share the space.
        static bool Stretches(Item i) { return i.Slot != Slot.Side || i.OwnHeight == 0; }

        public bool HasCompany(Item i) { return Layout.IsPanel(i.Slot) && i.Visible && Stretches(i) && Placed(i.Slot).Count(Stretches) > 1; }

        public void Grow(Item i, bool more)
        {
            i.Share = Layout.Clamp(i.Share * (more ? 1.3 : 1 / 1.3), 0.1, 10);
            Arrange();
            Save();
        }

        // Puts an item in front of another in the same slot, or last when there is none.
        public void Reorder(Item i, Slot slot, Item before)
        {
            if (before == i) return;
            Settings.Items.Remove(i);
            Settings.Items.Insert(before == null ? Settings.Items.Count : Settings.Items.IndexOf(before), i);
            MoveTo(i, slot);
        }

        // ---- windows hidden outright ----

        void SaveHidden()
        {
            string[] lines = Settings.Items.Where(i => i.Running && i.HiddenByUs).Select(i => i.Hwnd.ToInt64() + " " + i.Pid).ToArray();
            if (lines.Length == 0) { File.Delete(hiddenPath); return; }
            File.WriteAllLines(hiddenPath, lines);
        }

        void RecoverHidden()
        {
            if (!File.Exists(hiddenPath)) return;
            foreach (string line in File.ReadAllLines(hiddenPath))
            {
                string[] p = line.Split(new[] { ' ' });
                long h; uint pid;
                if (p.Length != 2 || !long.TryParse(p[0], out h) || !uint.TryParse(p[1], out pid)) continue;
                IntPtr hwnd = new IntPtr(h);
                if (Native.IsWindow(hwnd) && Native.Pid(hwnd) == pid) Native.ShowWindow(hwnd, Native.SW_SHOWNOACTIVATE);
            }
            File.Delete(hiddenPath);
        }

        public void Release()
        {
            PutBack();
            foreach (Item i in Settings.Items.Where(Reachable))
            {
                Lower(i);
                if (i.HiddenByUs) { Native.ShowWindow(i.Hwnd, Native.SW_SHOWNOACTIVATE); i.HiddenByUs = false; }
            }
            SaveHidden();
        }
    }
}
