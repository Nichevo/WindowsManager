using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;

namespace WindowDock
{
    // Hold is not a place on the screen: its windows wait out of sight, and open
    // where they were. Saved by number, so add new ones at the end.
    public enum Slot { Left, Right, Side, Top, Hold }

    public enum TopSpan { Both, Left, Right }
    public enum TopReach { Beside, OverSide, OverBar }

    // One docked window. The public properties are saved; the fields are for this run only.
    public class Item
    {
        public string Name { get; set; }
        public string Exe { get; set; }
        public long Window { get; set; }       // its handle when last seen, which outlives a restart of the dock
        public string Class { get; set; }
        public string Title { get; set; }
        public string Profile { get; set; }   // Edge/Chrome --user-data-dir, when an app has its own
        public bool AnyTitle { get; set; }
        public Slot Slot { get; set; }
        public double Share { get; set; }     // size next to others in the same panel; 1 is an equal share
        public int OwnHeight { get; set; }    // height a popup chose for itself; 0 for ordinary windows
        public bool Named { get; set; }       // the user chose the name, so it doesn't follow the title
        public bool OffTaskbar { get; set; }  // no button on Windows' own taskbar
        public bool AltTab { get; set; }      // but still in Alt+Tab, which it otherwise leaves with that button
        public bool Away { get; set; }        // out of sight, for a window in Hold and the dock's own; for others, hidden when the dock closed
        public bool WasShown { get; set; }    // comes back when the side panel is reopened
        public string Command { get; set; }   // a code for what a terminal was started with, see Matching.Print
        public string View { get; set; }      // which of its app's own views shows when the user points at it; none for the live window
        public bool Tasks { get; set; }       // the dock's own window with the tasks that other apps send

        public string Card { get; set; }      // the dock's own window with one view of an app, as "app/id"

        public string Id { get; set; }        // names the file with its icon

        public Item() { Share = 1; }

        [ScriptIgnore] public bool IsOwn { get { return Tasks || Card != null; } }   // made by the dock itself

        [ScriptIgnore] public IntPtr Hwnd;
        [ScriptIgnore] public uint Pid;
        [ScriptIgnore] public bool Visible;
        [ScriptIgnore] public bool Floating;     // dragged to another screen; left alone until shown again
        [ScriptIgnore] public bool Settling;     // just opened again, and goes back into Hold once the user turns to another window
        [ScriptIgnore] public bool HiddenByUs;
        [ScriptIgnore] public bool RaisedByUs;   // made topmost by the dock, so the dock must undo it
        [ScriptIgnore] public int LeastWidth;     // set when a window refused to go as narrow as its slot
        [ScriptIgnore] public int LeastHeight;    // or as short as its part of the side panel
        [ScriptIgnore] public Rectangle PlacedAt; // where the window ended up when last put in its slot
        [ScriptIgnore] public Bitmap Icon;
        [ScriptIgnore] public int Looks;          // how many more times to look soon whether its icon and name have changed
        [ScriptIgnore] public DateTime NextLook;
        [ScriptIgnore] public bool Alert;         // wants attention, and has not been looked at since
        [ScriptIgnore] public int Unread;         // messages, if the title says how many
        [ScriptIgnore] public string News;        // what happened to a held window while it was out of sight
        [ScriptIgnore] public bool Ended;         // closed while it was out of sight
        [ScriptIgnore] public string Program = "";   // what a terminal is running
        [ScriptIgnore] public bool? Busy;         // whether that is working or waiting for the user, if it says so
        [ScriptIgnore] public uint[] Shells = new uint[0];   // one for each tab of a terminal
        [ScriptIgnore] public int QuietLooks;     // how often in a row no program was found in a terminal
        [ScriptIgnore] public bool Hung;
        [ScriptIgnore] public Feed Teller;        // what its app sends the dock, while there is a new alert in it
        [ScriptIgnore] public DateTime CameBack;  // when it last showed itself although it was hidden
        [ScriptIgnore] public bool TabGone;       // the dock took its button off Windows' taskbar
        [ScriptIgnore] public bool Owned;         // or gave it a hidden owner, which does the same but leaves it in Alt+Tab
        [ScriptIgnore] public bool TabShown;      // the window could be seen the last time the dock looked
        [ScriptIgnore] public int TabTries;       // how many more times to ask for that

        [ScriptIgnore] public bool Running { get { return Hwnd != IntPtr.Zero; } }
        [ScriptIgnore] public bool IsHeldTerminal { get { return Slot == Slot.Hold && Matching.IsTerminal(Class); } }
        [ScriptIgnore] public bool IsPopup { get { return Layout.IsPanel(Slot) || Native.IsToolWindow(Hwnd); } }   // rather than the main window of its app
        [ScriptIgnore] public bool WantsYou { get { return Alert || News != null || Teller != null; } }

        // Every terminal looks the same, so in Hold each goes by what is in it now.
        [ScriptIgnore] public string Label { get { return IsHeldTerminal && !Named ? Matching.TerminalName(Title, Program) : Name; } }
    }

