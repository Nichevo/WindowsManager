using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Text.RegularExpressions;

namespace WindowDock
{
    // Finds, places, shows and hides the docked windows.
    public class Dock
    {
        public readonly Settings Settings;
        public readonly Feeds Feeds;
        readonly string settingsPath, hiddenPath, pastPath, openedPath;
        readonly Icons icons;
        readonly uint ownPid = (uint)Process.GetCurrentProcess().Id;
        bool asked = true;   // what comes to the front now, the user asked for
        readonly Dictionary<uint, string> exes = new Dictionary<uint, string>();
        readonly Dictionary<uint, string> profiles = new Dictionary<uint, string>();
        readonly Dictionary<uint, bool> locked = new Dictionary<uint, bool>();
        readonly HashSet<IntPtr> takenOut = new HashSet<IntPtr>();   // windows the user removed from the dock, not to be put back by itself
        DateTime quietUntil;   // ignore state changes the dock itself just caused
        DateTime nextLook, nextTabs, nextTidy, nextPast = DateTime.UtcNow.AddMinutes(10);
        IntPtr dragging;
        Rectangle dragStart;
        Point dragFrom;        // where the mouse was then
        bool dragOver;         // it seemed to have ended the last time the dock looked
        bool unsaved;          // the settings could not be written
        bool swept;            // "Show desktop" took away the window that filled the screen
        int emptyLooks;
        Rectangle placedIn;    // the room there was when the windows were last placed
        Native.MonitorData lastMonitor;

        public event Action Changed = delegate { };
        public event Action Arranged = delegate { };
        public event Action DragLost = delegate { };
        public event Action CoverChanged = delegate { };
        public event Action<string> Notice = delegate { };

        // One folder for what the dock remembers, and one where other apps leave their numbers and alerts.
        public Dock(string dir, string feeds)
        {
            Directory.CreateDirectory(dir);
            Feeds = new Feeds(feeds);
            settingsPath = Path.Combine(dir, "settings.json");
            hiddenPath = Path.Combine(dir, "hidden.txt");
            pastPath = Path.Combine(dir, "history.txt");
            openedPath = Path.Combine(dir, "opened.txt");
            Feeds.LoadPast(pastPath, DateTime.UtcNow);
            Settings = Settings.Load(settingsPath);
            icons = new Icons(Path.Combine(dir, "icons"));
            Switches = Switch.Load(Path.Combine(dir, "switches.json"));
            entries = AppEntry.Load(Path.Combine(dir, "menu.json"));
            RecoverHidden();
        }

        public readonly List<Switch> Switches;
        readonly List<AppEntry> entries;

        // What to add to the menu now: its text, and what starts it.
        public List<KeyValuePair<string, Action>> Entries()
        {
            var list = new List<KeyValuePair<string, Action>>();
            foreach (AppEntry a in entries)
            {
                Feed f = Feeds.All.FirstOrDefault(x => string.Equals(x.Key, a.App, StringComparison.OrdinalIgnoreCase));
                if (f == null || !a.Fits(f.Open)) continue;
                AppEntry e = a;
                list.Add(new KeyValuePair<string, Action>(e.Text, () => Open(f, e, "\"" + e.Text + "\" in the menu")));
            }
            return list;
        }

        void Open(Feed f, AppEntry e, string why)
        {
            Native.AllowSetForegroundWindow(-1);   // the copy that is running may come to the front
            Start(f.App, f.Open, e.With, why);
        }

        // What a click on its numbers opens, if that isn't just the app.
        AppEntry ForNumbers(Feed f) { return entries.FirstOrDefault(a => a.Numbers && string.Equals(f.Key, a.App, StringComparison.OrdinalIgnoreCase) && a.Fits(f.Open)); }

        public string NumbersOpen(Feed f) { AppEntry e = ForNumbers(f); return e == null ? "" : e.Text; }

        public void GoToNumber(Feed f, Figure n)
        {
            string why = "its number \"" + n.Label + "\" on the bar";
            AppEntry e = ForNumbers(f);
            if (e == null) GoTo(f, why); else Open(f, e, why);
        }

        // A click on one, or a choice from its menu.
        public void Turn(Switch s, string with)
        {
            Note(s.Title, with == s.TurnOn ? "turned on from the bar" : with == s.TurnOff ? "turned off from the bar" : "its menu");
            SynchronizationContext here = SynchronizationContext.Current;
            s.Run(with, t => here.Post(delegate { Notice(t); }, null));
        }

        public void Save() { unsaved = !Settings.Save(settingsPath); }

        // Where the dock's own bar is, kept clear even if Windows has not yet reserved it.
        public Rectangle BarBounds;

