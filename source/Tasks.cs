using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace WindowDock
{
    // The dock's own small window with what the user still has to do, sent by the apps that
    // keep such lists. It is docked like any other window. A click on a task opens it in its
    // app, and one on the ring in front of it ticks it off there.
    class TaskList : OwnWindow
    {
        // Something to click or point at: a task, its ring, or the line that opens the app.
        class Hit { public Rectangle Bounds; public Feed Feed; public ToDo Task; public bool Done; public string Tip = ""; }

        const int Head = 30, Row = 30, Foot = 26, Pad = 6;
        const TextFormatFlags Plain = TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;

        readonly List<Hit> hits = new List<Hit>();
        readonly Dictionary<string, DateTime> ticked = new Dictionary<string, DateTime>();   // just now, until the app drops them
        readonly ToolTip tip = new ToolTip { InitialDelay = 500, ShowAlways = true };
        List<Feed> feeds = new List<Feed>();
        string shown = "", tipped = "";
        Point mouse = new Point(-1, -1);

        public event Action<Feed, ToDo, bool> Chosen = delegate { };

        public TaskList() : base("Tasks") { }

        // True when something in it changed.
        public bool Display(List<Feed> from, float zoom, DateTime now)
        {
            feeds = from;
            scale = zoom;
            var there = new HashSet<string>(feeds.SelectMany(f => f.Tasks.Select(t => Key(f, t))));
            foreach (string k in ticked.Keys.Where(k => !there.Contains(k) || now - ticked[k] > TimeSpan.FromMinutes(2)).ToList()) ticked.Remove(k);
            string next = zoom + "\n" + string.Join("\n", feeds.Select(f => State(f, now) + "\t" + Count(f, now) + "\t" + f.More + "\t"
                + string.Join("\n", f.Tasks.Select(t => Key(f, t) + "\t" + t.Title + "\t" + t.Note + "\t" + t.Star + "\t" + t.When(now) + "\t" + t.IsLate(now) + "\t" + ticked.ContainsKey(Key(f, t))))));
            if (next == shown) return false;
            shown = next;
            Invalidate();
            return true;
        }

        // How high it has to be to show everything.
        public int Wanted { get { return feeds.Sum(f => S(Head) + S(Row) * Math.Max(1, f.Tasks.Count) + (f.More > 0 ? S(Foot) : 0)) + S(Pad); } }

        // A task that repeats comes back under the same id with another date.
        static string Key(Feed f, ToDo t) { return f.Key + "/" + t.Id + "/" + t.Due; }

        // Its list may be out of date once the app has closed.
        static string State(Feed f, DateTime now)
        {
            DateTime at = f.Written.ToLocalTime();
            return now - at < TimeSpan.FromMinutes(3) ? "" : "not running, list from " + (at.Date == now.Date ? "" : at.ToString("d MMM") + " ") + at.ToShortTimeString();
        }

        string Count(Feed f, DateTime now)
        {
            List<ToDo> open = f.Tasks.Where(t => !ticked.ContainsKey(Key(f, t))).ToList();
            int late = open.Count(t => t.IsLate(now)), today = open.Count(t => t.At != null && t.At.Value.Date == now.Date && !t.IsLate(now));
            return string.Join(", ", new[] { late > 0 ? late + " late" : "", today > 0 ? today + " today" : "" }.Where(s => s != ""));
        }

        // The same list as lines of text, for the button on the bar.
        public IEnumerable<string> Lines(DateTime now)
        {
            return feeds.SelectMany(f => f.Tasks).Select(t => t.Title + (t.At == null ? "" : "   " + (t.IsLate(now) && t.At.Value.Date == now.Date ? "late, " : "") + t.When(now).ToLower()));
        }

        // ---- the mouse ----

        Hit At(Point p) { return hits.LastOrDefault(h => h.Bounds.Contains(p)); }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            Hit was = At(mouse), on = At(e.Location);
            mouse = e.Location;
            if (was != on) Invalidate();
            Cursor = on == null ? Cursors.Default : Cursors.Hand;
            string about = on == null ? "" : on.Tip;
            if (about == tipped) return;
            tipped = about;
            tip.SetToolTip(this, about);
        }

        protected override void OnMouseLeave(EventArgs e) { mouse = new Point(-1, -1); Invalidate(); }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            Hit h = e.Button == MouseButtons.Left ? At(e.Location) : null;
            if (h == null) return;
            if (h.Done)
            {
                if (ticked.ContainsKey(Key(h.Feed, h.Task))) return;
                ticked[Key(h.Feed, h.Task)] = DateTime.Now;
                Invalidate();
            }
            Chosen(h.Feed, h.Task, h.Done);
        }

        // ---- drawing ----

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            hits.Clear();
            DateTime now = DateTime.Now;
            int y = 0;
            using (var normal = new Font("Segoe UI", S(14), GraphicsUnit.Pixel))
            using (var small = new Font("Segoe UI", S(12), GraphicsUnit.Pixel))
            using (var struck = new Font("Segoe UI", S(14), FontStyle.Strikeout, GraphicsUnit.Pixel))
                foreach (Feed f in feeds)
                {
                    var head = new Rectangle(S(12), y, Width - S(24), S(Head));
                    string state = State(f, now), count = state != "" ? state : Count(f, now);
                    TextRenderer.DrawText(g, f.App.ToUpper(), small, head, Strip.Text2, Plain | TextFormatFlags.EndEllipsis);
                    TextRenderer.DrawText(g, count, small, head, state == "" && count.Contains("late") ? Strip.Alarm : Strip.Text2, Plain | TextFormatFlags.Right);
                    y += S(Head);
                    // What doesn't fit is counted in the last line.
                    int room = Height - y - S(Pad), fit = f.Tasks.Count;
                    if (feeds.Count == 1 && fit * S(Row) + (f.More > 0 ? S(Foot) : 0) > room) fit = Math.Max(0, (room - S(Foot)) / S(Row));
                    if (f.Tasks.Count == 0) TextRenderer.DrawText(g, f.More > 0 ? "Nothing pressing" : "Nothing left to do", normal, new Rectangle(S(12), y, Width - S(24), S(Row)), Strip.Text2, Plain);
                    foreach (ToDo t in f.Tasks.Take(fit))
                    {
                        DrawTask(g, f, t, new Rectangle(0, y, Width, S(Row)), normal, small, struck, now);
                        y += S(Row);
                    }
                    if (f.Tasks.Count == 0) y += S(Row);
                    int more = f.More + f.Tasks.Count - fit;
                    if (more == 0) continue;
                    var foot = new Rectangle(0, y, Width, S(Foot));
                    bool hot = Glow(g, foot);
                    TextRenderer.DrawText(g, more + " more in " + f.App, small, new Rectangle(S(38), y, Width - S(50), S(Foot)), hot ? Strip.Text1 : Strip.Text2, Plain | TextFormatFlags.EndEllipsis);
                    hits.Add(new Hit { Bounds = foot, Feed = f });
                    y += S(Foot);
                }
        }

        bool Glow(Graphics g, Rectangle r)
        {
            if (!r.Contains(mouse)) return false;
            using (var b = new SolidBrush(Strip.Hover)) g.FillRectangle(b, r);
            return true;
        }

        // The ring to tick it off, a star, the title, the note where there is room, and when it is due.
        void DrawTask(Graphics g, Feed f, ToDo t, Rectangle r, Font normal, Font small, Font struck, DateTime now)
        {
            Glow(g, r);
            bool done = ticked.ContainsKey(Key(f, t)), late = t.IsLate(now), today = t.At != null && t.At.Value.Date == now.Date;
            string when = t.When(now);
            Func<string, Font, int> wide = (s, font) => TextRenderer.MeasureText(g, s, font, r.Size, Plain).Width;
            var hit = new Hit { Bounds = r, Feed = f, Task = t };
            hits.Add(hit);
            int x = S(12);
            if (f.DoneTask != "")
            {
                var ring = new Rectangle(x, r.Top + (r.Height - S(15)) / 2, S(15), S(15));
                var around = new Rectangle(0, r.Top, S(34), r.Height);
                bool on = around.Contains(mouse);
                using (var pen = new Pen(done || on ? Strip.Good : late ? Strip.Alarm : Strip.Text2, 1.5f * scale)) g.DrawEllipse(pen, ring);
                if (done || on)
                    using (var pen = new Pen(Strip.Good, 2f * scale))
                        g.DrawLines(pen, new[] { new PointF(ring.Left + ring.Width * 0.27f, ring.Top + ring.Height * 0.52f), new PointF(ring.Left + ring.Width * 0.44f, ring.Top + ring.Height * 0.7f), new PointF(ring.Left + ring.Width * 0.75f, ring.Top + ring.Height * 0.32f) });
                hits.Add(new Hit { Bounds = around, Feed = f, Task = t, Done = true });
                x = S(38);
            }
            int right = r.Right - S(12);
            if (when != "")
            {
                int w = wide(when, small);
                TextRenderer.DrawText(g, when, small, new Rectangle(right - w, r.Top, w, r.Height), done ? Strip.Text2 : late ? Strip.Alarm : today ? Strip.Slow : Strip.Text2, Plain);
                right -= w + S(12);
            }
            if (t.Star)
            {
                Star(g, new RectangleF(x, r.Top + (r.Height - S(13)) / 2f, S(13), S(13)));
                x += S(18);
            }
            int title = Math.Min(wide(t.Title, normal), Math.Max(0, right - x));
            TextRenderer.DrawText(g, t.Title, done ? struck : normal, new Rectangle(x, r.Top, title, r.Height), done ? Strip.Text2 : Strip.Text1, Plain | TextFormatFlags.EndEllipsis);
            // The whole of it as a tip, but only when something is missing, as tips cover the next tasks.
            if (title < wide(t.Title, normal) || t.Note != "" && x + title + S(12) + wide(t.Note, small) > right) hit.Tip = t.Title + (t.Note == "" ? "" : "\n" + t.Note);
            x += title + S(12);
            if (t.Note != "" && right - x > S(60)) TextRenderer.DrawText(g, t.Note, small, new Rectangle(x, r.Top, right - x, r.Height), Strip.Faint, Plain | TextFormatFlags.EndEllipsis);
        }

        static void Star(Graphics g, RectangleF r)
        {
            var points = Enumerable.Range(0, 10).Select(k =>
            {
                double angle = Math.PI * k / 5, reach = r.Width / 2 * (k % 2 == 0 ? 1 : 0.42);
                return new PointF((float)(r.Left + r.Width / 2 + Math.Sin(angle) * reach), (float)(r.Top + r.Height / 2 - Math.Cos(angle) * reach));
            }).ToArray();
            using (var b = new SolidBrush(Strip.Slow)) g.FillPolygon(b, points);
        }

        // For its button on the bar: three lines, the first one ticked.
        public static Bitmap Picture()
        {
            var b = new Bitmap(32, 32);
            using (Graphics g = Graphics.FromImage(b))
            using (var line = new Pen(Strip.Text1, 3))
            using (var tick = new Pen(Strip.Good, 3))
            using (var dot = new SolidBrush(Strip.Text2))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.DrawLines(tick, new[] { new PointF(2, 7), new PointF(5.5f, 10.5f), new PointF(11, 4) });
                foreach (int y in new[] { 7, 16, 25 }) g.DrawLine(line, 15, y, 30, y);
                foreach (int y in new[] { 16, 25 }) g.FillEllipse(dot, 4, y - 2.5f, 5, 5);
            }
            return b;
        }
    }
}