    public class Settings
    {
        public List<Item> Items { get; set; }
        public List<Item> Past { get; set; }   // removed from the dock, newest first, to bring back with the same slot and name
        public List<Item> HeldBefore { get; set; }   // terminals that closed while in Hold, newest first, to go back there when they are opened again
        public double SideFraction { get; set; }
        [ScriptIgnore] public Slot? Full;      // Left or Right while it fills the screen
        [ScriptIgnore] public int SideLeast;   // width needed by a side window that will not go narrower
        public double TopFraction { get; set; }
        public TopSpan TopOver { get; set; }   // what the Top slot sits above
        public TopReach TopReach { get; set; } // whether the Top slot stops at the side panel
        [ScriptIgnore] public int BarWidth;    // of the dock's own bar, when it is at the side
        public double Split { get; set; }
        public double BigShare { get; set; }   // what the bigger of Left and Right gets
        public bool SideFloats { get; set; }
        public bool DockOnLeft { get; set; }   // which end the Side slot is at, and the bar unless it is on top
        public bool BarOnTop { get; set; }
        public string Monitor { get; set; }
        public bool OffTaskbar { get; set; }      // for windows added from now on
        public bool AltTab { get; set; }
        public bool HoldTerminals { get; set; }   // a terminal goes to Hold when it is minimised
        public bool ShowClosed { get; set; }      // buttons for apps that are not open
        public bool Previews { get; set; }
        public bool KeepTasks { get; set; }       // the tasks that other apps send in a window of their own too, where they can be ticked off
        public List<string> HiddenNumbers { get; set; }   // from other apps, as "app/label"
        public List<string> SeenAlerts { get; set; }      // from other apps, as "app/id", newest first
        public Dictionary<string, string> Views { get; set; }   // the view chosen for an app without a button
        public Dictionary<string, int> GraphHours { get; set; } // how far back the graphs of an app's numbers go, if not an hour

        public Settings()
        {
            Items = new List<Item>();
            Past = new List<Item>();
            HeldBefore = new List<Item>();
            HiddenNumbers = new List<string>();
            SeenAlerts = new List<string>();
            Views = new Dictionary<string, string>();
            GraphHours = new Dictionary<string, int>();
            SideFraction = 0.22;
            TopFraction = 0.3;
            Split = 0.5;
            BigShare = 0.65;
            HoldTerminals = Previews = true;
        }

        [ScriptIgnore] public string Trouble;   // what the user should know about how they were read

        public static Settings Load(string path)
        {
            bool any = File.Exists(path), older = File.Exists(path + Kept.Older);
            if (!any && !older) return new Settings();
            Settings s = any ? Read(path) : null;
            if (s != null) return s;
            // Keep the unreadable file, so nothing is lost.
            if (any)
                try { File.Copy(path, path + ".bad", true); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            s = older ? Read(path + Kept.Older) : null;
            if (s != null) s.Trouble = "The dock's settings could not be read, so it uses the ones from just before the last change.";
            return s ?? new Settings { Trouble = "The dock's settings could not be read, so it starts without them. The file is kept as settings.json.bad." };
        }

        // Null if it can't be made sense of.
        static Settings Read(string path)
        {
            try
            {
                var s = new JavaScriptSerializer().Deserialize<Settings>(Kept.Read(path));
                if (s == null) return null;
                if (s.Items == null) s.Items = new List<Item>();
                if (s.Past == null) s.Past = new List<Item>();
                if (s.HeldBefore == null) s.HeldBefore = new List<Item>();
                if (s.HiddenNumbers == null) s.HiddenNumbers = new List<string>();
                if (s.SeenAlerts == null) s.SeenAlerts = new List<string>();
                if (s.Views == null) s.Views = new Dictionary<string, string>();
                if (s.GraphHours == null) s.GraphHours = new Dictionary<string, int>();
                s.SideFraction = Layout.Clamp(s.SideFraction, 0.08, 0.6);
                s.BigShare = Layout.Clamp(s.BigShare, 0.55, 0.85);
                if (!s.KeepTasks) s.Items.RemoveAll(i => i.Tasks);   // it was there by itself in an older version
                foreach (Item i in s.Items) i.Share = Layout.Clamp(i.Share, 0.1, 10);
                foreach (Item i in s.Items.Concat(s.Past)) i.Class = Matching.StableClass(i.Class);   // older versions saved more of it
                s.TopFraction = Layout.Clamp(s.TopFraction, Layout.TopMin, 0.7);
                s.Split = Layout.Clamp(s.Split, 0.1, 0.9);
                return s;
            }
            catch (Exception e)
            {
                Faults.Note(e);
                return null;
            }
        }

        public void Remember(Item i)
        {
            Past.RemoveAll(p => p == i || Matching.SameKind(p, i) && p.Title == i.Title);
            Past.Insert(0, i);
            if (Past.Count > 20) Past.RemoveRange(20, Past.Count - 20);
        }

        // The dock can't start a terminal again, so a closed one leaves the bar. It is remembered if
        // there is something to know it by when the user opens it again: bare shells are all alike.
        public void RememberHeld(Item i)
        {
            Items.Remove(i);
            i.Window = 0;
            if (string.IsNullOrEmpty(i.Command) && !Matching.Telling(i.Title)) return;
            HeldBefore.Insert(0, i);
            if (HeldBefore.Count > 30) HeldBefore.RemoveRange(30, HeldBefore.Count - 30);
        }

        // The user took a terminal out of Hold, so another one like it should not go there by itself.
        public void ForgetHeld(Item i)
        {
            HeldBefore.RemoveAll(h => Matching.Shared(h.Command, i.Command) || Matching.Telling(i.Title) && Matching.SameTitle(h.Title, i.Title));
        }

        // False if it didn't work, as when another program has the file.
        public bool Save(string path) { return Kept.Write(path, new JavaScriptSerializer().Serialize(this), true); }
    }