        public Native.MonitorData Monitor
        {
            get
            {
                List<Native.MonitorData> all = Native.Monitors();
                Native.MonitorData m = lastMonitor = Pick(all) ?? lastMonitor;   // for a moment there can be none, as when the screens wake up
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
                ?? all.OrderByDescending(m => m.Bounds.Width / (double)m.Bounds.Height).FirstOrDefault();
        }

        public IEnumerable<Item> In(Slot s) { return Settings.Items.Where(i => i.Slot == s); }
        IEnumerable<Item> Placed(Slot s) { return In(s).Where(InPlace); }
        public bool IsOpen(Slot s) { return In(s).Any(i => i.Visible); }

        // On screen in its slot, as opposed to dragged away or opened from Hold.
        static bool InPlace(Item i) { return i.Visible && !i.Floating && i.Slot != Slot.Hold; }

        List<Slot> Shown() { return Settings.Items.Where(InPlace).Select(i => i.Slot).Distinct().ToList(); }

        // ---- finding windows ----

        public List<WindowInfo> OpenWindows()
        {
            var list = new List<WindowInfo>();
            var live = new HashSet<uint>();
            List<Rectangle> screens = Native.Monitors().Select(m => m.Bounds).ToList();
            Native.EnumWindows(delegate(IntPtr h, IntPtr l)
            {
                if (!Native.IsWindowVisible(h) || Native.Cloaked(h) || Native.IsOverlay(h, screens)) return true;
                string title = Native.Title(h);
                if (title.Length == 0) return true;
                uint pid = Native.Pid(h);
                live.Add(pid);
                if (pid == ownPid) return true;
                string cls = Native.Class(h);
                if (cls == "Progman" || cls == "WorkerW" || cls.StartsWith("Shell_") || cls == "Windows.UI.Core.CoreWindow") return true;
                WindowInfo w = Describe(h, title);
                if (!Native.IsIconic(h))
                {
                    Rectangle r = Native.OuterRect(h);
                    if (r.Width < 60 || r.Height < 40) return true;
                }
                if (Matching.KeptOffScreen(w.Class, !Native.IsIconic(h) && Native.IsToolWindow(h), Native.OuterRect(h), screens)) return true;
                list.Add(w);
                return true;
            }, IntPtr.Zero);
            foreach (uint p in exes.Keys.Where(p => !live.Contains(p)).ToArray()) { exes.Remove(p); profiles.Remove(p); locked.Remove(p); }
            return list;
        }

        WindowInfo Describe(IntPtr h, string title)
        {
            uint pid = Native.Pid(h);
            string exe;
            if (!exes.TryGetValue(pid, out exe)) exes[pid] = exe = Native.ProcessPath(pid);
            string profile = "";
            if (Matching.IsBrowser(exe) && !profiles.TryGetValue(pid, out profile)) profiles[pid] = profile = BrowserProfile(pid);
            bool admin;   // asked once per program, as a window that hangs would keep the dock waiting
            if (!locked.TryGetValue(pid, out admin) && !Native.IsHungAppWindow(h)) locked[pid] = admin = Native.Locked(h);
            return new WindowInfo { Hwnd = h, Pid = pid, Title = title, Class = Native.Class(h), Exe = exe, Profile = profile ?? "", Shown = !Native.IsIconic(h), Locked = admin };
        }

        // Some apps are really an Edge window with a profile folder of
        // their own. That folder tells them apart from normal browsing. Only the
        // folder is kept: the rest of the command line can hold a sign-in token.
        static string BrowserProfile(uint pid)
        {
            Match m = Regex.Match(Native.CommandLine(pid), "--user-data-dir=(?:\"([^\"]+)\"|([^\"]+?)(?=\"|\\s--|\\s*$))");
            return m.Groups[1].Value + m.Groups[2].Value;
        }

        static bool OnScreen(IntPtr h) { return Native.IsWindowVisible(h) && !Native.IsIconic(h); }

        // Runs about once a second: picks up apps that opened or closed, and
        // windows the user minimised or restored without going through the dock.
        public void Refresh()
        {
            bool changed = false, relayout = false;
            if (dragging != IntPtr.Zero)
            {
                bool still = Native.Dragged(dragging);
                if (still || !dragOver) { dragOver = !still; return; }
                dragging = IntPtr.Zero;   // its end was never reported, as when the window closed meanwhile
                DragLost();
                relayout = true;
            }
            if (unsaved) Save();
            LookForVideo();   // before anything is brought forward
            relayout |= Monitor.Work != placedIn;   // another bar came, went or changed its size
            if (DateTime.UtcNow > nextTabs)   // in case Windows put a button back
            {
                nextTabs = DateTime.UtcNow.AddSeconds(30);
                foreach (Item i in Settings.Items.Where(i => !i.AltTab || !Native.HasOwner(i.Hwnd))) i.TabTries = Math.Max(i.TabTries, 1);
            }
            if (DateTime.UtcNow > nextPast)   // in case the dock doesn't get to end by itself
            {
                nextPast = DateTime.UtcNow.AddMinutes(10);
                Feeds.SavePast(pastPath);
            }
            IntPtr front = Native.GetForegroundWindow();
            bool desktop = front == IntPtr.Zero || Native.Class(front) == "WorkerW" || Native.Class(front) == "Progman";   // "Show desktop" minimised everything
            var opened = new List<Item>();
            foreach (Item i in Settings.Items.Where(i => i.Running).ToArray())
            {
                if (!Native.IsWindow(i.Hwnd) || Native.Pid(i.Hwnd) != i.Pid)
                {
                    relayout |= InPlace(i);
                    WindowClosed(i);
                    changed = true;
                    continue;
                }
                KeepTab(i);
                changed |= LookAgain(i);
                int unread = Matching.Unread(Native.Title(i.Hwnd));
                if (unread > i.Unread && !i.Alert && front != i.Hwnd) changed = i.Alert = true;
                i.Unread = unread;
                if (DateTime.UtcNow < quietUntil) continue;
                bool now = OnScreen(i.Hwnd);
                if (now && i.HiddenByUs && front != i.Hwnd) { HideWindow(i); continue; }   // the app put it back by itself, see HideAgain
                if (i.Slot == Slot.Hold)
                {
                    bool put = !now && !i.HiddenByUs && !desktop;   // minimising one puts it away
                    bool left = now && i.Settling && !desktop && Whose(front) != i && Native.Pid(front) != ownPid;
                    if (put || left) HideWindow(i); else if (now && !i.Visible) Show(i, true); else continue;
                    changed = true;
                    continue;
                }
                if (now && i.Visible) relayout |= Drifted(i);
                if (now == i.Visible) continue;
                changed = true;
                if (now) { opened.Add(i); continue; }
                i.Visible = false;
                relayout = true;
            }
            asked = false;
            Show(opened, true);
            asked = true;
            opened.Clear();

            List<Item> waiting = Settings.Items.Where(i => !i.Running || (!i.Visible && !i.HiddenByUs && !Native.IsWindowVisible(i.Hwnd))).Concat(Settings.HeldBefore).ToList();
            if (waiting.Count > 0 || Settings.HoldTerminals)
            {
                var taken = new HashSet<IntPtr>(Settings.Items.Where(i => i.Running).Select(i => i.Hwnd));
                List<WindowInfo> free = OpenWindows().Where(w => !w.Locked && !taken.Contains(w.Hwnd)).ToList();
                takenOut.RemoveWhere(h => !Native.IsWindow(h));
                List<WindowInfo> welcome = free.Where(w => !takenOut.Contains(w.Hwnd)).ToList();
                if (waiting.Any(i => !string.IsNullOrEmpty(i.Command))) ReadCommands(welcome.Where(w => Matching.IsTerminal(w.Class)).ToList());
                foreach (var pair in Matching.Pair(waiting, welcome))
                {
                    bool same = pair.Key.Window == pair.Value.Hwnd.ToInt64();
                    if (Settings.HeldBefore.Remove(pair.Key)) Settings.Items.Add(pair.Key);
                    Bind(pair.Key, pair.Value);
                    free.Remove(pair.Value);
                    changed = true;
                    if (pair.Key.Slot == Slot.Hold) { Rejoin(pair.Key, same); continue; }
                    bool away = pair.Key.Away && same;   // hidden when the dock closed, so it is again when the dock is back
                    pair.Key.Away = false;
                    if (away) { HideWindow(pair.Key); Save(); }
                    else if (pair.Value.Shown) opened.Add(pair.Key);
                }
                asked = false;
                Show(opened, true);
                asked = true;
                foreach (Item i in Settings.Items.Where(i => i.IsHeldTerminal && !i.Running && !i.Ended).ToArray())
                {
                    Settings.RememberHeld(i);
                    changed = true;
                    Save();
                }
                if (Settings.HoldTerminals && !desktop)
                    foreach (WindowInfo w in free.Where(w => !w.Shown && Matching.IsTerminal(w.Class))) { Add(w, Slot.Hold); changed = true; }
            }
            Item seen = Whose(front);
            if (seen != null && seen.Alert) { seen.Alert = false; changed = true; }
            changed |= Look();
            changed |= ReadFeeds();
            foreach (Switch s in Switches) changed |= s.Look();
            changed |= KeepTasks() | KeepCards();
            if (DateTime.UtcNow > nextTidy)
            {
                nextTidy = DateTime.UtcNow.AddMinutes(10);
                changed |= TidyClosed();
            }
            LookAtFull(desktop ? front : IntPtr.Zero);
            if (relayout) Arrange();
            if (changed) Changed();
        }

        void WindowClosed(Item i)
        {
            bool away = i.Slot == Slot.Hold && i.Away;
            Unbind(i);
            i.Away = false;
            i.Ended = away;   // the user could not have seen it go
            if (away) i.News = "Closed at " + DateTime.Now.ToShortTimeString();
        }

        // Some popups manage their own size and place, and move back now
        // and then. When one changes height alone in Top, the slot follows it.
        bool Drifted(Item i)
        {
            if (i.Floating || !Native.Frameless(i.Hwnd) || Native.MouseDown() || Native.Fills(i.Hwnd, Monitor.Bounds)) return false;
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
            if (i.Owned && i.Hwnd != w.Hwnd) Native.TakeOwner(i.Hwnd);   // the one before is still there, out of sight
            i.Hwnd = w.Hwnd;
            i.LeastWidth = i.LeastHeight = 0;
            i.Pid = w.Pid;
            bool updated = i.Exe != w.Exe || i.Window != w.Hwnd.ToInt64();
            i.Exe = w.Exe;
            i.Window = w.Hwnd.ToInt64();
            i.Visible = i.HiddenByUs = i.RaisedByUs = i.Floating = i.Settling = i.Alert = i.Ended = i.TabGone = i.Owned = i.TabShown = false;
            i.News = null;
            i.Unread = Matching.Unread(w.Title);
            i.TabTries = 3;
            if (Native.Resizable(w.Hwnd)) i.OwnHeight = 0;
            else if (i.OwnHeight == 0 && w.Shown) i.OwnHeight = Native.FrameRect(w.Hwnd).Height;
            if (i.Icon == null) i.Icon = icons.Find(i);   // better than what a window can have at first
            if (i.Icon == null) updated |= FindIcon(i);
            i.Looks = 3;
            i.NextLook = DateTime.UtcNow.AddSeconds(3);
            if (updated) Save();
        }

        // Terminals in Hold have no icon on the bar, and those that close leave it.
        bool FindIcon(Item i)
        {
            Bitmap icon = Native.WindowIcon(i.Hwnd, i.Exe);
            if (icon == null) return false;
            // The icon of a program that only runs the app says nothing, so its initials are better.
            if ((Matching.IsRuntime(i.Exe) || !string.IsNullOrEmpty(i.Profile)) && Native.SamePicture(icon, Native.WindowIcon(IntPtr.Zero, i.Exe))) icon = null;
            Bitmap was = i.Icon;
            i.Icon = icon;
            // Its windows that aren't open may have borrowed the icon.
            if (was != null) foreach (Item o in Settings.Items.Concat(Settings.Past).Where(o => o.Icon == was)) o.Icon = icon;
            if (icon == null)
            {
                icons.Drop(i);
                return was != null;
            }
            return !Matching.IsTerminal(i.Class) && icons.Keep(i);
        }

        // An app can get its icon and its title some time after its window. A page in Edge has a globe until then.
        bool LookAgain(Item i)
        {
            if (i.IsOwn || DateTime.UtcNow < i.NextLook || Native.IsHungAppWindow(i.Hwnd)) return false;
            bool early = i.Looks > 0;
            if (early) i.Looks--;
            i.NextLook = DateTime.UtcNow.AddSeconds(early ? 20 : 600);
            bool changed = FindIcon(i);
            if (early) changed |= NameIt(i, Native.Title(i.Hwnd));
            if (changed) Save();
            return changed;
        }

        // A button is called after its app, unless the user chose another name for it.
        bool NameIt(Item i, string title)
        {
            if (i.Named || i.IsOwn || Matching.IsTerminal(i.Class)) return false;
            string name = Matching.NameOf(i.Exe, title, Native.Product(i.Exe));
            if (name == "" || Regex.IsMatch(i.Name ?? "", "^" + Regex.Escape(name) + @"( \d+)?$")) return false;
            i.Name = FreeName(name, i);
            return true;
        }

        string FreeName(string name, Item mine)
        {
            string free = name;
            for (int n = 2; Settings.Items.Any(x => x != mine && x.Name == free); n++) free = name + " " + n;
            return free;
        }

        // Apps that aren't open keep a name and an icon to know them by.
        bool TidyClosed()
        {
            // An update can leave a button behind for a window of the version before, which can't come back.
            List<Item> gone = Settings.Items.Where(i => !i.Running && !i.IsOwn && !i.IsHeldTerminal && !File.Exists(i.Exe)
                && Settings.Items.Any(o => o.Running && o.Exe != i.Exe && Matching.SamePath(o.Exe, i.Exe) && Matching.SameKind(o, i))).ToList();
            foreach (Item i in gone)
            {
                Settings.Items.Remove(i);
                Settings.Remember(i);
            }
            bool changed = gone.Count > 0;
            foreach (Item i in Settings.Items.Where(i => !i.Running).ToArray()) changed |= NameIt(i, i.Title);
            Item[] bare = Settings.Items.Concat(Settings.Past).Where(i => i.Icon == null && !i.IsOwn && !Matching.IsTerminal(i.Class)).ToArray();
            foreach (Item i in bare) i.Icon = icons.Find(i);
            foreach (Item i in bare.Where(i => i.Icon == null))
            {
                Item kin = Settings.Items.FirstOrDefault(o => o.Icon != null && !o.IsOwn && Matching.SameApp(o, i));
                i.Icon = kin != null ? kin.Icon : Matching.IsRuntime(i.Exe) || !string.IsNullOrEmpty(i.Profile) ? null : Native.WindowIcon(IntPtr.Zero, i.Exe);
            }
            changed |= bare.Any(i => i.Icon != null);
            icons.Tidy(Settings.Items.Concat(Settings.Past));
            if (changed) Save();
            return changed;
        }

        static void Unbind(Item i)
        {
            if (i.Owned) Native.TakeOwner(i.Hwnd);
            i.Hwnd = IntPtr.Zero;
            i.Visible = i.HiddenByUs = i.RaisedByUs = i.Floating = i.Settling = i.Alert = i.TabGone = i.Owned = i.TabShown = i.Hung = false;
            i.News = null;
            i.Program = "";
            i.Busy = null;
            i.Shells = new uint[0];
        }

        // ---- docking ----

        public Item Add(WindowInfo w, Slot slot)
        {
            Item i = Settings.Items.FirstOrDefault(x => x.Hwnd == w.Hwnd);
            if (i != null)
            {
                if (slot == Slot.Hold && i.Slot == slot) HideWindow(i); else MoveTo(i, slot);
                return i;
            }
            i = Before(w);
            if (i != null) Settings.Past.Remove(i); else i = Matching.FromWindow(w, slot);
            i.Title = w.Title;
            if (Settings.OffTaskbar && !i.OffTaskbar) { i.OffTaskbar = true; i.AltTab = Settings.AltTab; }
            i.Name = FreeName(i.Name, i);
            NameIt(i, w.Title);
            Settings.Items.Add(i);
            Bind(i, w);
            FitTop(i, slot);
            i.Slot = slot;
            takenOut.Remove(w.Hwnd);
            if (slot == Slot.Hold) HideWindow(i); else Show(i, true);
            KeepTab(i);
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
            if (before != null || slot == Slot.Hold || Layout.IsPanel(slot)) return slot;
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
            bool shown = i.Visible;
            if (from == Slot.Hold && slot != from)
            {
                Settings.ForgetHeld(i);
                i.Name = i.Label;
                i.News = null;
                i.Program = "";
                i.Busy = null;
                i.Hung = false;
            }
            FitTop(i, slot);
            i.Slot = slot;
            if (slot == Slot.Hold) { if (from != slot) HideWindow(i); }
            else if (shown || from == Slot.Hold) Show(i, true);
            if (shown) Reveal(from);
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
            if (slot == Slot.Hold || Layout.IsPanel(slot) || IsOpen(slot)) return;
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
            if (i.Tasks) { SetTasks(false); return; }
            if (i.Card != null) { DropCard(i); return; }
            if (i.Running)
            {
                Lower(i);
                if (i.Slot == Slot.Hold) Show(i, true);   // so the user sees where it is
                else if (i.HiddenByUs) Native.ShowWindow(i.Hwnd, Native.SW_SHOWNOACTIVATE);
                ReturnTab(i);
                takenOut.Add(i.Hwnd);
            }
            Settings.Items.Remove(i);
            Unbind(i);
            i.Ended = i.Away = false;
            if (i.IsHeldTerminal) Settings.ForgetHeld(i); else Settings.Remember(i);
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
            if (i.Ended) { Clear(i); return; }
            if (!i.Running) { Launch(i); return; }
            if (i.Teller != null && !i.Teller.IsApart) { GoTo(i.Teller, "its button, for a new alert"); return; }
            bool look = i.Alert || i.News != null;   // then a click goes to the window, even if it is already showing
            i.Alert = false;
            if (i.Slot == Slot.Hold ? i.Visible && !look && Native.GetForegroundWindow() == i.Hwnd
                : i.Visible && !look && !i.Floating && !(only && Placed(i.Slot).Count() > 1)) Hide(i);
            else
            {
                Show(i, !only);
                if (look) Native.SetForegroundWindow(i.Hwnd);
            }
            Changed();
        }

        // Puts a window in its slot. Unless it goes alongside, whatever was
        // there is hidden, so a slot shows one thing at a time.
        public void Show(Item i, bool alongside) { Show(new List<Item> { i }, alongside); }

        // The same for several, which are then placed all at once.
        void Show(List<Item> items, bool alongside)
        {
            List<Item> coming = new List<Item>(), leaving = new List<Item>();
            foreach (Item i in items)
            {
                if (!Reachable(i)) continue;
                if (i.Slot == Slot.Hold) { Open(i); continue; }
                Quiet();
                // They count as gone from here on, but stay up until this window covers them.
                if (!alongside || !Layout.IsPanel(i.Slot))
                    foreach (Item o in In(i.Slot).Where(o => o != i && o.Visible && !o.Floating && Reachable(o)))
                    {
                        o.Visible = false;
                        leaving.Add(o);
                    }
                if (Settings.Full != null && !Layout.IsPanel(i.Slot) && i.Slot != Settings.Full)
                {
                    aside.RemoveAll(o => o.Slot == i.Slot);   // this one takes the place of what was there
                    PutBack();
                }
                i.Floating = false;
                i.Visible = true;
                if (Native.IsZoomed(i.Hwnd)) Native.ShowWindow(i.Hwnd, Native.SW_RESTORE);
                else if (!OnScreen(i.Hwnd)) Native.ShowWindow(i.Hwnd, Native.SW_SHOWNOACTIVATE);
                i.HiddenByUs = i.Away = false;
                coming.Add(i);
            }
            if (coming.Count == 0) return;
            SaveHidden();
            if (coming.Any(i => i.IsOwn)) Save();
            Arrange();
            foreach (Item i in coming.Where(i => i.Visible)) Raise(i);
            foreach (Item o in leaving.Where(o => !o.Visible)) HideWindow(o);
        }

        // The user opened a window without the dock, from the taskbar or with Alt+Tab.
        // Acting on it at once makes the swap look like one step.
        public void Opened(IntPtr h)
        {
            if (dragging != IntPtr.Zero) return;
            bool front = Native.GetForegroundWindow() == h;
            Item seen = front ? Whose(h) : null;
            if (seen != null && seen.Alert) { seen.Alert = false; Changed(); }
            Feed told = !front ? null : Feeds.All.FirstOrDefault(f => f.Unseen.Count > 0 && (f.Button == null ? f.Pid != 0 && f.Pid == Native.Pid(h)
                : f.Button == seen && !(f.IsApart && (h == seen.Hwnd || Native.GetAncestor(h, 3) == seen.Hwnd))));
            if (told != null) { See(told); Changed(); }
            LookForVideo();
            Item i = Settings.Items.FirstOrDefault(x => x.Running && x.Hwnd == h);
            if (i == null || i.Visible || !OnScreen(h)) return;
            if (i.HiddenByUs && !front) return;   // it only showed itself
            Show(i, true);
            Changed();
        }

        public bool IsHidden(IntPtr h) { return Settings.Items.Any(i => i.HiddenByUs && i.Hwnd == h); }

        // A hidden window showed itself. It goes again at once, not only when Refresh comes by. One that
        // insists is left to Refresh, so the two don't keep each other busy.
        public void HideAgain(IntPtr h)
        {
            Item i = Settings.Items.FirstOrDefault(x => x.Running && x.HiddenByUs && x.Hwnd == h);
            if (i == null || !OnScreen(h) || Native.GetForegroundWindow() == h) return;
            TimeSpan since = DateTime.UtcNow - i.CameBack;
            i.CameBack = DateTime.UtcNow;
            if (since.TotalSeconds < 1) return;
            HideWindow(i);
            if (since.TotalMinutes > 1) Note(i.Name, "showed itself, and was hidden again");
        }

        public void Hide(Item i)
        {
            HideWindow(i);
            if (i.Slot == Slot.Hold) return;
            EndEmptyFull();
            Arrange();
        }

        void HideWindow(Item i)
        {
            if (!Reachable(i)) return;
            Quiet();
            Lower(i);
            i.Visible = i.Settling = false;
            if (i.Slot == Slot.Hold)
            {
                i.Away = true;
                nextLook = DateTime.MinValue;   // show its state at once
                Save();
            }
            else if (Native.CanMinimize(i.Hwnd))
            {
                // Plain minimising also brings some other window forward, which must
                // not happen when the user is already in another one.
                bool inUse = Native.GetForegroundWindow() == i.Hwnd;
                Native.ShowWindow(i.Hwnd, inUse ? Native.SW_MINIMIZE : Native.SW_SHOWMINNOACTIVE);
                Native.Tuck(i.Hwnd);
                return;
            }
            if (i.IsOwn) { i.Away = true; Save(); }
            i.HiddenByUs = true;
            SaveHidden();   // written first, so a crash cannot lose the window
            Native.ShowWindow(i.Hwnd, Native.SW_HIDE);
        }

        // Gives Left or Right more room; null makes them even.
        public void Favour(Slot? slot)
        {
            if (Settings.Full != null) PutBack();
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
            return Settings.Items.FirstOrDefault(x => x.Running && x.Hwnd == h && x.Slot != Slot.Hold);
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
                Save();
                foreach (Item i in panel.Where(i => i.Visible)) HideWindow(i);
                Arrange();
            }
            else
            {
                List<Item> back = panel.Where(i => i.Running && i.WasShown).ToList();
                if (back.Count == 0) back = panel.Where(i => i.Running).Take(1).ToList();
                if (back.Count == 0) Notice("Nothing in the " + slot + " slot is open yet.");
                Show(back, true);
            }
            Changed();
        }

