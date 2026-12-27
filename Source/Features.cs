// Persistent scrobble queue, Last.fm milestone notifications and Discord Rich Presence.
// C# 5 (built-in Windows compiler).

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Xml;

namespace ITunesScrobbler
{
    class Pending
    {
        public Track Track;
        public long Timestamp;
        public int Tries, Fails;   // sent on its own and not accepted; the same while other songs were
    }

    // ================================================================ offline queue
    // Every scrobble goes through this queue, which lives in queue.txt next to the exe.
    // It survives being offline, Last.fm outages, crashes, reboots and shutdowns.
    class ScrobbleQueue
    {
        const int MaxAgeSeconds = 14 * 24 * 3600 - 3600;   // Last.fm rejects scrobbles older than 14 days
        readonly object gate = new object();
        readonly List<Pending> items = new List<Pending>();
        volatile bool busy;
        DateTime nextAttempt = DateTime.MinValue;
        int backoffSeconds = 30;
        bool offline;

        public Action<string> SessionProblem;   // "login" or "key" rejected
        public Action<int> Sent;           // n scrobbles accepted

        static string FilePath { get { return Path.Combine(Settings.Dir, "queue.txt"); } }

        public int Count { get { lock (gate) return items.Count; } }
        public bool Offline { get { return offline; } }

        public ScrobbleQueue() { lock (gate) LoadLocked(300); }

        // false = the file is there but can't be read right now. It isn't written either until that worked.
        bool loaded;
        bool LoadLocked(int waitMs)
        {
            if (loaded) return true;
            try
            {
                var lines = SafeFile.Read(FilePath, waitMs) ?? new string[0];
                var added = items.ToList();
                items.Clear();
                foreach (var line in lines)
                {
                    var f = line.Split('\t');
                    if (f.Length < 7) continue;
                    long ts; int dur, num;
                    if (!long.TryParse(f[0], out ts) || !SafeFile.GoodTime(ts)) continue;
                    int.TryParse(f[5], out dur); int.TryParse(f[6], out num);
                    var t = new Track { Artist = f[1], Name = f[2], Album = f[3], AlbumArtist = f[4], Duration = dur, TrackNumber = num };
                    t.Normalize();   // fixes entries queued by older versions
                    items.Add(new Pending { Track = t, Timestamp = ts });
                }
                if (items.Count > 0) Log.Write("Loaded " + items.Count + " queued scrobble(s) from queue.txt");
                items.AddRange(added);
                loaded = true;
            }
            catch (Exception ex) { Diag.Once("queue-load", "Queue can't be read right now, trying again: " + ex.Message); }
            return loaded;
        }

        static string Clean(string s) { return (s ?? "").Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' '); }

        void SaveLocked()
        {
            if (!LoadLocked(100)) return;
            try
            {
                SafeFile.Write(FilePath, items.Select(p => p.Timestamp + "\t" + Clean(p.Track.Artist) + "\t" + Clean(p.Track.Name) + "\t" +
                    Clean(p.Track.Album) + "\t" + Clean(p.Track.AlbumArtist) + "\t" + p.Track.Duration + "\t" + p.Track.TrackNumber).ToArray());
            }
            catch (Exception ex) { Log.Write("Queue save failed: " + ex.Message); }
        }

        static bool SamePlay(Pending a, Pending b) { return a.Timestamp == b.Timestamp && a.Track.Artist == b.Track.Artist && a.Track.Name == b.Track.Name; }

        public void Add(Pending p)
        {
            p.Track.Normalize();
            lock (gate)
            {
                if (items.Any(x => SamePlay(x, p))) return;
                items.Add(p); SaveLocked(); nextAttempt = DateTime.MinValue;
            }
            History.Queued(p);
            Log.Verbose("Queued: " + p.Track);
        }

        // connected again: don't wait for the next attempt
        public void Retry() { nextAttempt = DateTime.MinValue; backoffSeconds = 30; }

