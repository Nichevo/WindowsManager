using System;
using System.Collections.Generic;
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
    }

    public class AppAlert
    {
        public string Id { get; set; }       // stays the same for as long as the alert lasts
        public string Title { get; set; }
        public string Detail { get; set; }
    }

    // What one app shares with the dock. The properties are what its file holds.
    public class Feed
    {
        public string App { get; set; }
        public uint Pid { get; set; }          // the process its windows belong to
        public string Profile { get; set; }    // or the --user-data-dir of an app that is a browser window
        public string Open { get; set; }       // a program or shortcut that brings up its window
        public List<Figure> Numbers { get; set; }
        public List<AppAlert> Alerts { get; set; }

        [ScriptIgnore] public string Key;      // the name of its file
        [ScriptIgnore] public DateTime Written;
        [ScriptIgnore] public bool Late;       // not updated for a while, so the numbers may be wrong
        [ScriptIgnore] public Item Button;     // where it is on the bar, if it is
        [ScriptIgnore] public List<AppAlert> Unseen = new List<AppAlert>();

        // A browser app's window in the dock is the app itself. Other apps can have a small
        // window in the dock and a bigger one, with more to see, that they open themselves.
        [ScriptIgnore] public bool OpensItself { get { return Open != "" && Profile == ""; } }

        public bool IsFrom(Item i)
        {
            return Profile != "" ? string.Equals(Folder(i.Profile), Profile, StringComparison.OrdinalIgnoreCase) : Pid != 0 && i.Pid == Pid;
        }

        // The files are written by other programs, so anything in them can be missing or far too long.
        public static Feed Parse(string json)
        {
            if (!json.TrimEnd().EndsWith("}")) throw new FormatException("cut off");
            Feed f = new JavaScriptSerializer().Deserialize<Feed>(json);
            f.App = Line(f.App, 40);
            f.Profile = Folder(f.Profile);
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
            return f;
        }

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

        public Reading(DateTime at, string text)
        {
            At = at;
            Text = text;
            Value = Amount(text, out Unit);
        }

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
        public string Range, Extremes;

        // Null when there is nothing to draw yet.
        public static Graph Of(IList<Reading> past, DateTime now, TimeSpan late)
        {
            Reading last = past.LastOrDefault(r => !double.IsNaN(r.Value));
            if (last == null) return null;
            var g = new Graph();
            var line = new List<Reading>();
            Action end = delegate { if (line.Count > 0) g.Lines.Add(line.ToArray()); line.Clear(); };
            foreach (Reading r in past)
            {
                bool shown = !double.IsNaN(r.Value) && r.Unit == last.Unit;
                if (!shown || line.Count > 0 && r.At - line[line.Count - 1].At > late) end();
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
            g.Range = seconds < 90 ? "Last " + (int)seconds + " seconds" : minutes < 60 ? "Last " + minutes + " minutes" : "Last hour";
            g.Extremes = least.Text == most.Text ? "always " + most.Text : "lowest " + least.Text + ", highest " + most.Text;
            return g;
        }
    }

    // Reads those files. Each app keeps its own up to date, all in one folder.
    public class Feeds
    {
        static readonly TimeSpan Late = TimeSpan.FromSeconds(30), Gone = TimeSpan.FromMinutes(5), Kept = TimeSpan.FromHours(1);
        readonly string folder;
        readonly Dictionary<string, List<Reading>> past = new Dictionary<string, List<Reading>>();   // by "app/label"

        public List<Feed> All = new List<Feed>();              // by name
        public List<string> Unreadable = new List<string>();   // files that make no sense

        public Feeds(string folder)
        {
            this.folder = folder;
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
                if (now - written > Gone) continue;   // the app stopped without removing its file
                Feed f = All.FirstOrDefault(x => x.Key == key);
                if (f == null || f.Written != written)
                    try
                    {
                        f = Feed.Parse(ReadText(file.FullName));
                        f.Key = key;
                        f.Written = written;
                        if (f.App == "") f.App = key;
                        Keep(f);
                        changed = true;
                    }
                    catch (IOException) { }   // it is just being replaced
                    catch (UnauthorizedAccessException) { }
                    catch (Exception) { bad.Add(file.Name); }
                if (f == null) continue;
                bool late = now - f.Written > Late;
                changed |= late != f.Late;
                f.Late = late;
                next.Add(f);
            }
            changed |= next.Count != All.Count;
            All = next.OrderBy(f => f.App, StringComparer.CurrentCultureIgnoreCase).ToList();
            Unreadable = bad;
            return changed;
        }

        // Remembers its numbers for an hour.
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

        public Graph GraphOf(string app, string label, DateTime now)
        {
            List<Reading> all;
            return past.TryGetValue(app + "/" + label, out all) ? Graph.Of(all, now, Late) : null;
        }

        FileInfo[] Files()
        {
            try { return new DirectoryInfo(folder).GetFiles("*.json"); }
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