    // Files that a virus scanner or a backup may be reading just now. That takes a moment, so it is worth a few tries.
    public static class Kept
    {
        public const string Older = ".last";   // added to the name of the version before
        const int Tries = 5, Wait = 40;

        public static string Read(string path)
        {
            for (int n = 1; ; n++)
                try
                {
                    using (var from = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    using (var text = new StreamReader(from, Encoding.UTF8)) return text.ReadToEnd();
                }
                catch (IOException) { if (n == Tries) throw; Thread.Sleep(Wait); }
                catch (UnauthorizedAccessException) { if (n == Tries) throw; Thread.Sleep(Wait); }
        }

        // Written beside it first, so there is always a whole file. The version before can stay as well.
        public static bool Write(string path, string text, bool older)
        {
            for (int n = 1; ; n++)
            {
                Exception fault;
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    using (var to = new FileStream(path + ".tmp", FileMode.Create, FileAccess.Write))
                    {
                        byte[] all = new UTF8Encoding(false).GetBytes(text);
                        to.Write(all, 0, all.Length);
                        to.Flush(true);   // onto the disk, in case the power goes
                    }
                    if (File.Exists(path)) File.Replace(path + ".tmp", path, older ? path + Older : null); else File.Move(path + ".tmp", path);
                    return true;
                }
                catch (IOException e) { fault = e; }
                catch (UnauthorizedAccessException e) { fault = e; }
                if (n == Tries) { Faults.Note(fault); return false; }
                Thread.Sleep(Wait);
            }
        }
    }

    // The icons of docked apps as small files, so that an app that isn't open still has its own.
    public class Icons
    {
        readonly string dir;

        public Icons(string dir) { this.dir = dir; }

        string PathOf(Item i) { return Path.Combine(dir, i.Id + ".png"); }

        // True if it is another icon than before.
        public bool Keep(Item i)
        {
            try
            {
                byte[] png;
                using (var into = new MemoryStream())
                {
                    i.Icon.Save(into, System.Drawing.Imaging.ImageFormat.Png);
                    png = into.ToArray();
                }
                if (!Known(i)) i.Id = Guid.NewGuid().ToString("N").Substring(0, 12);
                string path = PathOf(i);
                if (File.Exists(path) && File.ReadAllBytes(path).SequenceEqual(png)) return false;
                Directory.CreateDirectory(dir);
                File.WriteAllBytes(path, png);
                return true;
            }
            catch (IOException e) { Faults.Note(e); }
            catch (UnauthorizedAccessException e) { Faults.Note(e); }
            catch (System.Runtime.InteropServices.ExternalException e) { Faults.Note(e); }   // what a picture throws
            return false;
        }