        public void Tick(Settings st)
        {
            if (busy || !st.IsConfigured || st.Paused || Steady.Now < nextAttempt || (loaded && Count == 0)) return;
            busy = true;
            var api = new LastFm(st.ApiKey, st.ApiSecret);
            string sk = st.SessionKey;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    bool ok;
                    lock (gate) ok = LoadLocked(100);
                    if (ok) Flush(api, sk); else nextAttempt = Steady.Now.AddSeconds(30);
                }
                catch (Exception ex) { Log.Write("Queue flush error: " + ex.Message); nextAttempt = Steady.Now.AddSeconds(60); }
                finally { busy = false; }
            });
        }

        void Remove(IEnumerable<Pending> done)
        {
            lock (gate) { foreach (var p in done) items.Remove(p); SaveLocked(); }
        }

        void Refuse(Pending p, string why)
        {
            Remove(new[] { p });
            History.Refused(p, why);
        }

        void Flush(LastFm api, string sk)
        {
            while (true)
            {
                List<Pending> batch, tooOld;
                long now = Engine.Now();
                lock (gate)
                {
                    tooOld = items.Where(p => now - p.Timestamp > MaxAgeSeconds).ToList();
                    if (tooOld.Count > 0) { items.RemoveAll(p => tooOld.Contains(p)); SaveLocked(); }
                    batch = items.OrderBy(p => p.Timestamp).Take(50).ToList();
                }
                if (tooOld.Count > 0)
                {
                    History.Refused(tooOld, "older than 14 days");
                    Log.Write("Dropped " + tooOld.Count + " scrobble(s) older than 14 days, Last.fm doesn't accept those: " + string.Join(" | ", tooOld.Take(20).Select(p => p.Track.ToString())) + (tooOld.Count > 20 ? " ..." : ""));
                }
                if (batch.Count == 0) return;

                try { if (!Deliver(api, sk, batch)) return; }
                catch (LastFmException ex)
                {
                    if (Stop(ex) || !OneByOne(api, sk, batch, ex)) return;
                }
            }
        }

        // Sends these songs. False = Last.fm takes no more for now (the rest stays queued).
        bool Deliver(LastFm api, string sk, List<Pending> batch)
        {
            var ignored = api.ScrobbleBatch(batch, sk);
            var done = new List<Pending>();
            for (int i = 0; i < batch.Count; i++)
            {
                string why;
                if (!ignored.TryGetValue(i, out why) || why != LastFm.LimitReached) done.Add(batch[i]);
            }
            Remove(done);
            for (int i = 0; i < batch.Count; i++)
            {
                string why;
                if (!ignored.TryGetValue(i, out why)) History.Sent(batch[i]);
                else if (why != LastFm.LimitReached) History.Refused(batch[i], why);
            }
            backoffSeconds = 30;
            Login.Problem = "";
            if (offline) { offline = false; Log.Write("Last.fm reachable again, sent " + done.Count + " queued scrobble(s)"); }
            if (done.Count > 0)
            {
                Log.Verbose("Scrobbled " + done.Count + ": " + string.Join(" | ", done.Select(p => p.Track.ToString())));
                if (Sent != null) Sent(done.Count);
            }
            if (done.Count == batch.Count) return true;
            Log.Write("Last.fm's daily scrobble limit is reached: " + (batch.Count - done.Count) + " scrobble(s) wait and are tried again every hour");
            nextAttempt = Steady.Now.AddHours(1);
            return false;
        }

        // Errors that aren't about the songs: everything stays queued and is tried again later.
        bool Stop(LastFmException ex)
        {
            if (ex.BadSession || ex.BadKey)
            {
                Log.Write("Scrobbling paused - Last.fm rejected the " + (ex.BadKey ? "API key" : "login") + " (" + ex.Message + ")");
                if (SessionProblem != null) SessionProblem(ex.BadKey ? "key" : "login");
                nextAttempt = Steady.Now.AddMinutes(5);
                return true;
            }
            if (ex.Code == LastFmPro.Code)
            {
                // scrobbling is free for existing keys; if Last.fm ever refuses it, keep the plays instead of dropping them
                Diag.Once("scrobble-pro", "Last.fm refuses scrobbles from this API key (" + ex.Message + "). They stay queued.");
                nextAttempt = Steady.Now.AddHours(1);
                return true;
            }
            if (!ex.Transient) return false;
            Later(ex);
            return true;
        }

        void Later(LastFmException ex)
        {
            if (!offline) { offline = true; Log.Write("Last.fm unreachable (" + ex.Message + "), keeping scrobbles in the queue until it's back"); }
            nextAttempt = Steady.Now.AddSeconds(backoffSeconds);
            backoffSeconds = Math.Min(backoffSeconds * 2, 900);
        }

        // Last.fm didn't take a batch, and it isn't clear why. Each song is sent on its own: only when others get through
        // is it the song's fault. If none does, it's Last.fm (or the key), and nothing is dropped.
        bool OneByOne(LastFm api, string sk, List<Pending> batch, LastFmException first)
        {
            if (batch.Count > 1) Log.Write("Batch rejected (" + first.Code + " " + first.Message + "), sending one at a time");
            var bad = new List<KeyValuePair<Pending, LastFmException>>();
            int sent = 0;
            foreach (var p in batch.OrderBy(x => x.Tries).ThenBy(x => x.Timestamp).ToList())
            {
                try
                {
                    if (!Deliver(api, sk, new List<Pending> { p })) return false;
                    sent++;
                }
                catch (LastFmException ex)
                {
                    if (Stop(ex)) return false;
                    p.Tries++;
                    bad.Add(new KeyValuePair<Pending, LastFmException>(p, ex));
                    if (sent > 0 || bad.Count < 5) continue;
                    // five in a row: does anything get through at all? The newest song outside this batch decides.
                    Pending other;
                    lock (gate) other = items.Where(x => !batch.Contains(x)).OrderByDescending(x => x.Timestamp).FirstOrDefault();
                    if (other == null) break;
                    try { if (!Deliver(api, sk, new List<Pending> { other })) return false; sent++; }
                    catch (LastFmException ex2) { if (Stop(ex2)) return false; break; }
                }
            }
            if (sent == 0)
            {
                var ex = bad[0].Value;
                if (bad.All(b => b.Key.Fails > 0))
                {
                    // only songs are left that failed while others got through: nothing is wrong with Last.fm or the key
                    nextAttempt = Steady.Now.AddMinutes(30);
                    return false;
                }
                if (ex.Code == 13 && SessionProblem != null) SessionProblem("key");   // the shared secret is wrong
                Later(ex);
                return false;
            }
            bool left = false;
            foreach (var b in bad)
            {
                if (!b.Value.BadSong && ++b.Key.Fails < 3) { left = true; continue; }
                Log.Write("Dropped (Last.fm error " + b.Value.Code + " " + b.Value.Message + "): " + b.Key.Track);
                Refuse(b.Key, b.Value.Message.ToLowerInvariant());
            }
            if (left) nextAttempt = Steady.Now.AddSeconds(60);
            return !left;
        }
    }

    // ================================================================ milestones
    // Checks your total Last.fm scrobble count (so Spotify & co. count too) and shows a
    // Windows notification at every multiple of MilestoneEvery (default 5000).
    class Milestones
    {
        readonly Func<Settings> settings;
        readonly Action<Toast> notify;
        DateTime nextCheck = Steady.Now.AddSeconds(20);
        volatile bool busy;

        public Milestones(Func<Settings> s, Action<Toast> notifyCb) { settings = s; notify = notifyCb; }

        // after one of our own scrobbles, check sooner
        volatile bool fresh = true;   // something new was scrobbled since the last check (true at start: catch up once)
        public void Soon() { fresh = true; var t = Steady.Now.AddSeconds(15); if (t < nextCheck) nextCheck = t; }

        public void Tick()
        {
            var st = settings();
            if (busy || !st.IsConfigured || st.UserName == "" || Steady.Now < nextCheck) return;
            if (LastFmPro.Needed && !fresh) return;   // this PC's count only changes when this PC scrobbles
            if (!(st.MilestonesEnabled && st.MilestoneEvery > 0) && !(st.ArtistMilestonesEnabled && st.ArtistMilestoneEvery > 0)) return;
            nextCheck = Steady.Now.AddMinutes(3);
            busy = true;
            fresh = false;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try { Check(st); }
                catch (LastFmException ex)
                {
                    if (ex.Code == LastFmPro.Code) CheckLocal(st);
                    else if (!ex.Transient) Log.Write("Milestone check failed: " + ex.Message);
                }
                catch (Exception ex) { Log.Write("Milestone check error: " + ex.Message); }
                finally { busy = false; }
            });
        }

        static string N(long n) { return n.ToString("N0", CultureInfo.InvariantCulture); }

        // Switched on again, or another step chosen: count from now on instead of announcing what was passed meanwhile.
        public static void StartOver(Settings st, bool total, bool artists)
        {
            if (total) st.LastMilestone = -1;
            if (artists) st.LastArtistCheck = 0;
            if ((total || artists) && LocalPlays.Loaded) st.LocalMilestoneAt = LocalPlays.All().Count;
        }

        // Without Last.fm Pro: the same milestones, counted from the plays saved on this PC (and named as such).
        void CheckLocal(Settings st)
        {
            var plays = LocalPlays.All();
            if (!LocalPlays.Loaded) return;   // the file can't be read right now
            if (st.LocalMilestoneAt < 0 || st.LocalMilestoneAt > plays.Count) { st.LocalMilestoneAt = plays.Count; st.Save(); return; }
            if (st.LocalMilestoneAt == plays.Count) return;
            var perArtist = new Dictionary<string, long>();
            string profile = "https://www.last.fm/user/" + Uri.EscapeDataString(st.UserName);
            for (int i = 0; i < plays.Count; i++)
            {
                var p = plays[i];
                string a = p.Artist.ToLowerInvariant();
                long mine; perArtist.TryGetValue(a, out mine);
                perArtist[a] = ++mine;
                if (i < st.LocalMilestoneAt) continue;

                long total = i + 1;
                string cover = Covers.SavedUrl(new Track { Artist = p.Artist, Name = p.Track, Album = p.Album });
                if (st.ArtistMilestonesEnabled && st.ArtistMilestoneEvery > 0 && mine % st.ArtistMilestoneEvery == 0)
                {
                    Log.Write("Artist milestone (this PC): " + p.Artist + " " + N(mine) + " - " + p.Track);
                    string page = profile + "/library/music/" + Uri.EscapeDataString(p.Artist);
                    notify(new Toast
                    {
                        Title = N(mine) + " " + p.Artist + " scrobbles from this PC", Body = "Number " + N(mine) + " was " + p.Track + (p.Album != "" ? ", from " + p.Album : "") + ".",
                        Url = page, Image = cover, Attribution = "Artist milestone"
                    }.Button("Open artist page", page));
                }
                if (st.MilestonesEnabled && st.MilestoneEvery > 0 && total % st.MilestoneEvery == 0)
                {
                    Log.Write("Milestone reached (this PC): " + N(total) + " - " + p.Artist + " - " + p.Track);
                    notify(new Toast
                    {
                        Title = N(total) + " scrobbles from this PC!", Body = "Number " + N(total) + " was " + p.Artist + " – " + p.Track + ".",
                        Url = profile, Image = cover, Hero = ToastSender.MilestoneHero(total), Attribution = "Milestone", DismissButton = true
                    }.Button("View on Last.fm", profile));
                }
            }
            st.LocalMilestoneAt = plays.Count; st.Save();
        }

        void Check(Settings st)
        {
            var api = new LastFm(st.ApiKey, st.ApiSecret);
            try { ArtistMilestones.Check(st, api, notify); }
            catch (LastFmException ex)
            {
                if (ex.Code == LastFmPro.Code) throw;   // count this PC's plays instead
                if (!ex.Transient) Log.Write("Artist milestone check failed: " + ex.Message);
            }
            if (!st.MilestonesEnabled || st.MilestoneEvery <= 0) return;
            long count = api.GetPlayCount(st.UserName);
            long every = st.MilestoneEvery;
            long reached = count / every * every;

            if (st.LastMilestone < 0)
            {
                // first run: remember where you are, don't celebrate old milestones
                st.LastMilestone = reached; st.Save();
                Log.Write("Milestones: " + N(count) + " scrobbles so far, next notification at " + N(reached + every));
                return;
            }
            if (reached <= st.LastMilestone || reached == 0) return;

            string which = null, cover = null;
            try { which = api.GetScrobbleNumber(st.UserName, reached, out cover); } catch (Exception ex) { Log.Write("Couldn't look up milestone track: " + ex.Message); }

            st.LastMilestone = reached; st.Save();
            string title = N(reached) + " scrobbles!";
            string body = which != null
                ? "Your " + N(reached) + "th scrobble was " + which + "."
                : "You just passed " + N(reached) + " scrobbles on Last.fm.";
            Log.Write("Milestone reached: " + N(reached) + (which != null ? " - " + which : ""));
            string profile = "https://www.last.fm/user/" + Uri.EscapeDataString(st.UserName);
            var t = new Toast { Title = title, Body = body, Url = profile, Image = cover, Hero = ToastSender.MilestoneHero(reached), Attribution = "Last.fm milestone", DismissButton = true };
            notify(t.Button("View on Last.fm", profile));
        }
    }

    // ================================================================ Discord Rich Presence
    // Talks to the Discord desktop app over its local IPC pipe. Shows "Listening to <your app's name>"
    // with title, artist, album art and a progress bar. Only for what this app tracks (Apple Music / iTunes).
    class DiscordPresence
    {
        class Desired { public Track Track; public bool Playing; public long StartMs; }

        readonly object gate = new object();
        readonly AutoResetEvent wake = new AutoResetEvent(false);
        readonly Dictionary<string, string> artCache = new Dictionary<string, string>();
        Desired desired = new Desired();
        Desired sent;
        bool dirty;
        string clientId = "";
        volatile bool stopping;

        NamedPipeClientStream pipe;
        string connectedId;
        readonly object writeGate = new object();
        DateTime nextConnect = DateTime.MinValue;
        readonly ManualResetEvent ready = new ManualResetEvent(false);
        string apiKey = "", apiSecret = "";
        bool upload;   // Settings: covers nobody else has may be uploaded
        readonly HashSet<string> notFound = new HashSet<string>();   // searched everywhere already (guarded by artCache)
        public static string StatusText = "off";

        public DiscordPresence()
        {
            var th = new Thread(Worker) { IsBackground = true, Name = "Discord" };
            th.Start();
        }

        static long NowMs() { return (long)(DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalMilliseconds; }

        // Called from the UI thread every poll.
        public void Update(Settings st, Track t, bool playing, int position)
        {
            string id = st.DiscordEnabled ? (st.DiscordClientId ?? "").Trim() : "";
            bool show = id != "" && t != null && playing;
            long start = show ? NowMs() - position * 1000L : 0;
            lock (gate)
            {
                apiKey = st.ApiKey; apiSecret = st.ApiSecret;
                bool switched = upload != st.UploadCovers;
                upload = st.UploadCovers;
                if (switched) lock (artCache) foreach (var k in artCache.Where(kv => kv.Value == null).Select(kv => kv.Key).ToList()) artCache.Remove(k);
                bool changed = id != clientId || (switched && show)
                    || show != (desired.Track != null && desired.Playing)
                    || (show && (desired.Track == null || desired.Track.Id != t.Id || Math.Abs(desired.StartMs - start) > 5000));
                if (!changed) return;
                clientId = id;
                desired = new Desired { Track = show ? t : null, Playing = show, StartMs = start };
                dirty = true;
            }
            wake.Set();
        }

        // Apple Music's own cover was read: if the song on show has no cover yet, look again (now it can be uploaded)
        public void CoverReady(Track t)
        {
            lock (gate)
            {
                if (!upload || desired.Track == null || ArtKey(desired.Track) != ArtKey(t)) return;
                lock (artCache)
                {
                    string cur;
                    if (artCache.TryGetValue(ArtKey(t), out cur) && cur != null) return;
                    artCache.Remove(ArtKey(t));
                }
                desired = new Desired { Track = desired.Track, Playing = desired.Playing, StartMs = desired.StartMs };   // a new object: not "sent" yet
                dirty = true;
            }
            wake.Set();
        }

        static string ArtKey(Track t) { return (t.Artist + "|" + t.Album + "|" + t.Name).ToLowerInvariant(); }

        public void Shutdown()
        {
            stopping = true;
            try { if (pipe != null && pipe.IsConnected) Send(1, ClearJson()); } catch { }
            Disconnect();
        }

        void Worker()
        {
            while (!stopping)
            {
                wake.WaitOne(15000);
                Desired want; string id;
                lock (gate) { if (!dirty) continue; want = desired; id = clientId; }

                try
                {
                    if (id == "")
                    {
                        if (pipe != null) { try { Send(1, ClearJson()); } catch { } Disconnect(); }
                        StatusText = "off";
                        lock (gate) { if (desired == want) dirty = false; }
                        continue;
                    }
                    if (pipe == null || !pipe.IsConnected || connectedId != id)
                    {
                        if (Steady.Now < nextConnect) continue;
                        Disconnect();
                        if (!Connect(id)) { nextConnect = Steady.Now.AddSeconds(20); continue; }
                    }

                    string json;
                    if (want.Track == null) json = ClearJson();
                    else json = ActivityJson(want.Track, want.StartMs, ArtFor(want.Track));
                    Send(1, json);
                    sent = want;
                    StatusText = want.Track == null ? "connected (nothing playing)" : "showing " + want.Track;
                    lock (gate) { if (desired == want) dirty = false; }
                }
                catch (Exception ex)
                {
                    Diag.Once("discord:" + ex.GetType().Name, "Discord update failed: " + ex.Message);
                    Disconnect();
                    nextConnect = Steady.Now.AddSeconds(20);
                }
            }
        }

        bool Connect(string id)
        {
            for (int i = 0; i < 10; i++)
            {
                NamedPipeClientStream p = null;
                try
                {
                    // Asynchronous mode is required: with a synchronous handle Windows serialises I/O,
                    // so the pending read in ReadLoop would block every write (presence never updates).
                    p = new NamedPipeClientStream(".", "discord-ipc-" + i, PipeDirection.InOut, PipeOptions.Asynchronous);
                    p.Connect(300);
                    pipe = p;
                    connectedId = id;
                    ready.Reset();
                    var reader = new Thread(() => ReadLoop(p)) { IsBackground = true, Name = "DiscordRead" };
                    reader.Start();
                    Send(0, "{\"v\":1,\"client_id\":" + J(id) + "}");
                    if (!ready.WaitOne(5000) || pipe != p)
                    {
                        Log.Write("Discord didn't accept the connection (check the Application ID in Settings).");
                        StatusText = "rejected - check the Application ID";
                        Disconnect();
                        return false;
                    }
                    Log.Write("Connected to Discord (pipe " + i + ")");
                    StatusText = "connected";
                    return true;
                }
                catch (TimeoutException) { Drop(p); }
                catch (IOException) { Drop(p); }
                catch (Exception ex) { Drop(p); Diag.Once("discord-connect", "Discord connect error: " + ex.Message); }
            }
            Diag.Once("discord-notrunning", "Discord desktop app not found (it has to be running for Rich Presence).");
            StatusText = "Discord app not found";
            return false;
        }

        void Drop(NamedPipeClientStream p)
        {
            if (p == null) return;
            if (pipe == p) { pipe = null; connectedId = null; }
            try { p.Dispose(); } catch { }
        }

        void Disconnect()
        {
            var p = pipe;
            pipe = null; connectedId = null; sent = null;
            if (p != null) try { p.Dispose(); } catch { }
            lock (gate) { if (desired.Track != null || clientId != "") dirty = true; }
        }

        void Send(int opcode, string json)
        {
            var p = pipe;
            if (p == null) throw new IOException("not connected");
            byte[] body = Encoding.UTF8.GetBytes(json);
            var frame = new byte[8 + body.Length];
            BitConverter.GetBytes(opcode).CopyTo(frame, 0);
            BitConverter.GetBytes(body.Length).CopyTo(frame, 4);
            body.CopyTo(frame, 8);
            lock (writeGate) { p.Write(frame, 0, frame.Length); p.Flush(); }
        }

        // Reads (and mostly discards) Discord's replies so the pipe never fills up; logs errors.
        void ReadLoop(NamedPipeClientStream p)
        {
            var header = new byte[8];
            try
            {
                while (p.IsConnected && !stopping)
                {
                    if (!ReadExact(p, header, 8)) break;
                    int op = BitConverter.ToInt32(header, 0), len = BitConverter.ToInt32(header, 4);
                    if (len < 0 || len > 1 << 20) break;
                    var body = new byte[len];
                    if (!ReadExact(p, body, len)) break;
                    string json = Encoding.UTF8.GetString(body);
                    if (op == 2) { Log.Write("Discord closed the connection: " + json); break; }   // e.g. invalid Application ID
                    if (json.Contains("\"evt\":\"READY\"")) { ready.Set(); continue; }
                    if (op == 3) { try { Send(4, json); } catch { } continue; }                    // ping -> pong
                    if (json.Contains("\"evt\":\"ERROR\"")) { Log.Write("Discord rejected the update: " + json); StatusText = "error - see log"; }
                }
            }
            catch { }
            if (pipe == p) { Disconnect(); wake.Set(); }
        }

        static bool ReadExact(Stream s, byte[] buf, int n)
        {
            int got = 0;
            while (got < n) { int r = s.Read(buf, got, n - got); if (r <= 0) return false; got += r; }
            return true;
        }

        // ---- JSON
        static string J(string s)
        {
            var sb = new StringBuilder("\"");
            foreach (char c in s ?? "")
            {
                if (c == '"' || c == '\\') sb.Append('\\').Append(c);
                else if (c < 0x20) sb.AppendFormat("\\u{0:x4}", (int)c);
                else sb.Append(c);
            }
            return sb.Append('"').ToString();
        }

        // Discord wants 2..128 characters
        static string Fit(string s)
        {
            s = (s ?? "").Trim();
            if (s.Length > 128) s = s.Substring(0, 127) + "…";
            while (s.Length < 2) s += "⠀";
            return s;
        }

        static string Nonce() { return Guid.NewGuid().ToString(); }
        static int Pid() { using (var p = Process.GetCurrentProcess()) return p.Id; }

        static string ClearJson()
        {
            return "{\"cmd\":\"SET_ACTIVITY\",\"args\":{\"pid\":" + Pid() + "},\"nonce\":" + J(Nonce()) + "}";
        }

        static string ActivityJson(Track t, long startMs, string art)
        {
            var sb = new StringBuilder();
            sb.Append("{\"cmd\":\"SET_ACTIVITY\",\"args\":{\"pid\":").Append(Pid()).Append(",\"activity\":{");
            sb.Append("\"type\":2,");   // "Listening to"
            sb.Append("\"details\":").Append(J(Fit(t.Name))).Append(',');
            sb.Append("\"state\":").Append(J(Fit("by " + t.Artist))).Append(',');
            sb.Append("\"timestamps\":{\"start\":").Append(startMs);
            if (t.Duration > 0) sb.Append(",\"end\":").Append(startMs + t.Duration * 1000L);
            sb.Append('}');
            if (art != null)
            {
                sb.Append(",\"assets\":{\"large_image\":").Append(J(art));
                if (!string.IsNullOrEmpty(t.Album)) sb.Append(",\"large_text\":").Append(J(Fit(t.Album)));
                sb.Append('}');
            }
            sb.Append("}},\"nonce\":").Append(J(Nonce())).Append('}');
            return sb.ToString();
        }

        // ---- album art: a link saved earlier, then Last.fm (album, then track), then Apple's catalogue, then
        // (if allowed in Settings) Apple Music's own picture, uploaded once per album.
        // Since 1 Dec 2026 Last.fm answers lookups only when the API key's owner has Last.fm Pro (error 33).
        string ArtFor(Track t)
        {
            string key = ArtKey(t);
            bool searched;
            lock (artCache) { string cached; if (artCache.TryGetValue(key, out cached)) return cached; searched = notFound.Contains(key); }

            string url = Covers.SavedForDiscord(t);
            string k, sec; bool mayUpload;
            lock (gate) { k = apiKey; sec = apiSecret; mayUpload = upload; }
            if (url == null && !searched && k != "")
            {
                string how = "";
                try { url = new LastFm(k, sec).GetAlbumArt(t, out how); }
                catch (Exception ex) { how = "Last.fm lookup failed: " + ex.Message; }
                if (url != null) Log.Verbose("Album art for " + t + ": " + how + " -> " + url);
                else Log.Verbose("No Last.fm cover for " + t + " (artist '" + t.Artist + "', album '" + t.Album + "', album artist '" + t.AlbumArtist + "'): " + how);
            }
            if (url == null && !searched)
            {
                url = AppleArt(t, out searched);
                if (url != null) Log.Verbose("Album art for " + t + ": Apple catalogue -> " + url);
            }

            if (url == null && searched && mayUpload)   // not when a search only failed (offline etc.)
            {
                var jpg = LocalArt.JpegFor(t);
                if (jpg != null) url = CoverUpload.Send(jpg, t.Artist + " - " + (t.Album != "" ? t.Album : t.Name));
            }

            lock (artCache)
            {
                if (artCache.Count > 500) { artCache.Clear(); notFound.Clear(); }
                artCache[key] = url;
                if (url == null && searched) notFound.Add(key);
            }
            Covers.Remember(t, url);   // the history window can reuse it
            return url;
        }

        internal static string AppleArt(Track t) { bool ok; return AppleArt(t, out ok); }

        // answered = Apple was reachable, so null really means "not in the catalogue"
        static string AppleArt(Track t, out bool answered)
        {
            answered = false;
            try
            {
                string url = null;
                if (!string.IsNullOrEmpty(t.Album)) url = PickArt(AppleSearch("album", t.Artist + " " + t.Album), t);
                if (url == null) url = PickArt(AppleSearch("song", t.Artist + " " + t.Name), t);
                answered = true;
                return url;
            }
            catch (Exception ex) { Diag.Once("art", "Apple album art lookup failed: " + ex.Message); }
            return null;
        }

        static string AppleSearch(string entity, string term)
        {
            using (var wc = new WebClient())
            {
                wc.Encoding = Encoding.UTF8;
                wc.Headers[HttpRequestHeader.UserAgent] = "VsLastfmScrobbler/2.0";
                return wc.DownloadString("https://itunes.apple.com/search?media=music&limit=25&entity=" + entity +
                    "&country=" + RegionInfo.CurrentRegion.TwoLetterISORegionName.ToLowerInvariant() + "&term=" + Uri.EscapeDataString(term));
            }
        }

        // The cover of the search result that really is this album; the first result often is another edition or
        // something else entirely. Best: album name and artist match. Then: album name matches apart from
        // "- Single" / "- EP". Last: the same song by the same artist on another release. Otherwise nothing.
        internal static string PickArt(string json, Track t)
        {
            string best = null; int bestScore = 0;
            foreach (Match m in Regex.Matches(json, "\\{(?:[^{}\"]|\"(?:\\\\.|[^\"\\\\])*\")*\\}"))
            {
                string r = m.Value, art = Field(r, "artworkUrl100");
                if (art == "") continue;
                string artist = Field(r, "artistName"), album = Field(r, "collectionName"), song = Field(r, "trackName");
                bool byArtist = SameArtist(artist, t.Artist) || SameArtist(artist, t.AlbumArtist) || SameArtist(Field(r, "collectionArtistName"), t.AlbumArtist);
                if (!byArtist) continue;
                int score = 0;
                if (!string.IsNullOrEmpty(t.Album) && Plain(album) == Plain(t.Album)) score = 3;
                else if (!string.IsNullOrEmpty(t.Album) && Plain(NoSuffix(album)) == Plain(NoSuffix(t.Album))) score = 2;
                else if (song != "" && Plain(song) == Plain(t.Name)) score = 1;
                if (score > bestScore) { bestScore = score; best = art; }
            }
            return best == null ? null : best.Replace("100x100bb", "512x512bb");
        }

        static string Field(string obj, string name)
        {
            var m = Regex.Match(obj, "\"" + name + "\"\\s*:\\s*\"((?:\\\\.|[^\"\\\\])*)\"");
            return m.Success ? Regex.Unescape(m.Groups[1].Value) : "";
        }

        static string NoSuffix(string s) { return Regex.Replace(s ?? "", "\\s+-\\s+(single|ep)\\s*$", "", RegexOptions.IgnoreCase); }

        // letters and digits only, so punctuation and quote styles don't matter (names made of symbols stay as they are)
        static string Plain(string s)
        {
            s = (s ?? "").Trim().ToLowerInvariant();
            string p = string.Concat(s.Where(char.IsLetterOrDigit));
            return p != "" ? p : s;
        }

        // "Artist" also matches "Artist & Someone" and "Someone, Artist", but not "Artistic"
        static bool SameArtist(string a, string b)
        {
            if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b)) return false;
            if (Plain(a) == Plain(b)) return true;
            var split = new Regex("\\s*(?:,|&|\\+|\\bfeat\\.?|\\bfeaturing\\b|\\bwith\\b|\\bx\\b)\\s*", RegexOptions.IgnoreCase);
            return split.Split(a).Any(x => Plain(x) != "" && Plain(x) == Plain(b)) || split.Split(b).Any(x => Plain(x) != "" && Plain(x) == Plain(a));
        }
    }
}