        // ---- Hold: windows that wait out of sight ----

        // A window that belongs in Hold was found. The same one as before goes back out of sight if
        // the user left it there. One that was opened again does so as soon as the user is elsewhere.
        void Rejoin(Item i, bool same)
        {
            i.Away &= same;
            i.Settling = !same;
            i.Visible = OnScreen(i.Hwnd);
            if (i.Away || !i.Visible) HideWindow(i);
        }

        // Opens it where it was, ready to type in.
        void Open(Item i)
        {
            Quiet();
            i.Visible = true;
            i.HiddenByUs = i.Away = i.Settling = false;
            i.News = null;
            if (!OnScreen(i.Hwnd)) Native.ShowWindow(i.Hwnd, Native.IsIconic(i.Hwnd) ? Native.SW_RESTORE : Native.SW_SHOW);
            Native.SetForegroundWindow(i.Hwnd);
            SaveHidden();
            Save();
        }

        public void PutAllAway()
        {
            foreach (Item i in In(Slot.Hold).Where(i => i.Visible).ToArray()) HideWindow(i);
            Changed();
        }

        public List<WindowInfo> LooseTerminals() { return Undocked().Where(w => !w.Locked && Matching.IsTerminal(w.Class)).ToList(); }

        public void HoldAllTerminals()
        {
            foreach (WindowInfo w in LooseTerminals()) Add(w, Slot.Hold);
            Changed();
        }

