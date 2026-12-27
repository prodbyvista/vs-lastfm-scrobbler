// Small helpers that keep things safe: files that survive a crash or a lock, a clock nobody can set back,
// text Last.fm can always be sent, and errors in plain words. C# 5 (built-in Windows compiler).

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;

namespace ITunesScrobbler
{
    // Files are written next to the old one first and then swapped, so there's always a complete version on disk.
    static class SafeFile
    {
        static readonly Encoding Utf8 = new UTF8Encoding(false);

        // null = there is no such file. Throws when it exists but still can't be read after waitMs (antivirus, backup...):
        // the caller must not mistake that for an empty file.
        public static string[] Read(string path, int waitMs = 300)
        {
            var time = Stopwatch.StartNew();
            while (true)
            {
                try
                {
                    if (!File.Exists(path))
                    {
                        if (!File.Exists(path + ".tmp")) return null;
                        File.Move(path + ".tmp", path);   // the app was stopped in the middle of a swap
                    }
                    return File.ReadAllLines(path, Utf8);
                }
                catch (Exception)
                {
                    if (time.ElapsedMilliseconds >= waitMs) throw;
                    Thread.Sleep(50);
                }
            }
        }

        public static void Write(string path, IEnumerable<string> lines)
        {
            string tmp = path + ".tmp";
            using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
            using (var w = new StreamWriter(fs, Utf8))
            {
                foreach (var l in lines) w.WriteLine(l);
                w.Flush();
                fs.Flush(true);   // really on the disk, not just in Windows' cache
            }
            for (int i = 0; ; i++)
            {
                try
                {
                    if (File.Exists(path)) File.Replace(tmp, path, null, true); else File.Move(tmp, path);
                    return;
                }
                catch (Exception)
                {
                    if (i >= 4) break;
                    Thread.Sleep(40);
                }
            }
            // some drives can't swap files
            File.Copy(tmp, path, true);
            File.Delete(tmp);
        }

        // a time that can be shown (1970 to 2100): anything else comes from a damaged file
        public static bool GoodTime(long unix) { return unix > 0 && unix < 4102444800; }
    }

    // For waiting and measuring: goes on evenly when the PC's clock is changed.
    static class Steady
    {
        static readonly DateTime start = DateTime.UtcNow;
        static readonly Stopwatch watch = Stopwatch.StartNew();
        public static DateTime Now { get { return start + watch.Elapsed; } }
    }

    static class Texts
    {
        // is there half an emoji on each side of this place?
        public static bool InPair(string s, int i) { return i > 0 && i < s.Length && char.IsLowSurrogate(s[i]) && char.IsHighSurrogate(s[i - 1]); }

        // half an emoji (from a badly cut tag) can't be sent over the internet: it becomes the usual "?" sign
        public static string Whole(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            StringBuilder b = null;
            for (int i = 0; i < s.Length; i++)
            {
                if (!char.IsSurrogate(s[i])) continue;
                if (char.IsHighSurrogate(s[i]) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1])) { i++; continue; }
                if (b == null) b = new StringBuilder(s);
                b[i] = '\uFFFD';
            }
            return b == null ? s : b.ToString();
        }

        // a title, artist or album as it can be sent (nobody has names longer than this, but broken tags do)
        public static string Tag(string s) { s = Whole(s).Trim(); return s.Length > 1000 ? Whole(s.Substring(0, 1000)).TrimEnd('\uFFFD') : s; }

        // what went wrong with Last.fm, and what to do about it
        public static string Why(Exception ex)
        {
            var e = ex as LastFmException;
            if (e == null || e.Code == 0) return "couldn't reach last.fm: " + ex.Message.ToLowerInvariant();
            switch (e.Code)
            {
                case 10: return "last.fm doesn't know this api key. check that you copied all of it";
                case 13: return "the shared secret doesn't belong to this api key. check that you copied all of it";
                case 26: return "last.fm has suspended this api key";
                case 14: return "not allowed yet: click \"yes, allow access\" in your browser first";
                case 15: return "that took too long, press 1 again";
                case 4: case 9: return "last.fm rejected the login. connect again in the settings";
                case 8: case 11: case 16: return "last.fm has problems right now, try again later";
                case 29: return "too many requests, try again in a few minutes";
            }
            return "last.fm said: " + e.Message.ToLowerInvariant();
        }
    }

    // Is the login still good? Last.fm says so with every scrobble.
    static class Login
    {
        static volatile string problem = "";
        public static string Problem { get { return problem; } set { problem = value; } }   // "", "login" or "key"
        public static Action Renewed;   // connected again: send what's waiting
    }
}