        public Bitmap Find(Item i)
        {
            try
            {
                if (!Known(i) || !File.Exists(PathOf(i))) return null;
                using (var from = new MemoryStream(File.ReadAllBytes(PathOf(i))))
                using (var b = new Bitmap(from)) return new Bitmap(b);   // a copy, as the other needs the file for as long as it is there
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
            catch (ArgumentException) { return null; }   // cut off
        }

        public void Drop(Item i)
        {
            try { if (Known(i)) File.Delete(PathOf(i)); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        // Deletes those of apps that the dock no longer remembers.
        public void Tidy(IEnumerable<Item> known)
        {
            if (!Directory.Exists(dir)) return;
            var ids = new HashSet<string>(known.Where(Known).Select(i => i.Id));
            try
            {
                foreach (string path in Directory.GetFiles(dir, "*.png"))
                    if (!ids.Contains(Path.GetFileNameWithoutExtension(path))) File.Delete(path);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        static bool Known(Item i) { return Regex.IsMatch(i.Id ?? "", "^[0-9a-f]{12}$"); }
    }

    // Faults that nobody expected, in a small file, so that they leave a trace.
    public static class Faults
    {
        const int Most = 200000;
        static readonly object door = new object();
        static readonly Dictionary<string, DateTime> noted = new Dictionary<string, DateTime>();
        public static string Name;       // of that file; without one they are only counted
        public static string Last = "";  // what went wrong last, since the start
        public static DateTime At;

        public static void Note(Exception e)
        {
            if (e == null) return;
            lock (door)
            {
                Last = e.Message;
                At = DateTime.Now;
                string kind = e.GetType().Name + e.StackTrace;
                DateTime before;
                if (noted.TryGetValue(kind, out before) && At - before < TimeSpan.FromHours(1) && At >= before) return;   // the same over and over
                noted[kind] = At;
                if (Name == null) return;
                try
                {
                    var f = new FileInfo(Name);
                    if (f.Exists && f.Length > Most) { string all = File.ReadAllText(Name); File.WriteAllText(Name, all.Substring(all.Length / 2)); }
                    File.AppendAllText(Name, At.ToString("yyyy-MM-dd HH:mm:ss") + " " + e + Environment.NewLine + Environment.NewLine);
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }

    public static class Layout
    {
        public static double Clamp(double v, double lo, double hi) { return v < lo ? lo : v > hi ? hi : v; }

        public const double TopMin = 0.04;

        // Side and Top are panels: they can hold several windows and open or close as one.
        public static bool IsPanel(Slot s) { return s == Slot.Side || s == Slot.Top; }

        // The rectangle of a slot, given which slots have something in them. An empty
        // panel gives up its space, but Left and Right keep theirs: only the
        // full-screen button makes one of them take the other's place.
        public static Rectangle SlotRect(Rectangle work, Settings s, Slot slot, ICollection<Slot> shown)
        {
            if (slot == Slot.Side)
            {
                int w = SideWidth(work, s);
                int down = shown.Contains(Slot.Top) && TopCoversSide(s) ? TopHeight(work, s) : 0;
                return new Rectangle(s.DockOnLeft ? work.Left : work.Right - w, work.Top + down, w, work.Height - down);
            }
            Rectangle main = BesideSide(work, s, shown);
            int cut = (int)Math.Round(main.Width * s.Split);
            var left = new Rectangle(main.Left, main.Top, cut, main.Height);
            var right = new Rectangle(main.Left + cut, main.Top, main.Width - cut, main.Height);

            TopSpan over = s.Full == null ? s.TopOver : TopSpan.Both;
            int h = TopHeight(work, s);
            if (slot == Slot.Top)
            {
                Rectangle r = over == TopSpan.Left ? left : over == TopSpan.Right ? right : main;
                int from = r.Left, to = r.Right, bar = TopCoversBar(s) ? s.BarWidth : 0;
                if (TopCoversSide(s) && s.DockOnLeft) from = work.Left - bar;
                if (TopCoversSide(s) && !s.DockOnLeft) to = work.Right + bar;
                return new Rectangle(from, r.Top, to - from, h);
            }
            Rectangle mine = s.Full == slot ? main : slot == Slot.Left ? left : right;
            bool under = shown.Contains(Slot.Top) && (over == TopSpan.Both || over.ToString() == slot.ToString());
            return under ? new Rectangle(mine.Left, mine.Top + h, mine.Width, mine.Height - h) : mine;
        }

        // Top can only run over the side panel from the slot next to it.
        static bool TopCoversSide(Settings s)
        {
            return s.TopReach != TopReach.Beside && (s.Full != null || s.TopOver != (s.DockOnLeft ? TopSpan.Right : TopSpan.Left));
        }

        public static bool TopCoversBar(Settings s) { return s.TopReach == TopReach.OverBar && !s.BarOnTop && TopCoversSide(s); }

        static int SideWidth(Rectangle work, Settings s) { return Math.Max((int)Math.Round(work.Width * s.SideFraction), Math.Min(s.SideLeast, work.Width * 6 / 10)); }
        public static int TopHeight(Rectangle work, Settings s) { return (int)Math.Round(work.Height * s.TopFraction); }

        static Rectangle BesideSide(Rectangle work, Settings s, ICollection<Slot> shown)
        {
            if (!shown.Contains(Slot.Side) || s.SideFloats) return work;
            int w = SideWidth(work, s);
            return new Rectangle(s.DockOnLeft ? work.Left + w : work.Left, work.Top, work.Width - w, work.Height);
        }

        // Shares a panel between its windows: Side stacks them, Top puts them side by side.
        public static Rectangle[] Share(Rectangle r, IList<double> shares, bool across)
        {
            var a = new Rectangle[shares.Count];
            int size = across ? r.Width : r.Height;
            double total = shares.Sum(), done = 0;
            for (int i = 0; i < a.Length; i++)
            {
                int from = (int)Math.Round(size * done / total);
                done += shares[i];
                int len = (int)Math.Round(size * done / total) - from;
                a[i] = across ? new Rectangle(r.Left + from, r.Top, len, r.Height) : new Rectangle(r.Left, r.Top + from, r.Width, len);
            }
            return a;
        }

        // Raises the shares of windows that need more than they would get, at the cost of
        // the rest. If the panel is too small for all of them, the shares stay as they are.
        public static List<double> Fit(IList<double> shares, IList<int> least, int size)
        {
            var len = shares.Select(x => size * x / shares.Sum()).ToList();
            if (least.Sum() > size) return len;
            var held = new bool[len.Count];
            while (true)
            {
                int n = Enumerable.Range(0, len.Count).Where(i => !held[i] && len[i] < least[i] - 0.5).DefaultIfEmpty(-1).First();
                if (n < 0) return len;
                held[n] = true;
                double room = size - Enumerable.Range(0, len.Count).Where(i => held[i]).Sum(i => (double)least[i]);
                double rest = Enumerable.Range(0, len.Count).Where(i => !held[i]).Sum(i => shares[i]);
                for (int i = 0; i < len.Count; i++) len[i] = held[i] ? least[i] : room * shares[i] / rest;
            }
        }

        // Stacks the side panel. Popups with a height of their own keep it, as stretching
        // them only adds blank space, and the other windows share what is left.
        public static Rectangle[] Stack(Rectangle r, IList<double> shares, IList<int> least, IList<int> own)
        {
            int[] flex = Enumerable.Range(0, shares.Count).Where(i => own[i] == 0).ToArray();
            int room = r.Height - own.Sum();
            if (room < flex.Length * 100) return Share(r, Fit(shares, least, r.Height), false);
            var len = own.Select(x => (double)x).ToList();
            if (flex.Length > 0)
            {
                List<double> fit = Fit(flex.Select(i => shares[i]).ToList(), flex.Select(i => least[i]).ToList(), room);
                for (int k = 0; k < flex.Length; k++) len[flex[k]] = fit[k];
            }
            var a = new Rectangle[len.Count];
            double y = 0;
            for (int i = 0; i < a.Length; i++)
            {
                int from = (int)Math.Round(y);
                y += len[i];
                a[i] = new Rectangle(r.Left, r.Top + from, r.Width, (int)Math.Round(y) - from);
            }
            return a;
        }

        // Moves the line between window n and the next one in a panel. Each keeps at least a tenth.
        public static void MoveLine(IList<Item> items, int n, double by)
        {
            double both = items[n].Share + items[n + 1].Share, least = Math.Min(items.Sum(i => i.Share) / 10, both / 2);
            items[n].Share = Clamp(items[n].Share + by, least, both - least);
            items[n + 1].Share = both - items[n].Share;
        }

        // Whether the user pulled at an edge of a window, rather than moved it. Windows gives a window
        // another size too when it is dropped at the edge of the screen, but then no edge stays under
        // the mouse. down and up are where the mouse was at the start and the end.
        public static bool Pulled(Rectangle from, Rectangle to, Point down, Point up)
        {
            const int Still = 3;
            bool left = Math.Abs(to.Left - from.Left) > Still, right = Math.Abs(to.Right - from.Right) > Still;
            bool top = Math.Abs(to.Top - from.Top) > Still, bottom = Math.Abs(to.Bottom - from.Bottom) > Still;
            if (left && right || top && bottom) return false;
            return left && Held(from.Left, to.Left, down.X, up.X) || right && Held(from.Right, to.Right, down.X, up.X)
                || top && Held(from.Top, to.Top, down.Y, up.Y) || bottom && Held(from.Bottom, to.Bottom, down.Y, up.Y);
        }

        // An edge lags behind a quick mouse, and stops where the window can't get smaller.
        static bool Held(int from, int to, int down, int up) { return Math.Abs(down - from) <= 16 || Math.Abs(up - to) <= 60; }

        // The user resized a docked window sideways: move the divider nearest the edge they dragged.
        public static bool DragEdge(Rectangle work, Settings s, ICollection<Slot> shown, int from, int to, int near)
        {
            Rectangle main = BesideSide(work, s, shown);
            int splitX = main.Left + (int)Math.Round(main.Width * s.Split);
            int sideX = s.DockOnLeft ? work.Left + SideWidth(work, s) : work.Right - SideWidth(work, s);
            int dSplit = s.Full == null ? Math.Abs(from - splitX) : int.MaxValue;
            int dSide = shown.Contains(Slot.Side) ? Math.Abs(from - sideX) : int.MaxValue;
            if (Math.Min(dSplit, dSide) > near) return false;
            if (dSplit <= dSide) s.Split = Clamp((to - main.Left) / (double)main.Width, 0.1, 0.9);
            else s.SideFraction = Clamp((s.DockOnLeft ? to - work.Left : work.Right - to) / (double)work.Width, 0.08, 0.6);
            return true;
        }

        // The same for a drag up or down, which can only move the edge of the Top slot.
        public static bool DragEdgeDown(Rectangle work, Settings s, ICollection<Slot> shown, int from, int to, int near)
        {
            if (!shown.Contains(Slot.Top) || Math.Abs(from - work.Top - TopHeight(work, s)) > near) return false;
            s.TopFraction = Clamp((to - work.Top) / (double)work.Height, TopMin, 0.7);
            return true;
        }

        // Where a dropped window goes. Top counts only while it is open, because
        // windows are dragged by their title bars, along the top of the screen.
        public static Slot SlotAt(Rectangle work, Settings s, ICollection<Slot> shown, Point p)
        {
            var all = new List<Slot> { Slot.Left, Slot.Right, Slot.Side };
            if (shown.Contains(Slot.Top)) all.Add(Slot.Top);
            foreach (Slot k in new[] { Slot.Side, Slot.Top, Slot.Left })
                if (all.Contains(k) && SlotRect(work, s, k, all).Contains(p)) return k;
            return Slot.Right;
        }
    }

    public class WindowInfo
    {
        public IntPtr Hwnd;
        public uint Pid;
        public string Title, Class, Exe, Profile, Command;
        public bool Shown;
        public bool Locked;   // runs as administrator and the dock does not
    }

    public static class Matching
    {
        static readonly string[] Browsers = { "msedge", "chrome", "firefox", "brave", "vivaldi", "opera" };

        public static string ExeName(string path)
        {
            int i = (path ?? "").LastIndexOfAny(new[] { '\\', '/' });
            string n = (path ?? "").Substring(i + 1);
            return n.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? n.Substring(0, n.Length - 4) : n;
        }

        public static bool IsBrowser(string exe) { return Browsers.Contains(ExeName(exe).ToLowerInvariant()); }

        // Ordinary browser windows end their title with the browser's name. App
        // windows (no tabs or address bar) do not, and count as their own app.
        public static bool IsBrowserWindow(string exe, string title)
        {
            return IsBrowser(exe) && Regex.IsMatch(title ?? "", @"(Edge|Chrome|Firefox|Firefox Private Browsing|Brave|Vivaldi|Opera)\W*$");
        }

        // .NET apps put a code that changes from run to run in their class name, and Qt puts its version there.
        public static string StableClass(string c)
        {
            c = c ?? "";
            if (c.StartsWith("WindowsForms10.")) return "WindowsForms10";
            return c.StartsWith("HwndWrapper[") ? "HwndWrapper" : Regex.Replace(c, @"^Qt\d+Q", "QtQ");
        }

        static string Loose(string t) { return Regex.Replace(t ?? "", @"[\d.,%+\-$()\s]+", " ").Trim().ToLowerInvariant(); }

        // Apart from numbers, as in versions and prices, and marks in front.
        public static bool SameTitle(string a, string b)
        {
            string x = Loose(Unmarked(a)), y = Loose(Unmarked(b));
            return x.Length > 2 && x == y;
        }

        // The same for the page in a browser window. Edge adds " - [Guest]" or " - [InPrivate]" to it.
        public static bool SamePage(string a, string b) { return SameTitle(Page(a), Page(b)); }
        static string Page(string t) { return Regex.Replace(t ?? "", @"\s-\s\[[^\[\]]+\]$", ""); }

        // Many apps title their windows "document - app". This is the part that stays the same.
        static string Ending(string t)
        {
            Match m = Regex.Match(t ?? "", @"\s[-\u2013\u2014]\s([^\u2013\u2014]*?)$", RegexOptions.RightToLeft);
            return m.Success ? m.Groups[1].Value.Trim() : "";
        }

        // Store apps, and some others, run from a folder named after their version,
        // so the path changes with every update.
        static string Unversioned(string path)
        {
            string p = Regex.Replace(path ?? "", @"(\\WindowsApps\\[^\\_]+_)\d+(\.\d+)+(?=_)", "$1*", RegexOptions.IgnoreCase);
            return Regex.Replace(p, @"\\app-\d+(\.\d+)+(?=\\)", @"\app-*", RegexOptions.IgnoreCase);
        }

        public static bool SamePath(string a, string b)
        {
            return string.Equals(Unversioned(a), Unversioned(b), StringComparison.OrdinalIgnoreCase);
        }

        public static bool SameKind(Item a, Item b)
        {
            return SameProgram(a.Exe, b.Exe) && a.Class == b.Class && string.Equals(a.Profile ?? "", b.Profile ?? "", StringComparison.OrdinalIgnoreCase);
        }

        // Wherever it is installed.
        static bool SameProgram(string a, string b) { return string.Equals(ExeName(a), ExeName(b), StringComparison.OrdinalIgnoreCase); }

        // Where a window most likely belongs: its old slot, or else one that suits
        // its shape, where it is now and where the same app's other windows are.
        public static Slot Suggest(WindowInfo w, Item before, IEnumerable<Item> known, Rectangle at, Rectangle work)
        {
            if (before != null) return before.Slot;
            if (IsTerminal(w.Class)) return Slot.Hold;
            Slot shape = at.IsEmpty ? Slot.Right
                : at.Height < work.Height * 0.2 && at.Width > work.Width * 0.4 ? Slot.Top
                : at.Width < work.Width * 0.2 ? Slot.Side
                : at.Left + at.Width / 2 < work.Left + work.Width / 2 ? Slot.Left : Slot.Right;
            // An app can have both a big window and small popups, so follow another of
            // its windows only from panel to panel, or between Left and Right.
            Item kin = known.FirstOrDefault(i => SameApp(i, w, true) && i.Class == StableClass(w.Class)
                && (at.IsEmpty || Layout.IsPanel(i.Slot) == Layout.IsPanel(shape)));
            return kin != null ? kin.Slot : shape;
        }

        static readonly string[] TerminalClasses = { "CASCADIA_HOSTING_WINDOW_CLASS", "ConsoleWindowClass", "mintty", "VirtualConsoleClass" };

        public static bool IsTerminal(string cls) { return TerminalClasses.Contains(cls); }

        static readonly string[] Shells = { "cmd", "powershell", "pwsh", "bash", "sh", "zsh", "fish", "nu", "elvish", "xonsh" };
        static readonly string[] Helpers = { "conhost", "openconsole" };

        // The program running in a shell, or "" when there is none to be seen.
        // younger tells whether a process started after the one it seems to belong to.
        public static string ProgramIn(uint shell, IList<Native.ProcessData> all, Func<uint, uint, bool> younger, int depth = 0)
        {
            Native.ProcessData me = all.FirstOrDefault(p => p.Pid == shell);
            if (me == null || depth > 6) return "";
            string name = ExeName(me.Name);
            if (!Shells.Contains(name.ToLowerInvariant())) return name;
            return all.Where(p => p.Parent == shell && p.Pid != shell && !Helpers.Contains(ExeName(p.Name).ToLowerInvariant()) && younger(p.Pid, shell))
                .Select(p => ProgramIn(p.Pid, all, younger, depth + 1)).FirstOrDefault(p => p != "") ?? "";
        }

        // What to call a terminal: its title, or what runs in it when the title says no
        // more than which shell it is.
        public static string TerminalName(string title, string program)
        {
            string t = Unmarked(title);
            bool plain = OnlyShell(t);
            if (IsPath(t)) t = ExeName(t.TrimEnd('\\', '/'));
            if (!string.IsNullOrEmpty(program) && (plain || Shells.Contains(t.ToLowerInvariant()))) return program;
            return t.Length > 0 ? t : "terminal";
        }

        // Without the marks some programs put in front, and without the shell when it adds the command it runs.
        static string Unmarked(string title)
        {
            string t = Regex.Replace(title ?? "", @"^[\s\p{S}*\u2022\u00b7-[~]]+", "");
            Match m = Regex.Match(t, @"^\S:\\.*\.exe\s+-\s+(.+)$", RegexOptions.IgnoreCase);
            return (m.Success ? m.Groups[1].Value : t).Trim();
        }

        static bool OnlyShell(string t)
        {
            return Regex.IsMatch(t, @"^(Command Prompt|Windows PowerShell|PowerShell( \d+)?( \(x\d+\))?|(Windows )?Terminal|~|\S:\\?|\S:\\Users\\[^\\]+\\?)?$", RegexOptions.IgnoreCase);
        }

        static bool IsPath(string t) { return Regex.IsMatch(t, @"^(\S:[\\/]|[\\/~])|\.exe$", RegexOptions.IgnoreCase); }

        // Whether a title says more about a terminal than which shell it is or which folder it is in.
        public static bool Telling(string title)
        {
            string t = Unmarked(title);
            return t.Length > 2 && !OnlyShell(t) && !IsPath(t) && !Shells.Contains(t.ToLowerInvariant());
        }

        // A short code for the command a terminal was started with, such as a script, to know it by when it
        // is opened again. The command itself is not kept, as it can hold a password. Empty for a bare shell.
        public static string Print(string exe, string command)
        {
            string name = ExeName(exe);
            if (name == "" || string.IsNullOrEmpty(command)) return "";
            if (Shells.Contains(name.ToLowerInvariant()) || name.Equals("wsl", StringComparison.OrdinalIgnoreCase))
            {
                string rest = Regex.Replace(command, "^\\s*(\"[^\"]*\"|.*?" + Regex.Escape(name) + "(\\.exe)?(?=\\s|$))", "", RegexOptions.IgnoreCase);
                rest = Regex.Replace(rest, @"\s(-d|--distribution(-id)?|--cd|-ExecutionPolicy|-ep)\s+(""[^""]*""|\S+)|\s~(?=\s|$)", "", RegexOptions.IgnoreCase);
                if (!Regex.IsMatch(rest, @"\s[^\s/-]")) return "";   // nothing but switches
            }
            using (SHA256 h = SHA256.Create()) return BitConverter.ToString(h.ComputeHash(Encoding.UTF8.GetBytes(command)), 0, 6).Replace("-", "").ToLowerInvariant();
        }

        // Whether two terminals have a tab that was started with the same command.
        public static bool Shared(string a, string b)
        {
            return !string.IsNullOrEmpty(a) && !string.IsNullOrEmpty(b) && a.Split(' ').Intersect(b.Split(' ')).Any();
        }

        // Some programs show in the title whether they are busy. Claude Code and Codex turn a
        // spinner of braille dots in front while they work, and Claude Code puts a star there
        // while it waits. Null when the title doesn't tell.
        public static bool? Busy(string title)
        {
            string t = (title ?? "").TrimStart();
            if (t.Length == 0) return null;
            return t[0] > '\u2800' && t[0] <= '\u28ff' ? true : t[0] == '\u2733' ? false : (bool?)null;
        }

        // Mail and chat pages count what is unread in their title: "(3) Chat" or "Inbox (3) - Mail".
        public static int Unread(string title)
        {
            Match m = Regex.Match(title ?? "", @"^(?:\w+ )?\((\d{1,6})\+?\)(?=\s|$)");
            return m.Success ? int.Parse(m.Groups[1].Value) : 0;
        }

        static bool SameApp(Item i, WindowInfo w, bool moved)
        {
            return SameProgram(i.Exe, w.Exe) && (moved || SamePath(i.Exe, w.Exe))
                && string.Equals(i.Profile ?? "", w.Profile ?? "", StringComparison.OrdinalIgnoreCase);
        }

        // What to call an app: after itself rather than after what is open in it, if its title tells them
        // apart. product is what its program says it belongs to.
        public static string NameOf(string exe, string title, string product)
        {
            string name = IsBrowserWindow(exe, title) ? ExeName(exe) : IsBrowser(exe) ? Page(title) : title ?? "", end = Regex.Replace(Ending(title), @"\s+v?\d[\d.]*$", "");
            if (end != "" && new[] { ExeName(exe), product }.Any(n => string.Equals(end, n, StringComparison.OrdinalIgnoreCase))) name = end;
            Match said = Regex.Match(name, @"^([^\s:][^:]{2,30}[^\s:]):\s");   // "App: what it is for"
            if (said.Success) name = said.Groups[1].Value;
            if (name == "msedge") name = "Edge";
            return name.Length == 0 ? name : char.ToUpper(name[0]) + name.Substring(1);
        }

        // One or two letters to know an app by when it has no icon: "Music Player" and "MusicPlayer" are both MP.
        public static string Initials(string name)
        {
            MatchCollection all = Regex.Matches(name ?? "", @"\p{Lu}(?=\p{Ll})|(?<![\p{L}\p{N}])[\p{L}\p{N}]");
            string s = string.Concat(all.Cast<Match>().Take(2).Select(m => m.Value));
            return s.ToUpperInvariant();
        }

        static readonly string[] Runtimes = { "python", "pythonw", "node", "java", "javaw", "electron", "applicationframehost" };

        // Programs that run the apps of others, so their own icon and name say nothing.
        public static bool IsRuntime(string exe) { return Runtimes.Contains(ExeName(exe).ToLowerInvariant()); }

        // Whether two entries are windows of one app, and so most likely have the same icon.
        public static bool SameApp(Item a, Item b)
        {
            return SameProgram(a.Exe, b.Exe) && string.Equals(a.Profile ?? "", b.Profile ?? "", StringComparison.OrdinalIgnoreCase)
                && (string.IsNullOrEmpty(a.Profile) && !IsRuntime(a.Exe) || FirstWord(a.Name) == FirstWord(b.Name));
        }

        static string FirstWord(string name) { return Regex.Match(name ?? "", @"[\p{L}\p{N}]+").Value.ToLowerInvariant(); }

        public static Item FromWindow(WindowInfo w, Slot slot)
        {
            return new Item
            {
                Name = NameOf(w.Exe, w.Title, ""), Exe = w.Exe, Class = StableClass(w.Class), Title = w.Title, Profile = w.Profile ?? "", Slot = slot,
                AnyTitle = IsBrowserWindow(w.Exe, w.Title) || !string.IsNullOrEmpty(w.Profile)
            };
        }

        // Some programs keep a working window off the screen and capture it for a
        // small display, as HYTE Nexus does for LCD panels. Moving or resizing one
        // breaks that picture.
        public static bool KeptOffScreen(string cls, bool toolWindow, Rectangle r, IEnumerable<Rectangle> screens)
        {
            return (cls ?? "").StartsWith("Nexus.Overlay.") || (toolWindow && !screens.Any(s => s.IntersectsWith(r)));
        }

        // Pairs waiting items with open windows, surest matches first. The last
        // round accepts a changed title only if it leaves no doubt which window it is.
        // Then the same again for apps that were installed in another folder.
        public static List<KeyValuePair<Item, WindowInfo>> Pair(List<Item> items, List<WindowInfo> windows)
        {
            var result = new List<KeyValuePair<Item, WindowInfo>>();
            var waiting = new List<Item>(items);
            var free = new List<WindowInfo>(windows);
            var rounds = new Func<Item, WindowInfo, bool>[]
            {
                (i, w) => i.Window != 0 && i.Window == w.Hwnd.ToInt64(),
                (i, w) => Shared(i.Command, w.Command),
                (i, w) => i.Title == w.Title && (Telling(i.Title) || !i.IsHeldTerminal),
                (i, w) => SameTitle(i.Title, w.Title) && (Telling(i.Title) || !i.IsHeldTerminal),
                (i, w) => IsBrowser(i.Exe) && SamePage(i.Title, w.Title),
                (i, w) => !IsBrowser(i.Exe) && !i.IsHeldTerminal && SameTitle(Ending(i.Title), Ending(w.Title)),
                (i, w) => i.AnyTitle && IsBrowserWindow(i.Exe, i.Title) == IsBrowserWindow(w.Exe, w.Title)
            };
            foreach (bool moved in new[] { false, true })
                foreach (var ok in rounds)
                    foreach (Item i in waiting.ToArray())
                    {
                        WindowInfo hit = free.FirstOrDefault(w => SameApp(i, w, moved) && i.Class == StableClass(w.Class) && ok(i, w));
                        if (hit == null) continue;
                        result.Add(new KeyValuePair<Item, WindowInfo>(i, hit));
                        waiting.Remove(i);
                        free.Remove(hit);
                    }
            return result;
        }
    }
}
