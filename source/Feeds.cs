using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace WindowDock
{
    // A number that another app wants on the bar.
    public class Figure
    {
        public string Label { get; set; }    // a few letters, which also tell it from the app's other numbers
        public string Name { get; set; }
        public string Value { get; set; }
        public string Level { get; set; }    // ok, warn or bad, or up or down for prices
        public string Detail { get; set; }
        public View.Curve Graph { get; set; }   // its past, from an app that keeps that itself
        public string Picture { get; set; }     // a png beside the app's file, shown instead of the graph
    }

    public class AppAlert
    {
        public string Id { get; set; }       // stays the same for as long as the alert lasts
        public string Title { get; set; }
        public string Detail { get; set; }
    }

    // Something the user still has to do, from an app that keeps such a list.
    public class ToDo
    {
        public string Id { get; set; }
        public string Title { get; set; }
        public string Due { get; set; }      // "2026-03-04" or "2026-03-04T15:00", in local time
        public bool Star { get; set; }
        public string Note { get; set; }

        [ScriptIgnore] public DateTime? At;   // when it is due
        [ScriptIgnore] public bool AllDay;    // on that day, at no time in particular

        public bool IsLate(DateTime now) { return At != null && (AllDay ? At < now.Date : At < now); }

        // When it is due, in as few words as possible.
        public string When(DateTime now)
        {
            if (At == null) return "";
            DateTime at = At.Value;
            int days = (at.Date - now.Date).Days;
            string time = AllDay ? "" : " " + at.ToShortTimeString(), date = at.ToString(at.Year == now.Year ? "d MMM" : "d MMM yyyy");
            return days == 0 ? "Today" + time
                : days == 1 ? "Tomorrow" + time
                : days == -1 ? "Yesterday"
                : days < 0 ? "Since " + (days > -7 ? at.ToString("dddd") : date)
                : days < 7 ? at.ToString("ddd") + time : date;
        }
    }

    // Something an app made to be shown when the user points at its button, instead of its whole
    // window. It has any of these: lines of text, a graph, a picture, and a part of the window.
    public class View
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public List<Row> Rows { get; set; }
        public Curve Graph { get; set; }
        public string Picture { get; set; }   // a png beside the app's file
        public double[] Part { get; set; }    // left, top, width and height, as shares of the inside of the window
        [ScriptIgnore] public bool IsTasks;   // made by the dock from the app's tasks

        // That part, for a window that is this big inside.
        public Rectangle Cut(Size all) { return Part == null ? Rectangle.Empty : new Rectangle((int)(all.Width * Part[0]), (int)(all.Height * Part[1]), (int)(all.Width * Part[2]), (int)(all.Height * Part[3])); }

        public class Row
        {
            public string Label { get; set; }
            public string Value { get; set; }
            public string Level { get; set; }
            public double? Share { get; set; }   // 0 to 1, drawn as a bar
            public List<double?> Values { get; set; }   // drawn as a small line before the value, oldest first
        }

        public class Curve
        {
            public List<double?> Values { get; set; }   // oldest first, with nothing for a gap
            public string From { get; set; }            // what to write under each end
            public string To { get; set; }

            // As if there was one value a second.
            public Graph Draw()
            {
                var start = new DateTime(2000, 1, 1);
                List<Reading> all = Values.Select((v, n) => new { v, n }).Where(x => x.v != null).Select(x => new Reading(start.AddSeconds(x.n), x.v.Value)).ToList();
                double least = all.Min(r => r.Value), most = all.Max(r => r.Value), span = most - least;
                var g = new Graph { From = start, To = start.AddSeconds(Values.Count - 1), Range = From, Extremes = To };
                // As many decimals as it takes to tell the two apart: 5,984 to 6,067, but 0.501 to 0.513.
                int places = span > 0 ? Math.Max(Math.Max(Math.Abs(least), Math.Abs(most)) < 100 ? 1 : 0, Math.Min(5, 1 - (int)Math.Floor(Math.Log10(span)))) : 2;
                string form = "#,0." + new string('#', places);
                g.Middle = Math.Round(least, places).ToString(form) + " to " + Math.Round(most, places).ToString(form);
                // Changes that are small next to the values themselves would hardly show above zero.
                bool small = least > 0 && span < most / 2 || most < 0 && span < -least / 2;
                g.Low = small ? least - span / 8 : Math.Min(0, least);
                g.High = small ? most + span / 8 : Math.Max(0, most);
                if (g.High <= g.Low) { g.Low -= small ? Math.Abs(least) / 10 : 0; g.High += small ? Math.Abs(least) / 10 : 1; }
                foreach (Reading r in all)
                    if (g.Lines.Count > 0 && r.At - g.Lines[g.Lines.Count - 1].Last().At <= TimeSpan.FromSeconds(1)) g.Lines[g.Lines.Count - 1] = g.Lines[g.Lines.Count - 1].Concat(new[] { r }).ToArray();
                    else g.Lines.Add(new[] { r });
                return g;
            }
        }
    }

    // What one app shares with the dock. The properties are what its file holds.
    public class Feed
    {
        public string App { get; set; }
        public uint Pid { get; set; }          // the process its windows belong to
        public string Profile { get; set; }    // or the --user-data-dir of an app that is a browser window
        public string Title { get; set; }      // of the window that is meant, when there are more in that folder
        public string Open { get; set; }       // a program or shortcut that brings up its window
        public List<Figure> Numbers { get; set; }
        public List<AppAlert> Alerts { get; set; }
        public List<ToDo> Tasks { get; set; }  // null for an app that has nothing to do with tasks
        public int More { get; set; }          // how many other tasks it has
        public string OpenTask { get; set; }   // what "open" is started with to show a task, or to tick it off, with {id} in it
        public string DoneTask { get; set; }
        public List<View> Views { get; set; }

        [ScriptIgnore] public string Key;      // the name of its file
        [ScriptIgnore] public DateTime Written;
        [ScriptIgnore] public bool Late;       // not updated for a while, so the numbers may be wrong
        [ScriptIgnore] public Item Button;     // where it is on the bar, if it is
        [ScriptIgnore] public List<AppAlert> Unseen = new List<AppAlert>();

        // A browser app's window in the dock is the app itself. Other apps can have a small
        // window in the dock and a bigger one, with more to see, that they open themselves.
        [ScriptIgnore] public bool OpensItself { get { return Open != "" && Profile == ""; } }

        // Its button is that of such a small window, which has nothing to do with the alerts.
        // So the button only shows and hides it, and the app's name on the bar gets a red dot to click.
        [ScriptIgnore] public bool IsApart { get { return OpensItself && Button != null && Button.IsPopup; } }
        [ScriptIgnore] public bool NeedsName { get { return Unseen.Count > 0 && (Button == null || IsApart); } }

        public bool IsFrom(Item i)
        {
            return Profile != "" ? Meant(i.Profile, i.Title) : Pid != 0 && i.Pid == Pid;
        }

        // Whether this is the app's window, for one that is a browser window.
        public bool Meant(string profile, string title)
        {
            return Profile != "" && string.Equals(Folder(profile), Profile, StringComparison.OrdinalIgnoreCase) && (Title == "" || Matching.SamePage(title, Title));
        }

        // The files are written by other programs, so anything in them can be missing or far too long.
        public static Feed Parse(string json)
        {
            if (!json.TrimEnd().EndsWith("}")) throw new FormatException("cut off");
            Feed f = new JavaScriptSerializer().Deserialize<Feed>(json);
            f.App = Line(f.App, 40);
            f.Profile = Folder(f.Profile);
            f.Title = Line(f.Title, 120);
            f.Open = Plain(f.Open);
            if (!Regex.IsMatch(f.Open, @"^[A-Za-z]:[\\/][^""<>|]*\.(exe|lnk)$", RegexOptions.IgnoreCase)) f.Open = "";
            f.Numbers = (f.Numbers ?? new List<Figure>()).Where(n => n != null).ToList();
            foreach (Figure n in f.Numbers)
            {
                n.Label = Line(n.Label, 6);
                n.Name = Line(n.Name, 60);
                if (n.Name == "") n.Name = n.Label;
                n.Value = Line(n.Value, 16);
                n.Level = Line(n.Level, 8).ToLowerInvariant();
                n.Detail = Text(n.Detail);
                n.Graph = Trim(n.Graph);
                n.Picture = Png(n.Picture);
            }
            f.Numbers = f.Numbers.Where(n => n.Label != "" && n.Value != "").GroupBy(n => n.Label).Select(g => g.First()).Take(12).ToList();
            f.Alerts = (f.Alerts ?? new List<AppAlert>()).Where(a => a != null).Take(20).ToList();
            foreach (AppAlert a in f.Alerts)
            {
                a.Title = Line(a.Title, 120);
                a.Detail = Text(a.Detail);
                a.Id = Line(a.Id, 100);
                if (a.Id == "") a.Id = Line(a.Title + " " + a.Detail, 100);
            }
            f.Alerts = f.Alerts.Where(a => a.Title != "").ToList();
            if (f.Tasks != null)
            {
                f.Tasks = f.Tasks.Where(t => t != null).Take(20).ToList();
                foreach (ToDo t in f.Tasks)
                {
                    t.Id = Line(t.Id, 100);
                    t.Title = Line(t.Title, 200);
                    t.Note = Line(t.Note, 100);
                    DateTime at;
                    if (DateTime.TryParse(t.Due, CultureInfo.InvariantCulture, DateTimeStyles.None, out at)) t.At = at;
                    t.AllDay = (t.Due ?? "").Trim().Length <= 10;
                }
                f.Tasks = f.Tasks.Where(t => t.Title != "").ToList();
            }
            f.Views = (f.Views ?? new List<View>()).Where(v => v != null).ToList();
            foreach (View v in f.Views) Trim(v);
            f.Views = f.Views.Where(v => v.Id != "").GroupBy(v => v.Id).Select(g => g.First()).Take(8).ToList();
            f.More = Math.Max(0, f.More);
            f.OpenTask = Link(f.OpenTask);
            f.DoneTask = Link(f.DoneTask);
            return f;
        }

        // Its tasks as a view, the first one, so that they show when the user points at its button.
        public void ListTasks(DateTime now)
        {
            View v = Views.FirstOrDefault(x => x.IsTasks);
            if (v == null)
            {
                Views.RemoveAll(x => x.Id == "tasks");
                Views.Insert(0, v = new View { Id = "tasks", Name = "Tasks", Picture = "", IsTasks = true });
            }
            List<ToDo> some = Tasks.Take(12).ToList();
            v.Rows = some.Select(t => new View.Row { Label = (t.Star ? "\u2605 " : "") + t.Title, Value = t.When(now), Level = t.IsLate(now) ? "bad" : "" }).ToList();
            int more = More + Tasks.Count - some.Count;
            if (some.Count == 0) v.Rows.Add(new View.Row { Label = more > 0 ? "Nothing pressing" : "Nothing left to do", Value = "", Level = "" });
            if (more > 0) v.Rows.Add(new View.Row { Label = more + " more in " + App, Value = "", Level = "quiet" });
        }

        // The name of a picture beside the file, and nothing that leads elsewhere.
        static string Png(string s) { return Regex.IsMatch(s ?? "", @"^[^\\/:*?""<>|]+\.png$", RegexOptions.IgnoreCase) ? s : ""; }

        static void Trim(View v)
        {
            v.Id = Line(v.Id, 60);
            v.Name = Line(v.Name, 40);
            if (v.Name == "") v.Name = v.Id;
            v.Rows = (v.Rows ?? new List<View.Row>()).Where(r => r != null).Take(14).ToList();
            foreach (View.Row r in v.Rows)
            {
                r.Label = Line(r.Label, 80);
                r.Value = Line(r.Value, 30);
                r.Level = Line(r.Level, 8).ToLowerInvariant();
                r.Values = Usable(r.Values);
                if (r.Share != null) r.Share = r.Share > 0 ? Math.Min(1, r.Share.Value) : 0;
            }
            v.Graph = Trim(v.Graph);
            v.Picture = Png(v.Picture);
            if (v.Part == null) return;
            double[] p = v.Part.Select(x => x > 0 ? Math.Min(1, x) : 0).ToArray();
            if (p.Length == 4) { p[2] = Math.Min(p[2], 1 - p[0]); p[3] = Math.Min(p[3], 1 - p[1]); }
            v.Part = p.Length == 4 && p[2] >= 0.01 && p[3] >= 0.01 ? p : null;
        }

        // Null when there is nothing to draw, as below.
        static View.Curve Trim(View.Curve c)
        {
            if (c == null || (c.Values = Usable(c.Values)) == null) return null;
            c.From = Line(c.From, 20);
            c.To = Line(c.To, 20);
            return c;
        }

        static List<double?> Usable(List<double?> all)
        {
            if (all == null) return null;
            all = all.Skip(all.Count - 200).Select(x => x > -1e15 && x < 1e15 ? x : null).ToList();
            return all.Count(x => x != null) < 2 ? null : all;
        }

        // Something like taskapp://open?id={id}. Anything else could mean more to a program than meant.
        static string Link(string s) { return Regex.IsMatch(s ?? "", @"^[a-z][a-z0-9+.-]*:[^\s""\\]*\{id\}[^\s""\\]*$", RegexOptions.IgnoreCase) ? s : ""; }

        // What to start the app with to show a task, or to tick it off.
        public string LinkTo(ToDo t, bool done) { return (done ? DoneTask : OpenTask).Replace("{id}", Uri.EscapeDataString(t.Id)); }

        static string Line(string s, int most)
        {
            s = Regex.Replace(s ?? "", @"[\s\p{C}]+", " ").Trim();
            return s.Length <= most ? s : s.Substring(0, most - 1).TrimEnd() + "\u2026";
        }

        static string Text(string s)
        {
            return string.Join("\n", (s ?? "").Split('\n').Select(l => Line(l, 300)).Where(l => l != "").Take(12));
        }

        // Some programs write C:\folder as \\?\C:\folder, which means the same.
        static string Plain(string path) { return Regex.Replace((path ?? "").Trim(), @"^\\\\\?\\(?=[A-Za-z]:)", ""); }

        static string Folder(string s) { return Plain(s).Replace('/', '\\').TrimEnd('\\'); }
    }

    // What a number was at some moment.
    public class Reading
    {
        public readonly DateTime At;
        public readonly string Text, Unit;
        public readonly double Value;   // NaN when the app sent words
        public bool Rough;              // stands for a few minutes, see Feeds.Thin

        public Reading(DateTime at, string text)
        {
            At = at;
            Text = text;
            Value = Amount(text, out Unit);
        }

        public Reading(DateTime at, double value) { At = at; Value = value; Text = Unit = ""; }

        // "1.1 MB/s" is 1153434 "B/s", so that KB and MB go together. A time or a version is no amount.
        public static double Amount(string text, out string unit)
        {
            Match m = Regex.Match(text, @"^([-+\u2212]?)(\d{1,3}(?:,\d{3})+(?:\.\d+)?|\d+(?:[.,]\d+)?)\s*(?:([kKMGT])i?(?=B|b|Hz|W|$))?(?![\d.,:/])(.*)$");
            unit = m.Groups[4].Value;
            if (!m.Success) return double.NaN;
            string n = m.Groups[2].Value;
            n = Regex.IsMatch(n, @"^\d{1,3}(,\d{3})+") ? n.Replace(",", "") : n.Replace(',', '.');
            double v = double.Parse(n, CultureInfo.InvariantCulture) * Math.Pow(unit.StartsWith("B") ? 1024 : 1000, " KMGT".IndexOf(m.Groups[3].Success ? char.ToUpper(m.Groups[3].Value[0]) : ' '));
            return m.Groups[1].Value == "" || m.Groups[1].Value == "+" ? v : -v;
        }
    }

    // A number over time: which part of its past to draw, and between which values.
    public class Graph
    {
        public List<Reading[]> Lines = new List<Reading[]>();   // broken where nothing came in
        public DateTime From, To;
        public double Low, High;
        public string Range, Extremes, Middle = "";

        // Null when there is nothing to draw yet.
        public static Graph Of(IList<Reading> past, DateTime now, TimeSpan late, int hours = 1)
        {
            past = past.Where(r => now - r.At <= TimeSpan.FromHours(hours)).ToList();
            Reading last = past.LastOrDefault(r => !double.IsNaN(r.Value));
            if (last == null) return null;
            var g = new Graph();
            var line = new List<Reading>();
            Action end = delegate { if (line.Count > 0) g.Lines.Add(line.ToArray()); line.Clear(); };
            foreach (Reading r in past)
            {
                bool shown = !double.IsNaN(r.Value) && r.Unit == last.Unit;
                if (!shown || line.Count > 0 && r.At - line[line.Count - 1].At > (r.Rough || line[line.Count - 1].Rough ? Feeds.RoughGap : late)) end();
                if (shown) line.Add(r);
            }
            end();
            List<Reading> all = g.Lines.SelectMany(l => l).ToList();
            if (all.Count < 3) return null;
            g.From = all[0].At;
            g.To = now - past[past.Count - 1].At > late ? now : past[past.Count - 1].At;   // an app that has stopped leaves a gap

            Reading least = all.OrderBy(r => r.Value).First(), most = all.OrderByDescending(r => r.Value).First();
            bool change = all.Any(r => "+-\u2212".IndexOf(r.Text[0]) >= 0);   // "+1.2%" is no share of a whole
            if (last.Unit == "%" && !change && most.Value <= 100) g.High = 100;
            else if (last.Unit.StartsWith("\u00b0"))   // a temperature never gets near zero
            {
                g.Low = Math.Floor(least.Value / 10) * 10;
                g.High = Math.Max(Math.Ceiling(most.Value / 10) * 10, g.Low + 20);
            }
            else
            {
                g.Low = Math.Min(0, least.Value);
                g.High = Math.Max(0, most.Value);
                if (g.High == g.Low) g.High++;
            }
            double seconds = (g.To - g.From).TotalSeconds, minutes = Math.Round(seconds / 60);
            g.Range = seconds < 90 ? "Last " + (int)seconds + " seconds" : minutes < 60 ? "Last " + minutes + " minutes" : hours == 1 ? "Last hour"
                : minutes > hours * 60 - 10 ? "Last " + hours + " hours" : "Since " + g.From.ToLocalTime().ToShortTimeString();
            g.Extremes = least.Text == most.Text ? "always " + most.Text : "lowest " + least.Text + ", highest " + most.Text;
            return g;
        }
    }

    // Reads those files. Each app keeps its own up to date, all in one folder.
    public class Feeds
    {
        static readonly TimeSpan Late = TimeSpan.FromSeconds(30), Gone = TimeSpan.FromMinutes(5), Kept = TimeSpan.FromHours(24), TasksKept = TimeSpan.FromDays(7);
        static readonly TimeSpan Fine = TimeSpan.FromHours(1), Step = TimeSpan.FromMinutes(2);
        public static readonly TimeSpan RoughGap = TimeSpan.FromMinutes(5);   // two such readings can be almost two steps apart
        public readonly string Folder;
        readonly Dictionary<string, List<Reading>> past = new Dictionary<string, List<Reading>>();   // by "app/label"
        DateTime nextThin;
        readonly Dictionary<string, DateTime> leftBehind = new Dictionary<string, DateTime>();   // old files without tasks, and when they were written

        public List<Feed> All = new List<Feed>();              // by name
        public List<string> Unreadable = new List<string>();   // files that make no sense

        public Feeds(string folder)
        {
            Folder = folder;
            try { Directory.CreateDirectory(folder); }
            catch (Exception) { }   // then no app can send anything, but the rest of the dock works
        }

        // True when there is something new.
        public bool Read(DateTime now)
        {
            bool changed = false;
            var next = new List<Feed>();
            var bad = new List<string>();
            foreach (FileInfo file in Files())
            {
                string key = Path.GetFileNameWithoutExtension(file.Name).ToLowerInvariant();
                DateTime written = file.LastWriteTimeUtc;
                bool gone = now - written > Gone;   // the app stopped without removing its file
                DateTime known;
                if (now - written > TasksKept || gone && leftBehind.TryGetValue(key, out known) && known == written) continue;
                Feed f = All.FirstOrDefault(x => x.Key == key);
                if (f == null || f.Written != written)
                    try
                    {
                        f = Feed.Parse(ReadText(file.FullName));
                        f.Key = key;
                        f.Written = written;
                        if (f.App == "") f.App = key;
                        foreach (View v in f.Views.Where(v => !v.Picture.StartsWith(key, StringComparison.OrdinalIgnoreCase))) v.Picture = "";   // another app's
                        foreach (Figure n in f.Numbers.Where(n => !n.Picture.StartsWith(key, StringComparison.OrdinalIgnoreCase))) n.Picture = "";
                        Keep(f);
                        changed = true;
                    }
                    catch (IOException) { }   // it is just being replaced
                    catch (UnauthorizedAccessException) { }
                    catch (Exception) { bad.Add(file.Name); }
                if (f == null) continue;
                if (gone)
                {
                    // Its numbers and alerts mean nothing now, but the tasks still have to be done.
                    if (f.Tasks == null) { leftBehind[key] = written; continue; }
                    changed |= f.Pid != 0 || f.Numbers.Count + f.Alerts.Count + f.Views.Count > 0;
                    f.Pid = 0;
                    f.Numbers.Clear();
                    f.Alerts.Clear();
                    f.Views.Clear();
                }
                else if (f.Tasks != null) f.ListTasks(now.ToLocalTime());
                bool late = now - f.Written > Late;
                changed |= late != f.Late;
                f.Late = late;
                next.Add(f);
            }
            if (now > nextThin)
            {
                nextThin = now + RoughGap;
                foreach (string k in past.Keys.ToList())
                {
                    List<Reading> old = Thin(past[k].Where(r => now - r.At > Fine));
                    foreach (Reading r in old) r.Rough = true;
                    old.AddRange(past[k].Where(r => now - r.At <= Fine));
                    if (old.Count > 0) past[k] = old; else past.Remove(k);   // nothing is left of one in words, once it is an hour old
                }
            }
            changed |= next.Count != All.Count;
            All = next.OrderBy(f => f.App, StringComparer.CurrentCultureIgnoreCase).ToList();
            Unreadable = bad;
            return changed;
        }

        // Remembers its numbers for a day.
        void Keep(Feed f)
        {
            foreach (Figure n in f.Numbers)
            {
                List<Reading> all;
                if (!past.TryGetValue(f.Key + "/" + n.Label, out all)) past[f.Key + "/" + n.Label] = all = new List<Reading>();
                all.RemoveAll(r => r.At >= f.Written || f.Written - r.At > Kept);
                all.Add(new Reading(f.Written, n.Value));
            }
            foreach (string old in past.Keys.Where(k => f.Written - past[k][past[k].Count - 1].At > Kept).ToList()) past.Remove(old);
        }

        // The lowest and the highest of every two minutes, which is all that a graph of many hours can show.
        static List<Reading> Thin(IEnumerable<Reading> all)
        {
            var some = new List<Reading>();
            foreach (var step in all.Where(r => !double.IsNaN(r.Value)).GroupBy(r => new { At = r.At.Ticks / Step.Ticks, r.Unit }))
            {
                Reading least = step.OrderBy(r => r.Value).First(), most = step.OrderByDescending(r => r.Value).First();
                some.AddRange(new[] { least, most }.Distinct().OrderBy(r => r.At));
            }
            return some;
        }

        // Takes along what the numbers have been when the dock starts again: the name of each, and
        // below it a line for every reading, with its time in seconds.
        public void SavePast(string path)
        {
            var lines = new List<string>();
            foreach (var p in past)
            {
                lines.Add("=" + p.Key);
                lines.AddRange(Thin(p.Value).Select(r => (long)(r.At - Epoch).TotalSeconds + " " + r.Text));
            }
            try
            {
                File.WriteAllLines(path + ".tmp", lines);
                File.Copy(path + ".tmp", path, true);
                File.Delete(path + ".tmp");
            }
            catch (IOException) { }   // it is only for the graphs
            catch (UnauthorizedAccessException) { }
        }

        public void LoadPast(string path, DateTime now)
        {
            string[] lines;
            try { lines = File.ReadAllLines(path); }
            catch (Exception) { return; }
            List<Reading> all = null;
            foreach (string l in lines)
            {
                if (l.StartsWith("=")) { past[l.Substring(1)] = all = new List<Reading>(); continue; }
                string[] p = l.Split(new[] { ' ' }, 2);
                long at;
                if (all == null || p.Length < 2 || !long.TryParse(p[0], out at) || Math.Abs(at) > 1e11) continue;
                var r = new Reading(Epoch.AddSeconds(at), p[1]) { Rough = true };
                if (r.At <= now && now - r.At <= Kept && !double.IsNaN(r.Value)) all.Add(r);
            }
            foreach (string k in past.Keys.Where(k => past[k].Count == 0).ToList()) past.Remove(k);
        }

        static readonly DateTime Epoch = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        // The picture that an app sent to show with a number, or nothing.
        public View PictureOf(string app, string label)
        {
            Figure n = All.Where(f => f.Key == app).SelectMany(f => f.Numbers).FirstOrDefault(x => x.Label == label);
            return n == null || string.IsNullOrEmpty(n.Picture) || !File.Exists(Path.Combine(Folder, n.Picture)) ? null : new View { Id = "", Name = "", Rows = new List<View.Row>(), Picture = n.Picture };
        }

        // What the app says itself, or else what the dock has seen in the last hours.
        public Graph GraphOf(string app, string label, DateTime now, int hours = 1)
        {
            Figure n = All.Where(f => f.Key == app).SelectMany(f => f.Numbers).FirstOrDefault(x => x.Label == label);
            if (n != null && n.Graph != null) return n.Graph.Draw();
            List<Reading> all;
            return past.TryGetValue(app + "/" + label, out all) ? Graph.Of(all, now, Late, hours) : null;
        }

        FileInfo[] Files()
        {
            try { return new DirectoryInfo(Folder).GetFiles("*.json"); }
            catch (Exception) { return new FileInfo[0]; }
        }

        // Without getting in the way of the app that replaces the file.
        static string ReadText(string path)
        {
            using (var from = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var text = new StreamReader(from, Encoding.UTF8))
            {
                if (from.Length > 100000) throw new FormatException("too long");
                return text.ReadToEnd();
            }
        }
    }
}