        // The user has seen that it closed.
        void Clear(Item i)
        {
            i.Ended = false;
            i.News = null;
            if (i.IsHeldTerminal) { Settings.RememberHeld(i); Save(); } else Launch(i);
            Changed();
        }

        // Every few seconds: what each held window is doing.
        bool Look()
        {
            if (DateTime.UtcNow < nextLook) return false;
            nextLook = DateTime.UtcNow.AddSeconds(3);
            bool changed = false;
            List<Native.ProcessData> all = null;
            Dictionary<IntPtr, List<uint>> tabs = null;
            foreach (Item i in In(Slot.Hold).Where(i => i.Running))
            {
                bool hung = Native.IsHungAppWindow(i.Hwnd);
                changed |= hung != i.Hung;
                i.Hung = hung;
                if (!i.IsHeldTerminal) continue;
                string title = Native.Title(i.Hwnd);
                if (title == "") continue;   // it is just closing, and is known by its last title
                changed |= title != i.Title;
                i.Title = title;
                if (all == null) { all = Native.Processes(); tabs = Native.TerminalTabs(); }
                List<uint> shells = ShellsIn(i.Hwnd, i.Pid, i.Class, all, tabs);
                i.Shells = shells.ToArray();
                string command = CommandOf(shells);
                if (command != "" && command != i.Command) { i.Command = command; Save(); }
                string program = string.Join(", ", shells.Select(p => Matching.ProgramIn(p, all, Younger)).Where(p => p != "").Distinct());
                // A program that turned a spinner is not working once that has gone.
                bool? busy = program == "" ? null : Matching.Busy(title) ?? (i.Busy != null && program == i.Program ? false : (bool?)null);
                bool stopped = i.Program != "" && program == "", waits = i.Busy == true && busy == false;
                if (!stopped && !waits) i.QuietLooks = 0;
                else if (++i.QuietLooks < 2) continue;   // maybe only between two steps
                if (program == i.Program && busy == i.Busy) continue;
                string time = DateTime.Now.ToShortTimeString();
                i.News = !i.Away ? null : stopped ? i.Program + " stopped at " + time : waits ? program + " has been waiting since " + time : null;
                i.Program = program;
                i.Busy = busy;
                changed = true;
            }
            return changed;
        }

