using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace WindowDock
{
    // Appears beside the button under the mouse: the app's name, what it is doing, and
    // a live picture of its window or the text that is now in a terminal.
    class Preview : Form
    {
        const int Lines = 18;
        static readonly Color Back = Color.FromArgb(40, 43, 49), Edge = Color.FromArgb(90, 96, 108), Paper = Color.FromArgb(18, 19, 22),
            Text1 = Color.FromArgb(230, 232, 236), Text2 = Color.FromArgb(170, 175, 184);

        IntPtr picture, source;   // and the window it is of
        Rectangle inside;         // where the picture or the text goes
        string name = "", state = "";
        string[] text;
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
        public void Display(string title, string doing, IntPtr of, string[] words, Rectangle button, Rectangle bar, Rectangle screen, float zoom)
        {
            scale = zoom;
            name = title;
            state = doing;
            text = words;
            if (words != null) of = IntPtr.Zero;
            if (of != source)
            {
                Native.StopPicture(picture);
                picture = of == IntPtr.Zero ? IntPtr.Zero : Native.StartPicture(Handle, of);
                source = of;
            }
            Size size = Native.PictureSize(picture);

            int pad = S(8), head = S(38);
            Size area = Size.Empty;
            if (words != null) area = new Size(S(560), S(13) * Lines + pad);
            else if (size.Width > 0 && size.Height > 0)
            {
                double fit = Math.Min(1, Math.Min(S(380) / (double)size.Width, S(280) / (double)size.Height));
                area = new Size(Math.Max(1, (int)(size.Width * fit)), Math.Max(1, (int)(size.Height * fit)));
            }
            int width = area.Width;
            using (Font bold = Face(12, FontStyle.Bold))
            using (Font plain = Face(11, FontStyle.Regular))
                width = Math.Max(width, Math.Min(S(380), Math.Max(TextRenderer.MeasureText(name, bold).Width, TextRenderer.MeasureText(state, plain).Width)));
            var box = new Size(width + 2 * pad, head + area.Height + 2 * pad);
            inside = new Rectangle((box.Width - area.Width) / 2, pad + head, area.Width, area.Height);

            bool top = bar.Width > bar.Height;
            int x = top ? button.Left + (button.Width - box.Width) / 2 : bar.Left > screen.Left + screen.Width / 2 ? bar.Left - box.Width - S(6) : bar.Right + S(6);
            int y = top ? bar.Bottom + S(6) : button.Top + (button.Height - box.Height) / 2;
            x = Math.Max(screen.Left + S(4), Math.Min(x, screen.Right - box.Width - S(4)));
            y = Math.Max(screen.Top + S(4), Math.Min(y, screen.Bottom - box.Height - S(4)));
            Native.SetWindowPos(Handle, Native.TOPMOST, x, y, box.Width, box.Height, Native.SWP_NOACTIVATE | Native.SWP_SHOWWINDOW);
            if (picture != IntPtr.Zero) Native.PlacePicture(picture, inside);   // drawn by Windows from here on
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
            using (Font bold = Face(12, FontStyle.Bold)) TextRenderer.DrawText(g, name, bold, new Rectangle(pad, pad - S(2), wide, S(18)), Text1, flags);
            using (Font plain = Face(11, FontStyle.Regular)) TextRenderer.DrawText(g, state, plain, new Rectangle(pad, pad + S(16), wide, S(16)), Text2, flags);
            if (text == null) return;
            using (var b = new SolidBrush(Paper)) g.FillRectangle(b, inside);
            using (var f = new Font("Consolas", S(11), GraphicsUnit.Pixel))
                for (int n = 0; n < text.Length && n < Lines; n++)
                    TextRenderer.DrawText(g, text[n], f, new Rectangle(inside.Left + S(4), inside.Top + S(4) + n * S(13), inside.Width - S(8), S(13)), Text1,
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
