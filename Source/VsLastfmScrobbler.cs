// V's Last.fm Scrobbler: Apple Music / iTunes -> Last.fm (tray app) for Windows 10.
// Language level: C# 5 so it builds with the csc.exe that ships with Windows (.NET Framework 4.x).
// Build: run build.bat

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using System.Xml;
using Microsoft.Win32;

[assembly: System.Reflection.AssemblyTitle("V's Last.fm Scrobbler")]
[assembly: System.Reflection.AssemblyProduct("V's Last.fm Scrobbler")]
[assembly: System.Reflection.AssemblyDescription("Scrobbles Apple Music and iTunes to Last.fm")]
[assembly: System.Reflection.AssemblyCompany("V")]
[assembly: System.Reflection.AssemblyCopyright("V, 2026")]
[assembly: System.Reflection.AssemblyVersion("5.0.0.0")]

namespace ITunesScrobbler
{
    // ---------------------------------------------------------------- settings
    class Settings
    {
        public string ApiKey = "";
        public string ApiSecret = "";
        public string SessionKey = "";
        public string UserName = "";
        public bool Paused = false;
        public long LastMilestone = -1;       // highest milestone already announced (-1 = not initialised yet)
        public long MilestoneEvery = 5000;
        public bool DiscordEnabled = false;
        public bool UploadCovers = false;     // covers nobody else has: upload them (public link) so Discord can show them
        public string DiscordClientId = "";
        public bool MilestonesEnabled = true;
        public bool ArtistMilestonesEnabled = true;
        public long ArtistMilestoneEvery = 500;
        public long LastArtistCheck = 0;      // unix time up to which artist milestones were checked
        public bool VerboseLog = false;       // log every routine event, for troubleshooting
        public bool CheckUpdates = true;      // look for new versions on GitHub
        public string UpdateNotified = "";    // the newest version already announced
        public long LocalMilestoneAt = -1;    // how many of this PC's plays were checked for milestones (without Last.fm Pro)
        public string LastRunVersion = "";    // the version that ran last (for the "updated to ..." note)

        // Folder layout:  <app>\VsLastfmScrobbler.exe, <app>\Data\ (settings, queue, cache, log), <app>\Source\
        public static string AppDir { get { return AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\'); } }
        public static string Dir { get { return Path.Combine(AppDir, "Data"); } }

        // Called once at startup: create Data\ and move files left in the app folder by older versions.
        // Returns what's wrong when the app can't save anything here, or null.
        public static string PrepareFolders()
        {
            try
            {
                Directory.CreateDirectory(Dir);
                string test = Path.Combine(Dir, "write-test.tmp");
                File.WriteAllText(test, "ok");
                File.Delete(test);
            }
            catch (Exception ex)
            {
                return "The app can't save its files in this folder:\n" + AppDir + "\n\n" + ex.Message +
                    "\n\nMove the whole folder somewhere else (not into Program Files) and start the app again.";
            }
            try
            {
                foreach (var name in new[] { "settings.ini", "queue.txt", "durations.txt" })
                {
                    string src = Path.Combine(AppDir, name), dst = Path.Combine(Dir, name);
                    if (File.Exists(src) && !File.Exists(dst)) File.Move(src, dst);
                }
                // the old, very chatty log isn't worth keeping: start a clean one in Data\
                string oldLog = Path.Combine(AppDir, "log.txt");
                if (File.Exists(oldLog)) File.Delete(oldLog);
            }
            catch { }
            return null;
        }
        static string OldDir { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "iTunesScrobbler"); } }
        static string FilePath { get { return Path.Combine(Dir, "settings.ini"); } }
        public static string LogPath { get { return Path.Combine(Dir, "log.txt"); } }

        public bool IsConfigured { get { return ApiKey != "" && ApiSecret != "" && SessionKey != ""; } }