        // The shells in a terminal window, one for each tab.
        static List<uint> ShellsIn(IntPtr h, uint pid, string cls, List<Native.ProcessData> all, Dictionary<IntPtr, List<uint>> tabs)
        {
            List<uint> shells;
            return tabs.TryGetValue(h, out shells) ? shells
                : cls == "ConsoleWindowClass" ? new List<uint> { pid }
                : cls == "CASCADIA_HOSTING_WINDOW_CLASS" ? new List<uint>()   // one process has all its windows
                : all.Where(p => p.Parent == pid).Select(p => p.Pid).ToList();
        }

        static string CommandOf(List<uint> shells)
        {
            return string.Join(" ", shells.Select(p => Matching.Print(Native.ProcessPath(p), Native.CommandLine(p))).Where(c => c != "").Distinct().OrderBy(c => c));
        }

        // The title of a terminal changes with what runs in it, so it is better known by how it was started.
        static void ReadCommands(List<WindowInfo> terminals)
        {
            if (terminals.Count == 0) return;
            List<Native.ProcessData> all = Native.Processes();
            Dictionary<IntPtr, List<uint>> tabs = Native.TerminalTabs();
            foreach (WindowInfo w in terminals) w.Command = CommandOf(ShellsIn(w.Hwnd, w.Pid, w.Class, all, tabs));
        }

        static bool Younger(uint child, uint parent)
        {
            long c = Native.Started(child), p = Native.Started(parent);
            return c == 0 || p == 0 || c >= p;
        }

        // ---- alerts ----

        // An app asks for attention by flashing one of its windows. Windows passes that on
        // even for a window that is hidden or has no button on its taskbar. A window that
        // opens behind others flashes too, which means nothing if it is on its way to Hold.
        public void Flashed(IntPtr h)
        {
            Item i = Whose(h);
            if (i == null || i.Alert || i.Settling || Whose(Native.GetForegroundWindow()) == i) return;
            i.Alert = true;
            Changed();
        }

        // The docked window that this one is, belongs to, or comes from.
        Item Whose(IntPtr h)
        {
            if (h == IntPtr.Zero) return null;
            IntPtr owner = Native.GetAncestor(h, 3);
            Item i = Settings.Items.FirstOrDefault(x => x.Running && (x.Hwnd == h || x.Hwnd == owner));
            if (i != null) return i;
            uint pid = Native.Pid(h);
            List<Item> same = Settings.Items.Where(x => x.Running && x.Pid == pid).ToList();
            // Browsers and terminals run many windows in one process, which have nothing to do with each other.
            return same.Count == 1 && !Matching.IsBrowser(same[0].Exe) && !Matching.IsTerminal(same[0].Class) ? same[0] : null;
        }

        // ---- numbers and alerts that other apps send ----

