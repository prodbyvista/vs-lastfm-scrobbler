// Friends listening to the same artist, artist milestones.
// C# 5 (built-in Windows compiler).

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading;
using System.Xml;

namespace ITunesScrobbler
{
    class Scrobble
    {
        public string Artist = "", Track = "", Album = "", Image;
        public long Uts;
        public DateTime Local { get { return new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(Uts).ToLocalTime(); } }
    }

    // ================================================================ extra Last.fm calls
    partial class LastFm
    {
        public List<string> GetFriends(string user)
        {
            var list = new List<string>();
            for (int page = 1; page <= 4; page++)
            {
                var d = Call("user.getFriends", new Dictionary<string, string> { { "user", user }, { "limit", "50" }, { "page", page.ToString() } }, false);
                foreach (XmlNode n in d.SelectNodes("/lfm/friends/user/name")) list.Add(n.InnerText.Trim());
                var fr = d.SelectSingleNode("/lfm/friends") as XmlElement;
                int pages;
                if (fr == null || !int.TryParse(fr.GetAttribute("totalPages"), out pages) || page >= pages) break;
            }
            return list;
        }

        // What a user is scrobbling right now, or null.
        public Track GetNowPlaying(string user)
        {
            var d = Call("user.getRecentTracks", new Dictionary<string, string> { { "user", user }, { "limit", "1" } }, false);
            var tr = d.SelectSingleNode("/lfm/recenttracks/track[@nowplaying='true']");
            if (tr == null) return null;
            return new Track { Artist = tr.SelectSingleNode("artist").InnerText.Trim(), Name = tr.SelectSingleNode("name").InnerText.Trim() };
        }

        // Scrobbles between two unix times (inclusive), oldest first.
        public List<Scrobble> GetScrobbles(string user, long from, long to, int maxPages)
        {
            var all = new List<Scrobble>();
            for (int page = 1; page <= maxPages; page++)
            {
                var d = Call("user.getRecentTracks", new Dictionary<string, string> {
                    { "user", user }, { "limit", "200" }, { "page", page.ToString() },
                    { "from", from.ToString() }, { "to", to.ToString() } }, false);
                foreach (XmlElement tr in d.SelectNodes("/lfm/recenttracks/track[not(@nowplaying='true')]"))
                {
                    var date = tr.SelectSingleNode("date") as XmlElement;
                    if (date == null) continue;
                    var s = new Scrobble();
                    s.Artist = tr.SelectSingleNode("artist").InnerText.Trim();
                    s.Track = tr.SelectSingleNode("name").InnerText.Trim();
                    var al = tr.SelectSingleNode("album");
                    s.Album = al != null ? al.InnerText.Trim() : "";
                    long.TryParse(date.GetAttribute("uts"), out s.Uts);
                    var img = tr.SelectSingleNode("image[@size='extralarge']");
                    if (img != null)
                    {
                        string u = img.InnerText.Trim();
                        if (u != "" && !u.Contains("2a96cbd8b46e442fc41c2b86b821562f")) s.Image = u;
                    }
                    all.Add(s);
                }
                var rt = d.SelectSingleNode("/lfm/recenttracks") as XmlElement;
                int pages;
                if (rt == null || !int.TryParse(rt.GetAttribute("totalPages"), out pages) || page >= pages) break;
                Thread.Sleep(200);   // be gentle with the API
            }
            all.Sort((a, b) => a.Uts.CompareTo(b.Uts));
            return all;
        }

        // number of scrobbles between two unix times
        public int GetScrobbleCount(string user, long from, long to)
        {
            var d = Call("user.getRecentTracks", new Dictionary<string, string> {
                { "user", user }, { "limit", "1" }, { "from", from.ToString() }, { "to", to.ToString() } }, false);
            var rt = d.SelectSingleNode("/lfm/recenttracks") as XmlElement;
            int n = 0;
            if (rt != null) int.TryParse(rt.GetAttribute("total"), out n);
            return n;
        }

        // a user's profile picture (large), null if they have none
        public string GetUserImage(string user)
        {
            var d = Call("user.getInfo", new Dictionary<string, string> { { "user", user } }, false);
            var n = d.SelectSingleNode("/lfm/user/image[@size='extralarge']") ?? d.SelectSingleNode("/lfm/user/image[@size='large']");
            string u = n != null ? n.InnerText.Trim() : "";
            return u == "" || u.Contains("2a96cbd8b46e442fc41c2b86b821562f") ? null : u;
        }

        public long GetArtistPlayCount(string artist, string user)
        {
            try { return ArtistPlayCount(artist, user, false); }
            catch (LastFmException ex)
            {
                // error 6 "the artist you supplied could not be found": happens for some names that come
                // straight from your scrobbles; Last.fm's own spelling correction usually finds them
                if (ex.Code != 6) throw;
                return ArtistPlayCount(artist, user, true);
            }
        }

        long ArtistPlayCount(string artist, string user, bool autocorrect)
        {
            var d = Call("artist.getInfo", new Dictionary<string, string> {
                { "artist", artist }, { "username", user }, { "autocorrect", autocorrect ? "1" : "0" } }, false);
            var n = d.SelectSingleNode("/lfm/artist/stats/userplaycount");
            long c = 0;
            if (n != null) long.TryParse(n.InnerText.Trim(), out c);
            return c;
        }

    }

    // ================================================================ friends listening to the same artist
    class FriendWatch
    {
        readonly Func<Settings> settings;
        readonly Func<Track> nowPlaying;
        readonly Action<Toast> notify;
        DateTime nextCheck = DateTime.UtcNow.AddSeconds(30);
        readonly Dictionary<string, DateTime> lastNotified = new Dictionary<string, DateTime>();
        volatile bool busy;

