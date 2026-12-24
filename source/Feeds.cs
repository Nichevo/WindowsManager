using System;
using System.Collections.Generic;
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
        public string Level { get; set; }    // ok, warn or bad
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
            f.Open = Regex.IsMatch(f.Open ?? "", @"^[A-Za-z]:[\\/][^""<>|]*\.(exe|lnk)$", RegexOptions.IgnoreCase) ? f.Open : "";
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

        static string Folder(string s) { return (s ?? "").Trim().Replace('/', '\\').TrimEnd('\\'); }
    }

    // Reads those files. Each app keeps its own up to date, all in one folder.
    public class Feeds
    {
        static readonly TimeSpan Late = TimeSpan.FromSeconds(30), Gone = TimeSpan.FromMinutes(5);
        readonly string folder;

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