        bool ReadFeeds()
        {
            bool changed = Feeds.Read(DateTime.UtcNow);
            foreach (Item i in Settings.Items) i.Teller = null;
            foreach (Feed f in Feeds.All)
            {
                if (f.Title != "")
                    foreach (Item i in Settings.Items.Where(i => (i.AnyTitle || i.Title != f.Title) && f.Meant(i.Profile, i.Running ? Native.Title(i.Hwnd) : i.Title)))
                    {
                        // From now on known by this title, so another window of the app never takes its place.
                        i.Title = f.Title;
                        i.AnyTitle = false;
                        Save();
                    }
                f.Unseen = f.Alerts.Where(a => !Settings.SeenAlerts.Contains(f.Key + "/" + a.Id)).ToList();
                // With several windows of an app in the dock, its main one is best, and a strip at the top the last to choose.
                Item button = Settings.Items.Where(i => i.Running && f.IsFrom(i)).OrderBy(i => i.Slot == Slot.Top).ThenBy(i => i.IsPopup).FirstOrDefault();
                changed |= button != f.Button;
                f.Button = button;
                if (button != null && f.Unseen.Count > 0) button.Teller = f;
            }
            return changed;
        }

        // The user knows about its alerts now, so they are no longer new.
        void See(Feed f)
        {
            if (f.Unseen.Count == 0) return;
            Settings.SeenAlerts.InsertRange(0, f.Unseen.Select(a => f.Key + "/" + a.Id));
            var going = new HashSet<string>(Feeds.All.SelectMany(x => x.Alerts.Select(a => x.Key + "/" + a.Id)));
            Settings.SeenAlerts = Settings.SeenAlerts.Where((id, n) => n < 200 || going.Contains(id)).ToList();
            f.Unseen.Clear();
            if (f.Button != null) f.Button.Teller = null;
            Save();
        }

        // Goes to the app that sent a number or an alert.
        public void GoTo(Feed f, string why)
        {
            See(f);
            Item i = f.Button;
            bool docked = i != null && i.Running;
            WindowInfo open = docked || f.Profile == "" ? null : OpenWindows().FirstOrDefault(w => f.Meant(w.Profile, w.Title));
            if (open != null)   // though not in the dock, so another one isn't needed
            {
                if (Native.IsIconic(open.Hwnd)) Native.ShowWindow(open.Hwnd, Native.SW_RESTORE);
                Native.SetForegroundWindow(open.Hwnd);
            }
            else if (File.Exists(f.Open) && (f.OpensItself || !docked))
            {
                Native.AllowSetForegroundWindow(-1);   // the copy that is running may come to the front
                Start(f.App, f.Open, "", why);
            }
            else if (docked)
            {
                i.Alert = false;
                Show(i, true);
                Native.SetForegroundWindow(i.Hwnd);
            }
            else Notice(f.App + " has no window in the dock. Open it as usual.");
            Changed();
        }

        // How far back the graphs of its numbers go.
        public int HoursOf(string app)
        {
            int h;
            return Settings.GraphHours.TryGetValue(app, out h) ? Math.Max(1, Math.Min(24, h)) : 1;
        }

        public void SetHours(Feed f, int hours)
        {
            Settings.GraphHours[f.Key] = hours;
            Save();
        }

        public bool Shows(Feed f, Figure n) { return !Settings.HiddenNumbers.Contains(f.Key + "/" + n.Label); }

        public void SetShown(Feed f, Figure n, bool on)
        {
            Settings.HiddenNumbers.Remove(f.Key + "/" + n.Label);
            if (!on) Settings.HiddenNumbers.Add(f.Key + "/" + n.Label);
            Save();
            Changed();
        }

        // ---- what shows when the user points at an app ----

        // Nothing means the live picture of the window, but tasks go before that until the user picks it.
        // An app without a button has no such picture.
        public View ViewOf(Feed f, Item i)
        {
            string id;
            if (i != null) id = i.View; else Settings.Views.TryGetValue(f.Key, out id);
            return f.Views.FirstOrDefault(v => v.Id == id) ?? (i == null ? f.Views.FirstOrDefault() : id == null ? f.Views.FirstOrDefault(v => v.IsTasks) : null);
        }

        public void SetView(Feed f, Item i, View v)
        {
            string id = v == null ? "" : v.Id;
            if (i != null) i.View = id; else Settings.Views[f.Key] = id;
            Save();
        }

        public void NextView(Feed f, Item i, int by)
        {
            List<View> all = i == null ? f.Views.ToList() : new View[] { null }.Concat(f.Views).ToList();
            SetView(f, i, all[(all.IndexOf(ViewOf(f, i)) + by + all.Count) % all.Count]);
        }

        // ---- the list of tasks that other apps send ----

        TaskList list;

        public bool AnyTasks { get { return Feeds.All.Any(f => f.Tasks != null); } }

        public IEnumerable<string> TaskLines() { return list == null ? new string[0] : list.Lines(DateTime.Now); }

        // It has a window for as long as an app sends any, if the user wants it.
        bool KeepTasks()
        {
            Item i = Settings.Items.FirstOrDefault(x => x.Tasks);
            if (!Settings.KeepTasks || !AnyTasks)
            {
                if (list == null) return false;
                bool gap = i != null && InPlace(i);
                if (i != null) Unbind(i);
                list.Dispose();
                list = null;
                SaveHidden();
                if (gap) Arrange();
                return true;
            }
            bool opens = list == null;
            if (i == null) Settings.Items.Add(i = new Item { Name = "Tasks", Title = "Tasks", Exe = "", Class = "", Slot = Slot.Side, Named = true, Tasks = true });
            if (opens)
            {
                list = new TaskList();
                list.Chosen += Go;
                i.Hwnd = list.Handle;
                i.Pid = ownPid;
                i.Icon = TaskList.Picture();
            }
            bool changed = list.Display(Feeds.All.Where(f => f.Tasks != null).ToList(), Native.Scale(Monitor.Handle), DateTime.Now) || opens;
            if (changed) Fit(i, list.Wanted, opens);
            return changed;
        }

        // One of the dock's own windows has just been made, or has more or less to show.
        void Fit(Item i, int wanted, bool opens)
        {
            int height = Math.Min(wanted, Monitor.Work.Height / 2);
            bool grown = height != i.OwnHeight;
            i.OwnHeight = height;
            if (!opens) { if (grown && InPlace(i)) Arrange(); }
            else if (!i.Away) Show(i, true);
            else i.HiddenByUs = true;
        }

        // ---- views of apps that the user keeps in the side panel ----

        readonly Dictionary<Item, CardWindow> cards = new Dictionary<Item, CardWindow>();

        // The view and its app, while that sends it.
        public View CardOf(Item i, out Feed from)
        {
            string[] of = i.Card.Split(new[] { '/' }, 2);
            Feed f = from = Feeds.All.FirstOrDefault(x => x.Key == of[0]);
            return f == null ? null : f.Views.FirstOrDefault(v => v.Id == of[1]);
        }

        Item CardFor(Feed f, View v) { return Settings.Items.FirstOrDefault(i => i.Card == f.Key + "/" + v.Id); }

        public bool HasCard(Feed f, View v) { return v.IsTasks ? Settings.KeepTasks : CardFor(f, v) != null; }

        public void SetCard(Feed f, View v, bool on)
        {
            if (v.IsTasks) { SetTasks(on); return; }
            Item i = CardFor(f, v);
            if (!on) { if (i != null) DropCard(i); return; }
            if (i != null) return;
            Settings.Items.Add(new Item { Name = v.Name, Title = v.Name, Exe = "", Class = "", Slot = Slot.Side, Named = true, Card = f.Key + "/" + v.Id });
            KeepCards();
            Save();
            Changed();
        }

