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
        const int BarX = 17, BarTop = 14, Rows = 27, Cell = 6;

        public StatsForm(Settings settings, Icon icon)
        {
            st = settings; Icon = icon;

            streak = Group("Your scrobbles", " ", 0, 0, Wd); title = LastTitle;
            numbers.Content = DrawNumbers;
            Put(numbers, 0, 22, Wd, 104);
            perDay = Group("Last 30 days", " ", 0, 138, Wd);
            chart.Content = DrawChart;
            Put(chart, 0, 160, Wd, 214);
            chart.MouseMove += (s, e) => Hover(e.Y > 4 && e.X >= BarX && e.X < Wd - BarX ? Math.Min(29, (e.X - BarX) * 30 / (Wd - BarX * 2)) : -1);
            chart.MouseLeave += (s, e) => Hover(-1);
            const int half = (Wd - 14) / 2;
            Group("Top artists this week", null, 0, 386, half);
            Group("Top tracks this week", null, half + 14, 386, half);
            artists.Content = g => DrawTop(g, data == null ? null : data.Artists, half);
            tracks.Content = g => DrawTop(g, data == null ? null : data.Tracks, half);
            Put(artists, 0, 408, half, 150);
            Put(tracks, half + 14, 408, half, 150);

            refreshBtn = Put(new VButton("Refresh"), 0, 570);
            var open = Put(new VButton("Open on Last.fm"), refreshBtn.Width + 8, 570);
            statusText = Say("", open.Right + 14, 574, Wd - open.Right - 14, Theme.Muted);
            refreshBtn.Click += (s, e) => Fetch(true);
            open.Click += (s, e) => SettingsForm.OpenUrl(ProfileUrl(st, "/library"));
            ClientSize = new Size(Wd, 596);

            FormClosed += (s, e) => closed = true;
            if (last != null) Show(last);
        }

        static string StatusOf(StatsData d) { return d.Local ? "All your scrobbles: needs Last.fm Pro" : "Updated " + d.Fetched.ToString("HH:mm"); }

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

        void DrawNumbers(CrtG g)
        {
            if (data == null) { g.Text("counting your scrobbles...", 23, 40, Crt.Dim); return; }
            string[] labels = { "today", "this week", data.MonthLabel, data.YearLabel };
            long[] values = { data.Today, data.Week, data.Month, data.Year };
            const int w = (Wd - 34) / 4;
            for (int i = 0; i < 4; i++)
            {
                string n = N(values[i]);
                int px = Crt.Width(n, 66) <= w - 14 ? 66 : 48;
                g.Text(n, 23 + i * w, 16, Crt.Hi, px, 50);
                g.Text(labels[i], 23 + i * w, 67, Crt.Dim);
            }
        }

        void DrawChart(CrtG g)
        {
            const int span = Wd - BarX * 2 + 4, bottom = BarTop + Rows * Cell;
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
                float w = Crt.WidthF(s), x = Math.Max(BarX, Math.Min(Wd - BarX - w, cx - w / 2));
                g.Text(s, x, bottom + 8, now ? Crt.Hi : Crt.Dim);
            }
        }

        void DrawTop(CrtG g, List<StatsEntry> items, int width)
        {
            if (items == null) return;
            if (items.Count == 0) { g.Text("nothing yet this week", 17, 13, Crt.Dim); return; }
            for (int i = 0; i < items.Count; i++)
            {
                int y = 13 + i * 25, right = width - 17;
                string n = N(items[i].N);
                int nx = right - Crt.Width(n), room = nx - 17 - 24;
                string name = Crt.Fit(items[i].Name, room);
                int w = Crt.Width(name);
                g.Text(name, 17, y, Crt.Ph);
                if (items[i].Sub != "" && room - w - 8 > 60) { string sub = Crt.Fit(items[i].Sub, room - w - 8); g.Text(sub, 17 + w + 8, y, Crt.Dim); w += 8 + Crt.Width(sub); }
                g.Dots(17 + w + 8, nx - 6, y + 14);
                g.Text(n, nx, y, Crt.Hi);
            }
        }

        // opening the tab refreshes when the numbers are more than 5 minutes old
        public override void TabShown()
        {
            if (last == null || DateTime.Now - last.Fetched > TimeSpan.FromMinutes(5)) Fetch(false);
        }

        static long Unix(DateTime local) { return (long)(local.ToUniversalTime() - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds; }

        void Fetch(bool user)
        {
            if (loading) return;
            if (!st.IsConfigured || st.UserName == "") { statusText.Text = "Connect to Last.fm in the settings first"; statusText.Color = Theme.Warn; return; }
            loading = true;
            refreshBtn.Enabled = false;
            statusText.Text = "Counting..."; statusText.Color = Theme.Muted;
            var api = new LastFm(st.ApiKey, st.ApiSecret);
            string me = st.UserName;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                string error = null;
                try
                {
                    var d = Build(api, me);
                    last = d;
                    if (!closed) try { BeginInvoke((Action)(() => Show(d))); } catch { }
                }
                catch (Exception ex) { error = "Couldn't reach Last.fm: " + ex.Message; }
                loading = false;
                if (closed) return;
                try { BeginInvoke((Action)(() => { if (error != null) { statusText.Text = error; statusText.Color = Theme.Warn; } refreshBtn.Enabled = true; })); } catch { }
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