        // Secret and session key are encrypted with Windows DPAPI (only your Windows account can read them).
        static string Protect(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            return Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(s), null, DataProtectionScope.CurrentUser));
        }
        static string Unprotect(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            try { return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(s), null, DataProtectionScope.CurrentUser)); }
            catch { return ""; }
        }

        // Throws when the file is there but can't be read. Starting with empty settings would later save them over the good ones.
        public static Settings Load()
        {
            var st = new Settings();
            {
                // one-time move from the old %APPDATA% location
                string old = Path.Combine(OldDir, "settings.ini");
                if (!File.Exists(FilePath) && !File.Exists(FilePath + ".tmp") && File.Exists(old))
                {
                    File.Copy(old, FilePath);
                    try { Directory.Delete(OldDir, true); } catch { }
                }
                var lines = SafeFile.Read(FilePath, 10000);
                if (lines == null) return st;
                foreach (var line in lines)
                {
                    int i = line.IndexOf('=');
                    if (i <= 0) continue;
                    string k = line.Substring(0, i).Trim(), v = line.Substring(i + 1).Trim();
                    if (k == "ApiKey") st.ApiKey = v;
                    else if (k == "ApiSecret") st.ApiSecret = Unprotect(v);
                    else if (k == "SessionKey") st.SessionKey = Unprotect(v);
                    else if (k == "UserName") st.UserName = v;
                    else if (k == "Paused") st.Paused = v == "1";
                    else if (k == "LastMilestone") long.TryParse(v, out st.LastMilestone);
                    else if (k == "MilestoneEvery") long.TryParse(v, out st.MilestoneEvery);
                    else if (k == "DiscordEnabled") st.DiscordEnabled = v == "1";
                    else if (k == "UploadCovers") st.UploadCovers = v == "1";
                    else if (k == "DiscordClientId") st.DiscordClientId = v;
                    else if (k == "MilestonesEnabled") st.MilestonesEnabled = v == "1";
                    else if (k == "ArtistMilestonesEnabled") st.ArtistMilestonesEnabled = v == "1";
                    else if (k == "ArtistMilestoneEvery") long.TryParse(v, out st.ArtistMilestoneEvery);
                    else if (k == "LastArtistCheck") long.TryParse(v, out st.LastArtistCheck);
                    else if (k == "VerboseLog") st.VerboseLog = v == "1";
                    else if (k == "CheckUpdates") st.CheckUpdates = v == "1";
                    else if (k == "UpdateNotified") st.UpdateNotified = v;
                    else if (k == "LastRunVersion") st.LastRunVersion = v;
                    else if (k == "LocalMilestoneAt") long.TryParse(v, out st.LocalMilestoneAt);
                }
            }
            if (st.MilestoneEvery <= 0) st.MilestoneEvery = 5000;
            if (st.ArtistMilestoneEvery <= 0) st.ArtistMilestoneEvery = 500;
            Log.VerboseEnabled = st.VerboseLog;
            return st;
        }

        static readonly object SaveGate = new object();
        static bool saveFailed;
        public static Action<string> Problem;   // told once when saving stops working

        public bool Save()
        {
            string error;
            lock (SaveGate)
            {
                try { Write(); saveFailed = false; return true; }
                catch (Exception ex) { error = ex.Message; }
                if (saveFailed) return false;
                saveFailed = true;
            }
            Log.Write("Settings save failed: " + error);
            if (Problem != null) Problem("The settings couldn't be saved: " + error);
            return false;
        }

        void Write()
        {
            SafeFile.Write(FilePath, new[] {
                "ApiKey=" + ApiKey,
                "ApiSecret=" + Protect(ApiSecret),
                "SessionKey=" + Protect(SessionKey),
                "UserName=" + UserName,
                "Paused=" + (Paused ? "1" : "0"),
                "LastMilestone=" + LastMilestone,
                "MilestoneEvery=" + MilestoneEvery,
                "DiscordEnabled=" + (DiscordEnabled ? "1" : "0"),
                "UploadCovers=" + (UploadCovers ? "1" : "0"),
                "DiscordClientId=" + DiscordClientId,
                "MilestonesEnabled=" + (MilestonesEnabled ? "1" : "0"),
                "ArtistMilestonesEnabled=" + (ArtistMilestonesEnabled ? "1" : "0"),
                "ArtistMilestoneEvery=" + ArtistMilestoneEvery,
                "LastArtistCheck=" + LastArtistCheck,
                "VerboseLog=" + (VerboseLog ? "1" : "0"),
                "CheckUpdates=" + (CheckUpdates ? "1" : "0"),
                "UpdateNotified=" + UpdateNotified,
                "LastRunVersion=" + LastRunVersion,
                "LocalMilestoneAt=" + LocalMilestoneAt
            });
        }
    }

    static class Log
    {
        static readonly object Gate = new object();
        public static bool VerboseEnabled;   // VerboseLog=1 in Data\settings.ini

        // routine events (each scrobble, now playing, album art...): only logged when VerboseLog=1
        public static void Verbose(string msg) { if (VerboseEnabled) Write("\u00b7 " + msg); }

        public static void Write(string msg)
        {
            try
            {
                lock (Gate)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(Settings.LogPath));
                    var fi = new FileInfo(Settings.LogPath);
                    if (fi.Exists && fi.Length > 512 * 1024) fi.Delete();
                    File.AppendAllText(Settings.LogPath, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + msg + Environment.NewLine);
                }
            }
            catch { }
        }
    }

    // ---------------------------------------------------------------- last.fm API
    class LastFmException : Exception
    {
        public int Code;
        public LastFmException(int code, string msg) : base(msg) { Code = code; }
        // Codes that mean "try again later" rather than "this request is bad"
        public bool Transient { get { return Code == 0 || Code == 11 || Code == 16 || Code == 29; } }
        public bool BadSession { get { return Code == 9 || Code == 4 || Code == 14; } }
        public bool BadKey { get { return Code == 10 || Code == 26; } }
        public bool BadSong { get { return Code == 6 || Code == 7; } }   // something is wrong with what was sent
    }

    partial class LastFm
    {
        const string Endpoint = "https://ws.audioscrobbler.com/2.0/";
        readonly string key, secret;
        public LastFm(string apiKey, string apiSecret) { key = apiKey; secret = apiSecret; }

        string Sign(SortedDictionary<string, string> p)
        {
            var sb = new StringBuilder();
            foreach (var kv in p) sb.Append(kv.Key).Append(kv.Value);   // ordinal key order
            sb.Append(secret);
            using (var md5 = MD5.Create())
            {
                var hash = md5.ComputeHash(Encoding.UTF8.GetBytes(sb.ToString()));
                return string.Concat(hash.Select(b => b.ToString("x2")));
            }
        }

        public XmlDocument Call(string method, Dictionary<string, string> args, bool post)
        {
            if (LastFmPro.Needed && !LastFmPro.Free(method)) throw new LastFmException(LastFmPro.Code, "Last.fm Pro needed");
            var p = new SortedDictionary<string, string>(StringComparer.Ordinal);
            p["method"] = method;
            p["api_key"] = key;
            foreach (var kv in args) if (!string.IsNullOrEmpty(kv.Value)) p[kv.Key] = Texts.Whole(kv.Value);
            p["api_sig"] = Sign(p);

            string body = string.Join("&", p.Select(kv => kv.Key + "=" + Uri.EscapeDataString(kv.Value)));
            string text;
            try
            {
                using (var wc = new WebClient())
                {
                    wc.Encoding = Encoding.UTF8;
                    wc.Headers[HttpRequestHeader.UserAgent] = "VsLastfmScrobbler/1.0 (Windows)";
                    if (post)
                    {
                        wc.Headers[HttpRequestHeader.ContentType] = "application/x-www-form-urlencoded; charset=utf-8";
                        text = wc.UploadString(Endpoint, "POST", body);
                    }
                    else text = wc.DownloadString(Endpoint + "?" + body);
                }
            }
            catch (WebException ex)
            {
                // Last.fm returns API errors with HTTP 4xx and an XML body
                if (ex.Response != null)
                {
                    try
                    {
                        using (var r = new StreamReader(ex.Response.GetResponseStream(), Encoding.UTF8)) text = r.ReadToEnd();
                    }
                    catch { throw new LastFmException(0, ex.Message); }
                }
                else throw new LastFmException(0, ex.Message);
            }

            var doc = new XmlDocument();
            try { doc.LoadXml(text); } catch { throw new LastFmException(0, "Unreadable response from Last.fm"); }
            var lfm = doc.DocumentElement;
            if (lfm == null || lfm.GetAttribute("status") != "ok")
            {
                var err = doc.SelectSingleNode("/lfm/error") as XmlElement;
                int code = 0;
                if (err != null) int.TryParse(err.GetAttribute("code"), out code);
                if (code == LastFmPro.Code && !LastFmPro.Free(method)) LastFmPro.Refused();
                throw new LastFmException(code, err != null ? err.InnerText.Trim() : "Unknown Last.fm error");
            }
            return doc;
        }

        public string GetToken()
        {
            return Call("auth.getToken", new Dictionary<string, string>(), false).SelectSingleNode("/lfm/token").InnerText;
        }

        public void GetSession(string token, out string sessionKey, out string user)
        {
            var d = Call("auth.getSession", new Dictionary<string, string> { { "token", token } }, false);
            sessionKey = d.SelectSingleNode("/lfm/session/key").InnerText;
            user = d.SelectSingleNode("/lfm/session/name").InnerText;
        }

        public string AuthUrl(string token)
        {
            return "https://www.last.fm/api/auth/?api_key=" + key + "&token=" + token;
        }

        static Dictionary<string, string> TrackArgs(Track t, string sk)
        {
            t.Normalize();
            var a = new Dictionary<string, string>();
            a["artist"] = t.Artist;
            a["track"] = t.Name;
            a["album"] = t.Album;
            if (!string.IsNullOrEmpty(t.AlbumArtist) && t.AlbumArtist != t.Artist) a["albumArtist"] = t.AlbumArtist;
            if (t.Duration > 0) a["duration"] = t.Duration.ToString();
            if (t.TrackNumber > 0) a["trackNumber"] = t.TrackNumber.ToString();
            a["sk"] = sk;
            return a;
        }

        public void UpdateNowPlaying(Track t, string sk)
        {
            Call("track.updateNowPlaying", TrackArgs(t, sk), true);
        }

        public const string LimitReached = "daily scrobble limit reached";   // not the song's fault: it can be sent tomorrow

        // returns the items Last.fm accepted but ignored: index -> reason
        public Dictionary<int, string> ScrobbleBatch(List<Pending> items, string sk)
        {
            var a = new Dictionary<string, string>();
            for (int i = 0; i < items.Count; i++)
            {
                var t = items[i].Track;
                t.Normalize();
                string n = "[" + i + "]";
                a["artist" + n] = t.Artist;
                a["track" + n] = t.Name;
                a["timestamp" + n] = items[i].Timestamp.ToString();
                a["album" + n] = t.Album;
                if (!string.IsNullOrEmpty(t.AlbumArtist) && t.AlbumArtist != t.Artist) a["albumArtist" + n] = t.AlbumArtist;
                if (t.Duration > 0) a["duration" + n] = t.Duration.ToString();
                if (t.TrackNumber > 0) a["trackNumber" + n] = t.TrackNumber.ToString();
            }
            a["sk"] = sk;
            var d = Call("track.scrobble", a, true);
            var ignored = new Dictionary<int, string>();
            var nodes = d.SelectNodes("/lfm/scrobbles/scrobble");
            for (int i = 0; i < nodes.Count; i++)
            {
                var ign = nodes[i].SelectSingleNode("ignoredMessage") as XmlElement;
                if (ign == null || ign.GetAttribute("code") == "0" || ign.GetAttribute("code") == "") continue;
                string code = ign.GetAttribute("code");
                string why = code == "1" ? "artist ignored by last.fm" : code == "2" ? "track ignored by last.fm" : code == "3" ? "too old"
                           : code == "4" ? "timestamp in the future" : code == "5" ? LimitReached : "ignored (code " + code + ")";
                ignored[i] = why;
                if (why != LimitReached && i < items.Count) Log.Write("Last.fm refused a scrobble (" + why + "): " + items[i].Track);
            }
            return ignored;
        }

        // Album cover URL from Last.fm; null if Last.fm has none. The album that's playing comes first (the same cover
        // last.fm and fmbot show). Asking by song is only the fallback: Last.fm ties each song to one album of its own
        // choosing, often a single or a compilation with different art.
        // 'how' says where it came from, or why nothing was found (for the log).
        public string GetAlbumArt(Track t, out string how)
        {
            string url = null;
            how = "";
            if (!string.IsNullOrEmpty(t.Album))
            {
                var artists = new List<string>();
                if (!string.IsNullOrEmpty(t.AlbumArtist)) artists.Add(t.AlbumArtist);
                if (!artists.Contains(t.Artist)) artists.Add(t.Artist);
                foreach (var artist in artists)
                {
                    try
                    {
                        var d = Call("album.getInfo", new Dictionary<string, string> {
                            { "artist", artist }, { "album", t.Album }, { "autocorrect", "1" } }, false);
                        url = BestImage(d.SelectNodes("/lfm/album/image"));
                        if (url != null) { how = "Last.fm album \"" + artist + " - " + t.Album + "\""; return url; }
                        how += "album \"" + artist + " - " + t.Album + "\" has no cover; ";
                    }
                    catch (LastFmException ex)
                    {
                        if (ex.Transient) throw;
                        if (ex.Code == LastFmPro.Code) { how = "Last.fm wants Pro for lookups"; return null; }
                        how += "album \"" + artist + " - " + t.Album + "\" not found (" + ex.Message + "); ";
                    }
                }
            }

            try
            {
                var d = Call("track.getInfo", new Dictionary<string, string> {
                    { "artist", t.Artist }, { "track", t.Name }, { "autocorrect", "1" } }, false);
                url = BestImage(d.SelectNodes("/lfm/track/album/image"));
                if (url != null) { how += "Last.fm track"; return url; }
                how += "track has no album on Last.fm";
            }
            catch (LastFmException ex) { if (ex.Transient) throw; how += "track not on Last.fm (" + ex.Message + ")"; }
            return null;
        }

        static string BestImage(XmlNodeList images)
        {
            string best = null;
            foreach (XmlElement img in images)
            {
                string u = img.InnerText.Trim();
                // skip empty entries and Last.fm's grey star placeholder
                if (u == "" || u.Contains("2a96cbd8b46e442fc41c2b86b821562f")) continue;
                best = u;   // sizes are listed small -> large, so the last one wins
            }
            return best;
        }

        public long GetPlayCount(string user)
        {
            var d = Call("user.getInfo", new Dictionary<string, string> { { "user", user } }, false);
            return long.Parse(d.SelectSingleNode("/lfm/user/playcount").InnerText.Trim());
        }

        // "Artist - Title" of the user's n-th scrobble ever (1 = first).
        public string GetScrobbleNumber(string user, long n, out string image)
        {
            long total;
            string r = RecentAt(user, 1, out total, out image);   // just to learn the exact total
            image = null;
            if (total < n) return null;
            r = RecentAt(user, total - n + 1, out total, out image);
            return r;
        }

        string RecentAt(string user, long page, out long total, out string image)
        {
            image = null;
            var d = Call("user.getRecentTracks", new Dictionary<string, string> {
                { "user", user }, { "limit", "1" }, { "page", page.ToString() } }, false);
            var rt = (XmlElement)d.SelectSingleNode("/lfm/recenttracks");
            total = long.Parse(rt.GetAttribute("total"));
            var tr = d.SelectSingleNode("/lfm/recenttracks/track[not(@nowplaying='true')]");
            if (tr == null) return null;
            var img = tr.SelectSingleNode("image[@size='extralarge']");
            if (img != null && img.InnerText.Trim() != "" && !img.InnerText.Contains("2a96cbd8b46e442fc41c2b86b821562f")) image = img.InnerText.Trim();
            return tr.SelectSingleNode("artist").InnerText + " – " + tr.SelectSingleNode("name").InnerText;
        }
    }

    // ---------------------------------------------------------------- iTunes
    class Track
    {
        public string Artist = "", Name = "", Album = "", AlbumArtist = "";
        public int Duration, TrackNumber;
        public string Id = "";
        public override string ToString() { return Artist + " - " + Name; }

        // The same song? iTunes and the Windows media controls number songs differently, and the length can come late or be
        // a second off, so the numbers alone don't decide.
        public bool Same(Track t)
        {
            return Id == t.Id || (Artist == t.Artist && Name == t.Name && (Duration <= 0 || t.Duration <= 0 || Math.Abs(Duration - t.Duration) <= 2));
        }

        // Apple Music sometimes packs "Artist — Album" into the artist (and album artist) field,
        // and switches between that and the separate fields mid-song. Always split it apart.
        const string Sep = " \u2014 ";   // " — "
        public void Normalize()
        {
            Artist = Texts.Tag(Artist); Name = Texts.Tag(Name);
            Album = Texts.Tag(Album); AlbumArtist = Texts.Tag(AlbumArtist);

            int i = Artist.IndexOf(Sep, StringComparison.Ordinal);
            if (i > 0)
            {
                string rest = Artist.Substring(i + Sep.Length).Trim();
                Artist = Artist.Substring(0, i).Trim();
                if (Album == "") Album = rest;
            }
            i = AlbumArtist.IndexOf(Sep, StringComparison.Ordinal);
            if (i > 0) AlbumArtist = AlbumArtist.Substring(0, i).Trim();
            if (AlbumArtist == Album || AlbumArtist == Artist) AlbumArtist = "";
        }
    }

    class ITunesReader
    {
        public const int StateStopped = 0, StatePlaying = 1;

        // Which method produced the last successful read ("iTunes", "Windows media controls")
        public static string Source = "";

        static Process itunes;                          // once found, only this one is watched
        static DateTime nextScan = DateTime.MinValue;

        // Going through every process on the PC is the most expensive part of a poll, so that happens every
        // 15 seconds at most. (iTunes has to be running before its COM interface is used, or Windows would start it.)
        static bool ITunesProcessRunning()
        {
            if (itunes != null)
            {
                try { if (!itunes.HasExited) return true; } catch { }
                itunes.Dispose(); itunes = null; nextScan = DateTime.MinValue;
            }
            if (Steady.Now < nextScan) return false;
            nextScan = Steady.Now.AddSeconds(15);
            foreach (var p in Process.GetProcessesByName("iTunes"))
            {
                bool ok = false;
                try { ok = itunes == null && !p.HasExited; } catch { }
                if (ok) itunes = p; else p.Dispose();
            }
            return itunes != null;
        }

        // Returns false when no supported player is running / reachable.
        public static bool TryRead(out Track track, out int state, out int position)
        {
            track = null; state = StateStopped; position = 0;
            bool itunesOk = ITunesProcessRunning() && TryReadCom(out track, out state, out position);
            if (itunesOk && state == StatePlaying) { Source = "iTunes"; return true; }
#if SMTC
            // iTunes may just be open while Apple Music plays
            Track t; int s, p;
            if (SmtcReader.TryRead(itunesOk, out t, out s, out p) && (!itunesOk || s == StatePlaying))
            {
                track = t; state = s; position = p;
                Source = "Windows media controls";
                return true;
            }
#endif
            if (itunesOk) { Source = "iTunes"; return true; }
            track = null; state = StateStopped; position = 0;
            Source = "";
            return false;
        }

        // Reads the current state without keeping iTunes' COM object alive between polls.
        // Holding it would make iTunes show "applications are using the scripting interface" on quit.
        static bool TryReadCom(out Track track, out int state, out int position)
        {
            track = null; state = StateStopped; position = 0;
            object app = null, cur = null;
            try
            {
                var type = Type.GetTypeFromProgID("iTunes.Application");
                if (type == null) { Diag.Once("com-missing", "iTunes COM interface (iTunes.Application) is not registered on this PC."); return false; }
                app = Activator.CreateInstance(type);
                dynamic it = app;
                state = (int)it.PlayerState;
                cur = it.CurrentTrack;
                if (cur == null) return true;
                dynamic t = cur;
                track = new Track();
                track.Artist = S(t.Artist);
                track.Name = S(t.Name);
                track.Album = S(t.Album);
                try { track.AlbumArtist = S(t.AlbumArtist); } catch { }   // only on file/CD tracks
                track.Duration = (int)t.Duration;
                track.TrackNumber = (int)t.TrackNumber;
                try { track.Id = ((int)t.TrackDatabaseID).ToString(); } catch { track.Id = track.ToString() + "|" + track.Duration; }
                track.Normalize();
                position = (int)it.PlayerPosition;
                return true;
            }
            catch (Exception ex)
            {
                // iTunes busy (modal dialog open, starting up, quitting) -> skip this poll
                Diag.Once("com-error:" + ex.GetType().Name, "iTunes COM read failed: " + ex.GetType().Name + ": " + ex.Message);
                return false;
            }
            finally
            {
                if (cur != null) try { Marshal.FinalReleaseComObject(cur); } catch { }
                if (app != null) try { Marshal.FinalReleaseComObject(app); } catch { }
            }
        }

        static string S(object o) { return o == null ? "" : o.ToString().Trim(); }
    }

    static class Diag
    {
        static readonly HashSet<string> seen = new HashSet<string>();
        public static void Once(string key, string msg)
        {
            lock (seen) { if (!seen.Add(key)) return; }
            Log.Write(msg);
        }

        public static void WriteReport()
        {
            var sb = new StringBuilder();
            sb.AppendLine("==== Diagnostics (v" + Program.Version + ") ====");
            sb.AppendLine("Windows: " + Environment.OSVersion.VersionString + (Environment.Is64BitOperatingSystem ? " 64-bit" : " 32-bit")
                + ", app is " + (Environment.Is64BitProcess ? "64-bit" : "32-bit"));
            sb.AppendLine("App folder: " + Settings.AppDir + "  (data: " + Settings.Dir + ")");
            sb.AppendLine("Discord Rich Presence: " + DiscordPresence.StatusText);
            sb.AppendLine("iTunes COM registered: " + (Type.GetTypeFromProgID("iTunes.Application") != null ? "yes" : "no"));
            sb.AppendLine("Music-related processes:");
            int n = 0;
            foreach (var p in Process.GetProcesses())
            {
                try
                {
                    string name = p.ProcessName, low = name.ToLowerInvariant();
                    if (low.Contains("tunes") || low.Contains("music") || low.Contains("apple"))
                    {
                        string path = "";
                        try { path = p.MainModule.FileName; } catch { path = "(path not accessible)"; }
                        sb.AppendLine("   " + name + "  [" + path + "]");
                        n++;
                    }
                }
                catch { }
                finally { p.Dispose(); }
            }
            if (n == 0) sb.AppendLine("   (none found)");
#if SMTC
            sb.AppendLine("Windows media sessions:");
            sb.Append(SmtcReader.Describe());
#else
            sb.AppendLine("Windows media controls support: not compiled in (see build output).");
#endif
            Track t; int state, pos;
            bool ok = ITunesReader.TryRead(out t, out state, out pos);
            sb.AppendLine("Read result: " + (ok ? ("via " + ITunesReader.Source + ", state=" + state + ", pos=" + pos + ", track=" + (t == null ? "(none)" : t + " | " + t.Album + " | " + t.Duration + "s")) : "nothing readable"));
            sb.Append("=====================");
            Log.Write(sb.ToString());
        }
    }

    // ---------------------------------------------------------------- scrobble logic
    // Where the current song is, for the hover popup's progress line (a snapshot, replaced every poll)
    class PlaybackInfo
    {
        public string TrackId;
        public double Pos;            // seconds into the song when the poll ran
        public DateTime At;           // when that was (UTC)
        public int Length;            // song length in seconds (0 = unknown)
        public double ScrobbleAt = -1;   // where in the song it gets scrobbled (-1 = it won't)
        public bool Scrobbled;
        public string Note = "";      // instead of a scrobble mark: "scrobbling paused" etc.
    }

    class Engine
    {
        readonly Func<Settings> settings;
        readonly Action<string> status;
        readonly Action<string> balloon;
        public readonly ScrobbleQueue Queue = new ScrobbleQueue();
        public readonly Milestones Milestones;
        public readonly DiscordPresence Discord = new DiscordPresence();
        Track playingNow;                       // what's playing right now (null when paused/stopped)
        public Track NowPlaying { get { return playingNow; } }
        public PlaybackInfo Progress;           // null when nothing plays
        double scrobbleAt = -1;

        Track current;
        long startedUnix;
        double playedSeconds;
        bool scrobbled, nowPlayingSent;
        int lastPos = -1;
        DateTime lastTick = Steady.Now, lostAt = DateTime.MinValue;   // lostAt: since when the player can't be read
        bool notFoundLogged;

        public Engine(Func<Settings> s, Action<string> statusCb, Action<string> balloonCb, Action<Toast> notifyCb)
        {
            settings = s; status = statusCb; balloon = balloonCb;
            Milestones = new Milestones(s, notifyCb);
            Queue.SessionProblem = SessionProblem;
            Queue.Sent = n => Milestones.Soon();
            Login.Renewed = Queue.Retry;
        }

        public static long Now() { return (long)(DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds; }

        // Last.fm rule: track longer than 30 s, played for half its length or 4 minutes, whichever comes first.
        static double Threshold(Track t)
        {
            if (t.Duration <= 0) return 60.0;            // length unknown (some media-control sources): scrobble after 1 min
            if (t.Duration <= 30) return double.MaxValue;
            return Math.Min(t.Duration / 2.0, 240.0);
        }

        string Queued()
        {
            int n = Queue.Count;
            return n > 0 ? " (" + n + " queued)" : "";
        }

        volatile bool reading;
        DateTime lastPlaying = Steady.Now, nextRead = DateTime.MinValue;

        // The player is asked on a worker thread (it can take a moment to answer, and the popup's meter and the
        // windows shouldn't stutter meanwhile); 'ui' runs the rest on the UI thread again.
        public void Tick(Action<Action> ui)
        {
            var now = Steady.Now;
            // nothing played for 5 minutes: every other poll is enough
            if (reading || now < nextRead) return;
            nextRead = now - lastPlaying > TimeSpan.FromMinutes(5) ? now.AddSeconds(8) : DateTime.MinValue;
            reading = true;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                Track t = null; int state = 0, pos = 0; bool ok = false;
                try { ok = ITunesReader.TryRead(out t, out state, out pos); }
                catch (Exception ex) { Diag.Once("read:" + ex.GetType().Name, "Reading the player failed: " + ex.Message); }
                LocalPlays.SaveWaiting();
                try
                {
                    ui(() =>
                    {
                        reading = false;
                        var st = settings();
                        try { PlaybackTick(st, ok, t, state, pos); }
                        catch (Exception ex) { Log.Write("Tick error: " + ex); }
                        finally { Queue.Tick(st); Milestones.Tick(); }
                    });
                }
                catch { reading = false; }   // the app is closing
            });
        }

        void PlaybackTick(Settings st, bool ok, Track t, int state, int pos)
        {
            var nowUtc = Steady.Now;
            double dt = (nowUtc - lastTick).TotalSeconds;
            lastTick = nowUtc;
            if (dt > 15) dt = 15;   // PC slept, etc.

            if (!ok || t == null || state != ITunesReader.StatePlaying)
            {
                playingNow = null;
                Progress = null;
                Discord.Update(st, null, false, 0);
                if (!ok)
                {
                    if (!notFoundLogged) { notFoundLogged = true; ThreadPool.QueueUserWorkItem(_ => { try { Diag.WriteReport(); } catch { } }); }   // explain why, once
                    status("No player found (iTunes / Apple Music)" + Queued());
                    // One failed read (iTunes shows a dialog, Windows is slow) doesn't end the song: forgetting it would
                    // scrobble it twice. A song that was already scrobbled is remembered for as long as it takes.
                    if (lostAt == DateTime.MinValue) lostAt = nowUtc;
                    if (!scrobbled && nowUtc - lostAt > TimeSpan.FromMinutes(10)) ResetCurrent();
                }
                else
                {
                    if (t != null && current != null && current.Same(t) && pos >= lastPos - 10) lostAt = DateTime.MinValue;   // still where it was
                    status((current != null ? "Paused: " + current : "Not playing") + Queued());
                }
                return;
            }

            notFoundLogged = false;
            lastPlaying = nowUtc;
            if (t.Artist == "" || t.Name == "") { status("Playing (no artist/title tag)"); Discord.Update(st, null, false, 0); return; }

            bool newTrack = current == null || !current.Same(t);
            // Same track restarted (repeat-one or jumped back to start after it had been playing)
            double since = lostAt == DateTime.MinValue ? dt : Math.Min(30, (nowUtc - lostAt).TotalSeconds + 5);   // since the player was last seen
            lostAt = DateTime.MinValue;
            bool restarted = !newTrack && lastPos > 10 && pos < lastPos - 10 && pos <= Math.Max(5, since + 1);

            if (newTrack || restarted)
            {
                current = t;
                startedUnix = Now() - Math.Max(0, pos);
                playedSeconds = 0;
                scrobbled = false;
                nowPlayingSent = false;
                scrobbleAt = -1;
            }
            else
            {
                if (current.Duration <= 0 && t.Duration > 0) current = t;   // the length came later
                if (!st.Paused) playedSeconds += dt;                        // what's played while paused doesn't count
            }
            lastPos = pos;

            Discord.Update(st, current, true, pos);
            playingNow = current;

            string prefix = st.Paused ? "Scrobbling paused — " : "";
            status(prefix + "Playing: " + current + Queued());
            Diag.Once("src:" + ITunesReader.Source, "Reading playback via " + ITunesReader.Source);

            if (st.Paused || !st.IsConfigured) { SetProgress(st, pos); return; }

            if (!nowPlayingSent)
            {
                nowPlayingSent = true;
                var snapshot = current;
                var api = new LastFm(st.ApiKey, st.ApiSecret);
                string sk = st.SessionKey;
                ThreadPool.QueueUserWorkItem(_ => Safe(() => api.UpdateNowPlaying(snapshot, sk), "Now playing: " + snapshot));
            }

            if (!scrobbled && playedSeconds >= Threshold(current))
            {
                scrobbled = true;
                Queue.Add(new Pending { Track = current, Timestamp = startedUnix });   // saved to disk first, then sent
            }
            SetProgress(st, pos);
        }

        // the popup's progress line: where we are, and where in the song the scrobble happens
        // (Last.fm counts time listened, so after a skip the mark moves with it)
        void SetProgress(Settings st, int pos)
        {
            var p = new PlaybackInfo { TrackId = current.Id, Pos = pos, At = DateTime.UtcNow, Length = current.Duration, Scrobbled = scrobbled };
            double need = Threshold(current);
            if (st.Paused) p.Note = "scrobbling paused";
            else if (!st.IsConfigured) p.Note = "not connected to last.fm";
            else if (need == double.MaxValue) p.Note = "too short to scrobble";
            else
            {
                if (!scrobbled || scrobbleAt < 0) scrobbleAt = scrobbled ? pos : pos + Math.Max(0, need - playedSeconds);
                p.ScrobbleAt = scrobbleAt;
            }
            Progress = p;
        }

        void ResetCurrent() { current = null; lastPos = -1; }

        // kind: "login" or "key"
        void SessionProblem(string kind)
        {
            if (Login.Problem == kind) return;
            Login.Problem = kind;
            balloon("Last.fm rejected the " + (kind == "key" ? "API key" : "login") + ". Open Settings and click \"Connect to Last.fm\". Scrobbles are kept until then.");
        }

        void Safe(Action a, string what)
        {
            try { a(); Log.Verbose(what); }
            catch (LastFmException ex)
            {
                Log.Write(what + " failed: " + ex.Code + " " + ex.Message);
                if (ex.BadSession) SessionProblem("login"); else if (ex.BadKey) SessionProblem("key");
            }
            catch (Exception ex) { Log.Write(what + " error: " + ex.Message); }
        }
    }

    // ---------------------------------------------------------------- settings window
    static class Startup
    {
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run", Name = "VsLastfmScrobbler";
        static readonly string[] OldNames = { "iTunesScrobbler", "AppleMusicScrobbler" };
        public static bool IsEnabled
        {
            get { using (var k = Registry.CurrentUser.OpenSubKey(RunKey)) return k != null && k.GetValue(Name) != null; }
        }
        // Called at startup: replace autostart entries left by older versions (iTunesScrobbler / VsLastfmScrobbler)
        public static void MigrateOldEntry()
        {
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(RunKey, true))
                {
                    if (k == null) return;
                    bool had = false;
                    foreach (var o in OldNames)
                        if (k.GetValue(o) != null) { k.DeleteValue(o); had = true; }
                    string want = "\"" + Application.ExecutablePath + "\"";
                    var cur = k.GetValue(Name) as string;
                    if (had || (cur != null && !string.Equals(cur, want, StringComparison.OrdinalIgnoreCase))) k.SetValue(Name, want);
                }
            }
            catch { }
        }

        public static void Set(bool on)
        {
            using (var k = Registry.CurrentUser.CreateSubKey(RunKey))
            {
                if (on) k.SetValue(Name, "\"" + Application.ExecutablePath + "\"");
                else if (k.GetValue(Name) != null) k.DeleteValue(Name);
            }
        }
    }

    // ---------------------------------------------------------------- tray app
    class TrayApp : ApplicationContext
    {
        readonly NotifyIcon tray = new NotifyIcon();
        readonly SongItem songItem = new SongItem();
        readonly ToolStripMenuItem pauseItem = new ToolStripMenuItem();
        ContextMenuStrip menu;
        readonly ToolStripMenuItem updateItem = new ToolStripMenuItem("Update") { Tag = "update", Visible = false };
        readonly System.Windows.Forms.Timer updateTimer = new System.Windows.Forms.Timer { Interval = 15 * 1000 };   // one look, shortly after start (network up)
        volatile bool updating;
        TrayHoverCard hover;

        static ToolStripMenuItem Item(ContextMenuStrip menu, string text, Action click)
        {
            var it = new ToolStripMenuItem(text) { Padding = new Padding(0, 4, 0, 4) };
            it.Click += (s, e) => click();
            menu.Items.Add(it);
            return it;
        }

        void UpdatePauseText() { pauseItem.Text = st.Paused ? "Resume scrobbling" : "Pause scrobbling"; }
        readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();
        readonly Engine engine;
        Settings st;
        Icon icon;

        readonly Control invoker = new Control();

        public TrayApp(Settings loaded)
        {
            var h = invoker.Handle;   // create handle on the UI thread so BeginInvoke works
            st = loaded;
            Settings.Problem = Balloon;
            icon = LoadIcon();
            Covers.Init(() => st);
            LocalPlays.Load();
            engine = new Engine(() => st, SetStatus, Balloon, Notify);
            LocalArt.Arrived = t => engine.Discord.CoverReady(t);

            menu = new TrayMenu { Renderer = new VMenuRenderer(), ShowImageMargin = false, ShowCheckMargin = false, Font = Theme.Ui() };
            songItem.Say("starting", "", Crt.Ph);
            menu.Items.Add(songItem);
            updateItem.Padding = pauseItem.Padding = new Padding(0, 4, 0, 4);
            updateItem.Click += (s, e) => InstallUpdate();
            menu.Items.Add(updateItem);   // only shows when a new version is out
            foreach (var tab in AppWindow.Tabs) { string name = tab; Item(menu, char.ToUpperInvariant(name[0]) + name.Substring(1), () => ShowTab(name)); }
            menu.Items.Add(new ToolStripSeparator());
            UpdatePauseText();
            pauseItem.Click += (s, e) => { st.Paused = !st.Paused; UpdatePauseText(); st.Save(); };
            menu.Items.Add(pauseItem);
            Item(menu, "Open Last.fm profile", () =>
                SettingsForm.OpenUrl(st.UserName != "" ? "https://www.last.fm/user/" + Uri.EscapeDataString(st.UserName) : "https://www.last.fm"));
            Item(menu, "Open folder", () => { try { Process.Start("explorer.exe", "\"" + Settings.AppDir + "\""); } catch { } });
            menu.Items.Add(new ToolStripSeparator());
            Item(menu, "Exit", ExitThread);

            menu.Opening += (s, e) => hover.HideCard();
            menu.Opened += (s, e) => songItem.Opened();
            menu.Closed += (s, e) => songItem.Closed();

            ToastSender.Init(icon);
            tray.Icon = icon;
            tray.Text = "";   // no grey Windows tooltip: the themed hover card shows instead
            tray.ContextMenuStrip = menu;
            tray.Visible = true;
            hover = new TrayHoverCard(tray) { Suppressed = () => menu.Visible, Progress = () => engine != null ? engine.Progress : null };
            tray.DoubleClick += (s, e) => ShowTab("settings");
            tray.BalloonTipClicked += (s, e) => { if (!string.IsNullOrEmpty(clickUrl)) SettingsForm.OpenUrl(clickUrl); };
            noteTimer.Tick += (s, e) => ShowNextNote();

            // GitHub is checked once when the app starts; Settings has a button to check again
            updateTimer.Tick += (s, e) => { updateTimer.Stop(); CheckForUpdate(); };
            updateTimer.Start();
            Updater.Changed = () => { try { invoker.BeginInvoke((Action)UpdateFound); } catch { } };
            Updater.InstallRequested = () => { try { invoker.BeginInvoke((Action)InstallUpdate); } catch { } };

            timer.Interval = 5000;
            timer.Tick += (s, e) => { engine.Tick(a => invoker.BeginInvoke(a)); WindowStatus(); };
            LastFmPro.CheckOnce(st);
            timer.Start();

            Log.Write("Started v" + Program.Version + " (folder: " + Settings.AppDir + ")");
            if (!st.IsConfigured) ShowTab("settings");
            AnnounceNewVersion();
        }

        // First start of a new version: one notification with the patch notes (not on a fresh install)
        void AnnounceNewVersion()
        {
            if (st.LastRunVersion == Program.Version) return;
            bool updated = st.LastRunVersion != "" || st.IsConfigured;   // 4.1 and older didn't save this yet
            st.LastRunVersion = Program.Version; st.Save();
            if (!updated) return;
            string page = Updater.RepoUrl + "/releases/tag/" + Program.Version;
            Notify(new Toast
            {
                Title = "Updated to v" + Program.Version,
                Body = PatchNotes.Summary + " All notes: tray menu > about.",
                Url = page, Attribution = "What's new"
            }.Button("Release notes", page));
        }

        // ---- updates from GitHub (see Updater.cs)
        void CheckForUpdate()
        {
            if (!st.CheckUpdates || updating) return;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try { Updater.Check(); }
                catch (Exception ex) { Diag.Once("update-check:" + ex.Message, "Update check didn't work (it's tried again at the next start): " + ex.Message); return; }
                try { invoker.BeginInvoke((Action)UpdateFound); } catch { }
            });
        }

        void UpdateFound()
        {
            updateItem.Visible = Updater.Available;
            if (!Updater.Available) return;
            string v = Updater.LatestVersion;
            updateItem.Text = "Update to version " + v;
            if (st.UpdateNotified == v) return;   // announce each version once
            st.UpdateNotified = v; st.Save();
            Log.Write("Update available: v" + v);
            Notify(new Toast
            {
                Title = "V's Last.fm Scrobbler " + v + " is out",
                Body = "Right-click the tray icon > \"Update to version " + v + "\" to install it. It takes about a minute.",
                Url = Updater.LatestPage, Attribution = "Update"
            }.Button("What's new", Updater.LatestPage));
        }

        void InstallUpdate()
        {
            if (updating || !Updater.Available) return;
            updating = true;
            string v = Updater.LatestVersion;
            Notify(new Toast { Title = "Updating to v" + v, Body = "Downloading it now. The app closes, builds the new version and starts again by itself." });
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    Updater.Install();
                    invoker.BeginInvoke((Action)ExitThread);   // build.bat takes it from here
                }
                catch (Exception ex)
                {
                    updating = false;
                    Log.Write("Update failed: " + ex.Message);
                    Notify(new Toast { Title = "The update didn't work", Body = ex.Message + ". You can download it from GitHub instead.", Url = Updater.LatestPage }
                        .Button("Open GitHub", Updater.LatestPage));
                }
            });
        }

        static Icon LoadIcon()
        {
            try { return Icon.ExtractAssociatedIcon(Application.ExecutablePath) ?? SystemIcons.Application; }
            catch { return SystemIcons.Application; }
        }

        // ---- the app window: stats, history, log, settings and about are tabs in one window
        AppWindow appWin;

        void ShowTab(string name)
        {
            if (appWin != null)
            {
                appWin.ShowTab(name);
                if (appWin.WindowState == FormWindowState.Minimized) appWin.WindowState = FormWindowState.Normal;
                appWin.Activate();
                return;
            }
            var pages = new Dictionary<string, Func<AppPage>>
            {
                { "stats", () => new StatsForm(st, icon) },
                { "history", () => new HistoryForm(st, icon, h => engine.Queue.Add(new Pending
                    {
                        Timestamp = h.Timestamp,
                        Track = new Track { Artist = h.Artist, Name = h.Track, Album = h.Album, Duration = h.Duration }
                    })) },
                { "log", () => new LogForm(st, icon) },
                { "settings", () => new SettingsForm(st, icon) },
                { "about", () => new AboutForm(st, icon) },
            };
            appWin = new AppWindow(icon, pages);
            appWin.FormClosed += (s, e) => { appWin = null; };
            WindowStatus();
            appWin.ShowTab(name);
            appWin.Show();
        }

        TrayState shown = (TrayState)(-1);
        string statusLine = "";
        Color statusDot = Color.Empty;

        // the bar at the bottom of the app window
        void WindowStatus()
        {
            if (appWin == null || engine == null) return;
            var t = engine.NowPlaying; var p = engine.Progress;
            bool on = shown == TrayState.Playing && t != null;
            string note = !on || p == null ? "" : p.Scrobbled ? "scrobbled" : p.ScrobbleAt >= 0 && p.ScrobbleAt <= p.Length ? "scrobbles at " + (int)p.ScrobbleAt / 60 + ":" + ((int)p.ScrobbleAt % 60).ToString("00") : p.Note;
            string line = on ? t.ToString() : statusLine == "" ? "" : char.ToUpperInvariant(statusLine[0]) + statusLine.Substring(1);
            appWin.SetStatus(line, note, on ? Color.FromArgb(92, 255, 157) : statusDot, st.UserName);
        }

        void SetStatus(string text)
        {
            // what the scrobbler is doing decides the icon badge and the tooltip
            TrayState state;
            int queued = engine != null ? engine.Queue.Count : 0;
            if (!st.IsConfigured || Login.Problem != "") { state = TrayState.NotLoggedIn; text = "Not connected · open Settings"; }
            else if (st.Paused) { state = TrayState.Paused; text = "Scrobbling paused"; }
            else if (engine != null && engine.Queue.Offline && queued > 0) { state = TrayState.Offline; text = "Offline · " + queued + (queued == 1 ? " scrobble" : " scrobbles") + " queued"; }
            else if (engine != null && engine.NowPlaying != null) state = TrayState.Playing;
            else state = TrayState.Idle;

            var dot = state == TrayState.Playing ? Color.FromArgb(35, 197, 82) : state == TrayState.Paused ? Color.FromArgb(154, 160, 166)
                : state == TrayState.Offline ? Color.FromArgb(255, 176, 32) : state == TrayState.NotLoggedIn ? Color.FromArgb(229, 55, 43) : Color.Empty;
            if (state != shown)
            {
                shown = state; tray.Icon = TrayIcons.For(state, icon);
            }
            // full text: the menu scrolls it when it's too long, the hover card wraps it
            string line = text.ToLowerInvariant();
            statusLine = line; statusDot = dot;
            var np = engine != null ? engine.NowPlaying : null;
            bool playing = state == TrayState.Playing;
            songItem.Say(playing ? np.Name : line, playing ? np.Artist : "",
                state == TrayState.Offline ? Crt.Amber : state == TrayState.NotLoggedIn ? Crt.Red : state == TrayState.Paused ? Crt.Dim : Crt.Ph);
            WindowStatus();
            if (hover != null) hover.SetStatus(line, dot, engine != null ? engine.NowPlaying : null, state == TrayState.Playing);
        }

        void Balloon(string msg)
        {
            // may come from a worker thread
            if (invoker.InvokeRequired) { invoker.BeginInvoke((Action)(() => Balloon(msg))); return; }
            try { tray.ShowBalloonTip(8000, "V's Last.fm Scrobbler", msg, ToolTipIcon.Warning); } catch { }
        }

        // Real Windows toast first (cover, buttons, app name); a tray balloon if that isn't possible.
        // Balloons replace each other, so they're queued and shown a few seconds apart.
        readonly Queue<Toast> notes = new Queue<Toast>();
        readonly System.Windows.Forms.Timer noteTimer = new System.Windows.Forms.Timer { Interval = 7000 };
        string clickUrl;

        void Notify(Toast t)
        {
            ThreadPool.QueueUserWorkItem(_ =>
            {
                if (ToastSender.TryShow(t)) return;
                try { invoker.BeginInvoke((Action)(() => QueueBalloon(t))); } catch { }
            });
        }

        void QueueBalloon(Toast t)
        {
            notes.Enqueue(t);
            if (!noteTimer.Enabled) { ShowNextNote(); noteTimer.Start(); }
        }

        void ShowNextNote()
        {
            if (notes.Count == 0) { noteTimer.Stop(); return; }
            var n = notes.Dequeue();
            clickUrl = n.Url;
            try { tray.ShowBalloonTip(15000, n.Title, n.Body, ToolTipIcon.None); } catch { }
        }

        protected override void ExitThreadCore()
        {
            timer.Stop();
            noteTimer.Stop();
            updateTimer.Stop();
            try { hover.Close(); } catch { }
            try { engine.Discord.Shutdown(); } catch { }
            tray.Visible = false;
            tray.Dispose();
            LocalPlays.SaveWaiting();
            Log.Write("Exited");
            base.ExitThreadCore();
        }
    }

    // What's new in this version: shown in the About tab and, once after an update, as a notification.
    // Update both with every release (lower case, like the rest of the app).
    static class PatchNotes
    {
        public const string Summary = "New look, works without Last.fm Pro again, lots of fixes. Wraps and friends are gone.";
        public static readonly string[] Lines =
        {
            "new look, inspired by the menus of counter-strike 1.6 and source, and old green monitors",
            "you can select and copy text now",
            "works without last.fm pro again (stats only count plays from this pc)",
            "covers come straight from apple music now",
            "new setting that uploads missing covers for discord (off by default)",
            "removed wraps and friends",
            "runs lighter in the background",
            "fixed songs getting lost or scrobbled twice in rare cases",
            "an update that fails doesn't delete the app anymore",
            "fixed wrong covers",
            "fixed the popup showing up at random",
        };
    }

    static class Program
    {
        public const string Version = "5.0";

        [STAThread]
        static void Main()
        {
            bool created;
            using (var mutex = new Mutex(true, "VsLastfmScrobbler_SingleInstance", out created))
            {
                if (!created) { MessageBox.Show("V's Last.fm Scrobbler is already running (see the tray)."); return; }
                ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072; // TLS 1.2
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                string problem = Settings.PrepareFolders();
                if (problem != null) { MessageBox.Show(problem, "V's Last.fm Scrobbler"); return; }
                Settings st;
                try { st = Settings.Load(); }
                catch (Exception ex)
                {
                    MessageBox.Show("The settings couldn't be read, maybe another program is using the file. Nothing was changed: start the app again in a moment.\n\n" + ex.Message, "V's Last.fm Scrobbler");
                    return;
                }
                Startup.MigrateOldEntry();
                Application.Run(new TrayApp(st));
            }
        }
    }
}
