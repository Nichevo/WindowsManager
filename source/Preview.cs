using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace WindowDock
{
    // A line or more of text in a preview. Quiet ones are explanations, in grey.
    class Note
    {
        public readonly string Text;
        public readonly bool Quiet;
        public Rectangle Bounds;
        public Note(string text, bool quiet) { Text = text; Quiet = quiet; }
    }

    // Appears beside the button under the mouse: the app's name, what it is doing, its
    // alerts, and a live picture of its window or the text that is now in a terminal.
    // Beside a number it shows what that is made up of and what it has been. An app can
    // also send views of its own to show there, see View.
    class Preview : Form
    {
        const int Lines = 18;
        const TextFormatFlags Wrapped = TextFormatFlags.NoPrefix | TextFormatFlags.WordBreak;
        public static readonly Color Back = Color.FromArgb(40, 43, 49), Paper = Color.FromArgb(18, 19, 22), Quiet = Color.FromArgb(170, 175, 184), Line = Color.FromArgb(86, 156, 255);
        static readonly Color Edge = Color.FromArgb(90, 96, 108);

        IntPtr picture, source;   // and the window it is of
        Rectangle inside;         // where the picture or the text goes
        string name = "", state = "";
        IList<Note> notes = new Note[0];
        string[] text;
        Graph graph;
        Rectangle plot;
        readonly CardArt art = new CardArt(false);   // what an app sent to show here
        string choice = "", others = "";
        float scale = 1;

        public Preview()
        {
            FormBorderStyle = FormBorderStyle.None;
            AutoScaleMode = AutoScaleMode.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            DoubleBuffered = true;
            BackColor = Back;
            Text = "Window Dock preview";
        }

        // On top, a tool window, and one that never takes the keyboard. Shown and hidden
        // by Windows' own calls, as Show and TopMost can both bring a form to the front.
        protected override CreateParams CreateParams
        {
            get { CreateParams p = base.CreateParams; p.ExStyle |= 0x08 | 0x80 | 0x08000000; return p; }
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x21) m.Result = new IntPtr(3); else base.WndProc(ref m);   // a click doesn't activate it either
        }

        public bool Open { get; private set; }

        int S(int v) { return (int)Math.Round(v * scale); }

        // of is the window to picture, or zero for none. words, when given, are shown
        // instead. The preview goes beside the button, on the side away from the bar.
        // A view takes the place of the picture of the whole window. chosen and more, at
        // the bottom, are the name of what is shown and how to get to something else.
        public void Display(string title, string doing, IList<Note> about, IntPtr of, string[] words, Rectangle button, Rectangle bar, Rectangle screen, float zoom, Graph past = null, View view = null, string folder = "", string chosen = "", string more = "")
        {
            scale = zoom;
            graph = past;
            choice = chosen;
            others = more;
            if (view != null) words = null;
            if (view != null && (view.Part == null || of != IntPtr.Zero && (!Native.IsWindowVisible(of) || Native.IsIconic(of)))) of = IntPtr.Zero;
            art.Take(view, folder, of != IntPtr.Zero, zoom);
            name = title;
            state = doing;
            notes = about;
            text = words;
            if (words != null) of = IntPtr.Zero;
            if (of != source)
            {
                Native.StopPicture(picture);
                picture = of == IntPtr.Zero ? IntPtr.Zero : Native.StartPicture(Handle, of);
                source = of;
            }
            Size size = Native.PictureSize(picture);
            Rectangle? part = null;
            if (view != null && of != IntPtr.Zero)
            {
                part = view.Cut(Native.InsideOf(of));
                size = part.Value.Size;
            }

            int pad = S(8), head = S(38);
            Size area = Size.Empty;
            if (words != null) area = new Size(S(560), S(13) * Lines + pad);
            else if (size.Width > 0 && size.Height > 0)
            {
                double fit = Math.Min(1, Math.Min(S(380) / (double)size.Width, S(280) / (double)size.Height));
                area = new Size(Math.Max(1, (int)(size.Width * fit)), Math.Max(1, (int)(size.Height * fit)));
            }
            int width = area.Width, down = pad + head;
            using (Font bold = Face(12, FontStyle.Bold))
            using (Font plain = Face(11, FontStyle.Regular))
            {
                int widest = notes.Select(n => TextRenderer.MeasureText(n.Text, plain, Size.Empty, TextFormatFlags.NoPrefix).Width)
                    .Concat(new[] { TextRenderer.MeasureText(name, bold).Width, TextRenderer.MeasureText(state, plain).Width }).Max();
                width = Math.Max(width, Math.Min(S(380), widest));
                if (choice != "") width = Math.Max(width, Math.Min(S(380), TextRenderer.MeasureText(choice + others, plain).Width + S(12)));
                if (view != null) width = Math.Max(width, Math.Max(S(240), art.Natural(S(380))));
                if (graph != null)
                {
                    width = Math.Max(Math.Max(width, S(280)), Math.Min(S(380), TextRenderer.MeasureText(graph.Range + graph.Extremes, plain).Width + S(12)));
                    plot = new Rectangle(pad, down + S(2), width, S(54));
                    down = plot.Bottom + S(22);
                }
                foreach (Note n in notes)
                {
                    n.Bounds = new Rectangle(pad, down, width, TextRenderer.MeasureText(n.Text, plain, new Size(width, int.MaxValue), Wrapped).Height);
                    down = n.Bounds.Bottom + S(2);
                }
                if (notes.Count > 0) down += S(4);
                if (view != null) down = art.Place(pad, down, width);
            }
            int foot = choice == "" ? 0 : S(18);
            var box = new Size(width + 2 * pad, down + area.Height + (area.Height > 0 ? pad : 0) + foot);
            inside = new Rectangle((box.Width - area.Width) / 2, down, area.Width, area.Height);

            bool top = bar.Width > bar.Height;
            int x = top ? button.Left + (button.Width - box.Width) / 2 : bar.Left > screen.Left + screen.Width / 2 ? bar.Left - box.Width - S(6) : bar.Right + S(6);
            int y = top ? bar.Bottom + S(6) : button.Top + (button.Height - box.Height) / 2;
            x = Math.Max(screen.Left + S(4), Math.Min(x, screen.Right - box.Width - S(4)));
            y = Math.Max(screen.Top + S(4), Math.Min(y, screen.Bottom - box.Height - S(4)));
            Native.SetWindowPos(Handle, Native.TOPMOST, x, y, box.Width, box.Height, Native.SWP_NOACTIVATE | Native.SWP_SHOWWINDOW);
            if (picture != IntPtr.Zero) Native.PlacePicture(picture, inside, part);   // drawn by Windows from here on
            Open = true;
            Invalidate();
        }

        public void Away()
        {
            Native.StopPicture(picture);
            picture = source = IntPtr.Zero;
            if (Open) Native.ShowWindow(Handle, Native.SW_HIDE);
            Open = false;
        }

        Font Face(int size, FontStyle style) { return new Font("Segoe UI", S(size), style, GraphicsUnit.Pixel); }

        protected override void OnPaint(PaintEventArgs e)
        {
            const TextFormatFlags flags = TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.VerticalCenter;
            Graphics g = e.Graphics;
            using (var pen = new Pen(Edge)) g.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
            int pad = S(8), wide = Width - 2 * pad;
            using (Font bold = Face(12, FontStyle.Bold)) TextRenderer.DrawText(g, name, bold, new Rectangle(pad, pad - S(2), wide, S(18)), Strip.Text1, flags);
            using (Font plain = Face(11, FontStyle.Regular))
            {
                TextRenderer.DrawText(g, state, plain, new Rectangle(pad, pad + S(16), wide, S(16)), Quiet, flags);
                foreach (Note n in notes) TextRenderer.DrawText(g, n.Text, plain, n.Bounds, n.Quiet ? Quiet : Strip.Text1, Wrapped);
                if (graph != null) CardArt.DrawGraph(g, graph, plot, plain, scale);
                art.Draw(g);
                if (choice != "")
                {
                    var last = new Rectangle(pad, Height - S(22), wide, S(16));
                    TextRenderer.DrawText(g, others, plain, last, Quiet, flags | TextFormatFlags.Right);
                    last.Width -= TextRenderer.MeasureText(others, plain).Width;
                    TextRenderer.DrawText(g, choice, plain, last, Line, flags);
                }
            }
            if (text == null) return;
            using (var b = new SolidBrush(Paper)) g.FillRectangle(b, inside);
            using (var f = new Font("Consolas", S(11), GraphicsUnit.Pixel))
                for (int n = 0; n < text.Length && n < Lines; n++)
                    TextRenderer.DrawText(g, text[n], f, new Rectangle(inside.Left + S(4), inside.Top + S(4) + n * S(13), inside.Width - S(8), S(13)), Strip.Text1,
                        TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
        }

        // ---- the text in a terminal ----

        // Read by a second, short-lived copy of the dock. Reading means joining that console
        // for a moment, and whatever has joined one is ended when it closes or gets a Ctrl+C.
        public static string[] ReadTerminal(uint[] shells, string title)
        {
            var start = new ProcessStartInfo(Application.ExecutablePath, "--read " + string.Join(" ", shells))
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, StandardOutputEncoding = Encoding.UTF8
            };
            using (Process p = Process.Start(start))
            {
                Task<string> all = p.StandardOutput.ReadToEndAsync();
                if (!all.Wait(3000)) { p.Kill(); return null; }
                List<string[]> tabs = all.Result.Split('\f').Where(t => t.Length > 0).Select(t => t.Split('\n')).ToList();
                // With several tabs, the window has the title of the one in front.
                string[] tab = tabs.FirstOrDefault(t => t[0] == title) ?? tabs.FirstOrDefault();
                return tab == null ? null : LastLines(tab.Skip(1), Lines);
            }
        }

        public static string[] LastLines(IEnumerable<string> lines, int most)
        {
            List<string> all = lines.Reverse().SkipWhile(l => l.Trim().Length == 0).Take(most).Reverse().ToList();
            return all.ToArray();
        }

        // What that second copy does: prints the title and the text of each console.
        public static void PrintTerminals(IEnumerable<string> shells)
        {
            using (Stream to = Console.OpenStandardOutput())   // before joining a console, which would take its place
                foreach (string shell in shells)
                {
                    List<string> lines = Native.ReadConsole(uint.Parse(shell));
                    if (lines == null) continue;
                    byte[] b = Encoding.UTF8.GetBytes(string.Join("\n", lines) + "\f");
                    to.Write(b, 0, b.Length);
                }
        }
    }
}
