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

        // the first time, this starts with what the history still has
        public static void Load()
        {
            lock (gate)
            {
                if (plays != null) return;
                plays = new List<HistoryEntry>(); keys = new HashSet<string>();
                try
                {
                    if (File.Exists(FilePath))
                    {
                        foreach (var line in File.ReadAllLines(FilePath, Encoding.UTF8))
                        {
                            var f = line.Split('\t');
                            long ts; int dur;
                            if (f.Length < 5 || !long.TryParse(f[0], out ts)) continue;
                            int.TryParse(f[4], out dur);
                            var e = new HistoryEntry { Timestamp = ts, Status = "sent", Artist = f[1], Track = f[2], Album = f[3], Duration = dur };
                            if (keys.Add(e.Key)) plays.Add(e);
                        }
                        return;
                    }
                    foreach (var e in History.Recent(int.MaxValue).Where(x => x.Status == "sent").OrderBy(x => x.Timestamp))
                        if (keys.Add(e.Key)) plays.Add(e);
                    File.WriteAllLines(FilePath, plays.Select(Line).ToArray(), new UTF8Encoding(false));
                }
                catch (Exception ex) { Log.Write("Saved plays: load failed: " + ex.Message); }
            }
        }

        public static void Add(HistoryEntry e)
        {
            lock (gate)
            {
                Load();
                if (!keys.Add(e.Key)) return;
                plays.Add(e);
                try { File.AppendAllText(FilePath, Line(e) + "\r\n", new UTF8Encoding(false)); }
                catch (Exception ex) { Log.Write("Saved plays: save failed: " + ex.Message); }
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
