// Scrobble history (store + window) and the log viewer window. Green terminal look.
// C# 5 (built-in Windows compiler).

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace ITunesScrobbler
{
    // ================================================================ history store (Data\history.txt)
    class HistoryEntry
    {
        public long Timestamp;            // when it was played (unix)
        public string Status = "queued";  // queued | sent | refused
        public string Reason = "";
        public string Artist = "", Track = "", Album = "";
        public int Duration;
        public string Key { get { return Timestamp + "|" + Artist.ToLowerInvariant() + "|" + Track.ToLowerInvariant(); } }
        public DateTime Local { get { return new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(Timestamp).ToLocalTime(); } }
    }

    static class History
    {
        const int Keep = 200;
        static readonly object gate = new object();
        static List<HistoryEntry> items;
        public static event Action Changed;

        static string FilePath { get { return Path.Combine(Settings.Dir, "history.txt"); } }
        static string Clean(string s) { return (s ?? "").Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' '); }

        static void Load()
        {
            if (items != null) return;
            items = new List<HistoryEntry>();
            try
            {
                if (!File.Exists(FilePath)) return;
                foreach (var line in File.ReadAllLines(FilePath, Encoding.UTF8))
                {
                    var f = line.Split('\t');
                    if (f.Length < 7) continue;
                    long ts; int dur;
                    if (!long.TryParse(f[0], out ts)) continue;
                    int.TryParse(f[6], out dur);
                    items.Add(new HistoryEntry { Timestamp = ts, Status = f[1], Reason = f[2], Artist = f[3], Track = f[4], Album = f[5], Duration = dur });
                }
            }
            catch (Exception ex) { Log.Write("History load failed: " + ex.Message); }
        }

        static void Save()
        {
            try
            {
                if (items.Count > Keep) items = items.OrderByDescending(e => e.Timestamp).Take(Keep).ToList();
                File.WriteAllLines(FilePath, items.Select(e => e.Timestamp + "\t" + e.Status + "\t" + Clean(e.Reason) + "\t" + Clean(e.Artist) + "\t" +
                    Clean(e.Track) + "\t" + Clean(e.Album) + "\t" + e.Duration).ToArray(), new UTF8Encoding(false));
            }
            catch (Exception ex) { Log.Write("History save failed: " + ex.Message); }
        }

        static void Set(Pending p, string status, string reason)
        {
            var e = new HistoryEntry { Timestamp = p.Timestamp, Status = status, Reason = reason ?? "", Artist = p.Track.Artist, Track = p.Track.Name, Album = p.Track.Album, Duration = p.Track.Duration };
            lock (gate)
            {
                Load();
                items.RemoveAll(x => x.Key == e.Key);
                items.Add(e);
                Save();
            }
            var h = Changed; if (h != null) try { h(); } catch { }
            if (status == "queued") Covers.Prefetch(e);
        }

        public static void Queued(Pending p) { Set(p, "queued", ""); }
        public static void Sent(Pending p)
        {
            Set(p, "sent", "");
            LocalPlays.Add(new HistoryEntry { Timestamp = p.Timestamp, Status = "sent", Artist = p.Track.Artist, Track = p.Track.Name, Album = p.Track.Album, Duration = p.Track.Duration });
        }
        public static void Refused(Pending p, string reason) { Set(p, "refused", reason); }

        public static List<HistoryEntry> Recent(int n)
        {
            lock (gate) { Load(); return items.OrderByDescending(e => e.Timestamp).Take(n).ToList(); }
        }
    }

    // ================================================================ cover thumbnails for the history window
    // Covers aren't known when a song is scrobbled, so they're looked up in the background (Last.fm first,
    // Apple's catalogue as a fallback) and kept as small PNGs in Data\cache\covers\. Data\covers.txt remembers
    // which cover belongs to which album, including "none found" (tried again after a week).
    static class Covers
    {
        static readonly object gate = new object();
        static Dictionary<string, string> urls;                               // key -> url, or "-<unix>" = none found then
        static readonly Dictionary<string, Image> thumbs = new Dictionary<string, Image>();   // null = no cover
        static readonly Dictionary<string, DateTime> failedAt = new Dictionary<string, DateTime>();
        static readonly Queue<KeyValuePair<string, Track>> todo = new Queue<KeyValuePair<string, Track>>();
        static readonly HashSet<string> queued = new HashSet<string>();
        static readonly AutoResetEvent wake = new AutoResetEvent(false);
        static Thread worker;
        static Func<Settings> settings;
        const int ThumbPx = 96;   // sharp enough for the hover card's bigger cover too

        public static event Action Ready;   // a thumbnail arrived (raised on a background thread)

        static string Dir { get { return Path.Combine(Path.Combine(Settings.Dir, "cache"), "covers"); } }
        static string MapPath { get { return Path.Combine(Settings.Dir, "covers.txt"); } }

        // First line of covers.txt. In lists without it (4.2.1 and older) the covers from Apple's catalogue were simply
        // the first search result, often a wrong one: those, and "none found" notes, are looked up again once.
        // Covers from Last.fm are kept: without Last.fm Pro they can't be fetched again.
        const string MapVersion = "#v2";

        public static void Init(Func<Settings> s)
        {
            settings = s;
            try
            {
                if (!File.Exists(MapPath) || File.ReadLines(MapPath, Encoding.UTF8).FirstOrDefault() == MapVersion) return;
                lock (gate)
                {
                    LoadMap();
                    foreach (var k in urls.Where(kv => !IsLastFm(kv.Value)).Select(kv => kv.Key).ToList())
                    {
                        urls.Remove(k);
                        try { File.Delete(Path.Combine(Dir, FileFor(k))); } catch { }
                    }
                    SaveMap();
                }
            }
            catch (Exception ex) { Log.Write("Cover list update failed: " + ex.Message); }
        }

        static bool IsLastFm(string url) { return url.IndexOf("lastfm", StringComparison.OrdinalIgnoreCase) >= 0; }

        // the cover link saved for this album that needs no new search: from Last.fm or uploaded earlier. Or null.
        public static string SavedForDiscord(Track t)
        {
            string url;
            lock (gate) { LoadMap(); return urls.TryGetValue(Key(t), out url) && (IsLastFm(url) || CoverUpload.IsOurs(url)) ? url : null; }
        }

        // Apple Music's own picture for this album: beats anything found on the web
        static readonly HashSet<string> local = new HashSet<string>();
        public static void SetLocal(Track t, byte[] data)
        {
            string k = Key(t);
            SaveThumb(k, data);
            lock (gate) { local.Add(k); thumbs.Remove(k); }
            var h = Ready; if (h != null) try { h(); } catch { }
        }

        static void SaveThumb(string k, byte[] data)
        {
            Directory.CreateDirectory(Dir);
            using (var ms = new MemoryStream(data))
            using (var src = new Bitmap(ms))
            using (var small = LocalArt.Square(src, ThumbPx))
                small.Save(Path.Combine(Dir, FileFor(k)), ImageFormat.Png);
        }

        // the saved cover address for this album, wherever it came from; null if there's none
        public static string SavedUrl(Track t)
        {
            string url;
            lock (gate) { LoadMap(); return urls.TryGetValue(Key(t), out url) && !url.StartsWith("-") ? url : null; }
        }

        // one cover per album (per song when there's no album); same cleanup as scrobbling uses
        internal static string Key(Track t)
        {
            var c = new Track { Artist = t.Artist, Name = t.Name, Album = t.Album };
            c.Normalize();
            return (c.Artist + "\t" + (c.Album != "" ? c.Album : "#" + c.Name)).ToLowerInvariant();
        }

        static Track TrackOf(HistoryEntry e) { return new Track { Artist = e.Artist, Name = e.Track, Album = e.Album }; }

        static string FileFor(string key)
        {
            using (var md5 = MD5.Create())
                return string.Concat(md5.ComputeHash(Encoding.UTF8.GetBytes(key)).Take(10).Select(b => b.ToString("x2"))) + ".png";
        }

        static void LoadMap()
        {
            if (urls != null) return;
            urls = new Dictionary<string, string>();
            try
            {
                if (File.Exists(MapPath))
                    foreach (var line in File.ReadAllLines(MapPath, Encoding.UTF8))
                    {
                        var f = line.Split(new[] { '\t' }, 2);   // url, then the key (which has a tab in it)
                        if (f.Length == 2 && f[0] != "") urls[f[1]] = f[0];
                    }
            }
            catch (Exception ex) { Log.Write("Cover list load failed: " + ex.Message); }
        }

        static void SaveMap()
        {
            try
            {
                if (urls.Count > 4000) urls = urls.Skip(urls.Count - 3000).ToDictionary(kv => kv.Key, kv => kv.Value);
                File.WriteAllLines(MapPath, new[] { MapVersion }.Concat(urls.Select(kv => kv.Value + "\t" + kv.Key.Replace('\r', ' ').Replace('\n', ' '))).ToArray(), new UTF8Encoding(false));
            }
            catch (Exception ex) { Log.Write("Cover list save failed: " + ex.Message); }
        }

        // a cover found elsewhere (Discord Rich Presence looks one up for every song it shows)
        public static void Remember(Track t, string url)
        {
            if (string.IsNullOrEmpty(url) || t == null) return;
            string k = Key(t);
            lock (gate)
            {
                LoadMap();
                string cur;
                if (urls.TryGetValue(k, out cur) && cur == url) return;
                urls[k] = url;
                SaveMap();
            }
        }

        // start fetching right away (called when a song is scrobbled) so the history has it ready
        public static void Prefetch(HistoryEntry e)
        {
            var t = TrackOf(e);
            string k = Key(t);
            lock (gate)
            {
                if (thumbs.ContainsKey(k) || File.Exists(Path.Combine(Dir, FileFor(k)))) return;
                Enqueue(k, t);
            }
        }

        // the thumbnail for a history row; null while it's on its way (Ready fires) or when there's none
        public static Image Thumb(HistoryEntry e) { return ThumbFor(TrackOf(e)); }

        // same for any song (the hover card's now playing)
        public static Image ThumbFor(Track track)
        {
            if (track == null) return null;
            var t = new Track { Artist = track.Artist, Name = track.Name, Album = track.Album };
            string k = Key(t);
            lock (gate)
            {
                Image img;
                if (thumbs.TryGetValue(k, out img)) return img;
                string file = Path.Combine(Dir, FileFor(k));
                if (File.Exists(file))
                {
                    try
                    {
                        using (var fs = File.OpenRead(file)) using (var tmp = Image.FromStream(fs)) img = new Bitmap(tmp);   // copy: don't keep the file locked
                    }
                    catch { img = null; }
                    if (thumbs.Count > 120) thumbs.Clear();   // they're on disk: no need to keep every cover ever shown in memory
                    thumbs[k] = img;
                    return img;
                }
                Enqueue(k, t);
                return null;
            }
        }

        // caller holds the lock
        static void Enqueue(string k, Track t)
        {
            DateTime failed;
            if (failedAt.TryGetValue(k, out failed) && DateTime.UtcNow - failed < TimeSpan.FromMinutes(10)) return;   // offline etc.: not every repaint
            if (!queued.Add(k)) return;
            todo.Enqueue(new KeyValuePair<string, Track>(k, t));
            if (worker == null)
            {
                worker = new Thread(Work) { IsBackground = true, Name = "Covers", Priority = ThreadPriority.BelowNormal };
                worker.Start();
            }
            wake.Set();
        }

        static void Work()
        {
            while (true)
            {
                wake.WaitOne(60000);
                while (true)
                {
                    KeyValuePair<string, Track> job;
                    lock (gate) { if (todo.Count == 0) break; job = todo.Dequeue(); }
                    bool changed = false;
                    try { changed = Fetch(job.Key, job.Value); }
                    catch (Exception ex)
                    {
                        lock (gate) failedAt[job.Key] = DateTime.UtcNow;
                        Log.Verbose("Cover for " + job.Value + " not fetched: " + ex.Message);
                    }
                    finally { lock (gate) queued.Remove(job.Key); }
                    if (changed) { var h = Ready; if (h != null) try { h(); } catch { } }
                    Thread.Sleep(200);   // gentle on Last.fm
                }
            }
        }

        // true when something new can be drawn (a thumbnail, or the news that there is none)
        static bool Fetch(string k, Track t)
        {
            string url;
            bool known;
            lock (gate) { if (local.Contains(k)) return false; LoadMap(); known = urls.TryGetValue(k, out url); }

            if (known && url.StartsWith("-"))
            {
                long when;
                if (long.TryParse(url.Substring(1), out when) && Engine.Now() - when < 7 * 86400)
                {
                    lock (gate) thumbs[k] = null;
                    return true;
                }
                known = false;   // a week has passed: try again
            }
            if (!known)
            {
                url = null;
                var st = settings != null ? settings() : null;
                if (st != null && st.ApiKey != "")
                {
                    string how;
                    try { url = new LastFm(st.ApiKey, st.ApiSecret).GetAlbumArt(t, out how); }
                    catch (LastFmException ex) { if (ex.Transient) throw; }
                }
                if (url == null) url = DiscordPresence.AppleArt(t);
                lock (gate) { urls[k] = url ?? ("-" + Engine.Now()); SaveMap(); }
                if (url == null) { lock (gate) if (!local.Contains(k)) thumbs[k] = null; return true; }
            }

            byte[] data;
            using (var wc = new WebClient())
            {
                wc.Headers[HttpRequestHeader.UserAgent] = "VsLastfmScrobbler/3";
                data = wc.DownloadData(url);
            }
            lock (gate) if (local.Contains(k)) return false;   // Apple Music's own picture arrived meanwhile
            SaveThumb(k, data);
            lock (gate) thumbs.Remove(k);   // the next paint loads it from disk
            return true;
        }
    }

    // ================================================================ history
    class HistoryForm : AppPage
    {
        readonly Settings st;
        readonly VRadio[] show;
        static readonly string[] Filters = { "all", "sent", "queued", "refused" };
        readonly VButton resendBtn;
        readonly HistoryList list;
        readonly VScroll bar = new VScroll();
        string filter = "all";

        // columns: time, cover, track, artist, status
        static readonly int[] Col = { 0, 74, 114, 465, 655, Wd - 17 };

        public HistoryForm(Settings settings, Icon icon, Action<HistoryEntry> resend)
        {
            st = settings; Icon = icon;
            list = new HistoryList(this);
            Put(list, 0, 25, Wd - 17, 510);
            Put(bar, Wd - 17, 25, 17, 510);
            bar.Step = 30;
            list.Bar = bar;
            bar.Moved += () => list.Redraw();

            int x = Theme.Width("Show", Font) + 20;
            Say("Show", 0, 552, x, Theme.Text);
            show = new VRadio[4];
            for (int i = 0; i < 4; i++)
            {
                string name = Filters[i];
                var r = show[i] = Put(new VRadio(Title(name) + " 000", i == 0), x, 552);
                x += r.Width + 18;
                r.CheckedChanged += (s, e) => { if (!r.Checked) return; filter = name; list.ForgetSeen(); bar.Set(0, 0, 0); list.Refill(); };
            }
            var open = new VButton("Open on Last.fm");
            Put(open, Wd - open.Width, 547);
            open.Click += (s, e) => SettingsForm.OpenUrl(ProfileUrl(st, "/library"));
            resendBtn = new VButton("Resend refused") { Visible = false };
            Put(resendBtn, open.Left - 8 - resendBtn.Width, 547);
            resendBtn.Click += (s, e) => { foreach (var h in History.Recent(200).Where(x2 => x2.Status == "refused").ToList()) resend(h); list.Refill(); };
            ClientSize = new Size(Wd, 573);

            Action changed = () => { try { BeginInvoke((Action)(() => list.Refill())); } catch { } };
            Action coverReady = () => { try { BeginInvoke((Action)(() => { if (Visible) list.Redraw(); })); } catch { } };
            History.Changed += changed;
            Covers.Ready += coverReady;
            FormClosed += (s, e) => { History.Changed -= changed; Covers.Ready -= coverReady; };
            list.Refill();
        }

        static string Title(string s) { return char.ToUpperInvariant(s[0]) + s.Substring(1); }

        protected override void Wheel(int delta) { bar.Wheel(delta); }

        public override void TabShown() { list.ForgetSeen(); list.Refill(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            string[] heads = { "Time", "", "Track", "Artist", "Status" };
            for (int i = 0; i < 5; i++)
            {
                var r = new Rectangle(Col[i], 0, Col[i + 1] - Col[i], 25);
                Theme.Box(e.Graphics, r, Theme.Bg, true);
                Theme.Draw(e.Graphics, heads[i], Font, new Rectangle(r.X + 10, r.Y, r.Width - 12, r.Height), Theme.Text);
            }
        }

        // the rows, grouped by day; only what's visible is drawn
        class HistoryList : CrtBox
        {
            readonly HistoryForm form;
            List<object> rows = new List<object>();   // string = day header, HistoryEntry = row
            // songs from the same album back to back show the cover once: the rows after it get a thin line instead
            HashSet<HistoryEntry> above = new HashSet<HistoryEntry>(), below = new HashSet<HistoryEntry>();
            const int RowH = 30, HeadH = 34, Gap = 5, Thumb = 24;

            // a new scrobble slides in at the top and glows for a moment. Runs ~1.7 s, only while this tab
            // is on screen; nothing runs the rest of the time.
            const double SlideMs = 280, FadeMs = 1400;
            HashSet<string> knownKeys;              // what the list showed last time (null before the first fill)
            HistoryEntry animRow;
            int animY;
            DateTime animStart;
            readonly System.Windows.Forms.Timer animTimer = new System.Windows.Forms.Timer { Interval = 30 };

            public HistoryList(HistoryForm f) { form = f; animTimer.Tick += (s, e) => AnimTick(); }

            protected override void Dispose(bool disposing) { if (disposing) animTimer.Dispose(); base.Dispose(disposing); }

            double Elapsed { get { return (DateTime.UtcNow - animStart).TotalMilliseconds; } }

            // 0 -> 1, fast at first and settling softly (ease-out cubic)
            static double Ease(double t) { t = Math.Max(0, Math.Min(1, t)); return 1 - Math.Pow(1 - t, 3); }

            int SlideOffset { get { return animRow == null ? 0 : (int)Math.Round(RowH * (1 - Ease(Elapsed / SlideMs))); } }
            double Glow { get { return animRow == null ? 0 : 1 - Math.Max(0, Math.Min(1, (Elapsed - SlideMs) / FadeMs)); } }

            static int HeightOf(object r) { return r is string ? HeadH : RowH; }

            void AnimTick()
            {
                if (animRow == null || !Visible) { StopAnim(); return; }
                double t = Elapsed;
                int y = Gap + animY - form.bar.Pos;
                var strip = new Rectangle(0, y - 20, Width, RowH + 40);
                if (t >= SlideMs + FadeMs) { StopAnim(); Redraw(strip); }
                else if (t < SlideMs + 40) Redraw(new Rectangle(0, y - 20, Width, Height));   // the rows below move too
                else Redraw(strip);                                                         // only the new row changes
            }

            void StopAnim() { animTimer.Stop(); animRow = null; }

            // opening the tab shows the list as it is, without animating what came in while it was hidden
            public void ForgetSeen() { knownKeys = null; StopAnim(); }

            static Color Mix(Color a, Color b, double k) { return Color.FromArgb((int)(a.R + (b.R - a.R) * k), (int)(a.G + (b.G - a.G) * k), (int)(a.B + (b.B - a.B) * k)); }

            public void Refill()
            {
                var all = History.Recent(50);
                int refused = all.Count(e => e.Status == "refused");
                int[] n = { all.Count, all.Count(e => e.Status == "sent"), all.Count(e => e.Status == "queued"), refused };
                int x = form.show[0].Left;
                for (int i = 0; i < 4; i++) { form.show[i].Caption(Title(Filters[i]) + " " + n[i]); form.show[i].Left = x; x += form.show[i].Width + 18; }
                form.resendBtn.Visible = refused > 0;

                var shown = form.filter == "all" ? all : all.Where(e => e.Status == form.filter).ToList();
                rows = new List<object>();
                above = new HashSet<HistoryEntry>(); below = new HashSet<HistoryEntry>();
                string lastDay = null;
                HistoryEntry prev = null;
                foreach (var e in shown)
                {
                    var d = e.Local.Date;
                    string day = d == DateTime.Today ? "today" : d == DateTime.Today.AddDays(-1) ? "yesterday" : d.ToString("ddd d MMM", CultureInfo.InvariantCulture).ToLowerInvariant();
                    if (day != lastDay) { rows.Add(day); lastDay = day; prev = null; }   // a new day shows the cover again
                    if (prev != null && SameAlbum(prev, e)) { above.Add(e); below.Add(prev); }
                    rows.Add(e);
                    prev = e;
                }
                if (rows.Count == 0) rows.Add("nothing here yet");
                form.bar.Set(rows.Sum(r => HeightOf(r)) + Gap * 2, Height, form.bar.Pos);

                // a scrobble that wasn't there before, at the very top, while you're looking: animate it
                var keys = new HashSet<string>(all.Select(e => e.Key));
                var first = rows.OfType<HistoryEntry>().FirstOrDefault();
                if (knownKeys != null && first != null && !knownKeys.Contains(first.Key) && Visible)
                {
                    animRow = first;
                    animStart = DateTime.UtcNow;
                    animTimer.Start();
                }
                else if (animRow != null)
                {
                    // the list was rebuilt mid-animation (e.g. queued -> sent): keep going on the new copy of the row
                    string k = animRow.Key;
                    animRow = rows.OfType<HistoryEntry>().FirstOrDefault(r => r.Key == k);
                    if (animRow == null) StopAnim();
                }
                if (animRow != null)
                {
                    animY = 0;
                    foreach (var r in rows) { if (r == (object)animRow) break; animY += HeightOf(r); }
                }
                knownKeys = keys;
                Redraw();
            }

            protected override void DrawScreen(CrtG g)
            {
                int y = Gap - form.bar.Pos, off = SlideOffset, shift = 0;
                double glow = Glow;
                foreach (var r in rows)
                {
                    int h = HeightOf(r);
                    if (r == (object)animRow && off > 0)
                    {
                        // the gap opens from the top; the new row slides down into it
                        int top = y - off;
                        var entry = (HistoryEntry)r;
                        g.Within(new Rectangle(0, y, Width, RowH - off), () => DrawRow(g, entry, top, glow, false));
                        shift = off;   // the rows below are still on their way down
                        y += h; continue;
                    }
                    int dy = y - shift;
                    if (dy > g.Clip.Bottom) break;
                    if (dy + h >= g.Clip.Top)
                    {
                        var head = r as string;
                        if (head != null) DrawHead(g, head, dy);
                        else DrawRow(g, (HistoryEntry)r, dy, r == (object)animRow ? glow : 0, true);
                    }
                    y += h;
                }
            }

            void DrawHead(CrtG g, string day, int y)
            {
                g.Text(day, 11, y + 8, Crt.Dim);
                int i = rows.IndexOf(day), n = 0;
                while (i >= 0 && ++i < rows.Count && rows[i] is HistoryEntry) n++;
                if (n == 0) return;
                string count = n + (n == 1 ? " play" : " plays");
                int x2 = Width - 11 - Crt.Width(count);
                g.Text(count, x2, y + 8, Crt.Dim);
                g.Dots(11 + Crt.Width(day) + 10, x2 - 10, y + 19, 4, 8);
            }

            void DrawRow(CrtG g, HistoryEntry e, int y, double glow, bool cover)
            {
                bool bad = e.Status == "refused";
                if (glow > 0) g.Fill(new Rectangle(1, y, Width - 2, RowH), Mix(Color.Black, Color.FromArgb(18, 62, 36), glow));
                const int ty = 4;
                g.Text(e.Local.ToString("HH:mm"), 11, y + ty, Crt.Dim);
                var t = new Rectangle(Col[1] + 9, y + 3, Thumb, Thumb);
                int cx = t.X + Thumb / 2;
                if (above.Contains(e))
                {
                    // "same album as above": a line down from the cover, ending in a dot on the last song of the run
                    g.Fill(new Rectangle(cx - 1, y, 2, below.Contains(e) ? RowH : RowH / 2), Crt.Line);
                    g.Fill(new Rectangle(cx - 3, y + RowH / 2 - 3, 6, 6), Crt.Dim);
                }
                else
                {
                    g.Cover(cover ? Covers.Thumb(e) : null, e.Artist, t, 1);
                    if (below.Contains(e)) g.Fill(new Rectangle(cx - 1, t.Bottom, 2, y + RowH - t.Bottom), Crt.Line);
                }
                int trackW = Col[3] - Col[2] - 14;
                string track = Crt.Fit(e.Track, trackW);
                g.Text(track, Col[2] + 11, y + ty, bad ? Crt.Red : Crt.Hi);
                int used = Crt.Width(track) + 12;
                if (bad && e.Reason != "" && trackW - used > 50) g.Text(Crt.Fit(e.Reason, trackW - used), Col[2] + 11 + used, y + ty, Crt.Dim);
                g.Text(Crt.Fit(e.Artist, Col[4] - Col[3] - 14), Col[3] + 11, y + ty, bad ? Crt.Red : Crt.Ph);
                g.Text(e.Status, Col[4] + 11, y + ty, bad ? Crt.Red : e.Status == "queued" ? Crt.Amber : Mix(Crt.Dim, Crt.Hi, glow));
            }

            static bool SameAlbum(HistoryEntry a, HistoryEntry b)
            {
                return a.Album != "" && string.Equals(a.Album, b.Album, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(a.Artist, b.Artist, StringComparison.OrdinalIgnoreCase);
            }
        }
    }

    // ================================================================ log
    class LogForm : AppPage
    {
        readonly Settings st;
        readonly VCheck fEvents, fWarn, fErr, fVerbose;
        readonly LcdInput search = new LcdInput("");
        readonly CrtBox screen = new CrtBox();
        readonly VScroll bar = new VScroll();
        readonly PageText counts;
        readonly System.Windows.Forms.Timer poll = new System.Windows.Forms.Timer { Interval = 1500 };
        long lastLength = -1;
        DateTime lastWrite;

        // one line on the screen: a day, or a piece of an entry (Time is empty for the rest of a long entry)
        class Row { public string Time, Text, Glue; public Color C; public bool Day; }
        List<Row> rows = new List<Row>();
        string plain = "";                       // what "Copy" copies when nothing is selected
        const int RowH = 24, TextX = 103, ScreenH = 492;

        public LogForm(Settings settings, Icon icon)
        {
            st = settings; Icon = icon;
            Put(screen, 0, 0, Wd - 17, ScreenH);
            Put(bar, Wd - 17, 0, 17, ScreenH);
            screen.Content = DrawLog;
            screen.Bar = bar; screen.BarUnit = RowH;
            bar.Step = 1;
            bar.Moved += () => screen.Redraw();

            int y = ScreenH + 12;
            int x = Theme.Width("Filter", Font) + 10;
            Say("Filter", 0, y + 4, x, Theme.Text);
            var diag = new VButton("Write diagnostics"); var copy = new VButton("Copy"); var open = new VButton("Open log file");
            Put(diag, Wd - diag.Width, y); Put(copy, diag.Left - 8 - copy.Width, y); Put(open, copy.Left - 8 - open.Width, y);
            Put(search, x, y, open.Left - 10 - x, 26);
            search.Box.TextChanged += (s, e) => Reload(true);

            y += 38;
            fEvents = Put(new VCheck("Events", true), 0, y);
            fWarn = Put(new VCheck("Warnings", true), fEvents.Right + 22, y);
            fErr = Put(new VCheck("Errors", true), fWarn.Right + 22, y);
            fVerbose = Put(new VCheck("Verbose", st.VerboseLog), fErr.Right + 22, y);
            // verbose also switches detailed logging on/off for the app
            fVerbose.CheckedChanged += (s, e) => { st.VerboseLog = fVerbose.Checked; Log.VerboseEnabled = st.VerboseLog; st.Save(); };
            foreach (var c in new[] { fEvents, fWarn, fErr, fVerbose }) c.CheckedChanged += (s, e) => Reload(true);
            counts = Say("", fVerbose.Right + 10, y, Wd - fVerbose.Right - 10, Theme.Muted, true);
            ClientSize = new Size(Wd, y + 18);

            diag.Click += (s, e) => System.Threading.ThreadPool.QueueUserWorkItem(_ => { try { Diag.WriteReport(); BeginInvoke((Action)(() => Reload(true))); } catch { } });
            copy.Click += (s, e) => { if (screen.HasSelection) screen.CopySelection(); else try { if (plain != "") Clipboard.SetText(plain); } catch { } };
            open.Click += (s, e) => { try { Process.Start("notepad.exe", "\"" + Settings.LogPath + "\""); } catch { } };
            poll.Tick += (s, e) => { if (!IsDisposed && Visible) Reload(false); };   // only while the log tab is showing
            poll.Start();
            FormClosed += (s, e) => poll.Dispose();
        }

        public override void TabShown() { Reload(true); }
        protected override void Wheel(int delta) { bar.Wheel(delta); }

        // what kind of line is it? (the app writes plain text; this sorts it for colouring)
        static int Kind(string msg)
        {
            string m = msg.ToLowerInvariant();
            if (msg.StartsWith("· ")) return 4;                                                         // verbose
            if (m.Contains("failed") || m.Contains("error") || m.Contains("refused") || m.Contains("rejected") || m.StartsWith("dropped")) return 2;
            if (m.Contains("unreachable") || m.Contains("couldn't") || m.Contains("unavailable") || m.Contains("not found") || m.Contains("didn't")) return 1;
            if (m.StartsWith("milestone") || m.StartsWith("artist milestone")) return 3;
            return 0;
        }

        void Reload(bool force)
        {
            try
            {
                var fi = new FileInfo(Settings.LogPath);
                long len = fi.Exists ? fi.Length : 0;
                DateTime wt = fi.Exists ? fi.LastWriteTimeUtc : DateTime.MinValue;
                if (!force && len == lastLength && wt == lastWrite) return;
                lastLength = len; lastWrite = wt;

                string[] lines = new string[0];
                if (fi.Exists)
                    using (var fs = new FileStream(Settings.LogPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    using (var sr = new StreamReader(fs, Encoding.UTF8)) lines = sr.ReadToEnd().Split(new[] { "\r\n", "\n" }, StringSplitOptions.None);

                // multi-line entries (diagnostics) belong to the line before them
                var entries = new List<string>();
                foreach (var l in lines)
                {
                    if (l.Length == 0) continue;
                    if (l.Length > 20 && l[4] == '-' && l[10] == ' ' && l[13] == ':') entries.Add(l);
                    else if (entries.Count > 0) entries[entries.Count - 1] += "\n" + l;
                    else entries.Add(l);
                }

                string q = search.Box.Text.Trim().ToLowerInvariant(), lastDay = "";
                int nWarn = 0, nErr = 0, shown = 0;
                var list = new List<Row>();
                var all = new StringBuilder();
                foreach (var en in entries)
                {
                    bool dated = en.Length > 21 && en[4] == '-';
                    string msg = dated ? en.Substring(21) : en;
                    int k = Kind(msg);
                    if (k == 1) nWarn++;
                    if (k == 2) nErr++;
                    if ((k == 0 || k == 3) && !fEvents.Checked) continue;
                    if (k == 1 && !fWarn.Checked) continue;
                    if (k == 2 && !fErr.Checked) continue;
                    if (k == 4 && !fVerbose.Checked) continue;
                    if (q != "" && !en.ToLowerInvariant().Contains(q)) continue;
                    shown++;
                    all.AppendLine(en);
                    string day = dated ? en.Substring(0, 10) : lastDay, time = dated ? en.Substring(11, 8) : "";
                    if (day != lastDay) { list.Add(new Row { Day = true, Text = DayName(day) }); lastDay = day; }
                    Color c = k == 1 ? Crt.Amber : k == 2 ? Crt.Red : k == 3 ? Crt.Hi : k == 4 ? Crt.Dim : Crt.Ph;
                    var glue = new List<string>();
                    var parts = Crt.Wrap(msg, screen.Width - TextX - 18, 1, glue);
                    for (int i = 0; i < parts.Count; i++) { list.Add(new Row { Time = time, Text = parts[i], Glue = i == 0 ? null : glue[i], C = c }); time = ""; }
                }
                bool follow = force || bar.AtEnd;   // stay where you are when you've scrolled up
                rows = list; plain = all.ToString();
                int content = rows.Count + 1, visible = (ScreenH - 22) / RowH;
                bar.Set(content, visible, follow ? content : bar.Pos);
                counts.Text = shown + (shown == 1 ? " line, " : " lines, ") + nWarn + (nWarn == 1 ? " warning, " : " warnings, ") + nErr + (nErr == 1 ? " error" : " errors");
            }
            catch (Exception ex) { counts.Text = "Couldn't read the log: " + ex.Message; }
            screen.Redraw();
        }

        static string DayName(string iso)
        {
            DateTime d;
            if (!DateTime.TryParseExact(iso, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out d)) return iso;
            return d == DateTime.Today ? "today" : d == DateTime.Today.AddDays(-1) ? "yesterday" : d.ToString("ddd d MMM yyyy", CultureInfo.InvariantCulture).ToLowerInvariant();
        }

        void DrawLog(CrtG g)
        {
            int first = g.Collecting ? 0 : bar.Pos, y = 11 - (bar.Pos - first) * RowH;   // for selecting, all lines count
            for (int i = first; i <= rows.Count && (g.Collecting || y < screen.Height - 14); i++, y += RowH)
            {
                if (i == rows.Count) { g.Fill(new Rectangle(18, y + 2, 11, 19), Crt.Ph); break; }   // the cursor, after the last line
                var r = rows[i];
                if (r.Day)
                {
                    g.Text(r.Text, 18, y + 1, Crt.Dim);
                    g.Dots(18 + Crt.Width(r.Text) + 10, screen.Width - 18, y + 12, 4, 8);
                    continue;
                }
                g.Text(r.Time, 18, y + 1, Crt.Dim);
                g.Text(r.Text, TextX, y + 1, r.C, 1, Crt.LineH, r.Glue);
            }
        }
    }
}