        void DropCard(Item i)
        {
            Settings.Items.Remove(i);
            CloseCard(i);
            Save();
            Changed();
        }

        void CloseCard(Item i)
        {
            CardWindow w;
            if (!cards.TryGetValue(i, out w)) return;
            bool gap = InPlace(i);
            Unbind(i);
            cards.Remove(i);
            w.Dispose();
            SaveHidden();
            if (gap) Arrange();
        }

        // Each has a window for as long as its app sends that view.
        bool KeepCards()
        {
            bool changed = false;
            foreach (Item i in Settings.Items.Where(x => x.Card != null).ToList())
            {
                Feed f;
                View v = CardOf(i, out f);
                CardWindow w;
                bool opens = !cards.TryGetValue(i, out w);
                if (v == null)
                {
                    changed |= !opens;
                    CloseCard(i);
                    continue;
                }
                if (opens)
                {
                    cards[i] = w = new CardWindow(v.Name);
                    w.Chosen += from => GoTo(from, "its card in the panel");
                    i.Hwnd = w.Handle;
                    i.Pid = ownPid;
                    i.Icon = CardWindow.Picture();
                }
                changed |= w.Display(f, v, Feeds.Folder, f.Button == null ? IntPtr.Zero : f.Button.Hwnd, Native.Scale(Monitor.Handle)) | opens;
                int wanted = w.Wanted(i.Visible && !i.Floating ? w.Width : (int)(Monitor.Work.Width * Settings.SideFraction));
                if (opens || Math.Min(wanted, Monitor.Work.Height / 2) != i.OwnHeight) Fit(i, wanted, opens);
            }
            return changed;
        }

        public void SetTasks(bool on)
        {
            Settings.KeepTasks = on;
            KeepTasks();
            if (!on) Settings.Items.RemoveAll(i => i.Tasks);
            Save();
            Changed();
        }

        // Shows a task in its app or ticks it off there, or just opens the app.
        void Go(Feed f, ToDo t, bool done)
        {
            if (!File.Exists(f.Open)) { Notice("Open " + f.App + " as usual to see its tasks."); return; }
            if (!done) Native.AllowSetForegroundWindow(-1);   // the copy that is running may come to the front
            Start(f.App, f.Open, t == null ? "" : f.LinkTo(t, done), t == null ? "the list of tasks" : done ? "ticking off a task" : "a task");
        }

        // ---- buttons on Windows' own taskbar ----

        // Takes the button away, or gives it back once the user wants it again. A request
        // made while a window is still opening can get lost, so it is made a few times.
        void KeepTab(Item i)
        {
            bool visible = Native.IsWindowVisible(i.Hwnd);
            Native.Tuck(i.Hwnd);
            if (visible && !i.TabShown && i.AltTab) i.TabTries = Math.Max(i.TabTries, 2);   // see GiveOwner
            i.TabShown = visible;
            if (!visible || !Native.HasTab(i.Hwnd)) return;
            if (!i.OffTaskbar) { ReturnTab(i); return; }
            if (i.TabTries == 0) return;
            i.TabTries--;
            if (i.AltTab)
            {
                if (i.TabGone) ReturnTab(i);
                i.Owned = Native.GiveOwner(i.Hwnd);
            }
            else
            {
                if (i.Owned) Native.TakeOwner(i.Hwnd);
                i.Owned = false;
                i.TabGone = true;
                Native.SetTab(i.Hwnd, false);
            }
        }

        static void ReturnTab(Item i)
        {
            if (!i.TabGone && !i.Owned || !Native.IsWindowVisible(i.Hwnd)) return;
            if (i.Owned) Native.TakeOwner(i.Hwnd);
            Native.SetTab(i.Hwnd, true);
            i.TabGone = i.Owned = false;
        }

        public void SetOffTaskbar(Item i, bool off, bool altTab)
        {
            SetTab(i, off, altTab);
            Save();
        }

        void SetTab(Item i, bool off, bool altTab)
        {
            i.OffTaskbar = off;
            i.AltTab = off && altTab;
            i.TabTries = 3;
            if (i.Running) KeepTab(i);
        }

        // For every docked window, and those added later.
        public void SetAllOffTaskbar(bool off, bool altTab)
        {
            Settings.OffTaskbar = off;
            Settings.AltTab = off && altTab;
            foreach (Item i in Settings.Items) SetTab(i, off, altTab);
            Save();
        }

