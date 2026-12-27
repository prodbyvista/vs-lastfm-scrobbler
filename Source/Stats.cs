// Stats tab: today / this week / this month / this year at a glance, the last 30 days as bars,
// and this week's top artists and tracks. C# 5 (built-in Windows compiler).

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace ITunesScrobbler
{
    class StatsData
    {
        public int Today, Week, Month, Year, Streak;
        public bool StreakCapped;          // every day of the last 30 had scrobbles: "30+"
        public long AllTime;
        public double PerDay;              // average over the last 30 days
        public int[] Days = new int[30];   // oldest first, the last one is today
        public DateTime FirstDay;
        public List<StatsEntry> Artists = new List<StatsEntry>(), Tracks = new List<StatsEntry>();
        public DateTime Fetched;
        public string User = "";
        public bool Local;                 // counted from this PC's plays (no Last.fm Pro)
        public string MonthLabel = "this month", YearLabel = "this year";
    }

    class StatsEntry { public string Name = "", Sub = ""; public int N; }

    class StatsForm : AppPage
    {
        static StatsData last;   // kept between openings
        readonly Settings st;
        readonly CrtBox numbers = new CrtBox(), chart = new CrtBox(), artists = new CrtBox(), tracks = new CrtBox();
        readonly PageText title, streak, perDay, statusText;
        readonly VButton refreshBtn;
        StatsData data;
        int hotDay = -1;
        volatile bool loading, closed;
        static readonly CultureInfo En = CultureInfo.InvariantCulture;

        // the chart: 30 columns of small blocks
        const int BarX = 17, BarTop = 14, Cell = 6;
        readonly int Rows = Math.Max(12, Math.Min(27, 27 - (596 - AppWindow.PageRoom + Cell - 1) / Cell));   // shorter on small screens

        public StatsForm(Settings settings, Icon icon)
        {
            st = settings; Icon = icon;

            streak = Group("Your scrobbles", " ", 0, 0, Wd); title = LastTitle;
            numbers.Content = DrawNumbers;
            Put(numbers, 0, 22, Wd, 104);
            perDay = Group("Last 30 days", " ", 0, 138, Wd);
            chart.Content = DrawChart;
            int up = (27 - Rows) * Cell;
            Put(chart, 0, 160, Wd, 214 - up);
            chart.MouseMove += (s, e) => Hover(e.Y > 4 && e.X >= BarX && e.X < Wd - BarX ? Math.Min(29, (e.X - BarX) * 30 / (Wd - BarX * 2)) : -1);
            chart.MouseLeave += (s, e) => Hover(-1);
            // the tracks get more room: they show their artist in a column of its own
            const int left = 296, right = Wd - 14 - left;
            Group("Top artists this week", null, 0, 386 - up, left);
            Group("Top tracks this week", null, left + 14, 386 - up, right);
            artists.Content = g => DrawTop(g, data == null ? null : data.Artists, left);
            tracks.Content = g => DrawTop(g, data == null ? null : data.Tracks, right);
            Put(artists, 0, 408 - up, left, 150);
            Put(tracks, left + 14, 408 - up, right, 150);

            refreshBtn = Put(new VButton("Refresh"), 0, 570 - up);
            var open = Put(new VButton("Open on Last.fm"), refreshBtn.Width + 8, 570 - up);
            statusText = Say("", open.Right + 14, 574 - up, Wd - open.Right - 14, Theme.Muted);
            refreshBtn.Click += (s, e) => Fetch(true);
            open.Click += (s, e) => SettingsForm.OpenUrl(ProfileUrl(st, "/library"));
            ClientSize = new Size(Wd, 596 - up);

            FormClosed += (s, e) => closed = true;
            if (last != null && last.User == st.UserName) Show(last);
        }

        static string StatusOf(StatsData d) { return d.Local ? "Only plays from this PC: the rest needs Last.fm Pro" : "Updated " + d.Fetched.ToString("HH:mm"); }

        void Show(StatsData d)
        {
            data = d;
            title.Text = d.Local ? "Plays from this PC" : "Your scrobbles";
            streak.Text = (d.AllTime > 0 ? "all-time " + N(d.AllTime) + ", " : "") + (d.Streak == 0 ? "no streak right now" : "streak " + (d.StreakCapped ? "30+" : d.Streak.ToString(En)) + (d.Streak == 1 ? " day" : " days"));
            statusText.Text = StatusOf(d); statusText.Color = Theme.Muted;
            PerDay();
            Invalidate();
            foreach (var c in new[] { numbers, chart, artists, tracks }) c.Redraw();
        }

        // hovering a day shows its number (nothing to click, so the cursor stays normal)
        void Hover(int day) { if (day == hotDay || data == null) return; hotDay = day; PerDay(); Invalidate(new Rectangle(0, 138, Wd, 20)); chart.Redraw(); }

        void PerDay()
        {
            perDay.Text = hotDay < 0 ? data.PerDay.ToString("0", En) + " a day"
                : data.FirstDay.AddDays(hotDay).ToString("ddd d MMM", En).ToLowerInvariant() + ": " + N(data.Days[hotDay]) + (data.Days[hotDay] == 1 ? " play" : " plays");
        }

        static string N(long n) { return n.ToString("N0", En); }

        string waiting = "counting your scrobbles...";   // on the big screen as long as there are no numbers
        void Wait(string text) { waiting = text; if (data == null) numbers.Redraw(); }

        void DrawNumbers(CrtG g)
        {
            if (data == null) { g.Text(waiting, 17, 45, Crt.Dim); return; }
            string[] labels = { "today", "this week", data.MonthLabel, data.YearLabel };
            long[] values = { data.Today, data.Week, data.Month, data.Year };
            // The first block starts at the left edge, the last one ends at the right edge (the same 17 pixels the other
            // boxes have), and the gaps between them are equal. Measured from what's lit, not from the letters' boxes.
            var texts = new string[4]; var scales = new int[4]; var wide = new int[4];
            for (int i = 0; i < 4; i++) { texts[i] = N(values[i]); scales[i] = 4; }
            while (true)
            {
                for (int i = 0; i < 4; i++) wide[i] = Math.Max(Crt.Lit(texts[i], scales[i]).Width, Crt.Lit(labels[i], 1).Width);
                int widest = Array.IndexOf(wide, wide.Max());
                if (wide.Sum() + 3 * 22 <= Wd - 17 * 2 || scales[widest] == 1) break;
                scales[widest]--;   // only when it gets too tight: the longest number becomes smaller
            }
            double gap = (Wd - 17 * 2 - wide.Sum()) / 3.0, x = 17;
            for (int i = 0; i < 4; i++)
            {
                int left = (int)Math.Round(x);
                g.Text(texts[i], left - Crt.Lit(texts[i], scales[i]).X, 9 + 12 * (4 - scales[i]), Crt.Hi, scales[i], 16 * scales[i]);   // smaller numbers stand on the same line
                g.Text(labels[i], left - Crt.Lit(labels[i], 1).X, 69, Crt.Dim);
                x += wide[i] + gap;
            }
        }

        void DrawChart(CrtG g)
        {
            const int span = Wd - BarX * 2 + 4;
            int bottom = BarTop + Rows * Cell;
            int max = data == null ? 1 : Math.Max(1, data.Days.Max());
            for (int i = 0; i < 30; i++)
            {
                int x = BarX + span * i / 30, w = BarX + span * (i + 1) / 30 - 4 - x;
                int n = data == null || data.Days[i] == 0 ? 0 : Math.Max(1, (int)Math.Round(Rows * data.Days[i] / (double)max));
                var c = i == 29 || i == hotDay ? Crt.Hi : Crt.Ph;
                for (int k = 0; k < Rows; k++) g.Fill(new Rectangle(x, bottom - (k + 1) * Cell + 2, w, Cell - 2), k < n ? c : i == hotDay ? Crt.Line : Crt.Unlit);
            }
            if (data == null) return;
            // a date every week, counting back from today; each one stands under its day
            for (int i = 1; i < 30; i += 7)
            {
                bool now = i == 29;
                string s = now ? "today" : data.FirstDay.AddDays(i).ToString("d MMM", En).ToLowerInvariant();
                int cx = BarX + span * i / 30 + span / 60 - 2;
                int w = Crt.Width(s), x = Math.Max(BarX, Math.Min(Wd - BarX - w, cx - w / 2));
                g.Text(s, x, bottom + 8, now ? Crt.Hi : Crt.Dim);
            }
        }

        void DrawTop(CrtG g, List<StatsEntry> items, int width)
        {
            if (items == null) return;
            if (items.Count == 0) { g.Text("nothing yet this week", 17, 13, Crt.Dim); return; }
            bool artistColumn = items.Any(i => i.Sub != "");
            int numbers = items.Max(i => Crt.Width(N(i.N))), end = width - 17 - numbers;   // where the numbers start
            int sub = artistColumn ? end - 24 - ArtistW : 0;                              // where the artists start
            for (int k = 0; k < items.Count; k++)
            {
                int y = 13 + k * 25;
                string n = N(items[k].N), name = Crt.Fit(items[k].Name, (artistColumn ? sub : end) - 17 - 16);
                g.Text(name, 17, y, artistColumn ? Crt.Hi : Crt.Ph);
                g.Dots(17 + Crt.Width(name) + 8, (artistColumn ? sub : width - 17 - Crt.Width(n)) - 8, y + 15);
                if (artistColumn) g.Text(Crt.Fit(items[k].Sub, ArtistW), sub, y, Crt.Dim);
                g.Right(n, width - 17, y, Crt.Hi);
            }
        }
        const int ArtistW = 17 * PixelFont.W;

        // opening the tab refreshes when the numbers are more than 5 minutes old
        public override void TabShown()
        {
            if (data != null && data.User != st.UserName)
            {
                // another account: the old numbers aren't theirs
                data = null; last = null; title.Text = "Your scrobbles"; streak.Text = perDay.Text = " "; hotDay = -1;
                Invalidate();
                foreach (var c in new[] { numbers, chart, artists, tracks }) c.Redraw();
            }
            if (last == null || last.User != st.UserName || DateTime.Now < last.Fetched || DateTime.Now - last.Fetched > TimeSpan.FromMinutes(5)) Fetch(false);
        }

        static long Unix(DateTime local) { return (long)(local.ToUniversalTime() - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds; }

        void Fetch(bool user)
        {
            if (loading) return;
            if (!st.IsConfigured || st.UserName == "") { statusText.Text = "Connect to Last.fm in the settings first"; statusText.Color = Theme.Warn; Wait("not connected to last.fm yet"); return; }
            loading = true;
            refreshBtn.Enabled = false;
            statusText.Text = "Counting..."; statusText.Color = Theme.Muted;
            Wait("counting your scrobbles...");
            var api = new LastFm(st.ApiKey, st.ApiSecret);
            string me = st.UserName;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                string error = null;
                try
                {
                    var d = Build(api, me);
                    d.User = me;
                    last = d;
                    if (!closed) try { BeginInvoke((Action)(() => { if (st.UserName == me) Show(d); })); } catch { }
                }
                catch (Exception ex) { error = Texts.Why(ex); error = char.ToUpperInvariant(error[0]) + error.Substring(1); }
                loading = false;
                if (closed) return;
                try { BeginInvoke((Action)(() => { if (error != null) { statusText.Text = error; statusText.Color = Theme.Warn; Wait("couldn't count your scrobbles"); } refreshBtn.Enabled = true; if (st.UserName != me) Fetch(false); })); } catch { }
            });
        }

        static StatsData Build(LastFm api, string user)
        {
            var now = DateTime.Now;
            var today = now.Date;
            int dow = ((int)today.DayOfWeek + 6) % 7;   // Monday = 0
            var weekStart = today.AddDays(-dow);
            var monthStart = new DateTime(now.Year, now.Month, 1);
            var yearStart = new DateTime(now.Year, 1, 1);
            var first = today.AddDays(-29);
            var start = monthStart < first ? monthStart : first;

            var d = new StatsData { FirstDay = first, Fetched = now };
            List<Scrobble> all;
            try { all = api.GetScrobbles(user, Unix(start), Unix(now), 80); }
            catch (LastFmException ex)
            {
                if (ex.Code != LastFmPro.Code) throw;
                d.Local = true;
                all = LocalPlays.Between(Unix(start), Unix(now));
                d.Year = LocalPlays.Between(Unix(yearStart), Unix(now)).Count;
                // don't call it a whole month / year when the saved plays start later
                var since = LocalPlays.Since;
                string label = "since " + since.ToString("d MMM", CultureInfo.InvariantCulture).ToLowerInvariant();
                if (since > monthStart.AddDays(1)) d.MonthLabel = label;
                if (since > yearStart.AddDays(1)) d.YearLabel = label;
            }
            foreach (var s in all)
            {
                var t = s.Local;
                if (t.Date == today) d.Today++;
                if (t >= weekStart) d.Week++;
                if (t >= monthStart) d.Month++;
                int i = (int)(t.Date - first).TotalDays;
                if (i >= 0 && i < 30) d.Days[i]++;
            }
            d.PerDay = d.Days.Sum() / 30.0;

            // streak: days in a row with at least one scrobble, up to today (today may still be empty)
            int k = d.Days[29] > 0 ? 29 : 28;
            while (k >= 0 && d.Days[k] > 0) { d.Streak++; k--; }
            d.StreakCapped = k < 0;

            // this week's tops
            var week = all.Where(s => s.Local >= weekStart).ToList();
            d.Artists = week.GroupBy(s => s.Artist.ToLowerInvariant())
                .Select(g => Entry(g, g.First().Artist, ""))
                .OrderByDescending(e => e.N).ThenBy(e => e.Name).Take(5).ToList();
            d.Tracks = week.GroupBy(s => (s.Artist + "\t" + s.Track).ToLowerInvariant())
                .Select(g => Entry(g, g.First().Track, g.First().Artist))
                .OrderByDescending(e => e.N).ThenBy(e => e.Name).Take(5).ToList();

            if (d.Local) return d;
            try { d.Year = api.GetScrobbleCount(user, Unix(yearStart), Unix(now)); } catch (LastFmException ex) { if (ex.Transient) throw; }
            try { d.AllTime = api.GetPlayCount(user); } catch (LastFmException ex) { if (ex.Transient) throw; }
            return d;
        }

        static StatsEntry Entry(IEnumerable<Scrobble> g, string name, string sub) { return new StatsEntry { Name = name, Sub = sub, N = g.Count() }; }
    }
}