        public FriendWatch(Func<Settings> s, Func<Track> np, Action<Toast> n) { settings = s; nowPlaying = np; notify = n; }

        public void Tick()
        {
            var st = settings();
            if (busy || !st.FriendsEnabled || !st.IsConfigured || st.UserName == "" || DateTime.UtcNow < nextCheck || LastFmPro.Needed) return;
            var t = nowPlaying();
            if (t == null) return;
            nextCheck = DateTime.UtcNow.AddMinutes(3);
            busy = true;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try { Check(st, t); }
                catch (LastFmException ex) { if (!ex.Transient && ex.Code != LastFmPro.Code) Log.Write("Friends check failed: " + ex.Message); }
                catch (Exception ex) { Log.Write("Friends check error: " + ex.Message); }
                finally { busy = false; }
            });
        }

        static string Norm(string s) { return (s ?? "").Trim().ToLowerInvariant(); }

        void Check(Settings st, Track mine)
        {
            var api = new LastFm(st.ApiKey, st.ApiSecret);
            foreach (var f in FriendFeed.List(api, st.UserName, false).Take(FriendFeed.Max))
            {
                // only ask Last.fm about friends that are due (see FriendFeed); the rest use what's known
                FriendTrack theirs;
                if (FriendFeed.Due(f.Name)) { Thread.Sleep(250); theirs = FriendFeed.Check(api, f.Name); }
                else theirs = FriendFeed.Latest(f.Name);
                if (theirs == null || !theirs.NowPlaying || Norm(theirs.Artist) != Norm(mine.Artist)) continue;

                string key = Norm(f.Name) + "|" + Norm(mine.Artist);
                DateTime last;
                if (lastNotified.TryGetValue(key, out last) && DateTime.UtcNow - last < TimeSpan.FromHours(3)) continue;
                lastNotified[key] = DateTime.UtcNow;

                bool sameSong = Norm(theirs.Name) == Norm(mine.Name);
                string title = f.Name + " is listening to " + theirs.Artist + " too";
                string body = sameSong ? "Even the same song: " + theirs.Name + "." : "They're on " + theirs.Name + " right now.";
                Log.Write("Friend match: " + f.Name + " - " + theirs.Artist + " - " + theirs.Name);
                string profile = "https://www.last.fm/user/" + Uri.EscapeDataString(f.Name);
                string avatar = null;
                try { avatar = api.GetUserImage(f.Name); } catch { }
                notify(new Toast { Title = title, Body = body, Url = profile, Image = avatar, CircleImage = true, Attribution = "Friend on Last.fm" }.Button("Open profile", profile));
            }
        }
    }

    // ================================================================ artist milestones
    // Looks at every new scrobble (Spotify included) since the last check and announces
    // when an artist crosses a multiple of ArtistMilestoneEvery (default 500).
    static class ArtistMilestones
    {
        public static void Check(Settings st, LastFm api, Action<Toast> notify)
        {
            long every = st.ArtistMilestoneEvery;
            if (!st.ArtistMilestonesEnabled || every <= 0) return;
            long now = Engine.Now();
            long to = now - 120;   // give Last.fm's per-artist counts a moment to catch up
            if (st.LastArtistCheck <= 0)
            {
                st.LastArtistCheck = to; st.Save();
                Log.Write("Artist milestones: watching from now on (every " + every + " scrobbles per artist)");
                return;
            }
            if (to <= st.LastArtistCheck) return;

            var scrobbles = api.GetScrobbles(st.UserName, st.LastArtistCheck + 1, to, 5);
            if (scrobbles.Count == 0) { st.LastArtistCheck = to; st.Save(); return; }

            foreach (var g in scrobbles.GroupBy(s => s.Artist))
            {
                var mine = g.OrderBy(s => s.Uts).ToList();
                long count;
                try { count = api.GetArtistPlayCount(g.Key, st.UserName); }
                catch (LastFmException ex)
                {
                    // an artist Last.fm can't look up just gets skipped; it used to stop the whole check,
                    // so the same failure came back every few minutes
                    if (ex.Transient) throw;
                    Diag.Once("artist-missing:" + g.Key.ToLowerInvariant(), "Artist milestones: skipping \"" + g.Key + "\" (Last.fm has no artist page for it)");
                    continue;
                }
                long before = count - mine.Count;
                if (before < 0) continue;
                if (count / every <= before / every) continue;

                long milestone = count / every * every;
                int k = (int)(milestone - before);             // k-th new scrobble hit it
                string which = k >= 1 && k <= mine.Count ? mine[k - 1].Track : null;
                string n = milestone.ToString("N0", CultureInfo.InvariantCulture);
                Log.Write("Artist milestone: " + g.Key + " " + n + (which != null ? " - " + which : ""));
                string page = "https://www.last.fm/user/" + Uri.EscapeDataString(st.UserName) + "/library/music/" + Uri.EscapeDataString(g.Key);
                var hit = k >= 1 && k <= mine.Count ? mine[k - 1] : null;
                notify(new Toast
                {
                    Title = n + " " + g.Key + " scrobbles",
                    Body = which != null ? "Number " + n + " was " + which + (hit != null && hit.Album != "" ? ", from " + hit.Album : "") + "." : "You've scrobbled " + g.Key + " " + n + " times.",
                    Url = page, Image = hit != null ? hit.Image : null, Attribution = "Artist milestone"
                }.Button("Open artist page", page));
                Thread.Sleep(250);
            }
            st.LastArtistCheck = Math.Max(to, scrobbles.Max(s => s.Uts));
            st.Save();
        }
    }
}
