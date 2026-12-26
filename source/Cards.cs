using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace WindowDock
{
    // A small window of the dock itself, docked like any other. It never takes the keyboard and
    // has no button on the taskbar. ShowInTaskbar would give it an owner, which can keep it on
    // top of other windows. The dock shows and hides it.
    class OwnWindow : Form
    {
        protected float scale = 1;
        bool down;   // the left button went down here, so letting it go is a click

        protected OwnWindow(string title)
        {
            FormBorderStyle = FormBorderStyle.None;
            AutoScaleMode = AutoScaleMode.None;
            StartPosition = FormStartPosition.Manual;
            DoubleBuffered = ResizeRedraw = true;
            BackColor = Strip.Back;
            Text = title;
        }

        protected override CreateParams CreateParams
        {
            get { CreateParams p = base.CreateParams; p.ExStyle = p.ExStyle & ~0x40000 | 0x80 | 0x08000000; return p; }
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x21) m.Result = new IntPtr(3); else base.WndProc(ref m);
        }

        protected override void OnMouseDown(MouseEventArgs e) { down = e.Button == MouseButtons.Left; }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            bool click = down && e.Button == MouseButtons.Left;
            down = false;
            if (click) Clicked(e.Location);
        }

        protected virtual void Clicked(Point at) { }

        protected int S(int v) { return (int)Math.Round(v * scale); }
    }

    // Draws what an app sent for one view: rows, a graph and a picture, below each other. The part
    // of a window that a view can have is drawn by Windows, in the room that is left for it.
    // It is small beside a button on the bar, and larger in a window of its own.
    class CardArt : IDisposable
    {
        const TextFormatFlags Flags = TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.VerticalCenter;

        readonly bool large;
        readonly int letters, high, plotHigh;
        float scale = 1;
        List<View.Row> rows = new List<View.Row>();
        Graph graph;
        Bitmap image;             // and the file it is from
        string imageFile = "";
        DateTime imageOf;
        Rectangle table, plot, frame;
        int values;               // the room that the values need at the right

        public CardArt(bool large)
        {
            this.large = large;
            letters = large ? 13 : 11;
            high = large ? 26 : 20;
            plotHigh = large ? 80 : 54;
        }

        int S(int v) { return (int)Math.Round(v * scale); }

        // Nothing for no view. open says whether the window can be seen, for a view that is a part of it.
        public void Take(View v, string folder, bool open, float zoom)
        {
            scale = zoom;
            graph = v == null || v.Graph == null ? null : v.Graph.Draw();
            rows = v == null ? new List<View.Row>() : v.Rows;
            LoadImage(v == null || v.Picture == "" ? "" : Path.Combine(folder, v.Picture));
            if (v == null) return;
            string missing = v.Part != null && !open ? "Only shows while the window is open." : v.Part == null && rows.Count == 0 && graph == null && image == null ? "Nothing to show just now." : "";
            if (missing != "") rows = rows.Concat(new[] { new View.Row { Label = missing, Value = "", Level = "quiet" } }).ToList();
        }

        // Keeps the picture until the app has drawn another. While it is being replaced the last one will do.
        void LoadImage(string file)
        {
            try
            {
                DateTime of = file == "" ? DateTime.MinValue : File.GetLastWriteTimeUtc(file);
                if (file == imageFile && of == imageOf) return;
                Bitmap next = null;
                if (file != "" && File.Exists(file) && new FileInfo(file).Length < 2000000)
                    using (var from = new MemoryStream(File.ReadAllBytes(file)))
                    using (var read = new Bitmap(from))
                        if (read.Width <= 2000 && read.Height <= 2000) next = new Bitmap(read);
                if (image != null) image.Dispose();
                image = next;
                imageFile = file;
                imageOf = of;
            }
            catch (Exception) { if (file != imageFile && image != null) { image.Dispose(); image = null; imageFile = ""; } }
        }

        Font Face() { return new Font("Segoe UI", S(letters), GraphicsUnit.Pixel); }

        static int Wide(string text, Font f) { return text == "" ? 0 : TextRenderer.MeasureText(text, f).Width; }

        // Made at twice the size of the card, so it is sharp in a wider window too.
        Size Drawn(int most)
        {
            if (image == null) return Size.Empty;
            double fit = Math.Min(large ? 1 : scale / 2, most / (double)image.Width);
            if (!large) fit = Math.Min(fit, S(280) / (double)image.Height);
            return new Size(Math.Max(1, (int)(image.Width * fit)), Math.Max(1, (int)(image.Height * fit)));
        }

        // How wide it would like to be, at most this.
        public int Natural(int most)
        {
            using (Font f = Face())
            {
                int width = rows.Select(r => Wide(r.Label, f) + S(10) + (r.Values == null ? Wide(r.Value, f) : ValuesWide(f) + S(96))).Concat(new[] { Drawn(most).Width }).Max();
                if (graph != null) width = Math.Max(width, Math.Max(S(280), Wide(graph.Range + graph.Middle + graph.Extremes, f) + S(12)));
                return Math.Min(most, width);
            }
        }

        int ValuesWide(Font f) { return rows.Select(r => Wide(r.Value, f)).DefaultIfEmpty().Max(); }

        // Gives everything its place, and says where it ends.
        public int Place(int left, int top, int width)
        {
            using (Font f = Face()) values = ValuesWide(f);
            table = new Rectangle(left, top, width, rows.Count * S(high));
            int down = rows.Count > 0 ? table.Bottom + S(4) : top;
            if (graph != null)
            {
                plot = new Rectangle(left, down + S(2), width, S(plotHigh));
                down = plot.Bottom + S(22);
            }
            Size drawn = Drawn(width);
            frame = new Rectangle(left + (width - drawn.Width) / 2, down, drawn.Width, drawn.Height);
            return drawn.Height > 0 ? frame.Bottom + S(8) : down;
        }

        // Rows below end are left out.
        public void Draw(Graphics g, int end = int.MaxValue)
        {
            using (Font f = Face())
            {
                for (int n = 0; n < rows.Count; n++)
                {
                    var at = new Rectangle(table.Left, table.Top + n * S(high), table.Width, S(high));
                    if (at.Bottom <= end) DrawRow(g, rows[n], f, at);
                }
                if (graph != null) DrawGraph(g, graph, plot, f, scale);
            }
            if (image == null) return;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.DrawImage(image, frame);
            g.PixelOffsetMode = PixelOffsetMode.Default;
        }

        // A line of text with a value at the right, over a bar for its share.
        void DrawRow(Graphics g, View.Row r, Font f, Rectangle at)
        {
            Color? level = r.Level == "bad" || r.Level == "down" ? Strip.Alarm : r.Level == "warn" ? Strip.Slow : r.Level == "up" ? Strip.Good : (Color?)null;
            if (r.Share != null)
            {
                using (var b = new SolidBrush(Color.FromArgb(18, Strip.Text1))) g.FillRectangle(b, at.Left, at.Top + 1, at.Width, at.Height - 2);
                using (var b = new SolidBrush(Color.FromArgb(75, level ?? Preview.Line))) g.FillRectangle(b, at.Left, at.Top + 1, (int)(at.Width * r.Share.Value), at.Height - 2);
            }
            int wide = Wide(r.Value, f), line = S(large ? 160 : 90);
            if (r.Values != null)
            {
                wide = values + line + S(6);
                if (at.Width - wide > S(40)) DrawLine(g, r.Values, new RectangleF(at.Right - wide + S(2), at.Top + S(4), line, at.Height - S(8)));
                else wide = values;
            }
            TextRenderer.DrawText(g, r.Value, f, at, level ?? Strip.Text1, Flags | TextFormatFlags.Right);
            TextRenderer.DrawText(g, r.Label, f, new Rectangle(at.Left, at.Top, at.Width - wide, at.Height), r.Level == "quiet" ? Preview.Quiet : Strip.Text1, Flags);
        }

        // A small one, as high as the text. Changes of a few hundredths of the value stay small.
        void DrawLine(Graphics g, List<double?> all, RectangleF r)
        {
            double least = all.Min().Value, most = all.Max().Value, middle = (least + most) / 2, span = Math.Max(most - least, Math.Abs(middle) / 20);
            if (span == 0) span = 1;
            Func<int, PointF> at = n => new PointF(r.Left + r.Width * n / (all.Count - 1), (float)(r.Top + r.Height * (0.5 - (all[n].Value - middle) / span)));
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var pen = new Pen(Preview.Line, S(5) / 4f))
            using (var dot = new SolidBrush(Preview.Line))
            {
                for (int n = 1; n < all.Count; n++) if (all[n] != null && all[n - 1] != null) g.DrawLine(pen, at(n - 1), at(n));
                int last = all.FindLastIndex(v => v != null);
                g.FillEllipse(dot, at(last).X - S(2), at(last).Y - S(2), S(4), S(4));
            }
            g.SmoothingMode = SmoothingMode.None;
        }

        // The newest value is on the right, with a dot. What it covers is written below it.
        public static void DrawGraph(Graphics g, Graph graph, Rectangle plot, Font f, float scale)
        {
            Func<int, int> S = v => (int)Math.Round(v * scale);
            using (var b = new SolidBrush(Preview.Paper)) g.FillRectangle(b, plot);
            RectangleF r = RectangleF.FromLTRB(plot.Left + S(3), plot.Top + S(4), plot.Right - S(5), plot.Bottom - S(3));
            double seconds = Math.Max(1, (graph.To - graph.From).TotalSeconds), span = graph.High - graph.Low;
            Func<double, float> height = v => (float)(r.Bottom - (v - graph.Low) / span * r.Height);
            float floor = height(Math.Min(Math.Max(graph.Low, 0), graph.High));
            using (var pen = new Pen(Preview.Back)) { g.DrawLine(pen, r.Left, r.Top + r.Height / 2, r.Right, r.Top + r.Height / 2); g.DrawLine(pen, r.Left, floor, r.Right, floor); }
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var wash = new SolidBrush(Color.FromArgb(40, Preview.Line)))
            using (var pen = new Pen(Preview.Line, S(3) / 2f) { LineJoin = LineJoin.Round })
            using (var dot = new SolidBrush(Preview.Line))
                foreach (Reading[] part in graph.Lines)
                {
                    PointF[] at = part.Select(p => new PointF((float)(r.Left + (p.At - graph.From).TotalSeconds / seconds * r.Width), height(p.Value))).ToArray();
                    PointF last = at[at.Length - 1];
                    if (at.Length > 1)
                    {
                        g.FillPolygon(wash, at.Concat(new[] { new PointF(last.X, floor), new PointF(at[0].X, floor) }).ToArray());
                        g.DrawLines(pen, at);
                    }
                    float size = part == graph.Lines[graph.Lines.Count - 1] ? S(5) : at.Length == 1 ? S(2) : 0;
                    if (size > 0) g.FillEllipse(dot, last.X - size / 2, last.Y - size / 2, size, size);
                }
            g.SmoothingMode = SmoothingMode.None;
            var under = new Rectangle(plot.Left, plot.Bottom + S(2), plot.Width, S(16));
            TextRenderer.DrawText(g, graph.Range, f, under, Preview.Quiet, Flags);
            TextRenderer.DrawText(g, graph.Middle, f, under, Preview.Quiet, Flags | TextFormatFlags.HorizontalCenter);
            TextRenderer.DrawText(g, graph.Extremes, f, under, Preview.Quiet, Flags | TextFormatFlags.Right);
        }

        public void Dispose() { if (image != null) image.Dispose(); image = null; }
    }

    // One view of an app that the user keeps in the side panel. A click opens the app.
    class CardWindow : OwnWindow
    {
        const int Head = 30, Pad = 9;

        readonly CardArt art = new CardArt(true);
        Feed feed;
        View view;
        string state = "";
        IntPtr source, picture;   // for a view that is a part of the app's window
        bool over;

        public event Action<Feed> Chosen = delegate { };

        public CardWindow(string title) : base(title) { }

        // of is the app's window, for a view that is a part of it. True when something changed.
        public bool Display(Feed f, View v, string folder, IntPtr of, float zoom)
        {
            if (v.Part == null || of != IntPtr.Zero && (!Native.IsWindowVisible(of) || Native.IsIconic(of))) of = IntPtr.Zero;
            string next = f.Late ? "last heard at " + f.Written.ToLocalTime().ToShortTimeString() : f.App;
            if (f == feed && of == source && zoom == scale && next == state) return false;
            feed = f;
            view = v;
            state = next;
            scale = zoom;
            if (of != source)
            {
                Native.StopPicture(picture);
                picture = of == IntPtr.Zero ? IntPtr.Zero : Native.StartPicture(Handle, of);
                source = of;
            }
            art.Take(v, folder, of != IntPtr.Zero, zoom);
            Text = v.Name;
            Live(Width);
            Invalidate();
            return true;
        }

        protected override void OnResize(EventArgs e) { base.OnResize(e); if (view != null) Live(Width); }

        // How high it has to be to show everything at this width.
        public int Wanted(int width) { return Live(width) + S(4); }

        // Has Windows draw the part of the app's window, if there is one, and says where everything ends.
        int Live(int width)
        {
            int down = art.Place(S(Pad), S(Head), width - 2 * S(Pad));
            if (picture == IntPtr.Zero) return down;
            Size all = Native.InsideOf(source);
            Rectangle cut = view.Cut(all);
            if (cut.Width < 1 || cut.Height < 1) return down;
            double fit = Math.Min(1, (width - 2 * S(Pad)) / (double)cut.Width);
            var to = new Rectangle(S(Pad), down, Math.Max(1, (int)(cut.Width * fit)), Math.Max(1, (int)(cut.Height * fit)));
            if (width == Width) Native.PlacePicture(picture, to, cut);
            return to.Bottom + S(8);
        }

        protected override void OnMouseEnter(EventArgs e) { over = true; Cursor = feed != null && feed.Open != "" ? Cursors.Hand : Cursors.Default; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { over = false; Invalidate(); }
        protected override void Clicked(Point at) { if (feed != null) Chosen(feed); }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (view == null) return;
            const TextFormatFlags flags = TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis;
            var head = new Rectangle(S(Pad), 0, Width - 2 * S(Pad), S(Head));
            using (var f = new Font("Segoe UI", S(12), GraphicsUnit.Pixel))
            {
                int wide = TextRenderer.MeasureText(state, f).Width;
                TextRenderer.DrawText(e.Graphics, state, f, head, feed.Late ? Strip.Slow : over ? Strip.Text1 : Strip.Text2, flags | TextFormatFlags.Right);
                TextRenderer.DrawText(e.Graphics, view.Name.ToUpper(), f, new Rectangle(head.Left, head.Top, head.Width - wide, head.Height), Strip.Text2, flags);
            }
            art.Draw(e.Graphics, Height);
        }

        protected override void Dispose(bool all)
        {
            Native.StopPicture(picture);
            picture = IntPtr.Zero;
            if (all) art.Dispose();
            base.Dispose(all);
        }

        // For its button on the bar: three bars and a line.
        public static Bitmap Picture()
        {
            var b = new Bitmap(32, 32);
            using (Graphics g = Graphics.FromImage(b))
            using (var bar = new SolidBrush(Strip.Text2))
            using (var line = new Pen(Preview.Line, 3) { LineJoin = LineJoin.Round })
            {
                g.FillRectangle(bar, 3, 20, 6, 10);
                g.FillRectangle(bar, 13, 15, 6, 15);
                g.FillRectangle(bar, 23, 18, 6, 12);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.DrawLines(line, new[] { new PointF(3, 13), new PointF(12, 5), new PointF(19, 9), new PointF(29, 3) });
            }
            return b;
        }
    }
}
