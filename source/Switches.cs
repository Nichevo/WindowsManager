using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Web.Script.Serialization;

namespace WindowDock
{
    // Something outside the dock that is on or off, as its own file tells, and the commands that change it.
    public class Switch
    {
        public string Name = "", Title = "";          // on the bar, and in full
        public string File = "", OffWhen = "";        // it is off while this file has this text in it
        public string Program = "", TurnOn = "", TurnOff = "", More = "", MoreWith = "";   // More is another entry for its menu
        public bool Admin;
        public string OnText = "On", OffText = "Off";

        [ScriptIgnore] public bool? On;               // null while the file can't be read
        [ScriptIgnore] public DateTime Since;
        DateTime read;

        // True if it changed.
        public bool Look()
        {
            bool? before = On;
            try
            {
                DateTime written = System.IO.File.GetLastWriteTimeUtc(File);   // the year 1601 for one that isn't there
                if (On != null && written == read) return false;
                string text;
                using (var from = new StreamReader(new FileStream(File, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))) text = from.ReadToEnd();
                On = text.Length == 0 ? (bool?)null : text.IndexOf(OffWhen, StringComparison.OrdinalIgnoreCase) < 0;
                read = Since = written;
            }
            catch (IOException) { On = null; }
            catch (UnauthorizedAccessException) { On = null; }
            return On != before;
        }

        public string State
        {
            get { return On == null ? "Can't tell" : On.Value ? OnText : OffText + " since " + When(Since.ToLocalTime(), DateTime.Now); }
        }

        static string When(DateTime t, DateTime now) { return t.ToShortTimeString() + (t.Date == now.Date ? "" : " on " + t.ToString("d MMMM")); }

        // On a thread of its own, as Windows first asks the user whether it may. They may also say no.
        public void Run(string with, Action<string> trouble)
        {
            var start = new ProcessStartInfo(Program, with) { UseShellExecute = true, Verb = Admin ? "runas" : "" };
            var t = new Thread(delegate()
            {
                try { using (Process.Start(start)) { } }
                catch (Win32Exception e) { if (e.NativeErrorCode != 1223) trouble(Title + ": " + e.Message); }
                catch (InvalidOperationException e) { trouble(Title + ": " + e.Message); }
                catch (FileNotFoundException e) { trouble(Title + ": " + e.Message); }
            });
            t.SetApartmentState(ApartmentState.STA);
            t.IsBackground = true;
            t.Start();
        }

        public static List<Switch> Load(string path)
        {
            return Extras.Load<Switch>(path).Where(s => !string.IsNullOrEmpty(s.Name) && !string.IsNullOrEmpty(s.File) && !string.IsNullOrEmpty(s.OffWhen) && !string.IsNullOrEmpty(s.Program)).Take(3).ToList();
        }
    }

    // Another entry for the dock's menu: starts what an app gives as its "open", with something added.
    public class AppEntry
    {
        public string Text = "", App = "", With = "";   // App is the name of its file in the feeds folder
        public string From = "";                        // the first version that knows this
        public bool Numbers;                            // a click on one of its numbers on the bar does this too

        public static List<AppEntry> Load(string path)
        {
            return Extras.Load<AppEntry>(path).Where(a => !string.IsNullOrEmpty(a.Text) && !string.IsNullOrEmpty(a.App) && !string.IsNullOrEmpty(a.With)).Take(5).ToList();
        }

        public bool Fits(string exe)
        {
            if (!exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || !File.Exists(exe)) return false;
            Version least, has;
            if (!Version.TryParse(From, out least)) return true;
            FileVersionInfo v = FileVersionInfo.GetVersionInfo(exe);
            has = new Version(v.FileMajorPart, v.FileMinorPart, v.FileBuildPart, v.FilePrivatePart);
            return has >= least;
        }
    }

    // Lists that the user, or someone who sets up the dock for them, can put beside its settings.
    static class Extras
    {
        public static List<T> Load<T>(string path) where T : class
        {
            try
            {
                if (!File.Exists(path)) return new List<T>();
                return (new JavaScriptSerializer().Deserialize<List<T>>(File.ReadAllText(path)) ?? new List<T>()).Where(x => x != null).ToList();
            }
            catch (IOException e) { Faults.Note(e); }
            catch (UnauthorizedAccessException e) { Faults.Note(e); }
            catch (ArgumentException e) { Faults.Note(e); }
            catch (InvalidOperationException e) { Faults.Note(e); }
            return new List<T>();
        }
    }
}