        // Explorer restarted, and puts every window on its new taskbar in the next moments.
        public void TaskbarRestarted()
        {
            Native.ForgetTaskbar();
            foreach (Item i in Settings.Items) i.TabTries = 10;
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
                    aside = Settings.Items.Where(i => i != main && InPlace(i)).ToList();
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

        // The same without a click on the dock. "Show desktop" takes that window away as well, but it
        // comes back with the rest, so nothing else should show meanwhile. Windows then has the desktop
        // above the windows, rather than behind them as when only this one was minimised.
        void LookAtFull(IntPtr desktop)
        {
            List<Item> here = Settings.Full == null ? new List<Item>() : In(Settings.Full.Value).Where(i => i.Running).ToList();
            if (Settings.Full == null || here.Any(InPlace)) { swept = false; emptyLooks = 0; return; }
            if (desktop != IntPtr.Zero && here.Any(i => Native.IsAbove(desktop, i.Hwnd))) swept = true;
            if (here.Count > 0 && (swept || ++emptyLooks < 2)) return;   // it may still be on its way
            PutBack();
        }

        void PutBack()
        {
            Settings.Full = null;
            Show(aside.Where(i => i.Running && !i.Visible && i.Slot != Slot.Hold).ToList(), true);
            aside.Clear();
        }

        void Launch(Item i)
        {
            if (i.IsOwn) { Notice(i.Tasks ? "No app has sent its tasks lately." : "The app that sends this isn't running."); return; }
            if (OpenWindows().Any(w => w.Locked && Matching.SamePath(w.Exe, i.Exe))) { ExplainLocked(i.Name); return; }
            Feed from = Feeds.All.FirstOrDefault(f => f.Profile != "" && f.IsFrom(i) && File.Exists(f.Open));
            if (from != null) { Start(i.Name, from.Open, "", "its button, while it wasn't open"); return; }   // a browser alone would not open that page
            bool standalone = File.Exists(i.Exe) && !Matching.IsRuntime(i.Exe)
                && (!Matching.IsBrowser(i.Exe) || Matching.IsBrowserWindow(i.Exe, i.Title));
            if (!standalone) { Notice(i.Name + " isn't open. Start it as usual and it will go to its slot."); return; }
            Start(i.Name, i.Exe, "", "its button, while it wasn't open");
        }

        // Everything the dock opens is noted with the reason, so "why did this open?" has an answer.
        void Note(string name, string why)
        {
            try
            {
                List<string> lines = File.Exists(openedPath) ? File.ReadAllLines(openedPath).ToList() : new List<string>();
                lines.Add(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss ") + name + ": " + why);
                File.WriteAllLines(openedPath, lines.Skip(lines.Count - 100));
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        void Start(string name, string path, string with, string why)
        {
            Note(name, why);
            try
            {
                // Through Explorer, so apps don't inherit administrator rights from the dock. It can't pass anything on to them.
                if (Program.IsAdmin && with == "") Process.Start("explorer.exe", "\"" + path + "\"");
                else Process.Start(new ProcessStartInfo(path, with) { WorkingDirectory = Path.GetDirectoryName(path), UseShellExecute = with == "" || !path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) });
            }
            catch (Exception e) { Notice("Could not start " + name + ": " + e.Message); }
        }

        bool Reachable(Item i) { return i.Running && Native.IsWindow(i.Hwnd) && !Native.IsHungAppWindow(i.Hwnd); }
        void Quiet() { quietUntil = DateTime.UtcNow.AddMilliseconds(900); }

        // While a video or game fills the screen, the bar and what the dock keeps on top stay under it. Windows
        // reports one too, but takes that back when any other window comes to the front, also on another screen.
        public bool Covered { get { return Video != IntPtr.Zero; } }
        public IntPtr Video { get; private set; }

        public void LookForVideo()
        {
            IntPtr video = Native.FullScreen(Monitor.Bounds, ownPid);
            bool now = video != IntPtr.Zero;
            if (now)
                foreach (Item i in Settings.Items.Where(i => i.RaisedByUs && i.Running && i.Hwnd != video))
                {
                    i.RaisedByUs = false;
                    Native.SetWindowPos(i.Hwnd, new IntPtr(1), 0, 0, 0, 0, Alone(i));   // at the back
                }
            bool before = Covered;
            Video = video;
            if (now == before) return;
            if (!now && Settings.SideFloats) foreach (Item i in Placed(Slot.Side).Where(i => i.Visible)) Raise(i);
            CoverChanged();
        }

        // Bring forward without taking the keyboard away from what the user is typing in.
        void Raise(Item i)
        {
            uint flags = Alone(i);
            bool own = Native.TopMost(i.Hwnd) && !i.RaisedByUs;
            if (own) return;
            if (Covered && !asked) return;   // it opened by itself during a video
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
            Native.SetWindowPos(i.Hwnd, Native.NOTOPMOST, 0, 0, 0, 0, Alone(i));
        }

        // Only what is on top changes. A hidden owner, if it has one, stays out of it.
        static uint Alone(Item i) { return Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE | (i.Owned ? Native.SWP_NOOWNERZORDER : 0); }

        // ---- placing ----

        public void Arrange()
        {
            Quiet();
            Native.MonitorData mon = Monitor;
            placedIn = mon.Work;
            int before = Limits();
            PlaceAll(mon);
            // Some windows will not go as small as their part of
            // the side panel. Rather than let them cover a neighbour, make room and place again.
            if (Limits() != before) PlaceAll(mon);
            Arranged();
        }

        // After a change of the room there is, as when another program puts a bar at the edge of the screen.
        public void Refit() { if (dragging == IntPtr.Zero && Monitor.Work != placedIn) Arrange(); }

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

        public void DragStarted(IntPtr h, Point cursor)
        {
            dragging = h;
            dragStart = Native.FrameRect(h);
            dragFrom = cursor;
            dragOver = false;
        }

        // When the window was dropped on the bar, onBar is the slot there and before the button it goes in front of.
        public void DragEnded(IntPtr h, Point cursor, bool shift, Slot? onBar, Item before)
        {
            bool known = dragging == h;
            dragging = IntPtr.Zero;
            if (!known || !Native.IsWindow(h)) return;
            Native.MonitorData mon = Monitor;
            Item i = Settings.Items.FirstOrDefault(x => x.Hwnd == h);
            Rectangle now = Native.FrameRect(h);
            bool pulled = Layout.Pulled(dragStart, now, dragFrom, cursor);   // at an edge, to change its size
            if (onBar != null && (i == null || !pulled))
            {
                if (i == null) DockWindow(h, onBar.Value);
                i = Settings.Items.FirstOrDefault(x => x.Hwnd == h);
                if (i == null) return;
                Slot from = i.Slot;
                Reorder(i, onBar.Value, before);
                if (onBar == Slot.Hold) HideWindow(i);
                else
                {
                    Show(i, true);
                    Reveal(from);
                }
                Changed();
                return;
            }
            if (i != null && i.Slot == Slot.Hold)   // an open one can be anywhere
            {
                if (shift && mon.Work.Contains(cursor)) MoveTo(i, Layout.SlotAt(mon.Work, Settings, Shown(), cursor));
                return;
            }
            if (i == null)
            {
                if (shift && mon.Work.Contains(cursor)) DockWindow(h, Layout.SlotAt(mon.Work, Settings, Shown(), cursor));
                return;
            }
            if (now == dragStart || Native.IsZoomed(h) || i.Floating && !mon.Work.Contains(cursor)) return;
            if (pulled)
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
            string[] lines = Settings.Items.Where(i => i.Running && i.HiddenByUs).Select(i => i.Hwnd.ToInt64() + " " + i.Pid + Environment.NewLine).ToArray();
            if (lines.Length > 0) { Kept.Write(hiddenPath, string.Concat(lines), false); return; }
            try { File.Delete(hiddenPath); }
            catch (IOException) { }   // then the windows in it are looked at once more at the next start, which does no harm
            catch (UnauthorizedAccessException) { }
        }

        void RecoverHidden()
        {
            if (!File.Exists(hiddenPath)) return;
            string all;
            try { all = Kept.Read(hiddenPath); }
            catch (Exception e) { Faults.Note(e); return; }
            foreach (string line in all.Split('\n'))
            {
                string[] p = line.Trim().Split(' ');
                long h; uint pid;
                if (p.Length != 2 || !long.TryParse(p[0], out h) || !uint.TryParse(p[1], out pid)) continue;
                IntPtr hwnd = new IntPtr(h);
                if (!Native.IsWindow(hwnd) || Native.Pid(hwnd) != pid) continue;
                Item held = Settings.Items.FirstOrDefault(i => !i.IsOwn && (i.Slot != Slot.Hold || i.Away) && i.Window == h);
                if (held == null) { Native.ShowWindow(hwnd, Native.SW_SHOWNOACTIVATE); continue; }
                Bind(held, Describe(hwnd, Native.Title(hwnd)));   // it can stay out of sight
                held.HiddenByUs = true;
            }
            SaveHidden();
        }

        // Gives the windows back. What was hidden shows again, unless another copy of the dock takes over at once.
        public void Release(bool replaced)
        {
            PutBack();
            foreach (Item i in Settings.Items.Where(Reachable))
            {
                if (i.IsOwn) { i.HiddenByUs = false; continue; }   // it goes with the dock
                Lower(i);
                // Held windows go to Windows' taskbar rather than all over the screen.
                if (i.HiddenByUs && replaced)   // the next one finds it in the list below
                {
                    if (i.Owned) Native.TakeOwner(i.Hwnd);
                    continue;
                }
                if (i.HiddenByUs) { Native.ShowWindow(i.Hwnd, i.Slot == Slot.Hold ? Native.SW_SHOWMINNOACTIVE : Native.SW_SHOWNOACTIVATE); i.HiddenByUs = false; i.Away = true; }
                ReturnTab(i);
            }
            Save();
            SaveHidden();
            Feeds.SavePast(pastPath);
        }
    }
}
