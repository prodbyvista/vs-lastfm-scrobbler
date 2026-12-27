// Every play this app scrobbled, kept on this PC (Data\plays.txt), and what to do without Last.fm Pro.
// Since 1 Dec 2026 Last.fm answers lookups only when the API key's owner has Last.fm Pro. Scrobbling,
// "now playing" and logging in are still free, so stats and milestones count these plays instead.
// C# 5 (built-in Windows compiler).

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace ITunesScrobbler
{
    // Asked once, shortly after the app starts. Without Pro nothing that needs it is tried again until the next start
    // (or a new API key).
    static class LastFmPro
    {
        public const int Code = 33;   // Last.fm's "Pro Required"
        static volatile bool needed;

        public static bool Needed { get { return needed; } }

        public static bool Free(string method)
        {
            return method.StartsWith("auth.", StringComparison.Ordinal) || method == "track.scrobble" || method == "track.updateNowPlaying";
        }

        // One cheap lookup. If Last.fm can't be reached, the first lookup that gets through decides instead.
        public static void CheckOnce(Settings st)
        {
            if (!st.IsConfigured || st.UserName == "") return;
            System.Threading.ThreadPool.QueueUserWorkItem(_ => { try { new LastFm(st.ApiKey, st.ApiSecret).GetPlayCount(st.UserName); } catch { } });
        }

        public static void Refused()
        {
            needed = true;
            Diag.Once("lastfm-pro", "No Last.fm Pro for this API key: lookups are off until the next start. Scrobbling works as always; stats and milestones count the plays from this PC.");
        }

        public static void NewKey() { needed = false; }
    }

    static class LocalPlays
    {
        static readonly object gate = new object();
        static List<HistoryEntry> plays;      // in the order they were added
        static HashSet<string> keys;

        static string FilePath { get { return Path.Combine(Settings.Dir, "plays.txt"); } }
        static string Clean(string s) { return (s ?? "").Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' '); }

        static string Line(HistoryEntry e)
        {
            return e.Timestamp + "\t" + Clean(e.Artist) + "\t" + Clean(e.Track) + "\t" + Clean(e.Album) + "\t" + e.Duration;
        }

        static bool cutOff;   // the last line has no end (the PC went off while writing): start a new one
        static bool loaded;
        public static bool Loaded { get { lock (gate) { Load(); return loaded; } } }

        // The first time, this starts with what the history still has. When the file can't be read right now, the
        // next call tries again.
        public static void Load()
        {
            lock (gate)
            {
                if (loaded) return;
                plays = new List<HistoryEntry>(); keys = new HashSet<string>();
                try
                {
                    var lines = SafeFile.Read(FilePath);
                    if (lines != null)
                    {
                        foreach (var line in lines)
                        {
                            var f = line.Split('\t');
                            long ts; int dur;
                            if (f.Length < 5 || !long.TryParse(f[0], out ts) || !SafeFile.GoodTime(ts)) continue;
                            int.TryParse(f[4], out dur);
                            var e = new HistoryEntry { Timestamp = ts, Status = "sent", Artist = f[1], Track = f[2], Album = f[3], Duration = dur };
                            if (keys.Add(e.Key)) plays.Add(e);
                        }
                        using (var fs = new FileStream(FilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                            if (fs.Length > 0) { fs.Seek(-1, SeekOrigin.End); cutOff = fs.ReadByte() != '\n'; }
                    }
                    else
                    {
                        foreach (var e in History.Recent(int.MaxValue).Where(x => x.Status == "sent").OrderBy(x => x.Timestamp))
                            if (keys.Add(e.Key)) plays.Add(e);
                        SafeFile.Write(FilePath, plays.Select(Line).ToArray());
                    }
                    foreach (var e in unsaved) if (keys.Add(e.Key)) plays.Add(e);
                    loaded = true;
                }
                catch (Exception ex) { Diag.Once("plays-load", "Saved plays can't be read right now: " + ex.Message); }
            }
        }

        public static void Add(HistoryEntry e)
        {
            lock (gate)
            {
                Load();
                if (!keys.Add(e.Key)) return;
                plays.Add(e);
                unsaved.Add(e);
            }
            SaveWaiting();
        }

        static readonly List<HistoryEntry> unsaved = new List<HistoryEntry>();

        // Writes the plays that aren't in the file yet. When another program holds the file, they wait for the next try
        // (the app calls this every few seconds, and when it closes).
        public static void SaveWaiting()
        {
            lock (gate)
            {
                if (unsaved.Count == 0) return;
                try
                {
                    File.AppendAllText(FilePath, (cutOff ? "\r\n" : "") + string.Concat(unsaved.Select(e => Line(e) + "\r\n")), new UTF8Encoding(false));
                    cutOff = false;
                    unsaved.Clear();
                }
                catch (Exception ex) { Diag.Once("plays-save", "Saved plays can't be written right now, trying again: " + ex.Message); }
            }
        }

        public static List<HistoryEntry> All() { lock (gate) { Load(); return plays.ToList(); } }

        // when the saved plays begin (now, if there are none)
        public static DateTime Since { get { lock (gate) { Load(); return plays.Count == 0 ? DateTime.Now : plays.Min(p => p.Local); } } }

        // the same shape Last.fm gives, oldest first
        public static List<Scrobble> Between(long from, long to)
        {
            return All().Where(p => p.Timestamp >= from && p.Timestamp <= to).OrderBy(p => p.Timestamp).Select(p => new Scrobble
            {
                Artist = p.Artist, Track = p.Track, Album = p.Album, Uts = p.Timestamp,
                Image = Covers.SavedUrl(new Track { Artist = p.Artist, Name = p.Track, Album = p.Album })
            }).ToList();
        }
    }
}
